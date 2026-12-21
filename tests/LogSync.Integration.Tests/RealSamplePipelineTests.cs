using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using LogSync.Core.Models;
using LogSync.Parsing;
using LogSync.Storage;
using Xunit.Abstractions;

namespace LogSync.Integration.Tests;

/// <summary>
/// Yalnızca bu bilgisayardaki gerçek örnek loglarla çalışan uçtan uca testler
/// (parse → SQLite → eşleştirme → arama). Klasör yoksa test sessizce geçer.
/// Kişisel veri yazdırılmaz; yalnızca sayılar raporlanır.
/// </summary>
public sealed class RealSamplePipelineTests(ITestOutputHelper output)
{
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

    private static (List<LogEntry> Entries, SqliteLogRepository Repo) Load(string dir, string tempDir, params string[] files)
    {
        var repo = new SqliteLogRepository(tempDir);
        var entries = new List<LogEntry>();
        var loader = new FileLoader();
        long id = 0;
        foreach (var name in files)
        {
            var parsed = loader.Open(Path.Combine(dir, name));
            var bodies = new List<(long, string)>();
            foreach (var e in parsed.Entries())
            {
                id++;
                bodies.Add((id, e.Body));
                entries.Add(e with { Id = id, Body = string.Empty, BodyLength = e.Body.Length });
            }
            repo.AddBodies(bodies);
        }
        return (entries, repo);
    }

    [Theory]
    [InlineData("moim-MessageLog.svclog", 0.95)]
    [InlineData("WSC_WS_CAGRI_LOG_202603032237.xml", 0.95)]
    [InlineData("E2E_SALE_LOG_202603032235.xml", 0.99)]
    [InlineData("WS_LOG_E2ESALE_202603032232.xml", 0.99)]
    [InlineData("log1.txt", 0.95)]
    [InlineData("iOSLogs.txt", 0.95)]
    public void Most_requests_find_their_response(string file, double minRatio)
    {
        var dir = FindSampleDir();
        if (dir is null || !File.Exists(Path.Combine(dir, file))) return;

        using var temp = new TempDir();
        var (entries, repo) = Load(dir, temp.Path, file);
        using (repo)
        {
            var exchanges = new PairingEngine().Pair(entries);
            var requests = entries.Count(e => e.Direction == LogDirection.Request);
            var complete = exchanges.Count(x => x.IsComplete);
            var reqOnly = exchanges.Count(x => x.Request is { Direction: LogDirection.Request } && x.Response is null);
            var resOnly = exchanges.Count(x => x.Request is null && x.Response is not null);
            var methods = exchanges.Where(x => x.IsComplete).GroupBy(x => x.Method).ToDictionary(g => g.Key, g => g.Count());

            output.WriteLine($"{file}: {requests} request, {complete} çift, {reqOnly} cevapsız, {resOnly} sahipsiz; " +
                             string.Join(", ", methods.Select(kv => $"{kv.Key}={kv.Value}")));

            Assert.True(requests > 0);
            Assert.True(complete >= requests * minRatio, $"Eşleşme oranı düşük: {complete}/{requests}");
        }
    }

    /// <summary>
    /// v4'teki asıl şikâyet: kimlik çiftin sadece bir tarafındaydı ve diğer taraf aramada kayboluyordu.
    /// Gerçek svclog'da kimliği tek tarafta olan her çift için aramanın iki tarafı da getirdiğini doğrular.
    /// </summary>
    [Fact]
    public void Search_by_identifier_on_one_side_returns_both_sides()
    {
        var dir = FindSampleDir();
        if (dir is null) return;

        using var temp = new TempDir();
        var (entries, repo) = Load(dir, temp.Path, "moim-MessageLog.svclog");
        using (repo)
        {
            var exchanges = new PairingEngine().Pair(entries);
            var engine = new SearchEngine();

            static IEnumerable<string> Ids(LogEntry? e) =>
                e is null ? [] : e.Identifiers.Where(kv => kv.Key is IdentifierKeys.Tckn or IdentifierKeys.Gsm).SelectMany(kv => kv.Value);

            var oneSided = exchanges
                .Where(x => x.IsComplete)
                .Select(x => (x, only: Ids(x.Request).Except(Ids(x.Response)).Concat(Ids(x.Response).Except(Ids(x.Request))).FirstOrDefault()))
                .Where(t => t.only is not null)
                .ToList();

            output.WriteLine($"Kimliği yalnız bir tarafta olan çift: {oneSided.Count}");
            Assert.NotEmpty(oneSided);

            var checkedPairs = 0;
            foreach (var (exchange, id) in oneSided)
            {
                var result = engine.Search(exchanges, repo, new SearchQuery { Keywords = [id!], OnlyMatches = true, PairAware = true });
                var row = result.Rows.FirstOrDefault(r => r.Exchange.Request?.Id == exchange.Request!.Id);
                Assert.NotNull(row);
                Assert.NotNull(row!.Exchange.Response);
                Assert.Equal(exchange.Response!.Id, row.Exchange.Response!.Id);
                checkedPairs++;
            }
            output.WriteLine($"Doğrulanan çift: {checkedPairs}");
        }
    }

    [Fact]
    public void Flat_list_has_every_entry_once_and_brings_partner_of_matches()
    {
        var dir = FindSampleDir();
        if (dir is null) return;

        using var temp = new TempDir();
        var (entries, repo) = Load(dir, temp.Path, "moim-MessageLog.svclog");
        using (repo)
        {
            var index = EntryIndex.Build(new PairingEngine().Pair(entries));
            var engine = new SearchEngine();
            var all = engine.SearchEntries(index, repo, new SearchQuery());
            Assert.Equal(entries.Select(e => e.Id).Order(), all.Rows.Select(r => r.Entry.Id).Order());

            var checkedRows = 0;
            foreach (var id in entries.SelectMany(e => e.Identifiers.Where(kv => kv.Key is IdentifierKeys.Tckn or IdentifierKeys.Gsm).SelectMany(kv => kv.Value)).Distinct())
            {
                var rows = engine.SearchEntries(index, repo, new SearchQuery { Keywords = [id] }).Rows;
                var shown = rows.Select(r => r.Entry.Id).ToHashSet();
                foreach (var row in rows.Where(r => r.Partner is not null))
                {
                    Assert.Contains(row.Partner!.Id, shown);
                    checkedRows++;
                }
            }
            var unpaired = index.Items.Where(i => i.Entry.Direction != LogDirection.None && !i.Exchange.IsComplete).ToList();
            var withCandidates = unpaired.Count(i => PairCandidateFinder.Find(index, i.Entry).Count > 0);
            output.WriteLine($"Eşi gelen satır: {checkedRows}; eşsiz kayıt: {unpaired.Count}, adayı olan: {withCandidates}");
            Assert.True(checkedRows > 0);
        }
    }

    [Fact]
    public void Body_search_through_sqlite_matches_in_memory_scan()
    {
        var dir = FindSampleDir();
        if (dir is null) return;

        using var temp = new TempDir();
        var (entries, repo) = Load(dir, temp.Path, "WSC_WS_CAGRI_LOG_202603032237.xml", "moim-MessageLog.svclog");
        using (repo)
        {
            // Gövdelerde geçen yapısal bir terim (kişisel veri değil): SOAP zarf etiketi.
            const string term = "Envelope";
            var viaRepo = repo.FindIdsContaining(term);
            var manual = entries.Where(e => repo.GetBody(e.Id).Contains(term, StringComparison.OrdinalIgnoreCase)).Select(e => e.Id).ToHashSet();
            output.WriteLine($"'{term}': depo {viaRepo.Count}, tarama {manual.Count}");
            Assert.True(manual.SetEquals(viaRepo));
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LogSyncIntegration", Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }
}
