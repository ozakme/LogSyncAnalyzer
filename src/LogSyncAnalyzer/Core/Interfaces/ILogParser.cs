using System.IO;
using LogSyncAnalyzer.Core.Models;

namespace LogSyncAnalyzer.Core.Interfaces
{
    /// <summary>
    /// Sisteme yeni bir log formatı eklemek istediğimizde, mevcut kodun hiçbir yerine
    /// dokunmadan sadece bu interface'den türeyen yeni bir sınıf yazacağız.
    /// Open/Closed Principle (Açık/Kapalı Prensibi) uygulanmıştır.
    /// </summary>
    public interface ILogParser
    {
        /// <summary>
        /// Dosyanın veya stream'in bu parser'a uygun olup olmadığını kontrol eder.
        /// </summary>
        /// <param name="fileName">Dosya adı (uzantısıyla birlikte).</param>
        /// <param name="firstFewLines">Dosyanın ilk birkaç satırı (content sniffing için).</param>
        /// <returns>Bu parser dosyayı işleyebiliyorsa true.</returns>
        bool CanParse(string fileName, string firstFewLines);

        /// <summary>
        /// Devasa dosyaları RAM'i şişirmeden okumak için IEnumerable kullanıyoruz (Yield Return).
        /// Her bir log satırı teker teker üretilir. İsteğe bağlı progress raporlaması yapılabilir.
        /// </summary>
        /// <param name="logStream">Okunacak log dosyasının stream'i.</param>
        /// <param name="progress">İlerleme yüzdesini bildirmek için (0-100)</param>
        /// <returns>LogEntry nesnelerinin tembel (lazy) koleksiyonu.</returns>
        IEnumerable<LogEntry> Parse(Stream logStream, IProgress<int>? progress = null);
    }
}
