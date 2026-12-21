using LogSync.Analysis.Insights;
using LogSync.Core.Models;

namespace LogSync.Analysis.Tests.Insights;

public class SlowCallsTests
{
    private static LogExchange Call(double? ms, string? operation = "Query", string? endpoint = "/svc", string? status = "200") => new()
    {
        Request = TestData.Req(1, 0) with { Operation = operation, Endpoint = endpoint },
        Response = TestData.Resp(2, ms / 1000) with { Operation = operation is null ? null : operation + "Response", Endpoint = endpoint, StatusCode = status },
        Method = PairingMethod.ThreadAndOperation,
    };

    // En yakın sıra: sıra = ⌈p·n/100⌉; ara değer hesaplanmaz.
    [Theory]
    [InlineData(new long[] { 10 }, 95, 10)]
    [InlineData(new long[] { 10, 20 }, 50, 10)]
    [InlineData(new long[] { 10, 20 }, 95, 20)]
    [InlineData(new long[] { 15, 20, 35, 40, 50 }, 30, 20)]
    [InlineData(new long[] { 15, 20, 35, 40, 50 }, 40, 20)]
    [InlineData(new long[] { 15, 20, 35, 40, 50 }, 50, 35)]
    [InlineData(new long[] { 15, 20, 35, 40, 50 }, 100, 50)]
    [InlineData(new long[] { 15, 20, 35, 40, 50 }, 0, 15)]
    public void Percentile_NearestRank(long[] sorted, double percent, long expected) =>
        Assert.Equal(expected, SlowCalls.Percentile(sorted, percent));

    [Fact]
    public void Percentile_OneToHundred()
    {
        var values = Enumerable.Range(1, 100).Select(i => (long)i).ToArray();
        Assert.Equal(95, SlowCalls.Percentile(values, 95));
        Assert.Equal(50, SlowCalls.Percentile(values, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => SlowCalls.Percentile([], 50));
    }

    [Fact]
    public void Compute_Statistics()
    {
        var slow = Call(900, status: "500");
        var r = SlowCalls.Compute([Call(100), slow, Call(200), Call(400)]);
        var c = Assert.Single(r.Calls);
        Assert.Equal((4, 1, .25), (c.Count, c.Errors, c.ErrorRate));
        Assert.Equal([400d, 200, 900, 900, 1600], new[] { c.Average, c.P50, c.P95, c.Max, c.Total }.Select(t => t.TotalMilliseconds));
        Assert.Equal((slow.Request!.Id, slow.Response!.Id), (c.SlowestRequestId, c.SlowestResponseId));
        Assert.Equal((4, 0), (r.Measured, r.Ignored));
    }

    [Fact]
    public void Compute_IgnoresAbsentAndNegativeDurations_AndCountsThem()
    {
        var dbRow = Call(0) with { Method = PairingMethod.SameRecord };
        dbRow = dbRow with { Request = dbRow.Request! with { Format = "dbxml" } };
        var r = SlowCalls.Compute(
        [
            Call(100), Call(0), Call(null), Call(-5), Call(-1), dbRow,
            new LogExchange { Request = TestData.Req(9) }, new LogExchange { Response = TestData.Resp(9) }, new LogExchange { Request = TestData.None(9) },
        ]);
        Assert.Equal((2, 2, 2, 4, 2), (r.Measured, r.IgnoredWithoutTime, r.IgnoredNegative, r.Ignored, r.Unpaired));
        Assert.Equal(2, Assert.Single(r.Calls).Count);
    }

    [Fact]
    public void Compute_GroupsByOperationAndNormalisedEndpoint()
    {
        var r = SlowCalls.Compute(
        [
            Call(1, "XRequest"), Call(1, "X"), Call(1, "Y"), Call(1, "X", "/other"),
            Call(1, null, "/orders/1?a=1"), Call(1, null, "/orders/22"), Call(1, null, null),
        ]);
        Assert.Equal(5, r.Calls.Count);
        Assert.Contains(r.Calls, c => c is { Operation: "/orders/*", Count: 2 });
        Assert.Contains(r.Calls, c => c is { Operation: "XRequest", Count: 2 });
    }

    [Fact]
    public void Compute_Cancelled_Throws() =>
        Assert.ThrowsAny<OperationCanceledException>(() => SlowCalls.Compute([Call(1)], new CancellationToken(true)));
}
