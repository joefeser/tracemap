# Archify Proof #1 Validation Readout (#996)

**Status:** Automated Gates 1–4 **PASSED**; Gate 5 (**2-reviewer counterbalanced human study**) **PENDING owner/reviewer execution**.  
**Disposition:** Keep as a bounded, removable feasibility experiment (`scripts/archify-proof/`). Hold standalone repository creation, package publication, upstream `tt-a1i/archify` community registration, Proof #2 (SQL), Explainer v1, `compare architecture`, and all downstream integrations (`Modernization Kit`, `Chopin`, `Who-Decides`) until Gate 5 confirms measurable reviewer improvement over TraceMap's existing Mermaid export and Static HTML Evidence Explorer.

**Authority boundary:** TraceMap canonical artifacts (`scan-manifest.json`, `facts.ndjson`) and reducers remain the sole evidence authority. Archify is an optional, replaceable visualization consumer. Rendering establishes neither static correctness, runtime dispatch, execution, nor migration authority.

## Portfolio Relationship

- **Tracking issue:** `#996` (*Evaluate Archify Architecture v1 for reviewing a partial DNN call neighborhood*)
- **Related:** `#710` (LikeC4 architecture navigation, nested views and exports)
- **Related:** `#960` (GitHub Next Projections before/after change comparison, including lost coverage vs. removal)

This experiment tests a narrower single-snapshot communication problem without adding a new general graph model or closing `#710` or `#960`. Zero changes were made to TraceMap's scanner, reducer, storage, CLI, or canonical schemas (`src/dotnet/` untouched).

## Pinned Environment & Inputs

| Component | Pinned Version / Revision |
|---|---|
| TraceMap CLI base | `443b8698d1f084c416ef2a691c55f3e803b7677b` |
| .NET SDK | `10.0.302` |
| Node.js (translator & tests) | `24.22.1` (zero npm dependencies) |
| Archify CLI (local external checkout) | `3.3.5` (`ARCHIFY_UPDATE_CHECK_DISABLED=1`, `ARCHIFY_UPDATE_NOTICE_DISABLED=1`) |
| Public DNN fixture | `dnnsoftware/Dnn.Platform` `v9.13.8` (`33b8fbe440ab665b8423599789db1f34d2a500fc`), 1,402 files (`DNN Platform/Library`, `DNN Platform/Admin Modules/Dnn.Modules.Console`, `SolutionInfo.cs`; no restore, build, or execution) |
| Synthetic SDK controls | Committed `samples/csharp-comparison/sdk/` (`App/Caller.cs` lines 20–21 `WriteByte` overloads, line 23 `late.Run()`, line 30 duplicate `Tools.One()` calls) |

No upstream DNN source files, compiled binaries, large rendered HTML artifacts, or machine-local paths are committed to this repository.

## Gate 1 — Replay & Frozen Scope

### Observed Replay Counts (`443b8698d` on DNN `33b8fbe4`, 1,402 files)

| Metric | Observed Count | Notes |
|---|---:|---|
| `scan-manifest.json` `analysisLevel` | `Level1SemanticAnalysisReduced` | `buildStatus: FailedOrPartial`; 8 redacted `knownGaps` |
| Total `facts.ndjson` rows / size | `455,066` rows (`694.5 MiB`) | Required streaming chunked NDJSON ingestion (`lib/evidence.mjs`) to stay under V8's string limit |
| `InvocationName` (`Tier3SyntaxOrTextual`) | `34,908` | `34,665` Library + `243` Admin Console |
| `MethodInvoked` (`Tier1Semantic`) | `14,253` | `14,233` Library + `20` Admin Console (exact match to prior differential rerun) |
| `InvocationUnresolved` (`Tier4Unknown`) | `20,674` | `20,451` Library + `223` Admin Console |
| `AnalysisGap` (`Tier4Unknown`) | `102,263` | Retained at scope level only; never attributed as synthetic per-site call edges |
| `CSharpProjectCoverage` (`DotNetNuke.Library.csproj`) | `load=partial`, `analyzed=1393`, `eligible=unknown` | `tfm=unknown`, `config=unknown`, `diagnostic=CS0246`, `workspaceDiagnostic=ProjectInputUnavailable` |
| `CSharpProjectCoverage` (`Dnn.Modules.Console.csproj`) | `load=partial`, `analyzed=6`, `eligible=unknown` | `tfm=unknown`, `config=unknown`, `diagnostic=CS0246`, `workspaceDiagnostic=ProjectInputUnavailable` |

### Frozen Proof #1 Caller Neighborhood

- **Caller:** `global::DotNetNuke.UI.Modules.ModuleHost.TryLoadCached()`
- **Project:** `DNN Platform/Library/DotNetNuke.Library.csproj`
- **Source span:** `DNN Platform/Library/UI/Modules/ModuleHost.cs:425-458` (`MethodDeclared`)
- **Selection rule:** 1-hop outgoing calls, caps `maxComponents=12`, `maxConnections=18`, deterministic ordinal ordering
- **Observed physical sites (`13` total, `0` omitted):**
  - **`9` `Tier1Semantic` sites across `7` distinct DotNetNuke targets** (each backed by both `csharp.semantic.callgraph.v1` `SemanticMethodInvocation` and `csharp.semantic.methodinvocation.v1` `MethodInvoked`):
    - `E1`: `ModuleInfo.GetEffectiveCacheMethod()` (2 sites: L431, L435)
    - `E2`: `ModuleCachingProvider.Instance(string)` (2 sites: L431, L435)
    - `E3`: `Exceptions.LogException(Exception)` (1 site: L446)
    - `E4`: `ModuleCachingProvider.GenerateCacheKey(int, SortedDictionary<string, string>)` (1 site: L434)
    - `E5`: `ModuleCachingProvider.GetModule(int, string)` (1 site: L435)
    - `E6`: `IModuleControlPipeline.CreateCachedControl(string, ModuleInfo)` (1 site: L453)
    - `E7`: `ModuleHost.RestoreCachedClientResourceRegistrations(string)` (1 site: L452)
    - Note: L431 (2 sites) and L435 (3 sites) exercise real same-line multi-occurrence disambiguation inside DNN itself.
  - **`1` `Tier3SyntaxOrTextual` syntax-only site:**
    - `E8`: `SortedDictionary<string, string>` (L432, `csharp.syntax.callgraph.v1` `SyntaxObjectCreation`, no semantic witness)
  - **`3` `Tier4Unknown` `InvocationUnresolved` sites** (grouped into one explicitly labeled non-target summary node, never inventing targets):
    - `E9`: L432 (`ToString`), L439 (`GetString`), L454 (`Add`) — each retains both its `csharp.workspace.unknown.v1` `InvocationUnresolved` witness and its co-located `Tier3` syntax invocation name at the exact same `occurrenceId`.

## Gate 2 — Truth, Epistemic Attribution & SDK Controls

Verified by automated tests (`scripts/archify-proof/test/proof1.test.mjs`) and live execution against a scanned build of `samples/csharp-comparison/sdk`:

1. **`WriteByte` overload separation (`App/Caller.cs:20-21`):**
   - L20 (`stream.WriteByte((byte)1)`): retained as `Tier1Semantic` `global::System.IO.MemoryStream.WriteByte(byte value)` (`System.Private.CoreLib`, `occurrenceId: cs1-ad0db2b95c4d333fc23992f7badaf752`).
   - L21 (`stream.WriteByte("x")`): retained separately as `Tier1Semantic` `global::Client.Buffer.WriteByte(string label)` (`App`, `occurrenceId: cs1-6ce5931ee39c734993f143316bf1f962`).
   - Note: With `maxComponents=12`, `Caller.Check` (15 distinct targets) deterministically omitted 4 single-site targets (including `MemoryStream.WriteByte`) and recorded all 4 verbatim in `evidence-ledger.json` `omissions.omittedTargets` and the `Selection Caps & Omissions` card. Running the SDK control with `--max-components 16` displayed all 15 targets (`omittedTargetCount: 0`) and passed `showcase` finalization.
2. **Same-line multi-occurrence preservation (`App/Caller.cs:30`):**
   - `Tools.One(); Tools.One();` retained as two distinct physical sites (`cs1-eff4117c2ec4e9b7aadacaf8333c58af` at `startUtf16: 632` and `cs1-3189359845369bd10517e5ea64a004e4` at `startUtf16: 645`), each preserving all semantic + syntax witness `factId`s.
3. **Dynamic unresolved control (`App/Caller.cs:23`):**
   - `late.Run()` stayed `Tier4Unknown` (`InvocationUnresolved`, `variant: "dashed"`), never promoted to `Tier1`.
4. **Strict Tier1 witness join & visual-role safeguards:**
   - Refuses `Tier1Semantic` classification if a `CallEdge` lacks a matching `MethodInvoked` witness.
   - Suppresses misleading system-role icons (`icon: "none"` on all components) and hides Archify's system-role legend (`meta.legend.mode = "hidden"`).
   - Never uses `type: "external"` for unresolved call summaries (avoiding implication of a real external dependency).
   - Every edge carries a visible ledger key (`E1..En`) plus explicit tier text (`[T1] selected`, `[T3] candidate`, `[T4] unresolved`) independent of color.

## Gate 3 — Reproducibility, Provenance & Privacy

- **Determinism verified:** Two independent runs in fresh directories produced byte-identical `evidence-ledger.json` and `provenance-bundle.json` for both DNN and SDK fixtures:
  - DNN (`ModuleHost.TryLoadCached()`):
    - `generatorSha256`: `6aa0b913d7f5d59816077d3cbe2bcdc4d2d2be006a579cd6ba25db7d560f1b34`
    - `boundedInputSha256`: `bfeb2300fb2bac2d29449e7dd5539eee058916866b2cd79ac0e8c4cabd2f1180`
    - `architectureIrSha256`: `cb12dbb8d17c21a1e9a273f1c20fea0fa03a85d6890c95347ba1ccb8b7f485c0`
    - `evidenceLedgerSha256`: `5b78620fc8599111d7b2c7f57d8d16e8d4fd9abc6e1f428f02bf71ad8c7bd37b`
    - `provenanceBundleSha256`: `06aef35d929e5ad8b19bae105d02b019fd57660bd87d13347adc38e146ebef6c`
  - SDK full control (`Caller.Check`, `--max-components 16`):
    - `boundedInputSha256`: `90391def5a119efedd254cab656332b4085b1043f26308017707c776063ce63d`
    - `architectureIrSha256`: `f3b8a49d7ff7d792fa5a6be5f25afca6f5a1130860d33b017271c55c5c65c5e3`
- **Provenance separation:** Variable execution metadata and delivered HTML digests are written separately to `render/run-record.json` (carrying exact `generatorSha256`, `boundedInputSha256`, `evidenceLedgerSha256`, and `archifyCliSha256`, verified by `--verify-bundle`).
- **Fail-closed checks verified by unit tests:** Duplicate JSON keys at any depth, mismatched `scanId`/`commitSha`, duplicate `factId`, wrong `--expected-fixture-digest`, 1-byte bundle/ledger tampering, and machine-local absolute paths are all rejected.
- **Private-path guard:** `scripts/check-private-paths.sh` passed with zero matches.

## Gate 4 — Rendering, Offline Finalization & Visual Review

Executed with pinned Archify `v3.3.5`, `ARCHIFY_UPDATE_CHECK_DISABLED=1`, `ARCHIFY_UPDATE_NOTICE_DISABLED=1`, `--quality showcase`, `--no-update-notice`, and zero manual coordinates:

- **`validate architecture --with-layout`:** `ok` (zero schema or layout errors).
- **`finalize architecture --quality showcase`:** `status: "pass"` across all gates (`validate`, `deliver`, `check --require-provenance`, `browser-check --require-provenance`).
- **Input integrity:** `inputIrSha256Before === inputIrSha256After` (`inputIrUnmodified: true`), zero Archify citation `autoRepair` events. Citations stay in the companion ledger (the DNN replay checkout has no `origin` remote for Archify's `repository-evidence.mjs` check; no `origin` was fabricated).
- **`visual-check --require-provenance`:** `status: "pass"`, `ok: true`, zero primary label collisions, `readabilityOk: true` (`minimumProjectedNodeTextPx >= 6.008px`, `minimumProjectedNonEdgeTextPx >= 7.886px`, `overflowX: false` at desktop 1440px and 2048px).
- **Perceptual visual inspection (1440px desktop & 390px narrow mobile captures):**
  - **1440px desktop (DNN, 10 components):** Entire neighborhood fits cleanly on one screen; solid emphasized `T1` edges (`E1..E7`) and dashed `T3`/`T4` edges (`E8`, `E9`) separate visually at a glance; method names render cleanly after placing owning types in `sublabel` (only the 40-char `RestoreCachedClientResourceRegistrations` and `SortedDictionary<string,string>` slightly ellipsize, with full text in the Semantic Passport and bottom `Ledger Key Index` card).
  - **1440px desktop (SDK full control, 16 components):** Passed `showcase`, but 16 components produced a tall vertical fan-out (>1700px tall) requiring vertical scrolling—empirically validating the Proof #1 cap of `<=12` components for single-screen comprehension.
  - **390px narrow mobile (observed limitation):** Archify's fixed-viewBox architecture canvas (`719px` wide) overflows a `390px` phone viewport horizontally, and long unbreakable SHA/project tokens in bottom cards wrap tightly. Documented as a real narrow-viewport limitation of Archify Architecture v1.

## Gate 5 — Comparative Readout vs. Mermaid & Static HTML Explorer

### Measured Artifact Comparison on Identical DNN `33b8fbe4` Scan

| Surface | Artifact Footprint | `ModuleHost.TryLoadCached` Visibility | Epistemic / Uncertainty Separation |
|---|---|---|---|
| **Baseline `tracemap export --format mermaid`** | `relationships.mmd` (`4,141` lines) | **`0` matches** — omitted by the whole-repo 500-edge sample (`IndexExporter.cs`) | Whole-repo edge sample; requires filtering/re-exporting to inspect a specific caller |
| **Baseline `tracemap explorer generate`** | `435 MiB` total (`index.html` `41 MiB`, `explorer-data.json` `344 MiB`, `explorer-manifest.json` `50 MiB`, `102,267` gaps) | Present in bulk data, but requires searching 455K facts; no-JS baseline shows first 200 rows | Preserves coverage/gaps/redactions faithfully (`public-demo` profile), but tabular rather than topological |
| **Proof #1 Archify Architecture v1 + Ledger** | `0.95 MiB` offline HTML (`950,716` bytes) + `~45 KiB` ledger/bundle | **100% focused 1-hop view** (10 components, 9 edges, 13 sites, `0` omitted) | Distinct solid vs. dashed strokes + `[T1]`/`[T3]`/`[T4]` labels + coverage/gap/omission/ledger cards |

### Open Human Gate (Required Before Any Further Investment)

Automated verification cannot substitute for human comprehension measurements. Per the reconciled Proof #1 gate, **Gate 5 remains PENDING** until two reviewers complete the counterbalanced review test (supplying the exact same selected `ModuleHost.TryLoadCached()` rows + ledger to Mermaid + Explorer vs. Archify + ledger, reversing presentation order) and confirm:

1. Both reviewers correctly identify a compiler-selected signature and witness, explain a candidate's limitation, and identify the unresolved calls and partial-coverage boundary with Archify;
2. Zero false certainty (no runtime or completeness over-claim); and
3. Either fewer total errors without more total time, or equal correctness with at least 20% less total time.

## Engineering Cost & Lessons Learned

- **Real-world NDJSON scale:** DNN's 1,402-file scan produced a `694.5 MiB` `facts.ndjson`, which exceeded V8's ~512 MiB string ceiling under naive `readFileSync`. Implementing chunked streaming (`lib/evidence.mjs`) solved this cleanly with zero dependencies and ~10s processing time per full DNN pass.
- **Label ergonomics:** Archify's 256px max auto-sized component width ellipsizes `Type.Method(params)` strings on real enterprise .NET names. Placing concise `Method(params)` in `label` and `OwnerType · Assembly · N sites` in `sublabel` resolved truncation on almost all nodes while keeping overloaded signatures distinct.
- **No TraceMap core coupling needed:** Existing `scan-manifest.json` + `facts.ndjson` (plus `CSharpProjectCoverage` and `occurrenceId` spans from `443b8698d`) supported the entire proof with zero changes to `src/dotnet/`.

## Verification Commands

```bash
# 1. Offline unit, determinism, epistemic, privacy, and tamper tests (zero external deps)
node --test scripts/archify-proof/test/proof1.test.mjs

# 2. Private-path guard
bash scripts/check-private-paths.sh

# 3. Optional live Archify v3.3.5 showcase gate (requires local Archify v3.3.5 checkout + Chrome)
ARCHIFY_BIN=<path-to-archify-v3.3.5>/archify/bin/archify.mjs \
  node --test scripts/archify-proof/test/proof1.test.mjs
```
