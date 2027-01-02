# Requirements: Bounded Go Language Adapter (`#665`)

## Mission & Scope

Deliver a deterministic, offline-safe v0 Go language adapter (`src/go/`, CLI `tracemap-go`) conforming to TraceMap's shared Language Adapter Contract (`docs/LANGUAGE_ADAPTER_CONTRACT.md`) and Cross-Adapter Scan-Truth Conformance profile (`contracts/scan-truth-conformance.v1.json`).

This is a precision static-evidence adapter for Go backend and enterprise boundary surfaces — not an AI impact-analysis tool and not a runtime analyzer. No LLM calls, embeddings, vector databases, prompt classification, or network fetches occur during scanning.

## Requirements

### R1 — Repository, Module, Workspace, and File Discovery
- Discover `go.mod`, `go.work`, Go packages, `cmd/` and `package main` command entry points, `.go` source files (distinguishing `_test.go` test files and external `_test` packages), `.proto` files, `.sql` files, and checked-in configuration files (`.json`, `.yaml`, `.yml`, `.toml`, `.ini`, `.cfg`).
- Exclude `.git`, `vendor`, `node_modules`, `build`, `dist`, `bin`, `.tracemap`, and secret-bearing `.env` / `.env.*` files from inventory.
- Detect generated-file markers matching `^// Code generated .* DO NOT EDIT\.$` and build constraints (`//go:build` and legacy `// +build`).
- Support explicit scan-scope flags: `--repo`, `--out`, `--project`, `--include`, `--exclude`, `--max-file-byte-size`, `--no-metadata`.
- Apply `--include`/`--exclude` matching with host filesystem semantics (NFC normalization and case handling on macOS) without altering persisted repo-relative Unicode path spellings.

### R2 — Concrete Git Authority & Actual Analyzed-Byte Identity
- Require a concrete Git repository and 40-hex commit SHA before publishing any successful scan artifact set.
- Compute a deterministic lowercase 64-hex SHA-256 `sourceSnapshotDigest` framed over sorted repository-relative path, file kind, byte length, and actual selected bytes (or closed skip marker for oversized files).
- Derive a deterministic `scanId` from repository identity, commit SHA, `sourceSnapshotDigest`, normalized scan options, and scanner version — never timestamps, UUIDs, PIDs, or output paths.
- Verify the selected snapshot after extraction and before publishing; fail with `SourceSnapshotChangedDuringScan` without modifying prior outputs if selected inputs change, disappear, or become unreadable mid-scan.
- Publish all 5 required artifacts (`scan-manifest.json`, `facts.ndjson`, `index.sqlite`, `report.md`, `logs/analyzer.log`) atomically from a sibling staging directory so failures never corrupt or leave behind partial outputs.

### R3 — Compiler-Resolved Semantic Extraction (`Tier1Semantic`) & Syntax Fallback (`Tier3SyntaxOrTextual`)
- Parse Go packages using `go/parser`, `go/ast`, and `go/token`, and type-check offline using `go/types` with standard-library and local workspace/module packages (never invoking network module downloads).
- Emit `Tier1Semantic` facts for compiler-resolved packages, types (`struct`, `interface`, alias, defined types), struct fields, functions, methods (preserving full module-qualified import path + receiver type + pointer/value form — no short-name matching), imports, interface satisfaction (`ImplementsInterface` via `types.Implements`), type embedding (`EmbedsType`), direct call edges (`CallEdge`), composite literal / `new` creations (`ObjectCreated`), argument-to-parameter flows (`ArgumentPassed`), and bounded same-function `LocalAlias`/`FieldAlias`.
- When a package cannot be fully type-checked (missing external module, syntax/parse error, cgo, or unsatisfied build constraint), continue scanning, preserve AST syntax and package metadata evidence at `Tier3SyntaxOrTextual` / `Tier2Structural`, mark manifest coverage as reduced (`Level1SemanticAnalysisReduced` or `Level3SyntaxAnalysis` with `buildStatus: FailedOrPartial`), and emit explicit `Tier4Unknown` `AnalysisGap` facts.

### R4 — Bounded Enterprise Boundary Surfaces
Emit separately catalogued `go.*` rules in `rules/rule-catalog.yml` with explicit limitations:
- **HTTP server & client (`net/http`):** `HttpRouteBinding` for static `HandleFunc`/`Handle`/`ServeMux` registrations (including Go 1.22+ `"METHOD /path/{param}"` patterns) and `HttpCallDetected` for static `http.Get`/`Post`/`PostForm`/`Head`/`NewRequest`/`NewRequestWithContext`/`Client.Do` calls, using path-only `normalizedPathKey` and omitting raw credentialed URLs/hosts.
- **gRPC surfaces:** `GrpcServiceRegistered` for `Register*Server` / `grpc.NewServer` and `GrpcClientDetected` for `grpc.Dial` / `grpc.DialContext` / `grpc.NewClient` plus `.proto` service declarations, without claiming generated-internal graphs.
- **SQL / database surfaces (`database/sql` & `.sql` files):** `SqlTextUsed` and `QueryPatternDetected` using shared 32-hex `textHash`, normalized masked `queryShapeHash`, `sqlSourceKind`, `engineEvidence`, and `frameworkFamily` — strictly preventing DSNs, connection strings, passwords, or raw SQL from leaking into facts, hashes, SQLite, reports, or logs.
- **Configuration surfaces:** `ConfigKeyDeclared` for checked-in config file key paths and static `os.Getenv` / `os.LookupEnv` key names (key names only, never secret values).
- **Message / queue client surfaces:** Shared `MessagePublisherSurface` / `MessageConsumerSurface` / `MessageBindingDeclared` contract facts for bounded broker SDK usage (Kafka/Sarama/kafka-go, AMQP, NATS, GCP Pub/Sub, AWS SQS) using safe destination keys or full 64-hex `destinationHash`.

### R5 — Explicit `Tier4Unknown` Analysis Gaps
Emit rule-backed `AnalysisGap` facts under `go.analysis.gap.v1` for:
- Build constraints (`//go:build` / `// +build`),
- Missing external modules / unresolved imports,
- Unresolved or syntax-errored packages,
- `import "C"` (`cgo`),
- `reflect` package usage,
- Generated files (`// Code generated ... DO NOT EDIT.`),
- Ambiguous interface method dispatch where concrete runtime receiver is not statically proven,
- Dynamic HTTP routes/URLs, dynamic SQL strings (`sqlSourceKind=dynamic-boundary`), dynamic gRPC targets, dynamic/unsafe message destinations, and oversized/unreadable files.

### R6 — Artifact Schema, Privacy, Combine, and CI Conformance
- Store file paths (strictly repo-relative), line spans, and optional snippet hashes — never store raw source snippets by default.
- Never emit local absolute paths, credentialed URLs, connection strings, private keys, or secrets in any artifact.
- Populate `index.sqlite` with the full shared TraceMap SQLite schema (`scan_manifest`, `facts`, `symbols`, `symbol_occurrences`, `fact_symbols`, `symbol_relationships`, `call_edges`, `object_creations`, `argument_flows`, `local_aliases`, `field_aliases`, `parameter_forward_edges`) so `tracemap combine` and `tracemap report` ingest Go indexes natively with `language = "go"`.
- Pass `scripts/validate-adapter-artifacts.py`, `scripts/scan-truth-conformance.py --adapters go`, `tracemap combine`, and CI validation in `.github/workflows/adapter-validation.yml`.

## Non-Claims

Go v0 produces deterministic static evidence only. It does not prove runtime interface dispatch targets, reflection behavior, plugin loading, live endpoint reachability, database execution or schema existence, broker delivery, deployment, production traffic, authorization, business intent, or change impact without a reducer and supporting evidence.

## Deferred from v0

- Complete dynamic/interface dispatch or whole-program points-to analysis.
- `cgo` native C/C++ dependency graphs and linker semantics.
- Protobuf generated-internal graphs beyond declared service/client boundaries.
- Runtime telemetry, tracing, or profiling.
- Third-party web/ORM framework breadth beyond independently justified fixtures.
