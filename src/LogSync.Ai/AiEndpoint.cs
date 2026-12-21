using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace LogSync.Ai;

/// <summary>
/// Doğrulanmış sunucu adresi. https zorunludur; http yalnız bu bilgisayar ya da özel ağ için kabul edilir ve
/// alan adı kullanılıyorsa çözülen IP bağlantı anında ayrıca denetlenir (<see cref="LlmClient"/>).
/// </summary>
public sealed class AiEndpoint
{
    private static readonly string[] SecretQueryNames = ["key", "token", "secret", "password", "sig", "auth"];
    private readonly Uri _base;

    private AiEndpoint(Uri uri) => _base = uri;

    public bool IsPlainHttp => _base.Scheme == Uri.UriSchemeHttp;
    public string Host => _base.IsDefaultPort ? _base.Host : $"{_base.Host}:{_base.Port}";
    public string Origin => _base.GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    public string? Warning => IsPlainHttp
        ? "Bağlantı şifresiz (http): anahtar ve log metni ağda açık gider. Yalnız bu bilgisayar ya da kurum içi ağ için kullanın."
        : null;

    public static bool TryParse(string? text, [NotNullWhen(true)] out AiEndpoint? endpoint, [NotNullWhen(false)] out string? error)
    {
        endpoint = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text)) error = "Sunucu adresi boş.";
        else if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0
                 || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            error = "Adres https:// ile başlayan tam bir adres olmalı.";
        else if (uri.UserInfo.Length > 0) error = "Adreste kullanıcı adı ya da şifre olamaz.";
        else if (uri.Fragment.Length > 0) error = "Adreste # bölümü olamaz.";
        else if (HasSecretQuery(uri)) error = "Anahtarı adrese yazmayın; anahtar alanını kullanın.";
        else if (uri.Scheme == Uri.UriSchemeHttp && IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && !IsPrivate(ip))
            error = "http yalnız bu bilgisayar ya da özel ağ adresleri için kullanılabilir; https yazın.";
        else endpoint = new AiEndpoint(uri);
        return endpoint is not null;
    }

    private static bool HasSecretQuery(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Any(p => SecretQueryNames.Any(s => p.Split('=')[0].Contains(s, StringComparison.OrdinalIgnoreCase)));

    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public Uri ChatUri(AiProvider provider)
    {
        var path = _base.AbsolutePath.TrimEnd('/');
        return WithPath(provider == AiProvider.Anthropic
            ? path.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase) ? path : AnthropicRoot(path) + "/messages"
            : path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? path : OpenAiRoot(path) + "/chat/completions");
    }

    public Uri ModelsUri(AiProvider provider)
    {
        var path = _base.AbsolutePath.TrimEnd('/');
        return WithPath(provider == AiProvider.Anthropic
            ? AnthropicRoot(Without(path, "/messages")) + "/models"
            : OpenAiRoot(Without(path, "/chat/completions")) + "/models");
    }

    private static string AnthropicRoot(string path) =>
        path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? path : path + "/v1";

    private static string OpenAiRoot(string path) => path.Length == 0 ? "/v1" : path;

    private static string Without(string path, string suffix) =>
        path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? path[..^suffix.Length] : path;

    private Uri WithPath(string path) => new UriBuilder(_base) { Path = path }.Uri;
}
