using LogSyncAnalyzer.Core.Models;

namespace LogSyncAnalyzer.Engine
{
    /// <summary>
    /// Farklı parser'lardan ve veritabanından çekilip bir havuza atılmış binlerce LogEntry
    /// nesnesini, kullanıcının girdiği serbest arama anahtar kelimelerine göre eşleştiren korelasyon motoru.
    /// 
    /// Mantık: OR (VEYA) — Girilen kriterlerden herhangi biri eşleşirse log dahil edilir.
    /// 
    /// İki aşamalı eşleştirme stratejisi:
    /// 1. Akıllı Çıkarım — IdentifierExtractor'ın önceden çıkardığı Identifiers sözlüğünde arama
    /// 2. Güvenlik Ağı — RawData + Message içinde düz metin araması
    /// </summary>
    public class CorrelationEngine
    {
        /// <summary>
        /// Tüm toplanan logları verilen anahtar kelimelerle filtreler (OR mantığı),
        /// zaman damgasına göre sıralar ve TransactionFlow oluşturur.
        /// </summary>
        /// <param name="allCollectedLogs">Tüm kaynaklardan toplanan log havuzu.</param>
        /// <param name="searchKeywords">Kullanıcının girdiği serbest arama terimleri (OR bağlı).</param>
        /// <returns>Eşleşen loglardan oluşan işlem akışı.</returns>
        public TransactionFlow CorrelateLogs(IEnumerable<LogEntry> allCollectedLogs, IList<string> searchKeywords, bool showOnlyMatches = true)
        {
            var validKeywords = searchKeywords
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim())
                .ToList();

            if (validKeywords.Count == 0)
            {
                return new TransactionFlow
                {
                    CorrelationKey = "Tümü",
                    Logs = allCollectedLogs
                        .Select(l => l with { MatchCount = 0 })
                        .OrderBy(l => l.Timestamp)
                        .ToList()
                };
            }

            var processedLogs = new List<LogEntry>();
            int anyMatchCount = 0;

            foreach (var log in allCollectedLogs)
            {
                int matchCount = GetMatchCount(log, validKeywords);
                
                if (matchCount > 0)
                {
                    processedLogs.Add(log with { MatchCount = matchCount });
                    anyMatchCount++;
                }
                else if (!showOnlyMatches)
                {
                    processedLogs.Add(log with { MatchCount = 0 });
                }
            }

            return new TransactionFlow
            {
                CorrelationKey = string.Join(" OR ", validKeywords),
                Logs = processedLogs.OrderBy(l => l.Timestamp).ToList()
            };
        }

        /// <summary>
        /// Kaç farklı anahtar kelimenin bu log ile eşleştiğini sayar.
        /// </summary>
        private int GetMatchCount(LogEntry log, List<string> keywords)
        {
            int count = 0;
            foreach (var keyword in keywords)
            {
                bool matched = false;

                // Aşama 1: Identifiers
                foreach (var idValue in log.Identifiers.Values)
                {
                    if (idValue.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched && log.RawData.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    matched = true;

                if (!matched && log.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    matched = true;

                if (!matched && log.EndpointOrTag != null && log.EndpointOrTag.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    matched = true;

                if (matched) count++;
            }
            return count;
        }
    }
}
