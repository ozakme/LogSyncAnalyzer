using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;

namespace LogSync.Ai.Tests;

/// <summary>Sahte taşıyıcıyla çalışır; gerçek sunucuya istek gitmez.</summary>
public class LlmClientTests
{
    private const string Key = "sentetik-anahtar-000";

    private static readonly AiSettings Anthropic = new();
    private static readonly AiSettings OpenAi = new() { Provider = AiProvider.OpenAiCompatible, BaseUrl = "https://llm.ornek.test/v1", Model = "yerel-model" };
    private static readonly LlmRequest Request = new("sistem", [new(true, "soru ğüş"), new(false, "cevap"), new(true, "devam")], 777);

    private const string AnthropicStream = """
        event: message_start
        data: {"type":"message_start","message":{"id":"msg_1","content":[]}}

        event: content_block_start
        data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"x"}}

        event: ping
        data: {"type":"ping"}

        event: content_block_start
        data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Şifre "}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"yanlış 😀"}}

        event: message_delta
        data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":5}}

        event: message_stop
        data: {"type":"message_stop"}


        """;

    private const string OpenAiStream = """
        : yorum satırı

        data: {"choices":[{"delta":{"role":"assistant","reasoning_content":"hmm"}}]}

        data: {"choices":[{"delta":{"content":"Şifre "}}]}

        data: {"choices":[{"delta":{"content":"yanlış 😀"},"finish_reason":null}]}

        data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

        data: {"choices":[],"usage":{"total_tokens":3}}

        data: [DONE]


        """;

    private sealed class FakeHandler(Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Message, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return await respond(request, Requests.Count, ct);
        }
    }

    private static FakeHandler Always(Func<HttpResponseMessage> response) => new((_, _, _) => Task.FromResult(response()));

    /// <summary>Gövdeyi en çok <paramref name="size"/> baytlık parçalarla verir; bitince hata atabilir ya da bekler.</summary>
    private sealed class ChunkStream(byte[] data, int size, Exception? fail = null, bool hang = false) : Stream
    {
        private int _at;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Yield();
            int n = Math.Min(Math.Min(size, buffer.Length), data.Length - _at);
            if (n == 0 && hang) await Task.Delay(Timeout.Infinite, ct);
            if (n == 0 && fail is not null) throw fail;
            data.AsSpan(_at, n).CopyTo(buffer.Span);
            _at += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static HttpResponseMessage Stream(string text, int size = 4096, Exception? fail = null, bool hang = false) =>
        new(HttpStatusCode.OK) { Content = new StreamContent(new ChunkStream(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n")), size, fail, hang)) };

    private static HttpResponseMessage Error(int status, string body = "", TimeSpan? retryAfter = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        if (retryAfter is { } wait) response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        return response;
    }

    private static async Task<(string Text, bool Thinking, LlmFinish? Finish)> Run(LlmClient client, AiSettings settings, CancellationToken ct = default)
    {
        var text = new StringBuilder();
        bool thinking = false;
        LlmFinish? finish = null;
        await foreach (var chunk in client.StreamAsync(settings, Key, Request, ct))
        {
            text.Append(chunk.Text);
            thinking |= chunk.Thinking;
            finish = chunk.Finish ?? finish;
        }
        return (text.ToString(), thinking, finish);
    }

    private static Task<AiException> Fails(HttpMessageHandler handler, AiSettings? settings = null) =>
        Assert.ThrowsAsync<AiException>(() => Run(new LlmClient(handler, (_, _) => Task.CompletedTask), settings ?? Anthropic));

    [Fact]
    public async Task Anthropic_request_has_documented_shape()
    {
        var handler = Always(() => Stream(AnthropicStream));
        await Run(new LlmClient(handler), Anthropic);

        var (message, body) = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", message.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Post, message.Method);
        Assert.Equal([Key], message.Headers.GetValues("x-api-key"));
        Assert.Equal(["2026-10-21"], message.Headers.GetValues("anthropic-version"));
        Assert.Equal(["server-side-fallback-2026-07-01"], message.Headers.GetValues("anthropic-beta"));
        Assert.False(message.Headers.Contains("Authorization"));
        Assert.Equal("application/json", message.Content!.Headers.ContentType!.MediaType);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal(777, root.GetProperty("max_tokens").GetInt32());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.Equal("sistem", root.GetProperty("system").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.Equal(["user", "assistant", "user"], root.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("role").GetString()!));
        Assert.Equal("soru ğüş", root.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
    }

    [Theory]
    [InlineData("https://gecit.ornek.test", "claude-opus-5-5")]
    [InlineData("https://api.anthropic.com", "claude-haiku-5-5")]
    public async Task Fallback_is_sent_only_where_supported(string url, string model)
    {
        var handler = Always(() => Stream(AnthropicStream));
        await Run(new LlmClient(handler), Anthropic with { BaseUrl = url, Model = model });
        Assert.False(handler.Requests[0].Message.Headers.Contains("anthropic-beta"));
        Assert.DoesNotContain("fallbacks", handler.Requests[0].Body);
    }

    [Fact]
    public async Task OpenAi_request_has_expected_shape()
    {
        var handler = Always(() => Stream(OpenAiStream));
        await Run(new LlmClient(handler), OpenAi);

        var (message, body) = Assert.Single(handler.Requests);
        Assert.Equal("https://llm.ornek.test/v1/chat/completions", message.RequestUri!.ToString());
        Assert.Equal(["Bearer " + Key], message.Headers.GetValues("Authorization"));
        Assert.False(message.Headers.Contains("x-api-key"));
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(777, doc.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal(["system", "user", "assistant", "user"], doc.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("role").GetString()!));
    }

    [Fact]
    public async Task Azure_style_header_and_token_name_are_used()
    {
        var handler = Always(() => Stream(OpenAiStream));
        await Run(new LlmClient(handler), OpenAi with { BaseUrl = "https://x.openai.azure.com/openai/v1", AuthHeader = AiAuthHeader.ApiKey });
        var (message, body) = handler.Requests[0];
        Assert.Equal([Key], message.Headers.GetValues("api-key"));
        Assert.False(message.Headers.Contains("Authorization"));
        Assert.Contains("max_completion_tokens", body);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(4096)]
    public async Task Streams_survive_any_chunk_split(int size)
    {
        foreach (var (settings, stream) in new[] { (Anthropic, AnthropicStream), (OpenAi, OpenAiStream) })
        {
            var result = await Run(new LlmClient(Always(() => Stream(stream, size))), settings);
            Assert.Equal(("Şifre yanlış 😀", true, LlmFinish.Completed), (result.Text, result.Thinking, result.Finish));
        }
    }

    [Fact]
    public async Task Crlf_and_multiline_data_are_read()
    {
        using var reader = new SseReader(new MemoryStream("event: a\r\ndata: 1\r\ndata:2\r\n\r\n:x\r\nid: 5\r\ndata: 3"u8.ToArray()));
        Assert.Equal(new SseEvent("a", "1\n2"), await reader.ReadAsync(default));
        Assert.Equal(new SseEvent("", "3"), await reader.ReadAsync(default));
        Assert.Null(await reader.ReadAsync(default));
    }

    [Theory]
    [InlineData("max_tokens", LlmFinish.MaxTokens)]
    [InlineData("refusal", LlmFinish.Refused)]
    [InlineData("yeni_bir_neden", LlmFinish.Completed)]
    public async Task Anthropic_stop_reasons(string reason, LlmFinish expected) =>
        Assert.Equal(expected, (await Run(new LlmClient(Always(() => Stream(AnthropicStream.Replace("end_turn", reason)))), Anthropic)).Finish);

    [Theory]
    [InlineData("length", LlmFinish.MaxTokens)]
    [InlineData("content_filter", LlmFinish.Refused)]
    public async Task OpenAi_finish_reasons(string reason, LlmFinish expected) =>
        Assert.Equal(expected, (await Run(new LlmClient(Always(() => Stream(OpenAiStream.Replace("\"stop\"", $"\"{reason}\"")))), OpenAi)).Finish);

    [Fact]
    public async Task OpenAi_stream_without_done_is_complete_when_finish_reason_came() =>
        Assert.Equal(LlmFinish.Completed, (await Run(new LlmClient(Always(() => Stream(OpenAiStream.Replace("data: [DONE]", "")))), OpenAi)).Finish);

    [Fact]
    public async Task Truncated_stream_is_an_error()
    {
        var ex = await Fails(Always(() => Stream(AnthropicStream[..AnthropicStream.IndexOf("event: message_delta", StringComparison.Ordinal)])));
        Assert.Equal(AiErrorKind.Interrupted, ex.Kind);
        ex = await Fails(Always(() => Stream("data: {\"type\":\"ping\"}\n\n", fail: new IOException("gizli ayrıntı"))));
        Assert.Equal(AiErrorKind.Interrupted, ex.Kind);
        Assert.DoesNotContain("gizli", ex.ToString());
    }

    [Fact]
    public async Task Error_event_in_stream_is_reported_without_server_text()
    {
        var ex = await Fails(Always(() => Stream("event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"gizli metin\"}}\n\n")));
        Assert.Equal(AiErrorKind.Server, ex.Kind);
        Assert.Contains("overloaded_error", ex.Message);
        Assert.DoesNotContain("gizli", ex.Message);

        ex = await Fails(Always(() => Stream("data: {\"error\":{\"message\":\"gizli\",\"code\":\"context_length_exceeded\"}}\n\n")), OpenAi);
        Assert.Equal(AiErrorKind.BadRequest, ex.Kind);
        Assert.Contains("sınırını aşıyor", ex.Message);
    }

    [Fact]
    public async Task Non_sse_reply_is_not_understood() =>
        Assert.Equal(AiErrorKind.Protocol, (await Fails(Always(() => Stream("data: <html>giriş</html>\n\n")))).Kind);

    [Theory]
    [InlineData(400, AiErrorKind.BadRequest)]
    [InlineData(401, AiErrorKind.Unauthorized)]
    [InlineData(403, AiErrorKind.Forbidden)]
    [InlineData(404, AiErrorKind.NotFound)]
    [InlineData(407, AiErrorKind.Proxy)]
    [InlineData(413, AiErrorKind.TooLarge)]
    [InlineData(429, AiErrorKind.RateLimited)]
    [InlineData(500, AiErrorKind.Server)]
    [InlineData(504, AiErrorKind.Timeout)]
    [InlineData(529, AiErrorKind.Server)]
    [InlineData(302, AiErrorKind.Redirect)]
    public async Task Status_codes_become_turkish_errors_without_secrets(int status, AiErrorKind kind)
    {
        // Sunucu anahtarı ve istek metnini hem iletide hem kodda geri yansıtsa bile kullanıcıya taşınmamalı.
        var body = JsonSerializer.Serialize(new { error = new { message = Key + " soru ğüş", code = Key, type = "soru ğüş" } });
        var ex = await Fails(Always(() => Error(status, body)));
        Assert.Equal(kind, ex.Kind);
        Assert.DoesNotContain(Key, ex.ToString());
        Assert.DoesNotContain("soru", ex.ToString());
        Assert.Contains(status is 302 ? "yönlendirdi" : status.ToString(), ex.Message);
    }

    [Theory]
    [InlineData(429, 2)]
    [InlineData(503, 2)]
    [InlineData(529, 2)]
    [InlineData(400, 1)]
    [InlineData(401, 1)]
    [InlineData(302, 1)]
    public async Task At_most_one_retry_and_only_for_transient_errors(int status, int expected)
    {
        var handler = Always(() => Error(status));
        await Fails(handler);
        Assert.Equal(expected, handler.Requests.Count);
    }

    [Fact]
    public async Task Retry_after_is_respected_and_long_waits_are_not_retried()
    {
        var waits = new List<TimeSpan>();
        var handler = new FakeHandler((_, n, _) => Task.FromResult(n == 1 ? Error(429, retryAfter: TimeSpan.FromSeconds(7)) : Stream(AnthropicStream)));
        var client = new LlmClient(handler, (wait, _) => { waits.Add(wait); return Task.CompletedTask; });
        Assert.Equal("Şifre yanlış 😀", (await Run(client, Anthropic)).Text);
        Assert.Equal([TimeSpan.FromSeconds(7)], waits);

        handler = Always(() => Error(429, retryAfter: TimeSpan.FromMinutes(5)));
        var ex = await Fails(handler);
        Assert.Single(handler.Requests);
        Assert.Contains("300 sn", ex.Message);
    }

    [Fact]
    public async Task Network_errors_are_translated()
    {
        async Task<AiErrorKind> Kind(Exception thrown) => (await Fails(new FakeHandler((_, _, _) => throw thrown))).Kind;
        Assert.Equal(AiErrorKind.Tls, await Kind(new HttpRequestException(HttpRequestError.SecureConnectionError, "x", new AuthenticationException("y"))));
        Assert.Equal(AiErrorKind.Proxy, await Kind(new HttpRequestException(HttpRequestError.ProxyTunnelError, "x")));
        Assert.Equal(AiErrorKind.Connection, await Kind(new HttpRequestException(HttpRequestError.NameResolutionError, "x")));
        Assert.Equal(AiErrorKind.Connection, await Kind(new HttpRequestException(HttpRequestError.ConnectionError, "x")));
        Assert.Equal(AiErrorKind.InsecureAddress, await Kind(new HttpRequestException("x", new AiException(AiErrorKind.InsecureAddress, "z"))));
    }

    [Fact]
    public async Task Silence_times_out_but_user_cancel_stays_a_cancel()
    {
        var hanging = Always(() => Stream("data: {\"type\":\"ping\"}\n\n", hang: true));
        var ex = await Assert.ThrowsAsync<AiException>(() => Run(new LlmClient(hanging), Anthropic with { TimeoutSeconds = 5 }));
        Assert.Equal(AiErrorKind.Timeout, ex.Kind);

        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new LlmClient(hanging), Anthropic, cts.Token));
    }

    [Fact]
    public async Task Bad_settings_never_reach_the_network()
    {
        var handler = Always(() => Stream(AnthropicStream));
        var client = new LlmClient(handler);
        async Task Refused(AiSettings settings, string? key) =>
            Assert.Equal(AiErrorKind.Settings, (await Assert.ThrowsAsync<AiException>(() => client.TestAsync(settings, key))).Kind);

        await Refused(Anthropic, null);
        await Refused(Anthropic, "satır\nsonu");
        await Refused(Anthropic with { Model = " " }, Key);
        await Refused(Anthropic with { BaseUrl = "http://8.8.8.8" }, Key);
        Assert.Empty(handler.Requests);

        await Assert.ThrowsAsync<AiException>(() => new LlmClient(Always(() => Error(401))).TestAsync(OpenAi, null)); // yerel sunucu anahtarsız olabilir; istek gider
    }

    [Fact]
    public async Task Test_request_has_no_log_content()
    {
        var handler = Always(() => Stream(AnthropicStream));
        await new LlmClient(handler).TestAsync(Anthropic, Key);
        Assert.True(handler.Requests[0].Body.Length < 400);
    }

    [Fact]
    public async Task Models_are_listed()
    {
        var handler = Always(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"model-a"},{"id":"model-b"},{"x":1}]}""") });
        Assert.Equal(["model-a", "model-b"], await new LlmClient(handler).ListModelsAsync(Anthropic, Key));
        Assert.Equal("https://api.anthropic.com/v1/models", handler.Requests[0].Message.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Message.Method);
        await Assert.ThrowsAsync<AiException>(() => new LlmClient(Always(() => new HttpResponseMessage { Content = new StringContent("<html>") })).ListModelsAsync(OpenAi, Key));
    }

    [Fact]
    public void Real_handler_does_not_redirect_or_relax_tls()
    {
        foreach (bool plain in new[] { false, true })
        {
            using var handler = LlmClient.CreateHandler(plain);
            Assert.False(handler.AllowAutoRedirect);
            Assert.False(handler.UseCookies);
            Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
            Assert.Equal(!plain, handler.UseProxy);
            Assert.Equal(plain, handler.ConnectCallback is not null);
        }
    }

    [Fact]
    public void Plain_http_connects_only_to_private_addresses()
    {
        IPAddress inside = IPAddress.Parse("10.1.2.3"), outside = IPAddress.Parse("8.8.8.8");
        Assert.Equal([inside], LlmClient.PrivateOnly([outside, inside]));
        Assert.Equal(AiErrorKind.InsecureAddress, Assert.Throws<AiException>(() => LlmClient.PrivateOnly([outside])).Kind);
    }

    [Fact]
    public async Task Conversation_keeps_roles_alternating()
    {
        var handler = new FakeHandler((_, n, _) => Task.FromResult(n switch { 2 => Error(401), 4 => Stream(AnthropicStream.Replace("end_turn", "refusal")), _ => Stream(AnthropicStream) }));
        var chat = new AiConversation(new LlmClient(handler), Anthropic, Key, "sistem");
        async Task Ask(string q) { await foreach (var _ in chat.AskAsync(q)) { } }

        await Ask("bir");
        await Assert.ThrowsAsync<AiException>(() => Ask("iki"));
        Assert.Equal(2, chat.Messages.Count);
        await Ask("üç");
        await Ask("dört");
        Assert.Equal(["bir", "Şifre yanlış 😀", "üç", "Şifre yanlış 😀"], chat.Messages.Select(m => m.Text));
        Assert.Equal([true, false, true, false], chat.Messages.Select(m => m.FromUser));
    }

    [Fact]
    public async Task Stopped_answer_stays_in_the_conversation()
    {
        var partial = AnthropicStream[..AnthropicStream.IndexOf("event: message_delta", StringComparison.Ordinal)];
        var chat = new AiConversation(new LlmClient(Always(() => Stream(partial, hang: true))), Anthropic, Key, "sistem");
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var chunk in chat.AskAsync("bir", cts.Token))
                if (chunk.Text.Contains("yanlış")) cts.Cancel();
        });
        Assert.Equal(["bir", "Şifre yanlış 😀"], chat.Messages.Select(m => m.Text));
    }
}
