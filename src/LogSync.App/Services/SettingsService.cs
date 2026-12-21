using System.IO;
using System.Text.Json;

namespace LogSync.App.Services;

/// <summary>İsteğe bağlı modlar. Hepsi kapalı başlar; kapalı modun kodu yüklenmez, menüsü görünmez.</summary>
public sealed record ModeSettings
{
    /// <summary>Veritabanından salt okunur log çekme (ağ kullanır).</summary>
    public bool Database { get; init; }
    /// <summary>Seçilen kayıtları yapay zekâya yorumlatma (ağ kullanır).</summary>
    public bool Ai { get; init; }
    /// <summary>Hata gruplama ve yavaş çağrılar (yerel, ağ kullanmaz).</summary>
    public bool Insights { get; init; }

    public bool UsesNetwork => Database || Ai;
}

public sealed record AppSettings
{
    public ModeSettings Modes { get; init; } = new();
    public string Theme { get; init; } = "dark";
    /// <summary>Detay panelinin yeri: right | bottom.</summary>
    public string DetailPosition { get; init; } = "right";
    public bool PairAware { get; init; } = true;
    /// <summary>Disk tasarrufu: daha küçük indeks, sık geçen terimlerde daha yavaş arama.</summary>
    public bool CompactIndex { get; init; }
    /// <summary>Kullanıcının sürükleyerek ayarladığı panel ve sütun boyutları (CSS değişkeni → değer).</summary>
    public Dictionary<string, string> Layout { get; init; } = [];
    public int DetailHighlightLimit { get; init; } = 300_000;
}

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;

    public SettingsService()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogSync", "settings.json"))
    {
    }

    public SettingsService(string path)
    {
        _path = path;
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public event Action? Changed;

    public void Update(Func<AppSettings, AppSettings> change)
    {
        Current = change(Current);
        Save();
        Changed?.Invoke();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            AppLog.Error("Ayarlar okunamadı, varsayılanlar kullanılıyor.", ex);
        }
        return new AppSettings();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Yarım yazılmış ayar dosyası kalmasın: önce geçici dosyaya yaz, sonra değiştir.
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Ayarlar kaydedilemedi.", ex);
        }
    }
}
