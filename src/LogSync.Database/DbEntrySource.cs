using System.Data;
using System.Data.Common;
using System.Globalization;
using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing;
using LogSync.Parsing.Parsers;

namespace LogSync.Database;

/// <param name="ErrorCode">Okuma başarısızsa tanı kodu; başarılıysa null.</param>
public sealed record DbReadSummary(int Rows, bool CapReached, int TruncatedCells, int BadRows, string? ErrorCode);

/// <summary>Bir sorgunun sonucunu log kaydı olarak akıtan, tek kullanımlık kaynak. Bağlantı ancak <see cref="Read"/> sırasında kurulur.</summary>
public sealed class DbEntrySource : IEntrySource
{
    public const int DefaultMaxCellChars = 5 * 1024 * 1024;

    private readonly DbConnectionProfile _profile;
    private readonly DbQueryDefinition _query;
    private readonly DateTime _now;
    private readonly Action<DbReadSummary>? _completed;
    private readonly int _maxCellChars;
    private DbDriver? _driver;
    private string? _password;

    /// <param name="completed">Okuma bitince ya da hata olunca (iptalde değil) okuyan iş parçacığında çağrılır.</param>
    public DbEntrySource(DbDriver driver, DbConnectionProfile profile, string? password, DbQueryDefinition query,
        Action<DbReadSummary>? completed = null, DateTime? now = null, int maxCellChars = DefaultMaxCellChars)
    {
        _driver = driver;
        _profile = profile.Clone();
        _password = password;
        _query = query;
        _completed = completed;
        _now = now ?? DateTime.Now;
        _maxCellChars = maxCellChars;
        Kind = DbDriver.NameOf(driver.Provider);
        var title = query.Mode == DbQueryMode.Table ? query.Table : "SQL sorgusu";
        Id = string.Create(CultureInfo.InvariantCulture, $"db:/{Safe(profile.Name)}/{Safe(title)} {_now:HH.mm.ss}");
    }

    public string Id { get; }
    public string Kind { get; }
    public int ErrorCount { get; private set; }

    /// <summary>Bağlanmadan yapılabilen denetim: hata varsa Türkçe açıklama, yoksa null.</summary>
    public static string? Check(DbProvider provider, DbQueryDefinition query, IReadOnlyList<DbColumn> columns, DateTime now)
    {
        if (query.Mode == DbQueryMode.Sql) return SqlGuard.Check(query.Sql, provider).Error;
        try
        {
            DbQueryBuilder.Build(provider, query, columns, now, query.EffectiveRowCap);
            return null;
        }
        catch (DbUserException ex)
        {
            return ex.Message;
        }
    }

    public IEnumerable<LogEntry> Read(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var driver = Interlocked.Exchange(ref _driver, null)
                     ?? throw new InvalidOperationException("Kaynak yalnız bir kez okunabilir.");
        // Kayıtlar listede kaldığı sürece şifre bellekte durmasın.
        var password = _password;
        _password = null;

        int cap = _query.EffectiveRowCap;
        int rows = 0, badRows = 0, truncatedCells = 0;
        bool capReached = false;
        var diagnostics = new ParseDiagnostics();

        DbSession? session = null;
        DbCommand? command = null;
        DbDataReader? reader = null;
        CancellationTokenRegistration registration = default;
        try
        {
            var columns = Guard(() =>
            {
                session = DbSession.Open(driver, _profile, password, cancellationToken);
                // Sınırın aşıldığını anlamak için bir satır fazlası istenir.
                command = session.CreateCommand(Prepare(session, cap + 1, cancellationToken));
                registration = DbSession.CancelOn(command, cancellationToken);
                reader = command.ExecuteReader(CommandBehavior.SequentialAccess | CommandBehavior.SingleResult);
                return Enumerable.Range(0, reader.FieldCount)
                    .Select(i => reader.GetName(i) is { Length: > 0 } n ? n : $"SUTUN_{i + 1}").ToArray();
            });
            var names = DbColumnRoles.Alias(columns, _query.Mapping, _query.Mode == DbQueryMode.Table ? _query.TimeColumn : null);
            bool newestFirst = _query.Mode == DbQueryMode.Table && !string.IsNullOrEmpty(_query.TimeColumn);

            while (Guard(() => reader!.Read()))
            {
                if (rows == cap)
                {
                    capReached = true;
                    break;
                }
                rows++;
                var row = Guard(() => ReadRow(driver, reader!, columns, names));
                if (row.Failed) badRows++;
                truncatedCells += row.Truncated;

                // En yeni satır önce okunur; aynı zamanlı kayıtlarda dosyadaki gibi eski önce gelsin.
                long sequence = 2L * (newestFirst ? cap - rows : rows - 1);
                // Kimlik sütunu benzersiz olmayabilir (ör. SESSION_ID); çift yalnız aynı satırdan kurulur.
                var recordKey = string.Create(CultureInfo.InvariantCulture, $"{Id}#{rows}");
                foreach (var entry in DbRowMapper.Map(row.Columns, rows, Id, Id, "db", diagnostics))
                    yield return entry with
                    {
                        Sequence = sequence + (entry.Direction == LogDirection.Response ? 1 : 0),
                        RecordKey = recordKey,
                    };
                if (rows % 50 == 0) progress.Report((double)rows / cap);
            }
            ErrorCount = badRows + diagnostics.ErrorCount;
            progress.Report(1);
            _completed?.Invoke(new DbReadSummary(rows, capReached, truncatedCells, badRows, null));
        }
        finally
        {
            registration.Dispose();
            // Sona gelinmeden kapatılırsa bazı sürücüler kalan tüm satırları ağdan çeker.
            if (command is not null && (capReached || cancellationToken.IsCancellationRequested)) DbSession.Quietly(command.Cancel);
            if (reader is not null) DbSession.Quietly(reader.Dispose);
            if (command is not null) DbSession.Quietly(command.Dispose);
            session?.Dispose();
        }

        T Guard<T>(Func<T> action)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return action();
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested)
            {
                throw ex as OperationCanceledException ?? new OperationCanceledException(cancellationToken);
            }
            catch (Exception ex)
            {
                var error = DbErrors.Translate(ex, driver);
                _completed?.Invoke(new DbReadSummary(rows, false, truncatedCells, badRows, error.Code));
                throw error;
            }
        }
    }

    private DbBuiltQuery Prepare(DbSession session, int limit, CancellationToken ct)
    {
        if (_query.Mode == DbQueryMode.Table)
        {
            var columns = DbCatalog.ListColumns(session, _query.Schema, _query.Table, ct);
            return DbQueryBuilder.Build(session.Driver.Provider, _query, columns, _now, limit);
        }
        var guarded = SqlGuard.Check(_query.Sql, session.Driver.Provider);
        if (!guarded.Accepted) throw new DbUserException(guarded.Error!, "GUARD");
        session.LimitRows(limit);
        return new DbBuiltQuery(guarded.Sql, []);
    }

    private (List<KeyValuePair<string, string>> Columns, int Truncated, bool Failed) ReadRow(DbDriver driver, DbDataReader reader,
        string[] columns, string[] names)
    {
        var row = new List<KeyValuePair<string, string>>(names.Length + 1);
        var cut = new List<string>();
        bool anyFailed = false;
        for (int i = 0; i < names.Length; i++)
        {
            var value = DbCellReader.Read(driver, reader, i, _maxCellChars, out bool truncated, out bool failed);
            anyFailed |= failed;
            if (truncated) cut.Add(columns[i]);
            if (value is not null) row.Add(new(names[i], value));
        }
        if (cut.Count > 0)
            row.Insert(0, new("LOGSYNC_NOT", string.Create(CultureInfo.InvariantCulture,
                $"{string.Join(", ", cut)} çok uzun; ilk {_maxCellChars} karakteri alındı")));
        return (row, cut.Count, anyFailed);
    }

    /// <summary>Dosya listesi adı son ayraçtan sonrası olarak gösterir; adın içinde ayraç kalmamalı.</summary>
    private static string Safe(string name) =>
        new(name.Trim().Select(c => c is '/' or '\\' or ':' || char.IsControl(c) ? '_' : c).ToArray());
}
