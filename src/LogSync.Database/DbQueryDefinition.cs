using System.Text.Json.Serialization;

namespace LogSync.Database;

[JsonConverter(typeof(JsonStringEnumConverter<DbQueryMode>))]
public enum DbQueryMode { Table, Sql }

[JsonConverter(typeof(JsonStringEnumConverter<DbRangeKind>))]
public enum DbRangeKind { All, LastMinutes, Today, Yesterday, Custom }

[JsonConverter(typeof(JsonStringEnumConverter<DbFilterOp>))]
public enum DbFilterOp { Equal, NotEqual, StartsWith, Contains, GreaterOrEqual, LessOrEqual }

/// <summary>Zaman aralığı. Göreli türler kaydedilebilir; her çalıştırmada o anki saate göre çözülür.</summary>
public sealed record DbTimeRange
{
    public DbRangeKind Kind { get; init; } = DbRangeKind.LastMinutes;
    public int Minutes { get; init; } = 60;
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }

    /// <summary>Başlangıç dahil, bitiş hariç; null sınır yok demektir.</summary>
    public (DateTime? From, DateTime? Before) Resolve(DateTime now)
    {
        switch (Kind)
        {
            case DbRangeKind.LastMinutes:
                return (now.AddMinutes(-Math.Clamp(Minutes, 1, 5_256_000)), null);
            case DbRangeKind.Today:
                return (now.Date, null);
            case DbRangeKind.Yesterday:
                return (now.Date.AddDays(-1), now.Date);
            case DbRangeKind.Custom:
                if (From is { } f && To is { } t && t < f)
                    throw new DbUserException("Bitiş zamanı başlangıçtan önce olamaz.", "RANGE");
                // Ekranda "10:30" yazan kullanıcı 10:30:59'u da bekler; saniye yazılmışsa o saniye dahildir.
                return (From, To is { } to ? (to.Second == 0 ? to.AddMinutes(1) : to.AddSeconds(1)) : null);
            default:
                return (null, null);
        }
    }
}

public sealed record DbFilter(string Column, DbFilterOp Op, string Value);

/// <summary>Kullanıcının seçtiği sütun → anlam eşlemesi; null alan "otomatik bul" demektir.</summary>
public sealed record DbColumnMapping
{
    public string? Time { get; init; }
    public string? Request { get; init; }
    public string? Response { get; init; }
    public string? Status { get; init; }
    public string? Operation { get; init; }
    public string? Endpoint { get; init; }
    public string? Duration { get; init; }
    public string? Id { get; init; }
    public string? Error { get; init; }
}

public sealed record DbQueryDefinition
{
    public const int DefaultRowCap = 5_000;
    public const int MaxRowCap = 100_000;

    public DbQueryMode Mode { get; init; } = DbQueryMode.Table;
    public string Schema { get; init; } = string.Empty;
    public string Table { get; init; } = string.Empty;
    public string? TimeColumn { get; init; }
    public DbTimeRange Range { get; init; } = new();
    public string? IdentifierColumn { get; init; }
    public string? IdentifierValue { get; init; }
    public IReadOnlyList<DbFilter> Filters { get; init; } = [];
    public string Sql { get; init; } = string.Empty;
    public DbColumnMapping Mapping { get; init; } = new();
    public int RowCap { get; init; } = DefaultRowCap;

    [JsonIgnore]
    public int EffectiveRowCap => Math.Clamp(RowCap, 1, MaxRowCap);
}

/// <summary>Adıyla kaydedilen sorgu. Aranan kimlik değeri (TCKN, GSM olabilir) diske yazılmaz.</summary>
public sealed record SavedDbQuery(string Name, string ProfileId, DbQueryDefinition Query)
{
    public static SavedDbQuery Create(string name, string profileId, DbQueryDefinition query) =>
        new(name.Trim(), profileId, query with { IdentifierValue = null });
}

/// <summary>Bir tablo için hatırlanan seçimler; tablo yeniden seçilince önerilir.</summary>
public sealed class DbTableMemory
{
    public string? TimeColumn { get; set; }
    public DbColumnMapping Mapping { get; set; } = new();

    /// <summary>Kimlik anahtarı (ör. "Session") → sütun adı.</summary>
    public Dictionary<string, string> IdentifierColumns { get; set; } = [];
}

/// <summary>Modun kendi ayar dosyasının içeriği.</summary>
public sealed class DatabaseSettings
{
    public List<DbConnectionProfile> Profiles { get; set; } = [];
    public List<SavedDbQuery> Queries { get; set; } = [];

    /// <summary>"profilId|şema.tablo" → son seçimler.</summary>
    public Dictionary<string, DbTableMemory> Tables { get; set; } = [];
    public string? LastProfileId { get; set; }

    /// <summary>profilId → son seçilen "şema.tablo".</summary>
    public Dictionary<string, string> LastTables { get; set; } = [];
}
