# Archify Proof #2 Implementation State

- **Issue:** `joefeser/tracemap#998` (follow-up to `#996` / PR `#997`)
- **Branch:** `feat/archify-proof-2`
- **Base commit:** `58721896b11ab0aa4b17d5b8effbcaa3963ffae1` (`origin/dev`)
- **Pinned toolchain:** Node `24.22.1`, `.NET 10.0.302`, Archify `v3.3.5` (offline)

## Scope Decisions

1. Extended `scripts/archify-proof/lib/render.mjs` with `renderDiagramWithArchify` supporting both `architecture` and `dataflow` while preserving `renderWithArchify` backward compatibility for Proof #1.
2. Added zero-dependency SQL Data Flow v1 modules:
   - `scripts/archify-proof/lib/sql-evidence.mjs`
   - `scripts/archify-proof/lib/project-sql.mjs`
   - `scripts/archify-proof/lib/emit-dataflow.mjs`
   - `scripts/archify-proof/tracemap-sql-to-archify.mjs`
   - `scripts/archify-proof/test/proof2.test.mjs`
3. Kept zero modifications to `src/dotnet/`, `contracts/`, upstream `tt-a1i/archify`, main working tree, and migration pilot.
4. Enforced all Codex Round 2 Proof #2 epistemic rules:
   - Absent native SQL joins remain absent (zero incoming arrows to `No Admitted SQL Join` and `Outside Inventory`).
   - Outside-inventory `.SqlDataProvider` is attributed via `public-slice.json` vs `FileInventoried`/`RepoScanned`, never via a fabricated per-file `AnalysisGap`.
   - Local-only `binding.local.json` enforces `visibility: "local-only"` fail-closed and preserves `Tier3SyntaxOrTextual` conditional status, `Tier2Structural` declared SQL objects, and all 13 `Tier4Unknown` gaps.
   - `meta.legend.entries` overrides every active variant truthfully; `renderDiagramWithArchify` fails closed if `"async batch"` appears in delivered HTML.
   - Enforces Archify's 5-row-per-stage ceiling (`row` 0..4) and 168px showcase stage band width.

## Validation Performed

- Replayed all three fixtures offline in `/tmp/tracemap-archify-proof2-run/`:
  - DNN `v9.13.8` (`33b8fbe4`) 12-file SQL slice native scan (`6,077` facts, `validate_slice.py` PASS)
  - DNN `GetRoleGroups` local-only `sqlserver-source-binding compare` (`binding.local.json`)
  - Synthetic compiled control `samples/dnn-sql-validation/csharp/Contracts.csproj` (`527` facts, `Level1SemanticAnalysis`)
- Verified byte-identical `evidence-ledger.json` and `provenance-bundle.json` across fresh repeat directories for all three fixtures.
- Verified Archify `v3.3.5` `validate`, `finalize --quality showcase`, `visual-check --require-provenance`, and Chrome `1440px` / `390px` visual inspection.
- Verified `proof1.test.mjs` + `proof2.test.mjs`: 17/17 offline (+2 skipped), 19/19 with live `ARCHIFY_BIN`.

## Follow-Up / Hold Items

- Proof #1 Gate 5 human study and Proof #2 reviewer evaluation remain pending before authorizing standalone packaging (`tracemap-archify`), community registry submission, or downstream integrations.
