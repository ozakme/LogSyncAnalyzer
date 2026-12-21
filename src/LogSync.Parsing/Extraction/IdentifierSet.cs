using System.Collections.ObjectModel;

namespace LogSync.Parsing.Extraction;

/// <summary>Anahtar → tekrarsız değer listesi biriktirici (ilk görülme sırası korunur).</summary>
public sealed class IdentifierSet
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Empty { get; } =
        ReadOnlyDictionary<string, IReadOnlyList<string>>.Empty;

    public bool IsEmpty => _values.Count == 0;

    public void Add(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        value = value.Trim();
        // Boş alanın metin hali ("TransactionId": null) kimlik değildir; aramada ilgisiz her kaydı getirirdi.
        if (value.Equals("null", StringComparison.OrdinalIgnoreCase) || value.Equals("undefined", StringComparison.OrdinalIgnoreCase)) return;
        if (!_values.TryGetValue(key, out var list))
        {
            _values[key] = [value];
            return;
        }
        if (!list.Contains(value, StringComparer.Ordinal)) list.Add(value);
    }

    public void AddRange(IReadOnlyDictionary<string, IReadOnlyList<string>> other)
    {
        foreach (var (key, values) in other)
            foreach (var v in values) Add(key, v);
    }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> ToDictionary()
    {
        if (_values.Count == 0) return Empty;
        var result = new Dictionary<string, IReadOnlyList<string>>(_values.Count, StringComparer.Ordinal);
        foreach (var (key, list) in _values) result[key] = list.ToArray();
        return result;
    }
}
