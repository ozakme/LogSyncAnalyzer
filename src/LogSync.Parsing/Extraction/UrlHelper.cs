namespace LogSync.Parsing.Extraction;

public static class UrlHelper
{
    /// <summary>Sorgu ve fragmanı atılmış URL.</summary>
    public static string? StripQuery(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = url.Trim();
        int cut = url.IndexOfAny(['?', '#']);
        return cut >= 0 ? url[..cut] : url;
    }

    /// <summary>URL'nin yolu ("/a/b"); mutlak URL değilse sorgusuz hali.</summary>
    public static string? PathOf(string? url)
    {
        var stripped = StripQuery(url);
        if (stripped is null) return null;
        return Uri.TryCreate(stripped, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "net.tcp" or "net.pipe"
            ? uri.AbsolutePath
            : stripped;
    }

    /// <summary>Yolun son anlamlı parçası.</summary>
    public static string? LastSegment(string? url)
    {
        var path = PathOf(url);
        if (string.IsNullOrEmpty(path)) return null;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : null;
    }
}
