using System.Data.Common;
using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;
using Oracle.ManagedDataAccess.Client;

namespace LogSyncAnalyzer.Providers
{
    /// <summary>
    /// Kullanıcının arayüzden gireceği Connection String ve SQL sorgusu ile
    /// doğrudan veritabanına gidip logları çeken sağlayıcı.
    /// Yüksek performanslı DbDataReader kullanır.
    /// </summary>
    public class DatabaseLogProvider
    {
        /// <summary>
        /// Belirtilen bağlantı dizesi ve SQL sorgusu ile veritabanından log çeker.
        /// REQ_DATA ve RES_DATA sütunlarını ayrı LogEntry'lere dönüştürür.
        /// </summary>
        /// <param name="connectionString">Veritabanı bağlantı dizesi.</param>
        /// <param name="sqlQuery">Kullanıcının yazdığı SELECT sorgusu.</param>
        /// <param name="parameters">Sorgu parametreleri (Örn: TCKN, XDSL).</param>
        /// <returns>Parse edilmiş LogEntry listesi.</returns>
        public async Task<IEnumerable<LogEntry>> FetchLogsAsync(
            string connectionString,
            string sqlQuery,
            Dictionary<string, object> parameters)
        {
            var logs = new List<LogEntry>();

            using DbConnection connection = new OracleConnection(connectionString);
            await connection.OpenAsync();

            using DbCommand command = connection.CreateCommand();
            command.CommandText = sqlQuery;

            // Parametreleri (Örn: TCKN, XDSL) sorguya ekle
            foreach (var param in parameters)
            {
                var dbParam = command.CreateParameter();
                dbParam.ParameterName = param.Key;
                dbParam.Value = param.Value;
                command.Parameters.Add(dbParam);
            }

            using DbDataReader reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                // Sütun isimlerinin dinamik olabileceğini varsayıyoruz.
                // Örnek: Kullanıcının SELECT REQ_DATA, RES_DATA, LOG_DATE FROM... yazdığını farz ediyoruz.
                string reqData = GetStringSafe(reader, "REQ_DATA");
                string resData = GetStringSafe(reader, "RES_DATA");
                DateTime logDate = GetDateTimeSafe(reader, "LOG_DATE") ?? DateTime.Now;

                // 1. Request (İstek) logunu oluştur ve formatla
                if (!string.IsNullOrWhiteSpace(reqData))
                {
                    logs.Add(CreateEntryFromPayload(reqData, logDate, LogType.Request));
                }

                // 2. Response (Cevap) logunu oluştur ve formatla
                if (!string.IsNullOrWhiteSpace(resData))
                {
                    logs.Add(CreateEntryFromPayload(resData, logDate, LogType.Response));
                }
            }

            return logs;
        }

        /// <summary>
        /// Payload'dan LogEntry oluşturur. Otomatik olarak:
        /// 1. PayloadFormatter ile pretty-print yapar
        /// 2. IdentifierExtractor ile TCKN/GSM çıkarır
        /// </summary>
        private LogEntry CreateEntryFromPayload(string payload, DateTime logDate, LogType type)
        {
            string formattedMessage = PayloadFormatter.Format(payload);

            return new LogEntry
            {
                Source = LogSource.FileApiTestLog,
                Type = type,
                Timestamp = logDate,
                Message = formattedMessage,
                RawData = payload,
                // Hem Req hem Res içindeki TCKN/GSM'i otomatik çıkarıp eşleştirme için etiketliyoruz
                Identifiers = IdentifierExtractor.Extract(payload)
            };
        }

        /// <summary>
        /// Reader'dan güvenli string okuma. Sütun yoksa veya null ise boş string döner.
        /// </summary>
        private string GetStringSafe(DbDataReader reader, string columnName)
        {
            try { return reader[columnName]?.ToString() ?? string.Empty; }
            catch { return string.Empty; }
        }

        /// <summary>
        /// Reader'dan güvenli DateTime okuma. Sütun yoksa veya dönüşüm başarısızsa null döner.
        /// </summary>
        private DateTime? GetDateTimeSafe(DbDataReader reader, string columnName)
        {
            try { return Convert.ToDateTime(reader[columnName]); }
            catch { return null; }
        }
    }
}
