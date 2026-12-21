using LogSync.Parsing.Extraction;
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
        Assert.Equal(TimestampParser.Parse("2026-02-19 14:08:58,083"), notice.Timestamp);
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

    [Fact]
    public void Rest_call_blocks_become_request_and_response_per_thread()
    {
        const string c = "com.example.RestUtil: ";
        string L(int ms, int thread, string msg) => $"2025-12-29 18:43:16,{ms:000} INFO  [worker-{thread}]  {c}{msg}\n";
        var log = L(1, 1, "Request URL : http://host/svc/Rest/InquireA?x=1") + L(2, 1, "------INPUT-------START----- ")
                  + L(3, 2, "Request URL : http://host/svc/Rest/InquireB") + L(4, 1, "{\"a\":1}") + L(5, 1, "------INPUT-------END----- ")
                  + L(6, 2, "------INPUT-------START----- ") + L(7, 2, "{\"b\":2}") + L(8, 2, "------INPUT-------END----- ")
                  + L(9, 1, "ara kayıt") + L(10, 2, "------OUTPUT-------START----- ") + L(11, 2, "{\"ReturnCode\" : 0}")
                  + L(12, 2, "------OUTPUT-------END----- ") + L(13, 1, "------OUTPUT-------START----- ")
                  + L(14, 1, "{\"status\":\"ERROR\"}") + L(15, 1, "------OUTPUT-------END----- ");
        var (entries, _) = Parse(new WebLogicOutParser(), log);
        Assert.Equal(15, entries.Count);
        var calls = entries.Where(e => e.Direction != LogDirection.None).ToList();
        Assert.Equal(["InquireA", "InquireB", "InquireB", "InquireA"], calls.Select(e => e.Operation));
        Assert.Equal([LogDirection.Request, LogDirection.Request, LogDirection.Response, LogDirection.Response], calls.Select(e => e.Direction));
        Assert.Equal(calls[0].RecordKey, calls[3].RecordKey);
        Assert.Equal(calls[1].RecordKey, calls[2].RecordKey);
        Assert.NotEqual(calls[0].RecordKey, calls[1].RecordKey);
        Assert.Equal("http://host/svc/Rest/InquireA", calls[0].Endpoint);
        Assert.Equal("0", calls[2].StatusCode);
        Assert.Equal(LogLevel.Error, calls[3].Level);
    }

    [Fact]
    public void Unanswered_rest_call_does_not_take_the_next_response()
    {
        string L(string msg) => $"2025-12-29 18:43:16,001 INFO  [w-1]  com.example.RestUtil: {msg}\n";
        var log = L("------INPUT-------START-----") + L("{\"n\":1}") + L("------INPUT-------END-----")
                  + L("------INPUT-------START-----") + L("{\"n\":2}") + L("------INPUT-------END-----")
                  + L("------OUTPUT-------START-----") + L("{\"r\":2}") + L("------OUTPUT-------END-----");
        var calls = Parse(new WebLogicOutParser(), log).Entries.Where(e => e.Direction != LogDirection.None).ToList();
        Assert.Equal(3, calls.Count);
        Assert.NotEqual(calls[0].RecordKey, calls[2].RecordKey);
        Assert.Equal(calls[1].RecordKey, calls[2].RecordKey);
    }

    [Fact]
    public void Ssl_debug_and_java_util_logging_lines_are_separate_entries()
    {
        const string log = "2025-12-29 18:43:17,000 INFO  [w-1]  com.example.Svc: önce\n"
            + "javax.net.ssl|WARNING|7E|[ACTIVE] ExecuteThread: '9' for queue: 'x'|2025-12-29 18:43:17.123 EET|SSLSocketImpl.java:115|uyarı (\n  ayrıntı\n)\n"
            + "Dec 29, 2025 6:47:00 PM weblogic.wsee.WseeCoreMessages errorLogException\nSEVERE: çağrı hatası\n";
        var (entries, _) = Parse(new WebLogicOutParser(), log);
        Assert.Equal(3, entries.Count);
        Assert.Equal("javax.net.ssl", entries[1].Tag);
        Assert.Equal(LogLevel.Warning, entries[1].Level);
        Assert.Contains("ayrıntı", entries[1].Body);
        Assert.Equal(TimestampParser.Parse("2025-12-29 18:43:17.123"), entries[1].Timestamp);
        Assert.Equal(LogLevel.Error, entries[2].Level);
        Assert.Equal("çağrı hatası", entries[2].Summary);
    }

    [Fact]
    public void Stdout_wrapped_lines_use_inner_level_and_source()
    {
        const string head = "<Feb 19, 2026 2:08:58,083 PM EET> <Notice> <Stdout> <BEA-000000> ";
        var log = head + "<FATAL Error Id: 1|null|ERROR|APP.SCHEDULING|com.example.Util|run|NA|null>\n"
                  + head + "<FATAL 1|null|DEBUG|APP.ESB|com.example.Esb|send|NA|x>\n"
                  + head + "<<Feb 19, 2026 2:08:58,080 PM EET> <Warning> <oracle.adf> <ADFC-52024> <bean tekrar>>\n";
        var (entries, _) = Parse(new WebLogicOutParser(), log);
        Assert.Equal([LogLevel.Error, LogLevel.Debug, LogLevel.Warning], entries.Select(e => e.Level));
        Assert.Equal(["APP.SCHEDULING", "APP.ESB", "oracle.adf"], entries.Select(e => e.Tag));
        Assert.Equal("bean tekrar", entries[2].Summary);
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
