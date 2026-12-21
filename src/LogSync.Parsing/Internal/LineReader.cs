using System.Text;

namespace LogSync.Parsing.Internal;

/// <summary>
/// Satır okuyucu: tek satır ileri bakma (peek), NUL karakteri ve ANSI dizisi temizliği.
/// Dosyanın tamamını belleğe almaz.
/// </summary>
internal sealed class LineReader : IDisposable
{
    public const int BufferSize = 64 * 1024;

    private readonly TextReader _reader;
    private string? _peeked;
    private bool _hasPeeked;

    public LineReader(Stream stream, Encoding encoding)
        : this(new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true, BufferSize, leaveOpen: true))
    {
    }

    public LineReader(TextReader reader) => _reader = reader;

    /// <summary>Son okunan satırın 1 tabanlı numarası.</summary>
    public long LineNumber { get; private set; }

    public string? ReadLine()
    {
        string? line;
        if (_hasPeeked)
        {
            _hasPeeked = false;
            line = _peeked;
            _peeked = null;
        }
        else
        {
            line = ReadClean();
        }
        if (line is not null) LineNumber++;
        return line;
    }

    public string? PeekLine()
    {
        if (!_hasPeeked)
        {
            _peeked = ReadClean();
            _hasPeeked = true;
        }
        return _peeked;
    }

    private string? ReadClean()
    {
        var line = _reader.ReadLine();
        if (line is null) return null;
        if (line.Contains('\0')) line = line.Replace("\0", "");
        if (line.Contains('\x1B')) line = TextUtil.StripAnsi(line);
        return line;
    }

    public void Dispose() => _reader.Dispose();
}
