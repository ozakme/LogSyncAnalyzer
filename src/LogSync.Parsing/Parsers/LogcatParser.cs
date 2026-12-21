using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// Android logcat: threadtime / time / brief / process / tag / long / Android Studio biçimleri ve
/// JSON satırları (<c>{"date":…,"tid":…,"tag":…,"message":…}</c>).
/// Bölünmüş uzun mesajlar birleştirilir (aynı TID+tag+seviye ve aynı zaman ya da ≤1 sn içinde
/// ~4 KB'lık parça devamı). Logcat içindeki OkHttp satırları TID bazında toplanıp Request/Response olur.
/// Yılı olmayan biçimlerde yıl, dosyanın son değiştirilme tarihinden alınır.
/// </summary>
public sealed partial class LogcatParser : LogParserBase
{
    private const string L = "[VDIWEFAS]";
    private const int ChunkContinuationLength = 1000;
    private const int MaxLinesPerEntry = 5000;

    [GeneratedRegex(@"^(?:(\d{4})-)?(\d{2}-\d{2})\s+(\d{2}:\d{2}:\d{2}\.\d{3,6})\s+(\d+)\s+(\d+)\s+(" + L + @")\s+(.*?)\s*:(?:\s(.*))?$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ThreadtimeRegex();

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})\s+(\d{2}:\d{2}:\d{2}\.\d{3})\s+(\d+)-(\d+)/(\S+)\s+(" + L + @")/(.+?):\s?(.*)$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex StudioOldRegex();

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})\s+(\d{2}:\d{2}:\d{2}\.\d{3})\s+(\d+)-(\d+)\s+(\S+)\s+(?:(\S+)\s+)?(" + L + @")\s+(.*)$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex StudioNewRegex();

    [GeneratedRegex(@"^(\d{2}-\d{2})\s+(\d{2}:\d{2}:\d{2}\.\d{3})\s+(" + L + @")/(.+?)\(\s*(\d+)\):\s?(.*)$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"^(" + L + @")/(.+?)\(\s*(\d+)\):\s?(.*)$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex BriefRegex();

    [GeneratedRegex(@"^(" + L + @")\(\s*(\d+)\)\s(.*?)\s+\((\S+)\)\s*$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ProcessRegex();

    [GeneratedRegex(@"^(" + L + @")/([^:(\s][^:(]*?)\s*:\s?(.*)$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"^\[\s*(\d{2}-\d{2})\s+(\d{2}:\d{2}:\d{2}\.\d{3})\s+(\d+):\s*(\w+)\s+(" + L + @")/(.+?)\s*\]$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex LongHeaderRegex();

    [GeneratedRegex(@"^-+\s*beginning of\s", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 250)]
    private static partial Regex BeginningRegex();

    public override string Name => "Logcat";
    public override string Format => "logcat";

    public override int Score(FileProbe probe)
    {
        int tested = 0, matched = 0;
        foreach (var raw in ProbeLines.Lines(probe, 80))
        {
            var line = raw.Trim();
            if (ProbeLines.IsBanner(line)) continue;
            if (BeginningRegex().IsMatch(line)) return 85;
            tested++;
            if (IsJsonLine(line) || ThreadtimeRegex().IsMatch(line) || StudioOldRegex().IsMatch(line)
                || StudioNewRegex().IsMatch(line) || TimeRegex().IsMatch(line) || LongHeaderRegex().IsMatch(line)
                || BriefRegex().IsMatch(line) || ProcessRegex().IsMatch(line) || TagRegex().IsMatch(line))
                matched++;
            if (tested >= 40) break;
        }
        if (matched == 0) return 0;
        return matched * 2 >= tested ? 85 : 0;
    }

    private static bool IsJsonLine(string line)
        => line.StartsWith('{') && line.Contains("\"message\"", StringComparison.Ordinal)
           && (line.Contains("\"date\"", StringComparison.Ordinal) || line.Contains("\"tag\"", StringComparison.Ordinal));

    private sealed record LogcatLine(DateTimeOffset? Timestamp, string? Pid, string? Tid, LogLevel Level, string? Tag, string Message, string Raw);

    private sealed class Pending
    {
        public required LogcatLine First { get; init; }
        public StringBuilder Body { get; } = new();
        public DateTimeOffset? LastTimestamp { get; set; }
        public int LastMessageLength { get; set; }
        public int Lines { get; set; }
        /// <summary>Kutu çizgisi olmayan ilk mesaj (Netmera kutularında ilk satır yalnız "╔═══").</summary>
        public string? Summary { get; set; }
    }

    private sealed class OpenHttp
    {
        public required HttpBlock Block { get; init; }
        public required LogcatLine First { get; init; }
        public long Order { get; init; }
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new LineReader(stream, context.Encoding);
        var yearInfo = YearContext.For(context.SourcePath);
        var open = new Dictionary<string, OpenHttp>(StringComparer.Ordinal);
        Pending? pending = null;
        (string Md, string Time, string Pid, string Tid, LogLevel Level, string Tag)? longHeader = null;
        long sequence = 0, order = 0;
        bool seenEntry = false;
        var ready = new List<LogEntry>(4);

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if ((reader.LineNumber & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Update();
            }

            if (line.Length == 0 || line.Trim().Length == 0)
            {
                longHeader = null;
                continue;
            }
            if (!seenEntry && ProbeLines.IsBanner(line)) continue;
            if (BeginningRegex().IsMatch(line)) continue;

            LogcatLine? parsed;
            var lh = LongHeaderRegex().Match(line);
            if (lh.Success)
            {
                longHeader = (lh.Groups[1].Value, lh.Groups[2].Value, lh.Groups[3].Value, lh.Groups[4].Value,
                    LevelDetector.FromLogcat(lh.Groups[5].Value[0]), lh.Groups[6].Value.Trim());
                continue;
            }
            if (longHeader is { } h)
            {
                parsed = new LogcatLine(yearInfo.MonthDay(h.Md, h.Time), h.Pid, h.Tid, h.Level, h.Tag, line, line);
            }
            else
            {
                parsed = ParseLine(line, yearInfo, diagnostics);
            }

            if (parsed is null)
            {
                // Başlıksız satır: açık kaydın devamı.
                if (pending is not null)
                {
                    pending.Body.Append('\n').Append(line);
                    pending.Lines++;
                }
                else
                {
                    seenEntry = true;
                    pending = new Pending { First = new LogcatLine(null, null, null, LogLevel.Info, null, line, line), Lines = 1 };
                    pending.Body.Append(line);
                }
                continue;
            }

            seenEntry = true;
            HandleLine(parsed, ready);
            foreach (var e in ready)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return e with { Sequence = sequence++ };
            }
            ready.Clear();
        }

        if (pending is not null) ready.Add(BuildNormal(pending));
        foreach (var o in open.Values.OrderBy(o => o.Order)) ready.Add(BuildHttp(o));
        foreach (var e in ready)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return e with { Sequence = sequence++ };
        }
        progress.Complete();

        void HandleLine(LogcatLine l, List<LogEntry> output)
        {
            string msg = OkHttpLines.StripDecoration(l.Message);
            string key = $"{l.Pid}/{l.Tid}/{l.Tag}";
            HttpBlock? started = OkHttpLines.IsStart(msg) ? OkHttpLines.TryStart(msg) : null;

            if (open.TryGetValue(key, out var current))
            {
                if (started is null)
                {
                    current.Block.Append(msg);
                    if (current.Block.IsEnd(msg) || current.Block.LineCount >= MaxLinesPerEntry)
                    {
                        open.Remove(key);
                        output.Add(BuildHttp(current));
                    }
                    return;
                }
                open.Remove(key);
                output.Add(BuildHttp(current));
            }

            if (started is not null)
            {
                started.Append(msg);
                open[key] = new OpenHttp { Block = started, First = l, Order = order++ };
                return;
            }

            if (pending is not null && CanMerge(pending, l))
            {
                pending.Body.Append('\n').Append(l.Raw);
                pending.Lines++;
                pending.LastTimestamp = l.Timestamp;
                pending.Summary ??= Meaningful(msg);
                pending.LastMessageLength = l.Message.Length;
                return;
            }

            if (pending is not null) output.Add(BuildNormal(pending));
            pending = new Pending { First = l, LastTimestamp = l.Timestamp, LastMessageLength = l.Message.Length, Lines = 1, Summary = Meaningful(msg) };
            pending.Body.Append(l.Raw);
        }

        LogEntry BuildNormal(Pending p)
        {
            string body = p.Body.ToString();
            var f = p.First;
            string summary = p.Summary ?? (f.Message.Trim().Length > 0 ? f.Message : f.Tag ?? body);
            return new LogEntry
            {
                SourcePath = context.SourcePath,
                Timestamp = f.Timestamp,
                Level = f.Level,
                Format = Format,
                Summary = TextUtil.OneLine(summary),
                Body = body,
                BodyLength = body.Length,
                Tag = f.Tag,
                ThreadId = f.Tid,
                Identifiers = IdentifierExtractor.Extract(body, diagnostics),
            };
        }

        LogEntry BuildHttp(OpenHttp o)
        {
            var b = o.Block;
            return HttpEntryBuilder.Build(b.Direction, b.Body.ToString(), Format, context, diagnostics, o.First.Timestamp,
                b.Method, b.Url, b.Status, b.DurationMs, threadId: o.First.Tid, tag: o.First.Tag, baseLevel: o.First.Level);
        }
    }

    private static string? Meaningful(string message) => string.IsNullOrWhiteSpace(message) ? null : message;

    private static bool CanMerge(Pending p, LogcatLine l)
    {
        var f = p.First;
        if (p.Lines >= MaxLinesPerEntry) return false;
        if (f.Tid != l.Tid || f.Pid != l.Pid || f.Tag != l.Tag || f.Level != l.Level) return false;
        if (p.LastTimestamp == l.Timestamp) return true;
        // ~4 KB sınırında bölünmüş uzun mesajın devamı: zaman birkaç ms kayabilir.
        return p.LastTimestamp is { } a && l.Timestamp is { } b && (b - a).Duration() <= TimeSpan.FromSeconds(1)
               && p.LastMessageLength >= ChunkContinuationLength;
    }

    private static LogcatLine? ParseLine(string line, YearContext year, ParseDiagnostics diagnostics)
    {
        if (line[0] == '{' && IsJsonLine(line)) return ParseJsonLine(line, diagnostics);

        if (char.IsAsciiDigit(line[0]))
        {
            var m = ThreadtimeRegex().Match(line);
            if (m.Success)
            {
                DateTimeOffset? ts = m.Groups[1].Success
                    ? TimestampParser.Parse($"{m.Groups[1].Value}-{m.Groups[2].Value} {m.Groups[3].Value}")
                    : year.MonthDay(m.Groups[2].Value, m.Groups[3].Value);
                return new LogcatLine(ts, m.Groups[4].Value, m.Groups[5].Value, LevelDetector.FromLogcat(m.Groups[6].Value[0]),
                    m.Groups[7].Value.Trim(), m.Groups[8].Value, line);
            }
            m = StudioOldRegex().Match(line);
            if (m.Success)
                return new LogcatLine(TimestampParser.Parse($"{m.Groups[1].Value} {m.Groups[2].Value}"), m.Groups[3].Value,
                    m.Groups[4].Value, LevelDetector.FromLogcat(m.Groups[6].Value[0]), m.Groups[7].Value.Trim(), m.Groups[8].Value, line);
            m = StudioNewRegex().Match(line);
            if (m.Success)
                return new LogcatLine(TimestampParser.Parse($"{m.Groups[1].Value} {m.Groups[2].Value}"), m.Groups[3].Value,
                    m.Groups[4].Value, LevelDetector.FromLogcat(m.Groups[7].Value[0]), m.Groups[5].Value, m.Groups[8].Value, line);
            m = TimeRegex().Match(line);
            if (m.Success)
                return new LogcatLine(year.MonthDay(m.Groups[1].Value, m.Groups[2].Value), m.Groups[5].Value, null,
                    LevelDetector.FromLogcat(m.Groups[3].Value[0]), m.Groups[4].Value.Trim(), m.Groups[6].Value, line);
            return null;
        }

        var b = BriefRegex().Match(line);
        if (b.Success)
            return new LogcatLine(null, b.Groups[3].Value, null, LevelDetector.FromLogcat(b.Groups[1].Value[0]),
                b.Groups[2].Value.Trim(), b.Groups[4].Value, line);
        var p = ProcessRegex().Match(line);
        if (p.Success)
            return new LogcatLine(null, p.Groups[2].Value, null, LevelDetector.FromLogcat(p.Groups[1].Value[0]),
                p.Groups[4].Value, p.Groups[3].Value, line);
        var t = TagRegex().Match(line);
        if (t.Success)
            return new LogcatLine(null, null, null, LevelDetector.FromLogcat(t.Groups[1].Value[0]), t.Groups[2].Value.Trim(),
                t.Groups[3].Value, line);
        return null;
    }

    private static LogcatLine? ParseJsonLine(string line, ParseDiagnostics diagnostics)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? Str(string name) => root.TryGetProperty(name, out var v)
                ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null
                : null;

            var level = LogLevel.Info;
            if (root.TryGetProperty("priority", out var pr))
            {
                if (pr.ValueKind == JsonValueKind.Number && pr.TryGetInt32(out var pi)) level = LevelDetector.FromAndroidPriority(pi);
                else if (pr.ValueKind == JsonValueKind.String && pr.GetString() is { Length: 1 } pc) level = LevelDetector.FromLogcat(pc[0]);
            }
            else if (Str("level") is { } lv)
            {
                var l = lv.Length == 1 ? LevelDetector.FromLogcat(lv[0]) : LevelDetector.FromName(lv);
                if (l != LogLevel.Unknown) level = l;
            }

            return new LogcatLine(TimestampParser.Parse(Str("date") ?? Str("time") ?? Str("timestamp")), Str("pid"), Str("tid"),
                level, Str("tag"), Str("message") ?? string.Empty, line);
        }
        catch (JsonException)
        {
            diagnostics.AddMalformed("JSON logcat satırı çözülemedi; düz satır olarak alındı.");
            return null;
        }
    }

    /// <summary>Yılı olmayan zaman damgaları için yıl çıkarımı (dosya son değiştirilme tarihi).</summary>
    private sealed class YearContext
    {
        private readonly int _year;
        private readonly DateTime _limit;

        private YearContext(DateTime reference)
        {
            _year = reference.Year;
            _limit = reference.AddDays(2);
        }

        public static YearContext For(string path)
        {
            // Dosya yoksa (ör. bellekteki akış) bugünün yılı kullanılır; saat uydurulmaz, yalnızca yıl.
            var reference = File.Exists(path) ? File.GetLastWriteTime(path) : DateTime.Today;
            return new YearContext(reference);
        }

        public DateTimeOffset? MonthDay(string monthDay, string time)
        {
            if (!TimestampParser.TryParseMonthDay(monthDay, time, _year, out var ts)) return null;
            // Dosya tarihinden sonraya düşen kayıt (yılbaşını aşan log) önceki yıla aittir.
            if (ts.DateTime > _limit && TimestampParser.TryParseMonthDay(monthDay, time, _year - 1, out var prev)) return prev;
            return ts;
        }
    }
}
