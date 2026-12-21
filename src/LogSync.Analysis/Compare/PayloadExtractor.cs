using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace LogSync.Analysis.Compare;

public sealed record ExtractedPayload(PayloadFormat Format, string Content, JsonDocument? Json, XDocument? Xml) : IDisposable
{
    public void Dispose() => Json?.Dispose();
}

/// <summary>
/// Gövdedeki JSON/XML yükünü bulur. Önünde başlık bloğu (DB export, svclog, HTTP başlıkları)
/// olabilir: ilk <c>{</c>, <c>[</c> ya da <c>&lt;harf</c> adayından başlayarak ayrıştırmayı dener.
/// </summary>
public static class PayloadExtractor
{
    private const int MaxCandidates = 32;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null
    };

    public static ExtractedPayload Extract(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return new ExtractedPayload(PayloadFormat.Text, content ?? string.Empty, null, null);

        int attempts = 0;
        for (int i = 0; i < content.Length && attempts < MaxCandidates; i++)
        {
            char c = content[i];
            if (c is '{' or '[')
            {
                attempts++;
                var candidate = BalancedJson(content, i);
                if (candidate is not null && TryParseJson(candidate, out var json))
                    return new ExtractedPayload(PayloadFormat.Json, candidate, json, null);
            }
            else if (c == '<' && i + 1 < content.Length && (char.IsLetter(content[i + 1]) || content[i + 1] is '?' or '_'))
            {
                attempts++;
                int last = content.LastIndexOf('>');
                if (last <= i) continue;
                var candidate = content[i..(last + 1)];
                if (TryParseXml(candidate, out var xml))
                    return new ExtractedPayload(PayloadFormat.Xml, candidate, null, xml);
            }
        }

        return new ExtractedPayload(PayloadFormat.Text, content, null, null);
    }

    private static string? BalancedJson(string text, int start)
    {
        char open = text[start];
        char close = open == '{' ? '}' : ']';
        bool inString = false, escaped = false;
        int depth = 0;

        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == open) depth++;
            else if (c == close && --depth == 0) return text[start..(i + 1)];
        }
        return null;
    }

    private static bool TryParseJson(string candidate, out JsonDocument? doc)
    {
        try
        {
            doc = JsonDocument.Parse(candidate, JsonOptions);
            return true;
        }
        catch (JsonException)
        {
            doc = null;
            return false;
        }
    }

    private static bool TryParseXml(string candidate, out XDocument? doc)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(candidate), XmlSettings);
            doc = XDocument.Load(reader, LoadOptions.None);
            return doc.Root is not null;
        }
        catch (XmlException)
        {
            doc = null;
            return false;
        }
    }
}
