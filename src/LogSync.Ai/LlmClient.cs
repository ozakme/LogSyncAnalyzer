using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LogSync.Ai;

public sealed record LlmMessage(bool FromUser, string Text);

public sealed record LlmRequest(string System, IReadOnlyList<LlmMessage> Messages, int MaxTokens);

public enum LlmFinish { Completed, MaxTokens, Refused }

/// <summary>Akış parçası: metin, "model düşünüyor" bilgisi ya da (yalnız son parçada) bitiş nedeni.</summary>
public sealed record LlmChunk(string Text, bool Thinking = false, LlmFinish? Finish = null);

/// <summary>
/// Anthropic Messages ve OpenAI uyumlu chat completions istemcisi. Yönlendirme izlemez, TLS denetimi kapatılamaz,
/// 429/5xx'te en çok bir kez yeniden dener. Hiçbir şeyi günlüğe yazmaz.
/// </summary>
public sealed partial class LlmClient : IDisposable
{
    private const string AnthropicVersion = "2026-10-21";
    private const string FallbackBeta = "server-side-fallback-2026-07-01";
    private static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Güvenlik sınıflandırıcısı reddederse sunucu tarafında önerilen modele geçebilen modeller.
    private static readonly HashSet<string> FallbackModels =
        ["claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5", "claude-fable-5-2", "claude-fable-5-1"];

    private readonly Lazy<HttpClient> _https;
    private readonly Lazy<HttpClient> _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public LlmClient(HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _https = new(() => Create(handler ?? CreateHandler(plainHttp: false)));
        _http = new(() => Create(handler ?? CreateHandler(plainHttp: true)));
        _delay = delay ?? Task.Delay;
    }

    private static HttpClient Create(HttpMessageHandler handler) => new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public static SocketsHttpHandler CreateHandler(bool plainHttp)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            // Şifresiz istek vekil sunucuya açık gitmesin; yalnız doğrudan özel ağ adresine bağlanılır.
            UseProxy = !plainHttp,
            DefaultProxyCredentials = plainHttp ? null : CredentialCache.DefaultCredentials,
            ActivityHeadersPropagator = null,
        };
        if (plainHttp) handler.ConnectCallback = async (ctx, ct) => await ConnectPrivateAsync(ctx.DnsEndPoint, ct).ConfigureAwait(false);
        return handler;
    }

    private static async Task<Stream> ConnectPrivateAsync(DnsEndPoint target, CancellationToken ct)
    {
        var addresses = PrivateOnly(await Dns.GetHostAddressesAsync(target.Host, ct).ConfigureAwait(false));
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, target.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static IPAddress[] PrivateOnly(IEnumerable<IPAddress> addresses)
    {
        var allowed = addresses.Where(AiEndpoint.IsPrivate).ToArray();
        return allowed.Length > 0 ? allowed : throw new AiException(AiErrorKind.InsecureAddress,
            "Bu http adresi özel ağda değil; hiçbir şey gönderilmedi. https kullanın.");
    }

    // ── İstekler ──

    public async IAsyncEnumerable<LlmChunk> StreamAsync(AiSettings settings, string? apiKey, LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        settings = settings.Normalized();
        var endpoint = Endpoint(settings, apiKey);
        if (settings.Model.Length == 0) throw new AiException(AiErrorKind.Settings, "Model adı boş.");

        var uri = endpoint.ChatUri(settings.Provider);
        var body = JsonSerializer.SerializeToUtf8Bytes(settings.Provider == AiProvider.Anthropic
            ? AnthropicBody(settings, request, uri)
            : OpenAiBody(settings, request, uri), Json);

        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        using var response = await SendAsync(() => Message(HttpMethod.Post, uri, settings, apiKey, body), idle, timeout, ct).ConfigureAwait(false);

        Stream stream;
        try
        {
            stream = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (Translate(ex, ct) is { } mapped)
        {
            throw mapped;
        }

        using var reader = new SseReader(stream);
        LlmFinish? finish = null;
        bool done = false;
        while (!done)
        {
            SseEvent? ev;
            idle.CancelAfter(timeout);
            try
            {
                ev = await reader.ReadAsync(idle.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (Translate(ex, ct) is { } mapped)
            {
                throw mapped;
            }

            if (ev is null)
            {
                // Bazı OpenAI uyumlu sunucular [DONE] yollamadan kapatır; bitiş nedeni geldiyse yanıt tamdır.
                if (finish is null) throw new AiException(AiErrorKind.Interrupted, "Bağlantı yanıt bitmeden kesildi.");
                break;
            }
            if (ev.Value.Data == "[DONE]") break;

            var chunks = settings.Provider == AiProvider.Anthropic
                ? ParseAnthropic(ev.Value.Data, ref finish, ref done)
                : ParseOpenAi(ev.Value.Data, ref finish);
            foreach (var chunk in chunks) yield return chunk;
        }
        yield return new LlmChunk("", Finish: finish ?? LlmFinish.Completed);
    }

    /// <summary>Log içermeyen çok küçük bir istekle adres, anahtar ve modeli dener.</summary>
    public async Task TestAsync(AiSettings settings, string? apiKey, CancellationToken ct = default)
    {
        var request = new LlmRequest("Bağlantı denemesi.", [new LlmMessage(true, "Yalnız \"tamam\" yaz.")], 256);
        await foreach (var _ in StreamAsync(settings, apiKey, request, ct).ConfigureAwait(false)) { }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(AiSettings settings, string? apiKey, CancellationToken ct = default)
    {
        settings = settings.Normalized();
        var uri = Endpoint(settings, apiKey).ModelsUri(settings.Provider);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var response = await SendAsync(() => Message(HttpMethod.Get, uri, settings, apiKey, null), idle,
            TimeSpan.FromSeconds(settings.TimeoutSeconds), ct).ConfigureAwait(false);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: idle.Token).ConfigureAwait(false);
            return Prop(doc.RootElement, "data") is { ValueKind: JsonValueKind.Array } data
                ? data.EnumerateArray().Select(m => Str(m, "id")).OfType<string>().Where(id => id.Length is > 0 and < 200).Take(1000).ToList()
                : throw NotUnderstood();
        }
        catch (JsonException)
        {
            throw NotUnderstood();
        }
        catch (Exception ex) when (Translate(ex, ct) is { } mapped)
        {
            throw mapped;
        }
    }

    private static AiException NotUnderstood() =>
        new(AiErrorKind.Protocol, "Sunucunun yanıtı anlaşılamadı. Sağlayıcı seçimini ve adresi denetleyin.");

    private static AiEndpoint Endpoint(AiSettings settings, string? apiKey)
    {
        if (!AiEndpoint.TryParse(settings.BaseUrl, out var endpoint, out var error)) throw new AiException(AiErrorKind.Settings, error);
        if (string.IsNullOrEmpty(apiKey))
        {
            if (settings.Provider == AiProvider.Anthropic) throw new AiException(AiErrorKind.Settings, "API anahtarı girilmemiş.");
        }
        else if (apiKey.Any(c => c is <= ' ' or > '~'))
            throw new AiException(AiErrorKind.Settings, "API anahtarında boşluk ya da geçersiz karakter var.");
        return endpoint;
    }

    private static bool UsesFallback(AiSettings s, Uri uri) =>
        uri.Host.Equals("api.anthropic.com", StringComparison.OrdinalIgnoreCase) && FallbackModels.Contains(s.Model);

    private static HttpRequestMessage Message(HttpMethod method, Uri uri, AiSettings settings, string? apiKey, byte[]? body)
    {
        var message = new HttpRequestMessage(method, uri);
        if (settings.Provider == AiProvider.Anthropic)
        {
            message.Headers.TryAddWithoutValidation("x-api-key", apiKey);
            message.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
            if (body is not null && UsesFallback(settings, uri)) message.Headers.TryAddWithoutValidation("anthropic-beta", FallbackBeta);
        }
        else if (!string.IsNullOrEmpty(apiKey))
        {
            if (settings.AuthHeader == AiAuthHeader.ApiKey) message.Headers.TryAddWithoutValidation("api-key", apiKey);
            else message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
        }
        if (body is not null)
        {
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            message.Content = new ByteArrayContent(body);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        return message;
    }

    // temperature gibi örnekleme ayarları bilerek yok: güncel Anthropic sürümü 400 döndürüyor.
    private static JsonObject AnthropicBody(AiSettings settings, LlmRequest request, Uri uri)
    {
        var body = new JsonObject
        {
            ["model"] = settings.Model,
            ["max_tokens"] = request.MaxTokens,
            ["stream"] = true,
            ["system"] = request.System,
            ["messages"] = Messages(request.Messages),
        };
        if (UsesFallback(settings, uri)) body["fallbacks"] = "default";
        return body;
    }

    private static JsonObject OpenAiBody(AiSettings settings, LlmRequest request, Uri uri)
    {
        var messages = Messages(request.Messages);
        messages.Insert(0, new JsonObject { ["role"] = "system", ["content"] = request.System });
        // OpenAI/Azure'un yeni modelleri max_tokens'ı reddediyor; vLLM, Ollama gibi sunucular ise onu bekliyor.
        bool cloud = uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".openai.azure.com", StringComparison.OrdinalIgnoreCase);
        return new JsonObject
        {
            ["model"] = settings.Model,
            [cloud ? "max_completion_tokens" : "max_tokens"] = request.MaxTokens,
            ["stream"] = true,
            ["messages"] = messages,
        };
    }

    private static JsonArray Messages(IReadOnlyList<LlmMessage> messages) =>
        new(messages.Select(m => (JsonNode)new JsonObject { ["role"] = m.FromUser ? "user" : "assistant", ["content"] = m.Text }).ToArray());

    // ── Gönderim ve hata çevirisi ──

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> create, CancellationTokenSource idle, TimeSpan timeout, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            HttpResponseMessage response;
            idle.CancelAfter(timeout);
            using (var message = create())
            {
                var client = message.RequestUri!.Scheme == Uri.UriSchemeHttp ? _http.Value : _https.Value;
                try
                {
                    response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (Translate(ex, ct) is { } mapped)
                {
                    throw mapped;
                }
            }
            if (response.IsSuccessStatusCode) return response;

            using (response)
            {
                int status = (int)response.StatusCode;
                var wait = RetryAfter(response.Headers.RetryAfter);
                if (status is not (429 or >= 500) || attempt > 0 || wait > MaxRetryWait)
                {
                    var code = await ErrorCodeAsync(response, idle.Token).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    throw StatusError(status, code, wait);
                }
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                await _delay(wait ?? TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
        }
    }

    private static TimeSpan? RetryAfter(RetryConditionHeaderValue? header)
    {
        var wait = header?.Delta ?? (header?.Date is { } at ? at - DateTimeOffset.UtcNow : null);
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    // Sunucu iletisi istek metnini ya da anahtarı yansıtabilir; yalnız sabit biçimli hata kodu alınır.
    [GeneratedRegex(@"\A[a-z]+(_[a-z]+){1,6}\z")]
    private static partial Regex CodePattern();

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, length));
            return ErrorCode(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException or OperationCanceledException)
        {
            return null;
        }
    }

    private static string? ErrorCode(JsonElement root)
    {
        if (Prop(root, "error") is not { ValueKind: JsonValueKind.Object } error) return null;
        return new[] { Str(error, "code"), Str(error, "type") }.FirstOrDefault(c => c is { Length: <= 60 } && CodePattern().IsMatch(c));
    }

    private static AiException StatusError(int status, string? code, TimeSpan? wait)
    {
        var tail = code is null ? "" : $" Sunucu kodu: {code}.";
        return status switch
        {
            >= 300 and < 400 => new(AiErrorKind.Redirect, "Sunucu başka bir adrese yönlendirdi; anahtar başka sunucuya gitmesin diye izlenmedi. Adresi düzeltin."),
            401 => new(AiErrorKind.Unauthorized, "API anahtarı kabul edilmedi (401)." + tail),
            402 => new(AiErrorKind.Forbidden, "Hesapta ödeme ya da kredi sorunu var (402)." + tail),
            403 => new(AiErrorKind.Forbidden, "Bu anahtarın ya da ağın bu işleme izni yok (403)." + tail),
            404 => new(AiErrorKind.NotFound, "Adres ya da model bulunamadı (404). Sunucu adresini ve model adını denetleyin." + tail),
            407 => new(AiErrorKind.Proxy, "Kurum vekil sunucusu (proxy) kimlik doğrulaması istedi (407)."),
            408 or 504 => new(AiErrorKind.Timeout, $"Sunucu zamanında yanıt vermedi ({status})." + tail),
            413 => new(AiErrorKind.TooLarge, "İstek çok büyük (413). Gönderilecek metin sınırını düşürün." + tail),
            429 => new(AiErrorKind.RateLimited, (code == "insufficient_quota" ? "Hesap kotası dolmuş (429)."
                : wait is { TotalSeconds: >= 1 } w ? $"İstek sınırı aşıldı (429). {Math.Ceiling(w.TotalSeconds):0} sn sonra yeniden deneyin."
                : "İstek sınırı aşıldı (429). Biraz sonra yeniden deneyin.") + tail),
            >= 500 => new(AiErrorKind.Server, $"Yapay zekâ sunucusunda hata var ya da sunucu yoğun ({status}). Biraz sonra yeniden deneyin." + tail),
            _ => new(AiErrorKind.BadRequest, code == "context_length_exceeded"
                ? "Metin modelin sınırını aşıyor. Gönderilecek metin sınırını düşürün."
                : $"Sunucu isteği kabul etmedi ({status}). Model adını ve yanıt/metin sınırlarını denetleyin." + tail),
        };
    }

    /// <summary>Tanınan ağ hatalarını iletiye çevirir; kullanıcı iptalinde ve bilinmeyen hatada null (hata olduğu gibi yükselir).</summary>
    private static AiException? Translate(Exception ex, CancellationToken user)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is AiException own) return own;
        if (user.IsCancellationRequested) return null;
        return ex switch
        {
            OperationCanceledException => new(AiErrorKind.Timeout, "Sunucudan süresi içinde yanıt gelmedi (zaman aşımı)."),
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => new(AiErrorKind.Tls,
                "Güvenli bağlantı (TLS) kurulamadı. Sunucu sertifikası bu bilgisayarda güvenilir olmalı."),
            HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => new(AiErrorKind.Proxy,
                "Kurum vekil sunucusu (proxy) bağlantıya izin vermedi."),
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => new(AiErrorKind.Connection,
                "Sunucu adı çözülemedi. Adresi ve ağ bağlantısını denetleyin."),
            HttpRequestException { HttpRequestError: HttpRequestError.ResponseEnded } => new(AiErrorKind.Interrupted, "Bağlantı yanıt bitmeden kesildi."),
            HttpRequestException or SocketException => new(AiErrorKind.Connection, "Sunucuya bağlanılamadı. Adresi, VPN'i ve ağ bağlantısını denetleyin."),
            IOException => new(AiErrorKind.Interrupted, "Bağlantı yanıt bitmeden kesildi."),
            _ => null,
        };
    }

    // ── Yanıt ayrıştırma ──

    private static List<LlmChunk> ParseAnthropic(string data, ref LlmFinish? finish, ref bool done)
    {
        var chunks = new List<LlmChunk>(1);
        using var doc = ParseEvent(data);
        var root = doc.RootElement;
        switch (Str(root, "type"))
        {
            case "error":
                throw StreamError(root);
            case "content_block_start":
                var block = Prop(root, "content_block");
                if (Str(block, "type") is "thinking" or "redacted_thinking") chunks.Add(new LlmChunk("", Thinking: true));
                else if (Str(block, "text") is { Length: > 0 } initial) chunks.Add(new LlmChunk(initial));
                break;
            case "content_block_delta":
                var delta = Prop(root, "delta");
                if (Str(delta, "type") == "text_delta" && Str(delta, "text") is { Length: > 0 } text) chunks.Add(new LlmChunk(text));
                break;
            case "message_delta" when Str(Prop(root, "delta"), "stop_reason") is { } reason:
                finish = reason switch
                {
                    "max_tokens" or "model_context_window_exceeded" => LlmFinish.MaxTokens,
                    "refusal" => LlmFinish.Refused,
                    _ => LlmFinish.Completed,
                };
                break;
            case "message_stop":
                done = true;
                break;
        }
        return chunks;
    }

    private static List<LlmChunk> ParseOpenAi(string data, ref LlmFinish? finish)
    {
        var chunks = new List<LlmChunk>(1);
        using var doc = ParseEvent(data);
        var root = doc.RootElement;
        if (Prop(root, "error") is { ValueKind: JsonValueKind.Object or JsonValueKind.String }) throw StreamError(root);
        if (Prop(root, "choices") is not { ValueKind: JsonValueKind.Array } choices || choices.GetArrayLength() == 0) return chunks;

        var choice = choices[0];
        var delta = Prop(choice, "delta");
        if (Str(delta, "reasoning_content") is { Length: > 0 } || Str(delta, "reasoning") is { Length: > 0 }) chunks.Add(new LlmChunk("", Thinking: true));
        if (Str(delta, "content") is { Length: > 0 } text) chunks.Add(new LlmChunk(text));
        if (Str(choice, "finish_reason") is { } reason)
            finish = reason switch
            {
                "length" => LlmFinish.MaxTokens,
                "content_filter" => LlmFinish.Refused,
                _ => LlmFinish.Completed,
            };
        else if (Str(delta, "refusal") is { Length: > 0 }) finish = LlmFinish.Refused;
        return chunks;
    }

    private static JsonDocument ParseEvent(string data)
    {
        try
        {
            return JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            throw NotUnderstood();
        }
    }

    private static AiException StreamError(JsonElement root)
    {
        var code = ErrorCode(root);
        return StatusError(code switch
        {
            "authentication_error" => 401,
            "billing_error" => 402,
            "permission_error" => 403,
            "not_found_error" => 404,
            "request_too_large" => 413,
            "rate_limit_error" or "rate_limit_exceeded" or "insufficient_quota" => 429,
            "invalid_request_error" or "context_length_exceeded" => 400,
            "timeout_error" => 504,
            "overloaded_error" => 529,
            _ => 500,
        }, code, null);
    }

    private static JsonElement? Prop(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) ? value : null;

    private static string? Str(JsonElement? element, string name) =>
        Prop(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    public void Dispose()
    {
        if (_https.IsValueCreated) _https.Value.Dispose();
        if (_http.IsValueCreated) _http.Value.Dispose();
    }
}
