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

        // GVN3: Bellek güvenlik limiti. Bu sayı aşılırsa yeni chunk'lar
        // kabul edilmez; kullanıcıya dosyayı temizleyip tekrar denemesi önerilir.
        private const int MaxCollectedLogs = 2_000_000;
        private bool _memoryLimitWarned;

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

        // UX4: Tarih aralığı filtresi. Null ise o yön kısıtlanmaz.
        // Kullanıcı tek yönlü (yalnız başlangıç ya da yalnız bitiş) aralık da verebilir.
        private DateTime? _startDateFilter;
        public DateTime? StartDateFilter
        {
            get => _startDateFilter;
            set { if (SetProperty(ref _startDateFilter, value)) DebounceFilter(); }
        }

        private DateTime? _endDateFilter;
        public DateTime? EndDateFilter
        {
            get => _endDateFilter;
            set { if (SetProperty(ref _endDateFilter, value)) DebounceFilter(); }
        }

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

        private int _compareSelectionCount;
        public int CompareSelectionCount
        {
            get => _compareSelectionCount;
            set
            {
                if (SetProperty(ref _compareSelectionCount, value))
                {
                    OnPropertyChanged(nameof(CompareButtonText));
                }
            }
        }

        public string CompareButtonText => CompareSelectionCount == 2
            ? "⚖ Karşılaştır"
            : CompareSelectionCount > 0
                ? $"⚖ Karşılaştır ({CompareSelectionCount}/2)"
                : "⚖ Karşılaştırmak İçin Seç";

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
            set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(CanCancelParsing));
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        private int _parsingProgress;
        public int ParsingProgress
        {
            get => _parsingProgress;
            set => SetProperty(ref _parsingProgress, value);
        }

        // UX2: Parse işini iptal etmek için CancellationTokenSource.
        // MainWindow, parse başlamadan önce yeni bir token alır; iptal tuşu bu token'ı tetikler.
        public System.Threading.CancellationTokenSource? ParseCts { get; set; }
        public bool CanCancelParsing => IsLoading;

        public System.Windows.Input.ICommand CancelParseCommand => new RelayCommand(_ =>
        {
            try { ParseCts?.Cancel(); StatusMessage = "İptal ediliyor..."; }
            catch { }
        }, _ => IsLoading && ParseCts != null && !ParseCts.IsCancellationRequested);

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

        private string _selectedTheme = Core.Enums.SettingKeys.Theme.Dark;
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

        public List<string> AvailableThemes { get; } = new() { Core.Enums.SettingKeys.Theme.Dark, Core.Enums.SettingKeys.Theme.Light };

        private string _detailPanelPosition = Core.Enums.SettingKeys.Position.Right;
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

        public bool IsDetailRight => DetailPanelPosition == Core.Enums.SettingKeys.Position.Right;
        public bool IsDetailBottom => DetailPanelPosition == Core.Enums.SettingKeys.Position.Bottom;

        public List<string> DetailPanelPositions { get; } = new() { Core.Enums.SettingKeys.Position.Right, Core.Enums.SettingKeys.Position.Bottom };

        private string _syntaxHighlightMode = Core.Enums.SettingKeys.Syntax.Auto;
        public string SyntaxHighlightMode
        {
            get => _syntaxHighlightMode;
            set
            {
                if (SetProperty(ref _syntaxHighlightMode, value))
                    SaveSettings();
            }
        }

        public List<string> SyntaxModes { get; } = new()
        {
            Core.Enums.SettingKeys.Syntax.Auto,
            Core.Enums.SettingKeys.Syntax.Xml,
            Core.Enums.SettingKeys.Syntax.Json,
            Core.Enums.SettingKeys.Syntax.None
        };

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

        private string _selectedProfileName = Core.Enums.SettingKeys.Profile.Default;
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

            string themeFile = themeName == Core.Enums.SettingKeys.Theme.Light
                ? "Themes/LightTheme.xaml"
                : "Themes/DarkTheme.xaml";

            // TC3/PERF6: Tüm merged dictionary'leri silmek yerine sadece tema
            // kaynaklarını kaldırıp yeni temayı ekliyoruz. Böylece 3rd-party
            // kontrollerin stilleri ve başka merged kaynaklar korunur ve
            // tema değişimi sırasındaki flash minimize olur.
            for (int i = mergedDicts.Count - 1; i >= 0; i--)
            {
                var src = mergedDicts[i].Source?.OriginalString;
                if (!string.IsNullOrEmpty(src) &&
                    (src.Contains("Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                     src.Contains("Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    mergedDicts.RemoveAt(i);
                }
            }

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
                ActiveProfile = SelectedProfileName ?? Core.Enums.SettingKeys.Profile.Default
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
        public ICommand ResetDateRangeCommand { get; }
        public ICommand ResetAllFiltersCommand { get; }
        public ICommand CloseSplitCommand { get; }
        public ICommand ExportTxtCommand { get; }
        public ICommand ExportCsvCommand { get; }
        public ICommand ExportXlsxCommand { get; }
        /// <summary>
        /// Kullanıcıya kapsam/seviye/format seçenekleri sunan diyalog tabanlı
        /// export komutu. UI'da tek butonla tetiklenmesi önerilir.
        /// </summary>
        public ICommand ExportCommand { get; }
        public ICommand OpenCompareCommand { get; }

        /// <summary>
        /// UI tarafında kullanıcının aktif olarak seçtiği satırları sağlayan delegate.
        /// MainWindow, view yüklenir yüklenmez bu delegate'i set eder.
        /// Seçim yoksa boş/null döner ve export o zaman görünen tüm listeyi kullanır.
        /// </summary>
        public Func<IEnumerable<LogEntry>>? GetSelectedLogsProvider { get; set; }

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
                SelectedTheme = Core.Enums.SettingKeys.Theme.Dark;
                DetailPanelPosition = Core.Enums.SettingKeys.Position.Right;
                SyntaxHighlightMode = Core.Enums.SettingKeys.Syntax.Auto;
                SelectedProfileName = Core.Enums.SettingKeys.Profile.Default;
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
                if (existing != null &&
                    SelectedProfileName != Core.Enums.SettingKeys.Profile.Default &&
                    SelectedProfileName != Core.Enums.SettingKeys.Profile.Light &&
                    SelectedProfileName != Core.Enums.SettingKeys.Profile.Analyze)
                {
                    _profileStore.Profiles.Remove(existing);
                    SettingsManager.SaveProfiles(_profileStore);
                    RefreshProfileNames();
                    SelectedProfileName = Core.Enums.SettingKeys.Profile.Default;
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
            ResetDateRangeCommand = new RelayCommand(_ =>
            {
                StartDateFilter = null;
                EndDateFilter = null;
            });
            ResetAllFiltersCommand = new RelayCommand(_ =>
            {
                StartTimeText = "00:00:00";
                EndTimeText = "23:59:59";
                StartDateFilter = null;
                EndDateFilter = null;
                SearchKeywords.Clear();
                ExcludeKeywords.Clear();
                FilterInfo = true;
                FilterWarning = true;
                FilterError = true;
                ShowOnlyMatches = false;
                StatusMessage = "Tüm filtreler temizlendi.";
                DebounceFilter();
            });
            CloseSplitCommand = new RelayCommand(p => ExecuteCloseSplit(p as string ?? string.Empty));

            // Geriye dönük uyumluluk: eski format-spesifik komutlar artık hepsi
            // aynı diyaloğu açıp ön-seçili formatla başlatır.
            ExportTxtCommand = new RelayCommand(_ => ShowExportDialog("txt"), _ => HasAnyLogsToExport());
            ExportCsvCommand = new RelayCommand(_ => ShowExportDialog("csv"), _ => HasAnyLogsToExport());
            ExportXlsxCommand = new RelayCommand(_ => ShowExportDialog("xlsx"), _ => HasAnyLogsToExport());
            ExportCommand = new RelayCommand(_ => ShowExportDialog(null), _ => HasAnyLogsToExport());
            OpenCompareCommand = new RelayCommand(_ => ExecuteOpenCompare());
        }

        // ═══════════════════════════════════════════════
        //           EXPORT & COMPARE
        // ═══════════════════════════════════════════════

        private bool HasAnyLogsToExport()
        {
            return DisplayedLogs.Count > 0
                || SplitLogList1.Count > 0 || SplitLogList2.Count > 0
                || SplitLogList3.Count > 0 || SplitLogList4.Count > 0;
        }

        /// <summary>
        /// Verilen kapsama göre ham satır listesini döner (seviye filtresi uygulanmadan).
        /// </summary>
        private List<LogEntry> GetLogsByScope(Core.Enums.ExportScope scope)
        {
            switch (scope)
            {
                case Core.Enums.ExportScope.SelectedRows:
                    return GetSelectedLogsProvider?.Invoke().OrderBy(l => l.Timestamp).ToList()
                           ?? new List<LogEntry>();

                case Core.Enums.ExportScope.AllLoaded:
                    return _allCollectedLogs.OrderBy(l => l.Timestamp).ToList();

                case Core.Enums.ExportScope.DisplayedAll:
                default:
                    if (IsSplitView)
                    {
                        return SplitLogList1
                            .Concat(SplitLogList2)
                            .Concat(SplitLogList3)
                            .Concat(SplitLogList4)
                            .OrderBy(l => l.Timestamp)
                            .ToList();
                    }
                    return DisplayedLogs.ToList();
            }
        }

        /// <summary>
        /// Log listesine seviye filtresini uygular.
        /// </summary>
        private static List<LogEntry> ApplyLevelFilter(List<LogEntry> logs, Core.Enums.ExportLevelFilter filter)
        {
            if (filter == Core.Enums.ExportLevelFilter.All) return logs;

            return filter switch
            {
                Core.Enums.ExportLevelFilter.ErrorsOnly => logs
                    .Where(l => l.Level == Core.Enums.LogLevel.Error || l.Level == Core.Enums.LogLevel.Fatal)
                    .ToList(),
                Core.Enums.ExportLevelFilter.WarningsAndErrors => logs
                    .Where(l => l.Level == Core.Enums.LogLevel.Warning
                             || l.Level == Core.Enums.LogLevel.Error
                             || l.Level == Core.Enums.LogLevel.Fatal)
                    .ToList(),
                _ => logs
            };
        }

        /// <summary>
        /// UI tarafındaki ExportOptionsWindow'u açmak için kullanılan delegate.
        /// MainWindow, view yüklenir yüklenmez bu delegate'i set eder.
        /// Dönen tuple null ise kullanıcı iptal etmiştir.
        /// </summary>
        public Func<int, int, int, (Core.Enums.ExportScope scope, Core.Enums.ExportLevelFilter level, string format)?>? ExportOptionsPrompt { get; set; }

        /// <summary>
        /// Export diyalogunu açar, kullanıcıdan kapsam/seviye/format alır ve export'u gerçekleştirir.
        /// <paramref name="preferredFormat"/> verilirse dialog o format önseçili açılır;
        /// null ise dialog'un kendi default'u (xlsx) kullanılır.
        /// </summary>
        private void ShowExportDialog(string? preferredFormat)
        {
            if (!HasAnyLogsToExport())
            {
                StatusMessage = "⚠️ Dışa aktarılacak log yok.";
                return;
            }

            int selectedCount = GetSelectedLogsProvider?.Invoke().Count() ?? 0;
            int displayedCount = IsSplitView
                ? (SplitLogList1.Count + SplitLogList2.Count + SplitLogList3.Count + SplitLogList4.Count)
                : DisplayedLogs.Count;
            int allCount = _allCollectedLogs.Count;

            if (ExportOptionsPrompt == null)
            {
                // UI prompt bağlanmamışsa (örn. test ortamı) güvenli geri dönüş:
                // Eski davranış — seçim varsa seçiliyi, yoksa görünen listeyi xlsx olarak aktar.
                var fallbackScope = selectedCount > 0
                    ? Core.Enums.ExportScope.SelectedRows
                    : Core.Enums.ExportScope.DisplayedAll;
                RunExport(fallbackScope, Core.Enums.ExportLevelFilter.All, preferredFormat ?? "xlsx");
                return;
            }

            var result = ExportOptionsPrompt(selectedCount, displayedCount, allCount);
            if (result == null) return; // kullanıcı iptal etti

            var (scope, level, format) = result.Value;
            if (!string.IsNullOrEmpty(preferredFormat))
            {
                // Dialog içinde zaten seçim yapıldı; preferredFormat sadece başlangıç önerisiydi.
                // (Dialog tarafından set edilmiş olan format'a saygı duyuyoruz.)
            }
            RunExport(scope, level, format);
        }

        private void RunExport(Core.Enums.ExportScope scope, Core.Enums.ExportLevelFilter level, string format)
        {
            var logs = ApplyLevelFilter(GetLogsByScope(scope), level);
            if (logs.Count == 0)
            {
                StatusMessage = "⚠️ Seçilen kapsam ve filtreyle eşleşen log bulunamadı.";
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"logsync_export_{DateTime.Now:yyyyMMdd_HHmmss}",
                AddExtension = true,
                DefaultExt = format,
                Filter = format switch
                {
                    "txt" => "Metin Dosyası (*.txt)|*.txt",
                    "csv" => "CSV Dosyası (*.csv)|*.csv",
                    "xlsx" => "Excel Çalışma Kitabı (*.xlsx)|*.xlsx",
                    _ => "Tüm Dosyalar (*.*)|*.*"
                }
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                switch (format)
                {
                    case "txt":
                        LogExporter.ExportToTxt(logs, dialog.FileName);
                        break;
                    case "csv":
                        LogExporter.ExportToCsv(logs, dialog.FileName);
                        break;
                    case "xlsx":
                        LogExporter.ExportToXlsx(logs, dialog.FileName);
                        break;
                }

                string scopeText = scope switch
                {
                    Core.Enums.ExportScope.SelectedRows => "seçili",
                    Core.Enums.ExportScope.AllLoaded => "tüm yüklenmiş",
                    _ => "görünen"
                };
                string levelText = level switch
                {
                    Core.Enums.ExportLevelFilter.ErrorsOnly => " (sadece hatalar)",
                    Core.Enums.ExportLevelFilter.WarningsAndErrors => " (uyarı+hatalar)",
                    _ => ""
                };

                StatusMessage = $"✅ {logs.Count} {scopeText} satır{levelText} dışa aktarıldı: {System.IO.Path.GetFileName(dialog.FileName)}";
                AppLogger.LogInfo($"Export tamamlandı ({format}, scope={scope}, level={level}): {dialog.FileName} — {logs.Count} satır.");
            }
            catch (Exception ex)
            {
                StatusMessage = $"❌ Export hatası: {ex.Message}";
                AppLogger.LogError("Export sırasında hata.", ex);
            }
        }

        private void ExecuteOpenCompare()
        {
            string leftTitle = string.Empty;
            string rightTitle = string.Empty;
            try
            {
                var selectedLogs = GetSelectedLogsProvider?.Invoke()
                    .DistinctBy(l => l.Id)
                    .ToList() ?? new List<LogEntry>();

                CompareSelectionCount = selectedLogs.Count;
                if (selectedLogs.Count != 2)
                {
                    StatusMessage = selectedLogs.Count == 0
                        ? "Karşılaştırmak için analiz listesinden 2 log satırı seçin."
                        : $"Karşılaştırma için tam 2 log seçin. Şu an seçili: {selectedLogs.Count}.";
                    System.Windows.MessageBox.Show(
                        "Karşılaştırma penceresini açmak için analiz listesinden tam olarak 2 log satırı seçmeniz gerekir.",
                        "Karşılaştır — Log Seçimi",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Information);
                    return;
                }

                var left = selectedLogs[0];
                var right = selectedLogs[1];
                leftTitle = BuildCompareTitle(left);
                rightTitle = BuildCompareTitle(right);
                var result = StructuredFileCompareEngine.ComparePayloads(
                    leftTitle,
                    GetComparablePayload(left),
                    rightTitle,
                    GetComparablePayload(right));

                var window = new Windows.StructuredCompareWindow(result)
                {
                    Owner = System.Windows.Application.Current.MainWindow
                };
                window.Show();
                StatusMessage = $"⚖ Seçili 2 log karşılaştırıldı — {result.ChangedCount + result.OnlyLeftCount + result.OnlyRightCount} fark.";
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Karşılaştırma penceresi açılırken hata", ex);
                StatusMessage = $"❌ Karşılaştırma hatası: {ex.Message}";
                string selectedInfo = string.IsNullOrWhiteSpace(leftTitle) || string.IsNullOrWhiteSpace(rightTitle)
                    ? ""
                    : $"\n\nSeçilen loglar:\n1) {leftTitle}\n2) {rightTitle}";
                System.Windows.MessageBox.Show(
                    $"Karşılaştırma penceresi açılamadı.{selectedInfo}\n\nHata: {ex.Message}",
                    "Karşılaştır — Hata",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }
        }

        public void UpdateCompareSelectionCount(int count)
        {
            CompareSelectionCount = count;
        }

        private static string GetComparablePayload(LogEntry log)
        {
            if (LooksStructured(log.Message))
                return log.Message;

            if (LooksStructured(log.RawData))
                return log.RawData;

            return !string.IsNullOrWhiteSpace(log.Message)
                ? log.Message
                : log.RawData;
        }

        private static bool LooksStructured(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            var trimmed = text.Trim();
            return trimmed.StartsWith("{")
                || trimmed.StartsWith("[")
                || trimmed.StartsWith("<")
                || trimmed.Contains('{')
                || trimmed.Contains('[')
                || trimmed.Contains("<?xml", StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildCompareTitle(LogEntry log)
        {
            var endpoint = string.IsNullOrWhiteSpace(log.EndpointOrTag) ? log.Summary : log.EndpointOrTag;
            if (!string.IsNullOrWhiteSpace(endpoint) && endpoint.Length > 60)
                endpoint = endpoint[..60] + "...";

            return $"{log.SourceFileName} | {log.Timestamp:HH:mm:ss.fff} | {endpoint}";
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
            // Seçili dosya sayısı değişti: OpenCompareCommand'ın (ve diğerlerinin)
            // IsEnabled / CanExecute durumunu yeniden değerlendir.
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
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

            // UX4: Tarih aralığı filtresi. Sadece set edilmişse uygulanır.
            var sd = _startDateFilter?.Date;
            var ed = _endDateFilter?.Date;
            if (sd.HasValue) baseLogs = baseLogs.Where(l => l.Timestamp.Date >= sd.Value);
            if (ed.HasValue) baseLogs = baseLogs.Where(l => l.Timestamp.Date <= ed.Value);

            // Negatif Arama (Hariç Tutulanlar)
            if (ExcludeKeywords.Count > 0)
            {
                var excludes = ExcludeKeywords.Select(k => k.Value).ToList();
                baseLogs = baseLogs.Where(l => !excludes.Any(e =>
                    (l.Message != null && l.Message.Contains(e, StringComparison.OrdinalIgnoreCase)) ||
                    (l.Summary != null && l.Summary.Contains(e, StringComparison.OrdinalIgnoreCase)) ||
                    (l.EndpointOrTag != null && l.EndpointOrTag.Contains(e, StringComparison.OrdinalIgnoreCase))
                ));
            }


            // Seviye Filtresi (Error / Warning / Info)
            // B6 fix: Fatal → FilterError ile birlikte, Debug → FilterInfo ile birlikte.
            if (!FilterError || !FilterWarning || !FilterInfo)
            {
                baseLogs = baseLogs.Where(l => PassesLevelFilter(l.Level));
            }

            return baseLogs.ToList();
        }

        /// <summary>
        /// Level filtresinin tek noktadan uygulanan halidir. Hem normal hem
        /// streaming yolunda aynı semantiği sağlar.
        /// </summary>
        private bool PassesLevelFilter(Core.Enums.LogLevel level)
        {
            return level switch
            {
                Core.Enums.LogLevel.Fatal => FilterError,
                Core.Enums.LogLevel.Error => FilterError,
                Core.Enums.LogLevel.Warning => FilterWarning,
                Core.Enums.LogLevel.Info => FilterInfo,
                Core.Enums.LogLevel.Debug => FilterInfo,
                _ => FilterInfo
            };
        }

        // ═══════════════════════════════════════════════
        //              ANALİZ & FİLTRELEME
        // ═══════════════════════════════════════════════

        // ApplyFilter'ın kendi re-entrancy koruması. IsLoading'e bağlı değil;
        // çünkü parse loop'u da IsLoading=true yapıyor ve o sırada yeni dosya
        // eklendikçe ApplyFilter çağrılması gerekir.
        private int _applyFilterRunning;

        public void ApplyFilter()
        {
            _ = ApplyFilterAsync();
        }

        public async Task ApplyFilterAsync()
        {
            // Aynı anda iki filter çalışmasın. Parse sırasında IsLoading=true
            // olsa bile burası devam etmeli (B1 fix).
            if (System.Threading.Interlocked.Exchange(ref _applyFilterRunning, 1) == 1)
                return;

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
                System.Threading.Interlocked.Exchange(ref _applyFilterRunning, 0);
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
            _memoryLimitWarned = false;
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
            CompareSelectionCount = 0;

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

            // B4 fix: IsSplitView setter'ı ApplyFilter tetikliyor; burada
            // zaten her şey temizlendi, gereksiz iş yapmasın diye private field'ı setliyoruz.
            _isSplitView = false;
            OnPropertyChanged(nameof(IsSplitView));

            StatusMessage = "Temizlendi. Yeni analiz için hazır.";
        }

        /// <summary>
        /// GVN3: Havuzu MaxCollectedLogs sınırının altında tutar.
        /// Limit aşılırsa kalan kısım atılır ve kullanıcıya bir kez uyarı verilir.
        /// </summary>
        private List<LogEntry> TruncateToLimit(IEnumerable<LogEntry> logs)
        {
            var list = logs.ToList();
            int room = MaxCollectedLogs - _allCollectedLogs.Count;

            if (room <= 0)
            {
                if (!_memoryLimitWarned)
                {
                    _memoryLimitWarned = true;
                    StatusMessage = $"⚠ Bellek limiti ({MaxCollectedLogs:N0}) doldu. Yeni loglar atlanıyor. Temizleyip tekrar yükleyin.";
                    AppLogger.LogWarning($"Memory limit reached: {_allCollectedLogs.Count} logs already collected.");
                }
                return new List<LogEntry>();
            }

            if (list.Count > room)
            {
                if (!_memoryLimitWarned)
                {
                    _memoryLimitWarned = true;
                    StatusMessage = $"⚠ {MaxCollectedLogs:N0} log limitine ulaşıldı. Fazlası atlandı.";
                    AppLogger.LogWarning($"Memory limit cap hit: truncating chunk from {list.Count} to {room}.");
                }
                list = list.Take(room).ToList();
            }

            return list;
        }

        /// <summary>
        /// Normal mod: Tüm havuzu güncelleyip filtre uygular. Küçük dosyalar için.
        /// </summary>
        public void AddLogsFromFiles(IEnumerable<LogEntry> logs)
        {
            var logList = TruncateToLimit(logs);
            if (logList.Count == 0) return;

            _allCollectedLogs.AddRange(logList);
            TotalLogCount = _allCollectedLogs.Count;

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
            var logList = TruncateToLimit(logs);
            if (logList.Count == 0) return;

            _allCollectedLogs.AddRange(logList);
            TotalLogCount = _allCollectedLogs.Count;

            RegisterNewFiles(logList);

            // PERF5: Array'e bir kere dönüp tekrar dönüşü engelliyoruz.
            // Keyword'ler yoksa `with { MatchCount = 0 }` allocation'ını da atlıyoruz.
            var keywordArr = SearchKeywords.Select(k => k.Value).ToArray();
            var excludeArr = ExcludeKeywords.Select(k => k.Value).ToArray();
            var startTs = StartTimeSpan;
            var endTs = EndTimeSpan;
            var fullDay = new TimeSpan(23, 59, 59);
            var sdate = _startDateFilter?.Date;
            var edate = _endDateFilter?.Date;
            bool hasKeywords = keywordArr.Length > 0;
            bool hasExcludes = excludeArr.Length > 0;
            bool showOnlyMatches = ShowOnlyMatches;

            var toAdd = new List<LogEntry>(logList.Count);
            foreach (var l in logList)
            {
                if (!PassesLevelFilter(l.Level)) continue;

                if (startTs > TimeSpan.Zero && l.Timestamp.TimeOfDay < startTs) continue;
                if (endTs < fullDay && l.Timestamp.TimeOfDay > endTs) continue;

                if (sdate.HasValue && l.Timestamp.Date < sdate.Value) continue;
                if (edate.HasValue && l.Timestamp.Date > edate.Value) continue;

                if (hasExcludes)
                {
                    bool excluded = false;
                    for (int i = 0; i < excludeArr.Length; i++)
                    {
                        var e = excludeArr[i];
                        if ((l.Message?.Contains(e, StringComparison.OrdinalIgnoreCase) ?? false) ||
                            (l.Summary?.Contains(e, StringComparison.OrdinalIgnoreCase) ?? false) ||
                            (l.EndpointOrTag?.Contains(e, StringComparison.OrdinalIgnoreCase) ?? false))
                        {
                            excluded = true;
                            break;
                        }
                    }
                    if (excluded) continue;
                }

                if (!hasKeywords)
                {
                    // MatchCount zaten 0 → yeni record alloc yapma
                    toAdd.Add(l);
                    continue;
                }

                int mc = 0;
                for (int i = 0; i < keywordArr.Length; i++)
                {
                    var kw = keywordArr[i];
                    if ((l.Message?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (l.Summary?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (l.EndpointOrTag?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        l.Identifiers.Values.Any(v => v.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                    {
                        mc++;
                    }
                }

                if (showOnlyMatches && mc == 0) continue;
                toAdd.Add(mc == 0 ? l : l with { MatchCount = mc });
            }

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

            // B3 fix: Split modda DisplayedLogs boştur, non-split modda Split listeleri boştur.
            // İkisini birden toplamak çifte sayım yapıyordu.
            MatchedLogCount = IsSplitView
                ? SplitLogList1.Count + SplitLogList2.Count + SplitLogList3.Count + SplitLogList4.Count
                : DisplayedLogs.Count;
        }

        /// <summary>
        /// Yeni dosya adlarını LoadedFiles listesine ekler ve log count'u günceller.
        /// </summary>
        private void RegisterNewFiles(List<LogEntry> logList)
        {
            // PERF1: tek bir gruplama ile hem yeni dosyaları tespit edip
            // hem de mevcut dosyaların sayısını inkremental olarak artırıyoruz.
            // Eski hali her chunk'ta tüm _allCollectedLogs'u yeniden tarıyordu.
            var groupedCounts = logList
                .Where(l => !string.IsNullOrEmpty(l.SourceFileName))
                .GroupBy(l => l.SourceFileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var existingByName = LoadedFiles.ToDictionary(
                f => f.FileName, f => f, StringComparer.OrdinalIgnoreCase);

            bool addedNewFiles = false;
            foreach (var kv in groupedCounts)
            {
                if (existingByName.TryGetValue(kv.Key, out var existing))
                {
                    existing.LogCount += kv.Value;
                }
                else
                {
                    var item = new FileFilterItem
                    {
                        FileName = kv.Key,
                        IsChecked = true,
                        LogCount = kv.Value,
                        Owner = this
                    };
                    LoadedFiles.Add(item);
                    addedNewFiles = true;
                }
            }

            if (addedNewFiles)
                OnPropertyChanged(nameof(HasLoadedFiles));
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
