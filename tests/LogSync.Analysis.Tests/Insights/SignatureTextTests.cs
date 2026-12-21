using LogSync.Analysis.Insights;

namespace LogSync.Analysis.Tests.Insights;

public class SignatureTextTests
{
    [Theory]
    [InlineData("Order 12345 not found", "Order 987 not found")]
    [InlineData("Order 12345", "Order 1,5")]
    [InlineData("Id 3f2504e0-4f89-11d3-9a0c-0305e82c3301 yok", "Id 7c9e6679-7425-40de-944b-e07fc1f90ae7 yok")]
    [InlineData("Token 3f2504e04f8911d39a0c0305e82c3301", "Token 7c9e6679742540de944be07fc1f90ae7")]
    [InlineData("at 2026-02-26 09:00:01.123 failed", "at 2026-02-27T10:11:12+03:00 failed")]
    [InlineData("at 26.02.2026 09:00:01 failed", "at 01.03.2026 9:10 failed")]
    [InlineData("Expired Feb 23, 2026 1:22:33 PM EET", "Expired Mar 3, 2026 11:02:03 AM EET")]
    [InlineData("Expired Mon Feb 23 13:22:33 EET 2026", "Expired Tue Mar 3 11:02:03 EET 2026")]
    [InlineData("Value 'abc' invalid", "Value 'x y z' invalid")]
    [InlineData("Value \"abc\" invalid", "Value \"\" invalid")]
    [InlineData("Lock 0x1F03 busy", "Lock 0xAB12CD busy")]
    [InlineData("Obj Foo@1a2b3c4d", "Obj Foo@5e6f7a8b")]
    [InlineData("Session=abcXYZ açılamadı", "Session=q1w2 açılamadı")]
    [InlineData("sessionId: Kx9pQ, hata", "sessionId: Zz1, hata")]
    [InlineData("JSession Yh2vK9QpL0mN8bV7cX6zA5sD4fG3hJ1!-1234!567 bitti", "JSession Ab1vK9QpL0mN8bV7cX6zA5sD4fG3hJ1!99!7 bitti")]
    [InlineData("pool-3-thread-17 durdu", "pool-1-thread-2 durdu")]
    [InlineData("[ACTIVE] ExecuteThread: '12' for queue: 'a' durdu", "[STUCK] ExecuteThread: '3' for queue: 'a' durdu")]
    [InlineData("GET https://api.example.test/v1/orders/123?x=1 failed", "GET https://api.example.test/v1/orders/99887?y=2&z=3 failed")]
    [InlineData("Geçersiz TCKN 10000000146", "Geçersiz TCKN 20000000046")]
    [InlineData("kullanici12345 yok", "kullanici99887 yok")]
    [InlineData("ids 1, 2, 3", "ids 4, 5")]
    [InlineData("<r><id>abc</id></r>", "<r><id>def gh</id></r>")]
    public void VariableParts_ProduceSameText(string a, string b) =>
        Assert.Equal(SignatureText.Normalize(a), SignatureText.Normalize(b));

    [Theory]
    [InlineData("ORA-00001: unique constraint", "ORA-12170: unique constraint")]
    [InlineData("HTTP 500 alındı", "HTTP 503 alındı")]
    [InlineData("HTTP/1.1 404 alındı", "HTTP/1.1 500 alındı")]
    [InlineData("status code: 401", "status code: 403")]
    [InlineData("statusCode=400", "statusCode=409")]
    [InlineData("hata kodu 17", "hata kodu 18")]
    [InlineData("ERR-1001 oluştu", "ERR-1002 oluştu")]
    [InlineData("SQLCODE=-803", "SQLCODE=-911")]
    [InlineData("GET https://api.example.test/v1/orders failed", "GET https://api.example.test/v2/orders failed")]
    [InlineData("Order 1 not found", "Order 1 locked")]
    [InlineData("{\"adsl\":\"x\"}", "{\"gsm\":\"x\"}")]
    [InlineData("oauth2 reddetti", "oauth1 reddetti")]
    public void MeaningfulParts_StayDifferent(string a, string b) =>
        Assert.NotEqual(SignatureText.Normalize(a), SignatureText.Normalize(b));

    [Theory]
    [InlineData("Order 12345 not found", "Order * not found")]
    [InlineData("ORA-01403: no data at line 12", "ORA-01403: no data at line *")]
    [InlineData("müşteri'nin kaydı 5 ve 'x' değeri", "müşteri'nin kaydı * ve * değeri")]
    [InlineData("GET https://10.1.2.3:8443/a/123/b?q=1", "GET https://10.1.2.3:8443/a/*/b")]
    [InlineData("  çok   boşluk\t1 ", "çok boşluk *")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void Normalize_ExactText(string? input, string expected) =>
        Assert.Equal(expected, SignatureText.Normalize(input));

    [Theory]
    [InlineData("/api/orders/123", "/api/orders/*")]
    [InlineData("/api/v1/orders?id=5", "/api/v1/orders")]
    [InlineData("POST /x/3f2504e0-4f89-11d3-9a0c-0305e82c3301/y", "POST /x/*/y")]
    [InlineData("tr.example.Dao2024Impl", "tr.example.Dao2024Impl")]
    [InlineData("/Service.svc;jsessionid=abc", "/Service.svc")]
    [InlineData("", null)]
    public void NormalizePath_MasksIds(string input, string? expected) =>
        Assert.Equal(expected, SignatureText.NormalizePath(input));

    [Theory]
    [InlineData("x java.sql.SQLException: ORA-00001: k\n\tat a.b(c)", "SQLException", "ORA-00001: k")]
    [InlineData("System.InvalidOperationException: a ---> System.Net.WebException: b", "InvalidOperationException", "a")]
    [InlineData("java.lang.OutOfMemoryError: heap", "OutOfMemoryError", "heap")]
    [InlineData("com.x.Outer$InnerException", "InnerException", null)]
    [InlineData("GlobalExceptionHandler: FooException: y", "FooException", "y")]
    [InlineData("java.lang.Exception: z", "Exception", "z")]
    [InlineData("{\"m\":\"BarException: k\",\"c\":1}", "BarException", "k")]
    [InlineData("Exception occurred, General Error, ResponseError", null, null)]
    public void FindException_ReadsTypeAndMessage(string body, string? type, string? message) =>
        Assert.Equal((type, message), SignatureText.FindException(body));

    [Theory]
    [InlineData("E\n\tat java.util.X.a(X.java:1)\n\tat org.springframework.Y.b(Y.java:2)\n\tat com.acme.Svc.run(Svc.java:42)", "com.acme.Svc.run")]
    [InlineData("E\n\tat java.base/java.lang.Thread.run(Thread.java:1)", null)]
    [InlineData("E\n\tat com.acme.Svc$$EnhancerBySpringCGLIB$$3f2a.run(<generated>)", "com.acme.Svc.run")]
    [InlineData("E\n\tat com.acme.Svc.lambda$run$12(Svc.java:42)", "com.acme.Svc.lambda$run")]
    [InlineData("E\r\n   konum: Acme.Svc.<RunAsync>d__12.MoveNext() C:\\x.cs içinde: satır 5", "Acme.Svc.<RunAsync>d__.MoveNext")]
    [InlineData("{\"stack\":\"E\\n\\tat com.acme.Svc.run(Svc.java:42)\"}", "com.acme.Svc.run")]
    public void FirstOwnFrame_SkipsLibraries(string body, string? expected) =>
        Assert.Equal(expected, SignatureText.FirstOwnFrame(body));

    [Fact]
    public void FullMessage_TruncatedSummary_ReadsLineFromBody()
    {
        var line = "Sipariş işlenemedi " + new string('a', 60) + " " + string.Join(' ', Enumerable.Repeat("kelime", 20));
        var summary = line[..157] + "...";
        Assert.Equal(line, SignatureText.FullMessage(summary, "2026-01-01 ERROR " + line + "\nikinci satır"));
        Assert.DoesNotContain("...", SignatureText.FullMessage(summary, "başka"));
    }

    [Fact]
    public void LongBlob_IsLinear()
    {
        var blob = new string('a', 16_000) + "ErrorException" + new string('1', 16_000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 20; i++)
        {
            SignatureText.Normalize(blob);
            SignatureText.FindException(blob);
            SignatureText.FindPayloadMessage(blob);
            SignatureText.FirstOwnFrame(blob);
            SignatureText.FindCauses(blob);
        }
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.Elapsed}");
    }
}
