using System.Net;
using System.Xml;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// WCF .svclog: her E2ETraceEvent bir kayıt. Olaylar metin düzeyinde ayrılır ve her biri ayrı bir
/// XmlReader (fragment) ile okunur; bozuk olay sayılıp atlanır, sonrakiler etkilenmez.
/// SOAP gövdesinin yalnızca ilk elemanına kadar XML ayrıştırılır (operasyon adı için).
/// </summary>
public sealed class SvcLogParser : LogParserBase
{
    private const string ZeroGuid = "00000000-0000-0000-0000-000000000000";

    public override string Name => "SvcLog";
    public override string Format => "svclog";

    public override int Score(FileProbe probe)
    {
        if (probe.Head.Contains("<E2ETraceEvent", StringComparison.Ordinal)) return 100;
        return HasExtension(probe, ".svclog") ? 90 : 0;
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new StreamReader(stream, context.Encoding, true, LineReader.BufferSize, leaveOpen: true);
        var chunks = new ElementChunkReader(reader, "E2ETraceEvent");
        long sequence = 0;
        int eventNo = 0;

        foreach (var chunk in chunks.ReadChunks())
        {
            cancellationToken.ThrowIfCancellationRequested();
            eventNo++;
            progress.Update();
            if (!chunk.Complete)
            {
                diagnostics.AddMalformed($"Olay #{eventNo}: dosya sonunda kapanmamış E2ETraceEvent.");
                continue;
            }

            var info = ReadEvent(chunk.Text, out var error);
            if (info is null)
            {
                diagnostics.AddMalformed($"Olay #{eventNo}: XML okunamadı ({error}).");
                continue;
            }

            yield return BuildEntry(info, chunk.Text, context, diagnostics, sequence++);
        }

        if (chunks.SkippedSegments > 0) diagnostics.AddSkipped(chunks.SkippedSegments);
        progress.Complete();
    }

    private LogEntry BuildEntry(EventInfo e, string chunk, ParseContext context, ParseDiagnostics diagnostics, long sequence)
    {
        string body = MessageBody(chunk);
        var direction = DirectionOf(e);
        var endpoint = UrlHelper.PathOf(e.To);

        string? status = e.HttpStatus is { } hs ? NormalizeHttpStatus(hs) : null;
        if (e.Operation is "Fault") status ??= "Fault";
        if (status is null && direction != LogDirection.Request) status = StatusCodeExtractor.Extract(body, diagnostics);

        var level = SystemLevel(e.Level, e.SubType);
        if (direction != LogDirection.Request || e.Operation is "Fault")
        {
            level = LevelDetector.Max(level, status is not null && int.TryParse(status, out var code)
                ? LevelDetector.FromHttpStatus(code)
                : LevelDetector.FromStatus(status, body, level));
            if (e.Operation is "Fault") level = LevelDetector.Max(level, LogLevel.Error);
        }

        var ids = new IdentifierSet();
        IdentifierExtractor.ExtractInto(body, ids, diagnostics);
        var activity = IdentifierExtractor.NormalizeGuid(e.ActivityId);
        if (activity is not null && activity != ZeroGuid) ids.Add(IdentifierKeys.ActivityId, activity);

        string summary = e.Operation
                         ?? (e.HttpMethod is not null ? $"{e.HttpMethod} {endpoint}".Trim() : null)
                         ?? (status is not null ? $"{status} {endpoint}".Trim() : null)
                         ?? e.Description
                         ?? e.Source
                         ?? "Trace";

        DateTimeOffset? timestamp = TimestampParser.Parse(e.SystemTime) ?? TimestampParser.Parse(e.RecordTime);

        return new LogEntry
        {
            SourcePath = context.SourcePath,
            Sequence = sequence,
            Timestamp = timestamp,
            Level = level,
            Direction = direction,
            Format = Format,
            Summary = TextUtil.OneLine(summary),
            Body = body,
            BodyLength = body.Length,
            Endpoint = endpoint,
            Operation = e.Operation,
            Tag = e.Source,
            StatusCode = status,
            ThreadId = e.ThreadId,
            MessageId = e.MessageId,
            RelatesTo = e.RelatesTo,
            Identifiers = ids.ToDictionary(),
        };
    }

    private static LogDirection DirectionOf(EventInfo e)
    {
        var source = e.Source;
        if (string.IsNullOrEmpty(source)) return LogDirection.None;
        if (source.EndsWith("Request", StringComparison.OrdinalIgnoreCase)) return LogDirection.Request;
        if (source.EndsWith("Reply", StringComparison.OrdinalIgnoreCase)) return LogDirection.Response;
        // Transport/Malformed kayıtları: gövde kökü ...Response ise ya da HTTP cevabıysa Response.
        if (e.Operation?.EndsWith("Response", StringComparison.OrdinalIgnoreCase) == true || e.HttpStatus is not null)
            return LogDirection.Response;
        return LogDirection.Request;
    }

    private static string NormalizeHttpStatus(string value)
    {
        value = value.Trim();
        if (int.TryParse(value, out _)) return value;
        return Enum.TryParse<HttpStatusCode>(value, ignoreCase: true, out var code) && Enum.IsDefined(code)
            ? ((int)code).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : value;
    }

    private static LogLevel SystemLevel(string? level, string? subType)
    {
        if (int.TryParse(level, out var l))
        {
            return l switch
            {
                1 => LogLevel.Fatal,
                2 => LogLevel.Error,
                4 => LogLevel.Warning,
                8 => LogLevel.Info,
                16 => LogLevel.Debug,
                _ => LevelOrInfo(subType)
            };
        }
        return LevelOrInfo(subType);
    }

    private static LogLevel LevelOrInfo(string? name)
    {
        var l = LevelDetector.FromName(name);
        return l == LogLevel.Unknown ? LogLevel.Info : l;
    }

    /// <summary>MessageLogTraceRecord'un ham iç metni (HTTP başlıkları + SOAP zarfı); yoksa olayın tamamı.</summary>
    private static string MessageBody(string chunk)
    {
        int open = chunk.IndexOf("<MessageLogTraceRecord", StringComparison.Ordinal);
        if (open < 0) return chunk;
        int gt = chunk.IndexOf('>', open);
        if (gt < 0) return chunk;
        if (chunk[gt - 1] == '/') return string.Empty;
        int close = chunk.LastIndexOf("</MessageLogTraceRecord>", StringComparison.Ordinal);
        return close > gt ? chunk.Substring(gt + 1, close - gt - 1) : chunk;
    }

    private sealed class EventInfo
    {
        public string? SystemTime, RecordTime, Level, SubType, ActivityId, ThreadId, Source;
        public string? HttpMethod, HttpStatus, Action, To, MessageId, RelatesTo, Operation, Description;
    }

    /// <summary>Olay XML'ini SOAP Body'nin ilk elemanına kadar ileri yönde okur.</summary>
    private static EventInfo? ReadEvent(string chunk, out string? error)
    {
        error = null;
        var info = new EventInfo();
        var path = new List<string>(16);
        try
        {
            using var xr = XmlReader.Create(new StringReader(chunk), XmlUtil.FragmentSettings);
            int bodyDepth = -1;
            xr.Read();
            while (!xr.EOF)
            {
                if (xr.NodeType != XmlNodeType.Element)
                {
                    xr.Read();
                    continue;
                }

                int depth = xr.Depth;
                string name = xr.LocalName;
                if (path.Count > depth) path.RemoveRange(depth, path.Count - depth);
                string parent = depth > 0 && path.Count >= depth ? path[depth - 1] : string.Empty;

                if (bodyDepth >= 0 && depth == bodyDepth + 1)
                {
                    info.Operation = name;
                    break; // Gövdenin geri kalanı ayrıştırılmaz.
                }

                switch (name)
                {
                    case "TimeCreated" when parent == "System":
                        info.SystemTime = xr.GetAttribute("SystemTime");
                        break;
                    case "Correlation" when parent == "System":
                        info.ActivityId = xr.GetAttribute("ActivityID");
                        break;
                    case "Execution" when parent == "System":
                        info.ThreadId = xr.GetAttribute("ThreadID");
                        break;
                    case "SubType" when parent == "System":
                        info.SubType = xr.GetAttribute("Name");
                        break;
                    case "Level" when parent == "System":
                        info.Level = XmlUtil.ReadText(xr).Trim();
                        continue;
                    case "MessageLogTraceRecord":
                        info.Source = xr.GetAttribute("Source");
                        info.RecordTime = xr.GetAttribute("Time");
                        break;
                    case "Method" when parent == "HttpRequest":
                        info.HttpMethod = XmlUtil.ReadText(xr).Trim();
                        continue;
                    case "StatusCode" when parent == "HttpResponse":
                        info.HttpStatus = XmlUtil.ReadText(xr).Trim();
                        continue;
                    case "Action" or "To" or "MessageID" or "RelatesTo" when parent == "Header":
                    {
                        var value = XmlUtil.ReadText(xr).Trim();
                        if (value.Length == 0) continue;
                        if (name == "Action") info.Action ??= value;
                        else if (name == "To") info.To ??= value;
                        else if (name == "MessageID") info.MessageId ??= value;
                        else info.RelatesTo ??= value;
                        continue;
                    }
                    case "Body" when parent == "Envelope":
                        bodyDepth = depth;
                        break;
                    case "Description" when parent == "TraceRecord":
                        info.Description = XmlUtil.ReadText(xr).Trim();
                        continue;
                }

                if (!xr.IsEmptyElement) path.Add(name);
                else if (name == "Body") bodyDepth = -1;
                xr.Read();
            }
        }
        catch (XmlException ex)
        {
            error = $"satır {ex.LineNumber}, konum {ex.LinePosition}";
            return null;
        }
        return info;
    }
}
