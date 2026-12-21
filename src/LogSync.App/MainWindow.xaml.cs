using System.Windows;
using LogSync.App.Services;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace LogSync.App;

public partial class MainWindow : Window
{
    private readonly ServiceProvider _services;

    public MainWindow()
    {
        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        services.AddSingleton<SettingsService>();
        services.AddSingleton<LogSession>();
        services.AddSingleton<DesktopService>();
        services.AddSingleton<UiState>();
        _services = services.BuildServiceProvider();
        Resources.Add("services", _services);

        InitializeComponent();
        WebView.BlazorWebViewInitialized += OnWebViewInitialized;
        Closed += (_, _) => _services.Dispose();
    }

    private void OnWebViewInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
        var core = e.WebView.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
#endif
        // Sayfa yalnızca uygulamanın kendi içeriğini gösterir; dışarı giden her gezinme engellenir.
        core.NavigationStarting += (_, args) =>
        {
            if (!args.Uri.StartsWith("https://0.0.0.1/", StringComparison.OrdinalIgnoreCase) &&
                !args.Uri.StartsWith("https://0.0.0.0/", StringComparison.OrdinalIgnoreCase) &&
                !args.Uri.StartsWith("app://", StringComparison.OrdinalIgnoreCase) &&
                !args.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                args.Cancel = true;
            }
        };
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.WebMessageReceived += OnWebMessage;
    }

    /// <summary>index.html'deki sürükle-bırak betiği dosyaları postMessageWithAdditionalObjects ile yollar.</summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? message;
        try
        {
            message = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            return;
        }
        if (message != "logsync:files-dropped" || e.AdditionalObjects is null)
            return;

        var paths = e.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path).ToList();
        if (paths.Count > 0)
            _services.GetRequiredService<DesktopService>().RaiseFilesDropped(paths);
    }
}
