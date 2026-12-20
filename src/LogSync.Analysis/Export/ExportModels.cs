namespace LogSync.Analysis.Export;

public enum ExportFormat { Csv, Xlsx, Json }

public sealed record ExportOptions
{
    /// <summary>Gövde kolonu yazılsın mı.</summary>
    public bool IncludeBodies { get; init; } = true;

    /// <summary>
    /// Gövde için üst sınır (karakter). Aşılırsa kırpılır ve sona <see cref="LogExporter.TruncationMarker"/> eklenir.
    /// XLSX'te ayrıca Excel'in 32.767 karakter hücre sınırı uygulanır.
    /// </summary>
    public int MaxBodyChars { get; init; } = 32_000;

    /// <summary>Zamanın çevrileceği saat dilimi. null: makinenin yerel saat dilimi.</summary>
    public TimeZoneInfo? TimeZone { get; init; }

    /// <summary>XLSX sayfa adı.</summary>
    public string SheetName { get; init; } = "LogSync Export";
}

/// <param name="Exchanges">Yazılan exchange sayısı.</param>
/// <param name="Rows">Yazılan kayıt satırı sayısı (başlık hariç).</param>
/// <param name="TruncatedCells">Kırpılan hücre sayısı.</param>
/// <param name="SkippedRows">XLSX satır sınırı (1.048.576) nedeniyle yazılamayan satırlar.</param>
public sealed record ExportResult(int Exchanges, int Rows, int TruncatedCells, int SkippedRows);

/// <summary>Bir dışa aktarma satırı (exchange'in bir tarafı).</summary>
public sealed record ExportRow(
    int PairNo,
    string Direction,
    DateTime? LocalTime,
    string Level,
    string Status,
    string File,
    string EndpointOrOperation,
    string Summary,
    string? Body,
    bool BodyTruncated);
