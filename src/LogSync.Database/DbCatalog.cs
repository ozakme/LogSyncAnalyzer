using System.Data.Common;
using System.Globalization;

namespace LogSync.Database;

/// <summary>Bağlantı denemesi ve tablo/sütun listeleri. İşler arka planda çalışır, hatalar <see cref="DbUserException"/> olur.</summary>
public sealed class DbCatalog(DbDriver driver, DbConnectionProfile profile, string? password)
{
    public const int MaxTables = 200;
    private const int MaxColumns = 2_000;

    /// <returns>Sunucu sürümü.</returns>
    public Task<string> TestConnectionAsync(CancellationToken ct) => RunAsync(session =>
    {
        using var command = session.CreateCommand(new DbBuiltQuery(driver.TestSql, []));
        using var registration = DbSession.CancelOn(command, ct);
        command.ExecuteScalar();
        return session.Connection.ServerVersion;
    }, ct);

    /// <summary>Kullanıcının görebildiği tablo ve görünümler; en çok <see cref="MaxTables"/>. "şema.ad" ile de aranabilir.</summary>
    public Task<IReadOnlyList<DbTable>> ListTablesAsync(string? search, CancellationToken ct) =>
        RunAsync(session => Query(session, TablesQuery(driver.Provider, search),
            r => new DbTable(r.GetString(0), r.GetString(1), r.GetString(2).Contains("VIEW", StringComparison.OrdinalIgnoreCase)), ct), ct);

    public Task<IReadOnlyList<DbColumn>> ListColumnsAsync(string schema, string table, CancellationToken ct) =>
        RunAsync(session => ListColumns(session, schema, table, ct), ct);

    internal static IReadOnlyList<DbColumn> ListColumns(DbSession session, string schema, string table, CancellationToken ct)
    {
        var provider = session.Driver.Provider;
        return Query(session, ColumnsQuery(provider, schema, table), r =>
        {
            var type = r.GetString(1);
            bool nullable = r.GetString(2).StartsWith('Y');
            bool unlimited = !r.IsDBNull(3) && Convert.ToInt64(r.GetValue(3), CultureInfo.InvariantCulture) == -1;
            return new DbColumn(r.GetString(0), type, DbColumn.Classify(provider, type, unlimited), nullable);
        }, ct);
    }

    internal static DbBuiltQuery TablesQuery(DbProvider provider, string? search)
    {
        var parameters = new List<DbParam>();
        var term = search?.Trim() ?? string.Empty;
        int dot = term.IndexOf('.');

        string Like(string column, string value)
        {
            var name = $"p{parameters.Count}";
            parameters.Add(new DbParam(name, $"%{DbQueryBuilder.EscapeLike(provider, value)}%", null));
            return $" AND UPPER({column}) LIKE UPPER({DbQueryBuilder.Placeholder(provider, name)}) ESCAPE '!'";
        }

        string Filter(string schema, string table) => term.Length == 0
            ? string.Empty
            : dot >= 0 ? Like(schema, term[..dot]) + Like(table, term[(dot + 1)..]) : Like(table, term);

        var sql = provider switch
        {
            DbProvider.Oracle =>
                "SELECT * FROM (SELECT OWNER, OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS WHERE OBJECT_TYPE IN ('TABLE', 'VIEW')" +
                " AND OWNER NOT IN ('SYS', 'SYSTEM', 'XDB', 'MDSYS', 'CTXSYS', 'WMSYS', 'ORDSYS', 'ORDDATA', 'OLAPSYS', 'DVSYS'," +
                " 'LBACSYS', 'GSMADMIN_INTERNAL', 'OUTLN', 'DBSNMP', 'APPQOSSYS', 'AUDSYS')" +
                $"{Filter("OWNER", "OBJECT_NAME")} ORDER BY OWNER, OBJECT_NAME) WHERE ROWNUM <= {MaxTables}",
            DbProvider.SqlServer =>
                $"SELECT TOP ({MaxTables}) TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES WHERE 1 = 1" +
                $"{Filter("TABLE_SCHEMA", "TABLE_NAME")} ORDER BY TABLE_SCHEMA, TABLE_NAME",
            _ =>
                "SELECT table_schema, table_name, table_type FROM information_schema.tables" +
                " WHERE table_schema NOT IN ('pg_catalog', 'information_schema')" +
                $"{Filter("table_schema", "table_name")} ORDER BY table_schema, table_name LIMIT {MaxTables}",
        };
        return new DbBuiltQuery(sql, parameters);
    }

    internal static DbBuiltQuery ColumnsQuery(DbProvider provider, string schema, string table)
    {
        var sql = provider switch
        {
            DbProvider.Oracle =>
                "SELECT COLUMN_NAME, DATA_TYPE, NULLABLE, NULL FROM ALL_TAB_COLUMNS WHERE OWNER = :p0 AND TABLE_NAME = :p1 ORDER BY COLUMN_ID",
            DbProvider.SqlServer =>
                "SELECT COLUMN_NAME, DATA_TYPE, IS_NULLABLE, CHARACTER_MAXIMUM_LENGTH FROM INFORMATION_SCHEMA.COLUMNS" +
                " WHERE TABLE_SCHEMA = @p0 AND TABLE_NAME = @p1 ORDER BY ORDINAL_POSITION",
            _ =>
                "SELECT column_name, data_type, is_nullable, NULL FROM information_schema.columns" +
                " WHERE table_schema = @p0 AND table_name = @p1 ORDER BY ordinal_position",
        };
        return new DbBuiltQuery(sql, [new DbParam("p0", schema, null), new DbParam("p1", table, null)]);
    }

    private static IReadOnlyList<T> Query<T>(DbSession session, DbBuiltQuery query, Func<DbDataReader, T> map, CancellationToken ct)
    {
        using var command = session.CreateCommand(query);
        using var registration = DbSession.CancelOn(command, ct);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (result.Count < MaxColumns && reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            result.Add(map(reader));
        }
        return result;
    }

    private async Task<T> RunAsync<T>(Func<DbSession, T> action, CancellationToken ct)
    {
        try
        {
            return await Task.Run(() =>
            {
                using var session = DbSession.Open(driver, profile, password, ct);
                return action(session);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ct.IsCancellationRequested)
        {
            throw ex as OperationCanceledException ?? new OperationCanceledException(ct);
        }
        catch (Exception ex)
        {
            throw DbErrors.Translate(ex, driver);
        }
    }
}
