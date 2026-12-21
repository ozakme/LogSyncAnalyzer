using System.Runtime.CompilerServices;
using LogSync.Analysis.Insights;

namespace LogSync.App.Services;

/// <summary>
/// Analiz penceresinin kapanıp açılınca korunan durumu. Mod kapalıyken hiç oluşmasın diye DI'a yazılmaz;
/// oturuma zayıf bağlıdır.
/// </summary>
public sealed class InsightsState
{
    private static readonly ConditionalWeakTable<LogSession, InsightsState> States = new();
    private readonly Slot _listed = new(), _all = new();

    public static InsightsState For(LogSession session) => States.GetValue(session, _ => new InsightsState());

    public bool ShowSlow { get; set; }
    public bool AllEntries { get; set; }
    public string Search { get; set; } = string.Empty;
    public (string Column, bool Desc) GroupSort { get; set; } = ("count", true);
    public (string Column, bool Desc) CallSort { get; set; } = ("p95", true);

    /// <summary>Açık grup; imza değer eşitliği taşıdığından yeniden hesaplamada da bulunur.</summary>
    public ErrorSignature? Open { get; set; }
    public int Position { get; set; }

    public Slot Current => AllEntries ? _all : _listed;

    /// <summary>Bir kapsamın sonucu. Kaynağa zayıf başvuru: temizlenen oturumun kayıtları bellekte tutulmaz.</summary>
    public sealed class Slot
    {
        private WeakReference<object>? _source;

        public ErrorGroupResult? Errors { get; private set; }
        public SlowCallResult? Calls { get; private set; }

        public bool IsFor(object source) => _source is not null && _source.TryGetTarget(out var s) && ReferenceEquals(s, source);

        public void Set(object source, ErrorGroupResult errors, SlowCallResult calls)
        {
            _source = new WeakReference<object>(source);
            (Errors, Calls) = (errors, calls);
        }
    }
}
