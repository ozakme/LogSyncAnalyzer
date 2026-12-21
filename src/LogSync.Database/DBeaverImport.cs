using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LogSync.Database;

/// <param name="Skipped">Desteklenmeyen sürücü ya da eksik bilgi yüzünden alınmayan bağlantı sayısı.</param>
public sealed record DBeaverImportResult(IReadOnlyList<DbConnectionProfile> Profiles, int Skipped);

/// <summary>
/// DBeaver'ın data-sources.json dosyasından sunucu, port, veritabanı, kullanıcı ve ad okur. Şifreler ayrı bir dosyadadır
/// (credentials-config.json); ona hiç dokunulmaz, şifreyi kullanıcı burada yeniden girer.
/// </summary>
public static partial class DBeaverImport
{
    private const long MaxFileSize = 5 * 1024 * 1024;

    public static DBeaverImportResult ParseFile(string path)
    {
        if (Path.GetFileName(path).Contains("credential", StringComparison.OrdinalIgnoreCase))
            throw new DbUserException("Bu dosya şifre içerir ve okunmaz; data-sources.json dosyasını seçin.", "DBEAVER");
        try
        {
            if (new FileInfo(path).Length > MaxFileSize) throw NotValid();
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DbUserException("Dosya okunamadı.", "DBEAVER");
        }
    }

    public static DBeaverImportResult Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("connections", out var connections)
                || connections.ValueKind != JsonValueKind.Object)
                throw NotValid();

            var profiles = new List<DbConnectionProfile>();
            int skipped = 0;
            foreach (var connection in connections.EnumerateObject())
            {
                if (Read(connection.Value) is { } profile) profiles.Add(profile);
                else skipped++;
            }
            return new DBeaverImportResult(profiles, skipped);
        }
        catch (JsonException)
        {
            throw NotValid();
        }
    }

    private static DbConnectionProfile? Read(JsonElement connection)
    {
        if (connection.ValueKind != JsonValueKind.Object || !connection.TryGetProperty("configuration", out var config)
            || config.ValueKind != JsonValueKind.Object)
            return null;
        if (MapDriver(Text(connection, "provider"), Text(connection, "driver")) is not { } provider) return null;

        var profile = new DbConnectionProfile
        {
            Provider = provider,
            Host = Text(config, "host"),
            Port = ParsePort(Text(config, "port")),
            Database = Text(config, "database"),
            User = Text(config, "user"),
            UseTls = DbConnectionProfile.DefaultTls(provider),
        };
        if (provider == DbProvider.Oracle && config.TryGetProperty("provider-properties", out var properties))
            profile.OracleSid = Text(properties, "@dbeaver-sid-service@").Equals("SID", StringComparison.OrdinalIgnoreCase);
        if (profile.Host.Length == 0 || profile.Database.Length == 0) FillFromUrl(profile, Text(config, "url"));
        if (profile.Port is null && !profile.Host.Contains('\\')) profile.Port = DbConnectionProfile.DefaultPort(provider);

        var name = Text(connection, "name");
        profile.Name = name.Length > 0 ? name : $"{profile.Host}/{profile.Database}";

        // Yeni DBeaver sürümleri kullanıcı adını bu dosyaya yazmaz; pencerede tamamlanır.
        var check = profile.Clone();
        if (check.User.Length == 0) check.User = "-";
        return check.Validate() is null ? profile : null;
    }

    private static DbProvider? MapDriver(string provider, string driver)
    {
        driver = driver.ToLowerInvariant();
        if (driver.Contains("sybase") || driver.Contains("redshift")) return null;
        return provider.ToLowerInvariant() switch
        {
            "oracle" => DbProvider.Oracle,
            "sqlserver" or "mssql" => DbProvider.SqlServer,
            "postgresql" => DbProvider.PostgreSql,
            "generic" when driver.Contains("oracle") => DbProvider.Oracle,
            "generic" when driver.Contains("mssql") || driver.Contains("sqlserver") => DbProvider.SqlServer,
            "generic" when driver.Contains("postgres") => DbProvider.PostgreSql,
            _ => null,
        };
    }

    private static void FillFromUrl(DbConnectionProfile profile, string url)
    {
        if (url.Length is 0 or > 2_000) return;
        var regex = profile.Provider switch
        {
            DbProvider.Oracle => OracleUrlRegex(),
            DbProvider.SqlServer => SqlServerUrlRegex(),
            _ => PostgreSqlUrlRegex(),
        };
        var match = regex.Match(url);
        if (!match.Success) return;

        if (profile.Host.Length == 0)
        {
            profile.Host = match.Groups["host"].Value;
            profile.Port = ParsePort(match.Groups["port"].Value) ?? profile.Port;
        }
        if (profile.Database.Length > 0) return;
        if (profile.Provider == DbProvider.Oracle) profile.OracleSid = match.Groups["sep"].Value == ":";
        profile.Database = profile.Provider == DbProvider.SqlServer
            ? SqlServerDatabaseRegex().Match(url).Groups["db"].Value
            : match.Groups["db"].Value;
    }

    private static int? ParsePort(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null;

    private static string Text(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return string.Empty;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => string.Empty,
        };
    }

    private static DbUserException NotValid() => new("Bu dosya geçerli bir DBeaver data-sources.json dosyası değil.", "DBEAVER");

    // "@" öncesinde kullanıcı/şifre olabilir; yalnız sonrası alınır.
    [GeneratedRegex(@"@(?://)?(?<host>[^:/@()\s]+)(?::(?<port>[0-9]+))?(?<sep>[:/])(?<db>[^:/?;@\s]+)\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex OracleUrlRegex();

    [GeneratedRegex(@"sqlserver://(?<host>[^:;/\s]+)(?::(?<port>[0-9]+))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex SqlServerUrlRegex();

    [GeneratedRegex(@";\s*database(?:Name)?=(?<db>[^;]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex SqlServerDatabaseRegex();

    [GeneratedRegex(@"postgresql://(?<host>[^:/@\s]+)(?::(?<port>[0-9]+))?/(?<db>[^?\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex PostgreSqlUrlRegex();
}
