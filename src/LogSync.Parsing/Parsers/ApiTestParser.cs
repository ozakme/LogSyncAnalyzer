using System.Text.RegularExpressions;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// Mobil API test dökümü: "------------Request------------" / "------------Response------------"
/// blokları. Request zamanı "Time:", response zamanı "EndTime:" (yoksa "StartTime:").
/// </summary>
public sealed partial class ApiTestParser : LogParserBase
{
    [GeneratedRegex(@"^\s*-{3,}\s*(Request|Response)\s*-{3,}\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex SeparatorRegex();

    [GeneratedRegex(@"^\s*Time:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"StartTime:\s*(.+?)\s+EndTime:\s*(.+?)(?:\s+Duration:\s*([\d.,]+))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex TimingRegex();

    [GeneratedRegex(@"Method:\s*(GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex MethodRegex();

    [GeneratedRegex(@"URL:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^\s*(?:HTTP\s+)?Status(?:\s*Code)?\s*[:=]\s*(\d{3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex StatusRegex();

    public override string Name => "ApiTest";
    public override string Format => "apitest";

    public override int Score(FileProbe probe)
    {
        foreach (var line in ProbeLines.Lines(probe, 100))
            if (SeparatorRegex().IsMatch(line)) return 90;
        return 0;
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new LineReader(stream, context.Encoding);
        List<string>? block = null;
        bool isRequest = false;
        long sequence = 0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if ((reader.LineNumber & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var sep = SeparatorRegex().Match(line);
            if (!sep.Success)
            {
                if (block is not null) block.Add(line);
                else if (line.Trim().Length > 0) diagnostics.AddSkipped();
                continue;
            }

            if (block is not null && Build(block, isRequest, context, diagnostics) is { } entry)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Update();
                yield return entry with { Sequence = sequence++ };
            }
            block = [];
            isRequest = sep.Groups[1].Value.Equals("Request", StringComparison.OrdinalIgnoreCase);
        }

        if (block is not null && Build(block, isRequest, context, diagnostics) is { } last)
            yield return last with { Sequence = sequence };
        progress.Complete();
    }

    private LogEntry? Build(List<string> lines, bool isRequest, ParseContext context, ParseDiagnostics diagnostics)
    {
        int first = lines.FindIndex(l => l.Trim().Length > 0);
        if (first < 0) return null;
        int last = lines.FindLastIndex(l => l.Trim().Length > 0);
        string body = string.Join('\n', lines.GetRange(first, last - first + 1));

        DateTimeOffset? ts = null;
        string? status = null;
        long? durationMs = null;
        foreach (var l in lines)
        {
            if (isRequest && ts is null && TimeRegex().Match(l) is { Success: true } tm)
                ts = TimestampParser.Parse(tm.Groups[1].Value);
            if (!isRequest && ts is null && TimingRegex().Match(l) is { Success: true } timing)
            {
                ts = TimestampParser.Parse(timing.Groups[2].Value) ?? TimestampParser.Parse(timing.Groups[1].Value);
                if (double.TryParse(timing.Groups[3].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                    durationMs = (long)Math.Round(seconds * 1000);
            }
            if (!isRequest && status is null && StatusRegex().Match(l) is { Success: true } sm) status = sm.Groups[1].Value;
        }

        string? method = MethodRegex().Match(body) is { Success: true } mm ? mm.Groups[1].Value.ToUpperInvariant() : null;
        string? url = UrlRegex().Match(body) is { Success: true } um ? um.Groups[1].Value : null;
        return HttpEntryBuilder.Build(isRequest ? LogDirection.Request : LogDirection.Response, body, Format, context,
            diagnostics, ts, method, url, status, durationMs);
    }
}
