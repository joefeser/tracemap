using System.Globalization;
using System.Text.Json;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Tests;

// Recognizing SQL grammar does not prove the database engine. Only explicit checked-in
// evidence attributes a statement to PostgreSQL; shared grammar stays engine-unknown.
public sealed class SqlEngineAttributionTests
{
    private const string DeclaredPostgreSql = "-- tracemap-sql-context: engine=postgresql";

    // One statement per bounded DDL family. Only the enum and the dollar-quoted routine are
    // PostgreSQL-distinctive; every other statement is shared SQL grammar.
    private const string Families = """
        CREATE TABLE App.Orders (Id int, Status text, CONSTRAINT Orders_PK PRIMARY KEY (Id));
        ALTER TABLE App.Orders ADD COLUMN Amount int;
        ALTER TABLE App.Orders ADD CONSTRAINT Orders_UQ UNIQUE (Status);
        ALTER TABLE App.Orders DROP COLUMN Amount;
        ALTER TABLE App.Orders RENAME COLUMN Status TO State;
        ALTER TABLE App.Orders RENAME TO Purchases;
        DROP TABLE App.Purchases;
        CREATE UNIQUE INDEX Orders_Id ON App.Orders USING btree (Id DESC);
        CREATE TYPE App.Mood AS ENUM ('sad', 'ok');
        CREATE FUNCTION App.Total() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE TABLE App.Notes (Id int, Body text NOT NULL);
        """;

    private const string PortableDdl = """
        CREATE TABLE orders (
          id bigint,
          status text NOT NULL,
          total numeric(10,2)
        );
        CREATE INDEX orders_status_idx ON orders (status);
        ALTER TABLE orders ADD COLUMN archived_at timestamp;
        """;

    private static readonly HashSet<string> PostgreSqlSchemaRules =
    [
        RuleIds.DatabasePostgresSchemaMigration, RuleIds.DatabasePostgresSchemaMigrationGap,
        RuleIds.DatabasePostgresPermissionStatement, RuleIds.DatabasePostgresPermissionGap
    ];

    [Fact]
    public void Shared_grammar_projects_engine_unknown_facts_and_never_postgres()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "001_orders.sql", PortableDdl);

        var facts = Extract(temp.Path);

        Assert.DoesNotContain(facts, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        Assert.DoesNotContain(facts, fact => fact.RuleId.StartsWith("database.postgres.", StringComparison.Ordinal));
        Assert.All(facts, fact => Assert.True(fact.RuleId is RuleIds.DatabaseSqlSchemaMigration or RuleIds.DatabaseSqlSchemaMigrationGap, fact.RuleId));
        var file = Assert.Single(facts, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
        Assert.Equal(RuleIds.DatabaseSqlSchemaMigration, file.RuleId);
        Assert.Equal(EvidenceTiers.Tier2Structural, file.EvidenceTier);
        Assert.Equal(ScannerVersions.PostgresSchemaMigrationExtractor, file.Evidence.ExtractorVersion);
        // Generic operations, identities and spans survive; only the engine claim is gone.
        Assert.Equal("orders", Assert.Single(facts, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared).TargetSymbol);
        Assert.Equal(["archived_at", "id", "status", "total"], facts.Where(fact => fact.FactType == FactTypes.SqlSchemaColumnDeclared)
            .Select(fact => fact.Properties["columnName"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["create-table", "create-index", "add-column"], facts.Where(fact => fact.FactType == FactTypes.SqlMigrationOperation)
            .Select(fact => fact.Properties["operationKind"]).ToArray());
        var gap = Assert.Single(facts, fact => fact.FactType == FactTypes.AnalysisGap);
        Assert.Equal(RuleIds.DatabaseSqlSchemaMigrationGap, gap.RuleId);
        Assert.Equal("CreateTableClauseUnsupported", gap.Properties["classification"]);
        Assert.All(facts, fact =>
        {
            Assert.Equal("unknown", fact.Properties["engineFamily"]);
            Assert.Equal("unknown", fact.Properties["engineEvidence"]);
            // int, bigint, text, numeric and timestamp are common tokens and assume no vendor.
            Assert.False(fact.Properties.ContainsKey("dialectMarkers"), fact.FactType);
        });
        Assert.Contains("does not establish the engine", file.Properties["limitations"], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("directive")]
    [InlineData("sidecar")]
    [InlineData("pg-dump")]
    [InlineData("snapshot-directive")]
    public void Explicit_evidence_attributes_postgresql_without_changing_the_structure(string source)
    {
        var (sql, sidecar) = Attributed(source, Families);
        using var bare = new TempDirectory();
        using var attributed = new TempDirectory();
        Write(bare.Path, "families.sql", Families);
        Write(attributed.Path, "families.sql", sql);
        if (sidecar is not null) Write(attributed.Path, "families.sql" + SqlExecutionContextExtractor.SidecarSuffix, sidecar);

        var bareFacts = StatementFacts(Extract(bare.Path));
        var all = Extract(attributed.Path);
        var attributedFacts = StatementFacts(all);

        // Every statement-level fact keeps its identity, operation, hash and span.
        Assert.Equal(bareFacts.Count, attributedFacts.Count);
        Assert.NotEmpty(bareFacts);
        foreach (var bareFact in bareFacts)
        {
            var attributedFact = Assert.Single(attributedFacts, fact => Key(fact) == Key(bareFact));
            Assert.Equal(PostgreSqlSurface(bareFact.FactType), attributedFact.FactType);
            Assert.Equal(bareFact.TargetSymbol, attributedFact.TargetSymbol);
            Assert.Equal(bareFact.Evidence.SnippetHash, attributedFact.Evidence.SnippetHash);
            Assert.Equal(bareFact.EvidenceTier, attributedFact.EvidenceTier);
            Assert.Equal(bareFact.Evidence.EndLine - bareFact.Evidence.StartLine, attributedFact.Evidence.EndLine - attributedFact.Evidence.StartLine);
            foreach (var property in bareFact.Properties.Where(pair => pair.Key is not ("engineFamily" or "engineEvidence" or "dialectMarkers" or "limitations")))
                Assert.Equal(property.Value, attributedFact.Properties[property.Key]);
        }

        var expectedEvidence = source is "pg-dump" or "snapshot-directive" ? "format-control" : "declared";
        Assert.DoesNotContain(attributedFacts, fact => fact.FactType.StartsWith("Sql", StringComparison.Ordinal));
        Assert.All(attributedFacts, fact =>
        {
            Assert.Equal("postgresql", fact.Properties["engineFamily"]);
            Assert.Equal(expectedEvidence, fact.Properties["engineEvidence"]);
        });
        Assert.Contains(attributedFacts, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "app.orders");
        Assert.Contains(attributedFacts, fact => fact.FactType == FactTypes.PostgresSchemaEnumDeclared && fact.TargetSymbol == "app.mood");
        Assert.Contains(attributedFacts, fact => fact.FactType == FactTypes.PostgresSchemaRoutineDeclared && fact.TargetSymbol == "app.total");
        Assert.Contains(attributedFacts, fact => fact.FactType == FactTypes.PostgresMigrationOperation && fact.Properties["operationKind"] == "drop-table");
        var gap = Assert.Single(attributedFacts, fact => fact.FactType == FactTypes.AnalysisGap);
        Assert.Equal("CreateTableClauseUnsupported", gap.Properties["classification"]);

        // The evidence changes which surface carries the file, not the evidence hash.
        var bareFile = Assert.Single(Extract(bare.Path), fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
        var file = Assert.Single(all, fact => fact.FactType == FactTypes.PostgresMigrationFileDeclared);
        Assert.Equal(bareFile.Evidence.SnippetHash, file.Evidence.SnippetHash);
        Assert.Equal("postgresql", file.Properties["engineFamily"]);
        Assert.Equal(expectedEvidence, file.Properties["engineEvidence"]);
        Assert.DoesNotContain(all, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
    }

    [Theory]
    [InlineData("fx-01")]
    [InlineData("fx-02")]
    [InlineData("fx-03")]
    [InlineData("fx-04")]
    [InlineData("fx-05")]
    [InlineData("fx-06")]
    public void Package_adjacency_cannot_attribute_a_sql_file_to_postgresql(string fixture)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        var sqlFiles = Fixture(repo.Path, fixture);

        var facts = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path)).Facts;

        // A provider package, a central package version, a sibling project or a test project
        // are dependency hints. None of them owns a SQL file, so none of them attributes it.
        Assert.DoesNotContain(facts, fact => PostgreSqlSchemaRules.Contains(fact.RuleId));
        Assert.DoesNotContain(facts, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        Assert.Equal(sqlFiles, facts.Count(fact => fact.FactType == FactTypes.SqlMigrationFileDeclared));
        Assert.Equal(sqlFiles, facts.Count(fact => fact.FactType == FactTypes.SqlTextUsed));
        Assert.Equal(sqlFiles, facts.Count(fact => fact.FactType == FactTypes.QueryPatternDetected));
        Assert.Equal(sqlFiles, facts.Count(fact => fact.FactType == FactTypes.SqlSchemaTableDeclared && fact.TargetSymbol == "orders"));
    }

    [Fact]
    public void Invalid_shapes_under_a_provider_hint_never_become_structural_evidence()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Fixture(repo.Path, "fx-10");

        var schema = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path)).Facts.Where(IsSchemaEvidence).ToArray();

        Assert.DoesNotContain(schema, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        // CREATE TABLE t;, WITHOUT ROWID and bracketed T-SQL each stay a gap with no file fact.
        foreach (var (file, classification, markers) in new[]
                 {
                     ("001_no_columns.sql", "UnsupportedSchemaDdlShape", (string?)null),
                     ("002_without_rowid.sql", "UnsupportedSchemaDdlShape", "without-rowid"),
                     ("003_bracket_tsql.sql", "UnsupportedSchemaDdlShape", "bracket-identifier")
                 })
        {
            var gap = Assert.Single(schema, fact => fact.Evidence.FilePath.EndsWith(file, StringComparison.Ordinal));
            Assert.Equal(classification, gap.Properties["classification"]);
            Assert.Equal(markers, gap.Properties.GetValueOrDefault("dialectMarkers"));
            Assert.Equal("unknown", gap.Properties["engineFamily"]);
        }
        // Mixed supported and malformed input counts and hashes only the successes.
        var mixed = Assert.Single(schema, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
        Assert.EndsWith("004_mixed.sql", mixed.Evidence.FilePath, StringComparison.Ordinal);
        var operations = schema.Where(fact => fact.Evidence.FilePath == mixed.Evidence.FilePath && fact.FactType == FactTypes.SqlMigrationOperation).ToArray();
        Assert.Equal(["create-table", "add-column"], operations.Select(fact => fact.Properties["operationKind"]).ToArray());
        Assert.Equal(FactFactory.Hash(string.Join(";", operations.Select(fact => fact.Evidence.SnippetHash)), 32), mixed.Evidence.SnippetHash);
        // The unterminated CREATE TABLE swallows the bracketed line into one incomplete statement.
        var incomplete = Assert.Single(schema, fact => fact.Evidence.FilePath == mixed.Evidence.FilePath && fact.FactType == FactTypes.AnalysisGap);
        Assert.Equal("IncompleteDdlStatement", incomplete.Properties["classification"]);
    }

    [Fact]
    public void Distinctive_syntax_is_an_inference_and_never_an_attribution()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "distinctive.sql", """
            CREATE TYPE mood AS ENUM ('sad', 'ok');
            CREATE FUNCTION archive.move_batch(batch_size integer) RETURNS integer LANGUAGE sql AS $body$ SELECT batch_size $body$;
            CREATE EXTENSION IF NOT EXISTS pg_cron;
            SELECT id::text FROM orders WHERE name ILIKE 'sentinel-private';
            """);

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        Assert.DoesNotContain(schema, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        Assert.All(schema, fact => Assert.Equal("postgresql", fact.Properties["engineFamily"]));
        Assert.All(schema, fact => Assert.Equal("inferred-distinctive-syntax", fact.Properties["engineEvidence"]));
        Assert.Equal("pg-enum-type", Assert.Single(schema, fact => fact.FactType == FactTypes.SqlSchemaEnumDeclared).Properties["dialectMarkers"]);
        Assert.Equal("pg-dollar-quote", Assert.Single(schema, fact => fact.FactType == FactTypes.SqlSchemaRoutineDeclared).Properties["dialectMarkers"]);

        var candidates = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();
        Assert.Equal(["unknown-sql-step", "unknown-sql-step", "extension-setup", "validation-query"], candidates.Select(fact => fact.Properties["stepKind"]).ToArray());
        Assert.All(candidates, fact => Assert.Equal("postgresql", fact.Properties["engineFamily"]));
        Assert.All(candidates, fact => Assert.Equal("inferred-distinctive-syntax", fact.Properties["engineEvidence"]));
        var cast = Assert.Single(candidates, fact => fact.Properties["stepKind"] == "validation-query");
        Assert.Equal("pg-cast-operator,pg-ilike", cast.Properties["dialectMarkers"]);
        Assert.Equal("inferred", cast.Properties["contextClassification"]);
        // Coverage describes resolved context dimensions; the classification records that
        // the engine is inferred rather than declared.
        Assert.Equal("complete", cast.Properties["coverage"]);
        // No declaration exists, so the declared layer stays empty and nothing is attributed.
        Assert.DoesNotContain(context, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);
        Assert.DoesNotContain("sentinel-private", JsonSerializer.Serialize(context), StringComparison.Ordinal);
    }

    [Fact]
    public void Common_type_tokens_and_postgresql_array_or_identity_syntax_are_not_markers()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "common.sql", """
            CREATE TABLE t (id int, name text, created_at timestamp, note varchar(50), flag boolean, amount decimal(10,2), tags text[], code char(3));
            CREATE TABLE u (id int GENERATED ALWAYS AS IDENTITY (START WITH 1), payload json, scores int[3]);
            """);

        var facts = Extract(temp.Path);

        Assert.All(facts, fact => Assert.False(fact.Properties.ContainsKey("dialectMarkers"), fact.FactType));
        Assert.All(facts, fact => Assert.Equal("unknown", fact.Properties["engineFamily"]));
        Assert.Equal(["amount", "code", "created_at", "flag", "id", "name", "note", "tags"], facts
            .Where(fact => fact.FactType == FactTypes.SqlSchemaColumnDeclared && fact.Properties["tableName"] == "t")
            .Select(fact => fact.Properties["columnName"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Dialect_specific_statements_do_not_inherit_postgresql()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "tsql.sql", "SELECT TOP 10 [Id] FROM [dbo].[Orders] WITH (NOLOCK);\nCREATE TABLE dbo.Lines (Id int IDENTITY(1,1), Name nvarchar(80));\nGO\n");
        Write(temp.Path, "mysql.sql", "SELECT `id`, `name` FROM `orders` LIMIT 10;\n");
        Write(temp.Path, "sqlite.sql", "SELECT id FROM pragma_table_info('t');\n");

        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        var schema = Extract(temp.Path);

        var candidates = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();
        string Markers(string file, int line) => Assert.Single(candidates,
            fact => fact.Evidence.FilePath == file && fact.Evidence.StartLine == line).Properties["dialectMarkers"];
        Assert.Equal("bracket-identifier,table-hint,top-clause", Markers("tsql.sql", 1));
        // Trailing standalone GO on line 3 is a batch boundary, not a standalone SQL statement;
        // its go-batch-separator dialect marker stays attached to the batch it terminates.
        Assert.Equal("go-batch-separator,identity-column,tsql-type-token", Markers("tsql.sql", 2));
        Assert.DoesNotContain(candidates, fact => fact.Evidence.FilePath == "tsql.sql" && fact.Evidence.StartLine == 3);
        Assert.Equal("backtick-identifier", Markers("mysql.sql", 1));
        Assert.Equal("pragma-call", Markers("sqlite.sql", 1));
        Assert.All(candidates, fact => Assert.Equal("unknown", fact.Properties["engineFamily"]));
        Assert.All(candidates, fact => Assert.Equal("unknown", fact.Properties["engineEvidence"]));

        // The unquoted T-SQL table still yields its structure as engine-unknown evidence that
        // carries the conflicting markers, instead of a PostgreSQL table declaration.
        var table = Assert.Single(schema, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared);
        Assert.Equal("dbo.lines", table.TargetSymbol);
        Assert.Equal("go-batch-separator,identity-column,tsql-type-token", table.Properties["dialectMarkers"]);
        Assert.Equal("unknown", table.Properties["engineFamily"]);
        Assert.DoesNotContain(schema, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
    }

    public static TheoryData<string, string> DialectSyntaxWithItsMarker => new()
    {
        // The token, bracket or clause stands where its dialect defines it.
        { "CREATE TABLE dbo.lines (id int IDENTITY(1,1), name NVARCHAR(80), rv rowversion, ts DATETIME2(7));", "identity-column,tsql-type-token" },
        { "CREATE TABLE dbo.t (c rowversion NOT NULL, d NVARCHAR(10) NULL, e DATETIME2(7) PRIMARY KEY);", "tsql-type-token" },
        { "DECLARE @v NVARCHAR(50), @w rowversion;", "tsql-type-token" },
        { "DECLARE @buffer NVARCHAR;", "tsql-type-token" },
        { "CREATE PROCEDURE dbo.p @a NVARCHAR(200) OUTPUT AS SELECT 1;", "tsql-type-token" },
        { "SELECT CONVERT(NVARCHAR(50), x) FROM t;", "tsql-type-token" },
        { "SELECT CONVERT (NVARCHAR(50), x) FROM t;", "tsql-type-token" },
        { "CREATE FUNCTION dbo.label() RETURNS NVARCHAR(50) AS BEGIN RETURN NULL END;", "tsql-type-token" },
        { "CREATE TABLE t (id INTEGER PRIMARY KEY AUTOINCREMENT);", "auto-increment" },
        { "SELECT CAST(x AS NVARCHAR(50)) FROM t;", "tsql-type-token" },
        { "SELECT CAST(x AS uniqueidentifier) FROM t;", "tsql-type-token" },
        { "SELECT TRY_CAST(f(a, b) AS datetime2) FROM t;", "tsql-type-token" },
        { "DECLARE @x NVARCHAR = 'a';", "tsql-type-token" },
        { "SELECT TOP 10 [Id] FROM [dbo].[Orders] WITH (NOLOCK);", "bracket-identifier,table-hint,top-clause" },
        { "SELECT TOP @n * FROM [dbo].[Orders];", "bracket-identifier,top-clause" },
        { "SELECT DISTINCT TOP (10) PERCENT id FROM dbo.orders;", "top-clause" },
        { "SELECT TOP(10) * FROM dbo.orders;", "top-clause" },
        { "DELETE TOP(10) FROM dbo.orders;", "top-clause" },
        { "INSERT [dbo].[t] ([a]) VALUES (1);", "bracket-identifier" },
        { "UPDATE [dbo].[t] SET [a] = 1 WHERE [b] = 2;", "bracket-identifier" },
        { "DELETE FROM [dbo].[t] WHERE [a] = 1;", "bracket-identifier" },
        { "CREATE INDEX [ix] ON [dbo].[t] ([a]);", "bracket-identifier" },
        { "ALTER TABLE [dbo].[t] ADD [c] int;", "bracket-identifier" },
        { "EXEC [dbo].[proc];", "bracket-identifier" },
        { "USE [master];", "bracket-identifier" },
        { "WITH [c] AS (SELECT 1 AS x) SELECT x FROM [c];", "bracket-identifier" },
        { "CREATE TABLE m (id INT AUTO_INCREMENT PRIMARY KEY) ENGINE=InnoDB;", "auto-increment,engine-table-option" },
        { "ALTER TABLE m ENGINE=InnoDB;", "engine-table-option" },
        { "ALTER TABLE archive.m ENGINE=InnoDB;", "engine-table-option" },
        { "PRAGMA table_info(t);", "pragma-call" },
        { "SELECT * FROM sqlite_master WHERE name = pragma_table_info('t');", "pragma-call" },
        { "CREATE TABLE o (d DATE DEFAULT SYSDATE, n NUMBER(10), v VARCHAR2(10));", "oracle-type-token" },
        // Each Oracle token on its own, so no token hides behind another.
        { "CREATE TABLE o (n NUMBER(10));", "oracle-type-token" },
        { "ALTER TABLE o MODIFY n NUMBER(10,2);", "oracle-type-token" },
        { "CREATE TABLE o (v VARCHAR2(10));", "oracle-type-token" },
        { "CREATE TABLE o (d DATE DEFAULT SYSDATE);", "oracle-type-token" }
    };

    [Theory]
    [MemberData(nameof(DialectSyntaxWithItsMarker))]
    public void Conflict_markers_come_only_from_the_syntax_that_defines_them(string statement, string expected)
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "statement.sql", statement + "\n");

        var candidate = Assert.Single(SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path)),
            fact => fact.FactType == FactTypes.SqlExecutionContextCandidate);

        Assert.Equal(expected, candidate.Properties["dialectMarkers"]);
    }

    [Theory]
    [InlineData("ASC")]
    [InlineData("ON CONFLICT REPLACE")]
    [InlineData("ASC ON CONFLICT IGNORE")]
    public void Sqlite_primary_key_options_still_conflict_with_declared_postgresql(string options)
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "t.sql", WithDeclaredEngine($"CREATE TABLE t (id INTEGER PRIMARY KEY {options} AUTOINCREMENT);\n"));
        var facts = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        Assert.Contains(facts, fact => fact.Properties.GetValueOrDefault("gapKind") == "declared-engine-syntax-conflict");
    }

    public static TheoryData<string, string> NamesThatResembleDialectTokens => new()
    {
        // The statement, and the marker its plain PostgreSQL names would otherwise resemble.
        { "CREATE TABLE public.orders (id int, rowversion bigint);", "tsql-type-token" },
        { "CREATE TABLE public.orders (code nchar(10));", "tsql-type-token" },
        { "CREATE TABLE public.orders (id int, auto_increment bigint);", "auto-increment" },
        { "CREATE TABLE public.orders (autoincrement bigint);", "auto-increment" },
        { "SELECT auto_increment FROM t;", "auto-increment" },
        { "SELECT rowversion FROM public.orders;", "tsql-type-token" },
        { "SELECT id rowversion FROM public.orders;", "tsql-type-token" },
        { "CREATE VIEW v AS SELECT id nvarchar FROM public.orders;", "tsql-type-token" },
        { "CREATE TABLE o (sysdate timestamp, varchar2 text, number numeric);", "oracle-type-token" },
        { "SELECT sysdate FROM o;", "oracle-type-token" },
        { "CREATE TABLE t (nums int[], idx int, item int GENERATED ALWAYS AS (nums [idx]) STORED);", "bracket-identifier" },
        { "SELECT nums[idx], nums [idx] FROM t;", "bracket-identifier" },
        { "CREATE TABLE cars (engine text);", "engine-table-option" },
        { "SELECT * FROM cars WHERE engine = 'v6';", "engine-table-option" },
        { "UPDATE jobs SET engine = 'pg';", "engine-table-option" },
        { "SELECT top FROM jobs;", "top-clause" },
        { "UPDATE top SET y = 0;", "top-clause" },
        { "CREATE TABLE headers (pragma text);", "pragma-call" },
        { "SELECT pragma FROM headers;", "pragma-call" },
        // The same tokens as PostgreSQL object names, in the clauses that follow a name.
        { "CREATE DOMAIN rowversion AS bigint;", "tsql-type-token" },
        { "ALTER TABLE ONLY rowversion ADD COLUMN amount numeric;", "tsql-type-token" },
        { "CREATE INDEX nvarchar ON public.orders (id);", "tsql-type-token" },
        { "CREATE SEQUENCE rowversion START 1;", "tsql-type-token" },
        { "CREATE VIEW nvarchar AS SELECT 1 AS id;", "tsql-type-token" },
        { "CREATE POLICY rowversion ON public.orders USING (true);", "tsql-type-token" },
        { "ALTER TABLE public.orders RENAME TO nvarchar;", "tsql-type-token" },
        { "SELECT number(x) FROM t;", "oracle-type-token" },
        { "CREATE FUNCTION number(n numeric) RETURNS numeric;", "oracle-type-token" },
        { "CREATE TABLE t (d timestamp DEFAULT sysdate());", "oracle-type-token" },
        { "SELECT CAST(x AS text) FROM t;", "tsql-type-token" },
        { "SELECT (SELECT max(y) AS nvarchar) FROM t;", "tsql-type-token" },
        { "SELECT t.nums [i] FROM t;", "bracket-identifier" },
        { "CREATE AGGREGATE number(base) (sfunc = numeric_add, stype = numeric);", "oracle-type-token" },
        { "CREATE TABLE archive.engine (id int);", "engine-table-option" }
    };

    // Shapes whose markers are deliberately not read, or misread, because the same text is valid
    // PostgreSQL. Each one is a documented limit of the marker rules, pinned here.
    public static TheoryData<string, string> DocumentedMarkerLimits => new()
    {
        { "SELECT SYSDATE FROM dual;", "" },
        { "INSERT INTO o (d) VALUES (SYSDATE);", "" },
        { "SELECT COUNT(*) [Total] FROM dbo.orders;", "" },
        { "SELECT top (n) FROM t;", "top-clause" }
    };

    [Theory]
    [MemberData(nameof(DocumentedMarkerLimits))]
    public void Documented_marker_limits_stay_as_documented(string statement, string expected)
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "statement.sql", statement + "\n");

        var candidate = Assert.Single(SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path)),
            fact => fact.FactType == FactTypes.SqlExecutionContextCandidate);

        if (expected.Length == 0)
        {
            Assert.False(candidate.Properties.ContainsKey("dialectMarkers"), JsonSerializer.Serialize(candidate.Properties));
        }
        else
        {
            Assert.Equal(expected, candidate.Properties["dialectMarkers"]);
        }
    }

    [Theory]
    [MemberData(nameof(NamesThatResembleDialectTokens))]
    public void Names_that_resemble_dialect_tokens_are_not_markers(string statement, string resemblingMarker)
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "statement.sql", statement + "\n");

        var candidate = Assert.Single(SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path)),
            fact => fact.FactType == FactTypes.SqlExecutionContextCandidate);

        Assert.DoesNotContain(resemblingMarker, JsonSerializer.Serialize(candidate.Properties), StringComparison.Ordinal);
        Assert.False(candidate.Properties.ContainsKey("dialectMarkers"), JsonSerializer.Serialize(candidate.Properties));
    }

    [Theory]
    [InlineData("directive")]
    [InlineData("sidecar")]
    [InlineData("pg-dump")]
    [InlineData("snapshot-directive")]
    public void Explicit_postgresql_evidence_survives_names_that_resemble_dialect_tokens(string source)
    {
        using var temp = new TempDirectory();
        var expectedEvidence = source is "pg-dump" or "snapshot-directive" ? "format-control" : "declared";
        var statements = NamesThatResembleDialectTokens.Select(row => (string)row[0]).ToArray();
        for (var index = 0; index < statements.Length; index++)
        {
            var (sql, sidecar) = Attributed(source, statements[index]);
            Write(temp.Path, $"case{index}.sql", sql + "\n");
            if (sidecar is not null) Write(temp.Path, $"case{index}.sql" + SqlExecutionContextExtractor.SidecarSuffix, sidecar);
        }

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        // Explicit evidence is not overridden by a name that happens to equal another dialect's token:
        // every file, statement and declaration stays PostgreSQL evidence with no conflict recorded.
        // Whatever DDL family the extractor projects, it is projected on the PostgreSQL surface only.
        Assert.Contains(schema, fact => fact.FactType == FactTypes.PostgresMigrationFileDeclared);
        Assert.DoesNotContain(schema, fact => fact.RuleId.StartsWith("database.sql.", StringComparison.Ordinal));
        Assert.DoesNotContain(schema, fact => fact.Properties.ContainsKey("dialectMarkers"));
        Assert.DoesNotContain(schema, fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict");
        Assert.DoesNotContain(schema, fact => fact.Properties.GetValueOrDefault("engineFamily", "postgresql") != "postgresql");
        Assert.DoesNotContain(schema, fact => !IsFileLevel(fact)
            && fact.Properties.GetValueOrDefault("engineEvidence", expectedEvidence) != expectedEvidence);

        // A directive or a sidecar declares the engine of every statement; a format control
        // attributes the statement itself. Neither records a marker.
        var declared = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared).ToArray();
        Assert.Equal(source is "pg-dump" or "snapshot-directive" ? 0 : statements.Length, declared.Length);
        Assert.All(declared, fact =>
        {
            Assert.Equal("postgresql", fact.Properties["engineFamily"]);
            Assert.Equal("declared", fact.Properties["engineEvidence"]);
            Assert.Equal("declared", fact.Properties["contextClassification"]);
        });
        var candidates = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();
        Assert.Equal(statements.Length, candidates.Length);
        Assert.All(candidates, fact => Assert.Equal(expectedEvidence == "format-control" ? "postgresql" : "unknown", fact.Properties["engineFamily"]));
        Assert.DoesNotContain(context, fact => fact.Properties.ContainsKey("dialectMarkers"));
        Assert.DoesNotContain(context, fact => fact.Properties.GetValueOrDefault("gapKind") == "declared-engine-syntax-conflict");
    }

    [Theory]
    [InlineData("directive")]
    [InlineData("sidecar")]
    public void A_declared_wildcard_engine_cannot_conflict_with_any_syntax(string layer)
    {
        using var temp = new TempDirectory();
        const string statements = "CREATE TABLE dbo.Lines (Id int IDENTITY(1,1), Name nvarchar(80));\nCREATE TABLE m (id INT AUTO_INCREMENT PRIMARY KEY) ENGINE=InnoDB;\nPRAGMA table_info(t);\n";
        Write(temp.Path, "wildcard.sql", layer == "directive" ? WithEngine("unknown", statements) : statements);
        if (layer == "sidecar")
        {
            Write(temp.Path, "wildcard.sql" + SqlExecutionContextExtractor.SidecarSuffix,
                Sidecar(("1", "unknown"), ("2", "unknown"), ("3", "unknown")));
        }
        // Control: the same statements under a declared PostgreSQL engine do conflict.
        Write(temp.Path, "postgresql.sql", WithDeclaredEngine(statements));

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        // `engine=unknown` names no engine, so no syntax can disagree with it. The declaration
        // is still a declaration: the statements stay engine-unknown and keep their markers.
        // A sidecar-sourced declaration carries the sidecar as its evidence path.
        var wildcard = context.Where(fact => fact.Evidence.FilePath.StartsWith("wildcard.sql", StringComparison.Ordinal)).ToArray();
        var declared = wildcard.Where(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared).ToArray();
        Assert.Equal(3, declared.Length);
        Assert.All(declared, fact =>
        {
            Assert.Equal("unknown", fact.Properties["engineFamily"]);
            Assert.Equal("declared", fact.Properties["engineEvidence"]);
            Assert.Equal("declared", fact.Properties["contextClassification"]);
        });
        Assert.DoesNotContain(wildcard, fact => fact.Properties.GetValueOrDefault("gapKind") == "declared-engine-syntax-conflict");
        Assert.Equal(3, context.Count(fact => fact.Evidence.FilePath == "postgresql.sql"
            && fact.Properties.GetValueOrDefault("gapKind") == "declared-engine-syntax-conflict"));

        var wildcardSchema = schema.Where(fact => fact.Evidence.FilePath == "wildcard.sql").ToArray();
        Assert.Contains(wildcardSchema, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
        Assert.DoesNotContain(wildcardSchema, fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict");
        Assert.DoesNotContain(wildcardSchema, fact => fact.RuleId.StartsWith("database.postgres.", StringComparison.Ordinal));
        var lines = Assert.Single(wildcardSchema, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared && fact.TargetSymbol == "dbo.lines");
        Assert.Equal("identity-column,tsql-type-token", lines.Properties["dialectMarkers"]);
        // The schema extractor evaluates DDL only, so the PRAGMA statement has no schema conflict.
        Assert.Equal(2, schema.Count(fact => fact.Evidence.FilePath == "postgresql.sql"
            && fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict"));
    }

    [Fact]
    public void Contradicting_explicit_layers_never_attribute_an_engine()
    {
        var markers = new[] { "identity-column" };

        var contradicted = SqlEngineEvidence.Assess(new SqlEngineEvidence.ExplicitEngine(SqlEngineEvidence.PostgreSQL, Valid: false), "pg-dump", markers);

        Assert.Equal(SqlEngineEvidence.Unknown, contradicted.EngineFamily);
        Assert.Equal(SqlEngineEvidence.Conflicting, contradicted.Evidence);
        Assert.Equal(markers, contradicted.ConflictMarkers);
        Assert.False(contradicted.IsAttributed);
        // Controls for the weaker layers an invalid declaration must not fall through to, and
        // for the wildcard that cannot disagree with any syntax.
        var valid = SqlEngineEvidence.Assess(new SqlEngineEvidence.ExplicitEngine(SqlEngineEvidence.PostgreSQL, Valid: true), "pg-dump", markers);
        Assert.Equal((SqlEngineEvidence.PostgreSQL, SqlEngineEvidence.Declared), (valid.EngineFamily, valid.Evidence));
        Assert.True(valid.DeclaredEngineNeedsReview);
        var format = SqlEngineEvidence.Assess(explicitEngine: null, "pg-dump", []);
        Assert.Equal((SqlEngineEvidence.PostgreSQL, SqlEngineEvidence.FormatControl), (format.EngineFamily, format.Evidence));
        var wildcard = SqlEngineEvidence.Assess(new SqlEngineEvidence.ExplicitEngine(SqlEngineEvidence.Unknown, Valid: true), null, markers);
        Assert.Equal((SqlEngineEvidence.Unknown, SqlEngineEvidence.Declared), (wildcard.EngineFamily, wildcard.Evidence));
        Assert.False(wildcard.DeclaredEngineNeedsReview);
    }

    [Fact]
    public void Format_controls_attribute_postgresql_but_mixed_markers_stay_unresolved()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "dump.sql", "-- PostgreSQL database dump\n" + PortableDdl);
        Write(temp.Path, "snapshot.sql", "-- tracemap-postgres-schema-snapshot: v1\n" + PortableDdl);
        Write(temp.Path, "mixed.sql", "-- PostgreSQL database dump\nCREATE TABLE dbo.Orders (Id int IDENTITY(1,1), Name nvarchar(80));\n");
        Write(temp.Path, "literal.sql", "SELECT '-- PostgreSQL database dump';\n" + PortableDdl);
        Write(temp.Path, "block.sql", "/*\n-- PostgreSQL database dump\n*/\n" + PortableDdl);

        var facts = Extract(temp.Path);

        Assert.Equal(2, facts.Count(fact => fact.FactType == FactTypes.PostgresMigrationFileDeclared));
        Assert.All(facts.Where(fact => fact.Evidence.FilePath is "dump.sql" or "snapshot.sql"), fact =>
        {
            Assert.Equal("postgresql", fact.Properties["engineFamily"]);
            Assert.Equal("format-control", fact.Properties["engineEvidence"]);
        });
        Assert.Equal("pg-dump", Assert.Single(facts, fact => fact.Evidence.FilePath == "dump.sql" && fact.FactType == FactTypes.PostgresSchemaSnapshotDeclared).Properties["snapshotFormat"]);
        Assert.Equal("tracemap-directive-v1", Assert.Single(facts, fact => fact.Evidence.FilePath == "snapshot.sql" && fact.FactType == FactTypes.PostgresSchemaSnapshotDeclared).Properties["snapshotFormat"]);

        // The dump header is file-level format evidence, but a statement the header's engine
        // rejects stays unresolved: engine unknown, structure retained, conflict recorded.
        var mixed = facts.Where(fact => fact.Evidence.FilePath == "mixed.sql").ToArray();
        Assert.Contains(mixed, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared && fact.Properties["engineFamily"] == "unknown");
        var table = Assert.Single(mixed, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared);
        Assert.Equal("dbo.orders", table.TargetSymbol);
        Assert.Equal("conflicting", table.Properties["engineEvidence"]);
        var conflict = Assert.Single(mixed, fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict");
        Assert.Equal(RuleIds.DatabaseSqlSchemaMigrationGap, conflict.RuleId);
        Assert.Equal("identity-column,tsql-type-token", conflict.Properties["dialectMarkers"]);
        Assert.Contains(mixed, fact => fact.FactType == FactTypes.PostgresSchemaSnapshotDeclared);

        // A marker inside a string literal or a block comment is not an active format control.
        var fileFacts = facts.Where(fact => fact.FactType is FactTypes.SqlMigrationFileDeclared or FactTypes.PostgresMigrationFileDeclared)
            .ToDictionary(fact => fact.Evidence.FilePath, fact => fact.FactType, StringComparer.Ordinal);
        Assert.Equal(FactTypes.SqlMigrationFileDeclared, fileFacts["literal.sql"]);
        Assert.Equal(FactTypes.SqlMigrationFileDeclared, fileFacts["block.sql"]);
        Assert.All(facts.Where(fact => fact.Evidence.FilePath is "literal.sql" or "block.sql"), fact => Assert.Equal("unknown", fact.Properties["engineFamily"]));
    }

    [Fact]
    public void Declared_engine_wins_over_conflicting_syntax_with_a_review_diagnostic()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "001_explicit.sql", $"""
            {DeclaredPostgreSql}
            CREATE TABLE [dbo].[Orders] ([Id] int IDENTITY(1,1) NOT NULL, [Total] decimal(18,2) NULL);
            {DeclaredPostgreSql}
            CREATE TABLE dbo.Lines (Id int IDENTITY(1,1), Name nvarchar(80));
            """);
        Write(temp.Path, "002_hint_only.sql", "CREATE TABLE dbo.Lines (Id int IDENTITY(1,1), Name nvarchar(80));\n");

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        // A valid scoped declaration decides the engine even where the syntax disagrees.
        var table = Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared);
        Assert.Equal("001_explicit.sql", table.Evidence.FilePath);
        Assert.Equal("dbo.lines", table.TargetSymbol);
        Assert.Equal("postgresql", table.Properties["engineFamily"]);
        Assert.Equal("declared", table.Properties["engineEvidence"]);
        Assert.Equal("identity-column,tsql-type-token", table.Properties["dialectMarkers"]);
        var conflicts = schema.Where(fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict").ToArray();
        Assert.Equal(2, conflicts.Length);
        Assert.All(conflicts, fact => Assert.Equal(RuleIds.DatabasePostgresSchemaMigrationGap, fact.RuleId));
        // No declaration rescues a failed parse: bracketed T-SQL stays a gap, not a table.
        Assert.Contains(schema, fact => fact.Evidence.StartLine == 2 && fact.Properties.GetValueOrDefault("classification") == "UnsupportedSchemaDdlShape");
        Assert.DoesNotContain(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "orders");
        // Without the declaration the identical statement is engine-unknown and unconflicted.
        var hinted = schema.Where(fact => fact.Evidence.FilePath == "002_hint_only.sql").ToArray();
        Assert.Equal("unknown", Assert.Single(hinted, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared).Properties["engineFamily"]);
        Assert.DoesNotContain(hinted, fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict");
        Assert.DoesNotContain(hinted, fact => fact.RuleId.StartsWith("database.postgres.", StringComparison.Ordinal));

        var diagnostics = context.Where(fact => fact.Properties.GetValueOrDefault("gapKind") == "declared-engine-syntax-conflict").ToArray();
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, fact => Assert.Equal("conflicting", fact.Properties["contextClassification"]));
        Assert.All(diagnostics, fact => Assert.Equal("001_explicit.sql", fact.Evidence.FilePath));
        // The diagnostic names the engine that was declared and the markers that disagree with it.
        Assert.All(diagnostics, fact =>
        {
            Assert.Equal("postgresql", fact.Properties["engineFamily"]);
            Assert.Equal("declared", fact.Properties["engineEvidence"]);
            Assert.Contains("identity-column", fact.Properties["dialectMarkers"]);
        });
        Assert.Contains(diagnostics, fact => fact.Properties["dialectMarkers"] == "bracket-identifier,identity-column");
        // An engine-unknown gap says so instead of carrying no engine at all.
        var unknownEngineGaps = context.Where(fact => fact.Evidence.FilePath == "002_hint_only.sql"
            && fact.Properties.GetValueOrDefault("gapKind") == "missing-context-evidence").ToArray();
        Assert.NotEmpty(unknownEngineGaps);
        Assert.All(unknownEngineGaps, fact =>
        {
            Assert.Equal("unknown", fact.Properties["engineFamily"]);
            Assert.Equal("unknown", fact.Properties["engineEvidence"]);
        });
        Assert.Contains(unknownEngineGaps, fact => fact.Properties["dialectMarkers"] == "identity-column,tsql-type-token");
        var declared = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared).ToArray();
        Assert.Equal(2, declared.Length);
        Assert.All(declared, fact =>
        {
            Assert.Equal("postgresql", fact.Properties["engineFamily"]);
            Assert.Equal("declared", fact.Properties["engineEvidence"]);
            Assert.Equal("declared", fact.Properties["contextClassification"]);
        });
    }

    [Fact]
    public void Unsupported_or_withdrawn_explicit_engines_stay_unresolved()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "unsupported.sql", "-- tracemap-sql-context: engine=sql-server\n" + PortableDdl);
        Write(temp.Path, "sidecar_unknown.sql", DeclaredPostgreSql + "\nCREATE TABLE b (id int);\n");
        Write(temp.Path, "sidecar_unknown.sql" + SqlExecutionContextExtractor.SidecarSuffix, Sidecar(("1", "unknown")));

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        var gaps = context.Where(fact => fact.FactType == FactTypes.AnalysisGap).ToArray();

        // A value outside the closed vocabulary is not valid intent. An explicit sidecar
        // "unknown" has precedence over the directive, so the engine simply stays unknown.
        Assert.Contains(gaps, fact => fact.Properties.GetValueOrDefault("gapKind") == "invalid-context-directive");
        Assert.DoesNotContain(context, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared
            && fact.Evidence.FilePath == "unsupported.sql");
        Assert.Equal("unknown", Assert.Single(context, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared).Properties["engineFamily"]);
        Assert.DoesNotContain("sql-server", JsonSerializer.Serialize(context), StringComparison.Ordinal);
        // None of the three files earns a PostgreSQL file, schema or operation fact.
        Assert.DoesNotContain(schema, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        Assert.Equal(2, schema.Count(fact => fact.FactType == FactTypes.SqlMigrationFileDeclared));
        Assert.All(schema, fact => Assert.Equal("unknown", fact.Properties["engineFamily"]));
    }

    [Fact]
    public void A_declaration_scopes_to_exactly_the_statement_it_precedes()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "scoped.sql", $"{DeclaredPostgreSql}\nCREATE TABLE a (id int);\nCREATE TABLE b (id int);\n");
        Write(temp.Path, "sidecar.sql", PortableDdl);
        Write(temp.Path, "sidecar.sql" + SqlExecutionContextExtractor.SidecarSuffix, Sidecar(("1", "postgresql"), ("3", "postgresql")));

        var facts = Extract(temp.Path);

        Assert.Equal("a", Assert.Single(facts, fact => fact.Evidence.FilePath == "scoped.sql" && fact.FactType == FactTypes.PostgresSchemaTableDeclared).TargetSymbol);
        Assert.Equal("b", Assert.Single(facts, fact => fact.Evidence.FilePath == "scoped.sql" && fact.FactType == FactTypes.SqlSchemaTableDeclared).TargetSymbol);
        var scopedFile = Assert.Single(facts, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared && fact.TargetSymbol == "scoped.sql");
        Assert.Equal("unknown", scopedFile.Properties["engineFamily"]);
        Assert.Equal("declared,unknown", scopedFile.Properties["engineEvidence"]);
        // Only the ordinals the sidecar declares are attributed.
        Assert.Equal(FactTypes.PostgresSchemaTableDeclared, Assert.Single(facts, fact => fact.Evidence.FilePath == "sidecar.sql" && fact.FactType is FactTypes.PostgresSchemaTableDeclared or FactTypes.SqlSchemaTableDeclared).FactType);
        CodeFact Operation(string kind) => Assert.Single(facts, fact => fact.Evidence.FilePath == "sidecar.sql"
            && fact.FactType is (FactTypes.SqlMigrationOperation or FactTypes.PostgresMigrationOperation)
            && fact.Properties.GetValueOrDefault("operationKind") == kind);
        Assert.Equal(FactTypes.PostgresMigrationOperation, Operation("add-column").FactType);
        Assert.Equal(FactTypes.SqlMigrationOperation, Operation("create-index").FactType);
    }

    [Fact]
    public void A_directive_that_scopes_no_statement_is_reported_not_ignored()
    {
        using var temp = new TempDirectory();
        // A directive applies only to the statement that starts on the next line: a blank line
        // detaches the first one, and in a stack only the bottom line reaches the statement.
        Write(temp.Path, "detached.sql", $"{DeclaredPostgreSql}\n\nCREATE TABLE a (id int);\n");
        Write(temp.Path, "stacked.sql", $"{DeclaredPostgreSql}\n{DeclaredPostgreSql.Replace("postgresql", "unknown", StringComparison.Ordinal)}\nCREATE TABLE b (id int);\n");

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        Assert.Equal(FactTypes.SqlSchemaTableDeclared, Assert.Single(schema, fact => (fact.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared) && fact.TargetSymbol == "a").FactType);
        // The adjacent line declared an explicit unknown, so the statement is declared and unknown.
        var bTable = Assert.Single(schema, fact => (fact.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared) && fact.TargetSymbol == "b");
        Assert.Equal(FactTypes.SqlSchemaTableDeclared, bTable.FactType);
        Assert.Equal("unknown", bTable.Properties["engineFamily"]);
        Assert.Equal("declared", bTable.Properties["engineEvidence"]);
        var unattached = context.Where(fact => fact.Properties.GetValueOrDefault("gapKind") == "unattached-context-directive").ToArray();
        Assert.Equal(2, unattached.Length);
        Assert.Equal(1, Assert.Single(unattached, fact => fact.Evidence.FilePath == "detached.sql").Evidence.StartLine);
        // The upper line of the stack declared PostgreSQL and reached nothing; say so.
        var stacked = Assert.Single(unattached, fact => fact.Evidence.FilePath == "stacked.sql");
        Assert.Equal(1, stacked.Evidence.StartLine);
        Assert.Equal(RuleIds.DatabaseSqlContextGap, stacked.RuleId);
        Assert.Equal(EvidenceTiers.Tier4Unknown, stacked.EvidenceTier);
        Assert.Equal("reduced", stacked.Properties["coverage"]);
    }

    [Fact]
    public void Declarations_in_a_file_without_statements_are_reported_not_ignored()
    {
        using var temp = new TempDirectory();
        // No statement exists to carry a declaration, so each declaration reaches nothing.
        Write(temp.Path, "declared.sql", $"{DeclaredPostgreSql}\n-- nothing to scope yet\n");
        Write(temp.Path, "invalid.sql", "-- tracemap-sql-context: engine=sql-server\n");
        Write(temp.Path, "sidecar.sql", $"{DeclaredPostgreSql}\n");
        Write(temp.Path, "sidecar.sql" + SqlExecutionContextExtractor.SidecarSuffix, """{"schemaVersion":"bogus"}""");
        Write(temp.Path, "empty.sql", "\n");

        var facts = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        CodeFact Gap(string file, string kind) => Assert.Single(facts, fact => fact.Evidence.FilePath == file && fact.Properties.GetValueOrDefault("gapKind") == kind);
        var declared = Gap("declared.sql", "unattached-context-directive");
        Assert.Equal(1, declared.Evidence.StartLine);
        Assert.Equal("reduced", declared.Properties["coverage"]);
        Gap("invalid.sql", "invalid-context-directive");
        Gap("sidecar.sql", "unattached-context-directive");
        Gap("sidecar.sql" + SqlExecutionContextExtractor.SidecarSuffix, "invalid-context-sidecar");
        Assert.DoesNotContain(facts, fact => fact.Evidence.FilePath == "empty.sql");
        Assert.All(facts, fact => Assert.Equal(RuleIds.DatabaseSqlContextGap, fact.RuleId));
        Assert.DoesNotContain(facts, fact => fact.FactType != FactTypes.AnalysisGap);
    }

    [Fact]
    public void A_directive_trailing_another_statement_does_not_reach_the_next_one()
    {
        using var temp = new TempDirectory();
        // The directive shares its line with the end of the previous statement, so it is not
        // on its own line immediately before the next statement's first token.
        Write(temp.Path, "trailing.sql", $"CREATE TABLE a (id int); {DeclaredPostgreSql}\nCREATE TABLE b (id int);\n");

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        var bTable = Assert.Single(schema, fact => fact.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "b");
        Assert.Equal(FactTypes.SqlSchemaTableDeclared, bTable.FactType);
        Assert.Equal("unknown", bTable.Properties["engineFamily"]);
        var gap = Assert.Single(context, fact => fact.Properties.GetValueOrDefault("gapKind") == "unattached-context-directive");
        Assert.Equal(1, gap.Evidence.StartLine);
    }

    [Fact]
    public void A_directive_reaches_only_the_first_statement_on_the_next_line()
    {
        using var temp = new TempDirectory();
        // The second statement starts on the same line, after the first one ends there.
        Write(temp.Path, "shared.sql", $"{DeclaredPostgreSql}\nCREATE TABLE a (id int); CREATE TABLE b (id int);\n");

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        CodeFact Table(string name) => Assert.Single(schema, fact => fact.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == name);
        Assert.Equal(FactTypes.PostgresSchemaTableDeclared, Table("a").FactType);
        Assert.Equal(FactTypes.SqlSchemaTableDeclared, Table("b").FactType);
        Assert.Equal("postgresql", Assert.Single(context, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared).Properties["engineFamily"]);
        Assert.DoesNotContain(context, fact => fact.Properties.GetValueOrDefault("gapKind") == "unattached-context-directive");
    }

    [Fact]
    public void A_batch_separator_marker_comes_only_from_sql_structure()
    {
        using var temp = new TempDirectory();
        // GO inside a block comment or a literal is text, not a batch separator.
        Write(temp.Path, "commented.sql", "-- PostgreSQL database dump\nCREATE TABLE a (id int /* multi\nGO\nline */);\nSELECT 'line\nGO\nline' AS note;\n");
        // A line that holds nothing but GO is a batch separator PostgreSQL does not accept.
        Write(temp.Path, "separator.sql", "-- PostgreSQL database dump\nCREATE TABLE b (id int);\nGO\nSELECT 1;\n");

        var schema = Extract(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        var commented = schema.Where(fact => fact.Evidence.FilePath == "commented.sql").ToArray();
        Assert.Equal("format-control", Assert.Single(commented, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared).Properties["engineEvidence"]);
        Assert.DoesNotContain(commented, fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict");
        Assert.DoesNotContain(context, fact => fact.Evidence.FilePath == "commented.sql" && fact.Properties.GetValueOrDefault("dialectMarkers")?.Contains("go-batch-separator", StringComparison.Ordinal) == true);

        // Standalone GO on line 3 splits the batch; SELECT 1; starts on line 4 and keeps
        // the go-batch-separator conflict marker while being classified on its own text.
        var separator = Assert.Single(context, fact => fact.FactType == FactTypes.SqlExecutionContextCandidate && fact.Evidence.FilePath == "separator.sql" && fact.Evidence.StartLine == 4);
        Assert.Equal("validation-query", separator.Properties["stepKind"]);
        Assert.Equal("go-batch-separator", separator.Properties["dialectMarkers"]);
        Assert.Equal("unknown", separator.Properties["engineFamily"]);
        Assert.Equal("conflicting", separator.Properties["engineEvidence"]);
        Assert.Equal("postgresql", Assert.Single(context, fact => fact.FactType == FactTypes.SqlExecutionContextCandidate && fact.Evidence.FilePath == "separator.sql" && fact.Evidence.StartLine == 2).Properties["engineFamily"]);
    }

    [Fact]
    public void Portable_statement_kinds_keep_safety_evidence_without_an_engine()
    {
        using var temp = new TempDirectory();
        const string report = """
            SELECT id, status FROM orders WHERE status = 'sentinel-status';
            DROP TABLE IF EXISTS audit_old;
            GRANT SELECT, INSERT ON TABLE orders TO app_writer;
            DELETE FROM orders WHERE status = 'archived';
            SHOW server_version;
            TRUNCATE TABLE staging;
            """;
        Write(temp.Path, "report.sql", report);

        var facts = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        var candidates = facts.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();

        Assert.Equal(["validation-query", "destructive-operation", "grant-permission", "destructive-operation", "validation-query", "destructive-operation"],
            candidates.Select(fact => fact.Properties["stepKind"]).ToArray());
        Assert.All(candidates, fact => Assert.Equal("unknown", fact.Properties["engineFamily"]));
        Assert.All(candidates, fact => Assert.Equal("unknown", fact.Properties["engineEvidence"]));
        Assert.All(candidates, fact => Assert.Equal("reduced", fact.Properties["coverage"]));
        // Stop conditions and capability requirements are safety evidence, not engine claims.
        Assert.All(candidates.Where(fact => fact.Properties["stepKind"] == "destructive-operation"), fact =>
        {
            Assert.Contains("owner-review", fact.Properties["stopConditions"].Split(';'), StringComparer.Ordinal);
            Assert.Equal("destructive-operation-review", fact.Properties["requiredCapabilities"]);
        });
        Assert.Equal("validate-state", candidates[0].Properties["requiredCapabilities"]);
        Assert.Contains("verify-active-connection", candidates[0].Properties["stopConditions"].Split(';'), StringComparer.Ordinal);
        // The query hash is retained and never carries the literal.
        Assert.Equal(FactFactory.Hash(SqlExecutionContextExtractor.SplitStatements(report)[0].StructuralText, 32), candidates[0].Properties["statementShapeHash"]);
        Assert.DoesNotContain("sentinel-status", JsonSerializer.Serialize(facts), StringComparison.Ordinal);
        // The unknown engine stays visible instead of being hidden by a recognized shape.
        Assert.Equal(6, facts.Count(fact => fact.Properties.GetValueOrDefault("gapKind") == "missing-context-evidence"));

        var permission = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePermissionDeclared);
        Assert.Equal(RuleIds.DatabaseSqlPermissionStatement, permission.RuleId);
        Assert.Equal("unknown", permission.Properties["engineFamily"]);
        Assert.Equal("grant", permission.Properties["actionKind"]);
        Assert.Equal("table-access", permission.Properties["capabilityCode"]);
    }

    [Fact]
    public void Permission_statement_rules_follow_engine_evidence_and_keep_their_identity()
    {
        using var temp = new TempDirectory();
        const string statements = "GRANT SELECT, INSERT ON TABLE orders TO app_writer;\nALTER TABLE orders OWNER TO app_owner;\n";
        Write(temp.Path, "bare.sql", statements);
        Write(temp.Path, "declared.sql", WithDeclaredEngine(statements));
        Write(temp.Path, "dump.sql", "-- PostgreSQL database dump\nGRANT SELECT, INSERT ON TABLE orders TO app_writer;\n");

        var facts = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        var permissions = facts.Where(fact => fact.FactType == FactTypes.DatabasePermissionDeclared).ToArray();

        Assert.Equal(5, permissions.Length);
        Assert.All(permissions.Where(fact => fact.Evidence.FilePath == "bare.sql"), fact =>
        {
            Assert.Equal(RuleIds.DatabaseSqlPermissionStatement, fact.RuleId);
            Assert.Equal("unknown", fact.Properties["engineFamily"]);
            Assert.Equal("unknown", fact.Properties["engineEvidence"]);
        });
        Assert.All(permissions.Where(fact => fact.Evidence.FilePath == "declared.sql"), fact =>
        {
            Assert.Equal(RuleIds.DatabasePostgresPermissionStatement, fact.RuleId);
            Assert.Equal("declared", fact.Properties["engineEvidence"]);
        });
        Assert.Equal("format-control", Assert.Single(permissions, fact => fact.Evidence.FilePath == "dump.sql").Properties["engineEvidence"]);
        // Capability and opaque identity are engine-independent and identical across surfaces.
        foreach (var bare in permissions.Where(fact => fact.Evidence.FilePath == "bare.sql"))
        {
            var declared = Assert.Single(permissions, fact => fact.Evidence.FilePath == "declared.sql" && fact.Properties["actionKind"] == bare.Properties["actionKind"]);
            Assert.Equal(bare.Properties["capabilityCode"], declared.Properties["capabilityCode"]);
            Assert.Equal(bare.Properties["objectIdentity"], declared.Properties["objectIdentity"]);
            Assert.Equal(bare.Properties["roleIdentity"], declared.Properties["roleIdentity"]);
            Assert.Equal(bare.Evidence.SnippetHash, declared.Evidence.SnippetHash);
        }
        Assert.DoesNotContain(facts, fact => fact.RuleId == RuleIds.DatabasePostgresPermissionGap);
    }

    [Fact]
    public void Permission_prerequisites_still_consume_engine_unknown_grants()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "setup.sql", """
            GRANT USAGE ON FOREIGN SERVER fixture_server TO fixture_operator;
            -- tracemap-sql-context: engine=postgresql server=archive-target database=archive-data schema=archive mode=manual step=user-mapping capabilities=create-user-mapping stops=verify-active-connection
            CREATE USER MAPPING FOR fixture_operator SERVER fixture_server OPTIONS (password '${FIXTURE_PASSWORD}');
            """);

        var facts = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        var row = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePrerequisiteEvidence
            && fact.Properties.GetValueOrDefault("candidateCapability") == "usage-foreign-server");
        var grant = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePermissionDeclared);

        // The grant is engine-unknown, so its context is unknown: the reducer still links it
        // as supporting evidence and caps the result at owner review.
        Assert.Equal(RuleIds.DatabaseSqlPermissionStatement, grant.RuleId);
        Assert.Equal("needs-owner-review", row.Properties["evidenceStatus"]);
        Assert.Equal("permission-context-unknown", row.Properties["reasonCode"]);
        Assert.Contains(row.Properties["supportingFactIds"].Split(','), id => id == grant.FactId);
    }

    [Fact]
    public void Later_producers_keep_the_engine_basis_on_archive_link_and_prerequisite_facts()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "inferred.sql", """
            CREATE EXTENSION postgres_fdw;
            CREATE SERVER fixture_server FOREIGN DATA WRAPPER postgres_fdw;
            GRANT USAGE ON FOREIGN SERVER fixture_server TO fixture_operator;
            """);
        Write(temp.Path, "declared.sql", $"{DeclaredPostgreSql} server=archive-target database=archive-data schema=archive mode=manual\nCREATE EXTENSION postgres_fdw;\n");

        var inferred = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));

        // PostgreSQL-mechanism surfaces keep the inference visible; they are not attributions.
        var surfaces = inferred.Where(fact => fact.FactType == FactTypes.DatabaseLinkSurfaceDeclared).ToArray();
        Assert.Equal(4, surfaces.Length);
        var undeclared = surfaces.Where(fact => fact.Evidence.FilePath == "inferred.sql").ToArray();
        Assert.Equal(["extension", "foreign-server", "server-grant"], undeclared.Select(fact => fact.Properties["surfaceKind"]).Order(StringComparer.Ordinal).ToArray());
        Assert.All(undeclared, fact =>
        {
            Assert.Equal("postgresql", fact.Properties["engineFamily"]);
            Assert.Equal("inferred-distinctive-syntax", fact.Properties["engineEvidence"]);
        });
        // The foreign-server grant is still an inference, so its permission fact stays engine-unknown.
        Assert.Equal(RuleIds.DatabaseSqlPermissionStatement, Assert.Single(inferred, fact => fact.FactType == FactTypes.DatabasePermissionDeclared).RuleId);
        Assert.Equal("declared", Assert.Single(surfaces, fact => fact.Evidence.FilePath == "declared.sql").Properties["engineEvidence"]);
        Assert.Equal(ScannerVersions.PostgresArchiveLinkExtractor, "postgres-archive-link/0.1.1");
        // Every archive-link prerequisite and gap names the engine basis of the surface it belongs to.
        var archiveLink = inferred.Where(fact => fact.RuleId.StartsWith("database.postgres.archive-link.", StringComparison.Ordinal)).ToArray();
        Assert.Contains(archiveLink, fact => fact.FactType == FactTypes.DatabasePrerequisiteCandidate);
        Assert.Contains(archiveLink, fact => fact.FactType == FactTypes.AnalysisGap);
        Assert.All(archiveLink.Where(fact => fact.FactType != FactTypes.DatabaseLinkSurfaceDeclared), fact =>
        {
            var surface = Assert.Single(surfaces, candidate => candidate.Evidence.FilePath == fact.Evidence.FilePath
                && candidate.Evidence.StartLine == fact.Evidence.StartLine);
            Assert.Equal(surface.Properties["engineFamily"], fact.Properties["engineFamily"]);
            Assert.Equal(surface.Properties["engineEvidence"], fact.Properties["engineEvidence"]);
        });

        // The prerequisite registry is PostgreSQL review guidance; its candidate, coverage and gap
        // keep the inference visible instead of implying a declared engine.
        var undeclaredFacts = inferred.Where(fact => fact.Evidence.FilePath == "inferred.sql").ToArray();
        var candidate = Assert.Single(undeclaredFacts, fact => fact.FactType == FactTypes.DatabasePrerequisiteCandidate
            && fact.Properties.GetValueOrDefault("candidateCapability") == "create-extension");
        var coverage = Assert.Single(undeclaredFacts, fact => fact.FactType == FactTypes.DatabasePrerequisiteEvidence
            && fact.Properties.GetValueOrDefault("candidateCapability") == "create-extension");
        var gap = Assert.Single(undeclaredFacts, fact => fact.FactType == FactTypes.AnalysisGap
            && fact.Properties.GetValueOrDefault("gapKind") == "needs-owner-review:create-extension");
        foreach (var fact in new[] { candidate, coverage, gap })
        {
            Assert.Equal("postgresql", fact.Properties["engineFamily"]);
            Assert.Equal("inferred-distinctive-syntax", fact.Properties["engineEvidence"]);
        }
    }

    [Theory]
    [InlineData("unknown", "unknown", "unknown", "reduced-operation-evidence")]
    [InlineData("unknown", "postgresql", "needs-owner-review", "permission-context-unknown")]
    [InlineData("postgresql", "postgresql", "present-in-scripts", "compatible-grant-in-scripts")]
    public void Prerequisite_coverage_needs_a_postgresql_engine_on_both_sides(
        string grantEngine, string operationEngine, string status, string reason)
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "user_mapping.sql", """
            GRANT USAGE ON FOREIGN SERVER fixture_server TO fixture_operator;
            CREATE USER MAPPING FOR fixture_operator SERVER fixture_server;
            """);
        // Roles are declared for both statements; only the engines differ between the cases.
        Write(temp.Path, "user_mapping.sql" + SqlExecutionContextExtractor.SidecarSuffix, JsonSerializer.Serialize(new
        {
            schemaVersion = "sql-execution-context/v1",
            steps = new[] { (Ordinal: 1, Engine: grantEngine), (Ordinal: 2, Engine: operationEngine) }
                .Select(step => new { statementOrdinal = step.Ordinal, serverRole = "admin", databaseRole = "admin", engineFamily = step.Engine }).ToArray()
        }));

        var facts = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        var row = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePrerequisiteEvidence
            && fact.Properties.GetValueOrDefault("candidateCapability") == "usage-foreign-server");
        var grant = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePermissionDeclared);
        var operation = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePrerequisiteCandidate
            && fact.Properties.GetValueOrDefault("candidateCapability") == "usage-foreign-server");

        // Declared roles do not make an engine-unknown grant or operation PostgreSQL evidence:
        // a grant from another engine cannot satisfy a PostgreSQL prerequisite, and an
        // operation whose engine is unknown has reduced evidence.
        Assert.Equal(grantEngine, grant.Properties["engineFamily"]);
        Assert.Equal(operationEngine, operation.Properties["engineFamily"]);
        Assert.Equal(operationEngine, row.Properties["engineFamily"]);
        Assert.Equal("declared", row.Properties["engineEvidence"]);
        Assert.Equal(status, row.Properties["evidenceStatus"]);
        Assert.Equal(reason, row.Properties["reasonCode"]);
        Assert.Equal(status == "present-in-scripts" ? "complete" : "reduced", row.Properties["coverage"]);
        Assert.Equal(status != "present-in-scripts", facts.Any(fact => fact.FactType == FactTypes.AnalysisGap
            && fact.Properties.GetValueOrDefault("gapKind") == $"{status}:usage-foreign-server"
            && fact.Properties.GetValueOrDefault("engineFamily") == operationEngine));
        // The compatible grant stays linked as supporting evidence in every case.
        Assert.Contains(row.Properties["supportingFactIds"].Split(','), id => id == grant.FactId);
    }

    [Theory]
    [InlineData(false, false, "unknown", "reduced-operation-evidence")]
    [InlineData(false, true, "needs-owner-review", "permission-context-unknown")]
    [InlineData(true, false, "unknown", "reduced-operation-evidence")]
    [InlineData(true, true, "present-in-scripts", "compatible-grant-in-scripts")]
    public void Prerequisite_coverage_takes_only_explicit_postgresql_evidence(
        bool grantDeclared, bool operationDeclared, string status, string reason)
    {
        using var temp = new TempDirectory();
        // Roles are declared around both statements. Without an engine declaration the
        // PostgreSQL shape of a statement is an inference, never an attribution.
        static string Roles(bool declared) => $"-- tracemap-sql-context: {(declared ? "engine=postgresql " : string.Empty)}server=admin database=admin";
        Write(temp.Path, "user_mapping.sql",
            $"{Roles(grantDeclared)}\nGRANT USAGE ON FOREIGN SERVER fixture_server TO fixture_operator;\n" +
            $"{Roles(operationDeclared)}\nCREATE USER MAPPING FOR fixture_operator SERVER fixture_server;\n");

        var facts = SqlExecutionContextExtractor.Extract(temp.Path, Manifest(), FileInventory.Collect(temp.Path));
        var grant = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePermissionDeclared);
        var operation = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePrerequisiteCandidate
            && fact.Properties.GetValueOrDefault("candidateCapability") == "usage-foreign-server");
        var row = Assert.Single(facts, fact => fact.FactType == FactTypes.DatabasePrerequisiteEvidence
            && fact.Properties.GetValueOrDefault("candidateCapability") == "usage-foreign-server");

        // A grant or an operation that only resembles PostgreSQL cannot complete a PostgreSQL
        // prerequisite, whatever roles were declared: distinctive syntax is an inference.
        var grantEvidence = grantDeclared ? "declared" : "inferred-distinctive-syntax";
        Assert.Equal("postgresql", grant.Properties["engineFamily"]);
        Assert.Equal(grantEvidence, grant.Properties["engineEvidence"]);
        Assert.Equal(grantDeclared ? RuleIds.DatabasePostgresPermissionStatement : RuleIds.DatabaseSqlPermissionStatement, grant.RuleId);
        // The permission fact keeps the markers of its statement, so the inference stays visible.
        Assert.Equal("pg-foreign-data", grant.Properties["dialectMarkers"]);
        Assert.Equal(operationDeclared ? "complete" : "reduced", operation.Properties["coverage"]);
        Assert.Equal("postgresql", row.Properties["engineFamily"]);
        Assert.Equal(operationDeclared ? "declared" : "inferred-distinctive-syntax", row.Properties["engineEvidence"]);
        Assert.Equal(status, row.Properties["evidenceStatus"]);
        Assert.Equal(reason, row.Properties["reasonCode"]);
        Assert.Equal(status == "present-in-scripts" ? "complete" : "reduced", row.Properties["coverage"]);
        Assert.Equal(status != "present-in-scripts", facts.Any(fact => fact.FactType == FactTypes.AnalysisGap
            && fact.Properties.GetValueOrDefault("gapKind") == $"{status}:usage-foreign-server"));
        Assert.Contains(row.Properties["supportingFactIds"].Split(','), id => id == grant.FactId);
    }

    [Fact]
    public async Task Design_review_projects_engine_unknown_items_with_their_engine_evidence()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        Write(temp.Path, "bare.sql", "CREATE TABLE archive.records (id bigint, CONSTRAINT records_pkey PRIMARY KEY (id));\n");
        Write(temp.Path, "declared.sql", $"{DeclaredPostgreSql}\nCREATE TABLE archive.audit (id bigint);\n");
        SqliteIndexWriter.Write(indexPath, Manifest(), Extract(temp.Path));

        var report = await DatabaseDesignReviewReporter.BuildReportAsync(new DatabaseDesignReviewOptions(indexPath, Path.Combine(temp.Path, "review")));

        Assert.Equal("1.1", report.Version);
        var records = Assert.Single(report.Tables, table => table.TableName == "records");
        var audit = Assert.Single(report.Tables, table => table.TableName == "audit");
        var recordDeclaration = Assert.Single(records.Declarations, item => item.EvidenceKind == "table");
        var auditDeclaration = Assert.Single(audit.Declarations, item => item.EvidenceKind == "table");
        Assert.Equal(RuleIds.DatabaseSqlSchemaMigration, recordDeclaration.Evidence.RuleId);
        Assert.Equal("unknown", Metadata(recordDeclaration, "engineFamily"));
        Assert.Equal("unknown", Metadata(recordDeclaration, "engineEvidence"));
        Assert.Equal(RuleIds.DatabasePostgresSchemaMigration, auditDeclaration.Evidence.RuleId);
        Assert.Equal("postgresql", Metadata(auditDeclaration, "engineFamily"));
        Assert.Equal("declared", Metadata(auditDeclaration, "engineEvidence"));
        // Engine-unknown schema evidence counts as evidence: the packet is not unavailable.
        Assert.DoesNotContain(report.Gaps, gap => gap.GapKind == "CompatiblePostgresEvidenceUnavailable");
        Assert.Contains(report.Limitations, limitation => limitation.Contains("engine-unknown", StringComparison.Ordinal));
        Assert.Equal(2, report.GlobalObjects.Count(item => item.EvidenceKind == "migration-file"));
    }

    [Fact]
    public async Task Release_review_lists_engine_unknown_schema_findings_without_a_postgres_rule()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        Write(temp.Path, "bare.sql", "CREATE TABLE archive.records (id bigint);\n");
        Write(temp.Path, "declared.sql", $"{DeclaredPostgreSql}\nCREATE TABLE archive.audit (id bigint);\n");
        SqliteIndexWriter.Write(indexPath, Manifest(), Extract(temp.Path));

        var review = await ReleaseReviewReporter.BuildReportAsync(new ReleaseReviewOptions(
            indexPath, indexPath, Path.Combine(temp.Path, "review"), Scope: "sql-evidence"));

        Assert.Equal(ReleaseReviewStatuses.Available, review.SqlEvidence.Status);
        var neutral = Assert.Single(review.SqlEvidence.Findings, finding => finding.RuleId == RuleIds.DatabaseSqlSchemaMigration
            && finding.Metadata.Any(pair => pair.Key == "factType" && pair.Value == FactTypes.SqlSchemaTableDeclared));
        Assert.Contains(neutral.Metadata, pair => pair.Key == "engineFamily" && pair.Value == "unknown");
        var attributed = Assert.Single(review.SqlEvidence.Findings, finding => finding.RuleId == RuleIds.DatabasePostgresSchemaMigration
            && finding.Metadata.Any(pair => pair.Key == "factType" && pair.Value == FactTypes.PostgresSchemaTableDeclared));
        Assert.Contains(attributed.Metadata, pair => pair.Key == "engineFamily" && pair.Value == "postgresql");
        Assert.Contains(attributed.Limitations, limitation => limitation.Contains("dialect validity", StringComparison.Ordinal));
    }

    [Fact]
    public void Runbook_keeps_the_unknown_engine_visible_on_its_context_groups()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "report.sql", "SELECT id FROM orders;\nDROP TABLE IF EXISTS audit_old;\nTRUNCATE TABLE staging;\n");
        Write(temp.Path, "declared.sql", $"{DeclaredPostgreSql}\nSELECT id FROM audit;\n");
        var manifest = Manifest();
        var facts = SqlExecutionContextExtractor.Extract(temp.Path, manifest, FileInventory.Collect(temp.Path)).ToList();
        facts.AddRange(Extract(temp.Path));
        var result = new ScanResult(manifest, facts, FileInventory.Collect(temp.Path));

        var packet = SqlRunbookPacketBuilder.Build(result);

        Assert.Equal(["postgresql", "unknown", "unknown"], packet.StepGroups.Select(group => group.Engine).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains(packet.StepGroups.SelectMany(group => group.Steps), step => step.StepKind == "destructive-operation" && step.StopConditions.Contains("owner-review"));
        var schemaGap = Assert.Single(packet.Gaps, gap => gap.Category == "schema-migration");
        Assert.Equal(RuleIds.DatabaseSqlSchemaMigrationGap, schemaGap.Evidence.RuleId);
    }

    [Fact]
    public void Extraction_is_deterministic_across_both_surfaces()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, "mixed.sql", "-- PostgreSQL database dump\n" + Families + "\nCREATE TABLE dbo.Brackets (Id int IDENTITY(1,1));\n");

        var first = Extract(temp.Path);
        var second = Extract(temp.Path);

        Assert.Equal(first.Select(fact => fact.FactId), second.Select(fact => fact.FactId));
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
        // One unresolved statement keeps the whole file engine-unknown.
        Assert.Contains(first, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
        Assert.DoesNotContain(first, fact => fact.FactType == FactTypes.PostgresMigrationFileDeclared);
        Assert.Contains(first, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "app.orders");
        Assert.Contains(first, fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict");
    }

    [Fact]
    public void Versions_and_rule_catalog_record_the_changed_semantics()
    {
        Assert.Equal("postgres-schema-migration/0.7.1", ScannerVersions.PostgresSchemaMigrationExtractor);
        Assert.Equal("sql-execution-context/0.2.1", ScannerVersions.SqlExecutionContextExtractor);
        Assert.Equal("postgres-permission-evidence/0.2.0", ScannerVersions.PostgresPermissionEvidenceExtractor);
        Assert.Equal("postgres-archive-link/0.1.1", ScannerVersions.PostgresArchiveLinkExtractor);

        var catalog = File.ReadAllText(Path.Combine(FindRepoRoot(), "rules", "rule-catalog.yml"));
        foreach (var rule in new[] { RuleIds.DatabaseSqlSchemaMigration, RuleIds.DatabaseSqlSchemaMigrationGap, RuleIds.DatabaseSqlPermissionStatement, RuleIds.DatabaseSqlPermissionGap })
        {
            var block = CatalogBlock(catalog, rule);
            Assert.Contains("engine", block, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("does not", block, StringComparison.OrdinalIgnoreCase);
        }
        // The later producers that key on PostgreSQL-mechanism syntax document the engine basis too.
        foreach (var rule in new[]
                 {
                     RuleIds.DatabasePostgresArchiveLink, RuleIds.DatabasePostgresArchiveLinkPrerequisite, RuleIds.DatabasePostgresArchiveLinkGap,
                     RuleIds.DatabasePostgresPermissionPrerequisite, RuleIds.DatabasePostgresPermissionCoverage
                 })
        {
            Assert.Contains("engineFamily", CatalogBlock(catalog, rule), StringComparison.Ordinal);
        }
        Assert.Contains("explicit", CatalogBlock(catalog, RuleIds.DatabasePostgresSchemaMigration), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSchemaEvidence(CodeFact fact) =>
        fact.FactType is FactTypes.SqlMigrationFileDeclared or FactTypes.PostgresMigrationFileDeclared
            or FactTypes.SqlMigrationOperation or FactTypes.PostgresMigrationOperation
            || (fact.FactType == FactTypes.AnalysisGap
                && (fact.RuleId == RuleIds.DatabaseSqlSchemaMigrationGap || fact.RuleId == RuleIds.DatabasePostgresSchemaMigrationGap));

    private static IReadOnlyList<CodeFact> Extract(string root) =>
        PostgresSchemaMigrationExtractor.Extract(root, Manifest(), FileInventory.Collect(root));

    private static ScanManifest Manifest() => new(
        "scan-engine-test", "synthetic-sql-engine", null, "test", "0123456789abcdef", "test", DateTimeOffset.UnixEpoch,
        "Level3SyntaxAnalysis", "NotRun", [], [], [], []);

    private const string Npgsql = "    <PackageReference Include=\"Npgsql\" Version=\"9.0.3\" />";
    private const string SqlClient = "    <PackageReference Include=\"Microsoft.Data.SqlClient\" Version=\"6.0.1\" />";
    private const string Sqlite = "    <PackageReference Include=\"Microsoft.Data.Sqlite\" Version=\"9.0.3\" />";

    // Synthetic project contexts around the same portable DDL. They differ only in which
    // dependency hints sit next to the SQL file; none of them owns the file.
    private static int Fixture(string root, string name)
    {
        switch (name)
        {
            case "fx-01":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(Npgsql));
                Write(root, "db/migrations/001_init.sql", PortableDdl);
                return 1;
            case "fx-02":
                Write(root, "Directory.Packages.props", "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup><PackageVersion Include=\"Npgsql\" Version=\"9.0.3\" /></ItemGroup></Project>");
                Write(root, "src/Orders.Api/Orders.Api.csproj", Project("    <PackageReference Include=\"Npgsql\" />"));
                Write(root, "src/Orders.Api/Migrations/001_init.sql", PortableDdl);
                return 1;
            case "fx-03":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(Npgsql));
                Write(root, "Reporting.Api/Reporting.Api.csproj", Project(SqlClient));
                Write(root, "Orders.Api/Migrations/001_init.sql", PortableDdl);
                Write(root, "Reporting.Api/Migrations/001_init.sql", PortableDdl);
                return 2;
            case "fx-04":
                Write(root, "db/migrations/001_init.sql", PortableDdl);
                Write(root, "README.md", "# synthetic\n");
                return 1;
            case "fx-05":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(Npgsql + "\n" + SqlClient));
                Write(root, "Migrations/001_init.sql", PortableDdl);
                return 1;
            case "fx-06":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(string.Empty));
                Write(root, "Orders.Tests/Orders.Tests.csproj", Project(Sqlite));
                Write(root, "db/migrations/001_init.sql", PortableDdl);
                return 1;
            case "fx-10":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(Npgsql));
                Write(root, "db/migrations/001_no_columns.sql", "CREATE TABLE t;\n");
                Write(root, "db/migrations/002_without_rowid.sql", "CREATE TABLE t (id INTEGER PRIMARY KEY) WITHOUT ROWID;\n");
                Write(root, "db/migrations/003_bracket_tsql.sql", "CREATE TABLE [dbo].[Orders] ([Id] int);\n");
                Write(root, "db/migrations/004_mixed.sql", "CREATE TABLE good (id int);\nCREATE TABLE broken (id int\nCREATE TABLE [dbo].[Brackets] ([Id] int);\nALTER TABLE good ADD COLUMN amount int;\n");
                return 4;
            default:
                throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    private static string Project(string packages) =>
        $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>\n  <ItemGroup>\n{packages}\n  </ItemGroup>\n</Project>\n";

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static (string Sql, string? Sidecar) Attributed(string source, string sql) => source switch
    {
        "directive" => (WithDeclaredEngine(sql), null),
        "sidecar" => (sql, Sidecar(SqlExecutionContextExtractor.SplitStatements(sql)
            .Select(statement => (statement.Ordinal.ToString(CultureInfo.InvariantCulture), "postgresql")).ToArray())),
        "pg-dump" => ("-- PostgreSQL database dump\n" + sql, null),
        "snapshot-directive" => ("-- tracemap-postgres-schema-snapshot: v1\n" + sql, null),
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    // Prefix every statement with the scoped declaration; a directive applies to the
    // statement that starts on the next line.
    private static string WithDeclaredEngine(string sql) => WithEngine("postgresql", sql);

    private static string WithEngine(string engine, string sql)
    {
        var lines = sql.Replace("\r\n", "\n").Split('\n');
        foreach (var statement in SqlExecutionContextExtractor.SplitStatements(sql).OrderBy(statement => statement.StartLine))
            lines[statement.StartLine - 1] = $"-- tracemap-sql-context: engine={engine}\n" + lines[statement.StartLine - 1];
        return string.Join('\n', lines);
    }

    private static string Sidecar(params (string Ordinal, string Engine)[] steps) => JsonSerializer.Serialize(new
    {
        schemaVersion = "sql-execution-context/v1",
        steps = steps.Select(step => new { statementOrdinal = int.Parse(step.Ordinal, CultureInfo.InvariantCulture), engineFamily = step.Engine }).ToArray()
    });

    private static string Key(CodeFact fact) =>
        $"{fact.Evidence.FilePath}|{fact.Properties["statementOrdinal"]}|{fact.Properties.GetValueOrDefault("objectKind")}|{fact.TargetSymbol}|{fact.Properties.GetValueOrDefault("columnName")}{fact.Properties.GetValueOrDefault("constraintName")}{fact.Properties.GetValueOrDefault("classification")}";

    private static string PostgreSqlSurface(string factType) => factType switch
    {
        FactTypes.SqlMigrationOperation => FactTypes.PostgresMigrationOperation,
        _ => factType.Replace("SqlSchema", "PostgresSchema", StringComparison.Ordinal)
    };

    private static List<CodeFact> StatementFacts(IReadOnlyList<CodeFact> facts) => facts
        .Where(fact => !IsFileLevel(fact))
        .OrderBy(fact => int.Parse(fact.Properties["statementOrdinal"], CultureInfo.InvariantCulture))
        .ThenBy(fact => fact.TargetSymbol ?? string.Empty, StringComparer.Ordinal)
        .ThenBy(fact => fact.FactType, StringComparer.Ordinal)
        .ToList();

    private static bool IsFileLevel(CodeFact fact) =>
        fact.FactType is FactTypes.SqlMigrationFileDeclared or FactTypes.PostgresMigrationFileDeclared or FactTypes.PostgresSchemaSnapshotDeclared
        || (fact.FactType == FactTypes.AnalysisGap && fact.Properties.GetValueOrDefault("statementOrdinal") == "0");

    private static string Metadata(DatabaseDesignEvidenceItem item, string key) =>
        Assert.Single(item.Metadata, pair => pair.Key == key).Value;

    private static string CatalogBlock(string catalog, string ruleId)
    {
        var block = catalog[catalog.IndexOf($"  - id: {ruleId}", StringComparison.Ordinal)..];
        return block[..block.IndexOf("\n  - id:", StringComparison.Ordinal)];
    }

    private static string FindRepoRoot()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (File.Exists(Path.Combine(current, "rules", "rule-catalog.yml"))) return current;
            current = Directory.GetParent(current)?.FullName;
        }
        throw new DirectoryNotFoundException("Unable to find TraceMap repo root.");
    }
}
