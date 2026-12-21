using System.Collections.Concurrent;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;

namespace LogSync.Analysis.Search;

public interface ISearchEngine
{
    /// <summary>
    /// Exchange listesini sorguya göre filtreler. Satırlar giriş sırasını korur
    /// (eşleştirme çıktısı zaten StartTime → dosya → Sequence sıralıdır).
    /// <paramref name="repository"/> null ise gövde araması bellekteki <see cref="LogEntry.Body"/> üzerinde yapılır;
    /// doluysa gövde araması yalnızca depodan yapılır (anahtar kelime başına bir <c>FindIdsContaining</c>).
    /// </summary>
    SearchResult Search(IReadOnlyList<LogExchange> exchanges, ILogRepository? repository, SearchQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Düz liste araması: her kayıt ayrı satırdır. Seviye/yön/dosya/zaman filtreleri satırın kendisine uygulanır.
    /// <see cref="SearchQuery.PairAware"/> açıksa eşi eşleşen kayıt da <see cref="EntryRow.IsPartner"/> olarak gelir
    /// ve hariç tutma iki tarafa birden bakar.
    /// </summary>
    EntrySearchResult SearchEntries(EntryIndex index, ILogRepository? repository, SearchQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>"İlgilileri bul": iki taraftaki tüm kimlik değerleri (tekrarsız, standart anahtarlar önce).</summary>
    IReadOnlyList<string> FindRelatedKeywords(LogExchange exchange);
}

public sealed class SearchEngine : ISearchEngine
{
    private const int ParallelThreshold = 20_000;

    private static readonly string[] PreferredIdentifierOrder =
    [
        IdentifierKeys.Tckn, IdentifierKeys.Gsm, IdentifierKeys.Xdsl,
        IdentifierKeys.TransactionId, IdentifierKeys.Guid, IdentifierKeys.ActivityId
    ];

    public SearchResult Search(IReadOnlyList<LogExchange> exchanges, ILogRepository? repository, SearchQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        ArgumentNullException.ThrowIfNull(query);

        var ctx = new Context(query, repository, cancellationToken);
        int n = exchanges.Count;
        var rows = new SearchRow?[n];
        var passedFilter = new bool[n];

        if (n < ParallelThreshold)
        {
            for (int i = 0; i < n; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows[i] = Evaluate(exchanges[i], ctx, out passedFilter[i]);
            }
        }
        else
        {
            Parallel.ForEach(Partitioner.Create(0, n),
                new ParallelOptions { CancellationToken = cancellationToken },
                range =>
                {
                    for (int i = range.Item1; i < range.Item2; i++)
                    {
                        if ((i & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                        rows[i] = Evaluate(exchanges[i], ctx, out passedFilter[i]);
                    }
                });
        }

        cancellationToken.ThrowIfCancellationRequested();
        return BuildResult(rows, passedFilter);
    }

    public EntrySearchResult SearchEntries(EntryIndex index, ILogRepository? repository, SearchQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(query);

        var ctx = new Context(query, repository, cancellationToken);
        var items = index.Items;
        var rows = new EntryRow?[items.Count];
        Parallel.ForEach(Partitioner.Create(0, Math.Max(1, items.Count)),
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = items.Count < ParallelThreshold ? 1 : -1 },
            range =>
            {
                for (int i = range.Item1; i < range.Item2 && i < items.Count; i++)
                {
                    if ((i & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    rows[i] = EvaluateEntry(items[i], ctx);
                }
            });

        cancellationToken.ThrowIfCancellationRequested();
        return EntrySearchResult.Create(rows);
    }

    private static EntryRow? EvaluateEntry(EntryRef item, Context ctx)
    {
        var (entry, exchange) = item;
        if (!ctx.PassesFilters(entry) || !ctx.PassesSource(entry, exchange) || ctx.IsExcluded(entry)) return null;
        var partner = ctx.Query.PairAware ? exchange.PartnerOf(entry) : null;
        if (partner is not null && ctx.IsExcluded(partner)) return null;

        var own = ctx.Match(entry);
        var viaPartner = own is null ? ctx.Match(partner) : null;
        if (ctx.HasKeywords && own is null && viaPartner is null && ctx.Query.OnlyMatches) return null;

        return new EntryRow
        {
            Entry = entry,
            Exchange = exchange,
            MatchedKeywords = own is not null || viaPartner is not null ? ctx.KeywordSet(own, viaPartner) : SearchRow.EmptyKeywords,
            IsPartner = viaPartner is not null
        };
    }

    public IReadOnlyList<string> FindRelatedKeywords(LogExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void AddKey(string key)
        {
            foreach (var side in Sides(exchange))
            {
                if (!side.Identifiers.TryGetValue(key, out var values)) continue;
                foreach (var v in values)
                    if (!string.IsNullOrWhiteSpace(v) && seen.Add(v.Trim())) result.Add(v.Trim());
            }
        }

        foreach (var key in PreferredIdentifierOrder) AddKey(key);
        var otherKeys = Sides(exchange).SelectMany(s => s.Identifiers.Keys)
            .Where(k => !PreferredIdentifierOrder.Contains(k, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        foreach (var key in otherKeys) AddKey(key);
        return result;
    }

    private static IEnumerable<LogEntry> Sides(LogExchange exchange)
    {
        if (exchange.Request is { } req) yield return req;
        if (exchange.Response is { } resp) yield return resp;
    }

    private static SearchRow? Evaluate(LogExchange exchange, Context ctx, out bool passedFilter)
    {
        var req = exchange.Request;
        var resp = exchange.Response;
        passedFilter = false;
        if (req is null && resp is null) return null;

        bool reqFilter = req is not null && ctx.PassesFilters(req);
        bool respFilter = resp is not null && ctx.PassesFilters(resp);

        if (ctx.Query.PairAware)
        {
            if (!reqFilter && !respFilter) return null;
            if ((req is not null && ctx.IsExcluded(req)) || (resp is not null && ctx.IsExcluded(resp))) return null;
            passedFilter = true;

            var reqMatches = ctx.Match(req);
            var respMatches = ctx.Match(resp);
            bool any = reqMatches is not null || respMatches is not null;
            if (ctx.HasKeywords && !any && ctx.Query.OnlyMatches) return null;

            return new SearchRow
            {
                Exchange = exchange,
                Source = exchange,
                RequestMatchCount = reqMatches?.Count ?? 0,
                ResponseMatchCount = respMatches?.Count ?? 0,
                MatchedKeywords = any ? ctx.KeywordSet(reqMatches, respMatches) : SearchRow.EmptyKeywords,
                TimeUnknown = (req is not null && req.Timestamp is null) || (resp is not null && resp.Timestamp is null)
            };
        }

        // PairAware=false: her taraf kendi başına değerlendirilir.
        reqFilter = reqFilter && !ctx.IsExcluded(req!);
        respFilter = respFilter && !ctx.IsExcluded(resp!);
        if (!reqFilter && !respFilter) return null;
        passedFilter = true;

        var rm = reqFilter ? ctx.Match(req) : null;
        var sm = respFilter ? ctx.Match(resp) : null;
        bool keepReq = reqFilter && (!ctx.HasKeywords || rm is not null || !ctx.Query.OnlyMatches);
        bool keepResp = respFilter && (!ctx.HasKeywords || sm is not null || !ctx.Query.OnlyMatches);
        if (!keepReq && !keepResp) return null;

        var shown = keepReq && keepResp
            ? exchange
            : exchange with { Request = keepReq ? req : null, Response = keepResp ? resp : null };
        if (!keepReq) rm = null;
        if (!keepResp) sm = null;

        return new SearchRow
        {
            Exchange = shown,
            Source = exchange,
            RequestMatchCount = rm?.Count ?? 0,
            ResponseMatchCount = sm?.Count ?? 0,
            MatchedKeywords = rm is not null || sm is not null ? ctx.KeywordSet(rm, sm) : SearchRow.EmptyKeywords,
            TimeUnknown = (keepReq && req!.Timestamp is null) || (keepResp && resp!.Timestamp is null)
        };
    }

    private static SearchResult BuildResult(SearchRow?[] rows, bool[] passedFilter)
    {
        var list = new List<SearchRow>();
        var perFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var perLevel = new Dictionary<LogLevel, int>();
        int filtered = 0, matched = 0, complete = 0, requestOnly = 0, responseOnly = 0, singles = 0, timeUnknown = 0;

        for (int i = 0; i < rows.Length; i++)
        {
            if (passedFilter[i]) filtered++;
            if (rows[i] is not { } row) continue;
            list.Add(row);
            if (row.IsMatch) matched++;
            if (row.TimeUnknown) timeUnknown++;

            var ex = row.Exchange;
            if (ex.IsComplete) complete++;
            else if (ex.Primary.Direction == LogDirection.Request) requestOnly++;
            else if (ex.Primary.Direction == LogDirection.Response) responseOnly++;
            else singles++;

            foreach (var side in Sides(ex))
            {
                perFile[side.SourcePath] = perFile.GetValueOrDefault(side.SourcePath) + 1;
                perLevel[side.Level] = perLevel.GetValueOrDefault(side.Level) + 1;
            }
        }

        return new SearchResult(list, new SearchSummary
        {
            TotalExchanges = rows.Length,
            FilteredExchanges = filtered,
            MatchedRows = matched,
            ReturnedRows = list.Count,
            EntriesPerFile = perFile,
            EntriesPerLevel = perLevel,
            CompletePairs = complete,
            RequestOnly = requestOnly,
            ResponseOnly = responseOnly,
            Singles = singles,
            TimeUnknownRows = timeUnknown
        });
    }

    private sealed record Term(string Original, string Folded, string? IdentifierForm, IReadOnlySet<long>? BodyIds);

    /// <summary>Sorgu başına bir kez hazırlanan, thread'ler arasında paylaşılan salt okunur durum.</summary>
    private sealed class Context
    {
        private readonly Term[] _keywords;
        private readonly Term[] _excludes;
        private readonly bool _useRepository;
        private readonly HashSet<string>? _files;
        private readonly long _timeToTicks;

        public SearchQuery Query { get; }
        public bool HasKeywords => _keywords.Length > 0;

        public Context(SearchQuery query, ILogRepository? repository, CancellationToken ct)
        {
            Query = query;
            _useRepository = repository is not null;
            _keywords = PrepareTerms(query.Keywords, repository, ct);
            _excludes = PrepareTerms(query.Excludes, repository, ct);
            _files = query.Files is { Count: > 0 } f ? new HashSet<string>(f, StringComparer.OrdinalIgnoreCase) : null;

            // Saniye hassasiyetli bitiş saati o saniyenin tamamını kapsar (23:59:59 → 23:59:59.9999999).
            if (query.TimeTo is { } to)
                _timeToTicks = to.Ticks % TimeSpan.TicksPerSecond == 0 ? to.Ticks + TimeSpan.TicksPerSecond - 1 : to.Ticks;
        }

        private static Term[] PrepareTerms(IReadOnlyList<string>? raw, ILogRepository? repository, CancellationToken ct)
        {
            if (raw is null || raw.Count == 0) return [];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var terms = new List<Term>();
            foreach (var r in raw)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                var original = r.Trim();
                var folded = TextMatch.FoldNeedle(original);
                if (!seen.Add(folded)) continue;
                var bodyIds = repository?.FindIdsContaining(original, ct);
                terms.Add(new Term(original, folded, NormalizeGsm(original), bodyIds));
            }
            return [.. terms];
        }

        /// <summary>05XX…, 905XX…, +905XX… biçimindeki aramayı kimliklerdeki 5XXXXXXXXX biçimine çevirir.</summary>
        private static string? NormalizeGsm(string keyword)
        {
            var digits = keyword.Replace(" ", "", StringComparison.Ordinal).TrimStart('+');
            if (!digits.All(char.IsAsciiDigit)) return null;
            if (digits.Length == 12 && digits.StartsWith("905", StringComparison.Ordinal)) digits = digits[2..];
            else if (digits.Length == 11 && digits.StartsWith("05", StringComparison.Ordinal)) digits = digits[1..];
            else return null;
            return digits;
        }

        public bool PassesFilters(LogEntry e)
        {
            var q = Query;
            if (q.Levels is { Count: > 0 } levels && !levels.Contains(e.Level)) return false;
            if (q.Directions is { Count: > 0 } dirs && !dirs.Contains(e.Direction)) return false;
            if (_files is not null && !_files.Contains(e.SourcePath)) return false;

            if (q.Thread is { } thread && !(e.ThreadId == thread.ThreadId
                                            && string.Equals(e.SourcePath, thread.SourcePath, StringComparison.OrdinalIgnoreCase))) return false;
            if (q.Identifier is { } id && !(e.Identifiers.TryGetValue(id.Key, out var values) && values.Contains(id.Value))) return false;
            if (e.Timestamp < q.InstantFrom || e.Timestamp > q.InstantTo) return false;

            // Zamanı bilinmeyen kayıt zaman filtresiyle elenmez (satırda TimeUnknown işaretlenir).
            if (e.Timestamp is not { } ts || !q.HasTimeFilter) return true;

            var wall = ts.DateTime;
            var date = DateOnly.FromDateTime(wall);
            if (q.DateFrom is { } df && date < df) return false;
            if (q.DateTo is { } dt && date > dt) return false;

            long t = wall.TimeOfDay.Ticks;
            bool hasFrom = q.TimeFrom.HasValue, hasTo = q.TimeTo.HasValue;
            long from = q.TimeFrom?.Ticks ?? 0;
            if (hasFrom && hasTo)
                return from <= _timeToTicks
                    ? t >= from && t <= _timeToTicks
                    : t >= from || t <= _timeToTicks; // gece yarısını aşan aralık
            if (hasFrom) return t >= from;
            if (hasTo) return t <= _timeToTicks;
            return true;
        }

        public bool PassesSource(LogEntry e, LogExchange exchange)
        {
            if (Query.OnlySource is null && Query.HiddenSources is not { Count: > 0 }) return true;
            var source = EntrySource.Of(e, exchange);
            if (Query.OnlySource is { } only) return source == only;
            return source is null || !Query.HiddenSources!.Contains(source);
        }

        public bool IsExcluded(LogEntry e)
        {
            foreach (var term in _excludes)
                if (Matches(e, term)) return true;
            return false;
        }

        /// <summary>Eşleşen anahtar kelime indeksleri; hiç yoksa null (gereksiz ayırma yapılmaz).</summary>
        public List<int>? Match(LogEntry? e)
        {
            if (e is null || _keywords.Length == 0) return null;
            List<int>? hits = null;
            for (int k = 0; k < _keywords.Length; k++)
                if (Matches(e, _keywords[k])) (hits ??= []).Add(k);
            return hits;
        }

        public IReadOnlySet<string> KeywordSet(List<int>? a, List<int>? b)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (a is not null) foreach (int k in a) set.Add(_keywords[k].Original);
            if (b is not null) foreach (int k in b) set.Add(_keywords[k].Original);
            return set;
        }

        private bool Matches(LogEntry e, Term term)
        {
            foreach (var values in e.Identifiers.Values)
            {
                foreach (var v in values)
                {
                    if (TextMatch.Contains(v, term.Folded)) return true;
                    if (term.IdentifierForm is { } gsm && v.Contains(gsm, StringComparison.Ordinal)) return true;
                }
            }

            if (TextMatch.Contains(e.Summary, term.Folded) ||
                TextMatch.Contains(e.Endpoint, term.Folded) ||
                TextMatch.Contains(e.Operation, term.Folded) ||
                TextMatch.Contains(e.Tag, term.Folded) ||
                TextMatch.Contains(e.StatusCode, term.Folded))
                return true;

            return _useRepository
                ? term.BodyIds!.Contains(e.Id)
                : TextMatch.Contains(e.Body, term.Folded);
        }
    }
}
