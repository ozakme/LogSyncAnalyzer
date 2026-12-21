using LogSync.Analysis.Search;

namespace LogSync.Analysis.Tests;

public class InMemoryLogRepositoryTests
{
    [Fact]
    public void AddGetRemoveClear()
    {
        using var repo = new InMemoryLogRepository();
        repo.AddBodies([(1, "alpha"), (2, "beta"), (3, "gamma")]);

        Assert.Equal("beta", repo.GetBody(2));
        Assert.Equal(string.Empty, repo.GetBody(99));

        repo.Remove([2]);
        Assert.Equal(string.Empty, repo.GetBody(2));
        Assert.Equal(2, repo.Count);

        repo.Clear();
        Assert.Equal(0, repo.Count);
    }

    [Fact]
    public void FindIdsContaining_IsCaseInsensitiveSubstring()
    {
        using var repo = new InMemoryLogRepository();
        repo.AddBodies([(1, "<Tckn>10000000146</Tckn>"), (2, "Status=OK"), (3, "status=failed")]);

        Assert.Equal(new long[] { 1 }, repo.FindIdsContaining("0000001").Order());
        Assert.Equal(new long[] { 2, 3 }, repo.FindIdsContaining("STATUS").Order());
        Assert.Empty(repo.FindIdsContaining("absent"));
        Assert.Empty(repo.FindIdsContaining("  "));
    }

    [Theory]
    [InlineData("İSTANBUL", "istanbul")]
    [InlineData("istanbul", "İSTANBUL")]
    [InlineData("IŞIK", "ışık")]
    [InlineData("ışık", "IŞIK")]
    [InlineData("Iğdır", "ığdır")]
    [InlineData("DİYARBAKIR", "Diyarbakır")]
    public void FindIdsContaining_TreatsTurkishIFormsAsEqual(string body, string query)
    {
        using var repo = new InMemoryLogRepository();
        repo.AddBodies([(7, "adres: " + body)]);

        Assert.Equal(new long[] { 7 }, repo.FindIdsContaining(query));
    }

    [Fact]
    public void FindIdsContaining_ParallelPath_MatchesSequential()
    {
        using var repo = new InMemoryLogRepository();
        repo.AddBodies(Enumerable.Range(0, 50_000).Select(i => ((long)i, $"row {i} {(i % 7 == 0 ? "HIT" : "miss")}")).ToList());

        var ids = repo.FindIdsContaining("hit");

        Assert.Equal(Enumerable.Range(0, 50_000).Count(i => i % 7 == 0), ids.Count);
        Assert.Contains(49_994L, ids);
    }

    [Fact]
    public void FindIdsContaining_HonorsCancellation()
    {
        using var repo = new InMemoryLogRepository();
        repo.AddBodies([(1, "x")]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => repo.FindIdsContaining("x", cts.Token));
    }

    [Fact]
    public void TextMatch_PlainOrdinalIgnoreCaseStillWorks()
    {
        Assert.True(TextMatch.Contains("Hello WORLD", TextMatch.FoldNeedle("world")));
        Assert.False(TextMatch.Contains("Hello", TextMatch.FoldNeedle("help")));
        Assert.False(TextMatch.Contains(null, TextMatch.FoldNeedle("x")));
    }
}
