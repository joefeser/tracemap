# PostgreSQL Permission Prerequisite Evidence

TraceMap indexes supported permission statements and compares them
with static operation capability candidates. This is script-set evidence, not
an effective privilege calculator.

Permission statements are shared SQL grammar, so recognizing one does not
prove the engine. `GRANT`, `REVOKE`, `ALTER ... OWNER TO`,
`ALTER DEFAULT PRIVILEGES` and role membership carry the PostgreSQL statement
rule `database.postgres.permission.statement.v1` only when a scoped context
declaration or a dump/snapshot format control attributes the statement to
PostgreSQL. Otherwise the same fact is emitted under
`database.sql.permission.statement.v1` with an unknown engine, and its
unsupported-statement gaps use `database.sql.permission.gap.v1`. Both rules
project the same action, capability, object kind and opaque identities and add
`engineFamily`, `engineEvidence` and any `dialectMarkers` of the statement. A
grant that no explicit evidence attributes to PostgreSQL, engine-unknown or only
`inferred-distinctive-syntax`, has an unknown permission context, so
prerequisite coverage caps at `needs-owner-review` instead of
`present-in-scripts`.

The prerequisite registry applies to PostgreSQL-mechanism operations, so its
candidates stay under `database.postgres.permission.prerequisite.v1` and
`database.postgres.permission.coverage.v1`. Each candidate, coverage row and
gap carries the `engineFamily` and `engineEvidence` of its operation. A
candidate is complete only when explicit engine evidence, a scoped context
declaration or a dump/snapshot format control, attributes the operation to
PostgreSQL; an operation whose engine is unknown or only inferred from
distinctive syntax has `unknown` coverage with reason
`reduced-operation-evidence`, and a supporting grant that no explicit evidence
attributes to PostgreSQL has an unknown permission context
(`needs-owner-review`, `permission-context-unknown`). Declared roles alone do
not make either side PostgreSQL evidence, and neither does PostgreSQL-shaped
syntax such as `CREATE USER MAPPING` or `GRANT USAGE ON FOREIGN SERVER`.

In `report.md` the section is titled `PostgreSQL Permission Prerequisite
Evidence` when at least one row is attributed to PostgreSQL, and `SQL
Permission Prerequisite Evidence (engine not established)` otherwise. Both
tables carry an Engine column (`engineFamily` / `engineEvidence`) so an
inferred or unknown row is never read as PostgreSQL evidence.

The versioned `postgres-permission-prerequisites/v1` registry covers extension
creation, foreign server creation/usage, user mappings, foreign schema import,
foreign table creation, publication/subscription setup, and `pg_cron`
scheduling. Administrative capabilities remain `needs-owner-review`; registry
entries are deterministic review guidance rather than authoritative PostgreSQL,
RDS, provider, or version-specific authorization rules.

Supported statement evidence includes `GRANT`, `REVOKE`, `ALTER ... OWNER TO`,
`ALTER DEFAULT PRIVILEGES`, and role membership for database, schema, table,
sequence, routine, foreign-server, and foreign-wrapper categories. Raw object,
role, server, database, and infrastructure names are omitted. One-way keys from
non-secret SQL identifiers are used only where exact object linking is needed.
`present-in-scripts` requires compatible opaque object and principal identities;
when an operation does not expose enough identity or has reduced context,
coverage remains `unknown` instead of being mislabeled missing or present.

Coverage statuses are:

- `present-in-scripts`: compatible checked-in grant evidence exists;
- `missing-evidence`: no compatible statement was linked;
- `conflicting-evidence`: revoke or grant/revoke evidence conflicts;
- `unknown`: input identity, context, or parsing coverage is reduced;
- `needs-owner-review`: administrative capability, cross-file order, or
  statement order requires human validation.

`present-in-scripts` does not mean a permission is active, effective,
sufficient, or granted to the runtime role. The reducer does not simulate
transactions, branches, stored procedures, default privilege expansion, role
inheritance, RLS/policies, live catalog state, or cloud IAM. It never generates
or executes a grant and does not replace DBA/operator approval.
