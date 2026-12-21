namespace LogSync.Analysis.Search;

/// <summary>
/// Büyük/küçük harf duyarsız alt dize araması. <see cref="StringComparison.OrdinalIgnoreCase"/>
/// Türkçe I harflerini eşlemez (ı≠I, İ≠i); burada I, i, İ, ı dördü de aynı harf sayılır.
/// Böylece "İSTANBUL", "istanbul", "ıstanbul" birbirini bulur. Diğer harfler ordinal-ignore-case.
/// </summary>
public static class TextMatch
{
    private const char DottedCapitalI = '\u0130'; // İ
    private const char DotlessSmallI = '\u0131';  // ı

    /// <summary>Aramadan önce bir kez uygulanır: küçük harf, Türkçe I'lar → 'i'.</summary>
    public static string FoldNeedle(string text) => Fold(text.Trim());

    /// <summary><paramref name="foldedNeedle"/> <see cref="FoldNeedle"/> ile hazırlanmış olmalı.</summary>
    public static bool Contains(string? haystack, string foldedNeedle)
    {
        if (string.IsNullOrEmpty(haystack) || foldedNeedle.Length == 0 || haystack.Length < foldedNeedle.Length)
            return false;

        // Hızlı yol: needle'daki 'i' haystack'teki 'i'/'I' ile eşleşir.
        if (haystack.Contains(foldedNeedle, StringComparison.OrdinalIgnoreCase))
            return true;

        // Yavaş yol yalnızca haystack'te İ/ı varsa gerekir.
        if (haystack.AsSpan().IndexOfAny(DottedCapitalI, DotlessSmallI) < 0)
            return false;

        return Fold(haystack).Contains(foldedNeedle, StringComparison.Ordinal);
    }

    private static string Fold(string text)
    {
        return string.Create(text.Length, text, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                span[i] = c is 'I' or DottedCapitalI or DotlessSmallI ? 'i' : char.ToLowerInvariant(c);
            }
        });
    }
}
