using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LogSync.Database;

[JsonConverter(typeof(JsonStringEnumConverter<DbProvider>))]
public enum DbProvider { Oracle, SqlServer, PostgreSql }

/// <summary>
/// Kayıtlı bağlantı. Açık şifre burada hiç tutulmaz: <see cref="EncryptedPassword"/> uygulamanın DPAPI ile
/// ürettiği metindir, çözülmüş şifre bağlanırken ayrı parametre olarak verilir.
/// </summary>
public sealed partial class DbConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public DbProvider Provider { get; set; } = DbProvider.Oracle;
    public string Host { get; set; } = string.Empty;

    /// <summary>Yalnız SQL Server'da boş olabilir (adlandırılmış örnek: SUNUCU\ORNEK).</summary>
    public int? Port { get; set; } = 1521;

    /// <summary>SQL Server/PostgreSQL'de veritabanı, Oracle'da service name ya da SID.</summary>
    public string Database { get; set; } = string.Empty;
    public bool OracleSid { get; set; }
    public string User { get; set; } = string.Empty;

    /// <summary>SQL Server: Windows oturumuyla bağlan; kullanıcı adı ve şifre kullanılmaz.</summary>
    public bool WindowsLogin { get; set; }

    /// <summary>Kapalıysa şifre saklanmaz, her seferinde sorulur.</summary>
    public bool RememberPassword { get; set; } = true;
    public string? EncryptedPassword { get; set; }

    /// <summary>Bağlantı TLS ile şifrelenir. Oracle'da ayrı (TCPS) port gerektiği için yeni bağlantıda kapalıdır.</summary>
    public bool UseTls { get; set; }

    /// <summary>"Sunucu sertifikasını doğrulama": yalnız kullanıcı açıkça işaretlerse true. Oracle'da etkisizdir.</summary>
    public bool TrustServerCertificate { get; set; }

    public int ConnectTimeoutSeconds { get; set; } = 15;
    public int CommandTimeoutSeconds { get; set; } = 60;

    [JsonIgnore]
    public bool UsesWindowsLogin => Provider == DbProvider.SqlServer && WindowsLogin;

    public static int DefaultPort(DbProvider provider) => provider switch
    {
        DbProvider.Oracle => 1521,
        DbProvider.SqlServer => 1433,
        _ => 5432,
    };

    public static bool DefaultTls(DbProvider provider) => provider != DbProvider.Oracle;

    public DbConnectionProfile Clone() => (DbConnectionProfile)MemberwiseClone();

    /// <summary>Eksik ya da bağlantı metnini bozabilecek alan varsa Türkçe açıklama, yoksa null.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) return "Bağlantıya bir ad verin.";
        if (string.IsNullOrWhiteSpace(Host)) return "Sunucu adını girin.";
        if (!(Provider == DbProvider.SqlServer ? SqlServerHostRegex() : HostRegex()).IsMatch(Host))
            return "Sunucu adında geçersiz karakter var.";
        if (Port is < 1 or > 65535) return "Port 1-65535 arasında olmalı.";
        if (Port is null && Provider != DbProvider.SqlServer) return "Port girin.";
        if (string.IsNullOrWhiteSpace(Database))
            return Provider == DbProvider.Oracle ? "Service name ya da SID girin." : "Veritabanı adını girin.";
        if (Provider == DbProvider.Oracle && !OracleServiceRegex().IsMatch(Database))
            return "Service name/SID geçersiz karakter içeriyor.";
        if (!UsesWindowsLogin && string.IsNullOrWhiteSpace(User)) return "Kullanıcı adını girin.";
        return null;
    }

    [GeneratedRegex(@"^[\p{L}\p{Nd}._:\-]+\z")]
    private static partial Regex HostRegex();

    [GeneratedRegex(@"^[\p{L}\p{Nd}._:\-]+(\\[\p{L}\p{Nd}_$\-]+)?\z")]
    private static partial Regex SqlServerHostRegex();

    [GeneratedRegex(@"^[\p{L}\p{Nd}._$#\-]+\z")]
    private static partial Regex OracleServiceRegex();
}
