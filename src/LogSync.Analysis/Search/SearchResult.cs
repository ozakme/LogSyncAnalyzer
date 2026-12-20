using LogSync.Core.Models;

namespace LogSync.Analysis.Search;

/// <summary>Sonuçtaki bir satır.</summary>
public sealed record SearchRow
{
    /// <summary>Gösterilecek exchange. PairAware=false ise yalnızca koşulu sağlayan tarafları içerir.</summary>
    public required LogExchange Exchange { get; init; }

    /// <summary>Eşleştirme motorundan gelen özgün exchange (PairAware=true iken <see cref="Exchange"/> ile aynı).</summary>
    public required LogExchange Source { get; init; }

    /// <summary>Request tarafında eşleşen farklı anahtar kelime sayısı.</summary>
    public int RequestMatchCount { get; init; }

    public int ResponseMatchCount { get; init; }

    /// <summary>Herhangi bir tarafta eşleşen anahtar kelimeler (sorgudaki yazımıyla).</summary>
    public IReadOnlySet<string> MatchedKeywords { get; init; } = EmptyKeywords;

    /// <summary>Satırdaki taraflardan birinin zamanı bilinmiyor (zaman filtresi ona uygulanamadı).</summary>
    public bool TimeUnknown { get; init; }

    public bool IsMatch => MatchedKeywords.Count > 0;

    internal static readonly IReadOnlySet<string> EmptyKeywords = new HashSet<string>();
}

public sealed record SearchSummary
{
    /// <summary>Aramaya giren exchange sayısı.</summary>
    public int TotalExchanges { get; init; }

    /// <summary>Filtreleri (seviye, yön, dosya, tarih/saat, hariç tut) geçen exchange sayısı.</summary>
    public int FilteredExchanges { get; init; }

    /// <summary>En az bir anahtar kelimeyle eşleşen satır sayısı (anahtar kelime yoksa 0).</summary>
    public int MatchedRows { get; init; }

    public int ReturnedRows { get; init; }

    /// <summary>Dönen satırlardaki kayıt (taraf) sayısı, SourcePath'e göre.</summary>
    public IReadOnlyDictionary<string, int> EntriesPerFile { get; init; } = new Dictionary<string, int>();

    /// <summary>Dönen satırlardaki kayıt (taraf) sayısı, seviyeye göre.</summary>
    public IReadOnlyDictionary<LogLevel, int> EntriesPerLevel { get; init; } = new Dictionary<LogLevel, int>();

    /// <summary>Request + response içeren satırlar.</summary>
    public int CompletePairs { get; init; }

    /// <summary>Yalnızca request (cevapsız) satırlar.</summary>
    public int RequestOnly { get; init; }

    /// <summary>Yalnızca response (sahipsiz) satırlar.</summary>
    public int ResponseOnly { get; init; }

    /// <summary>Yönü olmayan tek kayıtlı satırlar.</summary>
    public int Singles { get; init; }

    public int TimeUnknownRows { get; init; }
}

public sealed record SearchResult(IReadOnlyList<SearchRow> Rows, SearchSummary Summary)
{
    public static SearchResult Empty { get; } = new([], new SearchSummary());
}
