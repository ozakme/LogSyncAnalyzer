using System.Data.Common;

namespace LogSync.Database;

/// <summary>Tek kullanımlık salt okunur oturum: bağlan, oku, geri al, kapat. Havuz ve açık kalan bağlantı yoktur.</summary>
internal sealed class DbSession : IDisposable
{
    private readonly DbConnectionProfile _profile;
    private readonly DbTransaction _transaction;

    private DbSession(DbDriver driver, DbConnectionProfile profile, DbConnection connection, DbTransaction transaction) =>
        (Driver, _profile, Connection, _transaction) = (driver, profile, connection, transaction);

    public DbDriver Driver { get; }
    public DbConnection Connection { get; }

    public static DbSession Open(DbDriver driver, DbConnectionProfile profile, string? password, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (profile.Validate() is { } error) throw new DbUserException(error, "PROFILE");

        var connection = driver.CreateConnection(profile, password);
        Task? opening = null;
        try
        {
            opening = connection.OpenAsync(ct);
            // Bazı sürücüler açılışta iptali dinlemez; kullanıcı beklemesin.
            opening.WaitAsync(ct).GetAwaiter().GetResult();
            return new DbSession(driver, profile, connection, driver.BeginReadOnly(connection));
        }
        catch
        {
            if (opening is { IsCompleted: false })
                _ = opening.ContinueWith(t => { _ = t.Exception; Quietly(connection.Dispose); }, TaskScheduler.Default);
            else Quietly(connection.Dispose);
            throw;
        }
    }

    public void LimitRows(int rowLimit) => Driver.LimitRows(Connection, _transaction, rowLimit);

    public DbCommand CreateCommand(DbBuiltQuery query)
    {
        var command = Connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = query.Sql;
        command.CommandTimeout = _profile.CommandTimeoutSeconds;
        Driver.Configure(command);
        foreach (var p in query.Parameters) Driver.AddParameter(command, p);
        return command;
    }

    /// <summary>İptalde komutu durdurur. Cancel ağ çağrısı yapabildiği için iptal eden (arayüz) iş parçacığında çalıştırılmaz.</summary>
    public static CancellationTokenRegistration CancelOn(DbCommand command, CancellationToken ct) =>
        ct.Register(() => Task.Run(() => Quietly(command.Cancel)));

    public void Dispose()
    {
        Quietly(_transaction.Rollback);
        Quietly(Connection.Dispose);
    }

    /// <summary>Kapanış adımları: bağlantı zaten kopmuşsa asıl hatayı gölgelemesin.</summary>
    public static void Quietly(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }
}
