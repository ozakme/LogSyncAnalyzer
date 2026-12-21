using LogSync.Core.Models;

namespace LogSync.Analysis.Search;

public readonly record struct TimelineBucket(int Total, int Warnings, int Errors);

/// <summary>Zaman çizelgesi: listelenen kayıtların eşit aralıklara dağılımı. Zamanı bilinmeyenler sayılmaz.</summary>
public sealed class TimelineHistogram
{
    public required DateTimeOffset From { get; init; }
    public required DateTimeOffset To { get; init; }
    public required IReadOnlyList<TimelineBucket> Buckets { get; init; }
    public int Max { get; private init; }

    /// <summary>Çizilecek aralık yoksa (zamanlı kayıt yok ya da hepsi aynı anda) null.</summary>
    public static TimelineHistogram? Build(IReadOnlyList<EntryRow> rows, int bucketCount = 160)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentOutOfRangeException.ThrowIfLessThan(bucketCount, 1);
        DateTimeOffset? min = null, max = null;
        foreach (var row in rows)
        {
            if (row.Entry.Timestamp is not { } t) continue;
            if (min is null || t < min) min = t;
            if (max is null || t > max) max = t;
        }
        if (min is not { } from || max is not { } to || from == to) return null;

        var buckets = new TimelineBucket[bucketCount];
        double span = (to - from).Ticks;
        foreach (var row in rows)
        {
            if (row.Entry.Timestamp is not { } t) continue;
            int i = Math.Min(bucketCount - 1, (int)((t - from).Ticks / span * bucketCount));
            var b = buckets[i];
            buckets[i] = new TimelineBucket(b.Total + 1,
                b.Warnings + (row.Entry.Level == LogLevel.Warning ? 1 : 0),
                b.Errors + (row.Entry.Level >= LogLevel.Error ? 1 : 0));
        }
        return new TimelineHistogram { From = from, To = to, Buckets = buckets, Max = buckets.Max(b => b.Total) };
    }

    /// <summary>Çizelgedeki 0–1 konumunun zamanı.</summary>
    public DateTimeOffset At(double fraction) => From.AddTicks((long)((To - From).Ticks * Math.Clamp(fraction, 0, 1)));

    /// <summary>Zamanın çizelgedeki 0–1 konumu; aralık dışındaysa null.</summary>
    public double? PositionOf(DateTimeOffset time) =>
        time < From || time > To ? null : (time - From).Ticks / (double)(To - From).Ticks;
}
