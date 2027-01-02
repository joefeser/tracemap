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
node --test scripts/archify-proof/test/proof1.test.mjs scripts/archify-proof/test/proof2.test.mjs scripts/archify-proof/test/proof3.test.mjs

# Include live Archify v3.3.5 showcase validate + finalize (+ Explainer --browser-check) tests
ARCHIFY_BIN=<path-to-archify-v3.3.5>/archify/bin/archify.mjs \
  node --test scripts/archify-proof/test/proof1.test.mjs scripts/archify-proof/test/proof2.test.mjs scripts/archify-proof/test/proof3.test.mjs
```

## Proof #2: SQL Data Flow v1 (`tracemap-sql-to-archify.mjs`)

Bounded SQL evidence follow-up tracked under `joefeser/tracemap#998` (coordinated alongside `#996`, `#908`, `#710`, and `#960`).

- **Mode 1 (`--mode native-scan`):** Consumes `scan-manifest.json` + `facts.ndjson` (plus optional independent `public-slice.json` admission receipt). Keeps absent SQL joins absent (zero fabricated SQL target edges or per-file `AnalysisGap` facts), shows incidental `Tier3` candidates honestly, and separates compiled `Tier1Semantic` ADO.NET operations from paired `Tier4Unknown` gaps (`DatabaseOperationTargetUnavailable`, `dynamic-sql-boundary`).
- **Mode 2 (`--mode source-binding`):** Consumes a separately admitted local-only `sqlserver-source-binding/1` report (`binding.local.json`), enforces `visibility: "local-only"` fail-closed, keeps the 5 AST wrapper steps and conditional positional parameter at `Tier3SyntaxOrTextual`, keeps declared SQL definitions/references at `Tier2Structural`, and preserves all explicit `Tier4Unknown` gaps.
- **Legend safety:** Explicitly overrides `meta.legend.entries` for every active `dataflow` variant so Archify's default `dashed` label (`"async batch"`) never appears, and fails closed if delivered HTML contains `"async batch"`.

```bash
# 1. Native scan (absent SQL join stays absent; optional independent slice receipt)
node scripts/archify-proof/tracemap-sql-to-archify.mjs \
  --mode native-scan \
  --scan-dir <scan-output-dir> \
  --slice-receipt <public-slice.json> \
  --out-dir <fresh-output-dir> \
  [--render --archify-bin <path-to-archify-v3.3.5>/archify/bin/archify.mjs]

# 2. Separately admitted local-only conditional source-to-SQL binding
node scripts/archify-proof/tracemap-sql-to-archify.mjs \
  --mode source-binding \
  --binding-json <binding.local.json> \
  --out-dir <fresh-output-dir> \
  [--render --archify-bin <path-to-archify-v3.3.5>/archify/bin/archify.mjs]

# 3. Verify bundle/ledger integrity (fail-closed on tamper)
node scripts/archify-proof/tracemap-sql-to-archify.mjs \
  --verify-bundle <output-dir>
```

## Proof #3: Web Forms Data Flow v1 + Explainer v1 (`tracemap-webforms-to-archify.mjs`)

Bounded local-only Web Forms modernization evaluation tracked under `joefeser/tracemap#1003` (coordinated alongside `#998`, `#996`, `#710`, and `#960`).

- **Input:** Consumes a local-only TraceMap `webforms-modernization-packet.v1` (`webforms-modernization.json`) and enforces `claimLevel === "local-only"` fail-closed.
- **Complementary outputs from one canonical IR:** Emits a compact 3-stage Data Flow v1 IR (`slice-dataflow.json`) separating client surfaces/behaviors (`[T2]`/`[T3]`), server handlers/composition (`[T1]`/`[T2]`/`[T4] Handler Unavail`), and server control-state mutations / explicit `Tier4Unknown` gaps, paired with an Explainer v1 operator briefing (`slice-explainer.archify.md`) that embeds `slice-dataflow.json` via relative `@diagram dataflow source=slice-dataflow.json`, guided `@steps`, a Client vs. Server evidence table, gap counts/non-claims, and an `ownerQuestions` checklist preserving `ownerNamingRequired=true`.
- **Offline verification:** When `--render` is passed with pinned Archify `v3.3.5`, validates and finalizes both Data Flow v1 and Explainer v1 (explicitly requesting `--browser-check`), refuses input mutation or `"async batch"` defaults, and records local-only execution metadata separately in `render/run-record.json`.

```bash
# 1. Generate deterministic local-only Data Flow + Explainer bundle & evidence ledger
node scripts/archify-proof/tracemap-webforms-to-archify.mjs \
  --packet-json <webforms-modernization.json> \
  --out-dir <fresh-output-dir> \
  [--render --archify-bin <path-to-archify-v3.3.5>/archify/bin/archify.mjs]

# 2. Verify bundle/ledger integrity (fail-closed on tamper or non-local visibility)
node scripts/archify-proof/tracemap-webforms-to-archify.mjs \
  --verify-bundle <output-dir>
```

See [ARCHIFY_PROOF_1.md](../../docs/validation/ARCHIFY_PROOF_1.md), [ARCHIFY_PROOF_2.md](../../docs/validation/ARCHIFY_PROOF_2.md), and [ARCHIFY_PROOF_3.md](../../docs/validation/ARCHIFY_PROOF_3.md) for the complete validation readouts, acceptance evidence, and open human-review gate status.
