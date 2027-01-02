using System.Globalization;
using System.Text.RegularExpressions;
using TraceMap.Core;

namespace TraceMap.Reporting;

internal static class DeclarativeDatabaseSettingsContract
{
    private sealed record AdapterProvenanceSpec(
        string Adapter,
        string SettingRuleId,
        string SqlResourceRuleId,
        string GapRuleId,
        string ExtractorId,
        IReadOnlySet<string> AllowedExtractorVersions,
        string ScannerPrefix,
        Version MinScannerVersion);

    private static readonly AdapterProvenanceSpec[] AdapterSpecs =
    [
        new(
            "typescript",
            RuleIds.TypeScriptDeclarativeDbSettings,
            RuleIds.TypeScriptDatabaseSqlResource,
            RuleIds.TypeScriptDeclarativeDbSettingsGap,
            "typescript-declarative-db-settings",
            new HashSet<string>(StringComparer.Ordinal) { "typescript-declarative-db-settings/0.1.0" },
            "tracemap-typescript/",
            new Version(0, 3, 0)),
        new(
            "python",
            RuleIds.PythonDeclarativeDbSettings,
            RuleIds.PythonDatabaseSqlResource,
            RuleIds.PythonDeclarativeDbSettingsGap,
            "python-declarative-db-settings",
            new HashSet<string>(StringComparer.Ordinal) { "python-declarative-db-settings/0.1.0" },
            "python-adapter/",
            new Version(0, 6, 0)),
        new(
            "jvm",
            RuleIds.JvmDeclarativeDbSettings,
            RuleIds.JvmDatabaseSqlResource,
            RuleIds.JvmDeclarativeDbSettingsGap,
            "jvm-declarative-db-settings",
            new HashSet<string>(StringComparer.Ordinal) { "jvm-declarative-db-settings/0.1.0" },
            "tracemap-jvm/",
            new Version(0, 2, 0)),
        new(
            "swift",
            RuleIds.SwiftDeclarativeDbSettings,
            RuleIds.SwiftDatabaseSqlResource,
            RuleIds.SwiftDeclarativeDbSettingsGap,
            "swift-declarative-db-settings",
            new HashSet<string>(StringComparer.Ordinal) { "0.1.0", "swift-declarative-db-settings/0.1.0" },
            "tracemap-swift/",
            new Version(0, 3, 0))
    ];

    private static readonly Dictionary<string, AdapterProvenanceSpec> SpecByRuleId = AdapterSpecs
        .SelectMany(spec => new[]
        {
            new KeyValuePair<string, AdapterProvenanceSpec>(spec.SettingRuleId, spec),
            new KeyValuePair<string, AdapterProvenanceSpec>(spec.SqlResourceRuleId, spec),
            new KeyValuePair<string, AdapterProvenanceSpec>(spec.GapRuleId, spec)
        })
        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> AllRuleIds = new HashSet<string>(SpecByRuleId.Keys, StringComparer.Ordinal);

    private static readonly HashSet<string> AllowedProviderFamilies = new(StringComparer.Ordinal)
    {
        "postgresql",
        "mysql",
        "sqlite",
        "sqlserver",
        "cockroachdb",
        "mongodb",
        "turso",
        "singlestore",
        "gel",
        "oracle"
    };

    private static readonly HashSet<string> AllowedScopes = new(StringComparer.Ordinal)
    {
        "package",
        "module",
        "target",
        "repository",
        "unowned"
    };

    private static readonly HashSet<string> AllowedOwnershipStatuses = new(StringComparer.Ordinal)
    {
        "owned",
        "unowned",
        "competing"
    };

    private static readonly HashSet<string> AllowedExplicitIntentEngines = new(StringComparer.Ordinal)
    {
        "postgresql",
        "sqlserver",
        "sqlite",
        "mysql",
        "oracle",
        "unknown"
    };

    private static readonly HashSet<string> AllowedResolvedProviderBases = new(StringComparer.Ordinal)
    {
        "explicit-sql-ownership-intent",
        "invalid-explicit-intent",
        "declarative-database-setting",
        "scoped-dependency-hint",
        "conflicting-inference",
        "unknown"
    };

    private static readonly Dictionary<string, string> TypeScriptPrismaAllowlist = new(StringComparer.Ordinal)
    {
        ["postgresql"] = "postgresql",
        ["postgres"] = "postgresql",
        ["mysql"] = "mysql",
        ["sqlite"] = "sqlite",
        ["sqlserver"] = "sqlserver",
        ["cockroachdb"] = "cockroachdb",
        ["mongodb"] = "mongodb"
    };

    private static readonly Dictionary<string, string> TypeScriptDrizzleAllowlist = new(StringComparer.Ordinal)
    {
        ["postgresql"] = "postgresql",
        ["mysql"] = "mysql",
        ["sqlite"] = "sqlite",
        ["turso"] = "turso",
        ["singlestore"] = "singlestore",
        ["gel"] = "gel"
    };

    private static readonly Dictionary<string, string> PythonDjangoAllowlist = new(StringComparer.Ordinal)
    {
        ["django.db.backends.postgresql"] = "postgresql",
        ["django.db.backends.postgresql_psycopg2"] = "postgresql",
        ["django.contrib.gis.db.backends.postgis"] = "postgresql",
        ["django.db.backends.mysql"] = "mysql",
        ["django.contrib.gis.db.backends.mysql"] = "mysql",
        ["django.db.backends.sqlite3"] = "sqlite",
        ["django.contrib.gis.db.backends.spatialite"] = "sqlite",
        ["django.db.backends.oracle"] = "oracle",
        ["django.contrib.gis.db.backends.oracle"] = "oracle",
        ["mssql"] = "sqlserver",
        ["sql_server.pyodbc"] = "sqlserver"
    };

    private static readonly Dictionary<string, string> JvmXmlAllowlist = new(StringComparer.Ordinal)
    {
        ["org.postgresql.Driver"] = "postgresql",
        ["com.mysql.cj.jdbc.Driver"] = "mysql",
        ["com.mysql.jdbc.Driver"] = "mysql",
        ["org.mariadb.jdbc.Driver"] = "mysql",
        ["com.microsoft.sqlserver.jdbc.SQLServerDriver"] = "sqlserver",
        ["org.sqlite.JDBC"] = "sqlite",
        ["oracle.jdbc.OracleDriver"] = "oracle",
        ["oracle.jdbc.driver.OracleDriver"] = "oracle",
        ["org.hibernate.dialect.PostgreSQLDialect"] = "postgresql",
        ["org.hibernate.dialect.PostgreSQL10Dialect"] = "postgresql",
        ["org.hibernate.dialect.PostgreSQL95Dialect"] = "postgresql",
        ["org.hibernate.dialect.PostgreSQL94Dialect"] = "postgresql",
        ["org.hibernate.dialect.PostgreSQL92Dialect"] = "postgresql",
        ["org.hibernate.dialect.PostgreSQL9Dialect"] = "postgresql",
        ["org.hibernate.dialect.PostgresPlusDialect"] = "postgresql",
        ["org.hibernate.dialect.MySQLDialect"] = "mysql",
        ["org.hibernate.dialect.MySQL8Dialect"] = "mysql",
        ["org.hibernate.dialect.MySQL57Dialect"] = "mysql",
        ["org.hibernate.dialect.MySQL55Dialect"] = "mysql",
        ["org.hibernate.dialect.MySQL5InnoDBDialect"] = "mysql",
        ["org.hibernate.dialect.MySQL5Dialect"] = "mysql",
        ["org.hibernate.dialect.MariaDBDialect"] = "mysql",
        ["org.hibernate.dialect.MariaDB106Dialect"] = "mysql",
        ["org.hibernate.dialect.MariaDB103Dialect"] = "mysql",
        ["org.hibernate.dialect.MariaDB102Dialect"] = "mysql",
        ["org.hibernate.dialect.MariaDB10Dialect"] = "mysql",
        ["org.hibernate.dialect.SQLServerDialect"] = "sqlserver",
        ["org.hibernate.dialect.SQLServer2016Dialect"] = "sqlserver",
        ["org.hibernate.dialect.SQLServer2012Dialect"] = "sqlserver",
        ["org.hibernate.dialect.SQLServer2008Dialect"] = "sqlserver",
        ["org.hibernate.dialect.OracleDialect"] = "oracle",
        ["org.hibernate.dialect.Oracle12cDialect"] = "oracle",
        ["org.hibernate.dialect.Oracle10gDialect"] = "oracle",
        ["org.hibernate.community.dialect.SQLiteDialect"] = "sqlite",
        ["org.hibernate.dialect.SQLiteDialect"] = "sqlite"
    };

    private static readonly Dictionary<string, string> JvmPropertiesOrYamlAllowlist = new Dictionary<string, string>(JvmXmlAllowlist, StringComparer.Ordinal)
    {
        ["postgresql"] = "postgresql",
        ["pgsql"] = "postgresql",
        ["mysql"] = "mysql",
        ["mariadb"] = "mysql",
        ["mssql"] = "sqlserver",
        ["sqlite"] = "sqlite",
        ["oracle"] = "oracle",
        ["POSTGRESQL"] = "postgresql",
        ["MYSQL"] = "mysql",
        ["SQL_SERVER"] = "sqlserver",
        ["sql_server"] = "sqlserver",
        ["ORACLE"] = "oracle"
    };

    private static readonly Dictionary<string, string> SwiftVaporFluentAllowlist = new(StringComparer.Ordinal)
    {
        ["postgres"] = "postgresql",
        ["mysql"] = "mysql",
        ["sqlite"] = "sqlite",
        ["mongo"] = "mongodb"
    };

    private static readonly Dictionary<(string Adapter, string SettingSource), Dictionary<string, string>> ProviderTokenAllowlists = new()
    {
        [("typescript", "prisma-schema")] = TypeScriptPrismaAllowlist,
        [("typescript", "drizzle-config")] = TypeScriptDrizzleAllowlist,
        [("python", "django-settings")] = PythonDjangoAllowlist,
        [("jvm", "jvm-properties")] = JvmPropertiesOrYamlAllowlist,
        [("jvm", "jvm-yaml")] = JvmPropertiesOrYamlAllowlist,
        [("jvm", "jpa-persistence-xml")] = JvmXmlAllowlist,
        [("jvm", "hibernate-cfg-xml")] = JvmXmlAllowlist,
        [("swift", "vapor-fluent")] = SwiftVaporFluentAllowlist
    };

    private static readonly string[] SettingMetadataKeys =
    [
        "adapter",
        "module",
        "modulePath",
        "scope",
        "configurationKey",
        "settingSource",
        "providerToken",
        "providerFamily",
        "datasourceName",
        "databaseAlias",
        "packageName",
        "targetName",
        "runtimeUseProven",
        "useProven",
        "parserSwitchAllowed",
        "coverageLabel"
    ];

    private static readonly string[] SqlResourceMetadataKeys =
    [
        "adapter",
        "module",
        "modulePath",
        "scope",
        "configurationKey",
        "ownershipStatus",
        "ownershipBasis",
        "migrationSetId",
        "explicitIntentEngine",
        "configuredFamily",
        "configuredFamilySource",
        "configuredSettingKey",
        "configuredSettingStatus",
        "dependencyHintFamily",
        "dependencyHintStatus",
        "dependencyHintPackages",
        "lowerLayerDisagreement",
        "resolvedProviderFamily",
        "resolvedProviderBasis",
        "packageName",
        "targetName",
        "runtimeUseProven",
        "useProven",
        "parserSwitchAllowed",
        "coverageLabel"
    ];

    private static readonly string[] GapMetadataKeys =
    [
        "adapter",
        "module",
        "modulePath",
        "scope",
        "configurationKey",
        "settingSource",
        "gapKind",
        "category",
        "coverageLabel",
        "packageName",
        "targetName",
        "competingOwners",
        "conflictingFamilies",
        "conflictingProviders",
        "explicitIntentEngine",
        "configuredFamily",
        "dependencyHintFamily"
    ];

    private static readonly Regex SafeClosedValueRegex = new(
        @"^[A-Za-z0-9._:@/+,\-\[\]]{1,160}$",
        EvidenceDocsExporter.SafetyPatternOptions,
        EvidenceDocsExporter.RegexTimeout);

    private static readonly Regex SecretPatternRegex = new(
        @"(://|(?:^|[^A-Za-z0-9_])(?:password|pwd|passwd|secret|token|apikey|api_key|api-key|access_key|private_key|user\s*id|uid|user|username|host|server|data\s*source|connection\s*string|connectionstring)\s*[=:]|(?:^|[^A-Za-z0-9_])(?:jdbc|postgres|postgresql|mysql|mariadb|mongodb|mssql|sqlserver|oracle|sqlite):|(?:^|[\\/\s])[^\\/\s:@]+:[^\\/\s@]+@)",
        EvidenceDocsExporter.SafetyPatternOptions | RegexOptions.IgnoreCase,
        EvidenceDocsExporter.RegexTimeout);

    public static bool IsDeclarativeDbRule(string? ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId) && SpecByRuleId.ContainsKey(ruleId);

    public static bool IsDeclarativeDbSettingRule(string? ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId)
        && SpecByRuleId.TryGetValue(ruleId, out var spec)
        && string.Equals(ruleId, spec.SettingRuleId, StringComparison.Ordinal);

    public static bool IsSqlResourceRule(string? ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId)
        && SpecByRuleId.TryGetValue(ruleId, out var spec)
        && string.Equals(ruleId, spec.SqlResourceRuleId, StringComparison.Ordinal);

    public static bool IsDeclarativeDbGapRule(string? ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId)
        && SpecByRuleId.TryGetValue(ruleId, out var spec)
        && string.Equals(ruleId, spec.GapRuleId, StringComparison.Ordinal);

    public static bool HasCompatibleProvenance(
        ScanManifest? manifest,
        CodeFact fact,
        string? expectedCommitSha = null)
    {
        if (fact is null
            || string.IsNullOrWhiteSpace(fact.FactId)
            || ContainsSecretMaterial(fact.FactId)
            || !SpecByRuleId.TryGetValue(fact.RuleId, out var spec)
            || fact.Evidence is null
            || fact.Properties is null)
        {
            return false;
        }

        if (!IsKnownCommitSha(fact.CommitSha))
        {
            return false;
        }

        if (manifest is not null)
        {
            if (!IsKnownCommitSha(manifest.CommitSha)
                || !string.Equals(manifest.CommitSha, fact.CommitSha, StringComparison.OrdinalIgnoreCase)
                || !HasCompatibleScannerVersion(manifest.ScannerVersion, spec))
            {
                return false;
            }
        }

        if (expectedCommitSha is not null)
        {
            if (!IsKnownCommitSha(expectedCommitSha)
                || !string.Equals(expectedCommitSha, fact.CommitSha, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        var evidence = fact.Evidence;
        if (!IsSafeRelativeFilePath(evidence.FilePath)
            || (!string.IsNullOrEmpty(fact.ProjectPath) && !IsSafeRelativeFilePath(fact.ProjectPath))
            || evidence.StartLine <= 0
            || evidence.EndLine < evidence.StartLine
            || !string.IsNullOrEmpty(evidence.SnippetHash)
            || !string.Equals(evidence.ExtractorId, spec.ExtractorId, StringComparison.Ordinal)
            || !spec.AllowedExtractorVersions.Contains(evidence.ExtractorVersion))
        {
            return false;
        }

        var props = fact.Properties;
        if (!string.Equals(props.GetValueOrDefault("adapter"), spec.Adapter, StringComparison.Ordinal))
        {
            return false;
        }

        var limitations = props.GetValueOrDefault("limitations");
        if (string.IsNullOrWhiteSpace(limitations) || ContainsSecretMaterial(limitations))
        {
            return false;
        }

        var limitationAlias = props.GetValueOrDefault("limitation");
        if (!string.IsNullOrEmpty(limitationAlias) && ContainsSecretMaterial(limitationAlias))
        {
            return false;
        }

        var ruleLimitationsAlias = props.GetValueOrDefault("ruleLimitations");
        if (!string.IsNullOrEmpty(ruleLimitationsAlias) && ContainsSecretMaterial(ruleLimitationsAlias))
        {
            return false;
        }

        var coverageLabel = props.GetValueOrDefault("coverageLabel");
        if (!string.IsNullOrEmpty(coverageLabel) && !IsSafeClosedValue(coverageLabel))
        {
            return false;
        }

        var coverage = props.GetValueOrDefault("coverage");
        if (!string.IsNullOrEmpty(coverage) && !IsSafeClosedValue(coverage))
        {
            return false;
        }

        var scope = props.GetValueOrDefault("scope");
        if (string.IsNullOrWhiteSpace(scope) || !AllowedScopes.Contains(scope))
        {
            return false;
        }

        var module = props.GetValueOrDefault("module");
        if (!IsSafeRelativeModulePath(module))
        {
            return false;
        }

        var modulePath = props.GetValueOrDefault("modulePath");
        if (!string.IsNullOrEmpty(modulePath) && !IsSafeRelativeModulePath(modulePath))
        {
            return false;
        }

        if (string.Equals(fact.RuleId, spec.SettingRuleId, StringComparison.Ordinal))
        {
            var configKey = props.GetValueOrDefault("configurationKey");
            if (string.IsNullOrWhiteSpace(configKey) || !IsSafeClosedValue(configKey))
            {
                return false;
            }

            if (fact.FactType != FactTypes.DatabaseSettingDeclared
                || fact.EvidenceTier is not (EvidenceTiers.Tier2Structural or EvidenceTiers.Tier3SyntaxOrTextual))
            {
                return false;
            }

            if (!HasFalseRuntimeInvariants(props))
            {
                return false;
            }

            var providerFamily = props.GetValueOrDefault("providerFamily");
            var providerToken = props.GetValueOrDefault("providerToken");
            var settingSource = props.GetValueOrDefault("settingSource");
            return !string.IsNullOrWhiteSpace(providerFamily)
                && AllowedProviderFamilies.Contains(providerFamily)
                && !string.IsNullOrWhiteSpace(settingSource)
                && !string.IsNullOrWhiteSpace(providerToken)
                && ProviderTokenAllowlists.TryGetValue((spec.Adapter, settingSource), out var allowlist)
                && allowlist.TryGetValue(providerToken, out var mappedFamily)
                && string.Equals(mappedFamily, providerFamily, StringComparison.Ordinal);
        }

        if (string.Equals(fact.RuleId, spec.SqlResourceRuleId, StringComparison.Ordinal))
        {
            if (fact.FactType != FactTypes.SqlResourceDeclared
                || fact.EvidenceTier is not (EvidenceTiers.Tier2Structural or EvidenceTiers.Tier3SyntaxOrTextual or EvidenceTiers.Tier4Unknown))
            {
                return false;
            }

            if (!HasFalseRuntimeInvariants(props))
            {
                return false;
            }

            var optionalConfigKey = props.GetValueOrDefault("configurationKey");
            if (!string.IsNullOrEmpty(optionalConfigKey) && !IsSafeClosedValue(optionalConfigKey))
            {
                return false;
            }

            var configuredSettingKey = props.GetValueOrDefault("configuredSettingKey");
            if (!string.IsNullOrEmpty(configuredSettingKey) && !IsSafeClosedValue(configuredSettingKey))
            {
                return false;
            }

            var explicitIntent = props.GetValueOrDefault("explicitIntentEngine");
            if (!string.IsNullOrEmpty(explicitIntent) && !AllowedExplicitIntentEngines.Contains(explicitIntent))
            {
                return false;
            }

            var configuredFamily = props.GetValueOrDefault("configuredFamily");
            if (!string.IsNullOrEmpty(configuredFamily) && configuredFamily != "unknown" && !AllowedProviderFamilies.Contains(configuredFamily))
            {
                return false;
            }

            var dependencyHintFamily = props.GetValueOrDefault("dependencyHintFamily");
            if (!string.IsNullOrEmpty(dependencyHintFamily) && dependencyHintFamily != "unknown" && !AllowedProviderFamilies.Contains(dependencyHintFamily))
            {
                return false;
            }

            var resolvedProviderBasis = props.GetValueOrDefault("resolvedProviderBasis");
            if (!string.IsNullOrEmpty(resolvedProviderBasis) && !AllowedResolvedProviderBases.Contains(resolvedProviderBasis))
            {
                return false;
            }

            var ownershipStatus = props.GetValueOrDefault("ownershipStatus");
            var resolvedFamily = props.GetValueOrDefault("resolvedProviderFamily");
            var disagreement = props.GetValueOrDefault("lowerLayerDisagreement");
            if (string.IsNullOrWhiteSpace(ownershipStatus)
                || !AllowedOwnershipStatuses.Contains(ownershipStatus)
                || string.IsNullOrWhiteSpace(resolvedFamily)
                || (resolvedFamily != "unknown" && !AllowedProviderFamilies.Contains(resolvedFamily))
                || disagreement is not ("true" or "false"))
            {
                return false;
            }

            // Fail-closed invariant: unowned or competing resources MUST stay Tier4Unknown with unknown provider.
            if (ownershipStatus is "unowned" or "competing"
                && (resolvedFamily != "unknown" || fact.EvidenceTier != EvidenceTiers.Tier4Unknown))
            {
                return false;
            }

            return true;
        }

        if (string.Equals(fact.RuleId, spec.GapRuleId, StringComparison.Ordinal))
        {
            var configKey = props.GetValueOrDefault("configurationKey");
            if (string.IsNullOrWhiteSpace(configKey) || !IsSafeClosedValue(configKey))
            {
                return false;
            }

            if (fact.FactType != FactTypes.AnalysisGap
                || fact.EvidenceTier != EvidenceTiers.Tier4Unknown)
            {
                return false;
            }

            var gapKind = props.GetValueOrDefault("gapKind") ?? props.GetValueOrDefault("category");
            var category = props.GetValueOrDefault("category");
            var classification = props.GetValueOrDefault("classification");
            return !string.IsNullOrWhiteSpace(gapKind)
                && IsSafeClosedValue(gapKind)
                && (string.IsNullOrEmpty(category) || IsSafeClosedValue(category))
                && (string.IsNullOrEmpty(classification) || IsSafeClosedValue(classification));
        }

        return false;
    }

    public static IReadOnlyList<KeyValuePair<string, string>> ProjectSafeMetadata(CodeFact fact)
    {
        if (fact.Properties is null)
        {
            return [];
        }

        var keys = fact.FactType switch
        {
            FactTypes.DatabaseSettingDeclared => SettingMetadataKeys,
            FactTypes.SqlResourceDeclared => SqlResourceMetadataKeys,
            FactTypes.AnalysisGap when IsDeclarativeDbGapRule(fact.RuleId) => GapMetadataKeys,
            _ => Array.Empty<string>()
        };

        var pairs = new List<KeyValuePair<string, string>>();
        foreach (var key in keys)
        {
            if (!fact.Properties.TryGetValue(key, out var raw))
            {
                continue;
            }

            var safe = SafeMetadataValue(key, raw);
            if (!string.IsNullOrEmpty(safe))
            {
                pairs.Add(new KeyValuePair<string, string>(key, safe));
            }
        }

        return pairs
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ThenBy(pair => pair.Value, StringComparer.Ordinal)
            .ToArray();
    }

    public static string SafeDisplayValue(string? value, string fallback = "unknown")
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var trimmed = value.Trim();
        return IsSafeClosedValue(trimmed) ? trimmed : fallback;
    }

    public static string SafeModuleDisplayValue(string? value, string fallback = "unknown")
    {
        if (!IsSafeRelativeModulePath(value))
        {
            return fallback;
        }

        return CombinedReportHelpers.SafePath(value!.Trim());
    }

    public static string SafeSettingDisplayName(CodeFact fact)
    {
        var adapter = SafeDisplayValue(fact.Properties?.GetValueOrDefault("adapter"), "unknown");
        var key = SafeDisplayValue(fact.Properties?.GetValueOrDefault("configurationKey"), "setting");
        var family = SafeDisplayValue(fact.Properties?.GetValueOrDefault("providerFamily"), "unknown");
        return $"{adapter}:{key}={family}";
    }

    public static string SafeSqlResourceDisplayName(CodeFact fact)
    {
        var adapter = SafeDisplayValue(fact.Properties?.GetValueOrDefault("adapter"), "unknown");
        var ownership = SafeDisplayValue(fact.Properties?.GetValueOrDefault("ownershipStatus"), "unowned");
        var family = SafeDisplayValue(fact.Properties?.GetValueOrDefault("resolvedProviderFamily"), "unknown");
        return $"{adapter}:{ownership}:{family}";
    }

    public static string CoverageLabelFor(CodeFact fact)
    {
        if (fact.FactType == FactTypes.DatabaseSettingDeclared)
        {
            return "bounded-static-declarative-db-settings";
        }

        if (fact.FactType == FactTypes.SqlResourceDeclared)
        {
            return fact.EvidenceTier == EvidenceTiers.Tier4Unknown
                ? "reduced-static-declarative-db-settings"
                : "bounded-static-sql-resource";
        }

        return "reduced-static-declarative-db-settings";
    }

    public static SqlRunbookEvidence CreateSanitizedRejectedEvidence(CodeFact fact, string commitSha)
    {
        var rawPath = fact.Evidence?.FilePath;
        var safePath = IsSafeRelativeFilePath(rawPath)
            ? rawPath!.Trim().Replace('\\', '/')
            : string.Empty;

        var startLine = fact.Evidence?.StartLine ?? 0;
        var endLine = fact.Evidence?.EndLine ?? 0;
        if (startLine < 0) startLine = 0;
        if (endLine < startLine) endLine = startLine;

        var safeFactId = !string.IsNullOrWhiteSpace(fact.FactId) && IsSafeClosedValue(fact.FactId)
            ? fact.FactId.Trim()
            : $"redacted-fact:{CombinedReportHelpers.Hash(fact.FactId ?? string.Empty, 16)}";

        return new SqlRunbookEvidence(
            fact.RuleId,
            EvidenceTiers.Tier4Unknown,
            IsKnownCommitSha(commitSha) ? commitSha : "unknown",
            safePath,
            new SqlRunbookLineSpan(startLine, endLine),
            SafeDisplayValue(fact.Evidence?.ExtractorId),
            SafeDisplayValue(fact.Evidence?.ExtractorVersion),
            "reduced",
            [safeFactId],
            ["Unverified declarative database settings fact omitted; raw upstream properties and limitations were not projected."]);
    }

    private static string SafeMetadataValue(string key, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return key == "modulePath" ? string.Empty : "unknown";
        }

        var trimmed = raw.Trim();
        if (ContainsSecretMaterial(trimmed))
        {
            return "unavailable";
        }

        if (key == "module")
        {
            return SafeModuleDisplayValue(trimmed, "unavailable");
        }

        if (key == "modulePath")
        {
            return SafeModuleDisplayValue(trimmed, "unavailable");
        }

        if (key == "competingOwners")
        {
            var safeOwners = trimmed
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(owner => SafeModuleDisplayValue(owner, string.Empty))
                .Where(owner => !string.IsNullOrEmpty(owner))
                .ToArray();
            return safeOwners.Length > 0 ? string.Join(',', safeOwners) : "unavailable";
        }

        return IsSafeClosedValue(trimmed) ? trimmed : "unavailable";
    }

    private static bool HasFalseRuntimeInvariants(IReadOnlyDictionary<string, string> props) =>
        string.Equals(props.GetValueOrDefault("runtimeUseProven"), "false", StringComparison.Ordinal)
        && string.Equals(props.GetValueOrDefault("useProven"), "false", StringComparison.Ordinal)
        && string.Equals(props.GetValueOrDefault("parserSwitchAllowed"), "false", StringComparison.Ordinal);

    private static bool HasCompatibleScannerVersion(string? scannerVersion, AdapterProvenanceSpec spec)
    {
        if (string.IsNullOrWhiteSpace(scannerVersion)
            || !scannerVersion.StartsWith(spec.ScannerPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var versionPart = scannerVersion[spec.ScannerPrefix.Length..];
        var separatorIndex = versionPart.IndexOfAny(['-', '+']);
        if (separatorIndex >= 0)
        {
            versionPart = versionPart[..separatorIndex];
        }

        var segments = versionPart.Split('.');
        if (segments.Length != 3
            || !int.TryParse(segments[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(segments[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            return false;
        }

        return new Version(major, minor, patch) >= spec.MinScannerVersion;
    }

    private static bool IsKnownCommitSha(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length is >= 7 and <= 64
        && value.All(Uri.IsHexDigit)
        && value.Trim('0').Length > 0;

    private static bool IsSafeRelativeFilePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        // Reject leading/trailing whitespace so whitespace-padded absolute/UNC paths fail closed.
        if (value.Length != value.Trim().Length)
        {
            return false;
        }

        if (!IsSafeRelativeModulePath(value))
        {
            return false;
        }

        var normalized = value.Replace('\\', '/');
        return normalized != ".";
    }

    private static bool IsSafeRelativeModulePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 512
            || ContainsSecretMaterial(trimmed)
            || trimmed.Contains('|')
            || trimmed.Contains('`'))
        {
            return false;
        }

        var safePath = CombinedReportHelpers.SafePath(trimmed);
        if (safePath == "n/a"
            || safePath.StartsWith("absolute-path-hash:", StringComparison.Ordinal)
            || ContainsSecretMaterial(safePath))
        {
            return false;
        }

        foreach (var segment in safePath.Split('/'))
        {
            if (segment == "..")
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeClosedValue(string value) =>
        SafeClosedValueRegex.IsMatch(value)
        && !ContainsSecretMaterial(value)
        && !value.Contains("..", StringComparison.Ordinal);

    private static bool ContainsSecretMaterial(string value) =>
        value.Any(char.IsControl)
        || SecretPatternRegex.IsMatch(value);
}
