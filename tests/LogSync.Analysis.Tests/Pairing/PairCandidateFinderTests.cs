using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using LogSync.Core.Models;
using static LogSync.Analysis.Tests.TestData;

namespace LogSync.Analysis.Tests.Pairing;

public class PairCandidateFinderTests
{
    private static readonly PairingEngine Engine = new();

    private static EntryIndex Index(params LogEntry[] entries) => EntryIndex.Build(Engine.Pair(entries));

    [Fact]
    public void RanksByClues_ThenByTime()
    {
        var req = Req(0, 0) with { ThreadId = "1", Operation = "Get", Identifiers = Ids((IdentifierKeys.Tckn, FakeTckn)) };
        var near = Resp(5, 1) with { ThreadId = "2", Operation = "OtherResponse" };
        var sameId = Resp(6, 3) with { ThreadId = "3", Identifiers = Ids((IdentifierKeys.Tckn, FakeTckn)) };
        var sameOp = Resp(7, 9, FileB) with { ThreadId = "4", Operation = "GetResponse" };

        var result = PairCandidateFinder.Find(Index(req, near, sameId, sameOp), req);

        Assert.Equal([sameOp.Id, sameId.Id, near.Id], result.Select(c => c.Entry.Id));
        Assert.Equal(CandidateReasons.Operation, result[0].Reasons);
        Assert.Equal(TimeSpan.FromSeconds(9), result[0].Delay);
    }

    [Fact]
    public void ResponseBeforeRequest_OrTooLate_IsNotOffered()
    {
        var early = Resp(0, 0) with { ThreadId = "2" };
        var req = Req(1, 10) with { ThreadId = "1" };
        var late = Resp(5, 10 + 601) with { ThreadId = "3" };
        Assert.Empty(PairCandidateFinder.Find(Index(early, req, late), req));
    }

    [Fact]
    public void ForResponse_OffersRequests_AndMarksTaken()
    {
        var req = Req(0, 0) with { ThreadId = "1", Operation = "X" };
        var first = Resp(1, 1) with { ThreadId = "1", Operation = "XResponse" };
        var second = Resp(2, 2) with { ThreadId = "1", Operation = "XResponse" };

        var candidate = Assert.Single(PairCandidateFinder.Find(Index(req, first, second), second));
        Assert.Equal(req.Id, candidate.Entry.Id);
        Assert.True(candidate.IsTaken);
    }

    [Fact]
    public void UnknownTime_UsesNearbySequenceInSameFile()
    {
        var req = Req(0, null) with { ThreadId = "1" };
        var near = Resp(10, null) with { ThreadId = "2" };
        var far = Resp(500, null) with { ThreadId = "3" };
        Assert.Equal([near.Id], PairCandidateFinder.Find(Index(req, near, far), req).Select(c => c.Entry.Id));
    }

    [Fact]
    public void ManualLink_WinsOverRules_AndStaleLinkIsIgnored()
    {
        var req = Req(0, 0) with { ThreadId = "1", Operation = "X" };
        var auto = Resp(1, 1) with { ThreadId = "1", Operation = "XResponse" };
        var chosen = Resp(2, 2) with { ThreadId = "9", Operation = "YResponse" };

        var result = Engine.Pair([req, auto, chosen], new Dictionary<long, long> { [req.Id] = chosen.Id, [-1] = -2 });

        var ex = ExchangeOf(result, req);
        Assert.Same(chosen, ex.Response);
        Assert.Equal(PairingMethod.Manual, ex.Method);
        Assert.False(ExchangeOf(result, auto).IsComplete);
    }
}
