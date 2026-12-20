namespace LogSync.Analysis.Compare;

/// <summary>
/// İki yükü karşılaştırır. İki taraf da aynı yapısal biçimdeyse (JSON-JSON, XML-XML) yol bazlı,
/// aksi halde satır bazlı (Myers) fark üretir. Gövde başındaki başlık blokları atlanır.
/// </summary>
public static class PayloadCompareEngine
{
    public static PayloadCompareResult Compare(string? left, string? right, PayloadCompareOptions? options = null)
    {
        options ??= PayloadCompareOptions.Default;
        using var l = PayloadExtractor.Extract(left);
        using var r = PayloadExtractor.Extract(right);

        if (l.Format != PayloadFormat.Text && l.Format == r.Format)
        {
            var leftValues = Flatten(l);
            var rightValues = Flatten(r);
            return Finish(new PayloadCompareResult
            {
                Mode = PayloadCompareMode.Structured,
                LeftFormat = l.Format,
                RightFormat = r.Format,
                LeftPayload = l.Content,
                RightPayload = r.Content,
                Rows = CompareStructured(leftValues, rightValues)
            });
        }

        var rows = CompareText(left ?? string.Empty, right ?? string.Empty, options, out bool approximate);
        return Finish(new PayloadCompareResult
        {
            Mode = PayloadCompareMode.Text,
            LeftFormat = l.Format,
            RightFormat = r.Format,
            LeftPayload = left ?? string.Empty,
            RightPayload = right ?? string.Empty,
            Rows = rows,
            Approximate = approximate
        });
    }

    private static IReadOnlyList<KeyValuePair<string, string>> Flatten(ExtractedPayload p) =>
        p.Format == PayloadFormat.Json ? PayloadFlattener.Flatten(p.Json!.RootElement) : PayloadFlattener.Flatten(p.Xml!);

    /// <summary>
    /// Satırlar sol belgenin sırasıyla gelir; yalnızca sağda olan yollar sağ belgede kendilerinden önce gelen
    /// en yakın ortak yolun hemen arkasına yerleştirilir.
    /// </summary>
    private static List<PayloadDiffRow> CompareStructured(
        IReadOnlyList<KeyValuePair<string, string>> left,
        IReadOnlyList<KeyValuePair<string, string>> right)
    {
        var leftIndex = new Dictionary<string, int>(left.Count, StringComparer.Ordinal);
        for (int i = 0; i < left.Count; i++) leftIndex[left[i].Key] = i;
        var rightMap = new Dictionary<string, string>(right.Count, StringComparer.Ordinal);
        foreach (var kv in right) rightMap[kv.Key] = kv.Value;

        // after[i + 1]: sol satır i'den sonra gelecek "sadece sağ" satırlar; after[0]: en başa.
        var after = new List<PayloadDiffRow>?[left.Count + 1];
        int anchor = -1;
        foreach (var (path, value) in right)
        {
            if (leftIndex.TryGetValue(path, out int li))
            {
                anchor = li;
                continue;
            }
            (after[anchor + 1] ??= []).Add(new PayloadDiffRow(path, null, value, PayloadDiffStatus.OnlyRight));
        }

        var rows = new List<PayloadDiffRow>(left.Count + right.Count);
        if (after[0] is { } head) rows.AddRange(head);
        for (int i = 0; i < left.Count; i++)
        {
            var (path, lv) = left[i];
            if (rightMap.TryGetValue(path, out var rv))
            {
                var status = string.Equals(lv, rv, StringComparison.Ordinal) ? PayloadDiffStatus.Equal : PayloadDiffStatus.Changed;
                rows.Add(new PayloadDiffRow(path, lv, rv, status));
            }
            else
            {
                rows.Add(new PayloadDiffRow(path, lv, null, PayloadDiffStatus.OnlyLeft));
            }
            if (after[i + 1] is { } tail) rows.AddRange(tail);
        }
        return rows;
    }

    private static List<PayloadDiffRow> CompareText(string left, string right, PayloadCompareOptions options, out bool approximate)
    {
        var a = SplitLines(left);
        var b = SplitLines(right);
        var comparer = options.IgnoreLineWhitespace ? TrimmedComparer.Instance : StringComparer.Ordinal;
        var ops = LineDiff.Compute(a, b, options.MaxEditDistance, comparer, out approximate);

        var rows = new List<PayloadDiffRow>(ops.Count);
        int k = 0;
        while (k < ops.Count)
        {
            var op = ops[k];
            if (op.Kind == LineOpKind.Equal)
            {
                rows.Add(TextRow(a, b, op.LeftIndex, op.RightIndex, PayloadDiffStatus.Equal));
                k++;
                continue;
            }

            // Ardışık silme/ekleme bloğu: karşılıklı satırlar "Changed", artanlar tek taraflı.
            var deletes = new List<int>();
            var inserts = new List<int>();
            while (k < ops.Count && ops[k].Kind != LineOpKind.Equal)
            {
                if (ops[k].Kind == LineOpKind.Delete) deletes.Add(ops[k].LeftIndex);
                else inserts.Add(ops[k].RightIndex);
                k++;
            }

            int pairs = Math.Min(deletes.Count, inserts.Count);
            for (int p = 0; p < pairs; p++)
                rows.Add(TextRow(a, b, deletes[p], inserts[p], PayloadDiffStatus.Changed));
            for (int p = pairs; p < deletes.Count; p++)
                rows.Add(TextRow(a, b, deletes[p], -1, PayloadDiffStatus.OnlyLeft));
            for (int p = pairs; p < inserts.Count; p++)
                rows.Add(TextRow(a, b, -1, inserts[p], PayloadDiffStatus.OnlyRight));
        }
        return rows;
    }

    private static PayloadDiffRow TextRow(string[] a, string[] b, int li, int ri, PayloadDiffStatus status)
    {
        int? leftLine = li >= 0 ? li + 1 : null;
        int? rightLine = ri >= 0 ? ri + 1 : null;
        return new PayloadDiffRow(
            $"{leftLine?.ToString() ?? "-"}:{rightLine?.ToString() ?? "-"}",
            li >= 0 ? a[li] : null,
            ri >= 0 ? b[ri] : null,
            status, leftLine, rightLine);
    }

    private static string[] SplitLines(string text) =>
        text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');

    private static PayloadCompareResult Finish(PayloadCompareResult result)
    {
        int eq = 0, ch = 0, onlyLeft = 0, onlyRight = 0;
        foreach (var row in result.Rows)
        {
            switch (row.Status)
            {
                case PayloadDiffStatus.Equal: eq++; break;
                case PayloadDiffStatus.Changed: ch++; break;
                case PayloadDiffStatus.OnlyLeft: onlyLeft++; break;
                default: onlyRight++; break;
            }
        }
        return result with { EqualCount = eq, ChangedCount = ch, OnlyLeftCount = onlyLeft, OnlyRightCount = onlyRight };
    }

    private sealed class TrimmedComparer : StringComparer
    {
        public static readonly TrimmedComparer Instance = new();

        public override int Compare(string? x, string? y) =>
            string.CompareOrdinal(x?.Trim(), y?.Trim());

        public override bool Equals(string? x, string? y) =>
            x.AsSpan().Trim().SequenceEqual(y.AsSpan().Trim());

        public override int GetHashCode(string obj) => string.GetHashCode(obj.AsSpan().Trim());
    }
}
