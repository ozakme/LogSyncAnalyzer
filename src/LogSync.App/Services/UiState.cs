using LogSync.Analysis.Search;
using LogSync.Core.Models;

namespace LogSync.App.Services;

public enum ViewMode { Timeline, ByFile }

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
    public bool PairAware { get; set; }

    // ── Görünüm ──
    public ViewMode ViewMode { get; set; } = ViewMode.Timeline;
    public SearchResult Result { get; private set; } = SearchResult.Empty;
    public bool IsSearching { get; private set; }
    public TimeSpan LastSearchTime { get; private set; }
    public SearchRow? Selected { get; private set; }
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

    public void Select(SearchRow? row)
    {
        Selected = row;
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
            Levels = Levels.Count > 0 ? Levels.ToHashSet() : null,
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

    private async Task RunSearchAsync()
    {
        var version = Interlocked.Increment(ref _searchVersion);
        IsSearching = true;
        Changed?.Invoke();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var result = await _session.SearchAsync(BuildQuery());
            if (result is null || version != Volatile.Read(ref _searchVersion))
                return; // daha yeni bir arama var

            Result = result;
            LastSearchTime = sw.Elapsed;
            if (Selected is not null)
            {
                // Seçimi koru: aynı exchange sonuçta hâlâ varsa onu seç.
                var id = Selected.Exchange.Primary.Id;
                Selected = result.Rows.FirstOrDefault(r => r.Exchange.Primary.Id == id);
            }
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
