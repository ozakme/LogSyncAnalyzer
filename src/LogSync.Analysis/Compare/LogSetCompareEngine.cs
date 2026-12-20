using LogSync.Core.Models;

namespace LogSync.Analysis.Compare;

public enum LogSetDiffStatus { Common, Partial, OnlyIn }

public sealed record LogSetDiffRow
{
    public required string Key { get; init; }
    public LogSetDiffStatus Status { get; init; }

    /// <summary>Status = OnlyIn ise kaydın bulunduğu tek dosya.</summary>
    public string? OnlyInFile { get; init; }

    public string Endpoint { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string StatusCode { get; init; } = string.Empty;
    public LogDirection Direction { get; init; }
    public LogLevel Level { get; init; }
    public IReadOnlyDictionary<string, int> CountPerFile { get; init; } = new Dictionary<string, int>();
}

public sealed record FileMetric
{
    public required string FileName { get; init; }
    public int Total { get; init; }
    public int ErrorCount { get; init; }
    public int WarningCount { get; init; }
    public int InfoCount { get; init; }
    public int RequestCount { get; init; }
    public int ResponseCount { get; init; }
    public int SuccessCount { get; init; }
    public int FailureCount { get; init; }

    public double ErrorRate => Total > 0 ? ErrorCount * 100.0 / Total : 0;
    public double SuccessRate => SuccessCount + FailureCount > 0 ? SuccessCount * 100.0 / (SuccessCount + FailureCount) : 0;
}

public sealed record EndpointBreakdown
{
    public required string Endpoint { get; init; }
    public IReadOnlyDictionary<string, int> CountPerFile { get; init; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, int> ErrorPerFile { get; init; } = new Dictionary<string, int>();
}

public sealed record LogSetCompareResult
{
    public IReadOnlyList<string> FileNames { get; init; } = [];
    public IReadOnlyList<LogSetDiffRow> DiffRows { get; init; } = [];
    public IReadOnlyList<FileMetric> FileMetrics { get; init; } = [];
    public IReadOnlyList<EndpointBreakdown> EndpointBreakdown { get; init; } = [];
}

/// <summary>
/// v4 CompareEngine'in v5 uyarlaması: dosyaları "aynı işlem" anahtarına göre (yön + endpoint/operasyon/tag
/// + durum kodu; yoksa özetin ilk 60 karakteri) karşılaştırır, dosya başına seviye/yön/endpoint özeti verir.
/// </summary>
public static class LogSetCompareEngine
{
    public static string BuildKey(LogEntry log)
    {
        var target = Target(log);
        if (target.Length == 0)
        {
            var s = log.Summary ?? string.Empty;
            return $"MSG|{log.Direction}|{(s.Length > 60 ? s[..60] : s)}";
        }
        return $"EP|{log.Direction}|{target}|{log.StatusCode ?? string.Empty}";
    }

    /// <param name="perFile">Dosya adı (ya da yolu) → o dosyanın kayıtları. En az iki dosya gerekir.</param>
    public static LogSetCompareResult Compare(IReadOnlyDictionary<string, IReadOnlyList<LogEntry>> perFile)
    {
        if (perFile is null || perFile.Count < 2)
            return new LogSetCompareResult { FileNames = perFile?.Keys.ToList() ?? [] };

        var fileNames = perFile.Keys.ToList();
        var keyCounts = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        var samples = new Dictionary<string, LogEntry>(StringComparer.OrdinalIgnoreCase);
        var endpointCounts = new Dictionary<string, (Dictionary<string, int> Count, Dictionary<string, int> Error)>(StringComparer.OrdinalIgnoreCase);
        var metrics = new List<FileMetric>();

        foreach (var file in fileNames)
        {
            int err = 0, warn = 0, info = 0, req = 0, resp = 0, ok = 0, fail = 0;
            var logs = perFile[file];
            foreach (var log in logs)
            {
                var key = BuildKey(log);
                if (!keyCounts.TryGetValue(key, out var counts))
                {
                    keyCounts[key] = counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    samples[key] = log;
                }
                counts[file] = counts.GetValueOrDefault(file) + 1;

                bool isError = log.Level is LogLevel.Error or LogLevel.Fatal;
                if (isError) err++;
                else if (log.Level == LogLevel.Warning) warn++;
                else if (log.Level is LogLevel.Info or LogLevel.Debug) info++;
                if (log.Direction == LogDirection.Request) req++;
                else if (log.Direction == LogDirection.Response) resp++;
                bool failure = IsFailure(log.StatusCode);
                if (IsSuccess(log.StatusCode)) ok++;
                else if (failure) fail++;

                var target = Target(log);
                if (target.Length > 0)
                {
                    if (!endpointCounts.TryGetValue(target, out var ep))
                        endpointCounts[target] = ep = (new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
                    ep.Count[file] = ep.Count.GetValueOrDefault(file) + 1;
                    if (isError || failure) ep.Error[file] = ep.Error.GetValueOrDefault(file) + 1;
                }
            }

            metrics.Add(new FileMetric
            {
                FileName = file, Total = logs.Count, ErrorCount = err, WarningCount = warn, InfoCount = info,
                RequestCount = req, ResponseCount = resp, SuccessCount = ok, FailureCount = fail
            });
        }

        var diffRows = new List<LogSetDiffRow>(keyCounts.Count);
        foreach (var (key, counts) in keyCounts)
        {
            var full = fileNames.ToDictionary(f => f, f => counts.GetValueOrDefault(f), StringComparer.OrdinalIgnoreCase);
            int present = full.Values.Count(c => c > 0);
            var status = present == fileNames.Count ? LogSetDiffStatus.Common
                : present == 1 ? LogSetDiffStatus.OnlyIn
                : LogSetDiffStatus.Partial;
            var sample = samples[key];
            diffRows.Add(new LogSetDiffRow
            {
                Key = key,
                Status = status,
                OnlyInFile = status == LogSetDiffStatus.OnlyIn ? full.First(kv => kv.Value > 0).Key : null,
                Endpoint = Target(sample),
                Summary = sample.Summary,
                StatusCode = sample.StatusCode ?? string.Empty,
                Direction = sample.Direction,
                Level = sample.Level,
                CountPerFile = full
            });
        }

        var breakdown = endpointCounts
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new EndpointBreakdown
            {
                Endpoint = kv.Key,
                CountPerFile = fileNames.ToDictionary(f => f, f => kv.Value.Count.GetValueOrDefault(f), StringComparer.OrdinalIgnoreCase),
                ErrorPerFile = fileNames.ToDictionary(f => f, f => kv.Value.Error.GetValueOrDefault(f), StringComparer.OrdinalIgnoreCase)
            })
            .ToList();

        return new LogSetCompareResult
        {
            FileNames = fileNames,
            DiffRows = diffRows.OrderBy(r => r.Status).ThenBy(r => r.Endpoint, StringComparer.OrdinalIgnoreCase).ToList(),
            FileMetrics = metrics,
            EndpointBreakdown = breakdown
        };
    }

    private static string Target(LogEntry log)
    {
        var t = log.Endpoint ?? log.Operation ?? log.Tag ?? string.Empty;
        int q = t.IndexOf('?');
        return (q > 0 ? t[..q] : t).Trim();
    }

    private static bool IsSuccess(string? status) => int.TryParse(status, out int c) && c is >= 200 and < 300;

    private static bool IsFailure(string? status) => int.TryParse(status, out int c) && c >= 400;
}
