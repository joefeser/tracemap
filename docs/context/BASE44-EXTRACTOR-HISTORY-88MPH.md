# Why TraceMap's Base44 extractors were built

Prepared for the 88mphServer agent on November 24, 2026.

TraceMap's Base44 work began as an independent check on 88mph's migration pipeline. It expanded when real application failures and comparisons between the two source analyzers exposed missing operations, incomplete payload descriptions, and unsafe schema assumptions. Each expansion aimed to give 88mph more source-backed evidence and explicit reasons for uncertainty.

This history reconstructs intent from GitHub issues, PR descriptions, issue comments, and checked-in contracts and validation receipts. Historical counts describe particular source and producer revisions. Current producer admission and application readiness require current receipts.

## July 2026 — independent evidence for onboarding

On July 17, TraceMap issue #484 and 88mphServer issue #306 recorded the producer and consumer halves of the same problem. The onboarding pipeline discovered application capabilities, translated them into runtime and migration artifacts, and evaluated its own completeness. A shared omission could survive all three steps. Operators needed an independent inventory of frontend calls, backend functions, SDK operations, entities, packages, environment access, provider targets, and analysis gaps. The stories also called for before/after packet comparisons and source-bound paths across generated artifacts. [TraceMap #484](https://github.com/joefeser/tracemap/issues/484), [88mphServer #306](https://github.com/joefeser/88mphServer/issues/306)

The ownership split was explicit. TraceMap supplied deterministic static facts, paths, differences, coverage, and gaps. 88mph owned onboarding policy, compatibility reconciliation, runtime and browser proof, deployment, and readiness. HarborMusic, DigitalTwin-Fork, and ShopGenie-Fork supplied cross-application checks so the adapter remained reusable. [Original consumer requirements](https://github.com/joefeser/88mphServer/issues/306)

PR #494 delivered the initial adapter. Consumer cross-validation then reopened #484 after finding missing lowercase `appLogs` and `analytics` roots, `users.*` calls, service-role integration boundaries, and SDK subpath imports. PR #496 corrected those gaps. This established the recurring workflow of comparing independent inventories and turning concrete disagreements into extractor work. [PR #494](https://github.com/joefeser/tracemap/pull/494), [cross-validation findings](https://github.com/joefeser/tracemap/issues/484#issuecomment-5018862944), [PR #496](https://github.com/joefeser/tracemap/pull/496)

## September 2026 — valid CRUD exposed incorrect schema assumptions

The next major expansion followed ShopGenie failures. Executable create paths omitted fields treated as required, submitted decimals where generated storage expected integers, and wrote fields absent from schema documentation. The reverse-engineer incident record identifies `database-schema.md` constraints and types becoming operational authority as the underlying problem. [Reverse-engineer #39](https://github.com/joefeser/88mphServer-Base44-reverse-engineer/issues/39)

The September 1 backlog connected the corrective work across repositories. The 88mph epic required source-backed entity compatibility and local runtime proof. TraceMap #713 required independent evidence about field presence, value classes, payload construction, queries, and ambiguity. An entity/method inventory alone could not expose all the contradictions that caused valid CRUD to fail. [88mphServer #590](https://github.com/joefeser/88mphServer/issues/590), [TraceMap #713](https://github.com/joefeser/tracemap/issues/713)

The resulting implementation sequence is documented in #713's comments.

| Evidence gap | Response and historical record |
| --- | --- |
| Operations needed field-presence, type, construction, and ambiguity evidence | [Payload shape PR #717](https://github.com/joefeser/tracemap/pull/717) |
| Matching filter field names did not establish matching operators, sort direction, pagination, or selection | [Query semantics PR #718](https://github.com/joefeser/tracemap/pull/718) |
| Three ShopGenie operations disappeared when the SDK client was passed into a helper | [Injected-client PR #719](https://github.com/joefeser/tracemap/pull/719) and [88mph replay PR #617](https://github.com/joefeser/88mphServer/pull/617) |
| Runtime query operands needed an explicit deferred representation | [Runtime-deferred query PR #720](https://github.com/joefeser/tracemap/pull/720) |

The injected-client correction brought the inventories into agreement on all 1,371 operation keys in that particular ShopGenie replay. Query and payload completeness still had their own gaps. A later query replay reported agreement on 734 descriptor keys and payloads, with one root filter binding still blocked. These receipts explain why operation counts and semantic completeness were tracked independently. [Inventory replay](https://github.com/joefeser/tracemap/issues/713#issuecomment-5561823261), [query replay](https://github.com/joefeser/tracemap/issues/713#issuecomment-5562027218)

## PR #752 — UI evidence and its direct 88mph consumer

TraceMap PR #752 added `Base44UiInputSemantics` under `base44.ui-input-semantics.v1`, using the descriptor `88mph.base44-ui-input-semantics.v1`. It captured controls, value classes, submitted entity/field correlations, validation hints, and representative select values. Correlations required supported source bindings, with partial and unresolved results retained explicitly. [TraceMap PR #752](https://github.com/joefeser/tracemap/pull/752)

The September 12 validation receipt shows the practical purpose. It recovered decimal evidence from submitted price/cost expressions, including three `parseFloat(row.cost)` operations into `MaterialItemPriceBreak.price`. Its final recorded replay contained 1,232 UI semantics facts, with 722 proven payload correlations, 493 partial controls, and 17 unresolved controls without a field/value binding. Cross-component handlers accounted for much of the remaining uncertainty. These are the refreshed receipt's counts, which differ from the initial PR description. [ShopGenie UI validation receipt](https://github.com/joefeser/tracemap/blob/dev/docs/validation/base44-shopgenie-ui-input-semantics-2026-09-12.md)

**The direct downstream connection is 88mphServer PR #634, “Consume TraceMap UI input semantics in onboarding.”** It added `onboard --tracemap-evidence`, bound packets to `--accepted-source-sha256`, and consumed proven numeric/decimal UI evidence to widen compatible runtime entity field types. The PR also recorded local onboarding and package/Docker proof evidence. [88mphServer PR #634](https://github.com/joefeser/88mphServer/pull/634)

The contract deliberately limits what each observation can authorize.

| Observation | Intended use |
| --- | --- |
| Proven numeric or decimal submitted-value evidence | Widen compatible accepted storage values |
| UI `required`, `min`, `max`, `pattern`, or `maxLength` | Test-validation evidence |
| Select option literals | Representative smoke-test values |
| Date or datetime controls | Evidence about UI value classes |
| Ambiguous entity/field correlation | Explicit partial or unresolved result with a reason |

The descriptor records `storageAuthority=widening-only-never-narrowing`, `validationAuthority=test-validation-only`, and representative option authority. These restrictions preserve valid application behavior while preventing a UI hint from silently becoming a database constraint. [UI input semantics contract](https://github.com/joefeser/tracemap/blob/dev/docs/BASE44_UI_INPUT_SEMANTICS_V1.md)

The exact initiating chat for #752 has not been recovered. Its description contains no explicit closing-issue reference. Its implemented behavior, validation receipt, and consumer PR establish its purpose and use. Its placement within the broader schema-correction effort is contextual reconstruction rather than a verified direct parent-issue link.

## October 2026 — consolidate evidence and preserve admission identity

PR #874 consolidated a previously un-PR'd 88mph evidence chain covering exact SDK callsite identities, runtime client aliases, pagination, query transforms, conditional spreads, and guarded computed payload fields. It added bounded module-local helper-return analysis and required UI facts to have matching packet source-authority facts. The PR describes the producer version transition to `base44-evidence/0.18.0` and distinguishes it from earlier externally pinned identities. [TraceMap PR #874](https://github.com/joefeser/tracemap/pull/874)

This matters when recovering older work. A branch's extractor version, its source commit, and the version admitted by the host may differ. The PR's 206/206 reconciliation result used locally extended trust entries and a simulated SDK review entry. The receipt explicitly identified downstream admission as follow-up work. The later #713 comment likewise kept cross-repository acceptance open pending an 88mph receipt. [PR #874 receipt and follow-ups](https://github.com/joefeser/tracemap/pull/874), [#713 acceptance note](https://github.com/joefeser/tracemap/issues/713#issuecomment-6730314917)

## How an 88mph agent should use this history

1. Start with #484 and #306 for the product boundary, then #713 and #590 for the failure cases that drove richer evidence.
2. For UI evidence, read #752 together with consumer #634 and the versioned UI contract.
3. Bind comparisons to the same accepted source and exact producer, extractor, SDK, and artifact identities. Consult the host's current admission records before using historical versions.
4. Keep operation inventory, payload/query completeness, and runtime compatibility as individually evidenced results. Preserve every partial or unresolved state and its reason.
5. Use executable source and reviewed SDK behavior to establish contracts. Documentation can corroborate or expose contradictions. Unknown fields, dynamic values, and incomplete coverage must retain their uncertainty.
6. Require the applicable runtime, browser, persistence, and deployment receipts before advancing readiness claims. Static producer agreement supplies evidence for those checks.

The maintained entry points are the [Base44 adapter contract](https://github.com/joefeser/tracemap/blob/dev/docs/BASE44_STATIC_EVIDENCE_ADAPTER.md), [SDK callsite identity contract](https://github.com/joefeser/tracemap/blob/dev/docs/BASE44_SDK_CALLSITE_IDENTITY_V1.md), and [implementation state](https://github.com/joefeser/tracemap/blob/dev/.kiro/specs/base44-static-evidence-adapter/implementation-state.md). Versioned documents and dated implementation notes should be interpreted against the exact producer being consumed.
