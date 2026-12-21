using LogSync.Analysis.Pairing;
using LogSync.Core.Models;

namespace LogSync.Analysis.Insights;

public sealed record SlowCall
{
    public required string Operation { get; init; }

    /// <summary>Kimlikleri ve sorgusu atılmış adres.</summary>
    public string? Endpoint { get; init; }
    public int Count { get; init; }
    public int Errors { get; init; }
    public double ErrorRate => Count == 0 ? 0 : Errors / (double)Count;
    public TimeSpan Average { get; init; }
    public TimeSpan P50 { get; init; }
    public TimeSpan P95 { get; init; }
    public TimeSpan Max { get; init; }
    public TimeSpan Total { get; init; }

    /// <summary>En yavaş çağrının istek ve cevap kayıtları.</summary>
    public long SlowestRequestId { get; init; }
    public long SlowestResponseId { get; init; }
}

public sealed record SlowCallResult(IReadOnlyList<SlowCall> Calls)
{
    public static SlowCallResult Empty { get; } = new([]);

    public int Measured { get; init; }

    /// <summary>Bir tarafının zamanı bilinmediği (ya da tek zaman taşıyan DB satırı olduğu) için süresi hesaplanamayan çiftler.</summary>
    public int IgnoredWithoutTime { get; init; }

    /// <summary>Cevabı isteğinden önce görünen (saat kayması ya da yanlış sıra) çiftler.</summary>
    public int IgnoredNegative { get; init; }
    public int Ignored => IgnoredWithoutTime + IgnoredNegative;

    /// <summary>Eşi olmayan istek ve cevaplar; süreye katılmaz.</summary>
    public int Unpaired { get; init; }
}

/// <summary>Eşleşmiş çağrıların süre istatistikleri, operasyon ve adres bazında.</summary>
public static class SlowCalls
{
    public static SlowCallResult Compute(IEnumerable<LogExchange> exchanges, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        cancellationToken.ThrowIfCancellationRequested();
        var groups = new Dictionary<(string, string?), Builder>();
        int seen = 0, measured = 0, withoutTime = 0, negative = 0, unpaired = 0;
        foreach (var ex in exchanges)
        {
            if ((++seen & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!ex.IsComplete)
            {
                if (ex.Primary.Direction != LogDirection.None) unpaired++;
                continue;
            }
            // DB satırında bitiş zamanı ya da süre yoksa iki taraf aynı zamanı taşır; 0 ms ölçüm değildir.
            bool singleTime = ex.Method == PairingMethod.SameRecord && ex.Request!.Format == "dbxml" && ex.Duration == TimeSpan.Zero;
            if (singleTime || ex.Request!.Timestamp is null || ex.Response!.Timestamp is null)
            {
                withoutTime++;
                continue;
            }
            if (ex.Duration is not { } duration)
            {
                negative++;
                continue;
            }

            measured++;
            var endpoint = SignatureText.NormalizePath(FirstNonEmpty(ex.Request.Endpoint, ex.Response.Endpoint));
            var name = OperationOf(ex) ?? "Adsız çağrı";
            var key = (OperationNameMatcher.Normalize(name, LogDirection.Request) ?? name, endpoint);
            if (!groups.TryGetValue(key, out var builder)) groups[key] = builder = new Builder(name, endpoint);
            builder.Add(ex, duration);
        }

        var calls = new List<SlowCall>(groups.Count);
        foreach (var builder in groups.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calls.Add(builder.Build());
        }
        return new SlowCallResult(calls.OrderByDescending(c => c.P95).ThenByDescending(c => c.Count).ToArray())
        {
            Measured = measured,
            IgnoredWithoutTime = withoutTime,
            IgnoredNegative = negative,
            Unpaired = unpaired,
        };
    }

    /// <summary>En yakın sıra (nearest-rank) yüzdeliği: sonuç her zaman gerçekten ölçülmüş bir değerdir.</summary>
    /// <param name="sorted">Küçükten büyüğe sıralı, boş olmayan değerler.</param>
    public static long Percentile(IReadOnlyList<long> sorted, double percent)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        ArgumentOutOfRangeException.ThrowIfZero(sorted.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        return sorted[Math.Max(0, (int)Math.Ceiling(percent * sorted.Count / 100) - 1)];
    }

    /// <summary>Çağrının adı: istekteki operasyon, yoksa cevaptaki, yoksa kimliklerinden arındırılmış adres.</summary>
    public static string? OperationOf(LogExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        var name = FirstNonEmpty(exchange.Request?.Operation, exchange.Response?.Operation);
        return SignatureText.NormalizePath(name ?? FirstNonEmpty(exchange.Request?.Endpoint, exchange.Response?.Endpoint));
    }

    private static string? FirstNonEmpty(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) ? a : string.IsNullOrWhiteSpace(b) ? null : b;

    private sealed class Builder(string operation, string? endpoint)
    {
        private readonly List<long> _ticks = [];
        private long _max = -1;
        private LogExchange? _slowest;
        private int _errors;

        public void Add(LogExchange ex, TimeSpan duration)
        {
            _ticks.Add(duration.Ticks);
            if (duration.Ticks > _max) (_max, _slowest) = (duration.Ticks, ex);
            if (ErrorGrouper.IsError(ex.Response!) || ErrorGrouper.IsError(ex.Request!)) _errors++;
        }

        public SlowCall Build()
        {
            _ticks.Sort();
            long total = _ticks.Sum();
            return new SlowCall
            {
                Operation = operation,
                Endpoint = endpoint,
                Count = _ticks.Count,
                Errors = _errors,
                Average = TimeSpan.FromTicks(total / _ticks.Count),
                P50 = TimeSpan.FromTicks(Percentile(_ticks, 50)),
                P95 = TimeSpan.FromTicks(Percentile(_ticks, 95)),
                Max = TimeSpan.FromTicks(_max),
                Total = TimeSpan.FromTicks(total),
                SlowestRequestId = _slowest!.Request!.Id,
                SlowestResponseId = _slowest.Response!.Id,
            };
        }
    }
}
