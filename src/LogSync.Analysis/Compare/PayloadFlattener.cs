using System.Text.Json;
using System.Xml.Linq;

namespace LogSync.Analysis.Compare;

/// <summary>JSON/XML ağacını belge sırasını koruyarak yol → değer listesine düzleştirir.</summary>
public static class PayloadFlattener
{
    public static IReadOnlyList<KeyValuePair<string, string>> Flatten(JsonElement root)
    {
        var sink = new Sink();
        FlattenJson(root, "$", sink);
        return sink.Items;
    }

    /// <summary>Ad alanları atılır (yerel adlar); xmlns bildirimleri değer sayılmaz.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Flatten(XDocument doc)
    {
        var sink = new Sink();
        if (doc.Root is { } root)
            FlattenXml(root, "/" + root.Name.LocalName + "[1]", sink);
        return sink.Items;
    }

    private static void FlattenJson(JsonElement element, string path, Sink sink)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                bool any = false;
                foreach (var p in element.EnumerateObject())
                {
                    any = true;
                    FlattenJson(p.Value, path + "." + p.Name, sink);
                }
                if (!any) sink.Set(path, "{}");
                break;

            case JsonValueKind.Array:
                int index = 0;
                foreach (var item in element.EnumerateArray())
                    FlattenJson(item, $"{path}[{index++}]", sink);
                if (index == 0) sink.Set(path, "[]");
                break;

            case JsonValueKind.String:
                sink.Set(path, element.GetString() ?? string.Empty);
                break;

            default:
                sink.Set(path, element.GetRawText());
                break;
        }
    }

    private static void FlattenXml(XElement element, string path, Sink sink)
    {
        foreach (var attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            sink.Set($"{path}/@{attr.Name.LocalName}", attr.Value);
        }

        bool hasChildren = element.HasElements;
        var text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
        if (text.Length > 0)
            sink.Set(hasChildren ? path + "/#text" : path, text);
        else if (!hasChildren && !element.Attributes().Any(a => !a.IsNamespaceDeclaration))
            sink.Set(path, string.Empty);

        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var child in element.Elements())
        {
            string name = child.Name.LocalName;
            int n = counters[name] = counters.GetValueOrDefault(name) + 1;
            FlattenXml(child, $"{path}/{name}[{n}]", sink);
        }
    }

    /// <summary>Tekrarlanan yolda (JSON'da yinelenen anahtar) ilk konum korunur, son değer yazılır.</summary>
    private sealed class Sink
    {
        private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
        public List<KeyValuePair<string, string>> Items { get; } = [];

        public void Set(string path, string value)
        {
            if (_index.TryGetValue(path, out int i))
            {
                Items[i] = new(path, value);
                return;
            }
            _index[path] = Items.Count;
            Items.Add(new(path, value));
        }
    }
}
