using System.Globalization;
using System.Text;
using System.Text.Json;
using LogSync.Ai.Masking;
using LogSync.Core.Models;

namespace LogSync.Ai;

/// <summary>Modelin önerdiği, yerelde doğrulanmış arama filtresi. Kullanıcı onaylamadan uygulanmaz.</summary>
public sealed record ProposedFilter
{
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public IReadOnlyList<string> Excludes { get; init; } = [];
    public IReadOnlyList<LogLevel> Levels { get; init; } = [];
    public IReadOnlyList<LogDirection> Directions { get; init; } = [];
    public DateOnly? DateFrom { get; init; }
    public DateOnly? DateTo { get; init; }
    public TimeOnly? TimeFrom { get; init; }
    public TimeOnly? TimeTo { get; init; }

    public bool IsEmpty => Keywords.Count == 0 && Excludes.Count == 0 && Levels.Count == 0 && Directions.Count == 0
        && DateFrom is null && DateTo is null && TimeFrom is null && TimeTo is null;
}

/// <summary>Türkçe cümleyi arama filtresine çevirir. Log içeriği gönderilmez; yalnız cümle, bugünün tarihi ve log tarih aralığı gider.</summary>
public static class FilterAssistant
{
    public const int MaxTokens = 4_000;

    public static LlmRequest BuildRequest(string sentence, DateTimeOffset now, DateOnly? logFrom, DateOnly? logTo, Masker masker)
    {
        var user = new StringBuilder();
        user.Append("Bugün: ").Append(now.ToString("yyyy-MM-dd dddd HH:mm", CultureInfo.GetCultureInfo("tr-TR"))).Append('\n');
        if (logFrom is { } a && logTo is { } b) user.Append($"Logların tarih aralığı: {a:yyyy-MM-dd} – {b:yyyy-MM-dd}\n");
        user.Append("Cümle: ").Append(masker.Mask(sentence.Trim()));
        return new LlmRequest(System, [new LlmMessage(true, user.ToString())], MaxTokens);
    }

    private static readonly string System = """
        Türkçe bir cümleyi log arama filtresine çevirirsin. Yalnız tek bir JSON nesnesi yaz; açıklama ve kod bloğu ekleme.
        Alanlar (gerekmeyeni yazma):
        - "keywords": loglarda aynen aranacak kelimeler (VEYA ile bağlanır). İşlem adı, hata kodu, kimlik, numara gibi.
          "hata", "istek", "dün" gibi başka alana çevrilen sözcükleri buraya yazma.
        - "excludes": geçtiği kayıtlar elenecek kelimeler.
        - "levels": "Error", "Warning", "Info", "Debug" değerlerinden bir ya da birkaçı.
        - "directions": "Request", "Response".
        - "dateFrom", "dateTo": "yyyy-MM-dd".
        - "timeFrom", "timeTo": 24 saat düzeninde "HH:mm".
        "dün", "bu sabah" gibi sözleri verilen tarihe göre hesapla. TCKN_1, GSM_1 gibi adları değiştirmeden kullan.
        Örnek: {"keywords":["CreateOrder"],"levels":["Error"],"dateFrom":"2026-01-05","dateTo":"2026-01-05","timeFrom":"09:00","timeTo":"12:00"}
        """.ReplaceLineEndings("\n");

    /// <summary>Yanıttaki ilk uygun JSON nesnesini okur; bilinmeyen alan ve geçersiz değerleri atar. Filtre çıkmazsa null.</summary>
    public static ProposedFilter? Parse(string answer, Masker masker)
    {
        int tries = 0;
        for (int i = answer.IndexOf('{'); i >= 0 && tries < 50; i = answer.IndexOf('{', i + 1), tries++)
        {
            try
            {
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(answer[i..]));
                using var doc = JsonDocument.ParseValue(ref reader);
                if (Read(doc.RootElement, masker) is { IsEmpty: false } filter) return filter;
            }
            catch (JsonException)
            {
            }
        }
        return null;
    }

    private static ProposedFilter Read(JsonElement root, Masker masker)
    {
        var filter = new ProposedFilter
        {
            Keywords = Words(root, "keywords", masker),
            Excludes = Words(root, "excludes", masker),
            Levels = Strings(root, "levels").Select(Level).OfType<LogLevel>().Distinct().ToList(),
            Directions = Strings(root, "directions").Select(Direction).OfType<LogDirection>().Distinct().ToList(),
            DateFrom = Date(root, "dateFrom"),
            DateTo = Date(root, "dateTo"),
            TimeFrom = Time(root, "timeFrom"),
            TimeTo = Time(root, "timeTo"),
        };
        return filter.DateFrom > filter.DateTo ? filter with { DateFrom = null, DateTo = null } : filter;
    }

    private static IEnumerable<string> Strings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return [];
        return value.ValueKind switch
        {
            JsonValueKind.String => [value.GetString()!],
            JsonValueKind.Array => value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList(),
            _ => [],
        };
    }

    private static List<string> Words(JsonElement root, string name, Masker masker) => Strings(root, name)
        .Select(w => masker.Unmask(w, secrets: true, normalized: true).Trim())
        .Where(w => w.Length is > 0 and <= 200 && !w.Any(char.IsControl))
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();

    private static LogLevel? Level(string s) => s.Trim().ToLowerInvariant() switch
    {
        "error" or "fatal" => LogLevel.Error,
        "warning" or "warn" => LogLevel.Warning,
        "info" => LogLevel.Info,
        "debug" or "trace" => LogLevel.Debug,
        _ => null,
    };

    private static LogDirection? Direction(string s) => s.Trim().ToLowerInvariant() switch
    {
        "request" => LogDirection.Request,
        "response" => LogDirection.Response,
        _ => null,
    };

    private static DateOnly? Date(JsonElement root, string name) =>
        DateOnly.TryParseExact(Strings(root, name).FirstOrDefault(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static TimeOnly? Time(JsonElement root, string name) =>
        TimeOnly.TryParseExact(Strings(root, name).FirstOrDefault(), ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
}
