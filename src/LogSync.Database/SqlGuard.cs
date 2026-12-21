using System.Text;
using System.Text.RegularExpressions;

namespace LogSync.Database;

/// <param name="Sql">Sunucuya gönderilecek metin: yorumlar ve sondaki ";" çıkarılmış hâli.</param>
public sealed record SqlGuardResult(bool Accepted, string Sql, string? Error);

/// <summary>
/// Serbest SQL'in tek bir okuma sorgusu olduğunu denetler. Kazara yazmayı önleyen ek bir katmandır; asıl güvence
/// yalnız SELECT yetkisi olan bir veritabanı kullanıcısıdır (ör. kullanıcı tanımlı fonksiyonun yan etkisi buradan görülemez).
/// Yorumlar ve olağan dışı boşluklar atılıp metin yeniden kurulur; böylece sunucu, denetlenenden farklı bir şey okuyamaz.
/// </summary>
public static partial class SqlGuard
{
    private const int MaxLength = 200_000;

    // Tek baytlı karakter kümesine çevrilirken düz tırnağa dönüşebilen işaretler.
    private const string QuoteLookalikes = "\u02B9\u02BA\u02BC\u02C8\u2032\u2033\uFF02\uFF07\0";

    private enum TokenKind { Word, QuotedName, String, Number, Symbol }

    private readonly record struct Token(TokenKind Kind, string Text)
    {
        public bool Is(char c) => Kind == TokenKind.Symbol && Text[0] == c;
        public bool IsName => Kind is TokenKind.Word or TokenKind.QuotedName;
    }

    private sealed class RejectedException(string message) : Exception(message);

    private static readonly HashSet<string> Forbidden = new(StringComparer.Ordinal)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "UPSERT", "TRUNCATE", "DROP", "ALTER", "CREATE", "GRANT", "REVOKE", "INTO",
        "EXEC", "EXECUTE", "CALL", "BEGIN", "DECLARE", "COMMIT", "ROLLBACK", "SAVEPOINT",
    };

    // T-SQL'de komutlar ";" olmadan art arda yazılabildiği için komut başlatan sözcükler de yasaktır.
    private static readonly HashSet<string> ForbiddenSqlServer = new(StringComparer.Ordinal)
    {
        "SET", "USE", "KILL", "SHUTDOWN", "BACKUP", "RESTORE", "DBCC", "DENY", "BULK", "WAITFOR", "RECONFIGURE", "PRINT",
        "RAISERROR", "THROW", "IF", "WHILE", "GOTO", "RETURN", "BREAK", "CONTINUE", "OPEN", "CLOSE", "DEALLOCATE", "SAVE",
        "REVERT", "WRITETEXT", "UPDATETEXT", "READTEXT", "SETUSER", "LOAD", "CHECKPOINT", "TRIGGER", "ADD", "RECEIVE",
        "CONVERSATION", "UPDLOCK", "XLOCK", "TABLOCK", "TABLOCKX", "HOLDLOCK",
    };

    private static readonly HashSet<string> SetOperators = new(StringComparer.Ordinal)
        { "UNION", "ALL", "DISTINCT", "EXCEPT", "INTERSECT", "MINUS" };

    public static SqlGuardResult Check(string? sql, DbProvider provider)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sql)) throw new RejectedException("Bir SELECT sorgusu yazın.");
            if (sql.Length > MaxLength) throw new RejectedException("Sorgu çok uzun.");
            var output = new StringBuilder(sql.Length);
            var tokens = Tokenize(sql.Replace("\r\n", "\n").Replace('\r', '\n'), provider, output);
            Inspect(tokens, provider);
            return new SqlGuardResult(true, output.ToString().Trim(), null);
        }
        catch (RejectedException ex)
        {
            return new SqlGuardResult(false, string.Empty, ex.Message);
        }
    }

    private static List<Token> Tokenize(string s, DbProvider provider, StringBuilder output)
    {
        var tokens = new List<Token>();
        bool ended = false;
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c) || c == '\uFEFF')
            {
                output.Append(c == '\n' ? '\n' : ' ');
                i++;
                continue;
            }
            if (c == '-' && Next(1) == '-')
            {
                while (i < s.Length && s[i] != '\n') i++;
                output.Append(' ');
                continue;
            }
            if (c == '/' && Next(1) == '*')
            {
                i = SkipBlockComment(s, i, nested: provider != DbProvider.Oracle);
                output.Append(' ');
                continue;
            }
            if (ended) throw new RejectedException("Tek seferde yalnız bir sorgu çalıştırılabilir; \";\" sonrasını silin.");
            if (c == ';')
            {
                ended = true;
                i++;
                continue;
            }

            int start = i;
            if (c == '\'')
            {
                i = SkipQuoted(s, i, '\'', "Metin tırnağı kapanmamış.");
                // standard_conforming_strings kapalı sunucu ya da E'' devamı "\'" ifadesini farklı böler.
                if (provider == DbProvider.PostgreSql && s.IndexOf("\\'", start, i - start, StringComparison.Ordinal) >= 0)
                    throw new RejectedException("Ters eğik çizgiden hemen sonra tırnak gelen metin kullanılamaz.");
                Add(TokenKind.String);
            }
            else if (c == '"' || (c == '[' && provider == DbProvider.SqlServer))
            {
                char close = c == '[' ? ']' : '"';
                i = SkipQuoted(s, i, close, "Tırnaklı ad kapanmamış.");
                Add(TokenKind.QuotedName, s[(start + 1)..(i - 1)].Replace($"{close}{close}", $"{close}"));
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Next(1))))
            {
                while (i < s.Length && (IsWordPart(s[i], provider) || s[i] == '.')) i++;
                // "1DELETE" ve "0x0UPDATE" sunucuda sayı + komut diye bölünebilir.
                if (!NumberRegex().IsMatch(s[start..i]))
                    throw new RejectedException("Sayıdan sonra boşluk bırakın.");
                Add(TokenKind.Number);
            }
            else if (IsLetter(c) || c == '_' || (provider == DbProvider.SqlServer && c is '@' or '#'))
            {
                i++;
                while (i < s.Length && (IsWordPart(s[i], provider) || (provider == DbProvider.SqlServer && s[i] == '@'))) i++;
                var word = s[start..i];
                char next = Next(0);
                if (next == '\'' && provider == DbProvider.Oracle && word is "q" or "Q" or "nq" or "nQ" or "Nq" or "NQ")
                {
                    i = SkipOracleQ(s, i);
                    Add(TokenKind.String);
                }
                else if (next == '\'' && provider == DbProvider.PostgreSql && word is "e" or "E")
                {
                    i = SkipEscapeString(s, i);
                    Add(TokenKind.String);
                }
                else if (next == '&' && Next(1) == '"' && provider == DbProvider.PostgreSql && word is "u" or "U")
                {
                    throw new RejectedException("U&\"…\" biçimindeki adlar kullanılamaz.");
                }
                else Add(TokenKind.Word, Fold(word));
            }
            else if (c == '$' && provider == DbProvider.PostgreSql)
            {
                i = SkipDollarQuoted(s, i);
                Add(TokenKind.String);
            }
            else if ("(),.*+-/%=<>!|&^~?:".Contains(c) || (provider == DbProvider.PostgreSql && "[]@#".Contains(c)))
            {
                i++;
                Add(TokenKind.Symbol);
            }
            else if (c == '@')
            {
                throw new RejectedException("Başka veritabanına bağlantı (dblink, \"@\") kullanılamaz.");
            }
            else throw Unsupported();

            void Add(TokenKind kind, string? text = null)
            {
                var raw = s[start..i];
                if (raw.AsSpan().IndexOfAny(QuoteLookalikes) >= 0) throw Unsupported();
                output.Append(raw);
                tokens.Add(new Token(kind, text ?? raw));
            }
        }
        return tokens;

        char Next(int offset) => i + offset < s.Length ? s[i + offset] : '\0';
    }

    private static void Inspect(List<Token> tokens, DbProvider provider)
    {
        int first = 0;
        while (first < tokens.Count && tokens[first].Is('(')) first++;
        bool isWith = first == 0 && IsWord(first, "WITH");
        if (!isWith && !IsWord(first, "SELECT"))
            throw new RejectedException("Yalnız SELECT ya da WITH … SELECT sorgusu çalıştırılabilir.");
        if (isWith && (IsWord(first + 1, "FUNCTION") || IsWord(first + 1, "PROCEDURE")))
            throw new RejectedException("WITH FUNCTION/PROCEDURE kullanılamaz.");

        int depth = 0;
        bool mainSelect = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Is('(')) depth++;
            else if (t.Is(')') && --depth < 0) throw new RejectedException("Parantezler eşleşmiyor.");
            if (!t.IsName) continue;

            bool qualified = i > 1 && tokens[i - 1].Is('.') && tokens[i - 2].IsName;
            CheckCallable(t, i, qualified);
            if (t.Kind != TokenKind.Word || qualified) continue;

            if (Forbidden.Contains(t.Text) || (provider == DbProvider.SqlServer && ForbiddenSqlServer.Contains(t.Text)))
                throw Blocked(t.Text);
            if (t.Text == "FETCH" && provider == DbProvider.SqlServer && !IsWord(i - 1, "ROWS") && !IsWord(i - 1, "ROW"))
                throw Blocked("FETCH");
            if (t.Text == "SEND" && IsWord(i + 1, "ON")) throw Blocked("SEND");
            if (t.Text == "NEXT" && IsWord(i + 1, "VALUE")) throw Blocked("NEXT VALUE FOR");
            if (t.Text == "FOR" && (IsWord(i + 1, "SHARE") || (IsWord(i + 1, "KEY") && IsWord(i + 2, "SHARE"))
                                    || (IsWord(i + 1, "NO") && IsWord(i + 2, "KEY"))))
                throw Blocked("FOR SHARE");

            if (t.Text != "SELECT") continue;
            if (depth == 0)
            {
                if (mainSelect && !(tokens[i - 1].Kind == TokenKind.Word && SetOperators.Contains(tokens[i - 1].Text)))
                    throw new RejectedException("Tek seferde yalnız bir sorgu çalıştırılabilir.");
                mainSelect = true;
            }
            else if (!isWith) mainSelect = true;
        }
        if (depth != 0) throw new RejectedException("Parantezler eşleşmiyor.");
        if (!mainSelect) throw new RejectedException("WITH bölümünden sonra bir SELECT olmalı.");

        bool IsWord(int index, string word) =>
            index >= 0 && index < tokens.Count && tokens[index].Kind == TokenKind.Word && tokens[index].Text == word;

        void CheckCallable(Token t, int i, bool qualified)
        {
            var name = t.Kind == TokenKind.Word ? t.Text : Fold(t.Text);
            bool call = i + 1 < tokens.Count && tokens[i + 1].Is('(');
            bool package = i + 1 < tokens.Count && tokens[i + 1].Is('.');
            if (name == "NEXTVAL" && (call || qualified)) throw Blocked(name);

            switch (provider)
            {
                case DbProvider.Oracle:
                    if ((call || package) && OracleBlockedRegex().IsMatch(name)) throw Blocked(name);
                    break;
                case DbProvider.SqlServer:
                    bool procedure = name.StartsWith("XP_", StringComparison.Ordinal)
                        || (name.StartsWith("SP_", StringComparison.Ordinal) && (call || (t.Kind == TokenKind.Word && !qualified)));
                    if (procedure || SqlServerBlockedRegex().IsMatch(name)) throw Blocked(name);
                    if (DotsAfter(i) >= 3) throw new RejectedException("Dört parçalı ad (bağlı sunucu) kullanılamaz.");
                    break;
                default:
                    if (call && PostgreSqlBlockedRegex().IsMatch(name)) throw Blocked(name);
                    break;
            }
        }

        int DotsAfter(int i)
        {
            int dots = 0;
            for (int j = i + 1; j < tokens.Count; j++)
            {
                if (tokens[j].Is('.')) dots++;
                else if (!tokens[j].IsName || tokens[j - 1].IsName) break;
            }
            return dots;
        }
    }

    private static RejectedException Unsupported() => new("Sorguda desteklenmeyen bir karakter var.");

    private static RejectedException Blocked(string word) =>
        new($"\"{(word.Length > 40 ? word[..40] : word)}\" kullanılamaz; yalnız okuma sorgusu çalıştırılır. Bir sütun adıysa tırnak içine alın.");

    private static string Fold(string word) => word.ToUpperInvariant().Replace('ı', 'I').Replace('İ', 'I');

    /// <summary>
    /// ASCII dışında yalnız Latin harfler: sunucunun boşluk ya da başka harf sayabileceği karakterlerle
    /// (tam genişlikli harf, Hangul dolgu…) anahtar sözcük gizlenemesin.
    /// </summary>
    private static bool IsLetter(char c) => char.IsAsciiLetter(c) || (c is >= '\u00C0' and <= '\u024F' && char.IsLetter(c));

    // "#" PostgreSQL'de operatördür: "a#pg_sleep(1)" bir fonksiyon çağrısıdır.
    private static bool IsWordPart(char c, DbProvider provider) =>
        IsLetter(c) || char.IsAsciiDigit(c) || c is '_' or '$' || (c == '#' && provider != DbProvider.PostgreSql);

    private static int SkipBlockComment(string s, int i, bool nested)
    {
        int depth = 1;
        i += 2;
        while (i + 1 < s.Length)
        {
            if (s[i] == '*' && s[i + 1] == '/')
            {
                i += 2;
                if (--depth == 0) return i;
            }
            else if (nested && s[i] == '/' && s[i + 1] == '*')
            {
                depth++;
                i += 2;
            }
            else i++;
        }
        throw new RejectedException("Yorum kapanmamış.");
    }

    private static int SkipQuoted(string s, int i, char close, string error)
    {
        for (i++; i < s.Length; i++)
        {
            if (s[i] != close) continue;
            if (i + 1 < s.Length && s[i + 1] == close) i++;
            else return i + 1;
        }
        throw new RejectedException(error);
    }

    private static int SkipEscapeString(string s, int i)
    {
        for (i++; i < s.Length; i++)
        {
            if (s[i] == '\\') i++;
            else if (s[i] == '\'')
            {
                if (i + 1 < s.Length && s[i + 1] == '\'') i++;
                else return i + 1;
            }
        }
        throw new RejectedException("Metin tırnağı kapanmamış.");
    }

    private static int SkipOracleQ(string s, int i)
    {
        if (i + 1 >= s.Length || char.IsWhiteSpace(s[i + 1]) || s[i + 1] == '\'') throw new RejectedException("q'…' metni hatalı.");
        char close = s[i + 1] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var c => c };
        int end = s.IndexOf($"{close}'", i + 2, StringComparison.Ordinal);
        return end >= 0 ? end + 2 : throw new RejectedException("q'…' metni kapanmamış.");
    }

    private static int SkipDollarQuoted(string s, int i)
    {
        int j = i + 1;
        while (j < s.Length && (IsLetter(s[j]) || char.IsAsciiDigit(s[j]) || s[j] == '_')) j++;
        if (j >= s.Length || s[j] != '$' || char.IsAsciiDigit(s[i + 1]))
            throw new RejectedException("\"$\" yalnız $$…$$ metni için kullanılabilir.");
        var tag = s[i..(j + 1)];
        int end = s.IndexOf(tag, j + 1, StringComparison.Ordinal);
        return end >= 0 ? end + tag.Length : throw new RejectedException("$$…$$ metni kapanmamış.");
    }

    [GeneratedRegex(@"^(0[xX][0-9a-fA-F]*|([0-9]+\.?[0-9]*|\.[0-9]+)([eE][0-9]*)?[fFdD]?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^(DBMS_.*|UTL_.*|APEX_.*|OWA|OWA_.*|HTP|HTF|HTTPURITYPE|URIFACTORY|BFILENAME|SYS_EVAL)\z", RegexOptions.CultureInvariant)]
    private static partial Regex OracleBlockedRegex();

    [GeneratedRegex(@"^(OPENROWSET|OPENQUERY|OPENDATASOURCE|FN_GET_AUDIT_FILE|FN_XE_FILE_TARGET_READ_FILE|FN_TRACE_GETTABLE|FN_TRACE_GETINFO|FN_DUMP_DBLOG|DM_OS_FILE_EXISTS|DM_OS_ENUMERATE_FILESYSTEM)\z", RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerBlockedRegex();

    [GeneratedRegex(@"^(DBLINK.*|LO_.*|LOWRITE|LOREAD|SETVAL|SET_CONFIG|QUERY_TO_XML.*|CURSOR_TO_XML.*|TABLE_TO_XML.*|SCHEMA_TO_XML.*|DATABASE_TO_XML.*|TS_STAT|CROSSTAB.*|CONNECTBY|XPATH_TABLE|HTTP|HTTP_.*|PG_SLEEP.*|PG_READ_.*|PG_LS_.*|PG_STAT_FILE|PG_STAT_RESET.*|PG_FILE_.*|PG_TERMINATE_.*|PG_CANCEL_.*|PG_RELOAD_.*|PG_ROTATE_.*|PG_ADVISORY_.*|PG_TRY_ADVISORY_.*|PG_NOTIFY|PG_SWITCH_.*|PG_CREATE_.*|PG_DROP_.*|PG_COPY_.*|PG_PROMOTE|PG_LOGICAL_.*|PG_REPLICATION_.*|PG_BACKUP_.*|PG_START_.*|PG_STOP_.*|PG_WAL_.*|PG_EXPORT_SNAPSHOT|PG_PREWARM|PG_IMPORT_.*|PG_LOG_.*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex PostgreSqlBlockedRegex();
}
