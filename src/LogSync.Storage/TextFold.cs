namespace LogSync.Storage;

/// <summary>
/// Arama için harf katlama. Hem indekslenen metne hem sorguya aynı şekilde uygulanır.
/// Türkçe I/ı/İ/i dördü de "i" olur: loglarda "ISTANBUL" (ASCII büyük harf) ile "İstanbul"
/// birlikte geçtiği için kültürden bağımsız, en geniş eşleşme seçildi.
/// Aksanlar korunur (ş ≠ s, ğ ≠ g). Uzunluk değişmez (karakter karakter eşleme).
/// </summary>
public static class TextFold
{
    public static string Fold(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (IsAlreadyFolded(text)) return text;

        return string.Create(text.Length, text, static (dst, src) =>
        {
            for (int i = 0; i < src.Length; i++) dst[i] = FoldChar(src[i]);
        });
    }

    public static char FoldChar(char c)
    {
        if (c < 128) return c is >= 'A' and <= 'Z' ? (char)(c | 0x20) : c;
        if (c is '\u0130' or '\u0131') return 'i'; // İ, ı
        return char.ToLowerInvariant(c);
    }

    private static bool IsAlreadyFolded(string text)
    {
        foreach (char c in text)
        {
            if (FoldChar(c) != c) return false;
        }
        return true;
    }
}
