namespace LogSync.Parsing.Tests.Fixtures;

/// <summary>
/// Sentetik örnekler. Gerçek kişi verisi içermez: TCKN 10000000146 (geçerli kontrol haneli sahte),
/// GSM 5550000000, alan adları example.test, IP yok.
/// </summary>
internal static class Samples
{
    public const string FakeTckn = "10000000146";
    public const string FakeGsm = "5550000000";

    public static string SvcEvent(string time, string threadId, string source, string bodyXml, string? header = null,
        string activityId = "00000000-0000-0000-0000-000000000000", int level = 8) =>
        $$"""<E2ETraceEvent xmlns="http://schemas.microsoft.com/2004/06/E2ETraceEvent"><System xmlns="http://schemas.microsoft.com/2004/06/windows/eventlog/system"><EventID>0</EventID><Type>3</Type><SubType Name="Information">0</SubType><Level>{{level}}</Level><TimeCreated SystemTime="{{time}}" /><Source Name="System.ServiceModel.MessageLogging" /><Correlation ActivityID="{{{activityId}}}" /><Execution ProcessName="w3wp" ProcessID="100" ThreadID="{{threadId}}" /><Channel/><Computer>TESTHOST</Computer></System><ApplicationData><TraceData><DataItem><MessageLogTraceRecord Time="{{time}}" Source="{{source}}" Type="System.ServiceModel.Channels.BufferedMessage" xmlns="http://schemas.microsoft.com/2004/06/ServiceModel/Management/MessageTrace"><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="http://www.w3.org/2005/08/addressing"><s:Header>{{header}}</s:Header><s:Body>{{bodyXml}}</s:Body></s:Envelope></MessageLogTraceRecord></DataItem></TraceData></ApplicationData></E2ETraceEvent>""";

    /// <summary>İki thread'in iç içe geçtiği svclog: T1 A→AResponse, T2 B→BResponse.</summary>
    public static string SvcInterleaved =>
        string.Concat(
            SvcEvent("2026-02-26T06:49:02.1000000Z", "11", "ServiceLevelSendRequest",
                $"<InquireCustomerRequestMessage xmlns=\"urn:test\"><Tckn>{FakeTckn}</Tckn></InquireCustomerRequestMessage>",
                "<a:MessageID>urn:uuid:aaaaaaaa-0000-0000-0000-000000000001</a:MessageID><a:To s:mustUnderstand=\"1\">http://svc.example.test/Customer/CustomerService.svc</a:To>",
                activityId: "12345678-90ab-cdef-1234-567890abcdef"),
            "\r\n",
            SvcEvent("2026-02-26T06:49:02.2000000Z", "22", "ServiceLevelSendRequest",
                "<InquireProductOrderInfo xmlns=\"urn:test\"><Id>1</Id></InquireProductOrderInfo>"),
            "\r\n",
            SvcEvent("2026-02-26T06:49:02.3000000Z", "22", "ServiceLevelReceiveReply",
                "<InquireProductOrderInfoResponse xmlns=\"urn:test\"><Result>OK</Result></InquireProductOrderInfoResponse>"),
            "\r\n",
            SvcEvent("2026-02-26T06:49:02.4000000Z", "11", "ServiceLevelReceiveReply",
                $"<InquireCustomerResponseMessage xmlns=\"urn:test\"><Gsm>0{FakeGsm}</Gsm></InquireCustomerResponseMessage>",
                "<a:RelatesTo>urn:uuid:aaaaaaaa-0000-0000-0000-000000000001</a:RelatesTo>"));

    public const string DbXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <SELECT_FROM_wsc_TEST_LOG_WHERE_X>
          <DATA_RECORD>
            <ID>1,234</ID>
            <SERVIS_ADI>CustomerService</SERVIS_ADI>
            <ISLEM_ADI>InquireCustomer</ISLEM_ADI>
            <GECEN_SURE_MS>1,500</GECEN_SURE_MS>
            <TTARIH>2026-03-03 16:19:18.000</TTARIH>
            <WS_CAGRI_YONU>1</WS_CAGRI_YONU>
            <RETURN_CODE>200</RETURN_CODE>
            <GIDEN_MESAJ>&lt;s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"&gt;&lt;s:Body&gt;&lt;InquireCustomer&gt;&lt;Tckn&gt;10000000146&lt;/Tckn&gt;&lt;/InquireCustomer&gt;&lt;/s:Body&gt;&lt;/s:Envelope&gt;</GIDEN_MESAJ>
            <GELEN_MESAJ>&lt;s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"&gt;&lt;s:Body&gt;&lt;InquireCustomerResponse&gt;&lt;Ok&gt;1&lt;/Ok&gt;&lt;/InquireCustomerResponse&gt;&lt;/s:Body&gt;&lt;/s:Envelope&gt;</GELEN_MESAJ>
          </DATA_RECORD>
          <DATA_RECORD>
            <ID>1,235</ID>
            <SERVIS_ADI>CustomerService</SERVIS_ADI>
            <ISLEM_ADI>Notify</ISLEM_ADI>
            <TTARIH>2026-03-03 16:19:19.000</TTARIH>
            <WS_CAGRI_YONU>2</WS_CAGRI_YONU>
            <GIDEN_MESAJ>{"result":"ok"}</GIDEN_MESAJ>
            <GELEN_MESAJ>{"notify":"x"}</GELEN_MESAJ>
          </DATA_RECORD>
          <DATA_RECORD>
            <ID>1,236</ID>
            <REQUEST_URI>/api/only/request?x=1</REQUEST_URI>
            <REQUEST_METHOD>post</REQUEST_METHOD>
            <REQUEST>{"q":1}</REQUEST>
            <RESPONSE></RESPONSE>
            <START_DATE>2026-03-03 16:20:00.000</START_DATE>
          </DATA_RECORD>
        </SELECT_FROM_wsc_TEST_LOG_WHERE_X>
        """;

    public const string GenericXml = """
        <?xml version="1.0"?>
        <logs>
          <event time="2026-01-01T10:00:00+03:00" level="ERROR"><message>Birinci olay</message></event>
          <event><timestamp>2026-01-01 10:00:05</timestamp><level>info</level><message>İkinci olay</message></event>
          <event><message>Zamansız olay</message></event>
        </logs>
        """;

    public const string JsonArray = """
        [
          {"timestamp": "2026-02-28T10:15:33.000+03:00", "level": "info", "message": "Giriş", "endpoint": "/api/auth/login", "type": "request", "correlationId": "c-1"},
          {"timestamp": "2026-02-28T10:15:33.500+03:00", "level": "info", "message": "Giriş tamam", "endpoint": "/api/auth/login", "type": "response", "correlationId": "c-1"},
          {"level": "error", "message": "Zamanı yok"}
        ]
        """;

    public const string Ndjson = """
        {"time":"2026-02-28T10:00:00Z","msg":"satır bir","requestId":"r-9","request":{"a":1},"response":{"b":2}}
        bu satır JSON değil
        {"time":"2026-02-28T10:00:01Z",
          "msg":"girintili nesne"}
        """;

    public const string Charles = """
        /* Export Start */
        URL: http://api.example.test/moim/api/v1/items?page=2
        Method: GET
        Protocol: http/1.1
        Status: Complete
        Response: 200 OK
        SSL: No

        Request time: Sun Mar 01 20:24:53 GMT+03:00 2026
        Response time: Sun Mar 01 20:24:54 GMT+03:00 2026
        Duration: 76 ms

        ---------- Request ----------

        Content-Type: application/json

        (no body)

        ---------- Response ----------

        Content-Type: application/json

        {"items":[1,2]}
        URL: http://api.example.test/moim/api/v1/fail
        Method: POST
        Protocol: http/1.1
        Status: Failed
        Response: java.net.ConnectException: Failed to connect
        Request time: Sun Mar 01 20:25:00 GMT+03:00 2026
        Response time: null
        Duration: null
        /* Export End */
        """;

    public const string ApiTest = """

        ------------Request------------
        Request Sent
        Time: 2026-02-25 11:02:08 +0000
        Method: PUT
        URL: https://api.example.test/oim/subscriptions/remindme?x=1
        Request Headers:
        Accept : application/json

        ------------Response------------
        Response Received
        StartTime:2026-02-25 11:02:08 +0000 EndTime:2026-02-25 11:02:09 +0000 Duration:0.137
        Request:Method: PUT	URL: https://api.example.test/oim/subscriptions/remindme?x=1
        Response:
        {"status":"success"}
        """;

    public const string OkHttp = """
        Branch Name: feature/test
        Build Time: Mon Jul 07 14:55:06 GMT+03:00 2025
        Start time: 2025-07-09 15:46:07.566
        --> GET https://api.example.test/oim/api/parameters?fetchTime=1
        --> END GET
        Start time: 2025-07-09 15:46:07.600
        --> POST https://api.example.test/oim/api/login
        Content-Type: application/json
        {"user":"x"}
        --> END POST (12-byte body)
        <-- 200 OK https://api.example.test/oim/api/login (100ms)
        Date: Wed, 09 Jul 2025 12:46:08 GMT
        {"ok":true}
        <-- END HTTP (11-byte body)
        <-- 500 https://api.example.test/oim/api/parameters?fetchTime=1 (302ms)
        <-- END HTTP
        --------------------
        """;

    public const string LogcatThreadtime = """
        --------- beginning of main
        04-16 20:36:51.220  1000  2000 I MyTag   : birinci satır
        04-16 20:36:51.220  1000  2000 I MyTag   : aynı mesajın devamı
        04-16 20:36:51.221  1000  2000 I OtherTag: başka mesaj
        04-16 20:36:51.300  1000  3000 I okhttp.OkHttpClient: --> POST https://api.example.test/api/x?y=1
        04-16 20:36:51.301  1000  2000 D MyTag   : araya giren satır
        04-16 20:36:51.302  1000  3000 I okhttp.OkHttpClient: {"tckn":"10000000146"}
        04-16 20:36:51.303  1000  3000 I okhttp.OkHttpClient: --> END POST (22-byte body)
        04-16 20:36:51.500  1000  3000 I okhttp.OkHttpClient: <-- 200 OK https://api.example.test/api/x?y=1 (199ms)
        04-16 20:36:51.501  1000  3000 I okhttp.OkHttpClient: <-- END HTTP (2-byte body)
        04-16 20:36:52.000  1000  2000 E MyTag   : java.lang.IllegalStateException: test
        """;

    public const string LogcatJson = """
        {"date":"2026-04-16T07:34:46.011Z","pid":1426,"tid":4920,"priority":3,"tag":"Wifi","message":"bir"}
        {"date":"2026-04-16T07:34:46.015Z","pid":1426,"tid":2666,"priority":6,"tag":"Ins","message":"hata"}
        {"date":"2026-04-16T07:34:46.020Z","pid":1426,"tid":2666,"priority":4,"tag":"okhttp.OkHttpClient","message":"--> GET https://api.example.test/a"}
        {"date":"2026-04-16T07:34:46.021Z","pid":1426,"tid":2666,"priority":4,"tag":"okhttp.OkHttpClient","message":"--> END GET"}
        """;

    public const string LogcatBrief = """
        I/ActivityManager(  123): Start proc
        W/Other(  124): uyarı
        """;

    public const string LogcatLong = """
        [ 04-16 20:36:51.220  1000: 2000 I/LongTag ]
        uzun biçim mesajı

        [ 04-16 20:36:52.000  1000: 2000 W/LongTag ]
        ikinci mesaj
        """;

    public const string WebLogicBracket = """
        java.lang.NullPointerException>
        <Feb 19, 2026 2:08:58,083 PM EET> <Notice> <Stdout> <BEA-000000> <Name=TheCustId; Value=1>
        <Feb 19, 2026 2:08:59,100 PM EET> <Error> <Stdout> <BEA-000000> <Hata oluştu>
            at com.example.Foo.bar(Foo.java:10)
        """;

    public const string WebLogicLog4j =
        "\u001b[30m2025-12-29 18:43:16,421\u001b[0;39m \u001b[34mINFO \u001b[0;39m [\u001b[34m[ACTIVE] ExecuteThread: '7' for queue: 'weblogic.kernel.Default (self-tuning)'\u001b[0;39m] [ADSL_NO=1234567890][Session=abc] com.example.Filter: istek geldi\n" +
        "2025-12-29 18:43:17,000 ERROR [[ACTIVE] ExecuteThread: '8' for queue: 'weblogic.kernel.Default (self-tuning)'] com.example.Svc: patladı\n" +
        "java.lang.RuntimeException: x\n" +
        "\tat com.example.Svc.run(Svc.java:1)\n";

    public const string GenericText = """
        2026-01-05 10:00:00,123 INFO [main] uygulama başladı
        2026-01-05 10:00:01.500+03:00 ERROR bir hata
          devam satırı 1
          devam satırı 2
        [2026-01-05T10:00:02Z] WARN köşeli parantezli
        """;
}
