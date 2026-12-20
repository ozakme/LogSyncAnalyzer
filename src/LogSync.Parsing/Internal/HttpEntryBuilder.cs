using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;

namespace LogSync.Parsing.Internal;

/// <summary>HTTP request/response kaydı kurucu (OkHttp, Charles, API test, logcat içi OkHttp).</summary>
internal static class HttpEntryBuilder
{
    public static LogEntry Build(
        LogDirection direction, string body, string format, ParseContext context, ParseDiagnostics diagnostics,
        DateTimeOffset? timestamp, string? method, string? url, string? status, long? durationMs,
        string? threadId = null, string? tag = null, string? recordKey = null, LogLevel baseLevel = LogLevel.Info)
    {
        string? endpoint = UrlHelper.StripQuery(url);
        string path = UrlHelper.PathOf(url) ?? string.Empty;
        var level = baseLevel == LogLevel.Unknown ? LogLevel.Info : baseLevel;
        string summary;

        if (direction == LogDirection.Response)
        {
            string? extracted = StatusCodeExtractor.Extract(body, diagnostics);
            if (status is not null && int.TryParse(status, out var code))
            {
                level = LevelDetector.Max(level, LevelDetector.FromHttpStatus(code));
                // 200 dönse de gövdede iş hatası (fail/error/Exception) olabilir.
                level = LevelDetector.Max(level, LevelDetector.FromStatus(extracted, body, LogLevel.Info));
            }
            else if (status is "FAILED")
            {
                level = LogLevel.Error;
            }
            else
            {
                status ??= extracted;
                level = LevelDetector.Max(level, LevelDetector.FromStatus(status, body, level));
            }
            summary = $"{status} {path}".Trim();
            if (durationMs is { } ms) summary += $" ({ms} ms)";
        }
        else
        {
            summary = $"{method} {path}".Trim();
        }

        if (summary.Length == 0) summary = TextUtil.FirstNonEmptyLine(body);

        return new LogEntry
        {
            SourcePath = context.SourcePath,
            Timestamp = timestamp,
            Level = level,
            Direction = direction,
            Format = format,
            Summary = TextUtil.OneLine(summary),
            Body = body,
            BodyLength = body.Length,
            Endpoint = endpoint,
            Operation = null,
            Tag = tag,
            StatusCode = direction == LogDirection.Response ? status : null,
            ThreadId = threadId,
            RecordKey = recordKey,
            Identifiers = IdentifierExtractor.Extract(body, diagnostics),
        };
    }
}
