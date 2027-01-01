import fs from "node:fs/promises";
import path from "node:path";
import ts from "typescript";
import { CodeFact, EvidenceTiers, FactTypes, FileInventoryItem, ScanManifest } from "../facts/Models";
import { createEvidence, createFact } from "../facts/FactFactory";
import { RuleIds, ScannerVersions } from "../facts/RuleIds";
import { AnalysisGapCollector } from "../scan/AnalysisGapCollector";
import { hash } from "../util/Hash";
import { normalizePath } from "../util/Paths";

const ADAPTER_NAME = "typescript";
const EXTRACTOR_ID = "typescript-declarative-db-settings";
const OWNERSHIP_SCHEMA_VERSION = "sql-ownership/v1";
const OWNERSHIP_MANIFEST_NAME = "tracemap-sql-ownership.json";
const OWNERSHIP_SIDECAR_SUFFIX = ".sql.tracemap-sql-ownership.json";

const SETTING_LIMITATION =
  "Secret-safe static declarative database setting only; exact allowlisted non-secret tokens are retained without inspecting connection strings, URLs, credentials, hosts, or environment values. Does not execute configuration code or prove runtime provider selection.";
const SQL_RESOURCE_LIMITATION =
  "Neutral standalone SQL resource attribution only; requires explicit sql-ownership/v1 or static Drizzle out linkage, separates declarative settings from package-local runtime dependency hints, does not add dedicated SQLite/MySQL/Oracle/T-SQL DDL parsing, and never proves runtime selection or execution.";
const GAP_LIMITATION =
  "Declarative database setting or standalone SQL ownership evidence is missing, dynamic, unsupported, ambiguous, conflicting, or unparseable; unresolved settings stay unknown without inspecting or hashing secret values.";

// Closed exact allowlist for Prisma datasource.provider literals.
export const PRISMA_PROVIDER_ALLOWLIST: Readonly<Record<string, string>> = Object.freeze({
  postgresql: "postgresql",
  postgres: "postgresql",
  mysql: "mysql",
  sqlite: "sqlite",
  sqlserver: "sqlserver",
  cockroachdb: "cockroachdb",
  mongodb: "mongodb"
});

// Closed exact allowlist for Drizzle config dialect literals.
export const DRIZZLE_DIALECT_ALLOWLIST: Readonly<Record<string, string>> = Object.freeze({
  postgresql: "postgresql",
  mysql: "mysql",
  sqlite: "sqlite",
  turso: "turso",
  singlestore: "singlestore",
  gel: "gel"
});

// Closed declaration-only engine vocabulary aligned with sql-ownership/v1 (#1029).
const OWNERSHIP_INTENT_ENGINE_FAMILIES = new Set([
  "postgresql",
  "sqlserver",
  "sqlite",
  "mysql",
  "oracle",
  "unknown"
]);

// Closed package-local direct runtime npm driver allowlist (multi-engine ORMs intentionally excluded).
const NPM_PROVIDER_PACKAGES: Readonly<Record<string, string>> = Object.freeze({
  pg: "postgresql",
  postgres: "postgresql",
  "@neondatabase/serverless": "postgresql",
  "@vercel/postgres": "postgresql",
  "pg-promise": "postgresql",
  slonik: "postgresql",
  "kysely-postgres-js": "postgresql",
  mysql2: "mysql",
  mysql: "mysql",
  mariadb: "mysql",
  "@planetscale/database": "mysql",
  "better-sqlite3": "sqlite",
  sqlite3: "sqlite",
  "@libsql/client": "sqlite",
  "sql.js": "sqlite",
  mssql: "sqlserver",
  tedious: "sqlserver",
  mongodb: "mongodb",
  mongoose: "mongodb"
});

// Closed compatibility map for declarative dialects/providers that legitimately use a
// wire-compatible runtime driver family (preserving the declared token and family).
const COMPATIBLE_DRIVER_FAMILIES: Readonly<Record<string, ReadonlySet<string>>> = Object.freeze({
  turso: new Set(["sqlite"]),
  cockroachdb: new Set(["postgresql"]),
  singlestore: new Set(["mysql"])
});

function isCompatibleSettingAndDriverFamily(configuredFamily: string, driverOrIntentFamily: string): boolean {
  if (configuredFamily === driverOrIntentFamily) {
    return true;
  }
  return COMPATIBLE_DRIVER_FAMILIES[configuredFamily]?.has(driverOrIntentFamily) ?? false;
}
const SAFE_DATASOURCE_NAME = /^[A-Za-z_][A-Za-z0-9_]{0,63}$/;
const SAFE_MIGRATION_SET_ID = /^[A-Za-z0-9._-]{1,128}$/;
const SAFE_PACKAGE_NAME = /^(?:@[a-z0-9._-]+\/)?[a-z0-9._-]+$/i;

const MANIFEST_ROOT_KEYS = new Set(["schemaVersion", "mappings"]);
const MANIFEST_MAPPING_KEYS = new Set(["ownerProject", "migrationSetId", "sqlPaths", "sqlDirectories", "recursive", "engineFamily"]);
const SIDECAR_ROOT_KEYS = new Set(["schemaVersion", "ownerProject", "migrationSetId", "engineFamily"]);

interface ModuleScope {
  module: string;
  modulePath: string;
  packageName: string | null;
  scope: "package" | "repository";
}

interface ParsedSetting {
  moduleScope: ModuleScope;
  filePath: string;
  startLine: number;
  endLine: number;
  settingSource: "prisma-schema" | "drizzle-config";
  configurationKey: string;
  providerToken: string;
  providerFamily: string;
  tier: string;
  datasourceName?: string;
}

interface ModuleSettingSummary {
  moduleScope: ModuleScope;
  settings: ParsedSetting[];
  prismaDatasourceCount: number;
  hasDynamicOrInvalidGap: boolean;
  configuredFamily: string;
  configuredFamilySource: string;
  configuredSettingKey: string;
  configuredSettingStatus: "resolved" | "ambiguous" | "conflicting" | "dynamic" | "none";
  configuredTier: string;
  observedConfiguredFamilies: string[];
  dependencyHintFamily: string;
  dependencyHintStatus: "resolved" | "conflicting-families" | "none";
  dependencyHintPackages: string[];
  observedDependencyFamilies: string[];
  settingDependencyConflict: boolean;
}

interface OwnershipClaim {
  sqlPath: string;
  ownerModulePath: string;
  ownerModule: string;
  ownershipBasis: "explicit-sql-ownership-manifest" | "explicit-sql-ownership-sidecar" | "drizzle-config-out";
  migrationSetId: string;
  explicitIntentEngine: string;
  sourcePath: string;
}

interface DrizzleOutLink {
  moduleScope: ModuleScope;
  outDirectory: string;
  configPath: string;
}

export async function extractDeclarativeDatabaseSettingsFacts(
  manifest: ScanManifest,
  repoPath: string,
  inventory: readonly FileInventoryItem[],
  existingFacts: readonly CodeFact[],
  gapCollector?: AnalysisGapCollector
): Promise<CodeFact[]> {
  const prismaItems = inventory.filter((item) => item.kind === "prisma-schema");
  const drizzleItems = inventory.filter((item) => item.kind === "drizzle-config");
  const sqlItems = inventory.filter((item) => item.kind === "sql-migration");
  const ownershipItems = inventory.filter((item) => isOwnershipFile(item.relativePath));

  if (prismaItems.length === 0 && drizzleItems.length === 0 && sqlItems.length === 0 && ownershipItems.length === 0) {
    return [];
  }

  const facts: CodeFact[] = [];
  const packageJsonByPath = indexPackageJsonPaths(inventory, existingFacts);
  const dependencyHintsByModulePath = collectScopedRuntimeDependencyHints(manifest, existingFacts, packageJsonByPath, facts, gapCollector);

  const moduleStates = new Map<string, {
    moduleScope: ModuleScope;
    settings: ParsedSetting[];
    prismaDatasourceCount: number;
    hasDynamicOrInvalidGap: boolean;
  }>();

  const ensureModuleState = (scope: ModuleScope) => {
    const key = scope.modulePath || scope.module;
    let state = moduleStates.get(key);
    if (!state) {
      state = {
        moduleScope: scope,
        settings: [],
        prismaDatasourceCount: 0,
        hasDynamicOrInvalidGap: false
      };
      moduleStates.set(key, state);
    }
    return state;
  };

  const packageBoundaryCache = new Map<string, boolean>();
  for (const item of prismaItems) {
    const scope = await resolveModuleScope(repoPath, item.relativePath, packageJsonByPath, packageBoundaryCache);
    const state = ensureModuleState(scope);
    await parsePrismaSchema(manifest, item, scope, state, facts, gapCollector);
  }

  const drizzleOutLinks: DrizzleOutLink[] = [];
  for (const item of drizzleItems) {
    const scope = await resolveModuleScope(repoPath, item.relativePath, packageJsonByPath, packageBoundaryCache);
    const state = ensureModuleState(scope);
    await parseDrizzleConfig(manifest, item, scope, state, drizzleOutLinks, facts, gapCollector);
  }

  // Reconcile per-module declarative settings & package-local runtime dependencies.
  const summariesByModulePath = new Map<string, ModuleSettingSummary>();
  for (const [key, state] of [...moduleStates.entries()].sort(([a], [b]) => a.localeCompare(b))) {
    const depHint = dependencyHintsByModulePath.get(state.moduleScope.modulePath) ?? {
      family: "unknown",
      status: "none" as const,
      packages: [] as string[],
      observedFamilies: [] as string[]
    };
    const summary = reconcileModule(manifest, state, depHint, facts, gapCollector);
    summariesByModulePath.set(key, summary);
  }

  // Also ensure packages referenced by ownership or dependencies have a summary entry.
  for (const [pkgPath, pkgScope] of packageJsonByPath.entries()) {
    if (!summariesByModulePath.has(pkgPath)) {
      const depHint = dependencyHintsByModulePath.get(pkgPath) ?? {
        family: "unknown",
        status: "none" as const,
        packages: [] as string[],
        observedFamilies: [] as string[]
      };
      summariesByModulePath.set(pkgPath, {
        moduleScope: pkgScope,
        settings: [],
        prismaDatasourceCount: 0,
        hasDynamicOrInvalidGap: false,
        configuredFamily: "unknown",
        configuredFamilySource: "none",
        configuredSettingKey: "none",
        configuredSettingStatus: "none",
        configuredTier: EvidenceTiers.Tier4Unknown,
        observedConfiguredFamilies: [],
        dependencyHintFamily: depHint.family,
        dependencyHintStatus: depHint.status,
        dependencyHintPackages: depHint.packages,
        observedDependencyFamilies: depHint.observedFamilies,
        settingDependencyConflict: false
      });
    }
  }

  // Collect explicit SQL ownership links (sql-ownership/v1 manifests & sidecars + static Drizzle `out` paths).
  const sqlPathsSet = new Set(sqlItems.map((item) => item.relativePath));
  const ownershipClaims = new Map<string, OwnershipClaim[]>();
  const invalidExplicitSqlPaths = new Set<string>();
  const addClaim = (claim: OwnershipClaim) => {
    const existing = ownershipClaims.get(claim.sqlPath) ?? [];
    existing.push(claim);
    ownershipClaims.set(claim.sqlPath, existing);
  };
  const markInvalidExplicit = (sqlPath: string) => {
    invalidExplicitSqlPaths.add(sqlPath);
  };

  for (const item of ownershipItems) {
    await parseOwnershipFile(manifest, repoPath, item, packageJsonByPath, packageBoundaryCache, sqlItems, sqlPathsSet, addClaim, markInvalidExplicit, facts, gapCollector);
  }

  for (const link of drizzleOutLinks) {
    if (!link.moduleScope.modulePath) {
      continue;
    }
    const prefix = link.outDirectory === "." ? "" : `${link.outDirectory}/`;
    for (const sqlItem of sqlItems) {
      const inOutDirectory = prefix ? sqlItem.relativePath.startsWith(prefix) : true;
      if (!inOutDirectory) {
        continue;
      }
      // Keep recursive out-directory matching strictly within the owning package boundary,
      // including when a nested sub-package's package.json was excluded from file inventory.
      const sqlScope = await resolveModuleScope(repoPath, sqlItem.relativePath, packageJsonByPath, packageBoundaryCache);
      if (sqlScope.modulePath !== link.moduleScope.modulePath) {
        continue;
      }
      addClaim({
        sqlPath: sqlItem.relativePath,
        ownerModulePath: link.moduleScope.modulePath,
        ownerModule: link.moduleScope.module,
        ownershipBasis: "drizzle-config-out",
        migrationSetId: deterministicMigrationSetId(link.moduleScope.module, link.outDirectory, "drizzle-config-out"),
        explicitIntentEngine: "unknown",
        sourcePath: link.configPath
      });
    }
  }

  // Emit neutral standalone SQL resource attribution facts for every inventoried `.sql` file.
  for (const sqlItem of sqlItems) {
    emitSqlResourceFact(
      manifest,
      sqlItem,
      ownershipClaims.get(sqlItem.relativePath) ?? [],
      invalidExplicitSqlPaths.has(sqlItem.relativePath),
      summariesByModulePath,
      facts,
      gapCollector
    );
  }

  return facts;
}

function indexPackageJsonPaths(
  inventory: readonly FileInventoryItem[],
  existingFacts: readonly CodeFact[]
): Map<string, ModuleScope> {
  const packageNameByFile = new Map<string, string>();
  for (const fact of existingFacts) {
    if (fact.factType === FactTypes.ProjectDeclared
      && fact.ruleId === RuleIds.TypeScriptPackage
      && fact.properties.manifestKind === "package.json") {
      const candidate = fact.properties.packageName ?? fact.targetSymbol ?? "";
      if (candidate && SAFE_PACKAGE_NAME.test(candidate)) {
        packageNameByFile.set(fact.evidence.filePath, candidate);
      }
    }
  }

  const result = new Map<string, ModuleScope>();
  for (const item of inventory.filter((file) => file.kind === "package-json")) {
    const dir = posixDirname(item.relativePath);
    result.set(item.relativePath, {
      module: dir,
      modulePath: item.relativePath,
      packageName: packageNameByFile.get(item.relativePath) ?? null,
      scope: "package"
    });
  }
  return result;
}

async function resolveModuleScope(
  repoPath: string,
  relativePath: string,
  packageJsonByPath: ReadonlyMap<string, ModuleScope>,
  packageBoundaryCache: Map<string, boolean>
): Promise<ModuleScope> {
  const resolvedRoot = path.resolve(repoPath);
  let current = posixDirname(relativePath);
  while (true) {
    const candidate = current === "." ? "package.json" : `${current}/package.json`;
    const found = packageJsonByPath.get(candidate);
    if (found) {
      return found;
    }
    // If an uninventoried (e.g., excluded) package.json exists at this directory boundary,
    // fail closed rather than climbing past it to attribute this file to an ancestor package.
    if (await uninventoriedPackageJsonExists(resolvedRoot, candidate, packageBoundaryCache)) {
      return {
        module: current,
        modulePath: "",
        packageName: null,
        scope: "repository"
      };
    }
    if (current === ".") {
      break;
    }
    current = posixDirname(current);
  }
  return {
    module: ".",
    modulePath: "",
    packageName: null,
    scope: "repository"
  };
}

async function uninventoriedPackageJsonExists(
  resolvedRoot: string,
  candidateRelativePath: string,
  cache: Map<string, boolean>
): Promise<boolean> {
  const cached = cache.get(candidateRelativePath);
  if (cached !== undefined) {
    return cached;
  }
  const fullPath = path.resolve(resolvedRoot, candidateRelativePath);
  if (!fullPath.startsWith(resolvedRoot + path.sep) && fullPath !== resolvedRoot) {
    cache.set(candidateRelativePath, false);
    return false;
  }
  const exists = await fs.stat(fullPath).then((stat) => stat.isFile()).catch(() => false);
  cache.set(candidateRelativePath, exists);
  return exists;
}

function collectScopedRuntimeDependencyHints(
  manifest: ScanManifest,
  existingFacts: readonly CodeFact[],
  packageJsonByPath: ReadonlyMap<string, ModuleScope>,
  facts: CodeFact[],
  gapCollector?: AnalysisGapCollector
): Map<string, { family: string; status: "resolved" | "conflicting-families" | "none"; packages: string[]; observedFamilies: string[] }> {
  const driversByPkgJson = new Map<string, Map<string, Set<string>>>();

  for (const fact of existingFacts) {
    if (fact.factType !== FactTypes.PackageReferenced || fact.ruleId !== RuleIds.TypeScriptPackage) {
      continue;
    }
    // Strictly isolate direct runtime `dependencies` from `package.json` manifests ONLY.
    if (fact.properties.sourceKind !== "manifest"
      || fact.properties.dependencyScope !== "runtime"
      || fact.properties.dependencyGroup !== "dependencies") {
      continue;
    }
    const pkgName = (fact.properties.packageName ?? fact.targetSymbol ?? "").trim();
    if (!Object.prototype.hasOwnProperty.call(NPM_PROVIDER_PACKAGES, pkgName)) {
      continue;
    }
    const family = NPM_PROVIDER_PACKAGES[pkgName];
    const pkgPath = fact.evidence.filePath;
    let byFamily = driversByPkgJson.get(pkgPath);
    if (!byFamily) {
      byFamily = new Map<string, Set<string>>();
      driversByPkgJson.set(pkgPath, byFamily);
    }
    let names = byFamily.get(family);
    if (!names) {
      names = new Set<string>();
      byFamily.set(family, names);
    }
    names.add(pkgName);
  }

  const result = new Map<string, { family: string; status: "resolved" | "conflicting-families" | "none"; packages: string[]; observedFamilies: string[] }>();
  for (const [pkgPath, byFamily] of [...driversByPkgJson.entries()].sort(([a], [b]) => a.localeCompare(b))) {
    const families = [...byFamily.keys()].sort();
    const allPackages = [...byFamily.values()].flatMap((set) => [...set]).sort();
    if (families.length > 1) {
      const scope = packageJsonByPath.get(pkgPath) ?? {
        module: posixDirname(pkgPath),
        modulePath: pkgPath,
        packageName: null,
        scope: "package" as const
      };
      facts.push(createDbGap(manifest, {
        filePath: pkgPath,
        startLine: 1,
        endLine: 1,
        moduleScope: scope,
        gapKind: "conflicting-database-dependencies",
        configurationKey: "package.dependencies",
        settingSource: "package-json",
        extra: {
          conflictingFamilies: families.join(","),
          dependencyHintPackages: allPackages.join(",")
        }
      }, gapCollector, "Package declares conflicting runtime database driver families."));
      result.set(pkgPath, { family: "unknown", status: "conflicting-families", packages: allPackages, observedFamilies: families });
    } else if (families.length === 1) {
      result.set(pkgPath, { family: families[0], status: "resolved", packages: allPackages, observedFamilies: families });
    }
  }
  return result;
}

async function parsePrismaSchema(
  manifest: ScanManifest,
  item: FileInventoryItem,
  scope: ModuleScope,
  state: { settings: ParsedSetting[]; prismaDatasourceCount: number; hasDynamicOrInvalidGap: boolean },
  facts: CodeFact[],
  gapCollector?: AnalysisGapCollector
): Promise<void> {
  if (item.skipped) {
    state.hasDynamicOrInvalidGap = true;
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: scope,
      gapKind: "declarative-db-setting-size-limit",
      configurationKey: "datasource.provider",
      settingSource: "prisma-schema"
    }, gapCollector, "Prisma schema exceeded max byte-size limit; declarative database settings unavailable."));
    return;
  }

  let text: string;
  try {
    text = await fs.readFile(item.absolutePath, "utf8");
  } catch {
    state.hasDynamicOrInvalidGap = true;
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: scope,
      gapKind: "prisma-schema-parse-error",
      configurationKey: "datasource.provider",
      settingSource: "prisma-schema"
    }, gapCollector, "Prisma schema could not be read for declarative database settings."));
    return;
  }

  const stripped = stripPrismaCommentsPreservingLines(text);
  const blocks = scanPrismaDatasourceBlocks(stripped);
  if (blocks.parseErrorLine !== null) {
    state.hasDynamicOrInvalidGap = true;
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: blocks.parseErrorLine,
      endLine: blocks.parseErrorLine,
      moduleScope: scope,
      gapKind: "prisma-schema-parse-error",
      configurationKey: "datasource.provider",
      settingSource: "prisma-schema"
    }, gapCollector, "Prisma schema datasource block could not be parsed cleanly."));
  }

  for (const block of blocks.blocks) {
    state.prismaDatasourceCount += 1;
    const safeName = SAFE_DATASOURCE_NAME.test(block.rawName) ? block.rawName : "invalid";
    const configKey = `datasource.${safeName}.provider`;
    const providerLines: Array<{ line: number; rhs: string }> = [];

    for (const entry of block.lines) {
      const trimmed = entry.text.trim();
      if (!trimmed) {
        continue;
      }
      const eqIndex = trimmed.indexOf("=");
      if (eqIndex <= 0) {
        continue;
      }
      const lhs = trimmed.slice(0, eqIndex).trim();
      // Inspect ONLY `provider`. Completely ignore `url`, `directUrl`, `shadowDatabaseUrl`, etc.
      if (lhs !== "provider") {
        continue;
      }
      providerLines.push({ line: entry.line, rhs: trimmed.slice(eqIndex + 1).trim() });
    }

    if (providerLines.length === 0) {
      state.hasDynamicOrInvalidGap = true;
      facts.push(createDbGap(manifest, {
        filePath: item.relativePath,
        startLine: block.startLine,
        endLine: block.endLine,
        moduleScope: scope,
        gapKind: "missing-database-provider",
        configurationKey: configKey,
        settingSource: "prisma-schema"
      }, gapCollector, "Prisma datasource block did not declare a provider property."));
      continue;
    }

    if (providerLines.length > 1) {
      state.hasDynamicOrInvalidGap = true;
      facts.push(createDbGap(manifest, {
        filePath: item.relativePath,
        startLine: providerLines[1].line,
        endLine: providerLines[1].line,
        moduleScope: scope,
        gapKind: "duplicate-database-setting",
        configurationKey: configKey,
        settingSource: "prisma-schema"
      }, gapCollector, "Prisma datasource block declared duplicate provider properties."));
      continue;
    }

    const providerEntry = providerLines[0];
    const literalMatch = /^"([^"\r\n\\]*(?:\\.[^"\r\n\\]*)*)"$/.exec(providerEntry.rhs);
    if (!literalMatch) {
      state.hasDynamicOrInvalidGap = true;
      facts.push(createDbGap(manifest, {
        filePath: item.relativePath,
        startLine: providerEntry.line,
        endLine: providerEntry.line,
        moduleScope: scope,
        gapKind: "dynamic-database-setting",
        configurationKey: configKey,
        settingSource: "prisma-schema"
      }, gapCollector, "Prisma datasource provider uses a non-literal or dynamic expression."));
      continue;
    }

    const rawToken = literalMatch[1];
    if (!Object.prototype.hasOwnProperty.call(PRISMA_PROVIDER_ALLOWLIST, rawToken)) {
      state.hasDynamicOrInvalidGap = true;
      // NEVER echo, log, or hash rawToken: misconfigured schemas may contain secret URLs here.
      facts.push(createDbGap(manifest, {
        filePath: item.relativePath,
        startLine: providerEntry.line,
        endLine: providerEntry.line,
        moduleScope: scope,
        gapKind: "unsupported-database-provider-token",
        configurationKey: configKey,
        settingSource: "prisma-schema"
      }, gapCollector, "Prisma datasource provider token is outside the closed secret-safe allowlist."));
      continue;
    }

    const providerFamily = PRISMA_PROVIDER_ALLOWLIST[rawToken];
    const setting: ParsedSetting = {
      moduleScope: scope,
      filePath: item.relativePath,
      startLine: providerEntry.line,
      endLine: providerEntry.line,
      settingSource: "prisma-schema",
      configurationKey: configKey,
      providerToken: rawToken,
      providerFamily,
      tier: EvidenceTiers.Tier2Structural,
      datasourceName: safeName
    };
    state.settings.push(setting);
    facts.push(createSettingFact(manifest, setting));
  }
}

function stripPrismaCommentsPreservingLines(text: string): string {
  let out = "";
  let inString = false;
  let escaped = false;
  for (let i = 0; i < text.length; i += 1) {
    const ch = text[i];
    const next = text[i + 1];
    if (inString) {
      out += ch;
      if (ch === "\\" && !escaped) {
        escaped = true;
      } else {
        if (ch === "\"" && !escaped) {
          inString = false;
        }
        escaped = false;
      }
      continue;
    }
    if (ch === "\"") {
      inString = true;
      out += ch;
      continue;
    }
    if (ch === "/" && next === "/") {
      i += 2;
      while (i < text.length && text[i] !== "\n" && text[i] !== "\r") {
        i += 1;
      }
      if (i < text.length) {
        out += text[i];
      }
      continue;
    }
    if (ch === "/" && next === "*") {
      i += 2;
      while (i < text.length && !(text[i] === "*" && text[i + 1] === "/")) {
        out += text[i] === "\n" ? "\n" : " ";
        i += 1;
      }
      i += 1;
      continue;
    }
    out += ch;
  }
  return out;
}

interface PrismaDatasourceBlock {
  rawName: string;
  startLine: number;
  endLine: number;
  lines: Array<{ line: number; text: string }>;
}

function scanPrismaDatasourceBlocks(stripped: string): {
  blocks: PrismaDatasourceBlock[];
  parseErrorLine: number | null;
} {
  const blocks: PrismaDatasourceBlock[] = [];
  let parseErrorLine: number | null = null;
  const rawLines = stripped.split(/\r?\n/);

  let depth = 0;
  let activeBlock: { rawName: string; startLine: number; startDepth: number; lines: Array<{ line: number; text: string }> } | null = null;

  for (let idx = 0; idx < rawLines.length; idx += 1) {
    const lineNum = idx + 1;
    const lineText = rawLines[idx];

    if (depth === 0 && !activeBlock) {
      const headerMatch = /^\s*datasource\s+([^\s{]+)\s*(\{?)(.*)$/.exec(lineText);
      if (headerMatch) {
        const rawName = headerMatch[1];
        const openBrace = headerMatch[2];
        const remainder = headerMatch[3];
        if (openBrace !== "{") {
          parseErrorLine ??= lineNum;
          continue;
        }
        depth = 1;
        activeBlock = { rawName, startLine: lineNum, startDepth: 1, lines: [] };
        const delta = braceDeltaOutsideStrings(remainder);
        const strippedBody = remainder.replace(/\}[^}]*$/, "");
        if (strippedBody.trim().length > 0 && depth + delta <= 0) {
          activeBlock.lines.push({ line: lineNum, text: strippedBody });
        } else if (remainder.trim().length > 0 && depth + delta > 0) {
          activeBlock.lines.push({ line: lineNum, text: remainder });
        }
        depth += delta;
        if (depth <= 0) {
          blocks.push({
            rawName: activeBlock.rawName,
            startLine: activeBlock.startLine,
            endLine: lineNum,
            lines: activeBlock.lines
          });
          activeBlock = null;
          depth = 0;
        }
        continue;
      }
      depth = Math.max(0, depth + braceDeltaOutsideStrings(lineText));
      continue;
    }

    const delta = braceDeltaOutsideStrings(lineText);
    const nextDepth = depth + delta;
    if (activeBlock) {
      if (nextDepth <= 0) {
        const beforeClose = lineText.replace(/\}[^}]*$/, "");
        if (beforeClose.trim().length > 0) {
          activeBlock.lines.push({ line: lineNum, text: beforeClose });
        }
        blocks.push({
          rawName: activeBlock.rawName,
          startLine: activeBlock.startLine,
          endLine: lineNum,
          lines: activeBlock.lines
        });
        activeBlock = null;
        depth = 0;
      } else {
        activeBlock.lines.push({ line: lineNum, text: lineText });
        depth = nextDepth;
      }
    } else {
      depth = Math.max(0, nextDepth);
    }
  }

  if (activeBlock) {
    parseErrorLine ??= activeBlock.startLine;
  }

  return { blocks, parseErrorLine };
}

function braceDeltaOutsideStrings(line: string): number {
  let delta = 0;
  let inString = false;
  let escaped = false;
  for (let i = 0; i < line.length; i += 1) {
    const ch = line[i];
    if (inString) {
      if (ch === "\\" && !escaped) {
        escaped = true;
      } else {
        if (ch === "\"" && !escaped) {
          inString = false;
        }
        escaped = false;
      }
      continue;
    }
    if (ch === "\"") {
      inString = true;
    } else if (ch === "{") {
      delta += 1;
    } else if (ch === "}") {
      delta -= 1;
    }
  }
  return delta;
}

async function parseDrizzleConfig(
  manifest: ScanManifest,
  item: FileInventoryItem,
  scope: ModuleScope,
  state: { settings: ParsedSetting[]; prismaDatasourceCount: number; hasDynamicOrInvalidGap: boolean },
  drizzleOutLinks: DrizzleOutLink[],
  facts: CodeFact[],
  gapCollector?: AnalysisGapCollector
): Promise<void> {
  if (item.skipped) {
    state.hasDynamicOrInvalidGap = true;
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: scope,
      gapKind: "declarative-db-setting-size-limit",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config exceeded max byte-size limit; declarative database settings unavailable."));
    return;
  }

  let text: string;
  try {
    text = await fs.readFile(item.absolutePath, "utf8");
  } catch {
    state.hasDynamicOrInvalidGap = true;
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: scope,
      gapKind: "drizzle-config-parse-error",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config could not be read for static AST inspection."));
    return;
  }

  // Strictly static AST parsing ONLY — never execute, import, require, or eval config files.
  const scriptKind = item.relativePath.endsWith(".ts") ? ts.ScriptKind.TS : ts.ScriptKind.JS;
  const sourceFile = ts.createSourceFile(item.absolutePath, text, ts.ScriptTarget.Latest, true, scriptKind);
  const parseDiagnostics = (sourceFile as ts.SourceFile & { parseDiagnostics?: readonly ts.DiagnosticWithLocation[] }).parseDiagnostics ?? [];
  const hasParseError = parseDiagnostics.length > 0;
  if (hasParseError) {
    state.hasDynamicOrInvalidGap = true;
    const firstDiag = parseDiagnostics[0];
    const line = firstDiag && typeof firstDiag.start === "number"
      ? sourceFile.getLineAndCharacterOfPosition(firstDiag.start).line + 1
      : 1;
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: line,
      endLine: line,
      moduleScope: scope,
      gapKind: "drizzle-config-parse-error",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config contained syntax parse diagnostics."));
  }

  const drizzleBindings = collectDrizzleDefineConfigBindings(sourceFile);
  const topLevelConsts = collectSafeTopLevelConstInitializers(sourceFile);
  const exportResolution = findDrizzleExportExpression(sourceFile);
  if (exportResolution.kind === "missing") {
    state.hasDynamicOrInvalidGap = true;
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: scope,
      gapKind: "missing-database-provider",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config did not expose a static default or module.exports configuration."));
    return;
  }

  if (exportResolution.kind === "dynamic") {
    state.hasDynamicOrInvalidGap = true;
    const line = lineOfNode(sourceFile, exportResolution.node);
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: line,
      endLine: line,
      moduleScope: scope,
      gapKind: "dynamic-database-setting",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config export is conditionally assigned, reassigned, or mutated after export."));
    return;
  }

  const resolvedConfig = resolveStaticConfigObject(
    exportResolution.expression,
    topLevelConsts,
    drizzleBindings,
    new Set<string>()
  );
  if (resolvedConfig.kind === "executable") {
    state.hasDynamicOrInvalidGap = true;
    const line = lineOfNode(sourceFile, resolvedConfig.node);
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: line,
      endLine: line,
      moduleScope: scope,
      gapKind: "executable-database-config",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config uses an executable function or unverified call expression; TraceMap never executes configs."));
    return;
  }

  if (resolvedConfig.kind !== "object") {
    state.hasDynamicOrInvalidGap = true;
    const line = lineOfNode(sourceFile, resolvedConfig.node);
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: line,
      endLine: line,
      moduleScope: scope,
      gapKind: "dynamic-database-setting",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config export could not be resolved statically to an unmutated literal configuration object."));
    return;
  }

  const configObject = resolvedConfig.object;
  let hasSpreadOrComputed = false;
  let hasDynamicDialectOrOutMember = false;
  const dialectProps: ts.ObjectLiteralElementLike[] = [];
  const outProps: ts.ObjectLiteralElementLike[] = [];

  for (const prop of configObject.properties) {
    if (ts.isSpreadAssignment(prop)) {
      hasSpreadOrComputed = true;
      continue;
    }
    if ((ts.isPropertyAssignment(prop) || ts.isMethodDeclaration(prop) || ts.isAccessor(prop)) && ts.isComputedPropertyName(prop.name)) {
      hasSpreadOrComputed = true;
      continue;
    }
    if (ts.isAccessor(prop) || ts.isMethodDeclaration(prop)) {
      const memberName = ts.isIdentifier(prop.name) || ts.isStringLiteralLike(prop.name) ? prop.name.text : null;
      if (memberName === "dialect" || memberName === "out") {
        hasDynamicDialectOrOutMember = true;
      }
      continue;
    }
    const name = staticPropertyName(prop);
    // Explicitly ignore `dbCredentials` and every other secret-bearing property!
    if (name === "dialect") {
      dialectProps.push(prop);
    } else if (name === "out") {
      outProps.push(prop);
    }
  }

  if (hasSpreadOrComputed || hasDynamicDialectOrOutMember) {
    // Fail closed for BOTH dialect extraction and output linkage whenever spreads,
    // computed keys, or getters/methods could override configuration properties.
    state.hasDynamicOrInvalidGap = true;
    const line = lineOfNode(sourceFile, configObject);
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: line,
      endLine: line,
      moduleScope: scope,
      gapKind: "dynamic-database-setting",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config uses spread, computed, or accessor properties that can dynamically override dialect or output paths."));
    return;
  }

  if (dialectProps.length === 0) {
    state.hasDynamicOrInvalidGap = true;
    const line = lineOfNode(sourceFile, configObject);
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: line,
      endLine: line,
      moduleScope: scope,
      gapKind: "missing-database-provider",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config object did not declare a literal dialect property."));
  } else if (dialectProps.length > 1) {
    state.hasDynamicOrInvalidGap = true;
    const line = lineOfNode(sourceFile, dialectProps[1]);
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: line,
      endLine: line,
      moduleScope: scope,
      gapKind: "duplicate-database-setting",
      configurationKey: "drizzle.dialect",
      settingSource: "drizzle-config"
    }, gapCollector, "Drizzle config object declared duplicate dialect properties."));
  } else {
    const dialectProp = dialectProps[0];
    const startLine = lineOfNode(sourceFile, dialectProp);
    const endLine = endLineOfNode(sourceFile, dialectProp);
    const dialectLiteral = extractStaticStringPropertyValue(dialectProp, topLevelConsts);
    if (dialectLiteral === null) {
      state.hasDynamicOrInvalidGap = true;
      facts.push(createDbGap(manifest, {
        filePath: item.relativePath,
        startLine,
        endLine,
        moduleScope: scope,
        gapKind: "dynamic-database-setting",
        configurationKey: "drizzle.dialect",
        settingSource: "drizzle-config"
      }, gapCollector, "Drizzle config dialect uses a non-literal or dynamic expression."));
    } else if (!Object.prototype.hasOwnProperty.call(DRIZZLE_DIALECT_ALLOWLIST, dialectLiteral)) {
      state.hasDynamicOrInvalidGap = true;
      // NEVER echo, log, or hash dialectLiteral.
      facts.push(createDbGap(manifest, {
        filePath: item.relativePath,
        startLine,
        endLine,
        moduleScope: scope,
        gapKind: "unsupported-database-provider-token",
        configurationKey: "drizzle.dialect",
        settingSource: "drizzle-config"
      }, gapCollector, "Drizzle config dialect token is outside the closed secret-safe allowlist."));
    } else {
      const setting: ParsedSetting = {
        moduleScope: scope,
        filePath: item.relativePath,
        startLine,
        endLine,
        settingSource: "drizzle-config",
        configurationKey: "drizzle.dialect",
        providerToken: dialectLiteral,
        providerFamily: DRIZZLE_DIALECT_ALLOWLIST[dialectLiteral],
        tier: hasParseError ? EvidenceTiers.Tier3SyntaxOrTextual : EvidenceTiers.Tier2Structural
      };
      state.settings.push(setting);
      facts.push(createSettingFact(manifest, setting));
    }
  }

  // Optional static literal `out` directory link (bounded strictly within owning module directory).
  if (outProps.length === 1 && !hasParseError) {
    const outLiteral = extractStaticStringPropertyValue(outProps[0], topLevelConsts);
    if (outLiteral !== null) {
      const resolvedOut = resolveBoundedRelativePath(posixDirname(item.relativePath), outLiteral);
      if (resolvedOut !== null && isWithinModule(resolvedOut, scope.module)) {
        drizzleOutLinks.push({
          moduleScope: scope,
          outDirectory: resolvedOut,
          configPath: item.relativePath
        });
      }
    }
  }
}

interface DrizzleDefineConfigBindings {
  directNames: Set<string>;
  namespaceNames: Set<string>;
}

interface SafeTopLevelConsts {
  unmutatedObjectConsts: Map<string, ts.Expression>;
  stringLiteralConsts: Map<string, string>;
}

function collectDrizzleDefineConfigBindings(sourceFile: ts.SourceFile): DrizzleDefineConfigBindings {
  const directNames = new Set<string>();
  const namespaceNames = new Set<string>();
  const localDeclaredNames = new Map<string, number>();

  const recordDeclared = (name: string) => {
    localDeclaredNames.set(name, (localDeclaredNames.get(name) ?? 0) + 1);
  };

  for (const statement of sourceFile.statements) {
    if (ts.isImportDeclaration(statement)) {
      if (statement.importClause?.isTypeOnly) {
        continue;
      }
      const isDrizzleKit = ts.isStringLiteral(statement.moduleSpecifier) && statement.moduleSpecifier.text === "drizzle-kit";
      const clause = statement.importClause;
      if (clause?.name) {
        recordDeclared(clause.name.text);
      }
      const bindings = clause?.namedBindings;
      if (bindings && ts.isNamedImports(bindings)) {
        for (const element of bindings.elements) {
          if (element.isTypeOnly) {
            continue;
          }
          recordDeclared(element.name.text);
          const importedName = element.propertyName ? element.propertyName.text : element.name.text;
          if (isDrizzleKit && importedName === "defineConfig") {
            directNames.add(element.name.text);
          }
        }
      } else if (bindings && ts.isNamespaceImport(bindings)) {
        recordDeclared(bindings.name.text);
        if (isDrizzleKit) {
          namespaceNames.add(bindings.name.text);
        }
      }
      continue;
    }

    if (ts.isFunctionDeclaration(statement) || ts.isClassDeclaration(statement)) {
      if (statement.name) {
        recordDeclared(statement.name.text);
      }
      continue;
    }

    if (ts.isVariableStatement(statement)) {
      const isConst = (statement.declarationList.flags & ts.NodeFlags.Const) !== 0;
      for (const declaration of statement.declarationList.declarations) {
        const isRequireDrizzleKit = Boolean(
          isConst
          && declaration.initializer
          && isStaticRequireCall(declaration.initializer, "drizzle-kit")
        );
        if (ts.isIdentifier(declaration.name)) {
          recordDeclared(declaration.name.text);
          if (isRequireDrizzleKit) {
            namespaceNames.add(declaration.name.text);
          }
        } else if (ts.isObjectBindingPattern(declaration.name)) {
          for (const element of declaration.name.elements) {
            if (ts.isIdentifier(element.name)) {
              recordDeclared(element.name.text);
              const propName = element.propertyName
                ? (ts.isIdentifier(element.propertyName) || ts.isStringLiteralLike(element.propertyName) ? element.propertyName.text : null)
                : element.name.text;
              if (isRequireDrizzleKit && !element.dotDotDotToken && !element.initializer && propName === "defineConfig") {
                directNames.add(element.name.text);
              }
            }
          }
        }
      }
    }
  }

  // Drop any binding that is shadowed, redeclared, or reassigned anywhere in the file.
  const reassignedNames = collectReassignedIdentifiers(sourceFile);
  for (const name of [...directNames]) {
    if ((localDeclaredNames.get(name) ?? 0) !== 1 || reassignedNames.has(name)) {
      directNames.delete(name);
    }
  }
  for (const name of [...namespaceNames]) {
    if ((localDeclaredNames.get(name) ?? 0) !== 1 || reassignedNames.has(name)) {
      namespaceNames.delete(name);
    }
  }

  return { directNames, namespaceNames };
}

function isStaticRequireCall(expression: ts.Expression, expectedModule: string): boolean {
  const unwrapped = unwrapStaticWrappers(expression);
  return ts.isCallExpression(unwrapped)
    && ts.isIdentifier(unwrapped.expression)
    && unwrapped.expression.text === "require"
    && unwrapped.arguments.length === 1
    && ts.isStringLiteralLike(unwrapped.arguments[0])
    && unwrapped.arguments[0].text === expectedModule;
}

function collectSafeTopLevelConstInitializers(sourceFile: ts.SourceFile): SafeTopLevelConsts {
  const rawConsts = new Map<string, { declaration: ts.VariableDeclaration; initializer: ts.Expression } | null>();
  const nonConstOrOtherDecls = new Set<string>();

  for (const statement of sourceFile.statements) {
    if (ts.isFunctionDeclaration(statement) || ts.isClassDeclaration(statement)) {
      if (statement.name) {
        nonConstOrOtherDecls.add(statement.name.text);
      }
      continue;
    }
    if (!ts.isVariableStatement(statement)) {
      continue;
    }
    const isConst = (statement.declarationList.flags & ts.NodeFlags.Const) !== 0;
    for (const declaration of statement.declarationList.declarations) {
      if (!ts.isIdentifier(declaration.name)) {
        continue;
      }
      const name = declaration.name.text;
      if (!isConst || !declaration.initializer || rawConsts.has(name) || nonConstOrOtherDecls.has(name)) {
        rawConsts.set(name, null);
      } else {
        rawConsts.set(name, { declaration, initializer: declaration.initializer });
      }
    }
  }

  const refCounts = new Map<string, number>();
  const mutatedOrEscaped = new Set<string>();
  const reassignedNames = collectReassignedIdentifiers(sourceFile);

  const visit = (node: ts.Node): void => {
    if (ts.isIdentifier(node)) {
      const name = node.text;
      if (rawConsts.has(name) && isValueReferenceIdentifier(node)) {
        const entry = rawConsts.get(name);
        if (!entry || node !== entry.declaration.name) {
          refCounts.set(name, (refCounts.get(name) ?? 0) + 1);
          if (isMutatingOrEscapingReference(node)) {
            mutatedOrEscaped.add(name);
          }
        }
      }
    }
    ts.forEachChild(node, visit);
  };
  visit(sourceFile);

  const unmutatedObjectConsts = new Map<string, ts.Expression>();
  const stringLiteralConsts = new Map<string, string>();

  for (const [name, entry] of rawConsts.entries()) {
    if (!entry || nonConstOrOtherDecls.has(name) || reassignedNames.has(name)) {
      continue;
    }
    const unwrappedInit = unwrapStaticWrappers(entry.initializer);
    if (ts.isStringLiteral(unwrappedInit) || ts.isNoSubstitutionTemplateLiteral(unwrappedInit)) {
      stringLiteralConsts.set(name, unwrappedInit.text);
      continue;
    }
    // An object/config const is safe to resolve ONLY when referenced once (zero alias/mutation/escape).
    if ((refCounts.get(name) ?? 0) === 1 && !mutatedOrEscaped.has(name)) {
      unmutatedObjectConsts.set(name, entry.initializer);
    }
  }

  return { unmutatedObjectConsts, stringLiteralConsts };
}

function isValueReferenceIdentifier(node: ts.Identifier): boolean {
  const parent = node.parent;
  if (!parent) {
    return true;
  }
  if (ts.isPropertyAccessExpression(parent) && parent.name === node) {
    return false;
  }
  if (ts.isPropertyAssignment(parent) && parent.name === node) {
    return false;
  }
  if (ts.isMethodDeclaration(parent) && parent.name === node) {
    return false;
  }
  if ((ts.isGetAccessorDeclaration(parent) || ts.isSetAccessorDeclaration(parent)) && parent.name === node) {
    return false;
  }
  if (ts.isVariableDeclaration(parent) && parent.name === node) {
    return false;
  }
  if ((ts.isFunctionDeclaration(parent) || ts.isClassDeclaration(parent) || ts.isInterfaceDeclaration(parent) || ts.isTypeAliasDeclaration(parent)) && parent.name === node) {
    return false;
  }
  if (ts.isImportSpecifier(parent) || ts.isImportClause(parent) || ts.isNamespaceImport(parent)) {
    return false;
  }
  if (ts.isTypeNode(parent) || ts.isTypeReferenceNode(parent)) {
    return false;
  }
  return true;
}

function isMutatingOrEscapingReference(node: ts.Identifier): boolean {
  let current: ts.Node = node;
  while (current.parent
    && (ts.isParenthesizedExpression(current.parent)
      || ts.isAsExpression(current.parent)
      || ts.isSatisfiesExpression(current.parent)
      || ts.isTypeAssertionExpression(current.parent)
      || ts.isNonNullExpression(current.parent))) {
    current = current.parent;
  }
  const parent = current.parent;
  if (!parent) {
    return true;
  }
  if (ts.isPropertyAccessExpression(parent) && parent.expression === current) {
    return true;
  }
  if (ts.isElementAccessExpression(parent) && parent.expression === current) {
    return true;
  }
  if (ts.isBinaryExpression(parent) && isAssignmentOperator(parent.operatorToken.kind) && parent.left === current) {
    return true;
  }
  return false;
}

function collectReassignedIdentifiers(sourceFile: ts.SourceFile): Set<string> {
  const reassigned = new Set<string>();
  const visit = (node: ts.Node): void => {
    if (ts.isBinaryExpression(node) && isAssignmentOperator(node.operatorToken.kind) && ts.isIdentifier(node.left)) {
      reassigned.add(node.left.text);
    } else if ((ts.isPrefixUnaryExpression(node) || ts.isPostfixUnaryExpression(node))
      && (node.operator === ts.SyntaxKind.PlusPlusToken || node.operator === ts.SyntaxKind.MinusMinusToken)
      && ts.isIdentifier(node.operand)) {
      reassigned.add(node.operand.text);
    }
    ts.forEachChild(node, visit);
  };
  visit(sourceFile);
  return reassigned;
}

function isAssignmentOperator(kind: ts.SyntaxKind): boolean {
  return kind >= ts.SyntaxKind.FirstAssignment && kind <= ts.SyntaxKind.LastAssignment;
}

function findDrizzleExportExpression(
  sourceFile: ts.SourceFile
): { kind: "expression"; expression: ts.Expression } | { kind: "dynamic"; node: ts.Node } | { kind: "missing" } {
  const topLevelExports: Array<{ expression: ts.Expression; node: ts.Node }> = [];
  for (const statement of sourceFile.statements) {
    if (ts.isExportAssignment(statement)) {
      topLevelExports.push({ expression: statement.expression, node: statement });
      continue;
    }
    if (ts.isExpressionStatement(statement)
      && ts.isBinaryExpression(statement.expression)
      && statement.expression.operatorToken.kind === ts.SyntaxKind.EqualsToken
      && isModuleExportsOrExportsDefault(statement.expression.left)) {
      topLevelExports.push({ expression: statement.expression.right, node: statement.expression });
    }
  }

  // Detect conditional/nested exports or post-export mutations of module.exports / exports.
  let dynamicExportNode: ts.Node | null = null;
  const topLevelExportNodes = new Set(topLevelExports.map((entry) => entry.node));
  const visit = (node: ts.Node): void => {
    if (dynamicExportNode) {
      return;
    }
    if (ts.isBinaryExpression(node) && isAssignmentOperator(node.operatorToken.kind)) {
      if (isModuleExportsOrExportsDefault(node.left)) {
        if (!topLevelExportNodes.has(node)) {
          dynamicExportNode = node;
          return;
        }
      } else if (isNestedUnderModuleExports(node.left)) {
        dynamicExportNode = node;
        return;
      }
    } else if (ts.isDeleteExpression(node) && isNestedUnderModuleExports(node.expression)) {
      dynamicExportNode = node;
      return;
    } else if (ts.isCallExpression(node)) {
      for (const arg of node.arguments) {
        if (isModuleExportsOrExportsDefault(arg) || isNestedUnderModuleExports(arg)) {
          dynamicExportNode = node;
          return;
        }
      }
    }
    ts.forEachChild(node, visit);
  };
  visit(sourceFile);

  if (dynamicExportNode) {
    return { kind: "dynamic", node: dynamicExportNode };
  }
  if (topLevelExports.length === 0) {
    return { kind: "missing" };
  }
  if (topLevelExports.length > 1) {
    return { kind: "dynamic", node: topLevelExports[1].node };
  }
  return { kind: "expression", expression: topLevelExports[0].expression };
}

function isModuleExportsOrExportsDefault(node: ts.Node): boolean {
  return ts.isPropertyAccessExpression(node)
    && ts.isIdentifier(node.expression)
    && ((node.expression.text === "module" && node.name.text === "exports")
      || (node.expression.text === "exports" && node.name.text === "default"));
}

function isNestedUnderModuleExports(node: ts.Node): boolean {
  let current: ts.Node = node;
  while (ts.isPropertyAccessExpression(current) || ts.isElementAccessExpression(current)) {
    if (isModuleExportsOrExportsDefault(current.expression)) {
      return true;
    }
    if (ts.isIdentifier(current.expression) && current.expression.text === "exports") {
      return true;
    }
    current = current.expression;
  }
  return false;
}

function resolveStaticConfigObject(
  expression: ts.Expression,
  consts: SafeTopLevelConsts,
  bindings: DrizzleDefineConfigBindings,
  visited: Set<string>
): { kind: "object"; object: ts.ObjectLiteralExpression } | { kind: "executable"; node: ts.Node } | { kind: "dynamic"; node: ts.Node } {
  const unwrapped = unwrapStaticWrappers(expression);
  if (ts.isObjectLiteralExpression(unwrapped)) {
    return { kind: "object", object: unwrapped };
  }
  if (ts.isArrowFunction(unwrapped) || ts.isFunctionExpression(unwrapped)) {
    return { kind: "executable", node: unwrapped };
  }
  if (ts.isIdentifier(unwrapped)) {
    const name = unwrapped.text;
    if (visited.has(name)) {
      return { kind: "dynamic", node: unwrapped };
    }
    const target = consts.unmutatedObjectConsts.get(name);
    if (!target) {
      return { kind: "dynamic", node: unwrapped };
    }
    visited.add(name);
    return resolveStaticConfigObject(target, consts, bindings, visited);
  }
  if (ts.isCallExpression(unwrapped)) {
    const isVerifiedDirect = ts.isIdentifier(unwrapped.expression)
      && bindings.directNames.has(unwrapped.expression.text);
    const isVerifiedNamespace = ts.isPropertyAccessExpression(unwrapped.expression)
      && ts.isIdentifier(unwrapped.expression.expression)
      && bindings.namespaceNames.has(unwrapped.expression.expression.text)
      && unwrapped.expression.name.text === "defineConfig";
    if ((isVerifiedDirect || isVerifiedNamespace)
      && unwrapped.arguments.length === 1
      && !ts.isSpreadElement(unwrapped.arguments[0])) {
      return resolveStaticConfigObject(unwrapped.arguments[0], consts, bindings, visited);
    }
    return { kind: "executable", node: unwrapped };
  }
  return { kind: "dynamic", node: unwrapped };
}

function unwrapStaticWrappers(expression: ts.Expression): ts.Expression {
  let current = expression;
  while (true) {
    if (ts.isParenthesizedExpression(current)
      || ts.isAsExpression(current)
      || ts.isSatisfiesExpression(current)
      || ts.isTypeAssertionExpression(current)
      || ts.isNonNullExpression(current)) {
      current = current.expression;
      continue;
    }
    return current;
  }
}

function staticPropertyName(prop: ts.ObjectLiteralElementLike): string | null {
  if (ts.isPropertyAssignment(prop)) {
    if (ts.isIdentifier(prop.name) || ts.isStringLiteralLike(prop.name)) {
      return prop.name.text;
    }
    return null;
  }
  if (ts.isShorthandPropertyAssignment(prop)) {
    return prop.name.text;
  }
  return null;
}

function extractStaticStringPropertyValue(
  prop: ts.ObjectLiteralElementLike,
  consts: SafeTopLevelConsts
): string | null {
  if (ts.isPropertyAssignment(prop)) {
    return resolveStaticStringLiteral(prop.initializer, consts);
  }
  if (ts.isShorthandPropertyAssignment(prop)) {
    return resolveStaticStringLiteral(prop.name, consts);
  }
  return null;
}

function resolveStaticStringLiteral(
  expression: ts.Expression,
  consts: SafeTopLevelConsts
): string | null {
  const unwrapped = unwrapStaticWrappers(expression);
  if (ts.isStringLiteral(unwrapped) || ts.isNoSubstitutionTemplateLiteral(unwrapped)) {
    return unwrapped.text;
  }
  if (ts.isIdentifier(unwrapped)) {
    return consts.stringLiteralConsts.get(unwrapped.text) ?? null;
  }
  return null;
}

function reconcileModule(
  manifest: ScanManifest,
  state: {
    moduleScope: ModuleScope;
    settings: ParsedSetting[];
    prismaDatasourceCount: number;
    hasDynamicOrInvalidGap: boolean;
  },
  depHint: { family: string; status: "resolved" | "conflicting-families" | "none"; packages: string[]; observedFamilies: string[] },
  facts: CodeFact[],
  gapCollector?: AnalysisGapCollector
): ModuleSettingSummary {
  const distinctFamilies = [...new Set(state.settings.map((setting) => setting.providerFamily))].sort();
  const distinctSources = [...new Set(state.settings.map((setting) => setting.settingSource))].sort();
  const primaryFile = state.settings[0]?.filePath ?? (state.moduleScope.modulePath || ".");

  let configuredFamily = "unknown";
  let configuredFamilySource = "none";
  let configuredSettingKey = "none";
  let configuredSettingStatus: "resolved" | "ambiguous" | "conflicting" | "dynamic" | "none" = "none";
  let configuredTier: string = EvidenceTiers.Tier4Unknown;

  if (distinctFamilies.length > 1) {
    configuredSettingStatus = "conflicting";
    facts.push(createDbGap(manifest, {
      filePath: primaryFile,
      startLine: 1,
      endLine: 1,
      moduleScope: state.moduleScope,
      gapKind: "conflicting-database-settings",
      configurationKey: "database.provider",
      settingSource: distinctSources.length === 1 ? distinctSources[0] : "prisma-schema",
      extra: { conflictingFamilies: distinctFamilies.join(",") }
    }, gapCollector, "Module declares conflicting declarative database providers across settings."));
  } else if (state.prismaDatasourceCount > 1) {
    configuredSettingStatus = "ambiguous";
    facts.push(createDbGap(manifest, {
      filePath: primaryFile,
      startLine: 1,
      endLine: 1,
      moduleScope: state.moduleScope,
      gapKind: "multiple-database-datasources",
      configurationKey: "datasource.provider",
      settingSource: "prisma-schema",
      extra: { datasourceCount: String(state.prismaDatasourceCount) }
    }, gapCollector, "Module declares multiple Prisma datasources; single-target attribution stays unknown."));
  } else if (state.hasDynamicOrInvalidGap) {
    configuredSettingStatus = state.settings.length > 0 ? "ambiguous" : "dynamic";
  } else if (distinctFamilies.length === 1 && state.settings.length > 0) {
    configuredFamily = distinctFamilies[0];
    configuredFamilySource = distinctSources.length === 1 ? distinctSources[0] : "multiple";
    configuredSettingKey = state.settings.length === 1 ? state.settings[0].configurationKey : "multiple";
    configuredSettingStatus = "resolved";
    configuredTier = state.settings.some((setting) => setting.tier === EvidenceTiers.Tier3SyntaxOrTextual)
      ? EvidenceTiers.Tier3SyntaxOrTextual
      : EvidenceTiers.Tier2Structural;
  }

  let settingDependencyConflict = false;
  if (configuredSettingStatus === "resolved"
    && depHint.status === "resolved"
    && !isCompatibleSettingAndDriverFamily(configuredFamily, depHint.family)) {
    settingDependencyConflict = true;
    facts.push(createDbGap(manifest, {
      filePath: state.moduleScope.modulePath || primaryFile,
      startLine: 1,
      endLine: 1,
      moduleScope: state.moduleScope,
      gapKind: "database-setting-dependency-conflict",
      configurationKey: configuredSettingKey,
      settingSource: configuredFamilySource === "drizzle-config" ? "drizzle-config" : "prisma-schema",
      extra: {
        configuredFamily,
        dependencyHintFamily: depHint.family
      }
    }, gapCollector, "Module declarative database setting conflicts with its scoped runtime database driver dependency."));
  }

  return {
    moduleScope: state.moduleScope,
    settings: state.settings,
    prismaDatasourceCount: state.prismaDatasourceCount,
    hasDynamicOrInvalidGap: state.hasDynamicOrInvalidGap,
    configuredFamily,
    configuredFamilySource,
    configuredSettingKey,
    configuredSettingStatus,
    configuredTier,
    observedConfiguredFamilies: distinctFamilies,
    dependencyHintFamily: depHint.family,
    dependencyHintStatus: depHint.status,
    dependencyHintPackages: depHint.packages,
    observedDependencyFamilies: depHint.observedFamilies,
    settingDependencyConflict
  };
}

function isOwnershipFile(relativePath: string): boolean {
  return path.basename(relativePath) === OWNERSHIP_MANIFEST_NAME || relativePath.endsWith(OWNERSHIP_SIDECAR_SUFFIX);
}

async function parseOwnershipFile(
  manifest: ScanManifest,
  repoPath: string,
  item: FileInventoryItem,
  packageJsonByPath: ReadonlyMap<string, ModuleScope>,
  packageBoundaryCache: Map<string, boolean>,
  sqlItems: readonly FileInventoryItem[],
  sqlPathsSet: ReadonlySet<string>,
  addClaim: (claim: OwnershipClaim) => void,
  markInvalidExplicit: (sqlPath: string) => void,
  facts: CodeFact[],
  gapCollector?: AnalysisGapCollector
): Promise<void> {
  const scope = await resolveModuleScope(repoPath, item.relativePath, packageJsonByPath, packageBoundaryCache);
  const baseDir = posixDirname(item.relativePath);
  const isSidecar = item.relativePath.endsWith(OWNERSHIP_SIDECAR_SUFFIX);
  const sidecarTargetSql = isSidecar
    ? item.relativePath.slice(0, -".tracemap-sql-ownership.json".length)
    : null;

  const markRootInvalidScope = () => {
    if (sidecarTargetSql) {
      if (sqlPathsSet.has(sidecarTargetSql)) {
        markInvalidExplicit(sidecarTargetSql);
      }
      return;
    }
    const prefix = baseDir === "." ? "" : `${baseDir}/`;
    for (const sqlItem of sqlItems) {
      if (!prefix || sqlItem.relativePath.startsWith(prefix)) {
        markInvalidExplicit(sqlItem.relativePath);
      }
    }
  };

  const failInvalid = (markRoot = false) => {
    if (markRoot) {
      markRootInvalidScope();
    }
    facts.push(createDbGap(manifest, {
      filePath: item.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: scope,
      gapKind: "invalid-sql-ownership-mapping",
      configurationKey: "sql-ownership/v1",
      settingSource: "sql-ownership"
    }, gapCollector, "SQL ownership mapping failed sql-ownership/v1 schema or path validation."));
  };

  if (item.skipped) {
    failInvalid(true);
    return;
  }

  let text: string;
  try {
    text = await fs.readFile(item.absolutePath, "utf8");
  } catch {
    failInvalid(true);
    return;
  }

  if (hasDuplicateJsonKeys(text)) {
    failInvalid(true);
    return;
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(text) as unknown;
  } catch {
    failInvalid(true);
    return;
  }

  if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
    failInvalid(true);
    return;
  }

  const root = parsed as Record<string, unknown>;

  if (isSidecar) {
    if (!keysWithin(root, SIDECAR_ROOT_KEYS) || root.schemaVersion !== OWNERSHIP_SCHEMA_VERSION) {
      failInvalid(true);
      return;
    }
    const targetSql = sidecarTargetSql!;
    if (!sqlPathsSet.has(targetSql)) {
      failInvalid(false);
      return;
    }
    const owner = resolveOwnerPackageJson(baseDir, root.ownerProject, packageJsonByPath);
    const intent = parseOptionalEngineFamily(root.engineFamily);
    const setId = parseOptionalMigrationSetId(root.migrationSetId);
    if (!owner || intent === null || setId === null) {
      failInvalid(true);
      return;
    }
    addClaim({
      sqlPath: targetSql,
      ownerModulePath: owner.modulePath,
      ownerModule: owner.module,
      ownershipBasis: "explicit-sql-ownership-sidecar",
      migrationSetId: setId || deterministicMigrationSetId(owner.module, posixDirname(targetSql), "explicit-sql-ownership-sidecar"),
      explicitIntentEngine: intent,
      sourcePath: item.relativePath
    });
    return;
  }

  if (!keysWithin(root, MANIFEST_ROOT_KEYS)
    || root.schemaVersion !== OWNERSHIP_SCHEMA_VERSION
    || !Array.isArray(root.mappings)) {
    failInvalid(true);
    return;
  }

  for (const entry of root.mappings) {
    if (!entry || typeof entry !== "object" || Array.isArray(entry)) {
      failInvalid(false);
      continue;
    }
    const mapping = entry as Record<string, unknown>;
    const recursive = mapping.recursive === undefined ? false : typeof mapping.recursive === "boolean" ? mapping.recursive : null;
    const effectiveRecursive = recursive ?? true;

    const matchedSqlPaths = new Set<string>();
    let pathsValid = true;

    if (mapping.sqlPaths !== undefined) {
      if (!Array.isArray(mapping.sqlPaths)) {
        pathsValid = false;
      } else {
        for (const rawPath of mapping.sqlPaths) {
          if (typeof rawPath !== "string") {
            pathsValid = false;
            continue;
          }
          const resolved = resolveBoundedRelativePath(baseDir, rawPath);
          if (resolved === null) {
            pathsValid = false;
            continue;
          }
          if (sqlPathsSet.has(resolved)) {
            matchedSqlPaths.add(resolved);
          }
        }
      }
    }

    if (mapping.sqlDirectories !== undefined) {
      if (!Array.isArray(mapping.sqlDirectories)) {
        pathsValid = false;
      } else {
        for (const rawDir of mapping.sqlDirectories) {
          if (typeof rawDir !== "string") {
            pathsValid = false;
            continue;
          }
          const resolvedDir = resolveBoundedRelativePath(baseDir, rawDir);
          if (resolvedDir === null) {
            pathsValid = false;
            continue;
          }
          for (const sqlItem of sqlItems) {
            const sqlDir = posixDirname(sqlItem.relativePath);
            if (effectiveRecursive
              ? (resolvedDir === "." || sqlDir === resolvedDir || sqlDir.startsWith(`${resolvedDir}/`))
              : sqlDir === resolvedDir) {
              matchedSqlPaths.add(sqlItem.relativePath);
            }
          }
        }
      }
    }

    const keysValid = keysWithin(mapping, MANIFEST_MAPPING_KEYS);
    const owner = resolveOwnerPackageJson(baseDir, mapping.ownerProject, packageJsonByPath);
    const intent = parseOptionalEngineFamily(mapping.engineFamily);
    const setId = parseOptionalMigrationSetId(mapping.migrationSetId);
    const hasSelector = mapping.sqlPaths !== undefined || mapping.sqlDirectories !== undefined;

    if (!keysValid || !owner || intent === null || setId === null || recursive === null || !pathsValid || !hasSelector) {
      for (const sqlPath of matchedSqlPaths) {
        markInvalidExplicit(sqlPath);
      }
      failInvalid(false);
      continue;
    }

    for (const sqlPath of [...matchedSqlPaths].sort()) {
      addClaim({
        sqlPath,
        ownerModulePath: owner.modulePath,
        ownerModule: owner.module,
        ownershipBasis: "explicit-sql-ownership-manifest",
        migrationSetId: setId || deterministicMigrationSetId(owner.module, posixDirname(sqlPath), "explicit-sql-ownership-manifest"),
        explicitIntentEngine: intent,
        sourcePath: item.relativePath
      });
    }
  }
}

function emitSqlResourceFact(
  manifest: ScanManifest,
  sqlItem: FileInventoryItem,
  claims: readonly OwnershipClaim[],
  hasInvalidExplicitIntent: boolean,
  summariesByModulePath: ReadonlyMap<string, ModuleSettingSummary>,
  facts: CodeFact[],
  gapCollector?: AnalysisGapCollector
): void {
  const distinctOwners = [...new Set(claims.map((claim) => claim.ownerModulePath))].sort();

  if (distinctOwners.length === 0) {
    facts.push(createFact(
      manifest,
      FactTypes.SqlResourceDeclared,
      RuleIds.TypeScriptDatabaseSqlResource,
      EvidenceTiers.Tier4Unknown,
      createEvidence(sqlItem.relativePath, 1, 1, EXTRACTOR_ID, ScannerVersions.TypeScriptDeclarativeDbSettingsExtractor),
      {
        projectPath: null,
        sourceSymbol: sqlItem.relativePath,
        targetSymbol: "unknown",
        contractElement: "unowned",
        properties: {
          adapter: ADAPTER_NAME,
          configuredFamily: "unknown",
          configuredFamilySource: "none",
          configuredSettingKey: "none",
          configuredSettingStatus: "none",
          dependencyHintFamily: "unknown",
          dependencyHintStatus: "not-evaluated-unowned",
          explicitIntentEngine: "unknown",
          limitations: SQL_RESOURCE_LIMITATION,
          lowerLayerDisagreement: "false",
          migrationSetId: "unowned",
          module: "unowned",
          modulePath: "",
          ownershipBasis: "unowned",
          ownershipStatus: "unowned",
          parserSwitchAllowed: "false",
          resolvedProviderBasis: hasInvalidExplicitIntent ? "invalid-explicit-intent" : "unknown",
          resolvedProviderFamily: "unknown",
          runtimeUseProven: "false",
          scope: "unowned",
          useProven: "false"
        }
      }
    ));
    facts.push(createDbGap(manifest, {
      filePath: sqlItem.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: { module: "unowned", modulePath: "", packageName: null, scope: "repository" },
      gapKind: "unowned-sql-resource",
      configurationKey: "sql-resource",
      settingSource: "sql-resource",
      scopeOverride: "unowned"
    }, gapCollector, "Standalone SQL resource lacks explicit ownership linkage and remained neutral."));
    return;
  }

  if (distinctOwners.length > 1) {
    facts.push(createFact(
      manifest,
      FactTypes.SqlResourceDeclared,
      RuleIds.TypeScriptDatabaseSqlResource,
      EvidenceTiers.Tier4Unknown,
      createEvidence(sqlItem.relativePath, 1, 1, EXTRACTOR_ID, ScannerVersions.TypeScriptDeclarativeDbSettingsExtractor),
      {
        projectPath: null,
        sourceSymbol: sqlItem.relativePath,
        targetSymbol: "unknown",
        contractElement: "competing",
        properties: {
          adapter: ADAPTER_NAME,
          configuredFamily: "unknown",
          configuredFamilySource: "none",
          configuredSettingKey: "none",
          configuredSettingStatus: "none",
          dependencyHintFamily: "unknown",
          dependencyHintStatus: "not-evaluated-unowned",
          explicitIntentEngine: "unknown",
          limitations: SQL_RESOURCE_LIMITATION,
          lowerLayerDisagreement: "false",
          migrationSetId: "competing",
          module: "competing",
          modulePath: "",
          ownershipBasis: "competing",
          ownershipStatus: "competing",
          parserSwitchAllowed: "false",
          resolvedProviderBasis: "conflicting-inference",
          resolvedProviderFamily: "unknown",
          runtimeUseProven: "false",
          scope: "unowned",
          useProven: "false"
        }
      }
    ));
    facts.push(createDbGap(manifest, {
      filePath: sqlItem.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: { module: "competing", modulePath: "", packageName: null, scope: "repository" },
      gapKind: "competing-sql-ownership",
      configurationKey: "sql-resource",
      settingSource: "sql-ownership",
      scopeOverride: "unowned"
    }, gapCollector, "Multiple packages claimed static ownership of the same standalone SQL resource."));
    return;
  }

  // Single owning package!
  const ownerModulePath = distinctOwners[0];
  const primaryClaim = selectPrimaryClaim(claims);
  const summary = summariesByModulePath.get(ownerModulePath);
  const ownerScope: ModuleScope = summary?.moduleScope ?? {
    module: primaryClaim.ownerModule,
    modulePath: ownerModulePath,
    packageName: null,
    scope: "package"
  };

  const distinctIntents = [...new Set(claims.map((claim) => claim.explicitIntentEngine).filter((engine) => engine !== "unknown"))].sort();
  const intentConflict = distinctIntents.length > 1;
  const explicitIntentEngine = !hasInvalidExplicitIntent && distinctIntents.length === 1 ? distinctIntents[0] : "unknown";

  const configuredFamily = summary?.configuredFamily ?? "unknown";
  const configuredFamilySource = summary?.configuredFamilySource ?? "none";
  const configuredSettingKey = summary?.configuredSettingKey ?? "none";
  const configuredSettingStatus = summary?.configuredSettingStatus ?? "none";
  const dependencyHintFamily = summary?.dependencyHintFamily ?? "unknown";
  const dependencyHintStatus = summary?.dependencyHintStatus ?? "none";
  const dependencyHintPackages = summary?.dependencyHintPackages ?? [];
  const observedConfiguredFamilies = summary?.observedConfiguredFamilies ?? [];
  const observedDependencyFamilies = summary?.observedDependencyFamilies ?? [];

  let resolvedProviderFamily = "unknown";
  let resolvedProviderBasis = "unknown";
  let resolvedTier: string = EvidenceTiers.Tier4Unknown;
  let lowerLayerDisagreement = false;

  if (hasInvalidExplicitIntent) {
    // Invalid explicit sql-ownership/v1 declarations fail closed and never fall through to weaker layers.
    resolvedProviderFamily = "unknown";
    resolvedProviderBasis = "invalid-explicit-intent";
    resolvedTier = EvidenceTiers.Tier4Unknown;
  } else if (intentConflict) {
    resolvedProviderFamily = "unknown";
    resolvedProviderBasis = "conflicting-inference";
    resolvedTier = EvidenceTiers.Tier4Unknown;
    facts.push(createDbGap(manifest, {
      filePath: sqlItem.relativePath,
      startLine: 1,
      endLine: 1,
      moduleScope: ownerScope,
      gapKind: "sql-resource-conflicting-provider-evidence",
      configurationKey: "sql-ownership/v1",
      settingSource: "sql-ownership"
    }, gapCollector, "Conflicting explicit sql-ownership/v1 engineFamily declarations for the same SQL resource."));
  } else if (explicitIntentEngine !== "unknown") {
    resolvedProviderFamily = explicitIntentEngine;
    resolvedProviderBasis = "explicit-sql-ownership-intent";
    resolvedTier = EvidenceTiers.Tier2Structural;
    const configuredDisagrees = observedConfiguredFamilies.some((family) => !isCompatibleSettingAndDriverFamily(family, explicitIntentEngine));
    const dependencyDisagrees = observedDependencyFamilies.some((family) => family !== explicitIntentEngine);
    if (configuredDisagrees || dependencyDisagrees) {
      lowerLayerDisagreement = true;
      const extra: Record<string, string> = {
        configuredFamily,
        dependencyHintFamily,
        explicitIntentEngine
      };
      if (observedConfiguredFamilies.length > 0) {
        extra.observedConfiguredFamilies = observedConfiguredFamilies.join(",");
      }
      if (observedDependencyFamilies.length > 0) {
        extra.observedDependencyFamilies = observedDependencyFamilies.join(",");
      }
      facts.push(createDbGap(manifest, {
        filePath: sqlItem.relativePath,
        startLine: 1,
        endLine: 1,
        moduleScope: ownerScope,
        gapKind: "sql-attribution-intent-lower-layer-disagreement",
        configurationKey: "sql-ownership/v1",
        settingSource: "sql-resource",
        extra
      }, gapCollector, "Explicit sql-ownership/v1 engineFamily disagreed with lower-layer declarative setting or dependency hint."));
    }
  } else {
    const hasModuleConflict = Boolean(summary?.settingDependencyConflict)
      || configuredSettingStatus === "conflicting"
      || configuredSettingStatus === "ambiguous"
      || configuredSettingStatus === "dynamic"
      || dependencyHintStatus === "conflicting-families";

    if (hasModuleConflict) {
      resolvedProviderFamily = "unknown";
      resolvedProviderBasis = "conflicting-inference";
      resolvedTier = EvidenceTiers.Tier4Unknown;
    } else if (configuredFamily !== "unknown") {
      resolvedProviderFamily = configuredFamily;
      resolvedProviderBasis = "declarative-database-setting";
      resolvedTier = summary?.configuredTier ?? EvidenceTiers.Tier2Structural;
    } else if (dependencyHintFamily !== "unknown") {
      resolvedProviderFamily = dependencyHintFamily;
      resolvedProviderBasis = "scoped-dependency-hint";
      resolvedTier = EvidenceTiers.Tier2Structural;
    }
  }

  const properties: Record<string, string> = {
    adapter: ADAPTER_NAME,
    configuredFamily,
    configuredFamilySource,
    configuredSettingKey,
    configuredSettingStatus,
    dependencyHintFamily,
    dependencyHintStatus,
    explicitIntentEngine,
    limitations: SQL_RESOURCE_LIMITATION,
    lowerLayerDisagreement: lowerLayerDisagreement ? "true" : "false",
    migrationSetId: primaryClaim.migrationSetId,
    module: ownerScope.module,
    modulePath: ownerScope.modulePath,
    ownershipBasis: primaryClaim.ownershipBasis,
    ownershipStatus: "owned",
    parserSwitchAllowed: "false",
    resolvedProviderBasis,
    resolvedProviderFamily,
    runtimeUseProven: "false",
    scope: "package",
    useProven: "false"
  };
  if (ownerScope.packageName) {
    properties.packageName = ownerScope.packageName;
  }
  if (dependencyHintPackages.length > 0) {
    properties.dependencyHintPackages = dependencyHintPackages.join(",");
  }

  facts.push(createFact(
    manifest,
    FactTypes.SqlResourceDeclared,
    RuleIds.TypeScriptDatabaseSqlResource,
    resolvedTier,
    createEvidence(sqlItem.relativePath, 1, 1, EXTRACTOR_ID, ScannerVersions.TypeScriptDeclarativeDbSettingsExtractor),
    {
      projectPath: ownerScope.modulePath,
      sourceSymbol: sqlItem.relativePath,
      targetSymbol: resolvedProviderFamily,
      contractElement: primaryClaim.migrationSetId,
      properties
    }
  ));
}

function selectPrimaryClaim(claims: readonly OwnershipClaim[]): OwnershipClaim {
  const rank = (basis: OwnershipClaim["ownershipBasis"]): number => {
    switch (basis) {
      case "explicit-sql-ownership-sidecar":
        return 0;
      case "explicit-sql-ownership-manifest":
        return 1;
      case "drizzle-config-out":
        return 2;
    }
  };
  return [...claims].sort((a, b) =>
    rank(a.ownershipBasis) - rank(b.ownershipBasis)
    || a.sourcePath.localeCompare(b.sourcePath)
    || a.migrationSetId.localeCompare(b.migrationSetId)
  )[0];
}

function createSettingFact(manifest: ScanManifest, setting: ParsedSetting): CodeFact {
  const properties: Record<string, string> = {
    adapter: ADAPTER_NAME,
    configurationKey: setting.configurationKey,
    limitations: SETTING_LIMITATION,
    module: setting.moduleScope.module,
    modulePath: setting.moduleScope.modulePath,
    parserSwitchAllowed: "false",
    providerFamily: setting.providerFamily,
    providerToken: setting.providerToken,
    runtimeUseProven: "false",
    scope: setting.moduleScope.scope,
    settingSource: setting.settingSource,
    useProven: "false"
  };
  if (setting.moduleScope.packageName) {
    properties.packageName = setting.moduleScope.packageName;
  }
  if (setting.datasourceName) {
    properties.datasourceName = setting.datasourceName;
  }

  return createFact(
    manifest,
    FactTypes.DatabaseSettingDeclared,
    RuleIds.TypeScriptDeclarativeDbSettings,
    setting.tier,
    createEvidence(
      setting.filePath,
      setting.startLine,
      setting.endLine,
      EXTRACTOR_ID,
      ScannerVersions.TypeScriptDeclarativeDbSettingsExtractor,
      null
    ),
    {
      projectPath: setting.moduleScope.modulePath || null,
      sourceSymbol: setting.moduleScope.module,
      targetSymbol: setting.providerFamily,
      contractElement: setting.configurationKey,
      properties
    }
  );
}

function createDbGap(
  manifest: ScanManifest,
  input: {
    filePath: string;
    startLine: number;
    endLine: number;
    moduleScope: ModuleScope;
    gapKind: string;
    configurationKey: string;
    settingSource: "prisma-schema" | "drizzle-config" | "package-json" | "sql-ownership" | "sql-resource";
    scopeOverride?: string;
    extra?: Record<string, string>;
  },
  gapCollector: AnalysisGapCollector | undefined,
  collectorMessage: string
): CodeFact {
  gapCollector?.record(input.gapKind, collectorMessage);
  const properties: Record<string, string> = {
    adapter: ADAPTER_NAME,
    category: input.gapKind,
    configurationKey: input.configurationKey,
    coverageLabel: "reduced",
    gapKind: input.gapKind,
    limitations: GAP_LIMITATION,
    module: input.moduleScope.module,
    modulePath: input.moduleScope.modulePath,
    scope: input.scopeOverride ?? input.moduleScope.scope,
    settingSource: input.settingSource,
    ...(input.extra ?? {})
  };
  if (input.moduleScope.packageName) {
    properties.packageName = input.moduleScope.packageName;
  }

  return createFact(
    manifest,
    FactTypes.AnalysisGap,
    RuleIds.TypeScriptDeclarativeDbSettingsGap,
    EvidenceTiers.Tier4Unknown,
    createEvidence(
      input.filePath,
      input.startLine,
      input.endLine,
      EXTRACTOR_ID,
      ScannerVersions.TypeScriptDeclarativeDbSettingsExtractor,
      null
    ),
    {
      projectPath: input.moduleScope.modulePath || null,
      targetSymbol: input.configurationKey,
      properties
    }
  );
}

function resolveOwnerPackageJson(
  baseDir: string,
  rawOwnerProject: unknown,
  packageJsonByPath: ReadonlyMap<string, ModuleScope>
): ModuleScope | null {
  if (typeof rawOwnerProject !== "string") {
    return null;
  }
  const resolved = resolveBoundedRelativePath(baseDir, rawOwnerProject);
  if (resolved === null) {
    return null;
  }
  return packageJsonByPath.get(resolved) ?? null;
}

function parseOptionalEngineFamily(value: unknown): string | null {
  if (value === undefined) {
    return "unknown";
  }
  if (typeof value !== "string" || !OWNERSHIP_INTENT_ENGINE_FAMILIES.has(value)) {
    return null;
  }
  return value;
}

function parseOptionalMigrationSetId(value: unknown): string | null {
  if (value === undefined) {
    return "";
  }
  if (typeof value !== "string" || !SAFE_MIGRATION_SET_ID.test(value)) {
    return null;
  }
  return value;
}

function resolveBoundedRelativePath(baseDir: string, rawRelative: string): string | null {
  const trimmed = rawRelative.trim();
  if (!trimmed || trimmed.includes("\\") || trimmed.startsWith("/") || /^[A-Za-z]:/.test(trimmed) || trimmed.includes("://") || trimmed.includes("@")) {
    return null;
  }
  const combined = baseDir === "." ? trimmed : `${baseDir}/${trimmed}`;
  const normalized = path.posix.normalize(combined);
  if (normalized === ".." || normalized.startsWith("../") || path.posix.isAbsolute(normalized)) {
    return null;
  }
  return normalized === "." ? "." : normalizePath(normalized.replace(/\/+$/, ""));
}

/**
 * Computes a strictly secret-safe canonical projection of a Prisma schema or Drizzle config
 * for sourceSnapshotDigest. Only allowlisted non-secret tokens, bounded safe paths, line spans,
 * and categorical outcomes are included; connection URLs, dbCredentials, comments, rejected
 * literals, and arbitrary file bytes are completely excluded so secret edits never perturb
 * persisted digests, scan IDs, or fact IDs.
 */
export function declarativeConfigSnapshotProjection(
  kind: "prisma-schema" | "drizzle-config",
  relativePath: string,
  text: string
): string {
  if (kind === "prisma-schema") {
    const stripped = stripPrismaCommentsPreservingLines(text);
    const scanned = scanPrismaDatasourceBlocks(stripped);
    const datasources = scanned.blocks.map((block) => {
      const safeName = SAFE_DATASOURCE_NAME.test(block.rawName) ? block.rawName : "invalid";
      const providerLines: Array<{ line: number; rhs: string }> = [];
      for (const entry of block.lines) {
        const trimmed = entry.text.trim();
        if (!trimmed) continue;
        const eqIndex = trimmed.indexOf("=");
        if (eqIndex <= 0) continue;
        if (trimmed.slice(0, eqIndex).trim() !== "provider") continue;
        providerLines.push({ line: entry.line, rhs: trimmed.slice(eqIndex + 1).trim() });
      }
      if (providerLines.length === 0) {
        return { name: safeName, startLine: block.startLine, endLine: block.endLine, outcome: "missing" };
      }
      if (providerLines.length > 1) {
        return { name: safeName, startLine: block.startLine, endLine: block.endLine, outcome: "duplicate", line: providerLines[1].line };
      }
      const literalMatch = /^"([^"\r\n\\]*(?:\\.[^"\r\n\\]*)*)"$/.exec(providerLines[0].rhs);
      if (!literalMatch) {
        return { name: safeName, startLine: block.startLine, endLine: block.endLine, outcome: "dynamic", line: providerLines[0].line };
      }
      const token = literalMatch[1];
      if (!Object.prototype.hasOwnProperty.call(PRISMA_PROVIDER_ALLOWLIST, token)) {
        return { name: safeName, startLine: block.startLine, endLine: block.endLine, outcome: "unsupported", line: providerLines[0].line };
      }
      return {
        name: safeName,
        startLine: block.startLine,
        endLine: block.endLine,
        outcome: "literal",
        line: providerLines[0].line,
        providerToken: token,
        providerFamily: PRISMA_PROVIDER_ALLOWLIST[token]
      };
    });
    return JSON.stringify({
      projectionVersion: "declarative-db-snapshot/v1",
      kind,
      relativePath,
      parseErrorLine: scanned.parseErrorLine,
      datasources
    });
  }

  const scriptKind = relativePath.endsWith(".ts") ? ts.ScriptKind.TS : ts.ScriptKind.JS;
  const sourceFile = ts.createSourceFile(relativePath, text, ts.ScriptTarget.Latest, true, scriptKind);
  const parseDiagnostics = (sourceFile as ts.SourceFile & { parseDiagnostics?: readonly ts.DiagnosticWithLocation[] }).parseDiagnostics ?? [];
  const hasParseError = parseDiagnostics.length > 0;
  const parseErrorLine = hasParseError && typeof parseDiagnostics[0]?.start === "number"
    ? sourceFile.getLineAndCharacterOfPosition(parseDiagnostics[0].start).line + 1
    : hasParseError ? 1 : null;
  const drizzleBindings = collectDrizzleDefineConfigBindings(sourceFile);
  const topLevelConsts = collectSafeTopLevelConstInitializers(sourceFile);
  const exportResolution = findDrizzleExportExpression(sourceFile);

  if (exportResolution.kind !== "expression") {
    return JSON.stringify({
      projectionVersion: "declarative-db-snapshot/v1",
      kind,
      relativePath,
      parseErrorLine,
      exportOutcome: exportResolution.kind,
      exportLine: exportResolution.kind === "dynamic" ? lineOfNode(sourceFile, exportResolution.node) : 1
    });
  }

  const resolvedConfig = resolveStaticConfigObject(exportResolution.expression, topLevelConsts, drizzleBindings, new Set<string>());
  if (resolvedConfig.kind !== "object") {
    return JSON.stringify({
      projectionVersion: "declarative-db-snapshot/v1",
      kind,
      relativePath,
      parseErrorLine,
      exportOutcome: resolvedConfig.kind,
      exportLine: lineOfNode(sourceFile, resolvedConfig.node)
    });
  }

  const configObject = resolvedConfig.object;
  let hasDynamicOverride = false;
  const dialectProps: ts.ObjectLiteralElementLike[] = [];
  const outProps: ts.ObjectLiteralElementLike[] = [];

  for (const prop of configObject.properties) {
    if (ts.isSpreadAssignment(prop)
      || ((ts.isPropertyAssignment(prop) || ts.isMethodDeclaration(prop) || ts.isAccessor(prop)) && ts.isComputedPropertyName(prop.name))) {
      hasDynamicOverride = true;
      continue;
    }
    if (ts.isAccessor(prop) || ts.isMethodDeclaration(prop)) {
      const memberName = ts.isIdentifier(prop.name) || ts.isStringLiteralLike(prop.name) ? prop.name.text : null;
      if (memberName === "dialect" || memberName === "out") {
        hasDynamicOverride = true;
      }
      continue;
    }
    const name = staticPropertyName(prop);
    if (name === "dialect") dialectProps.push(prop);
    else if (name === "out") outProps.push(prop);
  }

  if (hasDynamicOverride) {
    return JSON.stringify({
      projectionVersion: "declarative-db-snapshot/v1",
      kind,
      relativePath,
      parseErrorLine,
      exportOutcome: "dynamic-override",
      objectLine: lineOfNode(sourceFile, configObject)
    });
  }

  let dialectProjection: Record<string, unknown>;
  if (dialectProps.length === 0) {
    dialectProjection = { outcome: "missing", line: lineOfNode(sourceFile, configObject) };
  } else if (dialectProps.length > 1) {
    dialectProjection = { outcome: "duplicate", line: lineOfNode(sourceFile, dialectProps[1]) };
  } else {
    const startLine = lineOfNode(sourceFile, dialectProps[0]);
    const endLine = endLineOfNode(sourceFile, dialectProps[0]);
    const literal = extractStaticStringPropertyValue(dialectProps[0], topLevelConsts);
    if (literal === null) {
      dialectProjection = { outcome: "dynamic", startLine, endLine };
    } else if (!Object.prototype.hasOwnProperty.call(DRIZZLE_DIALECT_ALLOWLIST, literal)) {
      dialectProjection = { outcome: "unsupported", startLine, endLine };
    } else {
      dialectProjection = {
        outcome: "literal",
        startLine,
        endLine,
        providerToken: literal,
        providerFamily: DRIZZLE_DIALECT_ALLOWLIST[literal]
      };
    }
  }

  let safeOut: string | null = null;
  if (outProps.length === 1 && !hasParseError) {
    const outLiteral = extractStaticStringPropertyValue(outProps[0], topLevelConsts);
    if (outLiteral !== null) {
      safeOut = resolveBoundedRelativePath(posixDirname(relativePath), outLiteral);
    }
  }

  return JSON.stringify({
    projectionVersion: "declarative-db-snapshot/v1",
    kind,
    relativePath,
    parseErrorLine,
    exportOutcome: "object",
    dialect: dialectProjection,
    outDirectory: safeOut
  });
}

function isWithinModule(candidatePath: string, moduleDir: string): boolean {
  if (moduleDir === ".") {
    return true;
  }
  return candidatePath === moduleDir || candidatePath.startsWith(`${moduleDir}/`);
}

function keysWithin(obj: Record<string, unknown>, allowed: ReadonlySet<string>): boolean {
  return Object.keys(obj).every((key) => allowed.has(key));
}

function hasDuplicateJsonKeys(text: string): boolean {
  const source = ts.parseJsonText("sql-ownership.json", text);
  let duplicate = false;
  const visit = (node: ts.Node): void => {
    if (duplicate) {
      return;
    }
    if (ts.isObjectLiteralExpression(node)) {
      const seen = new Set<string>();
      for (const property of node.properties) {
        if (!ts.isPropertyAssignment(property)) {
          continue;
        }
        const name = ts.isStringLiteralLike(property.name) || ts.isIdentifier(property.name)
          ? property.name.text
          : property.name.getText(source);
        if (seen.has(name)) {
          duplicate = true;
          return;
        }
        seen.add(name);
      }
    }
    ts.forEachChild(node, visit);
  };
  visit(source);
  return duplicate;
}

function deterministicMigrationSetId(ownerModule: string, scopeDirectory: string, basis: string): string {
  return `migset-${hash(`${ownerModule}|${scopeDirectory}|${basis}`, 16)}`;
}

function posixDirname(relativePath: string): string {
  const normalized = normalizePath(relativePath);
  const dir = path.posix.dirname(normalized);
  return dir === "." || dir === "" ? "." : dir;
}

function lineOfNode(sourceFile: ts.SourceFile, node: ts.Node): number {
  return sourceFile.getLineAndCharacterOfPosition(node.getStart(sourceFile)).line + 1;
}

function endLineOfNode(sourceFile: ts.SourceFile, node: ts.Node): number {
  return sourceFile.getLineAndCharacterOfPosition(node.getEnd()).line + 1;
}
