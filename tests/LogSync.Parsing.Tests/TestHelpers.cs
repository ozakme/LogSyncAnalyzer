using System.Text;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;

namespace LogSync.Parsing.Tests;

internal static class TestHelpers
{
    public static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static (List<LogEntry> Entries, ParseDiagnostics Diagnostics) Parse(
        LogParserBase parser, string content, string path = @"C:\mem\sample.log", Encoding? encoding = null)
    {
        encoding ??= Utf8;
        var diagnostics = new ParseDiagnostics();
        using var stream = new MemoryStream(encoding.GetBytes(content));
        var entries = parser.Parse(stream, new ParseContext(path, encoding), diagnostics, CancellationToken.None).ToList();
        return (entries, diagnostics);
    }

    public static FileProbe Probe(string content, string path = @"C:\mem\sample.log")
        => new(path, content, Utf8);

    /// <summary>Geçici dosya; Dispose'da silinir.</summary>
    public sealed class TempFile : IDisposable
    {
        public TempFile(string content, string extension, Encoding? encoding = null)
            : this((encoding ?? Utf8).GetBytes(content), extension)
        {
        }

        public TempFile(byte[] bytes, string extension)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"logsync-test-{Guid.NewGuid():N}{extension}");
            File.WriteAllBytes(Path, bytes);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { File.Delete(Path); } catch (IOException) { }
        }
    }
}

/// <summary>Belirli bir bayt sınırının ötesi okunmaya çalışılırsa hata fırlatan akış (akış testi için).</summary>
internal sealed class TrapStream(byte[] data, long limit) : Stream
{
    private long _position;

    public long MaxPositionRead { get; private set; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_position >= limit) throw new InvalidOperationException($"Akışın {limit}. baytından ötesi okundu.");
        int n = (int)Math.Min(count, Math.Min(limit, data.Length) - _position);
        if (n <= 0) return 0;
        Array.Copy(data, _position, buffer, offset, n);
        _position += n;
        MaxPositionRead = _position;
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
