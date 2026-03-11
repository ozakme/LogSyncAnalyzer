using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Interfaces;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Parsers
{
    /// <summary>
    /// WCF .svclog dosyalarını SvcLogViewer benzeri yüksek doğrulukla parse eder.
    ///
    /// Her E2ETraceEvent için:
    /// 1. System: timestamp, severity, activity ID
    /// 2. MessageLog: SOAP payload, direction (REQ/RES), operasyon adı
    /// 3. TraceRecord: genel trace mesajları
    ///
    /// Operasyon adı çıkarım önceliği:
    ///   a) s:Body → ilk child element local-name  (en güvenilir, örn: InquireCustomerContactMedium)
    ///   b) SOAP Action URL → son segment
    ///   c) To URL → son segment
    ///   d) TraceRecord Description
    /// </summary>
    public class SvcLogParser : ILogParser
    {
        public bool CanParse(string fileName, string firstFewLines)
        {
            return fileName.EndsWith(".svclog", StringComparison.OrdinalIgnoreCase)
                || firstFewLines.Contains("<E2ETraceEvent", StringComparison.OrdinalIgnoreCase)
                || firstFewLines.Contains("TraceRecord", StringComparison.OrdinalIgnoreCase);
        }

        public IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null)
        {
            long fileLength = 0;
            try { fileLength = logStream.Length; } catch { }

            // BufferedStream: büyük dosyalar için I/O performansını artırır
            var buffered = new BufferedStream(logStream, 1 << 20); // 1MB buffer

            var settings = new XmlReaderSettings
            {
                ConformanceLevel = ConformanceLevel.Fragment,
                IgnoreWhitespace = true,
                IgnoreComments = true,
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null
            };

            using var reader = XmlReader.Create(buffered, settings);
            int eventCount = 0;
            int lastReportedProgress = -1;

            while (true)
            {
                // reader.Read() hata verirse sonraki elemana atla, dosyayı bırakma
                bool canRead;
                try { canRead = reader.Read(); }
                catch { break; }
                if (!canRead) break;

                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "E2ETraceEvent")
                    continue;

                eventCount++;
                if (progress != null && fileLength > 0 && eventCount % 100 == 0)
                {
                    int p = (int)((logStream.Position * 100) / fileLength);
                    if (p != lastReportedProgress) { progress.Report(p); lastReportedProgress = p; }
                }

                // ReadOuterXml reader'ı otomatik ilerletir — subtree reader dispose sorununu önler
                string? rawXml;
                try { rawXml = reader.ReadOuterXml(); }
                catch
                {
                    // Bu event için okuma başarısız → geç, ama reader'ı ilerlet
                    try { reader.Skip(); } catch { /* ignore */ }
                    continue;
                }
                if (string.IsNullOrWhiteSpace(rawXml)) continue;

                XElement? evt;
                try { evt = XElement.Parse(rawXml); }
                catch { continue; } // Bozuk XML → atla
                if (evt == null) continue;

                // ─── Namespace-agnostic yardımcı ───
                XElement? Desc(XElement? el, string localName) =>
                    el?.Descendants().FirstOrDefault(x => x.Name.LocalName == localName);
                string? Attr(XElement? el, string name) =>
                    el?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

                // ─── SYSTEM ───
                var systemEl = Desc(evt, "System");
                var timeEl   = Desc(systemEl, "TimeCreated");
                DateTime timestamp = DateTime.TryParse(Attr(timeEl, "SystemTime"), out var ts) ? ts : DateTime.Now;

                var severityEl = Desc(systemEl, "Severity") ?? Desc(systemEl, "Level");
                var level      = ParseLevel(severityEl?.Value ?? "");

                var corrEl   = Desc(systemEl, "Correlation");
                string? activityId = Attr(corrEl, "ActivityID");

                // ─── PAYLOAD ───
                var appDataEl  = Desc(evt, "ApplicationData");
                string payloadXml = appDataEl != null
                    ? string.Concat(appDataEl.Nodes().Select(n => n.ToString()))
                    : evt.ToString();

                bool isMessageLog = payloadXml.Contains("MessageLogTraceRecord", StringComparison.OrdinalIgnoreCase);

                // ─── SOAP HEADERS ───
                string? soapAction = Desc(evt, "Action")?.Value?.Trim();
                string? toAddress  = Desc(evt, "To")?.Value?.Trim();

                // ─── OPERASYON ADI ───
                string? operationName = ExtractOperationFromBody(payloadXml);
                if (string.IsNullOrEmpty(operationName) && !string.IsNullOrEmpty(soapAction))
                    operationName = GetLastUrlSegment(soapAction);
                if (string.IsNullOrEmpty(operationName) && !string.IsNullOrEmpty(toAddress))
                    operationName = GetLastUrlSegment(toAddress);

                // ─── SERVİS ADI ───
                string? serviceName = null;
                if (!string.IsNullOrEmpty(toAddress))
                    serviceName = GetServiceName(toAddress);
                else if (!string.IsNullOrEmpty(soapAction))
                {
                    var parts = soapAction.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2) serviceName = parts[^2];
                }

                string? endpoint = null;
                if (!string.IsNullOrEmpty(serviceName) && !string.IsNullOrEmpty(operationName))
                    endpoint = $"{serviceName} / {operationName}";
                else if (!string.IsNullOrEmpty(operationName))
                    endpoint = operationName;
                else if (!string.IsNullOrEmpty(soapAction))
                    endpoint = soapAction.Length > 80 ? soapAction[^80..] : soapAction;
                else if (!string.IsNullOrEmpty(toAddress))
                    endpoint = toAddress.Length > 80 ? toAddress[^80..] : toAddress;

                // ─── YÖN BELİRLE ───
                var logType  = LogType.Standard;
                string direction = "";

                if (isMessageLog)
                {
                    var msgEl  = Desc(evt, "MessageLogTraceRecord");
                    string? source = Attr(msgEl, "Source");

                    if (source != null && source.Contains("Request", StringComparison.OrdinalIgnoreCase))
                    { logType = LogType.Request;  direction = "REQ → "; }
                    else if (source != null && source.Contains("Reply", StringComparison.OrdinalIgnoreCase))
                    { logType = LogType.Response; direction = "← RES "; }
                    else if (payloadXml.Contains("<HttpRequest", StringComparison.OrdinalIgnoreCase))
                    { logType = LogType.Request;  direction = "REQ → "; }
                    else if (payloadXml.Contains("<HttpResponse", StringComparison.OrdinalIgnoreCase)
                          || payloadXml.Contains("Response>", StringComparison.OrdinalIgnoreCase))
                    { logType = LogType.Response; direction = "← RES "; }
                    else if (!string.IsNullOrEmpty(operationName))
                    {
                        if (operationName.EndsWith("Response", StringComparison.OrdinalIgnoreCase)
                         || operationName.Contains("Result", StringComparison.OrdinalIgnoreCase))
                        { logType = LogType.Response; direction = "← RES "; }
                        else if (operationName.Contains("Request", StringComparison.OrdinalIgnoreCase))
                        { logType = LogType.Request;  direction = "REQ → "; }
                    }
                }

                // ─── SUMMARY ───
                string summary;
                if (!string.IsNullOrEmpty(operationName))
                    summary = direction + operationName;
                else if (isMessageLog)
                    summary = direction + "SOAP Mesajı";
                else
                {
                    var traceEl = Desc(evt, "TraceRecord");
                    summary = Desc(traceEl, "Description")?.Value
                           ?? Attr(traceEl, "Severity")
                           ?? "Trace Event";
                }

                // ─── IDENTIFIERS ───
                var identifiers = IdentifierExtractor.Extract(payloadXml);
                if (!string.IsNullOrEmpty(activityId) && activityId != "{00000000-0000-0000-0000-000000000000}")
                    identifiers["ActivityID"] = activityId;

                string? statusCode = StatusCodeExtractor.Extract(payloadXml);
                level = StatusCodeExtractor.DetermineLevel(statusCode, payloadXml, level);

                yield return new LogEntry
                {
                    Source       = LogSource.FileBackendSvcLog,
                    Level        = level,
                    Type         = logType,
                    Timestamp    = timestamp,
                    Summary      = summary.Length > 120 ? summary[..120] + "..." : summary,
                    Message      = payloadXml,
                    Endpoint     = endpoint != null && endpoint.Length > 120 ? endpoint[..120] + "..." : endpoint,
                    StatusCode   = statusCode,
                    RawData      = evt.ToString(),
                    Identifiers  = identifiers
                };
            }
        }


        /// <summary>
        /// SOAP Body'nin ilk child element local-name'ini döner.
        /// Dev payloadlarda (örn 5MB base64) Regex kilitlenmesini önlemek için 
        /// sadece metnin başlarını tarar ve hızlı string arama kullanır.
        /// </summary>
        private static string? ExtractOperationFromBody(string payloadXml)
        {
            if (string.IsNullOrEmpty(payloadXml)) return null;

            try
            {
                int bodyIdx = payloadXml.IndexOf(":Body", StringComparison.OrdinalIgnoreCase);
                if (bodyIdx == -1) bodyIdx = payloadXml.IndexOf("<Body", StringComparison.OrdinalIgnoreCase);

                string searchArea = payloadXml;

                if (bodyIdx != -1)
                {
                    int closeIdx = payloadXml.IndexOf(">", bodyIdx);
                    if (closeIdx != -1 && closeIdx + 1 < payloadXml.Length)
                    {
                        // Body içeriğinin başından 2000 karakter al
                        int len = Math.Min(2000, payloadXml.Length - closeIdx - 1);
                        searchArea = payloadXml.Substring(closeIdx + 1, len);
                    }
                }
                else
                {
                    searchArea = payloadXml.Length > 2000 ? payloadXml[..2000] : payloadXml;
                }

                var matches = Regex.Matches(searchArea, @"<(?:[a-zA-Z0-9_\.-]+:)?([a-zA-Z_][a-zA-Z0-9_\.-]*)(?=[\s>/>])", RegexOptions.None, TimeSpan.FromMilliseconds(50));
                foreach (Match match in matches)
                {
                    string name = match.Groups[1].Value;
                    if (!IsWcfInternalElement(name))
                        return name;
                }
            }
            catch
            {
                // Timeout veya XML parse hatası
            }

            return null;
        }

        private static readonly HashSet<string> _wcfInternalNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Envelope", "Header", "Body", "Fault", "TraceRecord", "MessageLogTraceRecord",
            "ApplicationData", "DataItem", "TraceData", "Security", "Addressing",
            "ReplyTo", "FaultCode", "FaultString", "Detail", "Action", "To",
            "MessageID", "RelatesTo", "From",
            // HTTP ve JSON sarmalayıcı tagler
            "HttpRequest", "HttpResponse", "WebHeaders", "Method", "QueryString", "StatusCode", "StatusDescription",
            "Connection", "Content-Length", "Content-Type", "Accept", "Accept-Encoding", "Accept-Language", "Authorization",
            "Host", "User-Agent", "Request-Info", "Transfer-Encoding", "Date", "X-ORACLE-DMS-ECID", "X-ORACLE-DMS-RID",
            "root", "item", "?xml"
        };

        private static bool IsWcfInternalElement(string name) => _wcfInternalNames.Contains(name);

        /// <summary>
        /// URL'nin son anlamlı segmentini alır.
        /// http://example.com/services/ServiceName/OperationName → "OperationName"
        /// </summary>
        private static string? GetLastUrlSegment(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var parts = url.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // Son segment boşsa bir öncekini al
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string seg = parts[i].Trim();
                if (!string.IsNullOrEmpty(seg) && !seg.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    return seg;
            }
            return null;
        }

        /// <summary>
        /// To URL'inden servis adını çıkarır (.svc içeren segment).
        /// http://example.com/services/SubscriberService.svc → "SubscriberService"
        /// </summary>
        private static string? GetServiceName(string toUrl)
        {
            if (string.IsNullOrEmpty(toUrl)) return null;
            var parts = toUrl.Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts.Reverse())
            {
                if (part.EndsWith(".svc", StringComparison.OrdinalIgnoreCase))
                    return part.Replace(".svc", "", StringComparison.OrdinalIgnoreCase);
            }
            // .svc bulunamazsa son anlamlı segment
            return GetLastUrlSegment(toUrl);
        }

        private LogLevel ParseLevel(string severity)
        {
            return severity.ToLowerInvariant() switch
            {
                "critical" or "fatal" => LogLevel.Fatal,
                "error" => LogLevel.Error,
                "warning" or "warn" => LogLevel.Warning,
                "information" or "info" or "start" or "stop" => LogLevel.Info,
                "verbose" or "debug" => LogLevel.Debug,
                _ => LogLevel.Info
            };
        }
    }
}
