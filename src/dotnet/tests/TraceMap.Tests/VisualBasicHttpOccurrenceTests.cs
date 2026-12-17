using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class VisualBasicHttpOccurrenceTests
{
    [Theory]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    [InlineData("\n", false)]
    [InlineData("\r\n", false)]
    public void Retains_http_sites_in_project_and_loose_source(string newline, bool project)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        if (project)
            File.WriteAllText(Path.Combine(repo.Path, "Check.vbproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        const string call = """http.GetAsync("https://example.invalid/test")""";
        var source = string.Join(newline, new[] {
            "Public Module M",
            " Public Sub Check(http As System.Net.Http.HttpClient)",
            $"  {call} : {call}", call, call,
            " End Sub",
            "End Module"
        });
        File.WriteAllText(Path.Combine(repo.Path, "Check.vb"), source);
        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var http = scan.Facts.Where(f => f.FactType == "HttpCallDetected").ToArray();
        Assert.Equal(4, http.Length);
        Assert.Equal(4, http.Select(f => f.Properties!["occurrenceId"]).Distinct().Count());
        if (project)
            Assert.Single(http.Select(f => f.Properties!["urlHash"]).Distinct());
        else
            Assert.All(http, f => Assert.False(f.Properties!.ContainsKey("urlHash")));
    }
}
