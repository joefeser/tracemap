# Archify Proof #3 Validation Readout: Web Forms Modernization Data Flow v1 + Explainer v1

- **Tracking issue:** `joefeser/tracemap#1003` (bounded follow-up to Proof #1 `#996` / PR `#997` and Proof #2 `#998` / PR `#999`; coordinated alongside `#710` and `#960`)
- **Status:** Automated proof complete; **publication, community registration, and downstream product integration remain on HOLD** pending human operator review
- **Scope boundary:** Independent local-only TraceMap/Archify evaluation over public synthetic Web Forms samples. **Zero integration** with Modernization Kit, Chopin, Who-Decides, Upgrade Authority, or the existing migration pilot. **Zero edits** to TraceMap core (`src/dotnet/`, `contracts/`) or upstream `tt-a1i/archify`.

## 1. Authority & Local-Only Boundary

TraceMap's `webforms-modernization-packet.v1` artifact (`webforms-modernization.json`) and its underlying scan facts remain the sole static evidence authority. Archify Data Flow v1 (`slice-dataflow.json` -> `slice-dataflow.html`) and Explainer v1 (`slice-explainer.archify.md` -> `slice-explainer.html`) are optional, replaceable local-only visualization consumers.

- Every Proof #3 derived artifact (`evidence-ledger.json`, `provenance-bundle.json`, `render/run-record.json`, `render/slice-dataflow.html`, `render/slice-explainer.html`) enforces **`visibility: "local-only"`** fail-closed, matching `docs/WEBFORMS_MODERNIZATION_PACKET.md`.
- `boundedInputSha256` hashes **only** the privacy-projected packet evidence and explicit selection parameters, never raw unprojected packet bytes or host paths.
- Neither diagram nor Explainer prose invents business behavior, business capability names (`ownerNamingRequired=true` stays explicit), server handlers for `handler-unavailable` chains, or backend persistence terminals.

## 2. Pinned Environment

| Tool | Pinned Version / Revision | Notes |
| --- | --- | --- |
| TraceMap base commit | `97e509a29ab6412172e0d0405ba7fd07507185e7` | `dev` after Proof #2 (`#999`) |
| .NET SDK | `10.0.302` | Used to run `tracemap scan` + `tracemap webforms-modernization` on synthetic samples |
| Node.js | `v24.22.1` | Zero npm dependencies (`scripts/archify-proof/`) |
| Archify CLI | `v3.3.5` (local offline checkout) | Run with `ARCHIFY_UPDATE_CHECK_DISABLED=1`, `ARCHIFY_UPDATE_NOTICE_DISABLED=1`, `--no-update-notice`, and `--browser-check` |
| Headless browser | Local Google Chrome | Used for Archify `--browser-check`, `visual-check --require-provenance`, and 1440px/390px perceptual screenshots |

## 3. Public Synthetic Fixtures Replayed

All three public synthetic TraceMap Web Forms fixtures were scanned cleanly in isolated temporary git repositories (`tracemap scan` followed by `tracemap webforms-modernization`), then translated and rendered offline with `scripts/archify-proof/tracemap-webforms-to-archify.mjs`:

| Fixture | Packet Profile | Diagram Shape (Stages / Nodes / Flows) | Data Flow v1 (`finalize` + `visual-check`) | Explainer v1 (`finalize --browser-check`) | Repeat-Run Determinism |
| --- | --- | --- | --- | --- | --- |
| `samples/webforms-reading-room` | 1 Page (`Shelves.aspx`), 2 client behaviors (`POST PreviewOrder.ashx`, `sortable:update`), 1 resolved VB handler (`PreviewOrder.ProcessRequest`), 2 declared custom controls (`DeskNotice`, `ShelfCards`), 8 `Tier4Unknown` gaps, 7 owner questions | `3 stages / 8 nodes / 4 flows` | `pass` (`visual-check`: `pass`, 0 warnings, route review: `none`) | `pass` (`validate`, `deliver`, `check`, `browser-check`: all `pass`, 0 diagnostics) | Byte-identical (`evidence-ledger.json`, `provenance-bundle.json`, `slice-dataflow.json`, `slice-explainer.archify.md`) |
| `samples/vb-webforms-sample` | 1 Page (`Default.aspx`), **0 client behaviors**, 6 resolved VB postback/lifecycle chains, 2 server control-state mutations (`StatusLabel.text`, `HeadingLabel.text`), 11 `Tier4Unknown` gaps, 8 owner questions | `3 stages / 12 nodes / 8 flows` (2 chains omitted by stage cap & recorded in ledger) | `pass` (`visual-check`: `pass`, 0 warnings) | `pass` (`validate`, `deliver`, `check`, `browser-check`: all `pass`, 0 diagnostics) | Byte-identical |
| `samples/webforms-service-post` (with `--webforms-iis-mount '/Portal/Desk=.'`) | 2 surfaces (`Layout.master`, `Page.aspx`), 2 AngularJS `$http` POST candidates (`Api/Save.ashx`), **2 `handler-unavailable` chains (0 server handlers proven)**, 29 `Tier4Unknown` gaps | `3 stages / 5 nodes / 1 flow` | `pass` (`visual-check`: `pass`, 0 warnings, route review: `none`) | `pass` (`validate`, `deliver`, `check`, `browser-check`: all `pass`, 0 diagnostics) | Byte-identical |

### Verified Replay Digests

`generatorSha256` (all three runs): `9abf53a35e669f72072be08d76ab3ad9f7449920fdb4d82f660546dbae6e46bb`

| Fixture | `fixtureDigest` | `boundedInputSha256` | `dataflowIrSha256` | `explainerMarkdownSha256` |
| --- | --- | --- | --- | --- |
| `webforms-reading-room` | `4e769c84540c…` | `0ae489c9e12b…` | `d8d2fca189d3…` | `5fca0de56b1c…` |
| `vb-webforms-sample` | `66ce8592e427…` | `534f0bd8debf…` | `fb2cfdfd4014…` | `0c8a76b481cc…` |
| `webforms-service-post` | `2e7403adc01b…` | `5e32beaaa230…` | `3766077b9f48…` | `bfecca68bdf4…` |

All three runs verified:
- Zero input byte mutation on both `render/slice-dataflow.json` and `render/slice-explainer.archify.md` (`autoRepair` refused).
- Zero occurrences of Archify's default `"async batch"` string in either delivered HTML file (explicit `meta.legend.entries` override enforced).
- `--verify-bundle` passed on both rendered and non-rendered output directories.

## 4. Key Empirical Finding: Embedding Data Flow v1 Inside Explainer v1

During initial live `--browser-check` validation on `webforms-reading-room`, a 5-stage Data Flow v1 diagram (`Surfaces -> Client -> Handlers -> Server Effects -> Gaps`, `viewBox` width `1040`) passed standalone Data Flow v1 gates (`6px` readability floor) but **failed** Explainer v1 `--browser-check` (`explainer/browser-readability`, `explainer/browser-diagram-fit`, `explainer/browser-diagram-text`):

- Explainer v1 enforces a strict native-preview floor of `>= 10px` at `1280px` viewport (`1182px` panel) and `>= 75%` of `14.5px` body text (`10.875px`) at `1440px` viewport (`1246px` panel).
- At 5 stages (`viewBox` width `1040`), Archify's `7px` SVG sublabels scaled down to `7.96px` (`1280px`) and `8.39px` (`1440px`), and an intermediate stage also created a corridor blocker between resolved handlers and `DownstreamWithoutSupportedTerminal`.
- Refactoring the projection to a **compact 3-stage layout** (`01 / Client & Surfaces` or `01 / Surface & Controls` -> `02 / Server Execution` -> `03 / State & Gaps [T4]` or `03 / Explicit Gaps [T4]`) eliminated all corridor blockers and kept the SVG `viewBox` narrow enough that **the exact same single canonical `slice-dataflow.json`** passes BOTH standalone Data Flow v1 AND embedded Explainer v1 `--browser-check` at `1280px` and `1440px` (light and dark themes) with `0` diagnostics.

## 5. Operator Comprehension Evaluation: Data Flow v1 + Explainer v1

**Core question:** *Does the combined Data Flow v1 diagram + Explainer v1 briefing help a human modernization operator understand a migration slice, its evidence gaps, and its open decisions without reading the entire codebase?*

### Verdict: **YES for initial slice triage and decision framing on desktop (`>= 1280px`), strictly as a companion to TraceMap's canonical packet/ledger.**

1. **Where the pair meaningfully beats a standalone diagram:**
   - **Data Flow v1 alone** gives an immediate visual split between client markup/script (`[T2]`/`[T3]`), server handlers/controls (`[T1]`/`[T2]`), server mutations (`[T3]`), and explicit `Tier4Unknown` gaps (`[T4]`), and clearly shows when a client event (`sortable:update`) has no proven server target or when server handlers are completely unresolved (`[T4] Handler Unavail`). However, a diagram alone cannot carry exact file:line citations for every rule, the full gap classification breakdown, or actionable operator questions.
   - **Explainer v1** turns that single diagram into a structured modernization briefing without duplicating the graph (`@diagram dataflow id=slice-flow source=slice-dataflow.json`):
     - The top `@answer` block immediately frames scope, `local-only` status, `buildStatus`, `commitSha`, `ownerNamingRequired=true`, and gap count before the operator interprets any edge.
     - `@steps` guides an operator sequentially from surface -> client/control trigger -> server handler (or `Handler Unavail`) -> explicit `Tier4Unknown` gaps, highlighting the matching node in the diagram.
     - The **Client vs. Server inventory table** lists every observed behavior with exact `filePath:line`, tier badge (`Tier1`, `Tier3`, `Gap`), and TraceMap `ruleId`, including chains that were omitted from the diagram by the stage-row cap (`vb-webforms-sample`).
     - The **Coverage Gaps & Non-Claims** panel pairs `@facts` with a gap-classification count table and a `warning` callout stating explicitly that absence of a downstream boundary is not proof of absence of server-side persistence.
     - The **Operator Decisions** panel surfaces `ownerNamingRequired` in an `open-question` callout plus every packet `ownerQuestion` as a `- [ ]` review checklist.
2. **Concrete limitations observed during visual inspection (do not overclaim):**
   - **Desktop-first viewport (`>= 1280px`):** At `1440px`, both `slice-dataflow.html` and `slice-explainer.html` render crisply with zero overlap and comfortable legend clearance from the floating `ROUTE | LENS` toolbar. At `390px` mobile width, Archify's standalone diagram clips on the right and long monospace identifiers in Explainer (`reduced-static-webforms-modernization`, PascalCase gap names like `EvidenceCoverageLabelUnavailable`) force horizontal clipping or mid-word wraps. Operators should review slices on desktop viewports.
   - **Dense slices still require the companion ledger/packet:** When a page has more than 4–5 handlers (e.g., `vb-webforms-sample` has 6 chains), stage caps omit lower-priority chains from the SVG diagram and record them in `omissions` + the Explainer table + `evidence-ledger.json`.
   - **Static evidence ceiling remains unchanged:** Neither view proves runtime event firing, browser script execution, IIS routing outside operator mounts, or off-repo database writes. An operator still has to inspect code or run environment checks to close each `- [ ]` owner question.

## 6. Automated Test Verification

Run locally on pinned Node `v24.22.1`:

- **Offline suite (`proof1.test.mjs` + `proof2.test.mjs` + `proof3.test.mjs`):** `26/26` passing (`3` live Archify tests skipped cleanly when `ARCHIFY_BIN` is unset).
- **Live Archify `v3.3.5` suite (`ARCHIFY_BIN=.../archify.mjs`):** `29/29` passing (`0` failed, `0` skipped), including live Proof #3 Data Flow v1 + Explainer v1 (`--browser-check`), input immutability, zero `"async batch"` string check, and tamper detection.

## 7. Next Gate (Still On Hold)

- Present the rendered local-only `webforms-reading-room`, `vb-webforms-sample`, and `webforms-service-post` briefings for human operator review against raw packet JSON / Markdown reports.
- Do **not** publish a community package, register upstream, or integrate into Modernization Kit, Chopin, Who-Decides, Upgrade Authority, or any live migration pilot until human review approves a concrete next phase.
