using System.Windows;
using System.Windows.Controls;
using LogSyncAnalyzer.Core.Enums;

namespace LogSyncAnalyzer.Windows
{
    /// <summary>
    /// Export işlemi başlamadan önce kullanıcıdan kapsam (hangi satırlar),
    /// seviye filtresi (tümü / uyarı+hata / sadece hatalar) ve format (TXT/CSV/XLSX)
    /// seçimi alan diyalog penceresi.
    /// </summary>
    public partial class ExportOptionsWindow : Window
    {
        public ExportScope Scope { get; private set; } = ExportScope.DisplayedAll;
        public ExportLevelFilter LevelFilter { get; private set; } = ExportLevelFilter.All;
        public string Format { get; private set; } = "xlsx";

        private readonly int _selectedCount;
        private readonly int _displayedCount;
        private readonly int _allCount;

        public ExportOptionsWindow(int selectedCount, int displayedCount, int allCount)
        {
            InitializeComponent();

            _selectedCount = selectedCount;
            _displayedCount = displayedCount;
            _allCount = allCount;

            RunSelectedCount.Text = $"  ({selectedCount:N0} satır)";
            RunDisplayedCount.Text = $"  ({displayedCount:N0} satır)";
            RunAllCount.Text = $"  ({allCount:N0} satır)";

            // Seçim yoksa "Sadece seçili" devre dışı kalır ve Displayed öne çıkar.
            if (selectedCount <= 0)
            {
                RbScopeSelected.IsEnabled = false;
                RbScopeDisplayed.IsChecked = true;
            }
            else
            {
                // Kullanıcı explicit seçim yapmışsa ilk açılışta onu öner
                RbScopeSelected.IsChecked = true;
            }

            AttachHandlers();
            UpdateSummary();
        }

        private void AttachHandlers()
        {
            RoutedEventHandler handler = (_, __) => UpdateSummary();

            RbScopeSelected.Checked += handler;
            RbScopeDisplayed.Checked += handler;
            RbScopeAll.Checked += handler;

            RbLevelAll.Checked += handler;
            RbLevelWarnErr.Checked += handler;
            RbLevelErrOnly.Checked += handler;

            RbFmtTxt.Checked += handler;
            RbFmtCsv.Checked += handler;
            RbFmtXlsx.Checked += handler;
        }

        private void UpdateSummary()
        {
            if (!IsInitialized) return;

            int baseCount =
                RbScopeSelected.IsChecked == true ? _selectedCount :
                RbScopeAll.IsChecked == true ? _allCount :
                _displayedCount;

            string scopeText =
                RbScopeSelected.IsChecked == true ? "seçili" :
                RbScopeAll.IsChecked == true ? "tüm yüklenmiş" :
                "ekranda görünen";

            string levelText =
                RbLevelErrOnly.IsChecked == true ? "sadece hatalar (Error/Fatal)" :
                RbLevelWarnErr.IsChecked == true ? "uyarı + hatalar (Warning/Error/Fatal)" :
                "tüm seviyeler";

            string fmt =
                RbFmtTxt.IsChecked == true ? "TXT" :
                RbFmtCsv.IsChecked == true ? "CSV" :
                "XLSX";

            TxtSummary.Text =
                $"{baseCount:N0} {scopeText} satır içinden {levelText} filtresiyle {fmt} olarak dışa aktarılacak.";
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            Scope =
                RbScopeSelected.IsChecked == true ? ExportScope.SelectedRows :
                RbScopeAll.IsChecked == true ? ExportScope.AllLoaded :
                ExportScope.DisplayedAll;

            LevelFilter =
                RbLevelErrOnly.IsChecked == true ? ExportLevelFilter.ErrorsOnly :
                RbLevelWarnErr.IsChecked == true ? ExportLevelFilter.WarningsAndErrors :
                ExportLevelFilter.All;

            Format =
                RbFmtTxt.IsChecked == true ? "txt" :
                RbFmtCsv.IsChecked == true ? "csv" :
                "xlsx";

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
