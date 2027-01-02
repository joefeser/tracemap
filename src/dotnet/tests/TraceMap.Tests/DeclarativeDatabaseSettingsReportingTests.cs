using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceMap.Combine;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class DeclarativeDatabaseSettingsReportingTests
{
    private const string SecretSentinel = "SECRET_SENTINEL_1031_PG_PASS_NEVER_LEAK";
    private const string SecretConnectionUrl = $"postgresql://admin:{SecretSentinel}@prod.db.internal:5432/orders";

    [Fact]
    public void Rule_catalog_registers_all_cross_adapter_declarative_db_settings_rules_and_explorer_rule()
    {
        var catalog = File.ReadAllText(Path.Combine(FindRepoRoot(), "rules", "rule-catalog.yml"));
        var expectedRules = new[]
        {
            RuleIds.TypeScriptDeclarativeDbSettings,
            RuleIds.TypeScriptDatabaseSqlResource,
            RuleIds.TypeScriptDeclarativeDbSettingsGap,
            RuleIds.PythonDeclarativeDbSettings,
            RuleIds.PythonDatabaseSqlResource,
            RuleIds.PythonDeclarativeDbSettingsGap,
            RuleIds.JvmDeclarativeDbSettings,
            RuleIds.JvmDatabaseSqlResource,
            RuleIds.JvmDeclarativeDbSettingsGap,
            RuleIds.SwiftDeclarativeDbSettings,
            RuleIds.SwiftDatabaseSqlResource,
            RuleIds.SwiftDeclarativeDbSettingsGap,
            StaticHtmlEvidenceExplorer.DeclarativeDatabaseSettingsMetadataUnavailableRuleId
        };

        foreach (var ruleId in expectedRules)
        {
            Assert.Contains($"  - id: {ruleId}", catalog, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Polyglot_combine_and_reporting_surface_verified_facts_from_all_four_adapters_plus_dotnet_deterministically()
    {
        using var temp = new TempDirectory();

        var tsCommit = new string('1', 40);
        var pyCommit = new string('2', 40);
        var jvmCommit = new string('3', 40);
        var swiftCommit = new string('4', 40);
        var dotnetCommit = new string('5', 40);

        var tsManifest = Manifest("scan-ts", "ts-orders", tsCommit, "tracemap-typescript/0.3.0");
        var pyManifest = Manifest("scan-py", "py-billing", pyCommit, "python-adapter/0.6.0");
        var jvmManifest = Manifest("scan-jvm", "jvm-catalog", jvmCommit, "tracemap-jvm/0.2.0");
        var swiftManifest = Manifest("scan-swift", "swift-edge", swiftCommit, "tracemap-swift/0.3.0");
        var dotnetManifest = Manifest("scan-dotnet", "dotnet-core", dotnetCommit, "tracemap/0.1.0");

        var tsFacts = new[]
        {
            SettingFact(
                "ts-setting-prisma",
                tsManifest,
                "typescript",
                RuleIds.TypeScriptDeclarativeDbSettings,
                "typescript-declarative-db-settings",
                "typescript-declarative-db-settings/0.1.0",
                "packages/orders/prisma/schema.prisma",
                4,
                7,
                module: "packages/orders",
                modulePath: "packages/orders/package.json",
                scope: "package",
                configurationKey: "datasource.db.provider",
                settingSource: "prisma-schema",
                providerToken: "postgresql",
                providerFamily: "postgresql",
                extra: new Dictionary<string, string> { ["datasourceName"] = "db", ["packageName"] = "@acme/orders" }),
            SettingFact(
                "ts-setting-drizzle",
                tsManifest,
                "typescript",
                RuleIds.TypeScriptDeclarativeDbSettings,
                "typescript-declarative-db-settings",
                "typescript-declarative-db-settings/0.1.0",
                "packages/cache/drizzle.config.ts",
                3,
                8,
                module: "packages/cache",
                modulePath: "packages/cache/package.json",
                scope: "package",
                configurationKey: "drizzle.dialect",
                settingSource: "drizzle-config",
                providerToken: "sqlite",
                providerFamily: "sqlite"),
            SqlResourceFact(
                "ts-sql-owned",
                tsManifest,
                "typescript",
                RuleIds.TypeScriptDatabaseSqlResource,
                "typescript-declarative-db-settings",
                "typescript-declarative-db-settings/0.1.0",
                "packages/orders/db/migrations/001_orders.sql",
                EvidenceTiers.Tier2Structural,
                module: "packages/orders",
                modulePath: "packages/orders/package.json",
                scope: "package",
                ownershipStatus: "owned",
                ownershipBasis: "explicit-sql-ownership-manifest",
                migrationSetId: "orders-migrations",
                configuredFamily: "postgresql",
                resolvedProviderFamily: "postgresql",
                resolvedProviderBasis: "declarative-database-setting",
                lowerLayerDisagreement: "false"),
            SqlResourceFact(
                "ts-sql-unowned",
                tsManifest,
                "typescript",
                RuleIds.TypeScriptDatabaseSqlResource,
                "typescript-declarative-db-settings",
                "typescript-declarative-db-settings/0.1.0",
                "loose/ad_hoc.sql",
                EvidenceTiers.Tier4Unknown,
                module: "unowned",
                modulePath: "",
                scope: "unowned",
                ownershipStatus: "unowned",
                ownershipBasis: "unowned",
                migrationSetId: "unowned",
                configuredFamily: "unknown",
                resolvedProviderFamily: "unknown",
                resolvedProviderBasis: "unknown",
                lowerLayerDisagreement: "false"),
            GapFact(
                "ts-gap-unowned",
                tsManifest,
                "typescript",
                RuleIds.TypeScriptDeclarativeDbSettingsGap,
                "typescript-declarative-db-settings",
                "typescript-declarative-db-settings/0.1.0",
                "loose/ad_hoc.sql",
                module: "unowned",
                modulePath: "",
                scope: "unowned",
                gapKind: "sql-resource-unowned",
                configurationKey: "sql.resource",
                settingSource: "sql-resource")
        };

        var pyFacts = new[]
        {
            SettingFact(
                "py-setting-django",
                pyManifest,
                "python",
                RuleIds.PythonDeclarativeDbSettings,
                "python-declarative-db-settings",
                "python-declarative-db-settings/0.1.0",
                "services/billing/settings.py",
                12,
                16,
                module: "services/billing",
                modulePath: "services/billing/pyproject.toml",
                scope: "package",
                configurationKey: "django.databases.default.engine",
                settingSource: "django-settings",
                providerToken: "django.db.backends.postgresql",
                providerFamily: "postgresql",
                extra: new Dictionary<string, string> { ["databaseAlias"] = "default", ["packageName"] = "billing-service" }),
            SqlResourceFact(
                "py-sql-disagreement",
                pyManifest,
                "python",
                RuleIds.PythonDatabaseSqlResource,
                "python-declarative-db-settings",
                "python-declarative-db-settings/0.1.0",
                "services/billing/sql/001_init.sql",
                EvidenceTiers.Tier2Structural,
                module: "services/billing",
                modulePath: "services/billing/pyproject.toml",
                scope: "package",
                ownershipStatus: "owned",
                ownershipBasis: "explicit-sql-ownership-manifest",
                migrationSetId: "billing-sql",
                explicitIntentEngine: "mysql",
                configuredFamily: "postgresql",
                resolvedProviderFamily: "mysql",
                resolvedProviderBasis: "explicit-sql-ownership-intent",
                lowerLayerDisagreement: "true"),
            GapFact(
                "py-gap-disagreement",
                pyManifest,
                "python",
                RuleIds.PythonDeclarativeDbSettingsGap,
                "python-declarative-db-settings",
                "python-declarative-db-settings/0.1.0",
                "services/billing/sql/001_init.sql",
                module: "services/billing",
                modulePath: "services/billing/pyproject.toml",
                scope: "package",
                gapKind: "sql-attribution-intent-lower-layer-disagreement",
                configurationKey: "sql.resource",
                settingSource: "sql-resource",
                extra: new Dictionary<string, string>
                {
                    ["explicitIntentEngine"] = "mysql",
                    ["configuredFamily"] = "postgresql"
                })
        };

        var jvmFacts = new[]
        {
            SettingFact(
                "jvm-setting-spring",
                jvmManifest,
                "jvm",
                RuleIds.JvmDeclarativeDbSettings,
                "jvm-declarative-db-settings",
                "jvm-declarative-db-settings/0.1.0",
                "catalog-service/src/main/resources/application.properties",
                3,
                3,
                module: "catalog-service",
                modulePath: "catalog-service/pom.xml",
                scope: "module",
                configurationKey: "spring.datasource.driver-class-name",
                settingSource: "jvm-properties",
                providerToken: "org.postgresql.Driver",
                providerFamily: "postgresql"),
            SqlResourceFact(
                "jvm-sql-owned",
                jvmManifest,
                "jvm",
                RuleIds.JvmDatabaseSqlResource,
                "jvm-declarative-db-settings",
                "jvm-declarative-db-settings/0.1.0",
                "catalog-service/src/main/resources/db/migration/V1__init.sql",
                EvidenceTiers.Tier2Structural,
                module: "catalog-service",
                modulePath: "catalog-service/pom.xml",
                scope: "module",
                ownershipStatus: "owned",
                ownershipBasis: "explicit-sql-ownership-manifest",
                migrationSetId: "catalog-flyway",
                configuredFamily: "postgresql",
                resolvedProviderFamily: "postgresql",
                resolvedProviderBasis: "declarative-database-setting",
                lowerLayerDisagreement: "false"),
            GapFact(
                "jvm-gap-dynamic",
                jvmManifest,
                "jvm",
                RuleIds.JvmDeclarativeDbSettingsGap,
                "jvm-declarative-db-settings",
                "jvm-declarative-db-settings/0.1.0",
                "catalog-service/src/main/resources/application.yml",
                module: "catalog-service",
                modulePath: "catalog-service/pom.xml",
                scope: "module",
                gapKind: "declarative-setting-dynamic-value",
                configurationKey: "spring.jpa.database-platform",
                settingSource: "jvm-yaml",
                startLine: 9,
                endLine: 9)
        };

        var swiftFacts = new[]
        {
            SettingFact(
                "swift-setting-vapor",
                swiftManifest,
                "swift",
                RuleIds.SwiftDeclarativeDbSettings,
                "swift-declarative-db-settings",
                "0.1.0",
                "Sources/EdgeApp/configure.swift",
                14,
                14,
                module: "EdgeApp",
                modulePath: "Package.swift",
                scope: "target",
                configurationKey: "vapor.fluent.databases.psql",
                settingSource: "vapor-fluent",
                providerToken: "postgres",
                providerFamily: "postgresql",
                extra: new Dictionary<string, string> { ["databaseAlias"] = "psql", ["targetName"] = "EdgeApp", ["packageName"] = "EdgeService" }),
            SqlResourceFact(
                "swift-sql-neutral",
                swiftManifest,
                "swift",
                RuleIds.SwiftDatabaseSqlResource,
                "swift-declarative-db-settings",
                "0.1.0",
                "Sources/EdgeApp/Resources/SQL/init.sql",
                EvidenceTiers.Tier4Unknown,
                module: "unowned",
                modulePath: "",
                scope: "unowned",
                ownershipStatus: "unowned",
                ownershipBasis: "unowned",
                migrationSetId: "unowned",
                configuredFamily: "unknown",
                resolvedProviderFamily: "unknown",
                resolvedProviderBasis: "unknown",
                lowerLayerDisagreement: "false"),
            GapFact(
                "swift-gap-unowned",
                swiftManifest,
                "swift",
                RuleIds.SwiftDeclarativeDbSettingsGap,
                "swift-declarative-db-settings",
                "0.1.0",
                "Sources/EdgeApp/Resources/SQL/init.sql",
                module: "unowned",
                modulePath: "",
                scope: "unowned",
                gapKind: "sql-resource-unowned",
                configurationKey: "sql.resource",
                settingSource: "sql-resource")
        };

        var dotnetFacts = new[]
        {
            new CodeFact(
                "dotnet-own-1",
                dotnetManifest.ScanId,
                dotnetManifest.RepoName,
                dotnetCommit,
                "Orders.Api/Orders.Api.csproj",
                FactTypes.SqlFileOwnershipResolved,
                RuleIds.DatabaseSqlOwnership,
                EvidenceTiers.Tier2Structural,
                "Orders.Api/Orders.Api.csproj",
                "db/001_orders.sql",
                "orders-dotnet",
                new EvidenceSpan("db/001_orders.sql", 1, 1, null, "ProjectOwnershipExtractor", ScannerVersions.ProjectOwnershipExtractor),
                new Dictionary<string, string>
                {
                    ["ownershipStatus"] = "owned",
                    ["ownerProject"] = "Orders.Api/Orders.Api.csproj",
                    ["ownershipBasis"] = "explicit-mapping",
                    ["migrationSetId"] = "orders-dotnet",
                    ["limitations"] = "Static ownership evidence only."
                }),
            new CodeFact(
                "dotnet-attr-1",
                dotnetManifest.ScanId,
                dotnetManifest.RepoName,
                dotnetCommit,
                "Orders.Api/Orders.Api.csproj",
                FactTypes.SqlProviderAttributionResolved,
                RuleIds.DatabaseSqlProviderAttribution,
                EvidenceTiers.Tier2Structural,
                "Orders.Api/Orders.Api.csproj",
                "postgresql",
                "orders-dotnet",
                new EvidenceSpan("db/001_orders.sql", 1, 1, null, "SqlProviderAttributionExtractor", ScannerVersions.SqlProviderAttributionExtractor),
                new Dictionary<string, string>
                {
                    ["ownershipStatus"] = "owned",
                    ["ownerProject"] = "Orders.Api/Orders.Api.csproj",
                    ["migrationSetId"] = "orders-dotnet",
                    ["resolvedProviderFamily"] = "postgresql",
                    ["resolvedProviderBasis"] = "scoped-dependency-hint",
                    ["useProven"] = "false",
                    ["parserSwitchAllowed"] = "false",
                    ["lowerLayerDisagreement"] = "false",
                    ["limitations"] = "Layered static attribution only."
                }),
            new CodeFact(
                "dotnet-gap-1",
                dotnetManifest.ScanId,
                dotnetManifest.RepoName,
                dotnetCommit,
                null,
                FactTypes.AnalysisGap,
                RuleIds.DatabaseSqlOwnershipGap,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                null,
                new EvidenceSpan("db/unowned.sql", 1, 1, null, "ProjectOwnershipExtractor", ScannerVersions.ProjectOwnershipExtractor),
                new Dictionary<string, string>
                {
                    ["gapKind"] = "sql-ownership-unowned",
                    ["coverageLabel"] = "reduced",
                    ["limitations"] = "Unowned SQL stays unknown."
                })
        };

        var tsIdx = Path.Combine(temp.Path, "ts.sqlite");
        var pyIdx = Path.Combine(temp.Path, "py.sqlite");
        var jvmIdx = Path.Combine(temp.Path, "jvm.sqlite");
        var swiftIdx = Path.Combine(temp.Path, "swift.sqlite");
        var dotnetIdx = Path.Combine(temp.Path, "dotnet.sqlite");
        SqliteIndexWriter.Write(tsIdx, tsManifest, tsFacts);
        SqliteIndexWriter.Write(pyIdx, pyManifest, pyFacts);
        SqliteIndexWriter.Write(jvmIdx, jvmManifest, jvmFacts);
        SqliteIndexWriter.Write(swiftIdx, swiftManifest, swiftFacts);
        SqliteIndexWriter.Write(dotnetIdx, dotnetManifest, dotnetFacts);

        var combined1 = Path.Combine(temp.Path, "combined1.sqlite");
        var combined2 = Path.Combine(temp.Path, "combined2.sqlite");
        var combineResult1 = await CombinedIndexBuilder.CombineAsync(new CombineOptions(
            [tsIdx, pyIdx, jvmIdx, swiftIdx, dotnetIdx],
            combined1,
            ["ts-orders", "py-billing", "jvm-catalog", "swift-edge", "dotnet-core"]));
        var combineResult2 = await CombinedIndexBuilder.CombineAsync(new CombineOptions(
            [tsIdx, pyIdx, jvmIdx, swiftIdx, dotnetIdx],
            combined2,
            ["ts-orders", "py-billing", "jvm-catalog", "swift-edge", "dotnet-core"]));

        Assert.Equal(combineResult1.FactCount, combineResult2.FactCount);
        Assert.Equal(
            tsFacts.Length + pyFacts.Length + jvmFacts.Length + swiftFacts.Length + dotnetFacts.Length,
            combineResult1.FactCount);
        Assert.Equal(["typescript", "python", "jvm", "swift", "csharp"], combineResult1.Sources.Select(s => s.Language ?? string.Empty).ToArray());

        // Verify combined_facts preserves all declarative DB facts, properties, and provenance deterministically.
        Assert.Equal(ReadCombinedFactDump(combined1), ReadCombinedFactDump(combined2));

        // 1. DatabaseDesignReviewReporter
        var design1 = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(combined1, Path.Combine(temp.Path, "design1")));
        var design2 = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(combined2, Path.Combine(temp.Path, "design2")));

        Assert.Equal(
            await File.ReadAllTextAsync(design1.JsonPath!),
            await File.ReadAllTextAsync(design2.JsonPath!));
        Assert.Equal(
            await File.ReadAllTextAsync(design1.MarkdownPath!),
            await File.ReadAllTextAsync(design2.MarkdownPath!));

        var designSettings = design1.Report.GlobalObjects
            .Where(item => item.EvidenceKind == "declarative-database-setting")
            .ToArray();
        Assert.Equal(5, designSettings.Length);
        Assert.Equal(
            ["jvm", "python", "swift", "typescript"],
            designSettings.Select(i => MetadataValue(i.Metadata, "adapter")).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.All(designSettings, item =>
        {
            Assert.Equal("false", MetadataValue(item.Metadata, "runtimeUseProven"));
            Assert.Equal("false", MetadataValue(item.Metadata, "useProven"));
            Assert.Equal("false", MetadataValue(item.Metadata, "parserSwitchAllowed"));
            Assert.False(string.IsNullOrWhiteSpace(MetadataValue(item.Metadata, "configurationKey")));
            Assert.False(string.IsNullOrWhiteSpace(MetadataValue(item.Metadata, "module")));
            Assert.False(string.IsNullOrWhiteSpace(MetadataValue(item.Metadata, "scope")));
        });

        var designResources = design1.Report.GlobalObjects
            .Where(item => item.EvidenceKind == "standalone-sql-resource")
            .ToArray();
        Assert.Equal(5, designResources.Length);
        var pyResourceItem = Assert.Single(designResources, item => MetadataValue(item.Metadata, "adapter") == "python");
        Assert.Equal("true", MetadataValue(pyResourceItem.Metadata, "lowerLayerDisagreement"));
        Assert.Equal("mysql", MetadataValue(pyResourceItem.Metadata, "resolvedProviderFamily"));
        Assert.Equal("ReviewRecommended", pyResourceItem.Classification);

        var swiftResourceItem = Assert.Single(designResources, item => MetadataValue(item.Metadata, "adapter") == "swift");
        Assert.Equal("unowned", MetadataValue(swiftResourceItem.Metadata, "ownershipStatus"));
        Assert.Equal("unknown", MetadataValue(swiftResourceItem.Metadata, "resolvedProviderFamily"));
        Assert.Equal(EvidenceTiers.Tier4Unknown, swiftResourceItem.Evidence.EvidenceTier);
        Assert.Equal("ReviewRecommended", swiftResourceItem.Classification);

        // .NET ownership facts remain co-located without regression.
        Assert.Single(design1.Report.GlobalObjects, item => item.EvidenceKind == "sql-ownership");
        Assert.Single(design1.Report.GlobalObjects, item => item.EvidenceKind == "sql-provider-attribution");

        // All 4 adapter gap rules surface cleanly.
        Assert.Contains(design1.Report.Gaps, g => g.RuleId == RuleIds.TypeScriptDeclarativeDbSettingsGap && g.GapKind == "sql-resource-unowned");
        Assert.Contains(design1.Report.Gaps, g => g.RuleId == RuleIds.PythonDeclarativeDbSettingsGap && g.GapKind == "sql-attribution-intent-lower-layer-disagreement");
        Assert.Contains(design1.Report.Gaps, g => g.RuleId == RuleIds.JvmDeclarativeDbSettingsGap && g.GapKind == "declarative-setting-dynamic-value");
        Assert.Contains(design1.Report.Gaps, g => g.RuleId == RuleIds.SwiftDeclarativeDbSettingsGap && g.GapKind == "sql-resource-unowned");

        // 2. ReleaseReviewReporter (combined before -> combined after)
        var beforeSingleIdx = Path.Combine(temp.Path, "before-single.sqlite");
        var beforeCombinedIdx = Path.Combine(temp.Path, "before-combined.sqlite");
        SqliteIndexWriter.Write(beforeSingleIdx, Manifest("scan-before", "empty", new string('9', 40), "tracemap/0.1.0"), []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([beforeSingleIdx], beforeCombinedIdx, ["before-empty"]));
        var releaseReview = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeCombinedIdx, combined1, Path.Combine(temp.Path, "release"), Scope: "sql-evidence"));

        Assert.Equal(ReleaseReviewStatuses.Available, releaseReview.Report.SqlEvidence.Status);
        var releaseSettings = releaseReview.Report.SqlEvidence.Findings
            .Where(f => MetadataValue(f.Metadata, "evidenceKind") == "declarative-database-setting")
            .ToArray();
        Assert.Equal(5, releaseSettings.Length);
        var releaseResources = releaseReview.Report.SqlEvidence.Findings
            .Where(f => MetadataValue(f.Metadata, "evidenceKind") == "standalone-sql-resource")
            .ToArray();
        Assert.Equal(5, releaseResources.Length);
        Assert.Contains(releaseReview.Report.SqlEvidence.Gaps, g => g.RuleId == RuleIds.TypeScriptDeclarativeDbSettingsGap);
        Assert.Contains(releaseReview.Report.SqlEvidence.Gaps, g => g.RuleId == RuleIds.PythonDeclarativeDbSettingsGap);
        Assert.Contains(releaseReview.Report.SqlEvidence.Gaps, g => g.RuleId == RuleIds.JvmDeclarativeDbSettingsGap);
        Assert.Contains(releaseReview.Report.SqlEvidence.Gaps, g => g.RuleId == RuleIds.SwiftDeclarativeDbSettingsGap);

        // 3. SqlRunbookPacket categorizes declarative DB gaps cleanly alongside sql-ownership.
        var pyPacket = SqlRunbookPacketBuilder.Build(new ScanResult(pyManifest, pyFacts, []));
        var pyGap = Assert.Single(pyPacket.Gaps);
        Assert.Equal("declarative-database-settings", pyGap.Category);
        Assert.Equal("sql-attribution-intent-lower-layer-disagreement", pyGap.Code);
        Assert.Contains(pyPacket.StopConditions, s => s.Code == "resolve-declarative-database-settings-gap");

        var dotnetPacket = SqlRunbookPacketBuilder.Build(new ScanResult(dotnetManifest, dotnetFacts, []));
        var dotnetGap = Assert.Single(dotnetPacket.Gaps);
        Assert.Equal("sql-ownership", dotnetGap.Category);

        // 4. MarkdownReportWriter renders secret-safe Declarative Database Settings & Standalone SQL Resources summaries.
        var tsMarkdown1 = MarkdownReportWriter.Build(new ScanResult(tsManifest, tsFacts, []));
        var tsMarkdown2 = MarkdownReportWriter.Build(new ScanResult(tsManifest, tsFacts, []));
        Assert.Equal(tsMarkdown1, tsMarkdown2);
        Assert.Contains("## Declarative Database Settings", tsMarkdown1, StringComparison.Ordinal);
        Assert.Contains("## Standalone SQL Resources", tsMarkdown1, StringComparison.Ordinal);
        Assert.Contains("datasource.db.provider", tsMarkdown1, StringComparison.Ordinal);
        Assert.Contains("drizzle.dialect", tsMarkdown1, StringComparison.Ordinal);
        Assert.Contains("packages/orders/db/migrations/001_orders.sql", tsMarkdown1, StringComparison.Ordinal);
        Assert.Contains("loose/ad_hoc.sql", tsMarkdown1, StringComparison.Ordinal);

        // 5. StaticHtmlEvidenceExplorer projects all verified rows with static-boundary limitations.
        var explorerInput = Path.Combine(temp.Path, "explorer-in");
        var explorerOutput = Path.Combine(temp.Path, "explorer-out");
        Directory.CreateDirectory(explorerInput);
        await ManifestWriter.WriteAsync(Path.Combine(explorerInput, "scan-manifest.json"), tsManifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerInput, "facts.ndjson"), tsFacts);
        await File.WriteAllTextAsync(Path.Combine(explorerInput, "index.sqlite"), "fixture");
        await File.WriteAllTextAsync(Path.Combine(explorerInput, "report.md"), tsMarkdown1);

        var explorer = await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerInput, explorerOutput));
        Assert.Equal(2, explorer.Data.EvidenceRows.Count(r => r.RuleId == RuleIds.TypeScriptDeclarativeDbSettings));
        Assert.Equal(2, explorer.Data.EvidenceRows.Count(r => r.RuleId == RuleIds.TypeScriptDatabaseSqlResource));
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.TypeScriptDeclarativeDbSettingsGap);
        Assert.DoesNotContain(explorer.Data.Gaps, g => g.RuleId == StaticHtmlEvidenceExplorer.DeclarativeDatabaseSettingsMetadataUnavailableRuleId);
        Assert.Contains(explorer.Data.Limitations, l => l.LimitationId == "limitation:declarative-db-settings-static-boundary");
        Assert.Contains(explorer.Data.Limitations, l => l.LimitationId == "limitation:standalone-sql-resource-static-boundary");
    }

    [Theory]
    [InlineData("typescript", "tracemap-typescript/0.2.0", RuleIds.TypeScriptDeclarativeDbSettings, RuleIds.TypeScriptDatabaseSqlResource, RuleIds.TypeScriptDeclarativeDbSettingsGap, "typescript-declarative-db-settings", "typescript-declarative-db-settings/0.1.0", "prisma-schema", "postgresql")]
    [InlineData("python", "python-adapter/0.5.0", RuleIds.PythonDeclarativeDbSettings, RuleIds.PythonDatabaseSqlResource, RuleIds.PythonDeclarativeDbSettingsGap, "python-declarative-db-settings", "python-declarative-db-settings/0.1.0", "django-settings", "django.db.backends.postgresql")]
    [InlineData("jvm", "tracemap-jvm/0.1.0", RuleIds.JvmDeclarativeDbSettings, RuleIds.JvmDatabaseSqlResource, RuleIds.JvmDeclarativeDbSettingsGap, "jvm-declarative-db-settings", "jvm-declarative-db-settings/0.1.0", "jvm-properties", "org.postgresql.Driver")]
    [InlineData("swift", "tracemap-swift/0.2.0", RuleIds.SwiftDeclarativeDbSettings, RuleIds.SwiftDatabaseSqlResource, RuleIds.SwiftDeclarativeDbSettingsGap, "swift-declarative-db-settings", "0.1.0", "vapor-fluent", "postgres")]
    public async Task Legacy_pre_1031_indexes_never_admit_or_manufacture_declarative_database_settings(
        string adapter,
        string legacyScannerVersion,
        string settingRule,
        string sqlRule,
        string gapRule,
        string extractorId,
        string extractorVersion,
        string settingSource,
        string providerToken)
    {
        using var temp = new TempDirectory();
        var commit = new string('a', 40);
        var legacyManifest = Manifest($"legacy-{adapter}", $"legacy-{adapter}-repo", commit, legacyScannerVersion);

        // Part A: Clean pre-#1031 index with zero declarative DB facts -> never manufactures settings.
        var cleanLegacyFact = new CodeFact(
            "legacy-file-1",
            legacyManifest.ScanId,
            legacyManifest.RepoName,
            commit,
            null,
            FactTypes.FileInventoried,
            RuleIds.FileInventory,
            EvidenceTiers.Tier2Structural,
            null,
            null,
            null,
            new EvidenceSpan("db/001.sql", 1, 1, null, "file-inventory", "file-inventory/0.1.0"),
            new Dictionary<string, string> { ["kind"] = "sql-migration" });
        var cleanIdx = Path.Combine(temp.Path, "clean-legacy.sqlite");
        SqliteIndexWriter.Write(cleanIdx, legacyManifest, [cleanLegacyFact]);
        var cleanDesign = await DatabaseDesignReviewReporter.BuildReportAsync(
            new DatabaseDesignReviewOptions(cleanIdx, Path.Combine(temp.Path, "clean-design")));
        Assert.DoesNotContain(cleanDesign.GlobalObjects, o => o.EvidenceKind is "declarative-database-setting" or "standalone-sql-resource");

        var cleanRunbook = SqlRunbookPacketBuilder.Build(new ScanResult(legacyManifest, [cleanLegacyFact], []));
        Assert.Empty(cleanRunbook.Gaps);

        // Part B: Spoofed pre-#1031 index carrying injected declarative DB facts -> rejected across every consumer!
        var spoofedFacts = new[]
        {
            SettingFact("spoof-setting", legacyManifest, adapter, settingRule, extractorId, extractorVersion, "config/db.conf", 1, 1, "app", "app/manifest", "module", "db.provider", settingSource, providerToken, "postgresql"),
            SqlResourceFact("spoof-sql", legacyManifest, adapter, sqlRule, extractorId, extractorVersion, "db/001.sql", EvidenceTiers.Tier2Structural, "app", "app/manifest", "module", "owned", "explicit-sql-ownership-manifest", "set-1", "unknown", "postgresql", "postgresql", "declarative-database-setting", "false"),
            GapFact("spoof-gap", legacyManifest, adapter, gapRule, extractorId, extractorVersion, "db/002.sql", "unowned", "", "unowned", "sql-resource-unowned", "sql.resource", "sql-resource")
        };

        var spoofedIdx = Path.Combine(temp.Path, "spoofed-legacy.sqlite");
        var beforeIdx = Path.Combine(temp.Path, "before.sqlite");
        SqliteIndexWriter.Write(beforeIdx, Manifest("before", "empty", new string('b', 40), "tracemap/0.1.0"), []);
        SqliteIndexWriter.Write(spoofedIdx, legacyManifest, spoofedFacts);

        var design = await DatabaseDesignReviewReporter.BuildReportAsync(
            new DatabaseDesignReviewOptions(spoofedIdx, Path.Combine(temp.Path, "spoofed-design")));
        Assert.DoesNotContain(design.GlobalObjects, o => o.EvidenceKind is "declarative-database-setting" or "standalone-sql-resource");
        Assert.Contains(design.Gaps, g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable");

        var release = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, spoofedIdx, Path.Combine(temp.Path, "spoofed-release"), Scope: "sql-evidence"));
        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => MetadataValue(f.Metadata, "evidenceKind") is "declarative-database-setting" or "standalone-sql-resource");
        Assert.Contains(release.Report.SqlEvidence.Gaps, g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable");

        var markdown = MarkdownReportWriter.Build(new ScanResult(legacyManifest, spoofedFacts, []));
        Assert.DoesNotContain("## Declarative Database Settings", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Standalone SQL Resources", markdown, StringComparison.Ordinal);

        // SqlRunbookPacket must preserve a sanitized provenance gap and reduced coverage rather than reporting complete-static-evidence!
        var runbook = SqlRunbookPacketBuilder.Build(new ScanResult(legacyManifest, spoofedFacts, []));
        Assert.Equal("reduced", runbook.Coverage.Status);
        Assert.Contains("sql-static-analysis", runbook.Coverage.ReducedComponents);
        Assert.Equal(3, runbook.Gaps.Count);
        Assert.All(runbook.Gaps, gap =>
        {
            Assert.Equal("DeclarativeDatabaseSettingsProvenanceUnavailable", gap.Code);
            Assert.Equal("declarative-database-settings", gap.Category);
        });
        Assert.Contains(runbook.StopConditions, s => s.Code == "resolve-declarative-database-settings-gap");
        Assert.Contains(runbook.OwnerQuestions, q => q.Question.Contains("declarative database settings", StringComparison.OrdinalIgnoreCase));

        var explorerIn = Path.Combine(temp.Path, "explorer-in");
        var explorerOut = Path.Combine(temp.Path, "explorer-out");
        Directory.CreateDirectory(explorerIn);
        await ManifestWriter.WriteAsync(Path.Combine(explorerIn, "scan-manifest.json"), legacyManifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerIn, "facts.ndjson"), spoofedFacts);
        var explorer = await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerIn, explorerOut));
        Assert.DoesNotContain(explorer.Data.EvidenceRows, r => r.RuleId == settingRule || r.RuleId == sqlRule || r.RuleId == gapRule);
        Assert.Equal(3, explorer.Data.Gaps.Count(g => g.RuleId == StaticHtmlEvidenceExplorer.DeclarativeDatabaseSettingsMetadataUnavailableRuleId));
    }

    [Fact]
    public async Task Spoofed_extractor_version_commit_or_tampered_invariants_are_rejected_while_valid_facts_survive()
    {
        using var temp = new TempDirectory();
        var commit = new string('c', 40);
        var tsManifest = Manifest("scan-ts", "ts-app", commit, "tracemap-typescript/0.3.0");

        var validSetting = SettingFact(
            "valid-ts-setting",
            tsManifest,
            "typescript",
            RuleIds.TypeScriptDeclarativeDbSettings,
            "typescript-declarative-db-settings",
            "typescript-declarative-db-settings/0.1.0",
            "prisma/schema.prisma",
            3,
            6,
            "orders",
            "package.json",
            "package",
            "datasource.db.provider",
            "prisma-schema",
            "postgresql",
            "postgresql");

        var wrongExtractorId = validSetting with
        {
            FactId = "bad-extractor-id",
            Evidence = validSetting.Evidence with { ExtractorId = "spoofed-extractor" }
        };
        var wrongExtractorVersion = validSetting with
        {
            FactId = "bad-extractor-version",
            Evidence = validSetting.Evidence with { ExtractorVersion = "typescript-declarative-db-settings/9.9.9" }
        };
        var mismatchedCommit = validSetting with
        {
            FactId = "bad-commit",
            CommitSha = new string('d', 40)
        };
        var nonNullSnippetHash = validSetting with
        {
            FactId = "bad-snippet-hash",
            Evidence = validSetting.Evidence with { SnippetHash = "sha256:deadbeefdeadbeef" }
        };
        var tamperedRuntimeProven = validSetting with
        {
            FactId = "bad-runtime-proven",
            Properties = new Dictionary<string, string>(validSetting.Properties) { ["runtimeUseProven"] = "true" }
        };
        var tamperedUnownedProvider = SqlResourceFact(
            "bad-unowned-provider",
            tsManifest,
            "typescript",
            RuleIds.TypeScriptDatabaseSqlResource,
            "typescript-declarative-db-settings",
            "typescript-declarative-db-settings/0.1.0",
            "loose/a.sql",
            EvidenceTiers.Tier4Unknown,
            "unowned",
            "",
            "unowned",
            "unowned",
            "unowned",
            "unowned",
            "unknown",
            "unknown",
            "postgresql",
            "scoped-dependency-hint",
            "false");

        var invalidFacts = new[] { wrongExtractorId, wrongExtractorVersion, mismatchedCommit, nonNullSnippetHash, tamperedRuntimeProven, tamperedUnownedProvider };
        var allFacts = new[] { validSetting }.Concat(invalidFacts).ToArray();

        // DatabaseDesignReviewReporter rejects all 6 invalid facts with DeclarativeDatabaseSettingsProvenanceUnavailable and admits only validSetting.
        var afterIdx = Path.Combine(temp.Path, "after.sqlite");
        var beforeIdx = Path.Combine(temp.Path, "before.sqlite");
        SqliteIndexWriter.Write(beforeIdx, Manifest("before", "empty", new string('e', 40), "tracemap/0.1.0"), []);
        SqliteIndexWriter.Write(afterIdx, tsManifest, allFacts);

        var design = await DatabaseDesignReviewReporter.BuildReportAsync(
            new DatabaseDesignReviewOptions(afterIdx, Path.Combine(temp.Path, "design")));
        var singleSetting = Assert.Single(design.GlobalObjects, o => o.EvidenceKind == "declarative-database-setting");
        Assert.Equal(["valid-ts-setting"], singleSetting.Evidence.SupportingFactIds);
        Assert.DoesNotContain(design.GlobalObjects, o => o.EvidenceKind == "standalone-sql-resource");
        var rejectedFactIds = design.Gaps
            .Where(g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable")
            .SelectMany(g => g.SupportingFactIds)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var invalid in invalidFacts)
        {
            Assert.Contains(invalid.FactId, rejectedFactIds);
        }

        // ReleaseReviewReporter with same-commit invalid facts (excluding mismatchedCommit which fails whole-source provenance) admits validSetting and rejects the rest per-fact.
        var sameCommitFacts = new[] { validSetting, wrongExtractorId, wrongExtractorVersion, nonNullSnippetHash, tamperedRuntimeProven, tamperedUnownedProvider };
        var sameCommitIdx = Path.Combine(temp.Path, "same-commit.sqlite");
        SqliteIndexWriter.Write(sameCommitIdx, tsManifest, sameCommitFacts);
        var release = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, sameCommitIdx, Path.Combine(temp.Path, "release"), Scope: "sql-evidence"));
        var releaseSetting = Assert.Single(release.Report.SqlEvidence.Findings, f => MetadataValue(f.Metadata, "evidenceKind") == "declarative-database-setting");
        Assert.Equal(["valid-ts-setting"], releaseSetting.SupportingFactIds);
        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => MetadataValue(f.Metadata, "evidenceKind") == "standalone-sql-resource");
        Assert.Contains(release.Report.SqlEvidence.Gaps, g =>
            g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"
            && g.SupportingFactIds.Contains("bad-extractor-id", StringComparer.Ordinal));

        // ReleaseReviewReporter with mismatchedCommit fails closed at source provenance boundary.
        var commitRelease = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, afterIdx, Path.Combine(temp.Path, "release-commit"), Scope: "sql-evidence"));
        Assert.Equal(ReleaseReviewStatuses.Unavailable, commitRelease.Report.SqlEvidence.Status);
        Assert.Contains(commitRelease.Report.SqlEvidence.Gaps, g => g.GapKind == "ExtractorProvenanceUnavailable");

        // StaticHtmlEvidenceExplorer admits only validSetting and omits all 6 invalid facts.
        var explorerIn = Path.Combine(temp.Path, "explorer-in");
        var explorerOut = Path.Combine(temp.Path, "explorer-out");
        Directory.CreateDirectory(explorerIn);
        await ManifestWriter.WriteAsync(Path.Combine(explorerIn, "scan-manifest.json"), tsManifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerIn, "facts.ndjson"), allFacts);
        var explorer = await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerIn, explorerOut));
        var explorerRow = Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.TypeScriptDeclarativeDbSettings);
        Assert.Equal("valid-ts-setting", explorerRow.SupportId);
        Assert.Equal(invalidFacts.Length, explorer.Data.Gaps.Count(g => g.RuleId == StaticHtmlEvidenceExplorer.DeclarativeDatabaseSettingsMetadataUnavailableRuleId));
    }

    [Fact]
    public async Task Secret_sentinels_and_connection_strings_never_leak_into_combined_sqlite_json_markdown_or_html_explorer()
    {
        using var temp = new TempDirectory();
        var commit = new string('f', 40);
        var pyManifest = Manifest("scan-py-secret", "py-secret-test", commit, "python-adapter/0.6.0");

        // Clean verified fact (as produced by real adapter: zero secrets in properties).
        var cleanFact = SettingFact(
            "py-clean-setting",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettings,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "billing/settings.py",
            10,
            14,
            "billing",
            "billing/pyproject.toml",
            "package",
            "django.databases.default.engine",
            "django-settings",
            "django.db.backends.postgresql",
            "postgresql");

        // Verify clean combined SQLite has zero secret sentinels anywhere.
        var cleanIdx = Path.Combine(temp.Path, "clean.sqlite");
        var combinedCleanIdx = Path.Combine(temp.Path, "combined-clean.sqlite");
        SqliteIndexWriter.Write(cleanIdx, pyManifest, [cleanFact]);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([cleanIdx], combinedCleanIdx, ["py-clean"]));
        Assert.DoesNotContain(SecretSentinel, ReadCombinedFactDump(combinedCleanIdx), StringComparison.Ordinal);

        // Now test reporting-layer defense-in-depth: even if a tampered input fact contains secret material in an extra property
        // OR in a spoofed providerToken / module, NO report artifact (JSON, Markdown, HTML explorer, runbook) may ever leak it!
        var factWithExtraSecretProp = cleanFact with
        {
            FactId = "py-extra-prop",
            Properties = new Dictionary<string, string>(cleanFact.Properties)
            {
                ["connectionString"] = SecretConnectionUrl,
                ["rawPassword"] = SecretSentinel
            }
        };
        var factWithSecretInToken = cleanFact with
        {
            FactId = "py-secret-token",
            Properties = new Dictionary<string, string>(cleanFact.Properties)
            {
                ["providerToken"] = SecretConnectionUrl
            }
        };
        var factWithSecretInLimitations = cleanFact with
        {
            FactId = "py-secret-limitations",
            Properties = new Dictionary<string, string>(cleanFact.Properties)
            {
                ["limitations"] = $"Leaked url {SecretConnectionUrl}"
            }
        };
        var factWithSecretInRuleLimitations = cleanFact with
        {
            FactId = "py-secret-rule-limitations",
            Properties = new Dictionary<string, string>(cleanFact.Properties)
            {
                ["ruleLimitations"] = $"password={SecretSentinel}"
            }
        };
        var factWithSecretInLimitationAlias = cleanFact with
        {
            FactId = "py-secret-limitation-alias",
            Properties = new Dictionary<string, string>(cleanFact.Properties)
            {
                ["limitation"] = $"Host=prod;Password={SecretSentinel}"
            }
        };
        var factWithSecretInCoverageLabel = cleanFact with
        {
            FactId = "py-secret-coverage-label",
            Properties = new Dictionary<string, string>(cleanFact.Properties)
            {
                ["coverageLabel"] = $"password={SecretSentinel}"
            }
        };
        var gapWithSecretExtra = GapFact(
            "py-secret-gap",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettingsGap,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "billing/settings.py",
            "billing",
            "billing/pyproject.toml",
            "package",
            "declarative-setting-unsupported-token",
            "django.databases.default.engine",
            "django-settings",
            extra: new Dictionary<string, string> { ["rejectedLiteral"] = SecretConnectionUrl });
        var gapWithSecretRuleLimitations = GapFact(
            "py-secret-gap-rule-limitations",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettingsGap,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "billing/settings.py",
            "billing",
            "billing/pyproject.toml",
            "package",
            "declarative-setting-unsupported-token",
            "django.databases.default.engine",
            "django-settings",
            extra: new Dictionary<string, string>
            {
                ["ruleLimitations"] = $"password={SecretSentinel}",
                ["limitation"] = SecretConnectionUrl
            });
        var gapWithBenignAliasesOmitted = GapFact(
            "py-benign-alias-gap",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettingsGap,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "billing/settings.py",
            "billing",
            "billing/pyproject.toml",
            "package",
            "declarative-setting-unsupported-token",
            "django.databases.default.engine",
            "django-settings",
            extra: new Dictionary<string, string>
            {
                ["ruleLimitations"] = $"UNCHECKED_ALIAS_{SecretSentinel}",
                ["limitation"] = $"UNCHECKED_SINGLE_{SecretSentinel}"
            });

        var tamperedFacts = new[]
        {
            factWithExtraSecretProp,
            factWithSecretInToken,
            factWithSecretInLimitations,
            factWithSecretInRuleLimitations,
            factWithSecretInLimitationAlias,
            factWithSecretInCoverageLabel,
            gapWithSecretExtra,
            gapWithSecretRuleLimitations,
            gapWithBenignAliasesOmitted
        };
        var tamperedIdx = Path.Combine(temp.Path, "tampered.sqlite");
        var beforeIdx = Path.Combine(temp.Path, "before.sqlite");
        SqliteIndexWriter.Write(beforeIdx, Manifest("before", "empty", new string('8', 40), "tracemap/0.1.0"), []);
        SqliteIndexWriter.Write(tamperedIdx, pyManifest, tamperedFacts);

        var design = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(tamperedIdx, Path.Combine(temp.Path, "design")));
        var release = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, tamperedIdx, Path.Combine(temp.Path, "release"), Scope: "sql-evidence"));
        var markdown = MarkdownReportWriter.Build(new ScanResult(pyManifest, tamperedFacts, []));
        var runbook = SqlRunbookPacketBuilder.Build(new ScanResult(pyManifest, tamperedFacts, []));
        var runbookJson = JsonSerializer.Serialize(runbook, SqlRunbookPacketWriter.JsonOptions);
        var runbookMd = SqlRunbookPacketWriter.RenderMarkdown(runbook);

        var explorerIn = Path.Combine(temp.Path, "explorer-in");
        var explorerOut = Path.Combine(temp.Path, "explorer-out");
        Directory.CreateDirectory(explorerIn);
        await ManifestWriter.WriteAsync(Path.Combine(explorerIn, "scan-manifest.json"), pyManifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerIn, "facts.ndjson"), tamperedFacts);
        await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerIn, explorerOut));

        var outputsToInspect = new List<string>
        {
            await File.ReadAllTextAsync(design.JsonPath!),
            await File.ReadAllTextAsync(design.MarkdownPath!),
            await File.ReadAllTextAsync(release.JsonPath!),
            await File.ReadAllTextAsync(release.MarkdownPath!),
            markdown,
            runbookJson,
            runbookMd
        };
        foreach (var file in Directory.GetFiles(explorerOut, "*", SearchOption.AllDirectories))
        {
            outputsToInspect.Add(await File.ReadAllTextAsync(file));
        }

        foreach (var text in outputsToInspect)
        {
            Assert.DoesNotContain(SecretSentinel, text, StringComparison.Ordinal);
            Assert.DoesNotContain("postgresql://admin:", text, StringComparison.Ordinal);
        }

        // Fact with secret URL in providerToken or limitation aliases must be rejected, never admitted as a declarative setting!
        Assert.DoesNotContain(design.Report.GlobalObjects, o => o.Evidence.SupportingFactIds.Contains("py-secret-token", StringComparer.Ordinal));
        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => f.SupportingFactIds.Contains("py-secret-token", StringComparer.Ordinal));
        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => f.SupportingFactIds.Contains("py-secret-rule-limitations", StringComparer.Ordinal));
        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => f.SupportingFactIds.Contains("py-secret-limitation-alias", StringComparer.Ordinal));
        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => f.SupportingFactIds.Contains("py-secret-coverage-label", StringComparer.Ordinal));

        // Runbook retains reduced coverage and provenance gaps for every rejected declarative DB fact!
        Assert.Equal("reduced", runbook.Coverage.Status);
        Assert.Contains(runbook.Gaps, g => g.Code == "DeclarativeDatabaseSettingsProvenanceUnavailable" && g.Category == "declarative-database-settings");
        Assert.Contains(runbook.StopConditions, s => s.Code == "resolve-declarative-database-settings-gap");
    }

    [Fact]
    public async Task Rejected_declarative_db_facts_with_secret_bearing_evidence_fields_never_leak_while_clean_paths_survive()
    {
        using var temp = new TempDirectory();
        var commit = new string('a', 40);
        var pyManifest = Manifest("scan-py-rejected", "py-rejected-evidence", commit, "python-adapter/0.6.0");

        var baseSetting = SettingFact(
            "py-base-setting",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettings,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "billing/settings.py",
            10,
            14,
            "billing",
            "billing/pyproject.toml",
            "package",
            "django.databases.default.engine",
            "django-settings",
            "django.db.backends.postgresql",
            "postgresql");

        var secretPathEquals = baseSetting with
        {
            FactId = "rejected-secret-path-eq",
            Evidence = baseSetting.Evidence with { FilePath = $"billing/password={SecretSentinel}/settings.py" }
        };
        var secretPathColon = baseSetting with
        {
            FactId = "rejected-secret-path-colon",
            Evidence = baseSetting.Evidence with { FilePath = $"billing/token:{SecretSentinel}/settings.py" }
        };
        var secretExtractorFields = baseSetting with
        {
            FactId = "rejected-secret-extractor",
            Evidence = baseSetting.Evidence with
            {
                ExtractorId = $"extractor-password:{SecretSentinel}",
                ExtractorVersion = $"0.1.0-secret={SecretSentinel}"
            }
        };
        var secretFactIdentity = baseSetting with
        {
            FactId = $"fact-password={SecretSentinel}",
            FactType = $"password={SecretSentinel}",
            Evidence = baseSetting.Evidence with { FilePath = "billing/clean-identity.py" }
        };
        // Positive control: a rejected fact (wrong version) with a clean relative path preserves its path on provenance gaps.
        var cleanPathWrongVersion = baseSetting with
        {
            FactId = "rejected-clean-path",
            Evidence = baseSetting.Evidence with
            {
                FilePath = "billing/clean/settings.py",
                ExtractorVersion = "python-declarative-db-settings/9.9.9"
            }
        };

        var facts = new[]
        {
            secretPathEquals,
            secretPathColon,
            secretExtractorFields,
            secretFactIdentity,
            cleanPathWrongVersion
        };

        var idx = Path.Combine(temp.Path, "rejected.sqlite");
        var beforeIdx = Path.Combine(temp.Path, "before.sqlite");
        SqliteIndexWriter.Write(beforeIdx, Manifest("before", "empty", new string('b', 40), "tracemap/0.1.0"), []);
        SqliteIndexWriter.Write(idx, pyManifest, facts);

        var design = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(idx, Path.Combine(temp.Path, "design")));
        var release = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, idx, Path.Combine(temp.Path, "release"), Scope: "sql-evidence"));
        var runbook = SqlRunbookPacketBuilder.Build(new ScanResult(pyManifest, facts, []));
        var runbookJson = JsonSerializer.Serialize(runbook, SqlRunbookPacketWriter.JsonOptions);
        var runbookMd = SqlRunbookPacketWriter.RenderMarkdown(runbook);
        var markdown = MarkdownReportWriter.Build(new ScanResult(pyManifest, facts, []));

        var explorerIn = Path.Combine(temp.Path, "explorer-in");
        var explorerOut = Path.Combine(temp.Path, "explorer-out");
        Directory.CreateDirectory(explorerIn);
        await ManifestWriter.WriteAsync(Path.Combine(explorerIn, "scan-manifest.json"), pyManifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerIn, "facts.ndjson"), facts);
        var explorer = await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerIn, explorerOut));

        var designJson = await File.ReadAllTextAsync(design.JsonPath!);
        var designMd = await File.ReadAllTextAsync(design.MarkdownPath!);
        var releaseJson = await File.ReadAllTextAsync(release.JsonPath!);
        var releaseMd = await File.ReadAllTextAsync(release.MarkdownPath!);

        var outputsToInspect = new List<string>
        {
            designJson,
            designMd,
            releaseJson,
            releaseMd,
            runbookJson,
            runbookMd,
            markdown
        };
        foreach (var file in Directory.GetFiles(explorerOut, "*", SearchOption.AllDirectories))
        {
            outputsToInspect.Add(await File.ReadAllTextAsync(file));
        }

        foreach (var text in outputsToInspect)
        {
            Assert.DoesNotContain(SecretSentinel, text, StringComparison.Ordinal);
        }

        // All 5 rejected rows produce provenance-unavailable gaps; none are admitted as declarative settings.
        Assert.DoesNotContain(design.Report.GlobalObjects, o => o.EvidenceKind is "declarative-database-setting" or "standalone-sql-resource");
        Assert.Equal(5, design.Report.Gaps.Count(g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"));
        Assert.Contains(design.Report.Gaps, g =>
            g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"
            && g.FilePath == "billing/clean/settings.py"
            && g.SupportingFactIds.Contains("rejected-clean-path", StringComparer.Ordinal));

        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => MetadataValue(f.Metadata, "evidenceKind") is "declarative-database-setting" or "standalone-sql-resource");
        Assert.Equal(5, release.Report.SqlEvidence.Gaps.Count(g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"));
        Assert.Contains(release.Report.SqlEvidence.Gaps, g =>
            g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"
            && MetadataValue(g.Metadata, "filePath") == "billing/clean/settings.py"
            && g.SupportingFactIds.Contains("rejected-clean-path", StringComparer.Ordinal));

        Assert.Equal("reduced", runbook.Coverage.Status);
        Assert.Equal(5, runbook.Gaps.Count(g => g.Code == "DeclarativeDatabaseSettingsProvenanceUnavailable"));
        Assert.Contains(runbook.Gaps, g =>
            g.Code == "DeclarativeDatabaseSettingsProvenanceUnavailable"
            && g.Evidence.FilePath == "billing/clean/settings.py"
            && g.Evidence.SupportingFactIds.Contains("rejected-clean-path", StringComparer.Ordinal));

        Assert.Equal(5, explorer.Data.Gaps.Count(g => g.RuleId == StaticHtmlEvidenceExplorer.DeclarativeDatabaseSettingsMetadataUnavailableRuleId));
        Assert.DoesNotContain(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.PythonDeclarativeDbSettings);
    }

    [Fact]
    public async Task Bare_unallowlisted_provider_tokens_and_mismatched_families_are_rejected_without_leaking()
    {
        using var temp = new TempDirectory();
        var commit = new string('d', 40);
        var pyManifest = Manifest("scan-py-token", "py-token-allowlist", commit, "python-adapter/0.6.0");
        var tsManifest = Manifest("scan-ts-token", "ts-token-allowlist", commit, "tracemap-typescript/0.3.0");

        var validPy = SettingFact(
            "py-valid-setting",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettings,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "billing/settings.py",
            10,
            14,
            "billing",
            "billing/pyproject.toml",
            "package",
            "django.databases.default.engine",
            "django-settings",
            "django.db.backends.postgresql",
            "postgresql");

        // Bare identifier-shaped credential with no URL or key=value syntax: must fail closed against Python allowlist!
        var bareSecretToken = validPy with
        {
            FactId = "py-bare-secret-token",
            Properties = new Dictionary<string, string>(validPy.Properties)
            {
                ["providerToken"] = SecretSentinel
            }
        };
        // Cross-source / mismatched family: Django sqlite3 token claiming postgresql family.
        var mismatchedFamily = validPy with
        {
            FactId = "py-mismatched-family",
            Properties = new Dictionary<string, string>(validPy.Properties)
            {
                ["providerToken"] = "django.db.backends.sqlite3",
                ["providerFamily"] = "postgresql"
            }
        };
        // Bare secret in settingSource.
        var bareSecretSource = validPy with
        {
            FactId = "py-bare-secret-source",
            Properties = new Dictionary<string, string>(validPy.Properties)
            {
                ["settingSource"] = SecretSentinel
            }
        };
        // Bare secret in closed-vocabulary SqlResourceDeclared fields.
        var bareSecretSqlResource = SqlResourceFact(
            "py-bare-secret-sql",
            pyManifest,
            "python",
            RuleIds.PythonDatabaseSqlResource,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "billing/sql/001.sql",
            EvidenceTiers.Tier2Structural,
            "billing",
            "billing/pyproject.toml",
            "package",
            "owned",
            "explicit-sql-ownership-manifest",
            "billing-sql",
            explicitIntentEngine: SecretSentinel,
            configuredFamily: "postgresql",
            resolvedProviderFamily: "postgresql",
            resolvedProviderBasis: "declarative-database-setting",
            lowerLayerDisagreement: "false");

        // Cross-setting-source token on TypeScript: Drizzle-only "turso" under "prisma-schema" must be rejected!
        var drizzleTokenInPrisma = SettingFact(
            "ts-drizzle-in-prisma",
            tsManifest,
            "typescript",
            RuleIds.TypeScriptDeclarativeDbSettings,
            "typescript-declarative-db-settings",
            "typescript-declarative-db-settings/0.1.0",
            "prisma/schema.prisma",
            3,
            5,
            "orders",
            "package.json",
            "package",
            "datasource.db.provider",
            "prisma-schema",
            "turso",
            "turso");

        var pyFacts = new[] { validPy, bareSecretToken, mismatchedFamily, bareSecretSource, bareSecretSqlResource };
        var pyIdx = Path.Combine(temp.Path, "py-token.sqlite");
        var tsIdx = Path.Combine(temp.Path, "ts-token.sqlite");
        var combinedIdx = Path.Combine(temp.Path, "combined-token.sqlite");
        var beforeSingle = Path.Combine(temp.Path, "before-single.sqlite");
        var beforeCombined = Path.Combine(temp.Path, "before-combined.sqlite");
        SqliteIndexWriter.Write(pyIdx, pyManifest, pyFacts);
        SqliteIndexWriter.Write(tsIdx, tsManifest, [drizzleTokenInPrisma]);
        SqliteIndexWriter.Write(beforeSingle, Manifest("before", "empty", new string('e', 40), "tracemap/0.1.0"), []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([pyIdx, tsIdx], combinedIdx, ["py-tok", "ts-tok"]));
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([beforeSingle], beforeCombined, ["before"]));

        var design = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(combinedIdx, Path.Combine(temp.Path, "design")));
        var release = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeCombined, combinedIdx, Path.Combine(temp.Path, "release"), Scope: "sql-evidence"));
        var runbook = SqlRunbookPacketBuilder.Build(new ScanResult(pyManifest, pyFacts, []));
        var markdown = MarkdownReportWriter.Build(new ScanResult(pyManifest, pyFacts, []));

        var explorerIn = Path.Combine(temp.Path, "explorer-in");
        var explorerOut = Path.Combine(temp.Path, "explorer-out");
        Directory.CreateDirectory(explorerIn);
        await ManifestWriter.WriteAsync(Path.Combine(explorerIn, "scan-manifest.json"), pyManifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerIn, "facts.ndjson"), pyFacts);
        var explorer = await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerIn, explorerOut));

        var outputsToInspect = new List<string>
        {
            await File.ReadAllTextAsync(design.JsonPath!),
            await File.ReadAllTextAsync(design.MarkdownPath!),
            await File.ReadAllTextAsync(release.JsonPath!),
            await File.ReadAllTextAsync(release.MarkdownPath!),
            JsonSerializer.Serialize(runbook, SqlRunbookPacketWriter.JsonOptions),
            SqlRunbookPacketWriter.RenderMarkdown(runbook),
            markdown
        };
        foreach (var file in Directory.GetFiles(explorerOut, "*", SearchOption.AllDirectories))
        {
            outputsToInspect.Add(await File.ReadAllTextAsync(file));
        }

        foreach (var text in outputsToInspect)
        {
            Assert.DoesNotContain(SecretSentinel, text, StringComparison.Ordinal);
        }

        // Only validPy survives; all 5 tampered/mismatched facts are rejected with provenance gaps.
        var singleDesign = Assert.Single(design.Report.GlobalObjects, o => o.EvidenceKind == "declarative-database-setting");
        Assert.Equal("python:django.databases.default.engine=postgresql", singleDesign.DisplayName);
        Assert.DoesNotContain(design.Report.GlobalObjects, o => o.EvidenceKind == "standalone-sql-resource");
        Assert.Equal(5, design.Report.Gaps.Count(g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"));

        var singleRelease = Assert.Single(release.Report.SqlEvidence.Findings, f => MetadataValue(f.Metadata, "evidenceKind") == "declarative-database-setting");
        Assert.Equal("python:django.databases.default.engine=postgresql", singleRelease.DisplayName);
        Assert.DoesNotContain(release.Report.SqlEvidence.Findings, f => MetadataValue(f.Metadata, "evidenceKind") == "standalone-sql-resource");
        Assert.Equal(5, release.Report.SqlEvidence.Gaps.Count(g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"));

        Assert.Equal("reduced", runbook.Coverage.Status);
        Assert.Equal(4, runbook.Gaps.Count(g => g.Code == "DeclarativeDatabaseSettingsProvenanceUnavailable"));
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.PythonDeclarativeDbSettings);
        Assert.Equal(4, explorer.Data.Gaps.Count(g => g.RuleId == StaticHtmlEvidenceExplorer.DeclarativeDatabaseSettingsMetadataUnavailableRuleId));
    }

    [Fact]
    public async Task Module_paths_with_spaces_and_unicode_are_admitted_while_absolute_traversal_and_secret_modules_are_rejected()
    {
        using var temp = new TempDirectory();
        var commit = new string('c', 40);
        var pyManifest = Manifest("scan-py-paths", "py-paths", commit, "python-adapter/0.6.0");
        var tsManifest = Manifest("scan-ts-paths", "ts-paths", commit, "tracemap-typescript/0.3.0");

        var pySpacedSetting = SettingFact(
            "py-spaced-setting",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettings,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "services/order service/settings.py",
            10,
            14,
            "services/order service",
            "services/order service/pyproject.toml",
            "package",
            "django.databases.default.engine",
            "django-settings",
            "django.db.backends.postgresql",
            "postgresql");

        var pySpacedSql = SqlResourceFact(
            "py-spaced-sql",
            pyManifest,
            "python",
            RuleIds.PythonDatabaseSqlResource,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "services/order service/sql/001_init.sql",
            EvidenceTiers.Tier2Structural,
            "services/order service",
            "services/order service/pyproject.toml",
            "package",
            "owned",
            "explicit-sql-ownership-manifest",
            "orders-sql",
            configuredFamily: "postgresql",
            resolvedProviderFamily: "postgresql",
            resolvedProviderBasis: "declarative-database-setting",
            lowerLayerDisagreement: "false");

        var pySpacedCompetingGap = GapFact(
            "py-spaced-competing-gap",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettingsGap,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "shared/002.sql",
            "competing",
            "",
            "unowned",
            "competing-sql-ownership",
            "sql-resource",
            "sql-resource",
            extra: new Dictionary<string, string>
            {
                ["competingOwners"] = "services/order service/pyproject.toml,services/billing service/pyproject.toml"
            });

        var tsUnicodeSetting = SettingFact(
            "ts-unicode-setting",
            tsManifest,
            "typescript",
            RuleIds.TypeScriptDeclarativeDbSettings,
            "typescript-declarative-db-settings",
            "typescript-declarative-db-settings/0.1.0",
            "servicios/órdenes/prisma/schema.prisma",
            3,
            6,
            "servicios/órdenes",
            "servicios/órdenes/package.json",
            "package",
            "datasource.db.provider",
            "prisma-schema",
            "postgresql",
            "postgresql");

        // Negative controls: absolute path, traversal, and secret-bearing module path must still be rejected!
        var absoluteModule = pySpacedSetting with
        {
            FactId = "py-abs-module",
            Properties = new Dictionary<string, string>(pySpacedSetting.Properties) { ["module"] = "/etc/private/service" }
        };
        var traversalModule = pySpacedSetting with
        {
            FactId = "py-traversal-module",
            Properties = new Dictionary<string, string>(pySpacedSetting.Properties) { ["module"] = "../outside/service" }
        };
        var secretModule = pySpacedSetting with
        {
            FactId = "py-secret-module",
            Properties = new Dictionary<string, string>(pySpacedSetting.Properties) { ["module"] = $"services/password={SecretSentinel}" }
        };

        var pyFacts = new[] { pySpacedSetting, pySpacedSql, pySpacedCompetingGap, absoluteModule, traversalModule, secretModule };
        var pyIdx = Path.Combine(temp.Path, "py.sqlite");
        var tsIdx = Path.Combine(temp.Path, "ts.sqlite");
        var combinedIdx = Path.Combine(temp.Path, "combined.sqlite");
        var beforeSingle = Path.Combine(temp.Path, "before-single.sqlite");
        var beforeCombined = Path.Combine(temp.Path, "before-combined.sqlite");
        SqliteIndexWriter.Write(pyIdx, pyManifest, pyFacts);
        SqliteIndexWriter.Write(tsIdx, tsManifest, [tsUnicodeSetting]);
        SqliteIndexWriter.Write(beforeSingle, Manifest("before", "empty", new string('b', 40), "tracemap/0.1.0"), []);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([pyIdx, tsIdx], combinedIdx, ["py-paths", "ts-paths"]));
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([beforeSingle], beforeCombined, ["before"]));

        var design = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(combinedIdx, Path.Combine(temp.Path, "design")));
        var release = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeCombined, combinedIdx, Path.Combine(temp.Path, "release"), Scope: "sql-evidence"));
        var markdown = MarkdownReportWriter.Build(new ScanResult(pyManifest, pyFacts, []));
        var tsMarkdown = MarkdownReportWriter.Build(new ScanResult(tsManifest, [tsUnicodeSetting], []));

        var explorerIn = Path.Combine(temp.Path, "explorer-in");
        var explorerOut = Path.Combine(temp.Path, "explorer-out");
        Directory.CreateDirectory(explorerIn);
        await ManifestWriter.WriteAsync(Path.Combine(explorerIn, "scan-manifest.json"), pyManifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerIn, "facts.ndjson"), pyFacts);
        var explorer = await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerIn, explorerOut));

        // Valid spaced and Unicode module facts are admitted cleanly with preserved relative paths!
        var designSettings = design.Report.GlobalObjects.Where(o => o.EvidenceKind == "declarative-database-setting").ToArray();
        Assert.Equal(2, designSettings.Length);
        Assert.Contains(designSettings, s => MetadataValue(s.Metadata, "module") == "services/order service"
            && MetadataValue(s.Metadata, "modulePath") == "services/order service/pyproject.toml");
        Assert.Contains(designSettings, s => MetadataValue(s.Metadata, "module") == "servicios/órdenes"
            && MetadataValue(s.Metadata, "modulePath") == "servicios/órdenes/package.json");

        var designSql = Assert.Single(design.Report.GlobalObjects, o => o.EvidenceKind == "standalone-sql-resource");
        Assert.Equal("services/order service", MetadataValue(designSql.Metadata, "module"));

        var competingGap = Assert.Single(design.Report.Gaps, g => g.GapKind == "competing-sql-ownership");
        Assert.Equal("services/order service/pyproject.toml,services/billing service/pyproject.toml", MetadataValue(competingGap.Metadata, "competingOwners"));

        // Release review admits both valid settings and the spaced SQL resource.
        Assert.Equal(2, release.Report.SqlEvidence.Findings.Count(f => MetadataValue(f.Metadata, "evidenceKind") == "declarative-database-setting"));
        Assert.Single(release.Report.SqlEvidence.Findings, f => MetadataValue(f.Metadata, "evidenceKind") == "standalone-sql-resource");

        // Markdown renders exact relative module paths with spaces and Unicode.
        Assert.Contains("`services/order service`", markdown, StringComparison.Ordinal);
        Assert.Contains("`servicios/órdenes`", tsMarkdown, StringComparison.Ordinal);

        // Explorer admits all 3 valid Python facts and rejects the 3 invalid module facts.
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.PythonDeclarativeDbSettings);
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.PythonDatabaseSqlResource);
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.PythonDeclarativeDbSettingsGap);
        Assert.Equal(3, explorer.Data.Gaps.Count(g => g.RuleId == StaticHtmlEvidenceExplorer.DeclarativeDatabaseSettingsMetadataUnavailableRuleId));

        // All 3 negative controls rejected with provenance gaps and zero sentinel leakage!
        Assert.Equal(3, design.Report.Gaps.Count(g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"));
        Assert.Equal(3, release.Report.SqlEvidence.Gaps.Count(g => g.GapKind == "DeclarativeDatabaseSettingsProvenanceUnavailable"));
        Assert.DoesNotContain(SecretSentinel, await File.ReadAllTextAsync(design.JsonPath!), StringComparison.Ordinal);
        Assert.DoesNotContain(SecretSentinel, await File.ReadAllTextAsync(release.JsonPath!), StringComparison.Ordinal);
        Assert.DoesNotContain(SecretSentinel, markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repos_without_declarative_database_settings_produce_identical_reports_without_regressions()
    {
        using var temp = new TempDirectory();
        var commit = new string('7', 40);
        var manifest = Manifest("scan-empty", "dotnet-plain", commit, "tracemap/0.1.0");
        var facts = new[]
        {
            new CodeFact(
                "file-1",
                manifest.ScanId,
                manifest.RepoName,
                commit,
                "App/App.csproj",
                FactTypes.FileInventoried,
                RuleIds.FileInventory,
                EvidenceTiers.Tier2Structural,
                null,
                null,
                null,
                new EvidenceSpan("App/Program.cs", 1, 1, null, "file-inventory", "file-inventory/0.1.0"),
                new Dictionary<string, string> { ["kind"] = "csharp" })
        };

        var result = new ScanResult(manifest, facts, [new FileInventoryItem("App/Program.cs", "csharp", 42)]);
        var md1 = MarkdownReportWriter.Build(result);
        var md2 = MarkdownReportWriter.Build(result);
        Assert.Equal(md1, md2);
        Assert.DoesNotContain("## Declarative Database Settings", md1, StringComparison.Ordinal);
        Assert.DoesNotContain("## Standalone SQL Resources", md1, StringComparison.Ordinal);

        var runbook = SqlRunbookPacketBuilder.Build(result);
        Assert.False(SqlRunbookPacketBuilder.HasMeaningfulContent(runbook));

        var idx = Path.Combine(temp.Path, "plain.sqlite");
        var beforeIdx = Path.Combine(temp.Path, "before.sqlite");
        SqliteIndexWriter.Write(idx, manifest, facts);
        SqliteIndexWriter.Write(beforeIdx, Manifest("before", "dotnet-plain", new string('6', 40), "tracemap/0.1.0"), []);

        var design = await DatabaseDesignReviewReporter.BuildReportAsync(
            new DatabaseDesignReviewOptions(idx, Path.Combine(temp.Path, "design")));
        Assert.Empty(design.GlobalObjects);

        var release = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, idx, Path.Combine(temp.Path, "release"), Scope: "sql-evidence"));
        Assert.Equal(ReleaseReviewStatuses.Deferred, release.Report.SqlEvidence.Status);
    }

    private static ScanManifest Manifest(string scanId, string repoName, string commitSha, string scannerVersion) =>
        new(
            scanId,
            repoName,
            null,
            "dev",
            commitSha,
            scannerVersion,
            DateTimeOffset.UnixEpoch,
            "Level2SemanticPartial",
            "Succeeded",
            [],
            [],
            [],
            []);

    private static CodeFact SettingFact(
        string factId,
        ScanManifest manifest,
        string adapter,
        string ruleId,
        string extractorId,
        string extractorVersion,
        string filePath,
        int startLine,
        int endLine,
        string module,
        string modulePath,
        string scope,
        string configurationKey,
        string settingSource,
        string providerToken,
        string providerFamily,
        Dictionary<string, string>? extra = null)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["adapter"] = adapter,
            ["configurationKey"] = configurationKey,
            ["limitations"] = "Secret-safe static declarative database setting only; does not prove runtime provider selection.",
            ["module"] = module,
            ["modulePath"] = modulePath,
            ["parserSwitchAllowed"] = "false",
            ["providerFamily"] = providerFamily,
            ["providerToken"] = providerToken,
            ["runtimeUseProven"] = "false",
            ["scope"] = scope,
            ["settingSource"] = settingSource,
            ["useProven"] = "false"
        };
        if (extra is not null)
        {
            foreach (var (k, v) in extra)
            {
                props[k] = v;
            }
        }

        return new CodeFact(
            factId,
            manifest.ScanId,
            manifest.RepoName,
            manifest.CommitSha,
            string.IsNullOrEmpty(modulePath) ? null : modulePath,
            FactTypes.DatabaseSettingDeclared,
            ruleId,
            EvidenceTiers.Tier2Structural,
            module,
            providerFamily,
            configurationKey,
            new EvidenceSpan(filePath, startLine, endLine, null, extractorId, extractorVersion),
            props);
    }

    private static CodeFact SqlResourceFact(
        string factId,
        ScanManifest manifest,
        string adapter,
        string ruleId,
        string extractorId,
        string extractorVersion,
        string filePath,
        string tier,
        string module,
        string modulePath,
        string scope,
        string ownershipStatus,
        string ownershipBasis,
        string migrationSetId,
        string explicitIntentEngine = "unknown",
        string configuredFamily = "unknown",
        string resolvedProviderFamily = "unknown",
        string resolvedProviderBasis = "unknown",
        string lowerLayerDisagreement = "false")
    {
        // Mirror real adapter output: SqlResourceDeclared carries configuredSettingKey (not configurationKey).
        var props = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["adapter"] = adapter,
            ["configuredFamily"] = configuredFamily,
            ["configuredFamilySource"] = configuredFamily == "unknown" ? "none" : "declarative-setting",
            ["configuredSettingKey"] = configuredFamily == "unknown" ? "none" : "db.provider",
            ["configuredSettingStatus"] = configuredFamily == "unknown" ? "none" : "unique",
            ["dependencyHintFamily"] = "unknown",
            ["dependencyHintStatus"] = "none",
            ["explicitIntentEngine"] = explicitIntentEngine,
            ["limitations"] = "Neutral standalone SQL resource attribution only; does not switch parsers or prove runtime selection.",
            ["lowerLayerDisagreement"] = lowerLayerDisagreement,
            ["migrationSetId"] = migrationSetId,
            ["module"] = module,
            ["modulePath"] = modulePath,
            ["ownershipBasis"] = ownershipBasis,
            ["ownershipStatus"] = ownershipStatus,
            ["parserSwitchAllowed"] = "false",
            ["resolvedProviderBasis"] = resolvedProviderBasis,
            ["resolvedProviderFamily"] = resolvedProviderFamily,
            ["runtimeUseProven"] = "false",
            ["scope"] = scope,
            ["useProven"] = "false"
        };

        return new CodeFact(
            factId,
            manifest.ScanId,
            manifest.RepoName,
            manifest.CommitSha,
            string.IsNullOrEmpty(modulePath) ? null : modulePath,
            FactTypes.SqlResourceDeclared,
            ruleId,
            tier,
            filePath,
            resolvedProviderFamily,
            migrationSetId,
            new EvidenceSpan(filePath, 1, 1, null, extractorId, extractorVersion),
            props);
    }

    private static CodeFact GapFact(
        string factId,
        ScanManifest manifest,
        string adapter,
        string ruleId,
        string extractorId,
        string extractorVersion,
        string filePath,
        string module,
        string modulePath,
        string scope,
        string gapKind,
        string configurationKey,
        string settingSource,
        int startLine = 1,
        int endLine = 1,
        Dictionary<string, string>? extra = null)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["adapter"] = adapter,
            ["category"] = gapKind,
            ["configurationKey"] = configurationKey,
            ["coverageLabel"] = "reduced",
            ["gapKind"] = gapKind,
            ["limitations"] = "Declarative database setting or standalone SQL ownership evidence is unresolved.",
            ["module"] = module,
            ["modulePath"] = modulePath,
            ["scope"] = scope,
            ["settingSource"] = settingSource
        };
        if (extra is not null)
        {
            foreach (var (k, v) in extra)
            {
                props[k] = v;
            }
        }

        return new CodeFact(
            factId,
            manifest.ScanId,
            manifest.RepoName,
            manifest.CommitSha,
            string.IsNullOrEmpty(modulePath) ? null : modulePath,
            FactTypes.AnalysisGap,
            ruleId,
            EvidenceTiers.Tier4Unknown,
            null,
            configurationKey,
            gapKind,
            new EvidenceSpan(filePath, startLine, endLine, null, extractorId, extractorVersion),
            props);
    }

    [Fact]
    public void SafePath_and_declarative_db_provenance_reject_traversal_home_and_leading_whitespace_workstation_paths()
    {
        // CombinedReportHelpers.SafePath must trim before rooted/UNC/drive/home/traversal checks.
        Assert.StartsWith("absolute-path-hash:", CombinedReportHelpers.SafePath(" /opt/private-host/settings.py"), StringComparison.Ordinal);
        Assert.StartsWith("absolute-path-hash:", CombinedReportHelpers.SafePath(" \\\\corp-fs\\share\\settings.py"), StringComparison.Ordinal);
        Assert.StartsWith("absolute-path-hash:", CombinedReportHelpers.SafePath("../../opt/private-host/settings.py"), StringComparison.Ordinal);
        Assert.StartsWith("absolute-path-hash:", CombinedReportHelpers.SafePath("~/private/settings.py"), StringComparison.Ordinal);
        Assert.StartsWith("absolute-path-hash:", CombinedReportHelpers.SafePath("~"), StringComparison.Ordinal);
        Assert.Equal("services/billing/settings.py", CombinedReportHelpers.SafePath("services/billing/settings.py"));

        var commit = new string('e', 40);
        var pyManifest = Manifest("scan-py-path-guard", "py-app", commit, "python-adapter/0.6.0");

        var validSetting = SettingFact(
            "valid-py-path",
            pyManifest,
            "python",
            RuleIds.PythonDeclarativeDbSettings,
            "python-declarative-db-settings",
            "python-declarative-db-settings/0.1.0",
            "services/billing/settings.py",
            1,
            3,
            "services/billing",
            "services/billing/pyproject.toml",
            "module",
            "django.databases.engine",
            "django-settings",
            "django.db.backends.postgresql",
            "postgresql");

        var paddedUnixPath = validSetting with
        {
            FactId = "bad-padded-unix",
            Evidence = validSetting.Evidence with { FilePath = " /opt/private-host/secret-repo/settings.py" }
        };
        var paddedUncPath = validSetting with
        {
            FactId = "bad-padded-unc",
            Evidence = validSetting.Evidence with { FilePath = " \\\\corp-fs\\share\\settings.py" }
        };
        var traversalPath = validSetting with
        {
            FactId = "bad-traversal-path",
            Evidence = validSetting.Evidence with { FilePath = "../../opt/private-host/secret-repo/settings.py" }
        };
        var homePath = validSetting with
        {
            FactId = "bad-home-path",
            Evidence = validSetting.Evidence with { FilePath = "~/secret-repo/settings.py" }
        };
        var badProjectPath = validSetting with
        {
            FactId = "bad-project-path",
            ProjectPath = "../../outside/pyproject.toml"
        };
        var rejectedBadExtractorWithTraversal = traversalPath with
        {
            FactId = "bad-extractor-with-traversal",
            Evidence = traversalPath.Evidence with { ExtractorVersion = "python-declarative-db-settings/0.0.0" }
        };

        Assert.True(DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(pyManifest, validSetting, commit));
        Assert.False(DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(pyManifest, paddedUnixPath, commit));
        Assert.False(DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(pyManifest, paddedUncPath, commit));
        Assert.False(DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(pyManifest, traversalPath, commit));
        Assert.False(DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(pyManifest, homePath, commit));
        Assert.False(DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(pyManifest, badProjectPath, commit));

        var runbook = SqlRunbookPacketBuilder.Build(new ScanResult(
            pyManifest,
            [validSetting, paddedUnixPath, paddedUncPath, traversalPath, homePath, badProjectPath, rejectedBadExtractorWithTraversal],
            []));

        var runbookJson = System.Text.Json.JsonSerializer.Serialize(runbook);
        Assert.Contains("services/billing/settings.py", runbookJson, StringComparison.Ordinal);
        Assert.DoesNotContain("/opt/private-host", runbookJson, StringComparison.Ordinal);
        Assert.DoesNotContain("corp-fs", runbookJson, StringComparison.Ordinal);
        Assert.DoesNotContain("../../", runbookJson, StringComparison.Ordinal);
        Assert.DoesNotContain("~/secret-repo", runbookJson, StringComparison.Ordinal);

        var sanitizedRejected = DeclarativeDatabaseSettingsContract.CreateSanitizedRejectedEvidence(rejectedBadExtractorWithTraversal, commit);
        Assert.Equal(string.Empty, sanitizedRejected.FilePath);
    }

    private static string MetadataValue(IReadOnlyList<KeyValuePair<string, string>> metadata, string key) =>
        metadata.FirstOrDefault(pair => string.Equals(pair.Key, key, StringComparison.Ordinal)).Value ?? string.Empty;

    private static string ReadCombinedFactDump(string combinedPath)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = combinedPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            select sources.label, sources.language, facts.original_fact_id, facts.fact_type, facts.rule_id,
                   facts.evidence_tier, facts.file_path, facts.start_line, facts.end_line,
                   coalesce(facts.snippet_hash, ''), coalesce(facts.extractor_id, ''), coalesce(facts.extractor_version, ''),
                   facts.properties_json
            from combined_facts facts
            join index_sources sources on sources.source_index_id = facts.source_index_id
            order by sources.label, facts.file_path, facts.start_line, facts.fact_type, facts.original_fact_id;
            """;
        var rows = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var cols = new string[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                cols[i] = reader.IsDBNull(i) ? string.Empty : reader.GetValue(i).ToString() ?? string.Empty;
            }
            rows.Add(string.Join('|', cols));
        }
        return string.Join('\n', rows);
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "rules", "rule-catalog.yml")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
