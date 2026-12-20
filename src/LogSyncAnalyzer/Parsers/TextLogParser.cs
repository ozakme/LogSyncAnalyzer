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

        // ANSI escape dizileri: "\u001b[...m" (renk) ve "\u001b[...K" (silme) vs.
        private static readonly Regex AnsiEscapeRegex = new(
            @"\x1B\[[0-9;?]*[ -/]*[@-~]",
            RegexOptions.Compiled);

        // Build/branch/commit banner satırları: log değil, dosya başlığı.
        private static readonly Regex BuildBannerRegex = new(
            @"^\s*(Branch Name|Build Time|Last Commit ID|Git Branch|Version|Build Number)\s*:",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Charles / Proxyman export: "/* Export Start */" bloğuyla başlayan istek/cevap blokları.
        // Örnek:
        // URL: http://...
        // Method: GET
        // Status: Complete
        // Response: 200 OK
        // Request time: Sun Mar 01 20:24:53 GMT+03:00 2026
        private static readonly Regex CharlesBlockStartRegex = new(
            @"^\s*/\*\s*Export Start\s*\*/",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex CharlesRequestTimeRegex = new(
            @"^Request time:\s*(.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex CharlesResponseLineRegex = new(
            @"^Response:\s*(\d{3})(?:\s+(.+))?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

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
                // Renkli log çıktılarındaki ANSI escape dizilerini (örn. \e[30m, \e[0;39m)
                // parse aşamasında tamamen temizliyoruz; aksi halde timestamp/level
                // regex'leri "[30m2025-..." biçimine takılır ve tüm satırlar fallback'e düşer.
                if (line.IndexOf('\x1B') >= 0)
                    line = AnsiEscapeRegex.Replace(line, "");
                allLines.Add(line);
            }

            // Format tespiti. Charles/Proxyman "/* Export Start */" bannerı API test
            // formatındaki "---------- Request ----------" separator'üyle çakıştığı
            // için Charles kontrolünü BAŞA almak zorundayız.
            bool hasCharlesFormat = allLines.Any(l => CharlesBlockStartRegex.IsMatch(l));
            bool hasApiFormat = !hasCharlesFormat && allLines.Any(l => SeparatorRegex.IsMatch(l.Trim()));
            bool hasOkHttpFormat = !hasApiFormat && !hasCharlesFormat && allLines.Any(l =>
                OkHttpStartTimeRegex.IsMatch(l.Trim()) || OkHttpRequestRegex.IsMatch(l.Trim()));

            if (hasCharlesFormat)
                return ParseCharlesExportLog(allLines);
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
                if (BuildBannerRegex.IsMatch(trimmedLine)) { i++; continue; }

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
        //   CHARLES / PROXYMAN EXPORT FORMAT (/* Export Start */ ...)
        // ═══════════════════════════════════════════════════════

        /// <summary>
        /// Charles Proxy veya Proxyman gibi ağ trafiği yakalama araçlarının
        /// "/* Export Start */" ile başlayan blok çıktılarını parse eder.
        /// Tek bir kayıt hem request hem response alanlarını içerir; bu yüzden
        /// her bloktan Request ve (varsa) Response olmak üzere iki LogEntry üretilir.
        /// </summary>
        private List<LogEntry> ParseCharlesExportLog(List<string> allLines)
        {
            var entries = new List<LogEntry>();
            var blocks = new List<List<string>>();
            List<string>? current = null;
            bool insideExport = false;

            // İstek blokları "URL:" ile başlıyor. "/* Export Start */" ve
            // "/* Export End */" dosyanın genel zarfı; her iki marker arasında kalan
            // tüm "URL:" satırları yeni bir block başlatır.
            foreach (var raw in allLines)
            {
                var l = raw;
                if (CharlesBlockStartRegex.IsMatch(l)) { insideExport = true; continue; }
                if (Regex.IsMatch(l, @"^\s*/\*\s*Export End\s*\*/", RegexOptions.IgnoreCase))
                {
                    if (current != null && current.Count > 0) blocks.Add(current);
                    current = null; insideExport = false; continue;
                }
                if (!insideExport) continue;

                if (Regex.IsMatch(l.TrimStart(), @"^URL\s*:", RegexOptions.IgnoreCase))
                {
                    if (current != null && current.Count > 0) blocks.Add(current);
                    current = new List<string> { l };
                }
                else if (current != null)
                {
                    current.Add(l);
                }
            }
            if (current != null && current.Count > 0) blocks.Add(current);

            foreach (var block in blocks)
            {
                string fullContent = string.Join("\n", block);
                string? url = null, method = null, statusText = null, statusCode = null;
                DateTime reqTime = DateTime.Now, respTime = DateTime.Now;
                bool hasResponse = false;

                foreach (var ln in block)
                {
                    var t = ln.Trim();
                    if (t.StartsWith("URL:", StringComparison.OrdinalIgnoreCase) && url == null)
                        url = t.Substring(4).Trim();
                    else if (t.StartsWith("Method:", StringComparison.OrdinalIgnoreCase) && method == null)
                        method = t.Substring(7).Trim().ToUpperInvariant();
                    else if (CharlesResponseLineRegex.Match(t) is { Success: true } m)
                    {
                        statusCode = m.Groups[1].Value;
                        statusText = m.Groups[2].Success ? m.Groups[2].Value.Trim() : null;
                        hasResponse = true;
                    }
                    else if (t.StartsWith("Request time:", StringComparison.OrdinalIgnoreCase))
                        reqTime = ParseFlexibleTimestamp(t.Substring(13).Trim());
                    else if (t.StartsWith("Response time:", StringComparison.OrdinalIgnoreCase))
                    {
                        respTime = ParseFlexibleTimestamp(t.Substring(14).Trim());
                        hasResponse = true;
                    }
                }

                if (url == null && method == null) continue;

                string shortEp = BuildShortEndpoint(url);
                string? endpoint = url != null ? StripQueryString(url) : null;

                entries.Add(new LogEntry
                {
                    Source = LogSource.FileApiTestLog,
                    Level = LogLevel.Info,
                    Type = LogType.Request,
                    Timestamp = reqTime,
                    Summary = $"REQ → {method ?? "?"} {shortEp}",
                    Message = PayloadFormatter.Format(fullContent),
                    Endpoint = endpoint,
                    RawData = fullContent,
                    Identifiers = IdentifierExtractor.Extract(fullContent)
                });

                if (hasResponse)
                {
                    int statusInt = int.TryParse(statusCode, out var sc) ? sc : 200;
                    var level = statusInt >= 500 ? LogLevel.Error :
                                statusInt >= 400 ? LogLevel.Warning : LogLevel.Info;
                    string statusLabel = statusCode != null
                        ? $"{statusCode} {statusText ?? ""}".Trim()
                        : "Complete";

                    entries.Add(new LogEntry
                    {
                        Source = LogSource.FileApiTestLog,
                        Level = level,
                        Type = LogType.Response,
                        Timestamp = respTime,
                        Summary = $"← RES {statusLabel} {shortEp}",
                        Message = PayloadFormatter.Format(fullContent),
                        Endpoint = endpoint,
                        StatusCode = statusCode,
                        RawData = fullContent,
                        Identifiers = IdentifierExtractor.Extract(fullContent)
                    });
                }
            }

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
                if (BuildBannerRegex.IsMatch(line)) { i++; continue; }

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

        // Java Date.toString() formatı: "Sun Mar 01 20:24:53 GMT+03:00 2026"
        // Charles / Proxyman ve bazı Android araçları timestamp'ı bu şekilde verir.
        private static readonly Regex JavaDateToStringRegex = new(
            @"^(?<dow>\w{3})\s+(?<mon>\w{3})\s+(?<day>\d{1,2})\s+(?<time>\d{2}:\d{2}:\d{2})\s+(?:GMT)?(?<tz>[+-]\d{2}:?\d{2})?\s+(?<year>\d{4})",
            RegexOptions.Compiled);

        private DateTime ParseFlexibleTimestamp(string value)
        {
            value = value.Trim().Replace(',', '.');
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var styles = System.Globalization.DateTimeStyles.AssumeLocal;
            if (DateTime.TryParse(value, culture, styles, out var result)) return result;
            if (DateTimeOffset.TryParse(value, culture, styles, out var dto)) return dto.LocalDateTime;

            // Java Date.toString: "Sun Mar 01 20:24:53 GMT+03:00 2026"
            var jm = JavaDateToStringRegex.Match(value);
            if (jm.Success)
            {
                string iso = $"{jm.Groups["year"].Value}-{jm.Groups["mon"].Value}-{jm.Groups["day"].Value} {jm.Groups["time"].Value}";
                if (DateTime.TryParseExact(iso,
                        new[] { "yyyy-MMM-d HH:mm:ss", "yyyy-MMM-dd HH:mm:ss" },
                        culture, styles, out var javaDt))
                    return javaDt;
            }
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

            if (DateTime.TryParse(
                    value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal,
                    out var fallback))
                return fallback;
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
