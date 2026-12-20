using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LogSyncAnalyzer.Core.Interfaces;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Parsers
{
    public partial class OutLogParser : ILogParser
    {
        // Temizlemek istediğimiz terminal escape sequence'leri (\x1b, \e, veya \033)
        // [30m, [0;39m, \x1B[34m vb.
        [GeneratedRegex(@"\x1B\[[0-9;]*[a-zA-Z]?", RegexOptions.Compiled)]
        private static partial Regex AnsiColorRegex();

        // WebLogic .out formatını parse eden ana regex
        // Örnek temiz satır: 2025-12-29 18:43:16,423 INFO [[ACTIVE] ExecuteThread: '7' for queue: 'weblogic.kernel.Default (self-tuning)'] [ADSL_NO=8830466972][Session=XfFqxu6l4xmOL...] tr.com.turktelekom.oim.filter.LogHeaderFilter: https://regonlineislemler.turktelekom.com.tr/
        // Timestamp (2025-12-29 18:43:16,423) -> \d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},\d{3}
        [GeneratedRegex(@"^(?<Timestamp>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},\d{3})\s+(?<Level>[A-Z]+)\s+\[(?<Thread>[^\]]*)\]\s+(?<Identifiers>(?:\[[^\]]+\])*)\s*(?<Logger>[^:]+):\s*(?<Message>.*)$", RegexOptions.Compiled)]
        private static partial Regex WebLogicLogRegex();

        public bool CanParse(string fileName, string firstFewLines)
        {
            if (fileName.EndsWith(".out", StringComparison.OrdinalIgnoreCase))
                return true;

            string cleanLines = AnsiColorRegex().Replace(firstFewLines, "");
            return cleanLines.Contains("weblogic.kernel.Default") || 
                   WebLogicLogRegex().IsMatch(cleanLines.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
        }

        public IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null)
        {
            using var reader = new StreamReader(logStream);
            long totalBytes = logStream.Length;
            long readBytes = 0;
            int lastPercent = -1;

            LogEntry? currentLog = null;
            var messageBuffer = new System.Text.StringBuilder();

            string? rawLine;
            while ((rawLine = reader.ReadLine()) != null)
            {
                readBytes += System.Text.Encoding.UTF8.GetByteCount(rawLine) + Environment.NewLine.Length;
                int currentPercent = totalBytes > 0 ? (int)((readBytes * 100) / totalBytes) : 0;

                if (currentPercent != lastPercent && progress != null)
                {
                    progress.Report(currentPercent);
                    lastPercent = currentPercent;
                }

                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;

                // 1. ANSI kodlarını temizle
                string cleanLine = AnsiColorRegex().Replace(rawLine, "").Trim();

                if (string.IsNullOrWhiteSpace(cleanLine))
                    continue;

                // 2. Yeni log başlangıcı mı kontrol et
                var match = WebLogicLogRegex().Match(cleanLine);
                if (match.Success)
                {
                    // Önceki logu bitir ve yield yap
                    if (currentLog != null)
                    {
                        yield return FinalizeLogEntry(currentLog, messageBuffer.ToString());
                        messageBuffer.Clear();
                    }

                    // Yeni logu başlat
                    DateTime.TryParse(
                        match.Groups["Timestamp"].Value,
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeLocal,
                        out DateTime timestamp);
                    LogLevel level = ParseLevel(match.Groups["Level"].Value);
                    string thread = match.Groups["Thread"].Value.Trim();
                    string identifiersRaw = match.Groups["Identifiers"].Value.Trim();
                    string logger = match.Groups["Logger"].Value.Trim();
                    string message = match.Groups["Message"].Value.Trim();

                    // IdentifierExtractor ile metindeki ADSL/TCKN gibi kalıpları çıkar
                    var extractedIds = IdentifierExtractor.Extract(cleanLine);

                    // Ayrıca köşeli parantez içindeki Key=Value (örn: [ADSL_NO=...]) değerlerini de ekle
                    ExtractKeyValues(identifiersRaw, extractedIds);

                    currentLog = new LogEntry()
                    {
                        Timestamp = timestamp,
                        Type = LogType.Standard,
                        Level = level,
                        Summary = Truncate(message, 150),
                        Message = "", // Finalize aşamasında atanacak
                        RawData = rawLine,
                        Source = LogSource.Unknown,
                        Endpoint = logger,
                        Identifiers = extractedIds,
                        MatchCount = 0
                    };

                    messageBuffer.AppendLine(message);
                }
                else
                {
                    // Regex eşleşmediyse, muhtemelen çok satırlı bir logun devamıdır (StackTrace vs.)
                    if (currentLog != null)
                    {
                        messageBuffer.AppendLine(cleanLine);
                        // RawData'ya eklerken satır sonu formatını koru
                        currentLog = currentLog with { RawData = currentLog.RawData + Environment.NewLine + rawLine };
                    }
                }
            }

            // Son kalan logu gönder
            if (currentLog != null)
            {
                yield return FinalizeLogEntry(currentLog, messageBuffer.ToString());
            }

            progress?.Report(100);
        }

        private LogEntry FinalizeLogEntry(LogEntry log, string fullMessage)
        {
            string msg = fullMessage.Trim();
            string summary = log.Summary;

            var lines = msg.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length > 0 && lines[0].Length > 0)
            {
                summary = Truncate(lines[0], 150);
            }

            return log with
            {
                Message = msg,
                Summary = summary
            };
        }

        private void ExtractKeyValues(string identifiersRaw, Dictionary<string, string> targetDict)
        {
            if (string.IsNullOrWhiteSpace(identifiersRaw)) return;

            var matches = Regex.Matches(identifiersRaw, @"\[(?<Key>[^=]+)=(?<Value>[^\]]+)\]");
            foreach (Match m in matches)
            {
                string key = m.Groups["Key"].Value.Trim();
                string val = m.Groups["Value"].Value.Trim();
                
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(val))
                {
                    targetDict[key] = val;
                }
            }
        }

        private LogLevel ParseLevel(string levelStr)
        {
            return levelStr.ToUpperInvariant() switch
            {
                "INFO" => LogLevel.Info,
                "WARNING" or "WARN" => LogLevel.Warning,
                "ERROR" or "SEVERE" or "FATAL" => LogLevel.Error,
                "DEBUG" or "TRACE" => LogLevel.Debug,
                _ => LogLevel.Info
            };
        }

        private string Truncate(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length <= maxChars ? value : value.Substring(0, maxChars) + "...";
        }
    }
}
