using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using static LogSync.Analysis.Tests.TestData;

namespace LogSync.Analysis.Tests.Search;

public class SearchEngineTests
{
    private readonly SearchEngine _engine = new();

    /// <summary>Gövdeleri depoya taşır (uygulamadaki gibi bellekteki Body boşaltılır) ve eşleştirir.</summary>
    private static (IReadOnlyList<LogExchange> Exchanges, CountingRepository Repo) Load(params LogEntry[] entries)
    {
        var repo = new CountingRepository();
        repo.AddBodies(entries.Select(e => (e.Id, e.Body)).ToList());
        var stripped = entries.Select(e => e with { BodyLength = e.Body.Length, Body = string.Empty });
        return (new PairingEngine().Pair(stripped), repo);
    }

    /// <summary>svclog benzeri çift: kimlik yalnızca request gövdesinde.</summary>
    private static (LogEntry Req, LogEntry Resp) SvclogPair(long seq, double seconds, string tckn = FakeTckn) =>
        (Req(seq, seconds) with
        {
            ThreadId = "14",
            Operation = "InquireCustomerRequestMessage",
            Summary = "InquireCustomerRequestMessage",
            Body = $"<s:Envelope><s:Body><InquireCustomerRequestMessage><Tckn>{tckn}</Tckn></InquireCustomerRequestMessage></s:Body></s:Envelope>",
            Identifiers = Ids((IdentifierKeys.Tckn, tckn))
        },
        Resp(seq + 1, seconds + 0.3) with
        {
            ThreadId = "14",
            Operation = "InquireCustomerResponseMessage",
            Summary = "InquireCustomerResponseMessage",
            Body = "<s:Envelope><s:Body><InquireCustomerResponseMessage><Status>OK</Status><Gsm>5000000001</Gsm></InquireCustomerResponseMessage></s:Body></s:Envelope>",
            Identifiers = Ids((IdentifierKeys.Gsm, FakeGsm))
        });

    [Fact]
    public void IdentifierOnlyOnRequest_ReturnsWholePair()
    {
        var (req, resp) = SvclogPair(0, 0);
        var noise = None(5, 10) with { Body = "unrelated" };
        var (ex, repo) = Load(req, resp, noise);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = [FakeTckn] });

        var row = Assert.Single(result.Rows);
        Assert.Equal(req.Id, row.Exchange.Request!.Id);
        Assert.Equal(resp.Id, row.Exchange.Response!.Id);
        Assert.Equal(PairingMethod.ThreadAndOperation, row.Exchange.Method);
        Assert.Equal(1, row.RequestMatchCount);
        Assert.Equal(0, row.ResponseMatchCount);
        Assert.Equal(new[] { FakeTckn }, row.MatchedKeywords);
        Assert.Equal(1, result.Summary.CompletePairs);
    }

    [Fact]
    public void IdentifierOnlyOnRequest_PairAwareFalse_ReturnsRequestSideOnly()
    {
        var (req, resp) = SvclogPair(0, 0);
        var (ex, repo) = Load(req, resp);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = [FakeTckn], PairAware = false });

        var row = Assert.Single(result.Rows);
        Assert.Equal(req.Id, row.Exchange.Request!.Id);
        Assert.Null(row.Exchange.Response);
        Assert.True(row.Source.IsComplete);
        Assert.Equal(1, result.Summary.RequestOnly);
    }

    [Fact]
    public void BodyOnlyMatch_UsesRepository_OncePerKeyword()
    {
        var a = None(0) with { Body = "payload ABC-123 here" };
        var b = None(1) with { Body = "other XYZ-9 text" };
        var c = None(2) with { Body = "nothing" };
        var (ex, repo) = Load(a, b, c);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = ["abc-123", "xyz-9", "missing"] });

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(3, repo.FindCalls);
    }

    [Fact]
    public void WithoutRepository_SearchesInMemoryBody()
    {
        var a = None(0) with { Body = "payload ABC-123 here" };
        var ex = new PairingEngine().Pair([a, None(1) with { Body = "x" }]);

        var result = _engine.Search(ex, null, new SearchQuery { Keywords = ["abc-123"] });

        Assert.Same(a, Assert.Single(result.Rows).Exchange.Primary);
    }

    [Fact]
    public void Keywords_AreOr_AndMatchFields()
    {
        var bySummary = None(0) with { Summary = "POST /customer/update" };
        var byEndpoint = None(1) with { Endpoint = "https://api.example.test/orders" };
        var byOperation = None(2) with { Operation = "CancelOrder" };
        var byTag = None(3) with { Tag = "OkHttp" };
        var byStatus = None(4) with { StatusCode = "503" };
        var none = None(5) with { Summary = "idle" };
        var (ex, repo) = Load(bySummary, byEndpoint, byOperation, byTag, byStatus, none);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = ["CUSTOMER", "orders", "cancel", "okhttp", "503"] });

        Assert.Equal(5, result.Rows.Count);
        Assert.Equal(5, result.Summary.MatchedRows);
        Assert.DoesNotContain(result.Rows, r => r.Exchange.Primary.Id == none.Id);
    }

    [Fact]
    public void MatchCounts_CountDistinctKeywordsPerSide()
    {
        var (req, resp) = SvclogPair(0, 0);
        var (ex, repo) = Load(req, resp);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = [FakeTckn, "InquireCustomer", "Status"] });

        var row = Assert.Single(result.Rows);
        Assert.Equal(2, row.RequestMatchCount);
        Assert.Equal(2, row.ResponseMatchCount);
        Assert.Equal(3, row.MatchedKeywords.Count);
    }

    [Fact]
    public void GsmKeyword_InAnyCommonForm_MatchesNormalizedIdentifier()
    {
        var e = None(0) with { Identifiers = Ids((IdentifierKeys.Gsm, FakeGsm)) };
        var ex = new PairingEngine().Pair([e]);

        foreach (var form in new[] { "05000000001", "905000000001", "+905000000001", FakeGsm })
            Assert.Single(_engine.Search(ex, null, new SearchQuery { Keywords = [form] }).Rows);
    }

    [Fact]
    public void TurkishDottedAndDotlessI_AreEquivalent()
    {
        var a = None(0) with { Body = "Adres: İSTANBUL" };
        var b = None(1) with { Summary = "ısparta şubesi" };
        var (ex, repo) = Load(a, b);

        Assert.Single(_engine.Search(ex, repo, new SearchQuery { Keywords = ["istanbul"] }).Rows);
        Assert.Single(_engine.Search(ex, repo, new SearchQuery { Keywords = ["ISPARTA"] }).Rows);
        Assert.Single(_engine.Search(ex, repo, new SearchQuery { Keywords = ["İstanbul"] }).Rows);
    }

    // ---- Hariç tutma ----

    [Fact]
    public void Exclude_InResponseBody_RemovesWholeExchange()
    {
        var (req, resp) = SvclogPair(0, 0);
        var (req2, resp2) = SvclogPair(10, 50);
        var (ex, repo) = Load(req, resp with { Body = resp.Body + "<Debug>heartbeat</Debug>" }, req2, resp2);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = [FakeTckn], Excludes = ["HEARTBEAT"] });

        var row = Assert.Single(result.Rows);
        Assert.Equal(req2.Id, row.Exchange.Request!.Id);
    }

    [Fact]
    public void Exclude_InField_RemovesExchange_EvenWithoutKeywords()
    {
        var keep = None(0) with { Summary = "GET /a" };
        var drop = None(1) with { Endpoint = "/health/ping" };
        var (ex, repo) = Load(keep, drop);

        var result = _engine.Search(ex, repo, new SearchQuery { Excludes = ["health"] });

        Assert.Equal(keep.Id, Assert.Single(result.Rows).Exchange.Primary.Id);
        Assert.Equal(1, result.Summary.FilteredExchanges);
    }

    // ---- Filtreler ----

    [Fact]
    public void TimeFilter_KeepsNullTimestamps_AndFlagsThem()
    {
        var inRange = None(0, 3600);       // 10:00
        var outOfRange = None(1, 0);       // 09:00
        var unknown = None(2, null);
        var (ex, repo) = Load(inRange, outOfRange, unknown);

        var result = _engine.Search(ex, repo, new SearchQuery
        {
            TimeFrom = new TimeOnly(9, 30),
            TimeTo = new TimeOnly(10, 30)
        });

        Assert.Equal(2, result.Rows.Count);
        Assert.Contains(result.Rows, r => r.Exchange.Primary.Id == inRange.Id && !r.TimeUnknown);
        Assert.Contains(result.Rows, r => r.Exchange.Primary.Id == unknown.Id && r.TimeUnknown);
        Assert.Equal(1, result.Summary.TimeUnknownRows);
    }

    [Fact]
    public void TimeFilter_UsesLogWallClock_AndInclusiveEndSecond()
    {
        var at = None(0, 0.9);              // 09:00:00.900 (+03:00)
        var after = None(1, 1);             // 09:00:01
        var (ex, repo) = Load(at, after);

        var result = _engine.Search(ex, repo, new SearchQuery { TimeFrom = new TimeOnly(9, 0), TimeTo = new TimeOnly(9, 0, 0) });

        Assert.Equal(at.Id, Assert.Single(result.Rows).Exchange.Primary.Id);
    }

    [Fact]
    public void TimeFilter_AcrossMidnight()
    {
        var late = None(0, 14 * 3600 + 1800);   // 23:30
        var early = None(1, 15 * 3600 + 600);   // ertesi gün 00:10
        var noon = None(2, 3 * 3600);           // 12:00
        var (ex, repo) = Load(late, early, noon);

        var result = _engine.Search(ex, repo, new SearchQuery { TimeFrom = new TimeOnly(23, 0), TimeTo = new TimeOnly(1, 0) });

        Assert.Equal(new[] { late.Id, early.Id }, result.Rows.Select(r => r.Exchange.Primary.Id));
    }

    [Fact]
    public void DateFilter_IsInclusive()
    {
        var day1 = None(0, 0);
        var day2 = None(1, 86400);
        var day3 = None(2, 2 * 86400);
        var (ex, repo) = Load(day1, day2, day3);

        var result = _engine.Search(ex, repo, new SearchQuery
        {
            DateFrom = DateOnly.FromDateTime(T0.DateTime),
            DateTo = DateOnly.FromDateTime(T0.DateTime.AddDays(1))
        });

        Assert.Equal(new[] { day1.Id, day2.Id }, result.Rows.Select(r => r.Exchange.Primary.Id));
    }

    [Fact]
    public void TimeFilter_PairAware_KeepsSideOutsideRange()
    {
        // Request 09:59:59.9, response 10:00:00.2 → saat filtresi 10:00-11:00: çift bölünmez.
        var req = Req(0, 3599.9) with { RecordKey = "r" };
        var resp = Resp(1, 3600.2) with { RecordKey = "r" };
        var (ex, repo) = Load(req, resp);

        var result = _engine.Search(ex, repo, new SearchQuery { TimeFrom = new TimeOnly(10, 0), TimeTo = new TimeOnly(11, 0) });

        Assert.True(Assert.Single(result.Rows).Exchange.IsComplete);
    }

    [Fact]
    public void LevelFilter_PairAware_ReturnsBothSides()
    {
        var req = Req(0, 0) with { RecordKey = "r1", Level = LogLevel.Info };
        var resp = Resp(1, 1) with { RecordKey = "r1", Level = LogLevel.Error };
        var ok = None(2, 2) with { Level = LogLevel.Info };
        var (ex, repo) = Load(req, resp, ok);

        var aware = _engine.Search(ex, repo, new SearchQuery { Levels = new HashSet<LogLevel> { LogLevel.Error } });
        var plain = _engine.Search(ex, repo, new SearchQuery { Levels = new HashSet<LogLevel> { LogLevel.Error }, PairAware = false });

        Assert.True(Assert.Single(aware.Rows).Exchange.IsComplete);
        Assert.Equal(1, aware.Summary.EntriesPerLevel[LogLevel.Error]);
        Assert.Equal(1, aware.Summary.EntriesPerLevel[LogLevel.Info]);
        var only = Assert.Single(plain.Rows).Exchange;
        Assert.Null(only.Request);
        Assert.Equal(resp.Id, only.Response!.Id);
    }

    [Fact]
    public void DirectionAndFileFilters()
    {
        var a = Req(0, 0, FileA) with { Endpoint = "/x" };
        var b = Resp(0, 1, FileB) with { Endpoint = "/y" };
        var c = None(1, 2, FileB);
        var (ex, repo) = Load(a, b, c);

        var byDir = _engine.Search(ex, repo, new SearchQuery { Directions = new HashSet<LogDirection> { LogDirection.Response } });
        var byFile = _engine.Search(ex, repo, new SearchQuery { Files = new HashSet<string> { FileB.ToUpperInvariant() } });

        Assert.Equal(b.Id, Assert.Single(byDir.Rows).Exchange.Primary.Id);
        Assert.Equal(2, byFile.Rows.Count);
        Assert.Equal(2, byFile.Summary.EntriesPerFile[FileB]);
    }

    // ---- OnlyMatches / özet ----

    [Fact]
    public void OnlyMatchesFalse_ReturnsAllFiltered_WithZeroCounts()
    {
        var (req, resp) = SvclogPair(0, 0);
        var other = None(5, 10) with { Summary = "idle", Level = LogLevel.Warning };
        var (ex, repo) = Load(req, resp, other);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = [FakeTckn], OnlyMatches = false });

        Assert.Equal(2, result.Rows.Count);
        var nonMatch = result.Rows.Single(r => r.Exchange.Primary.Id == other.Id);
        Assert.Equal(0, nonMatch.RequestMatchCount + nonMatch.ResponseMatchCount);
        Assert.False(nonMatch.IsMatch);
        Assert.Equal(1, result.Summary.MatchedRows);
        Assert.Equal(1, result.Summary.Singles);
    }

    [Fact]
    public void NoKeywords_ReturnsEverything()
    {
        var (req, resp) = SvclogPair(0, 0);
        var orphan = Resp(7, 99) with { Endpoint = "/zzz" };
        var (ex, repo) = Load(req, resp, orphan);

        var result = _engine.Search(ex, repo, new SearchQuery());

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(2, result.Summary.TotalExchanges);
        Assert.Equal(1, result.Summary.CompletePairs);
        Assert.Equal(1, result.Summary.ResponseOnly);
        Assert.Equal(0, result.Summary.MatchedRows);
        Assert.Equal(0, repo.FindCalls);
    }

    [Fact]
    public void Rows_PreserveExchangeOrder()
    {
        var entries = Enumerable.Range(0, 50).Select(i => None(i, 100 - i) with { Summary = "k" + i }).ToArray();
        var (ex, repo) = Load(entries);

        var result = _engine.Search(ex, repo, new SearchQuery { Keywords = ["k"] });

        Assert.Equal(ex.Select(x => x.Primary.Id), result.Rows.Select(r => r.Exchange.Primary.Id));
    }

    [Fact]
    public void Cancellation_Throws()
    {
        var (req, resp) = SvclogPair(0, 0);
        var (ex, repo) = Load(req, resp);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            _engine.Search(ex, repo, new SearchQuery { Keywords = [FakeTckn] }, cts.Token));
    }

    [Fact]
    public void Cancellation_Throws_OnLargeParallelPath()
    {
        var entries = PerfData.Generate(30_000);
        var ex = new PairingEngine().Pair(entries);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => _engine.Search(ex, null, new SearchQuery(), cts.Token));
    }

    // ---- İlgilileri bul ----

    [Fact]
    public void FindRelatedKeywords_CollectsBothSides()
    {
        var (req, resp) = SvclogPair(0, 0);
        var ex = new LogExchange
        {
            Request = req with { Identifiers = Ids((IdentifierKeys.Tckn, FakeTckn), ("SessionId", "abc"), (IdentifierKeys.Gsm, FakeGsm)) },
            Response = resp,
            Method = PairingMethod.ThreadAndOperation
        };

        var related = _engine.FindRelatedKeywords(ex);

        Assert.Equal(new[] { FakeTckn, FakeGsm, "abc" }, related);
    }

    [Fact]
    public void FindRelated_ThenSearch_FindsOtherExchangesOfSameCustomer()
    {
        // Müşteri: ilk çağrıda TCKN, ikinci çağrının cevabında GSM görünür.
        var (req1, resp1) = SvclogPair(0, 0);
        var req2 = Req(10, 30) with { RecordKey = "q", Summary = "GetInvoices" };
        var resp2 = Resp(11, 31) with { RecordKey = "q", Body = "<Invoice><Msisdn>5000000001</Msisdn></Invoice>" };
        var (ex, repo) = Load(req1, resp1, req2, resp2);

        var first = _engine.Search(ex, repo, new SearchQuery { Keywords = [FakeTckn] });
        var related = _engine.FindRelatedKeywords(Assert.Single(first.Rows).Exchange);
        var second = _engine.Search(ex, repo, new SearchQuery { Keywords = related });

        Assert.Equal(2, second.Rows.Count);
        Assert.All(second.Rows, r => Assert.True(r.Exchange.IsComplete));
    }

    /// <summary>FindIdsContaining çağrılarını sayan bellek içi depo.</summary>
    private sealed class CountingRepository : ILogRepository
    {
        private readonly InMemoryLogRepository _inner = new();
        public int FindCalls { get; private set; }

        public void AddBodies(IReadOnlyList<(long Id, string Body)> bodies) => _inner.AddBodies(bodies);
        public string GetBody(long id) => _inner.GetBody(id);

        public IReadOnlySet<long> FindIdsContaining(string text, CancellationToken cancellationToken = default)
        {
            FindCalls++;
            return _inner.FindIdsContaining(text, cancellationToken);
        }

        public void Remove(IReadOnlyCollection<long> ids) => _inner.Remove(ids);
        public void Clear() => _inner.Clear();
        public void Dispose() => _inner.Dispose();
    }
}
