from __future__ import annotations

import json
import shutil
import tempfile
from datetime import UTC, datetime
from pathlib import Path
from typing import Callable

from .ast_extractor import extract_python_files
from .config_extractor import extract_config_files
from .constants import EvidenceTiers, FactTypes, RuleIds, ScannerVersions
from .declarative_db_extractor import extract_declarative_database_settings_facts
from .fact_factory import create_fact, evidence
from .git_metadata import read_git_metadata
from .hashes import sha256_hex
from .inventory import PackageRootGap, create_scan_id, discover_inventory, resolve_package_roots, source_snapshot_digest
from .lockfiles import read_lockfiles
from .metadata import read_package_metadata
from .models import CodeFact, FileInventoryItem, ScanManifest, ScanOptions
from .pathing import parse_byte_size
from .report import render_report
from .sql_extractor import extract_sql_files
from .writers import write_facts, write_manifest, write_sqlite


def scan(
    options: ScanOptions,
    *,
    _before_snapshot_verification: Callable[[], None] | None = None,
    _after_manifest_write: Callable[[], None] | None = None,
) -> tuple[ScanManifest, list[CodeFact]]:
    repo = Path(options.repo_path).resolve()
    out = Path(options.output_path).resolve()
    if out == repo or out in repo.parents:
        raise ValueError("Output path cannot be the repository path or one of its parents.")
    if not repo.exists():
        raise FileNotFoundError(f"Repository path does not exist: {repo}")
    git = read_git_metadata(repo)
    inventory = discover_inventory(repo, options)
    repo_identity = git.remote_url or git.repo_name
    snapshot_digest = source_snapshot_digest(inventory)
    scan_id = create_scan_id(
        repo_identity,
        git.commit_sha,
        snapshot_digest,
        options,
        ScannerVersions.TRACE_MAP_PY,
        sha256_hex,
    )
    root_resolution = resolve_package_roots(repo, inventory, read_metadata=not options.no_metadata)
    roots = root_resolution.roots
    base_manifest = ScanManifest(
        scan_id,
        git.repo_name,
        git.remote_url,
        git.branch,
        git.commit_sha,
        ScannerVersions.TRACE_MAP_PY,
        datetime.now(UTC).isoformat(),
        "Level1SemanticAnalysisReduced",
        "FailedOrPartial",
        [],
        [item.relative_path for item in inventory if item.kind == "PythonMetadata"],
        ["python"],
        [],
        _scan_root_relative(repo, git.git_root_path),
        sha256_hex(str(repo), 32),
        sha256_hex(str(Path(git.git_root_path).resolve()), 32),
        snapshot_digest,
    )
    gaps: list[str] = []
    facts: list[CodeFact] = []
    facts.extend(_repo_facts(base_manifest))
    facts.extend(_inventory_facts(base_manifest, inventory, gaps))
    facts.extend(_package_root_gap_facts(base_manifest, root_resolution.gaps, gaps))
    usable = [Path(item.absolute_path) for item in inventory if not item.skipped]
    metadata_files = [path for path in usable if _kind(path, inventory) == "PythonMetadata"]
    lockfile_files = [path for path in usable if _kind(path, inventory) == "PythonLockfile"]
    pyproject_files = [path for path in metadata_files if path.name == "pyproject.toml"]
    config_files = [path for path in usable if _kind(path, inventory) == "ConfigFile"]
    sql_files = [path for path in usable if _kind(path, inventory) == "SqlFile"]
    py_files = [path for path in usable if _kind(path, inventory) in {"PythonSource", "PythonStub"}]
    deps: dict[str, str] = {}
    if not options.no_metadata:
        admitted_includes = {
            Path(item.absolute_path).resolve()
            for item in inventory
            if not item.skipped and item.kind in {"PythonMetadata", "PythonRequirementsInclude"}
        }
        skipped_includes = {
            Path(item.absolute_path).resolve()
            for item in inventory
            if item.skipped and item.kind in {"PythonMetadata", "PythonRequirementsInclude"}
        }
        deps, metadata_facts = read_package_metadata(
            repo,
            base_manifest,
            metadata_files,
            gaps,
            admitted_include_paths=admitted_includes,
            skipped_include_paths=skipped_includes,
        )
        facts.extend(metadata_facts)
        facts.extend(read_lockfiles(repo, base_manifest, lockfile_files, pyproject_files, gaps))
    facts.extend(extract_config_files(repo, base_manifest, config_files, gaps))
    facts.extend(extract_sql_files(repo, base_manifest, sql_files, gaps))
    facts.extend(extract_python_files(repo, base_manifest, py_files, roots, deps, gaps))
    facts.extend(_django_settings_ast_withheld_gaps(base_manifest, inventory))
    db_facts, db_known_gaps = extract_declarative_database_settings_facts(repo, base_manifest, inventory, facts)
    facts.extend(db_facts)
    facts.extend(_gap_facts(base_manifest, gaps))
    # Rule-backed declarative DB gaps already emit python.database.declarative-settings.gap.v1 facts.
    gaps.extend(db_known_gaps)
    # Import gaps already have source-local facts. Summarize once in the manifest.
    if any(f.rule_id == RuleIds.PY_IMPORT_RESOLUTION for f in facts):
        gaps.append("PythonImportResolutionNotAttempted")
    facts = _dedupe_facts(facts)
    has_python_code = bool(py_files) or any(item.kind == "DjangoSettings" for item in inventory)
    analysis_level = "Level3SyntaxAnalysis" if not has_python_code else "Level1SemanticAnalysisReduced"
    build_status = "NotRun" if not has_python_code else "FailedOrPartial"
    manifest = base_manifest.__class__(
        base_manifest.scan_id,
        base_manifest.repo_name,
        base_manifest.remote_url,
        base_manifest.branch,
        base_manifest.commit_sha,
        base_manifest.scanner_version,
        base_manifest.scanned_at,
        analysis_level,
        build_status,
        base_manifest.solutions,
        base_manifest.projects,
        base_manifest.target_frameworks,
        sorted(set(gaps)),
        base_manifest.scan_root_relative_path,
        base_manifest.scan_root_path_hash,
        base_manifest.git_root_hash,
        base_manifest.source_snapshot_digest,
    )
    if _before_snapshot_verification is not None:
        _before_snapshot_verification()
    verified_inventory = discover_inventory(repo, options)
    if verified_inventory != inventory or source_snapshot_digest(verified_inventory) != snapshot_digest:
        raise RuntimeError("SourceSnapshotChangedDuringScan")
    _write_outputs(out, manifest, facts, gaps, _after_manifest_write)
    return manifest, facts


def make_options(repo: str, out: str, project: list[str] | None = None, include: list[str] | None = None, exclude: list[str] | None = None, max_file_byte_size: str | int | None = None, no_metadata: bool = False) -> ScanOptions:
    return ScanOptions(repo, out, project or [], include or [], exclude or [], parse_byte_size(max_file_byte_size), no_metadata)


def _write_outputs(
    out: Path,
    manifest: ScanManifest,
    facts: list[CodeFact],
    gaps: list[str],
    after_manifest_write: Callable[[], None] | None = None,
) -> None:
    if out.exists() and not _can_replace_output_directory(out):
        raise ValueError(f"Output path already exists and is not a TraceMap output directory: {out}")
    out.parent.mkdir(parents=True, exist_ok=True)
    staging = Path(tempfile.mkdtemp(prefix=f".tracemap-{out.name}-", dir=out.parent))
    previous = staging.with_name(staging.name + ".previous")
    previous_moved = False
    try:
        (staging / "logs").mkdir(parents=True, exist_ok=True)
        write_manifest(staging / "scan-manifest.json", manifest)
        if after_manifest_write is not None:
            after_manifest_write()
        write_facts(staging / "facts.ndjson", facts)
        write_sqlite(staging / "index.sqlite", manifest, facts)
        (staging / "report.md").write_text(render_report(manifest, facts), encoding="utf-8")
        (staging / "logs" / "analyzer.log").write_text("\n".join(gaps) + ("\n" if gaps else ""), encoding="utf-8")
        if out.exists():
            out.replace(previous)
            previous_moved = True
        try:
            staging.replace(out)
        except Exception:
            if previous_moved and not out.exists():
                previous.replace(out)
                previous_moved = False
            raise
        if previous_moved:
            shutil.rmtree(previous)
            previous_moved = False
    finally:
        if staging.exists():
            shutil.rmtree(staging)
        if previous_moved and previous.exists() and not out.exists():
            previous.replace(out)


def _can_replace_output_directory(out: Path) -> bool:
    if not out.is_dir():
        return False
    children = list(out.iterdir())
    if not children:
        return True
    required = {"scan-manifest.json", "facts.ndjson", "index.sqlite", "report.md"}
    return required.issubset({child.name for child in children})


def _repo_facts(manifest: ScanManifest) -> list[CodeFact]:
    span = evidence(".", 1, 1, "PythonRepoExtractor", ScannerVersions.REPO)
    return [
        create_fact(manifest, FactTypes.REPO_SCANNED, RuleIds.REPO_MANIFEST, EvidenceTiers.TIER2, span, target_symbol=manifest.repo_name, properties={"repoName": manifest.repo_name, "commitSha": manifest.commit_sha}),
        create_fact(manifest, FactTypes.BUILD_STATUS, RuleIds.REPO_MANIFEST, EvidenceTiers.TIER2, span, target_symbol=manifest.repo_name, properties={"analysisLevel": manifest.analysis_level, "buildStatus": manifest.build_status}),
    ]


def _inventory_facts(manifest: ScanManifest, inventory: list[FileInventoryItem], gaps: list[str]) -> list[CodeFact]:
    facts: list[CodeFact] = []
    for item in inventory:
        props: dict[str, object] = {
            "path": item.relative_path,
            "kind": item.kind,
            "skipped": str(item.skipped).lower(),
        }
        if item.kind == "DjangoSettings":
            props["sizeBytesRedacted"] = "true"
        else:
            props["sizeBytes"] = item.size_bytes
        facts.append(
            create_fact(
                manifest,
                FactTypes.FILE_INVENTORIED,
                RuleIds.FILE_INVENTORY,
                EvidenceTiers.TIER2,
                evidence(item.relative_path, 1, 1, "PythonInventoryExtractor", ScannerVersions.INVENTORY),
                target_symbol=item.relative_path,
                contract_element=item.relative_path,
                properties=props,
            )
        )
        if item.skipped:
            gaps.append(f"FileSkippedMaxSize: {item.relative_path}")
    return facts


def _django_settings_ast_withheld_gaps(
    manifest: ScanManifest,
    inventory: list[FileInventoryItem],
) -> list[CodeFact]:
    """Record explicit Tier4Unknown coverage gaps for Django settings files withheld from generic Python AST."""
    facts: list[CodeFact] = []
    for item in inventory:
        if item.kind != "DjangoSettings" or item.skipped:
            continue
        facts.append(
            create_fact(
                manifest,
                FactTypes.ANALYSIS_GAP,
                RuleIds.PY_BOUNDARY,
                EvidenceTiers.TIER4,
                evidence(item.relative_path, 1, 1, "PythonAstExtractor", ScannerVersions.AST),
                target_symbol=item.relative_path,
                contract_element="django-settings-ast-withheld",
                properties={
                    "gapKind": "django-settings-ast-withheld",
                    "reason": "Secret-bearing Django settings module excluded from generic Python AST extraction to preserve secret-safety.",
                },
            )
        )
    return facts


def _package_root_gap_facts(
    manifest: ScanManifest,
    root_gaps: tuple[PackageRootGap, ...],
    gaps: list[str],
) -> list[CodeFact]:
    facts: list[CodeFact] = []
    for root_gap in root_gaps:
        summary = f"{root_gap.gap_kind}: {root_gap.file_path} ({root_gap.reason})"
        gaps.append(summary)
        props: dict[str, object | None] = {
            "gapKind": root_gap.gap_kind,
            "reason": root_gap.reason,
        }
        if root_gap.candidate_roots:
            props["candidateRoots"] = ";".join(root_gap.candidate_roots)
        if root_gap.package_path:
            props["packagePath"] = root_gap.package_path
        facts.append(
            create_fact(
                manifest,
                FactTypes.ANALYSIS_GAP,
                RuleIds.PY_BOUNDARY,
                EvidenceTiers.TIER4,
                evidence(root_gap.file_path, 1, 1, "PythonInventoryExtractor", ScannerVersions.INVENTORY),
                target_symbol=root_gap.file_path,
                properties=props,
            )
        )
    return facts


def _gap_facts(manifest: ScanManifest, gaps: list[str]) -> list[CodeFact]:
    result = []
    for index, gap in enumerate(sorted(set(gaps)), start=1):
        result.append(
            create_fact(
                manifest,
                FactTypes.ANALYSIS_GAP,
                RuleIds.REPO_MANIFEST,
                EvidenceTiers.TIER4,
                evidence(".", index, index, "PythonGapCollector", ScannerVersions.REPO),
                target_symbol="analysis-gap",
                properties={"gapKind": gap.split(":", 1)[0], "messageHash": sha256_hex(gap, 32)},
            )
        )
    return result


def _kind(path: Path, inventory: list[FileInventoryItem]) -> str:
    resolved = str(path.resolve())
    for item in inventory:
        if item.absolute_path == resolved:
            return item.kind
    return ""


def _scan_root_relative(repo: Path, git_root: str) -> str:
    try:
        return str(repo.resolve().relative_to(Path(git_root).resolve())).replace("\\", "/") or "."
    except ValueError:
        return "."


def _dedupe_facts(facts: list[CodeFact]) -> list[CodeFact]:
    by_id: dict[str, CodeFact] = {}
    for fact in facts:
        by_id.setdefault(fact.fact_id, fact)
    return [by_id[fact_id] for fact_id in sorted(by_id)]
