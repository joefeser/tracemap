# SQL engine attribution fixture

Synthetic, public-safe fixture for the contract that recognizing SQL grammar
does not prove the database engine (`#1025`). Nothing here connects to a
database or executes SQL.

Every `.sql` file is recognized by the same bounded DDL grammar. Which surface
carries the evidence depends only on the engine evidence in the file:

| File | Engine evidence | Expected surface |
| --- | --- | --- |
| `001_declared_postgresql.sql` | Scoped `engine=postgresql` directive before each statement | `Postgres*` facts, `engineEvidence=declared` |
| `002_pg_dump.sql` | Active `-- PostgreSQL database dump` header | `Postgres*` facts, `engineEvidence=format-control`, snapshot fact |
| `003_snapshot_directive.sql` | `-- tracemap-postgres-schema-snapshot: v1` | `Postgres*` facts, `engineEvidence=format-control`, snapshot fact |
| `004_portable_undeclared.sql` | None | `Sql*` facts, `engineFamily=unknown` |
| `005_distinctive_syntax.sql` | `CREATE TYPE … AS ENUM`, dollar-quoted routine body | `Sql*` facts, `engineFamily=postgresql`, `engineEvidence=inferred-distinctive-syntax` |
| `006_mixed_markers.sql` | Dump header plus `IDENTITY(1,1)` and `nvarchar` | `Sql*` facts, `engineEvidence=conflicting`, `EngineSyntaxConflict` gap |
| `007_tsql_undeclared.sql` | None; T-SQL markers | `Sql*` facts with `dialectMarkers`; context candidates `engineFamily=unknown` |
| `008_invalid_no_columns.sql` | None; `CREATE TABLE t;` | One `UnsupportedSchemaDdlShape` gap, no file fact |
| `009_invalid_without_rowid.sql` | None; `WITHOUT ROWID` | One gap with `dialectMarkers=without-rowid`, no file fact |
| `010_invalid_bracket_tsql.sql` | None; bracketed identifiers | One gap with `dialectMarkers=bracket-identifier`, no file fact |
| `011_mixed_supported_malformed.sql` | None | `SqlMigrationFileDeclared` hashes only the two recognized statements |
| `012_portable_statements.sql` | None; `SELECT`, `DROP`, `GRANT`, `DELETE`, `SHOW`, `TRUNCATE` | Context candidates, a neutral `DROP TABLE` operation and a permission fact with `engineFamily=unknown`; one gap for `TRUNCATE` |
| `013_sidecar_declared.sql` | Sidecar attributes ordinals 1 and 3 only | Mixed file: `Postgres*` facts for two statements, `Sql*` for the index, `SqlMigrationFileDeclared` |
| `src/Orders.Api/db/migrations/014_npgsql_adjacent.sql` | An `Npgsql` package reference in the sibling project | Dependency hint only: `Sql*` facts, `engineFamily=unknown` |

A gap-only file has no file fact of either surface. A file is a
`PostgresMigrationFileDeclared` only when every recognized statement is
attributed.

## Smoke

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~SqlEngineAttributionTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo samples/sql-engine-attribution --out /tmp/tracemap-sql-engine-attribution-smoke
```

Inspect `facts.ndjson`, `index.sqlite` and `report.md`:

- No fact from `004`, `005`, `007`, `011`, `012` or `014` uses a
  `database.postgres.schema-migration*` or `database.postgres.permission.*`
  rule or a `Postgres*` fact type.
- Every schema and context fact carries `engineFamily` and `engineEvidence`.
- `006` has an `EngineSyntaxConflict` gap and a `SqlMigrationFileDeclared`.
- `008`, `009` and `010` have exactly one gap each and no migration-file fact.
- `013` has `engineEvidence=declared,unknown` on its file fact.

The MSBuild project exists only to place a provider dependency hint next to a
SQL file; the scan does not need to build it.
