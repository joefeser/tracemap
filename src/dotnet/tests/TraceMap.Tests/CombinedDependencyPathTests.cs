using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceMap.Cli;
using TraceMap.Combine;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class CombinedDependencyPathTests
{
    [Theory]
    [InlineData("ordinary", true)]
    [InlineData("bounded-single", true)]
    [InlineData("bounded-combined", true)]
    [InlineData("ordinary", false)]
    [InlineData("bounded-single", false)]
    [InlineData("bounded-combined", false)]
    public async Task Symbol_representatives_do_not_depend_on_fact_ids_or_input_order(string reader, bool hasDeclaration)
    {
        using var temp = new TempDirectory();
        var snapshots = new List<string>();
        foreach (var reverse in new[] { false, true })
        {
            var manifest = Manifest("representatives", "test") with { ScanId = reverse ? "scan-b" : "scan-a" };
            var declaration = MethodFact(manifest, "Widget.Send()", "Widgets/Ω.cs", 40) with
            {
                FactId = reverse ? "z-declaration" : "a-declaration",
                EvidenceTier = EvidenceTiers.Tier2Structural
            };
            var call = CallFact(manifest, "Page.Click()", "Widget.Send()", "Page.cs", 10) with
            { FactId = reverse ? "a-call" : "z-call" };
            var terminal = HttpClientFact(manifest, "GET", "/fixture", "/fixture", "Widget.cs", 42, "Widget.Send()") with
            { FactId = "m-terminal" };
            var facts = hasDeclaration ? new[] { declaration, call, terminal } : new[] { call, terminal };
            var index = Path.Combine(temp.Path, reverse ? "b.sqlite" : "a.sqlite");
            SqliteIndexWriter.Write(index, manifest, reverse ? facts.Reverse().ToArray() : facts);
            if (reader == "bounded-combined")
            {
                var combined = Path.Combine(temp.Path, reverse ? "combined-b.sqlite" : "combined-a.sqlite");
                await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["fixture"]));
                index = combined;
            }
            var query = new CombinedDependencyPathOptions(index, temp.Path, FromSymbol: "Page.Click()", ToSurface: "http-client")
            { ExactFromSymbol = true };
            var budget = new ReportInputBudget(1000, 1000, 16 * 1024 * 1024);
            var report = reader == "bounded-combined"
                ? (await CombinedDependencyPathReporter.BuildBoundedCombinedIndexReportWithTraversalAsync(query, budget)).Report
                : reader == "bounded-single"
                    ? await CombinedDependencyPathReporter.BuildBoundedSingleIndexReportAsync(query, budget)
                    : await CombinedDependencyPathReporter.BuildReportAsync(query);
            Assert.NotEmpty(report.Paths);
            var node = report.Paths.SelectMany(p => p.Nodes).First(n => n.SymbolId == "Widget.Send()");
            Assert.Equal(hasDeclaration ? RuleIds.CSharpSemanticDeclarations : RuleIds.CSharpSemanticCallGraph, node.RuleId);
            Assert.Equal(hasDeclaration ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier1Semantic, node.EvidenceTier);
            Assert.Equal(hasDeclaration ? "Widgets/Ω.cs" : "Page.cs", node.FilePath);
            Assert.Equal(hasDeclaration ? 40 : 10, node.StartLine);
            snapshots.Add(JsonSerializer.Serialize(report.Paths.Select(p => new
            {
                p.Classification, p.Confidence,
                Nodes = p.Nodes.Select(n => new { n.SymbolId, n.NodeKind, n.RuleId, n.EvidenceTier, n.FilePath, n.StartLine }),
                Edges = p.Edges.Select(e => new { e.EdgeKind, e.RuleId, e.EvidenceTier, e.FilePath, e.StartLine })
            })));
        }
        Assert.Equal(snapshots[0], snapshots[1]);
    }

    [Fact]
    public async Task Incomplete_reverse_distance_pass_is_discarded_without_hiding_the_selected_path()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "reverse-distance-fallback") with { CommitSha = new string('a', 40) };
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        var facts = new List<CodeFact>
        {
            CallFact(manifest, "Selected.Root()", "Shared.Query()", "Graph.cs", 1),
            QueryPatternFact(manifest, "Shared.Query()", "Graph.cs", 2)
        };
        facts.AddRange(Enumerable.Range(0, 40).Select(n =>
            CallFact(manifest, $"Unrelated.R{n}()", "Shared.Query()", "Noise.cs", n + 10)));
        SqliteIndexWriter.Write(index, manifest, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));
        var report = await CombinedDependencyPathReporter.BuildReportAsync(new(combined, temp.Path,
            FromSymbol: "Selected.Root()", ToSurface: "sql-query", IncludeLegacyRoots: true,
            MaxDepth: 4, MaxFrontier: 8) { ExactFromSymbol = true, MaxTraversalWork = 1024 });
        Assert.Single(report.Paths);
        Assert.Contains(report.Paths[0].Nodes, node => node.SymbolId == "Shared.Query()");
        Assert.DoesNotContain(report.Gaps, gap => gap.GapKind == "TruncatedByLimit" && gap.Reason == "work");
        Assert.InRange(report.Summary.TraversalWorkUnits!.Value, 1, 1024);
    }

    [Theory]
    [InlineData("compiled-il-call", true, true)]
    [InlineData("compiled-il-callvirt-candidate", true, true)]
    [InlineData("compiled-database-api-candidate", true, true)]
    [InlineData("legacy-root-selection", false, true)]
    [InlineData("legacy-root-selection", true, false)]
    [InlineData("compiled-source-identity", false, true)]
    [InlineData("compiled-source-identity", true, false)]
    [InlineData("projectless-source-pdb-identity", false, true)]
    [InlineData("projectless-source-pdb-identity", true, false)]
    [InlineData("projectless-publish-member-candidate", false, true)]
    [InlineData("projectless-publish-member-candidate", true, false)]
    [InlineData("projectless-publish-method-candidate", false, true)]
    [InlineData("projectless-pdb-compiled-to-source", true, false)]
    [InlineData("projectless-vb-receiver-bridge", false, false)]
    [InlineData("projectless-vb-constructor-bridge", false, false)]
    [InlineData("symbol-reconciliation", true, false)]
    [InlineData("calls", false, false)]
    public void Compiled_baseline_allows_one_root_attachment_then_only_il_edges(string kind, bool entered, bool expected)
        => Assert.Equal(expected, CombinedDependencyPathReporter.CompiledBaselineAllowsEdge(kind, entered));

    [Fact]
    public void Historical_path_summary_keeps_unrecorded_work_unknown_and_new_measurement_round_trips()
    {
        var historical = new CombinedPathSummary(1, 3, 2, 1, 0, 1, false);
        var bytes = JsonSerializer.Serialize(historical);
        Assert.DoesNotContain("TraversalWorkUnits", bytes, StringComparison.Ordinal);
        Assert.Null(JsonSerializer.Deserialize<CombinedPathSummary>(bytes)!.TraversalWorkUnits);
        var measured = historical with { TraversalWorkUnits = 17 };
        Assert.Equal(17, JsonSerializer.Deserialize<CombinedPathSummary>(JsonSerializer.Serialize(measured))!.TraversalWorkUnits);
    }

    [Fact]
    public async Task Selected_symbol_roots_share_one_traversal_work_and_path_budget()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "shared-query-work") with { CommitSha = new string('a', 40) };
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        var facts = Enumerable.Range(0, 2).SelectMany(root => new[]
        {
            CallFact(manifest, $"Root.R{root}()", $"Leaf.L{root}()", "Graph.cs", root + 1),
            QueryPatternFact(manifest, $"Leaf.L{root}()", "Graph.cs", root + 10)
        }).ToArray();
        SqliteIndexWriter.Write(index, manifest, facts);
        var result = await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));
        var source = Assert.Single(result.Sources);
        var roots = Enumerable.Range(0, 2).Select(root => new CombinedPathSymbolRoot(
            source.SourceIndexId, source.ScanId, source.CommitSha, $"Root.R{root}()")).ToArray();
        var options = new CombinedDependencyPathOptions(combined, temp.Path, ToSurface: "sql-query", IncludeLegacyRoots: true)
            { MaxTraversalWork = 3 };
        var workBounded = await CombinedDependencyPathReporter.BuildSelectedSymbolsAsync(options, roots, combinedIndex: true);
        Assert.Equal(2, workBounded.Summary.SelectorCandidateCount);
        Assert.Equal(3, workBounded.Summary.TraversalWorkUnits);
        Assert.Contains(workBounded.Gaps, gap => gap.Reason == "work");
        var pathBounded = await CombinedDependencyPathReporter.BuildSelectedSymbolsAsync(
            options with { MaxTraversalWork = 100, MaxPaths = 1 }, roots, combinedIndex: true);
        Assert.Single(pathBounded.Paths);
        Assert.Contains(pathBounded.Gaps, gap => gap.Reason == "path");
        var compiled = await CombinedDependencyPathReporter.BuildSelectedSymbolsAsync(
            options with { MaxTraversalWork = 100, CompiledOnly = true }, roots, combinedIndex: true);
        Assert.Empty(compiled.Paths); // Source calls must not masquerade as compiled calls.
        Assert.Contains(compiled.Gaps, gap => gap.GapKind == "CompiledBaselineNoPath"
            && gap.RuleId == "combined.paths.query-gap.v1" && gap.EvidenceTier == EvidenceTiers.Tier4Unknown);
        Assert.Equal("compiled-il-with-root-attachment", compiled.Query.TraversalScope);
        Assert.Equal(2, compiled.Summary.SelectorCandidateCount);
        // The old exact-symbol invocation and a single source-bound native root
        // must retain the same evidence, while the shared query can omit it.
        foreach (var root in roots)
        {
            var isolatedOptions = options with { MaxTraversalWork = 100, MaxPaths = 1, ExactFromSymbol = true };
            var stages = new List<string>();
            CombinedPathGraphObservation? observation = null;
            var isolated = await CombinedDependencyPathReporter.BuildSelectedSymbolsAsync(isolatedOptions, [root], true,
                new() { GraphStageObserver = stages.Add, GraphObservationObserver = usage => observation = usage });
            var old = await CombinedDependencyPathReporter.BuildReportAsync(isolatedOptions with
                { FromSymbol = root.SymbolId, FromSource = "server" });
            Assert.Equal(JsonSerializer.Serialize(old.Paths), JsonSerializer.Serialize(isolated.Paths));
            Assert.Single(isolated.Paths);
            Assert.False(isolated.Summary.Truncated);
            Assert.Equal(1, isolated.Summary.SelectorCandidateCount);
            Assert.Contains("report-traversal", stages);
            Assert.NotNull(observation);
            Assert.True(observation.FactPayloadRowsRead > 0);
            Assert.Equal(observation.FactPayloadRowsRead, observation.FactPayloadRowsByStage!.Values.Sum());
        }
    }

    [Fact]
    public async Task Seven_root_shared_cap_is_not_single_handler_parity_and_isolated_query_preserves_variants()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "synthetic-handler-budget") with { CommitSha = new string('a', 40) };
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        var facts = new List<CodeFact>();
        for (var root = 0; root < 7; root++)
            for (var branch = 0; branch < 13; branch++)
            {
                var caller = $"Synthetic.Page{root}.Lookup_Init()";
                var callee = $"Synthetic.Store{root}.Read{branch}()";
                // Thirteen method chains with 41 distinct retained call-site variants.
                for (var variant = 0; variant < (branch == 0 ? 5 : 3); variant++)
                    facts.Add(CallFact(manifest, caller, callee, $"Page{root}.cs", 10 + branch * 10 + variant));
                facts.Add(QueryPatternFact(manifest, callee, $"Store{root}.cs", branch + 1));
            }
        SqliteIndexWriter.Write(index, manifest, facts);
        var result = await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));
        var source = Assert.Single(result.Sources);
        var roots = Enumerable.Range(0, 7).Select(root => new CombinedPathSymbolRoot(source.SourceIndexId,
            source.ScanId, source.CommitSha, $"Synthetic.Page{root}.Lookup_Init()")).ToArray();
        var options = new CombinedDependencyPathOptions(combined, temp.Path, ToSurface: "sql-query",
            IncludeLegacyRoots: true, MaxDepth: 20, MaxPaths: 256) { MaxTraversalWork = 2_000_000 };
        var shared = await CombinedDependencyPathReporter.BuildSelectedSymbolsAsync(options, roots, true);
        Assert.Equal(256, shared.Paths.Count);
        Assert.True(shared.Summary.Truncated);
        Assert.Contains(shared.Gaps, gap => gap.Reason == "path");
        var selectedRoot = roots.First(root => shared.Paths.Count(path => path.Nodes[0].SymbolId == root.SymbolId) < 41);
        var isolated = await CombinedDependencyPathReporter.BuildSelectedSymbolsAsync(options with { ExactFromSymbol = true }, [selectedRoot], true);
        var historical = await CombinedDependencyPathReporter.BuildReportAsync(options with
            { ExactFromSymbol = true, FromSymbol = selectedRoot.SymbolId, FromSource = "server" });
        Assert.Equal(JsonSerializer.Serialize(historical.Paths), JsonSerializer.Serialize(isolated.Paths));
        var grouped = GroupedCompiledPathHandoffBuilder.Create(isolated, HashFileForHandlerFixture(combined));
        Assert.Equal(13, grouped.Chains.Count);
        Assert.Equal(41, grouped.Variants.Count);
        Assert.False(isolated.Summary.Truncated);
        Assert.Equal(shared.Summary.GraphNodeCount, isolated.Summary.GraphNodeCount);
        Assert.Equal(shared.Summary.GraphEdgeCount, isolated.Summary.GraphEdgeCount);
    }

    private static string HashFileForHandlerFixture(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Theory]
    [InlineData(0, 0, 0, 0, "bound-method-name-unavailable")]
    [InlineData(1, 0, 0, 0, "method-absent-from-receipt-bound-assemblies")]
    [InlineData(1, 1, 0, 0, "qualified-containing-type-unmatched")]
    [InlineData(1, 1, 1, 0, "parameter-shape-unmatched")]
    [InlineData(2, 2, 2, 2, "multiple-qualified-compatible-members")]
    public void Publish_member_gap_reason_identifies_the_failed_matching_stage(
        int named, int inBoundAssembly, int inQualifiedType, int compatibleSignature, string expected)
    {
        Assert.Equal(expected, CombinedDependencyPathReporter.PublishMemberGapReason(
            named, inBoundAssembly, inQualifiedType, compatibleSignature));
    }

    [Fact]
    public async Task Paths_rejects_nonpositive_traversal_work_even_without_matching_roots()
    {
        var error = await Assert.ThrowsAsync<ArgumentException>(() => CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions("missing.sqlite", "out") { MaxTraversalWork = 0 }));
        Assert.Contains("--max-traversal-work", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Legacy_depth_first_traversal_preserves_reconvergent_routes_under_frontier_bound()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "tracemap-milestone15");
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        var facts = new List<CodeFact>();
        for (var i = 0; i < 8; i++)
        {
            facts.Add(CallFact(manifest, "Root.Start()", $"Branch.B{i}()", "Graph.cs", i + 1));
            for (var j = 0; j < 8; j++)
                facts.Add(CallFact(manifest, $"Branch.B{i}()", $"Leaf.L{j}()", "Graph.cs", 20 + i * 8 + j));
        }
        for (var j = 0; j < 8; j++)
            facts.Add(QueryPatternFact(manifest, $"Leaf.L{j}()", "Graph.cs", 100 + j));
        SqliteIndexWriter.Write(index, manifest, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));
        var options = new CombinedDependencyPathOptions(combined, Path.Combine(temp.Path, "out"),
            FromSymbol: "Root.Start()", ToSurface: "sql-query", View: LegacyFlowReportConstants.View,
            MaxDepth: 8, MaxPaths: 1000, MaxFrontier: 24);
        var first = await CombinedDependencyPathReporter.WriteAsync(options);
        Assert.Equal(64, first.Report.Paths.Count);
        Assert.NotNull(first.Report.Summary.TraversalWorkUnits);
        Assert.InRange(first.Report.Summary.TraversalWorkUnits.GetValueOrDefault(), 1, options.MaxTraversalWork);
        Assert.DoesNotContain(first.Report.Gaps, gap => gap.GapKind == "TruncatedByLimit");
        var breadthFirst = await CombinedDependencyPathReporter.WriteAsync(options with { View = null });
        Assert.Contains(breadthFirst.Report.Gaps, gap => gap.Reason == "frontier" && gap.GapKind == "TruncatedByLimit");
        var second = await CombinedDependencyPathReporter.WriteAsync(options with { OutputPath = Path.Combine(temp.Path, "again") });
        Assert.Equal(JsonSerializer.Serialize(first.Report), JsonSerializer.Serialize(second.Report));
        var frontier = await CombinedDependencyPathReporter.WriteAsync(options with { MaxFrontier = 1 });
        Assert.Contains(frontier.Report.Gaps, gap => gap.Reason == "frontier" && gap.GapKind == "TruncatedByLimit");
        var paths = await CombinedDependencyPathReporter.WriteAsync(options with { MaxPaths = 1 });
        Assert.Contains(paths.Report.Gaps, gap => gap.Reason == "path" && gap.GapKind == "TruncatedByLimit");
        var depth = await CombinedDependencyPathReporter.WriteAsync(options with { MaxDepth = 2 });
        Assert.Contains(depth.Report.Gaps, gap => gap.Reason == "depth" && gap.GapKind == "TruncatedByLimit");
        var witnesses = depth.Report.Gaps.Where(gap => gap.CutoffWitness is not null).ToArray();
        Assert.InRange(witnesses.Length, 1, 3);
        Assert.All(witnesses, gap =>
        {
            var witness = gap.CutoffWitness!;
            Assert.NotEmpty(witness.Edges);
            Assert.Equal(witness.Edges.Count + 1, witness.Nodes.Count);
            Assert.Equal(gap.NodeId, witness.Nodes[^1].NodeId);
            Assert.False(witness.PrefixTruncated);
            for (var i = 0; i < witness.Edges.Count; i++)
            {
                Assert.Equal(witness.Nodes[i].NodeId, witness.Edges[i].FromNodeId);
                Assert.Equal(witness.Nodes[i + 1].NodeId, witness.Edges[i].ToNodeId);
                Assert.False(string.IsNullOrEmpty(witness.Edges[i].RuleId));
                Assert.False(string.IsNullOrEmpty(witness.Edges[i].EvidenceTier));
            }
        });
        var depthAgain = await CombinedDependencyPathReporter.WriteAsync(options with { MaxDepth = 2 });
        Assert.Equal(JsonSerializer.Serialize(depth.Report), JsonSerializer.Serialize(depthAgain.Report));
        facts.Add(CallFact(manifest, "Leaf.L0()", "Root.Start()", "Graph.cs", 200));
        var cycleIndex = Path.Combine(temp.Path, "cycle.sqlite");
        var cycleCombined = Path.Combine(temp.Path, "cycle-combined.sqlite");
        SqliteIndexWriter.Write(cycleIndex, manifest, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([cycleIndex], cycleCombined, ["server"]));
        var cycle = await CombinedDependencyPathReporter.WriteAsync(options with { IndexPath = cycleCombined });
        Assert.Equal(64, cycle.Report.Paths.Count);
        Assert.Contains(cycle.Report.Gaps, gap => gap.Reason == "cycle" && gap.GapKind == "TruncatedByLimit");
        var cycleWitnesses = cycle.Report.Gaps.Where(gap => gap.Reason == "cycle" && gap.CutoffWitness is not null).ToArray();
        Assert.InRange(cycleWitnesses.Length, 1, 3);
        Assert.All(cycleWitnesses, gap => Assert.True(gap.CutoffWitness!.LastEdgeNotTraversed));
        var workOptions = options with { MaxTraversalWork = 20 };
        var workBounded = await CombinedDependencyPathReporter.WriteAsync(workOptions);
        Assert.Contains(workBounded.Report.Gaps, gap => gap.Reason == "work" && gap.GapKind == "TruncatedByLimit");
        Assert.True(workBounded.Report.Paths.Count < 64);
        Assert.Equal(20, workBounded.Report.Summary.TraversalWorkUnits);
        var workAgain = await CombinedDependencyPathReporter.WriteAsync(workOptions);
        Assert.Equal(JsonSerializer.Serialize(workBounded.Report), JsonSerializer.Serialize(workAgain.Report));
        var noTerminalIndex = Path.Combine(temp.Path, "no-terminal.sqlite");
        var noTerminalCombined = Path.Combine(temp.Path, "no-terminal-combined.sqlite");
        SqliteIndexWriter.Write(noTerminalIndex, manifest, facts.Where(fact => fact.FactType == FactTypes.CallEdge).ToArray());
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([noTerminalIndex], noTerminalCombined, ["server"]));
        var noTerminal = await CombinedDependencyPathReporter.WriteAsync(workOptions with { IndexPath = noTerminalCombined });
        Assert.Contains(noTerminal.Report.Gaps, gap => gap.Reason == "work" && gap.GapKind == "TruncatedByLimit");
        Assert.Equal(20, noTerminal.Report.Summary.TraversalWorkUnits);
    }

    [Theory]
    [InlineData("projectless-publish-member-candidate", "b", "a", true)]
    [InlineData("calls", "b", "a", false)]
    [InlineData("projectless-publish-member-candidate", "b", "c", false)]
    public void Publish_identity_roundtrip_is_only_an_immediate_candidate_reverse(string kind, string from, string to, bool expected)
    {
        Assert.Equal(expected, CombinedDependencyPathReporter.IsPublishIdentityRoundtrip(
            "projectless-publish-member-candidate", "a", "b", kind, from, to));
    }

    [Theory]
    [InlineData("terminal-route-not-found-within-depth-bound")]
    [InlineData("terminal-distance-exceeds-remaining-depth")]
    [InlineData("candidate-identity-roundtrip")]
    [InlineData("depth-limit-reached")]
    [InlineData("repeated-node-cycle")]
    public void Cutoff_prose_is_regenerated_without_exempting_arbitrary_messages(string cause)
    {
        var gap = new CombinedPathGap("gap", "TruncatedByLimit", "NeedsReviewPath",
            "SELECT private_marker FROM private_table", null, null, null, null,
            "combined.paths.truncation-gap.v1", "Tier4Unknown", null, null, "depth") { CutoffCause = cause };
        var sanitized = CombinedDependencyPathReporter.SanitizeGap(gap);
        Assert.Equal(CombinedDependencyPathReporter.CutoffDiagnosticMessage(cause), sanitized.Message);
        Assert.DoesNotContain("redacted-hash", sanitized.Message);
        Assert.DoesNotContain("private_marker", sanitized.Message);
        var unknown = CombinedDependencyPathReporter.SanitizeGap(gap with { CutoffCause = "unrecognized" });
        Assert.DoesNotContain("private_marker", unknown.Message);
        var otherRule = CombinedDependencyPathReporter.SanitizeGap(gap with { RuleId = "other.rule" });
        Assert.DoesNotContain("private_marker", otherRule.Message);
        Assert.NotEqual(sanitized.Message, otherRule.Message);
    }

    [Fact]
    public async Task Reverse_pruning_distinguishes_missing_bounded_route_from_known_excess_distance()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "tracemap-milestone15");
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        var facts = new List<CodeFact>
        {
            CallFact(manifest, "Root.Start()", "Leaf.Query()", "Graph.cs", 1),
            CallFact(manifest, "Root.Start()", "Branch.Long()", "Graph.cs", 2),
            CallFact(manifest, "Branch.Long()", "Leaf.Query()", "Graph.cs", 3),
            CallFact(manifest, "Root.Start()", "Branch.Unknown()", "Graph.cs", 4),
            QueryPatternFact(manifest, "Leaf.Query()", "Graph.cs", 5)
        };
        SqliteIndexWriter.Write(index, manifest, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));
        var result = await CombinedDependencyPathReporter.WriteAsync(new CombinedDependencyPathOptions(combined,
            Path.Combine(temp.Path, "out"), FromSymbol: "Root.Start()", ToSurface: "sql-query",
            View: LegacyFlowReportConstants.View, MaxDepth: 2, MaxPaths: 100, MaxFrontier: 100)
            { MaxTraversalWork = 4096 });
        Assert.NotEmpty(result.Report.Paths);
        Assert.True(result.Report.Summary.Truncated);
        Assert.Contains(result.Report.Gaps, gap => gap.CutoffCause == "terminal-route-not-found-within-depth-bound");
        Assert.Contains(result.Report.Gaps, gap => gap.CutoffCause == "terminal-distance-exceeds-remaining-depth");
        Assert.All(result.Report.Gaps.Where(gap => gap.CutoffCause is not null), gap => Assert.Equal("depth", gap.Reason));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(2, true)]
    [InlineData(4, true)]
    [InlineData(8, true)]
    public async Task Depth_uncertainty_preserves_short_variants_and_separates_terminal_inventory(int depth, bool inventory)
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "depth-inventory-controls") with { CommitSha = new string('a', 40) };
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        var facts = new List<CodeFact>
        {
            CallFact(manifest, "Root.Start()", "Short.Query()", "Root.cs", 1),
            CallFact(manifest, "Root.Start()", "Short.Query()", "Root.cs", 2),
            QueryPatternFact(manifest, "Short.Query()", "Short.cs", 1),
            CallFact(manifest, "Root.Start()", "Long.M0()", "Root.cs", 3),
            CallFact(manifest, "Root.Start()", "Unknown.Leaf()", "Root.cs", 4),
            QueryPatternFact(manifest, "Long.M4()", "Long.cs", 10)
        };
        for (var i = 0; i < 4; i++)
            facts.Add(CallFact(manifest, $"Long.M{i}()", $"Long.M{i + 1}()", "Long.cs", i + 1));
        SqliteIndexWriter.Write(index, manifest, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));
        var options = new CombinedDependencyPathOptions(combined, temp.Path, FromSymbol: "Root.Start()",
            ToSurface: "sql-query", IncludeLegacyRoots: true, MaxDepth: depth, MaxPaths: 100, MaxFrontier: 100)
            { ExactFromSymbol = true, MaxTraversalWork = 4096, InventoryDistinctTerminals = inventory };
        var report = await CombinedDependencyPathReporter.BuildReportAsync(options);
        Assert.Equal(2, report.Paths.Count(path => path.Nodes.Any(node => node.SymbolId == "Short.Query()")));
        Assert.Equal(inventory || depth >= 6,
            report.Paths.Any(path => path.Nodes.Any(node => node.SymbolId == "Long.M4()")));
        Assert.DoesNotContain(report.Paths, path => path.Nodes.Any(node => node.SymbolId == "Unknown.Leaf()"));
        Assert.DoesNotContain(report.Gaps, gap => gap.GapKind == "TruncatedByLimit" && gap.Reason == "work");
        Assert.InRange(report.Summary.TraversalWorkUnits!.Value, 1, 4096);
        if (!inventory)
        {
            Assert.True(report.Summary.Truncated);
            Assert.Contains(report.Gaps, gap => gap.CutoffCause == "terminal-route-not-found-within-depth-bound");
        }
        var replay = await CombinedDependencyPathReporter.BuildReportAsync(options);
        Assert.Equal(JsonSerializer.Serialize(report.Paths), JsonSerializer.Serialize(replay.Paths));
        Assert.Equal(JsonSerializer.Serialize(report.Gaps), JsonSerializer.Serialize(replay.Gaps));
        Assert.Equal(report.Summary.TraversalWorkUnits, replay.Summary.TraversalWorkUnits);
    }

    [Fact]
    public async Task Legacy_terminal_prewalk_retains_shortest_witness_beyond_display_depth()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "terminal-prewalk");
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        var facts = Enumerable.Range(0, 12)
            .Select(index => CallFact(
                manifest,
                $"Chain.M{index}()",
                $"Chain.M{index + 1}()",
                "Chain.cs",
                index + 1))
            .Append(CallFact(manifest, "Chain.M5()", "Chain.M2()", "Chain.cs", 15))
            .Append(QueryPatternFact(manifest, "Chain.M12()", "Chain.cs", 20))
            .ToArray();
        SqliteIndexWriter.Write(index, manifest, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(new(
            combined,
            Path.Combine(temp.Path, "out"),
            FromSymbol: "Chain.M0()",
            ToSurface: "sql-query",
            View: LegacyFlowReportConstants.View,
            MaxDepth: 3,
            MaxPaths: 10,
            MaxFrontier: 100));

        var path = Assert.Single(result.Report.Paths);
        Assert.True(path.Length > result.Report.Query.MaxDepth);
        Assert.Equal(path.Nodes.Count, path.Nodes.Select(node => node.NodeId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("sql-query", path.Nodes[^1].SurfaceKind);
        Assert.Contains(path.Notes, note => note.Code == "TerminalReachabilityPrewalk");
        Assert.Contains(result.Report.Gaps, gap => gap.Reason == "depth" && gap.GapKind == "TruncatedByLimit");
    }

    [Fact]
    public async Task Terminal_inventory_preserves_bounded_alternate_routes_to_one_terminal()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("server", "shared-terminal-routes");
        var index = Path.Combine(temp.Path, "index.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        SqliteIndexWriter.Write(index, manifest, [
            CallFact(manifest, "Page.Init()", "Service.First()", "Page.cs", 1),
            CallFact(manifest, "Page.Init()", "Service.Second()", "Page.cs", 2),
            CallFact(manifest, "Service.First()", "Store.Read()", "Service.cs", 3),
            CallFact(manifest, "Service.Second()", "Store.Read()", "Service.cs", 4),
            QueryPatternFact(manifest, "Store.Read()", "Store.cs", 5)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combined, ["server"]));

        var options = new CombinedDependencyPathOptions(
            combined,
            Path.Combine(temp.Path, "out"),
            FromSymbol: "Page.Init()",
            ToSurface: "sql-query",
            View: LegacyFlowReportConstants.View,
            MaxDepth: 8,
            MaxPaths: 10,
            MaxFrontier: 100)
        {
            InventoryDistinctTerminals = true
        };
        var result = await CombinedDependencyPathReporter.WriteAsync(options);

        Assert.Equal(2, result.Report.Paths.Count);
        Assert.Single(result.Report.Paths.Select(path => path.Nodes[^1].NodeId).Distinct(StringComparer.Ordinal));
        Assert.Contains(result.Report.Paths, path => path.Nodes.Any(node => node.SymbolId == "Service.First()"));
        Assert.Contains(result.Report.Paths, path => path.Nodes.Any(node => node.SymbolId == "Service.Second()"));
        Assert.DoesNotContain(result.Report.Gaps, gap => gap.GapKind == "TruncatedByLimit");
        var again = await CombinedDependencyPathReporter.WriteAsync(options with { OutputPath = Path.Combine(temp.Path, "again") });
        Assert.Equal(JsonSerializer.Serialize(result.Report), JsonSerializer.Serialize(again.Report));
    }

    [Fact]
    public async Task Ambiguous_routes_retain_each_client_path()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "paths");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/api/orders/{id}", "/api/orders/{}", "src/orders.ts", 5)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", "Other.Get", "A.cs", 5),
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, repository, "Controllers/OrdersController.cs", 14),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client", "server"]));
        foreach (var selector in new[] { "GET /api/orders/{}", null })
        {
            var result = await CombinedDependencyPathReporter.WriteAsync(new CombinedDependencyPathOptions(
                combinedPath, outDir, FromEndpoint: selector, FromSource: "client", ToSurface: "sql-query"));
            var path = Assert.Single(result.Report.Paths);
            Assert.Equal("NeedsReviewPath", path.Classification);
            Assert.Contains(path.Edges, e => e.EdgeKind == "endpoint-match" && e.Classification == "AmbiguousMatch");
        }
    }

    [Fact]
    public async Task Paths_writes_endpoint_to_sql_markdown_and_json_without_mutating_combined_index()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "paths");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/api/orders/{id}", "/api/orders/{}", "src/orders.ts", 5)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, repository, "Controllers/OrdersController.cs", 14),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client", "server"]));
        var before = await Sha256Async(combinedPath);

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                outDir,
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "client",
                ToSurface: "sql-query"));

        Assert.Equal(before, await Sha256Async(combinedPath));
        Assert.True(File.Exists(Path.Combine(outDir, "paths-report.md")));
        Assert.True(File.Exists(Path.Combine(outDir, "paths-report.json")));
        var path = Assert.Single(result.Report.Paths);
        Assert.Equal("sql-query", path.Nodes.Last().SurfaceKind);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "endpoint-match");
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "calls");
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "surface-evidence");
        Assert.Equal("NeedsReviewPath", path.Classification);

        var markdown = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.md"));
        Assert.Contains("TraceMap Paths Report", markdown);
        Assert.Contains("source transition:", markdown);
        Assert.Contains("sql-query", markdown);
        Assert.DoesNotContain("Inventory rows are capped", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("select * from orders", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(temp.Path, markdown, StringComparison.OrdinalIgnoreCase);

        var json = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.json"));
        Assert.DoesNotContain("generatedAt", json, StringComparison.OrdinalIgnoreCase);
        var document = JsonSerializer.Deserialize<CombinedDependencyPathReport>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(document);
        Assert.Equal(result.Report.Paths.Count, document!.Paths.Count);

        var secondOutDir = Path.Combine(temp.Path, "paths-second");
        await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                secondOutDir,
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "client",
                ToSurface: "sql-query"));
        Assert.Equal(markdown, await File.ReadAllTextAsync(Path.Combine(secondOutDir, "paths-report.md")));
        Assert.Equal(json, await File.ReadAllTextAsync(Path.Combine(secondOutDir, "paths-report.json")));
    }

    [Fact]
    public async Task Paths_traverse_static_interface_dispatch_candidates_as_needs_review()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "paths");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var service = "Server.IOrderService.Get(System.Int32)";
        var implementation = "Server.OrderService.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, service, "Controllers/OrdersController.cs", 14),
            SymbolRelationshipFact(server, implementation, service, "Services/OrderService.cs", 18),
            CallFact(server, implementation, repository, "Services/OrderService.cs", 21),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                outDir,
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths);
        Assert.Equal(CombinedDependencyPathClassifications.NeedsReviewPath, path.Classification);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "calls"
            && edge.FilePath == "Controllers/OrdersController.cs"
            && edge.StartLine == 14);
        var candidate = Assert.Single(path.Edges, edge => edge.EdgeKind == "interface-candidate");
        Assert.Equal("combined.dispatch-candidate.v1", candidate.RuleId);
        Assert.Equal(EvidenceTiers.Tier1Semantic, candidate.EvidenceTier);
        Assert.Equal(StaticDispatchCandidateStates.SymbolBackedCandidate, candidate.CandidateState);
        Assert.Equal("interface-member", candidate.CandidateBridgeKind);
        Assert.NotEmpty(candidate.SupportingCombinedEdgeIds);
        Assert.Contains(path.Notes, note => note.Code == "StaticDispatchCandidate");
        Assert.Equal("sql-query", path.Nodes.Last().SurfaceKind);
        Assert.DoesNotContain(result.Report.Gaps, gap => gap.GapKind == "TruncatedByLimit"
            && gap.Reason == "cycle"
            && (gap.NodeId == candidate.FromNodeId || gap.NodeId == candidate.ToNodeId));

        var markdown = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.md"));
        Assert.Contains("interface-candidate", markdown);
        Assert.Contains("StaticDispatchCandidate", markdown);
        Assert.DoesNotContain("runtime target", markdown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Paths_traverse_explicit_interface_dispatch_candidates_from_relationship_identity()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var service = "Server.IOrderService.Get(System.Int32)";
        var explicitImplementation = "Server.OrderService.Server.IOrderService.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, service, "Controllers/OrdersController.cs", 14),
            SymbolRelationshipFact(server, explicitImplementation, service, "Services/OrderService.cs", 18),
            CallFact(server, explicitImplementation, repository, "Services/OrderService.cs", 21),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query"));

        var path = result.Report.Paths.First(candidatePath => candidatePath.Edges.Any(edge => edge.EdgeKind == "interface-candidate"));
        Assert.Equal(CombinedDependencyPathClassifications.NeedsReviewPath, path.Classification);
        var candidate = Assert.Single(path.Edges, edge => edge.EdgeKind == "interface-candidate");
        Assert.Equal("combined.dispatch-candidate.v1", candidate.RuleId);
        Assert.Contains(path.Nodes, node => node.DisplayName == explicitImplementation);
        Assert.DoesNotContain(result.Report.Gaps, gap => gap.GapKind == "MemberCandidateUnavailable");
    }

    [Fact]
    public async Task Paths_traverse_static_override_dispatch_candidates_as_needs_review()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var abstraction = "Server.OrderProcessor.Process(System.Int32)";
        var overrideMethod = "Server.PriorityOrderProcessor.Process(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, abstraction, "Controllers/OrdersController.cs", 14),
            SymbolRelationshipFact(server, overrideMethod, abstraction, "Services/PriorityOrderProcessor.cs", 18, relationshipKind: "Overrides"),
            CallFact(server, overrideMethod, repository, "Services/PriorityOrderProcessor.cs", 21),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths);
        Assert.Equal(CombinedDependencyPathClassifications.NeedsReviewPath, path.Classification);
        var candidate = Assert.Single(path.Edges, edge => edge.EdgeKind == "override-candidate");
        Assert.Equal("combined.dispatch-candidate.v1", candidate.RuleId);
        Assert.Equal(EvidenceTiers.Tier1Semantic, candidate.EvidenceTier);
        Assert.NotEmpty(candidate.SupportingCombinedEdgeIds);
        Assert.Contains(path.Notes, note => note.Code == "StaticDispatchCandidate");
        Assert.Equal("sql-query", path.Nodes.Last().SurfaceKind);
    }

    [Fact]
    public async Task Paths_traverse_static_override_chain_candidates_with_stable_output()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var abstraction = "Server.OrderProcessor.Process(System.Int32)";
        var intermediate = "Server.MidOrderProcessor.Process(System.Int32)";
        var overrideMethod = "Server.APriorityOrderProcessor.Process(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, abstraction, "Controllers/OrdersController.cs", 14),
            SymbolRelationshipFact(server, intermediate, abstraction, "Services/MidOrderProcessor.cs", 18, relationshipKind: "Overrides"),
            SymbolRelationshipFact(server, overrideMethod, intermediate, "Services/APriorityOrderProcessor.cs", 19, relationshipKind: "Overrides"),
            CallFact(server, overrideMethod, repository, "Services/APriorityOrderProcessor.cs", 21),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths-first"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query",
                MaxDepth: 5));
        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths-second"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query",
                MaxDepth: 5));

        var path = Assert.Single(result.Report.Paths);
        Assert.Equal(CombinedDependencyPathClassifications.NeedsReviewPath, path.Classification);
        var candidate = Assert.Single(path.Edges, edge => edge.EdgeKind == "override-candidate");
        Assert.Equal("combined.dispatch-candidate.v1", candidate.RuleId);
        Assert.True(candidate.SupportingCombinedEdgeIds.Count >= 2);
        Assert.Contains(path.Nodes, node => node.DisplayName == overrideMethod);
        Assert.DoesNotContain(path.Nodes, node => node.DisplayName == intermediate);
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-first", "paths-report.md")),
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-second", "paths-report.md")));
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-first", "paths-report.json")),
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-second", "paths-report.json")));
    }

    [Fact]
    public void Static_dispatch_override_chain_respects_depth_bound_and_cycle_protection()
    {
        var nodes = Enumerable.Range(0, 7)
            .ToDictionary(
                index => $"method-{index}",
                index => new StaticDispatchCandidateNode(
                    $"method-{index}",
                    "Method",
                    $"Server.Processor{index}.Process(System.Int32)",
                    "server",
                    "server",
                    "commit",
                    $"Services/Processor{index}.cs",
                    10 + index,
                    10 + index),
                StringComparer.Ordinal);
        var relationships = Enumerable.Range(1, 6)
            .Select(index => new StaticDispatchRelationshipEdge(
                $"rel-{index}",
                "overrides",
                "Overrides",
                $"method-{index}",
                $"method-{index - 1}",
                EvidenceTiers.Tier1Semantic,
                [$"fact-{index}"],
                [$"edge-{index}"],
                $"Services/Processor{index}.cs",
                20 + index,
                20 + index,
                SourceSymbolId: $"method-symbol-{index}",
                TargetSymbolId: $"method-symbol-{index - 1}",
                ExtractorVersion: "test/1.0"))
            .Append(new StaticDispatchRelationshipEdge(
                "rel-cycle",
                "overrides",
                "Overrides",
                "method-0",
                "method-2",
                EvidenceTiers.Tier1Semantic,
                ["fact-cycle"],
                ["edge-cycle"],
                "Services/Processor0.cs",
                40,
                40,
                SourceSymbolId: "method-symbol-0",
                TargetSymbolId: "method-symbol-2",
                ExtractorVersion: "test/1.0"))
            .Reverse()
            .ToArray();

        var first = StaticDispatchCandidateBuilder.Build(nodes, relationships, options: new StaticDispatchCandidateBuildOptions(CandidateLimit: 20));
        var second = StaticDispatchCandidateBuilder.Build(nodes, relationships, options: new StaticDispatchCandidateBuildOptions(CandidateLimit: 20));

        var rootCandidates = first.Edges
            .Where(edge => edge.AbstractionSymbolId == "method-0")
            .ToArray();
        Assert.Equal(StaticDispatchCandidateBuilder.DefaultMaxOverrideDepth, rootCandidates.Length);
        Assert.DoesNotContain(rootCandidates, edge => edge.CandidateSymbolId == "method-6");
        Assert.All(rootCandidates, edge => Assert.Equal(StaticDispatchBridgeKinds.OverrideMember, edge.BridgeKind));
        Assert.Contains(first.Gaps, gap => gap.GapKind == "DispatchCandidateTruncatedByLimit"
            && gap.NodeId == "method-0"
            && gap.Reason == "override-depth");
        Assert.Equal(
            first.Edges.Select(edge => edge.CandidateId).ToArray(),
            second.Edges.Select(edge => edge.CandidateId).ToArray());
    }

    [Fact]
    public async Task Paths_static_dispatch_candidate_output_is_byte_stable()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var service = "Server.IOrderService.Get(System.Int32)";
        var implementation = "Server.OrderService.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, service, "Controllers/OrdersController.cs", 14),
            SymbolRelationshipFact(server, implementation, service, "Services/OrderService.cs", 18),
            CallFact(server, implementation, repository, "Services/OrderService.cs", 21),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths-first"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query"));
        await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths-second"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query"));

        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-first", "paths-report.md")),
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-second", "paths-report.md")));
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-first", "paths-report.json")),
            await File.ReadAllTextAsync(Path.Combine(temp.Path, "paths-second", "paths-report.json")));
    }

    [Fact]
    public async Task Paths_annotate_relationship_backed_candidate_with_matching_registration_context()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var service = "Server.IOrderService.Get(System.Int32)";
        var implementation = "Server.OrderService.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, service, "Controllers/OrdersController.cs", 14),
            SymbolRelationshipFact(server, implementation, service, "Services/OrderService.cs", 18),
            DependencyRegistrationFact(server, "Server.IOrderService", "Server.OrderService", "AddScoped", 0, "Startup/CompositionRoot.cs", 20),
            CallFact(server, implementation, repository, "Services/OrderService.cs", 21),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths);
        var candidate = Assert.Single(path.Edges, edge => edge.EdgeKind == "interface-candidate");
        Assert.Equal("registration-context-candidate", candidate.RegistrationContext);
        var registrationFactId = Assert.Single(candidate.SupportingRegistrationFactIds!);
        Assert.Contains(registrationFactId, candidate.SupportingFactIds);
        Assert.Contains(path.Notes, note => note.Code == "DependencyRegistrationContext");
        Assert.DoesNotContain(result.Report.Gaps, gap => gap.GapKind == "RegistrationCompatibilityUnproven");
    }

    [Fact]
    public async Task Paths_preserve_unproven_registration_as_gap_without_creating_candidate()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var service = "Server.IOrderService.Get(System.Int32)";
        var implementation = "Server.OrderService.Get(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            SymbolRelationshipFact(server, implementation, service, "Services/OrderService.cs", 18),
            DependencyRegistrationFact(server, "Server.IOrderService", "Server.OtherOrderService", "AddScoped", 0, "Startup/CompositionRoot.cs", 20)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var inventory = await CombinedDependencyPathReporter.BuildGraphInventoryAsync(combinedPath);

        var candidate = Assert.Single(inventory.Edges, edge => edge.EdgeKind == "interface-candidate");
        Assert.Null(candidate.RegistrationContext);
        Assert.Null(candidate.SupportingRegistrationFactIds);
        var gap = Assert.Single(inventory.Gaps, gap => gap.GapKind == "RegistrationCompatibilityUnproven");
        Assert.NotNull(gap.CombinedFactId);
        Assert.Equal("dependency-registration-context", gap.EvidenceScope);
        Assert.DoesNotContain(inventory.Nodes, node => node.DisplayName.Contains("OtherOrderService", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Paths_preserve_closed_constructed_generic_registration_context()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var service = "Server.IRepository<Server.Order>.Get(System.Int32)";
        var implementation = "Server.Repository<Server.Order>.Get(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            SymbolRelationshipFact(server, implementation, service, "Services/Repository.cs", 18),
            DependencyRegistrationFact(
                server,
                "Server.IRepository<Server.Order>",
                "Server.Repository<Server.Order>",
                "AddScoped",
                0,
                "Startup/CompositionRoot.cs",
                20)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var inventory = await CombinedDependencyPathReporter.BuildGraphInventoryAsync(combinedPath);

        var candidate = Assert.Single(inventory.Edges, edge => edge.EdgeKind == "interface-candidate");
        Assert.Equal("registration-context-candidate", candidate.RegistrationContext);
        Assert.DoesNotContain(inventory.Gaps, gap => gap.GapKind == "GenericCandidateNeedsReview");
    }

    [Fact]
    public void Static_dispatch_matches_closed_registration_to_open_generic_relationship_definition()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new("service", "Method", "Server.IRepository<T>.Get(System.Int32)", "server", "server", "commit", "Services/IRepository.cs", 10, 10),
            ["implementation"] = new("implementation", "Method", "Server.Repository<T>.Get(System.Int32)", "server", "server", "commit", "Services/Repository.cs", 20, 20)
        };
        var serviceDefinitionId = TestTypeSymbolId("Server.IRepository<T>");
        var implementationDefinitionId = TestTypeSymbolId("Server.Repository<T>");
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "relationship", "implements", "ImplementsInterfaceMember", "implementation", "service",
                EvidenceTiers.Tier1Semantic, ["relationship-fact"], ["relationship-edge"], "Services/Repository.cs", 20, 20,
                implementationDefinitionId, serviceDefinitionId,
                "csharp method test Server.Repository<T>.Get(System.Int32)",
                "csharp method test Server.IRepository<T>.Get(System.Int32)",
                "test/1.0")
        };
        var registrations = new[]
        {
            new StaticDispatchRegistrationFact(
                "registration", "server", "server", "Server.IRepository<Server.Order>", "Server.Repository<Server.Order>",
                serviceDefinitionId, implementationDefinitionId, "AddScoped", StaticDispatchRegistrationShapes.ClosedTypePair,
                EvidenceTiers.Tier1Semantic, RuleIds.CSharpSemanticRuntimeEvidence, "Startup/CompositionRoot.cs", 30, 30, "commit", "test/1.0")
        };

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: registrations);

        var candidate = Assert.Single(result.Edges);
        Assert.Equal(StaticDispatchRegistrationContexts.Candidate, candidate.RegistrationContext);
        Assert.Equal(["registration"], candidate.SupportingRegistrationFactIds);
        Assert.DoesNotContain(result.Gaps, gap => gap.GapKind == "RegistrationCompatibilityUnproven");
    }

    [Fact]
    public void Static_dispatch_ranks_registered_candidate_before_fanout_cap()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new("service", "Method", "Server.IStatusService.Get()", "server", "server", "commit", "Services/IStatusService.cs", 10, 10)
        };
        var relationships = new List<StaticDispatchRelationshipEdge>();
        for (var index = 0; index < 11; index++)
        {
            var nodeId = $"implementation-{index}";
            var type = $"Server.StatusService{index}";
            nodes[nodeId] = new(nodeId, "Method", $"{type}.Get()", "server", "server", "commit", $"Services/StatusService{index}.cs", 20 + index, 20 + index);
            relationships.Add(new StaticDispatchRelationshipEdge(
                $"relationship-{index}", "implements", "ImplementsInterfaceMember", nodeId, "service",
                EvidenceTiers.Tier1Semantic, [$"fact-{index}"], [$"edge-{index}"], $"Services/StatusService{index}.cs", 20 + index, 20 + index,
                TestTypeSymbolId(type), TestTypeSymbolId("Server.IStatusService"),
                $"csharp method test {type}.Get()", "csharp method test Server.IStatusService.Get()", "test/1.0"));
        }

        var registration = new StaticDispatchRegistrationFact(
            "registration-9", "server", "server", "Server.IStatusService", "Server.StatusService9",
            TestTypeSymbolId("Server.IStatusService"), TestTypeSymbolId("Server.StatusService9"), "AddScoped",
            StaticDispatchRegistrationShapes.ClosedTypePair, EvidenceTiers.Tier1Semantic,
            RuleIds.CSharpSemanticRuntimeEvidence, "Startup/CompositionRoot.cs", 40, 40, "commit", "test/1.0");

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: [registration]);

        Assert.Equal(10, result.Edges.Count);
        Assert.Contains(result.Edges, edge => edge.CandidateSymbolId == "implementation-9"
            && edge.RegistrationContext == "registration-context-candidate");
        Assert.DoesNotContain(result.Gaps, gap => gap.GapKind == "RegistrationCompatibilityUnproven");
        Assert.Contains(result.Gaps, gap => gap.GapKind == "DispatchCandidateFanOut");
    }

    [Fact]
    public void Static_dispatch_registration_context_is_deterministic_and_preserves_unsupported_shapes_as_gaps()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new("service", "Method", "Server.IOrderService.Get(System.Int32)", "server", "server", "commit", "Services/IOrderService.cs", 10, 10),
            ["implementation"] = new("implementation", "Method", "Server.OrderService.Get(System.Int32)", "server", "server", "commit", "Services/OrderService.cs", 20, 20)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "relationship", "implements", "ImplementsInterfaceMember", "implementation", "service",
                EvidenceTiers.Tier1Semantic, ["relationship-fact"], ["relationship-edge"], "Services/OrderService.cs", 20, 20,
                TestTypeSymbolId("Server.OrderService"), TestTypeSymbolId("Server.IOrderService"),
                "csharp method test Server.OrderService.Get(System.Int32)",
                "csharp method test Server.IOrderService.Get(System.Int32)",
                "test/1.0")
        };
        var registrations = new[]
        {
            Registration("registration-b", "Server.IOrderService", "Server.OrderService", StaticDispatchRegistrationShapes.ClosedTypePair),
            Registration("registration-a", "Server.IOrderService", "Server.OrderService", StaticDispatchRegistrationShapes.ClosedTypePair),
            Registration("registration-keyed", "Server.IOrderService", "Server.OrderService", StaticDispatchRegistrationShapes.Unsupported),
            Registration("registration-open", "Server.IOrderService", "Server.OrderService<>", StaticDispatchRegistrationShapes.OpenGeneric),
            Registration("registration-syntax", "Server.IOrderService", "Server.OrderService", StaticDispatchRegistrationShapes.ObservationOnly, EvidenceTiers.Tier3SyntaxOrTextual),
            new StaticDispatchRegistrationFact(
                "registration-other-assembly", "server", "server", "Server.IOrderService", "Server.OrderService",
                TestTypeSymbolId("Server.IOrderService"), "csharp type other-assembly Server.OrderService", "AddScoped",
                StaticDispatchRegistrationShapes.ClosedTypePair, EvidenceTiers.Tier1Semantic,
                RuleIds.CSharpSemanticRuntimeEvidence, "Startup/CompositionRoot.cs", 31, 31, "commit", "test/1.0")
        };

        var first = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: registrations.Reverse());
        var second = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: registrations);

        var firstCandidate = Assert.Single(first.Edges);
        var secondCandidate = Assert.Single(second.Edges);
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, firstCandidate.State);
        Assert.Equal("registration-context-candidate", firstCandidate.RegistrationContext);
        Assert.Equal(["registration-a", "registration-b"], firstCandidate.SupportingRegistrationFactIds);
        Assert.Equal(firstCandidate.CandidateId, secondCandidate.CandidateId);
        Assert.Contains(first.Gaps, gap => gap.GapKind == "UnsupportedRegistrationShape" && gap.SupportingFactIds.Contains("registration-keyed"));
        Assert.Contains(first.Gaps, gap => gap.GapKind == "GenericCandidateNeedsReview" && gap.SupportingFactIds.Contains("registration-open"));
        Assert.Contains(first.Gaps, gap => gap.GapKind == "RegistrationCompatibilityUnproven" && gap.SupportingFactIds.Contains("registration-syntax"));
        Assert.Contains(first.Gaps, gap => gap.GapKind == "RegistrationCompatibilityUnproven" && gap.SupportingFactIds.Contains("registration-other-assembly"));
        Assert.Equal(
            first.Gaps.Select(gap => gap.GapId).ToArray(),
            second.Gaps.Select(gap => gap.GapId).ToArray());

        static StaticDispatchRegistrationFact Registration(
            string factId,
            string serviceType,
            string implementationType,
            string shape,
            string evidenceTier = EvidenceTiers.Tier1Semantic)
        {
            return new StaticDispatchRegistrationFact(
                factId, "server", "server", serviceType, implementationType,
                TestTypeSymbolId(serviceType), TestTypeSymbolId(implementationType), "AddScoped", shape,
                evidenceTier, RuleIds.CSharpSemanticRuntimeEvidence, "Startup/CompositionRoot.cs", 30, 30, "commit", "test/1.0");
        }
    }

    [Fact]
    public void Static_dispatch_emits_member_unavailable_for_type_only_relationship()
    {
        var interfaceTypeId = TestTypeSymbolId("Server.IOrderService");
        var implementationTypeId = TestTypeSymbolId("Server.OrderService");
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service-method"] = new(
                "service-method", "Method", "Server.IOrderService.Get(System.Int32)",
                "server", "server", "commit", "Controllers/OrdersController.cs", 14, 14),
            ["service-type"] = new(
                "service-type", "Type", "Server.IOrderService",
                "server", "server", "commit", "Services/IOrderService.cs", 4, 4),
            ["implementation-type"] = new(
                "implementation-type", "Type", "Server.OrderService",
                "server", "server", "commit", "Services/OrderService.cs", 6, 6)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "type-relationship", "implements", "ImplementsInterface",
                "implementation-type", "service-type", EvidenceTiers.Tier1Semantic,
                ["type-fact"], ["type-edge"], "Services/OrderService.cs", 6, 6,
                SourceSymbolId: implementationTypeId, TargetSymbolId: interfaceTypeId,
                ExtractorVersion: "test/1.0")
        };
        var calls = new[]
        {
            new StaticDispatchCallTarget(
                "call-fact", "server", "server", "service-method",
                "Server.IOrderService.Get(System.Int32)",
                "csharp method test Server.IOrderService.Get(System.Int32)", interfaceTypeId,
                EvidenceTiers.Tier1Semantic, "Controllers/OrdersController.cs", 14, 14,
                "commit", "test/1.0")
        };
        var sources = new[]
        {
            new StaticDispatchSourceContext(
                "server", "server", "csharp", "Level1SemanticAnalysis", "Succeeded", "commit", "test/1.0")
        };

        var first = StaticDispatchCandidateBuilder.Build(nodes, relationships, callTargets: calls, sourceContexts: sources);
        var second = StaticDispatchCandidateBuilder.Build(nodes, relationships.Reverse(), callTargets: calls.Reverse(), sourceContexts: sources);

        Assert.Empty(first.Edges);
        var gap = Assert.Single(first.Gaps, item => item.GapKind == "MemberCandidateUnavailable");
        Assert.Equal(StaticDispatchCandidateBuilder.GapRuleId, gap.RuleId);
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        Assert.Equal(["call-fact", "type-fact"], gap.SupportingFactIds);
        Assert.Equal(first.Gaps.Select(item => item.GapId), second.Gaps.Select(item => item.GapId));
    }

    [Fact]
    public void Static_dispatch_fails_closed_when_type_identity_is_unverified()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service-method"] = new(
                "service-method", "Method", "Server.IOrderService.Get(System.Int32)",
                "server", "server", "commit", "Controllers/OrdersController.cs", 14, 14),
            ["service-type"] = new(
                "service-type", "Type", "Server.IOrderService",
                "server", "server", "commit", "Services/IOrderService.cs", 4, 4),
            ["implementation-type"] = new(
                "implementation-type", "Type", "Server.OrderService",
                "server", "server", "commit", "Services/OrderService.cs", 6, 6)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "type-relationship", "implements", "ImplementsInterface",
                "implementation-type", "service-type", EvidenceTiers.Tier1Semantic,
                ["type-fact"], ["type-edge"], "Services/OrderService.cs", 6, 6,
                ExtractorVersion: "test/1.0")
        };
        var calls = new[]
        {
            new StaticDispatchCallTarget(
                "call-fact", "server", "server", "service-method",
                "Server.IOrderService.Get(System.Int32)", null, null,
                EvidenceTiers.Tier1Semantic, "Controllers/OrdersController.cs", 14, 14,
                "commit", "test/1.0")
        };

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, callTargets: calls);

        Assert.Empty(result.Edges);
        Assert.Single(result.Gaps, gap => gap.GapKind == "DispatchCandidateIdentityUnverified"
            && gap.SupportingFactIds.SequenceEqual(["call-fact", "type-fact"]));
        Assert.DoesNotContain(result.Gaps, gap => gap.GapKind == "MemberCandidateUnavailable");
    }

    [Fact]
    public void Static_dispatch_rejects_member_relationships_without_canonical_identity()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new(
                "service", "Method", "Server.IOrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/IOrderService.cs", 10, 10),
            ["implementation"] = new(
                "implementation", "Method", "Server.OrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/OrderService.cs", 20, 20)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "member-relationship", "implements", "ImplementsInterfaceMember",
                "implementation", "service", EvidenceTiers.Tier1Semantic,
                ["member-fact"], ["member-edge"], "Services/OrderService.cs", 20, 20,
                SourceContainingSymbolId: TestTypeSymbolId("Server.OrderService"),
                TargetContainingSymbolId: TestTypeSymbolId("Server.IOrderService"),
                ExtractorVersion: "test/1.0")
        };

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships);

        Assert.Empty(result.Edges);
        var gap = Assert.Single(result.Gaps, item => item.GapKind == "DispatchCandidateIdentityUnverified");
        Assert.Equal("member-relationship-identity-unverified", gap.Reason);
        Assert.Equal(["member-fact"], gap.SupportingFactIds);
        Assert.Equal("Services/OrderService.cs", gap.FilePath);
        Assert.Equal(20, gap.StartLine);
        Assert.Equal(20, gap.EndLine);
    }

    [Fact]
    public void Static_dispatch_withholds_member_candidates_and_groups_unverified_calls_with_registration_provenance()
    {
        var serviceTypeId = TestTypeSymbolId("Server.IOrderService");
        var implementationTypeId = TestTypeSymbolId("Server.OrderService");
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new(
                "service", "Method", "Server.IOrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/IOrderService.cs", 10, 10),
            ["implementation"] = new(
                "implementation", "Method", "Server.OrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/OrderService.cs", 20, 20)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "member-relationship", "implements", "ImplementsInterfaceMember",
                "implementation", "service", EvidenceTiers.Tier1Semantic,
                ["member-fact"], ["member-edge"], "Services/OrderService.cs", 20, 20,
                implementationTypeId, serviceTypeId,
                "csharp method test Server.OrderService.Get(System.Int32)",
                "csharp method test Server.IOrderService.Get(System.Int32)",
                "test/1.0")
        };
        var calls = Enumerable.Range(0, 12)
            .Select(index => new StaticDispatchCallTarget(
                $"call-{index:D2}", "server", "server", "service",
                "Server.IOrderService.Get(System.Int32)", null, null,
                EvidenceTiers.Tier1Semantic, "Controllers/OrdersController.cs", 14 + index, 14 + index,
                "commit", "test/1.0"))
            .ToArray();
        var registrations = Enumerable.Range(0, 12)
            .Select(index => new StaticDispatchRegistrationFact(
                $"registration-{index:D2}", "server", "server", "Server.IOrderService", "Server.OrderService",
                serviceTypeId, implementationTypeId, "AddScoped", StaticDispatchRegistrationShapes.ClosedTypePair,
                EvidenceTiers.Tier1Semantic, RuleIds.CSharpSemanticRuntimeEvidence,
                "Startup/CompositionRoot.cs", 30 + index, 30 + index, "commit", "test/1.0"))
            .ToArray();

        var result = StaticDispatchCandidateBuilder.Build(
            nodes,
            relationships,
            registrations: registrations,
            callTargets: calls);

        Assert.Empty(result.Edges);
        var gap = Assert.Single(result.Gaps, item => item.GapKind == "DispatchCandidateIdentityUnverified");
        Assert.Equal("call-target-identity-unverified", gap.Reason);
        Assert.Equal(21, gap.SupportingFactIds.Count);
        Assert.Contains("member-fact", gap.SupportingFactIds);
        Assert.Contains("registration-00", gap.SupportingFactIds);
        Assert.Equal(10, gap.SupportingFactIds.Count(id => id.StartsWith("call-", StringComparison.Ordinal)));
        Assert.Equal(10, gap.SupportingFactIds.Count(id => id.StartsWith("registration-", StringComparison.Ordinal)));
        Assert.Equal(12, gap.GroupedEvidenceCount);
        Assert.Equal(10, gap.SupportingFactLimit);
        Assert.Equal(12, gap.CallEvidenceCount);
        Assert.Equal(1, gap.RelationshipEvidenceCount);
        Assert.Equal(12, gap.RegistrationEvidenceCount);
        Assert.Null(gap.CandidateCount);
        Assert.Null(gap.CandidateLimit);
        Assert.Equal("Controllers/OrdersController.cs", gap.FilePath);
        Assert.Equal(14, gap.StartLine);
        Assert.Equal(14, gap.EndLine);
        Assert.DoesNotContain(result.Gaps, item => item.GapKind == "DispatchCandidateFanOut");
    }

    [Fact]
    public void Static_dispatch_retains_truthful_fanout_metadata_when_unverified_calls_withhold_candidates()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new(
                "service", "Method", "Server.IOrderService.Get()",
                "server", "server", "commit", "Services/IOrderService.cs", 10, 10)
        };
        var relationships = new List<StaticDispatchRelationshipEdge>();
        for (var index = 0; index < 11; index++)
        {
            var nodeId = $"implementation-{index:D2}";
            nodes[nodeId] = new(
                nodeId, "Method", $"Server.OrderService{index}.Get()",
                "server", "server", "commit", $"Services/OrderService{index}.cs", 20 + index, 20 + index);
            relationships.Add(new StaticDispatchRelationshipEdge(
                $"relationship-{index:D2}", "implements", "ImplementsInterfaceMember",
                nodeId, "service", EvidenceTiers.Tier1Semantic,
                [$"member-fact-{index:D2}"], [$"member-edge-{index:D2}"],
                $"Services/OrderService{index}.cs", 20 + index, 20 + index,
                TestTypeSymbolId($"Server.OrderService{index}"), TestTypeSymbolId("Server.IOrderService"),
                $"csharp method test Server.OrderService{index}.Get()",
                "csharp method test Server.IOrderService.Get()", "test/1.0"));
        }
        var calls = Enumerable.Range(0, 12)
            .Select(index => new StaticDispatchCallTarget(
                $"call-{index:D2}", "server", "server", "service", "Server.IOrderService.Get()", null, null,
                EvidenceTiers.Tier1Semantic, "Controllers/OrdersController.cs", 14 + index, 14 + index, "commit", "test/1.0"))
            .ToArray();

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, callTargets: calls);

        Assert.Empty(result.Edges);
        var fanout = Assert.Single(result.Gaps, gap => gap.GapKind == "DispatchCandidateFanOut");
        Assert.Equal(11, fanout.CandidateCount);
        Assert.Equal(10, fanout.CandidateLimit);
        Assert.Contains("withheld", fanout.Message, StringComparison.Ordinal);
        Assert.Contains("Server.IOrderService.Get()", fanout.Message, StringComparison.Ordinal);
        Assert.Equal(20, fanout.SupportingFactIds.Count);
        Assert.Contains("call-00", fanout.SupportingFactIds);
        Assert.Equal(12, fanout.GroupedEvidenceCount);
        Assert.Equal(10, fanout.SupportingFactLimit);
        Assert.Equal(12, fanout.CallEvidenceCount);
        Assert.Equal(11, fanout.RelationshipEvidenceCount);
        Assert.Equal(0, fanout.RegistrationEvidenceCount);
    }

    [Fact]
    public void Static_dispatch_downgrades_candidates_when_registration_extractor_identity_is_missing()
    {
        var serviceTypeId = TestTypeSymbolId("Server.IOrderService");
        var implementationTypeId = TestTypeSymbolId("Server.OrderService");
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new(
                "service", "Method", "Server.IOrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/IOrderService.cs", 10, 10),
            ["implementation"] = new(
                "implementation", "Method", "Server.OrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/OrderService.cs", 20, 20)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "member-relationship", "implements", "ImplementsInterfaceMember",
                "implementation", "service", EvidenceTiers.Tier1Semantic,
                ["member-fact"], ["member-edge"], "Services/OrderService.cs", 20, 20,
                implementationTypeId, serviceTypeId,
                "csharp method test Server.OrderService.Get(System.Int32)",
                "csharp method test Server.IOrderService.Get(System.Int32)",
                "test/1.0")
        };
        var registrations = Enumerable.Range(0, 12)
            .Select(index => new StaticDispatchRegistrationFact(
                $"registration-{index:D2}", "server", "server", "Server.IOrderService", "Server.OrderService",
                serviceTypeId, implementationTypeId, "AddScoped", StaticDispatchRegistrationShapes.ClosedTypePair,
                EvidenceTiers.Tier1Semantic, RuleIds.CSharpSemanticRuntimeEvidence,
                "Startup/CompositionRoot.cs", 30 + index, 30 + index, "commit", null))
            .ToArray();

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: registrations);

        var candidate = Assert.Single(result.Edges);
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, candidate.State);
        Assert.Equal(EvidenceTiers.Tier4Unknown, candidate.EvidenceTier);
        Assert.Contains("registration-00", candidate.SupportingFactIds);
        var gap = Assert.Single(result.Gaps, item => item.GapKind == "DispatchCandidateReducedCoverage");
        Assert.Equal("supporting-fact-extractor-identity-unavailable", gap.Reason);
        Assert.Equal(10, gap.SupportingFactIds.Count);
        Assert.Equal(12, gap.GroupedEvidenceCount);
        Assert.Equal(10, gap.SupportingFactLimit);
        Assert.Equal(0, gap.CallEvidenceCount);
        Assert.Equal(0, gap.RelationshipEvidenceCount);
        Assert.Equal(12, gap.RegistrationEvidenceCount);
        Assert.Null(gap.ExtractorVersion);
    }

    [Fact]
    public void Static_dispatch_does_not_downgrade_candidate_for_unrelated_missing_extractor_fact()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new("service", "Method", "Server.IOrderService.Get()", "server", "server", "commit", null, null, null),
            ["implementation"] = new("implementation", "Method", "Server.OrderService.Get()", "server", "server", "commit", null, null, null),
            ["unrelated-source"] = new("unrelated-source", "Type", "Server.Unrelated", "server", "server", "commit", null, null, null),
            ["unrelated-target"] = new("unrelated-target", "Type", "Server.IUnrelated", "server", "server", "commit", null, null, null)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "member", "implements", "ImplementsInterfaceMember", "implementation", "service",
                EvidenceTiers.Tier1Semantic, ["member-fact"], ["member-edge"], null, null, null,
                SourceSymbolId: "implementation-id", TargetSymbolId: "service-id", ExtractorVersion: "test/1.0"),
            new StaticDispatchRelationshipEdge(
                "unrelated", "inherits", "InheritsFrom", "unrelated-source", "unrelated-target",
                EvidenceTiers.Tier1Semantic, ["unrelated-fact"], ["unrelated-edge"], null, null, null,
                SourceSymbolId: "unrelated-source-id", TargetSymbolId: "unrelated-target-id", ExtractorVersion: null)
        };

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships);

        var candidate = Assert.Single(result.Edges);
        Assert.Equal(StaticDispatchCandidateStates.SymbolBackedCandidate, candidate.State);
        Assert.Equal(EvidenceTiers.Tier1Semantic, candidate.EvidenceTier);
        var gap = Assert.Single(result.Gaps, item => item.Reason == "supporting-fact-extractor-identity-unavailable");
        Assert.Equal(["unrelated-fact"], gap.SupportingFactIds);
    }

    [Fact]
    public void Static_dispatch_groups_and_caps_unverified_member_relationships_per_source()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal);
        var relationships = new List<StaticDispatchRelationshipEdge>();
        for (var index = 0; index < 12; index++)
        {
            var sourceId = $"implementation-{index:D2}";
            var targetId = $"service-{index:D2}";
            nodes[sourceId] = new(sourceId, "Method", $"Server.Service{index}.Get()", "server", "server", "commit", null, null, null);
            nodes[targetId] = new(targetId, "Method", $"Server.IService{index}.Get()", "server", "server", "commit", null, null, null);
            relationships.Add(new StaticDispatchRelationshipEdge(
                $"relationship-{index:D2}", "implements", "ImplementsInterfaceMember", sourceId, targetId,
                EvidenceTiers.Tier1Semantic, [$"fact-{index:D2}"], [$"edge-{index:D2}"], null, null, null,
                ExtractorVersion: "test/1.0"));
        }

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships);

        var gap = Assert.Single(result.Gaps, item => item.Reason == "member-relationship-identity-unverified");
        Assert.Null(gap.NodeId);
        Assert.Equal(10, gap.SupportingFactIds.Count);
        Assert.Equal(12, gap.GroupedEvidenceCount);
        Assert.Equal(10, gap.SupportingFactLimit);
        Assert.Equal(12, gap.RelationshipEvidenceCount);
    }

    [Fact]
    public void Static_dispatch_downgrades_member_candidates_for_reduced_source_coverage()
    {
        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["service"] = new(
                "service", "Method", "Server.IOrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/IOrderService.cs", 10, 10),
            ["implementation"] = new(
                "implementation", "Method", "Server.OrderService.Get(System.Int32)",
                "server", "server", "commit", "Services/OrderService.cs", 20, 20)
        };
        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "member-relationship", "implements", "ImplementsInterfaceMember",
                "implementation", "service", EvidenceTiers.Tier1Semantic,
                ["member-fact"], ["member-edge"], "Services/OrderService.cs", 20, 20,
                SourceContainingSymbolId: TestTypeSymbolId("Server.OrderService"),
                TargetContainingSymbolId: TestTypeSymbolId("Server.IOrderService"),
                SourceSymbolId: "csharp method test Server.OrderService.Get(System.Int32)",
                TargetSymbolId: "csharp method test Server.IOrderService.Get(System.Int32)",
                ExtractorVersion: "test/1.0")
        };
        var sources = new[]
        {
            new StaticDispatchSourceContext(
                "server", "server", "csharp", "Level1SyntaxFallback", "Failed", "commit", "test/1.0")
        };

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, sourceContexts: sources);

        var candidate = Assert.Single(result.Edges);
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, candidate.State);
        Assert.Equal(EvidenceTiers.Tier4Unknown, candidate.EvidenceTier);
        Assert.Contains(candidate.Limitations, limitation => limitation.Contains("reduced or unsupported", StringComparison.Ordinal));
        var gap = Assert.Single(result.Gaps, item => item.GapKind == "DispatchCandidateReducedCoverage");
        Assert.Equal("reduced-semantic-coverage", gap.Reason);
        Assert.Equal("commit", gap.CommitSha);
        Assert.Equal("test/1.0", gap.ExtractorVersion);
    }

    [Theory]
    [InlineData("ImplementsInterface")]
    [InlineData("InheritsFrom")]
    public async Task Paths_preserve_type_only_dispatch_context_as_member_unavailable_gap(string relationshipKind)
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var interfaceType = "Server.IOrderService";
        var implementationType = "Server.OrderService";
        var interfaceMethod = $"{interfaceType}.Get(System.Int32)";
        var interfaceTypeId = TestTypeSymbolId(interfaceType);
        var implementationTypeId = TestTypeSymbolId(implementationType);
        var call = FactFactory.Create(
            server,
            FactTypes.CallEdge,
            RuleIds.CSharpSemanticCallGraph,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan("Controllers/OrdersController.cs", 14, 14, null, "test", "test/1.0"),
            sourceSymbol: "Server.OrdersController.Get(System.Int32)",
            targetSymbol: interfaceMethod,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["callKind"] = "method",
                ["targetContainingSymbolId"] = interfaceTypeId,
                ["targetSymbolId"] = "csharp method test Server.IOrderService.Get(System.Int32)"
            });
        var typeRelationship = FactFactory.Create(
            server,
            FactTypes.SymbolRelationship,
            RuleIds.CSharpSemanticSymbolRelationship,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan("Services/OrderService.cs", 6, 6, null, "test", "test/1.0"),
            sourceSymbol: implementationType,
            targetSymbol: interfaceType,
            contractElement: relationshipKind,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["relationshipKind"] = relationshipKind,
                ["sourceSymbolId"] = implementationTypeId,
                ["targetSymbolId"] = interfaceTypeId
            });

        SqliteIndexWriter.Write(serverIndex, server, [call, typeRelationship]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var inventory = await CombinedDependencyPathReporter.BuildGraphInventoryAsync(combinedPath);

        Assert.DoesNotContain(inventory.Edges, edge => edge.EdgeKind is "interface-candidate" or "override-candidate");
        var gap = Assert.Single(inventory.Gaps, item => item.GapKind == "MemberCandidateUnavailable");
        Assert.Equal("combined.dispatch-gap.v1", gap.RuleId);
        Assert.Equal("Controllers/OrdersController.cs", gap.FilePath);
        Assert.Equal(14, gap.StartLine);
        Assert.Equal(14, gap.EndLine);
        Assert.NotNull(gap.CombinedFactId);
        Assert.Equal(2, gap.EffectiveSupportingFactIds.Count);
        Assert.Contains(gap.EffectiveSupportingFactIds, id => id.Contains(call.FactId, StringComparison.Ordinal));
        Assert.Contains(gap.EffectiveSupportingFactIds, id => id.Contains(typeRelationship.FactId, StringComparison.Ordinal));
        Assert.True(
            gap.CombinedFactId.Contains(call.FactId, StringComparison.Ordinal)
            || gap.CombinedFactId.Contains(typeRelationship.FactId, StringComparison.Ordinal));

        var report = await CombinedDependencyReporter.WriteAsync(new CombinedDependencyReportOptions(
            combinedPath,
            Path.Combine(temp.Path, "report")));
        Assert.All(gap.EffectiveSupportingFactIds, id => Assert.Contains(id, report.Report.DispatchCandidates.SupportingFactIds));

        var vault = await VaultExporter.ExportAsync(new VaultExportOptions(
            combinedPath,
            Path.Combine(temp.Path, "vault"),
            Format: "json"));
        var vaultGap = Assert.Single(vault.Graph.Gaps, item =>
            item.Classification == "NeedsReviewPath"
            && item.RuleId == DispatchCandidateEvidenceProjection.VaultGapRuleId);
        Assert.Equal(gap.EffectiveSupportingFactIds, vaultGap.SupportingFactIds);

        var docs = await EvidenceDocsExporter.ExportAsync(new EvidenceDocsExportOptions(
            combinedPath,
            Path.Combine(temp.Path, "docs"),
            Families: "dependency-surface,gap,limitation"));
        var chunk = Assert.Single(docs.Chunks, item => item.Title == "Static dispatch candidate review context");
        var docsGap = Assert.Single(chunk.Gaps, item => item.Reason == "MemberCandidateUnavailable");
        Assert.All(gap.EffectiveSupportingFactIds, id => Assert.Contains(id, docsGap.SupportingIds));
    }

    [Fact]
    public async Task Paths_downgrade_candidate_when_supporting_fact_extractor_identity_is_missing()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var service = "Server.IOrderService.Get(System.Int32)";
        var implementation = "Server.OrderService.Get(System.Int32)";
        var relationship = FactFactory.Create(
            server,
            FactTypes.SymbolRelationship,
            RuleIds.CSharpSemanticSymbolRelationship,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan("Services/OrderService.cs", 20, 20, null, "test", "test/1.0"),
            sourceSymbol: implementation,
            targetSymbol: service,
            contractElement: "ImplementsInterfaceMember",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["relationshipKind"] = "ImplementsInterfaceMember",
                ["sourceContainingSymbolId"] = TestTypeSymbolId("Server.OrderService"),
                ["sourceSymbolId"] = "csharp method test Server.OrderService.Get(System.Int32)",
                ["targetContainingSymbolId"] = TestTypeSymbolId("Server.IOrderService"),
                ["targetSymbolId"] = "csharp method test Server.IOrderService.Get(System.Int32)"
            });

        SqliteIndexWriter.Write(serverIndex, server, [relationship]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));
        await using (var connection = new SqliteConnection($"Data Source={combinedPath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "update combined_facts set extractor_version = null where fact_type = $fact_type;";
            command.Parameters.AddWithValue("$fact_type", FactTypes.SymbolRelationship);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var inventory = await CombinedDependencyPathReporter.BuildGraphInventoryAsync(combinedPath);

        var candidate = Assert.Single(inventory.Edges, edge => edge.EdgeKind == "interface-candidate");
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, candidate.CandidateState);
        Assert.Equal(EvidenceTiers.Tier4Unknown, candidate.EvidenceTier);
        var gap = Assert.Single(inventory.Gaps, item => item.GapKind == "DispatchCandidateReducedCoverage");
        Assert.Equal("supporting-fact-extractor-identity-unavailable", gap.Reason);
        Assert.Null(gap.ExtractorVersion);
    }

    [Fact]
    public async Task Paths_emit_schema_gap_for_combined_index_without_fact_extractor_column()
    {
        using var temp = new TempDirectory();
        var sourceIndex = Path.Combine(temp.Path, "source.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15");
        SqliteIndexWriter.Write(sourceIndex, manifest, []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([sourceIndex], combinedPath, ["server"]));
        await using (var connection = new SqliteConnection($"Data Source={combinedPath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "alter table combined_facts drop column extractor_version;";
            await command.ExecuteNonQueryAsync();
        }

        var inventory = await CombinedDependencyPathReporter.BuildGraphInventoryAsync(combinedPath);

        Assert.DoesNotContain(inventory.Edges, edge => edge.EdgeKind is "interface-candidate" or "override-candidate");
        var gap = Assert.Single(inventory.Gaps, item => item.GapKind == "DispatchCandidateSchemaUnavailable");
        Assert.Equal("combined.dispatch-gap.v1", gap.RuleId);
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        Assert.Equal("fact-extractor-schema-unavailable", gap.Reason);
        Assert.Equal("dispatch-candidate-context", gap.EvidenceScope);
    }

    [Fact]
    public async Task Paths_emit_schema_gap_for_single_index_without_fact_extractor_column()
    {
        using var temp = new TempDirectory();
        var sourceIndex = Path.Combine(temp.Path, "source.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15");
        SqliteIndexWriter.Write(sourceIndex, manifest, []);
        await using (var connection = new SqliteConnection($"Data Source={sourceIndex}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "alter table facts drop column extractor_version;";
            await command.ExecuteNonQueryAsync();
        }

        var report = await CombinedDependencyPathReporter.BuildReportAsync(new CombinedDependencyPathOptions(
            sourceIndex,
            Path.Combine(temp.Path, "paths"),
            FromSymbol: "missing",
            ToSurface: "sql-query"));

        var gap = Assert.Single(report.Gaps, item => item.GapKind == "DispatchCandidateSchemaUnavailable");
        Assert.Equal("combined.dispatch-gap.v1", gap.RuleId);
        Assert.Equal("fact-extractor-schema-unavailable", gap.Reason);
        Assert.Equal("dispatch-candidate-context", gap.EvidenceScope);
    }

    [Fact]
    public async Task Paths_cap_static_interface_dispatch_candidate_fanout_with_gap()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.StatusController.Get(System.Int32)";
        var service = "Server.IStatusService.Status(System.Int32)";
        var repository = "Server.StatusRepository.Query(System.Int32)";
        var facts = new List<CodeFact>
        {
            RouteFact(server, "GET", "/api/status", "/api/status", controller, "Controllers/StatusController.cs", 10),
            CallFact(server, controller, service, "Controllers/StatusController.cs", 14),
            QueryPatternFact(server, repository, "Infrastructure/StatusRepository.cs", 31)
        };
        for (var index = 0; index < 11; index++)
        {
            var implementation = $"Server.StatusService{index}.Status(System.Int32)";
            facts.Add(SymbolRelationshipFact(server, implementation, service, $"Services/StatusService{index}.cs", 18 + index));
            facts.Add(CallFact(server, implementation, repository, $"Services/StatusService{index}.cs", 40 + index));
        }

        SqliteIndexWriter.Write(serverIndex, server, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/status",
                FromSource: "server",
                ToSurface: "sql-query"));

        Assert.Equal(10, result.Report.Paths.Count);
        Assert.All(result.Report.Paths, path =>
        {
            Assert.Equal(CombinedDependencyPathClassifications.NeedsReviewPath, path.Classification);
            Assert.Contains(path.Edges, edge => edge.EdgeKind == "interface-candidate");
        });
        var gap = Assert.Single(result.Report.Gaps, gap => gap.GapKind == "DispatchCandidateFanOut");
        Assert.Equal("combined.dispatch-gap.v1", gap.RuleId);
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        // No declaration is retained for the interface. Its stable call-site
        // witness replaces whichever implementation fact happened to hash first.
        Assert.Equal("Controllers/StatusController.cs", gap.FilePath);
        Assert.Equal(14, gap.StartLine);
        Assert.Equal(14, gap.EndLine);
        Assert.Equal(server.CommitSha, gap.CommitSha);
        Assert.Equal(server.ScannerVersion, gap.ExtractorVersion);
        Assert.Equal("combined-symbol-relationships", gap.EvidenceScope);
    }

    [Fact]
    public async Task Paths_do_not_fan_out_from_concrete_implementation_through_interface_relationship()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var service = "Server.IOrderService.Get(System.Int32)";
        var implementationA = "Server.OrderServiceA.Get(System.Int32)";
        var implementationB = "Server.OrderServiceB.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            SymbolRelationshipFact(server, implementationA, service, "Services/OrderServiceA.cs", 18),
            SymbolRelationshipFact(server, implementationB, service, "Services/OrderServiceB.cs", 28),
            CallFact(server, implementationB, repository, "Services/OrderServiceB.cs", 31),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 40)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromSymbol: implementationA,
                ToSurface: "sql-query")
            {
                InventoryDistinctTerminals = true
            });

        Assert.DoesNotContain(result.Report.Paths, path => path.Edges.Any(edge => edge.EdgeKind == "interface-candidate"));
        Assert.DoesNotContain(result.Report.Paths, path => path.Nodes.Any(node => node.DisplayName == implementationB));
    }

    [Fact]
    public void Paths_dispatch_candidate_rule_ids_are_documented()
    {
        var catalog = File.ReadAllText(Path.Combine(FindRepoRoot(), "rules", "rule-catalog.yml"));
        foreach (var ruleId in new[] { "combined.dispatch-candidate.v1", "combined.dispatch-gap.v1" })
        {
            var start = catalog.IndexOf($"- id: {ruleId}", StringComparison.Ordinal);
            Assert.True(start >= 0, $"Missing rule catalog entry for {ruleId}.");
            var block = catalog[start..Math.Min(catalog.Length, start + 900)];
            Assert.Contains("limitations:", block);
            Assert.Contains("evidenceTier:", block);
        }

        var gapStart = catalog.IndexOf("- id: combined.dispatch-gap.v1", StringComparison.Ordinal);
        Assert.True(gapStart >= 0, "Missing rule catalog entry for combined.dispatch-gap.v1.");
        var gapBlock = catalog[gapStart..Math.Min(catalog.Length, gapStart + 900)];
        Assert.Contains("DispatchCandidateFanOut gap", gapBlock);
        Assert.Contains("DispatchCandidateTruncatedByLimit gap", gapBlock);
    }

    [Fact]
    public async Task Paths_build_report_does_not_write_outputs()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "paths-build-only");
        var server = Manifest("server", "tracemap-milestone15");

        SqliteIndexWriter.Write(serverIndex, server, []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var report = await CombinedDependencyPathReporter.BuildReportAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                outDir,
                FromSource: "server",
                ToSurface: "sql-query"));

        Assert.Empty(report.Paths);
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public async Task Paths_project_legacy_data_descriptor_nodes_and_exclude_analysis_gaps()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "paths");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var repository = "Server.OrderRepository.Read(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, repository, "Controllers/OrdersController.cs", 14),
            LegacyDataEntityFact(server, repository, "CustomerLedger", "Models/Store.dbml", 21),
            LegacyDataGapFact(server, "Models/Store.dbml", 30)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                outDir,
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "legacy-data"));

        var path = Assert.Single(result.Report.Paths);
        var terminal = path.Nodes.Last();
        Assert.Equal("legacy-data", terminal.SurfaceKind);
        Assert.Equal("data-model", terminal.SurfaceSubtype);
        Assert.StartsWith("entity:hash:", terminal.DisplayName, StringComparison.Ordinal);
        Assert.Equal("dbml", terminal.OperationName);
        Assert.Equal("dbml", terminal.SourceKind);
        Assert.Equal("ldm:path-model-key", terminal.ShapeHash);
        Assert.DoesNotContain("CustomerLedger", terminal.DisplayName, StringComparison.Ordinal);
        Assert.DoesNotContain(path.Nodes, node => node.CombinedFactId is not null && node.RuleId == RuleIds.LegacyDataDbml && node.NodeKind == FactTypes.AnalysisGap);

        var markdown = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.md"));
        var json = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.json"));
        Assert.Contains("legacy-data", markdown);
        Assert.Contains("\"surfaceSubtype\": \"data-model\"", json);
        Assert.DoesNotContain("CustomerLedger", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("CustomerLedger", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paths_link_legacy_data_descriptor_target_symbols_without_displaying_descriptor_names()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "paths");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.Int32)";
        var generatedModel = "Server.LegacyModels.ModelType";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, generatedModel, "Controllers/OrdersController.cs", 14),
            LegacyDataEntityFact(server, null, "CustomerLedger", "Models/Store.dbml", 21, generatedModel)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                outDir,
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "server",
                ToSurface: "legacy-data"));

        var path = Assert.Single(result.Report.Paths);
        var terminal = path.Nodes.Last();
        Assert.Equal("legacy-data", terminal.SurfaceKind);
        Assert.Null(terminal.SymbolId);
        Assert.StartsWith("entity:hash:", terminal.DisplayName, StringComparison.Ordinal);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "surface-evidence");
        Assert.DoesNotContain("CustomerLedger", terminal.DisplayName, StringComparison.Ordinal);

        var markdown = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.md"));
        var json = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.json"));
        Assert.DoesNotContain("CustomerLedger", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("CustomerLedger", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Legacy_paths_report_labels_missing_winforms_precision_as_availability_gap_for_older_indexes()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "old.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "legacy-paths");
        var manifest = Manifest("legacy", "tracemap-before-winforms");

        SqliteIndexWriter.Write(index, manifest, []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["legacy"]));

        var report = await CombinedDependencyPathReporter.BuildReportAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                outDir,
                View: LegacyFlowReportConstants.View));

        Assert.Empty(report.Paths);
        Assert.Contains(report.Gaps, gap =>
            gap.GapKind == "NoRootsFound"
            && gap.Message.Contains("WinForms", StringComparison.Ordinal)
            && gap.RuleId == RuleIds.LegacyFlowInputAvailability);
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public async Task Paths_adds_deterministic_value_origin_notes_without_replacing_canonical_classification()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var outDir = Path.Combine(temp.Path, "paths");
        var manifest = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Get(System.String)";
        var service = "Server.OrderService.Query(System.String)";
        var sourceParameter = $"{controller}:System.String request";
        var targetParameter = $"{service}:System.String id";

        SqliteIndexWriter.Write(index, manifest, [
            ArgumentPassedFact(manifest, controller, service, "System.String request", "id", "System.String", "Controllers/OrdersController.cs", 12),
            QueryPatternFact(manifest, targetParameter, "Infrastructure/OrderService.cs", 24)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(new CombinedDependencyPathOptions(
            combinedPath,
            outDir,
            FromSymbol: sourceParameter,
            ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths);
        Assert.Equal(CombinedDependencyPathClassifications.ProbableStaticPath, path.Classification);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "parameter-forward");
        Assert.Contains(path.Notes, note => note.Code == "ValueOriginClassification" && note.Message.Contains("ProbableStaticValuePath", StringComparison.Ordinal));
        Assert.Contains(path.Notes, note => note.Code == "ParameterForwardingBoundary");

        var markdown = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.md"));
        var json = await File.ReadAllTextAsync(Path.Combine(outDir, "paths-report.json"));
        Assert.Contains("ValueOriginClassification", markdown);
        Assert.Contains("ProbableStaticValuePath", markdown);
        Assert.Contains("\"notes\"", json);
        Assert.Contains("ProbableStaticValuePath", json);

        var secondOutDir = Path.Combine(temp.Path, "paths-second");
        await CombinedDependencyPathReporter.WriteAsync(new CombinedDependencyPathOptions(
            combinedPath,
            secondOutDir,
            FromSymbol: sourceParameter,
            ToSurface: "sql-query"));
        Assert.Equal(markdown, await File.ReadAllTextAsync(Path.Combine(secondOutDir, "paths-report.md")));
        Assert.Equal(json, await File.ReadAllTextAsync(Path.Combine(secondOutDir, "paths-report.json")));
    }

    [Fact]
    public void Value_origin_classification_preserves_unknown_analysis_gap()
    {
        var method = typeof(CombinedDependencyPathReporter).GetMethod(
            "ClassifyValueOrigin",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        var edges = new CombinedPathEdge[]
        {
            new CombinedPathEdge(
                "edge-endpoint",
                "endpoint-match",
                "client",
                "server",
                CombinedEndpointClassifications.UnknownAnalysisGap,
                "combined.paths.endpoint-match.v1",
                EvidenceTiers.Tier4Unknown,
                ["fact-client"],
                [],
                "src/client.ts",
                10,
                10),
            new CombinedPathEdge(
                "edge-value",
                "parameter-forward",
                "server",
                "service",
                "EvidenceEdge",
                RuleIds.CSharpSemanticParameterForwarding,
                EvidenceTiers.Tier1Semantic,
                ["fact-flow"],
                ["edge-flow"],
                "Controllers/OrdersController.cs",
                12,
                12)
        };
        var classification = method.Invoke(null, [edges]);

        Assert.Equal(CombinedValueOriginClassifications.UnknownAnalysisGap, classification);
    }

    [Fact]
    public async Task Paths_from_endpoint_matches_multi_method_route_without_stored_path_key()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.OrdersController.Upsert(System.Int32)";
        var repository = "Server.OrderRepository.Save(System.Int32)";

        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFactWithoutPathKey(server, "GET,POST", "/api/orders/{id:int}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, repository, "Controllers/OrdersController.cs", 14),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/orders/{id}",
                ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths);
        Assert.Equal("GET,POST", path.Nodes.First().HttpMethod);
        Assert.Equal("/api/orders/{}", path.Nodes.First().NormalizedPathKey);
        Assert.Equal("sql-query", path.Nodes.Last().SurfaceKind);
    }

    [Fact]
    public async Task Paths_from_client_symbol_can_traverse_http_fact_to_server_surface()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15");
        var clientMethod = "Client.OrderService.loadOrder(System.Int32)";
        var controller = "Server.OrdersController.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/api/orders/{id}", "/api/orders/{}", "src/orders.ts", 5, clientMethod)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, repository, "Controllers/OrdersController.cs", 14),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client", "server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromSymbol: clientMethod,
                ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths, candidate => candidate.Edges.Any(edge => edge.EdgeKind == "endpoint-match"));
        Assert.Equal(clientMethod, path.Nodes.First().SymbolId);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "fact-attached-to-symbol" && edge.FromNodeId == path.Nodes.First().NodeId);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "endpoint-match");
        Assert.Equal("sql-query", path.Nodes.Last().SurfaceKind);
    }

    [Fact]
    public async Task Paths_from_endpoint_and_symbol_narrows_duplicate_endpoint_facts()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15");
        var clientMethodA = "Client.OrderService.loadOrderA(System.Int32)";
        var clientMethodB = "Client.OrderService.loadOrderB(System.Int32)";
        var controller = "Server.OrdersController.Get(System.Int32)";
        var repository = "Server.OrderRepository.Query(System.Int32)";

        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/api/orders/{id}", "/api/orders/{}", "src/orders.ts", 5, clientMethodA),
            HttpClientFact(client, "GET", "/api/orders/{id}", "/api/orders/{}", "src/orders.ts", 7, clientMethodB)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            CallFact(server, controller, repository, "Controllers/OrdersController.cs", 14),
            QueryPatternFact(server, repository, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client", "server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/orders/{}",
                FromSymbol: clientMethodB,
                ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths, candidate => candidate.Edges.Any(edge => edge.EdgeKind == "endpoint-match"));
        Assert.Equal("client", path.Nodes.First().SourceLabel);
        Assert.Equal(7, path.Nodes.First().StartLine);
        Assert.DoesNotContain(result.Report.Paths, candidate => candidate.Nodes.First().StartLine == 5);
    }

    [Fact]
    public async Task Paths_without_surface_filter_does_not_stop_at_endpoint_surfaces()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.HealthController.Get()";

        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/health", "/health", "src/health.ts", 3)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/health", "/health", controller, "HealthController.cs", 6)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client", "server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /health"));

        Assert.Empty(result.Report.Paths);
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "SelectorNoMatch");
    }

    [Fact]
    public async Task Paths_reconciles_source_local_symbols_to_connect_scanned_route_call_and_query_shapes()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "global::EndpointServerSample.Controllers.RunnerController.GetById(string runnerId)";
        var syntaxController = "EndpointServerSample.Controllers.RunnerController.GetById";
        var repository = "global::EndpointServerSample.Services.RunnerRepository.Query(string runnerId)";

        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/api/admin/runner/get-by-id/{runnerId}", "/api/admin/runner/get-by-id/{}", "src/runner.ts", 5)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/admin/runner/get-by-id/{runnerId:guid}", "/api/admin/runner/get-by-id/{}", syntaxController, "Controllers/RunnerController.cs", 10),
            CallFact(server, controller, repository, "Controllers/RunnerController.cs", 14),
            QueryPatternFact(server, "Query", "Services/RunnerRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client", "server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/admin/runner/get-by-id/{}",
                ToSurface: "sql-query"));

        var path = Assert.Single(result.Report.Paths, candidate => candidate.Edges.Any(edge => edge.EdgeKind == "endpoint-match"));
        Assert.Equal("sql-query", path.Nodes.Last().SurfaceKind);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "endpoint-match");
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "calls");
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "symbol-reconciliation" && edge.RuleId == "combined.paths.symbol-reconciliation.v1");
        Assert.Equal("NeedsReviewPath", path.Classification);
    }

    [Fact]
    public async Task Paths_does_not_reconcile_distinct_overload_signatures()
    {
        using var temp = new TempDirectory();
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.RunnerController.Get()";
        var queryByNumber = "Server.RunnerRepository.Query(int runnerNumber)";
        var queryById = "Server.RunnerRepository.Query(string runnerId)";

        SqliteIndexWriter.Write(serverIndex, server, [
            CallFact(server, controller, queryByNumber, "Controllers/RunnerController.cs", 14),
            QueryPatternFact(server, queryById, "Infrastructure/RunnerRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([serverIndex], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromSymbol: queryByNumber,
                ToSurface: "sql-query"));

        Assert.Empty(result.Report.Paths);
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "NoPathFound");
    }

    [Fact]
    public async Task Paths_supports_package_config_surface_and_symbol_selector()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15");
        var startup = "Server.Startup.Configure()";
        SqliteIndexWriter.Write(index, manifest, [
            ConfigFact(manifest, startup, "appsettings.json", 4),
            PackageFact(manifest, startup, "Server.csproj", 7)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths.json"),
                Format: "json",
                FromSymbol: startup,
                ToSurface: "package-config",
                SurfaceName: "ConnectionStrings:Default"));

        var path = Assert.Single(result.Report.Paths);
        Assert.Equal(startup, path.Nodes.First().SymbolId);
        Assert.Equal("package-config", path.Nodes.Last().SurfaceKind);
        Assert.Equal("ConnectionStrings:Default", path.Nodes.Last().ConfigKey);
        Assert.Null(result.MarkdownPath);
        Assert.True(File.Exists(result.JsonPath));
    }

    [Fact]
    public async Task Paths_treats_database_column_mapping_as_persistence_not_query_execution()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15");
        var model = "Server.Models.Order";
        SqliteIndexWriter.Write(index, manifest, [
            MethodFact(manifest, model, "Models/Order.cs", 3),
            DatabaseColumnMappingFact(manifest, model, "Models/Order.cs", 7)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["server"]));

        var queryResult = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "query-paths"),
                FromSymbol: model,
                ToSurface: "sql-query"));

        Assert.Empty(queryResult.Report.Paths);

        var persistenceResult = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "persistence-paths"),
                FromSymbol: model,
                ToSurface: "sql-persistence"));

        var path = Assert.Single(persistenceResult.Report.Paths);
        Assert.Equal("sql-persistence", path.Nodes.Last().SurfaceKind);
        Assert.Equal("SqlPersistenceSurface", path.Nodes.Last().NodeKind);
        Assert.Contains(path.Edges, edge => edge.EdgeKind == "surface-evidence");
    }

    [Fact]
    public async Task Paths_reports_selector_no_match_and_rejects_edge_kind_surface()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15");
        SqliteIndexWriter.Write(index, manifest, []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromSymbol: "Missing.Symbol",
                ToSurface: "sql-query"));

        Assert.Empty(result.Report.Paths);
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "SelectorNoMatch");
        Assert.All(result.Report.Gaps, gap =>
        {
            Assert.False(string.IsNullOrWhiteSpace(gap.RuleId));
            Assert.False(string.IsNullOrWhiteSpace(gap.EvidenceTier));
        });

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "bad"),
                ToSurface: "calls")));
        Assert.Contains("edge kind", ex.Message);
    }

    [Fact]
    public async Task Paths_reports_unknown_gap_for_no_path_with_reduced_contributing_source()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15", analysisLevel: "Level1SemanticAnalysisReduced", buildStatus: "FailedOrPartial");
        var method = "Server.Orphan.Run()";
        SqliteIndexWriter.Write(index, manifest, [
            MethodFact(manifest, method, "Orphan.cs", 4),
            QueryPatternFact(manifest, null, "Infrastructure/UnlinkedRepository.cs", 12)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromSymbol: method,
                ToSurface: "sql-query"));

        Assert.Empty(result.Report.Paths);
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "UnknownAnalysisGap" && gap.Classification == "UnknownAnalysisGap");
    }

    [Fact]
    public async Task Paths_reports_unknown_gap_when_reachable_server_has_reduced_coverage()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15", analysisLevel: "Level1SemanticAnalysisReduced", buildStatus: "FailedOrPartial");
        var controller = "Server.OrdersController.Get(System.Int32)";
        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/api/orders/{id}", "/api/orders/{}", "src/orders.ts", 5)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/api/orders/{id}", "/api/orders/{}", controller, "Controllers/OrdersController.cs", 10),
            QueryPatternFact(server, null, "Infrastructure/UnlinkedRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client", "server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromEndpoint: "GET /api/orders/{}",
                FromSource: "client",
                ToSurface: "sql-query"));

        Assert.Empty(result.Report.Paths);
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "UnknownAnalysisGap" && gap.SourceLabel == "server");
    }

    [Fact]
    public async Task Paths_does_not_treat_surface_target_symbol_as_code_symbol()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15");
        SqliteIndexWriter.Write(index, manifest, [
            QueryPatternFact(manifest, null, "Infrastructure/OrderRepository.cs", 31)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromSymbol: "orders",
                ToSurface: "sql-query"));

        Assert.Empty(result.Report.Paths);
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "SelectorNoMatch");
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "UnlinkedSurface");
    }

    [Fact]
    public async Task Paths_cli_writes_summary_and_parses_escaped_source_pair()
    {
        using var temp = new TempDirectory();
        var clientIndex = Path.Combine(temp.Path, "client.sqlite");
        var serverIndex = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var client = Manifest("client", "tracemap-typescript/0.1.0");
        var server = Manifest("server", "tracemap-milestone15");
        var controller = "Server.HealthController.Get()";
        SqliteIndexWriter.Write(clientIndex, client, [
            HttpClientFact(client, "GET", "/health", "/health", "src/health.ts", 3)
        ]);
        SqliteIndexWriter.Write(serverIndex, server, [
            RouteFact(server, "GET", "/health", "/health", controller, "HealthController.cs", 6),
            ConfigFact(server, controller, "appsettings.json", 2)
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([clientIndex, serverIndex], combinedPath, ["client:v1", "server:v1"]));

        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await TraceMapCommand.RunAsync(
            [
                "paths",
                "--index", combinedPath,
                "--out", Path.Combine(temp.Path, "paths"),
                "--source-pair", " client\\:v1 : server\\:v1 ",
                "--to-surface", "package-config"
            ],
            output,
            error);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, error.ToString());
        Assert.Contains("TraceMap paths completed:", output.ToString());
        Assert.Contains("Graph nodes:", output.ToString());
        Assert.True(File.Exists(Path.Combine(temp.Path, "paths", "paths-report.md")));
    }

    [Fact]
    public async Task Paths_preserves_selector_truncation_when_search_is_not_truncated()
    {
        using var temp = new TempDirectory();
        var index = Path.Combine(temp.Path, "server.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var manifest = Manifest("server", "tracemap-milestone15");
        var facts = Enumerable.Range(0, 260)
            .Select(index => PackageFact(manifest, $"Server.Startup.Configure{index}()", "Server.csproj", index + 1))
            .ToArray();
        SqliteIndexWriter.Write(index, manifest, facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index], combinedPath, ["server"]));

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                combinedPath,
                Path.Combine(temp.Path, "paths"),
                FromSource: "server",
                ToSurface: "package-config"));

        Assert.True(result.Report.Summary.Truncated);
        Assert.Contains(result.Report.Gaps, gap => gap.GapKind == "TruncatedByLimit" && gap.Reason == "selector-candidates");
    }

    private static ScanManifest Manifest(
        string repo,
        string scannerVersion,
        string analysisLevel = "Level1SemanticAnalysis",
        string buildStatus = "Succeeded")
    {
        return new ScanManifest(
            $"scan-{repo}",
            repo,
            null,
            "main",
            "abc123",
            scannerVersion,
            DateTimeOffset.Parse("2026-01-01T00:00:00Z"),
            analysisLevel,
            buildStatus,
            [],
            [],
            [],
            [],
            ".",
            FactFactory.Hash(repo, 32),
            FactFactory.Hash("git-root", 32));
    }

    private static CodeFact HttpClientFact(ScanManifest manifest, string method, string template, string key, string file, int line, string? sourceSymbol = null)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.HttpCallDetected,
            RuleIds.HttpClientInvocation,
            EvidenceTiers.Tier2Structural,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: sourceSymbol,
            targetSymbol: $"{method} {template}",
            contractElement: method,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["httpMethod"] = method,
                ["methodName"] = method,
                ["normalizedPathTemplate"] = template,
                ["normalizedPathKey"] = key,
                ["urlKind"] = "template",
                ["clientFramework"] = "test"
            });
    }

    private static CodeFact RouteFactWithoutPathKey(ScanManifest manifest, string method, string template, string methodSymbol, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.HttpRouteBinding,
            RuleIds.CSharpSyntaxAspNetRoute,
            EvidenceTiers.Tier3SyntaxOrTextual,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: methodSymbol,
            targetSymbol: methodSymbol,
            contractElement: template,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["httpMethods"] = method,
                ["methodName"] = method,
                ["routeTemplates"] = template
            });
    }

    private static CodeFact RouteFact(ScanManifest manifest, string method, string template, string key, string methodSymbol, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.HttpRouteBinding,
            RuleIds.CSharpSyntaxAspNetRoute,
            EvidenceTiers.Tier3SyntaxOrTextual,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: methodSymbol,
            targetSymbol: methodSymbol,
            contractElement: template,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["httpMethods"] = method,
                ["methodName"] = method,
                ["normalizedPathTemplate"] = template,
                ["normalizedPathKey"] = key,
                ["routeTemplates"] = template
            });
    }

    private static CodeFact CallFact(ScanManifest manifest, string caller, string callee, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.CallEdge,
            RuleIds.CSharpSemanticCallGraph,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: caller,
            targetSymbol: callee,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["callKind"] = "method",
                ["targetContainingSymbolId"] = TestTypeSymbolId(ContainingType(callee)),
                ["targetSymbolId"] = callee
            });
    }

    private static CodeFact SymbolRelationshipFact(
        ScanManifest manifest,
        string implementationMethodSymbol,
        string interfaceMethodSymbol,
        string file,
        int line,
        string evidenceTier = EvidenceTiers.Tier1Semantic,
        string relationshipKind = "ImplementsInterfaceMember")
    {
        return FactFactory.Create(
            manifest,
            FactTypes.SymbolRelationship,
            RuleIds.CSharpSemanticSymbolRelationship,
            evidenceTier,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: implementationMethodSymbol,
            targetSymbol: interfaceMethodSymbol,
            contractElement: relationshipKind,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["relationshipKind"] = relationshipKind,
                ["sourceContainingSymbolId"] = TestTypeSymbolId(ContainingType(implementationMethodSymbol)),
                ["sourceSymbolDisplayName"] = implementationMethodSymbol,
                ["sourceSymbolId"] = implementationMethodSymbol,
                ["targetContainingSymbolId"] = TestTypeSymbolId(ContainingType(interfaceMethodSymbol)),
                ["targetSymbolDisplayName"] = interfaceMethodSymbol,
                ["targetSymbolId"] = interfaceMethodSymbol
            });
    }

    private static CodeFact DependencyRegistrationFact(
        ScanManifest manifest,
        string serviceType,
        string implementationType,
        string registrationKind,
        int argumentCount,
        string file,
        int line,
        string evidenceTier = EvidenceTiers.Tier1Semantic)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.DependencyRegistered,
            RuleIds.CSharpSemanticRuntimeEvidence,
            evidenceTier,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: "Server.CompositionRoot.Configure()",
            targetSymbol: serviceType,
            contractElement: registrationKind,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["argumentCount"] = argumentCount.ToString(),
                ["evidenceKind"] = "DependencyRegistered",
                ["implementationType"] = implementationType,
                ["implementationTypeSymbolId"] = TestTypeSymbolId(implementationType),
                ["registrationKind"] = registrationKind,
                ["registrationShape"] = registrationKind.Contains("Keyed", StringComparison.Ordinal)
                    ? "keyed-registration"
                    : argumentCount is 0 or 2 ? "closed-type-pair" : "factory-or-dynamic",
                ["serviceType"] = serviceType,
                ["serviceTypeSymbolId"] = TestTypeSymbolId(serviceType)
            });
    }

    private static string ContainingType(string memberSymbol)
    {
        var memberEnd = memberSymbol.IndexOf('(', StringComparison.Ordinal);
        var prefix = memberEnd < 0 ? memberSymbol : memberSymbol[..memberEnd];
        var separator = prefix.LastIndexOf('.');
        return separator < 0 ? prefix : prefix[..separator];
    }

    private static string TestTypeSymbolId(string typeDisplayName)
    {
        return $"csharp type test {typeDisplayName}";
    }

    private static CodeFact ArgumentPassedFact(
        ScanManifest manifest,
        string caller,
        string callee,
        string argumentSymbol,
        string parameterName,
        string parameterType,
        string file,
        int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.ArgumentPassed,
            RuleIds.CSharpSemanticValueFlow,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: caller,
            targetSymbol: callee,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["argumentExpressionHash"] = "arg-hash",
                ["argumentExpressionKind"] = "IdentifierName",
                ["argumentOrdinal"] = "0",
                ["argumentSymbol"] = argumentSymbol,
                ["argumentSymbolKind"] = "Parameter",
                ["argumentType"] = parameterType,
                ["callKind"] = "method",
                ["parameterName"] = parameterName,
                ["parameterOrdinal"] = "0",
                ["parameterType"] = parameterType
            });
    }

    private static CodeFact QueryPatternFact(ScanManifest manifest, string? sourceSymbol, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.QueryPatternDetected,
            RuleIds.CSharpSyntaxQueryPattern,
            EvidenceTiers.Tier2Structural,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: sourceSymbol,
            targetSymbol: "orders",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationName"] = "SELECT",
                ["tableName"] = "orders",
                ["columnNames"] = "id;status",
                ["sqlSourceKind"] = "literal-string",
                ["queryShapeHash"] = "shape123"
            });
    }

    private static CodeFact LegacyDataEntityFact(ScanManifest manifest, string? sourceSymbol, string displayName, string file, int line, string? targetSymbol = null)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.LegacyDataEntityDeclared,
            RuleIds.LegacyDataDbml,
            EvidenceTiers.Tier2Structural,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: sourceSymbol,
            targetSymbol: targetSymbol ?? displayName,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = "full",
                ["descriptorRole"] = "conceptual",
                ["displayName"] = displayName,
                ["metadataFormat"] = "dbml",
                ["metadataHash"] = "metadata-hash",
                ["metadataKind"] = "Dbml",
                ["modelKind"] = "entity",
                ["stableModelKey"] = "ldm:path-model-key"
            });
    }

    private static CodeFact LegacyDataGapFact(ScanManifest manifest, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIds.LegacyDataDbml,
            EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            targetSymbol: "Legacy data descriptor gap requires review.",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["classification"] = "AmbiguousLegacyDataModelIdentity",
                ["metadataFormat"] = "dbml"
            });
    }

    private static CodeFact ConfigFact(ScanManifest manifest, string sourceSymbol, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.ConnectionStringDeclared,
            RuleIds.ConfigKey,
            EvidenceTiers.Tier2Structural,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: sourceSymbol,
            targetSymbol: "ConnectionStrings:Default",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["keyPath"] = "ConnectionStrings:Default",
                ["valueHash"] = "hash-only"
            });
    }

    private static CodeFact DatabaseColumnMappingFact(ScanManifest manifest, string sourceSymbol, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.DatabaseColumnMapping,
            RuleIds.CSharpSemanticContractMapping,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: sourceSymbol,
            targetSymbol: $"{sourceSymbol}.Status",
            contractElement: "status",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["mappingKind"] = "DatabaseColumnMapping",
                ["mappedName"] = "status",
                ["columnName"] = "status",
                ["containingType"] = sourceSymbol
            });
    }

    private static CodeFact PackageFact(ScanManifest manifest, string sourceSymbol, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.PackageReferenced,
            RuleIds.ProjectFile,
            EvidenceTiers.Tier2Structural,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            sourceSymbol: sourceSymbol,
            targetSymbol: "Package.TraceMap.Test",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["package"] = "Package.TraceMap.Test",
                ["version"] = "1.0.0"
            });
    }

    private static CodeFact MethodFact(ScanManifest manifest, string methodSymbol, string file, int line)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.MethodDeclared,
            RuleIds.CSharpSemanticDeclarations,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan(file, line, line, null, "test", "test/1.0"),
            targetSymbol: methodSymbol);
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rules", "rule-catalog.yml")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find repository root.");
    }
}
