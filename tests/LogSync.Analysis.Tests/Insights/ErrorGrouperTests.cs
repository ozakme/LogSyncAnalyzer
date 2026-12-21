using System.Diagnostics;
using LogSync.Analysis.Insights;
using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using LogSync.Core.Models;
using Xunit.Abstractions;

namespace LogSync.Analysis.Tests.Insights;

public class ErrorGrouperTests(ITestOutputHelper output)
{
    private static LogEntry Error(long seq, string summary, string? body = null, string? status = null, string tag = "tr.example.OrderDao", double? seconds = null) =>
        TestData.None(seq, seconds ?? seq) with { Level = LogLevel.Error, Summary = summary, Body = body ?? summary, StatusCode = status, Tag = tag };

    private static EntryRef Single(LogEntry e) =>
        new(e, e.Direction == LogDirection.Response ? new LogExchange { Response = e } : new LogExchange { Request = e });

    private static ErrorGroupResult Group(params LogEntry[] entries) => ErrorGrouper.Group(entries.Select(Single), e => e.Body);

    private static string Stack(string type, string message, int line = 10) =>
        $"İşlem hatası\n{type}: {message}\n\tat java.util.X.a(X.java:{line})\n\tat tr.example.OrderDao.save(OrderDao.java:{line})";

    [Fact]
    public void SameErrorWithDifferentIds_IsOneGroup()
    {
        var r = Group(
            Error(1, "Order 1001 failed for session=abc", Stack("java.sql.SQLException", "Row 5 locked", 10)),
            Error(2, "Order 2 failed for session=xyz9", Stack("java.sql.SQLException", "Row 99871 locked", 77)),
            Error(3, "Order 77 failed for session=q", Stack("java.sql.SQLException", "Row 1 locked", 10)));

        var g = Assert.Single(r.Groups);
        Assert.Equal(3, g.Count);
        Assert.Equal("SQLException: Row * locked", g.Title);
        Assert.Equal("tr.example.OrderDao.save", g.Signature.Frame);
        Assert.Equal(3, r.ErrorCount);
    }

    [Fact]
    public void DifferentTypesCodesStatusesSources_StaySeparate()
    {
        var r = Group(
            Error(1, "İşlem hatası", Stack("java.sql.SQLException", "x")),
            Error(2, "İşlem hatası", Stack("java.io.IOException", "x")),
            Error(3, "İşlem hatası", Stack("java.sql.SQLException", "ORA-00001: x")),
            Error(4, "İşlem hatası", Stack("java.sql.SQLException", "ORA-12170: x")),
            Error(5, "İşlem hatası", Stack("java.sql.SQLException", "x"), status: "500"),
            Error(6, "İşlem hatası", Stack("java.sql.SQLException", "x"), status: "503"),
            Error(7, "İşlem hatası", Stack("java.sql.SQLException", "x"), tag: "tr.example.Other"),
            Error(8, "İşlem hatası", Stack("java.sql.SQLException", "x") + "\nCaused by: java.net.SocketException: k"));
        Assert.Equal(8, r.Groups.Count);
    }

    [Fact]
    public void LongMessages_TruncatedAtDifferentPlaces_IsOneGroup()
    {
        string Line(string id) => $"Kayıt {id} için sipariş servisi beklenmeyen bir cevap döndürdü ve işlem yarıda kaldı; " +
                                  "müşteri kaydı kilitli olduğundan yeniden deneme yapılamadı, lütfen kontrol edin ve tekrar gönderin";
        var entries = new[] { "1", "123456", "1234567890123" }.Select((id, i) => Error(i, Line(id)[..157] + "...", Line(id))).ToArray();
        Assert.Single(Group(entries).Groups);
    }

    [Fact]
    public void ErrorResponses_AreIncluded_AndPairCountsOnce()
    {
        var req = TestData.Req(1, 0) with { Endpoint = "/orders/12", Level = LogLevel.Error, Identifiers = TestData.Ids((IdentifierKeys.Tckn, TestData.FakeTckn)) };
        var resp = TestData.Resp(2, 1) with { Endpoint = "/orders/12", Level = LogLevel.Warning, StatusCode = "404", Summary = "404 /orders/12" };
        var ok = TestData.Resp(3, 2) with { StatusCode = "200" };
        var pair = new LogExchange { Request = req, Response = resp };

        var r = ErrorGrouper.Group([new(req, pair), new(resp, pair), Single(ok)], e => e.Body);

        var g = Assert.Single(r.Groups);
        Assert.Equal([resp.Id], g.EntryIds);
        Assert.Equal(1, g.Identifiers[IdentifierKeys.Tckn]);
        Assert.Equal(new OperationCount("/orders/*", 1), Assert.Single(g.Operations));
    }

    [Theory]
    [InlineData("400", true)]
    [InlineData("503 Service Unavailable", true)]
    [InlineData("fail", true)]
    [InlineData("Fault", true)]
    [InlineData("200", false)]
    [InlineData("4001", false)]
    [InlineData("SUCCESS", false)]
    [InlineData(null, false)]
    public void IsError_InfoResponse_DependsOnStatus(string? status, bool expected)
    {
        Assert.Equal(expected, ErrorGrouper.IsError(TestData.Resp(1) with { StatusCode = status }));
        Assert.False(ErrorGrouper.IsError(TestData.None(1) with { StatusCode = status }));
    }

    [Fact]
    public void Counts_TimesAndHistogram()
    {
        var r = Group(
            Error(1, "A 1", seconds: 0) with { ThreadId = "t1", Identifiers = TestData.Ids(("SessionId", "s1"), (IdentifierKeys.Gsm, "g1")) },
            Error(2, "A 2", seconds: 10) with { ThreadId = "t1", Identifiers = TestData.Ids(("SessionId", "s2"), (IdentifierKeys.Gsm, "g1")) },
            Error(3, "A 3") with { ThreadId = "t2", Timestamp = null },
            Error(4, "B", seconds: 24) with { ThreadId = "t2" });

        Assert.Equal((TestData.T0, TestData.T0.AddSeconds(24)), (r.From, r.To));
        var a = r.Groups[0];
        Assert.Equal((3, 2, 2), (a.Count, a.Threads, a.Sessions));
        Assert.Equal((TestData.T0, TestData.T0.AddSeconds(10)), (a.First, a.Last));
        Assert.Equal(1, a.Identifiers[IdentifierKeys.Gsm]);
        Assert.Equal(2, a.Histogram.Sum());
        Assert.Equal(1, a.Histogram[10]);
        Assert.Equal(1, r.Groups[1].Histogram[^1]);
    }

    [Fact]
    public void Samples_AreSpreadAndIncludeEnds()
    {
        var g = Group(Enumerable.Range(0, 10).Select(i => Error(i, "A " + i)).ToArray()).Groups[0];
        var s = g.Samples(3);
        Assert.Equal([g.EntryIds[0], g.EntryIds[4], g.EntryIds[9]], s);
        Assert.Equal(10, g.Samples(50).Count);
    }

    [Fact]
    public void OnlyErrorBodiesAreRead()
    {
        int reads = 0;
        var entries = new[] { TestData.None(1), Error(2, "x"), TestData.Req(3) };
        ErrorGrouper.Group(entries.Select(Single), _ => { Interlocked.Increment(ref reads); return ""; });
        Assert.Equal(1, reads);
    }

    [Fact]
    public void Cancellation_StopsReading()
    {
        using var cts = new CancellationTokenSource();
        int reads = 0;
        var entries = Enumerable.Range(0, 5_000).Select(i => Single(Error(i, "x " + i)));
        Assert.ThrowsAny<OperationCanceledException>(() => ErrorGrouper.Group(entries, _ =>
        {
            if (Interlocked.Increment(ref reads) == 100) cts.Cancel();
            return "";
        }, cancellationToken: cts.Token));
        Assert.InRange(reads, 100, 1_000);
    }

    [Fact]
    public void NoErrors_ReturnsEmpty() => Assert.Same(ErrorGroupResult.Empty, Group(TestData.None(1)));

    [Fact]
    public void Perf_200kEntries_10kErrors()
    {
        var filler = string.Concat(Enumerable.Range(0, 80).Select(i => $"\n\tat org.springframework.web.F{i}.doFilter(F.java:{i})"));
        var data = PerfData.Generate(100_000);
        for (int i = 0; i < data.Count; i += 20)
            data[i] = data[i] with { Level = LogLevel.Error, Summary = $"Order {i} failed", Body = $"Order {i} failed\njava.lang.E{(char)('A' + i / 20 % 20)}Exception: id {i}{filler}\n\tat tr.example.A.b(A.java:1)" };
        var exchanges = new PairingEngine().Pair(data);
        var index = EntryIndex.Build(exchanges);

        var sw = Stopwatch.StartNew();
        var errors = ErrorGrouper.Group(index.Items, e => e.Body);
        var grouping = sw.Elapsed;
        sw.Restart();
        var calls = SlowCalls.Compute(exchanges);
        output.WriteLine($"{errors.ErrorCount} hata, {errors.Groups.Count} grup: {grouping.TotalMilliseconds:0} ms; süreler: {sw.ElapsedMilliseconds} ms, {calls.Calls.Count} çağrı");

        Assert.True(errors.ErrorCount >= 10_000);
        Assert.InRange(errors.Groups.Count, 20, 2_000);
        Assert.True(grouping < TimeSpan.FromSeconds(10), $"{grouping}");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"{sw.Elapsed}");
    }
}
