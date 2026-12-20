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

        // Yaygın DATA_RECORD alan adları: farklı WSC/OIM/MTS log tabloları aynı
        // kavramı farklı kolon isimleriyle tutabiliyor. Aşağıdaki aday listeleri
        // generic XML logları için endpoint/timestamp/durum çıkarımını mümkün kılar.
        private static readonly string[] TimestampFieldNames = new[]
        {
            "DATE_TIME", "DATETIME", "CDATE", "LOG_DATE", "TTARIH", "TARIH",
            "START_DATE", "END_DATE", "TIMESTAMP", "EVENT_TIME", "REQUEST_TIME",
            "LOG_TIME"
        };

        private static readonly string[] EndpointFieldNames = new[]
        {
            "ENDPOINT_URL", "REQUEST_URI", "URI", "URL", "ENDPOINT",
            "TARGET_URL", "SERVICE_URL"
        };

        private static readonly string[] ServiceFieldNames = new[]
        {
            "SRVC_NAME", "SERVICE_NAME", "SERVIS_ADI"
        };

        private static readonly string[] OperationFieldNames = new[]
        {
            "OPER_NAME", "OPERATION", "OPERATION_NAME", "ISLEM_ADI", "METHOD_NAME"
        };

        private static readonly string[] MethodFieldNames = new[]
        {
            "REQUEST_METHOD", "METHOD", "HTTP_METHOD"
        };

        private static readonly string[] StatusFieldNames = new[]
        {
            "RETURN_CODE", "STATUS_CODE", "HTTP_STATUS", "STATUS", "RESULT_CODE",
            "ERROR_CODE"
        };

        private static readonly string[] DurationFieldNames = new[]
        {
            "GECEN_SURE_MS", "DURATION_MS", "DURATION", "ELAPSED_MS", "RESPONSE_TIME_MS"
        };

        private static readonly string[] ErrorFieldNames = new[]
        {
            "ERROR_MESSAGE", "ERROR", "ERROR_DESC", "FAULT_STRING", "EXCEPTION"
        };

        private LogEntry ParseSingleNode(string xmlContent)
        {
            string formattedMessage = PayloadFormatter.Format(xmlContent);

            string? endpoint = null;
            string? method = null;
            string? statusCode = null;
            string? duration = null;
            string? errorMsg = null;
            string? service = null;
            string? operation = null;
            DateTime timestamp = DateTime.Now;
            bool hasTimestamp = false;
            string firstLine = "XML Kaydı";

            try
            {
                var element = XElement.Parse(xmlContent);

                // Alan isimleri büyük/küçük harfe duyarsız karşılaştırılır.
                string? FindValue(IEnumerable<string> candidates)
                {
                    foreach (var c in candidates)
                    {
                        var match = element.Elements()
                            .FirstOrDefault(e => string.Equals(e.Name.LocalName, c, StringComparison.OrdinalIgnoreCase));
                        if (match != null)
                        {
                            string v = match.Value?.Trim() ?? "";
                            if (!string.IsNullOrEmpty(v)) return v;
                        }
                    }
                    return null;
                }

                endpoint = FindValue(EndpointFieldNames);
                service  = FindValue(ServiceFieldNames);
                operation = FindValue(OperationFieldNames);
                method   = FindValue(MethodFieldNames);
                statusCode = FindValue(StatusFieldNames);
                duration = FindValue(DurationFieldNames);
                errorMsg = FindValue(ErrorFieldNames);

                var tsRaw = FindValue(TimestampFieldNames);
                if (!string.IsNullOrEmpty(tsRaw) &&
                    DateTime.TryParse(tsRaw,
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeLocal,
                        out var parsedTs))
                {
                    timestamp = parsedTs;
                    hasTimestamp = true;
                }

                // Endpoint: önce REQUEST_URI/URL, yoksa SRVC/OPER birleşimi.
                if (string.IsNullOrEmpty(endpoint) && (service != null || operation != null))
                {
                    endpoint = service != null && operation != null
                        ? $"{service}/{operation}"
                        : (service ?? operation);
                }

                // Özet: mümkünse "METHOD endpoint (status, durationms)" şeklinde.
                var sumParts = new List<string>();
                if (!string.IsNullOrEmpty(method)) sumParts.Add(method.ToUpperInvariant());
                if (!string.IsNullOrEmpty(endpoint)) sumParts.Add(endpoint);
                if (sumParts.Count == 0)
                    sumParts.Add($"<{element.Name.LocalName}>");
                var extra = new List<string>();
                if (!string.IsNullOrEmpty(statusCode)) extra.Add($"rc={statusCode}");
                if (!string.IsNullOrEmpty(duration)) extra.Add($"{duration}ms");
                firstLine = string.Join(" ", sumParts);
                if (extra.Count > 0) firstLine += " (" + string.Join(", ", extra) + ")";
            }
            catch
            {
                // XML parse edilemediyse yine de ilk satırı özet olarak verelim
                var lines = xmlContent.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > 0) firstLine = lines[0].Trim();
            }

            if (firstLine.Length > 140) firstLine = firstLine[..140] + "...";

            // Level belirleme: ERROR_MESSAGE varsa error, RETURN_CODE/STATUS_CODE 4xx/5xx/!=100 warning/error.
            LogLevel level = LogLevel.Info;
            if (!string.IsNullOrEmpty(errorMsg))
            {
                level = LogLevel.Error;
            }
            else if (!string.IsNullOrEmpty(statusCode) && int.TryParse(statusCode, out int sc))
            {
                // HTTP kodları (200/400/500) ve ekstern servislerin "100=OK, !=100=hata" konvansiyonu
                if (sc >= 500) level = LogLevel.Error;
                else if (sc >= 400) level = LogLevel.Warning;
                else if (sc != 100 && sc != 200 && sc != 0) level = LogLevel.Warning;
            }
            // Metin tabanlı fallback (StatusCodeExtractor) yine devrede: ör. RETURN_MESSAGE alanında
            // "ERROR" geçen kayıtları yakalar.
            var extractorLevel = StatusCodeExtractor.DetermineLevel(statusCode, xmlContent, level);
            if (extractorLevel > level) level = extractorLevel;

            // Type: method/endpoint varsa Request, response_xml alanı da varsa yine de bir Request sayarız.
            // XML log tabloları genelde tek satırda request+response tutuyor; onu Standard tipinde bırakıyoruz.
            LogType type = (method != null || endpoint != null) ? LogType.Request : LogType.Standard;

            return new LogEntry
            {
                Source = LogSource.FileApiTestLog,
                Level = level,
                Type = type,
                Timestamp = hasTimestamp ? timestamp : DateTime.Now,
                Summary = firstLine,
                Message = formattedMessage,
                Endpoint = endpoint,
                StatusCode = statusCode,
                RawData = xmlContent,
                Identifiers = IdentifierExtractor.Extract(xmlContent)
            };
        }
    }
}
