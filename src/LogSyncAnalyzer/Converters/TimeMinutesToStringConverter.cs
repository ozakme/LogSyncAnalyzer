using System.Globalization;
using System.Windows.Data;

namespace LogSyncAnalyzer.Converters
{
    /// <summary>
    /// Dakika cinsinden değeri (0-1440) "HH:mm" formatına çevirir.
    /// Slider kontrolü için kullanılır.
    /// </summary>
    [ValueConversion(typeof(int), typeof(string))]
    public class TimeMinutesToStringConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int minutes)
            {
                int h = minutes / 60;
                int m = minutes % 60;
                return $"{h:D2}:{m:D2}";
            }
            if (value is double dbl)
            {
                int minutes2 = (int)dbl;
                int h = minutes2 / 60;
                int m = minutes2 % 60;
                return $"{h:D2}:{m:D2}";
            }
            return "00:00";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string str && str.Contains(':'))
            {
                var parts = str.Split(':');
                if (parts.Length == 2
                    && int.TryParse(parts[0], out int h)
                    && int.TryParse(parts[1], out int m))
                {
                    return h * 60 + m;
                }
            }
            return 0;
        }
    }
}
