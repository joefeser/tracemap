# Reading C# project coverage

Start with the scan status and gaps. Then read **C# project coverage** in
`report.md`. A loaded project with no observed calls and a project with no
usable compilation need different follow-up. An unassigned workspace diagnostic
can leave eligibility unknown even for a project with a working compilation.
For partial results follow the [evidence discovery runbook](EVIDENCE_DISCOVERY_RUNBOOK.md)
and [#945](https://github.com/joefeser/tracemap/issues/945). Windows and DNN
runtime qualification remain separate under [#952](https://github.com/joefeser/tracemap/issues/952).

## Query a single scan

Run these queries against `index.sqlite`. The JSON is also in
`facts.ndjson` under `properties`. Keep the project, framework and
configuration columns together. An unknown value means the workspace did
not expose a usable value. Never fill it in from a directory name.

```sql
SELECT project_path,
       json_extract(properties_json,'$.targetFramework') AS tfm,
       json_extract(properties_json,'$.configuration') AS configuration,
       json_extract(properties_json,'$.load') AS load_state,
       json_extract(properties_json,'$.eligible') AS eligible,
       json_extract(properties_json,'$.analyzed') AS analyzed,
       json_extract(properties_json,'$.syntaxSites') AS syntax_sites,
       json_extract(properties_json,'$.semanticSites') AS semantic_sites,
       json_extract(properties_json,'$.unknownSites') AS unresolved,
       json_extract(properties_json,'$.unassessed') AS unassessed,
       json_extract(properties_json,'$.diagnostic') AS project_reason,
       json_extract(properties_json,'$.workspaceDiagnostic') AS workspace_reason
FROM facts WHERE fact_type = 'CSharpProjectCoverage'
ORDER BY project_path, tfm, configuration, fact_id;

SELECT file_path, project_path, evidence_tier, rule_id, properties_json
FROM facts WHERE fact_type = 'CompilationMembership'
ORDER BY file_path, project_path, fact_id;

SELECT e.file_path, e.start_line, f.project_path, e.evidence_tier,
       e.callee_symbol, e.fact_id,
       json_extract(f.properties_json,'$.occurrenceId') AS site,
       json_extract(f.properties_json,'$.startUtf16') AS start_utf16,
       json_extract(f.properties_json,'$.lengthUtf16') AS length_utf16
FROM call_edges e JOIN facts f ON f.fact_id = e.fact_id
WHERE e.file_path = 'App/Caller.cs' AND e.start_line = 30
ORDER BY site, e.evidence_tier, e.fact_id;
```

## What the rows mean

- `csharp.workspace.membership.v1` records structural evidence for observed
  project documents. A file is included when the design-time workspace lists
  it. Excluded means absent from a loaded, gap-free snapshot for that project
  within the inventoried project directory. This does not prove which MSBuild
  condition caused the exclusion. A linked document can appear under several
  projects. No cartesian product is inferred for unrelated directories.
- `csharp.workspace.unknown.v1` records partial coverage, unknown membership
  and invocations with no selected Roslyn method. Projectless files have a
  null project. Unavailable evaluation, scope restrictions and incomplete loads
  cannot prove exclusion. A project diagnostic is selected in stable file and
  line order. Consult AnalysisGap for all diagnostics.
- Eligible counts inventoried inputs in the selected scope. Analyzed counts
  documents for which the extractor obtained a semantic model. Generated-name
  classification is independent of both. An auto-generated document can be
  included and skipped. Counts do not include projected external documents.
- Syntax counts distinct invocation spans in included inputs. Semantic counts
  distinct sites with a retained MethodInvoked target. Unresolved counts
  retained InvocationUnresolved sites, including dynamic calls. Unassessed
  counts syntax sites without either semantic witness at the same span.
  Different parse symbols can change active branches. Suppressed evidence and
  incomplete inputs limit these counts. Never compute a success rate by
  subtracting or dividing evidence totals.
- A syntax CallEdge is a candidate even when a file is included. Require a
  Tier1Semantic witness for a compiler-selected method and inspect its project
  context. No static edge proves runtime execution. Mermaid displays a bounded
  sample with witness comments. JSON call edges retain fact IDs for lookup.

## Compatibility and replay

Starting with `csharp-syntax/0.6.0` and `csharp-semantic/0.23.0`, invocation
facts carry zero-based UTF-16 offsets and lengths in decoded source. The
exclusive end is start plus length. Within a scan, `cs1-` plus the first 32
hex characters of SHA-256 over UTF-8 `path|start|length` groups physical
sites across evidence tiers. Keep the scan and revision in downstream keys.
The ID does not track edits. Fact IDs include properties, so invocation IDs
change on rescan with the new extractors. Older indexes remain readable.
Missing properties or rows mean unknown. Earlier deduplicated occurrences
cannot be reconstructed from an index alone.

The copied [comparison fixtures](../samples/csharp-comparison) exercise
[#961](https://github.com/joefeser/tracemap/issues/961) through
[#964](https://github.com/joefeser/tracemap/issues/964). Run
`dotnet test src/dotnet/tests/TraceMap.Tests -warnaserror --filter FullyQualifiedName~CSharpComparisonTests`.
For CLI replay, copy sdk twice outside this checkout. Omit Demo.sln from
one copy, ignore bin and obj, commit each copy separately, build each with
`dotnet build App/App.csproj` and scan to fresh external directories.

On SDK 10.0.302 both builds succeeded. At dev 8aa2f51e9 the standalone
workspace reopened the already loaded Lib project and reported partial
coverage. The solution scan succeeded. Both retained one witness per tier
for two identical calls at line 30 because the fact ID grouping occurred
before storage. With the changes, both scans succeeded and retained offsets
632 and 645. App included its designer and excluded Removed.cs. Lib had a
working model and zero invocation sites. Replacing App's reference with a
missing project retained partial evidence and a safe diagnostic. These are
synthetic observations only. A separate VB check with two same-line calls
also produced one semantic edge and one MethodInvoked row. VB identity is
unchanged by this C# work.

## Visual Basic follow-up

Starting with `vb-semantic/0.11.0` and `vb-syntax/0.5.0`, VB method
invocation facts use the same startUtf16, lengthUtf16 and occurrenceId
convention as C#, with prefix `vb1-`. Roslyn offsets start at zero and
exclude a decoded file preamble. CRLF occupies two code units, a tab one
and a supplementary character two. The span covers the expression,
including a parenthesis-free compiler-selected method where supported.

Group by scan ID and occurrence ID before counting sites. Keep each fact ID
as a witness. VB usually emits either compiler evidence or syntax evidence
for a site. Missing targets, loose documents, recovery and fact budgets
can limit those observations. Syntax does not prove method dispatch.
Constructor edges, getter projections and argument facts have separate
semantics. The project coverage table above remains specific to C#.
Historical VB indexes have no recoverable location for collapsed witnesses.

### Standalone VB references

For VB SDK projects the scanner reuses a project already opened through a
project reference. Only selected projects receive their own extraction pass.
Check each VisualBasicProjectObserved row and its project-scoped gaps.
sourceErrorDiagnosticCount excludes injected My-template errors, which are
counted separately. Workspace diagnostics can still reduce scan coverage.

## C# method identity in milestone 17

The Roslyn provider now writes `csharp method v2` IDs. The declaration key
includes the assembly-qualified containing type, metadata name, method arity,
ordered passing modes and parameter types, and return type. Reduced extensions
and generic calls use the method definition on the selected receiver type.
Receiver substitutions such as `Nested<int>.Take(int)` remain distinct from
`Nested<string>.Take(string)`. A call to `Pick<int>(T)`
and one to `Pick<string>(T)` can therefore have the same declaration ID.
Keep the call-site span and occurrence ID for each use. This key neither
identifies a runtime dispatch target nor promises stability across assembly
versions, type parameter renames or source edits.

All method keys change, even for by-value methods. A legacy key could have
identified both a value overload and its by-reference sibling. There is no
automatic alias or safe one-to-one migration. Existing facts remain historical
evidence. A query of an old index can still combine distinct overloads.
Do not carry old IDs into a new scan. Rescan both revisions, regenerate
combined indexes, exports, saved selectors and downstream caches, and reselect
seeds from the new declarations. This includes method-owned parameter, local
and type parameter keys, fact hashes that include them, and reconciliation
records. CLR metadata signature encoding is unchanged.

The semantic, property mapping, framework migration and source reconciliation
producers carry new versions. JSON and SQLite layouts are unchanged. Combined
edge and path comparisons refuse paired milestone scanners across the v2
boundary, including when source mismatch is allowed. Source-only comparison
remains available. Other readers and exports, and inputs with unknown scanner
provenance, require the caller to verify matching profiles. A missing match
across schemes cannot establish removal.

## C# constructed generic receiver identity in milestone 18

Starting in milestone 18, the Roslyn provider writes `csharp method v3` IDs so
constructed generic receivers remain distinct even when parameter and return
types do not mention the enclosing type parameter (for example,
`Nested<int>.Touch()` vs `Nested<string>.Touch()`, `Outer<int>.Inner.Touch()` vs
`Outer<string>.Inner.Touch()`, and parameterless constructors `new Nested<int>()`
vs `new Nested<string>()`).

- **Receiver chain + unsubstituted declaration signature:** `CreateMethodId`
  normalizes method-level type arguments via `ConstructedFrom` (so
  `Nested<int>.Map<string>` and `Nested<int>.Map<bool>` still share one ID),
  encodes the full outer-to-inner constructed generic receiver chain on the
  containing type when constructed (fixing nested generic containing types in
  both receiver keys and `TypeKey`), and encodes parameter/return types from
  `OriginalDefinition` so same-receiver overloads such as `Box<int>.Take(T)` and
  `Box<int>.Take(int)` cannot collide. Non-generic methods and open generic
  declarations retain the canonical `OriginalDefinition` containing type key.
- **Navigation back to the generic declaration:** `CreateNamedTypeId` and
  `ContainingSymbolId` continue to normalize to `OriginalDefinition` (such as
  `Outer.Nested<T>`). For constructed generic-receiver methods whose `SymbolId`
  differs from `OriginalDefinition`, `SymbolIdentity.DeclarationSymbolId` (and
  fact property `{role}DeclarationSymbolId`, persisted in nullable SQLite
  column `symbols.declaration_symbol_id`) points directly to the open generic
  declaration ID (`Outer.Nested<T>.Touch()` / `Outer.Nested<T>.Take(T)`).
  `ReverseImpactTraversal` uses this explicit declaration linkage so queries
  seeded on an open generic declaration (or multi-hop paths traversing one)
  include callers across constructed receivers, while queries seeded on a
  specific constructed receiver stay scoped to that receiver.
- **Compatibility:** Bumps `ToolVersion` to `tracemap-milestone18` and bumps
  `CSharpSemanticExtractor` (`0.25.0`), `CSharpPropertyMappingExtractor`
  (`0.3.0`), `FrameworkMigrationEvidenceExtractor` (`0.3.0`), and
  `SourceMetadataReconciliationExtractor` (`0.3.0`). Combined edge and path
  comparisons refuse paired scans crossing any C# method identity generation
  (milestone < 17 `v1`, milestone 17 `v2`, milestone >= 18 `v3`), even under
  `--allow-identity-mismatch`. Rescan both revisions before comparing edges or
  paths.
- **Scope boundary (related member paths):** Constructors go through
  `CreateMethodId` and gain constructed-receiver disambiguation automatically.

## C# constructed generic receiver identity for properties, fields, and events in milestone 19

Starting in milestone 19 (`csharp-semantic/0.26.0`, `csharp-property-mapping/0.4.0`,
`source-metadata-reconciliation/0.4.0`), `CSharpSymbolIdentityProvider` writes
`csharp property v2`, `csharp field v2`, and `csharp event v2` IDs using the
same constructed-receiver + `OriginalDefinition`-signature + `DeclarationSymbolId`
contract introduced for methods in milestone 18:

- `CreatePropertyId` encodes the constructed generic receiver chain on
  `ContainingType` and formats indexer parameters (including `RefKind`) and
  property type from `property.OriginalDefinition`, keeping `Box<int>.Count`
  vs `Box<string>.Count` and `Box<int>.this[T]` vs `Box<int>.this[int]`
  disjoint.
- `CreateFieldId` normalizes named tuple elements via `CorrespondingTupleField`
  and encodes the constructed generic receiver chain with `OriginalDefinition`
  field type, preserving distinct identities for `Box<int>.SharedField`,
  static/const fields, and nested enum fields (`Outer<int>.Mode.A`).
- `CreateEventId` encodes the constructed generic receiver chain with
  `OriginalDefinition` event type.
- `TryCreateDeclarationSymbolId` emits `DeclarationSymbolId` for constructed
  properties, fields, and events so `ReverseImpactTraversal` and SQLite
  `symbols.declaration_symbol_id` navigate back to the open generic declaration.
- `CombinedDependencyDiff` advances to generation 4 (`milestone >= 19`) and
  refuses edge/path comparisons across milestone 18 and milestone 19.

## Type parameter shadowing disambiguation in milestone 20

Starting in milestone 20 (`csharp-semantic/0.27.0`, `vb-semantic/0.15.0`,
`csharp-property-mapping/0.5.0`, `source-metadata-reconciliation/0.5.0`),
both `CSharpSymbolIdentityProvider.TypeKey` and
`VisualBasicSymbolIdentityProvider.TypeKey` encode `ITypeParameterSymbol` with
its `TypeParameterKind` (`type`, `method`, or `cref`) and cumulative
ECMA-335-aligned ordinal (`typeParameter:{kind}:{ordinal}:{name}`):

- Disambiguates shadowed method vs enclosing type parameters (`Box<T>.M<T>(T)`
  vs `Box<T>.M<U>(T)`), nested generic type parameters (`Outer<T>.Inner<T>`),
  and nested generic local functions.
- `CombinedDependencyDiff` advances to generation 5 (`milestone >= 20`) and
  refuses edge/path comparisons across milestone 19 and milestone 20.
