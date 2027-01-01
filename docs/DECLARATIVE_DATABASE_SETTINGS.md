# Secret-Safe Declarative Database Settings Across Adapters

TraceMap extracts **secret-safe, non-executable declarative database settings** and **neutral standalone SQL resource attribution** using a uniform cross-adapter fact contract (`#1031`). This complements [Static Project & Migration-Set Ownership Before Provider Attribution](STATIC_PROJECT_OWNERSHIP.md) (`#1029`) and keeps each adapter slice independently reviewable (TypeScript `FX-14a`, Python `FX-14b`, JVM `FX-13`, and Swift `FX-14c`).

## Non-Negotiable Secret-Safety & Execution Boundaries

Every adapter implementing this contract MUST enforce:

1. **Exact allowlisted non-secret tokens ONLY.** Only closed, documented literal provider/dialect tokens are admitted. Rejected literal values are NEVER echoed, logged, stored, or hashed (a misconfigured file may contain a connection string where a provider token belongs).
2. **No connection-string or URL inspection.** Connection strings, `url` / `directUrl` / `shadowDatabaseUrl`, `dbCredentials`, JDBC URLs, SQLAlchemy URLs, URL schemes/prefixes (`postgres://`, `mysql://`, etc.), credentials, hosts, ports, `.env` files, environment variable values, and secret-derived digests MUST NEVER be parsed, stored, logged, or hashed into any artifact (`facts.ndjson`, `index.sqlite`, `report.md`, `scan-manifest.json`, `logs/analyzer.log`, or `AnalysisGap` rows).
3. **No configuration execution.** JS/TS/Python/JVM/Swift configuration files are parsed strictly as bounded static ASTs or text; adapters MUST NEVER execute, import, `require()`, or evaluate scanned configuration files.
4. **No runtime selection claims.** Every emitted setting and SQL resource fact carries `runtimeUseProven="false"`, `useProven="false"`, and `parserSwitchAllowed="false"`.
5. **No dedicated non-PostgreSQL DDL parsing.** Attributing a SQL resource to `sqlite`, `mysql`, `sqlserver`, `oracle`, etc. is declaration/attribution metadata only and does not add dedicated SQLite DDL parsing (`#1021`) or execute SQL.

## Shared Cross-Adapter Fact Schema

All adapters emit the same three fact shapes using adapter-prefixed rule IDs:

| Role | Fact Type | Rule ID Pattern | Evidence Tier |
| --- | --- | --- | --- |
| Declarative setting | `DatabaseSettingDeclared` | `<adapter>.database.declarative-settings.v1` | `Tier2Structural` (exact allowlisted literal) or `Tier3SyntaxOrTextual` (weak syntax recovery) |
| Neutral standalone SQL resource | `SqlResourceDeclared` | `<adapter>.database.sql-resource.v1` | `Tier2Structural` / `Tier3SyntaxOrTextual` (explicitly linked & unambiguous) or `Tier4Unknown` (unowned, missing, ambiguous, conflicting) |
| Unresolved / invalid / conflict / failure | `AnalysisGap` | `<adapter>.database.declarative-settings.gap.v1` | `Tier4Unknown` |

### Required Preserved Metadata

Every `DatabaseSettingDeclared`, `SqlResourceDeclared`, and gap fact preserves:

- Envelope provenance: `repo`, `commitSha`, `evidence.filePath` (repo-relative), `evidence.startLine`, `evidence.endLine`, `evidence.snippetHash` (`null`), `evidence.extractorId`, `evidence.extractorVersion`, `ruleId`, `evidenceTier`.
- Core properties:
  - `adapter`: `"typescript"` | `"python"` | `"jvm"` | `"swift"`
  - `module`: owning package/module directory relative to repo root (or `"."` / `"unowned"`)
  - `modulePath`: repo-relative manifest/project file path (e.g. `packages/orders/package.json`) or `""`
  - `configurationKey`: stable declarative setting key (e.g. `datasource.db.provider`, `drizzle.dialect`, `django.databases.default.engine`, `spring.datasource.driver-class-name`)
  - `scope`: `"package"` | `"module"` | `"target"` | `"repository"` | `"unowned"`
  - `limitations`: bounded categorical limitation string
- Setting properties (`DatabaseSettingDeclared`):
  - `providerToken`: exact allowlisted literal token as declared
  - `providerFamily`: canonical allowlisted engine family (`postgresql`, `mysql`, `sqlite`, `sqlserver`, `cockroachdb`, `mongodb`, `turso`, `singlestore`, `gel`, `oracle`)
  - `settingSource`: adapter-specific static config source (e.g. `prisma-schema`, `drizzle-config`)
  - `runtimeUseProven`: `"false"`
  - `useProven`: `"false"`
  - `parserSwitchAllowed`: `"false"`
- Standalone SQL resource properties (`SqlResourceDeclared`):
  - `ownershipStatus`: `"owned"` | `"unowned"` | `"competing"`
  - `ownershipBasis`: explicit linkage basis (e.g. `explicit-sql-ownership-manifest`, `explicit-sql-ownership-sidecar`, `drizzle-config-out`, `unowned`, `competing`)
  - `migrationSetId`: explicit safe ID or deterministic hash of `(ownerModule, scopeDirectory, basis)` (or `"unowned"` / `"competing"`)
  - `explicitIntentEngine`: explicit `sql-ownership/v1` `engineFamily` or `"unknown"`
  - `configuredFamily`, `configuredFamilySource`, `configuredSettingKey`, `configuredSettingStatus`
  - `dependencyHintFamily`, `dependencyHintStatus`, optional `dependencyHintPackages`
  - `lowerLayerDisagreement`: `"true"` | `"false"`
  - `resolvedProviderFamily`: canonical allowlisted family or `"unknown"`
  - `resolvedProviderBasis`: `"explicit-sql-ownership-intent"` | `"invalid-explicit-intent"` | `"declarative-database-setting"` | `"scoped-dependency-hint"` | `"conflicting-inference"` | `"unknown"`
  - `runtimeUseProven`: `"false"`, `useProven`: `"false"`, `parserSwitchAllowed`: `"false"`

### Conflict & Fail-Closed Precedence Rules

1. **Unowned or competing SQL resources** stay `Tier4Unknown` with `resolvedProviderFamily="unknown"`, `configuredFamily="unknown"`, and `dependencyHintFamily="unknown"`. Directory proximity alone NEVER establishes ownership.
2. **Valid explicit `sql-ownership/v1` `engineFamily`** wins for an owned resource and records `lowerLayerDisagreement="true"` plus an `AnalysisGap` (`sql-attribution-intent-lower-layer-disagreement`) whenever any lower layer disagrees.
3. **Multiple datasources**, **conflicting declarative settings** within the same module, **dynamic/executable/unparseable settings**, **conflicting runtime driver dependencies**, or **declarative setting vs runtime dependency conflicts** fail closed to `Tier4Unknown` (`resolvedProviderFamily="unknown"`, `resolvedProviderBasis="conflicting-inference"`) with an explicit `AnalysisGap` and reduced coverage.

---

## Adapter Implementation Matrix

### 1. TypeScript Adapter (`FX-14a`, Implemented — `tracemap-typescript/0.3.0`, `typescript-declarative-db-settings/0.1.0`)

#### Standalone TypeScript SQL Coverage Inventory (Pre-Change Audit)

Before adding the neutral standalone SQL resource path (`typescript.database.sql-resource.v1`), `src/typescript/` handled SQL and database files as follows:

- `FileInventory.ts` inventoried `.sql` files as `kind="sql-migration"` (`file.inventory.v1`), but did not inventory `.prisma` files or `drizzle.config.{mjs,cjs}`.
- `IntegrationExtractor.ts` extracted **inline** SQL string literals and tagged templates (`query`, `execute`, `raw`, `executeRaw`, `$queryRaw`, `$executeRaw`, `sql\`...\``) under `typescript.integration.sql.v1`, plus Prisma client method calls (`prisma.*.findMany`, etc.) under `typescript.integration.database.v1` and `typescript.integration.querypattern.v1`.
- `Base44EvidenceExtractor.ts` inspected `.sql` files ONLY under Base44 migration paths when a Base44 SDK/function/boundary signal existed (`Base44MigrationSurface`).
- Standalone `.sql` files outside Base44 emitted ONLY `FileInventoried` with no ownership or provider attribution.
- `TypeScriptSyntaxExtractor.ts` and `TypeScriptSemanticExtractor.ts` previously hashed object literals and call arguments in `drizzle.config.ts`, which could emit secret-derived `expressionHash`/`snippetHash`/`argumentExpressionHash` digests for `dbCredentials`.

With `tracemap-typescript/0.3.0`:

- `.prisma` files (`kind="prisma-schema"`) and `drizzle.config.{ts,js,mjs,cjs}` (`kind="drizzle-config"`) are inventoried explicitly.
- `drizzle-config` files are excluded from application syntax/semantic/integration/Base44 hashing passes so `dbCredentials` can NEVER produce secret-derived hashes.
- `DeclarativeDatabaseSettingsExtractor.ts` parses Prisma schemas and static Drizzle ASTs and emits neutral `SqlResourceDeclared` facts for every standalone `.sql` file.

#### TypeScript Closed Allowlists

- **Prisma `datasource.<name>.provider` (`PRISMA_PROVIDER_ALLOWLIST`):**
  - `postgresql` -> `postgresql`
  - `postgres` -> `postgresql`
  - `mysql` -> `mysql`
  - `sqlite` -> `sqlite`
  - `sqlserver` -> `sqlserver`
  - `cockroachdb` -> `cockroachdb`
  - `mongodb` -> `mongodb`
- **Drizzle `drizzle.config.{ts,js,mjs,cjs}` `dialect` (`DRIZZLE_DIALECT_ALLOWLIST`):**
  - `postgresql` -> `postgresql`
  - `mysql` -> `mysql`
  - `sqlite` -> `sqlite`
  - `turso` -> `turso`
  - `singlestore` -> `singlestore`
  - `gel` -> `gel`
- **Package-local direct runtime `dependencies` driver hints (`NPM_PROVIDER_PACKAGES`):**
  - `postgresql`: `pg`, `postgres`, `@neondatabase/serverless`, `@vercel/postgres`, `pg-promise`, `slonik`, `kysely-postgres-js`
  - `mysql`: `mysql2`, `mysql`, `mariadb`, `@planetscale/database`
  - `sqlite`: `better-sqlite3`, `sqlite3`, `@libsql/client`, `sql.js`
  - `sqlserver`: `mssql`, `tedious`
  - `mongodb`: `mongodb`, `mongoose`
  - Multi-engine ORMs (`@prisma/client`, `prisma`, `drizzle-orm`, `knex`, `typeorm`, `sequelize`, `kysely`), `devDependencies`, `peerDependencies`, `optionalDependencies`, `package-lock.json` entries, and sibling packages NEVER establish a production provider hint.
  - Wire-compatible dialect/driver pairs are treated as consistent without overwriting the declared provider token or family: `turso` with `sqlite` (`@libsql/client`), `cockroachdb` with `postgresql` (`pg`), and `singlestore` with `mysql` (`mysql2`). Incompatible pairs (for example `turso` + `pg` or `postgresql` + `mysql2`) fail closed as conflicts.

#### TypeScript Explicit SQL Linkage

Standalone `.sql` files receive `ownershipStatus="owned"` ONLY via:

1. Explicit `sql-ownership/v1` manifests (`tracemap-sql-ownership.json`) or per-file sidecars (`<script>.sql.tracemap-sql-ownership.json`) targeting an inventoried `package.json`, OR
2. A static literal relative `out` directory in `drizzle.config.{ts,js,mjs,cjs}` bounded strictly inside the owning package directory.

Unmapped `.sql` files — even when placed inside a package directory — stay `ownershipStatus="unowned"` and `resolvedProviderFamily="unknown"` at `Tier4Unknown`.

---

### 2. Follow-Up Adapter Slices (One Adapter Per Review)

Future PRs plug into this exact schema without changing fact types or required properties:

- **Python (`FX-14b`, coordinated with `#1028`):**
  - `adapter="python"`, rules `python.database.declarative-settings.v1`, `python.database.sql-resource.v1`, `python.database.declarative-settings.gap.v1`.
  - Extracts static literal Django `DATABASES['<alias>']['ENGINE']` allowlisted tokens (`configurationKey="django.databases.<alias>.engine"`) while isolating dev/test requirement files and never inspecting SQLAlchemy/psycopg URLs or prefixes.
- **JVM (`FX-13`, coordinated with `#1027`):**
  - `adapter="jvm"`, rules `jvm.database.declarative-settings.v1`, `jvm.database.sql-resource.v1`, `jvm.database.declarative-settings.gap.v1`.
  - Extracts module-local literal JDBC driver class names and ORM dialect tokens without inspecting `jdbc:*` URLs or prefixes.
- **Swift (`FX-14c`):**
  - `adapter="swift"`, rules `swift.database.declarative-settings.v1`, `swift.database.sql-resource.v1`, `swift.database.declarative-settings.gap.v1`.
  - Keeps Swift Vapor SQL resources neutral (`Tier4Unknown`) whenever target-specific declarative evidence is absent.

## Historical & Mixed-Version Compatibility

- Legacy indexes produced by `tracemap-typescript/0.1.0` or `tracemap-typescript/0.2.0` retain all original rows and hashes and never manufacture `DatabaseSettingDeclared` or `SqlResourceDeclared` facts on read or combine.
- Repositories with no Prisma schemas, Drizzle configs, ownership manifests, or standalone `.sql` files emit zero declarative database setting facts and preserve existing `analysisLevel` and `buildStatus`.
