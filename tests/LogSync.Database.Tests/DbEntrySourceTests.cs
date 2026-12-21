using System.Diagnostics;
using LogSync.Core.Models;
using Microsoft.Data.Sqlite;

namespace LogSync.Database.Tests;

public class DbEntrySourceTests(SqliteFixture db) : IClassFixture<SqliteFixture>
{
    private const string Secret = "Gizli;Parola=1";
    private const string Endless = "WITH RECURSIVE t(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM t) SELECT x AS LOG_ID, 'gövde' AS REQUEST FROM t";
    private static readonly DateTime Now = new(2026, 1, 15, 14, 30, 5);

    private static DbConnectionProfile Profile => new()
    {
        Name = "Test/Ortam:1", Provider = DbProvider.PostgreSql, Host = "gizli-sunucu", Port = 5432, Database = "db", User = "u",
    };

    private static DbQueryDefinition TableQuery => new()
    {
        Schema = "main", Table = "WS_LOG", TimeColumn = "LOG_DATE",
        Range = new DbTimeRange { Kind = DbRangeKind.Today },
        Mapping = new DbColumnMapping { Request = "GIDEN", Response = "GELEN", Status = "DURUM", Duration = "SURE" },
    };

    private static DbQueryDefinition Sql(string sql) => new() { Mode = DbQueryMode.Sql, Sql = sql };

    private readonly List<DbReadSummary> _summaries = [];

    private DbEntrySource Source(DbQueryDefinition query, DbDriver? driver = null, int maxCell = DbEntrySource.DefaultMaxCellChars) =>
        new(driver ?? new SqliteDriver(db.DbPath), Profile, Secret, query, _summaries.Add, Now, maxCell);

    private static List<LogEntry> Read(DbEntrySource source, CancellationToken ct = default) =>
        source.Read(new Progress<double>(), ct).ToList();

    [Fact]
    public void Table_rows_become_request_response_entries()
    {
        var source = Source(TableQuery);
        Assert.Equal("db:/Test_Ortam_1/WS_LOG 14.30.05", source.Id);
        Assert.Equal("WS_LOG 14.30.05", Path.GetFileName(source.Id));
        Assert.Equal("PostgreSQL", source.Kind);

        var entries = Read(source);

        Assert.Equal(5, entries.Count);
        Assert.All(entries, e => Assert.Equal((source.Id, "db"), (e.SourcePath, e.Format)));
        Assert.Contains("istek3", entries[0].Body); // en yeni önce
        var response = entries.Single(e => e.Body.Contains("cevap2"));
        Assert.Equal((LogDirection.Response, "500", LogLevel.Error), (response.Direction, response.StatusCode, response.Level));
        Assert.Equal(new DateTime(2026, 1, 15, 11, 0, 0, 240), response.Timestamp!.Value.DateTime);
        var request = entries.Single(e => e.Body.Contains("istek2"));
        Assert.Equal(LogDirection.Request, request.Direction);
        Assert.Equal(request.RecordKey, response.RecordKey);
        Assert.Equal(request.Sequence + 1, response.Sequence);
        Assert.Contains("EK: 00FF10", request.Body);
        Assert.Contains("EK: meri", entries[0].Body);
        Assert.Equal(entries.Count, entries.Select(e => e.Sequence).Distinct().Count());
        Assert.True(entries.Single(e => e.Body.Contains("istek1")).Sequence < request.Sequence);
        Assert.Equal(3, entries.Select(e => e.RecordKey).Distinct().Count());
        Assert.Equal(new DbReadSummary(3, false, 0, 0, null), Assert.Single(_summaries));
        Assert.Equal(0, source.ErrorCount);
    }

    [Fact]
    public void Identifier_and_range_filter_rows()
    {
        var entries = Read(Source(TableQuery with
        {
            IdentifierColumn = "SESSION_ID", IdentifierValue = "S1",
            Range = new DbTimeRange { Kind = DbRangeKind.Custom, From = Now.Date.AddHours(10.5), To = Now },
        }));
        Assert.All(entries, e => Assert.Contains("LOG_ID: 2", e.Body));
        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public void Row_without_time_stays_undated()
    {
        var entries = Read(Source(TableQuery with { Range = new DbTimeRange { Kind = DbRangeKind.All }, IdentifierColumn = "SESSION_ID", IdentifierValue = "S3" }));
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Null(e.Timestamp));
    }

    [Fact]
    public void Row_cap_stops_and_reports()
    {
        Assert.Contains("istek3", Assert.Single(Read(Source(TableQuery with { RowCap = 1 }))).Body);
        Assert.Equal((1, true), (_summaries[^1].Rows, _summaries[^1].CapReached));
        Read(Source(TableQuery with { RowCap = 3 }));
        Assert.Equal((3, false), (_summaries[^1].Rows, _summaries[^1].CapReached));
    }

    [Fact]
    public void Free_sql_is_capped_even_when_endless()
    {
        var entries = Read(Source(Sql(Endless) with { RowCap = 250 }));
        Assert.Equal(250, entries.Count);
        Assert.True(_summaries[^1].CapReached);
        Assert.Equal(0, entries[0].Sequence);
        Assert.StartsWith("db:/Test_Ortam_1/SQL sorgusu ", entries[0].SourcePath);
    }

    [Fact]
    public void Unsafe_sql_is_not_sent()
    {
        var ex = Assert.Throws<DbUserException>(() => Read(Source(Sql("SELECT 1; DELETE FROM WS_LOG"))));
        Assert.Contains("yalnız bir sorgu", ex.Message);
        Assert.Equal("GUARD", Assert.Single(_summaries).ErrorCode);
        Assert.NotEmpty(Read(Source(TableQuery)));
    }

    [Fact]
    public void Connects_only_on_read_and_always_closes()
    {
        var driver = new SqliteDriver(db.DbPath);
        var source = Source(TableQuery, driver);
        Assert.Equal(0, driver.Opened);
        Read(source);
        Assert.Equal((1, 1), (driver.Opened, driver.RolledBack));
        Assert.Throws<InvalidOperationException>(() => Read(source));

        // Tüketici yarıda bırakırsa da kapanır.
        var partial = new SqliteDriver(db.DbPath);
        _ = Source(Sql(Endless), partial).Read(new Progress<double>(), default).First();
        Assert.Equal(1, partial.RolledBack);
    }

    [Fact]
    public void Cancellation_stops_streaming()
    {
        using var cts = new CancellationTokenSource();
        var driver = new SqliteDriver(db.DbPath);
        int seen = 0;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            foreach (var _ in Source(Sql(Endless) with { RowCap = 100_000 }, driver).Read(new Progress<double>(), cts.Token))
                if (++seen == 10) cts.Cancel();
        });
        Assert.Equal(10, seen);
        Assert.Equal(1, driver.RolledBack);
        Assert.Empty(_summaries);
    }

    private sealed class HangingConnection : SqliteConnection
    {
        public override Task OpenAsync(CancellationToken cancellationToken) => new TaskCompletionSource().Task;
    }

    [Fact]
    public async Task Cancellation_works_while_connecting()
    {
        var driver = new SqliteDriver(db.DbPath) { ConnectionOverride = () => new HangingConnection() };
        var sw = Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(100);
        Assert.ThrowsAny<OperationCanceledException>(() => Read(Source(TableQuery, driver), cts.Token));
        using var cts2 = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DbCatalog(driver, Profile, Secret).TestConnectionAsync(cts2.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Long_cells_are_cut_and_flagged()
    {
        var entries = Read(Source(Sql("SELECT 'abcdefghijklmnop' AS REQUEST, 'kısa' AS RESPONSE FROM WS_LOG LIMIT 1"), maxCell: 10));
        Assert.EndsWith("\n\nabcdefghij", entries[0].Body);
        Assert.StartsWith("LOGSYNC_NOT: REQUEST çok uzun", entries[0].Body);
        Assert.Equal(1, _summaries[^1].TruncatedCells);
    }

    private sealed class LeakyDriver(Exception error) : DbDriver
    {
        public override DbProvider Provider => DbProvider.Oracle;
        public override System.Data.Common.DbConnection CreateConnection(DbConnectionProfile profile, string? password) => throw error;
        public override void AddParameter(System.Data.Common.DbCommand command, DbParam parameter) { }
        public override string? ErrorCode(Exception exception) => null;
    }

    [Fact]
    public void Driver_messages_never_reach_the_user()
    {
        var inner = new System.Net.Sockets.SocketException(10061);
        var ex = Assert.Throws<DbUserException>(() => Read(Source(TableQuery,
            new LeakyDriver(new InvalidOperationException($"gizli-sunucu Password={Secret}", inner)))));
        Assert.Contains("ulaşılamadı", ex.Message);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain(Secret, ex.ToString());
        Assert.DoesNotContain("gizli-sunucu", ex.ToString());

        var missing = Assert.Throws<DbUserException>(() => Read(Source(Sql("SELECT x FROM YOK WHERE tckn = '10000000146'"))));
        Assert.Equal("Veritabanı işlemi başarısız oldu. (SQLITE-1)", missing.Message);
    }

    [Fact]
    public async Task Catalog_lists_visible_tables_and_columns()
    {
        var catalog = new DbCatalog(new SqliteDriver(db.DbPath), Profile, Secret);
        Assert.NotEmpty(await catalog.TestConnectionAsync(default));
        Assert.Equal(["main.WSXLOG", "main.WS_LOG"], (await catalog.ListTablesAsync(null, default)).Select(t => t.FullName).Order(StringComparer.Ordinal));
        Assert.Equal(["WS_LOG"], (await catalog.ListTablesAsync("ws_", default)).Select(t => t.Name)); // "_" joker değil
        Assert.True((await catalog.ListTablesAsync("mai.wsx", default)).Single().IsView);
        var columns = await catalog.ListColumnsAsync("main", "WS_LOG", default);
        Assert.Equal(8, columns.Count);
        Assert.Equal(("LOG_DATE", DbColumnKind.Date, true), (columns[1].Name, columns[1].Kind, columns[1].Nullable));
        Assert.Empty(await catalog.ListColumnsAsync("main", "YOK", default));
    }

    [Fact]
    public void Check_reports_problems_without_connecting()
    {
        DbColumn[] columns = [new("A", "text", DbColumnKind.Text)];
        Assert.NotNull(DbEntrySource.Check(DbProvider.Oracle, TableQuery, columns, Now));
        Assert.NotNull(DbEntrySource.Check(DbProvider.Oracle, Sql("DELETE FROM t"), [], Now));
        Assert.Null(DbEntrySource.Check(DbProvider.Oracle, Sql("SELECT 1 FROM t"), [], Now));
    }
}
