using System.Text;
using System.Text.Json;
using LogSync.Parsing.Extraction;
using Microsoft.Data.SqlClient;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

namespace LogSync.Database.Tests;

public class ColumnRolesTests
{
    [Fact]
    public void Known_names_are_detected_case_insensitively()
    {
        var m = DbColumnRoles.Detect(["id", "Create_Date", "request_xml", "RESPONSE", "STATUS", "RETURN_CODE", "DURATION_MS", "NOT"]);
        Assert.Equal(("Create_Date", "request_xml", "RESPONSE", "RETURN_CODE", "DURATION_MS", "id"),
            (m.Time, m.Request, m.Response, m.Status, m.Duration, m.Id));
        Assert.Null(m.Endpoint);
    }

    [Fact]
    public void Chosen_columns_take_the_canonical_name()
    {
        var names = DbColumnRoles.Alias(["KAYIT", "ZAMAN", "GOVDE", "REQUEST", "BASLAMA_MS", "KOD"],
            new DbColumnMapping { Time = "ZAMAN", Request = "GOVDE", Status = "KOD", Error = "YOK" });
        Assert.Equal(["KAYIT", "START_DATE", "REQUEST", "REQUEST (özgün)", "BASLAMA_MS (özgün)", "RETURN_CODE"], names);
    }

    [Fact]
    public void Swapped_roles_do_not_collide()
    {
        var names = DbColumnRoles.Alias(["REQUEST", "RESPONSE"], new DbColumnMapping { Request = "RESPONSE", Response = "REQUEST" });
        Assert.Equal(["RESPONSE", "REQUEST"], names);
    }

    [Fact]
    public void One_column_cannot_take_two_roles() =>
        Assert.Equal(["REQUEST"], DbColumnRoles.Alias(["X"], new DbColumnMapping { Request = "X", Response = "X" }));

    [Fact]
    public void Query_time_column_is_only_a_fallback()
    {
        Assert.Equal(["START_DATE"], DbColumnRoles.Alias(["OLAY_ANI"], new DbColumnMapping(), "OLAY_ANI"));
        Assert.Equal(["OLAY_ANI", "LOG_DATE"], DbColumnRoles.Alias(["OLAY_ANI", "LOG_DATE"], new DbColumnMapping(), "OLAY_ANI"));
    }

    private static DbColumn Text(string name) => new(name, "VARCHAR2", DbColumnKind.Text);

    [Theory]
    [InlineData("Session", "SESSION_ID")]
    [InlineData("TCKN", "TC_KIMLIK_NO")]
    [InlineData("GSM", "MSISDN")]
    [InlineData("TransactionId", "TRANSACTION_ID")]
    [InlineData("Siparis", "SIPARIS_NO")]
    [InlineData("Bilinmeyen", null)]
    public void Suggests_identifier_column(string key, string? expected)
    {
        DbColumn[] columns = [Text("ACIKLAMA"), Text("SESSION_ID"), Text("TC_KIMLIK_NO"), Text("MSISDN"), Text("TRANSACTION_ID"), Text("SIPARIS_NO")];
        Assert.Equal(expected, DbColumnRoles.SuggestIdentifierColumn(key, columns));
        Assert.Equal("ACIKLAMA", DbColumnRoles.SuggestIdentifierColumn(key, columns, "ACIKLAMA"));
        Assert.Equal(expected, DbColumnRoles.SuggestIdentifierColumn(key, columns, "SILINMIS"));
    }

    [Fact]
    public void Suggests_time_column()
    {
        DbColumn Date(string n) => new(n, "DATE", DbColumnKind.Date);
        Assert.Equal("LOG_DATE", DbColumnRoles.SuggestTimeColumn([Text("START_DATE"), Date("X"), Date("LOG_DATE")]));
        Assert.Equal("ISLEM_ZAMANI", DbColumnRoles.SuggestTimeColumn([Date("DOGUM"), Date("ISLEM_ZAMANI")]));
        Assert.Null(DbColumnRoles.SuggestTimeColumn([Text("A")]));
    }
}

public class CellFormatTests
{
    [Fact]
    public void Dates_round_trip_through_the_row_mapper_parser()
    {
        var local = new DateTime(2026, 3, 2, 1, 5, 6).AddTicks(1234567);
        Assert.Equal(local, TimestampParser.Parse(DbCellReader.Format(local))!.Value.DateTime);
        Assert.Equal(new DateTime(2026, 3, 2), TimestampParser.Parse(DbCellReader.Format(new DateTime(2026, 3, 2)))!.Value.DateTime);

        var utc = DateTime.SpecifyKind(local, DateTimeKind.Utc);
        Assert.Equal(utc, TimestampParser.Parse(DbCellReader.Format(utc))!.Value.UtcDateTime);
        var zoned = new DateTimeOffset(local, TimeSpan.FromHours(-5));
        Assert.Equal(zoned, TimestampParser.Parse(DbCellReader.Format(zoned)));
    }

    [Fact]
    public void Values_are_culture_free()
    {
        var old = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            Assert.Equal("1234.5", DbCellReader.Format(1234.50m));
            Assert.Equal("0.25", DbCellReader.Format(0.25d));
            Assert.Equal("200", DbCellReader.Format(200.00m));
            Assert.Equal("a, null, 1", DbCellReader.Format(new object?[] { "a", null, 1 }));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = old;
        }
    }

    [Fact]
    public void Binary_is_text_hex_or_size()
    {
        Assert.Equal("çağrı", DbCellReader.FormatBytes(Encoding.UTF8.GetBytes("çağrı"), false));
        Assert.Equal("a", DbCellReader.FormatBytes(Encoding.UTF8.GetBytes("aç")[..2], true));
        Assert.Equal("00FF", DbCellReader.FormatBytes([0, 255], false));
        Assert.Equal("[ikili veri: 100+ bayt]", DbCellReader.FormatBytes(new byte[100], true));
    }

    [Fact]
    public void Cut_does_not_split_surrogates() =>
        Assert.Equal(("ab", true), DbCellReader.Limit("ab\U0001F600", 3));
}

public class ProfileAndDriverTests
{
    private const string Password = "p;Encrypt=false;Host=kötü'\"";

    private static DbConnectionProfile Profile(DbProvider provider) => new()
    {
        Name = "Test", Provider = provider, Host = "db.ornek.local", Port = 1600, Database = "ORNEK", User = "okur", UseTls = true,
    };

    [Fact]
    public void SqlServer_connection_is_encrypted_read_only_and_injection_safe()
    {
        using var connection = DbDriver.For(DbProvider.SqlServer).CreateConnection(Profile(DbProvider.SqlServer), Password);
        var b = new SqlConnectionStringBuilder(connection.ConnectionString);
        Assert.Equal(("db.ornek.local,1600", "ORNEK", "okur", Password, "LogSync"), (b.DataSource, b.InitialCatalog, b.UserID, b.Password, b.ApplicationName));
        Assert.Equal((SqlConnectionEncryptOption.Mandatory, false, ApplicationIntent.ReadOnly, false),
            (b.Encrypt, b.TrustServerCertificate, b.ApplicationIntent, b.Pooling));

        var windows = Profile(DbProvider.SqlServer);
        windows.WindowsLogin = true;
        windows.TrustServerCertificate = true;
        using var second = DbDriver.For(DbProvider.SqlServer).CreateConnection(windows, Password);
        b = new SqlConnectionStringBuilder(second.ConnectionString);
        Assert.Equal((true, true, "", ""), (b.IntegratedSecurity, b.TrustServerCertificate, b.UserID, b.Password));
    }

    [Theory]
    [InlineData(true, false, SslMode.VerifyFull)]
    [InlineData(true, true, SslMode.Require)]
    [InlineData(false, false, SslMode.Disable)]
    public void PostgreSql_verifies_certificate_by_default(bool tls, bool trust, SslMode expected)
    {
        var profile = Profile(DbProvider.PostgreSql);
        (profile.UseTls, profile.TrustServerCertificate) = (tls, trust);
        using var connection = DbDriver.For(DbProvider.PostgreSql).CreateConnection(profile, Password);
        var b = new NpgsqlConnectionStringBuilder(connection.ConnectionString);
        Assert.Equal(("db.ornek.local", 1600, "okur", "LogSync", expected, false), (b.Host, b.Port, b.Username, b.ApplicationName, b.SslMode, b.Pooling));
    }

    [Theory]
    [InlineData(false, false, "(PROTOCOL=TCP)", "(SERVICE_NAME=ORNEK)")]
    [InlineData(true, true, "(PROTOCOL=TCPS)", "(SID=ORNEK)")]
    public void Oracle_descriptor(bool sid, bool tls, string protocol, string target)
    {
        var profile = Profile(DbProvider.Oracle);
        (profile.OracleSid, profile.UseTls) = (sid, tls);
        using var connection = DbDriver.For(DbProvider.Oracle).CreateConnection(profile, "abc");
        var b = new OracleConnectionStringBuilder(connection.ConnectionString);
        Assert.Contains(protocol, b.DataSource);
        Assert.Contains(target, b.DataSource);
        Assert.False(b.Pooling);
    }

    [Fact]
    public void Parameters_use_column_types()
    {
        var date = new DbParam("p0", DateTime.Today, new DbColumn("D", "DATE", DbColumnKind.Date));
        using var ora = new OracleCommand();
        var driver = DbDriver.For(DbProvider.Oracle);
        driver.Configure(ora);
        driver.AddParameter(ora, date);
        driver.AddParameter(ora, date with { Name = "p1", Column = new DbColumn("T", "TIMESTAMP(6)", DbColumnKind.Date) });
        driver.AddParameter(ora, new DbParam("p2", DateTimeOffset.Now, null));
        driver.AddParameter(ora, new DbParam("p3", 5, null));
        Assert.True(ora.BindByName);
        Assert.Equal([OracleDbType.Date, OracleDbType.TimeStamp, OracleDbType.TimeStampTZ, OracleDbType.Int64],
            ora.Parameters.Cast<OracleParameter>().Select(p => p.OracleDbType));

        using var ms = new SqlCommand();
        DbDriver.For(DbProvider.SqlServer).AddParameter(ms, new DbParam("p0", "x", new DbColumn("A", "varchar", DbColumnKind.Text)));
        DbDriver.For(DbProvider.SqlServer).AddParameter(ms, new DbParam("p1", "x", new DbColumn("A", "nvarchar", DbColumnKind.Text)));
        Assert.Equal([System.Data.SqlDbType.VarChar, System.Data.SqlDbType.NVarChar], ms.Parameters.Cast<SqlParameter>().Select(p => p.SqlDbType));

        using var pg = new NpgsqlCommand();
        DbDriver.For(DbProvider.PostgreSql).AddParameter(pg, new DbParam("p0", DateTimeOffset.Now, null));
        Assert.Equal(DateTimeKind.Utc, ((DateTime)pg.Parameters[0].Value!).Kind);
    }

    [Theory]
    [InlineData(DbProvider.Oracle, "db)(PORT=1", 1521, "X", "u")]
    [InlineData(DbProvider.Oracle, "db", 1521, "X)(SID=Y", "u")]
    [InlineData(DbProvider.PostgreSql, "db;x=1", 5432, "X", "u")]
    [InlineData(DbProvider.PostgreSql, "db", null, "X", "u")]
    [InlineData(DbProvider.SqlServer, "db", 0, "X", "u")]
    [InlineData(DbProvider.SqlServer, "db", 1433, "", "u")]
    [InlineData(DbProvider.SqlServer, "db", 1433, "X", "")]
    public void Invalid_profiles_are_refused(DbProvider provider, string host, int? port, string database, string user) =>
        Assert.NotNull(new DbConnectionProfile { Name = "n", Provider = provider, Host = host, Port = port, Database = database, User = user }.Validate());

    [Fact]
    public void Named_instance_needs_no_port() =>
        Assert.Null(new DbConnectionProfile { Name = "n", Provider = DbProvider.SqlServer, Host = @"SRV\SQL2019", Port = null, Database = "X", WindowsLogin = true }.Validate());

    [Fact]
    public void Settings_file_has_no_plain_secret_or_searched_value()
    {
        Assert.DoesNotContain(typeof(DbConnectionProfile).GetProperties(), p => p.Name.Equals("Password", StringComparison.OrdinalIgnoreCase));
        var query = new DbQueryDefinition
        {
            Table = "T", IdentifierColumn = "TCKN", IdentifierValue = "10000000146",
            Range = new DbTimeRange { Kind = DbRangeKind.Today }, Filters = [new DbFilter("KOD", DbFilterOp.NotEqual, "200")],
        };
        var settings = new DatabaseSettings
        {
            Profiles = [Profile(DbProvider.PostgreSql)],
            Queries = [SavedDbQuery.Create(" Bugün ", "p1", query)],
        };
        var json = JsonSerializer.Serialize(settings);
        Assert.DoesNotContain("10000000146", json);
        Assert.Contains("\"PostgreSql\"", json);

        var back = JsonSerializer.Deserialize<DatabaseSettings>(json)!;
        Assert.Equal("Bugün", back.Queries[0].Name);
        Assert.Equal(query with { IdentifierValue = null, Filters = [] }, back.Queries[0].Query with { Filters = [] });
        Assert.Equal(query.Filters, back.Queries[0].Query.Filters);
        Assert.Equal("db.ornek.local", back.Profiles[0].Host);
    }
}

public class DBeaverImportTests
{
    private const string Sample = """
        {
          "folders": {},
          "connections": {
            "oracle_thin-1": { "provider": "oracle", "driver": "oracle_thin", "name": "Üretim", "save-password": true,
              "configuration": { "host": "ora.local", "port": "1522", "database": "ORCL", "user": "okur", "password": "ACIK_SIFRE",
                "url": "jdbc:oracle:thin:@ora.local:1522:ORCL", "provider-properties": { "@dbeaver-sid-service@": "SID" } } },
            "ora-url": { "provider": "oracle", "driver": "oracle_thin", "name": "Url",
              "configuration": { "url": "jdbc:oracle:thin:okur/ACIK_SIFRE@//ora2.local:1530/SRV.LOCAL" } },
            "ms": { "provider": "sqlserver", "driver": "mssql_jdbc_ms_new",
              "configuration": { "url": "jdbc:sqlserver://ms.local:1444;databaseName=LOGDB;encrypt=true" } },
            "pg": { "provider": "postgresql", "driver": "postgres-jdbc", "name": "PG",
              "configuration": { "host": "pg.local", "database": "log" } },
            "my": { "provider": "mysql", "driver": "mysql8", "name": "MySQL", "configuration": { "host": "x", "database": "y" } },
            "bozuk": { "provider": "postgresql", "driver": "postgres-jdbc", "configuration": { } },
            "hic": 5
          }
        }
        """;

    [Fact]
    public void Imports_supported_connections_and_counts_the_rest()
    {
        var result = DBeaverImport.Parse(Sample);
        Assert.Equal(3, result.Skipped);
        Assert.Equal(
            [
                ("Üretim", DbProvider.Oracle, "ora.local", 1522, "ORCL", true, "okur"),
                ("Url", DbProvider.Oracle, "ora2.local", 1530, "SRV.LOCAL", false, ""),
                ("ms.local/LOGDB", DbProvider.SqlServer, "ms.local", 1444, "LOGDB", false, ""),
                ("PG", DbProvider.PostgreSql, "pg.local", 5432, "log", false, ""),
            ],
            result.Profiles.Select(p => (p.Name, p.Provider, p.Host, p.Port ?? 0, p.Database, p.OracleSid, p.User)));
        Assert.All(result.Profiles, p => Assert.Null(p.EncryptedPassword));
        Assert.DoesNotContain("ACIK_SIFRE", JsonSerializer.Serialize(result));
        Assert.False(result.Profiles[0].UseTls);
        Assert.True(result.Profiles[2].UseTls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"connections\": 1}")]
    [InlineData("{ bozuk")]
    public void Invalid_files_give_a_readable_error(string json) =>
        Assert.Contains("DBeaver", Assert.Throws<DbUserException>(() => DBeaverImport.Parse(json)).Message);

    [Fact]
    public void Credentials_file_is_refused_before_reading() =>
        Assert.Contains("şifre", Assert.Throws<DbUserException>(() => DBeaverImport.ParseFile(@"C:\yok\credentials-config.json")).Message);
}
