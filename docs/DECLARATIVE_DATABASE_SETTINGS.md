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

### 2. Python Adapter (`FX-14b`, Implemented — `python-adapter/0.6.0`, `python-declarative-db-settings/0.1.0`)

- Rules: `python.database.declarative-settings.v1`, `python.database.sql-resource.v1`, `python.database.declarative-settings.gap.v1` (`adapter="python"`).
- **Django `DATABASES['<alias>']['ENGINE']` (`DJANGO_ENGINE_ALLOWLIST`, `configurationKey="django.databases.<alias>.engine"`):**
  - `postgresql`: `django.db.backends.postgresql`, `django.db.backends.postgresql_psycopg2`, `django.contrib.gis.db.backends.postgis`
  - `mysql`: `django.db.backends.mysql`, `django.contrib.gis.db.backends.mysql`
  - `sqlite`: `django.db.backends.sqlite3`, `django.contrib.gis.db.backends.spatialite`
  - `oracle`: `django.db.backends.oracle`, `django.contrib.gis.db.backends.oracle`
  - `sqlserver`: `mssql`, `sql_server.pyodbc`
- **Module-local direct runtime driver hints (`PYTHON_PROVIDER_PACKAGES`, PEP 503 normalized):**
  - `postgresql`: `psycopg`, `psycopg2`, `psycopg2-binary`, `psycopg-c`, `psycopg-binary`, `asyncpg`, `pg8000`, `py-postgresql`, `aiopg`
  - `mysql`: `mysqlclient`, `pymysql`, `mysql-connector-python`, `aiomysql`, `asyncmy`, `mariadb`, `cymysql`
  - `sqlite`: `aiosqlite`, `pysqlite3`, `pysqlite3-binary`, `apsw`, `libsql-client`, `sqlcipher3`
  - `sqlserver`: `mssql-django`, `django-mssql-backend`, `pymssql`, `pytds`, `python-tds`
  - `oracle`: `oracledb`, `cx-oracle`
  - Multi-engine ORMs (`django`, `sqlalchemy`, `alembic`, `sqlmodel`, `peewee`, `tortoise-orm`, `databases`), generic bridges (`pyodbc`, `dj-database-url`, `django-environ`), dev/test/lint/docs/optional requirements, constraint files, and lockfiles NEVER establish a production provider hint.
- **Secret-safety & explicit SQL linkage:** parses settings modules strictly via bounded static Python AST without executing or importing modules; never inspects `NAME`, `USER`, `PASSWORD`, `HOST`, `PORT`, `OPTIONS`, `DATABASE_URL`, SQLAlchemy/psycopg URLs or prefixes, or `.env` files. Standalone `.sql` files require explicit `sql-ownership/v1` manifests or sidecars targeting an inventoried Python manifest (`pyproject.toml`, `setup.cfg`, `setup.py`, `requirements.txt`).

---

### 3. JVM Adapter (`FX-13`, Implemented — `tracemap-jvm/0.2.0`, `jvm-declarative-db-settings/0.1.0`)

- Rules: `jvm.database.declarative-settings.v1`, `jvm.database.sql-resource.v1`, `jvm.database.declarative-settings.gap.v1` (`adapter="jvm"`).
- **Supported static configuration sources (`settingSource`):** `jvm-properties`, `jvm-yaml`, `jpa-persistence-xml`, `hibernate-cfg-xml` (excluding test resource trees such as `src/test/**`).
- **Closed allowlists:**
  - **JDBC driver class names (`JDBC_DRIVER_ALLOWLIST`):** `org.postgresql.Driver` -> `postgresql`; `com.mysql.cj.jdbc.Driver`, `com.mysql.jdbc.Driver`, `org.mariadb.jdbc.Driver` -> `mysql`; `com.microsoft.sqlserver.jdbc.SQLServerDriver` -> `sqlserver`; `org.sqlite.JDBC` -> `sqlite`; `oracle.jdbc.OracleDriver`, `oracle.jdbc.driver.OracleDriver` -> `oracle` (for keys such as `spring.datasource.driver-class-name`, `spring.datasource.hikari.driver-class-name`, `jakarta.persistence.jdbc.driver`, `javax.persistence.jdbc.driver`, `hibernate.connection.driver_class`).
  - **Quarkus `db-kind` (`QUARKUS_DB_KIND_ALLOWLIST`):** `postgresql`/`pgsql` -> `postgresql`, `mysql`/`mariadb` -> `mysql`, `mssql` -> `sqlserver`, `sqlite` -> `sqlite`, `oracle` -> `oracle`.
  - **Spring JPA `Database` enum (`SPRING_JPA_DATABASE_ALLOWLIST`):** `POSTGRESQL`, `MYSQL`, `SQL_SERVER`, `ORACLE` (case-normalized variants).
  - **Hibernate / JPA ORM dialect classes (`HIBERNATE_DIALECT_ALLOWLIST`):** allowlisted `org.hibernate.dialect.*` and `org.hibernate.community.dialect.SQLiteDialect` class tokens for `spring.jpa.database-platform` / `hibernate.dialect`.
- **Secret-safety & explicit SQL linkage:** never inspects `jdbc:*` URLs or prefixes, credentials, hosts, or environment placeholders (`${...}`, `#{...}`, `$(...)`, `@...@`); rejects XXE/entity declarations, profile-specific keys/files, multi-document YAML conflicts, and duplicate keys to `Tier4Unknown` gaps. Standalone `.sql` files require explicit `sql-ownership/v1` linkage to an inventoried module (`pom.xml`, `build.gradle`, `build.gradle.kts`).

---

### 4. Swift Adapter (`FX-14c`, Implemented — `tracemap-swift/0.3.0`, `swift-declarative-db-settings`, extractor version `0.1.0`)

- Rules: `swift.database.declarative-settings.v1`, `swift.database.sql-resource.v1`, `swift.database.declarative-settings.gap.v1` (`adapter="swift"`).
- **Vapor Fluent `databases.use(...)` dialect factories (`fluentDialectAllowlist`, `settingSource="vapor-fluent-swift"`):**
  - `postgres` -> `postgresql`
  - `mysql` -> `mysql`
  - `sqlite` -> `sqlite`
  - `mongo` -> `mongodb`
  - Safe alias allowlist: `psql`, `postgres`, `mysql`, `sqlite`, `mongo`, `default` (`configurationKey="vapor.fluent.databases.<alias>"`).
- **Target-scoped SwiftPM driver product hints (`swiftDriverProducts`):** `FluentPostgresDriver`/`PostgresNIO` -> `postgresql`, `FluentMySQLDriver`/`MySQLNIO` -> `mysql`, `FluentSQLiteDriver`/`SQLiteNIO` -> `sqlite`, `FluentMongoDriver` -> `mongodb`. Multi-engine ORMs (`Fluent`, `FluentKit`, `SQLKit`, `Vapor`) and test targets NEVER establish a production provider hint.
- **Secret-safety & explicit SQL linkage:** parses Swift configuration files strictly via SwiftSyntax without building or executing Swift code, redacts configuration call arguments and comments before downstream passes so connection arguments/URLs are never stored or hashed, and keeps unmapped Vapor SQL resources neutral (`Tier4Unknown`, `resolvedProviderFamily="unknown"`) whenever explicit `sql-ownership/v1` linkage is absent.

---

## .NET Combine & Reporting Integration

The `.NET` core, combine, and reporting layers consume verified cross-adapter `DatabaseSettingDeclared`, `SqlResourceDeclared`, and `*.database.declarative-settings.gap.v1` facts without introducing LLM inference, parser switching, or secret exposure:

- **Canonical Constants (`src/dotnet/TraceMap.Core/Models.cs`):** registers `FactTypes.DatabaseSettingDeclared`, `FactTypes.SqlResourceDeclared`, and all 12 adapter rule IDs (`TypeScript*`, `Python*`, `Jvm*`, `Swift*` declarative settings, SQL resource, and gap rules).
- **Polyglot Index Combination (`src/dotnet/TraceMap.Combine/CombinedIndexBuilder.cs`):** preserves all `DatabaseSettingDeclared`, `SqlResourceDeclared`, and `*.database.declarative-settings.gap.v1` facts, properties, `extractor_id`, `extractor_version`, and deterministic ordering across combined TypeScript, Python, JVM, Swift, and `.NET` indexes.
- **Strict Provenance & Secret-Safety Verification (`src/dotnet/TraceMap.Reporting/DeclarativeDatabaseSettingsContract.cs`):** every `.NET` reporting consumer verifies:
  1. Exact adapter `(ruleId, factType, evidenceTier)` consistency and `adapter` property match.
  2. Matching known hex `commitSha` between manifest and fact.
  3. Minimum `#1031`-capable producer `manifest.ScannerVersion` (`tracemap-typescript >= 0.3.0`, `python-adapter >= 0.6.0`, `tracemap-jvm >= 0.2.0`, `tracemap-swift >= 0.3.0`) plus exact adapter `ExtractorId` and `ExtractorVersion`.
  4. `evidence.snippetHash` is `null`/empty, `runtimeUseProven="false"`, `useProven="false"`, `parserSwitchAllowed="false"`, `providerFamily` is in the closed allowlist, and unowned/competing SQL resources remain `Tier4Unknown` with `resolvedProviderFamily="unknown"`.
  5. Only closed, allowlisted metadata keys are projected; secret-looking strings, URL schemes, and connection-string key/value patterns are rejected and never rendered.
- **Reporting Consumers:**
  - `DatabaseDesignReviewReport.cs`: projects verified settings (`declarative-database-setting`) and standalone SQL resources (`standalone-sql-resource`) into `GlobalObjects` alongside `.NET` `sql-ownership` / `sql-provider-attribution` evidence, projects verified adapter gaps into `Gaps`, and emits `DeclarativeDatabaseSettingsProvenanceUnavailable` for any unverified/legacy/spoofed row.
  - `ReleaseReviewReport.cs`: widens `ReadSqlEvidenceInputsAsync` / `SqlRunwayRuleIds` to include all 12 adapter rules, projects verified settings and standalone SQL resources into `SqlEvidence.Findings`, surfaces verified gaps cleanly, and rejects unverified rows with `DeclarativeDatabaseSettingsProvenanceUnavailable` (or `ExtractorProvenanceUnavailable` on commit mismatch).
  - `MarkdownReportWriter.cs`: renders secret-safe `## Declarative Database Settings` and `## Standalone SQL Resources` tables when verified facts are present, and produces zero output change when absent.
  - `SqlRunbookPacket.cs`: categorizes verified `*.database.declarative-settings.gap.v1` gaps under `declarative-database-settings` cleanly alongside `sql-ownership` without altering existing categories.
  - `StaticHtmlEvidenceExplorer.cs`: validates declarative DB facts before projecting evidence rows, attaches bounded static-boundary limitations (`limitation:declarative-db-settings-static-boundary`, `limitation:standalone-sql-resource-static-boundary`, `limitation:declarative-db-settings-gap-static-boundary`), omits raw fact properties, and rejects unverified rows under `explorer.input.declarative-db-settings-metadata-unavailable.v1`.

## Historical & Mixed-Version Compatibility

- Legacy pre-`#1031` indexes produced by `tracemap-typescript/0.1.0`–`0.2.0`, `python-adapter/0.5.0` (and earlier), `tracemap-jvm/0.1.0`, or `tracemap-swift/0.1.0`–`0.2.0` retain all original rows and hashes on combine/read and never manufacture `DatabaseSettingDeclared` or `SqlResourceDeclared` facts.
- Any spoofed or tampered declarative DB fact carrying a legacy pre-`#1031` scanner version, wrong `ExtractorId` / `ExtractorVersion`, mismatched `CommitSha`, non-null `SnippetHash`, or violated invariant (`runtimeUseProven != "false"`, unowned resource claiming a provider) is rejected fail-closed across every `.NET` reporting consumer with an explicit provenance or metadata gap.
- Repositories with no Prisma schemas, Drizzle configs, Django `DATABASES` settings, JVM JDBC/ORM configs, Vapor Fluent configs, ownership manifests, or standalone `.sql` files emit zero declarative database setting facts and produce identical reports (`analysisLevel`, `buildStatus`, Markdown, JSON, and HTML explorer outputs).
