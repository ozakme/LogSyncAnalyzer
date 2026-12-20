using System.Text;
using LogSync.Core.Models;
using LogSync.Parsing.Tests.Fixtures;
using static LogSync.Parsing.Tests.TestHelpers;

namespace LogSync.Parsing.Tests;

public class ParserRegistryTests
{
    public static TheoryData<string, string, string> Cases => new()
    {
        { Samples.SvcInterleaved, "x.svclog", "SvcLog" },
        { Samples.SvcInterleaved, "x.xml", "SvcLog" },
        { Samples.DbXml, "export.xml", "DbXml" },
        { Samples.GenericXml, "events.xml", "GenericXml" },
        { Samples.JsonArray, "a.json", "Json" },
        { Samples.Ndjson, "b.log", "Json" },
        { Samples.Charles, "charles.txt", "Charles" },
        { Samples.ApiTest, "api.txt", "ApiTest" },
        { Samples.OkHttp, "log.txt", "OkHttp" },
        { Samples.LogcatThreadtime, "androlog.txt", "Logcat" },
        { Samples.LogcatJson, "device.log", "Logcat" },
        { Samples.LogcatBrief, "brief.txt", "Logcat" },
        { Samples.LogcatLong, "long.txt", "Logcat" },
        { Samples.WebLogicBracket, "mts.txt", "WebLogic" },
        { Samples.WebLogicLog4j, "server.txt", "WebLogic" },
        { Samples.GenericText, "app.log", "GenericText" },
        { "rastgele düz metin\nbaşka satır", "notes.txt", "GenericText" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Selects_parser_by_content(string content, string fileName, string expected)
    {
        var parser = ParserRegistry.Default.Select(Probe(content, @"C:\mem\" + fileName));
        Assert.Equal(expected, parser.Name);
    }

    [Fact]
    public void Detection_uses_only_the_probe_head()
    {
        // Charles işareti 64 KB'tan sonra: probe görmediği için seçilmemeli.
        var content = new string('x', 70_000) + "\n/* Export Start */\n";
        var probe = Probe(content[..EncodingDetector.SampleSize]);
        Assert.Equal("GenericText", ParserRegistry.Default.Select(probe).Name);
    }
}

public class FileLoaderTests
{
    [Fact]
    public void Open_detects_encoding_and_parser_and_completes_entries()
    {
        var w1254 = EncodingDetector.Turkish;
        using var file = new TempFile("2026-01-05 10:00:00 INFO Müşteri girişi\n2026-01-05 10:00:01 ERROR ödeme\n\n   \n", ".log", w1254);
        var loader = new FileLoader();
        var parsed = loader.Open(file.Path);
        Assert.Equal("GenericText", parsed.ParserName);
        Assert.Equal(1254, parsed.Encoding.CodePage);

        var entries = parsed.Entries().ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal("Müşteri girişi", entries[0].Summary);
        Assert.All(entries, e => Assert.Equal(Path.GetFullPath(file.Path), e.SourcePath));
        Assert.All(entries, e => Assert.Equal(e.Body.Length, e.BodyLength));
        Assert.Equal([0L, 1], entries.Select(e => e.Sequence));
        Assert.Equal(0, parsed.ErrorCount);
    }

    [Fact]
    public void File_still_being_written_can_be_read()
    {
        using var file = new TempFile("", ".log");
        using var writer = new FileStream(file.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        var bytes = Encoding.UTF8.GetBytes("2026-01-05 10:00:00 INFO bir\n");
        writer.Write(bytes);
        writer.Flush();

        var parsed = new FileLoader().Open(file.Path);
        Assert.Single(parsed.Entries());
    }

    [Fact]
    public void Diagnostics_are_available_after_enumeration_and_progress_reaches_one()
    {
        using var file = new TempFile(Samples.Ndjson, ".json");
        var parsed = new FileLoader().Open(file.Path);
        var reports = new List<double>();
        var progress = new SyncProgress(reports.Add);
        var entries = parsed.Entries(progress).ToList();
        Assert.Equal(4, entries.Count);
        Assert.Equal(1, parsed.Diagnostics.MalformedRecords);
        Assert.Equal(1.0, reports[^1]);
        Assert.All(reports.Zip(reports.Skip(1)), p => Assert.True(p.Second - p.First >= 0.005));
    }

    [Fact]
    public void Summary_fallback_uses_first_body_line()
    {
        using var file = new TempFile("[{\"x\":1}]", ".json");
        var e = new FileLoader().Open(file.Path).Entries().Single();
        Assert.False(string.IsNullOrEmpty(e.Summary));
        Assert.True(e.Summary.Length <= 160);
    }

    [Fact]
    public void Summary_is_single_line_and_at_most_160_chars()
    {
        using var file = new TempFile("2026-01-05 10:00:00 INFO " + new string('z', 500) + "\n", ".log");
        var e = new FileLoader().Open(file.Path).Entries().Single();
        Assert.Equal(160, e.Summary.Length);
    }

    private sealed class SyncProgress(Action<double> onReport) : IProgress<double>
    {
        public void Report(double value) => onReport(value);
    }
}
