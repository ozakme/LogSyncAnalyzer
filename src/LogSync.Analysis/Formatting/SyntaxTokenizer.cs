namespace LogSync.Analysis.Formatting;

/// <summary>Renklendirme sınıfı. Razor tarafında CSS sınıfı olarak kullanılır (<c>hl-tag</c>, <c>hl-string</c>…).</summary>
public enum HighlightKind
{
    Text,
    Tag,         // XML eleman/PI adı
    Attribute,   // XML öznitelik adı
    String,      // XML öznitelik değeri, JSON metin değeri
    Number,      // JSON sayı
    Key,         // JSON özellik adı, başlık bloğundaki "KOLON"
    Punctuation, // < > </ /> = { } [ ] , :
    Keyword,     // JSON true/false/null
    Comment,     // <!-- -->
}

/// <summary>Kaynak metinde [Start, Start+Length) aralığı.</summary>
public readonly record struct HighlightSpan(int Start, int Length, HighlightKind Kind)
{
    public string GetText(string source) => source.Substring(Start, Length);
}

/// <summary>
/// Hataya dayanıklı, tek geçişli sözcük ayırıcı. Bozuk girdide de her adımda en az bir karakter ilerler;
/// çıktı parçaları metni boşluksuz kapsar ve aynı türdeki komşu parçalar birleştirilir.
/// </summary>
internal sealed class SyntaxTokenizer
{
    private readonly string _s;
    private readonly List<HighlightSpan> _spans = new();

    private SyntaxTokenizer(string s) => _s = s;

    public static IReadOnlyList<HighlightSpan> Tokenize(string text, PayloadKind? kind)
    {
        var t = new SyntaxTokenizer(text);
        int payloadStart = 0;
        if (kind is null)
        {
            payloadStart = PayloadFormatter.FindPayloadStart(text);
            if (payloadStart > 0) t.LexHeader(0, payloadStart);
            kind = PayloadFormatter.DetectAt(text, payloadStart);
        }

        switch (kind)
        {
            case PayloadKind.Json: t.LexJson(payloadStart); break;
            case PayloadKind.Xml: t.LexXml(payloadStart); break;
            default: t.Add(payloadStart, text.Length - payloadStart, HighlightKind.Text); break;
        }
        return t._spans;
    }

    private void Add(int start, int length, HighlightKind kind)
    {
        if (length <= 0) return;
        if (_spans.Count > 0)
        {
            var last = _spans[^1];
            if (last.Kind == kind && last.Start + last.Length == start)
            {
                _spans[^1] = last with { Length = last.Length + length };
                return;
            }
        }
        _spans.Add(new HighlightSpan(start, length, kind));
    }

    private void LexHeader(int start, int end)
    {
        int pos = start;
        while (pos < end)
        {
            int lineEnd = _s.IndexOf('\n', pos, end - pos);
            lineEnd = lineEnd < 0 ? end : lineEnd + 1;

            int i = pos;
            while (i < lineEnd && char.IsWhiteSpace(_s[i])) i++;
            int sep = i;
            while (sep < lineEnd && _s[sep] is not (':' or '=') && _s[sep] != '\n') sep++;

            if (sep < lineEnd && _s[sep] is ':' or '=')
            {
                Add(pos, i - pos, HighlightKind.Text);
                Add(i, sep - i, HighlightKind.Key);
                Add(sep, 1, HighlightKind.Punctuation);
                Add(sep + 1, lineEnd - sep - 1, HighlightKind.Text);
            }
            else
            {
                Add(pos, lineEnd - pos, HighlightKind.Text);
            }
            pos = lineEnd;
        }
    }

    private void LexJson(int i)
    {
        string s = _s;
        int n = s.Length;
        while (i < n)
        {
            char c = s[i];
            if (c == '"')
            {
                int j = i + 1;
                while (j < n && s[j] != '"' && s[j] != '\n')
                {
                    j += s[j] == '\\' && j + 1 < n ? 2 : 1;
                }
                if (j < n && s[j] == '"') j++;
                int k = j;
                while (k < n && s[k] is ' ' or '\t' or '\r' or '\n') k++;
                Add(i, j - i, k < n && s[k] == ':' ? HighlightKind.Key : HighlightKind.String);
                i = j;
            }
            else if (c is '{' or '}' or '[' or ']' or ',' or ':')
            {
                Add(i, 1, HighlightKind.Punctuation);
                i++;
            }
            else if (c == '-' || char.IsAsciiDigit(c))
            {
                int j = i + 1;
                while (j < n && (char.IsAsciiDigit(s[j]) || s[j] is '.' or 'e' or 'E' or '+' or '-')) j++;
                Add(i, j - i, HighlightKind.Number);
                i = j;
            }
            else if (char.IsAsciiLetter(c))
            {
                int j = i + 1;
                while (j < n && char.IsAsciiLetter(s[j])) j++;
                var word = s.AsSpan(i, j - i);
                Add(i, j - i, word is "true" or "false" or "null" ? HighlightKind.Keyword : HighlightKind.Text);
                i = j;
            }
            else
            {
                int j = i + 1;
                while (j < n && s[j] is not ('"' or '{' or '}' or '[' or ']' or ',' or ':' or '-')
                       && !char.IsAsciiDigit(s[j]) && !char.IsAsciiLetter(s[j])) j++;
                Add(i, j - i, HighlightKind.Text);
                i = j;
            }
        }
    }

    private void LexXml(int i)
    {
        string s = _s;
        int n = s.Length;
        while (i < n)
        {
            if (s[i] != '<')
            {
                int next = s.IndexOf('<', i);
                if (next < 0) next = n;
                Add(i, next - i, HighlightKind.Text);
                i = next;
                continue;
            }

            if (StartsWith(i, "<!--"))
            {
                int end = s.IndexOf("-->", i + 4, StringComparison.Ordinal);
                end = end < 0 ? n : end + 3;
                Add(i, end - i, HighlightKind.Comment);
                i = end;
            }
            else if (StartsWith(i, "<![CDATA["))
            {
                Add(i, 9, HighlightKind.Punctuation);
                int end = s.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                int contentEnd = end < 0 ? n : end;
                Add(i + 9, contentEnd - i - 9, HighlightKind.Text);
                if (end >= 0) Add(end, 3, HighlightKind.Punctuation);
                i = end < 0 ? n : end + 3;
            }
            else if (StartsWith(i, "<!"))
            {
                int end = s.IndexOf('>', i + 2);
                end = end < 0 ? n : end + 1;
                Add(i, end - i, HighlightKind.Tag);
                i = end;
            }
            else if (i + 1 < n && (s[i + 1] is '/' or '?' || IsNameStart(s[i + 1])))
            {
                i = LexTag(i);
            }
            else
            {
                Add(i, 1, HighlightKind.Text);
                i++;
            }
        }
    }

    /// <returns>Etiketten sonraki konum.</returns>
    private int LexTag(int i)
    {
        string s = _s;
        int n = s.Length;
        int open = s[i + 1] is '/' or '?' ? 2 : 1;
        Add(i, open, HighlightKind.Punctuation);
        i += open;

        int nameEnd = i;
        while (nameEnd < n && IsNameChar(s[nameEnd])) nameEnd++;
        Add(i, nameEnd - i, HighlightKind.Tag);
        i = nameEnd;

        while (i < n)
        {
            char c = s[i];
            if (c == '>')
            {
                Add(i, 1, HighlightKind.Punctuation);
                return i + 1;
            }
            if (c is '/' or '?' && i + 1 < n && s[i + 1] == '>')
            {
                Add(i, 2, HighlightKind.Punctuation);
                return i + 2;
            }
            if (c == '<') return i; // bozuk etiket: yeni etikete devret
            if (c is '"' or '\'')
            {
                int end = s.IndexOf(c, i + 1);
                end = end < 0 ? n : end + 1;
                Add(i, end - i, HighlightKind.String);
                i = end;
            }
            else if (c == '=')
            {
                Add(i, 1, HighlightKind.Punctuation);
                i++;
            }
            else if (IsNameStart(c))
            {
                int end = i + 1;
                while (end < n && IsNameChar(s[end])) end++;
                Add(i, end - i, HighlightKind.Attribute);
                i = end;
            }
            else
            {
                Add(i, 1, HighlightKind.Text);
                i++;
            }
        }
        return i;
    }

    private bool StartsWith(int i, string value) => string.CompareOrdinal(_s, i, value, 0, value.Length) == 0;

    private static bool IsNameStart(char c) => char.IsLetter(c) || c is '_' or ':';

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '-' or '.';
}
