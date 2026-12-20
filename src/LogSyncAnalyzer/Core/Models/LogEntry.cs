using LogSyncAnalyzer.Core.Enums;

namespace LogSyncAnalyzer.Core.Models
{
    /// <summary>
    /// Tüm farklı log dosyalarından okunan satırların dönüştürüldüğü evrensel log nesnesi.
    /// Record kullanarak hem RAM'den tasarruf ediyoruz hem de verilerin
    /// uygulama içinde yanlışlıkla değiştirilmesini (mutability) önlüyoruz.
    /// </summary>
    public record LogEntry
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public DateTime Timestamp { get; init; }
        public LogSource Source { get; init; }
        public LogLevel Level { get; init; }

        /// <summary>
        /// Logun bir istek (Request), cevap (Response) veya standart log olduğunu belirtir.
        /// Arayüzde farklı renklerle gösterilir.
        /// </summary>
        public LogType Type { get; init; } = LogType.Standard;

        /// <summary>
        /// DataGrid'de gösterilen kısa özet satırı.
        /// Tek satır — endpoint veya ilk anlamlı bilgi.
        /// </summary>
        public string Summary { get; init; } = string.Empty;

        /// <summary>
        /// Logun asıl metni (Formatlanmış hali — detay panelinde)
        /// </summary>
        public string Message { get; init; } = string.Empty;

        /// <summary>
        /// Eğer logdan bir endpoint çıkarabildiysek (ör: POST /api/login).
        /// HTTP/servis yolları için kullanılır.
        /// </summary>
        public string? Endpoint { get; init; }

        /// <summary>
        /// Logcat veya benzeri kaynaklardaki "TAG" alanı. Endpoint ile karıştırılmaması
        /// için ayrı bir alan olarak tutulur. UI tek kolon altında gösterirken
        /// <see cref="EndpointOrTag"/> aracılığıyla birleşir (TC1).
        /// </summary>
        public string? Tag { get; init; }

        /// <summary>
        /// UI/Export için birleşik alan: Endpoint varsa Endpoint, yoksa Tag.
        /// Binding tarafında eski "Endpoint" kullanıcılarını kırmamak için
        /// bu yardımcı kullanılır.
        /// </summary>
        public string? EndpointOrTag => !string.IsNullOrEmpty(Endpoint) ? Endpoint : Tag;

        /// <summary>
        /// Logun hangi dosyadan geldiği.
        /// </summary>
        public string SourceFileName { get; init; } = string.Empty;

        /// <summary>
        /// Arama kriteri ile eşleşme sayısı (vurgulama rengini belirler).
        /// 0: Eşleşme yok, 1: Sarı, 2: Turuncu, 3+: Kırmızı
        /// </summary>
        public int MatchCount { get; init; } = 0;

        /// <summary>
        /// HTTP veya Servis durum kodu (örn: 200, 400, 500)
        /// </summary>
        public string? StatusCode { get; init; }

        /// <summary>
        /// Eşleştirme için can alıcı nokta: Bulunan anahtar kelimeler.
        /// Örn: { "TCKN": "12345678901", "GSM": "5551234567" }
        /// ESK5: record ile uyumlu olsun diye read-only dictionary olarak ifşa
        /// ediliyor; parser'lar hâlâ Dictionary&lt;string,string&gt; atayabilir.
        /// </summary>
        public IReadOnlyDictionary<string, string> Identifiers { get; init; } =
            new Dictionary<string, string>();

        /// <summary>
        /// Arıza takibi için ham veriyi (Raw Data) saklamak her zaman hayat kurtarır.
        /// </summary>
        public string RawData { get; init; } = string.Empty;
    }
}
