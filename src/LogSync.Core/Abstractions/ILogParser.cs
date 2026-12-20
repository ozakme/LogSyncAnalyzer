using System.Text;
using LogSync.Core.Models;

namespace LogSync.Core.Abstractions;

/// <summary>Parser seçimi için dosyanın başından okunan örnek.</summary>
public sealed record FileProbe(string Path, string Head, Encoding Encoding);

public sealed record ParseContext(
    string SourcePath,
    Encoding Encoding,
    IProgress<double>? Progress = null);

/// <summary>
/// v5 parser sözleşmesi: kayıtlar akış halinde üretilir (tüm dosya belleğe alınmaz)
/// ve iptal belirteci her kayıtta kontrol edilir.
/// </summary>
public interface ILogParser
{
    string Name { get; }

    /// <summary>0 = işleyemez; büyük değer = daha uygun. En yüksek puanlı parser seçilir.</summary>
    int Score(FileProbe probe);

    IEnumerable<LogEntry> Parse(Stream stream, ParseContext context, CancellationToken cancellationToken);
}
