using System.IO;

namespace LogSync.App.Services;

/// <summary>
/// Uygulamanın kendi tanı günlüğü (%LOCALAPPDATA%\LogSync\logs). Log gövdeleri ya da kişisel veri
/// buraya asla yazılmaz; yalnızca dosya adı, sayılar ve hata yığınları.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static readonly TimeSpan Retention = TimeSpan.FromDays(14);

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogSync", "logs");

    static AppLog()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            foreach (var f in System.IO.Directory.EnumerateFiles(Directory, "app-*.log"))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > Retention)
                    File.Delete(f);
            }
        }
        catch
        {
            // Günlük klasörü oluşturulamazsa uygulama yine çalışmalı.
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : message + Environment.NewLine + ex);

    private static void Write(string level, string message)
    {
        try
        {
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{level}] {message}{Environment.NewLine}";
            lock (Gate)
                File.AppendAllText(Path.Combine(Directory, $"app-{DateTime.Now:yyyyMMdd}.log"), line);
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine(message);
        }
    }
}
