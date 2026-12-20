namespace LogSync.Analysis.Compare;

public enum PayloadFormat { Text, Json, Xml }

public enum PayloadCompareMode { Structured, Text }

public enum PayloadDiffStatus { Equal, Changed, OnlyLeft, OnlyRight }

/// <summary>
/// Yapısal modda <see cref="Path"/> JSON için <c>$.a.b[0]</c>, XML için <c>/Envelope[1]/Body[1]/X[1]/@attr</c>.
/// Metin modunda <see cref="Path"/> <c>"sol:sağ"</c> satır numaralarıdır (1 tabanlı, yoksa "-").
/// </summary>
public sealed record PayloadDiffRow(
    string Path,
    string? Left,
    string? Right,
    PayloadDiffStatus Status,
    int? LeftLine = null,
    int? RightLine = null);

public sealed record PayloadCompareOptions
{
    public static PayloadCompareOptions Default { get; } = new();

    /// <summary>Metin farkında Myers algoritmasının en çok düzenleme sayısı; aşılırsa yaklaşık sonuç verilir.</summary>
    public int MaxEditDistance { get; init; } = 1000;

    /// <summary>Metin modunda satır başı/sonu boşlukları yok sayılır.</summary>
    public bool IgnoreLineWhitespace { get; init; }
}

public sealed record PayloadCompareResult
{
    public PayloadCompareMode Mode { get; init; }
    public PayloadFormat LeftFormat { get; init; }
    public PayloadFormat RightFormat { get; init; }

    /// <summary>Gövdeden ayıklanan yük (başlık bloğu atılmış); metin modunda özgün metin.</summary>
    public string LeftPayload { get; init; } = string.Empty;
    public string RightPayload { get; init; } = string.Empty;

    public IReadOnlyList<PayloadDiffRow> Rows { get; init; } = [];

    /// <summary>Metin farkı düzenleme sınırını aştı; değişen orta bölüm blok olarak eşlendi.</summary>
    public bool Approximate { get; init; }

    public int EqualCount { get; init; }
    public int ChangedCount { get; init; }
    public int OnlyLeftCount { get; init; }
    public int OnlyRightCount { get; init; }

    public bool AreEqual => ChangedCount == 0 && OnlyLeftCount == 0 && OnlyRightCount == 0;
}
