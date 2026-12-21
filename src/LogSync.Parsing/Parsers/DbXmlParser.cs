using System.Text;
using System.Xml;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// Veritabanı XML export'u (kök: SELECT_FROM…, satırlar: DATA_RECORD). Her satır request ve response
/// kayıtlarına bölünür; iki parça aynı RecordKey'i taşır. Satırlar XmlReader ile tek tek okunur.
/// </summary>
public sealed class DbXmlParser : LogParserBase
{
    public override string Name => "DbXml";
    public override string Format => "dbxml";

    public override int Score(FileProbe probe)
    {
        if (probe.Head.Contains("<DATA_RECORD>", StringComparison.OrdinalIgnoreCase)) return 95;
        var head = probe.Head.AsSpan().TrimStart('\uFEFF').TrimStart();
        if (head.StartsWith("<?xml")) head = head[(head.IndexOf("?>") + 2)..].TrimStart();
        return head.StartsWith("<SELECT_FROM", StringComparison.OrdinalIgnoreCase) ? 90 : 0;
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var text = new StreamReader(stream, context.Encoding, true, LineReader.BufferSize, leaveOpen: true);
        using var xr = XmlReader.Create(text, XmlUtil.DocumentSettings);
        string fileName = Path.GetFileName(context.SourcePath);
        long sequence = 0;
        int rowIndex = 0;

        if (!TryMoveToRoot(xr, diagnostics)) yield break;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = TryReadRow(xr, diagnostics, rowIndex + 1);
            if (row is null) break;
            rowIndex++;
            progress.Update();
            foreach (var entry in DbRowMapper.Map(row, rowIndex, fileName, context.SourcePath, Format, diagnostics))
                yield return entry with { Sequence = sequence++ };
        }
        progress.Complete();
    }

    private static bool TryMoveToRoot(XmlReader xr, ParseDiagnostics diagnostics)
    {
        try
        {
            if (xr.MoveToContent() != XmlNodeType.Element) return false;
            if (xr.IsEmptyElement) return false;
            xr.Read();
            return true;
        }
        catch (XmlException ex)
        {
            diagnostics.AddMalformed($"Kök eleman okunamadı (satır {ex.LineNumber}).");
            return false;
        }
    }

    /// <summary>Sıradaki satırı (kök altındaki eleman) sütun listesi olarak okur; bitti ya da bozuksa null.</summary>
    private static List<KeyValuePair<string, string>>? TryReadRow(XmlReader xr, ParseDiagnostics diagnostics, int rowNo)
    {
        try
        {
            while (!xr.EOF && !(xr.NodeType == XmlNodeType.Element && xr.Depth == 1))
            {
                if (xr.NodeType == XmlNodeType.EndElement && xr.Depth == 0) return null;
                xr.Read();
            }
            if (xr.EOF) return null;

            var columns = new List<KeyValuePair<string, string>>(32);
            if (xr.IsEmptyElement)
            {
                xr.Read();
                return columns;
            }
            xr.Read();
            while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == 1))
            {
                if (xr.NodeType == XmlNodeType.Element && xr.Depth == 2)
                {
                    string name = xr.LocalName;
                    columns.Add(new(name, XmlUtil.ReadText(xr)));
                }
                else xr.Read();
            }
            if (!xr.EOF) xr.Read();
            return columns;
        }
        catch (XmlException ex)
        {
            diagnostics.AddMalformed($"Satır #{rowNo}: XML okunamadı (satır {ex.LineNumber}); dosyanın kalanı atlandı.");
            return null;
        }
    }
}

/// <summary>
/// Veritabanı satırı → request/response kayıtları. Hem XML export'u hem doğrudan sorgu kullanır;
/// sütunların anlamı aşağıdaki bilinen adlardan bulunur (listede önce gelen kazanır).
/// </summary>
public static class DbRowMapper
{
    public static readonly IReadOnlyList<string> RequestColumns =
        ["REQUEST", "REQUEST_XML", "REQUEST_BODY", "REQUEST_MESSAGE", "REQUEST_DATA", "REQ_XML", "REQ_BODY",
         "PL_IN", "GIDEN_MESAJ", "INPUT", "INPUT_XML", "IN_MESSAGE", "PAYLOAD_IN"];

    public static readonly IReadOnlyList<string> ResponseColumns =
        ["RESPONSE", "RESPONSE_XML", "RESPONSE_BODY", "RESPONSE_MESSAGE", "RESPONSE_DATA", "RESP_XML", "RESP_BODY",
         "PL_OUT", "GELEN_MESAJ", "OUTPUT", "OUTPUT_XML", "OUT_MESSAGE", "PAYLOAD_OUT"];

    public static readonly IReadOnlyList<string> StartColumns =
        ["START_DATE", "STARTDATE", "START_TIME", "CDATE", "TTARIH", "DATE_TIME", "DATETIME", "REQUEST_TIME",
         "REQUEST_DATE", "LOG_DATE", "LOG_TIME", "CREATE_DATE", "CREATED_DATE", "TARIH", "TIMESTAMP", "EVENT_TIME"];

    public static readonly IReadOnlyList<string> EndColumns =
        ["END_DATE", "ENDDATE", "END_TIME", "UDATE", "RESPONSE_TIME", "RESPONSE_DATE", "FINISH_DATE", "UPDATE_DATE"];

    public static readonly IReadOnlyList<string> DurationColumns =
        ["GECEN_SURE_MS", "ET_MS", "DURATION_MS", "ELAPSED_MS", "RESPONSE_TIME_MS", "SURE_MS", "DURATION"];

    public static readonly IReadOnlyList<string> EndpointColumns =
        ["REQUEST_URI", "ENDPOINT_URL", "ENDPOINT", "URL", "URI", "TARGET_URL", "SERVICE_URL", "GELEN_MESAJ2"];

    public static readonly IReadOnlyList<string> ServiceColumns = ["SRVC_NAME", "SERVICE_NAME", "SERVIS_ADI"];

    public static readonly IReadOnlyList<string> OperationColumns =
        ["OPER_NAME", "OPERATION", "OPERATION_NAME", "ISLEM_ADI", "METHOD_NAME", "STEP_NAME"];

    public static readonly IReadOnlyList<string> MethodColumns = ["REQUEST_METHOD", "HTTP_METHOD", "METHOD"];

    public static readonly IReadOnlyList<string> StatusColumns =
        ["RETURN_CODE", "STATUS_CODE", "HTTP_STATUS", "RESULT_CODE", "ERR_CODE", "ERROR_CODE", "SRVC_CODE", "STATUS"];

    public static readonly IReadOnlyList<string> ErrorColumns =
        ["HATA_ACIKLAMA", "ERR_MSG", "ERROR_MESSAGE", "ERROR_DESC", "ERROR", "FAULT_STRING", "EXCEPTION"];

    public static readonly IReadOnlyList<string> IdColumns = ["ID", "LOG_ID", "RECORD_ID"];

    /// <param name="sourceName">RecordKey öneki; işlem adı bulunamazsa özet olarak da kullanılır.</param>
    public static IEnumerable<LogEntry> Map(IReadOnlyList<KeyValuePair<string, string>> columns, int rowIndex, string sourceName,
        string sourcePath, string format, ParseDiagnostics diagnostics)
    {
        var map = new Dictionary<string, string>(columns.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in columns) map.TryAdd(k, v);

        string? Find(IReadOnlyList<string> names)
        {
            foreach (var n in names)
                if (map.TryGetValue(n, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            return null;
        }

        string? FindColumn(IReadOnlyList<string> names)
        {
            foreach (var n in names)
                if (map.TryGetValue(n, out var v) && !string.IsNullOrWhiteSpace(v)) return n;
            return null;
        }

        string rowId = RowId(columns, map) ?? rowIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string recordKey = $"{sourceName}#{rowId}";

        string? reqCol = FindColumn(RequestColumns);
        string? respCol = FindColumn(ResponseColumns);
        string? reqPayload = reqCol is null ? null : map[reqCol];
        string? respPayload = respCol is null ? null : map[respCol];

        // WSC_WS_CAGRI_LOG: WS_CAGRI_YONU=2 gelen çağrı → GELEN_MESAJ istek, GIDEN_MESAJ cevaptır.
        bool swap = Find(["WS_CAGRI_YONU"]) == "2"
                    && (reqCol?.Equals("GIDEN_MESAJ", StringComparison.OrdinalIgnoreCase) == true
                        || respCol?.Equals("GELEN_MESAJ", StringComparison.OrdinalIgnoreCase) == true);
        string? reqOp = PayloadInspector.OperationOf(reqPayload);
        string? respOp = PayloadInspector.OperationOf(respPayload);
        if (!swap && PayloadInspector.IsResponseName(reqOp) && respPayload is not null && !PayloadInspector.IsResponseName(respOp))
            swap = true;
        if (swap)
        {
            (reqCol, respCol) = (respCol, reqCol);
            (reqPayload, respPayload) = (respPayload, reqPayload);
            (reqOp, respOp) = (respOp, reqOp);
        }

        string header = HeaderBlock(columns, reqCol, respCol);

        DateTimeOffset? start = ParseDate(Find(StartColumns));
        DateTimeOffset? end = ParseDate(Find(EndColumns));
        long? durationMs = TextUtil.ParseLong(Find(DurationColumns));
        if (TextUtil.ParseLong(Find(["BASLAMA_MS"])) is { } b && TimestampParser.FromUnix(b) is { } bTs)
        {
            start = bTs;
            if (TextUtil.ParseLong(Find(["BITIS_MS"])) is { } e && TimestampParser.FromUnix(e) is { } eTs) end = eTs;
        }
        DateTimeOffset? responseTs = end ?? (start is { } s && durationMs is { } d ? s.AddMilliseconds(d) : start);

        string? endpoint = UrlHelper.StripQuery(Find(EndpointColumns));
        string? service = Find(ServiceColumns);
        string? operationCol = Find(OperationColumns);
        string? method = Find(MethodColumns)?.ToUpperInvariant();
        string? status = Find(StatusColumns);
        if (status is not null) status = TextUtil.StripThousands(status);
        string? error = Find(ErrorColumns);
        string? transactionId = Find(["TRANSACTION_ID", "TRANSACTIONID"]);

        string target = method is not null && endpoint is not null
            ? $"{method} {UrlHelper.PathOf(endpoint)}"
            : service is not null && operationCol is not null
                ? $"{service}.{operationCol}"
                : operationCol ?? service ?? UrlHelper.PathOf(endpoint) ?? reqOp ?? respOp ?? Path.GetFileNameWithoutExtension(sourceName);
        string durationText = durationMs is { } dm ? $" ({dm} ms)" : string.Empty;

        LogLevel responseLevel = DbStatusLevel(status, error);

        if (reqPayload is null && respPayload is null)
        {
            var body = header;
            yield return Make(LogDirection.None, start, body, target + durationText, operationCol, status,
                LevelDetector.Max(responseLevel, LevelDetector.FromStatus(null, body, LogLevel.Info)));
            yield break;
        }

        if (reqPayload is not null)
        {
            string body = Join(header, reqPayload);
            var level = respPayload is null ? responseLevel : LogLevel.Info;
            yield return Make(LogDirection.Request, start, body, target, operationCol ?? reqOp,
                respPayload is null ? status : null, level);
        }

        if (respPayload is not null)
        {
            string body = Join(header, respPayload);
            string? extracted = status is null ? StatusCodeExtractor.Extract(respPayload, diagnostics) : null;
            var level = LevelDetector.Max(responseLevel, LevelDetector.FromStatus(status ?? extracted, respPayload));
            string respTarget = status is not null ? $"{status} {target}" : respOp ?? $"{target} (cevap)";
            yield return Make(LogDirection.Response, responseTs, body, respTarget + durationText,
                operationCol ?? respOp, status ?? extracted, level);
        }

        LogEntry Make(LogDirection direction, DateTimeOffset? ts, string body, string summary, string? operation,
            string? statusCode, LogLevel level)
        {
            var ids = new IdentifierSet();
            IdentifierExtractor.ExtractInto(body, ids, diagnostics);
            if (transactionId is { Length: >= 4 }) ids.Add(IdentifierKeys.TransactionId, transactionId);
            return new LogEntry
            {
                SourcePath = sourcePath,
                Timestamp = ts,
                Level = level,
                Direction = direction,
                Format = format,
                Summary = TextUtil.OneLine(summary),
                Body = body,
                BodyLength = body.Length,
                Endpoint = endpoint,
                Operation = operation,
                Tag = service,
                StatusCode = statusCode,
                RecordKey = recordKey,
                Identifiers = ids.ToDictionary(),
            };
        }
    }

    private static string Join(string header, string payload)
        => header.Length == 0 ? payload : string.Concat(header, "\n\n", payload);

    /// <summary>Payload dışındaki dolu sütunlar "SÜTUN: değer" satırları olarak (değer en çok 300 karakter).</summary>
    private static string HeaderBlock(IReadOnlyList<KeyValuePair<string, string>> columns, string? reqCol, string? respCol)
    {
        var sb = new StringBuilder(512);
        foreach (var (name, value) in columns)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (name.Equals(reqCol, StringComparison.OrdinalIgnoreCase) || name.Equals(respCol, StringComparison.OrdinalIgnoreCase))
                continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(name).Append(": ").Append(TextUtil.OneLine(value, 300));
        }
        return sb.ToString();
    }

    private static string? RowId(IReadOnlyList<KeyValuePair<string, string>> columns, Dictionary<string, string> map)
    {
        foreach (var n in IdColumns)
            if (map.TryGetValue(n, out var v) && !string.IsNullOrWhiteSpace(v)) return TextUtil.StripThousands(v.Trim());
        foreach (var (name, value) in columns)
            if (name.EndsWith("_LOG_ID", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value))
                return TextUtil.StripThousands(value.Trim());
        if (columns.Count > 0 && columns[0].Key.EndsWith("_ID", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(columns[0].Value))
            return TextUtil.StripThousands(columns[0].Value.Trim());
        return null;
    }

    private static DateTimeOffset? ParseDate(string? value)
    {
        if (value is null) return null;
        if (TimestampParser.TryParse(value, out var ts)) return ts;
        // Bazı export'larda tarih epoch ms olarak gelir.
        return TextUtil.ParseLong(value) is { } n && n > 1_000_000_000L ? TimestampParser.FromUnix(n) : null;
    }

    /// <summary>Hata sütunu doluysa Error; sayısal kodlarda 5xx Error, 4xx/negatif/0-100-200 dışı Warning (v4 kuralı).</summary>
    private static LogLevel DbStatusLevel(string? status, string? error)
    {
        if (!string.IsNullOrWhiteSpace(error)) return LogLevel.Error;
        if (status is null) return LogLevel.Info;
        if (int.TryParse(status, out int sc))
        {
            if (sc >= 500) return LogLevel.Error;
            if (sc >= 400) return LogLevel.Warning;
            return sc is 0 or 100 or 200 ? LogLevel.Info : LogLevel.Warning;
        }
        return LevelDetector.FromStatus(status, null, LogLevel.Info);
    }
}
