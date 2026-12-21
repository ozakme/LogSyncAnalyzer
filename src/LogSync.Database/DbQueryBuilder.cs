using System.Globalization;
using System.Text;
using LogSync.Parsing.Extraction;

namespace LogSync.Database;

/// <param name="Column">Değerin karşılaştırıldığı sütun; sürücü parametre türünü ona göre seçer (indeks kullanılabilsin diye). Satır sınırında null.</param>
public sealed record DbParam(string Name, object Value, DbColumn? Column);

public sealed record DbBuiltQuery(string Sql, IReadOnlyList<DbParam> Parameters);

/// <summary>Tablo modunun SELECT'ini üretir: adlar listelenen sütunlarla doğrulanıp tırnaklanır, tüm değerler parametredir.</summary>
public static class DbQueryBuilder
{
    public static DbBuiltQuery Build(DbProvider provider, DbQueryDefinition query, IReadOnlyList<DbColumn> columns,
        DateTime now, int rowLimit)
    {
        if (string.IsNullOrWhiteSpace(query.Table)) throw Invalid("Bir tablo seçin.");
        if (columns.Count == 0) throw Invalid("Tablo bulunamadı ya da okuma yetkiniz yok.");

        var parameters = new List<DbParam>();
        // SQL Server'da TOP parametresi metinde koşullardan önce gelir.
        var top = provider == DbProvider.SqlServer ? $"TOP ({Add(rowLimit, null)}) " : string.Empty;
        var where = new List<string>();
        DbColumn? time = string.IsNullOrEmpty(query.TimeColumn) ? null : Find(query.TimeColumn);

        var (from, before) = query.Range.Resolve(now);
        if (from is not null || before is not null)
        {
            if (time is null) throw Invalid("Zaman aralığı için bir zaman sütunu seçin ya da \"Tüm zamanlar\"ı kullanın.");
            if (from is { } f) where.Add($"{Quote(provider, time.Name)} >= {Add(TimeValue(time, f), time)}");
            if (before is { } b) where.Add($"{Quote(provider, time.Name)} < {Add(TimeValue(time, b), time)}");
        }
        bool ranged = where.Count > 0;

        if (!string.IsNullOrWhiteSpace(query.IdentifierValue))
        {
            if (string.IsNullOrEmpty(query.IdentifierColumn)) throw Invalid("Aranan değer için bir sütun seçin.");
            var column = Find(query.IdentifierColumn);
            // CLOB/nvarchar(max) gövde sütununda kimlik metnin içinde geçer; eşitlik anlamsızdır.
            AddFilter(column, column.Kind == DbColumnKind.LongText ? DbFilterOp.Contains : DbFilterOp.Equal, query.IdentifierValue.Trim());
        }

        foreach (var filter in query.Filters)
        {
            if (string.IsNullOrEmpty(filter.Column) || string.IsNullOrWhiteSpace(filter.Value)) continue;
            AddFilter(Find(filter.Column), filter.Op, filter.Value.Trim());
        }

        var sql = new StringBuilder("SELECT ").Append(top)
            .AppendJoin(", ", columns.Select(c => Quote(provider, c.Name)))
            .Append(" FROM ");
        if (!string.IsNullOrWhiteSpace(query.Schema)) sql.Append(Quote(provider, query.Schema)).Append('.');
        sql.Append(Quote(provider, query.Table));
        if (where.Count > 0) sql.Append(" WHERE ").AppendJoin(" AND ", where);
        if (time is not null)
        {
            sql.Append(" ORDER BY ").Append(Quote(provider, time.Name)).Append(" DESC");
            // Oracle ve PostgreSQL azalan sırada boş zamanları en başa koyar; sınırı onlar doldurmasın.
            if (time.Nullable && !ranged && provider != DbProvider.SqlServer) sql.Append(" NULLS LAST");
        }

        var text = provider switch
        {
            // ROWNUM: FETCH FIRST 12c öncesinde yok.
            DbProvider.Oracle => $"SELECT * FROM ({sql}) WHERE ROWNUM <= {Add(rowLimit, null)}",
            DbProvider.PostgreSql => $"{sql} LIMIT {Add(rowLimit, null)}",
            _ => sql.ToString(),
        };
        return new DbBuiltQuery(text, parameters);

        DbColumn Find(string name) =>
            columns.FirstOrDefault(c => c.Name == name) ?? throw Invalid("Seçilen sütun bu tabloda yok; sütunları yeniden seçin.");

        string Add(object value, DbColumn? column)
        {
            var name = $"p{parameters.Count}";
            parameters.Add(new DbParam(name, value, column));
            return Placeholder(provider, name);
        }

        void AddFilter(DbColumn column, DbFilterOp op, string value)
        {
            if (!column.CanFilter) throw Invalid($"\"{column.Name}\" sütununun türü süzmeye uygun değil.");
            var name = Quote(provider, column.Name);
            bool isLong = column.Kind == DbColumnKind.LongText;
            // CLOB "=" ile karşılaştırılamaz, LIKE her sağlayıcıda çalışır.
            if (op is DbFilterOp.StartsWith or DbFilterOp.Contains || (isLong && op is (DbFilterOp.Equal or DbFilterOp.NotEqual)))
            {
                if (!isLong && column.Kind != DbColumnKind.Text)
                    throw Invalid($"\"{column.Name}\" metin sütunu değil; \"içerir\" ve \"ile başlar\" kullanılamaz.");
                var pattern = EscapeLike(provider, value);
                if (op == DbFilterOp.Contains) pattern = $"%{pattern}%";
                else if (op == DbFilterOp.StartsWith) pattern += "%";
                where.Add($"{name} {(op == DbFilterOp.NotEqual ? "NOT LIKE" : "LIKE")} {Add(pattern, column)} ESCAPE '!'");
                return;
            }
            if (isLong) throw Invalid($"\"{column.Name}\" sütununda büyük/küçük karşılaştırması yapılamaz.");
            var symbol = op switch
            {
                DbFilterOp.NotEqual => "<>",
                DbFilterOp.GreaterOrEqual => ">=",
                DbFilterOp.LessOrEqual => "<=",
                _ => "=",
            };
            where.Add($"{name} {symbol} {Add(ConvertValue(column, value), column)}");
        }
    }

    public static string Quote(DbProvider provider, string name)
    {
        if (name.Length == 0 || name.Contains('\0') || (provider == DbProvider.Oracle && name.Contains('"')))
            throw Invalid("Geçersiz tablo ya da sütun adı.");
        return provider == DbProvider.SqlServer ? $"[{name.Replace("]", "]]")}]" : $"\"{name.Replace("\"", "\"\"")}\"";
    }

    internal static string Placeholder(DbProvider provider, string name) => (provider == DbProvider.Oracle ? ":" : "@") + name;

    /// <summary>LIKE jokerlerini "!" ile etkisizleştirir (Oracle yalnız joker olan karakterin kaçırılmasına izin verir).</summary>
    internal static string EscapeLike(DbProvider provider, string value)
    {
        value = value.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");
        return provider == DbProvider.SqlServer ? value.Replace("[", "![") : value;
    }

    private static object TimeValue(DbColumn column, DateTime local) => column.Kind switch
    {
        DbColumnKind.Date => DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
        DbColumnKind.DateWithZone => TimestampParser.FromLocal(local),
        DbColumnKind.Number => TimestampParser.FromLocal(local).ToUnixTimeMilliseconds(),
        _ => throw Invalid($"\"{column.Name}\" tarih türünde değil; zaman aralığı için başka sütun seçin."),
    };

    private static object ConvertValue(DbColumn column, string value)
    {
        switch (column.Kind)
        {
            case DbColumnKind.Number:
                if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return l;
                if (decimal.TryParse(value.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var d)) return d;
                throw Invalid($"\"{column.Name}\" sayısal bir sütun; değer sayı olmalı.");
            case DbColumnKind.Guid:
                return Guid.TryParse(value, out var g) ? g : throw Invalid($"\"{column.Name}\" için geçerli bir GUID girin.");
            case DbColumnKind.Date or DbColumnKind.DateWithZone:
                if (!TimestampParser.TryParse(value, out var ts))
                    throw Invalid($"\"{column.Name}\" için geçerli bir tarih girin (ör. 2026-01-31 14:30).");
                // (object): yoksa ikisi de DateTimeOffset'e dönüşür.
                return column.Kind == DbColumnKind.Date ? DateTime.SpecifyKind(ts.LocalDateTime, DateTimeKind.Unspecified) : (object)ts;
            default:
                return value;
        }
    }

    private static DbUserException Invalid(string message) => new(message, "QUERY");
}
