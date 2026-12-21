using LogSync.Analysis.Search;
using LogSync.Core.Models;

namespace LogSync.Analysis.Insights;

public sealed record ErrorGroupOptions
{
    /// <summary>Hata başına gövdenin incelenecek ilk karakterleri; tür, açıklama ve yığın başta durur.</summary>
    public int BodyChars { get; init; } = 16 * 1024;
    public int HistogramBuckets { get; init; } = 24;
}

public sealed record OperationCount(string Name, int Count);

public sealed record ErrorGroup
{
    public required ErrorSignature Signature { get; init; }
    public string Title => Signature.Title;

    /// <summary>Gruptaki tüm kayıtlar, zaman sırasında (zamanı bilinmeyenler sonda).</summary>
    public required IReadOnlyList<long> EntryIds { get; init; }
    public int Count => EntryIds.Count;
    public DateTimeOffset? First { get; init; }
    public DateTimeOffset? Last { get; init; }
    public int Threads { get; init; }
    public int Sessions { get; init; }

    /// <summary>Kimlik türü (TCKN, GSM…) → farklı değer sayısı. Değerlerin kendisi tutulmaz.</summary>
    public IReadOnlyDictionary<string, int> Identifiers { get; init; } = new Dictionary<string, int>();

    /// <summary>Etkilenen operasyonlar, çoktan aza.</summary>
    public IReadOnlyList<OperationCount> Operations { get; init; } = [];

    /// <summary>Tüm grupların ortak zaman aralığındaki dağılım; zaman yoksa boş.</summary>
    public IReadOnlyList<int> Histogram { get; init; } = [];

    /// <summary>Gruba eşit aralıkla yayılmış en çok <paramref name="count"/> örnek; ilk ve son dahil.</summary>
    public IReadOnlyList<long> Samples(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (Count <= count) return EntryIds;
        if (count == 1) return [EntryIds[0]];
        return Enumerable.Range(0, count).Select(i => EntryIds[(int)((long)i * (Count - 1) / (count - 1))]).ToArray();
    }
}

public sealed record ErrorGroupResult(IReadOnlyList<ErrorGroup> Groups, int ErrorCount, DateTimeOffset? From, DateTimeOffset? To)
{
    public static ErrorGroupResult Empty { get; } = new([], 0, null, null);
}

/// <summary>Hataları değişken kısımları atılmış imzaya göre toplar.</summary>
public static class ErrorGrouper
{
    /// <param name="readBody">Birden çok thread'den çağrılır; eşzamanlı okumaya uygun olmalıdır.</param>
    /// <param name="progress">İncelenen hataların oranı (0–1).</param>
    public static ErrorGroupResult Group(IEnumerable<EntryRef> entries, Func<LogEntry, string> readBody,
        ErrorGroupOptions? options = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(readBody);
        options ??= new ErrorGroupOptions();
        cancellationToken.ThrowIfCancellationRequested();

        var errors = CollectErrors(entries, cancellationToken);
        if (errors.Length == 0) return ErrorGroupResult.Empty;

        var signatures = new ErrorSignature[errors.Length];
        int done = 0;
        Parallel.For(0, errors.Length, new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 4),
        }, i =>
        {
            var body = readBody(errors[i].Entry);
            if (body.Length > options.BodyChars) body = body[..options.BodyChars];
            signatures[i] = ErrorSignature.Of(errors[i].Entry, errors[i].Exchange, body);
            int n = Interlocked.Increment(ref done);
            if (n % 256 == 0) progress?.Report(n / (double)errors.Length);
        });

        DateTimeOffset? from = errors[0].Entry.Timestamp, to = null;
        var groups = new Dictionary<ErrorSignature, Builder>();
        for (int i = 0; i < errors.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (errors[i].Entry.Timestamp is { } t) to = t;
            if (!groups.TryGetValue(signatures[i], out var builder)) groups[signatures[i]] = builder = new Builder();
            builder.Add(errors[i]);
        }

        var result = new List<ErrorGroup>(groups.Count);
        foreach (var (signature, builder) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(builder.Build(signature, from, to, options.HistogramBuckets));
        }
        return new ErrorGroupResult(result.OrderByDescending(g => g.Count).ToArray(), errors.Length, from, to);
    }

    /// <summary>Error/Fatal kayıtlar ve hata dönen cevaplar (seviyesi yalnız uyarı olan 4xx dahil).</summary>
    public static bool IsError(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Level >= LogLevel.Error) return true;
        if (entry.Direction != LogDirection.Response || entry.StatusCode is not { } raw) return false;
        var status = raw.AsSpan().Trim();
        int digits = 0;
        while (digits < status.Length && char.IsAsciiDigit(status[digits])) digits++;
        if (digits > 0) return digits == 3 && status[0] is '4' or '5';
        return status.Equals("fail", StringComparison.OrdinalIgnoreCase) || status.Equals("fault", StringComparison.OrdinalIgnoreCase)
            || status.Equals("error", StringComparison.OrdinalIgnoreCase);
    }

    private static EntryRef[] CollectErrors(IEnumerable<EntryRef> entries, CancellationToken ct)
    {
        var errors = new List<EntryRef>();
        var failedResponses = new HashSet<long>();
        int seen = 0;
        foreach (var item in entries)
        {
            if ((++seen & 4095) == 0) ct.ThrowIfCancellationRequested();
            if (!IsError(item.Entry)) continue;
            errors.Add(item);
            if (item.Entry.Direction == LogDirection.Response) failedResponses.Add(item.Entry.Id);
        }
        // Aynı çağrının hem isteği hem cevabı hatalıysa tek hata sayılır; açıklama cevaptadır.
        return errors
            .Where(x => !(x.Exchange.IsComplete && x.Exchange.Request!.Id == x.Entry.Id && failedResponses.Contains(x.Exchange.Response!.Id)))
            .OrderBy(x => x.Entry.Timestamp is null)
            .ThenBy(x => x.Entry.Timestamp)
            .ThenBy(x => x.Entry.Id)
            .ToArray();
    }

    private sealed class Builder
    {
        private readonly List<long> _ids = [];
        private readonly List<DateTimeOffset> _times = [];
        private readonly HashSet<(string, string)> _threads = [];
        private readonly HashSet<string> _sessions = [];
        private readonly Dictionary<string, HashSet<string>> _identifiers = [];
        private readonly Dictionary<string, int> _operations = [];

        public void Add(EntryRef item)
        {
            var e = item.Entry;
            _ids.Add(e.Id);
            if (e.Timestamp is { } t) _times.Add(t);
            if (!string.IsNullOrWhiteSpace(e.ThreadId)) _threads.Add((e.SourcePath, e.ThreadId));
            AddIdentifiers(e);
            // TCKN/GSM çoğu zaman yalnız istekte geçer.
            if (item.Exchange.PartnerOf(e) is { } partner) AddIdentifiers(partner);
            if (SlowCalls.OperationOf(item.Exchange) is { } operation)
                _operations[operation] = _operations.GetValueOrDefault(operation) + 1;
        }

        private void AddIdentifiers(LogEntry e)
        {
            foreach (var (key, values) in e.Identifiers)
            {
                if (key.Contains("session", StringComparison.OrdinalIgnoreCase))
                {
                    _sessions.UnionWith(values);
                    continue;
                }
                if (!_identifiers.TryGetValue(key, out var set)) _identifiers[key] = set = [];
                set.UnionWith(values);
            }
        }

        public ErrorGroup Build(ErrorSignature signature, DateTimeOffset? from, DateTimeOffset? to, int buckets) => new()
        {
            Signature = signature,
            EntryIds = _ids,
            First = _times.Count > 0 ? _times[0] : null,
            Last = _times.Count > 0 ? _times[^1] : null,
            Threads = _threads.Count,
            Sessions = _sessions.Count,
            Identifiers = _identifiers.Where(x => x.Value.Count > 0).ToDictionary(x => x.Key, x => x.Value.Count),
            Operations = _operations.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => new OperationCount(x.Key, x.Value)).ToArray(),
            Histogram = Histogram(from, to, buckets),
        };

        private int[] Histogram(DateTimeOffset? from, DateTimeOffset? to, int buckets)
        {
            if (_times.Count == 0 || from is not { } start || to is not { } end || buckets < 1) return [];
            var counts = new int[buckets];
            double span = (end - start).Ticks;
            foreach (var t in _times)
                counts[span <= 0 ? 0 : Math.Min(buckets - 1, (int)((t - start).Ticks / span * buckets))]++;
            return counts;
        }
    }
}
