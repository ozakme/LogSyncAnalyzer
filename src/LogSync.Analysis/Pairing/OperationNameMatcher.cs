using LogSync.Core.Models;

namespace LogSync.Analysis.Pairing;

/// <summary>
/// Request ve response operasyon adlarının uyumluluğu.
/// Uyumlu: <c>X↔XResponse</c>, <c>XRequest↔XResponse</c>, <c>XRequestMessage↔XResponseMessage</c>,
/// <c>X↔XResult</c>, <c>XRequest↔XRequestResponse</c>, ayrıca iki tarafta aynı ad.
/// Büyük/küçük harf duyarsızdır; <c>ns:X</c>, <c>{uri}X</c>, <c>http://.../IService/X</c>,
/// <c>Namespace.Class.X</c> gibi önekler atılır.
/// </summary>
public static class OperationNameMatcher
{
    private static readonly string[] RequestSuffixes = ["requestmessage", "request"];
    private static readonly string[] ResponseSuffixes = ["responsemessage", "response", "result"];

    /// <summary>
    /// Eşleştirme anahtarı: öneksiz, küçük harf, yöne özgü son ek atılmış ad.
    /// İki tarafın anahtarı eşitse adlar uyumludur. Ad boşsa ya da yön None ise null.
    /// </summary>
    public static string? Normalize(string? operation, LogDirection direction)
    {
        if (direction == LogDirection.None || string.IsNullOrWhiteSpace(operation))
            return null;

        var name = StripPrefix(operation.AsSpan().Trim());
        if (name.IsEmpty) return null;

        var lower = name.ToString().ToLowerInvariant();
        if (direction == LogDirection.Request)
            return StripSuffix(lower, RequestSuffixes);

        // XRequestResponse → XRequest → X: request tarafı "XRequest" olarak loglanmış olabilir.
        var baseName = StripSuffix(lower, ResponseSuffixes);
        return baseName.Length < lower.Length ? StripSuffix(baseName, RequestSuffixes) : baseName;
    }

    public static bool AreCompatible(string? requestOperation, string? responseOperation)
    {
        var req = Normalize(requestOperation, LogDirection.Request);
        var resp = Normalize(responseOperation, LogDirection.Response);
        return req is not null && resp is not null && string.Equals(req, resp, StringComparison.Ordinal);
    }

    private static ReadOnlySpan<char> StripPrefix(ReadOnlySpan<char> name)
    {
        // Sondaki ayraçlar ("X/" gibi) adı boşaltmasın.
        name = name.TrimEnd("/:.}");
        int cut = name.LastIndexOfAny(":/}.");
        return cut >= 0 ? name[(cut + 1)..] : name;
    }

    private static string StripSuffix(string name, string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                return name[..^suffix.Length];
        }
        return name;
    }
}
