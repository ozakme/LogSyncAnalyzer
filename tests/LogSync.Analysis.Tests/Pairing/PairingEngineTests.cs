using LogSync.Analysis.Pairing;
using LogSync.Core.Models;
using static LogSync.Analysis.Tests.TestData;

namespace LogSync.Analysis.Tests.Pairing;

public class PairingEngineTests
{
    private readonly PairingEngine _engine = new();

    private static void AssertPair(IReadOnlyList<LogExchange> result, LogEntry req, LogEntry resp, PairingMethod method)
    {
        var ex = ExchangeOf(result, req);
        Assert.Same(req, ex.Request);
        Assert.Same(resp, ex.Response);
        Assert.Equal(method, ex.Method);
    }

    private static void AssertOrphan(IReadOnlyList<LogExchange> result, LogEntry entry)
    {
        var ex = ExchangeOf(result, entry);
        Assert.False(ex.IsComplete);
        Assert.Equal(PairingMethod.None, ex.Method);
    }

    // ---- Kural 1: SameRecord ----

    [Fact]
    public void SameRecord_PairsSplitDbRow()
    {
        var req = Req(0, 0, @"C:\logs\db.xml") with { RecordKey = "db.xml#42" };
        var resp = Resp(1, 1, @"C:\logs\db.xml") with { RecordKey = "db.xml#42" };

        var result = _engine.Pair([resp, req]);

        Assert.Single(result);
        AssertPair(result, req, resp, PairingMethod.SameRecord);
    }

    [Fact]
    public void SameRecord_WorksAcrossFiles()
    {
        var req = Req(5, 0, FileA) with { RecordKey = "export#7" };
        var resp = Resp(0, 2, FileB) with { RecordKey = "export#7" };

        AssertPair(_engine.Pair([req, resp]), req, resp, PairingMethod.SameRecord);
    }

    [Fact]
    public void SameRecord_DoesNotRequireTimeOrder()
    {
        // DB satırında başlangıç/bitiş tarihleri bozuk olsa da aynı satır kesin eşleşmedir.
        var req = Req(0, 100) with { RecordKey = "r#1" };
        var resp = Resp(1, 0) with { RecordKey = "r#1" };

        AssertPair(_engine.Pair([req, resp]), req, resp, PairingMethod.SameRecord);
    }

    // ---- Kural 2: MessageIdRelatesTo ----

    [Fact]
    public void MessageId_PairsByRelatesTo_AcrossFilesAndThreads()
    {
        var req = Req(0, 0, FileA) with { MessageId = "urn:uuid:0f8fad5b-d9cb-469f-a165-70867728950e", ThreadId = "5" };
        var resp = Resp(9, 3, FileB) with { RelatesTo = "urn:uuid:0F8FAD5B-D9CB-469F-A165-70867728950E", ThreadId = "8" };

        AssertPair(_engine.Pair([resp, req]), req, resp, PairingMethod.MessageIdRelatesTo);
    }

    // ---- Kural 3: ThreadAndOperation ----

    [Fact]
    public void ThreadAndOperation_PairsSvclogMessages()
    {
        var req = Req(0, 0) with { ThreadId = "12", Operation = "InquireCustomerRequestMessage" };
        var other = None(1, 0.1);
        var resp = Resp(2, 0.454) with { ThreadId = "12", Operation = "InquireCustomerResponseMessage" };

        var result = _engine.Pair([req, other, resp]);

        AssertPair(result, req, resp, PairingMethod.ThreadAndOperation);
        Assert.Equal(TimeSpan.FromMilliseconds(454), ExchangeOf(result, req).Duration);
    }

    [Fact]
    public void ThreadAndOperation_OperationlessRestCallsPairOnSameThread()
    {
        var r1 = Req(0, 0) with { ThreadId = "7" };
        var r2 = Req(1, 0.1) with { ThreadId = "8" };
        var named = Resp(2, 0.2) with { ThreadId = "7", Operation = "GetOrderResponse" };
        var p2 = Resp(3, 0.3) with { ThreadId = "8" };
        var p1 = Resp(4, 0.4) with { ThreadId = "7" };

        var result = _engine.Pair([r1, r2, named, p2, p1]);

        AssertPair(result, r1, p1, PairingMethod.ThreadAndOperation);
        AssertPair(result, r2, p2, PairingMethod.ThreadAndOperation);
        Assert.Null(ExchangeOf(result, named).Request);
    }

    [Fact]
    public void ThreadAndOperation_InterleavedThreads()
    {
        var r1 = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder" };
        var r2 = Req(1, 1) with { ThreadId = "2", Operation = "GetOrder" };
        var p2 = Resp(2, 2) with { ThreadId = "2", Operation = "GetOrderResponse" };
        var p1 = Resp(3, 3) with { ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([r1, r2, p2, p1]);

        AssertPair(result, r1, p1, PairingMethod.ThreadAndOperation);
        AssertPair(result, r2, p2, PairingMethod.ThreadAndOperation);
    }

    [Fact]
    public void ThreadAndOperation_SameOperationTwiceOnThread_IsFifo()
    {
        var r1 = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder" };
        var p1 = Resp(1, 1) with { ThreadId = "1", Operation = "GetOrderResponse" };
        var r2 = Req(2, 2) with { ThreadId = "1", Operation = "GetOrder" };
        var p2 = Resp(3, 3) with { ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([p2, r2, p1, r1]);

        AssertPair(result, r1, p1, PairingMethod.ThreadAndOperation);
        AssertPair(result, r2, p2, PairingMethod.ThreadAndOperation);
    }

    [Fact]
    public void ThreadAndOperation_OverlappingRequests_AreFifo()
    {
        var r1 = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder" };
        var r2 = Req(1, 1) with { ThreadId = "1", Operation = "GetOrder" };
        var p1 = Resp(2, 2) with { ThreadId = "1", Operation = "GetOrderResponse" };
        var p2 = Resp(3, 3) with { ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([r1, r2, p1, p2]);

        AssertPair(result, r1, p1, PairingMethod.ThreadAndOperation);
        AssertPair(result, r2, p2, PairingMethod.ThreadAndOperation);
    }

    [Fact]
    public void ResponseBeforeRequest_IsNotPaired()
    {
        var resp = Resp(0, 0) with { ThreadId = "1", Operation = "GetOrderResponse", Endpoint = "/orders" };
        var req = Req(1, 1) with { ThreadId = "1", Operation = "GetOrder", Endpoint = "/orders" };

        var result = _engine.Pair([req, resp]);

        Assert.Equal(2, result.Count);
        AssertOrphan(result, req);
        AssertOrphan(result, resp);
    }

    [Fact]
    public void ResponseTimestampBeforeRequest_IsNotPaired_EvenIfLaterInFile()
    {
        var req = Req(0, 10) with { ThreadId = "1", Operation = "GetOrder" };
        var resp = Resp(1, 5) with { ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([req, resp]);

        AssertOrphan(result, req);
        AssertOrphan(result, resp);
    }

    [Fact]
    public void GapOverTenMinutes_IsNotPaired()
    {
        var req = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder", Endpoint = "/orders" };
        var resp = Resp(1, 11 * 60) with { ThreadId = "1", Operation = "GetOrderResponse", Endpoint = "/orders" };

        var result = _engine.Pair([req, resp]);

        AssertOrphan(result, req);
        AssertOrphan(result, resp);
    }

    [Fact]
    public void GapOverTenMinutes_ExpiredRequestDoesNotBlockNextOne()
    {
        var stale = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder" };
        var fresh = Req(1, 700) with { ThreadId = "1", Operation = "GetOrder" };
        var resp = Resp(2, 701) with { ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([stale, fresh, resp]);

        AssertPair(result, fresh, resp, PairingMethod.ThreadAndOperation);
        AssertOrphan(result, stale);
    }

    [Fact]
    public void GapExactlyTenMinutes_IsPaired()
    {
        var req = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder" };
        var resp = Resp(1, 600) with { ThreadId = "1", Operation = "GetOrderResponse" };

        AssertPair(_engine.Pair([req, resp]), req, resp, PairingMethod.ThreadAndOperation);
    }

    [Fact]
    public void ThreadAndOperation_NullTimestamps_UseSequenceOrder()
    {
        var r1 = Req(0, null) with { ThreadId = "1", Operation = "GetOrder" };
        var p0 = Resp(1, null) with { ThreadId = "1", Operation = "GetOrderResponse" };
        var r2 = Req(5, null) with { ThreadId = "1", Operation = "GetOrder" };
        var p2 = Resp(9, null) with { ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([p2, r2, p0, r1]);

        AssertPair(result, r1, p0, PairingMethod.ThreadAndOperation);
        AssertPair(result, r2, p2, PairingMethod.ThreadAndOperation);
    }

    [Fact]
    public void ThreadAndOperation_IsSameFileOnly()
    {
        var req = Req(0, 0, FileA) with { ThreadId = "1", Operation = "GetOrder" };
        var resp = Resp(1, 1, FileB) with { ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([req, resp]);

        AssertOrphan(result, req);
        AssertOrphan(result, resp);
    }

    // ---- Kural 4: UrlOrder ----

    [Fact]
    public void UrlOrder_PairsSameEndpointFifo()
    {
        var ra = Req(0, 0, @"C:\logs\app.log") with { Endpoint = "https://api.example.test/a" };
        var rb = Req(1, 0.1, @"C:\logs\app.log") with { Endpoint = "https://api.example.test/b" };
        var pb = Resp(2, 0.2, @"C:\logs\app.log") with { Endpoint = "https://api.example.test/B" };
        var pa = Resp(3, 0.3, @"C:\logs\app.log") with { Endpoint = "https://api.example.test/a" };

        var result = _engine.Pair([ra, rb, pb, pa]);

        AssertPair(result, ra, pa, PairingMethod.UrlOrder);
        AssertPair(result, rb, pb, PairingMethod.UrlOrder);
    }

    [Fact]
    public void UrlOrder_WithOperations_RequiresCompatibleNames()
    {
        // Async WCF: cevap başka thread'de; aynı endpoint + uyumlu operasyon yine eşleşir, uyumsuz olan eşleşmez.
        var ra = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder", Endpoint = "/svc" };
        var rb = Req(1, 1) with { ThreadId = "2", Operation = "Cancel", Endpoint = "/svc" };
        var pb = Resp(3, 3) with { ThreadId = "7", Operation = "CancelResponse", Endpoint = "/svc" };
        var px = Resp(5, 4) with { ThreadId = "8", Operation = "PingResponse", Endpoint = "/svc" };

        var result = _engine.Pair([ra, rb, pb, px]);

        AssertPair(result, rb, pb, PairingMethod.UrlOrder);
        AssertOrphan(result, ra);
        AssertOrphan(result, px);
    }

    // ---- Kural 5: BlockOrder ----

    [Fact]
    public void BlockOrder_PairsConsecutiveBlocks()
    {
        const string f = @"C:\logs\api.txt";
        var r1 = Req(0, null, f);
        var p1 = Resp(1, null, f);
        var r2 = Req(2, null, f);
        var p2 = Resp(3, null, f);
        var orphan = Resp(5, null, f);

        var result = _engine.Pair([r1, p1, r2, p2, orphan]);

        AssertPair(result, r1, p1, PairingMethod.BlockOrder);
        AssertPair(result, r2, p2, PairingMethod.BlockOrder);
        AssertOrphan(result, orphan);
    }

    [Fact]
    public void BlockOrder_RequiresImmediateSuccessor()
    {
        var req = Req(0, null);
        var resp = Resp(2, null);

        var result = _engine.Pair([req, resp]);

        AssertOrphan(result, req);
        AssertOrphan(result, resp);
    }

    [Fact]
    public void BlockOrder_SkipsContradictingHints()
    {
        var req = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder" };
        var resp = Resp(1, 1) with { ThreadId = "2", Operation = "GetOrderResponse" };
        var req2 = Req(2, 2) with { Operation = "GetOrder" };
        var resp2 = Resp(3, 3) with { Operation = "CancelOrderResponse" };

        var result = _engine.Pair([req, resp, req2, resp2]);

        Assert.All(result, x => Assert.False(x.IsComplete));
    }

    // ---- Öncelik ----

    [Fact]
    public void Priority_SameRecordBeatsThreadAndOperation()
    {
        var req = Req(0, 0) with { RecordKey = "k#1", ThreadId = "1", Operation = "GetOrder" };
        var sameThread = Resp(1, 1) with { ThreadId = "1", Operation = "GetOrderResponse" };
        var sameRecord = Resp(2, 2) with { RecordKey = "k#1", ThreadId = "9" };

        var result = _engine.Pair([req, sameThread, sameRecord]);

        AssertPair(result, req, sameRecord, PairingMethod.SameRecord);
        AssertOrphan(result, sameThread);
    }

    [Fact]
    public void Priority_MessageIdBeatsThreadAndOperation()
    {
        var req = Req(0, 0) with { MessageId = "urn:uuid:1", ThreadId = "1", Operation = "GetOrder" };
        var sameThread = Resp(1, 1) with { ThreadId = "1", Operation = "GetOrderResponse", RelatesTo = "urn:uuid:other" };
        var related = Resp(2, 2) with { RelatesTo = "urn:uuid:1", ThreadId = "9" };

        var result = _engine.Pair([req, sameThread, related]);

        AssertPair(result, req, related, PairingMethod.MessageIdRelatesTo);
        AssertOrphan(result, sameThread);
    }

    [Fact]
    public void Priority_ThreadAndOperationBeatsUrlOrder()
    {
        var r1 = Req(0, 0) with { ThreadId = "1", Operation = "GetOrder", Endpoint = "/svc" };
        var r2 = Req(1, 1) with { ThreadId = "2", Operation = "GetOrder", Endpoint = "/svc" };
        var p2 = Resp(2, 2) with { ThreadId = "2", Operation = "GetOrderResponse", Endpoint = "/svc" };
        var p1 = Resp(3, 3) with { ThreadId = "1", Operation = "GetOrderResponse", Endpoint = "/svc" };

        var result = _engine.Pair([r1, r2, p2, p1]);

        // UrlOrder (FIFO) r1↔p2 verirdi; ThreadAndOperation önce çalıştığı için doğru eşleşme kalır.
        AssertPair(result, r1, p1, PairingMethod.ThreadAndOperation);
        AssertPair(result, r2, p2, PairingMethod.ThreadAndOperation);
    }

    [Fact]
    public void Priority_UrlOrderBeatsBlockOrder()
    {
        var ra = Req(0, 0) with { Endpoint = "/a" };
        var rb = Req(1, 1) with { Endpoint = "/b" };
        var pa = Resp(2, 2) with { Endpoint = "/a" };
        var pb = Resp(3, 3) with { Endpoint = "/b" };

        var result = _engine.Pair([ra, rb, pa, pb]);

        AssertPair(result, ra, pa, PairingMethod.UrlOrder);
        AssertPair(result, rb, pb, PairingMethod.UrlOrder);
    }

    // ---- Tek taraflı / None ----

    [Fact]
    public void Orphans_StayOneSided()
    {
        var req = Req(0, 0) with { Endpoint = "/a" };
        var resp = Resp(5, 1) with { Endpoint = "/b" };

        var result = _engine.Pair([req, resp]);

        Assert.Equal(2, result.Count);
        Assert.Null(ExchangeOf(result, req).Response);
        Assert.Null(ExchangeOf(result, resp).Request);
        Assert.Same(resp, ExchangeOf(result, resp).Primary);
    }

    [Fact]
    public void NoneEntries_BecomeSingleExchanges()
    {
        var a = None(0, 0) with { RecordKey = "x#1", ThreadId = "1", Operation = "GetOrder" };
        var b = None(1, 1) with { RecordKey = "x#1", ThreadId = "1", Operation = "GetOrderResponse" };

        var result = _engine.Pair([a, b]);

        Assert.Equal(2, result.Count);
        Assert.All(result, x =>
        {
            Assert.Equal(PairingMethod.None, x.Method);
            Assert.Null(x.Response);
            Assert.Equal(LogDirection.None, x.Primary.Direction);
        });
    }

    // ---- Sıralama / bütünlük ----

    [Fact]
    public void Output_IsOrderedByStartTimeThenFileThenSequence()
    {
        var late = None(0, 30, FileA);
        var earlyB = None(0, 10, FileB);
        var earlyA2 = None(2, 10, FileA);
        var earlyA1 = None(1, 10, FileA);
        var unknown = None(3, null, FileA);
        var pairReq = Req(4, 20, FileA) with { RecordKey = "r" };
        var pairResp = Resp(5, 5, FileA) with { RecordKey = "r" };

        var result = _engine.Pair([unknown, late, pairResp, earlyB, earlyA2, pairReq, earlyA1]);

        Assert.Equal(
            new[] { earlyA1, earlyA2, earlyB, pairReq, late, unknown },
            result.Select(x => x.Primary));
    }

    [Fact]
    public void EveryEntry_AppearsInExactlyOneExchange()
    {
        var rnd = new Random(1234);
        var entries = new List<LogEntry>();
        string[] files = [FileA, FileB, @"C:\logs\c.log"];
        string[] ops = ["GetOrder", "GetOrderResponse", "Cancel", "CancelResult", "PingRequestMessage", "PingResponseMessage"];
        for (int i = 0; i < 5000; i++)
        {
            var dir = (LogDirection)rnd.Next(3);
            entries.Add(Entry(dir, i, rnd.Next(0, 2000), files[rnd.Next(files.Length)]) with
            {
                ThreadId = rnd.Next(4).ToString(),
                Operation = rnd.Next(3) == 0 ? null : ops[rnd.Next(ops.Length)],
                Endpoint = rnd.Next(2) == 0 ? null : "/e" + rnd.Next(5),
                RecordKey = rnd.Next(10) == 0 ? "rk" + rnd.Next(100) : null,
                MessageId = rnd.Next(10) == 0 ? "m" + rnd.Next(100) : null,
                RelatesTo = rnd.Next(10) == 0 ? "m" + rnd.Next(100) : null
            });
        }

        var result = _engine.Pair(entries);

        var seen = new HashSet<LogEntry>(ReferenceEqualityComparer.Instance);
        foreach (var x in result)
        {
            Assert.True(x.Request is not null || x.Response is not null);
            if (x.Request is { } r) Assert.True(seen.Add(r));
            if (x.Response is { } p) Assert.True(seen.Add(p));
            if (x.IsComplete)
            {
                Assert.Equal(LogDirection.Request, x.Request!.Direction);
                Assert.Equal(LogDirection.Response, x.Response!.Direction);
                Assert.NotEqual(PairingMethod.None, x.Method);
            }
        }
        Assert.Equal(entries.Count, seen.Count);
        for (int i = 1; i < result.Count; i++)
            Assert.True(ExchangeOrder.Compare(result[i - 1], result[i]) <= 0);
    }

    [Fact]
    public void Pair_IsDeterministic_AcrossReruns()
    {
        var entries = new List<LogEntry>();
        for (int i = 0; i < 200; i += 2)
        {
            entries.Add(Req(i, i) with { ThreadId = (i % 3).ToString(), Operation = "Op" });
            entries.Add(Resp(i + 1, i + 0.5) with { ThreadId = (i % 3).ToString(), Operation = "OpResponse" });
        }

        var first = _engine.Pair(entries);
        var second = _engine.Pair(entries.AsEnumerable().Reverse());

        Assert.Equal(first.Select(x => (x.Request, x.Response)), second.Select(x => (x.Request, x.Response)));
    }

    [Fact]
    public void Cancellation_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => _engine.Pair([Req(0), Resp(1)], cts.Token));
    }
}
