using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Interfaces;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Parsers
{
    /// <summary>
    /// Android logcat çıktılarını parse eder.
    /// Desteklenen formatlar: Threadtime, Time, Brief, Process, Long, Tag, Studio.
    /// NOT: Android'de uzun payload'lar (ör: bütün bir JSON cevabı) 4KB limitinden dolayı alt alta bölünmüş 
    /// logcat satırları olarak basılır. Bu parser, ardışık olarak aynı TAG'den gelen logları birleştirecek 
    /// "Aggregation (Birleştirme)" yeteneğine sahiptir.
    /// </summary>
    public class LogcatParser : ILogParser
    {
        // 01-15 12:30:45.123  1234  5678 I TagName : message
        private static readonly Regex ThreadtimeRegex = new(
            @"^(\d{4}-)?(\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3})\s+(\d+)\s+(\d+)\s+([VDIWEFA])\s+(.+?)\s*:\s*(.*)",
            RegexOptions.Compiled);

        private static readonly Regex BriefRegex = new(
            @"^([VDIWEFA])/([\S]+)\(\s*(\d+)\):\s*(.*)", RegexOptions.Compiled);

        private static readonly Regex TimeFormatRegex = new(
            @"^(\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3})\s+([VDIWEFA])/([\S]+)\(\s*(\d+)\):\s*(.*)", RegexOptions.Compiled);

        private static readonly Regex ProcessFormatRegex = new(
            @"^([VDIWEFA])\(\s*(\d+)\)\s+(.*?)\s+\((\S+)\)\s*$", RegexOptions.Compiled);

        private static readonly Regex TagFormatRegex = new(
            @"^([VDIWEFA])/([\S]+)\s*:\s*(.*)", RegexOptions.Compiled);

        private static readonly Regex StudioFormatRegex = new(
            @"^(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3})\s+(\d+)-(\d+)\s+(\S+)\s+([VDIWEFA])\s+(.*)", RegexOptions.Compiled);

        private static readonly Regex LongHeaderRegex = new(
            @"^\[\s*(\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3})\s+(\d+):\s*(\d+)\s+([VDIWEFA])/([\S]+)\s*\]", RegexOptions.Compiled);

        private static readonly Regex LogcatHeaderRegex = new(
            @"^-+\s+beginning\s+of\s+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Log dosyalarının başına otomatik eklenen build/branch/commit bilgileri
        // logcat satırı olarak parse edilmemeli; aksi halde DateTime.Now ile parse
        // edildikleri için zaman filtresinde rastgele yerlere düşerler.
        private static readonly Regex BuildBannerRegex = new(
            @"^\s*(Branch Name|Build Time|Last Commit ID|Git Branch|Version|Build Number)\s*:",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public bool CanParse(string fileName, string firstFewLines)
        {
            var lines = firstFewLines.Split('\n');
            int matchCount = 0;
            int linesTested = 0;
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (LogcatHeaderRegex.IsMatch(line)) return true;

                linesTested++;
                if (linesTested > 15) break;

                if (ThreadtimeRegex.IsMatch(line) || BriefRegex.IsMatch(line) ||
                    TimeFormatRegex.IsMatch(line) || ProcessFormatRegex.IsMatch(line) ||
                    TagFormatRegex.IsMatch(line) || StudioFormatRegex.IsMatch(line) ||
                    LongHeaderRegex.IsMatch(line) || 
                    (line.StartsWith("{") && line.Contains("\"message\"") && line.Contains("\"date\"")))
                {
                    matchCount++;
                }

                if (matchCount >= 3) return true;
            }
            return linesTested > 0 && matchCount > 0 && (matchCount * 2 >= linesTested);
        }

        public IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null)
        {
            long length = 0;
            try { length = logStream.Length; } catch {}
            using var reader = new StreamReader(logStream);
            string? line;
            int year = DateTime.Now.Year;

            // State for Long format
            string? longTimestamp = null;
            string? longLevel = null;
            string? longTag = null;

            // State for Aggregation
            LogEntry? currentEntry = null;
            StringBuilder msgBuilder = new StringBuilder();
            StringBuilder rawBuilder = new StringBuilder();
            Dictionary<string, string> currentIdentifiers = new Dictionary<string, string>();

            while ((line = reader.ReadLine()) != null)
            {
                if (progress != null && length > 0)
                {
                    int p = (int)((logStream.Position * 100) / length);
                    progress.Report(p);
                }

                if (string.IsNullOrWhiteSpace(line) || LogcatHeaderRegex.IsMatch(line) || BuildBannerRegex.IsMatch(line))
                    continue;

                LogEntry? parsedLine = null;

                // Test the line against formats
                var longMatch = LongHeaderRegex.Match(line);
                if (longMatch.Success)
                {
                    longTimestamp = longMatch.Groups[1].Value;
                    longLevel = longMatch.Groups[4].Value;
                    longTag = longMatch.Groups[5].Value;
                    continue;
                }

                if (longTimestamp != null)
                {
                    parsedLine = CreateLogEntry(ParseLogcatTimestamp(longTimestamp, year), ParseLogcatLevel(longLevel!), longTag, line.Trim(), line);
                    longTimestamp = null; longLevel = null; longTag = null;
                }
                else if (line.StartsWith("{") && line.Contains("\"date\"") && line.Contains("\"message\""))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        var dateStr = root.TryGetProperty("date", out var d) ? d.GetString() : null;
                        var msgStr = root.TryGetProperty("message", out var m) ? m.GetString() : "";
                        var tagStr = root.TryGetProperty("tag", out var t) ? t.GetString() : "";
                        
                        DateTime ts = DateTime.Now;
                        if (!string.IsNullOrEmpty(dateStr) && DateTime.TryParse(
                                dateStr,
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AssumeLocal,
                                out var parsedDate))
                            ts = parsedDate;

                        LogLevel lvl = LogLevel.Info;
                        if (root.TryGetProperty("priority", out var p))
                        {
                            int prioInt = p.TryGetInt32(out var pi) ? pi : 4;
                            lvl = prioInt switch 
                            { 
                                <= 2 => LogLevel.Debug,   // Verbose
                                3 => LogLevel.Debug,      // Debug
                                4 => LogLevel.Info,       // Info
                                5 => LogLevel.Warning,    // Warn
                                6 => LogLevel.Error,      // Error
                                >= 7 => LogLevel.Fatal    // Fatal / Assert
                            };
                        }

                        // Error Info (Exception) Kontrolü
                        if (lvl == LogLevel.Error || lvl == LogLevel.Fatal)
                        {
                            if (msgStr != null && (msgStr.Contains("Exception") || msgStr.Contains("Error")))
                            {
                                // Error/Exception geçen satırları belirginleştirmek için
                                tagStr = string.IsNullOrEmpty(tagStr) ? "EXCEPTION" : $"{tagStr} | EXCEPTION";
                            }
                        }

                        parsedLine = CreateLogEntry(ts, lvl, tagStr, msgStr ?? "", line);
                    }
                    catch
                    {
                        // JSON parsing failed, fallback to plain text later
                    }
                }
                
                if (parsedLine == null)
                {
                    if (StudioFormatRegex.Match(line) is { Success: true } mStudio)
                    {
                        parsedLine = CreateLogEntry(ParseStudioTimestamp(mStudio.Groups[1].Value), ParseLogcatLevel(mStudio.Groups[5].Value), mStudio.Groups[4].Value.Trim(), mStudio.Groups[6].Value, line);
                    }
                    else if (ThreadtimeRegex.Match(line) is { Success: true } mThread)
                    {
                        string yearPart = mThread.Groups[1].Value;
                        DateTime ts = string.IsNullOrEmpty(yearPart) ? ParseLogcatTimestamp(mThread.Groups[2].Value, year) : ParseStudioTimestamp(yearPart.TrimEnd('-') + "-" + mThread.Groups[2].Value);
                        parsedLine = CreateLogEntry(ts, ParseLogcatLevel(mThread.Groups[5].Value), mThread.Groups[6].Value.Trim(), mThread.Groups[7].Value, line);
                    }
                    else if (TimeFormatRegex.Match(line) is { Success: true } mTime)
                    {
                        parsedLine = CreateLogEntry(ParseLogcatTimestamp(mTime.Groups[1].Value, year), ParseLogcatLevel(mTime.Groups[2].Value), mTime.Groups[3].Value, mTime.Groups[5].Value, line);
                    }
                    else if (ProcessFormatRegex.Match(line) is { Success: true } mProc)
                    {
                        parsedLine = CreateLogEntry(DateTime.Now, ParseLogcatLevel(mProc.Groups[1].Value), mProc.Groups[4].Value, mProc.Groups[3].Value, line);
                    }
                    else if (BriefRegex.Match(line) is { Success: true } mBrief)
                    {
                        parsedLine = CreateLogEntry(DateTime.Now, ParseLogcatLevel(mBrief.Groups[1].Value), mBrief.Groups[2].Value, mBrief.Groups[4].Value, line);
                    }
                    else if (TagFormatRegex.Match(line) is { Success: true } mTag)
                    {
                        parsedLine = CreateLogEntry(DateTime.Now, ParseLogcatLevel(mTag.Groups[1].Value), mTag.Groups[2].Value, mTag.Groups[3].Value, line);
                    }
                    else
                    {
                        // Fallback to plain text
                        parsedLine = new LogEntry
                        {
                            Source = LogSource.FileMobileConsole,
                            Timestamp = DateTime.Now,
                            Level = LogLevel.Info,
                            Message = line,
                            RawData = line
                        };
                    }
                }

                // ═══════ Aggregation Logic ═══════
                if (currentEntry == null)
                {
                    // Starts the very first log
                    currentEntry = parsedLine;
                    msgBuilder.Clear().Append(parsedLine.Message);
                    rawBuilder.Clear().Append(parsedLine.RawData);
                    currentIdentifiers = IdentifierExtractor.Extract(parsedLine.Message);
                }
                else
                {
                    // Continuation kontrolü (B5): önce TAG ve Level eşleşmeli.
                    // Timestamp'i güvenilir olmayan satırlar (ör. Brief/Tag/Process
                    // format dalları DateTime.Now kullanıyor) için zaman kıyası
                    // anlamsız; o yüzden tag+level eşleşmesi varsa time check'i
                    // yumuşak geçsin.
                    bool isSameTag = currentEntry.Tag == parsedLine.Tag && !string.IsNullOrEmpty(currentEntry.Tag);
                    bool isSameLevel = currentEntry.Level == parsedLine.Level;
                    var delta = Math.Abs((parsedLine.Timestamp - currentEntry.Timestamp).TotalSeconds);
                    bool isCloseTime = delta <= 2.0;

                    if (isSameTag && isSameLevel && isCloseTime)
                    {
                        // Eşleşti, önceki loga (mesaja) ekle
                        msgBuilder.AppendLine();
                        // Mesaj kısmından başlıkları (örn: [Tag]) atıp sadece içeriği ekleyelim uzun loglarda
                        string cleanMessage = parsedLine.Message;
                        if (parsedLine.Tag != null && cleanMessage.StartsWith($"[{parsedLine.Tag}] "))
                        {
                            cleanMessage = cleanMessage.Substring(parsedLine.Tag.Length + 3);
                        }
                        else
                        {
                            // Belki köşeli parantez olmadan başlıyordur
                        }
                        
                        msgBuilder.Append(cleanMessage);
                        rawBuilder.AppendLine().Append(parsedLine.RawData);

                        // Extract identifiers again to catch any new ones in the new lines
                        var newIds = IdentifierExtractor.Extract(parsedLine.Message);
                        foreach (var kvp in newIds)
                        {
                            currentIdentifiers[kvp.Key] = kvp.Value;
                        }
                    }
                    else
                    {
                        // Eşleşmedi, demek ki yeni bir log başladı. Mevcut olanı paketle gönder.
                        yield return currentEntry with
                        {
                            Message = msgBuilder.ToString(),
                            RawData = rawBuilder.ToString(),
                            Identifiers = currentIdentifiers.ToDictionary(k => k.Key, v => v.Value)
                        };

                        // Yeni logu başlat
                        currentEntry = parsedLine;
                        msgBuilder.Clear().Append(parsedLine.Message);
                        rawBuilder.Clear().Append(parsedLine.RawData);
                        currentIdentifiers = IdentifierExtractor.Extract(parsedLine.Message);
                    }
                }
            }

            // Flush out anything remaining at the end of the file
            if (currentEntry != null)
            {
                yield return currentEntry with
                {
                    Message = msgBuilder.ToString(),
                    RawData = rawBuilder.ToString(),
                    Identifiers = currentIdentifiers
                };
            }
        }

        private LogEntry CreateLogEntry(DateTime ts, LogLevel lvl, string? tag, string msg, string raw)
        {
            return new LogEntry
            {
                Source = LogSource.FileMobileConsole,
                Timestamp = ts,
                Level = lvl,
                Type = LogType.Standard,
                Message = string.IsNullOrEmpty(tag) ? msg : $"[{tag}] {msg}",
                // TC1: Logcat tag artık Endpoint değil Tag alanına yazılıyor
                Tag = tag,
                RawData = raw
            };
        }

        private DateTime ParseLogcatTimestamp(string dateStr, int year)
        {
            if (DateTime.TryParse(
                    $"{year}-{dateStr}",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal,
                    out var result))
                return result;
            return DateTime.Now;
        }

        private DateTime ParseStudioTimestamp(string dateStr)
        {
            if (DateTime.TryParse(
                    dateStr,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal,
                    out var result))
                return result;
            return DateTime.Now;
        }

        private LogLevel ParseLogcatLevel(string levelChar)
        {
            return levelChar.ToUpperInvariant() switch
            {
                "V" or "D" => LogLevel.Debug,
                "I" => LogLevel.Info,
                "W" => LogLevel.Warning,
                "E" => LogLevel.Error,
                "F" or "A" => LogLevel.Fatal,
                _ => LogLevel.Info
            };
        }
    }
}
