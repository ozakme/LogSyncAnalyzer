using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// OkHttp dökümü: "Start time:" satırı zamanı verir; "--> METHOD URL" … "--> END" request,
/// "&lt;-- 200 URL (Nms)" … "&lt;-- END HTTP" response. Response zamanı, aynı URL'deki bekleyen
/// request zamanı + süre; o yoksa "Date:" başlığı.
/// </summary>
public sealed class OkHttpParser : LogParserBase
{
    private const string StartTimePrefix = "Start time:";

    public override string Name => "OkHttp";
    public override string Format => "okhttp";

    public override int Score(FileProbe probe)
    {
        int starts = 0;
        foreach (var line in ProbeLines.Lines(probe))
        {
            var t = line.TrimStart();
            if (t.StartsWith(StartTimePrefix, StringComparison.OrdinalIgnoreCase) || OkHttpLines.RequestStart().IsMatch(t)
                || OkHttpLines.ResponseStart().IsMatch(t))
                starts++;
            if (starts >= 2) return 85;
        }
        return starts > 0 ? 70 : 0;
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new LineReader(stream, context.Encoding);
        var pending = new List<(string Url, DateTimeOffset? Ts)>();
        DateTimeOffset? lastStart = null;
        HttpBlock? block = null;
        DateTimeOffset? blockTs = null;
        long sequence = 0;
        bool sawEntry = false;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if ((reader.LineNumber & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var t = line.TrimStart();

            HttpBlock? started = null;
            bool isStartTime = t.StartsWith(StartTimePrefix, StringComparison.OrdinalIgnoreCase);
            if (!isStartTime && OkHttpLines.IsStart(t)) started = OkHttpLines.TryStart(t);

            if (block is not null && (started is not null || isStartTime))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return Finish(block, blockTs) with { Sequence = sequence++ };
                block = null;
            }

            if (isStartTime)
            {
                lastStart = TimestampParser.Parse(t[StartTimePrefix.Length..]) ?? lastStart;
                continue;
            }

            if (started is not null)
            {
                block = started;
                block.Append(line);
                sawEntry = true;
                blockTs = StartTimestamp(block, pending, lastStart);
                continue;
            }

            if (block is not null)
            {
                block.Append(line);
                if (block.IsEnd(t))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return Finish(block, blockTs) with { Sequence = sequence++ };
                    block = null;
                }
                continue;
            }

            if (t.Length > 0 && t.AsSpan().Trim("-=*").Length > 0 && (sawEntry || !ProbeLines.IsBanner(t))) diagnostics.AddSkipped();
            progress.Update();
        }

        if (block is not null) yield return Finish(block, blockTs) with { Sequence = sequence };
        progress.Complete();

        LogEntry Finish(HttpBlock b, DateTimeOffset? ts)
        {
            progress.Update();
            string body = b.Body.ToString();
            if (b.Direction == LogDirection.Response && ts is null)
                ts = DateHeader(body);
            return HttpEntryBuilder.Build(b.Direction, body, Format, context, diagnostics, ts, b.Method, b.Url, b.Status, b.DurationMs);
        }
    }

    /// <summary>Request için son "Start time"; response için eşleşen bekleyen request zamanı + süre.</summary>
    private static DateTimeOffset? StartTimestamp(HttpBlock block, List<(string Url, DateTimeOffset? Ts)> pending, DateTimeOffset? lastStart)
    {
        if (block.Direction == LogDirection.Request)
        {
            pending.Add((block.Url ?? string.Empty, lastStart));
            if (pending.Count > 1000) pending.RemoveAt(0);
            return lastStart;
        }

        int idx = block.Failed
            ? pending.Count - 1
            : pending.FindIndex(p => string.Equals(p.Url, block.Url, StringComparison.Ordinal));
        if (idx < 0) return null;
        var (url, ts) = pending[idx];
        pending.RemoveAt(idx);
        if (block.Failed) block.Url = url;
        return ts is { } start && block.DurationMs is { } ms ? start.AddMilliseconds(ms) : ts;
    }

    private static DateTimeOffset? DateHeader(string body)
    {
        foreach (var raw in body.Split('\n'))
        {
            var l = raw.Trim();
            if (l.StartsWith("Date:", StringComparison.OrdinalIgnoreCase)) return TimestampParser.Parse(l[5..]);
        }
        return null;
    }
}
