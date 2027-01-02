using System.Globalization;
using Microsoft.CodeAnalysis;

namespace TraceMap.Core;

internal sealed class CSharpProjectSnapshot
{
    internal const string Rule = "csharp.workspace.membership.v1";
    internal const string UnknownRule = "csharp.workspace.unknown.v1";
    private readonly string projectPath;
    private readonly string target;
    private readonly string configuration;
    private readonly HashSet<string> inputs = new(StringComparer.Ordinal);
    private readonly HashSet<string> bound = new(StringComparer.Ordinal);
    private readonly HashSet<string> unresolved = new(StringComparer.Ordinal);
    internal HashSet<string> Analyzed { get; } = new(StringComparer.Ordinal);

    internal CSharpProjectSnapshot(string path, Project project)
    {
        projectPath = path;
        var options = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
        string Property(string key) => options.TryGetValue("build_property." + key, out var value)
            && value.Length is > 0 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
                ? value : "unknown";
        target = Property("TargetFramework");
        configuration = Property("Configuration");
    }

    internal void Record(string path, List<SemanticFactCandidate> retained, int first)
    {
        inputs.Add(path);
        for (var i = first; i < retained.Count; i++)
        {
            var fact = retained[i];
            if (fact.Properties?.GetValueOrDefault("occurrenceId") is not string id) continue;
            retained[i] = fact with
            {
                Properties = new Dictionary<string, string>(fact.Properties!, StringComparer.Ordinal)
                {
                    ["targetFramework"] = target,
                    ["configuration"] = configuration
                }
            };
            if (fact.FactType == FactTypes.MethodInvoked) bound.Add(id);
            if (fact.FactType == "InvocationUnresolved") unresolved.Add(id);
        }
    }

    private static EvidenceSpan Span(string path) =>
        new(path, 1, 1, null, "CSharpSemanticExtractor", ScannerVersions.CSharpSemanticExtractor);

    internal static IEnumerable<CodeFact> Summarize(ScanManifest manifest, IReadOnlyList<FileInventoryItem> inventory,
        SemanticExtractionResult result, IEnumerable<CodeFact> syntax, StringComparer pathComparer)
    {
        var files = inventory.Where(i => FileInventory.IsCSharpKind(i.Kind)).Select(i => i.RelativePath).ToArray();
        var calls = syntax.Where(f => f.FactType == FactTypes.InvocationName && f.Properties.ContainsKey("occurrenceId"))
            .ToLookup(f => f.Evidence.FilePath, f => f.Properties["occurrenceId"], StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        var workspace = result.GapFacts.Where(g => g.ProjectPath is null).ToArray();
        static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
        static string Reason(IEnumerable<SemanticFactCandidate> gaps) => gaps
            .OrderBy(g => g.Evidence.FilePath, StringComparer.Ordinal).ThenBy(g => g.Evidence.StartLine)
            .Select(g => g.Properties?.GetValueOrDefault("diagnosticId") ?? g.Properties?.GetValueOrDefault("diagnosticCode") ?? "unknown")
            .FirstOrDefault() ?? "none";

        CodeFact Membership(string file, string? project, CSharpProjectSnapshot? snapshot, string state, string reason) =>
            FactFactory.Create(manifest, "CompilationMembership", state == "unknown" ? UnknownRule : Rule,
                state == "unknown" ? EvidenceTiers.Tier4Unknown : EvidenceTiers.Tier2Structural, Span(file), project,
                properties: new Dictionary<string, string>
                {
                    ["membership"] = state, ["reason"] = reason,
                    ["targetFramework"] = snapshot?.target ?? "unknown",
                    ["configuration"] = snapshot?.configuration ?? "unknown",
                    ["generatedName"] = CSharpSemanticExtractor.IsGeneratedSource(file) ? "yes" : "no",
                    ["analyzed"] = snapshot?.Analyzed.Contains(file) == true ? "yes" : "no"
                });

        // Inventory comes first so matching workspace aliases use the on-disk spelling.
        var projects = result.Projects.ToLookup(p => p.projectPath, pathComparer);
        var byProject = result.GapFacts.ToLookup(g => g.ProjectPath, pathComparer);
        var paths = inventory.Where(i => i.Kind == "Project").Select(i => i.RelativePath)
            .Concat(result.Projects.Select(p => p.projectPath)).Distinct(pathComparer);
        var comparison = pathComparer.Equals("a", "A") ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var path in paths)
        {
            var gaps = byProject[path].ToArray();
            var directory = Path.GetDirectoryName(path)?.Replace('\\', '/');
            foreach (var snapshot in projects[path].DefaultIfEmpty())
            {
                var loaded = snapshot != null && gaps.Length == 0;
                var complete = loaded && workspace.Length == 0;
                var sites = new HashSet<string>(StringComparer.Ordinal);
                foreach (var file in files)
                {
                    if (snapshot?.inputs.Contains(file) == true)
                    {
                        assigned.Add(file);
                        sites.UnionWith(calls[file]);
                        yield return Membership(file, path, snapshot, "included", "workspace-document");
                    }
                    else if (string.IsNullOrEmpty(directory) || file.StartsWith(directory + "/", comparison))
                    {
                        assigned.Add(file);
                        yield return Membership(file, path, snapshot, complete ? "excluded" : "unknown",
                            complete ? "absent-from-loaded-document-set" : "incomplete-workspace");
                    }
                }
                var unassessed = sites.Count(id => snapshot != null && !snapshot.bound.Contains(id) && !snapshot.unresolved.Contains(id));
                yield return FactFactory.Create(manifest, "CSharpProjectCoverage", complete ? Rule : UnknownRule,
                    complete ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier4Unknown, Span(path), path,
                    properties: new Dictionary<string, string>
                    {
                        ["load"] = snapshot == null ? "unavailable" : loaded ? "loaded" : "partial",
                        ["targetFramework"] = snapshot?.target ?? "unknown", ["configuration"] = snapshot?.configuration ?? "unknown",
                        ["eligible"] = complete ? Count(snapshot!.inputs.Count) : "unknown",
                        ["analyzed"] = snapshot == null ? "unknown" : Count(snapshot.inputs.Count(snapshot.Analyzed.Contains)),
                        ["syntaxSites"] = snapshot == null ? "unknown" : Count(sites.Count),
                        ["semanticSites"] = snapshot == null ? "unknown" : Count(snapshot.bound.Count),
                        ["unknownSites"] = snapshot == null ? "unknown" : Count(snapshot.unresolved.Count),
                        ["unassessed"] = snapshot == null ? "unknown" : Count(unassessed),
                        ["diagnostic"] = Reason(gaps), ["workspaceDiagnostic"] = Reason(workspace)
                    });
            }
        }
        foreach (var file in files.Where(file => !assigned.Contains(file)))
            yield return Membership(file, null, null, "unknown", "no-evaluated-owner");
    }
}
