using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using LogSyncAnalyzer.Core.Enums;

namespace LogSyncAnalyzer.Converters
{
    /// <summary>
    /// LogLevel ve LogType'a göre DataGrid satır arka plan rengini belirler.
    /// Error → Kırmızı, Warning → Turuncu, Request → Mavi, Response → Yeşil
    /// </summary>
    public class LogRowColorConverter : IMultiValueConverter
    {
        // Statik fırçalar — her satır için yeni nesne oluşturmayı önler
        private static readonly SolidColorBrush ErrorBrush = new(Color.FromRgb(0x2D, 0x12, 0x15));
        private static readonly SolidColorBrush WarningBrush = new(Color.FromRgb(0x2D, 0x24, 0x15));
        private static readonly SolidColorBrush RequestBrush = new(Color.FromRgb(0x0D, 0x1A, 0x2D));
        private static readonly SolidColorBrush ResponseBrush = new(Color.FromRgb(0x0D, 0x2D, 0x1A));
        private static readonly SolidColorBrush TransparentBrush = Brushes.Transparent;

        static LogRowColorConverter()
        {
            ErrorBrush.Freeze();
            WarningBrush.Freeze();
            RequestBrush.Freeze();
            ResponseBrush.Freeze();
        }

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length >= 2 && values[0] is LogLevel level && values[1] is LogType type)
            {
                // Önce seviye bazlı renklendirme (Error/Warning önceliklidir)
                if (level == LogLevel.Error || level == LogLevel.Fatal) return ErrorBrush;
                if (level == LogLevel.Warning) return WarningBrush;

                // Sonra tip bazlı renklendirme
                if (type == LogType.Request) return RequestBrush;
                if (type == LogType.Response) return ResponseBrush;
            }

            return TransparentBrush;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// LogLevel'a göre seviye etiketinin metin rengini belirler.
    /// </summary>
    public class LogLevelColorConverter : IValueConverter
    {
        private static readonly SolidColorBrush ErrorColor = new(Color.FromRgb(0xF8, 0x51, 0x49));
        private static readonly SolidColorBrush WarningColor = new(Color.FromRgb(0xD2, 0x99, 0x22));
        private static readonly SolidColorBrush InfoColor = new(Color.FromRgb(0x58, 0xA6, 0xFF));
        private static readonly SolidColorBrush DebugColor = new(Color.FromRgb(0x8B, 0x94, 0x9E));
        private static readonly SolidColorBrush FatalColor = new(Color.FromRgb(0xFF, 0x40, 0x40));

        static LogLevelColorConverter()
        {
            ErrorColor.Freeze();
            WarningColor.Freeze();
            InfoColor.Freeze();
            DebugColor.Freeze();
            FatalColor.Freeze();
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is LogLevel level)
            {
                return level switch
                {
                    LogLevel.Fatal => FatalColor,
                    LogLevel.Error => ErrorColor,
                    LogLevel.Warning => WarningColor,
                    LogLevel.Info => InfoColor,
                    LogLevel.Debug => DebugColor,
                    _ => DebugColor
                };
            }
            return DebugColor;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// LogSource enum değerini Türkçe okunabilir metne dönüştürür.
    /// </summary>
    public class LogSourceDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is LogSource source)
            {
                return source switch
                {
                    LogSource.FileMobileConsole => "📱 Mobil",
                    LogSource.FileBackendSvcLog => "🖥️ SvcLog",
                    LogSource.FileApiTestLog => "🔗 API",
                    LogSource.FileJsonLog => "📋 JSON",
                    LogSource.FileLogcat => "🤖 Logcat",
                    _ => "❓ Bilinmiyor"
                };
            }
            return "❓";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// LogType enum değerini kısa etikete dönüştürür.
    /// </summary>
    public class LogTypeDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is LogType type)
            {
                return type switch
                {
                    LogType.Request => "REQ →",
                    LogType.Response => "← RES",
                    LogType.Standard => "LOG",
                    _ => "—"
                };
            }
            return "—";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// Endpoint sütunundaki query parametrelerini (?) atarak sadeleştirilmiş URL/Path döndürür.
    /// </summary>
    public class EndpointCleanerConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string endpoint && !string.IsNullOrWhiteSpace(endpoint))
            {
                int queryIndex = endpoint.IndexOf('?');
                if (queryIndex > 0)
                {
                    // Query param öncesi kısmı al
                    return endpoint.Substring(0, queryIndex);
                }
            }
            return value ?? string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
