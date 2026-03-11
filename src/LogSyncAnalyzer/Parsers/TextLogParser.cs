using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Interfaces;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Parsers
{
    /// <summary>
    /// Metin tabanlı log dosyalarını (.txt / .log) parse eder.
    /// 
    /// Format 1: Mobil API Test Logları (---Request--- / ---Response--- blokları)
    /// Format 2: OkHttp logları ("Start time:" + "--> GET" / "&lt;-- 200" satırları)
    /// Format 3: WebLogic server logları (&lt;Feb 19, 2026 2:08:58,083 PM EET&gt; timestamp)
    /// Fallback: Genel timestamp satırları
    /// </summary>
    public class TextLogParser : ILogParser
    {
        // Ayırıcı satır: "------------Request------------"
        private static readonly Regex SeparatorRegex = new(
            @"^-{3,}\s*(Request|Response)\s*-{3,}$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // API Test — Time: 2026-02-25 11:02:08 +0000
        private static readonly Regex TimeRegex = new(
            @"^Time:\s*(.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // API Test — StartTime:... EndTime:... Duration:...
        private static readonly Regex TimingRegex = new(
            @"StartTime:\s*(.+?)\s+EndTime:\s*(.+?)\s+Duration:\s*(.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // OkHttp — "Start time: 2025-07-09 15:46:07.566"
        private static readonly Regex OkHttpStartTimeRegex = new(
            @"^Start time:\s*(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:[.,]\d{1,6})?)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // OkHttp — "--> GET https://..." veya "--> POST https://..."
        private static readonly Regex OkHttpRequestRegex = new(
            @"^-->\s+(GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS)\s+(https?://\S+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // OkHttp — "<-- 200 https://... (302ms)" veya "<-- 200 OK https://..."
        private static readonly Regex OkHttpResponseRegex = new(
            @"^<--\s+(\d{3})\s+(?:OK\s+)?(https?://\S+)\s+\((\d+)ms\)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Method ve URL (API Test formatı)
        private static readonly Regex MethodRegex = new(
            @"Method:\s*(GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex UrlRegex = new(
            @"URL:\s*(https?://\S+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // WebLogic — <Feb 19, 2026 2:08:58,083 PM EET>
        private static readonly Regex WebLogicTimestampRegex = new(
            @"<(\w+ \d{1,2},\s*\d{4}\s+\d{1,2}:\d{2}:\d{2}(?:[,\.]\d+)?\s*(?:AM|PM)\s*\w+)>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Genel timestamp satırı (fallback)
        private static readonly Regex GenericTimestampRegex = new(
            @"^(\d{4}[-/]\d{2}[-/]\d{2}[\sT]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,6})?)\s*(.*)",
            RegexOptions.Compiled);

        private static readonly Regex LevelTagRegex = new(
            @"[\[\(]?\s*(DEBUG|INFO|WARN(?:ING)?|ERROR|FATAL|TRACE|VERBOSE)\s*[\]\)]?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public bool CanParse(string fileName, string firstFewLines)
        {
            if (fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                return true;

            string trimmed = firstFewLines.TrimStart();
            return trimmed.StartsWith("<");
        }

        public IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null)
        {
            long length = 0;
            try { length = logStream.Length; } catch {}
            using var reader = new StreamReader(logStream);
            var allLines = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (progress != null && length > 0)
                {
                    int p = (int)((logStream.Position * 100) / length);
                    progress.Report(p);
                }
                allLines.Add(line);
            }

            // Format tespiti
            bool hasApiFormat = allLines.Any(l => SeparatorRegex.IsMatch(l.Trim()));
            bool hasOkHttpFormat = !hasApiFormat && allLines.Any(l =>
                OkHttpStartTimeRegex.IsMatch(l.Trim()) || OkHttpRequestRegex.IsMatch(l.Trim()));

            if (hasApiFormat)
                return ParseApiTestLog(allLines);
            if (hasOkHttpFormat)
                return ParseOkHttpLog(allLines);
            return ParseGenericTextLog(allLines);
        }

        // ═══════════════════════════════════════════════════════
        //           API TEST LOG FORMAT (---Request--- / ---Response---)
        // ═══════════════════════════════════════════════════════

        private List<LogEntry> ParseApiTestLog(List<string> allLines)
        {
            var entries = new List<LogEntry>();
            var blocks = SplitIntoBlocks(allLines);
            foreach (var block in blocks)
            {
                var entry = ParseApiBlock(block);
                if (entry != null)
                    entries.Add(entry);
            }
            return entries;
        }

        private List<ApiBlock> SplitIntoBlocks(List<string> allLines)
        {
            var blocks = new List<ApiBlock>();
            ApiBlock? currentBlock = null;

            foreach (var line in allLines)
            {
                var sepMatch = SeparatorRegex.Match(line.Trim());
                if (sepMatch.Success)
                {
                    if (currentBlock != null)
                        blocks.Add(currentBlock);

                    string blockType = sepMatch.Groups[1].Value;
                    currentBlock = new ApiBlock
                    {
                        IsRequest = blockType.Equals("Request", StringComparison.OrdinalIgnoreCase),
                        Lines = new List<string>()
                    };
                }
                else if (currentBlock != null)
                {
                    currentBlock.Lines.Add(line);
                }
            }

            if (currentBlock != null)
                blocks.Add(currentBlock);

            return blocks;
        }

        private LogEntry? ParseApiBlock(ApiBlock block)
        {
            if (block.Lines.Count == 0) return null;

            string fullContent = string.Join("\n", block.Lines);
            DateTime timestamp = DateTime.Now;
            string? method = null;
            string? url = null;
            string? duration = null;
            string summaryPrefix;

            if (block.IsRequest)
            {
                summaryPrefix = "REQ → ";
                foreach (var ln in block.Lines)
                {
                    var timeMatch = TimeRegex.Match(ln.Trim());
                    if (timeMatch.Success)
                    {
                        timestamp = ParseFlexibleTimestamp(timeMatch.Groups[1].Value);
                        break;
                    }
                }
                var methodMatch = MethodRegex.Match(fullContent);
                if (methodMatch.Success) method = methodMatch.Groups[1].Value.ToUpperInvariant();
                var urlMatch = UrlRegex.Match(fullContent);
                if (urlMatch.Success) url = urlMatch.Groups[1].Value;
            }
            else
            {
                summaryPrefix = "← RES ";
                foreach (var ln in block.Lines)
                {
                    var timingMatch = TimingRegex.Match(ln.Trim());
                    if (timingMatch.Success)
                    {
                        timestamp = ParseFlexibleTimestamp(timingMatch.Groups[2].Value);
                        duration = timingMatch.Groups[3].Value.Trim();
                        break;
                    }
                }
                var methodMatch = MethodRegex.Match(fullContent);
                if (methodMatch.Success) method = methodMatch.Groups[1].Value.ToUpperInvariant();
                var urlMatch = UrlRegex.Match(fullContent);
                if (urlMatch.Success) url = urlMatch.Groups[1].Value;
            }

            string shortEndpoint = BuildShortEndpoint(url);
            string summary = summaryPrefix;
            if (method != null) summary += method + " ";
            summary += shortEndpoint;
            if (duration != null) summary += $" ({duration}s)";

            string? statusCode = StatusCodeExtractor.Extract(fullContent);
            var level = StatusCodeExtractor.DetermineLevel(statusCode, fullContent, DetectErrorLevel(fullContent));

            return new LogEntry
            {
                Source = LogSource.FileApiTestLog,
                Level = level,
                Type = block.IsRequest ? LogType.Request : LogType.Response,
                Timestamp = timestamp,
                Summary = summary.Trim(),
                Message = PayloadFormatter.Format(fullContent),
                Endpoint = url != null ? StripQueryString(url) : null,
                StatusCode = statusCode,
                RawData = fullContent,
                Identifiers = IdentifierExtractor.Extract(fullContent)
            };
        }

        // ═══════════════════════════════════════════════════════
        //           OKHTTP FORMAT (Start time: + --> GET / <-- 200)
        // ═══════════════════════════════════════════════════════

        private List<LogEntry> ParseOkHttpLog(List<string> allLines)
        {
            var entries = new List<LogEntry>();
            DateTime lastStartTime = DateTime.Now;
            int i = 0;

            while (i < allLines.Count)
            {
                string trimmedLine = allLines[i].Trim();

                // "Start time:" → timestamp güncelle
                var startTimeMatch = OkHttpStartTimeRegex.Match(trimmedLine);
                if (startTimeMatch.Success)
                {
                    lastStartTime = ParseFlexibleTimestamp(startTimeMatch.Groups[1].Value);
                    i++;
                    continue;
                }

                // "--> METHOD URL" → Request başlangıcı
                var requestMatch = OkHttpRequestRegex.Match(trimmedLine);
                if (requestMatch.Success)
                {
                    string method = requestMatch.Groups[1].Value.ToUpperInvariant();
                    string url = requestMatch.Groups[2].Value;

                    var bodyLines = new List<string> { allLines[i] };
                    i++;
                    while (i < allLines.Count)
                    {
                        string nextLine = allLines[i];
                        string nextTrimmed = nextLine.TrimStart();
                        bodyLines.Add(nextLine);
                        i++;
                        if (nextTrimmed.StartsWith("--> END", StringComparison.OrdinalIgnoreCase))
                            break;
                        if (nextTrimmed.StartsWith("-->", StringComparison.OrdinalIgnoreCase) ||
                            nextTrimmed.StartsWith("<--", StringComparison.OrdinalIgnoreCase))
                        {
                            i--;
                            bodyLines.RemoveAt(bodyLines.Count - 1);
                            break;
                        }
                    }

                    string fullContent = string.Join("\n", bodyLines);
                    entries.Add(new LogEntry
                    {
                        Source = LogSource.FileApiTestLog,
                        Level = LogLevel.Info,
                        Type = LogType.Request,
                        Timestamp = lastStartTime,
                        Summary = $"REQ → {method} {BuildShortEndpoint(url)}",
                        Message = PayloadFormatter.Format(fullContent),
                        Endpoint = StripQueryString(url),
                        RawData = fullContent,
                        Identifiers = IdentifierExtractor.Extract(fullContent)
                    });
                    continue;
                }

                // "<-- STATUS URL (Xms)" → Response
                var responseMatch = OkHttpResponseRegex.Match(trimmedLine);
                if (responseMatch.Success)
                {
                    string statusCode = responseMatch.Groups[1].Value;
                    string url = responseMatch.Groups[2].Value;
                    string durationMs = responseMatch.Groups[3].Value;

                    var bodyLines = new List<string> { allLines[i] };
                    i++;
                    while (i < allLines.Count)
                    {
                        string nextLine = allLines[i];
                        string nextTrimmed = nextLine.TrimStart();
                        bodyLines.Add(nextLine);
                        i++;
                        if (nextTrimmed.StartsWith("<-- END", StringComparison.OrdinalIgnoreCase))
                            break;
                        if (nextTrimmed.StartsWith("-->", StringComparison.OrdinalIgnoreCase) ||
                            nextTrimmed.StartsWith("<--", StringComparison.OrdinalIgnoreCase))
                        {
                            i--;
                            bodyLines.RemoveAt(bodyLines.Count - 1);
                            break;
                        }
                    }

                    string fullContent = string.Join("\n", bodyLines);
                    int statusInt = int.TryParse(statusCode, out int sc) ? sc : 200;
                    var level = statusInt >= 500 ? LogLevel.Error :
                                statusInt >= 400 ? LogLevel.Warning : LogLevel.Info;

                    entries.Add(new LogEntry
                    {
                        Source = LogSource.FileApiTestLog,
                        Level = level,
                        Type = LogType.Response,
                        Timestamp = lastStartTime,
                        Summary = $"← RES {statusCode} {BuildShortEndpoint(url)} ({durationMs}ms)",
                        Message = PayloadFormatter.Format(fullContent),
                        Endpoint = StripQueryString(url),
                        StatusCode = statusCode,
                        RawData = fullContent,
                        Identifiers = IdentifierExtractor.Extract(fullContent)
                    });
                    continue;
                }

                i++;
            }

            // Hiç entry çıkmadıysa generic fallback
            return entries.Count > 0 ? entries : ParseGenericTextLog(allLines);
        }

        // ═══════════════════════════════════════════════════════
        //           GENEL METİN LOG FORMAT (Fallback)
        // ═══════════════════════════════════════════════════════

        private List<LogEntry> ParseGenericTextLog(List<string> allLines)
        {
            var entries = new List<LogEntry>();
            int i = 0;

            while (i < allLines.Count)
            {
                string line = allLines[i];
                if (string.IsNullOrWhiteSpace(line)) { i++; continue; }

                // WebLogic timestamp dene: <Feb 19, 2026 2:08:58,083 PM EET>
                var wlMatch = WebLogicTimestampRegex.Match(line);
                if (wlMatch.Success)
                {
                    DateTime timestamp = ParseWebLogicTimestamp(wlMatch.Groups[1].Value);
                    string rest = line[(wlMatch.Index + wlMatch.Length)..].Trim();

                    LogLevel level = LogLevel.Info;
                    if (line.Contains("<Error>", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                        (line.Contains("ERROR") && !line.Contains("errorAction")))
                        level = LogLevel.Error;
                    else if (line.Contains("<Warning>", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("WARN"))
                        level = LogLevel.Warning;

                    var rawBuilder = new StringBuilder(line);
                    i++;
                    while (i < allLines.Count &&
                           !WebLogicTimestampRegex.IsMatch(allLines[i]) &&
                           !string.IsNullOrWhiteSpace(allLines[i]))
                    {
                        rawBuilder.AppendLine();
                        rawBuilder.Append(allLines[i]);
                        rest += "\n" + allLines[i];
                        i++;
                    }

                    string raw = rawBuilder.ToString();
                    string firstLine = rest.Split('\n')[0];
                    string? statusCode = StatusCodeExtractor.Extract(raw);
                    level = StatusCodeExtractor.DetermineLevel(statusCode, raw, level);

                    entries.Add(new LogEntry
                    {
                        Source = LogSource.FileMobileConsole,
                        Level = level,
                        Type = LogType.Standard,
                        Timestamp = timestamp,
                        Summary = firstLine.Length > 120 ? firstLine[..120] + "..." : firstLine,
                        Message = PayloadFormatter.Format(rest),
                        StatusCode = statusCode,
                        RawData = raw,
                        Identifiers = IdentifierExtractor.Extract(raw)
                    });
                    continue;
                }

                // Genel ISO timestamp dene
                var tsMatch = GenericTimestampRegex.Match(line);
                if (tsMatch.Success)
                {
                    DateTime timestamp = ParseFlexibleTimestamp(tsMatch.Groups[1].Value);
                    string restOfLine = tsMatch.Groups[2].Value.Trim();

                    var levelMatch = LevelTagRegex.Match(restOfLine);
                    var level = levelMatch.Success ? ParseLevel(levelMatch.Groups[1].Value) : LogLevel.Info;

                    string message = restOfLine;
                    if (levelMatch.Success)
                        message = restOfLine[(levelMatch.Index + levelMatch.Length)..].TrimStart(':', '-', ' ');

                    var rawBuilder = new StringBuilder(line);
                    i++;
                    while (i < allLines.Count && !GenericTimestampRegex.IsMatch(allLines[i]) && !string.IsNullOrWhiteSpace(allLines[i]))
                    {
                        rawBuilder.AppendLine();
                        rawBuilder.Append(allLines[i]);
                        message += "\n" + allLines[i];
                        i++;
                    }

                    string raw = rawBuilder.ToString();
                    string firstLine = message.Split('\n')[0];
                    string? statusCode = StatusCodeExtractor.Extract(raw);
                    level = StatusCodeExtractor.DetermineLevel(statusCode, raw, level);

                    entries.Add(new LogEntry
                    {
                        Source = LogSource.FileMobileConsole,
                        Level = level,
                        Type = LogType.Standard,
                        Timestamp = timestamp,
                        Summary = firstLine.Length > 120 ? firstLine[..120] + "..." : firstLine,
                        Message = PayloadFormatter.Format(message),
                        StatusCode = statusCode,
                        RawData = raw,
                        Identifiers = IdentifierExtractor.Extract(raw)
                    });
                }
                else
                {
                    entries.Add(new LogEntry
                    {
                        Source = LogSource.FileMobileConsole,
                        Level = LogLevel.Info,
                        Type = LogType.Standard,
                        Timestamp = DateTime.Now,
                        Summary = line.Length > 120 ? line[..120] + "..." : line,
                        Message = line,
                        RawData = line,
                        Identifiers = IdentifierExtractor.Extract(line)
                    });
                    i++;
                }
            }

            return entries;
        }

        // ═══════════════════════════════════════════════════════
        //                    YARDIMCI METODLAR
        // ═══════════════════════════════════════════════════════

        private DateTime ParseFlexibleTimestamp(string value)
        {
            value = value.Trim().Replace(',', '.');
            if (DateTime.TryParse(value, out var result)) return result;
            if (DateTimeOffset.TryParse(value, out var dto)) return dto.LocalDateTime;
            return DateTime.Now;
        }

        /// <summary>
        /// WebLogic timestamp parse: "Feb 19, 2026 2:08:58,083 PM EET"
        /// </summary>
        private DateTime ParseWebLogicTimestamp(string value)
        {
            value = value.Trim();
            // Milisaniye ayracını normalize et, timezone kısaltmasını kaldır
            // "Feb 19, 2026 2:08:58,083 PM EET" → "Feb 19, 2026 2:08:58.083 PM"
            var normalized = Regex.Replace(value,
                @",(\d{3})\s+([AP]M)\s+\w+$", ".$1 $2");
            normalized = Regex.Replace(normalized, @"\s+[A-Z]{2,4}$", "");

            if (DateTime.TryParse(normalized,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var result))
                return result;

            if (DateTime.TryParse(value, out var fallback)) return fallback;
            return DateTime.Now;
        }

        private static string BuildShortEndpoint(string? url)
        {
            if (url == null) return "";
            try
            {
                var uri = new Uri(url);
                string path = uri.AbsolutePath;
                var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length > 3)
                    path = "/" + string.Join("/", segments.TakeLast(3));
                return path;
            }
            catch { return url.Length > 80 ? url[..80] + "..." : url; }
        }

        private static string? StripQueryString(string? url)
        {
            if (url == null) return null;
            try { return new Uri(url).GetLeftPart(UriPartial.Path); }
            catch { return url; }
        }

        private static LogLevel DetectErrorLevel(string content)
        {
            if (content.Contains("\"_code\" : \"4", StringComparison.OrdinalIgnoreCase) ||
                content.Contains("\"_code\" : \"5", StringComparison.OrdinalIgnoreCase) ||
                content.Contains("\"status\":\"ERROR\"", StringComparison.OrdinalIgnoreCase) ||
                content.Contains("\"result\":\"FAIL\"", StringComparison.OrdinalIgnoreCase))
                return LogLevel.Warning;
            return LogLevel.Info;
        }

        private static LogLevel ParseLevel(string level)
        {
            return level.ToUpperInvariant() switch
            {
                "FATAL" or "CRITICAL" => LogLevel.Fatal,
                "ERROR" or "ERR"      => LogLevel.Error,
                "WARNING" or "WARN"   => LogLevel.Warning,
                "INFO" or "INFORMATION" => LogLevel.Info,
                "DEBUG" or "TRACE" or "VERBOSE" => LogLevel.Debug,
                _ => LogLevel.Info
            };
        }

        private class ApiBlock
        {
            public bool IsRequest { get; set; }
            public List<string> Lines { get; set; } = new();
        }
    }
}
