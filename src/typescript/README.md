# TraceMap TypeScript Scanner

An imported alias without a target declaration or callable signature produces a
Tier 4 UnresolvedImportCall gap per occurrence and reduces coverage. A recovery
signature alone cannot prove the target. This check covers direct alias symbols.
Namespace properties and dynamic dispatch require separate review.

`tracemap-ts` scans TypeScript repositories into TraceMap artifacts:

```bash
npm install
npm run build
node dist/src/cli.js scan --repo ../../samples/typescript-modern-sample --out ../../.tracemap-ts
```

Reduction is performed by the existing .NET reducer:

```bash
dotnet run --project ../dotnet/TraceMap.Cli -- reduce \
  --index ../../.tracemap-ts/index.sqlite \
  --contract-delta ../../samples/contract-deltas/typescript-modern.status.json \
  --out ../../.tracemap-ts/impact-report.md
```

The SQLite writer uses `sql.js`, a pure JavaScript/WASM SQLite implementation. It avoids native addon build requirements while producing a normal SQLite database readable by the .NET reducer.

### Project coverage

Read `ProjectDeclared.configFailed` and `diagnosticCount` in each fact's
properties to assess a project. A clean project can still leave files outside
its program. Compare `CompilationMembership` to inventoried .ts, .tsx, .js and
.jsx files by evidence path. The Markdown summary counts each file once.

- `included` records each owning project, with reason `project-root` or
  `program-dependency`. TypeScript can import files excluded from root discovery.
  A `checker-visited` file may have diagnostics, unchecked JS or unresolved calls.
- `excluded` means absent from all loaded programs in this scan. It does
  not identify a particular tsconfig pattern or cover other build settings.
- `unknown` records unavailable or incomplete project loading, disabled
  semantics or file size limits. Absent files have a null project path.

For absent sources, `analysis` distinguishes TypeScript `syntax-only` fallback
from `omitted` JS/JSX or oversized files. Omission concerns program and syntax
passes only. Independent extractors may still emit facts. A requested semantic
scan with uncovered files records gaps and cannot report `Succeeded`.
Without any loaded project, build status remains `NotRun`.

### Invocation witnesses

For supported CallExpression rows, join invocation and call-edge evidence within
one scan by occurrenceId. The ts1- suffix is the first 32 hex digits of SHA-256
over UTF-8 `relativePath|startUtf16|lengthUtf16`. Offsets are zero-based UTF-16
code units in the parsed SourceFile, excluding leading trivia, with exclusive
end. Count CRLF as two units and supplementary characters as two. JavaScript
uses the checker when included by project settings. The TypeScript syntax
pass does not provide an independent JavaScript fallback. Recovery and missing
dependencies can limit coverage. An absent identifier in older indexes is
unknown. Re-scan to compare sites. JSON retains fact and occurrence IDs, and
Mermaid comments identify individual fact witnesses.

### Portable compiler names

Semantic facts project quoted absolute module names into repository-relative
names before computing fact IDs. External module paths use a shared placeholder
and cannot distinguish external directory layouts. Local absolute and file URL
Git remotes are omitted. Validate artifacts before sharing them.

### Secret-safe declarative database settings & standalone SQL resources

`tracemap-typescript/0.3.0` (`typescript-declarative-db-settings/0.1.0`) adds
secret-safe static declarative database setting extraction and a neutral
standalone `.sql` resource path (see
[docs/DECLARATIVE_DATABASE_SETTINGS.md](../../docs/DECLARATIVE_DATABASE_SETTINGS.md)):

- **Standalone TS SQL coverage inventory:** `.sql` files were previously only
  inventoried (`file.inventory.v1`) or inspected under Base44 migration paths
  when Base44 signals were present; inline TS/JS SQL literals/tags remain under
  `typescript.integration.sql.v1`. Every standalone `.sql` file now also emits a
  neutral `SqlResourceDeclared` fact (`typescript.database.sql-resource.v1`).
- **Prisma (`*.prisma`):** extracts exact allowlisted literal
  `datasource.<name>.provider` tokens (`postgresql`, `postgres` -> `postgresql`,
  `mysql`, `sqlite`, `sqlserver`, `cockroachdb`, `mongodb`) at
  `Tier2Structural`. Completely ignores `url`, `directUrl`, and
  `shadowDatabaseUrl`.
- **Drizzle (`drizzle.config.{ts,js,mjs,cjs}`):** parses strictly as a static
  AST (never executed or imported) to extract exact allowlisted literal
  `drizzle.dialect` tokens (`postgresql`, `mysql`, `sqlite`, `turso`,
  `singlestore`, `gel`) and optional bounded relative `out` migration directory
  links. Completely ignores `dbCredentials` and excludes `drizzle.config.*` from
  application syntax/semantic expression hashing so no secret-derived hashes can
  leak.
- **Explicit linkage & package isolation:** standalone `.sql` files receive a
  configured provider candidate ONLY when explicitly linked via
  `sql-ownership/v1` (`tracemap-sql-ownership.json` or
  `<script>.sql.tracemap-sql-ownership.json`) or a bounded static Drizzle `out`
  path. Sibling packages and non-runtime npm dependency sections
  (`devDependencies`, `peerDependencies`, `optionalDependencies`, lockfiles)
  never bleed across modules. Unmapped `.sql` files stay neutral (`unowned`,
  `Tier4Unknown`).
- **Fail-closed gaps & non-claims:** dynamic expressions, executable config
  exports, unsupported tokens (never echoed or hashed), parse/size failures,
  multiple datasources, and cross-source/dependency conflicts emit
  `typescript.database.declarative-settings.gap.v1` (`Tier4Unknown`) with
  reduced coverage. All declarative settings and SQL resources carry
  `runtimeUseProven=false`, `useProven=false`, and `parserSwitchAllowed=false`,
  and never add dedicated SQLite/MySQL/Oracle/T-SQL DDL parsing.
