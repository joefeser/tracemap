# Implementation State: Bounded Go Language Adapter (`#665`)

- **Branch:** `feat/go-language-adapter-665`
- **Base:** `origin/dev` @ `f85fbd1c8cff264c360436fc9fe606a5e2e9ebdf`
- **Status:** Implemented and locally validated; opening PR and running `agent-control pr-loop`.

## Key Design Decisions

1. **Pure-Go SQLite (`modernc.org/sqlite`) + stdlib `go/parser`/`go/types` + `golang.org/x/mod/modfile` + `golang.org/x/text/unicode/norm`:** Zero CGO, cross-platform deterministic builds, offline-safe scanning with zero network calls during analysis.
2. **`modfile.Parse` with `ParseLax` fallback:** Uses `modfile.Parse` first so `replace` and `exclude` directives are captured (emitting redacted `go-mod-replace-directive` gaps), falling back to `ParseLax` only on unrecognized future syntax.
3. **Full import-path + receiver symbol identity:** Methods preserve `(<Receiver>).<MethodName>` under the full Go import path so same-named methods in distinct packages or on distinct receivers never collide.
4. **Strict secret-safety boundary:** `.env*` excluded from inventory; `sql.Open` DSNs never stored/hashed/logged; config values omitted; HTTP client URLs reduced to path-only `normalizedPathKey`; unsafe values redacted/hashed through central safety validator.
5. **Combine language inference:** Updated `InferLanguage` in `TraceMap.Combine` and `TraceMap.Reporting` to detect `tracemap-go` as `"go"` before the generic `"tracemap"` -> `"csharp"` fallback.

## Validation Ledger

- `cd src/go && go vet ./... && go test -v -race ./...`: passed (all 12 test functions across `engine`, `route`, `safety`, `sqlshape`, 0 race issues).
- `python3 scripts/validate-adapter-artifacts.py /tmp/tracemap-go-smoke`: passed on live scan of `samples/go-modern-sample` (181 facts, 0 secret leaks).
- `python3 scripts/scan-truth-conformance.py --adapters go --out /tmp/go-conformance.json`: Go adapter passed 12/12 `tracemap.scan-truth.v1` capabilities (`status: supported`).
- `python3 scripts/test_select_dotnet_test_lane.py`: 31 passed, 0 failed.
- `python3 scripts/test_validate_adapter_artifacts.py`: 8 passed, 0 failed.
- `dotnet build src/dotnet/TraceMap.sln -c Debug -warnaserror`: 0 warnings, 0 errors.
- `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj -c Debug --no-build --filter "FullyQualifiedName~RuleCatalogTests|FullyQualifiedName~CombinedDependency"`: 149 passed, 0 failed, 0 skipped.
- Live `tracemap combine` + `tracemap report` (.NET `samples/modern-sample` + Go `samples/go-modern-sample`): 2 sources (`csharp` + `go`), 211 combined facts, 122 symbols, 1 relationship, 36 call edges, `dependency-report.json` emitted.
- Codex review remediation (`PR #1073`):
  - Method targets in `resolveCallTarget` now use declared signature receiver (`sig.Recv().Type()`) and `fn.Pkg()` while keeping `sel.Recv()` separately for dispatch analysis (`TestDeclaredReceiverMethodIdentityAndPromotedCalls`).
  - Semantic call & composite-literal extraction no longer falls through to syntax fallback; type conversions omit call edges, and function-value/parameter/field/closure calls emit explicit `Tier4Unknown` `dynamic-function-value-dispatch` gaps (`TestSemanticCallsNeverFallThroughToSyntaxTargets`).
  - Broker recognition in `checkMessageBoundaries` binds strictly to call receiver/callee provenance (including bounded AST receiver/var type provenance in syntax fallback and proper Go `.go`/`-go`/`/vN` default import alias normalization) and emits explicit `unproven-receiver-provenance` gaps instead of scanning unrelated file imports (`TestMultiBrokerReceiverProvenanceIsolation`).
  - Re-validated: `go vet ./...`, `go test -v -race ./...` (15 tests, 0 failures), `scripts/validate-adapter-artifacts.py`, `./scripts/check-private-paths.sh`, and `git diff --check`.
