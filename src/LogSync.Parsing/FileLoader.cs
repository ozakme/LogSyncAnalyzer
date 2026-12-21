using System.Buffers;
using System.Text;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing;

/// <summary>
/// Uygulamanın dosya açma giriş noktası: kodlamayı tespit eder, ilk 64 KB'lık probe ile parser seçer
/// ve kayıtları tembel (akış halinde) üreten bir <see cref="ParsedFile"/> döner.
/// </summary>
public sealed class FileLoader(ParserRegistry? registry = null)
{
    private readonly ParserRegistry _registry = registry ?? ParserRegistry.Default;

    public ParserRegistry Registry => _registry;

    /// <summary>Dosyayı inceler (yalnızca ilk 64 KB okunur) ve parser'ı seçer.</summary>
    public ParsedFile Open(string path) => Open(path, parserName: null);

    /// <param name="parserName">Verilirse otomatik seçim yerine bu parser kullanılır.</param>
    public ParsedFile Open(string path, string? parserName)
    {
        string fullPath = Path.GetFullPath(path);
        using var stream = OpenShared(fullPath);
        long length = stream.Length;

        var buffer = ArrayPool<byte>.Shared.Rent(EncodingDetector.SampleSize);
        FileProbe probe;
        EncodingDetection detection;
        try
        {
            int read = EncodingDetector.ReadUpTo(stream, buffer, EncodingDetector.SampleSize);
            detection = EncodingDetector.Detect(buffer.AsSpan(0, read), isCompleteFile: read < EncodingDetector.SampleSize);
            int skip = detection.PreambleLength;
            string head = detection.Encoding.GetString(buffer, skip, read - skip);
            probe = new FileProbe(fullPath, head, detection.Encoding);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        ILogParser parser = parserName is not null
            ? _registry.Find(parserName) ?? throw new ArgumentException($"Parser bulunamadı: {parserName}", nameof(parserName))
            : _registry.Select(probe);

        return new ParsedFile(fullPath, length, detection, parser);
    }

    /// <summary>Yazılmaya devam eden logları da okuyabilmek için paylaşımlı açar.</summary>
    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
}

/// <summary>Açılmış (henüz okunmamış) dosya. <see cref="Entries"/> her çağrıda dosyayı baştan okur.</summary>
public sealed class ParsedFile
{
    internal ParsedFile(string path, long length, EncodingDetection detection, ILogParser parser)
    {
        Path = path;
        Length = length;
        Detection = detection;
        Parser = parser;
    }

    public string Path { get; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public long Length { get; }
    public EncodingDetection Detection { get; }
    public Encoding Encoding => Detection.Encoding;
    public ILogParser Parser { get; }
    public string ParserName => Parser.Name;

    /// <summary>Son (ya da süren) <see cref="Entries"/> numaralandırmasının sayaçları.</summary>
    public ParseDiagnostics Diagnostics { get; private set; } = new();

    public int ErrorCount => Diagnostics.ErrorCount;
    public int SkippedCount => Diagnostics.SkippedLines;

    /// <summary>
    /// Kayıtları akış halinde üretir. SourcePath, Sequence (parser atamadıysa), Format, BodyLength
    /// ve boş Summary yedeği (gövdenin ilk boş olmayan satırı, ≤160) burada tamamlanır.
    /// </summary>
    public IEnumerable<LogEntry> Entries(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var diagnostics = new ParseDiagnostics();
        Diagnostics = diagnostics;
        return Enumerate(diagnostics, progress, cancellationToken);
    }

    private IEnumerable<LogEntry> Enumerate(ParseDiagnostics diagnostics, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var stream = FileLoader.OpenShared(Path);
        var context = new ParseContext(Path, Encoding, progress);
        var entries = Parser is LogParserBase typed
            ? typed.Parse(stream, context, diagnostics, cancellationToken)
            : Parser.Parse(stream, context, cancellationToken);
        string? format = (Parser as LogParserBase)?.Format;

        long index = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return Complete(entry, index++, format);
        }
    }

    private LogEntry Complete(LogEntry entry, long index, string? format)
    {
        string summary = entry.Summary;
        if (string.IsNullOrWhiteSpace(summary)) summary = TextUtil.FirstNonEmptyLine(entry.Body);
        else if (summary.Length > TextUtil.SummaryMax || summary.AsSpan().IndexOfAny('\r', '\n') >= 0) summary = TextUtil.OneLine(summary);

        bool needsFix = entry.SourcePath != Path
                        || (entry.Sequence == 0 && index != 0)
                        || entry.BodyLength != entry.Body.Length
                        || !ReferenceEquals(summary, entry.Summary)
                        || (format is not null && entry.Format == "text" && format != "text");
        if (!needsFix) return entry;

        return entry with
        {
            SourcePath = Path,
            Sequence = entry.Sequence == 0 && index != 0 ? index : entry.Sequence,
            BodyLength = entry.Body.Length,
            Summary = summary,
            Format = format is not null && entry.Format == "text" ? format : entry.Format,
        };
    }
}
