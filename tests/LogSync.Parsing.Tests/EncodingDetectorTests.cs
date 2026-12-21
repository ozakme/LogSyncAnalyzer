using System.Text;

namespace LogSync.Parsing.Tests;

public class EncodingDetectorTests
{
    private const string Turkish = "Müşteri girişi: ığüşöçİĞÜŞÖÇ";

    [Fact]
    public void Utf8_without_bom_is_detected()
    {
        var bytes = new UTF8Encoding(false).GetBytes(Turkish);
        var d = EncodingDetector.Detect(bytes, isCompleteFile: true);
        Assert.Equal(65001, d.Encoding.CodePage);
        Assert.False(d.HasBom);
    }

    [Fact]
    public void Utf8_bom_is_detected()
    {
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Turkish)).ToArray();
        var d = EncodingDetector.Detect(bytes);
        Assert.Equal(65001, d.Encoding.CodePage);
        Assert.Equal(3, d.PreambleLength);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Utf16_bom_is_detected(bool littleEndian)
    {
        var enc = new UnicodeEncoding(!littleEndian, true);
        var bytes = enc.GetPreamble().Concat(enc.GetBytes(Turkish)).ToArray();
        var d = EncodingDetector.Detect(bytes);
        Assert.Equal(littleEndian ? 1200 : 1201, d.Encoding.CodePage);
        Assert.Equal(2, d.PreambleLength);
    }

    [Fact]
    public void Utf16_without_bom_is_detected()
    {
        var bytes = Encoding.Unicode.GetBytes("04-16 20:36:51.220  1000  2000 I Tag: message text here");
        Assert.Equal(1200, EncodingDetector.Detect(bytes, true).Encoding.CodePage);
    }

    [Fact]
    public void Windows1254_turkish_text_is_detected_and_decoded()
    {
        var w1254 = EncodingDetector.Turkish;
        var bytes = w1254.GetBytes(Turkish);
        var d = EncodingDetector.Detect(bytes, isCompleteFile: true);
        Assert.Equal(1254, d.Encoding.CodePage);
        Assert.Equal(Turkish, d.Encoding.GetString(bytes));
    }

    [Fact]
    public void Multibyte_char_cut_at_sample_end_is_still_utf8()
    {
        var text = new string('a', EncodingDetector.SampleSize - 1) + "ş" + "sonrası";
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(65001, EncodingDetector.Detect(bytes).Encoding.CodePage);
    }

    [Fact]
    public void Invalid_byte_after_64k_is_not_inspected()
    {
        var bytes = Encoding.ASCII.GetBytes(new string('a', EncodingDetector.SampleSize + 10));
        bytes[^1] = 0xFE;
        Assert.Equal(65001, EncodingDetector.Detect(bytes).Encoding.CodePage);
    }
}
