using LogSync.Analysis.Formatting;

namespace LogSync.App.Components.Shared;

public readonly record struct CodeSegment(int Start, int Length, string? Css, bool Marked);

/// <summary>
/// Sözdizimi span'leri ile arama vurgularını tek bir parça listesinde birleştirir.
/// Span'ler sıralı ve çakışmasızdır; vurgular span sınırlarında bölünür.
/// </summary>
public static class CodeSegments
{
    public static IReadOnlyList<CodeSegment> Build(string text, IReadOnlyList<HighlightSpan> spans, IReadOnlyList<string> marks)
    {
        var markRanges = FindMarks(text, marks);

        // Önce boşlukları "text" parçasıyla doldurulmuş tam bir sözdizimi kapsaması üret.
        var syntax = new List<(int Start, int End, string? Css)>(spans.Count * 2 + 1);
        var pos = 0;
        foreach (var s in spans)
        {
            if (s.Start < pos || s.Length <= 0 || s.Start + s.Length > text.Length) continue;
            if (s.Start > pos) syntax.Add((pos, s.Start, null));
            syntax.Add((s.Start, s.Start + s.Length, CssOf(s.Kind)));
            pos = s.Start + s.Length;
        }
        if (pos < text.Length) syntax.Add((pos, text.Length, null));

        if (markRanges.Count == 0)
            return syntax.Select(x => new CodeSegment(x.Start, x.End - x.Start, x.Css, false)).ToList();

        var result = new List<CodeSegment>(syntax.Count + markRanges.Count * 2);
        var mi = 0;
        foreach (var (start, end, css) in syntax)
        {
            var cur = start;
            while (cur < end)
            {
                while (mi < markRanges.Count && markRanges[mi].End <= cur) mi++;
                if (mi < markRanges.Count && markRanges[mi].Start <= cur)
                {
                    var stop = Math.Min(end, markRanges[mi].End);
                    result.Add(new CodeSegment(cur, stop - cur, css, true));
                    cur = stop;
                }
                else
                {
                    var stop = mi < markRanges.Count ? Math.Min(end, markRanges[mi].Start) : end;
                    result.Add(new CodeSegment(cur, stop - cur, css, false));
                    cur = stop;
                }
            }
        }
        return result;
    }

    public static int CountMarks(string text, IReadOnlyList<string> marks) => FindMarks(text, marks).Count;

    private static List<(int Start, int End)> FindMarks(string text, IReadOnlyList<string> marks)
    {
        var ranges = new List<(int Start, int End)>();
        foreach (var m in marks)
        {
            if (string.IsNullOrWhiteSpace(m)) continue;
            var idx = 0;
            while ((idx = text.IndexOf(m, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                ranges.Add((idx, idx + m.Length));
                idx += m.Length;
                if (ranges.Count > 5_000) break;
            }
        }
        ranges.Sort((a, b) => a.Start.CompareTo(b.Start));

        // Çakışan vurguları birleştir.
        var merged = new List<(int Start, int End)>(ranges.Count);
        foreach (var r in ranges)
        {
            if (merged.Count > 0 && r.Start <= merged[^1].End)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, r.End));
            else
                merged.Add(r);
        }
        return merged;
    }

    private static string? CssOf(HighlightKind kind) => kind switch
    {
        HighlightKind.Tag => "tk-tag",
        HighlightKind.Attribute => "tk-attr",
        HighlightKind.String => "tk-str",
        HighlightKind.Number => "tk-num",
        HighlightKind.Key => "tk-key",
        HighlightKind.Punctuation => "tk-punc",
        HighlightKind.Keyword => "tk-kw",
        HighlightKind.Comment => "tk-com",
        _ => null,
    };
}
