from __future__ import annotations

from pathlib import Path
import hashlib
import json
import re

from .models import FileInventoryItem, ScanOptions
from .pathing import matches_any, relative_to

_INCLUDE_TARGET_RE = re.compile(r"^(?:-r|--requirement|-c|--constraint)(?:=|\s+)(?P<target>.+)$")
_MAX_INCLUDE_DISCOVERY_DEPTH = 16
_MAX_INCLUDE_DISCOVERY_FILES = 128

EXCLUDED_DIRS = {
    ".git",
    ".mypy_cache",
    ".pytest_cache",
    ".ruff_cache",
    "__pycache__",
    ".venv",
    "venv",
    "env",
    "site-packages",
    "build",
    "dist",
    "node_modules",
}

CONFIG_EXTENSIONS = {".env", ".ini", ".cfg", ".toml", ".yaml", ".yml", ".json"}
SQL_EXTENSIONS = {".sql"}
METADATA_NAMES = {"pyproject.toml", "setup.cfg", "setup.py", "Pipfile"}
LOCKFILE_NAMES = {"uv.lock", "poetry.lock"}


def discover_inventory(repo: Path, options: ScanOptions) -> list[FileInventoryItem]:
    repo = repo.resolve()
    output = Path(options.output_path).resolve()
    items: list[FileInventoryItem] = []
    roots = _scope_roots(repo, options.project_paths)
    for root in roots:
        try:
            root.relative_to(repo)
        except ValueError:
            continue
        if not root.exists():
            continue
        if root.is_file():
            candidates = [root]
        else:
            candidates = [path for path in root.rglob("*") if path.is_file()]
        for path in candidates:
            resolved = path.resolve()
            if output == resolved or output in resolved.parents:
                continue
            try:
                rel = relative_to(resolved, repo)
            except ValueError:
                continue
            if _excluded(resolved, repo):
                continue
            if options.include_globs and not matches_any(rel, options.include_globs):
                continue
            if options.exclude_globs and matches_any(rel, options.exclude_globs):
                continue
            kind = classify(path)
            if not kind:
                continue
            size = path.stat().st_size
            items.append(FileInventoryItem(rel, str(resolved), kind, size, size > options.max_file_byte_size))
    by_rel = {item.relative_path: item for item in items}
    if not options.no_metadata:
        _discover_requirements_include_targets(repo, output, options, roots, by_rel)
    return sorted(by_rel.values(), key=lambda item: item.relative_path)


def _discover_requirements_include_targets(
    repo: Path,
    output: Path,
    options: ScanOptions,
    roots: list[Path],
    by_rel: dict[str, FileInventoryItem],
) -> None:
    """Discover repo-local -r/-c requirements include targets into the verified source inventory."""
    resolved_roots = [root.resolve() for root in roots]
    queue: list[tuple[Path, int]] = [
        (Path(item.absolute_path), 0)
        for item in sorted(by_rel.values(), key=lambda value: value.relative_path)
        if not item.skipped
        and item.kind == "PythonMetadata"
        and Path(item.absolute_path).name.startswith("requirements")
        and Path(item.absolute_path).suffix == ".txt"
    ]
    seen_paths: set[Path] = set()
    discovered_includes = 0
    while queue:
        current, depth = queue.pop(0)
        if current in seen_paths or depth >= _MAX_INCLUDE_DISCOVERY_DEPTH:
            continue
        seen_paths.add(current)
        try:
            text = current.read_text(encoding="utf-8-sig")
        except (OSError, UnicodeDecodeError):
            continue
        for raw_target in _extract_raw_include_targets(text):
            if discovered_includes >= _MAX_INCLUDE_DISCOVERY_FILES:
                return
            if not raw_target or "://" in raw_target or raw_target.startswith(("/", "~")):
                continue
            candidate = (current.parent / raw_target).resolve()
            if not candidate.is_file():
                continue
            if output == candidate or output in candidate.parents:
                continue
            try:
                rel = relative_to(candidate, repo)
            except ValueError:
                continue
            if not any(candidate == root or root in candidate.parents for root in resolved_roots):
                continue
            if _excluded(candidate, repo):
                continue
            if options.include_globs and not matches_any(rel, options.include_globs):
                continue
            if options.exclude_globs and matches_any(rel, options.exclude_globs):
                continue
            if rel not in by_rel:
                discovered_includes += 1
                size = candidate.stat().st_size
                skipped = size > options.max_file_byte_size
                by_rel[rel] = FileInventoryItem(rel, str(candidate), "PythonRequirementsInclude", size, skipped)
                if not skipped:
                    queue.append((candidate, depth + 1))
            elif not by_rel[rel].skipped:
                queue.append((candidate, depth + 1))


def _extract_raw_include_targets(text: str) -> list[str]:
    targets: list[str] = []
    raw_lines = text.splitlines()
    idx = 0
    total = len(raw_lines)
    while idx < total:
        segments: list[str] = []
        while idx < total:
            raw = raw_lines[idx]
            stripped_lead = raw.lstrip()
            if not segments and (not stripped_lead or stripped_lead.startswith("#")):
                idx += 1
                break
            uncommented = re.sub(r"(?:^|\s+)#.*$", "", raw)
            continued = uncommented.endswith("\\") and ((len(uncommented) - len(uncommented.rstrip("\\"))) % 2 == 1)
            piece = uncommented[:-1] if continued else uncommented
            if piece.strip():
                segments.append(piece.strip())
            idx += 1
            if not continued:
                break
        if segments:
            logical = " ".join(segments)
            match = _INCLUDE_TARGET_RE.match(logical)
            if match:
                targets.append(match.group("target").strip().strip('"').strip("'"))
    return targets


def classify(path: Path) -> str | None:
    name = path.name
    suffix = path.suffix.lower()
    if suffix == ".py":
        return "PythonSource"
    if suffix == ".pyi":
        return "PythonStub"
    if name in LOCKFILE_NAMES:
        return "PythonLockfile"
    if name in METADATA_NAMES or name.startswith("requirements") and name.endswith(".txt"):
        return "PythonMetadata"
    if suffix in SQL_EXTENSIONS:
        return "SqlFile"
    if suffix in CONFIG_EXTENSIONS or name == ".env":
        return "ConfigFile"
    return None


def source_snapshot_digest(inventory: list[FileInventoryItem]) -> str:
    digest = hashlib.sha256()
    digest.update(b"scan-truth-source-snapshot/v1\0")
    for item in sorted(inventory, key=lambda value: value.relative_path):
        if item.skipped:
            byte_length = item.size_bytes
            content_hash = "skipped-before-analysis"
        else:
            content_digest = hashlib.sha256()
            byte_length = 0
            with Path(item.absolute_path).open("rb") as stream:
                while chunk := stream.read(1024 * 1024):
                    byte_length += len(chunk)
                    content_digest.update(chunk)
            content_hash = content_digest.hexdigest()
        for value in (item.relative_path, item.kind, str(byte_length), content_hash):
            digest.update(value.encode("utf-8"))
            digest.update(b"\0")
    return digest.hexdigest()


def create_scan_id(
    repo_identity: str,
    commit_sha: str,
    source_digest: str,
    options: ScanOptions,
    scanner_version: str,
    hash_fn,
) -> str:
    option_signature = json.dumps(
        {
            "excludeGlobs": sorted(options.exclude_globs),
            "includeGlobs": sorted(options.include_globs),
            "maxFileByteSize": options.max_file_byte_size,
            "noMetadata": options.no_metadata,
            "projectPaths": sorted(options.project_paths),
        },
        ensure_ascii=False,
        separators=(",", ":"),
        sort_keys=True,
    )
    return "scan-" + hash_fn(
        f"{repo_identity}|{commit_sha}|{source_digest}|{option_signature}|{scanner_version}",
        20,
    )


def package_roots(repo: Path, inventory: list[FileInventoryItem]) -> list[Path]:
    repo_resolved = repo.resolve()
    init_dirs: set[Path] = set()
    manifest_dirs: set[Path] = set()
    for item in inventory:
        path = (repo_resolved / item.relative_path).resolve()
        if path.name == "__init__.py":
            init_dirs.add(path.parent)
        elif path.name in {"pyproject.toml", "setup.py", "setup.cfg"}:
            manifest_dirs.add(path.parent)

    established_roots: set[Path] = set()
    src = (repo_resolved / "src").resolve()
    if src.is_dir() and src not in init_dirs:
        established_roots.add(src)
    for manifest_dir in manifest_dirs:
        sub_src = (manifest_dir / "src").resolve()
        if sub_src.is_dir() and sub_src not in init_dirs:
            established_roots.add(sub_src)

    roots: set[Path] = set(established_roots)
    for pkg_dir in init_dirs:
        top_pkg = pkg_dir
        while top_pkg != repo_resolved and top_pkg.parent in init_dirs:
            top_pkg = top_pkg.parent
        candidate = top_pkg.parent if top_pkg != repo_resolved else repo_resolved
        # Preserve PEP 420 namespace prefixes beneath an already-established source root.
        if any(root == candidate or root in candidate.parents for root in established_roots):
            continue
        roots.add(candidate)

    return sorted(roots or {repo_resolved}, key=lambda p: str(p))


def module_name(path: Path, repo: Path, roots: list[Path]) -> str:
    resolved = path.resolve()
    repo_resolved = repo.resolve()
    for root in sorted(roots, key=lambda p: (len(p.parts), str(p)), reverse=True):
        try:
            rel = resolved.relative_to(root)
        except ValueError:
            continue
        parts = list(rel.with_suffix("").parts)
        if parts and parts[-1] == "__init__":
            parts = parts[:-1]
        if parts:
            return ".".join(parts)
        return "__init__"
    rel = resolved.relative_to(repo_resolved).with_suffix("")
    parts = [part for part in rel.parts if part != "__init__"]
    return ".".join(parts) if parts else "__init__"


def _scope_roots(repo: Path, project_paths: list[str]) -> list[Path]:
    if not project_paths:
        return [repo]
    roots = []
    for value in project_paths:
        path = Path(value)
        if not path.is_absolute():
            path = repo / path
        roots.append(path.resolve())
    return roots


def _excluded(path: Path, repo: Path) -> bool:
    try:
        rel_parts = path.relative_to(repo).parts
    except ValueError:
        return True
    return any(part in EXCLUDED_DIRS for part in rel_parts)
