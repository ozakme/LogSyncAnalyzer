using System.Data;
using System.Data.Common;
using System.Globalization;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace LogSync.Database;

internal sealed class OracleDriver : DbDriver
{
    public override DbProvider Provider => DbProvider.Oracle;

    public override string TestSql => "SELECT 1 FROM DUAL";

    public override DbConnection CreateConnection(DbConnectionProfile profile, string? password)
    {
        // Sunucu ve servis adı Validate() ile sınırlı karakter kümesinde olduğundan tanıma ek parça sokulamaz.
        var target = profile.OracleSid ? $"(SID={profile.Database})" : $"(SERVICE_NAME={profile.Database})";
        var security = profile.UseTls ? "(SECURITY=(SSL_SERVER_DN_MATCH=TRUE))" : string.Empty;
        var protocol = profile.UseTls ? "TCPS" : "TCP";
        var port = (profile.Port ?? 1521).ToString(CultureInfo.InvariantCulture);
        var builder = new OracleConnectionStringBuilder
        {
            DataSource = $"(DESCRIPTION=(ADDRESS=(PROTOCOL={protocol})(HOST={profile.Host})(PORT={port}))(CONNECT_DATA={target}){security})",
            UserID = profile.User,
            Password = password ?? string.Empty,
            ConnectionTimeout = profile.ConnectTimeoutSeconds,
            Pooling = false,
            PersistSecurityInfo = false,
        };
        return new OracleConnection(builder.ConnectionString);
    }

    public override DbTransaction BeginReadOnly(DbConnection connection)
    {
        ((OracleConnection)connection).ModuleName = ApplicationName;
        var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        Execute(connection, transaction, "SET TRANSACTION READ ONLY");
        return transaction;
    }

    public override void Configure(DbCommand command)
    {
        var c = (OracleCommand)command;
        c.BindByName = true;
        c.InitialLOBFetchSize = 32 * 1024;
        c.InitialLONGFetchSize = -1;
    }

    public override void AddParameter(DbCommand command, DbParam parameter)
    {
        var p = new OracleParameter { ParameterName = parameter.Name, Direction = ParameterDirection.Input };
        var type = parameter.Column?.TypeName.ToUpperInvariant() ?? string.Empty;
        switch (parameter.Value)
        {
            case DateTimeOffset ts:
                p.OracleDbType = OracleDbType.TimeStampTZ;
                p.Value = new OracleTimeStampTZ(ts.DateTime, ts.ToString("zzz", CultureInfo.InvariantCulture));
                break;
            // DATE sütununa TIMESTAMP bağlanırsa Oracle sütunu dönüştürür ve indeks kullanılamaz.
            case DateTime dt:
                p.OracleDbType = type == "DATE" ? OracleDbType.Date : OracleDbType.TimeStamp;
                p.Value = dt;
                break;
            case string s:
                p.OracleDbType = type is "NVARCHAR2" or "NCHAR" or "NCLOB" ? OracleDbType.NVarchar2 : OracleDbType.Varchar2;
                p.Value = s;
                break;
            case int or long:
                p.OracleDbType = OracleDbType.Int64;
                p.Value = Convert.ToInt64(parameter.Value, CultureInfo.InvariantCulture);
                break;
            default:
                p.OracleDbType = OracleDbType.Decimal;
                p.Value = parameter.Value;
                break;
        }
        ((OracleCommand)command).Parameters.Add(p);
    }

    public override (string Text, bool Truncated) ReadText(DbDataReader reader, int ordinal, int maxChars)
    {
        // OracleDataReader.GetTextReader değerin tamamını belleğe alır; CLOB parça parça okunur.
        if (reader.GetDataTypeName(ordinal).ToUpperInvariant() is not ("CLOB" or "NCLOB" or "LONG"))
            return DbCellReader.Limit(reader.GetString(ordinal), maxChars);
        long offset = 0;
        return DbCellReader.ReadLimited((buffer, index, count) =>
        {
            int read = (int)reader.GetChars(ordinal, offset, buffer, index, count);
            offset += read;
            return read;
        }, maxChars);
    }

    public override object ReadValue(DbDataReader reader, int ordinal)
    {
        var r = (OracleDataReader)reader;
        if (r.GetDataTypeName(ordinal).Equals("TimeStampTZ", StringComparison.OrdinalIgnoreCase)) return r.GetDateTimeOffset(ordinal);
        try
        {
            return r.GetValue(ordinal);
        }
        catch (Exception ex) when (ex is OverflowException or InvalidCastException)
        {
            // NUMBER(38) decimal'e sığmayabilir.
            return r.GetOracleDecimal(ordinal).ToString();
        }
    }

    public override string? ErrorCode(Exception exception) =>
        exception is OracleException ex ? $"ORA-{ex.Number.ToString(CultureInfo.InvariantCulture)}" : null;
}
