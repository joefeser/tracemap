# Design: Bounded Go Language Adapter (`#665`)

## Module & Package Architecture (`src/go/`)

The Go adapter lives in `src/go/` as a standalone Go module (`module github.com/joefeser/tracemap/src/go`) built with standard Go tooling and zero CGO:

- `cmd/tracemap-go/main.go` — CLI entrypoint supporting `tracemap-go scan --repo <dir> --out <dir> [--project ...] [--include ...] [--exclude ...] [--max-file-byte-size ...] [--no-metadata]`.
- `internal/model/` — Canonical data models (`ScanManifest`, `CodeFact`, `EvidenceSpan`, `ScanOptions`, `FileInventoryItem`, `GitMetadata`), constants (`FactTypes`, `EvidenceTiers`, `RuleIds`, `ScannerVersions`), and deterministic hashing/ID builders.
- `internal/gitmeta/` — Concrete Git commit SHA, branch, sanitized remote URL, repo name, and git root resolution via `git -C <repo>` with strict 40-hex commit verification.
- `internal/inventory/` — Deterministic repository walker, host-aware `--include`/`--exclude` glob matching (NFC normalization on macOS without mutating persisted repo-relative paths), `.env` exclusion, max-file-size skip handling, framed SHA-256 `sourceSnapshotDigest`, and deterministic `scanId` generation.
- `internal/gomod/` — Offline `go.mod` and `go.work` parsing via `golang.org/x/mod/modfile` to resolve local module roots, import-path prefixes, Go version, and declared module dependencies without network calls.
- `internal/safety/` — Centralized secret/path/credential redaction and classification guards mirroring `contracts/artifacts/redaction-corpus.v1.json` and `scripts/validate-adapter-artifacts.py`.
- `internal/sqlshape/` — Shared SQL text hashing (`textHash`) and normalized masked query shape extraction (`queryShapeHash`, `operationName`, `tableName`/`tableNames`, `columnNames`/`fieldNames`) matching the v1 Python reference implementation in `src/python/tracemap_py/sql_text.py`.
- `internal/route/` — Shared HTTP path normalization (`normalizedPathKey`, `routeTemplate`, Go 1.22+ `"METHOD /path/{param}"` splitting, scheme/host/query stripping).
- `internal/goanalyzer/` — Core Go package grouping, build-constraint (`go/build/constraint`) inspection, generated-file detection, offline `go/types` multi-package type-checker with local module importer + stdlib `importer.Default()`, `Tier1Semantic` symbol/interface/call/creation/argument/alias extractor, `Tier3SyntaxOrTextual` fallback extractor, enterprise boundary extractors (`net/http`, gRPC, `database/sql`, `os.Getenv`, message clients), and explicit `Tier4Unknown` gap emission.
- `internal/auxextract/` — Checked-in `.sql`, `.proto`, and config (`.json`, `.yaml`, `.yml`, `.toml`, `.ini`, `.cfg`) extractors with strict secret-value omission.
- `internal/storage/` — Canonical NDJSON writer, JSON manifest writer, deterministic Markdown `report.md` renderer, `logs/analyzer.log` writer, pure-Go SQLite writer (`modernc.org/sqlite`) implementing the full shared schema from `src/dotnet/TraceMap.Storage/SqliteIndexWriter.cs`, and atomic sibling-staging output publication.
- `internal/engine/` — Top-level `Scan(...)` orchestrator with post-extraction snapshot re-verification (`SourceSnapshotChangedDuringScan`) and test hooks for deterministic mutation/transaction testing.

## Symbol Identity Model

All Go symbols are scoped by module-qualified Go import path — never short names:

- Package: `go::<importPath>` (or `go::<importPath>::test` for external `_test` packages)
- Type: `go::<importPath>#<TypeName>`
- Field: `go::<importPath>#<TypeName>.<FieldName>`
- Function: `go::<importPath>#<FuncName>`
- Method: `go::<importPath>#(<Receiver>).<MethodName>` (preserving value `T` vs pointer `*T` receiver identity!)
- Parameter/Local: `go::<importPath>#<Callable>(<ParamName>)`

Display names (`sourceSymbol`, `targetSymbol`) preserve package/receiver qualification (e.g. `example.com/shop/internal/orders.(*Service).CreateOrder`) so two identically named methods in distinct packages or on distinct receiver types never collide.

## Offline Multi-Package Type-Checking & Fallback Strategy

1. Group inventoried `.go` files by `(directory, packageName)` (keeping `_test` external test packages distinct from primary packages; excluding build-constrained files that do not match the current host `GOOS`/`GOARCH` from semantic type-checking while still recording their inventory and emitting explicit `build-constraint` `Tier4Unknown` gaps).
2. Parse all `.go` files in each package with `go/parser.ParseFile(..., parser.ParseComments)`. Parse errors preserve partial ASTs where available, mark the package reduced, and emit `file-parse-error` + `unresolved-package` gaps.
3. Topologically type-check local workspace/module packages using `go/types.Config` with a custom `types.Importer`:
   - Resolves local packages within the scanned module(s)/`go.work` workspace directly from previously type-checked `*types.Package` objects.
   - Resolves standard library packages via `go/importer.Default()`.
   - Rejects `"C"` (`cgo`) immediately, emitting a `cgo-boundary` gap.
   - Returns an explicit unresolved error for missing third-party external modules (offline-safe: never downloads or executes `go list` over the network), emitting `missing-module` / `unresolved-import` gaps.
4. When a package type-checks cleanly with zero type errors and no missing imports/cgo/skipped files, its symbols, interface implementations (`types.Implements`), calls, object creations, argument flows, and aliases emit at `Tier1Semantic`.
5. When a package has type errors, missing imports, parse errors, or cgo, `go/types` still records partial `types.Info` where available, and the adapter downgrades unresolved/fallback package evidence to `Tier3SyntaxOrTextual`, marks manifest `analysisLevel` as `Level1SemanticAnalysisReduced` (or `Level3SyntaxAnalysis` if no package achieved semantic check) and `buildStatus` as `FailedOrPartial`, and emits explicit `Tier4Unknown` `AnalysisGap` facts.

## Interface Dispatch & Implementation Truth

- Interface implementation relationships (`ImplementsInterface`) are emitted ONLY when compiler-resolved `go/types` proves `types.Implements(T, iface)` or `types.Implements(types.NewPointer(T), iface)` within the analyzed scope.
- Calls whose resolved receiver type is a Go interface (`types.IsInterface(...)`) emit the `CallEdge` to the interface method symbol AND emit an explicit `Tier4Unknown` `ambiguous-interface-dispatch` `AnalysisGap` documenting that the concrete runtime target is not statically proven.

## Secret-Safety & Redaction

- Raw source snippets are NEVER stored (`snippetHash` only when enabled; `null` by default).
- `.env` and `.env.*` files are never inventoried or read.
- `sql.Open(driver, dsn)` records only the driver name (when static) and never persists, hashes, or logs the DSN argument.
- Config extractors emit key paths only (never scalar config values); `os.Getenv`/`os.LookupEnv` emit key names only.
- HTTP outbound calls strip scheme, credentials, host, port, query string, and fragment before normalizing to path-only `normalizedPathKey`; unsafe values are omitted and replaced with a SHA-256 hash + gap.
- Message surface destinations use the shared safe-value policy (`normalizedDestinationKey` only when safe, otherwise full 64-hex `destinationHash` with `destinationIdentityStatus=hashed` or `unsafe-omitted`).
- Every persisted property passes a central `safety.ValidatePropertyValue` guard matching `contracts/artifacts/redaction-corpus.v1.json`.

## Combine & Reporting Integration

- `scannerVersion` is `"tracemap-go/0.1.0"`.
- `CombinedIndexBuilder.InferLanguage` and `TraceMap.Reporting` `InferLanguage` helpers recognize `"tracemap-go"` / `"-go/"` and classify the index language as `"go"` (checked BEFORE the generic `"tracemap"` fallback that maps to `"csharp"`).
- `index.sqlite` populates all shared tables (`scan_manifest`, `facts`, `symbols`, `symbol_occurrences`, `fact_symbols`, `symbol_relationships`, `call_edges`, `object_creations`, `argument_flows`, `local_aliases`, `field_aliases`, `parameter_forward_edges`) with identical snake_case column names to `SqliteIndexWriter.cs`.
