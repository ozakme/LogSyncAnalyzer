using System.Text.RegularExpressions;

namespace LogSync.Parsing.Extraction;

/// <summary>
/// Gövdeden durum/hata kodu çıkarır (v4 mantığı). Öncelik: JSON/XML'deki fail/error değerleri →
/// Exception adı → ilk JSON/XML kodu → genel hata terimleri. Tüm metin taranır.
/// </summary>
public static partial class StatusCodeExtractor
{
    private const int TimeoutMs = 250;
    private const int MaxLength = 20;

    [GeneratedRegex(@"""(?:code|statusCode|tranStatusCode|status|returnCode)""\s*:\s*""?([A-Za-z0-9_\-]+)""?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex JsonCodeRegex();

    [GeneratedRegex(@"<(?:[A-Za-z0-9_.\-]+:)?(?:StatusCode|Status|Code|Result|FaultCode)(?:\s[^>]*)?>([^<]+)</",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex XmlCodeRegex();

    [GeneratedRegex(@"\bTIMEOUT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex TimeoutWordRegex();

    public static string? Extract(string? payload, ParseDiagnostics? diagnostics = null)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            string? firstJson = null;
            for (var m = JsonCodeRegex().Match(payload); m.Success; m = m.NextMatch())
            {
                string val = m.Groups[1].Value.Trim();
                // v4 "null"u "fail" sayıyordu; iç içe nesnelerdeki boş kod alanları yanlış hata üretiyordu.
                if (val.Equals("null", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsFailureWord(val)) return Truncate(val);
                firstJson ??= val;
            }

            string? firstXml = null;
            for (var m = XmlCodeRegex().Match(payload); m.Success; m = m.NextMatch())
            {
                string val = m.Groups[1].Value.Trim();
                if (IsFailureWord(val)) return Truncate(val);
                firstXml ??= val;
            }

            var exception = FindExceptionName(payload);
            if (exception is not null) return Truncate(exception);

            if (firstJson is not null) return Truncate(firstJson);
            if (firstXml is not null) return Truncate(firstXml);

            if (payload.Contains("GENERAL_ERROR", StringComparison.OrdinalIgnoreCase)) return "GENERAL_ERROR";
            if (payload.Contains("CONNECTION_REFUSED", StringComparison.OrdinalIgnoreCase)) return "ConnRefused";
            if (TimeoutWordRegex().IsMatch(payload)) return "Timeout";
        }
        catch (RegexMatchTimeoutException)
        {
            diagnostics?.AddRegexTimeout();
        }
        return null;
    }

    /// <summary>"java.net.ConnectException" → "ConnectException". Regex yerine IndexOf (geri izleme yok).</summary>
    public static string? FindExceptionName(string text)
    {
        const string word = "Exception";
        int from = 0;
        while (from < text.Length)
        {
            int idx = text.IndexOf(word, from, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            int end = idx + word.Length;
            from = end;
            if (end < text.Length && IsWordChar(text[end])) continue;

            int start = idx;
            while (start > 0 && (IsWordChar(text[start - 1]) || text[start - 1] == '.')) start--;
            var full = text.AsSpan(start, end - start);
            int dot = full.LastIndexOf('.');
            return (dot >= 0 ? full[(dot + 1)..] : full).ToString();
        }
        return null;
    }

    internal static bool IsFailureWord(string value)
        => value.Equals("fail", StringComparison.OrdinalIgnoreCase)
           || value.Equals("error", StringComparison.OrdinalIgnoreCase)
           || value.Equals("false", StringComparison.OrdinalIgnoreCase);

    private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private static string Truncate(string value) => value.Length > MaxLength ? value[..MaxLength] : value;
}
