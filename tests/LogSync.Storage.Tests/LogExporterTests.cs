using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using LogSync.Analysis.Export;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;

namespace LogSync.Storage.Tests;

public sealed class LogExporterTests : IDisposable
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.CreateCustomTimeZone("TR", TimeSpan.FromHours(3), "TR", "TR");
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private sealed class FakeRepository : ILogRepository
    {
        public Dictionary<long, string> Bodies { get; } = new();
        public int GetCalls { get; private set; }
        public void AddBodies(IReadOnlyList<(long Id, string Body)> bodies) { foreach (var (id, b) in bodies) Bodies[id] = b; }
        public string GetBody(long id) { GetCalls++; return Bodies.TryGetValue(id, out var b) ? b : string.Empty; }
        public IReadOnlySet<long> FindIdsContaining(string text, CancellationToken cancellationToken = default) => new HashSet<long>();
        public void Remove(IReadOnlyCollection<long> ids) { foreach (var id in ids) Bodies.Remove(id); }
        public void Clear() => Bodies.Clear();
        public void Dispose() { }
    }

    private static LogEntry Entry(long id, LogDirection dir, string summary, string? status = null, string? endpoint = null,
        string? operation = null, DateTimeOffset? ts = null, LogLevel level = LogLevel.Info) => new()
    {
        Id = id,
        SourcePath = @"C:\loglar\servis.svclog",
        Direction = dir,
        Summary = summary,
        StatusCode = status,
        Endpoint = endpoint,
        Operation = operation,
        Timestamp = ts,
        Level = level,
    };

    private static (List<LogExchange> Exchanges, FakeRepository Repo) Sample()
    {
        var t0 = new DateTimeOffset(2024, 3, 1, 9, 15, 30, 123, TimeSpan.Zero);
        var repo = new FakeRepository();
        repo.AddBodies([
            (1, "<Req>\n<Ad>Işıl; \"Şahin\"</Ad>\n</Req>"),
            (2, "=HYPERLINK(\"http://kotu.example\")"),
            (3, "@SUM(1)"),
        ]);
        var exchanges = new List<LogExchange>
        {
            new()
            {
                Request = Entry(1, LogDirection.Request, "POST /musteri", endpoint: "/musteri", operation: "GetCustomer", ts: t0),
                Response = Entry(2, LogDirection.Response, "200 /musteri", status: "200", endpoint: "/musteri", ts: t0.AddMilliseconds(250)),
                Method = PairingMethod.UrlOrder,
            },
            new() { Request = Entry(3, LogDirection.Request, "-cmd özet", level: LogLevel.Error) },
        };
        return (exchanges, repo);
    }

    private static string[] CsvLines(byte[] bytes) =>
        Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Csv_has_bom_header_and_one_row_per_entry()
    {
        var (ex, repo) = Sample();
        using var ms = new MemoryStream();

        var result = LogExporter.ExportCsv(ex, repo, ms, new ExportOptions { TimeZone = Istanbul });

        byte[] bytes = ms.ToArray();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = CsvLines(bytes);
        Assert.Equal(4, lines.Length);
        Assert.Equal("Çift No;Yön;Zaman;Seviye;Durum;Dosya;Endpoint/Operasyon;Özet;Gövde", lines[0]);
        Assert.StartsWith("1;Request;01.03.2024 12:15:30.123;Info;;servis.svclog;/musteri | GetCustomer;POST /musteri;", lines[1]);
        Assert.StartsWith("1;Response;01.03.2024 12:15:30.373;Info;200;", lines[2]);
        Assert.StartsWith("2;Request;;Error;", lines[3]);
        Assert.Equal(new ExportResult(2, 3, 0, 0), result);
    }

    [Fact]
    public void Csv_quotes_and_flattens_multiline_bodies()
    {
        var (ex, repo) = Sample();
        using var ms = new MemoryStream();
        LogExporter.ExportCsv(ex, repo, ms);

        var lines = CsvLines(ms.ToArray());
        Assert.EndsWith(";\"<Req> <Ad>Işıl; \"\"Şahin\"\"</Ad> </Req>\"", lines[1]);
    }

    [Fact]
    public void Csv_prevents_formula_injection()
    {
        var (ex, repo) = Sample();
        using var ms = new MemoryStream();
        LogExporter.ExportCsv(ex, repo, ms);

        var lines = CsvLines(ms.ToArray());
        Assert.EndsWith(";\"'=HYPERLINK(\"\"http://kotu.example\"\")\"", lines[2]);
        Assert.Contains(";'-cmd özet;'@SUM(1)", lines[3]);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@x", "'@x")]
    [InlineData("\tx", "' x")]
    [InlineData("\rx", "' x")]
    [InlineData("  =x", "'  =x")]
    [InlineData(" a ", "\" a \"")]
    [InlineData("＝1", "'＝1")]
    [InlineData("a=b", "a=b")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    [InlineData("a\r\nb\u2028c\0d", "a b c d")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Csv_field_rules(string? input, string expected) => Assert.Equal(expected, LogExporter.CsvField(input));

    [Fact]
    public void Csv_without_bodies_omits_column_and_does_not_read_repository()
    {
        var (ex, repo) = Sample();
        using var ms = new MemoryStream();
        LogExporter.ExportCsv(ex, repo, ms, new ExportOptions { IncludeBodies = false });

        var lines = CsvLines(ms.ToArray());
        Assert.Equal("Çift No;Yön;Zaman;Seviye;Durum;Dosya;Endpoint/Operasyon;Özet", lines[0]);
        Assert.Equal(0, repo.GetCalls);
    }

    [Fact]
    public void In_memory_body_is_preferred_over_repository()
    {
        var entry = Entry(9, LogDirection.Request, "s") with { Body = "bellekteki" };
        var repo = new FakeRepository();
        repo.AddBodies([(9, "depodaki")]);
        var row = LogExporter.BuildRows([new LogExchange { Request = entry }], repo).Single();
        Assert.Equal("bellekteki", row.Body);
        Assert.Equal(0, repo.GetCalls);
    }

    [Fact]
    public void Body_is_truncated_with_marker()
    {
        var repo = new FakeRepository();
        repo.AddBodies([(1, new string('a', 500))]);
        var ex = new List<LogExchange> { new() { Request = Entry(1, LogDirection.Request, "s") } };

        var row = LogExporter.BuildRows(ex, repo, new ExportOptions { MaxBodyChars = 100 }).Single();

        Assert.True(row.BodyTruncated);
        Assert.Equal(100, row.Body!.Length);
        Assert.EndsWith(LogExporter.TruncationMarker, row.Body);
    }

    [Fact]
    public void Truncate_does_not_split_surrogate_pairs()
    {
        string s = new string('a', 10) + string.Concat(Enumerable.Repeat("😀", 10));
        string cut = LogExporter.Truncate(s, 11 + LogExporter.TruncationMarker.Length, out bool truncated);
        Assert.True(truncated);
        Assert.Equal(new string('a', 10) + LogExporter.TruncationMarker, cut);
    }

    [Fact]
    public void Csv_cancellation_throws()
    {
        var (ex, repo) = Sample();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var ms = new MemoryStream();
        Assert.ThrowsAny<OperationCanceledException>(() => LogExporter.ExportCsv(ex, repo, ms, null, cts.Token));
    }

    [Fact]
    public void Export_to_file_deletes_partial_file_on_cancel()
    {
        var (ex, repo) = Sample();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        string path = _dir.File("iptal.csv");

        Assert.ThrowsAny<OperationCanceledException>(() =>
            LogExporter.ExportToFile(ExportFormat.Csv, ex, repo, path, null, cts.Token));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Xlsx_opens_and_has_expected_rows()
    {
        var (ex, repo) = Sample();
        string path = _dir.File("cikti.xlsx");

        var result = LogExporter.ExportToFile(ExportFormat.Xlsx, ex, repo, path, new ExportOptions { TimeZone = Istanbul });

        Assert.Equal(3, result.Rows);
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        Assert.Equal("Çift No", ws.Cell(1, 1).GetString());
        Assert.Equal("Gövde", ws.Cell(1, 9).GetString());
        Assert.True(ws.Cell(1, 1).Style.Font.Bold);
        Assert.Equal(4, ws.LastRowUsed()!.RowNumber());
        Assert.Equal(1, ws.Cell(2, 1).GetValue<int>());
        Assert.Equal("Request", ws.Cell(2, 2).GetString());
        Assert.Equal(new DateTime(2024, 3, 1, 12, 15, 30, 123), ws.Cell(2, 3).GetDateTime());
        Assert.Equal("/musteri | GetCustomer", ws.Cell(2, 7).GetString());
        Assert.Equal("<Req>\n<Ad>Işıl; \"Şahin\"</Ad>\n</Req>", ws.Cell(2, 9).GetString());
        Assert.True(ws.Cell(4, 3).IsEmpty());
        Assert.NotNull(ws.AutoFilter);
        Assert.True(ws.AutoFilter.IsEnabled);
        Assert.Equal(1, ws.SheetView.SplitRow);
    }

    [Fact]
    public void Xlsx_formula_like_text_is_stored_as_text()
    {
        var (ex, repo) = Sample();
        using var ms = new MemoryStream();
        LogExporter.ExportXlsx(ex, repo, ms);
        ms.Position = 0;

        using var wb = new XLWorkbook(ms);
        var cell = wb.Worksheet(1).Cell(3, 9);
        Assert.False(cell.HasFormula);
        Assert.Equal("=HYPERLINK(\"http://kotu.example\")", cell.GetString());
    }

    [Fact]
    public void Xlsx_truncates_to_excel_cell_limit_and_cleans_control_chars()
    {
        var repo = new FakeRepository();
        repo.AddBodies([(1, new string('x', 40_000)), (2, "a\0b\u0001c")]);
        var ex = new List<LogExchange>
        {
            new() { Request = Entry(1, LogDirection.Request, "büyük"), Response = Entry(2, LogDirection.Response, "kontrol") },
        };
        using var ms = new MemoryStream();

        var result = LogExporter.ExportXlsx(ex, repo, ms, new ExportOptions { MaxBodyChars = 100_000 });
        ms.Position = 0;

        Assert.Equal(1, result.TruncatedCells);
        using var wb = new XLWorkbook(ms);
        string big = wb.Worksheet(1).Cell(2, 9).GetString();
        Assert.Equal(LogExporter.ExcelMaxCellChars, big.Length);
        Assert.EndsWith(LogExporter.TruncationMarker, big);
        Assert.Equal("a\uFFFDb\uFFFDc", wb.Worksheet(1).Cell(3, 9).GetString());
    }

    [Fact]
    public void Json_export_structure()
    {
        var (ex, repo) = Sample();
        using var ms = new MemoryStream();

        var result = LogExporter.ExportJson(ex, repo, ms, new ExportOptions { MaxBodyChars = 10 });

        using var doc = JsonDocument.Parse(ms.ToArray());
        var root = doc.RootElement;
        Assert.Equal(2, root.GetProperty("exchangeCount").GetInt32());
        Assert.Equal(3, root.GetProperty("rowCount").GetInt32());
        var first = root.GetProperty("exchanges")[0];
        Assert.Equal(1, first.GetProperty("pairNo").GetInt32());
        Assert.Equal("UrlOrder", first.GetProperty("pairing").GetString());
        Assert.Equal(250, first.GetProperty("durationMs").GetDouble());
        var req = first.GetProperty("request");
        Assert.Equal("2024-03-01T09:15:30.123+00:00", req.GetProperty("timestamp").GetString());
        Assert.Equal("GetCustomer", req.GetProperty("operation").GetString());
        Assert.True(req.GetProperty("bodyTruncated").GetBoolean());
        Assert.Equal("<Req>\n<Ad>", req.GetProperty("body").GetString());
        var second = root.GetProperty("exchanges")[1];
        Assert.Equal(JsonValueKind.Null, second.GetProperty("response").ValueKind);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("durationMs").ValueKind);
        Assert.Equal(2, result.TruncatedCells);
    }

    [Fact]
    public void Json_keeps_turkish_characters_unescaped()
    {
        var repo = new FakeRepository();
        var ex = new List<LogExchange> { new() { Request = Entry(1, LogDirection.Request, "Çağrı İşlemi") } };
        using var ms = new MemoryStream();
        LogExporter.ExportJson(ex, repo, ms);
        Assert.Contains("\"Çağrı İşlemi\"", Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void Export_works_with_sqlite_repository()
    {
        using var repo = new SqliteLogRepository(_dir.Path);
        repo.AddBodies([(1, "sqlite gövdesi")]);
        var ex = new List<LogExchange> { new() { Request = Entry(1, LogDirection.Request, "s") } };

        var row = LogExporter.BuildRows(ex, repo).Single();
        Assert.Equal("sqlite gövdesi", row.Body);
    }
}
