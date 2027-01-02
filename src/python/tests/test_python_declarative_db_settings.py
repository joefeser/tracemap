"""Tests for Python secret-safe declarative database settings & SQL resource attribution (FX-14b / #1031).

All fixtures are offline synthetic repos; no settings modules are imported or executed,
no network calls occur, and no database connections are made.
"""
from __future__ import annotations

import importlib.util
import json
import sqlite3
import subprocess
from pathlib import Path

from tracemap_py.constants import EvidenceTiers, FactTypes, RuleIds, ScannerVersions
from tracemap_py.engine import make_options, scan
from tracemap_py.hashes import sha256_hex

ROOT = Path(__file__).resolve().parents[3]


def _load_artifact_validator():
    spec = importlib.util.spec_from_file_location(
        "validate_adapter_artifacts",
        ROOT / "scripts/validate-adapter-artifacts.py",
    )
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _git(repo: Path, *arguments: str) -> None:
    subprocess.run(["git", *arguments], cwd=repo, check=True, capture_output=True, text=True)


def _init_repo(tmp_path: Path, name: str, files: dict[str, str | bytes]) -> Path:
    repo = tmp_path / name
    repo.mkdir(parents=True, exist_ok=True)
    for rel, content in files.items():
        target = repo / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        if isinstance(content, bytes):
            target.write_bytes(content)
        else:
            target.write_text(content, encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "fx14b-fixture")
    return repo


def _db_settings(facts):
    return [f for f in facts if f.fact_type == "DatabaseSettingDeclared"]


def _sql_resources(facts):
    return [f for f in facts if f.fact_type == "SqlResourceDeclared"]


def _db_gaps(facts):
    return [
        f
        for f in facts
        if f.fact_type == "AnalysisGap" and f.rule_id == "python.database.declarative-settings.gap.v1"
    ]


def test_fx14b_django_orders_vs_billing_and_dev_test_isolation(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-monorepo",
        {
            "services/orders/pyproject.toml": (
                '[project]\n'
                'name = "orders-service"\n'
                'version = "1.0.0"\n'
                'dependencies = ["django>=5.0", "psycopg>=3.2.0"]\n'
                '[project.optional-dependencies]\n'
                'dev = ["aiosqlite>=0.20.0", "mysqlclient>=2.2.0"]\n'
                'test = ["pytest>=8.3.0", "pymysql>=1.1.1"]\n'
            ),
            "services/orders/requirements-dev.txt": "aiosqlite==0.20.0\nmysqlclient==2.2.4\n",
            "services/orders/requirements-test.txt": "pytest==8.3.0\npymysql==1.1.1\n",
            "services/orders/settings.py": (
                'DATABASES = {\n'
                '    "default": {\n'
                '        "ENGINE": "django.db.backends.postgresql",\n'
                '        "NAME": "orders_db",\n'
                '        "USER": "orders_user",\n'
                '        "PASSWORD": "not-read-or-stored",\n'
                '        "HOST": "db.internal",\n'
                '        "PORT": "5432",\n'
                '    }\n'
                '}\n'
            ),
            "services/orders/sql/001_orders.sql": "CREATE TABLE orders (id INT PRIMARY KEY);\n",
            "services/orders/sql/unmapped_in_orders.sql": "SELECT id FROM orders;\n",
            "services/billing/requirements.txt": "django==5.1.0\nmysqlclient==2.2.4\n",
            "services/billing/settings.py": (
                'DATABASES = {\n'
                '    "default": {\n'
                '        "ENGINE": "django.db.backends.mysql",\n'
                '    }\n'
                '}\n'
            ),
            "services/billing/sql/001_billing.sql": "CREATE TABLE invoices (id INT PRIMARY KEY);\n",
            "sql/standalone_unmapped.sql": "SELECT 1;\n",
            "tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "mappings": [
                        {
                            "ownerProject": "services/orders/pyproject.toml",
                            "migrationSetId": "orders-core",
                            "sqlPaths": ["services/orders/sql/001_orders.sql"],
                        }
                    ],
                },
                indent=2,
            ),
        },
    )

    out = tmp_path / "out"
    manifest, facts = scan(make_options(str(repo), str(out)))

    assert manifest.scanner_version == ScannerVersions.TRACE_MAP_PY == "python-adapter/0.6.0"

    settings = _db_settings(facts)
    assert len(settings) == 2

    orders_setting = next(s for s in settings if s.properties.get("module") == "services/orders")
    assert orders_setting.rule_id == RuleIds.PY_DECLARATIVE_DB_SETTINGS == "python.database.declarative-settings.v1"
    assert orders_setting.evidence_tier == EvidenceTiers.TIER2
    assert orders_setting.project_path == "services/orders/pyproject.toml"
    assert orders_setting.target_symbol == "postgresql"
    assert orders_setting.contract_element == "django.databases.default.engine"
    assert orders_setting.evidence.file_path == "services/orders/settings.py"
    assert orders_setting.evidence.start_line == 3
    assert orders_setting.evidence.end_line == 3
    assert orders_setting.evidence.snippet_hash is None
    assert orders_setting.properties["adapter"] == "python"
    assert orders_setting.properties["module"] == "services/orders"
    assert orders_setting.properties["modulePath"] == "services/orders/pyproject.toml"
    assert orders_setting.properties["packageName"] == "orders-service"
    assert orders_setting.properties["configurationKey"] == "django.databases.default.engine"
    assert orders_setting.properties["scope"] == "package"
    assert orders_setting.properties["providerToken"] == "django.db.backends.postgresql"
    assert orders_setting.properties["providerFamily"] == "postgresql"
    assert orders_setting.properties["settingSource"] == "django-settings"
    assert orders_setting.properties["runtimeUseProven"] == "false"
    assert orders_setting.properties["useProven"] == "false"
    assert orders_setting.properties["parserSwitchAllowed"] == "false"
    assert orders_setting.properties["limitations"]

    resources = _sql_resources(facts)
    assert len(resources) == 4

    linked_orders = next(r for r in resources if r.evidence.file_path == "services/orders/sql/001_orders.sql")
    assert linked_orders.rule_id == RuleIds.PY_DATABASE_SQL_RESOURCE == "python.database.sql-resource.v1"
    assert linked_orders.evidence_tier == EvidenceTiers.TIER2
    assert linked_orders.project_path == "services/orders/pyproject.toml"
    assert linked_orders.target_symbol == "postgresql"
    assert linked_orders.contract_element == "orders-core"
    assert linked_orders.evidence.snippet_hash is None
    assert linked_orders.properties["adapter"] == "python"
    assert linked_orders.properties["module"] == "services/orders"
    assert linked_orders.properties["modulePath"] == "services/orders/pyproject.toml"
    assert linked_orders.properties["ownershipStatus"] == "owned"
    assert linked_orders.properties["ownershipBasis"] == "explicit-sql-ownership-manifest"
    assert linked_orders.properties["migrationSetId"] == "orders-core"
    assert linked_orders.properties["explicitIntentEngine"] == "unknown"
    assert linked_orders.properties["configuredFamily"] == "postgresql"
    assert linked_orders.properties["configuredFamilySource"] == "django-settings"
    assert linked_orders.properties["configuredSettingKey"] == "django.databases.default.engine"
    assert linked_orders.properties["configuredSettingStatus"] == "resolved"
    assert linked_orders.properties["dependencyHintFamily"] == "postgresql"
    assert linked_orders.properties["dependencyHintStatus"] == "resolved"
    assert linked_orders.properties["dependencyHintPackages"] == "psycopg"
    assert linked_orders.properties["lowerLayerDisagreement"] == "false"
    assert linked_orders.properties["resolvedProviderFamily"] == "postgresql"
    assert linked_orders.properties["resolvedProviderBasis"] == "declarative-database-setting"
    assert linked_orders.properties["runtimeUseProven"] == "false"
    assert linked_orders.properties["useProven"] == "false"
    assert linked_orders.properties["parserSwitchAllowed"] == "false"
    assert linked_orders.properties["scope"] == "package"

    # Unmapped SQL files — even inside services/orders — MUST stay neutral/unowned!
    for unmapped_path in (
        "services/orders/sql/unmapped_in_orders.sql",
        "services/billing/sql/001_billing.sql",
        "sql/standalone_unmapped.sql",
    ):
        res = next(r for r in resources if r.evidence.file_path == unmapped_path)
        assert res.evidence_tier == EvidenceTiers.TIER4
        assert res.project_path is None
        assert res.target_symbol == "unknown"
        assert res.properties["ownershipStatus"] == "unowned"
        assert res.properties["configuredFamily"] == "unknown"
        assert res.properties["dependencyHintFamily"] == "unknown"
        assert res.properties["resolvedProviderFamily"] == "unknown"
        assert res.properties["runtimeUseProven"] == "false"
        assert res.properties["useProven"] == "false"
        assert res.properties["parserSwitchAllowed"] == "false"

    # Dev/test drivers and sibling billing must NOT trigger false dependency conflict gaps.
    assert not any(g.properties.get("gapKind") == "database-setting-dependency-conflict" for g in _db_gaps(facts))
    assert not any(g.properties.get("gapKind") == "conflicting-database-dependencies" for g in _db_gaps(facts))


def test_fx14b_all_allowlisted_django_engines_and_no_execution(tmp_path: Path) -> None:
    canary = tmp_path / "must-not-exist.txt"
    allowlisted = [
        ("pg", "django.db.backends.postgresql", "postgresql"),
        ("pg2", "django.db.backends.postgresql_psycopg2", "postgresql"),
        ("postgis", "django.contrib.gis.db.backends.postgis", "postgresql"),
        ("mysql", "django.db.backends.mysql", "mysql"),
        ("gismysql", "django.contrib.gis.db.backends.mysql", "mysql"),
        ("sqlite", "django.db.backends.sqlite3", "sqlite"),
        ("spatialite", "django.contrib.gis.db.backends.spatialite", "sqlite"),
        ("oracle", "django.db.backends.oracle", "oracle"),
        ("gisoracle", "django.contrib.gis.db.backends.oracle", "oracle"),
        ("mssql", "mssql", "sqlserver"),
        ("pyodbc_sqlserver", "sql_server.pyodbc", "sqlserver"),
    ]
    files: dict[str, str] = {}
    for slug, token, _ in allowlisted:
        files[f"apps/{slug}/pyproject.toml"] = f'[project]\nname = "{slug}"\nversion = "0.1.0"\n'
        prefix = f"from pathlib import Path\nPath({str(canary)!r}).write_text('executed')\n" if slug == "pg" else ""
        files[f"apps/{slug}/settings.py"] = (
            f"{prefix}"
            "DATABASES = {\n"
            f'    "default": {{"ENGINE": "{token}"}}\n'
            "}\n"
        )

    repo = _init_repo(tmp_path, "fx14b-allowlist", files)
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))

    assert not canary.exists(), "Scanned Django settings.py must NEVER be executed!"

    actual = sorted(
        (s.properties["module"], s.properties["providerToken"], s.properties["providerFamily"], s.evidence_tier)
        for s in _db_settings(facts)
    )
    expected = sorted(
        (f"apps/{slug}", token, family, EvidenceTiers.TIER2)
        for slug, token, family in allowlisted
    )
    assert actual == expected


def test_fx14b_multiple_aliases_same_family_collapses_and_conflicting_families_fail_closed(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-multi-alias",
        {
            "apps/same_family/pyproject.toml": '[project]\nname = "same-family"\nversion = "0.1.0"\ndependencies = ["psycopg>=3.2"]\n',
            "apps/same_family/settings.py": (
                "DATABASES = {\n"
                '    "default": {"ENGINE": "django.db.backends.postgresql"},\n'
                '    "analytics": {"ENGINE": "django.contrib.gis.db.backends.postgis"},\n'
                "}\n"
            ),
            "apps/same_family/sql/001.sql": "CREATE TABLE events (id INT);\n",
            "apps/same_family/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "migrationSetId": "same-set"}
            ),
            "apps/conflict_family/pyproject.toml": '[project]\nname = "conflict-family"\nversion = "0.1.0"\n',
            "apps/conflict_family/settings.py": (
                "DATABASES = {\n"
                '    "default": {"ENGINE": "django.db.backends.postgresql"},\n'
                '    "analytics": {"ENGINE": "django.db.backends.mysql"},\n'
                "}\n"
            ),
            "apps/conflict_family/sql/001.sql": "CREATE TABLE invoices (id INT);\n",
            "apps/conflict_family/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "migrationSetId": "conflict-set"}
            ),
            "apps/partial_dyn/pyproject.toml": '[project]\nname = "partial-dyn"\nversion = "0.1.0"\n',
            "apps/partial_dyn/settings.py": (
                "import os\n"
                "DATABASES = {\n"
                '    "default": {"ENGINE": "django.db.backends.postgresql"},\n'
                '    "analytics": {"ENGINE": os.environ["ANALYTICS_DB_ENGINE"]},\n'
                "}\n"
            ),
            "apps/partial_dyn/sql/001.sql": "CREATE TABLE logs (id INT);\n",
            "apps/partial_dyn/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "migrationSetId": "partial-set"}
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps = _db_gaps(facts)

    # Same family across aliases collapses cleanly!
    same_settings = [s for s in _db_settings(facts) if s.properties["module"] == "apps/same_family"]
    assert sorted(s.properties["configurationKey"] for s in same_settings) == [
        "django.databases.analytics.engine",
        "django.databases.default.engine",
    ]
    same_sql = resources["apps/same_family/sql/001.sql"]
    assert same_sql.evidence_tier == EvidenceTiers.TIER2
    assert same_sql.properties["configuredFamily"] == "postgresql"
    assert same_sql.properties["configuredSettingStatus"] == "resolved"
    assert same_sql.properties["resolvedProviderFamily"] == "postgresql"
    assert same_sql.properties["resolvedProviderBasis"] == "declarative-database-setting"

    # Conflicting families across aliases fail closed with conflict gap!
    assert any(
        g.properties.get("module") == "apps/conflict_family"
        and g.properties.get("gapKind") == "conflicting-database-settings"
        for g in gaps
    )
    conflict_sql = resources["apps/conflict_family/sql/001.sql"]
    assert conflict_sql.evidence_tier == EvidenceTiers.TIER4
    assert conflict_sql.properties["configuredSettingStatus"] == "conflicting"
    assert conflict_sql.properties["resolvedProviderFamily"] == "unknown"
    assert conflict_sql.properties["resolvedProviderBasis"] == "conflicting-inference"

    # Partial dynamic alias blocks clean module resolution!
    assert any(
        g.properties.get("module") == "apps/partial_dyn"
        and g.properties.get("gapKind") == "dynamic-database-setting"
        and g.properties.get("configurationKey") == "django.databases.analytics.engine"
        for g in gaps
    )
    partial_sql = resources["apps/partial_dyn/sql/001.sql"]
    assert partial_sql.evidence_tier == EvidenceTiers.TIER4
    assert partial_sql.properties["configuredSettingStatus"] == "ambiguous"
    assert partial_sql.properties["resolvedProviderFamily"] == "unknown"
    assert partial_sql.properties["resolvedProviderBasis"] == "conflicting-inference"


def test_fx14b_dynamic_expressions_mutated_dicts_branches_and_unsupported_tokens_fail_closed(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-negatives",
        {
            "apps/env_sub/pyproject.toml": '[project]\nname = "env-sub"\nversion = "0.1.0"\n',
            "apps/env_sub/settings.py": 'import os\nDATABASES = {"default": {"ENGINE": os.environ["DB_ENGINE"]}}\n',
            "apps/env_call/pyproject.toml": '[project]\nname = "env-call"\nversion = "0.1.0"\n',
            "apps/env_call/settings.py": 'DATABASES = {"default": dj_database_url.parse("postgres://u:p@h/db")}\n',
            "apps/fstring/pyproject.toml": '[project]\nname = "fstring"\nversion = "0.1.0"\n',
            "apps/fstring/settings.py": 'B = "postgresql"\nDATABASES = {"default": {"ENGINE": f"django.db.backends.{B}"}}\n',
            "apps/var_ref/pyproject.toml": '[project]\nname = "var-ref"\nversion = "0.1.0"\n',
            "apps/var_ref/settings.py": 'ENG = "django.db.backends.postgresql"\nDATABASES = {"default": {"ENGINE": ENG}}\n',
            "apps/unpack_alias/pyproject.toml": '[project]\nname = "unpack-alias"\nversion = "0.1.0"\n',
            "apps/unpack_alias/settings.py": 'DATABASES = {"default": {**BASE, "ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/unpack_root/pyproject.toml": '[project]\nname = "unpack-root"\nversion = "0.1.0"\n',
            "apps/unpack_root/settings.py": 'DATABASES = {**OTHER, "default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/mutated_update/pyproject.toml": '[project]\nname = "mutated-update"\nversion = "0.1.0"\n',
            "apps/mutated_update/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                'DATABASES["default"].update({"ENGINE": "django.db.backends.mysql"})\n'
            ),
            "apps/mutated_subscript/pyproject.toml": '[project]\nname = "mutated-subscript"\nversion = "0.1.0"\n',
            "apps/mutated_subscript/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                'DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
            ),
            "apps/conditional/pyproject.toml": '[project]\nname = "conditional"\nversion = "0.1.0"\n',
            "apps/conditional/settings.py": (
                'if DEBUG:\n'
                '    DATABASES = {"default": {"ENGINE": "django.db.backends.sqlite3"}}\n'
                'else:\n'
                '    DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
            ),
            "apps/star_override/pyproject.toml": '[project]\nname = "star-override"\nversion = "0.1.0"\n',
            "apps/star_override/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                'from .local_settings import *\n'
            ),
            "apps/bad_token/pyproject.toml": '[project]\nname = "bad-token"\nversion = "0.1.0"\n',
            "apps/bad_token/settings.py": 'DATABASES = {"default": {"ENGINE": "unsupported_custom_backend_999"}}\n',
            "apps/missing_engine/pyproject.toml": '[project]\nname = "missing-engine"\nversion = "0.1.0"\n',
            "apps/missing_engine/settings.py": 'DATABASES = {"default": {"NAME": "only_name"}}\n',
            "apps/dup_engine/pyproject.toml": '[project]\nname = "dup-engine"\nversion = "0.1.0"\n',
            "apps/dup_engine/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql", "ENGINE": "django.db.backends.mysql"}}\n'
            ),
            "apps/syntax_err/pyproject.toml": '[project]\nname = "syntax-err"\nversion = "0.1.0"\n',
            "apps/syntax_err/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql",\n',
        },
    )

    out = tmp_path / "out"
    _, facts = scan(make_options(str(repo), str(out)))

    assert _db_settings(facts) == []

    gaps_by_module: dict[str, set[str]] = {}
    for g in _db_gaps(facts):
        gaps_by_module.setdefault(g.properties["module"], set()).add(g.properties["gapKind"])

    for mod in (
        "apps/env_sub",
        "apps/env_call",
        "apps/fstring",
        "apps/var_ref",
        "apps/unpack_alias",
        "apps/unpack_root",
        "apps/mutated_update",
        "apps/mutated_subscript",
        "apps/conditional",
        "apps/star_override",
    ):
        assert "dynamic-database-setting" in gaps_by_module.get(mod, set()), f"expected dynamic gap for {mod}"

    assert "unsupported-database-provider-token" in gaps_by_module.get("apps/bad_token", set())
    assert "missing-database-provider" in gaps_by_module.get("apps/missing_engine", set())
    assert "duplicate-database-setting" in gaps_by_module.get("apps/dup_engine", set())
    assert "django-settings-parse-error" in gaps_by_module.get("apps/syntax_err", set())

    # Rejected token MUST NEVER be echoed anywhere!
    all_text = (
        (out / "facts.ndjson").read_text(encoding="utf-8")
        + (out / "report.md").read_text(encoding="utf-8")
        + (out / "logs/analyzer.log").read_text(encoding="utf-8")
    )
    assert "unsupported_custom_backend_999" not in all_text


def test_fx14b_setting_vs_dependency_conflicts_and_scoped_dependency_fallback(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-dep-reconcile",
        {
            # 1. Django postgresql vs runtime mysqlclient -> conflict
            "apps/setting_vs_dep/pyproject.toml": '[project]\nname = "setting-vs-dep"\nversion = "0.1.0"\ndependencies = ["mysqlclient>=2.2"]\n',
            "apps/setting_vs_dep/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/setting_vs_dep/sql/001.sql": "CREATE TABLE a (id INT);\n",
            "apps/setting_vs_dep/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "migrationSetId": "s1"}
            ),
            # 2. Conflicting runtime drivers (psycopg + mysqlclient) -> conflict
            "apps/dual_dep/requirements.txt": "psycopg==3.2.0\nmysqlclient==2.2.4\n",
            "apps/dual_dep/sql/001.sql": "CREATE TABLE b (id INT);\n",
            "apps/dual_dep/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../requirements.txt", "migrationSetId": "s2"}
            ),
            # 3. Scoped dependency hint fallback with dev/test isolated & multi-engine ORMs ignored
            "apps/dep_only/requirements.txt": "sqlalchemy==2.0.30\ndjango==5.1.0\npyodbc==5.1.0\npsycopg==3.2.0\n",
            "apps/dep_only/requirements-dev.txt": "aiosqlite==0.20.0\nmysqlclient==2.2.4\n",
            "apps/dep_only/sql/001.sql": "CREATE TABLE c (id INT);\n",
            "apps/dep_only/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../requirements.txt", "migrationSetId": "s3"}
            ),
            # 4. Multi-engine ORMs / generic pyodbc only -> remains unknown
            "apps/orm_only/requirements.txt": "sqlalchemy==2.0.30\ndjango==5.1.0\npyodbc==5.1.0\nalembic==1.13.0\n",
            "apps/orm_only/sql/001.sql": "CREATE TABLE d (id INT);\n",
            "apps/orm_only/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../requirements.txt", "migrationSetId": "s4"}
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps = _db_gaps(facts)

    assert any(
        g.properties.get("module") == "apps/setting_vs_dep"
        and g.properties.get("gapKind") == "database-setting-dependency-conflict"
        and g.properties.get("configuredFamily") == "postgresql"
        and g.properties.get("dependencyHintFamily") == "mysql"
        for g in gaps
    )
    r1 = resources["apps/setting_vs_dep/sql/001.sql"]
    assert r1.evidence_tier == EvidenceTiers.TIER4
    assert r1.properties["resolvedProviderFamily"] == "unknown"
    assert r1.properties["resolvedProviderBasis"] == "conflicting-inference"

    assert any(
        g.properties.get("module") == "apps/dual_dep"
        and g.properties.get("gapKind") == "conflicting-database-dependencies"
        for g in gaps
    )
    r2 = resources["apps/dual_dep/sql/001.sql"]
    assert r2.evidence_tier == EvidenceTiers.TIER4
    assert r2.properties["dependencyHintStatus"] == "conflicting-families"
    assert r2.properties["resolvedProviderFamily"] == "unknown"
    assert r2.properties["resolvedProviderBasis"] == "conflicting-inference"

    r3 = resources["apps/dep_only/sql/001.sql"]
    assert r3.evidence_tier == EvidenceTiers.TIER2
    assert r3.properties["resolvedProviderFamily"] == "postgresql"
    assert r3.properties["resolvedProviderBasis"] == "scoped-dependency-hint"
    assert r3.properties["dependencyHintFamily"] == "postgresql"
    assert r3.properties["dependencyHintPackages"] == "psycopg"

    r4 = resources["apps/orm_only/sql/001.sql"]
    assert r4.evidence_tier == EvidenceTiers.TIER4
    assert r4.properties["dependencyHintFamily"] == "unknown"
    assert r4.properties["dependencyHintStatus"] == "none"
    assert r4.properties["resolvedProviderFamily"] == "unknown"
    assert r4.properties["resolvedProviderBasis"] == "unknown"


def test_fx14b_explicit_ownership_invalid_fail_closed_disagreement_and_isolation(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-ownership-edge-cases",
        {
            # 1. Invalid sidecar engineFamily alongside valid manifest claim -> invalid explicit fails closed!
            "apps/invalid_sidecar/pyproject.toml": '[project]\nname = "invalid-sidecar"\nversion = "0.1.0"\ndependencies = ["psycopg>=3.2"]\n',
            "apps/invalid_sidecar/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/invalid_sidecar/sql/001.sql": "CREATE TABLE a (id INT);\n",
            "apps/invalid_sidecar/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "ownerProject": "../pyproject.toml",
                    "migrationSetId": "bad-set",
                    "engineFamily": "bogus",
                }
            ),
            "apps/invalid_sidecar/tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "mappings": [{"ownerProject": "pyproject.toml", "sqlPaths": ["sql/001.sql"]}],
                }
            ),
            # 2. Duplicate JSON key in sidecar -> fails closed!
            "apps/dup_json/pyproject.toml": '[project]\nname = "dup-json"\nversion = "0.1.0"\n',
            "apps/dup_json/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/dup_json/sql/001.sql": "CREATE TABLE b (id INT);\n",
            "apps/dup_json/sql/001.sql.tracemap-sql-ownership.json": (
                '{"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", '
                '"engineFamily": "postgresql", "engineFamily": "mysql"}'
            ),
            # 3. Wholly invalid root-schema manifest fails closed across its directory scope
            "apps/corrupt_root/pyproject.toml": '[project]\nname = "corrupt-root"\nversion = "0.1.0"\n',
            "apps/corrupt_root/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/corrupt_root/sql/001.sql": "CREATE TABLE c (id INT);\n",
            "apps/corrupt_root/tracemap-sql-ownership.json": json.dumps({"schemaVersion": "sql-ownership/v999", "mappings": []}),
            # 4. Per-entry error isolation in manifest: bad entry + null + selectorless do not break valid sibling
            "apps/entry_isolation/pyproject.toml": '[project]\nname = "entry-isolation"\nversion = "0.1.0"\ndependencies = ["psycopg>=3.2"]\n',
            "apps/entry_isolation/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/entry_isolation/sql/good.sql": "CREATE TABLE good_t (id INT);\n",
            "apps/entry_isolation/sql/bad.sql": "CREATE TABLE bad_t (id INT);\n",
            "apps/entry_isolation/tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "mappings": [
                        None,
                        {"ownerProject": "pyproject.toml"},
                        {"ownerProject": "pyproject.toml", "sqlPaths": ["sql/bad.sql"], "engineFamily": "not-an-engine"},
                        {"ownerProject": "pyproject.toml", "sqlPaths": ["sql/good.sql"], "migrationSetId": "good-set"},
                    ],
                }
            ),
            # 5. Conflicting Django aliases (postgresql + mysql) + explicit postgresql intent -> disagreement flagged!
            "apps/conflict_ds_intent/pyproject.toml": '[project]\nname = "conflict-ds"\nversion = "0.1.0"\n',
            "apps/conflict_ds_intent/settings.py": (
                "DATABASES = {\n"
                '    "default": {"ENGINE": "django.db.backends.postgresql"},\n'
                '    "legacy": {"ENGINE": "django.db.backends.mysql"},\n'
                "}\n"
            ),
            "apps/conflict_ds_intent/sql/001.sql": "CREATE TABLE d (id INT);\n",
            "apps/conflict_ds_intent/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "ownerProject": "../pyproject.toml",
                    "migrationSetId": "cds-set",
                    "engineFamily": "postgresql",
                }
            ),
            # 6. Conflicting runtime drivers (psycopg + mysqlclient) + explicit postgresql intent -> disagreement flagged!
            "apps/conflict_dep_intent/pyproject.toml": '[project]\nname = "conflict-dep"\nversion = "0.1.0"\ndependencies = ["psycopg>=3.2", "mysqlclient>=2.2"]\n',
            "apps/conflict_dep_intent/sql/001.sql": "CREATE TABLE e (id INT);\n",
            "apps/conflict_dep_intent/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "ownerProject": "../pyproject.toml",
                    "migrationSetId": "cdep-set",
                    "engineFamily": "postgresql",
                }
            ),
            # 7. Negative control: same-family multi-alias + psycopg + explicit postgresql intent -> NO disagreement!
            "apps/agree_intent/pyproject.toml": '[project]\nname = "agree-intent"\nversion = "0.1.0"\ndependencies = ["psycopg>=3.2"]\n',
            "apps/agree_intent/settings.py": (
                "DATABASES = {\n"
                '    "default": {"ENGINE": "django.db.backends.postgresql"},\n'
                '    "geo": {"ENGINE": "django.contrib.gis.db.backends.postgis"},\n'
                "}\n"
            ),
            "apps/agree_intent/sql/001.sql": "CREATE TABLE f (id INT);\n",
            "apps/agree_intent/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "ownerProject": "../pyproject.toml",
                    "migrationSetId": "agree-set",
                    "engineFamily": "postgresql",
                }
            ),
            # 8. Competing owners for shared SQL
            "shared/competing.sql": "CREATE TABLE g (id INT);\n",
            "tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "mappings": [
                        {"ownerProject": "apps/entry_isolation/pyproject.toml", "sqlPaths": ["shared/competing.sql"]},
                        {"ownerProject": "apps/agree_intent/pyproject.toml", "sqlPaths": ["shared/competing.sql"]},
                    ],
                }
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps = _db_gaps(facts)

    for invalid_path in (
        "apps/invalid_sidecar/sql/001.sql",
        "apps/dup_json/sql/001.sql",
        "apps/corrupt_root/sql/001.sql",
        "apps/entry_isolation/sql/bad.sql",
    ):
        res = resources[invalid_path]
        assert res.evidence_tier == EvidenceTiers.TIER4, f"expected Tier4 for {invalid_path}"
        assert res.properties["resolvedProviderFamily"] == "unknown"
        assert res.properties["resolvedProviderBasis"] == "invalid-explicit-intent"

    # Valid sibling in entry_isolation stays attributed!
    good_res = resources["apps/entry_isolation/sql/good.sql"]
    assert good_res.evidence_tier == EvidenceTiers.TIER2
    assert good_res.properties["ownershipStatus"] == "owned"
    assert good_res.properties["resolvedProviderFamily"] == "postgresql"

    # Observed conflicting Django aliases trigger lowerLayerDisagreement
    cds = resources["apps/conflict_ds_intent/sql/001.sql"]
    assert cds.evidence_tier == EvidenceTiers.TIER2
    assert cds.properties["resolvedProviderFamily"] == "postgresql"
    assert cds.properties["resolvedProviderBasis"] == "explicit-sql-ownership-intent"
    assert cds.properties["lowerLayerDisagreement"] == "true"
    assert any(
        g.evidence.file_path == "apps/conflict_ds_intent/sql/001.sql"
        and g.properties.get("gapKind") == "sql-attribution-intent-lower-layer-disagreement"
        and g.properties.get("observedConfiguredFamilies") == "mysql,postgresql"
        for g in gaps
    )

    # Observed conflicting runtime drivers trigger lowerLayerDisagreement
    cdep = resources["apps/conflict_dep_intent/sql/001.sql"]
    assert cdep.evidence_tier == EvidenceTiers.TIER2
    assert cdep.properties["resolvedProviderFamily"] == "postgresql"
    assert cdep.properties["lowerLayerDisagreement"] == "true"
    assert any(
        g.evidence.file_path == "apps/conflict_dep_intent/sql/001.sql"
        and g.properties.get("gapKind") == "sql-attribution-intent-lower-layer-disagreement"
        and g.properties.get("observedDependencyFamilies") == "mysql,postgresql"
        for g in gaps
    )

    # Negative control: matching lower layers must NOT flag disagreement
    agree = resources["apps/agree_intent/sql/001.sql"]
    assert agree.evidence_tier == EvidenceTiers.TIER2
    assert agree.properties["resolvedProviderFamily"] == "postgresql"
    assert agree.properties["lowerLayerDisagreement"] == "false"
    assert not any(
        g.evidence.file_path == "apps/agree_intent/sql/001.sql"
        and g.properties.get("gapKind") == "sql-attribution-intent-lower-layer-disagreement"
        for g in gaps
    )

    # Competing owners fail closed
    comp = resources["shared/competing.sql"]
    assert comp.evidence_tier == EvidenceTiers.TIER4
    assert comp.properties["ownershipStatus"] == "competing"
    assert comp.properties["resolvedProviderFamily"] == "unknown"
    assert any(
        g.evidence.file_path == "shared/competing.sql" and g.properties.get("gapKind") == "competing-sql-ownership"
        for g in gaps
    )


def test_fx14b_strict_sentinel_secret_absence_across_all_artifacts(tmp_path: Path) -> None:
    pass_sentinel = "TOP_SECRET_DJANGO_PASS_1031"
    user_sentinel = "secret_db_admin_1031"
    host_sentinel = "secret-django-host.internal"
    conn_url_sentinel = f"postgres://{user_sentinel}:{pass_sentinel}@{host_sentinel}:5432/prod_orders"
    engine_leak_sentinel = "postgres://leak:ENGINE_LEAK_SECRET_1031@leak-host.internal:5432/db"
    dj_url_sentinel = "postgres://dj:DJ_URL_SECRET_1031@dj-host.internal:5432/prod"
    env_sentinel = "ENV_FILE_SECRET_1031"
    sql_comment_sentinel = "SQL_COMMENT_SECRET_1031"

    repo = _init_repo(
        tmp_path,
        "fx14b-secrets",
        {
            "pyproject.toml": '[project]\nname = "secret-django"\nversion = "1.0.0"\ndependencies = ["psycopg>=3.2"]\n',
            "settings.py": (
                f'DATABASE_URL = "{conn_url_sentinel}"\n'
                "DATABASES = {\n"
                '    "default": {\n'
                '        "ENGINE": "django.db.backends.postgresql",\n'
                '        "NAME": "prod_orders",\n'
                f'        "USER": "{user_sentinel}",\n'
                f'        "PASSWORD": "{pass_sentinel}",\n'
                f'        "HOST": "{host_sentinel}",\n'
                '        "PORT": "5432",\n'
                f'        "OPTIONS": {{"passfile": "/secret/{pass_sentinel}"}},\n'
                "    },\n"
                '    "broken": {\n'
                f'        "ENGINE": "{engine_leak_sentinel}",\n'
                "    },\n"
                '    "dynamic_url": dj_database_url.parse(\n'
                f'        "{dj_url_sentinel}"\n'
                "    ),\n"
                "}\n"
            ),
            ".env": f'DATABASE_URL="postgres://envuser:{env_sentinel}@env-secret.internal:5432/prod"\n',
            ".env.production": f'SECRET_KEY="{env_sentinel}_PROD"\n',
            "sql/001_init.sql": (
                f"-- postgres://sqluser:{sql_comment_sentinel}@sql-secret.internal:5432/prod\n"
                "CREATE TABLE audit_events (id INT PRIMARY KEY);\n"
            ),
            "sql/001_init.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "migrationSetId": "sec-set"}
            ),
        },
    )

    out = tmp_path / "out"
    _, facts = scan(make_options(str(repo), str(out)))

    # .env files MUST NEVER be inventoried!
    inventoried_paths = {f.evidence.file_path for f in facts if f.fact_type == FactTypes.FILE_INVENTORIED}
    assert ".env" not in inventoried_paths
    assert ".env.production" not in inventoried_paths

    sentinels = [
        pass_sentinel,
        user_sentinel,
        host_sentinel,
        conn_url_sentinel,
        engine_leak_sentinel,
        dj_url_sentinel,
        env_sentinel,
        sql_comment_sentinel,
    ]
    derived_hashes = [
        sha256_hex(val, length)
        for val in sentinels
        for length in (64, 32, 20, 16)
    ]

    text_outputs = [
        (out / "facts.ndjson").read_text(encoding="utf-8"),
        (out / "report.md").read_text(encoding="utf-8"),
        (out / "scan-manifest.json").read_text(encoding="utf-8"),
        (out / "logs/analyzer.log").read_text(encoding="utf-8"),
    ]

    sqlite_bytes = (out / "index.sqlite").read_bytes()
    with sqlite3.connect(out / "index.sqlite") as con:
        sqlite_dump = "\n".join(
            json.dumps(con.execute(f"select * from {table}").fetchall())
            for table in (
                "scan_manifest",
                "facts",
                "symbols",
                "symbol_occurrences",
                "fact_symbols",
                "symbol_relationships",
                "call_edges",
                "object_creations",
                "argument_flows",
                "local_aliases",
                "field_aliases",
                "parameter_forward_edges",
            )
        )

    for content in [*text_outputs, sqlite_dump, sqlite_bytes.decode("latin1")]:
        for sentinel in sentinels:
            assert sentinel not in content, f"Secret sentinel leaked: {sentinel}"
        for digest in derived_hashes:
            assert digest not in content, f"Secret-derived hash leaked: {digest}"


def test_fx14b_secret_rotation_invariance(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-rotation",
        {
            "pyproject.toml": '[project]\nname = "rotation-app"\nversion = "1.0.0"\ndependencies = ["psycopg>=3.2"]\n',
            "settings.py": (
                'SECRET_KEY = "ALPHA_KEY_1"\n'
                'DATABASE_URL = "postgres://u1:SECRET_ALPHA_1031@host-a.internal:5432/db"\n'
                "DATABASES = {\n"
                '    "default": {\n'
                '        "ENGINE": "django.db.backends.postgresql",\n'
                '        "NAME": "orders",\n'
                '        "USER": "u1",\n'
                '        "PASSWORD": "SECRET_ALPHA_1031",\n'
                '        "HOST": "host-a.internal",\n'
                '        "PORT": "5432",\n'
                "    }\n"
                "}\n"
            ),
            ".env": 'DATABASE_URL="postgres://u1:ENV_ALPHA_1031@host-a.internal:5432/db"\n',
            "sql/001.sql": "CREATE TABLE orders (id INT PRIMARY KEY);\n",
            "sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "migrationSetId": "rot-set"}
            ),
        },
    )

    out_alpha = tmp_path / "out-alpha"
    alpha, _ = scan(make_options(str(repo), str(out_alpha)))
    alpha_facts = (out_alpha / "facts.ndjson").read_text(encoding="utf-8")
    alpha_report = (out_alpha / "report.md").read_text(encoding="utf-8")
    alpha_log = (out_alpha / "logs/analyzer.log").read_text(encoding="utf-8")

    # Mutate ONLY secrets (with DIFFERENT byte lengths and extra non-ENGINE keys!) on the same git commit.
    (repo / "settings.py").write_text(
        'SECRET_KEY = "MUCH_LONGER_ROTATED_SECRET_KEY_BETA_999999999999"\n'
        'DATABASE_URL = "postgres://rotated_user:MUCH_LONGER_ROTATED_SECRET_BETA_99999999@rotated-host.internal:6432/prod_orders_v2"\n'
        "DATABASES = {\n"
        '    "default": {\n'
        '        "ENGINE": "django.db.backends.postgresql",\n'
        '        "NAME": "prod_orders_v2",\n'
        '        "USER": "rotated_user",\n'
        '        "PASSWORD": "MUCH_LONGER_ROTATED_SECRET_BETA_99999999",\n'
        '        "HOST": "rotated-host.internal",\n'
        '        "PORT": "6432",\n'
        '        "OPTIONS": {"sslmode": "require", "connect_timeout": 15},\n'
        "    }\n"
        "}\n",
        encoding="utf-8",
    )
    (repo / ".env").write_text(
        'DATABASE_URL="postgres://rotated_user:MUCH_LONGER_ENV_BETA_99999999@rotated-env.internal:6432/prod"\n'
        'EXTRA_SECRET="ANOTHER_ROTATED_VALUE"\n',
        encoding="utf-8",
    )

    out_beta = tmp_path / "out-beta"
    beta, _ = scan(make_options(str(repo), str(out_beta)))
    beta_facts = (out_beta / "facts.ndjson").read_text(encoding="utf-8")
    beta_report = (out_beta / "report.md").read_text(encoding="utf-8")
    beta_log = (out_beta / "logs/analyzer.log").read_text(encoding="utf-8")

    assert beta.source_snapshot_digest == alpha.source_snapshot_digest
    assert beta.scan_id == alpha.scan_id
    assert beta_facts == alpha_facts
    assert beta_report == alpha_report
    assert beta_log == alpha_log

    # Changing the non-secret declarative ENGINE token MUST change sourceSnapshotDigest and scanId!
    (repo / "settings.py").write_text(
        'SECRET_KEY = "MUCH_LONGER_ROTATED_SECRET_KEY_BETA_999999999999"\n'
        'DATABASE_URL = "postgres://rotated_user:MUCH_LONGER_ROTATED_SECRET_BETA_99999999@rotated-host.internal:6432/prod_orders_v2"\n'
        "DATABASES = {\n"
        '    "default": {\n'
        '        "ENGINE": "django.db.backends.mysql",\n'
        '        "NAME": "prod_orders_v2",\n'
        '        "USER": "rotated_user",\n'
        '        "PASSWORD": "MUCH_LONGER_ROTATED_SECRET_BETA_99999999",\n'
        '        "HOST": "rotated-host.internal",\n'
        '        "PORT": "6432",\n'
        "    }\n"
        "}\n",
        encoding="utf-8",
    )

    out_changed = tmp_path / "out-changed"
    changed, _ = scan(make_options(str(repo), str(out_changed)))
    assert changed.source_snapshot_digest != alpha.source_snapshot_digest
    assert changed.scan_id != alpha.scan_id


def test_fx14b_repeated_scan_determinism_artifact_validation_and_legacy_noop(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-determinism",
        {
            "pyproject.toml": '[project]\nname = "det-app"\nversion = "1.0.0"\ndependencies = ["psycopg>=3.2"]\n',
            "settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "sql/001.sql": "CREATE TABLE items (id INT PRIMARY KEY);\n",
            "sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "migrationSetId": "det-set"}
            ),
        },
    )

    out1 = tmp_path / "out1"
    out2 = tmp_path / "out2"
    m1, f1 = scan(make_options(str(repo), str(out1)))
    m2, _ = scan(make_options(str(repo), str(out2)))

    assert len(_db_settings(f1)) == 1
    assert len(_sql_resources(f1)) == 1
    assert m1.scan_id == m2.scan_id
    assert m1.source_snapshot_digest == m2.source_snapshot_digest
    assert (out1 / "facts.ndjson").read_text(encoding="utf-8") == (out2 / "facts.ndjson").read_text(encoding="utf-8")
    assert (out1 / "report.md").read_text(encoding="utf-8") == (out2 / "report.md").read_text(encoding="utf-8")
    assert (out1 / "logs/analyzer.log").read_text(encoding="utf-8") == (out2 / "logs/analyzer.log").read_text(encoding="utf-8")
    assert "## Declarative Database Settings" in (out1 / "report.md").read_text(encoding="utf-8")
    assert "## Standalone SQL Resources" in (out1 / "report.md").read_text(encoding="utf-8")

    validator = _load_artifact_validator()
    assert validator.validate_output(out1) == []
    assert validator.validate_output(out2) == []

    # Legacy compatibility: repo with no Django settings, no SQL files, no ownership manifests emits zero DB facts.
    out_client = tmp_path / "client-sample"
    _, client_facts = scan(make_options(str(ROOT / "samples/python-client-sample"), str(out_client)))
    assert _db_settings(client_facts) == []
    assert _sql_resources(client_facts) == []
    assert _db_gaps(client_facts) == []
    assert validator.validate_output(out_client) == []


def test_fx14b_poetry_lockfile_isolation_sql_directories_split_settings_and_size_limit(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "fx14b-advanced-edges",
        {
            # 1. Poetry optional/dev/test isolation + poetry.lock non-bleed + sqlDirectories recursive vs non-recursive
            "apps/poetry_app/pyproject.toml": (
                '[tool.poetry]\n'
                'name = "poetry-app"\n'
                'version = "1.0.0"\n'
                '[tool.poetry.dependencies]\n'
                'python = "^3.11"\n'
                'psycopg = "^3.2"\n'
                'mysqlclient = { version = "^2.2", optional = true }\n'
                '[tool.poetry.group.dev.dependencies]\n'
                'aiosqlite = "^0.20"\n'
                '[tool.poetry.group.test.dependencies]\n'
                'pymysql = "^1.1"\n'
            ),
            "apps/poetry_app/poetry.lock": (
                '[[package]]\n'
                'name = "oracledb"\n'
                'version = "2.4.0"\n'
                '[metadata]\n'
                'lock-version = "2.0"\n'
            ),
            "apps/poetry_app/migrations/001.sql": "CREATE TABLE t1 (id INT);\n",
            "apps/poetry_app/migrations/nested/002.sql": "CREATE TABLE t2 (id INT);\n",
            "apps/poetry_app/tracemap-sql-ownership.json": json.dumps(
                {
                    "schemaVersion": "sql-ownership/v1",
                    "mappings": [
                        {
                            "ownerProject": "pyproject.toml",
                            "sqlDirectories": ["migrations"],
                            "recursive": False,
                        }
                    ],
                }
            ),
            # 2. Split Django settings where prod.py mutates DATABASES from base.py -> module fails closed as ambiguous!
            "apps/split_django/pyproject.toml": '[project]\nname = "split-django"\nversion = "1.0.0"\n',
            "apps/split_django/settings/base.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/split_django/settings/prod.py": (
                'from .base import *\n'
                'DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
            ),
            "apps/split_django/sql/001.sql": "CREATE TABLE t3 (id INT);\n",
            "apps/split_django/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 3. Explicit JSON null for optional fields rejected as invalid ownership mapping!
            "apps/null_intent/pyproject.toml": '[project]\nname = "null-intent"\nversion = "1.0.0"\ndependencies = ["psycopg>=3.2"]\n',
            "apps/null_intent/sql/001.sql": "CREATE TABLE t4 (id INT);\n",
            "apps/null_intent/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml", "engineFamily": None}
            ),
            # 4. Excluded nested manifest boundary must not bleed into root!
            "pyproject.toml": '[project]\nname = "root-app"\nversion = "1.0.0"\n',
            "settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/excluded_sub/pyproject.toml": '[project]\nname = "excluded-sub"\nversion = "1.0.0"\n',
            "apps/excluded_sub/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.mysql"}}\n',
        },
    )

    out = tmp_path / "out"
    _, facts = scan(
        make_options(
            str(repo),
            str(out),
            exclude=["apps/excluded_sub/pyproject.toml"],
        )
    )
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}

    # Poetry app: lockfile oracledb and optional/dev/test drivers do NOT bleed; only psycopg resolves!
    top_sql = resources["apps/poetry_app/migrations/001.sql"]
    assert top_sql.evidence_tier == EvidenceTiers.TIER2
    assert top_sql.properties["ownershipStatus"] == "owned"
    assert top_sql.properties["resolvedProviderFamily"] == "postgresql"
    assert top_sql.properties["resolvedProviderBasis"] == "scoped-dependency-hint"
    assert top_sql.properties["dependencyHintPackages"] == "psycopg"

    # recursive=False excludes nested SQL!
    nested_sql = resources["apps/poetry_app/migrations/nested/002.sql"]
    assert nested_sql.evidence_tier == EvidenceTiers.TIER4
    assert nested_sql.properties["ownershipStatus"] == "unowned"
    assert nested_sql.properties["resolvedProviderFamily"] == "unknown"

    # Split Django settings with mutation in prod.py fails closed!
    split_sql = resources["apps/split_django/sql/001.sql"]
    assert split_sql.evidence_tier == EvidenceTiers.TIER4
    assert split_sql.properties["configuredSettingStatus"] == "ambiguous"
    assert split_sql.properties["resolvedProviderFamily"] == "unknown"
    assert split_sql.properties["resolvedProviderBasis"] == "conflicting-inference"

    # Explicit JSON null rejected!
    null_sql = resources["apps/null_intent/sql/001.sql"]
    assert null_sql.evidence_tier == EvidenceTiers.TIER4
    assert null_sql.properties["resolvedProviderFamily"] == "unknown"
    assert null_sql.properties["resolvedProviderBasis"] == "invalid-explicit-intent"

    # Excluded sub-project settings.py does NOT climb to root pyproject.toml!
    excluded_setting = next(s for s in _db_settings(facts) if s.evidence.file_path == "apps/excluded_sub/settings.py")
    assert excluded_setting.properties["module"] == "apps/excluded_sub"
    assert excluded_setting.properties["modulePath"] == ""
    assert excluded_setting.properties["scope"] == "repository"
    assert not any(
        g.properties.get("module") == "." and g.properties.get("gapKind") == "conflicting-database-settings"
        for g in _db_gaps(facts)
    )

    # Oversized Django settings file redacts sizeBytes and emits declarative-db-setting-size-limit!
    big_repo = _init_repo(
        tmp_path,
        "fx14b-oversized",
        {
            "pyproject.toml": '[project]\nname = "big-app"\nversion = "1.0.0"\n',
            "settings.py": 'PASSWORD = "' + ("SECRET_BYTE_" * 100) + '"\nDATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
        },
    )
    out_big = tmp_path / "out-big"
    _, big_facts = scan(make_options(str(big_repo), str(out_big), max_file_byte_size=256))
    inv_settings = next(
        f for f in big_facts if f.fact_type == FactTypes.FILE_INVENTORIED and f.evidence.file_path == "settings.py"
    )
    assert inv_settings.properties["kind"] == "DjangoSettings"
    assert inv_settings.properties["skipped"] == "true"
    assert inv_settings.properties.get("sizeBytesRedacted") == "true"
    assert "sizeBytes" not in inv_settings.properties
    assert any(g.properties.get("gapKind") == "declarative-db-setting-size-limit" for g in _db_gaps(big_facts))
    assert "SECRET_BYTE_" not in (out_big / "facts.ndjson").read_text(encoding="utf-8")


def test_fx14b_function_local_and_class_databases_names_do_not_drop_python_ast_facts(tmp_path: Path) -> None:
    """PR #1063 regression: local/class DATABASES names must not classify application code as DjangoSettings."""
    repo = _init_repo(
        tmp_path,
        "fx14b-local-databases-name",
        {
            "pyproject.toml": '[project]\nname = "fastapi-app"\nversion = "1.0.0"\ndependencies = ["fastapi>=0.115"]\n',
            "app/routes.py": (
                "from fastapi import FastAPI\n"
                "app = FastAPI()\n\n"
                "class LocalSchema:\n"
                '    DATABASES = ["alpha", "beta"]\n\n'
                '@app.get("/api/databases")\n'
                "def list_databases():\n"
                '    DATABASES = ["orders", "billing"]\n'
                "    filtered = [DATABASES for DATABASES in DATABASES]\n"
                "    return filtered\n"
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))

    inv = next(f for f in facts if f.fact_type == FactTypes.FILE_INVENTORIED and f.evidence.file_path == "app/routes.py")
    assert inv.properties["kind"] == "PythonSource"
    assert any(f.fact_type == FactTypes.HTTP_ROUTE_BINDING and f.properties.get("normalizedPathKey") == "/api/databases" for f in facts)
    assert any(f.fact_type == FactTypes.METHOD_DECLARED and f.contract_element == "list_databases" for f in facts)
    assert any(f.fact_type == FactTypes.TYPE_DECLARED and f.contract_element == "LocalSchema" for f in facts)
    assert _db_settings(facts) == []
    assert _db_gaps(facts) == []


def test_fx14b_explicit_import_and_module_rebind_overrides_fail_closed(tmp_path: Path) -> None:
    """PR #1063 regression: trailing import/alias/def/except/unpacking/global rebindings of DATABASES fail closed."""
    repo = _init_repo(
        tmp_path,
        "fx14b-rebind-overrides",
        {
            # 1. Explicit `from ... import DATABASES` override
            "apps/imp_from/pyproject.toml": '[project]\nname = "imp-from"\nversion = "1.0.0"\n',
            "apps/imp_from/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "from deployment_settings import DATABASES\n"
            ),
            "apps/imp_from/sql/001.sql": "CREATE TABLE t1 (id INT);\n",
            "apps/imp_from/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 2. Aliased `from ... import PROD_DB as DATABASES` inside conditional branch
            "apps/imp_alias/pyproject.toml": '[project]\nname = "imp-alias"\nversion = "1.0.0"\n',
            "apps/imp_alias/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "if PROD:\n"
                "    from deployment_settings import PROD_DB as DATABASES\n"
            ),
            "apps/imp_alias/sql/001.sql": "CREATE TABLE t2 (id INT);\n",
            "apps/imp_alias/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 3. `import prod_dbs as DATABASES`
            "apps/imp_mod/pyproject.toml": '[project]\nname = "imp-mod"\nversion = "1.0.0"\n',
            "apps/imp_mod/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "import prod_dbs as DATABASES\n"
            ),
            # 4. Trailing `def DATABASES` rebinding
            "apps/def_rebind/pyproject.toml": '[project]\nname = "def-rebind"\nversion = "1.0.0"\n',
            "apps/def_rebind/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def DATABASES():\n"
                "    return {}\n"
            ),
            # 5. Trailing `except Exception as DATABASES` rebinding
            "apps/except_rebind/pyproject.toml": '[project]\nname = "except-rebind"\nversion = "1.0.0"\n',
            "apps/except_rebind/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "try:\n"
                "    load()\n"
                "except Exception as DATABASES:\n"
                "    pass\n"
            ),
            # 6. Module-level tuple unpacking assignment to DATABASES
            "apps/tuple_unpack/pyproject.toml": '[project]\nname = "tuple-unpack"\nversion = "1.0.0"\n',
            "apps/tuple_unpack/settings.py": "DATABASES, OTHER = load_pair()\n",
            # 7. Nested function mutating module-level DATABASES without local shadowing
            "apps/nested_mutate/pyproject.toml": '[project]\nname = "nested-mutate"\nversion = "1.0.0"\n',
            "apps/nested_mutate/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def override_engine():\n"
                '    DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
            ),
            # 8. Positive control: module-level literal DATABASES alongside unrelated helper with local DATABASES variable
            "apps/safe_local_helper/pyproject.toml": '[project]\nname = "safe-local"\nversion = "1.0.0"\n',
            "apps/safe_local_helper/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def format_names():\n"
                '    DATABASES = ["a", "b"]\n'
                "    return DATABASES\n"
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps_by_module: dict[str, set[str]] = {}
    for g in _db_gaps(facts):
        gaps_by_module.setdefault(g.properties["module"], set()).add(g.properties["gapKind"])

    # Only safe_local_helper may emit a DatabaseSettingDeclared fact!
    settings = _db_settings(facts)
    assert [s.properties["module"] for s in settings] == ["apps/safe_local_helper"]
    assert settings[0].properties["providerFamily"] == "postgresql"

    for mod in (
        "apps/imp_from",
        "apps/imp_alias",
        "apps/imp_mod",
        "apps/def_rebind",
        "apps/except_rebind",
        "apps/tuple_unpack",
        "apps/nested_mutate",
    ):
        assert "dynamic-database-setting" in gaps_by_module.get(mod, set()), f"expected dynamic gap for {mod}"

    for sql_path in ("apps/imp_from/sql/001.sql", "apps/imp_alias/sql/001.sql"):
        res = resources[sql_path]
        assert res.evidence_tier == EvidenceTiers.TIER4
        assert res.properties["resolvedProviderFamily"] == "unknown"
        assert res.properties["resolvedProviderBasis"] == "conflicting-inference"


def test_fx14b_split_settings_import_only_comprehension_lambda_and_setup_py_ownership(tmp_path: Path) -> None:
    """PR #1063 pass-2 regressions: import-only split-settings override, comprehension/lambda global access, and setup.py manifests."""
    repo = _init_repo(
        tmp_path,
        "fx14b-pass2-regressions",
        {
            # 1. Import-only split-settings override: settings/base.py literal + settings/prod.py import override
            "apps/split_import/pyproject.toml": '[project]\nname = "split-import"\nversion = "1.0.0"\n',
            "apps/split_import/settings/base.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/split_import/settings/prod.py": (
                "from .base import *\n"
                "from deployment_settings import DATABASES\n"
            ),
            "apps/split_import/sql/001.sql": "CREATE TABLE t1 (id INT);\n",
            "apps/split_import/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 2. Comprehension iterating over DATABASES.values() mutates engine -> fails closed!
            "apps/comp_mutate/pyproject.toml": '[project]\nname = "comp-mutate"\nversion = "1.0.0"\n',
            "apps/comp_mutate/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                '[db.update({"ENGINE": "django.db.backends.mysql"}) for db in DATABASES.values()]\n'
            ),
            "apps/comp_mutate/sql/001.sql": "CREATE TABLE t2 (id INT);\n",
            "apps/comp_mutate/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 3. Lambda accessing global DATABASES (both body and default arg) -> fails closed!
            "apps/lambda_body/pyproject.toml": '[project]\nname = "lambda-body"\nversion = "1.0.0"\n',
            "apps/lambda_body/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                '(lambda: DATABASES["default"].update({"ENGINE": "django.db.backends.mysql"}))()\n'
            ),
            "apps/lambda_default/pyproject.toml": '[project]\nname = "lambda-default"\nversion = "1.0.0"\n',
            "apps/lambda_default/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                '(lambda db=DATABASES: db["default"].update({"ENGINE": "django.db.backends.mysql"}))()\n'
            ),
            # 4. Comprehension walrus binding DATABASES in enclosing scope -> fails closed!
            "apps/comp_walrus/pyproject.toml": '[project]\nname = "comp-walrus"\nversion = "1.0.0"\n',
            "apps/comp_walrus/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                '_ = [x for x in overrides if (DATABASES := x)]\n'
            ),
            # 5. Split-settings comprehension mutation in prod.py -> fails closed!
            "apps/split_comp/pyproject.toml": '[project]\nname = "split-comp"\nversion = "1.0.0"\n',
            "apps/split_comp/settings/base.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/split_comp/settings/prod.py": (
                "from .base import *\n"
                '[db.update({"ENGINE": "django.db.backends.mysql"}) for db in DATABASES.values()]\n'
            ),
            "apps/split_comp/sql/001.sql": "CREATE TABLE t3 (id INT);\n",
            "apps/split_comp/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 6. setup.py-only project (never executed) admitted as static ownership manifest!
            "apps/setup_only/setup.py": "from setuptools import setup\nsetup(name='legacy-django', version='0.1.0')\n",
            "apps/setup_only/settings.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/setup_only/sql/001.sql": "CREATE TABLE t4 (id INT);\n",
            "apps/setup_only/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../setup.py", "migrationSetId": "setup-set"}
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps = _db_gaps(facts)

    # 1. Import-only split-settings override makes module unresolved!
    assert any(
        g.evidence.file_path == "apps/split_import/settings/prod.py"
        and g.properties.get("gapKind") == "dynamic-database-setting"
        for g in gaps
    )
    r1 = resources["apps/split_import/sql/001.sql"]
    assert r1.evidence_tier == EvidenceTiers.TIER4
    assert r1.properties["configuredSettingStatus"] == "ambiguous"
    assert r1.properties["resolvedProviderFamily"] == "unknown"
    assert r1.properties["resolvedProviderBasis"] == "conflicting-inference"

    # 2, 3, 4. Comprehension & lambda mutations/escapes fail closed with zero DatabaseSettingDeclared!
    for mod in ("apps/comp_mutate", "apps/lambda_body", "apps/lambda_default", "apps/comp_walrus"):
        assert not any(s.properties["module"] == mod for s in _db_settings(facts)), f"unexpected setting for {mod}"
        assert any(
            g.properties.get("module") == mod and g.properties.get("gapKind") == "dynamic-database-setting"
            for g in gaps
        ), f"expected dynamic gap for {mod}"
    r2 = resources["apps/comp_mutate/sql/001.sql"]
    assert r2.evidence_tier == EvidenceTiers.TIER4
    assert r2.properties["resolvedProviderFamily"] == "unknown"

    # 5. Split-settings comprehension mutation fails closed!
    r3 = resources["apps/split_comp/sql/001.sql"]
    assert r3.evidence_tier == EvidenceTiers.TIER4
    assert r3.properties["configuredSettingStatus"] == "ambiguous"
    assert r3.properties["resolvedProviderFamily"] == "unknown"

    # 6. setup.py-only project works as static ownership manifest & package scope!
    setup_setting = next(s for s in _db_settings(facts) if s.properties["module"] == "apps/setup_only")
    assert setup_setting.evidence_tier == EvidenceTiers.TIER2
    assert setup_setting.properties["modulePath"] == "apps/setup_only/setup.py"
    assert setup_setting.properties["scope"] == "package"
    assert setup_setting.properties["providerFamily"] == "postgresql"

    r4 = resources["apps/setup_only/sql/001.sql"]
    assert r4.evidence_tier == EvidenceTiers.TIER2
    assert r4.project_path == "apps/setup_only/setup.py"
    assert r4.properties["ownershipStatus"] == "owned"
    assert r4.properties["module"] == "apps/setup_only"
    assert r4.properties["modulePath"] == "apps/setup_only/setup.py"
    assert r4.properties["resolvedProviderFamily"] == "postgresql"
    assert r4.properties["resolvedProviderBasis"] == "declarative-database-setting"
    assert not any(
        g.evidence.file_path == "apps/setup_only/sql/001.sql.tracemap-sql-ownership.json"
        for g in gaps
    )


def test_fx14b_wildcard_only_split_settings_and_dynamic_namespace_mutations_fail_closed(tmp_path: Path) -> None:
    """PR #1063 pass-3 regression: wildcard-only split settings and dynamic namespace mutations fail closed."""
    repo = _init_repo(
        tmp_path,
        "fx14b-pass3-wildcard-ns",
        {
            # 1. Wildcard-only split-settings override: settings/base.py literal + settings/prod.py wildcard imports
            "apps/split_wildcard/pyproject.toml": '[project]\nname = "split-wildcard"\nversion = "1.0.0"\n',
            "apps/split_wildcard/settings/base.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/split_wildcard/settings/prod.py": (
                "from .base import *\n"
                "from deployment_settings import *\n"
            ),
            "apps/split_wildcard/sql/001.sql": "CREATE TABLE t1 (id INT);\n",
            "apps/split_wildcard/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 2. Trailing globals().update(...) in settings.py
            "apps/globals_update/pyproject.toml": '[project]\nname = "globals-update"\nversion = "1.0.0"\n',
            "apps/globals_update/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "globals().update(load_prod_settings())\n"
            ),
            # 3. Trailing exec(...) in settings.py
            "apps/exec_override/pyproject.toml": '[project]\nname = "exec-override"\nversion = "1.0.0"\n',
            "apps/exec_override/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                'exec("DATABASES = {}")\n'
            ),
            # 4. Dynamic namespace write in split-settings prod.py without naming DATABASES
            "apps/split_exec/pyproject.toml": '[project]\nname = "split-exec"\nversion = "1.0.0"\n',
            "apps/split_exec/settings/base.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/split_exec/settings/prod.py": "globals().update(load_overrides())\n",
            "apps/split_exec/sql/001.sql": "CREATE TABLE t2 (id INT);\n",
            "apps/split_exec/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 5. Negative control: ordinary non-settings module with wildcard import stays PythonSource!
            "apps/normal_star/pyproject.toml": '[project]\nname = "normal-star"\nversion = "1.0.0"\n',
            "apps/normal_star/helpers.py": "from .utils import *\n\ndef run():\n    return 1\n",
            # 6. Negative control: Pydantic settings.py without DATABASES, wildcard, or dynamic ns stays PythonSource!
            "apps/pydantic_settings/pyproject.toml": '[project]\nname = "pydantic-settings"\nversion = "1.0.0"\n',
            "apps/pydantic_settings/settings.py": (
                "from pydantic import BaseModel\n\n"
                "class AppSettings(BaseModel):\n"
                "    debug: bool = False\n"
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps = _db_gaps(facts)

    # 1. Wildcard-only split-settings prod.py emits gap and makes module unresolved!
    assert any(
        g.evidence.file_path == "apps/split_wildcard/settings/prod.py"
        and g.properties.get("gapKind") == "dynamic-database-setting"
        for g in gaps
    )
    r1 = resources["apps/split_wildcard/sql/001.sql"]
    assert r1.evidence_tier == EvidenceTiers.TIER4
    assert r1.properties["configuredSettingStatus"] == "ambiguous"
    assert r1.properties["resolvedProviderFamily"] == "unknown"
    assert r1.properties["resolvedProviderBasis"] == "conflicting-inference"

    # 2, 3. Trailing globals().update / exec fail closed with zero DatabaseSettingDeclared!
    for mod in ("apps/globals_update", "apps/exec_override"):
        assert not any(s.properties["module"] == mod for s in _db_settings(facts)), f"unexpected setting for {mod}"
        assert any(
            g.properties.get("module") == mod and g.properties.get("gapKind") == "dynamic-database-setting"
            for g in gaps
        ), f"expected dynamic gap for {mod}"

    # 4. Split-settings prod.py with globals().update makes module unresolved!
    r2 = resources["apps/split_exec/sql/001.sql"]
    assert r2.evidence_tier == EvidenceTiers.TIER4
    assert r2.properties["configuredSettingStatus"] == "ambiguous"
    assert r2.properties["resolvedProviderFamily"] == "unknown"

    # 5, 6. Negative controls remain PythonSource with full AST facts and zero DB gaps!
    for path_rel in ("apps/normal_star/helpers.py", "apps/pydantic_settings/settings.py"):
        inv = next(f for f in facts if f.fact_type == FactTypes.FILE_INVENTORIED and f.evidence.file_path == path_rel)
        assert inv.properties["kind"] == "PythonSource"
    assert any(f.fact_type == FactTypes.METHOD_DECLARED and f.contract_element == "run" for f in facts)
    assert any(f.fact_type == FactTypes.TYPE_DECLARED and f.contract_element == "AppSettings" for f in facts)


def test_fx14b_class_body_execution_order_global_reads_fail_closed(tmp_path: Path) -> None:
    """PR #1063 pass-4 regression: class-body global reads before local binding, conditional bindings, or after del fail closed."""
    repo = _init_repo(
        tmp_path,
        "fx14b-pass4-class-order",
        {
            # 1. `DATABASES = DATABASES` inside class body reads global DATABASES before binding class-locally
            "apps/self_alias/pyproject.toml": '[project]\nname = "self-alias"\nversion = "1.0.0"\n',
            "apps/self_alias/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Patch:\n"
                "    DATABASES = DATABASES\n"
                '    DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
            ),
            "apps/self_alias/sql/001.sql": "CREATE TABLE t1 (id INT);\n",
            "apps/self_alias/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 2. Global read before later class-local binding
            "apps/read_before_bind/pyproject.toml": '[project]\nname = "read-before-bind"\nversion = "1.0.0"\n',
            "apps/read_before_bind/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class LateBind:\n"
                '    DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
                "    DATABASES = {}\n"
            ),
            # 3. Conditional class binding does not shadow subsequent global mutation
            "apps/cond_class_bind/pyproject.toml": '[project]\nname = "cond-class-bind"\nversion = "1.0.0"\n',
            "apps/cond_class_bind/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class CondBind:\n"
                "    if False:\n"
                "        DATABASES = {}\n"
                '    DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
            ),
            # 4. `del DATABASES` in class body exposes global DATABASES again
            "apps/del_class_bind/pyproject.toml": '[project]\nname = "del-class-bind"\nversion = "1.0.0"\n',
            "apps/del_class_bind/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class DelBind:\n"
                "    DATABASES = {}\n"
                "    del DATABASES\n"
                '    DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
            ),
            # 5. Method inside class with class-local DATABASES still accesses global DATABASES (LEGB skips class scope)
            "apps/method_legb/pyproject.toml": '[project]\nname = "method-legb"\nversion = "1.0.0"\n',
            "apps/method_legb/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Holder:\n"
                '    DATABASES = ["local_only"]\n'
                "    def mutate(self):\n"
                '        DATABASES["default"]["ENGINE"] = "django.db.backends.mysql"\n'
            ),
            # 6. Positive control: pure class-local DATABASES binding whose RHS does not read global DATABASES
            "apps/safe_class_local/pyproject.toml": '[project]\nname = "safe-class-local"\nversion = "1.0.0"\n',
            "apps/safe_class_local/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class SafeMeta:\n"
                '    DATABASES = ["alpha", "beta"]\n'
                "    COUNT = len(DATABASES)\n"
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps = _db_gaps(facts)

    # Only safe_class_local may emit a DatabaseSettingDeclared fact!
    settings = _db_settings(facts)
    assert [s.properties["module"] for s in settings] == ["apps/safe_class_local"]
    assert settings[0].properties["providerFamily"] == "postgresql"

    for mod in (
        "apps/self_alias",
        "apps/read_before_bind",
        "apps/cond_class_bind",
        "apps/del_class_bind",
        "apps/method_legb",
    ):
        assert any(
            g.properties.get("module") == mod and g.properties.get("gapKind") == "dynamic-database-setting"
            for g in gaps
        ), f"expected dynamic gap for {mod}"

    r1 = resources["apps/self_alias/sql/001.sql"]
    assert r1.evidence_tier == EvidenceTiers.TIER4
    assert r1.properties["resolvedProviderFamily"] == "unknown"
    assert r1.properties["resolvedProviderBasis"] == "conflicting-inference"


def test_fx14b_function_parameter_and_signature_annotations_fail_closed(tmp_path: Path) -> None:
    """PR #1068 regression: mutations/escapes in parameter annotations (all kinds) and signature dynamic ns fail closed."""
    repo = _init_repo(
        tmp_path,
        "fx14b-param-annotations",
        {
            # 1. Regular parameter annotation mutates DATABASES
            "apps/ann_regular/pyproject.toml": '[project]\nname = "ann-regular"\nversion = "1.0.0"\n',
            "apps/ann_regular/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def f(x: DATABASES.clear()):\n"
                "    pass\n"
            ),
            "apps/ann_regular/sql/001.sql": "CREATE TABLE t1 (id INT);\n",
            "apps/ann_regular/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 2. Positional-only parameter annotation
            "apps/ann_posonly/pyproject.toml": '[project]\nname = "ann-posonly"\nversion = "1.0.0"\n',
            "apps/ann_posonly/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def f(a: DATABASES.clear(), /):\n"
                "    pass\n"
            ),
            # 3. Keyword-only parameter annotation
            "apps/ann_kwonly/pyproject.toml": '[project]\nname = "ann-kwonly"\nversion = "1.0.0"\n',
            "apps/ann_kwonly/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def f(*, k: DATABASES.clear()):\n"
                "    pass\n"
            ),
            # 4. *args (vararg) annotation
            "apps/ann_vararg/pyproject.toml": '[project]\nname = "ann-vararg"\nversion = "1.0.0"\n',
            "apps/ann_vararg/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def f(*args: DATABASES.clear()):\n"
                "    pass\n"
            ),
            # 5. **kwargs (kwarg) annotation
            "apps/ann_kwarg/pyproject.toml": '[project]\nname = "ann-kwarg"\nversion = "1.0.0"\n',
            "apps/ann_kwarg/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def f(**kwargs: DATABASES.clear()):\n"
                "    pass\n"
            ),
            # 6. async def parameter annotation & parameter named DATABASES (annotation evaluates in enclosing scope!)
            "apps/ann_async_self_param/pyproject.toml": '[project]\nname = "ann-async-self"\nversion = "1.0.0"\n',
            "apps/ann_async_self_param/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "async def f(DATABASES: DATABASES.clear()):\n"
                "    pass\n"
            ),
            # 7. Dynamic namespace mutation inside parameter annotation (no literal DATABASES name)
            "apps/ann_exec/pyproject.toml": '[project]\nname = "ann-exec"\nversion = "1.0.0"\n',
            "apps/ann_exec/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                'def f(x: exec("DATABASES = {}")):\n'
                "    pass\n"
            ),
            # 8. Dynamic namespace mutation inside return annotation (no literal DATABASES name)
            "apps/ann_return_globals/pyproject.toml": '[project]\nname = "ann-ret-globals"\nversion = "1.0.0"\n',
            "apps/ann_return_globals/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def f() -> globals().clear():\n"
                "    pass\n"
            ),
            # 9. Split-settings override via parameter annotation in prod.py
            "apps/split_ann/pyproject.toml": '[project]\nname = "split-ann"\nversion = "1.0.0"\n',
            "apps/split_ann/settings/base.py": 'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n',
            "apps/split_ann/settings/prod.py": "def f(x: DATABASES.clear()):\n    pass\n",
            "apps/split_ann/sql/001.sql": "CREATE TABLE t2 (id INT);\n",
            "apps/split_ann/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 10. Positive control: outer function parameter shadows DATABASES for inner function's annotation
            "apps/safe_shadowed_ann/pyproject.toml": '[project]\nname = "safe-shadowed-ann"\nversion = "1.0.0"\n',
            "apps/safe_shadowed_ann/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def outer(DATABASES: dict[str, str]):\n"
                "    def inner(x: DATABASES.clear()) -> int:\n"
                "        return 1\n"
                "    return inner\n"
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}
    gaps = _db_gaps(facts)

    # Among single-file settings modules, only safe_shadowed_ann may emit DatabaseSettingDeclared!
    # (split_ann/settings/base.py emits its own declaration, while split_ann/settings/prod.py emits a gap
    # that makes the module ambiguous for SQL resource attribution.)
    settings = _db_settings(facts)
    assert [s.properties["module"] for s in settings if s.properties["module"] != "apps/split_ann"] == [
        "apps/safe_shadowed_ann"
    ]
    safe_setting = next(s for s in settings if s.properties["module"] == "apps/safe_shadowed_ann")
    assert safe_setting.properties["providerFamily"] == "postgresql"
    assert any(
        g.evidence.file_path == "apps/split_ann/settings/prod.py"
        and g.properties.get("gapKind") == "dynamic-database-setting"
        for g in gaps
    )

    for mod in (
        "apps/ann_regular",
        "apps/ann_posonly",
        "apps/ann_kwonly",
        "apps/ann_vararg",
        "apps/ann_kwarg",
        "apps/ann_async_self_param",
        "apps/ann_exec",
        "apps/ann_return_globals",
    ):
        assert any(
            g.properties.get("module") == mod and g.properties.get("gapKind") == "dynamic-database-setting"
            for g in gaps
        ), f"expected dynamic gap for {mod}"

    r1 = resources["apps/ann_regular/sql/001.sql"]
    assert r1.evidence_tier == EvidenceTiers.TIER4
    assert r1.properties["resolvedProviderFamily"] == "unknown"

    r2 = resources["apps/split_ann/sql/001.sql"]
    assert r2.evidence_tier == EvidenceTiers.TIER4
    assert r2.properties["configuredSettingStatus"] == "ambiguous"
    assert r2.properties["resolvedProviderFamily"] == "unknown"


def test_fx14b_class_body_comprehensions_lambdas_and_pep695_type_alias_fail_closed(tmp_path: Path) -> None:
    """PR #1068 Carbon P1-2: class-body comprehension/lambda mutations skip class scope (LEGB) and PEP 695 type alias rebinds DATABASES."""
    import sys

    files: dict[str, str] = {
        # 1. Class-body comprehension body mutates module-global DATABASES despite class-local DATABASES = {}
        "apps/cls_comp/pyproject.toml": '[project]\nname = "cls-comp"\nversion = "1.0.0"\n',
        "apps/cls_comp/settings.py": (
            'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
            "class ProdPatch:\n"
            "    DATABASES = {}\n"
            '    _ = [DATABASES.update({"default": {"ENGINE": "django.db.backends.mysql"}}) for _ in [1]]\n'
        ),
        # 2. Class-body lambda body mutates module-global DATABASES despite class-local DATABASES = {}
        "apps/cls_lambda/pyproject.toml": '[project]\nname = "cls-lambda"\nversion = "1.0.0"\n',
        "apps/cls_lambda/settings.py": (
            'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
            "class ProdLambda:\n"
            "    DATABASES = {}\n"
            '    HOOK = lambda: DATABASES.update({"default": {"ENGINE": "django.db.backends.mysql"}})\n'
        ),
        # 3. Near-miss control: outermost comprehension iterable evaluates in class scope -> LocalConfig.DATABASES
        "apps/cls_control/pyproject.toml": '[project]\nname = "cls-control"\nversion = "1.0.0"\n',
        "apps/cls_control/settings.py": (
            'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
            "class LocalConfig:\n"
            '    DATABASES = {"scratch": 1}\n'
            "    COPY = DATABASES.copy()\n"
            "    KEYS = [k for k in DATABASES]\n"
        ),
    }
    if sys.version_info >= (3, 12):
        files["apps/pep695_alias/pyproject.toml"] = '[project]\nname = "pep695-alias"\nversion = "1.0.0"\n'
        files["apps/pep695_alias/settings.py"] = (
            'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
            "type DATABASES = dict[str, object]\n"
        )

    repo = _init_repo(tmp_path, "fx14b-cls-legb-and-pep695", files)
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    settings = _db_settings(facts)
    gaps = _db_gaps(facts)

    assert [s.properties["module"] for s in settings] == ["apps/cls_control"]
    assert settings[0].properties["providerFamily"] == "postgresql"

    expected_dynamic = ["apps/cls_comp", "apps/cls_lambda"]
    if sys.version_info >= (3, 12):
        expected_dynamic.append("apps/pep695_alias")
    for mod in expected_dynamic:
        assert any(
            g.properties.get("module") == mod and g.properties.get("gapKind") == "dynamic-database-setting"
            for g in gaps
        ), f"expected dynamic-database-setting gap for {mod}"


def test_fx14b_django_settings_withheld_gap_coverage_and_syntax_error_comment_control(tmp_path: Path) -> None:
    """PR #1068 Opus P2-1: withheld DjangoSettings files emit an explicit coverage gap & stay in coverage denominator; comments with DATABASES in broken files stay PythonSource."""
    repo = _init_repo(
        tmp_path,
        "fx14b-coverage-and-comment-syntax",
        {
            "pyproject.toml": '[project]\nname = "mixed-app"\nversion = "1.0.0"\n',
            "app/main.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def handler():\n"
                "    return 1\n"
            ),
            "app/broken_comment.py": (
                "# TODO: check DATABASES later\n"
                "def broken(:\n"
                "    pass\n"
            ),
        },
    )

    out = tmp_path / "out"
    _, facts = scan(make_options(str(repo), str(out)))
    report = (out / "report.md").read_text(encoding="utf-8")

    inv_main = next(f for f in facts if f.fact_type == FactTypes.FILE_INVENTORIED and f.evidence.file_path == "app/main.py")
    assert inv_main.properties["kind"] == "DjangoSettings"
    assert any(
        f.fact_type == FactTypes.ANALYSIS_GAP
        and f.rule_id == RuleIds.PY_BOUNDARY
        and f.evidence.file_path == "app/main.py"
        and f.properties.get("gapKind") == "django-settings-ast-withheld"
        for f in facts
    )

    # Broken non-settings file mentioning DATABASES only in a comment stays PythonSource with parse-error gap!
    inv_broken = next(f for f in facts if f.fact_type == FactTypes.FILE_INVENTORIED and f.evidence.file_path == "app/broken_comment.py")
    assert inv_broken.properties["kind"] == "PythonSource"
    assert any(
        f.fact_type == FactTypes.ANALYSIS_GAP
        and f.rule_id == RuleIds.PY_BOUNDARY
        and f.evidence.file_path == "app/broken_comment.py"
        and f.properties.get("gapKind") == "parse-error"
        for f in facts
    )

    # Both .py files remain visible in the coverage denominator.
    assert "Parsed Python sources: 0/2 inventoried .py files" in report
    assert "1 Django settings module(s) withheld from generic AST" in report


def test_fx14b_nested_class_legb_class_global_databases_and_eager_class_globals_fail_closed(tmp_path: Path) -> None:
    """PR #1068 Codex P2s + siblings: nested class bodies skip enclosing class scope, class `global DATABASES` writes invalidate module DATABASES, and class-body globals()/sys.modules mutations fail closed."""
    repo = _init_repo(
        tmp_path,
        "fx14b-nested-class-and-global",
        {
            # 1. Nested class body skips enclosing class-local DATABASES = {} -> clears module DATABASES
            "apps/nested_cls_clear/pyproject.toml": '[project]\nname = "nested-cls-clear"\nversion = "1.0.0"\n',
            "apps/nested_cls_clear/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Outer:\n"
                "    DATABASES = {}\n"
                "    class Inner:\n"
                "        DATABASES.clear()\n"
            ),
            "apps/nested_cls_clear/sql/001.sql": "CREATE TABLE t1 (id INT);\n",
            "apps/nested_cls_clear/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 2. Class body declaring `global DATABASES` with direct assignment overwrites module DATABASES
            "apps/cls_global_assign/pyproject.toml": '[project]\nname = "cls-global-assign"\nversion = "1.0.0"\n',
            "apps/cls_global_assign/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Config:\n"
                "    global DATABASES\n"
                "    DATABASES = {}\n"
            ),
            "apps/cls_global_assign/sql/001.sql": "CREATE TABLE t2 (id INT);\n",
            "apps/cls_global_assign/sql/001.sql.tracemap-sql-ownership.json": json.dumps(
                {"schemaVersion": "sql-ownership/v1", "ownerProject": "../pyproject.toml"}
            ),
            # 3. Class body declaring `global DATABASES` with import/del/def/unpacking rebindings
            "apps/cls_global_import/pyproject.toml": '[project]\nname = "cls-global-import"\nversion = "1.0.0"\n',
            "apps/cls_global_import/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Config:\n"
                "    global DATABASES\n"
                "    from prod_db import DATABASES\n"
            ),
            "apps/cls_global_del/pyproject.toml": '[project]\nname = "cls-global-del"\nversion = "1.0.0"\n',
            "apps/cls_global_del/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Config:\n"
                "    global DATABASES\n"
                "    del DATABASES\n"
            ),
            # 4. Function declaring `global DATABASES` with import override (sibling surface)
            "apps/fn_global_import/pyproject.toml": '[project]\nname = "fn-global-import"\nversion = "1.0.0"\n',
            "apps/fn_global_import/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def override():\n"
                "    global DATABASES\n"
                "    from prod_db import DATABASES\n"
            ),
            # 5. Eager class-body globals()["DATABASES"] = ... and module-level sys.modules[__name__].DATABASES = ...
            "apps/cls_globals_write/pyproject.toml": '[project]\nname = "cls-globals-write"\nversion = "1.0.0"\n',
            "apps/cls_globals_write/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Patch:\n"
                '    globals()["DATABASES"] = {"default": {"ENGINE": "django.db.backends.sqlite3"}}\n'
            ),
            "apps/sys_modules_attr/pyproject.toml": '[project]\nname = "sys-modules-attr"\nversion = "1.0.0"\n',
            "apps/sys_modules_attr/settings.py": (
                "import sys\n"
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                'sys.modules[__name__].DATABASES = {"default": {"ENGINE": "django.db.backends.sqlite3"}}\n'
            ),
            # 6. Near-miss controls:
            #    (a) Nested class decorator/base sees enclosing Outer.DATABASES (class-local), body does not touch DATABASES
            #    (b) Outer class uses locals()["X"] = 1 (class namespace, NOT module globals)
            "apps/nested_cls_control/pyproject.toml": '[project]\nname = "nested-cls-control"\nversion = "1.0.0"\n',
            "apps/nested_cls_control/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "class Outer:\n"
                "    DATABASES = object\n"
                '    locals()["FLAG"] = True\n'
                "    class Inner(DATABASES):\n"
                "        VALUE = 1\n"
            ),
            #    (c) Nested class inside function that shadows DATABASES: Inner skips Outer, hits function-local DATABASES (still shadowed!)
            "apps/fn_shadowed_nested_cls_control/pyproject.toml": '[project]\nname = "fn-shadowed-ctrl"\nversion = "1.0.0"\n',
            "apps/fn_shadowed_nested_cls_control/settings.py": (
                'DATABASES = {"default": {"ENGINE": "django.db.backends.postgresql"}}\n'
                "def build():\n"
                "    DATABASES = {}\n"
                "    class Outer:\n"
                "        class Inner:\n"
                "            DATABASES.clear()\n"
                "    return Outer\n"
            ),
        },
    )

    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    settings = _db_settings(facts)
    gaps = _db_gaps(facts)
    resources = {r.evidence.file_path: r for r in _sql_resources(facts)}

    assert sorted(s.properties["module"] for s in settings) == [
        "apps/fn_shadowed_nested_cls_control",
        "apps/nested_cls_control",
    ]
    assert all(s.properties["providerFamily"] == "postgresql" for s in settings)

    for mod in (
        "apps/nested_cls_clear",
        "apps/cls_global_assign",
        "apps/cls_global_import",
        "apps/cls_global_del",
        "apps/fn_global_import",
        "apps/cls_globals_write",
        "apps/sys_modules_attr",
    ):
        assert any(
            g.properties.get("module") == mod and g.properties.get("gapKind") == "dynamic-database-setting"
            for g in gaps
        ), f"expected dynamic-database-setting gap for {mod}"

    for sql_path in ("apps/nested_cls_clear/sql/001.sql", "apps/cls_global_assign/sql/001.sql"):
        assert resources[sql_path].evidence_tier == EvidenceTiers.TIER4
        assert resources[sql_path].properties["resolvedProviderFamily"] == "unknown"


def test_fx14b_broken_split_settings_import_stays_secret_safe_and_digest_invariant(tmp_path: Path) -> None:
    """PR #1076 Codex P1: syntactically broken split-settings files importing DATABASES must stay DjangoSettings and keep sourceSnapshotDigest invariant when secrets rotate."""
    repo = _init_repo(
        tmp_path,
        "fx14b-broken-split-settings",
        {
            "pyproject.toml": '[project]\nname = "split-broken"\nversion = "1.0.0"\n',
            "prod.py": (
                "from .base import DATABASES\n"
                'SECRET_KEY = "ALPHA_SECRET_VALUE_0001"\n'
                "def broken(:\n"
                "    pass\n"
            ),
            "hash_in_str.py": (
                'TAG = "prefix#not_a_comment"; from .base import DATABASES\n'
                'PASSWORD = "HASH_SECRET_VALUE_0001"\n'
                "def broken(:\n"
                "    pass\n"
            ),
            "comment_only.py": (
                "# TODO: check DATABASES later\n"
                "def broken(:\n"
                "    pass\n"
            ),
        },
    )

    manifest_a, facts_a = scan(make_options(str(repo), str(tmp_path / "out-a")))
    inv_a = {
        f.evidence.file_path: f
        for f in facts_a
        if f.fact_type == FactTypes.FILE_INVENTORIED
    }
    assert inv_a["prod.py"].properties["kind"] == "DjangoSettings"
    assert inv_a["hash_in_str.py"].properties["kind"] == "DjangoSettings"
    assert inv_a["comment_only.py"].properties["kind"] == "PythonSource"

    # Rotate equal-length secrets in both broken split-settings files on the exact same commit.
    (repo / "prod.py").write_text(
        "from .base import DATABASES\n"
        'SECRET_KEY = "BRAVO_SECRET_VALUE_9999"\n'
        "def broken(:\n"
        "    pass\n",
        encoding="utf-8",
    )
    (repo / "hash_in_str.py").write_text(
        'TAG = "prefix#not_a_comment"; from .base import DATABASES\n'
        'PASSWORD = "OTHER_SECRET_VALUE_9999"\n'
        "def broken(:\n"
        "    pass\n",
        encoding="utf-8",
    )

    manifest_b, facts_b = scan(make_options(str(repo), str(tmp_path / "out-b")))
    assert manifest_a.source_snapshot_digest == manifest_b.source_snapshot_digest
    assert manifest_a.scan_id == manifest_b.scan_id
    out_b_text = (tmp_path / "out-b" / "facts.ndjson").read_text(encoding="utf-8")
    assert "BRAVO_SECRET_VALUE_9999" not in out_b_text
    assert "OTHER_SECRET_VALUE_9999" not in out_b_text
