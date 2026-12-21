using LogSync.Database;
using Microsoft.Win32;

namespace LogSync.App.Services;

/// <summary>Veritabanı modunun kayıtları (%LOCALAPPDATA%\LogSync\database.json). Pencere açılınca oluşturulur, DI'a eklenmez.</summary>
internal sealed class DatabaseStore(string? directory = null)
{
    private readonly ModuleStore<DatabaseSettings> _store = new("database", directory);

    public DatabaseSettings Settings => _store.Current;

    public void Save() => _store.Save(_store.Current);

    public DbConnectionProfile? Find(string? id) => Settings.Profiles.FirstOrDefault(p => p.Id == id);

    /// <summary>Profili ekler ya da günceller; <paramref name="newPassword"/> boşsa kayıtlı şifre korunur.</summary>
    public void SaveProfile(DbConnectionProfile profile, string? newPassword)
    {
        if (!profile.RememberPassword || profile.UsesWindowsLogin) profile.EncryptedPassword = null;
        else if (!string.IsNullOrEmpty(newPassword)) profile.EncryptedPassword = SecretProtector.Protect(newPassword);

        int index = Settings.Profiles.FindIndex(p => p.Id == profile.Id);
        if (index >= 0) Settings.Profiles[index] = profile;
        else Settings.Profiles.Add(profile);
        Settings.LastProfileId = profile.Id;
        Save();
    }

    public void DeleteProfile(string id)
    {
        Settings.Profiles.RemoveAll(p => p.Id == id);
        Settings.Queries.RemoveAll(q => q.ProfileId == id);
        Settings.LastTables.Remove(id);
        foreach (var key in Settings.Tables.Keys.Where(k => k.StartsWith(id + "|", StringComparison.Ordinal)).ToList())
            Settings.Tables.Remove(key);
        Save();
    }

    /// <summary>DBeaver bağlantılarını ekler; aynı sunucu/veritabanı/kullanıcı zaten varsa atlar.</summary>
    public (int Added, int Existing) Import(IEnumerable<DbConnectionProfile> profiles)
    {
        int added = 0, existing = 0;
        foreach (var p in profiles)
        {
            bool known = Settings.Profiles.Any(x => x.Provider == p.Provider && x.Port == p.Port
                && string.Equals(x.Host, p.Host, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Database, p.Database, StringComparison.OrdinalIgnoreCase)
                && (p.User.Length == 0 || string.Equals(x.User, p.User, StringComparison.OrdinalIgnoreCase)));
            if (known)
            {
                existing++;
                continue;
            }
            Settings.Profiles.Add(p);
            added++;
        }
        if (added > 0) Save();
        return (added, existing);
    }

    public DbTableMemory? Recall(string profileId, string schema, string table) =>
        Settings.Tables.GetValueOrDefault(TableKey(profileId, schema, table));

    /// <summary>Bir sonraki açılış için tablo, sütun eşleme ve kimlik sütunu seçimini hatırlar.</summary>
    public void Remember(string profileId, DbQueryDefinition query, string? lookupKey)
    {
        Settings.LastProfileId = profileId;
        if (query.Mode == DbQueryMode.Table)
        {
            var key = TableKey(profileId, query.Schema, query.Table);
            if (!Settings.Tables.TryGetValue(key, out var memory)) Settings.Tables[key] = memory = new DbTableMemory();
            memory.TimeColumn = query.TimeColumn;
            memory.Mapping = query.Mapping;
            if (lookupKey is not null && query.IdentifierColumn is not null) memory.IdentifierColumns[lookupKey] = query.IdentifierColumn;
            Settings.LastTables[profileId] = $"{query.Schema}.{query.Table}";
        }
        Save();
    }

    public void SaveQuery(string name, string profileId, DbQueryDefinition query)
    {
        var saved = SavedDbQuery.Create(name, profileId, query);
        int index = Settings.Queries.FindIndex(q => q.ProfileId == profileId && string.Equals(q.Name, saved.Name, StringComparison.CurrentCultureIgnoreCase));
        if (index >= 0) Settings.Queries[index] = saved;
        else Settings.Queries.Add(saved);
        Save();
    }

    private static string TableKey(string profileId, string schema, string table) => $"{profileId}|{schema}.{table}";

    public static Task<string?> PickDBeaverFileAsync() => System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
    {
        var dialog = new OpenFileDialog
        {
            Title = "DBeaver data-sources.json dosyasını seç (çalışma alanı\\General\\.dbeaver)",
            Filter = "DBeaver bağlantıları|data-sources*.json",
        };
        return dialog.ShowDialog(System.Windows.Application.Current.MainWindow) == true ? dialog.FileName : null;
    }).Task;
}
