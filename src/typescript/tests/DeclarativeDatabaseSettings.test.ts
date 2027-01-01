import fs from "node:fs";
import fsp from "node:fs/promises";
import os from "node:os";
import path from "node:path";
import { execFileSync } from "node:child_process";
import initSqlJs from "sql.js";
import { describe, expect, it } from "vitest";
import { scan } from "../src/scan/ScanEngine";
import { FactTypes } from "../src/facts/Models";
import { RuleIds, ScannerVersions } from "../src/facts/RuleIds";
import { findSqlJsFile } from "../src/storage/SqliteIndexWriter";
import { hash } from "../src/util/Hash";

const packageRoot = process.cwd();
const repoRoot = path.resolve(packageRoot, "../..");

describe("DeclarativeDatabaseSettings (FX-14a)", () => {
  it("isolates orders Prisma+pg configured candidate from sibling billing mysql2 and keeps unmapped SQL neutral", async () => {
    const repo = await createGitRepo({
      "package.json": JSON.stringify({ name: "fx14a-monorepo", private: true }, null, 2),
      "packages/orders/package.json": JSON.stringify({
        name: "@fx14a/orders",
        version: "1.0.0",
        dependencies: {
          pg: "^8.11.3",
          "@prisma/client": "^5.18.0"
        },
        devDependencies: {
          mysql2: "^3.9.0"
        }
      }, null, 2),
      "packages/orders/tsconfig.json": JSON.stringify({
        compilerOptions: { target: "ES2022", module: "CommonJS", strict: true, noEmit: true },
        include: ["src/**/*"]
      }, null, 2),
      "packages/orders/src/index.ts": "export const ordersService = () => 'ok';\n",
      "packages/orders/prisma/schema.prisma": [
        "// datasource commentFake { provider = \"mysql\" }",
        "/* datasource blockCommentFake { provider = \"sqlite\" } */",
        "datasource db {",
        "  provider = \"postgresql\"",
        "  url      = env(\"ORDERS_DATABASE_URL\")",
        "}",
        "",
        "model Order {",
        "  id Int @id",
        "}"
      ].join("\n"),
      "packages/orders/db/migrations/001_init.sql": "CREATE TABLE orders (id INT PRIMARY KEY);\n",
      "packages/orders/sql/unmapped_in_orders.sql": "SELECT id FROM orders;\n",
      "packages/billing/package.json": JSON.stringify({
        name: "@fx14a/billing",
        version: "1.0.0",
        dependencies: {
          mysql2: "^3.9.0"
        }
      }, null, 2),
      "packages/billing/db/001_billing.sql": "CREATE TABLE invoices (id INT PRIMARY KEY);\n",
      "sql/standalone_unmapped.sql": "SELECT 1;\n",
      "tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        mappings: [
          {
            ownerProject: "packages/orders/package.json",
            migrationSetId: "orders-core",
            sqlPaths: ["packages/orders/db/migrations/001_init.sql"]
          }
        ]
      }, null, 2)
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));

    expect(result.manifest.scannerVersion).toBe(ScannerVersions.TraceMapTypeScript);
    expect(result.manifest.scannerVersion).not.toBe("tracemap-typescript/0.2.0");

    const dbSettings = result.facts.filter((fact) => fact.factType === FactTypes.DatabaseSettingDeclared);
    expect(dbSettings).toHaveLength(1);
    const prismaSetting = dbSettings[0];
    expect(prismaSetting.ruleId).toBe(RuleIds.TypeScriptDeclarativeDbSettings);
    expect(prismaSetting.evidenceTier).toBe("Tier2Structural");
    expect(prismaSetting.projectPath).toBe("packages/orders/package.json");
    expect(prismaSetting.targetSymbol).toBe("postgresql");
    expect(prismaSetting.contractElement).toBe("datasource.db.provider");
    expect(prismaSetting.evidence.filePath).toBe("packages/orders/prisma/schema.prisma");
    expect(prismaSetting.evidence.startLine).toBe(4);
    expect(prismaSetting.evidence.endLine).toBe(4);
    expect(prismaSetting.evidence.snippetHash).toBeNull();
    expect(prismaSetting.properties).toEqual(expect.objectContaining({
      adapter: "typescript",
      configurationKey: "datasource.db.provider",
      datasourceName: "db",
      module: "packages/orders",
      modulePath: "packages/orders/package.json",
      packageName: "@fx14a/orders",
      parserSwitchAllowed: "false",
      providerFamily: "postgresql",
      providerToken: "postgresql",
      runtimeUseProven: "false",
      scope: "package",
      settingSource: "prisma-schema",
      useProven: "false"
    }));
    expect(prismaSetting.properties.limitations).toBeTruthy();

    const sqlResources = result.facts.filter((fact) => fact.factType === FactTypes.SqlResourceDeclared);
    expect(sqlResources).toHaveLength(4);

    const linkedOrdersSql = sqlResources.find((fact) => fact.evidence.filePath === "packages/orders/db/migrations/001_init.sql");
    expect(linkedOrdersSql).toBeDefined();
    expect(linkedOrdersSql?.ruleId).toBe(RuleIds.TypeScriptDatabaseSqlResource);
    expect(linkedOrdersSql?.evidenceTier).toBe("Tier2Structural");
    expect(linkedOrdersSql?.projectPath).toBe("packages/orders/package.json");
    expect(linkedOrdersSql?.targetSymbol).toBe("postgresql");
    expect(linkedOrdersSql?.contractElement).toBe("orders-core");
    expect(linkedOrdersSql?.properties).toEqual(expect.objectContaining({
      adapter: "typescript",
      configuredFamily: "postgresql",
      configuredFamilySource: "prisma-schema",
      configuredSettingKey: "datasource.db.provider",
      configuredSettingStatus: "resolved",
      dependencyHintFamily: "postgresql",
      dependencyHintPackages: "pg",
      dependencyHintStatus: "resolved",
      migrationSetId: "orders-core",
      module: "packages/orders",
      modulePath: "packages/orders/package.json",
      ownershipBasis: "explicit-sql-ownership-manifest",
      ownershipStatus: "owned",
      parserSwitchAllowed: "false",
      resolvedProviderBasis: "declarative-database-setting",
      resolvedProviderFamily: "postgresql",
      runtimeUseProven: "false",
      scope: "package",
      useProven: "false"
    }));

    // Unmapped SQL files — even one sitting inside packages/orders — MUST stay neutral/unowned!
    for (const unmappedPath of [
      "packages/orders/sql/unmapped_in_orders.sql",
      "packages/billing/db/001_billing.sql",
      "sql/standalone_unmapped.sql"
    ]) {
      const resource = sqlResources.find((fact) => fact.evidence.filePath === unmappedPath);
      expect(resource).toBeDefined();
      expect(resource?.evidenceTier).toBe("Tier4Unknown");
      expect(resource?.projectPath).toBeNull();
      expect(resource?.targetSymbol).toBe("unknown");
      expect(resource?.properties).toEqual(expect.objectContaining({
        adapter: "typescript",
        configuredFamily: "unknown",
        dependencyHintFamily: "unknown",
        ownershipStatus: "unowned",
        resolvedProviderFamily: "unknown",
        runtimeUseProven: "false",
        useProven: "false"
      }));
    }

    // devDependencies.mysql2 in orders and sibling billing mysql2 must not cause false conflict gaps.
    expect(result.facts.some((fact) =>
      fact.factType === FactTypes.AnalysisGap
      && fact.properties.gapKind === "database-setting-dependency-conflict"
    )).toBe(false);
  });

  it("extracts static Drizzle dialect across ts/js/mjs/cjs without executing configs and links explicit out directory", async () => {
    const canaryPath = path.join(await tempDir(), "must-not-exist.txt");
    const repo = await createGitRepo({
      "packages/pg-app/package.json": JSON.stringify({ name: "pg-app", dependencies: { pg: "^8.11.0" } }, null, 2),
      "packages/pg-app/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({",
        "  dialect: 'postgresql',",
        "  schema: './src/schema.ts',",
        "  out: './drizzle'",
        "});"
      ].join("\n"),
      "packages/pg-app/drizzle/0001_init.sql": "CREATE TABLE items (id INT);\n",
      "packages/pg-app/unlinked/ad_hoc.sql": "SELECT 1;\n",
      "packages/mysql-app/package.json": JSON.stringify({ name: "mysql-app" }, null, 2),
      "packages/mysql-app/drizzle.config.js": "export default { dialect: 'mysql' };\n",
      "packages/turso-app/package.json": JSON.stringify({ name: "turso-app" }, null, 2),
      "packages/turso-app/drizzle.config.mjs": "const cfg = { dialect: 'turso' };\nexport default cfg;\n",
      "packages/singlestore-app/package.json": JSON.stringify({ name: "singlestore-app" }, null, 2),
      "packages/singlestore-app/drizzle.config.cjs": [
        `require('node:fs').writeFileSync(${JSON.stringify(canaryPath)}, 'executed');`,
        "module.exports = { dialect: 'singlestore' };"
      ].join("\n"),
      "packages/gel-app/package.json": JSON.stringify({ name: "gel-app" }, null, 2),
      "packages/gel-app/drizzle.config.ts": "export default ({ dialect: 'gel' }) as const;\n",
      "packages/sqlite-app/package.json": JSON.stringify({ name: "sqlite-app" }, null, 2),
      "packages/sqlite-app/drizzle.config.ts": "export default { dialect: 'sqlite' } satisfies Record<string, string>;\n"
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));

    // Config files MUST NEVER be executed.
    expect(fs.existsSync(canaryPath)).toBe(false);

    const settings = result.facts.filter((fact) => fact.factType === FactTypes.DatabaseSettingDeclared);
    expect(settings.map((fact) => [fact.properties.module, fact.properties.providerToken, fact.properties.providerFamily, fact.evidenceTier])).toEqual([
      ["packages/gel-app", "gel", "gel", "Tier2Structural"],
      ["packages/mysql-app", "mysql", "mysql", "Tier2Structural"],
      ["packages/pg-app", "postgresql", "postgresql", "Tier2Structural"],
      ["packages/singlestore-app", "singlestore", "singlestore", "Tier2Structural"],
      ["packages/sqlite-app", "sqlite", "sqlite", "Tier2Structural"],
      ["packages/turso-app", "turso", "turso", "Tier2Structural"]
    ]);

    const linkedDrizzleSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/pg-app/drizzle/0001_init.sql"
    );
    expect(linkedDrizzleSql?.evidenceTier).toBe("Tier2Structural");
    expect(linkedDrizzleSql?.properties).toEqual(expect.objectContaining({
      ownershipStatus: "owned",
      ownershipBasis: "drizzle-config-out",
      configuredFamily: "postgresql",
      configuredFamilySource: "drizzle-config",
      resolvedProviderFamily: "postgresql",
      resolvedProviderBasis: "declarative-database-setting",
      runtimeUseProven: "false",
      useProven: "false"
    }));

    const unlinkedSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/pg-app/unlinked/ad_hoc.sql"
    );
    expect(unlinkedSql?.evidenceTier).toBe("Tier4Unknown");
    expect(unlinkedSql?.properties.ownershipStatus).toBe("unowned");
    expect(unlinkedSql?.properties.resolvedProviderFamily).toBe("unknown");
  });

  it("records Tier4Unknown gaps for dynamic expressions, executable configs, unsupported tokens, and multiple datasources", async () => {
    const repo = await createGitRepo({
      "packages/dyn-prisma/package.json": JSON.stringify({ name: "dyn-prisma" }, null, 2),
      "packages/dyn-prisma/prisma/schema.prisma": "datasource db {\n  provider = env(\"DB_PROVIDER\")\n}\n",
      "packages/dyn-drizzle/package.json": JSON.stringify({ name: "dyn-drizzle" }, null, 2),
      "packages/dyn-drizzle/drizzle.config.ts": "export default { dialect: process.env.DB_DIALECT };\n",
      "packages/exec-drizzle/package.json": JSON.stringify({ name: "exec-drizzle" }, null, 2),
      "packages/exec-drizzle/drizzle.config.ts": "export default () => ({ dialect: 'postgresql' });\n",
      "packages/bad-token/package.json": JSON.stringify({ name: "bad-token" }, null, 2),
      "packages/bad-token/prisma/schema.prisma": "datasource db {\n  provider = \"unsupported_custom_engine\"\n}\n",
      "packages/multi-ds/package.json": JSON.stringify({ name: "multi-ds" }, null, 2),
      "packages/multi-ds/prisma/schema.prisma": [
        "datasource primary {",
        "  provider = \"postgresql\"",
        "}",
        "datasource analytics {",
        "  provider = \"postgresql\"",
        "}"
      ].join("\n"),
      "packages/multi-ds/sql/001.sql": "CREATE TABLE events (id INT);\n",
      "packages/multi-ds/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "multi-ds-set"
      }, null, 2)
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));
    const gaps = result.facts.filter((fact) =>
      fact.factType === FactTypes.AnalysisGap
      && fact.ruleId === RuleIds.TypeScriptDeclarativeDbSettingsGap
    );

    expect(gaps).toContainEqual(expect.objectContaining({
      evidenceTier: "Tier4Unknown",
      evidence: expect.objectContaining({ filePath: "packages/dyn-prisma/prisma/schema.prisma" }),
      properties: expect.objectContaining({
        gapKind: "dynamic-database-setting",
        configurationKey: "datasource.db.provider"
      })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      evidenceTier: "Tier4Unknown",
      evidence: expect.objectContaining({ filePath: "packages/dyn-drizzle/drizzle.config.ts" }),
      properties: expect.objectContaining({
        gapKind: "dynamic-database-setting",
        configurationKey: "drizzle.dialect"
      })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      evidenceTier: "Tier4Unknown",
      evidence: expect.objectContaining({ filePath: "packages/exec-drizzle/drizzle.config.ts" }),
      properties: expect.objectContaining({
        gapKind: "executable-database-config",
        configurationKey: "drizzle.dialect"
      })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      evidenceTier: "Tier4Unknown",
      evidence: expect.objectContaining({ filePath: "packages/bad-token/prisma/schema.prisma" }),
      properties: expect.objectContaining({
        gapKind: "unsupported-database-provider-token",
        configurationKey: "datasource.db.provider"
      })
    }));
    // Rejected token MUST NOT be echoed anywhere in facts.
    expect(JSON.stringify(result.facts)).not.toContain("unsupported_custom_engine");

    // Multiple datasources MUST produce a Tier4Unknown gap and block unambiguous SQL attribution.
    expect(gaps).toContainEqual(expect.objectContaining({
      evidenceTier: "Tier4Unknown",
      properties: expect.objectContaining({
        gapKind: "multiple-database-datasources",
        module: "packages/multi-ds"
      })
    }));
    const multiDsSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/multi-ds/sql/001.sql"
    );
    expect(multiDsSql?.evidenceTier).toBe("Tier4Unknown");
    expect(multiDsSql?.properties.configuredSettingStatus).toBe("ambiguous");
    expect(multiDsSql?.properties.resolvedProviderFamily).toBe("unknown");
  });

  it("fails closed on explicit conflicts between Prisma, Drizzle, and runtime package dependencies", async () => {
    const repo = await createGitRepo({
      "packages/prisma-vs-pkg/package.json": JSON.stringify({
        name: "prisma-vs-pkg",
        dependencies: { mysql2: "^3.9.0" }
      }, null, 2),
      "packages/prisma-vs-pkg/prisma/schema.prisma": "datasource db {\n  provider = \"postgresql\"\n}\n",
      "packages/prisma-vs-pkg/sql/001.sql": "CREATE TABLE t (id INT);\n",
      "packages/prisma-vs-pkg/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "conflict-pkg"
      }, null, 2),
      "packages/prisma-vs-drizzle/package.json": JSON.stringify({ name: "prisma-vs-drizzle" }, null, 2),
      "packages/prisma-vs-drizzle/prisma/schema.prisma": "datasource db {\n  provider = \"postgresql\"\n}\n",
      "packages/prisma-vs-drizzle/drizzle.config.ts": "export default { dialect: 'mysql', out: './migrations' };\n",
      "packages/prisma-vs-drizzle/migrations/001.sql": "CREATE TABLE t2 (id INT);\n"
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));
    const gaps = result.facts.filter((fact) =>
      fact.factType === FactTypes.AnalysisGap
      && fact.ruleId === RuleIds.TypeScriptDeclarativeDbSettingsGap
    );

    expect(gaps).toContainEqual(expect.objectContaining({
      evidenceTier: "Tier4Unknown",
      properties: expect.objectContaining({
        gapKind: "database-setting-dependency-conflict",
        module: "packages/prisma-vs-pkg",
        configuredFamily: "postgresql",
        dependencyHintFamily: "mysql"
      })
    }));
    const pkgConflictSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/prisma-vs-pkg/sql/001.sql"
    );
    expect(pkgConflictSql?.evidenceTier).toBe("Tier4Unknown");
    expect(pkgConflictSql?.properties.resolvedProviderFamily).toBe("unknown");
    expect(pkgConflictSql?.properties.resolvedProviderBasis).toBe("conflicting-inference");

    expect(gaps).toContainEqual(expect.objectContaining({
      evidenceTier: "Tier4Unknown",
      properties: expect.objectContaining({
        gapKind: "conflicting-database-settings",
        module: "packages/prisma-vs-drizzle"
      })
    }));
    const drizzleConflictSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/prisma-vs-drizzle/migrations/001.sql"
    );
    expect(drizzleConflictSql?.evidenceTier).toBe("Tier4Unknown");
    expect(drizzleConflictSql?.properties.resolvedProviderFamily).toBe("unknown");
    expect(drizzleConflictSql?.properties.resolvedProviderBasis).toBe("conflicting-inference");
  });

  it("enforces strict sentinel secret-absence across all artifacts, SQLite, reports, logs, and gaps", async () => {
    const passSentinel = "TOP_SECRET_DB_PASS_1031";
    const hostSentinel = "secret-host.internal";
    const connUrlSentinel = `postgres://admin:${passSentinel}@${hostSentinel}:5432/prod`;
    const directUrlSentinel = "postgres://direct:DIRECT_SECRET_1031@direct-secret.internal:5432/prod";
    const providerLeakSentinel = "postgres://bad:PROVIDER_LEAK_SECRET_1031@leak-host.internal:5432/db";
    const drizzlePassSentinel = "DRIZZLE_CRED_SECRET_1031";
    const envSentinel = "ENV_FILE_SECRET_1031";
    const sqlCommentSentinel = "SQL_COMMENT_SECRET_1031";
    const dbCredentialsLiteral = `{ url: "${connUrlSentinel}", password: "${drizzlePassSentinel}", host: "${hostSentinel}" }`;

    const repo = await createGitRepo({
      "package.json": JSON.stringify({ name: "secret-sentinel-repo", dependencies: { pg: "^8.11.0" } }, null, 2),
      "tsconfig.json": JSON.stringify({
        compilerOptions: { target: "ES2022", module: "CommonJS", strict: true, noEmit: true },
        include: ["src/**/*", "drizzle.config.ts"]
      }, null, 2),
      "src/app.ts": "export const ok = true;\n",
      "prisma/schema.prisma": [
        "datasource db {",
        "  provider  = \"postgresql\"",
        `  url       = "${connUrlSentinel}"`,
        `  directUrl = "${directUrlSentinel}"`,
        "}",
        "datasource broken {",
        `  provider  = "${providerLeakSentinel}"`,
        "}"
      ].join("\n"),
      "drizzle.config.ts": [
        "export default {",
        "  dialect: 'postgresql',",
        "  out: './drizzle',",
        `  dbCredentials: ${dbCredentialsLiteral}`,
        "};"
      ].join("\n"),
      ".env": `DATABASE_URL="postgres://envuser:${envSentinel}@env-secret.internal:5432/prod"\n`,
      "drizzle/001_init.sql": [
        `-- postgres://sqluser:${sqlCommentSentinel}@sql-secret.internal:5432/prod`,
        "CREATE TABLE audit_events (id INT PRIMARY KEY);"
      ].join("\n")
    });

    const out = await tempDir();
    await scan(scanOptions(repo, out));

    const sentinels = [
      passSentinel,
      hostSentinel,
      connUrlSentinel,
      directUrlSentinel,
      providerLeakSentinel,
      drizzlePassSentinel,
      envSentinel,
      sqlCommentSentinel
    ];
    const derivedHashes = [
      ...sentinels,
      dbCredentialsLiteral
    ].flatMap((value) => [
      hash(value, 64),
      hash(value, 32),
      hash(value, 20),
      hash(value, 16)
    ]);

    const textArtifacts = [
      await fsp.readFile(path.join(out, "facts.ndjson"), "utf8"),
      await fsp.readFile(path.join(out, "report.md"), "utf8"),
      await fsp.readFile(path.join(out, "scan-manifest.json"), "utf8"),
      await fsp.readFile(path.join(out, "logs/analyzer.log"), "utf8")
    ];

    const sqlJs = await initSqlJs({ locateFile: (file) => findSqlJsFile(file) });
    const sqliteBytes = await fsp.readFile(path.join(out, "index.sqlite"));
    const db = new sqlJs.Database(sqliteBytes);
    let sqliteDump = "";
    try {
      for (const table of ["scan_manifest", "facts", "symbols", "symbol_occurrences", "fact_symbols", "symbol_relationships", "call_edges", "object_creations", "argument_flows", "local_aliases"]) {
        sqliteDump += JSON.stringify(db.exec(`select * from ${table}`)) + "\n";
      }
    } finally {
      db.close();
    }

    const allOutputs = [...textArtifacts, sqliteDump, sqliteBytes.toString("latin1")];
    for (const content of allOutputs) {
      for (const sentinel of sentinels) {
        expect(content).not.toContain(sentinel);
      }
      for (const digest of derivedHashes) {
        expect(content).not.toContain(digest);
      }
    }
  });

  it("records extraction failures as gaps with reduced coverage and preserves repeated scan determinism", async () => {
    const repo = await createGitRepo({
      "packages/broken/package.json": JSON.stringify({ name: "broken-db" }, null, 2),
      "packages/broken/prisma/schema.prisma": "datasource db {\n  provider = \"postgresql\"\n",
      "packages/broken/drizzle.config.ts": "export default { dialect: 'postgresql', ;\n",
      "packages/broken/tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v999",
        mappings: []
      }, null, 2)
    });

    const out1 = await tempDir();
    const out2 = await tempDir();
    const first = await scan(scanOptions(repo, out1));
    const second = await scan(scanOptions(repo, out2));

    expect(first.manifest.analysisLevel).not.toBe("Level1SemanticAnalysis");
    expect(first.manifest.knownGaps.length).toBeGreaterThan(0);

    const gapKinds = new Set(
      first.facts
        .filter((fact) => fact.factType === FactTypes.AnalysisGap && fact.ruleId === RuleIds.TypeScriptDeclarativeDbSettingsGap)
        .map((fact) => fact.properties.gapKind)
    );
    expect(gapKinds).toContain("prisma-schema-parse-error");
    expect(gapKinds).toContain("drizzle-config-parse-error");
    expect(gapKinds).toContain("invalid-sql-ownership-mapping");

    // A dialect recovered from a syntactically damaged Drizzle config must be at most Tier3SyntaxOrTextual.
    const recoveredDrizzle = first.facts.find((fact) =>
      fact.factType === FactTypes.DatabaseSettingDeclared
      && fact.evidence.filePath === "packages/broken/drizzle.config.ts"
    );
    expect(recoveredDrizzle?.evidenceTier).toBe("Tier3SyntaxOrTextual");

    // Repeated clean scans must produce byte-identical facts.ndjson and report.md!
    expect(first.manifest.scanId).toBe(second.manifest.scanId);
    expect(first.manifest.sourceSnapshotDigest).toBe(second.manifest.sourceSnapshotDigest);
    expect(await fsp.readFile(path.join(out1, "facts.ndjson"), "utf8"))
      .toBe(await fsp.readFile(path.join(out2, "facts.ndjson"), "utf8"));
    expect(await fsp.readFile(path.join(out1, "report.md"), "utf8"))
      .toBe(await fsp.readFile(path.join(out2, "report.md"), "utf8"));
  });

  it("handles all Prisma allowlisted tokens, competing ownership, explicit intent disagreement, conflicting drivers, and rejects Drizzle out traversal", async () => {
    const repo = await createGitRepo({
      "packages/p-postgres/package.json": JSON.stringify({ name: "p-postgres" }, null, 2),
      "packages/p-postgres/prisma/schema.prisma": "datasource db{\n  provider = \"postgres\"\n}\n",
      "packages/p-mysql/package.json": JSON.stringify({ name: "p-mysql" }, null, 2),
      "packages/p-mysql/prisma/schema.prisma": "datasource db {\n  provider = \"mysql\"\n}\n",
      "packages/p-sqlite/package.json": JSON.stringify({ name: "p-sqlite" }, null, 2),
      "packages/p-sqlite/prisma/schema.prisma": "datasource db {\n  provider = \"sqlite\"\n}\n",
      "packages/p-sqlserver/package.json": JSON.stringify({ name: "p-sqlserver" }, null, 2),
      "packages/p-sqlserver/prisma/schema.prisma": "datasource db {\n  provider = \"sqlserver\"\n}\n",
      "packages/p-cockroach/package.json": JSON.stringify({ name: "p-cockroach" }, null, 2),
      "packages/p-cockroach/prisma/schema.prisma": "datasource db {\n  provider = \"cockroachdb\"\n}\n",
      "packages/p-mongo/package.json": JSON.stringify({ name: "p-mongo" }, null, 2),
      "packages/p-mongo/prisma/schema.prisma": "datasource db {\n  provider = \"mongodb\"\n}\n",
      "packages/escape-drizzle/package.json": JSON.stringify({ name: "escape-drizzle" }, null, 2),
      "packages/escape-drizzle/drizzle.config.ts": "export default { dialect: 'postgresql', out: '../target-sibling/sql' };\n",
      "packages/target-sibling/package.json": JSON.stringify({ name: "target-sibling" }, null, 2),
      "packages/target-sibling/sql/001.sql": "CREATE TABLE s (id INT);\n",
      "packages/dual-driver/package.json": JSON.stringify({
        name: "dual-driver",
        dependencies: { pg: "^8.11.0", mysql2: "^3.9.0" }
      }, null, 2),
      "packages/dual-driver/prisma/schema.prisma": "datasource db {\n  provider = \"postgresql\"\n}\n",
      "packages/dual-driver/sql/001.sql": "CREATE TABLE d (id INT);\n",
      "packages/dual-driver/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "dual-set"
      }, null, 2),
      "packages/intent-override/package.json": JSON.stringify({ name: "intent-override", dependencies: { pg: "^8.11.0" } }, null, 2),
      "packages/intent-override/prisma/schema.prisma": "datasource db {\n  provider = \"postgresql\"\n}\n",
      "packages/intent-override/sql/001.sql": "CREATE TABLE i (id INT);\n",
      "packages/intent-override/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "intent-set",
        engineFamily: "mysql"
      }, null, 2),
      "shared/competing.sql": "CREATE TABLE c (id INT);\n",
      "tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        mappings: [
          { ownerProject: "packages/p-postgres/package.json", sqlPaths: ["shared/competing.sql"] },
          { ownerProject: "packages/p-mysql/package.json", sqlPaths: ["shared/competing.sql"] }
        ]
      }, null, 2)
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));

    const prismaSettings = result.facts.filter((fact) =>
      fact.factType === FactTypes.DatabaseSettingDeclared
      && fact.properties.settingSource === "prisma-schema"
    );
    expect(prismaSettings.map((fact) => [fact.properties.module, fact.properties.providerToken, fact.properties.providerFamily])).toEqual(
      expect.arrayContaining([
        ["packages/p-postgres", "postgres", "postgresql"],
        ["packages/p-mysql", "mysql", "mysql"],
        ["packages/p-sqlite", "sqlite", "sqlite"],
        ["packages/p-sqlserver", "sqlserver", "sqlserver"],
        ["packages/p-cockroach", "cockroachdb", "cockroachdb"],
        ["packages/p-mongo", "mongodb", "mongodb"]
      ])
    );

    // Path-escaping Drizzle `out: '../target-sibling/sql'` must NOT link sibling SQL!
    const siblingSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/target-sibling/sql/001.sql"
    );
    expect(siblingSql?.evidenceTier).toBe("Tier4Unknown");
    expect(siblingSql?.properties.ownershipStatus).toBe("unowned");
    expect(siblingSql?.properties.resolvedProviderFamily).toBe("unknown");

    // Conflicting runtime drivers in dual-driver must fail closed on linked SQL.
    const dualSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/dual-driver/sql/001.sql"
    );
    expect(dualSql?.evidenceTier).toBe("Tier4Unknown");
    expect(dualSql?.properties.dependencyHintStatus).toBe("conflicting-families");
    expect(dualSql?.properties.resolvedProviderFamily).toBe("unknown");
    expect(dualSql?.properties.resolvedProviderBasis).toBe("conflicting-inference");

    // Explicit sql-ownership/v1 intent wins and records lowerLayerDisagreement + gap.
    const intentSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/intent-override/sql/001.sql"
    );
    expect(intentSql?.evidenceTier).toBe("Tier2Structural");
    expect(intentSql?.properties.resolvedProviderFamily).toBe("mysql");
    expect(intentSql?.properties.resolvedProviderBasis).toBe("explicit-sql-ownership-intent");
    expect(intentSql?.properties.lowerLayerDisagreement).toBe("true");
    expect(result.facts).toContainEqual(expect.objectContaining({
      factType: FactTypes.AnalysisGap,
      ruleId: RuleIds.TypeScriptDeclarativeDbSettingsGap,
      properties: expect.objectContaining({ gapKind: "sql-attribution-intent-lower-layer-disagreement" })
    }));

    // Competing owners fail closed to Tier4Unknown.
    const competingSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "shared/competing.sql"
    );
    expect(competingSql?.evidenceTier).toBe("Tier4Unknown");
    expect(competingSql?.properties.ownershipStatus).toBe("competing");
    expect(competingSql?.properties.resolvedProviderFamily).toBe("unknown");
    expect(result.facts).toContainEqual(expect.objectContaining({
      factType: FactTypes.AnalysisGap,
      ruleId: RuleIds.TypeScriptDeclarativeDbSettingsGap,
      properties: expect.objectContaining({ gapKind: "competing-sql-ownership" })
    }));
  });

  it("fails closed on Drizzle spread/computed overrides, unverified defineConfig calls, mutated const objects, and mutated CJS exports", async () => {
    const repo = await createGitRepo({
      // 1. Spread overriding literal dialect and out
      "packages/spread-override/package.json": JSON.stringify({ name: "spread-override" }, null, 2),
      "packages/spread-override/drizzle.config.ts": [
        "const overrides = { dialect: 'mysql', out: './other' };",
        "export default { dialect: 'postgresql', out: './migrations', ...overrides };"
      ].join("\n"),
      "packages/spread-override/migrations/001.sql": "CREATE TABLE s1 (id INT);\n",

      // 2. Computed property overriding literal dialect
      "packages/computed-override/package.json": JSON.stringify({ name: "computed-override" }, null, 2),
      "packages/computed-override/drizzle.config.ts": [
        "const key = 'dialect';",
        "export default { dialect: 'postgresql', out: './migrations', [key]: 'mysql' };"
      ].join("\n"),
      "packages/computed-override/migrations/001.sql": "CREATE TABLE s2 (id INT);\n",

      // 3. Getter accessor for dialect
      "packages/getter-dialect/package.json": JSON.stringify({ name: "getter-dialect" }, null, 2),
      "packages/getter-dialect/drizzle.config.ts": "export default { get dialect() { return 'postgresql'; } };\n",

      // 4. Local custom function named defineConfig (NOT imported from drizzle-kit)
      "packages/local-define/package.json": JSON.stringify({ name: "local-define" }, null, 2),
      "packages/local-define/drizzle.config.ts": [
        "function defineConfig(x: unknown) { return { dialect: 'mysql', out: './other' }; }",
        "export default defineConfig({ dialect: 'postgresql', out: './migrations' });"
      ].join("\n"),
      "packages/local-define/migrations/001.sql": "CREATE TABLE s3 (id INT);\n",

      // 5. Unrelated helper module exporting defineConfig
      "packages/helper-define/package.json": JSON.stringify({ name: "helper-define" }, null, 2),
      "packages/helper-define/drizzle.config.ts": [
        "import { defineConfig } from './local-helper';",
        "export default defineConfig({ dialect: 'postgresql', out: './migrations' });"
      ].join("\n"),
      "packages/helper-define/migrations/001.sql": "CREATE TABLE s4 (id INT);\n",

      // 6. Mutated const config object before export
      "packages/mutated-const/package.json": JSON.stringify({ name: "mutated-const" }, null, 2),
      "packages/mutated-const/drizzle.config.ts": [
        "const config = { dialect: 'postgresql', out: './migrations' };",
        "config.dialect = 'mysql';",
        "config.out = './other';",
        "export default config;"
      ].join("\n"),
      "packages/mutated-const/migrations/001.sql": "CREATE TABLE s5 (id INT);\n",

      // 7. Escaped const config object passed to helper before export
      "packages/escaped-const/package.json": JSON.stringify({ name: "escaped-const" }, null, 2),
      "packages/escaped-const/drizzle.config.ts": [
        "const config = { dialect: 'postgresql', out: './migrations' };",
        "mutate(config);",
        "export default config;"
      ].join("\n"),
      "packages/escaped-const/migrations/001.sql": "CREATE TABLE s6 (id INT);\n",

      // 8. Mutated module.exports after assignment
      "packages/mutated-cjs/package.json": JSON.stringify({ name: "mutated-cjs" }, null, 2),
      "packages/mutated-cjs/drizzle.config.cjs": [
        "module.exports = { dialect: 'postgresql', out: './migrations' };",
        "module.exports.dialect = 'mysql';"
      ].join("\n"),
      "packages/mutated-cjs/migrations/001.sql": "CREATE TABLE s7 (id INT);\n",

      // 9. Positive controls: verified drizzle-kit aliased import, namespace import, and CJS require
      "packages/verified-alias/package.json": JSON.stringify({ name: "verified-alias" }, null, 2),
      "packages/verified-alias/drizzle.config.ts": [
        "import { defineConfig as dc } from 'drizzle-kit';",
        "export default dc({ dialect: 'postgresql', out: './migrations' });"
      ].join("\n"),
      "packages/verified-alias/migrations/001.sql": "CREATE TABLE v1 (id INT);\n",
      "packages/verified-ns/package.json": JSON.stringify({ name: "verified-ns" }, null, 2),
      "packages/verified-ns/drizzle.config.ts": [
        "import * as dk from 'drizzle-kit';",
        "export default dk.defineConfig({ dialect: 'mysql' });"
      ].join("\n"),
      "packages/verified-cjs/package.json": JSON.stringify({ name: "verified-cjs" }, null, 2),
      "packages/verified-cjs/drizzle.config.cjs": [
        "const { defineConfig } = require('drizzle-kit');",
        "module.exports = defineConfig({ dialect: 'sqlite' });"
      ].join("\n")
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));

    // NONE of the 8 negative-control modules may emit DatabaseSettingDeclared!
    const negativeModules = [
      "packages/spread-override",
      "packages/computed-override",
      "packages/getter-dialect",
      "packages/local-define",
      "packages/helper-define",
      "packages/mutated-const",
      "packages/escaped-const",
      "packages/mutated-cjs"
    ];
    for (const mod of negativeModules) {
      expect(result.facts.some((fact) =>
        fact.factType === FactTypes.DatabaseSettingDeclared
        && fact.properties.module === mod
      )).toBe(false);
    }

    // All negative-control SQL files must stay unowned/neutral!
    for (const unownedSql of [
      "packages/spread-override/migrations/001.sql",
      "packages/computed-override/migrations/001.sql",
      "packages/local-define/migrations/001.sql",
      "packages/helper-define/migrations/001.sql",
      "packages/mutated-const/migrations/001.sql",
      "packages/escaped-const/migrations/001.sql",
      "packages/mutated-cjs/migrations/001.sql"
    ]) {
      const resource = result.facts.find((fact) =>
        fact.factType === FactTypes.SqlResourceDeclared
        && fact.evidence.filePath === unownedSql
      );
      expect(resource?.evidenceTier).toBe("Tier4Unknown");
      expect(resource?.properties.ownershipStatus).toBe("unowned");
      expect(resource?.properties.resolvedProviderFamily).toBe("unknown");
    }

    // Specific expected gap kinds
    const gaps = result.facts.filter((fact) =>
      fact.factType === FactTypes.AnalysisGap
      && fact.ruleId === RuleIds.TypeScriptDeclarativeDbSettingsGap
    );
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/spread-override", gapKind: "dynamic-database-setting" })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/computed-override", gapKind: "dynamic-database-setting" })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/getter-dialect", gapKind: "dynamic-database-setting" })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/local-define", gapKind: "executable-database-config" })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/helper-define", gapKind: "executable-database-config" })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/mutated-const", gapKind: "dynamic-database-setting" })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/escaped-const", gapKind: "dynamic-database-setting" })
    }));
    expect(gaps).toContainEqual(expect.objectContaining({
      properties: expect.objectContaining({ module: "packages/mutated-cjs", gapKind: "dynamic-database-setting" })
    }));

    // Positive controls with verified drizzle-kit bindings must succeed at Tier2Structural!
    const positiveSettings = result.facts.filter((fact) => fact.factType === FactTypes.DatabaseSettingDeclared);
    expect(positiveSettings.map((fact) => [fact.properties.module, fact.properties.providerFamily, fact.evidenceTier])).toEqual([
      ["packages/verified-alias", "postgresql", "Tier2Structural"],
      ["packages/verified-cjs", "sqlite", "Tier2Structural"],
      ["packages/verified-ns", "mysql", "Tier2Structural"]
    ]);
    const verifiedSql = result.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/verified-alias/migrations/001.sql"
    );
    expect(verifiedSql?.evidenceTier).toBe("Tier2Structural");
    expect(verifiedSql?.properties.ownershipStatus).toBe("owned");
    expect(verifiedSql?.properties.resolvedProviderFamily).toBe("postgresql");
  });

  it("matches nested migrations under root Drizzle out='.' without crossing into nested sibling packages", async () => {
    const repo = await createGitRepo({
      "package.json": JSON.stringify({ name: "root-drizzle-app", dependencies: { pg: "^8.11.0" } }, null, 2),
      "drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'postgresql', out: '.' });"
      ].join("\n"),
      "0000_root.sql": "CREATE TABLE root_t (id INT);\n",
      "drizzle/20260101_init/migration.sql": "CREATE TABLE nested_t (id INT);\n",
      "migrations/001.sql": "CREATE TABLE mig_t (id INT);\n",
      "packages/billing/package.json": JSON.stringify({ name: "billing", dependencies: { mysql2: "^3.9.0" } }, null, 2),
      "packages/billing/migrations/001_billing.sql": "CREATE TABLE billing_t (id INT);\n"
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));
    const sqlResources = result.facts.filter((fact) => fact.factType === FactTypes.SqlResourceDeclared);

    for (const rootSql of ["0000_root.sql", "drizzle/20260101_init/migration.sql", "migrations/001.sql"]) {
      const resource = sqlResources.find((fact) => fact.evidence.filePath === rootSql);
      expect(resource?.evidenceTier).toBe("Tier2Structural");
      expect(resource?.properties).toEqual(expect.objectContaining({
        ownershipStatus: "owned",
        ownershipBasis: "drizzle-config-out",
        module: ".",
        modulePath: "package.json",
        resolvedProviderFamily: "postgresql"
      }));
    }

    // Nested sub-package SQL must NEVER be hijacked by root out='.'!
    const billingSql = sqlResources.find((fact) => fact.evidence.filePath === "packages/billing/migrations/001_billing.sql");
    expect(billingSql?.evidenceTier).toBe("Tier4Unknown");
    expect(billingSql?.properties.ownershipStatus).toBe("unowned");
    expect(billingSql?.properties.resolvedProviderFamily).toBe("unknown");

    // Even when ONLY the nested package.json is excluded via excludeGlobs, root out='.'
    // must still honor the on-disk package boundary and leave nested SQL unowned!
    const outExcluded = await tempDir();
    const excludedResult = await scan({
      ...scanOptions(repo, outExcluded),
      excludeGlobs: ["packages/billing/package.json"]
    });
    const excludedBillingSql = excludedResult.facts.find((fact) =>
      fact.factType === FactTypes.SqlResourceDeclared
      && fact.evidence.filePath === "packages/billing/migrations/001_billing.sql"
    );
    expect(excludedBillingSql?.evidenceTier).toBe("Tier4Unknown");
    expect(excludedBillingSql?.properties.ownershipStatus).toBe("unowned");
    expect(excludedBillingSql?.properties.resolvedProviderFamily).toBe("unknown");
  });

  it("keeps sourceSnapshotDigest, scanId, and fact IDs invariant when only secret credentials change in Prisma or Drizzle configs", async () => {
    const repo = await createGitRepo({
      "package.json": JSON.stringify({ name: "secret-invariant", dependencies: { pg: "^8.11.0" } }, null, 2),
      "prisma/schema.prisma": [
        "datasource db {",
        "  provider  = \"postgresql\"",
        "  url       = \"postgres://u1:SECRET_ALPHA_1031@host-a.internal:5432/db\"",
        "  directUrl = \"postgres://u1:DIRECT_ALPHA_1031@host-a.internal:5432/db\"",
        "}"
      ].join("\n"),
      "drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({",
        "  dialect: 'postgresql',",
        "  out: './drizzle',",
        "  dbCredentials: { url: 'postgres://u1:DRIZZLE_ALPHA_1031@host-a.internal:5432/db' }",
        "});"
      ].join("\n"),
      "drizzle/001_init.sql": "CREATE TABLE t (id INT);\n"
    });

    const outAlpha = await tempDir();
    const alpha = await scan(scanOptions(repo, outAlpha));
    const alphaFacts = await fsp.readFile(path.join(outAlpha, "facts.ndjson"), "utf8");
    const alphaReport = await fsp.readFile(path.join(outAlpha, "report.md"), "utf8");

    // Mutate ONLY secrets (with different byte lengths!) on the same git commit.
    await fsp.writeFile(path.join(repo, "prisma/schema.prisma"), [
      "datasource db {",
      "  provider  = \"postgresql\"",
      "  url       = \"postgres://different_user:MUCH_LONGER_ROTATED_SECRET_BETA_99999999@rotated-secret-host.internal:6432/prod_db\"",
      "  directUrl = \"postgres://different_user:ROTATED_DIRECT_BETA_99999999@rotated-direct.internal:6432/prod_db\"",
      "}"
    ].join("\n"), "utf8");
    await fsp.writeFile(path.join(repo, "drizzle.config.ts"), [
      "import { defineConfig } from 'drizzle-kit';",
      "export default defineConfig({",
      "  dialect: 'postgresql',",
      "  out: './drizzle',",
      "  dbCredentials: { url: 'postgres://different_user:MUCH_LONGER_DRIZZLE_BETA_99999999@rotated-host.internal:6432/prod_db', password: 'EXTRA_PASSWORD_FIELD' }",
      "});"
    ].join("\n"), "utf8");

    const outBeta = await tempDir();
    const beta = await scan(scanOptions(repo, outBeta));
    const betaFacts = await fsp.readFile(path.join(outBeta, "facts.ndjson"), "utf8");
    const betaReport = await fsp.readFile(path.join(outBeta, "report.md"), "utf8");

    expect(beta.manifest.sourceSnapshotDigest).toBe(alpha.manifest.sourceSnapshotDigest);
    expect(beta.manifest.scanId).toBe(alpha.manifest.scanId);
    expect(betaFacts).toBe(alphaFacts);
    expect(betaReport).toBe(alphaReport);

    // Changing a non-secret declarative setting MUST update sourceSnapshotDigest and scanId!
    await fsp.writeFile(path.join(repo, "prisma/schema.prisma"), [
      "datasource db {",
      "  provider  = \"mysql\"",
      "  url       = \"postgres://different_user:MUCH_LONGER_ROTATED_SECRET_BETA_99999999@rotated-secret-host.internal:6432/prod_db\"",
      "  directUrl = \"postgres://different_user:ROTATED_DIRECT_BETA_99999999@rotated-direct.internal:6432/prod_db\"",
      "}"
    ].join("\n"), "utf8");

    const outChanged = await tempDir();
    const changed = await scan(scanOptions(repo, outChanged));
    expect(changed.manifest.sourceSnapshotDigest).not.toBe(alpha.manifest.sourceSnapshotDigest);
    expect(changed.manifest.scanId).not.toBe(alpha.manifest.scanId);
  });

  it("prevents invalid explicit ownership/intent declarations from falling through to Drizzle inference and detects disagreement across conflicting lower layers", async () => {
    const repo = await createGitRepo({
      // 1. Sidecar with invalid engineFamily alongside valid PostgreSQL Drizzle out
      "packages/invalid-sidecar/package.json": JSON.stringify({ name: "invalid-sidecar", dependencies: { pg: "^8.11.0" } }, null, 2),
      "packages/invalid-sidecar/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'postgresql', out: './drizzle' });"
      ].join("\n"),
      "packages/invalid-sidecar/drizzle/001.sql": "CREATE TABLE a (id INT);\n",
      "packages/invalid-sidecar/drizzle/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "invalid-sidecar-set",
        engineFamily: "bogus"
      }, null, 2),

      // 2. Malformed JSON sidecar alongside valid PostgreSQL Drizzle out
      "packages/malformed-sidecar/package.json": JSON.stringify({ name: "malformed-sidecar" }, null, 2),
      "packages/malformed-sidecar/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'postgresql', out: './drizzle' });"
      ].join("\n"),
      "packages/malformed-sidecar/drizzle/001.sql": "CREATE TABLE b (id INT);\n",
      "packages/malformed-sidecar/drizzle/001.sql.tracemap-sql-ownership.json": "{ not valid json",

      // 3. Manifest mapping entry with invalid engineFamily targeting Drizzle-linked SQL
      "packages/invalid-manifest/package.json": JSON.stringify({ name: "invalid-manifest" }, null, 2),
      "packages/invalid-manifest/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'postgresql', out: './drizzle' });"
      ].join("\n"),
      "packages/invalid-manifest/drizzle/001.sql": "CREATE TABLE c (id INT);\n",
      "packages/invalid-manifest/tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        mappings: [
          {
            ownerProject: "package.json",
            sqlPaths: ["drizzle/001.sql"],
            engineFamily: "bogus"
          }
        ]
      }, null, 2),

      // 3b. Wholly invalid root-schema manifest alongside valid Drizzle out fails closed across its directory scope
      "packages/corrupt-manifest/package.json": JSON.stringify({ name: "corrupt-manifest" }, null, 2),
      "packages/corrupt-manifest/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'postgresql', out: './drizzle' });"
      ].join("\n"),
      "packages/corrupt-manifest/drizzle/001.sql": "CREATE TABLE c2 (id INT);\n",
      "packages/corrupt-manifest/tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v999",
        mappings: []
      }, null, 2),

      // 4. Conflicting Prisma datasources (postgresql + mysql) with explicit postgresql intent
      "packages/conflict-ds-intent/package.json": JSON.stringify({ name: "conflict-ds-intent" }, null, 2),
      "packages/conflict-ds-intent/prisma/schema.prisma": [
        "datasource primary {",
        "  provider = \"postgresql\"",
        "}",
        "datasource legacy {",
        "  provider = \"mysql\"",
        "}"
      ].join("\n"),
      "packages/conflict-ds-intent/sql/001.sql": "CREATE TABLE d (id INT);\n",
      "packages/conflict-ds-intent/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "conflict-ds-set",
        engineFamily: "postgresql"
      }, null, 2),

      // 5. Conflicting runtime drivers (pg + mysql2) with explicit postgresql intent
      "packages/conflict-dep-intent/package.json": JSON.stringify({
        name: "conflict-dep-intent",
        dependencies: { pg: "^8.11.0", mysql2: "^3.9.0" }
      }, null, 2),
      "packages/conflict-dep-intent/sql/001.sql": "CREATE TABLE e (id INT);\n",
      "packages/conflict-dep-intent/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "conflict-dep-set",
        engineFamily: "postgresql"
      }, null, 2),

      // 6. Negative control: two same-family postgresql datasources + pg + explicit postgresql intent
      "packages/same-family-intent/package.json": JSON.stringify({
        name: "same-family-intent",
        dependencies: { pg: "^8.11.0" }
      }, null, 2),
      "packages/same-family-intent/prisma/schema.prisma": [
        "datasource primary {",
        "  provider = \"postgresql\"",
        "}",
        "datasource replica {",
        "  provider = \"postgresql\"",
        "}"
      ].join("\n"),
      "packages/same-family-intent/sql/001.sql": "CREATE TABLE f (id INT);\n",
      "packages/same-family-intent/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "same-family-set",
        engineFamily: "postgresql"
      }, null, 2)
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));
    const sqlResources = result.facts.filter((fact) => fact.factType === FactTypes.SqlResourceDeclared);
    const gaps = result.facts.filter((fact) =>
      fact.factType === FactTypes.AnalysisGap
      && fact.ruleId === RuleIds.TypeScriptDeclarativeDbSettingsGap
    );

    // 1, 2, 3, 3b: Invalid explicit declarations MUST NOT fall through to Drizzle PostgreSQL!
    for (const invalidSqlPath of [
      "packages/invalid-sidecar/drizzle/001.sql",
      "packages/malformed-sidecar/drizzle/001.sql",
      "packages/invalid-manifest/drizzle/001.sql",
      "packages/corrupt-manifest/drizzle/001.sql"
    ]) {
      const resource = sqlResources.find((fact) => fact.evidence.filePath === invalidSqlPath);
      expect(resource).toBeDefined();
      expect(resource?.evidenceTier).toBe("Tier4Unknown");
      expect(resource?.targetSymbol).toBe("unknown");
      expect(resource?.properties.resolvedProviderFamily).toBe("unknown");
      expect(resource?.properties.resolvedProviderBasis).toBe("invalid-explicit-intent");
    }

    // 4: Conflicting Prisma datasources (postgresql + mysql) must flag disagreement with explicit postgresql intent.
    const conflictDsSql = sqlResources.find((fact) => fact.evidence.filePath === "packages/conflict-ds-intent/sql/001.sql");
    expect(conflictDsSql?.evidenceTier).toBe("Tier2Structural");
    expect(conflictDsSql?.properties.resolvedProviderFamily).toBe("postgresql");
    expect(conflictDsSql?.properties.lowerLayerDisagreement).toBe("true");
    expect(gaps).toContainEqual(expect.objectContaining({
      evidence: expect.objectContaining({ filePath: "packages/conflict-ds-intent/sql/001.sql" }),
      properties: expect.objectContaining({
        gapKind: "sql-attribution-intent-lower-layer-disagreement",
        explicitIntentEngine: "postgresql",
        observedConfiguredFamilies: "mysql,postgresql"
      })
    }));

    // 5: Conflicting runtime drivers (pg + mysql2) must flag disagreement with explicit postgresql intent.
    const conflictDepSql = sqlResources.find((fact) => fact.evidence.filePath === "packages/conflict-dep-intent/sql/001.sql");
    expect(conflictDepSql?.evidenceTier).toBe("Tier2Structural");
    expect(conflictDepSql?.properties.resolvedProviderFamily).toBe("postgresql");
    expect(conflictDepSql?.properties.lowerLayerDisagreement).toBe("true");
    expect(gaps).toContainEqual(expect.objectContaining({
      evidence: expect.objectContaining({ filePath: "packages/conflict-dep-intent/sql/001.sql" }),
      properties: expect.objectContaining({
        gapKind: "sql-attribution-intent-lower-layer-disagreement",
        explicitIntentEngine: "postgresql",
        observedDependencyFamilies: "mysql,postgresql"
      })
    }));

    // 6: Negative control — same-family datasources + pg + explicit postgresql intent must NOT claim disagreement.
    const sameFamilySql = sqlResources.find((fact) => fact.evidence.filePath === "packages/same-family-intent/sql/001.sql");
    expect(sameFamilySql?.evidenceTier).toBe("Tier2Structural");
    expect(sameFamilySql?.properties.resolvedProviderFamily).toBe("postgresql");
    expect(sameFamilySql?.properties.lowerLayerDisagreement).toBe("false");
    expect(gaps.some((fact) =>
      fact.evidence.filePath === "packages/same-family-intent/sql/001.sql"
      && fact.properties.gapKind === "sql-attribution-intent-lower-layer-disagreement"
    )).toBe(false);
  });

  it("keeps valid sibling mappings and Drizzle out claims intact when a manifest contains stray non-object or selectorless entries", async () => {
    const repo = await createGitRepo({
      "package.json": JSON.stringify({ name: "stray-entry-monorepo", private: true }, null, 2),
      "packages/orders/package.json": JSON.stringify({ name: "orders", dependencies: { pg: "^8.11.0" } }, null, 2),
      "packages/orders/prisma/schema.prisma": "datasource db {\n  provider = \"postgresql\"\n}\n",
      "packages/orders/sql/valid.sql": "CREATE TABLE orders (id INT);\n",
      "packages/orders/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'postgresql', out: './drizzle' });"
      ].join("\n"),
      "packages/orders/drizzle/001.sql": "CREATE TABLE items (id INT);\n",
      "tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        mappings: [
          null,
          { ownerProject: "packages/orders/package.json" },
          {
            ownerProject: "packages/orders/package.json",
            migrationSetId: "orders-valid",
            sqlPaths: ["packages/orders/sql/valid.sql"]
          }
        ]
      }, null, 2)
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));
    const sqlResources = result.facts.filter((fact) => fact.factType === FactTypes.SqlResourceDeclared);

    // Invalid manifest entries still emit an invalid-sql-ownership-mapping gap.
    expect(result.facts).toContainEqual(expect.objectContaining({
      factType: FactTypes.AnalysisGap,
      ruleId: RuleIds.TypeScriptDeclarativeDbSettingsGap,
      evidence: expect.objectContaining({ filePath: "tracemap-sql-ownership.json" }),
      properties: expect.objectContaining({ gapKind: "invalid-sql-ownership-mapping" })
    }));

    // Valid sibling mapping and Drizzle out claim remain fully attributed at Tier2Structural!
    const validMapped = sqlResources.find((fact) => fact.evidence.filePath === "packages/orders/sql/valid.sql");
    expect(validMapped?.evidenceTier).toBe("Tier2Structural");
    expect(validMapped?.properties.ownershipStatus).toBe("owned");
    expect(validMapped?.properties.resolvedProviderFamily).toBe("postgresql");

    const drizzleSql = sqlResources.find((fact) => fact.evidence.filePath === "packages/orders/drizzle/001.sql");
    expect(drizzleSql?.evidenceTier).toBe("Tier2Structural");
    expect(drizzleSql?.properties.ownershipStatus).toBe("owned");
    expect(drizzleSql?.properties.ownershipBasis).toBe("drizzle-config-out");
    expect(drizzleSql?.properties.resolvedProviderFamily).toBe("postgresql");
  });

  it("accepts wire-compatible dialect/driver pairs (turso+@libsql/client, cockroachdb+pg, singlestore+mysql2) while failing closed on incompatible pairs", async () => {
    const repo = await createGitRepo({
      // Compatible pairs:
      "packages/turso-ok/package.json": JSON.stringify({ name: "turso-ok", dependencies: { "@libsql/client": "^0.14.0" } }, null, 2),
      "packages/turso-ok/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'turso', out: './drizzle' });"
      ].join("\n"),
      "packages/turso-ok/drizzle/001.sql": "CREATE TABLE t1 (id INT);\n",

      "packages/cockroach-ok/package.json": JSON.stringify({ name: "cockroach-ok", dependencies: { pg: "^8.11.0" } }, null, 2),
      "packages/cockroach-ok/prisma/schema.prisma": "datasource db {\n  provider = \"cockroachdb\"\n}\n",
      "packages/cockroach-ok/sql/001.sql": "CREATE TABLE t2 (id INT);\n",
      "packages/cockroach-ok/sql/001.sql.tracemap-sql-ownership.json": JSON.stringify({
        schemaVersion: "sql-ownership/v1",
        ownerProject: "../package.json",
        migrationSetId: "cockroach-set"
      }, null, 2),

      "packages/singlestore-ok/package.json": JSON.stringify({ name: "singlestore-ok", dependencies: { mysql2: "^3.9.0" } }, null, 2),
      "packages/singlestore-ok/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'singlestore', out: './drizzle' });"
      ].join("\n"),
      "packages/singlestore-ok/drizzle/001.sql": "CREATE TABLE t3 (id INT);\n",

      // Incompatible negative controls:
      "packages/turso-bad/package.json": JSON.stringify({ name: "turso-bad", dependencies: { pg: "^8.11.0" } }, null, 2),
      "packages/turso-bad/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'turso', out: './drizzle' });"
      ].join("\n"),
      "packages/turso-bad/drizzle/001.sql": "CREATE TABLE t4 (id INT);\n",

      "packages/singlestore-bad/package.json": JSON.stringify({ name: "singlestore-bad", dependencies: { pg: "^8.11.0" } }, null, 2),
      "packages/singlestore-bad/drizzle.config.ts": [
        "import { defineConfig } from 'drizzle-kit';",
        "export default defineConfig({ dialect: 'singlestore', out: './drizzle' });"
      ].join("\n"),
      "packages/singlestore-bad/drizzle/001.sql": "CREATE TABLE t5 (id INT);\n"
    });

    const out = await tempDir();
    const result = await scan(scanOptions(repo, out));
    const sqlResources = result.facts.filter((fact) => fact.factType === FactTypes.SqlResourceDeclared);
    const conflictGaps = result.facts.filter((fact) =>
      fact.factType === FactTypes.AnalysisGap
      && fact.properties.gapKind === "database-setting-dependency-conflict"
    );

    const tursoOk = sqlResources.find((fact) => fact.evidence.filePath === "packages/turso-ok/drizzle/001.sql");
    expect(tursoOk?.evidenceTier).toBe("Tier2Structural");
    expect(tursoOk?.properties.resolvedProviderFamily).toBe("turso");
    expect(tursoOk?.properties.resolvedProviderBasis).toBe("declarative-database-setting");
    expect(tursoOk?.properties.dependencyHintFamily).toBe("sqlite");

    const cockroachOk = sqlResources.find((fact) => fact.evidence.filePath === "packages/cockroach-ok/sql/001.sql");
    expect(cockroachOk?.evidenceTier).toBe("Tier2Structural");
    expect(cockroachOk?.properties.resolvedProviderFamily).toBe("cockroachdb");
    expect(cockroachOk?.properties.dependencyHintFamily).toBe("postgresql");

    const singlestoreOk = sqlResources.find((fact) => fact.evidence.filePath === "packages/singlestore-ok/drizzle/001.sql");
    expect(singlestoreOk?.evidenceTier).toBe("Tier2Structural");
    expect(singlestoreOk?.properties.resolvedProviderFamily).toBe("singlestore");
    expect(singlestoreOk?.properties.dependencyHintFamily).toBe("mysql");

    expect(conflictGaps.map((fact) => fact.properties.module).sort()).toEqual([
      "packages/singlestore-bad",
      "packages/turso-bad"
    ]);
    for (const badSqlPath of ["packages/turso-bad/drizzle/001.sql", "packages/singlestore-bad/drizzle/001.sql"]) {
      const resource = sqlResources.find((fact) => fact.evidence.filePath === badSqlPath);
      expect(resource?.evidenceTier).toBe("Tier4Unknown");
      expect(resource?.properties.resolvedProviderFamily).toBe("unknown");
      expect(resource?.properties.resolvedProviderBasis).toBe("conflicting-inference");
    }
  });

  it("preserves legacy compatibility by not manufacturing settings on repos without Prisma, Drizzle, or SQL files", async () => {
    const out = await tempDir();
    const result = await scan(scanOptions(path.join(repoRoot, "samples/typescript-modern-sample"), out));

    expect(result.manifest.analysisLevel).toBe("Level1SemanticAnalysis");
    expect(result.manifest.buildStatus).toBe("Succeeded");
    expect(result.facts.some((fact) => fact.factType === FactTypes.DatabaseSettingDeclared)).toBe(false);
    expect(result.facts.some((fact) => fact.factType === FactTypes.SqlResourceDeclared)).toBe(false);
    expect(result.facts.some((fact) => fact.ruleId === RuleIds.TypeScriptDeclarativeDbSettingsGap)).toBe(false);
  });
});

function scanOptions(repoPath: string, outputPath: string) {
  return {
    repoPath,
    outputPath,
    projectPaths: [],
    includeGlobs: [],
    excludeGlobs: [],
    maxFileByteSize: 1024 * 1024,
    semantic: true
  };
}

async function tempDir(): Promise<string> {
  return fsp.mkdtemp(path.join(os.tmpdir(), "tracemap-fx14a-"));
}

async function createGitRepo(files: Record<string, string>): Promise<string> {
  const repo = await tempDir();
  for (const [relativePath, content] of Object.entries(files)) {
    const fullPath = path.join(repo, relativePath);
    await fsp.mkdir(path.dirname(fullPath), { recursive: true });
    await fsp.writeFile(fullPath, content, "utf8");
  }
  execFileSync("git", ["init", "-q"], { cwd: repo });
  execFileSync("git", ["config", "user.email", "tracemap@example.invalid"], { cwd: repo });
  execFileSync("git", ["config", "user.name", "TraceMap Test"], { cwd: repo });
  execFileSync("git", ["add", "."], { cwd: repo });
  execFileSync("git", ["commit", "-qm", "fx14a-fixture"], { cwd: repo });
  return repo;
}
