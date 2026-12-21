namespace LogSync.Ai.Masking;

/// <summary>Etiketsiz sayılarda kart, telefon, TCKN ve xDSL numarası arar. Tek geçiş, geri izleme yok.</summary>
internal static class NumberScanner
{
    public static void Scan(string t, Action<int, int, MaskClass> hit)
    {
        int i = 0;
        while (i < t.Length)
        {
            if (!char.IsAsciiDigit(t[i])) { i++; continue; }
            int run = i;
            while (run < t.Length && char.IsAsciiDigit(t[run])) run++;
            int end = Match(t, i, run, out var cls, out int start);
            if (end > 0) hit(start, end, cls);
            i = Math.Max(run, end);
        }
    }

    private static int Match(string t, int i, int run, out MaskClass cls, out int start)
    {
        cls = MaskClass.Number;
        start = i > 0 && t[i - 1] == '+' ? i - 1 : i;
        int length = run - i;
        // Ondalık kısım, onaltılık dizi ya da GUID parçası telefon/kimlik değildir.
        if (i > 1 && t[i - 1] is '.' or ',' && i > 1 && char.IsAsciiDigit(t[i - 2])) return 0;
        if (i > 0 && IsHexLetter(t[i - 1]) && !IsEscape(t, i - 1) || run < t.Length && IsHexLetter(t[run])) return 0;
        if (i > 5 && t[i - 1] == '-' && t[i - 6] == '-' && IsHexRun(t, i - 5, 4)) return 0;

        int end = TryCard(t, i, run);
        if (end > 0) { cls = MaskClass.Card; return end; }
        if (TryPhone(t, i, out end, out _, out bool mobile)) { cls = mobile ? MaskClass.Gsm : MaskClass.Phone; return end; }
        if (length == 11 && t[i] != '0')
        {
            cls = IsValidTckn(t.AsSpan(i, 11)) ? MaskClass.Tckn : MaskClass.Number;
            return run;
        }
        if (length == 10 && t[i] == '8' && t[i + 1] == '8') { cls = MaskClass.Xdsl; return run; }
        end = TryGroups(t, i, [3, 3, 3, 2], out var digits);
        if (end > 0 && IsValidTckn(digits)) { cls = MaskClass.Tckn; return end; }
        return 0;
    }

    private static bool IsHexLetter(char c) => c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    // "\f05…" ya da "\u00e7532…" gibi kaçışların harfi sayıya ait değildir.
    private static bool IsEscape(string t, int i) => i > 0 && t[i - 1] == '\\' || i > 4 && t[i - 5] == '\\' && t[i - 4] == 'u' || i > 3 && t[i - 4] == '\\' && t[i - 3] == 'u';

    private static bool IsHexRun(string t, int start, int count)
    {
        for (int k = start; k < start + count; k++)
            if (!char.IsAsciiHexDigit(t[k])) return false;
        return true;
    }

    private static int TryCard(string t, int i, int run)
    {
        if (run - i is 15 or 16 or 19) return IsCard(t.AsSpan(i, run - i)) ? run : 0;
        if (run - i != 4) return 0;
        int end = TryGroups(t, i, [4, 4, 4, 4], out var digits);
        if (end > 0 && IsCard(digits)) return end;
        end = TryGroups(t, i, [4, 6, 5], out digits);
        return end > 0 && IsCard(digits) ? end : 0;
    }

    /// <summary>Tek boşluk ya da tireyle ayrılmış, uzunlukları tam <paramref name="sizes"/> olan rakam grupları.</summary>
    private static int TryGroups(string t, int i, ReadOnlySpan<int> sizes, out string digits)
    {
        var buffer = new char[19];
        int n = 0, p = i;
        digits = "";
        for (int g = 0; g < sizes.Length; g++)
        {
            if (g > 0 && (p >= t.Length || t[p++] is not (' ' or '-'))) return 0;
            for (int k = 0; k < sizes[g]; k++)
            {
                if (p >= t.Length || !char.IsAsciiDigit(t[p])) return 0;
                buffer[n++] = t[p++];
            }
            if (p < t.Length && char.IsAsciiDigit(t[p])) return 0;
        }
        digits = new string(buffer, 0, n);
        return p;
    }

    public static bool IsCard(ReadOnlySpan<char> d)
    {
        bool known = d[0] == '4' || (d[0] == '3' && d[1] is '4' or '7') || (d[0] == '5' && d[1] is >= '1' and <= '5')
            || (d[0] == '2' && d[1] is >= '2' and <= '7') || (d[0] == '6' && d[1] is '0' or '2' or '5') || d.StartsWith("9792");
        if (!known) return false;
        int sum = 0;
        for (int k = 0; k < d.Length; k++)
        {
            int v = d[d.Length - 1 - k] - '0';
            if (k % 2 == 1 && (v *= 2) > 9) v -= 9;
            sum += v;
        }
        return sum % 10 == 0;
    }

    /// <summary>
    /// (+90|0090|90|0)? + 10 hane; gruplar 3-3-2-2, 3-3-4 ya da 3-7 olabilir. <paramref name="key"/> ulusal 10 hanedir,
    /// böylece aynı numaranın her yazılışı aynı yer tutucuyu alır.
    /// </summary>
    public static bool TryPhone(string t, int i, out int end, out string key, out bool mobile)
    {
        end = 0;
        key = "";
        mobile = false;
        Span<char> d = stackalloc char[14];
        Span<int> groups = stackalloc int[7];
        int n = 0, g = 0, p = i;
        while (true)
        {
            int before = n;
            while (p < t.Length && char.IsAsciiDigit(t[p]))
            {
                if (n == d.Length) return false;
                d[n++] = t[p++];
            }
            if (n == before || g == groups.Length) return false;
            groups[g++] = n;
            if (n >= 10 && IsPhone(d[..n], groups[..g], i > 0 && t[i - 1] == '(', out int prefix, out mobile))
            {
                end = p;
                key = new string(d[prefix..n]);
                return true;
            }
            if (n == 1 && p < t.Length && t[p] == '.') return false; // 0.5321234567 ondalık sayıdır
            int separators = 0;
            while (p < t.Length && separators < 2 && t[p] is ' ' or '-' or '.' or '(' or ')' or '/') { p++; separators++; }
            if (separators == 0) return false;
        }
    }

    private static bool IsPhone(ReadOnlySpan<char> d, ReadOnlySpan<int> groups, bool parenthesis, out int prefix, out bool mobile)
    {
        mobile = false;
        prefix = d.Length - 10;
        bool prefixOk = prefix switch
        {
            0 => true,
            1 => d[0] == '0',
            2 => d.StartsWith("90"),
            3 => d.StartsWith("900"),
            4 => d.StartsWith("0090"),
            _ => false,
        };
        if (!prefixOk) return false;

        bool at3 = false, at6 = false, at8 = false;
        foreach (int e in groups)
        {
            switch (e - prefix)
            {
                case <= 0 or 10: break;
                case 3: at3 = true; break;
                case 6: at6 = true; break;
                case 8: at8 = true; break;
                default: return false;
            }
        }
        if ((at6 && !at3) || (at8 && !at6)) return false;

        char first = d[prefix];
        if (first == '5') return mobile = true;
        if (first is < '2' or > '4') return false;
        // Ön eksiz sabit numara: yyyyMMddHH biçimindeki zamanla ve süre listeleriyle karışmasın.
        return prefix > 0 || parenthesis || (!at3 && !d.StartsWith("20"));
    }

    public static bool IsValidTckn(ReadOnlySpan<char> v)
    {
        if (v.Length != 11 || v[0] == '0') return false;
        int odd = 0, even = 0, sum = 0;
        for (int k = 0; k < 11; k++)
        {
            if (!char.IsAsciiDigit(v[k])) return false;
            int d = v[k] - '0';
            if (k < 10) sum += d;
            if (k < 9) { if (k % 2 == 0) odd += d; else even += d; }
        }
        return ((odd * 7 - even) % 10 + 10) % 10 == v[9] - '0' && sum % 10 == v[10] - '0';
    }
}
