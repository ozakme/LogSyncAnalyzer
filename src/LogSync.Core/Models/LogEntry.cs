namespace LogSync.Core.Models;

public enum LogLevel { Unknown, Trace, Debug, Info, Warning, Error, Fatal }

/// <summary>Kaydın bir mesaj alışverişindeki yeri.</summary>
public enum LogDirection { None, Request, Response }

/// <summary>
/// Tüm parser'ların ürettiği ortak kayıt. v4'ten farklar:
/// zaman bilinmiyorsa <see cref="Timestamp"/> null'dır (DateTime.Now uydurulmaz),
/// eşleştirme için gereken ipuçları (Operation, ThreadId, MessageId, RelatesTo) ayrı alanlardır.
/// </summary>
public sealed record LogEntry
{
    /// <summary>Yükleme sırasında atanan, oturum içinde benzersiz sıra numarası.</summary>
    public long Id { get; init; }

    /// <summary>Kaynak dosyanın tam yolu (aynı adlı farklı dosyalar karışmasın diye).</summary>
    public required string SourcePath { get; init; }

    /// <summary>Dosya içindeki sıra; aynı zaman damgalı kayıtların sırasını korur.</summary>
    public long Sequence { get; init; }

    public DateTimeOffset? Timestamp { get; init; }
    public LogLevel Level { get; init; } = LogLevel.Info;
    public LogDirection Direction { get; init; } = LogDirection.None;

    /// <summary>Kaynak biçimi: svclog, dbxml, xml, json, logcat, okhttp, apitest, charles, weblogic, text.</summary>
    public string Format { get; init; } = "text";

    public string Summary { get; init; } = string.Empty;

    /// <summary>
    /// Ham gövde. Parser doldurur; uygulama katmanı gövdeyi <see cref="Abstractions.ILogRepository"/>'ye
    /// taşıyıp bellekteki kopyayı boşaltabilir (o durumda <see cref="BodyLength"/> korunur).
    /// </summary>
    public string Body { get; init; } = string.Empty;
    public int BodyLength { get; init; }

    public string? Endpoint { get; init; }
    public string? Operation { get; init; }
    public string? Tag { get; init; }
    public string? StatusCode { get; init; }

    // Eşleştirme ipuçları
    public string? ThreadId { get; init; }
    public string? MessageId { get; init; }
    public string? RelatesTo { get; init; }

    /// <summary>
    /// Aynı fiziksel kayıttan bölünmüş request/response parçaları için ortak anahtar
    /// (ör. DB export satırının ID'si). Doluysa eşleştirme kesindir.
    /// </summary>
    public string? RecordKey { get; init; }

    /// <summary>TCKN, GSM, SessionId vb. → değer listesi.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Identifiers { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();

    public string SourceFileName => Path.GetFileName(SourcePath);
}
