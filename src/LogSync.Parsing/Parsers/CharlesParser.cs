using System.Text;
using System.Text.RegularExpressions;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// Charles/Proxyman metin export'u: "/* Export Start */" … her "URL:" bloğu bir istek+cevap.
/// Blok, üst bilgi + "---------- Request ----------" + "---------- Response ----------" bölümlerine
/// ayrılır ve Request/Response kayıtlarına bölünür; ikisi aynı RecordKey'i taşır.
/// </summary>
public sealed partial class CharlesParser : LogParserBase
{
    [GeneratedRegex(@"^\s*/\*\s*Export Start\s*\*/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex ExportStartRegex();

    [GeneratedRegex(@"^\s*/\*\s*Export End\s*\*/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex ExportEndRegex();

    [GeneratedRegex(@"^\s*-{3,}\s*(Request|Response)\s*-{3,}\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex SectionRegex();

    [GeneratedRegex(@"^Response:\s*(\d{3})(?:\s+(.*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex ResponseLineRegex();

    [GeneratedRegex(@"^Duration:\s*(\d+)\s*ms", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex DurationRegex();

    public override string Name => "Charles";
    public override string Format => "charles";

    public override int Score(FileProbe probe)
    {
        var lines = ProbeLines.Lines(probe, 60);
        for (int i = 0; i < lines.Count; i++)
        {
            if (ExportStartRegex().IsMatch(lines[i])) return 95;
            if (IsBlockStart(lines[i], i + 1 < lines.Count ? lines[i + 1] : null)) return 90;
        }
        return 0;
    }

    private static bool IsBlockStart(string line, string? next)
        => line.StartsWith("URL:", StringComparison.OrdinalIgnoreCase) && line.Length > 5
           && next is not null && next.StartsWith("Method:", StringComparison.OrdinalIgnoreCase);

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var reader = new LineReader(stream, context.Encoding);
        string fileName = Path.GetFileName(context.SourcePath);
        List<string>? block = null;
        int blockNo = 0;
        long sequence = 0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if ((reader.LineNumber & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            bool boundary = ExportStartRegex().IsMatch(line) || ExportEndRegex().IsMatch(line);
            bool start = !boundary && IsBlockStart(line, reader.PeekLine());

            if ((boundary || start) && block is not null)
            {
                blockNo++;
                foreach (var e in BuildEntries(block, $"{fileName}#{blockNo}", context, diagnostics))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return e with { Sequence = sequence++ };
                }
                block = null;
                progress.Update();
            }

            if (boundary) continue;
            if (start) block = [line];
            else if (block is not null) block.Add(line);
            else if (line.Trim().Length > 0) diagnostics.AddSkipped();
        }

        if (block is not null)
        {
            blockNo++;
            foreach (var e in BuildEntries(block, $"{fileName}#{blockNo}", context, diagnostics))
                yield return e with { Sequence = sequence++ };
        }
        progress.Complete();
    }

    private IEnumerable<LogEntry> BuildEntries(List<string> lines, string recordKey, ParseContext context, ParseDiagnostics diagnostics)
    {
        var meta = new StringBuilder();
        var request = new StringBuilder();
        var response = new StringBuilder();
        StringBuilder current = meta;
        string? url = null, method = null, status = null, completion = null;
        DateTimeOffset? reqTime = null, respTime = null;
        long? durationMs = null;

        foreach (var line in lines)
        {
            var section = SectionRegex().Match(line);
            if (section.Success)
            {
                current = section.Groups[1].Value.Equals("Request", StringComparison.OrdinalIgnoreCase) ? request : response;
                continue;
            }
            if (current.Length > 0 || line.Trim().Length > 0) current.Append(line).Append('\n');
            if (!ReferenceEquals(current, meta)) continue;

            var t = line.Trim();
            if (url is null && t.StartsWith("URL:", StringComparison.OrdinalIgnoreCase)) url = t[4..].Trim();
            else if (method is null && t.StartsWith("Method:", StringComparison.OrdinalIgnoreCase)) method = t[7..].Trim().ToUpperInvariant();
            else if (t.StartsWith("Status:", StringComparison.OrdinalIgnoreCase)) completion = t[7..].Trim();
            else if (ResponseLineRegex().Match(t) is { Success: true } rm) status = rm.Groups[1].Value;
            else if (t.StartsWith("Request time:", StringComparison.OrdinalIgnoreCase)) reqTime = TimestampParser.Parse(t[13..]);
            else if (t.StartsWith("Response time:", StringComparison.OrdinalIgnoreCase)) respTime = TimestampParser.Parse(t[14..]);
            else if (DurationRegex().Match(t) is { Success: true } dm && long.TryParse(dm.Groups[1].Value, out var d)) durationMs = d;
        }

        string metaText = meta.ToString().TrimEnd();
        string reqBody = Join(metaText, request.ToString().TrimEnd());
        yield return HttpEntryBuilder.Build(LogDirection.Request, reqBody, Format, context, diagnostics, reqTime, method, url,
            null, null, recordKey: recordKey);

        bool failed = completion is not null && completion.StartsWith("Fail", StringComparison.OrdinalIgnoreCase);
        bool hasResponse = status is not null || respTime is not null || response.Length > 0 || failed;
        if (!hasResponse) yield break;

        respTime ??= reqTime is { } rt && durationMs is { } ms ? rt.AddMilliseconds(ms) : null;
        string respBody = Join(metaText, response.ToString().TrimEnd());
        yield return HttpEntryBuilder.Build(LogDirection.Response, respBody, Format, context, diagnostics, respTime, method, url,
            status ?? (failed ? "FAILED" : null), durationMs, recordKey: recordKey);
    }

    private static string Join(string meta, string section)
        => section.Length == 0 ? meta : string.Concat(meta, "\n\n", section);
}
