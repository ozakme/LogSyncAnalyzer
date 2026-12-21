using LogSync.Core.Models;
using Xunit.Abstractions;

namespace LogSync.Parsing.Tests;

/// <summary>
/// Yalnızca bu makinede bulunan gerçek örnek loglar üzerinde yapısal duman testi.
/// Klasör yoksa (CI, başka makine) sessizce geçer. Kişisel veri yazdırmaz; yalnızca sayılar.
/// Klasör: LOGSYNC_SAMPLE_DIR ortam değişkeni ya da üst dizinlerde moim-MessageLog.svclog içeren "tests".
/// </summary>
public class RealSampleSmokeTests(ITestOutputHelper output)
{
    private static readonly string[] Excluded = ["moim-MessageLog12-11.svclog"];

    private static readonly Dictionary<string, string> ExpectedParser = new(StringComparer.OrdinalIgnoreCase)
    {
        ["moim-MessageLog.svclog"] = "SvcLog",
        ["WSC_WS_CAGRI_LOG_202603032237.xml"] = "DbXml",
        ["E2E_SALE_LOG_202603032235.xml"] = "DbXml",
        ["GNL_EXT_SYST_CALL_LOG_202602191413.xml"] = "DbXml",
        ["WS_LOG_E2ESALE_202603032232.xml"] = "DbXml",
        ["androlog.txt"] = "Logcat",
        ["device.log"] = "Logcat",
        ["iOSLogs.txt"] = "ApiTest",
        ["ornek_log.txt"] = "ApiTest",
        ["log.txt"] = "OkHttp",
        ["log1.txt"] = "OkHttp",
        ["mtspre2.txt"] = "WebLogic",
        ["tekillestirme_regresyon.txt"] = "WebLogic",
        ["ornek_backend.json"] = "Json",
    };

    private static string? FindSampleDir()
    {
        var env = Environment.GetEnvironmentVariable("LOGSYNC_SAMPLE_DIR");
        if (!string.IsNullOrEmpty(env) && Directory.Exists(env)) return env;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests");
            if (File.Exists(Path.Combine(candidate, "moim-MessageLog.svclog"))) return candidate;
        }
        return null;
    }

    [Fact]
    public void Real_samples_parse_structurally()
    {
        var dir = FindSampleDir();
        if (dir is null) return;

        var loader = new FileLoader();
        foreach (var path in Directory.GetFiles(dir).Where(f => !Excluded.Contains(Path.GetFileName(f))))
        {
            var name = Path.GetFileName(path);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var parsed = loader.Open(path);
            long count = 0, req = 0, resp = 0, nullTs = 0;
            foreach (var e in parsed.Entries())
            {
                count++;
                if (e.Direction == LogDirection.Request) req++;
                else if (e.Direction == LogDirection.Response) resp++;
                if (e.Timestamp is null) nullTs++;
                Assert.True(e.Summary.Length <= 160);
                Assert.Equal(e.Body.Length, e.BodyLength);
            }
            output.WriteLine($"{name}: {parsed.ParserName}, n={count}, req={req}, resp={resp}, nullTs={nullTs}, err={parsed.ErrorCount}, {sw.ElapsedMilliseconds} ms");

            Assert.True(count > 0, name);
            if (ExpectedParser.TryGetValue(name, out var expected)) Assert.Equal(expected, parsed.ParserName);
            Assert.True(nullTs * 10 <= count, $"{name}: zamanı okunamayan kayıt oranı yüksek");
        }
    }

    [Fact]
    public void Svclog_request_and_reply_pair_by_thread_and_operation()
    {
        var dir = FindSampleDir();
        if (dir is null) return;
        var entries = new FileLoader().Open(Path.Combine(dir, "moim-MessageLog.svclog")).Entries().ToList();

        Assert.All(entries, e => Assert.NotNull(e.ThreadId));
        Assert.DoesNotContain(entries, e => e.Identifiers.ContainsKey(IdentifierKeys.ActivityId)); // hepsi sıfır
        var requests = entries.Where(e => e.Direction == LogDirection.Request && e.Operation is not null).ToList();
        Assert.NotEmpty(requests);
        int paired = requests.Count(r => entries.Any(x => x.Direction == LogDirection.Response && x.ThreadId == r.ThreadId
            && x.Operation is { } op && (op == r.Operation + "Response" || op == r.Operation!.Replace("RequestMessage", "ResponseMessage"))));
        Assert.True(paired * 10 >= requests.Count * 9, $"eşleşen {paired}/{requests.Count}");
    }
}
