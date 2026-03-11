namespace LogSyncAnalyzer.Core.Enums
{
    public enum LogSource
    {
        Unknown = 0,
        FileMobileConsole = 1,      // iOS/Android console logları
        FileBackendSvcLog = 2,      // Backend .svclog dosya logları
        FileApiTestLog = 3,         // API Test logları (REQ/RES txt/log dosyaları)
        FileJsonLog = 4,            // JSON formatındaki loglar
        FileLogcat = 5              // Android logcat
    }
}
