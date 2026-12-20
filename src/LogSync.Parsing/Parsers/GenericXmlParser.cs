using System.Text;
using System.Xml;
using System.Xml.Linq;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing.Extraction;
using LogSync.Parsing.Internal;

namespace LogSync.Parsing.Parsers;

/// <summary>
/// Diğer XML'ler için yedek parser: kökün her alt elemanı bir kayıt (akış halinde).
/// Kök SOAP zarfıysa ya da alt elemanı yoksa belge tek kayıttır.
/// </summary>
public sealed class GenericXmlParser : LogParserBase
{
    private static readonly string[] TimeNames =
        ["timestamp", "@timestamp", "time", "date", "datetime", "date_time", "log_date", "log_time", "event_time",
         "start_date", "startdate", "cdate", "ttarih", "created", "createdat", "systemtime"];

    private static readonly string[] LevelNames = ["level", "severity", "loglevel", "log_level", "priority"];
    private static readonly string[] MessageNames = ["message", "msg", "text", "description", "summary"];

    public override string Name => "GenericXml";
    public override string Format => "xml";

    public override int Score(FileProbe probe)
    {
        var head = probe.Head.AsSpan().TrimStart('\uFEFF').TrimStart();
        if (head.StartsWith("<")) return 30;
        return HasExtension(probe, ".xml") ? 20 : 0;
    }

    public override IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, ParseDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressReporter(stream, context.Progress);
        using var text = new StreamReader(stream, context.Encoding, true, LineReader.BufferSize, leaveOpen: true);
        using var xr = XmlReader.Create(text, XmlUtil.DocumentSettings);
        long sequence = 0;

        var root = Next(xr, diagnostics, isRoot: true);
        if (root.Element is null && root.RootName is null) yield break;

        if (root.Element is not null)
        {
            yield return Build(root.Element, context, diagnostics, sequence++);
            progress.Complete();
            yield break;
        }

        var rootText = new StringBuilder();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = Next(xr, diagnostics, isRoot: false, rootText);
            if (next.Element is null) break;
            progress.Update();
            yield return Build(next.Element, context, diagnostics, sequence++);
        }

        if (sequence == 0 && root.RootName is not null)
        {
            var single = new XElement(root.RootName, rootText.ToString());
            yield return Build(single, context, diagnostics, sequence++);
        }
        progress.Complete();
    }

    private readonly record struct NextResult(XElement? Element, string? RootName);

    /// <summary>
    /// isRoot: köke ilerler; kök Envelope ise tamamını eleman olarak döner, değilse yalnızca adını.
    /// Aksi halde kökün sıradaki alt elemanını döner.
    /// </summary>
    private static NextResult Next(XmlReader xr, ParseDiagnostics diagnostics, bool isRoot, StringBuilder? rootText = null)
    {
        try
        {
            if (isRoot)
            {
                if (xr.MoveToContent() != XmlNodeType.Element) return default;
                string name = xr.LocalName;
                if (name.Equals("Envelope", StringComparison.Ordinal) || xr.IsEmptyElement)
                    return new NextResult((XElement)XNode.ReadFrom(xr), name);
                xr.Read();
                return new NextResult(null, name);
            }

            while (!xr.EOF)
            {
                if (xr.NodeType == XmlNodeType.Element && xr.Depth == 1)
                    return new NextResult((XElement)XNode.ReadFrom(xr), null);
                if (xr.NodeType == XmlNodeType.EndElement && xr.Depth == 0) return default;
                if (xr.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && xr.Depth == 1) rootText?.Append(xr.Value);
                xr.Read();
            }
        }
        catch (XmlException ex)
        {
            diagnostics.AddMalformed($"XML okunamadı (satır {ex.LineNumber}, konum {ex.LinePosition}); kalanı atlandı.");
        }
        return default;
    }

    private LogEntry Build(XElement element, ParseContext context, ParseDiagnostics diagnostics, long sequence)
    {
        string body = element.ToString(SaveOptions.DisableFormatting);
        string? Value(string[] names)
        {
            foreach (var attr in element.Attributes())
                if (names.Contains(attr.Name.LocalName, StringComparer.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(attr.Value))
                    return attr.Value.Trim();
            foreach (var child in element.Elements())
                if (!child.HasElements && names.Contains(child.Name.LocalName, StringComparer.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(child.Value))
                    return child.Value.Trim();
            return null;
        }

        var levelName = Value(LevelNames);
        var level = LevelDetector.FromName(levelName);
        if (level == LogLevel.Unknown) level = LogLevel.Info;
        string? status = StatusCodeExtractor.Extract(body, diagnostics);
        level = LevelDetector.Max(level, LevelDetector.FromStatus(status, body, level));

        string summary = Value(MessageNames)
                         ?? (element.HasElements ? $"<{element.Name.LocalName}>" : $"<{element.Name.LocalName}> {element.Value}");

        return new LogEntry
        {
            SourcePath = context.SourcePath,
            Sequence = sequence,
            Timestamp = TimestampParser.Parse(Value(TimeNames)),
            Level = level,
            Format = Format,
            Summary = TextUtil.OneLine(summary),
            Body = body,
            BodyLength = body.Length,
            Operation = PayloadInspector.OperationOf(body) is { } op && op != element.Name.LocalName ? op : null,
            Tag = element.Name.LocalName,
            StatusCode = status,
            Identifiers = IdentifierExtractor.Extract(body, diagnostics),
        };
    }
}
