using Microsoft.Data.Sqlite;

namespace LogSync.Storage.Tests;

public sealed class SqliteLogRepositoryFullIndexTests : SqliteLogRepositoryTests
{
    protected override bool Compact => false;
}

public sealed class SqliteLogRepositoryCompactIndexTests : SqliteLogRepositoryTests
{
    protected override bool Compact => true;
}

public abstract class SqliteLogRepositoryTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    protected abstract bool Compact { get; }

    public void Dispose() => _dir.Dispose();

    private SqliteLogRepository NewRepo(int batch = 10_000) =>
        new(_dir.Path, new SqliteLogRepositoryOptions { CommitBatchSize = batch, CompactIndex = Compact });

    [Fact]
    public void Bundled_sqlite_supports_fts5_trigram()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "CREATE VIRTUAL TABLE t USING fts5(x, tokenize='trigram case_sensitive 0');" +
            "INSERT INTO t VALUES('Merhaba DÜNYA');" +
            "SELECT count(*) FROM t WHERE t MATCH '\"dünya\"';";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
    }

    [Fact]
    public void Creates_session_file_in_directory()
    {
        using var repo = NewRepo();
        Assert.True(File.Exists(repo.DatabasePath));
        Assert.Equal(_dir.Path, Path.GetDirectoryName(repo.DatabasePath));
        Assert.True(Guid.TryParseExact(Path.GetFileNameWithoutExtension(repo.DatabasePath), "N", out _));
    }

    [Fact]
    public void Add_and_get_bodies()
    {
        using var repo = NewRepo(batch: 2);
        repo.AddBodies([(1, "birinci gövde"), (2, "<x>ikinci</x>"), (3, ""), (4, "dördüncü")]);

        Assert.Equal("birinci gövde", repo.GetBody(1));
        Assert.Equal("<x>ikinci</x>", repo.GetBody(2));
        Assert.Equal(string.Empty, repo.GetBody(3));
        Assert.Equal("dördüncü", repo.GetBody(4));
        Assert.Equal(string.Empty, repo.GetBody(999));
        Assert.Equal(4, repo.Count);
    }

    [Fact]
    public void Adding_same_id_replaces_body_and_index()
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "eski metin alpha")]);
        repo.AddBodies([(1, "yeni metin beta")]);

        Assert.Equal("yeni metin beta", repo.GetBody(1));
        Assert.Empty(repo.FindIdsContaining("alpha"));
        Assert.Equal([1L], repo.FindIdsContaining("beta"));
    }

    [Fact]
    public void Substring_search_with_three_or_more_chars_uses_index()
    {
        using var repo = NewRepo();
        repo.AddBodies([
            (1, "<Customer><Id>ABC-12345</Id></Customer>"),
            (2, "{\"orderId\":\"XYZ-999\"}"),
            (3, "plain text without match, tomorrow"),
        ]);

        Assert.Equal([1L], repo.FindIdsContaining("C-123"));
        Assert.Equal([2L], repo.FindIdsContaining("orderid"));
        Assert.Equal([1L, 3L], repo.FindIdsContaining("tom").Order());
        Assert.Empty(repo.FindIdsContaining("not-present"));
    }

    [Fact]
    public void Short_search_scans_bodies()
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "a=1"), (2, "B=2"), (3, "xyz"), (4, "ŞEHİR")]);

        Assert.Equal([1L], repo.FindIdsContaining("=1"));
        Assert.Equal([2L], repo.FindIdsContaining("b"));
        Assert.Equal([4L], repo.FindIdsContaining("ş"));
        Assert.Equal([4L], repo.FindIdsContaining("hi"));
        Assert.Empty(repo.FindIdsContaining(""));
    }

    [Theory]
    [InlineData("istanbul")]
    [InlineData("ISTANBUL")]
    [InlineData("İSTANBUL")]
    [InlineData("ıstanbul")]
    [InlineData("İstanbul")]
    public void Turkish_dotted_and_dotless_i_are_equivalent(string query)
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "Şehir: İSTANBUL"), (2, "city=Istanbul"), (3, "ıstanbul küçük"), (4, "ankara")]);

        Assert.Equal([1L, 2L, 3L], repo.FindIdsContaining(query).Order());
    }

    [Theory]
    [InlineData("ŞÇĞÜÖ", "şçğüö")]
    [InlineData("çağrı", "ÇAĞRI")]
    [InlineData("Iİ", "ii")]
    public void Turkish_letters_case_insensitive(string stored, string query)
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, $"önce {stored} sonra"), (2, "alakasız")]);
        Assert.Equal([1L], repo.FindIdsContaining(query));
    }

    [Fact]
    public void Diacritics_are_not_ignored()
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "şaşkın")]);
        Assert.Empty(repo.FindIdsContaining("saskin"));
    }

    [Theory]
    [InlineData("say \"hi\"")]
    [InlineData("a*b")]
    [InlineData("it's")]
    [InlineData("-flag")]
    [InlineData("x OR y")]
    [InlineData("NEAR(a b)")]
    [InlineData("key: value")]
    [InlineData("\"")]
    [InlineData("'; DROP TABLE bodies; --")]
    [InlineData("^start")]
    [InlineData("(a) AND NOT b")]
    public void Special_characters_are_searched_literally(string needle)
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, $"prefix {needle} suffix"), (2, "x y a b key value hi flag start it s")]);

        Assert.Equal([1L], repo.FindIdsContaining(needle));
        Assert.Equal("x y a b key value hi flag start it s", repo.GetBody(2));
    }

    [Fact]
    public void Remove_deletes_body_and_index_entries()
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "silinecek kayıt"), (2, "kalacak kayıt")]);

        repo.Remove([1, 42]);

        Assert.Equal(string.Empty, repo.GetBody(1));
        Assert.Equal([2L], repo.FindIdsContaining("kayıt"));
        Assert.Equal([2L], repo.FindIdsContaining("t"));
        Assert.Equal(1, repo.Count);
    }

    [Fact]
    public void Clear_removes_everything_and_repository_stays_usable()
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "bir"), (2, "iki")]);

        repo.Clear();

        Assert.Equal(0, repo.Count);
        Assert.Empty(repo.FindIdsContaining("bir"));
        repo.AddBodies([(1, "yeniden bir")]);
        Assert.Equal([1L], repo.FindIdsContaining("bir"));
    }

    [Fact]
    public void Dispose_deletes_database_and_wal_files()
    {
        var repo = NewRepo();
        repo.AddBodies(Enumerable.Range(1, 500).Select(i => ((long)i, $"gövde {i}")).ToList());
        _ = repo.GetBody(1);
        _ = repo.FindIdsContaining("gövde");
        string path = repo.DatabasePath;
        Assert.True(File.Exists(path));

        repo.Dispose();
        repo.Dispose();

        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + "-wal"));
        Assert.False(File.Exists(path + "-shm"));
        Assert.Empty(Directory.EnumerateFiles(_dir.Path));
        Assert.Throws<ObjectDisposedException>(() => repo.GetBody(1));
    }

    [Fact]
    public void Cleanup_stale_sessions_deletes_only_old_session_files()
    {
        string old = _dir.File(Guid.NewGuid().ToString("N") + ".db");
        string oldWal = old + "-wal";
        string fresh = _dir.File(Guid.NewGuid().ToString("N") + ".db");
        string foreign = _dir.File("notes.db");
        foreach (var f in new[] { old, oldWal, fresh, foreign }) File.WriteAllText(f, "x");
        var past = DateTime.UtcNow.AddDays(-2);
        File.SetLastWriteTimeUtc(old, past);
        File.SetLastWriteTimeUtc(oldWal, past);
        File.SetLastWriteTimeUtc(foreign, past);

        int deleted = SqliteLogRepository.CleanupStaleSessions(TimeSpan.FromHours(24), _dir.Path);

        Assert.Equal(2, deleted);
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(oldWal));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public void Cleanup_skips_files_of_open_sessions()
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "açık oturum")]);
        File.SetLastWriteTimeUtc(repo.DatabasePath, DateTime.UtcNow.AddDays(-3));

        SqliteLogRepository.CleanupStaleSessions(TimeSpan.FromHours(24), _dir.Path);

        Assert.True(File.Exists(repo.DatabasePath));
        Assert.Equal("açık oturum", repo.GetBody(1));
    }

    [Fact]
    public void Cleanup_of_missing_directory_returns_zero()
    {
        Assert.Equal(0, SqliteLogRepository.CleanupStaleSessions(TimeSpan.Zero, _dir.File("yok")));
    }

    [Fact]
    public async Task Concurrent_reads_during_bulk_write()
    {
        using var repo = NewRepo(batch: 500);
        repo.AddBodies([(0, "ilk kayıt")]);


        var writer = Task.Run(() =>
        {
            for (int b = 0; b < 20; b++)
            {
                var batch = Enumerable.Range(b * 1000 + 1, 1000).Select(i => ((long)i, $"kayıt {i} veri")).ToList();
                repo.AddBodies(batch);
            }
        });

        var readers = Enumerable.Range(0, 4).Select(r => Task.Run(() =>
        {
            int reads = 0;
            while (!writer.IsCompleted)
            {
                Assert.Equal("ilk kayıt", repo.GetBody(0));
                _ = repo.FindIdsContaining("veri");
                reads++;
            }
            return reads;
        })).ToArray();

        await writer;
        int[] counts = await Task.WhenAll(readers);

        Assert.All(counts, c => Assert.True(c > 0));
        Assert.Equal(20_001, repo.Count);
        Assert.Equal(20_000, repo.FindIdsContaining("veri").Count);
        Assert.Equal("kayıt 20000 veri", repo.GetBody(20_000));
    }

    [Fact]
    public void Long_queries_and_non_bmp_characters()
    {
        using var repo = NewRepo();
        string longNeedle = string.Concat(Enumerable.Range(0, 200).Select(i => (char)('a' + i % 26)));
        repo.AddBodies([(1, "x" + longNeedle + "y"), (2, "emoji 😀😀 burada"), (3, "😀 tek"), (4, longNeedle[..150])]);

        Assert.Equal([1L], repo.FindIdsContaining(longNeedle));
        Assert.Equal([2L], repo.FindIdsContaining("😀😀"));
        Assert.Equal([2L, 3L], repo.FindIdsContaining("😀").Order());
    }

    [Fact]
    public void Repeated_trigrams_in_query_are_verified()
    {
        using var repo = NewRepo();
        repo.AddBodies([(1, "abcabc"), (2, "abc xyz bca cab")]);
        Assert.Equal([1L], repo.FindIdsContaining("abcabc"));
    }

    [Fact]
    public void Search_honours_cancellation()
    {
        using var repo = NewRepo();
        repo.AddBodies(Enumerable.Range(1, 2000).Select(i => ((long)i, "abc " + i)).ToList());

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => repo.FindIdsContaining("abc", cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => repo.FindIdsContaining("a", cts.Token));
    }
}
