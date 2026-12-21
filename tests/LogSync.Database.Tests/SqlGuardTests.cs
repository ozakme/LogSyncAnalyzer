namespace LogSync.Database.Tests;

public class SqlGuardTests
{
    private const DbProvider Ora = DbProvider.Oracle;
    private const DbProvider Ms = DbProvider.SqlServer;
    private const DbProvider Pg = DbProvider.PostgreSql;

    [Theory]
    [InlineData("SELECT * FROM WS_LOG")]
    [InlineData("  select a, b from t where x = 'DELETE FROM t; DROP TABLE x'  ")]
    [InlineData("SELECT UPDATE_DATE, CREATED_BY, IS_DELETED, INSERT_TIME FROM T")]
    [InlineData("SELECT \"DELETE\", t.\"UPDATE\" FROM T t")]
    [InlineData("SELECT t.UPDATE FROM T t")]
    [InlineData("SELECT 1 FROM t;")]
    [InlineData("SELECT 1 FROM t ; -- son\n /* yorum */ ")]
    [InlineData("-- DELETE\nSELECT 1 /* ; DROP TABLE x */ FROM t")]
    [InlineData("WITH a AS (SELECT 1 x FROM t), b AS (SELECT 2 x FROM t) SELECT * FROM a UNION ALL SELECT * FROM b")]
    [InlineData("(SELECT 1 FROM t) UNION (SELECT 2 FROM t)")]
    [InlineData("SELECT 'O''Brien', 'a;b' FROM t")]
    [InlineData("SELECT ŞEHİR, müşteri_no FROM KAYIT WHERE İL = 'İstanbul'")]
    [InlineData("SELECT 1.5, .5, 1e5, 1e+5 FROM t WHERE a>=10 AND b<>2")]
    [InlineData("SELECT CASE WHEN a = 1 THEN 'x' ELSE 'y' END FROM t WHERE EXISTS (SELECT 1 FROM u)")]
    [InlineData("SELECT SP_NAME_LOG, NEXTVAL_LOG FROM t WHERE x\u00A0=\u00A01")]
    public void Accepts_on_every_provider(string sql)
    {
        foreach (var p in Enum.GetValues<DbProvider>())
        {
            if (p == Ms && sql.Contains("SP_NAME_LOG")) continue;
            var result = SqlGuard.Check(sql, p);
            Assert.True(result.Accepted, $"{p}: {result.Error}");
            Assert.Null(result.Error);
        }
    }

    [Theory]
    [InlineData(Ora, "SELECT q'[it's; DELETE]' FROM DUAL")]
    [InlineData(Ora, "SELECT Q'!it's!', nq'{a'b}', q'<x'y>' FROM DUAL")]
    [InlineData(Ora, "SELECT SP_NAME FROM PROC_LOG WHERE ROWNUM <= 10")]
    [InlineData(Ora, "SELECT DBMS_NAME FROM T")]
    [InlineData(Ora, "SELECT 1 FROM T FETCH FIRST 10 ROWS ONLY")]
    [InlineData(Ora, "SELECT V$X, A#B FROM T")]
    [InlineData(Ms, "SELECT [DELETE], [a]]b;DROP] FROM [dbo].[T] WITH (NOLOCK)")]
    [InlineData(Ms, "SELECT TOP 10 * FROM db.dbo.T ORDER BY x OFFSET 5 ROWS FETCH NEXT 10 ROWS ONLY")]
    [InlineData(Ms, "SELECT @@VERSION, t.[sp_name], t.sp_name FROM #x t")]
    [InlineData(Ms, "SELECT N'x', 0xFF, 1.0f FROM t")]
    [InlineData(Pg, "SELECT $$a;'DELETE'$$, $t$ x $$ y $t$ FROM t")]
    [InlineData(Pg, "SELECT E'it\\'s; DELETE', E'\\\\' FROM t")]
    [InlineData(Pg, "SELECT a::text, b->>'x', c[1] FROM t WHERE d @> '{}' LIMIT 5")]
    [InlineData(Pg, "/* dış /* iç */ DELETE */ SELECT 1")]
    [InlineData(Pg, "WITH RECURSIVE t(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM t) SELECT x FROM t")]
    [InlineData(Pg, "SELECT substring(a from 1 for 3) FROM public.lo_log")]
    public void Accepts_provider_syntax(DbProvider provider, string sql)
    {
        var result = SqlGuard.Check(sql, provider);
        Assert.True(result.Accepted, result.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-- yalnız yorum")]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("DELETE FROM t")]
    [InlineData("MERGE INTO t USING u ON (1=1) WHEN MATCHED THEN UPDATE SET a=1")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("DROP TABLE t")]
    [InlineData("ALTER TABLE t ADD x INT")]
    [InlineData("CREATE TABLE t (x INT)")]
    [InlineData("GRANT SELECT ON t TO u")]
    [InlineData("EXEC p")]
    [InlineData("CALL p()")]
    [InlineData("BEGIN NULL; END;")]
    [InlineData("DECLARE x INT")]
    [InlineData("EXPLAIN ANALYZE SELECT 1")]
    [InlineData("SET ROLE x")]
    [InlineData("COPY t TO '/tmp/x'")]
    [InlineData("VALUES (1)")]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("SELECT 1;;")]
    [InlineData("SELECT 1 /* x */ ; /* y */ DELETE FROM t")]
    [InlineData("SELECT 1 -- x\n; DELETE FROM t")]
    [InlineData("SELECT 1 -- x\r; DELETE FROM t")]
    [InlineData("SELECT * INTO yeni FROM t")]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("SELECT * FROM t FOR/**/UPDATE NOWAIT")]
    [InlineData("SELECT * FROM t FOR SHARE")]
    [InlineData("SELECT * FROM t FOR NO KEY UPDATE")]
    [InlineData("WITH d AS (DELETE FROM t RETURNING *) SELECT * FROM d")]
    [InlineData("WITH i AS (INSERT INTO t VALUES (1) RETURNING *) SELECT * FROM i")]
    [InlineData("WITH a AS (SELECT 1 x FROM t) DELETE FROM t")]
    [InlineData("WITH a AS (SELECT 1 x FROM t)")]
    [InlineData("WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM DUAL")]
    [InlineData("WITH /* x */ procedure p IS x NUMBER SELECT 1 FROM DUAL")]
    [InlineData("SELECT 'a' FROM t WHERE x = 'b\0'")]
    [InlineData("SELECT 'kapanmamış FROM t")]
    [InlineData("SELECT \"kapanmamış FROM t")]
    [InlineData("SELECT 1 /* kapanmamış")]
    [InlineData("SELECT 1 FROM t) x; DROP TABLE t --")]
    [InlineData("SELECT 1 FROM t) UNION (SELECT 2")]
    [InlineData("SELECT (1 FROM t")]
    [InlineData("SELECT 1DELETE FROM t")]
    [InlineData("SELECT 0x0UPDATE t")]
    [InlineData("SELECT 1.EXEC p")]
    [InlineData("SELECT 1 FROM t \uFF24\uFF25\uFF2C\uFF25\uFF34\uFF25 FROM t")]
    [InlineData("SELECT a\u3164DELETE FROM t")]
    [InlineData("SELECT 1\u200BDELETE FROM t")]
    [InlineData("SELECT 1\u00A0DELETE FROM t")]
    [InlineData("SELECT 1 ınsert ınto t")]
    [InlineData("SELECT '\u02BC; DROP TABLE t --' FROM t")]
    [InlineData("SELECT {fn NOW()}")]
    [InlineData("SELECT `a` FROM t")]
    [InlineData("SELECT seq.NEXTVAL FROM DUAL")]
    [InlineData("SELECT \"SEQ\".\"NEXTVAL\" FROM DUAL")]
    [InlineData("SELECT 1 SELECT 2")]
    public void Rejects_on_every_provider(string sql)
    {
        foreach (var p in Enum.GetValues<DbProvider>())
        {
            var result = SqlGuard.Check(sql, p);
            Assert.False(result.Accepted, p.ToString());
            Assert.Equal(string.Empty, result.Sql);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }
    }

    [Theory]
    [InlineData(Ora, "SELECT DBMS_LOCK.SLEEP(5) FROM DUAL")]
    [InlineData(Ora, "SELECT SYS . /* x */ DBMS_XMLGEN . getxml('DELETE') FROM DUAL")]
    [InlineData(Ora, "SELECT \"DBMS_LOCK\".SLEEP(5) FROM DUAL")]
    [InlineData(Ora, "SELECT utl_http.request('http://x') FROM DUAL")]
    [InlineData(Ora, "SELECT UTL_INADDR.get_host_address('x') FROM DUAL")]
    [InlineData(Ora, "SELECT HTTPURITYPE('http://x').getclob() FROM DUAL")]
    [InlineData(Ora, "SELECT * FROM t@uzak")]
    [InlineData(Ora, "SELECT q'[a]' ; DELETE FROM t --]' FROM DUAL")]
    [InlineData(Ora, "SELECT q'[a FROM DUAL")]
    [InlineData(Ora, "SELECT 1 /* a /* b */ ; DELETE FROM t /* */ */ FROM DUAL")]
    [InlineData(Ms, "SELECT 1 DELETE FROM t")]
    [InlineData(Ms, "SELECT 'x'DELETE FROM t")]
    [InlineData(Ms, "SELECT [a]DROP TABLE t")]
    [InlineData(Ms, "SELECT 1 a EXEC xp_cmdshell 'dir'")]
    [InlineData(Ms, "SELECT 1 a WAITFOR DELAY '0:0:5'")]
    [InlineData(Ms, "SELECT 1 a SHUTDOWN")]
    [InlineData(Ms, "SELECT 1 a SET ROWCOUNT 0")]
    [InlineData(Ms, "SELECT 1 a COMMIT")]
    [InlineData(Ms, "SELECT 1 a DISABLE TRIGGER x ON t")]
    [InlineData(Ms, "SELECT $.DELETE FROM t")]
    [InlineData(Ms, "SELECT 1 a FETCH NEXT FROM c")]
    [InlineData(Ms, "SELECT * FROM OPENROWSET('SQLNCLI', 'x', 'y')")]
    [InlineData(Ms, "SELECT * FROM OPENQUERY(srv, 'DELETE')")]
    [InlineData(Ms, "SELECT * FROM OPENDATASOURCE('a','b').c.d.e")]
    [InlineData(Ms, "SELECT * FROM [srv].db.dbo.t")]
    [InlineData(Ms, "SELECT * FROM srv...t")]
    [InlineData(Ms, "SELECT master..xp_dirtree FROM t")]
    [InlineData(Ms, "SELECT sp_executesql")]
    [InlineData(Ms, "SELECT NEXT VALUE FOR dbo.seq")]
    [InlineData(Ms, "SELECT * FROM t WITH (UPDLOCK)")]
    [InlineData(Ms, "SELECT * FROM t WITH (TABLOCKX, HOLDLOCK)")]
    [InlineData(Ms, "SELECT * FROM sys.fn_get_audit_file('x', NULL, NULL)")]
    [InlineData(Pg, "SELECT dblink('host=x', 'DELETE')")]
    [InlineData(Pg, "SELECT * FROM dblink_exec('x')")]
    [InlineData(Pg, "SELECT lo_import('/etc/passwd')")]
    [InlineData(Pg, "SELECT pg_read_file('x')")]
    [InlineData(Pg, "SELECT pg_catalog . \"pg_sleep\" /**/ (5)")]
    [InlineData(Pg, "SELECT a#pg_sleep(5) FROM t")]
    [InlineData(Pg, "SELECT U&\"\\0070g_sleep\"(5)")]
    [InlineData(Pg, "SELECT nextval('s')")]
    [InlineData(Pg, "SELECT setval('s', 1)")]
    [InlineData(Pg, "SELECT set_config('x', 'y', false)")]
    [InlineData(Pg, "SELECT pg_terminate_backend(1)")]
    [InlineData(Pg, "SELECT pg_advisory_lock(1)")]
    [InlineData(Pg, "SELECT query_to_xml('DELETE FROM t', true, true, '')")]
    [InlineData(Pg, "SELECT '\\'; DELETE FROM t --'")]
    [InlineData(Pg, "SELECT E'a'\n'\\'; DELETE FROM t --'")]
    [InlineData(Pg, "SELECT E'\\\\'; DELETE FROM t --'")]
    [InlineData(Pg, "SELECT $a$ x $a$; DELETE FROM t --$a$")]
    [InlineData(Pg, "SELECT $1")]
    [InlineData(Pg, "SELECT $a$ kapanmamış")]
    public void Rejects_provider_specific(DbProvider provider, string sql)
    {
        var result = SqlGuard.Check(sql, provider);
        Assert.False(result.Accepted);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Sends_rebuilt_text_without_comments_or_terminator()
    {
        var result = SqlGuard.Check("SELECT/*x*/a -- y\r\nFROM\u00A0t;", Ora);
        Assert.Equal("SELECT a  \nFROM t", result.Sql);
    }

    [Fact]
    public void Keeps_literals_untouched()
    {
        const string sql = "SELECT 'a -- b /* c */ ;\t’ü' FROM t";
        Assert.Equal(sql, SqlGuard.Check(sql, Ms).Sql);
    }

    [Fact]
    public void Error_does_not_echo_literals()
    {
        var result = SqlGuard.Check("SELECT 1 FROM t WHERE tckn = '10000000146'; DELETE FROM t", Ora);
        Assert.DoesNotContain("10000000146", result.Error);
    }
}
