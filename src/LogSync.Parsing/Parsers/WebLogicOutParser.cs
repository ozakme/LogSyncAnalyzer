using System.Text;
using System.Text.RegularExpressions;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// WebLogic sunucu çıktıları (.out): (A) <c>&lt;Feb 19, 2026 2:08:58,083 PM EET&gt; &lt;Notice&gt; &lt;Stdout&gt; …</c>,
/// (B) ANSI renkli log4j satırları <c>2025-12-29 18:43:16,423 INFO [[ACTIVE] ExecuteThread…] [K=V]… logger: mesaj</c>.
/// Başlık satırı olmayan satırlar (stack trace vb.) önceki kayda eklenir.
/// </summary>
public sealed partial class WebLogicOutParser : LogParserBase
{
    [GeneratedRegex(@"^(?:####)?<([A-Za-z]{3} \d{1,2}, \d{4},? \d{1,2}:\d{2}:\d{2}(?:[,.]\d{1,7})?(?: [AP]M)?(?: [A-Za-z]{2,5}| [+-]\d{2}:?\d{2})?)>\s*(.*)$",
        RegexOptions.CultureInvariant, 250)]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}[,.]\d{1,7})\s+([A-Z]+)\s+\[((?:\[[^\]]*\])?[^\]]*)\]\s*((?:\[[^\]]*\])*)\s*([^\s:][^:]*?):\s?(.*)$",
        RegexOptions.CultureInvariant, 250)]
    private static partial Regex Log4jRegex();

    [GeneratedRegex(@"<([^<>]*)>", RegexOptions.CultureInvariant, 250)]
    private static partial Regex AngleTokenRegex();

    [GeneratedRegex(@"\[([^=\[\]]+)=([^\]]+)\]", RegexOptions.CultureInvariant, 250)]
    private static partial Regex KeyValueRegex();

    public override string Name => "WebLogic";
    public override string Format => "weblogic";

    public override int Score(FileProbe probe)
    {
        int bracket = 0, log4j = 0, tested = 0;
        bool weblogicHint = probe.Head.Contains("weblogic", StringComparison.OrdinalIgnoreCase)
                            || probe.Head.Contains("ExecuteThread", StringComparison.Ordinal);
        foreach (var line in ProbeLines.Lines(probe, 60))
        {
            tested++;
            if (BracketRegex().IsMatch(line)) bracket++;
            else if (Log4jRegex().IsMatch(line)) log4j++;
        }
        if (bracket > 0 && bracket * 3 >= tested) return 85;
        if (log4j > 0 && log4j * 3 >= tested && (weblogicHint || HasExtension(probe, ".out"))) return 85;
        return HasExtension(probe, ".out") ? 50 : 0;
    }

    private sealed class Current
    {
        public required string FirstLine { get; init; }
        public StringBuilder Body { get; } = new();
        public DateTimeOffset? Timestamp { get; init; }
        public LogLevel Level { get; init; }
        public string? Tag { get; init; }
        public string? Thread { get; init; }
        public string Summary { get; init; } = string.Empty;
        public string? KeyValues { get; init; }
        public int Lines { get; set; }
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new LineReader(stream, context.Encoding);
        Current? current = null;
        long sequence = 0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if ((reader.LineNumber & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var started = TryStart(line);
            if (started is null)
            {
                if (current is not null && current.Lines < 20000)
                {
                    current.Body.Append('\n').Append(line);
                    current.Lines++;
                }
                else if (line.Trim().Length > 0)
                {
                    // Dosya bir kaydın ortasından başlıyorsa: zamanı bilinmeyen kayıt.
                    if (current is not null)
                    {
                        yield return Build(current) with { Sequence = sequence++ };
                    }
                    current = new Current { FirstLine = line, Level = LogLevel.Info, Summary = line, Lines = 1 };
                    current.Body.Append(line);
                }
                continue;
            }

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
            var ids = new IdentifierSet();
            IdentifierExtractor.ExtractInto(body, ids, diagnostics);
            if (c.KeyValues is not null) AddKeyValues(c.KeyValues, ids);
            var level = c.Level;
            if (level < LogLevel.Error && StatusCodeExtractor.FindExceptionName(body) is not null && c.Lines > 1)
                level = LogLevel.Error;
            return new LogEntry
            {
                SourcePath = context.SourcePath,
                Timestamp = c.Timestamp,
                Level = level,
                Format = Format,
                Summary = TextUtil.OneLine(c.Summary.Length > 0 ? c.Summary : c.FirstLine),
                Body = body,
                BodyLength = body.Length,
                Tag = c.Tag,
                ThreadId = c.Thread,
                Identifiers = ids.ToDictionary(),
            };
        }
    }

    private static Current? TryStart(string line)
    {
        if (line.Length < 20) return null;
        if (line[0] is '<' or '#')
        {
            var m = BracketRegex().Match(line);
            if (!m.Success) return null;
            string rest = m.Groups[2].Value;
            // <Severity> <Subsystem> <MsgId> <mesaj…; iç içe <tarih> <Warning> gibi ikinci seviye de olabilir.
            var level = LogLevel.Info;
            string? subsystem = null;
            int consumed = 0, tokens = 0;
            foreach (Match t in AngleTokenRegex().Matches(rest))
            {
                if (tokens++ >= 8) break;
                var value = t.Groups[1].Value.Trim();
                var l = LevelDetector.FromName(value);
                if (l != LogLevel.Unknown) level = LevelDetector.Max(level, l);
                else if (tokens == 2) subsystem = value;
                if (tokens <= 3) consumed = t.Index + t.Length;
            }
            string message = consumed > 0 && consumed < rest.Length ? rest[consumed..].Trim().TrimStart('<').TrimEnd('>', ' ') : rest;
            var c = new Current
            {
                FirstLine = line,
                Timestamp = TimestampParser.Parse(m.Groups[1].Value),
                Level = level,
                Tag = subsystem,
                Summary = message,
                Lines = 1,
            };
            c.Body.Append(line);
            return c;
        }

        if (char.IsAsciiDigit(line[0]))
        {
            var m = Log4jRegex().Match(line);
            if (!m.Success) return null;
            var level = LevelDetector.FromName(m.Groups[2].Value);
            var c = new Current
            {
                FirstLine = line,
                Timestamp = TimestampParser.Parse(m.Groups[1].Value),
                Level = level == LogLevel.Unknown ? LogLevel.Info : level,
                Thread = m.Groups[3].Value.Trim(),
                KeyValues = m.Groups[4].Value,
                Tag = m.Groups[5].Value.Trim(),
                Summary = m.Groups[6].Value,
                Lines = 1,
            };
            c.Body.Append(line);
            return c;
        }
        return null;
    }

    /// <summary>[ADSL_NO=…][Session=…] çiftleri: bilinen anahtarlar standart kimliklere eşlenir.</summary>
    private static void AddKeyValues(string text, IdentifierSet ids)
    {
        foreach (Match m in KeyValueRegex().Matches(text))
        {
            string key = m.Groups[1].Value.Trim();
            string value = m.Groups[2].Value.Trim();
            if (value.Length == 0 || value.Equals("null", StringComparison.OrdinalIgnoreCase)) continue;
            string upper = key.ToUpperInvariant();
            if (upper.Contains("DSL")) ids.Add(IdentifierKeys.Xdsl, value);
            else if (upper is "TCKN" or "TC_KIMLIK_NO" or "IDENTITY_NO")
            {
                if (IdentifierExtractor.IsValidTckn(value)) ids.Add(IdentifierKeys.Tckn, value);
            }
            else if (upper is "GSM" or "MSISDN") ids.Add(IdentifierKeys.Gsm, IdentifierExtractor.NormalizeGsm(value) ?? value);
            else if (upper.Replace("_", "") == "TRANSACTIONID") ids.Add(IdentifierKeys.TransactionId, value);
            else ids.Add(key, value);
        }
    }
}
