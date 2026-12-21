namespace LogSync.Ai;

public enum AiErrorKind
{
    Settings, InsecureAddress, BadRequest, Unauthorized, Forbidden, NotFound, RateLimited, TooLarge, Server,
    Redirect, Timeout, Tls, Proxy, Connection, Interrupted, Protocol, Masking,
}

/// <summary>Kullanıcıya gösterilebilir hata. İleti anahtar, log metni ya da sunucu yanıtı içermez.</summary>
public sealed class AiException(AiErrorKind kind, string message) : Exception(message)
{
    public AiErrorKind Kind { get; } = kind;
}
