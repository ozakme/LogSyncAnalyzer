using System.Collections.Concurrent;
using LogSync.Analysis.Search;
using LogSync.Core.Abstractions;

namespace LogSync.Analysis;

/// <summary>
/// Gövdeleri bellekte tutan <see cref="ILogRepository"/> (testler ve küçük oturumlar için).
/// Arama <see cref="TextMatch"/> kuralını kullanır: ordinal-ignore-case + Türkçe I/i/İ/ı eşdeğer.
/// Thread-safe; arama büyük koleksiyonlarda paralel tarar.
/// </summary>
public sealed class InMemoryLogRepository : ILogRepository
{
    private const int ParallelThreshold = 20_000;
    private readonly ConcurrentDictionary<long, string> _bodies = new();

    public int Count => _bodies.Count;

    public void AddBodies(IReadOnlyList<(long Id, string Body)> bodies)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        foreach (var (id, body) in bodies)
            _bodies[id] = body ?? string.Empty;
    }

    public string GetBody(long id) => _bodies.TryGetValue(id, out var body) ? body : string.Empty;

    public IReadOnlySet<long> FindIdsContaining(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return new HashSet<long>();
        var needle = TextMatch.FoldNeedle(text);

        var snapshot = _bodies.ToArray();
        if (snapshot.Length < ParallelThreshold)
        {
            var result = new HashSet<long>();
            foreach (var (id, body) in snapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TextMatch.Contains(body, needle)) result.Add(id);
            }
            return result;
        }

        var hits = new bool[snapshot.Length];
        Parallel.ForEach(Partitioner.Create(0, snapshot.Length),
            new ParallelOptions { CancellationToken = cancellationToken },
            range =>
            {
                for (int i = range.Item1; i < range.Item2; i++)
                    hits[i] = TextMatch.Contains(snapshot[i].Value, needle);
            });

        var set = new HashSet<long>();
        for (int i = 0; i < hits.Length; i++)
            if (hits[i]) set.Add(snapshot[i].Key);
        return set;
    }

    public void Remove(IReadOnlyCollection<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (var id in ids) _bodies.TryRemove(id, out _);
    }

    public void Clear() => _bodies.Clear();

    public void Dispose() => _bodies.Clear();
}
