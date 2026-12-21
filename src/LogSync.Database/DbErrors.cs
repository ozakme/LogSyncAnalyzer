using System.Data.Common;
using System.Net.Sockets;
using System.Security.Authentication;

namespace LogSync.Database;

/// <summary>
/// Kullanıcıya gösterilebilen hata. Sürücünün ham mesajı sunucu adı, sorgu ya da veri taşıyabildiği için
/// ne mesaja ne de InnerException'a konur; tanı için yalnız <see cref="Code"/> kalır.
/// </summary>
public sealed class DbUserException(string message, string code) : Exception(message)
{
    /// <summary>"ORA-942", "MSSQL-208", "PG-42P01" gibi; uygulama günlüğüne yazılabilir.</summary>
    public string Code { get; } = code;
}

internal static class DbErrors
{
    private const string Unreachable = "Sunucuya ulaşılamadı; adres, port ve VPN bağlantısını kontrol edin.";
    private const string Certificate = "Güvenli bağlantı kurulamadı: sunucu sertifikası doğrulanamadı ya da sunucu TLS desteklemiyor.";

    public static DbUserException Translate(Exception ex, DbDriver driver)
    {
        if (ex is DbUserException known) return known;
        string code = driver.ErrorCode(ex) ?? ex.GetType().Name;
        return new DbUserException($"{ByCode(code) ?? ByType(ex)} ({code})", code);
    }

    private static string? ByCode(string code) => code switch
    {
        "ORA-1017" or "MSSQL-18456" or "PG-28P01" or "PG-28000" => "Kullanıcı adı ya da şifre hatalı.",
        "ORA-28000" => "Kullanıcı hesabı kilitli; veritabanı yöneticinize başvurun.",
        "ORA-28001" or "MSSQL-18487" or "MSSQL-18488" => "Şifrenin süresi dolmuş; yeni şifre belirlenmeli.",
        "ORA-1045" or "MSSQL-916" => "Kullanıcının bu veritabanına bağlanma yetkisi yok.",
        "ORA-12154" or "ORA-12505" or "ORA-12514" or "MSSQL-4060" or "PG-3D000" => "Veritabanı ya da service name/SID bulunamadı.",
        "ORA-12170" or "ORA-12541" or "ORA-12543" or "ORA-12545" or "ORA-50201" or "ORA-50000"
            or "MSSQL--1" or "MSSQL-26" or "MSSQL-53" or "MSSQL-64" or "MSSQL-121" or "MSSQL-258" or "MSSQL-1225"
            or "MSSQL-10051" or "MSSQL-10054" or "MSSQL-10060" or "MSSQL-10061" or "MSSQL-10065" or "MSSQL-11001" => Unreachable,
        "ORA-942" or "MSSQL-208" or "PG-42P01" => "Tablo bulunamadı ya da okuma yetkiniz yok.",
        "ORA-904" or "MSSQL-207" or "PG-42703" => "Sütun bulunamadı.",
        "ORA-1031" or "MSSQL-229" or "MSSQL-230" or "PG-42501" => "Bu tablo için okuma yetkiniz yok.",
        "ORA-1013" or "PG-57014" => "Sorgu zaman aşımına uğradı; zaman aralığını daraltın.",
        // Bağlanma ve sorgu zaman aşımı aynı kodu taşır.
        "MSSQL--2" => "Sunucu zamanında yanıt vermedi; bağlantıyı kontrol edin ya da zaman aralığını daraltın.",
        "ORA-1456" or "PG-25006" => "Sorgu veri değiştirmeye çalıştı ve engellendi.",
        "ORA-1555" => "Sorgu çok uzun sürdü; zaman aralığını daraltın.",
        "ORA-900" or "ORA-907" or "ORA-911" or "ORA-923" or "ORA-933" or "ORA-936" or "ORA-1008"
            or "MSSQL-102" or "MSSQL-156" or "PG-42601" => "Sorgunun yazımı hatalı.",
        "MSSQL-1205" => "Sorgu bir kilit çakışması yüzünden durduruldu; yeniden deneyin.",
        "PG-53300" => "Sunucu yeni bağlantı kabul etmiyor.",
        "MSSQL--2146893019" => Certificate,
        _ => null,
    };

    private static string ByType(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case AuthenticationException: return Certificate;
                case SocketException: return Unreachable;
                case TimeoutException: return "Sunucu zamanında yanıt vermedi.";
            }
        }
        return ex is DbException ? "Veritabanı işlemi başarısız oldu." : "Veritabanı okunamadı.";
    }
}
