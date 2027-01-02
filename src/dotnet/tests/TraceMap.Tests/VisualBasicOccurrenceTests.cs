using TraceMap.Core;
using TraceMap.Storage;
using System.Globalization;
using System.Text.Json;

namespace TraceMap.Tests;

public sealed class VisualBasicOccurrenceTests
{
    [Theory]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    [InlineData("\n", false)]
    [InlineData("\r\n", false)]
    public async Task Retains_invocation_spans_in_project_and_loose_source(string newline, bool project)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        if (project)
            File.WriteAllText(Path.Combine(repo.Path, "Check.vbproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        string[] lines = [
            "Public Module M",
            " Function One(Optional x As Integer = 0) As Integer",
            "  Return x",
            " End Function",
            " Public Sub Check()",
            "  One() : One()",
            "  One()",
            "  One()",
            "  One(1) : One(2)",
            "  One(One())",
            "  One().ToString()",
            "  One(",
            "    1)",
            "  Dim s = \"é😀\" :\tOne()",
            "  Dim f As System.Func(Of Integer) = Function() One()",
            " End Sub",
            "End Module"
        ];
        var source = string.Join(newline, lines);
        File.WriteAllText(Path.Combine(repo.Path, "Check.vb"), source);
        var options = new ScanOptions(repo.Path, output.Path);
        var scan = ScanEngine.Scan(options);
        var calls = scan.Facts.Where(f => f.FactType is "InvocationName" or "MethodInvoked" or "CallEdge").ToArray();
        var edges = calls.Where(f => f.FactType == "CallEdge").ToArray();
        Assert.Equal(13, edges.Length);
        Assert.Equal(26, calls.Length);
        Assert.All(calls, f => Assert.Equal(project ? EvidenceTiers.Tier1Semantic : EvidenceTiers.Tier3SyntaxOrTextual, f.EvidenceTier));
        var sites = calls.GroupBy(f => f.Properties["occurrenceId"]).ToArray();
        Assert.Equal(13, sites.Length);
        Assert.All(sites, site => Assert.Equal(2, site.Count()));
        string Slice(CodeFact f) => source.Substring(int.Parse(f.Properties["startUtf16"], CultureInfo.InvariantCulture),
            int.Parse(f.Properties["lengthUtf16"], CultureInfo.InvariantCulture));
        string[] expected = ["One()", "One()", "One()", "One()", "One(1)", "One(2)", "One(One())", "One()",
            "One().ToString()", "One()", "One(" + newline + "    1)", "One()", "One()"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), edges.Select(Slice).Order(StringComparer.Ordinal));
        Assert.Equal(scan.Facts.Select(f => f.FactId), ScanEngine.Scan(options).Facts.Select(f => f.FactId));

        var index = Path.Combine(output.Path, "index.sqlite");
        SqliteIndexWriter.Write(index, scan.Manifest, scan.Facts);
        var json = Path.Combine(output.Path, "calls.json");
        await IndexExporter.WriteAsync(new(index, json));
        using var document = JsonDocument.Parse(File.ReadAllText(json));
        var witnesses = document.RootElement.GetProperty("callEdges").EnumerateArray()
            .Select(e => e.GetProperty("occurrenceId").GetString()).ToHashSet();
        Assert.True(witnesses.SetEquals(sites.Select(s => s.Key)));
    }

    [Theory]
    [InlineData("Missing() : Missing()", true)]
    [InlineData("One() : One() : Dim x = ", false)]
    public void Unresolved_and_recoverable_calls_retain_syntax_sites(string body, bool project)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        if (project)
            File.WriteAllText(Path.Combine(repo.Path, "Check.vbproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(repo.Path, "Check.vb"), $"Module M\nSub Check()\n{body}\nEnd Sub\nEnd Module");
        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var calls = result.Facts.Where(f => f.FactType == "CallEdge").ToArray();
        Assert.Equal(2, calls.Length);
        Assert.All(calls, f => Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, f.EvidenceTier));
        Assert.Equal(2, calls.Select(f => f.Properties["occurrenceId"]).Distinct().Count());
    }
}
