# PostgreSQL Schema and Migration Evidence

TraceMap's bounded PostgreSQL schema/migration extractor recognizes explicit
`CREATE TABLE`, single-subcommand `ALTER TABLE ... ADD/DROP/RENAME COLUMN`,
`ALTER TABLE ... RENAME TO`, single-object `DROP TABLE`, supported named
constraint, simple `CREATE [UNIQUE] INDEX`, `CREATE TYPE ... AS ENUM`, and
`CREATE [OR REPLACE] FUNCTION/PROCEDURE` statements in checked-in `.sql`
files. It emits deterministic migration-file, migration-operation, table,
column, constraint, index, enum, and routine facts with rule IDs, Tier 2 evidence,
repository-relative statement spans, commit-bound scan provenance, extractor
version, bounded coverage labels, and limitations.

A migration-file fact requires at least one projected operation. Its evidence
hash covers only projected statement hashes in source order, including
partially supported CREATE TABLE operations. Unsupported or incomplete DDL
alone produces gaps. Shared SQL syntax cannot establish the engine dialect.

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

The supported PostgreSQL identities use unquoted ASCII identifiers only.
Schema, table, column, constraint, reference, index, access method, enum,
routine, and rename identities fold to lowercase. Quoted identifiers remain
masked, and unsupported identities produce gaps. The extractor does not model
server identifier-length limits, truncation, or search paths. Constraint
coverage is limited to explicitly named primary-key, unique, and foreign-key
clauses at the top level of supported `CREATE TABLE` statements or in
single-subcommand `ALTER TABLE ... ADD CONSTRAINT` statements. Index coverage
is limited to simple column lists; sort/null ordering is accepted but not
modeled. It does not model column types, defaults, generated expressions,
inline column constraints, check/exclusion expressions, foreign-key actions,
expression/partial/include indexes, enum labels, routine signatures,
parameters, return declarations, languages, bodies, snapshots, EF Core/Npgsql
migration APIs, or execution graphs. Incomplete or unsupported shapes inside
the recognized DDL families emit
`database.postgres.schema-migration.gap.v1` rather than invented objects.
Single ADD COLUMN and named ADD CONSTRAINT operations accept an optional
`ONLY` before the table. ADD COLUMN requires a complete unquoted name and
an unquoted type token. The rest of the type and its modifiers are not validated.
Multi-subcommand `ALTER TABLE` statements are therefore gaps instead of
partially reported first-column evidence. A `CREATE TABLE` statement containing
both supported and deferred top-level clauses retains its supported table and
column facts while also emitting an explicit reduced-coverage gap.

Drop and rename coverage retains only safe unquoted source identity, safe new
identity for renames, and categorical `cascade`, `restrict`, or `unspecified`
drop behavior. Multi-object drops, quoted identifiers, and broader destructive
DDL forms emit gaps. These facts do not establish dependency effects, data loss,
rollback behavior, or that any operation ran.

Raw SQL, snippets, literals, connection material, and unsupported identifiers
are not stored on these facts. Enum values and routine bodies are always
omitted. The evidence is checked-in design intent only.
Table, column, constraint, and index facts may participate in
`--sql-schema-delta` matching as `sql-schema-metadata`. These findings remain
review-tier. PostgreSQL structural table and column matches compare names
case-insensitively and retain punctuation, including `_` and `$`. A supplied
schema must match an explicit schema. Generic SQL query and mapping evidence
uses separate heuristic matching and cannot prove PostgreSQL object identity.

## Comparing scans

`postgres-schema-migration/0.6.0` changes structural identities, ADD coverage,
and the set of statements contributing to migration-file hashes. Original
statement evidence hashes still reflect the masked, case-preserving SQL.
Earlier indexes may contain mixed-case spellings or file facts based on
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
