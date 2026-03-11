using System.Text.RegularExpressions;

namespace LogSyncAnalyzer.Core.Utilities
{
    /// <summary>
    /// Log metni veya payload içinden TCKN, GSM, xDSL, SessionId gibi
    /// korelasyon tanımlayıcılarını otomatik olarak çıkaran yardımcı sınıf.
    /// Bulunan tanımlayıcılar LogEntry.Identifiers sözlüğüne eklenir.
    /// </summary>
    public static partial class IdentifierExtractor
    {
        // TCKN: 11 haneli, 0 ile başlamaz
        [GeneratedRegex(@"\b[1-9]\d{10}\b")]
        private static partial Regex TcknRegex();

        // GSM: 05xx, 5xx, +905xx formatları
        [GeneratedRegex(@"\b(?:0?5\d{9}|\+905\d{9})\b")]
        private static partial Regex GsmRegex();

        // xDSL: xDSL/ADSL/VDSL + numara
        [GeneratedRegex(@"\b(?:xDSL|ADSL|VDSL)[_\-]?\d{5,}\b", RegexOptions.IgnoreCase)]
        private static partial Regex XdslRegex();

        // Session/Correlation ID: GUID formatı
        [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
        private static partial Regex GuidRegex();

        /// <summary>
        /// Verilen metin içinden tüm tanımlayıcıları tarar ve bir sözlük olarak döner.
        /// Aynı türden birden fazla eşleşme varsa, virgülle birleştirilir.
        /// </summary>
        /// <param name="text">Taranacak metin (log mesajı veya payload).</param>
        /// <returns>Bulunan tanımlayıcılar sözlüğü.</returns>
        public static Dictionary<string, string> Extract(string text)
        {
            var identifiers = new Dictionary<string, string>();

            if (string.IsNullOrWhiteSpace(text))
                return identifiers;

            // Çok büyük payloadlarda (örneğin 5-10MB base64 verisi) Regex araması
            // thread'i kitleyebilir (Catastrophic Backtracking).
            // TCKN, GSM gibi veriler genellikle SOAP body'nin ilk kısımlarındadır. 
            // Aramayı ilk 10.000 karakter ile sınırlandır.
            string textToScan = text.Length > 10000 ? text[..10000] : text;

            try
            {
                // TCKN eşleşmeleri
                var tcknMatches = TcknRegex().Matches(textToScan);
                if (tcknMatches.Count > 0)
                {
                    identifiers["TCKN"] = string.Join(", ", tcknMatches.Select(m => m.Value).Distinct());
                }

                // GSM eşleşmeleri
                var gsmMatches = GsmRegex().Matches(textToScan);
                if (gsmMatches.Count > 0)
                {
                    identifiers["GSM"] = string.Join(", ", gsmMatches.Select(m => m.Value).Distinct());
                }

                // xDSL eşleşmeleri
                var xdslMatches = XdslRegex().Matches(textToScan);
                if (xdslMatches.Count > 0)
                {
                    identifiers["xDSL"] = string.Join(", ", xdslMatches.Select(m => m.Value).Distinct());
                }

                // GUID / SessionId eşleşmeleri
                var guidMatches = GuidRegex().Matches(textToScan);
                if (guidMatches.Count > 0)
                {
                    identifiers["SessionId"] = string.Join(", ", guidMatches.Select(m => m.Value).Distinct());
                }
            }
            catch
            {
                // Regex timeout veya benzeri hata durumunda
            }

            return identifiers;
        }
    }
}
