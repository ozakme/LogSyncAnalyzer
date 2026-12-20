using System.Text.RegularExpressions;
using LogSync.Core.Models;

namespace LogSync.Parsing.Extraction;

/// <summary>
/// Gövdeden TCKN, GSM, GUID, xDSL ve TransactionId çıkarır. Tüm metin taranır (uzunluk sınırı yok);
/// her regex 250 ms zaman aşımıyla çalışır, zaman aşımı tanılamaya sayılır.
/// </summary>
public static partial class IdentifierExtractor
{
    private const int TimeoutMs = 250;

    [GeneratedRegex(@"(?<!\d)[1-9]\d{10}(?!\d)", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex TcknRegex();

    // +905XXXXXXXXX, 905XXXXXXXXX, 05XXXXXXXXX, 5XXXXXXXXX; önünde/arkasında rakam olmamalı.
    [GeneratedRegex(@"(?<![\d+])(?:\+?90|0)?(5\d{9})(?!\d)", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex GsmRegex();

    [GeneratedRegex(@"(?<![0-9A-Fa-f-])\{?([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}?(?![0-9A-Fa-f-])",
        RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"(?<![A-Za-z])[xav]DSL(?:_?NO)?[\s_\-=:#""]*(\d{5,})(?!\d)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeoutMs)]
    private static partial Regex XdslRegex();

    [GeneratedRegex(@"transaction_?id[""']?\s*(?:[:=]|>)\s*[""']?([A-Za-z0-9\-]{4,64})",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeoutMs)]
    private static partial Regex TransactionIdRegex();

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Extract(string? text, ParseDiagnostics? diagnostics = null)
    {
        if (string.IsNullOrEmpty(text)) return IdentifierSet.Empty;
        var set = new IdentifierSet();
        ExtractInto(text, set, diagnostics);
        return set.ToDictionary();
    }

    public static void ExtractInto(string? text, IdentifierSet set, ParseDiagnostics? diagnostics = null)
    {
        if (string.IsNullOrEmpty(text)) return;

        bool hasDigit = text.AsSpan().IndexOfAnyInRange('0', '9') >= 0;
        if (!hasDigit) return; // Tüm kimlik türleri rakam içerir.

        Scan(TcknRegex(), text, diagnostics, m =>
        {
            if (IsValidTckn(m.ValueSpan)) set.Add(IdentifierKeys.Tckn, m.Value);
        });
        Scan(GsmRegex(), text, diagnostics, m => set.Add(IdentifierKeys.Gsm, m.Groups[1].Value));
        Scan(GuidRegex(), text, diagnostics, m =>
        {
            var guid = NormalizeGuid(m.Groups[1].Value);
            if (guid is not null) set.Add(IdentifierKeys.Guid, guid);
        });
        if (text.Contains("DSL", StringComparison.OrdinalIgnoreCase))
            Scan(XdslRegex(), text, diagnostics, m => set.Add(IdentifierKeys.Xdsl, m.Groups[1].Value));
        if (text.Contains("transaction", StringComparison.OrdinalIgnoreCase))
            Scan(TransactionIdRegex(), text, diagnostics, m => set.Add(IdentifierKeys.TransactionId, m.Groups[1].Value));
    }

    /// <summary>Resmi TCKN algoritması: 10. hane = ((tekler*7) - çiftler) mod 10, 11. hane = ilk 10 hane toplamı mod 10.</summary>
    public static bool IsValidTckn(ReadOnlySpan<char> value)
    {
        if (value.Length != 11 || value[0] == '0') return false;
        Span<int> d = stackalloc int[11];
        for (int i = 0; i < 11; i++)
        {
            if (!char.IsAsciiDigit(value[i])) return false;
            d[i] = value[i] - '0';
        }
        int odd = d[0] + d[2] + d[4] + d[6] + d[8];
        int even = d[1] + d[3] + d[5] + d[7];
        int d10 = ((odd * 7 - even) % 10 + 10) % 10;
        if (d10 != d[9]) return false;
        int sum = 0;
        for (int i = 0; i < 10; i++) sum += d[i];
        return sum % 10 == d[10];
    }

    /// <summary>GSM'i 5XXXXXXXXX biçimine getirir; geçersizse null.</summary>
    public static string? NormalizeGsm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var m = GsmRegex().Match(value.Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>GUID'i süslü parantezsiz, küçük harf biçime getirir; sıfır GUID ya da geçersizse null.</summary>
    public static string? NormalizeGuid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Guid.TryParse(value.Trim(), out var guid) || guid == Guid.Empty) return null;
        return guid.ToString("D");
    }

    private static void Scan(Regex regex, string text, ParseDiagnostics? diagnostics, Action<Match> onMatch)
    {
        try
        {
            for (var m = regex.Match(text); m.Success; m = m.NextMatch()) onMatch(m);
        }
        catch (RegexMatchTimeoutException)
        {
            diagnostics?.AddRegexTimeout();
        }
    }
}
