using System.IO;
using System.Text;
using ClosedXML.Excel;
using LogSyncAnalyzer.Core.Models;

namespace LogSyncAnalyzer.Core.Utilities
{
    /// <summary>
    /// LogEntry listesini TXT, CSV veya XLSX olarak diske yazar.
    /// Seçili satırlar export edilirken tüm kolonlar (Timestamp, Level, Type, StatusCode,
    /// SourceFileName, Endpoint, Summary, Message) korunur.
    /// </summary>
    public static class LogExporter
    {
        private static readonly string[] Headers =
        {
            "Zaman", "Seviye", "Tip", "Durum", "Dosya", "Endpoint/Tag", "Ozet", "Mesaj"
        };

        public static void ExportToTxt(IEnumerable<LogEntry> logs, string filePath)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join("\t", Headers));
            sb.AppendLine(new string('-', 120));

            foreach (var log in logs)
            {
                sb.AppendLine(string.Join("\t",
                    log.Timestamp.ToString("dd.MM.yyyy HH:mm:ss.fff"),
                    log.Level.ToString(),
                    log.Type.ToString(),
                    log.StatusCode ?? string.Empty,
                    log.SourceFileName ?? string.Empty,
                    SanitizeForSingleLine(log.EndpointOrTag),
                    SanitizeForSingleLine(log.Summary),
                    SanitizeForSingleLine(log.Message)));
            }

            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
        }

        public static void ExportToCsv(IEnumerable<LogEntry> logs, string filePath)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(";", Headers.Select(CsvEscape)));

            foreach (var log in logs)
            {
                sb.AppendLine(string.Join(";",
                    CsvEscape(log.Timestamp.ToString("dd.MM.yyyy HH:mm:ss.fff")),
                    CsvEscape(log.Level.ToString()),
                    CsvEscape(log.Type.ToString()),
                    CsvEscape(log.StatusCode ?? string.Empty),
                    CsvEscape(log.SourceFileName ?? string.Empty),
                    CsvEscape(log.EndpointOrTag ?? string.Empty),
                    CsvEscape(log.Summary ?? string.Empty),
                    CsvEscape(log.Message ?? string.Empty)));
            }

            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
        }

        public static void ExportToXlsx(IEnumerable<LogEntry> logs, string filePath)
        {
            using var workbook = new XLWorkbook();
            var sheet = workbook.Worksheets.Add("LogSync Export");

            // Header satırı
            for (int i = 0; i < Headers.Length; i++)
            {
                var headerCell = sheet.Cell(1, i + 1);
                headerCell.Value = Headers[i];
                headerCell.Style.Font.Bold = true;
                headerCell.Style.Fill.BackgroundColor = XLColor.FromArgb(0x1F, 0x6F, 0xEB);
                headerCell.Style.Font.FontColor = XLColor.White;
                headerCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            // Seviye kolonu için ortak stil (tüm hücreler tutarlı → Excel "?" uyarısı vermez)
            sheet.Column(2).Style.Font.Bold = true;
            sheet.Column(2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            int row = 2;
            foreach (var log in logs)
            {
                // Zaman
                sheet.Cell(row, 1).Value = log.Timestamp;
                sheet.Cell(row, 1).Style.DateFormat.Format = "dd.MM.yyyy HH:mm:ss.fff";

                // Seviye — FontColor per-cell yerine tüm hücreye uniform stil +
                // sadece rengi override (Bold kolon stilinden geliyor).
                var lvlCell = sheet.Cell(row, 2);
                lvlCell.Value = log.Level.ToString();
                lvlCell.Style.Font.FontColor = log.Level switch
                {
                    Core.Enums.LogLevel.Fatal => XLColor.FromArgb(0xFF, 0x40, 0x40),
                    Core.Enums.LogLevel.Error => XLColor.FromArgb(0xF8, 0x51, 0x49),
                    Core.Enums.LogLevel.Warning => XLColor.FromArgb(0xD2, 0x99, 0x22),
                    Core.Enums.LogLevel.Info => XLColor.FromArgb(0x58, 0xA6, 0xFF),
                    _ => XLColor.Gray
                };

                sheet.Cell(row, 3).Value = log.Type.ToString();
                sheet.Cell(row, 4).Value = log.StatusCode ?? string.Empty;
                sheet.Cell(row, 5).Value = log.SourceFileName ?? string.Empty;
                sheet.Cell(row, 6).Value = log.EndpointOrTag ?? string.Empty;
                sheet.Cell(row, 7).Value = Truncate(log.Summary, 32000);
                sheet.Cell(row, 8).Value = Truncate(log.Message, 32000);
                row++;
            }

            var usedRange = sheet.Range(1, 1, Math.Max(row - 1, 1), Headers.Length);
            usedRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            usedRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            usedRange.Style.Border.InsideBorderColor = XLColor.FromArgb(0x30, 0x36, 0x3D);
            usedRange.Style.Border.OutsideBorderColor = XLColor.FromArgb(0x30, 0x36, 0x3D);

            sheet.SheetView.FreezeRows(1);
            sheet.RangeUsed()?.SetAutoFilter();

            sheet.Column(1).Width = 22;
            sheet.Column(2).Width = 10;
            sheet.Column(3).Width = 11;
            sheet.Column(4).Width = 9;
            sheet.Column(5).Width = 22;
            sheet.Column(6).Width = 35;
            sheet.Column(7).Width = 55;
            sheet.Column(8).Width = 80;

            workbook.SaveAs(filePath);
        }

        private static string CsvEscape(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            // Önce tüm satır-sonu / kontrol karakterlerini boşluğa çevir
            string cleaned = SanitizeForSingleLine(value);

            bool mustQuote = cleaned.Contains(';') || cleaned.Contains('"');
            if (mustQuote)
            {
                cleaned = "\"" + cleaned.Replace("\"", "\"\"") + "\"";
            }
            return cleaned;
        }

        /// <summary>
        /// Metni tek satıra sıkıştırır. Sadece \r\n değil, Unicode satır ayırıcılar
        /// (\u2028 Line Separator, \u2029 Paragraph Separator, \u0085 NEL), \v, \f
        /// ve tab karakterleri de boşluğa çevrilir. Ardışık boşluklar tekilleştirilir.
        /// </summary>
        private static string SanitizeForSingleLine(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            var sb = new StringBuilder(value.Length);
            bool lastWasSpace = false;
            foreach (char ch in value)
            {
                bool isLineLike =
                    ch == '\r' || ch == '\n' || ch == '\t' || ch == '\v' || ch == '\f' ||
                    ch == '\u2028' || ch == '\u2029' || ch == '\u0085';

                if (isLineLike)
                {
                    if (!lastWasSpace)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    lastWasSpace = ch == ' ';
                }
            }
            return sb.ToString();
        }

        private static string Truncate(string? value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Length <= maxLength ? value : value.Substring(0, maxLength);
        }
    }
}
