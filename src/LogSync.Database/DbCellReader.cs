using System.Data.Common;
using System.Globalization;
using System.Text;

namespace LogSync.Database;

/// <summary>Sütun değerini, satır eşleyicinin kesin anlayacağı metne çevirir (tarihler ISO, sayılar kültürsüz).</summary>
internal static class DbCellReader
{
    public const string Unreadable = "[okunamadı]";
    private const int ChunkSize = 8 * 1024;

    /// <returns>NULL için null.</returns>
    public static string? Read(DbDriver driver, DbDataReader reader, int ordinal, int maxChars, out bool truncated, out bool failed)
    {
        truncated = failed = false;
        try
        {
            if (reader.IsDBNull(ordinal)) return null;
            var type = reader.GetFieldType(ordinal);
            if (type == typeof(byte[])) return ReadBinary(reader, ordinal, maxChars, out truncated);
            (var text, truncated) = type == typeof(string)
                ? driver.ReadText(reader, ordinal, maxChars)
                : Limit(Format(driver.ReadValue(reader, ordinal)), maxChars);
            return text;
        }
        // Tek hücrenin desteklenmeyen türü (UDT, uzamsal…) satırı düşürmesin; bağlantı hataları yukarı çıkar.
        catch (Exception ex) when (ex is InvalidCastException or OverflowException or FormatException or NotSupportedException
                                       or ArgumentException or FileNotFoundException or TypeLoadException)
        {
            truncated = false;
            failed = true;
            return Unreadable;
        }
    }

    public static string Format(object value) => value switch
    {
        DateTime { Kind: DateTimeKind.Utc } d => Format(new DateTimeOffset(d)),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset o => o.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.############################", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        byte[] b => FormatBytes(b, false),
        Array a => string.Join(", ", a.Cast<object?>().Select(x => x is null ? "null" : Format(x))),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    public static (string Text, bool Truncated) Limit(string text, int maxChars) =>
        text.Length <= maxChars ? (text, false) : (Cut(text, maxChars), true);

    public static (string Text, bool Truncated) ReadLimited(Func<char[], int, int, int> read, int maxChars)
    {
        var buffer = new char[ChunkSize];
        var sb = new StringBuilder();
        while (sb.Length <= maxChars)
        {
            int n = read(buffer, 0, Math.Min(buffer.Length, maxChars + 1 - sb.Length));
            if (n <= 0) return (sb.ToString(), false);
            sb.Append(buffer, 0, n);
        }
        return (Cut(sb.ToString(), maxChars), true);
    }

    // Emoji gibi iki parçalı karakterin ortasından kesme.
    private static string Cut(string text, int length) =>
        text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    private static string ReadBinary(DbDataReader reader, int ordinal, int maxBytes, out bool truncated)
    {
        using var data = new MemoryStream();
        var buffer = new byte[ChunkSize];
        while (data.Length <= maxBytes)
        {
            int wanted = (int)Math.Min(buffer.Length, maxBytes + 1 - data.Length);
            int n = (int)reader.GetBytes(ordinal, data.Length, buffer, 0, wanted);
            if (n <= 0) break;
            data.Write(buffer, 0, n);
        }
        truncated = data.Length > maxBytes;
        if (truncated) data.SetLength(maxBytes);
        return FormatBytes(data.ToArray(), truncated);
    }

    /// <summary>UTF-8 metin saklayan BLOB metin olarak, kısa ikili değer (RAW kimlik) hex olarak gösterilir.</summary>
    internal static string FormatBytes(byte[] bytes, bool truncated)
    {
        try
        {
            var chars = new char[bytes.Length];
            int count = new UTF8Encoding(false, true).GetDecoder().GetChars(bytes, 0, bytes.Length, chars, 0, flush: !truncated);
            if (!chars.AsSpan(0, count).ContainsAnyInRange('\0', '\u0008')) return new string(chars, 0, count);
        }
        catch (DecoderFallbackException)
        {
        }
        return bytes.Length <= 64
            ? Convert.ToHexString(bytes)
            : string.Create(CultureInfo.InvariantCulture, $"[ikili veri: {bytes.Length}{(truncated ? "+" : "")} bayt]");
    }
}
