using System.Text;

namespace LogSync.Ai.Masking;

/// <summary>
/// Bir alanda bulunan hassas değerin metnin geri kalanındaki etiketsiz geçişlerini bulur.
/// İlk üç harfe göre dizinlenir; değer sayısı artsa da metin tek geçişte taranır.
/// </summary>
internal sealed class LiteralIndex
{
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "none", "true", "false", "test", "string", "admin", "user", "name", "value", "error", "info", "debug", "warn", "warning",
        "system", "default", "unknown", "success", "request", "response", "session", "token", "password", "date", "type", "code", "message",
        "service", "client", "server", "root", "guest", "anonymous", "bearer", "basic",
    };

    private readonly Dictionary<ulong, List<(string Value, MaskClass Class)>> _byPrefix = [];
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string value, MaskClass cls)
    {
        if (!Eligible(value, cls) || !_seen.Add(value)) return;
        var key = Key(value, 0);
        if (!_byPrefix.TryGetValue(key, out var list)) _byPrefix[key] = list = [];
        list.Add((value, cls));
        list.Sort((a, b) => b.Value.Length.CompareTo(a.Value.Length));
    }

    private static bool Eligible(string v, MaskClass cls)
    {
        if (v.Length < 3 || v.Length > 4000 || !IsWord(v[0]) || Common.Contains(v)) return false;
        if (cls != MaskClass.Xdsl && v.Length < 6 && v.All(char.IsAsciiDigit)) return false;
        return v.Length >= cls switch
        {
            MaskClass.Name => 3,
            MaskClass.Secret or MaskClass.Session => 6,
            MaskClass.Token or MaskClass.Birth => 8,
            _ => 5,
        };
    }

    public string Replace(string t, Func<string, MaskClass, string> place, Action tick)
    {
        if (_byPrefix.Count == 0) return t;
        StringBuilder? sb = null;
        int copied = 0;
        for (int i = 0; i + 2 < t.Length; i++)
        {
            if ((i & 0xFFFF) == 0) tick();
            if (!IsWord(t[i]) || (i > 0 && IsWord(t[i - 1])) || !_byPrefix.TryGetValue(Key(t, i), out var list)) continue;
            foreach (var (value, cls) in list)
            {
                int end = i + value.Length;
                if (end > t.Length || string.Compare(t, i, value, 0, value.Length, StringComparison.OrdinalIgnoreCase) != 0
                    || (end < t.Length && IsWord(t[end]) && IsWord(value[^1]))) continue;
                sb ??= new StringBuilder(t.Length);
                sb.Append(t, copied, i - copied).Append(place(t.Substring(i, value.Length), cls));
                copied = end;
                i = end - 1;
                break;
            }
        }
        return sb is null ? t : sb.Append(t, copied, t.Length - copied).ToString();
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static ulong Key(string s, int i) =>
        (ulong)char.ToUpperInvariant(s[i]) << 32 | (ulong)char.ToUpperInvariant(s[i + 1]) << 16 | char.ToUpperInvariant(s[i + 2]);
}
