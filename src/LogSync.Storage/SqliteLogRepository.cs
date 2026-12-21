using System.Collections.Concurrent;
using LogSync.Core.Abstractions;
using Microsoft.Data.Sqlite;

namespace LogSync.Storage;

/// <summary>
/// Kayıt gövdelerini oturuma özel, geçici bir SQLite dosyasında tutar.
/// <para>
/// Dosya: <c>%LOCALAPPDATA%\LogSync\sessions\{guid}.db</c>. Dispose'da dosya (+ -wal/-shm) silinir.
/// Ağ bağlantısı yok, SQLite eklentisi yüklenmez (yalnızca paketle gelen e_sqlite3 kullanılır).
/// </para>
/// <para>
/// İş parçacığı modeli: tek yazıcı bağlantısı (<c>_writeGate</c> kilidi altında) + okuyucu bağlantı havuzu.
/// WAL kipinde okuyucular yazıcıyı beklemez; UI detay görünümü toplu ekleme sürerken gövde okuyabilir.
/// Okuyucu yalnızca commit edilmiş partileri görür.
/// </para>
/// <para>
/// Arama: gövdeler <see cref="TextFold"/> ile katlanıp FTS5 trigram (case_sensitive 0) indeksine yazılır;
/// indeks içeriksizdir (contentless), metnin kendisi yalnızca <c>bodies</c> tablosunda durur.
/// </para>
/// </summary>
public sealed class SqliteLogRepository : ILogRepository
{
    /// <summary>Trigram indeksin kullanıldığı en kısa sorgu uzunluğu (Unicode kod noktası); daha kısası tam tarama yapar.</summary>
    public const int MinIndexedQueryLength = 3;

    private const int SqliteInterrupt = 9;
    private const int FtsPageSize = 8000;
    private const int FtsHashSize = 64 * 1024 * 1024;

    private readonly SqliteLogRepositoryOptions _options;
    private readonly string _connectionString;
    private readonly object _writeGate = new();
    private readonly ReaderWriterLockSlim _lifetime = new(LockRecursionPolicy.SupportsRecursion);
    private readonly ConcurrentBag<ReadSession> _readers = new();
    private readonly List<ReadSession> _allReaders = new();

    private readonly SqliteConnection _writer;
    private readonly SqliteCommand _insertBody;
    private readonly SqliteCommand _insertFts;
    private readonly SqliteCommand _updateBody;
    private readonly SqliteCommand _deleteBody;
    private readonly SqliteCommand _deleteFts;
    private bool _disposed;

    /// <summary>Varsayılan oturum klasöründe (<see cref="DefaultSessionDirectory"/>) yeni bir oturum açar.</summary>
    public SqliteLogRepository() : this(DefaultSessionDirectory) { }

    /// <summary>Verilen klasörde yeni bir oturum dosyası açar (testler için).</summary>
    public SqliteLogRepository(string sessionDirectory, SqliteLogRepositoryOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionDirectory);
        _options = options ?? new SqliteLogRepositoryOptions();
        if (_options.CommitBatchSize < 1) throw new ArgumentOutOfRangeException(nameof(options));

        Directory.CreateDirectory(sessionDirectory);
        DatabasePath = Path.Combine(sessionDirectory, Guid.NewGuid().ToString("N") + ".db");

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            // Havuz kapalı: havuzdaki açık tutamaçlar Dispose'da dosyanın silinmesini engellerdi.
            Pooling = false,
        }.ToString();

        try
        {
            _writer = new SqliteConnection(_connectionString);
            _writer.Open();
            DisableCheckpointOnClose(_writer);
            Execute(_writer,
                "PRAGMA page_size=8192;" +
                "PRAGMA journal_mode=WAL;" +
                // Atılacak önbellek: çökme dayanıklılığı gerekmez.
                "PRAGMA synchronous=OFF;" +
                "PRAGMA temp_store=MEMORY;" +
                "PRAGMA cache_size=-65536;" +
                "PRAGMA wal_autocheckpoint=4096;" +
                "CREATE TABLE bodies(id INTEGER PRIMARY KEY, body TEXT NOT NULL);" +
                "CREATE VIRTUAL TABLE bodies_fts USING fts5(body, content='', contentless_delete=1, " +
                "tokenize='trigram case_sensitive 0'" + (_options.CompactIndex ? ", detail=none" : "") + ");" +
                $"INSERT INTO bodies_fts(bodies_fts, rank) VALUES('pgsz', {FtsPageSize});" +
                $"INSERT INTO bodies_fts(bodies_fts, rank) VALUES('hashsize', {FtsHashSize});");

            _insertBody = Prepare(_writer, "INSERT INTO bodies(id, body) VALUES($id, $body) ON CONFLICT(id) DO NOTHING;", "$id", "$body");
            _insertFts = Prepare(_writer, "INSERT INTO bodies_fts(rowid, body) VALUES($id, $body);", "$id", "$body");
            _updateBody = Prepare(_writer, "UPDATE bodies SET body=$body WHERE id=$id;", "$id", "$body");
            _deleteBody = Prepare(_writer, "DELETE FROM bodies WHERE id=$id;", "$id");
            _deleteFts = Prepare(_writer, "DELETE FROM bodies_fts WHERE rowid=$id;", "$id");
        }
        catch
        {
            _writer?.Dispose();
            TryDeleteSessionFiles(DatabasePath);
            throw;
        }
    }

    /// <summary><c>%LOCALAPPDATA%\LogSync\sessions</c></summary>
    public static string DefaultSessionDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogSync", "sessions");

    /// <summary>Oturum veritabanının tam yolu.</summary>
    public string DatabasePath { get; }

    /// <summary>
    /// Gövdeleri ekler. Aynı id tekrar gelirse eski gövde değiştirilir.
    /// <see cref="SqliteLogRepositoryOptions.CommitBatchSize"/> kayıtta bir commit edilir.
    /// </summary>
    public void AddBodies(IReadOnlyList<(long Id, string Body)> bodies)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        if (bodies.Count == 0) return;

        using var scope = EnterOperation();
        lock (_writeGate)
        {
            int index = 0;
            while (index < bodies.Count)
            {
                int end = Math.Min(index + _options.CommitBatchSize, bodies.Count);
                using var tx = _writer.BeginTransaction();
                SetTransaction(tx, _insertBody, _insertFts, _updateBody, _deleteFts);

                for (; index < end; index++)
                {
                    var (id, body) = bodies[index];
                    string text = body ?? string.Empty;
                    _insertBody.Parameters[0].Value = id;
                    _insertBody.Parameters[1].Value = text;
                    if (_insertBody.ExecuteNonQuery() == 0)
                    {
                        // Var olan id: gövdeyi ve indeksi yenile.
                        _updateBody.Parameters[0].Value = id;
                        _updateBody.Parameters[1].Value = text;
                        _updateBody.ExecuteNonQuery();
                        _deleteFts.Parameters[0].Value = id;
                        _deleteFts.ExecuteNonQuery();
                    }

                    _insertFts.Parameters[0].Value = id;
                    _insertFts.Parameters[1].Value = TextFold.Fold(text);
                    _insertFts.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }
    }

    public string GetBody(long id)
    {
        using var scope = EnterOperation();
        var session = RentReader();
        try
        {
            session.GetBody.Parameters[0].Value = id;
            return session.GetBody.ExecuteScalar() as string ?? string.Empty;
        }
        finally
        {
            ReturnReader(session);
        }
    }

    /// <summary>
    /// Gövdesinde <paramref name="text"/> geçen kayıtlar. Büyük/küçük harf ve Türkçe I/ı/İ/i duyarsız.
    /// 3+ karakter: FTS5 trigram ifade sorgusu (metin tek bir tırnaklı ifadeye çevrilir, FTS sözdizimi
    /// yorumlanmaz). 1–2 karakter: tüm gövdeler taranır.
    /// </summary>
    public IReadOnlySet<long> FindIdsContaining(string text, CancellationToken cancellationToken = default)
    {
        var result = new HashSet<long>();
        if (string.IsNullOrEmpty(text)) return result;
        cancellationToken.ThrowIfCancellationRequested();

        string folded = TextFold.Fold(text);

        using var scope = EnterOperation();
        var session = RentReader();
        try
        {
            using var interrupt = cancellationToken.Register(
                static state => SQLitePCL.raw.sqlite3_interrupt(((SqliteConnection)state!).Handle),
                session.Connection);

            if (CountRunes(folded) >= MinIndexedQueryLength)
                SearchIndexed(session, folded, result, cancellationToken);
            else
                SearchByScan(session.Connection, folded, result, cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteInterrupt && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            ReturnReader(session);
        }

        return result;
    }

    public void Remove(IReadOnlyCollection<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0) return;

        using var scope = EnterOperation();
        lock (_writeGate)
        {
            using var tx = _writer.BeginTransaction();
            SetTransaction(tx, _deleteBody, _deleteFts);
            foreach (long id in ids)
            {
                _deleteBody.Parameters[0].Value = id;
                if (_deleteBody.ExecuteNonQuery() == 0) continue;
                _deleteFts.Parameters[0].Value = id;
                _deleteFts.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void Clear()
    {
        using var scope = EnterOperation();
        lock (_writeGate)
        {
            using var tx = _writer.BeginTransaction();
            using (var cmd = _writer.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM bodies; INSERT INTO bodies_fts(bodies_fts) VALUES('delete-all');";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Saklanan gövde sayısı (tanılama/test).</summary>
    public long Count
    {
        get
        {
            using var scope = EnterOperation();
            var session = RentReader();
            try
            {
                using var cmd = session.Connection.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM bodies;";
                return (long)cmd.ExecuteScalar()!;
            }
            finally
            {
                ReturnReader(session);
            }
        }
    }

    /// <summary>Bağlantıları kapatır ve oturum dosyalarını siler. Süren okumalar bitince çalışır.</summary>
    public void Dispose()
    {
        _lifetime.EnterWriteLock();
        try
        {
            if (_disposed) return;
            _disposed = true;

            lock (_writeGate)
            {
                foreach (var cmd in new[] { _insertBody, _insertFts, _updateBody, _deleteBody, _deleteFts })
                    cmd.Dispose();
                _writer.Dispose();
            }

            lock (_allReaders)
            {
                foreach (var reader in _allReaders) reader.Dispose();
                _allReaders.Clear();
            }
            _readers.Clear();
        }
        finally
        {
            _lifetime.ExitWriteLock();
        }

        TryDeleteSessionFiles(DatabasePath);
    }

    /// <summary>
    /// <paramref name="directory"/> (varsayılan: <see cref="DefaultSessionDirectory"/>) içinde son yazma zamanı
    /// <paramref name="maxAge"/>'den eski oturum dosyalarını siler. Başka bir süreçte açık olan dosyalar atlanır.
    /// Yalnızca <c>{guid}.db</c>, <c>-wal</c>, <c>-shm</c>, <c>-journal</c> adlı dosyalara dokunulur.
    /// </summary>
    /// <returns>Silinen dosya sayısı.</returns>
    public static int CleanupStaleSessions(TimeSpan maxAge, string? directory = null)
    {
        directory ??= DefaultSessionDirectory;
        if (!Directory.Exists(directory)) return 0;

        DateTime threshold = DateTime.UtcNow - maxAge;
        int deleted = 0;
        foreach (string path in Directory.EnumerateFiles(directory, "*.db*", SearchOption.TopDirectoryOnly))
        {
            if (!IsSessionFileName(Path.GetFileName(path))) continue;
            try
            {
                if (File.GetLastWriteTimeUtc(path) >= threshold) continue;
                File.Delete(path);
                deleted++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return deleted;
    }

    private static bool IsSessionFileName(string fileName)
    {
        int dot = fileName.IndexOf('.');
        if (dot <= 0 || !Guid.TryParseExact(fileName.AsSpan(0, dot), "N", out _)) return false;
        return fileName.AsSpan(dot) is ".db" or ".db-wal" or ".db-shm" or ".db-journal";
    }

    private void SearchIndexed(ReadSession session, string folded, HashSet<long> result, CancellationToken ct)
    {
        if (!_options.CompactIndex)
        {
            // detail=full: ifade sorgusu trigram'ların ardışıklığını da doğrular → sonuç kesin.
            ReadIds(session.Connection, ToFtsPhrase(folded), result, ct);
            return;
        }

        // detail=none ifade sorgusunu desteklemez: tüm trigram'ları içeren adaylar bulunur, gövdeyle doğrulanır.
        var trigrams = Trigrams(folded);
        if (trigrams.Count == 1)
        {
            ReadIds(session.Connection, ToFtsPhrase(trigrams[0]), result, ct);
            return;
        }

        var candidates = new HashSet<long>();
        ReadIds(session.Connection, string.Join(" AND ", trigrams.Select(ToFtsPhrase)), candidates, ct);
        int n = 0;
        foreach (long id in candidates)
        {
            if ((++n & 0xFF) == 0) ct.ThrowIfCancellationRequested();
            session.GetBody.Parameters[0].Value = id;
            if (session.GetBody.ExecuteScalar() is string body && ContainsFolded(body, folded)) result.Add(id);
        }
    }

    private static void ReadIds(SqliteConnection connection, string match, HashSet<long> result, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT rowid FROM bodies_fts WHERE bodies_fts MATCH $q;";
        cmd.Parameters.AddWithValue("$q", match);
        using var reader = cmd.ExecuteReader();
        int n = 0;
        while (reader.Read())
        {
            if ((++n & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            result.Add(reader.GetInt64(0));
        }
    }

    /// <summary>Kod noktası bazında 3'lü pencereler (tekrarsız, en çok 64; fazlası eşit aralıkla seçilir).</summary>
    private static List<string> Trigrams(string text)
    {
        var starts = new List<int>();
        int index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            starts.Add(index);
            index += rune.Utf16SequenceLength;
        }
        starts.Add(index);

        var set = new List<string>();
        int windows = starts.Count - 1 - 2;
        if (windows <= 0) return [text];
        const int maxTerms = 64;
        int step = Math.Max(1, (int)Math.Ceiling(windows / (double)maxTerms));
        for (int w = 0; w < windows; w += step)
        {
            string tri = text[starts[w]..starts[w + 3]];
            if (!set.Contains(tri)) set.Add(tri);
        }
        string last = text[starts[windows - 1]..starts[windows + 2]];
        if (!set.Contains(last)) set.Add(last);
        return set;
    }

    private static void SearchByScan(SqliteConnection connection, string folded, HashSet<long> result, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        // ASCII ve 'i' içermeyen sorguda SQLite lower() (yalnızca ASCII katlar) bizim katlamamızla aynı sonucu verir;
        // tarama yerel kodda kalır, gövdeler .NET'e taşınmaz. Aksi halde gövdeler okunup C#'ta katlanarak aranır.
        bool native = folded.All(c => c < 128 && c != 'i');
        if (native)
        {
            cmd.CommandText = "SELECT id FROM bodies WHERE instr(lower(body), $q) > 0;";
            cmd.Parameters.AddWithValue("$q", folded);
        }
        else
        {
            cmd.CommandText = "SELECT id, body FROM bodies;";
        }

        using var reader = cmd.ExecuteReader();
        int n = 0;
        while (reader.Read())
        {
            if ((++n & 0xFF) == 0) ct.ThrowIfCancellationRequested();
            if (native || ContainsFolded(reader.GetString(1), folded)) result.Add(reader.GetInt64(0));
        }
    }

    private static int CountRunes(string text)
    {
        int count = 0;
        foreach (var _ in text.EnumerateRunes()) count++;
        return count;
    }

    private static bool ContainsFolded(string body, string foldedQuery)
    {
        // Katlama uzunluğu değiştirmediği için katlanmış kopya oluşturmadan karakter karakter karşılaştırılır.
        int max = body.Length - foldedQuery.Length;
        char first = foldedQuery[0];
        for (int i = 0; i <= max; i++)
        {
            if (TextFold.FoldChar(body[i]) != first) continue;
            int j = 1;
            while (j < foldedQuery.Length && TextFold.FoldChar(body[i + j]) == foldedQuery[j]) j++;
            if (j == foldedQuery.Length) return true;
        }
        return false;
    }

    /// <summary>
    /// Kullanıcı metnini tek bir FTS5 ifadesine çevirir: çift tırnaklar ikilenir, metnin tamamı tırnak içinde
    /// kalır; böylece OR/NEAR/AND/NOT, *, :, -, ^, parantez gibi FTS sözdizimi düz metin olarak aranır.
    /// </summary>
    internal static string ToFtsPhrase(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    private ReadSession RentReader()
    {
        if (_readers.TryTake(out var session)) return session;
        session = new ReadSession(_connectionString);
        lock (_allReaders) _allReaders.Add(session);
        return session;
    }

    private void ReturnReader(ReadSession session) => _readers.Add(session);

    private OperationScope EnterOperation()
    {
        _lifetime.EnterReadLock();
        if (_disposed)
        {
            _lifetime.ExitReadLock();
            throw new ObjectDisposedException(nameof(SqliteLogRepository));
        }
        return new OperationScope(_lifetime);
    }

    private static void DisableCheckpointOnClose(SqliteConnection connection)
    {
        // Dosya zaten silinecek; kapanışta WAL'ı veritabanına aktarmak boşuna disk yazımıdır.
        const int SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE = 1006;
        SQLitePCL.raw.sqlite3_db_config(connection.Handle, SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE, 1, out _);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Prepare(SqliteConnection connection, string sql, params string[] parameterNames)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (string name in parameterNames) cmd.Parameters.Add(new SqliteParameter { ParameterName = name });
        cmd.Prepare();
        return cmd;
    }

    private static void SetTransaction(SqliteTransaction tx, params SqliteCommand[] commands)
    {
        foreach (var cmd in commands) cmd.Transaction = tx;
    }

    private static void TryDeleteSessionFiles(string dbPath)
    {
        foreach (string path in new[] { dbPath, dbPath + "-wal", dbPath + "-shm", dbPath + "-journal" })
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    break;
                }
                catch (IOException) { Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { Thread.Sleep(50); }
            }
        }
    }

    private readonly struct OperationScope(ReaderWriterLockSlim gate) : IDisposable
    {
        public void Dispose() => gate.ExitReadLock();
    }

    private sealed class ReadSession : IDisposable
    {
        public ReadSession(string connectionString)
        {
            Connection = new SqliteConnection(connectionString);
            Connection.Open();
            DisableCheckpointOnClose(Connection);
            Execute(Connection, "PRAGMA query_only=1; PRAGMA cache_size=-16384;");
            GetBody = Prepare(Connection, "SELECT body FROM bodies WHERE id=$id;", "$id");
        }

        public SqliteConnection Connection { get; }
        public SqliteCommand GetBody { get; }

        public void Dispose()
        {
            GetBody.Dispose();
            Connection.Dispose();
        }
    }
}

/// <summary><see cref="SqliteLogRepository"/> ayarları.</summary>
public sealed record SqliteLogRepositoryOptions
{
    /// <summary>Toplu eklemede kaç kayıtta bir commit edileceği (WAL dosyasının büyümesini sınırlar).</summary>
    public int CommitBatchSize { get; init; } = 10_000;

    /// <summary>
    /// true: FTS indeksi <c>detail=none</c> ile kurulur (disk ≈ %55 daha az, ekleme ≈ 1,6× hızlı) ama 4+ karakterlik
    /// aramalar aday gövdeleri okuyup doğrular; sık geçen terimlerde arama yavaşlar. Varsayılan false (detail=full).
    /// </summary>
    public bool CompactIndex { get; init; }
}
