using System.Text;
using System.Text.Json;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// JSON dizisi, NDJSON ya da art arda JSON nesneleri. Elemanlar <see cref="JsonValueSplitter"/> ile
/// tek tek kesilir ve ayrı ayrı JsonDocument ile çözülür; 50 MB'lık dizi bütün halinde yüklenmez.
/// Bozuk eleman sayılır ve ham metin kaydı olarak üretilir.
/// </summary>
public sealed class JsonLogParser : LogParserBase
{
    private static readonly string[] TimeKeys =
        ["timestamp", "@timestamp", "time", "date", "datetime", "dateTime", "ts", "logDate", "log_date", "eventTime", "createdAt"];
    private static readonly string[] LevelKeys = ["level", "severity", "loglevel", "log_level", "levelName"];
    private static readonly string[] MessageKeys = ["message", "msg", "text", "body"];
    private static readonly string[] EndpointKeys = ["endpoint", "url", "uri", "path", "requestUri", "request_uri"];
    private static readonly string[] DirectionKeys = ["type", "direction", "kind"];
    private static readonly string[] CorrelationKeys = ["correlationId", "correlation_id", "requestId", "request_id", "transactionId", "transaction_id"];
    private static readonly string[] StatusKeys = ["statusCode", "status_code", "httpStatus", "status", "code"];
    private static readonly string[] ThreadKeys = ["threadId", "thread", "tid", "thread_id"];
    private static readonly string[] OperationKeys = ["operation", "operationName", "op", "action"];
    private static readonly string[] MethodKeys = ["method", "httpMethod"];
    private static readonly string[] TagKeys = ["tag", "logger", "category", "source"];

    private static readonly JsonDocumentOptions DocOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 256,
    };

    public override string Name => "Json";
    public override string Format => "json";

    public override int Score(FileProbe probe)
    {
        var head = probe.Head.AsSpan().TrimStart('\uFEFF').TrimStart();
        bool jsonStart = !head.IsEmpty && head[0] is '{' or '[';
        if (jsonStart) return HasExtension(probe, ".json") ? 70 : 60;
        return HasExtension(probe, ".json") ? 40 : 0;
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new StreamReader(stream, context.Encoding, true, LineReader.BufferSize, leaveOpen: true);
        string fileName = Path.GetFileName(context.SourcePath);
        long sequence = 0;
        int index = 0;

        foreach (var chunk in new JsonValueSplitter(reader).Split())
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Update();
            index++;

            JsonDocument? doc = null;
            if (chunk.LooksLikeJson)
            {
                try { doc = JsonDocument.Parse(chunk.Text, DocOptions); }
                catch (JsonException) { doc = null; }
            }
            if (doc is null)
            {
                if (string.IsNullOrWhiteSpace(chunk.Text)) continue;
                diagnostics.AddMalformed($"Satır {chunk.Line}: geçerli JSON değil; ham metin olarak alındı.");
                yield return RawEntry(chunk.Text, context, diagnostics, sequence++);
                continue;
            }

            using (doc)
            {
                foreach (var entry in BuildEntries(doc.RootElement, chunk.Text, $"{fileName}#{index}", context, diagnostics))
                    yield return entry with { Sequence = sequence++ };
            }
        }
        progress.Complete();
    }

    private LogEntry RawEntry(string text, ParseContext context, ParseDiagnostics diagnostics, long sequence) => new()
    {
        SourcePath = context.SourcePath,
        Sequence = sequence,
        Level = LogLevel.Unknown,
        Format = Format,
        Summary = TextUtil.FirstNonEmptyLine(text),
        Body = text,
        BodyLength = text.Length,
        Identifiers = IdentifierExtractor.Extract(text, diagnostics),
    };

    private IEnumerable<LogEntry> BuildEntries(JsonElement root, string raw, string recordKey, ParseContext context,
        ParseDiagnostics diagnostics)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            yield return RawEntry(raw, context, diagnostics, 0) with { Level = LogLevel.Info };
            yield break;
        }

        var props = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.EnumerateObject()) props.TryAdd(p.Name, p.Value);

        string? Str(string[] keys)
        {
            foreach (var k in keys)
                if (props.TryGetValue(k, out var v) && Scalar(v) is { Length: > 0 } s) return s;
            return null;
        }

        DateTimeOffset? timestamp = null;
        foreach (var k in TimeKeys)
        {
            if (!props.TryGetValue(k, out var v)) continue;
            timestamp = v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var epoch)
                ? TimestampParser.FromUnix(epoch)
                : TimestampParser.Parse(Scalar(v));
            if (timestamp is not null) break;
        }

        var level = LevelDetector.FromName(Str(LevelKeys));
        if (level == LogLevel.Unknown) level = LogLevel.Info;
        string? message = Str(MessageKeys);
        string? endpoint = UrlHelper.StripQuery(Str(EndpointKeys));
        string? correlation = Str(CorrelationKeys);
        string? explicitMessageId = Str(["messageId", "message_id"]);
        string? explicitRelatesTo = Str(["relatesTo", "relates_to", "inReplyTo"]);
        string? thread = Str(ThreadKeys);
        string? operation = Str(OperationKeys);
        string? method = Str(MethodKeys)?.ToUpperInvariant();
        string? tag = Str(TagKeys);
        string? status = Str(StatusKeys);

        bool hasReq = props.TryGetValue("request", out var reqValue) && reqValue.ValueKind != JsonValueKind.Null;
        bool hasResp = props.TryGetValue("response", out var respValue) && respValue.ValueKind != JsonValueKind.Null;

        if (hasReq && hasResp)
        {
            // Tek kayıtta istek ve cevap: DB export'u gibi iki parçaya bölünür.
            string header = ScalarHeader(root);
            yield return Make(LogDirection.Request, Join(header, reqValue.GetRawText()));
            yield return Make(LogDirection.Response, Join(header, respValue.GetRawText()));
            yield break;
        }

        var direction = DirectionFrom(Str(DirectionKeys));
        if (direction == LogDirection.None && hasReq) direction = LogDirection.Request;
        if (direction == LogDirection.None && hasResp) direction = LogDirection.Response;
        yield return Make(direction, raw);

        LogEntry Make(LogDirection dir, string body)
        {
            string? st = status;
            var lvl = level;
            if (dir != LogDirection.Request)
            {
                st ??= StatusCodeExtractor.Extract(body, diagnostics);
                lvl = LevelDetector.Max(lvl, st is not null && int.TryParse(st, out var code) && code >= 100
                    ? LevelDetector.FromHttpStatus(code)
                    : LevelDetector.FromStatus(st, body, lvl));
            }

            string path = UrlHelper.PathOf(endpoint) ?? string.Empty;
            string summary = message
                             ?? (dir == LogDirection.Response && st is not null ? $"{st} {path}".Trim() : null)
                             ?? (method is not null ? $"{method} {path}".Trim() : null)
                             ?? operation
                             ?? (path.Length > 0 ? path : TextUtil.FirstNonEmptyLine(body));

            return new LogEntry
            {
                SourcePath = context.SourcePath,
                Timestamp = timestamp,
                Level = lvl,
                Direction = dir,
                Format = Format,
                Summary = TextUtil.OneLine(summary),
                Body = body,
                BodyLength = body.Length,
                Endpoint = endpoint,
                Operation = operation,
                Tag = tag,
                StatusCode = st,
                ThreadId = thread,
                MessageId = explicitMessageId ?? (dir == LogDirection.Request ? correlation : null),
                RelatesTo = explicitRelatesTo ?? (dir == LogDirection.Response ? correlation : null),
                RecordKey = hasReq && hasResp ? recordKey : null,
                Identifiers = IdentifierExtractor.Extract(body, diagnostics),
            };
        }
    }

    private static LogDirection DirectionFrom(string? value)
    {
        if (string.IsNullOrEmpty(value)) return LogDirection.None;
        if (value.Contains("req", StringComparison.OrdinalIgnoreCase)) return LogDirection.Request;
        if (value.Contains("res", StringComparison.OrdinalIgnoreCase) || value.Contains("repl", StringComparison.OrdinalIgnoreCase))
            return LogDirection.Response;
        return LogDirection.None;
    }

    private static string? Scalar(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static string ScalarHeader(JsonElement root)
    {
        var sb = new StringBuilder();
        foreach (var p in root.EnumerateObject())
        {
            if (Scalar(p.Value) is not { Length: > 0 } s) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(p.Name).Append(": ").Append(TextUtil.OneLine(s, 300));
        }
        return sb.ToString();
    }

    private static string Join(string header, string payload)
        => header.Length == 0 ? payload : string.Concat(header, "\n\n", payload);
}
