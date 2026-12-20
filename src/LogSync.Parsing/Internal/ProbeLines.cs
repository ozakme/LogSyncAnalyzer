using System.Text.RegularExpressions;
using LogSync.Core.Abstractions;

namespace LogSync.Parsing.Internal;

/// <summary>Biçim tespiti için probe başındaki satırlar (yalnızca ilk ~64 KB; dosyanın tamamı okunmaz).</summary>
internal static partial class ProbeLines
{
    [GeneratedRegex(@"^\s*(Branch Name|Build Time|Last Commit ID|Git Branch|Build Number)\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex BannerRegex();

    /// <summary>Dosya başına eklenen build/branch bilgisi satırı mı?</summary>
    public static bool IsBanner(string line) => line.Length < 300 && BannerRegex().IsMatch(line);

    /// <summary>Boş olmayan, temizlenmiş ilk <paramref name="max"/> satır (yarım son satır hariç).</summary>
    public static List<string> Lines(FileProbe probe, int max = 200)
    {
        var result = new List<string>(Math.Min(max, 64));
        var head = probe.Head;
        int pos = 0;
        bool truncated = head.Length >= 16 * 1024; // probe kesilmiş olabilir; son satırı atla
        while (pos < head.Length && result.Count < max)
        {
            int nl = head.IndexOf('\n', pos);
            if (nl < 0 && truncated) break;
            int end = nl < 0 ? head.Length : nl;
            var line = head[pos..end].TrimEnd('\r');
            if (line.Contains('\0')) line = line.Replace("\0", "");
            if (line.Contains('\x1B')) line = TextUtil.StripAnsi(line);
            line = line.TrimStart('\uFEFF');
            if (line.Trim().Length > 0) result.Add(line);
            if (nl < 0) break;
            pos = nl + 1;
        }
        return result;
    }
}
