# SQL Execution Context Evidence

TraceMap extracts deterministic intended execution-context evidence from
checked-in `.sql` files. It does not connect to a database, execute
SQL, inspect the active client tab, certify a script as safe, or replace
operator/DBA approval.

## Contract

The v1 contract identifier is `sql-execution-context/v1`. A script can declare
context in a companion JSON file named:

```text
<script>.sql.tracemap-sql-context.json
```

The root accepts only `schemaVersion` and `steps`. Each step requires a positive
`statementOrdinal` and may declare these closed fields:

- `engineFamily`: `postgresql` or `unknown`
- `serverRole`: `source`, `archive-target`, `admin`, or `unknown`
- `databaseRole`: `source-data`, `archive-data`, `admin`, `validation-only`, or
  `unknown`
- `schemaRole`: `application`, `archive`, `extension`, `unspecified`, or
  `unknown`
- `executionMode`: `manual`, `scheduled`, `validation-only`, or `unknown`
- `stepKind`: one of the cataloged setup, permission, validation, scheduled,
  destructive, or unknown step kinds
- `requiredCapabilities` and `stopConditions`: closed cataloged code arrays

Unknown fields, versions, values, duplicate ordinals, or malformed JSON produce
`database.sql.context.gap.v1` evidence and reduced coverage, whether or not the
SQL file holds a statement. Values from an invalid sidecar are not rendered.

The `engineFamily` vocabulary stays closed to `postgresql` and `unknown`.
A value outside it, such as `engine=sql-server`, is an invalid directive and
leaves the engine unknown. Extending the vocabulary would be a declaration-only
change and would not add parser support for another dialect. An explicit
`unknown` is a wildcard rather than a contradiction, so a sidecar `unknown`
takes precedence over a directive's `postgresql` and the engine stays unknown.

## Bounded Directive

For small scripts, a line immediately before a statement can use the exact
bounded grammar:

```sql
-- tracemap-sql-context: engine=postgresql server=admin database=admin schema=extension mode=manual step=extension-setup capabilities=create-extension stops=verify-active-connection
```

Keys and values are closed. Comma separates multiple capability or stop codes.
Ordinary comments are not declarations. A sidecar declaration has precedence;
conflicting declarations emit a gap.

A directive scopes exactly one statement: the first one whose first token is
on the next line, and only when no earlier statement ends on the directive's
own line. When several statements share that line, the later ones get no
declaration. A directive anywhere else scopes nothing and is recorded as an
`unattached-context-directive` gap instead of being ignored silently: a
detached line, the upper line of a stack of directives, a comment written after
another statement's text, or a directive in a file that holds no statement. An
invalid directive is reported the same way whether or not the file holds a
statement.

## Statement Inference and Engine Evidence

Recognizing a statement shape does not prove the database engine. TraceMap
classifies recognized shapes, including extension setup, FDW/server setup,
user mapping, schema import, foreign tables, grants/revokes, publications,
subscriptions, `pg_cron`, validation queries, and destructive operations, into
step kinds. It resolves the engine separately from evidence, strongest first:

- `declared`: a scoped directive or sidecar declares `engineFamily`. A valid
  declaration wins over weaker hints. When the declared engine meets syntax
  that engine rejects, TraceMap keeps the declaration and emits a
  `declared-engine-syntax-conflict` gap for review. A declaration of `unknown`
  is a wildcard that names no engine; it conflicts with no syntax and emits
  neither gap.
- `format-control`: the file carries an active `-- PostgreSQL database dump`
  header or a `-- tracemap-postgres-schema-snapshot: v1` directive. A statement
  whose syntax that engine rejects stays `unknown`.
- `inferred-distinctive-syntax`: the statement uses syntax only the PostgreSQL
  family accepts, such as dollar quoting, the `::` cast, `CREATE TYPE … AS
  ENUM`, extension or foreign-data statements, publications, subscriptions,
  `pg_cron`, `dblink` or `ILIKE`. This is an inference on the syntax candidate
  and never an attribution.
- `unknown`: shared grammar such as `SELECT`, `DROP TABLE`, `GRANT`, `DELETE`,
  `SHOW` or `TRUNCATE`, or conflicting markers without stronger evidence.

Every context fact carries `engineFamily` and `engineEvidence`, plus
`dialectMarkers` when categorical marker codes were observed. Markers record
PostgreSQL-distinctive syntax and syntax PostgreSQL rejects, including bracketed
identifiers, `IDENTITY(seed,increment)`, `TOP`, table hints, `GO` separators,
`AUTO_INCREMENT`, backticks, `WITHOUT ROWID`, `PRAGMA` calls and exclusive type
tokens. A batch separator is a line that holds nothing but `GO`; the markers are
read after comments and literals are removed, so `GO` inside either is text.
A conflict marker never comes from an identifier alone, so a column named
`rowversion`, `engine`, `top` or `pragma` does not override a declaration or a
format control:

- an exclusive type token counts only in a type position: the declaration part
  of a `CREATE`, `ALTER` or `DECLARE` statement before its first `SELECT`,
  ending where a type ends (a size, an initializer, a separator, a column
  option or the end of the declaration), inside `CONVERT(…)`, after the `AS` of
  a `CAST(…)` or `PARSE(…)` call, or as a bare `DEFAULT SYSDATE` in Oracle;
- a bracket is a delimited identifier only where an array subscript cannot
  stand, so `nums[idx]`, `nums [idx]` and `t.nums [i]` are subscripts while
  `SELECT [dbo].[t]` and `SELECT TOP 10 [Id]` are identifiers;
- `TOP` needs a count, a variable or a parenthesis, with or without whitespace
  before it; `ENGINE=` must follow a table element list or an `ALTER TABLE`
  name; `PRAGMA` must start its statement.

Because the same text is valid PostgreSQL, the positions above leave
documented limits. Not read as markers: a type declaration that follows a
subquery, an Oracle parameter typed after `IN` (`p IN NUMBER`), `SYSDATE` used
as a value (`SELECT SYSDATE FROM dual`), a `PRAGMA` inside a routine body, and
a bracketed alias that directly follows a closing parenthesis or bracket
(`COUNT(*) [Total]`). Read as a marker although it may be valid PostgreSQL: a
function called `top` and written with whitespace before its parenthesis
(`SELECT top (n) FROM t`), and a user-defined type or domain named like an
exclusive token (`CREATE DOMAIN nvarchar AS text`). Markers never name another
engine, and their absence proves nothing.
Common type tokens such as `int`, `varchar`, `text` or `timestamp` are never
engine evidence. A provider package reference near a SQL file is a dependency
hint; TraceMap does not establish which project owns a SQL file, so package
adjacency never changes `engineFamily`.

Unresolved server/database roles remain `unknown` and produce
missing-context evidence for context-sensitive steps. An unknown engine produces
`missing-context-evidence` for its step and reduced coverage.

Context facts store categorical metadata, line spans, rule IDs, evidence tiers,
commit SHA, extractor version, and a hash of structural tokens after comments
and quoted/dollar-quoted bodies are removed. They do not store raw SQL,
directive bodies, sidecar values, connection strings, credentials, scheduled
command bodies, or infrastructure identities.

## Human-Factor Boundary

The scan report groups ordered context rows and highlights transitions between
server, database, or execution modes. Every manual workflow still requires an
operator to verify the active connection, server, database, schema, and role.
Absence of a context gap is not a statement that a script is safe to run.
