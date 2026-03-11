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

        List<string>? keywords = null;
        string syntaxMode = "Auto";
        string theme = "Dark";
        if (DataContext is MainViewModel vm)
        {
            keywords = vm.SearchKeywords.Select(k => k.Value).ToList();
            syntaxMode = vm.SyntaxHighlightMode;
            theme = vm.SelectedTheme;
        }

        // Lazy formatlama: parse sırasında ham verileri saklıyoruz, ilk görüntülemede formatlıyoruz
        string displayMessage = PayloadFormatter.Format(log.Message);

        var doc = SyntaxHighlighter.Highlight(displayMessage, keywords, syntaxMode, theme);
        DetailRichTextBox.Document = doc;

        // Alt panel için de aynı dokümanı oluştur (FlowDocument paylaşılamaz)
        if (BottomDetailRichTextBox != null)
        {
            BottomDetailRichTextBox.Document = SyntaxHighlighter.Highlight(displayMessage, keywords, syntaxMode, theme);
        }

        // Eğer aktif bir metin araması varsa, yeni log için de uygula
        if (DataContext is MainViewModel vm2 && !string.IsNullOrWhiteSpace(vm2.MessageSearchText))
        {
            HighlightSearchInDetail(vm2.MessageSearchText);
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

            DetailRichTextBox.Document = SyntaxHighlighter.Highlight(vm.SelectedLog.Message, keywords, syntaxMode, theme);
            if (BottomDetailRichTextBox != null)
                BottomDetailRichTextBox.Document = SyntaxHighlighter.Highlight(vm.SelectedLog.Message, keywords, syntaxMode, theme);
        }

        if (string.IsNullOrWhiteSpace(searchText))
            return;

        string pattern = searchText.Trim();
        var highlightBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00)); // Altın sarısı
        var highlightForeground = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00)); // Siyah yazı

        bool firstMatch = true;
        HighlightInRichTextBox(DetailRichTextBox, pattern, highlightBrush, highlightForeground, ref firstMatch);

        firstMatch = true;
        if (BottomDetailRichTextBox != null)
            HighlightInRichTextBox(BottomDetailRichTextBox, pattern, highlightBrush, highlightForeground, ref firstMatch);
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
                                var rect = matchStart.GetCharacterRect(LogicalDirection.Forward);
                                if (!rect.IsEmpty)
                                    rtb.ScrollToVerticalOffset(rtb.VerticalOffset + rect.Top - 30);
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
        var dialog = new OpenFileDialog
        {
            Title = "Log Dosyası Seç",
            Filter = "Log Dosyaları|*.txt;*.log;*.svclog;*.xml;*.json;*.out|Tüm Dosyalar|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog() != true) return;

        var files = dialog.FileNames;
        if (DataContext is not MainViewModel vm) return;

        var supportedFiles = files
            .Where(f => LogParserFactory.SupportedExtensions.Contains(
                Path.GetExtension(f).ToLowerInvariant()))
            .ToArray();

        if (supportedFiles.Length == 0)
        {
            vm.StatusMessage = "Desteklenmeyen dosya formatı. (.txt, .log, .svclog, .json, .xml, .out desteklenir)";
            return;
        }

        vm.IsLoading = true;
        vm.StatusMessage = $"{supportedFiles.Length} dosya parse ediliyor...";

        try
        {
            int totalParsed = 0;
            int fileCount = 0;

            foreach (var filePath in supportedFiles)
            {
                fileCount++;
                vm.StatusMessage = $"Dosya parse ediliyor ({fileCount}/{supportedFiles.Length}): {Path.GetFileName(filePath)}";

                var progress = new Progress<int>(p => vm.ParsingProgress = p);
                vm.ParsingProgress = 0;
                var logs = await Task.Run(() => ParseFile(filePath, progress));

                if (logs.Count > 0)
                {
                    vm.AddLogsFromFiles(logs);
                    totalParsed += logs.Count;
                }
            }

            vm.StatusMessage = $"✅ {supportedFiles.Length} dosyadan {totalParsed} log entry parse edildi. " +
                             $"Toplam havuz: {vm.TotalLogCount}.";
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

        var supportedFiles = files
            .Where(f => LogParserFactory.SupportedExtensions.Contains(
                Path.GetExtension(f).ToLowerInvariant()))
            .ToArray();

        if (supportedFiles.Length == 0)
        {
            vm.StatusMessage = "Desteklenmeyen dosya formatı. (.txt, .log, .svclog, .json, .xml, .out desteklenir)";
            e.Handled = true;
            return;
        }

        vm.IsLoading = true;
        int totalParsed = 0;

        try
        {
            for (int i = 0; i < supportedFiles.Length; i++)
            {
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
                var logs = await Task.Run(() => ParseFile(filePath, progress));

                if (logs.Count > 0)
                {
                    vm.AddLogsFromFiles(logs);
                    totalParsed += logs.Count;
                }

                AppLogger.LogInfo($"{fileName}: {logs.Count} log parse edildi.");
            }

            vm.StatusMessage = $"✅ {totalParsed} log yüklendi. Toplam havuz: {vm.TotalLogCount}. 'Analiz Et'e basın.";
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

    private bool _isSyncingScroll = false;

    private void SplitDataGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isSyncingScroll) return;
        if (DataContext is MainViewModel vm && !vm.IsSyncScrollEnabled) return;
        if (e.VerticalChange == 0) return;

        _isSyncingScroll = true;
        try
        {
            var activeGrids = new[] { SplitGrid1, SplitGrid2, SplitGrid3, SplitGrid4 }
                .Where(g => g != null && g.Visibility == Visibility.Visible && g != sender)
                .ToList();

            foreach (var grid in activeGrids)
            {
                var scrollViewer = GetDescendantByType<ScrollViewer>(grid);
                scrollViewer?.ScrollToVerticalOffset(e.VerticalOffset);
            }
        }
        finally
        {
            _isSyncingScroll = false;
        }
    }

    private static T? GetDescendantByType<T>(Visual element) where T : Visual
    {
        if (element == null) return null;
        if (element is T t) return t;

        T? foundElement = null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            Visual visual = (Visual)VisualTreeHelper.GetChild(element, i);
            foundElement = GetDescendantByType<T>(visual);
            if (foundElement != null)
                break;
        }
        return foundElement;
    }
}