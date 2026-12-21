using LogSync.Core.Models;

namespace LogSync.Analysis.Pairing;

/// <summary>
/// Request/response kayıtlarını <see cref="LogExchange"/>'lere eşleştirir.
/// Her girdi tam olarak bir exchange'te yer alır; çıktı StartTime → dosya → Sequence sırasındadır.
/// </summary>
public interface IPairingEngine
{
    /// <summary>
    /// Tüm kayıtları baştan eşleştirir. Deterministiktir ve O(n log n) çalışır; uygulama her dosya
    /// yüklemesinden sonra oturumdaki tüm kayıtlarla yeniden çağırabilir (1M kayıt ≈ 1-2 sn).
    /// </summary>
    IReadOnlyList<LogExchange> Pair(IEnumerable<LogEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>
    /// Kullanıcının seçtiği eşleri (request Id → response Id) kurallardan önce bağlar;
    /// kurallar kalan kayıtlara uygulanır. Artık yüklü olmayan kayıtların bağları atlanır.
    /// </summary>
    IReadOnlyList<LogExchange> Pair(IEnumerable<LogEntry> entries, IReadOnlyDictionary<long, long> manualLinks,
        CancellationToken cancellationToken = default);
}

public sealed record PairingOptions
{
    public static PairingOptions Default { get; } = new();

    /// <summary>Zamana dayalı kurallarda (ThreadAndOperation, UrlOrder) request→response en uzun süre.</summary>
    public TimeSpan MaxResponseDelay { get; init; } = TimeSpan.FromMinutes(10);
}
