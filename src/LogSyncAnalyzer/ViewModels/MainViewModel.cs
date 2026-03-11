using System.Collections.ObjectModel;
using System.Windows.Input;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;
using LogSyncAnalyzer.Engine;
using LogSyncAnalyzer.ViewModels.Base;

namespace LogSyncAnalyzer.ViewModels
{
    public class MainViewModel : ViewModelBase
    {
        private readonly CorrelationEngine _correlationEngine;
        private readonly List<LogEntry> _allCollectedLogs = new();

        // ═══════════════════════════════════════════════
        //        DİNAMİK ARAMA KRİTERLERİ (OR mantığı)
        // ═══════════════════════════════════════════════

        public ObservableCollection<SearchKeyword> SearchKeywords { get; } = new();

        private string _newKeyword = string.Empty;
        public string NewKeyword
        {
            get => _newKeyword;
            set => SetProperty(ref _newKeyword, value);
        }

        public ObservableCollection<SearchKeyword> ExcludeKeywords { get; } = new();

        private string _newExcludeKeyword = string.Empty;
        public string NewExcludeKeyword
        {
            get => _newExcludeKeyword;
            set => SetProperty(ref _newExcludeKeyword, value);
        }

        private string _messageSearchText = string.Empty;
        public string MessageSearchText
        {
            get => _messageSearchText;
            set => SetProperty(ref _messageSearchText, value);
        }

        private bool _showOnlyMatches = false;
        public bool ShowOnlyMatches
        {
            get => _showOnlyMatches;
            set
            {
                if (SetProperty(ref _showOnlyMatches, value))
                {
                    ApplyFilter();
                }
            }
        }

        // ═══════════════════════════════════════════════
        //        SAAT ARALIĞI FİLTRESİ (HH:mm:ss Elle Giriş)
        // ═══════════════════════════════════════════════

        private System.Windows.Threading.DispatcherTimer? _debounceTimer;

        private string _startTimeText = "00:00:00";
        public string StartTimeText
        {
            get => _startTimeText;
            set
            {
                if (SetProperty(ref _startTimeText, value))
                {
                    OnPropertyChanged(nameof(IsStartTimeValid));
                    DebounceFilter();
                }
            }
        }

        private string _endTimeText = "23:59:59";
        public string EndTimeText
        {
            get => _endTimeText;
            set
            {
                if (SetProperty(ref _endTimeText, value))
                {
                    OnPropertyChanged(nameof(IsEndTimeValid));
                    DebounceFilter();
                }
            }
        }

        public bool IsStartTimeValid => ParseTimeText(_startTimeText).HasValue;
        public bool IsEndTimeValid => ParseTimeText(_endTimeText).HasValue;

        private TimeSpan StartTimeSpan => ParseTimeText(_startTimeText) ?? TimeSpan.Zero;
        private TimeSpan EndTimeSpan => ParseTimeText(_endTimeText) ?? new TimeSpan(23, 59, 59);

        private static TimeSpan? ParseTimeText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            var parts = text.Split(':');
            if (parts.Length < 2 || parts.Length > 3) return null;
            if (!int.TryParse(parts[0], out int h) || h < 0 || h > 23) return null;
            if (!int.TryParse(parts[1], out int m) || m < 0 || m > 59) return null;
            int s = 0;
            if (parts.Length == 3 && (!int.TryParse(parts[2], out s) || s < 0 || s > 59)) return null;
            return new TimeSpan(h, m, s);
        }

        private void DebounceFilter()
        {
            if (_debounceTimer == null)
            {
                _debounceTimer = new System.Windows.Threading.DispatcherTimer();
                _debounceTimer.Interval = TimeSpan.FromMilliseconds(400);
                _debounceTimer.Tick += (s, e) =>
                {
                    _debounceTimer.Stop();
                    ApplyFilter();
                };
            }
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }

        // ═══════════════════════════════════════════════
        //        DOSYA FİLTRESİ (CheckBox listesi)
        // ═══════════════════════════════════════════════

        public ObservableCollection<FileFilterItem> LoadedFiles { get; } = new();

        public bool HasLoadedFiles => LoadedFiles.Count > 0;


        // ═══════════════════════════════════════════════
        //              UI BAĞLANTILI VERİLER
        // ═══════════════════════════════════════════════

        public RangeObservableCollection<LogEntry> DisplayedLogs { get; } = new();
        
        public RangeObservableCollection<LogEntry> SplitLogList1 { get; } = new();
        public RangeObservableCollection<LogEntry> SplitLogList2 { get; } = new();
        public RangeObservableCollection<LogEntry> SplitLogList3 { get; } = new();
        public RangeObservableCollection<LogEntry> SplitLogList4 { get; } = new();

        private string _splitFileName1 = "Dosya 1";
        public string SplitFileName1 { get => _splitFileName1; set => SetProperty(ref _splitFileName1, value); }
        private string _splitFileName2 = "Dosya 2";
        public string SplitFileName2 { get => _splitFileName2; set => SetProperty(ref _splitFileName2, value); }
        private string _splitFileName3 = "Dosya 3";
        public string SplitFileName3 { get => _splitFileName3; set => SetProperty(ref _splitFileName3, value); }
        private string _splitFileName4 = "Dosya 4";
        public string SplitFileName4 { get => _splitFileName4; set => SetProperty(ref _splitFileName4, value); }

        private bool _isSplit1Visible;
        public bool IsSplit1Visible { get => _isSplit1Visible; set => SetProperty(ref _isSplit1Visible, value); }
        private bool _isSplit2Visible;
        public bool IsSplit2Visible { get => _isSplit2Visible; set => SetProperty(ref _isSplit2Visible, value); }
        private bool _isSplit3Visible;
        public bool IsSplit3Visible { get => _isSplit3Visible; set => SetProperty(ref _isSplit3Visible, value); }
        private bool _isSplit4Visible;
        public bool IsSplit4Visible { get => _isSplit4Visible; set => SetProperty(ref _isSplit4Visible, value); }

        private bool _isSplitter1Visible;
        public bool IsSplitter1Visible { get => _isSplitter1Visible; set => SetProperty(ref _isSplitter1Visible, value); }
        private bool _isSplitter2Visible;
        public bool IsSplitter2Visible { get => _isSplitter2Visible; set => SetProperty(ref _isSplitter2Visible, value); }
        private bool _isSplitter3Visible;
        public bool IsSplitter3Visible { get => _isSplitter3Visible; set => SetProperty(ref _isSplitter3Visible, value); }

        private bool _isSplitView;
        public bool IsSplitView
        {
            get => _isSplitView;
            set
            {
                if (SetProperty(ref _isSplitView, value))
                {
                    ApplyFilter();
                }
            }
        }

        private bool _isSyncScrollEnabled = false;
        public bool IsSyncScrollEnabled
        {
            get => _isSyncScrollEnabled;
            set => SetProperty(ref _isSyncScrollEnabled, value);
        }

        private LogEntry? _selectedLog;
        public LogEntry? SelectedLog
        {
            get => _selectedLog;
            set
            {
                if (SetProperty(ref _selectedLog, value))
                {
                    OnPropertyChanged(nameof(SelectedLogPayload));
                    OnPropertyChanged(nameof(HasSelectedLog));
                }
            }
        }

        public string SelectedLogPayload => _selectedLog?.Message ?? string.Empty;
        public bool HasSelectedLog => _selectedLog != null;

        private string _statusMessage = "Hazır. Log dosyalarını sürükleyip bırakın.";
        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        private int _parsingProgress;
        public int ParsingProgress
        {
            get => _parsingProgress;
            set => SetProperty(ref _parsingProgress, value);
        }

        private int _totalLogCount;
        public int TotalLogCount
        {
            get => _totalLogCount;
            set => SetProperty(ref _totalLogCount, value);
        }

        private int _matchedLogCount;
        public int MatchedLogCount
        {
            get => _matchedLogCount;
            set => SetProperty(ref _matchedLogCount, value);
        }

        // ═══════════════════════════════════════════════
        //          SEVİYE FİLTRESİ (Error/Warning/Info)
        // ═══════════════════════════════════════════════

        private bool _filterError = true;
        public bool FilterError
        {
            get => _filterError;
            set { if (SetProperty(ref _filterError, value)) ApplyFilter(); }
        }

        private bool _filterWarning = true;
        public bool FilterWarning
        {
            get => _filterWarning;
            set { if (SetProperty(ref _filterWarning, value)) ApplyFilter(); }
        }

        private bool _filterInfo = true;
        public bool FilterInfo
        {
            get => _filterInfo;
            set { if (SetProperty(ref _filterInfo, value)) ApplyFilter(); }
        }

        // ═══════════════════════════════════════════════
        //          TEMA & AYAR (Theme & Settings)
        // ═══════════════════════════════════════════════

        private string _selectedTheme = "Dark";
        public string SelectedTheme
        {
            get => _selectedTheme;
            set
            {
                if (SetProperty(ref _selectedTheme, value))
                {
                    ApplyTheme(value);
                    SaveSettings();
                }
            }
        }

        public List<string> AvailableThemes { get; } = new() { "Dark", "Light" };

        private string _detailPanelPosition = "Right";
        public string DetailPanelPosition
        {
            get => _detailPanelPosition;
            set
            {
                if (SetProperty(ref _detailPanelPosition, value))
                {
                    OnPropertyChanged(nameof(IsDetailRight));
                    OnPropertyChanged(nameof(IsDetailBottom));
                    SaveSettings();
                }
            }
        }

        public bool IsDetailRight => DetailPanelPosition == "Right";
        public bool IsDetailBottom => DetailPanelPosition == "Bottom";

        public List<string> DetailPanelPositions { get; } = new() { "Right", "Bottom" };

        private string _syntaxHighlightMode = "Auto";
        public string SyntaxHighlightMode
        {
            get => _syntaxHighlightMode;
            set
            {
                if (SetProperty(ref _syntaxHighlightMode, value))
                    SaveSettings();
            }
        }

        public List<string> SyntaxModes { get; } = new() { "Auto", "XML", "JSON", "Plain" };

        // ═══════════════════════════════════════════════
        //          PROFİL YÖNETİMİ
        // ═══════════════════════════════════════════════

        private ProfileStore _profileStore = new();

        private ObservableCollection<string> _profileNames = new();
        public ObservableCollection<string> ProfileNames
        {
            get => _profileNames;
            set => SetProperty(ref _profileNames, value);
        }

        private string _selectedProfileName = "Varsayilan";
        public string SelectedProfileName
        {
            get => _selectedProfileName;
            set
            {
                if (SetProperty(ref _selectedProfileName, value) && value != null)
                {
                    LoadProfile(value);
                }
            }
        }

        private string _newProfileName = "";
        public string NewProfileName
        {
            get => _newProfileName;
            set => SetProperty(ref _newProfileName, value);
        }

        private void LoadProfile(string name)
        {
            var profile = _profileStore.Profiles.FirstOrDefault(p => p.Name == name);
            if (profile == null) return;

            _detailPanelPosition = profile.DetailPanelPosition;
            _syntaxHighlightMode = profile.SyntaxHighlightMode;
            _selectedTheme = profile.Theme;

            OnPropertyChanged(nameof(DetailPanelPosition));
            OnPropertyChanged(nameof(SyntaxHighlightMode));
            OnPropertyChanged(nameof(SelectedTheme));
            OnPropertyChanged(nameof(IsDetailRight));
            OnPropertyChanged(nameof(IsDetailBottom));
            ApplyTheme(_selectedTheme);

            var settings = SettingsManager.Load();
            settings.ActiveProfile = name;
            settings.Theme = _selectedTheme;
            settings.DetailPanelPosition = _detailPanelPosition;
            settings.SyntaxHighlightMode = _syntaxHighlightMode;
            SettingsManager.Save(settings);

            StatusMessage = $"Profil yuklendi: {name}";
        }

        private void SaveCurrentAsProfile(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;

            var existing = _profileStore.Profiles.FirstOrDefault(p => p.Name == name);
            if (existing != null)
            {
                existing.DetailPanelPosition = DetailPanelPosition;
                existing.SyntaxHighlightMode = SyntaxHighlightMode;
                existing.Theme = SelectedTheme;
            }
            else
            {
                _profileStore.Profiles.Add(new LayoutProfile
                {
                    Name = name,
                    DetailPanelPosition = DetailPanelPosition,
                    SyntaxHighlightMode = SyntaxHighlightMode,
                    Theme = SelectedTheme
                });
            }

            SettingsManager.SaveProfiles(_profileStore);
            RefreshProfileNames();
            _selectedProfileName = name;
            OnPropertyChanged(nameof(SelectedProfileName));
            StatusMessage = $"Profil kaydedildi: {name}";
        }

        private void RefreshProfileNames()
        {
            ProfileNames.Clear();
            foreach (var p in _profileStore.Profiles)
                ProfileNames.Add(p.Name);
        }

        private void ApplyTheme(string themeName)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return;

            var mergedDicts = app.Resources.MergedDictionaries;
            mergedDicts.Clear();

            string themeFile = themeName == "Light" ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml";
            mergedDicts.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri(themeFile, UriKind.Relative)
            });
        }

        private void SaveSettings()
        {
            var settings = new AppSettings
            {
                Theme = SelectedTheme,
                DetailPanelPosition = DetailPanelPosition,
                SyntaxHighlightMode = SyntaxHighlightMode,
                ActiveProfile = SelectedProfileName ?? "Varsayilan"
            };
            SettingsManager.Save(settings);
        }

        private void LoadSettings()
        {
            _profileStore = SettingsManager.LoadProfiles();
            RefreshProfileNames();

            var settings = SettingsManager.Load();
            _selectedTheme = settings.Theme;
            _detailPanelPosition = settings.DetailPanelPosition;
            _syntaxHighlightMode = settings.SyntaxHighlightMode;
            _selectedProfileName = settings.ActiveProfile;

            OnPropertyChanged(nameof(SelectedTheme));
            OnPropertyChanged(nameof(DetailPanelPosition));
            OnPropertyChanged(nameof(SyntaxHighlightMode));
            OnPropertyChanged(nameof(SelectedProfileName));
            OnPropertyChanged(nameof(IsDetailRight));
            OnPropertyChanged(nameof(IsDetailBottom));
            ApplyTheme(_selectedTheme);
        }

        // ═══════════════════════════════════════════════
        //                   KOMUTLAR
        // ═══════════════════════════════════════════════

        public ICommand AnalyzeCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand AddKeywordCommand { get; }
        public ICommand RemoveKeywordCommand { get; }
        public ICommand AddExcludeKeywordCommand { get; }
        public ICommand RemoveExcludeKeywordCommand { get; }
        public ICommand CopyPayloadCommand { get; }
        public ICommand FindRelatedCommand { get; }
        public ICommand ResetSettingsCommand { get; }
        public ICommand SaveProfileCommand { get; }
        public ICommand DeleteProfileCommand { get; }
        public ICommand ResetStartTimeCommand { get; }
        public ICommand ResetEndTimeCommand { get; }
        public ICommand CloseSplitCommand { get; }

        // ═══════════════════════════════════════════════
        //                 CONSTRUCTOR
        // ═══════════════════════════════════════════════

        public MainViewModel()
        {
            _correlationEngine = new CorrelationEngine();
            AnalyzeCommand = new AsyncRelayCommand(ExecuteAnalysisAsync, () => !IsLoading);
            ClearCommand = new RelayCommand(ExecuteClear);
            AddKeywordCommand = new RelayCommand(ExecuteAddKeyword);
            RemoveKeywordCommand = new RelayCommand(ExecuteRemoveKeyword);
            AddExcludeKeywordCommand = new RelayCommand(ExecuteAddExcludeKeyword);
            RemoveExcludeKeywordCommand = new RelayCommand(ExecuteRemoveExcludeKeyword);
            CopyPayloadCommand = new RelayCommand(ExecuteCopyPayload, _ => HasSelectedLog);
            FindRelatedCommand = new RelayCommand(ExecuteFindRelated, _ => HasSelectedLog);
            ResetSettingsCommand = new RelayCommand(_ =>
            {
                SettingsManager.Reset();
                SelectedTheme = "Dark";
                DetailPanelPosition = "Right";
                SyntaxHighlightMode = "Auto";
                SelectedProfileName = "Varsayilan";
                StatusMessage = "Mevcut profil ayarları varsayılana döndürüldü (Ana profiller korundu).";
            });
            SaveProfileCommand = new RelayCommand(_ =>
            {
                string name = string.IsNullOrWhiteSpace(NewProfileName) ? "Profil " + (_profileStore.Profiles.Count + 1) : NewProfileName.Trim();
                SaveCurrentAsProfile(name);
                NewProfileName = "";
            });
            DeleteProfileCommand = new RelayCommand(_ =>
            {
                var existing = _profileStore.Profiles.FirstOrDefault(p => p.Name == SelectedProfileName);
                if (existing != null && SelectedProfileName != "Varsayilan" && SelectedProfileName != "Aydinlik" && SelectedProfileName != "Analiz Modu")
                {
                    _profileStore.Profiles.Remove(existing);
                    SettingsManager.SaveProfiles(_profileStore);
                    RefreshProfileNames();
                    SelectedProfileName = "Varsayilan";
                    StatusMessage = "Profil silindi.";
                }
                else
                {
                    StatusMessage = "Ana profiller silinemez.";
                }
            });
            LoadSettings();

            ResetStartTimeCommand = new RelayCommand(_ =>
            {
                StartTimeText = "00:00:00";
            });
            ResetEndTimeCommand = new RelayCommand(_ =>
            {
                EndTimeText = "23:59:59";
            });
            CloseSplitCommand = new RelayCommand(p => ExecuteCloseSplit(p as string ?? string.Empty));
        }

        // ═══════════════════════════════════════════════
        //              KRİTER YÖNETİMİ
        // ═══════════════════════════════════════════════

        private void ExecuteAddKeyword(object? _)
        {
            if (string.IsNullOrWhiteSpace(NewKeyword)) return;
            string keyword = NewKeyword.Trim();
            if (SearchKeywords.Any(k => k.Value.Equals(keyword, StringComparison.OrdinalIgnoreCase)))
            {
                StatusMessage = $"'{keyword}' zaten mevcut.";
                return;
            }
            SearchKeywords.Add(new SearchKeyword { Value = keyword });
            NewKeyword = string.Empty;
            ApplyFilter();
        }

        private void ExecuteRemoveKeyword(object? parameter)
        {
            if (parameter is SearchKeyword keyword)
            {
                SearchKeywords.Remove(keyword);
                ApplyFilter();
            }
        }

        private void ExecuteAddExcludeKeyword(object? _)
        {
            if (string.IsNullOrWhiteSpace(NewExcludeKeyword)) return;
            string keyword = NewExcludeKeyword.Trim();
            if (ExcludeKeywords.Any(k => k.Value.Equals(keyword, StringComparison.OrdinalIgnoreCase)))
            {
                StatusMessage = $"'{keyword}' zaten hariç tutulanlarda mevcut.";
                return;
            }
            ExcludeKeywords.Add(new SearchKeyword { Value = keyword });
            NewExcludeKeyword = string.Empty;
            ApplyFilter();
        }

        private void ExecuteRemoveExcludeKeyword(object? parameter)
        {
            if (parameter is SearchKeyword keyword)
            {
                ExcludeKeywords.Remove(keyword);
                ApplyFilter();
            }
        }

        private void ExecuteCopyPayload(object? _)
        {
            if (HasSelectedLog && !string.IsNullOrEmpty(SelectedLogPayload))
            {
                try
                {
                    System.Windows.Clipboard.SetText(SelectedLogPayload);
                    StatusMessage = "✅ Payload panoya kopyalandı.";
                }
                catch
                {
                    StatusMessage = "❌ Panoya kopyalama başarısız oldu.";
                }
            }
        }

        private void ExecuteCloseSplit(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return;
            var item = LoadedFiles.FirstOrDefault(f => f.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (item != null)
            {
                item.IsChecked = false;
            }
        }

        private void ExecuteFindRelated(object? _)
        {
            if (SelectedLog == null) return;

            // Logun tüm kimlik bilgilerini topla (Virgülle ayrılmış olabilecekleri için böl)
            var allIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var kvp in SelectedLog.Identifiers)
            {
                var values = kvp.Value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var val in values)
                {
                    allIdentities.Add(val);
                }
            }

            if (allIdentities.Count == 0)
            {
                StatusMessage = "Bu loga ait belirgin bir kimlik (SessionId, TCKN vb.) bulunamadı.";
                return;
            }

            // Mevcut filtreleri temizle ve bulunabilen bu kimlikleri ekle
            SearchKeywords.Clear();
            foreach (var identity in allIdentities)
            {
                SearchKeywords.Add(new SearchKeyword { Value = identity });
            }

            // Sadece ilişkili olanları getirmek için "Sadece Eşleşenleri Göster" modunu aç
            ShowOnlyMatches = true;
            ApplyFilter();

            StatusMessage = $"🔍 {allIdentities.Count} kimlik (Session/TCKN) üzerinden ilişkili loglar filtrelendi.";
        }

        // ═══════════════════════════════════════════════
        //           DOSYA FİLTRE YÖNETİMİ
        // ═══════════════════════════════════════════════

        /// <summary>
        /// Dosya checkbox'ı değiştiğinde filtreyi yeniden uygular.
        /// </summary>
        public void OnFileFilterChanged()
        {
            ApplyFilter();
        }

        /// <summary>
        /// Aktif dosya filtrelerine göre logları çeker.
        /// </summary>
        private List<LogEntry> GetFileFilteredLogs()
        {
            var selectedFiles = LoadedFiles
                .Where(f => f.IsChecked)
                .Select(f => f.FileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            IEnumerable<LogEntry> baseLogs = _allCollectedLogs;

            if (selectedFiles.Count > 0)
            {
                baseLogs = baseLogs.Where(l => selectedFiles.Contains(l.SourceFileName));
            }

            // Saat/Zaman Filtresi (saniye hassasiyetli, 00:00:00 ve 23:59:59 ise filtre uygulanmaz)
            var startTs = StartTimeSpan;
            var endTs = EndTimeSpan;
            bool applyStartFilter = startTs > TimeSpan.Zero;
            bool applyEndFilter = endTs < new TimeSpan(23, 59, 59);

            if (applyStartFilter)
            {
                baseLogs = baseLogs.Where(l => l.Timestamp.TimeOfDay >= startTs);
            }

            if (applyEndFilter)
            {
                baseLogs = baseLogs.Where(l => l.Timestamp.TimeOfDay <= endTs);
            }

            // Negatif Arama (Hariç Tutulanlar)
            if (ExcludeKeywords.Count > 0)
            {
                var excludes = ExcludeKeywords.Select(k => k.Value).ToList();
                baseLogs = baseLogs.Where(l => !excludes.Any(e =>
                    (l.Message != null && l.Message.Contains(e, StringComparison.OrdinalIgnoreCase)) ||
                    (l.Summary != null && l.Summary.Contains(e, StringComparison.OrdinalIgnoreCase)) ||
                    (l.Endpoint != null && l.Endpoint.Contains(e, StringComparison.OrdinalIgnoreCase))
                ));
            }


            // Seviye Filtresi (Error / Warning / Info)
            if (!FilterError || !FilterWarning || !FilterInfo)
            {
                baseLogs = baseLogs.Where(l =>
                {
                    if (l.Level == Core.Enums.LogLevel.Error && !FilterError) return false;
                    if (l.Level == Core.Enums.LogLevel.Warning && !FilterWarning) return false;
                    if (l.Level != Core.Enums.LogLevel.Error && l.Level != Core.Enums.LogLevel.Warning && !FilterInfo) return false;
                    return true;
                });
            }

            return baseLogs.ToList();
        }

        // ═══════════════════════════════════════════════
        //              ANALİZ & FİLTRELEME
        // ═══════════════════════════════════════════════

        public void ApplyFilter()
        {
            // Senkron çağrılar için async versiyonunu başlatıp devam eder.
            // Bu metoda bağlı Command'lar async RelayCommand'e çevrilirse daha sağlıklı olur.
            _ = ApplyFilterAsync();
        }

        public async Task ApplyFilterAsync()
        {
            if (IsLoading) return; // Zaten çalışıyorsa üst üste binmesin

            IsLoading = true;
            try
            {
                await Task.Run(() =>
                {
                    var filteredByFile = GetFileFilteredLogs();
                    var keywords = SearchKeywords.Select(k => k.Value).ToList();
                    var flow = _correlationEngine.CorrelateLogs(filteredByFile, keywords, ShowOnlyMatches);

                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        PopulateDisplayedLogs(flow.Logs);
                        MatchedLogCount = flow.Logs.Count(l => l.MatchCount > 0 || keywords.Count == 0);

                        // Status mesajı
                        var parts = new List<string>();
                        var selectedCount = LoadedFiles.Count(f => f.IsChecked);
                        if (selectedCount > 0 && selectedCount < LoadedFiles.Count)
                            parts.Add($"{selectedCount} dosya seçili");
                        if (keywords.Count > 0)
                            parts.Add(string.Join(" OR ", keywords));
                        
                        int displayCount = IsSplitView ? (SplitLogList1.Count + SplitLogList2.Count + SplitLogList3.Count + SplitLogList4.Count) : DisplayedLogs.Count;
                        StatusMessage = parts.Count > 0
                            ? $"Filtre: {string.Join(" + ", parts)} → {MatchedLogCount} eşleşen"
                            : $"Tüm loglar gösteriliyor ({MatchedLogCount} adet)";
                    });
                });
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task ExecuteAnalysisAsync()
        {
            IsLoading = true;
            StatusMessage = "Loglar analiz ediliyor...";
            AppLogger.LogInfo("Log analizi başlatıldı.");
            
            try
            {
                await Task.Run(() =>
                {
                    var filteredByFile = GetFileFilteredLogs();
                    var keywords = SearchKeywords.Select(k => k.Value).ToList();
                    var flow = _correlationEngine.CorrelateLogs(filteredByFile, keywords, ShowOnlyMatches);

                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        PopulateDisplayedLogs(flow.Logs);
                        MatchedLogCount = flow.Logs.Count(l => l.MatchCount > 0 || keywords.Count == 0);
                    });
                });

                StatusMessage = $"Analiz tamamlandı — {MatchedLogCount} eşleşen gösteriliyor.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Hata: {ex.Message}";
                AppLogger.LogError("Analiz edilirken hata", ex);
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void PopulateDisplayedLogs(IEnumerable<LogEntry> logs)
        {
            int displayCountTotal = 0;

            if (IsSplitView)
            {
                var selectedFiles = LoadedFiles.Where(f => f.IsChecked).Select(f => f.FileName).ToList();
                
                if (selectedFiles.Count > 4)
                {
                    StatusMessage = $"⚠️ En fazla 4 dosya yanyana gösterilebilir. Diğerleri atlandı.";
                    selectedFiles = selectedFiles.Take(4).ToList();
                }

                IsSplit1Visible = selectedFiles.Count > 0;
                IsSplit2Visible = selectedFiles.Count > 1;
                IsSplit3Visible = selectedFiles.Count > 2;
                IsSplit4Visible = selectedFiles.Count > 3;

                IsSplitter1Visible = selectedFiles.Count > 1;
                IsSplitter2Visible = selectedFiles.Count > 2;
                IsSplitter3Visible = selectedFiles.Count > 3;

                SplitFileName1 = selectedFiles.Count > 0 ? selectedFiles[0] : "Dosya 1";
                SplitFileName2 = selectedFiles.Count > 1 ? selectedFiles[1] : "Dosya 2";
                SplitFileName3 = selectedFiles.Count > 2 ? selectedFiles[2] : "Dosya 3";
                SplitFileName4 = selectedFiles.Count > 3 ? selectedFiles[3] : "Dosya 4";

                var list1 = new List<LogEntry>();
                var list2 = new List<LogEntry>();
                var list3 = new List<LogEntry>();
                var list4 = new List<LogEntry>();

                foreach (var log in logs)
                {
                    if (selectedFiles.Count > 0 && string.Equals(log.SourceFileName, selectedFiles[0], StringComparison.OrdinalIgnoreCase))
                        list1.Add(log);
                    else if (selectedFiles.Count > 1 && string.Equals(log.SourceFileName, selectedFiles[1], StringComparison.OrdinalIgnoreCase))
                        list2.Add(log);
                    else if (selectedFiles.Count > 2 && string.Equals(log.SourceFileName, selectedFiles[2], StringComparison.OrdinalIgnoreCase))
                        list3.Add(log);
                    else if (selectedFiles.Count > 3 && string.Equals(log.SourceFileName, selectedFiles[3], StringComparison.OrdinalIgnoreCase))
                        list4.Add(log);
                }

                DisplayedLogs.ReplaceAll(Array.Empty<LogEntry>());
                SplitLogList1.ReplaceAll(list1);
                SplitLogList2.ReplaceAll(list2);
                SplitLogList3.ReplaceAll(list3);
                SplitLogList4.ReplaceAll(list4);
                
                displayCountTotal = list1.Count + list2.Count + list3.Count + list4.Count;
                
                if (selectedFiles.Count < 2)
                {
                    StatusMessage = "⚠️ Yanyana Karşılaştırma Modu için 'Yüklenen Dosyalar' kısmından en az 2 farklı dosya seçili olmalıdır!";
                }
                else
                {
                    StatusMessage = $"Yanyana Mod: {selectedFiles.Count} dosya karşılaştırılıyor. Toplam {displayCountTotal} eşleşen.";
                }
            }
            else
            {
                var logList = logs.ToList();
                DisplayedLogs.ReplaceAll(logList);
                SplitLogList1.ReplaceAll(Array.Empty<LogEntry>());
                SplitLogList2.ReplaceAll(Array.Empty<LogEntry>());
                SplitLogList3.ReplaceAll(Array.Empty<LogEntry>());
                SplitLogList4.ReplaceAll(Array.Empty<LogEntry>());
                displayCountTotal = logList.Count;
                
                if (StatusMessage == "Analiz ediliyor...")
                {
                    StatusMessage = $"Tüm loglar gösteriliyor ({displayCountTotal} adet)";
                }
            }
        }

        private void ExecuteClear(object? _)
        {
            AppLogger.LogInfo("Loglar ve UI durumu temizleniyor.");
            
            _allCollectedLogs.Clear();
            DisplayedLogs.Clear();
            SplitLogList1.Clear();
            SplitLogList2.Clear();
            SplitLogList3.Clear();
            SplitLogList4.Clear();
            
            LoadedFiles.Clear();
            OnPropertyChanged(nameof(HasLoadedFiles));
            SelectedLog = null;
            SearchKeywords.Clear();
            NewKeyword = string.Empty;
            ExcludeKeywords.Clear();
            NewExcludeKeyword = string.Empty;
            MessageSearchText = string.Empty;
            TotalLogCount = 0;
            MatchedLogCount = 0;

            SplitFileName1 = "Dosya 1";
            SplitFileName2 = "Dosya 2";
            SplitFileName3 = "Dosya 3";
            SplitFileName4 = "Dosya 4";
            
            IsSplit1Visible = false;
            IsSplit2Visible = false;
            IsSplit3Visible = false;
            IsSplit4Visible = false;
            
            IsSplitter1Visible = false;
            IsSplitter2Visible = false;
            IsSplitter3Visible = false;
            
            _filterInfo = true;
            OnPropertyChanged(nameof(FilterInfo));
            
            _filterWarning = true;
            OnPropertyChanged(nameof(FilterWarning));
            
            _filterError = true;
            OnPropertyChanged(nameof(FilterError));
            
            _showOnlyMatches = false;
            OnPropertyChanged(nameof(ShowOnlyMatches));
            
            _startTimeText = "00:00:00";
            OnPropertyChanged(nameof(StartTimeText));
            _endTimeText = "23:59:59";
            OnPropertyChanged(nameof(EndTimeText));
            
            IsSplitView = false;
            
            StatusMessage = "Temizlendi. Yeni analiz için hazır.";
        }

        /// <summary>
        /// Normal mod: Tüm havuzu güncelleyip filtre uygular. Küçük dosyalar için.
        /// </summary>
        public void AddLogsFromFiles(IEnumerable<LogEntry> logs)
        {
            var logList = logs.ToList();
            _allCollectedLogs.AddRange(logList);
            TotalLogCount = _allCollectedLogs.Count;

            // Yeni dosyaları file filter listesine ekle
            RegisterNewFiles(logList);

            ApplyFilter();
            StatusMessage = $"Dosyalardan {logList.Count} log eklendi. Toplam: {TotalLogCount}";
        }

        /// <summary>
        /// Streaming mod: Sadece yeni chunk'ı doğrudan ekler, tüm havuzu yeniden filtrelemez.
        /// O(n) — büyük dosyalar için chunk başına sabit maliyet.
        /// </summary>
        public void AddLogsStreaming(IEnumerable<LogEntry> logs)
        {
            var logList = logs.ToList();
            _allCollectedLogs.AddRange(logList);
            TotalLogCount = _allCollectedLogs.Count;

            RegisterNewFiles(logList);

            // Keyword filtresi yoksa direkt ekle (en yaygın senaryo)
            var keywords = SearchKeywords.Select(k => k.Value).ToList();
            var excludes = ExcludeKeywords.Select(k => k.Value).ToList();
            var startTs = StartTimeSpan;
            var endTs = EndTimeSpan;

            var toAdd = logList.Where(l =>
            {
                // Seviye filtresi
                if (l.Level == Core.Enums.LogLevel.Error && !FilterError) return false;
                if (l.Level == Core.Enums.LogLevel.Warning && !FilterWarning) return false;
                if (l.Level != Core.Enums.LogLevel.Error && l.Level != Core.Enums.LogLevel.Warning && !FilterInfo) return false;

                // Saat filtresi
                if (startTs > TimeSpan.Zero && l.Timestamp.TimeOfDay < startTs) return false;
                if (endTs < new TimeSpan(23, 59, 59) && l.Timestamp.TimeOfDay > endTs) return false;

                // Hariç kelime filtresi
                if (excludes.Count > 0 && excludes.Any(e =>
                    (l.Message?.Contains(e, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (l.Summary?.Contains(e, StringComparison.OrdinalIgnoreCase) ?? false))) return false;

                return true;
            }).Select(l =>
            {
                if (keywords.Count == 0) return l with { MatchCount = 0 };
                int mc = keywords.Count(kw =>
                    (l.Message?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (l.Summary?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (l.Endpoint?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    l.Identifiers.Values.Any(v => v.Contains(kw, StringComparison.OrdinalIgnoreCase)));
                if (ShowOnlyMatches && mc == 0) return null;
                return l with { MatchCount = mc };
            }).Where(l => l != null).Select(l => l!).ToList();

            if (!IsSplitView)
            {
                DisplayedLogs.AddRange(toAdd);
            }
            else
            {
                // Split modda dosya adına göre dağıt
                var selectedFiles = LoadedFiles.Where(f => f.IsChecked).Select(f => f.FileName).ToList();
                SplitLogList1.AddRange(toAdd.Where(l => selectedFiles.Count > 0 && string.Equals(l.SourceFileName, selectedFiles[0], StringComparison.OrdinalIgnoreCase)));
                SplitLogList2.AddRange(toAdd.Where(l => selectedFiles.Count > 1 && string.Equals(l.SourceFileName, selectedFiles[1], StringComparison.OrdinalIgnoreCase)));
                SplitLogList3.AddRange(toAdd.Where(l => selectedFiles.Count > 2 && string.Equals(l.SourceFileName, selectedFiles[2], StringComparison.OrdinalIgnoreCase)));
                SplitLogList4.AddRange(toAdd.Where(l => selectedFiles.Count > 3 && string.Equals(l.SourceFileName, selectedFiles[3], StringComparison.OrdinalIgnoreCase)));
            }

            MatchedLogCount = DisplayedLogs.Count + SplitLogList1.Count + SplitLogList2.Count + SplitLogList3.Count + SplitLogList4.Count;
        }

        /// <summary>
        /// Yeni dosya adlarını LoadedFiles listesine ekler ve log count'u günceller.
        /// </summary>
        private void RegisterNewFiles(List<LogEntry> logList)
        {
            var newFileNames = logList
                .Select(l => l.SourceFileName)
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f => !LoadedFiles.Any(lf => lf.FileName.Equals(f, StringComparison.OrdinalIgnoreCase)));

            bool addedNewFiles = false;
            foreach (var fn in newFileNames)
            {
                var item = new FileFilterItem
                {
                    FileName = fn,
                    IsChecked = true,
                    LogCount = logList.Count(l => l.SourceFileName.Equals(fn, StringComparison.OrdinalIgnoreCase)),
                    Owner = this
                };
                LoadedFiles.Add(item);
                addedNewFiles = true;
            }

            if (addedNewFiles)
                OnPropertyChanged(nameof(HasLoadedFiles));

            // Log count güncelle
            foreach (var file in LoadedFiles)
            {
                file.LogCount = _allCollectedLogs.Count(l =>
                    l.SourceFileName.Equals(file.FileName, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    // ═══════════════════════════════════════════════
    //              YARDIMCI MODELLER
    // ═══════════════════════════════════════════════

    public class SearchKeyword
    {
        public string Value { get; set; } = string.Empty;
        public override string ToString() => Value;
    }

    /// <summary>
    /// Dosya filtre listesindeki her öğe — checkbox + dosya adı + log sayısı.
    /// </summary>
    public class FileFilterItem : Base.ViewModelBase
    {
        public MainViewModel? Owner { get; set; }
        public string FileName { get; set; } = string.Empty;

        private int _logCount;
        public int LogCount
        {
            get => _logCount;
            set => SetProperty(ref _logCount, value);
        }

        private bool _isChecked = true;
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (SetProperty(ref _isChecked, value))
                {
                    Owner?.OnFileFilterChanged();
                }
            }
        }

        public string DisplayText => $"{FileName} ({LogCount})";
    }
}
