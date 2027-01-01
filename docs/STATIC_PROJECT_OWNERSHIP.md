# Static Project & Migration-Set Ownership Before Provider Attribution

TraceMap separates **static project & migration-set ownership** from **layered SQL provider attribution** (`project-ownership/0.1.0` and `sql-provider-attribution/0.1.0`). No SQL is executed, no MSBuild SDKs or binlogs are required, and repository-wide voting is never performed.

## Ownership Discipline

- **Project-to-project references (`project.reference.v1`)** are recorded separately from **file inclusion (`project.file-membership.v1`)**. A `<ProjectReference>` edge never proves SQL file ownership.
- **Proven static ownership (`database.sql.ownership.v1`)** comes only from:
  1. Unconditional, surviving literal project file inclusions (`.sqlproj` `<Build>` / `<PreDeploy>` / `<PostDeploy>`, `.csproj`/`.vbproj` literal `<EmbeddedResource>` / `<Content>` / `<None>` / `<AdditionalFiles>` without `Exclude`, `Remove`, or conditional/TFM guards), or
  2. Explicit checked-in `sql-ownership/v1` mappings (`tracemap-sql-ownership.json` or `<script>.sql.tracemap-sql-ownership.json`).
- **Candidates only (never proven ownership):** nearest directory, single project in a repository, solution membership, startup project, project-reference edges, `MigrationsAssembly("...")` literals, guarded inclusions, and `Update`-only items remain visible as candidates only.
- **Missing or competing ownership** resolves to `Tier4Unknown` with an explicit `database.sql.ownership.gap.v1` `AnalysisGap`.
- **Stable migration-set identity (`migrationSetId`)** uses an explicit safe identifier when declared or a deterministic hash of `(ownerProject, scopeDirectory, setKind)`.

## Project Purpose & Hint Eligibility (`project.purpose.v1`)

TraceMap distinguishes exact file inventory paths and case, declared dependency scope, project purpose, and eligibility for scoped production provider hints:

- Separates explicit (`IsTestProject=true|false`), imported, and conditional MSBuild test declarations from `Microsoft.NET.Test.Sdk` / test-framework packages, project-name suffixes (`.Tests`, `.Test`, `.UnitTests`, `.IntegrationTests`, `.FunctionalTests`, `.Specs`), and case-insensitive whole-segment path hints (`tests`, `examples`, `fixtures`, `samples`, `benchmarks`) while rejecting near misses (`Contest`, `Latest`, `Fixtureless`, `Sampler`, `Exemplar`).
- Conflicting or uncertain purpose signals fail closed as `conflicting` or `uncertain` (`Tier4Unknown`) and remain ineligible for production provider hints.
- Test and non-production projects never establish a production provider, and an unmarked normal application is never sufficient to assign an unowned script.

## Layered Provider Attribution (`database.sql.provider-attribution.v1`)

Every SQL file records five separated layers plus local syntax markers:

1. **Owner:** `ownershipStatus`, `ownerProject`, `ownershipBasis`, `migrationSetId`.
2. **Selected intent:** explicit scoped declarations from `#453` (`-- tracemap-sql-context:` / `.tracemap-sql-context.json`) and/or `sql-ownership/v1`. Valid explicit intent wins and emits a review gap (`sql-attribution-intent-lower-layer-disagreement`) whenever any lower layer disagrees. Invalid or mutually conflicting declarations stay `unknown` and never fall through to weaker layers.
3. **Format:** active `-- PostgreSQL database dump` or `-- tracemap-postgres-schema-snapshot: v1` format controls.
4. **Configured family:** recognized unconditional `.sqlproj` `<DSP>` (`DatabaseSchemaProvider`) when statically owned by that `.sqlproj`.
5. **Scoped dependency hints:** only when ownership is proven AND the owning project is production-hint eligible AND qualified unguarded direct provider packages map to a single family (same-family duplicates deduplicate cleanly; competing families stay `unknown`). At most `Tier2Structural` with `useProven=false` and `parserSwitchAllowed=false` (never switches the SQL parser). CPM `PackageVersion` pins alone, `Update`-only items, guarded declarations, non-direct Maven declarations, and test/dev/non-production dependencies never produce a provider hint.
6. **File-local textual hints (`Tier3SyntaxOrTextual`):** distinctive SQL markers stay local to the file in which they appear and never propagate across sibling files.

## Explicit `sql-ownership/v1` Schema

Repository or directory manifest (`tracemap-sql-ownership.json`):

```json
{
  "schemaVersion": "sql-ownership/v1",
  "mappings": [
    {
      "ownerProject": "Orders.Api/Orders.Api.csproj",
      "migrationSetId": "orders-migrations",
      "sqlPaths": ["db/migrations/001_init.sql"],
      "sqlDirectories": ["db/migrations"],
      "recursive": false,
      "engineFamily": "postgresql"
    }
  ]
}
```

Per-file sidecar (`<script>.sql.tracemap-sql-ownership.json`):

```json
{
  "schemaVersion": "sql-ownership/v1",
  "ownerProject": "../Orders.Api.csproj",
  "migrationSetId": "orders-migrations",
  "engineFamily": "postgresql"
}
```

Closed declaration-only `engineFamily` vocabulary: `postgresql`, `sqlserver`, `sqlite`, `mysql`, `oracle`, `unknown`. Declaring an engine family never adds dedicated dialect parsing for non-PostgreSQL dialects.

## Historical & Mixed-Version Compatibility

Pre-change indexes without verified `project-ownership/0.1.0` / `sql-provider-attribution/0.1.0` facts retain all original rows and hashes and never manufacture ownership. Facts with mismatched commit SHA or unknown extractor versions are rejected with explicit provenance gaps.
