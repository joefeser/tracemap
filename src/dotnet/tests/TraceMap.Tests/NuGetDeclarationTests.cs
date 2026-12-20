using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class NuGetDeclarationTests
{
    private static ScanResult Scan(string root)
    {
        File.WriteAllText(Path.Combine(root, "Fixture.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00\nGlobal\nEndGlobal\n");
        return ScanEngine.Scan(new ScanOptions(root, Path.Combine(root, ".tracemap"), SolutionPaths: ["Fixture.sln"]));
    }

    [Theory]
    [InlineData("csproj")]
    [InlineData("vbproj")]
    public void Legacy_consumer_sees_only_surviving_includes(string extension)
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
}
