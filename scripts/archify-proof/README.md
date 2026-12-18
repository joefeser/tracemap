# TraceMap → Archify Architecture v1 Proof #1 (`scripts/archify-proof`)

Bounded, disposable feasibility experiment tracked under `joefeser/tracemap#996` (coordinated alongside `#710` LikeC4 and `#960` GitHub Next Projections).

**Authority boundary:** TraceMap canonical facts (`scan-manifest.json`, `facts.ndjson`) and reducers remain the sole evidence authority. Archify is an optional, replaceable visualization consumer. Rendering establishes neither static correctness, runtime dispatch, execution, nor migration authority.

## Scope & Guarantees

- **Zero npm dependencies** (Node ESM; tested on pinned Node `24.22.1`, zero edits to TraceMap scanner/reducer/schemas/CLI).
- **Strict fail-closed input handling (`lib/strict-json.mjs`, `lib/evidence.mjs`):**
  - Streaming chunked NDJSON reader (handles multi-hundred-MiB scans without hitting V8 string limits).
  - Rejects duplicate JSON object keys at every depth, invalid UTF-8, unsafe integers, scan/commit mismatches, duplicate `factId`s, and absolute/machine-local paths.
  - Supports `--expected-fixture-digest <sha256>` verification against a separately retained trusted fixture digest.
- **Epistemic integrity (`lib/project.mjs`, `lib/emit-architecture.mjs`):**
  - Requires BOTH a `Tier1Semantic` `CallEdge` (`csharp.semantic.callgraph.v1`, `SemanticMethodInvocation`) AND a matching `MethodInvoked` witness (`csharp.semantic.methodinvocation.v1`) before labeling a site `[T1] selected`.
  - Groups physical sites by `occurrenceId` + UTF-16 span so same-line calls remain distinct and all cross-tier witnesses stay attached.
  - Never promotes `Tier3SyntaxOrTextual` candidates or `Tier4Unknown` `InvocationUnresolved` sites to resolved targets; keeps `CSharpProjectCoverage` and `AnalysisGap` records at scope level.
  - Suppresses misleading system-role icons (`icon: "none"`), hides Archify's system-role legend (`meta.legend.mode = "hidden"`), and avoids `type: "external"` for unresolved summaries.
- **Provenance & offline rendering (`lib/render.mjs`, `tracemap-to-archify.mjs`):**
  - Emits deterministic `evidence-ledger.json` and `provenance-bundle.json` (with `generatorSha256`, `boundedInputSha256`, `architectureIrSha256`, `evidenceLedgerSha256`).
  - When `--render` is passed with a pinned Archify `v3.3.5` CLI (`--archify-bin`), sets `ARCHIFY_UPDATE_CHECK_DISABLED=1` and `ARCHIFY_UPDATE_NOTICE_DISABLED=1` on the parent process, runs `validate` + `finalize --quality showcase`, refuses any input IR byte mutation (rejecting Archify citation auto-repair), and writes variable execution receipts to a separate `render/run-record.json`.

## Usage

```bash
# 1. List available semantic callers in a finished TraceMap scan
node scripts/archify-proof/tracemap-to-archify.mjs \
  --scan-dir <scan-output-dir> \
  --list-callers

# 2. Generate deterministic Architecture v1 bundle + companion evidence ledger
node scripts/archify-proof/tracemap-to-archify.mjs \
  --scan-dir <scan-output-dir> \
  --caller "<exact-caller-symbol>" \
  --project "<repo-relative-project-path>" \
  --out-dir <fresh-output-dir> \
  --max-components 12 \
  --max-connections 18 \
  --quality showcase

# 3. Optionally validate and finalize offline with pinned Archify v3.3.5
node scripts/archify-proof/tracemap-to-archify.mjs \
  --scan-dir <scan-output-dir> \
  --caller "<exact-caller-symbol>" \
  --project "<repo-relative-project-path>" \
  --out-dir <fresh-output-dir> \
  --render \
  --archify-bin <path-to-archify-v3.3.5>/archify/bin/archify.mjs

# 4. Verify bundle/ledger integrity (fail-closed on tamper)
node scripts/archify-proof/tracemap-to-archify.mjs \
  --verify-bundle <output-dir>
```

## Tests

```bash
# Offline unit, determinism, epistemic, privacy, and tamper tests (zero external deps)
node --test scripts/archify-proof/test/proof1.test.mjs

# Include live Archify v3.3.5 showcase validate + finalize integration test
ARCHIFY_BIN=<path-to-archify-v3.3.5>/archify/bin/archify.mjs \
  node --test scripts/archify-proof/test/proof1.test.mjs
```

See [ARCHIFY_PROOF_1.md](../../docs/validation/ARCHIFY_PROOF_1.md) for the complete Proof #1 validation readout, acceptance gate evidence, baseline comparison against Mermaid and the Static HTML Evidence Explorer, and open human-review gate status.
