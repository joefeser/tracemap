from __future__ import annotations

from pathlib import Path
import hashlib
import json

from .models import FileInventoryItem, ScanOptions
from .pathing import matches_any, relative_to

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
    return sorted({item.relative_path: item for item in items}.values(), key=lambda item: item.relative_path)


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
        elif manifest_dir not in init_dirs:
            established_roots.add(manifest_dir)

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
