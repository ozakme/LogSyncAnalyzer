using LogSync.Core.Models;

namespace LogSync.Analysis.Search;

/// <summary>
/// "Bu kaynağı gizle / yalnız bunu göster" için kaydın kaynağı: düz logda sınıf/etiket, istek ve cevapta adres.
/// Cevap isteğinin kaynağını taşır; böylece çift birlikte gizlenir ya da birlikte kalır.
/// </summary>
public static class EntrySource
{
    public static string? Of(LogEntry entry, LogExchange exchange)
    {
        var e = exchange.IsComplete ? exchange.Request! : entry;
        var source = e.Direction == LogDirection.None
            ? e.Tag ?? e.Operation ?? e.Endpoint
            : e.Endpoint ?? e.Operation ?? e.Tag;
        return string.IsNullOrWhiteSpace(source) ? null : source;
    }
}
