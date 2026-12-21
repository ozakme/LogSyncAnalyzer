using LogSync.Analysis.Pairing;
using LogSync.Core.Models;

namespace LogSync.App.Components.Shared;

/// <summary>Arayüzde ortak biçimlendirme yardımcıları.</summary>
public static class Display
{
    public static string Time(DateTimeOffset? ts) =>
        ts is { } t ? t.ToLocalTime().ToString("HH:mm:ss.fff") : "—";

    public static string DateTime(DateTimeOffset? ts) =>
        ts is { } t ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss.fff (zzz)") : "Zaman bilinmiyor";

    public static string Duration(TimeSpan? d) => d switch
    {
        null => "",
        { TotalMilliseconds: < 1000 } x => $"{x.TotalMilliseconds:0} ms",
        { TotalSeconds: < 60 } x => $"{x.TotalSeconds:0.0} sn",
        var x => $"{(int)x.Value.TotalMinutes} dk {x.Value.Seconds} sn",
    };

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
    };

    public static string Count(int n) => n.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));

    public static string LevelClass(LogLevel level) => level switch
    {
        LogLevel.Fatal or LogLevel.Error => "lv-error",
        LogLevel.Warning => "lv-warn",
        LogLevel.Debug or LogLevel.Trace => "lv-debug",
        _ => "lv-info",
    };

    public static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Fatal => "FATAL",
        LogLevel.Error => "ERROR",
        LogLevel.Warning => "WARN",
        LogLevel.Info => "INFO",
        LogLevel.Debug => "DEBUG",
        LogLevel.Trace => "TRACE",
        _ => "—",
    };

    public static string PairMethodText(PairingMethod m) => m switch
    {
        PairingMethod.SameRecord => "Aynı kayıt",
        PairingMethod.MessageIdRelatesTo => "MessageID ↔ RelatesTo",
        PairingMethod.ThreadAndOperation => "Thread + operasyon",
        PairingMethod.UrlOrder => "URL sırası",
        PairingMethod.BlockOrder => "Blok sırası",
        PairingMethod.Manual => "Elle seçildi",
        _ => "Eşleşme yok",
    };

    /// <summary>Kaydı eşi olmadan, tek başına gösteren exchange.</summary>
    public static LogExchange Single(LogEntry e) =>
        e.Direction == LogDirection.Response ? new LogExchange { Response = e } : new LogExchange { Request = e };

    /// <summary>Kaydın yön etiketi: (css sınıfı, metin).</summary>
    public static (string Css, string Text) Direction(LogEntry e) => e.Direction switch
    {
        LogDirection.Request => ("req", "REQ"),
        LogDirection.Response => ("res", "RES"),
        _ => ("", "LOG"),
    };

    public static string Delay(TimeSpan? d) => d switch
    {
        null => "süre bilinmiyor",
        { Ticks: < 0 } x => "-" + Duration(x.Negate()),
        var x => "+" + Duration(x),
    };

    public static string Reasons(PairCandidate c)
    {
        var r = c.Reasons;
        var parts = new List<string>();
        if (r.HasFlag(CandidateReasons.SameKey)) parts.Add("aynı mesaj kimliği");
        if (r.HasFlag(CandidateReasons.Operation)) parts.Add("aynı operasyon");
        if (r.HasFlag(CandidateReasons.Endpoint)) parts.Add("aynı adres");
        if (r.HasFlag(CandidateReasons.Thread)) parts.Add("aynı thread");
        if (r.HasFlag(CandidateReasons.Identifier)) parts.Add("ortak TCKN/GSM/GUID");
        return parts.Count > 0 ? string.Join(" · ", parts) : c.Delay is null ? "yalnız dosyadaki sırası yakın" : "yalnız zamanı yakın";
    }

    public static string Title(LogExchange ex)
    {
        var p = ex.Request ?? ex.Response!;
        var op = p.Operation ?? ex.Response?.Operation;
        if (!string.IsNullOrWhiteSpace(op) && !string.IsNullOrWhiteSpace(p.Endpoint) && !p.Endpoint.Contains(op, StringComparison.OrdinalIgnoreCase))
            return $"{op} · {p.Endpoint}";
        return op ?? p.Endpoint ?? ShortTag(p.Tag) ?? p.Summary;
    }

    /// <summary>"tr.com.x.SysUtilDao" → "SysUtilDao"; dar sütunda paket adı sınıfı gizlemesin.</summary>
    public static string Source(string source) => ShortTag(source)!;

    private static string? ShortTag(string? tag)
    {
        if (tag is null) return null;
        int dot = tag.LastIndexOf('.');
        return dot > 0 && dot + 1 < tag.Length && char.IsUpper(tag[dot + 1]) && !tag.Contains(' ') ? tag[(dot + 1)..] : tag;
    }

    public static string? Status(LogExchange ex) => ex.Response?.StatusCode ?? ex.Request?.StatusCode;
}
