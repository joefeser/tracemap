# Archify Proof #3 Implementation State

- **Tracking Issue:** `joefeser/tracemap#1003`
- **Branch:** `feat/archify-proof-3` (isolated Proof #3 worktree based on `origin/dev` at `97e509a29ab6412172e0d0405ba7fd07507185e7`)
- **Status:** Implemented, replayed on 3 public synthetic Web Forms packets, visually inspected (1440px & 390px), PR review findings addressed, and tested (`31/31` live Archify / `28/28` offline).

## Scope Decisions

1. **Input contract:** Consumes TraceMap `webforms-modernization-packet.v1` (`webforms-modernization.json`) strictly read-only with fail-closed `claimLevel === "local-only"` enforcement and RFC 8259 duplicate-key rejection. Zero edits to `src/dotnet/` or `contracts/`.
2. **Paired outputs from a single canonical diagram IR:**
   - Emits `slice-dataflow.json` (Archify Data Flow v1) and `slice-explainer.archify.md` (Archify Explainer v1 embedding `@diagram dataflow id=slice-flow source=slice-dataflow.json` via relative filename, never duplicating graph nodes).
   - Both `evidence-ledger.json` and `provenance-bundle.json` enforce `visibility: "local-only"` and compute `boundedInputSha256` exclusively over privacy-projected packet fields + selection parameters.
3. **3-stage Data Flow layout for Explainer `--browser-check` compliance:**
   - Initial 5-stage prototype passed standalone Data Flow v1 (`6px` floor) but failed Explainer v1 `--browser-check` (`10px` at 1280px / `10.875px` at 1440px) with `7.96px` sublabels and a skipped-stage corridor blocker.
   - Compact 3-stage layout (`Client & Surfaces` / `Surface & Controls` -> `Server Execution` -> `State & Gaps [T4]` / `Explicit Gaps [T4]`) passes BOTH standalone Data Flow v1 (`visual-check --require-provenance`) AND Explainer v1 `--browser-check` with `0` diagnostics across all 3 synthetic fixtures.
4. **Strict hold / non-integration:** Zero references or integration with Modernization Kit, Chopin, Who-Decides, Upgrade Authority, or the existing migration pilot.

## Oddities & Notes

- Archify `visual-check` does not accept `--no-update-notice` (rely on `ARCHIFY_UPDATE_NOTICE_DISABLED=1`).
- At `390px` mobile width, Archify's standalone Data Flow canvas and long monospace Explainer identifiers clip horizontally; desktop (`>= 1280px`) is the validated operator viewport.
- Replay artifacts remain isolated under `/tmp/tracemap-archify-proof3-run/` (never committed).

## Validation Completed

- Live replay + repeat determinism + `--verify-bundle` + `visual-check --require-provenance` + Chrome 1440px/390px screenshots on:
  - `samples/webforms-reading-room`
  - `samples/vb-webforms-sample`
  - `samples/webforms-service-post` (`--webforms-iis-mount '/Portal/Desk=.'`)
- `node --test scripts/archify-proof/test/proof1.test.mjs scripts/archify-proof/test/proof2.test.mjs scripts/archify-proof/test/proof3.test.mjs`: `28/28` offline (`3` skipped), `31/31` with `ARCHIFY_BIN` (`v3.3.5`).
- `bash scripts/check-private-paths.sh`: passed.
- `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj -c Debug -warnaserror --filter FullyQualifiedName~WebFormsModernizationPacket`: passed.
