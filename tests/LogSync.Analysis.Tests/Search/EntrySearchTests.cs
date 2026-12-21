using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using LogSync.Core.Models;
using static LogSync.Analysis.Tests.TestData;

namespace LogSync.Analysis.Tests.Search;

public class EntrySearchTests
{
    private readonly SearchEngine _engine = new();

    private static EntryIndex Index(params LogEntry[] entries) => EntryIndex.Build(new PairingEngine().Pair(entries));

    private static (LogEntry Req, LogEntry Resp) Pair() =>
        (Req(0, 0) with { ThreadId = "1", Operation = "X", Body = "aranan" },
         Resp(2, 2) with { ThreadId = "1", Operation = "XResponse", Body = "cevap", Level = LogLevel.Error });

    private long[] Ids(EntryIndex index, SearchQuery q) => _engine.SearchEntries(index, null, q).Rows.Select(r => r.Entry.Id).ToArray();

    [Fact]
    public void EveryEntryIsItsOwnRow_InLogOrder()
    {
        var (req, resp) = Pair();
        var between = None(1, 1);
        var unknown = None(3, null);

        var result = _engine.SearchEntries(Index(unknown, resp, between, req), null, new SearchQuery());

        Assert.Equal([req.Id, between.Id, resp.Id, unknown.Id], result.Rows.Select(r => r.Entry.Id));
        Assert.Equal(1, result.CompletePairs);
        Assert.Equal(resp.Id, result.Rows[0].Partner!.Id);
    }

    [Fact]
    public void KeywordOnRequest_BringsResponseAsPartnerRow()
    {
        var (req, resp) = Pair();
        var result = _engine.SearchEntries(Index(req, resp, None(5, 5)), null, new SearchQuery { Keywords = ["aranan"] });

        Assert.Equal([req.Id, resp.Id], result.Rows.Select(r => r.Entry.Id));
        Assert.Equal([false, true], result.Rows.Select(r => r.IsPartner));
        Assert.Equal(1, result.MatchedRows);
    }

    [Fact]
    public void PairAwareOff_ReturnsOnlyOwnMatches()
    {
        var (req, resp) = Pair();
        Assert.Equal([req.Id], Ids(Index(req, resp), new SearchQuery { Keywords = ["aranan"], PairAware = false }));
    }

    [Fact]
    public void FiltersApplyToTheRowItself_KeywordMayComeFromPartner()
    {
        var (req, resp) = Pair();
        var index = Index(req, resp);
        Assert.Equal([req.Id], Ids(index, new SearchQuery { Directions = new HashSet<LogDirection> { LogDirection.Request } }));
        Assert.Equal([resp.Id], Ids(index, new SearchQuery { Keywords = ["aranan"], Levels = new HashSet<LogLevel> { LogLevel.Error } }));
    }

    [Fact]
    public void ExcludeOnOneSide_RemovesBoth()
    {
        var (req, resp) = Pair();
        var other = None(5, 5);
        Assert.Equal([other.Id], Ids(Index(req, resp, other), new SearchQuery { Excludes = ["aranan"] }));
    }

    [Fact]
    public void EmptyIndex_ReturnsNothing() => Assert.Empty(_engine.SearchEntries(EntryIndex.Empty, null, new SearchQuery()).Rows);
}
