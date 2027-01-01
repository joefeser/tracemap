using System.Text.Json;
using TraceMap.Core;
using Xunit;

namespace TraceMap.Tests;

public sealed class SqlDollarLexerRegressionTests
{
    [Fact]
    public void Identifier_internal_dollar_tags_do_not_start_dollar_quoted_bodies()
    {
        using var repo = new TempDirectory();
        File.WriteAllText(Path.Combine(repo.Path, "migration.sql"),
            "ALTER TABLE t ADD COLUMN value$us$ text;\n" +
            "CREATE TABLE after_it (id int);\n");

        var facts = ExtractSchema(repo.Path);

        Assert.DoesNotContain(facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("classification") == "IncompleteDdlStatement");
        var addColumn = Assert.Single(facts, f =>
            f.FactType is FactTypes.SqlSchemaColumnDeclared or FactTypes.PostgresSchemaColumnDeclared
            && f.Properties.GetValueOrDefault("columnName") == "value$us$");
        Assert.Equal(1, addColumn.Evidence.StartLine);
        Assert.Equal(1, addColumn.Evidence.EndLine);

        var afterTable = Assert.Single(facts, f =>
            f.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared
            && f.Properties.GetValueOrDefault("tableName") == "after_it");
        Assert.Equal(2, afterTable.Evidence.StartLine);
        Assert.Equal(2, afterTable.Evidence.EndLine);

        // Identifier-internal $us$ must not falsely synthesize pg-dollar-quote engine attribution.
        Assert.Equal(FactTypes.SqlSchemaTableDeclared, afterTable.FactType);
    }

    [Fact]
    public void Internal_trailing_digit_preceded_and_double_dollar_identifiers_preserve_following_statements()
    {
        using var repo = new TempDirectory();
        File.WriteAllText(Path.Combine(repo.Path, "variants.sql"),
            "ALTER TABLE t ADD COLUMN amount$ integer;\n" +
            "ALTER TABLE t ADD COLUMN value1$us$ text;\n" +
            "ALTER TABLE t ADD COLUMN value_$us$ text;\n" +
            "ALTER TABLE t ADD COLUMN value$$ text;\n" +
            "ALTER TABLE t ADD COLUMN a$$us$ text;\n" +
            "CREATE TABLE tail_table (id int);\n");

        var facts = ExtractSchema(repo.Path);

        Assert.DoesNotContain(facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("classification") == "IncompleteDdlStatement");
        var columns = facts
            .Where(f => f.FactType is FactTypes.SqlSchemaColumnDeclared or FactTypes.PostgresSchemaColumnDeclared)
            .Select(f => f.Properties.GetValueOrDefault("columnName"))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("amount$", columns);
        Assert.Contains("value1$us$", columns);
        Assert.Contains("value_$us$", columns);
        Assert.Contains("value$$", columns);
        Assert.Contains("a$$us$", columns);

        var tail = Assert.Single(facts, f =>
            f.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared
            && f.Properties.GetValueOrDefault("tableName") == "tail_table");
        Assert.Equal(6, tail.Evidence.StartLine);
    }

    [Fact]
    public void Real_tagged_and_untagged_dollar_bodies_mask_inner_sql_and_preserve_following_statements()
    {
        using var repo = new TempDirectory();
        File.WriteAllText(Path.Combine(repo.Path, "bodies.sql"),
            "-- tracemap-sql-context: engine=postgresql\n" +
            "CREATE FUNCTION public.do_work() RETURNS void LANGUAGE plpgsql AS $fn$\n" +
            "BEGIN\n" +
            "    DROP TABLE secret_inner_table;\n" +
            "    CREATE TABLE hidden_inner_table (id int);\n" +
            "END;\n" +
            "$fn$;\n" +
            "CREATE TABLE visible_after_fn (id int);\n");

        var facts = ExtractSchema(repo.Path);
        var serialized = JsonSerializer.Serialize(facts);

        Assert.DoesNotContain("secret_inner_table", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden_inner_table", serialized, StringComparison.Ordinal);
        Assert.Contains(facts, f =>
            f.FactType == FactTypes.PostgresSchemaRoutineDeclared
            && f.Properties.GetValueOrDefault("routineName") == "do_work");
        var visible = Assert.Single(facts, f =>
            f.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared
            && f.Properties.GetValueOrDefault("tableName") == "visible_after_fn");
        Assert.Equal(8, visible.Evidence.StartLine);
        Assert.Equal(8, visible.Evidence.EndLine);
    }

    [Fact]
    public void Adjacent_dollar_quoted_bodies_and_non_identifier_adjacency_do_not_split_early()
    {
        using var repo = new TempDirectory();
        File.WriteAllText(Path.Combine(repo.Path, "adjacent.sql"),
            "SELECT $$first;DROP TABLE fake_a$$$$second;DROP TABLE fake_b$$;\n" +
            "SELECT 'lit'$$third;DROP TABLE fake_c$$, /*c*/$tag$fourth;DROP TABLE fake_d$tag$, ($u$fifth;DROP TABLE fake_e$u$);\n" +
            "CREATE TABLE after_adjacent (id int);\n");

        var facts = ExtractSchema(repo.Path);
        var serialized = JsonSerializer.Serialize(facts);

        Assert.DoesNotContain(facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("classification") == "IncompleteDdlStatement");
        foreach (var hidden in new[] { "fake_a", "fake_b", "fake_c", "fake_d", "fake_e" })
        {
            Assert.DoesNotContain(hidden, serialized, StringComparison.Ordinal);
        }

        var after = Assert.Single(facts, f =>
            f.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared
            && f.Properties.GetValueOrDefault("tableName") == "after_adjacent");
        Assert.Equal(3, after.Evidence.StartLine);
    }

    [Fact]
    public void Unterminated_dollar_quoted_body_emits_privacy_safe_incomplete_gap()
    {
        using var repo = new TempDirectory();
        File.WriteAllText(Path.Combine(repo.Path, "incomplete.sql"),
            "CREATE FUNCTION public.broken() RETURNS void LANGUAGE plpgsql AS $body$\n" +
            "BEGIN\n" +
            "    DROP TABLE secret_unterminated;\n" +
            "    CREATE TABLE hidden_unterminated (id int);\n");

        var facts = ExtractSchema(repo.Path);
        var serialized = JsonSerializer.Serialize(facts);

        Assert.Contains(facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("classification") == "IncompleteDdlStatement");
        Assert.DoesNotContain("secret_unterminated", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden_unterminated", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void Execution_context_comments_and_spans_survive_identifier_internal_dollar_tags()
    {
        using var repo = new TempDirectory();
        var sql =
            "-- tracemap-sql-context: engine=postgresql server=source database=source-data schema=application mode=manual step=validation-query\n" +
            "SELECT value$us$ FROM orders WHERE a = $1 AND b = $2;\n" +
            "-- tracemap-sql-context: step=destructive-operation\n" +
            "DROP TABLE obsolete_stage;\n";
        File.WriteAllText(Path.Combine(repo.Path, "ctx.sql"), sql);

        var statements = SqlExecutionContextExtractor.SplitStatements(sql);
        Assert.Equal(2, statements.Count);
        Assert.True(statements[0].LexicallyComplete);
        Assert.Equal(2, statements[0].StartLine);
        Assert.Equal(2, statements[0].EndLine);
        Assert.True(statements[1].LexicallyComplete);
        Assert.Equal(4, statements[1].StartLine);
        Assert.Equal(4, statements[1].EndLine);

        var comments = SqlExecutionContextExtractor.EnumerateActiveLineComments(sql);
        Assert.Equal(2, comments.Count);
        Assert.Equal(1, comments[0].Line);
        Assert.Equal(3, comments[1].Line);

        var manifest = Manifest();
        var inventory = FileInventory.Collect(repo.Path);
        var first = SqlExecutionContextExtractor.Extract(repo.Path, manifest, inventory);
        var second = SqlExecutionContextExtractor.Extract(repo.Path, manifest, inventory);

        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
        Assert.DoesNotContain(first, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("gapKind") == "IncompleteSqlStatement");
        var steps = first.Where(f => f.FactType == FactTypes.SqlExecutionContextDeclared).ToList();
        Assert.Equal(2, steps.Count);
        Assert.Contains(steps, s =>
            s.Evidence.StartLine == 1
            && s.Properties.GetValueOrDefault("statementOrdinal") == "1"
            && s.Properties.GetValueOrDefault("stepKind") == "validation-query");
        Assert.Contains(steps, s =>
            s.Evidence.StartLine == 3
            && s.Properties.GetValueOrDefault("statementOrdinal") == "2"
            && s.Properties.GetValueOrDefault("stepKind") == "destructive-operation");
    }

    [Fact]
    public void SqlShapeExtractor_handles_internal_dollars_parameters_and_adjacent_dollar_bodies()
    {
        var shape = SqlShapeExtractor.QueryShape(
            "SELECT value$us$ FROM orders WHERE a = $1 AND b = $2 AND c = $$x; FROM fake_a$$$$y; FROM fake_b$$");

        Assert.Equal("SELECT", shape.OperationName);
        Assert.Contains("orders", shape.TableNames);
        Assert.DoesNotContain("fake_a", shape.TableNames);
        Assert.DoesNotContain("fake_b", shape.TableNames);

        var paramShape = SqlShapeExtractor.QueryShape(
            "SELECT id FROM invoices WHERE a = $1 + $2 AND b = $1$2");
        Assert.Equal("SELECT", paramShape.OperationName);
        Assert.Contains("invoices", paramShape.TableNames);

        var longTag = "$" + new string('a', 65) + "$";
        var longShape = SqlShapeExtractor.QueryShape(
            $"SELECT {longTag} FROM phantom {longTag} AS payload FROM orders");
        Assert.Equal("SELECT", longShape.OperationName);
        Assert.Contains("orders", longShape.TableNames);
        Assert.DoesNotContain("phantom", longShape.TableNames);

        using var repo = new TempDirectory();
        File.WriteAllText(Path.Combine(repo.Path, "long_tag.sql"),
            $"CREATE FUNCTION public.long_fn() RETURNS void LANGUAGE plpgsql AS {longTag}\n" +
            "BEGIN\n" +
            "    DROP TABLE hidden_long_table;\n" +
            "END;\n" +
            $"{longTag};\n" +
            "CREATE TABLE after_long_fn (id int);\n");
        var longFacts = ExtractSchema(repo.Path);
        Assert.DoesNotContain("hidden_long_table", JsonSerializer.Serialize(longFacts), StringComparison.Ordinal);
        Assert.Single(longFacts, f =>
            f.FactType is FactTypes.SqlSchemaTableDeclared or FactTypes.PostgresSchemaTableDeclared
            && f.Properties.GetValueOrDefault("tableName") == "after_long_fn");

        // Combining marks and supplementary-plane Unicode letters stay part of the identifier before $tag$.
        var unicodeSql =
            "SELECT cafe\u0301$us$, col\U0001D400$us$ FROM unicode_orders;\n" +
            "CREATE TABLE after_unicode (id int);\n";
        var unicodeStmts = SqlExecutionContextExtractor.SplitStatements(unicodeSql);
        Assert.Equal(2, unicodeStmts.Count);
        Assert.All(unicodeStmts, s => Assert.True(s.LexicallyComplete));
        Assert.Equal(2, unicodeStmts[1].StartLine);

        var unicodeShape = SqlShapeExtractor.QueryShape("SELECT cafe\u0301$us$, col\U0001D400$us$ FROM unicode_orders");
        Assert.Equal("SELECT", unicodeShape.OperationName);
        Assert.Contains("unicode_orders", unicodeShape.TableNames);
    }

    private static IReadOnlyList<CodeFact> ExtractSchema(string root) =>
        PostgresSchemaMigrationExtractor.Extract(root, Manifest(), FileInventory.Collect(root));

    private static ScanManifest Manifest() => new(
        "scan-dollar-lexer-1022", "synthetic-sql-dollar-lexer", null, "test", "0123456789abcdef", "test", DateTimeOffset.UnixEpoch,
        "Level3SyntaxAnalysis", "NotRun", [], [], [], []);
}
