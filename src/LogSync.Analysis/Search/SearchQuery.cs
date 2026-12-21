using LogSync.Core.Models;

namespace LogSync.Analysis.Search;

/// <summary>
/// Arama ve filtre ölçütleri. Boş/null küme = o filtre kapalı.
/// Saat aralığı kaydın kendi saat dilimindeki duvar saatine (logda yazan saat) uygulanır;
/// <see cref="TimeFrom"/> &gt; <see cref="TimeTo"/> ise gece yarısını aşan aralık kabul edilir.
/// Tarih aralığı da aynı duvar saatinin tarihine uygulanır; iki uç dahildir.
/// </summary>
public sealed record SearchQuery
{
    /// <summary>VEYA ile bağlı anahtar kelimeler; boşsa tüm filtrelenmiş exchange'ler döner.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>Herhangi biri bir tarafın alanlarında ya da gövdesinde geçerse exchange elenir.</summary>
    public IReadOnlyList<string> Excludes { get; init; } = [];

    public IReadOnlySet<LogLevel>? Levels { get; init; }
    public IReadOnlySet<LogDirection>? Directions { get; init; }

    /// <summary>SourcePath (tam yol) kümesi; büyük/küçük harf duyarsız karşılaştırılır.</summary>
    public IReadOnlySet<string>? Files { get; init; }

    public TimeOnly? TimeFrom { get; init; }
    public TimeOnly? TimeTo { get; init; }
    public DateOnly? DateFrom { get; init; }
    public DateOnly? DateTo { get; init; }

    /// <summary>Listelenmeyecek kaynaklar (<see cref="EntrySource"/>). Yalnız düz liste aramasında uygulanır.</summary>
    public IReadOnlySet<string>? HiddenSources { get; init; }

    /// <summary>Doluysa yalnız bu kaynak listelenir. Yalnız düz liste aramasında uygulanır.</summary>
    public string? OnlySource { get; init; }

    /// <summary>Doluysa yalnız bu dosyadaki bu thread.</summary>
    public (string SourcePath, string ThreadId)? Thread { get; init; }

    /// <summary>Doluysa yalnız bu kimlik değerini taşıyan kayıtlar (ör. Session).</summary>
    public (string Key, string Value)? Identifier { get; init; }

    /// <summary>Kesin zaman aralığı (çizelgeden seçilir); iki uç dahildir.</summary>
    public DateTimeOffset? InstantFrom { get; init; }
    public DateTimeOffset? InstantTo { get; init; }

    /// <summary>false ise anahtar kelimeyle eşleşmeyen (ama filtreleri geçen) exchange'ler de 0 eşleşmeyle döner.</summary>
    public bool OnlyMatches { get; init; } = true;

    /// <summary>
    /// true (varsayılan): birim exchange'tir; bir taraf eşleşirse iki taraf birlikte döner.
    /// false: her taraf bağımsız değerlendirilir; satırda yalnızca koşulları sağlayan taraflar bulunur.
    /// </summary>
    public bool PairAware { get; init; } = true;

    public bool HasTimeFilter => TimeFrom.HasValue || TimeTo.HasValue || DateFrom.HasValue || DateTo.HasValue;
}
