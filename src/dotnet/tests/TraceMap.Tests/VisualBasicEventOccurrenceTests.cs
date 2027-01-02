using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceMap.Core;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class VisualBasicEventOccurrenceTests
{
    [Theory]
    [InlineData(true, "\n")]
    [InlineData(false, "\n")]
    [InlineData(true, "\r\n")]
    [InlineData(false, "\r\n")]
    public async Task Event_witnesses_preserve_each_statement(bool project, string newline)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        if (project)
            File.WriteAllText(Path.Combine(repo.Path, "Events.vbproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        string[] operations = ["AddHandler x.Changed, AddressOf Handle",
            "RemoveHandler x.Changed, AddressOf Handle", "RaiseEvent Changed()"];
        var lines = new List<string> { "Public Class E", "Public Event Changed()", "Sub Handle()", "End Sub",
            "Sub Wire(x As E)", "Dim text = \"😀é\"" };
        foreach (var operation in operations)
            lines.AddRange([$"{operation} :\t{operation}", operation, operation]);
        lines.AddRange(["End Sub", "End Class"]);
        var source = string.Join(newline, lines);
        File.WriteAllText(Path.Combine(repo.Path, "Events.vb"), source);
        var options = new ScanOptions(repo.Path, output.Path);
        var scan = ScanEngine.Scan(options);
        var events = scan.Facts.Where(f => f.FactType is FactTypes.VisualBasicEventBindingDeclared or FactTypes.VisualBasicEventRaised).ToArray();
        Assert.Equal(12, events.Length);
        Assert.Equal(12, events.Select(f => f.Properties["occurrenceId"]).Distinct().Count());
        Assert.All(events, f => Assert.Equal(project ? EvidenceTiers.Tier1Semantic : EvidenceTiers.Tier3SyntaxOrTextual, f.EvidenceTier));
        var slices = events.Select(f => source.Substring(int.Parse(f.Properties["startUtf16"], CultureInfo.InvariantCulture),
            int.Parse(f.Properties["lengthUtf16"], CultureInfo.InvariantCulture))).ToArray();
        foreach (var operation in operations)
            Assert.Equal(4, slices.Count(s => s == operation));
        Assert.Equal(scan.Facts.Select(f => f.FactId), ScanEngine.Scan(options).Facts.Select(f => f.FactId));

        var ndjson = Path.Combine(output.Path, "facts.ndjson");
        var index = Path.Combine(output.Path, "index.sqlite");
        await JsonlFactWriter.WriteAsync(ndjson, events);
        SqliteIndexWriter.Write(index, scan.Manifest, events);
        var expected = events.ToDictionary(f => f.FactId, f => f.Properties["occurrenceId"]);
        var pending = expected.Keys.ToHashSet();
        foreach (var line in File.ReadLines(ndjson))
        {
            using var fact = JsonDocument.Parse(line);
            var root = fact.RootElement;
            Assert.True(pending.Remove(root.GetProperty("factId").GetString()!));
            Assert.Equal(expected[root.GetProperty("factId").GetString()!],
                root.GetProperty("properties").GetProperty("occurrenceId").GetString());
        }
        Assert.Empty(pending);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = index, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT fact_id, json_extract(properties_json, '$.occurrenceId') FROM facts";
        using var rows = command.ExecuteReader();
        var remaining = expected.Keys.ToHashSet();
        while (rows.Read())
        {
            Assert.True(remaining.Remove(rows.GetString(0)));
            Assert.Equal(expected[rows.GetString(0)], rows.GetString(1));
        }
        Assert.Empty(remaining);
    }
}
