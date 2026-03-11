using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Collections.Generic;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Interfaces;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Parsers
{
    /// <summary>
    /// Genel XML loglarını veya payload'larını tek bir kayıt olarak parse eder.
    /// .svclog dosyaları SvcLogParser tarafından işlenir, diğer .xml dosyaları buraya düşer.
    /// </summary>
    public class XmlLogParser : ILogParser
    {
        public bool CanParse(string fileName, string firstFewLines)
        {
            if (fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                return true;

            string trimmed = firstFewLines.TrimStart();
            return trimmed.StartsWith("<?xml") || trimmed.StartsWith("<");
        }

        public IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null)
        {
            long length = 0;
            try { length = logStream.Length; } catch {}
            using var reader = new StreamReader(logStream);
            string content = reader.ReadToEnd().Trim();

            if (string.IsNullOrEmpty(content))
                yield break;

            // Eğer dosya çok büyük değilse XDocument ile parse etmeye çalış
            // (Tek tek nodelara bölebilmek için)
            bool isMultiNode = false;
            var parsedEntries = new List<LogEntry>();

            try
            {
                var xdoc = XDocument.Parse(content);
                var root = xdoc.Root;
                if (root != null)
                {
                    // Root'un altındaki tüm elemenanları kontrol et
                    // Eğer hepsi (ya da çoğu) aynı isimdeyse bu bir log dizisidir
                    var children = root.Elements().ToList();
                    if (children.Count > 1)
                    {
                        var firstChildName = children[0].Name.LocalName;
                        int sameNameCount = children.Count(e => e.Name.LocalName == firstChildName);

                        // Çocukların %80'inden fazlası aynı simdeyse ("Log", "Event", "Record" vs.)
                        if ((double)sameNameCount / (double)children.Count >= 0.8)
                        {
                            isMultiNode = true;
                            foreach (var child in children)
                            {
                                parsedEntries.Add(ParseSingleNode(child.ToString()));
                            }
                        }
                    }
                }
            }
            catch
            {
                // XML tam parçalanamadı (belki eksik tag var), fallback yap
            }

            if (!isMultiNode)
            {
                // Standart tek parça XML olarak dön
                yield return ParseSingleNode(content);
            }
            else
            {
                foreach (var entry in parsedEntries)
                {
                    yield return entry;
                }
            }
        }

        private LogEntry ParseSingleNode(string xmlContent)
        {
            // İçeriği formatlayalım
            string formattedMessage = PayloadFormatter.Format(xmlContent);
            
            // İlk satırı özet olarak al
            string firstLine = "XML Kaydı";
            try
            {
                var element = XElement.Parse(xmlContent);
                firstLine = $"<{element.Name.LocalName}> " + 
                            (element.HasElements ? "..." : element.Value.Trim());
            }
            catch 
            {
                var lines = xmlContent.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > 0) firstLine = lines[0].Trim();
            }

            if (firstLine.Length > 120) firstLine = firstLine[..120] + "...";

            string? statusCode = StatusCodeExtractor.Extract(xmlContent);
            LogLevel level = StatusCodeExtractor.DetermineLevel(statusCode, xmlContent, LogLevel.Info);

            return new LogEntry
            {
                Source = LogSource.FileApiTestLog,
                Level = level,
                Type = LogType.Standard,
                Timestamp = DateTime.Now,
                Summary = firstLine,
                Message = formattedMessage,
                StatusCode = statusCode,
                RawData = xmlContent,
                Identifiers = IdentifierExtractor.Extract(xmlContent)
            };
        }
    }
}
