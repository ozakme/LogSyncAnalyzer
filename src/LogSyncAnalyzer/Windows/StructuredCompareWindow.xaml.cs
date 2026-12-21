using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using LogSyncAnalyzer.Core.Utilities;
using LogSyncAnalyzer.Engine;

namespace LogSyncAnalyzer.Windows
{
    public partial class StructuredCompareWindow : Window
    {
        private readonly StructuredCompareResult _result;
        private readonly List<StructuredDiffRow> _differenceRows;
        private string _leftPayload;
        private string _rightPayload;

        public StructuredCompareWindow(StructuredCompareResult result)
        {
            InitializeComponent();

            _result = result;
            _differenceRows = result.Rows
                .Where(r => r.Status != StructuredDiffStatus.Equal)
                .ToList();

            TxtFilesInfo.Text = $"{result.LeftFileName} ({result.LeftFormat})  ↔  {result.RightFileName} ({result.RightFormat})";
            TxtLeftTitle.Text = result.LeftFileName;
            TxtRightTitle.Text = result.RightFileName;
            LeftColumn.Header = result.LeftFileName;
            RightColumn.Header = result.RightFileName;
            _leftPayload = result.LeftPayload;
            _rightPayload = result.RightPayload;
            RenderPayloads();
            DiffGrid.ItemsSource = _differenceRows;

            TxtFooter.Text = _differenceRows.Count == 0
                ? $"Seçili iki log satırında farklı alan bulunamadı. Aynı alan: {result.EqualCount}."
                : $"Farklı alan: {_differenceRows.Count} — Değişti: {result.ChangedCount}, Sadece sol: {result.OnlyLeftCount}, Sadece sağ: {result.OnlyRightCount}.";
            ApplyFilter();
        }

        private void Compare_Click(object sender, RoutedEventArgs e)
        {
            RenderPayloads();
            ApplyFilter();
            TxtFooter.Text = _differenceRows.Count == 0
                ? "Seçili iki satırın payload alanlarında fark bulunamadı."
                : $"{_differenceRows.Count} farklı alan bulundu. Sarı işaretli kısımlar iki satır arasındaki asıl farklardır.";
        }

        private void PrettifyLeft_Click(object sender, RoutedEventArgs e)
        {
            _leftPayload = PayloadFormatter.Format(_leftPayload);
            RenderPayloads();
        }

        private void PrettifyRight_Click(object sender, RoutedEventArgs e)
        {
            _rightPayload = PayloadFormatter.Format(_rightPayload);
            RenderPayloads();
        }

        private void RenderPayloads()
        {
            var leftTerms = BuildHighlightTerms(isLeft: true);
            var rightTerms = BuildHighlightTerms(isLeft: false);

            RenderHighlightedPayload(LeftPayloadBox, _leftPayload, leftTerms);
            RenderHighlightedPayload(RightPayloadBox, _rightPayload, rightTerms);
        }

        private List<string> BuildHighlightTerms(bool isLeft)
        {
            return _differenceRows
                .Select(r => isLeft ? r.LeftValue : r.RightValue)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Where(v => v.Length >= 3 && !v.StartsWith("<", StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(v => v.Length)
                .ToList();
        }

        private static void RenderHighlightedPayload(RichTextBox box, string text, List<string> highlightTerms)
        {
            var doc = new FlowDocument
            {
                FontFamily = box.FontFamily,
                FontSize = box.FontSize,
                PagePadding = new Thickness(0),
                Foreground = box.Foreground
            };

            var paragraph = new Paragraph { Margin = new Thickness(0), LineHeight = 17 };
            foreach (var rawLine in (text ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
            {
                AddHighlightedRuns(paragraph, rawLine, highlightTerms);
                paragraph.Inlines.Add(new LineBreak());
            }

            doc.Blocks.Add(paragraph);
            box.Document = doc;
        }

        private static void AddHighlightedRuns(Paragraph paragraph, string line, List<string> highlightTerms)
        {
            if (highlightTerms.Count == 0 || string.IsNullOrEmpty(line))
            {
                paragraph.Inlines.Add(new Run(line));
                return;
            }

            int index = 0;
            while (index < line.Length)
            {
                string? matchedTerm = null;
                int matchedIndex = -1;

                foreach (var term in highlightTerms)
                {
                    int found = line.IndexOf(term, index, StringComparison.Ordinal);
                    if (found < 0) continue;

                    if (matchedIndex < 0 || found < matchedIndex || (found == matchedIndex && term.Length > matchedTerm!.Length))
                    {
                        matchedIndex = found;
                        matchedTerm = term;
                    }
                }

                if (matchedTerm == null)
                {
                    paragraph.Inlines.Add(new Run(line[index..]));
                    break;
                }

                if (matchedIndex > index)
                {
                    paragraph.Inlines.Add(new Run(line[index..matchedIndex]));
                }

                paragraph.Inlines.Add(new Run(line.Substring(matchedIndex, matchedTerm.Length))
                {
                    Background = Brushes.Gold,
                    Foreground = Brushes.Black,
                    FontWeight = FontWeights.SemiBold
                });

                index = matchedIndex + matchedTerm.Length;
            }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (DiffGrid == null) return;

            string search = TxtSearch?.Text?.Trim() ?? string.Empty;

            var view = CollectionViewSource.GetDefaultView(DiffGrid.ItemsSource);
            if (view == null) return;

            view.Filter = obj =>
            {
                if (obj is not StructuredDiffRow row) return false;
                if (string.IsNullOrEmpty(search)) return true;

                return row.Path.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || row.LeftValue.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || row.RightValue.Contains(search, StringComparison.OrdinalIgnoreCase);
            };

            view.Refresh();

            int visibleCount = 0;
            foreach (var _ in view) visibleCount++;
            TxtSummary.Text = $"Sadece farklı alanlar gösteriliyor: {visibleCount} / {_differenceRows.Count}";
        }
    }
}
