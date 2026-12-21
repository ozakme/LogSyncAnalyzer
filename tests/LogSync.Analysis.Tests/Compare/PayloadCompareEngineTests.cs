using LogSync.Analysis.Compare;

namespace LogSync.Analysis.Tests.Compare;

public class PayloadCompareEngineTests
{
    private static PayloadDiffRow Row(PayloadCompareResult r, string path) => r.Rows.Single(x => x.Path == path);

    [Fact]
    public void Json_FlattensAndClassifiesPaths()
    {
        const string left = """{"customer":{"tckn":"10000000146","name":"Test"},"items":[1,2],"flag":true}""";
        const string right = """{"customer":{"tckn":"10000000146","name":"Deneme","segment":"B2C"},"items":[1],"flag":true}""";

        var r = PayloadCompareEngine.Compare(left, right);

        Assert.Equal(PayloadCompareMode.Structured, r.Mode);
        Assert.Equal(PayloadFormat.Json, r.LeftFormat);
        Assert.Equal(PayloadDiffStatus.Equal, Row(r, "$.customer.tckn").Status);
        Assert.Equal(PayloadDiffStatus.Changed, Row(r, "$.customer.name").Status);
        Assert.Equal("Deneme", Row(r, "$.customer.name").Right);
        Assert.Equal(PayloadDiffStatus.OnlyRight, Row(r, "$.customer.segment").Status);
        Assert.Equal(PayloadDiffStatus.OnlyLeft, Row(r, "$.items[1]").Status);
        Assert.Equal(PayloadDiffStatus.Equal, Row(r, "$.flag").Status);
        Assert.Equal((3, 1, 1, 1), (r.EqualCount, r.ChangedCount, r.OnlyLeftCount, r.OnlyRightCount));
        Assert.False(r.AreEqual);
    }

    [Fact]
    public void Json_PropertyOrderDoesNotMatter()
    {
        var r = PayloadCompareEngine.Compare("""{"a":1,"b":{"c":"x"}}""", """{"b":{"c":"x"},"a":1}""");

        Assert.True(r.AreEqual);
    }

    [Fact]
    public void OnlyRightRows_AreInsertedNextToTheirNeighbour()
    {
        var r = PayloadCompareEngine.Compare("""{"a":1,"c":3}""", """{"a":1,"b":2,"c":3}""");

        Assert.Equal(new[] { "$.a", "$.b", "$.c" }, r.Rows.Select(x => x.Path));
    }

    [Fact]
    public void Xml_IgnoresNamespacePrefixesAndDeclarations()
    {
        const string left = """
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body>
              <ns1:InquireCustomerResponseMessage xmlns:ns1="urn:a"><Status code="0">OK</Status><Phone>5000000001</Phone></ns1:InquireCustomerResponseMessage>
            </s:Body></s:Envelope>
            """;
        const string right = """
            <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/"><soap:Body>
              <x:InquireCustomerResponseMessage xmlns:x="urn:b"><Status code="1">FAIL</Status><Phone>5000000001</Phone><Phone>5000000002</Phone></x:InquireCustomerResponseMessage>
            </soap:Body></soap:Envelope>
            """;

        var r = PayloadCompareEngine.Compare(left, right);

        Assert.Equal(PayloadFormat.Xml, r.LeftFormat);
        const string root = "/Envelope[1]/Body[1]/InquireCustomerResponseMessage[1]";
        Assert.Equal(PayloadDiffStatus.Changed, Row(r, root + "/Status[1]/@code").Status);
        Assert.Equal(PayloadDiffStatus.Changed, Row(r, root + "/Status[1]").Status);
        Assert.Equal(PayloadDiffStatus.Equal, Row(r, root + "/Phone[1]").Status);
        Assert.Equal(PayloadDiffStatus.OnlyRight, Row(r, root + "/Phone[2]").Status);
        Assert.DoesNotContain(r.Rows, x => x.Path.Contains("@s") || x.Path.Contains("@soap") || x.Path.Contains("@ns1"));
    }

    [Fact]
    public void XmlAfterHeaderBlock_IsExtracted()
    {
        const string left = "ID: 42\nSERVICE: InquireCustomer\nREQUEST:\n<Req><Tckn>10000000146</Tckn><Channel>WEB</Channel></Req>";
        const string right = "ID: 43\nSERVICE: InquireCustomer\nREQUEST:\n<Req><Tckn>10000000146</Tckn><Channel>MOBILE</Channel></Req>";

        var r = PayloadCompareEngine.Compare(left, right);

        Assert.Equal(PayloadCompareMode.Structured, r.Mode);
        Assert.StartsWith("<Req>", r.LeftPayload);
        Assert.Equal(PayloadDiffStatus.Changed, Row(r, "/Req[1]/Channel[1]").Status);
        Assert.Equal(PayloadDiffStatus.Equal, Row(r, "/Req[1]/Tckn[1]").Status);
    }

    [Fact]
    public void JsonAfterHttpPrefix_IsExtracted_SkippingBracketNoise()
    {
        const string left = "[INFO] --> POST /api/orders {\"id\":1,\"state\":\"NEW\"} (12-byte body)";
        const string right = "[INFO] --> POST /api/orders {\"id\":1,\"state\":\"DONE\"}";

        var r = PayloadCompareEngine.Compare(left, right);

        Assert.Equal(PayloadFormat.Json, r.LeftFormat);
        Assert.Equal(PayloadDiffStatus.Changed, Row(r, "$.state").Status);
    }

    [Fact]
    public void MixedFormats_FallBackToTextDiff()
    {
        var r = PayloadCompareEngine.Compare("""{"a":1}""", "<a>1</a>");

        Assert.Equal(PayloadCompareMode.Text, r.Mode);
        Assert.Equal(PayloadFormat.Json, r.LeftFormat);
        Assert.Equal(PayloadFormat.Xml, r.RightFormat);
    }

    [Fact]
    public void InvalidXml_FallsBackToText()
    {
        var r = PayloadCompareEngine.Compare("<a><b></a>", "<a><b></b></a>");

        Assert.Equal(PayloadCompareMode.Text, r.Mode);
        Assert.Equal(PayloadFormat.Text, r.LeftFormat);
    }

    [Fact]
    public void PlainText_LineDiff()
    {
        const string left = "line1\nline2\nline3\nline4";
        const string right = "line1\nline2 changed\nline3\nline3b\nline4";

        var r = PayloadCompareEngine.Compare(left, right);

        Assert.Equal(PayloadCompareMode.Text, r.Mode);
        Assert.Equal(
            new[] { PayloadDiffStatus.Equal, PayloadDiffStatus.Changed, PayloadDiffStatus.Equal, PayloadDiffStatus.OnlyRight, PayloadDiffStatus.Equal },
            r.Rows.Select(x => x.Status));
        var changed = r.Rows[1];
        Assert.Equal(("line2", "line2 changed", 2, 2), (changed.Left, changed.Right, changed.LeftLine, changed.RightLine));
        Assert.Equal("-:4", r.Rows[3].Path);
    }

    [Fact]
    public void PlainText_IgnoreLineWhitespace()
    {
        var strict = PayloadCompareEngine.Compare("a\r\n  b", "a\nb  ");
        var loose = PayloadCompareEngine.Compare("a\r\n  b", "a\nb  ", new PayloadCompareOptions { IgnoreLineWhitespace = true });

        Assert.False(strict.AreEqual);
        Assert.True(loose.AreEqual);
    }

    [Fact]
    public void PlainText_EditLimit_GivesApproximateBlockDiff()
    {
        var left = string.Join('\n', Enumerable.Range(0, 300).Select(i => "L" + i));
        var right = string.Join('\n', Enumerable.Range(0, 300).Select(i => "R" + i));

        var r = PayloadCompareEngine.Compare(left, right, new PayloadCompareOptions { MaxEditDistance = 50 });

        Assert.True(r.Approximate);
        Assert.Equal(300, r.ChangedCount);
    }

    [Fact]
    public void EmptyInputs_AreEqual()
    {
        var r = PayloadCompareEngine.Compare(null, "");

        Assert.True(r.AreEqual);
        Assert.Empty(r.Rows);
    }

    [Theory]
    [InlineData("a,b,c,d,e,f", "a,c,d,x,f,g")]
    [InlineData("", "a,b")]
    [InlineData("a,b", "")]
    [InlineData("a,b,a,b,a", "b,a,b,a,b")]
    [InlineData("x,y,z", "x,y,z")]
    public void LineDiff_ReconstructsBothSides(string l, string r)
    {
        var left = l.Length == 0 ? Array.Empty<string>() : l.Split(',');
        var right = r.Length == 0 ? Array.Empty<string>() : r.Split(',');

        var ops = LineDiff.Compute(left, right, 1000, StringComparer.Ordinal, out bool approx);

        Assert.False(approx);
        Assert.Equal(left, ops.Where(o => o.Kind != LineOpKind.Insert).Select(o => left[o.LeftIndex]));
        Assert.Equal(right, ops.Where(o => o.Kind != LineOpKind.Delete).Select(o => right[o.RightIndex]));
        Assert.All(ops.Where(o => o.Kind == LineOpKind.Equal), o => Assert.Equal(left[o.LeftIndex], right[o.RightIndex]));
    }

    [Fact]
    public void LineDiff_IsMinimal()
    {
        var left = "a,b,c,a,b,b,a".Split(',');
        var right = "c,b,a,b,a,c".Split(',');

        var ops = LineDiff.Compute(left, right, 1000, StringComparer.Ordinal, out _);

        // Myers makalesindeki örnek: en kısa düzenleme betiği 5 adımdır.
        Assert.Equal(5, ops.Count(o => o.Kind != LineOpKind.Equal));
    }
}
