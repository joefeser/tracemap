using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TraceMap.Core;

/// <summary>
/// Establishes static project references, static file inclusion, project purpose/eligibility,
/// explicit scoped SQL ownership mappings, and stable migration-set identities before provider
/// attribution. Never executes repository SQL, never loads MSBuild SDKs, never reads outside
/// the scan root, and never promotes directory proximity or candidate edges into proven ownership.
/// </summary>
public static partial class ProjectOwnershipExtractor
{
    public const string ContractVersion = "sql-ownership/v1";
    public const string ManifestFileName = "tracemap-sql-ownership.json";
    public const string SidecarSuffix = ".tracemap-sql-ownership.json";

    private const long MaxInputBytes = 1024 * 1024;
    private const int MaxImportFiles = 64;
    private const int MaxItemsPerProject = 8192;

    private const string ReferenceLimitation =
        "Static project-to-project reference declaration only; separate from file inclusion and never proves SQL file ownership, build success, or runtime dependency loading.";
    private const string MembershipLimitation =
        "Static project file inclusion/modification evidence only; does not evaluate MSBuild SDK default globs, custom targets, expressions, or build-time file generation.";
    private const string PurposeLimitation =
        "Static project purpose and hint eligibility only; does not prove runtime deployment role, test execution, or production usage.";
    private const string OwnershipLimitation =
        "Static project and migration-set ownership evidence only; nearest directory, single project, solution, startup project, project references, and MigrationsAssembly alone remain candidates and never prove ownership.";
    private const string GapLimitation =
        "Static project or SQL ownership evidence is partial, ambiguous, conflicting, or unavailable; ownership remains unresolved.";

    private static readonly HashSet<string> MembershipItemElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "Build", "PreDeploy", "PostDeploy", "None", "Content", "EmbeddedResource", "AdditionalFiles"
    };

    private static readonly HashSet<string> TestFrameworkPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "xunit", "xunit.core", "xunit.v3", "nunit", "mstest.testframework", "mstest.sdk", "mstest"
    };

    private static readonly HashSet<string> ManifestRootKeys = new(StringComparer.Ordinal)
    {
        "schemaVersion", "mappings"
    };

    private static readonly HashSet<string> ManifestMappingKeys = new(StringComparer.Ordinal)
    {
        "ownerProject", "migrationSetId", "sqlPaths", "sqlDirectories", "recursive", "engineFamily"
    };

    private static readonly HashSet<string> SidecarRootKeys = new(StringComparer.Ordinal)
    {
        "schemaVersion", "ownerProject", "migrationSetId", "engineFamily"
    };

    // Declaration-only closed engine vocabulary for sql-ownership/v1 intent mappings.
    // Declaring an engine family never adds dedicated dialect parsing for non-PostgreSQL dialects.
    internal static readonly HashSet<string> OwnershipIntentEngineFamilies = new(StringComparer.Ordinal)
    {
        "postgresql", "sqlserver", "sqlite", "mysql", "oracle", "unknown"
    };

    private static readonly HashSet<string> ImportControls = new(StringComparer.OrdinalIgnoreCase)
    {
        "ImportDirectoryBuildProps", "DirectoryBuildPropsPath", "ImportDirectoryBuildTargets", "DirectoryBuildTargetsPath"
    };

    public static IReadOnlyList<CodeFact> Extract(
        string repoPath,
        ScanManifest manifest,
        IEnumerable<FileInventoryItem> inventory,
        IReadOnlyList<CodeFact> existingFacts)
    {
        var root = Path.GetFullPath(repoPath);
        var items = inventory.OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
        var projects = items
            .Where(item => item.Kind is "Project" or "VisualBasicProject" or "SqlProject")
            .ToArray();
        var sqlFiles = items
            .Where(item => item.Kind == "Sql")
            .ToArray();
        var solutions = items
            .Where(item => item.Kind == "Solution")
            .ToArray();

        if (projects.Length == 0 && sqlFiles.Length == 0)
            return [];

        var allInventoryExact = items.Select(item => item.RelativePath).ToHashSet(StringComparer.Ordinal);
        var allInventoryFolded = items
            .GroupBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(i => i.RelativePath).OrderBy(p => p, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);
        var propsAndTargetsExact = items
            .Where(item => item.Kind is "MSBuildProps" or "MSBuildTargets")
            .Select(item => item.RelativePath)
            .ToHashSet(StringComparer.Ordinal);
        var propsAndTargetsFolded = propsAndTargetsExact.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var projectSetExact = projects.Select(p => p.RelativePath).ToHashSet(StringComparer.Ordinal);
        var projectSetFolded = projects
            .GroupBy(p => p.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(p => p.RelativePath).OrderBy(x => x, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);
        var sqlSetExact = sqlFiles.Select(s => s.RelativePath).ToHashSet(StringComparer.Ordinal);
        var sqlSetFolded = sqlFiles
            .GroupBy(s => s.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(s => s.RelativePath).OrderBy(x => x, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);

        var facts = new List<CodeFact>();

        // Index existing qualified/unqualified NuGet facts by project so we reuse #1026 evidence.
        var directPackagesByProject = existingFacts
            .Where(f => f.FactType == FactTypes.PackageReferenced
                && f.RuleId == RuleIds.ProjectFile
                && !ProjectFileReader.IsUnqualifiedProjectReference(f.FactType, f.RuleId, f.Evidence.ExtractorVersion, f.Properties)
                && !string.IsNullOrWhiteSpace(f.ProjectPath))
            .GroupBy(f => f.ProjectPath!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var unqualifiedOpsByProject = existingFacts
            .Where(f => f.FactType == FactTypes.NuGetPackageOperation
                && f.RuleId == RuleIds.ProjectFile
                && !string.IsNullOrWhiteSpace(f.ProjectPath))
            .GroupBy(f => f.ProjectPath!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var targetFrameworksByProject = existingFacts
            .Where(f => f.FactType == FactTypes.TargetFrameworkDeclared && !string.IsNullOrWhiteSpace(f.ProjectPath))
            .GroupBy(f => f.ProjectPath!, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(f => f.TargetSymbol ?? f.Properties.GetValueOrDefault("targetFramework") ?? string.Empty)
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(v => v, StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.Ordinal);

        var projectStates = new Dictionary<string, ProjectAnalysisState>(StringComparer.Ordinal);
        var resolvedProjectRefs = new List<(string SourceProject, string TargetProject)>();

        // 1. Inspect every .csproj, .vbproj, and .sqlproj statically.
        foreach (var project in projects)
        {
            var projectKind = project.Kind switch
            {
                "VisualBasicProject" => "vbproj",
                "SqlProject" => "sqlproj",
                _ => "csproj"
            };
            var tfms = targetFrameworksByProject.GetValueOrDefault(project.RelativePath) ?? [];
            var state = new ProjectAnalysisState(project.RelativePath, projectKind, tfms);
            projectStates[project.RelativePath] = state;

            var reader = new ProjectDocumentInspector(
                root,
                project,
                projectKind,
                state,
                propsAndTargetsExact,
                propsAndTargetsFolded,
                projectSetExact,
                projectSetFolded,
                sqlSetExact,
                sqlSetFolded,
                sqlFiles.Length > 0);
            reader.Inspect(manifest, facts);

            // Emit surviving and audit project references.
            foreach (var pref in state.ProjectReferences)
            {
                var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["includeHash"] = pref.IncludeHash,
                    ["limitation"] = ReferenceLimitation,
                    ["ownershipImplication"] = "candidate-only",
                    ["projectKind"] = projectKind,
                    ["referenceOperation"] = pref.Operation,
                    ["referenceOrder"] = pref.Order.ToString(CultureInfo.InvariantCulture),
                    ["referenceStatus"] = pref.Status
                };
                if (!string.IsNullOrWhiteSpace(pref.TargetProjectPath))
                    props["targetProjectPath"] = pref.TargetProjectPath;
                if (!string.IsNullOrWhiteSpace(pref.Guards))
                    props["guards"] = pref.Guards;
                if (tfms.Length > 0)
                    props["targetFrameworks"] = string.Join(',', tfms);
                if (pref.PrivateAssets is not null)
                    props["privateAssets"] = pref.PrivateAssets;

                facts.Add(FactFactory.Create(
                    manifest,
                    FactTypes.ProjectReferenceDeclared,
                    RuleIds.ProjectReference,
                    pref.Status == "resolved-in-repo" && string.IsNullOrEmpty(pref.Guards) && pref.Operation == "Include" && !pref.Removed && !pref.GuardedByRemoval
                        ? EvidenceTiers.Tier2Structural
                        : EvidenceTiers.Tier4Unknown,
                    Span(pref.OriginPath, pref.StartLine, pref.EndLine),
                    projectPath: project.RelativePath,
                    sourceSymbol: project.RelativePath,
                    targetSymbol: pref.TargetProjectPath ?? $"ref-hash:{pref.IncludeHash}",
                    properties: props));

                if (pref.Status == "resolved-in-repo" && !string.IsNullOrWhiteSpace(pref.TargetProjectPath) && pref.Operation == "Include" && !pref.Removed && !pref.GuardedByRemoval)
                {
                    resolvedProjectRefs.Add((project.RelativePath, pref.TargetProjectPath!));
                }
                else if ((projectKind == "sqlproj" || sqlFiles.Length > 0)
                         && (pref.Status is "external-or-escapes-root" or "unresolved-expression" or "missing-in-repo" or "symlink-rejected"
                             || !string.IsNullOrEmpty(pref.Guards)
                             || pref.Operation == "Unknown"))
                {
                    facts.Add(ProjectGap(
                        manifest,
                        pref.OriginPath,
                        project.RelativePath,
                        pref.StartLine,
                        pref.EndLine,
                        "project-reference-" + pref.Status,
                        ("includeHash", pref.IncludeHash),
                        ("referenceOperation", pref.Operation)));
                }
            }

            // Emit file membership declarations & audit items.
            foreach (var item in state.FileMemberships)
            {
                var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["hasExclude"] = item.HasExclude ? "true" : "false",
                    ["includeHash"] = item.IncludeHash,
                    ["inclusionEligibility"] = item.Eligibility,
                    ["isLinkedFile"] = item.IsLinkedFile ? "true" : "false",
                    ["itemOperation"] = item.Operation,
                    ["itemOrder"] = item.Order.ToString(CultureInfo.InvariantCulture),
                    ["itemType"] = item.ItemType,
                    ["limitation"] = MembershipLimitation,
                    ["membershipKind"] = item.MembershipKind,
                    ["pathStatus"] = item.PathStatus,
                    ["projectKind"] = projectKind,
                    ["targetFrameworkGuarded"] = item.Guards.Contains(":tfm", StringComparison.Ordinal) ? "true" : "false"
                };
                if (!string.IsNullOrWhiteSpace(item.TargetFilePath))
                    props["targetFilePath"] = item.TargetFilePath;
                if (!string.IsNullOrWhiteSpace(item.LinkPath))
                    props["linkPath"] = item.LinkPath;
                else if (!string.IsNullOrWhiteSpace(item.LinkPathHash))
                    props["linkPathHash"] = item.LinkPathHash;
                if (!string.IsNullOrWhiteSpace(item.ExcludeStatus))
                    props["excludeStatus"] = item.ExcludeStatus;
                if (!string.IsNullOrWhiteSpace(item.Guards))
                    props["guards"] = item.Guards;
                if (tfms.Length > 0)
                    props["targetFrameworks"] = string.Join(',', tfms);

                facts.Add(FactFactory.Create(
                    manifest,
                    FactTypes.ProjectFileMembershipDeclared,
                    RuleIds.ProjectFileMembership,
                    item.Eligibility == "included" ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier4Unknown,
                    Span(item.OriginPath, item.StartLine, item.EndLine),
                    projectPath: project.RelativePath,
                    sourceSymbol: project.RelativePath,
                    targetSymbol: item.TargetFilePath ?? $"item-hash:{item.IncludeHash}",
                    contractElement: item.ItemType,
                    properties: props));

                if (item.Eligibility is "guarded" or "unresolved" or "excluded" or "update-only")
                {
                    facts.Add(ProjectGap(
                        manifest,
                        item.OriginPath,
                        project.RelativePath,
                        item.StartLine,
                        item.EndLine,
                        "project-file-membership-" + item.Eligibility,
                        ("itemType", item.ItemType),
                        ("itemOperation", item.Operation),
                        ("pathStatus", item.PathStatus),
                        ("includeHash", item.IncludeHash)));
                }
            }

            // Compute project purpose combining MSBuild properties + #1026 package facts + path/name hints.
            var directPkgs = directPackagesByProject.GetValueOrDefault(project.RelativePath) ?? [];
            var unqualifiedOps = unqualifiedOpsByProject.GetValueOrDefault(project.RelativePath) ?? [];

            var hasDirectTestSdk = directPkgs.Any(p =>
                string.Equals(p.TargetSymbol, "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Evidence.FilePath, project.RelativePath, StringComparison.Ordinal));
            var hasImportedTestSdk = directPkgs.Any(p =>
                string.Equals(p.TargetSymbol, "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(p.Evidence.FilePath, project.RelativePath, StringComparison.Ordinal));
            var hasConditionalTestSdk = unqualifiedOps.Any(p =>
                string.Equals(p.Properties.GetValueOrDefault("packageName"), "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                && p.Properties.GetValueOrDefault("reason") is "guarded" or "unresolved-import" or "conditional-or-repeated-metadata");
            var hasTestFrameworkPackage = directPkgs.Any(p =>
                p.TargetSymbol is not null && TestFrameworkPackages.Contains(p.TargetSymbol));

            var purpose = ProjectPurposeClassifier.Classify(new ProjectPurposeInput(
                project.RelativePath,
                projectKind,
                HasExplicitIsTestProjectTrue: state.HasExplicitIsTestProjectTrue,
                HasExplicitIsTestProjectFalse: state.HasExplicitIsTestProjectFalse,
                HasImportedIsTestProjectTrue: state.HasImportedIsTestProjectTrue,
                HasImportedIsTestProjectFalse: state.HasImportedIsTestProjectFalse,
                HasConditionalIsTestProject: state.HasConditionalIsTestProject,
                HasUnresolvedPurposeImports: state.HasUnresolvedImport,
                HasDirectTestSdk: hasDirectTestSdk,
                HasImportedTestSdk: hasImportedTestSdk,
                HasConditionalTestSdk: hasConditionalTestSdk,
                HasTestFrameworkPackage: hasTestFrameworkPackage));

            var purposeProps = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["hasPurposeConflict"] = purpose.HasConflict ? "true" : "false",
                ["hasPurposeUncertainty"] = purpose.HasUncertainty ? "true" : "false",
                ["limitation"] = PurposeLimitation,
                ["productionHintEligibility"] = purpose.ProductionHintEligibility,
                ["projectKind"] = projectKind,
                ["projectPath"] = project.RelativePath,
                ["projectPurpose"] = purpose.ProjectPurpose,
                ["purposeBasis"] = purpose.PurposeBasis,
                ["purposeSignals"] = string.Join(',', purpose.PurposeSignals)
            };
            if (tfms.Length > 0)
                purposeProps["targetFrameworks"] = string.Join(',', tfms);
            if (projectKind == "sqlproj")
            {
                purposeProps["dspStatus"] = state.DspStatus;
                purposeProps["dspFamily"] = state.DspFamily;
                if (!string.IsNullOrWhiteSpace(state.SafeDsp))
                    purposeProps["dsp"] = state.SafeDsp;
                else if (!string.IsNullOrWhiteSpace(state.DspHash))
                    purposeProps["dspHash"] = state.DspHash;
            }

            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.ProjectPurposeDeclared,
                RuleIds.ProjectPurpose,
                purpose.EvidenceTier,
                Span(project.RelativePath, 1, 1),
                projectPath: project.RelativePath,
                targetSymbol: purpose.ProjectPurpose,
                properties: purposeProps));

            foreach (var gapKind in purpose.GapKinds)
            {
                facts.Add(ProjectGap(
                    manifest,
                    project.RelativePath,
                    project.RelativePath,
                    1,
                    1,
                    gapKind,
                    ("purposeSignals", string.Join(',', purpose.PurposeSignals))));
            }
        }

        if (sqlFiles.Length == 0)
        {
            return SortFacts(facts);
        }

        // 2. Collect candidate-only signals: .sln membership + first-project startup, startup Exe/Web, MigrationsAssembly literals.
        var (solutionProjects, solutionStartupProjects) = ReadSolutions(root, solutions, projectSetExact, projectSetFolded);
        var migrationsAssemblyTargets = ReadMigrationsAssemblyHints(root, items, projectStates.Keys);

        // 3. Parse explicit scoped ownership mappings (tracemap-sql-ownership.json and *.sql.tracemap-sql-ownership.json).
        var explicitMappingsBySql = new Dictionary<string, List<ExplicitOwnershipClaim>>(StringComparer.Ordinal);
        var invalidIntentBySql = new HashSet<string>(StringComparer.Ordinal);
        LoadExplicitOwnershipMappings(
            root,
            manifest,
            items,
            projectSetExact,
            sqlFiles,
            explicitMappingsBySql,
            invalidIntentBySql,
            facts);

        // 4. Resolve static ownership and stable migration-set identity for EVERY inventoried SQL file.
        var singleProjectPath = projects.Length == 1 ? projects[0].RelativePath : null;
        var projectRefTargetsBySource = resolvedProjectRefs
            .GroupBy(edge => edge.SourceProject, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.TargetProject).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var projectRefSourcesByTarget = resolvedProjectRefs
            .GroupBy(edge => edge.TargetProject, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.SourceProject).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        // Index surviving literal inclusions and non-surviving candidate items by physical SQL path.
        var survivingInclusionsBySql = new Dictionary<string, List<(string ProjectPath, FileMembershipRecord Record)>>(StringComparer.Ordinal);
        var candidateItemsBySql = new Dictionary<string, List<(string ProjectPath, FileMembershipRecord Record)>>(StringComparer.Ordinal);
        foreach (var state in projectStates.Values)
        {
            foreach (var item in state.FileMemberships)
            {
                if (string.IsNullOrWhiteSpace(item.TargetFilePath) || !sqlSetExact.Contains(item.TargetFilePath))
                    continue;

                if (item.Eligibility == "included")
                {
                    if (!survivingInclusionsBySql.TryGetValue(item.TargetFilePath, out var list))
                        survivingInclusionsBySql[item.TargetFilePath] = list = [];
                    list.Add((state.ProjectPath, item));
                }
                else if (item.Eligibility is "guarded" or "update-only")
                {
                    if (!candidateItemsBySql.TryGetValue(item.TargetFilePath, out var list))
                        candidateItemsBySql[item.TargetFilePath] = list = [];
                    list.Add((state.ProjectPath, item));
                }
            }
        }

        foreach (var sql in sqlFiles)
        {
            var sqlPath = sql.RelativePath;
            var candidateOwners = new SortedSet<string>(StringComparer.Ordinal);
            var candidateReasons = new SortedSet<string>(StringComparer.Ordinal);

            // Nearest-directory candidate(s) — NEVER proven ownership.
            var nearestProjects = FindNearestDirectoryProjects(sqlPath, projects);
            foreach (var nearest in nearestProjects)
            {
                candidateOwners.Add(nearest);
                candidateReasons.Add("nearest-directory");
            }

            // Single project in repo — NEVER proven ownership.
            if (singleProjectPath is not null)
            {
                candidateOwners.Add(singleProjectPath);
                candidateReasons.Add("single-project-in-repo");
            }

            // Solution membership & startup project — NEVER proven ownership.
            foreach (var slnProject in solutionProjects)
            {
                if (nearestProjects.Contains(slnProject, StringComparer.Ordinal) || slnProject == singleProjectPath)
                {
                    candidateOwners.Add(slnProject);
                    candidateReasons.Add("solution-membership");
                }
            }
            foreach (var startup in solutionStartupProjects)
            {
                if (candidateOwners.Contains(startup) || nearestProjects.Length == 0)
                {
                    candidateOwners.Add(startup);
                    candidateReasons.Add("startup-project");
                }
            }
            foreach (var state in projectStates.Values.Where(s => s.IsStartupCandidate))
            {
                if (candidateOwners.Contains(state.ProjectPath))
                    candidateReasons.Add("startup-project");
            }

            // Project reference edges connected to any nearest candidate — NEVER proven ownership.
            foreach (var seed in nearestProjects)
            {
                if (projectRefSourcesByTarget.TryGetValue(seed, out var referencingProjects))
                {
                    foreach (var referencing in referencingProjects)
                    {
                        candidateOwners.Add(referencing);
                        candidateReasons.Add("project-reference-edge");
                    }
                }
                if (projectRefTargetsBySource.TryGetValue(seed, out var referencedProjects))
                {
                    foreach (var referenced in referencedProjects)
                    {
                        candidateOwners.Add(referenced);
                        candidateReasons.Add("project-reference-edge");
                    }
                }
            }

            // MigrationsAssembly literal hints — NEVER proven ownership.
            foreach (var target in migrationsAssemblyTargets)
            {
                if (nearestProjects.Contains(target, StringComparer.Ordinal) || candidateOwners.Contains(target))
                {
                    candidateOwners.Add(target);
                    candidateReasons.Add("migrations-assembly-hint");
                }
            }

            // Guarded or update-only project items referencing this SQL file — candidates ONLY.
            if (candidateItemsBySql.TryGetValue(sqlPath, out var nonSurvivingItems))
            {
                foreach (var (proj, rec) in nonSurvivingItems)
                {
                    candidateOwners.Add(proj);
                    candidateReasons.Add(rec.Eligibility == "guarded" ? "guarded-project-inclusion" : "update-only-item");
                }
            }

            // Proven ownership sources: surviving literal unconditional project inclusions + valid explicit mappings.
            var inclusions = survivingInclusionsBySql.GetValueOrDefault(sqlPath) ?? [];
            var explicitClaims = explicitMappingsBySql.GetValueOrDefault(sqlPath) ?? [];

            var distinctOwners = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (proj, _) in inclusions) distinctOwners.Add(proj);
            foreach (var claim in explicitClaims) distinctOwners.Add(claim.OwnerProject);

            // Fail closed on conflict detection: a guarded Include (conditional ItemGroup/Import/TFM,
            // unresolved import, item-cap truncation, or wildcard/conditional Remove uncertainty) cannot
            // prove sole ownership on its own, but MUST still block another project from claiming sole
            // ownership of the same physical SQL file.
            var guardedIncludeOwners = (candidateItemsBySql.GetValueOrDefault(sqlPath) ?? [])
                .Where(item => item.Record.Operation == "Include"
                    && item.Record.Eligibility == "guarded"
                    && item.Record.ExcludeStatus != "literal-matched")
                .Select(item => item.ProjectPath)
                .ToArray();
            var competingOwnerSet = new SortedSet<string>(distinctOwners, StringComparer.Ordinal);
            if (distinctOwners.Count > 0)
            {
                foreach (var guardedOwner in guardedIncludeOwners)
                    competingOwnerSet.Add(guardedOwner);
            }

            string ownershipStatus;
            string ownerProject = "unknown";
            string ownershipBasis = "none";
            string migrationSetId = "unknown";
            string migrationSetBasis = "unowned";
            string tier = EvidenceTiers.Tier4Unknown;
            string? competingOwnersCsv = null;
            string? explicitIntentEngine = null;
            string? explicitIntentStatus = null;

            // Collect explicit engine intents from ownership mappings for this file.
            var concreteMappingEngines = explicitClaims
                .Where(c => !string.IsNullOrWhiteSpace(c.EngineFamily) && c.EngineFamily != "unknown")
                .Select(c => c.EngineFamily!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(e => e, StringComparer.Ordinal)
                .ToArray();
            if (invalidIntentBySql.Contains(sqlPath))
            {
                explicitIntentStatus = "invalid";
                explicitIntentEngine = "unknown";
            }
            else if (concreteMappingEngines.Length > 1)
            {
                explicitIntentStatus = "conflicting";
                explicitIntentEngine = "unknown";
            }
            else if (concreteMappingEngines.Length == 1)
            {
                explicitIntentStatus = "declared";
                explicitIntentEngine = concreteMappingEngines[0];
            }

            if (competingOwnerSet.Count > 1)
            {
                ownershipStatus = "competing-owners";
                competingOwnersCsv = string.Join(',', competingOwnerSet);
                foreach (var comp in competingOwnerSet) candidateOwners.Add(comp);
                if (inclusions.Select(i => i.ProjectPath).Concat(guardedIncludeOwners).Distinct(StringComparer.Ordinal).Count() > 1)
                    candidateReasons.Add("shared-script-competing-owner");
                facts.Add(SqlOwnershipGap(
                    manifest,
                    sqlPath,
                    null,
                    "sql-ownership-competing-owners",
                    ("competingOwners", competingOwnersCsv)));
            }
            else if (distinctOwners.Count == 1)
            {
                var soleOwner = distinctOwners.First();
                var declaredSetIds = explicitClaims
                    .Where(c => !string.IsNullOrWhiteSpace(c.MigrationSetId))
                    .Select(c => c.MigrationSetId!)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray();
                if (declaredSetIds.Length > 1)
                {
                    ownershipStatus = "ambiguous-migration-set";
                    candidateOwners.Add(soleOwner);
                    facts.Add(SqlOwnershipGap(
                        manifest,
                        sqlPath,
                        soleOwner,
                        "sql-ownership-ambiguous-migration-set",
                        ("candidateOwner", soleOwner)));
                }
                else
                {
                    ownershipStatus = "owned";
                    ownerProject = soleOwner;
                    tier = EvidenceTiers.Tier2Structural;

                    var hasExplicit = explicitClaims.Count > 0;
                    var hasInclusion = inclusions.Count > 0;
                    var isModuleLocalResource = inclusions.Any(i => i.Record.MembershipKind == "module-local-resource");
                    var isSqlprojBuild = inclusions.Any(i => i.Record.MembershipKind is "sqlproj-build" or "sqlproj-predeploy" or "sqlproj-postdeploy");

                    ownershipBasis = (hasExplicit, hasInclusion) switch
                    {
                        (true, true) => "explicit-mapping+project-inclusion",
                        (true, false) => "explicit-mapping",
                        (false, true) when isSqlprojBuild => "sqlproj-build",
                        (false, true) when isModuleLocalResource => "module-local-resource",
                        _ => "project-inclusion"
                    };

                    if (declaredSetIds.Length == 1)
                    {
                        migrationSetId = declaredSetIds[0];
                        migrationSetBasis = "declared";
                    }
                    else
                    {
                        var setScopeDir = NormalizeDirectory(sqlPath);
                        var setKind = isSqlprojBuild
                            ? "sqlproj-build"
                            : isModuleLocalResource
                                ? "module-local-resource"
                                : hasExplicit
                                    ? "explicit-mapping"
                                    : "project-inclusion";
                        migrationSetId = DeriveStableMigrationSetId(soleOwner, setScopeDir, setKind);
                        migrationSetBasis = "derived-stable-scope";
                    }
                }
            }
            else
            {
                ownershipStatus = "unowned";
                facts.Add(SqlOwnershipGap(
                    manifest,
                    sqlPath,
                    null,
                    "sql-ownership-unowned",
                    ("candidateOwnerCount", candidateOwners.Count.ToString(CultureInfo.InvariantCulture))));
            }

            var ownProps = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["candidateOwners"] = string.Join(',', candidateOwners),
                ["candidateReasons"] = string.Join(',', candidateReasons),
                ["limitation"] = OwnershipLimitation,
                ["migrationSetBasis"] = migrationSetBasis,
                ["migrationSetId"] = migrationSetId,
                ["ownerProject"] = ownerProject,
                ["ownershipBasis"] = ownershipBasis,
                ["ownershipStatus"] = ownershipStatus,
                ["sqlPath"] = sqlPath
            };
            if (!string.IsNullOrWhiteSpace(competingOwnersCsv))
                ownProps["competingOwners"] = competingOwnersCsv;
            if (!string.IsNullOrWhiteSpace(explicitIntentEngine))
                ownProps["mappingIntentEngine"] = explicitIntentEngine;
            if (!string.IsNullOrWhiteSpace(explicitIntentStatus))
                ownProps["mappingIntentStatus"] = explicitIntentStatus;
            if (inclusions.Any(i => i.Record.IsLinkedFile))
                ownProps["isLinkedFile"] = "true";

            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.SqlFileOwnershipResolved,
                RuleIds.DatabaseSqlOwnership,
                tier,
                Span(sqlPath, 1, 1),
                projectPath: ownershipStatus == "owned" ? ownerProject : null,
                sourceSymbol: sqlPath,
                targetSymbol: ownerProject,
                contractElement: migrationSetId,
                properties: ownProps));
        }

        return SortFacts(facts);
    }

    internal static string DeriveStableMigrationSetId(string ownerProject, string scopeDirectory, string setKind) =>
        "migset:" + FactFactory.Hash($"{ownerProject}\0{scopeDirectory}\0{setKind}", 16);

    internal static string NormalizeDirectory(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        return slash <= 0 ? "." : normalized[..slash];
    }

    private static string[] FindNearestDirectoryProjects(string sqlPath, FileInventoryItem[] projects)
    {
        var sqlDir = NormalizeDirectory(sqlPath);
        var bestDepth = -1;
        var best = new List<string>();
        foreach (var project in projects)
        {
            var projDir = NormalizeDirectory(project.RelativePath);
            if (!IsSameOrAncestorDirectory(projDir, sqlDir))
                continue;
            var depth = projDir == "." ? 0 : projDir.Split('/').Length;
            if (depth > bestDepth)
            {
                bestDepth = depth;
                best.Clear();
                best.Add(project.RelativePath);
            }
            else if (depth == bestDepth)
            {
                best.Add(project.RelativePath);
            }
        }
        return best.OrderBy(p => p, StringComparer.Ordinal).ToArray();
    }

    private static bool IsSameOrAncestorDirectory(string ancestorDir, string childDir)
    {
        if (ancestorDir == ".") return true;
        if (string.Equals(ancestorDir, childDir, StringComparison.OrdinalIgnoreCase)) return true;
        return childDir.StartsWith(ancestorDir + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static (HashSet<string> AllMembers, HashSet<string> FirstProjects) ReadSolutions(
        string root,
        FileInventoryItem[] solutions,
        HashSet<string> projectSetExact,
        Dictionary<string, string[]> projectSetFolded)
    {
        var allMembers = new HashSet<string>(StringComparer.Ordinal);
        var firstProjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sln in solutions)
        {
            var fullPath = Path.Combine(root, sln.RelativePath);
            if (sln.SizeBytes > MaxInputBytes) continue;
            string text;
            try { text = File.ReadAllText(fullPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            var firstFound = false;
            foreach (Match match in SlnProjectLine().Matches(text))
            {
                var rawPath = match.Groups["path"].Value.Trim();
                if (!TryResolveRelativeUnderRoot(root, sln.RelativePath, rawPath, out var resolved, out _))
                    continue;
                string? matched = null;
                if (projectSetExact.Contains(resolved!))
                    matched = resolved!;
                else if (projectSetFolded.TryGetValue(resolved!, out var folded) && folded.Length == 1)
                    matched = folded[0];
                if (matched is null) continue;
                allMembers.Add(matched);
                if (!firstFound)
                {
                    firstProjects.Add(matched);
                    firstFound = true;
                }
            }
        }
        return (allMembers, firstProjects);
    }

    private static HashSet<string> ReadMigrationsAssemblyHints(
        string root,
        FileInventoryItem[] items,
        IEnumerable<string> projectPaths)
    {
        var byStem = projectPaths
            .GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        if (byStem.Count == 0) return matched;

        foreach (var file in items.Where(i => FileInventory.IsCSharpKind(i.Kind) || FileInventory.IsVisualBasicKind(i.Kind)))
        {
            if (file.SizeBytes > MaxInputBytes) continue;
            string text;
            try { text = File.ReadAllText(Path.Combine(root, file.RelativePath)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (!text.Contains("MigrationsAssembly", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (Match match in MigrationsAssemblyCall().Matches(text))
            {
                var name = match.Groups["name"].Value.Trim();
                if (byStem.TryGetValue(name, out var targets))
                {
                    foreach (var target in targets) matched.Add(target);
                }
            }
        }
        return matched;
    }

    private static void LoadExplicitOwnershipMappings(
        string root,
        ScanManifest manifest,
        FileInventoryItem[] items,
        HashSet<string> projectSetExact,
        FileInventoryItem[] sqlFiles,
        Dictionary<string, List<ExplicitOwnershipClaim>> explicitMappingsBySql,
        HashSet<string> invalidIntentBySql,
        List<CodeFact> facts)
    {
        var sqlSetExact = sqlFiles.Select(s => s.RelativePath).ToHashSet(StringComparer.Ordinal);

        // 1. Directory/repo manifest files named tracemap-sql-ownership.json
        foreach (var file in items.Where(i => i.Kind == "Json"
            && Path.GetFileName(i.RelativePath).Equals(ManifestFileName, StringComparison.Ordinal)))
        {
            var fullPath = Path.Combine(root, file.RelativePath);
            if (file.SizeBytes > MaxInputBytes || !TryReadJsonStrict(fullPath, out var document))
            {
                facts.Add(SqlOwnershipGap(manifest, file.RelativePath, null, "sql-ownership-mapping-invalid"));
                continue;
            }

            using (document)
            {
                var rootEl = document!.RootElement;
                if (rootEl.ValueKind != JsonValueKind.Object
                    || HasUnknownProperties(rootEl, ManifestRootKeys)
                    || !rootEl.TryGetProperty("schemaVersion", out var versionEl)
                    || versionEl.ValueKind != JsonValueKind.String
                    || versionEl.GetString() != ContractVersion
                    || !rootEl.TryGetProperty("mappings", out var mappingsEl)
                    || mappingsEl.ValueKind != JsonValueKind.Array)
                {
                    facts.Add(SqlOwnershipGap(manifest, file.RelativePath, null, "sql-ownership-mapping-invalid"));
                    continue;
                }

                foreach (var entry in mappingsEl.EnumerateArray())
                {
                    ParseManifestMapping(
                        root,
                        manifest,
                        file.RelativePath,
                        entry,
                        projectSetExact,
                        sqlFiles,
                        sqlSetExact,
                        explicitMappingsBySql,
                        invalidIntentBySql,
                        facts);
                }
            }
        }

        // 2. Per-file sidecars: <script>.sql.tracemap-sql-ownership.json
        foreach (var sql in sqlFiles)
        {
            var sidecarRel = sql.RelativePath + SidecarSuffix;
            var sidecarItem = items.FirstOrDefault(i => string.Equals(i.RelativePath, sidecarRel, StringComparison.Ordinal));
            if (sidecarItem is null) continue;

            var fullPath = Path.Combine(root, sidecarRel);
            if (sidecarItem.SizeBytes > MaxInputBytes || !TryReadJsonStrict(fullPath, out var document))
            {
                invalidIntentBySql.Add(sql.RelativePath);
                facts.Add(SqlOwnershipGap(manifest, sidecarRel, null, "sql-ownership-mapping-invalid"));
                continue;
            }

            using (document)
            {
                var rootEl = document!.RootElement;
                if (rootEl.ValueKind != JsonValueKind.Object
                    || HasUnknownProperties(rootEl, SidecarRootKeys)
                    || !rootEl.TryGetProperty("schemaVersion", out var versionEl)
                    || versionEl.ValueKind != JsonValueKind.String
                    || versionEl.GetString() != ContractVersion
                    || !rootEl.TryGetProperty("ownerProject", out var ownerEl)
                    || ownerEl.ValueKind != JsonValueKind.String)
                {
                    invalidIntentBySql.Add(sql.RelativePath);
                    facts.Add(SqlOwnershipGap(manifest, sidecarRel, null, "sql-ownership-mapping-invalid"));
                    continue;
                }

                var rawOwner = ownerEl.GetString()?.Trim();
                if (!TryResolveRelativeUnderRoot(root, sidecarRel, rawOwner, out var ownerRel, out var ownerStatus)
                    || !projectSetExact.Contains(ownerRel!))
                {
                    invalidIntentBySql.Add(sql.RelativePath);
                    facts.Add(SqlOwnershipGap(manifest, sidecarRel, null, "sql-ownership-mapping-missing-owner",
                        ("pathStatus", ownerStatus)));
                    continue;
                }

                if (!TryReadOptionalSafeIdentifier(rootEl, "migrationSetId", out var setId))
                {
                    invalidIntentBySql.Add(sql.RelativePath);
                    facts.Add(SqlOwnershipGap(manifest, sidecarRel, ownerRel, "sql-ownership-mapping-invalid-set-id"));
                    continue;
                }

                if (!TryReadOptionalEngineFamily(rootEl, out var engineFamily))
                {
                    invalidIntentBySql.Add(sql.RelativePath);
                    facts.Add(SqlOwnershipGap(manifest, sidecarRel, ownerRel, "sql-ownership-mapping-invalid-engine"));
                    continue;
                }

                AddClaim(explicitMappingsBySql, sql.RelativePath, new ExplicitOwnershipClaim(ownerRel!, setId, engineFamily, sidecarRel));
            }
        }
    }

    private static void ParseManifestMapping(
        string root,
        ScanManifest manifest,
        string manifestRelPath,
        JsonElement entry,
        HashSet<string> projectSetExact,
        FileInventoryItem[] sqlFiles,
        HashSet<string> sqlSetExact,
        Dictionary<string, List<ExplicitOwnershipClaim>> explicitMappingsBySql,
        HashSet<string> invalidIntentBySql,
        List<CodeFact> facts)
    {
        if (entry.ValueKind != JsonValueKind.Object
            || HasUnknownProperties(entry, ManifestMappingKeys)
            || !entry.TryGetProperty("ownerProject", out var ownerEl)
            || ownerEl.ValueKind != JsonValueKind.String)
        {
            facts.Add(SqlOwnershipGap(manifest, manifestRelPath, null, "sql-ownership-mapping-invalid"));
            return;
        }

        var rawOwner = ownerEl.GetString()?.Trim();
        if (!TryResolveRelativeUnderRoot(root, manifestRelPath, rawOwner, out var ownerRel, out var ownerStatus)
            || !projectSetExact.Contains(ownerRel!))
        {
            facts.Add(SqlOwnershipGap(manifest, manifestRelPath, null, "sql-ownership-mapping-missing-owner",
                ("pathStatus", ownerStatus)));
            return;
        }

        if (!TryReadOptionalSafeIdentifier(entry, "migrationSetId", out var setId))
        {
            facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid-set-id"));
            return;
        }

        var engineValid = TryReadOptionalEngineFamily(entry, out var engineFamily);
        var recursive = false;
        if (entry.TryGetProperty("recursive", out var recEl))
        {
            if (recEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid"));
                return;
            }
            recursive = recEl.GetBoolean();
        }

        var matchedSql = new SortedSet<string>(StringComparer.Ordinal);
        var hadAnySelector = false;

        if (entry.TryGetProperty("sqlPaths", out var sqlPathsEl))
        {
            hadAnySelector = true;
            if (sqlPathsEl.ValueKind != JsonValueKind.Array)
            {
                facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid"));
                return;
            }
            foreach (var item in sqlPathsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid"));
                    continue;
                }
                var rawSql = item.GetString()?.Trim();
                if (!TryResolveRelativeUnderRoot(root, manifestRelPath, rawSql, out var sqlRel, out var sqlStatus)
                    || !sqlSetExact.Contains(sqlRel!))
                {
                    facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-missing-target",
                        ("pathStatus", sqlStatus)));
                    continue;
                }
                matchedSql.Add(sqlRel!);
            }
        }

        if (entry.TryGetProperty("sqlDirectories", out var sqlDirsEl))
        {
            hadAnySelector = true;
            if (sqlDirsEl.ValueKind != JsonValueKind.Array)
            {
                facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid"));
                return;
            }
            foreach (var item in sqlDirsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid"));
                    continue;
                }
                var rawDir = item.GetString()?.Trim();
                if (!TryResolveRelativeUnderRoot(root, manifestRelPath, rawDir, out var dirRel, out var dirStatus))
                {
                    facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-missing-target",
                        ("pathStatus", dirStatus)));
                    continue;
                }
                var normalizedDir = dirRel!.TrimEnd('/');
                var matchedAny = false;
                foreach (var sql in sqlFiles)
                {
                    var sqlDir = NormalizeDirectory(sql.RelativePath);
                    var isMatch = recursive
                        ? IsSameOrAncestorDirectory(normalizedDir, sqlDir)
                        : string.Equals(sqlDir, normalizedDir, StringComparison.Ordinal);
                    if (isMatch)
                    {
                        matchedSql.Add(sql.RelativePath);
                        matchedAny = true;
                    }
                }
                if (!matchedAny)
                {
                    facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-empty-directory"));
                }
            }
        }

        if (!hadAnySelector)
        {
            facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid"));
            return;
        }

        if (!engineValid)
        {
            foreach (var sqlPath in matchedSql) invalidIntentBySql.Add(sqlPath);
            facts.Add(SqlOwnershipGap(manifest, manifestRelPath, ownerRel, "sql-ownership-mapping-invalid-engine"));
            return;
        }

        foreach (var sqlPath in matchedSql)
        {
            AddClaim(explicitMappingsBySql, sqlPath, new ExplicitOwnershipClaim(ownerRel!, setId, engineFamily, manifestRelPath));
        }
    }

    private static void AddClaim(
        Dictionary<string, List<ExplicitOwnershipClaim>> map,
        string sqlPath,
        ExplicitOwnershipClaim claim)
    {
        if (!map.TryGetValue(sqlPath, out var list))
            map[sqlPath] = list = [];
        list.Add(claim);
    }

    private static bool TryReadOptionalSafeIdentifier(JsonElement element, string propertyName, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var prop)) return true;
        if (prop.ValueKind != JsonValueKind.String) return false;
        var raw = prop.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(raw) || !SafeMigrationSetId().IsMatch(raw)) return false;
        value = raw;
        return true;
    }

    private static bool TryReadOptionalEngineFamily(JsonElement element, out string? value)
    {
        value = null;
        if (!element.TryGetProperty("engineFamily", out var prop)) return true;
        if (prop.ValueKind != JsonValueKind.String) return false;
        var raw = prop.GetString()?.Trim();
        if (raw is null || !OwnershipIntentEngineFamilies.Contains(raw)) return false;
        value = raw;
        return true;
    }

    private static bool TryReadJsonStrict(string fullPath, out JsonDocument? document)
    {
        document = null;
        try
        {
            var bytes = File.ReadAllBytes(fullPath);
            if (bytes.Length > MaxInputBytes) return false;
            var parsed = JsonDocument.Parse(bytes);
            if (HasDuplicateJsonProperties(parsed.RootElement))
            {
                parsed.Dispose();
                return false;
            }
            document = parsed;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static bool HasDuplicateJsonProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Any(HasDuplicateJsonProperties);
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in element.EnumerateObject())
        {
            if (!seen.Add(prop.Name) || HasDuplicateJsonProperties(prop.Value))
                return true;
        }
        return false;
    }

    private static bool HasUnknownProperties(JsonElement obj, HashSet<string> allowed) =>
        obj.EnumerateObject().Any(prop => !allowed.Contains(prop.Name));

    private static bool TryResolveRelativeUnderRoot(
        string root,
        string sourceRelPath,
        string? rawInclude,
        out string? relativePath,
        out string status)
    {
        relativePath = null;
        var include = rawInclude?.Trim();
        if (string.IsNullOrWhiteSpace(include))
        {
            status = "unresolved-expression";
            return false;
        }
        if (include.Contains("$(", StringComparison.Ordinal)
            || include.Contains("@(", StringComparison.Ordinal)
            || include.Contains("%(", StringComparison.Ordinal))
        {
            status = "unresolved-expression";
            return false;
        }
        if (include.IndexOfAny(['*', '?']) >= 0)
        {
            status = "wildcard-unexpanded";
            return false;
        }

        var normalizedInclude = include.Replace('\\', '/');
        var driveRooted = normalizedInclude.Length >= 2 && char.IsAsciiLetter(normalizedInclude[0]) && normalizedInclude[1] == ':';
        if (normalizedInclude.StartsWith('/') || driveRooted || Path.IsPathRooted(include))
        {
            status = "external-or-escapes-root";
            return false;
        }

        try
        {
            var sourceDir = Path.GetDirectoryName(Path.Combine(root, sourceRelPath)) ?? root;
            var fullResolved = Path.GetFullPath(Path.Combine(sourceDir, normalizedInclude.Replace('/', Path.DirectorySeparatorChar)));
            var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(fullResolved, Path.TrimEndingDirectorySeparator(root), comparison)
                && !fullResolved.StartsWith(rootPrefix, comparison))
            {
                status = "external-or-escapes-root";
                return false;
            }
            if (ContainsLinkOrReparsePoint(root, fullResolved))
            {
                status = "symlink-rejected";
                return false;
            }
            relativePath = FileInventory.NormalizeRelativePath(Path.GetRelativePath(root, fullResolved));
            status = "resolved-in-repo";
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            status = "unresolved-expression";
            return false;
        }
    }

    private static bool ContainsLinkOrReparsePoint(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".") return false;
        var current = root;
        try
        {
            foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                var isDir = Directory.Exists(current);
                var isFile = File.Exists(current);
                FileSystemInfo info = isDir ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.LinkTarget is not null) return true;
                if (!isDir && !isFile) continue;
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static CodeFact ProjectGap(
        ScanManifest manifest,
        string filePath,
        string? projectPath,
        int startLine,
        int endLine,
        string gapKind,
        params (string Key, string Value)[] extra)
    {
        var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = "reduced",
            ["gapKind"] = gapKind,
            ["limitation"] = GapLimitation
        };
        foreach (var (k, v) in extra) props[k] = v;
        return FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIds.ProjectOwnershipGap,
            EvidenceTiers.Tier4Unknown,
            Span(filePath, startLine, endLine),
            projectPath: projectPath,
            properties: props);
    }

    private static CodeFact SqlOwnershipGap(
        ScanManifest manifest,
        string filePath,
        string? projectPath,
        string gapKind,
        params (string Key, string Value)[] extra)
    {
        var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = "reduced",
            ["gapKind"] = gapKind,
            ["limitation"] = GapLimitation
        };
        foreach (var (k, v) in extra) props[k] = v;
        return FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIds.DatabaseSqlOwnershipGap,
            EvidenceTiers.Tier4Unknown,
            Span(filePath, 1, 1),
            projectPath: projectPath,
            properties: props);
    }

    private static EvidenceSpan Span(string filePath, int startLine, int endLine) =>
        new(filePath, Math.Max(1, startLine), Math.Max(Math.Max(1, startLine), endLine), null,
            nameof(ProjectOwnershipExtractor), ScannerVersions.ProjectOwnershipExtractor);

    private static IReadOnlyList<CodeFact> SortFacts(List<CodeFact> facts) =>
        facts
            .GroupBy(fact => fact.FactId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactType, StringComparer.Ordinal)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();

    private sealed record ExplicitOwnershipClaim(
        string OwnerProject,
        string? MigrationSetId,
        string? EngineFamily,
        string SourcePath);

    private sealed class ProjectReferenceRecord(
        string originPath, int startLine, int endLine, int order,
        string operation, string includeHash, string status,
        string? targetProjectPath, string guards, string? privateAssets)
    {
        public string OriginPath { get; } = originPath;
        public int StartLine { get; } = startLine;
        public int EndLine { get; } = endLine;
        public int Order { get; } = order;
        public string Operation { get; } = operation;
        public string IncludeHash { get; } = includeHash;
        public string Status { get; } = status;
        public string? TargetProjectPath { get; } = targetProjectPath;
        public string Guards { get; } = guards;
        public string? PrivateAssets { get; } = privateAssets;
        public bool Removed { get; set; }
        public bool GuardedByRemoval { get; set; }
    }

    private sealed class FileMembershipRecord(
        string originPath, int startLine, int endLine, int order,
        string itemType, string operation, string includeHash,
        string pathStatus, string? targetFilePath, string membershipKind,
        bool isLinkedFile, string? linkPath, string? linkPathHash,
        bool hasExclude, string? excludeStatus, string guards, string eligibility)
    {
        public string OriginPath { get; } = originPath;
        public int StartLine { get; } = startLine;
        public int EndLine { get; } = endLine;
        public int Order { get; } = order;
        public string ItemType { get; } = itemType;
        public string Operation { get; } = operation;
        public string IncludeHash { get; } = includeHash;
        public string PathStatus { get; } = pathStatus;
        public string? TargetFilePath { get; } = targetFilePath;
        public string MembershipKind { get; } = membershipKind;
        public bool IsLinkedFile { get; } = isLinkedFile;
        public string? LinkPath { get; } = linkPath;
        public string? LinkPathHash { get; } = linkPathHash;
        public bool HasExclude { get; } = hasExclude;
        public string? ExcludeStatus { get; } = excludeStatus;
        public string Guards { get; } = guards;
        public string Eligibility { get; set; } = eligibility;
    }

    private sealed class ProjectAnalysisState(string projectPath, string projectKind, string[] targetFrameworks)
    {
        public string ProjectPath { get; } = projectPath;
        public string ProjectKind { get; } = projectKind;
        public string[] TargetFrameworks { get; } = targetFrameworks;
        public List<ProjectReferenceRecord> ProjectReferences { get; } = [];
        public List<FileMembershipRecord> FileMemberships { get; } = [];
        public bool HasExplicitIsTestProjectTrue { get; set; }
        public bool HasExplicitIsTestProjectFalse { get; set; }
        public bool HasImportedIsTestProjectTrue { get; set; }
        public bool HasImportedIsTestProjectFalse { get; set; }
        public bool HasConditionalIsTestProject { get; set; }
        public bool HasUnresolvedImport { get; set; }
        public bool IsItemLimitTruncated { get; set; }
        public bool IsStartupCandidate { get; set; }
        public string DspStatus { get; set; } = "missing";
        public string DspFamily { get; set; } = "unknown";
        public string? SafeDsp { get; set; }
        public string? DspHash { get; set; }
    }

    private sealed class ProjectDocumentInspector(
        string root,
        FileInventoryItem project,
        string projectKind,
        ProjectAnalysisState state,
        HashSet<string> propsAndTargetsExact,
        HashSet<string> propsAndTargetsFolded,
        HashSet<string> projectSetExact,
        Dictionary<string, string[]> projectSetFolded,
        HashSet<string> sqlSetExact,
        Dictionary<string, string[]> sqlSetFolded,
        bool repoHasSqlFiles)
    {
        private readonly HashSet<string> visited = new(StringComparer.Ordinal);
        // Keyed by MSBuild itemType (OrdinalIgnoreCase) -> resolved targetFile (OrdinalIgnoreCase)
        // because MSBuild Remove operates strictly on items of the matching item type.
        private readonly Dictionary<string, Dictionary<string, List<FileMembershipRecord>>> activeIncludes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, List<FileMembershipRecord>>> guardedIncludes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ProjectReferenceRecord>> activeRefs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> observedDspFamilies = new(StringComparer.Ordinal);
        private bool dspConditional;
        private int totalItems;

        public void Inspect(ScanManifest manifest, List<CodeFact> facts)
        {
            var fullPath = Path.Combine(root, project.RelativePath);
            if (!TryLoadProjectXml(fullPath, project.SizeBytes, out var document, out var failure))
            {
                facts.Add(ProjectGap(manifest, project.RelativePath, project.RelativePath, 1, 1,
                    "project-xml-" + failure));
                return;
            }

            var sdk = IsSdkStyle(document!);
            if (sdk)
            {
                var sdkAttr = document!.Root?.Attribute("Sdk")?.Value ?? string.Empty;
                if (sdkAttr.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
                    state.IsStartupCandidate = true;
                VisitAutomatic(manifest, "Directory.Build.props", facts);
            }

            VisitDocument(document!, project.RelativePath, "", isProjectBody: true, manifest, facts);

            if (sdk)
            {
                VisitAutomatic(manifest, "Directory.Build.targets", facts);
            }

            // Fail closed when item-cap truncation or unresolved imports prevented complete
            // inspection: later Remove, IsTestProject, or DSP elements may have been skipped.
            if (state.IsItemLimitTruncated || state.HasUnresolvedImport)
            {
                foreach (var membership in state.FileMemberships)
                {
                    if (membership.Eligibility == "included")
                        membership.Eligibility = "guarded";
                }
                foreach (var pref in state.ProjectReferences)
                {
                    if (pref.Operation == "Include" && !pref.Removed)
                        pref.GuardedByRemoval = true;
                }
                if (state.IsItemLimitTruncated)
                    state.HasConditionalIsTestProject = true;
                if (projectKind == "sqlproj")
                    dspConditional = true;
            }

            if (projectKind == "sqlproj")
            {
                FinalizeDsp(manifest, facts);
            }
        }

        private void VisitAutomatic(ScanManifest manifest, string fileName, List<CodeFact> facts)
        {
            for (var dir = Path.GetDirectoryName(project.RelativePath); dir != null; dir = Path.GetDirectoryName(dir))
            {
                var candidate = Path.Combine(dir, fileName).Replace('\\', '/');
                if (!propsAndTargetsFolded.Contains(candidate)) continue;
                VisitImport(candidate, project.RelativePath, 1, "", manifest, facts);
                return;
            }
        }

        private void VisitImport(string targetPath, string sourcePath, int line, string guards, ScanManifest manifest, List<CodeFact> facts)
        {
            if (propsAndTargetsExact.Contains(targetPath)
                && visited.Count < MaxImportFiles
                && visited.Add(targetPath)
                && TryLoadProjectXml(Path.Combine(root, targetPath), 0, out var importedDoc, out _))
            {
                VisitDocument(importedDoc!, targetPath, guards, isProjectBody: false, manifest, facts);
                return;
            }

            state.HasUnresolvedImport = true;
            if (projectKind == "sqlproj" || repoHasSqlFiles)
            {
                facts.Add(ProjectGap(manifest, sourcePath, project.RelativePath, line, line, "project-unresolved-import"));
            }
        }

        private void VisitDocument(
            XDocument document,
            string currentPath,
            string inheritedGuards,
            bool isProjectBody,
            ScanManifest manifest,
            List<CodeFact> facts)
        {
            foreach (var element in document.Descendants())
            {
                if (totalItems >= MaxItemsPerProject)
                {
                    MarkItemLimitTruncated(manifest, currentPath, GetLine(element), facts);
                    return;
                }

                var local = element.Name.LocalName;

                if (element.Parent?.Name.LocalName == "PropertyGroup")
                {
                    if (ImportControls.Contains(local))
                    {
                        state.HasUnresolvedImport = true;
                        continue;
                    }

                    if (local.Equals("OutputType", StringComparison.OrdinalIgnoreCase)
                        && element.Value.Trim().Equals("Exe", StringComparison.OrdinalIgnoreCase))
                    {
                        state.IsStartupCandidate = true;
                        continue;
                    }

                    if (local.Equals("IsTestProject", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = element.Value.Trim();
                        var guards = ComputeGuards(element, inheritedGuards);
                        if (guards.Length > 0)
                        {
                            state.HasConditionalIsTestProject = true;
                        }
                        else if (val.Equals("true", StringComparison.OrdinalIgnoreCase))
                        {
                            if (isProjectBody) state.HasExplicitIsTestProjectTrue = true;
                            else state.HasImportedIsTestProjectTrue = true;
                        }
                        else if (val.Equals("false", StringComparison.OrdinalIgnoreCase))
                        {
                            if (isProjectBody) state.HasExplicitIsTestProjectFalse = true;
                            else state.HasImportedIsTestProjectFalse = true;
                        }
                        else
                        {
                            state.HasConditionalIsTestProject = true;
                        }
                        continue;
                    }

                    if (projectKind == "sqlproj" && local.Equals("DSP", StringComparison.OrdinalIgnoreCase))
                    {
                        InspectDspElement(element, inheritedGuards);
                        continue;
                    }
                    continue;
                }

                if (local == "Import")
                {
                    var owner = element.Parent?.Name.LocalName == "ImportGroup" ? element.Parent.Parent : element.Parent;
                    if (owner != document.Root || owner?.Name.LocalName != "Project")
                        continue;
                    if (element.Attribute("Sdk") is not null)
                        continue;

                    var importGuards = ComputeGuards(element, inheritedGuards);
                    var rawImport = element.Attribute("Project")?.Value.Trim();
                    if (!string.IsNullOrEmpty(importGuards) && (projectKind == "sqlproj" || repoHasSqlFiles))
                    {
                        facts.Add(ProjectGap(manifest, currentPath, project.RelativePath, GetLine(element), GetLine(element), "project-conditional-import"));
                    }

                    if (TryResolveRelativeUnderRoot(root, currentPath, rawImport, out var targetImport, out _))
                    {
                        VisitImport(targetImport!, currentPath, GetLine(element), importGuards, manifest, facts);
                    }
                    else
                    {
                        state.HasUnresolvedImport = true;
                        if (projectKind == "sqlproj" || repoHasSqlFiles)
                        {
                            facts.Add(ProjectGap(manifest, currentPath, project.RelativePath, GetLine(element), GetLine(element), "project-unresolved-import"));
                        }
                    }
                    continue;
                }

                if (element.Parent?.Name.LocalName != "ItemGroup")
                    continue;

                if (local.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                {
                    InspectProjectReference(element, currentPath, inheritedGuards, manifest, facts);
                    continue;
                }

                if (MembershipItemElements.Contains(local))
                {
                    InspectFileMembershipItem(element, local, currentPath, inheritedGuards, manifest, facts);
                }
            }
        }

        private void MarkItemLimitTruncated(ScanManifest manifest, string path, int line, List<CodeFact> facts)
        {
            if (state.IsItemLimitTruncated) return;
            state.IsItemLimitTruncated = true;
            facts.Add(ProjectGap(manifest, path, project.RelativePath, line, line, "project-item-limit-exceeded"));
        }

        private void InspectDspElement(XElement element, string inheritedGuards)
        {
            var raw = element.Value.Trim();
            var guards = ComputeGuards(element, inheritedGuards);
            if (guards.Length > 0 || raw.Contains("$(", StringComparison.Ordinal))
            {
                dspConditional = true;
                return;
            }
            if (string.IsNullOrWhiteSpace(raw)) return;

            if (SafeDspToken().IsMatch(raw))
                state.SafeDsp = raw;
            else
                state.DspHash = FactFactory.Hash(raw, 32);

            var family = ClassifyDspFamily(raw);
            if (family is not null)
            {
                observedDspFamilies.Add(family);
                state.DspFamily = family;
                state.DspStatus = "recognized";
            }
            else
            {
                state.DspStatus = "unrecognized";
                state.DspFamily = "unknown";
            }
        }

        private void FinalizeDsp(ScanManifest manifest, List<CodeFact> facts)
        {
            if (dspConditional)
            {
                state.DspStatus = "conditional";
                state.DspFamily = "unknown";
                facts.Add(ProjectGap(manifest, project.RelativePath, project.RelativePath, 1, 1, "sqlproj-dsp-conditional"));
            }
            else if (observedDspFamilies.Count > 1)
            {
                state.DspStatus = "conflicting";
                state.DspFamily = "unknown";
                facts.Add(ProjectGap(manifest, project.RelativePath, project.RelativePath, 1, 1, "sqlproj-dsp-conflicting"));
            }
            else if (state.DspStatus == "unrecognized")
            {
                facts.Add(ProjectGap(manifest, project.RelativePath, project.RelativePath, 1, 1, "sqlproj-dsp-unrecognized"));
            }
        }

        private static string? ClassifyDspFamily(string rawDsp)
        {
            // Known Microsoft SSDT SQL Server database schema providers.
            if (rawDsp.StartsWith("Microsoft.Data.Tools.Schema.Sql.Sql", StringComparison.OrdinalIgnoreCase)
                && rawDsp.EndsWith("DatabaseSchemaProvider", StringComparison.OrdinalIgnoreCase))
            {
                return "sqlserver";
            }
            return null;
        }

        private void InspectProjectReference(XElement element, string currentPath, string inheritedGuards, ScanManifest manifest, List<CodeFact> facts)
        {
            var (operation, rawValue) = ReadItemOperation(element);
            var guards = ComputeGuards(element, inheritedGuards);
            var entries = SplitSemicolon(rawValue);
            var startLine = GetLine(element);
            var endLine = GetEndLine(element);
            var privateAssets = ReadMetadata(element, "PrivateAssets");
            var safePrivateAssets = privateAssets is not null && SafeAssets(privateAssets) ? privateAssets : null;

            foreach (var raw in entries)
            {
                if (++totalItems > MaxItemsPerProject)
                {
                    MarkItemLimitTruncated(manifest, currentPath, startLine, facts);
                    return;
                }
                var includeHash = FactFactory.Hash(raw, 32);
                string status;
                string? targetProject = null;
                // MSBuild resolves item paths relative to the owning project file (MSBuildProjectDirectory),
                // while retaining currentPath for evidence provenance.
                if (TryResolveRelativeUnderRoot(root, project.RelativePath, raw, out var resolved, out status))
                {
                    if (projectSetExact.Contains(resolved!))
                    {
                        targetProject = resolved!;
                        status = "resolved-in-repo";
                    }
                    else if (projectSetFolded.TryGetValue(resolved!, out var folded) && folded.Length == 1)
                    {
                        targetProject = folded[0];
                        status = "resolved-in-repo";
                    }
                    else
                    {
                        status = "missing-in-repo";
                    }
                }

                var rec = new ProjectReferenceRecord(
                    currentPath, startLine, endLine, state.ProjectReferences.Count,
                    operation, includeHash, status, targetProject, guards, safePrivateAssets);
                state.ProjectReferences.Add(rec);

                if (operation == "Include" && string.IsNullOrEmpty(guards) && targetProject is not null)
                {
                    if (!activeRefs.TryGetValue(targetProject, out var list))
                        activeRefs[targetProject] = list = [];
                    list.Add(rec);
                }
                else if (operation == "Remove")
                {
                    if (targetProject is not null && activeRefs.TryGetValue(targetProject, out var list))
                    {
                        if (string.IsNullOrEmpty(guards))
                        {
                            foreach (var prior in list) prior.Removed = true;
                            activeRefs.Remove(targetProject);
                        }
                        else
                        {
                            foreach (var prior in list) prior.GuardedByRemoval = true;
                        }
                    }
                    else if (targetProject is null && status is "wildcard-unexpanded" or "unresolved-expression")
                    {
                        foreach (var prior in activeRefs.Values.SelectMany(l => l))
                            prior.GuardedByRemoval = true;
                        activeRefs.Clear();
                    }
                }
            }
        }

        private void InspectFileMembershipItem(XElement element, string itemType, string currentPath, string inheritedGuards, ScanManifest manifest, List<CodeFact> facts)
        {
            var (operation, rawValue) = ReadItemOperation(element);
            var guards = ComputeGuards(element, inheritedGuards);
            var rawExclude = element.Attribute("Exclude")?.Value.Trim();
            var rawLink = ReadMetadata(element, "Link");
            var entries = SplitSemicolon(rawValue);
            var startLine = GetLine(element);
            var endLine = GetEndLine(element);

            var projectDir = NormalizeDirectory(project.RelativePath);

            foreach (var raw in entries)
            {
                // MSBuild resolves item paths relative to the owning project file (MSBuildProjectDirectory),
                // while retaining currentPath for evidence provenance.
                string? targetFile = null;
                string pathStatus;
                if (TryResolveRelativeUnderRoot(root, project.RelativePath, raw, out var resolved, out pathStatus))
                {
                    if (sqlSetExact.Contains(resolved!))
                    {
                        targetFile = resolved!;
                        pathStatus = "resolved-in-repo";
                    }
                    else if (sqlSetFolded.TryGetValue(resolved!, out var folded) && folded.Length == 1)
                    {
                        targetFile = folded[0];
                        pathStatus = "resolved-in-repo";
                    }
                    else
                    {
                        pathStatus = "missing-in-repo";
                    }
                }

                // Process wildcard/expression or literal removals affecting active or guarded includes of this
                // item type BEFORE applying the SQL-path filter (e.g. <Content Remove="Migrations/**/*" />).
                var hasActiveForType = activeIncludes.TryGetValue(itemType, out var activeForType) && activeForType.Count > 0;
                var hasGuardedForType = guardedIncludes.TryGetValue(itemType, out var guardedForType) && guardedForType.Count > 0;
                var affectsActiveRemoval = operation == "Remove" && (hasActiveForType || hasGuardedForType)
                    && (targetFile is not null
                        ? (hasActiveForType && activeForType!.ContainsKey(targetFile))
                          || (hasGuardedForType && guardedForType!.ContainsKey(targetFile))
                        : pathStatus is "wildcard-unexpanded" or "unresolved-expression");

                if (!affectsActiveRemoval && !ShouldRecordMembershipItem(itemType, raw, rawLink, rawExclude, targetFile))
                    continue;

                if (++totalItems > MaxItemsPerProject)
                {
                    MarkItemLimitTruncated(manifest, currentPath, startLine, facts);
                    return;
                }
                var includeHash = FactFactory.Hash(raw, 32);

                var isUnderProjectDir = targetFile is not null
                    && IsSameOrAncestorDirectory(projectDir, NormalizeDirectory(targetFile));
                var isLinked = !string.IsNullOrWhiteSpace(rawLink)
                    || (targetFile is not null && !isUnderProjectDir);

                string? safeLink = null;
                string? linkHash = null;
                if (!string.IsNullOrWhiteSpace(rawLink))
                {
                    var normalizedLink = rawLink.Replace('\\', '/');
                    if (!normalizedLink.Contains("$(", StringComparison.Ordinal)
                        && !normalizedLink.Contains("..", StringComparison.Ordinal)
                        && !normalizedLink.StartsWith('/')
                        && SafeLinkPath().IsMatch(normalizedLink))
                    {
                        safeLink = normalizedLink;
                    }
                    else
                    {
                        linkHash = FactFactory.Hash(rawLink, 32);
                    }
                }

                var hasExclude = !string.IsNullOrWhiteSpace(rawExclude);
                var excludeStatus = EvaluateExclude(rawExclude, targetFile);
                var excluded = excludeStatus is "literal-matched" or "wildcard-or-expression";

                var membershipKind = (projectKind, itemType.ToLowerInvariant(), isLinked) switch
                {
                    ("sqlproj", "build", _) => "sqlproj-build",
                    ("sqlproj", "predeploy", _) => "sqlproj-predeploy",
                    ("sqlproj", "postdeploy", _) => "sqlproj-postdeploy",
                    (_, "embeddedresource", false) => "module-local-resource",
                    (_, "embeddedresource", true) => "linked-resource",
                    (_, "content", _) => "project-content",
                    (_, "none", _) => "project-none",
                    (_, "additionalfiles", _) => "project-additional-file",
                    _ => "project-build"
                };

                string eligibility;
                if (operation == "Update")
                    eligibility = "update-only";
                else if (operation == "Remove")
                    eligibility = "removed";
                else if (operation != "Include")
                    eligibility = "unresolved";
                else if (excludeStatus == "literal-matched")
                    // A literal Exclude on the same element guarantees the file can never survive,
                    // even inside a conditional group, so it is excluded rather than a guarded candidate.
                    eligibility = "excluded";
                else if (guards.Length > 0)
                    eligibility = "guarded";
                else if (excluded)
                    eligibility = "excluded";
                else if (pathStatus != "resolved-in-repo" || targetFile is null)
                    eligibility = "unresolved";
                else
                    eligibility = "included";

                var rec = new FileMembershipRecord(
                    currentPath, startLine, endLine, state.FileMemberships.Count,
                    itemType, operation, includeHash,
                    pathStatus, targetFile, membershipKind,
                    isLinked, safeLink, linkHash,
                    hasExclude, excludeStatus, guards, eligibility);
                state.FileMemberships.Add(rec);

                if (eligibility == "included" && targetFile is not null)
                {
                    if (!activeIncludes.TryGetValue(itemType, out var byPath))
                        activeIncludes[itemType] = byPath = new Dictionary<string, List<FileMembershipRecord>>(StringComparer.OrdinalIgnoreCase);
                    if (!byPath.TryGetValue(targetFile, out var list))
                        byPath[targetFile] = list = [];
                    list.Add(rec);
                }
                else if (eligibility == "guarded" && operation == "Include" && targetFile is not null
                         && !element.Ancestors().Any(a => a.Name.LocalName == "Target"))
                {
                    // Track only evaluation-phase guarded Includes as cancellable by a later
                    // unconditional evaluation-phase Remove; <Target>-scoped Includes execute
                    // after evaluation-phase Removes and must retain competing-owner blocking.
                    if (!guardedIncludes.TryGetValue(itemType, out var byPath))
                        guardedIncludes[itemType] = byPath = new Dictionary<string, List<FileMembershipRecord>>(StringComparer.OrdinalIgnoreCase);
                    if (!byPath.TryGetValue(targetFile, out var list))
                        byPath[targetFile] = list = [];
                    list.Add(rec);
                }
                else if (operation == "Remove")
                {
                    if (activeIncludes.TryGetValue(itemType, out var byPath))
                    {
                        if (targetFile is not null && byPath.TryGetValue(targetFile, out var list))
                        {
                            var newStatus = string.IsNullOrEmpty(guards) ? "removed-by-subsequent-item" : "guarded";
                            foreach (var prior in list) prior.Eligibility = newStatus;
                            if (string.IsNullOrEmpty(guards)) byPath.Remove(targetFile);
                        }
                        else if (targetFile is null && pathStatus is "wildcard-unexpanded" or "unresolved-expression")
                        {
                            // Wildcard or expression Remove makes all prior active includes of THIS item type uncertain.
                            foreach (var prior in byPath.Values.SelectMany(l => l))
                                prior.Eligibility = "guarded";
                            byPath.Clear();
                        }
                    }

                    // An unconditional literal Remove cancels any earlier guarded Include of the same item type,
                    // ensuring a removed conditional Include cannot falsely trigger competing-owners.
                    if (string.IsNullOrEmpty(guards)
                        && targetFile is not null
                        && guardedIncludes.TryGetValue(itemType, out var guardedByPath)
                        && guardedByPath.Remove(targetFile, out var guardedList))
                    {
                        foreach (var prior in guardedList)
                            prior.Eligibility = "removed-by-subsequent-item";
                    }
                }
            }
        }

        private bool ShouldRecordMembershipItem(string itemType, string raw, string? rawLink, string? rawExclude, string? resolvedSqlTarget)
        {
            if (projectKind == "sqlproj") return true;
            if (resolvedSqlTarget is not null) return true;
            if (raw.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                || raw.Contains(".sql", StringComparison.OrdinalIgnoreCase)
                || (rawLink is not null && rawLink.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                || (rawExclude is not null && rawExclude.Contains(".sql", StringComparison.OrdinalIgnoreCase)))
                return true;

            if (itemType.Equals("Build", StringComparison.OrdinalIgnoreCase)
                || itemType.Equals("PreDeploy", StringComparison.OrdinalIgnoreCase)
                || itemType.Equals("PostDeploy", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        private string? EvaluateExclude(string? rawExclude, string? targetFile)
        {
            if (string.IsNullOrWhiteSpace(rawExclude)) return null;
            var parts = rawExclude.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                if (!TryResolveRelativeUnderRoot(root, project.RelativePath, part, out var resolved, out _))
                    return "wildcard-or-expression";
                if (targetFile is not null && string.Equals(resolved, targetFile, StringComparison.OrdinalIgnoreCase))
                    return "literal-matched";
            }
            return "literal-unmatched";
        }

        private static (string Operation, string RawValue) ReadItemOperation(XElement element)
        {
            var ops = element.Attributes()
                .Where(a => a.Name.LocalName is "Include" or "Update" or "Remove")
                .ToArray();
            return ops.Length == 1
                ? (ops[0].Name.LocalName, ops[0].Value)
                : ("Unknown", string.Empty);
        }

        private static string[] SplitSemicolon(string raw)
        {
            var parts = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts.Length == 0 ? [string.Empty] : parts;
        }

        private static string ComputeGuards(XElement element, string inherited)
        {
            var parts = new List<string>();
            if (inherited.Length > 0) parts.Add("Import");
            foreach (var ancestor in element.AncestorsAndSelf().Reverse())
            {
                var name = ancestor.Name.LocalName;
                if (ancestor.Attribute("Condition") is { } condition)
                {
                    var label = name is "Project" or "ItemGroup" or "PropertyGroup" or "Import" or "ImportGroup" or "When" or "Target"
                        ? name
                        : ancestor == element ? name : "Other";
                    parts.Add(label + (condition.Value.Contains("$(TargetFramework)", StringComparison.OrdinalIgnoreCase) ? ":tfm" : ":condition"));
                }
                else if (name is "Choose" or "When" or "Otherwise" or "Target")
                {
                    parts.Add(name);
                }
                if (parts.Count == 8) break;
            }
            return string.Join('/', parts);
        }

        private static string? ReadMetadata(XElement element, string name) =>
            element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim()
            ?? element.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim();

        private static bool SafeAssets(string value) =>
            value.Length <= 128 && value.Split(';', StringSplitOptions.TrimEntries)
                .All(asset => asset.ToLowerInvariant() is "all" or "none" or "compile" or "runtime" or "contentfiles"
                    or "build" or "buildmultitargeting" or "buildtransitive" or "analyzers" or "native");

        private static bool IsSdkStyle(XDocument document) =>
            !string.IsNullOrWhiteSpace(document.Root?.Attribute("Sdk")?.Value)
            || document.Root?.Elements().Any(e =>
                e.Name.LocalName == "Sdk" && !string.IsNullOrWhiteSpace(e.Attribute("Name")?.Value)
                || e.Name.LocalName == "Import" && !string.IsNullOrWhiteSpace(e.Attribute("Sdk")?.Value)
                || e.Name.LocalName == "ImportGroup" && e.Elements().Any(i =>
                    i.Name.LocalName == "Import" && !string.IsNullOrWhiteSpace(i.Attribute("Sdk")?.Value))) == true;

        private static bool TryLoadProjectXml(string fullPath, long knownSizeBytes, out XDocument? document, out string failure)
        {
            document = null;
            failure = "unavailable";
            try
            {
                if (knownSizeBytes > MaxInputBytes || new FileInfo(fullPath).Length > MaxInputBytes)
                {
                    failure = "too-large";
                    return false;
                }
                document = SafeXml.LoadDocument(fullPath);
                return true;
            }
            catch (SafeXmlException ex)
            {
                failure = ex.FailureKind switch
                {
                    SafeXmlFailureKind.TooLarge => "too-large",
                    SafeXmlFailureKind.SecurityRejected => "security-rejected",
                    _ => "malformed"
                };
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failure = "unavailable";
                return false;
            }
        }

        private static int GetLine(XObject node) =>
            node is IXmlLineInfo info && info.HasLineInfo() ? Math.Max(1, info.LineNumber) : 1;

        private static int GetEndLine(XElement element) =>
            element.DescendantsAndSelf().SelectMany(e => e.Attributes().Cast<XObject>().Append(e)).Max(GetLine);
    }

    [GeneratedRegex(@"^Project\(""\{[^""]+\}""\)\s*=\s*""[^""]+""\s*,\s*""(?<path>[^""]+)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SlnProjectLine();

    [GeneratedRegex(@"\bMigrationsAssembly\s*\(\s*""(?<name>[A-Za-z0-9._-]+)""\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex MigrationsAssemblyCall();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeMigrationSetId();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeDspToken();

    [GeneratedRegex(@"^[A-Za-z0-9._/-]{1,256}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeLinkPath();
}
