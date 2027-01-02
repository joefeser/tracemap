# TraceMap Swift Adapter

This is the v0 Swift adapter. It provides a deterministic scan command, output
contract, checked-in inventory/project metadata discovery, SwiftSyntax-backed
declarations, call/construction candidates, source-local direct symbol
relationships, package/dependency surfaces, HTTP/API client surfaces,
SwiftUI/UIKit UI surfaces, storage/data surfaces, and reduced-coverage
diagnostics. SourceKit/compiler semantic enrichment and runtime behavior remain
future evidence-backed slices.

The scanner emits static evidence only. It does not build the app, resolve
packages over the network, launch a simulator or device, inspect runtime state,
or prove UI navigation, storage access, network reachability, deployment,
production use, or impact.

## Build

```bash
swift build --package-path src/swift
```

## Test

```bash
swift run --package-path src/swift tracemap-swift-smoke-tests
```

## SQL engine evidence

Recognizing SQL text does not prove the database engine. The adapter records
`SqlTextUsed` and SQL-shape `QueryPatternDetected` facts with their text hash,
shape hash, operation, table, source kind, span, and tier. The engine is a
separate property:

| Source | `frameworkFamily` | `engineEvidence` | Rule |
| --- | --- | --- | --- |
| SQLite-only API site such as `sqlite3_prepare_v2(db, "...")` | `sqlite` | `identified-api-site` | `swift.storage.sqlite.sql.v1` |
| Generic wrapper call such as `execute(sql: "...")`, `fetchAll(sql: "...")`, `executeQuery("...")` | `unknown` | `unknown` | `swift.storage.sql.v1` |
| Checked-in `.sql` resource, whatever its name or directory | `unknown` | `unknown` | `swift.storage.sql.v1` |

Neither an adjacent `import SQLite3` nor a file name establishes a resource
engine, and nothing parses a resource for schema objects. Dynamic-SQL gaps carry
the engine basis of their site; a dynamic wrapper call and an identified SQLite
API site that share a line emit two `swift-storage-dynamic-sql` gaps on that
line, each with its own site's basis. An empty or unreadable resource emits
`swift-storage-sql-resource-empty` or `swift-storage-sql-resource-unreadable`
and no SQL fact. The `FileInventoried` facts of `.sql` resources use
`swift.storage.sql.v1` as well but state no engine: they carry only their
inventory properties.

`tracemap-swift/0.1.0` labelled every SQL resource and wrapper call
`frameworkFamily=sqlite` without engine evidence. Treat those labels as
producer-specific observations, not provider proof; hashes, spans and tiers are
unchanged between the versions. The self-test
`legacySqlRowsRoundTripWithoutProviderPromotion` replays the `0.1.0` rows of
`samples/swift-sql-engine-attribution` against the current adapter and pins
both halves of that: content is preserved, and no row names SQLite unless it is
an inline literal at an identified API site.

Fact IDs are not. `scanId` includes the scanner and extractor versions and every
fact ID hashes `scanId`, so the `0.1.0` to `0.2.0` (and `0.3.0`) bump changes every fact ID,
not only those of SQL facts. Align the versions on fact type, rule ID, file,
span and target instead of on `factId`.

## Secret-Safe Declarative Database Settings (`FX-14c`, `#1031`)

With `tracemap-swift/0.3.0` (`swift-declarative-db-settings/0.1.0`), the Swift
adapter implements the shared cross-adapter declarative database settings
contract (`docs/DECLARATIVE_DATABASE_SETTINGS.md`):

- `DatabaseSettingDeclared` (`swift.database.declarative-settings.v1`): extracts
  exact allowlisted non-secret Vapor/Fluent dialect factory tokens
  (`.postgres`, `.mysql`, `.sqlite`, `.mongo`) from unconditional static
  `databases.use(...)` AST nodes scoped strictly to non-test SwiftPM targets.
  Configuration constructors (`SQLPostgresConfiguration`,
  `PostgresConfiguration`, `MySQLConfiguration`, `SQLiteConfiguration`,
  `MongoConfiguration`, `DatabaseConfigurationFactory`), connection strings,
  URLs, credentials, hosts, ports, and `Environment.get(...)` values are never
  inspected, stored, logged, or hashed. Secret-bearing Swift database
  configuration files redact `sizeBytes` (`sizeBytesRedacted="true"`) and use a
  secret-safe canonical snapshot projection so rotating secrets never perturbs
  `sourceSnapshotDigest`, `scanId`, or `factId`.
- `SqlResourceDeclared` (`swift.database.sql-resource.v1`): emits neutral
  standalone `.sql` resource attribution facts. Standalone Vapor `.sql` files
  stay neutral (`ownershipStatus="unowned"`, `resolvedProviderFamily="unknown"`,
  `Tier4Unknown`) unless explicitly linked via `sql-ownership/v1` manifests
  (`tracemap-sql-ownership.json`) or per-file sidecars
  (`*.sql.tracemap-sql-ownership.json`). Target-scoped `Package.swift` driver
  product hints (`FluentPostgresDriver`, `PostgresNIO`, `FluentMySQLDriver`,
  `MySQLNIO`, `FluentSQLiteDriver`, `SQLiteNIO`, `FluentMongoDriver`) are
  restricted to non-test `.target` / `.executableTarget` blocks; `.testTarget`
  dependencies and package-level `.package(...)` entries never establish a
  production provider.
- `AnalysisGap` (`swift.database.declarative-settings.gap.v1`): records
  conditional (`#if` / runtime branches), dynamic, unsupported, conflicting,
  ambiguous, unowned, competing, or invalid declarations at `Tier4Unknown` with
  reduced coverage.

All emitted declarative settings and SQL resource facts carry
`runtimeUseProven="false"`, `useProven="false"`, and
`parserSwitchAllowed="false"`. `#1024` inline `sqlite3_prepare_v2` and neutral
SQL resource rules remain unchanged, and no dedicated SQLite DDL parsing
(`#1021`) is added.

## Scan

```bash
swift run --package-path src/swift tracemap-swift scan --repo <repo> --out <out>
```

The scanner writes:

```text
scan-manifest.json
facts.ndjson
index.sqlite
report.md
logs/analyzer.log
```

The fixed default `--max-file-byte-size` is `1048576` bytes. Raw source snippets,
raw remotes, local absolute paths, connection strings, provisioning details, and
private labels are not stored by default.

Useful checked-in smoke fixtures:

```bash
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-package-basic --out /tmp/tracemap-swift-package-basic
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-dependency-surfaces --out /tmp/tracemap-swift-dependency-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-http-api-client-surfaces --out /tmp/tracemap-swift-http-api-client-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-ui-surfaces --out /tmp/tracemap-swift-ui-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-storage-data-surfaces --out /tmp/tracemap-swift-storage-data-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-sql-engine-attribution --out /tmp/tracemap-swift-sql-engine-attribution
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-diagnostics-reduced --out /tmp/tracemap-swift-diagnostics-reduced
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-metadata-reduced --out /tmp/tracemap-swift-metadata-reduced
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-metadata-unsupported --out /tmp/tracemap-swift-metadata-unsupported
swift run --package-path src/swift tracemap-swift scan --repo samples/no-swift --out /tmp/tracemap-no-swift
```

## Coverage

This adapter reports non-semantic inventory coverage:

- `SwiftInventoryFileBasedSucceeded`: file-based inventory succeeded for the
  selected scope and supported metadata files were handled according to v0
  policy.
- `SwiftInventoryReduced`: useful inventory exists, but at least one metadata,
  project, lockfile, plist, exclusion, or toolchain diagnostic is partial or
  unavailable.
- `SwiftInventoryNotDetected`: no Swift files or supported Swift metadata were
  found in the selected scope.

These labels do not prove Swift compiler semantic coverage, build success,
package compatibility, Xcode scheme behavior, runtime behavior, or impact.
Manifest analysis remains `Level3SyntaxAnalysis` with `NotRun` for
SwiftSyntax-only v0 scans.

## Evidence Boundaries

Swift v0 is static evidence only. Supported rows may describe visible source,
metadata, dependency, HTTP, UI, and storage/data surfaces, but they do not prove
runtime call targets, protocol witness selection, Objective-C dispatch, UI
rendering/navigation, network reachability, SQL execution, persisted values,
Keychain item existence, Realm live schema, build success, production usage, or
impact.
