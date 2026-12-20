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

    /// <summary>Exchange'in iki tarafından en ağır seviye.</summary>
    public static LogLevel WorstLevel(LogExchange ex)
    {
        var a = ex.Request?.Level ?? LogLevel.Unknown;
        var b = ex.Response?.Level ?? LogLevel.Unknown;
        return a > b ? a : b;
    }

    public static string PairMethodText(PairingMethod m) => m switch
    {
        PairingMethod.SameRecord => "Aynı kayıt",
        PairingMethod.MessageIdRelatesTo => "MessageID ↔ RelatesTo",
        PairingMethod.ThreadAndOperation => "Thread + operasyon",
        PairingMethod.UrlOrder => "URL sırası",
        PairingMethod.BlockOrder => "Blok sırası",
        _ => "Eşleşme yok",
    };

    /// <summary>Satırdaki çift durumu: complete | req-only | res-only | single.</summary>
    public static string PairKind(LogExchange ex)
    {
        if (ex.IsComplete) return "complete";
        if (ex.Response is not null) return "res-only";
        return ex.Primary.Direction == LogDirection.Request ? "req-only" : "single";
    }

    public static string Title(LogExchange ex)
    {
        var p = ex.Request ?? ex.Response!;
        var op = p.Operation ?? ex.Response?.Operation;
        if (!string.IsNullOrWhiteSpace(op) && !string.IsNullOrWhiteSpace(p.Endpoint) && !p.Endpoint.Contains(op, StringComparison.OrdinalIgnoreCase))
            return $"{op} · {p.Endpoint}";
        return op ?? p.Endpoint ?? p.Tag ?? p.Summary;
    }

    public static string? Status(LogExchange ex) => ex.Response?.StatusCode ?? ex.Request?.StatusCode;
}
