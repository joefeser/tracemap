using System.Globalization;

namespace TraceMap.Core;

public sealed record CrossAdapterModuleInput(
    string Ecosystem,
    string ModulePath,
    string ModuleKind,
    IReadOnlyList<CodeFact> PackageFacts,
    IReadOnlyList<string> OwnedSqlPaths,
    IReadOnlyList<string> CandidateSqlPaths,
    string? ExplicitEngineIntent = null,
    string? FormatEngine = null,
    string? ConfiguredFamily = null);

public sealed record VerifiedOwnershipSummary(
    string SqlFilePath,
    string OwnershipStatus,
    string OwnerProject,
    string MigrationSetId,
    string ResolvedProviderFamily,
    string ResolvedProviderBasis,
    string DependencyHintFamily,
    bool UseProven,
    bool ProvenanceVerified);

/// <summary>
/// Evaluates layered SQL provider attribution after static project and migration-set ownership
/// has been established. Cleanly separates owner, selected intent, format, configured family,
/// scoped dependency hints (at most Tier2Structural with useProven=false, never a parser switch),
/// and file-local Tier3 textual hints.
/// </summary>
public static class SqlProviderAttributionExtractor
{
    private const string AttributionLimitation =
        "Layered static SQL provider attribution only; separates owner, explicit intent, format control, configured schema provider, scoped dependency hints (useProven=false, never a parser switch), and file-local textual hints. Runtime provider, connection, and SQL execution are not proven.";
    private const string GapLimitation =
        "SQL provider attribution observed conflicting, invalid, or incomplete evidence across layers; unresolved layers stay unknown.";

    private static readonly Dictionary<string, string> NuGetProviderFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Npgsql"] = "postgresql",
        ["Npgsql.EntityFrameworkCore.PostgreSQL"] = "postgresql",
        ["Npgsql.NetTopologySuite"] = "postgresql",
        ["Npgsql.NodaTime"] = "postgresql",
        ["Npgsql.OpenTelemetry"] = "postgresql",
        ["Marten"] = "postgresql",
        ["Microsoft.Data.SqlClient"] = "sqlserver",
        ["System.Data.SqlClient"] = "sqlserver",
        ["Microsoft.EntityFrameworkCore.SqlServer"] = "sqlserver",
        ["Microsoft.Data.Sqlite"] = "sqlite",
        ["Microsoft.Data.Sqlite.Core"] = "sqlite",
        ["System.Data.SQLite"] = "sqlite",
        ["System.Data.SQLite.Core"] = "sqlite",
        ["Microsoft.EntityFrameworkCore.Sqlite"] = "sqlite",
        ["Microsoft.EntityFrameworkCore.Sqlite.Core"] = "sqlite",
        ["sqlite-net-pcl"] = "sqlite",
        ["MySqlConnector"] = "mysql",
        ["MySql.Data"] = "mysql",
        ["Pomelo.EntityFrameworkCore.MySql"] = "mysql",
        ["MySql.EntityFrameworkCore"] = "mysql",
        ["Oracle.ManagedDataAccess"] = "oracle",
        ["Oracle.ManagedDataAccess.Core"] = "oracle",
        ["Oracle.EntityFrameworkCore"] = "oracle"
    };

    private static readonly Dictionary<string, string> MavenProviderFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["org.postgresql:postgresql"] = "postgresql",
        ["io.r2dbc:r2dbc-postgresql"] = "postgresql",
        ["com.impossibl.pgjdbc-ng:pgjdbc-ng"] = "postgresql",
        ["com.microsoft.sqlserver:mssql-jdbc"] = "sqlserver",
        ["io.r2dbc:r2dbc-mssql"] = "sqlserver",
        ["org.xerial:sqlite-jdbc"] = "sqlite",
        ["com.mysql:mysql-connector-j"] = "mysql",
        ["mysql:mysql-connector-java"] = "mysql",
        ["org.mariadb.jdbc:mariadb-java-client"] = "mysql",
        ["com.oracle.database.jdbc:ojdbc8"] = "oracle",
        ["com.oracle.database.jdbc:ojdbc11"] = "oracle",
        ["com.oracle.database.jdbc:ojdbc17"] = "oracle"
    };

    private static readonly Dictionary<string, string> PythonProviderFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["psycopg"] = "postgresql",
        ["psycopg2"] = "postgresql",
        ["psycopg2-binary"] = "postgresql",
        ["asyncpg"] = "postgresql",
        ["pg8000"] = "postgresql",
        ["pymssql"] = "sqlserver",
        ["mssql-python"] = "sqlserver",
        ["aiosqlite"] = "sqlite",
        ["pysqlite3"] = "sqlite",
        ["pysqlite3-binary"] = "sqlite",
        ["pymysql"] = "mysql",
        ["mysqlclient"] = "mysql",
        ["mysql-connector-python"] = "mysql",
        ["aiomysql"] = "mysql",
        ["mariadb"] = "mysql",
        ["oracledb"] = "oracle",
        ["cx-oracle"] = "oracle"
    };

    private static readonly HashSet<string> AllowedOwnershipExtractorVersions = new(StringComparer.Ordinal)
    {
        ScannerVersions.ProjectOwnershipExtractor
    };

    private static readonly HashSet<string> AllowedAttributionExtractorVersions = new(StringComparer.Ordinal)
    {
        ScannerVersions.SqlProviderAttributionExtractor
    };

    public static IReadOnlyList<CodeFact> Extract(ScanManifest manifest, IReadOnlyList<CodeFact> facts)
    {
        var ownershipFacts = facts
            .Where(f => f.FactType == FactTypes.SqlFileOwnershipResolved)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
        if (ownershipFacts.Length == 0)
            return [];

        var purposeByProject = facts
            .Where(f => f.FactType == FactTypes.ProjectPurposeDeclared && !string.IsNullOrWhiteSpace(f.ProjectPath))
            .GroupBy(f => f.ProjectPath!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var qualifiedPackagesByProject = facts
            .Where(f => f.FactType == FactTypes.PackageReferenced
                && f.RuleId == RuleIds.ProjectFile
                && !ProjectFileReader.IsUnqualifiedProjectReference(f.FactType, f.RuleId, f.Evidence.ExtractorVersion, f.Properties)
                && !string.IsNullOrWhiteSpace(f.ProjectPath))
            .GroupBy(f => f.ProjectPath!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var unqualifiedOpsByProject = facts
            .Where(f => f.FactType == FactTypes.NuGetPackageOperation
                && f.RuleId == RuleIds.ProjectFile
                && !string.IsNullOrWhiteSpace(f.ProjectPath))
            .GroupBy(f => f.ProjectPath!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var hasCentralProviderPins = facts.Any(f =>
            f.FactType == FactTypes.CentralPackageVersionDeclared
            && f.TargetSymbol is not null
            && NuGetProviderFamilies.ContainsKey(f.TargetSymbol));

        var contextDeclaredBySql = facts
            .Where(f => f.FactType == FactTypes.SqlExecutionContextDeclared)
            .GroupBy(SqlPathOfContextFact, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var contextCandidatesBySql = facts
            .Where(f => f.FactType == FactTypes.SqlExecutionContextCandidate)
            .GroupBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var contextGapsBySql = facts
            .Where(f => f.FactType == FactTypes.AnalysisGap && f.RuleId == RuleIds.DatabaseSqlContextGap)
            .GroupBy(SqlPathOfContextFact, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var snapshotBySql = facts
            .Where(f => f.FactType == FactTypes.PostgresSchemaSnapshotDeclared)
            .GroupBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var migrationFilesBySql = facts
            .Where(f => f.FactType is FactTypes.SqlMigrationFileDeclared or FactTypes.PostgresMigrationFileDeclared)
            .Select(f => f.Evidence.FilePath)
            .ToHashSet(StringComparer.Ordinal);

        var schemaGapsBySql = facts
            .Where(f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId is RuleIds.DatabaseSqlSchemaMigrationGap or RuleIds.DatabasePostgresSchemaMigrationGap)
            .GroupBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var emitted = new List<CodeFact>();
        foreach (var ownership in ownershipFacts)
        {
            var sqlPath = ownership.Evidence.FilePath;
            var ownershipStatus = ownership.Properties.GetValueOrDefault("ownershipStatus") ?? "unowned";
            var ownerProject = ownership.Properties.GetValueOrDefault("ownerProject") ?? "unknown";
            var ownershipBasis = ownership.Properties.GetValueOrDefault("ownershipBasis") ?? "none";
            var migrationSetId = ownership.Properties.GetValueOrDefault("migrationSetId") ?? "unknown";

            // Layer 2: Selected intent (from #453 directives/sidecars + sql-ownership/v1 explicit engine).
            var (selectedIntentEngine, selectedIntentStatus, selectedIntentSource) = ResolveSelectedIntent(
                ownership,
                contextDeclaredBySql.GetValueOrDefault(sqlPath) ?? [],
                contextGapsBySql.GetValueOrDefault(sqlPath) ?? []);

            // Layer 3: Format control (pg-dump / tracemap-directive-v1 snapshot).
            var snapshot = snapshotBySql.GetValueOrDefault(sqlPath);
            var formatKind = snapshot?.Properties.GetValueOrDefault("snapshotFormat") ?? "none";
            var formatEngine = snapshot is not null ? "postgresql" : "unknown";

            // Layer 4: Configured family (.sqlproj DSP when statically owned by that .sqlproj).
            var configuredFamily = "unknown";
            var configuredFamilySource = "none";
            if (ownershipStatus == "owned"
                && purposeByProject.TryGetValue(ownerProject, out var ownerPurpose)
                && ownerPurpose.Properties.GetValueOrDefault("projectKind") == "sqlproj"
                && ownerPurpose.Properties.GetValueOrDefault("dspStatus") == "recognized"
                && ownerPurpose.Properties.GetValueOrDefault("dspFamily") is { Length: > 0 } dspFam
                && dspFam != "unknown")
            {
                configuredFamily = dspFam;
                configuredFamilySource = "dsp";
            }

            // Layer 5: Scoped dependency hints (ONLY when owned AND owning project is production-hint eligible).
            var depHint = ResolveDotNetDependencyHint(
                ownershipStatus,
                ownerProject,
                purposeByProject.GetValueOrDefault(ownerProject),
                qualifiedPackagesByProject.GetValueOrDefault(ownerProject) ?? [],
                unqualifiedOpsByProject.GetValueOrDefault(ownerProject) ?? [],
                hasCentralProviderPins);

            // File-local textual/syntax hints (strictly local to this file, Tier3SyntaxOrTextual).
            var (textualHintFamily, textualHintStatus, textualHintTier, localMarkers, hasPgMarkers, hasNonPgConflictMarkers) =
                ResolveLocalTextualHints(
                    contextCandidatesBySql.GetValueOrDefault(sqlPath) ?? [],
                    schemaGapsBySql.GetValueOrDefault(sqlPath) ?? []);

            // Parse status (FX-10: ownership/provider hints never rescue a failed parse).
            var parseStatus = ResolveParseStatus(
                sqlPath,
                migrationFilesBySql.Contains(sqlPath),
                contextGapsBySql.GetValueOrDefault(sqlPath) ?? [],
                schemaGapsBySql.GetValueOrDefault(sqlPath) ?? []);

            EmitAttributionFactAndGaps(
                manifest,
                sqlPath,
                ownershipStatus,
                ownerProject,
                ownershipBasis,
                migrationSetId,
                selectedIntentEngine,
                selectedIntentStatus,
                selectedIntentSource,
                formatKind,
                formatEngine,
                configuredFamily,
                configuredFamilySource,
                depHint,
                textualHintFamily,
                textualHintStatus,
                textualHintTier,
                localMarkers,
                hasPgMarkers,
                hasNonPgConflictMarkers,
                parseStatus,
                emitted);
        }

        return emitted
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.FactType, StringComparer.Ordinal)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Adapter-agnostic evaluation for Maven (#1027) and Python (#1028) modules, preserving exact
    /// paths/case, declared dependency scope, requirements include roles, project purpose, and
    /// strict permutation invariance.
    /// </summary>
    public static IReadOnlyList<CodeFact> EvaluateCrossAdapter(
        ScanManifest manifest,
        IReadOnlyList<CrossAdapterModuleInput> modules,
        IReadOnlyList<string> allSqlPaths)
    {
        var orderedModules = modules
            .OrderBy(m => m.ModulePath, StringComparer.Ordinal)
            .ThenBy(m => m.Ecosystem, StringComparer.Ordinal)
            .ToArray();
        var orderedSql = allSqlPaths
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        var facts = new List<CodeFact>();
        var purposeByModule = new Dictionary<string, ProjectPurposeAssessment>(StringComparer.Ordinal);
        foreach (var module in orderedModules)
        {
            var purpose = ProjectPurposeClassifier.Classify(new ProjectPurposeInput(module.ModulePath, module.ModuleKind));
            purposeByModule[module.ModulePath] = purpose;
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.ProjectPurposeDeclared,
                RuleIds.ProjectPurpose,
                purpose.EvidenceTier,
                new EvidenceSpan(module.ModulePath, 1, 1, null, nameof(ProjectOwnershipExtractor), ScannerVersions.ProjectOwnershipExtractor),
                projectPath: module.ModulePath,
                targetSymbol: purpose.ProjectPurpose,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ecosystem"] = module.Ecosystem,
                    ["hasPurposeConflict"] = purpose.HasConflict ? "true" : "false",
                    ["hasPurposeUncertainty"] = purpose.HasUncertainty ? "true" : "false",
                    ["limitation"] = AttributionLimitation,
                    ["productionHintEligibility"] = purpose.ProductionHintEligibility,
                    ["projectKind"] = module.ModuleKind,
                    ["projectPath"] = module.ModulePath,
                    ["projectPurpose"] = purpose.ProjectPurpose,
                    ["purposeBasis"] = purpose.PurposeBasis,
                    ["purposeSignals"] = string.Join(',', purpose.PurposeSignals)
                }));
        }

        foreach (var sqlPath in orderedSql)
        {
            var owners = orderedModules
                .Where(m => m.OwnedSqlPaths.Contains(sqlPath, StringComparer.Ordinal))
                .OrderBy(m => m.ModulePath, StringComparer.Ordinal)
                .ToArray();
            var candidates = orderedModules
                .Where(m => m.CandidateSqlPaths.Contains(sqlPath, StringComparer.Ordinal))
                .Select(m => m.ModulePath)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();

            string ownershipStatus;
            string ownerProject = "unknown";
            string ownershipBasis = "none";
            string migrationSetId = "unknown";
            CrossAdapterModuleInput? soleOwner = null;
            if (owners.Length > 1)
            {
                ownershipStatus = "competing-owners";
                facts.Add(AttributionGap(manifest, sqlPath, null, "sql-ownership-competing-owners",
                    ("competingOwners", string.Join(',', owners.Select(o => o.ModulePath)))));
            }
            else if (owners.Length == 1)
            {
                soleOwner = owners[0];
                ownershipStatus = "owned";
                ownerProject = soleOwner.ModulePath;
                ownershipBasis = "module-local-resource";
                migrationSetId = ProjectOwnershipExtractor.DeriveStableMigrationSetId(
                    ownerProject,
                    ProjectOwnershipExtractor.NormalizeDirectory(sqlPath),
                    "module-local-resource");
            }
            else
            {
                ownershipStatus = "unowned";
                facts.Add(AttributionGap(manifest, sqlPath, null, "sql-ownership-unowned"));
            }

            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.SqlFileOwnershipResolved,
                RuleIds.DatabaseSqlOwnership,
                ownershipStatus == "owned" ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier4Unknown,
                new EvidenceSpan(sqlPath, 1, 1, null, nameof(ProjectOwnershipExtractor), ScannerVersions.ProjectOwnershipExtractor),
                projectPath: ownershipStatus == "owned" ? ownerProject : null,
                sourceSymbol: sqlPath,
                targetSymbol: ownerProject,
                contractElement: migrationSetId,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["candidateOwners"] = string.Join(',', candidates),
                    ["candidateReasons"] = candidates.Length > 0 ? "nearest-directory" : string.Empty,
                    ["migrationSetBasis"] = ownershipStatus == "owned" ? "derived-stable-scope" : "unowned",
                    ["migrationSetId"] = migrationSetId,
                    ["ownerProject"] = ownerProject,
                    ["ownershipBasis"] = ownershipBasis,
                    ["ownershipStatus"] = ownershipStatus,
                    ["sqlPath"] = sqlPath
                }));

            var depHint = soleOwner is null
                ? DependencyHintResolution.Unowned
                : ResolveCrossAdapterDependencyHint(soleOwner, purposeByModule[soleOwner.ModulePath]);

            var intentEngine = soleOwner?.ExplicitEngineIntent is { Length: > 0 } e && e != "unknown" ? e : "unknown";
            var intentStatus = intentEngine != "unknown" ? "declared" : "none";
            var formatEngine = soleOwner?.FormatEngine is { Length: > 0 } f && f != "unknown" ? f : "unknown";
            var configured = soleOwner?.ConfiguredFamily is { Length: > 0 } c && c != "unknown" ? c : "unknown";

            EmitAttributionFactAndGaps(
                manifest,
                sqlPath,
                ownershipStatus,
                ownerProject,
                ownershipBasis,
                migrationSetId,
                intentEngine,
                intentStatus,
                intentStatus == "declared" ? "explicit-intent" : "none",
                formatEngine != "unknown" ? "format-control" : "none",
                formatEngine,
                configured,
                configured != "unknown" ? "configured" : "none",
                depHint,
                "unknown",
                "none",
                "none",
                [],
                hasPgMarkers: false,
                hasNonPgConflictMarkers: false,
                "parsed-or-not-ddl",
                facts);
        }

        return facts
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.FactType, StringComparer.Ordinal)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Reads verified static ownership and attribution facts from a scan or index. Historical
    /// pre-#1029 rows without ownership facts never manufacture ownership, and rows with
    /// incompatible commit/extractor provenance are rejected and returned in
    /// <paramref name="provenanceGapFactIds"/>.
    /// </summary>
    public static IReadOnlyList<VerifiedOwnershipSummary> ReadVerifiedOwnershipAndAttribution(
        ScanManifest manifest,
        IReadOnlyList<CodeFact> facts,
        out IReadOnlyList<string> provenanceGapFactIds)
    {
        var gapIds = new List<string>();
        var verifiedOwnership = new Dictionary<string, CodeFact>(StringComparer.Ordinal);
        var verifiedAttribution = new Dictionary<string, CodeFact>(StringComparer.Ordinal);

        foreach (var fact in facts.OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal).ThenBy(f => f.FactId, StringComparer.Ordinal))
        {
            if (fact.FactType == FactTypes.SqlFileOwnershipResolved)
            {
                if (!HasCompatibleProvenance(manifest, fact, RuleIds.DatabaseSqlOwnership, AllowedOwnershipExtractorVersions))
                {
                    gapIds.Add(fact.FactId);
                    continue;
                }
                verifiedOwnership.TryAdd(fact.Evidence.FilePath, fact);
            }
            else if (fact.FactType == FactTypes.SqlProviderAttributionResolved)
            {
                if (!HasCompatibleProvenance(manifest, fact, RuleIds.DatabaseSqlProviderAttribution, AllowedAttributionExtractorVersions))
                {
                    gapIds.Add(fact.FactId);
                    continue;
                }
                verifiedAttribution.TryAdd(fact.Evidence.FilePath, fact);
            }
        }

        provenanceGapFactIds = gapIds.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var results = new List<VerifiedOwnershipSummary>();
        foreach (var (sqlPath, own) in verifiedOwnership.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            verifiedAttribution.TryGetValue(sqlPath, out var attr);
            results.Add(new VerifiedOwnershipSummary(
                sqlPath,
                own.Properties.GetValueOrDefault("ownershipStatus") ?? "unknown",
                own.Properties.GetValueOrDefault("ownerProject") ?? "unknown",
                own.Properties.GetValueOrDefault("migrationSetId") ?? "unknown",
                attr?.Properties.GetValueOrDefault("resolvedProviderFamily") ?? "unknown",
                attr?.Properties.GetValueOrDefault("resolvedProviderBasis") ?? "unknown",
                attr?.Properties.GetValueOrDefault("dependencyHintFamily") ?? "unknown",
                UseProven: false,
                ProvenanceVerified: true));
        }
        return results;
    }

    internal static bool HasCompatibleProvenance(
        ScanManifest manifest,
        CodeFact fact,
        string expectedRuleId,
        HashSet<string> allowedVersions) =>
        fact.Evidence is not null
        && string.Equals(fact.RuleId, expectedRuleId, StringComparison.Ordinal)
        && string.Equals(fact.CommitSha, manifest.CommitSha, StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(fact.Evidence.FilePath)
        && allowedVersions.Contains(fact.Evidence.ExtractorVersion);

    private static (string Engine, string Status, string Source) ResolveSelectedIntent(
        CodeFact ownership,
        CodeFact[] contextDeclared,
        CodeFact[] contextGaps)
    {
        var hasInvalidContext = contextGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") is
            "invalid-context-directive"
            or "invalid-context-sidecar"
            or "invalid-context-sidecar-step"
            or "ambiguous-context-sidecar-ordinal"
            or "context-sidecar-read-or-parse-failed");
        var hasConflictingContext = contextGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") == "conflicting-declarations");

        var mappingStatus = ownership.Properties.GetValueOrDefault("mappingIntentStatus");
        var mappingEngine = ownership.Properties.GetValueOrDefault("mappingIntentEngine");

        if (hasInvalidContext || mappingStatus == "invalid")
            return ("unknown", "invalid", "invalid-declaration");

        if (hasConflictingContext || mappingStatus == "conflicting")
            return ("unknown", "conflicting", "conflicting-declarations");

        var engines = new SortedSet<string>(StringComparer.Ordinal);
        var sources = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var declared in contextDeclared)
        {
            if (declared.Properties.GetValueOrDefault("engineEvidence") == SqlEngineEvidence.Conflicting)
                return ("unknown", "conflicting", "conflicting-declarations");
            var eng = declared.Properties.GetValueOrDefault("engineFamily");
            if (declared.Properties.GetValueOrDefault("engineEvidence") == SqlEngineEvidence.Declared
                && !string.IsNullOrWhiteSpace(eng)
                && eng != "unknown")
            {
                engines.Add(eng);
                sources.Add(declared.Properties.GetValueOrDefault("declarationSource") ?? "sql-context");
            }
        }

        if (mappingStatus == "declared" && !string.IsNullOrWhiteSpace(mappingEngine) && mappingEngine != "unknown")
        {
            engines.Add(mappingEngine);
            sources.Add("ownership-mapping");
        }

        if (engines.Count > 1)
            return ("unknown", "conflicting", string.Join(',', sources));
        if (engines.Count == 1)
            return (engines.First(), "declared", string.Join(',', sources));
        return ("unknown", "none", "none");
    }

    private sealed record DependencyHintResolution(
        string Family,
        string Status,
        string Tier,
        IReadOnlyList<string> Packages,
        IReadOnlyList<string> ConflictingFamilies,
        int SameFamilyCount)
    {
        public static readonly DependencyHintResolution Unowned = new("unknown", "unowned", EvidenceTiers.Tier4Unknown, [], [], 0);
    }

    private static DependencyHintResolution ResolveDotNetDependencyHint(
        string ownershipStatus,
        string ownerProject,
        CodeFact? ownerPurpose,
        CodeFact[] qualifiedPackages,
        CodeFact[] unqualifiedOps,
        bool hasCentralProviderPins)
    {
        if (ownershipStatus != "owned" || string.IsNullOrWhiteSpace(ownerProject) || ownerProject == "unknown")
            return DependencyHintResolution.Unowned;

        var eligibility = ownerPurpose?.Properties.GetValueOrDefault("productionHintEligibility") ?? "ineligible-uncertain-purpose";
        if (eligibility != "eligible-when-owned")
            return new DependencyHintResolution("unknown", "ineligible-project-purpose", EvidenceTiers.Tier4Unknown, [], [], 0);

        var matchedPackages = new SortedSet<string>(StringComparer.Ordinal);
        var matchedFamilies = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var pkg in qualifiedPackages)
        {
            var id = pkg.TargetSymbol ?? pkg.Properties.GetValueOrDefault("packageName");
            if (id is not null && NuGetProviderFamilies.TryGetValue(id, out var family))
            {
                matchedPackages.Add(id);
                matchedFamilies.Add(family);
            }
        }

        if (matchedFamilies.Count > 1)
            return new DependencyHintResolution("unknown", "conflicting-families", EvidenceTiers.Tier4Unknown, matchedPackages.ToArray(), matchedFamilies.ToArray(), 0);

        if (matchedFamilies.Count == 1)
            return new DependencyHintResolution(matchedFamilies.First(), "unique-unguarded-direct", EvidenceTiers.Tier2Structural, matchedPackages.ToArray(), [], matchedPackages.Count);

        // No qualified unguarded direct provider package; preserve exact audit status.
        var providerOps = unqualifiedOps
            .Where(op => op.Properties.GetValueOrDefault("packageName") is { } name && NuGetProviderFamilies.ContainsKey(name))
            .ToArray();
        if (providerOps.Any(op => op.Properties.GetValueOrDefault("reason") is "guarded" or "unresolved-import" or "conditional-or-repeated-metadata"))
            return new DependencyHintResolution("unknown", "guarded-only", EvidenceTiers.Tier4Unknown, [], [], 0);
        if (providerOps.Any(op => op.Properties.GetValueOrDefault("operation") == "Update"))
            return new DependencyHintResolution("unknown", "update-only", EvidenceTiers.Tier4Unknown, [], [], 0);
        if (hasCentralProviderPins)
            return new DependencyHintResolution("unknown", "cpm-pin-only-not-direct", EvidenceTiers.Tier4Unknown, [], [], 0);

        return new DependencyHintResolution("unknown", "none", EvidenceTiers.Tier4Unknown, [], [], 0);
    }

    private static DependencyHintResolution ResolveCrossAdapterDependencyHint(
        CrossAdapterModuleInput module,
        ProjectPurposeAssessment purpose)
    {
        if (purpose.ProductionHintEligibility != "eligible-when-owned")
            return new DependencyHintResolution("unknown", "ineligible-project-purpose", EvidenceTiers.Tier4Unknown, [], [], 0);

        var matchedPackages = new SortedSet<string>(StringComparer.Ordinal);
        var matchedFamilies = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var pkg in module.PackageFacts)
        {
            var name = pkg.TargetSymbol ?? pkg.Properties.GetValueOrDefault("packageName");
            if (string.IsNullOrWhiteSpace(name)) continue;

            if (module.Ecosystem.Equals("maven", StringComparison.OrdinalIgnoreCase))
            {
                var role = pkg.Properties.GetValueOrDefault("declarationRole") ?? "direct-dependency";
                var scope = pkg.Properties.GetValueOrDefault("dependencyScope") ?? "unknown";
                if (role != "direct-dependency") continue;
                if (scope is not ("compile" or "runtime")) continue;
                if (MavenProviderFamilies.TryGetValue(name, out var family))
                {
                    matchedPackages.Add(name);
                    matchedFamilies.Add(family);
                }
            }
            else if (module.Ecosystem.Equals("pypi", StringComparison.OrdinalIgnoreCase)
                     || module.Ecosystem.Equals("python", StringComparison.OrdinalIgnoreCase))
            {
                var scope = pkg.Properties.GetValueOrDefault("dependencyScope") ?? "unknown";
                var fileRole = pkg.Properties.GetValueOrDefault("requirementsFileRole");
                var targetRole = pkg.Properties.GetValueOrDefault("requirementsTargetRole");
                if (scope != "runtime") continue;
                if (fileRole is not null && fileRole != "conventional-runtime") continue;
                if (targetRole is not null && targetRole != "conventional-runtime") continue;
                var normalizedPy = NormalizePythonPackageName(name);
                if (PythonProviderFamilies.TryGetValue(normalizedPy, out var family))
                {
                    matchedPackages.Add(normalizedPy);
                    matchedFamilies.Add(family);
                }
            }
        }

        if (matchedFamilies.Count > 1)
            return new DependencyHintResolution("unknown", "conflicting-families", EvidenceTiers.Tier4Unknown, matchedPackages.ToArray(), matchedFamilies.ToArray(), 0);
        if (matchedFamilies.Count == 1)
            return new DependencyHintResolution(matchedFamilies.First(), "unique-unguarded-direct", EvidenceTiers.Tier2Structural, matchedPackages.ToArray(), [], matchedPackages.Count);
        return new DependencyHintResolution("unknown", "none", EvidenceTiers.Tier4Unknown, [], [], 0);
    }

    private static string NormalizePythonPackageName(string name) =>
        name.Trim().ToLowerInvariant().Replace('_', '-').Replace('.', '-');

    private static (string Family, string Status, string Tier, string[] Markers, bool HasPgMarkers, bool HasNonPgConflictMarkers)
        ResolveLocalTextualHints(CodeFact[] candidates, CodeFact[] schemaGaps)
    {
        var markers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var fact in candidates.Concat(schemaGaps))
        {
            var raw = fact.Properties.GetValueOrDefault("dialectMarkers");
            if (string.IsNullOrWhiteSpace(raw)) continue;
            foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                markers.Add(token);
        }

        if (markers.Count == 0)
            return ("unknown", "none", "none", [], false, false);

        var hasPg = markers.Any(SqlEngineEvidence.IsPostgreSqlMarker);
        var hasConflict = markers.Any(SqlEngineEvidence.IsConflictMarker);
        if (hasPg && hasConflict)
            return ("unknown", "conflicting-local-markers", EvidenceTiers.Tier3SyntaxOrTextual, markers.ToArray(), true, true);
        if (hasPg)
            return ("postgresql", "inferred-local", EvidenceTiers.Tier3SyntaxOrTextual, markers.ToArray(), true, false);
        return ("unknown", "non-postgres-markers-local", EvidenceTiers.Tier3SyntaxOrTextual, markers.ToArray(), false, true);
    }

    private static string ResolveParseStatus(
        string sqlPath,
        bool hasMigrationFileFact,
        CodeFact[] contextGaps,
        CodeFact[] schemaGaps)
    {
        if (contextGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") == "sql-file-read-failed")
            || schemaGaps.Any(g => g.Properties.GetValueOrDefault("classification") == "SqlFileUnavailable"))
            return "read-failed";

        var hasParseFailureGap = schemaGaps.Any(g =>
            g.Properties.GetValueOrDefault("classification") is "UnsupportedSchemaDdlShape" or "IncompleteDdlStatement");
        if (hasParseFailureGap)
            return hasMigrationFileFact ? "partial" : "failed-or-unsupported";

        return "parsed-or-not-ddl";
    }

    private static void EmitAttributionFactAndGaps(
        ScanManifest manifest,
        string sqlPath,
        string ownershipStatus,
        string ownerProject,
        string ownershipBasis,
        string migrationSetId,
        string selectedIntentEngine,
        string selectedIntentStatus,
        string selectedIntentSource,
        string formatKind,
        string formatEngine,
        string configuredFamily,
        string configuredFamilySource,
        DependencyHintResolution depHint,
        string textualHintFamily,
        string textualHintStatus,
        string textualHintTier,
        string[] localMarkers,
        bool hasPgMarkers,
        bool hasNonPgConflictMarkers,
        string parseStatus,
        List<CodeFact> emitted)
    {
        if (depHint.Status == "conflicting-families")
        {
            emitted.Add(AttributionGap(
                manifest,
                sqlPath,
                ownershipStatus == "owned" ? ownerProject : null,
                "sql-attribution-conflicting-dependency-families",
                ("conflictingDependencyFamilies", string.Join(',', depHint.ConflictingFamilies))));
        }

        string resolvedFamily;
        string resolvedBasis;
        string resolvedTier;
        var lowerLayerDisagreement = false;

        if (selectedIntentStatus is "invalid" or "conflicting")
        {
            resolvedFamily = "unknown";
            resolvedBasis = selectedIntentStatus == "invalid" ? "invalid-intent" : "conflicting-intent";
            resolvedTier = EvidenceTiers.Tier4Unknown;
            emitted.Add(AttributionGap(
                manifest,
                sqlPath,
                ownershipStatus == "owned" ? ownerProject : null,
                "sql-attribution-" + resolvedBasis));
        }
        else if (selectedIntentStatus == "declared")
        {
            resolvedFamily = selectedIntentEngine;
            resolvedBasis = "selected-intent";
            resolvedTier = EvidenceTiers.Tier2Structural;

            // Valid explicit intent wins, but ANY lower-layer disagreement produces a review gap!
            var lowerDisagrees =
                (formatEngine != "unknown" && formatEngine != selectedIntentEngine)
                || (configuredFamily != "unknown" && configuredFamily != selectedIntentEngine)
                || (depHint.Family != "unknown" && depHint.Family != selectedIntentEngine)
                || MarkersConflictWithFamily(selectedIntentEngine, hasPgMarkers, hasNonPgConflictMarkers);
            if (lowerDisagrees)
            {
                lowerLayerDisagreement = true;
                emitted.Add(AttributionGap(
                    manifest,
                    sqlPath,
                    ownershipStatus == "owned" ? ownerProject : null,
                    "sql-attribution-intent-lower-layer-disagreement",
                    ("selectedIntentEngine", selectedIntentEngine),
                    ("configuredFamily", configuredFamily),
                    ("dependencyHintFamily", depHint.Family),
                    ("formatEngine", formatEngine)));
            }
        }
        else
        {
            // No explicit intent: check format, configured family, and scoped dependency hint for conflicts.
            var weakerFamilies = new[] { formatEngine, configuredFamily, depHint.Family }
                .Where(f => f != "unknown")
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var weakerConflict = weakerFamilies.Length > 1
                || (weakerFamilies.Length == 1 && MarkersConflictWithFamily(weakerFamilies[0], hasPgMarkers, hasNonPgConflictMarkers))
                || depHint.Status == "conflicting-families";

            if (weakerConflict)
            {
                resolvedFamily = "unknown";
                resolvedBasis = "conflicting-inference";
                resolvedTier = EvidenceTiers.Tier4Unknown;
                emitted.Add(AttributionGap(
                    manifest,
                    sqlPath,
                    ownershipStatus == "owned" ? ownerProject : null,
                    "sql-attribution-conflicting-inference"));
            }
            else if (formatEngine != "unknown")
            {
                resolvedFamily = formatEngine;
                resolvedBasis = "format-control";
                resolvedTier = EvidenceTiers.Tier2Structural;
            }
            else if (configuredFamily != "unknown")
            {
                resolvedFamily = configuredFamily;
                resolvedBasis = "configured-dsp";
                resolvedTier = EvidenceTiers.Tier2Structural;
            }
            else if (depHint.Family != "unknown")
            {
                resolvedFamily = depHint.Family;
                resolvedBasis = "scoped-dependency-hint";
                resolvedTier = EvidenceTiers.Tier2Structural;
            }
            else
            {
                resolvedFamily = "unknown";
                resolvedBasis = "unknown";
                resolvedTier = EvidenceTiers.Tier4Unknown;
            }
        }

        var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["configuredFamily"] = configuredFamily,
            ["configuredFamilySource"] = configuredFamilySource,
            ["dependencyHintFamily"] = depHint.Family,
            ["dependencyHintStatus"] = depHint.Status,
            ["dependencyHintTier"] = depHint.Tier,
            ["formatEngine"] = formatEngine,
            ["formatKind"] = formatKind,
            ["limitation"] = AttributionLimitation,
            ["lowerLayerDisagreement"] = lowerLayerDisagreement ? "true" : "false",
            ["migrationSetId"] = migrationSetId,
            ["ownerProject"] = ownerProject,
            ["ownershipBasis"] = ownershipBasis,
            ["ownershipStatus"] = ownershipStatus,
            ["parseStatus"] = parseStatus,
            ["parserSwitchAllowed"] = "false",
            ["resolvedProviderBasis"] = resolvedBasis,
            ["resolvedProviderFamily"] = resolvedFamily,
            ["selectedIntentEngine"] = selectedIntentEngine,
            ["selectedIntentSource"] = selectedIntentSource,
            ["selectedIntentStatus"] = selectedIntentStatus,
            ["textualHintFamily"] = textualHintFamily,
            ["textualHintStatus"] = textualHintStatus,
            ["textualHintTier"] = textualHintTier,
            ["useProven"] = "false"
        };

        if (depHint.Packages.Count > 0)
            props["dependencyHintPackages"] = string.Join(',', depHint.Packages);
        if (depHint.SameFamilyCount > 0)
            props["sameFamilyPackageCount"] = depHint.SameFamilyCount.ToString(CultureInfo.InvariantCulture);
        if (depHint.ConflictingFamilies.Count > 0)
            props["conflictingDependencyFamilies"] = string.Join(',', depHint.ConflictingFamilies);
        if (localMarkers.Length > 0)
            props["dialectMarkers"] = string.Join(',', localMarkers);

        emitted.Add(FactFactory.Create(
            manifest,
            FactTypes.SqlProviderAttributionResolved,
            RuleIds.DatabaseSqlProviderAttribution,
            resolvedTier,
            new EvidenceSpan(sqlPath, 1, 1, null, nameof(SqlProviderAttributionExtractor), ScannerVersions.SqlProviderAttributionExtractor),
            projectPath: ownershipStatus == "owned" ? ownerProject : null,
            sourceSymbol: sqlPath,
            targetSymbol: resolvedFamily,
            contractElement: migrationSetId,
            properties: props));
    }

    private static bool MarkersConflictWithFamily(string family, bool hasPgMarkers, bool hasNonPgConflictMarkers) =>
        family switch
        {
            "postgresql" => hasNonPgConflictMarkers,
            "sqlserver" or "sqlite" or "mysql" or "oracle" => hasPgMarkers,
            _ => false
        };

    private static string SqlPathOfContextFact(CodeFact fact)
    {
        var path = fact.Evidence.FilePath;
        return path.EndsWith(SqlExecutionContextExtractor.SidecarSuffix, StringComparison.Ordinal)
            ? path[..^SqlExecutionContextExtractor.SidecarSuffix.Length]
            : path;
    }

    private static CodeFact AttributionGap(
        ScanManifest manifest,
        string sqlPath,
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
            new EvidenceSpan(sqlPath, 1, 1, null, nameof(SqlProviderAttributionExtractor), ScannerVersions.SqlProviderAttributionExtractor),
            projectPath: projectPath,
            properties: props);
    }
}
