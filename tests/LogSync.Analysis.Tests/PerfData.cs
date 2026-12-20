using LogSync.Core.Models;

namespace LogSync.Analysis.Tests;

/// <summary>Performans testleri için büyük sentetik veri seti.</summary>
internal static class PerfData
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoIds =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>
    /// <paramref name="pairs"/> request/response çifti (2×pairs kayıt) üretir: dört dosya; svclog benzeri
    /// (thread + operasyon), OkHttp benzeri (endpoint) ve DB benzeri (RecordKey) karışık, iç içe zamanlarla.
    /// Her 50. request sahte TCKN taşır (yalnızca request tarafında).
    /// </summary>
    public static List<LogEntry> Generate(int pairs, string[]? bodies = null)
    {
        string[] files = [@"C:\perf\svc1.svclog", @"C:\perf\svc2.svclog", @"C:\perf\app.log", @"C:\perf\db.xml"];
        var t0 = new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.FromHours(3));
        var tcknIds = new Dictionary<string, IReadOnlyList<string>> { [IdentifierKeys.Tckn] = [TestData.FakeTckn] };
        var perFile = files.Select(_ => new List<(long Ticks, LogEntry Entry)>(pairs / 2 + 1)).ToArray();

        for (int k = 0; k < pairs; k++)
        {
            int f = k % 4;
            var reqTime = t0.AddTicks(k * 70_000L);
            var respTime = reqTime.AddTicks((k % 13 + 1) * 50_000L);
            var op = "Operation" + (k % 40);
            var req = new LogEntry
            {
                SourcePath = files[f],
                Direction = LogDirection.Request,
                Timestamp = reqTime,
                Summary = op,
                Identifiers = k % 50 == 0 ? tcknIds : NoIds,
                Body = bodies?[k % bodies.Length] ?? string.Empty
            };
            var resp = req with
            {
                Direction = LogDirection.Response,
                Timestamp = respTime,
                Summary = op + "Response",
                Identifiers = NoIds,
                Level = k % 97 == 0 ? LogLevel.Error : LogLevel.Info,
                Body = bodies?[(k + 7) % bodies.Length] ?? string.Empty
            };

            switch (f)
            {
                case 0 or 1:
                    req = req with { ThreadId = (k % 64).ToString(), Operation = op + "RequestMessage" };
                    resp = resp with { ThreadId = (k % 64).ToString(), Operation = op + "ResponseMessage" };
                    break;
                case 2:
                    req = req with { Endpoint = "https://api.example.test/" + op };
                    resp = resp with { Endpoint = "https://api.example.test/" + op, StatusCode = "200" };
                    break;
                default:
                    req = req with { RecordKey = "db.xml#" + k };
                    resp = resp with { RecordKey = "db.xml#" + k };
                    break;
            }

            perFile[f].Add((reqTime.UtcTicks, req));
            perFile[f].Add((respTime.UtcTicks, resp));
        }

        var all = new List<LogEntry>(pairs * 2);
        long id = 0;
        foreach (var list in perFile)
        {
            list.Sort((a, b) => a.Ticks.CompareTo(b.Ticks));
            for (int i = 0; i < list.Count; i++)
                all.Add(list[i].Entry with { Sequence = i, Id = ++id, BodyLength = list[i].Entry.Body.Length });
        }
        return all;
    }
}
