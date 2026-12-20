using System.Text.RegularExpressions;

namespace LogSync.Parsing.Parsers;

/// <summary>Ham XML/JSON payload'dan operasyon adı tahmini (SOAP Body'nin ilk elemanı ya da kök eleman).</summary>
internal static partial class PayloadInspector
{
    [GeneratedRegex(@"<(?:[\w.\-]+:)?Body\b[^>]*>\s*<(?:[\w.\-]+:)?([\w.\-]+)", RegexOptions.CultureInvariant, 250)]
    private static partial Regex SoapBodyFirstElement();

    [GeneratedRegex(@"^\s*(?:<\?xml[^>]*\?>\s*)?(?:<!--.*?-->\s*)*<(?:[\w.\-]+:)?([\w.\-]+)", RegexOptions.CultureInvariant | RegexOptions.Singleline, 250)]
    private static partial Regex XmlRootElement();

    public static string? OperationOf(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        var trimmed = payload.AsSpan().TrimStart();
        if (trimmed.IsEmpty || trimmed[0] != '<') return null;
        try
        {
            var body = SoapBodyFirstElement().Match(payload);
            if (body.Success) return body.Groups[1].Value;
            var root = XmlRootElement().Match(payload);
            if (root.Success && !root.Groups[1].Value.Equals("Envelope", StringComparison.OrdinalIgnoreCase))
                return root.Groups[1].Value;
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return null;
    }

    public static bool IsResponseName(string? name)
        => name is not null && (name.EndsWith("Response", StringComparison.OrdinalIgnoreCase)
                                || name.EndsWith("ResponseMessage", StringComparison.OrdinalIgnoreCase)
                                || name.EndsWith("Result", StringComparison.OrdinalIgnoreCase));
}
