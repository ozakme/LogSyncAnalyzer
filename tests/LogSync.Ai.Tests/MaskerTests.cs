using System.Diagnostics;
using System.Text;
using LogSync.Ai.Masking;
using LogSync.Core.Models;

namespace LogSync.Ai.Tests;

/// <summary>Bütün değerler sentetiktir.</summary>
public class MaskerTests
{
    [Theory]
    // TCKN
    [InlineData("tc 10000000146 bulundu", "10000000146", "TCKN_1")]
    [InlineData("id=10000000146;", "10000000146", "TCKN_1")]
    [InlineData("100 000 001 46", "100 000 001 46", "TCKN_1")]
    [InlineData("<tckn>12345678901</tckn>", "12345678901", "TCKN_1")]
    [InlineData("<ns:tcKimlikNo xsi:type=\"xsd:string\">12345678901</ns:tcKimlikNo>", "12345678901", "TCKN_1")]
    [InlineData("{\"identityNumber\": 12345678901}", "12345678901", "TCKN_1")]
    [InlineData("musteri 12345678901 yok", "12345678901", "NUMARA_1")]
    // GSM
    [InlineData("gsm 5321234567", "5321234567", "GSM_1")]
    [InlineData("gsm 05321234567", "05321234567", "GSM_1")]
    [InlineData("gsm 905321234567", "905321234567", "GSM_1")]
    [InlineData("gsm +905321234567", "+905321234567", "GSM_1")]
    [InlineData("gsm 00905321234567", "00905321234567", "GSM_1")]
    [InlineData("gsm 0532 123 45 67", "0532 123 45 67", "GSM_1")]
    [InlineData("gsm 0532-123-45-67", "0532-123-45-67", "GSM_1")]
    [InlineData("gsm 0532.123.4567", "0532.123.4567", "GSM_1")]
    [InlineData("gsm +90 (532) 123 45 67", "532) 123 45 67", "GSM_1")]
    [InlineData("gsm 0 (532) 123 4567", "532) 123 4567", "GSM_1")]
    [InlineData("gsm: 0532 123 45 67", "0532 123 45 67", "GSM_1")]
    [InlineData("msisdn=532 1234567", "532 1234567", "GSM_1")]
    [InlineData("tel 0212 345 67 89", "0212 345 67 89", "TEL_1")]
    // xDSL
    [InlineData("[ADSL_NO=8812345678]", "8812345678", "XDSL_1")]
    [InlineData("xDSL: 123456", "123456", "XDSL_1")]
    [InlineData("hizmet 8812345678", "8812345678", "XDSL_1")]
    [InlineData("<hizmetNo>7654321</hizmetNo>", "7654321", "XDSL_1")]
    // Oturum
    [InlineData("[Session=AbC123xyz]", "AbC123xyz", "SESSION_1")]
    [InlineData("<sessionId>q1w2e3r4</sessionId>", "q1w2e3r4", "SESSION_1")]
    [InlineData("/app;jsessionid=9F8E7D6C?x=1", "9F8E7D6C", "SESSION_1")]
    [InlineData("{\\\"sessionId\\\":\\\"abcd-1234\\\"}", "abcd-1234", "SESSION_1")]
    // E-posta
    [InlineData("to ali.veli+x@ornek.com.tr, ok", "ali.veli+x@ornek.com.tr", "EPOSTA_1")]
    [InlineData("?u=ali%40ornek.com&x=1", "ali%40ornek.com", "EPOSTA_1")]
    // IP
    [InlineData("from 192.168.10.25:8080", "192.168.10.25", "IP_1")]
    [InlineData("peer 2001:db8:0:1::17 ok", "2001:db8:0:1::17", "IP_1")]
    // Kart, IBAN
    [InlineData("kart 4111111111111111", "4111111111111111", "KART_1")]
    [InlineData("kart 4111 1111 1111 1111", "4111 1111 1111 1111", "KART_1")]
    [InlineData("kart 4111-1111-1111-1111", "4111-1111-1111-1111", "KART_1")]
    [InlineData("kart 378282246310005", "378282246310005", "KART_1")]
    [InlineData("TR330006100519786457841326", "TR330006100519786457841326", "IBAN_1")]
    [InlineData("TR33 0006 1005 1978 6457 8413 26", "TR33 0006 1005 1978 6457 8413 26", "IBAN_1")]
    [InlineData("iban DE89370400440532013000.", "DE89370400440532013000", "IBAN_1")]
    // Belirteçler
    [InlineData("Authorization: Bearer abcDEF123456.xyz", "abcDEF123456.xyz", "TOKEN_1")]
    [InlineData("Authorization: Basic YWxpOnBhc3M=", "YWxpOnBhc3M=", "TOKEN_1")]
    [InlineData("[Authorization: Bearer abcDEF123456, Accept: */*]", "abcDEF123456", "TOKEN_1")]
    [InlineData("{\"Authorization\":\"Bearer abcDEF123456\"}", "abcDEF123456", "TOKEN_1")]
    [InlineData("Cookie: a=b1b2b3; uid=9988", "a=b1b2b3; uid=9988", "TOKEN_1")]
    [InlineData("Set-Cookie: SID=zzz999; Path=/", "zzz999", "TOKEN_1")]
    [InlineData("jwt eyJhbGciOiJIUzI1.eyJzdWIiOiIx.c2ln", "eyJhbGciOiJIUzI1.eyJzdWIiOiIx.c2ln", "TOKEN_1")]
    [InlineData("{\"access_token\":\"aa.bb-cc_dd\"}", "aa.bb-cc_dd", "TOKEN_1")]
    [InlineData("https://h/x?token=abc123def&y=1", "abc123def", "TOKEN_1")]
    // Şifreler
    [InlineData("<Password>Gizli!1</Password>", "Gizli!1", "SIFRE_1")]
    [InlineData("<wsse:Password Type=\"http://x#PasswordText\">Gizli!1</wsse:Password>", "Gizli!1", "SIFRE_1")]
    [InlineData("&lt;password&gt;Gizli!1&lt;/password&gt;", "Gizli!1", "SIFRE_1")]
    [InlineData("&amp;lt;password&amp;gt;Gizli!1&amp;lt;/password&amp;gt;", "Gizli!1", "SIFRE_1")]
    [InlineData("<password><![CDATA[Giz<li>!1]]></password>", "Giz<li>!1", "SIFRE_1")]
    [InlineData("{\"password\" : \"Giz\\\"li!1\"}", "Giz\\\"li!1", "SIFRE_1")]
    [InlineData("{\\\"password\\\":\\\"Gizli!1\\\"}", "Gizli!1", "SIFRE_1")]
    [InlineData("password=Gizli!1&x=2", "Gizli!1", "SIFRE_1")]
    [InlineData("User(id=1, password=Gizli!1, active=true)", "Gizli!1", "SIFRE_1")]
    [InlineData("Server=db;User=x;Pwd=Gizli!1;", "Gizli!1", "SIFRE_1")]
    [InlineData("x-api-key: k9k9k9k9", "k9k9k9k9", "SIFRE_1")]
    [InlineData("<param name=\"password\">Gizli!1</param>", "Gizli!1", "SIFRE_1")]
    [InlineData("<param name=\"password\" value=\"Gizli!1\"/>", "Gizli!1", "SIFRE_1")]
    [InlineData("<a:Key>password</a:Key><a:Value>Gizli!1</a:Value>", "Gizli!1", "SIFRE_1")]
    [InlineData("{\"key\":\"password\",\"value\":\"Gizli!1\"}", "Gizli!1", "SIFRE_1")]
    [InlineData("https://ali:Gizli!1@sunucu/x", "Gizli!1", "SIFRE_1")]
    [InlineData("<password>Gizli!1", "Gizli!1", "SIFRE_1")]
    // Kişi bilgileri
    [InlineData("<ad>Ayşe</ad>", "Ayşe", "AD_1")]
    [InlineData("<name>Ayşe Yılmaz</name>", "Ayşe Yılmaz", "AD_1")]
    [InlineData("{\"soyad\":\"Yılmaz\"}", "Yılmaz", "AD_1")]
    [InlineData("{\"firstName\":\"Ayşe\"}", "Ayşe", "AD_1")]
    [InlineData("{\"customerName\":\"AYŞE YILMAZ\"}", "AYŞE YILMAZ", "AD_1")]
    [InlineData("{\"anneAdi\":\"Fatma\"}", "Fatma", "AD_1")]
    [InlineData("Customer(firstName=Ayşe Nur, city=X)", "Ayşe Nur", "AD_1")]
    [InlineData("<adres>Çiçek Sk. No:5 Çankaya</adres>", "Çiçek Sk. No:5 Çankaya", "ADRES_1")]
    [InlineData("{\"address\":\"Çiçek Sk. No:5\"}", "Çiçek Sk. No:5", "ADRES_1")]
    [InlineData("<dogumTarihi>1990-01-02</dogumTarihi>", "1990-01-02", "DOGUM_1")]
    [InlineData("{\"birthDate\":\"02.01.1990\"}", "02.01.1990", "DOGUM_1")]
    [InlineData("C:\\Users\\ayse\\log.txt", "ayse", "AD_1")]
    public void Masks(string text, string secret, string placeholder)
    {
        var masked = new Masker().Mask(text);
        Assert.DoesNotContain(secret, masked);
        Assert.Contains(placeholder, masked);
    }

    [Theory]
    [InlineData("2026-12-21 10:11:12.345 INFO süre 1234 ms")]
    [InlineData("2026-12-21T10:11:12.3456789+03:00")]
    [InlineData("epoch 1734771234567 1734771234 1734771234567890")]
    [InlineData("HTTP/1.1 500 Internal Server Error, Content-Length: 123456")]
    [InlineData("tr.com.ornek.service.CustomerNameValidator.validate(CustomerNameValidator.java:128)")]
    [InlineData("System.NullReferenceException at Foo.Bar.PasswordService.Reset() line 42")]
    [InlineData("{\"className\":\"OrderService\",\"status\":200,\"elapsedMs\":15}")]
    [InlineData("{\"name\":\"GetCustomerInfo\"}")]
    [InlineData("<status>200</status><resultCode>0</resultCode>")]
    [InlineData("Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
    [InlineData("Chrome/120.0.0.0 Safari/537.36")]
    [InlineData("id 3f2504e0-4f89-11d3-9a0c-0305e82c3301 ve 11111111-2222-3333-4444-905321234567")]
    [InlineData("hash 9b5321234567ab")]
    [InlineData("oran 0.5321234567 ve 12,5321234567")]
    [InlineData("std::vector<int> a::b 10:11:12")]
    [InlineData("<a:Address>http://schemas.ornek.com/ws/anonymous</a:Address>")]
    [InlineData("{\"passwordExpired\":false,\"token\":null,\"sessionTimeout\":30}")]
    [InlineData("127.0.0.1 ve 0.0.0.0")]
    [InlineData("20261221101112 2026122110")]
    [InlineData("com.foo.Bar@1a2b3c")]
    [InlineData("Basic authentication gerekli")]
    [InlineData("password=**** <password></password>")]
    public void Leaves_technical_text_alone(string text) => Assert.Equal(text, new Masker().Mask(text));

    [Fact]
    public void Same_value_gets_the_same_placeholder_in_every_format()
    {
        var masker = new Masker();
        var masked = masker.Mask("0532 123 45 67 | +905321234567 | {\"gsm\":\"5321234567\"} | 05339998877");
        Assert.Equal("GSM_1 | GSM_1 | {\"gsm\":\"GSM_1\"} | GSM_2", masked);
        Assert.Equal(2, masker.DistinctCount);
        Assert.Equal([("GSM", 2)], masker.Summary);
        Assert.Equal("tekrar GSM_2", masker.Mask("tekrar 5339998877"));
    }

    [Fact]
    public void Labelled_value_is_masked_everywhere_even_in_other_records()
    {
        var masked = new Masker().Mask(["akış Zx81Qq başladı", "<sessionId>Zx81Qq</sessionId>", "Zx81Qq99 başka", "<surname>Korkmaz</surname> Sn. KORKMAZ"], null);
        Assert.Equal("akış SESSION_1 başladı", masked[0]);
        Assert.Equal("<sessionId>SESSION_1</sessionId>", masked[1]);
        Assert.Equal("Zx81Qq99 başka", masked[2]);
        Assert.Equal("<surname>AD_1</surname> Sn. AD_1", masked[3]);
    }

    [Fact]
    public void Identifiers_of_the_entry_are_masked()
    {
        var entry = new LogEntry
        {
            SourcePath = "a.log",
            Identifiers = new Dictionary<string, IReadOnlyList<string>>
            {
                [IdentifierKeys.Xdsl] = ["77123"],
                ["Session"] = ["s3ss10n"],
                [IdentifierKeys.TransactionId] = ["trx-55555"],
            },
        };
        Assert.Equal("no XDSL_1 oturum SESSION_1 işlem trx-55555", new Masker().Mask(["no 77123 oturum s3ss10n işlem trx-55555"], [entry])[0]);
    }

    [Fact]
    public void Json_arrays_and_numbers_are_masked()
    {
        var masked = new Masker().Mask("{\"tckn\":[\"12345678901\", \"12345678902\"],\"phone\":5321234567,\"x\":[1,2]}");
        Assert.Equal("{\"tckn\":[\"TCKN_1\", \"TCKN_2\"],\"phone\":GSM_1,\"x\":[1,2]}", masked);
    }

    [Fact]
    public void Unmask_restores_values_but_not_secrets()
    {
        var masker = new Masker();
        masker.Mask("<ad>Ayşe</ad><password>Gizli!1</password> 0532 123 45 67");
        Assert.Equal("Ayşe 0532 123 45 67 SIFRE_1 GSM_9", masker.Unmask("AD_1 GSM_1 SIFRE_1 GSM_9"));
        Assert.Equal("Gizli!1 5321234567", masker.Unmask("SIFRE_1 GSM_1", secrets: true, normalized: true));
        Assert.Equal("GSM_12 XAD_1", masker.Unmask("GSM_12 XAD_1"));
    }

    [Fact]
    public void Placeholder_already_in_the_log_is_not_reused()
    {
        var masker = new Masker();
        Assert.Equal("GSM_1 GSM_2", masker.Mask("GSM_1 5321234567"));
        Assert.Equal("GSM_1", masker.Unmask("GSM_1"));
    }

    [Fact]
    public void Placeholder_typed_in_a_follow_up_is_kept()
    {
        var masker = new Masker();
        masker.Mask("[Session=AbC123xyz]");
        Assert.Equal("session=SESSION_1 nerede kapandı", masker.Mask("session=SESSION_1 nerede kapandı"));
    }

    [Fact]
    public void Groups_can_be_switched_off_but_secrets_stay_masked()
    {
        var options = new MaskingOptions { Identity = false, Phone = false, Session = false, Email = false, Ip = false, Personal = false };
        Assert.False(options.AllOn);
        Assert.Equal("10000000146 5321234567 a@b.com 10.1.2.3 <ad>Ayşe</ad> <pin>SIFRE_1</pin>",
            new Masker(options).Mask("10000000146 5321234567 a@b.com 10.1.2.3 <ad>Ayşe</ad> <pin>4821</pin>"));
        Assert.True(new MaskingOptions().AllOn);
    }

    [Fact]
    public void Regex_timeout_fails_closed()
    {
        var masker = new Masker(regexTimeout: TimeSpan.FromTicks(1));
        var text = string.Concat(Enumerable.Repeat("<a b=\"c\">deger 123</a> ", 20_000));
        var ex = Assert.Throws<AiException>(() => masker.Mask(text));
        Assert.Equal(AiErrorKind.Masking, ex.Kind);
    }

    [Fact]
    public void Cancellation_is_honoured() =>
        Assert.Throws<OperationCanceledException>(() => new Masker().Mask("x 1", new CancellationToken(true)));

    [Fact]
    public void Two_megabytes_are_masked_quickly()
    {
        var sb = new StringBuilder();
        for (int i = 0; sb.Length < 1_000_000; i++)
            sb.Append($"2026-12-21 10:11:12.345 INFO <sessionId>oturum{i % 3000}</sessionId><ad>Ayşe</ad> gsm=0532{i % 10_000_000:0000000} {{\"status\":200}}\n");
        // Boşluksuz uzun dizeler geri izlemeli ifadelerin en kötü durumudur.
        sb.Append('A', 300_000).Append('1', 200_000).Append('\\', 100_000).Append('<', 100_000).Append(string.Concat(Enumerable.Repeat("a:", 100_000))).Append('.', 100_000);
        var text = sb.ToString();
        var masker = new Masker();
        masker.Mask("ısınma");
        var clock = Stopwatch.StartNew();
        var masked = masker.Mask(text);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"{clock.Elapsed.TotalSeconds:0.0} sn sürdü");
        Assert.DoesNotContain("Ayşe", masked);
        Assert.DoesNotContain("oturum1", masked);
    }

    [Fact]
    public void Odd_input_does_not_throw()
    {
        var pieces = new[] { "<", ">", "\"", "\\", ":", "=", "name", "password", "[", "]", "@", "%40", "5321234567", "+", "(", ")", " ", "&lt;", "<![CDATA[", "]]>", "\n", "ğ", "1", ".", "key", "value" };
        var random = new Random(42);
        for (int n = 0; n < 3_000; n++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => pieces[random.Next(pieces.Length)]));
            new Masker().Mask(text);
        }
    }
}
