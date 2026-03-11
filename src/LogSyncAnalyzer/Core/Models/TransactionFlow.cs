namespace LogSyncAnalyzer.Core.Models
{
    /// <summary>
    /// Farklı loglardan toplanan ve aynı TCKN veya GSM'e sahip olan LogEntry'leri
    /// gruplayıp ekrana basacağımız "İşlem" nesnesi.
    /// </summary>
    public record TransactionFlow
    {
        /// <summary>
        /// Eşleşmenin sağlandığı anahtar (Örn: "TCKN: 12345678901")
        /// </summary>
        public string CorrelationKey { get; init; } = string.Empty;

        /// <summary>
        /// O işleme ait, zaman damgasına göre sıralanmış tüm loglar.
        /// IReadOnlyList kullanarak listenin dışarıdan bozulmasını engelliyoruz.
        /// </summary>
        public IReadOnlyList<LogEntry> Logs { get; init; } = Array.Empty<LogEntry>();

        /// <summary>
        /// İşlemin başlangıç zamanı.
        /// </summary>
        public DateTime StartTime => Logs.FirstOrDefault()?.Timestamp ?? DateTime.MinValue;

        /// <summary>
        /// İşlemin bitiş zamanı.
        /// </summary>
        public DateTime EndTime => Logs.LastOrDefault()?.Timestamp ?? DateTime.MaxValue;

        /// <summary>
        /// İşlemin toplam ne kadar sürdüğünü (Latency) bulmak test süreçleri için kritiktir.
        /// </summary>
        public TimeSpan Duration => EndTime - StartTime;
    }
}
