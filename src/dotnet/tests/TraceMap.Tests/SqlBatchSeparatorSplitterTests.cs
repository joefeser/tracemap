using System.Text.Json;
using TraceMap.Core;
using TraceMap.Reporting;

namespace TraceMap.Tests;

public sealed class SqlBatchSeparatorSplitterTests
{
    [Fact]
    public void Standalone_go_splits_statements_for_ddl_and_context_extractors_without_inferring_engine()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "001_batches.sql", """
            CREATE TABLE a (id int);
            GO
            CREATE TABLE b (id int);
            GO
            ALTER TABLE b ADD COLUMN name text;
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);

        // Undeclared portable DDL stays on the neutral SqlSchema* surface (never promoted to Postgres*).
        Assert.DoesNotContain(schema, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        var tables = schema.Where(fact => fact.FactType == FactTypes.SqlSchemaTableDeclared).ToArray();
        Assert.Equal(["a", "b"], tables.Select(fact => fact.TargetSymbol ?? string.Empty).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(1, Assert.Single(tables, fact => fact.TargetSymbol == "a").Evidence.StartLine);
        var tableB = Assert.Single(tables, fact => fact.TargetSymbol == "b");
        Assert.Equal(3, tableB.Evidence.StartLine);
        Assert.Equal("go-batch-separator", tableB.Properties["dialectMarkers"]);
        Assert.Equal("unknown", tableB.Properties["engineFamily"]);

        var columns = schema.Where(fact => fact.FactType == FactTypes.SqlSchemaColumnDeclared).ToArray();
        Assert.Equal(["a.id", "b.id", "b.name"], columns.Select(fact => fact.TargetSymbol ?? string.Empty).Order(StringComparer.Ordinal).ToArray());
        var added = Assert.Single(columns, fact => fact.TargetSymbol == "b.name");
        Assert.Equal(5, added.Evidence.StartLine);
        Assert.Equal(5, added.Evidence.EndLine);
        Assert.Equal("3", added.Properties["statementOrdinal"]);
        Assert.Equal("go-batch-separator", added.Properties["dialectMarkers"]);

        var operations = schema.Where(fact => fact.FactType == FactTypes.SqlMigrationOperation).ToArray();
        Assert.Equal(3, operations.Length);
        Assert.Equal(["1", "2", "3"], operations.Select(fact => fact.Properties["statementOrdinal"]).ToArray());

        var fileFact = Assert.Single(schema, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
        var expectedFileHash = FactFactory.Hash(string.Join(";", new[]
        {
            FactFactory.Hash("CREATE TABLE a (id int)", 32),
            FactFactory.Hash("CREATE TABLE b (id int)", 32),
            FactFactory.Hash("ALTER TABLE b ADD COLUMN name text", 32)
        }), 32);
        Assert.Equal(expectedFileHash, fileFact.Evidence.SnippetHash);

        var candidates = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();
        Assert.Equal(3, candidates.Length);
        Assert.Equal(["1", "2", "3"], candidates.Select(fact => fact.Properties["statementOrdinal"]).ToArray());
        Assert.Equal([1, 3, 5], candidates.Select(fact => fact.Evidence.StartLine).ToArray());
        Assert.Equal([1, 3, 5], candidates.Select(fact => fact.Evidence.EndLine).ToArray());
        Assert.False(candidates[0].Properties.ContainsKey("dialectMarkers"));
        Assert.Equal("go-batch-separator", candidates[1].Properties["dialectMarkers"]);
        Assert.Equal("go-batch-separator", candidates[2].Properties["dialectMarkers"]);
        Assert.All(candidates, fact => Assert.Equal("unknown", fact.Properties["engineFamily"]));
    }

    [Fact]
    public void Standalone_go_splits_multiline_and_semicolon_omitted_batches_with_variants()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "002_variants.sql",
            "GO\r\n" +
            "CREATE TABLE alpha (\r\n" +
            "    id int,\r\n" +
            "    code text\r\n" +
            ")\r\n" +
            "  go   -- end batch 1\r\n" +
            "GO\r\n" +
            "CREATE TABLE beta (\r\n" +
            "    id int\r\n" +
            ")\r\n" +
            "\tGo\t\r\n" +
            "DROP TABLE alpha\r\n" +
            "GO");

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);

        var tables = schema.Where(fact => fact.FactType == FactTypes.SqlSchemaTableDeclared).ToArray();
        Assert.Equal(["alpha", "beta"], tables.Select(fact => fact.TargetSymbol ?? string.Empty).Order(StringComparer.Ordinal).ToArray());
        var alpha = Assert.Single(tables, fact => fact.TargetSymbol == "alpha");
        Assert.Equal(2, alpha.Evidence.StartLine);
        Assert.Equal(5, alpha.Evidence.EndLine);
        var beta = Assert.Single(tables, fact => fact.TargetSymbol == "beta");
        Assert.Equal(8, beta.Evidence.StartLine);
        Assert.Equal(10, beta.Evidence.EndLine);

        var dropOp = Assert.Single(schema, fact => fact.FactType == FactTypes.SqlMigrationOperation
            && fact.Properties.GetValueOrDefault("operationKind") == "drop-table");
        Assert.Equal("alpha", dropOp.TargetSymbol);
        Assert.Equal(12, dropOp.Evidence.StartLine);
        Assert.Equal(12, dropOp.Evidence.EndLine);

        var candidates = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();
        Assert.Equal(3, candidates.Length);
        Assert.Equal("destructive-operation", candidates[2].Properties["stepKind"]);
        Assert.All(candidates, fact => Assert.Equal("go-batch-separator", fact.Properties["dialectMarkers"]));
        Assert.All(candidates, fact => Assert.Equal("unknown", fact.Properties["engineFamily"]));
    }

    [Fact]
    public void Go_inside_strings_comments_dollar_bodies_and_identifiers_never_splits()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "003_controls.sql", """
            -- GO
            CREATE TABLE go (
                id int /* comment
            GO
            still comment */
            );
            SELECT 'line1
            GO
            line2' AS note;
            SELECT "col
            GO
            name" FROM goto_log;
            CREATE FUNCTION keep_go() RETURNS void LANGUAGE plpgsql AS $$
            BEGIN
            GO
            END;
            $$;
            CREATE FUNCTION keep_tagged_go() RETURNS void LANGUAGE plpgsql AS $body$
            BEGIN
            GO
            END;
            $body$;
            CREATE TABLE cargo (go int);
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);

        var candidates = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();
        Assert.Equal(6, candidates.Length);
        Assert.DoesNotContain(candidates, fact => fact.Properties.GetValueOrDefault("dialectMarkers")?.Contains("go-batch-separator", StringComparison.Ordinal) == true);

        var tables = schema.Where(fact => fact.FactType == FactTypes.SqlSchemaTableDeclared).ToArray();
        Assert.Equal(["cargo", "go"], tables.Select(fact => fact.TargetSymbol ?? string.Empty).Order(StringComparer.Ordinal).ToArray());

        var routines = schema.Where(fact => fact.FactType == FactTypes.SqlSchemaRoutineDeclared).ToArray();
        Assert.Equal(["keep_go", "keep_tagged_go"], routines.Select(fact => fact.TargetSymbol ?? string.Empty).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Counted_go_repeat_is_not_simulated_or_split()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "004_go_count.sql", """
            CREATE TABLE a (id int);
            GO 2
            SELECT 1;
            """);

        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "004_go_count.sql")));
        Assert.Equal(2, statements.Count);
        Assert.Equal("CREATE TABLE a (id int)", statements[0].StructuralText);
        Assert.StartsWith("GO 2 SELECT 1", statements[1].StructuralText, StringComparison.Ordinal);
        Assert.All(statements, statement => Assert.False(statement.BatchSeparator));
    }

    [Fact]
    public void Go_only_file_and_trailing_go_behave_deterministically_and_safely()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "005_go_only.sql", "GO\n  go  -- comment\n");
        WriteSql(temp.Path, "006_trailing_go.sql", """
            CREATE TABLE a (id int);
            GO
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var firstSchema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);
        var secondSchema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);
        var firstContext = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var secondContext = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);

        Assert.Equal(JsonSerializer.Serialize(firstSchema), JsonSerializer.Serialize(secondSchema));
        Assert.Equal(JsonSerializer.Serialize(firstContext), JsonSerializer.Serialize(secondContext));

        Assert.DoesNotContain(firstContext, fact => fact.Evidence.FilePath == "005_go_only.sql");
        Assert.DoesNotContain(firstSchema, fact => fact.Evidence.FilePath == "005_go_only.sql");

        var trailingCandidate = Assert.Single(firstContext, fact => fact.Evidence.FilePath == "006_trailing_go.sql"
            && fact.FactType == FactTypes.SqlExecutionContextCandidate);
        Assert.Equal("1", trailingCandidate.Properties["statementOrdinal"]);
        Assert.Equal("go-batch-separator", trailingCandidate.Properties["dialectMarkers"]);
        Assert.Single(firstSchema, fact => fact.Evidence.FilePath == "006_trailing_go.sql"
            && fact.FactType == FactTypes.SqlSchemaTableDeclared
            && fact.TargetSymbol == "a");
    }

    [Fact]
    public void Downstream_secret_safety_and_runbook_preserve_statements_after_go()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "007_downstream.sql", """
            CREATE TABLE a (id int);
            GO
            SELECT count(*) FROM a;
            GO
            CREATE USER MAPPING FOR app_user SERVER archive_srv OPTIONS (password 'unique-go-secret-sentinel');
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var contextFacts = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var packet = SqlRunbookPacketBuilder.Build(new ScanResult(manifest, contextFacts, inventory));
        var json = JsonSerializer.Serialize(contextFacts) + JsonSerializer.Serialize(packet);

        Assert.Contains(contextFacts, fact => fact.FactType == FactTypes.SqlExecutionContextCandidate
            && fact.Properties.GetValueOrDefault("statementOrdinal") == "2"
            && fact.Properties.GetValueOrDefault("stepKind") == "validation-query");
        Assert.Contains(contextFacts, fact => fact.FactType == FactTypes.SecretBearingSqlStep
            && fact.Properties.GetValueOrDefault("statementOrdinal") == "3");
        Assert.Single(packet.ValidationExpectations);
        Assert.Single(packet.ProtectedSteps);
        Assert.DoesNotContain("unique-go-secret-sentinel", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Directives_attach_after_go_and_never_cross_go_boundary()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "008_directives_go.sql", """
            -- tracemap-sql-context: engine=postgresql server=source database=source-data
            GO
            CREATE TABLE a (id int);
            /* batch boundary */ GO -- next batch
            -- tracemap-sql-context: engine=postgresql server=archive-target database=archive-data
            CREATE TABLE b (id int);
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var declared = Assert.Single(context, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);

        Assert.Equal("2", declared.Properties["statementOrdinal"]);
        Assert.Equal("archive-target", declared.Properties["serverRole"]);
        Assert.Equal("go-batch-separator", declared.Properties["dialectMarkers"]);
        Assert.Contains(context, fact => fact.Properties.GetValueOrDefault("gapKind") == "unattached-context-directive"
            && fact.Evidence.StartLine == 1);
        Assert.Contains(context, fact => fact.Properties.GetValueOrDefault("gapKind") == "declared-engine-syntax-conflict"
            && fact.Properties.GetValueOrDefault("statementOrdinal") == "2");
    }

    [Fact]
    public void Bracketed_go_and_non_go_files_preserve_statement_boundaries_and_hashes()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "009_no_go.sql", """
            CREATE TABLE orders (id int);
            SELECT [GO] FROM orders;
            ALTER TABLE orders ADD COLUMN status text;
            """);

        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "009_no_go.sql")));
        Assert.Equal(3, statements.Count);
        Assert.Equal([1, 2, 3], statements.Select(s => s.Ordinal).ToArray());
        Assert.Equal([1, 2, 3], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([1, 2, 3], statements.Select(s => s.EndLine).ToArray());
        Assert.All(statements, s => Assert.False(s.BatchSeparator));
        Assert.Equal("SELECT [GO] FROM orders", statements[1].StructuralText);
    }

    [Fact]
    public void Dump_format_control_keeps_pre_go_table_postgresql_and_flags_post_go_table_conflicting()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "010_dump_go.sql", """
            -- PostgreSQL database dump
            CREATE TABLE before_go (id int);
            GO
            CREATE TABLE after_go (id int);
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);

        var before = Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "before_go");
        Assert.Equal("format-control", before.Properties["engineEvidence"]);
        var after = Assert.Single(schema, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared && fact.TargetSymbol == "after_go");
        Assert.Equal("conflicting", after.Properties["engineEvidence"]);
        Assert.Equal("go-batch-separator", after.Properties["dialectMarkers"]);
        Assert.Contains(schema, fact => fact.Properties.GetValueOrDefault("classification") == "EngineSyntaxConflict"
            && fact.Evidence.StartLine == 4);
    }

    [Fact]
    public void Multiline_bracketed_identifiers_with_escaped_brackets_never_split_on_go_or_shift_sidecars()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "011_multiline_brackets.sql", """
            SELECT [first
            GO
            last];
            SELECT [a]]b;c
            GO
            d] FROM [dbo].[t];
            CREATE TABLE after_brackets (id int);
            """);
        WriteSql(temp.Path, "011_multiline_brackets.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 3, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" }
              ]
            }
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "011_multiline_brackets.sql")));
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);

        Assert.Equal(3, statements.Count);
        Assert.Equal([1, 2, 3], statements.Select(s => s.Ordinal).ToArray());
        Assert.Equal([1, 4, 7], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([3, 6, 7], statements.Select(s => s.EndLine).ToArray());
        Assert.All(statements, s => Assert.False(s.BatchSeparator));

        var candidates = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextCandidate).ToArray();
        Assert.Equal(3, candidates.Length);
        Assert.DoesNotContain(candidates, fact => fact.Properties.GetValueOrDefault("dialectMarkers")?.Contains("go-batch-separator", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(context, fact => fact.Properties.GetValueOrDefault("gapKind") is "ambiguous-context-sidecar-ordinal" or "unattached-context-sidecar-step");

        // Sidecar ordinal 3 stays cleanly bound to CREATE TABLE after_brackets.
        Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "after_brackets");
    }

    [Fact]
    public void Nested_block_comments_never_split_on_go_or_activate_inner_directives()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "012_nested_comments.sql", """
            SELECT 1 /* outer /* inner */
            -- tracemap-sql-context: engine=postgresql server=admin database=admin
            GO
            still outer */;
            /* outer /* inner */
            -- PostgreSQL database dump
            still outer */
            CREATE TABLE after_nested (id int);
            /* c1 /* c2 */ */ GO -- valid separator after closed nested comment
            CREATE TABLE after_closed_nested_go (id int);
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "012_nested_comments.sql")));
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);

        Assert.Equal(3, statements.Count);
        Assert.Equal([1, 8, 10], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([4, 8, 10], statements.Select(s => s.EndLine).ToArray());
        Assert.False(statements[0].BatchSeparator);
        Assert.False(statements[1].BatchSeparator);
        Assert.True(statements[2].BatchSeparator);

        // Neither the directive nor the dump header inside nested block comments became active.
        Assert.DoesNotContain(context, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);
        Assert.DoesNotContain(schema, fact => fact.FactType == FactTypes.PostgresSchemaSnapshotDeclared);
        Assert.DoesNotContain(schema, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        Assert.Equal(
            ["after_closed_nested_go", "after_nested"],
            schema.Where(fact => fact.FactType == FactTypes.SqlSchemaTableDeclared)
                .Select(fact => fact.TargetSymbol ?? string.Empty)
                .Order(StringComparer.Ordinal)
                .ToArray());
    }

    [Fact]
    public void Postgres_nested_array_subscripts_do_not_trap_bracket_identifier_state()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "013_nested_subscripts.sql", """
            SELECT matrix[idx[1]] FROM grids;
            CREATE TABLE after_matrix (id int, tags text[]);
            GO
            SELECT [col
            GO
            name] FROM [dbo].[t]
            GO
            """);

        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "013_nested_subscripts.sql")));
        Assert.Equal(3, statements.Count);
        Assert.Equal([1, 2, 4], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([1, 2, 6], statements.Select(s => s.EndLine).ToArray());
        Assert.False(statements[0].BatchSeparator);
        Assert.False(statements[1].BatchSeparator);
        Assert.True(statements[2].BatchSeparator);
        Assert.Contains("CREATE TABLE after_matrix", statements[1].StructuralText, StringComparison.Ordinal);
    }

    [Fact]
    public void Postgres_spaced_subscripts_and_array_constructors_do_not_swallow_boundaries()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "014_spaced_pg_brackets.sql", """
            SELECT matrix [idx[1]] FROM grids;
            SELECT ARRAY [ARRAY[1,2]];
            SELECT ARRAY [[1, 2], [3, 4]];
            SELECT ARRAY [']'], "matrix" [idx[1]], (expr) [idx[1]];
            SELECT matrix /* comment */ [idx[1]]
            GO
            SELECT ARRAY -- comment
             [ARRAY[1,2]]
            GO
            SELECT t.type [idx[1]], $1 [idx[1]] FROM grids;
            -- tracemap-sql-context: engine=postgresql server=source database=source-data
            CREATE TABLE after_pg_arrays (id int, tags text []);
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "014_spaced_pg_brackets.sql")));
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);

        Assert.Equal(8, statements.Count);
        Assert.Equal([1, 2, 3, 4, 5, 7, 10, 12], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 8, 10, 12], statements.Select(s => s.EndLine).ToArray());
        Assert.False(statements[0].BatchSeparator);
        Assert.False(statements[1].BatchSeparator);
        Assert.False(statements[2].BatchSeparator);
        Assert.False(statements[3].BatchSeparator);
        Assert.True(statements[4].BatchSeparator);
        Assert.True(statements[5].BatchSeparator);
        Assert.True(statements[6].BatchSeparator);
        Assert.False(statements[7].BatchSeparator);
        Assert.Contains("CREATE TABLE after_pg_arrays", statements[7].StructuralText, StringComparison.Ordinal);
        Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "after_pg_arrays");
    }

    [Fact]
    public void Bracket_identifiers_after_keywords_numbers_comments_and_punctuation_stay_intact()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "015_tsql_brackets_after_context.sql", """
            SELECT TOP 10 /* c */ [first
            GO
            last] AS [col]]
            -- tracemap-sql-context: engine=postgresql server=admin database=admin
            GO
            name], [second;
            GO
            col] FROM [dbo].[Orders]
            GO
            SELECT 'lit' [alias
            GO
            name];
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "015_tsql_brackets_after_context.sql")));
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);

        Assert.Equal(2, statements.Count);
        Assert.Equal([1, 10], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([8, 12], statements.Select(s => s.EndLine).ToArray());
        Assert.True(statements[0].BatchSeparator);
        Assert.True(statements[1].BatchSeparator);
        Assert.DoesNotContain(context, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);
    }

    [Fact]
    public void Tsql_bracket_aliases_after_parentheses_or_identifiers_protect_quotes_semicolons_comments_and_go()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "016_tsql_bracket_aliases.sql", """
            SELECT SUM(Amount) [Customer's Total],
                   Amount [Net;
            -- tracemap-sql-context: engine=postgresql server=admin database=admin
            GO
            Total]]Value]
            FROM Orders;
            SELECT COUNT(*) [Row's -- note
            GO
            Count] FROM Orders
            GO
            SELECT doc [']'], doc ['a]b'], matrix [idx[1]] FROM docs;
            -- tracemap-sql-context: engine=postgresql server=source database=source-data
            CREATE TABLE after_aliases (id int);
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "016_tsql_bracket_aliases.sql")));
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);

        Assert.Equal(4, statements.Count);
        Assert.Equal([1, 7, 11, 13], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([6, 9, 11, 13], statements.Select(s => s.EndLine).ToArray());
        Assert.False(statements[0].BatchSeparator);
        Assert.True(statements[1].BatchSeparator);
        Assert.True(statements[2].BatchSeparator);
        Assert.False(statements[3].BatchSeparator);

        // The directive inside the bracketed alias must stay inert, while the real directive on line 12 promotes after_aliases.
        var declared = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared).ToArray();
        Assert.Single(declared);
        Assert.Equal("4", declared[0].Properties["statementOrdinal"]);
        Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "after_aliases");
    }

    [Fact]
    public void Unclosed_spaced_bracket_never_poisons_later_tsql_bracket_aliases()
    {
        using var temp = new TempDirectory();
        WriteSql(temp.Path, "017_unclosed_then_alias.sql", """
            SELECT a [unclosed;
            SELECT SUM(Amount) [Customer's Total] FROM Orders;
            SELECT b [unclosed_before_go
            GO
            SELECT COUNT(*) [Row's
            GO
            Count] FROM Orders;
            -- tracemap-sql-context: engine=postgresql server=source database=source-data
            CREATE TABLE after_unclosed_brackets (id int);
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var statements = SqlExecutionContextExtractor.SplitStatements(File.ReadAllText(Path.Combine(temp.Path, "017_unclosed_then_alias.sql")));
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);

        Assert.Equal(5, statements.Count);
        Assert.Equal([1, 2, 3, 5, 9], statements.Select(s => s.StartLine).ToArray());
        Assert.Equal([1, 2, 3, 7, 9], statements.Select(s => s.EndLine).ToArray());
        Assert.False(statements[0].BatchSeparator);
        Assert.False(statements[1].BatchSeparator);
        Assert.True(statements[2].BatchSeparator);
        Assert.True(statements[3].BatchSeparator);
        Assert.False(statements[4].BatchSeparator);

        var declared = context.Where(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared).ToArray();
        Assert.Single(declared);
        Assert.Equal("5", declared[0].Properties["statementOrdinal"]);
        Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "after_unclosed_brackets");
    }

    private static void WriteSql(string directory, string name, string text)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), text);
    }

    private static ScanManifest CreateManifest() => new(
        "scan-sql-go-test",
        "synthetic-sql-go",
        null,
        "test",
        "0123456789abcdef",
        "test",
        DateTimeOffset.UnixEpoch,
        "Level3SyntaxAnalysis",
        "NotRun",
        [],
        [],
        [],
        []);
}
