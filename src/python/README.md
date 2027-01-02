# TraceMap Python Adapter

`tracemap-py` scans Python repositories into TraceMap-compatible artifacts:

```text
scan-manifest.json
facts.ndjson
index.sqlite
report.md
logs/analyzer.log
```

Install locally from source:

```bash
cd src/python
python -m pip install -e '.[dev]'
tracemap-py scan --repo ../../samples/python-fastapi-sample --out ../../.tracemap-python
```

Use the existing .NET CLI for reducer/export/combine/endpoint workflows:

```bash
dotnet run --project ../dotnet/TraceMap.Cli -- reduce \
  --index ../../.tracemap-python/index.sqlite \
  --contract-delta ../../samples/contract-deltas/python-fastapi.order-status.json \
  --out ../../.tracemap-python/impact-report.md
```

The MVP uses AST/package/config evidence only. It does not import target modules, run framework startup, execute decorators, install dependencies, or claim full semantic coverage.

### Invocation witnesses

For named AST calls, correlate InvocationName and CallEdge by occurrenceId
within one scan. The py1- suffix is the first 32 hex digits of SHA-256 over
UTF-8 `relativePath|startLine|startByteColumn|endLine|endByteColumn`.
Evidence lines are one-based. AST columns are zero-based UTF-8 bytes per
line, with exclusive end, even when the input is read as Unicode. A tab is one
byte and a supplementary code point takes four. LF and CRLF delimit lines.
Missing positions or historical IDs are unknown. Re-scan for site comparisons.
This is syntax evidence only. Unresolved imports do not bind calls. Invalid
files can produce gaps without recovered calls, while valid siblings remain.

### Python coverage

The source denominator counts inventoried `.py` files after include and exclude
filters. Oversized files and read or parse failures stay in the denominator.
Stubs are outside it. A valid sibling still contributes AST facts when a file
fails. A project file or lockfile does not establish compile-set membership.

Each parsed `import` or `from ... import` statement produces one Tier4Unknown
`AnalysisGap` under `python.ast.import-resolution.v1`. The statement count
includes relative, conditional and nested imports. An alias list counts once.
Dynamic calls are outside this count. Evidence lines and UTF-8 byte columns
locate the statement even when two share a line. The manifest summarizes
`PythonImportResolutionNotAttempted` once when any statements are present.
The reason is `static-syntax-only`. Neither package declarations nor the
absence of a local module proves whether an import will succeed.

The standalone and project regression fixtures on `5cb64f165` retained a
valid sibling call with zero import-resolution gaps. Both now report four
unassessed import statements and one parsed source out of three. Both retain
`FailedOrPartial` coverage.

### Package roots, unsupported layouts, and identity compatibility

`python-adapter/0.5.0` (`python-inventory/0.2.0`, `python-ast/0.6.0`) resolves
package roots per nearest enclosing manifest directory using conventional `src/`
roots (when `src/__init__.py` is absent) and bounded static packaging metadata
from `pyproject.toml` and `setup.cfg` only:

- Setuptools (`[tool.setuptools.package-dir]`, `[tool.setuptools] packages`,
  `[tool.setuptools.packages.find]`, and `setup.cfg` `[options] package_dir`,
  `[options.package_dir]`, `packages`, `find:`, `find_namespace:`)
- Poetry (`[tool.poetry] packages` with `include` / `from`)
- Hatch (`[tool.hatch.build.targets.wheel]` `sources` prefix stripping and
  `packages`)
- PDM (`[tool.pdm.build] package-dir`)
- Flit (`[tool.flit.module] name`)

Unsupported or unproven layouts never execute `setup.py` or build backends and
emit explicit `Tier4Unknown` `AnalysisGap` facts under
`python.ast.dynamic-boundary.v1` (plus manifest `knownGaps`):

- `PythonAmbiguousPackageRoot`: nested `__init__.py` package below a manifest or
  repo root (such as `ns/alpha/__init__.py` with a bare `pyproject.toml`, a
  `setup.py`-only project, `setup.cfg` `packages = find:` without namespace
  discovery, `--no-metadata`, or a skipped/unparseable manifest) where static
  evidence cannot distinguish a flat PEP 420 namespace from a custom source
  root.
- `PythonConflictingPackageRoot`: incompatible static root declarations across
  `pyproject.toml`/`setup.cfg`/tool tables or a declared source root that itself
  contains `__init__.py`.
- `PythonUnsupportedPackageRoot`: non-identity `package-dir` mappings (such as
  `"demo" = "renamed_dir"`), Poetry `to=` or Hatch non-empty `sources`
  relocations, missing/excluded/repo-escaping declared roots, or malformed
  static root config.

Identity compatibility: `src/` layouts, regular flat packages, nested projects,
and custom `package-dir` roots (`lib/demo` -> `demo`) retain identical symbol
IDs across `python-adapter/0.3.0`–`0.6.0`. Flat namespace packages with positive
static packaging evidence change from dropped-prefix IDs (`alpha.util.run`) to
namespace-qualified IDs (`ns.alpha.util.run`) so declaration IDs and
import-derived targets agree; rescan both revisions with `python-adapter/0.5.0`+
before diffing snapshots for affected repositories.

### Secret-safe declarative database settings (`FX-14b`)

`python-adapter/0.6.0` (`python-inventory/0.3.0`,
`python-declarative-db-settings/0.1.0`) implements the shared cross-adapter
contract in `docs/DECLARATIVE_DATABASE_SETTINGS.md`:

- Emits `DatabaseSettingDeclared` (`python.database.declarative-settings.v1`)
  for exact allowlisted literal Django `DATABASES['<alias>']['ENGINE']` tokens
  (`django.db.backends.postgresql`, `django.db.backends.postgresql_psycopg2`,
  `django.contrib.gis.db.backends.postgis`, `django.db.backends.mysql`,
  `django.contrib.gis.db.backends.mysql`, `django.db.backends.sqlite3`,
  `django.contrib.gis.db.backends.spatialite`, `django.db.backends.oracle`,
  `django.contrib.gis.db.backends.oracle`, `mssql`, `sql_server.pyodbc`) parsed
  strictly via static Python AST without importing or executing settings
  modules.
- Emits `SqlResourceDeclared` (`python.database.sql-resource.v1`) for
  standalone `.sql` files, requiring explicit `sql-ownership/v1` manifests
  (`tracemap-sql-ownership.json`) or per-file sidecars
  (`*.sql.tracemap-sql-ownership.json`) for `ownershipStatus="owned"`. Unmapped
  `.sql` files remain `unowned` at `Tier4Unknown`.
- Emits `AnalysisGap` (`python.database.declarative-settings.gap.v1`) at
  `Tier4Unknown` for dynamic expressions, f-strings, variables, function calls,
  dict unpacking, mutated dicts, conditional branches, trailing wildcard
  imports, unsupported tokens, parse/size failures, conflicting aliases,
  setting-vs-dependency conflicts, competing ownership, and invalid ownership
  mappings.
- Coordinates with `#1028` requirement scoping so dev/test/lint/docs/optional/
  constraint/ambiguous requirements and lockfile entries never bleed into
  production driver hints.
- Enforces secret-safety and secret-rotation invariance: `.env` files are never
  inventoried or parsed; `NAME`, `USER`, `PASSWORD`, `HOST`, `PORT`, `OPTIONS`,
  `DATABASE_URL`, and connection URLs are never inspected, stored, logged, or
  hashed; and Django `DATABASES` modules use a secret-safe snapshot projection
  with `sizeBytesRedacted="true"`.
