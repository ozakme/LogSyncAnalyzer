using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Controls;
using LogSyncAnalyzer.Converters;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;
using LogSyncAnalyzer.Parsers;
using LogSyncAnalyzer.ViewModels;
using LogSyncAnalyzer.Windows;
using Microsoft.Win32;

namespace LogSyncAnalyzer;

/// <summary>
/// MainWindow — Drag &amp; Drop dosya işleme, parser entegrasyonu ve UI etkileşim mantığı.
/// </summary>
public partial class MainWindow : Window
{
    // KOD3: Detay paneli arama vurgulaması için sabit fırçalar.
    // Static readonly + Freeze ile hem allocation azalır hem thread-safe olur.
    private static readonly Brush SearchHighlightBrush = CreateFrozenBrush(0xFF, 0xD7, 0x00);
    private static readonly Brush SearchHighlightForeground = CreateFrozenBrush(0x00, 0x00, 0x00);

    private static Brush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private readonly LogParserFactory _parserFactory = new();
    private DispatcherTimer? _detailSearchTimer;

    public MainWindow()
    {
        InitializeComponent();

        // SelectedLog değiştiğinde syntax highlighting uygula
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.SelectedLog) ||
                    e.PropertyName == nameof(MainViewModel.SelectedLogPayload) ||
                    e.PropertyName == nameof(MainViewModel.SyntaxHighlightMode))
                {
                    UpdateDetailPanel(vm.SelectedLog);
                }
                else if (e.PropertyName == nameof(MainViewModel.MessageSearchText))
                {
                    DebounceDetailSearch(vm.MessageSearchText);
                }
            };

            // Export için seçili satırları view'dan topla
            vm.GetSelectedLogsProvider = CollectSelectedLogs;

            // Export diyaloğunu UI katmanında aç; ViewModel'in platforma bağımlı
            // olmaması için bu köprü MainWindow tarafından kurulur.
            vm.ExportOptionsPrompt = ShowExportOptionsDialog;
        }
    }

    /// <summary>
    /// ViewModel'den çağrılır. Kullanıcıya kapsam/seviye/format seçtiren modal
    /// ExportOptionsWindow'u açar. İptal edilirse null döner.
    /// </summary>
    private (Core.Enums.ExportScope scope, Core.Enums.ExportLevelFilter level, string format)? ShowExportOptionsDialog(
        int selectedCount, int displayedCount, int allCount)
    {
        var dlg = new ExportOptionsWindow(selectedCount, displayedCount, allCount) { Owner = this };
        bool ok = dlg.ShowDialog() == true;
        if (!ok) return null;
        return (dlg.Scope, dlg.LevelFilter, dlg.Format);
    }

    /// <summary>
    /// Aktif tüm DataGrid'lerin SelectedItems'larından LogEntry olanları toplar.
    /// Split modda hangi grid'ten seçim yapılmışsa oranın satırları döner.
    /// Seçim yoksa boş liste döner → ViewModel o durumda görünen listeyi kullanır.
    /// </summary>
    private IEnumerable<LogEntry> CollectSelectedLogs()
    {
        // PERF2: Visual tree'yi her seferinde taramak yerine XAML'daki named
        // grid'leri doğrudan kullanıyoruz. Ekrandaki tüm log grid'leri burada.
        var grids = new[]
        {
            MainDataGrid, SplitGrid1, SplitGrid2, SplitGrid3, SplitGrid4,
            BottomMainDataGrid, BottomSplitGrid1, BottomSplitGrid2, BottomSplitGrid3, BottomSplitGrid4
        };

        var result = new List<LogEntry>();
        foreach (var grid in grids)
        {
            if (grid == null || grid.Visibility != Visibility.Visible) continue;
            foreach (var item in grid.SelectedItems)
            {
                if (item is LogEntry le) result.Add(le);
            }
        }
        return result.DistinctBy(l => l.Id);
    }

    private void CompareSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.UpdateCompareSelectionCount(CollectSelectedLogs().Count());
        }
    }

    private void UpdateDetailPanel(LogEntry? log)
    {
        if (log == null)
        {
            DetailRichTextBox.Document.Blocks.Clear();
            if (BottomDetailRichTextBox != null)
                BottomDetailRichTextBox.Document.Blocks.Clear();
            return;
        }

        var vm = DataContext as MainViewModel;
        var keywords = vm?.SearchKeywords.Select(k => k.Value).ToList();
        var syntaxMode = vm?.SyntaxHighlightMode ?? Core.Enums.SettingKeys.Syntax.Auto;
        var theme = vm?.SelectedTheme ?? Core.Enums.SettingKeys.Theme.Dark;

        string displayMessage = PayloadFormatter.Format(log.Message);

        // PERF4: Detay paneli Right veya Bottom'dan yalnızca biri görünür.
        if (vm?.IsDetailRight == true)
        {
            DetailRichTextBox.Document = SyntaxHighlighter.Highlight(displayMessage, keywords, syntaxMode, theme);
        }
        if (vm?.IsDetailBottom == true && BottomDetailRichTextBox != null)
        {
            BottomDetailRichTextBox.Document = SyntaxHighlighter.Highlight(displayMessage, keywords, syntaxMode, theme);
        }

        if (vm != null && !string.IsNullOrWhiteSpace(vm.MessageSearchText))
        {
            HighlightSearchInDetail(vm.MessageSearchText);
        }
    }

    private void DebounceDetailSearch(string searchText)
    {
        if (_detailSearchTimer == null)
        {
            _detailSearchTimer = new DispatcherTimer();
            _detailSearchTimer.Interval = TimeSpan.FromMilliseconds(250);
            _detailSearchTimer.Tick += (s, e) =>
            {
                _detailSearchTimer.Stop();
                if (DataContext is MainViewModel vm)
                    HighlightSearchInDetail(vm.MessageSearchText);
            };
        }
        _detailSearchTimer.Stop();
        _detailSearchTimer.Start();
    }

    private void HighlightSearchInDetail(string searchText)
    {
        // Önce mevcut vurgulamayı temizle ve paneli yeniden oluştur
        if (DataContext is MainViewModel vm && vm.SelectedLog != null)
        {
            var keywords = vm.SearchKeywords.Select(k => k.Value).ToList();
            var syntaxMode = vm.SyntaxHighlightMode;
            var theme = vm.SelectedTheme;

            if (vm.IsDetailRight)
                DetailRichTextBox.Document = SyntaxHighlighter.Highlight(vm.SelectedLog.Message, keywords, syntaxMode, theme);
            if (vm.IsDetailBottom && BottomDetailRichTextBox != null)
                BottomDetailRichTextBox.Document = SyntaxHighlighter.Highlight(vm.SelectedLog.Message, keywords, syntaxMode, theme);
        }

        if (string.IsNullOrWhiteSpace(searchText))
            return;

        string pattern = searchText.Trim();

        bool firstMatch = true;
        HighlightInRichTextBox(DetailRichTextBox, pattern, SearchHighlightBrush, SearchHighlightForeground, ref firstMatch);

        firstMatch = true;
        if (BottomDetailRichTextBox != null)
            HighlightInRichTextBox(BottomDetailRichTextBox, pattern, SearchHighlightBrush, SearchHighlightForeground, ref firstMatch);
    }

    private static void HighlightInRichTextBox(System.Windows.Controls.RichTextBox rtb, string pattern, Brush bgBrush, Brush fgBrush, ref bool scrollToFirst)
    {
        if (rtb.Document == null) return;

        TextPointer position = rtb.Document.ContentStart;

        while (position != null && position.CompareTo(rtb.Document.ContentEnd) < 0)
        {
            if (position.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                string textRun = position.GetTextInRun(LogicalDirection.Forward);
                int matchIndex = textRun.IndexOf(pattern, StringComparison.OrdinalIgnoreCase);

                if (matchIndex >= 0)
                {
                    var matchStart = position.GetPositionAtOffset(matchIndex);
                    var matchEnd = matchStart?.GetPositionAtOffset(pattern.Length);

                    if (matchStart != null && matchEnd != null)
                    {
                        var range = new TextRange(matchStart, matchEnd);
                        range.ApplyPropertyValue(TextElement.BackgroundProperty, bgBrush);
                        range.ApplyPropertyValue(TextElement.ForegroundProperty, fgBrush);

                        if (scrollToFirst)
                        {
                            try
                            {
                                // B2 fix: rect.Top viewport-relative. VerticalOffset'e
                                // ekleyip çıkartınca yanlış konuma scroll ediyordu.
                                // BringIntoView ile WPF'in kendi hesabı kullanılır.
                                matchStart.Paragraph?.BringIntoView();
                            }
                            catch { }
                            scrollToFirst = false;
                        }

                        // Vurgulanan kismın sonundan devam et
                        position = matchEnd;
                        continue;
                    }
                }
            }

            position = position.GetNextContextPosition(LogicalDirection.Forward);
        }
    }


    /// <summary>
    /// Enter tuşuyla yeni arama kriteri ekler.
    /// </summary>
    private void KeywordTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is MainViewModel vm)
        {
            vm.AddKeywordCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// "Dosya Sec / Birak" alanına tıklandığında çoklu dosya seçici açar.
    /// </summary>
    private async void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        await OpenFilesDialogAsync();
    }

    /// <summary>
    /// UX3: Ctrl+O kısayolu ile tetiklenir.
    /// </summary>
    private async void OpenFiles_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.IsLoading) return;
        await OpenFilesDialogAsync();
    }

    /// <summary>
    /// UX3: Ctrl+O kısayolu için ortak dosya açma akışı. Hem tıklama hem kısayol kullanır.
    /// </summary>
    private async System.Threading.Tasks.Task OpenFilesDialogAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Log Dosyası Seç",
            Filter = "Log Dosyaları|*.txt;*.log;*.svclog;*.xml;*.json;*.out|Tüm Dosyalar|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog() != true) return;

        var files = dialog.FileNames;
        if (DataContext is not MainViewModel vm) return;

        var (supportedFiles, skipped, already) = FilterIncomingFiles(files, vm);

        if (supportedFiles.Length == 0)
        {
            if (already.Length > 0)
                vm.StatusMessage = $"Bu dosya(lar) zaten yüklü: {string.Join(", ", already.Select(Path.GetFileName))}. Önce Temizle'ye basın.";
            else
                vm.StatusMessage = "Desteklenmeyen dosya formatı. (.txt, .log, .svclog, .json, .xml, .out desteklenir)";
            return;
        }

        vm.ParseCts?.Dispose();
        vm.ParseCts = new System.Threading.CancellationTokenSource();
        var ct = vm.ParseCts.Token;

        vm.IsLoading = true;
        if (already.Length > 0)
            vm.StatusMessage = $"{supportedFiles.Length} yeni dosya işleniyor, {already.Length} dosya zaten yüklüydü.";
        else
            vm.StatusMessage = $"{supportedFiles.Length} dosya parse ediliyor...";

        try
        {
            int totalParsed = 0;
            int fileCount = 0;

            foreach (var filePath in supportedFiles)
            {
                if (ct.IsCancellationRequested) break;

                fileCount++;
                vm.StatusMessage = $"Dosya parse ediliyor ({fileCount}/{supportedFiles.Length}): {Path.GetFileName(filePath)}";

                var progress = new Progress<int>(p => vm.ParsingProgress = p);
                vm.ParsingProgress = 0;
                var logs = await Task.Run(() => ParseFile(filePath, progress), ct);

                if (logs.Count > 0)
                {
                    vm.AddLogsFromFiles(logs);
                    totalParsed += logs.Count;
                }
            }

            if (ct.IsCancellationRequested)
                vm.StatusMessage = $"⏹ İptal edildi. {totalParsed} log eklendi. Toplam havuz: {vm.TotalLogCount}.";
            else
                vm.StatusMessage = $"✅ {supportedFiles.Length} dosyadan {totalParsed} log entry parse edildi. " +
                                 $"Toplam havuz: {vm.TotalLogCount}.";
        }
        catch (OperationCanceledException)
        {
            vm.StatusMessage = "⏹ Parse iptal edildi.";
        }
        catch (Exception ex)
        {
            vm.StatusMessage = $"❌ Parse hatası: {ex.Message}";
        }
        finally
        {
            vm.ParsingProgress = 0;
            vm.IsLoading = false;
        }
    }

    /// <summary>
    /// Dosya sürüklendiğinde drop zone'u vurgular.
    /// </summary>
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropZoneBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x58, 0xA6, 0xFF));
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    /// <summary>
    /// Dosyalar bırakıldığında arka planda parse edip tek seferde ViewModel'e ekler.
    /// </summary>
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DropZoneBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3D, 0x44, 0x4D));
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Handled = true; return; }

        var files = (string[])e.Data.GetData(DataFormats.FileDrop)!;
        if (DataContext is not MainViewModel vm) { e.Handled = true; return; }

        var (supportedFiles, _, already) = FilterIncomingFiles(files, vm);

        if (supportedFiles.Length == 0)
        {
            if (already.Length > 0)
                vm.StatusMessage = $"Bu dosya(lar) zaten yüklü: {string.Join(", ", already.Select(Path.GetFileName))}. Önce Temizle'ye basın.";
            else
                vm.StatusMessage = "Desteklenmeyen dosya formatı. (.txt, .log, .svclog, .json, .xml, .out desteklenir)";
            e.Handled = true;
            return;
        }

        if (already.Length > 0)
            vm.StatusMessage = $"{already.Length} dosya zaten yüklüydü, atlandı. Yeni dosyalar parse ediliyor.";

        vm.ParseCts?.Dispose();
        vm.ParseCts = new System.Threading.CancellationTokenSource();
        var ct = vm.ParseCts.Token;

        vm.IsLoading = true;
        int totalParsed = 0;

        try
        {
            for (int i = 0; i < supportedFiles.Length; i++)
            {
                if (ct.IsCancellationRequested) break;

                string filePath = supportedFiles[i];
                string fileName = Path.GetFileName(filePath);
                long fileMb = new FileInfo(filePath).Length / 1024 / 1024;

                vm.StatusMessage = $"⏳ Parse ediliyor ({i + 1}/{supportedFiles.Length}): {fileName} ({fileMb} MB) — lütfen bekleyin...";
                vm.ParsingProgress = 0;

                var progress = new Progress<int>(p =>
                {
                    vm.ParsingProgress = p;
                    vm.StatusMessage = $"⏳ ({i + 1}/{supportedFiles.Length}) {fileName} — %{p}";
                });

                // Tüm dosyayı arka planda parse et, UI donmaz
                var logs = await Task.Run(() => ParseFile(filePath, progress), ct);

                if (logs.Count > 0)
                {
                    vm.AddLogsFromFiles(logs);
                    totalParsed += logs.Count;
                }

                AppLogger.LogInfo($"{fileName}: {logs.Count} log parse edildi.");
            }

            if (ct.IsCancellationRequested)
                vm.StatusMessage = $"⏹ İptal edildi. {totalParsed} log eklendi. Toplam havuz: {vm.TotalLogCount}.";
            else
                vm.StatusMessage = $"✅ {totalParsed} log yüklendi. Toplam havuz: {vm.TotalLogCount}. 'Analiz Et'e basın.";
        }
        catch (OperationCanceledException)
        {
            vm.StatusMessage = "⏹ Parse iptal edildi.";
        }
        catch (Exception ex)
        {
            vm.StatusMessage = $"❌ Parse hatası: {ex.Message}";
            AppLogger.LogError("Dosya parse sırasında hata.", ex);
        }
        finally
        {
            vm.ParsingProgress = 100;
            await Task.Delay(200);
            vm.ParsingProgress = 0;
            vm.IsLoading = false;
        }

        e.Handled = true;
    }

    /// <summary>
    /// KOD5/UX1: Dropdan/dialogdan gelen dosya listesinden desteklenen ve
    /// daha önce yüklenmemiş olanları ayıklar. Atlanan dosyaları da döndürür,
    /// çağıran taraf kullanıcıya bilgi verebilir.
    /// </summary>
    private (string[] Supported, string[] Skipped, string[] AlreadyLoaded) FilterIncomingFiles(
        IEnumerable<string> files, MainViewModel vm)
    {
        var supported = new List<string>();
        var skipped = new List<string>();
        var already = new List<string>();

        var loadedNames = vm.LoadedFiles
            .Select(f => f.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var f in files)
        {
            if (!LogParserFactory.SupportedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            {
                skipped.Add(f);
                continue;
            }
            if (loadedNames.Contains(Path.GetFileName(f)))
            {
                already.Add(f);
                continue;
            }
            supported.Add(f);
        }

        return (supported.ToArray(), skipped.ToArray(), already.ToArray());
    }

    /// <summary>
    /// Tek bir dosyayı parse eder. Content sniffing ile doğru parser'ı seçer.
    /// </summary>
    private List<LogEntry> ParseFile(string filePath, IProgress<int> progress)
    {
        var logs = new List<LogEntry>();
        string fileName = Path.GetFileName(filePath);

        try
        {
            // İlk birkaç satırı oku (content sniffing için)
            string firstFewLines;
            using (var peekReader = new StreamReader(filePath))
            {
                var buffer = new char[2048];
                int read = peekReader.Read(buffer, 0, buffer.Length);
                firstFewLines = new string(buffer, 0, read);
            }

            var parser = _parserFactory.GetParser(fileName, firstFewLines);

            if (parser == null)
            {
                parser = new TextLogParser();
            }

            using var stream = File.OpenRead(filePath);

            foreach (var log in parser.Parse(stream, progress))
            {
                // Dosya adını enjekte et + Summary boşsa Message'dan üret
                logs.Add(log with
                {
                    SourceFileName = fileName,
                    Summary = string.IsNullOrEmpty(log.Summary)
                        ? (log.Message.Split('\n')[0].Length > 120
                            ? log.Message.Split('\n')[0][..120] + "..."
                            : log.Message.Split('\n')[0])
                        : log.Summary
                });
            }
        }
        catch (Exception ex)
        {
            logs.Add(new LogEntry
            {
                Source = Core.Enums.LogSource.Unknown,
                Level = Core.Enums.LogLevel.Error,
                Type = Core.Enums.LogType.Standard,
                Timestamp = DateTime.Now,
                Summary = $"[PARSE HATASI] {fileName}",
                Message = $"[PARSE HATASI] {fileName}: {ex.Message}",
                SourceFileName = fileName,
                RawData = ex.ToString()
            });
        }

        return logs;
    }

    private void BtnPickStartTime_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            var picker = new TimePickerWindow(vm.StartTimeText) { Owner = this };
            if (picker.ShowDialog() == true)
            {
                vm.StartTimeText = picker.SelectedTime;
            }
        }
    }

    private void BtnPickEndTime_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            var picker = new TimePickerWindow(vm.EndTimeText) { Owner = this };
            if (picker.ShowDialog() == true)
            {
                vm.EndTimeText = picker.SelectedTime;
            }
        }
    }

    /// <summary>
    /// DataGrid'de bir satıra çift tıklandığında bağımsız bir detay penceresi açar.
    /// Birden fazla pencere açılabilir — yan yana karşılaştırma mümkün.
    /// </summary>
    private void DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        if (grid.SelectedItem is not LogEntry selectedLog) return;

        // Header'a çift tıklanmışsa pencere açma
        if (e.OriginalSource is System.Windows.Controls.Primitives.DataGridColumnHeader) return;

        string theme = Core.Enums.SettingKeys.Theme.Dark;
        List<string>? keywords = null;
        string syntaxMode = Core.Enums.SettingKeys.Syntax.Auto;

        if (DataContext is MainViewModel vm)
        {
            theme = vm.SelectedTheme;
            keywords = vm.SearchKeywords.Select(k => k.Value).ToList();
            syntaxMode = vm.SyntaxHighlightMode;
        }

        var detailWindow = new LogDetailWindow(selectedLog, theme, keywords, syntaxMode);
        detailWindow.Show(); // ShowDialog() değil — bağımsız, bloklamayan pencere
    }
}