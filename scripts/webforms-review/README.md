# Focused Web Forms review workflow

The compatibility pipeline requires a physical review-root path with no linked
ancestors. It rejects linked selected-page destinations (including dangling
links), creates a new temporary file exclusively, and atomically replaces the
page list. These checks protect against pre-existing links; the review directory
must remain operator-controlled during execution, not concurrently modified by
an untrusted process.

For new native .NET source-plus-compiled runs or immutable attachment, use the
[native operator guide](../../docs/WEBFORMS_NATIVE_WORKFLOW.md). It has one
explicit config and run root; it does not discover the newest TEMP folder.
The PowerShell commands below remain the preserved compatibility/recovery
reference until the authorized private Windows comparison passes. Do not mix
their JSONC configuration with the native JSON schema.

For the shortest C# or VB.NET operator path, start with the [Web Forms review
quickstart](../../docs/WEBFORMS_REVIEW_QUICKSTART.md). This file is the full
reference for optional review overlays, exceptional-handler inspection,
diagnostics, limits, and recovery.

New clean runs should use `Initialize-FocusedWebFormsReview.ps1`, validate the
commented JSONC with `Test-FocusedWebFormsReviewConfig.ps1`, then run
`Invoke-FocusedWebFormsPipeline.ps1`. They keep the scan, packet, evidence
corpus, workbench, logs, config, and hashed run receipt under one review root.
Use `Show-FocusedWebFormsReviewStatus.ps1` to print those fixed locations. The
individual commands below remain supported for stage-specific recovery.
They are compatibility and diagnostic entry points, not competing onboarding
flows; do not chain them for a new run when the one-root pipeline applies.
Use `Merge-FocusedWebFormsReview.ps1` only to compose separately authorized web
and backend review roots. After either source root is refreshed, run
`Refresh-FocusedWebFormsMergedReview.ps1` to rebuild the merged packet,
evidence docs, workbench, and receipted page handoffs from those retained
inputs.

This folder documents the supported operator path for turning an existing
focused Web Forms packet into bounded, local source-review pages. The executable
entry points remain in `scripts/` for compatibility with existing work-machine
commands.

For the pinned legacy VB.NET validation sequence, use
[VBNET_BATTLE_TEST.md](VBNET_BATTLE_TEST.md) as a battle-test appendix rather
than the general onboarding path.

## Start here: complete work-machine run

The workflow deliberately creates several folders because each is an immutable
stage with different provenance. Do not delete the evidence-docs corpus after a
successful export: `chunks.jsonl`, `manifest.json`, and `query-recipes.json` are
the retrieval layer used by later handoffs and agents.

### 1. Run the initial scan once

From the TraceMap repository root, run the bounded collector. It prompts for the
private source root, three in-scope folders, and either a solution or explicit
projects. Generic parameterized form:

```powershell
.\scripts\Invoke-FocusedWebFormsReview.ps1 `
  -SourceRoot C:\path\to\authorized-source `
  -WebFormsFolder Web `
  -BackendFolder Backend `
  -ControlsFolder SharedControls `
  -SolutionRelativePath Application.sln
```

The three folder parameters may identify the same directory, including `.` for
a repository-root application. For an old ASP.NET Web Site solution that has no
`.vbproj` or `.csproj`, omit the solution and project parameters and pass
`-Projectless`; this intentionally produces reduced coverage rather than
pretending a semantic compilation was available.

Keep the newest `C:\work\tracemap-output\focused-webforms-<timestamp>` folder.
Its `scan\index.sqlite` is the retained source of truth. The adjacent progress
and summary folders are diagnostics; they do not replace the scan.

### 2. Create the selected-page packet

Create the ignored local configuration once:

```powershell
Copy-Item .\scripts\Run-FocusedWebFormsPageList.example.json .\scripts\Run-FocusedWebFormsPageList.json
notepad .\scripts\Run-FocusedWebFormsPageList.json
.\scripts\Run-AndTriage-FocusedWebFormsPageList.ps1
```

Set `indexPath` to the scan's `scan\index.sqlite`, `outputRoot` to the parent
where generated review folders should live, and `forms` to the selected `.aspx`
paths. Keep the resulting
`webforms-page-list-<timestamp>\webforms-modernization.json`; it is the complete
focused packet for all selected pages, not merely the exception list.

### 3. Export the machine-readable evidence docs

Use the scan index and the exact packet from step 2:

```powershell
dotnet run --project .\src\dotnet\TraceMap.Cli\TraceMap.Cli.csproj -- docs-export `
  --index C:\work\tracemap-output\focused-webforms-<scan>\scan\index.sqlite `
  --webforms-packet C:\work\tracemap-output\webforms-page-list-<packet>\webforms-modernization.json `
  --families webforms-modernization,gap,limitation `
  --out C:\work\tracemap-output\evidence-docs-<run> `
  --format markdown,jsonl
```

Keep the entire `evidence-docs-<run>` folder. In particular, do **not** delete
`chunks.jsonl`; a large file is expected. The manifest binds the corpus to its
scan and declares hashes for the generated outputs.

### 4. Generate the full selected-page workbench

This reads the packet and optionally links the corpus read-only. It does not
rescan source or rewrite the packet/chunks:

```powershell
.\scripts\New-FocusedWebFormsApplicationWorkbench.ps1 `
  -PacketPath C:\work\tracemap-output\webforms-page-list-<packet>\webforms-modernization.json `
  -OutputRoot C:\work\tracemap-output `
  -EvidenceDocsRoot C:\work\tracemap-output\evidence-docs-<run>
```

Open the printed `webforms-application-workbench-<timestamp>\index.html`. It
links one report and one handoff JSON for every selected page. Add
`-IncludeRawSource -SourceRoot C:\path\to\authorized-source` only on an
authorized private machine when bounded working-tree excerpts are needed. The
index uses a compact triage table; expand a row's Diagnostics control for its
retained file, full chain outcomes, boundary and gap counts, review state, and
handoff link.

The workbench also emits a private `application-outliers.html` where each page
alias links to its detailed report and displays its source-relative path. The
separate `application-outliers.shareable.html` and
`application-outliers.shareable.json` contain page aliases, bounded counts,
generic gap classifications, and deterministic review signals only. Retained
paths, symbols, repository identifiers, packet identifiers, scan identifiers,
and commit SHAs are omitted from both shareable artifacts.
Outlier ordering is a review-navigation aid, not runtime evidence, business
priority, or predicted migration effort. Call metrics distinguish retained
projections, unique call facts, and normalized source call sites. Matching semantic
and syntax evidence is collapsed only in the normalized view, and chains at the
256-fact call-evidence ceiling are identified separately from truncated graph
traversal. A ceiling signal means more evidence may be unavailable; it does not prove
that the handler contains exactly 256 calls.

After a completed one-root run, export one anonymous page-path artifact with:

```powershell
.\scripts\Export-FocusedWebFormsPageShareable.ps1 `
  -ReviewRoot $ReviewRoot `
  -PageId page-043
```

Share only `workbench\page-043.paths.shareable.zip`. The contained JSON replaces
routes, files, controls, handlers, methods, types, assemblies, URLs, source
spans, and evidence identities with local aliases while preserving equality
relationships between chains, endpoints, handlers, normalized call sites, and
callees. Bounded structural signals can flag WCF-proxy shape, database APIs,
connection lifecycle, dynamic text construction, Telerik, file, and HTTP calls.
They are static candidates and do not prove execution. The published input hash
covers the sanitized projection, not the private page handoff.

Terminal-free gap categories are deliberately distinct:
`NoBackendEvidence` means the completed bounded traversal retained no downstream
edge, `DownstreamWithoutSupportedTerminal` means calls or other downstream edges
were retained but no supported terminal was reached, and
`BoundedTraversalTruncated` means a terminal-inventory safety limit stopped the
inspection. “No supported terminal reachable” applies only when
`terminalReachabilityComplete=true`, only to the retained graph, and never proves
runtime absence or behavior.

The ordinary packet remains fixed at depth 8. When one or two receipted pages
retain depth truncation, run the guarded depth-10 diagnostic without changing
the production packet:

Depth bounds ordinary path-detail enumeration, not terminal discovery. For each
selected handler TraceMap pre-walks the retained graph, inventories every
distinct supported terminal, and retains one shortest deterministic witness per
terminal. `terminalReachabilityComplete` and its work/frontier/path limit reasons
are independent from `pathEnumerationTruncated` and its detail reasons. All
witnesses remain static evidence rather than proof of runtime execution.

```powershell
.\scripts\Invoke-FocusedWebFormsTargetedDepthDiagnostic.ps1 `
  -ReviewRoot $MergedReviewRoot `
  -PageId page-002,page-003
```

The diagnostic reuses the receipted combined index, regenerates both depth 8 and
depth 10 with the current code, validates the page aliases against the
application handoff, caps traversal work at 100,000, and runs under
the existing five-minute/4-GiB process watchdog. It accepts at most two pages
and never permits depth 12. Its retained evidence is comparative static
evidence, not proof of runtime execution or complete traversal.

After it completes, compare the two packets generated from that same merged
index:

```powershell
.\scripts\Compare-FocusedWebFormsTargetedDepthDiagnostic.ps1 `
  -ReviewRoot $MergedReviewRoot `
  -PageId page-002,page-003
```

The comparison prints only page aliases, path-detail truncation, terminal
inventory completeness and limit reasons, minimum terminal distance, and counts
of distinct retained terminal-evidence identities. It does not disclose the
private terminal identities or equate them with runtime operations.

To compare one generated page handoff before and after a change, including its
file size and the retained chain, boundary, terminal-inventory, and repeated
path-detail counts, run:

```powershell
& $TraceMapRoot\scripts\Compare-FocusedWebFormsPageHandoff.ps1 `
  -PriorReviewRoot $MergedReviewRootOG `
  -ReviewRoot $MergedReviewRoot `
  -PageId page-011
```

The command classifies whether retained chain and boundary outcomes stayed
stable while repeated path detail decreased or terminal-inventory metadata was
added. It also reports byte deltas for the major handoff sections and changed
gap-classification counts so a file-size change can be localized. It emits
counts only; it does not print private evidence identities or claim runtime
equivalence.

For a single current-run check of pages 2, 3, and 11, without another scan or
historical comparison, run:

```powershell
& $TraceMapRoot\scripts\Show-FocusedWebFormsTerminalInventorySummary.ps1 `
  -ReviewRoot $MergedReviewRoot
```

`-PageIds page-002,page-003,page-011` overrides the default page selection.
The script verifies the completed run receipt and each page handoff hash before
printing only aggregate terminal-inventory availability, completeness, observed
distinct terminal IDs, complete terminal-free chains, path-detail truncation,
and closed safety-limit reasons. It also prints the local TraceMap commit SHA.
It creates no artifact, does not print private identifiers or paths, and makes
no runtime-absence claim. A complete inventory is complete only over the
retained static graph; a partial packet remains partial.

`New-FocusedWebFormsPageGraphDump.ps1` independently closes every resolved
handler on one receipted page. Its anonymous graph projection separates event
chain fan-out from distinct handler cases and reports per-case retained
terminal-evidence families (`database`, `http`, or `callback-or-async`), counts,
and unresolved-leaf state. Terminal evidence is joined only when its source
symbol belongs to that handler closure; it remains static evidence rather than
an execution claim.

Private page and application handoff JSON retain the exact generator-script SHA-256
and input-packet SHA-256. The alias-only outlier JSON retains the same generator
SHA-256 but hashes only its sanitized alias/count input projection, avoiding a
fingerprint of the private packet or source repository. Each provenance block names
the byte/canonicalization rule used to reproduce its digest.

Current packets also carry compiler-resolved declaring type and assembly metadata for
retained call facts. The workbench derives bounded `application`, `framework`,
`telerik`, `third-party`, or `unresolved` technology-family labels from that semantic
metadata and prefers the semantic row when a matching syntax fallback exists. These
labels identify static compiler evidence, not runtime receiver type or dispatch.
Older packets remain readable but require packet regeneration from the existing index
to gain the new semantic metadata; no source rescan is required.

When the scan observes supported inline jQuery shapes, each page report also
lists client event bindings, UI-mutation candidates, and numeric maximum-length
constraints with exact markup spans. Literal ID, ID-suffix, and ID-contains selectors are
correlated to controls declared on the same surface; generated ASP.NET client
IDs are labeled explicitly. These Tier3 records are static candidates only:
they do not prove DOM selection, browser execution, postback, or server-handler
execution. Re-run the scan after upgrading TraceMap; regenerating a workbench
from an older packet cannot add evidence that the older scan did not emit.

Trigger rows show separate binding and handler source spans when the retained
chain cites them. A missing span remains an evidence gap rather than being
guessed from a similarly named method.

To review every selected page, first export an immutable-overlay draft:

```powershell
.\scripts\webforms-review\Invoke-WitsApplicationReview.ps1 `
  -Mode Export `
  -PacketPath C:\work\tracemap-output\webforms-page-list-<packet>\webforms-modernization.json `
  -ReviewPath C:\work\tracemap-output\webforms-application-review.json
```

Each page accepts one verdict and one migration disposition. Edit comments and
capability labels for nuance; do not comma-separate closed values. Validate the
edited file, then regenerate the workbench with `-ReviewPath` to display the
decisions:

```powershell
.\scripts\webforms-review\Invoke-WitsApplicationReview.ps1 `
  -Mode Validate `
  -PacketPath C:\work\tracemap-output\webforms-page-list-<packet>\webforms-modernization.json `
  -ReviewPath C:\work\tracemap-output\webforms-application-review.json

.\scripts\New-FocusedWebFormsApplicationWorkbench.ps1 `
  -PacketPath C:\work\tracemap-output\webforms-page-list-<packet>\webforms-modernization.json `
  -OutputRoot C:\work\tracemap-output `
  -EvidenceDocsRoot C:\work\tracemap-output\evidence-docs-<run> `
  -ReviewPath C:\work\tracemap-output\webforms-application-review.json
```

The overlay never writes decisions into the packet, retained index, docs
manifest, or chunks corpus.

### 5. Generate the exceptional-handler review set when needed

The exception queue is supplemental. It is useful for the handful of unresolved
handler paths, but it is not the complete application evidence:

```powershell
.\scripts\New-FocusedWebFormsBatchInspection.ps1
.\scripts\New-FocusedWebFormsCodePathReviewSet.ps1 `
  -SourceRoot C:\path\to\authorized-source `
  -IndexPath C:\work\tracemap-output\focused-webforms-<scan>\scan\index.sqlite `
  -EvidenceDocsRoot C:\work\tracemap-output\evidence-docs-<run> `
  -TriggerContextLines 10 `
  -IncludeRawSource
```

### Folder and artifact map

| Folder | Keep? | What it is |
| --- | --- | --- |
| `focused-webforms-<scan>\scan\` | Yes | Initial retained facts, manifest, logs, and `index.sqlite`; source of truth for queries. |
| `webforms-page-list-<packet>\` | Yes | Complete selected-page `webforms-modernization.json` and Markdown summary. |
| `evidence-docs-<run>\` | Yes | Agent/RAG-friendly docs, `chunks.jsonl`, manifest, and closed query recipes. Never delete chunks while handoffs use this corpus. |
| `webforms-application-workbench-<run>\` | Yes | Root HTML plus one report/handoff pair for every selected page. |
| `local-inspection-private\webforms-code-path-review-set-*\` | When used | Exceptional-handler HTML, source views, case handoffs, and editable verdict queue. |
| `tracemap-progress\` and `tracemap-summary\` | Optional after acceptance | Performance, progress, workspace, and accuracy diagnostics; useful for failures and comparisons. |

Never mix an index, packet, corpus, or review overlay from different scan/commit
provenance. A pull may replace scripts, but it does not replace the ignored
`Run-FocusedWebFormsPageList.json` or the generated evidence folders.

## Pick the right starting point

| You have | Start with | Result |
| --- | --- | --- |
| Private source, but no TraceMap scan | `Invoke-FocusedWebFormsReview.ps1` | A bounded scan plus sanitized workspace, accuracy, evidence, and performance summaries. |
| An `index.sqlite` and a page list | `Invoke-FocusedWebFormsPageListReport.ps1` | A focused `webforms-modernization.json` and Markdown packet. |
| A locally configured page-list runner | `Run-AndTriage-FocusedWebFormsPageList.ps1` | A focused packet followed by exact-new-report page triage. |
| A completed focused packet | `New-FocusedWebFormsBatchInspection.ps1`, then `New-FocusedWebFormsCodePathReviewSet.ps1` | A private browser index, editable verdict queue, and one private/anonymous report pair per case. |

`Run-FocusedWebFormsPageList.ps1` reads its three workstation settings from the
ignored `scripts/Run-FocusedWebFormsPageList.json`: `indexPath`, `outputRoot`,
and `forms`. A pull cannot overwrite that local file. For automation or a clean
checkout, prefer `Invoke-FocusedWebFormsPageListReport.ps1` and pass every path
explicitly.

## Prerequisites

- PowerShell 7 and the repository's supported .NET SDK.
- An existing TraceMap `index.sqlite` and completed focused Web Forms
  `webforms-modernization.json` packet from the same scan and commit.
- A local checkout of the reviewed application source. Git is optional for the
  source review, and working-tree equality with the recorded commit is not
  inferred.
- C# and VB.NET code-behind spans are supported. When an unresolved method has
  one unique definition in the already witnessed source files, the report adds
  a language-aware navigation candidate. It remains labeled as a candidate,
  not semantic evidence; VB identifier matching is case-insensitive.
- A local `scripts/Run-FocusedWebFormsPageList.json`, created from the checked-in
  example as described below.

All batch inspections, source excerpts, paths, symbols, and human comments are
private. Keep the complete output folder on the authorized work machine. Only a
generated `*.shareable.html`, its adjacent `*.shareable.json`, or an explicitly
sanitized console summary is intended for sharing.

## Normal review-set workflow

From the TraceMap repository root:

```powershell
Copy-Item .\scripts\Run-FocusedWebFormsPageList.example.json .\scripts\Run-FocusedWebFormsPageList.json
notepad .\scripts\Run-FocusedWebFormsPageList.json
```

Do that setup once per work-machine checkout. Keep the JSON local: it is ignored
because the paths and form list may identify private source. The example uses
generic forward-slash paths, which PowerShell accepts on Windows; JSON
backslashes must be doubled.

Then run:

```powershell
.\scripts\New-FocusedWebFormsBatchInspection.ps1
.\scripts\New-FocusedWebFormsCodePathReviewSet.ps1 -SourceRoot C:\path\to\authorized-source -TriggerContextLines 10 -IncludeRawSource
```

The first command reads existing scan evidence and creates a private batch
inspection. It does not rescan the application. The second command builds one
timestamped review-set folder and opens its `index.html`.

The index groups cases by retained event-binding file path, shows the handler for
each case, and opens reports in new tabs. Newly generated batch inspections assign
contiguous case IDs within each file group. Use `index.md` when a reviewer or an
authorized internal tool needs an editable verdict and comment queue.

Each set contains:

- `index.html` — browser entry point for every case;
- `index.md` — editable private verdict/comment queue;
- `inspection.snapshot.json` — immutable private input used for the set;
- `agent-evidence-handoff.json` — private set-level evidence discovery, index provenance, and optional corpus navigation;
- `case-NNN.private.html` — private local review, source-bearing only when `-IncludeRawSource` was explicitly supplied;
- `case-NNN.handoff.json` — private case evidence, ordered reading targets, closed retrieval hints, and external-evidence questions;
- `case-NNN.source-NNN.html` — complete private annotated working-tree files, generated only with `-IncludeRawSource`;
- `case-NNN.shareable.html` — anonymous structural review; and
- `case-NNN.shareable.json` — anonymous machine-readable graph.

For VB.NET cases, private reports preserve retained `vb.semantic.*` rule and
tier provenance and optional `.vb` annotated-source links. Shareable outputs
never include VB source text, file paths, symbols, fact IDs, SQL, URLs,
configuration, or commit identity.

Deleting the original batch inspection does not invalidate an existing completed
set because the set retains `inspection.snapshot.json`. To create a new set after
deleting all inspections, rerun the first command. Neither operation requires a
new application scan.

## Focused options

Generate only selected cases:

```powershell
.\scripts\New-FocusedWebFormsCodePathReviewSet.ps1 `
  -SourceRoot C:\path\to\authorized-source `
  -CaseId case-001,case-004
```

Use `-TriggerContextLines 0..100` to control lines shown before and after the
retained event-binding span. This is display context only and does not widen the
underlying evidence.

Raw source excerpts and annotated files are excluded by default. Add
`-IncludeRawSource` only for an authorized private work-machine review. The
private report then links graph nodes, retained calls, and evidence cards to
exact lines in complete annotated working-tree files. Highlighted regions link
back to their evidence cards. Anonymous artifacts never contain source or links
to private source views, and Git is not required.

For one report instead of a set, use
`scripts/New-FocusedWebFormsCodePathReview.ps1`. It defaults to `case-001` and
accepts the same source-root and trigger-context options.

## Agent evidence handoff

Every private case report includes a collapsed **Agent evidence handoff** section
and an adjacent `case-NNN.handoff.json`. Review sets also contain
`agent-evidence-handoff.json`, which inventories the cases and connects their
retained evidence to the closed read-only recipes from
`tracemap-evidence-query-recipes.v1`.

The configured `indexPath` is used automatically when available. To make the
source-of-truth index or an existing docs-export corpus explicit, run:

```powershell
.\scripts\New-FocusedWebFormsCodePathReviewSet.ps1 `
  -SourceRoot C:\path\to\authorized-source `
  -IndexPath C:\path\to\index.sqlite `
  -EvidenceDocsRoot C:\path\to\evidence-docs
```

The index is opened read-only and must contain exactly one `scan_manifest` row
matching the inspection scan and commit. When a docs-export root is supplied,
its manifest and query catalog must match the same provenance; matching chunks
are selected only through retained supporting IDs or exact retrieval-hint
parameters. Manifests are bounded at 64 MiB, and large `chunks.jsonl` corpora
are streamed and bounded at 2 GiB, 100,000 lines, and 128 MiB per line.
Supporting-ID lists produced within those bounds are accepted without a
separate item-count cap. Missing or empty corpus files and corpus-size limit
failures retain distinct safe diagnostic codes. If either optional artifact is
omitted, the handoff records that it
was not supplied instead of guessing a location.

TraceMap's `index.sqlite` is the source of truth for retained static evidence.
An application operational database is a separate, authorized external evidence
source: the handoff may ask for a procedure definition, parameter contract, or
result-set schema, but it never carries credentials, connection strings, raw
application SQL, or execution instructions. Anonymous reports contain no
private handoff content or links.

## Diagnostic utilities

These are investigation tools rather than required steps in the normal review
workflow:

| Script | Purpose |
| --- | --- |
| `Test-FocusedWebFormsRawEvidence.ps1` | Read-only exact semantic call audit over the retained index. |
| `New-FocusedWebFormsPageGraphDump.ps1` | Private page dump of every resolved handler's bounded exact semantic call closure, with provenance hashes. |
| `New-FocusedWebFormsLocalInspection.ps1` | Create the earlier single-handler private inspection. |
| `New-FocusedWebFormsMethodInspection.ps1` | Start a private inspection from one unique method hint. |
| `Test-FocusedWebFormsDatabaseEvidence.ps1` | Audit exact framework `DataAdapter.Fill` caller evidence. |
| `Summarize-FocusedWebFormsActionableGaps.ps1` | Print privacy-safe unresolved bucket counts. |
| `Triage-FocusedWebFormsUnresolvedChains.ps1` | Print retained unresolved-chain states and bounds. |
| `Invoke-FocusedWebFormsTargetedDepthDiagnostic.ps1` | Regenerate paired depth-8/depth-10 packets from one merged index for at most two pages. |
| `Compare-FocusedWebFormsTargetedDepthDiagnostic.ps1` | Compare terminal-inventory completeness separately from path-detail truncation. |
| `Compare-FocusedWebFormsPageHandoff.ps1` | Compare one prior/current page handoff's retained outcomes separately from repeated path detail. |
| `Triage-CompletedWebFormsPages.ps1` | Compare retained per-page terminal and gap states. |
| `Compare-CompletedWebFormsPageTriage.ps1` | Compare compatible completed depth packets. |

## Script map

The scripts stay at the `scripts/` root so existing copied commands and the
restricted-workstation workflow do not break. This directory is their
documentation namespace; moving the entry points would require compatibility
wrappers and would not improve the generated artifact layout.

The Claude handoff does not require the private review or conversation files to
live in the TraceMap repository. `Start-FocusedWebFormsClaudeReview.ps1`
defaults the stable conversation directory to `<ReviewRoot>/claude-workspace`
and accepts `-ConversationRoot` for any other location. It records a session
UUID under the review root plus session-scoped numbered prompt/response turns
under the conversation root. Invoke
`Continue-FocusedWebFormsClaudeReview.ps1` by full path from any working
directory to resume that exact session without replacing the earlier turn.

### Supported operator path

| Script | Reads source? | Starts analysis? | Intended use |
| --- | --- | --- | --- |
| `Initialize-FocusedWebFormsReview.ps1` | No | No | Create an empty one-root review layout and commented JSONC configuration. |
| `Invoke-FocusedWebFormsPipeline.ps1` | Yes | Yes, one bounded focused scan | Preferred one-root workflow: validate configuration, scan, create the packet and evidence corpus, publish the workbench, and receipt every stage. |
| `Invoke-FocusedWebFormsReview.ps1` | Yes | Yes, one bounded focused scan | Initial restricted-workstation collection. |
| `Invoke-FocusedWebFormsPageListReport.ps1` | No | Existing-index report traversal only | Parameterized page-list packet generation. |
| `Run-FocusedWebFormsPageList.ps1` | No | Existing-index report traversal only | `-ReviewRoot` derives its retained index and page selection from the review-root configuration; an explicit `-ConfigPath` retains the legacy workstation-config workflow. |
| `Run-AndTriage-FocusedWebFormsPageList.ps1` | No | Existing-index report traversal only | Run the configured packet and triage only its exact new artifact. |
| `Test-FocusedWebFormsReviewConfig.ps1` | No | No | Validate JSONC, paths, modes, and one-root layout before scanning. |
| `Show-FocusedWebFormsReviewStatus.ps1` | No | No | Print fixed retained artifact paths and refresh counts for one review root. |
| `Show-FocusedWebFormsOutlierSummary.ps1` | No | No | Print receipt-validated alias-only application totals and gap buckets. |
| `Start-FocusedWebFormsClaudeReview.ps1` | No | No | Validate receipted evidence and launch the bounded downstream prompt in Claude Code plan mode. |
| `Continue-FocusedWebFormsClaudeReview.ps1` | No | No | Resume the exact retained Claude session from its private conversation root and save a numbered follow-up turn. |
| `Start-FocusedWebFormsClaudeSourceReview.ps1` | Explicitly selected files only | No | After separate authorization, stage 1–12 explicit source files temporarily and launch a source-assisted review without granting the full source tree. |
| `New-FocusedWebFormsStandaloneReview.ps1` | No | Existing packet only | Create a new immutable receipted workbench and optionally export one anonymous page from that exact packet. |
| `Export-FocusedWebFormsPageShareable.ps1` | No | No analysis | Export one alias-only page-path ZIP from the receipted pipeline workbench. |
| `Export-LatestFocusedWebFormsPageShareable.ps1` | No | No analysis | Map a prior page alias to the newest standalone workbench locally and export the corresponding anonymous page. |
| `Show-FocusedWebFormsPageTraversalSummary.ps1` | Optional private identities with explicit switch | No | Map a prior page alias to a receipted standalone review and print selected-surface bounded traversal counts and states; `-IncludeWholeIndexReceiverDiagnostics` opts into whole-index VB receiver-bridge gap counts, and `-IncludePrivateReceiverIdentities` identifies retained mixed VB receiver projects and methods for local diagnosis. |
| `New-FocusedWebFormsPageGraphDump.ps1` | No | No scan; reads retained index evidence | Create a private all-handler graph dump and its separately sanitized anonymous graph ZIP. |
| `New-FocusedWebFormsBatchInspection.ps1` | No | No scan; reads retained index evidence | Build the private case inventory used by review sets. |
| `New-FocusedWebFormsCodePathReviewSet.ps1` | Yes, bounded local reads; raw serialization is opt-in | No scan | Generate the normal multi-case HTML review set and `index.md` verdict queue. |
| `New-FocusedWebFormsCodePathReview.ps1` | Yes, bounded local reads; raw serialization is opt-in | No scan | Generate one case during focused investigation. |
| `New-FocusedWebFormsApplicationWorkbench.ps1` | Optional bounded excerpts; raw serialization is opt-in | No scan | Generate a private root index and one report/handoff pair for every selected page in a completed packet. |

### Read-only summaries and triage

| Script | Purpose |
| --- | --- |
| `Summarize-FocusedWebFormsPageList.ps1` | Compact counts for the latest or explicitly selected focused packet. |
| `Summarize-FocusedWebFormsActionableGaps.ps1` | Privacy-safe actionable unresolved buckets and aliases. |
| `Triage-FocusedWebFormsUnresolvedChains.ps1` | Retained stopping, traversal, and call-evidence classifications. |
| `Triage-CompletedWebFormsPages.ps1` | Per-page terminal and gap state from one completed report. |
| `Summarize-CompletedWebFormsDepths.ps1` | Small bounded comparison of already completed depth 8/10 artifacts. |
| `Compare-CompletedWebFormsPageTriage.ps1` | Provenance-gated comparison of completed depth reports. |
| `Compare-FocusedWebFormsDepth.ps1` | Compatibility reader for an explicit depth 8/10/12 set; it never launches deeper runs. |
| `Resume-FocusedWebFormsReview.ps1` | Legacy retained-scan summary recovery used by the VB battle-test appendix; the one-root pipeline is preferred for new runs. |

### Collection summaries and narrow diagnostics

| Script | Purpose |
| --- | --- |
| `Export-FocusedWebFormsProgressSummary.ps1` | Create a sanitized stage-progress readback from a focused collection receipt. |
| `Export-FocusedWebFormsPerformanceSummary.ps1` | Create a sanitized extractor-timing readback from a focused collection performance receipt. |
| `Export-FocusedWebFormsEvidenceSummary.ps1` | Create a sanitized evidence and gap-extractor readback from retained scan artifacts. |
| `Export-FocusedWebFormsWorkspaceSummary.ps1` | Create a sanitized workspace/build-coverage readback for the configured source scopes. |
| `Export-FocusedWebFormsAccuracySummary.ps1` | Create a sanitized extractor accuracy and coverage readback for the configured source scopes. |
| `Debug-FocusedWebFormsPageCallSites.ps1` | Print private per-chain call counts and retained call-site IDs, source spans, kinds, and resolutions for one workbench page. |
| `Test-FocusedWebFormsRawEvidence.ps1` | Shared bounded diagnostic engine for exact retained witnesses and private inspections. |
| `New-FocusedWebFormsLocalInspection.ps1` | Earlier single-handler private JSON inspection. |
| `New-FocusedWebFormsMethodInspection.ps1` | Private method-hint inspection across retained abstraction layers. |
| `Test-FocusedWebFormsDatabaseEvidence.ps1` | Exact framework `DataAdapter.Fill` caller census for a selected inspection. |

Files named `*.Tests.ps1` and scripts under `scripts/tests/` are repository
regressions, not operator commands.

## Validation for contributors

From the repository root, the focused synthetic checks are:

```powershell
pwsh -NoProfile -File .\scripts\Invoke-FocusedWebFormsReview.Tests.ps1
pwsh -NoProfile -File .\scripts\tests\Test-FocusedWebFormsConfiguration.ps1
pwsh -NoProfile -File .\scripts\tests\Test-FocusedWebFormsDocumentation.ps1
pwsh -NoProfile -File .\scripts\tests\Test-FocusedWebFormsPageCallSitesDebug.ps1
pwsh -NoProfile -File .\scripts\tests\Test-FocusedWebFormsCodePathReviewSet.ps1
pwsh -NoProfile -File .\scripts\tests\Test-FocusedWebFormsApplicationWorkbench.ps1
pwsh -NoProfile -File .\scripts\webforms-review\Test-WitsApplicationReview.ps1
pwsh -NoProfile -File .\scripts\tests\Test-FocusedWebFormsActionableGaps.ps1
pwsh -NoProfile -File .\scripts\tests\Test-CompletedWebFormsPageTriage.ps1
```

These tests use synthetic data. They do not require or publish a private
application checkout.

Do not infer runtime execution, branch feasibility, successful binding, database
results, or source absence from these static artifacts. Human verdicts are review
metadata and never rewrite scanner evidence.

## Exception review versus complete modernization evidence

The batch review set selects handlers whose retained paths did not reach a
supported terminal. It is an exception-review queue, not an inventory of every
selected page, resolved call path, control, or data operation. Its cases
supplement the full focused Web Forms packet; they do not replace that packet and
are not sufficient by themselves to produce a BRD.

TraceMap keeps both sides deterministic: the full packet records supported
evidence and explicit gaps, while the overlay below records human statements
about selected exceptional cases. Business-intent synthesis, BRD generation,
WITS-hosted workflow, and Angular/.NET/PostgreSQL generation remain downstream
of this repository's scanner and reducer.

## Experimental WITS review overlay

Issue #724 begins the next, separate layer. Export a deterministic private draft
from a completed review set's inspection snapshot:

```powershell
.\scripts\webforms-review\Invoke-WitsModernizationReview.ps1 `
  -Mode Export `
  -InspectionPath C:\path\to\review-set\inspection.snapshot.json `
  -ReviewPath C:\path\to\review-set\wits-modernization-review.json
```

After an authorized reviewer or workflow edits only the review metadata, validate
the exact overlay against the same snapshot:

```powershell
.\scripts\webforms-review\Invoke-WitsModernizationReview.ps1 `
  -Mode Validate `
  -InspectionPath C:\path\to\review-set\inspection.snapshot.json `
  -ReviewPath C:\path\to\review-set\wits-modernization-review.json
```

The overlay is private. Validation rejects changed evidence references and does
not import the verdict into TraceMap facts. The contract is
`docs/contracts/wits-modernization-review.v1.schema.json`. Before editing, read
[`WITS_REVIEW_EDITING.md`](WITS_REVIEW_EDITING.md). Every case accepts one
verdict string and one migration-disposition string, not comma-separated values;
comments carry nuance and corrections carry explicit human amendments.
