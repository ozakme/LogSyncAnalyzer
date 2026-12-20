using System.Diagnostics;
using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using Xunit.Abstractions;

namespace LogSync.Analysis.Tests.Search;

[Trait("Category", "Perf")]
public class SearchPerfTests(ITestOutputHelper output)
{
    [Fact]
    public void TwoMillionEntries_ThreeKeywords_InMemoryRepository()
    {
        // 997 farklı gövde şablonu (~300 karakter); string örnekleri paylaşılır, tarama maliyeti gerçekçidir.
        var bodies = Enumerable.Range(0, 997)
            .Select(i => $"<s:Envelope><s:Header><a:Action>urn:svc/Operation{i % 40}</a:Action></s:Header><s:Body>" +
                         $"<Operation{i % 40}RequestMessage><CustomerNo>{100000 + i}</CustomerNo><Channel>MOBILE</Channel>" +
                         $"<Note>synthetic payload number {i} for perf test</Note></Operation{i % 40}RequestMessage></s:Body></s:Envelope>")
            .ToArray();
        var entries = PerfData.Generate(1_000_000, bodies);
        var exchanges = new PairingEngine().Pair(entries);

        using var repo = new InMemoryLogRepository();
        repo.AddBodies(entries.Select(e => (e.Id, e.Body)).ToList());

        var query = new SearchQuery { Keywords = [TestData.FakeTckn, "100500", "Operation7Response"] };
        var engine = new SearchEngine();

        var sw = Stopwatch.StartNew();
        var result = engine.Search(exchanges, repo, query);
        sw.Stop();

        output.WriteLine($"Search({entries.Count:N0} kayıt, {exchanges.Count:N0} exchange, 3 anahtar) = {sw.ElapsedMilliseconds} ms, {result.Rows.Count:N0} satır");
        Assert.True(result.Rows.Count > 0);
        Assert.All(result.Rows, r => Assert.True(r.Exchange.IsComplete));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Arama {sw.ElapsedMilliseconds} ms sürdü");
    }
}
