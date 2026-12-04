# Portable migration workflow pilot

December 3, 2026: the owner selected a portable public fixture for the first
customer-local migration proof. DNN/Windows/IIS acceptance in #952 remains open.
This pilot does not qualify a legacy Web Forms runtime.

The independently authored [migration notebook](../../samples/migration-notebook/README.md)
at fixture commit `201733e0` is Apache-2.0 source with a .NET 10 SDK-only build.
It runs one local read/edit/save form on port 18820. Its baseline deliberately
loses the saved note when restarted. No database, external service, private
source or hosted model is required.

The separate Who-Decides PoC integration proposes replacing only `NoteStore.cs`
with local JSON persistence. Chopin holds its review card, Who-Decides retains
operator choice and confirmed delivery, and the migration worker retains a
separate checkpoint and result identity. No integration writes TraceMap's index
or the other applications' tables.

## Observed scan and verification

A clean standalone Git fixture at `597a4dba41d579c6946575593b5d94302b0160de`
was produced from the committed sample. Its scan emitted the five normal outputs:
manifest, facts, index, Markdown report and analyzer log. There were 139 facts;
build status was `Succeeded` and analysis level `Level1SemanticAnalysis`.

The scan retained the `RazorBindingTypeUnavailable` gap for the MVC action's
record-typed parameter, with rule `csharp.razor.semantic-model-binding-gap.v1`,
tier `Tier4Unknown` and extractor `csharp-semantic/0.22.23`. No human or runtime
observation upgrades that fact. It is an intentionally useful partial path.

The workflow proof observed:

- Baseline browser read/edit/save and backend GET/PUT succeed; restarting loses
  the note, as expected.
- The transformed fixture builds with warnings as errors and preserves the
  browser-saved note across restart; backend and browser both read it back.
- Invalid input returns 400 without modifying the saved value.
- A synthetic approval travels through both applications' supported interfaces.
- The worker replaces one file, recognizes duplicate completion after fresh
  worker and paired-server restart, and retains the same action receipt.
- A killed worker after file replacement recovers the postimage without rewriting.
- Changed source or scan artifacts require reconsideration and preserve history.

Human migration acceptance is pending. The automated operator is explicitly
synthetic. Detailed commands, runtime receipts and the separate human walkthrough
are owned by [Who-Decides' migration pilot](https://github.com/joefeser/who-decides/blob/codex/local-modernization-poc/docs/migration-pilot.md).

## Limits

This is one fixed synthetic transformation and a single-host workflow proof.
It does not establish DNN runtime compatibility, database schema conversion,
parameter binding, arbitrary transformation execution, or production durability.
TraceMap's extractor was not changed. The CLI and fixture were built and the
actual scan was run; scanner-wide tests were not rerun for this sample/docs-only
change. Run the required final merge gate before merging an implementation PR.
