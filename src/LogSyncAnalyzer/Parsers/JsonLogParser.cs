using System.IO;
using System.Text.Json;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Interfaces;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Parsers
{
    /// <summary>
    /// JSON formatında yazılmış log dosyalarını parse eder.
    /// Her satır bir JSON objesi olabilir (NDJSON/JSON Lines) veya
    /// tüm dosya tek bir JSON array olabilir.
    /// </summary>
    public class JsonLogParser : ILogParser
    {
        public bool CanParse(string fileName, string firstFewLines)
        {
            if (fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return true;

            string trimmed = firstFewLines.TrimStart();
            return trimmed.StartsWith("{") || trimmed.StartsWith("[");
        }

        public IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null)
        {
            long length = 0;
            try { length = logStream.Length; } catch {}

            using var reader = new StreamReader(logStream);
            string content = reader.ReadToEnd().Trim();

            if (string.IsNullOrWhiteSpace(content))
                yield break;

            // JSON Array ise
            if (content.StartsWith("["))
            {
                JsonElement[]? elements = null;
                bool arrayParseError = false;
                try
                {
                    elements = JsonSerializer.Deserialize<JsonElement[]>(content);
                }
                catch
                {
                    arrayParseError = true;
                }

                if (arrayParseError || elements == null)
                {
                    yield return CreateFallbackEntry(content);
                    yield break;
                }

                foreach (var element in elements)
                {
                    yield return ParseJsonElement(element);
                }
            }
            else
            {
                // NDJSON — satır satır JSON
                foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmedLine = line.Trim();
                    if (string.IsNullOrWhiteSpace(trimmedLine)) continue;

                    if (trimmedLine.StartsWith("{"))
                    {
                        JsonElement element = default;
                        bool lineParseError = false;
                        try
                        {
                            element = JsonSerializer.Deserialize<JsonElement>(trimmedLine);
                        }
                        catch
                        {
                            lineParseError = true;
                        }

                        if (lineParseError)
                        {
                            yield return CreateFallbackEntry(trimmedLine);
                        }
                        else
                        {
                            yield return ParseJsonElement(element);
                        }
                    }
                    else
                    {
                        yield return CreateFallbackEntry(trimmedLine);
                    }
                }
            }
        }

        private LogEntry ParseJsonElement(JsonElement element)
        {
            DateTime timestamp = DateTime.Now;
            var level = LogLevel.Info;
            string message = string.Empty;
            string? endpoint = null;
            string rawData = element.GetRawText();

            // Yaygın timestamp alan isimleri
            timestamp = TryGetDateTime(element, "timestamp")
                     ?? TryGetDateTime(element, "time")
                     ?? TryGetDateTime(element, "@timestamp")
                     ?? TryGetDateTime(element, "date")
                     ?? TryGetDateTime(element, "LOG_DATE")
                     ?? DateTime.Now;

            // Level/Severity
            string? levelStr = TryGetString(element, "level")
                            ?? TryGetString(element, "severity")
                            ?? TryGetString(element, "loglevel")
                            ?? TryGetString(element, "LogLevel");
            if (levelStr != null)
            {
                level = ParseLevel(levelStr);
            }

            // Mesaj
            message = TryGetString(element, "message")
                   ?? TryGetString(element, "msg")
                   ?? TryGetString(element, "text")
                   ?? TryGetString(element, "body")
                   ?? PayloadFormatter.Format(rawData);

            // Endpoint
            endpoint = TryGetString(element, "endpoint")
                    ?? TryGetString(element, "url")
                    ?? TryGetString(element, "path")
                    ?? TryGetString(element, "action");

            // LogType belirle
            var logType = LogType.Standard;
            string? typeStr = TryGetString(element, "type")
                           ?? TryGetString(element, "direction");
            if (typeStr != null)
            {
                if (typeStr.Contains("req", StringComparison.OrdinalIgnoreCase))
                    logType = LogType.Request;
                else if (typeStr.Contains("res", StringComparison.OrdinalIgnoreCase))
                    logType = LogType.Response;
            }

            return new LogEntry
            {
                Source = LogSource.FileBackendSvcLog,
                Level = level,
                Type = logType,
                Timestamp = timestamp,
                Message = message,
                Endpoint = endpoint,
                RawData = rawData,
                Identifiers = IdentifierExtractor.Extract(rawData)
            };
        }

        private LogEntry CreateFallbackEntry(string rawContent)
        {
            return new LogEntry
            {
                Source = LogSource.FileBackendSvcLog,
                Level = LogLevel.Info,
                Type = LogType.Standard,
                Timestamp = DateTime.Now,
                Message = rawContent,
                RawData = rawContent,
                Identifiers = IdentifierExtractor.Extract(rawContent)
            };
        }

        private string? TryGetString(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
            return null;
        }

        private DateTime? TryGetDateTime(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.String)
                {
                    if (DateTime.TryParse(
                            prop.GetString(),
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind,
                            out var parsed))
                        return parsed;
                }
            }
            return null;
        }

        private LogLevel ParseLevel(string level)
        {
            return level.ToLowerInvariant() switch
            {
                "fatal" or "critical" => LogLevel.Fatal,
                "error" or "err" => LogLevel.Error,
                "warning" or "warn" => LogLevel.Warning,
                "info" or "information" => LogLevel.Info,
                "debug" or "trace" or "verbose" => LogLevel.Debug,
                _ => LogLevel.Info
            };
        }
    }
}
