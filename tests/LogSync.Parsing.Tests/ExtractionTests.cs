using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Tests.Fixtures;

namespace LogSync.Parsing.Tests;

public class ExtractionTests
{
    [Fact]
    public void Tckn_with_valid_checksum_is_extracted()
    {
        var ids = IdentifierExtractor.Extract($"<Tckn>{Samples.FakeTckn}</Tckn>");
        Assert.Equal([Samples.FakeTckn], ids[IdentifierKeys.Tckn]);
    }

    [Theory]
    [InlineData("10000000147")]
    [InlineData("10000000156")]
    [InlineData("01000000146")]
    [InlineData("110000000146")]
    public void Tckn_with_invalid_checksum_or_shape_is_ignored(string value)
    {
        var ids = IdentifierExtractor.Extract($"no: {value} ");
        Assert.False(ids.ContainsKey(IdentifierKeys.Tckn));
    }

    [Fact]
    public void All_gsm_prefixes_normalise_to_ten_digits()
    {
        var text = $"a {Samples.FakeGsm} b 0{Samples.FakeGsm} c 90{Samples.FakeGsm} d +90{Samples.FakeGsm} e \"msisdn\":\"905550000001\"";
        var gsm = IdentifierExtractor.Extract(text)[IdentifierKeys.Gsm];
        Assert.Equal([Samples.FakeGsm, "5550000001"], gsm);
    }

    [Theory]
    [InlineData("15550000000")]
    [InlineData("55500000001")]
    [InlineData("0905550000000")]
    public void Gsm_inside_longer_digit_run_is_ignored(string value)
    {
        Assert.False(IdentifierExtractor.Extract(value).ContainsKey(IdentifierKeys.Gsm));
    }

    [Theory]
    [InlineData("{\"ReturnCode\" : 1031, \"TransactionId\" : null}")]
    [InlineData("kod 1 transactionId=NULL")]
    [InlineData("kod 1 transactionId: undefined")]
    public void Null_text_is_not_an_identifier(string text)
        => Assert.False(IdentifierExtractor.Extract(text).ContainsKey(IdentifierKeys.TransactionId));

    [Fact]
    public void Guid_is_normalised_and_zero_guid_skipped()
    {
        var text = "{ABCDEF01-2345-6789-ABCD-EF0123456789} abcdef01-2345-6789-abcd-ef0123456789 00000000-0000-0000-0000-000000000000";
        Assert.Equal(["abcdef01-2345-6789-abcd-ef0123456789"], IdentifierExtractor.Extract(text)[IdentifierKeys.Guid]);
    }

    [Fact]
    public void Identifier_at_end_of_long_text_is_found()
    {
        var text = new string('x', 50_000) + " " + Samples.FakeTckn;
        Assert.True(IdentifierExtractor.Extract(text).ContainsKey(IdentifierKeys.Tckn));
    }

    [Fact]
    public void Xdsl_and_transaction_id_are_extracted()
    {
        var ids = IdentifierExtractor.Extract("xDSL_1234567890 and \"transactionId\": \"TX-0001\"");
        Assert.Equal(["1234567890"], ids[IdentifierKeys.Xdsl]);
        Assert.Equal(["TX-0001"], ids[IdentifierKeys.TransactionId]);
    }

    [Theory]
    [InlineData("{\"code\":\"fail\"}", "fail")]
    [InlineData("<ns:StatusCode>500</ns:StatusCode>", "500")]
    [InlineData("at java.net.ConnectException: refused", "ConnectException")]
    [InlineData("{\"code\":null,\"status\":\"OK\"}", "OK")]
    [InlineData("plain text", null)]
    public void Status_code_extraction(string payload, string? expected)
        => Assert.Equal(expected, StatusCodeExtractor.Extract(payload));

    [Theory]
    [InlineData("500", LogLevel.Error)]
    [InlineData("404", LogLevel.Warning)]
    [InlineData("200", LogLevel.Info)]
    [InlineData("fail", LogLevel.Error)]
    public void Level_from_status(string status, LogLevel expected)
        => Assert.Equal(expected, LevelDetector.FromStatus(status, null));

    [Fact]
    public void Timestamps_keep_source_offset_and_unparseable_is_null()
    {
        Assert.Equal(TimeSpan.Zero, TimestampParser.Parse("2026-02-26T06:48:45.9838869Z")!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(3), TimestampParser.Parse("2026-02-26T09:48:45.98+03:00")!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, TimestampParser.Parse("2026-02-25 11:02:08 +0000")!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(3), TimestampParser.Parse("Sun Mar 01 20:24:53 GMT+03:00 2026")!.Value.Offset);
        var wl = TimestampParser.Parse("Feb 19, 2026 2:08:58,083 PM EET")!.Value;
        Assert.Equal(new DateTime(2026, 2, 19, 14, 8, 58, 83), wl.DateTime);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(wl.DateTime), wl.Offset); // EET etiketi yerel saattir
        Assert.Equal(wl.DateTime.Date, TimestampParser.Parse("2026-02-19 14:08:58.083 EET")!.Value.Date);
        var local = TimestampParser.Parse("2026-03-03 22:35:12,123")!.Value;
        Assert.Equal(new DateTime(2026, 3, 3, 22, 35, 12, 123), local.DateTime);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(local.DateTime), local.Offset);
        Assert.Equal(new DateTime(2026, 3, 3), TimestampParser.Parse("2026-03-03")!.Value.DateTime);
        Assert.Null(TimestampParser.Parse("not a date"));
        Assert.Null(TimestampParser.Parse("1.5"));
        Assert.Null(TimestampParser.Parse("null"));
    }
}
