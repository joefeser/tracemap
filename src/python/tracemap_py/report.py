from __future__ import annotations

from collections import Counter

from .constants import FactTypes, RuleIds
from .models import CodeFact, ScanManifest

SQL_SHAPE_LIMITATION = (
    "- SQL query-pattern rows are static shape evidence only; they do not prove runtime execution, "
    "database schema existence, dialect validity, generated SQL equivalence, or branch feasibility."
)


def render_report(manifest: ScanManifest, facts: list[CodeFact]) -> str:
    by_type = Counter(f.fact_type for f in facts)
    by_tier = Counter(f.evidence_tier for f in facts)
    by_rule = Counter(f.rule_id for f in facts)
    sources: set[str] = set()
    skipped: set[str] = set()
    withheld: set[str] = set()
    failed: set[str] = set()
    for fact in facts:
        if fact.fact_type == FactTypes.FILE_INVENTORIED and fact.properties.get("kind") in {"PythonSource", "DjangoSettings"}:
            sources.add(fact.evidence.file_path)
            if fact.properties.get("skipped") == "true":
                skipped.add(fact.evidence.file_path)
            elif fact.properties.get("kind") == "DjangoSettings":
                withheld.add(fact.evidence.file_path)
        elif fact.rule_id == RuleIds.PY_BOUNDARY and fact.properties.get("gapKind") in {"parse-error", "read-error"}:
            failed.add(fact.evidence.file_path)
    imports = by_rule[RuleIds.PY_IMPORT_RESOLUTION]
    withheld_suffix = (
        f", {len(withheld)} Django settings module(s) withheld from generic AST"
        if withheld
        else ""
    )
    lines = [
        "# TraceMap Python Scan Report",
        "",
        f"- Repo: `{manifest.repo_name}`",
        f"- Commit SHA: `{manifest.commit_sha}`",
        f"- Scanner: `{manifest.scanner_version}`",
        f"- Analysis level: `{manifest.analysis_level}`",
        f"- Build status: `{manifest.build_status}`",
        "",
        "Python MVP scans use AST/package/config evidence and do not perform full type-checker semantic analysis. `FailedOrPartial` is expected for reduced Python MVP coverage and does not by itself indicate a scanner error.",
        "",
        "## Python coverage",
        "",
        f"- Parsed Python sources: {len(sources - skipped - withheld - failed)}/{len(sources)} inventoried .py files "
        f"({len(skipped)} skipped by size, {len(sources & failed)} read or parse failures{withheld_suffix}). Stubs are excluded.",
        "- Compile-set membership is outside adapter scope even when project metadata is present.",
        f"- Import resolution not attempted for {imports} static import statements in parsed sources. "
        "The adapter records syntax only. Dependency availability remains unknown.",
        "",
        "## Fact Counts",
        "",
        "| Fact type | Count |",
        "| --- | ---: |",
    ]
    for key, count in sorted(by_type.items()):
        lines.append(f"| `{key}` | {count} |")
    lines.extend(["", "## Evidence Tiers", "", "| Tier | Count |", "| --- | ---: |"])
    for key, count in sorted(by_tier.items()):
        lines.append(f"| `{key}` | {count} |")
    lines.extend(["", "## Rules", "", "| Rule | Count |", "| --- | ---: |"])
    for key, count in sorted(by_rule.items()):
        lines.append(f"| `{key}` | {count} |")
    lines.extend(["", "## Query Patterns", "", SQL_SHAPE_LIMITATION, ""])
    lines.extend(_query_pattern_lines(facts))
    lines.extend(["", "## Known Gaps", ""])
    if manifest.known_gaps:
        for gap in manifest.known_gaps:
            lines.append(f"- {gap}")
    else:
        lines.append("- None recorded.")
    db_settings = [fact for fact in facts if fact.fact_type == FactTypes.DATABASE_SETTING_DECLARED]
    sql_resources = [fact for fact in facts if fact.fact_type == FactTypes.SQL_RESOURCE_DECLARED]
    if db_settings:
        lines.extend(["", "## Declarative Database Settings", ""])
        lines.extend(_declarative_setting_lines(db_settings))
    if sql_resources:
        lines.extend(["", "## Standalone SQL Resources", ""])
        lines.extend(_sql_resource_lines(sql_resources))
    limitations = [
        "",
        "## Python Limitations",
        "",
        "- Target modules were not imported or executed.",
        "- Decorators, framework startup, runtime dependency injection, branch feasibility, and dynamic dispatch were not evaluated.",
        "- Real Python MVP facts do not emit Tier1 `PropertyAccessed` or `MethodInvoked`.",
        "- No-match reducer outcomes are expected to be `NoEvidenceReducedCoverage` for MVP Python indexes.",
    ]
    if db_settings or sql_resources:
        limitations.append(
            "- Declarative database settings and standalone SQL resource facts use closed allowlisted non-secret tokens only, "
            "never inspect connection strings/URLs/credentials/env values, never execute settings modules, and never prove runtime database selection or SQL dialect execution."
        )
    limitations.append("")
    lines.extend(limitations)
    return "\n".join(lines)


def _query_pattern_lines(facts: list[CodeFact]) -> list[str]:
    patterns = [
        fact
        for fact in facts
        if fact.fact_type == "QueryPatternDetected" and _prop(fact, "sqlSourceKind")
    ]
    if not patterns:
        return ["- None found."]
    return [_format_sql_query_pattern(fact) for fact in patterns]


def _format_sql_query_pattern(fact: CodeFact) -> str:
    operation = _prop(fact, "operationName") or "unknown"
    table = _prop(fact, "tableName") or _prop(fact, "tableNames") or "unknown"
    columns = _prop(fact, "columnNames") or _prop(fact, "fieldNames") or "none"
    source = _prop(fact, "sqlSourceKind") or "unknown"
    shape = _prop(fact, "queryShapeHash") or "n/a"
    return f"- `{operation}` on `{table}` columns `{columns}` source `{source}` shape `{shape}` ({fact.evidence_tier}) at `{fact.evidence.file_path}:{fact.evidence.start_line}`"


def _prop(fact: CodeFact, key: str) -> str:
    value = fact.properties.get(key)
    return str(value).strip() if value is not None else ""


def _declarative_setting_lines(settings: list[CodeFact]) -> list[str]:
    ordered = sorted(
        settings,
        key=lambda f: (f.evidence.file_path, f.evidence.start_line, f.contract_element or ""),
    )[:50]
    return [
        f"- `{_prop(fact, 'configurationKey') or 'unknown'}` provider `{_prop(fact, 'providerFamily') or 'unknown'}` "
        f"(token `{_prop(fact, 'providerToken') or 'unknown'}`, module `{_prop(fact, 'module') or '.'}`, "
        f"scope `{_prop(fact, 'scope') or 'unknown'}`, runtimeUseProven=`{_prop(fact, 'runtimeUseProven') or 'false'}`, "
        f"rule `{fact.rule_id}`, {fact.evidence_tier}) at `{fact.evidence.file_path}:{fact.evidence.start_line}`"
        for fact in ordered
    ]


def _sql_resource_lines(resources: list[CodeFact]) -> list[str]:
    ordered = sorted(
        resources,
        key=lambda f: (f.evidence.file_path, f.evidence.start_line, f.contract_element or ""),
    )[:50]
    return [
        f"- `{fact.evidence.file_path}` ownership `{_prop(fact, 'ownershipStatus') or 'unowned'}` "
        f"(`{_prop(fact, 'ownershipBasis') or 'unowned'}`) provider `{_prop(fact, 'resolvedProviderFamily') or 'unknown'}` "
        f"via `{_prop(fact, 'resolvedProviderBasis') or 'unknown'}` (module `{_prop(fact, 'module') or 'unowned'}`, "
        f"runtimeUseProven=`{_prop(fact, 'runtimeUseProven') or 'false'}`, rule `{fact.rule_id}`, {fact.evidence_tier})"
        for fact in ordered
    ]
