using System;
using System.IO;

namespace LogSyncAnalyzer.Core.Utilities
{
    /// <summary>
    /// LogSyncAnalyzer uygulamasının kendi hatalarını, uyarılarını ve 
    /// çalışma bilgilerini kaydettiği basit bir loglama sınıfıdır.
    /// Loglar %APPDATA%\LogSyncAnalyzer\Logs altına günlük kaydedilir.
    /// </summary>
    public static class AppLogger
    {
        private static readonly string LogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LogSyncAnalyzer", "Logs");

        private static string LogFilePath => Path.Combine(LogDirectory, $"AppLog_{DateTime.Now:yyyyMMdd}.txt");

        static AppLogger()
        {
            try
            {
                if (!Directory.Exists(LogDirectory))
                {
                    Directory.CreateDirectory(LogDirectory);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AppLogger Init Error: {ex.Message}");
            }
        }

        public static void LogInfo(string message) => Log("INFO", message);
        
        public static void LogWarning(string message) => Log("WARN", message);
        
        public static void LogError(string message, Exception? ex = null)
        {
            string fullMessage = message;
            if (ex != null)
            {
                fullMessage += $"{Environment.NewLine}Exception: {ex.Message}{Environment.NewLine}StackTrace: {ex.StackTrace}";
            }
            Log("ERROR", fullMessage);
        }

        // GVN2: File.AppendAllText thread-safe değil. Birden fazla thread'in
        // aynı anda yazmasını engellemek için kilit kullanıyoruz.
        private static readonly object _writeLock = new();

        private static void Log(string level, string message)
        {
            try
            {
                string logLine = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
                lock (_writeLock)
                {
                    File.AppendAllText(LogFilePath, logLine);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AppLogger Log Write Error: {ex.Message} - Original message: {message}");
            }
        }
    }
}
