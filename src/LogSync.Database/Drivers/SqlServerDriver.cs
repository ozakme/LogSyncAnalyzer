using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace LogSync.Database;

internal sealed class SqlServerDriver : DbDriver
{
    public override DbProvider Provider => DbProvider.SqlServer;

    public override DbConnection CreateConnection(DbConnectionProfile profile, string? password)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = profile.Port is { } port ? string.Create(CultureInfo.InvariantCulture, $"{profile.Host},{port}") : profile.Host,
            InitialCatalog = profile.Database,
            ApplicationName = ApplicationName,
            ApplicationIntent = ApplicationIntent.ReadOnly,
            Encrypt = profile.UseTls ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = profile.TrustServerCertificate,
            ConnectTimeout = profile.ConnectTimeoutSeconds,
            ConnectRetryCount = 0,
            Pooling = false,
            PersistSecurityInfo = false,
        };
        if (profile.UsesWindowsLogin) builder.IntegratedSecurity = true;
        else
        {
            builder.UserID = profile.User;
            builder.Password = password ?? string.Empty;
        }
        return new SqlConnection(builder.ConnectionString);
    }

    public override void LimitRows(DbConnection connection, DbTransaction transaction, int rowLimit) =>
        Execute(connection, transaction, string.Create(CultureInfo.InvariantCulture, $"SET ROWCOUNT {rowLimit}"));

    public override void AddParameter(DbCommand command, DbParam parameter)
    {
        // Sütunla aynı tür: varchar sütuna nvarchar bağlanırsa sütun dönüştürülür ve indeks kullanılamaz.
        var type = parameter.Column?.TypeName.ToUpperInvariant() ?? string.Empty;
        var dbType = parameter.Value switch
        {
            DateTimeOffset => SqlDbType.DateTimeOffset,
            DateTime => type is "DATETIME" or "SMALLDATETIME" ? SqlDbType.DateTime : SqlDbType.DateTime2,
            string => type is "VARCHAR" or "CHAR" or "TEXT" ? SqlDbType.VarChar : SqlDbType.NVarChar,
            int => SqlDbType.Int,
            long => SqlDbType.BigInt,
            Guid => SqlDbType.UniqueIdentifier,
            _ => SqlDbType.Decimal,
        };
        ((SqlCommand)command).Parameters.Add(new SqlParameter($"@{parameter.Name}", dbType) { Value = parameter.Value });
    }

    // GetTextReader xml türünü desteklemez.
    public override (string Text, bool Truncated) ReadText(DbDataReader reader, int ordinal, int maxChars) =>
        reader.GetDataTypeName(ordinal).Equals("xml", StringComparison.OrdinalIgnoreCase)
            ? DbCellReader.Limit(reader.GetString(ordinal), maxChars)
            : base.ReadText(reader, ordinal, maxChars);

    public override string? ErrorCode(Exception exception) =>
        exception is SqlException ex ? $"MSSQL-{ex.Number.ToString(CultureInfo.InvariantCulture)}" : null;
}
