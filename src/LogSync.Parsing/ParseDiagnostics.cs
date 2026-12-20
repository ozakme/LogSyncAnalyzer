namespace LogSync.Parsing;

/// <summary>
/// Bir ayrıştırma çalışmasının hata/atlama sayaçları. Mesajlar yalnızca konum ve tür içerir;
/// log içeriğinden (kişisel veri olabilir) parça taşımaz.
/// </summary>
public sealed class ParseDiagnostics
{
    private const int MaxMessages = 50;
    private readonly List<string> _messages = [];

    /// <summary>Okunamayan/bozuk kayıt sayısı (atlanan ya da ham metin olarak üretilen).</summary>
    public int MalformedRecords { get; private set; }

    /// <summary>Hiçbir kayda ait olmayan, atlanan satır/parça sayısı.</summary>
    public int SkippedLines { get; private set; }

    /// <summary>Zaman aşımına uğrayan regex taramaları (kimlik/durum çıkarımı).</summary>
    public int RegexTimeouts { get; private set; }

    public int ErrorCount => MalformedRecords + RegexTimeouts;

    /// <summary>İlk 50 tanılama mesajı.</summary>
    public IReadOnlyList<string> Messages => _messages;

    public void AddMalformed(string message)
    {
        MalformedRecords++;
        AddMessage(message);
    }

    public void AddSkipped(int count = 1) => SkippedLines += count;

    public void AddRegexTimeout()
    {
        RegexTimeouts++;
        if (RegexTimeouts == 1) AddMessage("Regex zaman aşımı (250 ms) — kayıt kısmen tarandı.");
    }

    private void AddMessage(string message)
    {
        if (_messages.Count < MaxMessages) _messages.Add(message);
    }
}
