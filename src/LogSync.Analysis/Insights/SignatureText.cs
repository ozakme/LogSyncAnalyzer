using System.Text.RegularExpressions;

namespace LogSync.Analysis.Insights;

/// <summary>Hata metninden değişken parçaları ayıklar ve istisna bilgisini bulur.</summary>
public static partial class SignatureText
{
    private const int TimeoutMs = 250;
    private const int MaxNormalized = 200;
    private const int MaxRaw = 1500;

    private const string TimePart = @"(?:[T ]\d{1,2}:\d{2}(?::\d{2}(?:[.,]\d+)?)?(?:\s?(?:Z|UTC|GMT|EET|EEST|TRT|[+-]\d{2}:?\d{2}))?)?";

    // Sıra önemli: anlam taşıyan kodlar (ORA-…, HTTP 500) en başta tutulur ki sayı kuralı onları silmesin.
    [GeneratedRegex(
        @"(?<keep>\b(?:ORA|TNS|PLS|SQL|DRG|BEA)-\d{3,6}\b" +
        @"|\b(?:HTTP(?:/\d(?:\.\d)?)?|SQLCODE|SQLSTATE|(?:HTTP\s?)?status|(?:status|error|return|response|result|fault|hata|durum|sonuç)[\s_-]?(?:code|kodu))\b\s*(?:is\s|was\s)?\s*[:=]?\s*[""'\[(]?-?\d{1,5}\b" +
        @"|\b(?:E|ERR|ERROR|HATA|FAULT)[-_]?\d{2,6}\b)" +
        @"|(?<url>\b(?:https?|ftp|net\.tcp)://[^\s""'<>)\],;]+)" +
        @"|(?<drop>\[(?:ACTIVE|STUCK|STANDBY)\]\s*)" +
        @"|(?<var>\b[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}\b" +
        @"|\b\d{4}[-/.]\d{2}[-/.]\d{2}" + TimePart +
        @"|\b\d{1,2}[-/.]\d{1,2}[-/.]\d{4}" + TimePart +
        @"|\b(?:(?:mon|tue|wed|thu|fri|sat|sun)[a-z]*,?\s+)?(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\s+\d{1,2}\b(?:,?\s+\d{4}\b)?(?:,?\s+\d{1,2}:\d{2}:\d{2}(?:[.,]\d+)?(?:\s?[ap]m\b)?(?:\s(?:EET|EEST|TRT|UTC|GMT)\b)?(?:\s\d{4}\b)?)?" +
        @"|\b\d{1,2}:\d{2}:\d{2}(?:[.,]\d+)?)" +
        @"|(?<name>""[^""\r\n]{1,60}""(?=\s*:))" +
        @"|(?<quoted>(?<![\p{L}\p{N}])(?:""[^""\r\n]{0,200}""|'[^'\r\n]{0,200}'(?![\p{L}\p{N}])|“[^”\r\n]{0,200}”|«[^»\r\n]{0,200}»))" +
        @"|(?<key>\b(?:(?:j?session|thread|correlation|trace|span|request|transaction|activity|message|conversation|txn|process)[\s_-]?(?:id|name|no)\s*[:=]|(?:session|thread)\s*=)\s*)[^\s,;)\]}""']+" +
        @"|(?<hex>\b0x[0-9a-f]+\b|@[0-9a-f]{5,8}\b|\b(?=[a-f]{0,40}\d)(?=\d{0,40}[a-f])[0-9a-f]{8,}\b" +
        @"|\b(?=(?:[a-z_-]{0,60}\d){3})[a-z0-9_-]{20,}(?:!-?\d+)*)" +
        @"|(?<num>(?<![\p{L}\p{N}])\d+(?:[.,:]\d+)*|\d{4,}(?:[.,:]\d+)*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex VariableRegex();

    [GeneratedRegex(@">[^<>]+<", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex XmlTextRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"\*(?:[\s,;|/-]{0,3}\*)+", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex RepeatRegex();

    [GeneratedRegex(@"\b(?:ORA|TNS|PLS)-\d{5}\b", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex ErrorCodeRegex();

    [GeneratedRegex(@"(?:Caused by:|--->)\s*(?:\(Inner Exception #\d+\)\s*)?(?<type>[\w$.]+)", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex CauseRegex();

    [GeneratedRegex(@"(?:^|\\[nrt])[ \t]*(?:at|konum:)[ \t]+(?<m>[^\s(]{3,300})[ \t]*\(", RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex FrameRegex();

    [GeneratedRegex(@"""(?:message|msg|errorMessage|errorDescription|error_description|errorText|resultMessage|returnMessage|faultstring|description|detail|error)""\s*:\s*""(?<v>[^""\r\n]{1,400})" +
                    @"|<(?:[\w.-]{1,40}:)?(?:faultstring|Message|ErrorMessage|ErrorDescription|ErrorText|ResultMessage|ReturnMessage|Description|Text)(?:\s[^<>]{0,200})?>(?<v>[^<]{1,400})<",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex PayloadMessageRegex();

    [GeneratedRegex(@"\$\d+|(?<=[db]__)\d+(?:_\d+)?|`\d+", RegexOptions.CultureInvariant, TimeoutMs)]
    private static partial Regex GeneratedNameRegex();

    private static readonly string[] LibraryPrefixes =
    [
        "java.", "javax.", "jakarta.", "jdk.", "sun.", "com.sun.", "kotlin.", "kotlinx.", "scala.", "groovy.",
        "org.springframework.", "org.apache.", "org.hibernate.", "org.jboss.", "org.eclipse.", "org.slf4j.", "org.aspectj.",
        "org.glassfish.", "org.codehaus.", "org.xml.", "org.w3c.", "org.json.", "org.junit.", "org.mybatis.",
        "weblogic.", "oracle.", "com.bea.", "com.oracle.", "com.ibm.", "com.microsoft.", "com.mysql.", "org.postgresql.",
        "com.fasterxml.", "com.google.", "com.zaxxer.", "ch.qos.", "io.netty.", "io.reactivex.", "io.undertow.", "reactor.",
        "rx.", "net.sf.", "okhttp3.", "okio.", "retrofit2.", "android.", "androidx.", "com.android.", "dalvik.", "libcore.",
        "System.", "Microsoft.", "Newtonsoft.", "Castle.", "NHibernate.", "Dapper.", "$Proxy",
    ];

    /// <summary>Değişken parçaları (sayı, tarih, kimlik, tırnaklı değer, oturum/thread) * yapar.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var s = text.Length > MaxRaw ? text[..MaxRaw] : text;
        try
        {
            if (s.AsSpan().TrimStart().StartsWith("<")) s = XmlTextRegex().Replace(s, ">*<");
            s = VariableRegex().Replace(s, Replace);
            s = RepeatRegex().Replace(s, "*");
            s = SpaceRegex().Replace(s, " ").Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            s = string.Concat(s.Where(c => !char.IsDigit(c)));
        }
        return s.Length > MaxNormalized ? s[..MaxNormalized].TrimEnd() : s;
    }

    private static string Replace(Match m)
    {
        if (m.Groups["keep"].Success || m.Groups["name"].Success) return m.Value;
        if (m.Groups["url"].Success) return NormalizePath(m.Value)!;
        if (m.Groups["drop"].Success) return string.Empty;
        return m.Groups["key"].Success ? m.Groups["key"].Value + "*" : "*";
    }

    /// <summary>Adresin sorgusunu atar, kimlik görünen yol parçalarını * yapar. Sunucu adı ve sürüm (v1) korunur.</summary>
    public static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var s = path.Trim();
        if (!s.Contains('/')) return s;
        int cut = s.AsSpan().IndexOfAny('?', '#', ';');
        if (cut >= 0) s = s[..cut];
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        int start = s.IndexOf('/', scheme >= 0 ? scheme + 3 : 0);
        if (start < 0) return s;
        var parts = s[start..].Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            int digits = parts[i].Count(char.IsAsciiDigit);
            if (digits > 0 && (digits == parts[i].Length || digits >= 5 || Guid.TryParse(parts[i], out _))) parts[i] = "*";
        }
        return s[..start] + string.Join('/', parts);
    }

    /// <summary>Kod gibi görünmeyen uzun sayı ya da kimlikler grubu bölmesin.</summary>
    public static string? NormalizeStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var s = status.Trim();
        return s.Count(char.IsAsciiDigit) >= 7 ? "*" : s;
    }

    /// <summary>
    /// Özet 160 karakterde kesilmişse asıl satırı gövdeden alır; yoksa kesim yeri kimlik uzunluğuna göre kayar
    /// ve aynı hata farklı gruplara düşer.
    /// </summary>
    public static string FullMessage(string summary, string body)
    {
        if (summary.Length < 150 || !summary.EndsWith("...", StringComparison.Ordinal)) return summary;
        int at = body.IndexOf(summary[..60], StringComparison.Ordinal);
        if (at >= 0)
        {
            int end = body.AsSpan(at).IndexOfAny('\r', '\n');
            int length = Math.Min(MaxRaw, end < 0 ? body.Length - at : end);
            if (length >= summary.Length - 3) return body.Substring(at, length);
        }
        int space = summary.LastIndexOf(' ', summary.Length - 4);
        return space > 60 ? summary[..space] : summary[..^3];
    }

    /// <summary>İlk istisna türü (paketsiz) ve aynı satırdaki açıklaması.</summary>
    public static (string? Type, string? Message) FindException(string body)
    {
        int from = 0;
        while (NextTypeWord(body, from) is var (at, end) && at >= 0)
        {
            from = end;
            if (end < body.Length && IsNameChar(body[end])) continue;

            int start = at;
            while (start > 0 && (IsNameChar(body[start - 1]) || body[start - 1] == '.')) start--;
            var full = body.AsSpan(start, end - start).TrimStart('.');
            int dot = full.LastIndexOf('.');
            var name = full[(dot + 1)..];
            name = name[(name.LastIndexOf('$') + 1)..];
            if (name.IsEmpty || !char.IsUpper(name[0])) continue;
            // Yalın "Exception" ve "…Error" düz metinde de geçer; ancak paketli adıyla (java.lang.…Error) tür sayılır.
            if (dot < 0 && (name.EndsWith("Error") || name.Length == "Exception".Length)) continue;
            if (name is "Error") continue;
            return (name.ToString(), MessageAfter(body, end));
        }
        return default;
    }

    private static (int At, int End) NextTypeWord(string body, int from)
    {
        var rest = body.AsSpan(from);
        int exception = rest.IndexOf("Exception");
        int error = (exception >= 0 ? rest[..exception] : rest).IndexOf("Error");
        if (error >= 0) return (from + error, from + error + "Error".Length);
        return exception >= 0 ? (from + exception, from + exception + "Exception".Length) : (-1, -1);
    }

    private static string? MessageAfter(string body, int at)
    {
        while (at < body.Length && body[at] == ' ') at++;
        if (at >= body.Length || body[at] != ':') return null;
        int start = ++at;
        int limit = Math.Min(body.Length, start + MaxRaw);
        for (; at < limit; at++)
        {
            char c = body[at];
            char next = at + 1 < body.Length ? body[at + 1] : '\0';
            if (c is '\r' or '\n' or '<') break;
            if (c == '\\' && next is 'n' or 'r') break;
            if (c == '"' && next is ',' or '}' or ']' or '\0') break;
            if (c == '-' && string.CompareOrdinal(body, at, "--->", 0, 4) == 0) break;
        }
        var text = body.AsSpan(start, at - start).Trim();
        return text.IsEmpty ? null : text.ToString();
    }

    public static string FindCauses(string body)
    {
        var types = new List<string>(3);
        for (var m = CauseRegex().Match(body); m.Success && types.Count < 3; m = m.NextMatch())
        {
            var name = m.Groups["type"].Value.TrimEnd('.');
            name = name[(name.LastIndexOf('.') + 1)..];
            if (name.Length > 0 && !types.Contains(name)) types.Add(name);
        }
        return string.Join(" ← ", types);
    }

    public static string FindErrorCodes(string body)
    {
        var codes = new List<string>(3);
        for (var m = ErrorCodeRegex().Match(body); m.Success && codes.Count < 3; m = m.NextMatch())
        {
            // ORA-06512 yığın satırıdır, hatanın kendisi değil.
            if (m.Value != "ORA-06512" && !codes.Contains(m.Value)) codes.Add(m.Value);
        }
        return string.Join(", ", codes);
    }

    public static string? FindPayloadMessage(string body)
    {
        for (var m = PayloadMessageRegex().Match(body); m.Success; m = m.NextMatch())
            if (!string.IsNullOrWhiteSpace(m.Groups["v"].Value)) return m.Groups["v"].Value;
        return null;
    }

    public static string? FirstOwnFrame(string body)
    {
        for (var m = FrameRegex().Match(body); m.Success; m = m.NextMatch())
        {
            var method = m.Groups["m"].Value;
            method = method[(method.LastIndexOf('/') + 1)..]; // "java.base/java.lang…" modül öneki
            if (!method.Contains('.') || LibraryPrefixes.Any(p => method.StartsWith(p, StringComparison.Ordinal))) continue;
            // Vekil sınıf ekleri (…$$EnhancerBySpringCGLIB$$3f2a) her açılışta değişir.
            int proxy = method.IndexOf("$$", StringComparison.Ordinal);
            if (proxy > 0)
            {
                int dot = method.LastIndexOf('.');
                method = method[..proxy] + (dot > proxy ? method[dot..] : string.Empty);
            }
            return GeneratedNameRegex().Replace(method, string.Empty);
        }
        return null;
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
