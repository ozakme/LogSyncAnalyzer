using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace LogSync.Parsing;

/// <summary>Tespit edilen kodlama ve dosya başındaki BOM uzunluğu.</summary>
public sealed record EncodingDetection(Encoding Encoding, int PreambleLength)
{
    public bool HasBom => PreambleLength > 0;
}

/// <summary>
/// Kodlama tespiti: BOM (UTF-8 / UTF-16 LE/BE) → BOM'suz UTF-16 sezgisi → ilk 64 KB katı UTF-8
/// doğrulaması → aksi halde Windows-1254 (Türkçe).
/// </summary>
public static class EncodingDetector
{
    public const int SampleSize = 64 * 1024;

    private static readonly Lazy<Encoding> TurkishEncoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1254);
    });

    public static Encoding Turkish => TurkishEncoding.Value;

    public static Encoding Utf8NoBom { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <param name="sample">Dosyanın başı (en çok <see cref="SampleSize"/> bayt yeterli).</param>
    /// <param name="isCompleteFile">Örnek dosyanın tamamıysa sondaki yarım UTF-8 dizisi hata sayılır.</param>
    public static EncodingDetection Detect(ReadOnlySpan<byte> sample, bool isCompleteFile = false)
    {
        if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
            return new EncodingDetection(Encoding.UTF8, 3);
        if (sample.Length >= 2 && sample[0] == 0xFF && sample[1] == 0xFE)
            return new EncodingDetection(Encoding.Unicode, 2);
        if (sample.Length >= 2 && sample[0] == 0xFE && sample[1] == 0xFF)
            return new EncodingDetection(Encoding.BigEndianUnicode, 2);

        if (sample.Length > SampleSize)
        {
            sample = sample[..SampleSize];
            isCompleteFile = false;
        }

        var utf16 = DetectBomlessUtf16(sample);
        if (utf16 is not null) return new EncodingDetection(utf16, 0);

        return IsValidUtf8(sample, isCompleteFile)
            ? new EncodingDetection(Utf8NoBom, 0)
            : new EncodingDetection(Turkish, 0);
    }

    /// <summary>Akışın mevcut konumundan örnek okur; akış aranabilirse konumu geri alır.</summary>
    public static EncodingDetection Detect(Stream stream)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(SampleSize);
        try
        {
            long start = stream.CanSeek ? stream.Position : 0;
            int read = ReadUpTo(stream, buffer, SampleSize);
            bool complete = read < SampleSize;
            if (stream.CanSeek) stream.Position = start;
            return Detect(buffer.AsSpan(0, read), complete);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static int ReadUpTo(Stream stream, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, total, count - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> sample, bool isFinalBlock)
    {
        if (sample.IsEmpty) return true;
        var chars = ArrayPool<char>.Shared.Rent(sample.Length);
        try
        {
            var status = Utf8.ToUtf16(sample, chars, out _, out _, replaceInvalidSequences: false, isFinalBlock: isFinalBlock);
            return status is System.Buffers.OperationStatus.Done or System.Buffers.OperationStatus.NeedMoreData;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
        }
    }

    // BOM'suz UTF-16: ASCII ağırlıklı metinde baytların yarısı sıfırdır.
    private static Encoding? DetectBomlessUtf16(ReadOnlySpan<byte> sample)
    {
        int n = Math.Min(sample.Length, 4096) & ~1;
        if (n < 16) return null;
        int evenZero = 0, oddZero = 0;
        for (int i = 0; i < n; i += 2)
        {
            if (sample[i] == 0) evenZero++;
            if (sample[i + 1] == 0) oddZero++;
        }
        int pairs = n / 2;
        if (oddZero > pairs * 0.4 && evenZero < pairs * 0.05) return Encoding.Unicode;
        if (evenZero > pairs * 0.4 && oddZero < pairs * 0.05) return Encoding.BigEndianUnicode;
        return null;
    }
}
