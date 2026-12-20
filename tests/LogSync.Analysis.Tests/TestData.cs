using LogSync.Core.Models;

namespace LogSync.Analysis.Tests;

/// <summary>Sentetik kayıt üreticisi. Gerçek kişisel veri içermez; TCKN 10000000146 geçerli kontrol haneli sahte değerdir.</summary>
internal static class TestData
{
    public const string FileA = @"C:\logs\a.svclog";
    public const string FileB = @"C:\logs\b.svclog";
    public const string FakeTckn = "10000000146";
    public const string FakeGsm = "5000000001";

    public static readonly DateTimeOffset T0 = new(2026, 2, 26, 9, 0, 0, TimeSpan.FromHours(3));

    private static long _nextId;

    public static LogEntry Entry(LogDirection dir, long seq, double? seconds = 0, string file = FileA) => new()
    {
        Id = Interlocked.Increment(ref _nextId),
        SourcePath = file,
        Sequence = seq,
        Direction = dir,
        Timestamp = seconds is { } s ? T0.AddSeconds(s) : null
    };

    public static LogEntry Req(long seq, double? seconds = 0, string file = FileA) => Entry(LogDirection.Request, seq, seconds, file);
    public static LogEntry Resp(long seq, double? seconds = 0, string file = FileA) => Entry(LogDirection.Response, seq, seconds, file);
    public static LogEntry None(long seq, double? seconds = 0, string file = FileA) => Entry(LogDirection.None, seq, seconds, file);

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Ids(params (string Key, string Value)[] items) =>
        items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(i => i.Value).ToList());

    /// <summary>Kaydın eşleştiği exchange.</summary>
    public static LogExchange ExchangeOf(IReadOnlyList<LogExchange> exchanges, LogEntry entry) =>
        exchanges.Single(x => ReferenceEquals(x.Request, entry) || ReferenceEquals(x.Response, entry));
}
