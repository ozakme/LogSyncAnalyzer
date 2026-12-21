namespace LogSyncAnalyzer.Core.Enums
{
    /// <summary>
    /// Export sırasında hangi satır kümesinin hedef alınacağını belirler.
    /// </summary>
    public enum ExportScope
    {
        /// <summary>Kullanıcının DataGrid'de aktif olarak işaretlediği satırlar.</summary>
        SelectedRows,

        /// <summary>Mevcut filtre/arama sonucunda ekranda görünen tüm satırlar.</summary>
        DisplayedAll,

        /// <summary>Oturumda yüklenmiş tüm satırlar (filtresiz, ham).</summary>
        AllLoaded
    }

    /// <summary>
    /// Export edilecek satırlar üzerinde uygulanacak ek seviye (LogLevel) filtresi.
    /// Scope'tan bağımsız olarak üstüne binen bir ikinci eleme katmanıdır.
    /// </summary>
    public enum ExportLevelFilter
    {
        /// <summary>Seviye filtresi uygulanmaz (tüm seviyeler).</summary>
        All,

        /// <summary>Sadece Error ve Fatal seviyeleri dışa aktarılır.</summary>
        ErrorsOnly,

        /// <summary>Warning, Error ve Fatal seviyeleri dışa aktarılır.</summary>
        WarningsAndErrors
    }
}
