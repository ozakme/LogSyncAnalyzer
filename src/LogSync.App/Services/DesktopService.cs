using System.Windows;
using Microsoft.Win32;

namespace LogSync.App.Services;

/// <summary>WPF'e özgü işler (dosya diyalogları, pano) Razor bileşenlerinden buradan çağrılır.</summary>
public sealed class DesktopService
{
    public const string LogFileFilter =
        "Log dosyaları|*.txt;*.log;*.svclog;*.xml;*.json;*.out|Tüm dosyalar|*.*";

    /// <summary>MainWindow, WebView2 içine bırakılan dosyaların yollarını buradan iletir.</summary>
    public event Action<IReadOnlyList<string>>? FilesDropped;

    public void RaiseFilesDropped(IReadOnlyList<string> paths) => FilesDropped?.Invoke(paths);

    public Task<string[]> PickLogFilesAsync() => OnUi(() =>
    {
        var dialog = new OpenFileDialog { Title = "Log dosyası seç", Filter = LogFileFilter, Multiselect = true };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileNames : [];
    });

    public Task<string?> PickSavePathAsync(string defaultName, string filter) => OnUi(() =>
    {
        var dialog = new SaveFileDialog { FileName = defaultName, Filter = filter, AddExtension = true };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    });

    public Task CopyToClipboardAsync(string text) => OnUi(() =>
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            // Pano başka bir uygulama tarafından kilitliyse bir kez daha dene.
            AppLog.Warn("Panoya kopyalanamadı: " + ex.Message);
            Thread.Sleep(50);
            Clipboard.SetText(text);
        }
        return true;
    });

    public Task ShowInExplorerAsync(string path) => OnUi(() =>
    {
        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        return true;
    });

    private static Task<T> OnUi<T>(Func<T> action) =>
        Application.Current.Dispatcher.InvokeAsync(action).Task;
}
