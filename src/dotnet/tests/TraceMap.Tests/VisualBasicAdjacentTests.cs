using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class VisualBasicAdjacentTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Retains_creation_access_and_argument_sites(bool project)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        if (project)
            File.WriteAllText(Path.Combine(repo.Path, "Check.vbproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(repo.Path, "Check.vb"), """
            Public Class Widget
                Public Property Value As Integer
                Public Sub One(x As Widget)
                End Sub
                Public Sub Check(x As Widget)
                    Dim a As New Widget() : Dim b As New Widget()
                    Dim c As New Widget()
                    Dim d As New Widget()
                    x.Value = 1 : x.Value = 1
                    x.Value = 1
                    x.Value = 1
                    One(x) : One(x)
                    One(x)
                    One(x)
                End Sub
            End Class
            """);
        var facts = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path)).Facts;
        CodeFact[] Rows(string type) => facts.Where(f => f.FactType == type).ToArray();
        void Four(string type)
        {
            var rows = Rows(type);
            Assert.Equal(4, rows.Length);
            Assert.Equal(4, rows.Select(f => f.Properties["occurrenceId"]).Distinct().Count());
        }
        Four(project ? "PropertyAccessed" : "MemberAccessName");
        if (!project) return;
        Four("ObjectCreated");
        Four("ArgumentPassed");
        Assert.Equal(Rows("MethodInvoked").Select(f => f.Properties["occurrenceId"]).Order(),
            Rows("ArgumentPassed").Select(f => f.Properties["parentOccurrenceId"]).Order());
    }
}
