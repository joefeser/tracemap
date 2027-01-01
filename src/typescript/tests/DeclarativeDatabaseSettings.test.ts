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
