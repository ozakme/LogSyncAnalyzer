using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using LogSync.Core.Models;

namespace LogSync.App.Services;

public enum ViewMode { Timeline, ByFile }

/// <summary>İzlenen akış: <paramref name="Key"/> null ise dosyadaki thread, doluysa o kimlik (ör. Session).</summary>
public sealed record FollowTarget(string SourcePath, string? Key, string Value)
{
    public static FollowTarget? Thread(LogEntry e) =>
        string.IsNullOrWhiteSpace(e.ThreadId) ? null : new(e.SourcePath, null, e.ThreadId);

    public static FollowTarget? Session(LogEntry e)
    {
        foreach (var (key, values) in e.Identifiers)
            if (key.Contains("session", StringComparison.OrdinalIgnoreCase) && values.Count > 0)
                return new(e.SourcePath, key, values[0]);
        return null;
    }
}

public enum AiTask { ExplainError, ExplainPair, SummarizeFlow, TicketDraft }

/// <summary>Kullanıcının yapay zekâya sormak istediği kayıtlar. Gönderim yok; panel önce önizleme gösterir.</summary>
public sealed record AiRequest(AiTask Task, IReadOnlyList<LogEntry> Entries);

/// <summary>Açık mod penceresi. DatabaseLookup doluysa veritabanı penceresi o kimlikle açılır.</summary>
public enum ModePanel { None, Modes, Database, Insights, Ai }

public sealed record RowMenuState(EntryRow Row, double X, double Y);

/// <summary>
/// Ekranın durumu: filtreler, son arama sonucu, seçim. Filtre değişince aramayı
/// 250 ms gecikmeyle (debounce) yeniden çalıştırır; yeni istek eskisini iptal eder.
/// </summary>
public sealed class UiState : IDisposable
{
    private readonly LogSession _session;
    private readonly SettingsService _settings;
    private readonly Timer _debounce;
    private int _searchVersion;

    public UiState(LogSession session, SettingsService settings)
    {
        _session = session;
        _settings = settings;
        PairAware = settings.Current.PairAware;
        _debounce = new Timer(_ => _ = RunSearchAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _session.Changed += OnSessionChanged;
        _session.ProgressChanged += () => Changed?.Invoke();
    }

    public event Action? Changed;

    // ── Filtreler ──
    public List<string> Keywords { get; } = new();
    public List<string> Excludes { get; } = new();
    public HashSet<LogLevel> Levels { get; } = new();          // boş = hepsi
    public HashSet<LogDirection> Directions { get; } = new();  // boş = hepsi
    public TimeOnly? TimeFrom { get; set; }
    public TimeOnly? TimeTo { get; set; }
    public DateOnly? DateFrom { get; set; }
    public DateOnly? DateTo { get; set; }
    public bool OnlyMatches { get; set; } = true;
    public List<string> HiddenSources { get; } = new();
    public string? OnlySource { get; private set; }
    public FollowTarget? Follow { get; private set; }
    public (DateTimeOffset From, DateTimeOffset To)? Range { get; private set; }
    public bool HasViewFilters => HiddenSources.Count > 0 || OnlySource is not null || Follow is not null || Range is not null;

    private (bool OnlyMatches, LogLevel[] Levels, LogDirection[] Directions)? _beforeFollow;
    private bool _scrollToSelected;
    public bool PairAware { get; set; }

    // ── Görünüm ──
    public ViewMode ViewMode { get; set; } = ViewMode.Timeline;
    public EntrySearchResult Result { get; private set; } = EntrySearchResult.Empty;
    /// <summary>Listelenen kayıtların zaman çizelgesi; her aramada bir kez hesaplanır.</summary>
    public TimelineHistogram? Timeline { get; private set; }

    /// <summary>Açık sağ tık menüsü.</summary>
    public RowMenuState? Menu { get; private set; }
    public bool IsSearching { get; private set; }
    public TimeSpan LastSearchTime { get; private set; }
    public EntryRow? Selected { get; private set; }

    /// <summary>Kullanıcı "bul" dedi: detayda seçili kaydın eşi de gösterilir.</summary>
    public bool PartnerShown { get; private set; }

    /// <summary>Kesin eş yoksa ya da "diğer adaylar" istendiyse dolu; aday listesi kapalıyken null.</summary>
    public IReadOnlyList<PairCandidate>? Candidates { get; private set; }

    /// <summary>Tablonun görünür alana kaydıracağı kayıt; tablo kaydırınca sıfırlar.</summary>
    public long? ScrollTarget { get; set; }

    public HashSet<long> CompareSelection { get; } = new();
    public string? Toast { get; private set; }

    public bool HasKeywords => Keywords.Count > 0;

    public void AddKeyword(string? value) => AddChip(Keywords, value);
    public void AddExclude(string? value) => AddChip(Excludes, value);

    public void RemoveKeyword(string value) { Keywords.Remove(value); Refresh(); }
    public void RemoveExclude(string value) { Excludes.Remove(value); Refresh(); }

    private void AddChip(List<string> list, string? value)
    {
        foreach (var part in (value ?? string.Empty).Split(['\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var v = part.Trim();
            if (v.Length > 0 && !list.Contains(v, StringComparer.OrdinalIgnoreCase))
                list.Add(v);
        }
        Refresh();
    }

    public void ToggleLevel(LogLevel level) { Toggle(Levels, level); Refresh(); }
    public void ToggleDirection(LogDirection d) { Toggle(Directions, d); Refresh(); }

    private static void Toggle<T>(HashSet<T> set, T value)
    {
        if (!set.Remove(value)) set.Add(value);
    }

    public void ResetFilters()
    {
        Keywords.Clear();
        Excludes.Clear();
        Levels.Clear();
        Directions.Clear();
        TimeFrom = TimeTo = null;
        DateFrom = DateTo = null;
        OnlyMatches = true;
        HiddenSources.Clear();
        OnlySource = null;
        Follow = null;
        _beforeFollow = null;
        Range = null;
        Refresh();
    }

    public void OpenMenu(EntryRow row, double x, double y)
    {
        Select(row);
        Menu = new RowMenuState(row, x, y);
        Changed?.Invoke();
    }

    public void CloseMenu()
    {
        if (Menu is null) return;
        Menu = null;
        Changed?.Invoke();
    }

    public void HideSource(string source)
    {
        if (!HiddenSources.Contains(source)) HiddenSources.Add(source);
        if (OnlySource == source) OnlySource = null;
        RefreshKeepingPosition();
    }

    public void UnhideSource(string source) { HiddenSources.Remove(source); RefreshKeepingPosition(); }
    public void ShowOnlySource(string? source) { OnlySource = source; RefreshKeepingPosition(); }

    /// <summary>
    /// Thread'in ya da oturumun tüm akışını açar. Akış bölünmesin diye seviye/yön filtresi ve "Sadece eşleşenler"
    /// geçici olarak kapanır; izleme bitince geri gelir.
    /// </summary>
    public void StartFollow(FollowTarget target)
    {
        _beforeFollow ??= (OnlyMatches, Levels.ToArray(), Directions.ToArray());
        Follow = target;
        OnlyMatches = false;
        Levels.Clear();
        Directions.Clear();
        RefreshKeepingPosition();
    }

    public void StopFollow()
    {
        Follow = null;
        if (_beforeFollow is { } old)
        {
            OnlyMatches = old.OnlyMatches;
            Levels.Clear();
            Levels.UnionWith(old.Levels);
            Directions.Clear();
            Directions.UnionWith(old.Directions);
            _beforeFollow = null;
        }
        RefreshKeepingPosition();
    }

    /// <summary>Çizelgede sürüklenen 0–1 aralığını zaman filtresi yapar.</summary>
    public void SetRange(double from, double to)
    {
        if (Timeline is not { } t) return;
        Range = (t.At(Math.Min(from, to)), t.At(Math.Max(from, to)));
        RefreshKeepingPosition();
    }

    public void ClearRange()
    {
        if (Range is null) return;
        Range = null;
        RefreshKeepingPosition();
    }

    /// <summary>Çizelgede tıklanan zamandan sonraki ilk kayda gider.</summary>
    public void JumpTo(double fraction)
    {
        if (Timeline is not { } t) return;
        var at = t.At(fraction);
        if (Result.Rows.FirstOrDefault(r => r.Entry.Timestamp >= at) is { } row) SelectAndScroll(row);
    }

    /// <summary>Listedeki sonraki (+1) ya da önceki (−1) hataya gider; sona gelince baştan sürer.</summary>
    public void GoToError(int step)
    {
        var rows = Result.Rows;
        if (Result.ErrorRows == 0)
        {
            ShowToast("Listede hata kaydı yok.");
            return;
        }
        int start = -1;
        if (Selected is { } sel)
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Entry.Id == sel.Entry.Id) { start = i; break; }
        if (start < 0 && step < 0) start = rows.Count;
        for (int k = 1; k <= rows.Count; k++)
        {
            int raw = start + step * k;
            int i = ((raw % rows.Count) + rows.Count) % rows.Count;
            if (rows[i].Entry.Level < LogLevel.Error) continue;
            if (raw != i) ShowToast(step > 0 ? "Listenin başına dönüldü." : "Listenin sonuna dönüldü.");
            SelectAndScroll(rows[i]);
            return;
        }
    }

    // ── Modlar ──
    public ModePanel Panel { get; private set; }
    public AiRequest? Ai { get; private set; }
    public (string Key, string Value)? DatabaseLookup { get; private set; }

    public void OpenPanel(ModePanel panel)
    {
        Menu = null;
        DatabaseLookup = null;
        Ai = null;
        Panel = panel;
        Changed?.Invoke();
    }

    public void ClosePanel() => OpenPanel(ModePanel.None);

    public void AskAi(AiTask task, IReadOnlyList<LogEntry> entries)
    {
        OpenPanel(ModePanel.Ai);
        Ai = new AiRequest(task, entries);
        Changed?.Invoke();
    }

    public void LookupInDatabase(string key, string value)
    {
        OpenPanel(ModePanel.Database);
        DatabaseLookup = (key, value);
        Changed?.Invoke();
    }

    /// <summary>Kaydı listede seçer ve ona kaydırır; filtreler yüzünden listede yoksa false.</summary>
    public bool GoToEntry(long id)
    {
        if (Result.Rows.FirstOrDefault(r => r.Entry.Id == id) is not { } row) return false;
        SelectAndScroll(row);
        return true;
    }

    /// <summary>Önerilen filtreleri mevcutların yerine koyar (doğal dille arama).</summary>
    public void ApplyFilters(IEnumerable<string> keywords, IEnumerable<string> excludes, IEnumerable<LogLevel> levels,
        IEnumerable<LogDirection> directions, DateOnly? dateFrom, DateOnly? dateTo, TimeOnly? timeFrom, TimeOnly? timeTo)
    {
        ResetFilters();
        Keywords.AddRange(keywords);
        Excludes.AddRange(excludes);
        Levels.UnionWith(levels);
        Directions.UnionWith(directions);
        (DateFrom, DateTo, TimeFrom, TimeTo) = (dateFrom, dateTo, timeFrom, timeTo);
        Refresh();
    }

    private void SelectAndScroll(EntryRow row)
    {
        ScrollTarget = row.Entry.Id;
        Select(row);
    }

    private void RefreshKeepingPosition()
    {
        Menu = null;
        _scrollToSelected = true;
        Refresh();
    }

    public void SetPairAware(bool value)
    {
        PairAware = value;
        _settings.Update(s => s with { PairAware = value });
        Refresh();
    }

    /// <summary>Seçili exchange'in tüm kimliklerini (iki taraftan) anahtar kelime yapar.</summary>
    public void FindRelated(LogExchange exchange)
    {
        var related = _session.RelatedKeywords(exchange);
        if (related.Count == 0)
        {
            ShowToast("Bu kayıtta TCKN, GSM, GUID gibi bir kimlik bulunamadı.");
            return;
        }
        Keywords.Clear();
        Keywords.AddRange(related);
        OnlyMatches = true;
        ShowToast($"{related.Count} kimlikle ilişkili kayıtlar aranıyor.");
        Refresh();
    }

    public void Select(EntryRow? row)
    {
        Selected = row;
        PartnerShown = false;
        Candidates = null;
        Changed?.Invoke();
    }

    /// <summary>Seçili kaydın eşine gider ve ikisini birlikte gösterir; eşi yoksa adayları listeler.</summary>
    public async Task FindPartnerAsync()
    {
        if (Selected is not { } row) return;
        if (row.Partner is not { } partner)
        {
            await ShowCandidatesAsync();
            return;
        }

        PartnerShown = true;
        Candidates = null;
        if (Result.Rows.FirstOrDefault(r => r.Entry.Id == partner.Id) is { } partnerRow)
        {
            Selected = partnerRow;
            ScrollTarget = partner.Id;
        }
        else
        {
            ShowToast("Eşi filtreler yüzünden listede yok; detayda gösteriliyor.");
        }
        Changed?.Invoke();
    }

    public void HidePartner()
    {
        PartnerShown = false;
        Candidates = null;
        Changed?.Invoke();
    }

    public async Task ShowCandidatesAsync()
    {
        if (Selected is not { } row) return;
        var found = await _session.FindCandidatesAsync(row.Entry);
        if (Selected?.Entry.Id != row.Entry.Id) return; // bu arada başka satır seçildi
        PartnerShown = false;
        Candidates = found;
        Changed?.Invoke();
    }

    public async Task LinkCandidateAsync(PairCandidate candidate)
    {
        if (Selected is not { } row) return;
        var (request, response) = row.Entry.Direction == LogDirection.Request ? (row.Entry, candidate.Entry) : (candidate.Entry, row.Entry);
        await _session.LinkAsync(request, response);
        RefreshSelectedExchange(row.Entry.Id);
    }

    public async Task UnlinkAsync()
    {
        if (Selected is not { Exchange: { Method: PairingMethod.Manual, Request: { } request, Response: { } response } } row) return;
        // Yalnız eşi sayesinde listelenen satır bağ kalkınca listeden düşer; asıl eşleşen tarafta kal.
        if (row.IsPartner && Result.Rows.FirstOrDefault(r => r.Entry.Id == row.Partner!.Id) is { } other)
            Selected = row = other;
        await _session.UnlinkAsync(request, response);
        RefreshSelectedExchange(row.Entry.Id);
    }

    /// <summary>Eşleştirme değişti; arama sonucu yenilenmeden detayı güncel çifte geçirir.</summary>
    private void RefreshSelectedExchange(long entryId)
    {
        if (Selected is { } row && row.Entry.Id == entryId && _session.FindExchange(entryId) is { } exchange)
        {
            Selected = row with { Exchange = exchange };
            PartnerShown = exchange.IsComplete;
            Candidates = null;
        }
        Changed?.Invoke();
    }

    public void ToggleCompare(LogEntry entry)
    {
        if (!CompareSelection.Remove(entry.Id))
        {
            if (CompareSelection.Count >= 2) CompareSelection.Clear();
            CompareSelection.Add(entry.Id);
        }
        Changed?.Invoke();
    }

    public void ShowToast(string message)
    {
        Toast = message;
        Changed?.Invoke();
        _ = Task.Delay(4000).ContinueWith(_ =>
        {
            if (Toast == message)
            {
                Toast = null;
                Changed?.Invoke();
            }
        });
    }

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Filtre değişti: aramayı geciktirerek çalıştır.</summary>
    public void Refresh()
    {
        Changed?.Invoke();
        _debounce.Change(250, Timeout.Infinite);
    }

    private void OnSessionChanged()
    {
        Candidates = null; // aday listesi eski kayıtlara ait olabilir
        _debounce.Change(50, Timeout.Infinite);
        Changed?.Invoke();
    }

    public SearchQuery BuildQuery()
    {
        var selectedFiles = _session.Files.Where(f => f.IsSelected).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allFiles = _session.Files.Count;
        return new SearchQuery
        {
            Keywords = Keywords.ToArray(),
            Excludes = Excludes.ToArray(),
            Levels = Levels.Count > 0 ? WithNeighbours(Levels) : null,
            HiddenSources = HiddenSources.Count > 0 ? HiddenSources.ToHashSet() : null,
            OnlySource = OnlySource,
            Thread = Follow is { Key: null } th ? (th.SourcePath, th.Value) : null,
            Identifier = Follow is { Key: { } key } f ? (key, f.Value) : null,
            InstantFrom = Range?.From,
            InstantTo = Range?.To,
            Directions = Directions.Count > 0 ? Directions.ToHashSet() : null,
            Files = selectedFiles.Count < allFiles ? selectedFiles : null,
            TimeFrom = TimeFrom,
            TimeTo = TimeTo,
            DateFrom = DateFrom,
            DateTo = DateTo,
            OnlyMatches = OnlyMatches && Keywords.Count > 0,
            PairAware = PairAware,
        };
    }

    /// <summary>Düğmesi olmayan seviyeler en yakınıyla gelir: Error → Fatal, Debug → Trace.</summary>
    private static HashSet<LogLevel> WithNeighbours(HashSet<LogLevel> levels)
    {
        var set = levels.ToHashSet();
        if (set.Contains(LogLevel.Error)) set.Add(LogLevel.Fatal);
        if (set.Contains(LogLevel.Debug)) set.Add(LogLevel.Trace);
        return set;
    }

    private async Task RunSearchAsync()
    {
        var version = Interlocked.Increment(ref _searchVersion);
        IsSearching = true;
        Changed?.Invoke();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var result = await _session.SearchAsync(BuildQuery());
            var timeline = result is null ? null : TimelineHistogram.Build(result.Rows);
            if (result is null || version != Volatile.Read(ref _searchVersion))
                return; // daha yeni bir arama var

            var before = Selected?.Entry.Timestamp;
            Result = result;
            Timeline = timeline;
            LastSearchTime = sw.Elapsed;
            if (Selected is not null)
            {
                // Seçimi koru: kayıt sonuçta hâlâ varsa onu seç. Çift açıkken filtre dışında kalsa da detay kapanmaz.
                var old = Selected;
                Selected = result.Rows.FirstOrDefault(r => r.Entry.Id == old.Entry.Id)
                    ?? (PartnerShown && _session.FindExchange(old.Entry.Id) is { } ex ? old with { Exchange = ex } : null);
                if (Selected?.Partner is null) PartnerShown = false;
                if (Selected is null) Candidates = null;
            }
            // Seçili kayıt gizlendiyse liste başa atlamasın: aynı andaki en yakın kayda kaydır.
            if (_scrollToSelected)
                ScrollTarget = (Selected ?? result.Rows.FirstOrDefault(r => r.Entry.Timestamp >= before))?.Entry.Id;
            _scrollToSelected = false;
        }
        catch (Exception ex)
        {
            AppLog.Error("Arama hatası", ex);
            ShowToast("Arama sırasında hata oluştu: " + ex.Message);
        }
        finally
        {
            if (version == Volatile.Read(ref _searchVersion))
            {
                IsSearching = false;
                Changed?.Invoke();
            }
        }
    }

    public void Dispose() => _debounce.Dispose();
}
