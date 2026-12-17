from __future__ import annotations

import json
import re
import sqlite3
import subprocess
from pathlib import Path

import pytest

from tracemap_py.ast_extractor import _normalize_include_prefixes, extract_python_files
from tracemap_py.engine import _dedupe_facts, make_options, scan
from tracemap_py.fact_factory import create_fact
from tracemap_py.config_extractor import extract_config_files
from tracemap_py.git_metadata import read_git_metadata
from tracemap_py.hashes import sha256_hex
from tracemap_py.inventory import create_scan_id, discover_inventory
from tracemap_py.metadata import read_package_metadata
from tracemap_py.models import CodeFact, EvidenceSpan, ScanManifest
from tracemap_py.report import render_report
from tracemap_py.route import normalize_path_key
from tracemap_py.sql_extractor import extract_sql_files
from tracemap_py.sql_text import is_sql_like, operation_name, query_shape
from tracemap_py.writers import write_sqlite


ROOT = Path(__file__).resolve().parents[3]


def test_hashes_and_route_keys_are_deterministic() -> None:
    assert sha256_hex("SELECT 1", 12) == "e004ebd5b553"
    assert normalize_path_key("/API/orders/{order_id}?expand=true") == ("/API/orders/{order_id}", "/api/orders/{}")
    assert normalize_path_key("https://example.test/api/status/<status>") == ("/api/status/{status}", "/api/status/{}")


def test_include_prefix_fallback_does_not_bind_ambiguous_router_names() -> None:
    prefixes = _normalize_include_prefixes(
        {"router": "/v2"},
        {"users.router": "/users", "admin.router": "/admin"},
    )

    assert prefixes == {"router": "/v2"}


def test_sql_query_shape_is_deterministic_without_raw_sql() -> None:
    shape = query_shape("SELECT id, status, total FROM orders WHERE status = 'pending'")

    assert shape.operation_name == "SELECT"
    assert shape.primary_table == "orders"
    assert shape.table_names == ("orders",)
    assert shape.column_names == ("id", "status", "total")
    assert len(shape.query_shape_hash) == 32


def test_sql_query_shape_ignores_string_literal_keywords() -> None:
    shape = query_shape("SELECT id FROM orders WHERE note = 'FROM fake JOIN shadow'")

    assert operation_name("WITH recent AS (SELECT id FROM orders) SELECT id FROM recent") == ""
    assert shape.operation_name == "SELECT"
    assert shape.table_names == ("orders",)
    assert shape.column_names == ("id",)


def test_sql_like_skips_leading_comments_before_checking_first_token() -> None:
    assert is_sql_like("-- header\nSELECT id FROM orders;")
    assert is_sql_like("/* header */ SELECT id FROM orders;")
    assert not is_sql_like("/* unterminated")


def test_sql_file_with_cte_emits_shape_hash_only_query_pattern(tmp_path: Path) -> None:
    sql_file = tmp_path / "cte.sql"
    sql_file.write_text("WITH recent AS (SELECT id FROM orders) SELECT id FROM recent\n", encoding="utf-8")
    facts = extract_sql_files(tmp_path, _manifest("sql-file-cte"), [sql_file], [])
    patterns = [fact for fact in facts if fact.fact_type == "QueryPatternDetected"]
    sql_text = next(fact for fact in facts if fact.fact_type == "SqlTextUsed")

    assert "operationName" not in sql_text.properties
    assert len(patterns) == 1
    assert patterns[0].properties["queryShapeHash"]
    assert patterns[0].properties["sqlSourceKind"] == "sql-file"
    assert "operationName" not in patterns[0].properties
    assert "tableName" not in patterns[0].properties
    assert "columnNames" not in patterns[0].properties


def test_sql_shape_matches_python_v1_golden_fixture() -> None:
    fixture = json.loads((ROOT / "samples/sql-shape-fixtures/sql-shape-v1.json").read_text(encoding="utf-8"))
    for case in fixture["cases"]:
        shape = query_shape(case["sql"])

        assert sha256_hex(case["sql"], 32) == case["textHash"]
        assert shape.query_shape_hash == case["queryShapeHash"]
        assert (shape.operation_name or None) == case.get("operationName")
        assert (";".join(shape.table_names) or None) == case.get("tableNames")
        assert (";".join(shape.column_names) or None) == case.get("columnNames")


def test_sql_shape_unsupported_subquery_does_not_overclaim_table_metadata() -> None:
    fixture = json.loads((ROOT / "samples/sql-shape-fixtures/sql-shape-v1.json").read_text(encoding="utf-8"))
    sql = next(case["sql"] for case in fixture["unsupportedCases"] if case["name"] == "subquery-table-position")

    shape = query_shape(sql)

    assert shape.operation_name == "SELECT"
    assert shape.table_names == ()
    assert shape.column_names == ("id",)


def test_fact_id_ignores_extractor_version() -> None:
    manifest = _manifest("stable")
    first = create_fact(
        manifest,
        "InvocationName",
        "python.ast.invocation.v1",
        "Tier3SyntaxOrTextual",
        EvidenceSpan("app/main.py", 10, 10, None, "PythonAstExtractor", "python-ast/0.1.0"),
        source_symbol="app.main",
        target_symbol="helper",
        contract_element="helper",
        properties={"methodName": "helper"},
    )
    second = create_fact(
        manifest,
        "InvocationName",
        "python.ast.invocation.v1",
        "Tier3SyntaxOrTextual",
        EvidenceSpan("app/main.py", 10, 10, None, "PythonAstExtractor", "python-ast/0.2.0"),
        source_symbol="app.main",
        target_symbol="helper",
        contract_element="helper",
        properties={"methodName": "helper"},
    )
    assert first.fact_id == second.fact_id


def test_fastapi_sample_emits_integration_and_relationship_tables(tmp_path: Path) -> None:
    out = tmp_path / "fastapi"
    manifest, facts = scan(make_options(str(ROOT / "samples/python-fastapi-sample"), str(out)))

    assert manifest.analysis_level == "Level1SemanticAnalysisReduced"
    assert manifest.build_status == "FailedOrPartial"
    assert {path.name for path in out.iterdir()} >= {"scan-manifest.json", "facts.ndjson", "index.sqlite", "report.md", "logs"}

    by_type = _fact_counts(out / "index.sqlite")
    assert by_type["HttpRouteBinding"] >= 1
    assert by_type["HttpCallDetected"] >= 1
    assert by_type["SerializerContractMember"] >= 1
    assert by_type["DatabaseColumnMapping"] >= 1
    assert by_type["SqlTextUsed"] >= 2
    assert by_type["QueryPatternDetected"] >= 2
    assert by_type["ConfigKeyDeclared"] >= 2
    assert by_type["CallEdge"] >= 1
    assert by_type["ObjectCreated"] >= 1
    assert by_type["ArgumentPassed"] >= 1
    assert by_type["FieldAlias"] >= 1
    assert by_type["SymbolRelationship"] >= 1
    assert any(
        fact.fact_type == "ArgumentPassed"
        and fact.rule_id == "python.ast.argumentflow.v1"
        and fact.properties.get("argumentSymbol") == "status"
        and fact.properties.get("argumentSymbolId")
        and fact.properties.get("argumentSymbolLanguage") == "python"
        and fact.properties.get("parameterIdentityStatus") == "unresolvedOrdinalPlaceholder"
        and fact.properties.get("parameterSymbolId")
        and fact.properties.get("parameterSymbolKind") == "unresolved-parameter"
        for fact in facts
    )
    assert any(
        fact.fact_type == "FieldAlias"
        and fact.properties.get("fieldSymbol", "").endswith(".client")
        and fact.properties.get("targetSymbolId")
        and fact.properties.get("originSymbol") == "client"
        and fact.properties.get("originSymbolId")
        and fact.properties.get("originSymbolKind") == "parameter"
        for fact in facts
    )

    con = sqlite3.connect(out / "index.sqlite")
    try:
        assert _scalar(con, "select count(*) from call_edges") >= 1
        assert _scalar(con, "select count(*) from object_creations") >= 1
        assert _scalar(con, "select count(*) from argument_flows") >= 1
        assert _scalar(con, "select count(*) from field_aliases") >= 1
        assert _scalar(con, "select count(*) from parameter_forward_edges") >= 1
        assert _scalar(con, "select count(*) from fact_symbols where role in ('argument', 'parameter', 'origin')") >= 3
        assert _scalar(con, "select count(*) from symbol_relationships") >= 1
        assert _scalar(con, "select count(*) from symbols where language = 'python'") >= 1
        route = con.execute("select properties_json from facts where fact_type='HttpRouteBinding' order by fact_id limit 1").fetchone()[0]
        route_props = json.loads(route)
        assert route_props["normalizedPathKey"] == "/api/orders/{}"
        assert _scalar(con, "select count(*) from facts where fact_type='HttpCallDetected' and target_symbol='requests.post'") == 1
        assert _scalar(con, "select count(*) from facts where fact_type='HttpCallDetected' and target_symbol='httpx.get'") == 1
        sql_pattern = con.execute("select properties_json from facts where fact_type='QueryPatternDetected' and target_symbol='orders' order by fact_id limit 1").fetchone()[0]
        sql_props = json.loads(sql_pattern)
        assert sql_props["operationName"] in {"CREATE", "SELECT"}
        assert sql_props["tableName"] == "orders"
        assert "textHash" in sql_props
        assert "queryShapeHash" in sql_props
        assert "rawSql" not in sql_props
    finally:
        con.close()

    assert any(fact.evidence.extractor_version for fact in facts)


def test_snapshot_identity_changes_for_same_size_dirty_bytes_and_is_persisted(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    source = repo / "app.py"
    source.write_text("value = 1\n", encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "baseline")

    first, first_facts = scan(make_options(str(repo), str(tmp_path / "first")))
    repeat, repeat_facts = scan(make_options(str(repo), str(tmp_path / "repeat")))
    source.write_text("value = 2\n", encoding="utf-8")
    changed, _ = scan(make_options(str(repo), str(tmp_path / "changed")))

    assert re.fullmatch(r"[0-9a-f]{64}", first.source_snapshot_digest or "")
    assert first.source_snapshot_digest == repeat.source_snapshot_digest
    assert first.scan_id == repeat.scan_id
    assert [fact.to_json() for fact in first_facts] == [fact.to_json() for fact in repeat_facts]
    assert first.commit_sha == changed.commit_sha
    assert first.source_snapshot_digest != changed.source_snapshot_digest
    assert first.scan_id != changed.scan_id

    persisted = json.loads((tmp_path / "first" / "scan-manifest.json").read_text(encoding="utf-8"))
    assert persisted["sourceSnapshotDigest"] == first.source_snapshot_digest
    with sqlite3.connect(tmp_path / "first" / "index.sqlite") as connection:
        sqlite_manifest = json.loads(connection.execute("select manifest_json from scan_manifest").fetchone()[0])
    assert sqlite_manifest["sourceSnapshotDigest"] == first.source_snapshot_digest


def test_scan_identity_option_lists_have_unambiguous_framing() -> None:
    one_value = make_options("repo", "out", exclude=["foo,bar"])
    two_values = make_options("repo", "out", exclude=["foo", "bar"])

    assert create_scan_id("repo", "a" * 40, "b" * 64, one_value, "scanner/v1", sha256_hex) != create_scan_id(
        "repo", "a" * 40, "b" * 64, two_values, "scanner/v1", sha256_hex
    )


def test_source_mutation_before_snapshot_verification_fails_without_publishing(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    source = repo / "app.py"
    source.write_text("value = 1\n", encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "baseline")
    output = tmp_path / "output"

    def mutate() -> None:
        source.write_text("value = 2\n", encoding="utf-8")

    with pytest.raises(RuntimeError, match="SourceSnapshotChangedDuringScan"):
        scan(make_options(str(repo), str(output)), _before_snapshot_verification=mutate)

    assert not output.exists()


def test_source_creation_before_snapshot_verification_fails_without_publishing(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    (repo / "app.py").write_text("value = 1\n", encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "baseline")
    output = tmp_path / "output"

    def create_source() -> None:
        (repo / "added.py").write_text("added = True\n", encoding="utf-8")

    with pytest.raises(RuntimeError, match="SourceSnapshotChangedDuringScan"):
        scan(make_options(str(repo), str(output)), _before_snapshot_verification=create_source)

    assert not output.exists()


def test_artifact_write_failure_preserves_prior_complete_output(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    (repo / "app.py").write_text("value = 1\n", encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "baseline")
    output = tmp_path / "output"
    scan(make_options(str(repo), str(output)))
    baseline = {path.relative_to(output): path.read_bytes() for path in output.rglob("*") if path.is_file()}

    def fail_after_manifest() -> None:
        raise RuntimeError("SyntheticArtifactWriteFailure")

    with pytest.raises(RuntimeError, match="SyntheticArtifactWriteFailure"):
        scan(make_options(str(repo), str(output)), _after_manifest_write=fail_after_manifest)

    assert {path.relative_to(output): path.read_bytes() for path in output.rglob("*") if path.is_file()} == baseline
    assert not list(tmp_path.glob(".tracemap-output-*"))


def test_fastapi_report_renders_sql_query_patterns_without_raw_sql(tmp_path: Path) -> None:
    out = tmp_path / "fastapi-report"
    _, facts = scan(make_options(str(ROOT / "samples/python-fastapi-sample"), str(out)))

    report = (out / "report.md").read_text(encoding="utf-8")
    patterns = [fact for fact in facts if fact.fact_type == "QueryPatternDetected" and fact.properties.get("sqlSourceKind")]
    selected = next(
        fact for fact in patterns
        if fact.properties.get("tableName") == "orders" and fact.properties.get("columnNames") == "id;status;total"
    )
    expected_orders = sum(1 for fact in patterns if fact.properties.get("tableName") == "orders")

    assert report.index("## Rules") < report.index("## Query Patterns") < report.index("## Known Gaps")
    assert "static shape evidence" in report
    assert "runtime execution" in report
    assert "`orders`" in report
    assert "`id;status;total`" in report
    assert f"`{selected.properties['sqlSourceKind']}`" in report
    assert selected.properties["queryShapeHash"] in report
    assert re.search(r"\b[0-9a-f]{32}\b", report)
    assert report.count("on `orders`") == expected_orders
    assert "SELECT id, status, total FROM orders" not in report


def test_python_report_handles_nullish_query_pattern_properties() -> None:
    manifest = _manifest("nullish-report")
    fact = CodeFact(
        "fact-nullish",
        manifest.scan_id,
        manifest.repo_name,
        manifest.commit_sha,
        None,
        "QueryPatternDetected",
        "python.integration.sql.v1",
        "Tier2Structural",
        None,
        "orders",
        "orders",
        EvidenceSpan("app/query.py", 4, 4, None, "PythonAstExtractor", "python-sql/0.1.0"),
        {"sqlSourceKind": "sql-file", "tableName": None, "columnNames": "id;status", "queryShapeHash": None},  # type: ignore[dict-item]
    )

    report = render_report(manifest, [fact])

    assert "on `unknown`" in report
    assert "columns `id;status`" in report
    assert "shape `n/a`" in report


def test_flask_sample_emits_route_config_and_dynamic_boundaries(tmp_path: Path) -> None:
    out = tmp_path / "flask"
    scan(make_options(str(ROOT / "samples/python-flask-sample"), str(out)))

    by_type = _fact_counts(out / "index.sqlite")
    assert by_type["HttpRouteBinding"] >= 1
    assert by_type["HttpCallDetected"] >= 1
    assert by_type["ConfigKeyDeclared"] >= 1
    assert by_type["SqlTextUsed"] >= 1
    assert by_type["QueryPatternDetected"] >= 1


def test_python_client_sample_emits_endpoint_alignment_properties(tmp_path: Path) -> None:
    out = tmp_path / "client"
    scan(make_options(str(ROOT / "samples/python-client-sample"), str(out)))

    con = sqlite3.connect(out / "index.sqlite")
    try:
        row = con.execute("select properties_json from facts where fact_type='HttpCallDetected' order by fact_id limit 1").fetchone()
        assert row is not None
        props = json.loads(row[0])
        assert props["httpMethod"] == "GET"
        assert props["normalizedPathTemplate"] == "/api/orders/{order_id}"
        assert props["normalizedPathKey"] == "/api/orders/{}"
    finally:
        con.close()


def test_broken_sample_records_parse_and_dynamic_gaps(tmp_path: Path) -> None:
    out = tmp_path / "broken"
    manifest, _ = scan(make_options(str(ROOT / "samples/python-broken-sample"), str(out)))

    assert manifest.analysis_level == "Level1SemanticAnalysisReduced"
    assert manifest.build_status == "FailedOrPartial"
    assert any(gap.startswith("PythonParseFailed") for gap in manifest.known_gaps)
    by_type = _fact_counts(out / "index.sqlite")
    assert by_type["AnalysisGap"] >= 1
    assert by_type["MethodDeclared"] >= 1


def test_scans_outside_git_checkout_fail(tmp_path: Path) -> None:
    repo = tmp_path / "not-git"
    repo.mkdir()
    (repo / "app.py").write_text("print('hello')\n", encoding="utf-8")

    with pytest.raises(RuntimeError):
        read_git_metadata(repo)


def test_scan_rejects_destructive_output_paths() -> None:
    repo = ROOT / "samples/python-fastapi-sample"

    with pytest.raises(ValueError):
        scan(make_options(str(repo), str(repo)))

    with pytest.raises(ValueError):
        scan(make_options(str(repo), str(repo.parent)))


def test_scan_refuses_to_delete_arbitrary_existing_output(tmp_path: Path) -> None:
    repo = ROOT / "samples/python-fastapi-sample"
    out = tmp_path / "existing"
    out.mkdir()
    (out / "keep.txt").write_text("important\n", encoding="utf-8")

    with pytest.raises(ValueError):
        scan(make_options(str(repo), str(out)))

    assert (out / "keep.txt").read_text(encoding="utf-8") == "important\n"


def test_scan_can_replace_existing_tracemap_output(tmp_path: Path) -> None:
    repo = ROOT / "samples/python-fastapi-sample"
    out = tmp_path / "tracemap"

    scan(make_options(str(repo), str(out)))
    scan(make_options(str(repo), str(out)))

    assert (out / "scan-manifest.json").exists()


def test_inventory_skips_project_paths_outside_repo(tmp_path: Path) -> None:
    repo = ROOT / "samples/python-fastapi-sample"
    outside = tmp_path / "outside.py"
    outside.write_text("print('outside')\n", encoding="utf-8")

    inventory = discover_inventory(repo, make_options(str(repo), str(tmp_path / "out"), project=[str(outside)]))

    assert inventory == []


def test_config_toml_uses_structured_key_paths(tmp_path: Path) -> None:
    config = tmp_path / "config.toml"
    config.write_text("[tool.poetry]\nname = \"demo\"\n", encoding="utf-8")
    manifest = _manifest("toml")
    gaps: list[str] = []

    facts = extract_config_files(tmp_path, manifest, [config], gaps)

    key_paths = {fact.properties.get("keyPath") for fact in facts if fact.fact_type == "ConfigKeyDeclared"}
    assert "tool.poetry.name" in key_paths
    assert "name" not in key_paths
    assert gaps == []


def test_requirements_options_are_not_packages(tmp_path: Path) -> None:
    req = tmp_path / "requirements.txt"
    req.write_text("-r base.txt\n-c constraints.txt\nrequests==2.32.0\n", encoding="utf-8")
    manifest = _manifest("requirements")
    gaps: list[str] = []

    deps, facts = read_package_metadata(tmp_path, manifest, [req], gaps)

    assert deps == {"requests": "==2.32.0"}
    assert all(fact.target_symbol not in {"-r", "-c"} for fact in facts)
    package_fact = next(fact for fact in facts if fact.fact_type == "PackageReferenced" and fact.target_symbol == "requests")
    assert package_fact.properties["ecosystem"] == "python"
    assert package_fact.properties["manifestKind"] == "requirements.txt"
    assert package_fact.properties["dependencyScope"] == "runtime"
    assert package_fact.properties["surfaceKind"] == "package-config"
    assert gaps == []


def test_setup_cfg_dependency_facts_preserve_manifest_provenance(tmp_path: Path) -> None:
    setup_cfg = tmp_path / "setup.cfg"
    setup_cfg.write_text(
        "[metadata]\n"
        "name = demo\n"
        "version = 0.1.0\n"
        "[options]\n"
        "install_requires =\n"
        "    requests==2.32.0\n",
        encoding="utf-8",
    )
    manifest = _manifest("setup-cfg")
    gaps: list[str] = []

    deps, facts = read_package_metadata(tmp_path, manifest, [setup_cfg], gaps)

    assert deps == {"requests": "==2.32.0"}
    package_fact = next(fact for fact in facts if fact.fact_type == "PackageReferenced" and fact.target_symbol == "requests")
    assert package_fact.evidence.file_path == "setup.cfg"
    assert package_fact.properties["ecosystem"] == "python"
    assert package_fact.properties["manifestKind"] == "setup.cfg"
    assert package_fact.properties["metadataSource"] == "setup.cfg"
    assert package_fact.properties["dependencyGroup"] == "options.install_requires"
    assert package_fact.properties["dependencyScope"] == "runtime"
    assert package_fact.properties["packageManager"] == "setuptools"
    assert package_fact.properties["surfaceKind"] == "package-config"
    assert gaps == []


def test_annotated_sqlalchemy_tablename_is_detected(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    model_file = repo / "models.py"
    model_file.write_text(
        "from sqlalchemy.orm import DeclarativeBase, Mapped, mapped_column\n\n"
        "class Base(DeclarativeBase):\n"
        "    pass\n\n"
        "class Order(Base):\n"
        "    __tablename__: str = \"orders\"\n"
        "    status: Mapped[str] = mapped_column()\n",
        encoding="utf-8",
    )
    gaps: list[str] = []

    facts = extract_python_files(repo, _manifest("sqlalchemy-annassign"), [model_file], [repo], {"sqlalchemy": "2.0.0"}, gaps)

    assert any(fact.fact_type == "DatabaseColumnMapping" and fact.properties.get("tableName") == "orders" for fact in facts)
    assert gaps == []


def test_dynamic_sql_name_argument_records_gap(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    source = repo / "dynamic_sql.py"
    source.write_text("def query(cursor, table):\n    sql = f\"SELECT * FROM {table}\"\n    cursor.execute(sql)\n", encoding="utf-8")

    facts = extract_python_files(repo, _manifest("dynamic-sql"), [source], [repo], {}, [])

    assert any(fact.fact_type == "AnalysisGap" and fact.properties.get("gapKind") == "dynamic-sql" for fact in facts)


def test_python_local_alias_origin_symbol_ids_are_scoped(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    source = repo / "aliases.py"
    source.write_text(
        "def first():\n"
        "    status = load_first()\n"
        "    alias = status\n\n"
        "def second():\n"
        "    status = load_second()\n"
        "    alias = status\n",
        encoding="utf-8",
    )

    facts = extract_python_files(repo, _manifest("scoped-origin-alias"), [source], [repo], {}, [])
    origin_ids = [
        fact.properties["originSymbolId"]
        for fact in facts
        if fact.fact_type == "LocalAlias"
        and fact.properties.get("aliasSymbol") == "alias"
        and fact.properties.get("originSymbol") == "status"
    ]

    assert len(origin_ids) == 2
    assert len(set(origin_ids)) == 2
    assert "py:name:aliases.first(status)" in origin_ids
    assert "py:name:aliases.second(status)" in origin_ids


def test_route_method_without_framework_evidence_is_not_http_route(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    source = repo / "not_flask.py"
    source.write_text("class Router:\n    def route(self, path):\n        return path\n\nrouter = Router()\nrouter.route('/not-http')\n", encoding="utf-8")

    facts = extract_python_files(repo, _manifest("route-false-positive"), [source], [repo], {}, [])

    assert not any(fact.fact_type == "HttpRouteBinding" for fact in facts)


def test_adjacent_projection_sites(tmp_path: Path) -> None:
    repo = tmp_path / "adjacent"
    repo.mkdir()
    ops = ("Widget()", "x.value", "one(x)")
    (repo / "main.py").write_text("def run(x):\n" + "".join(
        f"    {op}; {op}\n    {op}\n    {op}\n" for op in ops
    ), encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=test@example.invalid", "commit", "-m", "fixture")
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    for family in ("ObjectCreated", "MemberAccessName", "ArgumentPassed"):
        rows = [f for f in facts if f.fact_type == family]
        assert len(rows) == len({f.properties["occurrenceId"] for f in rows}) == 4
    assert {f.properties["parentOccurrenceId"] for f in facts if f.fact_type == "ArgumentPassed"} == {
        f.properties["occurrenceId"] for f in facts if f.fact_type == "InvocationName" and f.target_symbol == "one"
    }


def test_sqlite_symbol_rows_follow_role_properties(tmp_path: Path) -> None:
    index = tmp_path / "index.sqlite"
    manifest = _manifest("sqlite-symbols")
    fact = create_fact(
        manifest,
        "CallEdge",
        "python.ast.callgraph.v1",
        "Tier3SyntaxOrTextual",
        EvidenceSpan("app/main.py", 3, 3, None, "PythonAstExtractor", "python-ast/0.1.0"),
        source_symbol="app.main.handler",
        target_symbol="app.service.call",
        properties={
            "callKind": "Invocation",
            "sourceSymbolId": "py:function:app.main.handler",
            "sourceSymbolLanguage": "python",
            "sourceSymbolKind": "function",
            "sourceSymbolDisplayName": "app.main.handler",
            "targetSymbolId": "py:function:app.service.call",
            "targetSymbolLanguage": "python",
            "targetSymbolKind": "function",
            "targetSymbolDisplayName": "app.service.call",
        },
    )
    write_sqlite(index, manifest, [fact])

    con = sqlite3.connect(index)
    try:
        assert _scalar(con, "select count(*) from symbols where language='python'") == 2
        assert _scalar(con, "select count(*) from call_edges") == 1
        assert {row[1] for row in con.execute("pragma table_info(facts)")} >= {"extractor_id", "extractor_version"}
        assert con.execute("select extractor_id, extractor_version from facts").fetchone() == ("PythonAstExtractor", "python-ast/0.1.0")
    finally:
        con.close()


def _manifest(scan_id: str) -> ScanManifest:
    return ScanManifest(scan_id, "repo", None, "main", "0" * 40, "python-adapter/0.1.0", "2026-06-13T00:00:00+00:00", "Level1SemanticAnalysisReduced", "FailedOrPartial", [], [], ["python"], [])


def _git(repo: Path, *arguments: str) -> None:
    subprocess.run(["git", *arguments], cwd=repo, check=True, capture_output=True, text=True)


def _fact_counts(index: Path) -> dict[str, int]:
    con = sqlite3.connect(index)
    try:
        return dict(con.execute("select fact_type, count(*) from facts group by fact_type").fetchall())
    finally:
        con.close()


def _scalar(con: sqlite3.Connection, sql: str) -> int:
    return int(con.execute(sql).fetchone()[0])


@pytest.mark.parametrize("newline", ["\n", "\r\n"])
def test_call_occurrences_use_utf8_byte_columns(tmp_path: Path, newline: str) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    source = newline.join([
        "from absent import one", "def check():", "    one(); one()", "    one()", "    one()",
        "    one(1); one(2)", "    one(one())", "    one().next()", "    one(", "        1)",
        '    label = "é😀";\tone()', "    callback = lambda: one()",
    ])
    (repo / "calls.py").write_bytes(source.encode())
    (repo / "invalid.py").write_text("one()\nx = )", encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "fixture")
    out = tmp_path / "out"
    _, facts = scan(make_options(str(repo), str(out)))
    assert any(f.fact_type == "AnalysisGap" and f.evidence.file_path == "invalid.py" for f in facts)
    expected = ["one()"] * 8 + ["one(1)", "one(2)", "one(one())", "one().next()", "one(\n        1)"]
    lines = source.encode().splitlines()
    ids = set()
    for family in ("InvocationName", "CallEdge"):
        rows = [f for f in facts if f.fact_type == family]
        assert len(rows) == len(expected)
        actual = []
        for row in rows:
            assert row.evidence_tier == "Tier3SyntaxOrTextual"
            ids.add(row.properties["occurrenceId"])
            part = lines[row.evidence.start_line - 1:row.evidence.end_line]
            part[-1] = part[-1][:int(row.properties["endByteColumn"])]
            part[0] = part[0][int(row.properties["startByteColumn"]):]
            actual.append(b"\n".join(part).decode())
        assert sorted(actual) == sorted(expected)
    assert len(ids) == len(expected)
    assert facts == scan(make_options(str(repo), str(tmp_path / "repeat")))[1]
    with sqlite3.connect(out / "index.sqlite") as db:
        assert {r[0] for r in db.execute("select fact_id from call_edges")} == {
            f.fact_id for f in facts if f.fact_type == "CallEdge"
        }
    assert [json.loads(line) for line in (out / "facts.ndjson").read_text().splitlines()] == [f.to_json() for f in facts]


def test_repeated_sql_and_http_sites(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    lines = ["import requests", "def check(db):"]
    for call in ('db.execute("SELECT id FROM demo")', 'requests.get("https://example.invalid/test")'):
        lines.extend([f"    {call}; {call}", f"    {call}", f"    {call}"])
    (repo / "calls.py").write_text("\n".join(lines), encoding="utf-8")
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "fixture")
    _, facts = scan(make_options(str(repo), str(tmp_path / "out")))
    for family in ("SqlTextUsed", "QueryPatternDetected", "HttpCallDetected"):
        rows = [f for f in facts if f.fact_type == family]
        http = family == "HttpCallDetected"
        sites = {f.properties["occurrenceId"] for f in facts
                 if f.fact_type == "CallEdge" and (f.evidence.start_line >= 6) == http}
        assert len(rows) == len(sites) == 4
        assert _dedupe_facts(rows + rows) == rows
        assert {f.properties["occurrenceId"] for f in rows} == sites
        assert len({f.properties["urlHash" if http else "textHash"] for f in rows}) == 1
        assert "SELECT id FROM demo" not in str(rows)
        assert "example.invalid" not in str(rows)


@pytest.mark.parametrize("project", [False, True])
def test_import_resolution_is_outside_coverage(tmp_path: Path, project: bool) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    if project:
        (repo / "pyproject.toml").write_text('[project]\nname="demo"\nversion="0.1"\ndependencies=["unavailable-demo"]\n')
    (repo / "valid.py").write_text(
        "import sys, unavailable_demo; import sys\nfrom . import local\n"
        "from unavailable_demo import (\n    work,\n)\nwork()\n"
    )
    (repo / "broken.py").write_text("import never_seen\ninvalid (")
    (repo / "stub.pyi").write_text("import stub_only")
    (repo / "other.PYI").write_text("import upper_stub_only")
    (repo / "large.py").write_text("import hidden\n" * 100)
    _git(repo, "init")
    _git(repo, "add", ".")
    _git(repo, "-c", "user.name=TraceMap", "-c", "user.email=fixture@example.invalid", "commit", "-m", "fixture")
    out = tmp_path / "out"
    manifest, facts = scan(make_options(str(repo), str(out), max_file_byte_size=512))
    assert manifest.build_status == "FailedOrPartial"
    assert any(f.fact_type == "CallEdge" and f.evidence.file_path == "valid.py" for f in facts)
    assert any(f.properties.get("gapKind") == "parse-error" for f in facts)
    imports = [f for f in facts if f.rule_id == "python.ast.import-resolution.v1"]
    assert len(imports) == 4
    assert sorted((f.evidence.start_line, f.evidence.end_line) for f in imports) == [(1, 1), (1, 1), (2, 2), (3, 5)]
    for f in imports:
        assert f.fact_type == "AnalysisGap" and f.evidence_tier == "Tier4Unknown"
        assert f.evidence.file_path == "valid.py"
        assert f.properties["resolutionState"] == "not-attempted"
        assert f.properties["gapKind"] == "PythonImportResolutionNotAttempted"
        assert "unavailable_demo" not in str(f.properties)
    report = (out / "report.md").read_text()
    assert "Parsed Python sources: 1/3" in report
    assert "Import resolution not attempted for 4 static import statements" in report
    assert "Compile-set membership is outside adapter scope" in report
    assert "PythonImportResolutionNotAttempted" in manifest.known_gaps
    with sqlite3.connect(out / "index.sqlite") as db:
        assert {r[0] for r in db.execute("select fact_id from facts where rule_id = ?", (imports[0].rule_id,))} == {
            f.fact_id for f in imports
        }
