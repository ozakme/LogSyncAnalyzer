using System.Runtime.CompilerServices;
using System.Text;

namespace LogSync.Ai;

/// <summary>Bellekteki konuşma: aynı sistem metni, büyüyen ileti listesi. Diske yazılmaz.</summary>
public sealed class AiConversation(LlmClient client, AiSettings settings, string? apiKey, string system)
{
    private readonly List<LlmMessage> _messages = [];

    public string System { get; } = system;
    public IReadOnlyList<LlmMessage> Messages => _messages;

    /// <summary>
    /// <paramref name="text"/> maskelenmiş olmalıdır. Yarıda kalan yanıt geçmişte tutulur; hiç yanıt gelmediyse ya da
    /// model reddettiyse soru geri alınır ki roller sırayla gitsin ve soru yeniden sorulabilsin.
    /// </summary>
    public async IAsyncEnumerable<LlmChunk> AskAsync(string text, [EnumeratorCancellation] CancellationToken ct = default)
    {
        _messages.Add(new LlmMessage(true, text));
        var answer = new StringBuilder();
        bool refused = false;
        try
        {
            var request = new LlmRequest(System, _messages.ToArray(), settings.Normalized().MaxTokens);
            await foreach (var chunk in client.StreamAsync(settings, apiKey, request, ct).ConfigureAwait(false))
            {
                answer.Append(chunk.Text);
                refused = chunk.Finish == LlmFinish.Refused;
                yield return chunk;
            }
        }
        finally
        {
            if (refused || string.IsNullOrWhiteSpace(answer.ToString())) _messages.RemoveAt(_messages.Count - 1);
            else _messages.Add(new LlmMessage(false, answer.ToString()));
        }
    }
}
