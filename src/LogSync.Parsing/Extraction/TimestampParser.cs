using System.Globalization;
using System.Text.RegularExpressions;

namespace LogSync.Parsing.Extraction;

/// <summary>
/// Zaman damgası çözümleyici. Kaynakta saat dilimi varsa korunur; yoksa o tarihteki yerel
/// saat dilimi ofseti kullanılır. Çözülemeyen değer için false döner (asla "şimdi" uydurulmaz).
/// </summary>
public static partial class TimestampParser
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // WebLogic/Java'nın bastığı kısaltmalar. EET/EEST bilerek yok: eski saat dilimi verisiyle çalışan
    // sunucular Türkiye yerel saatini EET etiketiyle basıyor (yanındaki etiketsiz satırla aynı saat); yerel kabul edilir.
    private static readonly Dictionary<string, TimeSpan> ZoneAbbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UTC"] = TimeSpan.Zero, ["GMT"] = TimeSpan.Zero, ["Z"] = TimeSpan.Zero,
        ["WET"] = TimeSpan.Zero, ["WEST"] = TimeSpan.FromHours(1),
        ["CET"] = TimeSpan.FromHours(1), ["CEST"] = TimeSpan.FromHours(2),
        ["TRT"] = TimeSpan.FromHours(3), ["MSK"] = TimeSpan.FromHours(3),
    };

    private static readonly string[] LocalFormats =
    [
        "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm", "yyyy-MM-dd",
        "yyyy/MM/dd HH:mm:ss.FFFFFFF", "yyyy.MM.dd HH:mm:ss.FFFFFFF",
        "dd.MM.yyyy HH:mm:ss.FFFFFFF", "dd/MM/yyyy HH:mm:ss.FFFFFFF", "dd-MM-yyyy HH:mm:ss.FFFFFFF",
        "dd.MM.yyyy HH:mm", "dd.MM.yyyy",
    ];

    [GeneratedRegex(@"(\d{1,2}:\d{2}:\d{2}),(\d{1,7})", RegexOptions.CultureInvariant, 250)]
    private static partial Regex CommaFractionRegex();

    // Sonda "+0300", "+03:00", "+03", "Z", "GMT+03:00", "UTC" ya da kısaltma.
    [GeneratedRegex(@"^(?<dt>.*?\d)\s*(?:(?<z>Z)|(?:GMT|UTC)?(?<sign>[+-])(?<hh>\d{2}):?(?<mm>\d{2})?|(?<abbr>[A-Z]{2,5}))$",
        RegexOptions.CultureInvariant, 250)]
    private static partial Regex TrailingZoneRegex();

    // WebLogic: "Feb 19, 2026 2:08:58,083 PM EET"
    [GeneratedRegex(@"^(?<mon>[A-Za-z]{3})\s+(?<d>\d{1,2}),\s*(?<y>\d{4})\s+(?<h>\d{1,2}):(?<mi>\d{2}):(?<s>\d{2})(?:[,.](?<f>\d{1,7}))?\s*(?<ampm>AM|PM)?\s*(?<z>[A-Za-z]{2,5}|[+-]\d{2}:?\d{2})?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 250)]
    private static partial Regex WebLogicRegex();

    // Java Date.toString: "Sun Mar 01 20:24:53 GMT+03:00 2026"
    [GeneratedRegex(@"^[A-Za-z]{3}\s+(?<mon>[A-Za-z]{3})\s+(?<d>\d{1,2})\s+(?<t>\d{2}:\d{2}:\d{2})\s+(?<z>\S+)\s+(?<y>\d{4})$",
        RegexOptions.CultureInvariant, 250)]
    private static partial Regex JavaDateRegex();

    /// <summary>Saat dilimi bilgisi olmayan zamanı o tarihteki yerel ofsetle döndürür.</summary>
    public static DateTimeOffset FromLocal(DateTime value)
    {
        var unspecified = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        TimeSpan offset;
        try { offset = TimeZoneInfo.Local.GetUtcOffset(unspecified); }
        catch (ArgumentException) { offset = TimeZoneInfo.Local.BaseUtcOffset; }
        return new DateTimeOffset(unspecified, offset);
    }

    /// <summary>Unix zamanı; 10^11'den büyükse milisaniye kabul edilir. Yerel ofsete çevrilir.</summary>
    public static DateTimeOffset? FromUnix(long value)
    {
        try
        {
            var utc = value > 100_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(value)
                : DateTimeOffset.FromUnixTimeSeconds(value);
            return utc.ToOffset(TimeZoneInfo.Local.GetUtcOffset(utc.UtcDateTime));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static DateTimeOffset? Parse(string? text) => TryParse(text, out var v) ? v : null;

    public static bool TryParse(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Trim('[', ']', '<', '>').Trim();
        if (s.Length < 8 || s.Length > 64 || !ContainsYear(s)) return false;

        try
        {
            if (char.IsAsciiLetter(s[0]))
            {
                if (TryParseWebLogic(s, out value)) return true;
                if (TryParseJavaDate(s, out value)) return true;
                // RFC 1123: "Wed, 09 Jul 2025 12:46:08 GMT"
                if (DateTimeOffset.TryParseExact(s, "r", Inv, DateTimeStyles.None, out value)) return true;
                return false;
            }

            if (s.Contains(',')) s = CommaFractionRegex().Replace(s, "$1.$2");

            TimeSpan? offset = null;
            var zm = TrailingZoneRegex().Match(s);
            if (zm.Success && zm.Groups["dt"].Value.Contains(':'))
            {
                offset = ZoneOffset(zm);
                if (offset is not null || zm.Groups["abbr"].Value.ToUpperInvariant() is "EET" or "EEST") s = zm.Groups["dt"].Value;
            }

            if (!TryParseLocalDateTime(s, out var dt)) return false;
            value = offset is { } o ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), o) : FromLocal(dt);
            return true;
        }
        catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>"MM-dd HH:mm:ss.fff" (logcat) + verilen yıl → yerel zaman.</summary>
    public static bool TryParseMonthDay(string monthDay, string time, int year, out DateTimeOffset value)
    {
        value = default;
        if (!DateTime.TryParseExact($"{year:D4}-{monthDay} {time}", "yyyy-MM-dd HH:mm:ss.FFFFFFF", Inv,
                DateTimeStyles.None, out var dt))
            return false;
        value = FromLocal(dt);
        return true;
    }

    private static bool TryParseLocalDateTime(string s, out DateTime dt)
    {
        s = s.Trim();
        if (DateTime.TryParseExact(s, LocalFormats, Inv, DateTimeStyles.AllowWhiteSpaces, out dt)) return true;
        return DateTime.TryParse(s, Inv, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.NoCurrentDateDefault, out dt)
               && dt.Year > 1;
    }

    private static TimeSpan? ZoneOffset(Match zm)
    {
        if (zm.Groups["z"].Success) return TimeSpan.Zero;
        if (zm.Groups["sign"].Success)
        {
            int hh = int.Parse(zm.Groups["hh"].Value, Inv);
            int mm = zm.Groups["mm"].Success ? int.Parse(zm.Groups["mm"].Value, Inv) : 0;
            if (hh > 14 || mm > 59) return null;
            var off = new TimeSpan(hh, mm, 0);
            return zm.Groups["sign"].Value == "-" ? -off : off;
        }
        if (zm.Groups["abbr"].Success && ZoneAbbreviations.TryGetValue(zm.Groups["abbr"].Value, out var abbr)) return abbr;
        return null;
    }

    private static bool TryParseWebLogic(string s, out DateTimeOffset value)
    {
        value = default;
        var m = WebLogicRegex().Match(s);
        if (!m.Success) return false;
        if (!DateTime.TryParseExact($"{m.Groups["mon"].Value} {m.Groups["d"].Value} {m.Groups["y"].Value}", "MMM d yyyy",
                Inv, DateTimeStyles.None, out var date))
            return false;
        int h = int.Parse(m.Groups["h"].Value, Inv);
        if (m.Groups["ampm"].Success)
        {
            bool pm = m.Groups["ampm"].Value.Equals("PM", StringComparison.OrdinalIgnoreCase);
            if (h == 12) h = pm ? 12 : 0;
            else if (pm) h += 12;
        }
        if (h > 23) return false;
        var dt = date.Add(new TimeSpan(h, int.Parse(m.Groups["mi"].Value, Inv), int.Parse(m.Groups["s"].Value, Inv)))
            .AddTicks(FractionTicks(m.Groups["f"].Value));
        value = WithZone(dt, m.Groups["z"].Success ? m.Groups["z"].Value : null);
        return true;
    }

    private static bool TryParseJavaDate(string s, out DateTimeOffset value)
    {
        value = default;
        var m = JavaDateRegex().Match(s);
        if (!m.Success) return false;
        if (!DateTime.TryParseExact($"{m.Groups["y"].Value}-{m.Groups["mon"].Value}-{m.Groups["d"].Value} {m.Groups["t"].Value}",
                "yyyy-MMM-d HH:mm:ss", Inv, DateTimeStyles.None, out var dt))
            return false;
        value = WithZone(dt, m.Groups["z"].Value);
        return true;
    }

    private static DateTimeOffset WithZone(DateTime dt, string? zone)
    {
        dt = DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
        if (!string.IsNullOrEmpty(zone))
        {
            if (ZoneAbbreviations.TryGetValue(zone, out var abbr)) return new DateTimeOffset(dt, abbr);
            var z = zone.StartsWith("GMT", StringComparison.OrdinalIgnoreCase) || zone.StartsWith("UTC", StringComparison.OrdinalIgnoreCase)
                ? zone[3..]
                : zone;
            if (z.Length >= 3 && (z[0] == '+' || z[0] == '-')
                && int.TryParse(z.AsSpan(1, 2), NumberStyles.None, Inv, out int hh))
            {
                var rest = z.AsSpan(3).TrimStart(':');
                int mm = rest.Length >= 2 && int.TryParse(rest[..2], NumberStyles.None, Inv, out int m2) ? m2 : 0;
                var off = new TimeSpan(hh, mm, 0);
                if (hh <= 14) return new DateTimeOffset(dt, z[0] == '-' ? -off : off);
            }
        }
        return FromLocal(dt);
    }

    private static long FractionTicks(string fraction)
    {
        if (string.IsNullOrEmpty(fraction)) return 0;
        var padded = fraction.Length >= 7 ? fraction[..7] : fraction.PadRight(7, '0');
        return long.Parse(padded, Inv);
    }

    private static bool ContainsYear(string s)
    {
        int run = 0;
        foreach (char c in s)
        {
            run = char.IsAsciiDigit(c) ? run + 1 : 0;
            if (run == 4) return true;
        }
        return false;
    }
}
