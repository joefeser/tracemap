using System.Text.Json;
using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class SqlShapeExtractorTests
{
    [Theory]
    [InlineData("SELECT * FROM (SELECT payload #>> '{user}' AS uid FROM events) e JOIN users u ON e.uid=u.id")]
    [InlineData("SELECT * FROM (SELECT flags # 1 AS uid FROM events) e JOIN users u ON e.uid=u.id")]
    [InlineData("SELECT * FROM (SELECT id FROM events WHERE payload #> '{user}' IS NULL) e JOIN users u ON e.id=u.id")]
    [InlineData("SELECT * FROM (SELECT id FROM events e JOIN hidden h ON h.id = e.payload #>> '{id}') e JOIN users ON 1=1")]
    [InlineData("SELECT * FROM (SELECT id FROM (SELECT flags # 1 AS id FROM events) a WHERE payload #- '{id}' IS NULL) e JOIN users ON 1=1")]
    [InlineData("SELECT * FROM (SELECT id FROM events # note ) JOIN Fake\n) e JOIN users ON 1=1")]
    [InlineData("SELECT * FROM (SELECT id FROM events WHERE id = 1) e #> note JOIN Fake\n JOIN users ON 1=1")]
    [InlineData("SELECT (SELECT id FROM hidden) AS n, flags # 1 FROM users")]
    [InlineData("SELECT extract(year FROM (payload #>> '{date}')::date) FROM users")]
    public void Nested_queries_restore_outer_hash_context_and_only_expose_outer_tables(string sql)
    {
        var shape = SqlShapeExtractor.QueryShape(sql);
        Assert.Equal("users", Assert.Single(shape.TableNames));
        Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary));
        Assert.Equal("users", primary);
        Assert.Equal(FactFactory.Hash(SqlShapeExtractor.NormalizeSql(sql), 32), shape.QueryShapeHash);
    }

    [Theory]
    [InlineData("SELECT * FROM events e JOIN users u ON u.id = e.payload #>> '{user}' JOIN detail d ON d.id = u.id", "events;users;detail")]
    [InlineData("SELECT * FROM events WHERE payload #>> '{key}' = 'x' UNION SELECT * FROM archive", "events;archive")]
    [InlineData("SELECT * FROM events WHERE payload #> ARRAY['key'] IS NULL UNION ALL SELECT * FROM archive", "events;archive")]
    [InlineData("SELECT * FROM events WHERE (payload #- '{key}') IS NULL UNION SELECT * FROM archive", "events;archive")]
    [InlineData("SELECT * FROM events WHERE payload #>> @path = 'x' UNION SELECT * FROM archive", "events;archive")]
    [InlineData("SELECT * FROM events WHERE id = 1 # note JOIN Fake", "events")]
    [InlineData("SELECT * FROM events e JOIN users u ON u.id = e.id # note JOIN Fake", "events;users")]
    public void Json_paths_in_predicates_preserve_later_visible_sources(string sql, string tables)
    {
        Assert.Equal(tables, string.Join(';', SqlShapeExtractor.QueryShape(sql).TableNames));
        Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary));
        Assert.Equal("events", primary);
    }

    [Theory]
    [InlineData("#>")]
    [InlineData("#>>")]
    [InlineData("#-")]
    public void Postgres_json_path_operators_preserve_static_table_identity(string op)
    {
        foreach (var path in new[] { "'{key}'", "ARRAY['key']", "@path", "$1", ":path", "pathcol",
            "\"Path\"", "\"Paths\".\"Key\"", "(pathcol)", "(ARRAY['key'])", "(($1)::text[])", "/* key */ '{key}'" })
        {
            var sql = $"SELECT payload {op} {path} FROM events";
            Assert.Equal("events", Assert.Single(SqlShapeExtractor.QueryShape(sql).TableNames));
            Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary));
            Assert.Equal("events", primary);
        }
    }

    [Theory]
    [InlineData("#>")]
    [InlineData("#>>")]
    [InlineData("#-")]
    public void Hash_path_syntax_does_not_expose_decoy_table_names(string op)
    {
        foreach (var sql in new[]
        {
            $"SELECT 1 {op} note FROM Fake\n FROM events",
            $"SELECT payload {op} JOIN Fake\n FROM events",
            $"SELECT payload {op} note FROM Fake\n FROM events",
            $"SELECT payload {op} @path JOIN Fake\n FROM events",
            $"SELECT payload {op} (ARRAY['x] FROM Fake --']) FROM events",
            $"SELECT \"Payload\"{op}\"path FROM Fake\" FROM events"
        })
        {
            var shape = SqlShapeExtractor.QueryShape(sql);
            Assert.DoesNotContain("Fake", shape.TableNames);
            SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary);
            Assert.DoesNotContain("Fake", primary ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(FactFactory.Hash(SqlShapeExtractor.NormalizeSql(sql), 32), shape.QueryShapeHash);
        }
    }

    [Theory]
    [InlineData("SELECT * FROM Sales [2019]", "Sales")]
    [InlineData("SELECT * FROM dbo.Sales [2019]", "dbo.Sales")]
    [InlineData("SELECT * FROM [dbo].[Sales] [2019]", "dbo.Sales")]
    [InlineData("SELECT * FROM Sales [2019 Report]", "Sales")]
    [InlineData("SELECT * FROM [Sales] [2019 JOIN Fake]", "Sales")]
    [InlineData("SELECT * FROM Sales [2019) JOIN Fake ]", "Sales")]
    [InlineData("SELECT * FROM Sales ['2019']", "Sales")]
    [InlineData("SELECT * FROM [Sales] AS [2019]", "Sales")]
    [InlineData("SELECT * FROM [Sales] [annual]", "Sales")]
    public void Bracketed_aliases_do_not_turn_tables_into_functions(string sql, string identity)
    {
        Assert.Equal("Sales", Assert.Single(SqlShapeExtractor.QueryShape(sql).TableNames));
        Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary));
        Assert.Equal(identity, primary);
    }

    [Fact]
    public void Numeric_aliases_keep_the_primary_and_joined_tables()
    {
        const string sql = "SELECT * FROM Sales [2019] JOIN [dbo].[SalesDetails] [2020] ON 1=1";
        Assert.Equal(["Sales", "SalesDetails"], SqlShapeExtractor.QueryShape(sql).TableNames);
        Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary));
        Assert.Equal("Sales", primary);
    }

    [Theory]
    [InlineData("SELECT id FROM dbo.Orders (NOLOCK)")]
    [InlineData("SELECT id FROM [dbo].[Orders] ( nolock );")]
    [InlineData("SELECT id FROM [dbo].Orders /* hint */ (READUNCOMMITTED) WHERE id=1")]
    [InlineData("SELECT id FROM dbo.[Orders] (UPDLOCK)")]
    [InlineData("SELECT id FROM dbo.Orders (REPEATABLEREAD)")]
    [InlineData("SELECT id FROM dbo.Orders (SERIALIZABLE)")]
    [InlineData("SELECT id FROM dbo.Orders (READCOMMITTED)")]
    [InlineData("SELECT id FROM dbo.Orders (TABLOCK)")]
    [InlineData("SELECT id FROM dbo.Orders (TABLOCKX)")]
    [InlineData("SELECT id FROM dbo.Orders (PAGLOCK)")]
    [InlineData("SELECT id FROM dbo.Orders (NOWAIT)")]
    [InlineData("SELECT id FROM dbo.Orders (READPAST)")]
    [InlineData("SELECT id FROM dbo.Orders (XLOCK)")]
    [InlineData("SELECT id FROM dbo.Orders (SNAPSHOT)")]
    [InlineData("SELECT id FROM dbo.Orders (NOEXPAND)")]
    [InlineData("SELECT id FROM dbo.Orders WITH (NOLOCK)")]
    public void Single_table_hints_keep_the_qualified_primary_table(string sql)
    {
        var shape = SqlShapeExtractor.QueryShape(sql);
        Assert.Equal("Orders", Assert.Single(shape.TableNames));
        Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var identity));
        Assert.Equal("dbo.Orders", identity);
        Assert.Equal(FactFactory.Hash(SqlShapeExtractor.NormalizeSql(sql), 32), shape.QueryShapeHash);
    }

    [Fact]
    public void Joined_hinted_table_is_kept_but_a_function_is_not()
    {
        const string sql = "SELECT id FROM dbo.Orders (NOLOCK) JOIN [dbo].[Details] (ROWLOCK) ON 1=1 JOIN dbo.Lookup (id) ON 1=1";
        Assert.Equal(["Orders", "Details"], SqlShapeExtractor.QueryShape(sql).TableNames);
        Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var identity));
        Assert.Equal("dbo.Orders", identity);
    }

    [Theory]
    [InlineData("dbo.Lookup(1)")]
    [InlineData("[dbo].[Lookup] (id)")]
    [InlineData("dbo.Lookup(NOLOCK)")]
    [InlineData("dbo.Lookup ('NOLOCK')")]
    [InlineData("dbo.Lookup (NOLOCK, id)")]
    [InlineData("dbo.Lookup ((NOLOCK))")]
    [InlineData("dbo.Lookup (NOLOCK")]
    [InlineData("dbo.Lookup (NOLOCK))")]
    [InlineData("dbo.Lookup (NOLOCK) (1)")]
    [InlineData("dbo.Lookup (NOLOCK)suffix")]
    public void Functions_and_malformed_hints_are_not_table_positions(string source)
    {
        var sql = $"SELECT id FROM {source}";
        Assert.Empty(SqlShapeExtractor.QueryShape(sql).TableNames);
        Assert.False(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var identity));
        Assert.Null(identity);
    }

    [Theory]
    [InlineData("SELECT 1 # this is a comment FROM Fake", null)]
    [InlineData("SELECT 1 # this is a comment FROM Fake\n FROM events", "events")]
    [InlineData("SELECT flags # lengthy human note JOIN Fake\n FROM events", "events")]
    [InlineData("SELECT flags # 1 AS n, x FROM events", "events")]
    [InlineData("SELECT flags # mask n, x FROM events", "events")]
    [InlineData("SELECT flags # mask AS n, x FROM events", "events")]
    [InlineData("SELECT flags # mask AS total FROM events", "events")]
    [InlineData("SELECT flags # 1 total FROM events", "events")]
    [InlineData("SELECT flags # 1, mask FROM events", "events")]
    [InlineData("SELECT flags # 1 FROM events", "events")]
    [InlineData("SELECT flags#32 FROM events", "events")]
    [InlineData("SELECT flags#mask FROM events", "events")]
    [InlineData("SELECT flags # mask FROM events", "events")]
    [InlineData("SELECT 2 # 1 FROM events", "events")]
    [InlineData("SELECT 2#flags FROM events", "events")]
    [InlineData("SELECT 2#-1 FROM events", "events")]
    [InlineData("SELECT flags #-1 FROM events", "events")]
    [InlineData("SELECT flags # -12 FROM events", "events")]
    [InlineData("SELECT flags # (-2) FROM events", "events")]
    [InlineData("SELECT \"Flags\" # \"Mask\" FROM events", "events")]
    [InlineData("SELECT (flags # @mask) # $1 FROM events", "events")]
    [InlineData("SELECT (SELECT n FROM inner_table), flags # 1 FROM events", "events")]
    [InlineData("SELECT a IS DISTINCT FROM b, flags # 1 FROM events", "events")]
    [InlineData("SELECT id FROM real # note JOIN Fake", "real")]
    [InlineData("SELECT id FROM real #> note JOIN Fake", "real")]
    [InlineData("SELECT id FROM real # 1 JOIN Fake", "real")]
    [InlineData("SELECT id FROM real #mask JOIN Fake", "real")]
    [InlineData("SELECT id FROM real WHERE id = 1 # note JOIN Fake", "real")]
    [InlineData("SELECT 1 # FROM fake", null)]
    [InlineData("SELECT 1 # FROM fake\n FROM events", "events")]
    [InlineData("SELECT flags # note FROM Fake\n FROM events", null)]
    [InlineData("SELECT flags # note JOIN Fake\n FROM events", "events")]
    [InlineData("SELECT id FROM #temp JOIN Fake", null)]
    [InlineData("SELECT id FROM ##temp JOIN Fake", null)]
    [InlineData("SELECT payload #- '{key}' FROM events", "events")]
    [InlineData("SELECT payload #- note FROM Fake\n FROM events", null)]
    [InlineData("SELECT payload #- @path JOIN Fake\n FROM events", null)]
    [InlineData("SELECT payload #> (pathcol) FROM events", "events")]
    [InlineData("SELECT payload #>> \"Path\" FROM events", "events")]
    [InlineData("SELECT (payload #- '{a}') #>> (ARRAY['key']) FROM events", "events")]
    [InlineData("SELECT payload[0][1]['key'] FROM events", "events")]
    [InlineData("SELECT payload[0] #>> @path FROM events", "events")]
    [InlineData("SELECT payload[0]['x] FROM Fake --'] FROM events", "events")]
    [InlineData("SELECT payload['key'] FROM events", "events")]
    [InlineData("SELECT payload['key'][0]['child'] FROM events", "events")]
    [InlineData("SELECT payload ['key'] ['child'] FROM events", "events")]
    [InlineData("SELECT payload['x] FROM \"Fake\" --']['child'] FROM events", "events")]
    [InlineData("SELECT (payload)['key'] FROM events", "events")]
    [InlineData("SELECT payload #>> @path FROM events", "events")]
    [InlineData("SELECT payload #> ARRAY['key'] FROM events", "events")]
    [InlineData("SELECT payload #> pathcol FROM events", "events")]
    [InlineData("SELECT payload #>> $1 FROM events", "events")]
    [InlineData("SELECT e.payload['key']#>>e.pathcol FROM events e", "events")]
    [InlineData("SELECT payload #> ARRAY['x] FROM \"Fake\" --'] FROM events", "events")]
    [InlineData("SELECT payload #> note FROM Fake\n FROM events", null)]
    [InlineData("SELECT payload #> note FROM Fake;\n FROM events", null)]
    [InlineData("SELECT payload #> pathcol FROM events UNION SELECT payload FROM events", "events")]
    [InlineData("SELECT payload #>> @path FROM [Fake]\n FROM events JOIN details ON 1=1", null)]
    [InlineData("SELECT payload #> note FROM Fake\n FROM (SELECT 1) x", null)]
    [InlineData("SELECT payload /* field */ #>> '{key}' FROM events", "events")]
    [InlineData("SELECT payload -- field\n #> pathcol FROM events", "events")]
    [InlineData("SELECT payload /* field */ ['key'] FROM events", "events")]
    [InlineData("SELECT payload #> pathcol FROM events WHERE a IS DISTINCT FROM b", "events")]
    [InlineData("SELECT payload #> pathcol FROM events WHERE x IN (SELECT y FROM hidden)", "events")]
    [InlineData("SELECT payload #> FROM Fake\n FROM events", "events")]
    [InlineData("SELECT payload #>> JOIN Fake\n FROM events", "events")]
    [InlineData("SELECT 1 #> note FROM Fake\n FROM events", "events")]
    [InlineData("SELECT 1 #>> @path FROM Fake\n FROM events", "events")]
    [InlineData("SELECT payload # FROM Fake\n FROM events", "events")]
    [InlineData("SELECT 'payload[''key''] FROM Fake' FROM events", "events")]
    [InlineData("SELECT [payload] FROM [events]", "events")]
    [InlineData("SELECT ARRAY['x] FROM \"Fake\" --'] FROM \"Real\"", "Real")]
    [InlineData("SELECT payload #>> '{key}' FROM Events", "Events")]
    [InlineData("SELECT payload #> '{key}' FROM \"Events\"", "Events")]
    [InlineData("SELECT * FROM \"Users\" WHERE a IS DISTINCT FROM \"Secret\"", "Users")]
    [InlineData("SELECT * FROM \"Users\" WHERE a IS NOT DISTINCT /* comment */ FROM [Secret]", "Users")]
    [InlineData("SELECT a IS DISTINCT FROM \"Secret\" FROM [Real]", "Real")]
    [InlineData("SELECT 'C:\\', ' FROM [Secret] --' FROM [Real]", null)]
    [InlineData("SELECT 'C:\\', ' FROM [Secret] --' FROM [Real]\n JOIN [Decoy] ON 1=1", null)]
    public void Table_positions_exclude_expression_operands_and_ambiguous_literal_contents(string sql, string? expected)
    {
        var shape = SqlShapeExtractor.QueryShape(sql);
        Assert.Equal(FactFactory.Hash(SqlShapeExtractor.NormalizeSql(sql), 32), shape.QueryShapeHash);
        if (expected is null)
            Assert.Empty(shape.TableNames);
        else
            Assert.Equal(expected, Assert.Single(shape.TableNames));
        SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary);
        Assert.Equal(expected, primary);
    }

    [Theory]
    [InlineData("SELECT id FROM [dbo].[Orders]", "dbo.Orders")]
    [InlineData("SELECT id FROM \"App\".\"Orders\"", "App.Orders")]
    [InlineData("SELECT id FROM `App`.`Orders`", "App.Orders")]
    [InlineData("SELECT id FROM ONLY \"Orders\"", "Orders")]
    [InlineData("SELECT id FROM [dbo] . [Orders]", "dbo.Orders")]
    [InlineData("INSERT INTO \"App\".\"Orders\" (id) VALUES (1)", "App.Orders")]
    [InlineData("INSERT INTO [Orders] (id) VALUES (1)", "Orders")]
    [InlineData("UPDATE \"Orders\" SET id=1", "Orders")]
    [InlineData("DELETE FROM [dbo].[Orders]", "dbo.Orders")]
    public void Delimited_table_components_preserve_case_and_primary_identity(string sql, string identity)
    {
        var shape = SqlShapeExtractor.QueryShape(sql);
        Assert.Equal("Orders", Assert.Single(shape.TableNames));
        Assert.True(SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var primary));
        Assert.Equal(identity, primary);
        if (shape.OperationName != "DELETE")
            Assert.Equal("id", Assert.Single(shape.ColumnNames));
    }

    [Fact]
    public void Hash_comment_does_not_add_a_mysql_table()
    {
        const string sql = "SELECT 1 # FROM `fake`\n FROM `Real`";
        Assert.Equal("Real", Assert.Single(SqlShapeExtractor.QueryShape(sql).TableNames));
    }

    [Fact]
    public void Table_metadata_keeps_the_v1_literal_masked_shape_hash()
    {
        const string sql = "SELECT id FROM \"Orders\" JOIN [dbo].[Details] ON 1=1";
        var shape = SqlShapeExtractor.QueryShape(sql);
        Assert.Equal(FactFactory.Hash("SELECT id FROM \" \" JOIN [dbo].[Details] ON 1=1", 32), shape.QueryShapeHash);
        Assert.Equal(["Orders", "Details"], shape.TableNames);
    }

    [Theory]
    [InlineData("SELECT 'FROM [private]' /* JOIN [hidden] */ -- FROM [secret]")]
    [InlineData("SELECT $$FROM [private]$$")]
    [InlineData("SELECT 'FROM \"private\"'")]
    [InlineData("SELECT 'unterminated FROM [private]")]
    [InlineData("SELECT 1 FROM [unsafe]]name]")]
    [InlineData("SELECT 1 FROM [dbo].[unsafe name]")]
    [InlineData("SELECT 1 FROM \"unsafe.name\"")]
    [InlineData("SELECT 1 FROM [unterminated")]
    [InlineData("SELECT 1 FROM [prefix].\"unsafe\"\"name\"")]
    [InlineData("SELECT 1 FROM `unsafe``name`")]
    [InlineData("SELECT 1 FROM [prefix].\"unsafe name\"")]
    [InlineData("SELECT 1 FROM [fn](1)")]
    [InlineData("SELECT 1 /* /* hidden */ FROM [private] */")]
    [InlineData("SELECT $tag$ FROM [private] $tag$")]
    [InlineData("SELECT 'it''s FROM [private]'")]
    [InlineData("SELECT 'it\\'s FROM [private]'")]
    [InlineData("SELECT 1 FROM ONLY \"unsafe.name\"")]
    [InlineData("SELECT 1 FROM #temp\n WHERE x=1")]
    [InlineData("EXEC('SELECT x FROM [private]')")]
    public void Delimited_table_candidates_exclude_literals_comments_and_unsupported_identifiers(string sql)
    {
        Assert.Empty(SqlShapeExtractor.QueryShape(sql).TableNames);
        SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var identity);
        Assert.Null(identity);
    }

    [Fact]
    public void Query_shape_matches_python_v1_golden_fixture()
    {
        foreach (var fixture in ReadFixtures())
        {
            var shape = SqlShapeExtractor.QueryShape(fixture.Sql);

            Assert.Equal(fixture.QueryShapeHash, shape.QueryShapeHash);
            Assert.Equal(fixture.OperationName ?? string.Empty, shape.OperationName);
            // .NET sql-shape/0.2.0 adds a table here. All v1 hashes remain shared.
            var expectedTables = fixture.Name == "double-quoted-identifiers" ? "orders" : fixture.TableNames;
            Assert.Equal(expectedTables ?? string.Empty, string.Join(';', shape.TableNames));
            Assert.Equal(fixture.ColumnNames ?? string.Empty, string.Join(';', shape.ColumnNames));
            Assert.Equal(fixture.TextHash, FactFactory.Hash(fixture.Sql, 32));
        }
    }

    [Fact]
    public void With_cte_emits_shape_hash_without_operation_or_table_metadata()
    {
        var fixture = ReadFixtures().Single(item => item.Name == "with-cte");
        var props = SqlShapeExtractor.QueryShapeProperties(fixture.Sql, fixture.SqlSourceKind);

        Assert.Equal(fixture.QueryShapeHash, props["queryShapeHash"]);
        Assert.Equal("sql-file", props["sqlSourceKind"]);
        Assert.DoesNotContain("operationName", props.Keys);
        Assert.DoesNotContain("tableName", props.Keys);
        Assert.DoesNotContain("columnNames", props.Keys);
    }

    [Fact]
    public void Is_sql_like_skips_leading_comments_before_checking_first_token()
    {
        Assert.True(SqlTextDetector.IsSqlLike("-- header\nSELECT id FROM orders;"));
        Assert.True(SqlTextDetector.IsSqlLike("/* header */ SELECT id FROM orders;"));
        Assert.False(SqlTextDetector.IsSqlLike("/* unterminated"));
    }

    [Fact]
    public void Unsupported_subquery_table_position_does_not_overclaim_table_metadata()
    {
        var shape = SqlShapeExtractor.QueryShape(ReadUnsupportedSql("subquery-table-position"));

        Assert.Equal("SELECT", shape.OperationName);
        Assert.Empty(shape.TableNames);
        Assert.Equal(new[] { "id" }, shape.ColumnNames);
    }

    private static IReadOnlyList<SqlShapeFixture> ReadFixtures()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), "samples/sql-shape-fixtures/sql-shape-v1.json")));
        return document.RootElement.GetProperty("cases")
            .EnumerateArray()
            .Select(item => new SqlShapeFixture(
                item.GetProperty("name").GetString()!,
                item.GetProperty("sql").GetString()!,
                item.GetProperty("sqlSourceKind").GetString()!,
                item.GetProperty("textHash").GetString()!,
                item.GetProperty("queryShapeHash").GetString()!,
                item.TryGetProperty("operationName", out var operation) ? operation.GetString() : null,
                item.TryGetProperty("tableNames", out var tables) ? tables.GetString() : null,
                item.TryGetProperty("columnNames", out var columns) ? columns.GetString() : null))
            .ToArray();
    }

    private static string ReadUnsupportedSql(string name)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), "samples/sql-shape-fixtures/sql-shape-v1.json")));
        return document.RootElement.GetProperty("unsupportedCases")
            .EnumerateArray()
            .Where(item => item.GetProperty("name").GetString() == name)
            .Select(item => item.GetProperty("sql").GetString()!)
            .Single();
    }

    private static string FindRepoRoot()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (File.Exists(Path.Combine(current, "samples/sql-shape-fixtures/sql-shape-v1.json")))
            {
                return current;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        throw new DirectoryNotFoundException("Unable to find TraceMap repo root.");
    }

    private sealed record SqlShapeFixture(
        string Name,
        string Sql,
        string SqlSourceKind,
        string TextHash,
        string QueryShapeHash,
        string? OperationName,
        string? TableNames,
        string? ColumnNames);
}
