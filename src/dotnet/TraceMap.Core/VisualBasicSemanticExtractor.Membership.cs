namespace TraceMap.Core;

public static partial class VisualBasicSemanticExtractor
{
    private sealed record ProjectInputs(string Path)
    {
        internal HashSet<string> Files { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Analyzed { get; } = new(StringComparer.Ordinal);
    }

    private static void AddMemberships(List<ProjectInputs> inputs, IEnumerable<string> selected,
        IEnumerable<string> paths, List<SemanticFactCandidate> facts, List<SemanticFactCandidate> gaps,
        StringComparer comparer)
    {
        var files = paths.Order(StringComparer.Ordinal).ToArray();
        var comparison = comparer.Equals("a", "A") ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var byProject = inputs.ToLookup(p => p.Path, comparer);
        var assigned = new HashSet<string>(comparer);
        var incomplete = gaps.Select(g => g.ProjectPath).ToHashSet(comparer);
        foreach (var path in selected.Concat(inputs.Select(p => p.Path)).Distinct(comparer).Order(StringComparer.Ordinal))
        {
            var directory = Path.GetDirectoryName(path)?.Replace('\\', '/');
            var contexts = byProject[path].ToArray();
            var complete = contexts.Length > 0 && !incomplete.Contains(null) && !incomplete.Contains(path);
            foreach (var file in files)
            {
                var included = contexts.Any(p => p.Files.Contains(file));
                if (!included && !string.IsNullOrEmpty(directory) && !file.StartsWith(directory + "/", comparison))
                    continue;
                assigned.Add(file);
                var analyzed = contexts.Any(p => p.Analyzed.Contains(file));
                var state = included ? "included" : complete ? "excluded" : "unknown";
                Add(file, path, state, analyzed, included
                    ? analyzed ? "workspace-document" : IsCompilerGeneratedDocument(file) ? "generated-name-policy" : "document-unavailable"
                    : complete ? "absent-from-loaded-document-set" : "incomplete-workspace");
            }
        }
        foreach (var file in files.Where(file => !assigned.Contains(file)))
            Add(file, null, "unknown", false, "no-evaluated-owner");

        void Add(string file, string? project, string state, bool analyzed, string reason)
        {
            var unknown = state == "unknown";
            facts.Add(new SemanticFactCandidate("CompilationMembership",
                unknown ? "vb.workspace.unknown.v1" : "vb.workspace.membership.v1",
                unknown ? EvidenceTiers.Tier4Unknown : EvidenceTiers.Tier2Structural,
                new EvidenceSpan(file, 1, 1, null, "VisualBasicSemanticExtractor", ScannerVersions.VisualBasicSemanticExtractor),
                ProjectPath: project, Properties: new Dictionary<string, string>
                {
                    ["membership"] = state, ["reason"] = reason,
                    ["generatedName"] = IsCompilerGeneratedDocument(file) ? "yes" : "no",
                    ["analyzed"] = analyzed ? "yes" : "no"
                }));
        }
    }
}
