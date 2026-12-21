using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;

namespace LogSync.Database;

/// <summary>
/// Sağlayıcıya özgü işler. Her sürücü paketi yalnız kendi alt sınıfında geçer; <see cref="For"/> ayrı metotlardan
/// örneklediği için kullanılmayan sağlayıcının DLL'i belleğe yüklenmez.
/// </summary>
public abstract class DbDriver
{
    public const string ApplicationName = "LogSync";

    public abstract DbProvider Provider { get; }

    public virtual string TestSql => "SELECT 1";

    public abstract DbConnection CreateConnection(DbConnectionProfile profile, string? password);

    public abstract void AddParameter(DbCommand command, DbParam parameter);

    /// <summary>"ORA-942" gibi; bu sağlayıcının hatası değilse null.</summary>
    public abstract string? ErrorCode(Exception exception);

    /// <summary>Salt okunur işlem açar; sağlayıcı desteklemiyorsa sıradan işlem. İkisi de hep geri alınır.</summary>
    public virtual DbTransaction BeginReadOnly(DbConnection connection) => connection.BeginTransaction(IsolationLevel.ReadCommitted);

    /// <summary>Serbest SQL'de sorgu metnine dokunmadan sunucudaki satır sayısını sınırlar (destekleyen sağlayıcıda).</summary>
    public virtual void LimitRows(DbConnection connection, DbTransaction transaction, int rowLimit) { }

    public virtual void Configure(DbCommand command) { }

    /// <summary>Metin sütununu en çok <paramref name="maxChars"/> karakter okur.</summary>
    public virtual (string Text, bool Truncated) ReadText(DbDataReader reader, int ordinal, int maxChars)
    {
        using var text = reader.GetTextReader(ordinal);
        return DbCellReader.ReadLimited(text.Read, maxChars);
    }

    /// <summary>Metin ve ikili dışındaki sütunun değeri.</summary>
    public virtual object ReadValue(DbDataReader reader, int ordinal) => reader.GetValue(ordinal);

    protected static void Execute(DbConnection connection, DbTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public static string NameOf(DbProvider provider) => provider switch
    {
        DbProvider.Oracle => "Oracle",
        DbProvider.SqlServer => "SQL Server",
        _ => "PostgreSQL",
    };

    public static DbDriver For(DbProvider provider) => provider switch
    {
        DbProvider.Oracle => CreateOracle(),
        DbProvider.SqlServer => CreateSqlServer(),
        DbProvider.PostgreSql => CreatePostgreSql(),
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static DbDriver CreateOracle() => new OracleDriver();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static DbDriver CreateSqlServer() => new SqlServerDriver();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static DbDriver CreatePostgreSql() => new PostgreSqlDriver();
}
