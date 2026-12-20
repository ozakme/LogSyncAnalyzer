using System.Diagnostics;
using LogSync.Analysis.Pairing;
using Xunit.Abstractions;

namespace LogSync.Analysis.Tests.Pairing;

[Trait("Category", "Perf")]
public class PairingPerfTests(ITestOutputHelper output)
{
    [Fact]
    public void OneMillionEntries_PairsWithinFiveSeconds()
    {
        var entries = PerfData.Generate(500_000);
        var engine = new PairingEngine();

        var sw = Stopwatch.StartNew();
        var result = engine.Pair(entries);
        sw.Stop();

        output.WriteLine($"Pair({entries.Count:N0} kayıt) = {sw.ElapsedMilliseconds} ms, {result.Count:N0} exchange");
        Assert.Equal(500_000, result.Count);
        Assert.All(result, x => Assert.True(x.IsComplete));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Eşleştirme {sw.ElapsedMilliseconds} ms sürdü");
    }
}
