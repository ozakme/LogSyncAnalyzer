using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using LogSyncAnalyzer.Converters;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer.Windows
{
    /// <summary>
    /// Bağımsız log detay penceresi.
    /// Birden fazla logu ayrı pencerelerde açarak yan yana karşılaştırma yapılabilir.
    /// </summary>
    public partial class LogDetailWindow : Window
    {
        private readonly LogEntry _logEntry;
        private readonly string _theme;
        private readonly List<string> _keywords;
        private readonly string _syntaxMode;

        private DispatcherTimer? _searchTimer;

        public LogDetailWindow(LogEntry logEntry, string theme = "Dark", List<string>? keywords = null, string syntaxMode = "Auto")
        {
            InitializeComponent();
            Topmost = true; // İlk açıldığında ve sonrasında hep üstte (ekranda) kalsın diye
            _logEntry = logEntry;
            _theme = theme;
            _keywords = keywords ?? new List<string>();
            _syntaxMode = syntaxMode;

            PopulateHeader();
            PopulateContent();
        }

        private void PopulateHeader()
        {
            Title = $"Log Detay — {_logEntry.SourceFileName}";

            TxtTimestamp.Text = _logEntry.Timestamp.ToString("dd.MM.yyyy HH:mm:ss.fff");

            TxtLevel.Text = _logEntry.Level.ToString();
            TxtLevel.Foreground = _logEntry.Level switch
            {
                Core.Enums.LogLevel.Error => new SolidColorBrush(Color.FromRgb(0xE6, 0x39, 0x46)),
                Core.Enums.LogLevel.Fatal => new SolidColorBrush(Color.FromRgb(0xD1, 0x11, 0x49)),
                Core.Enums.LogLevel.Warning => new SolidColorBrush(Color.FromRgb(0xF4, 0xA2, 0x61)),
                Core.Enums.LogLevel.Debug => new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E)),
                _ => new SolidColorBrush(Color.FromRgb(0x58, 0xA6, 0xFF))
            };

            TxtSource.Text = $"{_logEntry.SourceFileName} • {_logEntry.Source}";

            TxtEndpoint.Text = _logEntry.EndpointOrTag ?? string.Empty;
        }

        private void PopulateContent()
        {
            string displayMessage = PayloadFormatter.Format(_logEntry.Message);
            var doc = SyntaxHighlighter.Highlight(displayMessage, _keywords, _syntaxMode, _theme);
            DetailRichTextBox.Document = doc;
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_logEntry.Message);
                // Title'ı geçici olarak değiştirerek feedback ver
                string originalTitle = Title;
                Title = "✅ Kopyalandı!";
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                timer.Tick += (s, _) => { Title = originalTitle; timer.Stop(); };
                timer.Start();
            }
            catch
            {
                Title = "❌ Kopyalama başarısız";
            }
        }

        private void TxtSearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_searchTimer == null)
            {
                _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _searchTimer.Tick += (s, _) =>
                {
                    _searchTimer.Stop();
                    HighlightSearchText();
                };
            }
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        private void HighlightSearchText()
        {
            // İçeriği yeniden oluştur (önceki aramayı temizle)
            PopulateContent();

            string searchText = TxtSearch.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(searchText))
                return;

            var highlightBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00)); // Altın sarısı
            var highlightForeground = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00)); // Siyah yazı
            bool firstMatch = true;

            TextPointer position = DetailRichTextBox.Document.ContentStart;

            while (position != null && position.CompareTo(DetailRichTextBox.Document.ContentEnd) < 0)
            {
                if (position.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                {
                    string textRun = position.GetTextInRun(LogicalDirection.Forward);
                    int matchIndex = textRun.IndexOf(searchText, StringComparison.OrdinalIgnoreCase);

                    if (matchIndex >= 0)
                    {
                        var matchStart = position.GetPositionAtOffset(matchIndex);
                        var matchEnd = matchStart?.GetPositionAtOffset(searchText.Length);

                        if (matchStart != null && matchEnd != null)
                        {
                            var range = new TextRange(matchStart, matchEnd);
                            range.ApplyPropertyValue(System.Windows.Documents.TextElement.BackgroundProperty, highlightBrush);
                            range.ApplyPropertyValue(System.Windows.Documents.TextElement.ForegroundProperty, highlightForeground);

                            if (firstMatch)
                            {
                                try
                                {
                                    var rect = matchStart.GetCharacterRect(LogicalDirection.Forward);
                                    if (!rect.IsEmpty)
                                        DetailRichTextBox.ScrollToVerticalOffset(DetailRichTextBox.VerticalOffset + rect.Top - 30);
                                }
                                catch { }
                                firstMatch = false;
                            }

                            position = matchEnd;
                            continue;
                        }
                    }
                }

                position = position.GetNextContextPosition(LogicalDirection.Forward);
            }
        }
    }
}
