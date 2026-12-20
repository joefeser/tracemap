using System.Text.Json;
using TraceMap.Cli;
using TraceMap.Combine;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Reduction;
using TraceMap.Storage;
using Microsoft.Data.Sqlite;

namespace TraceMap.Tests;

public sealed class PackageUpgradeImpactTests
{
    [Theory]
    [InlineData("evidenceSource", "build-output")]
    [InlineData("manifestKind", "deps.json")]
    public async Task Contract_package_changes_exclude_build_output_with_unknown_freshness(string key, string value)
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("api", "historic/1");
        var index = Path.Combine(temp.Path, "index.sqlite");
        var contract = Path.Combine(temp.Path, "contract.json");
        var fact = PackageFact(manifest, "A.B", "nuget", "bin/App.deps.json", "direct", "1");
        var properties = new Dictionary<string, string>(fact.Properties) { [key] = value };
        SqliteIndexWriter.Write(index, manifest, [fact with { Properties = properties }]);
        await File.WriteAllTextAsync(contract, """
            {"version":"contract-delta-v2","contract":"test","changes":[
              {"id":"p","kind":"package","changeType":"removed","reference":{"ecosystem":"nuget","packageName":"a.b"}},
              {"id":"s","kind":"dependency-surface","changeType":"removed","reference":{"surfaceKind":"package-config","ecosystem":"nuget","surfaceName":"a.b"}}
            ]}
            """);
        var result = await ContractDeltaReducer.ReduceAsync(new ReduceOptions(index, contract, temp.Path));
        Assert.Equal(2, result.Report.Findings.Count);
        Assert.All(result.Report.Findings, finding =>
        {
            Assert.Equal("UnknownAnalysisGap", finding.Classification);
            Assert.Equal(FactTypes.RepoScanned, Assert.Single(finding.Evidence).FactType);
        });
        var gap = Assert.Single(result.Report.Gaps);
        Assert.Equal("BuildOutputFreshnessUnknown", gap.GapKind);
        Assert.Equal(fact.FactId, Assert.Single(gap.SupportingFactIds));
    }

    [Theory]
    [InlineData("nuget-declaration-modification", "Unrelated")]
    [InlineData("partial", "AB")]
    public async Task Unkeyed_gaps_cannot_match_package_identity(string gapKind, string name)
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("api", "historic/1", knownGaps: [gapKind]);
        var index = Path.Combine(temp.Path, "index.sqlite");
        var contract = Path.Combine(temp.Path, "contract.json");
        var declaration = PackageFact(manifest, "A.B", "nuget", "Api.csproj", "direct", "1");
        var gap = declaration with
        {
            FactId = "unkeyed", FactType = FactTypes.AnalysisGap, EvidenceTier = EvidenceTiers.Tier4Unknown,
            Properties = new Dictionary<string, string> { ["gapKind"] = gapKind }
        };
        var keyed = gap with
        {
            FactId = "keyed", Properties = new Dictionary<string, string> { ["packageName"] = "A.B", ["ecosystem"] = "nuget" }
        };
        SqliteIndexWriter.Write(index, manifest, [gap, keyed, declaration]);
        await File.WriteAllTextAsync(contract, $$"""
            {"version":"contract-delta-v2","contract":"test","changes":[
              {"id":"p","kind":"package","changeType":"removed","reference":{"ecosystem":"nuget","packageName":"{{name}}"} },
              {"id":"s","kind":"dependency-surface","changeType":"removed","reference":{"surfaceKind":"package-config","ecosystem":"nuget","surfaceName":"{{name}}"} },
              {"id":"exact","kind":"package","changeType":"removed","reference":{"ecosystem":"nuget","packageName":"a.b"} }
            ]}
            """);
        var result = await ContractDeltaReducer.ReduceAsync(new ReduceOptions(index, contract, temp.Path));
        Assert.Equal(3, result.Report.Findings.Count);
        foreach (var finding in result.Report.Findings)
        {
            Assert.Equal("UnknownAnalysisGap", finding.Classification);
            Assert.DoesNotContain(finding.Evidence, row => row.FactId == "unkeyed");
            if (finding.ChangeId == "exact")
                Assert.Contains(finding.Evidence, row => row.FactId == "keyed");
            else
                Assert.Equal(FactTypes.RepoScanned, Assert.Single(finding.Evidence).FactType);
        }
    }

    [Theory]
    [InlineData("nuget", "A.B", "a.b", "AB", "A-B", "A_B")]
    [InlineData("python", "foo__bar", "Foo.Bar", "foobar", "foo__bars", "foo")]
    [InlineData("python", "foo__bar", "foo-bar", "fooBar", "foo.bar.ext", "bar")]
    [InlineData("maven", "org.postgresql:postgresql", "org.postgresql:postgresql", "ORG.POSTGRESQL:postgresql", "org.postgresql:POSTGRESQL", "orgpostgresql:postgresql")]
    public async Task Package_identity_matches_only_expected_occurrences(
        string ecosystem, string declared, string alias, string first, string second, string third)
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("api", "historic/1", knownGaps: ["partial"]);
        var fact = PackageFact(manifest, declared, ecosystem, "src/manifest", "direct", "1");
        var index = Path.Combine(temp.Path, "index.sqlite");
        var other = Path.Combine(temp.Path, "other.sqlite");
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        SqliteIndexWriter.Write(index, manifest, [fact]);
        var otherManifest = Manifest("other", "historic/1");
        SqliteIndexWriter.Write(other, otherManifest, [PackageFact(otherManifest, declared, "npm", "other/manifest", "direct", "1")]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([other, index], combined, ["other", "api"]));
        var names = new[] { declared, alias, first, second, third };
        var delta = Path.Combine(temp.Path, "delta.json");
        var contract = Path.Combine(temp.Path, "contract.json");
        var changes = names.Select((packageName, i) => new { id = $"p{i}", packageName, ecosystem, changeType = "removed" });
        var reversed = Path.Combine(temp.Path, "reverse.json");
        await File.WriteAllTextAsync(delta, JsonSerializer.Serialize(new { version = "package-delta.v1", changes }));
        await File.WriteAllTextAsync(reversed, JsonSerializer.Serialize(new { version = "package-delta.v1", changes = changes.Reverse() }));
        await File.WriteAllTextAsync(contract, JsonSerializer.Serialize(new
        {
            version = "contract-delta-v2", contract = "test",
            changes = names.SelectMany((packageName, i) => new[]
            {
                new { id = $"p{i}", kind = "package", changeType = "removed", reference = (object)new { packageName, ecosystem } },
                new { id = $"s{i}", kind = "dependency-surface", changeType = "removed", reference = (object)new { surfaceKind = "package-config", surfaceName = packageName, ecosystem } }
            })
        }));
        foreach (var path in new[] { index, combined })
        {
            var before = await File.ReadAllBytesAsync(path);
            var report = (await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(path, delta, temp.Path))).Report;
            Assert.Equal(["p0", "p1"], report.Findings.Select(row => row.ChangeId).Order());
            Assert.All(report.Findings, row =>
            {
                Assert.Equal(declared, row.PackageName);
                Assert.Contains(row.Metadata, pair => pair.Key == "extractorVersion" && pair.Value == "test-extractor/1.0.0");
                Assert.Equal(manifest.CommitSha, row.CommitSha);
                Assert.Equal(fact.FactId, row.OriginalFactId);
                Assert.Equal("src/manifest", row.FilePath);
                Assert.Equal((5, 5), (row.StartLine, row.EndLine));
            });
            Assert.Equal(3, report.Gaps.Count(g => g.ChangeId != null && g.Classification == "UnknownAnalysisGap"));
            var result = await ContractDeltaReducer.ReduceAsync(new ReduceOptions(path, contract, temp.Path));
            Assert.Equal("2.1", result.Report.Query.AlgorithmVersion);
            Assert.Equal(10, result.Report.Findings.Count);
            foreach (var finding in result.Report.Findings)
            {
                var rows = finding.Evidence.Where(e => e.FactType == FactTypes.PackageReferenced);
                if (finding.ChangeId[1] > '1')
                {
                    Assert.Equal("UnknownAnalysisGap", finding.Classification);
                    Assert.Empty(rows);
                    continue;
                }
                var row = Assert.Single(rows);
                Assert.Equal("test-extractor/1.0.0", row.Metadata["extractorVersion"]);
                Assert.Equal(declared, row.Metadata["packageName"]);
                Assert.Equal(fact.RuleId, row.RuleId);
                Assert.Equal(fact.EvidenceTier, row.EvidenceTier);
                Assert.Equal("src/manifest", row.FilePath);
                Assert.Equal((5, 5), (row.StartLine, row.EndLine));
                Assert.Equal(manifest.CommitSha, row.CommitSha);
            }
            var repeat = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(path, reversed, temp.Path));
            // The report echoes the input order. Findings and gaps must be independent of it.
            Assert.Equal(JsonSerializer.Serialize(report.Findings), JsonSerializer.Serialize(repeat.Report.Findings));
            Assert.Equal(JsonSerializer.Serialize(report.Gaps), JsonSerializer.Serialize(repeat.Report.Gaps));
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
        }
    }

    [Theory]
    [InlineData("", "nuget", "A.B", "A.B", true)]
    [InlineData("nuget", "", "A.B", "A.B", true)]
    [InlineData("custom", "custom", "A.B", "A.B", true)]
    [InlineData("maven", "maven", "g:a", ":a", true)]
    [InlineData("maven", "maven", "g:a:jar", "g:a", true)]
    [InlineData("nuget", "python", "A.B", "A.B", false)]
    [InlineData("nuget", "", "A.B", "Other", false)]
    public async Task Unresolved_identity_never_attaches_a_declaration(
        string requested, string actual, string name, string declared, bool unresolved)
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("api", "historic/1");
        var index = Path.Combine(temp.Path, "index.sqlite");
        var delta = Path.Combine(temp.Path, "delta.json");
        SqliteIndexWriter.Write(index, manifest, [PackageFact(manifest, declared, actual, "manifest", "direct", "1")]);
        await File.WriteAllTextAsync(delta, JsonSerializer.Serialize(new
        {
            version = "package-delta.v1",
            changes = new[] { new { id = "p", ecosystem = requested, packageName = name, changeType = "removed" } }
        }));
        var report = (await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(index, delta, temp.Path))).Report;
        Assert.Empty(report.Findings);
        Assert.Equal(unresolved ? "UnknownAnalysisGap" : "NoStaticPackageEvidence", Assert.Single(report.Gaps).Classification);
        await File.WriteAllTextAsync(delta, JsonSerializer.Serialize(new
        {
            version = "contract-delta-v2", contract = "test",
            changes = new[] { new { id = "p", kind = "package", changeType = "removed", reference = new { ecosystem = requested, name } } }
        }));
        var result = await ContractDeltaReducer.ReduceAsync(new ReduceOptions(index, delta, temp.Path));
        var finding = Assert.Single(result.Report.Findings);
        Assert.DoesNotContain(finding.Evidence, row => row.FactType == FactTypes.PackageReferenced);
        Assert.Equal(unresolved ? "UnknownAnalysisGap" : "NoEvidenceFullCoverage", finding.Classification);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, 260)]
    [InlineData(true, 256)]
    public async Task Build_output_gaps_preserve_each_source_identity_and_filter(bool bothSources, int factCount)
    {
        using var temp = new TempDirectory();
        var indexes = new List<string>();
        foreach (var label in new[] { "alpha", "zeta" })
        {
            var manifest = Manifest(label, "test") with { CommitSha = new string(label == "alpha" ? 'a' : 'b', 40) };
            var fact = PackageFact(manifest, "Synthetic.Package", "nuget", "bin/Debug/Sample.deps.json", "transitive", "1.0.0");
            if (bothSources || label == "zeta")
                fact = fact with { Properties = new SortedDictionary<string, string>(fact.Properties.ToDictionary(pair => pair.Key, pair => pair.Value), StringComparer.Ordinal)
                { ["evidenceSource"] = "build-output", ["manifestKind"] = "deps.json" } };
            var index = Path.Combine(temp.Path, label + ".sqlite");
            SqliteIndexWriter.Write(index, manifest, Enumerable.Range(0, factCount).Reverse()
                .Select(i => fact with { FactId = fact.FactId + $"-{i:D3}" }).ToArray());
            indexes.Add(index);
        }
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions(indexes, combined, ["alpha", "zeta"]));
        var delta = Path.Combine(temp.Path, "delta.json");
        await File.WriteAllTextAsync(delta, """
            {"version":"package-delta.v1","changes":[{"id":"synthetic","packageName":"Synthetic.Package","ecosystem":"nuget","changeType":"updated"}]}
            """);
        var options = new PackageImpactOptions(combined, delta, Path.Combine(temp.Path, "report"));
        var report = (await PackageUpgradeImpactReporter.WriteAsync(options)).Report;
        var gaps = report.Gaps.Where(gap => gap.Message.Contains("unknown freshness", StringComparison.Ordinal)).ToArray();
        Assert.Equal("1.2", report.Version); // Per-source coverage projection is explicitly versioned.
        Assert.Equal(bothSources ? 2 : 1, gaps.Length);
        var markdown = await File.ReadAllTextAsync(Path.Combine(temp.Path, "report", "package-impact-report.md"));
        foreach (var gap in gaps)
        {
            Assert.Equal("scan-" + gap.SourceLabel, gap.ScanId);
            Assert.Equal(Math.Min(256, factCount), gap.SupportingFactIds.Count);
            Assert.Equal(Math.Max(0, factCount - 256), gap.SupportingFactIdsOmittedCount);
            Assert.Contains(gap.SupportingFactIds[0], markdown);
            if (factCount > 8)
            {
                Assert.Contains($"{factCount - 8} supporting fact IDs omitted", markdown);
                // Only the gaps section: ordinary source findings have their own provenance.
                Assert.DoesNotContain(gap.SupportingFactIds[^1], markdown.Split("## Gaps", StringSplitOptions.None)[1]);
            }
            Assert.Equal(gap.SupportingFactIds.Order(StringComparer.Ordinal), gap.SupportingFactIds);
            Assert.Contains("Synthetic.Package", gap.SupportingFactIds[0]);
            Assert.Equal(new string(gap.SourceLabel == "alpha" ? 'a' : 'b', 40), gap.CommitSha);
        }
        Assert.Contains(gaps, gap => gap.SourceLabel == "zeta");
        var json = await File.ReadAllTextAsync(Path.Combine(temp.Path, "report", "package-impact-report.json"));
        var roundTrip = JsonSerializer.Deserialize<PackageImpactDocument>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal("1.2", roundTrip.Version);
        Assert.Equal(gaps.Select(gap => gap.SupportingFactIdsOmittedCount),
            roundTrip.Gaps.Where(gap => gap.SupportingFactIds.Count > 0).Select(gap => gap.SupportingFactIdsOmittedCount));
        var filtered = (await PackageUpgradeImpactReporter.WriteAsync(options with { Source = "alpha", OutputPath = Path.Combine(temp.Path, "filtered") })).Report;
        Assert.Equal(bothSources ? 1 : 0, filtered.Gaps.Count(gap => gap.Message.Contains("unknown freshness", StringComparison.Ordinal)));
        var capped = (await PackageUpgradeImpactReporter.WriteAsync(options with { MaxGaps = 1, OutputPath = Path.Combine(temp.Path, "capped") })).Report;
        Assert.Single(capped.Gaps);
    }

    [Fact]
    public async Task PackageImpact_reads_single_index_and_redacts_unsafe_delta_versions()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var deltaPath = Path.Combine(temp.Path, "package-delta.json");
        const string privateRemote = "https://token@example.invalid/private/repo.git";
        var manifest = Manifest("api", "tracemap-milestone15", remoteUrl: privateRemote);
        SqliteIndexWriter.Write(indexPath, manifest, [
            PackageFact(manifest, "Newtonsoft.Json", "nuget", "Api.csproj", "PackageReference", "13.0.1")
        ]);
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                {
                  "id": "pkg-newtonsoft",
                  "packageName": "Newtonsoft.Json",
                  "ecosystem": "nuget",
                  "changeType": "updated",
                  "oldVersion": "13.0.1",
                  "newVersion": "git+https://token@example.invalid/private/package.git"
                }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(indexPath, deltaPath, outDir));

        Assert.Equal("FullEvidenceAvailable", result.Report.ReportCoverage);
        var finding = Assert.Single(result.Report.Findings);
        Assert.Equal("StaticPackageEvidence", finding.Classification);
        Assert.Equal("package.upgrade.impact.v1", finding.RuleId);
        Assert.Equal(RuleIds.ProjectFile, finding.EvidenceRuleId);
        Assert.Equal(EvidenceTiers.Tier2Structural, finding.EvidenceTier);
        Assert.Equal("default", finding.SourceLabel);
        Assert.Equal("13.0.1", finding.RequestedOldVersion);
        Assert.Null(finding.RequestedNewVersion);
        Assert.StartsWith("version-hash:", finding.RequestedNewVersionHash);

        var markdown = await File.ReadAllTextAsync(Path.Combine(outDir, "package-impact-report.md"));
        var json = await File.ReadAllTextAsync(Path.Combine(outDir, "package-impact-report.json"));
        Assert.Contains("TraceMap Package Impact Report", markdown);
        Assert.Contains("package.upgrade.impact.v1", markdown);
        Assert.DoesNotContain("token@example", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token@example", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(privateRemote, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("remoteUrlHash", json);

        var document = JsonSerializer.Deserialize<PackageImpactDocument>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(document);
        Assert.Equal(result.Report.Findings.Count, document!.Findings.Count);
    }

    [Fact]
    public async Task PackageImpact_reads_combined_index_and_filters_by_ecosystem()
    {
        using var temp = new TempDirectory();
        var dotnetIndex = Path.Combine(temp.Path, "dotnet.sqlite");
        var typescriptIndex = Path.Combine(temp.Path, "typescript.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outPath = Path.Combine(temp.Path, "package-impact.json");
        var dotnetManifest = Manifest("api", "tracemap-milestone15");
        var typescriptManifest = Manifest("web", "tracemap-typescript/0.1.0");
        SqliteIndexWriter.Write(dotnetIndex, dotnetManifest, [
            PackageFact(dotnetManifest, "logging", "nuget", "Api.csproj", "PackageReference", "1.0.0")
        ]);
        SqliteIndexWriter.Write(typescriptIndex, typescriptManifest, [
            PackageFact(typescriptManifest, "logging", "npm", "package.json", "dependencies", "1.0.0")
        ]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([dotnetIndex, typescriptIndex], combinedPath, ["api", "web"]));
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-logging", "packageName": "logging", "ecosystem": "npm", "changeType": "updated", "oldVersion": "1.0.0", "newVersion": "2.0.0" }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(combinedPath, deltaPath, outPath, Format: "json", Ecosystem: "npm"));

        var finding = Assert.Single(result.Report.Findings);
        Assert.Equal("web", finding.SourceLabel);
        Assert.Equal("npm", finding.Ecosystem);
        Assert.Equal("package.json", finding.FilePath);
        Assert.Null(result.MarkdownPath);
        Assert.True(File.Exists(outPath));
    }

    [Fact]
    public async Task PackageImpact_no_match_under_reduced_coverage_is_gap_not_clean_absence()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var manifest = Manifest(
            "api",
            "tracemap-milestone15",
            analysisLevel: "Level1SemanticAnalysisReduced",
            buildStatus: "FailedOrPartial",
            knownGaps: ["project load failed"]);
        SqliteIndexWriter.Write(indexPath, manifest, []);
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-missing", "packageName": "Missing.Package", "ecosystem": "nuget", "changeType": "updated" }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(indexPath, deltaPath, outDir));

        Assert.Empty(result.Report.Findings);
        Assert.Equal("ReducedCoverage", result.Report.ReportCoverage);
        Assert.Contains(result.Report.Gaps, gap => gap.Classification == "UnknownAnalysisGap" && gap.ChangeId == "pkg-missing");
        Assert.Contains(result.Report.Gaps, gap => gap.Classification == "ReducedCoverage" && gap.Message.Contains("project load failed", StringComparison.Ordinal));

        var markdown = await File.ReadAllTextAsync(Path.Combine(outDir, "package-impact-report.md"));
        Assert.Contains("UnknownAnalysisGap", markdown);
        Assert.DoesNotContain("NoImpact", markdown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PackageImpact_no_package_rows_under_full_coverage_is_not_reduced()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var manifest = Manifest("api", "tracemap-milestone15");
        SqliteIndexWriter.Write(indexPath, manifest, []);
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-missing", "packageName": "Missing.Package", "ecosystem": "nuget", "changeType": "updated" }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(indexPath, deltaPath, outDir));

        Assert.Empty(result.Report.Findings);
        Assert.Equal("FullEvidenceAvailable", result.Report.ReportCoverage);
        Assert.Contains(result.Report.Gaps, gap => gap.Classification == "NoStaticPackageEvidence" && gap.ChangeId == "pkg-missing");
        Assert.DoesNotContain(result.Report.Gaps, gap => gap.Classification == "ReducedCoverage");
    }

    [Fact]
    public async Task PackageImpact_source_filter_ignores_other_source_coverage_warnings()
    {
        using var temp = new TempDirectory();
        var apiIndex = Path.Combine(temp.Path, "api.sqlite");
        var webIndex = Path.Combine(temp.Path, "web.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var apiManifest = Manifest("api", "tracemap-milestone15");
        var webManifest = Manifest(
            "web",
            "tracemap-typescript/0.1.0",
            analysisLevel: "Level1SemanticAnalysisReduced",
            buildStatus: "FailedOrPartial",
            knownGaps: ["dependency missing"]);
        SqliteIndexWriter.Write(apiIndex, apiManifest, []);
        SqliteIndexWriter.Write(webIndex, webManifest, []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([apiIndex, webIndex], combinedPath, ["api", "web"]));
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-missing", "packageName": "Missing.Package", "ecosystem": "nuget", "changeType": "updated" }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(combinedPath, deltaPath, outDir, Source: "api"));

        Assert.Equal("FullEvidenceAvailable", result.Report.ReportCoverage);
        Assert.Contains(result.Report.Gaps, gap => gap.Classification == "NoStaticPackageEvidence" && gap.SourceLabel == "api");
        Assert.DoesNotContain(result.Report.Gaps, gap => gap.Message.Contains("web", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PackageImpact_does_not_match_missing_ecosystem_when_delta_requires_one()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var manifest = Manifest("api", "tracemap-milestone15");
        SqliteIndexWriter.Write(indexPath, manifest, [
            PackageFact(manifest, "Ambiguous.Package", "", "Api.csproj", "PackageReference", "1.0.0")
        ]);
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-ambiguous", "packageName": "Ambiguous.Package", "ecosystem": "nuget", "changeType": "updated" }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(indexPath, deltaPath, outDir));

        Assert.Empty(result.Report.Findings);
        Assert.Contains(result.Report.Gaps, gap => gap.Classification == "UnknownAnalysisGap" && gap.ChangeId == "pkg-ambiguous");
    }

    [Fact]
    public async Task PackageImpact_does_not_match_config_surfaces_as_packages()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var manifest = Manifest("api", "tracemap-milestone15");
        SqliteIndexWriter.Write(indexPath, manifest, [
            ConfigFact(manifest, "Ambiguous.Package")
        ]);
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-ambiguous", "packageName": "Ambiguous.Package", "ecosystem": "nuget", "changeType": "updated" }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(indexPath, deltaPath, outDir));

        Assert.Empty(result.Report.Findings);
        Assert.Contains(result.Report.Gaps, gap => gap.Classification == "NoStaticPackageEvidence" && gap.ChangeId == "pkg-ambiguous");
    }

    [Fact]
    public async Task PackageImpact_rejects_duplicate_ids_after_trimming()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var manifest = Manifest("api", "tracemap-milestone15");
        SqliteIndexWriter.Write(indexPath, manifest, []);
        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-1", "packageName": "A", "changeType": "updated" },
                { "id": " pkg-1 ", "packageName": "B", "changeType": "updated" }
              ]
            }
            """);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(indexPath, deltaPath, outDir)));
        Assert.Contains("duplicate change id 'pkg-1'", ex.Message);
    }

    [Fact]
    public async Task PackageImpact_tolerates_malformed_single_index_properties_json()
    {
        using var temp = new TempDirectory();
        var indexPath = Path.Combine(temp.Path, "index.sqlite");
        var deltaPath = Path.Combine(temp.Path, "delta.json");
        var outDir = Path.Combine(temp.Path, "package-impact");
        var manifest = Manifest("api", "tracemap-milestone15");
        SqliteIndexWriter.Write(indexPath, manifest, [
            PackageFact(manifest, "Newtonsoft.Json", "nuget", "Api.csproj", "PackageReference", "13.0.1")
        ]);
        await using (var connection = new SqliteConnection($"Data Source={indexPath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "update facts set properties_json = '{' where fact_type = $fact_type;";
            command.Parameters.AddWithValue("$fact_type", FactTypes.PackageReferenced);
            await command.ExecuteNonQueryAsync();
        }

        await File.WriteAllTextAsync(deltaPath, """
            {
              "version": "package-delta.v1",
              "changes": [
                { "id": "pkg-newtonsoft", "packageName": "Newtonsoft.Json", "ecosystem": "nuget", "changeType": "updated" }
              ]
            }
            """);

        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(indexPath, deltaPath, outDir));

        Assert.Empty(result.Report.Findings);
        Assert.Contains(result.Report.Gaps, gap => gap.Classification == "UnknownAnalysisGap");
    }

    [Fact]
    public async Task Cli_validates_required_package_delta()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await TraceMapCommand.RunAsync(["package-impact", "--index", "index.sqlite", "--out", "report.md"], output, error);

        Assert.Equal(1, exitCode);
        Assert.Contains("package-impact requires --package-delta", error.ToString());
    }

    private static ScanManifest Manifest(
        string repo,
        string scannerVersion,
        string analysisLevel = "Level1SemanticAnalysis",
        string buildStatus = "Succeeded",
        IReadOnlyList<string>? knownGaps = null,
        string? remoteUrl = null)
    {
        return new ScanManifest(
            $"scan-{repo}",
            repo,
            remoteUrl,
            "main",
            "0123456789abcdef0123456789abcdef01234567",
            scannerVersion,
            DateTimeOffset.Parse("2024-01-01T00:00:00Z"),
            analysisLevel,
            buildStatus,
            [],
            [],
            [],
            knownGaps ?? []);
    }

    private static CodeFact PackageFact(ScanManifest manifest, string name, string ecosystem, string file, string group, string version)
    {
        return new CodeFact(
            $"pkg-{manifest.RepoName}-{name}-{ecosystem}",
            manifest.ScanId,
            manifest.RepoName,
            manifest.CommitSha,
            null,
            FactTypes.PackageReferenced,
            RuleIds.ProjectFile,
            EvidenceTiers.Tier2Structural,
            null,
            name,
            "PackageManifest",
            group == "PackageReference"
                ? new EvidenceSpan(file, 5, 5, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor)
                : new EvidenceSpan(file, 5, 5, null, "TestExtractor", "test-extractor/1.0.0"),
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["operation"] = "Include",
                ["declarationEligibility"] = "declared",
                ["dependencyGroup"] = group,
                ["ecosystem"] = ecosystem,
                ["manifestKind"] = group == "PackageReference" ? "csproj"
                    : file.EndsWith(".json", StringComparison.Ordinal) ? "package.json" : "manifest",
                ["packageName"] = name,
                ["packageManager"] = ecosystem,
                ["sourceKind"] = "manifest",
                ["surfaceKind"] = "package-config",
                ["version"] = version
            });
    }

    private static CodeFact ConfigFact(ScanManifest manifest, string keyPath)
    {
        return new CodeFact(
            $"config-{manifest.RepoName}-{keyPath}",
            manifest.ScanId,
            manifest.RepoName,
            manifest.CommitSha,
            null,
            FactTypes.ConfigKeyDeclared,
            RuleIds.ConfigKey,
            EvidenceTiers.Tier2Structural,
            null,
            keyPath,
            "Config",
            new EvidenceSpan("appsettings.json", 4, 4, null, "TestExtractor", "1.0.0"),
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["keyPath"] = keyPath,
                ["surfaceKind"] = "package-config"
            });
    }
}
