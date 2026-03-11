using System.IO;
using System.Text.RegularExpressions;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Interfaces;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Parsers
{
    /// <summary>
    /// Android logcat çıktılarını parse eder.
    /// Logcat formatları:
    /// - Standart: "MM-DD HH:MM:SS.SSS PID TID LEVEL TAG: MESSAGE"
    /// - Threadtime: "MM-DD HH:MM:SS.SSS PID TID V TAG: MESSAGE"  
    /// - Brief: "LEVEL/TAG(PID): MESSAGE"
    /// </summary>
    public class LogcatParser : ILogParser
    {
        // Logcat threadtime formatı: "01-15 12:30:45.123  1234  5678 I TagName : message"
        private static readonly Regex ThreadtimeRegex = new(
            @"^(\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3})\s+(\d+)\s+(\d+)\s+([VDIWEFA])\s+(.+?)\s*:\s*(.*)",
            RegexOptions.Compiled);

        // Logcat brief format: "I/TagName(1234): message"
        private static readonly Regex BriefRegex = new(
            @"^([VDIWEFA])/(\S+)\((\s*\d+)\):\s*(.*)",
            RegexOptions.Compiled);

        // Logcat ile başlayan satır: "--------- beginning of main/system"
        private static readonly Regex LogcatHeaderRegex = new(
            @"^-+\s+beginning\s+of\s+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public bool CanParse(string fileName, string firstFewLines)
        {
            // Logcat dosyaları genelde .log veya .txt uzantılıdır
            // İçerik bazlı kontrol yapıyoruz
            if (ThreadtimeRegex.IsMatch(firstFewLines)) return true;
            if (BriefRegex.IsMatch(firstFewLines)) return true;
            if (LogcatHeaderRegex.IsMatch(firstFewLines)) return true;
            return false;
        }

        public IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null)
        {
            long length = 0;
            try { length = logStream.Length; } catch {}
            using var reader = new StreamReader(logStream);
            string? line;
            int year = DateTime.Now.Year;

            while ((line = reader.ReadLine()) != null)
            {
                if (progress != null && length > 0)
                {
                    int p = (int)((logStream.Position * 100) / length);
                    progress.Report(p);
                }

                if (string.IsNullOrWhiteSpace(line) || LogcatHeaderRegex.IsMatch(line))
                    continue;

                // Threadtime formatı dene
                var match = ThreadtimeRegex.Match(line);
                if (match.Success)
                {
                    string dateStr = match.Groups[1].Value;
                    string pid = match.Groups[2].Value;
                    string levelChar = match.Groups[4].Value;
                    string tag = match.Groups[5].Value.Trim();
                    string message = match.Groups[6].Value;

                    yield return new LogEntry
                    {
                        Source = LogSource.FileMobileConsole,
                        Timestamp = ParseLogcatTimestamp(dateStr, year),
                        Level = ParseLogcatLevel(levelChar),
                        Type = LogType.Standard,
                        Message = $"[{tag}] {message}",
                        Endpoint = tag,
                        RawData = line,
                        Identifiers = IdentifierExtractor.Extract(line)
                    };
                    continue;
                }

                // Brief formatı dene
                match = BriefRegex.Match(line);
                if (match.Success)
                {
                    string levelChar = match.Groups[1].Value;
                    string tag = match.Groups[2].Value;
                    string message = match.Groups[4].Value;

                    yield return new LogEntry
                    {
                        Source = LogSource.FileMobileConsole,
                        Timestamp = DateTime.Now,
                        Level = ParseLogcatLevel(levelChar),
                        Type = LogType.Standard,
                        Message = $"[{tag}] {message}",
                        Endpoint = tag,
                        RawData = line,
                        Identifiers = IdentifierExtractor.Extract(line)
                    };
                    continue;
                }

                // Hiçbir formata uymuyorsa düz metin olarak ekle
                yield return new LogEntry
                {
                    Source = LogSource.FileMobileConsole,
                    Level = LogLevel.Info,
                    Type = LogType.Standard,
                    Timestamp = DateTime.Now,
                    Message = line,
                    RawData = line,
                    Identifiers = IdentifierExtractor.Extract(line)
                };
            }
        }

        private DateTime ParseLogcatTimestamp(string dateStr, int year)
        {
            // Logcat: "01-15 12:30:45.123" — yıl bilgisi yok, mevcut yılı ekle
            if (DateTime.TryParse($"{year}-{dateStr}", out var result))
                return result;
            return DateTime.Now;
        }

        private LogLevel ParseLogcatLevel(string levelChar)
        {
            return levelChar.ToUpperInvariant() switch
            {
                "V" => LogLevel.Debug,     // Verbose
                "D" => LogLevel.Debug,
                "I" => LogLevel.Info,
                "W" => LogLevel.Warning,
                "E" => LogLevel.Error,
                "F" or "A" => LogLevel.Fatal, // Fatal / Assert
                _ => LogLevel.Info
            };
        }
    }
}
