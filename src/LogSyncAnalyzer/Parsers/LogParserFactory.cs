using LogSyncAnalyzer.Core.Interfaces;

namespace LogSyncAnalyzer.Parsers
{
    /// <summary>
    /// Dosya uzantısı ve içerik sniffing ile doğru parser'ı seçen factory.
    /// Kayıtlı tüm parser'lardan CanParse kontrolü yapar, ilk eşleşeni döner.
    /// </summary>
    public class LogParserFactory
    {
        private readonly List<ILogParser> _parsers;

        public LogParserFactory()
        {
            // Sıralama önemli: Daha spesifik parser'lar önce kontrol edilmeli
            _parsers = new List<ILogParser>
            {
                new OutLogParser(),     // WebLogic .out dosyaları (ANSI temizlemeli)
                new SvcLogParser(),     // .svclog uzantısı veya XML içerik
                new XmlLogParser(),     // Standart .xml dosyaları (SvcLog değilse tümünü alır)
                new LogcatParser(),     // Logcat formatı (içerik bazlı)
                new JsonLogParser(),    // .json veya JSON içerik
                new TextLogParser()     // .txt/.log — en genel, son çare
            };
        }

        /// <summary>
        /// Dosya adı ve ilk birkaç satıra göre uygun parser'ı seçer.
        /// </summary>
        /// <param name="fileName">Dosya adı (uzantısıyla).</param>
        /// <param name="firstFewLines">Dosyanın ilk birkaç satırı (content sniffing).</param>
        /// <returns>Uygun parser veya null.</returns>
        public ILogParser? GetParser(string fileName, string firstFewLines)
        {
            foreach (var parser in _parsers)
            {
                if (parser.CanParse(fileName, firstFewLines))
                    return parser;
            }
            return null;
        }

        /// <summary>
        /// Desteklenen dosya uzantıları listesi (UI'da filtre için).
        /// </summary>
        public static string[] SupportedExtensions => new[] { ".txt", ".log", ".svclog", ".json", ".xml", ".out" };
    }
}
