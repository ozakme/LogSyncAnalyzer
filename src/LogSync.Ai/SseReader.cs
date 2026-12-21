using System.Text;

namespace LogSync.Ai;

public readonly record struct SseEvent(string Name, string Data);

/// <summary>Server-Sent Events okuyucu. StreamReader çözücüsü parçalar arasında bölünen UTF-8 karakterlerini birleştirir.</summary>
public sealed class SseReader(Stream stream) : IDisposable
{
    private readonly StreamReader _reader = new(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, 4096);

    /// <summary>Akış bitince null. Boş satırla kapanmamış son olay da verilir (bazı geçitler son boş satırı yollamaz).</summary>
    public async ValueTask<SseEvent?> ReadAsync(CancellationToken ct)
    {
        string name = "";
        StringBuilder? data = null;
        while (true)
        {
            var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(line))
            {
                if (data is not null) return new SseEvent(name, data.ToString());
                if (line is null) return null;
                name = "";
                continue;
            }
            if (line[0] == ':') continue;

            int colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            if (field == "event") name = value;
            else if (field == "data")
            {
                if (data is null) data = new StringBuilder(value);
                else data.Append('\n').Append(value);
            }
        }
    }

    public void Dispose() => _reader.Dispose();
}
