# TraceMap Go Adapter (`tracemap-go`)

Bounded, deterministic, offline-safe Go language adapter implementing TraceMap's shared Language Adapter Contract (`docs/LANGUAGE_ADAPTER_CONTRACT.md`) and Cross-Adapter Scan-Truth Conformance profile (`contracts/scan-truth-conformance.v1.json`).

## Build & Test

```bash
cd src/go
go build ./...
go test -race ./...
```

## Scan

```bash
go run ./cmd/tracemap-go scan --repo <repo-path> --out <output-dir>
```

Supported flags:

- `--repo <dir>` (required): Git repository or subdirectory to scan. Requires a concrete 40-hex Git commit SHA.
- `--out <dir>` (required): Output directory staged atomically via a sibling temporary directory.
- `--project <path>` (repeatable): Restrict scan scope to one or more repository-relative paths.
- `--include <glob>` / `--exclude <glob>` (repeatable): Slash-separated glob filters evaluated with host filesystem comparison semantics (NFC normalization on macOS without mutating persisted repo-relative paths).
- `--max-file-byte-size <size>`: Maximum file size analyzed (default `1048576` bytes; supports `kb`/`mb`).
- `--no-metadata`: Skip `go.mod`/`go.work` parsing.

## Required Outputs

Every successful scan atomically publishes:

```text
scan-manifest.json
facts.ndjson
index.sqlite
report.md
logs/analyzer.log
```

## Analysis Model & Boundaries

- **Offline `go/types` semantic extraction (`Tier1Semantic`):** Resolves standard library packages from `GOROOT` and local packages within the scanned module/workspace (`go.mod` / `go.work`) without executing code or downloading external modules. Emits packages, types (`struct`, `interface`, alias, defined), struct fields, functions, methods (preserving full Go import path + pointer/value receiver identity without short-name collapse), imports, compiler-checked `types.Implements` interface satisfaction, struct embedding, direct call edges, composite/`new()` object creations, argument-to-parameter flows, and bounded local/field aliases.
- **Syntax fallback (`Tier3SyntaxOrTextual`):** When a package has missing external modules, parse errors, `cgo`, or excluded build-constrained files, scanning continues with syntax/structural extraction, reduced manifest coverage (`Level1SemanticAnalysisReduced` / `Level3SyntaxAnalysis`, `buildStatus: FailedOrPartial`), and explicit `Tier4Unknown` `AnalysisGap` facts.
- **Enterprise boundaries (`Tier2Structural`):** Bounded extractors for `net/http` server routes & client calls, gRPC registrations/dials & `.proto` service declarations, `database/sql` & `.sql` query shapes (using shared `textHash` and `queryShapeHash` with `engineEvidence=unknown`), checked-in config & `os.Getenv`/`os.LookupEnv` keys, and shared broker message surfaces (`nats.go`, `amqp091-go`, `sarama`/`kafka-go`, `cloud.google.com/go/pubsub`, `aws-sdk-go-v2/service/sqs`).
- **Explicit gaps (`Tier4Unknown`):** Build constraints (`//go:build` / `// +build`), missing modules/unresolved imports, unresolved packages, `import "C"` (`cgo`), `reflect`, generated files (`// Code generated ... DO NOT EDIT.`), ambiguous interface method dispatch, dynamic HTTP/SQL/gRPC/message boundaries, and oversized/unreadable files.
- **Secret safety:** Raw source snippets, `.env` files, `sql.Open` DSNs/connection strings, credentialed URLs, private keys, and configuration values are never persisted.

## Non-Claims

Static evidence only. `tracemap-go` does not prove runtime interface targets, reflection behavior, plugin loading, live endpoint reachability, database execution, broker delivery, deployment, production traffic, authorization, business intent, or change impact without a reducer and supporting evidence.
