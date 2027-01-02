"""Secret-safe static declarative database settings & neutral SQL resource extractor (FX-14b / #1031).

Enforces the cross-adapter contract in docs/DECLARATIVE_DATABASE_SETTINGS.md:
- Parses Django DATABASES['<alias>']['ENGINE'] strictly via bounded static Python AST.
- Never executes or imports scanned modules.
- Admits ONLY exact allowlisted non-secret engine tokens; rejected literals are never echoed or hashed.
- Never inspects, stores, logs, or hashes NAME, USER, PASSWORD, HOST, PORT, OPTIONS, DATABASE_URL,
  SQLAlchemy/psycopg/dj-database-url URLs or prefixes, or .env files.
- Isolates dev/test/lint/docs/optional/constraint/lockfile dependencies from production driver hints.
- Requires explicit sql-ownership/v1 manifests or sidecars for standalone SQL resource ownership.
"""
from __future__ import annotations

import ast
from dataclasses import dataclass, field
import io
import json
from pathlib import Path, PurePosixPath
import re
import tokenize

from .constants import EvidenceTiers, FactTypes, RuleIds, ScannerVersions
from .fact_factory import create_fact, evidence
from .hashes import sha256_hex
from .models import CodeFact, FileInventoryItem, ScanManifest

ADAPTER_NAME = "python"
EXTRACTOR_ID = "python-declarative-db-settings"
OWNERSHIP_SCHEMA_VERSION = "sql-ownership/v1"
OWNERSHIP_MANIFEST_NAME = "tracemap-sql-ownership.json"
OWNERSHIP_SIDECAR_SUFFIX = ".sql.tracemap-sql-ownership.json"

SETTING_LIMITATION = (
    "Secret-safe static declarative database setting only; exact allowlisted non-secret Django DATABASES ENGINE "
    "tokens are retained via static AST without inspecting connection strings, URLs, credentials, hosts, "
    "ports, options, or environment values. Does not execute or import settings modules or prove runtime provider selection."
)
SQL_RESOURCE_LIMITATION = (
    "Neutral standalone SQL resource attribution only; requires explicit sql-ownership/v1 linkage, separates "
    "declarative settings from module-local runtime dependency hints, isolates dev/test/optional/constraint/lockfile "
    "dependencies, does not add dedicated SQLite/MySQL/Oracle/T-SQL DDL parsing, and never proves runtime selection or execution."
)
GAP_LIMITATION = (
    "Declarative database setting or standalone SQL ownership evidence is missing, dynamic, unsupported, ambiguous, "
    "conflicting, or unparseable; unresolved settings stay unknown without inspecting or hashing secret values."
)

# Closed exact allowlist for Django DATABASES['<alias>']['ENGINE'] string literals.
DJANGO_ENGINE_ALLOWLIST: dict[str, str] = {
    "django.db.backends.postgresql": "postgresql",
    "django.db.backends.postgresql_psycopg2": "postgresql",
    "django.contrib.gis.db.backends.postgis": "postgresql",
    "django.db.backends.mysql": "mysql",
    "django.contrib.gis.db.backends.mysql": "mysql",
    "django.db.backends.sqlite3": "sqlite",
    "django.contrib.gis.db.backends.spatialite": "sqlite",
    "django.db.backends.oracle": "oracle",
    "django.contrib.gis.db.backends.oracle": "oracle",
    "mssql": "sqlserver",
    "sql_server.pyodbc": "sqlserver",
}

# Closed declaration-only engine vocabulary aligned with sql-ownership/v1 (#1029).
OWNERSHIP_INTENT_ENGINE_FAMILIES = frozenset({
    "postgresql",
    "sqlserver",
    "sqlite",
    "mysql",
    "oracle",
    "unknown",
})

# Closed module-local direct runtime Python DB driver allowlist (PEP 503 normalized).
# Multi-engine ORMs (django, sqlalchemy, alembic, sqlmodel, peewee, tortoise-orm, databases)
# and generic bridges (pyodbc, dj-database-url, django-environ) are intentionally excluded.
PYTHON_PROVIDER_PACKAGES: dict[str, str] = {
    "psycopg": "postgresql",
    "psycopg2": "postgresql",
    "psycopg2-binary": "postgresql",
    "psycopg-c": "postgresql",
    "psycopg-binary": "postgresql",
    "asyncpg": "postgresql",
    "pg8000": "postgresql",
    "py-postgresql": "postgresql",
    "aiopg": "postgresql",
    "mysqlclient": "mysql",
    "pymysql": "mysql",
    "mysql-connector-python": "mysql",
    "aiomysql": "mysql",
    "asyncmy": "mysql",
    "mariadb": "mysql",
    "cymysql": "mysql",
    "aiosqlite": "sqlite",
    "pysqlite3": "sqlite",
    "pysqlite3-binary": "sqlite",
    "apsw": "sqlite",
    "libsql-client": "sqlite",
    "sqlcipher3": "sqlite",
    "mssql-django": "sqlserver",
    "django-mssql-backend": "sqlserver",
    "pymssql": "sqlserver",
    "pytds": "sqlserver",
    "python-tds": "sqlserver",
    "oracledb": "oracle",
    "cx-oracle": "oracle",
}

PROJECT_MANIFEST_PRIORITY = ("pyproject.toml", "setup.cfg", "setup.py", "requirements.txt")
PROJECT_MANIFEST_NAMES = frozenset(PROJECT_MANIFEST_PRIORITY)

_SAFE_ALIAS_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_-]{0,63}$")
_SAFE_MIGRATION_SET_ID_RE = re.compile(r"^[A-Za-z0-9._-]{1,128}$")
_SAFE_PACKAGE_NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")
_DATABASES_WORD_RE = re.compile(r"\bDATABASES\b")
_TYPE_ALIAS_NODE = getattr(ast, "TypeAlias", None)
_WINDOWS_DRIVE_RE = re.compile(r"^[A-Za-z]:")

_MANIFEST_ROOT_KEYS = frozenset({"schemaVersion", "mappings"})
_MANIFEST_MAPPING_KEYS = frozenset({
    "ownerProject",
    "migrationSetId",
    "sqlPaths",
    "sqlDirectories",
    "recursive",
    "engineFamily",
})
_SIDECAR_ROOT_KEYS = frozenset({"schemaVersion", "ownerProject", "migrationSetId", "engineFamily"})
_MISSING = object()


class _DuplicateJsonKeyError(ValueError):
    """Raised when a JSON object contains duplicate keys."""


@dataclass(frozen=True)
class ModuleScope:
    module: str
    module_path: str
    package_name: str | None
    scope: str  # "package" | "repository"


@dataclass(frozen=True)
class _ParsedDjangoEntry:
    alias: str
    configuration_key: str
    provider_token: str
    provider_family: str
    start_line: int
    end_line: int


@dataclass(frozen=True)
class _ParsedDjangoGap:
    gap_kind: str
    configuration_key: str
    start_line: int
    end_line: int
    message: str


@dataclass(frozen=True)
class _DjangoParseResult:
    parse_error_line: int | None
    entries: tuple[_ParsedDjangoEntry, ...]
    gaps: tuple[_ParsedDjangoGap, ...]


@dataclass(frozen=True)
class _ParsedSetting:
    module_scope: ModuleScope
    file_path: str
    start_line: int
    end_line: int
    setting_source: str
    configuration_key: str
    provider_token: str
    provider_family: str
    tier: str
    alias: str


@dataclass
class _ModuleState:
    module_scope: ModuleScope
    settings: list[_ParsedSetting] = field(default_factory=list)
    has_dynamic_or_invalid_gap: bool = False


@dataclass(frozen=True)
class _DepHint:
    family: str
    status: str  # "resolved" | "conflicting-families" | "none"
    packages: tuple[str, ...]
    observed_families: tuple[str, ...]


@dataclass(frozen=True)
class _ModuleSettingSummary:
    module_scope: ModuleScope
    settings: tuple[_ParsedSetting, ...]
    has_dynamic_or_invalid_gap: bool
    configured_family: str
    configured_family_source: str
    configured_setting_key: str
    configured_setting_status: str  # "resolved" | "ambiguous" | "conflicting" | "dynamic" | "none"
    configured_tier: str
    observed_configured_families: tuple[str, ...]
    dependency_hint_family: str
    dependency_hint_status: str
    dependency_hint_packages: tuple[str, ...]
    observed_dependency_families: tuple[str, ...]
    setting_dependency_conflict: bool


@dataclass(frozen=True)
class _OwnershipClaim:
    sql_path: str
    owner_module_dir: str
    owner_module_path: str
    ownership_basis: str  # "explicit-sql-ownership-manifest" | "explicit-sql-ownership-sidecar"
    migration_set_id: str
    explicit_intent_engine: str
    source_path: str


def is_ownership_path(relative_path: str) -> bool:
    name = PurePosixPath(relative_path.replace("\\", "/")).name
    return name == OWNERSHIP_MANIFEST_NAME or relative_path.replace("\\", "/").endswith(OWNERSHIP_SIDECAR_SUFFIX)


def is_django_settings_filename(relative_path: str) -> bool:
    normalized = relative_path.replace("\\", "/")
    posix = PurePosixPath(normalized)
    if posix.suffix.lower() != ".py":
        return False
    stem = posix.stem.lower()
    if stem == "settings" or stem.startswith("settings_") or stem.endswith("_settings"):
        return True
    return any(part.lower() == "settings" for part in posix.parts[:-1])


def _broken_python_has_databases_identifier(text: str) -> bool:
    """Detect real DATABASES code identifiers in syntactically broken Python while ignoring comments."""
    last_line = 0
    try:
        for tok in tokenize.generate_tokens(io.StringIO(text).readline):
            last_line = max(last_line, tok.end[0])
            if tok.type == tokenize.NAME and tok.string == "DATABASES":
                return True
        return False
    except (tokenize.TokenError, IndentationError):
        # Continue scanning from the line where tokenization stopped (e.g. unclosed string),
        # stripping trailing comments so imports and references still fail closed.
        lines = text.splitlines()
        start_idx = max(0, last_line - 1)
        for raw_line in lines[start_idx:]:
            code_part = raw_line.split("#", 1)[0]
            if _DATABASES_WORD_RE.search(code_part):
                return True
        return False


def is_django_database_settings_text(relative_path: str, text: str) -> bool:
    """Return True if a Python source file statically declares or mutates Django DATABASES."""
    is_settings_file = is_django_settings_filename(relative_path)
    try:
        tree = ast.parse(text, filename=relative_path)
    except SyntaxError:
        if is_settings_file:
            return True
        return _broken_python_has_databases_identifier(text)
    return _ast_touches_databases(tree, is_settings_file=is_settings_file)


def is_django_database_settings_file(path: Path, relative_path: str) -> bool:
    """Inspect a non-skipped .py file strictly via static AST to detect Django DATABASES."""
    try:
        text = path.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeDecodeError):
        return is_django_settings_filename(relative_path)
    return is_django_database_settings_text(relative_path, text)


def django_settings_snapshot_projection(relative_path: str, text: str) -> str:
    """Compute a strictly secret-safe canonical JSON projection for sourceSnapshotDigest.

    Includes ONLY allowlisted non-secret tokens, safe aliases, line spans of ENGINE entries/gaps,
    and categorical outcomes. Excludes NAME, USER, PASSWORD, HOST, PORT, OPTIONS, DATABASE_URL,
    SECRET_KEY, rejected literals, comments, and arbitrary file bytes so secret rotations never
    perturb sourceSnapshotDigest, scanId, or fact IDs.
    """
    parsed = _analyze_django_settings_ast(relative_path, text)
    payload = {
        "projectionVersion": "django-settings-snapshot/v1",
        "relativePath": relative_path,
        "parseErrorLine": parsed.parse_error_line,
        "settings": [
            {
                "alias": entry.alias,
                "configurationKey": entry.configuration_key,
                "providerToken": entry.provider_token,
                "providerFamily": entry.provider_family,
                "startLine": entry.start_line,
                "endLine": entry.end_line,
            }
            for entry in parsed.entries
        ],
        "gaps": [
            {
                "gapKind": gap.gap_kind,
                "configurationKey": gap.configuration_key,
                "startLine": gap.start_line,
                "endLine": gap.end_line,
            }
            for gap in parsed.gaps
        ],
    }
    return json.dumps(payload, sort_keys=True, separators=(",", ":"), ensure_ascii=False)


def extract_declarative_database_settings_facts(
    repo: Path,
    manifest: ScanManifest,
    inventory: list[FileInventoryItem],
    existing_facts: list[CodeFact],
) -> tuple[list[CodeFact], list[str]]:
    django_items = [item for item in inventory if item.kind == "DjangoSettings"]
    sql_items = [item for item in inventory if item.kind == "SqlFile"]
    ownership_items = [item for item in inventory if item.kind == "SqlOwnership" or is_ownership_path(item.relative_path)]

    if not django_items and not sql_items and not ownership_items:
        return [], []

    facts: list[CodeFact] = []
    known_gaps: list[str] = []

    module_by_dir, manifest_to_scope = _index_module_manifests(inventory, existing_facts)
    dep_hints_by_dir = _collect_scoped_runtime_dependency_hints(
        manifest,
        existing_facts,
        module_by_dir,
        facts,
        known_gaps,
    )

    module_states: dict[str, _ModuleState] = {}

    def ensure_state(scope: ModuleScope) -> _ModuleState:
        key = scope.module if scope.module_path else f"__repo__:{scope.module}"
        state = module_states.get(key)
        if state is None:
            state = _ModuleState(module_scope=scope)
            module_states[key] = state
        return state

    boundary_cache: dict[str, bool] = {}
    for item in sorted(django_items, key=lambda v: v.relative_path):
        scope = _resolve_module_scope(repo, item.relative_path, module_by_dir, boundary_cache)
        state = ensure_state(scope)
        _parse_django_settings_item(manifest, item, scope, state, facts, known_gaps)

    summaries_by_dir: dict[str, _ModuleSettingSummary] = {}
    for key in sorted(module_states):
        state = module_states[key]
        dep_hint = dep_hints_by_dir.get(state.module_scope.module, _DepHint("unknown", "none", (), ()))
        summary = _reconcile_module(manifest, state, dep_hint, facts, known_gaps)
        if state.module_scope.module_path:
            summaries_by_dir[state.module_scope.module] = summary

    # Ensure every inventoried Python project directory has a summary entry (for dependency-only fallback).
    for module_dir, scope in sorted(module_by_dir.items()):
        if module_dir not in summaries_by_dir:
            dep_hint = dep_hints_by_dir.get(module_dir, _DepHint("unknown", "none", (), ()))
            summaries_by_dir[module_dir] = _ModuleSettingSummary(
                module_scope=scope,
                settings=(),
                has_dynamic_or_invalid_gap=False,
                configured_family="unknown",
                configured_family_source="none",
                configured_setting_key="none",
                configured_setting_status="none",
                configured_tier=EvidenceTiers.TIER4,
                observed_configured_families=(),
                dependency_hint_family=dep_hint.family,
                dependency_hint_status=dep_hint.status,
                dependency_hint_packages=dep_hint.packages,
                observed_dependency_families=dep_hint.observed_families,
                setting_dependency_conflict=False,
            )

    sql_paths_set = {item.relative_path for item in sql_items}
    ownership_claims: dict[str, list[_OwnershipClaim]] = {}
    invalid_explicit_sql_paths: set[str] = set()

    def add_claim(claim: _OwnershipClaim) -> None:
        ownership_claims.setdefault(claim.sql_path, []).append(claim)

    def mark_invalid_explicit(sql_path: str) -> None:
        invalid_explicit_sql_paths.add(sql_path)

    for item in sorted(ownership_items, key=lambda v: v.relative_path):
        _parse_ownership_file(
            manifest,
            repo,
            item,
            module_by_dir,
            manifest_to_scope,
            boundary_cache,
            sql_items,
            sql_paths_set,
            add_claim,
            mark_invalid_explicit,
            facts,
            known_gaps,
        )

    for sql_item in sorted(sql_items, key=lambda v: v.relative_path):
        _emit_sql_resource_fact(
            manifest,
            sql_item,
            ownership_claims.get(sql_item.relative_path, []),
            sql_item.relative_path in invalid_explicit_sql_paths,
            summaries_by_dir,
            manifest_to_scope,
            facts,
            known_gaps,
        )

    return facts, known_gaps


# ---------------------------------------------------------------------------
# Django DATABASES static AST inspection
# ---------------------------------------------------------------------------


def _iter_module_scope_stmts(stmts: list[ast.stmt]):
    """Yield statements executing at module scope (descending through control flow, not nested defs)."""
    for stmt in stmts:
        yield stmt
        if isinstance(stmt, ast.If):
            yield from _iter_module_scope_stmts(stmt.body)
            yield from _iter_module_scope_stmts(stmt.orelse)
        elif isinstance(stmt, (ast.For, ast.AsyncFor, ast.While)):
            yield from _iter_module_scope_stmts(stmt.body)
            yield from _iter_module_scope_stmts(stmt.orelse)
        elif isinstance(stmt, (ast.With, ast.AsyncWith)):
            yield from _iter_module_scope_stmts(stmt.body)
        elif isinstance(stmt, (ast.Try, ast.TryStar)):
            yield from _iter_module_scope_stmts(stmt.body)
            for handler in stmt.handlers:
                yield from _iter_module_scope_stmts(handler.body)
            yield from _iter_module_scope_stmts(stmt.orelse)
            yield from _iter_module_scope_stmts(stmt.finalbody)
        elif isinstance(stmt, ast.Match):
            for case in stmt.cases:
                yield from _iter_module_scope_stmts(case.body)


def _iter_exprs_in_same_scope(node: ast.AST):
    """Yield AST nodes within the current lexical scope (yields comprehensions/lambdas as leaves without entering nested defs)."""
    yield node
    for child in ast.iter_child_nodes(node):
        if isinstance(child, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
            continue
        if isinstance(child, (ast.Lambda, ast.ListComp, ast.SetComp, ast.DictComp, ast.GeneratorExp)):
            yield child
            continue
        yield from _iter_exprs_in_same_scope(child)


def _iter_function_parameter_annotations(args: ast.arguments):
    """Yield every non-None parameter annotation expression across all parameter kinds."""
    for arg in (*args.posonlyargs, *args.args, *args.kwonlyargs):
        if arg.annotation is not None:
            yield arg.annotation
    if args.vararg is not None and args.vararg.annotation is not None:
        yield args.vararg.annotation
    if args.kwarg is not None and args.kwarg.annotation is not None:
        yield args.kwarg.annotation


def _iter_type_param_exprs(node: ast.AST):
    """Yield PEP 695 type-parameter bound/default expressions evaluated in the enclosing scope."""
    for tp in getattr(node, "type_params", ()):
        bound = getattr(tp, "bound", None)
        if bound is not None:
            yield bound
        default_value = getattr(tp, "default_value", None)
        if default_value is not None:
            yield default_value


def _iter_module_scope_nodes(stmts: list[ast.stmt]):
    """Yield all expressions/patterns/handlers executing directly in module scope."""
    for stmt in _iter_module_scope_stmts(stmts):
        if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
            for dec in stmt.decorator_list:
                yield from _iter_exprs_in_same_scope(dec)
            for tp_expr in _iter_type_param_exprs(stmt):
                yield from _iter_exprs_in_same_scope(tp_expr)
            for default in stmt.args.defaults:
                yield from _iter_exprs_in_same_scope(default)
            for default in stmt.args.kw_defaults:
                if default is not None:
                    yield from _iter_exprs_in_same_scope(default)
            for ann in _iter_function_parameter_annotations(stmt.args):
                yield from _iter_exprs_in_same_scope(ann)
            if stmt.returns is not None:
                yield from _iter_exprs_in_same_scope(stmt.returns)
            continue
        if isinstance(stmt, ast.ClassDef):
            for dec in stmt.decorator_list:
                yield from _iter_exprs_in_same_scope(dec)
            for tp_expr in _iter_type_param_exprs(stmt):
                yield from _iter_exprs_in_same_scope(tp_expr)
            for base in stmt.bases:
                yield from _iter_exprs_in_same_scope(base)
            for kw in stmt.keywords:
                yield from _iter_exprs_in_same_scope(kw.value)
            continue
        if _TYPE_ALIAS_NODE is not None and isinstance(stmt, _TYPE_ALIAS_NODE):
            for tp_expr in _iter_type_param_exprs(stmt):
                yield from _iter_exprs_in_same_scope(tp_expr)
            continue
        if isinstance(stmt, ast.If):
            yield from _iter_exprs_in_same_scope(stmt.test)
            continue
        if isinstance(stmt, (ast.For, ast.AsyncFor)):
            yield from _iter_exprs_in_same_scope(stmt.target)
            yield from _iter_exprs_in_same_scope(stmt.iter)
            continue
        if isinstance(stmt, ast.While):
            yield from _iter_exprs_in_same_scope(stmt.test)
            continue
        if isinstance(stmt, (ast.With, ast.AsyncWith)):
            for item in stmt.items:
                yield from _iter_exprs_in_same_scope(item.context_expr)
                if item.optional_vars is not None:
                    yield from _iter_exprs_in_same_scope(item.optional_vars)
            continue
        if isinstance(stmt, (ast.Try, ast.TryStar)):
            for handler in stmt.handlers:
                yield handler
                if handler.type is not None:
                    yield from _iter_exprs_in_same_scope(handler.type)
            continue
        if isinstance(stmt, ast.Match):
            yield from _iter_exprs_in_same_scope(stmt.subject)
            for case in stmt.cases:
                yield from _iter_exprs_in_same_scope(case.pattern)
                if case.guard is not None:
                    yield from _iter_exprs_in_same_scope(case.guard)
            continue
        yield from _iter_exprs_in_same_scope(stmt)


def _target_root_names(node: ast.AST) -> set[str]:
    if isinstance(node, (ast.Tuple, ast.List)):
        names: set[str] = set()
        for elt in node.elts:
            names.update(_target_root_names(elt))
        return names
    if isinstance(node, ast.Starred):
        return _target_root_names(node.value)
    cur: ast.AST = node
    while isinstance(cur, (ast.Subscript, ast.Attribute)):
        cur = cur.value
    if isinstance(cur, ast.Name):
        return {cur.id}
    return set()


def _block_declares_global_databases(stmts: list[ast.stmt]) -> bool:
    for stmt in _iter_module_scope_stmts(stmts):
        if isinstance(stmt, ast.Global) and "DATABASES" in stmt.names:
            return True
    return False


def _function_declares_global_databases(func: ast.FunctionDef | ast.AsyncFunctionDef) -> bool:
    return _block_declares_global_databases(func.body)


def _function_binds_local_databases(func: ast.FunctionDef | ast.AsyncFunctionDef) -> bool:
    if _function_declares_global_databases(func):
        return False
    arg_names = {
        *(a.arg for a in func.args.posonlyargs),
        *(a.arg for a in func.args.args),
        *(a.arg for a in func.args.kwonlyargs),
    }
    if func.args.vararg is not None:
        arg_names.add(func.args.vararg.arg)
    if func.args.kwarg is not None:
        arg_names.add(func.args.kwarg.arg)
    if "DATABASES" in arg_names:
        return True
    for stmt in _iter_module_scope_stmts(func.body):
        if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)) and stmt.name == "DATABASES":
            return True
        if _TYPE_ALIAS_NODE is not None and isinstance(stmt, _TYPE_ALIAS_NODE):
            if isinstance(stmt.name, ast.Name) and stmt.name.id == "DATABASES":
                return True
        if isinstance(stmt, (ast.For, ast.AsyncFor)) and "DATABASES" in _direct_bound_names(stmt.target):
            return True
        if isinstance(stmt, (ast.With, ast.AsyncWith)):
            for item in stmt.items:
                if item.optional_vars is not None and "DATABASES" in _direct_bound_names(item.optional_vars):
                    return True
        if isinstance(stmt, ast.Import):
            for alias in stmt.names:
                bound = alias.asname or alias.name.split(".")[0]
                if bound == "DATABASES":
                    return True
        if isinstance(stmt, ast.ImportFrom):
            for alias in stmt.names:
                if alias.name != "*" and (alias.asname or alias.name) == "DATABASES":
                    return True
    for node in _iter_module_scope_nodes(func.body):
        if isinstance(node, ast.Assign):
            for target in node.targets:
                if isinstance(target, ast.Name) and target.id == "DATABASES":
                    return True
                if isinstance(target, (ast.Tuple, ast.List, ast.Starred)) and "DATABASES" in _direct_bound_names(target):
                    return True
        elif isinstance(node, (ast.AnnAssign, ast.AugAssign, ast.NamedExpr)):
            if isinstance(node.target, ast.Name) and node.target.id == "DATABASES":
                return True
        elif isinstance(node, ast.ExceptHandler) and node.name == "DATABASES":
            return True
        elif isinstance(node, (ast.MatchAs, ast.MatchStar)) and node.name == "DATABASES":
            return True
        elif isinstance(node, ast.MatchMapping) and node.rest == "DATABASES":
            return True
    return False


def _direct_bound_names(node: ast.AST) -> set[str]:
    if isinstance(node, ast.Name):
        return {node.id}
    if isinstance(node, (ast.Tuple, ast.List)):
        out: set[str] = set()
        for elt in node.elts:
            out.update(_direct_bound_names(elt))
        return out
    if isinstance(node, ast.Starred):
        return _direct_bound_names(node.value)
    return set()


def _collect_comprehension_targets(generators: list[ast.comprehension]) -> set[str]:
    names: set[str] = set()
    for gen in generators:
        names.update(_direct_bound_names(gen.target))
    return names


def _collect_lambda_params(args: ast.arguments) -> set[str]:
    names = {
        *(a.arg for a in args.posonlyargs),
        *(a.arg for a in args.args),
        *(a.arg for a in args.kwonlyargs),
    }
    if args.vararg is not None:
        names.add(args.vararg.arg)
    if args.kwarg is not None:
        names.add(args.kwarg.arg)
    return names


def _collect_unshadowed_databases_lines(
    node: ast.AST,
    *,
    shadowed: bool = False,
    ignore_node: ast.AST | None = None,
) -> list[int]:
    """Collect lines of all unshadowed references/mutations to module-level DATABASES (LEGB-accurate)."""
    lines: list[int] = []

    def visit_expr(expr: ast.AST | None, is_shadowed: bool, enclosing_func_shadowed: bool) -> None:
        if expr is None:
            return
        if isinstance(expr, ast.Name):
            if expr.id == "DATABASES" and not is_shadowed and expr is not ignore_node:
                lines.append(getattr(expr, "lineno", 1))
            return
        if isinstance(expr, ast.NamedExpr):
            # In Python 3, walrus (:=) inside comprehensions binds in the enclosing scope.
            if isinstance(expr.target, ast.Name) and expr.target.id == "DATABASES" and not is_shadowed:
                lines.append(getattr(expr.target, "lineno", getattr(expr, "lineno", 1)))
            visit_expr(expr.value, is_shadowed, enclosing_func_shadowed)
            return
        if isinstance(expr, (ast.ListComp, ast.SetComp, ast.DictComp, ast.GeneratorExp)):
            if expr.generators:
                # Outermost iterable evaluates in the enclosing scope (including class scope).
                visit_expr(expr.generators[0].iter, is_shadowed, enclosing_func_shadowed)
                comp_targets = _collect_comprehension_targets(expr.generators)
                # Inner comprehension clauses skip enclosing class scope per Python 3 LEGB (including PEP 709).
                inner_shadowed = enclosing_func_shadowed or ("DATABASES" in comp_targets)
                # Inspect walrus targets in the enclosing scope even if comprehension target shadows the name.
                for sub in ast.walk(expr):
                    if isinstance(sub, ast.NamedExpr) and isinstance(sub.target, ast.Name) and sub.target.id == "DATABASES":
                        if not is_shadowed:
                            lines.append(getattr(sub.target, "lineno", getattr(sub, "lineno", 1)))
                for if_expr in expr.generators[0].ifs:
                    visit_expr(if_expr, inner_shadowed, inner_shadowed)
                for gen in expr.generators[1:]:
                    visit_expr(gen.iter, inner_shadowed, inner_shadowed)
                    for if_expr in gen.ifs:
                        visit_expr(if_expr, inner_shadowed, inner_shadowed)
                if isinstance(expr, ast.DictComp):
                    visit_expr(expr.key, inner_shadowed, inner_shadowed)
                    visit_expr(expr.value, inner_shadowed, inner_shadowed)
                else:
                    visit_expr(expr.elt, inner_shadowed, inner_shadowed)
            return
        if isinstance(expr, ast.Lambda):
            for default in expr.args.defaults:
                visit_expr(default, is_shadowed, enclosing_func_shadowed)
            for default in expr.args.kw_defaults:
                visit_expr(default, is_shadowed, enclosing_func_shadowed)
            # Lambda bodies skip enclosing class scope per Python 3 LEGB.
            body_shadowed = enclosing_func_shadowed or ("DATABASES" in _collect_lambda_params(expr.args))
            visit_expr(expr.body, body_shadowed, body_shadowed)
            return
        for child in ast.iter_child_nodes(expr):
            visit_expr(child, is_shadowed, enclosing_func_shadowed)

    def visit_stmts(stmts: list[ast.stmt], is_shadowed: bool, enclosing_func_shadowed: bool) -> None:
        for stmt in stmts:
            if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
                for dec in stmt.decorator_list:
                    visit_expr(dec, is_shadowed, enclosing_func_shadowed)
                for tp_expr in _iter_type_param_exprs(stmt):
                    visit_expr(tp_expr, enclosing_func_shadowed, enclosing_func_shadowed)
                for default in stmt.args.defaults:
                    visit_expr(default, is_shadowed, enclosing_func_shadowed)
                for default in stmt.args.kw_defaults:
                    visit_expr(default, is_shadowed, enclosing_func_shadowed)
                for ann in _iter_function_parameter_annotations(stmt.args):
                    visit_expr(ann, is_shadowed, enclosing_func_shadowed)
                visit_expr(stmt.returns, is_shadowed, enclosing_func_shadowed)
                if _function_declares_global_databases(stmt):
                    next_shadowed = False
                    lines.extend(_find_module_databases_non_name_binding_lines(stmt.body, include_wildcard=False))
                else:
                    next_shadowed = enclosing_func_shadowed or _function_binds_local_databases(stmt)
                visit_stmts(stmt.body, next_shadowed, next_shadowed)
                continue
            if isinstance(stmt, ast.ClassDef):
                for dec in stmt.decorator_list:
                    visit_expr(dec, is_shadowed, enclosing_func_shadowed)
                for tp_expr in _iter_type_param_exprs(stmt):
                    visit_expr(tp_expr, enclosing_func_shadowed, enclosing_func_shadowed)
                for base in stmt.bases:
                    visit_expr(base, is_shadowed, enclosing_func_shadowed)
                for kw in stmt.keywords:
                    visit_expr(kw.value, is_shadowed, enclosing_func_shadowed)
                # Python class bodies execute dynamically with LOAD_NAME (no static local hoisting)
                # and nested class bodies skip any enclosing class namespace per Python LEGB:
                # only bases/decorators/keywords see the enclosing class scope; the class body
                # itself starts from enclosing_func_shadowed (unless it declares `global DATABASES`).
                class_has_global = _block_declares_global_databases(stmt.body)
                visit_class_stmts(
                    stmt.body,
                    False if class_has_global else enclosing_func_shadowed,
                    enclosing_func_shadowed,
                    class_has_global_databases=class_has_global,
                )
                continue
            if _TYPE_ALIAS_NODE is not None and isinstance(stmt, _TYPE_ALIAS_NODE):
                for tp_expr in _iter_type_param_exprs(stmt):
                    visit_expr(tp_expr, enclosing_func_shadowed, enclosing_func_shadowed)
                visit_expr(stmt.value, enclosing_func_shadowed, enclosing_func_shadowed)
                continue
            if isinstance(stmt, ast.If):
                visit_expr(stmt.test, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.body, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.orelse, is_shadowed, enclosing_func_shadowed)
                continue
            if isinstance(stmt, (ast.For, ast.AsyncFor)):
                visit_expr(stmt.target, is_shadowed, enclosing_func_shadowed)
                visit_expr(stmt.iter, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.body, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.orelse, is_shadowed, enclosing_func_shadowed)
                continue
            if isinstance(stmt, ast.While):
                visit_expr(stmt.test, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.body, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.orelse, is_shadowed, enclosing_func_shadowed)
                continue
            if isinstance(stmt, (ast.With, ast.AsyncWith)):
                for item in stmt.items:
                    visit_expr(item.context_expr, is_shadowed, enclosing_func_shadowed)
                    visit_expr(item.optional_vars, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.body, is_shadowed, enclosing_func_shadowed)
                continue
            if isinstance(stmt, (ast.Try, ast.TryStar)):
                visit_stmts(stmt.body, is_shadowed, enclosing_func_shadowed)
                for handler in stmt.handlers:
                    visit_expr(handler.type, is_shadowed, enclosing_func_shadowed)
                    visit_stmts(handler.body, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.orelse, is_shadowed, enclosing_func_shadowed)
                visit_stmts(stmt.finalbody, is_shadowed, enclosing_func_shadowed)
                continue
            if isinstance(stmt, ast.Match):
                visit_expr(stmt.subject, is_shadowed, enclosing_func_shadowed)
                for case in stmt.cases:
                    visit_expr(case.pattern, is_shadowed, enclosing_func_shadowed)
                    visit_expr(case.guard, is_shadowed, enclosing_func_shadowed)
                    visit_stmts(case.body, is_shadowed, enclosing_func_shadowed)
                continue
            visit_expr(stmt, is_shadowed, enclosing_func_shadowed)

    def visit_class_stmts(
        stmts: list[ast.stmt],
        base_shadowed: bool,
        enclosing_func_shadowed: bool,
        *,
        class_has_global_databases: bool = False,
    ) -> None:
        if class_has_global_databases:
            lines.extend(_find_module_databases_non_name_binding_lines(stmts, include_wildcard=False))
        class_shadowed = False if class_has_global_databases else base_shadowed
        for stmt in stmts:
            if isinstance(stmt, ast.Assign):
                # Evaluate RHS BEFORE creating any class-local binding (e.g. `DATABASES = DATABASES`).
                visit_expr(stmt.value, class_shadowed, enclosing_func_shadowed)
                binds_direct = False
                for target in stmt.targets:
                    if isinstance(target, ast.Name) and target.id == "DATABASES":
                        if class_has_global_databases:
                            lines.append(getattr(target, "lineno", getattr(stmt, "lineno", 1)))
                        else:
                            binds_direct = True
                    elif isinstance(target, (ast.Tuple, ast.List, ast.Starred)):
                        # Visit any subscript/attribute parts inside unpacking targets before binding.
                        for sub in ast.walk(target):
                            if isinstance(sub, (ast.Subscript, ast.Attribute)):
                                visit_expr(sub, class_shadowed, enclosing_func_shadowed)
                        if "DATABASES" in _direct_bound_names(target):
                            if class_has_global_databases:
                                lines.append(getattr(target, "lineno", getattr(stmt, "lineno", 1)))
                            else:
                                binds_direct = True
                    else:
                        visit_expr(target, class_shadowed, enclosing_func_shadowed)
                if binds_direct:
                    class_shadowed = True
                continue
            if isinstance(stmt, ast.AnnAssign):
                visit_expr(stmt.annotation, class_shadowed, enclosing_func_shadowed)
                if stmt.value is not None:
                    visit_expr(stmt.value, class_shadowed, enclosing_func_shadowed)
                if isinstance(stmt.target, ast.Name) and stmt.target.id == "DATABASES":
                    if stmt.value is not None:
                        if class_has_global_databases:
                            lines.append(getattr(stmt.target, "lineno", getattr(stmt, "lineno", 1)))
                        else:
                            class_shadowed = True
                else:
                    visit_expr(stmt.target, class_shadowed, enclosing_func_shadowed)
                continue
            if isinstance(stmt, ast.AugAssign):
                # `DATABASES |= ...` reads before rebinding.
                visit_expr(stmt.target, class_shadowed, enclosing_func_shadowed)
                visit_expr(stmt.value, class_shadowed, enclosing_func_shadowed)
                if isinstance(stmt.target, ast.Name) and stmt.target.id == "DATABASES":
                    if class_has_global_databases:
                        lines.append(getattr(stmt.target, "lineno", getattr(stmt, "lineno", 1)))
                    else:
                        class_shadowed = True
                continue
            if isinstance(stmt, ast.Delete):
                unbounds_direct = False
                for target in stmt.targets:
                    if isinstance(target, ast.Name) and target.id == "DATABASES":
                        if class_has_global_databases:
                            lines.append(getattr(target, "lineno", getattr(stmt, "lineno", 1)))
                        else:
                            unbounds_direct = True
                    else:
                        visit_expr(target, class_shadowed, enclosing_func_shadowed)
                if unbounds_direct:
                    class_shadowed = base_shadowed
                continue
            if isinstance(stmt, ast.Import):
                for alias in stmt.names:
                    if (alias.asname or alias.name.split(".")[0]) == "DATABASES":
                        if class_has_global_databases:
                            lines.append(getattr(stmt, "lineno", 1))
                        else:
                            class_shadowed = True
                continue
            if isinstance(stmt, ast.ImportFrom):
                for alias in stmt.names:
                    if alias.name != "*" and (alias.asname or alias.name) == "DATABASES":
                        if class_has_global_databases:
                            lines.append(getattr(stmt, "lineno", 1))
                        else:
                            class_shadowed = True
                continue
            if _TYPE_ALIAS_NODE is not None and isinstance(stmt, _TYPE_ALIAS_NODE):
                for tp_expr in _iter_type_param_exprs(stmt):
                    visit_expr(tp_expr, enclosing_func_shadowed, enclosing_func_shadowed)
                visit_expr(stmt.value, enclosing_func_shadowed, enclosing_func_shadowed)
                if isinstance(stmt.name, ast.Name) and stmt.name.id == "DATABASES":
                    if class_has_global_databases:
                        lines.append(getattr(stmt, "lineno", 1))
                    else:
                        class_shadowed = True
                continue
            if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
                visit_stmts([stmt], class_shadowed, enclosing_func_shadowed)
                if stmt.name == "DATABASES":
                    if class_has_global_databases:
                        lines.append(getattr(stmt, "lineno", 1))
                    else:
                        class_shadowed = True
                continue
            if isinstance(stmt, ast.ClassDef):
                visit_stmts([stmt], class_shadowed, enclosing_func_shadowed)
                if stmt.name == "DATABASES":
                    if class_has_global_databases:
                        lines.append(getattr(stmt, "lineno", 1))
                    else:
                        class_shadowed = True
                continue
            # Conditional/loop/try/with/match statements may not execute; do not treat bindings inside
            # them as shadowing subsequent statements in the class body.
            visit_stmts([stmt], class_shadowed, enclosing_func_shadowed)

    if isinstance(node, ast.Module):
        visit_stmts(node.body, shadowed, shadowed)
    else:
        visit_expr(node, shadowed, shadowed)
    return lines


def _find_module_databases_non_name_binding_lines(
    stmts: list[ast.stmt],
    *,
    include_wildcard: bool,
) -> list[int]:
    """Detect module-scope rebindings of DATABASES that do not use an ast.Name target."""
    lines: list[int] = []
    for stmt in _iter_module_scope_stmts(stmts):
        if isinstance(stmt, ast.Import):
            for alias in stmt.names:
                bound = alias.asname or alias.name.split(".")[0]
                if bound == "DATABASES":
                    lines.append(getattr(stmt, "lineno", 1))
        elif isinstance(stmt, ast.ImportFrom):
            for alias in stmt.names:
                if (include_wildcard and alias.name == "*") or (alias.name != "*" and (alias.asname or alias.name) == "DATABASES"):
                    lines.append(getattr(stmt, "lineno", 1))
        elif isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)) and stmt.name == "DATABASES":
            lines.append(getattr(stmt, "lineno", 1))
        elif _TYPE_ALIAS_NODE is not None and isinstance(stmt, _TYPE_ALIAS_NODE):
            if isinstance(stmt.name, ast.Name) and stmt.name.id == "DATABASES":
                lines.append(getattr(stmt, "lineno", 1))
    for node in _iter_module_scope_nodes(stmts):
        if isinstance(node, ast.ExceptHandler) and node.name == "DATABASES":
            lines.append(getattr(node, "lineno", 1))
        elif isinstance(node, (ast.MatchAs, ast.MatchStar)) and node.name == "DATABASES":
            lines.append(getattr(node, "lineno", 1))
        elif isinstance(node, ast.MatchMapping) and node.rest == "DATABASES":
            lines.append(getattr(node, "lineno", 1))
    return lines


def _is_namespace_dict_call(node: ast.AST, *, include_locals: bool = True) -> bool:
    allowed = {"globals", "locals", "vars"} if include_locals else {"globals"}
    return (
        isinstance(node, ast.Call)
        and isinstance(node.func, ast.Name)
        and node.func.id in allowed
        and len(node.args) == 0
        and len(node.keywords) == 0
    )


def _is_sys_modules_attr_target(node: ast.AST) -> bool:
    return (
        isinstance(node, ast.Attribute)
        and node.attr == "DATABASES"
        and isinstance(node.value, ast.Subscript)
        and isinstance(node.value.value, ast.Attribute)
        and node.value.value.attr == "modules"
    )


def _iter_class_body_eager_nodes(stmts: list[ast.stmt]):
    """Yield nodes executed eagerly inside class bodies (excluding deferred function/lambda/comp bodies)."""
    for stmt in _iter_module_scope_stmts(stmts):
        if isinstance(stmt, ast.ClassDef):
            yield from _iter_module_scope_nodes(stmt.body)
            yield from _iter_class_body_eager_nodes(stmt.body)


def _collect_dynamic_ns_lines_from_nodes(nodes, *, include_locals: bool) -> list[int]:
    lines: list[int] = []
    for node in nodes:
        if isinstance(node, ast.Assign):
            for target in node.targets:
                if (
                    (isinstance(target, ast.Subscript) and _is_namespace_dict_call(target.value, include_locals=include_locals))
                    or _is_sys_modules_attr_target(target)
                ):
                    lines.append(getattr(node, "lineno", 1))
        elif isinstance(node, (ast.AnnAssign, ast.AugAssign)):
            if (
                (isinstance(node.target, ast.Subscript) and _is_namespace_dict_call(node.target.value, include_locals=include_locals))
                or _is_sys_modules_attr_target(node.target)
            ):
                lines.append(getattr(node, "lineno", 1))
        elif isinstance(node, ast.Delete):
            for target in node.targets:
                if (
                    (isinstance(target, ast.Subscript) and _is_namespace_dict_call(target.value, include_locals=include_locals))
                    or _is_sys_modules_attr_target(target)
                ):
                    lines.append(getattr(node, "lineno", 1))
        elif isinstance(node, ast.Call):
            if isinstance(node.func, ast.Name) and node.func.id == "exec":
                lines.append(getattr(node, "lineno", 1))
            elif (
                isinstance(node.func, ast.Name)
                and node.func.id == "setattr"
                and node.args
                and isinstance(node.args[0], ast.Subscript)
                and isinstance(node.args[0].value, ast.Attribute)
                and node.args[0].value.attr == "modules"
            ):
                lines.append(getattr(node, "lineno", 1))
            elif (
                isinstance(node.func, ast.Attribute)
                and node.func.attr in {"update", "setdefault", "pop", "popitem", "clear"}
                and _is_namespace_dict_call(node.func.value, include_locals=include_locals)
            ):
                lines.append(getattr(node, "lineno", 1))
    return lines


def _find_dynamic_namespace_mutation_lines(stmts: list[ast.stmt]) -> list[int]:
    """Detect module-scope and eager class-body dynamic namespace mutations."""
    lines = _collect_dynamic_ns_lines_from_nodes(_iter_module_scope_nodes(stmts), include_locals=True)
    # Class bodies execute eagerly at import time; globals()/exec/sys.modules mutate module globals
    # (locals()/vars() in class bodies target the class namespace, not module globals).
    lines.extend(_collect_dynamic_ns_lines_from_nodes(_iter_class_body_eager_nodes(stmts), include_locals=False))
    return lines


def _ast_touches_databases(tree: ast.Module, *, is_settings_file: bool = False) -> bool:
    """Return True only when module-level code (or explicit `global DATABASES`) binds/mutates DATABASES."""
    if _find_module_databases_non_name_binding_lines(tree.body, include_wildcard=is_settings_file):
        return True
    if is_settings_file and _find_dynamic_namespace_mutation_lines(tree.body):
        return True
    for stmt in _iter_module_scope_stmts(tree.body):
        if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
            if _function_declares_global_databases(stmt):
                return True
        if isinstance(stmt, (ast.For, ast.AsyncFor)) and "DATABASES" in _target_root_names(stmt.target):
            return True
        if isinstance(stmt, (ast.With, ast.AsyncWith)):
            for item in stmt.items:
                if item.optional_vars is not None and "DATABASES" in _target_root_names(item.optional_vars):
                    return True
    for node in _iter_module_scope_nodes(tree.body):
        if isinstance(node, ast.Assign):
            for target in node.targets:
                if "DATABASES" in _target_root_names(target):
                    return True
        elif isinstance(node, (ast.AnnAssign, ast.AugAssign, ast.NamedExpr)):
            if "DATABASES" in _target_root_names(node.target):
                return True
        elif isinstance(node, ast.Delete):
            for target in node.targets:
                if "DATABASES" in _target_root_names(target):
                    return True
        elif isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute):
            if node.func.attr in {"update", "setdefault", "pop", "popitem", "clear"}:
                if "DATABASES" in _target_root_names(node.func.value):
                    return True
        elif isinstance(node, (ast.Lambda, ast.ListComp, ast.SetComp, ast.DictComp, ast.GeneratorExp)):
            # Detect module-level comprehensions/lambdas accessing unshadowed global DATABASES or walrus-binding DATABASES.
            if _collect_unshadowed_databases_lines(node, shadowed=False):
                return True
    # Also detect `global DATABASES` declared in deeply nested functions.
    for node in ast.walk(tree):
        if isinstance(node, ast.Global) and "DATABASES" in node.names:
            return True
    return False


def _find_trailing_databases_override_line(stmts: list[ast.stmt]) -> int | None:
    """Detect any module-level statement after DATABASES = {...} that can rebind DATABASES."""
    lines = _find_module_databases_non_name_binding_lines(stmts, include_wildcard=True)
    lines.extend(_find_dynamic_namespace_mutation_lines(stmts))
    return min(lines) if lines else None


def _analyze_django_settings_ast(relative_path: str, text: str) -> _DjangoParseResult:
    try:
        tree = ast.parse(text, filename=relative_path)
    except SyntaxError as exc:
        line = exc.lineno or 1
        return _DjangoParseResult(
            parse_error_line=line,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="django-settings-parse-error",
                    configuration_key="django.databases.engine",
                    start_line=line,
                    end_line=line,
                    message="Django settings module could not be parsed as valid Python syntax.",
                ),
            ),
        )

    is_settings_file = is_django_settings_filename(relative_path)
    all_unshadowed_db_lines = _collect_unshadowed_databases_lines(tree, shadowed=False)
    non_name_binding_lines = _find_module_databases_non_name_binding_lines(tree.body, include_wildcard=is_settings_file)
    dynamic_ns_lines = _find_dynamic_namespace_mutation_lines(tree.body) if is_settings_file else []
    if not all_unshadowed_db_lines and not non_name_binding_lines and not dynamic_ns_lines:
        return _DjangoParseResult(parse_error_line=None, entries=(), gaps=())

    top_level_assignments: list[tuple[int, ast.stmt, ast.Name, ast.expr]] = []
    for idx, stmt in enumerate(tree.body):
        if isinstance(stmt, ast.Assign):
            for target in stmt.targets:
                if isinstance(target, ast.Name) and target.id == "DATABASES":
                    top_level_assignments.append((idx, stmt, target, stmt.value))
        elif isinstance(stmt, ast.AnnAssign) and isinstance(stmt.target, ast.Name) and stmt.target.id == "DATABASES":
            if stmt.value is not None:
                top_level_assignments.append((idx, stmt, stmt.target, stmt.value))

    if len(top_level_assignments) == 0:
        candidate_lines = all_unshadowed_db_lines + non_name_binding_lines + dynamic_ns_lines
        first_line = min(candidate_lines) if candidate_lines else 1
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key="django.databases.engine",
                    start_line=first_line,
                    end_line=first_line,
                    message="Django DATABASES is wildcard-imported, imported, dynamically written, conditionally assigned, mutated, or lacks an unconditional top-level dict literal.",
                ),
            ),
        )

    if len(top_level_assignments) > 1:
        second_line = getattr(top_level_assignments[1][1], "lineno", 1)
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key="django.databases.engine",
                    start_line=second_line,
                    end_line=second_line,
                    message="Django DATABASES is reassigned multiple times; static provider selection stays unknown.",
                ),
            ),
        )

    stmt_idx, stmt, target_node, db_value = top_level_assignments[0]

    # Chained assignment (e.g. X = DATABASES = {...}) creates an alias that may be mutated.
    if isinstance(stmt, ast.Assign) and len(stmt.targets) != 1:
        line = getattr(stmt, "lineno", 1)
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key="django.databases.engine",
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES is aliased via chained assignment; static provider selection stays unknown.",
                ),
            ),
        )

    # Any other unshadowed reference/mutation/escape (including comprehensions, lambdas, or nested scopes) fails closed!
    other_db_lines = _collect_unshadowed_databases_lines(tree, shadowed=False, ignore_node=target_node)
    if other_db_lines:
        other_line = min(other_db_lines)
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key="django.databases.engine",
                    start_line=other_line,
                    end_line=other_line,
                    message="Django DATABASES is mutated, conditionally updated, or referenced outside its static dict literal.",
                ),
            ),
        )

    # Any trailing module-scope rebinding (wildcard import, explicit DATABASES import/alias,
    # def/class DATABASES, except/match binding) can overwrite DATABASES -> fail closed!
    trailing_override_line = _find_trailing_databases_override_line(tree.body[stmt_idx + 1 :])
    if trailing_override_line is not None:
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key="django.databases.engine",
                    start_line=trailing_override_line,
                    end_line=trailing_override_line,
                    message="Django settings module rebinds or imports DATABASES after its declaration; overrides cannot be ruled out statically.",
                ),
            ),
        )

    if not isinstance(db_value, ast.Dict):
        line = getattr(db_value, "lineno", getattr(stmt, "lineno", 1))
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key="django.databases.engine",
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES value is not a static dictionary literal.",
                ),
            ),
        )

    # Dict unpacking or non-string alias keys can dynamically override any alias -> fail closed for whole dict.
    if any(k is None or not (isinstance(k, ast.Constant) and isinstance(k.value, str)) for k in db_value.keys):
        line = getattr(db_value, "lineno", 1)
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key="django.databases.engine",
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES uses dict unpacking or non-literal alias keys.",
                ),
            ),
        )

    if not db_value.keys:
        line = getattr(db_value, "lineno", 1)
        return _DjangoParseResult(
            parse_error_line=None,
            entries=(),
            gaps=(
                _ParsedDjangoGap(
                    gap_kind="missing-database-provider",
                    configuration_key="django.databases.engine",
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES dictionary is empty and declares no engine.",
                ),
            ),
        )

    alias_counts: dict[str, int] = {}
    alias_second_line: dict[str, int] = {}
    for k in db_value.keys:
        assert isinstance(k, ast.Constant) and isinstance(k.value, str)
        raw_alias = k.value
        alias_counts[raw_alias] = alias_counts.get(raw_alias, 0) + 1
        if alias_counts[raw_alias] == 2:
            alias_second_line[raw_alias] = getattr(k, "lineno", 1)

    entries: list[_ParsedDjangoEntry] = []
    gaps: list[_ParsedDjangoGap] = []
    reported_duplicate_aliases: set[str] = set()

    for key_node, val_node in zip(db_value.keys, db_value.values):
        assert isinstance(key_node, ast.Constant) and isinstance(key_node.value, str)
        raw_alias = key_node.value
        if not _SAFE_ALIAS_RE.fullmatch(raw_alias):
            line = getattr(key_node, "lineno", 1)
            gaps.append(
                _ParsedDjangoGap(
                    gap_kind="unsupported-database-provider-token",
                    configuration_key="django.databases.invalid.engine",
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES alias name is outside the safe identifier format.",
                )
            )
            continue

        config_key = f"django.databases.{raw_alias}.engine"
        if alias_counts[raw_alias] > 1:
            if raw_alias not in reported_duplicate_aliases:
                reported_duplicate_aliases.add(raw_alias)
                dup_line = alias_second_line[raw_alias]
                gaps.append(
                    _ParsedDjangoGap(
                        gap_kind="duplicate-database-setting",
                        configuration_key=config_key,
                        start_line=dup_line,
                        end_line=dup_line,
                        message="Django DATABASES declared duplicate alias entries.",
                    )
                )
            continue

        if not isinstance(val_node, ast.Dict):
            line = getattr(val_node, "lineno", getattr(key_node, "lineno", 1))
            gaps.append(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key=config_key,
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES alias entry is a dynamic expression, variable, or function call.",
                )
            )
            continue

        # Any dict unpacking or non-string key inside the alias dict could override ENGINE -> fail closed.
        if any(k is None or not (isinstance(k, ast.Constant) and isinstance(k.value, str)) for k in val_node.keys):
            line = getattr(val_node, "lineno", 1)
            gaps.append(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key=config_key,
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES alias dict uses unpacking or non-literal keys.",
                )
            )
            continue

        # Inspect ONLY literal "ENGINE" entries. Completely ignore NAME, USER, PASSWORD, HOST, PORT, OPTIONS, etc.
        engine_pairs: list[tuple[ast.Constant, ast.expr]] = []
        for inner_k, inner_v in zip(val_node.keys, val_node.values):
            assert isinstance(inner_k, ast.Constant) and isinstance(inner_k.value, str)
            if inner_k.value == "ENGINE":
                engine_pairs.append((inner_k, inner_v))

        if len(engine_pairs) == 0:
            line = getattr(val_node, "lineno", 1)
            gaps.append(
                _ParsedDjangoGap(
                    gap_kind="missing-database-provider",
                    configuration_key=config_key,
                    start_line=line,
                    end_line=line,
                    message="Django DATABASES alias dict did not declare an ENGINE key.",
                )
            )
            continue

        if len(engine_pairs) > 1:
            dup_line = getattr(engine_pairs[1][0], "lineno", 1)
            gaps.append(
                _ParsedDjangoGap(
                    gap_kind="duplicate-database-setting",
                    configuration_key=config_key,
                    start_line=dup_line,
                    end_line=dup_line,
                    message="Django DATABASES alias dict declared duplicate ENGINE keys.",
                )
            )
            continue

        eng_k, eng_v = engine_pairs[0]
        start_line = getattr(eng_k, "lineno", 1)
        end_line = getattr(eng_v, "end_lineno", None) or getattr(eng_v, "lineno", start_line)

        if not (isinstance(eng_v, ast.Constant) and isinstance(eng_v.value, str)):
            gaps.append(
                _ParsedDjangoGap(
                    gap_kind="dynamic-database-setting",
                    configuration_key=config_key,
                    start_line=start_line,
                    end_line=end_line,
                    message="Django DATABASES ENGINE uses a non-literal or dynamic expression.",
                )
            )
            continue

        raw_token = eng_v.value
        provider_family = DJANGO_ENGINE_ALLOWLIST.get(raw_token)
        if provider_family is None:
            # NEVER echo, log, or hash raw_token: misconfigured files may place secret URLs here.
            gaps.append(
                _ParsedDjangoGap(
                    gap_kind="unsupported-database-provider-token",
                    configuration_key=config_key,
                    start_line=start_line,
                    end_line=end_line,
                    message="Django DATABASES ENGINE token is outside the closed secret-safe allowlist.",
                )
            )
            continue

        entries.append(
            _ParsedDjangoEntry(
                alias=raw_alias,
                configuration_key=config_key,
                provider_token=raw_token,
                provider_family=provider_family,
                start_line=start_line,
                end_line=end_line,
            )
        )

    return _DjangoParseResult(parse_error_line=None, entries=tuple(entries), gaps=tuple(gaps))


def _parse_django_settings_item(
    manifest: ScanManifest,
    item: FileInventoryItem,
    scope: ModuleScope,
    state: _ModuleState,
    facts: list[CodeFact],
    known_gaps: list[str],
) -> None:
    if item.skipped:
        state.has_dynamic_or_invalid_gap = True
        facts.append(
            _create_db_gap(
                manifest,
                file_path=item.relative_path,
                start_line=1,
                end_line=1,
                module_scope=scope,
                gap_kind="declarative-db-setting-size-limit",
                configuration_key="django.databases.engine",
                setting_source="django-settings",
                known_gaps=known_gaps,
                collector_message="Django settings file exceeded max byte-size limit; declarative database settings unavailable.",
            )
        )
        return

    try:
        text = Path(item.absolute_path).read_text(encoding="utf-8-sig")
    except (OSError, UnicodeDecodeError):
        state.has_dynamic_or_invalid_gap = True
        facts.append(
            _create_db_gap(
                manifest,
                file_path=item.relative_path,
                start_line=1,
                end_line=1,
                module_scope=scope,
                gap_kind="django-settings-parse-error",
                configuration_key="django.databases.engine",
                setting_source="django-settings",
                known_gaps=known_gaps,
                collector_message="Django settings file could not be read for static AST inspection.",
            )
        )
        return

    parsed = _analyze_django_settings_ast(item.relative_path, text)
    if parsed.gaps:
        state.has_dynamic_or_invalid_gap = True
        for gap in parsed.gaps:
            facts.append(
                _create_db_gap(
                    manifest,
                    file_path=item.relative_path,
                    start_line=gap.start_line,
                    end_line=gap.end_line,
                    module_scope=scope,
                    gap_kind=gap.gap_kind,
                    configuration_key=gap.configuration_key,
                    setting_source="django-settings",
                    known_gaps=known_gaps,
                    collector_message=gap.message,
                )
            )

    for entry in parsed.entries:
        setting = _ParsedSetting(
            module_scope=scope,
            file_path=item.relative_path,
            start_line=entry.start_line,
            end_line=entry.end_line,
            setting_source="django-settings",
            configuration_key=entry.configuration_key,
            provider_token=entry.provider_token,
            provider_family=entry.provider_family,
            tier=EvidenceTiers.TIER2,
            alias=entry.alias,
        )
        state.settings.append(setting)
        facts.append(_create_setting_fact(manifest, setting))


# ---------------------------------------------------------------------------
# Module scoping & runtime dependency hints (#1028 / #1032 coordination)
# ---------------------------------------------------------------------------


def _index_module_manifests(
    inventory: list[FileInventoryItem],
    existing_facts: list[CodeFact],
) -> tuple[dict[str, ModuleScope], dict[str, ModuleScope]]:
    package_name_by_file: dict[str, str] = {}
    for fact in existing_facts:
        if (
            fact.fact_type == FactTypes.PACKAGE_REFERENCED
            and fact.rule_id == RuleIds.PY_PACKAGE
            and fact.properties.get("dependencyGroup") == "project"
        ):
            candidate = (fact.properties.get("packageName") or fact.target_symbol or "").strip()
            if candidate and _SAFE_PACKAGE_NAME_RE.fullmatch(candidate):
                package_name_by_file[fact.evidence.file_path] = candidate

    manifests_by_dir: dict[str, dict[str, str]] = {}
    for item in inventory:
        base = PurePosixPath(item.relative_path).name
        if base not in PROJECT_MANIFEST_NAMES:
            continue
        # setup.py is inventoried as PythonSource (never executed); other project manifests are PythonMetadata.
        if item.kind != "PythonMetadata" and not (base == "setup.py" and item.kind == "PythonSource"):
            continue
        directory = _posix_dirname(item.relative_path)
        manifests_by_dir.setdefault(directory, {})[base] = item.relative_path

    module_by_dir: dict[str, ModuleScope] = {}
    manifest_to_scope: dict[str, ModuleScope] = {}
    for directory, by_name in sorted(manifests_by_dir.items()):
        canonical_path = ""
        pkg_name: str | None = None
        for name in PROJECT_MANIFEST_PRIORITY:
            if name in by_name:
                if not canonical_path:
                    canonical_path = by_name[name]
                if pkg_name is None and by_name[name] in package_name_by_file:
                    pkg_name = package_name_by_file[by_name[name]]
        canonical_scope = ModuleScope(
            module=directory,
            module_path=canonical_path,
            package_name=pkg_name,
            scope="package",
        )
        module_by_dir[directory] = canonical_scope
        for manifest_path in by_name.values():
            manifest_to_scope[manifest_path] = ModuleScope(
                module=directory,
                module_path=manifest_path,
                package_name=package_name_by_file.get(manifest_path) or pkg_name,
                scope="package",
            )
    return module_by_dir, manifest_to_scope


def _resolve_module_scope(
    repo: Path,
    relative_path: str,
    module_by_dir: dict[str, ModuleScope],
    boundary_cache: dict[str, bool],
) -> ModuleScope:
    resolved_root = repo.resolve()
    current = _posix_dirname(relative_path)
    while True:
        found = module_by_dir.get(current)
        if found is not None:
            return found
        # Honor uninventoried (e.g., excluded) nested project manifest boundaries rather than
        # climbing past them and misattributing a file to an ancestor project.
        if _uninventoried_manifest_exists(resolved_root, current, boundary_cache):
            return ModuleScope(module=current, module_path="", package_name=None, scope="repository")
        if current == ".":
            break
        current = _posix_dirname(current)
    return ModuleScope(module=".", module_path="", package_name=None, scope="repository")


def _uninventoried_manifest_exists(resolved_root: Path, directory: str, cache: dict[str, bool]) -> bool:
    cached = cache.get(directory)
    if cached is not None:
        return cached
    target_dir = resolved_root if directory == "." else (resolved_root / directory).resolve()
    try:
        target_dir.relative_to(resolved_root)
    except ValueError:
        cache[directory] = False
        return False
    exists = any((target_dir / name).is_file() for name in PROJECT_MANIFEST_PRIORITY)
    cache[directory] = exists
    return exists


def _normalize_pep503(name: str) -> str:
    return re.sub(r"[-_.]+", "-", name.strip()).lower()


def _collect_scoped_runtime_dependency_hints(
    manifest: ScanManifest,
    existing_facts: list[CodeFact],
    module_by_dir: dict[str, ModuleScope],
    facts: list[CodeFact],
    known_gaps: list[str],
) -> dict[str, _DepHint]:
    drivers_by_dir: dict[str, dict[str, set[str]]] = {}

    for fact in existing_facts:
        if fact.fact_type != FactTypes.PACKAGE_REFERENCED or fact.rule_id != RuleIds.PY_PACKAGE:
            continue
        props = fact.properties
        # Strictly isolate direct runtime manifest dependencies (#1028 coordination).
        # Excludes lockfiles, dev/test/optional/constraint/unknown/ambiguous requirements,
        # project self-declaration rows, and editable/direct-URL/path boundaries.
        if (
            props.get("sourceKind") != "manifest"
            or props.get("dependencyScope") != "runtime"
            or props.get("dependencyGroup") == "project"
            or props.get("scopeConflict") == "true"
            or props.get("optional") == "true"
            or "referenceKind" in props
        ):
            continue
        raw_name = (props.get("packageName") or fact.target_symbol or "").strip()
        normalized_name = _normalize_pep503(raw_name)
        family = PYTHON_PROVIDER_PACKAGES.get(normalized_name)
        if family is None:
            continue
        owner_file = props.get("includeRootFile") or fact.evidence.file_path
        module_dir = _posix_dirname(owner_file)
        drivers_by_dir.setdefault(module_dir, {}).setdefault(family, set()).add(normalized_name)

    result: dict[str, _DepHint] = {}
    for module_dir, by_family in sorted(drivers_by_dir.items()):
        families = tuple(sorted(by_family))
        all_packages = tuple(sorted({pkg for names in by_family.values() for pkg in names}))
        if len(families) > 1:
            scope = module_by_dir.get(
                module_dir,
                ModuleScope(module=module_dir, module_path="", package_name=None, scope="package"),
            )
            facts.append(
                _create_db_gap(
                    manifest,
                    file_path=scope.module_path or module_dir,
                    start_line=1,
                    end_line=1,
                    module_scope=scope,
                    gap_kind="conflicting-database-dependencies",
                    configuration_key="python.dependencies",
                    setting_source="python-metadata",
                    known_gaps=known_gaps,
                    collector_message="Python module declares conflicting runtime database driver families.",
                    extra={
                        "conflictingFamilies": ",".join(families),
                        "dependencyHintPackages": ",".join(all_packages),
                    },
                )
            )
            result[module_dir] = _DepHint(
                family="unknown",
                status="conflicting-families",
                packages=all_packages,
                observed_families=families,
            )
        elif len(families) == 1:
            result[module_dir] = _DepHint(
                family=families[0],
                status="resolved",
                packages=all_packages,
                observed_families=families,
            )
    return result


def _reconcile_module(
    manifest: ScanManifest,
    state: _ModuleState,
    dep_hint: _DepHint,
    facts: list[CodeFact],
    known_gaps: list[str],
) -> _ModuleSettingSummary:
    distinct_families = tuple(sorted({s.provider_family for s in state.settings}))
    primary_file = state.settings[0].file_path if state.settings else (state.module_scope.module_path or ".")

    configured_family = "unknown"
    configured_family_source = "none"
    configured_setting_key = "none"
    configured_setting_status = "none"
    configured_tier = EvidenceTiers.TIER4

    if len(distinct_families) > 1:
        configured_setting_status = "conflicting"
        facts.append(
            _create_db_gap(
                manifest,
                file_path=primary_file,
                start_line=1,
                end_line=1,
                module_scope=state.module_scope,
                gap_kind="conflicting-database-settings",
                configuration_key="django.databases.engine",
                setting_source="django-settings",
                known_gaps=known_gaps,
                collector_message="Module declares conflicting Django database engine families across aliases or settings files.",
                extra={"conflictingFamilies": ",".join(distinct_families)},
            )
        )
    elif state.has_dynamic_or_invalid_gap:
        configured_setting_status = "ambiguous" if state.settings else "dynamic"
    elif len(distinct_families) == 1 and state.settings:
        configured_family = distinct_families[0]
        configured_family_source = "django-settings"
        configured_setting_key = (
            state.settings[0].configuration_key if len(state.settings) == 1 else "multiple"
        )
        configured_setting_status = "resolved"
        configured_tier = (
            EvidenceTiers.TIER3
            if any(s.tier == EvidenceTiers.TIER3 for s in state.settings)
            else EvidenceTiers.TIER2
        )

    setting_dependency_conflict = False
    if (
        configured_setting_status == "resolved"
        and dep_hint.status == "resolved"
        and configured_family != dep_hint.family
    ):
        setting_dependency_conflict = True
        facts.append(
            _create_db_gap(
                manifest,
                file_path=state.module_scope.module_path or primary_file,
                start_line=1,
                end_line=1,
                module_scope=state.module_scope,
                gap_kind="database-setting-dependency-conflict",
                configuration_key=configured_setting_key,
                setting_source="django-settings",
                known_gaps=known_gaps,
                collector_message="Module declarative database setting conflicts with its scoped runtime database driver dependency.",
                extra={
                    "configuredFamily": configured_family,
                    "dependencyHintFamily": dep_hint.family,
                },
            )
        )

    return _ModuleSettingSummary(
        module_scope=state.module_scope,
        settings=tuple(state.settings),
        has_dynamic_or_invalid_gap=state.has_dynamic_or_invalid_gap,
        configured_family=configured_family,
        configured_family_source=configured_family_source,
        configured_setting_key=configured_setting_key,
        configured_setting_status=configured_setting_status,
        configured_tier=configured_tier,
        observed_configured_families=distinct_families,
        dependency_hint_family=dep_hint.family,
        dependency_hint_status=dep_hint.status,
        dependency_hint_packages=dep_hint.packages,
        observed_dependency_families=dep_hint.observed_families,
        setting_dependency_conflict=setting_dependency_conflict,
    )


# ---------------------------------------------------------------------------
# Explicit sql-ownership/v1 manifests & per-file sidecars
# ---------------------------------------------------------------------------


def _loads_json_no_duplicates(text: str) -> object:
    def reject_duplicates(pairs: list[tuple[str, object]]) -> dict[str, object]:
        result: dict[str, object] = {}
        for key, value in pairs:
            if key in result:
                raise _DuplicateJsonKeyError(f"Duplicate JSON key: {key}")
            result[key] = value
        return result

    return json.loads(text, object_pairs_hook=reject_duplicates)


def _parse_ownership_file(
    manifest: ScanManifest,
    repo: Path,
    item: FileInventoryItem,
    module_by_dir: dict[str, ModuleScope],
    manifest_to_scope: dict[str, ModuleScope],
    boundary_cache: dict[str, bool],
    sql_items: list[FileInventoryItem],
    sql_paths_set: set[str],
    add_claim,
    mark_invalid_explicit,
    facts: list[CodeFact],
    known_gaps: list[str],
) -> None:
    scope = _resolve_module_scope(repo, item.relative_path, module_by_dir, boundary_cache)
    base_dir = _posix_dirname(item.relative_path)
    is_sidecar = item.relative_path.endswith(OWNERSHIP_SIDECAR_SUFFIX)
    sidecar_target_sql = (
        item.relative_path[: -len(".tracemap-sql-ownership.json")] if is_sidecar else None
    )

    def mark_root_invalid_scope() -> None:
        if sidecar_target_sql is not None:
            if sidecar_target_sql in sql_paths_set:
                mark_invalid_explicit(sidecar_target_sql)
            return
        prefix = "" if base_dir == "." else f"{base_dir}/"
        for sql_item in sql_items:
            if not prefix or sql_item.relative_path.startswith(prefix):
                mark_invalid_explicit(sql_item.relative_path)

    def fail_invalid(mark_root: bool = False) -> None:
        if mark_root:
            mark_root_invalid_scope()
        facts.append(
            _create_db_gap(
                manifest,
                file_path=item.relative_path,
                start_line=1,
                end_line=1,
                module_scope=scope,
                gap_kind="invalid-sql-ownership-mapping",
                configuration_key="sql-ownership/v1",
                setting_source="sql-ownership",
                known_gaps=known_gaps,
                collector_message="SQL ownership mapping failed sql-ownership/v1 schema or path validation.",
            )
        )

    if item.skipped:
        fail_invalid(True)
        return

    try:
        text = Path(item.absolute_path).read_text(encoding="utf-8-sig")
    except (OSError, UnicodeDecodeError):
        fail_invalid(True)
        return

    try:
        parsed = _loads_json_no_duplicates(text)
    except (json.JSONDecodeError, _DuplicateJsonKeyError):
        fail_invalid(True)
        return

    if not isinstance(parsed, dict):
        fail_invalid(True)
        return

    if is_sidecar:
        if not set(parsed.keys()).issubset(_SIDECAR_ROOT_KEYS) or parsed.get("schemaVersion") != OWNERSHIP_SCHEMA_VERSION:
            fail_invalid(True)
            return
        assert sidecar_target_sql is not None
        if sidecar_target_sql not in sql_paths_set:
            fail_invalid(False)
            return
        owner = _resolve_owner_manifest(base_dir, parsed.get("ownerProject"), manifest_to_scope)
        intent = _parse_optional_engine_family(parsed.get("engineFamily", _MISSING))
        set_id = _parse_optional_migration_set_id(parsed.get("migrationSetId", _MISSING))
        if owner is None or intent is None or set_id is None:
            fail_invalid(True)
            return
        add_claim(
            _OwnershipClaim(
                sql_path=sidecar_target_sql,
                owner_module_dir=owner.module,
                owner_module_path=owner.module_path,
                ownership_basis="explicit-sql-ownership-sidecar",
                migration_set_id=set_id
                or _deterministic_migration_set_id(
                    owner.module,
                    _posix_dirname(sidecar_target_sql),
                    "explicit-sql-ownership-sidecar",
                ),
                explicit_intent_engine=intent,
                source_path=item.relative_path,
            )
        )
        return

    mappings = parsed.get("mappings")
    if (
        not set(parsed.keys()).issubset(_MANIFEST_ROOT_KEYS)
        or parsed.get("schemaVersion") != OWNERSHIP_SCHEMA_VERSION
        or not isinstance(mappings, list)
    ):
        fail_invalid(True)
        return

    for entry in mappings:
        if not isinstance(entry, dict):
            fail_invalid(False)
            continue

        raw_recursive = entry.get("recursive", _MISSING)
        if raw_recursive is _MISSING:
            recursive: bool | None = False
        elif isinstance(raw_recursive, bool):
            recursive = raw_recursive
        else:
            recursive = None
        effective_recursive = True if recursive is None else recursive

        matched_sql_paths: set[str] = set()
        paths_valid = True

        if "sqlPaths" in entry:
            raw_sql_paths = entry["sqlPaths"]
            if not isinstance(raw_sql_paths, list):
                paths_valid = False
            else:
                for raw_path in raw_sql_paths:
                    if not isinstance(raw_path, str):
                        paths_valid = False
                        continue
                    resolved = _resolve_bounded_relative_path(base_dir, raw_path)
                    if resolved is None:
                        paths_valid = False
                        continue
                    if resolved in sql_paths_set:
                        matched_sql_paths.add(resolved)

        if "sqlDirectories" in entry:
            raw_sql_dirs = entry["sqlDirectories"]
            if not isinstance(raw_sql_dirs, list):
                paths_valid = False
            else:
                for raw_dir in raw_sql_dirs:
                    if not isinstance(raw_dir, str):
                        paths_valid = False
                        continue
                    resolved_dir = _resolve_bounded_relative_path(base_dir, raw_dir)
                    if resolved_dir is None:
                        paths_valid = False
                        continue
                    for sql_item in sql_items:
                        sql_dir = _posix_dirname(sql_item.relative_path)
                        if effective_recursive:
                            if resolved_dir == "." or sql_dir == resolved_dir or sql_dir.startswith(f"{resolved_dir}/"):
                                matched_sql_paths.add(sql_item.relative_path)
                        else:
                            if sql_dir == resolved_dir:
                                matched_sql_paths.add(sql_item.relative_path)

        keys_valid = set(entry.keys()).issubset(_MANIFEST_MAPPING_KEYS)
        owner = _resolve_owner_manifest(base_dir, entry.get("ownerProject"), manifest_to_scope)
        intent = _parse_optional_engine_family(entry.get("engineFamily", _MISSING))
        set_id = _parse_optional_migration_set_id(entry.get("migrationSetId", _MISSING))
        has_selector = ("sqlPaths" in entry) or ("sqlDirectories" in entry)

        if (
            not keys_valid
            or owner is None
            or intent is None
            or set_id is None
            or recursive is None
            or not paths_valid
            or not has_selector
        ):
            for sql_path in matched_sql_paths:
                mark_invalid_explicit(sql_path)
            fail_invalid(False)
            continue

        for sql_path in sorted(matched_sql_paths):
            add_claim(
                _OwnershipClaim(
                    sql_path=sql_path,
                    owner_module_dir=owner.module,
                    owner_module_path=owner.module_path,
                    ownership_basis="explicit-sql-ownership-manifest",
                    migration_set_id=set_id
                    or _deterministic_migration_set_id(
                        owner.module,
                        _posix_dirname(sql_path),
                        "explicit-sql-ownership-manifest",
                    ),
                    explicit_intent_engine=intent,
                    source_path=item.relative_path,
                )
            )


def _emit_sql_resource_fact(
    manifest: ScanManifest,
    sql_item: FileInventoryItem,
    claims: list[_OwnershipClaim],
    has_invalid_explicit_intent: bool,
    summaries_by_dir: dict[str, _ModuleSettingSummary],
    manifest_to_scope: dict[str, ModuleScope],
    facts: list[CodeFact],
    known_gaps: list[str],
) -> None:
    distinct_owner_dirs = sorted({c.owner_module_dir for c in claims})

    if not distinct_owner_dirs:
        facts.append(
            create_fact(
                manifest,
                FactTypes.SQL_RESOURCE_DECLARED,
                RuleIds.PY_DATABASE_SQL_RESOURCE,
                EvidenceTiers.TIER4,
                evidence(sql_item.relative_path, 1, 1, EXTRACTOR_ID, ScannerVersions.DECLARATIVE_DB, None),
                project_path=None,
                source_symbol=sql_item.relative_path,
                target_symbol="unknown",
                contract_element="unowned",
                properties={
                    "adapter": ADAPTER_NAME,
                    "configuredFamily": "unknown",
                    "configuredFamilySource": "none",
                    "configuredSettingKey": "none",
                    "configuredSettingStatus": "none",
                    "dependencyHintFamily": "unknown",
                    "dependencyHintStatus": "not-evaluated-unowned",
                    "explicitIntentEngine": "unknown",
                    "limitations": SQL_RESOURCE_LIMITATION,
                    "lowerLayerDisagreement": "false",
                    "migrationSetId": "unowned",
                    "module": "unowned",
                    "modulePath": "",
                    "ownershipBasis": "unowned",
                    "ownershipStatus": "unowned",
                    "parserSwitchAllowed": "false",
                    "resolvedProviderBasis": "invalid-explicit-intent" if has_invalid_explicit_intent else "unknown",
                    "resolvedProviderFamily": "unknown",
                    "runtimeUseProven": "false",
                    "scope": "unowned",
                    "useProven": "false",
                },
            )
        )
        facts.append(
            _create_db_gap(
                manifest,
                file_path=sql_item.relative_path,
                start_line=1,
                end_line=1,
                module_scope=ModuleScope(module="unowned", module_path="", package_name=None, scope="repository"),
                gap_kind="unowned-sql-resource",
                configuration_key="sql-resource",
                setting_source="sql-resource",
                known_gaps=known_gaps,
                collector_message="Standalone SQL resource lacks explicit ownership linkage and remained neutral.",
                scope_override="unowned",
            )
        )
        return

    if len(distinct_owner_dirs) > 1:
        facts.append(
            create_fact(
                manifest,
                FactTypes.SQL_RESOURCE_DECLARED,
                RuleIds.PY_DATABASE_SQL_RESOURCE,
                EvidenceTiers.TIER4,
                evidence(sql_item.relative_path, 1, 1, EXTRACTOR_ID, ScannerVersions.DECLARATIVE_DB, None),
                project_path=None,
                source_symbol=sql_item.relative_path,
                target_symbol="unknown",
                contract_element="competing",
                properties={
                    "adapter": ADAPTER_NAME,
                    "configuredFamily": "unknown",
                    "configuredFamilySource": "none",
                    "configuredSettingKey": "none",
                    "configuredSettingStatus": "none",
                    "dependencyHintFamily": "unknown",
                    "dependencyHintStatus": "not-evaluated-unowned",
                    "explicitIntentEngine": "unknown",
                    "limitations": SQL_RESOURCE_LIMITATION,
                    "lowerLayerDisagreement": "false",
                    "migrationSetId": "competing",
                    "module": "competing",
                    "modulePath": "",
                    "ownershipBasis": "competing",
                    "ownershipStatus": "competing",
                    "parserSwitchAllowed": "false",
                    "resolvedProviderBasis": "conflicting-inference",
                    "resolvedProviderFamily": "unknown",
                    "runtimeUseProven": "false",
                    "scope": "unowned",
                    "useProven": "false",
                },
            )
        )
        facts.append(
            _create_db_gap(
                manifest,
                file_path=sql_item.relative_path,
                start_line=1,
                end_line=1,
                module_scope=ModuleScope(module="competing", module_path="", package_name=None, scope="repository"),
                gap_kind="competing-sql-ownership",
                configuration_key="sql-resource",
                setting_source="sql-ownership",
                known_gaps=known_gaps,
                collector_message="Multiple Python modules claimed static ownership of the same standalone SQL resource.",
                scope_override="unowned",
            )
        )
        return

    owner_dir = distinct_owner_dirs[0]
    primary_claim = _select_primary_claim(claims)
    summary = summaries_by_dir.get(owner_dir)
    claimed_scope = manifest_to_scope.get(primary_claim.owner_module_path)
    owner_scope = claimed_scope or (
        summary.module_scope
        if summary is not None
        else ModuleScope(
            module=owner_dir,
            module_path=primary_claim.owner_module_path,
            package_name=None,
            scope="package",
        )
    )

    distinct_intents = sorted({c.explicit_intent_engine for c in claims if c.explicit_intent_engine != "unknown"})
    intent_conflict = len(distinct_intents) > 1
    explicit_intent_engine = (
        distinct_intents[0] if (not has_invalid_explicit_intent and len(distinct_intents) == 1) else "unknown"
    )

    configured_family = summary.configured_family if summary else "unknown"
    configured_family_source = summary.configured_family_source if summary else "none"
    configured_setting_key = summary.configured_setting_key if summary else "none"
    configured_setting_status = summary.configured_setting_status if summary else "none"
    dependency_hint_family = summary.dependency_hint_family if summary else "unknown"
    dependency_hint_status = summary.dependency_hint_status if summary else "none"
    dependency_hint_packages = summary.dependency_hint_packages if summary else ()
    observed_configured_families = summary.observed_configured_families if summary else ()
    observed_dependency_families = summary.observed_dependency_families if summary else ()

    resolved_provider_family = "unknown"
    resolved_provider_basis = "unknown"
    resolved_tier = EvidenceTiers.TIER4
    lower_layer_disagreement = False

    if has_invalid_explicit_intent:
        resolved_provider_family = "unknown"
        resolved_provider_basis = "invalid-explicit-intent"
        resolved_tier = EvidenceTiers.TIER4
    elif intent_conflict:
        resolved_provider_family = "unknown"
        resolved_provider_basis = "conflicting-inference"
        resolved_tier = EvidenceTiers.TIER4
        facts.append(
            _create_db_gap(
                manifest,
                file_path=sql_item.relative_path,
                start_line=1,
                end_line=1,
                module_scope=owner_scope,
                gap_kind="sql-resource-conflicting-provider-evidence",
                configuration_key="sql-ownership/v1",
                setting_source="sql-ownership",
                known_gaps=known_gaps,
                collector_message="Conflicting explicit sql-ownership/v1 engineFamily declarations for the same SQL resource.",
            )
        )
    elif explicit_intent_engine != "unknown":
        resolved_provider_family = explicit_intent_engine
        resolved_provider_basis = "explicit-sql-ownership-intent"
        resolved_tier = EvidenceTiers.TIER2
        configured_disagrees = any(f != explicit_intent_engine for f in observed_configured_families)
        dependency_disagrees = any(f != explicit_intent_engine for f in observed_dependency_families)
        if configured_disagrees or dependency_disagrees:
            lower_layer_disagreement = True
            extra: dict[str, str] = {
                "configuredFamily": configured_family,
                "dependencyHintFamily": dependency_hint_family,
                "explicitIntentEngine": explicit_intent_engine,
            }
            if observed_configured_families:
                extra["observedConfiguredFamilies"] = ",".join(observed_configured_families)
            if observed_dependency_families:
                extra["observedDependencyFamilies"] = ",".join(observed_dependency_families)
            facts.append(
                _create_db_gap(
                    manifest,
                    file_path=sql_item.relative_path,
                    start_line=1,
                    end_line=1,
                    module_scope=owner_scope,
                    gap_kind="sql-attribution-intent-lower-layer-disagreement",
                    configuration_key="sql-ownership/v1",
                    setting_source="sql-resource",
                    known_gaps=known_gaps,
                    collector_message="Explicit sql-ownership/v1 engineFamily disagreed with lower-layer declarative setting or dependency hint.",
                    extra=extra,
                )
            )
    else:
        has_module_conflict = (
            bool(summary and summary.setting_dependency_conflict)
            or configured_setting_status in {"conflicting", "ambiguous", "dynamic"}
            or dependency_hint_status == "conflicting-families"
        )
        if has_module_conflict:
            resolved_provider_family = "unknown"
            resolved_provider_basis = "conflicting-inference"
            resolved_tier = EvidenceTiers.TIER4
        elif configured_family != "unknown":
            resolved_provider_family = configured_family
            resolved_provider_basis = "declarative-database-setting"
            resolved_tier = summary.configured_tier if summary else EvidenceTiers.TIER2
        elif dependency_hint_family != "unknown":
            resolved_provider_family = dependency_hint_family
            resolved_provider_basis = "scoped-dependency-hint"
            resolved_tier = EvidenceTiers.TIER2

    props: dict[str, object | None] = {
        "adapter": ADAPTER_NAME,
        "configuredFamily": configured_family,
        "configuredFamilySource": configured_family_source,
        "configuredSettingKey": configured_setting_key,
        "configuredSettingStatus": configured_setting_status,
        "dependencyHintFamily": dependency_hint_family,
        "dependencyHintStatus": dependency_hint_status,
        "explicitIntentEngine": explicit_intent_engine,
        "limitations": SQL_RESOURCE_LIMITATION,
        "lowerLayerDisagreement": "true" if lower_layer_disagreement else "false",
        "migrationSetId": primary_claim.migration_set_id,
        "module": owner_scope.module,
        "modulePath": owner_scope.module_path,
        "ownershipBasis": primary_claim.ownership_basis,
        "ownershipStatus": "owned",
        "parserSwitchAllowed": "false",
        "resolvedProviderBasis": resolved_provider_basis,
        "resolvedProviderFamily": resolved_provider_family,
        "runtimeUseProven": "false",
        "scope": "package",
        "useProven": "false",
    }
    if owner_scope.package_name:
        props["packageName"] = owner_scope.package_name
    if dependency_hint_packages:
        props["dependencyHintPackages"] = ",".join(dependency_hint_packages)

    facts.append(
        create_fact(
            manifest,
            FactTypes.SQL_RESOURCE_DECLARED,
            RuleIds.PY_DATABASE_SQL_RESOURCE,
            resolved_tier,
            evidence(sql_item.relative_path, 1, 1, EXTRACTOR_ID, ScannerVersions.DECLARATIVE_DB, None),
            project_path=owner_scope.module_path,
            source_symbol=sql_item.relative_path,
            target_symbol=resolved_provider_family,
            contract_element=primary_claim.migration_set_id,
            properties=props,
        )
    )


def _select_primary_claim(claims: list[_OwnershipClaim]) -> _OwnershipClaim:
    def rank(basis: str) -> int:
        if basis == "explicit-sql-ownership-sidecar":
            return 0
        return 1

    return sorted(
        claims,
        key=lambda c: (rank(c.ownership_basis), c.source_path, c.migration_set_id),
    )[0]


def _create_setting_fact(manifest: ScanManifest, setting: _ParsedSetting) -> CodeFact:
    props: dict[str, object | None] = {
        "adapter": ADAPTER_NAME,
        "configurationKey": setting.configuration_key,
        "databaseAlias": setting.alias,
        "limitations": SETTING_LIMITATION,
        "module": setting.module_scope.module,
        "modulePath": setting.module_scope.module_path,
        "parserSwitchAllowed": "false",
        "providerFamily": setting.provider_family,
        "providerToken": setting.provider_token,
        "runtimeUseProven": "false",
        "scope": setting.module_scope.scope,
        "settingSource": setting.setting_source,
        "useProven": "false",
    }
    if setting.module_scope.package_name:
        props["packageName"] = setting.module_scope.package_name

    return create_fact(
        manifest,
        FactTypes.DATABASE_SETTING_DECLARED,
        RuleIds.PY_DECLARATIVE_DB_SETTINGS,
        setting.tier,
        evidence(
            setting.file_path,
            setting.start_line,
            setting.end_line,
            EXTRACTOR_ID,
            ScannerVersions.DECLARATIVE_DB,
            None,
        ),
        project_path=setting.module_scope.module_path or None,
        source_symbol=setting.module_scope.module,
        target_symbol=setting.provider_family,
        contract_element=setting.configuration_key,
        properties=props,
    )


def _create_db_gap(
    manifest: ScanManifest,
    *,
    file_path: str,
    start_line: int,
    end_line: int,
    module_scope: ModuleScope,
    gap_kind: str,
    configuration_key: str,
    setting_source: str,
    known_gaps: list[str],
    collector_message: str,
    scope_override: str | None = None,
    extra: dict[str, str] | None = None,
) -> CodeFact:
    known_gaps.append(f"{gap_kind}: {collector_message}")
    props: dict[str, object | None] = {
        "adapter": ADAPTER_NAME,
        "category": gap_kind,
        "configurationKey": configuration_key,
        "coverageLabel": "reduced",
        "gapKind": gap_kind,
        "limitations": GAP_LIMITATION,
        "module": module_scope.module,
        "modulePath": module_scope.module_path,
        "scope": scope_override or module_scope.scope,
        "settingSource": setting_source,
    }
    if extra:
        props.update(extra)
    if module_scope.package_name:
        props["packageName"] = module_scope.package_name

    return create_fact(
        manifest,
        FactTypes.ANALYSIS_GAP,
        RuleIds.PY_DECLARATIVE_DB_SETTINGS_GAP,
        EvidenceTiers.TIER4,
        evidence(
            file_path,
            start_line,
            end_line,
            EXTRACTOR_ID,
            ScannerVersions.DECLARATIVE_DB,
            None,
        ),
        project_path=module_scope.module_path or None,
        target_symbol=configuration_key,
        properties=props,
    )


def _resolve_owner_manifest(
    base_dir: str,
    raw_owner: object,
    manifest_to_scope: dict[str, ModuleScope],
) -> ModuleScope | None:
    if not isinstance(raw_owner, str):
        return None
    resolved = _resolve_bounded_relative_path(base_dir, raw_owner)
    if resolved is None:
        return None
    return manifest_to_scope.get(resolved)


def _parse_optional_engine_family(value: object) -> str | None:
    if value is _MISSING:
        return "unknown"
    if not isinstance(value, str) or value not in OWNERSHIP_INTENT_ENGINE_FAMILIES:
        return None
    return value


def _parse_optional_migration_set_id(value: object) -> str | None:
    if value is _MISSING:
        return ""
    if not isinstance(value, str) or not _SAFE_MIGRATION_SET_ID_RE.fullmatch(value):
        return None
    return value


def _resolve_bounded_relative_path(base_dir: str, raw_relative: str) -> str | None:
    trimmed = raw_relative.strip()
    if (
        not trimmed
        or "\\" in trimmed
        or trimmed.startswith("/")
        or _WINDOWS_DRIVE_RE.match(trimmed)
        or "://" in trimmed
        or "@" in trimmed
    ):
        return None
    combined = trimmed if base_dir == "." else f"{base_dir}/{trimmed}"
    parts: list[str] = []
    for segment in combined.split("/"):
        if segment in {"", "."}:
            continue
        if segment == "..":
            if not parts:
                return None
            parts.pop()
        else:
            parts.append(segment)
    return "/".join(parts) if parts else "."


def _deterministic_migration_set_id(owner_module: str, scope_directory: str, basis: str) -> str:
    return f"migset-{sha256_hex(f'{owner_module}|{scope_directory}|{basis}', 16)}"


def _posix_dirname(relative_path: str) -> str:
    normalized = relative_path.replace("\\", "/")
    parent = str(PurePosixPath(normalized).parent)
    return "." if parent in {"", "."} else parent
