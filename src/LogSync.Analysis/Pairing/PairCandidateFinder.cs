using LogSync.Analysis.Search;
using LogSync.Core.Models;

namespace LogSync.Analysis.Pairing;

[Flags]
public enum CandidateReasons
{
    None = 0,
    SameKey = 1,        // RecordKey ya da MessageId/RelatesTo
    Operation = 2,
    Endpoint = 4,
    Thread = 8,
    Identifier = 16
}

/// <param name="Delay">Request'ten response'a geçen süre; zamanlardan biri bilinmiyorsa null.</param>
/// <param name="IsTaken">Aday şu an başka bir kayıtla eşleşmiş.</param>
public sealed record PairCandidate(LogEntry Entry, TimeSpan? Delay, CandidateReasons Reasons, bool IsTaken, int Score);

/// <summary>
/// Kesin eşi bulunamayan (ya da yanlış eşleşen) kayıt için olası karşı tarafları puanlar.
/// Karar vermez; en olasılar önce gelecek biçimde kullanıcıya sunar.
/// </summary>
public static class PairCandidateFinder
{
    /// <summary>Farklı dosyaların saatleri birebir tutmayabilir; response bu kadar önce görünebilir.</summary>
    private static readonly TimeSpan CrossFileClockSkew = TimeSpan.FromSeconds(5);

    /// <summary>Zaman bilinmiyorsa aynı dosyada bakılacak en uzak kayıt.</summary>
    private const long MaxSequenceDistance = 50;

    public static IReadOnlyList<PairCandidate> Find(EntryIndex index, LogEntry entry, int limit = 20,
        TimeSpan? maxDelay = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Direction == LogDirection.None) return [];

        var window = maxDelay ?? PairingOptions.Default.MaxResponseDelay;
        var wanted = entry.Direction == LogDirection.Request ? LogDirection.Response : LogDirection.Request;
        var ids = entry.Identifiers.Values.SelectMany(v => v).Where(v => !string.IsNullOrWhiteSpace(v)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<(PairCandidate Candidate, long Distance)>();

        for (int i = 0; i < index.Items.Count; i++)
        {
            if ((i & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var (other, exchange) = index.Items[i];
            if (other.Direction != wanted || exchange.PartnerOf(other)?.Id == entry.Id) continue;

            var (req, resp) = entry.Direction == LogDirection.Request ? (entry, other) : (other, entry);
            bool sameFile = string.Equals(req.SourcePath, resp.SourcePath, StringComparison.Ordinal);
            bool sameKey = SameText(req.RecordKey, resp.RecordKey) || SameText(req.MessageId, resp.RelatesTo);
            TimeSpan? delay = req.Timestamp is { } t0 && resp.Timestamp is { } t1 ? t1 - t0 : null;
            if (!sameKey && !InReach(req, resp, delay, sameFile, window)) continue;

            var reasons = CandidateReasons.None;
            int score = sameFile ? 5 : 0;
            if (sameKey) { reasons |= CandidateReasons.SameKey; score += 100; }
            if (OperationNameMatcher.AreCompatible(req.Operation, resp.Operation)) { reasons |= CandidateReasons.Operation; score += 40; }
            else if (!string.IsNullOrWhiteSpace(req.Operation) && !string.IsNullOrWhiteSpace(resp.Operation)) score -= 20;
            if (SameText(req.Endpoint, resp.Endpoint)) { reasons |= CandidateReasons.Endpoint; score += 20; }
            if (sameFile && SameText(req.ThreadId, resp.ThreadId)) { reasons |= CandidateReasons.Thread; score += 20; }
            if (ids.Count > 0 && other.Identifiers.Values.Any(v => v.Any(ids.Contains))) { reasons |= CandidateReasons.Identifier; score += 25; }
            if (!exchange.IsComplete) score += 10;

            long distance = delay is { } d ? Math.Abs(d.Ticks) : long.MaxValue / 2 + Math.Abs(resp.Sequence - req.Sequence);
            found.Add((new PairCandidate(other, delay, reasons, exchange.IsComplete, score), distance));
        }

        return found.OrderByDescending(f => f.Candidate.Score).ThenBy(f => f.Distance).ThenBy(f => f.Candidate.Entry.Id)
            .Take(limit).Select(f => f.Candidate).ToList();
    }

    private static bool InReach(LogEntry req, LogEntry resp, TimeSpan? delay, bool sameFile, TimeSpan window)
    {
        if (delay is { } d) return d <= window && d >= (sameFile ? TimeSpan.Zero : -CrossFileClockSkew);
        return sameFile && resp.Sequence > req.Sequence && resp.Sequence - req.Sequence <= MaxSequenceDistance;
    }

    private static bool SameText(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
