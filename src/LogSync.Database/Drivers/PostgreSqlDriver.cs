using System.Data;
using System.Data.Common;
using Npgsql;
using NpgsqlTypes;

namespace LogSync.Database;

internal sealed class PostgreSqlDriver : DbDriver
{
    public override DbProvider Provider => DbProvider.PostgreSql;

    public override DbConnection CreateConnection(DbConnectionProfile profile, string? password)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = profile.Host,
            Port = profile.Port ?? 5432,
            Database = profile.Database,
            Username = profile.User,
            Password = password ?? string.Empty,
            ApplicationName = ApplicationName,
            SslMode = !profile.UseTls ? SslMode.Disable : profile.TrustServerCertificate ? SslMode.Require : SslMode.VerifyFull,
            GssEncryptionMode = GssEncryptionMode.Disable,
            Timeout = profile.ConnectTimeoutSeconds,
            CommandTimeout = profile.CommandTimeoutSeconds,
            Pooling = false,
            PersistSecurityInfo = false,
        };
        return new NpgsqlConnection(builder.ConnectionString);
    }

    public override DbTransaction BeginReadOnly(DbConnection connection)
    {
        var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        Execute(connection, transaction, "SET TRANSACTION READ ONLY");
        Execute(connection, transaction, "SET LOCAL standard_conforming_strings = on");
        return transaction;
    }

    public override void AddParameter(DbCommand command, DbParam parameter)
    {
        var (type, value) = parameter.Value switch
        {
            DateTimeOffset ts => (NpgsqlDbType.TimestampTz, (object)ts.UtcDateTime),
            DateTime dt => (NpgsqlDbType.Timestamp, dt),
            string s => (NpgsqlDbType.Text, s),
            int i => (NpgsqlDbType.Integer, i),
            long l => (NpgsqlDbType.Bigint, l),
            Guid g => (NpgsqlDbType.Uuid, g),
            var other => (NpgsqlDbType.Numeric, other),
        };
        ((NpgsqlCommand)command).Parameters.Add(new NpgsqlParameter(parameter.Name, type) { Value = value });
    }

    public override string? ErrorCode(Exception exception) =>
        exception is PostgresException ex ? $"PG-{ex.SqlState}" : null;
}
