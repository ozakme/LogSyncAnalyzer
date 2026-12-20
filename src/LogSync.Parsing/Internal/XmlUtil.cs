using System.Text;
using System.Xml;

namespace LogSync.Parsing.Internal;

internal static class XmlUtil
{
    public static XmlReaderSettings FragmentSettings { get; } = new()
    {
        ConformanceLevel = ConformanceLevel.Fragment,
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
        CheckCharacters = false,
    };

    public static XmlReaderSettings DocumentSettings { get; } = new()
    {
        ConformanceLevel = ConformanceLevel.Document,
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
        CheckCharacters = false,
    };

    /// <summary>
    /// Okuyucu bir elemanın üzerindeyken metin içeriğini okur (iç içe elemanların metni dahil)
    /// ve okuyucuyu elemanın kapanışının sonrasına taşır.
    /// </summary>
    public static string ReadText(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return string.Empty;
        }
        int depth = reader.Depth;
        reader.Read();
        string? single = null;
        StringBuilder? sb = null;
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (single is null && sb is null) single = reader.Value;
                else
                {
                    sb ??= new StringBuilder(single);
                    sb.Append(reader.Value);
                }
            }
            reader.Read();
        }
        if (!reader.EOF) reader.Read();
        return sb?.ToString() ?? single ?? string.Empty;
    }
}
