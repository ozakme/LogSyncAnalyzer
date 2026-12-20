using System.Text;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Parsers;
using LogSync.Parsing.Tests.Fixtures;
using static LogSync.Parsing.Tests.TestHelpers;

namespace LogSync.Parsing.Tests;

public class SvcLogParserTests
{
    [Fact]
    public void Interleaved_threads_carry_direction_thread_operation_and_addressing()
    {
        var (entries, diag) = Parse(new SvcLogParser(), Samples.SvcInterleaved, @"C:\mem\a.svclog");
        Assert.Equal(4, entries.Count);
        Assert.Equal(0, diag.ErrorCount);

        var (a, b, bResp, aResp) = (entries[0], entries[1], entries[2], entries[3]);
        Assert.Equal((LogDirection.Request, "11", "InquireCustomerRequestMessage"), (a.Direction, a.ThreadId, a.Operation));
        Assert.Equal((LogDirection.Request, "22", "InquireProductOrderInfo"), (b.Direction, b.ThreadId, b.Operation));
        Assert.Equal((LogDirection.Response, "22", "InquireProductOrderInfoResponse"), (bResp.Direction, bResp.ThreadId, bResp.Operation));
        Assert.Equal((LogDirection.Response, "11", "InquireCustomerResponseMessage"), (aResp.Direction, aResp.ThreadId, aResp.Operation));

        Assert.Equal("urn:uuid:aaaaaaaa-0000-0000-0000-000000000001", a.MessageId);
        Assert.Equal(a.MessageId, aResp.RelatesTo);
        Assert.Equal("/Customer/CustomerService.svc", a.Endpoint);
        Assert.Equal(new DateTimeOffset(2026, 2, 26, 6, 49, 2, 100, TimeSpan.Zero), a.Timestamp);
        Assert.Equal(TimeSpan.Zero, a.Timestamp!.Value.Offset);
        Assert.Equal([0L, 1, 2, 3], entries.Select(e => e.Sequence));
        Assert.All(entries, e => Assert.Equal("svclog", e.Format));

        Assert.Equal([Samples.FakeTckn], a.Identifiers[IdentifierKeys.Tckn]);
        Assert.Equal(["12345678-90ab-cdef-1234-567890abcdef"], a.Identifiers[IdentifierKeys.ActivityId]);
        Assert.False(b.Identifiers.ContainsKey(IdentifierKeys.ActivityId)); // sıfır ActivityID eklenmez
        Assert.Equal([Samples.FakeGsm], aResp.Identifiers[IdentifierKeys.Gsm]);
        Assert.StartsWith("<s:Envelope", a.Body);
        Assert.Equal(a.Body.Length, a.BodyLength);
    }

    [Fact]
    public void Malformed_event_is_counted_and_parsing_continues()
    {
        var bad = "<E2ETraceEvent xmlns=\"x\"><System><Broken></System></E2ETraceEvent>";
        var text = Samples.SvcEvent("2026-01-01T00:00:00Z", "1", "ServiceLevelSendRequest", "<A/>") + bad
                   + Samples.SvcEvent("2026-01-01T00:00:01Z", "1", "ServiceLevelReceiveReply", "<AResponse/>")
                   + "<E2ETraceEvent xmlns=\"x\"><System>"; // dosya sonunda yarım olay
        var (entries, diag) = Parse(new SvcLogParser(), text);
        Assert.Equal(2, entries.Count);
        Assert.Equal(2, diag.MalformedRecords);
        Assert.Equal("AResponse", entries[1].Operation);
    }

    [Fact]
    public void Http_status_and_rest_request_without_body()
    {
        const string rest = """<E2ETraceEvent xmlns="http://schemas.microsoft.com/2004/06/E2ETraceEvent"><System xmlns="http://schemas.microsoft.com/2004/06/windows/eventlog/system"><Level>8</Level><TimeCreated SystemTime="2026-01-01T00:00:00Z" /><Execution ThreadID="5" /></System><ApplicationData><TraceData><DataItem><MessageLogTraceRecord Source="TransportReceive" xmlns="http://schemas.microsoft.com/2004/06/ServiceModel/Management/MessageTrace"><HttpResponse><StatusCode>InternalServerError</StatusCode></HttpResponse></MessageLogTraceRecord></DataItem></TraceData></ApplicationData></E2ETraceEvent>""";
        var (entries, _) = Parse(new SvcLogParser(), rest);
        var e = Assert.Single(entries);
        Assert.Equal(LogDirection.Response, e.Direction);
        Assert.Equal("500", e.StatusCode);
        Assert.Equal(LogLevel.Error, e.Level);
    }

    [Fact]
    public void First_entry_is_produced_without_reading_the_whole_stream()
    {
        var sb = new StringBuilder(Samples.SvcInterleaved);
        var filler = Samples.SvcEvent("2026-01-01T00:00:00Z", "1", "ServiceLevelSendRequest", "<Filler>" + new string('x', 2000) + "</Filler>");
        while (sb.Length < 4_000_000) sb.Append(filler);
        var data = Encoding.UTF8.GetBytes(sb.ToString());
        var stream = new TrapStream(data, 512 * 1024);
        var first = new SvcLogParser().Parse(stream, new ParseContext("x.svclog", Utf8), CancellationToken.None).First();
        Assert.Equal("InquireCustomerRequestMessage", first.Operation);
        Assert.True(stream.MaxPositionRead < data.Length);
    }
}

public class DbXmlParserTests
{
    [Fact]
    public void Row_is_split_into_request_and_response_with_shared_record_key()
    {
        var (entries, diag) = Parse(new DbXmlParser(), Samples.DbXml, @"C:\mem\WSC_TEST.xml");
        Assert.Equal(0, diag.ErrorCount);
        Assert.Equal(5, entries.Count);

        var req = entries[0];
        var resp = entries[1];
        Assert.Equal(LogDirection.Request, req.Direction);
        Assert.Equal(LogDirection.Response, resp.Direction);
        Assert.Equal("WSC_TEST.xml#1234", req.RecordKey);
        Assert.Equal(req.RecordKey, resp.RecordKey);
        Assert.Equal("InquireCustomer", req.Operation);
        Assert.Equal("200", resp.StatusCode);
        Assert.Equal("dbxml", req.Format);
        Assert.Contains("SERVIS_ADI: CustomerService", req.Body);
        Assert.Contains("<InquireCustomer>", req.Body);
        Assert.Contains("<InquireCustomerResponse>", resp.Body);
        Assert.Equal([Samples.FakeTckn], req.Identifiers[IdentifierKeys.Tckn]);

        var start = new DateTime(2026, 3, 3, 16, 19, 18);
        Assert.Equal(start, req.Timestamp!.Value.DateTime);
        Assert.Equal(start.AddMilliseconds(1500), resp.Timestamp!.Value.DateTime);
    }

    [Fact]
    public void Incoming_call_direction_swaps_giden_and_gelen()
    {
        var (entries, _) = Parse(new DbXmlParser(), Samples.DbXml, @"C:\mem\WSC_TEST.xml");
        var req = entries[2];
        var resp = entries[3];
        Assert.Equal(LogDirection.Request, req.Direction);
        Assert.Contains("\"notify\"", req.Body);
        Assert.Contains("\"result\"", resp.Body);
        Assert.Equal("WSC_TEST.xml#1235", resp.RecordKey);
    }

    [Fact]
    public void Row_with_only_request_yields_single_entry()
    {
        var (entries, _) = Parse(new DbXmlParser(), Samples.DbXml, @"C:\mem\WSC_TEST.xml");
        var only = entries[4];
        Assert.Equal(LogDirection.Request, only.Direction);
        Assert.Equal("/api/only/request", only.Endpoint);
        Assert.Equal("POST /api/only/request", only.Summary);
        Assert.Equal([0L, 1, 2, 3, 4], entries.Select(e => e.Sequence));
    }
}

public class GenericXmlParserTests
{
    [Fact]
    public void Repeated_children_become_entries()
    {
        var (entries, _) = Parse(new GenericXmlParser(), Samples.GenericXml, @"C:\mem\events.xml");
        Assert.Equal(3, entries.Count);
        Assert.Equal(LogLevel.Error, entries[0].Level);
        Assert.Equal(TimeSpan.FromHours(3), entries[0].Timestamp!.Value.Offset);
        Assert.Equal("Birinci olay", entries[0].Summary);
        Assert.Equal(new DateTime(2026, 1, 1, 10, 0, 5), entries[1].Timestamp!.Value.DateTime);
        Assert.Null(entries[2].Timestamp);
        Assert.All(entries, e => Assert.Equal("xml", e.Format));
    }

    [Fact]
    public void Malformed_xml_is_counted()
    {
        var (entries, diag) = Parse(new GenericXmlParser(), "<logs><e>1</e><e>2</logs>");
        Assert.Single(entries);
        Assert.Equal(1, diag.MalformedRecords);
    }
}
