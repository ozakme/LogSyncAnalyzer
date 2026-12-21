using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LogSync.App.Services;

/// <summary>
/// Bir modun kendi ayar dosyası (%LOCALAPPDATA%\LogSync\{ad}.json). Mod tipleri AppSettings'e konmaz;
/// yoksa mod kapalıyken de modül DLL'i yüklenirdi.
/// </summary>
public sealed class ModuleStore<T> where T : class, new()
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;

    public ModuleStore(string name, string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogSync");
        _path = Path.Combine(directory, name + ".json");
        Current = Load();
    }

    public T Current { get; private set; }

    public void Save(T value)
    {
        Current = value;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Mod ayarı kaydedilemedi: {Path.GetFileName(_path)}", ex);
        }
    }

    private T Load()
    {
        try
        {
            if (File.Exists(_path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(_path)) ?? new T();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Mod ayarı okunamadı: {Path.GetFileName(_path)}", ex);
        }
        return new T();
    }
}

/// <summary>Şifre ve API anahtarlarını Windows DPAPI ile bu kullanıcıya bağlı şifreler.</summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = "LogSync.v5.secret"u8.ToArray();

    public static string Protect(string plain) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    /// <summary>Çözülemezse (başka kullanıcı/bilgisayar, bozuk veri) null; kullanıcıdan yeniden istenir.</summary>
    public static string? Unprotect(string? cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(cipher), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
