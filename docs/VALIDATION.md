# TraceMap Validation Guide

Operator examples use generic site, page, and handler names. Historical receipts remain bound to their recorded input bytes; genericized examples do not establish a fresh platform validation result.

## Bounded offline SQL Server `Field<T>` / `Field(Of T)` column-identity read evidence
[SQLSERVER_FIELD_READ_EVIDENCE.md](validation/SQLSERVER_FIELD_READ_EVIDENCE.md) documents the
additive sibling `sqlServerFieldReadState` on Fill facts (C# 0.22.20 / VB 0.10.23): the unchanged
DataTable, DataSet, private-helper and internal-helper row rules with `Field<T>(string)` /
`Field<T>(int)` (C# extension, VB reduced form, checked defining assembly) admitted as column
name/ordinal reads, one site per direct Fill or helper call site, the separate
`sqlserver-field-read-bindings/1` digest per `(factId, siteIndex)` and the `sqlserver-field-read`
route. The type argument is recorded, never compared; Phase 2-5 states keep refusing Field reads.
Shared Core and both adapters change: run the new tests with the retained SQL/DNN tests and
Python guards, commit, then the frozen full Debug -warnaserror suite. Afterwards, sequentially at
the committed head: the eight retained SQL smokes with unchanged denominators (52-case 8/12/32;
result JSON 36/10/36, DDL 36/10/58, 20 refusals; table per language 22/5/44, 24 refusals;
DataTable per language 54/12/88 over 148 cases, 22 refusals; DataSet per language 78/12/88 over
169 cases, 24 refusals; helper per language 42/15/58 over 115 cases, 24 refusals; internal-helper
per language 36/12/30 over 78 cases, 24 refusals), the new Field-read smoke (per language 39/18/21
over 75 cases, 26 refusals), the pinned C#/VB OSS adapter smoke (reduced coverage; no SQL calls
there) and, only on the reviewed disposable context, the extended linked live harness (34 cases
20/6/8, 54 runtime checks).
## Bounded offline SQL Server internal-helper-returned DataTable/DataSet evidence (cross-document callers)
[SQLSERVER_INTERNAL_HELPER_RESULT_EVIDENCE.md](validation/SQLSERVER_INTERNAL_HELPER_RESULT_EVIDENCE.md)
documents the additive sibling `sqlServerInternalHelperResultState` on Fill facts (C# 0.22.18 /
VB 0.10.21): one `internal` / `Friend` static helper execution plus one entry per call site in
any ordinary document of the same registered compilation, each with its repo-relative path, the
separate `sqlserver-internal-helper-result-bindings/1` digest per `(factId, callerIndex)` and the
`sqlserver-internal-helper-result` route. Both adapters register a compilation document scope.
Shared Core and both adapters change: run the new tests with the retained SQL/DNN tests and
Python guards, commit, then the frozen full Debug -warnaserror suite. Afterwards, sequentially at
the committed head: the seven retained SQL smokes with unchanged denominators (52-case 8/12/32;
result JSON 36/10/36, DDL 36/10/58, 20 refusals; table per language 22/5/44, 24 refusals;
DataTable per language 54/12/88 over 148 cases, 22 refusals; DataSet per language 78/12/88 over
169 cases, 24 refusals; helper per language 42/15/58 over 115 cases, 24 refusals), the new
internal-helper smoke (per language 36/12/30 over 78 cases, 24 refusals), the pinned C#/VB OSS
adapter smoke (reduced coverage; no SQL calls there) and, only on the reviewed disposable
context, the unchanged linked live harness (12/4/6, 42 runtime checks).
## Bounded offline SQL Server helper-returned DataTable/DataSet evidence (one helper level)
[SQLSERVER_HELPER_RESULT_EVIDENCE.md](validation/SQLSERVER_HELPER_RESULT_EVIDENCE.md) documents
the additive sibling `sqlServerHelperResultState` on Fill facts (C# 0.22.17 / VB 0.10.20): one
private same-document static helper execution plus one entry per call site, the separate
`sqlserver-helper-result-bindings/1` digest per `(factId, callerIndex)` and the
`sqlserver-helper-result` route over shapes admitted by the unchanged JSON, constant DDL and
table DDL routes. The fixtures restore and build through the normal test project. Shared Core
and both adapters change: run the new tests with the retained SQL/DNN tests and Python guards,
commit, then the frozen full Debug -warnaserror suite. Afterwards, sequentially at the
committed head: the six retained SQL smokes with their unchanged denominators (52-case 8/12/32;
result JSON 36/10/36, DDL 36/10/58, 20 refusals; table per language 22/5/44, 24 refusals;
DataTable per language 54/12/88 over 148 cases, 22 refusals; DataSet per language 78/12/88
over 169 cases, 24 refusals), the new helper smoke (per language 42/15/58 over 115 cases, 24
refusals), the pinned C#/VB OSS adapter smoke (reduced coverage; no SQL calls there) and, only
on the reviewed disposable context, the linked live harness
([SQLSERVER_LIVE_PROVIDER_VALIDATION.md](validation/SQLSERVER_LIVE_PROVIDER_VALIDATION.md)).
## Bounded offline SQL Server SqlDataAdapter.Fill(DataSet) → first-table DataRow evidence
[SQLSERVER_DATASET_EVIDENCE.md](validation/SQLSERVER_DATASET_EVIDENCE.md) documents the
additive sibling `sqlServerDataSetState` on Fill facts (C# 0.22.15 / VB 0.10.18), the separate
`sqlserver-dataset-bindings/1` digest and the `sqlserver-dataset-result` route over shapes
admitted by the unchanged JSON, constant DDL and table DDL routes. The fixtures restore and
build through the normal test project; never rely on a prior manual fixture restore. Shared
Core and both adapters change: run the new tests with the retained SQL/DNN tests and Python
guards, commit, then the frozen full Debug -warnaserror suite. Afterwards, sequentially at the
committed head: the retained 52-case smokes (8/12/32), result smoke (JSON 36/10/36, DDL
36/10/58, 20 refusals), table smoke (per language 22/5/44, 24 refusals), DataTable smoke (per
language 54/12/88 over 148 cases, 22 refusals), the new DataSet smoke (per language 78/12/88
over 169 cases, 24 refusals) and the pinned C#/VB OSS adapter smoke (reduced coverage; no SQL
calls there). No SQL, containers or private inputs.
## Bounded offline SQL Server SqlDataAdapter.Fill → DataTable/DataRow evidence
[SQLSERVER_DATATABLE_EVIDENCE.md](validation/SQLSERVER_DATATABLE_EVIDENCE.md) documents the
additive `sqlServerDataTableState` on Fill facts (C# 0.22.14 / VB 0.10.17), the separate
`sqlserver-datatable-bindings/1` digest and the `sqlserver-datatable-result` route over shapes
admitted by the unchanged JSON, constant DDL and table DDL routes. Shared Core and both
adapters change: run the new tests with the retained SQL/DNN tests and Python guards, commit,
then the frozen full Debug -warnaserror suite. Afterwards, sequentially at the committed head:
the retained 52-case smokes (8/12/32), result smoke (JSON 36/10/36, DDL 36/10/58, 20 refusals),
table smoke (per language 22/5/44, 24 refusals), the new DataTable smoke (per language
54/12/88 over 148 cases, 22 refusals) and the pinned C#/VB OSS adapter smoke (reduced coverage;
no SQL calls there). No SQL, containers or private inputs.
## Bounded offline SQL Server table-backed result shapes
[SQLSERVER_TABLE_RESULT_EVIDENCE.md](validation/SQLSERVER_TABLE_RESULT_EVIDENCE.md)
documents the opt-in `sqlserver-ddl-table-result` route: bounded CREATE TABLE plus one
unconditional SELECT of direct columns from one admitted table, compared with the unchanged
reader evidence (no extractor change). Shared Core changes, so run the new tests with the
retained SQL/DNN tests and Python guards, commit, then the frozen full Debug -warnaserror
suite. Afterwards, sequentially at the committed head: the retained 52-case smokes (8/12/32),
the retained result smoke (JSON 36/10/36, DDL 36/10/58, 20 refusals) and the new table smoke
(per language 22/5/44 over 64 cases, 24 refusals). No SQL, containers or private inputs.
## Bounded offline SQL Server result-column / reader evidence
[SQLSERVER_RESULT_COLUMN_EVIDENCE.md](validation/SQLSERVER_RESULT_COLUMN_EVIDENCE.md)
documents the additive `sqlServerReaderState` source evidence (C# 0.22.13 / VB
0.10.16), independent JSON and narrow DDL first-result shapes, exact reader-digest
bindings and the column-identity/ordinal-bound comparison. This changes shared Core
and both semantic adapters, so run SqlServerResultColumnEvidenceTests with the
retained DDL/parameter/DNN tests and the Python guards, commit, then the frozen full
Debug -warnaserror suite. Afterwards, sequentially at the committed head: the
retained JSON and DDL 52-case smokes (8/12/32) and the new result smoke (per
language JSON 18/5/18, DDL 18/5/29, 20 refusals). Record pinned OSS C#/VB adapter
smoke results or explicit deferrals. No SQL, containers or private inputs.

## Bounded offline SQL Server DDL parameter evidence

[SQLSERVER_DDL_PARAMETER_EVIDENCE.md](validation/SQLSERVER_DDL_PARAMETER_EVIDENCE.md)
documents the separate opt-in public synthetic DDL origin, pinned ScriptDom AST,
explicit file/identity/digest admission, fail-closed bounds and unknown facets.
Run SqlServerDdlEvidenceTests with the retained SqlServerParameterEvidenceTests and
DnnSqlValidationTests, Python harness guards, then commit and freeze source/revision/
build outputs for the full Debug -warnaserror suite. Only after full completion,
run the original 52-case JSON smoke and the independent DDL smoke sequentially in
new directories. Both retain 8 bounded matches / 12 mismatches / 32 unknowns and
25 unbound-call gaps per report. No extractor change; pinned C#/VB OSS, non-.NET
and Windows reruns are explicitly deferred with limits in the spec state.
No SQL, containers, private input, application or live/catalog acceptance follows.

## Offline SQL Server synthetic parameter evidence

[SQLSERVER_PARAMETER_EVIDENCE.md](validation/SQLSERVER_PARAMETER_EVIDENCE.md)
documents the opt-in native producer/admission/report seam, conservative length/
direction/default policies and exact 52-case C#/VB matrix. Run
SqlServerParameterEvidenceTests plus DnnSqlValidationTests, the existing Python
harness guards, full Debug solution -warnaserror and the native offline smoke at
the committed head. This shared-core change requires the full lane. Relevant
pinned C#/VB OSS adapter smokes remain extraction/artifact checks with explicitly
partial build/coverage, never SQL execution or deployment proof. No private input,
SQL, Docker or application method executes. Schema/parameter evidence is separate
from source reachability and the existing closed PostgreSQL/harness receipts.

## Bounded DNN SQL harness (#908)

[DNN_SQL_VALIDATION.md](validation/DNN_SQL_VALIDATION.md) records the public pin,
one independently inspected logical route, actual partial scanner observations,
C#/VB synthetic controls and the separately gated SQL Server 2022 runbook.
Run `DnnSqlValidationTests`, the Python `test_dnn_sql_harness.py` guards, both
compile-only fixture builds and a native CLI smoke. Fixture ProjectReferences
touch the test project, so run the full Debug solution suite with `-warnaserror`.
Default tests fetch no DNN source and need no database, IIS or private inputs;
ordinary NuGet restore remains a build prerequisite. Live SQL is NOT RUN.

## Public synthetic H4 lifecycle/HTTP regression

`HttpEntryBoundaryRegressionTests` reuses `samples/http-entry-boundaries` and
its real signed net48 System.Web metadata. The lifecycle override retains a
Tier1Semantic helper-to-HTTP path; the independent Tier2Structural
framework-lifecycle-candidate survives grouped handoff JSON and HTML without
becoming a traversed edge. A shallow query preserves explicit truncation/gaps.
HTTP-bearing same-name and unrelated-override controls receive no lifecycle
candidate. The projectless unresolved-framework case retains independently
resolved HTTP paths, compiler diagnostics and reduced coverage, with no lifecycle
claim. Existing source harness cases remain non-framework controls.

For this fixture/test/docs-only slice, run the focused HttpEntryBoundaryRegression,
GroupedCompiledPathHandoff and WebFormsReviewExecutionTestsHandlerHttp gate with
Debug `-warnaserror`, then the reduced leaf lane selected by
`scripts/select_dotnet_test_lane.py`. The latter is partial: OutboundHttp,
SqlDatabaseMatrix and WebFormsReview families are excluded (the focused gate
separately includes HandlerHttp). Run a synthetic CLI scan and exact override
HTTP query; never execute the sample. Shared-core fixes would require the full
Debug suite. No extractor/reporting algorithm or schema change is intended.

Prerequisite: restore Microsoft.NETFramework.ReferenceAssemblies.net48 1.0.3;
modern .NET is not System.Web. Unresolved identity is partial evidence, never
an equivalent semantic lifecycle positive. SQL, actual HTTP requests, runtime
dispatch, IIS hosting and private-application acceptance remain unproven.

Validation receipt for this synthetic slice (macOS, SDK 10.0.302; base freshly
fetched origin/dev `0411d0c4bd1c77b579e77bea01cecb06a25a663d`):

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj -c Debug -warnaserror --nologo --filter 'FullyQualifiedName~HttpEntryBoundaryRegressionTests|FullyQualifiedName~GroupedCompiledPathHandoffTests|FullyQualifiedName~WebFormsReviewExecutionTestsHandlerHttp'
# 83 passed, 0 failed, 0 skipped; 41 seconds.
dotnet test src/dotnet/TraceMap.sln -c Debug -warnaserror --nologo --filter 'FullyQualifiedName!~WebFormsReview&FullyQualifiedName!~SqlDatabaseMatrixTests&FullyQualifiedName!~OutboundHttp'
# Partial reduced lane: 4223 passed, 0 failed, 3 skipped; 13m 51s.
```

Existing skips: opt-in full golden sweep, Python provenance interoperability
(`TRACEMAP_PROVENANCE_PYTHON` unset), Windows deep ASP.NET corpus. No private
corpus was accessed. The public CLI scan retained 192 facts; the exact
`Global.HttpEntrySamples.LifecycleWidget.CreateChildControls()` HTTP query with
legacy roots and max depth 16 retained one Tier1 path and a separate Tier2
candidate. Its eight gaps remain explicit (four truncation, two unavailable
extractors, one no-remoting-evidence and one unlinked surface); coverage stays
ReducedCoverage. No scanner/reporting defect was demonstrated; production code
and extractor versions are unchanged. Full suite, pinned adapter smokes and
private/runtime acceptance were not run for this leaf-only slice.

## Bounded WebRequest method evidence

`HttpRequestMethodEvidenceTests` covers C# and VB fresh-local constant Method
assignments, content/header/stream preparation, structured try blocks, and
fail-closed controls for aliases, escapes, overwrites, conditional writes, loops,
captures, parameter receivers, dynamic/custom verbs and VB unstructured error
handling. Native sample scans pin deterministic facts, SQLite and grouped-handoff
POST preservation. The dedicated `samples/http-request-method-evidence` projects
are separate from the closed overload inventory in `samples/outbound-http-coverage`.
Samples are compile/scan-only: never execute their requests.

Run the focused HttpRequestMethodEvidenceTests, OutboundHttpCoverageTests,
OutboundHttpLegacyCoverageTests and ProjectlessVisualBasicHttpTests, followed by
the full Debug solution suite with `-warnaserror`. This source extraction change
requires csharp-semantic/0.22.6 or vb-semantic/0.10.9 and a fresh scan; an old index
cannot acquire assignment evidence by requery. The existing HTTP rule and tiers
remain unchanged. Assignment lines are additive provenance, not runtime proof.
The method-body operation walk refuses inputs over 20,000 operations and any
loop/jump; unsupported shapes remain UNKNOWN rather than attempting general
control-flow or interprocedural inference. EndGetResponse is not inferred.

Invalid operations are tolerated only inside isolated expression/declaration
statements directly owned by a block, whose identifier syntax does not mention
the request local (case-insensitive for VB). Invalid request uses, unresolved
conditions and unsupported structure still refuse inference. Syntax checking is
required because invalid binding can omit local-reference operations. Compiler
diagnostics and partial coverage remain reported; this does not certify a clean
application build. Synthetic partial scans pin this separation in both languages.

## Retained handler HTTP reporting

The compile-only
`samples/http-entry-dual-terminal` fixture pins two independent terminals from a
shared event/helper/constructor chain, cycle truncation, a downstream-root control,
and a shallow-depth negative. Source-root receipts use
`single-source-method-retained-static-review-not-parity`, not the compiled-method
claim label. This changes labeling, not extraction or traversal tiers.

Grouped HTML exposes the existing `header.webFormsEntries` inventory separately
with or without `IncludeLegacyRoots`; root selection must not suppress this inventory.
Shareable legacy views still omit the private inventory; their privacy boundary is unchanged.
The signed-framework regression covers both ordinary and bounded legacy-root readers,
equal candidate inventories, actual HTTP paths and no synthetic candidate call edges.
The completed isolated fresh-scan prompt is retired.

The inventory is separate
from call paths, including lifecycle candidates, their provenance and unresolved
boundaries. Null and empty inventories are explicitly non-conclusive. Rendering
does not derive new relationships, change tiers, or add framework dispatch edges.
`GroupedCompiledPathHandoffTests.Entry_inventory_is_visible_without_becoming_a_call_edge`
pins candidate/empty/unavailable output, HTML escaping and lossless path preservation.
`HttpEntryBoundaryRegressionTests.Real_webforms_framework_keeps_override_body_and_host_entry_separate`
also exercises the HTML against the public signed-framework VB fixture. No rescan is authorized.

`webforms-review requery-handler --surface http-client` selects outbound HTTP
terminals in the same verified retained combined index. It requires `--handler` or `--source-root`
and rejects compiled roots, compiled-only traversal, database surface-name filters
and method-graph mode. Omitting the option preserves the database default. Input
admission, root uniqueness, traversal limits, receipts and provenance checks are
unchanged; extractor and path-algorithm versions are unchanged because this is CLI
exposure of an existing terminal family, not a new evidence or traversal rule.

`WebFormsReviewExecutionTestsHandlerHttp` pins successful native reporting from a
synthetic projectless VB handler through a helper to an HTTP terminal, including
the retained syntax rule, tier, source line and supporting evidence, plus selector
rejections and database-default isolation. This is static candidate evidence, not
proof that a request ran. The full Debug suite with `-warnaserror` is required for
this CLI change. Select the actual HTTP handler, not a database root.

## Package producer repair gate (#900)

Run `dotnet test src/dotnet/TraceMap.sln --filter 'FullyQualifiedName~PackageProducedTests|FullyQualifiedName~CentralPackageVersion|FullyQualifiedName~CiWorkflow' -warnaserror`,
then the full Debug solution suite with `-warnaserror`. Project-file extractor
0.4.2 requires a fresh scan. The synthetic matrix covers SDK declaration forms,
case-insensitive final property assignments including empty values, pack signals
before/after identity, earlier version spans, and test-SDK/false/naming-only
refusals. Dependency scan tests retain same-ID targets with distinct identity
provenance, line-attributed unresolved gaps, deterministic repeats and independent
ID-list/evidence-list bounds. Include values are hashed, never emitted raw.
The bounded-omission matrix covers resolved/unresolved edges in separate and
semicolon-separated declarations, complete retained provenance beyond the JSON
summary cap, the 256-reference/258-gap ceiling and the exact 1 MiB XML boundary.
References beyond the retention bound remain count-only, explicitly partial.
Smoke a trusted synthetic repository through the CLI and inspect PackageProduced,
AnalysisGap and reduced manifest coverage. No downloaded project or arbitrary
import is evaluated for these tests; nearest Directory.Build.props and general
MSBuild property/condition/import evaluation remain deferred.

## WebForms entry relationship gate (#873)

Run `HttpEntryBoundaryRegressionTests` with the focused HTTP/VB/WebForms,
explicit-reference, grouped-handoff and path suites, then Python diagnostics,
the full .NET suite and public CLI smoke on frozen code/binaries. The new
[coverage matrix](validation/WEBFORMS_HTTP_ENTRY_RELATIONSHIPS.md) and
[pinned static corpus](validation/WEBFORMS_HTTP_ENTRY_PUBLIC_CORPUS.md) distinguish
containment, declarative references and framework candidates from calls. All
existing getter, MyBase/MyClass, provenance and bounded-reader controls remain.
Fresh scans need legacy-webforms 0.14.3, vb-semantic 0.10.7 and csharp-semantic
0.22.4 for the new witnesses. Windows/pinned adapter/private gates remain separate.

PR #872 review correction: legacy-webforms/0.13.12 retains the exact selected
registration hash when declarations share one line; App_Code candidates remain
Tier3 and assembly registrations remain structurally scoped. This extractor fix
requires a fresh scan. Path algorithm 1.9 constructs explicit-reference candidates
from source-call and metadata declarations even without IL rows; existing retained
witnesses can be requeried, but no IL observations or database terminal are invented.
Run AppCodeRegistrationMatrixTests, ExplicitVisualBasicContextTests and their
adjacent legacy/source-metadata suites. VaultExportTests pins canonical projected
path markers as Tier4 gaps, never navigation; genuinely unsafe artifact paths and
malformed markers remain rejected. GroupedCompiledPathHandoffTests pins corrected
persistence wording, exact legacy projection readback and unknown-commit refusal.

The evidence-admission debugging ledger is
`docs/validation/EVIDENCE_ADMISSION_DEBUGGING_LEDGER.md`. Run
`HttpEntryBoundaryRegressionTests` before reviewing this branch: it exercises
event/constructor/direct-control/property/lifecycle body HTTP routes through
ordinary and bounded readers, with markup-only, NameOf, deferred lambda,
ByRef, writable/virtual getter and inert lifecycle negatives. Its harness is
not ASP.NET runtime evidence. Semantic extractor 0.10.4 adds only source-defined
nonvirtual read-only getter call edges; a fresh scan is required for those edges.
No framework dispatch or markup-to-handler CallEdge is fabricated.
The real `samples/http-entry-boundaries` net48 fixture adds signed System.Web
override identities and MyBase/MyClass negative controls. Path algorithm 1.8
blocks sibling override candidates immediately after explicit nonvirtual calls;
ordinary virtual candidate paths remain available. Fresh 0.10.4 source facts
are needed for dispatchKind; old facts cannot recover that evidence by requery.

Grouped report positive/partial readback: `GroupedCompiledPathHandoffTests`
checks route presence independently of truncation, including all four
positive/empty and truncated/non-truncated combinations. HTML explicitly states
that retained static routes survive incomplete enumeration and terminal tiers
do not upgrade an entire route. Grouping is still lossless; traversal limits,
path algorithm, machine-readable schemas and coverage flags are unchanged.

Semantic extractor 0.10.3 fixes explicit-reference member identities when
Roslyn retargets signature types to a loaded dependency version. The resolved
metadata token is decoded from the same captured, hash-verified PE reference;
the DLL's original parameter scopes and versions are preserved. No version
wildcards, name-only matching, or provenance promotion are introduced. The
external-wrapper matrix includes an overloaded ByRef method referencing an
older dependency version, checked through ordinary and bounded readers.
This extraction fix requires a fresh scan; requerying 0.10.2 facts cannot fix
their encoded identities. Run the three bridge suites below plus
`FrameworkSignatureCandidateTests`. Full-suite, pinned OSS and authentic
Windows/private validation remain separate and are not implied by these tests.

Path algorithm 1.7 preserves explicit-reference witnesses in compact bounded
CallEdge projection. The external-wrapper matrix must pass through BOTH ordinary
and bounded combined-index readers; the positive/negative cases assert the
same reachability outcome. Algorithm 1.6 dropped these properties during bounded
reading even though the source facts retained them. A requery of an existing
0.10.2 scan suffices for this reader fix; no new source scan is needed.

Explicit reference member bridge: run `ExplicitVisualBasicContextTests`,
`SourceMetadataReconciliationTests`, and `CombinedDependencyPathTests`.
The synthetic external DLL test compiles a wrapper with parameterized command
text, scans a VB caller with hash-pinned references, persists and combines the
facts, and checks mixed database paths. Wrong hashes/identities, absent proof,
duplicate declarations and virtual dispatch must not bridge. Compiled-only
queries must not use this source-reference candidate. Unbound provenance stays
unbound. Semantic extractor 0.10.2 and path algorithm 1.6 are required; old facts
need a fresh scan, not just a requery. The rule is
`combined.paths.explicit-reference-member.v1`. No original-build equivalence,
command-value propagation, or runtime database-use claim follows. Full-suite,
pinned OSS and authentic Windows/private checks remain separate gates.

Retained IL inspection: run `python3 -m unittest discover -s scripts/validation
-p test_inspect_retained_il_body.py` (on one shell line). The read-only helper
`scripts/inspect-retained-il-body.py` follows exact source-index-local
`ilBodyFactId` links and counts `ManagedIlCallObserved`, not source `CallEdge`.
It verifies call/body file hashes and refuses ambiguous selectors and bounded
query overflow. Its console-only output is diagnostic, not a new admission
artifact. Private identities require the explicit `--local-details` flag.
`IlBodyEvidenceExtractorTests.Unbound_provenance_still_records_operand_aware_bodies`
also pins that IL calls survive value/command gaps. Neither inspection nor
analysis alone proves graph admission or database reachability.

Nested projectless VB delegation: the
`ExplicitVisualBasicContextTests.Syntax_page_reaches_semantic_database_body_only_through_unique_bridge`
matrix includes a concrete field calling a same-named protected nested method,
a missing base class, an inherited receiver with a source-visible wrapper,
and a wrapper-name negative control. It asserts exact Tier1 declaration/call
identities, real scan/index/combine/path behavior, and that unrelated sibling
database operations remain unreachable. A custom wrapper name alone is not a
database operation. These cases pass without an extractor change; they do not
establish why a private retained call is absent. Full-suite, pinned OSS and
authentic Windows/private acceptance remain separate validation gates.

For namespace-only App_Code registration candidates, run
`AppCodeRegistrationMatrixTests` with `LegacyWebFormsExtractorTests`,
`VisualBasicWebFormsCompositionTests`, `WebFormsGapFamilyRegressionTests`,
`MigrationRegressionCorpusTests` and `IntegratedMigrationReportTests`.
Scan `samples/webforms-pattern-matrix` and `samples/stacked-migration-regression`.
The 89-case matrix and known exclusions are in
`docs/validation/MIGRATION_REGRESSION_COVERAGE.md`. Full-solution and authentic
Windows/private validation remain separate gates; focused passes do not imply them.

Retained semantic/registration diagnostics: run
`python3 scripts/validation/test_retained_gap_inventory.py`. The tests pin exact
file-overlap counts without exporting private identifiers or their hashes,
missing file evidence, closed registration-state labels, deduplication and
privacy-projected hashing. Overlap is correlation,
not a root-cause or deduplicated-defect claim; unknown state remains unavailable.

The reported-shape follow-up extends `WebFormsGapFamilyRegressionTests` with
implicit With event receivers and VB Page.IsPostBack candidates. Run the adjacent
VB composition, legacy WebForms, stacked migration and integrated report suites.
Also run `python3 scripts/validation/test_retained_gap_inventory.py` for the public
compiled-reason catalog and separate compiled/other-known/unknown-rule totals.
These counts are gap occurrences, not unique defects or runtime coverage.

Runtime distribution capacity: run `RuntimeInventoryBoundaryTests` plus
`Runtime_digest_pins_dependency_bytes_without_paths_or_timestamp_discovery` and
`Retained_tool_copy_matches_the_pinned_distribution_without_rewriting_run_or_copying_external_runtime`.
All DLL/EXE/SO/dylib/deps/runtimeconfig files, including satellites and nested
build hosts, remain hashed. The traversal has one 4,096-entry limit counting
files and directories (including ignored files), not a separate 512-file limit.
Per-file 256-MiB, aggregate 2-GiB, cancellation and reparse-point guards remain.
This is bounded distribution provenance, not proof of a minimal dependency set.
Use a fresh isolated build and new preflight/run after changing the tool; never
trim runtime files or resume old tool identity to bypass inventory failure.

For the bounded WebForms gap-family batch, run `WebFormsGapFamilyRegressionTests`,
`VisualBasicWebFormsCompositionTests`, `LegacyWebFormsExtractorTests`,
`LegacyWebFormsEventIdentityTests`, `MigrationRegressionCorpusTests` and
`IntegratedMigrationReportTests`. The synthetic matrix pins escaped VB event
receivers; Boolean literal lifecycle comparisons, negation, shadows and depth;
config registration inheritance/clear; literal versus dynamic postbacks.
No claimed reduction in private gap counts follows from synthetic coverage alone.

For the first backend extraction report projection, run
`BackendExtractionSampleTests`, `GroupedCompiledPathHandoffTests`,
`ConstructedGenericSampleTests`, `FrameworkSignatureCandidateTests`,
`LazyConstructorLoggingTests` and `CompiledTwoHopCutoffTests`.
See [backend extraction scope and trial instructions](BACKEND_EXTRACTION_INVENTORY.md).
The synthetic library is scanned, never executed; retained-query coverage is not
a full-site database/HTTP inventory.

For effective inherited ASP.NET VB imports, run `WebFormsVbImportContextTests`,
`VisualBasicConfiguredImportsTests`, `FrameworkSignatureCandidateTests`,
`ScanExecutionReceiptTests`, and the focused
`Effective_vb_context_is_forwarded_and_resume_rechecks_its_hash` workflow test.
Run `scripts/tests/Test-WebFormsVbImportsCapture.ps1` under .NET Framework PowerShell
for the actual mapped-configuration capture boundary. A valid context
is current-environment observer evidence, not authenticated historical build
proof. See the effective-import section in
`docs/validation/framework-signature-candidates.md` for limitations and results.

For mixed desktop framework signature joins, run `FrameworkSignatureCandidateTests`
and `scripts/tests/Test-WebFormsGraphShare.ps1`. See the
[candidate matrix](validation/framework-signature-candidates.md) for exact-match
priority, identity refusals, ambiguity, provenance, dispatch and value-flow gaps.
Synthetic PE coverage does not replace authentic Windows ASP.NET publishing.

For generated compilation snapshot changes (PR #847), run ScanEngineTests and
CliTests in Debug with warnings as errors. Exact generated compilation inputs
receive a post-generation digest (4,096 files / 64 MiB maximum), are included in
source snapshot identity, and remain verified. obj/bin names only nominate
capture candidates, as do compiler-observed Hidden/System inputs omitted by
FileInventory (including custom intermediate directories). Immutable compiler
checksums are mandatory in each case; other build output remains outside the
source inventory. Run CSharpFullSnapshotStabilityTests, ExactSourceScopeTests,
VisualBasic tests and the Git-sensitive WebFormsWizardExecutionTests as well.

For the reproducible source + compiled website + separate DLL operator workflow,
run `./scripts/wlocal.ps1` in PowerShell 7. It builds public fixture projects,
scans and combines independent inputs, generates reports, and asserts attached,
separate and missing-provider behavior plus cap/Fill/repeatability boundaries.
See the [local replay and artifact map](../samples/fixture-build/lazy-constructor/README.md).
The current gate requires 21 command-return cases, sixteen profile cases, seven getter-return
cases, seven structured argument cases and five operator layouts (plus the native and
property corpus checks), and separately requires authentic Windows publishing when requested.
Historical validation counts below describe their named older heads.

For deep projectless cross-DLL command evidence, run:

```powershell
.\scripts\validation\Test-DeepProjectlessCorpus.ps1
```

The synthetic net48 Page fixture crosses twelve forwarding layers into a
separate legacy VB provider. It checks exact compiled method order, text/type
fingerprints, branches/cycles/decoys, unknown values, missing-provider/depth/work
refusal, logical payload/artifact guards, native proof preparation and immutable
resume. The current macOS slice passes 12 cases and visibly skips the authentic
Windows publish theory. Require both mapped/mapless ASP.NET outputs on Windows
with `-RequireWindowsPublish`; an unrun publish is never accepted as a pass.
See [corpus commands and limitations](../samples/fixture-build/deep-projectless/README.md).
The `Deep projectless Windows validation` CI lane runs this same wrapper with
required mapped/mapless publishing on a Windows runner and retains the public
synthetic result folder even when tests fail. Its result must be inspected at the
exact tested head; private application validation remains a separate owner gate.

The authentic Windows run at code head `6dbdf2baf64c3e8ce510ac2c4aa8483eed6f6372`
[passed all 14 cases, with zero failures or skips](https://github.com/joefeser/tracemap/actions/runs/36788401704).
Both actual ASP.NET publish modes passed the unchanged 32-MiB logical payload
guard: mapped read 19,483,643 bytes; mapless read 15,027,147 bytes. Retained TRX,
validation receipt, published DLL/map hashes, source hashes and separate provider
PDB hashes were inspected. Source/generator checks accounted explicitly for
Windows CRLF checkout bytes. Execution assembly hashes are retained in the
receipt, but those binaries were not uploaded for independent rehashing.
The native mixed query also passed with six routes in 391 work units. This clears
the public Windows corpus gate, not the owner-retained application gate.
The full local .NET suite at that same code head passed 2,996 tests with zero
failures and one explicit Windows-only skip in 16 minutes 38 seconds. Both
cases of the skipped theory passed in the authentic Windows run above.

The native five-handler mixed query now prioritizes encoded IL transitions and
uses a bounded reverse terminal-distance pass to prune branches that cannot finish
inside the configured depth. All pass work is charged to the same global budget;
an incomplete reverse pass is discarded. The reproduced query retains six routes
in 391 work units instead of exhausting 100,000 with no paths. It checks all five
handlers, both branch literals, the exact deep compiled chain and text/type
candidate, unknown values and decoy exclusion. Depth/cycle gaps stay partial;
this is not exhaustive mixed/compiled parity, parameter-value propagation,
physical drive-read measurement or private migration readiness.

For native one-command start, run the preparation, preflight, execution and
native-scale suites. Pin explicit receipt/attestation authority, new-root
reservation, original-config stability across phases, fresh and immutable
attachment, failed-scan recovery and byte-identical completed resume. The
2026-09-29 rebuilt slice passed 182 checks with zero failures/skips; final
exact-head regression and private Windows acceptance remain separate gates.
Strict fresh synthetic 32/256-page scale retains all 24,000/192,000 sparse
methods and 128/1,024 static paths under declared stress budgets; see
[measured scale and limitations](validation/webforms-native-scale-2026-09-29.md).

For native graph-query work accounting, run the combined dependency-path,
grouped compiled handoff, Web Forms packet, native execution/status and native
subprocess-scale suites. Pin a shared two-root work/path cap, exact exhaustion,
no-terminal search work, optional historical counters and grouped round-trip.
Page and compiled queries each share a budget across their roots; their measured
sum is not graph-admission or total phase work. Verify an old retained run still
reports missing measurements as unknown without rewriting its proof.

Git identity probing must distinguish process exit from complete redirected
output. A timed-out, faulted, cancelled or required-empty pipe read is a failed
probe and participates in the existing single bounded retry; an intentionally
empty repository prefix remains valid. `GitMetadataOutputTests` pins this
distinction without scheduling-dependent sleeps. A targeted identity fixture
pass does not replace a new exact-head full regression after a failure.

`LazyConstructorLoggingTests` joins the nonparallel Git-metadata-sensitive
collection because its selected compiled roots require a real scan commit.
An early `LAZY_CORPUS_GIT_IDENTITY_UNAVAILABLE` assertion distinguishes failed
Git identity acquisition from route-resolution failures without fabricating a
commit. This isolation is not proof that all concurrent production probes
succeed; the scanner keeps bounded probes and explicit unknown-identity gaps.

For native compiled Web Forms completed-run copies, validate the execution,
preflight, preparation, input-validation, evidence-query and native-scale suites.
The 2026-09-28 rebuilt slice passed 201 tests with zero failures/skips in 3 minutes
10 seconds; exact-head full regression is a separate gate. A retained public
256-page/1,024-variant run survived two verified copies and bounded retrieval.
These are local static-artifact checks, not private Windows junction, full-site,
runtime SQL or cleanup acceptance. See
[native workflow relocation and retention](WEBFORMS_NATIVE_WORKFLOW.md#durable-completed-run-copies-and-retention-planning).

This guide defines the repeatable checks used to validate language adapters and cross-index analysis. It complements `docs/ACCEPTANCE.md`: acceptance defines expected behavior, while this file describes the concrete sample and open-source smoke set.

For an operator-oriented multi-repository Angular/.NET scan, combination, and
interaction-query workflow, see
[Angular and .NET interaction mapping](ANGULAR_DOTNET_INTERACTION_RUNBOOK.md).

TraceMap validation must stay deterministic and evidence-backed. Do not add LLM calls, embeddings, or prompt-based classification to validation.

The first bounded Windows Task 11 lane, its independent public ILAsm smoke,
private receipt contract, and C++/CLI feasibility inventory are documented in
[Task 11 Windows lane](validation/TASK11_WINDOWS_LANE.md). It is local-only and
does not make the historical corpus a public CI dependency.

## Required Matrix

For HTTP legacy compatibility, run `OutboundHttpCoverageTests` and
`OutboundHttpLegacyCoverageTests` plus `scripts/validation/http-coverage-smoke.py`.
The representative net452/net472 C#/VB matrices are generated from public
reference metadata, not work-machine contributions. The projectless net472 VB
Website control must emit a Tier3 `vb.syntax.http-candidate.v1` HTTP candidate,
retain it through path/inventory reports, and emit `vb.syntax.http-coverage-gap.v1`
with its partial-coverage message in Markdown; zero HTTP facts is not clean absence.
Public Windows results must identify the tested commit/run. Private application
validation and pinned OSS smokes remain separately reported gates.

Every language adapter should have:

| Check | Purpose |
| --- | --- |
| local modern sample | proves full semantic path when compiler/project loading works |
| local broken sample | proves syntax fallback and reduced coverage labels |
| reducer fixture | proves contract delta matching through shared facts/index schema |
| SQLite relationship queries | proves `call_edges`, `object_creations`, `argument_flows`, symbols, and relationship tables are populated when facts exist |
| value-origin flow queries | proves direct parameter forwarding, bounded local aliases, and unique constructor field origins are represented without crossing ambiguous boundaries |
| integration facts | proves HTTP/API, config, SQL/DB, serializer, and package/dependency facts where supported |
| combine/report/paths/reverse/export smoke | proves shared schema compatibility, combined dependency reporting, static dependency path queries, and reverse dependency-surface queries across adapters |
| public OSS smoke | proves larger real-world repos complete without unchecked assumptions |
| private-path guard | proves generated docs/scripts do not leak developer-local paths |
| artifact conformance | proves manifest/fact shape, registered rules, extractor provenance, minimum SQLite columns, and JSONL-to-SQLite parity |

## Required Local Commands

Run these before opening or updating a PR that changes scanner behavior:

The build must not introduce compiler or analyzer warnings. Resolve warnings before pushing the PR; narrowly suppress a proven tool false positive only at the affected call and protect the intended behavior with a test.

```bash
dotnet build src/dotnet/TraceMap.sln -c Debug -warnaserror
python3 scripts/run_dotnet_sdk_groups.py
npm run check --prefix src/typescript
JAVA_HOME=/opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home gradle -p src/jvm test
python3 -m venv /tmp/tracemap-python-venv
/tmp/tracemap-python-venv/bin/python -m pip install -e "src/python[dev]"
/tmp/tracemap-python-venv/bin/python -m pytest src/python/tests
PYTHON_BIN=/tmp/tracemap-python-venv/bin/python ./scripts/smoke-python-endpoints.sh
(cd src/go && go vet ./... && go test -race ./...)
python3 scripts/test_validate_adapter_artifacts.py
./scripts/check-private-paths.sh
```

### SDK isolation

Install both the current .NET 10 SDK and the exact version in
`samples/sql-database-matrix/global.json`, including targeting packs. Verify
`dotnet --version` from that directory. MSBuild registration lasts for the
process. Running all tests in one host can therefore make the first semantic
scan choose the wrong toolset for later cases. Do not relax the fixture pin.

The runner above starts two test hosts per shard, including the unfiltered
local run. Mark a test that loads a project under the pinned SQL tree with
`[Trait("SdkGroup", "SqlMatrix")]` at method or whole-class scope. Leave
unrelated methods unmarked. Do not mix projects requiring different SDKs
within a single test. Compiled-only and projectless inputs do not by
themselves require the SQL SDK. New unmarked classes still run by default.

For the minimal collision use
`python3 scripts/run_dotnet_sdk_groups.py --filter 'FullyQualifiedName~MsBuildRuntimeRegistrationTests|FullyQualifiedName~SqlDatabaseMatrixTestsNet45.'`.
Expect one default case and two pinned cases. The selector's OR arms are
each intersected with the group predicate. Use a fresh results directory:
`default.trx` and `sql.trx` are siblings for one shard, not separate shards.
An empty filtered half is diagnostic only (`.empty`); an empty selection fails.

## WITS-reviewed merges

Wait for all GitHub checks to pass and ACK to report `merge_ready` on the PR head. The owner signs the reviewed head SHA, base SHA and check evidence with a passkey in WITS. Immediately before dispatch, the laptop runner rereads all three. If the head, base or checks have changed, it stops. Capture fresh evidence, rerun ACK and obtain a new passkey approval before trying again.

GitHub enforces the approved head SHA with `gh pr merge --merge --match-head-commit`. The base and checks can still change between the laptop’s final read and GitHub creating the merge commit. The owner accepts that window for this workflow. After the merge, WITS checks both parents and rereads the checks so it can flag a different base or a non-green result for investigation. This detects a discrepancy after the commit already exists.

Verify the merge by comparing the commit in the WITS receipt with GitHub’s merge commit and its parents with the approved base and head. If the runner loses contact after dispatch, it reads the existing GitHub merge on recovery and reconciles the receipt. An open PR with uncertain dispatch or a mismatched receipt requires owner investigation.

## Pull Request Test Lane (change-impact v1)

The `.NET adapter` job in `adapter-validation.yml` selects its lane from the pull
request's changed paths with `scripts/select_dotnet_test_lane.py` (unit tests in
`scripts/test_select_dotnet_test_lane.py`), in a small `Select .NET lane` job that runs
first and hands the lane to the test job as a matrix. The selection is deterministic and
every ambiguity resolves to the full suite:

| Changed paths | Lane |
| --- | --- |
| `src/dotnet/TraceMap.{Core,Cli,Storage,Combine,Reporting,Reduction}/**`, `rules/**`, `Directory.Build.*`, `global.json`, `TraceMap.sln`, `TraceMap.Tests.csproj`, shared test helpers (non-`*Tests.cs` files in the test project), the `AGENTS.md` root marker fixtures walk up to, the selector, its weights table or generator, or its workflow | full suite |
| `samples/sql-database-matrix/**` or `SqlDatabaseMatrixTests.cs` | the SQL-matrix family runs (`FullyQualifiedName~SqlDatabaseMatrixTests`) |
| `samples/outbound-http-coverage/**` or `OutboundHttp*Tests.cs` | the outbound-HTTP family runs |
| `samples/compiled-dotnet-evidence/**`, `samples/fixture-build/**` or `WebFormsReview*Tests.cs` | the WebForms-review family runs |
| anything else (other test files, docs, site, scripts, workflows, adapters, the Oracle project, the Access / SqlValidation / EndpointAlignment projects, non-campaign samples) | reduced lane: campaign families not triggered are excluded with `FullyQualifiedName!~…`; the step name and job summary say **partial** |

Pushes to `dev`/`main`, `workflow_dispatch`, missing or failed change-path lookups and
change sets of 250+ files always run the full suite. Renamed files contribute both their
old and new paths. The excluded families are the suite's heavy, self-contained lanes
(measured 2026-10-18: 21 classes, 347 of 4,391 tests, 58% of test-minutes); a reduced
run is a partial result and is labelled as such, never a claim that those lanes passed.
The trade-off is deliberate: a pull request can merge on a reduced pass, and a
regression in an excluded family then surfaces on the `dev` push, before promotion to
`main`. Known limitation: the family exclusion is by class-name substring, so a
campaign-named test class added inside a neutrally named file is excluded until that
push; keep the one-class-per-matching-file convention for campaign families.

### Hosted shards

Every pull request and manual dispatch runs its lane as four parallel hosted
`ubuntu-latest` jobs — `.NET adapter (shard-1)`, `(shard-2)`, `(shard-3)` and `(rest)` —
split by test class, plus a `.NET adapter` summary job that fails when any shard failed
or the selector did not run, so a required-status rule has one stable name to point at.
The split is packed from `scripts/dotnet-test-class-weights.json`, the per-class
durations and case counts of one run. Every hosted shard uploads its trx as a
`dotnet-trx-<shard>` artifact — the self-hosted push entry uploads none, since its trx
would name the box's user and paths — so the table is regenerated from the runner class
that actually executes the shards:

```bash
gh run download <full-lane run id> --pattern 'dotnet-trx-*' --dir trx
python3 scripts/generate_dotnet_test_class_weights.py trx/*/*.trx --commit <sha> --runner ubuntu-latest
```

The generator refuses a class that appears in two shard files (the shards would overlap),
and the table carries the generator's SHA-256 and the SHA-256 of its privacy-projected
input (the class map only — never a trx, which names the machine and its paths); the
selector recomputes the input digest on load, so a hand-edited table fails the run.
Heaviest class first into the lightest of four bins packs the bins to within a class of
each other. The current table is the hosted shard run at `5b4f4f7fa`: 236 classes,
4,394 cases, 53.6 hosted test-minutes, 13.4 per bin. The floor under any packing is the
longest serialized class: xunit runs a class's cases on one thread, so a shard cannot
finish its tests sooner than its longest class, whatever else it carries.
`IlBodyEvidenceExtractorTests` was that floor (95 cases, 5.6 minutes on one thread); it
is now nine sibling classes — the original plus `…Decoding`, `…ArtifactsAndReaders`,
`…Collections`, `…EventWiring`, `…LateBinding`, `…Narrowing`, `…OverloadAmbiguity` and
`…Receivers`, 18 cases and 1.4 minutes at most — whose names all contain
`IlBodyEvidenceExtractorTests`, so every existing `--filter` lane still matches the whole
family; the helpers they share live in `IlBodyEvidenceExtractorShared`. A class the
table does not yet list runs in `rest` until the table is regenerated from the next
full-lane run, which is exactly how the siblings ran on the pull request that split
them. The next two floors went the same way: `IlRewriteEvidenceExtractorTests` (43
cases, 3.3 minutes on one thread) is now three siblings — the original, `…Gaps` and
`…LanesAndArtifacts`, with the helpers in `IlRewriteEvidenceExtractorShared` — and
`OutboundHttpLegacyCoverageTests` (one legacy matrix of seven target frameworks in two
languages, 3.7 minutes) runs its rows by language in `…CSharp` and `…VisualBasic`, which
share the matrix body through `OutboundHttpLegacyCoverageShared`, while the original class
keeps its projectless-website case; the family filters match every sibling as before.
The longest serialized class is now `IlRewritePdbEvidenceExtractorTests` (30 cases,
2.4–3.6 minutes across runs — hosted class times vary that much), then
`WebFormsReviewPreparationTests` (70 cases, 2.2 minutes).

Shards 1–3 are explicit class lists, `FullyQualifiedName~<class>.|…`. The trailing dot
is the method separator in a test's fully qualified name, so `…ExecutionTests.` cannot
match `…ExecutionTestsRelocation.<method>`. `rest` is the catch-all,
`FullyQualifiedName!~<class>.&…` over every listed class, so a class the table does not
know — new, renamed or split — always runs there and nothing falls through. In the
reduced lane the family exclusions are ANDed onto every class term (vstest binds `&`
tighter than `|` and has no parentheses) and appended to the catch-all; a shard left with
no classes is dropped. Only `rest`, which every lane keeps, runs the `scan` and uploads
`adapter-index-dotnet` for the combine job. A push to `dev`/`main` is the one non-sharded
entry: the whole suite in one job on the self-hosted runner, as before.

Verified with `dotnet test --list-tests` under each shard's filter and again by the shard
runs themselves: full lane 1,027 + 1,015 + 1,189 + 1,163 = 4,394, the unfiltered total;
reduced lane 1,023 + 846 + 1,086 + 1,092 = 4,047 = 4,394 − the 347 campaign-family cases.
Every count equals the table's class-level expectation, which the job summary prints per
shard. Limitations: those expectations are class-level, so in the reduced lane a family
token inside a listed class's *method* name would trim that shard by that one test (none
exist today); and the table cannot vouch for classes it does not list, which is exactly
why the catch-all exists — a class name containing another class's name plus a dot
cannot occur within one assembly, since a type and a namespace cannot share a name, and
the loader rejects any such pair in the table. Durations measured on one runner class do
not transfer uniformly to another: packed from the 5950X's 32-thread run (139.4
test-minutes there), one hosted shard took 7m17s of tests against 3m39s–5m02s for the
other three, because a long serial class that finished alone there was under-weighted;
packing from the hosted shards' own trx removes that.

Where the job runs: only pushes to `dev`/`main` — reviewed, merged code — execute on
the self-hosted Linux runner (labels `self-hosted, linux-x64, amd5950x`; a 16-core box
that runs the full suite in ~12 minutes in one job, against ~22 on hosted `ubuntu-latest`).
Every pull request and manual dispatch runs on hosted runners, sharded as above. The
workflow file itself is not the boundary: a `pull_request` run executes the PR head's
workflow files, so a pull request could rewrite `runs-on` or add a workflow, and moving
the self-hosted job to another file would not change that. The boundary is the
repository's requirement that every run from an outside contributor be approved by a
maintainer before it starts, plus the write access a same-repository pull request already
has; inside the workflow, the selector simply never emits the self-hosted runner for a
`pull_request` or `workflow_dispatch` event, so no approved run reaches it by default.
Before the shards, the hosted `.NET adapter` job (16–22 minutes) was a pull request's
critical path once the Windows `package-smoke` lanes had fanned out across four parallel
jobs per OS (`metadata`, `pdb-rewrite`, `il-body`, `distribution`). If the runner is
offline, the `dev`/`main` push job queues rather than falling back, so a dead runner is
visible.

The same table is the local gate policy: before pushing a head whose changes are
confined to leaf areas (review fixes, test-only edits, docs), run the touched lanes;
run the full Debug suite with `-warnaserror` for shared-core changes and on the final
head before merge.

### Per-adapter PR gating, auxiliary workflow tiering, and parallel SQL lanes

To keep single-change pull requests fast without reducing `dev`/`main` coverage:

- **Per-adapter gating (`adapter-validation.yml`)**: `select_adapters()` in
  `scripts/select_dotnet_test_lane.py` emits `run_typescript`, `run_python`, `run_jvm`,
  `run_swift`, and `run_combine`. On pull requests, non-.NET adapters run when their
  `src/<adapter>/`, `samples/<adapter>-*`, or adapter-consumed schema paths (such as
  `docs/contracts/base44-static-evidence.v1.schema.json` for TypeScript) are touched; changes to cross-adapter
  contract or shared-fixture paths (`TraceMap.Combine`, `TraceMap.Storage`,
  `TraceMap.Cli/Program.cs`, `TraceMap.Reporting/CombinedDependencyReport.cs`,
  `samples/sql-shape-fixtures/`, `samples/contract-deltas/`, `samples/modern-sample/`,
  `rules/`, `validate-adapter-artifacts.py`, the selector, or the workflow), PRs touching
  two or more non-.NET adapters, `push` events to `dev`/`main`, `workflow_dispatch`,
  missing change data, and large change sets (250+ files) always run all five adapters
  and `Five-adapter combine`.
- **Parallel Windows SQL compatibility (`sql-database-compatibility.yml`)**: split into
  three parallel `windows-latest` job definitions (four runners total) —
  `sdk-and-regression-guards`, `native-compatibility` (matrix across
  `--gates parameter,reader` and `--gates helper,field`), and `sql-cli-matrix` (using
  `sql-coverage-smoke.py --jobs 4` across disjoint `(tfm, language)` fixtures; duplicate
  HTTP CLI matrix coverage remains in `outbound-http-compatibility.yml` with `--jobs 4`).
- **PR vs `dev`/`main` tiering across heavy Windows/multi-OS workflows**: pushes to
  `dev`/`main` and manual dispatches keep blanket `src/dotnet/**` path triggers and full
  OS matrices (`ubuntu-latest`, `macos-latest`, `windows-latest`). Pull requests scope
  `pull_request.paths` to domain-relevant and shared scan/build paths and defer
  `macos-latest` on `local-distribution-validation.yml` and
  `compiled-dotnet-extended-validation.yml` to `dev`/`main` pushes and `workflow_dispatch`.
- **PR concurrency cancellation and NuGet caching**: workflows targeting `dev`/`main`
  key `concurrency.group` by `github.ref` for `pull_request` events (with
  `cancel-in-progress: true`) and by `github.run_id` for `push`/`workflow_dispatch`
  events (with `cancel-in-progress: false`), so superseded PR runs cancel immediately
  while queued `dev`/`main` push runs are never replaced or cancelled. Hosted `.NET` jobs
  cache `~/.nuget/packages` (skipped on self-hosted `push` runs).

## Web Forms large-index report memory

For changes to packet input loading or serialization, run the memory regressions
alongside the full .NET suite:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter 'FullyQualifiedName~WebFormsReportMemoryTests'
TRACEMAP_MEMORY_TEST_FULL_READER=1 dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-build --filter 'FullyQualifiedName~Large_repetitive_fact_payload' \
  --logger 'console;verbosity=detailed'
TRACEMAP_MEMORY_TEST_ROWS=1000000 dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-build --filter 'FullyQualifiedName~Large_repetitive_fact_payload' \
  --logger 'console;verbosity=detailed'
```

The fixture inserts 1 KiB unused syntax properties directly into SQLite rather
than building a million in-memory test facts. Normal CI uses 100,000 noise rows;
the opt-in scale is clamped to 100,000–2,000,000. The full-reader comparison is
opt-in because it deliberately exercises the old allocation-heavy reader. Run
it in its own test process; do not enable it for the million-row check on a
memory-constrained host.

Assertions cover byte-equivalent path/provenance output, an unchanged index
hash, global symbol collisions, unknown/declared surfaces, referenced supporting
IDs, oversized rows, fact/edge/text/snapshot admission limits, explicit partial
coverage without incomplete-graph absence conclusions, 518 independent roots,
streamed JSON byte parity, and cancellation without partial publication.

The test logs retained text/row counts and process-wide managed allocation deltas
around each report call. These are not live heap or OS working-set quotas.
Temporary row allocations may grow with visited rows even while retained graph
input stays constant. Record process peak RSS separately with a platform profiler
and describe whether it includes the test runner, fixture construction, and child
processes. Synthetic results do not prove that an owner's full private index fits
the default limits; the existing-index Windows rerun remains required.

## Public Demo Workflow

Run the public demo when validating the open-source walkthrough or generated public artifacts:

```bash
./scripts/demo-public.sh
./scripts/demo-public.sh .tracemap-demo
```

The default demo uses only checked-in samples. It does not clone public repositories, read private repositories, call external analysis services, query package registries, or run vulnerability/license/compatibility analysis. First-run build restore may still need network access for local toolchains such as NuGet or npm.

Current default behavior:

- checks `git`, `.NET`, `node`, and `npm`
- builds the .NET solution and TypeScript adapter
- restores the checked-in .NET sample projects before scanning; the endpoint server uses the real ASP.NET framework reference so the positive path does not depend on an unresolved-attribute fallback
- scans `samples/modern-sample`
- scans `samples/endpoint-server-aspnet`
- scans `samples/typescript-modern-sample`
- scans `samples/endpoint-client-angular`
- scans `samples/public-demo/before`
- scans `samples/public-demo/after`
- combines the endpoint stack with labels `public-ts-client` and `public-dotnet-server`
- combines a mixed stack with labels `public-dotnet-modern`, `public-dotnet-server`, `public-ts-modern`, and `public-ts-client`
- combines before/after public-demo snapshots with label `public-demo-api`
- runs the combined dependency report and asserts endpoint evidence from the combined report
- runs targeted `tracemap paths`, `tracemap route-flow`, and `tracemap reverse` over the generated endpoint stack
- generates `portfolio-manifest.json` from generated combined indexes and runs `tracemap portfolio`
- runs `tracemap diff`, `tracemap impact`, and `tracemap release-review` over the generated public-demo before/after snapshots
- writes `demo-summary.md` and `demo-summary.json`
- runs a generated-output sentinel scan over public-shareable summaries and reports
- marks Python as `not_requested` unless `--include-python` is passed; requested Python scanning is currently `deferred` to a follow-up slice
- marks JVM as `unavailable` when Java 21 is absent

For single-scan symbol change-impact work, run the focused artifact/query contract tests in addition to the full .NET suite:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter 'FullyQualifiedName~ReverseImpact'
```

The focused suite must cover a real scan persisted through `SqliteIndexWriter`, read-only artifact loading, exact snapshot identity, direction preservation, deterministic JSON, ambiguous selectors, bounded truncation, contained-member expansion, and explicit semantic HTTP/database opt-ins. This command is separate from the combined-index `tracemap reverse` smoke path.

The release-review section is available as a deterministic static evidence packet over the public-demo before/after snapshots. Contract-delta, SQL/schema, package compatibility, path context, and reverse context sections remain not requested, unavailable, or deferred inside the release-review report unless compatible inputs are explicitly supplied.

Troubleshooting:

- If the demo refuses an in-repo output directory, use `.tracemap-demo/` or add a generic ignored output path before running the script.
- If .NET or TypeScript build restore fails, run the build/test commands above directly to restore local toolchain dependencies and inspect their native diagnostics.
- Reduced sample scan and report coverage is expected for samples that intentionally rely on syntax fallback or missing framework packages. The summary labels those sections as partial while preserving rule-backed evidence counts.

## Local Review Progress Diagnostics Smoke

Run this when changing `LocalReviewCommand`, `ScanProgressReporter`,
`ScanEngine` progress instrumentation, or the Roslyn cancellation seams:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter 'FullyQualifiedName~ScanProgressDiagnosticsTests|FullyQualifiedName~LocalReviewCommandTests'
```

Expected coverage:

- progress lines reach the immediate progress console (stderr) before a
  blocking scan completes, and never route through the buffered scan output
  capture;
- heartbeats every 15 seconds report only categorical stage, elapsed
  milliseconds, last completed stage, and sequence, with bounded checkpoint
  history (heartbeats excluded, at most 32 events);
- the sanitized checkpoint contains no repository, project, path, or symbol
  values supplied by adversarial fixtures;
- the durable checkpoint exists before final publication and survives
  cancellation and timeout with the exact last successful categorical stage;
- `--timeout-seconds` returns the typed `LOCAL_REVIEW_TIMEOUT` failure and
  never publishes a successful review; invalid bounds and unsafe progress
  paths fail closed before scanning;
- solution, project, and compilation ordinals are deterministic across runs;
- enabled diagnostics leave deterministic evidence bytes unchanged (facts and
  report byte-identical; manifest and receipt compared after normalizing the
  pre-existing `scannedAt` and stage-duration observations).

For a manual synthetic Web Forms smoke with diagnostics enabled (the fixture
is synthesized on the fly; tests build equivalent ones):

```bash
mkdir -p /tmp/tracemap-webforms-smoke && cd /tmp/tracemap-webforms-smoke
cat > Sample.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
</Project>
EOF
printf '<%%@ Page Language="C#" CodeBehind="Default.aspx.cs" Inherits="Sample.Default" %%><asp:Button ID="Save" runat="server" OnClick="Save_Click" />' > Default.aspx
printf 'namespace Sample; public class Default { protected void Save_Click(object sender, System.EventArgs e) { } }' > Default.aspx.cs
git init -q . && git add . && git -c user.name=TraceMap -c user.email=smoke@example.invalid commit -qm smoke

dotnet run --project <repository-root>/src/dotnet/TraceMap.Cli -- local-review run \
  --repo /tmp/tracemap-webforms-smoke \
  --out /tmp/tracemap-review-smoke \
  --webforms-modernization \
  --diagnostic-progress /tmp/tracemap-review-progress.json \
  --timeout-seconds 600
```

The run must emit `tracemap-progress ...` lines to stderr immediately, keep
`/tmp/tracemap-review-progress.json` valid per
`docs/contracts/tracemap-scan-progress.v1.schema.json` throughout, and leave
the checkpoint behind with `local-review-publication` completed on success.
It must also leave
`/tmp/tracemap-review-progress.json.performance.json` valid per
`docs/contracts/tracemap-scan-performance.v1.schema.json`, with complete
specialized-extractor timing coverage on success, a bounded heartbeat count,
and no source identity. The slowest extractor is reported only from a
retained start/terminal pair. Both receipts are operational observations, not
evidence facts.
An empty `/tmp/tracemap-review-smoke` during execution is expected: work is
staged in a hidden sibling until the atomic publication rename.

## MSBuild Binary-Log Evidence

For changes to explicit `.binlog` ingestion, run the focused synthetic suite:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~MsBuildBinlogExtractorTests
```

For a pinned local product smoke, generate a binary log from the checked-in
modern sample and supply it explicitly with the current commit:

```bash
smoke_root="$(mktemp -d)"
dotnet build samples/modern-sample/ModernSample.csproj \
  -bl:"$smoke_root/modern-sample.binlog"
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo samples/modern-sample \
  --out "$smoke_root/scan" \
  --binlog "$smoke_root/modern-sample.binlog" \
  --binlog-commit-sha "$(git rev-parse HEAD)"
```

Confirm `facts.ndjson`, `index.sqlite`, `report.md`, and `logs/analyzer.log`
contain only the TraceMap-owned allowlist: artifact SHA-256, recorded build
result, repository-relative project/graph identities, safe diagnostic
code/severity/location, aggregate counts, provenance, limitations, and
categorical gaps. Do not publish or retain the raw binlog. The smoke observes
artifact contents only; it does not authenticate the artifact, prove the build
ran at the declared commit, prove tests passed, or grant deployment/release
approval.
- If endpoint, path, reverse, or portfolio assertions fail, inspect the generated JSON reports under `reports/`; accepted evidence rows must include rule IDs, evidence tiers, source labels, commit SHAs, and supporting fact or edge IDs where the report exposes them.
- If the generated public-report sentinel fails, inspect the relative file paths and category it prints. Keep scan manifests, SQLite files, facts, and logs local-only; public summaries and reports must use hashes, labels, or relative paths.

Generated outputs under `scans/**`, SQLite files, facts, manifests, and logs are local-only artifacts and may contain temporary execution details. Public-shareable `demo-summary.*` and `reports/**/*.md|json` artifacts must not contain raw scripts, SQL, snippets, config values, connection strings, raw URLs with credentials, private paths, or local absolute paths.

Use `.tracemap-demo/` for an in-repo output root; it is ignored by git. Other in-repo output directories are rejected unless `git check-ignore` proves they are ignored.

For JVM CLI smoke, also run:

```bash
JAVA_HOME=/opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home gradle -p src/jvm installDist
```

For Swift adapter changes, run the Swift package and checked-in sample scans.
The Swift package currently resolves a pinned SwiftSyntax dependency for
source declaration/call extraction, so first-run validation may need network
access for SwiftPM dependency restore. `swift test` needs XCTest, which ships
with a full Xcode toolchain; when `xcode-select -p` points at
`/Library/Developer/CommandLineTools`, prefix the command with
`DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer` instead of changing
the system selection:

```bash
swift build --package-path src/swift
swift test --package-path src/swift
swift run --package-path src/swift tracemap-swift-smoke-tests
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-package-basic --out /tmp/tracemap-swift-package-basic
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-dependency-surfaces --out /tmp/tracemap-swift-dependency-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-http-api-client-surfaces --out /tmp/tracemap-swift-http-api-client-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-ui-surfaces --out /tmp/tracemap-swift-ui-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-storage-data-surfaces --out /tmp/tracemap-swift-storage-data-surfaces
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-sql-engine-attribution --out /tmp/tracemap-swift-sql-engine-attribution
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-diagnostics-reduced --out /tmp/tracemap-swift-diagnostics-reduced
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-metadata-reduced --out /tmp/tracemap-swift-metadata-reduced
swift run --package-path src/swift tracemap-swift scan --repo samples/swift-metadata-unsupported --out /tmp/tracemap-swift-metadata-unsupported
swift run --package-path src/swift tracemap-swift scan --repo samples/no-swift --out /tmp/tracemap-no-swift
test -f /tmp/tracemap-swift-package-basic/scan-manifest.json
test -f /tmp/tracemap-swift-package-basic/facts.ndjson
test -f /tmp/tracemap-swift-package-basic/index.sqlite
test -f /tmp/tracemap-swift-package-basic/report.md
test -f /tmp/tracemap-swift-package-basic/logs/analyzer.log
test -f /tmp/tracemap-swift-dependency-surfaces/facts.ndjson
test -f /tmp/tracemap-swift-http-api-client-surfaces/facts.ndjson
test -f /tmp/tracemap-swift-http-api-client-surfaces/index.sqlite
test -f /tmp/tracemap-swift-http-api-client-surfaces/report.md
test -f /tmp/tracemap-swift-ui-surfaces/facts.ndjson
test -f /tmp/tracemap-swift-ui-surfaces/index.sqlite
test -f /tmp/tracemap-swift-ui-surfaces/report.md
test -f /tmp/tracemap-swift-storage-data-surfaces/scan-manifest.json
test -f /tmp/tracemap-swift-storage-data-surfaces/facts.ndjson
test -f /tmp/tracemap-swift-storage-data-surfaces/index.sqlite
test -f /tmp/tracemap-swift-storage-data-surfaces/report.md
test -f /tmp/tracemap-swift-storage-data-surfaces/logs/analyzer.log
test -f /tmp/tracemap-swift-diagnostics-reduced/scan-manifest.json
test -f /tmp/tracemap-swift-diagnostics-reduced/facts.ndjson
test -f /tmp/tracemap-swift-diagnostics-reduced/index.sqlite
test -f /tmp/tracemap-swift-diagnostics-reduced/report.md
test -f /tmp/tracemap-swift-diagnostics-reduced/logs/analyzer.log
test -f /tmp/tracemap-swift-metadata-reduced/scan-manifest.json
test -f /tmp/tracemap-swift-metadata-unsupported/scan-manifest.json
test -f /tmp/tracemap-no-swift/scan-manifest.json
dotnet run --project src/dotnet/TraceMap.Cli -- export --index /tmp/tracemap-swift-package-basic/index.sqlite --out /tmp/tracemap-swift-export --format json
dotnet run --project src/dotnet/TraceMap.Cli -- combine --index /tmp/tracemap-swift-package-basic/index.sqlite --label swift --out /tmp/tracemap-swift-combined.sqlite
dotnet run --project src/dotnet/TraceMap.Cli -- report --index /tmp/tracemap-swift-combined.sqlite --out /tmp/tracemap-swift-report
dotnet run --project src/dotnet/TraceMap.Cli -- combine --index /tmp/tracemap-swift-storage-data-surfaces/index.sqlite --label swift --out /tmp/tracemap-swift-storage-combined.sqlite
dotnet run --project src/dotnet/TraceMap.Cli -- report --index /tmp/tracemap-swift-storage-combined.sqlite --out /tmp/tracemap-swift-storage-report
dotnet run --project src/dotnet/TraceMap.Cli -- export --index /tmp/tracemap-swift-sql-engine-attribution/index.sqlite --out /tmp/tracemap-swift-sql-engine-export --format json
scripts/smoke-swift-route-flow.sh /tmp/tracemap-swift-route-flow-smoke
./scripts/check-private-paths.sh
git diff --check
```

For any adapter output produced by the commands above, run:

```bash
python3 scripts/validate-adapter-artifacts.py <scan-output>
```

For Swift SQL engine attribution changes, `swift test` and the self-tests cover
the fixture, and `samples/swift-sql-engine-attribution` is the checked-in smoke.
Confirm in `facts.ndjson`, `index.sqlite`, the JSON export and `report.md`:

- `SqlTextUsed` and `QueryPatternDetected` facts for checked-in `.sql`
  resources and generic wrapper calls carry `frameworkFamily=unknown`,
  `engineEvidence=unknown` and `swift.storage.sql.v1`. The `FileInventoried`
  facts of `.sql` resources use `swift.storage.sql.v1` too but state no engine:
  they carry only `language`, `inventoryKind`, `relativePathHash`, `sizeBytes`
  and `staticEvidenceOnly`. Only a SQLite-only API site such as
  `sqlite3_prepare_v2` carries `frameworkFamily=sqlite`,
  `engineEvidence=identified-api-site` and `swift.storage.sqlite.sql.v1`.
- Text hash, shape hash, operation, table, `sqlSourceKind`, span and tier of
  each SQL fact are the same values the previous adapter version produced; only
  the family, rule ID and new `engineEvidence` differ. Never read the previous
  version's SQLite labels on SQL resources as provider proof.
- Four `swift-storage-dynamic-sql` gaps keep the engine basis of their site: the
  two interpolated sites (one `unknown`, one `sqlite` with
  `engineEvidence=identified-api-site`) and two hits of the unchanged
  indirect-argument pass on the `sql: String` parameter declarations (both
  `unknown`). A dynamic wrapper call and an identified SQLite API site that
  share a line emit two gaps on that line, each with its own site's basis (the
  self-test covers it; the checked-in sample has no such line).
- `Resources/empty.sql` emits `swift-storage-sql-resource-empty` and no SQL fact.
  An unreadable resource cannot be checked in; the self-test covers it with
  invalid UTF-8 (`swift-storage-sql-resource-unreadable`, no SQL fact).
- Two scans of the fixture produce byte-identical `facts.ndjson`.
- The self-test `legacySqlRowsRoundTripWithoutProviderPromotion` replays the 16
  SQL rows `tracemap-swift/0.1.0` produced for this sample, stored in
  `src/swift/Tests/TraceMapSwiftTests/Fixtures/swift-sql-engine-attribution-tracemap-swift-0.1.0.json`,
  against the current adapter: span, tier, target and every content property
  are preserved, the zero-byte resource is a gap instead of a fact, and no row
  names SQLite unless it is an inline literal at an identified API site. Fact,
  scan and commit IDs are not compared; they change with every scanner version.
  To verify the frozen baseline, build the adapter at `2a43954cf4f6c95a3c69ca5bc093d5a042659ba7`
  in a separate checkout and scan the current public sample with that binary.
  Run `python3 scripts/swift_sql_legacy_fixture.py "$SCAN_DIR" | cmp - src/swift/Tests/TraceMapSwiftTests/Fixtures/swift-sql-engine-attribution-tracemap-swift-0.1.0.json`.
  The generator hashes its own bytes and only the sorted, compact JSON projection
  of the public rows. Changes to that projection require explicit fixture review.
- The export of a `0.1.0` index and of a `0.2.0` index of this sample differ
  only in the SQL rule split: `factsByRule` shows 16 facts under
  `swift.storage.sqlite.sql.v1` for `0.1.0`, and 13 under `swift.storage.sql.v1`
  plus 2 under `swift.storage.sqlite.sql.v1` for `0.2.0`; call edges and
  relationships are the same.

## Microsoft Access Adapter Smoke

Source-neutral Access design-evidence contract changes can be validated on
macOS with synthetic bundles and do not require Access, COM, or a real
database:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~AccessDesignEvidenceReaderTests
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~AccessDesignEvidenceCompositionTests
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~Access
```

These tests validate the protected local input contract, immutable base-scan
binding, hash-only projection, deterministic enriched artifacts, validated
coordinates, explicit gaps, and downstream report/combine/docs/vault/release
review/local-review preservation. They do not prove that any Windows exporter
is safe or complete, and they do not claim that Access behavior, forms,
reports, VBA, or macros were executed or runtime-reachable.

A conforming owner-controlled bundle can be composed on macOS without the
database file:

```bash
dotnet run --project src/dotnet/TraceMap.Access.Cli -- enrich-design \
  --base-scan <completed-access-scan> \
  --design-evidence <protected-owner-controlled-directory> \
  --out <new-enriched-output-directory>
python3 scripts/validate-adapter-artifacts.py <new-enriched-output-directory>
```

The base scan and protected input are immutable inputs. The output must be a
new, non-overlapping path. Protected source and identities are consumed only
in-process; the standard output remains hash-only.

Functional form/report metadata changes additionally validate lookup,
subform/subreport, report group/sort, and query-output-field candidates:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter "FullyQualifiedName~AccessUiProjectionTests|FullyQualifiedName~AccessScreenDataFlowTests|FullyQualifiedName~AccessDesignEvidence"
```

An owner may explicitly create a separately deletable hidden-local identity
projection:

```bash
dotnet run --project src/dotnet/TraceMap.Access.Cli -- identity-project \
  --base-scan <completed-access-scan> \
  --design-evidence <protected-owner-controlled-directory> \
  --out <new-hidden-local-directory>
```

This output is not a standard artifact and is not accepted by combine, vault,
public-site, or release-publication workflows. It may contain owner-local
direct identifiers, but never raw design text, inline SQL, VBA, macro bodies,
credentials, or local paths.

Source-neutral screen-to-data composition is also Mac-only and reads only the
completed enriched index:

```bash
dotnet run --project src/dotnet/TraceMap.Access.Cli -- flow \
  --index <new-enriched-output-directory>/index.sqlite \
  --out <new-flow-output-directory>
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~AccessScreenDataFlowTests
```

Verify `access-flow.md` and `access-flow.json` contain deterministic bounded
candidate paths with supporting fact/rule/tier/commit/span/extractor/coverage/
limitation provenance. Missing startup identity, item-level evidence, dynamic
targets, unresolved declarations, cycles, and limits must remain explicit
gaps. Raw names, SQL, VBA, expressions, macro bodies, connections, credentials,
local paths, and customer identities must remain absent. This report does not
prove startup selection, event firing, user navigation, runtime reachability,
execution, row access, connectivity, correctness, completeness, or approval.

Conservative copy/clone candidate composition is also Mac-only and reuses the
same completed index and flow evidence:

```bash
dotnet run --project src/dotnet/TraceMap.Access.Cli -- copy-clone \
  --index <new-enriched-output-directory>/index.sqlite \
  --out <new-copy-clone-output-directory>
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~AccessCopyCloneCandidateTests
```

Verify `access-copy-clone.md` and `access-copy-clone.json` classify only
supported action-query shapes as `Candidate` or `NeedsReview`, never infer from
names, and preserve exact safe provenance. Source/target direction, field
correspondence, parent/child sequencing, generated keys, dynamic behavior, and
flow absence remain explicit gaps. The output must omit raw SQL, names, VBA,
macro bodies, values, row counts, connection material, customer identity, and
local paths. A candidate does not prove copying, cloning, business intent,
execution, row equivalence, correctness, completeness, or safety to run.

Access extraction requires Windows with installed Microsoft Access/DAO. Run it
in an isolated local VM with networking and broad host sharing disabled. Stage
only the self-contained CLI binaries and checked-in validation scripts through
a scoped read-only share; use a guest-local Git repository and output root.

```powershell
powershell -ExecutionPolicy Bypass -File scripts/access-validation/Invoke-AccessSmoke.ps1 `
  -AccessCli <guest-local-tracemap-access.exe> `
  -TraceMapCli <guest-local-tracemap.exe> `
  -Generator <guest-local-New-SyntheticAccessFixture.ps1> `
  -SmokeRoot <guest-local-smoke-root> `
  -Phase9CheckpointPath <guest-local-sanitized-checkpoint.json>
```

The smoke creates and locally commits a disposable zero-row `.accdb`, removes
the linked source before scanning, runs sequential and concurrent scans, and
checks deterministic facts/report/log output, the unchanged original database,
startup-canary non-execution, protected-marker suppression, standard artifacts,
index export, combine, and combined reporting. Do not commit the generated
database or scan artifacts. Access evidence remains hidden, reduced static
design evidence: it does not prove row contents, query/macro/VBA execution,
runtime reachability, linked-source availability, permissions, production
state, release approval, or that a change is safe.

When `-Phase9CheckpointPath` is supplied, it must be outside the disposable
smoke root. After each gate, the smoke atomically creates an immutable,
monotonically sequenced snapshot containing only the closed Phase 9 status,
stage, failure classification, booleans, and protected-output match count. It
also updates the unnumbered latest-file pointer on a best-effort basis. Consumers
must select the valid snapshot with the highest `checkpointSequence` rather than
trusting an older unnumbered file. Checkpoints never store database hashes,
names, paths, exception text, or protected values. The harness also validates
the Access report, combined-index evidence-doc projection, the structured vault
unsupported-consumer gap, and the composed release-review Access design section
with explicit coverage gaps. Cleanup may
remove the smoke root while retaining this sanitized checkpoint. Delete the
checkpoint family only after its issue comment is confirmed posted.

The harness script, generator, and both CLI executables must also be staged
outside `-SmokeRoot`; the harness deletes that root before generation. Preflight
rejects a missing tool or a tool inside the disposable root before deletion and
records only `tool-missing` or `tool-inside-disposable-root`. Generator failures
use the closed classifications `generator-process-failed`,
`fixture-database-missing`, or `generation-canary-fired`.

Fixture generation runs in an output-suppressed child PowerShell process so an
Access/COM host failure cannot terminate the checkpoint coordinator. Private
working paths pass through the child's inherited environment rather than its
command line. After generation, the
checkpoint advances to `fixture-provenance`. Git
initialization/configuration/staging/commit,
the bounded incompatible-input fixture, baseline hashing, and boundary cleanup
each use a closed `fixture-*` failure classification before product scanning.

For an explicitly authorized representative `.accdb` or `.mdb`, use the
separate committed workflow; never substitute the synthetic harness or an
agent-authored probe:

```powershell
.\scripts\access-validation\Invoke-AccessRepresentativeSmoke.ps1 `
  -AccessCli <durable-tool-root>\tracemap-access.exe `
  -TraceMapCli <durable-tool-root>\tracemap.exe `
  -DatabasePath <authorized-local-database> `
  -ScratchRoot <restricted-disposable-root> `
  -CheckpointBasePath <durable-sanitized-checkpoint-base> `
  -InputExplicitlyAuthorized
```

`-ScratchRoot` must name a new, nonexistent, non-filesystem-root path beneath
the operator's restricted disposable parent. The harness refuses an existing
path instead of recursively deleting caller-owned contents.

The representative workflow hashes the original in memory, stream-copies it
under a generic name into a disposable no-remote Git repository, scans two
sequential and two concurrent working copies, validates standard artifacts and
the report/combine/docs/vault/release-review contracts, actively observes the
Access process for any visible surface during every scan, validates manifest
and per-fact rule/evidence/commit/extractor provenance, and persists only
allowlisted booleans, counts, labels, and gaps. It never records the input path,
name, hash, object identities, SQL, VBA, macro bodies, expressions, connections,
or exception text in its checkpoint. Raw scratch remains disposable; retain the
sanitized checkpoint family until its issue result is confirmed posted.

For ordinary single-file product use, `tracemap-access scan-file` owns the same
verified generic-copy and disposable local-commit ceremony internally; see
[`ACCESS_FILE_FIRST_SCAN.md`](ACCESS_FILE_FIRST_SCAN.md). Platform-neutral tests
must compare the deterministic internal commit and fact IDs across two synthetic
byte inputs, prove no remote, verify local-snapshot labeling and original
path/name suppression, and cover original mutation plus success, failure,
cancellation, and cleanup paths. A Windows smoke must use only the generated
zero-row synthetic fixture unless a representative input is separately
authorized.

For source builds in an isolated local Parallels Windows VM, follow
[`ACCESS_PARALLELS_SOURCE_RUNNER.md`](ACCESS_PARALLELS_SOURCE_RUNNER.md).
The host runner requires every configured VM network adapter to be disabled
and exactly two enabled host shares: read-only `access_input` and read/write
`access_output`. The guest attests an exact clean checkout with no Git remote,
pinned Git/.NET launcher hashes, reparse-free required path chains, and an
offline toolchain/package cache. Guest attestations are not independent host
proof of an uncompromised Windows runtime or complete SDK tree. The runner
supports `doctor`, `build`, `synthetic`, and metadata-producer validation. It does not accept a
representative database or change the Access extraction boundary.

For Access design-review composition changes, run the focused Access and
release-review tests and verify both single and combined indexes produce an
`Access Design Evidence` section with `available` status, upstream rule/tier/
commit/extractor/span provenance, allowlisted categorical metadata, and
structured count-only coverage gaps. Verify `--scope access-evidence` selects
the section. Protected names, SQL, hashes, connections, VBA, macro bodies,
captions, expressions, local paths, and infrastructure identities must remain
absent. These read-side composition changes do not require a new Windows probe
when Access COM, the product reader, and fixture generation are unchanged.

For Access local-review bundle changes, also run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter AccessLocalReviewBundleTests
```

Verify `access-review create` produces the Access-only release review,
`hidden-local` explorer, deterministic `access-review-manifest.json`, and
relative-link README. Repeat to two output directories and compare every file.
Verify manifest hashes, explicit count-only UI/VBA/macro gaps, protected-value
suppression, overlap rejection, non-Access rejection, guarded `--force`, a
custom `--max-findings` bound, and explicit deterministic truncation when that
bound is reached.

When the isolated Windows + Access VM is available, run the synthetic smoke
with `-ReviewBundlePath <new-durable-local-review-directory>` outside the
disposable smoke root. The harness must validate the bundle, include it in the
protected-marker scan, preserve false canaries and the original hash, and leave
the extraction boundary unchanged. A representative run additionally requires
`-InputExplicitlyAuthorized`; see
`docs/ACCESS_LOCAL_REVIEW_BUNDLE.md`.

The repository CI runs the existing .NET, TypeScript, Python, JVM, and Swift
test suites, validates one real output per adapter, and combines all five
indexes. Local environments with only Apple Command Line Tools may build and
run the Swift scanner but lack the `XCTest` module needed by `swift test`; use
a full Xcode or Swift toolchain for that package-test command and do not treat
the smoke executable as a substitute for the CI test gate.

Expected Swift behavior: scans remain deterministic static evidence over
checked-in files, emit repo and commit SHA provenance, rule IDs, evidence
tiers, extractor versions, coverage labels, public-safe repo-relative paths,
and syntax-backed declarations, call candidates, construction candidates,
direct source-local symbol relationships, HTTP/API client surfaces, UI
surfaces, and storage/data surfaces where supported. Swift storage/data
evidence remains static metadata or syntax/text evidence and must not claim
runtime persistence, query execution, stored values, schema existence,
migration success, Keychain item presence, Realm live schema, production data,
or impact. Swift relationship facts remain syntax-backed and must not claim compiler semantic coverage, build
success, package compatibility, Xcode scheme behavior, simulator/device
behavior, runtime behavior, protocol witness selection, Objective-C dispatch,
dependency vulnerability/license/freshness, or impact. Generated Swift
artifacts must not contain raw source snippets, manifest snippets, plist
values, raw URLs, hostnames, local absolute paths, raw remotes, credentials,
secrets, or private labels. Swift route-flow smoke outputs remain
coverage-relative static evidence and must not claim runtime endpoint
reachability, app execution, auth behavior, deployment, traffic, or user
actions.

### Swift Real-World API-Client Smoke

For Swift adapter changes that affect project inventory, dependency metadata,
HTTP/API client surfaces, UI surfaces, storage/data surfaces, reduced coverage,
or public Swift demo evidence, run the opt-in real-world Swift smoke:

```bash
scripts/smoke-swift-real-world.sh /tmp/tracemap-swift-real-world-cache /tmp/tracemap-swift-real-world-smoke
```

The smoke clones pinned public repositories into the cache directory, scans
them with `tracemap-swift`, verifies required artifacts, and writes sanitized
local summaries under the output directory. Generated summaries use public
repository slugs, pinned commit SHAs, artifact labels, counts, rule IDs,
coverage labels, and limitations. They must not include local absolute paths,
clone URLs, raw remotes, raw source snippets, raw SQL, credentials, config
values, hostnames, private labels, or runtime observations.

Pinned Swift real-world samples:

| Label | Repository | Pinned SHA | Why included |
| --- | --- | --- | --- |
| `icecubesapp` | `Dimillian/IceCubesApp` | `9c05a720597b3ff13de2e241bf58d3fba0863c09` | SwiftUI Mastodon client with real federated API client and UI surface evidence |
| `mastodon-ios` | `mastodon/mastodon-ios` | `95ac4a6d726ebf9fa867036dbf9d72f0a4b5f534` | Official Mastodon iOS app with real backend/API client and mobile app structure evidence |
| `kickstarter-ios` | `kickstarter/ios-oss` | `203971bdf40f3a3a5071ce0c1fbc4eb3cad5b094` | Product iOS app with real backend/API client, view model, dependency, and persistence-adjacent evidence |

Use `TRACEMAP_SWIFT_REAL_WORLD_REPOS=icecubesapp` or a comma-separated label
list for a focused smoke while developing the harness. Use
`TRACEMAP_SKIP_BUILD=1` only after `swift build --package-path src/swift` has
already succeeded for the current checkout. Use
`TRACEMAP_SWIFT_REAL_WORLD_OFFLINE=1` only when the cache already contains the
pinned commits; offline mode rejects missing commits instead of fetching from
GitHub. Unknown focused labels fail the smoke before scanning, and generated
Markdown summaries include only samples scanned in the current invocation.

Expected Swift real-world behavior: scans complete without Xcode builds,
SwiftPM dependency resolution, simulators, devices, app execution, network
calls, credentials, auth flows, or production telemetry. The smoke proves
artifact generation and static evidence extraction over messy public apps. It
does not prove runtime endpoint reachability, backend compatibility, complete
app navigation, package compatibility, production use, or impact.

For query-pattern report rendering changes, inspect generated scan reports from the affected adapters:

```bash
rg -n "Query Patterns|SQL shape|Query builder|static shape evidence|runtime execution" <scan-output>/report.md
rg -n "fields none" <scan-output>/report.md
```

`fields none` is acceptable for query-builder facts with no extracted field metadata. SQL-shape facts should render derived operation/table/column/source/hash metadata instead, and reports must not render raw SQL text, literal values, unsafe identifiers, or developer-local absolute paths.

For legacy data metadata changes in the .NET adapter, run the focused extractor
tests plus the normal .NET scanner checks:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter LegacyDataMetadataExtractorTests
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
./scripts/check-private-paths.sh
git diff --check
```

Focused validation should cover DBML, EDMX, typed DataSet/TableAdapter,
NHibernate `.hbm.xml`, config provider metadata, generated-code linkage, legacy
data model identity keys, unrelated XSD gating, malformed XML, DTD/entity
rejection, deterministic fact IDs, report redaction, and SQLite property
redaction. Any local legacy smoke
must stay ignored/local-only and use neutral labels/counts only; do not commit
raw facts, SQLite indexes, analyzer
logs, raw SQL, connection strings, config values, raw remotes, private sample
names, local absolute paths, or source snippets.

For legacy data model surface-projection or `surfaceSubtype` reporting changes,
also run focused report/query/export coverage:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter "LegacyDataModelDescriptorProjectionTests|CombinedDependencyReportTests|CombinedDependencyPathTests|CombinedRouteFlowTests|CombinedReverseQueryTests|CombinedDependencyDiffTests|VaultExportTests"
```

For combined dependency report, path-query, route-flow, reverse-query, diff, contract-diff, or snapshot-diff changes, run a combine/report/paths/route-flow/reverse/diff/contract-diff/snapshot-diff smoke over any two existing local scan outputs:
For combined change-impact changes, include the `impact` command in the same smoke.
For release-review changes, include `release-review` in the same smoke and verify `release-review.md` plus `release-review.json` are produced. For review-priority scoring changes, also run release-review with `--include-priority` and verify the Markdown Review Priority section plus JSON `reviewPriority` and `reviewPriorityRows` sidecar fields.

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- combine \
  --index <first>/index.sqlite --label first \
  --index <second>/index.sqlite --label second \
  --out <tmp>/combined.sqlite
dotnet run --project src/dotnet/TraceMap.Cli -- report --index <tmp>/combined.sqlite --out <tmp>/combined-report
dotnet run --project src/dotnet/TraceMap.Cli -- paths --index <tmp>/combined.sqlite --out <tmp>/combined-paths
dotnet run --project src/dotnet/TraceMap.Cli -- route-flow --index <tmp>/combined.sqlite --from-source first --out <tmp>/route-flow
dotnet run --project src/dotnet/TraceMap.Cli -- property-flow --index <tmp>/combined.sqlite --property fact:<combinedFactId> --out <tmp>/property-flow
dotnet run --project src/dotnet/TraceMap.Cli -- reverse --index <tmp>/combined.sqlite --surface sql-query --to endpoints --out <tmp>/combined-reverse
dotnet run --project src/dotnet/TraceMap.Cli -- diff --before <tmp>/combined.sqlite --after <tmp>/combined.sqlite --out <tmp>/combined-diff
dotnet run --project src/dotnet/TraceMap.Cli -- contract-diff --before <tmp>/combined.sqlite --after <tmp>/combined.sqlite --out <tmp>/contract-diff
dotnet run --project src/dotnet/TraceMap.Cli -- snapshot-diff --before <tmp>/combined.sqlite --after <tmp>/combined.sqlite --out <tmp>/snapshot-diff
dotnet run --project src/dotnet/TraceMap.Cli -- impact --before <tmp>/combined.sqlite --after <tmp>/combined.sqlite --out <tmp>/combined-impact
dotnet run --project src/dotnet/TraceMap.Cli -- release-review --before <tmp>/combined.sqlite --after <tmp>/combined.sqlite --out <tmp>/release-review
test -f <tmp>/combined-report/dependency-report.md
test -f <tmp>/combined-report/dependency-report.json
test -f <tmp>/combined-paths/paths-report.md
test -f <tmp>/combined-paths/paths-report.json
test -f <tmp>/route-flow/route-flow-report.md
test -f <tmp>/route-flow/route-flow-report.json
test -f <tmp>/property-flow/property-flow-report.md
test -f <tmp>/property-flow/property-flow-report.json
test -f <tmp>/combined-reverse/reverse-report.md
test -f <tmp>/combined-reverse/reverse-report.json
test -f <tmp>/combined-diff/diff-report.md
test -f <tmp>/combined-diff/diff-report.json
test -f <tmp>/contract-diff/contract-diff-report.md
test -f <tmp>/contract-diff/contract-diff-report.json
test -f <tmp>/snapshot-diff/snapshot-diff-report.md
test -f <tmp>/snapshot-diff/snapshot-diff-report.json
test -f <tmp>/combined-impact/impact-report.md
test -f <tmp>/combined-impact/impact-report.json
test -f <tmp>/release-review/release-review.md
test -f <tmp>/release-review/release-review.json
```

For route-flow SQL-context composition changes, assemble a temporary repository
from the checked-in public demo endpoint and SQL operator-runbook fixtures. This
keeps the endpoint/data surface and the cataloged SQL context under one source
label without adding a purpose-built fixture:

```bash
mkdir -p <tmp>/sql-route-repo
cp samples/public-demo/after/OrdersController.cs \
  samples/public-demo/after/PublicDemoAfter.csproj \
  samples/sql-operator-runbook/setup.sql \
  <tmp>/sql-route-repo/
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo <tmp>/sql-route-repo --out <tmp>/sql-route-scan
dotnet run --project src/dotnet/TraceMap.Cli -- combine \
  --index <tmp>/sql-route-scan/index.sqlite --label public-demo \
  --out <tmp>/sql-route-combined.sqlite
dotnet run --project src/dotnet/TraceMap.Cli -- route-flow \
  --index <tmp>/sql-route-combined.sqlite \
  --route "GET /api/public/orders/{orderId}" --to-surface sql-query \
  --out <tmp>/sql-route-flow
rg -n 'sql-context|database.sql.context.declaration.v1|contextOrder|permissionPrerequisites|stopConditions|upstreamExtractorVersions' \
  <tmp>/sql-route-flow/route-flow-report.json
! rg -i 'private-host-leak-sentinel|private-password-leak-sentinel|raw-scheduled-command-leak-sentinel|safe to run' \
  <tmp>/sql-route-flow/route-flow-report.md \
  <tmp>/sql-route-flow/route-flow-report.json
```

The SQL-context groups must remain additive and ordered between query and data
surface context. They preserve cataloged rule/tier/coverage/span/commit/
extractor/supporting-fact provenance, categorical context transitions,
permission prerequisite statuses, and stop-condition codes. They do not prove
SQL execution, runtime reachability, database state, permission effectiveness,
release approval, or execution safety.

For release-review SQL runway composition changes, scan the checked-in operator
runbook sample and use its index as the selected after snapshot. Verify the
separate `SQL Runway Evidence` section is `available`, preserves rule/tier/
coverage/span/commit/extractor/supporting-fact provenance, and does not expose
the planted host, password, or scheduled-command sentinels:

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/sql-operator-runbook --out <tmp>/sql-after
dotnet run --project src/dotnet/TraceMap.Cli -- release-review --before <tmp>/sql-after/index.sqlite --after <tmp>/sql-after/index.sqlite --out <tmp>/sql-release-review
rg -n "SQL Runway Evidence|Status: `available`|database.sql.secret-bearing-step.v1" <tmp>/sql-release-review/release-review.md
! rg -i "private-host-leak-sentinel|private-password-leak-sentinel|raw-scheduled-command-leak-sentinel|safe to run" <tmp>/sql-release-review/release-review.md <tmp>/sql-release-review/release-review.json
```

For docs-export changes, run the focused tests plus the normal .NET and safety
gates:

```bash
dotnet test src/dotnet/TraceMap.sln --filter EvidenceDocs
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
./scripts/check-private-paths.sh
git diff --check
```

When validating against a local combined index, generate docs into ignored
temporary storage only:

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- docs-export --index <tmp>/combined.sqlite --out <tmp>/evidence-docs
test -f <tmp>/evidence-docs/manifest.json
test -f <tmp>/evidence-docs/chunks.jsonl
test -f <tmp>/evidence-docs/README.md
```

Docs-export output must preserve rule IDs, evidence tiers, source labels,
commit SHAs, coverage labels, supporting IDs, gaps, and limitations. It must
not contain raw SQL, raw config values, connection strings, raw URLs, endpoint
addresses, local absolute paths, raw remotes, source snippets, credentials,
private sample names, production data, prompt text, embeddings, vector database
configuration, or natural-language answer templates. Demo/public output
requires reviewed claim metadata plus `--date YYYY-MM`; hidden output without a
date uses `local-only`.

For property-flow changes, run the focused .NET and TypeScript tests plus the
normal report safety gates:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter PropertyFlowTests
npm run check --prefix src/typescript
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
./scripts/check-private-paths.sh
git diff --check
```

For semantic ASP.NET Core MVC/Razor Pages model-binding producer changes, also
run the signed-metadata, reducer-isolation, and reporter-isolation regressions:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter "FullyQualifiedName~RazorSemanticModelBindingTests|FullyQualifiedName~Reduce_excludes_semantic_razor_binding|FullyQualifiedName~Property_flow_ignores_semantic_razor_targets"
```

The positive fixture uses the locked `net10.0` ASP.NET Core shared-framework
metadata. Confirm admission records the exact framework metadata type, assembly
name, and Microsoft public-key token; framework version is fixture provenance,
not a product trust key. Source-declared lookalikes must produce no Tier1 target.
The resulting semantic facts remain available in NDJSON/SQLite but must not
change generic reducer or legacy name-based property-flow output until the
exact-identity composition slice lands.

For direct property-mapping producer changes, also run the producer, collision,
direction, bounds, and isolation regressions:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter "FullyQualifiedName~PropertyMappingTests|FullyQualifiedName~Reduce_excludes_semantic_property_mapping|FullyQualifiedName~Property_flow_ignores_direct_property_mapping"
```

Expected behavior: supported shapes emit `PropertyMappingDeclared` Tier1 facts
with canonical source/target property identities, containing-type and method
identities, closed mapping shape, direction, span, coverage label, and fixed
limitations; transforming, dynamic, ambiguous, conversion-requiring, indexer,
and compound-assignment counterparts fail closed as rule-backed
`AnalysisGap` rows with closed PascalCase gap kinds and `shapeState` values,
never storing expression text; per-method/per-document bounds fold suppressed
emissions into one aggregated `PropertyMappingTruncated` gap whose
`shapeState=truncation` row remains inside the 100-gap document bound; record
`with` initializers and getter-only, inaccessible, or otherwise invalid target
writes fail closed rather than producing Tier1 evidence; same-name
cross-assembly properties keep distinct canonical identities through extern
aliases; partial/non-compiling projects keep healthy-file evidence byte-stable
while the manifest remains truthfully reduced. Mapping facts and gaps stay
available in NDJSON/SQLite but must not change generic reducer or legacy
name-based property-flow output until exact-ID composition lands in PR 3.

Expected behavior: Angular template fixtures emit `UiTemplateBinding`,
`UiFormControlBinding`, `UiEventBinding`, `UiTemplateVariable`, and
`UiBindingGap` facts with rule IDs and safe metadata only; Razor fixtures emit
`RazorBinding`, `RazorFormTarget`, and `RazorBindingGap` facts; property-flow
reports reject single-language indexes, keep input SQLite files read-only, emit
route-flow/schema gaps where needed, and write deterministic Markdown/JSON
without source snippets, raw SQL, raw URLs, connection strings, secrets, remotes,
or local absolute paths. If `--observed-evidence <path>` is used, the observed
rows remain demo metadata only, reject unsafe keys/values, and do not change
static lineage classifications.

For value-origin flow changes, also inspect the source `parameter_forward_edges` table from a semantic .NET sample or focused fixture:

```bash
sqlite3 <out>/index.sqlite "select source_method_symbol, source_parameter_symbol, target_method_symbol, target_parameter_name, rule_id from parameter_forward_edges order by source_method_symbol, target_method_symbol;"
```

Expected behavior: direct parameter forwarding is present, same-method aliases are bounded to 3 hops, and ambiguous constructor/member origins are omitted or represented as gaps by future reporting slices rather than being promoted to forwarding edges.

For callback/lambda/async boundary changes, inspect semantic .NET fixtures for `CallbackBoundary` and `AsyncBoundary` facts under `csharp.semantic.flowboundary.v1`. Expected behavior: direct calls inside callback bodies may still emit normal `ArgumentPassed` rows, captured outer parameters/locals are labeled review-tier boundary evidence, expression-tree lambdas use expression-tree metadata instead of delegate-callback metadata, and event subscriptions, delegate arguments on invocations/object creation, `await`, `await foreach`, `await using`, task scheduling/continuation calls, thread-pool queueing calls, and iterator `yield` are boundaries rather than proof of runtime invocation, ordering, async disposal, async-stream enumeration, or task completion.

For TypeScript/JVM/Python value-origin adapter alignment, inspect adapter fixtures for shared `ArgumentPassed` role properties:

- TypeScript semantic facts should include `argumentSymbolId`, `argumentSymbolLanguage`, `argumentSymbolDisplayName`, `parameterSymbolId`, `parameterSymbolLanguage`, and `parameterSymbolDisplayName` when the compiler resolves both sides.
- Java semantic facts should include parameter role properties for resolved calls and argument role properties only when javac resolves the argument expression to a symbol.
- Python AST facts should mark unresolved callee parameters with `parameterIdentityStatus=unresolvedOrdinalPlaceholder` while still emitting shared role metadata for syntax-visible arguments, local aliases, and `self.field = parameter` aliases.

For changes to `combine`, `report`, `paths`, `reverse`, endpoint extraction, call edges, SQL/query extraction, or dependency-surface projection, run the public combined-path smoke:

```bash
./scripts/smoke-combined-paths.sh
```

The smoke is sample-only and does not clone repositories or read external application paths. It scans `samples/endpoint-client-angular` and `samples/endpoint-server-aspnet`, combines them as `sample-client` and `sample-server`, runs `report`, runs default and targeted `paths` queries, runs a reverse SQL-surface query, and verifies:

- required scan, combined, report, and paths artifacts exist
- the combined report has exactly `sample-client` and `sample-server`
- the sample endpoint `/api/admin/runner/get-by-id/{}` has endpoint alignment evidence; duplicate syntax/semantic server route facts may classify this as review-tier `AmbiguousMatch`
- a targeted path reaches a `sql-query` terminal from the client through an endpoint match, server call edge, source-local symbol reconciliation edge, and surface evidence edge
- `DatabaseColumnMapping` facts, when present, are selectable as `sql-persistence` terminal surfaces rather than `sql-query` terminal surfaces
- path edges and gaps carry rule IDs and evidence tiers
- a reverse SQL-surface query finds endpoint roots and path evidence with rule IDs and evidence tiers
- a bogus endpoint selector returns a valid zero-path report with a rule-backed gap
- repeated targeted `paths` JSON output is byte-stable
- generated Markdown does not render the synthetic SQL sentinel or developer-local absolute paths

The smoke writes generated manifests, logs, SQLite files, and reports under a caller-provided directory or `mktemp -d`. Generated manifests/logs may contain absolute paths to the checked-in samples or temporary output roots; they must not be committed.

For portfolio report changes, run the .NET solution build and test suite plus `./scripts/check-private-paths.sh` and `git diff --check`. The focused portfolio tests cover direct inputs, manifest inputs, combined-source expansion, before/after manifest source comparison, projected surface/edge comparison, deterministic output, read-only input handling, and public-output redaction. Run the public combined-path smoke only when the portfolio change also modifies language adapters, combine/report behavior, endpoint extraction, dependency-surface projection, paths, reverse, diff, impact, or release-review code shared outside `tracemap portfolio`.

## Legacy Baseline Regression Artifacts

When changing `tracemap baseline` creation, validation, or comparison behavior,
run the .NET build/test suite plus the baseline smoke over the checked-in
synthetic scan fixture:

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- baseline create \
  --scan-output samples/synthetic-legacy-scan \
  --label synthetic-alpha \
  --purpose original-parser-snapshot \
  --out .tmp/legacy-baselines/synthetic-alpha__original-parser-snapshot__2026-06 \
  --created-at 2026-06 \
  --dry-run

dotnet run --project src/dotnet/TraceMap.Cli -- baseline create \
  --scan-output samples/synthetic-legacy-scan \
  --label synthetic-alpha \
  --purpose original-parser-snapshot \
  --out .tmp/legacy-baselines/synthetic-alpha__original-parser-snapshot__2026-06 \
  --created-at 2026-06

dotnet run --project src/dotnet/TraceMap.Cli -- baseline create \
  --scan-output samples/synthetic-legacy-scan \
  --label synthetic-alpha \
  --purpose candidate \
  --out .tmp/legacy-baselines/synthetic-alpha__candidate__2026-07 \
  --created-at 2026-07

dotnet run --project src/dotnet/TraceMap.Cli -- baseline compare \
  --baseline .tmp/legacy-baselines/synthetic-alpha__original-parser-snapshot__2026-06/baseline-manifest.json \
  --candidate .tmp/legacy-baselines/synthetic-alpha__candidate__2026-07/baseline-manifest.json \
  --out .tmp/legacy-baselines/comparisons/synthetic-alpha \
  --generated-at 2026-07

dotnet run --project src/dotnet/TraceMap.Cli -- baseline validate \
  --manifest .tmp/legacy-baselines/synthetic-alpha__original-parser-snapshot__2026-06/baseline-manifest.json

git check-ignore .tmp/legacy-baselines/example
./scripts/check-private-paths.sh
git diff --check
```

Baseline manifests and comparisons are redacted summaries. Do not commit raw
scan outputs, facts, SQLite files, analyzer logs, source snippets, SQL text,
config values, remotes, endpoint addresses, connection strings, secrets, local
absolute paths, or private sample identities. Local-only outputs must remain
under ignored `.tmp/legacy-baselines/`. Public-safe promotion requires
`tracemap baseline validate`, the redaction validator, and the private-path
guard over the promoted files.

## Legacy WCF/SVC Metadata Smoke

When changing legacy WCF extraction, service-reference metadata parsing, or WCF operation normalization, run the .NET build/test suite plus the validation summary unit tests:

```bash
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
python3 -m unittest scripts.tests.test_legacy_codebase_validation
./scripts/check-private-paths.sh
git diff --check
```

If the ignored local WCF/SVC smoke manifest exists, also run:

```bash
python3 scripts/legacy_codebase_validation.py \
  .tmp/legacy-codebase-validation/wcf-svc-smoke.local.json \
  .tmp/legacy-codebase-validation/wcf-svc-smoke-out
```

The summary must stay label-only. Do not commit local sample paths, raw scan outputs, raw WSDL/DISCO/XSD contents, endpoint addresses, SOAP actions, namespace URIs, config values, secrets, or generated smoke outputs. WCF metadata facts are static checked-in design-time evidence; they do not prove runtime reachability, deployment, service version compatibility, authorization, binding compatibility, or branch feasibility.

The checked-in Web Forms packet regression also covers the C# composition
shape `inline AJAX -> ASHX handler -> local helper -> generated WCF client
operation`. It must end at `wcf-operation` and must not infer remote service or
database behavior.

## Legacy WebForms Event Flow Smoke

When changing WebForms markup, code-behind, designer, handler-resolution, or event-flow extraction, run:

```bash
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
python3 -m unittest scripts.tests.test_legacy_codebase_validation
./scripts/check-private-paths.sh
git diff --check
```

Checked-in fixtures should cover explicit markup event bindings, Tier3 bounded static `OnX` event-like candidates, client-side/dynamic attribute gaps, bounded named control subscriptions, lambda/dynamic and unknown-receiver gaps, missing or stale designer files, exact semantic or linked structural code-behind resolution, proven and unproven cross-file partial handlers, overload/ambiguity gaps, explicit `AutoEventWireup="true"` for `Page_Load`/`Page_Init`, false or unknown auto-wireup gaps, master/content declarations, markup and ancestor-`web.config` user-control registrations, conflicting inherited registration gaps, registered and nested user controls, validator/data-source/command metadata, same-named surfaces in separate folders, surface-qualified combined-path resolution, extractor-to-NDJSON-to-SQLite identity/direction persistence, missing composition targets, direct WCF/SQL reachability, reduced coverage, no-backend-evidence cases, sanitized legacy workspace failure categories, static logic signals, UI-boilerplate signals, deterministic duplicate bindings, and privacy redaction.

Useful inspection queries:

For `legacy-webforms/0.7.0`, `WebFormsBoundedCoverageTests` additionally covers
case-insensitive markup type names with strict namespace/project identity and
case-collision ambiguity, positive versus negative postback candidates, unchanged
negative-only script attribution, shadowing/compound/comparison gaps, and separate
OnClient/non-identifier event-value gaps. These fixtures intentionally target
non-compiling Framework 4.5 projects; gap reductions do not establish runtime
binding or branch execution.

```bash
sqlite3 <out>/index.sqlite "select fact_type, count(*) from facts where fact_type like 'WebForms%' group by fact_type order by fact_type;"
sqlite3 <out>/index.sqlite "select fact_type, rule_id, evidence_tier, file_path, start_line, properties_json from facts where fact_type like 'WebForms%' order by fact_type, file_path, start_line;"
grep -E "WebForms Events|WebForms Event Flow|WebForms Static Logic Signals" <out>/report.md
```

WebForms smoke summaries must remain hidden public-claim level until reviewed. Do not commit local sample paths, raw remotes, raw markup/code snippets, raw SQL, config values, endpoint URLs, secrets, or generated private outputs. WebForms event-flow evidence is static and does not prove runtime page lifecycle execution, event firing, event bubbling, service reachability, SQL execution, branch feasibility, deployment, or production usage.

For WebForms graph or packet hardening, also run the adversarial fixture matrix:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~LegacyWebFormsAdversarialFixtureTests
```

The matrix must keep non-SDK/partial builds useful but reduced, preserve
same-named cross-project surface/control/handler identities, retain explicit
event-source to handler direction through NDJSON/SQLite and packet composition,
and prove full-snapshot rename/delete/exclude/failure transitions do not retain
stale WebForms evidence. It does not authorize an in-place incremental updater.

For the bounded local modernization packet, run the scan first and then:

See the complete operator workflow, PowerShell and Bash examples, output
interpretation, deterministic comparison, fail-closed errors, and privacy
requirements in
[`WEBFORMS_MODERNIZATION_PACKET.md`](WEBFORMS_MODERNIZATION_PACKET.md).

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- webforms-modernization \
  --index <scan-output>/index.sqlite \
  --out <new-local-output-directory>
```

Verify both `webforms-modernization.json` and `webforms-modernization.md`, repeat
to a second new directory, and compare bytes. The input index must remain
unchanged. Inspect `coverage`, `gaps`, and `truncated` before using the packet;
`NoBackendEvidence` is coverage-relative and never proves absence. Do not
publish local-only packet output or treat structural candidates as named
business capabilities, migration estimates, parity, target architecture, or
release approval.

For projectless VB Web Forms correlation changes, also run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter ProjectlessVisualBasicWebFormsDiagnosticsTests
```

The public fixture intentionally contains no `.vbproj` or solution. Confirm
direct calls are retained by exact handler identity and containing span, the
UI-only handler remains call-free, and terminal-free gaps distinguish observed
downstream edges, bounded traversal truncation, and no retained backend edge.

When changing Web Forms batch/data-movement extraction or packet composition,
run the focused `LegacyBatchDataMovementExtractorTests` and
`WebFormsModernizationPacketTests`. Confirm scheduled entry points, Windows
service and console-job declarations, file movement, queue/message evidence,
stored-procedure loops, bulk-copy, ETL packages, missing configuration, reduced
builds, and ambiguous owners remain deterministic. Verify raw schedules, paths,
destinations, SQL, config values, and source values are absent from both packet
formats, and confirm every retained row preserves rule, tier, commit, span,
extractor version, supporting IDs, coverage, gaps, and limitations.

## Legacy WinForms Event Navigation Smoke

When changing WinForms form/control inventory, designer parsing, event binding,
handler resolution, navigation, callback, resource metadata, or handler-flow
projection, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter LegacyWinFormsExtractorTests
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
python3 -m unittest scripts.tests.test_legacy_codebase_validation
./scripts/check-private-paths.sh
git diff --check
```

Useful inspection queries:

```bash
sqlite3 <out>/index.sqlite "select fact_type, count(*) from facts where fact_type like 'WinForms%' group by fact_type order by fact_type;"
sqlite3 <out>/index.sqlite "select fact_type, rule_id, evidence_tier, file_path, start_line, properties_json from facts where fact_type like 'WinForms%' order by fact_type, file_path, start_line;"
grep -E "WinForms Static Evidence|WinForms Events|WinForms Navigation And Callbacks|WinForms Handler Flow" <out>/report.md
```

WinForms smoke summaries must remain hidden public-claim level until reviewed.
Use checked-in or temporary synthetic fixtures only. Do not commit local sample
paths, private sample names, raw remotes, raw source snippets, raw SQL, config
values, resource values, endpoint URLs, hostnames, secrets, or generated private
outputs. WinForms evidence is static and does not prove runtime event firing,
form visibility, user reachability, branch feasibility, auth/role outcome,
scheduling, service reachability, SQL execution, database existence, deployment,
or production usage.

## Legacy ASP.NET Route And Navigation Smoke

When changing classic ASP.NET route, config, handler, PageMethod, sitemap, or
navigation extraction, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter LegacyAspNetExtractorTests
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
./scripts/check-private-paths.sh
git diff --check
```

Focused fixtures should cover `.aspx`, `.ascx`, `.master`, `.ashx`,
`Global.asax`, code-behind partial classes, designer files, checked-in
`web.config` structures, `MapPageRoute`, simple static route registration,
dynamic route gaps, config handlers/modules/pages/controls/urlMappings,
PageMethods, ScriptMethods, ScriptService classes, static markup navigation,
sitemap nodes, C# `Response.Redirect`/`Server.Transfer`, ambiguous or unsafe
targets, malformed files, reduced semantic coverage, deterministic output, and
redaction.

Useful inspection queries:

```bash
sqlite3 <out>/index.sqlite "select fact_type, count(*) from facts where fact_type like 'AspNet%' group by fact_type order by fact_type;"
sqlite3 <out>/index.sqlite "select fact_type, rule_id, evidence_tier, file_path, start_line, properties_json from facts where fact_type like 'AspNet%' or rule_id like 'legacy.aspnet.%' order by fact_type, file_path, start_line;"
grep -E "Legacy ASP.NET Static Surface Evidence|Legacy ASP.NET Surface Limitations|route candidate|navigation reference candidate" <out>/report.md
```

No pinned public route/navigation smoke baseline exists yet beyond checked-in
synthetic unit fixtures. Any local legacy ASP.NET smoke output must stay
ignored/local-only, and any future catalog entry must use neutral labels,
rule IDs, tiers, states, sanitized command templates, and reviewed public or
synthetic identity metadata only. Do not commit raw scan outputs, local sample
paths, raw remotes, raw routes, raw endpoint URLs, hostnames, config values,
query strings, fragments, source snippets, credentials, secrets, or generated
private outputs. ASP.NET route/navigation evidence is static and does not prove
runtime route matching, IIS deployment, URL rewriting, authorization, browser
behavior, JavaScript execution, request handling, page rendering, user
reachability, or runtime impact.

## Legacy Remoting Smoke

When changing .NET Remoting API, `MarshalByRefObject`, channel, registration, activation, config, or Remoting report extraction, run:

```bash
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/dotnet-remoting-sample --out <tmp>/dotnet-remoting-scan
./scripts/check-private-paths.sh
git diff --check
```

The synthetic sample scan should produce the standard scan artifacts plus `Remoting*` facts in `facts.ndjson`, `index.sqlite`, and `report.md`. Inspect with:

```bash
sqlite3 <tmp>/dotnet-remoting-scan/index.sqlite "select fact_type, count(*) from facts where fact_type like 'Remoting%' group by fact_type order by fact_type;"
grep -E "Legacy Remoting Static Evidence|Legacy Remoting Limitations" <tmp>/dotnet-remoting-scan/report.md
```

No pinned public Remoting smoke baseline exists yet. Public-repository Remoting baselines require a separate reviewed baseline task or spec. Remoting evidence is static only and must not claim host activation, runtime reachability, endpoint availability, deployment, exploitability, security posture, or production usage. Generated scan artifacts are local-only and must not be committed.

## Legacy Static Flow Reporting Smoke

When changing `tracemap paths --include-legacy-roots`, legacy flow classification, WCF operation terminal handling, legacy data metadata terminal handling, path output redaction, or related path selectors, run:

```bash
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln --filter LegacyFlowCompositionTests
dotnet test src/dotnet/TraceMap.sln
./scripts/check-private-paths.sh
git diff --check
```

Focused fixtures should cover WebForms event roots, WebForms lifecycle roots, direct handler-to-service paths, WCF service-reference paths with `wcf-operation` terminals, SQL/query terminals, legacy data metadata terminals when available, reduced coverage, missing extractor availability, selector no-match and classification-filter gaps, truncation, deterministic JSON, and privacy suppression.

Legacy static flow reports use `legacy-flow.v1` schema metadata and must phrase results as static evidence or possible static paths. They must not claim runtime execution, guaranteed backend reachability, SQL execution, database existence, production dependency, or impact. Generated Markdown and JSON must omit or hash local absolute paths, raw remotes, private labels, raw SQL, WSDL/SOAP/endpoint URLs, connection strings, config values, source snippets, and secret-looking values.

## Legacy Data Metadata Smoke

When changing DBML, EDMX, typed DataSet/TableAdapter, legacy data config, generated data-code linkage, XML parser safety, or safe identifier redaction, run:

```bash
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln
./scripts/check-private-paths.sh
git diff --check
```

When changing the EF6 EDMX symbol composition (`legacy.data.edmx.symbol-composition.v1`), also run the focused suites:

```bash
dotnet test src/dotnet/TraceMap.sln --filter "FullyQualifiedName~LegacyDataEdmxSymbolCompositionTests|FullyQualifiedName~LegacyDataMetadataExtractorTests|FullyQualifiedName~LegacyDataModelRuleCatalogTests|FullyQualifiedName~CSharpSemanticExtractorTests|FullyQualifiedName~ReverseImpactTraversalTests"
```

Checked-in fixtures should cover DBML entities/tables/columns/associations/routines, EDMX CSDL/SSDL/MSL mappings and unsupported shapes, typed DataSet XSD gating, TableAdapter command hashing, normalized model identity keys, config provider/connection metadata, generated-code links, unsupported old ORM descriptor gaps, malformed XML, DTD/entity rejection, deterministic output, and privacy suppression in facts, reports, logs, and SQLite. EF6 composition fixtures additionally cover the F1-F18 matrix: namespace-parity and attribute-bridged composition, decoy type names, SSDL storage-type identity joins, same simple names across namespaces, identical assembly name/version across compilation scopes, scope decoys in sibling directories and prefix siblings, per-EDMX compiler availability in multi-project scans, ambiguous and unsupported fail-closed gaps, persistence round-trip through `symbol_relationships` and `combined_dependency_edges`, and reverse-impact traversal with hop provenance and mid-traversal member expansion.

Useful inspection queries:

```bash
sqlite3 <out>/index.sqlite "select fact_type, count(*) from facts where fact_type like 'LegacyData%' group by fact_type order by fact_type;"
sqlite3 <out>/index.sqlite "select fact_type, rule_id, evidence_tier, file_path, start_line, properties_json from facts where fact_type like 'LegacyData%' or rule_id like 'legacy.data.%' order by fact_type, file_path, start_line;"
grep -E "Legacy Data Metadata|Legacy Data Metadata Limitations" <out>/report.md
```

Legacy data metadata smoke summaries remain hidden public-claim level until reviewed. Do not commit local sample paths, raw remotes, raw DBML/EDMX/XSD/XML snippets, raw SQL, connection strings, config values, provider secrets, URLs, local absolute paths, or generated private outputs. Legacy data metadata evidence is static design-time evidence and does not prove runtime data access, SQL execution, database existence, provider compatibility, transform selection, generated-code freshness, branch feasibility, deployment, or production usage.

## Public OSS Smoke

Use `scripts/smoke-open-source-repos.sh` to clone pinned public repositories into a cache directory and scan them into a separate output directory:

```bash
scripts/smoke-open-source-repos.sh /tmp/tracemap-oss-cache /tmp/tracemap-oss-smoke
```

The script uses exact commit SHAs so results are comparable over time.

| Label | Language | URL | Commit SHA | Expected coverage |
| --- | --- | --- | --- | --- |
| `ProjectExtensions.Azure.ServiceBus` | C# | `https://github.com/ProjectExtensions/ProjectExtensions.Azure.ServiceBus.git` | `2a8e72c8f5680edf2096b05ac08c39d47a95cef8` | usually `Level1SemanticAnalysisReduced` |
| `fluentjdf` | C# | `https://github.com/joefeser/fluentjdf.git` | `9490e699a89bb21f4aabf198173fc6382f84a53f` | usually `Level1SemanticAnalysisReduced` |
| `community-visual-basic` | VB.NET | `https://github.com/CommunityVB/Community.VisualBasic.git` | `20d2a51dfc9f342848ad134952ceaa8d79302559` | `Level1SemanticAnalysisReduced`; see the VB.NET adapter section |
| `scip-typescript` | TypeScript | `https://github.com/sourcegraph/scip-typescript.git` | `891eb4293709a6a587bf4468dfa1b45a85182fd9` | usually `Level1SemanticAnalysisReduced` |
| `axios-npm-lock` | JavaScript/TypeScript | `https://github.com/axios/axios.git` | `84a9f3b9a4f3244b8c8e818f557d64c7b964fb25` | usually `Level1SemanticAnalysisReduced`; committed npm `package-lock.json` v3 evidence |
| `scip-java` | JVM | `https://github.com/sourcegraph/scip-java.git` | `825463cb15d540d45c680593aad1f634330435cf` | usually `Level1SemanticAnalysisReduced` |
| `spring-petclinic` | JVM | `https://github.com/spring-projects/spring-petclinic.git` | `a2c2ef994340d3970eb6db51247456a51bb161f8` | usually `Level1SemanticAnalysisReduced` |
| `okio` | JVM/Kotlin | `https://github.com/square/okio.git` | `cad7ff1057307142149b1a28dfcb49117e89b0d3` | usually reduced or syntax fallback for Kotlin-heavy areas |
| `full-stack-fastapi-template` | Python | `https://github.com/fastapi/full-stack-fastapi-template.git` | `1c1175eb5045e6e8fca3bcbc4134630f3ae640ba` | `Level1SemanticAnalysisReduced` |
| `microblog` | Python | `https://github.com/miguelgrinberg/microblog.git` | `a975ef64864354867c88e0ed3a17ba7d17dca752` | `Level1SemanticAnalysisReduced` |
| `sqlalchemy` | Python | `https://github.com/sqlalchemy/sqlalchemy.git` | `bfe559a7e4d69e5699c390ac9cafd2a5a2d38078` | `Level1SemanticAnalysisReduced` |

Reduced coverage is acceptable for OSS smoke when project/dependency/classpath gaps are recorded as `AnalysisGap` facts. A successful smoke means the scan completes, artifacts exist, the manifest is honest about coverage, and important relationship tables can be queried.

`axios-npm-lock` is a modest MIT-licensed, widely used JavaScript HTTP client.
The pinned revision contains both `package.json` and a committed npm lockfile v3
with direct and transitive package entries. It is a metadata-only fixture: the
smoke neither runs package-manager commands inside the checkout nor fetches,
executes, or verifies package content.

## JVM Smoke Expectations

The JVM modern sample is the minimum high-signal fixture. It should produce:

- `Level1SemanticAnalysis`
- `buildStatus = "Succeeded"`
- exactly one Java route binding: `GET /api/orders/{id}` mapped to `com.example.orders.OrderController.getOrder`
- semantic call edges from `OrderController.getOrder` to `OrderResponse.setStatus` and `OrderService.calculateTotal`
- object creation rows for `OrderService`, `OrderResponse`, and `OrderRepository`
- argument-flow rows from controller/service calls into callee parameters
- SQL facts for the JDBC `prepareStatement` literal and `schema.sql`
- config key facts for `application.properties`
- a reducer `DefiniteImpact` finding for `OrderResponse.status`

Example query set:

```bash
sqlite3 <out>/index.sqlite "select fact_type, count(*) from facts group by fact_type order by fact_type;"
sqlite3 <out>/index.sqlite "select count(*) from call_edges;"
sqlite3 <out>/index.sqlite "select count(*) from object_creations;"
sqlite3 <out>/index.sqlite "select count(*) from argument_flows;"
sqlite3 <out>/index.sqlite "select target_symbol, properties_json from facts where fact_type='HttpRouteBinding';"
```

## VB.NET Adapter

PR #801 promotion-repair examples additionally exercise compiled With and
conditional members, parenthesis-free generic/default-property expressions,
negative late-bound expressions, linked-document rollback, and explicit project
scope typos. Run `PromotionReview` and `VisualBasicDocumentRollback` filters in
addition to the adapter suites below. `ManagedMetadataExtractorTests` contains
isolated CLI scans of cyclic TypeSpec, TypeRef and NestedClass metadata; these
must finish with partial-gap artifacts rather than crash the test process.
`WebFormsWizardBuildTests` launches the checked-in public `PipeHolder` fixture
to verify environment controls and independently bounded inherited-pipe drain.
The local-distribution matrix runs that suite and real directory-junction
preflight/relocation checks on Windows. A Unix pass is not Windows acceptance.

The wizard returns `WEBFORMS_WIZARD_BUILD_OUTPUT_UNTERMINATED` when a process
exits without closing its inherited output pipes. It disposes its readers and
does not accept a partial output hash as build success. Portable process-tree
cleanup remains best effort: already-orphaned grandchildren cannot reliably be
discovered after the parent exits; no containment guarantee is made. Builds
still require explicit consent and never launch a customer website.

Web Forms client brace detection recognizes common regex-literal expression
positions, division, quoted/template strings and JavaScript/HTML comments. It
is a bounded textual heuristic, not a complete JavaScript parser; regex literals
after ambiguous statement contexts and template interpolation are not fully
parsed. Unterminated recognized literals do not produce a guessed closing brace.
Inline expression escaping follows the page's explicit Language directive,
falling back to the linked source extension only if no language is declared.
Packet path evidence lacking a paired scan/commit identity is omitted with a
provenance gap instead of borrowing the primary snapshot commit.

The VB.NET adapter follows the same matrix: local modern/legacy/Web Forms
fixtures, a reducer-compatible shared index, the pinned OSS smoke, and the
private-path guard. Adapter scope, extractor identities, fact families,
fallback behavior, supported project types, and limitations are documented in
[`VBNET_ADAPTER.md`](VBNET_ADAPTER.md); the fixture corpus and the pinned
smoke repository are documented in
[`VBNET_FIXTURES.md`](VBNET_FIXTURES.md).

Required local validation for VB.NET adapter changes:

```bash
dotnet build src/dotnet/TraceMap.sln
dotnet test src/dotnet/TraceMap.sln

# Focused VB.NET suites: extraction facts, foundation inventory/loading, the
# synthetic validation matrix, event/Web Forms composition, and fixture syntax checks.
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter 'FullyQualifiedName~VisualBasic|FullyQualifiedName~VbNetFixture'

# Initial compiler-backed ADO.NET command/adapter/Fill/Execute evidence.
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~VisualBasicDataBoundaryTests

# Compiler-backed HTTP/config/file evidence, explicit service gaps, privacy,
# determinism, and packet/docs/query-recipe/WITS handoff consumption.
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~VisualBasicExternalBoundaryTests

# VB scan -> Web Forms packet -> batch inspection -> private/anonymous source
# review, plus language-aware source navigation and privacy assertions.
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter 'FullyQualifiedName~VisualBasicWebFormsCompositionTests|FullyQualifiedName~WebFormsCodePathReviewTests'

# Modern (semantic success), legacy (fallback/reduced), and Web Forms
# (inventory + reduced) CLI fixture scans.
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/vb-modern-sample --out <tmp>/vb-modern
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/vb-legacy-sample --out <tmp>/vb-legacy
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/vb-webforms-sample --out <tmp>/vb-webforms

# Shared artifact conformance (also enforces rule registration) for each scan.
python3 scripts/validate-adapter-artifacts.py <tmp>/vb-modern
python3 scripts/validate-adapter-artifacts.py <tmp>/vb-legacy
python3 scripts/validate-adapter-artifacts.py <tmp>/vb-webforms

# Determinism: two consecutive modern-fixture scans are byte-identical.
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/vb-modern-sample --out <tmp>/vb-modern-repeat
cmp <tmp>/vb-modern/facts.ndjson <tmp>/vb-modern-repeat/facts.ndjson

# Useful inspection queries.
sqlite3 <tmp>/vb-modern/index.sqlite "select fact_type, count(*) from facts where rule_id like 'vb.%' group by fact_type order by fact_type;"
sqlite3 <tmp>/vb-modern/index.sqlite "select count(*) from symbols where language = 'visualbasic';"
sqlite3 <tmp>/vb-modern/index.sqlite "select count(*) from call_edges where rule_id like 'vb.semantic.%';"
sqlite3 <tmp>/vb-modern/index.sqlite "select count(*) from call_edges where rule_id like 'vb.syntax.%';"

./scripts/check-private-paths.sh
git diff --check
```

Expected fixture postures:

- `vb-modern-sample`: `Level1SemanticAnalysis` / `Succeeded`, compiler-resolved
  Tier1 families, no file-wide fallback duplicates, and no
  `vb.semantic.workspace.v1` gaps. Individual unresolved call sites may retain
  bounded Tier3 facts under `vb.syntax.invocation.v1`,
  `vb.syntax.callgraph.v1`, or `vb.syntax.objectcreation.v1`.
- `vb-legacy-sample`: `Level1SemanticAnalysisReduced` / `FailedOrPartial`,
  partial Tier1 evidence over the readable files, no file-wide fallback
  duplicates, bounded Tier3 evidence for individual unresolved call sites,
  and category-only gaps carrying bounded `BCxxxxx` ids.
- `vb-webforms-sample`: `Level1SemanticAnalysisReduced` / `FailedOrPartial`
  on cross-platform SDKs; bounded VB Handles/AddHandler/RemoveHandler,
  RaiseEvent, WithEvents designer, linked control/handler, and IsPostBack
  evidence remains available. Event evidence is never an executed call edge.

The external-boundary synthetic matrix additionally proves shared HTTP and
configuration facts, shared batch/file projection, compiler-proven WCF/ASMX
proxy mappings, and explicit mapping gaps for unsupported service shapes.
Recognized service-framework identities require their expected strong-name public
key token; unsigned assemblies with the same simple name do not produce Tier 1
service facts. The matrix also covers renamed and inherited WCF operations,
ASMX service-context admission, same-name helper rejection, unresolved command
construction gaps, classic .NET Framework HTTP/configuration assembly names,
ASMX Web Forms projection, and the shared `sql-query` classification for
data-adapter Fill.

VB.NET pinned OSS smoke (`community-visual-basic` —
`CommunityVB/Community.VisualBasic`, MIT, pinned at
`20d2a51dfc9f342848ad134952ceaa8d79302559`):

```bash
TRACEMAP_OSS_SMOKE_REPOS=community-visual-basic \
  scripts/smoke-open-source-repos.sh /tmp/tracemap-oss-cache /tmp/tracemap-oss-smoke
```

The script clones the pin, resets the working tree with `git clean -fdx`
(required: design-time builds write `obj/` state inside the clone, which
changes later design-time loads and gap counts if it is not cleaned), scans
it, and asserts the required artifacts. Recorded expectations at the pin:
`Level1SemanticAnalysisReduced` / `FailedOrPartial` with 110,726 facts,
6,314 `visualbasic` symbols, 928 `vb.semantic` call edges, 517 object
creations, 175 argument flows, 98 symbol relationships, and 75,455
category-only `AnalysisGap` rows. Reduced coverage is expected at this pin
(unrestored packages and out-of-support target frameworks); the smoke proves
artifact generation and static evidence extraction over a real VB.NET
repository, not that the repository builds or that coverage is complete.

VB.NET evidence is static and bounded: it never proves compilation success,
runtime reachability, event firing, execution, deployment, or impact.
Cross-language symbol-identity joins between VB-scan symbols and C#-declared
symbols are not established. VB/Web Forms event evidence is static and does
not establish runtime attachment, firing, ordering, postback behavior, or
execution.
Focused review can annotate retained `.vb` spans when raw source is explicitly
enabled. The supplied source root need not be a Git checkout, and TraceMap does
not claim that working-tree source equals the recorded scan commit. Anonymous
HTML/JSON contains structural aliases and safe rule/tier provenance only.

## What SQL Means Here

SQL should be treated as a first-class cross-language data dependency surface, not as the next application language adapter. The SQL layer should eventually parse:

- query text from application code
- `.sql` files and migration files
- tables, columns, joins, projections, predicates, and write operations
- stored procedures, views, and function calls where dialect support exists
- query-to-schema relationships across app indexes and database artifacts

SQL validation should therefore plug into every app-language adapter, because C#, TypeScript, JVM, and Python can all emit SQL evidence.

## Python Adapter

Python validation fixtures should cover:

- FastAPI routes and Pydantic DTOs
- Flask routes where syntax can prove them
- SQLAlchemy declared columns and direct SQL literals
- direct SQL literals
- environment/config reads
- requests/httpx client calls

Python follows the same matrix: modern sample, broken sample, reducer fixture, relationship tables, integration facts, public OSS smoke, and private-path guard.

Python MVP no-match reducer outcomes are expected to be `NoEvidenceReducedCoverage` because MVP scans use reduced AST/package/config coverage, not full type-checker semantic coverage.

## Python Smoke Expectations

The Python FastAPI sample is the minimum high-signal fixture. It should produce:

- `Level1SemanticAnalysisReduced`
- `buildStatus = "FailedOrPartial"`
- route facts for FastAPI/Flask decorators when static decorator syntax is visible
- serializer contract member facts for Pydantic and dataclass-like DTO fields
- SQLAlchemy column mapping facts for declarative mapped columns
- SQL file and direct SQL literal facts with hashed SQL text
- query-pattern facts with operation, table, column, text hash, and query shape hash metadata when simple static SQL is visible
- config key facts for config module assignments and static `os.getenv` or `os.environ[...]` reads
- HTTP client facts for `requests` and `httpx` static URL calls
- endpoint alignment smoke from `samples/python-client-sample` to `samples/python-fastapi-sample` produces at least one `MatchedEndpoint`
- shared SQLite rows for `call_edges`, `object_creations`, `argument_flows`, `symbol_relationships`, and `symbols`
- a reducer `ProbableImpact` or stronger structural finding for `OrderResponse.status`

Example query set:

```bash
sqlite3 <out>/index.sqlite "select fact_type, count(*) from facts group by fact_type order by fact_type;"
sqlite3 <out>/index.sqlite "select count(*) from call_edges;"
sqlite3 <out>/index.sqlite "select count(*) from object_creations;"
sqlite3 <out>/index.sqlite "select count(*) from argument_flows;"
sqlite3 <out>/index.sqlite "select target_symbol, properties_json from facts where fact_type='HttpRouteBinding';"
sqlite3 <out>/index.sqlite "select target_symbol, properties_json from facts where fact_type='DatabaseColumnMapping';"
sqlite3 <out>/index.sqlite "select target_symbol, properties_json from facts where fact_type='QueryPatternDetected';"
sqlite3 <out>/index.sqlite "select rule_id, json_extract(properties_json, '$.sqlSourceKind'), json_extract(properties_json, '$.queryShapeHash') from facts where fact_type='QueryPatternDetected' and json_extract(properties_json, '$.sqlSourceKind') is not null order by rule_id, fact_id;"
sqlite3 <combined>/combined.sqlite "select sources.label, facts.fact_type, json_extract(facts.properties_json, '$.sqlSourceKind'), json_extract(facts.properties_json, '$.queryShapeHash'), json_extract(facts.properties_json, '$.textHash') from combined_facts facts join combined_sources sources on sources.source_index_id = facts.source_index_id where facts.fact_type in ('SqlTextUsed','QueryPatternDetected','DatabaseColumnMapping','DapperCallDetected','SqlCommandDetected') order by sources.label, facts.combined_fact_id;"
grep "orm-text" <out>/report.md
grep "orders" <out>/report.md
```

For SQL dependency-surface changes, also inspect hash-only and weak-identity behavior:

```bash
sqlite3 <combined>/combined.sqlite "select sources.label, facts.fact_type, facts.properties_json from combined_facts facts join combined_sources sources on sources.source_index_id = facts.source_index_id where facts.fact_type in ('SqlTextUsed','QueryPatternDetected') order by sources.label, facts.combined_fact_id;"
dotnet run --project src/dotnet/TraceMap.Cli -- diff --before <before-combined.sqlite> --after <after-combined.sqlite> --out <tmp>/sql-diff --scope surfaces --surface sql-query --format json
grep -E "HashOnlyEvidence|VolatileIdentity" <tmp>/sql-diff/diff-report.json
```

When checking mapping-only persistence evidence, use `--to-surface sql-persistence`, `--surface sql-persistence`, or `--scope surfaces --surface sql-persistence`; these surfaces do not claim that a SQL query executes.
# SQL Execution Context Smoke

SQL execution-context changes should run the focused .NET tests and scan the
checked-in public-safe fixture without any database connection:

```bash
dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~SqlExecutionContextExtractorTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/sql-execution-context --out /tmp/tracemap-sql-context-smoke
```

Inspect `facts.ndjson`, `index.sqlite`, `report.md`, and
`logs/analyzer.log`. Expected facts include
`SqlExecutionContextDeclared`, `SqlExecutionContextCandidate`, and cataloged
`AnalysisGap` rows. Context facts and statement-scoped context gaps carry
`engineFamily` and `engineEvidence`: the sidecar's explicit steps are
`declared`, PostgreSQL-distinctive syntax alone is
`inferred-distinctive-syntax`, and portable shapes such as `SELECT`,
`DROP TABLE` or `GRANT` stay `unknown` with a `missing-context-evidence` gap.
A declaration that disagrees with the statement's syntax keeps the declared
engine and emits `declared-engine-syntax-conflict`. Output must retain rule
IDs, tiers, repo-relative spans,
commit SHA, extractor version, coverage, and limitations while omitting raw SQL,
directive/sidecar bodies, connection data, credentials, infrastructure names,
scheduled command bodies, and local absolute paths. The report must describe
static intended context and manual verification needs without claiming runtime
state or that a step is safe to run.

## SQL Protected-Material Safety Smoke

Protected-material changes should run the focused leak tests and scan the
checked-in placeholder-only fixture without connecting to a database:

```bash
dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~SqlSecretSafetyExtractorTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/sql-secret-safety --out /tmp/tracemap-sql-secret-safety-smoke
```

Inspect every generated artifact and the combined/export paths. Expected output
is category-only `SecretBearingSqlStep` and `AnalysisGap` evidence with rule IDs,
tiers, relative spans, coverage, and `secret-owner-review`. Raw SQL, placeholder
names, connection material, values, and secret-derived hashes must be absent.
The report must say that absence of a finding does not prove absence of secrets
and must not certify execution safety or replace operator approval.

## PostgreSQL Archive-Link Evidence Smoke

Archive-link changes should run the focused tests and scan the checked-in
placeholder-only fixture:

```bash
dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~PostgresArchiveLinkExtractorTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/postgres-archive-link --out /tmp/tracemap-postgres-archive-smoke
```

Expected output includes `DatabaseLinkSurfaceDeclared`,
`DatabasePrerequisiteCandidate`, `DatabaseLinkEdgeCandidate`, and cataloged
archive-link gaps. Surfaces, prerequisite candidates, edges and gaps carry the
`engineFamily` and `engineEvidence` of their statement: `declared` under a
scoped context declaration, otherwise `inferred-distinctive-syntax` at best,
never an attribution from the mechanism syntax alone. A prerequisite is
`established-static-evidence` with an edge only when explicit engine evidence
attributes both the surface and its supporting statement to PostgreSQL and the
supporting statement has complete context coverage. In this fixture that holds
for the declared `fdw.sql` and `logical.sql` chains; `cron.sql` and `dblink.sql`
declare no engine, so their extension prerequisite is `reduced-static-evidence`
with no edge. A candidate that names a supporting statement also carries
`supportingEngineFamily` and `supportingEngineEvidence`. Inspect NDJSON, SQLite,
Markdown, and logs for rule IDs, tiers, commit SHA, extractor version,
coverage, limitations, supporting fact IDs, and category-only
context/direction. Connection inputs, user-mapping values, subscription data,
scheduled bodies, infrastructure identifiers, and local paths must not appear. The report must not claim connectivity, applied
state, permissions, replication health, scheduling success, or archive
correctness.

## PostgreSQL Permission Prerequisite Evidence Smoke

Permission-evidence changes should run the focused tests and scan the checked-in
public-safe fixture:

```bash
dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~PostgresPermissionEvidenceExtractorTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/postgres-permission-evidence --out /tmp/tracemap-postgres-permission-smoke
```

Expected output includes `DatabasePermissionDeclared`, permission-owned
`DatabasePrerequisiteCandidate`, `DatabasePrerequisiteEvidence`, and cataloged
permission gaps. The grants under a scoped `engine=postgresql` declaration use
`database.postgres.permission.statement.v1`; the undeclared `ALTER ... OWNER
TO`, `ALTER DEFAULT PRIVILEGES` and role-membership statements use
`database.sql.permission.statement.v1` with `engineFamily=unknown`. Prerequisite
candidates, coverage rows and gaps carry the engine evidence of their operation.
The report section is `PostgreSQL Permission Prerequisite Evidence` because the
declared grants are attributed, and each row states its own
`engineFamily` / `engineEvidence` in the Engine column.
Inspect NDJSON, SQLite, Markdown, and logs for the registry version, closed
capability/status/reason codes, supporting or contradicting fact IDs, safe
spans, rule/tier, coverage, and limitations. Raw SQL, role/object/
infrastructure names, credentials, connection data, and local paths must be
absent. `present-in-scripts` must be described as checked-in evidence only and
must never claim effective or sufficient runtime access.

## PostgreSQL Schema/Migration Evidence Smoke

Schema/migration extractor changes should run the focused tests and a
disposable checked-in-style fixture scan without connecting to PostgreSQL:

```bash
dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~PostgresSchemaMigrationExtractorTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/postgres-schema-migration --out /tmp/tracemap-postgres-schema-smoke
```

Recognizing SQL grammar does not prove the database engine. In
`samples/postgres-schema-migration`, only `004_schema_snapshot.sql` carries a
format control: it yields `PostgresMigrationFileDeclared`,
`PostgresMigrationOperation`, `PostgresSchemaTableDeclared`,
`PostgresSchemaColumnDeclared`, `PostgresSchemaIndexDeclared` and
`PostgresSchemaSnapshotDeclared`. `001`–`003` declare no engine, so the same
statements yield the engine-unknown `SqlMigrationFileDeclared`,
`SqlMigrationOperation` and `SqlSchema*` fact types under
`database.sql.schema-migration.v1` with `engineFamily=unknown` (the enum and
dollar-quoted routine in `002` infer `postgresql` with
`engineEvidence=inferred-distinctive-syntax`). No file may produce a
`Postgres*` fact without a scoped context declaration or a format control.
Inspect generated output for rule IDs, tiers, repository-relative spans,
commit SHA, extractor version, engine evidence, coverage, and limitations. Raw
SQL, expressions, predicates, literals, quoted or unsupported identifiers,
connection material, and local paths must not appear. Static facts must not
claim migration execution, live objects, index selection, uniqueness,
referential integrity, compatibility, rollback, or release safety.

## SQL Engine Attribution Smoke

Engine attribution changes should run the focused tests and scan the
public-safe attribution fixture:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~SqlEngineAttributionTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo samples/sql-engine-attribution --out /tmp/tracemap-sql-engine-attribution-smoke
dotnet run --project src/dotnet/TraceMap.Cli -- database-design-review \
  --index /tmp/tracemap-sql-engine-attribution-smoke/index.sqlite \
  --out /tmp/tracemap-sql-engine-attribution-design-review
```

The fixture README lists the expected surface for each file. Confirm:

- Only scoped `engine=postgresql` declarations, an active dump header and the
  snapshot directive attribute statements. A provider package reference,
  PostgreSQL-distinctive syntax alone, a marker inside a string literal, and a
  directive value outside `postgresql|unknown` never do.
- A declared engine wins over conflicting syntax and emits
  `EngineSyntaxConflict` and `declared-engine-syntax-conflict` gaps. Under a
  format control, conflicting syntax leaves the statement engine-unknown.
- A declared `engine=unknown` names no engine, so it emits neither conflict gap
  whatever the syntax.
- A conflict marker never comes from an identifier alone. Under a dump header,
  a snapshot directive or a declaration, a column named `rowversion`, `engine`,
  `top` or `pragma`, an array subscript with whitespace (`nums [idx]`) and a
  bare `SELECT top FROM jobs` stay attributed with no `dialectMarkers`, while
  `SELECT TOP 10 [Id]`, `ENGINE=InnoDB` after a table element list, a
  statement-initial `PRAGMA` and a type in a declaration position keep theirs.
- Portable `SELECT`, `DROP`, `GRANT`, `DELETE`, `SHOW` and `TRUNCATE` keep
  their step kinds, stop conditions, capability requirements, query hashes and
  permission identities with `engineFamily=unknown` and a
  `missing-context-evidence` gap.
- `CREATE TABLE t;`, `WITHOUT ROWID` and bracketed T-SQL each produce one gap
  with any evidenced `dialectMarkers`, and no migration-file fact. Mixed
  supported and malformed input counts and hashes only the successes.
- The design-review packet lists engine-unknown items with
  `engineFamily=unknown` beside attributed items with
  `engineFamily=postgresql`, without a `CompatiblePostgresEvidenceUnavailable`
  gap.
- Two scans of the fixture produce byte-identical `facts.ndjson`,
  `index.sqlite` rows and reports.

## SQL Project Refactor Intent Smoke

SQL project refactor-intent changes should run the focused tests and scan the
checked-in static fixture without building the project, opening a DACPAC,
invoking SqlPackage, or connecting to SQL Server:

```bash
dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~SqlProjectRefactorTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/sql-project-refactor --out /tmp/tracemap-sql-project-refactor-smoke
```

Expected output includes `SqlProjectRefactorLogDeclared` and bounded
`SqlProjectRefactorOperation` facts under
`database.sql-project.refactor-intent.v1`. Inspect generated output for rule
IDs, Tier 2 structural evidence, repository-relative spans, commit SHA,
extractor version, coverage, hashed operation keys, and limitations. Raw XML,
SQL, local absolute paths, connection material, and unhashed operation keys
must not appear. The facts must not claim project build, DACPAC packaging,
deployment-plan generation, target `__RefactorLog` state, execution,
application, compatibility, rollback, production state, release approval, or
execution safety.

# SQL operator runbook packet smoke

Run the deterministic public-safe fixture and verify standard scan artifacts plus
the standalone packet outputs:

```bash
rm -rf /tmp/tracemap-sql-runbook-smoke
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo samples/sql-operator-runbook \
  --out /tmp/tracemap-sql-runbook-smoke
test -f /tmp/tracemap-sql-runbook-smoke/sql-runbook.md
test -f /tmp/tracemap-sql-runbook-smoke/sql-runbook.json
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~SqlRunbookPacketTests
```

The focused tests cover deterministic ordering, schema fields, context
transitions, scheduled and validation groups, permission/protected projections,
partial gaps, planted-value leakage, forbidden runnable SQL, and CLI artifacts.

## SQL validation-summary ingestion smoke

Run the focused offline ingestion and composition tests:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~SqlValidationSummaryTests
```

The suite generates only synthetic categorical summaries and covers valid,
expired, source/commit mismatch, context mismatch, unsupported validator,
unsupported assertion, exact duplicate, conflict, digest tamper, malformed, and
planted-secret cases. It also runs `scan --sql-validation-summary` and release
review composition, proves static evidence tiers remain unchanged, and verifies
that rejected summaries flow into rule-backed packet gaps.

Do not substitute terminal output, screenshots, SQL text, connection material,
target names, ticket notes, or human-authored pass/fail prose for the versioned
summary. TraceMap does not run the validator or connect to PostgreSQL during
this smoke.

## SQL validation harness smoke

Run the standalone producer tests and the no-connection dry run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~SqlValidationHarnessTests
rm -f /tmp/tracemap-sql-validation-summary.json
dotnet run --project src/dotnet/TraceMap.SqlValidation.Cli -- validate \
  --plan samples/sql-validation-harness/plan.example.json \
  --out /tmp/tracemap-sql-validation-summary.json \
  --dry-run
```

The tests use a synthetic executor and make no network connection. They cover
strict local-plan parsing, deterministic summary generation, categorical pass,
fail, indeterminate, and not-run behavior, canonical-digest compatibility with
the ingestion reader, CLI error classification, create-new output semantics,
and planted private-value non-disclosure.

Do not use a live PostgreSQL target as a routine CI smoke. Live use is an
explicit operator action under [`SQL_VALIDATION_HARNESS.md`](SQL_VALIDATION_HARNESS.md)
and requires a least-privilege connection appropriate for the selected catalog
checks.

To validate the same compiled-in probes against a disposable synthetic
PostgreSQL 16.8 server, with Docker running locally, use:

```bash
./scripts/smoke-sql-validation-postgres.sh
```

This opt-in integration smoke pins the official image by digest, exposes a
random loopback port, uses no host volume, asserts pass/fail/not-run behavior
and deterministic summaries, checks identifier and connection-data exclusion,
and cleans all container and scratch state. It is not a substitute for an
authorized target-specific operator validation.

## Database design-review packet

For changes to the single- or combined-index database design-review packet, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~DatabaseDesignReviewTests
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo samples/postgres-schema-migration \
  --out <tmp>/postgres-scan
dotnet run --project src/dotnet/TraceMap.Cli -- combine \
  --index <tmp>/postgres-scan/index.sqlite --label postgres-sample \
  --out <tmp>/combined.sqlite
dotnet run --project src/dotnet/TraceMap.Cli -- database-design-review \
  --index <tmp>/postgres-scan/index.sqlite \
  --out <tmp>/database-design-review-single
dotnet run --project src/dotnet/TraceMap.Cli -- database-design-review \
  --index <tmp>/combined.sqlite \
  --out <tmp>/database-design-review-combined
```

Confirm both packet files are deterministic and contain rule IDs, evidence
tiers, source labels, commit SHAs, repository-relative spans, extractor
provenance, supporting fact/edge/rule IDs, coverage, limitations, and explicit
gaps. Verify declaration rows remain separate from migration-operation rows,
query/table correlation is exact and source-scoped, and route references come
only from existing bounded path evidence. For the single-index packet, confirm
route references are zero and `SingleIndexRoutePathUnavailable` labels the
missing combined graph/path contract without per-query route-absence claims.
Schema rows carry `engineFamily` and `engineEvidence`: rows from `004` are
`postgresql`, rows from `001`–`003` are `unknown`, and the packet's
`CompatiblePostgresEvidenceUnavailable` gap appears only when the index has
neither surface. A schema fact skipped for incompatible provenance is reported
as `PostgresEvidenceProvenanceUnavailable` only when its rule is a
`database.postgres.schema-migration.*` rule, and as
`SqlEvidenceProvenanceUnavailable` when its rule is a
`database.sql.schema-migration.*` rule.

The smoke must not require PostgreSQL or network access. Confirm the packet does
not render raw SQL, snippets or snippet hashes, credentials, connection
strings, scheduled command bodies, local paths, private server identities, or
validation output. It must not claim SQL execution, runtime reachability,
production state, design correctness, release approval, or that a script is
safe to run.

### Generated C# semantic source paths

For changes to C# semantic source-location projection, run the focused generated
source test and the complete .NET suite:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter "FullyQualifiedName~GeneratedSemanticPathTests|FullyQualifiedName~CSharpSemanticExtractorTests"
dotnet test src/dotnet/TraceMap.sln
./scripts/check-private-paths.sh
```

The focused fixture loads a source document from a synthetic SDK/package-cache
shape outside the repository. Confirm semantic evidence is preserved under the
same deterministic `__external__/csharp-<kind>-<hash>` identity across distinct
host roots and that `csharp.semantic.workspace.v1` emits an
`ExternalSourcePathProjected` gap. All five standard scan outputs must exclude
the temporary root, home directory, SDK/package-cache root, raw external source
path, and package identity. The synthetic fallback intentionally does not prove
that external source is checked in, immutable, complete, or available on another
machine; unrecognized same-named external files can share an identity.

### EF Core mapping evidence

For changes to EF/EF Core model mapping extraction or design-review
composition, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter "FullyQualifiedName~CSharpSemanticExtractorTests|FullyQualifiedName~DatabaseDesignReviewTests"
```

Use a compiling fixture with framework-shaped semantic symbols and confirm
`DbSet<TEntity>`, `Table`/`Column`, constant `ToTable`/`HasColumnName`, dynamic
mapping names, and assembly-scanned configuration boundaries. Confirm the
design-review packet links mappings only through exact schema/table identity or
a unique same-source table name when the EF schema is unspecified. Ambiguous,
unmatched, dynamic, and assembly-driven cases must remain explicit gaps.

This validation does not execute application startup, `OnModelCreating`,
migrations, generated SQL, or a database. It must not claim convention-derived
names, runtime provider behavior, model completeness, database correspondence,
query execution, or release safety.

### Database operation call-pattern evidence

For changes to application database-operation extraction or database
design-review composition:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter "FullyQualifiedName~CSharpSemanticExtractorTests.Scan_emits_bounded_database_operation_candidates|FullyQualifiedName~DatabaseDesignReviewTests"
```

Use compiling EF/EF Core, Dapper, and ADO.NET/Npgsql fixtures. Confirm
candidates preserve rule/tier/span/commit/extractor provenance, constant SQL
contributes only safe operation/table shape metadata, dynamic or unresolved
targets remain explicit gaps, and the packet never renders SQL text, command
text, parameter values, connection material, or local paths.

Also cover a C# file without a loadable project and confirm recognizable
operation names emit Tier 4 operation-rule gaps rather than candidates.
Qualified constant SQL targets must retain safe one- or two-part identity;
unsafe or multipart identity must remain unlinked. Custom operation-named
methods declared only on application `DbContext` subclasses must not become EF
candidates. When operation route-path traversal is truncated, the packet must
emit reduced-coverage gaps instead of claiming that no path exists.

Treat every application operation as a static candidate. This validation does
not prove execution, affected rows, database state, transaction outcome, or
success.

### PostgreSQL enum and routine declaration evidence

For changes to the bounded PostgreSQL enum/routine projector, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~PostgresSchemaMigrationExtractorTests
```

Use checked-in synthetic SQL containing `CREATE TYPE ... AS ENUM`,
`CREATE FUNCTION`, and `CREATE PROCEDURE`, including dollar-quoted bodies and
quoted-identifier negative cases. Distinctive syntax alone infers the engine:
without a scoped declaration or a format control the facts are
`SqlSchemaEnumDeclared` and `SqlSchemaRoutineDeclared` with
`engineEvidence=inferred-distinctive-syntax`, and only explicit engine evidence
yields `PostgresSchemaEnumDeclared` and `PostgresSchemaRoutineDeclared`.
Confirm facts retain rule ID, Tier 2,
repository-relative span, commit SHA, extractor version, coverage label, and
limitations while omitting enum labels, routine signatures, parameters,
return declarations, languages, bodies, literals, and raw SQL. Unsupported
recognized-family shapes must emit Tier 4 categorical gaps.

### PostgreSQL destructive migration evidence

For changes to bounded PostgreSQL drop/rename projection, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~PostgresSchemaMigrationExtractorTests
```

Use checked-in synthetic SQL containing single-object `DROP TABLE`,
single-subcommand `ALTER TABLE ... DROP COLUMN`, `RENAME COLUMN`, and
`RENAME TO`. These are shared SQL grammar: without explicit engine evidence the
operations are `SqlMigrationOperation` facts under
`database.sql.schema-migration.v1` with `engineFamily=unknown`. Confirm facts
retain safe source/new identities, categorical drop behavior, rule ID, Tier 2,
repository-relative span, commit SHA, extractor version, coverage label, and
limitations. Quoted identifiers, multi-object drops, and multi-subcommand
alterations must emit Tier 4 categorical gaps without raw SQL or unsupported
identities.

### PostgreSQL checked-in schema snapshot evidence

For changes to schema-snapshot recognition and coverage, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~PostgresSchemaMigrationExtractorTests
```

Use synthetic checked-in SQL with an active standard
`-- PostgreSQL database dump` header or the exact
`-- tracemap-postgres-schema-snapshot: v1` directive. Verify snapshot format,
recognized bounded-DDL count, aggregate unsupported-DDL count, coverage label,
source-database-identity omission, rule, tier, span, commit, extractor version,
and limitations. Confirm filename-only candidates and marker text inside SQL
strings do not establish snapshot identity. Unsupported DDL must produce
categorical Tier 4 snapshot gaps without retaining object names, comments,
database/server identity, or raw SQL.

### Framework migration evidence

Generic consumer audit:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~FrameworkMigrationConsumerAuditTests
```

Expected behavior: the Markdown report counts framework migration fact types
without rendering protected fact properties; the static HTML explorer
preserves only the exact bounded coverage and limitation contract; snapshot
diff, vault export, and evidence-docs export emit rule-backed gaps with
supporting fact IDs where no dedicated framework migration projection exists.
None of these consumers claims migration application, ordering, provider
selection, generated SQL, database state, rollback, approval, or safety.

For changes to the bounded EF Core migration producer, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~FrameworkMigrationEvidenceExtractorTests

dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo samples/framework-migration-v0 \
  --out .tmp/framework-migration-scan \
  --restore
```

Inspect all five required scan artifacts. Confirm declarations and operations
use the framework-migration rule family, Tier 1 semantic evidence, exact spans,
canonical symbol roles, provider scope `unknown`, and the bounded static
migration coverage label. Protected SQL, data, annotation, default, and
computed content must produce categorical Tier 4 gaps without source values or
digests, and must not reappear through SQL text/shape extraction. The generic
contract-delta reducer must ignore this fact family until its composition
contract preserves the upstream evidence and limitations. Migration coverage
gaps reduce `analysisLevel`, but do not change a successfully loaded and
compiled repository's `buildStatus` to `FailedOrPartial`; those are separate
claims. Confirm syntax-fallback facts use their dedicated extractor provenance
and categorical migration messages in `knownGaps`.

For framework-migration database design-review or release-review composition
changes, also run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~FrameworkMigrationCompositionTests
```

Verify both reports preserve rule, tier, span, commit, extractor, coverage,
supporting fact IDs, and upstream limitations. Generic operations must remain
global application-side evidence with explicit provider-unknown gaps; they must
not attach to PostgreSQL objects. Confirm outputs contain no protected source
symbol, raw SQL, local path, or claims of application, ordering, rollback,
generated SQL, compatibility, safety, database state, or approval.

### Package decision correlation (PR1 + PR2)

The external `package-decision.v1` reader and single/combined/portfolio
correlation command are deterministic, read-only, and offline. TypeScript npm
lockfile evidence is registry-declared metadata only; TraceMap does not fetch
or verify package content. Run the focused suite and CLI help check before
reviewing generated artifacts:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~PackageDecision
dotnet run --project src/dotnet/TraceMap.Cli -- package-decision --help
npm run check --prefix src/typescript
```

For a synthetic scan output, run:

```bash
tracemap package-decision --decision <package-decision.json> \
  --index <index.sqlite> --out <report-directory> [--format json] [--exit-code]

tracemap package-decision --decision <package-decision.json> \
  --index <web.sqlite> --label web \
  --index <api.sqlite> --label api \
  --out <report-directory> --include-paths --include-reverse

tracemap package-decision --decision <package-decision.json> \
  --manifest <portfolio.json> --out <report-directory>
```

Verify `package-decision-report.json` and `.md` preserve separate exact,
digest-mismatch, possible, ambiguous, excluded, and unknown sections; every
row carries rule, tier, span, and commit provenance; and missing digest or
direct/transitive capability is an explicit gap. Lockfile rows preserve the
resolved version, host-only registry origin, lockfile path/hash, declared
integrity digest, direct/transitive relation, and proven path depth. Optional
path/reverse context is bounded graph evidence and never upgrades a rung.
`--exit-code` is nonzero only
for an exact match tied to an external `reject` or `revoke` record. The command
does not fetch, execute, authenticate, approve, block, or enforce packages.

#### Pinned npm-lockfile admission and composition smoke

After `npm run check --prefix src/typescript`, use the built adapter and the
`axios-npm-lock` entry in `scripts/smoke-open-source-repos.sh`. Clone and
checkout may use the network; after checkout all scanning is offline. Do not
run npm, lifecycle scripts, builds, tests, binaries, or any package-manager
command in the scanned checkout. Keep the clone and every generated artifact
under one temporary directory and delete that directory after recording the
results. Pass the script paths below rather than using the script's persistent
default cache/output roots:

```bash
smoke_root="$(mktemp -d)"
trap 'test -n "${smoke_root:-}" && test -d "$smoke_root" && rm -rf -- "$smoke_root"' EXIT
TRACEMAP_SKIP_BUILD=1 TRACEMAP_OSS_SMOKE_REPOS=axios-npm-lock \
  scripts/smoke-open-source-repos.sh "$smoke_root/cache" "$smoke_root/out"
axios_npm_lock_scan="$smoke_root/out/axios-npm-lock"
```

The selector accepts a comma-separated list of documented labels; omit it to
run the complete OSS matrix. Keep this shell open through the validation below
so the trap removes only the mktemp-created root after results are recorded.

The pinned scan must contain all five standard scan artifacts and pass:

```bash
python3 scripts/validate-adapter-artifacts.py "$axios_npm_lock_scan"
```

Inspect the lockfile-sourced `PackageReferenced` facts. Require
`sourceKind=lockfile`, exact `resolvedVersion`, `lockfilePath`, `lockfileHash`,
host-only `registryOrigin` when the lock entry records one,
`artifactDigestAlgorithm=sha512-base64` plus an eligible declared integrity
digest, and proven direct/transitive `dependencyRelation`. Each row must retain
the `typescript.package.v1` rule, Tier 2 evidence, repository-relative lockfile
span, pinned full commit SHA, extractor identity/version, and deterministic fact
ID. Registry-declared integrity is metadata only, never downloaded or content
verified by TraceMap.

For downstream composition, derive one temporary `package-decision.v1` reject
record from an eligible public lockfile row (copy only its ecosystem, package
name, exact version, digest algorithm, and digest). Scan the checked-in
`samples/typescript-modern-sample` with the same built adapter and validate
that second scan output before combining it, then run:

```bash
synthetic_typescript_scan="$smoke_root/synthetic-typescript-scan"
node src/typescript/dist/src/cli.js scan \
  --repo samples/typescript-modern-sample --out "$synthetic_typescript_scan"
python3 scripts/validate-adapter-artifacts.py "$synthetic_typescript_scan"
dotnet run --project src/dotnet/TraceMap.Cli -- combine \
  --index "$axios_npm_lock_scan/index.sqlite" --label axios-npm-lock \
  --index "$synthetic_typescript_scan/index.sqlite" --label synthetic-typescript \
  --out "$smoke_root/combined.sqlite"
dotnet run --project src/dotnet/TraceMap.Cli -- report \
  --index "$smoke_root/combined.sqlite" --out "$smoke_root/combined-report"
dotnet run --project src/dotnet/TraceMap.Cli -- package-decision \
  --decision <temporary-decision.json> --index "$smoke_root/combined.sqlite" \
  --out "$smoke_root/decision-report" --include-paths --include-reverse
```

Require one `ExactArtifactMatch` for the generated record. The combined report
must preserve both source labels. If the selected package-config fact has no
graph attachment, the path/reverse result must be a typed unavailable gap, not
an invented path or reverse relationship. Repeat the scan-independent combine,
report, and package-decision commands with identical inputs and require
byte-identical report outputs.

### Package decision correlation (PR3: NuGet + Swift resolved evidence)

NuGet `packages.lock.json` and Swift lockfile evidence never prove an artifact
digest (NuGet `contentHash` is package-content metadata, a podspec checksum is
a podspec SHA-1, and SwiftPM/Carthage lockfiles carry no digest at all), so
both ecosystems correlate at `PossibleNameVersionMatch` with
`matchBasis=resolved-version` plus a `LockfileDigestUnavailable` gap and never
produce `ExactArtifactMatch`. Run the focused suites:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~PackageDecision
swift run --package-path src/swift tracemap-swift-smoke-tests
```

For the synthetic NuGet lockfile end-to-end smoke (offline, no restore):

```bash
smoke_root="$(mktemp -d)"
mkdir -p "$smoke_root/repo/src"
cp samples/package-decisions/nuget-lock-fixture/App.csproj "$smoke_root/repo/src/"
cp samples/package-decisions/nuget-lock-fixture/packages.lock.json "$smoke_root/repo/src/"
git -C "$smoke_root/repo" init -q
git -C "$smoke_root/repo" add .
git -C "$smoke_root/repo" -c user.email=tracemap@example.invalid \
  -c user.name=TraceMap commit -qm fixture
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo "$smoke_root/repo" --out "$smoke_root/scan"
dotnet run --project src/dotnet/TraceMap.Cli -- package-decision \
  --decision samples/package-decisions/nuget-lock-fixture/decision-nuget.json \
  --index "$smoke_root/scan/index.sqlite" \
  --out "$smoke_root/decision-report" --exit-code
```

Confirm: the direct record yields `resolved-version` possible rows for both
target frameworks with `dependencyRelation=direct`, the transitive record
yields `dependencyRelation=transitive`, `LockfileDigestUnavailable` and
`DirectTransitiveUnavailable`-bounded behavior stay explicit, the lockfile
`contentHash` values never appear in facts or reports, the exit code stays 0
(possible matches never trigger `--exit-code`), and repeated runs are
byte-identical.

For the Swift composed-consumer smoke, scan the checked-in dependency-surfaces
sample and correlate it through the Swift lockfile projection seam:

```bash
swift run --package-path src/swift tracemap-swift scan \
  --repo samples/swift-dependency-surfaces \
  --out /tmp/tracemap-swift-dependency-surfaces-pr3
python3 scripts/validate-adapter-artifacts.py /tmp/tracemap-swift-dependency-surfaces-pr3
dotnet run --project src/dotnet/TraceMap.Cli -- package-decision \
  --decision samples/package-decisions/swift-possible.json \
  --index /tmp/tracemap-swift-dependency-surfaces-pr3/index.sqlite \
  --out /tmp/tracemap-swift-decision-report
```

Confirm: SwiftPM `Package.resolved` pins, `Podfile.lock` PODS entries, and
`Cartfile.resolved` semver literals carry `resolvedVersion` (v1 and v2
`Package.resolved` schemas); revision-only, branch-only, and unsafe values
stay hashed with no `resolvedVersion`; `SPEC CHECKSUMS` render only as
explicitly labeled `specChecksum`/`specChecksumKind=podspec-sha1` metadata and
never as `artifactDigest`; the swift decision records correlate only as
`resolved-version` possible matches with the Swift lockfile rule IDs and tiers
on the evidence rows; no `ExactArtifactMatch` is possible; unsupported
`Package.resolved` schemas keep their gap; and outputs stay byte-deterministic
with no raw URLs, revisions, or non-hex checksum values.

### Package decision correlation (PR4: Python + JVM resolved evidence)

Python `uv.lock`/`poetry.lock` and JVM `gradle.lockfile` rows carry resolved
versions, lockfile path/hash, and (Python only, where proven) a direct or
transitive relation. None of these formats can prove an artifact digest against
a `package-decision.v1` record: Python lockfile hashes are wheel/sdist
artifact-form specific, `gradle.lockfile` has no hashes, and
`gradle/verification-metadata.xml` checksums cannot be tied to the record's
unnamed artifact form. Both ecosystems therefore correlate at
`PossibleNameVersionMatch` with `matchBasis=resolved-version` plus
`LockfileDigestUnavailable` (and `DirectTransitiveUnavailable` where the
relation is unproven) and never produce `ExactArtifactMatch` or
`ArtifactDigestMismatch`.

Adapter validation (Python): the temp venv pytest suite above covers the
uv/poetry happy paths, malformed/truncated/unsupported lockfiles, unsafe names
and versions, non-registry sources, duplicate entries, wheel-versus-sdist hash
ambiguity, uv development groups and qualifier-aware same-name resolution,
Poetry main/development/named groups, incomplete declaration gaps, absent
relation proof, Pipfile `unsupported-metadata`, and repeated deterministic
output. Adapter validation (JVM): `gradle -p src/jvm test`
covers gradle.lockfile rows, malformed/unsupported/unsafe rows, duplicate and
conflicting coordinates, Maven capability gaps, verification-metadata
non-consumption, and repeat-scan determinism.

For the Python end-to-end smoke, copy the fixture into a temporary git repo,
scan it with the Python adapter, validate the artifacts, and correlate:

```bash
smoke_root="$(mktemp -d)"
mkdir -p "$smoke_root/repo"
cp samples/package-decisions/python-lock-fixture/pyproject.toml \
   samples/package-decisions/python-lock-fixture/uv.lock "$smoke_root/repo/"
git -C "$smoke_root/repo" init
git -C "$smoke_root/repo" add .
git -C "$smoke_root/repo" -c user.email=tracemap@example.invalid \
  -c user.name=TraceMap commit -m fixture
/tmp/tracemap-python-venv/bin/python -m tracemap_py.cli scan \
  --repo "$smoke_root/repo" --out "$smoke_root/scan"
python3 scripts/validate-adapter-artifacts.py "$smoke_root/scan"
dotnet run --project src/dotnet/TraceMap.Cli -- package-decision \
  --decision samples/package-decisions/python-lock-fixture/decision-python.json \
  --index "$smoke_root/scan/index.sqlite" \
  --out "$smoke_root/decision-report" --exit-code
```

Confirm: `requests` (whose revoke record carries the sha256 value that equals
the lockfile's synthetic sdist hash) and `urllib3` correlate only as
`resolved-version` possible matches; the `requests` rows carry
`dependencyRelation=direct` and `urllib3` `transitive` (proven from well-typed
dependency declarations on the uv.lock root entry); every matched pairing reports
`LockfileDigestUnavailable`; the exit code stays 0; no `artifactDigest`
appears anywhere; and re-running the correlation produces byte-identical
outputs. A repository with an inventoried `Pipfile` emits an
`unsupported-metadata` analysis gap instead of silence.

For the Gradle end-to-end smoke, install the JVM scanner distribution, scan
the fixture repo, validate the artifacts, and correlate:

```bash
JAVA_HOME=/opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home \
  gradle -p src/jvm installDist
src/jvm/build/install/tracemap-jvm/bin/tracemap-jvm scan \
  --repo samples/package-decisions/gradle-lock-fixture \
  --out /tmp/tracemap-gradle-lock-fixture
python3 scripts/validate-adapter-artifacts.py /tmp/tracemap-gradle-lock-fixture
dotnet run --project src/dotnet/TraceMap.Cli -- package-decision \
  --decision samples/package-decisions/gradle-lock-fixture/decision-gradle.json \
  --index /tmp/tracemap-gradle-lock-fixture/index.sqlite \
  --out /tmp/tracemap-gradle-decision-report --exit-code
```

Confirm: `org.springframework:spring-web` (whose reject record carries a
sha256 digest) and `com.example:fixture-lib` correlate only as
`resolved-version` possible matches under `jvm.buildfile.v1` with the
`GradleLockfileExtractor` provenance; every matched pairing reports
`LockfileDigestUnavailable` and `DirectTransitiveUnavailable`; the exit code
stays 0; a scanned `pom.xml` additionally emits a `MavenLockfileUnavailable`
capability gap while its declared build-file rows are unchanged; and repeated
correlation runs are byte-identical.

### Package decision correlation (PR5: comparison, advisory, deployment references)

The before/after comparison mode, external advisory claims, and deployment
references are deterministic, read-only, and offline. Comparison rows are
cross-snapshot portfolio evidence, advisory claims are external producer
opinions, and deployment references are runtime-unproven lineage metadata.
Run the focused suite:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter FullyQualifiedName~PackageDecision
```

The committed fixtures are `samples/package-decisions/comparison/`
(before/after portfolio manifests plus `decision-comparison.json`),
`advisory-profile-example.json`, and `deployment-references-example.json`;
the focused tests build the synthetic indexes in a temp directory, copy the
committed manifests next to them, and assert the committed expected shapes.

For a synthetic comparison smoke, create two scan outputs (or any two
portfolio-manifest-paired index sets), then run:

```bash
tracemap package-decision \
  --decision samples/package-decisions/comparison/decision-comparison.json \
  --before-manifest <before-portfolio.json> \
  --after-manifest <after-portfolio.json> \
  --out <report-directory> [--exit-code]
```

Confirm: `ArtifactReplaced` appears only when both sides are digest-bound
with equal name and exact version and differing digests (each change row
carries both evidence chains and the fixed wording "cross-snapshot
portfolio evidence, not a single coherent release state"); digest-absent
evidence yields possible-only change rows that never claim replacement;
unchanged digest pairs produce no change row; added/removed evidence is
labeled possible; same-label repo-identity differences emit an
`IdentityAmbiguous` gap and downgrade the change classification; mixing
`--before-manifest`/`--after-manifest` with `--index`/`--manifest`, or
supplying only one of the pair, fails closed; the snapshot-mode
exact/possible/mismatch rungs are unchanged by comparison context.

For the advisory and deployment-reference smoke over any snapshot input:

```bash
tracemap package-decision --decision <package-decision.json> \
  --index <index.sqlite> \
  --advisory-profile samples/package-decisions/advisory-profile-example.json \
  --deployment-references samples/package-decisions/deployment-references-example.json \
  --out <report-directory> [--exit-code]
```

Confirm: the Advisory Claims (external) section renders producer identity,
profile version, canonical profile digest, and the external-opinion
limitation, and the claims never appear as facts or correlation rows and
never change rung counts, summary counts, path/reverse context, or the
exit code; every deployment reference renders as `RuntimeUnprovenReference`
with the fixed limitation "TraceMap did not verify the build, deployment,
installation, reachability, or runtime load", carries hashed source-repo
provenance, a bounded digest or name-version join detail, and never counts
as an exact match; `runtime-load`/`observed-execution` reference kinds and
severity/CVE-shaped advisory fields are rejected with closed-set input
gaps; repeat runs are byte-identical (JSON and Markdown).

### Cross-adapter scan-truth conformance

For changes to adapter inventory, scan identity, snapshot verification,
include/exclude matching, or artifact publication, run the offline synthetic
matrix from a Python environment containing the adapter test dependencies:

```bash
python scripts/scan-truth-conformance.py \
  --out /tmp/tracemap-scan-truth/readiness.json
```

The command builds the shipped .NET, JVM, Python, TypeScript, and Swift
adapters, runs each deterministic during-scan mutation fixture, and emits a
sanitized JSON and Markdown readiness report. It returns nonzero if any required
capability is unsupported or not run. Review each adapter row for concrete Git
authority, analyzed-byte identity, repeat determinism, same-size dirty changes,
inaccessible and mid-scan mutation truth, host-filesystem exclusion semantics,
reduced-analysis preservation, five-artifact publication, NDJSON/SQLite parity,
malformed-schema rejection, and repository-relative evidence. The matrix uses
only generated repositories and never proves semantic parity, runtime behavior,
build success, or complete dependency coverage.

### Legacy Web Forms static composition

For changes to Web Forms lifecycle context, client-script registration,
postback-target, or declarative data-binding evidence, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter LegacyWebFormsExtractorTests
```

The focused suite includes a synthetic, non-compiling .NET Framework 4.5 Web
Application fixture. Confirm that `!IsPostBack` context, supported literal
client-script registrations, literal `__doPostBack` targets, exact same-surface
`DataSourceID` matches, and literal `Eval`/`Bind` expressions emit deterministic,
rule-backed candidates. Confirm that dynamic or ambiguous shapes emit explicit
gaps, literal script and binding payloads are retained only as hashes, and
existing `.ashx`, handler, redirect/transfer, markup-event, lifecycle, and
reduced-compilation evidence remains present. These candidates do not prove
runtime reachability, execution, branch selection, rendering, postback dispatch,
or successful data binding.

### Web Forms annotated private source views

For changes to focused Web Forms code-path source navigation, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter WebFormsCodePathReviewTests
pwsh -NoProfile -File scripts/tests/Test-FocusedWebFormsCodePathReviewSet.ps1
```

Confirm that explicit raw-source opt-in creates deterministic sibling annotated
HTML files with complete bounded working-tree source, stable line anchors,
categorical retained-evidence highlighting, and bidirectional evidence links.
Confirm that default runs create no source views and anonymous HTML/JSON contain
neither source nor private navigation. Highlighting is static evidence
navigation; it does not prove runtime coverage, execution, branch feasibility,
correctness, or completeness.

### Web Forms private agent evidence handoffs

For changes to review-set evidence discovery metadata, run:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter 'FullyQualifiedName~WebFormsCodePathReviewTests|FullyQualifiedName~WebFormsAgentEvidenceHandoffTests'
pwsh -NoProfile -File scripts/tests/Test-FocusedWebFormsCodePathReviewSet.ps1
```

Confirm that each private case has a deterministic adjacent handoff, the root
handoff validates an explicitly supplied index and docs corpus against the
inspection scan and commit, and every retrieval hint names a closed read-only
TraceMap query recipe. Confirm that mismatches fail before root publication and
anonymous artifacts contain no handoff links, private identities, local paths,
fact IDs, or source-of-truth locators. Application-database questions must never
contain credentials, configuration, raw SQL, or execution instructions.

### Web Forms full application workbench

For changes to all-surface packet review, run:

```bash
pwsh -NoProfile -File scripts/tests/Test-FocusedWebFormsApplicationWorkbench.ps1
```

Confirm that one deterministic report/handoff pair is generated per selected
surface, reports return to the root index, raw source remains opt-in and bounded,
and an explicitly supplied evidence-docs corpus remains byte-unchanged. The
workbench is navigation over retained evidence, not a scan, BRD, runtime claim,
or human-review overlay. Confirm that call projections, unique call facts, and
normalized source call sites remain distinct; matching syntax/semantic evidence
collapses only in the normalized view; compiler-resolved declaring type, assembly,
and technology-family metadata survives into the private handoff; and reaching the
256-fact call-evidence ceiling is visible separately from traversal truncation.
Ceiling detection is a bounded-coverage warning and must not be rendered as proof of
an exact source-call count.

For inline Web Forms client behavior, also confirm that supported jQuery event
bindings, mutations, and numeric maximum-length constraints retain Tier3 rule
IDs and exact markup spans through the modernization packet, docs export, and
page handoff. Trigger rows must render their retained binding and handler spans,
and source excerpts must remain readable without inheriting inline-code block
background styling.

### Web Forms one-root review pipeline

For changes to clean-run setup, persisted configuration, bounded project
selection, resume behavior, or the one-root artifact layout, run:

```bash
pwsh -NoProfile -File scripts/Invoke-FocusedWebFormsReview.Tests.ps1
pwsh -NoProfile -File scripts/tests/Test-FocusedWebFormsPipeline.ps1
pwsh -NoProfile -File scripts/tests/Test-FocusedWebFormsApplicationWorkbench.ps1
```

Confirm the generated config has exactly seven operational settings; explicit
solution, project, discovery, and projectless modes remain distinct; discovery
does not escape the three configured roots; and all-page mode does not create a
surface list. Confirm an unescaped Windows path fails before JSON parsing with
forward-slash guidance, including a path containing `\t` that the JSON parser
could otherwise silently interpret as a tab. A clean end-to-end fixture must
publish scan, packet, evidence-docs, and workbench folders under one review
root. Immediately rerun
the unchanged command and confirm every completed stage reports `state=reused`
under the same run ID. Changing the config, source commit, TraceMap commit,
pipeline generator, or any retained artifact must fail resume validation.

Inspect `run-receipt.json` and confirm it records the config and generator
SHA-256 values, source and TraceMap commits, and the exact relative path, byte
count, and SHA-256 for every retained stage artifact. Public/shareable
regression checks must continue to reject private paths, symbols, source, scan
identity, commit identity, and private-input fingerprints.

## Required multi-language canonical-identity corpus

This required track is now scoped by issue #767 and
`.kiro/specs/compiled-dotnet-evidence-foundation/`. Its fixture and platform
matrix is authoritative; do not maintain a second case list here.

The validation floor remains: checked-in public C#, VB.NET, and F# fixtures;
semantic and failed-build/projectless lanes where supported; explicit F# source
coverage gaps until an adapter exists; exact full-signature identities; bounded
ambiguity gaps; validated `facts.ndjson` and `index.sqlite`; deterministic
repeat scans; and unchanged source-derived evidence when compiled inputs are
missing, stale, ambiguous, unbound, mismatched, unreadable, or unsupported.

The default fast suite runs portable managed fixtures on macOS and Windows.
Legacy .NET Framework builds, Windows PDB behavior, ILAsm/ILDAsm, Web Forms
build behavior, the historical `dotnetperf` corpus, and C++/CLI remain explicit
Windows lanes. A macOS pass must report those checks as not run rather than
implying coverage.

### Compiled .NET evidence foundation

The first compiled-evidence slice accepts only assemblies named explicitly by
`--compiled-input` and dependencies named explicitly by
`--compiled-dependency`. Both options are repeatable. It does not discover or
load dependencies from the host, NuGet cache, runtime directory, application
base, or `PATH`. Run the portable fixture matrix with:

```bash
dotnet restore src/dotnet/TraceMap.sln --locked-mode
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-restore --filter FullyQualifiedName~ManagedMetadataExtractorTests
dotnet test src/dotnet/TraceMap.sln --no-restore
```

The focused matrix builds public C#, VB.NET, and F# fixtures and checks exact
assembly, module, type, field, method, constructor, property, and event
identities. It also covers global and colliding namespaces, nested and generic
types, overloads, generated members, full CLR signatures, deterministic repeat
output, metadata-location round trips, missing/malformed/native/over-budget
inputs, reader disagreement, unbound/stale/mismatched provenance, duplicate
assemblies, metadata-bearing secondary modules, delimiter-bearing identity
components, filesystem-semantic receipt-path deduplication, source-analysis
level isolation, and zero/multiple declared dependency candidates. The
`local-distribution-validation.yml` macOS and Windows jobs run this same focused
matrix; Windows-specific PDB, legacy framework, Web Forms build, historical
corpus, and C++/CLI lanes remain deferred.

A representative local scan is:

```bash
compiled_fixture="$(pwd)/samples/compiled-dotnet-evidence/csharp/bin/Debug/net10.0/CompiledEvidence.CSharp.dll"
dotnet run --project src/dotnet/TraceMap.Cli -- scan \
  --repo samples/modern-sample \
  --out /tmp/tracemap-compiled-scan \
  --compiled-input "$compiled_fixture"
python3 scripts/validate-adapter-artifacts.py /tmp/tracemap-compiled-scan
```

Relative compiled-input paths are resolved against `--repo`; use an absolute
path when the admitted binary is outside that repository root.

Inspect all five required artifacts. `scan-manifest.json` must contain
`compiledInputProvenance` with expected inputs, effective limits, ordered
outcomes, generator and bounded-input SHA-256 values, coverage, and
`artifactVisibility=local-only`. Compiled facts must use safe locators,
`evidenceLocationKind=managed-metadata-v1`, module-local metadata tokens, and a
`1..1` non-source sentinel with no source snippet hash. Adding compiled inputs
must not change normalized source facts.

Optional receipts use `compiled-input-binding-set.v1` with a `bindings` array.
Each `compiled-input-binding.v1` entry names the exact `safeLocator`, artifact
SHA-256, optional exact assembly identity, binary source repository, 40-hex
source commit, and binary build identity. When the source commit differs from
the scan commit, `binarySourceCommitRelation` must be exactly
`ancestor-of-scan` for the input to be classified as stale; an unequal commit
without that externally validated relation is a mismatch, because inequality
alone does not prove ancestry. A receipt is bound only when the artifact and
optional assembly identity match and all source/build fields are complete;
otherwise the lane emits an explicit incomplete, stale, mismatch, or unbound
gap. Receipt paths, raw repository names, and raw build identities are not
emitted; local facts retain SHA-256 commitments for repository/build identity
plus the validated source commit and categorical binding state. Any receipt
read, limit, ambiguity, or schema gap makes compiled coverage partial even when
all admitted binaries have otherwise bound receipts.

The admission budget defaults to 32 artifacts, 64 MiB per file, 50,000 types,
250,000 members, 4,096 characters per retained text value, and 500,000 total
work units. Override these only with the positive `--compiled-max-artifacts`,
`--compiled-max-file-bytes`, `--compiled-max-types`,
`--compiled-max-members`, `--compiled-max-text`, and `--compiled-max-work`
options. All limits must be positive, and `--compiled-max-text` must be at least
71 characters so a privacy-projected locator can retain its complete SHA-256
identity. A limit failure is partial coverage, never a clean or complete result.
When declarations exceed the artifact limit, provenance retains no more than
the configured number of per-input rows and records the omitted declaration
count plus a SHA-256 commitment over their privacy-projected identities.
Receipt paths use the same file/count/text/work budget and a maximum nesting
depth of 16; metadata-row work for both independent readers is charged from the
total-work budget before either reader materializes observations.

### Exact source-to-metadata reconciliation

Task 8 activates `dotnet.compiled.source-identity.v1`. The reconciler consumes
compiler-resolved C# and Visual Basic declaration identities without changing
their ordinary source facts, and compares them only to the complete normalized
managed metadata identity. A positive `SourceMetadataIdentityReconciled` edge
is Tier1 semantic evidence and requires exactly one metadata candidate plus a
validated `bound` compiled-input receipt. The edge retains the source and
metadata endpoint identities, source and compiled supporting fact IDs, rule
and extractor versions, bounded-input and generator SHA-256 values, receipt
binding SHA-256, compiled provenance state, relationship proof, and limitation.
The reconciliation-only source endpoint is a complete source-derived normalized
metadata shape, including enclosing generic arity, generic-parameter ordinals,
method arity, ref/ByRef modes, constructed enclosing-type arguments, and the
complete signature. The original Roslyn
declaration identity is retained separately as `sourceDeclarationIdentity`;
source-only scans and their ordinary source fact identities are unchanged.
Named signature types include their full assembly-reference scope on both the
Roslyn and managed-metadata paths, preventing same namespace/name types from
different assemblies from comparing equal. Primitive signature codes retain
their intrinsic ECMA identity; `System.Decimal`, which metadata encodes as a
scoped value-type reference rather than a CLI primitive, retains that scope.
Other Roslyn special types that lack CLI primitive signature codes, including
`System.DateTime`, also follow the scoped named-type path.
Roslyn error types and unavailable type scopes
fail closed as incomplete identities and can never produce a Tier1 edge.
Top-level C# statements are not declarations and do not enter the candidate
lane. If Roslyn cannot resolve a declaration symbol, its syntax-located
observation is Tier3 rather than Tier1 and remains paired with an explicit
Tier4 incomplete-identity gap.

The following never select a candidate: display strings, simple names,
equal arity, path proximity, timestamps, or metadata tokens. Zero candidates,
multiple candidates, incomplete source identities, optional-parameter state
disagreement, and unbound, stale, mismatched, ambiguous, disputed, unsupported,
or incomplete compiled evidence emit Tier4 `AnalysisGap` facts and no edge.
When an exact metadata candidate is rejected for optional-parameter mismatch,
the gap retains that candidate's compiled provenance state and receipt-binding
digest.
Compiler-generated members remain separate except for Roslyn's explicit
associated property/event accessor relationship. State machines, lambda
methods, backing fields, and generated types are not inferred back to source.

The public cases are versioned in
`samples/compiled-dotnet-evidence/fixture-cases.json`. They record stable case
IDs, exact expected source and metadata identities, expected rule and tier,
expected gaps, and non-claims. The focused tests cover namespaces, nested and
generic types, overloads with complete signatures, constructors,
properties/indexers, events and accessors, `ref`/`ByRef`, optional parameters,
explicit interfaces where representable, scoped decimal signatures,
scoped non-primitive special types, constructed nested signatures with
outermost-first arguments even when the nested type declares no parameters, and
same-looking declarations across assemblies and languages. The C# matrix also
pins class, struct, record-class, and record-struct primary constructors, ref
field signatures, and the intrinsic `System.TypedReference` metadata shape.
Source custom modifiers fail closed rather than producing a partial identity.
F# has no source adapter: its compiled identities
remain available, one explicit unsupported-source-adapter gap is emitted, and
no source join is guessed.

Run the reconciliation lane with:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-restore --filter FullyQualifiedName~SourceMetadataReconciliationTests
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-restore --filter FullyQualifiedName~ManagedMetadataExtractorTests
```

For positive CLI scans, pass the exact fixture assembly and its validated
`compiled-input-binding-set.v1` receipt. Inspect `facts.ndjson` and
`index.sqlite` for the exhaustive edge/gap rows. `scan-manifest.json`,
`report.md`, and `scan-receipt.json` carry the bounded
`source-metadata-reconciliation.v1` summary; each retained entry keeps both
endpoint identities and provenance, while any receipt-view overflow is
committed by omitted count and SHA-256. Repeated-scan checks compare
`facts.ndjson`, the human report, the reconciliation summary, and the indexed
fact rows byte-for-byte; the operational wall-clock `scannedAt` field and
receipt stage durations are intentionally not evidence identifiers.

Summary entries also retain their own evidence fact ID, source file and line
span, commit SHA, exact total join/gap counts, and known rejected-provenance
state. Per-entry compiled supporting IDs are bounded to 256 with an omitted
count and digest; summary overflow hashing uses length-framed canonical values
for every serialized entry field. The Markdown report independently discloses
its 50-row display bound and points to exhaustive `facts.ndjson` and
`index.sqlite` rows. If semantic source identity collection is unavailable,
reconciliation coverage is `source-metadata-partial` even when no candidate row
could be emitted. `Level1SemanticAnalysisReduced` is also partial because a
failed project may have omitted declarations even when every retained candidate
joins; this does not change compiled-input coverage.

Reconciliation coverage is independent of `analysisLevel`. Missing or partial
compiled inputs never erase, re-tier, or otherwise change source-derived facts.
Task 8 does not itself read PDBs or sequence points, inspect IL bodies or calls,
perform rewrite analysis, execute private or historical corpora, add legacy
Framework/Web Forms or C++/CLI support, or introduce fuzzy/AI matching. The
separate Task 9 contract below adds only the PDB layer.

The C# and Visual Basic changes in this slice are restricted to the internal
candidate lane activated by explicit compiled inputs. The full .NET suite and
source-only partial-compilation regression are required to prove ordinary
adapter facts stay unchanged. The pinned C#/VB public OSS smoke is explicitly
deferred for this slice because it does not supply admitted compiled inputs and
therefore cannot exercise source-to-metadata reconciliation; no public-smoke
coverage claim is made.

### Independent source canonical-identity matrix

The compiled-evidence matrix does not replace the existing source-side adapter
regressions. The source matrix remains independently required and must cover:

- identical simple type and member names across namespaces, assemblies,
  projects, and languages;
- nested/repeated and partial types, VB root namespaces, aliases/imports, and
  linked source files;
- equal-arity overloads with different complete signatures, constructors,
  properties/indexers, operators, inheritance, and cross-language candidates;
- reflection, runtime assembly loading, generated/dynamic assemblies, and
  unresolved factory or registration paths that must fail closed; and
- end-to-end repository scans, `facts.ndjson`/`index.sqlite` validation,
  multi-source combine, reducers/reports, bounded ambiguity gaps, and
  deterministic repeat outputs.

Where an adapter lacks a source lane, including F# until its adapter exists,
the matrix must assert explicit unsupported coverage and zero inferred source
joins. Task 8 of the compiled-evidence foundation may consume these source
fixtures for reconciliation, but it must not redefine or remove their
source-only acceptance contract.

### PDB identity and sequence-point evidence

Task 9 activates `dotnet.compiled.pdb-input.v1`,
`dotnet.compiled.pdb-identity.v1`, `dotnet.compiled.sequence-point.v1`, and
`dotnet.compiled.pdb-gap.v1`. PDB discovery is never ambient. Supply each
candidate explicitly with `--pdb-input`; the scanner applies the positive
artifact, byte, document, method, sequence-point, source-file, source-byte,
text, and total reconciliation-work limits controlled by the `--pdb-max-*`
options. Paths are resolved and deduplicated using the checkout filesystem's
case semantics before admission, so relative, absolute, and `./` aliases of
one present or missing PDB count as one input. PDB binding reads are derived
only from the admitted compiled-input
descriptors retained by the compiled evaluator; omitted paths are never
reopened or allowed to reenter candidate selection. Every SRM document/method
row and sequence point is charged before work proceeds. Cecil type traversal is
iterative, and every type, method, and retained sequence point is charged so
deep empty nesting cannot bypass the work budget or consume the process stack.
Binding admission retains only a verified artifact path, digest, and CodeView
identities, not every compiled assembly's bytes. The uniquely matched assembly
is reread under the compiled file-size bound and its admitted digest is
reverified immediately before the independent Cecil comparison. A changed,
missing, oversized, or unreadable matched assembly emits
`PdbCompiledArtifactChangedOrUnreadable` and no positive PDB facts. Compiled
binding and PDB file reads poll scan cancellation between bounded chunks.
Source files are streamed once into reusable
SHA-1/SHA-256 indexes, poll scan cancellation during file reads, and are never
reread once per PDB document. Post-admission metadata-method reconciliation
uses a single index keyed by assembly locator and MethodDef token; sequence
points use a per-PDB document-row index. Neither lookup repeatedly scans the
full fact or document collection. The manifest and execution
receipt retain `pdb-input-provenance.v1`, including the exact generator SHA-256,
canonical bounded-input SHA-256, safe locators, effective limits, per-input
outcomes, omissions, and input-only coverage state. Source or metadata
reconciliation never rewrites this input commitment. They also retain the bounded
`pdb-evidence-summary.v1` endpoint/support summary and its omitted-entry digest.
The summary input digest additionally commits the source snapshot, scan commit,
and retained PDB fact set because source-document edges depend on those inputs.
The PDB digest participates in `scanId` before PDB fact IDs are derived.

A portable PDB is admitted only when its exact portable content GUID/stamp
matches exactly one CodeView directory entry from exactly one explicitly admitted managed
assembly and that assembly has acceptable `bound` compiled provenance. File
names, path proximity, timestamps, display strings, and metadata tokens alone
never establish this binding. Duplicate matching CodeView entries in one PE
remain multiple candidates and emit `AmbiguousPdbAssemblyMatch`; they are not
collapsed by identical identity text. System.Reflection.Metadata reads the portable
document, method-debug-information, and ordered sequence-point rows; Mono.Cecil
independently reads the bound assembly/PDB pair. TraceMap compares complete
per-method sequence-point shapes including token, ordinal, IL offset, document
checksum, hidden state, and exact source range. Reader disagreement withholds
all positive PDB facts for that input and emits `PdbReaderDisagreement`. The
comparison uses duplicate-sensitive shape counts, not uncharged sorting;
each observed comparison consumes a PDB work unit.

An admitted input emits separate document and method facts. A
`MetadataPdbMethodReconciled` edge requires exactly one eligible metadata
method from the same bound assembly and the exact module-local MethodDef row.
Every positive fact retains the PDB content identity, raw local PDB digest,
bounded-input and generator digests, matched assembly identity and safe
locator, compiled receipt-binding digest, provenance state, rule, tier,
extractor version, and limitation. Document, method, and sequence-point rows
also retain their supporting PDB input/document/method fact IDs; method edges
retain the exact compiled fact ID; sequence points retain the exact
metadata/PDB reconciliation fact ID. No sequence-point fact is emitted unless
that exact one-candidate method reconciliation exists. Summary endpoints also
retain file path, structured line span, and commit SHA directly. These are evidence relationships, not IL
body or call extraction.

PDB document names are not emitted. Source-document reconciliation compares a
supported SHA-1 or SHA-256 document checksum to inventoried C# and VB
source bytes, including the specialized C#/VB source kinds already classified
by `FileInventory` such as code-behind, designer, generated, and assembly-info
files. This is checksum indexing, not additional legacy-framework analysis, and
emits a Tier2 structural checksum edge only for exactly one candidate. Zero candidates,
multiple candidates, unsupported checksum algorithms, and F# source documents
emit explicit gaps and no edge. F# still retains its compiled PDB document,
method, metadata reconciliation, and sequence-point facts; because no F# source
adapter exists, it emits `PdbSourceReconciliationUnsupportedLanguage` and zero
guessed source-document joins. PDB coverage and source `analysisLevel` remain
independent, and missing or partial PDB evidence never changes source facts.
Any source-, method-, reader-, or input-reconciliation gap makes final PDB
coverage `pdb-partial` in the manifest's evidence summary, report, and receipt.
`PdbInputProvenance.CoverageState` describes only the admitted PDB/assembly
inputs committed by its bounded-input digest; it can remain `pdb-complete`
when source or method reconciliation is partial. The summary commits the
source snapshot, scan commit, and retained PDB fact IDs. Its omitted endpoints
are digested incrementally in the same canonical JSON order without retaining
exhaustive summary records.

The v3 public fixture catalog adds stable PDB case IDs, expected identity
formats, rule/tier expectations, gaps, and non-claims. The portable C#/VB/F#
matrix covers exact binding, mismatched/unbound inputs, zero and multiple
source-checksum candidates, hidden points, multi-document methods,
non-monotonic ranges, async/iterator/lambda generated members, malformed and
missing inputs, limit exhaustion, and deterministic repeat output. Generated
state-machine and lambda members retain their own metadata/PDB identities and
are not collapsed back to a source declaration.

Native Windows PDBs are recognized only by the complete MSF 7.00 container
signature and are intentionally fail-closed in this contract. Other
non-portable bytes are `MalformedPdbInput`. On macOS
and Linux they emit `WindowsPdbRequiresWindows`; on Windows they emit
`WindowsPdbIndependentReaderUnavailable`. The Windows CI lane builds real C#
and VB native PDBs with the Windows desktop Roslyn compilers and `/debug:full`,
then proves that no positive document,
method, or sequence-point facts escape that gap. Mono.Cecil's native reader is
not accepted as a sole identity oracle. Positive native Windows PDB support
requires a separately documented independent reader/cross-check contract; no
portable-equivalence claim is made.

Run the PDB lane with:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-restore --filter FullyQualifiedName~PortablePdbExtractorTests
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-restore --filter FullyQualifiedName~SourceMetadataReconciliationTests
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --no-restore --filter FullyQualifiedName~ManagedMetadataExtractorTests
```

For a positive CLI scan, pass the exact fixture assembly, its validated
`compiled-input-binding-set.v1` receipt, and the matching portable PDB. Verify
all five required scan artifacts plus `scan-receipt.json`. Repeat scans must
have byte-identical `facts.ndjson` and `report.md`, identical PDB provenance,
and equivalent indexed PDB rows. Operational timestamps and receipt durations
remain non-evidence diagnostics. Task 9 performs no IL body/call extraction,
rewrite analysis, private or `dotnetperf` corpus execution, legacy
Framework/Web Forms build, C++/CLI work, graph database work, fuzzy matching,
or AI classification.

### IL body and call evidence (Task 10 first slice)

The first Task 10 slice activates `dotnet.compiled.il-body.v1`,
`dotnet.compiled.il-call.v1`, and `dotnet.compiled.il-gap.v1` behind the
explicit `--il-body-evidence` flag. The lane is otherwise inert: without the
flag a scan produces no IL facts, no `ilBodyProvenance` manifest section, no IL
known gaps, and unchanged source, compiled-metadata, and PDB behavior. IL
inputs are never discovered; the lane processes only the artifacts the
compiled evaluator itself admitted, rereads each one under the compiled
file-size bound, reverifies its admitted SHA-256 immediately, and emits
`IlCompiledArtifactChangedOrUnreadable` when the bytes changed, went missing,
or grew too large. Requesting the flag without any admitted compiled input
emits the rule-backed `IlCompiledEvidenceUnavailable` gap.

The canonical body identity is operand-aware by construction:
`<exact metadata method identity>|il-body:instructions:<n>:sha256:<digest>`,
where the digest commits the complete canonical encoding — opcode sequence,
resolved direct-call target identities with module-local tokens, branch and
switch target offsets, string-literal length and SHA-256 digests, numeric
constant bit patterns, variable and argument indexes, raw non-call token
operands, ordered local-variable signatures, exception-region boundaries with
catch-type identities and filter offsets, and max stack. Equal opcode
sequences with different member, string, constant, or branch-target operands
therefore produce different identities, and the fixture matrix proves each
pair. The digest is byte-layout sensitive by design; this slice makes no
semantic-equivalence or rewrite claim in either direction.

Short integer operands preserve signed `ldc.i4.s` constants and unsigned
prefix bytes such as `unaligned.`. User-string digests hash the exact UTF-16
code units in little-endian order, including unpaired surrogates; replacement
fallback must not collapse distinct literal operands. Regression fixtures
cover all three valid `unaligned.` alignments and distinct high-surrogate,
low-surrogate, and replacement-character operands.

Mono.Cecil is not the sole oracle. Mono.Cecil and an independent
System.Reflection.Metadata single-pass raw-IL reader (opcode tables plus
metadata token resolution) each rebuild the complete canonical encoding for
every admitted input, and the two results must agree on the assembly and
module identity, the method identity, every body digest, every call-site
offset, opcode, reference kind, reference token, and target identity, the
locals, the exception regions, and max stack. A method disagreement withholds
that method's positive IL facts, retains only fully agreed methods from the
same module, and marks the input and scan partial with `IlReaderDisagreement`.
An assembly or module identity disagreement withholds the entire input.
The Cecil lane uses the raw reader's canonical opcode display name only when
the numeric opcode bytes at that offset equal Cecil's decoded opcode value;
different numeric opcodes remain a method disagreement. Both lanes still
decode operands independently and compare full instruction and call digests.
Fields that cannot
yet be independently verified are not promoted to positive evidence:
non-call token operands such as field and signature tokens are committed by
raw module-local token only, and string literals are committed by digest only
and never retained verbatim because literal text is unbounded and may contain
secrets. For an `InlineTok` TypeSpec, the Cecil path retains the token encoded
in the IL because Cecil can project the decoded type onto another metadata
table; the raw reader still validates that TypeSpec row and both decoded type
identities must agree. The `constrained.` prefix target is cross-checked as a
`constrainedtype` call observation, but its module-local token stays
explicitly unclaimed because Mono.Cecil cannot reproduce the raw TypeSpec
token after resolving the operand. `--il-max-text` bounds user strings,
resolved target identities, and body identities on both readers; a violation
emits `IlTextLimitExceeded` and withholds the input. The raw reader runs
first, validating opcode bytes, operand extents, and switch jump tables —
including overflow-safe table-extent checks and per-target work charges —
before Mono.Cecil materializes the same operand.

Positive facts keep every required commitment: exact assembly identity, module
name and MVID, module-local MethodDef token, `evidenceLocationKind=
managed-il-v1` with the documented `1..1` non-source sentinel, provenance
state, compiled receipt-binding digest when bound, extractor version,
generator SHA-256, IL bounded-input SHA-256, and the rule limitation. Body
facts additionally retain instruction, local, and exception-region counts and
digests and the supporting compiled `ManagedMethodDeclared` fact ID when
exactly one candidate exists; call facts retain the IL offset, opcode,
reference kind, raw reference token, complete member-reference identity as
encoded in the containing module, and the supporting IL body fact ID. IL user
strings are digested, not stored. Body facts are separate evidence nodes from
source, metadata, PDB, and future rewritten-member identities, and no
source-to-IL or rewrite-equivalence edge is emitted.

Body, instruction-per-body, local-per-body, exception-region-per-body, and
total-work limits are enforced before retention, with every body,
instruction, local, region, and call charged to the shared work budget across
both readers. Exhaustion, malformed IL, unsupported operand encodings, and
unreadable inputs emit Tier4 `dotnet.compiled.il-gap.v1` gaps for that input
with no partial positive set. Abstract, external, PInvoke, and bodyless
methods emit no body fact as a structural observation, not an absence claim.

Run the focused lane with:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj   --no-restore --filter FullyQualifiedName~IlBodyEvidenceExtractorTests
```

For a positive CLI scan, pass an admitted assembly plus the flag:

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- scan   --repo samples/modern-sample   --out /tmp/tracemap-il-scan   --compiled-input "$(pwd)/samples/compiled-dotnet-evidence/csharp/bin/Debug/net10.0/CompiledEvidence.CSharp.dll"   --il-body-evidence
```

Repeat scans must produce byte-identical `facts.ndjson` and `report.md`,
identical `ilBodyProvenance` (schema `il-body-provenance.v1`) in the manifest
and execution receipt, and matching `dotnet.compiled.il-*` rows in
`index.sqlite`. The IL bounded-input digest participates in `scanId`. The
fixture catalog records stable IL case IDs under
`samples/compiled-dotnet-evidence/fixture-cases.json` (schema v5 or later),
covering operand-distinct pairs, signature and assembly scoping, call kinds,
locals and exception regions, hostile corrupted IL, and limit exhaustion.

This slice explicitly defers and makes no claim about: rewritten-member
identity, metadata-token retargeting across rewrites, rewritten PDB offsets,
ILAsm/ILDAsm parity, and the extended ECMA-335 mutation matrix from #766. It
performs no rewrite generation, no call-graph or transitive reachability
analysis, no runtime loading or execution, and no cross-assembly resolution
beyond the reference rows encoded in the containing module. The next slice
below begins the bounded rewrite work; everything else stays deferred.

### Bound compiled IL page-path overlay (public proof slice)

`combined.paths.compiled-il-bridge.v1` adds in-memory path edges when an
explicitly admitted IL lane is present in a combined index. A Tier1 source
declaration enters the binary graph only through a `bound`, exact
`SourceMetadataIdentityReconciled` fact and one matching retained Tier1 call
source-symbol ID. IL body and call facts must join to their admitted compiled
method by exact fact IDs and matching verified artifact SHA-256. `call` and
`newobj` MethodDef targets join only to one method in the same source index;
assembly-scoped MemberRef targets join only to one exact admitted method across
the combined index using the complete assembly-reference identity, non-generic
type path, member name, and signature. If either method is unbound artifact
context, the exact IL edge is Tier3 review-only and emits a
`CompiledIlArtifactContext` gap. It does not attribute the context DLL to the
source commit or connect it to source SQL evidence. `callvirt` is also a Tier3
review candidate, not a proven dispatch destination. Missing or ambiguous
admitted targets are gaps; unadmitted external assemblies are not inferred as
absent.
An admitted IL call to the exact framework `System.Data.Common.DbDataAdapter.Fill`
MemberRef or to `ExecuteReader`, `ExecuteNonQuery`, or `ExecuteScalar` on a
`System.Data` command type (`DbCommand`, `IDbCommand`, `SqlCommand`,
`OdbcCommand`, or `OleDbCommand`) can terminate a `--to-surface database-api`
path as a Tier3 `compiled-database-api-candidate`. The assembly, type, and
member must all match. This identifies a static database API call only. It
supplies no SQL text, database provider dispatch, source line, or runtime
proof, and it never substitutes for a `sql-query` terminal.

The public `root-generated` test proves that a bound IL walk can cross an
excluded generated bridge to supported SQL evidence while the corresponding
source-only scan remains terminal-free. The `root-crosslanguage` test proves a
C#→VB MemberRef join and an inherited `Open`-initialized field receiver, and
duplicate exact identities fail closed. Run them with:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj \
  --filter 'FullyQualifiedName~Bound_IL_walk|FullyQualifiedName~Generated_designer_bridge_is_visible_but_does_not_invent_a_source_terminal'
```

This overlay does not change the combined database schema or source-only
results. It does not admit binaries on its own, claim runtime reachability, or
solve projectless Web Forms source-to-binary binding without an exact admitted
PDB join. A private page remains
unproven until its exact built assembly, binding receipt, and source identity
are admitted and the page-specific path is observed. Single-index Web Forms
packet compaction does not yet retain the compiled closure; this proof uses a
combined index, as the application review workflow does.

The additional `vb-pdb-projectless` public fixture covers the formerly missing
projectless entry when a *portable* PDB is available. Its projectless VB handler
is compiled by a separate deterministic project, while the source-only combined
path stops before SQL. The bound scan requires the exact source-document
checksum, one PDB method row reconciled to one admitted metadata method, and
visible sequence points contained by one method block. It then traverses a
cross-assembly IL MemberRef and excluded generated bridge to the SQL terminal.
Duplicate source declarations or removal of the checksum join withhold the
entry. Run `dotnet test` with filter
`FullyQualifiedName~Projectless_VB_handler_enters_bound_IL_only_through_exact_PDB_document_and_method`.
This is Tier2 static location evidence, not Tier1 semantic binding or runtime
proof. Other PDB formats require a separately validated source-binding reader.

### IL rewrite evidence (Task 10 second slice)

The second Task 10 slice activates `dotnet.compiled.il-rewrite.v1` and
`dotnet.compiled.il-rewrite-gap.v1` behind the explicit
`--il-rewrite-evidence` flag with ordinal `--il-rewrite-before` and
`--il-rewrite-after` inputs (equal counts required; the CLI rejects unflagged
or unpaired declarations) and `--il-max-rewrite-pairs`. The scanner never
performs or attributes a rewrite: both sides are operator-declared bounded
inputs, admitted under the compiled file-size/text bounds with safe external
locators and raw SHA-256 commitments. The shared compiled-input preflight
rejects native/mixed-mode inputs, netmodules, and multi-module manifests, and
enforces type/member row limits plus a compiled metadata work budget shared
across both sides and all pairs. Pair count is governed by
`--il-max-rewrite-pairs`; metadata work and IL body work have separate budgets.
A file that grows past its byte limit during reading produces a side gap.
Each side must independently pass
the full first-slice dual-reader IL body contract (raw
System.Reflection.Metadata decode first, then Mono.Cecil, then exact
comparison) before any join is attempted. A side that is missing, unreadable,
oversized, malformed, disputed, unsupported, or over-limit withholds the whole
pair behind Tier4 gaps; every side-scoped failure is emitted as its own gap
fact carrying that failing side's `side`, `cause`, and evidence locator, and
outcome summaries retain the exact `side:cause` pairing. No partial edge set
is emitted, positive edges always keep the `managed-il-rewrite-v1` location
kind, and pair outcome labels are exact (`unavailable`, `malformed`,
`disputed`, `mismatched`, `ambiguous`, `unsupported`, `invalid`,
`membership-delta`, or `limit-exhausted`) rather than a generic fallback.
The lane validates the reused body and compiled limits identically to their
owning extractors before any provenance exists, and the omitted-membership
digest commits exactly the identities beyond the retained prefix.

An edge is emitted only when the complete exact assembly-scoped method
identity text occurs exactly once on each side. The edge records both assembly
identities, both module-local tokens (with `tokenRetargeted`), both canonical
body identities and digests, a relationship kind — `unchanged`,
`operand-only-change`, `body-structure-change`,
`operand-and-body-structure-change`, or `instruction-stream-change` — and
`opcodeSequencePreserved`. `operand-only-change` additionally requires every
non-instruction body component (locals, exception regions, max stack,
init-locals) to match, so structural body changes are never mislabeled as
operand-only. Call-site retargets are recorded per ordinal
alignment (both tokens, both target identities, both IL offsets) only when
instruction counts and opcode sequences are exactly equal; the shared
opcode-name digest computed by both readers proves the alignment. Zero or
one-side-only membership emits bounded `IlRewriteMethodBeforeOnly` /
`IlRewriteMethodAfterOnly` gaps (retained identities capped at eight per side
with an omitted-count digest commitment) rather than guessed insertion or
removal edges; more than one candidate on either side emits
`IlRewriteIdentityAmbiguous`; differing assembly identities emit
`IlRewriteAssemblyIdentityMismatch` with no joins. Join work is charged to the
shared `--il-max-work` budget; exhaustion is atomic per pair and emits only
`IlRewriteTotalWorkLimitExceeded` — no partial edges, membership deltas, or
other gap kinds survive a join-phase exhaustion. Requesting the flag without
pairs emits `IlRewritePairUnavailable`; count mismatches emit
`IlRewritePairDeclarationInvalid`; malformed declared paths fail closed to
`IlRewriteSideUnavailable` with cause `IlRewriteSideDeclarationInvalid` and a
privacy-projected locator instead of aborting the scan. Repeated identical
`(before, after)` declarations are not deduplicated: every declared ordinal
keeps its own outcome, and the bounded-input digest — which also commits the
effective `CompiledInputLimits` admission policy alongside the rewrite and
body limits — stays distinct from a single-declaration scan. Rejected blank
or unequal-length declarations also commit the ordered privacy-projected
slots, so changed paths or blank positions cannot share a bounded-input
digest. Execution-receipt scope fingerprints preserve the same declaration
order and blank slots with unambiguous framing.

The lane is otherwise inert: without the flag a scan produces no rewrite
facts, no `ilRewriteProvenance` manifest section, no rewrite known gaps, and
unchanged source, compiled-metadata, PDB, and IL body/call behavior including
declared-but-unused pair paths. The manifest, execution receipt, and report
gain `il-rewrite-provenance.v1` with generator SHA-256, canonical
bounded-input SHA-256, effective limits, and per-pair outcomes; the digest
participates in `scanId`. Outcomes never contain raw paths; external inputs
use the established privacy-projected `__external__/<role>/` locators, and the
local-only visibility contract is unchanged.

Mono.Cecil is used only to generate deterministic synthetic mutations in the
public test suite (constant operand change, inserted member that renumbers
MethodDef tokens, rewired call target, duplicated identity, renamed
assembly); the scanner itself only verifies. Identical before/after inputs
must prove every body `unchanged` with zero gaps. Run the focused lane with:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj   --no-restore --filter FullyQualifiedName~IlRewriteEvidenceExtractorTests
```

For a positive CLI scan, pass an explicit pair:

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- scan   --repo samples/compiled-dotnet-evidence/csharp   --out /tmp/tracemap-ilrewrite-scan   --il-rewrite-evidence   --il-rewrite-before "<before.dll>"   --il-rewrite-after "<after.dll>"
```

Repeat scans must produce byte-identical `facts.ndjson` and `report.md`,
identical `ilRewriteProvenance` in the manifest and execution receipt, and
matching `dotnet.compiled.il-rewrite*` rows in `index.sqlite`. The fixture
catalog records stable rewrite case IDs under `ilRewriteCases` in
`samples/compiled-dotnet-evidence/fixture-cases.json` schema v5, covering
same-opcode operand changes, token retargeting, call retargeting, unchanged
bodies, duplicate identity, hostile malformed sides, reader disagreement, and
budget exhaustion.

This slice explicitly defers and makes no claim about: rewritten PDB offsets
and sequence-point validity after a rewrite, ILAsm/ILDAsm parity,
evaluation-stack-sensitive rewrites, netmodules, type forwarding, duplicate
assembly identities, insertion/removal relationships, the extended ECMA-335
mutation matrix from #766, and Task 11's legacy Windows, `dotnetperf`, and
C++/CLI lanes. It performs no rewrite generation by the scanner, no semantic
equivalence or behavior-preservation conclusion, no runtime loading or
execution, and no cross-assembly resolution beyond the rows encoded in each
containing module.

### Messy .NET workspace regression

Public-safe synthetic fixtures under `samples/messy-dotnet-workspace/`
reproduce the workspace shapes observed in real Web Forms/.NET scans without
copying any private source, names, paths, or artifacts. Seventeen roots are
scanned independently: `root-alpha` (C# Web Forms site with a twelve-call-edge deep
chain ending in an ADO.NET-style SQL terminal at graph distance 14, a
three-node cycle plus a self-cycle with its own handler, ten same-name
`Process`/`Core` members in one file, and two overloads across two uncertain
interface receiver implementations), `root-beta` (a second C# root reusing those simple
names), `vb-projectless` (loose VB files with no `.vbproj`/`.sln`),
`root-generated` (a designer bridge and bound compiled/PDB evidence), and
`root-crosslanguage` (a buildable C#→VB→F# project graph), and
`vb-compound-pages` (three projectless VB Web Forms pages with repeated
`Process` method names, deeper calls, and zero/two/one supported SQL terminals),
`vb-split-web` plus `vb-split-backend` (the same page/route shape scanned
as independent web and backend roots before index combine), and
`vb-init-web`, `vb-init-backend`, `vb-init-duplicate`, plus
`vb-init-service-duplicate` (an inline constructor side-effect path and two
duplicate-type negative controls), plus `vb-qualified-init-web`,
`vb-qualified-init-backend`, and `vb-qualified-ambiguous-web` (explicit-import
constructor resolution, a same-simple-name SQL decoy, and fail-closed
competing imports), plus `vb-review-constructor`,
`vb-review-semantic`, and `vb-review-projectless` (nested generic type identity,
parenthesized inline creation, namespace rejection, and compiler-rejected
constructor fallback), plus `vb-init-single` (the dropdown Init handler and
constructor-side-effect backend in one projectless source index), and
`root-route-reconvergence` (two same-named methods in separate classes in
one file, two call levels, one shared SQL terminal).

The stable case catalog is `samples/messy-dotnet-workspace/case-catalog.json`
(schema `messy-workspace-case-catalog.v1`). Cases are marked `implemented` or
`deferred`; implemented means the fixture and its asserted outcome are pinned,
not that every attempted join succeeds. The cross-language case explicitly
records a C# syntax downgrade and unsupported F# source ownership. The
source→metadata→IL/PDB case proves one exact compiled handler join but does
not close #766's rewritten-PDB or ILAsm/ILDAsm parity work.

The compound-page regression covers the bounded single-index input reader as
well as the graph: newly discovered projectless VB syntax calls must admit
their downstream method bodies to a fixed point within the work/frontier/fact
limits. Same-name method declarations outside admitted caller/receiver/base
types must not spend those limits, while a name must be reconsidered when a
new receiver type appears in a later wave. Depths 8 and 10, plus a separately
combined two-root packet, must
return the same two/zero/one terminal inventories for the three pages,
including unqualified and self-qualified VB hops. An
interrupted input closure must report an explicit
Tier4 graph-input limit, never a clean no-terminal conclusion. Application-specific acceptance remains unverified.

The split-root regression additionally requires one exact page-to-backend
receiver bridge per page and complete two/zero/one terminal inventories after
combining the independent projectless VB scans. It currently passes. Application-specific receiver and call shapes require independent validation.

The dropdown Init case demonstrates one such missing shape: an inline
`New SyntheticDataAccess().MyList` object creation in a `For Each` was
retained, and the constructor independently reached a SQL operation, but
there was no edge between them. The explicit, unique type-and-arity
constructor bridge now retains that static side-effect path. The constructor
then calls a service through another inline `New`, and the service forwards
through two typed fields to the ADO.NET operation. The syntax extractor retains
the exact inline-created receiver type for that second hop; duplicate
constructor or service types in another root produce Tier4 ambiguity gaps.
The same-index fixture also declares an uncalled same-name method on the
containing data-access class with its own SQL operation. The inline receiver
must not acquire an implicit `Me` bridge to that decoy terminal.
This does not prove property value flow, collection contents, runtime SQL
execution, or that any private page improved.

The constructor-review case requires exact qualified type identity and preserves
nested types after balanced generic clauses. An unqualified same-simple-name
declaration in another namespace yields a Tier4 gap rather than a guessed
bridge. A compiler-rejected constructor fallback from a semantic project does
not become a projectless syntax bridge when another root supplies a constructor.
Parenthesized direct `New` receivers remain explicit syntax evidence; factories
and arbitrary member chains remain unproven. The static HTML explorer accepts
both constructor and receiver bridge hops as ordinary paths-report evidence.
The single-index dropdown variant verifies that compact packet admission
retains the matching constructor declaration and body before graph bridging;
the split-root combined-index result alone cannot establish that behavior.

The shared-terminal route case pins the distinction between terminal identity
and bounded path detail. A handler with two routes to one terminal yields two
event-chain rows when both fit the configured work/path/depth limits, but one
distinct supported-terminal identity. With a one-path budget, the terminal
inventory remains complete while path-detail truncation is explicit. This
recovers the alternate route rows hidden by the shortest-witness-only packet
change; it does not prove private page counts or runtime execution.

Pinned behaviors, asserted per catalog case id and pipeline stage
(extraction, combining, reconciliation, traversal) by
`MessyWorkspaceRegressionTests`:

- Deep chain: at `--max-depth 12` path enumeration truncates with the
  `depth` reason while the terminal inventory stays complete with minimum
  terminal distance 14 and identical boundary identity sets at depths 12 and
  16 — no false absence from depth truncation. At depth 10 the distance-14
  terminal falls outside the depth-bounded retained closure; the observation
  scopes its completeness claim to the retained graph and invents nothing.
- Cycles: the three-node cycle and the self-recursive branch each get their
  own handler chain; both terminate, record `cycle` truncation honestly,
  inventory zero terminals, and surface an explicit
  `DownstreamWithoutSupportedTerminal` gap scoped to their own binding.
- Same-name members: ten container-distinct Tier1 identities, no semantic
  edge crossing engines, each boundary supporting exactly its own engine's
  terminal fact and class line range with distinct tables and query shape
  hashes; the handler inventories exactly ten distinct terminal witnesses
  with no cross-joined evidence.
- Interface overloads and uncertain receiver: exact int/string call identities
  survive relationship projection into the combined graph; two implementations
  per overload produce four distinct terminal witnesses. The Web Forms packet
  labels all four candidate boundaries `NeedsReviewStaticPath` and does not
  claim a selected runtime receiver.
- Merged roots: combine preserves the union of sources, facts, and symbols
  with per-source namespacing, no symbol deduplication, and no identity that
  blends namespaces; every terminal stays attributed to its own source label
  (15 alpha, 1 beta, 1 vb); the merged dependency report lists all three
  labeled sources. Call edges are compared to the original scans as exact
  (label, caller, callee) tuples, and terminals as exact (label, original fact
  id, source symbol, table name) tuples, including multiplicity. The Web Forms
  packet stays single-page-source by design
  (`WebFormsModernizationPrimarySourceAmbiguous` for multi-page-source
  combined indexes), so cross-source attribution is asserted over the merged
  index directly.
- Projectless VB: `Level3SyntaxAnalysis` with the fail-closed
  `NoVisualBasicProjectOrSolution` and per-file `SemanticAnalysisUnavailable`
  Tier4 gaps, a Tier3 `vb.syntax.database-operation.v1` terminal, and a
  handler chain that reaches its `sql-query` boundary. No blocker exists for
  projectless VB in ordinary CI.
- Generated bridge: the source handler's semantic call into a designer member
  is retained, but the excluded generated body does not create a false SQL
  terminal. The packet reports zero reachable source terminals and an explicit
  downstream gap.
- C#→VB→F#: all three public projects build; the C# source hop currently falls
  back to Tier3 syntax with a compilation diagnostic, while the VB→F# call
  is Tier1 semantic. The F# method is present in admitted compiled metadata,
  but its source join emits `SourceMetadataReconciliationUnsupportedLanguage`.
  No complete cross-language source traversal is claimed.
- Source→metadata→IL/PDB: a bound public build of the generated-root handler
  has one exact source-to-compiled identity. The same compiled fact owns an
  operand-aware IL body, a portable-PDB method relationship, and a sequence
  point. This is not rewritten-PDB offset validity or independent ILAsm parity.
- Determinism: repeat CLI scans of each root produce byte-identical
  `facts.ndjson`.

Each implemented case also checks the catalog's expected rules, tiers, and
positive gap expectations against its produced evidence. The merged-roots case
checks preserved Tier1 callgraph evidence; it does not claim to exercise the
cross-source symbol-reconciliation rule.

Run the focused lane with:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj   --no-restore --filter FullyQualifiedName~MessyWorkspaceRegressionTests
```

The slice adds no new derived machine-readable artifact, so generator and
bounded-input hash pinning stay with the existing manifest provenance; the
catalog's `artifactPinning` contract records this decision. This slice does
not complete Task 10: the remaining #766 ILAsm/rewritten-PDB matrix and
Task 11's private Windows/`dotnetperf` lane stay out of scope.

### IL rewrite PDB evidence (Task 10 fourth slice)

The bounded rewrite-PDB lane activates `dotnet.compiled.il-rewrite-pdb.v1`
and `dotnet.compiled.il-rewrite-pdb-gap.v1` behind the explicit
`--il-rewrite-pdb-evidence` flag, which requires `--il-rewrite-evidence` and
ordinal `--il-rewrite-pdb-before`/`--il-rewrite-pdb-after` declarations that
must align with the declared assembly pairs. The lane is inert without the
flag: no `ilRewritePdbProvenance` manifest section, no rewrite-PDB facts or
known gaps, and no receipt provenance. The CLI additionally rejects declared
PDB lists without the flag, so the inertness pin — an identical scan
identity, rewrite digest, and fact bytes between a disabled-lane scan and one
that carries the unflagged declarations — is asserted through the
`ScanOptions` API in the focused suite, not through a CLI invocation.

Each declared PDB side must bind its own paired assembly through the exact
portable content GUID/stamp against the re-read and re-hashed assembly's PE
CodeView entries; duplicate matching entries, cross-side matches, and changed
or unreadable matched assemblies fail closed. Both PDB sides must
independently satisfy the standalone PDB dual-reader contract
(System.Reflection.Metadata method/sequence-point observations cross-checked
against Mono.Cecil shape counts), every PDB method row must correspond to a
dual-reader-proven body on its own side, and every sequence-point IL offset
must fall inside that body's proven extent. Only fully proven pairs emit
per-method `ManagedIlRewritePdbObserved` relationships recording the original
and rewritten member identity, both body identities and digests, both PDB
method identities and content ids, per-side sequence-point digests, and an
exact offset classification: `sequence-point-offsets-unchanged` when the
ordered IL offset vectors are equal, `sequence-point-offsets-changed`
otherwise. The classification compares IL offset vectors only; lines,
columns, documents, and hidden flags are committed by per-side digests and
never imply preserved or correct debugging behavior, behavioral equivalence,
source ownership, or rewrite attribution. Methods whose debug information
exists on exactly one side emit a bounded
`IlRewritePdbMethodDebugInformationAbsent` gap with a retained identity
prefix and omitted-identity digest; methods with no debug information on
either side emit nothing, mirroring the bodyless-method structural
observation.

The public synthetic matrix lives in
`samples/compiled-dotnet-evidence/fixture-cases.json`
(`compiled-dotnet-fixture-cases.v6`, `ilRewritePdbCases`): the deterministic
compiler-produced `CompiledEvidence.CSharp` pair is the before side, and
Mono.Cecil 0.11.6 — reading and writing portable PDBs, never used as the
sole oracle — generates the after side inside the test suite. The matrix
proves operand-only rewrites with stable instruction offsets (every
relationship offsets-unchanged), IL insertions that shift later offsets
(exactly one offsets-changed plus unaffected methods unchanged),
byte-identical pairs, a missing after PDB, a content-identity mismatch
without cross-side re-binding, a stripped one-side debug-information delta,
truncated and native-Windows PDB sides, an unavailable parent rewrite pair,
budget exhaustion, and declaration validation. Windows-native PDBs remain
unsupported on every host
(`WindowsPdbRequiresWindows`/`WindowsPdbIndependentReaderUnavailable`).

Pinned local commands:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter FullyQualifiedName~IlRewritePdbEvidenceExtractorTests
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter "FullyQualifiedName~IlRewritePdbEvidenceExtractorTests|FullyQualifiedName~IlRewriteEvidenceExtractorTests|FullyQualifiedName~PortablePdbExtractorTests|FullyQualifiedName~IlBodyEvidenceExtractorTests|FullyQualifiedName~ManagedMetadataExtractorTests"
tracemap scan --repo samples/compiled-dotnet-evidence/csharp --out <out> \
  --il-rewrite-evidence --il-rewrite-before <before.dll> --il-rewrite-after <after.dll> \
  --il-rewrite-pdb-evidence --il-rewrite-pdb-before <before.pdb> --il-rewrite-pdb-after <after.pdb>
python3 scripts/validate-adapter-artifacts.py <out>
```

ILAsm/ILDAsm parity was assessed on 2026-09-22 and is deferred with exact
prerequisites recorded in the fixture catalog
(`ILRWPDB-ILASM-PARITY-012`): the tools were absent from PATH, the .NET SDK
10.0.201 installation, and the NuGet cache on the assessment host, Homebrew
bottles mono 6.14.1 but it was not installed, and ordinary CI provides no
pinned ILAsm toolchain. No ILAsm or ILDAsm parity claim is made by any test
in this slice, and embedded portable PDBs remain unclaimed
(`ILRWPDB-EMBEDDED-PORTABLE-013`). This slice does not complete Task 10: the
remaining #766 evaluation-stack-sensitive rewrites, netmodules, type
forwarding, duplicate assembly identities, insertion/removal relationship
edges, the extended ECMA-335 mutation matrix, and ILAsm parity stay open, and
Task 11's private Windows/`dotnetperf` lane remains separate.

### Control-flow and exception-handling rewrite suite (Task 10 fifth slice)

The public ECMA-335 control-flow/exception-handling rewrite matrix extends
the `dotnet.compiled.il-rewrite.v1` and `dotnet.compiled.il-rewrite-gap.v1`
coverage without changing either rule's join, admission, or classification
behavior. The before side of every pair is the deterministic
compiler-produced fixture assembly
`samples/compiled-dotnet-evidence/csharp/bin/Debug/net10.0/CompiledEvidence.CSharp.ControlFlow.dll`
(built from `IlRewriteControlFlowShapes.cs` with `Deterministic=true`); the
after sides are deterministic Mono.Cecil 0.11.6 mutations or bounded
single-byte patches produced inside the public test suite
(`IlRewriteControlFlowEvidenceExtractorTests`), never hand-written binaries.
Both sides still pass through the dual-reader IL body contract
(System.Reflection.Metadata first, Mono.Cecil second, disagreement fails
closed), so Cecil is never the sole oracle.

Covered shapes (`samples/compiled-dotnet-evidence/fixture-cases.json` schema
v7, `ilRewriteCases`):

- `CS-ILRW-CFLOW-010` branch retarget: a for-loop's forward branch operand
  changes to a different in-range instruction boundary; classified
  `operand-only-change` with the opcode stream preserved.
- `CS-ILRW-CFLOW-011` switch jump-table permutation: the five-target `switch`
  vector reorders; classified `operand-only-change` (the fixed-size table
  keeps every offset stable).
- `CS-ILRW-CFLOW-012` leave retarget: a try-region `leave.s` retargets to the
  post-region code; classified `operand-only-change`.
- `CS-ILRW-CFLOW-013` nested exception-region rebinding: the inner catch's
  try start rebinds to the outer finally's try start (regions stay properly
  nested); classified `body-structure-change` with identical instructions.
- `CS-ILRW-CFLOW-014` handler-kind change: the nested catch becomes a fault
  handler with the catch-type token removed; classified
  `body-structure-change`.
- `CS-ILRW-CFLOW-015` max-stack-only header change: a byte patch bumps the
  recorded max-stack in the fat method-body header; classified
  `body-structure-change` with every other component identical.
- `CS-ILRW-CFLOW-016`/`017` evaluation-stack-sensitive rewrites: an inserted
  `dup`/`pop` pair (transiently deeper, net stack-neutral) and an inserted
  constant/`add` sequence (depth-profile reshaping) both classify as
  `instruction-stream-change` with `opcodeSequencePreserved=false`, no
  per-instruction claim, and no runtime-equivalence or stack-neutrality
  conclusion.
- `ILRW-CFLOW-HOSTILE-018`/`019` bounded malformed operands: a patched short
  branch delta pushing the target past the body extent and a patched
  `switch` count overrunning the jump table each withhold the whole pair as
  an `IlRewriteMalformedInput` Tier4 gap.
- `ILRW-CFLOW-LIMIT-020` exception-region limit: an
  `IlBodyLimits(MaxExceptionRegionsPerBody: 1)` scan over the fixture fails
  closed per side with `IlRewriteExceptionRegionLimitExceeded`.

Every rewrite fact carries `ilRewriteGeneratorSha256` (SHA-256 of the exact
extractor assembly) and `ilRewriteBoundedInputSha256` (canonical digest over
the schema, policy, generator, extractor identities, effective limits,
declared pairs, and per-pair outcomes), pinned by test along with the rule
ID, tier, limitation text, and extractor version. Repeat scans of the same
declared pair are byte-identical in `facts.ndjson` and `report.md`, the
manifest differs only in `scannedAt`, and no artifact contains a local
absolute path. The plain `samples/modern-sample` source scan is unchanged:
`Level1SemanticAnalysis` with a null `ilRewriteProvenance` when the lane is
not declared.

Pinned local validation on 2026-09-22 (macOS): focused
`IlRewriteControlFlowEvidenceExtractorTests` 16/16; combined compiled-lane
filter (rewrite PDB, rewrite, PDB, IL body, managed metadata,
source/metadata reconciliation) 221/221; full `dotnet test
src/dotnet/TraceMap.sln` 2,190/2,190 with zero failed/skipped and zero build
warnings; two repeat CLI scans of a branch-retarget pair produced 434 facts
with 7 `dotnet.compiled.il-rewrite.v1` rows (one `operand-only-change`, six
`unchanged`), zero gap rows, and byte-identical artifacts;
`scripts/validate-adapter-artifacts.py`, `scripts/check-private-paths.sh`,
`node scripts/kiro-review.mjs --self-test`, and `git diff --check` all
passed. The suite runs in ordinary CI with no ILAsm/ILDAsm dependency: all
mutations are Cecil-based or single-byte patches that index into the PE
byte array directly, so they are host-endianness independent.

ILAsm/ILDAsm parity was re-assessed on 2026-09-22 and remains deferred with
the slice-4 prerequisites (`ILRWPDB-ILASM-PARITY-012`): neither tool is on
PATH, present in the .NET SDK 10.0.201 installation, or installed via
Homebrew (mono is not installed), and no pinned ILAsm toolchain exists in
ordinary CI. Ordinary CI must not depend on an unpinned ILAsm/ILDAsm
installation; a pinned Windows SDK/Visual Studio `ilasm.exe`+`ildasm.exe`
lane or a pinned mono/dotnet-runtime ILAsm build plus an independent
disassembly oracle is the separately documented prerequisite. This slice
does not complete Task 10: the remaining #766 scope (member/type token,
constant, string, signature, generic, custom-modifier, function-pointer/
`calli`, property/event-accessor shapes, netmodules, type forwarding,
duplicate assembly identities, insertion/removal edges, embedded portable
PDBs, the extended mutation matrix, and ILAsm parity) stays open, and Task
11's private Windows/`dotnetperf` lane remains separate.

### Metadata operands and member shapes (Task 10 sixth slice)

The public compiler fixture `CompiledEvidence.CSharp.MemberShapes` plus bounded
Mono.Cecil mutations exercises case IDs `CS-ILRW-MEMBER-TOKEN-021` through
`CS-ILRW-CALLI-VARARG-BOUNDARY-032` in `fixture-cases.json` schema v8. A separate
compiler variant `CompiledEvidence.CSharp.VarArgCall` pins
`CS-ILRW-VARARG-CALL-028`. No fixture loads or executes an after
assembly. The scanner reports static, exact assembly/module and full
method-signature relationships; it does not attribute the rewrite.

`InlineField`, `InlineTok`, and `InlineSig` require the independent
System.Reflection.Metadata reader to validate the referenced row kind and
decode its signature before the Cecil body is admitted. Field and general
token operands bind the full decoded type/member identity as well as the
module-local row number; a field signature change at the same row changes
the body digest. `calli` standalone
signatures preserve calling-convention number, `hasThis`, `explicitThis`,
required-parameter count, return type, and parameter types in the canonical body operand and call-site
retarget fact, cross-checked by both readers. The compiler fixture supplies MethodSpec, TypeSpec, generic
type/method, function pointer, property/event, accessor, and vararg
declaration shapes. Same-opcode field, InlineTok member, TypeSpec,
MethodSpec, and `calli` convention changes are paired with exact unchanged
method identities. A compiler-produced vararg MemberRef call with a
MethodDef parent retains its required-parameter boundary in its full static
signature after both readers agree. A vararg `calli` sentinel-only boundary
change keeps its token and parameter types but changes the body identity.
Corrupted field/signature token row IDs
withhold the entire pair as `IlRewriteMalformedInput`; a reserved `calli`
calling convention withholds the pair as a malformed signature gap.

Required and optional custom modifiers alter complete method signatures,
so the pair reports explicit before-only and after-only memberships. The
same relationship represents an inserted and removed MethodDef in one
pair. Property and event metadata accessor handles are independently checked
with System.Reflection.Metadata on both sides of getter and adder body
mutations. These are declaration and body observations, not event delivery
or runtime behavior claims.

The focused suite is
`dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj
--filter FullyQualifiedName~IlRewriteMemberShapeEvidenceExtractorTests`.
Ordinary `local-distribution-validation.yml` runs it on Windows, Ubuntu,
and macOS using the SDK compiler and Mono.Cecil only; ILAsm/ILDAsm remains
outside ordinary CI. Each emitted rewrite fact retains the exact generator
SHA-256 and privacy-projected bounded-input SHA-256, with rule ID, tier,
limitations, and a corresponding stable public fixture case ID.

### Public ECMA-335 rewrite integration matrix (Task 10, #766)

The ordinary CI subset runs `IlRewriteAssemblyTopologyTests`,
`IlRewriteEmbeddedPdbTests`, and `IlRewritePublicIntegrationTests` on Linux,
macOS, and Windows through `local-distribution-validation.yml`. The separate
PR and manual `compiled-dotnet-extended-validation.yml` lane runs those tests together with
all prior public rewrite, control-flow, member-shape, and rewrite-PDB suites.
Its Windows job discovers `ilasm.exe` and `ildasm.exe` by absolute path and
records file versions and help output. Discovery is evidence, not parity.
The extended lane uses only synthetic public fixtures and has no private
`dotnetperf`, Web Forms, or C++/CLI input.

Local commands for the bounded and extended public lanes are:

```bash
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~IlRewriteAssemblyTopologyTests|FullyQualifiedName~IlRewriteEmbeddedPdbTests|FullyQualifiedName~IlRewritePublicIntegrationTests'
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~IlRewriteEvidenceExtractorTests|FullyQualifiedName~IlRewriteControlFlowEvidenceExtractorTests|FullyQualifiedName~IlRewriteMemberShapeEvidenceExtractorTests|FullyQualifiedName~IlRewritePdbEvidenceExtractorTests|FullyQualifiedName~IlRewriteAssemblyTopologyTests|FullyQualifiedName~IlRewriteEmbeddedPdbTests|FullyQualifiedName~IlRewritePublicIntegrationTests'
tracemap scan --repo <public-fixture-repo> --out <out> --il-rewrite-evidence --il-rewrite-before <before.dll> --il-rewrite-after <after.dll> --il-rewrite-pdb-evidence --il-rewrite-pdb-before <before-embedded.dll> --il-rewrite-pdb-after <after-embedded.dll>
```

The embedded PDB declarations name assembly carriers, not extracted private
`.pdb` files. Each carrier must be byte-identical to its paired declared
assembly. On Windows, discover candidate tools and their exact file versions
before invoking them:

```powershell
Get-ChildItem "$env:WINDIR\Microsoft.NET\Framework64","$env:WINDIR\Microsoft.NET\Framework",'C:\Program Files\Microsoft SDKs','C:\Program Files (x86)\Microsoft SDKs','C:\Program Files (x86)\Windows Kits','C:\Program Files\Microsoft Visual Studio' -Recurse -File -Include ilasm.exe,ildasm.exe -ErrorAction SilentlyContinue | Select-Object FullName,@{N='Version';E={$_.VersionInfo.FileVersion}}
& '<discovered-absolute-ilasm.exe>' /?
& '<discovered-absolute-ildasm.exe>' /?
```

| #766 requirement | Public case or explicit gap | Admission limit |
| --- | --- | --- |
| Branch, `switch`, `leave`, nested exception/filter/finally/fault regions, locals, max stack, and stack-sensitive edits | `CS-ILRW-CFLOW-010`–`020` and existing IL body/rewrite suites | Static body relationship; no behavioral equivalence claim. |
| Member/type tokens, strings, constants, signatures, generics, custom modifiers, function pointers/`calli`, properties/events/accessors | `CS-ILRW-MEMBER-TOKEN-021`–`CS-ILRW-CALLI-VARARG-BOUNDARY-032` and earlier operand cases | Complete assembly/module/member signatures and operands require SRM/Cecil agreement. |
| Netmodules and metadata-bearing multi-module manifests | `ILRW-TOPO-001` and `002`: `IlRewriteUnsupportedShape` | Secondary modules are not loaded or inferred. |
| Type forwarding and exported-type work limits | `ILRW-TOPO-003`: `TypeForwardingManagedAssemblyUnsupported`; `006`: `IlRewriteTotalWorkLimitExceeded` | Forwarded targets are not resolved or joined; every exported-type row is charged before traversal. |
| Duplicate assembly/member identities | `ILRW-TOPO-004` ambiguity gap; `005` proves ordinal pair isolation | No first-candidate or cross-pair join. |
| Portable PDB document/method/sequence-point identity and rewritten offsets | Existing portable and rewrite-PDB suites plus `ILRWPDB-EMBEDDED-PORTABLE-013` | Offset classifications and hashes do not prove debug behavior. |
| Missing, mismatched, or over-limit debug evidence | `ILRWPDB-EMBEDDED-MISSING-014`, `MISMATCH-015`, and `TEXT-LIMIT-016`, plus existing PDB binding and reader-disagreement gaps | Withhold the disputed PDB relationship while retaining independent parent IL evidence; the rewrite-PDB locator limit applies independently. |
| Windows-native PDB | Existing `CS-ILRWPDB-WINDOWS-009` unsupported gap | Requires an independent Windows PDB reader before admission. |
| Same opcodes, different operands; token retargets and one-sided members | `CS-ILRW-OPERAND-001`, token/member cases, and SRM raw-IL/runtime integration case | Operand-insensitive hashes are non-unique heuristics; no identity edge from them. |
| Valid, invalid, and hostile bounded PE/metadata shapes | Existing malformed/limit cases and topology unsupported/ambiguous cases | Reader disagreement withholds the entire disputed relationship. |
| ILAsm/ILDAsm parity | `ILASM-PARITY-TOOLS-001`, `CFLOW-002`, `EH-003`, `MEMBER-004`, and `MUTATE-005` are proven in the extended Windows lane; `ILASM-PARITY-PDB-006` records the typed PDB-oracle gap | Parity is proven only for the public fixture matrix on the pinned .NET Framework 4.8 ILAsm + Windows SDK NETFX ILDAsm toolchain, with ILDAsm as the independent oracle; sequence-point parity stays unclaimed until a work-machine ILDAsm observes portable PDBs and the recorded receipt matches; no general equivalence claim. |

Each new positive assertion and gap uses the existing rule ID and evidence
tier, complete assembly/module/member signature where applicable, locations,
extractor version, documented limitation, exact extractor generator SHA-256,
and privacy-projected bounded-input SHA-256. The fixture catalog binds stable
case IDs to expected outcomes. SRM reads the admitted PE/PDB independently of
Mono.Cecil; a disagreement never votes in a relationship. The sole runtime
corroboration invokes a synthetic parameterless constant method in a
collectible load context after static admission; it proves only the observed
return values of that one fixture.

On the 2026-09-22 macOS arm64 host, .NET SDK `10.0.302` is installed, but
`ilasm`, `ildasm`, and `mono` are absent from PATH and the checked SDK,
Homebrew, and local .NET locations. `brew info mono` offered version `6.14.1`
but it was not installed. An available bottle does not pin an independent
disassembly oracle or prove parity. The PR #782 Windows 2025 VS2026 runner
discovery on 2026-09-22 found `ildasm.exe` 4.8.3928.0 in both x86 and x64
directories under `C:\Program Files (x86)\Microsoft SDKs\Windows\v10.0A\bin\NETFX
4.8 Tools` and `NETFX 4.8.1 Tools`; `ilasm.exe` was unavailable in the
searched SDK, Visual Studio, and PATH locations. The exact discovery command
is in `.github/workflows/compiled-dotnet-extended-validation.yml`; the runner
log is https://github.com/joefeser/tracemap/actions/runs/35782144244/job/106929998051.
The smallest remaining Windows action is to identify or install a pinned
`ilasm.exe` compatible with the discovered `ildasm.exe`, then execute
the same public before/after matrix through assembly and disassembly. Record
exact invocation commands, independently compare IL operands, offsets, and
PDB sequence points to SRM and TraceMap, and leave a typed gap for any
unavailable or disagreeing shape. Task 10 stays open until that evidence
exists; Task 11's private work-machine lane is separate.

### Public ILAsm/ILDAsm parity gate (Task 10, #766)

The missing prerequisite was the search scope, not the tool: `ILAsm.exe`
ships with the .NET Framework runtime itself under
`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\` (and the x86 `Framework`
twin), which the PR #782 discovery never searched. The extended lane's
discovery step searches, in order: the .NET Framework `Framework64`/
`Framework` runtime directories, the Windows SDK `Microsoft SDKs` NETFX
4.8/4.8.1 Tools directories (x64 first), Windows Kits, Visual Studio, and
PATH; it then selects one ILAsm and one ILDAsm by that same order and hands
their absolute paths to the test process through
`TRACEMAP_PARITY_ILASM`/`TRACEMAP_PARITY_ILDASM`. The in-test discovery consumes
and re-validates that handoff first, then its own ordered candidates
(runtime directories, NETFX tools, PATH). Both tools are pinned by absolute
path with a recorded `4.8.`-prefixed file version AND a non-empty product
version, plus the runner image identity (`ImageOS`, `ImageVersion`,
architecture); a discovery hit without either version, or either pinned
tool failing its own `/?`, fails the case rather than passing silently.

The parity matrix runs only on the extended Windows lane
(`compiled-dotnet-extended-validation.yml`, `public-mutation-matrix
(windows-latest)`) through `IlAsmIldasmParityGateTests`; ordinary CI never
depends on ILAsm or ILDAsm. ILDAsm `/out=... /nobar` text and an ILAsm
`/dll /nologo /output=...` round trip are the independent oracles, parsed by
the test-local `IlDasmTextParser` (whose own tests run on every OS); Mono.Cecil
is never the parity oracle because it is one of TraceMap's two internal
readers.

The canonical comparison retains complete method declarations (including
calling conventions, generic constraints and custom modifiers), local
signatures and initialization, and wrapped instruction operands. Quoted
literal whitespace stays significant. Exception ends already observed at an
instruction boundary are never extended to the method end; sibling handlers
share their protected range, and lexical-scope braces do not close EH blocks.
Parser regressions cover offsets beyond `0xffff` and reject unsupported
offset-form EH clauses, malformed `.line` directives and incomplete switches.
This remains a parser for the bounded public fixtures, not a general ILAsm
grammar or an ECMA-335 verifier.

The six catalog cases live in `fixture-cases.json` schema v9
(`ilasmParityCases`):

- `ILASM-PARITY-TOOLS-001` — pinned discovery, versions, and invocability.
  Observed on the `win25-vs2026` runner image `20260907.229.1` (AMD64):
  `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\ilasm.exe` file version
  `4.8.9221.0` (built by `NET481REL1LAST_25H2`) and
  `C:\Program Files (x86)\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8.1
  Tools\x64\ildasm.exe` file version `4.8.3928.0` (built by `NET48REL1`).
- `ILASM-PARITY-CFLOW-002` — the control-flow fixture round trips through
  ILDAsm → ILAsm → ILDAsm with identical canonical member bodies, and the
  bound before/after scan joins every method (branches, the dense switch
  table, leave targets, nested exception regions) as `unchanged` with
  `tokenRetargeted=false`, zero gaps, and instruction, local, max-stack,
  and call-offset counts equal to the ILDAsm observation on both sides.
- `ILASM-PARITY-EH-003` — nested try regions, catch/fault handler kinds and
  catch type identities, leave targets, and the dense switch keep identical
  canonical exception-clause structure on instruction boundaries, with
  ILDAsm clause counts equal to TraceMap exception-region counts on both
  sides. The parser also retains filter start offsets when present.
- `ILASM-PARITY-MEMBER-004` — the member-shape fixture's generic method
  specifications, `ldtoken` type tokens, `calli` standalone signatures,
  static field operands, explicit `modopt` parameters and `modreq` returns,
  accessors, and vararg
  declarations round trip with every symbolic operand preserved verbatim in
  the canonical ILDAsm body. ILAsm renumbers raw module-local reference rows
  on re-emission (observed for cross-assembly MemberRefs), and TraceMap's
  operand-aware digests commit raw tokens by documented contract, so those
  methods classify exactly `operand-only-change` with every call-retarget
  identity preserved; constructors are joined under their own
  `constructor:` identity kind.
  The modifier-bearing input is constructed before disassembly: C#'s
  non-virtual `in int` alone does not supply a custom-modifier signature.
  A platform-neutral test checks fixture construction; only the Windows
  ILDAsm observation establishes independent modifier preservation.
- `ILASM-PARITY-MUTATE-005` — the branch-retarget, handler-kind, and
  stack-neutral insertion mutations keep their exact TraceMap relationship
  classification when the mutated after side passes through the independent
  round trip first, with identical canonical method bodies, not whole-file
  normalized disassembly, for the raw and round-tripped after sides.
- `ILASM-PARITY-PDB-006` — **deferred (Tier4Unknown)**. The non-hidden sequence points of an embedded
  portable PDB fixture, observed independently via ILDAsm's documented
  `/linenum` switch with the extracted PDB adjacent to the carrier copy,
  must equal TraceMap's declared sequence-point tuples (offset, start/end
  line, start/end column). ILDAsm 4.8.3928.0 has no `/pdbpath` option, and
  on 2026-09-23 the hosted `win25-vs2026` ILDAsm accepted `/linenum`,
  disassembled the carrier, and emitted no `.line` directives for the
  adjacent extracted portable PDB: the typed oracle-availability gap is
  recorded as `IldasmPortablePdbLineOracleUnavailable` in the fixture catalog,
  with the precise work-machine command and expected receipt and
  no PDB parity is claimed. Hidden (`0xfeefee`) points are outside the
  claim either way. Closing this one prerequisite requires a Windows work
  machine whose ILDAsm symbol reader observes portable PDBs (for example a
  Visual Studio/SDK ILDAsm bound to a portable-PDB-capable diasymreader)
  and the same tuple comparison, or an equally independent documented
  oracle; Task 10's checkbox stays open on exactly that gap.

Every round-trip leg scans a bound compiled-input pair (binding receipt over
a temporary git fixture repository) with both `il-body` and `il-rewrite`
evidence, so the compared facts retain the exact generator SHA-256 and
privacy-projected bounded-input SHA-256, rule IDs, tiers, locations, and
limitations of the underlying rules. A repeat scan must be byte-identical.
The parity claim is bounded to these public fixtures, that pinned 4.8
toolchain, and those observations; it is not a general IL equivalence,
execution, or debug-behavior claim. The green exact-head run is
https://github.com/joefeser/tracemap/actions/runs/35802803285/job/106996742841
(Windows, all eight gate tests and seven parser tests passed; Ubuntu and
macOS lanes green; ordinary lanes including all three package-smoke jobs
green). Task 10's checkbox stays open on the single PDB-prerequisite gap
above.

### Public projectless Web Site publish without PDB

`samples/messy-dotnet-workspace/vb-publish-projectless` is a source-only,
public-safe Web Site fixture for the dropdown `Init` → constructor-populated
list → business/data-access wrapper → inherited `Open` → overloaded procedure
helper → data-adapter `Fill` shape. The fixture constructs a `SqlDataAdapter`,
but the published one-argument IL call targets the **public override**
`System.Data.Common.DbDataAdapter.Fill(DataSet)`. Protected `Fill` overloads
have different signatures and are not the observed call target (see the
[.NET Framework API signature](https://learn.microsoft.com/en-us/dotnet/api/system.data.common.dbdataadapter.fill?view=netframework-4.8.1)). Its
source-only regression test requires that TraceMap **not** claim a SQL path
before an exact source-to-binary entry is admitted. The fixture contains no
private source, credentials, or runnable
database dependency; executing its SQL path is outside the test.

On Windows, `pwsh -NoProfile -File scripts/validation/Test-PublicWebFormsPublish.ps1`
uses the 32-bit .NET Framework `aspnet_compiler.exe` to precompile this public
fixture into a fresh temporary directory without `-u`. It checks for one
`Pages/Lookup.aspx` `.compiled` map, its named DLL, and no PDB, and prints
the compiler SHA-256 plus the bounded public input SHA-256. It also writes a
`webforms-publish-binding.v1` receipt **inside that temporary output** with
the exact script/compiler hashes, source commit, all six source-file hashes,
all emitted DLL/map hashes, and the page mapping. The receipt is local-only.
`tracemap scan --webforms-publish-receipt <path>` rechecks the declared
source and publish bytes, the source commit, and the `.compiled` map before
emitting local-only page/source/assembly facts; missing or mismatched evidence
becomes a Tier4 gap. In the combined graph, one uniquely qualified
projectless VB handler and one bound metadata method in those exact assembly
bytes may form a Tier3 `projectless-publish-method-candidate` entry. Other
receipt-listed source methods may form bidirectional Tier3 member candidates
when the fully qualified containing type, method, and bounded parameter
shapes select exactly one bound published method. This permits a static IL
walk to re-enter retained source evidence; it is not a PDB or exact
source-method identity claim. A missing member candidate stays a gap with a
categorical reason identifying whether name, receipt-bound assembly,
qualified type, or parameter shape failed; multiple candidates remain
ambiguous. The validation
script is **not** a private-site publishing instruction. Even after the public
Windows run succeeded and the emitted `.compiled` and metadata identities were
inspected, the map alone is only page-to-assembly evidence: it is not a verified
source-method, IL-chain, or runtime claim. A 32-bit-only dependency in a
private site does not become AnyCPU through CodeDOM configuration.

`Test-PublicWebFormsPublish.ps1 -Updatable` publishes the public
`vb-publish-mapless` fixture with `-u -v /WebApp`: four DLLs (`App_Code`,
`App_global.asax`, `App_WebReferences`, and `App_Web_*`), exactly three
`.compiled` maps (`/WebApp/App_Code/`, `/WebApp/global.asax`, and
`/WebApp/App_WebReferences/`), no page map, and no PDB. The `App_Web_*` metadata still
declares the code-behind handler and its IL calls. An updatable publish does
not establish page activation or a generated `ASP.*` page type. Its local
receipt declares `mapless-source-type-candidate`, hashes every emitted DLL
and map, and supplies the exact source commit. The scanner requires the
declared page, source file, map inventory, and an `App_Web_*` assembly. The
combined graph requires exactly one bound code-behind type and method among
the selected assemblies; zero or multiple matches produce a gap. The
source-handler to compiled-method edge is Tier3 and review-only. Without a
PDB, no source line is assigned to the compiled method. IL call edges and
source SQL evidence describe a static path, not execution.

The public-only home-Windows check at `822d3b55dc287b1820e8d42ad4c534cf8304242a`
passed: six public inputs produced two DLLs, two `.compiled` maps, no PDBs,
and one `Pages/Lookup.aspx` map to `App_Web_r50enpyu` / `ASP.pages_lookup_aspx`.
Read-only published-IL inspection observed the static chain from
`LookupPage.Names_Init` through the constructor, business/data-access methods,
inherited `SqlBaseDA.Open`, and both `ExecProc_DataSet` overloads to the
public `DbDataAdapter.Fill(DataSet)` target. This does **not** establish a
TraceMap source-method edge, line identity, cross-assembly App_Code binding,
runtime execution, or private-site behavior. The follow-up public test at
`eafc6af1` passed 1/1 and proved an exact admitted IL MemberRef edge from
`Names_Init` to the `App_Code` constructor. The scanner-side receipt and Tier3
handler candidate subsequently passed the focused Windows test at `4cebcb65`
(1/1). That test did not prove a complete reported path to SQL. At exact
public commit `fa696ce8fd7fd8549aa7483a007a3c7250d8f315`, the expanded
home-Windows regression passed (exit 0, 1/1): its traversal assertion found
a report path from `Names_Init` with a Tier3 review-only publish-method
candidate, at least four admitted IL-call edges, a publish-member candidate,
and retained `sql-query` evidence. This proves only the public static report path; source-line identity, runtime execution, and application-specific acceptance remain unverified.

PR #793 review repair tightens the same public boundary: the linked code-behind
must be bound by the page map's receipt digest, non-intrinsic VB parameter
types must match retained lexical or imported scope, and VB type spelling is
case-insensitive. A direct type import has its own constructor regression;
relative publish roots and receipted tool-revision attribution are pinned by
focused tests. The macOS review-repair validation ran the documented VB.NET
matrix: 88 adapter/fixture tests, 43 data/external/Web Forms tests, modern,
legacy, and Web Forms CLI scans with artifact validation, byte-identical
repeat modern facts, and the pinned `community-visual-basic` smoke at
`20d2a51dfc9f342848ad134952ceaa8d79302559` (110,726 facts,
`Level1SemanticAnalysisReduced` / `FailedOrPartial`). The Windows-only
relative-root publish regression remains to be checked on the pushed repair
head; a macOS pass does not substitute for it.

### Existing published Web Site, local-only admission probe

`scripts/Invoke-ExistingWebFormsPublishProof.ps1` is a separate diagnostic for
an already-published Web Site. It does not run `aspnet_compiler`, change the
source or publish folders, or infer that the published bytes came from the
current source. Run the public synthetic guard first:

```powershell
pwsh -NoProfile -File scripts/tests/Test-ExistingWebFormsPublishProof.ps1
```

On Windows the guard publishes both mapped two-DLL and updatable four-DLL public no-PDB
fixtures and requires a `Names_Init` to `sql-query` path with a Tier3 source
candidate in the mapless case. It also checks that the derived ordered hops,
rule IDs, evidence tiers, source commit, admitted DLL hashes, and review-only
status appear in the local `compiled-path-review/handler.local.html` and
`handler.handoff.local.json` outputs. The scan-time `report.md` inventories the
published-site binding facts, their bounded-input provenance, and gaps; the
same retained observations live in `facts.ndjson` and `index.sqlite`. The
ordered path is a later graph projection from `combined.sqlite`, not an
additional extracted fact. The handoff JSON hashes its generator and the
bounded path report, manifest, receipt, and combined index. It is local-only
and may contain private identities; do not share it as an anonymous artifact.
The local renderer accepts a path report up to 256 MiB, a combined index up
to 4 GiB, and at most 250,000 explicit graph gaps. It shows 256 detailed gaps and 128 kind/rule count groups
at most, with omitted counts; the full bounded input remains committed by its
SHA-256. An input-limit failure reports only the input slot, measured bytes,
and limit so a saved proof can be diagnosed without another scan.
If the SQL-query path count is zero, the local replay runs a unique-handler
`database-api` graph recheck using the saved `scan-ilwork-30000000` facts and
`combined-ilwork-30000000.sqlite`, narrowing the terminal to
`DbDataAdapter.Fill`. With no explicit proof root it selects the latest complete
high-work proof, not merely the latest lower-work proof; if none is saved, it
stops before a graph query. The initial publish proof explicitly allows its
base index before a high-work replay exists. A matching saved, receipted high-work API path report
is reused after its bounded input hash and exact report-byte SHA-256 are checked, avoiding a repeated graph
query. Otherwise the graph query runs against the saved high-work index. It
prints truncation and traversal counts and projects
the separate receipted report into a fresh `path-recheck-*/compiled-api-review/`
directory (or a new `compiled-api-review-readable-*` sibling when the first
projection already exists). The method table uses compact display labels;
the exact length-prefixed identities remain in the collapsed row detail and
unchanged in the local JSON. The handoff binds the
exact scan and index hashes. This is a static database API candidate, not
a SQL-query join or execution claim. To replay these projections without
building, publishing, scanning, or combining again, run
`pwsh -NoProfile -File scripts/Replay-ExistingWebFormsCompiledPathReviews.ps1`;
it selects the most recent saved complete proof in the local temporary folder.
Repeated SQL-path replay creates a fresh projection and always emits its handoff
path. A missing or nonunique optional API handler remains an explicit unavailable
projection; it does not convert a valid gap proof into a failed scan. Integrity
errors remain failures. API receipts predating `pathReportSha256` are not trusted:
run `scripts/wview.ps1 -FromSavedProof -RecheckApi` once to explicitly regenerate
the bounded graph report from saved inputs, without rescanning or recollecting.
The handoff validates repository name and remote identity against the matching
scan source, retains a repository-name hash and packet repository ID, rejects
gaps without a rule or valid tier, and preserves available gap locations,
source/fact IDs, extractor versions, evidence scope, and candidate counts.
To add a saved local compiled-path handoff to a **new** normal private
application workbench without rescanning, run
`pwsh -NoProfile -File scripts/New-FocusedWebFormsStandaloneReview.ps1 -PacketPath <webforms-modernization.json> -CompiledPathHandoffPath <handler.handoff.local.json>`.
The standalone review creates a fresh receipted output; it never rewrites an
old workbench. Its index links to `compiled-paths.local.html` and the exact
copied JSON, and `application-handoff.json` records the handoff's raw SHA-256,
path/gap counts, truncation, and `pageVerdictJoined=false`. The repository ID
and source commit must match exactly one packet source. This is a separate local-only,
review-only projection, not a page-chain verdict, SQL-query join, or runtime
execution claim. Do not put these private files in a shareable artifact.
The short entry point `scripts/wview.ps1` runs the saved-proof replay and
forwards its selected handoff into the standalone workbench. Run
`pwsh -NoProfile -File scripts/wview.ps1`; optional `-ProofRoot`, `-PacketPath`,
`-OutputRoot`, and `-ConfigPath` override discovery. It uses the normal local
page-list configuration by default and does not rebuild, publish, scan, or
combine. An explicitly supplied `-ProofRoot` also admits the saved base-index
route; automatic discovery remains restricted to higher-work proofs. Its public
wrapper guard is `scripts/tests/Test-WebFormsView.ps1`.
When a compiled handoff is supplied without `-PacketPath`, packet discovery
chooses the newest saved packet with exactly one matching repository ID and source commit,
not merely the newest packet. Discovery is bounded to 64 packets, 128 MiB
per packet and 512 MiB total read; no compatible packet stops with
`WEBFORMS_STANDALONE_REVIEW_COMPATIBLE_PACKET_UNAVAILABLE`. Explicitly supplied
packets still undergo the same attachment guard. A rejected pairing reports
categorical reasons and source-match counts, never private source names.
If no matching normal packet exists, `scripts/wview.ps1 -FromSavedProof`
explicitly composes a **focused** packet from the exact saved combined index
and creates its workbench under the proof root. It does not replace full-site
reports, collect sources, scan, publish, or combine. The index hash must match
the handoff before and after generation. A fresh local receipt records the
wrapper SHA-256, CLI assembly SHA-256, bounded index/handoff input digest, and
packet/Markdown artifact hashes;
the packet source must match the handoff's repository ID and commit, not commit
alone. Both JSON and Markdown have independent artifact hashes. Default packet bounds remain in force and
may yield reduced coverage. The public wrapper guard is
`scripts/tests/Test-SavedWebFormsProofPacket.ps1`; this mock guard verifies
orchestration and hash rejection, while the .NET modernization packet tests
verify the actual reporter.
The packet reporter accepts a combined index with one or more recorded
sources, including a focused publish proof combined from one scan. It still
rejects zero sources, invalid commit identity, missing/ambiguous primary Web
Forms sources, and source/fact mismatches. A combined schema does not imply
multi-repository coverage. The public .NET single-source regression verifies
source identity, deterministic packet bytes, and read-only index handling.
Combined graph admission limits now follow the single-index partial-output
contract: preserve bounded inventory and source provenance, emit a Tier4
input-limit gap, and mark coverage reduced and truncated. Never classify
paths or downstream boundaries from an incomplete graph. The public
`WebFormsReportMemoryTests` exercise combined fact, edge, and text limits,
deterministic output, and unchanged index bytes. This does not raise budgets
or establish private-site success; separately attached saved compiled paths
remain review-only and do not change the packet's page verdicts.
The cross-platform projection guard is
`pwsh -NoProfile -File scripts/tests/Test-ExistingWebFormsCompiledPathHandoff.ps1`.
The Windows case must
pass before using this diagnostic on a private site. For a local-only site
probe, run from a clean TraceMap checkout:

```powershell
pwsh -NoProfile -File scripts/Invoke-ExistingWebFormsPublishProof.ps1 -HandlerName ExampleControl_Init
```

The script prompts for the source Web Site folder, the existing published
output folder (containing `bin/` and `.compiled` maps), and the page path
relative to the source site (for example `ExamplePage.aspx` when the site folder
is `WebApp`). It requires zero or one unambiguous page map and a clean source-site Git scope,
and bounded committed page/code-behind, relevant `Web.config`, plus
`App_Code` sources. The scan is explicitly limited to those receipted source
files; it is not a complete-site source scan. It matches the page map by
exact virtual path, or by one unique application-root-prefixed
suffix when the `.compiled` virtual path differs from the source-relative
page path. Uniqueness includes exact and prefixed candidates together; an
exact match alongside a prefixed match is ambiguous and stops the probe.
A mapped page selects its named DLL. With no matching page map,
the mapless path selects every `App_Web_*` DLL and `App_Code` DLL, hashes and
copies every `.compiled` map, and records an explicit Tier3 source-type
candidate. No `App_Web_*` DLL or multiple matching maps stop the probe.
`-AdditionalAssemblyName` may name
other **exact** DLL filenames only when the operator can attest they were
built from the same source commit. Every other `bin/*.dll` must be explicitly
declared outside this focused proof (one `OUTOFSCOPE` response); otherwise
the probe stops with `unclassified-assemblies`. The local receipt records
each available DLL hash and its selected/out-of-scope disposition. An
out-of-scope DLL is never a complete-publish or cross-assembly claim.
The probe joins copied DLLs to compiled outcomes by unique SHA-256, because
external safe locators include a hash prefix. A duplicate scanned DLL hash or
an unmatched outcome stops the proof before source-commit binding.
When the deployment also contains binaries from another repository or build,
`-IncludeAllPublishedAssembliesAsContext` instead hashes and scans every
`bin/*.dll` without excluding any. Only the mapped or mapless Web Site DLLs
and any explicitly named `-AdditionalAssemblyName` DLLs receive the Web Site
commit binding. The others are labeled `artifact-context-no-source-commit`
in the local inventory and remain unbound metadata context. A duplicate
code-behind type in that context blocks the Tier3 page candidate; a call
that needs a context DLL cannot become a bound IL edge through this run.
Use the separately provenance-bound repository run when such an edge is
needed. This mode does not attribute GenericFramework or third-party binaries
to the Web Site commit, nor does it prove a complete cross-repository path.
The public `vb-publish-crossdll` Windows regression publishes a mapless Web
Site with five DLLs and three `.compiled` maps, while keeping the independently
built framework PDB outside the published folder. Five framework provider
classes expose the same method name; the graph admits only the exact bound
MemberRef target. The cross-platform `root-crosslanguage` regression separately
binds and combines two compiled indexes to exercise the same MemberRef rule
without requiring ASP.NET precompilation. A second source index for the
framework must bind that exact DLL and reconcile its portable-PDB document
and method before the compiled call can return to the source SQL terminal.
The page entry remains Tier3
review-only, the bound IL call is static evidence, and the PDB bridge is Tier2
structural evidence, never runtime execution. The regression requires zero
SQL paths when the framework PDB is unavailable or its DLL is only unbound
artifact context. Exact IL references into that context remain Tier3 review
candidates with a `CompiledIlArtifactContext` gap; they cannot establish
source ownership or complete a source SQL path. A same-named provider,
an independently rebuilt DLL with different bytes, or an unbound context DLL
cannot complete this chain. The synthetic fixture does not attest any private
publish or independently built historical artifact.
The same public mapless fixture proves that an exact IL path through the
unbound provider can instead reach the separate `database-api` candidate
terminal while the `sql-query` path count remains zero.
Both the initial admission probe and the bound scan use an explicit 8,192-character
compiled metadata text limit. This is a bounded override of the general 4,096-character
default, and the effective limit is recorded in each scan manifest. An assembly
that still exceeds it remains a gap; the script does not drop context DLLs to
make the probe pass.
The bound scan also uses a 16,384-character IL text limit, based on the
categorical probe of the source-bound input. The effective IL limit is recorded
in the scan manifest; exceeding it still withholds that input's IL evidence.
`scripts/wp.ps1` summarizes the latest local saved probe, bound IL outcomes,
and path gap kinds without rerunning a scan or printing source paths or names.
`scripts/wid.ps1 -TypeName <type> -MethodName <method>` identifies the one
copied assembly containing that compiled method and runs a bounded dual-reader
probe on it. Its output consists only of disagreement categories and counts;
it also counts how many selected overloads have bodies that agree in both
readers and reports each overload's agreement plus generic collection,
array-parameter, and by-reference signature flags. It uses the saved publish
bytes and does not rescan the Web Site.
`scripts/wgo.ps1 -SourceSiteRoot <site-root> -TypeName <type>
-MethodName <method>` runs that quick probe first. It starts a separate
30,000,000-unit replay only when every selected overload agrees; otherwise it
prints `replaySkipped=selected-method-disagreement` and leaves the saved scan
unchanged.
`scripts/wm.ps1 -TypeName <type> -MethodName <method>` correlates a compiled
method family with its saved IL bodies and per-assembly IL admission outcome.
It counts exact IL `member:Fill` references by framework owner and assembly
scope, and prints counts and categorical gaps only. When the relevant assembly has
`IlTotalWorkLimitExceeded`, `scripts/wr.ps1 -SourceSiteRoot <site-root>
-TypeName <type> -MethodName <method>` reuses the saved receipt, binding, and
copied publish bytes for one new scan with an explicit 20,000,000-unit IL
budget. It writes a separate scan and exact-handler `database-api` path
report under the same local output root. It verifies the source commit and
copied assembly hashes before scanning; the original scan is retained. The
replay path query uses the unique resolved handler symbol from the receipted
page; the short handler name alone is not an exact graph selector. For an
existing replay, `scripts/wpath.ps1` reruns only that corrected path query
against the saved combined index and writes a separate exact-handler report.
`scripts/wpath.ps1 -FillOnly -TypeName <provider> -MethodName <method>`
queries only the exact `DbDataAdapter.Fill` terminal and prints categorical
path, classification, and selected provider counts; its local report retains
the full evidence chain for review.
`scripts/wpost.ps1 -TypeName <type> -MethodName <method>` reads a saved replay
without scanning or querying and reports the selected method family's Fill
calls and root reachability counts. A
larger budget changes coverage, not the evidence tier or proof of execution.
`scripts/wp.ps1 -RecheckPathReasons` reruns only the saved path query against
the local combined index and prints categorical published-member mismatch
counts plus `pathRecheckArtifactIlCalls`. The latter counts exact IL references
that enter unbound artifact context as review-only candidates; it is not a
source-to-SQL path count. The refreshed report and its hashes stay beside the
local receipt.
`scripts/wp.ps1 -RecheckCompiledApi` first requires one handler fact matching
the receipted page and handler name, then reruns one bounded `database-api`
path query from its full source symbol against the saved combined index, with
exact symbol matching. The ordinary `--from-symbol` path selector retains its
substring behavior; `--exact-from-symbol` requires an identical symbol ID or
display and records that choice in the query. It
prints only candidate counts and categorical truncation reasons. Multiple or
missing handler facts stop the query; multiple graph start nodes withhold the
path count. `Truncated=True` alone does not identify
which bound was hit; inspect the reason counts before interpreting zero paths.
The recheck also counts saved `ManagedIlCallObserved` MemberRefs by fixed
`Fill`/`Execute*` API families. These global counts may include unreachable
calls from other published assemblies; they diagnose terminal coverage and do
not establish a handler path or SQL execution. Only the local receipt hashes
the private facts input; shareable output contains category counts alone.
`otherFill` and `otherExecute` separate calls outside the named framework
families without exposing their assembly or type identities.
The other `Fill` count is split again by fixed adapter owner and assembly
categories. The exact-handler traversal also reports how many `Fill`
MemberRefs have reachable caller methods and how many of those calls are not
recognized database APIs. These counts still do not establish dispatch or
execution.
The command does not rebuild, republish, rescan, or assert SQL source ownership.
For a unique exact handler, it also prints bounded root-traversal counts and
fixed edge-kind presence plus categorical graph gaps. These identify where
the saved graph traversal stopped; graph-wide gaps can belong to unrelated
methods, and a cycle notice does not by itself establish an omitted terminal.
Terminal-caller reachability and unresolved IL target counts are restricted
to the exact handler's traversed component; no private symbol or assembly
identity is printed.
For a saved bound scan with one source-bound `IlReaderDisagreement` and one
source-bound `IlTextLimitExceeded`, `scripts/wil.ps1` locally replays only those
two copied DLLs through the same independent IL readers. It validates their
receipt hashes and prints categorical disagreement counts, the first differing
instruction's opcode/operand category, token kind and identity-part category,
and the first
non-text-limit ceiling up to 65,536. Local receipts record the diagnostic
generator and bounded input SHA-256 values; no identities, tokens, source,
paths, or private hashes are printed. This diagnostic does not change the
scanner's fail-closed IL result or establish a source-to-SQL path.
The source subset follows `CodeBehind`/`CodeFile` in the page directive,
then conventional VB/C# fallback, and includes every ancestor `Web.config`.
Source tracking is checked against the exact `HEAD` tree under the Web Site
folder. On Windows, a unique case-only path difference is accepted only when
the working file's raw or Git-filtered blob hash matches the committed blob.
The raw comparison also accepts an exact committed byte match when the
machine's current line-ending filter differs from the one used for the commit.
The safe `sourceTrackingCaseAliases` count reports these matches. Missing source fails
closed with `WEBFORMS_EXISTING_PUBLISH_SOURCE_NOT_COMMITTED` and aggregate
`sourceNotCommitted*Count` lines by page, linked code, config, and `App_Code`.
Those counts contain no source paths. An ignored `App_Code` source remains a
missing committed input even if the Git working tree reports clean.
If an alias resolves to different committed and working blob identities, the
probe fails with `WEBFORMS_EXISTING_PUBLISH_SOURCE_MISMATCH` and aggregate
`sourceMismatch*Count` lines for the same categories. These counts also omit
paths and hashes; a clean Git status alone does not override this gate.
For a Web Site whose only tracked content difference is its root `Web.config`,
`scripts/wf.ps1` provides a local-only snapshot path. It checks every tracked
Web Site file against `HEAD` using raw and Git-filtered blob identities, requires the existing
bounded proof to identify only that config mismatch, creates a detached local
commit containing the current config in a fresh temporary worktree, and runs
the proof against that exact snapshot. It does not modify the original source
checkout, branch, or index, and it does not push the private commit. The new
commit and worktree remain local so the receipt can still resolve its source
SHA. Run `pwsh -NoProfile -File scripts/wf.ps1` and answer its four input
prompts; `-PrepareOnly` stops before the scans and source attestation. Only
attest the snapshot as the publish input if those bytes were actually used to
produce the deployed binaries. A later config edit does not establish that
claim. Other source differences stop this helper; it never silently rewrites
the source-commit claim or treats an unbound probe as a bound result.
It copies only selected DLLs and the relevant mapped map or all mapless maps
to a fresh local temporary output, not the source site. It enforces the
receipt's 256-source, 64-published-file, 32-page, and per-file limits before
scanning. `-PrepareOnly` stops after the local receipt and copies.

A first, unbound scan records the scanner's exact safe locators and metadata
identities. Before a second scan may bind the Web Site DLLs, the operator
must explicitly attest that those DLLs were built from the exact clean source
commit; declining stops without a bound path claim. The script retains the
binding receipt, both scans, logs, combined index, and optional handler path
report only in its local output folder. Its console output contains counts,
coverage states, a hashed source-repository identity, exact source commit,
and a local folder path, not source snippets. The binding receipt carries
the script generator hash and a bounded-input digest. Do not share
the local receipts, logs, scan, or path report. The existing publish's actual
compiler and full build-input set remain unknown: the compiler hash in this
operator-declared receipt is an explicitly labeled unknown sentinel, **not**
a compiler attribution. A mapless page without a unique bound code-behind
type, a source-commit attestation that cannot be made, an omitted internal
DLL, or a scanner limit is a gap to investigate, not permission to guess a
source-to-binary join.

This diagnostic is a separate proof attempt; it does not rewrite the normal
Web Forms workbench or establish runtime execution, source-line identity,
complete application reachability, or private-page success.

### Core publish receipt-set contract

`WebFormsPublishReceiptSetTests`, `WebFormsPublishedRootTests` and
`WebFormsReviewPreparationTests` pin the additive
`webforms-publish-binding-set.v1` reader and legacy compatibility:

```text
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter "FullyQualifiedName~WebFormsPublishReceiptSetTests|FullyQualifiedName~WebFormsPublishedRootTests|FullyQualifiedName~WebFormsReviewPreparationTests"
```

The public set fixture declares 67 pages across three independently bounded
receipts and asserts deterministic binding facts, global unique membership,
generator/input commitments and unchanged input bytes. Tampered, nested,
malformed, duplicate-page, cross-partition map ambiguity, cancellation and
oversize file/identity cases withhold bindings. Explicit inventory-only members
retain additional context without creating page bindings; standalone or page-bearing
inventory members and page-less sets are refused. Sets retain the legacy per-file
and per-partition bounds, an explicit 64-partition cap and conservative 8 GiB
artifact read/hash admission. No source/build/runtime completeness is inferred.

The existing PowerShell preparer still has its original single-receipt bounds.
Native preparation now emits deterministic sets when declared inventory exceeds
one receipt, and preflight/resume pins every member. The separate optional
`budgets.maxPublishInputFiles` admits publication inventory without silently
raising compiled metadata or other input budgets; omitted budgets retain legacy
admission. Follow-on configuration input-count and hash-byte admission is checked
before publication, including the actual newly generated receipt/config bytes.

```text
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter "FullyQualifiedName~WebFormsReviewPreflightTests|FullyQualifiedName~WebFormsReviewPreparationTests|FullyQualifiedName~WebFormsPublishReceiptSetTests"
```

Public integration fixtures cover selected/all-page scope, both fresh scans and
immutable attachment, 67 declared pages, 368 sources and 69 publication files.
They check Core's global counts, partition caps and hashes, completed workbench
navigation inventories, lossless handoff membership, immutable inputs and resume
tamper rejection. Negative cases cover escaped/nested/duplicated/tampered or
over-page-limit members and explicit/default budget boundaries. These are declared
inventory fixtures using public PE inputs, not an ASP.NET compilation parity proof.
The public Windows compiled Web Site parity checks and representative eight-times
memory/disk/time validation remain required.

### Bounded combined property projection

```text
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter "FullyQualifiedName~WebFormsReportMemoryTests|FullyQualifiedName~MessyWorkspaceRegressionTests"
```

The combined reader retains all fact rows and source namespaces while projecting
only audited graph-consumed properties before managed allocation. Tests compare
complete serialized path reports with the full reader, retain supporting IDs and
cross-source competitors, check missing legacy extractor columns, reject
noncanonical identities, and withhold paths on oversized dependency-edge text.
Facts whose source-index metadata is absent are rejected, never silently skipped
by the per-source projection; global competitors cannot disappear that way.
Duplicate JSON keys, numeric/nested values and non-object property JSON retain
the combined full parser's exact last-value or empty malformed-properties behavior
(the single-index parser retains its existing malformed-properties hash behavior).
Existing compiled attachment/PDB/publish method-chain cases pin the source symbol,
member identity, body-span and namespace/import context that a source-only
projection must not omit. The allocation comparison is warmed and isolated from
parallel test collections; it measures managed allocation, not peak working set.
Every original fact stays in the read-only combined index. Raw fact/edge/text
admission and global fact/semantic-index allocations remain: the allocation
comparison alone is not an eight-times scale or peak-working-set acceptance result.

### Indexed bounded combined graph

The same focused command exercises the private temporary SQLite graph backend.
Admitted compact facts, nodes and edges are inserted directly into it; there is
no complete managed fact list or graph followed by a spill. Exact fact-ID and
source/original-ID facades use indexed row reads, and ordered fact traversal uses
the .NET ordinal collation. Surface projection retains a lazy repeatable list
instead of a second full fact-input array. Global aliases retain their complete
source namespace, with one reconciliation group loaded at a time. Outgoing
adjacency is paged by exact node ID and local position, at most 64 records with a
512 KiB serialized target (one already-admitted oversized record is retained
alone). Reverse traversal does not materialize a full reversed adjacency array.
SQLite ordering uses an explicit .NET
ordinal collation, preserving supplementary/BMP Unicode and null-path ordering.
The backend remains private and ephemeral, pins actual generator/input hashes,
rechecks input bytes before returning a report, and never writes the input index.

Public 32/256-page cases compare complete serialized reports with the historical
reader and observe all retained fact and graph node/edge counts, logical database bytes and maximum
outgoing rows loaded. Dedicated 128/1,024-branch cases retain all 129/1,025 paths and compare
complete reports in both legacy depth-first and ordinary breadth-first traversal;
no outgoing page exceeds 64 rows. Tests also pin branch ordering, unchanged
input/directory contents, cancellation, and fail-closed refusal at a small storage quota. The
cross-source fixture retains identical original fact IDs independently in each
namespace. The allocation guard remains unchanged; total allocations are not a
peak-working-set measurement. The
default logical database ceiling is 512 MiB, including facts and the order roster;
the page cache is 8 MiB. Sorter temporary files are outside that logical ceiling,
and type-specific semantic indexes remain managed. These checks do not replace representative 8x source and
compiled-distribution elapsed-time, total-disk and peak-memory measurements.

### Public CLR method-signature equivalence (#767)

The [bounded three-language signature matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md)
pins overloads, by-reference parameters, method generic arity and array rank
with independent golden strings and distinct assembly/member endpoints.
Run the `Clr_signature` filter or the existing `ManagedMetadataExtractorTests`
filter. The existing portable distribution lane includes these tests. This is
metadata shape evidence, not source, PDB, IL, rewrite or runtime equivalence.

The optional-parameter continuation uses the `Optional_parameter` filter in
that same metadata class. It requires independent reader agreement on markers,
numeric ordering beyond ordinal 9, and sparse setter-only Param-row handling.
Marker equality does not prove equal default constants or caller behavior.

For the bound C#/VB optional-marker source join, run the
`FullyQualifiedName~Optional_source_matrix` filter. It covers wide numeric
ordinals, both source/metadata evidence endpoints, comparator rejection and
summary bounds. The portable local-distribution lane now includes all
`SourceMetadataReconciliationTests` alongside `ManagedMetadataExtractorTests`.
See the [case matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#bound-source-optional-marker-continuation).

For the nullable/F# option matrix, use
`FullyQualifiedName~Nullable_option_matrix|FullyQualifiedName~Fsharp_fixture_retains`.
The fixture pins FSharp.Core 10.1.302 and verifies Nullable, option, value-option
and F# optional-argument metadata without claiming F# source extraction. See
[the case matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#nullable-and-f-option-continuation).

For property/event accessor evidence, run
`FullyQualifiedName~Property_event_matrix|FullyQualifiedName~Fsharp_fixture_retains`.
The public C#/VB/F# matrix uses metadata semantics handles to check accessor
endpoints and rejects name-only associations. See the
[case matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#propertyevent-accessor-continuation).

### Public generic-constraint matrix (#767)

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Generic_constraint_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror`.
The oracle distinguishes raw constraint flags/rows from normalized method
signatures and keeps F# source unsupported. See the CLR matrix for limitations.

### Public default-value matrix (#767)

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Default_value_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror`.
Constant rows, null defaults and decimal attributes remain distinct from method
signatures and optional markers. See the CLR matrix for coverage limitations.

### Public explicit-interface matrix (#767)

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Explicit_interface_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror`.
Raw MethodImpl tokens bind fixture declarations and implementing methods; an
ordinary same-signature method cannot substitute. No runtime dispatch is claimed.

### Operator and conversion metadata/source matrix

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Operator_matrix|FullyQualifiedName~Operator_source_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror`.
The [case matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#operator-and-conversion-continuation)
pins independent raw metadata oracles, assembly-scoped signatures, source joins,
per-input provenance, ambiguous/malformed/limited inputs and deterministic repeat
output. F# source extraction and runtime conversion behavior are not claimed.

### Module and currying metadata/source matrix

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Module_matrix|FullyQualifiedName~Module_source_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror`.
The [case matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#module-and-currying-continuation)
pins static method identities separately from VB module attributes and F#
argument-group metadata. Source aliases, runtime calling semantics and F# source
extraction are not inferred from signature equality.

The module oracle independently decodes CompilationSourceName aliases with SRM
and Cecil; these names do not prove physical source ownership. Shared source
matrix oracles pin declaration identities and exact fixture spans for modules,
operators and optional parameters, with deliberately self-consistent wrong-source
substitutions rejected. Fixture paths follow the running test assembly configuration.
Run the source reconciliation suite in Release with `-c Release --no-build
--no-restore` after a Release build; temporarily make this worktree's three compiled
fixture `bin/Debug` directories unavailable to prove independence from Debug output,
then restore those directories.

### Record-generated member matrix

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Record_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror
```

The [record matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#record-generated-member-continuation)
pins raw MethodDef signatures and generated markers for C#/F# records versus
ordinary VB lookalikes. Equal CLR signatures do not prove record or runtime
semantics. SRM and Cecil independently inspect public binaries without executing
them. Duplicate, malformed and bounded inputs retain gaps; bound F# source scans
retain unsupported-source coverage. Run the surrounding compiled suite, full .NET
suite and repeat CLI artifact validation. Non-.NET local suites and source OSS
smokes may be explicitly deferred for this fixture/test-only slice; adapter CI
remains required.

### Union-factory metadata matrix

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Union_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror
```

The [union-factory matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#union-factory-continuation)
checks exact self-return signatures and F# type/case mapping against ordinary
C#/VB lookalikes. SRM and Cecil are independent oracles; Cecil's test-only enum
resolver admits only the fixture's pinned FSharp.Core restore asset, with explicit
rejection tests for other identities. Repeat CLI artifacts must validate and be
byte-identical. Run the surrounding compiled suite locally and require full .NET
and cross-platform CI before delivery. Full local .NET duplication, non-.NET local
suites and pinned source OSS smokes are explicitly deferred for this fixture/test-only
slice. No runtime union or F# source-extraction coverage is inferred.

### Quotation/expression-tree metadata matrix

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~Quotation_matrix|FullyQualifiedName~Fsharp_fixture_retains' -warnaserror
```

The [quotation matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#quotation-and-expression-tree-continuation)
pins raw SRM and independent Cecil signatures for expression trees, typed F#
quotations and delegates, including nested generic arguments and assembly scopes.
Run the surrounding metadata/source/PDB/IL/rewrite suite, repeated public CLI
scans and artifact/privacy/spec guards. Require full exact-head .NET and public
adapter CI; duplicate full local .NET, non-.NET local suites and pinned source
OSS smokes may be explicitly deferred for this fixture/test-only slice.
No fixture method is executed; tree contents and runtime semantics are untested.

### C#/VB receiver call-site matrix

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter FullyQualifiedName~Receiver_matrix -warnaserror
```

The [receiver matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#receiver-call-site-continuation)
pins C# base/virtual and VB Me/MyBase/MyClass encoded calls with independent SRM
and Cecil oracles. It verifies original body/call links, operand-aware identity,
per-input duplicate evidence, invalid call-token refusal, work limits and repeats.
Never execute the mutated DLL. Run the surrounding compiled-evidence suite and
repeat a public CLI scan with `--il-body-evidence`, validating emitted artifacts.
Require full final-head .NET and public adapter CI. Duplicate full local .NET,
non-.NET local suites and pinned source OSS smokes are explicitly deferred for
this fixture/test-only slice. Private Windows and runtime dispatch remain untested.

### C#/VB nested generic ownership matrix

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter FullyQualifiedName~Nested_matrix -warnaserror
```

The [nested generic matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#nested-generic-ownership-continuation)
pins GenericParam ownership/ordinals, VAR versus MVAR, inherited outer parameters,
constructed argument order and assembly scopes using raw SRM and independent
Cecil. Run the surrounding metadata/source/PDB/IL/rewrite suite, repeated public
CLI scans and artifact/privacy/spec guards. Require full final-head .NET and
public cross-platform CI. Duplicate full local .NET, non-.NET local suites and
pinned source OSS smokes are explicitly deferred for this fixture/test-only slice.
Neither fixture methods nor malformed bytes are executed; source ownership,
F# nested types, runtime behavior and private Windows acceptance remain unproven.

### C#/VB async and iterator PDB matrix

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter FullyQualifiedName~State_machine_matrix -warnaserror
```

The [state-machine matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#async-and-iterator-pdb-continuation)
uses SRM's kickoff table and Cecil's independently read symbols/compiler attributes
to pin four generated methods and all their sequence points. Missing/duplicate
metadata rows must refuse joins; truncated PDB and sequence-point limits remain
explicit gaps. Run the surrounding compiled-evidence suite and repeat a public
CLI scan; validate emitted artifacts. The focused tests repeat bound PDB scans
and compare facts/provenance exactly. Require full final-head .NET and public
cross-platform CI. Duplicate full local .NET, non-.NET local suites and pinned
source OSS smokes are explicitly deferred for this fixture/test-only slice.
Do not execute fixture methods or malformed bytes. Private Windows, F# state
machines, runtime behavior and rewritten IL remain separate acceptance gaps.

### C#/VB/F# event wiring matrix

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter FullyQualifiedName~Event_wiring_matrix -warnaserror
```

The [event wiring matrix](validation/CLR_SIGNATURE_EQUIVALENCE_MATRIX.md#withevents-and-handles-wiring-continuation)
pins property/event accessor handles, exact remove/add call operands and handler
ldftn operands through independent SRM/framework-opcode and Cecil readers. F#
uses a cached delegate: its constructor targets a generated helper, whose body
references OnTick; the setter loads the same field at both sites. The
method-pointer observations do not imply handler execution. Run the surrounding
compiled-evidence suite, repeated public CLI scans with `--il-body-evidence`,
artifact validation and privacy/spec guards. Require full final-head .NET and
public cross-platform CI. Duplicate full local .NET, non-.NET local suites and
pinned source OSS smokes are explicitly deferred for this fixture/test-only slice.
No fixture/malformed DLL execution; source/PDB/rewrite/runtime and private Windows
acceptance remain separate.

### Collection indexer and conversion matrix (#767)

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter FullyQualifiedName~Collection_matrix -warnaserror
```

This filter checks all three public languages: exact ArrayList/List<Object>
signatures and scopes, original get_Item operands, C#/F# unboxing versus VB
conversion-helper calls, independent SRM/opcode/Cecil readers, full per-fact
provenance, identical-opcode/different-body-hash counterexamples, duplicate-input
ambiguity, wrong-table operands, bounded work and deterministic repeats. No test
executes fixture/malformed binaries or claims runtime conversion equivalence.

Run the surrounding metadata/source-reconciliation/PDB/IL/rewrite tests and two
public CLI scans with all three assemblies and `--il-body-evidence`; validate
artifacts and compare facts/report bytes. Run artifact-validator tests and
privacy/spec guards. Require full final-head .NET and public cross-platform CI.
Duplicate full local .NET, non-.NET local suites and pinned source OSS smokes
are explicitly deferred for this fixture/test-only slice. F# source extraction,
private corpus receipts, isolated Windows/MSVC and broad epic acceptance remain
separate gaps, not satisfied by public CI.

### VB late-bound source and compiled helper matrix (#767)

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore -warnaserror --filter FullyQualifiedName~Late_binding_matrix
```

Five cases independently pin raw helper signatures/scopes, ldstr versus method
operands, source gap spans/tiers and the typed direct-call control. A string-only
mutation changes canonical body identity without inventing a runtime target;
duplicate inputs, malformed helper tokens, bounded work and repeats stay explicit.
Do not execute fixture or mutated DLLs. Source-to-binary binding, PDB, rewrite,
runtime overload selection and other late-binding helpers remain separate gaps.

Run the surrounding metadata/source-reconciliation/PDB/IL/rewrite suite plus
VisualBasicExtractionTests. Repeat a public CLI scan of the VB fixture source
with its assembly and `--il-body-evidence`; validate artifacts and compare
facts/report bytes. Run artifact-validator tests and privacy/spec guards.
Require full final-head .NET and public cross-platform CI. Duplicate full local
.NET, non-.NET local suites and pinned source OSS smokes are explicitly deferred
for this fixture/test-only change. Public CI cannot satisfy private Windows
corpus/MSVC receipts or broad epic acceptance.

### C# ref-like signature matrix (#767)

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore -warnaserror --filter FullyQualifiedName~Ref_like_matrix
```

Six cases pin Span/ReadOnlySpan constructions, mutable/readonly by-reference
signatures and required/optional/absent modifier counterexamples through raw SRM
and Cecil oracles. Include exact single/combined provenance, duplicate identities,
truncated PE, member limits and reverse-input repeats. Inspect synthetic mutations
as data only; no runtime lifetime, source/PDB or rewritten-IL equivalence claim.

Run the surrounding metadata/source-reconciliation/PDB/IL/rewrite suite, two
validated public CLI scans with the C# fixture assembly, and compare facts/report
bytes. Run artifact-validator tests plus privacy/spec guards. Require full
final-head .NET and public cross-platform CI. Duplicate full local .NET,
non-.NET local suites and pinned source OSS smokes are explicitly deferred for
this fixture/test-only slice. Public CI does not satisfy private Windows/MSVC
corpus receipts or broad epic acceptance.

### VB imports and source-to-metadata identity (#767)

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore -warnaserror --filter FullyQualifiedName~Import_matrix
```

Six cases check project imports, file aliases and SDK defaults using independent
raw SRM/Cecil metadata and hand-authored full source/metadata identities. Check
exact spans/provenance, same-name substitution, unbound input, duplicate candidates,
truncated PE, member limits and deterministic repeats. Do not execute fixture or
malformed DLLs. Test binding receipts are public test attestations, not independent
build-authenticity evidence.

Run surrounding metadata/source-reconciliation/PDB/IL/rewrite tests plus
VisualBasicExtractionTests. Repeat a public VB CLI scan with its compiled assembly
and an explicit test binding receipt; validate artifacts, three exact joins and
identical facts/report bytes. Run artifact-validator tests and privacy/spec guards.
Require full final-head .NET and public cross-platform CI. Duplicate full local
.NET, non-.NET local suites and pinned source OSS smokes are explicitly deferred
for this fixture/test-only slice. Compiler import conflicts, configuration variants,
F# source, private Windows/MSVC receipts and broad epic acceptance remain open.

### VB import conflict refusal (#767)

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore -warnaserror --filter FullyQualifiedName~Import_conflict_matrix
```

Five cases use committed temporary copies of the public VB fixture, including
three intentionally invalid source variants. An independent Roslyn emit oracle
must fail with the expected diagnostic/error type; raw SRM verifies the valid
compiled control. Assert reduced source coverage, exact incomplete identities
and no affected join, retained compiled facts and an unaffected source control,
qualified positive/member-limit refusal, full applicable provenance and repeats.
The malformed alias has an unnamed error type. Never execute fixture binaries.

Run surrounding metadata/source/PDB/IL/rewrite tests plus VisualBasicExtractionTests,
two validated public CLI scans of the ambiguous-import variant with an explicit
test binding receipt, and artifact/privacy/spec guards. Require identical facts/
report bytes and explicit failed source coverage. Test receipts do not prove build
authenticity. Full final-head .NET/public cross-platform CI is required. Duplicate
full local .NET, non-.NET local suites and pinned source OSS smokes are explicitly
deferred for this test-only slice. Private Windows/MSVC and broad epic acceptance
remain separate gaps.

### VB overload ambiguity and strictness (#767)

```sh
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore -warnaserror --filter FullyQualifiedName~Overload_matrix
```

Six cases cover exact String/Uri source and compiled targets, ambiguous Nothing
under Option Strict On/Off, wrong-table call operands and bounded IL work. The
independent Roslyn emit oracle records failed compilation and both candidates;
SRM/framework-opcode/Cecil readers pin original signatures/tokens and call
operands. Same-opcode callers have different body hashes. Assert source spans,
full applicable provenance, reduced source coverage and bounded gaps. A retained
valid binary cannot resolve invalid source. Never execute fixture/mutated DLLs.

Run surrounding metadata/source/PDB/IL/rewrite tests plus VisualBasicExtractionTests,
two validated public VB CLI scans with its assembly and --il-body-evidence, compare
facts/report bytes and the two distinct source/IL targets, and run artifact/privacy/
spec guards. Full final-head .NET/public cross-platform CI is required. Duplicate
full local .NET, non-.NET local suites and pinned source OSS smokes are explicitly
deferred for this fixture/test-only slice. Unbound binary input, framework/workspace
gaps, private Windows/MSVC and broad epic acceptance remain explicit limitations.

### VB narrowing and Option Strict (#767)

```sh
dotnet restore src/dotnet/TraceMap.sln --locked-mode
dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore -warnaserror --filter FullyQualifiedName~Narrowing_matrix
dotnet test src/dotnet/TraceMap.sln --no-restore -warnaserror
```

Seven cases cover implicit/explicit Long-to-Integer conversion under Strict
On/Off, an Integer control, duplicate ambiguity, truncated PE and IL work limits.
Independent Roslyn classification/emit and raw SRM/framework-opcode/Cecil readers
pin acceptance versus BC30512 refusal, exact source/metadata/call identities and
checked `conv.ovf.i4` instructions. Assert full applicable provenance, syntax-only
fallback/reduced source coverage, unbound binary separation and deterministic
repeats. No fixture or malformed DLL is executed.

Repeat public VB CLI scans with its compiled assembly and `--il-body-evidence`;
validate artifacts, exact NarrowingMatrix source and IL targets, and identical
facts/report bytes. Run artifact-validator tests, privacy/spec and whitespace
guards. Full local solution and final-head public CI are required. Non-.NET local
suites and pinned source OSS smoke reruns are explicitly deferred for this
fixture/test-only slice. The gated Windows deep-corpus test remains a documented
local skip; public Windows CI is not private Windows/MSVC acceptance.

### Duplicate narrowing IL retention (#767, follow-up to #844)

Use the narrowing focused command and full local solution command above. The
seven-case matrix now requires both narrowing/control bodies and calls for each
of two input locators; sixteen missing/misattributed-fact counterexamples must
fail its assertions. Reversed compiled-input order must preserve facts and IL
provenance. Existing compiler refusal, malformed PE and work-limit cases remain.

CLI smoke: scan the public VB fixture with its original assembly and a temporary
byte-identical copy, then reverse the two `--compiled-input` arguments. Validate
both outputs, both per-input NarrowingMatrix bodies/calls, ambiguity gaps, no
source reconciliation, and identical facts/report bytes. Run artifact-validator,
privacy/spec/whitespace guards and final-head public CI. Non-.NET local and pinned
source OSS smokes are deferred for this assertion-only change. The gated Windows
deep-corpus local skip and private Windows/MSVC acceptance remain explicit gaps.

## Opt-in build-output dependencies

Run `dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~DepsJsonEvidenceTests`
in standard Debug configuration, followed by the full Debug suite. The suite
checks SDK-shaped direct/transitive graphs, project exclusion, ambiguous graphs,
duplicate/malformed input, bounds, file/target grouping, CLI opt-in, source
snapshot independence and a bounded synthetic build during a scan.

Smoke: `dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/deps-json-evidence --out <outside-output> --index-deps-json`.
The flag reads existing build outputs without building; freshness and build commit
remain unknown. See [the public fixture and evidence contract](../samples/deps-json-evidence/README.md).

## Opt-in CI workflow producer evidence

Run `dotnet test src/dotnet/TraceMap.sln --filter FullyQualifiedName~CiWorkflowProducerEvidenceTests`
in standard Debug configuration, followed by the full Debug suite, plus
`--filter FullyQualifiedName~ScanExecutionReceiptTests` for the scan-conditions
fingerprint binding. The suite checks pure-CI producers, project+CI override
coexistence, env-templated versions (resolvable and unresolvable), flag-off
output invariance, duplicate-key collapse/conflict, unparseable/unsupported
YAML, deep-layout exclusion, resource caps, exclusions/links/output boundary,
CLI opt-in, coverage reduction, inventory invariance and the pinned
upgrade-authority fact shape.

Smoke: `dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/ci-workflow-producers --out <outside-output> --index-ci-producers`.
The flag reads `.github/workflows/*.yml|*.yaml` at exactly that depth without
building; see [the public fixture and evidence contract](../samples/ci-workflow-producers/README.md).

Independent PR #851 regression coverage also pins inner-env shadowing, opaque
effective scopes, heredoc/multiline shell data rejection, commands following
`&&`/`||`, linked `.github` parents, empty property overrides, intact dedupe
evidence spans, successful-fact provenance fields and project-fallback input
hashes. These are static definition checks, not workflow execution proof.

Discovery regressions must prove lazy enumeration stops at the candidate/entry
bound, overflow produces one deterministic gap and no rows, and embedded quoted
or escaped shell operators cannot truncate an unsafe PackageId into a safe one.

## Outbound HTTP coverage follow-up (#861)

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --filter
FullyQualifiedName~OutboundHttpCoverageTests -warnaserror` and the surrounding
IntegrationExtractor, VisualBasicExternalBoundary, BackendExtractionSample and
GroupedCompiledPathHandoff tests, followed by the full .NET solution suite.
The [public matrix](../samples/outbound-http-coverage/README.md) compiles 166
net10.0 overloads per language. Native CLI scans of both projects must retain
semantic callsites and their report projections. Separately scan projectless copies
and empty source roots with compiled DLL inputs plus `--il-body-evidence`.
Validate artifacts and compare repeated facts/report output. Never execute fixture
methods or make network calls. net48/other-framework overload parity, pinned OSS
source smokes, non-.NET adapters, private Windows acceptance and runtime behavior
are explicitly deferred for this bounded C#/VB API slice; no broad language-adapter
or full migration acceptance follows from this fixture.

Legacy HTTP compatibility: use [the public reference matrix](../samples/outbound-http-coverage/LEGACY-COMPATIBILITY.md) and its per-TFM overload inventories. Record application project TFM, TargetFrameworkAttribute and exact referenced assembly/member identities separately. System 2.0.0.0 does not identify an application's TFM. Missing TFM stays unknown. Package-added/backported APIs, other profiles and private application parity remain unvalidated. Run the public static-only smoke with `python3 scripts/validation/http-coverage-smoke.py --output <public-temporary-output>`; Windows CI results must bind an actual run and commit. Never execute fixture methods.

The legacy HTTP fixture TFMs are **representative test targets, not confirmed application targets**. Application-specific compatibility is **pending work-machine validation**, a deferred check that does not block this public branch. Use [InspectHttpFramework](../scripts/diagnostics/InspectHttpFramework/README.md) for read-only XML/metadata collection and its [sanitized return template](../scripts/diagnostics/InspectHttpFramework/SANITIZED-SUMMARY.md). Keep project/config declarations, binary attributes and encoded reference signatures separate; no value wins automatically. Keep the local report, private input hashes, paths and artifacts on the work machine. Public guards: `python3 scripts/validation/test_http_framework_inspection.py`.

## SQL/database migration matrix (#864)

The durable [migration regression corpus](../samples/migration-regression-corpus/README.md)
maps the parameter, text, event-anchor and integrated-chain fixes to checked-in
synthetic samples and positive/negative tests. Run `MigrationRegressionCorpusTests`
alongside `ProjectlessParameterCandidateTests` and `IntegratedMigrationReportTests`.
The latter includes an unrelated deep event graph that must not starve a known
operation's reverse caller search. Native scans run in tests; no fixture method,
SQL statement or HTTP request is executed. Windows compatibility CI runs the corpus.

Integrated source migration acceptance: run `IntegratedMigrationReportTests`
against `samples/migration-vertical-slice`. The public projectless VB page and
user-control boundaries traverse an explicit backend wrapper to SQL and outbound
HTTP; an unconnected SQL operation remains visible. Tests check ordered evidence,
parameter grouping, broken-edge/binding negatives and deterministic fact ordering.
Run alongside compiled `SqlWrapperRouteTests`, WebForms composition/event identity,
and outbound HTTP tests. The report does not join historical compiled reports to
source paths or infer deployed routes.

The same tests also scan a synthetic VB UserControl with a `Handles` button
binding, an implicit same-class helper call and `WebClient.UploadString`. Its
entry anchor must remain Tier3 syntax evidence, not a handler-resolution fact or
deployed route. Missing type/call evidence, ambiguous method ownership and
unrelated bindings must leave the operation unconnected. The full-chain test also
runs with an unavailable external base and a Windows Forms base: the event chain
remains visible but neither is classified as a WebForms boundary. Framework
ancestry assessment is separate from event-chain connectivity, never inferred
from a short base name, and no DLL or application method is executed.

`VisualBasicSyntaxTypeLookupTests` compares the cached resolver against its prior
algorithm, pins root isolation/concurrent reads and repeated immutable-result reuse,
and prints a lookup-only synthetic timing (2000 creations, 20 imports, 500 lookups).
No wall-clock assertion is used. This is not a private whole-scan speed claim.

Run `ProjectlessParameterCandidateTests` for VB SqlParameter constructor
syntax witnesses: qualification/import/alias positives, shadows and unrelated
types, hashed names, dynamic/named argument unknowns and report references.
These independent construction candidates do not establish command attachment
or wrapper argument propagation. They are not procedure parameter contracts.

For the 4-mode SQL parameter syntax-by-analysis-mode matrix (#865), see
[SQL_PARAMETER_COVERAGE_MATRIX.md](validation/SQL_PARAMETER_COVERAGE_MATRIX.md)
and run `SqlParameterCoverageMatrixTests` against `samples/sql-parameter-matrix/`
(Projectless VB `App_Code`, Semantic VB, Semantic C#, Admitted IL + separate
`ParameterWrapperLibrary.dll`). The suite pins every `supported`, `partial`,
and `unsupported` cell across all four modes, negative and large-file
scale/cache/timing controls, native projectless CLI artifact parity
(`facts.ndjson`, `index.sqlite`, `report.md`), hash-only default privacy,
repeated-scan determinism, and matrix-document status-count consistency without
publishing a single overall SQL support percentage. `vb-syntax/0.6.1` fixes
multi-import and relative `SqlClient.SqlParameter` constructor resolution while
keeping competing provider imports and local shadows rejected. Windows CI runs
`SqlParameterCoverageMatrixTests` in `.github/workflows/sql-database-compatibility.yml`.

The separate compiled-caller/wrapper acceptance suite is `SqlWrapperRouteTests`.
Run `python3 scripts/validation/test_sql_wrapper_report.py` for local report
failure/bounds/provenance guards. The helper consumes an existing closed index
and exact caller selectors; it does not execute application methods or SQL.

Projectless correction: also run `ProjectlessSqlReportingTests` and
`MarkdownReportWriterTests`. Independently authored fixtures cover imported
relative qualification, unrelated same-named types, alias/shadow refusal,
Open/Close negatives, empty and capped report output, and separate website /
wrapper-source / admitted-wrapper-IL inputs. No fixture method executes. Source
arguments are not propagated into a resolved procedure/SQL contract. macOS can
compile the net472 reference fixture; an exact-head Windows run remains a
separate platform validation gate, not implicit in a cross-platform build.

Use [the SQL matrix](validation/SQL_DATABASE_MATRIX.md) and public samples under
samples/sql-database-matrix. Run SqlDatabaseMatrixTests and DatabaseCommandStateTests,
then adjacent VisualBasicExternalBoundary, IntegrationExtractor, BackendExtractionSample,
GroupedCompiledPathHandoff and compiled-path regressions. Run the independent oracle
mutation guards and sql-coverage-smoke.py for 96 native scan outputs across eight
TFMs, both languages and three modes, with deterministic repeats and artifact validation.
Require an observed public Windows SQL database compatibility CI receipt at the exact
code head. Compile/scan only; never execute fixture methods or connect to databases.
Other providers, full-index migration discovery, private contract capture and private
application compatibility remain separate, explicitly partial/unavailable checks.

## Compiled-baseline prewalk scope (#852)

Run `dotnet test src/dotnet/TraceMap.sln --filter 'FullyQualifiedName~CompiledBaselinePrewalkTests|FullyQualifiedName~Deep_projectless_handler_crosses'`
in standard Debug configuration, followed by the full Debug suite. The lanes
pin: compiled-only depth truncation never emits source-bridge witnesses (all
witness edges pass the compiled-baseline predicate); a compiled-legal IL
terminal beyond the depth bound is recovered as a scope-legal
TerminalReachabilityPrewalk witness; mixed-query depth recovery is unchanged;
and the twelve-layer deep-projectless chain recovers the identical
scope-legal witness at depth 8 that ordinary enumeration finds at depth 24.

## VB compilation-context regression gate

See [the executable coverage matrix](validation/VB_COMPILATION_CONTEXT_MATRIX.md)
and `.github/workflows/vb-compilation-context-matrix.yml` for the bounded,
cross-platform projectless/semantic/import/registration/path gate. It does not
replace private compatibility checks. The opt-in explicit-input semantic path and
its separate successful/refused binding tests are documented in
[EXPLICIT_VB_CONTEXT.md](validation/EXPLICIT_VB_CONTEXT.md).

## Runtime-floor evidence for pre-4.0 assemblies (#853)

Run `dotnet test src/dotnet/TraceMap.sln --filter 'FullyQualifiedName~Runtime_floor_derivation|FullyQualifiedName~Legacy_reference_overloads_preserve_identity'`
in standard Debug configuration, followed by the full Debug suite. The lanes
pin: the derivation unit matrix (attribute basis including the
present-but-empty case, clr-1.x/2.x/4.x mscorlib bases with 3.5-still-2.x
and Silverlight-indistinguishable cases, duplicate-reference conflicts,
netstandard contract family, facade-ambiguous bare System.Runtime,
precedence, unresolved for unknown majors/reference-free assemblies) and the
real-binary integration across the SQL-matrix net20–net48 fixtures, where
net20/net35 assemblies carry no TargetFrameworkAttribute and resolve
clr-2.x from their mscorlib 2.0.0.0 reference while net40+ resolve the
attribute basis. Runtime-floor properties ride the existing
ManagedAssemblyDeclared fact; no new fact type or schema change.

## dotnetperf oracle import (#856 stage 1)

`samples/dotnetperf-rewriter/` is a vendor import at pinned SHA `db8c3359`
minus the documented exclusions (see its `PROVENANCE.md` for origin, authors,
superseded EULA, exclusions, and the co-author's written Apache-2.0 release
authorization). Import-time verification: no `.snk`/`.pfx` files and no secret
patterns (license strings, invoice-URL passwords, storage-account keys —
`Documentation/azure.txt` caught by GitHub push protection — or the
PostSharp license key in `src/PostSharp.Custom.targets`, caught by review)
survive in the committed tree. Committed corpus size (self-verifying):
`git ls-tree -r --name-only HEAD -- samples/dotnetperf-rewriter | wc -l` = 408
= 405 vendored + `PROVENANCE.md` + `CORPUS-SHA256.txt` + `verify_corpus.py`.
The manifest pins exactly the vendored bytes (metadata sits outside the pin);
`python3 samples/dotnetperf-rewriter/verify_corpus.py` verifies from committed
git objects (line-ending-proof) or `--worktree` from tracked files. Excluded as outside the co-author authorization: the
third-party ECMA-335.pdf, the `src/.nuget/` bootstrap binary, and the
FED-derived `Reflector.cs` (a header-attribution sweep found no other
foreign-origin source); the Errata recordings are owner-confirmed
first-party; in-file author notices are retained per Apache-2.0 §4; 17 junk-class files at the pin —
SourceSafe bindings and test `.pdb`s — are excluded by this repository's
ignore rules, as documented in the provenance). The private git
history stays in the private staging repo — a history scan recorded on the
issue found keys and license material that make history unpublishable. Wiring
the instrumenter/validator/goldens into `IlRewriteEvidenceExtractor` coverage
is the follow-up stage on the issue.

## Late-binding density census (#854)

Run `dotnet test src/dotnet/TraceMap.sln --filter 'FullyQualifiedName~Late_binding_census'`
in standard Debug configuration, followed by the full Debug suite. The lane
pins the census's defining property — it is exactly derivable from the
emitted ManagedIlCallObserved facts for the same assembly (lateBound = calls
whose target identity encodes Microsoft.VisualBasic.CompilerServices
LateBinding/NewLateBinding; observed = all call facts) — plus the
zero-late-binding case (density none) and the deterministic bucket
thresholds. The census is a late-bound call-site density indicator for triage ahead
of the 2004 projectless VB corpus readback; it does NOT establish the
assembly's Option Strict settings (those come from web.config, per-file
Option statements, or both alongside this evidence). No current consumer
reads the census; per-page projection over source-mapped sites is a
follow-up consumer.

## dotnetperf oracle corpus lane — stage 2a (#856)

Run `dotnet test src/dotnet/TraceMap.sln --filter 'FullyQualifiedName~OracleCorpusLaneTests'`
in standard Debug configuration, followed by the full Debug suite. The lane
scans the corpus's own committed VS-era test fixtures with the compiled/IL
lanes and pins: deterministic admission across repeated scans (identical
fact IDs), runtime-floor facts on era-real binaries (these fixtures were
rebuilt with 4.x tooling, so the attribute basis fires with a
basis-consistent floor; the mscorlib path is pinned by the net20-net48
matrix elsewhere), late-binding census and IL call observations present,
and the two typed input boundaries — bare netmodules and the MultiModule
assembly manifest — rejected with their named gaps. No dotnetperf code
executes; the corpus bytes do the work.

## dotnetperf era rewriter oracle — stage 2b spike (#856)

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~OracleRewriteSpikeTests|FullyQualifiedName~OracleAdaptationPinTests' -warnaserror`
in standard Debug configuration, followed by the full Debug suite. The 2013
`ILInstrumenter`+`ILValidator` compile from adapted copies in the
`TraceMap.Oracle` test-support project (era `NetPerf.Common`/`NetPerf.Client`
dependency surface mirrored member-for-member by shims) and the pair test pins
the full oracle loop: the instrumenter rewrites a fresh copy of the committed
`CompiledEvidence.CSharp.dll` target, every rewritten body passes their own
validator, memberrefs to `NetPerf.Client.Messaging` are present in the output,
and a scan with `IlRewriteEvidence: true` plus the before/after paths emits
`ManagedIlRewriteObserved` facts. A second test certifies the committed corpus
fixture `CallGraphTestClasses.dll` — real 2013 era-instrumented bytes — under
the same validator. `OracleAdaptationPinTests` diff-pins each adapted file
against its corpus source (order-sensitive line diff; corpus sources also
SHA-256-pinned) so adaptation drift is impossible: the differing lines must be
exactly the documented adaptation set. New adaptation classes this stage: the
FilterEnd removal splits into two distinct translations — a filter *region end*
becomes `HandlerStart` (ECMA-335 adjacency), while an era *has-a-filter* guard
(`FilterEnd != null`, or a `FilterStart != null || FilterEnd != null` pair)
collapses to `FilterStart != null`, and `PreviousInstr(FilterEnd)`'s
null-propagation (complete null pair for filterless entries) is carried as
`PreviousInstr(FilterStart == null ? null : HandlerStart)`. The
`NetPerfMetadata.InstrumentationData` literal is string-typed; the shim factory
interface must return `string` there or Cecil aborts the write mid-stream.

## dotnetperf goldens as static expectations — stage 2c (#856)

Run `dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj --no-restore --filter 'FullyQualifiedName~OracleGoldenLaneTests' -warnaserror`
in standard Debug configuration, followed by the full Debug suite. The lane
consumes the corpus's recorded goldens as static expectations, with no Core
changes (test-side oracle only; no new facts, rules, or extractor versions):

- The machine-generated validator suites — SwitchInstrTest (16,674 era
  cases), SingleTargetBranchesTest (16,536), ProtectedBlocksTest (663,
  including two hand-authored inline constructions; five intentionally-empty
  era documentation tests are pinned as no-ops) — are parsed at test time from
  the byte-pinned corpus into expectation records with exact per-suite count
  pins; anything off-shape lands in a counted irregular list (pinned empty).
- `Generated_goldens_replay_against_the_adapted_era_validator` replays a
  deterministic stratified sample (2,427 cases: every protected-blocks golden
  plus first-two/last-one of each of the 588 suite×verdict×opcode×handler-kind
  categories) through the era construction helpers (adapted, extraction-pinned
  in `GoldenBodyBuilders.cs` against the corpus test sources) and the adapted
  era validator, asserting every verdict and the exact recorded error-message
  prefix/suffix. `Full_generated_golden_sweep` replays all 33,873 expectations
  (~0.6 s) and self-skips unless `TRACEMAP_ORACLE_FULL_GOLDENS=1` (visible
  skip; the compiled-dotnet-evidence-foundation spec keeps the full corpus out
  of the default suite). At introduction the full sweep passes: the stage-2b
  Cecil adaptations reproduce the era validator's goldens exactly.
- `Golden_constructed_bodies_decode_identically_through_both_tracemap_readers`
  writes 24 sampled golden bodies (era-validated EH/branch shapes, catch types
  pinned to object because the era never serialized these bodies) into a temp
  assembly and scans it with the IL body lane: no `IlReaderDisagreement` or
  `IlValueReaderDisagreementOrLimit` gaps, and a call fact per body.
- `Era_instrumented_fixture_id_map_matches_the_recorded_xml_golden`: the
  committed `CallGraphTestClasses.xml` is canonically the DLL's baked
  `InstrumentationData` literal (same instanceHash, module id, assembly
  identity, pre-instrumentation hash, and 414-method map), and tracemap's
  Cecil decode of the instrumented DLL's messaging callbacks
  (`ldsfld NetPerfMetadata::ModuleIdentifier` + `ldc.i4 <id>`) reproduces the
  recorded (id, signature) multiset exactly — multisets because the era
  signature format omits generic arity, so distinct methods can share a
  signature. The Duplicates fixture (no XML twin) is checked for the same
  literal-vs-decode consistency internally.

Limitations, stated: module ids and instanceHash are run-random era outputs —
compared, never re-derived; golden replay certifies the adapted validator's
agreement with era verdicts, not instrumenter semantics (that is stage 2b's
validator-certified pair); sequence-point ids are runtime concepts with no IL
representation and are out of scope. LeaveInstrTest (851 lines) is deferred:
its bodies are hand-authored ilasm text with no construction helper, and
ilasm is excluded from the corpus — it rides the existing ilasm-gated
endurance pattern (TRACEMAP_PARITY_ILASM) later.

## Explicit retained HTTP source roots

### HTTP reporting binary identity check

`python3 scripts/verify-http-report-provenance.py --receipt <handler-requery.local.json> --cli-dll <invoked-cli.dll>`
requires Python 3.11+ and reads only the receipt, its fixed-name grouped handoff,
the selected CLI DLL, and adjacent `TraceMap.Reporting.dll`. It checks the two
distinct generator hashes, handoff byte length/hash membership, index identity,
and stable binary, receipt, and handoff bytes before/after. Both receipt and
handoff must select the HTTP surface. Missing `reportVariant` follows the legacy
`grouped-paths` default; explicit unsupported values remain rejected.
Duplicate JSON keys, missing required fields,
unsupported schemas/surfaces, missing binaries, and mismatches fail closed.
No artifacts are written and diagnostics omit private paths, hashes, and content.

This check is not authentication, source-to-binary provenance, bounded-input hash
recomputation, nested inventory validation, HTML verification, or runtime proof.
Use preserved producer binaries for old receipts; a rebuild is not a substitute.
Run synthetic tests with
`python3 -m unittest discover -s scripts/validation -p test_http_report_provenance.py -v`.

The verifier caps receipts at 4 MiB, handoffs at 32 MiB, and each binary at
256 MiB; non-regular inputs and non-standard JSON constants are rejected.
JSON object expansion can exceed raw byte size; this is not a hard process-memory
limit. Python `MemoryError` fails closed, but OS termination cannot be caught.
An over-budget handoff remains unverified; do not trim an accepted artifact.
It assumes an operator-controlled local filesystem, not an adversarial process
continuously swapping files. Its success is a byte comparison, not proof that
the selected adjacent assembly was loaded by a historic process.

The `HTTP report provenance` workflow runs synthetic cases and native CLI
interoperability on Windows and Linux. The latter builds public disposable
WebForms samples with and without an HTTP path, generates real native receipts
and grouped handoffs, checks verification is read-only, and rejects a changed
reporting hash. No fixture HTTP method is executed. To run locally, set
`TRACEMAP_PROVENANCE_PYTHON` to an installed Python executable and run:
`dotnet test src/dotnet/tests/TraceMap.Tests/TraceMap.Tests.csproj -c Debug -warnaserror --filter FullyQualifiedName~HttpReportProvenanceInteropTests`.
Without that explicit executable the .NET-only suite reports these two cases
as skipped; it does not claim the cross-language check ran.

### Source root selection

`webforms-review requery-handler --source-root <private-selector.json> --surface http-client`
selects a source method independently of a previous report's root roster. The existing
run/bundle receipt and index hash remain mandatory. The selector's `sourceIndexId`,
`scanId`, `commitSha`, and `symbolId` must match exactly one retained `MethodDeclared`.
This does not create evidence, rescan, or upgrade tiers. Missing source declarations
remain unsupported. Duplicate JSON properties are rejected. Named handler selection
now distinguishes no match (`HANDLER_REQUERY_ROOT_NOT_FOUND`) from multiple matches.
The HTTP test lane includes a retained helper absent from the original report roots
and rejection of mismatched source, scan, commit and symbol identities, with unchanged input hashes.

## Local-only offline SQL definition collection

[SQL workspace getting started](WORKSPACE_SQL_GETTING_STARTED.md) owns the separate
`sqlserver-local-definitions-input/1` contract and workspace V3 sidecar. Run
`SqlServerLocalDefinitionsTests`, `WorkspaceSqlTests`, existing source/compiled
workspace tests and the retained SQL/DNN tests after shared parser changes. The
new local route must not weaken existing public-synthetic admission gates.
The full Debug solution with `-warnaserror` is required for this Core/CLI change.

Run `Test-WorkspaceLauncher.ps1 -WithSql` against a fresh folder after publishing
the current launcher. It authors and builds only synthetic inputs, then collects
source, native compiled metadata and SQL twice (both repositories, web-only).
The opt-in public compatibility lane is:

```sh
python3 scripts/tests/Test-SqlDefinitionCorpus.py --fetch --cli artifacts/workspace-cli/Release/tracemap.dll --out /tmp/tracemap-sql-public-corpus-01
```

The script pins DNN `33b8fbe440ab665b8423599789db1f34d2a500fc` and SQL Server
samples `3c71696a3942879f0481f3bd65fe112a40023f18`, retains licenses and exact
input digests, and records its generator plus CLI/Core/parser hashes. Expected:
two WWI procedures with parameter declarations and unknown complex result shapes,
plus two explicitly selected DNN definitions under review-scenario owner/qualifier values;
DNN unchanged template slice refused as malformed, full DNN install over the file
limit refused, and WWI table setup with top-level EXEC refused. No SQL execution,
implicit placeholder substitution, source-call binding or DNN/runtime acceptance. Default
tests do not fetch these inputs.


## Explicit SQL definition selection

[Definition selection](SQL_DEFINITION_SELECTION.md) owns the separate local-only
selection input. Run `SqlServerDefinitionSelectionTests`, `WorkspaceSqlTests`,
existing local/public SQL tests and the full Debug `-warnaserror` solution gate.
The added cases require exact original/projected hashes, original line mapping,
whole-batch boundaries, settings/identity checks, refusal of literal/comment
macros, omission of body text and original drift detection. No fake GO boundary
inside a multiline string/comment or guessed owner/empty qualifier is accepted.

The opt-in `Test-SqlDefinitionCorpus.py` v2 receipt has five cases: the first four
retain their prior expected outcomes, and explicit selection from the unchanged
large DNN install file now admits one table and one procedure. Original DNN
no-settings inputs still refuse. DNN selected results remain unknown; no database,
application execution or compiled correspondence is established. The workspace
trial uses a fresh run and records original file hashes in its input map.


## Conditional source-to-procedure wrapper candidate

[Source-to-SQL candidate guide](SQL_SOURCE_BINDING.md) owns the separate local-only
`sqlserver-source-binding` command. Run `SqlServerSourceBindingTests` plus retained
local/selection/DNN lanes and the full Debug `-warnaserror` solution. Independently
authored syntax fixtures require five role observations, conditional ordinal zero,
explicit settings/SQL context, alias/overload/flow/formatter refusals, strict source
and SQL hashes, embedded parent admission, BOM-safe committed-source verification,
SQLite readback and output preservation. These are not compiled application tests.
Replay the actual pinned DNN five-method path against the selected SQL scenario;
all unresolved compiler, dispatch, external PetaPoco, event/hydration, result and
runtime boundaries must remain. No SQL execution or raw index mutation.

## Regular WebForms script-bundle discovery

`WebFormsScriptBundleTests` covers C#/VB explicit literal `ScriptBundle.Include`
syntax and ASPX/master server-output `Scripts.Render`, including member/source/
declaration/render limits, malformed input, dynamic paths, wildcard refusal,
comments, same-path declarations, VB case handling and same-line fact identity.
The public `samples/webforms-script-bundles` fixture retains one declaration,
two members and one reference. Its click and external function are a downstream
coverage boundary: standalone JavaScript, registration execution, rendered bundles
and HTTP reachability require separate evidence. The AngularJS click rule below has its own control.

Run the focused bundle and LegacyWebFormsExtractorTests families, full Debug
`-warnaserror` for this shared-core change, and the CLI against the sample. Verify
the four new facts in both NDJSON and SQLite and run `PRAGMA integrity_check`.
Pinned source OSS smokes are explicitly deferred for this bounded configuration
syntax slice; no source symbol, metadata, PDB, rewrite or runtime claim is widened.
Exact local results and any platform failures belong in
`.kiro/specs/webforms-script-bundle-discovery/implementation-state.md`.

The VB startup control in `samples/webforms-script-bundle-startup` exercises
two local bundles in one inline ASAX method. Verify seven bundle-rule facts.
Join the three member facts to their declaration fact IDs and check source lines
7, 8 and 9 against ordinals 0, 0 and 1. Two independent master-page render
references remain candidates. The focused test families also exercise refusal
for aliases, reassignment, duplicate names, conditional use, malformed markup
and a member count above the limit.

## AngularJS click to included JavaScript method

Run the WebFormsAngularClickTests, WebFormsScriptBundleTests,
LegacyWebFormsExtractorTests and EvidenceDocsExportTests families in Debug with
`-warnaserror`, followed by the full Debug gate for the shared Core changes.
Scan `samples/webforms-angularjs-click` and compare the new rule’s fact IDs in
NDJSON and SQLite. Verify the fixture README query returns its one expected
handler and review the recorded supporting IDs and parser/input digests.
The prior bundle fixtures retain their four- and seven-fact bundle controls.

This rule is `legacy.webforms.angularjs-click.v1`, extractor
`legacy-webforms/0.38.6`. It parses included JavaScript using pinned Acornima
1.9.1 and markup using AngleSharp 1.10.0. An admitted WebForms inventory now
tracks .js source changes. The explicit ownership and resource boundaries are
in the rule catalog. General plain onclick, runtime, backend and private
verification remain separate.

The public AngularJS click fixture also requires three physical inline server
initializer spans on Page.aspx lines 7–9. Each value stays unknown. Their IDs
must support the same unique external handler. A genuine empty initializer,
unsupported server output or duplicate controller must retain a typed gap.

The controller-chain fixture registers three named controllers with the same
method name. Tests select each controller in turn and check its registration
span, method span and owner identity. Duplicate names, unknown intermediates,
malformed syntax and chains longer than 32 keep the join unresolved.

### Explicit IIS mount for a master-page script

Use fresh outputs for these two static controls:

```sh
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/webforms-iis-mount --out "$out/unmapped"
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo samples/webforms-iis-mount --webforms-iis-mount '/Portal/Desk=Site' --out "$out/mapped"
```

The first scan reports UnsupportedAngularScriptPath on the content-page click.
The second records a master-page include with resolutionSource operator-iis-mount
and an inventoried JS target. The handler must retain the include fact ID.
Compare receipt fingerprints, scan IDs and SQLite integrity. Relative URL
resolution remains unchanged. No IIS process or host configuration is read.

### Unknown server settings in inline JavaScript strings

Scan `samples/webforms-inline-settings` with `--webforms-iis-mount /Portal/Desk=.`.
Require one master-page server string fact with unknown value and one
included-source-only partial click-handler candidate supporting the exact
click, external registration, mounted script and dynamic-source gap. Require
zero ordinary handler candidates for this fixture. An unused local data
initializer has a positive regression; competing or unsupported registration
syntax refuses both candidate types.

### Scope assignment in a service callback

Scan `samples/webforms-angularjs-then` with
`--webforms-iis-mount /Portal/Desk=.`. Its two source clicks name the same
method. Each partial candidate retains its own click, the same callback
registration and method site, and separate gaps for dynamic code and callback
invocation. Run the fixture README query; require four rows, two per click.

The same fixture now ends the service call with one literal rejection callback.
The fulfillment span remains lines 4–7. Require rejectionCallbackStartLine and
rejectionCallbackEndLine 7 and 9 on the callback fact. The known method stays
at line 6 and the two click identities and two gaps per click are unchanged.

### AngularJS click method to injected service POST

The public sample `samples/webforms-service-post` contains two clicks, a
same-named member on a competing service, and a separate callback setup
request. The fixture README supplies the scan mapping, expected source spans
and exact-ID SQLite query. The focused lane is WebFormsAngularServicePostTests.

The same fixture includes a factory before the selected service. Check that
the service registration references the factory fact and that the factory
references the module declaration. The standalone and 32-registration boundary
cases are in WebFormsAngularServicePostTests.

The 0.26.0 service fixture includes a library-style this.service call with a
computed token. Require the source-located uncertainty gap on the member,
request and endpoint chain. Regressions vary script order, remove the
application registration, introduce a possible module competitor and exceed
the 16-observation limit.

For an AngularServiceModuleUnavailable gap on 0.27.0, inspect ownerFailure,
receiverKind, tokenKind, factoryCount and the provider location. The supporting
service call identifies the click being traced. For an inline provider the
fact uses the call site; inlineInput and providerInputLine identify the
separate parser input. The bundle-wide angular guard also applies to the
controller lookup before any service-call candidate exists.

On 0.28.0 verify the actual providerMember and source-located
AngularUnboundProviderIdentity gap for the bracket-access library fixture.
Only the unsupported-receiver predicate with an exact ThisExpression root,
zero factories and a CallExpression token continues past the provider.

For 0.29.0 the fixture has two external adapter gaps per endpoint. Verify
both absent and computed token kinds and their distinct source spans. Both
count toward the same 16-observation limit. Zero arguments on a known module
or an unknown identifier do not qualify for this exception.

For 0.30.0 inspect moduleContinuations on the service registration from the
public fixture. Its four entries are filter, directive, config and run.
Require lines 9–12 in order, the service's own span 3–8, both exact-ID POST
rows and the inherited provider gaps. Also check the direct-service control.

For 0.31.0 check all three adapter gap IDs on both candidate endpoints.
Line 4 has receiverKind `member-expression` and tokenKind `identifier`.
The same lookup must retain the endpoint and gaps with either source ordering.

For 0.32.0 the same fixture adds a fourth unresolved provider. Check the
line 5 gap reports receiverKind `this` and tokenKind `member-expression`
and appears by ID on each request and endpoint. A member token on the known
application module still blocks selection.

For 0.33.0 run the service POST tests including both orderings of the
shadowed provider. Follow observedRegistrationFactId from the blocking gap
to the independently declared registration. Require no service member,
Angular POST request or endpoint for the affected click.

For 0.34.0 exercise 16 and 17 unresolved observations in a single lookup.
Check the limit gap supports exactly 16 observation IDs and its own call.
If a declaration is independently established, its ID also supports the
limit gap. The alias gap can coexist with truncation. Neither ordering
admits member selection or a POST on the truncated lookup.

For 0.35.0 run the fixture's registration-to-member-to-POST query and
require one shared source chain. Check the special truncation fixture
retains the same declaration chain while both click endpoints stay absent.
A duplicate HTTP method option must leave the definition and omit its POST.

For private Windows scans, use the existing job-object guard and phase checkpoint
described in [Bounded scan diagnostics](validation/BOUNDED_SCAN_DIAGNOSTICS.md).
The 0.37.0 fixture also checks the registration-side handler edge by exact
request and declaration IDs, including when click selection remains blocked.

For 0.38.0 check ordinary and overflow outputs separately. The independent
handler count is one in both. The ordinary fixture has two click-selected
handlers. The overflow control has zero and an AngularUnboundProviderLimit
gap. Direct local parameter rebinding is covered for a standalone function
and a closure. Global reassignment, property mutation and a provider receiver
that is itself a parameter remain fail-closed controls.

For VB SQL source argument candidates, run
`dotnet test src/dotnet/tests/TraceMap.Tests -c Debug -warnaserror --filter FullyQualifiedName~VisualBasicSqlArgumentTests`
and scan `samples/vb-sql-argument`. Compare the Markdown results and SQLite
rows against the two construction/call spans and four negative controls
listed in the sample README. The compiled wrapper regression remains a separate
test of command-instance binding.

### Route fields in adapter artifacts

The redaction check treats local-looking paths as ambiguous even in route fields.
For Python structural HTTP bindings it recognizes a narrow set of user routes
with a named parameter, or a separately observed FastAPI account suffix and
matching module. The raw template, normalized template and key must agree.
The check applies only to those three scalar values. Keys, nested values,
other evidence and other extractors retain the normal checks. New or ambiguous
shapes may require review. Keep rejected output local and add positive and
filesystem controls before extending the grammar.
