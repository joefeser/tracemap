using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class VisualBasicMembershipTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Separates_active_designer_from_removed_source(bool solution)
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "App.vbproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><Compile Remove="Removed.vb"/></ItemGroup>
            </Project>
            """);
        if (solution)
            File.WriteAllText(Path.Combine(temp.Path, "Demo.sln"), """
                Microsoft Visual Studio Solution File, Format Version 12.00
                Project("{F184B08F-C81C-45F6-A57F-5ABD9991F28F}") = "App", "App.vbproj", "{EA06EE8B-1642-48EE-B3F0-5CAD14173D88}"
                EndProject
                Global
                EndGlobal
                """);
        File.WriteAllText(Path.Combine(temp.Path, "Caller.vb"), "Partial Public Class Caller\nPublic Sub Work()\nEnd Sub\nEnd Class");
        foreach (var file in new[] { "Caller.Designer.vb", "Removed.vb" })
            File.WriteAllText(Path.Combine(temp.Path, file), "Partial Public Class Caller\nPublic Sub Run()\nWork() : Work()\nEnd Sub\nEnd Class");
        var scan = ScanEngine.Scan(new ScanOptions(temp.Path, Path.Combine(temp.Path, ".tracemap"), Restore: true));
        CodeFact Row(string file) => Assert.Single(scan.Facts, f => f.FactType == "CompilationMembership"
            && f.Evidence.FilePath == file && f.ProjectPath == "App.vbproj");
        Assert.Equal("included", Row("Caller.Designer.vb").Properties["membership"]);
        Assert.Equal("yes", Row("Caller.Designer.vb").Properties["generatedName"]);
        Assert.Equal("excluded", Row("Removed.vb").Properties["membership"]);
        Assert.DoesNotContain(scan.Facts, f => f.Evidence.FilePath == "Removed.vb" && f.EvidenceTier == EvidenceTiers.Tier1Semantic);
        Assert.Equal(2, scan.Facts.Count(f => f.Evidence.FilePath == "Removed.vb" && f.FactType == FactTypes.InvocationName));
        Assert.Equal("no", Row("Caller.Designer.vb").Properties["analyzed"]);
        Assert.Equal("generated-name-policy", Row("Caller.Designer.vb").Properties["reason"]);
        Assert.Equal("yes", Row("Caller.vb").Properties["analyzed"]);
    }

    [Fact]
    public void Broken_project_cannot_prove_exclusion()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "Bad.vbproj"), "<Project>");
        File.WriteAllText(Path.Combine(temp.Path, "A.vb"), "Public Class A\nEnd Class");
        var scan = ScanEngine.Scan(new ScanOptions(temp.Path, Path.Combine(temp.Path, ".tracemap")));
        Assert.Contains(scan.Facts, f => f.FactType == "CompilationMembership" &&
            f.Properties["membership"] == "unknown" && f.EvidenceTier == EvidenceTiers.Tier4Unknown);
    }
}
