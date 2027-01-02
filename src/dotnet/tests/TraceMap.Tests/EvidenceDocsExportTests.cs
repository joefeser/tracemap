using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using TraceMap.Cli;
using TraceMap.Core;
using TraceMap.Reporting;

namespace TraceMap.Tests;

public sealed class EvidenceDocsExportTests
{
    [Theory]
    [InlineData("database.framework-migration.declaration.v1")]
    [InlineData("database.framework-migration.operation.v1")]
    public async Task Gap_only_export_retains_framework_consumer_gaps_from_non_gap_facts(string rule)
    {
        using var temp = new TempDirectory();
        var index = CreateSingleIndex(temp.Path);
        await using (var connection = new SqliteConnection($"Data Source={index}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "update facts set rule_id = $rule;";
            command.Parameters.AddWithValue("$rule", rule);
            await command.ExecuteNonQueryAsync();
        }
        var narrow = await EvidenceDocsExporter.ExportAsync(new(index, Path.Combine(temp.Path, "narrow"), Families: "gap"));
        var broad = await EvidenceDocsExporter.ExportAsync(new(index, Path.Combine(temp.Path, "broad")));
        var narrowGaps = narrow.Chunks.SelectMany(chunk => chunk.Gaps)
            .Where(gap => gap.Reason == "framework-migration-consumer-unsupported").ToArray();
        Assert.NotEmpty(narrowGaps);
        Assert.Equal(broad.Chunks.SelectMany(chunk => chunk.Gaps).Count(gap => gap.Reason == "framework-migration-consumer-unsupported"), narrowGaps.Length);
    }

    [Theory]
    [InlineData("webforms-modernization,limitation", "None")]
    [InlineData("webforms-modernization,gap,limitation", "GapsOnly")]
    [InlineData("webforms-modernization,data-surface", "All")]
    public void Docs_export_bounds_index_fact_loading_to_selected_families(
        string families,
        string expected)
    {
        Assert.Equal(expected, EvidenceDocsExporter.ResolveIndexFactLoadMode(families.Split(',')).ToString());
    }

    [Fact]
    public async Task Docs_export_emits_valid_bounded_query_recipes_and_typed_retrieval_hints()
    {
        using var temp = new TempDirectory();
        var singlePath = CreateSingleIndex(temp.Path);
        var combinedPath = CreateCombinedIndex(temp.Path);
        var outputPath = Path.Combine(temp.Path, "docs-query-recipes");

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(combinedPath, outputPath));

        Assert.Contains("query-recipes.json", result.PlannedFiles);
        Assert.Contains("QUERY_RECIPES.md", result.PlannedFiles);
        Assert.Contains(result.Manifest.Outputs, output => output.Path == "query-recipes.json");
        Assert.Contains(result.Manifest.Outputs, output => output.Path == "QUERY_RECIPES.md");
        var recipesMarkdown = await File.ReadAllTextAsync(Path.Combine(outputPath, "QUERY_RECIPES.md"));
        Assert.DoesNotContain('\r', recipesMarkdown);
        Assert.True(EvidenceDocsExporter.IsSelfConsistentMarkdown(recipesMarkdown));
        Assert.True(EvidenceDocsExporter.IsSelfConsistentMarkdown(recipesMarkdown.Replace("\n", "\r\n", StringComparison.Ordinal)));
        var catalog = EvidenceDocsQueryRecipes.Build();
        Assert.Equal("tracemap-evidence-query-recipes.v1", catalog.SchemaVersion);
        Assert.Equal(10, catalog.Recipes.Count);
        Assert.Equal(EvidenceDocsQueryRecipes.RenderJson(catalog), EvidenceDocsQueryRecipes.RenderJson(EvidenceDocsQueryRecipes.Build()));
        Assert.All(catalog.Recipes, recipe =>
        {
            Assert.Equal("docs-export.query-recipe.v1", recipe.RuleId);
            Assert.All(recipe.SqlByInputKind.Values, sql =>
            {
                Assert.StartsWith("select ", sql.Trim(), StringComparison.OrdinalIgnoreCase);
                Assert.Contains("limit $limit", sql, StringComparison.OrdinalIgnoreCase);
            });
            Assert.Contains("source_index_id = $source_index_id", recipe.SqlByInputKind["combined-index"], StringComparison.Ordinal);
            Assert.DoesNotContain("$source_index_id", recipe.SqlByInputKind["single-index"], StringComparison.Ordinal);
        });
        Assert.Contains(result.Chunks, chunk => chunk.RetrievalHints.Any(hint => hint.RecipeId == "fact-by-id"));
        Assert.Contains(result.Chunks, chunk => chunk.RetrievalHints.Any(hint => hint.RecipeId == "facts-by-file-span"));
        Assert.All(result.Chunks.SelectMany(chunk => chunk.RetrievalHints), hint => Assert.Equal("combined-index", hint.InputKind));
        Assert.All(result.Chunks.SelectMany(chunk => chunk.RetrievalHints), hint =>
        {
            var recipe = Assert.Single(catalog.Recipes, recipe => recipe.RecipeId == hint.RecipeId);
            Assert.Equal("docs-export.retrieval-hint.v1", hint.RuleId);
            Assert.Equal(EvidenceTiers.Tier2Structural, hint.EvidenceTier);
            Assert.NotEmpty(hint.Parameters);
            Assert.NotEmpty(hint.SupportingIds);
            Assert.Equal(
                recipe.Parameters
                    .Where(parameter => parameter.RequiredForInputKinds.Contains(hint.InputKind, StringComparer.Ordinal))
                    .Select(parameter => parameter.Name)
                    .OrderBy(value => value, StringComparer.Ordinal),
                hint.Parameters.Keys.OrderBy(value => value, StringComparer.Ordinal));
            Assert.InRange(int.Parse(hint.Parameters["limit"]), 1, 1000);
            if (hint.InputKind == "combined-index") Assert.NotEmpty(hint.Parameters["source_index_id"]);
        });

        await EnsureCallRecipeTableAsync(singlePath, combined: false);
        await EnsureCallRecipeTableAsync(combinedPath, combined: true);
        await AddCombinedCrossSourceDuplicateAsync(combinedPath);
        await AssertRecipesExecuteAsync(singlePath, "single-index", catalog);
        await AssertRecipesExecuteAsync(combinedPath, "combined-index", catalog);
        await AssertCombinedRecipeIsSourceScopedAsync(combinedPath, catalog);

        var unsafeCatalog = catalog with
        {
            Recipes = [catalog.Recipes[0] with
            {
                SqlByInputKind = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["combined-index"] = "delete from combined_facts;",
                    ["single-index"] = "delete from facts;"
                }
            }, .. catalog.Recipes.Skip(1)]
        };
        Assert.Throws<InvalidOperationException>(() => EvidenceDocsQueryRecipes.Validate(unsafeCatalog));
    }

    [Fact]
    public async Task Docs_export_packages_static_dispatch_candidates_as_weak_review_evidence()
    {
        using var temp = new TempDirectory();
        var combinedPath = await StaticDispatchCandidateConsumerFixture.CreateCombinedIndexAsync(temp.Path);
        var firstOut = Path.Combine(temp.Path, "docs-dispatch-a");
        var secondOut = Path.Combine(temp.Path, "docs-dispatch-b");

        var first = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(combinedPath, firstOut));
        await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(combinedPath, secondOut));

        var chunk = Assert.Single(first.Chunks, candidate =>
            candidate.ChunkFamily == "dependency-surface"
            && candidate.ChunkType == "weak-static-evidence"
            && candidate.RuleIds.Contains("docs-export.chunk.dispatch-candidate.v1", StringComparer.Ordinal));
        Assert.Contains("combined.dispatch-candidate.v1", chunk.RuleIds);
        Assert.Equal("weak-static-evidence", chunk.Claim.Kind);
        Assert.Contains("weak-evidence-question", chunk.QuestionFamilies);
        var citation = Assert.Single(chunk.Citations);
        Assert.Equal("1111111111111111111111111111111111111111", citation.CommitSha);
        Assert.Equal("Services/OrderService.cs", citation.FilePath);
        Assert.Equal(18, citation.StartLine);
        Assert.Contains("combined.dispatch-candidate.v1", citation.RuleIds);
        Assert.NotEmpty(citation.SupportingFactIds);
        Assert.NotEmpty(citation.SupportingEdgeIds);
        Assert.Contains(chunk.Limitations, limitation => limitation.Message.Contains("do not prove runtime dispatch", StringComparison.Ordinal));
        Assert.DoesNotContain("selected implementation is", chunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(firstOut, "chunks.jsonl")),
            await File.ReadAllTextAsync(Path.Combine(secondOut, "chunks.jsonl")));

        var vaultOut = Path.Combine(temp.Path, "vault");
        await VaultExporter.ExportAsync(new VaultExportOptions(combinedPath, vaultOut, Format: "json"));
        var fromVault = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            combinedPath,
            Path.Combine(temp.Path, "docs-from-vault"),
            VaultGraphPaths: [Path.Combine(vaultOut, "graph.json")],
            Families: "dependency-surface,gap,limitation"));
        Assert.Contains(fromVault.Chunks, candidate =>
            candidate.Title == "Vault static dispatch candidate evidence"
            && candidate.Claim.Kind == "weak-static-evidence"
            && candidate.BodyMarkdown.Contains("Symbol-backed dispatch candidates | `1`", StringComparison.Ordinal)
            && candidate.SupportingIds.Any(id => id.StartsWith("edge:", StringComparison.Ordinal)));
    }

    private static async Task AssertRecipesExecuteAsync(string indexPath, string inputKind, EvidenceQueryRecipeCatalog catalog)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = indexPath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString());
        await connection.OpenAsync();
        foreach (var recipe in catalog.Recipes)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = recipe.SqlByInputKind[inputKind];
            foreach (var parameter in recipe.Parameters.Where(parameter => parameter.RequiredForInputKinds.Contains(inputKind, StringComparer.Ordinal)))
            {
                object value = parameter.Name switch
                {
                    "limit" => 1,
                    "start_line" or "end_line" => 1,
                    _ => "not-present"
                };
                command.Parameters.AddWithValue($"${parameter.Name}", value);
            }
            await using var reader = await command.ExecuteReaderAsync();
            Assert.Equal(recipe.ResultFields.Count, reader.FieldCount);
        }
    }

    private static async Task EnsureCallRecipeTableAsync(string indexPath, bool combined)
    {
        await using var connection = new SqliteConnection($"Data Source={indexPath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = combined
            ? """
              create table if not exists combined_call_edges (
                combined_fact_id text primary key, source_index_id text not null, commit_sha text not null,
                rule_id text not null, evidence_tier text not null, caller_symbol text, callee_symbol text not null,
                call_kind text, file_path text not null, start_line integer not null, end_line integer not null
              );
              """
            : """
              create table if not exists call_edges (
                fact_id text primary key, commit_sha text not null, rule_id text not null, evidence_tier text not null,
                caller_symbol text, callee_symbol text not null, call_kind text, file_path text not null,
                start_line integer not null, end_line integer not null
              );
              """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AddCombinedCrossSourceDuplicateAsync(string indexPath)
    {
        await using var connection = new SqliteConnection($"Data Source={indexPath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            insert into combined_facts
            select 'source-client:fact-route-copy', 'source-client', 'fact-route-copy', 'scan-client', 'scan-client', repo,
                   '2222222222222222222222222222222222222222', project_path, fact_type, rule_id, evidence_tier,
                   source_symbol, target_symbol, contract_element, file_path, start_line, end_line, snippet_hash,
                   properties_json, payload_json
            from combined_facts where combined_fact_id = 'source-api:fact-route';
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertCombinedRecipeIsSourceScopedAsync(string indexPath, EvidenceQueryRecipeCatalog catalog)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = indexPath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString());
        await connection.OpenAsync();
        foreach (var (recipeId, parameters) in new[]
        {
            ("facts-by-file-span", new Dictionary<string, object>
            {
                ["file_path"] = "src/Api/OrdersController.cs", ["start_line"] = 20, ["end_line"] = 22
            }),
            ("facts-by-symbol", new Dictionary<string, object> { ["symbol"] = "OrdersController.Get" })
        })
        {
            var recipe = Assert.Single(catalog.Recipes, item => item.RecipeId == recipeId);
            await using var command = connection.CreateCommand();
            command.CommandText = recipe.SqlByInputKind["combined-index"];
            command.Parameters.AddWithValue("$source_index_id", "source-api");
            command.Parameters.AddWithValue("$limit", 100);
            foreach (var parameter in parameters) command.Parameters.AddWithValue($"${parameter.Key}", parameter.Value);
            await using var reader = await command.ExecuteReaderAsync();
            var sourceIds = new List<string>();
            while (await reader.ReadAsync()) sourceIds.Add(reader.GetString(1));
            Assert.NotEmpty(sourceIds);
            Assert.All(sourceIds, sourceId => Assert.Equal("source-api", sourceId));
        }
    }

    [Fact]
    public async Task Docs_export_scopes_dispatch_gaps_to_their_owning_source()
    {
        using var temp = new TempDirectory();
        var combinedPath = await StaticDispatchCandidateConsumerFixture.CreateCombinedIndexAsync(
            temp.Path,
            includeUnsupportedRegistration: true,
            includeSecondSource: true);

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            combinedPath,
            Path.Combine(temp.Path, "docs-source-scoped-gap"),
            Families: "dependency-surface,gap,limitation"));

        var chunk = Assert.Single(result.Chunks, candidate =>
            candidate.Title == "Static dispatch candidate review context");
        var gap = Assert.Single(chunk.Gaps, candidate => candidate.Reason == "UnsupportedRegistrationShape");
        var source = Assert.Single(gap.SourceRefs);
        Assert.False(string.IsNullOrWhiteSpace(source.SourceId));
    }

    [Fact]
    public async Task Docs_export_writes_deterministic_markdown_jsonl_and_manifest()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(temp.Path, reverseFactOrder: false);
        var firstOut = Path.Combine(temp.Path, "docs-a");
        var secondOut = Path.Combine(temp.Path, "docs-b");

        var first = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, firstOut));
        var second = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(CreateCombinedIndex(temp.Path, reverseFactOrder: true), secondOut));

        Assert.Equal("tracemap-evidence-docs.v1", first.Manifest.SchemaVersion);
        Assert.Equal("local-only", first.Manifest.Generator.GeneratedAt);
        Assert.Contains(first.Chunks, chunk => chunk.ChunkFamily == "source-overview");
        Assert.Contains(first.Chunks, chunk => chunk.ChunkFamily == "endpoint");
        Assert.Contains(first.Chunks, chunk => chunk.ChunkFamily == "query-sql-shape");
        Assert.All(first.Chunks.Where(chunk => chunk.ChunkType == "claim"), chunk =>
        {
            Assert.NotEmpty(chunk.RuleIds);
            Assert.NotEmpty(chunk.EvidenceTiers);
            Assert.NotEmpty(chunk.SourceRefs);
            Assert.NotEmpty(chunk.Citations);
            Assert.NotEmpty(chunk.CoverageLabels);
        });
        Assert.True(EvidenceDocsExporter.IsSelfConsistentManifest(await File.ReadAllTextAsync(Path.Combine(firstOut, "manifest.json"))));
        Assert.True(EvidenceDocsExporter.IsSelfConsistentMarkdown(await File.ReadAllTextAsync(Path.Combine(firstOut, "README.md"))));
        Assert.True(EvidenceDocsExporter.IsSelfConsistentMarkdown(await File.ReadAllTextAsync(Path.Combine(firstOut, "index.md"))));
        Assert.True(EvidenceDocsExporter.IsSelfConsistentMarkdown(await File.ReadAllTextAsync(Path.Combine(firstOut, "chunks", "endpoint", "index.md"))));
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(firstOut, "chunks.jsonl")),
            await File.ReadAllTextAsync(Path.Combine(secondOut, "chunks.jsonl")));
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(firstOut, "README.md")),
            await File.ReadAllTextAsync(Path.Combine(secondOut, "README.md")));
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(firstOut, "chunks", "endpoint", "index.md")),
            await File.ReadAllTextAsync(Path.Combine(secondOut, "chunks", "endpoint", "index.md")));

        var jsonl = await File.ReadAllLinesAsync(Path.Combine(firstOut, "chunks.jsonl"));
        Assert.All(jsonl, line =>
        {
            using var document = JsonDocument.Parse(line);
            Assert.Equal("tracemap-evidence-docs.v1", document.RootElement.GetProperty("schemaVersion").GetString());
            Assert.True(document.RootElement.TryGetProperty("bodyMarkdown", out _));
            Assert.True(document.RootElement.TryGetProperty("sectionTitle", out var sectionTitle));
            Assert.False(string.IsNullOrWhiteSpace(sectionTitle.GetString()));
            Assert.True(document.RootElement.TryGetProperty("questionFamilies", out var questionFamilies));
            Assert.Equal(JsonValueKind.Array, questionFamilies.ValueKind);
            Assert.True(document.RootElement.TryGetProperty("claim", out var claim));
            Assert.True(claim.TryGetProperty("kind", out _));
            Assert.True(claim.TryGetProperty("text", out _));
            Assert.True(claim.TryGetProperty("ruleIds", out _));
            Assert.True(claim.TryGetProperty("evidenceTiers", out _));
            Assert.True(document.RootElement.TryGetProperty("links", out var links));
            Assert.Equal(JsonValueKind.Array, links.ValueKind);
            Assert.Contains(links.EnumerateArray(), link =>
                link.GetProperty("linkId").GetString() == "family-index"
                && link.GetProperty("target").GetString() == $"chunks/{document.RootElement.GetProperty("chunkFamily").GetString()}/index.md");
            Assert.All(links.EnumerateArray(), link =>
            {
                var target = link.GetProperty("target").GetString();
                Assert.False(string.IsNullOrWhiteSpace(target));
                Assert.DoesNotContain("..", target, StringComparison.Ordinal);
                Assert.False(Path.IsPathRooted(target!));
            });
        });

        Assert.Contains(first.Chunks, chunk => chunk.ChunkFamily == "endpoint" && chunk.QuestionFamilies.Contains("endpoint-question"));
        Assert.Contains(first.Chunks, chunk => chunk.ChunkFamily == "query-sql-shape" && chunk.QuestionFamilies.Contains("data-surface-question"));
        Assert.Contains(first.Chunks, chunk => chunk.QuestionFamilies.Contains("weak-evidence-question") && chunk.Claim.Kind is "weak-static-evidence" or "gap-statement");
        var chunkMarkdown = string.Join('\n', Directory.EnumerateFiles(firstOut, "chunks/*.md", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("## Navigation", chunkMarkdown);
        Assert.Contains("[All Evidence Docs](../../index.md)", chunkMarkdown);
        Assert.Contains("[Endpoint Index](index.md)", chunkMarkdown);
        Assert.Contains("Question families", chunkMarkdown);
        Assert.Contains("Claim kind", chunkMarkdown);
        var familyIndex = await File.ReadAllTextAsync(Path.Combine(firstOut, "chunks", "endpoint", "index.md"));
        Assert.Contains("# Endpoint Chunks", familyIndex);
        Assert.Contains("This index is navigation metadata over deterministic static evidence.", familyIndex);

        var allText = string.Join('\n', Directory.EnumerateFiles(firstOut, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        var rawSqlMarker = string.Concat("sel", "ect *");
        Assert.DoesNotContain(temp.Path, allText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/Users/", allText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("git@", allText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rawSqlMarker, allText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Docs_export_infers_swift_for_single_adapter_index()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateSingleIndex(temp.Path, scannerVersion: "tracemap-swift/0.1.0");

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, Path.Combine(temp.Path, "docs")));

        var overview = Assert.Single(result.Chunks, chunk => chunk.ChunkFamily == "source-overview");
        Assert.Contains("| Language | `swift` |", overview.BodyMarkdown);
    }

    [Fact]
    public async Task Docs_export_jsonl_only_does_not_emit_markdown_navigation_links()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(temp.Path);
        var outDir = Path.Combine(temp.Path, "jsonl-only-docs");

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, outDir, Format: "jsonl"));

        Assert.Contains(result.PlannedFiles, path => path == "chunks.jsonl");
        Assert.DoesNotContain(result.PlannedFiles, path => path.EndsWith(".md", StringComparison.Ordinal));
        Assert.All(result.Chunks, chunk => Assert.Empty(chunk.Links));

        var jsonl = await File.ReadAllLinesAsync(Path.Combine(outDir, "chunks.jsonl"));
        Assert.All(jsonl, line =>
        {
            using var document = JsonDocument.Parse(line);
            Assert.True(document.RootElement.TryGetProperty("links", out var links));
            Assert.Equal(JsonValueKind.Array, links.ValueKind);
            Assert.Empty(links.EnumerateArray());
        });
    }

    [Fact]
    public async Task Docs_export_formats_dry_run_and_cli_argument_errors_are_bounded()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateSingleIndex(temp.Path);
        var outDir = Path.Combine(temp.Path, "dry-run-docs");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await TraceMapCommand.RunAsync(
            ["docs-export", "--index", indexPath, "--out", outDir, "--format", "jsonl,markdown", "--dry-run"],
            output,
            error);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, error.ToString());
        Assert.Contains("TraceMap docs-export dry run:", output.ToString());
        Assert.False(Directory.Exists(outDir));

        var realOut = Path.Combine(temp.Path, "cli-docs");
        using var realOutput = new StringWriter();
        using var realError = new StringWriter();
        var realExitCode = await TraceMapCommand.RunAsync(
            ["docs-export", "--index", indexPath, "--out", realOut, "--format", "jsonl,markdown"],
            realOutput,
            realError);

        Assert.Equal(0, realExitCode);
        Assert.Equal(string.Empty, realError.ToString());
        Assert.True(File.Exists(Path.Combine(realOut, "chunks.jsonl")));
        Assert.True(File.Exists(Path.Combine(realOut, "README.md")));

        using var repeatedOutput = new StringWriter();
        using var repeatedError = new StringWriter();
        var repeated = await TraceMapCommand.RunAsync(
            ["docs-export", "--index", indexPath, "--out", outDir, "--format", "markdown", "--format", "jsonl"],
            repeatedOutput,
            repeatedError);
        Assert.Equal(1, repeated);
        Assert.Contains("one --format", repeatedError.ToString());

        using var familyOutput = new StringWriter();
        using var familyError = new StringWriter();
        var badFamily = await TraceMapCommand.RunAsync(
            ["docs-export", "--index", indexPath, "--out", outDir, "--families", "endpoint,not-a-family"],
            familyOutput,
            familyError);
        Assert.Equal(1, badFamily);
        Assert.Contains("unsupported family token", familyError.ToString());
    }

    [Fact]
    public async Task Docs_export_claim_filter_promotes_by_stable_source_identity_and_requires_date()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(temp.Path);
        var catalogPath = Path.Combine(temp.Path, "claims.json");
        await File.WriteAllTextAsync(catalogPath, """
            {
              "schemaVersion": "source-claim-catalog.v1",
              "entries": [
                {
                  "sourceIdentity": {
                    "kind": "combined-source",
                    "sourceIndexId": "source-api",
                    "commitSha": "1111111111111111111111111111111111111111"
                  },
                  "claimLevel": "public-safe",
                  "proofId": "proof:docs",
                  "proofPathCategory": "reviewed-public-fixture",
                  "reviewer": "reviewer",
                  "reviewedAt": "2026-06",
                  "limitations": []
                }
              ]
            }
            """);

        var missingDate = await Assert.ThrowsAsync<ArgumentException>(() =>
            EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
                indexPath,
                Path.Combine(temp.Path, "missing-date"),
                SourceClaimCatalogPath: catalogPath,
                MinimumClaimLevel: "public-safe")));
        Assert.Contains("--date", missingDate.Message);

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "public-docs"),
            SourceClaimCatalogPath: catalogPath,
            MinimumClaimLevel: "public-safe",
            Date: "2026-06"));

        Assert.Equal("public-safe", result.Manifest.ClaimLevel);
        Assert.All(result.Chunks.Where(chunk => chunk.ChunkType == "claim"), chunk => Assert.Equal("public-safe", chunk.ClaimLevel));
        Assert.Contains(result.Manifest.Gaps, gap => gap.Reason == "claim-level-hidden");
    }

    [Fact]
    public async Task Docs_export_accepts_vault_claim_catalog_shape_and_requires_reviewed_proof()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(temp.Path);
        var vaultCatalog = Path.Combine(temp.Path, "vault-claims.json");
        await File.WriteAllTextAsync(vaultCatalog, """
            {
              "schemaVersion": "source-claim-catalog.v1",
              "sources": [
                {
                  "sourceIndexId": "source-api",
                  "claimLevel": "public-safe",
                  "proofId": "proof-source-api"
                }
              ]
            }
            """);

        var promoted = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "vault-catalog-docs"),
            SourceClaimCatalogPath: vaultCatalog,
            MinimumClaimLevel: "public-safe",
            Date: "2026-06"));
        Assert.Contains(promoted.Chunks, chunk => chunk.ChunkType == "claim" && chunk.ClaimLevel == "public-safe");
        Assert.NotEmpty(promoted.Manifest.RepositoryIdentifiers);
        Assert.Contains(promoted.Manifest.CommitShas, sha => sha == "1111111111111111111111111111111111111111");

        var weakCatalog = Path.Combine(temp.Path, "weak-claims.json");
        await File.WriteAllTextAsync(weakCatalog, """
            {
              "schemaVersion": "source-claim-catalog.v1",
              "entries": [
                {
                  "sourceIdentity": { "sourceIndexId": "source-api" },
                  "claimLevel": "public-safe"
                }
              ]
            }
            """);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
                indexPath,
                Path.Combine(temp.Path, "weak-catalog-docs"),
                SourceClaimCatalogPath: weakCatalog,
                MinimumClaimLevel: "public-safe",
                Date: "2026-06")));
        Assert.Contains("NoVisibleEvidenceAfterFiltering", rejected.Message);

        var unmatchedCatalog = Path.Combine(temp.Path, "unmatched-claims.json");
        await File.WriteAllTextAsync(unmatchedCatalog, """
            {
              "schemaVersion": "source-claim-catalog.v1",
              "sources": [
                {
                  "sourceIndexId": "missing-source",
                  "claimLevel": "public-safe",
                  "proofId": "proof-missing"
                }
              ]
            }
            """);
        var unmatched = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "unmatched-catalog-docs"),
            SourceClaimCatalogPath: unmatchedCatalog));
        var diagnostic = Assert.Single(unmatched.Diagnostics);
        Assert.Equal("Tier4Unknown", diagnostic.EvidenceTier);
        Assert.Null(diagnostic.CommitSha);
        Assert.NotEmpty(diagnostic.SupportingIds);
        Assert.DoesNotContain("unknown", unmatched.Manifest.CommitShas);
    }

    [Fact]
    public async Task Docs_export_parses_vault_graph_and_emits_limitation_family_chunks()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateSingleIndex(temp.Path);
        var graphPath = Path.Combine(temp.Path, "graph.json");
        await File.WriteAllTextAsync(graphPath, """
            {
              "schemaVersion": "evidence-graph-vault-export.v1",
              "classification": "hidden",
              "nodes": [{ "id": "node:one" }],
              "edges": [{
                "id": "edge:dispatch",
                "ruleId": "combined.dispatch-candidate.v1",
                "evidenceTier": "Tier3SyntaxOrTextual"
              }],
              "gaps": [{
                "id": "gap:dispatch",
                "ruleId": "combined.dispatch-gap.v1",
                "evidenceTier": "Tier4Unknown"
              }],
              "limitations": []
            }
            """);

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "vault-graph-docs"),
            VaultGraphPaths: [graphPath],
            Families: "dependency-surface,limitation,gap"));

        Assert.Contains(result.Chunks, chunk => chunk.ChunkFamily == "dependency-surface" && chunk.SupportingIds.Any(id => id.StartsWith("vault-graph:", StringComparison.Ordinal)));
        Assert.Contains(result.Chunks, chunk =>
            chunk.Title == "Vault static dispatch candidate evidence"
            && chunk.Claim.Kind == "weak-static-evidence"
            && chunk.RuleIds.Contains("combined.dispatch-candidate.v1", StringComparer.Ordinal)
            && chunk.RuleIds.Contains("combined.dispatch-gap.v1", StringComparer.Ordinal)
            && chunk.SupportingIds.Contains("edge:dispatch", StringComparer.Ordinal)
            && chunk.SupportingIds.Contains("gap:dispatch", StringComparer.Ordinal)
            && chunk.EvidenceTiers.Contains("Tier3SyntaxOrTextual", StringComparer.Ordinal)
            && chunk.EvidenceTiers.Contains("Tier4Unknown", StringComparer.Ordinal)
            && chunk.BodyMarkdown.Contains("Static dispatch candidate gaps | `1`", StringComparison.Ordinal));
        Assert.Contains(result.Chunks, chunk => chunk.ChunkFamily == "limitation");
        Assert.DoesNotContain(result.Manifest.Gaps, gap => gap.Reason == "schema-incompatible" && gap.SupportingIds.Contains("vault-graph"));
    }

    [Fact]
    public async Task Docs_export_projects_legacy_data_descriptors_as_data_surface_chunks_without_raw_names()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(temp.Path, includeLegacyDataDescriptor: true);
        var secondIndexPath = CreateCombinedIndex(temp.Path, reverseFactOrder: true, includeLegacyDataDescriptor: true);

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "legacy-data-docs-a"),
            Families: "data-surface,gap,limitation"));
        await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            secondIndexPath,
            Path.Combine(temp.Path, "legacy-data-docs-b"),
            Families: "data-surface,gap,limitation"));

        var chunk = Assert.Single(result.Chunks, chunk =>
            chunk.ChunkFamily == "data-surface"
            && chunk.SupportingIds.Contains("source-api:fact-legacy-data"));
        Assert.Contains("data-surface-question", chunk.QuestionFamilies);
        Assert.Contains(RuleIds.LegacyDataDbml, chunk.RuleIds);
        Assert.Contains(RuleIds.LegacyDataModelSurface, chunk.RuleIds);
        Assert.Contains("docs-export.chunk.data-surface.v1", chunk.RuleIds);
        Assert.Contains("Legacy data model descriptor", chunk.BodyMarkdown);
        Assert.Contains("static legacy data model descriptor evidence", chunk.BodyMarkdown);
        Assert.Contains("descriptor-display-hash-only-without-claim-context", chunk.BodyMarkdown);
        Assert.DoesNotContain("CustomerSecretToken", chunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CustomerSecretToken", JsonSerializer.Serialize(chunk), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "legacy-data-docs-a", "chunks.jsonl")),
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "legacy-data-docs-b", "chunks.jsonl")));
    }

    [Fact]
    public async Task Docs_export_renders_property_flow_terminal_context_as_static_retrieval_metadata()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(
            temp.Path,
            propertyFlowPropertiesJson: """
                {
                  "alpha": "one",
                  "beta": "two",
                  "delta": "three",
                  "gamma": "four",
                  "terminalContextKind": "data-surface terminal context"
                }
                """);
        var secondIndexPath = CreateCombinedIndex(
            temp.Path,
            reverseFactOrder: true,
            propertyFlowPropertiesJson: """
                {
                  "terminalContextKind": "data-surface terminal context",
                  "gamma": "four",
                  "delta": "three",
                  "beta": "two",
                  "alpha": "one"
                }
                """);

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "terminal-context-docs-a"),
            Families: "property-flow,gap,limitation"));
        await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            secondIndexPath,
            Path.Combine(temp.Path, "terminal-context-docs-b"),
            Families: "property-flow,gap,limitation"));

        var chunk = Assert.Single(result.Chunks, chunk =>
            chunk.ChunkFamily == "property-flow"
            && chunk.SupportingIds.Contains("source-api:fact-property-flow"));
        Assert.Contains("docs-export.chunk.property-flow.v1", chunk.RuleIds);
        Assert.Contains("terminalContextKind:data-surface terminal context", chunk.BodyMarkdown);
        Assert.Contains("This chunk packages deterministic", chunk.BodyMarkdown);
        Assert.DoesNotContain("database execution", chunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dependency execution", chunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("impacted", chunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("complete coverage", chunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "terminal-context-docs-a", "chunks.jsonl")),
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "terminal-context-docs-b", "chunks.jsonl")));
    }

    [Fact]
    public async Task Docs_export_reads_terminal_context_from_property_flow_report_nodes()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(temp.Path);
        var unsafeValue = string.Concat("/", "opt", "/build/source/Customer.sql");
        var reportPath = Path.Combine(temp.Path, "property-flow-report.json");
        await File.WriteAllTextAsync(reportPath, $$"""
            {
              "schemaVersion": "property-flow-report.v1",
              "lineagePaths": [
                {
                  "pathId": "lineage-a",
                  "notes": [
                    "StaticTerminalContext: selected-property path reached legacy-data terminal context through existing combined path evidence."
                  ],
                  "nodes": [
                    {
                      "nodeId": "root-node",
                      "nodeKind": "property-root",
                      "safeMetadata": {}
                    },
                    {
                      "nodeId": "terminal-node",
                      "nodeKind": "data-surface",
                      "safeMetadata": {
                        "terminalContextKind": "data-surface terminal context"
                      }
                    }
                  ]
                },
                {
                  "pathId": "lineage-b",
                  "nodes": [
                    {
                      "nodeId": "unsafe-node",
                      "nodeKind": "data-surface",
                      "safeMetadata": {
                        "terminalContextKind": "{{unsafeValue}}"
                      }
                    },
                    {
                      "nodeId": "blank-node",
                      "nodeKind": "data-surface",
                      "safeMetadata": {
                        "terminalContextKind": "   "
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "property-flow-report-docs"),
            Families: "property-flow,gap,limitation",
            PropertyFlowReportPaths: [reportPath]));

        var reportChunk = Assert.Single(result.Chunks, chunk =>
            chunk.ChunkFamily == "property-flow"
            && chunk.SupportingIds.Any(id => id.StartsWith("report:", StringComparison.Ordinal)));
        Assert.Contains("path:lineage-a node:terminal-node/data-surface kind:data-surface terminal context", reportChunk.BodyMarkdown);
        Assert.Contains("path:lineage-b node:unsafe-node/data-surface kind:redacted-", reportChunk.BodyMarkdown);
        Assert.DoesNotContain("legacy-data terminal context", reportChunk.BodyMarkdown);
        Assert.DoesNotContain("blank-node", reportChunk.BodyMarkdown);
        Assert.DoesNotContain(unsafeValue, JsonSerializer.Serialize(result), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("database execution", reportChunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dependency execution", reportChunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("complete coverage", reportChunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Docs_export_bounds_property_flow_report_input_size()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateCombinedIndex(temp.Path);
        var reportPath = Path.Combine(temp.Path, "too-large-property-flow-report.json");
        await using (var stream = File.Create(reportPath))
        {
            stream.SetLength((4 * 1024 * 1024) + 1);
        }

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            indexPath,
            Path.Combine(temp.Path, "property-flow-report-too-large-docs"),
            Families: "property-flow,gap,limitation",
            PropertyFlowReportPaths: [reportPath]));

        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == "InputTooLarge"
            && diagnostic.RuleId == "docs-export.gap.schema-incompatible.v1"
            && diagnostic.Category == "input-too-large");
        Assert.Contains(result.Chunks, chunk =>
            chunk.ChunkFamily == "gap"
            && chunk.ClaimLevel == "hidden"
            && chunk.RuleIds.Contains("docs-export.gap.schema-incompatible.v1")
            && chunk.SupportingIds.Contains("property-flow-report"));
        Assert.DoesNotContain(result.Chunks, chunk =>
            chunk.ChunkFamily == "property-flow"
            && chunk.SupportingIds.Any(id => id.StartsWith("report:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Docs_export_terminal_context_metadata_is_additive_and_redacted_when_unsafe()
    {
        using var temp = new TempDirectory();
        var absentIndexPath = CreateCombinedIndex(
            temp.Path,
            propertyFlowPropertiesJson: """{"alpha":"one"}""");
        var unknownSafeIndexPath = CreateCombinedIndex(
            temp.Path,
            propertyFlowPropertiesJson: """{"terminalContextKind":"future terminal context"}""");
        var unsafeValue = string.Concat("/", "Users", "/private/source/Customer.sql");
        var unsafeIndexPath = CreateCombinedIndex(
            temp.Path,
            propertyFlowPropertiesJson: $$"""{"terminalContextKind":"{{unsafeValue}}"}""");
        var labelPrefixedUnixPath = string.Concat("path:", "/", "home", "/example/source/Customer.sql");
        var labelPrefixedUnixIndexPath = CreateCombinedIndex(
            temp.Path,
            propertyFlowPropertiesJson: $$"""{"terminalContextKind":"{{labelPrefixedUnixPath}}"}""");
        var labelPrefixedWindowsPath = string.Concat("path:", "C:", "/", "Users", "/example/source/Customer.cs");
        var labelPrefixedWindowsIndexPath = CreateCombinedIndex(
            temp.Path,
            propertyFlowPropertiesJson: $$"""{"terminalContextKind":"{{labelPrefixedWindowsPath}}"}""");

        var absent = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            absentIndexPath,
            Path.Combine(temp.Path, "absent-terminal-context-docs"),
            Families: "property-flow,gap,limitation"));
        var absentChunk = Assert.Single(absent.Chunks, chunk =>
            chunk.ChunkFamily == "property-flow"
            && chunk.SupportingIds.Contains("source-api:fact-property-flow"));
        Assert.DoesNotContain("terminalContextKind:", absentChunk.BodyMarkdown, StringComparison.Ordinal);
        Assert.DoesNotContain("no terminal", absentChunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("no surface", absentChunk.BodyMarkdown, StringComparison.OrdinalIgnoreCase);

        var unknownSafe = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            unknownSafeIndexPath,
            Path.Combine(temp.Path, "unknown-safe-terminal-context-docs"),
            Families: "property-flow,gap,limitation"));
        var unknownSafeChunk = Assert.Single(unknownSafe.Chunks, chunk =>
            chunk.ChunkFamily == "property-flow"
            && chunk.SupportingIds.Contains("source-api:fact-property-flow"));
        Assert.Contains("terminalContextKind:future terminal context", unknownSafeChunk.BodyMarkdown);

        var unsafeResult = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            unsafeIndexPath,
            Path.Combine(temp.Path, "unsafe-terminal-context-docs"),
            Families: "property-flow,gap,limitation"));
        var unsafeChunk = Assert.Single(unsafeResult.Chunks, chunk =>
            chunk.ChunkFamily == "property-flow"
            && chunk.SupportingIds.Contains("source-api:fact-property-flow"));
        Assert.Contains("terminalContextKind:redacted-", unsafeChunk.BodyMarkdown);
        Assert.DoesNotContain(unsafeValue, JsonSerializer.Serialize(unsafeResult), StringComparison.OrdinalIgnoreCase);

        foreach (var (indexPath, unsafePath, outputName) in new[]
        {
            (labelPrefixedUnixIndexPath, labelPrefixedUnixPath, "label-prefixed-unix-docs"),
            (labelPrefixedWindowsIndexPath, labelPrefixedWindowsPath, "label-prefixed-windows-docs")
        })
        {
            var prefixedResult = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
                indexPath,
                Path.Combine(temp.Path, outputName),
                Families: "property-flow,gap,limitation"));
            var prefixedChunk = Assert.Single(prefixedResult.Chunks, chunk =>
                chunk.ChunkFamily == "property-flow"
                && chunk.SupportingIds.Contains("source-api:fact-property-flow"));
            Assert.Contains("terminalContextKind:redacted-", prefixedChunk.BodyMarkdown);
            Assert.DoesNotContain(unsafePath, JsonSerializer.Serialize(prefixedResult), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Docs_export_redacts_unsafe_fact_properties_without_echoing_them()
    {
        using var temp = new TempDirectory();
        var localPath = string.Concat("/", "Users", "/private/source/Controller.cs");
        var indexPath = CreateSingleIndex(temp.Path, filePath: localPath);

        var result = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, Path.Combine(temp.Path, "docs")));
        Assert.Contains(result.Chunks.SelectMany(chunk => chunk.Gaps), gap => gap.Reason == "missing-provenance");

        var rawSql = string.Concat("sel", "ect * fr", "om Customers wh", "ere Id = 1");
        var sqlIndex = CreateSingleIndex(temp.Path, propertiesJson: $$"""{"a":"1","b":"2","c":"3","d":"4","e":"5","extractorId":"test-extractor","query":"{{rawSql}}"}""");
        var sqlResult = await EvidenceDocsExporter.ExportAsync(
            new EvidenceDocsExportOptions(sqlIndex, Path.Combine(temp.Path, "sql-docs")));
        var sqlSerialized = JsonSerializer.Serialize(sqlResult);
        Assert.DoesNotContain("Customers", sqlSerialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", sqlSerialized, StringComparison.OrdinalIgnoreCase);
        var sqlGap = Assert.Single(sqlResult.Chunks.SelectMany(chunk => chunk.Gaps),
            gap => gap.Reason == "unsafe-property-redacted");
        Assert.Equal("docs-export.redaction.unsafe-property.v1", sqlGap.RuleId);
        Assert.Contains("property:query", sqlGap.SupportingIds);
        Assert.Contains("redaction-category:raw-sql", sqlGap.SupportingIds);
        Assert.Equal("src/Api/Controller.cs", sqlGap.FilePath);
        Assert.Equal(10, sqlGap.StartLine);
        Assert.Equal(12, sqlGap.EndLine);
        Assert.Equal("1111111111111111111111111111111111111111", sqlGap.CommitSha);
        Assert.Equal("test-extractor", sqlGap.ExtractorName);
        Assert.Equal("tracemap-tests", sqlGap.ExtractorVersion);
        Assert.Contains(sqlResult.Chunks.SelectMany(chunk => chunk.Redactions), redaction =>
            redaction.Category == "raw-sql" && redaction.Location == "property:query");

        var configValue = string.Concat("connection", "String=Server=https://db.example.com;Pass", "word=private");
        var configIndex = CreateSingleIndex(temp.Path, propertiesJson: $$"""{"connection":"{{configValue}}"}""");
        var configResult = await EvidenceDocsExporter.ExportAsync(
            new EvidenceDocsExportOptions(configIndex, Path.Combine(temp.Path, "config-docs")));
        var configSerialized = JsonSerializer.Serialize(configResult);
        Assert.DoesNotContain("db.example.com", configSerialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", configSerialized, StringComparison.OrdinalIgnoreCase);
        var configGap = Assert.Single(configResult.Chunks.SelectMany(chunk => chunk.Gaps),
            gap => gap.Reason == "unsafe-property-redacted");
        Assert.Contains("property:connection", configGap.SupportingIds);
        Assert.Contains("redaction-category:credential-or-config", configGap.SupportingIds);

        var literalIndex = CreateSingleIndex(temp.Path, propertiesJson: """{"note":"redacted-raw-sql"}""");
        var literalResult = await EvidenceDocsExporter.ExportAsync(
            new EvidenceDocsExportOptions(literalIndex, Path.Combine(temp.Path, "literal-docs")));
        Assert.DoesNotContain(literalResult.Chunks.SelectMany(chunk => chunk.Gaps),
            gap => gap.Reason == "unsafe-property-redacted");

        var analysisGapIndex = CreateSingleIndex(temp.Path, propertiesJson: $$"""{"diagnostic":"{{rawSql}}"}""");
        await using (var connection = new SqliteConnection($"Data Source={analysisGapIndex}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "update facts set fact_type = 'AnalysisGap', rule_id = 'test.analysis-gap.v1', evidence_tier = 'Tier4Unknown';";
            await command.ExecuteNonQueryAsync();
        }
        var analysisGapResult = await EvidenceDocsExporter.ExportAsync(new(
            analysisGapIndex,
            Path.Combine(temp.Path, "analysis-gap-docs"),
            Families: "gap,limitation"));
        Assert.Contains(analysisGapResult.Chunks.SelectMany(chunk => chunk.Gaps), gap =>
            gap.Reason == "unsafe-property-redacted"
            && gap.SupportingIds.Contains("redaction-category:raw-sql", StringComparer.Ordinal));
        Assert.Contains(analysisGapResult.Chunks.SelectMany(chunk => chunk.Redactions), redaction =>
            redaction.Category == "raw-sql" && redaction.Location == "property:diagnostic");

        var frameworkGapIndex = CreateSingleIndex(temp.Path, propertiesJson: $$"""{"diagnostic":"{{rawSql}}"}""");
        await using (var connection = new SqliteConnection($"Data Source={frameworkGapIndex}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "update facts set rule_id = 'database.framework-migration.gap.v1', evidence_tier = 'Tier4Unknown';";
            await command.ExecuteNonQueryAsync();
        }
        var frameworkGapResult = await EvidenceDocsExporter.ExportAsync(new(
            frameworkGapIndex,
            Path.Combine(temp.Path, "framework-gap-docs")));
        Assert.Contains(frameworkGapResult.Chunks.SelectMany(chunk => chunk.Redactions), redaction =>
            redaction.Category == "raw-sql" && redaction.Location == "property:diagnostic");

        var nullPropertiesIndex = CreateSingleIndex(temp.Path, propertiesJson: null);
        var nullPropertiesResult = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(nullPropertiesIndex, Path.Combine(temp.Path, "null-properties-docs")));
        Assert.Contains(nullPropertiesResult.Chunks, chunk => chunk.ChunkFamily == "endpoint");
    }

    [Fact]
    public async Task Docs_export_generated_file_collisions_respect_force_boundaries()
    {
        using var temp = new TempDirectory();
        var indexPath = CreateSingleIndex(temp.Path);
        var outDir = Path.Combine(temp.Path, "docs");

        await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, outDir));
        var readme = Path.Combine(outDir, "README.md");
        await File.AppendAllTextAsync(readme, "\nmanual edit\n");

        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, outDir)));
        Assert.Contains("GeneratedFileStale", stale.Message);

        await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, outDir, Force: true));
        Assert.True(EvidenceDocsExporter.IsSelfConsistentMarkdown(await File.ReadAllTextAsync(readme)));

        var chunksJsonl = Path.Combine(outDir, "chunks.jsonl");
        await File.AppendAllTextAsync(chunksJsonl, "\nmanual edit\n");
        var staleJsonl = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, outDir)));
        Assert.Contains("GeneratedFileStale", staleJsonl.Message);
        await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, outDir, Force: true));

        var userOut = Path.Combine(temp.Path, "user-docs");
        Directory.CreateDirectory(userOut);
        await File.WriteAllTextAsync(Path.Combine(userOut, "README.md"), "# user file\n");
        var collision = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, userOut, Force: true)));
        Assert.Contains("UserFileCollision", collision.Message);

        var parentCollisionOut = Path.Combine(temp.Path, "parent-collision-docs");
        Directory.CreateDirectory(parentCollisionOut);
        await File.WriteAllTextAsync(Path.Combine(parentCollisionOut, "chunks"), "user file\n");
        var parentCollision = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(indexPath, parentCollisionOut, Force: true)));
        Assert.Contains("UserFileCollision", parentCollision.Message);
    }

    [Fact]
    public async Task Docs_export_sanitizes_non_tracemap_sqlite_failures_and_exposes_stable_id_record_format()
    {
        using var temp = new TempDirectory();
        var sqlitePath = Path.Combine(temp.Path, "not-tracemap.sqlite");
        await using (var connection = new SqliteConnection($"Data Source={sqlitePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "create table unrelated(id integer primary key);";
            await command.ExecuteNonQueryAsync();
        }

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(sqlitePath, Path.Combine(temp.Path, "out"))));
        Assert.Contains("TraceMap", failure.Message);
        Assert.DoesNotContain(sqlitePath, failure.Message, StringComparison.OrdinalIgnoreCase);

        var record = EvidenceDocsExporter.StableIdInputRecord([new("chunkFamily", "endpoint"), new("missing", null)]);
        Assert.Equal("11:chunkFamily=8:endpoint\n7:missing=0:\n", record);
    }

    // The complete inventory of bounded (finite-timeout) static Regex fields in Core and
    // Reporting. Exact on purpose: a pattern that regresses to an infinite timeout drops
    // out of the bounded set and fails here, and a new bounded pattern must be added here
    // (and therefore reviewed for NonBacktracking + a load-tolerant bound).
    private static readonly string[] BoundedRegexFieldInventory =
    [
        "TraceMap.Core.CiWorkflowProducerExtractor.EnvExpression",
        "TraceMap.Core.CiWorkflowProducerExtractor.KeyPattern",
        "TraceMap.Core.CombinedSurfaceProjection.SafeIdentifier",
        "TraceMap.Core.CombinedSurfaceProjection.SafeIdentifierWithSpaces",
        "TraceMap.Core.DepsJsonExtractor.Name",
        "TraceMap.Core.DepsJsonExtractor.Target",
        "TraceMap.Core.DepsJsonExtractor.Version",
        "TraceMap.Core.LegacyWebFormsExtractor+AngularClickScan.InlineAppSetting",
        "TraceMap.Core.LegacyWebFormsExtractor+AngularClickScan.InlineInitializer",
        "TraceMap.Core.ProjectFileReader.SafeLockfileTargetFrameworkPattern",
        "TraceMap.Core.ProjectFileReader.SafeNuGetPackageIdPattern",
        "TraceMap.Core.ProjectFileReader.SafeNuGetResolvedVersionPattern",
        "TraceMap.Core.WebFormsWizardTarget.SolutionEntry",
        "TraceMap.Reporting.DeclarativeDatabaseSettingsContract.SafeClosedValueRegex",
        "TraceMap.Reporting.DeclarativeDatabaseSettingsContract.SafeProviderTokenRegex",
        "TraceMap.Reporting.DeclarativeDatabaseSettingsContract.SecretPatternRegex",
        "TraceMap.Reporting.EvidenceDocsExporter.CommitIdentityPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.ConfigSecretPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.ContentHashLinePattern",
        "TraceMap.Reporting.EvidenceDocsExporter.CredentialPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.RawHostPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.RawSqlPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.RepeatedDashPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.SafeClosedTextPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.SafeMetadataKeyPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.SafePathPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.StackTracePattern",
        "TraceMap.Reporting.EvidenceDocsExporter.UnixLocalPathPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.WindowsPathPattern",
        "TraceMap.Reporting.EvidenceDocsExporter.YearMonthPattern",
        "TraceMap.Reporting.EvidenceDocsQueryRecipes.MutationPattern",
        "TraceMap.Reporting.EvidenceDocsQueryRecipes.TablePattern",
    ];

    [Fact]
    public void Bounded_regex_fields_in_core_and_reporting_match_the_inventory_and_are_load_tolerant()
    {
        // Enumerated by field type across both assemblies so a sibling type cannot hide a
        // pattern (#857: 250 ms budgets in the docs exporter AND its query-recipes type, plus
        // 100 ms budgets in Core, tripped under parallel load on tiny inputs while every case
        // passed in isolation).
        var fields = new[] { typeof(EvidenceDocsExporter).Assembly, typeof(ScanOptions).Assembly }
            .SelectMany(assembly => assembly.GetTypes())
            .SelectMany(type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(field => field.FieldType == typeof(Regex))
                .Select(field => (Name: type.FullName + "." + field.Name, Pattern: (Regex?)field.GetValue(null))))
            .Where(item => item.Pattern is not null)
            .ToArray();
        var bounded = fields.Where(item => item.Pattern!.MatchTimeout != Regex.InfiniteMatchTimeout).ToArray();
        Assert.Equal(BoundedRegexFieldInventory.Order(StringComparer.Ordinal), bounded.Select(item => item.Name).Order(StringComparer.Ordinal));
        Assert.All(bounded, item =>
        {
            Assert.True(item.Pattern!.Options.HasFlag(RegexOptions.NonBacktracking), item.Name);
            Assert.True(item.Pattern.MatchTimeout >= TimeSpan.FromSeconds(2), item.Name);
        });
    }

    [Fact]
    public void Bounded_regex_calls_through_the_static_api_use_the_shared_load_tolerant_budget()
    {
        // Reflection cannot see Regex.IsMatch/Match/Matches/Replace/Split calls that pass a
        // timeout, so this pins them at the source level: every such call in Core and
        // Reporting must use RegexBudget.LoadTolerant rather than a literal budget, and no
        // regex statement may carry a sub-2-second literal bound (#857).
        var repo = SqlDatabaseMatrixCells.Repo();
        var offenders = new List<string>();
        foreach (var project in new[] { "TraceMap.Core", "TraceMap.Reporting" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(repo, "src", "dotnet", project), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                var text = File.ReadAllText(file);
                foreach (Match statement in Regex.Matches(text, @"[^;]*Regex[^;]*TimeSpan\.From(?<unit>Milliseconds|Seconds)\((?<amount>\d+)\)[^;]*;", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(10)))
                {
                    var amount = int.Parse(statement.Groups["amount"].Value, System.Globalization.CultureInfo.InvariantCulture);
                    var seconds = statement.Groups["unit"].Value == "Seconds" ? amount : amount / 1000.0;
                    var inline = Regex.IsMatch(statement.Value, @"Regex\.(?:IsMatch|Match|Matches|Replace|Split)\(", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(10));
                    if (inline || seconds < 2)
                    {
                        var line = text.AsSpan(0, statement.Index).Count('\n') + 1;
                        offenders.Add($"{Path.GetRelativePath(repo, file)}:{line}: {string.Join(' ', statement.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))[..Math.Min(120, statement.Value.Length)]}");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, "bounded regex statements with a literal budget:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public async Task Docs_export_classifies_pathological_sql_like_property_without_timing_out()
    {
        using var temp = new TempDirectory();
        // "select" repeated with no terminating keyword: a backtracking `.+` rescans to the
        // end from every occurrence (quadratic, and a RegexMatchTimeoutException on the old
        // 250 ms budget); NonBacktracking stays linear. Without a terminator the value is
        // not raw SQL, so it must pass through unredacted.
        var unterminated = string.Concat(Enumerable.Repeat("select ", 20_000));
        var unterminatedIndex = CreateSingleIndex(temp.Path, propertiesJson: JsonSerializer.Serialize(
            new Dictionary<string, string> { ["extractorId"] = "test-extractor", ["query"] = unterminated }));
        var unterminatedResult = await EvidenceDocsExporter.ExportAsync(
            new EvidenceDocsExportOptions(unterminatedIndex, Path.Combine(temp.Path, "unterminated-docs")));
        Assert.DoesNotContain(unterminatedResult.Chunks.SelectMany(chunk => chunk.Gaps),
            gap => gap.Reason == "unsafe-property-redacted");
        // Not redacted is not the same as dropped: the body renders a long or SQL-looking
        // value as a hash of the value itself, so the exact hash proves the property
        // survived classification verbatim, and the literal marker proves it was not
        // replaced by the redaction value.
        var unterminatedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(unterminated))).ToLowerInvariant()[..12];
        var unterminatedSerialized = JsonSerializer.Serialize(unterminatedResult);
        Assert.Contains($"query:redacted-{unterminatedHash}", unterminatedSerialized, StringComparison.Ordinal);
        Assert.DoesNotContain("query:redacted-value", unterminatedSerialized, StringComparison.Ordinal);

        // The same prefix with a terminator is raw SQL: the engine switch must not change
        // what gets redacted.
        var terminated = unterminated + "from Customers";
        var terminatedIndex = CreateSingleIndex(temp.Path, propertiesJson: JsonSerializer.Serialize(
            new Dictionary<string, string> { ["extractorId"] = "test-extractor", ["query"] = terminated }));
        var terminatedResult = await EvidenceDocsExporter.ExportAsync(
            new EvidenceDocsExportOptions(terminatedIndex, Path.Combine(temp.Path, "terminated-docs")));
        var gap = Assert.Single(terminatedResult.Chunks.SelectMany(chunk => chunk.Gaps),
            gap => gap.Reason == "unsafe-property-redacted");
        Assert.Contains("redaction-category:raw-sql", gap.SupportingIds);
        Assert.DoesNotContain("Customers", JsonSerializer.Serialize(terminatedResult), StringComparison.Ordinal);
    }

    private static string CreateSingleIndex(string root, string filePath = "src/Api/Controller.cs", string? propertiesJson = """{"method":"GET","route":"/api/orders/{}"}""", string scannerVersion = "tracemap-tests")
    {
        var path = Path.Combine(root, $"single-{Guid.NewGuid():N}.sqlite");
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            create table scan_manifest (
              scan_id text primary key,
              repo text not null,
              commit_sha text not null,
              scanner_version text not null,
              scanned_at text not null,
              analysis_level text not null,
              build_status text not null,
              manifest_json text not null
            );
            create table facts (
              fact_id text primary key,
              scan_id text not null,
              repo text not null,
              commit_sha text not null,
              project_path text,
              fact_type text not null,
              rule_id text not null,
              evidence_tier text not null,
              source_symbol text,
              target_symbol text,
              contract_element text,
              file_path text not null,
              start_line integer not null,
              end_line integer not null,
              snippet_hash text,
              properties_json text
            );
            insert into scan_manifest values (
              'scan-single',
              'sample',
              '1111111111111111111111111111111111111111',
              $scanner_version,
              '2026-06-01T00:00:00Z',
              'Level1SemanticAnalysis',
              'Succeeded',
              '{}'
            );
            insert into facts values (
              'fact-route',
              'scan-single',
              'sample',
              '1111111111111111111111111111111111111111',
              null,
              'HttpRouteBinding',
              'csharp.syntax.aspnetroute.v1',
              'Tier2Structural',
              null,
              'OrdersController.Get',
              'GET /api/orders/{}',
              $file_path,
              10,
              12,
              'hash-route',
              $properties_json
            );
            """;
        command.Parameters.AddWithValue("$file_path", filePath);
        command.Parameters.AddWithValue("$properties_json", (object?)propertiesJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$scanner_version", scannerVersion);
        command.ExecuteNonQuery();
        return path;
    }

    private static string CreateCombinedIndex(
        string root,
        bool reverseFactOrder = false,
        bool includeLegacyDataDescriptor = false,
        string? propertyFlowPropertiesJson = null)
    {
        var path = Path.Combine(root, $"combined-{Guid.NewGuid():N}.sqlite");
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            create table index_sources (
              source_index_id text primary key,
              label text not null unique,
              index_path_hash text not null,
              scan_id text not null,
              repo_name text not null,
              remote_url text,
              branch text,
              commit_sha text not null,
              scanner_version text not null,
              language text,
              scan_root_relative_path text,
              scan_root_path_hash text,
              git_root_hash text,
              analysis_level text not null,
              build_status text not null,
              manifest_json text not null,
              imported_at text not null
            );
            create table combined_facts (
              combined_fact_id text primary key,
              source_index_id text not null,
              original_fact_id text not null,
              original_scan_id text not null,
              scan_id text not null,
              repo text not null,
              commit_sha text not null,
              project_path text,
              fact_type text not null,
              rule_id text not null,
              evidence_tier text not null,
              source_symbol text,
              target_symbol text,
              contract_element text,
              file_path text not null,
              start_line integer not null,
              end_line integer not null,
              snippet_hash text,
              properties_json text not null,
              payload_json text not null
            );
            insert into index_sources values (
              'source-api',
              'api',
              'indexhash',
              'scan-api',
              'sample',
              null,
              null,
              '1111111111111111111111111111111111111111',
              'tracemap-tests',
              'csharp',
              null,
              null,
              null,
              'Level1SemanticAnalysisReduced',
              'Succeeded',
              '{}',
              '2026-06-01T00:00:00Z'
            );
            insert into index_sources values (
              'source-client',
              'client',
              'indexhash2',
              'scan-client',
              'sample',
              null,
              null,
              '2222222222222222222222222222222222222222',
              'tracemap-tests',
              'typescript',
              null,
              null,
              null,
              'Level3SyntaxAnalysis',
              'Failed',
              '{}',
              '2026-06-01T00:00:00Z'
            );
            """;
        command.ExecuteNonQuery();

        var facts = new List<object[]>
        {
            new object[]
            {
                "source-api:fact-route", "source-api", "fact-route", "scan-api", "scan-api",
                "1111111111111111111111111111111111111111", "HttpRouteBinding", "csharp.syntax.aspnetroute.v1",
                "Tier2Structural", null!, "OrdersController.Get", "GET /api/orders/{}", "src/Api/OrdersController.cs", 20, 22,
                """{"method":"GET","routeKey":"/api/orders/{}"}"""
            },
            new object[]
            {
                "source-api:fact-sql", "source-api", "fact-sql", "scan-api", "scan-api",
                "1111111111111111111111111111111111111111", "SqlTextUsed", "sql.shape.query.v1",
                "Tier3SyntaxOrTextual", null!, "OrdersRepository.Find", "query-shape:select-by-id", "src/Api/OrdersRepository.cs", 40, 42,
                """{"operation":"select","table":"Orders","shapeHash":"abcdef123456"}"""
            },
            new object[]
            {
                "source-client:fact-gap", "source-client", "fact-gap", "scan-client", "scan-client",
                "2222222222222222222222222222222222222222", "AnalysisGap", "docs.fixture.gap.v1",
                "Tier4Unknown", null!, null!, null!, "src/Client/app.ts", 5, 5,
                """{"reason":"reduced-coverage"}"""
            }
        };
        if (includeLegacyDataDescriptor)
        {
            facts.Add(new object[]
            {
                "source-api:fact-legacy-data", "source-api", "fact-legacy-data", "scan-api", "scan-api",
                "1111111111111111111111111111111111111111", FactTypes.LegacyDataEntityDeclared, RuleIds.LegacyDataDbml,
                EvidenceTiers.Tier2Structural, null!, null!, null!, "Models/Store.dbml", 12, 12,
                """
                {
                  "metadataFormat":"dbml",
                  "metadataKind":"Dbml",
                  "modelKind":"entity",
                  "descriptorRole":"conceptual",
                  "entityName":"CustomerSecretToken",
                  "displayNameHash":"abcdef1234567890abcdef1234567890",
                  "stableModelKey":"legacy-data-model:entity:customer-secret-token",
                  "coverageLabel":"reduced"
                }
                """
            });
        }
        if (propertyFlowPropertiesJson is not null)
        {
            facts.Add(new object[]
            {
                "source-api:fact-property-flow", "source-api", "fact-property-flow", "scan-api", "scan-api",
                "1111111111111111111111111111111111111111", FactTypes.PropertyAccessed, "property-flow.fixture.v1",
                EvidenceTiers.Tier2Structural, "OrdersViewModel.CustomerId", "OrdersRepository.CustomerId", "CustomerId", "src/Api/OrdersRepository.cs", 44, 44,
                propertyFlowPropertiesJson
            });
        }

        foreach (var fact in reverseFactOrder ? facts.AsEnumerable().Reverse() : facts)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = """
                insert into combined_facts values (
                  $combined_fact_id, $source_index_id, $original_fact_id, $original_scan_id, $scan_id, 'sample',
                  $commit_sha, null, $fact_type, $rule_id, $evidence_tier, $source_symbol, $target_symbol,
                  $contract_element, $file_path, $start_line, $end_line, 'snippet-hash', $properties_json, '{}'
                );
                """;
            insert.Parameters.AddWithValue("$combined_fact_id", fact[0]);
            insert.Parameters.AddWithValue("$source_index_id", fact[1]);
            insert.Parameters.AddWithValue("$original_fact_id", fact[2]);
            insert.Parameters.AddWithValue("$original_scan_id", fact[3]);
            insert.Parameters.AddWithValue("$scan_id", fact[4]);
            insert.Parameters.AddWithValue("$commit_sha", fact[5]);
            insert.Parameters.AddWithValue("$fact_type", fact[6]);
            insert.Parameters.AddWithValue("$rule_id", fact[7]);
            insert.Parameters.AddWithValue("$evidence_tier", fact[8]);
            insert.Parameters.AddWithValue("$source_symbol", fact[9] ?? DBNull.Value);
            insert.Parameters.AddWithValue("$target_symbol", fact[10] ?? DBNull.Value);
            insert.Parameters.AddWithValue("$contract_element", fact[11] ?? DBNull.Value);
            insert.Parameters.AddWithValue("$file_path", fact[12]);
            insert.Parameters.AddWithValue("$start_line", fact[13]);
            insert.Parameters.AddWithValue("$end_line", fact[14]);
            insert.Parameters.AddWithValue("$properties_json", fact[15]);
            insert.ExecuteNonQuery();
        }

        return path;
    }
}
