using LogSync.Parsing.Parsers;

namespace LogSync.Database;

/// <summary>Sütunların anlamını (istek, cevap, zaman…) bulur ve kullanıcı seçimini satır eşleyicinin bildiği ada çevirir.</summary>
public static class DbColumnRoles
{
    private const string OriginalSuffix = " (özgün)";

    private static readonly (Func<DbColumnMapping, string?> Chosen, IReadOnlyList<string> Known)[] Roles =
    [
        (m => m.Time, DbRowMapper.StartColumns),
        (m => m.Request, DbRowMapper.RequestColumns),
        (m => m.Response, DbRowMapper.ResponseColumns),
        (m => m.Status, DbRowMapper.StatusColumns),
        (m => m.Operation, DbRowMapper.OperationColumns),
        (m => m.Endpoint, DbRowMapper.EndpointColumns),
        (m => m.Duration, DbRowMapper.DurationColumns),
        (m => m.Id, DbRowMapper.IdColumns),
        (m => m.Error, DbRowMapper.ErrorColumns),
    ];

    private static readonly string[] TimeHints = ["LOG", "CREAT", "START", "INSERT", "DATE", "TIME", "TARIH", "ZAMAN"];

    private static readonly Dictionary<string, string[]> IdentifierAliases = new(StringComparer.Ordinal)
    {
        ["TCKN"] = ["TCKN", "TCKIMLIKNO", "TCKIMLIK", "TCNO", "KIMLIKNO", "IDENTITYNUMBER", "IDENTITYNO", "CITIZENID", "NATIONALID"],
        ["GSM"] = ["GSM", "GSMNO", "MSISDN", "PHONENUMBER", "PHONE", "TELEFON", "TELEFONNO", "TELNO", "CEPTEL"],
        ["XDSL"] = ["XDSL", "XDSLNO", "DSLNO", "HIZMETNO", "SERVICENO"],
        ["GUID"] = ["GUID", "UUID", "CORRELATIONID", "TRANSACTIONID", "REQUESTID", "MESSAGEID", "TRACEID"],
        ["TRANSACTIONID"] = ["TRANSACTIONID", "TRXID", "TXNID", "CORRELATIONID", "GUID", "UUID", "REQUESTID"],
        ["ACTIVITYID"] = ["ACTIVITYID", "CORRELATIONID", "TRACEID", "GUID"],
        ["SESSION"] = ["SESSIONID", "SESSION", "SESSIONKEY", "OTURUMID"],
    };

    /// <summary>Bilinen adlardan otomatik bulunanlar; bulunamayan alan null kalır.</summary>
    public static DbColumnMapping Detect(IReadOnlyList<string> columns) => new()
    {
        Time = FirstKnown(columns, DbRowMapper.StartColumns),
        Request = FirstKnown(columns, DbRowMapper.RequestColumns),
        Response = FirstKnown(columns, DbRowMapper.ResponseColumns),
        Status = FirstKnown(columns, DbRowMapper.StatusColumns),
        Operation = FirstKnown(columns, DbRowMapper.OperationColumns),
        Endpoint = FirstKnown(columns, DbRowMapper.EndpointColumns),
        Duration = FirstKnown(columns, DbRowMapper.DurationColumns),
        Id = FirstKnown(columns, DbRowMapper.IdColumns),
        Error = FirstKnown(columns, DbRowMapper.ErrorColumns),
    };

    /// <summary>
    /// Sonuç sütunlarının satır eşleyiciye verilecek adları. Seçilen sütun, rolünün en öncelikli adını alır;
    /// o adı zaten taşıyan başka sütun "(özgün)" ekiyle korunur.
    /// </summary>
    /// <param name="fallbackTime">Zaman seçilmemiş ve bilinen adla da bulunamamışsa kullanılacak sütun (sorgunun zaman sütunu).</param>
    public static string[] Alias(IReadOnlyList<string> columns, DbColumnMapping mapping, string? fallbackTime = null)
    {
        if (string.IsNullOrEmpty(mapping.Time) && FirstKnown(columns, DbRowMapper.StartColumns) is null)
            mapping = mapping with { Time = fallbackTime };

        var names = columns.ToArray();
        var assigned = new HashSet<int>();
        foreach (var (chosen, known) in Roles)
        {
            if (chosen(mapping) is not { Length: > 0 } column) continue;
            int index = IndexOf(columns, column);
            // Aynı sütun iki role seçilmişse ilki geçerlidir.
            if (index < 0 || !assigned.Add(index)) continue;

            Reserve(known[0], index);
            names[index] = known[0];
            // Satır eşleyicide BASLAMA_MS her zaman sütununu ezer; kullanıcının seçimi geçerli olsun.
            if (ReferenceEquals(known, DbRowMapper.StartColumns)) Reserve("BASLAMA_MS", index);
        }
        return names;

        void Reserve(string name, int owner)
        {
            for (int i = 0; i < names.Length; i++)
                if (i != owner && !assigned.Contains(i) && names[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                    names[i] += OriginalSuffix;
        }
    }

    /// <summary>Süzme ve sıralama için zaman sütunu: bilinen ad, sonra adı tarih çağrıştıran, sonra ilk tarih sütunu.</summary>
    public static string? SuggestTimeColumn(IReadOnlyList<DbColumn> columns)
    {
        var dates = columns.Where(c => c.IsDate).ToList();
        if (FirstKnown(dates.Select(c => c.Name).ToList(), DbRowMapper.StartColumns) is { } known) return known;
        foreach (var hint in TimeHints)
            if (dates.FirstOrDefault(c => c.Name.Contains(hint, StringComparison.OrdinalIgnoreCase)) is { } match) return match.Name;
        return dates.FirstOrDefault()?.Name;
    }

    /// <summary>Kimlik anahtarına (ör. "Session") uyan sütun; hatırlanan seçim önceliklidir, uygun yoksa null.</summary>
    public static string? SuggestIdentifierColumn(string key, IReadOnlyList<DbColumn> columns, string? remembered = null)
    {
        var usable = columns.Where(c => c.CanFilter).ToList();
        if (remembered is not null && usable.Any(c => c.Name == remembered)) return remembered;

        var normalized = Normalize(key);
        if (normalized.Length == 0) return null;
        var names = IdentifierAliases.TryGetValue(normalized, out var aliases)
            ? aliases
            : [normalized, normalized + "ID", normalized + "NO"];
        foreach (var name in names)
            if (usable.FirstOrDefault(c => Normalize(c.Name) == name) is { } exact) return exact.Name;
        // "TC" gibi kısa parçalar alakasız sütunlara uyar.
        foreach (var name in names.Where(n => n.Length >= 4))
            if (usable.FirstOrDefault(c => Normalize(c.Name).Contains(name, StringComparison.Ordinal)) is { } partial) return partial.Name;
        return null;
    }

    private static string Normalize(string name) =>
        new(name.ToUpperInvariant().Replace('İ', 'I').Replace('ı', 'I').Where(char.IsLetterOrDigit).ToArray());

    private static string? FirstKnown(IReadOnlyList<string> columns, IReadOnlyList<string> known) =>
        known.Select(k => columns.FirstOrDefault(c => c.Equals(k, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(c => c is not null);

    private static int IndexOf(IReadOnlyList<string> columns, string name)
    {
        var list = columns.ToList();
        int exact = list.IndexOf(name);
        return exact >= 0 ? exact : list.FindIndex(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
