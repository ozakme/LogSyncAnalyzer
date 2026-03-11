namespace LogSyncAnalyzer.Core.Models
{
    /// <summary>
    /// Test mühendisinin arayüzdeki form alanlarına gireceği arama kriterlerini
    /// tek bir pakette toplayan model. En az bir kriterin girilmesi zorunludur.
    /// </summary>
    public record CustomerSearchCriteria
    {
        public string? Tckn { get; init; }
        public string? Gsm { get; init; }
        public string? XdslNumber { get; init; }
        public string? InvoiceNumber { get; init; }   // Fatura Numarası
        public string? CustomerNumber { get; init; }   // Müşteri Numarası

        /// <summary>
        /// Kullanıcının en az bir tane bile olsa kriter girip girmediğini kontrol eder.
        /// </summary>
        public bool HasAnyCriteria =>
            !string.IsNullOrWhiteSpace(Tckn) ||
            !string.IsNullOrWhiteSpace(Gsm) ||
            !string.IsNullOrWhiteSpace(XdslNumber) ||
            !string.IsNullOrWhiteSpace(InvoiceNumber) ||
            !string.IsNullOrWhiteSpace(CustomerNumber);
    }
}
