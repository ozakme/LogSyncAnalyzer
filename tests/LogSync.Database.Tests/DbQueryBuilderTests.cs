namespace LogSync.Database.Tests;

public class DbQueryBuilderTests
{
    private static readonly DateTime Now = new(2026, 1, 15, 14, 30, 0);

    private static readonly DbColumn[] Columns =
    [
        new("ID", "NUMBER", DbColumnKind.Number, false),
        new("LOG_DATE", "DATE", DbColumnKind.Date),
        new("SESSION_ID", "VARCHAR2", DbColumnKind.Text),
        new("REQUEST", "CLOB", DbColumnKind.LongText),
        new("ZAMAN_TZ", "TIMESTAMP(6) WITH TIME ZONE", DbColumnKind.DateWithZone, false),
        new("EPOCH", "NUMBER", DbColumnKind.Number),
        new("KEY", "uuid", DbColumnKind.Guid),
        new("BLOB", "BLOB", DbColumnKind.Binary),
    ];

    private static DbQueryDefinition Query => new()
    {
        Schema = "APP", Table = "WS_LOG", TimeColumn = "LOG_DATE",
        Range = new DbTimeRange { Kind = DbRangeKind.LastMinutes, Minutes = 60 },
        IdentifierColumn = "SESSION_ID", IdentifierValue = " abc' OR 1=1 -- ",
    };

    private static DbBuiltQuery Build(DbProvider p, DbQueryDefinition q, params DbColumn[] columns) =>
        DbQueryBuilder.Build(p, q, columns.Length == 0 ? Columns[..3] : columns, Now, 101);

    [Fact]
    public void Oracle_query()
    {
        var q = Build(DbProvider.Oracle, Query);
        Assert.Equal("SELECT * FROM (SELECT \"ID\", \"LOG_DATE\", \"SESSION_ID\" FROM \"APP\".\"WS_LOG\" WHERE \"LOG_DATE\" >= :p0" +
                     " AND \"SESSION_ID\" = :p1 ORDER BY \"LOG_DATE\" DESC) WHERE ROWNUM <= :p2", q.Sql);
        Assert.Equal([Now.AddHours(-1), "abc' OR 1=1 --", 101], q.Parameters.Select(p => p.Value));
        Assert.Equal("LOG_DATE", q.Parameters[0].Column!.Name);
    }

    [Fact]
    public void SqlServer_query()
    {
        var q = Build(DbProvider.SqlServer, Query);
        Assert.Equal("SELECT TOP (@p0) [ID], [LOG_DATE], [SESSION_ID] FROM [APP].[WS_LOG] WHERE [LOG_DATE] >= @p1" +
                     " AND [SESSION_ID] = @p2 ORDER BY [LOG_DATE] DESC", q.Sql);
        Assert.Equal([101, Now.AddHours(-1), "abc' OR 1=1 --"], q.Parameters.Select(p => p.Value));
    }

    [Fact]
    public void PostgreSql_query()
    {
        var q = Build(DbProvider.PostgreSql, Query);
        Assert.Equal("SELECT \"ID\", \"LOG_DATE\", \"SESSION_ID\" FROM \"APP\".\"WS_LOG\" WHERE \"LOG_DATE\" >= @p0" +
                     " AND \"SESSION_ID\" = @p1 ORDER BY \"LOG_DATE\" DESC LIMIT @p2", q.Sql);
    }

    [Fact]
    public void Nullable_time_without_range_puts_nulls_last()
    {
        var q = Query with { Range = new DbTimeRange { Kind = DbRangeKind.All }, IdentifierValue = null };
        Assert.Contains("DESC NULLS LAST", Build(DbProvider.Oracle, q).Sql);
        Assert.Contains("DESC NULLS LAST LIMIT", Build(DbProvider.PostgreSql, q).Sql);
        Assert.DoesNotContain("NULLS", Build(DbProvider.SqlServer, q).Sql);
        Assert.DoesNotContain("NULLS", Build(DbProvider.Oracle, q with { TimeColumn = "ZAMAN_TZ" }, Columns).Sql);
    }

    [Fact]
    public void Builder_output_passes_the_guard()
    {
        foreach (var p in Enum.GetValues<DbProvider>())
            Assert.True(SqlGuard.Check(Build(p, Query).Sql, p).Accepted);
    }

    [Fact]
    public void Quotes_hostile_identifiers()
    {
        var evil = new DbColumn("a]; DROP TABLE x --\"", "int", DbColumnKind.Number);
        var q = new DbQueryDefinition { Schema = "d]o", Table = "t\"x", Range = new DbTimeRange { Kind = DbRangeKind.All } };
        Assert.Contains("[a]]; DROP TABLE x --\"] FROM [d]]o].[t\"x]", Build(DbProvider.SqlServer, q, evil).Sql);
        Assert.Contains("\"a]; DROP TABLE x --\"\"\" FROM \"d]o\".\"t\"\"x\"", Build(DbProvider.PostgreSql, q, evil).Sql);
        Assert.Throws<DbUserException>(() => Build(DbProvider.Oracle, q, evil));
    }

    [Theory]
    [InlineData(DbFilterOp.Contains, "LIKE", "%50!%!_a!!%")]
    [InlineData(DbFilterOp.StartsWith, "LIKE", "50!%!_a!!%")]
    [InlineData(DbFilterOp.Equal, "LIKE", "50!%!_a!!")]
    [InlineData(DbFilterOp.NotEqual, "NOT LIKE", "50!%!_a!!")]
    public void Long_text_filters_use_escaped_like(DbFilterOp op, string sql, string value)
    {
        var q = Query with { IdentifierValue = null, Filters = [new DbFilter("REQUEST", op, "50%_a!")] };
        var built = Build(DbProvider.Oracle, q, Columns);
        Assert.Contains($"\"REQUEST\" {sql} :p1 ESCAPE '!'", built.Sql);
        Assert.Equal(value, built.Parameters[1].Value);
    }

    [Fact]
    public void Identifier_in_long_text_column_searches_inside()
    {
        var built = Build(DbProvider.SqlServer, Query with { IdentifierColumn = "REQUEST", IdentifierValue = "[1]" }, Columns);
        Assert.Equal("%![1]%", built.Parameters[2].Value);
    }

    [Fact]
    public void Values_match_column_types()
    {
        var guid = Guid.NewGuid();
        var q = Query with
        {
            TimeColumn = "ZAMAN_TZ", IdentifierColumn = "KEY", IdentifierValue = guid.ToString(),
            Filters = [new DbFilter("ID", DbFilterOp.GreaterOrEqual, "42"), new DbFilter("ID", DbFilterOp.LessOrEqual, "4,5"),
                new DbFilter("LOG_DATE", DbFilterOp.LessOrEqual, "31.01.2026 10:00")],
        };
        var values = Build(DbProvider.PostgreSql, q, Columns).Parameters.Select(p => p.Value).ToList();
        Assert.Equal(Now.AddHours(-1), Assert.IsType<DateTimeOffset>(values[0]).DateTime);
        Assert.Equal([guid, 42L, 4.5m, new DateTime(2026, 1, 31, 10, 0, 0), 101], values.Skip(1));

        var epoch = Build(DbProvider.PostgreSql, Query with { TimeColumn = "EPOCH" }, Columns).Parameters[0].Value;
        Assert.Equal(new DateTimeOffset(Now.AddHours(-1)).ToUnixTimeMilliseconds(), epoch);
    }

    public static TheoryData<DbQueryDefinition> InvalidQueries => new()
    {
        Query with { Table = "" },
        Query with { TimeColumn = null },
        Query with { TimeColumn = "YOK" },
        Query with { TimeColumn = "SESSION_ID" },
        Query with { IdentifierColumn = null },
        Query with { IdentifierColumn = "SESSION_ID\" OR 1=1" },
        Query with { IdentifierColumn = "BLOB" },
        Query with { IdentifierColumn = "ID" },
        Query with { IdentifierColumn = "KEY" },
        Query with { Filters = [new DbFilter("ID", DbFilterOp.Contains, "1")] },
        Query with { Filters = [new DbFilter("REQUEST", DbFilterOp.LessOrEqual, "1")] },
        Query with { Filters = [new DbFilter("LOG_DATE", DbFilterOp.Equal, "dün")] },
        Query with { Range = new DbTimeRange { Kind = DbRangeKind.Custom, From = Now, To = Now.AddDays(-1) } },
    };

    [Theory]
    [MemberData(nameof(InvalidQueries))]
    public void Invalid_choices_give_readable_errors(DbQueryDefinition query)
    {
        var ex = Assert.Throws<DbUserException>(() => Build(DbProvider.Oracle, query, Columns));
        Assert.EndsWith(".", ex.Message.TrimEnd(')'));
        Assert.DoesNotContain("abc", ex.Message);
    }

    [Fact]
    public void No_columns_means_table_not_visible() =>
        Assert.Throws<DbUserException>(() => DbQueryBuilder.Build(DbProvider.Oracle, Query, [], Now, 10));

    [Fact]
    public void Relative_and_custom_ranges_resolve()
    {
        static (DateTime?, DateTime?) R(DbTimeRange r) => r.Resolve(Now);
        Assert.Equal((Now.AddMinutes(-15), null), R(new() { Kind = DbRangeKind.LastMinutes, Minutes = 15 }));
        Assert.Equal((Now.Date, null), R(new() { Kind = DbRangeKind.Today }));
        Assert.Equal((Now.Date.AddDays(-1), Now.Date), R(new() { Kind = DbRangeKind.Yesterday }));
        Assert.Equal((null, null), R(new() { Kind = DbRangeKind.All }));
        Assert.Equal((Now, Now.AddMinutes(1)), R(new() { Kind = DbRangeKind.Custom, From = Now, To = Now }));
        Assert.Equal((null, Now.AddSeconds(6)), R(new() { Kind = DbRangeKind.Custom, To = Now.AddSeconds(5) }));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5_000, 5_000)]
    [InlineData(9_999_999, 100_000)]
    public void Row_cap_is_clamped(int requested, int effective) =>
        Assert.Equal(effective, new DbQueryDefinition { RowCap = requested }.EffectiveRowCap);

    [Theory]
    [InlineData(DbProvider.Oracle, "TIMESTAMP(6)", DbColumnKind.Date)]
    [InlineData(DbProvider.Oracle, "TIMESTAMP(6) WITH LOCAL TIME ZONE", DbColumnKind.DateWithZone)]
    [InlineData(DbProvider.Oracle, "LONG", DbColumnKind.Other)]
    [InlineData(DbProvider.SqlServer, "timestamp", DbColumnKind.Binary)]
    [InlineData(DbProvider.SqlServer, "datetime2", DbColumnKind.Date)]
    [InlineData(DbProvider.PostgreSql, "timestamp with time zone", DbColumnKind.DateWithZone)]
    [InlineData(DbProvider.PostgreSql, "jsonb", DbColumnKind.Other)]
    public void Classifies_types(DbProvider provider, string type, DbColumnKind kind) =>
        Assert.Equal(kind, DbColumn.Classify(provider, type));

    [Theory]
    [InlineData(DbProvider.Oracle, "ALL_OBJECTS", ":p1")]
    [InlineData(DbProvider.SqlServer, "INFORMATION_SCHEMA.TABLES", "@p1")]
    [InlineData(DbProvider.PostgreSql, "information_schema.tables", "@p1")]
    public void Table_search_is_bound(DbProvider provider, string view, string placeholder)
    {
        var q = DbCatalog.TablesQuery(provider, "app.ws_");
        Assert.Contains(view, q.Sql);
        Assert.Contains(placeholder, q.Sql);
        Assert.Equal(["%app%", "%ws!_%"], q.Parameters.Select(p => p.Value));
        Assert.Empty(DbCatalog.TablesQuery(provider, " ").Parameters);
    }
}
