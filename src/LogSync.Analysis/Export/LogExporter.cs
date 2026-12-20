using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClosedXML.Excel;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;

namespace LogSync.Analysis.Export;

/// <summary>
/// Exchange listesini CSV, XLSX ya da JSON olarak yazar. Her exchange'in iki tarafı ayrı satırdır.
/// Gövdeler bellekte yoksa <see cref="ILogRepository"/>'den çekilir.
/// Metotlar eşzamanlıdır ve uzun sürebilir: UI'dan <c>Task.Run</c> ile çağrılmalı.
/// CSV ve JSON akış halinde yazılır; XLSX (ClosedXML) tüm sayfayı bellekte kurar.
/// </summary>
public static class LogExporter
{
    public const int ExcelMaxCellChars = 32_767;
    public const int ExcelMaxRows = 1_048_576;
    public const string TruncationMarker = " …[kırpıldı]";
    public const string TimestampFormat = "dd.MM.yyyy HH:mm:ss.fff";

    public static IReadOnlyList<string> Headers { get; } =
        ["Çift No", "Yön", "Zaman", "Seviye", "Durum", "Dosya", "Endpoint/Operasyon", "Özet", "Gövde"];

    private const string ExcelTimestampFormat = "dd.mm.yyyy hh:mm:ss.000";
    private static readonly ExportOptions Defaults = new();

    /// <summary>Exchange'leri satırlara açar (Request önce). Gövde seçeneklere göre çekilir ve kırpılır.</summary>
    public static IEnumerable<ExportRow> BuildRows(
        IEnumerable<LogExchange> exchanges,
        ILogRepository? repository,
        ExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        options ??= Defaults;
        var zone = options.TimeZone ?? TimeZoneInfo.Local;
        int pairNo = 0;
        foreach (var exchange in exchanges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pairNo++;
            if (exchange.Request is { } request) yield return ToRow(pairNo, request, repository, options, zone);
            if (exchange.Response is { } response) yield return ToRow(pairNo, response, repository, options, zone);
        }
    }

    public static ExportResult Export(
        ExportFormat format,
        IEnumerable<LogExchange> exchanges,
        ILogRepository? repository,
        Stream output,
        ExportOptions? options = null,
        CancellationToken cancellationToken = default) => format switch
        {
            ExportFormat.Csv => ExportCsv(exchanges, repository, output, options, cancellationToken),
            ExportFormat.Xlsx => ExportXlsx(exchanges, repository, output, options, cancellationToken),
            ExportFormat.Json => ExportJson(exchanges, repository, output, options, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

    /// <summary>Dosyaya yazar; hata ya da iptal olursa yarım dosya silinir.</summary>
    public static ExportResult ExportToFile(
        ExportFormat format,
        IEnumerable<LogExchange> exchanges,
        ILogRepository? repository,
        string filePath,
        ExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        try
        {
            using var stream = new FileStream(filePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
            return Export(format, exchanges, repository, stream, options, cancellationToken);
        }
        catch
        {
            try { File.Delete(filePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>
    /// <c>;</c> ayraçlı, UTF-8 BOM'lu CSV (Excel Türkçe karakterleri doğru açar). Her hücre tek satıra indirilir;
    /// <c>= + - @</c>, sekme ya da CR ile başlayan hücrelerin başına <c>'</c> eklenir (formül enjeksiyonu).
    /// </summary>
    public static ExportResult ExportCsv(
        IEnumerable<LogExchange> exchanges,
        ILogRepository? repository,
        Stream output,
        ExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        options ??= Defaults;
        using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 1 << 16, leaveOpen: true)
        {
            NewLine = "\r\n",
        };

        var headers = options.IncludeBodies ? Headers : Headers.Take(Headers.Count - 1).ToList();
        writer.WriteLine(string.Join(';', headers.Select(CsvField)));

        int rows = 0, truncated = 0, pairNo = 0;
        foreach (var row in BuildRows(exchanges, repository, options, cancellationToken))
        {
            rows++;
            pairNo = row.PairNo;
            if (row.BodyTruncated) truncated++;

            writer.Write(row.PairNo.ToString(CultureInfo.InvariantCulture));
            WriteCsvCell(writer, row.Direction);
            WriteCsvCell(writer, row.LocalTime?.ToString(TimestampFormat, CultureInfo.InvariantCulture));
            WriteCsvCell(writer, row.Level);
            WriteCsvCell(writer, row.Status);
            WriteCsvCell(writer, row.File);
            WriteCsvCell(writer, row.EndpointOrOperation);
            WriteCsvCell(writer, row.Summary);
            if (options.IncludeBodies) WriteCsvCell(writer, row.Body);
            writer.WriteLine();
        }

        writer.Flush();
        return new ExportResult(pairNo, rows, truncated, 0);
    }

    /// <summary>
    /// XLSX: kalın/renkli başlık, otomatik filtre, ilk satır sabit. Metin hücreleri Excel sınırına (32.767) göre
    /// kırpılır, XML'de geçersiz kontrol karakterleri U+FFFD olur. Satır sınırını aşan kayıtlar
    /// <see cref="ExportResult.SkippedRows"/>'ta sayılır.
    /// </summary>
    public static ExportResult ExportXlsx(
        IEnumerable<LogExchange> exchanges,
        ILogRepository? repository,
        Stream output,
        ExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        options ??= Defaults;
        int columns = options.IncludeBodies ? Headers.Count : Headers.Count - 1;

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SafeSheetName(options.SheetName));

        for (int c = 0; c < columns; c++) sheet.Cell(1, c + 1).Value = Headers[c];
        var header = sheet.Range(1, 1, 1, columns);
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = XLColor.FromArgb(0x1F, 0x6F, 0xEB);
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        int r = 1, rows = 0, truncated = 0, skipped = 0, pairNo = 0;
        foreach (var row in BuildRows(exchanges, repository, options, cancellationToken))
        {
            pairNo = row.PairNo;
            if (r >= ExcelMaxRows)
            {
                skipped++;
                continue;
            }
            r++;
            rows++;

            sheet.Cell(r, 1).Value = row.PairNo;
            sheet.Cell(r, 2).Value = XlText(row.Direction, ref truncated);
            if (row.LocalTime is { } time) sheet.Cell(r, 3).Value = time;
            sheet.Cell(r, 4).Value = XlText(row.Level, ref truncated);
            sheet.Cell(r, 5).Value = XlText(row.Status, ref truncated);
            sheet.Cell(r, 6).Value = XlText(row.File, ref truncated);
            sheet.Cell(r, 7).Value = XlText(row.EndpointOrOperation, ref truncated);
            sheet.Cell(r, 8).Value = XlText(row.Summary, ref truncated);
            if (options.IncludeBodies)
            {
                bool before = row.BodyTruncated;
                int t = 0;
                sheet.Cell(r, 9).Value = XlText(row.Body, ref t);
                if (before || t > 0) truncated++;
            }
        }

        sheet.Column(3).Style.DateFormat.Format = ExcelTimestampFormat;
        sheet.SheetView.FreezeRows(1);
        sheet.Range(1, 1, Math.Max(r, 1), columns).SetAutoFilter();
        double[] widths = [8, 10, 24, 9, 8, 24, 36, 50, 80];
        for (int c = 0; c < columns; c++) sheet.Column(c + 1).Width = widths[c];

        cancellationToken.ThrowIfCancellationRequested();
        workbook.SaveAs(output);
        return new ExportResult(pairNo, rows, truncated, skipped);
    }

    /// <summary>
    /// JSON: <c>{ "exchanges": [ { pairNo, pairing, durationMs, request, response } ], "exchangeCount", "rowCount" }</c>.
    /// Zaman damgaları ISO-8601 (kaynak ofsetiyle) yazılır. Akış halinde yazılır.
    /// </summary>
    public static ExportResult ExportJson(
        IEnumerable<LogExchange> exchanges,
        ILogRepository? repository,
        Stream output,
        ExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        ArgumentNullException.ThrowIfNull(output);
        options ??= Defaults;

        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

        int pairNo = 0, rows = 0, truncated = 0;
        writer.WriteStartObject();
        writer.WriteString("generator", "LogSync Analyzer");
        writer.WriteStartArray("exchanges");
        foreach (var exchange in exchanges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pairNo++;
            writer.WriteStartObject();
            writer.WriteNumber("pairNo", pairNo);
            writer.WriteString("pairing", exchange.Method.ToString());
            if (exchange.Duration is { } duration) writer.WriteNumber("durationMs", Math.Round(duration.TotalMilliseconds, 3));
            else writer.WriteNull("durationMs");
            WriteJsonEntry(writer, "request", exchange.Request, repository, options, ref rows, ref truncated);
            WriteJsonEntry(writer, "response", exchange.Response, repository, options, ref rows, ref truncated);
            writer.WriteEndObject();

            if (writer.BytesPending > 1 << 20) writer.Flush();
        }
        writer.WriteEndArray();
        writer.WriteNumber("exchangeCount", pairNo);
        writer.WriteNumber("rowCount", rows);
        writer.WriteEndObject();
        writer.Flush();
        return new ExportResult(pairNo, rows, truncated, 0);
    }

    /// <summary>
    /// CSV hücresi: tek satıra indirir, formül enjeksiyonunu engeller, gerekiyorsa tırnaklar.
    /// </summary>
    public static string CsvField(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        bool dangerousRaw = value[0] is '\t' or '\r';
        string cleaned = SanitizeSingleLine(value);
        if (dangerousRaw || StartsWithFormulaChar(cleaned)) cleaned = "'" + cleaned;

        bool quote = cleaned.Contains(';') || cleaned.Contains('"') || cleaned.Contains(',')
                     || cleaned[0] == ' ' || cleaned[^1] == ' ';
        return quote ? "\"" + cleaned.Replace("\"", "\"\"") + "\"" : cleaned;
    }

    /// <summary>
    /// Metni tek satıra indirir: CR/LF, sekme, Unicode satır ayırıcılar (U+2028/2029/0085) ve diğer kontrol
    /// karakterleri boşluğa çevrilir, ardışık boşluklar teklenir.
    /// </summary>
    public static string SanitizeSingleLine(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        bool lastWasSpace = false;
        foreach (char ch in value)
        {
            bool spaceLike = char.IsControl(ch) || ch is '\u2028' or '\u2029' or '\u0085';
            if (spaceLike)
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
            }
            else
            {
                sb.Append(ch);
                lastWasSpace = ch == ' ';
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// <paramref name="maxChars"/> karakteri aşan metni işaretle birlikte en çok <paramref name="maxChars"/>
    /// karakter olacak şekilde kırpar (sınır işaretten kısaysa işaretsiz); vekil (surrogate) çiftini bölmez.
    /// </summary>
    public static string Truncate(string value, int maxChars, out bool truncated)
    {
        truncated = value.Length > maxChars;
        if (!truncated) return value;
        bool withMarker = maxChars > TruncationMarker.Length;
        int cut = withMarker ? maxChars - TruncationMarker.Length : Math.Max(0, maxChars);
        if (cut > 0 && char.IsHighSurrogate(value[cut - 1])) cut--;
        return withMarker ? string.Concat(value.AsSpan(0, cut), TruncationMarker) : value[..cut];
    }

    private static bool StartsWithFormulaChar(string s)
    {
        int i = 0;
        while (i < s.Length && s[i] == ' ') i++;
        // Tam genişlikli ＝ ＋ － ＠ de Excel'de formül başlatabilir.
        return i < s.Length && s[i] is '=' or '+' or '-' or '@' or '\uFF1D' or '\uFF0B' or '\uFF0D' or '\uFF20';
    }

    private static void WriteCsvCell(StreamWriter writer, string? value)
    {
        writer.Write(';');
        writer.Write(CsvField(value));
    }

    private static ExportRow ToRow(int pairNo, LogEntry entry, ILogRepository? repository, ExportOptions options, TimeZoneInfo zone)
    {
        string? body = null;
        bool truncated = false;
        if (options.IncludeBodies)
        {
            body = Truncate(ResolveBody(entry, repository), Math.Max(0, options.MaxBodyChars), out truncated);
        }

        return new ExportRow(
            pairNo,
            DirectionText(entry.Direction),
            entry.Timestamp is { } ts ? TimeZoneInfo.ConvertTime(ts, zone).DateTime : null,
            entry.Level.ToString(),
            entry.StatusCode ?? string.Empty,
            entry.SourceFileName,
            EndpointOrOperation(entry),
            entry.Summary,
            body,
            truncated);
    }

    private static string ResolveBody(LogEntry entry, ILogRepository? repository) =>
        entry.Body.Length > 0 ? entry.Body : repository?.GetBody(entry.Id) ?? string.Empty;

    private static string DirectionText(LogDirection direction) => direction switch
    {
        LogDirection.Request => "Request",
        LogDirection.Response => "Response",
        _ => "-",
    };

    private static string EndpointOrOperation(LogEntry entry)
    {
        bool hasEndpoint = !string.IsNullOrWhiteSpace(entry.Endpoint);
        bool hasOperation = !string.IsNullOrWhiteSpace(entry.Operation);
        if (hasEndpoint && hasOperation && !string.Equals(entry.Endpoint, entry.Operation, StringComparison.Ordinal))
            return entry.Endpoint + " | " + entry.Operation;
        if (hasEndpoint) return entry.Endpoint!;
        if (hasOperation) return entry.Operation!;
        return entry.Tag ?? string.Empty;
    }

    private static void WriteJsonEntry(
        Utf8JsonWriter writer, string name, LogEntry? entry, ILogRepository? repository, ExportOptions options,
        ref int rows, ref int truncated)
    {
        if (entry is null)
        {
            writer.WriteNull(name);
            return;
        }

        rows++;
        writer.WriteStartObject(name);
        writer.WriteNumber("id", entry.Id);
        writer.WriteString("direction", entry.Direction.ToString());
        if (entry.Timestamp is { } ts) writer.WriteString("timestamp", ts.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        else writer.WriteNull("timestamp");
        writer.WriteString("level", entry.Level.ToString());
        WriteNullable(writer, "status", entry.StatusCode);
        writer.WriteString("file", entry.SourceFileName);
        WriteNullable(writer, "endpoint", entry.Endpoint);
        WriteNullable(writer, "operation", entry.Operation);
        writer.WriteString("summary", entry.Summary);
        if (options.IncludeBodies)
        {
            string body = Truncate(ResolveBody(entry, repository), Math.Max(0, options.MaxBodyChars), out bool cut);
            if (cut) truncated++;
            writer.WriteString("body", body);
            writer.WriteBoolean("bodyTruncated", cut);
        }
        writer.WriteEndObject();
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteString(name, value);
    }

    /// <summary>XML 1.0'da geçersiz karakterleri U+FFFD yapar ve Excel hücre sınırına göre kırpar.</summary>
    private static string XlText(string? value, ref int truncated)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        string clean = ReplaceInvalidXmlChars(value);
        string result = Truncate(clean, ExcelMaxCellChars, out bool cut);
        if (cut) truncated++;
        return result;
    }

    private static string ReplaceInvalidXmlChars(string value)
    {
        int i = 0;
        for (; i < value.Length; i++)
        {
            if (!IsValidXmlAt(value, i, out _)) break;
        }
        if (i == value.Length) return value;

        var sb = new StringBuilder(value.Length);
        sb.Append(value, 0, i);
        while (i < value.Length)
        {
            if (IsValidXmlAt(value, i, out int width))
            {
                sb.Append(value, i, width);
                i += width;
            }
            else
            {
                sb.Append('\uFFFD');
                i++;
            }
        }
        return sb.ToString();
    }

    private static bool IsValidXmlAt(string s, int i, out int width)
    {
        char c = s[i];
        width = 1;
        if (char.IsHighSurrogate(c))
        {
            if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                width = 2;
                return true;
            }
            return false;
        }
        if (char.IsLowSurrogate(c)) return false;
        return c is '\t' or '\n' or '\r' || (c >= 0x20 && c != '\uFFFE' && c != '\uFFFF');
    }

    private static string SafeSheetName(string name)
    {
        var chars = (string.IsNullOrWhiteSpace(name) ? "Export" : name)
            .Where(c => c is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':'))
            .Take(31)
            .ToArray();
        return chars.Length == 0 ? "Export" : new string(chars);
    }
}
