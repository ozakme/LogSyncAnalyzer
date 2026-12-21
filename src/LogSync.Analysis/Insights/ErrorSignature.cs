using LogSync.Analysis.Search;
using LogSync.Core.Models;

namespace LogSync.Analysis.Insights;

/// <summary>Bir hatanın değişken kısımlarından arındırılmış kimliği; eşit imzalar aynı gruptadır.</summary>
public sealed record ErrorSignature
{
    public string? Source { get; init; }
    public string? StatusCode { get; init; }

    /// <summary>Paket adı atılmış istisna türü (ör. SQLException).</summary>
    public string? ExceptionType { get; init; }

    /// <summary>İlk uygulama (kütüphane olmayan) yığın satırı, satır numarasız.</summary>
    public string? Frame { get; init; }

    /// <summary>"Caused by" zincirindeki türler; en çok üç.</summary>
    public string Causes { get; init; } = string.Empty;

    /// <summary>ORA-/TNS-/PLS- kodları.</summary>
    public string ErrorCodes { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    /// <summary>İstisna metni ya da cevap gövdesindeki hata açıklaması.</summary>
    public string Detail { get; init; } = string.Empty;

    public string Title
    {
        get
        {
            var text = Detail.Length > 0 ? Detail : Message;
            if (ErrorCodes.Length > 0 && !text.Contains(ErrorCodes, StringComparison.Ordinal)) text = $"{ErrorCodes} {text}".TrimEnd();
            if (ExceptionType is null || text.Contains(ExceptionType, StringComparison.Ordinal)) return text.Length > 0 ? text : StatusCode ?? "Hata";
            return text.Length > 0 ? $"{ExceptionType}: {text}" : ExceptionType;
        }
    }

    public static ErrorSignature Of(LogEntry entry, LogExchange exchange, string body)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(body);
        var (type, text) = SignatureText.FindException(body);
        var message = SignatureText.Normalize(SignatureText.FullMessage(entry.Summary, body));
        var detail = SignatureText.Normalize(text ?? SignatureText.FindPayloadMessage(body));
        if (detail.Length > 0 && message.Contains(detail, StringComparison.Ordinal)) detail = string.Empty;
        return new ErrorSignature
        {
            Source = SignatureText.NormalizePath(EntrySource.Of(entry, exchange)),
            StatusCode = SignatureText.NormalizeStatus(entry.StatusCode),
            ExceptionType = type,
            Frame = SignatureText.FirstOwnFrame(body),
            Causes = SignatureText.FindCauses(body),
            ErrorCodes = SignatureText.FindErrorCodes(body),
            Message = message,
            Detail = detail,
        };
    }
}
