package com.tracemap.jvm.extract;

import com.fasterxml.jackson.core.JsonParser;
import com.fasterxml.jackson.core.JsonToken;
import com.fasterxml.jackson.core.StreamReadFeature;
import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.json.JsonMapper;
import com.fasterxml.jackson.dataformat.yaml.YAMLFactory;
import com.fasterxml.jackson.dataformat.yaml.YAMLParser;
import com.tracemap.jvm.facts.FactFactory;
import com.tracemap.jvm.model.CodeFact;
import com.tracemap.jvm.model.EvidenceTiers;
import com.tracemap.jvm.model.FactTypes;
import com.tracemap.jvm.model.FileInventoryItem;
import com.tracemap.jvm.model.RuleIds;
import com.tracemap.jvm.model.ScanManifest;
import com.tracemap.jvm.model.ScannerVersions;
import com.tracemap.jvm.scan.AnalysisGapCollector;
import com.tracemap.jvm.storage.JsonSupport;
import com.tracemap.jvm.util.Hashes;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.StringReader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.Deque;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import javax.xml.XMLConstants;
import javax.xml.parsers.SAXParser;
import javax.xml.parsers.SAXParserFactory;
import org.xml.sax.Attributes;
import org.xml.sax.EntityResolver;
import org.xml.sax.InputSource;
import org.xml.sax.Locator;
import org.xml.sax.helpers.DefaultHandler;

public final class DeclarativeDatabaseSettingsExtractor {
    private static final String ADAPTER_NAME = "jvm";
    private static final String EXTRACTOR_ID = "jvm-declarative-db-settings";
    private static final String OWNERSHIP_SCHEMA_VERSION = "sql-ownership/v1";
    private static final String OWNERSHIP_MANIFEST_NAME = "tracemap-sql-ownership.json";
    private static final String OWNERSHIP_SIDECAR_SUFFIX = ".sql.tracemap-sql-ownership.json";

    private static final String SETTING_LIMITATION =
        "Secret-safe static declarative database setting only; exact allowlisted non-secret JVM driver and ORM dialect tokens are retained without inspecting JDBC URLs, connection strings, credentials, hosts, or environment values. Does not execute config or prove runtime provider selection.";
    private static final String SQL_RESOURCE_LIMITATION =
        "Neutral standalone SQL resource attribution only; requires explicit sql-ownership/v1 linkage, separates module-local declarative settings from direct compile/runtime JDBC driver hints, excludes test resources and non-direct Maven scopes, does not add dedicated SQLite/MySQL/Oracle/T-SQL DDL parsing, and never proves runtime selection or execution.";
    private static final String GAP_LIMITATION =
        "Declarative database setting or standalone SQL ownership evidence is missing, dynamic, profile-specific, unsupported, ambiguous, conflicting, or unparseable; unresolved settings stay unknown without inspecting or hashing secret values.";

    private static final Pattern APPLICATION_PROPERTIES_PROFILE = Pattern.compile("^application-.+\\.properties$");
    private static final Pattern APPLICATION_YAML_PROFILE = Pattern.compile("^application-.+\\.ya?ml$");
    private static final Pattern QUARKUS_PROFILE_PREFIX = Pattern.compile("^%([A-Za-z0-9_-]+)\\.(.+)$");
    private static final Pattern QUARKUS_NAMED_DB_KIND = Pattern.compile("^quarkus\\.datasource\\.(?:\"([^\"]+)\"|([^.]+))\\.db-kind$");
    private static final Pattern SAFE_DATASOURCE_NAME = Pattern.compile("^[A-Za-z_][A-Za-z0-9_-]{0,63}$");
    private static final Pattern SAFE_MIGRATION_SET_ID = Pattern.compile("^[A-Za-z0-9._-]{1,128}$");
    private static final Pattern MAVEN_FILTER_PLACEHOLDER = Pattern.compile("@[A-Za-z0-9._-]+@");
    private static final Pattern WINDOWS_DRIVE_PREFIX = Pattern.compile("^[A-Za-z]:.*");
    private static final Pattern XML_ENTITY_DECL = Pattern.compile("(?i)<!\\s*ENTITY\\b");

    private static final Set<String> OWNERSHIP_INTENT_ENGINE_FAMILIES = Set.of(
        "postgresql",
        "sqlserver",
        "sqlite",
        "mysql",
        "oracle",
        "unknown");

    private static final Set<String> MANIFEST_ROOT_KEYS = Set.of("schemaVersion", "mappings");
    private static final Set<String> MANIFEST_MAPPING_KEYS = Set.of(
        "ownerProject", "migrationSetId", "sqlPaths", "sqlDirectories", "recursive", "engineFamily");
    private static final Set<String> SIDECAR_ROOT_KEYS = Set.of(
        "schemaVersion", "ownerProject", "migrationSetId", "engineFamily");

    private static final Set<String> TEST_SOURCE_SUBDIRS = Set.of(
        "test",
        "tests",
        "testresources",
        "testfixtures",
        "integrationtest",
        "functionaltest",
        "androidtest",
        "it");

    // Closed exact allowlist of JDBC driver class names.
    public static final Map<String, String> JDBC_DRIVER_ALLOWLIST = Map.ofEntries(
        Map.entry("org.postgresql.Driver", "postgresql"),
        Map.entry("com.mysql.cj.jdbc.Driver", "mysql"),
        Map.entry("com.mysql.jdbc.Driver", "mysql"),
        Map.entry("org.mariadb.jdbc.Driver", "mysql"),
        Map.entry("com.microsoft.sqlserver.jdbc.SQLServerDriver", "sqlserver"),
        Map.entry("org.sqlite.JDBC", "sqlite"),
        Map.entry("oracle.jdbc.OracleDriver", "oracle"),
        Map.entry("oracle.jdbc.driver.OracleDriver", "oracle"));

    // Closed exact allowlist of Quarkus datasource db-kind tokens.
    public static final Map<String, String> QUARKUS_DB_KIND_ALLOWLIST = Map.ofEntries(
        Map.entry("postgresql", "postgresql"),
        Map.entry("pgsql", "postgresql"),
        Map.entry("mysql", "mysql"),
        Map.entry("mariadb", "mysql"),
        Map.entry("mssql", "sqlserver"),
        Map.entry("sqlite", "sqlite"),
        Map.entry("oracle", "oracle"));

    // Closed exact allowlist of Spring JPA Database enum tokens.
    public static final Map<String, String> SPRING_JPA_DATABASE_ALLOWLIST = Map.ofEntries(
        Map.entry("POSTGRESQL", "postgresql"),
        Map.entry("postgresql", "postgresql"),
        Map.entry("MYSQL", "mysql"),
        Map.entry("mysql", "mysql"),
        Map.entry("SQL_SERVER", "sqlserver"),
        Map.entry("sql_server", "sqlserver"),
        Map.entry("ORACLE", "oracle"),
        Map.entry("oracle", "oracle"));

    // Closed exact allowlist of Hibernate / JPA ORM dialect class names.
    public static final Map<String, String> HIBERNATE_DIALECT_ALLOWLIST = Map.ofEntries(
        Map.entry("org.hibernate.dialect.PostgreSQLDialect", "postgresql"),
        Map.entry("org.hibernate.dialect.PostgreSQL10Dialect", "postgresql"),
        Map.entry("org.hibernate.dialect.PostgreSQL95Dialect", "postgresql"),
        Map.entry("org.hibernate.dialect.PostgreSQL94Dialect", "postgresql"),
        Map.entry("org.hibernate.dialect.PostgreSQL92Dialect", "postgresql"),
        Map.entry("org.hibernate.dialect.PostgreSQL9Dialect", "postgresql"),
        Map.entry("org.hibernate.dialect.PostgresPlusDialect", "postgresql"),
        Map.entry("org.hibernate.dialect.MySQLDialect", "mysql"),
        Map.entry("org.hibernate.dialect.MySQL8Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.MySQL57Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.MySQL55Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.MySQL5InnoDBDialect", "mysql"),
        Map.entry("org.hibernate.dialect.MySQL5Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.MariaDBDialect", "mysql"),
        Map.entry("org.hibernate.dialect.MariaDB106Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.MariaDB103Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.MariaDB102Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.MariaDB10Dialect", "mysql"),
        Map.entry("org.hibernate.dialect.SQLServerDialect", "sqlserver"),
        Map.entry("org.hibernate.dialect.SQLServer2016Dialect", "sqlserver"),
        Map.entry("org.hibernate.dialect.SQLServer2012Dialect", "sqlserver"),
        Map.entry("org.hibernate.dialect.SQLServer2008Dialect", "sqlserver"),
        Map.entry("org.hibernate.dialect.OracleDialect", "oracle"),
        Map.entry("org.hibernate.dialect.Oracle12cDialect", "oracle"),
        Map.entry("org.hibernate.dialect.Oracle10gDialect", "oracle"),
        Map.entry("org.hibernate.community.dialect.SQLiteDialect", "sqlite"),
        Map.entry("org.hibernate.dialect.SQLiteDialect", "sqlite"));

    // Closed allowlist of module-local direct compile/runtime JDBC driver coordinates.
    public static final Map<String, String> JVM_DRIVER_COORDINATES = Map.ofEntries(
        Map.entry("org.postgresql:postgresql", "postgresql"),
        Map.entry("com.impossibl.pgjdbc-ng:pgjdbc-ng", "postgresql"),
        Map.entry("io.quarkus:quarkus-jdbc-postgresql", "postgresql"),
        Map.entry("com.mysql:mysql-connector-j", "mysql"),
        Map.entry("mysql:mysql-connector-java", "mysql"),
        Map.entry("org.mariadb.jdbc:mariadb-java-client", "mysql"),
        Map.entry("io.quarkus:quarkus-jdbc-mysql", "mysql"),
        Map.entry("io.quarkus:quarkus-jdbc-mariadb", "mysql"),
        Map.entry("com.microsoft.sqlserver:mssql-jdbc", "sqlserver"),
        Map.entry("io.quarkus:quarkus-jdbc-mssql", "sqlserver"),
        Map.entry("org.xerial:sqlite-jdbc", "sqlite"),
        Map.entry("com.oracle.database.jdbc:ojdbc11", "oracle"),
        Map.entry("com.oracle.database.jdbc:ojdbc10", "oracle"),
        Map.entry("com.oracle.database.jdbc:ojdbc8", "oracle"),
        Map.entry("com.oracle.ojdbc:ojdbc8", "oracle"),
        Map.entry("io.quarkus:quarkus-jdbc-oracle", "oracle"));

    private static final Set<String> PROPERTIES_DRIVER_KEYS = Set.of(
        "spring.datasource.driver-class-name",
        "spring.datasource.driverClassName",
        "spring.datasource.hikari.driver-class-name",
        "spring.datasource.hikari.driverClassName",
        "jakarta.persistence.jdbc.driver",
        "javax.persistence.jdbc.driver",
        "hibernate.connection.driver_class",
        "spring.jpa.properties.hibernate.connection.driver_class",
        "spring.jpa.properties.jakarta.persistence.jdbc.driver",
        "spring.jpa.properties.javax.persistence.jdbc.driver");

    private static final Set<String> PROPERTIES_DIALECT_KEYS = Set.of(
        "spring.jpa.database-platform",
        "spring.jpa.databasePlatform",
        "spring.jpa.properties.hibernate.dialect",
        "hibernate.dialect");

    private static final Set<String> PERSISTENCE_XML_DRIVER_KEYS = Set.of(
        "jakarta.persistence.jdbc.driver",
        "javax.persistence.jdbc.driver",
        "hibernate.connection.driver_class");

    private static final Set<String> PERSISTENCE_XML_DIALECT_KEYS = Set.of(
        "hibernate.dialect");

    private static final ObjectMapper STRICT_JSON = JsonMapper.builder()
        .enable(StreamReadFeature.STRICT_DUPLICATE_DETECTION)
        .build();

    private static final YAMLFactory YAML_FACTORY = new YAMLFactory();

    private DeclarativeDatabaseSettingsExtractor() {
    }

    public enum ConfigFileKind {
        PROPERTIES("jvm-properties"),
        YAML("jvm-yaml"),
        PERSISTENCE_XML("jpa-persistence-xml"),
        HIBERNATE_CFG_XML("hibernate-cfg-xml");

        private final String settingSource;

        ConfigFileKind(String settingSource) {
            this.settingSource = settingSource;
        }

        public String settingSource() {
            return settingSource;
        }
    }

    private enum KeyValueKind {
        JDBC_DRIVER,
        QUARKUS_DB_KIND,
        SPRING_JPA_DATABASE,
        HIBERNATE_DIALECT
    }

    private record MatchedKey(
        String canonicalKey,
        KeyValueKind valueKind,
        boolean profileSpecific,
        String datasourceName) {
    }

    private record ModuleScope(
        String module,
        String modulePath,
        String scope) {
    }

    private record ParsedEntry(
        String configurationKey,
        int startLine,
        int endLine,
        String outcome, // "literal", "dynamic", "unsupported", "duplicate", "profile-specific"
        String providerToken,
        String providerFamily,
        String datasourceName) {
    }

    private record FileParseResult(
        ConfigFileKind kind,
        boolean isProfileSpecificFile,
        boolean parseError,
        int parseErrorLine,
        String parseErrorGapKind,
        boolean multiDocConflict,
        int multiDocConflictLine,
        String multiDocConflictGapKind,
        int datasourceUnitCount,
        List<ParsedEntry> entries) {
    }

    private record ParsedSetting(
        ModuleScope moduleScope,
        String filePath,
        int startLine,
        int endLine,
        String settingSource,
        String configurationKey,
        String providerToken,
        String providerFamily,
        String tier,
        String datasourceName) {
    }

    private static final class ModuleState {
        final ModuleScope moduleScope;
        final List<ParsedSetting> settings = new ArrayList<>();
        final Set<String> distinctNamedDatasources = new TreeSet<>();
        int xmlDatasourceUnitCount = 0;
        boolean hasDefaultQuarkusDatasource = false;
        boolean hasDynamicOrInvalidGap = false;
        String firstConfigFile = null;
        String firstSettingSource = null;

        ModuleState(ModuleScope moduleScope) {
            this.moduleScope = moduleScope;
        }

        int effectiveDatasourceCount() {
            int quarkusCount = distinctNamedDatasources.size() + (hasDefaultQuarkusDatasource ? 1 : 0);
            return Math.max(xmlDatasourceUnitCount, quarkusCount);
        }
    }

    private record DependencyHintSummary(
        String family,
        String status, // "resolved", "conflicting-families", "none"
        List<String> packages,
        List<String> observedFamilies) {
        static final DependencyHintSummary NONE = new DependencyHintSummary("unknown", "none", List.of(), List.of());
    }

    private record ModuleSettingSummary(
        ModuleScope moduleScope,
        String configuredFamily,
        String configuredFamilySource,
        String configuredSettingKey,
        String configuredSettingStatus,
        String configuredTier,
        List<String> observedConfiguredFamilies,
        String dependencyHintFamily,
        String dependencyHintStatus,
        List<String> dependencyHintPackages,
        List<String> observedDependencyFamilies,
        boolean settingDependencyConflict) {
    }

    private record OwnershipClaim(
        String sqlPath,
        String ownerModulePath,
        String ownerModule,
        String ownershipBasis,
        String migrationSetId,
        String explicitIntentEngine,
        String sourcePath) {
    }

    public static boolean isDeclarativeDbConfigFile(String relativePath) {
        return classifyConfigFile(relativePath) != null;
    }

    public static boolean isOwnershipFile(String relativePath) {
        String normalized = normalizePath(relativePath);
        String base = basename(normalized);
        return OWNERSHIP_MANIFEST_NAME.equals(base) || normalized.endsWith(OWNERSHIP_SIDECAR_SUFFIX);
    }

    public static ConfigFileKind classifyConfigFile(String relativePath) {
        String normalized = normalizePath(relativePath);
        String base = basename(normalized);
        if ("application.properties".equals(base) || APPLICATION_PROPERTIES_PROFILE.matcher(base).matches()) {
            return ConfigFileKind.PROPERTIES;
        }
        if ("application.yml".equals(base)
            || "application.yaml".equals(base)
            || APPLICATION_YAML_PROFILE.matcher(base).matches()) {
            return ConfigFileKind.YAML;
        }
        if ("persistence.xml".equals(base)
            && ("META-INF/persistence.xml".equals(normalized) || normalized.endsWith("/META-INF/persistence.xml"))) {
            return ConfigFileKind.PERSISTENCE_XML;
        }
        if ("hibernate.cfg.xml".equals(base)) {
            return ConfigFileKind.HIBERNATE_CFG_XML;
        }
        return null;
    }

    private static boolean isProfileSpecificConfigFile(String relativePath) {
        String base = basename(normalizePath(relativePath));
        return APPLICATION_PROPERTIES_PROFILE.matcher(base).matches()
            || APPLICATION_YAML_PROFILE.matcher(base).matches();
    }

    /**
     * Produces a strictly secret-safe canonical projection of a JVM declarative database
     * config file for sourceSnapshotDigest. Only allowlisted non-secret tokens, line spans,
     * and categorical outcomes are included; JDBC URLs, usernames, passwords, comments,
     * rejected literals, and arbitrary file bytes are completely excluded so secret rotation
     * never perturbs sourceSnapshotDigest, scanId, or fact IDs.
     */
    public static String declarativeConfigSnapshotProjection(String relativePath, byte[] rawBytes) {
        String normalized = normalizePath(relativePath);
        ConfigFileKind kind = classifyConfigFile(normalized);
        boolean testResource = isTestResourcePath(normalized);
        Map<String, Object> root = new LinkedHashMap<>();
        root.put("projectionVersion", "jvm-declarative-db-snapshot/v1");
        root.put("relativePath", normalized);
        root.put("kind", kind == null ? "unknown" : kind.settingSource());
        root.put("isTestResource", testResource);
        if (kind == null || testResource) {
            // Test resource configs do not emit production declarative settings and must stay
            // completely invariant under any secret rotation.
            return toCanonicalJson(root);
        }
        FileParseResult parsed = parseConfigBytes(kind, normalized, rawBytes);
        root.put("isProfileSpecificFile", parsed.isProfileSpecificFile());
        root.put("parseError", parsed.parseError());
        root.put("parseErrorLine", parsed.parseErrorLine());
        root.put("parseErrorGapKind", parsed.parseErrorGapKind());
        root.put("multiDocConflict", parsed.multiDocConflict());
        root.put("multiDocConflictLine", parsed.multiDocConflictLine());
        root.put("multiDocConflictGapKind", parsed.multiDocConflictGapKind());
        root.put("datasourceUnitCount", parsed.datasourceUnitCount());
        List<Map<String, Object>> entryNodes = new ArrayList<>();
        List<ParsedEntry> sorted = new ArrayList<>(parsed.entries());
        sorted.sort(Comparator
            .comparing(ParsedEntry::configurationKey)
            .thenComparingInt(ParsedEntry::startLine)
            .thenComparingInt(ParsedEntry::endLine)
            .thenComparing(ParsedEntry::outcome)
            .thenComparing(e -> e.providerToken() == null ? "" : e.providerToken()));
        for (ParsedEntry entry : sorted) {
            Map<String, Object> node = new LinkedHashMap<>();
            node.put("configurationKey", entry.configurationKey());
            node.put("startLine", entry.startLine());
            node.put("endLine", entry.endLine());
            node.put("outcome", entry.outcome());
            if ("literal".equals(entry.outcome())) {
                node.put("providerToken", entry.providerToken());
                node.put("providerFamily", entry.providerFamily());
            }
            if (entry.datasourceName() != null) {
                node.put("datasourceName", entry.datasourceName());
            }
            entryNodes.add(node);
        }
        root.put("entries", entryNodes);
        return toCanonicalJson(root);
    }

    public static List<CodeFact> extract(
        ScanManifest manifest,
        Path repoPath,
        List<FileInventoryItem> inventory,
        List<CodeFact> existingFacts,
        AnalysisGapCollector gaps) {
        List<FileInventoryItem> dbConfigItems = new ArrayList<>();
        List<FileInventoryItem> sqlItems = new ArrayList<>();
        List<FileInventoryItem> ownershipItems = new ArrayList<>();

        for (FileInventoryItem item : inventory) {
            if (isDeclarativeDbConfigFile(item.relativePath())) {
                dbConfigItems.add(item);
            } else if ("Sql".equals(item.kind())) {
                sqlItems.add(item);
            } else if (isOwnershipFile(item.relativePath())) {
                ownershipItems.add(item);
            }
        }

        if (dbConfigItems.isEmpty() && sqlItems.isEmpty() && ownershipItems.isEmpty()) {
            return List.of();
        }

        List<CodeFact> facts = new ArrayList<>();
        Map<String, ModuleScope> moduleByPath = indexJvmModules(inventory);
        Map<String, DependencyHintSummary> dependencyHintsByModulePath =
            collectScopedDriverDependencyHints(manifest, existingFacts, moduleByPath, facts, gaps);

        Map<String, ModuleState> moduleStates = new TreeMap<>();
        Map<String, Boolean> boundaryCache = new HashMap<>();

        for (FileInventoryItem item : dbConfigItems) {
            ConfigFileKind kind = classifyConfigFile(item.relativePath());
            if (kind == null) {
                continue;
            }
            ModuleScope scope = resolveModuleScope(repoPath, item.relativePath(), moduleByPath, boundaryCache);
            String relativeToModule = relativeToModule(item.relativePath(), scope.module());
            if (isTestResourcePath(item.relativePath()) || isTestResourcePath(relativeToModule)) {
                // Test-scoped configs are strictly isolated from production config attribution.
                continue;
            }
            if (!isProductionResourceLocation(relativeToModule, kind)) {
                continue;
            }

            String stateKey = scope.modulePath().isEmpty() ? scope.module() : scope.modulePath();
            ModuleState state = moduleStates.computeIfAbsent(stateKey, ignored -> new ModuleState(scope));
            if (state.firstConfigFile == null) {
                state.firstConfigFile = item.relativePath();
                state.firstSettingSource = kind.settingSource();
            }

            if (item.skipped()) {
                state.hasDynamicOrInvalidGap = true;
                facts.add(createDbGap(
                    manifest,
                    item.relativePath(),
                    1,
                    1,
                    scope,
                    "declarative-db-setting-size-limit",
                    kind.settingSource(),
                    kind.settingSource(),
                    null,
                    Map.of(),
                    gaps));
                continue;
            }

            byte[] rawBytes;
            try {
                rawBytes = Files.readAllBytes(item.absolutePath());
            } catch (IOException exception) {
                state.hasDynamicOrInvalidGap = true;
                facts.add(createDbGap(
                    manifest,
                    item.relativePath(),
                    1,
                    1,
                    scope,
                    parseErrorGapKind(kind),
                    kind.settingSource(),
                    kind.settingSource(),
                    null,
                    Map.of(),
                    gaps));
                continue;
            }

            FileParseResult parsed = parseConfigBytes(kind, item.relativePath(), rawBytes);
            if (parsed.datasourceUnitCount() > 1) {
                state.xmlDatasourceUnitCount = Math.max(state.xmlDatasourceUnitCount, parsed.datasourceUnitCount());
            }
            if (parsed.parseError()) {
                state.hasDynamicOrInvalidGap = true;
                facts.add(createDbGap(
                    manifest,
                    item.relativePath(),
                    parsed.parseErrorLine(),
                    parsed.parseErrorLine(),
                    scope,
                    parsed.parseErrorGapKind(),
                    kind.settingSource(),
                    kind.settingSource(),
                    null,
                    Map.of(),
                    gaps));
            }
            if (parsed.multiDocConflict()) {
                state.hasDynamicOrInvalidGap = true;
                facts.add(createDbGap(
                    manifest,
                    item.relativePath(),
                    parsed.multiDocConflictLine(),
                    parsed.multiDocConflictLine(),
                    scope,
                    parsed.multiDocConflictGapKind(),
                    "spring.datasource",
                    kind.settingSource(),
                    null,
                    Map.of(),
                    gaps));
            }

            for (ParsedEntry entry : parsed.entries()) {
                if ("quarkus.datasource.db-kind".equals(entry.configurationKey())) {
                    state.hasDefaultQuarkusDatasource = true;
                } else if (entry.datasourceName() != null) {
                    state.distinctNamedDatasources.add(entry.datasourceName());
                }

                if (parsed.isProfileSpecificFile() || "profile-specific".equals(entry.outcome())) {
                    state.hasDynamicOrInvalidGap = true;
                    facts.add(createDbGap(
                        manifest,
                        item.relativePath(),
                        entry.startLine(),
                        entry.endLine(),
                        scope,
                        "profile-specific-database-setting",
                        entry.configurationKey(),
                        kind.settingSource(),
                        null,
                        Map.of(),
                        gaps));
                    continue;
                }

                switch (entry.outcome()) {
                    case "literal" -> {
                        if (parsed.parseError() || parsed.multiDocConflict()) {
                            // Fail closed when the same file has parse errors or multi-doc conflicts.
                            state.hasDynamicOrInvalidGap = true;
                        } else {
                            ParsedSetting setting = new ParsedSetting(
                                scope,
                                item.relativePath(),
                                entry.startLine(),
                                entry.endLine(),
                                kind.settingSource(),
                                entry.configurationKey(),
                                entry.providerToken(),
                                entry.providerFamily(),
                                EvidenceTiers.TIER2_STRUCTURAL,
                                entry.datasourceName());
                            state.settings.add(setting);
                            facts.add(createSettingFact(manifest, setting));
                        }
                    }
                    case "dynamic" -> {
                        state.hasDynamicOrInvalidGap = true;
                        facts.add(createDbGap(
                            manifest,
                            item.relativePath(),
                            entry.startLine(),
                            entry.endLine(),
                            scope,
                            "dynamic-database-setting",
                            entry.configurationKey(),
                            kind.settingSource(),
                            null,
                            Map.of(),
                            gaps));
                    }
                    case "unsupported" -> {
                        state.hasDynamicOrInvalidGap = true;
                        // NEVER echo, log, or hash the rejected value!
                        facts.add(createDbGap(
                            manifest,
                            item.relativePath(),
                            entry.startLine(),
                            entry.endLine(),
                            scope,
                            "unsupported-database-provider-token",
                            entry.configurationKey(),
                            kind.settingSource(),
                            null,
                            Map.of(),
                            gaps));
                    }
                    case "duplicate" -> {
                        state.hasDynamicOrInvalidGap = true;
                        facts.add(createDbGap(
                            manifest,
                            item.relativePath(),
                            entry.startLine(),
                            entry.endLine(),
                            scope,
                            "duplicate-database-setting",
                            entry.configurationKey(),
                            kind.settingSource(),
                            null,
                            Map.of(),
                            gaps));
                    }
                    default -> {
                        state.hasDynamicOrInvalidGap = true;
                    }
                }
            }
        }

        // Reconcile per-module declarative settings & module-local direct driver dependencies.
        Map<String, ModuleSettingSummary> summariesByModulePath = new TreeMap<>();
        for (Map.Entry<String, ModuleState> entry : moduleStates.entrySet()) {
            ModuleState state = entry.getValue();
            DependencyHintSummary depHint = dependencyHintsByModulePath.getOrDefault(
                state.moduleScope.modulePath(), DependencyHintSummary.NONE);
            ModuleSettingSummary summary = reconcileModule(manifest, state, depHint, facts, gaps);
            summariesByModulePath.put(entry.getKey(), summary);
        }

        // Ensure every inventoried module referenced by ownership or dependencies has a summary entry.
        for (Map.Entry<String, ModuleScope> entry : moduleByPath.entrySet()) {
            String modPath = entry.getKey();
            if (!summariesByModulePath.containsKey(modPath)) {
                DependencyHintSummary depHint = dependencyHintsByModulePath.getOrDefault(modPath, DependencyHintSummary.NONE);
                summariesByModulePath.put(modPath, new ModuleSettingSummary(
                    entry.getValue(),
                    "unknown",
                    "none",
                    "none",
                    "none",
                    EvidenceTiers.TIER4_UNKNOWN,
                    List.of(),
                    depHint.family(),
                    depHint.status(),
                    depHint.packages(),
                    depHint.observedFamilies(),
                    false));
            }
        }

        // Parse explicit sql-ownership/v1 manifests & sidecars.
        Set<String> sqlPathsSet = new LinkedHashSet<>();
        for (FileInventoryItem sqlItem : sqlItems) {
            sqlPathsSet.add(sqlItem.relativePath());
        }
        Map<String, List<OwnershipClaim>> ownershipClaims = new HashMap<>();
        Set<String> invalidExplicitSqlPaths = new HashSet<>();

        for (FileInventoryItem ownershipItem : ownershipItems) {
            parseOwnershipFile(
                manifest,
                repoPath,
                ownershipItem,
                moduleByPath,
                boundaryCache,
                sqlItems,
                sqlPathsSet,
                ownershipClaims,
                invalidExplicitSqlPaths,
                facts,
                gaps);
        }

        // Emit neutral standalone SQL resource attribution facts for every inventoried `.sql` file.
        for (FileInventoryItem sqlItem : sqlItems) {
            emitSqlResourceFact(
                manifest,
                sqlItem,
                ownershipClaims.getOrDefault(sqlItem.relativePath(), List.of()),
                invalidExplicitSqlPaths.contains(sqlItem.relativePath()),
                summariesByModulePath,
                facts,
                gaps);
        }

        return facts;
    }

    private static Map<String, ModuleScope> indexJvmModules(List<FileInventoryItem> inventory) {
        Map<String, ModuleScope> result = new TreeMap<>();
        for (FileInventoryItem item : inventory) {
            if ("MavenProject".equals(item.kind())
                || "GradleBuild".equals(item.kind())
                || "build.gradle.kts".equals(basename(normalizePath(item.relativePath())))) {
                String dir = posixDirname(item.relativePath());
                result.put(item.relativePath(), new ModuleScope(dir, item.relativePath(), "module"));
            }
        }
        return result;
    }

    private static ModuleScope resolveModuleScope(
        Path repoPath,
        String relativePath,
        Map<String, ModuleScope> moduleByPath,
        Map<String, Boolean> boundaryCache) {
        Path resolvedRoot = repoPath.toAbsolutePath().normalize();
        String current = posixDirname(relativePath);
        while (true) {
            for (String manifestName : List.of("pom.xml", "build.gradle.kts", "build.gradle")) {
                String candidate = ".".equals(current) ? manifestName : current + "/" + manifestName;
                ModuleScope found = moduleByPath.get(candidate);
                if (found != null) {
                    return found;
                }
            }
            // Fail closed if an uninventoried (e.g., excluded) module manifest exists on disk here.
            if (uninventoriedModuleManifestExists(resolvedRoot, current, boundaryCache)) {
                return new ModuleScope(current, "", "repository");
            }
            if (".".equals(current)) {
                break;
            }
            current = posixDirname(current);
        }
        return new ModuleScope(".", "", "repository");
    }

    private static boolean uninventoriedModuleManifestExists(
        Path resolvedRoot,
        String dir,
        Map<String, Boolean> cache) {
        Boolean cached = cache.get(dir);
        if (cached != null) {
            return cached;
        }
        boolean found = false;
        for (String manifestName : List.of("pom.xml", "build.gradle.kts", "build.gradle")) {
            String candidate = ".".equals(dir) ? manifestName : dir + "/" + manifestName;
            Path full = resolvedRoot.resolve(candidate).normalize();
            if ((full.startsWith(resolvedRoot) || full.equals(resolvedRoot)) && Files.isRegularFile(full)) {
                found = true;
                break;
            }
        }
        cache.put(dir, found);
        return found;
    }

    private static Map<String, DependencyHintSummary> collectScopedDriverDependencyHints(
        ScanManifest manifest,
        List<CodeFact> existingFacts,
        Map<String, ModuleScope> moduleByPath,
        List<CodeFact> facts,
        AnalysisGapCollector gaps) {
        Map<String, Map<String, Set<String>>> driversByModulePath = new TreeMap<>();

        for (CodeFact fact : existingFacts) {
            if (!FactTypes.PACKAGE_REFERENCED.equals(fact.factType()) || !RuleIds.BUILD_FILE.equals(fact.ruleId())) {
                continue;
            }
            Map<String, String> p = fact.properties();
            if (!"build-file".equals(p.get("sourceKind"))) {
                continue;
            }
            String ecosystem = p.get("ecosystem");
            if ("maven".equals(ecosystem)) {
                // Strictly coordinate with #1027 Maven dependency scoping:
                // ONLY module-local direct compile/runtime non-optional literal dependencies qualify.
                if (!"direct-dependency".equals(p.get("declarationRole"))
                    || !"direct".equals(p.get("directness"))
                    || !"runtime".equals(p.get("dependencyScope"))
                    || "true".equals(p.get("optional"))
                    || "system".equals(p.get("declaredScope"))
                    || !"declared-literal".equals(p.get("coordinateResolution"))) {
                    continue;
                }
            } else if ("gradle".equals(ecosystem)) {
                if (!"runtime".equals(p.get("dependencyScope"))) {
                    continue;
                }
            } else {
                continue;
            }

            String coord = p.getOrDefault("packageName", fact.targetSymbol() == null ? "" : fact.targetSymbol()).trim();
            String family = JVM_DRIVER_COORDINATES.get(coord);
            if (family == null) {
                continue;
            }
            String modPath = fact.evidence().filePath();
            driversByModulePath
                .computeIfAbsent(modPath, ignored -> new TreeMap<>())
                .computeIfAbsent(family, ignored -> new TreeSet<>())
                .add(coord);
        }

        Map<String, DependencyHintSummary> result = new TreeMap<>();
        for (Map.Entry<String, Map<String, Set<String>>> entry : driversByModulePath.entrySet()) {
            String modPath = entry.getKey();
            Map<String, Set<String>> byFamily = entry.getValue();
            List<String> families = new ArrayList<>(byFamily.keySet());
            List<String> allPackages = byFamily.values().stream()
                .flatMap(Set::stream)
                .distinct()
                .sorted()
                .toList();
            if (families.size() > 1) {
                ModuleScope scope = moduleByPath.getOrDefault(
                    modPath, new ModuleScope(posixDirname(modPath), modPath, "module"));
                String settingSource = modPath.endsWith("pom.xml") ? "maven-pom" : "gradle-build";
                String configKey = modPath.endsWith("pom.xml") ? "pom.dependencies" : "gradle.dependencies";
                Map<String, String> extra = new LinkedHashMap<>();
                extra.put("conflictingFamilies", String.join(",", families));
                extra.put("dependencyHintPackages", String.join(",", allPackages));
                facts.add(createDbGap(
                    manifest,
                    modPath,
                    1,
                    1,
                    scope,
                    "conflicting-database-dependencies",
                    configKey,
                    settingSource,
                    null,
                    extra,
                    gaps));
                result.put(modPath, new DependencyHintSummary("unknown", "conflicting-families", allPackages, families));
            } else if (families.size() == 1) {
                result.put(modPath, new DependencyHintSummary(families.getFirst(), "resolved", allPackages, families));
            }
        }
        return result;
    }

    private static FileParseResult parseConfigBytes(ConfigFileKind kind, String relativePath, byte[] rawBytes) {
        boolean isProfileFile = isProfileSpecificConfigFile(relativePath);
        String text = new String(rawBytes, StandardCharsets.UTF_8);
        if (!text.isEmpty() && text.charAt(0) == '\uFEFF') {
            text = text.substring(1);
        }
        return switch (kind) {
            case PROPERTIES -> parsePropertiesContent(isProfileFile, text);
            case YAML -> parseYamlContent(isProfileFile, text);
            case PERSISTENCE_XML -> parsePersistenceXmlContent(rawBytes, text);
            case HIBERNATE_CFG_XML -> parseHibernateCfgXmlContent(rawBytes, text);
        };
    }

    private static FileParseResult parsePropertiesContent(boolean isProfileFile, String text) {
        String[] rawLines = text.split("\r\n|\n|\r", -1);
        List<ParsedEntry> entries = new ArrayList<>();
        boolean parseError = false;
        int parseErrorLine = 1;
        boolean multiDocConflict = false;
        int multiDocConflictLine = 1;
        int docsWithDbKeys = 0;

        List<ParsedEntry> docEntries = new ArrayList<>();
        Set<String> seenKeysInDoc = new HashSet<>();
        Set<String> duplicateKeysInDoc = new HashSet<>();
        boolean docHasProfileGuard = false;
        int docStartLine = 1;

        int i = 0;
        while (i < rawLines.length) {
            int startLine = i + 1;
            String first = rawLines[i];
            int trimmedStart = skipLeadingSpaces(first);
            if (trimmedStart >= first.length()) {
                i++;
                continue;
            }
            char firstChar = first.charAt(trimmedStart);
            if (firstChar == '#' || firstChar == '!') {
                // Spring Boot 2.4+ multi-document properties separator (`#---` or `!---`).
                String trimmedComment = first.substring(trimmedStart).trim();
                if ("#---".equals(trimmedComment) || "!---".equals(trimmedComment)) {
                    if (!docEntries.isEmpty()) {
                        docsWithDbKeys++;
                        if (docsWithDbKeys > 1 && !multiDocConflict) {
                            multiDocConflict = true;
                            multiDocConflictLine = docStartLine;
                        }
                        appendFinalizedDocumentEntries(entries, docEntries, duplicateKeysInDoc, docHasProfileGuard);
                    }
                    docEntries = new ArrayList<>();
                    seenKeysInDoc = new HashSet<>();
                    duplicateKeysInDoc = new HashSet<>();
                    docHasProfileGuard = false;
                    docStartLine = startLine;
                }
                i++;
                continue;
            }
            StringBuilder logical = new StringBuilder();
            int endLine = startLine;
            String current = first.substring(trimmedStart);
            while (true) {
                if (endsWithUnescapedBackslash(current)) {
                    logical.append(current, 0, current.length() - 1);
                    i++;
                    if (i >= rawLines.length) {
                        break;
                    }
                    endLine = i + 1;
                    String cont = rawLines[i];
                    current = cont.substring(skipLeadingSpaces(cont));
                } else {
                    logical.append(current);
                    i++;
                    break;
                }
            }

            String line = logical.toString();
            int sepIdx = findPropertiesSeparator(line);
            String rawKey = sepIdx < 0 ? line : line.substring(0, sepIdx);
            String key;
            try {
                key = unescapePropertiesToken(rawKey);
            } catch (IllegalArgumentException exception) {
                continue;
            }
            String trimmedKey = key.trim();
            // Track Spring Boot conditional document activation guards without reading their values.
            if (isProfileActivationGuardKey(trimmedKey)) {
                docHasProfileGuard = true;
                continue;
            }
            MatchedKey matched = matchPropertiesOrYamlKey(trimmedKey);
            if (matched == null) {
                // Non-allowlisted key (including url, username, password, etc.) — NEVER inspect value!
                continue;
            }

            String rawVal = "";
            if (sepIdx >= 0) {
                int valStart = sepIdx;
                while (valStart < line.length() && isPropertiesSpace(line.charAt(valStart))) {
                    valStart++;
                }
                if (valStart < line.length() && (line.charAt(valStart) == '=' || line.charAt(valStart) == ':')) {
                    valStart++;
                    while (valStart < line.length() && isPropertiesSpace(line.charAt(valStart))) {
                        valStart++;
                    }
                }
                rawVal = line.substring(valStart);
            }

            if (matched.profileSpecific()) {
                docEntries.add(new ParsedEntry(
                    matched.canonicalKey(), startLine, endLine, "profile-specific", null, null, matched.datasourceName()));
                continue;
            }

            if (!seenKeysInDoc.add(matched.canonicalKey())) {
                duplicateKeysInDoc.add(matched.canonicalKey());
                docEntries.add(new ParsedEntry(
                    matched.canonicalKey(), startLine, endLine, "duplicate", null, null, matched.datasourceName()));
                continue;
            }

            String value;
            try {
                value = unescapePropertiesToken(rawVal).trim();
            } catch (IllegalArgumentException exception) {
                parseError = true;
                parseErrorLine = startLine;
                continue;
            }

            docEntries.add(classifyAllowlistedValue(matched, value, startLine, endLine));
        }

        if (!docEntries.isEmpty()) {
            docsWithDbKeys++;
            if (docsWithDbKeys > 1 && !multiDocConflict) {
                multiDocConflict = true;
                multiDocConflictLine = docStartLine;
            }
            appendFinalizedDocumentEntries(entries, docEntries, duplicateKeysInDoc, docHasProfileGuard);
        }

        return new FileParseResult(
            ConfigFileKind.PROPERTIES,
            isProfileFile,
            parseError,
            parseErrorLine,
            parseError ? "properties-config-parse-error" : "",
            multiDocConflict,
            multiDocConflictLine,
            multiDocConflict ? "multi-document-properties-database-conflict" : "",
            0,
            entries);
    }

    private static FileParseResult parseYamlContent(boolean isProfileFile, String text) {
        List<ParsedEntry> entries = new ArrayList<>();
        boolean parseError = false;
        int parseErrorLine = 1;
        boolean multiDocConflict = false;
        int multiDocConflictLine = 1;
        int docsWithDbKeys = 0;

        try (YAMLParser parser = YAML_FACTORY.createParser(text)) {
            JsonToken rootToken = parser.nextToken();
            while (rootToken != null) {
                int docLine = Math.max(1, parser.currentTokenLocation().getLineNr());
                List<ParsedEntry> docEntries = new ArrayList<>();
                boolean[] docHasProfileGuard = new boolean[] { false };
                boolean[] docHasDynamicAliasOrMerge = new boolean[] { false };
                Set<String> seenKeysInDoc = new HashSet<>();
                Set<String> duplicateKeysInDoc = new HashSet<>();
                Set<String> seenExplicitPrefixesInDoc = new HashSet<>();
                Map<String, Integer> duplicateOrNonObjectPrefixes = new LinkedHashMap<>();

                if (rootToken == JsonToken.START_OBJECT) {
                    walkYamlObject(
                        parser,
                        "",
                        docEntries,
                        seenKeysInDoc,
                        duplicateKeysInDoc,
                        seenExplicitPrefixesInDoc,
                        duplicateOrNonObjectPrefixes,
                        docHasProfileGuard,
                        docHasDynamicAliasOrMerge);
                } else {
                    parser.skipChildren();
                }

                if (!docEntries.isEmpty()) {
                    docsWithDbKeys++;
                    if (docsWithDbKeys > 1 && !multiDocConflict) {
                        multiDocConflict = true;
                        multiDocConflictLine = docLine;
                    }
                    // Fail closed if any ancestor prefix of a DB key was duplicated or assigned a non-object value.
                    for (ParsedEntry e : new ArrayList<>(docEntries)) {
                        for (Map.Entry<String, Integer> badPrefix : duplicateOrNonObjectPrefixes.entrySet()) {
                            if (isAncestorPrefix(badPrefix.getKey(), e.configurationKey())) {
                                duplicateKeysInDoc.add(e.configurationKey());
                                docEntries.add(new ParsedEntry(
                                    badPrefix.getKey(),
                                    badPrefix.getValue(),
                                    badPrefix.getValue(),
                                    "duplicate",
                                    null,
                                    null,
                                    null));
                            }
                        }
                    }
                    appendFinalizedDocumentEntries(
                        entries, docEntries, duplicateKeysInDoc, docHasProfileGuard[0], docHasDynamicAliasOrMerge[0]);
                }
                rootToken = parser.nextToken();
            }
        } catch (Exception exception) {
            // NEVER capture or log exception.getMessage() because YAML errors can quote secret lines!
            parseError = true;
            parseErrorLine = 1;
        }

        return new FileParseResult(
            ConfigFileKind.YAML,
            isProfileFile,
            parseError,
            parseErrorLine,
            parseError ? "yaml-config-parse-error" : "",
            multiDocConflict,
            multiDocConflictLine,
            multiDocConflict ? "multi-document-yaml-database-conflict" : "",
            0,
            entries);
    }

    private static void appendFinalizedDocumentEntries(
        List<ParsedEntry> target,
        List<ParsedEntry> docEntries,
        Set<String> duplicateKeysInDoc,
        boolean docHasProfileGuard) {
        appendFinalizedDocumentEntries(target, docEntries, duplicateKeysInDoc, docHasProfileGuard, false);
    }

    private static void appendFinalizedDocumentEntries(
        List<ParsedEntry> target,
        List<ParsedEntry> docEntries,
        Set<String> duplicateKeysInDoc,
        boolean docHasProfileGuard,
        boolean docHasDynamicAliasOrMerge) {
        Set<String> emittedDuplicates = new HashSet<>();
        for (ParsedEntry e : docEntries) {
            if ("duplicate".equals(e.outcome())) {
                String dupKey = e.configurationKey() + ":" + e.startLine();
                if (emittedDuplicates.add(dupKey)) {
                    target.add(e);
                }
                continue;
            }
            // Suppress shadowed/duplicated literal entries so they never emit Tier2Structural.
            if (duplicateKeysInDoc.contains(e.configurationKey())) {
                continue;
            }
            if (docHasDynamicAliasOrMerge && "literal".equals(e.outcome())) {
                // Fail closed: an unexpanded YAML merge key or alias inside a DB subtree may override
                // or conflict with literal keys in the same document.
                continue;
            }
            if (docHasProfileGuard) {
                target.add(new ParsedEntry(
                    e.configurationKey(),
                    e.startLine(),
                    e.endLine(),
                    "profile-specific",
                    null,
                    null,
                    e.datasourceName()));
            } else {
                target.add(e);
            }
        }
    }

    private static boolean isProfileActivationGuardKey(String key) {
        return "spring.config.activate.on-profile".equals(key)
            || "spring.config.activate.on-cloud-platform".equals(key)
            || "spring.profiles".equals(key);
    }

    private static boolean isAncestorPrefix(String prefix, String key) {
        return key.equals(prefix) || key.startsWith(prefix + ".");
    }

    private static void walkYamlObject(
        YAMLParser parser,
        String prefix,
        List<ParsedEntry> docEntries,
        Set<String> seenKeysInDoc,
        Set<String> duplicateKeysInDoc,
        Set<String> seenExplicitPrefixesInDoc,
        Map<String, Integer> duplicateOrNonObjectPrefixes,
        boolean[] docHasProfileGuard,
        boolean[] docHasDynamicAliasOrMerge) throws IOException {
        Set<String> seenFieldsInObject = new HashSet<>();
        while (true) {
            JsonToken token = parser.nextToken();
            if (token == null || token == JsonToken.END_OBJECT) {
                return;
            }
            if (token != JsonToken.FIELD_NAME) {
                parser.skipChildren();
                continue;
            }
            String fieldName = parser.currentName();
            String fullPath = prefix.isEmpty() ? fieldName : prefix + "." + fieldName;
            boolean duplicateInMapping = !seenFieldsInObject.add(fieldName);
            JsonToken valueToken = parser.nextToken();
            if (valueToken == null) {
                return;
            }
            int line = Math.max(1, parser.currentTokenLocation().getLineNr());

            // YAML merge keys (`<<: *alias` or `<<: [*a, *b]`) under a relevant DB prefix are not
            // expanded by streaming YAMLParser and can inject overriding/conflicting datasource settings.
            if ("<<".equals(fieldName) && !prefix.isEmpty() && isRelevantYamlPrefix(prefix)) {
                docHasDynamicAliasOrMerge[0] = true;
                parser.skipChildren();
                docEntries.add(new ParsedEntry(prefix, line, line, "dynamic", null, null, null));
                continue;
            }

            // Check profile/cloud activation guard presence ONLY (never store values).
            if ("spring.config.activate.on-profile".equals(fullPath)
                || "spring.config.activate.on-cloud-platform".equals(fullPath)
                || ("spring.profiles".equals(fullPath) && valueToken != JsonToken.START_OBJECT)) {
                docHasProfileGuard[0] = true;
                parser.skipChildren();
                continue;
            }

            MatchedKey matched = matchPropertiesOrYamlKey(fullPath);
            if (matched != null) {
                if (matched.profileSpecific()) {
                    parser.skipChildren();
                    docEntries.add(new ParsedEntry(
                        matched.canonicalKey(), line, line, "profile-specific", null, null, matched.datasourceName()));
                    continue;
                }
                if (duplicateInMapping || !seenKeysInDoc.add(matched.canonicalKey())) {
                    parser.skipChildren();
                    duplicateKeysInDoc.add(matched.canonicalKey());
                    docEntries.add(new ParsedEntry(
                        matched.canonicalKey(), line, line, "duplicate", null, null, matched.datasourceName()));
                    continue;
                }
                if (parser.isCurrentAlias()) {
                    // NEVER treat a YAML anchor name (*postgresql) as a literal provider value!
                    docHasDynamicAliasOrMerge[0] = true;
                    parser.skipChildren();
                    docEntries.add(new ParsedEntry(
                        matched.canonicalKey(), line, line, "dynamic", null, null, matched.datasourceName()));
                } else if (valueToken == JsonToken.VALUE_STRING) {
                    String value = parser.getText();
                    docEntries.add(classifyAllowlistedValue(matched, value == null ? "" : value.trim(), line, line));
                } else {
                    parser.skipChildren();
                    docEntries.add(new ParsedEntry(
                        matched.canonicalKey(), line, line, "dynamic", null, null, matched.datasourceName()));
                }
                continue;
            }

            // Track relevant YAML parent prefixes independently of the value token type!
            // A repeated relevant parent (whether object, null, scalar, or array), a YAML alias
            // (`datasource: *mysql_ds`), or a non-object replacement must fail closed.
            if (isRelevantYamlPrefix(fullPath)) {
                if (parser.isCurrentAlias()) {
                    docHasDynamicAliasOrMerge[0] = true;
                    parser.skipChildren();
                    docEntries.add(new ParsedEntry(fullPath, line, line, "dynamic", null, null, null));
                    continue;
                }
                boolean duplicateExplicitPrefix = duplicateInMapping || !seenExplicitPrefixesInDoc.add(fullPath);
                if (duplicateExplicitPrefix || valueToken != JsonToken.START_OBJECT) {
                    duplicateOrNonObjectPrefixes.putIfAbsent(fullPath, line);
                }
                if (valueToken == JsonToken.START_OBJECT) {
                    walkYamlObject(
                        parser,
                        fullPath,
                        docEntries,
                        seenKeysInDoc,
                        duplicateKeysInDoc,
                        seenExplicitPrefixesInDoc,
                        duplicateOrNonObjectPrefixes,
                        docHasProfileGuard,
                        docHasDynamicAliasOrMerge);
                } else {
                    parser.skipChildren();
                }
            } else {
                // Non-allowlisted subtree or scalar (including url, username, password) — skip without reading text!
                parser.skipChildren();
            }
        }
    }

    private static boolean isRelevantYamlPrefix(String path) {
        return path.equals("spring")
            || path.equals("spring.datasource")
            || path.equals("spring.datasource.hikari")
            || path.equals("spring.jpa")
            || path.equals("spring.jpa.properties")
            || path.equals("spring.jpa.properties.hibernate")
            || path.equals("spring.jpa.properties.hibernate.connection")
            || path.equals("spring.jpa.properties.jakarta")
            || path.equals("spring.jpa.properties.jakarta.persistence")
            || path.equals("spring.jpa.properties.jakarta.persistence.jdbc")
            || path.equals("spring.jpa.properties.javax")
            || path.equals("spring.jpa.properties.javax.persistence")
            || path.equals("spring.jpa.properties.javax.persistence.jdbc")
            || path.equals("spring.config")
            || path.equals("spring.config.activate")
            || path.equals("spring.profiles")
            || path.equals("jakarta")
            || path.equals("jakarta.persistence")
            || path.equals("jakarta.persistence.jdbc")
            || path.equals("javax")
            || path.equals("javax.persistence")
            || path.equals("javax.persistence.jdbc")
            || path.equals("hibernate")
            || path.equals("hibernate.connection")
            || path.equals("quarkus")
            || path.equals("quarkus.datasource")
            || path.startsWith("quarkus.datasource.")
            || path.startsWith("%");
    }

    private static FileParseResult parsePersistenceXmlContent(byte[] rawBytes, String text) {
        List<ParsedEntry> entries = new ArrayList<>();
        int[] unitCount = new int[] { 0 };
        boolean parseError = false;
        int parseErrorLine = 1;

        if (XML_ENTITY_DECL.matcher(text).find()) {
            return new FileParseResult(
                ConfigFileKind.PERSISTENCE_XML, false, true, 1, "xml-config-parse-error", false, 1, "", 0, List.of());
        }

        List<Set<String>> unitSeenKeys = new ArrayList<>();
        List<Set<String>> unitDuplicateKeys = new ArrayList<>();
        List<List<ParsedEntry>> unitEntries = new ArrayList<>();
        try {
            SAXParser parser = createSafeXmlParser();
            Deque<String> stack = new ArrayDeque<>();
            DefaultHandler handler = new DefaultHandler() {
                private Locator locator;

                @Override
                public void setDocumentLocator(Locator locator) {
                    this.locator = locator;
                }

                @Override
                public void startElement(String uri, String localName, String qName, Attributes attributes) {
                    String local = localName != null && !localName.isEmpty() ? localName : stripPrefix(qName);
                    stack.push(local);
                    if ("persistence-unit".equals(local)) {
                        unitCount[0]++;
                        unitSeenKeys.add(new HashSet<>());
                        unitDuplicateKeys.add(new HashSet<>());
                        unitEntries.add(new ArrayList<>());
                    } else if ("property".equals(local) && stack.contains("persistence-unit") && stack.contains("properties")) {
                        String propName = attributes.getValue("name");
                        if (propName == null) {
                            return;
                        }
                        String trimmedName = propName.trim();
                        MatchedKey matched = matchPersistenceXmlKey(trimmedName);
                        if (matched == null) {
                            // Never inspect value attribute of url/user/password/etc.!
                            return;
                        }
                        int line = locator == null ? 1 : Math.max(1, locator.getLineNumber());
                        Set<String> seen = unitSeenKeys.getLast();
                        Set<String> dupes = unitDuplicateKeys.getLast();
                        List<ParsedEntry> currentUnitEntries = unitEntries.getLast();
                        if (!seen.add(matched.canonicalKey())) {
                            dupes.add(matched.canonicalKey());
                            currentUnitEntries.add(new ParsedEntry(matched.canonicalKey(), line, line, "duplicate", null, null, null));
                            return;
                        }
                        String rawVal = attributes.getValue("value");
                        currentUnitEntries.add(classifyAllowlistedValue(matched, rawVal == null ? "" : rawVal.trim(), line, line));
                    }
                }

                @Override
                public void endElement(String uri, String localName, String qName) {
                    if (!stack.isEmpty()) {
                        stack.pop();
                    }
                }
            };
            parser.parse(new InputSource(new ByteArrayInputStream(rawBytes)), handler);
            for (int idx = 0; idx < unitEntries.size(); idx++) {
                appendFinalizedDocumentEntries(entries, unitEntries.get(idx), unitDuplicateKeys.get(idx), false);
            }
        } catch (Exception exception) {
            parseError = true;
            parseErrorLine = 1;
        }

        return new FileParseResult(
            ConfigFileKind.PERSISTENCE_XML,
            false,
            parseError,
            parseErrorLine,
            parseError ? "xml-config-parse-error" : "",
            false,
            1,
            "",
            unitCount[0],
            entries);
    }

    private static FileParseResult parseHibernateCfgXmlContent(byte[] rawBytes, String text) {
        List<ParsedEntry> entries = new ArrayList<>();
        int[] factoryCount = new int[] { 0 };
        boolean parseError = false;
        int parseErrorLine = 1;

        if (XML_ENTITY_DECL.matcher(text).find()) {
            return new FileParseResult(
                ConfigFileKind.HIBERNATE_CFG_XML, false, true, 1, "xml-config-parse-error", false, 1, "", 0, List.of());
        }

        List<Set<String>> factorySeenKeys = new ArrayList<>();
        List<Set<String>> factoryDuplicateKeys = new ArrayList<>();
        List<List<ParsedEntry>> factoryEntries = new ArrayList<>();
        try {
            SAXParser parser = createSafeXmlParser();
            Deque<String> stack = new ArrayDeque<>();
            DefaultHandler handler = new DefaultHandler() {
                private Locator locator;
                private MatchedKey activeKey;
                private int activeStartLine;
                private StringBuilder activeValue;

                @Override
                public void setDocumentLocator(Locator locator) {
                    this.locator = locator;
                }

                @Override
                public void startElement(String uri, String localName, String qName, Attributes attributes) {
                    String local = localName != null && !localName.isEmpty() ? localName : stripPrefix(qName);
                    stack.push(local);
                    if ("session-factory".equals(local)) {
                        factoryCount[0]++;
                        factorySeenKeys.add(new HashSet<>());
                        factoryDuplicateKeys.add(new HashSet<>());
                        factoryEntries.add(new ArrayList<>());
                    } else if ("property".equals(local) && stack.contains("session-factory")) {
                        String propName = attributes.getValue("name");
                        if (propName == null) {
                            return;
                        }
                        MatchedKey matched = matchHibernateCfgKey(propName.trim());
                        if (matched == null) {
                            // Never accumulate character text for url/username/password!
                            return;
                        }
                        activeKey = matched;
                        activeStartLine = locator == null ? 1 : Math.max(1, locator.getLineNumber());
                        activeValue = new StringBuilder();
                    }
                }

                @Override
                public void characters(char[] ch, int start, int length) {
                    if (activeKey != null && activeValue != null && length > 0) {
                        activeValue.append(ch, start, length);
                    }
                }

                @Override
                public void endElement(String uri, String localName, String qName) {
                    String local = localName != null && !localName.isEmpty() ? localName : stripPrefix(qName);
                    if ("property".equals(local) && activeKey != null) {
                        int endLine = locator == null ? activeStartLine : Math.max(activeStartLine, locator.getLineNumber());
                        Set<String> seen = factorySeenKeys.getLast();
                        Set<String> dupes = factoryDuplicateKeys.getLast();
                        List<ParsedEntry> currentFactoryEntries = factoryEntries.getLast();
                        if (!seen.add(activeKey.canonicalKey())) {
                            dupes.add(activeKey.canonicalKey());
                            currentFactoryEntries.add(new ParsedEntry(activeKey.canonicalKey(), activeStartLine, endLine, "duplicate", null, null, null));
                        } else {
                            String rawVal = activeValue == null ? "" : activeValue.toString().trim();
                            currentFactoryEntries.add(classifyAllowlistedValue(activeKey, rawVal, activeStartLine, endLine));
                        }
                        activeKey = null;
                        activeValue = null;
                    }
                    if (!stack.isEmpty()) {
                        stack.pop();
                    }
                }
            };
            parser.parse(new InputSource(new ByteArrayInputStream(rawBytes)), handler);
            for (int idx = 0; idx < factoryEntries.size(); idx++) {
                appendFinalizedDocumentEntries(entries, factoryEntries.get(idx), factoryDuplicateKeys.get(idx), false);
            }
        } catch (Exception exception) {
            parseError = true;
            parseErrorLine = 1;
        }

        return new FileParseResult(
            ConfigFileKind.HIBERNATE_CFG_XML,
            false,
            parseError,
            parseErrorLine,
            parseError ? "xml-config-parse-error" : "",
            false,
            1,
            "",
            factoryCount[0],
            entries);
    }

    private static SAXParser createSafeXmlParser() throws Exception {
        SAXParserFactory factory = SAXParserFactory.newInstance();
        factory.setNamespaceAware(true);
        factory.setXIncludeAware(false);
        factory.setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true);
        factory.setFeature("http://xml.org/sax/features/external-general-entities", false);
        factory.setFeature("http://xml.org/sax/features/external-parameter-entities", false);
        factory.setFeature("http://apache.org/xml/features/nonvalidating/load-external-dtd", false);
        SAXParser parser = factory.newSAXParser();
        EntityResolver emptyResolver = (publicId, systemId) -> new InputSource(new StringReader(""));
        parser.getXMLReader().setEntityResolver(emptyResolver);
        return parser;
    }

    private static MatchedKey matchPropertiesOrYamlKey(String rawKey) {
        if (rawKey == null || rawKey.isBlank()) {
            return null;
        }
        String key = rawKey.trim();
        boolean profilePrefixed = false;
        Matcher profileMatcher = QUARKUS_PROFILE_PREFIX.matcher(key);
        if (profileMatcher.matches()) {
            profilePrefixed = true;
            key = profileMatcher.group(2);
        }

        if (PROPERTIES_DRIVER_KEYS.contains(key)) {
            return new MatchedKey(key, KeyValueKind.JDBC_DRIVER, profilePrefixed, null);
        }
        if (PROPERTIES_DIALECT_KEYS.contains(key)) {
            return new MatchedKey(key, KeyValueKind.HIBERNATE_DIALECT, profilePrefixed, null);
        }
        if ("quarkus.datasource.db-kind".equals(key)) {
            return new MatchedKey(key, KeyValueKind.QUARKUS_DB_KIND, profilePrefixed, null);
        }
        if ("spring.jpa.database".equals(key)) {
            return new MatchedKey(key, KeyValueKind.SPRING_JPA_DATABASE, profilePrefixed, null);
        }
        Matcher namedQuarkus = QUARKUS_NAMED_DB_KIND.matcher(key);
        if (namedQuarkus.matches()) {
            String rawName = namedQuarkus.group(1) != null ? namedQuarkus.group(1) : namedQuarkus.group(2);
            String safeName = (rawName != null && SAFE_DATASOURCE_NAME.matcher(rawName).matches()) ? rawName : "invalid";
            return new MatchedKey("quarkus.datasource." + safeName + ".db-kind", KeyValueKind.QUARKUS_DB_KIND, profilePrefixed, safeName);
        }
        return null;
    }

    private static MatchedKey matchPersistenceXmlKey(String key) {
        if (PERSISTENCE_XML_DRIVER_KEYS.contains(key)) {
            return new MatchedKey(key, KeyValueKind.JDBC_DRIVER, false, null);
        }
        if (PERSISTENCE_XML_DIALECT_KEYS.contains(key)) {
            return new MatchedKey(key, KeyValueKind.HIBERNATE_DIALECT, false, null);
        }
        return null;
    }

    private static MatchedKey matchHibernateCfgKey(String key) {
        if ("hibernate.connection.driver_class".equals(key) || "connection.driver_class".equals(key)) {
            return new MatchedKey("hibernate.connection.driver_class", KeyValueKind.JDBC_DRIVER, false, null);
        }
        if ("hibernate.dialect".equals(key) || "dialect".equals(key)) {
            return new MatchedKey("hibernate.dialect", KeyValueKind.HIBERNATE_DIALECT, false, null);
        }
        return null;
    }

    private static ParsedEntry classifyAllowlistedValue(MatchedKey matched, String value, int startLine, int endLine) {
        if (value == null || value.isEmpty() || isDynamicPlaceholder(value)) {
            return new ParsedEntry(
                matched.canonicalKey(), startLine, endLine, "dynamic", null, null, matched.datasourceName());
        }
        Map<String, String> allowlist = switch (matched.valueKind()) {
            case JDBC_DRIVER -> JDBC_DRIVER_ALLOWLIST;
            case QUARKUS_DB_KIND -> QUARKUS_DB_KIND_ALLOWLIST;
            case SPRING_JPA_DATABASE -> SPRING_JPA_DATABASE_ALLOWLIST;
            case HIBERNATE_DIALECT -> HIBERNATE_DIALECT_ALLOWLIST;
        };
        String family = allowlist.get(value);
        if (family == null) {
            return new ParsedEntry(
                matched.canonicalKey(), startLine, endLine, "unsupported", null, null, matched.datasourceName());
        }
        return new ParsedEntry(
            matched.canonicalKey(), startLine, endLine, "literal", value, family, matched.datasourceName());
    }

    private static boolean isDynamicPlaceholder(String value) {
        return value.contains("${")
            || value.contains("#{")
            || value.contains("$(")
            || MAVEN_FILTER_PLACEHOLDER.matcher(value).find();
    }

    private static ModuleSettingSummary reconcileModule(
        ScanManifest manifest,
        ModuleState state,
        DependencyHintSummary depHint,
        List<CodeFact> facts,
        AnalysisGapCollector gaps) {
        List<String> distinctFamilies = state.settings.stream()
            .map(ParsedSetting::providerFamily)
            .distinct()
            .sorted()
            .toList();
        List<String> distinctSources = state.settings.stream()
            .map(ParsedSetting::settingSource)
            .distinct()
            .sorted()
            .toList();
        String primaryFile = !state.settings.isEmpty()
            ? state.settings.getFirst().filePath()
            : state.firstConfigFile != null
                ? state.firstConfigFile
                : state.moduleScope.modulePath().isEmpty() ? "." : state.moduleScope.modulePath();
        String primarySource = distinctSources.size() == 1
            ? distinctSources.getFirst()
            : state.firstSettingSource != null ? state.firstSettingSource : "jvm-properties";

        String configuredFamily = "unknown";
        String configuredFamilySource = "none";
        String configuredSettingKey = "none";
        String configuredSettingStatus = "none";
        String configuredTier = EvidenceTiers.TIER4_UNKNOWN;

        int datasourceCount = state.effectiveDatasourceCount();
        if (distinctFamilies.size() > 1) {
            configuredSettingStatus = "conflicting";
            facts.add(createDbGap(
                manifest,
                primaryFile,
                1,
                1,
                state.moduleScope,
                "conflicting-database-settings",
                "database.provider",
                primarySource,
                null,
                Map.of("conflictingFamilies", String.join(",", distinctFamilies)),
                gaps));
        } else if (datasourceCount > 1) {
            configuredSettingStatus = "ambiguous";
            facts.add(createDbGap(
                manifest,
                primaryFile,
                1,
                1,
                state.moduleScope,
                "multiple-database-datasources",
                "datasource.provider",
                primarySource,
                null,
                Map.of("datasourceCount", String.valueOf(datasourceCount)),
                gaps));
        } else if (state.hasDynamicOrInvalidGap) {
            configuredSettingStatus = state.settings.isEmpty() ? "dynamic" : "ambiguous";
        } else if (distinctFamilies.size() == 1 && !state.settings.isEmpty()) {
            configuredFamily = distinctFamilies.getFirst();
            configuredFamilySource = distinctSources.size() == 1 ? distinctSources.getFirst() : "multiple";
            configuredSettingKey = state.settings.size() == 1 ? state.settings.getFirst().configurationKey() : "multiple";
            configuredSettingStatus = "resolved";
            configuredTier = state.settings.stream().anyMatch(s -> EvidenceTiers.TIER3_SYNTAX_OR_TEXTUAL.equals(s.tier()))
                ? EvidenceTiers.TIER3_SYNTAX_OR_TEXTUAL
                : EvidenceTiers.TIER2_STRUCTURAL;
        }

        boolean settingDependencyConflict = false;
        if ("resolved".equals(configuredSettingStatus)
            && "resolved".equals(depHint.status())
            && !configuredFamily.equals(depHint.family())) {
            settingDependencyConflict = true;
            Map<String, String> extra = new LinkedHashMap<>();
            extra.put("configuredFamily", configuredFamily);
            extra.put("dependencyHintFamily", depHint.family());
            facts.add(createDbGap(
                manifest,
                state.moduleScope.modulePath().isEmpty() ? primaryFile : state.moduleScope.modulePath(),
                1,
                1,
                state.moduleScope,
                "database-setting-dependency-conflict",
                configuredSettingKey,
                primarySource,
                null,
                extra,
                gaps));
        }

        return new ModuleSettingSummary(
            state.moduleScope,
            configuredFamily,
            configuredFamilySource,
            configuredSettingKey,
            configuredSettingStatus,
            configuredTier,
            distinctFamilies,
            depHint.family(),
            depHint.status(),
            depHint.packages(),
            depHint.observedFamilies(),
            settingDependencyConflict);
    }

    private static void parseOwnershipFile(
        ScanManifest manifest,
        Path repoPath,
        FileInventoryItem item,
        Map<String, ModuleScope> moduleByPath,
        Map<String, Boolean> boundaryCache,
        List<FileInventoryItem> sqlItems,
        Set<String> sqlPathsSet,
        Map<String, List<OwnershipClaim>> ownershipClaims,
        Set<String> invalidExplicitSqlPaths,
        List<CodeFact> facts,
        AnalysisGapCollector gaps) {
        ModuleScope scope = resolveModuleScope(repoPath, item.relativePath(), moduleByPath, boundaryCache);
        String baseDir = posixDirname(item.relativePath());
        boolean isSidecar = item.relativePath().endsWith(OWNERSHIP_SIDECAR_SUFFIX);
        String sidecarTargetSql = isSidecar
            ? item.relativePath().substring(0, item.relativePath().length() - ".tracemap-sql-ownership.json".length())
            : null;

        Runnable markRootInvalidScope = () -> {
            if (sidecarTargetSql != null) {
                if (sqlPathsSet.contains(sidecarTargetSql)) {
                    invalidExplicitSqlPaths.add(sidecarTargetSql);
                }
                return;
            }
            String prefix = ".".equals(baseDir) ? "" : baseDir + "/";
            for (FileInventoryItem sqlItem : sqlItems) {
                if (prefix.isEmpty() || sqlItem.relativePath().startsWith(prefix)) {
                    invalidExplicitSqlPaths.add(sqlItem.relativePath());
                }
            }
        };

        if (item.skipped()) {
            markRootInvalidScope.run();
            emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
            return;
        }

        JsonNode root;
        try {
            byte[] bytes = Files.readAllBytes(item.absolutePath());
            root = STRICT_JSON.readTree(bytes);
        } catch (Exception exception) {
            markRootInvalidScope.run();
            emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
            return;
        }

        if (root == null || !root.isObject()) {
            markRootInvalidScope.run();
            emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
            return;
        }

        if (isSidecar) {
            if (!keysWithin(root, SIDECAR_ROOT_KEYS)
                || !root.has("schemaVersion")
                || !root.get("schemaVersion").isTextual()
                || !OWNERSHIP_SCHEMA_VERSION.equals(root.get("schemaVersion").asText())) {
                markRootInvalidScope.run();
                emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
                return;
            }
            if (!sqlPathsSet.contains(sidecarTargetSql)) {
                emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
                return;
            }
            ModuleScope owner = resolveOwnerModule(baseDir, root.get("ownerProject"), moduleByPath);
            String intent = parseOptionalEngineFamily(root.get("engineFamily"));
            String setId = parseOptionalMigrationSetId(root.get("migrationSetId"));
            if (owner == null || intent == null || setId == null) {
                markRootInvalidScope.run();
                emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
                return;
            }
            String effectiveSetId = setId.isEmpty()
                ? deterministicMigrationSetId(owner.module(), posixDirname(sidecarTargetSql), "explicit-sql-ownership-sidecar")
                : setId;
            ownershipClaims.computeIfAbsent(sidecarTargetSql, ignored -> new ArrayList<>()).add(new OwnershipClaim(
                sidecarTargetSql,
                owner.modulePath(),
                owner.module(),
                "explicit-sql-ownership-sidecar",
                effectiveSetId,
                intent,
                item.relativePath()));
            return;
        }

        if (!keysWithin(root, MANIFEST_ROOT_KEYS)
            || !root.has("schemaVersion")
            || !root.get("schemaVersion").isTextual()
            || !OWNERSHIP_SCHEMA_VERSION.equals(root.get("schemaVersion").asText())
            || !root.has("mappings")
            || !root.get("mappings").isArray()) {
            markRootInvalidScope.run();
            emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
            return;
        }

        for (JsonNode entry : root.get("mappings")) {
            if (entry == null || !entry.isObject()) {
                emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
                continue;
            }
            JsonNode recursiveNode = entry.get("recursive");
            Boolean recursive = recursiveNode == null
                ? Boolean.FALSE
                : recursiveNode.isBoolean() ? recursiveNode.booleanValue() : null;
            boolean effectiveRecursive = recursive == null || recursive;

            Set<String> matchedSqlPaths = new TreeSet<>();
            boolean pathsValid = true;

            JsonNode sqlPathsNode = entry.get("sqlPaths");
            if (sqlPathsNode != null) {
                if (!sqlPathsNode.isArray()) {
                    pathsValid = false;
                } else {
                    for (JsonNode rawPath : sqlPathsNode) {
                        if (rawPath == null || !rawPath.isTextual()) {
                            pathsValid = false;
                            continue;
                        }
                        String resolved = resolveBoundedRelativePath(baseDir, rawPath.asText());
                        if (resolved == null) {
                            pathsValid = false;
                            continue;
                        }
                        if (sqlPathsSet.contains(resolved)) {
                            matchedSqlPaths.add(resolved);
                        }
                    }
                }
            }

            JsonNode sqlDirsNode = entry.get("sqlDirectories");
            if (sqlDirsNode != null) {
                if (!sqlDirsNode.isArray()) {
                    pathsValid = false;
                } else {
                    for (JsonNode rawDir : sqlDirsNode) {
                        if (rawDir == null || !rawDir.isTextual()) {
                            pathsValid = false;
                            continue;
                        }
                        String resolvedDir = resolveBoundedRelativePath(baseDir, rawDir.asText());
                        if (resolvedDir == null) {
                            pathsValid = false;
                            continue;
                        }
                        for (FileInventoryItem sqlItem : sqlItems) {
                            String sqlDir = posixDirname(sqlItem.relativePath());
                            boolean matches = effectiveRecursive
                                ? (".".equals(resolvedDir) || sqlDir.equals(resolvedDir) || sqlDir.startsWith(resolvedDir + "/"))
                                : sqlDir.equals(resolvedDir);
                            if (matches) {
                                matchedSqlPaths.add(sqlItem.relativePath());
                            }
                        }
                    }
                }
            }

            boolean keysValid = keysWithin(entry, MANIFEST_MAPPING_KEYS);
            ModuleScope owner = resolveOwnerModule(baseDir, entry.get("ownerProject"), moduleByPath);
            String intent = parseOptionalEngineFamily(entry.get("engineFamily"));
            String setId = parseOptionalMigrationSetId(entry.get("migrationSetId"));
            boolean hasSelector = sqlPathsNode != null || sqlDirsNode != null;

            if (!keysValid || owner == null || intent == null || setId == null || recursive == null || !pathsValid || !hasSelector) {
                invalidExplicitSqlPaths.addAll(matchedSqlPaths);
                emitInvalidOwnershipGap(manifest, item, scope, facts, gaps);
                continue;
            }

            for (String sqlPath : matchedSqlPaths) {
                String effectiveSetId = setId.isEmpty()
                    ? deterministicMigrationSetId(owner.module(), posixDirname(sqlPath), "explicit-sql-ownership-manifest")
                    : setId;
                ownershipClaims.computeIfAbsent(sqlPath, ignored -> new ArrayList<>()).add(new OwnershipClaim(
                    sqlPath,
                    owner.modulePath(),
                    owner.module(),
                    "explicit-sql-ownership-manifest",
                    effectiveSetId,
                    intent,
                    item.relativePath()));
            }
        }
    }

    private static void emitInvalidOwnershipGap(
        ScanManifest manifest,
        FileInventoryItem item,
        ModuleScope scope,
        List<CodeFact> facts,
        AnalysisGapCollector gaps) {
        facts.add(createDbGap(
            manifest,
            item.relativePath(),
            1,
            1,
            scope,
            "invalid-sql-ownership-mapping",
            OWNERSHIP_SCHEMA_VERSION,
            "sql-ownership",
            null,
            Map.of(),
            gaps));
    }

    private static void emitSqlResourceFact(
        ScanManifest manifest,
        FileInventoryItem sqlItem,
        List<OwnershipClaim> claims,
        boolean hasInvalidExplicitIntent,
        Map<String, ModuleSettingSummary> summariesByModulePath,
        List<CodeFact> facts,
        AnalysisGapCollector gaps) {
        List<String> distinctOwners = claims.stream()
            .map(OwnershipClaim::ownerModulePath)
            .distinct()
            .sorted()
            .toList();

        if (distinctOwners.isEmpty()) {
            Map<String, String> props = new LinkedHashMap<>();
            props.put("adapter", ADAPTER_NAME);
            props.put("configuredFamily", "unknown");
            props.put("configuredFamilySource", "none");
            props.put("configuredSettingKey", "none");
            props.put("configuredSettingStatus", "none");
            props.put("dependencyHintFamily", "unknown");
            props.put("dependencyHintStatus", "not-evaluated-unowned");
            props.put("explicitIntentEngine", "unknown");
            props.put("limitations", SQL_RESOURCE_LIMITATION);
            props.put("lowerLayerDisagreement", "false");
            props.put("migrationSetId", "unowned");
            props.put("module", "unowned");
            props.put("modulePath", "");
            props.put("ownershipBasis", "unowned");
            props.put("ownershipStatus", "unowned");
            props.put("parserSwitchAllowed", "false");
            props.put("resolvedProviderBasis", hasInvalidExplicitIntent ? "invalid-explicit-intent" : "unknown");
            props.put("resolvedProviderFamily", "unknown");
            props.put("runtimeUseProven", "false");
            props.put("scope", "unowned");
            props.put("useProven", "false");

            facts.add(FactFactory.create(
                manifest,
                FactTypes.SQL_RESOURCE_DECLARED,
                RuleIds.DATABASE_SQL_RESOURCE,
                EvidenceTiers.TIER4_UNKNOWN,
                FactFactory.evidence(sqlItem.relativePath(), 1, 1, EXTRACTOR_ID, ScannerVersions.DECLARATIVE_DB_SETTINGS),
                null,
                sqlItem.relativePath(),
                "unknown",
                "unowned",
                props));
            facts.add(createDbGap(
                manifest,
                sqlItem.relativePath(),
                1,
                1,
                new ModuleScope("unowned", "", "unowned"),
                "unowned-sql-resource",
                "sql-resource",
                "sql-resource",
                "unowned",
                Map.of(),
                gaps));
            return;
        }

        if (distinctOwners.size() > 1) {
            Map<String, String> props = new LinkedHashMap<>();
            props.put("adapter", ADAPTER_NAME);
            props.put("configuredFamily", "unknown");
            props.put("configuredFamilySource", "none");
            props.put("configuredSettingKey", "none");
            props.put("configuredSettingStatus", "none");
            props.put("dependencyHintFamily", "unknown");
            props.put("dependencyHintStatus", "not-evaluated-unowned");
            props.put("explicitIntentEngine", "unknown");
            props.put("limitations", SQL_RESOURCE_LIMITATION);
            props.put("lowerLayerDisagreement", "false");
            props.put("migrationSetId", "competing");
            props.put("module", "competing");
            props.put("modulePath", "");
            props.put("ownershipBasis", "competing");
            props.put("ownershipStatus", "competing");
            props.put("parserSwitchAllowed", "false");
            props.put("resolvedProviderBasis", "conflicting-inference");
            props.put("resolvedProviderFamily", "unknown");
            props.put("runtimeUseProven", "false");
            props.put("scope", "unowned");
            props.put("useProven", "false");

            facts.add(FactFactory.create(
                manifest,
                FactTypes.SQL_RESOURCE_DECLARED,
                RuleIds.DATABASE_SQL_RESOURCE,
                EvidenceTiers.TIER4_UNKNOWN,
                FactFactory.evidence(sqlItem.relativePath(), 1, 1, EXTRACTOR_ID, ScannerVersions.DECLARATIVE_DB_SETTINGS),
                null,
                sqlItem.relativePath(),
                "unknown",
                "competing",
                props));
            facts.add(createDbGap(
                manifest,
                sqlItem.relativePath(),
                1,
                1,
                new ModuleScope("competing", "", "unowned"),
                "competing-sql-ownership",
                "sql-resource",
                "sql-ownership",
                "unowned",
                Map.of(),
                gaps));
            return;
        }

        // Single owning JVM module.
        String ownerModulePath = distinctOwners.getFirst();
        OwnershipClaim primaryClaim = selectPrimaryClaim(claims);
        ModuleSettingSummary summary = summariesByModulePath.get(ownerModulePath);
        ModuleScope ownerScope = summary != null
            ? summary.moduleScope()
            : new ModuleScope(primaryClaim.ownerModule(), ownerModulePath, "module");

        List<String> distinctIntents = claims.stream()
            .map(OwnershipClaim::explicitIntentEngine)
            .filter(engine -> !"unknown".equals(engine))
            .distinct()
            .sorted()
            .toList();
        boolean intentConflict = distinctIntents.size() > 1;
        String explicitIntentEngine = (!hasInvalidExplicitIntent && distinctIntents.size() == 1)
            ? distinctIntents.getFirst()
            : "unknown";

        String configuredFamily = summary == null ? "unknown" : summary.configuredFamily();
        String configuredFamilySource = summary == null ? "none" : summary.configuredFamilySource();
        String configuredSettingKey = summary == null ? "none" : summary.configuredSettingKey();
        String configuredSettingStatus = summary == null ? "none" : summary.configuredSettingStatus();
        String dependencyHintFamily = summary == null ? "unknown" : summary.dependencyHintFamily();
        String dependencyHintStatus = summary == null ? "none" : summary.dependencyHintStatus();
        List<String> dependencyHintPackages = summary == null ? List.of() : summary.dependencyHintPackages();
        List<String> observedConfiguredFamilies = summary == null ? List.of() : summary.observedConfiguredFamilies();
        List<String> observedDependencyFamilies = summary == null ? List.of() : summary.observedDependencyFamilies();

        String resolvedProviderFamily = "unknown";
        String resolvedProviderBasis = "unknown";
        String resolvedTier = EvidenceTiers.TIER4_UNKNOWN;
        boolean lowerLayerDisagreement = false;

        if (hasInvalidExplicitIntent) {
            // Invalid explicit sql-ownership/v1 declarations fail closed and never fall through.
            resolvedProviderFamily = "unknown";
            resolvedProviderBasis = "invalid-explicit-intent";
            resolvedTier = EvidenceTiers.TIER4_UNKNOWN;
        } else if (intentConflict) {
            resolvedProviderFamily = "unknown";
            resolvedProviderBasis = "conflicting-inference";
            resolvedTier = EvidenceTiers.TIER4_UNKNOWN;
            facts.add(createDbGap(
                manifest,
                sqlItem.relativePath(),
                1,
                1,
                ownerScope,
                "sql-resource-conflicting-provider-evidence",
                OWNERSHIP_SCHEMA_VERSION,
                "sql-ownership",
                null,
                Map.of(),
                gaps));
        } else if (!"unknown".equals(explicitIntentEngine)) {
            resolvedProviderFamily = explicitIntentEngine;
            resolvedProviderBasis = "explicit-sql-ownership-intent";
            resolvedTier = EvidenceTiers.TIER2_STRUCTURAL;
            final String chosenIntent = explicitIntentEngine;
            boolean configuredDisagrees = observedConfiguredFamilies.stream().anyMatch(f -> !chosenIntent.equals(f));
            boolean dependencyDisagrees = observedDependencyFamilies.stream().anyMatch(f -> !chosenIntent.equals(f));
            if (configuredDisagrees || dependencyDisagrees) {
                lowerLayerDisagreement = true;
                Map<String, String> extra = new LinkedHashMap<>();
                extra.put("configuredFamily", configuredFamily);
                extra.put("dependencyHintFamily", dependencyHintFamily);
                extra.put("explicitIntentEngine", explicitIntentEngine);
                if (!observedConfiguredFamilies.isEmpty()) {
                    extra.put("observedConfiguredFamilies", String.join(",", observedConfiguredFamilies));
                }
                if (!observedDependencyFamilies.isEmpty()) {
                    extra.put("observedDependencyFamilies", String.join(",", observedDependencyFamilies));
                }
                facts.add(createDbGap(
                    manifest,
                    sqlItem.relativePath(),
                    1,
                    1,
                    ownerScope,
                    "sql-attribution-intent-lower-layer-disagreement",
                    OWNERSHIP_SCHEMA_VERSION,
                    "sql-resource",
                    null,
                    extra,
                    gaps));
            }
        } else {
            boolean hasModuleConflict = (summary != null && summary.settingDependencyConflict())
                || "conflicting".equals(configuredSettingStatus)
                || "ambiguous".equals(configuredSettingStatus)
                || "dynamic".equals(configuredSettingStatus)
                || "conflicting-families".equals(dependencyHintStatus);
            if (hasModuleConflict) {
                resolvedProviderFamily = "unknown";
                resolvedProviderBasis = "conflicting-inference";
                resolvedTier = EvidenceTiers.TIER4_UNKNOWN;
            } else if (!"unknown".equals(configuredFamily)) {
                resolvedProviderFamily = configuredFamily;
                resolvedProviderBasis = "declarative-database-setting";
                resolvedTier = summary == null ? EvidenceTiers.TIER2_STRUCTURAL : summary.configuredTier();
            } else if (!"unknown".equals(dependencyHintFamily)) {
                resolvedProviderFamily = dependencyHintFamily;
                resolvedProviderBasis = "scoped-dependency-hint";
                resolvedTier = EvidenceTiers.TIER2_STRUCTURAL;
            }
        }

        Map<String, String> props = new LinkedHashMap<>();
        props.put("adapter", ADAPTER_NAME);
        props.put("configuredFamily", configuredFamily);
        props.put("configuredFamilySource", configuredFamilySource);
        props.put("configuredSettingKey", configuredSettingKey);
        props.put("configuredSettingStatus", configuredSettingStatus);
        props.put("dependencyHintFamily", dependencyHintFamily);
        props.put("dependencyHintStatus", dependencyHintStatus);
        props.put("explicitIntentEngine", explicitIntentEngine);
        props.put("limitations", SQL_RESOURCE_LIMITATION);
        props.put("lowerLayerDisagreement", lowerLayerDisagreement ? "true" : "false");
        props.put("migrationSetId", primaryClaim.migrationSetId());
        props.put("module", ownerScope.module());
        props.put("modulePath", ownerScope.modulePath());
        props.put("ownershipBasis", primaryClaim.ownershipBasis());
        props.put("ownershipStatus", "owned");
        props.put("parserSwitchAllowed", "false");
        props.put("resolvedProviderBasis", resolvedProviderBasis);
        props.put("resolvedProviderFamily", resolvedProviderFamily);
        props.put("runtimeUseProven", "false");
        props.put("scope", "module");
        props.put("useProven", "false");
        if (!dependencyHintPackages.isEmpty()) {
            props.put("dependencyHintPackages", String.join(",", dependencyHintPackages));
        }

        facts.add(FactFactory.create(
            manifest,
            FactTypes.SQL_RESOURCE_DECLARED,
            RuleIds.DATABASE_SQL_RESOURCE,
            resolvedTier,
            FactFactory.evidence(sqlItem.relativePath(), 1, 1, EXTRACTOR_ID, ScannerVersions.DECLARATIVE_DB_SETTINGS),
            ownerScope.modulePath(),
            sqlItem.relativePath(),
            resolvedProviderFamily,
            primaryClaim.migrationSetId(),
            props));
    }

    private static OwnershipClaim selectPrimaryClaim(List<OwnershipClaim> claims) {
        return claims.stream()
            .sorted(Comparator
                .comparingInt((OwnershipClaim c) -> "explicit-sql-ownership-sidecar".equals(c.ownershipBasis()) ? 0 : 1)
                .thenComparing(OwnershipClaim::sourcePath)
                .thenComparing(OwnershipClaim::migrationSetId))
            .findFirst()
            .orElseThrow();
    }

    private static CodeFact createSettingFact(ScanManifest manifest, ParsedSetting setting) {
        Map<String, String> props = new LinkedHashMap<>();
        props.put("adapter", ADAPTER_NAME);
        props.put("configurationKey", setting.configurationKey());
        props.put("limitations", SETTING_LIMITATION);
        props.put("module", setting.moduleScope().module());
        props.put("modulePath", setting.moduleScope().modulePath());
        props.put("parserSwitchAllowed", "false");
        props.put("providerFamily", setting.providerFamily());
        props.put("providerToken", setting.providerToken());
        props.put("runtimeUseProven", "false");
        props.put("scope", setting.moduleScope().scope());
        props.put("settingSource", setting.settingSource());
        props.put("useProven", "false");
        if (setting.datasourceName() != null) {
            props.put("datasourceName", setting.datasourceName());
        }

        return FactFactory.create(
            manifest,
            FactTypes.DATABASE_SETTING_DECLARED,
            RuleIds.DECLARATIVE_DB_SETTINGS,
            setting.tier(),
            FactFactory.evidence(
                setting.filePath(),
                setting.startLine(),
                setting.endLine(),
                null,
                EXTRACTOR_ID,
                ScannerVersions.DECLARATIVE_DB_SETTINGS),
            setting.moduleScope().modulePath().isEmpty() ? null : setting.moduleScope().modulePath(),
            setting.moduleScope().module(),
            setting.providerFamily(),
            setting.configurationKey(),
            props);
    }

    private static CodeFact createDbGap(
        ScanManifest manifest,
        String filePath,
        int startLine,
        int endLine,
        ModuleScope moduleScope,
        String gapKind,
        String configurationKey,
        String settingSource,
        String scopeOverride,
        Map<String, String> extra,
        AnalysisGapCollector gaps) {
        if (gaps != null) {
            gaps.add("DeclarativeDbSettingsGap:" + gapKind + ":" + filePath);
        }
        Map<String, String> props = new LinkedHashMap<>();
        props.put("adapter", ADAPTER_NAME);
        props.put("category", gapKind);
        props.put("configurationKey", configurationKey);
        props.put("coverageLabel", "reduced");
        props.put("gapKind", gapKind);
        props.put("limitations", GAP_LIMITATION);
        props.put("module", moduleScope.module());
        props.put("modulePath", moduleScope.modulePath());
        props.put("scope", scopeOverride != null ? scopeOverride : moduleScope.scope());
        props.put("settingSource", settingSource);
        if (extra != null) {
            props.putAll(extra);
        }
        return FactFactory.create(
            manifest,
            FactTypes.ANALYSIS_GAP,
            RuleIds.DECLARATIVE_DB_SETTINGS_GAP,
            EvidenceTiers.TIER4_UNKNOWN,
            FactFactory.evidence(
                filePath,
                startLine,
                endLine,
                null,
                EXTRACTOR_ID,
                ScannerVersions.DECLARATIVE_DB_SETTINGS),
            moduleScope.modulePath().isEmpty() ? null : moduleScope.modulePath(),
            null,
            configurationKey,
            null,
            props);
    }

    private static boolean isTestResourcePath(String relativePath) {
        String normalized = normalizePath(relativePath);
        String[] parts = normalized.split("/");
        for (int i = 0; i < parts.length - 1; i++) {
            String lower = parts[i].toLowerCase(Locale.ROOT);
            if ("src".equals(lower) && i + 1 < parts.length - 1) {
                String next = parts[i + 1].toLowerCase(Locale.ROOT);
                if (TEST_SOURCE_SUBDIRS.contains(next)) {
                    return true;
                }
            }
            if (i == 0 && ("test".equals(lower) || "tests".equals(lower))) {
                return true;
            }
        }
        return false;
    }

    private static boolean isProductionResourceLocation(String relativeToModule, ConfigFileKind kind) {
        String normalized = normalizePath(relativeToModule);
        String base = basename(normalized);
        if (kind == ConfigFileKind.PERSISTENCE_XML) {
            return "META-INF/persistence.xml".equals(normalized)
                || "src/main/resources/META-INF/persistence.xml".equals(normalized)
                || "resources/META-INF/persistence.xml".equals(normalized)
                || (normalized.startsWith("src/main/resources/") && normalized.endsWith("/META-INF/persistence.xml"));
        }
        if (kind == ConfigFileKind.HIBERNATE_CFG_XML) {
            return "hibernate.cfg.xml".equals(normalized)
                || "src/main/resources/hibernate.cfg.xml".equals(normalized)
                || "resources/hibernate.cfg.xml".equals(normalized)
                || "config/hibernate.cfg.xml".equals(normalized);
        }
        return normalized.equals(base)
            || normalized.equals("config/" + base)
            || normalized.equals("resources/" + base)
            || normalized.equals("src/main/resources/" + base)
            || normalized.equals("src/main/resources/config/" + base);
    }

    private static String relativeToModule(String relativePath, String moduleDir) {
        String normalized = normalizePath(relativePath);
        if (".".equals(moduleDir) || moduleDir.isEmpty()) {
            return normalized;
        }
        String prefix = moduleDir + "/";
        return normalized.startsWith(prefix) ? normalized.substring(prefix.length()) : normalized;
    }

    private static ModuleScope resolveOwnerModule(
        String baseDir,
        JsonNode rawOwnerNode,
        Map<String, ModuleScope> moduleByPath) {
        if (rawOwnerNode == null || !rawOwnerNode.isTextual()) {
            return null;
        }
        String resolved = resolveBoundedRelativePath(baseDir, rawOwnerNode.asText());
        if (resolved == null) {
            return null;
        }
        return moduleByPath.get(resolved);
    }

    private static String parseOptionalEngineFamily(JsonNode node) {
        if (node == null) {
            return "unknown";
        }
        if (!node.isTextual()) {
            return null;
        }
        String value = node.asText();
        return OWNERSHIP_INTENT_ENGINE_FAMILIES.contains(value) ? value : null;
    }

    private static String parseOptionalMigrationSetId(JsonNode node) {
        if (node == null) {
            return "";
        }
        if (!node.isTextual()) {
            return null;
        }
        String value = node.asText();
        return SAFE_MIGRATION_SET_ID.matcher(value).matches() ? value : null;
    }

    private static boolean keysWithin(JsonNode objectNode, Set<String> allowed) {
        for (Map.Entry<String, JsonNode> entry : objectNode.properties()) {
            if (!allowed.contains(entry.getKey())) {
                return false;
            }
        }
        return true;
    }

    private static String resolveBoundedRelativePath(String baseDir, String rawRelative) {
        if (rawRelative == null) {
            return null;
        }
        String trimmed = rawRelative.trim();
        if (trimmed.isEmpty()
            || trimmed.contains("\\")
            || trimmed.startsWith("/")
            || WINDOWS_DRIVE_PREFIX.matcher(trimmed).matches()
            || trimmed.contains("://")
            || trimmed.contains("@")) {
            return null;
        }
        String combined = ".".equals(baseDir) ? trimmed : baseDir + "/" + trimmed;
        String[] parts = combined.split("/");
        Deque<String> stack = new ArrayDeque<>();
        for (String part : parts) {
            if (part.isEmpty() || ".".equals(part)) {
                continue;
            }
            if ("..".equals(part)) {
                if (stack.isEmpty()) {
                    return null;
                }
                stack.removeLast();
            } else {
                stack.addLast(part);
            }
        }
        if (stack.isEmpty()) {
            return ".";
        }
        return String.join("/", stack);
    }

    private static String deterministicMigrationSetId(String ownerModule, String scopeDirectory, String basis) {
        return "migset-" + Hashes.sha256(ownerModule + "|" + scopeDirectory + "|" + basis, 16);
    }

    private static String parseErrorGapKind(ConfigFileKind kind) {
        return switch (kind) {
            case PROPERTIES -> "properties-config-parse-error";
            case YAML -> "yaml-config-parse-error";
            case PERSISTENCE_XML, HIBERNATE_CFG_XML -> "xml-config-parse-error";
        };
    }

    private static int skipLeadingSpaces(String value) {
        int idx = 0;
        while (idx < value.length() && isPropertiesSpace(value.charAt(idx))) {
            idx++;
        }
        return idx;
    }

    private static boolean isPropertiesSpace(char ch) {
        return ch == ' ' || ch == '\t' || ch == '\f';
    }

    private static boolean endsWithUnescapedBackslash(String value) {
        int count = 0;
        for (int i = value.length() - 1; i >= 0 && value.charAt(i) == '\\'; i--) {
            count++;
        }
        return (count % 2) == 1;
    }

    private static int findPropertiesSeparator(String line) {
        boolean escaped = false;
        for (int i = 0; i < line.length(); i++) {
            char ch = line.charAt(i);
            if (escaped) {
                escaped = false;
                continue;
            }
            if (ch == '\\') {
                escaped = true;
                continue;
            }
            if (ch == '=' || ch == ':' || isPropertiesSpace(ch)) {
                return i;
            }
        }
        return -1;
    }

    private static String unescapePropertiesToken(String token) {
        if (token.indexOf('\\') < 0) {
            return token;
        }
        StringBuilder out = new StringBuilder(token.length());
        for (int i = 0; i < token.length(); i++) {
            char ch = token.charAt(i);
            if (ch != '\\') {
                out.append(ch);
                continue;
            }
            if (i + 1 >= token.length()) {
                out.append('\\');
                break;
            }
            char next = token.charAt(++i);
            switch (next) {
                case 't' -> out.append('\t');
                case 'n' -> out.append('\n');
                case 'r' -> out.append('\r');
                case 'f' -> out.append('\f');
                case 'u' -> {
                    if (i + 4 >= token.length()) {
                        throw new IllegalArgumentException("Truncated unicode escape");
                    }
                    String hex = token.substring(i + 1, i + 5);
                    out.append((char) Integer.parseInt(hex, 16));
                    i += 4;
                }
                default -> out.append(next);
            }
        }
        return out.toString();
    }

    private static String stripPrefix(String qName) {
        if (qName == null) {
            return "";
        }
        int colon = qName.indexOf(':');
        return colon >= 0 ? qName.substring(colon + 1) : qName;
    }

    private static String normalizePath(String path) {
        if (path == null || path.isEmpty()) {
            return ".";
        }
        String normalized = path.replace('\\', '/');
        while (normalized.startsWith("./")) {
            normalized = normalized.substring(2);
        }
        return normalized;
    }

    private static String basename(String normalized) {
        int slash = normalized.lastIndexOf('/');
        return slash < 0 ? normalized : normalized.substring(slash + 1);
    }

    private static String posixDirname(String relativePath) {
        String normalized = normalizePath(relativePath);
        int slash = normalized.lastIndexOf('/');
        return slash < 0 ? "." : normalized.substring(0, slash);
    }

    private static String toCanonicalJson(Object value) {
        try {
            return JsonSupport.JSON.writeValueAsString(value);
        } catch (Exception exception) {
            throw new IllegalStateException("Failed to serialize canonical projection", exception);
        }
    }
}
