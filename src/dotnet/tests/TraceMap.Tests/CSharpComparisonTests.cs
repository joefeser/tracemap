using System.Text.Json;
using TraceMap.Storage;
using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class CSharpComparisonTests
{
    private static TempDirectory Copy(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "AGENTS.md")))
            root = root.Parent ?? throw new DirectoryNotFoundException();
        var source = Path.Combine(root.FullName, "samples", "csharp-comparison", name);
        var temp = new TempDirectory();
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            var destination = Path.Combine(temp.Path, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        return temp;
    }

    private static ScanResult Scan(TempDirectory temp, params string[] projects) =>
        ScanEngine.Scan(new ScanOptions(temp.Path, Path.Combine(temp.Path, ".tracemap"), ProjectPaths: projects));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Project_coverage_matches_inventory_and_diagnostics_using_filesystem_case_rules(bool ignoreCase)
    {
        const string inventoryPath = "App/App.csproj";
        const string workspacePath = "App/app.csproj";
        const string source = "App/Caller.cs";
        using var workspace = new Microsoft.CodeAnalysis.AdhocWorkspace();
        var snapshot = new CSharpProjectSnapshot(workspacePath, workspace.AddProject("App", Microsoft.CodeAnalysis.LanguageNames.CSharp));
        snapshot.Record(source, [], 0);
        var gap = new SemanticFactCandidate(FactTypes.AnalysisGap, RuleIds.CSharpSemanticWorkspace, EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(workspacePath, 1, 1, null, "CSharpSemanticExtractor", ScannerVersions.CSharpSemanticExtractor),
            workspacePath, Properties: new Dictionary<string, string> { ["diagnosticCode"] = "ProjectInputUnavailable" });
        var result = new SemanticExtractionResult([], [gap], true, true) { Projects = [snapshot] };
        var manifest = new ScanManifest("scan", "fixture", null, null, new string('a', 40), "test",
            DateTimeOffset.UnixEpoch, "Level1SemanticAnalysisReduced", "FailedOrPartial", [], [inventoryPath], [], []);
        var rows = CSharpProjectSnapshot.Summarize(manifest,
            [new(inventoryPath, "Project", 1), new(source, "CSharp", 1)], result, [],
            ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();

        var coverage = rows.Where(f => f.FactType == "CSharpProjectCoverage").ToDictionary(f => f.ProjectPath!);
        var membership = rows.Where(f => f.FactType == "CompilationMembership").ToDictionary(f => f.ProjectPath!);
        Assert.Equal(ignoreCase ? 1 : 2, coverage.Count);
        Assert.Equal(coverage.Count, membership.Count);
        var owner = ignoreCase ? inventoryPath : workspacePath;
        Assert.Equal(owner, coverage[owner].Evidence.FilePath);
        Assert.Equal("partial", coverage[owner].Properties["load"]);
        Assert.Equal("ProjectInputUnavailable", coverage[owner].Properties["diagnostic"]);
        Assert.Equal("included", membership[owner].Properties["membership"]);
        if (!ignoreCase)
        {
            Assert.Equal("unavailable", coverage[inventoryPath].Properties["load"]);
            Assert.Equal("unknown", membership[inventoryPath].Properties["membership"]);
        }
    }

    [Fact]
    public async Task Repeated_calls_survive_deduplication()
    {
        using var temp = Copy("sdk");
        var result = Scan(temp);
        var calls = result.Facts.Where(f => f.Evidence.FilePath == "App/Caller.cs" && f.Evidence.StartLine == 30
            && f.FactType is "InvocationName" or "MethodInvoked" or "CallEdge").ToArray();
        Assert.Equal(8, calls.Length);
        Assert.Equal(2, calls.Select(f => f.Properties["occurrenceId"]).Distinct().Count());
        using var output = new TempDirectory();
        var index = Path.Combine(output.Path, "index.sqlite");
        var ndjson = Path.Combine(output.Path, "facts.ndjson");
        var json = Path.Combine(output.Path, "edges.json");
        var graph = Path.Combine(output.Path, "edges.mmd");
        SqliteIndexWriter.Write(index, result.Manifest, result.Facts);
        await JsonlFactWriter.WriteAsync(ndjson, result.Facts);
        await IndexExporter.WriteAsync(new(index, json));
        await IndexExporter.WriteAsync(new(index, graph, "mermaid"));
        var diagram = File.ReadAllText(graph);
        Assert.Contains("syntax candidate", diagram);
        using var export = JsonDocument.Parse(File.ReadAllText(json));
        var edges = export.RootElement.GetProperty("callEdges").EnumerateArray()
            .Where(e => e.GetProperty("startLine").GetInt32() == 30).ToArray();
        Assert.Equal(4, edges.Length);
        foreach (var edge in edges)
        {
            var id = edge.GetProperty("factId").GetString()!;
            Assert.Contains(id, diagram);
            Assert.Contains(calls, f => f.FactId == id && f.Properties["occurrenceId"] == edge.GetProperty("occurrenceId").GetString());
        }
        var second = Path.Combine(output.Path, "repeat.ndjson");
        await JsonlFactWriter.WriteAsync(second, Scan(temp).Facts);
        Assert.Equal(File.ReadAllText(ndjson), File.ReadAllText(second));
    }

    [Fact]
    public void Standalone_matches_solution()
    {
        using var temp = Copy("sdk");
        var solution = Scan(temp);
        File.Delete(Path.Combine(temp.Path, "Demo.sln"));
        var standalone = Scan(temp);
        Assert.Equal("Succeeded", standalone.Manifest.BuildStatus);
        static string[] Targets(ScanResult scan) => scan.Facts.Where(f => f.FactType == "MethodInvoked")
            .Select(f => $"{f.ProjectPath}|{f.TargetSymbol}").Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(Targets(solution));
        Assert.Equal(Targets(solution), Targets(standalone));
    }

    [Fact]
    public void Designer_is_active_removed_is_inventory_and_dynamic_is_unknown()
    {
        using var temp = Copy("sdk");
        var scan = Scan(temp);
        CodeFact Membership(string path) => Assert.Single(scan.Facts, f =>
            f.FactType == "CompilationMembership" && f.Evidence.FilePath == path);
        Assert.Equal("included", Membership("App/Caller.Designer.cs").Properties["membership"]);
        Assert.Equal("yes", Membership("App/Caller.Designer.cs").Properties["generatedName"]);
        Assert.Equal("excluded", Membership("App/Removed.cs").Properties["membership"]);
        Assert.Contains(scan.Facts, f => f.FactType == "CallEdge" && f.Evidence.FilePath == "App/Removed.cs"
            && f.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual);
        Assert.DoesNotContain(scan.Facts, f => f.Evidence.FilePath == "App/Removed.cs" && f.EvidenceTier == EvidenceTiers.Tier1Semantic);
        Assert.Contains(scan.Facts, f => f.FactType == "InvocationUnresolved" && f.Evidence.StartLine == 23);
        Assert.Contains(scan.Facts, f => f.FactType == "MethodInvoked" && f.Evidence.StartLine == 20
            && f.TargetSymbol!.Contains("MemoryStream.WriteByte(byte", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_reference_preserves_other_project_and_unknowns()
    {
        using var temp = Copy("sdk");
        File.Delete(Path.Combine(temp.Path, "Demo.sln"));
        var app = Path.Combine(temp.Path, "App", "App.csproj");
        File.WriteAllText(app, File.ReadAllText(app).Replace("../Lib/Lib.csproj", "../Missing/Missing.csproj"));
        var result = Scan(temp);
        Assert.Equal("FailedOrPartial", result.Manifest.BuildStatus);
        var rows = result.Facts.Where(f => f.FactType == "CSharpProjectCoverage").ToDictionary(f => f.ProjectPath!);
        Assert.Equal("unknown", rows["App/App.csproj"].Properties["eligible"]);
        Assert.Equal("0", rows["Lib/Lib.csproj"].Properties["semanticSites"]);
        Assert.Equal("loaded", rows["Lib/Lib.csproj"].Properties["load"]);
        var report = Reporting.MarkdownReportWriter.Build(result);
        Assert.Contains("C# project coverage", report);
        Assert.DoesNotContain(temp.Path, report);
        Assert.Contains(result.Facts, f => f.FactType == "CompilationMembership" &&
            f.Evidence.FilePath == "App/Removed.cs" && f.Properties["membership"] == "unknown");
    }

    [Fact]
    public void Reverse_discovery_and_explicit_project_selection()
    {
        using var temp = Copy("sdk");
        File.Delete(Path.Combine(temp.Path, "Demo.sln"));
        Directory.Move(Path.Combine(temp.Path, "App"), Path.Combine(temp.Path, "ZApp"));
        Assert.Equal("Succeeded", Scan(temp).Manifest.BuildStatus);
        var result = Scan(temp, "ZApp/App.csproj");
        Assert.Contains(result.Facts, f => f.FactType == "MethodInvoked" && f.TargetSymbol!.Contains("PublicLib.Tools.One"));
        Assert.DoesNotContain(result.Facts, f => f.ProjectPath == "Lib/Lib.csproj" && f.EvidenceTier == EvidenceTiers.Tier1Semantic);
    }

    [Fact]
    public void Projectless_fallback_preserves_nested_and_unicode_sites()
    {
        using var temp = Copy("broken");
        const string line = "class C { void M() { /*😀*/ F(F()); F(); } }";
        File.WriteAllText(Path.Combine(temp.Path, "Nested.cs"), line);
        var result = Scan(temp);
        var sites = result.Facts.Where(f => f.FactType == "InvocationName" && f.Evidence.FilePath == "Nested.cs").ToArray();
        Assert.Equal(3, sites.Length);
        Assert.Contains(sites, f => f.Properties["startUtf16"] == line.IndexOf("F(", StringComparison.Ordinal).ToString()
            && f.Properties["lengthUtf16"] == "6");
        Assert.Equal(4, result.Facts.Count(f => f.FactType == "CompilationMembership" && f.Properties["membership"] == "unknown"));
        Assert.Contains(result.Facts, f => f.Evidence.FilePath == "Good.cs" && f.FactType == "InvocationName");
    }

    [Fact]
    public void Alias_and_framework_spelling_resolve_to_the_same_target()
    {
        using var temp = Copy("alias");
        var calls = Scan(temp).Facts.Where(f => f.FactType == "MethodInvoked").ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Single(calls.Select(f => f.TargetSymbol).Distinct());
    }

    [Theory]
    [InlineData("Debug", "included")]
    [InlineData("Release", "excluded")]
    public void Conditional_explicit_items_and_shared_link(string configuration, string expected)
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "SolutionInfo.cs"), "class Shared {}");
        foreach (var name in new[] { "A", "B" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(temp.Path, name)).FullName;
            File.WriteAllText(Path.Combine(directory, "Local.cs"), "class Local {}");
            File.WriteAllText(Path.Combine(directory, name + ".csproj"), $$"""
                <Project>
                  <PropertyGroup><Configuration>{{configuration}}</Configuration></PropertyGroup>
                  <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk"/>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                  </PropertyGroup>
                  <ItemGroup>
                    <CompilerVisibleProperty Include="Configuration"/>
                    <Compile Include="../SolutionInfo.cs"><Link>SolutionInfo.cs</Link></Compile>
                    <Compile Include="Local.cs" Condition="'$(Configuration)' == 'Debug'"/>
                  </ItemGroup>
                  <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk"/>
                </Project>
                """);
        }
        var rows = Scan(temp).Facts.Where(f => f.FactType == "CompilationMembership").ToArray();
        Assert.Equal(2, rows.Count(f => f.Evidence.FilePath == "SolutionInfo.cs" && f.Properties["membership"] == "included"));
        Assert.Equal(2, rows.Count(f => f.Evidence.FilePath.EndsWith("Local.cs", StringComparison.Ordinal)
            && f.Properties["membership"] == expected));
    }

    [Fact]
    public void Legacy_explicit_item_retains_document_evidence_even_when_framework_is_missing()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "Legacy.csproj"), """
            <Project ToolsVersion="Current" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup><OutputType>Library</OutputType><TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion></PropertyGroup>
              <ItemGroup><Compile Include="Included.cs" /></ItemGroup>
              <Import Project="$(MSBuildToolsPath)/Microsoft.CSharp.targets" />
            </Project>
            """);
        File.WriteAllText(Path.Combine(temp.Path, "Included.cs"), "class Included {}");
        File.WriteAllText(Path.Combine(temp.Path, "Other.cs"), "class Other {}");
        var rows = Scan(temp).Facts.Where(f => f.FactType == "CompilationMembership").ToDictionary(f => f.Evidence.FilePath);
        Assert.Equal("included", rows["Included.cs"].Properties["membership"]);
        Assert.NotEqual("included", rows["Other.cs"].Properties["membership"]);
    }

    [Fact]
    public void Malformed_project_does_not_prove_exclusion()
    {
        using var temp = Copy("alias");
        File.WriteAllText(Path.Combine(temp.Path, "Example.csproj"), "<Project><");
        var result = Scan(temp);
        Assert.Equal("FailedOrPartial", result.Manifest.BuildStatus);
        Assert.Contains(result.Facts, f => f.FactType == "CompilationMembership" && f.Properties["membership"] == "unknown");
        Assert.Equal(2, result.Facts.Count(f => f.FactType == "InvocationName"));
    }
}
