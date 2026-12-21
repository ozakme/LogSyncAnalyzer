using LogSync.Core.Models;

namespace LogSync.Core.Abstractions;

/// <summary>
/// Dosya dışındaki kayıt kaynağı (ör. veritabanı sorgusu). Üretilen her kaydın
/// <see cref="LogEntry.SourcePath"/> değeri <see cref="Id"/> ile aynı olmalıdır.
/// </summary>
public interface IEntrySource
{
    /// <summary>Oturumda benzersiz kimlik; dosyalardaki tam yolun karşılığı. Son "/" sonrası listede ad olarak görünür.</summary>
    string Id { get; }

    /// <summary>Dosyalar panelinde ayrıştırıcı adı yerine görünen tür (ör. "Oracle").</summary>
    string Kind { get; }

    /// <summary>Okuma sırasında atlanan/bozuk satır sayısı; okuma bitince geçerlidir.</summary>
    int ErrorCount { get; }

    IEnumerable<LogEntry> Read(IProgress<double> progress, CancellationToken cancellationToken);
}
