# Customer-local modernization PoC — TraceMap handoff

Status: planned, November 24, 2026.

[Canonical plan and all stories](https://github.com/joefeser/who-decides/issues/41).

The first milestone proves local Chopin and Who-Decides operation with SQLite, local identities, a model-free worker, blocked outbound networking, durable human decisions, and restart recovery. TraceMap integration follows the [local acceptance gate](https://github.com/joefeser/who-decides/issues/43).

## Tasks

- [ ] [Reconcile stale specifications and modernization status](https://github.com/joefeser/tracemap/issues/953)
- [ ] After the local gate, [qualify a public Web Forms fixture and retained evidence handoff](https://github.com/joefeser/tracemap/issues/952).

Reuse workspace collection, compiled/source evidence, the existing DNN corpus, and normal manifests, JSON, SQLite, Markdown, and logs. Keep source identity, rule IDs, tiers, coverage, and gap reasons intact when findings become cards. Approval records a human choice and cannot upgrade an unresolved scanner fact into proven execution.

The first fixture should cover one read/edit/save operation across frontend, backend, and data access. DNN Form and List is a candidate pending build/runtime/license qualification. Existing static DNN corpus evidence alone does not establish runnable application acceptance. Existing work includes [#651](https://github.com/joefeser/tracemap/issues/651), [#861](https://github.com/joefeser/tracemap/issues/861), [#755](https://github.com/joefeser/tracemap/issues/755), and [#908](https://github.com/joefeser/tracemap/issues/908).

## Documentation review findings

The Base44 implementation-state header says review/merge pending despite subsequent delivery receipts. Reconcile the specific historical entries against PRs and issue comments. Preserve cross-repository acceptance conditions such as #713's outstanding downstream receipt. Inventory other old prompts and specs before proposing removal. Record source, conflicting wording, verified status, and proposed correction for each.

The Chopin GitHub identity restriction was a scope choice for a previous bridge. The owner now explicitly requests an independent local profile. Who-Decides' existing local-owner candidate remains scoped to its fixed model-free probe. Neither historical rule should silently become the scope of this new migration experiment.

Keep customer artifacts, logs, and state local. Public stories and proof summaries use public or synthetic inputs. Derived machine-readable receipts must bind their generator and bounded input hashes; public receipts hash privacy-projected inputs.

