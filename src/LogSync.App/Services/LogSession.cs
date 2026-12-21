using System.Diagnostics;
using System.IO;
using LogSync.Analysis.Pairing;
using LogSync.Analysis.Search;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Storage;

namespace LogSync.App.Services;

public enum FileState { Queued, Loading, Ready, Failed, Canceled }

public sealed class LoadedFile
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public long SizeBytes { get; init; }
    public FileState State { get; internal set; } = FileState.Queued;
    public double Progress { get; internal set; }
    public string? Parser { get; internal set; }
    public string? Encoding { get; internal set; }
    public int EntryCount { get; internal set; }
    public int ErrorCount { get; internal set; }
    public string? Error { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
    public bool IsSelected { get; set; } = true;
    /// <summary>Dosya dışı kaynak (ör. veritabanı sorgusu); dosyalarda null.</summary>
    public IEntrySource? Source { get; init; }
}

/// <summary>
/// Oturumun tek sahibi: yüklenen dosyalar, bellekteki metadata, diskteki gövde deposu,
/// eşleştirilmiş exchange listesi ve arama. UI yalnızca bu sınıfla konuşur.
/// </summary>
public sealed class LogSession : IDisposable
{
    private const int BatchSize = 5_000;
    private const long MaxPendingChars = 32_000_000; // çok büyük gövdelerde bellek şişmesin

    private readonly SettingsService _settings;
    private readonly IPairingEngine _pairing = new PairingEngine();
    private readonly ISearchEngine _search = new SearchEngine();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly object _entriesGate = new();
    private readonly List<LogEntry> _entries = new();
    private readonly List<LoadedFile> _files = new();

    private ILogRepository? _repository;
    private IReadOnlyList<LogExchange> _exchanges = [];
    private EntryIndex _index = EntryIndex.Empty;
    private readonly Dictionary<long, long> _manualLinks = new(); // request Id → response Id; _entriesGate korur
    private CancellationTokenSource _loadCts = new();
    private CancellationTokenSource? _searchCts;
    private long _nextId;
    private long _lastProgressTick;

    public LogSession(SettingsService settings)
    {
        _settings = settings;
        try
        {
            SqliteLogRepository.CleanupStaleSessions(TimeSpan.FromHours(24));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Eski oturum dosyaları temizlenemedi: " + ex.Message);
        }
    }

    /// <summary>Dosya listesi ya da exchange listesi değişti.</summary>
    public event Action? Changed;

    /// <summary>Yükleme ilerlemesi (en çok ~10/sn).</summary>
    public event Action? ProgressChanged;

    public IReadOnlyList<LoadedFile> Files
    {
        get { lock (_entriesGate) return _files.ToArray(); }
    }

    public IReadOnlyList<LogExchange> Exchanges => _exchanges;

    public bool IsLoading => _files.Any(f => f.State is FileState.Queued or FileState.Loading);

    public int EntryCount
    {
        get { lock (_entriesGate) return _entries.Count; }
    }

    private ILogRepository Repository =>
        _repository ??= new SqliteLogRepository(SqliteLogRepository.DefaultSessionDirectory,
            new SqliteLogRepositoryOptions { CompactIndex = _settings.Current.CompactIndex });

    /// <summary>Dosyaları sıraya alır; zaten yüklü olan (aynı tam yol) dosyaları atlar.</summary>
    public IReadOnlyList<string> Enqueue(IEnumerable<string> paths)
    {
        var skipped = new List<string>();
        var added = new List<LoadedFile>();
        lock (_entriesGate)
        {
            foreach (var raw in paths)
            {
                var path = System.IO.Path.GetFullPath(raw);
                if (!File.Exists(path) || _files.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
                {
                    skipped.Add(path);
                    continue;
                }
                var file = new LoadedFile { Path = path, SizeBytes = new FileInfo(path).Length };
                _files.Add(file);
                added.Add(file);
            }
        }

        Changed?.Invoke();
        var ct = _loadCts.Token;
        foreach (var file in added)
            _ = Task.Run(() => LoadAsync(file, ct));
        return skipped;
    }

    /// <summary>Dosya dışı bir kaynağı (ör. veritabanı sorgusu) sıraya alır; aynı Id zaten varsa false.</summary>
    public bool Enqueue(IEntrySource source)
    {
        var file = new LoadedFile { Path = source.Id, Source = source };
        lock (_entriesGate)
        {
            if (_files.Any(f => string.Equals(f.Path, source.Id, StringComparison.OrdinalIgnoreCase))) return false;
            _files.Add(file);
        }
        Changed?.Invoke();
        var ct = _loadCts.Token;
        _ = Task.Run(() => LoadAsync(file, ct));
        return true;
    }

    public void CancelLoading()
    {
        var old = _loadCts;
        _loadCts = new CancellationTokenSource();
        old.Cancel();
        old.Dispose();
    }

    private async Task LoadAsync(LoadedFile file, CancellationToken ct)
    {
        await _loadGate.WaitAsync(CancellationToken.None);
        try
        {
            if (ct.IsCancellationRequested)
            {
                file.State = FileState.Canceled;
                return;
            }

            file.State = FileState.Loading;
            Changed?.Invoke();
            var sw = Stopwatch.StartNew();
            var progress = new Progress<double>(p =>
            {
                file.Progress = p;
                RaiseProgressThrottled();
            });

            try
            {
                var batch = new List<LogEntry>(BatchSize);
                var bodies = new List<(long, string)>(BatchSize);
                var source = file.Source ?? FileSource.Open(file.Path);
                file.Parser = source.Kind;
                file.Encoding = (source as FileSource)?.EncodingName;

                long pendingChars = 0;
                foreach (var entry in source.Read(progress, ct))
                {
                    var id = Interlocked.Increment(ref _nextId);
                    bodies.Add((id, entry.Body));
                    batch.Add(entry with { Id = id, Body = string.Empty, BodyLength = entry.Body.Length });
                    pendingChars += entry.Body.Length;
                    if (batch.Count >= BatchSize || pendingChars >= MaxPendingChars)
                    {
                        Flush(file, batch, bodies);
                        pendingChars = 0;
                    }
                }
                Flush(file, batch, bodies);

                file.ErrorCount = source.ErrorCount;
                file.State = FileState.Ready;
                file.Progress = 1;
                AppLog.Info($"Yüklendi: {file.Name} ({file.Parser}, {file.EntryCount} kayıt, {file.ErrorCount} hatalı, {sw.Elapsed.TotalSeconds:F1} sn)");
            }
            catch (OperationCanceledException)
            {
                file.State = FileState.Canceled;
                RemoveEntriesOf(file.Path);
                AppLog.Info($"Yükleme iptal edildi: {file.Name}");
            }
            catch (Exception ex)
            {
                file.State = FileState.Failed;
                file.Error = ex.Message;
                RemoveEntriesOf(file.Path);
                // Sürücü hatası sorgu metni ya da veri taşıyabilir; dosya dışı kaynakta yalnız türü yazılır.
                if (file.Source is null) AppLog.Error($"Yükleme hatası: {file.Name}", ex);
                else AppLog.Error($"Kaynak okunamadı ({file.Source.Kind}): {ex.GetType().Name}");
            }

            file.Elapsed = sw.Elapsed;
            Repair();
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private void Flush(LoadedFile file, List<LogEntry> batch, List<(long, string)> bodies)
    {
        if (batch.Count == 0) return;
        Repository.AddBodies(bodies);
        lock (_entriesGate)
            _entries.AddRange(batch);
        file.EntryCount += batch.Count;
        batch.Clear();
        bodies.Clear();
    }

    private void RaiseProgressThrottled()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastProgressTick) < 100) return;
        Interlocked.Exchange(ref _lastProgressTick, now);
        ProgressChanged?.Invoke();
    }

    private void Repair()
    {
        LogEntry[] snapshot;
        Dictionary<long, long> links;
        lock (_entriesGate)
        {
            snapshot = _entries.ToArray();
            links = new Dictionary<long, long>(_manualLinks);
        }
        var exchanges = _pairing.Pair(snapshot, links);
        _index = EntryIndex.Build(exchanges);
        _exchanges = exchanges;
        Changed?.Invoke();
    }

    private void RemoveEntriesOf(string path)
    {
        List<long> ids;
        lock (_entriesGate)
        {
            ids = _entries.Where(e => string.Equals(e.SourcePath, path, StringComparison.OrdinalIgnoreCase))
                          .Select(e => e.Id).ToList();
            _entries.RemoveAll(e => string.Equals(e.SourcePath, path, StringComparison.OrdinalIgnoreCase));
        }
        if (ids.Count > 0)
            _repository?.Remove(ids);
    }

    public async Task RemoveFileAsync(string path)
    {
        await _loadGate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                RemoveEntriesOf(path);
                lock (_entriesGate)
                    _files.RemoveAll(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
                Repair();
            });
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public async Task ClearAsync()
    {
        CancelLoading();
        await _loadGate.WaitAsync();
        try
        {
            lock (_entriesGate)
            {
                _entries.Clear();
                _files.Clear();
                _manualLinks.Clear();
            }
            _exchanges = [];
            _index = EntryIndex.Empty;
            _repository?.Dispose();
            _repository = null;
            _nextId = 0;
        }
        finally
        {
            _loadGate.Release();
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Arama yapar; yeni bir arama gelirse öncekini iptal eder (son istek kazanır).
    /// İptal edilen arama için null döner.
    /// </summary>
    public async Task<EntrySearchResult?> SearchAsync(SearchQuery query)
    {
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _searchCts, cts);
        previous?.Cancel();

        var index = _index;
        var repo = _repository;
        try
        {
            return await Task.Run(() => _search.SearchEntries(index, repo, query, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<PairCandidate>> FindCandidatesAsync(LogEntry entry)
    {
        var index = _index;
        return Task.Run(() => PairCandidateFinder.Find(index, entry));
    }

    public LogExchange? FindExchange(long entryId) =>
        _exchanges.FirstOrDefault(x => x.Request?.Id == entryId || x.Response?.Id == entryId);

    /// <summary>Kullanıcının seçtiği eşi bağlar ve yeniden eşleştirir; iki tarafın önceki elle bağları düşer.</summary>
    public Task LinkAsync(LogEntry request, LogEntry response) => ChangeLinksAsync(request.Id, response.Id, link: true);

    /// <summary>Elle kurulan bağı kaldırır; kayıtlar yeniden otomatik eşleştirilir.</summary>
    public Task UnlinkAsync(LogEntry request, LogEntry response) => ChangeLinksAsync(request.Id, response.Id, link: false);

    private async Task ChangeLinksAsync(long requestId, long responseId, bool link)
    {
        await _loadGate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                lock (_entriesGate)
                {
                    foreach (var old in _manualLinks.Where(l => l.Key == requestId || l.Value == responseId).Select(l => l.Key).ToList())
                        _manualLinks.Remove(old);
                    if (link) _manualLinks[requestId] = responseId;
                }
                Repair();
            });
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public IReadOnlyList<string> RelatedKeywords(LogExchange exchange) => _search.FindRelatedKeywords(exchange);

    public string GetBody(LogEntry entry) =>
        entry.BodyLength == 0 && entry.Body.Length > 0 ? entry.Body : _repository?.GetBody(entry.Id) ?? entry.Body;

    public ILogRepository? RepositoryOrNull => _repository;

    public void Dispose()
    {
        _loadCts.Cancel();
        _searchCts?.Cancel();
        _repository?.Dispose();
        _repository = null;
    }
}
