namespace LogSync.Analysis.Compare;

public enum LineOpKind { Equal, Delete, Insert }

/// <summary><see cref="LeftIndex"/>/<see cref="RightIndex"/> 0 tabanlı; ilgisiz tarafta -1.</summary>
public readonly record struct LineOp(LineOpKind Kind, int LeftIndex, int RightIndex);

/// <summary>
/// Satır bazlı fark: ortak baş/son atılır, orta bölüme Myers O((N+M)·D) uygulanır.
/// D <c>maxEdits</c>'i aşarsa orta bölüm tümüyle silinip eklenmiş sayılır (approximate = true).
/// </summary>
public static class LineDiff
{
    public static IReadOnlyList<LineOp> Compute(IReadOnlyList<string> left, IReadOnlyList<string> right,
        int maxEdits, StringComparer comparer, out bool approximate)
    {
        approximate = false;
        var ops = new List<LineOp>(Math.Max(left.Count, right.Count));

        int prefix = 0;
        while (prefix < left.Count && prefix < right.Count && comparer.Equals(left[prefix], right[prefix]))
            prefix++;

        int suffix = 0;
        while (suffix < left.Count - prefix && suffix < right.Count - prefix &&
               comparer.Equals(left[left.Count - 1 - suffix], right[right.Count - 1 - suffix]))
            suffix++;

        for (int i = 0; i < prefix; i++) ops.Add(new LineOp(LineOpKind.Equal, i, i));

        int n = left.Count - prefix - suffix;
        int m = right.Count - prefix - suffix;
        var middle = Myers(left, right, prefix, n, m, maxEdits, comparer);
        if (middle is null)
        {
            approximate = true;
            for (int i = 0; i < n; i++) ops.Add(new LineOp(LineOpKind.Delete, prefix + i, -1));
            for (int j = 0; j < m; j++) ops.Add(new LineOp(LineOpKind.Insert, -1, prefix + j));
        }
        else
        {
            ops.AddRange(middle);
        }

        for (int k = 0; k < suffix; k++)
            ops.Add(new LineOp(LineOpKind.Equal, left.Count - suffix + k, right.Count - suffix + k));
        return ops;
    }

    private static List<LineOp>? Myers(IReadOnlyList<string> a, IReadOnlyList<string> b, int offset,
        int n, int m, int maxEdits, StringComparer comparer)
    {
        var result = new List<LineOp>();
        if (n == 0 && m == 0) return result;
        int max = Math.Min(n + m, Math.Max(0, maxEdits));
        if (n == 0 || m == 0)
        {
            if (n + m > maxEdits) return null;
            for (int i = 0; i < n; i++) result.Add(new LineOp(LineOpKind.Delete, offset + i, -1));
            for (int j = 0; j < m; j++) result.Add(new LineOp(LineOpKind.Insert, -1, offset + j));
            return result;
        }

        // v[k + max] = k köşegenindeki en uzak x. Her d adımının v'si geri izleme için saklanır (O(D²) bellek).
        var v = new int[2 * max + 2];
        var trace = new List<int[]>();
        int found = -1;

        for (int d = 0; d <= max && found < 0; d++)
        {
            trace.Add((int[])v.Clone());
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[k - 1 + max] < v[k + 1 + max])
                    ? v[k + 1 + max]
                    : v[k - 1 + max] + 1;
                int y = x - k;
                while (x < n && y < m && comparer.Equals(a[offset + x], b[offset + y])) { x++; y++; }
                v[k + max] = x;
                if (x >= n && y >= m) { found = d; break; }
            }
        }
        if (found < 0) return null;

        // Geri izleme: (n, m)'den (0, 0)'a.
        var reversed = new List<LineOp>();
        int cx = n, cy = m;
        for (int d = found; d > 0; d--)
        {
            var vPrev = trace[d];
            int k = cx - cy;
            int prevK = k == -d || (k != d && vPrev[k - 1 + max] < vPrev[k + 1 + max]) ? k + 1 : k - 1;
            int prevX = vPrev[prevK + max];
            int prevY = prevX - prevK;

            while (cx > prevX && cy > prevY)
            {
                cx--; cy--;
                reversed.Add(new LineOp(LineOpKind.Equal, offset + cx, offset + cy));
            }

            if (cx == prevX) reversed.Add(new LineOp(LineOpKind.Insert, -1, offset + prevY));
            else reversed.Add(new LineOp(LineOpKind.Delete, offset + prevX, -1));
            cx = prevX; cy = prevY;
        }
        while (cx > 0 && cy > 0)
        {
            cx--; cy--;
            reversed.Add(new LineOp(LineOpKind.Equal, offset + cx, offset + cy));
        }

        reversed.Reverse();
        return reversed;
    }
}
