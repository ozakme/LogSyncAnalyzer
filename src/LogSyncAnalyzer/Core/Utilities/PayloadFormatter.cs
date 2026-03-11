using System.Text.Json;
using System.Xml.Linq;

namespace LogSyncAnalyzer.Core.Utilities
{
    /// <summary>
    /// Veritabanından veya dosyalardan çekilen XML ve JSON payload'ları
    /// otomatik olarak okunabilir formata (Pretty-Print) dönüştürür.
    /// Sıkıştırılmış, tek satırlık binlerce karakterlik stringleri
    /// test mühendisinin rahat okuyabileceği girintili formata çevirir.
    /// </summary>
    public static class PayloadFormatter
    {
        public static string Format(string payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) return payload;

            string trimmed = payload.Trim();

            // JSON ise → girintili JSON'a dönüştür
            if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
            {
                try
                {
                    var jsonElement = JsonSerializer.Deserialize<JsonElement>(trimmed);
                    return JsonSerializer.Serialize(jsonElement, new JsonSerializerOptions { WriteIndented = true });
                }
                catch
                {
                    // Geçersiz JSON — ham veriyi dön
                    return payload;
                }
            }

            // XML ise → girintili XML'e dönüştür
            if (trimmed.StartsWith("<"))
            {
                try
                {
                    var doc = XDocument.Parse(trimmed);
                    return doc.ToString();
                }
                catch
                {
                    // Geçersiz XML — ham veriyi dön
                    return payload;
                }
            }

            // Düz metin ise olduğu gibi dön
            return payload;
        }
    }
}
