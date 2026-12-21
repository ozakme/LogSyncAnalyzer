using LogSync.Core.Models;

namespace LogSync.Analysis.Search;

/// <summary>Bir kayıt ve içinde bulunduğu exchange.</summary>
public readonly record struct EntryRef(LogEntry Entry, LogExchange Exchange);

/// <summary>Tüm kayıtların düz, sıralı listesi: zaman (bilinmeyenler sonda) → dosya → Sequence. Her eşleştirmeden sonra bir kez kurulur.</summary>
public sealed class EntryIndex
{
    public static EntryIndex Empty { get; } = new([]);

    public IReadOnlyList<EntryRef> Items { get; }

    private EntryIndex(EntryRef[] items) => Items = items;

    public static EntryIndex Build(IReadOnlyList<LogExchange> exchanges)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        var items = new List<EntryRef>(exchanges.Count * 2);
        foreach (var ex in exchanges)
        {
            if (ex.Request is { } req) items.Add(new EntryRef(req, ex));
            if (ex.Response is { } resp) items.Add(new EntryRef(resp, ex));
        }
        var array = items.ToArray();
        Array.Sort(array, static (x, y) => Compare(x.Entry, y.Entry));
        return new EntryIndex(array);
    }

    private static int Compare(LogEntry x, LogEntry y)
    {
        if (x.Timestamp.HasValue != y.Timestamp.HasValue) return x.Timestamp.HasValue ? -1 : 1;
        int c = x.Timestamp.HasValue ? x.Timestamp.Value.CompareTo(y.Timestamp!.Value) : 0;
        if (c != 0) return c;
        c = string.CompareOrdinal(x.SourcePath, y.SourcePath);
        if (c != 0) return c;
        c = x.Sequence.CompareTo(y.Sequence);
        return c != 0 ? c : x.Id.CompareTo(y.Id);
    }
}

/// <summary>Düz listedeki bir satır.</summary>
public sealed record EntryRow
{
    public required LogEntry Entry { get; init; }

    /// <summary>Arka plandaki eşleştirme; ekranda ancak kullanıcı isteyince gösterilir.</summary>
    public required LogExchange Exchange { get; init; }

    public IReadOnlySet<string> MatchedKeywords { get; init; } = SearchRow.EmptyKeywords;

    /// <summary>Anahtar kelime bu kayıtta değil, yalnızca eşinde geçiyor.</summary>
    public bool IsPartner { get; init; }

    public bool IsMatch => MatchedKeywords.Count > 0;
    public LogEntry? Partner => Exchange.PartnerOf(Entry);
}

public sealed record EntrySearchResult(IReadOnlyList<EntryRow> Rows)
{
    public static EntrySearchResult Empty { get; } = new([]);

    /// <summary>Satırlarda en az bir tarafı bulunan tam çiftler.</summary>
    public int CompletePairs { get; private init; }
    public int RequestOnly { get; private init; }
    public int ResponseOnly { get; private init; }
    public int TimeUnknownRows { get; private init; }
    public int ErrorRows { get; private init; }

    /// <summary>Kendisi eşleşen satırlar (eşi üzerinden gelenler hariç).</summary>
    public int MatchedRows { get; private init; }

    internal static EntrySearchResult Create(EntryRow?[] rows)
    {
        var list = new List<EntryRow>();
        var pairs = new HashSet<long>();
        int requestOnly = 0, responseOnly = 0, timeUnknown = 0, matched = 0, errors = 0;
        foreach (var row in rows)
        {
            if (row is null) continue;
            list.Add(row);
            if (row.IsMatch && !row.IsPartner) matched++;
            if (row.Entry.Timestamp is null) timeUnknown++;
            if (row.Entry.Level >= LogLevel.Error) errors++;
            if (row.Exchange.IsComplete) pairs.Add(row.Exchange.Request!.Id);
            else if (row.Entry.Direction == LogDirection.Request) requestOnly++;
            else if (row.Entry.Direction == LogDirection.Response) responseOnly++;
        }
        return new EntrySearchResult(list)
        {
            CompletePairs = pairs.Count,
            RequestOnly = requestOnly,
            ResponseOnly = responseOnly,
            TimeUnknownRows = timeUnknown,
            MatchedRows = matched,
            ErrorRows = errors
        };
    }
}
