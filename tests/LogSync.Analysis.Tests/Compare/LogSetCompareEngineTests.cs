using LogSync.Analysis.Compare;
using LogSync.Core.Models;
using static LogSync.Analysis.Tests.TestData;

namespace LogSync.Analysis.Tests.Compare;

public class LogSetCompareEngineTests
{
    [Fact]
    public void Compare_ClassifiesKeysAndBuildsMetrics()
    {
        IReadOnlyList<LogEntry> a =
        [
            Req(0) with { Endpoint = "https://api.example.test/orders?id=1" },
            Resp(1) with { Endpoint = "https://api.example.test/orders", StatusCode = "200" },
            Resp(2) with { Endpoint = "https://api.example.test/pay", StatusCode = "500", Level = LogLevel.Error }
        ];
        IReadOnlyList<LogEntry> b =
        [
            Req(0, 0, FileB) with { Endpoint = "https://api.example.test/orders" },
            Resp(1, 0, FileB) with { Endpoint = "https://api.example.test/orders", StatusCode = "200" },
            None(2, 0, FileB) with { Summary = "app started", Level = LogLevel.Warning }
        ];

        var r = LogSetCompareEngine.Compare(new Dictionary<string, IReadOnlyList<LogEntry>> { ["a"] = a, ["b"] = b });

        Assert.Equal(2, r.DiffRows.Count(x => x.Status == LogSetDiffStatus.Common));
        var onlyA = r.DiffRows.Single(x => x.Endpoint.EndsWith("/pay"));
        Assert.Equal((LogSetDiffStatus.OnlyIn, "a"), (onlyA.Status, onlyA.OnlyInFile));
        var onlyB = r.DiffRows.Single(x => x.Key.StartsWith("MSG|"));
        Assert.Equal("b", onlyB.OnlyInFile);

        var ma = r.FileMetrics.Single(m => m.FileName == "a");
        Assert.Equal((3, 1, 1, 2, 1, 1), (ma.Total, ma.ErrorCount, ma.RequestCount, ma.ResponseCount, ma.SuccessCount, ma.FailureCount));
        var mb = r.FileMetrics.Single(m => m.FileName == "b");
        Assert.Equal(1, mb.WarningCount);

        var orders = r.EndpointBreakdown.Single(e => e.Endpoint.EndsWith("/orders"));
        Assert.Equal(2, orders.CountPerFile["a"]);
        var pay = r.EndpointBreakdown.Single(e => e.Endpoint.EndsWith("/pay"));
        Assert.Equal((1, 0), (pay.ErrorPerFile["a"], pay.ErrorPerFile["b"]));
    }

    [Fact]
    public void Compare_NeedsTwoFiles()
    {
        var r = LogSetCompareEngine.Compare(new Dictionary<string, IReadOnlyList<LogEntry>> { ["a"] = [None(0)] });

        Assert.Empty(r.DiffRows);
        Assert.Equal(new[] { "a" }, r.FileNames);
    }

    [Fact]
    public void BuildKey_FallsBackToOperationThenSummary()
    {
        Assert.Equal("EP|Request|GetOrder|", LogSetCompareEngine.BuildKey(Req(0) with { Operation = "GetOrder" }));
        Assert.Equal("MSG|None|hello", LogSetCompareEngine.BuildKey(None(0) with { Summary = "hello" }));
    }
}
