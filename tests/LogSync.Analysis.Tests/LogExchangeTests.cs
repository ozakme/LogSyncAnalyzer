using LogSync.Core.Models;

namespace LogSync.Analysis.Tests;

public class LogExchangeTests
{
    private static LogEntry Entry(LogDirection dir, DateTimeOffset? ts) =>
        new() { SourcePath = @"C:\logs\a.svclog", Direction = dir, Timestamp = ts };

    [Fact]
    public void Duration_IsResponseMinusRequest()
    {
        var t0 = new DateTimeOffset(2026, 2, 26, 6, 49, 2, TimeSpan.Zero);
        var ex = new LogExchange
        {
            Request = Entry(LogDirection.Request, t0),
            Response = Entry(LogDirection.Response, t0.AddMilliseconds(454)),
            Method = PairingMethod.ThreadAndOperation
        };

        Assert.True(ex.IsComplete);
        Assert.Equal(TimeSpan.FromMilliseconds(454), ex.Duration);
    }

    [Fact]
    public void Duration_IsNull_WhenTimestampUnknown()
    {
        var ex = new LogExchange
        {
            Request = Entry(LogDirection.Request, null),
            Response = Entry(LogDirection.Response, DateTimeOffset.UtcNow)
        };

        Assert.Null(ex.Duration);
    }

    [Fact]
    public void Primary_FallsBackToResponse_ForOrphanReply()
    {
        var reply = Entry(LogDirection.Response, DateTimeOffset.UtcNow);
        var ex = new LogExchange { Response = reply };

        Assert.False(ex.IsComplete);
        Assert.Same(reply, ex.Primary);
    }
}
