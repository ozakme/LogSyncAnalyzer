using LogSyncAnalyzer.Core.Enums;
using LogSyncAnalyzer.Core.Models;

namespace LogSyncAnalyzer.Engine
{
    /// <summary>
    /// İki veya daha fazla log dosyasını karşılaştırır.
    /// İki çıktı üretir:
    ///   1) Diff satırları — satırın hangi dosyalarda bulunduğunu (ortak / sadece A / sadece B)
    ///   2) Metric (özet) — dosya başına seviye dağılımı, endpoint kırılımı, başarı oranı
    /// </summary>
    public class CompareEngine
    {
        /// <summary>
        /// Satırları endpoint + statuscode + (varsa) özet anahtarına göre gruplar.
        /// Bu sayede timestamp farklarına rağmen "aynı işlem" eşleştirilebilir.
        /// </summary>
        public static string BuildKey(LogEntry log)
        {
            // TC1: Endpoint yoksa Tag'e düş (Logcat vb.)
            var endpoint = log.EndpointOrTag ?? string.Empty;
            var q = endpoint.IndexOf('?');
            if (q > 0) endpoint = endpoint[..q];

            var type = log.Type.ToString();
            var status = log.StatusCode ?? string.Empty;

            // Endpoint yoksa özet ilk 60 karaktere fallback
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                var s = log.Summary ?? string.Empty;
                if (s.Length > 60) s = s[..60];
                return $"MSG|{type}|{s}";
            }
            return $"EP|{type}|{endpoint}|{status}";
        }

        public static CompareResult Compare(Dictionary<string, List<LogEntry>> perFileLogs)
        {
            // B7 fix: motor seviyesinde de <2 dosya savunması
            if (perFileLogs == null || perFileLogs.Count < 2)
            {
                return new CompareResult
                {
                    FileNames = perFileLogs?.Keys.ToList() ?? new List<string>()
                };
            }

            var fileNames = perFileLogs.Keys.ToList();

            // Her dosya için key → satır sayısı.
            // GroupBy ve ToDictionary aynı comparer'ı (OrdinalIgnoreCase) kullanmalı,
            // aksi halde "EP|Standard|VPN|" ve "EP|Standard|vpn|" iki grup olur ama
            // dict case-insensitive olduğu için "same key" exception fırlar.
            var fileKeyMap = new Dictionary<string, Dictionary<string, List<LogEntry>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in perFileLogs)
            {
                fileKeyMap[kv.Key] = kv.Value
                    .GroupBy(BuildKey, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            }

            var allKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fileMap in fileKeyMap.Values)
                foreach (var k in fileMap.Keys) allKeys.Add(k);

            var diffRows = new List<DiffRow>();
            foreach (var key in allKeys)
            {
                var row = new DiffRow { Key = key };
                LogEntry? sample = null;
                foreach (var fn in fileNames)
                {
                    if (fileKeyMap[fn].TryGetValue(key, out var list))
                    {
                        row.CountPerFile[fn] = list.Count;
                        sample ??= list.First();
                    }
                    else
                    {
                        row.CountPerFile[fn] = 0;
                    }
                }

                row.Endpoint = sample?.EndpointOrTag ?? string.Empty;
                row.Type = sample?.Type ?? LogType.Standard;
                row.Level = sample?.Level ?? LogLevel.Info;
                row.Summary = sample?.Summary ?? string.Empty;
                row.StatusCode = sample?.StatusCode ?? string.Empty;

                int filesWithRow = row.CountPerFile.Values.Count(c => c > 0);
                row.Status = filesWithRow switch
                {
                    1 when fileNames.Count > 1 => DiffStatus.OnlyIn,
                    _ when filesWithRow == fileNames.Count => DiffStatus.Common,
                    _ => DiffStatus.Partial
                };

                if (row.Status == DiffStatus.OnlyIn)
                {
                    row.OnlyInFile = row.CountPerFile.First(kv => kv.Value > 0).Key;
                }

                diffRows.Add(row);
            }

            // Metric
            var metrics = new List<FileMetric>();
            foreach (var fn in fileNames)
            {
                var logs = perFileLogs[fn];
                var m = new FileMetric
                {
                    FileName = fn,
                    Total = logs.Count,
                    ErrorCount = logs.Count(l => l.Level == LogLevel.Error || l.Level == LogLevel.Fatal),
                    WarningCount = logs.Count(l => l.Level == LogLevel.Warning),
                    InfoCount = logs.Count(l => l.Level == LogLevel.Info || l.Level == LogLevel.Debug),
                    RequestCount = logs.Count(l => l.Type == LogType.Request),
                    ResponseCount = logs.Count(l => l.Type == LogType.Response),
                    SuccessCount = logs.Count(l => IsSuccessStatus(l.StatusCode)),
                    FailureCount = logs.Count(l => IsFailureStatus(l.StatusCode))
                };
                metrics.Add(m);
            }

            // Endpoint kırılımı
            var endpointBreakdown = new List<EndpointBreakdown>();
            var allEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var logs in perFileLogs.Values)
                foreach (var l in logs)
                {
                    var ep = l.EndpointOrTag;
                    if (!string.IsNullOrWhiteSpace(ep))
                    {
                        var q = ep.IndexOf('?');
                        if (q > 0) ep = ep[..q];
                        allEndpoints.Add(ep);
                    }
                }

            foreach (var ep in allEndpoints.OrderBy(e => e))
            {
                var row = new EndpointBreakdown { Endpoint = ep };
                foreach (var fn in fileNames)
                {
                    var epLogs = perFileLogs[fn]
                        .Where(l => !string.IsNullOrEmpty(l.EndpointOrTag) && l.EndpointOrTag!.Split('?')[0].Equals(ep, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    row.CountPerFile[fn] = epLogs.Count;
                    row.ErrorPerFile[fn] = epLogs.Count(l => l.Level == LogLevel.Error || l.Level == LogLevel.Fatal || IsFailureStatus(l.StatusCode));
                }
                endpointBreakdown.Add(row);
            }

            return new CompareResult
            {
                FileNames = fileNames,
                DiffRows = diffRows
                    .OrderBy(r => r.Status)
                    .ThenBy(r => r.Endpoint)
                    .ToList(),
                FileMetrics = metrics,
                EndpointBreakdown = endpointBreakdown
            };
        }

        private static bool IsSuccessStatus(string? status)
        {
            if (string.IsNullOrEmpty(status)) return false;
            if (int.TryParse(status, out int code)) return code >= 200 && code < 300;
            return false;
        }

        private static bool IsFailureStatus(string? status)
        {
            if (string.IsNullOrEmpty(status)) return false;
            if (int.TryParse(status, out int code)) return code >= 400;
            return false;
        }
    }

    public class CompareResult
    {
        public List<string> FileNames { get; set; } = new();
        public List<DiffRow> DiffRows { get; set; } = new();
        public List<FileMetric> FileMetrics { get; set; } = new();
        public List<EndpointBreakdown> EndpointBreakdown { get; set; } = new();
    }

    public enum DiffStatus
    {
        Common = 0,
        Partial = 1,
        OnlyIn = 2
    }

    public class DiffRow
    {
        public string Key { get; set; } = string.Empty;
        public DiffStatus Status { get; set; }
        public string OnlyInFile { get; set; } = string.Empty;
        public string Endpoint { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string StatusCode { get; set; } = string.Empty;
        public LogType Type { get; set; }
        public LogLevel Level { get; set; }
        public Dictionary<string, int> CountPerFile { get; } = new(StringComparer.OrdinalIgnoreCase);

        // LogEntry ile aynı isimli alias: XAML'da "EndpointOrTag" binding'i
        // hem DiffRow hem LogEntry için tutarlı çalışsın diye eklendi.
        public string EndpointOrTag => Endpoint;

        public string StatusLabel => Status switch
        {
            DiffStatus.Common => "✔ Ortak",
            DiffStatus.OnlyIn => $"⚠ Sadece {OnlyInFile}",
            DiffStatus.Partial => "◐ Kısmi",
            _ => "?"
        };

        public string CountSummary => string.Join(" | ",
            CountPerFile.Select(kv => $"{kv.Key}:{kv.Value}"));
    }

    public class FileMetric
    {
        public string FileName { get; set; } = string.Empty;
        public int Total { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public int InfoCount { get; set; }
        public int RequestCount { get; set; }
        public int ResponseCount { get; set; }
        public int SuccessCount { get; set; }
        public int FailureCount { get; set; }

        public double ErrorRate => Total > 0 ? (double)ErrorCount / Total * 100.0 : 0.0;
        public double SuccessRate
        {
            get
            {
                int totalReq = SuccessCount + FailureCount;
                return totalReq > 0 ? (double)SuccessCount / totalReq * 100.0 : 0.0;
            }
        }
    }

    public class EndpointBreakdown
    {
        public string Endpoint { get; set; } = string.Empty;
        public Dictionary<string, int> CountPerFile { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> ErrorPerFile { get; } = new(StringComparer.OrdinalIgnoreCase);

        // LogEntry ile aynı isimli alias: XAML "EndpointOrTag" binding'i için.
        public string EndpointOrTag => Endpoint;

        public string CountSummary => string.Join(" | ",
            CountPerFile.Select(kv => $"{kv.Key}:{kv.Value}"));
        public string ErrorSummary => string.Join(" | ",
            ErrorPerFile.Select(kv => $"{kv.Key}:{kv.Value}"));
    }
}
