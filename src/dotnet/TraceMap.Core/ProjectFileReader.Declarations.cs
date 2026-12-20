using System.Globalization;
using System.Xml.Linq;

namespace TraceMap.Core;

public static partial class ProjectFileReader
{
    // Do not infer operation from historical row shape. A version bump needs explicit reader qualification.
    public static bool IsUnqualifiedProjectReference(string factType, string ruleId, string? extractorVersion,
        IReadOnlyDictionary<string, string> properties) =>
        factType == FactTypes.PackageReferenced && ruleId == RuleIds.ProjectFile
        && (properties.GetValueOrDefault("dependencyGroup") == "PackageReference"
            || properties.GetValueOrDefault("manifestKind") is "csproj" or "vbproj")
        && (extractorVersion != "project-file/0.5.0"
            || properties.GetValueOrDefault("operation") != "Include"
            || properties.GetValueOrDefault("declarationEligibility") != "declared");

    // A project owns its own operation stream, including occurrences in shared props.
    // Read only inventory paths. Never expand expressions, evaluate guards or load SDKs.
    private sealed class DeclarationReader(string root, FileInventoryItem project, HashSet<string> paths, HashSet<string> foldedPaths)
    {
        private readonly List<PackageReferenceInfo> sites = [];
        private readonly Dictionary<string, List<PackageReferenceInfo>> active = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> visited = new(StringComparer.Ordinal);
        private bool unresolvedImport;
        private bool unsupportedDefaults;
        private static readonly HashSet<string> ImportControls = new(StringComparer.OrdinalIgnoreCase)
        {
            "ImportDirectoryBuildProps", "DirectoryBuildPropsPath", "ImportDirectoryBuildTargets", "DirectoryBuildTargetsPath",
            "ImportDirectoryPackagesProps", "DirectoryPackagesPropsPath", "DirectoryPackagesPropsFile",
            "_DirectoryBuildPropsFile", "_DirectoryBuildTargetsFile", "_DirectoryPackagesPropsFile"
        };
        private const int MaxSites = 8192;

        public List<PackageReferenceInfo> Read()
        {
            if (!TryLoadXml(Path.Combine(root, project.RelativePath), out var document, MaxProducerProjectBytes))
                return sites; // ScanEngine already reports the producer project read gap.

            var sdk = IsSdkStyle(document);
            if (sdk)
            {
                Automatic("Directory.Build.props");
                Automatic("Directory.Packages.props");
            }
            Visit(document, project.RelativePath, "");
            if (sdk) Automatic("Directory.Build.targets");

            if (unresolvedImport || unsupportedDefaults)
                foreach (var site in sites)
                    site.Reason ??= unsupportedDefaults ? "unsupported-defaults" : "unresolved-import";
            return sites;
        }

        private void Automatic(string file)
        {
            for (var dir = Path.GetDirectoryName(project.RelativePath); dir != null; dir = Path.GetDirectoryName(dir))
            {
                var path = Path.Combine(dir, file).Replace('\\', '/');
                // A case-insensitive volume can find an import whose spelling is not
                // in the exact inventory. Let Import report the gap, never read an alias.
                if (!paths.Contains(path) && !(foldedPaths.Contains(path) && File.Exists(Path.Combine(root, path))))
                    continue;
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
                if (element.Parent?.Name.LocalName == "PropertyGroup" && ImportControls.Contains(kind))
                {
                    unresolvedImport = true;
                    Add(path, GetLine(element), GetLine(element), "Import", "", "unresolved-import", "");
                }
                if (kind != "Import" && !kind.Equals("PackageReference", StringComparison.OrdinalIgnoreCase)
                    && !kind.Equals("GlobalPackageReference", StringComparison.OrdinalIgnoreCase)) continue;
                var guards = Guards(element, inherited);
                if (kind == "Import")
                {
                    // VB uses ItemGroup/Import for namespace items, not project file directives.
                    var owner = element.Parent?.Name.LocalName == "ImportGroup" ? element.Parent.Parent : element.Parent;
                    if (owner != document.Root || owner?.Name.LocalName != "Project")
                        continue;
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
            var global = element.Name.LocalName.Equals("GlobalPackageReference", StringComparison.OrdinalIgnoreCase);
            var defaults = element.Parent?.Name.LocalName == "ItemDefinitionGroup";
            unsupportedDefaults |= defaults;
            var grouped = element.Parent?.Name.LocalName == "ItemGroup"
                && element.Ancestors().Skip(1).All(a => a.Name.LocalName is "Project" or "Choose" or "When" or "Otherwise");
            var ambiguous = element.Elements().Any(child => child.Attribute("Condition") != null)
                || element.Elements().Select(child => child.Name.LocalName)
                    .Concat(element.Attributes().Select(attribute => attribute.Name.LocalName))
                    .GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1);
            var exclude = Metadata(element, "ExcludeAssets");
            var include = Metadata(element, "IncludeAssets");
            var restricted = ambiguous || exclude != null && !string.Equals(exclude, "none", StringComparison.OrdinalIgnoreCase)
                || include != null && (!SafeAssets(include) || include.Split(';', StringSplitOptions.TrimEntries)
                    .Contains("none", StringComparer.OrdinalIgnoreCase))
                || element.Attribute("Exclude") != null;
            foreach (var id in ids)
            {
                if (sites.Count >= MaxSites) { Limit(path, line); return; }
                var reason = defaults ? "unsupported-defaults" : id.Length == 0 ? "unresolved-identity" : global ? "global" : !grouped ? "unsupported-context"
                    : guards.Length > 0 ? "guarded" : ambiguous ? "conditional-or-repeated-metadata"
                    : operation != "Include" ? "modification" : restricted ? "asset-filter" : null;
                Add(path, line, end, operation, id, reason, guards, element);
                if (global || defaults) continue;
                if (reason == null)
                {
                    if (!active.TryGetValue(id, out var declarations)) active[id] = declarations = [];
                    declarations.Add(sites[^1]);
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

        private void Add(string path, int line, int end, string operation, string id, string? reason,
            string guards, XElement? element = null)
        {
            var group = element == null ? operation
                : element.Name.LocalName.Equals("PackageReference", StringComparison.OrdinalIgnoreCase)
                    ? "PackageReference" : "GlobalPackageReference";
            var version = Metadata(element, "Version");
            var versionOverride = Metadata(element, "VersionOverride");
            var site = new PackageReferenceInfo(project.RelativePath, id, LiteralVersion(version), line,
                project.Kind == "VisualBasicProject" ? "vbproj" : "csproj", group,
                "unknown", null, LiteralVersion(versionOverride), end) { Origin = path, Reason = reason };
            if (version != null && site.Version == null) site.Metadata["versionStatus"] = "unknown";
            if (versionOverride != null && site.VersionOverride == null) site.Metadata["versionOverrideStatus"] = "unknown";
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
        }

        private static string? LiteralVersion(string? value) =>
            value != null && IsSafeNuGetResolvedVersion(value) ? value : null;

        private static bool SafeAssets(string value) =>
            value.Length <= 128 && value.Split(';', StringSplitOptions.TrimEntries)
                .All(asset => asset.ToLowerInvariant() is "all" or "none" or "compile" or "runtime" or "contentfiles"
                    or "build" or "buildmultitargeting" or "buildtransitive" or "analyzers" or "native");

        private static string? Metadata(XElement? element, string name) =>
            element?.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim()
            ?? element?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim();
    }
}
