# SQL Schema and Migration Evidence

TraceMap's bounded schema/migration extractor recognizes `CREATE TABLE`,
single-subcommand `ALTER TABLE ... ADD/DROP/RENAME COLUMN`,
`ALTER TABLE ... RENAME TO`, single-object `DROP TABLE`, supported named
constraints, simple `CREATE [UNIQUE] INDEX`, `CREATE TYPE ... AS ENUM`, and
`CREATE [OR REPLACE] FUNCTION/PROCEDURE` statements in checked-in `.sql`
files. It emits deterministic migration-file, migration-operation, table,
column, constraint, index, enum, routine, and snapshot facts with rule IDs,
Tier 2 evidence, repository-relative statement spans, commit-bound scan
provenance, extractor version, bounded coverage labels, and limitations.

## Engine attribution

Recognizing this grammar does not prove the database engine. TraceMap
recognizes each statement once and projects it through one of two surfaces,
chosen only by the engine evidence for that statement:

| Engine evidence | `engineEvidence` | Surface |
| --- | --- | --- |
| Scoped `-- tracemap-sql-context: engine=postgresql` directive or sidecar `engineFamily` | `declared` | `database.postgres.schema-migration.v1`, `Postgres*` fact types |
| Active `-- PostgreSQL database dump` header or `-- tracemap-postgres-schema-snapshot: v1` directive | `format-control` | Same PostgreSQL surface |
| Scoped `engine=unknown` directive or sidecar | `declared` with `engineFamily=unknown` | Same neutral surface as shared grammar; no conflict gap whatever the syntax |
| PostgreSQL-distinctive syntax only | `inferred-distinctive-syntax` | `database.sql.schema-migration.v1`, `Sql*` fact types, `engineFamily=postgresql` |
| Shared grammar, or markers that conflict with PostgreSQL | `unknown` or `conflicting` | Same neutral surface, `engineFamily=unknown` |

Both surfaces carry the same identities, operation kinds, statement hashes,
spans, coverage labels, and gap classifications. Every fact carries
`engineFamily` and `engineEvidence`, plus `dialectMarkers` when categorical
marker codes were observed. Portable DDL such as `CREATE TABLE orders (id int)`
has no engine evidence: it keeps its table, column, operation and file
evidence under the neutral surface and never becomes a PostgreSQL claim.

- **Declared evidence wins.** A valid scoped declaration decides the engine
  even where the statement's syntax disagrees. TraceMap keeps the PostgreSQL
  projection and emits an `EngineSyntaxConflict` gap for review. A declaration
  cannot rescue a failed parse: an unsupported or incomplete statement stays a
  gap. A declaration of `engine=unknown` names no engine, so it conflicts with
  no syntax and emits no gap.
- **Format control is file-level.** The dump header or snapshot directive
  attributes every statement in the file. A statement carrying syntax
  PostgreSQL rejects stays engine-unknown with `engineEvidence=conflicting`
  and an `EngineSyntaxConflict` gap. A marker inside a string literal or a
  block comment is not an active control.
- **Distinctive syntax is an inference.** Dollar quoting, the `::` cast,
  `CREATE TYPE … AS ENUM`, extension and foreign-data statements, publications,
  subscriptions, `pg_cron`, `dblink` and `ILIKE` set
  `engineFamily=postgresql` with `engineEvidence=inferred-distinctive-syntax`.
  They never promote a fact to the PostgreSQL surface.
- **Markers do not name engines.** `dialectMarkers` lists categorical codes for
  observed PostgreSQL-distinctive syntax and for syntax PostgreSQL rejects:
  bracketed identifiers, `IDENTITY(seed,increment)`, `TOP`, table hints, `GO`
  batch separators (a line that holds nothing but `GO`, read after comments and
  literals are removed), `AUTO_INCREMENT`, backticks, `WITHOUT ROWID`, `PRAGMA`
  calls and exclusive type tokens. A conflict marker never comes from an
  identifier alone: a type token counts only in a type position, a bracket is a
  delimited identifier only where an array subscript cannot stand (whitespace
  before the bracket included), and `TOP`, `ENGINE=` and `PRAGMA` are anchored
  to the syntax that defines them, so a column named `rowversion`, `engine`,
  `top` or `pragma` keeps valid DDL attributed. The exact positions and known
  misreads are in [SQL Execution Context](SQL_EXECUTION_CONTEXT.md). Markers do not identify another engine, and their
  absence proves nothing. Common type tokens such as `int`, `varchar`, `text`,
  `bigint` or `timestamp` are never engine evidence.
- **Dependency hints do not attribute.** A provider package reference near a
  SQL file is a dependency hint. TraceMap does not establish which project owns
  a SQL file, so package adjacency never changes `engineFamily`.

A migration-file fact requires at least one recognized statement. Its evidence
hash covers only recognized statement hashes in source order, including
partially supported CREATE TABLE operations. Unsupported or incomplete DDL
alone produces gaps. The file is a `PostgresMigrationFileDeclared` only when
every recognized statement is attributed; otherwise it is a
`SqlMigrationFileDeclared` whose `engineFamily` is `postgresql` only when every
recognized statement inferred it.

Checked-in schema snapshots are recognized only when an active line comment
contains the standard `-- PostgreSQL database dump` header or the explicit
`-- tracemap-postgres-schema-snapshot: v1` directive. A filename such as
`schema.sql` is not enough. Snapshot facts retain format, recognized bounded-DDL
count, aggregate unsupported-DDL count, reduced/full bounded coverage, and an
explicit source-database-identity omission. Comments, database names, server
names, and raw dump text are not projected.

Unsupported `CREATE`, `ALTER`, `DROP`, and `TRUNCATE` families inside an
explicit snapshot are summarized by categorical family and count. Snapshot
coverage becomes reduced, but supported table/column/constraint/index/enum/
routine and migration-operation evidence remains useful. This does not verify
how the dump was generated, whether it is complete or current, whether it can
be restored, or whether it matches a live database.

## Recognizer limits

The supported identities use unquoted ASCII identifiers only. Schema, table,
column, constraint, reference, index, access method, enum, routine, and rename
identities fold to lowercase. That is the bounded grammar's identity
normalization, not an engine-specific identifier claim, and it may not match
the target engine's identifier semantics. Quoted identifiers remain masked,
and unsupported identities produce gaps. The extractor does not model server
identifier-length limits, truncation, or search paths. Constraint coverage is
limited to explicitly named primary-key, unique, and foreign-key clauses at the
top level of supported `CREATE TABLE` statements or in single-subcommand
`ALTER TABLE ... ADD CONSTRAINT` statements. Index coverage is limited to simple
column lists; sort/null ordering is accepted but not modeled. It does not model
column types, defaults, generated expressions, inline column constraints,
check/exclusion expressions, foreign-key actions, expression/partial/include
indexes, enum labels, routine signatures, parameters, return declarations,
languages, bodies, EF Core/Npgsql migration APIs, or execution graphs.
Incomplete or unsupported shapes inside the recognized DDL families emit the
surface's gap rule rather than invented objects. Single ADD COLUMN and named
ADD CONSTRAINT operations accept an optional `ONLY` before the table. ADD
COLUMN requires a complete unquoted name and an unquoted type token. The rest of
the type and its modifiers are not validated. Multi-subcommand `ALTER TABLE`
statements are therefore gaps instead of partially reported first-column
evidence. A `CREATE TABLE` statement containing both supported and deferred
top-level clauses retains its supported table and column facts while also
emitting an explicit reduced-coverage gap.

### Partial CREATE TABLE coverage

Starting with `postgres-schema-migration/0.7.2` (#1037), both schema surfaces
report one Tier 4 `CreateTableClauseUnsupported` gap per partially understood
statement. For the following patterns its `clauseKinds` property is a sorted,
comma-separated set of fixed labels. Repeated occurrences collapse within that
statement. The labels describe syntax only.

| Observed shape | Label |
| --- | --- |
| Column DEFAULT | `column-default` |
| GENERATED or top-level AS (...), including omitted storage modifiers | `generated-column` |
| Column COLLATE | `collation` |
| Column ON UPDATE outside a reference action | `on-update` |
| AUTO_INCREMENT | `auto-increment` |
| Trailing PARTITION BY RANGE, LIST or HASH with parentheses | `partition-by` |
| Trailing WITH (...) | `with-options` |
| Trailing INHERITS (...) | `inherits` |

The recognizer inspects top-level tokens in masked column definitions and
balanced option groups after the column list. It does not validate types,
expressions, option arguments or dialect-specific combinations. A label
cannot establish a dependency or an effective value. Unlisted attributes can
still go undetected. No option values, expressions or collation names are
copied into the gap. An engine conflict may independently produce its own gap.

For example, `CREATE TABLE t (v int DEFAULT 1) WITH (fillfactor=70);`
retains the table and column, contributes its statement hash once and reports
`column-default,with-options`. The same statement without these clauses has
no clause gap. Previously both appeared fully recognized. An older index without
a gap cannot prove the absence of these clauses. Rescan to compare coverage.
A changed gap payload can change its fact ID.

Inline constraints and LIKE alone retain the existing generic classification
without a category list. Unsupported suffixes such as TABLESPACE reject the
whole statement with `UnsupportedSchemaDdlShape` and do not contribute a
recognized hash. The separate ALTER TABLE ADD COLUMN rule remains unchanged.
Its type tail has no equivalent attribute coverage.

Drop and rename coverage retains only safe unquoted source identity, safe new
identity for renames, and categorical `cascade`, `restrict`, or `unspecified`
drop behavior. Multi-object drops, quoted identifiers, and broader destructive
DDL forms emit gaps. These facts do not establish dependency effects, data loss,
rollback behavior, or that any operation ran.

Raw SQL, snippets, literals, connection material, and unsupported identifiers
are not stored on these facts. Enum values and routine bodies are always
omitted. The evidence is checked-in design intent only.

Table, column, constraint, and index facts on either surface may participate in
`--sql-schema-delta` matching as `sql-schema-metadata`. Both surfaces use the
same identity matching: names compare case-insensitively, punctuation such as
`_` and `$` is significant, and a supplied schema must match an explicit
schema. A match names the fact type of the surface that carried it, so an
engine-unknown match is never reported as a PostgreSQL fact. These findings
remain review-tier. Generic SQL query and mapping evidence uses separate
heuristic matching and cannot prove object identity for any engine.

The database design review packet lists engine-unknown schema evidence beside
PostgreSQL-attributed evidence and shows each item's `engineFamily` and
`engineEvidence`. Its "no compatible evidence" gap is emitted only when the
index holds neither.

## Comparing scans

`postgres-schema-migration/0.6.0` folded unquoted identities, changed ADD
coverage, and limited migration-file hashes to recognized statements.
`postgres-schema-migration/0.7.1` and `sql-execution-context/0.2.1` treat
standalone `GO` lines outside comments, literals, and dollar-quoted bodies as
statement batch boundaries in the shared SQL splitter while preserving the
`go-batch-separator` dialect marker, report out-of-range sidecar ordinals as
`unattached-context-sidecar-step` gaps, and withhold ambiguous v1 sidecar
ordinals affected by `GO` boundary changes (`ambiguous-context-sidecar-ordinal`)
from both context declarations and PostgreSQL engine attribution. Files without
standalone `GO` lines keep identical ordinals, spans, and migration-file hashes.

`postgres-schema-migration/0.7.0` requires explicit engine evidence for the
PostgreSQL surface. The same statement yields the same identity, operation,
span and statement hash as before, but a file without a scoped declaration or
a format control now produces `Sql*` facts under
`database.sql.schema-migration.v1` instead of `Postgres*` facts. Every fact
gains `engineFamily` and `engineEvidence`. The file hash formula is unchanged,
but fact IDs are not: the fact ID covers a fact's properties, so the new engine
properties give every fact of these extractors a new ID. Join across versions on
rule ID, fact type, file path, span, target symbol and statement hash, not on
fact ID.
`sql-execution-context/0.2.0` stops assigning `postgresql` to recognized
portable shapes and adds `engineEvidence`, `dialectMarkers` and the
`declared-engine-syntax-conflict` gap. `postgres-permission-evidence/0.2.0`
emits portable permission statements under the engine-unknown
`database.sql.permission.*` rules unless engine evidence attributes them, and
stamps its prerequisite candidates, coverage rows and gaps with the operation's
`engineFamily` and `engineEvidence`. `postgres-archive-link/0.1.1` applies the
same stamp to archive-link surfaces, prerequisites, edges and gaps; its grammar
is unchanged and still keyed on PostgreSQL-mechanism syntax.

An earlier index built by `postgres-schema-migration/0.5.0` or
`sql-execution-context/0.1.0` carries PostgreSQL labels that were produced by
grammar recognition alone. Treat those labels as producer-specific
observations, not as engine evidence. Consumers that join on `Postgres*` fact
types or `database.postgres.*` rule IDs will not see the engine-unknown
evidence of a new scan; consumers that need schema structure regardless of
engine must read both surfaces. Archive-link and permission-prerequisite facts
from `postgres-archive-link/0.1.0` and `postgres-permission-evidence/0.1.0`
have no engine properties; an absent `engineFamily` means the producer predates
engine evidence and must not be read as `postgresql`.

Original statement evidence hashes still reflect the masked, case-preserving
SQL. Earlier indexes may contain mixed-case spellings or file facts based on
unsupported statements alone. Review matching accepts historical mixed-case
names but cannot recover missing or incorrectly extracted information.

The .NET `sql-shape/0.2.0` extractor also recognizes simple delimited table
components in static SELECT, INSERT, UPDATE, and DELETE statements. This
metadata preserves spelling because it spans dialects. The shared v1 hash
still masks double quotes and can coincide across different table names.
Other adapters may return less metadata for the same hash.

Preserve historical indexes and regenerate both sides of a comparison with
the same scanner build. Check the evidence extractor IDs and versions on
each side. An input-based `scanId` alone cannot show that the extractors
used the same rules. A new target, changed fact ID, or changed file hash
across versions may reflect extraction changes alone.

Static evidence does not prove that a migration ran, statements ran in order, a live object
exists, an index is selected, uniqueness or referential integrity holds,
schemas are compatible, data is correct, permissions are sufficient, rollback
works, production uses the object, or a release is safe or approved.
