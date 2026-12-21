using System.Text;
using System.Text.RegularExpressions;
using LogSync.Core.Models;

namespace LogSync.Parsing.Internal;

/// <summary>OkHttp HttpLoggingInterceptor satır biçimleri (düz dosyada ve logcat mesajı içinde).</summary>
internal static partial class OkHttpLines
{
    [GeneratedRegex(@"^-->\s+(GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS|TRACE|CONNECT)\s+(\S+)", RegexOptions.CultureInvariant, 250)]
    public static partial Regex RequestStart();

    [GeneratedRegex(@"^<--\s+(\d{3})(?:\s+(.*?))?\s+(\S+://\S+)(?:\s+\((\d+)\s*ms[^)]*\))?\s*$", RegexOptions.CultureInvariant, 250)]
    public static partial Regex ResponseStart();

    [GeneratedRegex(@"^<--\s+HTTP FAILED:?\s*(.*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 250)]
    public static partial Regex Failed();

    /// <summary>Netmera vb. kütüphanelerin eklediği kutu çizgilerini ve baştaki boşlukları atar.</summary>
    public static string StripDecoration(string message)
    {
        int i = 0;
        while (i < message.Length && (char.IsWhiteSpace(message[i]) || message[i] is >= '\u2500' and <= '\u257F')) i++;
        return i == 0 ? message : message[i..];
    }

    public static bool IsStart(string msg)
        => msg.StartsWith("-->", StringComparison.Ordinal) && !msg.StartsWith("--> END", StringComparison.Ordinal)
           || msg.StartsWith("<--", StringComparison.Ordinal) && !msg.StartsWith("<-- END", StringComparison.Ordinal);

    public static HttpBlock? TryStart(string msg)
    {
        if (msg.Length < 5 || (msg[0] != '-' && msg[0] != '<')) return null;
        var req = RequestStart().Match(msg);
        if (req.Success)
            return new HttpBlock(LogDirection.Request) { Method = req.Groups[1].Value.ToUpperInvariant(), Url = req.Groups[2].Value };
        var resp = ResponseStart().Match(msg);
        if (resp.Success)
        {
            return new HttpBlock(LogDirection.Response)
            {
                Status = resp.Groups[1].Value,
                Url = resp.Groups[3].Value,
                DurationMs = long.TryParse(resp.Groups[4].Value, out var ms) ? ms : null,
            };
        }
        var failed = Failed().Match(msg);
        if (failed.Success) return new HttpBlock(LogDirection.Response) { Status = "FAILED", Failed = true };
        return null;
    }
}

/// <summary>Bir OkHttp request ya da response bloğu (başlangıç satırından END satırına kadar).</summary>
internal sealed class HttpBlock(LogDirection direction)
{
    public LogDirection Direction { get; } = direction;
    public string? Method { get; init; }
    public string? Url { get; set; }
    public string? Status { get; init; }
    public long? DurationMs { get; init; }
    public bool Failed { get; init; }
    public StringBuilder Body { get; } = new();
    public int LineCount { get; private set; }
    public bool Ended { get; private set; }

    public void Append(string line)
    {
        if (Body.Length > 0) Body.Append('\n');
        Body.Append(line);
        LineCount++;
    }

    /// <summary>Mesaj bu bloğun END satırıysa true (satır yine de gövdeye eklenmelidir).</summary>
    public bool IsEnd(string msg)
    {
        bool end = Direction == LogDirection.Request
            ? msg.StartsWith("--> END", StringComparison.Ordinal)
            : msg.StartsWith("<-- END", StringComparison.Ordinal);
        if (end) Ended = true;
        return end;
    }
}
