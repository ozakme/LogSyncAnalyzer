using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using LogSync.Core.Models;

namespace LogSync.Ai.Masking;

/// <summary>
/// Kişisel ve gizli değerleri TCKN_1, GSM_2 gibi yer tutucularla değiştirir. Bir konuşma boyunca aynı değer hep aynı
/// yer tutucuyu alır. Bir düzenli ifade zaman aşımına uğrarsa hiçbir metin döndürmez (<see cref="AiException"/>).
/// </summary>
public sealed class Masker
{
    private static readonly TimeSpan TotalLimit = TimeSpan.FromSeconds(60);
    private static readonly Patterns Default = new(TimeSpan.FromSeconds(10));

    private readonly Lock _gate = new(); // ekran yanıtı açarken arka planda yeni soru maskelenebilir
    private readonly MaskingOptions _options;
    private readonly Patterns _p;
    private readonly Dictionary<string, string> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Original, string Key, MaskClass Class)> _byPlaceholder = new(StringComparer.Ordinal);
    private readonly Dictionary<MaskClass, int> _counters = [];
    private readonly HashSet<string> _reserved = new(StringComparer.Ordinal);
    private readonly LiteralIndex _literals = new();

    public Masker(MaskingOptions? options = null, TimeSpan? regexTimeout = null)
    {
        _options = options ?? new();
        _p = regexTimeout is { } t ? new Patterns(t) : Default;
    }

    /// <summary>Maskelenen farklı değer sayısı.</summary>
    public int DistinctCount => _byPlaceholder.Count;

    /// <summary>Türe göre farklı değer sayısı: ("TCKN", 2), ("GSM", 1)…</summary>
    public IReadOnlyList<(string Prefix, int Count)> Summary =>
        _byPlaceholder.Values.CountBy(v => v.Class).OrderBy(c => c.Key).Select(c => (MaskClasses.Prefix(c.Key), c.Value)).ToList();

    public string Mask(string text, CancellationToken ct = default) => Mask([text], null, ct)[0];

    /// <summary>
    /// Metinleri birlikte maskeler: birinde etiketli bulunan değer (ör. oturum kimliği) diğerlerinde etiketsiz geçse de değişir.
    /// </summary>
    public IReadOnlyList<string> Mask(IReadOnlyList<string> texts, IEnumerable<LogEntry>? entries, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        void Tick()
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Elapsed > TotalLimit) throw Failed();
        }

        lock (_gate)
        {
            try
            {
                foreach (var entry in entries ?? [])
                    foreach (var (key, values) in entry.Identifiers)
                        if (IdentifierClass(key) is { } cls && _options.Covers(cls))
                            foreach (var v in values) _literals.Add(v.Trim(), cls);

                foreach (var text in texts)
                    foreach (Match m in _p.Placeholder.Matches(text))
                        if (!_byPlaceholder.ContainsKey(m.Value)) _reserved.Add(m.Value);

                var first = texts.Select(t => ReplaceHits(t, Tick)).ToList();
                return first.Select(t => _literals.Replace(t, Place, Tick)).ToList();
            }
            catch (RegexMatchTimeoutException)
            {
                throw Failed();
            }
        }
    }

    private static AiException Failed() =>
        new(AiErrorKind.Masking, "Kişisel bilgiler süresi içinde maskelenemedi; hiçbir şey gönderilmedi. Daha az ya da daha kısa kayıt seçin.");

    /// <summary>
    /// Yanıttaki yer tutucuları gerçek değerlere çevirir. Şifre ve anahtarlar yalnız <paramref name="secrets"/> ile açılır;
    /// <paramref name="normalized"/> telefonu loglarda en sık geçen 10 haneli biçimiyle verir.
    /// </summary>
    public string Unmask(string text, bool secrets = false, bool normalized = false)
    {
        lock (_gate)
            return _byPlaceholder.Count == 0 ? text : _p.Placeholder.Replace(text, m =>
                _byPlaceholder.TryGetValue(m.Value, out var v) && (secrets || !MaskClasses.IsSecret(v.Class))
                    ? normalized && v.Class is MaskClass.Gsm or MaskClass.Phone ? v.Key : v.Original
                    : m.Value);
    }

    private static MaskClass? IdentifierClass(string key) => key switch
    {
        IdentifierKeys.Tckn => MaskClass.Tckn,
        IdentifierKeys.Gsm => MaskClass.Gsm,
        IdentifierKeys.Xdsl => MaskClass.Xdsl,
        // Bağıntı kimlikleri kişisel değildir; akışı izlemek için görünür kalır.
        IdentifierKeys.Guid or IdentifierKeys.TransactionId or IdentifierKeys.ActivityId => null,
        _ => FieldNames.Classify(key)?.Class,
    };

    // ── Yer tutucular ──

    private string Place(string value, MaskClass cls)
    {
        (string key, cls) = Canonical(value, cls);
        if (_byKey.TryGetValue(key, out var existing)) return existing;
        string placeholder;
        int n = _counters.GetValueOrDefault(cls);
        do placeholder = $"{MaskClasses.Prefix(cls)}_{++n}";
        while (_reserved.Contains(placeholder));
        _counters[cls] = n;
        _byKey[key] = placeholder;
        _byPlaceholder[placeholder] = (value, key, cls);
        return placeholder;
    }

    private static (string Key, MaskClass Class) Canonical(string value, MaskClass cls)
    {
        value = value.Trim();
        int digit = value.AsSpan().IndexOfAnyInRange('0', '9');
        if (digit is >= 0 and <= 2 && value.Length <= 24 && NumberScanner.TryPhone(value, digit, out int end, out var phone, out bool mobile) && end == value.Length)
            return (phone, mobile ? MaskClass.Gsm : MaskClass.Phone);
        if (NumberScanner.IsValidTckn(value)) return (value, MaskClass.Tckn);
        return cls switch
        {
            MaskClass.Name or MaskClass.Address or MaskClass.Email => (value.ToUpperInvariant(), cls),
            MaskClass.Card or MaskClass.Iban => (value.Replace(" ", "").Replace("-", "").ToUpperInvariant(), cls),
            _ => (value, cls),
        };
    }

    // ── Bulma ──

    private readonly record struct Hit(int Start, int End, MaskClass Class);

    private string ReplaceHits(string text, Action tick)
    {
        if (text.Length == 0) return text;
        var hits = new List<Hit>();
        void Add(int start, int end, MaskClass cls)
        {
            if (end > start && _options.Covers(cls)) hits.Add(new Hit(start, end, cls));
        }

        XmlFields(text, Add, tick);
        JsonFields(text, Add, tick);
        KeyValues(text, Add, tick);
        Each(_p.Bearer, text, tick, m => Add(m.Groups["v"].Index, m.Groups["v"].Index + m.Groups["v"].Length, MaskClass.Token));
        Each(_p.Basic, text, tick, m =>
        {
            if (IsBasicCredential(m.Groups["v"].Value)) Add(m.Groups["v"].Index, m.Groups["v"].Index + m.Groups["v"].Length, MaskClass.Token);
        });
        Each(_p.Jwt, text, tick, m => Add(m.Index, m.Index + m.Length, MaskClass.Token));
        Each(_p.ApiKey, text, tick, m => Add(m.Index, m.Index + m.Length, MaskClass.Token));
        Each(_p.UrlUser, text, tick, m => Add(m.Groups["v"].Index, m.Groups["v"].Index + m.Groups["v"].Length, MaskClass.Secret));
        Each(_p.UsersFolder, text, tick, m => Add(m.Groups["v"].Index, m.Groups["v"].Index + m.Groups["v"].Length, MaskClass.Name));
        Emails(text, Add);
        Each(_p.IbanTr, text, tick, m => Add(m.Index, m.Index + m.Length, MaskClass.Iban));
        Each(_p.IbanOther, text, tick, m => { if (IsIban(m.ValueSpan)) Add(m.Index, m.Index + m.Length, MaskClass.Iban); });
        Each(_p.Xdsl, text, tick, m => Add(m.Groups["v"].Index, m.Groups["v"].Index + m.Groups["v"].Length, MaskClass.Xdsl));
        tick();
        NumberScanner.Scan(text, Add);
        Each(_p.Ipv4, text, tick, m => { if (IsMaskedIpv4(text, m)) Add(m.Index, m.Index + m.Length, MaskClass.Ip); });
        Each(_p.Ipv6, text, tick, m => { if (IsMaskedIpv6(m.Value)) Add(m.Index, m.Index + m.Length, MaskClass.Ip); });

        if (hits.Count == 0) return text;
        // Kesişen bulgular birleşir: biri değerin yalnız bir kısmını yakaladıysa kalan parça açıkta kalmasın.
        hits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        var sb = new StringBuilder(text.Length);
        int copied = 0;
        for (int i = 0; i < hits.Count;)
        {
            var widest = hits[i];
            int start = widest.Start, end = widest.End;
            for (i++; i < hits.Count && hits[i].Start < end; i++)
            {
                end = Math.Max(end, hits[i].End);
                if (hits[i].End - hits[i].Start > widest.End - widest.Start) widest = hits[i];
            }
            var value = text[start..end];
            if (_byPlaceholder.ContainsKey(value)) continue; // devam sorusunda yazılan yer tutucu olduğu gibi kalır
            _literals.Add(value, widest.Class);
            sb.Append(text, copied, start - copied).Append(Place(value, widest.Class));
            copied = end;
        }
        return sb.Append(text, copied, text.Length - copied).ToString();
    }

    private static void Each(Regex regex, string text, Action tick, Action<Match> found)
    {
        tick();
        int n = 0;
        for (var m = regex.Match(text); m.Success; m = m.NextMatch())
        {
            if ((++n & 0x3FF) == 0) tick();
            found(m);
        }
    }

    private static void AddValue(string t, int start, int end, FieldKind kind, Action<int, int, MaskClass> add)
    {
        while (start < end && char.IsWhiteSpace(t[start])) start++;
        while (end > start && char.IsWhiteSpace(t[end - 1])) end--;
        if (end > start && Accept(t.AsSpan(start, end - start), kind)) add(start, end, kind.Class);
    }

    /// <summary>Alan adı uysa da değeri açıkça o türden olmayanları (boş, bayrak, URL, sınıf adı…) eler.</summary>
    private static bool Accept(ReadOnlySpan<char> v, FieldKind kind)
    {
        if (v.Trim('*').IsEmpty || v.Equals("null", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase)
            || v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("nil", StringComparison.OrdinalIgnoreCase)
            || v.Equals("undefined", StringComparison.OrdinalIgnoreCase) || v.Equals("none", StringComparison.OrdinalIgnoreCase)) return false;
        int digits = 0, letters = 0;
        foreach (char c in v)
        {
            if (char.IsAsciiDigit(c)) digits++;
            else if (char.IsLetter(c)) letters++;
        }
        bool url = v.Contains("://", StringComparison.Ordinal) || v.StartsWith("urn:");
        return kind.Class switch
        {
            MaskClass.Tckn or MaskClass.Xdsl or MaskClass.Card => digits >= 5,
            MaskClass.IdNumber or MaskClass.Customer => digits >= 3,
            MaskClass.Gsm or MaskClass.Phone => digits >= 7,
            MaskClass.Iban => digits >= 8,
            MaskClass.Session => v.Length >= 4,
            MaskClass.Email => v.Contains('@') || v.Contains("%40", StringComparison.Ordinal),
            MaskClass.Birth => digits >= 4 || letters >= 3,
            MaskClass.Address => !url && letters + digits > 0 && !LooksLikeHost(v),
            MaskClass.Name when kind.Generic => letters >= 2 && !url && v.IndexOfAny("/_.\\<>{}[]=:$") < 0 && !IsCamelCase(v),
            MaskClass.Name => letters + digits > 0 && !url,
            MaskClass.Token => v.Length >= 6,
            MaskClass.Secret => v.Length >= 3,
            _ => true,
        };
    }

    private static bool LooksLikeHost(ReadOnlySpan<char> v)
    {
        if (v.Contains(' ')) return false;
        int colon = v.LastIndexOf(':');
        return v.IndexOf('.') > 0 && v.IndexOf(',') < 0 || colon > 0 && colon < v.Length - 1 && v[(colon + 1)..].IndexOfAnyExceptInRange('0', '9') < 0;
    }

    private static bool IsCamelCase(ReadOnlySpan<char> v)
    {
        for (int i = 1; i < v.Length; i++)
            if (char.IsUpper(v[i]) && char.IsLower(v[i - 1])) return true;
        return false;
    }

    private void XmlFields(string t, Action<int, int, MaskClass> add, Action tick)
    {
        FieldKind? pending = null;
        Each(_p.XmlOpen, t, tick, m =>
        {
            var name = m.Groups["n"].Value;
            var kind = FieldNames.Classify(name);
            var attributes = m.Groups["a"];
            if (attributes.Length > 0 && _p.AttributeName.Match(attributes.Value) is { Success: true } a && FieldNames.Classify(a.Groups["v"].Value) is { } named)
            {
                if (_p.AttributeValue.Match(attributes.Value) is { Success: true } v)
                    AddValue(t, attributes.Index + v.Groups["v"].Index, attributes.Index + v.Groups["v"].Index + v.Groups["v"].Length, named, add);
                if (kind is null or { Generic: true }) kind = named;
            }
            if (m.Groups["s"].Success) return;

            bool keyHolder = FieldNames.IsKeyHolder(name);
            if (kind is null && !keyHolder && (pending is null || !FieldNames.IsValueHolder(name))) return;

            int start = m.Index + m.Length;
            var open = m.Groups["o"].Value;
            int end;
            if (string.CompareOrdinal(t, start, open + "![CDATA[", 0, open.Length + 8) == 0)
            {
                start += open.Length + 8;
                end = t.IndexOf("]]", start, StringComparison.Ordinal);
            }
            else end = t.IndexOf(open, start, StringComparison.Ordinal);
            if (end < 0) end = LineEnd(t, start);

            if (keyHolder && end - start <= 100 && FieldNames.Classify(t[start..end].Trim()) is { } next)
            {
                pending = next;
                return;
            }
            kind ??= pending;
            if (FieldNames.IsValueHolder(name)) pending = null;
            if (kind is { } k) AddValue(t, start, end, k, add);
        });
    }

    private static int LineEnd(string t, int start)
    {
        int end = t.AsSpan(start).IndexOfAny('\r', '\n');
        return end < 0 ? t.Length : start + end;
    }

    private void JsonFields(string t, Action<int, int, MaskClass> add, Action tick)
    {
        FieldKind? pending = null;
        Each(_p.JsonKey, t, tick, m =>
        {
            var name = m.Groups["k"].Value;
            var kind = FieldNames.Classify(name);
            bool keyHolder = FieldNames.IsKeyHolder(name), valueHolder = FieldNames.IsValueHolder(name);
            if (kind is null && !keyHolder && (pending is null || !valueHolder)) return;

            var quote = m.Groups["b"].Value + m.Groups["q"].Value;
            int p = m.Index + m.Length;
            if (keyHolder && JsonScalar(t, ref p, quote, out int ks, out int ke) && ke - ks <= 100 && FieldNames.Classify(t[ks..ke]) is { } next)
            {
                pending = next;
                return;
            }
            kind ??= pending;
            if (valueHolder) pending = null;
            if (kind is not { } k) return;

            p = m.Index + m.Length;
            bool array = p < t.Length && t[p] == '[';
            if (array) p++;
            while (JsonScalar(t, ref p, quote, out int start, out int end))
            {
                AddValue(t, start, end, k, add);
                while (p < t.Length && (char.IsWhiteSpace(t[p]) || t[p] == ',')) p++;
                if (!array || p >= t.Length || t[p] == ']') break;
            }
        });
    }

    /// <summary>Dizgeyi ya da sayıyı okur. <paramref name="quote"/> kaçışlı JSON'da ters bölüleri de içerir.</summary>
    private static bool JsonScalar(string t, ref int p, string quote, out int start, out int end)
    {
        while (p < t.Length && char.IsWhiteSpace(t[p])) p++;
        start = end = p;
        if (p >= t.Length || t[p] is '{' or '[' or ']' or '}') return false;
        if (string.CompareOrdinal(t, p, quote, 0, quote.Length) != 0)
        {
            while (end < t.Length && t[end] is not (',' or '}' or ']' or '\\' or '"') && !char.IsWhiteSpace(t[end])) end++;
            p = end;
            return end > start;
        }
        start = p + quote.Length;
        int level = quote.Length - 1;
        for (int i = start; ; i++)
        {
            i = t.IndexOf(quote[^1], i);
            if (i < 0)
            {
                p = end = LineEnd(t, start);
                return true;
            }
            int slashes = 0;
            while (i - slashes - 1 >= start && t[i - slashes - 1] == '\\') slashes++;
            if (level == 0 ? slashes % 2 == 0 : slashes <= level)
            {
                end = level == 0 ? i : i - slashes;
                p = i + 1;
                return true;
            }
        }
    }

    private void KeyValues(string t, Action<int, int, MaskClass> add, Action tick) => Each(_p.KeyValue, t, tick, m =>
    {
        var name = m.Groups["k"].Value;
        if (FieldNames.Classify(name) is not { Generic: false } kind) return;
        int start = m.Index + m.Length;
        if (start >= t.Length) return;

        if (_p.OpenQuote.Match(t, start) is { Success: true } q)
        {
            int p = start;
            if (JsonScalar(t, ref p, q.Value, out int qs, out int qe)) AddValue(t, qs, qe, kind, add);
            return;
        }

        int end = start;
        var normalized = FieldNames.Normalize(name);
        if (kind.Class is MaskClass.Name or MaskClass.Address or MaskClass.Birth)
        {
            while (end < t.Length && end - start < 200 && t[end] is not (',' or ';' or '|' or '&' or '<' or '>' or '{' or '}' or '[' or ']' or '"' or '\'' or '\r' or '\n' or '\t' or '\\')) end++;
            if (_p.NextKey.Match(t, start, end - start) is { Success: true } next) end = next.Index;
            if (end < t.Length && t[end] is not ('\r' or '\n') && t.AsSpan(start, end - start).Trim().EndsWith(")")) end = t.LastIndexOf(')', end - 1);
        }
        else if (normalized is "cookie" or "setcookie")
            while (end < t.Length && t[end] is not ('\r' or '\n' or '<' or '"' or ']' or '\\')) end++;
        else if (normalized is "authorization" or "proxyauthorization")
            end = start + _p.AuthorizationValue.Match(t, start).Length;
        else if (kind.Class is MaskClass.Secret)
        {
            while (end < t.Length && !char.IsWhiteSpace(t[end]) && t[end] is not ('&' or ';' or '<' or '"' or '\'')) end++;
            if (_p.NextKey.Match(t, start, end - start) is { Success: true } next) end = next.Index;
            while (end > start && t[end - 1] is ',' or ')' or '}' or ']') end--;
        }
        else
            while (end < t.Length && !char.IsWhiteSpace(t[end]) && t[end] is not (',' or ';' or '&' or '|' or '<' or '>' or '"' or '\'' or '(' or ')' or '{' or '}' or '[' or ']' or '\\')) end++;
        AddValue(t, start, end, kind, add);
    });

    private static void Emails(string t, Action<int, int, MaskClass> add)
    {
        for (int i = t.IndexOfAny(['@', '%']); i >= 0; i = i + 1 < t.Length ? t.IndexOfAny(['@', '%'], i + 1) : -1)
        {
            int right = i + 1;
            if (t[i] == '%')
            {
                if (string.CompareOrdinal(t, i, "%40", 0, 3) != 0) continue;
                right = i + 3;
            }
            int start = i;
            while (start > 0 && i - start < 64 && (char.IsLetterOrDigit(t[start - 1]) || t[start - 1] is '.' or '_' or '+' or '-')) start--;
            if (start > 0 && t[start - 1] == '\\' && t[start] is 'n' or 'r' or 't') start++;
            while (start < i && t[start] is '.' or '-') start++;
            int end = right;
            while (end < t.Length && end - right < 255 && (char.IsLetterOrDigit(t[end]) || t[end] is '.' or '-')) end++;
            while (end > right && t[end - 1] is '.' or '-') end--;
            int dot = end > right ? t.LastIndexOf('.', end - 1, end - right) : -1;
            if (start >= i || dot <= right || end - dot < 3 || !char.IsLetter(t[dot + 1])) continue;
            add(start, end, MaskClass.Email);
        }
    }

    private static bool IsBasicCredential(string v)
    {
        var buffer = new byte[v.Length];
        return Convert.TryFromBase64String(v, buffer, out int n) && buffer.AsSpan(0, n).Contains((byte)':');
    }

    private static bool IsIban(ReadOnlySpan<char> v)
    {
        int mod = 0;
        for (int i = 0; i < v.Length; i++)
        {
            char c = v[(i + 4) % v.Length];
            mod = char.IsAsciiDigit(c) ? (mod * 10 + c - '0') % 97 : (mod * 100 + c - 'A' + 10) % 97;
        }
        return mod == 1;
    }

    private static bool IsMaskedIpv4(string t, Match m)
    {
        foreach (var part in m.Value.Split('.'))
            if (int.Parse(part) > 255) return false;
        if (m.Value is "0.0.0.0" or "127.0.0.1") return false;
        // "Version=4.0.0.0", "v5.0.0.1", "Chrome/120.0.0.0" adres değildir.
        var before = t.AsSpan(Math.Max(0, m.Index - 12), Math.Min(12, m.Index));
        if (before.Contains("ersion", StringComparison.OrdinalIgnoreCase) || before.EndsWith("v", StringComparison.OrdinalIgnoreCase)) return false;
        return !(before.EndsWith("/") && before.Length > 1 && char.IsLetter(before[^2]) && m.Value.EndsWith(".0.0"));
    }

    private static bool IsMaskedIpv6(string v) =>
        v.Any(char.IsAsciiDigit) && v.Count(c => c == ':') >= 2 && IPAddress.TryParse(v, out var ip)
        && ip.AddressFamily == AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(ip);

    private sealed class Patterns(TimeSpan timeout)
    {
        private const string Open = @"<|&(?:amp;){0,3}lt;|\\u003[cC]";
        private const string Close = @">|&(?:amp;){0,3}gt;|\\u003[eE]";

        public readonly Regex Placeholder = New(@"(?<![\w])(?:TCKN|KIMLIK|MUSTERI|NUMARA|KART|IBAN|GSM|TEL|XDSL|SESSION|EPOSTA|IP|AD|ADRES|DOGUM|TOKEN|SIFRE)_\d{1,6}(?!\w)", timeout);
        public readonly Regex XmlOpen = New($@"(?<o>{Open})(?:[\w.\-]{{1,80}}:)?(?<n>[\w.\-]{{1,80}})(?<a>(?:\s[^<>]{{0,2000}}?)?)(?<s>/)?(?:{Close})", timeout);
        public readonly Regex AttributeName = New(@"(?<![\w])(?:name|key|ad)\s{0,3}=\s{0,3}\\{0,7}(?:""|'|&quot;)(?<v>[\w.\-:]{1,80})", timeout, RegexOptions.IgnoreCase);
        public readonly Regex AttributeValue = New(@"(?<![\w])(?:value|val|deger)\s{0,3}=\s{0,3}\\{0,7}(?:""|'|&quot;)(?<v>[^""'\\]{1,2000}?)\\{0,7}(?:""|'|&quot;)", timeout, RegexOptions.IgnoreCase);
        public readonly Regex JsonKey = New(@"(?<b>\\{0,15})(?<q>[""'])(?<k>[\w.\-:@$]{1,80})\k<b>\k<q>\s{0,20}:\s{0,20}", timeout);
        public readonly Regex KeyValue = New(@"(?<![\w.\-])(?<k>[\w.\-]{2,80})[ \t]{0,3}(?:=|:(?!//)|%3[dD])[ \t]{0,3}", timeout);
        public readonly Regex OpenQuote = New(@"\G\\{0,15}[""']", timeout);
        public readonly Regex NextKey = New(@"[ ,]+[\w.\-]{2,60}[=:]", timeout);
        public readonly Regex AuthorizationValue = New(@"\G(?:(?:Bearer|Basic|Digest|Negotiate|NTLM|ApiKey|Token|AWS4-HMAC-SHA256)\s{1,3})?[^\s,;""'<>\]})\\]{1,8000}", timeout, RegexOptions.IgnoreCase);
        public readonly Regex Bearer = New(@"(?<!\w)Bearer(?:\s{1,3}|%20)(?<v>[\w.~+/=\-]{12,})", timeout, RegexOptions.IgnoreCase);
        public readonly Regex Basic = New(@"(?<!\w)Basic\s{1,3}(?<v>[A-Za-z0-9+/]{4,}={0,2})", timeout, RegexOptions.IgnoreCase);
        public readonly Regex Jwt = New(@"(?<![\w])eyJ[\w\-]{8,}\.[\w\-]+(?:\.[\w\-]*){0,3}", timeout);
        public readonly Regex ApiKey = New(@"(?<![\w\-])(?:sk|pk|ghp|xox[bp])[\-_][\w\-]{16,}", timeout);
        public readonly Regex UrlUser = New(@"://(?<v>[^\s/@:<>""']{1,100}:[^\s/@<>""']{1,200})@", timeout);
        public readonly Regex UsersFolder = New(@"[\\/]Users[\\/]{1,4}(?<v>[^\\/\s""'<>:|,;]{2,60})", timeout, RegexOptions.IgnoreCase);
        public readonly Regex IbanTr = New(@"(?<![A-Za-z0-9])TR\d{2}(?:[ \-]?\d{4}){5}[ \-]?\d{2}(?!\d)", timeout, RegexOptions.IgnoreCase);
        public readonly Regex IbanOther = New(@"(?<![A-Za-z0-9])[A-Z]{2}\d{2}[A-Z0-9]{11,30}(?![A-Za-z0-9])", timeout);
        public readonly Regex Xdsl = New(@"(?<![A-Za-z])[xav]DSL(?:[ _]?NO)?[^\dA-Za-z\r\n]{0,12}(?<v>\d{5,20})(?!\d)", timeout, RegexOptions.IgnoreCase);
        public readonly Regex Ipv4 = New(@"(?<![\d.])\d{1,3}(?:\.\d{1,3}){3}(?!\d|\.\d)", timeout);
        public readonly Regex Ipv6 = New(@"(?<![\w:.])(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?![\w:])", timeout);

        private static Regex New(string pattern, TimeSpan timeout, RegexOptions options = RegexOptions.None) =>
            new(pattern, options | RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.ExplicitCapture, timeout);
    }
}
