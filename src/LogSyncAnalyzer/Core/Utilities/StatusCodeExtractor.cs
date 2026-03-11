using System;
using System.Text.RegularExpressions;
using LogSyncAnalyzer.Core.Enums;

namespace LogSyncAnalyzer.Core.Utilities
{
    public static class StatusCodeExtractor
    {
        // JSON/XML içindeki yaygın hata/durum kodu anahtarları
        private static readonly Regex JsonCodeRegex = new(
            @"""(?:code|statusCode|tranStatusCode|status|returnCode)""\s*:\s*""?([a-zA-Z0-9_\-]+)""?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // XML Node'ları: <StatusCode>500</StatusCode> vb.
        private static readonly Regex XmlCodeRegex = new(
            @"<(?:[a-zA-Z0-9_\.-]+:)?(?:StatusCode|Status|Code|Result|FaultCode)[^>]*>([^<]+)</",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Exception formatları (Örn: java.net.ConnectException, NullReferenceException, TimeoutException)
        private static readonly Regex ExceptionRegex = new(
            @"([a-zA-Z0-9_\.]*Exception\b)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Payload içerisinden Durum Kodunu (StatusCode) veya hata kaynağını (Fail, Error, Exception adı) çıkarır.
        /// </summary>
        public static string? Extract(string payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) return null;

            // Dev payloadlarda arama yaparken UI ipliğini/arka plan görevini tamamen kilitlememek için:
            string textToScan = payload.Length > 10000 ? payload[..10000] : payload;

            // 1. JSON (Tüm eşleşmelere bak, 'fail' veya 'error' varsa önceliklendir)
            string? firstJsonVal = null;
            var jsonMatches = JsonCodeRegex.Matches(textToScan);
            foreach (Match m in jsonMatches)
            {
                string val = m.Groups[1].Value.Trim();
                if (val.Equals("null", StringComparison.OrdinalIgnoreCase)) val = "fail";
                
                string lower = val.ToLowerInvariant();
                if (lower == "fail" || lower == "error" || lower == "false")
                {
                    return Truncate(val); // Hata öncelikli
                }
                if (firstJsonVal == null) firstJsonVal = val;
            }

            // 2. XML
            string? firstXmlVal = null;
            var xmlMatches = XmlCodeRegex.Matches(textToScan);
            foreach (Match m in xmlMatches)
            {
                string val = m.Groups[1].Value.Trim();
                string lower = val.ToLowerInvariant();
                
                if (lower == "fail" || lower == "error" || lower == "false")
                {
                    return Truncate(val);
                }
                if (firstXmlVal == null) firstXmlVal = val;
            }

            // 3. Exception (Hata öncelikli. JSON/XML'de 'başarılı' dönse bile Exception fırlamışsa yakala!)
            var exceptionMatch = ExceptionRegex.Match(textToScan);
            if (exceptionMatch.Success)
            {
                string exc = exceptionMatch.Groups[1].Value;
                var parts = exc.Split('.'); // "java.net.ConnectException" -> "ConnectException"
                return Truncate(parts[^1]);
            }

            // JSON veya XML'den dönen 'Success', '200 OK' türü pozitif sonuçlar (Hata yoksa buraya ulaşır)
            if (firstJsonVal != null) return Truncate(firstJsonVal);
            if (firstXmlVal != null) return Truncate(firstXmlVal);

            // 4. Genel Hata Terimleri Fallback
            if (textToScan.Contains("GENERAL_ERROR", StringComparison.OrdinalIgnoreCase)) return "GENERAL_ERROR";
            if (textToScan.Contains("CONNECTION_REFUSED", StringComparison.OrdinalIgnoreCase)) return "ConnRefused";
            if (Regex.IsMatch(textToScan, @"\bTIMEOUT\b", RegexOptions.IgnoreCase)) return "Timeout";
            
            return null;
        }

        /// <summary>
        /// Tespit edilen duruma (Status) göre uygun LogLevel seviyesini döner.
        /// Kod tespiti yoksa, payload içinde direkt Error/Fail anahtar kelimelerini tarar.
        /// </summary>
        public static LogLevel DetermineLevel(string? statusCode, string payload, LogLevel defaultLevel = LogLevel.Info)
        {
            if (!string.IsNullOrEmpty(statusCode))
            {
                string lower = statusCode.ToLowerInvariant();
                if (lower == "fail" || lower == "error" || lower.Contains("exception") || 
                    lower == "general_error" || lower.Contains("timeout") || lower.Contains("refused"))
                    return LogLevel.Error;

                // "200 OK" gibi boşluklu gelen stringlerin sadece rakam kısmını almaya çalış
                var match = Regex.Match(lower, @"\d+");
                if (match.Success && int.TryParse(match.Value, out int sc))
                {
                    if (sc >= 500) return LogLevel.Error;
                    if (sc >= 400) return LogLevel.Warning;
                    if (sc >= 200 && sc < 300) return LogLevel.Info;
                    return LogLevel.Info; // Eğer 100 veya 300'lü ise yine Info saysın
                }
                
                // Başarılı bir string algılandı ama parse edilemediyse (Örn: "success", "ok") hata taramasına düşmesin
                if (lower == "success" || lower == "ok" || lower == "0") return LogLevel.Info;
            }

            // Eğer statusCode bulunamadıysa ama payload bariz şekilde hata basıyorsa (SADECE statusCode NULL ise)
            if (string.IsNullOrEmpty(statusCode) && !string.IsNullOrWhiteSpace(payload))
            {
                string textToScan = payload.Length > 10000 ? payload[..10000] : payload;
                if (textToScan.Contains("\"fail\"", StringComparison.OrdinalIgnoreCase) ||
                    textToScan.Contains("\"error\"", StringComparison.OrdinalIgnoreCase) ||
                    textToScan.Contains("<Result>Fail</Result>", StringComparison.OrdinalIgnoreCase) ||
                    ExceptionRegex.IsMatch(textToScan))
                {
                    return LogLevel.Error;
                }
            }
            
            return defaultLevel;
        }

        private static string Truncate(string val)
        {
            return val.Length > 20 ? val[..20] : val;
        }
    }
}
