namespace LogSyncAnalyzer.Core.Enums
{
    /// <summary>
    /// Logun bir istek (Request) mi, sunucu cevabı (Response) mı,
    /// yoksa standart bir log satırı mı olduğunu belirtir.
    /// </summary>
    public enum LogType
    {
        Standard,
        Request,   // REQ — İstemciden giden istek
        Response   // RES — Sunucudan dönen cevap
    }
}
