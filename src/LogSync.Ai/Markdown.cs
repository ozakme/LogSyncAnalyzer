using System.Text;

namespace LogSync.Ai;

public enum MdInlineKind { Text, Bold, Code, Record }

/// <summary><paramref name="Record"/>: [K3] için 3; yalnız <see cref="MdInlineKind.Record"/> türünde dolu.</summary>
public sealed record MdInline(MdInlineKind Kind, string Text, int Record = 0);

public enum MdBlockKind { Paragraph, Heading, Bullet, Numbered, Quote, Code, TableRow, Rule }

/// <summary>
/// <paramref name="Level"/>: başlık düzeyi ya da liste girintisi. <paramref name="Marker"/>: numaralı maddenin numarası ya da
/// kod bloğunun dili. Tablo satırında hücreler <paramref name="Cells"/> içindedir.
/// </summary>
public sealed record MdBlock(MdBlockKind Kind, IReadOnlyList<MdInline> Inlines, int Level = 0, string Marker = "", string Code = "",
    IReadOnlyList<IReadOnlyList<MdInline>>? Cells = null);

/// <summary>
/// Model yanıtı için küçük Markdown ayrıştırıcı. Yalnız düz metin parçaları üretir: HTML, bağlantı ve resim söz dizimi
/// yorumlanmaz, olduğu gibi metin kalır.
/// </summary>
public static class Markdown
{
    public static IReadOnlyList<MdBlock> Parse(string text)
    {
        var blocks = new List<MdBlock>();
        var paragraph = new StringBuilder();
        void Flush()
        {
            if (paragraph.Length > 0) blocks.Add(new(MdBlockKind.Paragraph, Inline(paragraph.ToString())));
            paragraph.Clear();
        }

        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var raw = lines[i].TrimEnd();
            var line = raw.TrimStart();
            int indent = raw.Length - line.Length;

            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                Flush();
                var fence = line[..3];
                var language = line.TrimStart('`', '~').Trim();
                var code = new StringBuilder();
                // Akış sürerken kapanış gelmemiş olabilir; kalan satırlar kod sayılır.
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal); i++)
                    code.Append(code.Length > 0 ? "\n" : "").Append(lines[i].TrimEnd('\r'));
                blocks.Add(new(MdBlockKind.Code, [], Marker: language, Code: code.ToString()));
                continue;
            }
            if (line.Length == 0) { Flush(); continue; }

            int hashes = line.TakeWhile(c => c == '#').Count();
            if (hashes is >= 1 and <= 6 && line.Length > hashes && line[hashes] == ' ')
            {
                Flush();
                blocks.Add(new(MdBlockKind.Heading, Inline(line[(hashes + 1)..].TrimEnd('#', ' ')), hashes));
            }
            else if (line.Length >= 3 && line.All(c => c == line[0]) && line[0] is '-' or '*' or '_' && line.Length >= 3 && line.Distinct().Count() == 1)
            {
                Flush();
                blocks.Add(new(MdBlockKind.Rule, []));
            }
            else if (line.Length > 2 && line[0] is '-' or '*' or '+' or '•' && line.Length > 2 && line[1] == ' ')
            {
                Flush();
                blocks.Add(new(MdBlockKind.Bullet, Inline(line[2..].TrimStart()), Math.Min(4, indent / 2)));
            }
            else if (NumberedLength(line) is var n and > 0)
            {
                Flush();
                blocks.Add(new(MdBlockKind.Numbered, Inline(line[(n + 2)..].TrimStart()), Math.Min(4, indent / 2), line[..n]));
            }
            else if (line[0] == '>')
            {
                Flush();
                blocks.Add(new(MdBlockKind.Quote, Inline(line[1..].TrimStart())));
            }
            else if (line[0] == '|' && line.Length > 1)
            {
                Flush();
                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                if (!cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':')))
                    blocks.Add(new(MdBlockKind.TableRow, [], Cells: cells.Select(Inline).ToList()));
            }
            else
            {
                if (paragraph.Length > 0) paragraph.Append('\n');
                paragraph.Append(line);
            }
        }
        Flush();
        return blocks;
    }

    private static int NumberedLength(string line)
    {
        int n = 0;
        while (n < line.Length && n < 4 && char.IsAsciiDigit(line[n])) n++;
        return n > 0 && n + 2 < line.Length && line[n] is '.' or ')' && line[n + 1] == ' ' ? n : 0;
    }

    public static IReadOnlyList<MdInline> Inline(string text)
    {
        var parts = new List<MdInline>();
        Append(text, bold: false, parts);
        return parts;
    }

    private static void Append(string text, bool bold, List<MdInline> parts)
    {
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length > 0) parts.Add(new(bold ? MdInlineKind.Bold : MdInlineKind.Text, plain.ToString()));
            plain.Clear();
        }

        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '`' && text.IndexOf('`', i + 1) is var close and > 0 && close > i + 1)
            {
                Flush();
                parts.Add(new(MdInlineKind.Code, text[(i + 1)..close]));
                i = close + 1;
            }
            else if (!bold && string.CompareOrdinal(text, i, "**", 0, 2) == 0 && text.IndexOf("**", i + 2, StringComparison.Ordinal) is var end and > 0 && end > i + 2)
            {
                Flush();
                Append(text[(i + 2)..end], bold: true, parts);
                i = end + 2;
            }
            else if (text[i] == '[' && Records(text, i, out int next) is { Count: > 0 } numbers)
            {
                Flush();
                foreach (int n in numbers) parts.Add(new(MdInlineKind.Record, $"K{n}", n));
                i = next;
            }
            else plain.Append(text[i++]);
        }
        Flush();
    }

    /// <summary>[K1], [K1, K4] ve [K2-K5] biçimleri; başka köşeli parantez metindir.</summary>
    private static List<int>? Records(string text, int start, out int next)
    {
        next = start;
        int close = text.IndexOf(']', start, Math.Min(80, text.Length - start));
        if (close < 0) return null;
        var result = new List<int>();
        foreach (var item in text[(start + 1)..close].Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = item.Split(['-', '–'], 2);
            if (!Number(ends[0], out int from)) return null;
            int to = from;
            if (ends.Length == 2 && (!Number(ends[1], out to) || to < from || to - from > 20)) return null;
            for (int n = from; n <= to; n++) result.Add(n);
        }
        next = close + 1;
        return result;
    }

    private static bool Number(string s, out int n)
    {
        n = 0;
        return s.Length is > 1 and <= 6 && s[0] is 'K' or 'k' && s.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0 && int.TryParse(s.AsSpan(1), out n) && n > 0;
    }
}
