using System.Text;
using System.Text.Json;
using TraceMap.Core;
using TraceMap.Reporting;

namespace TraceMap.Tests;

public sealed class SqlSidecarOrdinalGapTests
{
    [Fact]
    public void Out_of_range_sidecar_ordinal_preserves_valid_binding_and_emits_gap_without_leaks()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "001.sql", """
            CREATE TABLE a (id int);
            CREATE TABLE b (id int);
            """);
        WriteFile(temp.Path, "001.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 7, "engineFamily": "postgresql", "serverRole": "admin", "databaseRole": "admin" }
              ]
            }
            """);

        var facts = Extract(temp.Path);
        var declared = Assert.Single(facts, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);
        Assert.Equal("1", declared.Properties["statementOrdinal"]);
        Assert.Equal("source", declared.Properties["serverRole"]);
        Assert.Equal("001.sql" + SqlExecutionContextExtractor.SidecarSuffix, declared.Evidence.FilePath);

        // Ordinal 2 stays undeclared (binding for ordinal 7 is never shifted onto statement 2).
        Assert.DoesNotContain(facts, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared
            && fact.Properties.GetValueOrDefault("statementOrdinal") == "2");

        var gap = Assert.Single(facts, IsUnattachedSidecarGap);
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        Assert.Equal("001.sql" + SqlExecutionContextExtractor.SidecarSuffix, gap.Evidence.FilePath);
        Assert.Equal("7", gap.Properties["statementOrdinal"]);
        Assert.Equal("sql-step-0007", gap.TargetSymbol);
        Assert.Equal("reduced", gap.Properties["coverage"]);
        Assert.Equal("missing-evidence", gap.Properties["contextClassification"]);

        var gapJson = JsonSerializer.Serialize(gap);
        Assert.DoesNotContain("admin", gapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE TABLE", gapJson, StringComparison.Ordinal);
        Assert.DoesNotContain(temp.Path, gapJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Sidecar_for_empty_comment_only_or_go_only_sql_reports_each_step()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "empty.sql", "");
        WriteFile(temp.Path, "empty.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 3, "engineFamily": "postgresql" },
                { "statementOrdinal": 1, "engineFamily": "unknown" }
              ]
            }
            """);
        WriteFile(temp.Path, "comments.sql", "-- comment only\n/* block */\n");
        WriteFile(temp.Path, "comments.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 2, "engineFamily": "postgresql" }
              ]
            }
            """);
        WriteFile(temp.Path, "go_only.sql", "GO\n  go -- sep\n");
        WriteFile(temp.Path, "go_only.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql" }
              ]
            }
            """);
        WriteFile(temp.Path, "malformed.sql", "");
        WriteFile(temp.Path, "malformed.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            { "schemaVersion": "sql-execution-context/v1", "steps": [], "unexpected": "sentinel-value" }
            """);

        var facts = Extract(temp.Path);
        var unattached = facts.Where(IsUnattachedSidecarGap).ToArray();

        Assert.Equal(4, unattached.Length);
        Assert.Equal(
            [
                ("comments.sql" + SqlExecutionContextExtractor.SidecarSuffix, "2"),
                ("empty.sql" + SqlExecutionContextExtractor.SidecarSuffix, "1"),
                ("empty.sql" + SqlExecutionContextExtractor.SidecarSuffix, "3"),
                ("go_only.sql" + SqlExecutionContextExtractor.SidecarSuffix, "1")
            ],
            unattached
                .Select(fact => (fact.Evidence.FilePath, fact.Properties["statementOrdinal"]))
                .OrderBy(item => item.FilePath, StringComparer.Ordinal)
                .ThenBy(item => int.Parse(item.Item2))
                .ToArray());

        Assert.Contains(facts, fact => fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.DatabaseSqlContextGap
            && fact.Evidence.FilePath == "malformed.sql" + SqlExecutionContextExtractor.SidecarSuffix
            && fact.Properties.GetValueOrDefault("gapKind") == "invalid-context-sidecar");
        Assert.DoesNotContain("sentinel-value", JsonSerializer.Serialize(facts), StringComparison.Ordinal);
    }

    [Fact]
    public void In_range_sidecar_ordinals_emit_no_unattached_sidecar_gap()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "valid.sql", """
            CREATE TABLE a (id int);
            CREATE TABLE b (id int);
            """);
        WriteFile(temp.Path, "valid.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 2, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data" }
              ]
            }
            """);

        var facts = Extract(temp.Path);
        Assert.DoesNotContain(facts, IsUnattachedSidecarGap);
        Assert.DoesNotContain(facts, IsAmbiguousSidecarGap);
        Assert.Equal(2, facts.Count(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared));
    }

    [Fact]
    public void Go_batches_and_preexisting_sidecar_preserve_in_range_and_flag_out_of_range()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "batches.sql", """
            CREATE TABLE a (id int);
            GO
            CREATE TABLE b (id int);
            GO
            ALTER TABLE b ADD COLUMN name text;
            """);
        WriteFile(temp.Path, "batches.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 2, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 3, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 7, "engineFamily": "postgresql", "serverRole": "admin", "databaseRole": "admin" }
              ]
            }
            """);
        // Trailing GO previously produced a synthetic ordinal 2; now ordinal 2 is flagged out-of-range.
        WriteFile(temp.Path, "trailing_go.sql", """
            CREATE TABLE only_one (id int);
            GO
            """);
        WriteFile(temp.Path, "trailing_go.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 2, "engineFamily": "unknown" }
              ]
            }
            """);

        var facts = Extract(temp.Path);
        Assert.Equal(3, facts.Count(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared
            && fact.Evidence.FilePath == "batches.sql" + SqlExecutionContextExtractor.SidecarSuffix));
        var batchesGap = Assert.Single(facts, fact => IsUnattachedSidecarGap(fact)
            && fact.Evidence.FilePath == "batches.sql" + SqlExecutionContextExtractor.SidecarSuffix);
        Assert.Equal("7", batchesGap.Properties["statementOrdinal"]);

        Assert.Single(facts, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared
            && fact.Evidence.FilePath == "trailing_go.sql" + SqlExecutionContextExtractor.SidecarSuffix
            && fact.Properties.GetValueOrDefault("statementOrdinal") == "1");
        var trailingGap = Assert.Single(facts, fact => IsUnattachedSidecarGap(fact)
            && fact.Evidence.FilePath == "trailing_go.sql" + SqlExecutionContextExtractor.SidecarSuffix);
        Assert.Equal("2", trailingGap.Properties["statementOrdinal"]);
        Assert.DoesNotContain(facts, IsAmbiguousSidecarGap);
    }

    [Fact]
    public void Downstream_runbook_surfaces_unattached_sidecar_gap_and_is_deterministic()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "001.sql", "SELECT 1;\n");
        WriteFile(temp.Path, "001.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 4, "engineFamily": "postgresql", "serverRole": "admin", "databaseRole": "admin" }
              ]
            }
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var first = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var second = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var packet = SqlRunbookPacketBuilder.Build(new ScanResult(manifest, first, inventory));

        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
        var gap = Assert.Single(packet.Gaps, item => item.Code == "unattached-context-sidecar-step");
        Assert.Equal("context", gap.Category);
        Assert.Equal("001.sql" + SqlExecutionContextExtractor.SidecarSuffix, gap.Evidence.FilePath);
        Assert.Equal("reduced", packet.Coverage.Status);
    }

    [Fact]
    public void Semicolon_omitted_go_split_rejects_ambiguous_in_range_sidecar_ordinal_without_shifting()
    {
        // Old ordinal 2 referred to "SELECT 3;"; after GO splitting, ordinal 2 is "SELECT 2;".
        // The v1 sidecar cannot prove which statement was intended, so neither statement may
        // receive those roles or engine; emit an explicit privacy-safe gap instead.
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "retarget.sql", """
            SELECT 1
            GO
            SELECT 2;
            SELECT 3;
            """);
        WriteFile(temp.Path, "retarget.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 2, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data" }
              ]
            }
            """);

        var facts = Extract(temp.Path);

        Assert.DoesNotContain(facts, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);
        Assert.DoesNotContain(facts, IsUnattachedSidecarGap);
        var gap = Assert.Single(facts, IsAmbiguousSidecarGap);
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        Assert.Equal("retarget.sql" + SqlExecutionContextExtractor.SidecarSuffix, gap.Evidence.FilePath);
        Assert.Equal("2", gap.Properties["statementOrdinal"]);
        Assert.Equal("sql-step-0002", gap.TargetSymbol);
        Assert.Equal("reduced", gap.Properties["coverage"]);
        Assert.Equal("missing-evidence", gap.Properties["contextClassification"]);

        var gapJson = JsonSerializer.Serialize(gap);
        Assert.DoesNotContain("archive-target", gapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", gapJson, StringComparison.Ordinal);
        Assert.DoesNotContain(temp.Path, gapJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Merged_first_statement_and_repeated_identical_shapes_are_flagged_ambiguous_by_span()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "repeated.sql", """
            SELECT 1
            GO
            SELECT 1;
            SELECT 1;
            """);
        WriteFile(temp.Path, "repeated.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 2, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data" },
                { "statementOrdinal": 3, "engineFamily": "postgresql", "serverRole": "admin", "databaseRole": "admin" },
                { "statementOrdinal": 7, "engineFamily": "postgresql", "serverRole": "admin", "databaseRole": "admin" }
              ]
            }
            """);

        var facts = Extract(temp.Path);

        Assert.DoesNotContain(facts, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);
        var ambiguous = facts.Where(IsAmbiguousSidecarGap).ToArray();
        Assert.Equal(["1", "2", "3"], ambiguous.Select(fact => fact.Properties["statementOrdinal"]).Order(StringComparer.Ordinal).ToArray());
        var outOfRange = Assert.Single(facts, IsUnattachedSidecarGap);
        Assert.Equal("7", outOfRange.Properties["statementOrdinal"]);
    }

    [Fact]
    public void Unaffected_prefix_multiple_batches_inline_directives_and_non_separator_go_behave_conservatively()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "mixed_batches.sql", """
            SELECT 1;
            SELECT 2;
            GO
            SELECT 3
            GO
            -- tracemap-sql-context: engine=postgresql server=source database=source-data
            SELECT 4;
            GO
            SELECT 5;
            """);
        WriteFile(temp.Path, "mixed_batches.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "admin", "databaseRole": "admin" },
                { "statementOrdinal": 2, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 3, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data" },
                { "statementOrdinal": 4, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data" },
                { "statementOrdinal": 5, "engineFamily": "postgresql", "serverRole": "admin", "databaseRole": "admin" }
              ]
            }
            """);
        WriteFile(temp.Path, "quoted_go.sql", """
            SELECT 'line1
            GO
            line2' AS note;
            /*
            GO
            */
            SELECT 2;
            """);
        WriteFile(temp.Path, "quoted_go.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data" },
                { "statementOrdinal": 2, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data" }
              ]
            }
            """);

        var facts = Extract(temp.Path);

        var mixedSidecarDeclared = facts.Where(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared
            && fact.Evidence.FilePath == "mixed_batches.sql" + SqlExecutionContextExtractor.SidecarSuffix).ToArray();
        Assert.Equal(["1", "2"], mixedSidecarDeclared.Select(fact => fact.Properties["statementOrdinal"]).Order(StringComparer.Ordinal).ToArray());

        var mixedAmbiguous = facts.Where(fact => IsAmbiguousSidecarGap(fact)
            && fact.Evidence.FilePath == "mixed_batches.sql" + SqlExecutionContextExtractor.SidecarSuffix).ToArray();
        Assert.Equal(["3", "4", "5"], mixedAmbiguous.Select(fact => fact.Properties["statementOrdinal"]).Order(StringComparer.Ordinal).ToArray());

        // Independent inline directive on statement 4 survives cleanly without false conflict against ambiguous sidecar.
        var inlineDeclared = Assert.Single(facts, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared
            && fact.Evidence.FilePath == "mixed_batches.sql");
        Assert.Equal("4", inlineDeclared.Properties["statementOrdinal"]);
        Assert.Equal("directive", inlineDeclared.Properties["declarationSource"]);
        Assert.Equal("source", inlineDeclared.Properties["serverRole"]);
        Assert.DoesNotContain(facts, fact => fact.Properties.GetValueOrDefault("gapKind") == "conflicting-declarations");

        // GO inside comments and string literals does not split and causes zero ambiguity.
        var quotedDeclared = facts.Where(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared
            && fact.Evidence.FilePath == "quoted_go.sql" + SqlExecutionContextExtractor.SidecarSuffix).ToArray();
        Assert.Equal(["1", "2"], quotedDeclared.Select(fact => fact.Properties["statementOrdinal"]).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(facts, fact => IsAmbiguousSidecarGap(fact)
            && fact.Evidence.FilePath == "quoted_go.sql" + SqlExecutionContextExtractor.SidecarSuffix);
    }

    [Fact]
    public void Ambiguous_sidecar_ordinal_cannot_promote_postgres_schema_facts_via_resolve_explicit_engines()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "schema_shift.sql", """
            CREATE TABLE prefix_ok (id int);
            CREATE TABLE merged_a (id int)
            GO
            CREATE TABLE shifted_b (id int);
            -- tracemap-sql-context: engine=postgresql
            CREATE TABLE inline_c (id int);
            """);
        WriteFile(temp.Path, "schema_shift.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 1, "engineFamily": "postgresql" },
                { "statementOrdinal": 2, "engineFamily": "postgresql" },
                { "statementOrdinal": 3, "engineFamily": "postgresql" }
              ]
            }
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var schema = PostgresSchemaMigrationExtractor.Extract(temp.Path, manifest, inventory);
        var context = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);

        // Unaffected prefix (ordinal 1) keeps PostgreSQL attribution from sidecar.
        Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "prefix_ok");
        // Merged and shifted statements (ordinals 2 & 3) must NOT be promoted to PostgresSchema* via ambiguous sidecar.
        Assert.Single(schema, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared && fact.TargetSymbol == "merged_a");
        Assert.Single(schema, fact => fact.FactType == FactTypes.SqlSchemaTableDeclared && fact.TargetSymbol == "shifted_b");
        Assert.DoesNotContain(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared
            && fact.TargetSymbol is "merged_a" or "shifted_b");
        // Independent inline directive on statement 4 still attributes inline_c to PostgreSQL.
        Assert.Single(schema, fact => fact.FactType == FactTypes.PostgresSchemaTableDeclared && fact.TargetSymbol == "inline_c");
        // Mixed file stays on neutral SqlMigrationFileDeclared surface.
        Assert.Single(schema, fact => fact.FactType == FactTypes.SqlMigrationFileDeclared);
        Assert.DoesNotContain(schema, fact => fact.FactType == FactTypes.PostgresMigrationFileDeclared);

        var ambiguous = context.Where(IsAmbiguousSidecarGap).ToArray();
        Assert.Equal(["2", "3"], ambiguous.Select(fact => fact.Properties["statementOrdinal"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Ambiguous_sidecar_never_promotes_archive_links_permissions_or_runbook_and_is_deterministic()
    {
        using var temp = new TempDirectory();
        WriteFile(temp.Path, "archive_shift.sql", """
            SELECT 1
            GO
            CREATE EXTENSION postgres_fdw;
            CREATE SERVER fixture_server FOREIGN DATA WRAPPER postgres_fdw;
            GRANT USAGE ON FOREIGN SERVER fixture_server TO fixture_operator;
            CREATE USER MAPPING FOR fixture_operator SERVER fixture_server;
            """);
        WriteFile(temp.Path, "archive_shift.sql" + SqlExecutionContextExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-execution-context/v1",
              "steps": [
                { "statementOrdinal": 2, "engineFamily": "postgresql", "serverRole": "source", "databaseRole": "source-data", "schemaRole": "extension", "executionMode": "manual" },
                { "statementOrdinal": 3, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data", "schemaRole": "archive", "executionMode": "manual" },
                { "statementOrdinal": 4, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data", "schemaRole": "archive", "executionMode": "manual" },
                { "statementOrdinal": 5, "engineFamily": "postgresql", "serverRole": "archive-target", "databaseRole": "archive-data", "schemaRole": "archive", "executionMode": "manual" }
              ]
            }
            """);

        var manifest = CreateManifest();
        var inventory = FileInventory.Collect(temp.Path);
        var first = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var second = SqlExecutionContextExtractor.Extract(temp.Path, manifest, inventory);
        var packet = SqlRunbookPacketBuilder.Build(new ScanResult(manifest, first, inventory));

        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));

        // No declared context, no declared archive-link context/direction, and no present-in-scripts promotion.
        Assert.DoesNotContain(first, fact => fact.FactType == FactTypes.SqlExecutionContextDeclared);
        var surfaces = first.Where(fact => fact.FactType == FactTypes.DatabaseLinkSurfaceDeclared).ToArray();
        Assert.NotEmpty(surfaces);
        Assert.All(surfaces, surface => Assert.Equal("inferred-or-unknown", surface.Properties["contextEvidence"]));
        Assert.DoesNotContain(first, fact => fact.FactType == FactTypes.DatabaseLinkEdgeCandidate);

        var usageCoverage = Assert.Single(first, fact => fact.FactType == FactTypes.DatabasePrerequisiteEvidence
            && fact.Properties.GetValueOrDefault("candidateCapability") == "usage-foreign-server");
        Assert.NotEqual("present-in-scripts", usageCoverage.Properties["evidenceStatus"]);
        Assert.Equal("unknown", usageCoverage.Properties["evidenceStatus"]);
        Assert.Equal("reduced-operation-evidence", usageCoverage.Properties["reasonCode"]);

        var ambiguousGaps = packet.Gaps.Where(gap => gap.Code == "ambiguous-context-sidecar-ordinal").ToArray();
        Assert.Equal(4, ambiguousGaps.Length);
        Assert.All(ambiguousGaps, gap =>
        {
            Assert.Equal("context", gap.Category);
            Assert.Equal("archive_shift.sql" + SqlExecutionContextExtractor.SidecarSuffix, gap.Evidence.FilePath);
        });
        Assert.Equal("reduced", packet.Coverage.Status);
        var report = MarkdownReportWriter.Build(new ScanResult(manifest, first, inventory));
        Assert.Contains("ambiguous-context-sidecar-ordinal", report, StringComparison.Ordinal);
        var serialized = JsonSerializer.Serialize(packet) + report;
        Assert.DoesNotContain("fixture_server", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture_operator", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(temp.Path, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void Large_script_with_many_sidecar_steps_classifies_prefix_ambiguous_and_out_of_range_linearly()
    {
        using var temp = new TempDirectory();
        const int prefixCount = 600;
        const int shiftedCount = 600;
        var sql = new StringBuilder();
        for (var i = 1; i <= prefixCount; i++)
        {
            sql.AppendLine($"SELECT {i};");
        }
        // Merged batch without semicolon before GO shifts all following ordinals.
        sql.AppendLine("SELECT 10000");
        sql.AppendLine("GO");
        for (var i = 1; i < shiftedCount; i++)
        {
            sql.AppendLine($"SELECT {20000 + i};");
        }

        var steps = new List<object>(prefixCount + shiftedCount + 1);
        for (var ordinal = 1; ordinal <= prefixCount + shiftedCount; ordinal++)
        {
            steps.Add(new { statementOrdinal = ordinal, engineFamily = "postgresql", serverRole = "source", databaseRole = "source-data" });
        }
        steps.Add(new { statementOrdinal = prefixCount + shiftedCount + 50, engineFamily = "postgresql" });

        WriteFile(temp.Path, "large.sql", sql.ToString());
        WriteFile(temp.Path, "large.sql" + SqlExecutionContextExtractor.SidecarSuffix, JsonSerializer.Serialize(new
        {
            schemaVersion = "sql-execution-context/v1",
            steps
        }));

        var facts = Extract(temp.Path);

        Assert.Equal(prefixCount, facts.Count(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared));
        Assert.Equal(shiftedCount, facts.Count(IsAmbiguousSidecarGap));
        var outOfRange = Assert.Single(facts, IsUnattachedSidecarGap);
        Assert.Equal((prefixCount + shiftedCount + 50).ToString(), outOfRange.Properties["statementOrdinal"]);
    }

    private static IReadOnlyList<CodeFact> Extract(string repoPath) =>
        SqlExecutionContextExtractor.Extract(repoPath, CreateManifest(), FileInventory.Collect(repoPath));

    private static bool IsUnattachedSidecarGap(CodeFact fact) =>
        fact.FactType == FactTypes.AnalysisGap
        && fact.RuleId == RuleIds.DatabaseSqlContextGap
        && fact.Properties.GetValueOrDefault("gapKind") == "unattached-context-sidecar-step";

    private static bool IsAmbiguousSidecarGap(CodeFact fact) =>
        fact.FactType == FactTypes.AnalysisGap
        && fact.RuleId == RuleIds.DatabaseSqlContextGap
        && fact.Properties.GetValueOrDefault("gapKind") == "ambiguous-context-sidecar-ordinal";

    private static void WriteFile(string directory, string name, string text)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), text);
    }

    private static ScanManifest CreateManifest() => new(
        "scan-sql-sidecar-test",
        "synthetic-sql-sidecar",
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
