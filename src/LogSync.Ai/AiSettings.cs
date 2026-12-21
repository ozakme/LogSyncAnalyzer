using System.Text.Json.Serialization;
using LogSync.Ai.Masking;

namespace LogSync.Ai;

[JsonConverter(typeof(JsonStringEnumConverter<AiProvider>))]
public enum AiProvider { Anthropic, OpenAiCompatible }

/// <summary>OpenAI uyumlu sunucularda anahtarın hangi başlıkla gittiği (Azure benzeri geçitler "api-key" ister).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AiAuthHeader>))]
public enum AiAuthHeader { Bearer, ApiKey }

/// <summary>Yapay zekâ modunun ayarları. Anahtar burada yalnız şifreli durur; şifrelemeyi uygulama yapar.</summary>
public sealed record AiSettings
{
    public const string DefaultAnthropicUrl = "https://api.anthropic.com";
    public const string DefaultAnthropicModel = "claude-opus-5-5";

    public AiProvider Provider { get; set; } = AiProvider.Anthropic;
    public string BaseUrl { get; set; } = DefaultAnthropicUrl;
    public string Model { get; set; } = DefaultAnthropicModel;
    public AiAuthHeader AuthHeader { get; set; } = AiAuthHeader.Bearer;

    /// <summary>Şifreli "köken\nanahtar"; anahtar kaydedildiği adresten başkasına gönderilmez.</summary>
    public string? EncryptedApiKey { get; set; }

    /// <summary>Yanıt sınırı. Düşünen modellerde düşünme de bu sınıra sayılır.</summary>
    public int MaxTokens { get; set; } = 16_000;

    /// <summary>Gönderilecek log metninin yaklaşık üst sınırı.</summary>
    public int MaxInputTokens { get; set; } = 30_000;

    /// <summary>Sunucudan bu süre boyunca hiç veri gelmezse istek kesilir.</summary>
    public int TimeoutSeconds { get; set; } = 120;

    public MaskingOptions Masking { get; set; } = new();
    public bool UnmaskAnswer { get; set; } = true;

    /// <summary>Elle bozulmuş ayar dosyası istekleri bozmasın.</summary>
    public AiSettings Normalized() => this with
    {
        BaseUrl = (BaseUrl ?? "").Trim(),
        Model = (Model ?? "").Trim(),
        MaxTokens = Math.Clamp(MaxTokens, 256, 128_000),
        MaxInputTokens = Math.Clamp(MaxInputTokens, 1_000, 500_000),
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 5, 900),
        Masking = Masking ?? new(),
    };

    /// <summary>Anahtarı kökene bağlar; <see cref="KeyFor"/> başka adres için null döner.</summary>
    public static string BindKey(AiEndpoint endpoint, string key) => endpoint.Origin + "\n" + key.Trim();

    public static string? KeyFor(AiEndpoint endpoint, string? bound)
    {
        var parts = bound?.Split('\n', 2);
        return parts is { Length: 2 } && parts[0] == endpoint.Origin && parts[1].Length > 0 ? parts[1] : null;
    }
}
