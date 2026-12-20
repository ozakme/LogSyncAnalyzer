using System.Diagnostics;
using LogSync.Analysis.Formatting;

namespace LogSync.Storage.Tests;

public sealed class PayloadFormatterTests
{
    [Fact]
    public void Json_is_indented_and_turkish_is_not_escaped()
    {
        var r = PayloadFormatter.FormatDetailed("{\"ad\":\"Işıl Şahin\",\"n\":[1,2.5,true,null],\"o\":{\"k\":\"\\u0131\"}}");

        Assert.True(r.IsFormatted);
        Assert.Equal(PayloadKind.Json, r.Kind);
        Assert.Equal(
            "{\n  \"ad\": \"Işıl Şahin\",\n  \"n\": [\n    1,\n    2.5,\n    true,\n    null\n  ],\n  \"o\": {\n    \"k\": \"ı\"\n  }\n}",
            r.Text);
    }

    [Fact]
    public void Soap_envelope_is_indented_and_declaration_kept()
    {
        const string soap = "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
                            "<s:Body><GetCustomer xmlns=\"urn:x\"><Id>42</Id><Name>Çağrı</Name></GetCustomer></s:Body></s:Envelope>";

        var r = PayloadFormatter.FormatDetailed(soap);

        Assert.True(r.IsFormatted);
        Assert.Equal(PayloadKind.Xml, r.Kind);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<s:Envelope", r.Text);
        Assert.Contains("\n  <s:Body>\n    <GetCustomer xmlns=\"urn:x\">\n      <Id>42</Id>\n      <Name>Çağrı</Name>", r.Text);
        Assert.DoesNotContain("utf-16", r.Text);
    }

    [Fact]
    public void Multiple_root_elements_are_formatted_as_fragment()
    {
        var r = PayloadFormatter.FormatDetailed("<a><b/></a><c>1</c>");
        Assert.True(r.IsFormatted);
        Assert.Equal("<a>\n  <b />\n</a>\n<c>1</c>", r.Text);
    }

    [Fact]
    public void Fully_escaped_xml_is_decoded_and_formatted()
    {
        var r = PayloadFormatter.FormatDetailed("&lt;Req&gt;&lt;Id&gt;5&lt;/Id&gt;&lt;/Req&gt;");
        Assert.True(r.IsFormatted);
        Assert.Equal(PayloadKind.Xml, r.Kind);
        Assert.Equal("<Req>\n  <Id>5</Id>\n</Req>", r.Text);
    }

    [Fact]
    public void Escaped_xml_inside_element_is_expanded()
    {
        const string db = "<DATA_RECORD><ID>7</ID><REQUEST>&lt;soap:Envelope xmlns:soap=\"urn:s\"&gt;&lt;soap:Body&gt;&lt;Ping&gt;x&lt;/Ping&gt;&lt;/soap:Body&gt;&lt;/soap:Envelope&gt;</REQUEST></DATA_RECORD>";

        var r = PayloadFormatter.FormatDetailed(db);

        Assert.True(r.IsFormatted);
        Assert.Contains("<REQUEST>\n    <soap:Envelope xmlns:soap=\"urn:s\">\n      <soap:Body>\n        <Ping>x</Ping>", r.Text);
    }

    [Fact]
    public void Embedded_xml_expansion_can_be_disabled()
    {
        const string db = "<R><Q>&lt;a&gt;1&lt;/a&gt;</Q></R>";
        var r = PayloadFormatter.FormatDetailed(db, new PayloadFormatOptions { ExpandEmbeddedXml = false });
        Assert.Contains("<Q>&lt;a&gt;1&lt;/a&gt;</Q>", r.Text);
    }

    [Fact]
    public void Cdata_with_xml_is_expanded_and_text_with_lt_is_left_alone()
    {
        var r = PayloadFormatter.FormatDetailed("<R><Q><![CDATA[<a><b>1</b></a>]]></Q><T>1 &lt; 2</T></R>");
        Assert.Contains("<Q>\n    <a>\n      <b>1</b>\n    </a>\n  </Q>", r.Text);
        Assert.Contains("<T>1 &lt; 2</T>", r.Text);
    }

    [Fact]
    public void Header_block_before_payload_is_kept()
    {
        const string body = "ID: 1001\nOPERATION: GetCustomer\nCDATE = 2024-01-01 10:00:00\nREQUEST:\n<Req><Id>1</Id></Req>";

        var r = PayloadFormatter.FormatDetailed(body);

        Assert.True(r.IsFormatted);
        Assert.Equal(PayloadKind.Xml, r.Kind);
        Assert.Equal("ID: 1001\nOPERATION: GetCustomer\nCDATE = 2024-01-01 10:00:00\nREQUEST:\n<Req>\n  <Id>1</Id>\n</Req>", r.Text);
        Assert.Equal("ID: 1001\nOPERATION: GetCustomer\nCDATE = 2024-01-01 10:00:00\nREQUEST:\n".Length, r.HeaderLength);
    }

    [Fact]
    public void Header_with_payload_on_same_line()
    {
        var r = PayloadFormatter.FormatDetailed("Kanal: MOBIL\nRESPONSE: {\"ok\":true}");
        Assert.True(r.IsFormatted);
        Assert.Equal("Kanal: MOBIL\nRESPONSE:\n{\n  \"ok\": true\n}", r.Text);
    }

    [Theory]
    [InlineData("{\"a\":1")]
    [InlineData("<a><b></a>")]
    [InlineData("[1,2,,]")]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><x>&e;</x>")]
    [InlineData("<<<<>>>>")]
    [InlineData("&lt;broken")]
    [InlineData("2024-01-01 INFO düz metin satırı\n   at Foo.Bar()")]
    public void Invalid_or_plain_input_is_returned_unchanged(string input)
    {
        var r = PayloadFormatter.FormatDetailed(input);
        Assert.False(r.IsFormatted);
        Assert.Equal(input, r.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_input(string? input)
    {
        var r = PayloadFormatter.FormatDetailed(input);
        Assert.Equal(PayloadKind.Empty, r.Kind);
        Assert.Equal(input ?? string.Empty, r.Text);
        Assert.Equal(input ?? string.Empty, PayloadFormatter.Format(input));
    }

    [Fact]
    public void Huge_payload_is_returned_raw_quickly()
    {
        string huge = "{\"data\":\"" + new string('x', 10 * 1024 * 1024) + "\"}";
        var sw = Stopwatch.StartNew();

        var r = PayloadFormatter.FormatDetailed(huge);
        var spans = PayloadFormatter.TokenizeForHighlight(huge);

        Assert.False(r.IsFormatted);
        Assert.Same(huge, r.Text);
        Assert.Equal(PayloadKind.Json, r.Kind);
        Assert.Single(spans);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Deeply_nested_input_does_not_throw()
    {
        string deepJson = new string('[', 5000) + new string(']', 5000);
        string deepXml = string.Concat(Enumerable.Repeat("<a>", 5000)) + string.Concat(Enumerable.Repeat("</a>", 5000));

        Assert.False(PayloadFormatter.FormatDetailed(deepJson).IsFormatted);
        _ = PayloadFormatter.FormatDetailed(deepXml);
        _ = PayloadFormatter.TokenizeForHighlight(deepJson);
        _ = PayloadFormatter.TokenizeForHighlight(deepXml);
    }

    [Theory]
    [InlineData("{\"a\":1}", PayloadKind.Json)]
    [InlineData("  [1]", PayloadKind.Json)]
    [InlineData("<a/>", PayloadKind.Xml)]
    [InlineData("&lt;a/&gt;", PayloadKind.Xml)]
    [InlineData("KEY: v\n<a/>", PayloadKind.Xml)]
    [InlineData("merhaba", PayloadKind.Text)]
    [InlineData("", PayloadKind.Empty)]
    public void Detect_kind(string input, PayloadKind expected) => Assert.Equal(expected, PayloadFormatter.Detect(input));
}

public sealed class HighlightTokenizerTests
{
    private static List<(string Text, HighlightKind Kind)> Lex(string text, PayloadKind? kind = null)
    {
        var spans = PayloadFormatter.TokenizeForHighlight(text, kind);
        AssertCoversText(text, spans);
        return spans.Select(s => (s.GetText(text), s.Kind)).ToList();
    }

    private static void AssertCoversText(string text, IReadOnlyList<HighlightSpan> spans)
    {
        int pos = 0;
        foreach (var s in spans)
        {
            Assert.Equal(pos, s.Start);
            Assert.True(s.Length > 0);
            pos += s.Length;
        }
        Assert.Equal(text.Length, pos);
    }

    [Fact]
    public void Json_tokens()
    {
        var t = Lex("{\"id\": 12, \"ad\": \"Şule\", \"ok\": true, \"x\": null, \"n\": -1.5e3}");

        Assert.Contains(("\"id\"", HighlightKind.Key), t);
        Assert.Contains(("12", HighlightKind.Number), t);
        Assert.Contains(("\"Şule\"", HighlightKind.String), t);
        Assert.Contains(("true", HighlightKind.Keyword), t);
        Assert.Contains(("null", HighlightKind.Keyword), t);
        Assert.Contains(("-1.5e3", HighlightKind.Number), t);
        Assert.Equal(("{", HighlightKind.Punctuation), t[0]);
    }

    [Fact]
    public void Json_string_with_escaped_quote()
    {
        var t = Lex("{\"a\":\"x\\\"y\"}");
        Assert.Contains(("\"x\\\"y\"", HighlightKind.String), t);
    }

    [Fact]
    public void Xml_tokens()
    {
        var t = Lex("<?xml version=\"1.0\"?><s:Env a='1' b=\"2\"><!-- not --><x>metin</x><![CDATA[c]]><y/></s:Env>");

        Assert.Contains(("s:Env", HighlightKind.Tag), t);
        Assert.Contains(("xml", HighlightKind.Tag), t);
        Assert.Contains(("a", HighlightKind.Attribute), t);
        Assert.Contains(("'1'", HighlightKind.String), t);
        Assert.Contains(("\"2\"", HighlightKind.String), t);
        Assert.Contains(("<!-- not -->", HighlightKind.Comment), t);
        Assert.Contains(("metin", HighlightKind.Text), t);
        // Komşu aynı türdeki parçalar birleşir: "</x>" sonundaki ">" ile "<![CDATA[" tek noktalama parçasıdır.
        Assert.Contains(("><![CDATA[", HighlightKind.Punctuation), t);
        Assert.Contains(("c", HighlightKind.Text), t);
        Assert.Contains(("/></", HighlightKind.Punctuation), t);
    }

    [Fact]
    public void Header_block_then_payload()
    {
        var t = Lex("ID: 5\nREQUEST:\n{\"a\":1}");
        Assert.Equal(("ID", HighlightKind.Key), t[0]);
        Assert.Equal((":", HighlightKind.Punctuation), t[1]);
        Assert.Contains(("REQUEST", HighlightKind.Key), t);
        Assert.Contains(("\"a\"", HighlightKind.Key), t);
        Assert.Contains(("1", HighlightKind.Number), t);
    }

    [Theory]
    [InlineData("<a b=\"unterminated")]
    [InlineData("<a <b> c")]
    [InlineData("{\"a\":\"no end")]
    [InlineData("<!-- never closed")]
    [InlineData("<![CDATA[ open")]
    [InlineData("a < b > c")]
    [InlineData("<")]
    [InlineData("{")]
    [InlineData("düz metin")]
    public void Malformed_input_still_covers_text(string text)
    {
        var spans = PayloadFormatter.TokenizeForHighlight(text);
        AssertCoversText(text, spans);
    }

    [Fact]
    public void Formatted_output_roundtrips_through_tokenizer()
    {
        string formatted = PayloadFormatter.Format("<R><Id>1</Id><N a=\"b\">x</N></R>");
        var spans = PayloadFormatter.TokenizeForHighlight(formatted);
        AssertCoversText(formatted, spans);
        Assert.Equal(formatted, string.Concat(spans.Select(s => s.GetText(formatted))));
    }

    [Fact]
    public void Empty_text_returns_no_spans() => Assert.Empty(PayloadFormatter.TokenizeForHighlight(""));
}
