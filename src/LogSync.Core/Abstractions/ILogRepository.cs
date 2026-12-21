namespace LogSync.Core.Abstractions;

/// <summary>
/// Kayıt gövdelerinin tutulduğu yer. Uygulama SQLite (disk) uygulamasını,
/// testler bellek içi uygulamayı kullanır. Metadata (LogEntry) bellekte kalır.
/// </summary>
public interface ILogRepository : IDisposable
{
    /// <summary>Gövdeleri id → metin olarak toplu ekler.</summary>
    void AddBodies(IReadOnlyList<(long Id, string Body)> bodies);

    /// <summary>Gövdeyi döner; yoksa boş metin.</summary>
    string GetBody(long id);

    /// <summary>
    /// Gövdesinde <paramref name="text"/> geçen (büyük/küçük harf duyarsız alt dize) kayıtların id'leri.
    /// </summary>
    IReadOnlySet<long> FindIdsContaining(string text, CancellationToken cancellationToken = default);

    /// <summary>Belirtilen id'lerin gövdelerini siler (dosya kaldırıldığında).</summary>
    void Remove(IReadOnlyCollection<long> ids);

    void Clear();
}
