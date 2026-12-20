using System.Configuration;
using System.Data;
using System.Windows;
using System.Windows.Threading;
using LogSyncAnalyzer.Core.Utilities;

namespace LogSyncAnalyzer;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    // Anti-spam: aynı hata mesajı üst üste tekrar MessageBox açmasın.
    // Özellikle ItemsControl/DataTemplate içindeki binding hataları her satır için
    // ayrı ayrı tetiklenebiliyor → kullanıcıyı mesaj kutusu seline boğuyordu.
    private string? _lastErrorSignature;
    private DateTime _lastErrorAt = DateTime.MinValue;
    private bool _errorDialogOpen;
    private static readonly TimeSpan ErrorCooldown = TimeSpan.FromSeconds(3);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // GVN1: Tüm Regex çağrıları için varsayılan timeout.
        // Pattern başına ayrı ayrı timeout eklemek yerine AppDomain seviyesinde
        // belirliyoruz; bu sayede parser'ların koduna dokunmadan ReDoS riskini
        // azaltıyoruz.
        AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(2));

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.LogError("DispatcherUnhandledException", e.Exception);

        // GVN5: Kurtarılamayacak hatalar maskelenmesin; uygulama crash olsun.
        if (IsFatal(e.Exception))
        {
            // e.Handled = false bırakıyoruz; process düşsün.
            return;
        }

        // Sessizce handle et (log'a yaz ama MessageBox açma):
        //  - aynı hata kısa süre içinde tekrarlanıyorsa
        //  - şu an zaten bir hata diyaloğu açıksa
        string signature = (e.Exception.GetType().FullName ?? "?") + "|" + e.Exception.Message;
        bool isDuplicate =
            _errorDialogOpen ||
            (signature == _lastErrorSignature && (DateTime.UtcNow - _lastErrorAt) < ErrorCooldown);

        if (!isDuplicate)
        {
            _lastErrorSignature = signature;
            _lastErrorAt = DateTime.UtcNow;
            _errorDialogOpen = true;
            try
            {
                MessageBox.Show(
                    $"Beklenmeyen bir hata oluştu. Uygulama açık kalmaya devam edecek.\n\n" +
                    $"Hata: {e.Exception.Message}\n\n" +
                    $"Detaylar AppLog dosyasına yazıldı.",
                    "LogSync Analyzer — Hata",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _errorDialogOpen = false;
            }
        }

        e.Handled = true;
    }

    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            AppLogger.LogError("AppDomain.UnhandledException", ex);
        }
    }

    private void OnUnobservedTaskException(object? sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.LogError("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    /// <summary>
    /// Kurtarma şansı olmayan hata türleri. Bunları global handler yutmamalı
    /// (yoksa uygulama yarı ölü bir şekilde çalışmaya devam eder).
    /// </summary>
    private static bool IsFatal(Exception ex)
    {
        return ex is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or System.Threading.ThreadAbortException
            or BadImageFormatException;
    }
}

