using System.Globalization;
using System.Xml.Linq;

namespace TraceMap.Core;

public static partial class ProjectFileReader
{
    // Do not infer operation from historical row shape. A version bump needs explicit reader qualification.
    public static bool IsUnqualifiedProjectReference(string factType, string ruleId, string? extractorVersion,
        IReadOnlyDictionary<string, string> properties) =>
        factType == FactTypes.PackageReferenced && ruleId == RuleIds.ProjectFile
        && properties.GetValueOrDefault("dependencyGroup") == "PackageReference"
        && (extractorVersion != "project-file/0.5.0"
            || properties.GetValueOrDefault("operation") != "Include"
            || properties.GetValueOrDefault("declarationEligibility") != "declared");

    // A project owns its own operation stream, including occurrences in shared props.
    // Read only inventory paths. Never expand expressions, evaluate guards or load SDKs.
    private sealed class DeclarationReader(string root, FileInventoryItem project, HashSet<string> paths)
    {
        private readonly List<PackageReferenceInfo> sites = [];
        private readonly Dictionary<string, List<PackageReferenceInfo>> active = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> visited = new(StringComparer.Ordinal);
        private bool unresolvedImport;
        private const int MaxSites = 8192;

        public List<PackageReferenceInfo> Read()
        {
            if (!TryLoadXml(Path.Combine(root, project.RelativePath), out var document, MaxProducerProjectBytes))
                return sites; // ScanEngine already reports the producer project read gap.

            var sdk = document.Root?.Attribute("Sdk") != null || document.Root?.Element("Sdk") != null;
            if (sdk)
            {
                Automatic("Directory.Build.props");
                Automatic("Directory.Packages.props");
            }
            Visit(document, project.RelativePath, "");
            if (sdk) Automatic("Directory.Build.targets");

            if (unresolvedImport)
                foreach (var site in sites)
                    site.Reason ??= "unresolved-import";
            return sites;
        }

        private void Automatic(string file)
        {
            for (var dir = Path.GetDirectoryName(project.RelativePath); dir != null; dir = Path.GetDirectoryName(dir))
            {
                var path = Path.Combine(dir, file).Replace('\\', '/');
                if (!paths.Contains(path)) continue;
                Import(path, project.RelativePath, 1, "");
                return;
            }
        }

        private void Import(string path, string source, int line, string guards)
        {
            if (paths.Contains(path) && visited.Count < 64 && visited.Add(path)
                && TryLoadXml(Path.Combine(root, path), out var document, MaxProducerProjectBytes))
            {
                Visit(document, path, guards);
                return;
            }
            unresolvedImport = true;
            Add(source, line, line, "Import", "", "unresolved-import", guards);
        }

        private void Visit(XDocument document, string path, string inherited)
        {
            foreach (var element in document.Descendants())
            {
                if (sites.Count >= MaxSites)
                {
                    Limit(path, GetLine(element));
                    return;
                }
                var kind = element.Name.LocalName;
                if (kind is not ("Import" or "PackageReference" or "GlobalPackageReference")) continue;
                var guards = Guards(element, inherited);
                if (kind == "Import")
                {
                    var literal = element.Attribute("Project")?.Value.Trim().Replace('\\', '/');
                    var target = "";
                    if (!string.IsNullOrEmpty(literal) && literal.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '/' or ' ')
                        && !Path.IsPathRooted(literal) && element.Attribute("Sdk") == null)
                    {
                        target = Path.GetRelativePath(root, Path.Combine(root, Path.GetDirectoryName(path)!, literal)).Replace('\\', '/');
                    }
                    Import(target, path, GetLine(element), guards);
                    continue;
                }
                Item(element, path, guards);
            }
        }

        private void Limit(string path, int line)
        {
            unresolvedImport = true;
            if (sites.Count == MaxSites) Add(path, line, line, "Unknown", "", "operation-limit", "");
        }

        private static string Guards(XElement element, string inherited)
        {
            var parts = new List<string>();
            if (inherited.Length > 0) parts.Add("Import");
            foreach (var parent in element.AncestorsAndSelf().Reverse())
            {
                var name = parent.Name.LocalName;
                if (parent.Attribute("Condition") is { } condition)
                    parts.Add((name is "Project" or "ItemGroup" or "PackageReference" or "GlobalPackageReference"
                        or "Import" or "ImportGroup" or "When" ? name : "Other")
                        + (condition.Value.Contains("$(TargetFramework)", StringComparison.OrdinalIgnoreCase) ? ":tfm" : ":condition"));
                else if (name is "Choose" or "When" or "Otherwise" or "Target") parts.Add(name);
                if (parts.Count == 8) break;
            }
            return string.Join("/", parts);
        }

        private void Item(XElement element, string path, string guards)
        {
            var operations = element.Attributes().Where(a => a.Name == "Include" || a.Name == "Update" || a.Name == "Remove").ToArray();
            var operation = operations.Length == 1 ? operations[0].Name.LocalName : "Unknown";
            var value = operations.Length == 1 ? operations[0].Value : "";
            var ids = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (ids.Length == 0 || !ids.All(IsSafeNuGetPackageId)) ids = [""];
            var line = GetLine(element);
            var end = element.DescendantsAndSelf().SelectMany(e => e.Attributes().Cast<XObject>().Append(e)).Max(GetLine);
            var global = element.Name.LocalName == "GlobalPackageReference";
            var grouped = element.Parent?.Name.LocalName == "ItemGroup"
                && element.Ancestors().Skip(1).All(a => a.Name.LocalName is "Project" or "Choose" or "When" or "Otherwise");
            var ambiguous = element.Elements().Any(child => child.Attribute("Condition") != null)
                || element.Elements().GroupBy(child => child.Name.LocalName, StringComparer.OrdinalIgnoreCase)
                    .Any(group => group.Count() > 1 || element.Attribute(group.Key) != null);
            var exclude = Metadata(element, "ExcludeAssets");
            var include = Metadata(element, "IncludeAssets");
            var restricted = ambiguous || exclude != null && !string.Equals(exclude, "none", StringComparison.OrdinalIgnoreCase)
                || include != null && (!SafeAssets(include) || include.Split(';', StringSplitOptions.TrimEntries)
                    .Contains("none", StringComparer.OrdinalIgnoreCase))
                || element.Attribute("Exclude") != null;
            foreach (var id in ids)
            {
                if (sites.Count >= MaxSites) { Limit(path, line); return; }
                var reason = id.Length == 0 ? "unresolved-identity" : global ? "global" : !grouped ? "unsupported-context"
                    : guards.Length > 0 ? "guarded" : ambiguous ? "conditional-or-repeated-metadata"
                    : operation != "Include" ? "modification" : restricted ? "asset-filter" : null;
                var site = Add(path, line, end, operation, id, reason, guards, element);
                if (global) continue;
                if (reason == null)
                {
                    if (!active.TryGetValue(id, out var declarations)) active[id] = declarations = [];
                    declarations.Add(site);
                }
                else if (operation is "Remove" or "Unknown" || operation == "Update" && restricted)
                {
                    // Uncertain removals and filtering Updates can invalidate earlier declarations only.
                    var why = operation == "Remove" && reason == "modification" ? "removed" : "possible-removal-or-filter";
                    if (id.Length == 0)
                    {
                        foreach (var declaration in active.Values.SelectMany(items => items)) declaration.Reason = why;
                        active.Clear();
                    }
                    else if (active.Remove(id, out var declarations))
                        foreach (var declaration in declarations) declaration.Reason = why;
                }
            }
        }

        private PackageReferenceInfo Add(string path, int line, int end, string operation, string id, string? reason,
            string guards, XElement? element = null)
        {
            var site = new PackageReferenceInfo(project.RelativePath, id, Metadata(element, "Version"), line,
                project.Kind == "VisualBasicProject" ? "vbproj" : "csproj", element?.Name.LocalName ?? operation,
                "unknown", null, Metadata(element, "VersionOverride"), end) { Origin = path, Reason = reason };
            site.Metadata["operation"] = operation;
            site.Metadata["operationOrder"] = sites.Count.ToString(CultureInfo.InvariantCulture);
            if (guards.Length > 0) site.Metadata["guards"] = guards;
            foreach (var name in new[] { "IncludeAssets", "ExcludeAssets", "PrivateAssets" })
            {
                if (Metadata(element, name) is not { } value) continue;
                var key = char.ToLowerInvariant(name[0]) + name[1..];
                site.Metadata[key] = SafeAssets(value) ? value : "unknown";
            }
            sites.Add(site);
            return site;
        }

        private static bool SafeAssets(string value) =>
            value.Length <= 128 && value.Split(';', StringSplitOptions.TrimEntries)
                .All(asset => asset.ToLowerInvariant() is "all" or "none" or "compile" or "runtime" or "contentfiles"
                    or "build" or "buildmultitargeting" or "buildtransitive" or "analyzers" or "native");

        private static string? Metadata(XElement? element, string name) =>
            element?.Attribute(name)?.Value.Trim() ?? element?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
    }
}
