using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace LogSync.Analysis.Formatting;

public enum PayloadKind { Empty, Text, Json, Xml }

public sealed record PayloadFormatOptions
{
    /// <summary>Bu uzunluktan (karakter) büyük gövdeler biçimlendirilmez, ham döner.</summary>
    public int MaxLength { get; init; } = 2_000_000;

    /// <summary>XML metin/CDATA düğümü içinde kaçışlı ya da düz XML varsa alt ağaç olarak açılır.</summary>
    public bool ExpandEmbeddedXml { get; init; } = true;

    /// <summary>Girinti boşluk sayısı.</summary>
    public int IndentSize { get; init; } = 2;
}

/// <param name="Text">Gösterilecek metin (biçimlenemediyse ham gövde).</param>
/// <param name="Kind">Yükün türü (biçimlenemese de tahmin edilen tür).</param>
/// <param name="IsFormatted">Pretty-print uygulandı mı.</param>
/// <param name="HeaderLength"><paramref name="Text"/> başındaki "kolon: değer" başlık bloğunun uzunluğu (yoksa 0).</param>
public sealed record FormattedPayload(string Text, PayloadKind Kind, bool IsFormatted, int HeaderLength);

/// <summary>
/// JSON/XML gövdelerini gösterim için girintiler. Ham gövde değişmez; sonuç yalnızca görüntülenir.
/// Desteklenenler: JSON, XML (SOAP zarfı, birden çok kökü olan parça, &lt;?xml?&gt; bildirimi),
/// tamamen kaçışlı XML (<c>&amp;lt;...&amp;gt;</c>), XML düğümü içinde kaçışlı XML,
/// başında "KOLON: değer" satırları olan DB çıktıları. Hiçbir durumda istisna fırlatmaz.
/// </summary>
public static class PayloadFormatter
{
    private const int MaxEmbeddedDepth = 3;
    private const int MaxEmbeddedExpansions = 1000;
    private const int MaxHeaderLines = 64;
    private const int MaxHeaderChars = 16_384;
    private const int MaxHeaderKeyLength = 64;

    private static readonly PayloadFormatOptions Defaults = new();

    public static string Format(string? payload, PayloadFormatOptions? options = null) =>
        FormatDetailed(payload, options).Text;

    public static FormattedPayload FormatDetailed(string? payload, PayloadFormatOptions? options = null)
    {
        options ??= Defaults;
        if (string.IsNullOrWhiteSpace(payload)) return new FormattedPayload(payload ?? string.Empty, PayloadKind.Empty, false, 0);

        try
        {
            int payloadStart = FindPayloadStart(payload);
            var kind = DetectAt(payload, payloadStart);
            if (payload.Length > options.MaxLength) return new FormattedPayload(payload, kind, false, 0);

            string body = payload[payloadStart..].Trim();
            string? formatted = kind switch
            {
                PayloadKind.Json => TryFormatJson(body, options),
                PayloadKind.Xml => TryFormatXml(body, options),
                _ => null,
            };
            if (formatted is null) return new FormattedPayload(payload, kind, false, 0);

            if (payloadStart == 0) return new FormattedPayload(formatted, kind, true, 0);

            string header = payload[..payloadStart].TrimEnd() + "\n";
            return new FormattedPayload(header + formatted, kind, true, header.Length);
        }
        catch (Exception)
        {
            return new FormattedPayload(payload, PayloadKind.Text, false, 0);
        }
    }

    /// <summary>Gövdenin türünü ucuzca tahmin eder (ayrıştırmaz).</summary>
    public static PayloadKind Detect(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return PayloadKind.Empty;
        return DetectAt(payload, FindPayloadStart(payload));
    }

    /// <summary>
    /// Metni sözdizimi renklendirme için ardışık, boşluksuz parçalara böler (JS gerekmez; Razor her parçayı
    /// <c>&lt;span class="hl-{kind}"&gt;</c> olarak basabilir). Parçalar metnin tamamını sırayla kapsar.
    /// </summary>
    /// <param name="kind">null: başlık bloğu + yük türü otomatik bulunur.</param>
    /// <param name="maxLength">Bundan uzun metin tek bir <see cref="HighlightKind.Text"/> parçası döner.</param>
    public static IReadOnlyList<HighlightSpan> TokenizeForHighlight(string? text, PayloadKind? kind = null, int maxLength = 1_000_000)
    {
        if (string.IsNullOrEmpty(text)) return [];
        if (text.Length > maxLength) return [new HighlightSpan(0, text.Length, HighlightKind.Text)];
        try
        {
            return SyntaxTokenizer.Tokenize(text, kind);
        }
        catch (Exception)
        {
            return [new HighlightSpan(0, text.Length, HighlightKind.Text)];
        }
    }

    internal static PayloadKind DetectAt(string text, int start)
    {
        int i = start;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        if (i >= text.Length) return PayloadKind.Text;
        return text[i] switch
        {
            '{' or '[' => PayloadKind.Json,
            '<' => PayloadKind.Xml,
            '&' when string.CompareOrdinal(text, i, "&lt;", 0, 4) == 0 => PayloadKind.Xml,
            _ => PayloadKind.Text,
        };
    }

    /// <summary>
    /// "KOLON: değer" satırlarından oluşan başlık bloğundan sonra yükün (<c>&lt;</c>, <c>{</c>, <c>[</c>) başladığı
    /// konum. Başlık yoksa ya da metin bu kalıba uymuyorsa 0.
    /// </summary>
    internal static int FindPayloadStart(string text)
    {
        int pos = 0;
        bool sawHeader = false;
        for (int line = 0; line < MaxHeaderLines && pos < text.Length && pos < MaxHeaderChars; line++)
        {
            int lineEnd = text.IndexOf('\n', pos);
            if (lineEnd < 0) lineEnd = text.Length;

            int first = pos;
            while (first < lineEnd && char.IsWhiteSpace(text[first])) first++;
            if (first >= lineEnd)
            {
                pos = lineEnd + 1;
                continue;
            }

            if (IsPayloadStart(text, first)) return sawHeader ? first : 0;

            int valueStart = MatchHeaderLine(text, first, lineEnd);
            if (valueStart < 0) return 0;
            sawHeader = true;

            while (valueStart < lineEnd && char.IsWhiteSpace(text[valueStart])) valueStart++;
            if (valueStart < lineEnd && IsPayloadStart(text, valueStart)) return valueStart;

            pos = lineEnd + 1;
        }
        return 0;
    }

    private static bool IsPayloadStart(string text, int i) =>
        text[i] is '<' or '{' or '[' ||
        (text[i] == '&' && string.CompareOrdinal(text, i, "&lt;", 0, 4) == 0);

    /// <summary>"Anahtar Adı: değer" ya da "ANAHTAR=değer"; eşleşirse değerin başladığı konum, yoksa -1.</summary>
    private static int MatchHeaderLine(string text, int start, int lineEnd)
    {
        char c = text[start];
        if (!(char.IsLetter(c) || c == '_')) return -1;
        int i = start + 1;
        while (i < lineEnd && i - start <= MaxHeaderKeyLength)
        {
            c = text[i];
            if (c is ':' or '=') return i + 1;
            if (!(char.IsLetterOrDigit(c) || c is '_' or '.' or '-' or ' ')) return -1;
            i++;
        }
        return -1;
    }

    private static string? TryFormatJson(string json, PayloadFormatOptions options)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = 256,
            });
            var buffer = new System.Buffers.ArrayBufferWriter<byte>(json.Length * 2 + 16);
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
            {
                Indented = true,
                IndentSize = options.IndentSize,
                NewLine = "\n",
                // Türkçe karakterler \u0131 gibi kaçışlanmasın.
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                MaxDepth = 256,
            }))
            {
                doc.WriteTo(writer);
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? TryFormatXml(string xml, PayloadFormatOptions options)
    {
        if (xml.StartsWith("&lt;", StringComparison.Ordinal)) xml = WebUtility.HtmlDecode(xml).Trim();
        if (xml.Length == 0 || xml[0] != '<') return null;

        var nodes = ParseXmlFragment(xml, out string? declaration);
        if (nodes is null || nodes.Count == 0) return null;

        if (options.ExpandEmbeddedXml)
        {
            int budget = MaxEmbeddedExpansions;
            foreach (var element in nodes.OfType<XElement>()) ExpandEmbedded(element, depth: 1, ref budget);
        }

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = new string(' ', options.IndentSize),
            NewLineChars = "\n",
            OmitXmlDeclaration = true,
            ConformanceLevel = ConformanceLevel.Fragment,
            CheckCharacters = false,
        };
        var sb = new StringBuilder(xml.Length + xml.Length / 2);
        if (declaration is not null) sb.Append(declaration).Append('\n');
        using (var writer = XmlWriter.Create(sb, settings))
        {
            foreach (var node in nodes) node.WriteTo(writer);
        }
        return sb.ToString();
    }

    /// <returns>Kök düzeyindeki düğümler; XML değilse null.</returns>
    private static List<XNode>? ParseXmlFragment(string xml, out string? declaration)
    {
        declaration = null;
        if (xml.StartsWith("<?xml", StringComparison.Ordinal) && xml.Length > 5 && (char.IsWhiteSpace(xml[5]) || xml[5] == '?'))
        {
            int end = xml.IndexOf("?>", StringComparison.Ordinal);
            if (end < 0) return null;
            declaration = xml[..(end + 2)];
            xml = xml[(end + 2)..];
        }

        var settings = new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            // XXE / entity genişletme saldırılarına karşı: DTD yok sayılır, dış kaynak çözülmez.
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreWhitespace = true,
            CheckCharacters = false,
            MaxCharactersFromEntities = 1024,
        };
        try
        {
            var nodes = new List<XNode>();
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            reader.Read();
            while (!reader.EOF)
            {
                if (reader.NodeType is XmlNodeType.XmlDeclaration or XmlNodeType.DocumentType or XmlNodeType.None)
                {
                    reader.Read();
                    continue;
                }
                nodes.Add(XNode.ReadFrom(reader));
            }
            return nodes.Any(n => n is XElement) ? nodes : null;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Metin/CDATA düğümlerinde gömülü XML varsa düğümü ayrıştırılmış alt ağaçla değiştirir.</summary>
    private static void ExpandEmbedded(XElement root, int depth, ref int budget)
    {
        if (depth > MaxEmbeddedDepth) return;
        var candidates = root.DescendantNodesAndSelf().OfType<XText>()
            .Where(t => t.Parent is not null && t.Value.AsSpan().TrimStart().StartsWith("<"))
            .ToList();

        foreach (var text in candidates)
        {
            if (budget-- <= 0) return;
            var inner = ParseXmlFragment(text.Value.Trim(), out _);
            if (inner is null) continue;

            foreach (var element in inner.OfType<XElement>())
            {
                if (budget <= 0) break;
                ExpandEmbedded(element, depth + 1, ref budget);
            }
            text.ReplaceWith(inner);
        }
    }
}
