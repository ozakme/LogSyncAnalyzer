using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using LogSyncAnalyzer.Core.Models;
using LogSyncAnalyzer.Engine;

namespace LogSyncAnalyzer.Windows
{
    /// <summary>
    /// İki veya daha fazla dosyanın diff + metrik karşılaştırmasını gösterir.
    /// Split modu açıkken her dosya için ayrı "Çağrı" (ve Endpoint tabında "Hata")
    /// sütunu üretilir; kapalıyken tek bir özet sütunu (ör. "file1:3 | file2:5") görünür.
    /// </summary>
    public partial class CompareWindow : Window
    {
        private readonly CompareResult _result;

        // Runtime'da eklenen sütunları saklıyoruz ki mod değişince sadece bunları
        // sıfırlayıp yeniden inşa edebilelim; XAML'deki statik sütunlara dokunmuyoruz.
        private readonly List<DataGridColumn> _diffDynamicColumns = new();
        private readonly List<DataGridColumn> _endpointDynamicColumns = new();

        public CompareWindow(Dictionary<string, List<LogEntry>> perFileLogs, string theme)
        {
            InitializeComponent();

            _result = CompareEngine.Compare(perFileLogs);

            TxtFilesInfo.Text = "Karsilastirilan dosyalar: " + string.Join(", ",
                perFileLogs.Select(kv => $"{kv.Key} ({kv.Value.Count})"));

            DiffGrid.ItemsSource = _result.DiffRows;
            FileMetricItems.ItemsSource = _result.FileMetrics;
            EndpointGrid.ItemsSource = _result.EndpointBreakdown;

            BuildDynamicColumns();
            ApplyDiffFilter();

            int common = _result.DiffRows.Count(r => r.Status == DiffStatus.Common);
            int partial = _result.DiffRows.Count(r => r.Status == DiffStatus.Partial);
            int onlyIn = _result.DiffRows.Count(r => r.Status == DiffStatus.OnlyIn);
            TxtFooter.Text = $"Toplam {_result.DiffRows.Count} benzersiz satır — ✔ {common} ortak, ◐ {partial} kısmi, ⚠ {onlyIn} tek dosyada.";
        }

        /// <summary>
        /// Split toggle'ı değiştikçe hem Diff hem de Endpoint grid'lerinin per-file
        /// sütunlarını yeniden kurar.
        /// </summary>
        private void BuildDynamicColumns()
        {
            ClearDynamicColumns();

            bool split = ChkSplitMode?.IsChecked == true;

            // Diff grid: "Endpoint" sütunundan sonra, "Özet" sütunundan önce ekleriz.
            // XAML'de sütun sıralaması: Durum(0), Tip(1), HTTP(2), Endpoint(3), Özet(4)
            int diffInsertIndex = 4;

            if (split)
            {
                foreach (var file in _result.FileNames)
                {
                    var col = new DataGridTextColumn
                    {
                        Header = file,
                        Binding = new Binding($"CountPerFile[{file}]"),
                        Width = new DataGridLength(80)
                    };
                    var style = new Style(typeof(TextBlock));
                    style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                    style.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                        new DynamicResourceExtension("TextPrimaryBrush")));
                    col.ElementStyle = style;
                    DiffGrid.Columns.Insert(diffInsertIndex++, col);
                    _diffDynamicColumns.Add(col);
                }
            }
            else
            {
                var summaryCol = new DataGridTextColumn
                {
                    Header = "Dosya Başına Sayılar",
                    Binding = new Binding("CountSummary"),
                    Width = new DataGridLength(240)
                };
                DiffGrid.Columns.Insert(diffInsertIndex, summaryCol);
                _diffDynamicColumns.Add(summaryCol);
            }

            // Endpoint grid: "Endpoint" sütunundan sonra ekle (sonuna). XAML'de sadece
            // Endpoint(0) var, sonrası boş — append yeterli.
            if (split)
            {
                foreach (var file in _result.FileNames)
                {
                    var callCol = new DataGridTextColumn
                    {
                        Header = file + " (Çağrı)",
                        Binding = new Binding($"CountPerFile[{file}]"),
                        Width = new DataGridLength(110)
                    };
                    var callStyle = new Style(typeof(TextBlock));
                    callStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                    callCol.ElementStyle = callStyle;
                    EndpointGrid.Columns.Add(callCol);
                    _endpointDynamicColumns.Add(callCol);

                    var errCol = new DataGridTextColumn
                    {
                        Header = file + " (Hata)",
                        Binding = new Binding($"ErrorPerFile[{file}]"),
                        Width = new DataGridLength(110)
                    };
                    var errStyle = new Style(typeof(TextBlock));
                    errStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                    errStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                        new DynamicResourceExtension("AccentRedBrush")));
                    errStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                    errCol.ElementStyle = errStyle;
                    EndpointGrid.Columns.Add(errCol);
                    _endpointDynamicColumns.Add(errCol);
                }
            }
            else
            {
                var callCol = new DataGridTextColumn
                {
                    Header = "İstek Sayıları (dosya başına)",
                    Binding = new Binding("CountSummary"),
                    Width = new DataGridLength(280)
                };
                EndpointGrid.Columns.Add(callCol);
                _endpointDynamicColumns.Add(callCol);

                var errCol = new DataGridTextColumn
                {
                    Header = "Hata Sayıları",
                    Binding = new Binding("ErrorSummary"),
                    Width = new DataGridLength(240)
                };
                var errStyle = new Style(typeof(TextBlock));
                errStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                    new DynamicResourceExtension("AccentRedBrush")));
                errCol.ElementStyle = errStyle;
                EndpointGrid.Columns.Add(errCol);
                _endpointDynamicColumns.Add(errCol);
            }
        }

        private void ClearDynamicColumns()
        {
            foreach (var c in _diffDynamicColumns)
                DiffGrid.Columns.Remove(c);
            _diffDynamicColumns.Clear();

            foreach (var c in _endpointDynamicColumns)
                EndpointGrid.Columns.Remove(c);
            _endpointDynamicColumns.Clear();
        }

        private void SplitMode_Changed(object sender, RoutedEventArgs e)
        {
            // IsInitialized kontrolü olmadan ilk XAML yüklemesinde null ref atabilir.
            if (!IsLoaded) return;
            BuildDynamicColumns();
        }

        private void DiffFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyDiffFilter();
        }

        private void ApplyDiffFilter()
        {
            if (DiffGrid == null) return;

            bool showCommon = ChkShowCommon?.IsChecked == true;
            bool showPartial = ChkShowPartial?.IsChecked == true;
            bool showOnlyIn = ChkShowOnlyIn?.IsChecked == true;

            var view = CollectionViewSource.GetDefaultView(DiffGrid.ItemsSource);
            if (view == null) return;

            view.Filter = obj =>
            {
                if (obj is not DiffRow row) return false;
                return row.Status switch
                {
                    DiffStatus.Common => showCommon,
                    DiffStatus.Partial => showPartial,
                    DiffStatus.OnlyIn => showOnlyIn,
                    _ => true
                };
            };

            view.Refresh();

            int visibleCount = 0;
            foreach (var _ in view) visibleCount++;
            TxtDiffSummary.Text = $"Gösterilen: {visibleCount} / {_result.DiffRows.Count}";
        }
    }
}
