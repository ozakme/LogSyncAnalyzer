using LogSync.Core.Models;

namespace LogSync.Analysis.Pairing;

/// <summary>
/// Sözleşmedeki 5 kuralı öncelik sırasıyla uygular; her kural yalnızca öncekilerin eşleyemediği
/// kayıtlara bakar:
/// 1. SameRecord (RecordKey, dosyalar arası) 2. MessageIdRelatesTo (dosyalar arası)
/// 3. ThreadAndOperation 4. UrlOrder 5. BlockOrder (3-5 aynı dosya içinde).
/// </summary>
public sealed class PairingEngine : IPairingEngine
{
    private readonly PairingOptions _options;

    public PairingEngine() : this(PairingOptions.Default) { }

    public PairingEngine(PairingOptions options) => _options = options;

    private static readonly IReadOnlyDictionary<long, long> NoLinks = new Dictionary<long, long>();

    public IReadOnlyList<LogExchange> Pair(IEnumerable<LogEntry> entries, CancellationToken cancellationToken = default) =>
        Pair(entries, NoLinks, cancellationToken);

    public IReadOnlyList<LogExchange> Pair(IEnumerable<LogEntry> entries, IReadOnlyDictionary<long, long> manualLinks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var state = new PairingState(entries.ToArray(), cancellationToken);

        state.Order();
        PairManually(state, manualLinks);
        PairBySameRecord(state);
        PairByMessageId(state);
        PairByThreadAndOperation(state);
        PairByUrlOrder(state);
        PairByBlockOrder(state);

        return state.BuildResult();
    }

    private static void PairManually(PairingState s, IReadOnlyDictionary<long, long> links)
    {
        if (links.Count == 0) return;
        var wanted = links.Keys.Concat(links.Values).ToHashSet();
        var index = new Dictionary<long, int>();
        for (int i = 0; i < s.Items.Length; i++)
            if (wanted.Contains(s.Items[i].Id)) index[s.Items[i].Id] = i;

        foreach (var (requestId, responseId) in links)
        {
            if (!index.TryGetValue(requestId, out int req) || !index.TryGetValue(responseId, out int resp)) continue;
            if (s.IsPaired(req) || s.IsPaired(resp)) continue;
            if (s.Items[req].Direction != LogDirection.Request || s.Items[resp].Direction != LogDirection.Response) continue;
            s.Link(req, resp, PairingMethod.Manual);
        }
    }

    /// <summary>Kural 1: aynı RecordKey'i taşıyan request ve response (DB export satırı, Charles bloğu).</summary>
    private static void PairBySameRecord(PairingState s)
    {
        var groups = new Dictionary<string, (List<int> Requests, List<int> Responses)>(StringComparer.Ordinal);
        foreach (int i in s.Sorted)
        {
            var e = s.Items[i];
            if (s.IsPaired(i) || e.Direction == LogDirection.None || string.IsNullOrEmpty(e.RecordKey)) continue;
            if (!groups.TryGetValue(e.RecordKey, out var g))
                groups[e.RecordKey] = g = ([], []);
            (e.Direction == LogDirection.Request ? g.Requests : g.Responses).Add(i);
        }

        foreach (var (requests, responses) in groups.Values)
        {
            s.Token.ThrowIfCancellationRequested();
            int n = Math.Min(requests.Count, responses.Count);
            for (int k = 0; k < n; k++)
                s.Link(requests[k], responses[k], PairingMethod.SameRecord);
        }
    }

    /// <summary>Kural 2: response.RelatesTo == request.MessageId (WS-Addressing).</summary>
    private static void PairByMessageId(PairingState s)
    {
        var pending = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (int i in s.Sorted)
        {
            var e = s.Items[i];
            if (s.IsPaired(i) || e.Direction != LogDirection.Request || string.IsNullOrWhiteSpace(e.MessageId)) continue;
            var key = e.MessageId.Trim();
            if (!pending.TryGetValue(key, out var q))
                pending[key] = q = new Queue<int>();
            q.Enqueue(i);
        }
        if (pending.Count == 0) return;

        foreach (int i in s.Sorted)
        {
            var e = s.Items[i];
            if (s.IsPaired(i) || e.Direction != LogDirection.Response || string.IsNullOrWhiteSpace(e.RelatesTo)) continue;
            if (pending.TryGetValue(e.RelatesTo.Trim(), out var q) && q.TryDequeue(out int req))
                s.Link(req, i, PairingMethod.MessageIdRelatesTo);
        }
    }

    /// <summary>Kural 3: aynı dosya + aynı ThreadId + uyumlu operasyon adı; FIFO, en çok MaxResponseDelay.</summary>
    private void PairByThreadAndOperation(PairingState s)
    {
        var groups = new Dictionary<(string File, string Thread, string Op), List<int>>();
        foreach (int i in s.Sorted)
        {
            var e = s.Items[i];
            if (s.IsPaired(i) || string.IsNullOrWhiteSpace(e.ThreadId)) continue;
            if (e.Direction == LogDirection.None) continue;
            // Operasyon adı olmayan kayıtlar (svclog REST ReceiveRequest/SendReply) aynı thread'de kendi aralarında FIFO eşleşir.
            var op = string.IsNullOrWhiteSpace(e.Operation)
                ? "\0"
                : OperationNameMatcher.Normalize(e.Operation, e.Direction);
            if (op is null) continue;
            var key = (e.SourcePath, e.ThreadId.Trim(), op);
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = [];
            list.Add(i);
        }

        foreach (var list in groups.Values)
            PairFifo(s, list, PairingMethod.ThreadAndOperation);
    }

    /// <summary>
    /// Kural 4: aynı dosya + aynı Endpoint (büyük/küçük harf duyarsız); FIFO, en çok MaxResponseDelay.
    /// Operasyon adı olan kayıtlar yalnızca uyumlu adlı kayıtlarla eşleşir (svclog'da thread değişse de
    /// aynı endpoint + uyumlu operasyon yakalanır; OkHttp gibi adı olmayanlar yalnızca endpoint'e bakar).
    /// </summary>
    private void PairByUrlOrder(PairingState s)
    {
        var groups = new Dictionary<(string File, string Endpoint, string Op), List<int>>(EndpointKeyComparer.Instance);
        foreach (int i in s.Sorted)
        {
            var e = s.Items[i];
            if (s.IsPaired(i) || e.Direction == LogDirection.None || string.IsNullOrWhiteSpace(e.Endpoint)) continue;
            var key = (e.SourcePath, e.Endpoint.Trim(), OperationNameMatcher.Normalize(e.Operation, e.Direction) ?? string.Empty);
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = [];
            list.Add(i);
        }

        foreach (var list in groups.Values)
            PairFifo(s, list, PairingMethod.UrlOrder);
    }

    /// <summary>
    /// Kural 5: aynı dosyada Sequence'i tam olarak bir fazla olan response. Çelişen ipucu varsa eşlenmez:
    /// iki tarafta da ThreadId var ve farklı, ya da iki tarafta da operasyon adı var ve uyumsuz,
    /// ya da iki zaman da biliniyor ve response önce / MaxResponseDelay'den geç.
    /// </summary>
    private void PairByBlockOrder(PairingState s)
    {
        // Sorted dosya + Sequence sırasında: ardışık iki eleman aynı dosyada ve Sequence farkı 1 ise adaydır.
        var sorted = s.Sorted;
        for (int k = 0; k + 1 < sorted.Length; k++)
        {
            int a = sorted[k], b = sorted[k + 1];
            if (s.IsPaired(a) || s.IsPaired(b)) continue;
            var req = s.Items[a];
            var resp = s.Items[b];
            if (req.Direction != LogDirection.Request || resp.Direction != LogDirection.Response) continue;
            if (req.Sequence + 1 != resp.Sequence || !string.Equals(req.SourcePath, resp.SourcePath, StringComparison.Ordinal)) continue;
            if (req.Timestamp is { } t0 && resp.Timestamp is { } t1 && (t1 < t0 || t1 - t0 > _options.MaxResponseDelay)) continue;
            if (!string.IsNullOrWhiteSpace(req.ThreadId) && !string.IsNullOrWhiteSpace(resp.ThreadId) &&
                !string.Equals(req.ThreadId.Trim(), resp.ThreadId.Trim(), StringComparison.Ordinal)) continue;
            if (!string.IsNullOrWhiteSpace(req.Operation) && !string.IsNullOrWhiteSpace(resp.Operation) &&
                !OperationNameMatcher.AreCompatible(req.Operation, resp.Operation)) continue;
            s.Link(a, b, PairingMethod.BlockOrder);
            k++;
        }
    }

    /// <summary>
    /// Grup dosya sırasında (Sequence) gezilir; request'ler kuyruğa girer, response en eski bekleyen
    /// request'i alır. Süresi geçmiş request'ler kuyruktan düşer (sonraki response'lar daha geç gelir).
    /// Zamanı bilinmeyen kayıtlarda yalnızca Sequence sırası esas alınır.
    /// </summary>
    private void PairFifo(PairingState s, List<int> group, PairingMethod method)
    {
        s.Token.ThrowIfCancellationRequested();
        if (group.Count < 2) return;

        var maxDelay = _options.MaxResponseDelay;
        var queue = new Queue<int>();
        foreach (int i in group)
        {
            var e = s.Items[i];
            if (e.Direction == LogDirection.Request)
            {
                queue.Enqueue(i);
                continue;
            }

            if (e.Timestamp is { } respTime)
            {
                while (queue.TryPeek(out int head) && s.Items[head].Timestamp is { } reqTime && respTime - reqTime > maxDelay)
                    queue.Dequeue();
            }

            if (!queue.TryPeek(out int candidate)) continue;
            var candidateTime = s.Items[candidate].Timestamp;
            if (candidateTime is { } ct && e.Timestamp is { } rt && rt < ct) continue; // response request'ten önce

            queue.Dequeue();
            s.Link(candidate, i, method);
        }
    }

    private sealed class EndpointKeyComparer : IEqualityComparer<(string File, string Endpoint, string Op)>
    {
        public static readonly EndpointKeyComparer Instance = new();

        public bool Equals((string File, string Endpoint, string Op) x, (string File, string Endpoint, string Op) y) =>
            string.Equals(x.File, y.File, StringComparison.Ordinal) &&
            string.Equals(x.Op, y.Op, StringComparison.Ordinal) &&
            string.Equals(x.Endpoint, y.Endpoint, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string File, string Endpoint, string Op) obj) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(obj.File), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Endpoint), StringComparer.Ordinal.GetHashCode(obj.Op));
    }

    private sealed class PairingState(LogEntry[] items, CancellationToken token)
    {
        public LogEntry[] Items { get; } = items;
        public CancellationToken Token { get; } = token;

        /// <summary>Kayıt indeksleri; dosya (SourcePath) → Sequence → giriş sırası.</summary>
        public int[] Sorted { get; private set; } = [];

        // -1: eşleşmedi; aksi halde karşı tarafın indeksi.
        private readonly int[] _partner = CreatePartners(items.Length);
        private readonly PairingMethod[] _method = new PairingMethod[items.Length];

        private static int[] CreatePartners(int n)
        {
            var a = new int[n];
            Array.Fill(a, -1);
            return a;
        }

        // Dosya yolunun ordinal sıradaki yeri; sıralamada string karşılaştırmasını önler.
        private int[] _fileRank = [];

        public void Order()
        {
            var paths = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in Items) paths.TryAdd(e.SourcePath, 0);
            var ordered = paths.Keys.ToArray();
            Array.Sort(ordered, StringComparer.Ordinal);
            for (int r = 0; r < ordered.Length; r++) paths[ordered[r]] = r;

            _fileRank = new int[Items.Length];
            var keys = new EntryKey[Items.Length];
            for (int i = 0; i < Items.Length; i++)
            {
                _fileRank[i] = paths[Items[i].SourcePath];
                keys[i] = new EntryKey(_fileRank[i], Items[i].Sequence, i);
            }
            Token.ThrowIfCancellationRequested();
            Array.Sort(keys);

            var idx = new int[keys.Length];
            for (int i = 0; i < keys.Length; i++) idx[i] = keys[i].Index;
            Sorted = idx;
            Token.ThrowIfCancellationRequested();
        }

        public bool IsPaired(int i) => _partner[i] >= 0;

        public void Link(int request, int response, PairingMethod method)
        {
            _partner[request] = response;
            _partner[response] = request;
            _method[request] = method;
        }

        public IReadOnlyList<LogExchange> BuildResult()
        {
            Token.ThrowIfCancellationRequested();
            var exchanges = new List<LogExchange>(Items.Length);
            var keys = new List<ExchangeKey>(Items.Length);
            for (int i = 0; i < Items.Length; i++)
            {
                var e = Items[i];
                int p = _partner[i];
                LogExchange ex;
                if (p >= 0)
                {
                    if (e.Direction != LogDirection.Request) continue;
                    ex = new LogExchange { Request = e, Response = Items[p], Method = _method[i] };
                }
                else
                {
                    ex = e.Direction == LogDirection.Response
                        ? new LogExchange { Response = e, Method = PairingMethod.None }
                        // Cevapsız request ve yönü olmayan kayıt Request alanında durur; görüntülemede Primary kullanılır.
                        : new LogExchange { Request = e, Method = PairingMethod.None };
                }

                var start = ex.StartTime;
                keys.Add(new ExchangeKey(start.HasValue ? start.Value.UtcTicks : long.MaxValue, !start.HasValue,
                    _fileRank[i], e.Sequence, e.Id, exchanges.Count));
                exchanges.Add(ex);
            }

            Token.ThrowIfCancellationRequested();
            var sortedKeys = keys.ToArray();
            Array.Sort(sortedKeys);
            var result = new LogExchange[sortedKeys.Length];
            for (int i = 0; i < sortedKeys.Length; i++) result[i] = exchanges[sortedKeys[i].Index];
            return result;
        }
    }

    private readonly record struct EntryKey(int File, long Sequence, int Index) : IComparable<EntryKey>
    {
        public int CompareTo(EntryKey other)
        {
            int c = File.CompareTo(other.File);
            if (c != 0) return c;
            c = Sequence.CompareTo(other.Sequence);
            return c != 0 ? c : Index.CompareTo(other.Index);
        }
    }

    /// <summary><see cref="ExchangeOrder.Compare"/> ile aynı sıra; Primary hep i'nci kayıttır.</summary>
    private readonly record struct ExchangeKey(long UtcTicks, bool NoTime, int File, long Sequence, long Id, int Index)
        : IComparable<ExchangeKey>
    {
        public int CompareTo(ExchangeKey other)
        {
            int c = NoTime.CompareTo(other.NoTime);
            if (c != 0) return c;
            c = UtcTicks.CompareTo(other.UtcTicks);
            if (c != 0) return c;
            c = File.CompareTo(other.File);
            if (c != 0) return c;
            c = Sequence.CompareTo(other.Sequence);
            if (c != 0) return c;
            c = Id.CompareTo(other.Id);
            return c != 0 ? c : Index.CompareTo(other.Index);
        }
    }
}

/// <summary>Sözleşme sırası: StartTime (bilinmeyenler sonda) → SourcePath → Sequence.</summary>
public static class ExchangeOrder
{
    public static IComparer<LogExchange> Comparer { get; } = Comparer<LogExchange>.Create(Compare);

    public static int Compare(LogExchange? x, LogExchange? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        var tx = x.StartTime;
        var ty = y.StartTime;
        if (tx.HasValue != ty.HasValue) return tx.HasValue ? -1 : 1;
        if (tx.HasValue)
        {
            int c = tx.Value.CompareTo(ty!.Value);
            if (c != 0) return c;
        }

        var px = x.Primary;
        var py = y.Primary;
        int f = string.CompareOrdinal(px.SourcePath, py.SourcePath);
        if (f != 0) return f;
        int s = px.Sequence.CompareTo(py.Sequence);
        return s != 0 ? s : px.Id.CompareTo(py.Id);
    }
}
