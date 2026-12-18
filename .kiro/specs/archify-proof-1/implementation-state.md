# Archify Proof #1 Implementation State (#996)

- **Branch:** `feat/archify-proof-1` (branched from `origin/dev` at `443b8698d1f084c416ef2a691c55f3e803b7677b`)
- **Tracking issue:** `joefeser/tracemap#996`
- **Scope decision:** Isolated, removable zero-dependency Node ESM proof under `scripts/archify-proof/` plus validation readout under `docs/validation/ARCHIFY_PROOF_1.md`. Zero edits to `src/dotnet/`, zero changes to canonical TraceMap schemas, zero upstream Archify contact, zero migration pilot touch.
- **Key oddities encountered and resolved:**
  1. The 1,402-file DNN `v9.13.8` scan produces a `694.5 MiB` `facts.ndjson`, which exceeded V8's string limit under `readFileSync`; switched `lib/evidence.mjs` to chunked 1 MiB streaming reads with incremental SHA-256 hashing.
  2. Archify `finalize` returns `status: "pass"` (not `"ok"`), and `finalize.mjs` starts its own update check on the parent before disabling it on the child; `lib/render.mjs` sets `ARCHIFY_UPDATE_CHECK_DISABLED=1` and `ARCHIFY_UPDATE_NOTICE_DISABLED=1` on the parent, enforces `finalizeReceipt.status === "pass"`, and fails closed if input IR bytes change or `autoRepair` appears.
  3. Long .NET `Type.Method(params)` names ellipsized inside Archify's 256px auto-width boxes; split concise `Method(params)` into `label` and `OwnerType · Assembly · N sites` into `sublabel`.
  4. On `390px` narrow mobile viewports, Archify's `719px` viewBox architecture canvas overflows horizontally; documented honestly as a narrow-viewport limitation in `docs/validation/ARCHIFY_PROOF_1.md`.
- **Validation executed:**
  - `node --test scripts/archify-proof/test/proof1.test.mjs` (Node `24.22.1`): 8/8 pass with `ARCHIFY_BIN` (7/8 pass, 1 skipped offline without `ARCHIFY_BIN`), including regressions for generic containing types, `portableOutput`/`project` path guards, and `render/run-record.json` provenance verification.
  - Live replay on DNN `v9.13.8` (`33b8fbe4`, 1,402 files, `ModuleHost.TryLoadCached()`) and `samples/csharp-comparison/sdk/` (`Caller.Check`): byte-identical repeat runs (`evidence-ledger.json`, `provenance-bundle.json`), `finalize --quality showcase` pass, `visual-check --require-provenance` pass, desktop (1440px) & narrow (390px) screenshots visually inspected.
  - `scripts/check-private-paths.sh`: passed.
- **Open follow-up (blocked on human execution):**
  - Gate 5 two-reviewer counterbalanced human comprehension study comparing Archify + ledger against Mermaid + Static HTML Explorer over the same `ModuleHost.TryLoadCached()` slice before authorizing Proof #2 (`GetRoleGroups` SQL slice), standalone packaging, or community registration.
