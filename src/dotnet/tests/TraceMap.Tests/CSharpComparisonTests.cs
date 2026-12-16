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

    [Fact]
    public void Repeated_calls_survive_deduplication()
    {
        using var temp = Copy("sdk");
        var result = Scan(temp);
        var calls = result.Facts.Where(f => f.Evidence.FilePath == "App/Caller.cs" && f.Evidence.StartLine == 30
            && f.FactType is "InvocationName" or "MethodInvoked" or "CallEdge").ToArray();
        Assert.Equal(8, calls.Length);
        Assert.Equal(2, calls.Select(f => f.Properties["occurrenceId"]).Distinct().Count());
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
}
