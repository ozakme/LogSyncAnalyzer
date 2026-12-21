using LogSync.Core.Models;

namespace LogSync.Parsing.Extraction;

/// <summary>Seviye adları, logcat harfleri ve durum kodlarından <see cref="LogLevel"/> üretir.</summary>
public static class LevelDetector
{
    public static LogLevel FromName(string? name) => name?.Trim().ToUpperInvariant() switch
    {
        "FATAL" or "CRITICAL" or "EMERGENCY" or "ALERT" or "ASSERT" => LogLevel.Fatal,
        "ERROR" or "ERR" or "SEVERE" => LogLevel.Error,
        "WARNING" or "WARN" => LogLevel.Warning,
        "INFO" or "INFORMATION" or "NOTICE" or "CONFIG" or "START" or "STOP" => LogLevel.Info,
        "DEBUG" or "VERBOSE" or "FINE" => LogLevel.Debug,
        "TRACE" or "FINER" or "FINEST" => LogLevel.Trace,
        _ => LogLevel.Unknown
    };

    public static LogLevel FromLogcat(char c) => char.ToUpperInvariant(c) switch
    {
        'V' => LogLevel.Trace,
        'D' => LogLevel.Debug,
        'I' => LogLevel.Info,
        'W' => LogLevel.Warning,
        'E' => LogLevel.Error,
        'F' or 'A' => LogLevel.Fatal,
        _ => LogLevel.Unknown
    };

    /// <summary>Android log önceliği (2=V … 7=A).</summary>
    public static LogLevel FromAndroidPriority(int priority) => priority switch
    {
        <= 2 => LogLevel.Trace,
        3 => LogLevel.Debug,
        4 => LogLevel.Info,
        5 => LogLevel.Warning,
        6 => LogLevel.Error,
        _ => LogLevel.Fatal
    };

    public static LogLevel FromHttpStatus(int status) => status switch
    {
        >= 500 => LogLevel.Error,
        >= 400 => LogLevel.Warning,
        _ => LogLevel.Info
    };

    /// <summary>
    /// v4 DetermineLevel: kod biliniyorsa ona göre, bilinmiyorsa gövdede bariz hata işaretlerine göre.
    /// </summary>
    public static LogLevel FromStatus(string? statusCode, string? payload, LogLevel defaultLevel = LogLevel.Info)
    {
        if (!string.IsNullOrEmpty(statusCode))
        {
            string lower = statusCode.ToLowerInvariant();
            if (lower is "fail" or "error" or "general_error" || lower.Contains("exception")
                || lower.Contains("timeout") || lower.Contains("refused"))
                return LogLevel.Error;

            var digits = FirstNumber(lower);
            if (digits is { } sc)
            {
                if (sc >= 500) return LogLevel.Error;
                if (sc >= 400) return LogLevel.Warning;
                return defaultLevel;
            }
            return defaultLevel;
        }

        if (!string.IsNullOrWhiteSpace(payload)
            && (payload.Contains("\"fail\"", StringComparison.OrdinalIgnoreCase)
                || payload.Contains("\"error\"", StringComparison.OrdinalIgnoreCase)
                || payload.Contains("<Result>Fail</Result>", StringComparison.OrdinalIgnoreCase)
                || StatusCodeExtractor.FindExceptionName(payload) is not null))
            return LogLevel.Error;

        return defaultLevel;
    }

    public static LogLevel Max(LogLevel a, LogLevel b) => a >= b ? a : b;

    private static int? FirstNumber(string text)
    {
        int i = 0;
        while (i < text.Length && !char.IsAsciiDigit(text[i])) i++;
        if (i == text.Length) return null;
        int start = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]) && i - start < 9) i++;
        return int.Parse(text.AsSpan(start, i - start));
    }
}
