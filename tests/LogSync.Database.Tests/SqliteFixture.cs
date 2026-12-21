using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace LogSync.Database.Tests;

/// <summary>
/// Gerçek sunucu yerine geçen sürücü: PostgreSQL biçiminde üretilen SQL'i SQLite'ta çalıştırır
/// ("information_schema" ikinci bir dosya olarak bağlanır).
/// </summary>
internal sealed class SqliteDriver(string path) : DbDriver
{
    public Func<DbConnection>? ConnectionOverride { get; init; }
    public int Opened { get; private set; }
    public int RolledBack { get; private set; }

    public override DbProvider Provider => DbProvider.PostgreSql;

    public override DbConnection CreateConnection(DbConnectionProfile profile, string? password)
    {
        if (ConnectionOverride is { } custom) return custom();
        Opened++;
        return new SqliteConnection($"Data Source={path};Pooling=False");
    }

    public override DbTransaction BeginReadOnly(DbConnection connection)
    {
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"ATTACH '{path}.info' AS information_schema; PRAGMA query_only = ON;";
            command.ExecuteNonQuery();
        }
        connection.StateChange += (_, e) => RolledBack += e.CurrentState == System.Data.ConnectionState.Closed ? 1 : 0;
        return ((SqliteConnection)connection).BeginTransaction(deferred: true);
    }

    public override void AddParameter(DbCommand command, DbParam parameter) =>
        ((SqliteCommand)command).Parameters.AddWithValue("@" + parameter.Name, parameter.Value);

    // Microsoft.Data.Sqlite'ın GetTextReader'ı tabloya ait olmayan sütunda (CTE) süreci çökertiyor.
    public override (string Text, bool Truncated) ReadText(DbDataReader reader, int ordinal, int maxChars) =>
        DbCellReader.ReadLimited(new StringReader(reader.GetString(ordinal)).Read, maxChars);

    public override string? ErrorCode(Exception exception) => exception is SqliteException ex ? $"SQLITE-{ex.SqliteErrorCode}" : null;
}

public sealed class SqliteFixture : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("logsync-db-").FullName;

    public string DbPath => Path.Combine(_directory, "test.db");

    public SqliteFixture()
    {
        Run(DbPath, """
            CREATE TABLE WS_LOG (LOG_ID INTEGER, LOG_DATE TEXT, SESSION_ID TEXT, GIDEN TEXT, GELEN TEXT, DURUM INTEGER, SURE REAL, EK BLOB);
            INSERT INTO WS_LOG VALUES (1, '2026-01-15 10:00:00.100', 'S1', '<a>istek1</a>', '<a>cevap1</a>', 200, 12.7, NULL);
            INSERT INTO WS_LOG VALUES (2, '2026-01-15 11:00:00.200', 'S1', '<a>istek2</a>', '<a>cevap2</a>', 500, 40, x'00FF10');
            INSERT INTO WS_LOG VALUES (3, '2026-01-15 12:00:00.300', 'S2', '<a>istek3</a>', NULL, 200, 5, x'6D657269');
            INSERT INTO WS_LOG VALUES (4, NULL, 'S3', '<a>istek4</a>', '<a>cevap4</a>', 200, 5, NULL);
            """);
        Run(DbPath + ".info", """
            CREATE TABLE tables (table_schema TEXT, table_name TEXT, table_type TEXT);
            INSERT INTO tables VALUES ('main', 'WS_LOG', 'BASE TABLE'), ('main', 'WSXLOG', 'VIEW'), ('pg_catalog', 'pg_class', 'BASE TABLE');
            CREATE TABLE columns (table_schema TEXT, table_name TEXT, column_name TEXT, data_type TEXT, is_nullable TEXT, ordinal_position INTEGER);
            INSERT INTO columns VALUES
                ('main', 'WS_LOG', 'LOG_ID', 'integer', 'NO', 1),
                ('main', 'WS_LOG', 'LOG_DATE', 'timestamp without time zone', 'YES', 2),
                ('main', 'WS_LOG', 'SESSION_ID', 'text', 'YES', 3),
                ('main', 'WS_LOG', 'GIDEN', 'text', 'YES', 4),
                ('main', 'WS_LOG', 'GELEN', 'text', 'YES', 5),
                ('main', 'WS_LOG', 'DURUM', 'integer', 'YES', 6),
                ('main', 'WS_LOG', 'SURE', 'double precision', 'YES', 7),
                ('main', 'WS_LOG', 'EK', 'bytea', 'YES', 8);
            """);
    }

    private static void Run(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
