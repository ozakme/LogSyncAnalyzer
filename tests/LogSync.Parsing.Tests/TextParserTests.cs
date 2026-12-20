using System.Text;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Parsers;
using LogSync.Parsing.Tests.Fixtures;
using static LogSync.Parsing.Tests.TestHelpers;

namespace LogSync.Parsing.Tests;

public class JsonLogParserTests
{
    [Fact]
    public void Array_elements_carry_direction_offset_and_correlation()
    {
        var (entries, diag) = Parse(new JsonLogParser(), Samples.JsonArray, @"C:\mem\a.json");
        Assert.Equal(0, diag.ErrorCount);
        Assert.Equal(3, entries.Count);
        Assert.Equal(LogDirection.Request, entries[0].Direction);
        Assert.Equal("c-1", entries[0].MessageId);
        Assert.Equal(LogDirection.Response, entries[1].Direction);
        Assert.Equal("c-1", entries[1].RelatesTo);
        Assert.Equal(TimeSpan.FromHours(3), entries[0].Timestamp!.Value.Offset);
        Assert.Equal("/api/auth/login", entries[0].Endpoint);
        Assert.Null(entries[2].Timestamp);
        Assert.Equal(LogLevel.Error, entries[2].Level);
    }

    [Fact]
    public void Ndjson_with_bad_line_and_request_response_record()
    {
        var (entries, diag) = Parse(new JsonLogParser(), Samples.Ndjson, @"C:\mem\b.json");
        Assert.Equal(1, diag.MalformedRecords);
        Assert.Equal(4, entries.Count);
        Assert.Equal(LogDirection.Request, entries[0].Direction);
        Assert.Equal(LogDirection.Response, entries[1].Direction);
        Assert.Equal("b.json#1", entries[0].RecordKey);
        Assert.Equal(entries[0].RecordKey, entries[1].RecordKey);
        Assert.Equal("r-9", entries[0].MessageId);
        Assert.Equal("bu satır JSON değil", entries[2].Body);
        Assert.Equal("girintili nesne", entries[3].Summary);
    }

    [Fact]
    public void Single_line_array_is_streamed_element_by_element()
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < 50_000; i++) sb.Append($"{{\"time\":\"2026-01-01T00:00:00Z\",\"message\":\"m{i}\"}},");
        sb.Append("{}]");
        var data = Encoding.UTF8.GetBytes(sb.ToString());
        var stream = new TrapStream(data, 256 * 1024);
        var first = new JsonLogParser().Parse(stream, new ParseContext("x.json", Utf8), CancellationToken.None).First();
        Assert.Equal("m0", first.Summary);
    }
}

public class CharlesParserTests
{
    [Fact]
    public void Blocks_are_split_into_request_and_response()
    {
        var (entries, _) = Parse(new CharlesParser(), Samples.Charles, @"C:\mem\charles.txt");
        Assert.Equal(4, entries.Count);
        var (req, resp, failReq, failResp) = (entries[0], entries[1], entries[2], entries[3]);
        Assert.Equal("charles.txt#1", req.RecordKey);
        Assert.Equal(req.RecordKey, resp.RecordKey);
        Assert.Equal("GET /moim/api/v1/items", req.Summary);
        Assert.Equal("http://api.example.test/moim/api/v1/items", req.Endpoint);
        Assert.Equal("200", resp.StatusCode);
        Assert.Equal(TimeSpan.FromHours(3), req.Timestamp!.Value.Offset);
        Assert.Equal(new DateTime(2026, 3, 1, 20, 24, 54), resp.Timestamp!.Value.DateTime);
        Assert.Contains("{\"items\":[1,2]}", resp.Body);
        Assert.DoesNotContain("items\":[1,2]", req.Body);

        Assert.Equal("charles.txt#2", failReq.RecordKey);
        Assert.Equal("FAILED", failResp.StatusCode);
        Assert.Equal(LogLevel.Error, failResp.Level);
        Assert.Null(failResp.Timestamp);
    }
}

public class ApiTestParserTests
{
    [Fact]
    public void Request_and_response_blocks()
    {
        var (entries, _) = Parse(new ApiTestParser(), Samples.ApiTest);
        Assert.Equal(2, entries.Count);
        var (req, resp) = (entries[0], entries[1]);
        Assert.Equal(LogDirection.Request, req.Direction);
        Assert.Equal("PUT /oim/subscriptions/remindme", req.Summary);
        Assert.Equal("https://api.example.test/oim/subscriptions/remindme", req.Endpoint);
        Assert.Equal(new DateTimeOffset(2026, 2, 25, 11, 2, 8, TimeSpan.Zero), req.Timestamp);
        Assert.Equal(LogDirection.Response, resp.Direction);
        Assert.Equal(new DateTimeOffset(2026, 2, 25, 11, 2, 9, TimeSpan.Zero), resp.Timestamp);
        Assert.Equal(req.Endpoint, resp.Endpoint);
    }
}

public class OkHttpParserTests
{
    [Fact]
    public void Requests_and_responses_with_estimated_response_time()
    {
        var (entries, diag) = Parse(new OkHttpParser(), Samples.OkHttp);
        Assert.Equal(4, entries.Count);
        Assert.Equal(0, diag.SkippedLines);
        var get = entries[0];
        var post = entries[1];
        var postResp = entries[2];
        var getResp = entries[3];
        Assert.Equal(("GET /oim/api/parameters", LogDirection.Request), (get.Summary, get.Direction));
        Assert.Equal("https://api.example.test/oim/api/parameters", get.Endpoint);
        Assert.Equal(new DateTime(2025, 7, 9, 15, 46, 7, 566), get.Timestamp!.Value.DateTime);
        Assert.Equal(LogDirection.Response, postResp.Direction);
        Assert.Equal("200", postResp.StatusCode);
        Assert.Equal(post.Timestamp!.Value.AddMilliseconds(100), postResp.Timestamp);
        Assert.Equal("500", getResp.StatusCode);
        Assert.Equal(LogLevel.Error, getResp.Level);
        Assert.Equal(get.Timestamp.Value.AddMilliseconds(302), getResp.Timestamp);
        Assert.Contains("<-- END HTTP", postResp.Body);
    }
}

public class LogcatParserTests
{
    [Fact]
    public void Threadtime_aggregates_multiline_and_extracts_okhttp_per_thread()
    {
        using var file = new TempFile(Samples.LogcatThreadtime, ".txt");
        File.SetLastWriteTime(file.Path, new DateTime(2024, 5, 1));
        var parser = new LogcatParser();
        var diagnostics = new ParseDiagnostics();
        using var stream = File.OpenRead(file.Path);
        var entries = parser.Parse(stream, new ParseContext(file.Path, Utf8), diagnostics, CancellationToken.None).ToList();

        var first = entries[0];
        Assert.Equal("MyTag", first.Tag);
        Assert.Equal("2000", first.ThreadId);
        Assert.Contains("aynı mesajın devamı", first.Body);
        Assert.Equal(new DateTime(2024, 4, 16, 20, 36, 51, 220), first.Timestamp!.Value.DateTime);

        var req = Assert.Single(entries, e => e.Direction == LogDirection.Request);
        var resp = Assert.Single(entries, e => e.Direction == LogDirection.Response);
        Assert.Equal("3000", req.ThreadId);
        Assert.Equal("3000", resp.ThreadId);
        Assert.Equal("https://api.example.test/api/x", req.Endpoint);
        Assert.Equal("POST /api/x", req.Summary);
        Assert.Contains("--> END POST", req.Body);
        Assert.DoesNotContain("araya giren", req.Body);
        Assert.Equal([Samples.FakeTckn], req.Identifiers[IdentifierKeys.Tckn]);
        Assert.Equal("200", resp.StatusCode);
        Assert.Equal(new DateTime(2024, 4, 16, 20, 36, 51, 500), resp.Timestamp!.Value.DateTime);

        Assert.Contains(entries, e => e.Body.Contains("araya giren satır") && e.Direction == LogDirection.None);
        Assert.Equal(LogLevel.Error, entries[^1].Level);
        Assert.Equal(6, entries.Count);
        Assert.Equal(Enumerable.Range(0, 6).Select(i => (long)i), entries.Select(e => e.Sequence));
    }

    [Fact]
    public void Year_rolls_back_when_entry_is_after_file_date()
    {
        using var file = new TempFile("12-31 23:59:59.000  1  2 I T: yılbaşı\n", ".txt");
        File.SetLastWriteTime(file.Path, new DateTime(2025, 1, 1, 0, 5, 0));
        using var stream = File.OpenRead(file.Path);
        var e = new LogcatParser().Parse(stream, new ParseContext(file.Path, Utf8), CancellationToken.None).Single();
        Assert.Equal(2024, e.Timestamp!.Value.Year);
    }

    [Fact]
    public void Json_lines_are_logcat_with_okhttp()
    {
        var (entries, _) = Parse(new LogcatParser(), Samples.LogcatJson);
        Assert.Equal(3, entries.Count);
        Assert.Equal(LogLevel.Debug, entries[0].Level);
        Assert.Equal(TimeSpan.Zero, entries[0].Timestamp!.Value.Offset);
        Assert.Equal(LogLevel.Error, Assert.Single(entries, e => e.Tag == "Ins").Level);
        var req = Assert.Single(entries, e => e.Direction == LogDirection.Request);
        Assert.Equal("2666", req.ThreadId);
    }

    [Fact]
    public void Brief_has_null_timestamp_and_long_format_is_read()
    {
        var (brief, _) = Parse(new LogcatParser(), Samples.LogcatBrief);
        Assert.Equal(2, brief.Count);
        Assert.All(brief, e => Assert.Null(e.Timestamp));
        Assert.Equal("ActivityManager", brief[0].Tag);

        var (longEntries, _) = Parse(new LogcatParser(), Samples.LogcatLong);
        Assert.Equal(2, longEntries.Count);
        Assert.Equal("LongTag", longEntries[0].Tag);
        Assert.Equal("uzun biçim mesajı", longEntries[0].Summary);
        Assert.Equal(LogLevel.Warning, longEntries[1].Level);
    }

    [Fact]
    public void Chunked_long_message_is_merged()
    {
        var chunk = new string('a', 1200);
        var text = $"04-16 20:36:51.220  1  2 D Big: {chunk}\n04-16 20:36:51.225  1  2 D Big: tail\n04-16 20:36:55.000  1  2 D Big: next\n";
        var (entries, _) = Parse(new LogcatParser(), text);
        Assert.Equal(2, entries.Count);
        Assert.EndsWith("tail", entries[0].Body);
    }
}

public class WebLogicOutParserTests
{
    [Fact]
    public void Bracket_format_with_zone_and_continuation()
    {
        var (entries, _) = Parse(new WebLogicOutParser(), Samples.WebLogicBracket);
        Assert.Equal(3, entries.Count);
        Assert.Null(entries[0].Timestamp); // dosya bir kaydın ortasından başlıyor
        var notice = entries[1];
        Assert.Equal(new DateTimeOffset(2026, 2, 19, 14, 8, 58, 83, TimeSpan.FromHours(2)), notice.Timestamp);
        Assert.Equal("Stdout", notice.Tag);
        Assert.Equal("Name=TheCustId; Value=1", notice.Summary);
        Assert.Equal(LogLevel.Error, entries[2].Level);
        Assert.Contains("Foo.java", entries[2].Body);
    }

    [Fact]
    public void Ansi_log4j_lines_are_cleaned()
    {
        var (entries, _) = Parse(new WebLogicOutParser(), Samples.WebLogicLog4j);
        Assert.Equal(2, entries.Count);
        Assert.DoesNotContain('\u001b', entries[0].Body);
        Assert.Equal("com.example.Filter", entries[0].Tag);
        Assert.Equal("istek geldi", entries[0].Summary);
        Assert.Equal(["1234567890"], entries[0].Identifiers[IdentifierKeys.Xdsl]);
        Assert.Equal(new DateTime(2025, 12, 29, 18, 43, 16, 421), entries[0].Timestamp!.Value.DateTime);
        Assert.Equal(LogLevel.Error, entries[1].Level);
        Assert.Contains("Svc.java", entries[1].Body);
    }
}

public class GenericTextParserTests
{
    [Fact]
    public void Timestamp_led_lines_with_continuations()
    {
        var (entries, _) = Parse(new GenericTextParser(), Samples.GenericText);
        Assert.Equal(3, entries.Count);
        Assert.Equal(LogLevel.Info, entries[0].Level);
        Assert.Equal(new DateTime(2026, 1, 5, 10, 0, 0, 123), entries[0].Timestamp!.Value.DateTime);
        Assert.Equal(LogLevel.Error, entries[1].Level);
        Assert.Equal(TimeSpan.FromHours(3), entries[1].Timestamp!.Value.Offset);
        Assert.Contains("devam satırı 2", entries[1].Body);
        Assert.Equal("bir hata", entries[1].Summary);
        Assert.Equal(LogLevel.Warning, entries[2].Level);
        Assert.Equal(TimeSpan.Zero, entries[2].Timestamp!.Value.Offset);
    }

    [Fact]
    public void Lines_without_timestamp_have_null_timestamp()
    {
        var (entries, _) = Parse(new GenericTextParser(), "birinci\n\nikinci\n");
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Null(e.Timestamp));
    }

    [Fact]
    public void First_entry_is_produced_without_reading_the_whole_stream()
    {
        var sb = new StringBuilder();
        for (int i = 0; sb.Length < 3_000_000; i++) sb.Append($"2026-01-05 10:00:00 INFO satır {i}\n");
        var data = Encoding.UTF8.GetBytes(sb.ToString());
        var stream = new TrapStream(data, 256 * 1024);
        var first = new GenericTextParser().Parse(stream, new ParseContext("x.log", Utf8), CancellationToken.None).First();
        Assert.Equal("satır 0", first.Summary);
    }

    [Fact]
    public void Cancellation_stops_enumeration()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 5000; i++) sb.Append($"2026-01-05 10:00:00 INFO satır {i}\n");
        using var cts = new CancellationTokenSource();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
        int count = 0;
        Assert.Throws<OperationCanceledException>(() =>
        {
            foreach (var _ in new GenericTextParser().Parse(stream, new ParseContext("x.log", Utf8), cts.Token))
            {
                if (++count == 3) cts.Cancel();
            }
        });
        Assert.Equal(3, count);
    }
}
