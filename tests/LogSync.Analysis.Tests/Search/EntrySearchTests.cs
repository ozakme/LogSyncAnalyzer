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
    public void HidingRequestSource_HidesItsResponseToo()
    {
        var (req, resp) = Pair();
        req = req with { Endpoint = "/svc/x" };
        var noisy = None(5, 5) with { Tag = "a.Noisy" };
        var other = None(6, 6) with { Tag = "a.Other" };
        var untagged = None(7, 7);
        var index = Index(req, resp, noisy, other, untagged);
        Assert.Equal([other.Id, untagged.Id], Ids(index, new SearchQuery { HiddenSources = new HashSet<string> { "/svc/x", "a.Noisy" } }));
        Assert.Equal([req.Id, resp.Id], Ids(index, new SearchQuery { OnlySource = "/svc/x" }));
    }

    [Fact]
    public void ThreadFilter_IsPerFile_AndIdentifierFilterIsExact()
    {
        var a = None(0, 0) with { ThreadId = "7", Identifiers = TestData.Ids(("Session", "s1")) };
        var b = None(1, 1) with { ThreadId = "7", Identifiers = TestData.Ids(("Session", "s12")) };
        var elsewhere = None(0, 2, FileB) with { ThreadId = "7" };
        var c = None(2, 3) with { ThreadId = "8", Identifiers = TestData.Ids(("Session", "s1")) };
        var index = Index(a, b, elsewhere, c);
        Assert.Equal([a.Id, b.Id], Ids(index, new SearchQuery { Thread = (FileA, "7") }));
        Assert.Equal([a.Id, c.Id], Ids(index, new SearchQuery { Identifier = ("Session", "s1") }));
    }

    [Fact]
    public void InstantRange_IsInclusive_AndKeepsUnknownTimes()
    {
        var e = new[] { None(0, 0), None(1, 1), None(2, 2), None(3, 3), None(4, null) };
        Assert.Equal([e[1].Id, e[2].Id, e[4].Id], Ids(Index(e), new SearchQuery { InstantFrom = T0.AddSeconds(1), InstantTo = T0.AddSeconds(2) }));
    }

    [Fact]
    public void Timeline_CountsEveryTimedRow_AndMapsPositions()
    {
        var rows = _engine.SearchEntries(Index(None(0, 0), None(1, 1) with { Level = LogLevel.Error }, None(2, 9) with { Level = LogLevel.Warning },
            None(3, 10) with { Level = LogLevel.Fatal }, None(4, null)), null, new SearchQuery());
        Assert.Equal(2, rows.ErrorRows);
        var t = TimelineHistogram.Build(rows.Rows, 10)!;
        Assert.Equal([1, 1, 0, 0, 0, 0, 0, 0, 0, 2], t.Buckets.Select(b => b.Total));
        Assert.Equal(new TimelineBucket(2, 1, 1), t.Buckets[9]);
        Assert.Equal(T0.AddSeconds(5), t.At(.5));
        Assert.Equal(.5, t.PositionOf(T0.AddSeconds(5)));
        Assert.Null(t.PositionOf(T0.AddSeconds(11)));
        Assert.Null(TimelineHistogram.Build([]));
    }

    [Fact]
    public void EmptyIndex_ReturnsNothing() => Assert.Empty(_engine.SearchEntries(EntryIndex.Empty, null, new SearchQuery()).Rows);
}
