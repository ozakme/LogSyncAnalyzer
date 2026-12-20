using System.Text;
using System.Text.RegularExpressions;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// Son çare metin parser'ı: zaman damgasıyla başlayan satır yeni kayıt, diğer satırlar önceki kaydın
/// devamı. Hiç zaman damgası yoksa her boş olmayan satır ayrı kayıttır (Timestamp = null).
/// </summary>
public sealed partial class GenericTextParser : LogParserBase
{
    private const int MaxLinesPerEntry = 5000;
    private const int MaxCharsPerEntry = 4 * 1024 * 1024;

    // yyyy-MM-dd HH:mm:ss[.fff][Z|+03:00] ya da dd.MM.yyyy HH:mm:ss; isteğe bağlı köşeli parantez.
    [GeneratedRegex(@"^\[?(\d{4}[-/.]\d{2}[-/.]\d{2}[ T]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,7})?(?:\s?(?:Z|[+-]\d{2}:?\d{2}|UTC|GMT))?|\d{2}[./-]\d{2}[./-]\d{4}[ T]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,7})?)\]?(?=\s|$|[|;,\]])\s*(.*)$",
        RegexOptions.CultureInvariant, 250)]
    private static partial Regex TimestampLineRegex();

    [GeneratedRegex(@"(?<![A-Za-z])(TRACE|DEBUG|INFO|NOTICE|WARN|WARNING|ERROR|ERR|SEVERE|FATAL|CRITICAL|VERBOSE)(?![A-Za-z])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 250)]
    private static partial Regex LevelTagRegex();

    public override string Name => "GenericText";
    public override string Format => "text";

    public override int Score(FileProbe probe)
    {
        foreach (var line in ProbeLines.Lines(probe, 40))
            if (TimestampLineRegex().IsMatch(line)) return 10;
        return 1;
    }

    private sealed class Current
    {
        public StringBuilder Body { get; } = new();
        public DateTimeOffset? Timestamp { get; init; }
        public LogLevel Level { get; init; }
        public string Summary { get; init; } = string.Empty;
        public int Lines { get; set; }
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new LineReader(stream, context.Encoding);
        Current? current = null;
        bool timestamped = false, seenEntry = false;
        long sequence = 0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if ((reader.LineNumber & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            bool blank = line.Trim().Length == 0;
            if (!seenEntry && (blank || ProbeLines.IsBanner(line)))
            {
                if (!blank) diagnostics.AddSkipped();
                continue;
            }

            var m = blank ? Match.Empty : TimestampLineRegex().Match(line);
            Current? started = null;
            if (m.Success && TimestampParser.TryParse(m.Groups[1].Value, out var ts))
            {
                timestamped = true;
                started = Start(line, ts, m.Groups[2].Value);
            }
            else if (current is not null && timestamped && current.Lines < MaxLinesPerEntry && current.Body.Length < MaxCharsPerEntry)
            {
                current.Body.Append('\n').Append(line);
                current.Lines++;
                continue;
            }
            else if (!blank)
            {
                started = Start(line, null, line);
            }
            else continue;

            seenEntry = true;
            if (current is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Update();
                yield return Build(current) with { Sequence = sequence++ };
            }
            current = started;
        }

        if (current is not null) yield return Build(current) with { Sequence = sequence };
        progress.Complete();

        LogEntry Build(Current c)
        {
            string body = c.Body.ToString().TrimEnd();
            var level = c.Level;
            if (level < LogLevel.Error && c.Lines > 1 && StatusCodeExtractor.FindExceptionName(body) is not null)
                level = LogLevel.Error;
            return new LogEntry
            {
                SourcePath = context.SourcePath,
                Timestamp = c.Timestamp,
                Level = level,
                Format = Format,
                Summary = TextUtil.OneLine(c.Summary.Length > 0 ? c.Summary : body),
                Body = body,
                BodyLength = body.Length,
                Identifiers = IdentifierExtractor.Extract(body, diagnostics),
            };
        }
    }

    private static Current Start(string line, DateTimeOffset? ts, string rest)
    {
        var level = LogLevel.Info;
        string summary = rest;
        var head = rest.Length > 60 ? rest[..60] : rest;
        var lm = LevelTagRegex().Match(head);
        if (lm.Success)
        {
            var l = LevelDetector.FromName(lm.Groups[1].Value);
            if (l != LogLevel.Unknown) level = l;
            summary = rest[(lm.Index + lm.Length)..].TrimStart(' ', ']', ')', ':', '-', '|');
            if (summary.Length == 0) summary = rest;
        }
        var c = new Current { Timestamp = ts, Level = level, Summary = summary, Lines = 1 };
        c.Body.Append(line);
        return c;
    }
}
