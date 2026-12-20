using System.Diagnostics;
using System.Text;
using Xunit.Abstractions;

namespace LogSync.Storage.Tests;

/// <summary>
/// Yalnızca LOGSYNC_BENCH ortam değişkeni varsa çalışır (değer = kayıt sayısı, ör. 1000000);
/// LOGSYNC_BENCH_COMPACT=1 → CompactIndex.
/// <c>dotnet test --filter Category=Benchmark --logger "console;verbosity=detailed"</c>
/// </summary>
public sealed class SqliteBenchmark(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Benchmark")]
    public void Insert_and_search_benchmark()
    {
        string? env = Environment.GetEnvironmentVariable("LOGSYNC_BENCH");
        if (string.IsNullOrEmpty(env) || !int.TryParse(env, out int total)) return;

        using var dir = new TempDirectory();
        bool compact = Environment.GetEnvironmentVariable("LOGSYNC_BENCH_COMPACT") == "1";
        using var repo = new SqliteLogRepository(dir.Path, new SqliteLogRepositoryOptions { CompactIndex = compact });
        output.WriteLine($"Mod: {(compact ? "CompactIndex (detail=none)" : "detail=full")}");
        var rnd = new Random(42);
        string[] words = ["müşteri", "sipariş", "ÜRÜN", "adres", "İstanbul", "status", "OK", "hata", "kayıt", "işlem", "payload"];

        var sw = Stopwatch.StartNew();
        const int batchSize = 10_000;
        long chars = 0;
        var batch = new List<(long, string)>(batchSize);
        for (int i = 1; i <= total; i++)
        {
            string body = MakeBody(i, rnd, words);
            chars += body.Length;
            batch.Add((i, body));
            if (batch.Count == batchSize)
            {
                repo.AddBodies(batch);
                batch.Clear();
            }
        }
        if (batch.Count > 0) repo.AddBodies(batch);
        sw.Stop();
        output.WriteLine($"Ekleme: {total:N0} kayıt, ort. {chars / total} karakter, {sw.Elapsed.TotalSeconds:F1} sn ({total / sw.Elapsed.TotalSeconds:N0} kayıt/sn)");

        long size = new FileInfo(repo.DatabasePath).Length;
        long wal = File.Exists(repo.DatabasePath + "-wal") ? new FileInfo(repo.DatabasePath + "-wal").Length : 0;
        output.WriteLine($"DB boyutu: {size / 1048576.0:F0} MB (+ WAL {wal / 1048576.0:F0} MB); ham metin ≈ {chars / 1048576.0:F0} MB");

        sw.Restart();
        for (int i = 0; i < 1000; i++) _ = repo.GetBody(rnd.Next(1, total + 1));
        output.WriteLine($"GetBody: 1000 rastgele okuma {sw.Elapsed.TotalMilliseconds:F0} ms");

        string[] queries =
        [
            $"TX-{total / 2:D8}", "CUST-0012345", "istanbul", "nadir-yok-kelime", "<Status>ERR",
            "SİPARİŞ", $"{total - 7:D8}", "payload müşteri", "ok\"", "zz",
        ];
        foreach (string q in queries)
        {
            sw.Restart();
            int hits = repo.FindIdsContaining(q).Count;
            output.WriteLine($"Arama '{q}': {hits:N0} sonuç, {sw.Elapsed.TotalMilliseconds:F0} ms");
        }
    }

    private static string MakeBody(int i, Random rnd, string[] words)
    {
        var sb = new StringBuilder(1100);
        sb.Append("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Header><a:MessageID>urn:uuid:")
          .Append(Guid.NewGuid()).Append("</a:MessageID></s:Header><s:Body><InquireCustomerRequest><TransactionId>TX-")
          .Append(i.ToString("D8")).Append("</TransactionId><CustomerNo>CUST-").Append(rnd.Next(0, 10_000_000).ToString("D7"))
          .Append("</CustomerNo><Status>").Append(rnd.Next(100) < 3 ? "ERR" : "OK").Append("</Status><Note>");
        while (sb.Length < 1000)
        {
            sb.Append(words[rnd.Next(words.Length)]).Append(' ').Append(rnd.Next(1000)).Append(' ');
        }
        sb.Append("</Note></InquireCustomerRequest></s:Body></s:Envelope>");
        return sb.ToString();
    }
}
