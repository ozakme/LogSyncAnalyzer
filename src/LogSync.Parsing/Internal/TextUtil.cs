using System.Text;

namespace LogSync.Parsing.Internal;

internal static class TextUtil
{
    public const int SummaryMax = 160;

    /// <summary>Tek satıra indirger ve en çok <paramref name="max"/> karaktere kısaltır.</summary>
    public static string OneLine(string? text, int max = SummaryMax)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var span = text.AsSpan().Trim();
        bool needsClean = span.IndexOfAny('\r', '\n', '\t') >= 0;
        string s;
        if (needsClean)
        {
            var sb = new StringBuilder(Math.Min(span.Length, max + 8));
            bool lastSpace = false;
            foreach (char c in span)
            {
                if (sb.Length > max) break;
                bool ws = c is '\r' or '\n' or '\t' or ' ';
                if (ws)
                {
                    if (!lastSpace) sb.Append(' ');
                    lastSpace = true;
                }
                else
                {
                    sb.Append(c);
                    lastSpace = false;
                }
            }
            s = sb.ToString().Trim();
        }
        else
        {
            s = span.Length > max + 1 ? span[..(max + 1)].ToString() : span.ToString();
        }
        return s.Length > max ? string.Concat(s.AsSpan(0, max - 3), "...") : s;
    }

    /// <summary>Gövdenin ilk boş olmayan satırı (özet yedeği).</summary>
    public static string FirstNonEmptyLine(string? text, int max = SummaryMax)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int pos = 0;
        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl;
            var line = text.AsSpan(pos, end - pos).Trim();
            if (!line.IsEmpty) return OneLine(line.Length > max + 1 ? line[..(max + 1)].ToString() : line.ToString(), max);
            if (nl < 0) break;
            pos = nl + 1;
        }
        return string.Empty;
    }

    /// <summary>ANSI renk/kontrol dizilerini (ESC[...X) siler.</summary>
    public static string StripAnsi(string line)
    {
        int esc = line.IndexOf('\x1B');
        if (esc < 0) return line;
        var sb = new StringBuilder(line.Length);
        sb.Append(line, 0, esc);
        int i = esc;
        while (i < line.Length)
        {
            char c = line[i];
            if (c == '\x1B')
            {
                i++;
                if (i < line.Length && line[i] == '[')
                {
                    i++;
                    while (i < line.Length && line[i] is >= '\x30' and <= '\x3F') i++; // parametreler
                    while (i < line.Length && line[i] is >= '\x20' and <= '\x2F') i++; // ara baytlar
                    if (i < line.Length && line[i] is >= '\x40' and <= '\x7E') i++;   // son bayt
                }
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>"1,234" gibi binlik ayraçlı DB sayılarını temizler.</summary>
    public static string StripThousands(string value)
        => value.Contains(',') && value.All(c => char.IsAsciiDigit(c) || c is ',' or '-') ? value.Replace(",", "") : value;

    public static long? ParseLong(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = StripThousands(value.Trim());
        int dot = s.IndexOf('.');
        if (dot > 0) s = s[..dot];
        return long.TryParse(s, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? v
            : null;
    }
}
