using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class VisualBasicClosureTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Reference_loads_each_selected_project_once(bool missing, bool solution)
    {
        using var temp = new TempDirectory();
        var app = Directory.CreateDirectory(Path.Combine(temp.Path, "App")).FullName;
        var lib = Directory.CreateDirectory(Path.Combine(temp.Path, "Lib")).FullName;
        const string start = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>""";
        File.WriteAllText(Path.Combine(lib, "Lib.vbproj"), start + "</Project>");
        File.WriteAllText(Path.Combine(lib, "Library.vb"), "Public Class Library\nPublic Shared Sub Work()\nEnd Sub\nEnd Class");
        var reference = missing ? "Missing" : "Lib";
        File.WriteAllText(Path.Combine(app, "App.vbproj"), start +
            $"<ItemGroup><ProjectReference Include=\"../Lib/{reference}.vbproj\"/></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(app, "Caller.vb"), "Public Class Caller\nPublic Sub Run()\nGlobal.[Lib].Library.Work()\nEnd Sub\nEnd Class");
        if (solution)
            File.WriteAllText(Path.Combine(temp.Path, "Demo.sln"), """
                Microsoft Visual Studio Solution File, Format Version 12.00
                Project("{F184B08F-C81C-45F6-A57F-5ABD9991F28F}") = "App", "App/App.vbproj", "{EA06EE8B-1642-48EE-B3F0-5CAD14173D88}"
                EndProject
                Project("{F184B08F-C81C-45F6-A57F-5ABD9991F28F}") = "Lib", "Lib/Lib.vbproj", "{8FD75D88-AEE7-4529-B7EC-4DA5EF8872B1}"
                EndProject
                Global
                EndGlobal
                """);
        var scan = ScanEngine.Scan(new ScanOptions(temp.Path, Path.Combine(temp.Path, ".tracemap"), Restore: !missing));
        Assert.Equal(missing ? "FailedOrPartial" : "Succeeded", scan.Manifest.BuildStatus);
        var projects = scan.Facts.Where(f => f.FactType == FactTypes.VisualBasicProjectObserved).ToDictionary(f => f.ProjectPath!);
        Assert.Equal(2, projects.Count);
        Assert.Equal("0", projects["Lib/Lib.vbproj"].Properties["sourceErrorDiagnosticCount"]);
        if (missing)
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.ContainsKey("diagnosticCode"));
        else
            Assert.Single(scan.Facts, f => f.FactType == FactTypes.MethodInvoked && f.ProjectPath == "App/App.vbproj"
                && f.TargetSymbol!.Contains("Library.Work", StringComparison.Ordinal));
    }
}
