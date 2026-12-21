namespace LogSync.Database;

public sealed record DbTable(string Schema, string Name, bool IsView)
{
    public string FullName => $"{Schema}.{Name}";
}

public enum DbColumnKind { Other, Date, DateWithZone, Number, Text, LongText, Guid, Binary }

public sealed record DbColumn(string Name, string TypeName, DbColumnKind Kind, bool Nullable = true)
{
    public bool IsDate => Kind is DbColumnKind.Date or DbColumnKind.DateWithZone;

    /// <summary>Koşulda (WHERE) kullanılabilen türler.</summary>
    public bool CanFilter => Kind is not (DbColumnKind.Other or DbColumnKind.Binary);

    /// <param name="unlimitedLength">varchar(max)/nvarchar(max) gibi sınırsız metin.</param>
    public static DbColumnKind Classify(DbProvider provider, string typeName, bool unlimitedLength = false)
    {
        var t = typeName.Trim().ToUpperInvariant();
        return provider switch
        {
            DbProvider.Oracle => t switch
            {
                "DATE" => DbColumnKind.Date,
                "NUMBER" or "FLOAT" or "BINARY_FLOAT" or "BINARY_DOUBLE" => DbColumnKind.Number,
                "VARCHAR2" or "NVARCHAR2" or "CHAR" or "NCHAR" => DbColumnKind.Text,
                "CLOB" or "NCLOB" => DbColumnKind.LongText,
                "RAW" or "BLOB" or "LONG RAW" => DbColumnKind.Binary,
                _ when t.StartsWith("TIMESTAMP", StringComparison.Ordinal) =>
                    t.Contains("TIME ZONE", StringComparison.Ordinal) ? DbColumnKind.DateWithZone : DbColumnKind.Date,
                _ => DbColumnKind.Other,
            },
            DbProvider.SqlServer => t switch
            {
                "DATE" or "DATETIME" or "DATETIME2" or "SMALLDATETIME" => DbColumnKind.Date,
                "DATETIMEOFFSET" => DbColumnKind.DateWithZone,
                "INT" or "BIGINT" or "SMALLINT" or "TINYINT" or "BIT" or "DECIMAL" or "NUMERIC" or "FLOAT" or "REAL"
                    or "MONEY" or "SMALLMONEY" => DbColumnKind.Number,
                "VARCHAR" or "NVARCHAR" or "CHAR" or "NCHAR" => unlimitedLength ? DbColumnKind.LongText : DbColumnKind.Text,
                "TEXT" or "NTEXT" => DbColumnKind.LongText,
                "UNIQUEIDENTIFIER" => DbColumnKind.Guid,
                "BINARY" or "VARBINARY" or "IMAGE" or "TIMESTAMP" or "ROWVERSION" => DbColumnKind.Binary,
                _ => DbColumnKind.Other,
            },
            _ => t switch
            {
                "DATE" or "TIMESTAMP WITHOUT TIME ZONE" => DbColumnKind.Date,
                "TIMESTAMP WITH TIME ZONE" => DbColumnKind.DateWithZone,
                "SMALLINT" or "INTEGER" or "BIGINT" or "NUMERIC" or "REAL" or "DOUBLE PRECISION" => DbColumnKind.Number,
                "CHARACTER VARYING" or "CHARACTER" or "TEXT" => DbColumnKind.Text,
                "UUID" => DbColumnKind.Guid,
                "BYTEA" => DbColumnKind.Binary,
                _ => DbColumnKind.Other,
            },
        };
    }
}
