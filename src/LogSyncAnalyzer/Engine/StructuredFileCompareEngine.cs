using System.IO;
using System.Text.Json;
using System.Xml.Linq;

namespace LogSyncAnalyzer.Engine
{
    public static class StructuredFileCompareEngine
    {
        public static StructuredCompareResult CompareFiles(string leftPath, string rightPath)
        {
            var left = ReadStructuredFile(leftPath);
            var right = ReadStructuredFile(rightPath);

            return CompareSnapshots(Path.GetFileName(leftPath), left, Path.GetFileName(rightPath), right);
        }

        public static StructuredCompareResult ComparePayloads(
            string leftName,
            string leftPayload,
            string rightName,
            string rightPayload)
        {
            var left = ReadStructuredContent(leftName, leftPayload);
            var right = ReadStructuredContent(rightName, rightPayload);

            return CompareSnapshots(leftName, left, rightName, right);
        }

        private static StructuredCompareResult CompareSnapshots(
            string leftName,
            StructuredFileSnapshot left,
            string rightName,
            StructuredFileSnapshot right)
        {

            var paths = new SortedSet<string>(left.Values.Keys, StringComparer.OrdinalIgnoreCase);
            paths.UnionWith(right.Values.Keys);

            var rows = new List<StructuredDiffRow>();
            foreach (var path in paths)
            {
                bool hasLeft = left.Values.TryGetValue(path, out var leftValue);
                bool hasRight = right.Values.TryGetValue(path, out var rightValue);

                var status = (hasLeft, hasRight) switch
                {
                    (true, true) when string.Equals(leftValue, rightValue, StringComparison.Ordinal) => StructuredDiffStatus.Equal,
                    (true, true) => StructuredDiffStatus.Changed,
                    (true, false) => StructuredDiffStatus.OnlyLeft,
                    _ => StructuredDiffStatus.OnlyRight
                };

                rows.Add(new StructuredDiffRow
                {
                    Status = status,
                    Path = path,
                    LeftValue = leftValue ?? string.Empty,
                    RightValue = rightValue ?? string.Empty
                });
            }

            return new StructuredCompareResult
            {
                LeftFileName = leftName,
                RightFileName = rightName,
                LeftFormat = left.Format,
                RightFormat = right.Format,
                LeftPayload = left.DisplayContent,
                RightPayload = right.DisplayContent,
                Rows = rows
            };
        }

        private static StructuredFileSnapshot ReadStructuredFile(string path)
        {
            string content = File.ReadAllText(path);
            return ReadStructuredContent(path, content);
        }

        private static StructuredFileSnapshot ReadStructuredContent(string name, string content)
        {
            content = ExtractStructuredContent(content);
            string format = DetectFormat(name, content);
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (format == "JSON")
            {
                var options = new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                };
                using var doc = JsonDocument.Parse(content, options);
                FlattenJson(doc.RootElement, "$", values);
                content = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
            }
            else if (format == "XML")
            {
                var doc = XDocument.Parse(content, LoadOptions.None);
                if (doc.Root != null)
                {
                    FlattenXml(doc.Root, "/" + doc.Root.Name.LocalName + "[1]", values);
                }
                content = doc.ToString();
            }
            else
            {
                throw new InvalidOperationException("Sadece XML ve JSON dosyaları karşılaştırılabilir.");
            }

            return new StructuredFileSnapshot(format, values, content);
        }

        private static string ExtractStructuredContent(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return content;

            string trimmed = content.Trim();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
                return trimmed;

            string? json = TryExtractJson(trimmed);
            if (!string.IsNullOrWhiteSpace(json))
                return json;

            string? xml = TryExtractXml(trimmed);
            if (!string.IsNullOrWhiteSpace(xml))
                return xml;

            return trimmed;
        }

        private static string? TryExtractJson(string text)
        {
            int start = text.IndexOf('{');
            char open = '{';
            char close = '}';

            int arrayStart = text.IndexOf('[');
            if (arrayStart >= 0 && (start < 0 || arrayStart < start))
            {
                start = arrayStart;
                open = '[';
                close = ']';
            }

            if (start < 0) return null;

            bool inString = false;
            bool escaped = false;
            int depth = 0;

            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (c == '\\')
                    {
                        escaped = true;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    continue;
                }

                if (c == open) depth++;
                else if (c == close)
                {
                    depth--;
                    if (depth == 0)
                        return text[start..(i + 1)];
                }
            }

            return text[start..];
        }

        private static string? TryExtractXml(string text)
        {
            for (int i = 0; i < text.Length - 1; i++)
            {
                if (text[i] != '<') continue;

                char next = text[i + 1];
                if (!(char.IsLetter(next) || next == '?' || next == '_')) continue;

                string candidate = text[i..].Trim();
                int lastClose = candidate.LastIndexOf('>');
                if (lastClose <= 0) continue;

                candidate = candidate[..(lastClose + 1)];
                try
                {
                    XDocument.Parse(candidate, LoadOptions.None);
                    return candidate;
                }
                catch
                {
                    // Bir sonraki gerçek XML başlangıç adayını dene.
                }
            }

            return null;
        }

        private static string DetectFormat(string path, string content)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".json") return "JSON";
            if (ext == ".xml") return "XML";

            string trimmed = content.TrimStart();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("[")) return "JSON";
            if (trimmed.StartsWith("<")) return "XML";
            return "UNKNOWN";
        }

        private static void FlattenJson(JsonElement element, string path, Dictionary<string, string> values)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var properties = element.EnumerateObject()
                        .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (properties.Count == 0)
                    {
                        values[path] = "{}";
                    }
                    foreach (var property in properties)
                    {
                        FlattenJson(property.Value, path + "." + property.Name, values);
                    }
                    break;

                case JsonValueKind.Array:
                    int index = 0;
                    bool hasItems = false;
                    foreach (var item in element.EnumerateArray())
                    {
                        hasItems = true;
                        FlattenJson(item, $"{path}[{index++}]", values);
                    }
                    if (!hasItems)
                    {
                        values[path] = "[]";
                    }
                    break;

                case JsonValueKind.String:
                    values[path] = element.GetString() ?? string.Empty;
                    break;

                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                default:
                    values[path] = element.ToString();
                    break;
            }
        }

        private static void FlattenXml(XElement element, string path, Dictionary<string, string> values)
        {
            foreach (var attr in element.Attributes().OrderBy(a => a.Name.LocalName, StringComparer.OrdinalIgnoreCase))
            {
                values[$"{path}/@{attr.Name.LocalName}"] = attr.Value;
            }

            var children = element.Elements().ToList();
            string text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
            if (!string.IsNullOrEmpty(text))
            {
                values[children.Count == 0 ? path : path + "/#text"] = text;
            }
            else if (children.Count == 0 && !element.HasAttributes)
            {
                values[path] = string.Empty;
            }

            var nameCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var child in children)
            {
                string name = child.Name.LocalName;
                nameCounters[name] = nameCounters.TryGetValue(name, out int current) ? current + 1 : 1;
                FlattenXml(child, $"{path}/{name}[{nameCounters[name]}]", values);
            }
        }

        private sealed record StructuredFileSnapshot(string Format, Dictionary<string, string> Values, string DisplayContent);
    }

    public sealed class StructuredCompareResult
    {
        public string LeftFileName { get; init; } = string.Empty;
        public string RightFileName { get; init; } = string.Empty;
        public string LeftFormat { get; init; } = string.Empty;
        public string RightFormat { get; init; } = string.Empty;
        public string LeftPayload { get; init; } = string.Empty;
        public string RightPayload { get; init; } = string.Empty;
        public List<StructuredDiffRow> Rows { get; init; } = new();
        public int EqualCount => Rows.Count(r => r.Status == StructuredDiffStatus.Equal);
        public int ChangedCount => Rows.Count(r => r.Status == StructuredDiffStatus.Changed);
        public int OnlyLeftCount => Rows.Count(r => r.Status == StructuredDiffStatus.OnlyLeft);
        public int OnlyRightCount => Rows.Count(r => r.Status == StructuredDiffStatus.OnlyRight);
    }

    public sealed class StructuredDiffRow
    {
        public StructuredDiffStatus Status { get; init; }
        public string Path { get; init; } = string.Empty;
        public string LeftValue { get; init; } = string.Empty;
        public string RightValue { get; init; } = string.Empty;

        public string StatusLabel => Status switch
        {
            StructuredDiffStatus.Equal => "Aynı",
            StructuredDiffStatus.Changed => "Değişti",
            StructuredDiffStatus.OnlyLeft => "Sadece Sol",
            StructuredDiffStatus.OnlyRight => "Sadece Sağ",
            _ => "?"
        };
    }

    public enum StructuredDiffStatus
    {
        Equal = 0,
        Changed = 1,
        OnlyLeft = 2,
        OnlyRight = 3
    }
}
