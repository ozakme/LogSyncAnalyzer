using LogSync.Core.Abstractions;
using LogSync.Core.Models;

namespace LogSync.Parsing;

/// <summary>
/// v5 parser'larının ortak tabanı. <see cref="ILogParser.Parse"/> sözleşmesine ek olarak
/// hata sayaçlarını taşıyan bir aşırı yükleme sunar (Core'daki ParseContext'te bu alan yok).
/// </summary>
public abstract class LogParserBase : ILogParser
{
    public abstract string Name { get; }

    /// <summary>Ürettiği kayıtların <see cref="LogEntry.Format"/> değeri.</summary>
    public abstract string Format { get; }

    public abstract int Score(FileProbe probe);

    public IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, CancellationToken cancellationToken)
        => Parse(stream, context, new ParseDiagnostics(), cancellationToken);

    public abstract IEnumerable<LogEntry> Parse(
        Stream stream, ParseContext context, ParseDiagnostics diagnostics, CancellationToken cancellationToken);

    protected static bool HasExtension(FileProbe probe, string extension)
        => probe.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
