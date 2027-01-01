"""Regression tests for Python P1 issues #1035, #1028, and #1034.

All fixtures are offline synthetic repos; no pip execution, network calls, or
database connections occur.
"""
from __future__ import annotations

import json
import sqlite3
import subprocess
from pathlib import Path

import pytest

from tracemap_py.engine import make_options, scan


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
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "fixture")
    return repo


def _pkg_facts(facts, name: str | None = None):
    rows = [f for f in facts if f.fact_type == "PackageReferenced"]
    if name is not None:
        rows = [f for f in rows if f.target_symbol == name or f.properties.get("packageName") == name]
    return rows


# ---------------------------------------------------------------------------
# #1035 — Lexical requirements parsing, BOM, continuations, extras, markers,
#         options, local paths, and direct references
# ---------------------------------------------------------------------------


def test_1035_backslash_continuation_with_hashes_does_not_fabricate_option_package(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1035-hashes",
        {
            "requirements.txt": (
                "psycopg[binary, pool]==3.2.1 \\\n"
                "    --hash=sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa \\\n"
                "    --hash=sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\n"
                "sqlalchemy \\\n"
                "    >=2.0.30 ; python_version >= \"3.11\" # inline comment\n"
            ),
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    pkgs = _pkg_facts(facts)

    assert all(f.target_symbol != "--hash" and not f.target_symbol.startswith("-") for f in pkgs)
    assert "aaaa" not in str([f.to_json() for f in facts])

    psycopg = next(f for f in pkgs if f.target_symbol == "psycopg")
    assert psycopg.evidence.start_line == 1
    assert psycopg.evidence.end_line == 3
    assert psycopg.properties["packageVersion"] == "==3.2.1"
    assert psycopg.properties["extras"] == "binary,pool"

    sa = next(f for f in pkgs if f.target_symbol == "sqlalchemy")
    assert sa.evidence.start_line == 4
    assert sa.evidence.end_line == 5
    assert sa.properties["packageVersion"] == ">=2.0.30"
    assert sa.properties["environmentMarker"] == 'python_version >= "3.11"'


def test_1035_utf8_bom_and_crlf_preserve_first_package_and_pyproject_extras(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1035-bom",
        {
            "requirements.txt": b"\xef\xbb\xbfpsycopg[binary, pool]>=3.1\r\nrequests>=2.31\r\n",
            "pyproject.toml": (
                '[project]\n'
                'name = "demo"\n'
                'version = "0.1.0"\n'
                'dependencies = ["psycopg[binary]>=3.1 ; sys_platform == \'linux\'"]\n'
            ),
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    req_psycopg = next(
        f for f in _pkg_facts(facts, "psycopg") if f.evidence.file_path == "requirements.txt"
    )
    assert req_psycopg.evidence.start_line == 1
    assert req_psycopg.properties["packageVersion"] == ">=3.1"
    assert req_psycopg.properties["extras"] == "binary,pool"

    pyp_psycopg = next(
        f for f in _pkg_facts(facts, "psycopg") if f.evidence.file_path == "pyproject.toml"
    )
    assert pyp_psycopg.properties["packageVersion"] == ">=3.1"
    assert pyp_psycopg.properties["extras"] == "binary"
    assert pyp_psycopg.properties["environmentMarker"] == "sys_platform == 'linux'"


def test_1035_local_paths_direct_refs_and_malformed_options_stay_safe(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1035-paths",
        {
            "local_pkg/setup.py": "pass\n",
            "psycopg/setup.py": "pass\n",
            "requirements.txt": (
                "./local_pkg\n"
                "psycopg/\n"
                "demo[extra] @ https://user:supersecret@example.invalid/demo-1.0.whl ; python_version >= \"3.11\"\n"
                "--bogus-option=secretvalue\n"
                "-r\n"
            ),
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    rendered = json.dumps([f.to_json() for f in facts])

    assert "supersecret" not in rendered
    assert "example.invalid" not in rendered
    assert "secretvalue" not in rendered
    # Never infer registry package `psycopg` from local directory `psycopg/`.
    assert not any(
        f.target_symbol == "psycopg" and f.evidence_tier == "Tier2Structural"
        for f in _pkg_facts(facts)
    )
    boundaries = [f for f in _pkg_facts(facts) if f.target_symbol == "dependency-boundary"]
    assert len(boundaries) >= 2
    assert all(f.evidence_tier == "Tier3SyntaxOrTextual" for f in boundaries)

    direct_demo = next(f for f in _pkg_facts(facts) if f.properties.get("packageName") == "demo")
    assert direct_demo.evidence_tier == "Tier3SyntaxOrTextual"
    assert direct_demo.properties["referenceKind"] == "direct-reference"
    assert direct_demo.properties["extras"] == "extra"
    assert direct_demo.properties["versionHash"]
    assert "packageVersion" not in direct_demo.properties

    gaps = [f for f in facts if f.fact_type == "AnalysisGap" and f.rule_id == "python.package.metadata.v1"]
    assert any(g.properties.get("gapKind") == "requirements-malformed-option" for g in gaps)


# ---------------------------------------------------------------------------
# #1028 — Requirements file scope, -r/-c include graph, & Poetry optionality
# ---------------------------------------------------------------------------


def test_1028_fx14b_requirements_file_roles_never_promote_dev_test_or_unknown_to_runtime(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1028-roles",
        {
            "requirements.txt": "psycopg==3.2.0\n",
            "requirements-dev.txt": "aiosqlite==0.20.0\npsycopg==3.2.0\n",
            "requirements-test.txt": "pytest==8.3.0\n",
            "requirements-custom.txt": "mypy==1.11.0\n",
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))

    def by_file(file_path: str, pkg: str):
        return next(
            f for f in _pkg_facts(facts, pkg)
            if f.evidence.file_path == file_path and f.properties.get("requirementsEdgeKind") == "standalone"
        )

    prod_pg = by_file("requirements.txt", "psycopg")
    assert prod_pg.properties["dependencyScope"] == "runtime"
    assert prod_pg.properties["requirementsFileRole"] == "conventional-runtime"
    assert prod_pg.properties["scopeProvenance"] == "filename-convention"

    dev_sqlite = by_file("requirements-dev.txt", "aiosqlite")
    assert dev_sqlite.properties["dependencyScope"] == "development"
    assert dev_sqlite.properties["requirementsFileRole"] == "conventional-development"

    dev_pg = by_file("requirements-dev.txt", "psycopg")
    assert dev_pg.properties["dependencyScope"] == "development"

    test_pytest = by_file("requirements-test.txt", "pytest")
    assert test_pytest.properties["dependencyScope"] == "test"

    custom_mypy = by_file("requirements-custom.txt", "mypy")
    assert custom_mypy.properties["dependencyScope"] == "unknown"
    assert custom_mypy.properties["requirementsFileRole"] == "unknown-suffix"


def test_1028_same_constraints_file_preserves_standalone_c_and_r_edges_and_bounds_cycles(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1028-edges",
        {
            "requirements.txt": "-c requirements-constraints.txt\n-r requirements-constraints.txt\n-r cycle_a.txt\n",
            "requirements-constraints.txt": "requests==2.32.0\n",
            "cycle_a.txt": "-r cycle_b.txt\nclick==8.1.7\n",
            "cycle_b.txt": "-r cycle_a.txt\n",
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    req_facts = _pkg_facts(facts, "requests")
    edges = {f.properties.get("requirementsEdgeKind"): f for f in req_facts}

    assert set(edges) == {"standalone", "constraint-include", "requirement-include"}
    assert edges["standalone"].properties["dependencyScope"] == "constraint"
    assert edges["constraint-include"].properties["dependencyScope"] == "constraint"
    assert edges["constraint-include"].properties["includeRootFile"] == "requirements.txt"
    # Conflicting filename hint when a constraints file is pulled via -r stays explicit.
    assert edges["requirement-include"].properties["includeRootFile"] == "requirements.txt"
    assert edges["requirement-include"].properties["requirementsTargetRole"] == "conventional-constraints"
    assert edges["requirement-include"].properties["dependencyScope"] == "ambiguous"
    assert edges["requirement-include"].properties["scopeConflict"] == "true"

    gaps = [f for f in facts if f.fact_type == "AnalysisGap" and f.rule_id == "python.package.metadata.v1"]
    assert any(g.properties.get("gapKind") == "requirements-include-cycle" for g in gaps)


def test_1028_poetry_optional_tables_and_conditional_arrays_preserve_optionality(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1028-poetry",
        {
            "pyproject.toml": (
                '[tool.poetry]\n'
                'name = "demo"\n'
                'version = "0.1.0"\n'
                '\n'
                '[tool.poetry.dependencies]\n'
                'python = "^3.11"\n'
                'psycopg = "^3.1"\n'
                'mysqlclient = { version = "^2.2", optional = true, markers = "sys_platform == \'linux\'" }\n'
                'orjson = [\n'
                '  { version = "^3.10", markers = "python_version >= \'3.12\'", optional = true },\n'
                '  { version = "^3.9", markers = "python_version < \'3.12\'", optional = true },\n'
                ']\n'
                '\n'
                '[tool.poetry.extras]\n'
                'mysql = ["mysqlclient"]\n'
                'fast = ["orjson"]\n'
                '\n'
                '[tool.poetry.group.dev.dependencies]\n'
                'pytest = "^8.3"\n'
            ),
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))

    pg = next(f for f in _pkg_facts(facts, "psycopg") if f.properties.get("dependencyGroup") == "tool.poetry.dependencies")
    assert pg.properties["dependencyScope"] == "runtime"
    assert pg.properties["packageVersion"] == "^3.1"

    mysql = next(f for f in _pkg_facts(facts, "mysqlclient"))
    assert mysql.properties["dependencyScope"] == "optional"
    assert mysql.properties["optional"] == "true"
    assert mysql.properties["packageVersion"] == "^2.2"
    assert mysql.properties["poetryExtras"] == "mysql"
    assert mysql.properties["environmentMarker"] == "sys_platform == 'linux'"

    orjson_rows = _pkg_facts(facts, "orjson")
    assert len(orjson_rows) == 2
    assert all(r.properties["dependencyScope"] == "optional" for r in orjson_rows)
    assert all(r.properties["optional"] == "true" for r in orjson_rows)
    assert all(r.properties["conditionalAlternative"] == "true" for r in orjson_rows)
    assert all(not r.properties["packageVersion"].startswith("[") for r in orjson_rows)
    assert {r.properties["packageVersion"] for r in orjson_rows} == {"^3.10", "^3.9"}

    dev_pytest = next(f for f in _pkg_facts(facts, "pytest"))
    assert dev_pytest.properties["dependencyScope"] == "development"
    assert dev_pytest.properties["dependencyGroup"] == "tool.poetry.group.dev.dependencies"


# ---------------------------------------------------------------------------
# #1034 — Unrelated package metadata must never strengthen unbound HTTP calls
# ---------------------------------------------------------------------------


@pytest.mark.parametrize(
    "case_name,extra_files",
    [
        ("no-metadata", {}),
        ("root-constraints-include", {"requirements.txt": "-c requirements-constraints.txt\n", "requirements-constraints.txt": "requests==2.32.0\n"}),
        ("dev-requirements", {"requirements-dev.txt": "requests==2.32.0\n"}),
        ("optional-extra", {"pyproject.toml": '[project]\nname="demo"\nversion="0.1.0"\n[project.optional-dependencies]\nweb=["requests>=2.32"]\n'}),
        ("sibling-requirements", {"sibling/requirements.txt": "requests==2.32.0\n"}),
        ("root-runtime-requirements", {"requirements.txt": "requests==2.32.0\n"}),
    ],
)
def test_1034_unbound_http_call_never_promotes_from_package_metadata(tmp_path: Path, case_name: str, extra_files: dict[str, str]) -> None:
    files = {"app.py": 'def fetch(requests):\n    return requests.get("/orders")\n', **extra_files}
    repo = _init_repo(tmp_path, f"repo-1034-{case_name}", files)
    _, facts = scan(make_options(str(repo), str(tmp_path / f"out-{case_name}")))

    http_calls = [f for f in facts if f.fact_type == "HttpCallDetected"]
    assert len(http_calls) == 1
    assert http_calls[0].evidence_tier == "Tier3SyntaxOrTextual"
    assert http_calls[0].properties.get("receiverBinding") == "shadowed-local"
    assert http_calls[0].properties.get("tierReason") == "local-binding-shadows-http-client-name"


def test_1034_local_shadowing_even_beside_import_stays_tier3_while_unshadowed_stays_tier2(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1034-shadow-and-positive",
        {
            "requirements.txt": "requests==2.32.0\nhttpx==0.27.0\n",
            "app.py": (
                "import requests\n"
                "import httpx as hx\n\n"
                "def shadowed_param(requests):\n"
                '    return requests.get("/shadowed-param")\n\n'
                "def shadowed_local():\n"
                "    requests = build_fake()\n"
                '    return requests.post("/shadowed-local")\n\n'
                "def real_requests():\n"
                '    return requests.get("/real-requests")\n\n'
                "def real_httpx():\n"
                '    return hx.get("/real-httpx")\n'
            ),
            "unbound.py": 'requests.get("/unbound-no-import")\n',
        },
    )
    out = tmp_path / "out"
    _, facts = scan(make_options(str(repo), str(out)))
    by_path = {f.properties["normalizedPathTemplate"]: f for f in facts if f.fact_type == "HttpCallDetected"}

    assert by_path["/shadowed-param"].evidence_tier == "Tier3SyntaxOrTextual"
    assert by_path["/shadowed-param"].properties["receiverBinding"] == "shadowed-local"

    assert by_path["/shadowed-local"].evidence_tier == "Tier3SyntaxOrTextual"
    assert by_path["/shadowed-local"].properties["receiverBinding"] == "shadowed-local"

    assert by_path["/unbound-no-import"].evidence_tier == "Tier3SyntaxOrTextual"
    assert by_path["/unbound-no-import"].properties["receiverBinding"] == "unbound"
    assert by_path["/unbound-no-import"].properties["tierReason"] == "no-in-file-import-binding"

    assert by_path["/real-requests"].evidence_tier == "Tier2Structural"
    assert by_path["/real-requests"].properties["receiverBinding"] == "imported"

    assert by_path["/real-httpx"].evidence_tier == "Tier2Structural"
    assert by_path["/real-httpx"].properties["receiverBinding"] == "imported"

    # Deterministic repeat scan + SQLite index parity.
    _, repeat = scan(make_options(str(repo), str(tmp_path / "repeat")))
    assert [f.to_json() for f in facts] == [f.to_json() for f in repeat]
    with sqlite3.connect(out / "index.sqlite") as con:
        rows = con.execute("select evidence_tier, properties_json from facts where fact_type='HttpCallDetected'").fetchall()
    db_tiers = {json.loads(props)["normalizedPathTemplate"]: tier for tier, props in rows}
    assert db_tiers["/shadowed-param"] == "Tier3SyntaxOrTextual"
    assert db_tiers["/unbound-no-import"] == "Tier3SyntaxOrTextual"
    assert db_tiers["/real-requests"] == "Tier2Structural"
    assert db_tiers["/real-httpx"] == "Tier2Structural"


def test_1028_requirements_include_escape_and_dev_to_runtime_non_elevation(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1028-escape-and-dev-r",
        {
            "requirements.txt": "psycopg==3.2.0\n",
            "requirements-dev.txt": "-r requirements.txt\n-r ../outside.txt\n-r https://example.invalid/r.txt\n",
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    dev_included_pg = next(
        f for f in _pkg_facts(facts, "psycopg")
        if f.properties.get("includeRootFile") == "requirements-dev.txt"
    )
    assert dev_included_pg.properties["dependencyScope"] == "development"
    assert dev_included_pg.properties["requirementsEdgeKind"] == "requirement-include"

    gaps = [f for f in facts if f.fact_type == "AnalysisGap" and f.rule_id == "python.package.metadata.v1"]
    unsupported = [g for g in gaps if g.properties.get("gapKind") == "requirements-include-unsupported"]
    assert len(unsupported) == 2
    assert "example.invalid" not in json.dumps([f.to_json() for f in facts])


def test_1028_included_non_requirements_file_is_hashed_in_snapshot_and_bounded_by_inventory(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1028-snapshot-include",
        {
            "requirements.txt": "-r deps.in\n",
            "deps.in": "requests==2.31.0\n",
        },
    )
    first_manifest, first_facts = scan(make_options(str(repo), str(tmp_path / "out-1")))
    assert any(f.target_symbol == "requests" for f in _pkg_facts(first_facts))
    assert any(
        f.fact_type == "FileInventoried"
        and f.evidence.file_path == "deps.in"
        and f.properties.get("kind") == "PythonRequirementsInclude"
        for f in first_facts
    )

    # Mutating only deps.in must change sourceSnapshotDigest and scanId.
    (repo / "deps.in").write_text("httpx==0.28.0\n", encoding="utf-8")
    second_manifest, second_facts = scan(make_options(str(repo), str(tmp_path / "out-2")))
    assert second_manifest.source_snapshot_digest != first_manifest.source_snapshot_digest
    assert second_manifest.scan_id != first_manifest.scan_id
    assert any(f.target_symbol == "httpx" for f in _pkg_facts(second_facts))

    # Excluding deps.in via exclude_globs prevents reading it and emits a gap.
    _, excluded_facts = scan(make_options(str(repo), str(tmp_path / "out-3"), exclude=["deps.in"]))
    assert not any(f.target_symbol == "httpx" for f in _pkg_facts(excluded_facts))
    assert any(
        f.fact_type == "AnalysisGap" and f.properties.get("gapKind") == "requirements-include-excluded"
        for f in excluded_facts
    )


def test_1034_class_body_imports_stay_tier2_and_subsequent_class_rebind_shadows(tmp_path: Path) -> None:
    repo = _init_repo(
        tmp_path,
        "repo-1034-class-imports",
        {
            "app.py": (
                "class DirectImports:\n"
                "    import requests\n"
                "    import httpx as hx\n"
                '    first = requests.get("/class-requests")\n'
                '    second = hx.get("/class-httpx")\n'
                "    requests = build_fake()\n"
                '    third = requests.post("/class-shadowed")\n'
            ),
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    by_path = {f.properties["normalizedPathTemplate"]: f for f in facts if f.fact_type == "HttpCallDetected"}

    assert by_path["/class-requests"].evidence_tier == "Tier2Structural"
    assert by_path["/class-requests"].properties["receiverBinding"] == "imported"
    assert by_path["/class-httpx"].evidence_tier == "Tier2Structural"
    assert by_path["/class-httpx"].properties["receiverBinding"] == "imported"
    assert by_path["/class-shadowed"].evidence_tier == "Tier3SyntaxOrTextual"
    assert by_path["/class-shadowed"].properties["receiverBinding"] == "shadowed-local"
