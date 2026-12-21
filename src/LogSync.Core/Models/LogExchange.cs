namespace LogSync.Core.Models;

/// <summary>Request ile response'un hangi kuralla eşleştirildiği (güven sırasına göre).</summary>
public enum PairingMethod
{
    None,
    SameRecord,         // Aynı satırdan bölündü (DB export)
    MessageIdRelatesTo, // SOAP/WS-Addressing başlıkları
    ThreadAndOperation, // svclog: ThreadID + X / XResponse + sıra
    UrlOrder,           // OkHttp: aynı URL, sıra
    BlockOrder,         // API test formatı: ardışık bloklar
    Manual              // Kullanıcı aday listesinden seçti
}

/// <summary>Bir istek ve (varsa) cevabı. Tek taraflı kayıtlar da exchange olarak temsil edilir.</summary>
public sealed record LogExchange
{
    public LogEntry? Request { get; init; }
    public LogEntry? Response { get; init; }
    public PairingMethod Method { get; init; }

    public LogEntry Primary => Request ?? Response
        ?? throw new InvalidOperationException("Exchange en az bir kayıt içermeli.");

    public DateTimeOffset? StartTime => Request?.Timestamp ?? Response?.Timestamp;

    public TimeSpan? Duration =>
        Request?.Timestamp is { } start && Response?.Timestamp is { } end && end >= start
            ? end - start
            : null;

    public bool IsComplete => Request is not null && Response is not null;

    /// <summary>Verilen kaydın karşı tarafı; eşi yoksa null.</summary>
    public LogEntry? PartnerOf(LogEntry entry) =>
        !IsComplete ? null : Request!.Id == entry.Id ? Response : Request;
}
