using TraceMap.Combine;
using TraceMap.Reduction;
using TraceMap.Reporting;
using TraceMap.Storage;
using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class NuGetDeclarationTests
{
    [Fact]
    public void Namespaced_child_sdk_loads_automatic_props()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"),
            """<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><Sdk Name="Microsoft.NET.Sdk"/></Project>""");
        File.WriteAllText(Path.Combine(temp.Path, "Directory.Build.props"),
            """<Project><ItemGroup><PackageReference Include="Shared"/></ItemGroup></Project>""");
        Assert.Contains(Scan(temp.Path).Facts, f => f.FactType == FactTypes.PackageReferenced && f.TargetSymbol == "Shared");
    }

    [Fact]
    public void Case_variant_automatic_targets_cannot_silently_skip_removal()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.vbproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Shared"/></ItemGroup></Project>""");
        // Model an inventory from another host, with no canonical file on this disk.
        FileInventoryItem[] inventory = [new("App.vbproj", "VisualBasicProject", 0), new("directory.build.targets", "MSBuildTargets", 0)];
        Assert.Empty(ProjectFileReader.ReadPackageReferences(temp.Path, inventory));
        File.WriteAllText(Path.Combine(temp.Path, "directory.build.targets"),
            """<Project><ItemGroup><PackageReference Remove="Shared"/></ItemGroup></Project>""");
        var facts = Scan(temp.Path).Facts;
        Assert.DoesNotContain(facts, f => f.FactType == FactTypes.PackageReferenced);
        Assert.Contains(facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("gapKind") == "nuget-declaration-unresolved-import");
    }

    [Fact]
    public async Task Case_variant_selector_retains_unknown_ecosystem_gaps()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"),
            """<Project><ItemGroup><PackageReference Include="Widget"/></ItemGroup></Project>""");
        var scan = Scan(temp.Path);
        var index = Path.Combine(temp.Path, "index.sqlite");
        SqliteIndexWriter.Write(index, scan.Manifest, scan.Facts);
        var delta = Path.Combine(temp.Path, "delta.json");
        File.WriteAllText(delta, """
            {"version":"package-delta.v1","changes":[
            {"id":"missing","packageName":"Widget","changeType":"updated"},
            {"id":"unknown","packageName":"Widget","ecosystem":"unsupported","changeType":"updated"}]}
            """);
        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(index, delta, Path.Combine(temp.Path, "out"), Package: "widget"));
        Assert.Empty(result.Report.Findings);
        Assert.Equal(2, result.Report.Gaps.Count(gap => gap.Classification == "UnknownAnalysisGap"));
    }

    private static ScanResult Scan(string root)
    {
        File.WriteAllText(Path.Combine(root, "Fixture.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00\nGlobal\nEndGlobal\n");
        return ScanEngine.Scan(new ScanOptions(root, Path.Combine(root, ".tracemap"), SolutionPaths: ["Fixture.sln"]));
    }

    [Theory]
    [InlineData("csproj", true)]
    [InlineData("vbproj", true)]
    [InlineData("csproj", false)]
    [InlineData("vbproj", false)]
    public async Task Legacy_consumer_sees_only_surviving_includes(string extension, bool hasGroup)
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, $"App.{extension}"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Update="Orphan" Version="2" PrivateAssets="all"/>
                <PackageReference Include="Npgsql;Microsoft.Data.Sqlite"/>
                <PackageReference Remove="npgsql;Microsoft.Data.Sqlite"/>
                <PackageReference Include="A.B;AB;A-B;A_B" Version="1"/>
                <PackageReference Include="AB"/><PackageReference Include="AB"/>
                <PackageReference IncludeAssets="all"
                    Include="Npgsql" PrivateAssets="all">
                  <VersionOverride>3.0</VersionOverride>
                </PackageReference>
                <PackageReference Update="AB" Version="4"/>
              </ItemGroup>
            </Project>
            """);
        var scan = Scan(temp.Path);
        var refs = scan.Facts.Where(f => f.FactType == FactTypes.PackageReferenced).ToArray();
        Assert.Equal(["A-B","A.B","AB","AB","AB","A_B","Npgsql"], refs.Select(f => f.TargetSymbol).Order(StringComparer.Ordinal));
        Assert.All(refs, f =>
        {
            Assert.Equal("project-file/0.5.0", f.Evidence.ExtractorVersion);
            Assert.Equal("Include", f.Properties["operation"]);
            Assert.Equal("declared", f.Properties["declarationEligibility"]);
            Assert.Equal(RuleIds.ProjectFile, f.RuleId);
            Assert.Equal(EvidenceTiers.Tier2Structural, f.EvidenceTier);
        });
        var n = Assert.Single(refs, f => f.TargetSymbol == "Npgsql");
        Assert.Equal(8, n.Evidence.StartLine);
        Assert.True(n.Evidence.EndLine >= 10);
        Assert.Equal("all", n.Properties["privateAssets"]);
        Assert.Equal("all", n.Properties["includeAssets"]);
        Assert.Equal(6, scan.Facts.Count(f => f.FactType == "NuGetPackageOperation"));
        Assert.Equal(scan.Facts.Select(f => f.FactId), Scan(temp.Path).Facts.Select(f => f.FactId));
        var index = Path.Combine(temp.Path, "index.sqlite");
        SqliteIndexWriter.Write(index, scan.Manifest, scan.Facts);
        var delta = Path.Combine(temp.Path, "delta.json");
        File.WriteAllText(delta, """
            {"version":"package-delta.v1","changes":[
            {"id":"a","packageName":"Npgsql","ecosystem":"nuget","changeType":"updated"},
            {"id":"b","packageName":"Orphan","ecosystem":"nuget","changeType":"updated"},
            {"id":"c","packageName":"Microsoft.Data.Sqlite","ecosystem":"nuget","changeType":"updated"}]}
            """);
        var result = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(index, delta, Path.Combine(temp.Path, "out")));
        var finding = Assert.Single(result.Report.Findings);
        Assert.Equal("Npgsql", finding.PackageName);
        Assert.Null(finding.ObservedVersion);
        Assert.Contains(finding.Metadata, p => p.Key == "versionOverride" && p.Value == "3.0");
        var legacy = Path.Combine(temp.Path, "legacy.sqlite");
        var historical = scan.Manifest with { ScanId = "legacy", RepoName = "legacy", CommitSha = new string('a', 40),
            AnalysisLevel = "Level1SemanticAnalysis", BuildStatus = "Succeeded", KnownGaps = [] };
        var oldProperties = n.Properties.Where(p => p.Key is not ("operation" or "declarationEligibility"))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        if (!hasGroup) oldProperties.Remove("dependencyGroup");
        var old = FactFactory.Create(historical, FactTypes.PackageReferenced, RuleIds.ProjectFile, EvidenceTiers.Tier2Structural,
            n.Evidence with { ExtractorVersion = "project-file/0.4.2" }, targetSymbol: "Npgsql", properties: oldProperties);
        SqliteIndexWriter.Write(legacy, historical, [old]);
        var combined = Path.Combine(temp.Path, "combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([index, legacy], combined, ["current", "legacy"]));
        var mixed = await PackageUpgradeImpactReporter.WriteAsync(new PackageImpactOptions(combined, delta, Path.Combine(temp.Path, "mixed")));
        Assert.Equal("current", Assert.Single(mixed.Report.Findings).SourceLabel);
        Assert.Contains(mixed.Report.Gaps, g => g.SourceLabel == "legacy" && g.Message.Contains("Rescan", StringComparison.Ordinal));

        var contract = Path.Combine(temp.Path, "contract.json");
        File.WriteAllText(contract, """
            {"version":"contract-delta-v2","contract":"Test","changes":[
            {"id":"a","kind":"package","changeType":"removed","reference":{"packageName":"Npgsql","ecosystem":"nuget"}},
            {"id":"b","kind":"dependency-surface","changeType":"changed","reference":{"surfaceKind":"package-config","packageName":"Npgsql","ecosystem":"nuget"}}]}
            """);
        var prior = await ContractDeltaReducer.ReduceAsync(new ReduceOptions(legacy, contract, Path.Combine(temp.Path, "prior")));
        Assert.Contains(prior.Report.Gaps, g => g.GapKind == "UnqualifiedDeclaration" && g.Message.Contains("Rescan", StringComparison.Ordinal));
        Assert.All(prior.Report.Findings, f => Assert.Equal(ImpactClassifications.NoEvidenceReducedCoverage, f.Classification));
        var reduced = await ContractDeltaReducer.ReduceAsync(new ReduceOptions(combined, contract, Path.Combine(temp.Path, "reduce")));
        Assert.All(reduced.Report.Findings, f => Assert.Equal("current", Assert.Single(f.Evidence, e => e.FactType == FactTypes.PackageReferenced).SourceLabel));
        Assert.Contains(reduced.Report.Gaps, g => g.Message.Contains("Rescan", StringComparison.Ordinal));
    }

    [Fact]
    public void Shared_props_preserve_owner_and_order_and_keep_pins_separate()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "Directory.Build.props"), """
            <Project><ItemGroup>
              <PackageReference Include="Shared"/>
            </ItemGroup></Project>
            """);
        File.WriteAllText(Path.Combine(temp.Path, "Directory.Packages.props"), """
            <Project><ItemGroup>
              <PackageVersion Include="Shared" Version="2"/>
              <GlobalPackageReference Include="Global" PrivateAssets="All"/>
            </ItemGroup></Project>
            """);
        File.WriteAllText(Path.Combine(temp.Path, "Library.props"), """
            <Project><ItemGroup>
              <PackageReference IncludeAssets="runtime; build; native" Include="Other">
                <Version>2.0</Version>
              </PackageReference>
            </ItemGroup></Project>
            """);
        Directory.CreateDirectory(Path.Combine(temp.Path, "src"));
        File.WriteAllText(Path.Combine(temp.Path, "src/App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <Import Project="../Library.props"/>
              <ItemGroup><PackageReference Remove="SHARED"/></ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(temp.Path, "src/Worker.vbproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        var scan = Scan(temp.Path);
        var refs = scan.Facts.Where(f => f.FactType == FactTypes.PackageReferenced).ToArray();
        Assert.Equal(2, refs.Length);
        var inherited = Assert.Single(refs, f => f.TargetSymbol == "Shared");
        Assert.Equal("src/Worker.vbproj", inherited.ProjectPath);
        Assert.Equal("Directory.Build.props", inherited.Evidence.FilePath);
        Assert.Empty(inherited.Properties["version"]);
        var imported = Assert.Single(refs, f => f.TargetSymbol == "Other");
        Assert.Equal("src/App.csproj", imported.ProjectPath);
        Assert.Equal("Library.props", imported.Evidence.FilePath);
        Assert.Equal(3, imported.Evidence.EndLine);
        Assert.Equal("2.0", imported.Properties["version"]);
        Assert.Single(scan.Facts, f => f.FactType == FactTypes.CentralPackageVersionDeclared);
        Assert.Equal(2, scan.Facts.Count(f => f.Properties.GetValueOrDefault("reason") == "global"));
    }

    [Theory]
    [InlineData("<PackageReference Include='A' Condition='false'/>")]
    [InlineData("<PackageReference Include='A' ExcludeAssets='all'/>")]
    [InlineData("<PackageReference Include='A'><Version Condition='false'>1</Version></PackageReference>")]
    [InlineData("<PackageReference Include='A'/><PackageReference Update='A' ExcludeAssets='all'/>")]
    [InlineData("<PackageReference Include='A'/><PackageReference Update='A'><ExcludeAssets>none</ExcludeAssets><ExcludeAssets>all</ExcludeAssets></PackageReference>")]
    [InlineData("<PackageReference Include='A'/><PackageReference Remove='a' Condition='false'/>")]
    [InlineData("<PackageReference Include='A'/><PackageReference Remove='@(Items)'/>")]
    [InlineData("<PackageReference Include='A%3BB;C'/>")]
    [InlineData("<PackageReference Include='A;$(PrivateInput)'/>")]
    [InlineData("<PackageReference Include='A'/><packagereference Remove='a'/>")]
    [InlineData("<PackageReference Include='A' excludeassets='all'/>")]
    [InlineData("<PackageReference Include='A'><excludeassets>all</excludeassets></PackageReference>")]
    [InlineData("<PackageReference Include='A' ExcludeAssets='none'><excludeassets>all</excludeassets></PackageReference>")]
    [InlineData("<PackageReference include='A'/>")]
    public void Ambiguous_operations_keep_audit_and_reduce_coverage(string items)
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"), $"<Project><ItemGroup>{items}</ItemGroup></Project>");
        var scan = Scan(temp.Path);
        Assert.DoesNotContain(scan.Facts, f => f.FactType == FactTypes.PackageReferenced);
        Assert.Contains(scan.Facts, f => f.FactType == "NuGetPackageOperation" && f.Properties["declarationEligibility"] == "unqualified");
        Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("gapKind")?.StartsWith("nuget-declaration-", StringComparison.Ordinal) == true);
        Assert.Equal("FailedOrPartial", scan.Manifest.BuildStatus);
        Assert.DoesNotContain("PrivateInput", System.Text.Json.JsonSerializer.Serialize(scan.Facts), StringComparison.Ordinal);
    }

    [Fact]
    public void Guards_and_unresolved_imports_do_not_create_consumers()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"), """
            <Project>
              <Import Project="$(PrivateInput)"/>
              <ItemGroup><PackageReference Include="A"/></ItemGroup>
              <Choose>
                <When Condition="'$(TargetFramework)' == 'net48'">
                  <ItemGroup Condition="'$(Include)' == 'true'"><PackageReference Include="B"/></ItemGroup>
                </When>
                <Otherwise><ItemGroup><PackageReference Include="C"/></ItemGroup></Otherwise>
              </Choose>
              <ItemGroup><PackageReferenceFake Include="ignored"/></ItemGroup>
            </Project>
            """);
        var scan = Scan(temp.Path);
        Assert.DoesNotContain(scan.Facts, f => f.FactType == FactTypes.PackageReferenced);
        var sites = scan.Facts.Where(f => f.FactType == "NuGetPackageOperation").ToArray();
        Assert.Equal(4, sites.Length);
        Assert.Contains(sites, f => f.Properties.GetValueOrDefault("guards") == "Choose/When:tfm/ItemGroup:condition");
        Assert.Contains(sites, f => f.Properties.GetValueOrDefault("guards") == "Choose/Otherwise");
        Assert.DoesNotContain("PrivateInput", System.Text.Json.JsonSerializer.Serialize(sites), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unknown_defaults_block_qualification_regardless_of_order(bool before)
    {
        using var temp = new TempDirectory();
        const string defaults = "<ItemDefinitionGroup><PackageReference><ExcludeAssets>all</ExcludeAssets></PackageReference></ItemDefinitionGroup>";
        const string item = "<ItemGroup><PackageReference Include='C'/></ItemGroup>";
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"), $"<Project>{(before ? defaults + item : item + defaults)}</Project>");
        var scan = Scan(temp.Path);
        Assert.DoesNotContain(scan.Facts, f => f.FactType == FactTypes.PackageReferenced);
        Assert.Contains(scan.Facts, f => f.Properties.GetValueOrDefault("reason") == "unsupported-defaults");
    }

    [Fact]
    public void Import_switch_makes_adjacent_targets_unqualified()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "Directory.Build.targets"), "<Project><ItemGroup><PackageReference Include='D'/></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets></PropertyGroup>
            </Project>
            """);
        var scan = Scan(temp.Path);
        Assert.DoesNotContain(scan.Facts, f => f.FactType == FactTypes.PackageReferenced);
        Assert.Contains(scan.Facts, f => f.Properties.GetValueOrDefault("reason") == "unresolved-import");
    }

    [Fact]
    public void Item_and_metadata_names_are_case_insensitive()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"), """
            <Project><ItemGroup><packagereference Include="Case" privateassets="all"/></ItemGroup></Project>
            """);
        var item = Assert.Single(Scan(temp.Path).Facts, f => f.FactType == FactTypes.PackageReferenced);
        Assert.Equal("PackageReference", item.Properties["dependencyGroup"]);
        Assert.Equal("all", item.Properties["privateAssets"]);
    }

    [Fact]
    public void Unsupported_version_inputs_are_opaque()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "Directory.Build.props"), $$"""
            <Project><ItemGroup>
              <PackageReference Update="X" Version="password=synthetic-canary" VersionOverride="secret=synthetic-canary"/>
              <PackageReference Include="Y" Version="{{new string('9', 8192)}}" VersionOverride="$(PrivateInput)"/>
            </ItemGroup></Project>
            """);
        File.WriteAllText(Path.Combine(temp.Path, "App.csproj"), "<Project Sdk='Microsoft.NET.Sdk'/>");
        var scan = Scan(temp.Path);
        var sites = scan.Facts.Where(f => f.FactType is FactTypes.PackageReferenced or FactTypes.NuGetPackageOperation).ToArray();
        Assert.Equal(2, sites.Length);
        Assert.All(sites, f =>
        {
            Assert.Empty(f.Properties["version"]);
            Assert.False(f.Properties.ContainsKey("versionOverride"));
            Assert.False(f.Properties.ContainsKey("versionHash"));
            Assert.False(f.Properties.ContainsKey("versionOverrideHash"));
        });
        Assert.DoesNotContain("synthetic-canary", System.Text.Json.JsonSerializer.Serialize(scan.Facts), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("packages.config")]
    [InlineData("packages.lock.json")]
    [InlineData("deps.json")]
    public void Missing_group_does_not_turn_other_manifests_into_project_declarations(string manifest)
    {
        Assert.False(ProjectFileReader.IsUnqualifiedProjectReference(FactTypes.PackageReferenced, RuleIds.ProjectFile,
            "project-file/0.4.2", new Dictionary<string, string> { ["manifestKind"] = manifest, ["ecosystem"] = "nuget" }));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("<Import Project='Missing.props'/>", false)]
    [InlineData("<ImportGroup><Import Project='Missing.props'/></ImportGroup>", false)]
    public void Visual_basic_namespace_items_are_not_project_imports(string directive, bool qualified)
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.vbproj"), $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <Import Include="Microsoft.VisualBasic"/>
                <PackageReference Include="Example.Core"/>
              </ItemGroup>
              {{directive}}
            </Project>
            """);
        var scan = Scan(temp.Path);
        Assert.Equal(qualified, scan.Facts.Any(f => f.FactType == FactTypes.PackageReferenced && f.TargetSymbol == "Example.Core"));
        Assert.Equal(!qualified, scan.Manifest.BuildStatus == "FailedOrPartial");
        Assert.Equal(qualified ? 0 : 1, scan.Facts.Count(f => f.Properties.GetValueOrDefault("operation") == "Import"));
        Assert.Equal(!qualified, scan.Facts.Any(f => f.Properties.GetValueOrDefault("gapKind") == "nuget-declaration-unresolved-import"));
    }
}
