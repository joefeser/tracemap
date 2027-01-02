from __future__ import annotations

import configparser
from dataclasses import dataclass, field
import fnmatch
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import tomllib

from .declarative_db_extractor import (
    django_settings_snapshot_projection,
    is_django_database_settings_file,
    is_django_settings_filename,
    is_ownership_path,
)
from .models import FileInventoryItem, ScanOptions
from .pathing import matches_any, relative_to

_INCLUDE_TARGET_RE = re.compile(r"^(?:-r|--requirement|-c|--constraint)(?:=|\s+)(?P<target>.+)$")
_MAX_INCLUDE_DISCOVERY_DEPTH = 16
_MAX_INCLUDE_DISCOVERY_FILES = 128
_MAX_STATIC_MANIFEST_BYTES = 2 * 1024 * 1024
_DOTTED_PACKAGE_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*$")
_WINDOWS_DRIVE_RE = re.compile(r"^[A-Za-z]:[\\/]")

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

CONFIG_EXTENSIONS = {".ini", ".cfg", ".toml", ".yaml", ".yml", ".json"}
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
            skipped = size > options.max_file_byte_size
            if kind == "PythonSource":
                if skipped and is_django_settings_filename(rel):
                    kind = "DjangoSettings"
                elif not skipped and is_django_database_settings_file(resolved, rel):
                    kind = "DjangoSettings"
            items.append(FileInventoryItem(rel, str(resolved), kind, size, skipped))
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
    lower_name = name.lower()
    suffix = path.suffix.lower()
    # Secret-safety boundary (#1031): .env files are never inventoried, parsed, or hashed.
    if lower_name == ".env" or lower_name.startswith(".env.") or suffix == ".env":
        return None
    if is_ownership_path(name):
        return "SqlOwnership"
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
    if suffix in CONFIG_EXTENSIONS:
        return "ConfigFile"
    return None


def source_snapshot_digest(inventory: list[FileInventoryItem]) -> str:
    digest = hashlib.sha256()
    digest.update(b"scan-truth-source-snapshot/v1\0")
    for item in sorted(inventory, key=lambda value: value.relative_path):
        if item.kind == "DjangoSettings":
            if item.skipped:
                values = (item.relative_path, item.kind, "skipped-before-analysis")
            else:
                try:
                    text = Path(item.absolute_path).read_text(encoding="utf-8-sig")
                    projection = django_settings_snapshot_projection(item.relative_path, text)
                    proj_hash = hashlib.sha256(projection.encode("utf-8")).hexdigest()
                except (OSError, UnicodeDecodeError):
                    proj_hash = "unreadable-django-settings"
                values = (item.relative_path, item.kind, "secret-safe-projection", proj_hash)
            for value in values:
                digest.update(value.encode("utf-8"))
                digest.update(b"\0")
            continue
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


@dataclass(frozen=True)
class PackageRootGap:
    file_path: str
    gap_kind: str
    reason: str
    candidate_roots: tuple[str, ...] = ()
    package_path: str | None = None


@dataclass(frozen=True)
class PackageRootResolution:
    roots: list[Path]
    declared_roots: frozenset[Path]
    gaps: tuple[PackageRootGap, ...]


@dataclass(frozen=True)
class _FindSpec:
    root_dir: Path
    namespaces: bool
    include: tuple[str, ...]
    exclude: tuple[str, ...]
    manifest_rel: str
    source: str


@dataclass
class _ToolRootDecl:
    manifest_rel: str
    source: str
    default_roots: set[Path] = field(default_factory=set)
    custom_roots: set[Path] = field(default_factory=set)
    explicit_packages: set[tuple[Path, str]] = field(default_factory=set)
    find_specs: list[_FindSpec] = field(default_factory=list)


@dataclass
class _ManifestRootContext:
    manifest_dir: Path
    decls: list[_ToolRootDecl] = field(default_factory=list)
    has_setup_py: bool = False
    metadata_skipped_or_failed: bool = False
    has_default_root_conflict: bool = False
    conflicting_default_roots: set[Path] = field(default_factory=set)

    def has_static_layout_declarations(self) -> bool:
        return any(
            decl.default_roots or decl.custom_roots or decl.explicit_packages or decl.find_specs
            for decl in self.decls
        )


def package_roots(
    repo: Path,
    inventory: list[FileInventoryItem],
    *,
    read_metadata: bool = True,
) -> list[Path]:
    return resolve_package_roots(repo, inventory, read_metadata=read_metadata).roots


def resolve_package_roots(
    repo: Path,
    inventory: list[FileInventoryItem],
    *,
    read_metadata: bool = True,
) -> PackageRootResolution:
    repo_resolved = repo.resolve()
    init_dirs: set[Path] = set()
    manifest_items_by_dir: dict[Path, dict[str, FileInventoryItem]] = {}
    for item in inventory:
        path = (repo_resolved / item.relative_path).resolve()
        if path.name == "__init__.py":
            init_dirs.add(path.parent)
        elif path.name in {"pyproject.toml", "setup.py", "setup.cfg"}:
            manifest_items_by_dir.setdefault(path.parent, {})[path.name] = item

    manifest_dirs = set(manifest_items_by_dir)
    gaps: list[PackageRootGap] = []
    manifest_contexts: dict[Path, _ManifestRootContext] = {}

    for manifest_dir in sorted(manifest_dirs, key=lambda p: str(p)):
        ctx = _ManifestRootContext(manifest_dir=manifest_dir)
        items_here = manifest_items_by_dir[manifest_dir]
        ctx.has_setup_py = "setup.py" in items_here
        if read_metadata:
            pyproject_item = items_here.get("pyproject.toml")
            if pyproject_item is not None:
                if pyproject_item.skipped:
                    ctx.metadata_skipped_or_failed = True
                else:
                    _parse_pyproject_root_metadata(
                        repo_resolved,
                        manifest_dir,
                        pyproject_item,
                        init_dirs,
                        ctx,
                        gaps,
                    )
            setup_cfg_item = items_here.get("setup.cfg")
            if setup_cfg_item is not None:
                if setup_cfg_item.skipped:
                    ctx.metadata_skipped_or_failed = True
                else:
                    _parse_setup_cfg_root_metadata(
                        repo_resolved,
                        manifest_dir,
                        setup_cfg_item,
                        init_dirs,
                        ctx,
                        gaps,
                    )

        all_default_roots: set[Path] = set()
        for decl in ctx.decls:
            all_default_roots.update(decl.default_roots)
        if len(all_default_roots) > 1:
            ctx.has_default_root_conflict = True
            ctx.conflicting_default_roots.update(all_default_roots)
            manifest_rel = _preferred_manifest_rel(items_here, repo_resolved)
            gaps.append(
                PackageRootGap(
                    file_path=manifest_rel,
                    gap_kind="PythonConflictingPackageRoot",
                    reason="conflicting-default-source-roots",
                    candidate_roots=tuple(sorted(_rel_dir(r, repo_resolved) for r in all_default_roots)),
                )
            )
        manifest_contexts[manifest_dir] = ctx

    # Established src/ roots (conventional unless manifest explicitly overrides with a different default root).
    conventional_src_roots: dict[Path | None, Path] = {}
    repo_src = (repo_resolved / "src").resolve()
    if repo_src.is_dir() and repo_src not in init_dirs:
        repo_ctx = manifest_contexts.get(repo_resolved)
        if repo_ctx is None or not _overrides_conventional_src(repo_ctx, repo_src):
            conventional_src_roots[repo_resolved if repo_resolved in manifest_dirs else None] = repo_src
    for manifest_dir, ctx in manifest_contexts.items():
        sub_src = (manifest_dir / "src").resolve()
        if sub_src.is_dir() and sub_src not in init_dirs and not _overrides_conventional_src(ctx, sub_src):
            conventional_src_roots[manifest_dir] = sub_src

    declared_roots: set[Path] = set()
    roots: set[Path] = set(conventional_src_roots.values())
    for ctx in manifest_contexts.values():
        if not ctx.has_default_root_conflict:
            for decl in ctx.decls:
                declared_roots.update(decl.default_roots)
                declared_roots.update(decl.custom_roots)
        else:
            for decl in ctx.decls:
                declared_roots.update(r for r in decl.custom_roots if r not in ctx.conflicting_default_roots)
    roots.update(declared_roots)

    # Group init_dirs by their top contiguous package directory within their nearest enclosing manifest scope.
    top_pkgs: dict[Path, list[Path]] = {}
    for pkg_dir in sorted(init_dirs, key=lambda p: str(p)):
        owner_manifest = _nearest_enclosing_dir(pkg_dir, manifest_dirs)
        scope_limit = owner_manifest or repo_resolved
        top_pkg = pkg_dir
        while top_pkg != scope_limit and top_pkg != repo_resolved and top_pkg.parent in init_dirs:
            top_pkg = top_pkg.parent
        top_pkgs.setdefault(top_pkg, []).append(pkg_dir)

    for top_pkg in sorted(top_pkgs, key=lambda p: str(p)):
        pkg_subtree = top_pkgs[top_pkg]
        if top_pkg == repo_resolved:
            roots.add(repo_resolved)
            continue
        owner_manifest = _nearest_enclosing_dir(top_pkg, manifest_dirs)
        scope_root = owner_manifest or repo_resolved
        candidate = top_pkg.parent
        ctx = manifest_contexts.get(owner_manifest) if owner_manifest is not None else None

        claiming_roots: set[Path] = set()
        non_namespace_find_contradiction = False
        if ctx is not None:
            claiming_roots = _claiming_roots_for_package(ctx, top_pkg, pkg_subtree)
            if len(claiming_roots) == 1:
                only_root = next(iter(claiming_roots))
                if only_root != candidate:
                    non_namespace_find_contradiction = _has_non_namespace_find_contradiction(
                        ctx, only_root, top_pkg, pkg_subtree
                    )

        if len(claiming_roots) > 1 or non_namespace_find_contradiction:
            conflict_roots = set(claiming_roots)
            if non_namespace_find_contradiction:
                conflict_roots.add(candidate)
            gaps.append(
                PackageRootGap(
                    file_path=_rel_file(top_pkg / "__init__.py", repo_resolved),
                    gap_kind="PythonConflictingPackageRoot",
                    reason="conflicting-static-package-root-declarations",
                    candidate_roots=tuple(sorted(_rel_dir(r, repo_resolved) for r in conflict_roots)),
                    package_path=_rel_dir(top_pkg, repo_resolved),
                )
            )
            roots.add(candidate)
            continue

        if len(claiming_roots) == 1:
            chosen_root = next(iter(claiming_roots))
            roots.add(chosen_root)
            declared_roots.add(chosen_root)
            continue

        # No static metadata claimed this package. Check conventional src/ within this manifest scope.
        scope_src = conventional_src_roots.get(owner_manifest)
        if scope_src is not None and (scope_src == candidate or scope_src in candidate.parents):
            continue

        # Regular top-level package directly under the nearest enclosing manifest (or repo root).
        if candidate == scope_root:
            roots.add(candidate)
            continue

        # Nested __init__.py directory below manifest/repo root with no positive packaging evidence:
        # cannot distinguish a flat PEP 420 namespace package from an undeclared custom source root.
        if not read_metadata:
            reason = "metadata-disabled-package-root-unproven"
        elif ctx is not None and ctx.metadata_skipped_or_failed:
            reason = "skipped-or-unparseable-metadata-package-root-unproven"
        elif ctx is not None and ctx.has_setup_py and not ctx.has_static_layout_declarations():
            reason = "dynamic-setup-py-package-root-unproven"
        else:
            reason = "insufficient-packaging-evidence-for-nested-package"
        gaps.append(
            PackageRootGap(
                file_path=_rel_file(top_pkg / "__init__.py", repo_resolved),
                gap_kind="PythonAmbiguousPackageRoot",
                reason=reason,
                candidate_roots=tuple(sorted({_rel_dir(scope_root, repo_resolved), _rel_dir(candidate, repo_resolved)})),
                package_path=_rel_dir(top_pkg, repo_resolved),
            )
        )
        roots.add(candidate)

    # Deduplicate gaps deterministically.
    unique_gaps = tuple(
        sorted(
            set(gaps),
            key=lambda g: (g.file_path, g.gap_kind, g.reason, g.package_path or "", g.candidate_roots),
        )
    )
    return PackageRootResolution(
        roots=sorted(roots or {repo_resolved}, key=lambda p: str(p)),
        declared_roots=frozenset(declared_roots),
        gaps=unique_gaps,
    )


def _overrides_conventional_src(ctx: _ManifestRootContext, src_dir: Path) -> bool:
    if ctx.has_default_root_conflict:
        return False
    default_roots = {r for decl in ctx.decls for r in decl.default_roots}
    return bool(default_roots) and src_dir not in default_roots


def _nearest_enclosing_dir(path: Path, candidates: set[Path]) -> Path | None:
    best: Path | None = None
    best_depth = -1
    for candidate in candidates:
        if path == candidate or candidate in path.parents:
            depth = len(candidate.parts)
            if depth > best_depth:
                best = candidate
                best_depth = depth
    return best


def _claiming_roots_for_package(
    ctx: _ManifestRootContext,
    top_pkg: Path,
    pkg_subtree: list[Path],
) -> set[Path]:
    claiming: set[Path] = set()
    for decl in ctx.decls:
        for root_dir in decl.default_roots:
            if root_dir in top_pkg.parents:
                claiming.add(root_dir)
        for root_dir in decl.custom_roots:
            if root_dir in top_pkg.parents:
                claiming.add(root_dir)
        for root_dir, pkg_name in decl.explicit_packages:
            if root_dir not in top_pkg.parents:
                continue
            top_dotted = _dotted_relative(top_pkg, root_dir)
            if top_dotted == pkg_name or top_dotted.startswith(pkg_name + ".") or pkg_name.startswith(top_dotted + "."):
                claiming.add(root_dir)
        for spec in decl.find_specs:
            if spec.root_dir not in top_pkg.parents:
                continue
            if not spec.namespaces and spec.root_dir != top_pkg.parent:
                continue
            if any(_matches_find_spec(_dotted_relative(pkg_dir, spec.root_dir), spec) for pkg_dir in pkg_subtree):
                claiming.add(spec.root_dir)
    return claiming


def _has_non_namespace_find_contradiction(
    ctx: _ManifestRootContext,
    chosen_root: Path,
    top_pkg: Path,
    pkg_subtree: list[Path],
) -> bool:
    for decl in ctx.decls:
        for spec in decl.find_specs:
            if spec.root_dir == chosen_root and not spec.namespaces and spec.root_dir != top_pkg.parent:
                if any(_matches_find_spec(_dotted_relative(pkg_dir, spec.root_dir), spec) for pkg_dir in pkg_subtree):
                    return True
    return False


def _matches_find_spec(dotted: str, spec: _FindSpec) -> bool:
    if not dotted:
        return False
    included = any(fnmatch.fnmatchcase(dotted, pat) for pat in spec.include)
    if not included:
        return False
    excluded = any(fnmatch.fnmatchcase(dotted, pat) for pat in spec.exclude)
    return not excluded


def _dotted_relative(path: Path, root: Path) -> str:
    return ".".join(path.relative_to(root).parts)


def _rel_dir(path: Path, repo_resolved: Path) -> str:
    rel = str(path.relative_to(repo_resolved)).replace("\\", "/")
    return rel or "."


def _rel_file(path: Path, repo_resolved: Path) -> str:
    return str(path.relative_to(repo_resolved)).replace("\\", "/")


def _preferred_manifest_rel(items_here: dict[str, FileInventoryItem], repo_resolved: Path) -> str:
    for name in ("pyproject.toml", "setup.cfg", "setup.py"):
        if name in items_here:
            return items_here[name].relative_path
    return "."


def _read_bounded_manifest_text(item: FileInventoryItem, repo_resolved: Path) -> str | None:
    path = (repo_resolved / item.relative_path).resolve()
    try:
        rel_parts = path.relative_to(repo_resolved).parts
    except ValueError:
        return None
    if not rel_parts:
        return None
    if hasattr(os, "O_NOFOLLOW") and hasattr(os, "open"):
        dir_fd: int | None = None
        try:
            dir_flags = os.O_RDONLY | getattr(os, "O_DIRECTORY", 0)
            dir_fd = os.open(str(repo_resolved), dir_flags)
            for part in rel_parts[:-1]:
                next_fd = os.open(part, dir_flags | os.O_NOFOLLOW, dir_fd=dir_fd)
                os.close(dir_fd)
                dir_fd = next_fd
            file_fd = os.open(rel_parts[-1], os.O_RDONLY | os.O_NOFOLLOW, dir_fd=dir_fd)
            try:
                st = os.fstat(file_fd)
                if not stat.S_ISREG(st.st_mode) or st.st_size > _MAX_STATIC_MANIFEST_BYTES:
                    return None
                with os.fdopen(file_fd, "rb") as stream:
                    file_fd = -1
                    raw = stream.read(_MAX_STATIC_MANIFEST_BYTES + 1)
                if len(raw) > _MAX_STATIC_MANIFEST_BYTES:
                    return None
                return raw.decode("utf-8-sig")
            finally:
                if file_fd >= 0:
                    os.close(file_fd)
        except (OSError, UnicodeDecodeError):
            return None
        finally:
            if dir_fd is not None:
                os.close(dir_fd)
    try:
        raw = path.read_bytes()
        if len(raw) > _MAX_STATIC_MANIFEST_BYTES:
            return None
        return raw.decode("utf-8-sig")
    except (OSError, UnicodeDecodeError):
        return None


def _resolve_declared_dir(
    manifest_dir: Path,
    raw_value: str,
    repo_resolved: Path,
    init_dirs: set[Path],
    manifest_rel: str,
    gaps: list[PackageRootGap],
    *,
    allow_empty_as_dot: bool = False,
) -> Path | None:
    cleaned = raw_value.strip()
    if not cleaned:
        if not allow_empty_as_dot:
            gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
            return None
        cleaned = "."
    if "\x00" in cleaned or "://" in cleaned or cleaned.startswith(("/", "~", "\\")) or _WINDOWS_DRIVE_RE.match(cleaned):
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "declared-root-escapes-repo"))
        return None
    normalized = cleaned.replace("\\", "/")
    candidate = (manifest_dir / normalized).resolve()
    try:
        rel_parts = candidate.relative_to(repo_resolved).parts
    except ValueError:
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "declared-root-escapes-repo"))
        return None
    if any(part in EXCLUDED_DIRS for part in rel_parts):
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "declared-root-excluded"))
        return None
    if not candidate.is_dir():
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "declared-root-missing"))
        return None
    if candidate in init_dirs:
        gaps.append(
            PackageRootGap(
                manifest_rel,
                "PythonConflictingPackageRoot",
                "declared-root-is-package",
                candidate_roots=(_rel_dir(candidate, repo_resolved),),
            )
        )
        return None
    return candidate


def _parse_package_dir_mapping(
    entries: list[tuple[str, str]],
    manifest_dir: Path,
    repo_resolved: Path,
    init_dirs: set[Path],
    manifest_rel: str,
    decl: _ToolRootDecl,
    gaps: list[PackageRootGap],
) -> Path | None:
    default_root: Path | None = None
    for raw_key, raw_val in entries:
        key = raw_key.strip()
        if key == "":
            resolved = _resolve_declared_dir(
                manifest_dir,
                raw_val,
                repo_resolved,
                init_dirs,
                manifest_rel,
                gaps,
                allow_empty_as_dot=True,
            )
            if resolved is not None:
                decl.default_roots.add(resolved)
                default_root = resolved
            continue
        if not _DOTTED_PACKAGE_RE.fullmatch(key):
            gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
            continue
        target_dir = _resolve_declared_dir(
            manifest_dir,
            raw_val,
            repo_resolved,
            set(),  # target_dir for a named package is expected to be a package directory (often in init_dirs)
            manifest_rel,
            gaps,
            allow_empty_as_dot=False,
        )
        if target_dir is None:
            continue
        pkg_parts = tuple(key.split("."))
        try:
            rel_parts = target_dir.relative_to(manifest_dir).parts
        except ValueError:
            gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "non-identity-package-dir-mapping"))
            continue
        if len(rel_parts) >= len(pkg_parts) and rel_parts[-len(pkg_parts) :] == pkg_parts:
            prefix_parts = rel_parts[: len(rel_parts) - len(pkg_parts)]
            prefix_dir = (manifest_dir.joinpath(*prefix_parts) if prefix_parts else manifest_dir).resolve()
            if prefix_dir in init_dirs:
                gaps.append(
                    PackageRootGap(
                        manifest_rel,
                        "PythonConflictingPackageRoot",
                        "declared-root-is-package",
                        candidate_roots=(_rel_dir(prefix_dir, repo_resolved),),
                    )
                )
                continue
            decl.explicit_packages.add((prefix_dir, key))
            if prefix_dir != manifest_dir:
                decl.custom_roots.add(prefix_dir)
        else:
            gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "non-identity-package-dir-mapping"))
    return default_root


def _parse_pyproject_root_metadata(
    repo_resolved: Path,
    manifest_dir: Path,
    item: FileInventoryItem,
    init_dirs: set[Path],
    ctx: _ManifestRootContext,
    gaps: list[PackageRootGap],
) -> None:
    text = _read_bounded_manifest_text(item, repo_resolved)
    if text is None:
        ctx.metadata_skipped_or_failed = True
        return
    try:
        parsed = tomllib.loads(text)
    except Exception:
        ctx.metadata_skipped_or_failed = True
        return
    tool = parsed.get("tool")
    if not isinstance(tool, dict):
        return
    rel = item.relative_path

    # 1) Setuptools
    setuptools_cfg = tool.get("setuptools")
    if isinstance(setuptools_cfg, dict):
        decl = _ToolRootDecl(manifest_rel=rel, source="pyproject:setuptools")
        default_root: Path | None = None
        if "package-dir" in setuptools_cfg:
            pkg_dir = setuptools_cfg.get("package-dir")
            if not isinstance(pkg_dir, dict) or not all(isinstance(k, str) and isinstance(v, str) for k, v in pkg_dir.items()):
                gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
            else:
                default_root = _parse_package_dir_mapping(
                    sorted(pkg_dir.items()),
                    manifest_dir,
                    repo_resolved,
                    init_dirs,
                    rel,
                    decl,
                    gaps,
                )
        if "packages" in setuptools_cfg:
            packages = setuptools_cfg.get("packages")
            base_dir = default_root or manifest_dir
            if isinstance(packages, list):
                if not all(isinstance(p, str) for p in packages):
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                else:
                    for raw_pkg in packages:
                        pkg = raw_pkg.strip()
                        if not _DOTTED_PACKAGE_RE.fullmatch(pkg):
                            gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                            continue
                        pkg_path = (base_dir.joinpath(*pkg.split("."))).resolve()
                        try:
                            pkg_path.relative_to(repo_resolved)
                        except ValueError:
                            gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "declared-root-escapes-repo"))
                            continue
                        if pkg_path.is_dir():
                            decl.explicit_packages.add((base_dir, pkg))
                        else:
                            gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "declared-package-not-found"))
            elif isinstance(packages, dict):
                unknown_keys = set(packages) - {"find"}
                if unknown_keys:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "unsupported-setuptools-packages-table"))
                if "find" in packages:
                    find_cfg = packages.get("find")
                    if not isinstance(find_cfg, dict):
                        gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    else:
                        _parse_setuptools_find(
                            find_cfg,
                            manifest_dir,
                            repo_resolved,
                            init_dirs,
                            rel,
                            decl,
                            gaps,
                            default_namespaces=True,
                        )
            else:
                gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
        if decl.default_roots or decl.custom_roots or decl.explicit_packages or decl.find_specs:
            ctx.decls.append(decl)

    # 2) Poetry
    poetry_cfg = tool.get("poetry")
    if isinstance(poetry_cfg, dict) and "packages" in poetry_cfg:
        decl = _ToolRootDecl(manifest_rel=rel, source="pyproject:poetry")
        packages = poetry_cfg.get("packages")
        if not isinstance(packages, list):
            gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
        else:
            for entry in packages:
                if not isinstance(entry, dict) or not isinstance(entry.get("include"), str):
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    continue
                if entry.get("to") is not None:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "unsupported-poetry-package-to-remap"))
                    continue
                raw_from = entry.get("from", ".")
                if not isinstance(raw_from, str):
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    continue
                from_dir = _resolve_declared_dir(
                    manifest_dir,
                    raw_from,
                    repo_resolved,
                    init_dirs,
                    rel,
                    gaps,
                    allow_empty_as_dot=True,
                )
                if from_dir is None:
                    continue
                if from_dir != manifest_dir:
                    decl.custom_roots.add(from_dir)
                inc = entry["include"].strip().strip("/").replace("\\", "/")
                if not inc:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    continue
                if any(ch in inc for ch in ("*", "?", "[")):
                    decl.find_specs.append(_FindSpec(from_dir, True, (inc.replace("/", "."),), (), rel, "pyproject:poetry"))
                else:
                    dotted = inc.replace("/", ".")
                    if _DOTTED_PACKAGE_RE.fullmatch(dotted):
                        if (from_dir / inc).is_dir() or (from_dir / f"{inc}.py").is_file():
                            decl.explicit_packages.add((from_dir, dotted))
                        else:
                            gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "declared-package-not-found"))
                    else:
                        gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
        if decl.default_roots or decl.custom_roots or decl.explicit_packages or decl.find_specs:
            ctx.decls.append(decl)

    # 3) Hatch
    hatch_cfg = tool.get("hatch")
    if isinstance(hatch_cfg, dict):
        wheel_cfg = _nested_dict(hatch_cfg, "build", "targets", "wheel")
        if wheel_cfg is not None:
            decl = _ToolRootDecl(manifest_rel=rel, source="pyproject:hatch")
            if "sources" in wheel_cfg:
                sources = wheel_cfg.get("sources")
                if isinstance(sources, list):
                    if not all(isinstance(s, str) for s in sources):
                        gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    else:
                        for raw_src in sources:
                            resolved = _resolve_declared_dir(manifest_dir, raw_src, repo_resolved, init_dirs, rel, gaps)
                            if resolved is not None:
                                decl.default_roots.add(resolved)
                elif isinstance(sources, dict):
                    if not all(isinstance(k, str) and isinstance(v, str) for k, v in sources.items()):
                        gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    else:
                        for raw_src, raw_dst in sorted(sources.items()):
                            if raw_dst.strip() == "":
                                resolved = _resolve_declared_dir(manifest_dir, raw_src, repo_resolved, init_dirs, rel, gaps)
                                if resolved is not None:
                                    decl.default_roots.add(resolved)
                            else:
                                gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "unsupported-hatch-sources-remap"))
                else:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
            if "packages" in wheel_cfg and not decl.default_roots:
                packages = wheel_cfg.get("packages")
                if not isinstance(packages, list) or not all(isinstance(p, str) for p in packages):
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                else:
                    for raw_pkg in packages:
                        cleaned = raw_pkg.strip().strip("/").replace("\\", "/")
                        parts = PurePosixPath(cleaned).parts
                        if not parts or any(part in {".", ".."} for part in parts):
                            gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                            continue
                        target_dir = _resolve_declared_dir(manifest_dir, cleaned, repo_resolved, set(), rel, gaps)
                        if target_dir is None:
                            continue
                        if len(parts) == 1:
                            if _DOTTED_PACKAGE_RE.fullmatch(parts[0]):
                                decl.explicit_packages.add((manifest_dir, parts[0]))
                        else:
                            parent_dir = target_dir.parent
                            if parent_dir in init_dirs:
                                gaps.append(
                                    PackageRootGap(
                                        rel,
                                        "PythonConflictingPackageRoot",
                                        "declared-root-is-package",
                                        candidate_roots=(_rel_dir(parent_dir, repo_resolved),),
                                    )
                                )
                            elif _DOTTED_PACKAGE_RE.fullmatch(parts[-1]):
                                decl.custom_roots.add(parent_dir)
                                decl.explicit_packages.add((parent_dir, parts[-1]))
            if decl.default_roots or decl.custom_roots or decl.explicit_packages or decl.find_specs:
                ctx.decls.append(decl)

    # 4) PDM
    pdm_cfg = tool.get("pdm")
    if isinstance(pdm_cfg, dict):
        pdm_build = pdm_cfg.get("build")
        if isinstance(pdm_build, dict) and "package-dir" in pdm_build:
            raw_dir = pdm_build.get("package-dir")
            decl = _ToolRootDecl(manifest_rel=rel, source="pyproject:pdm")
            if not isinstance(raw_dir, str):
                gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
            else:
                resolved = _resolve_declared_dir(manifest_dir, raw_dir, repo_resolved, init_dirs, rel, gaps, allow_empty_as_dot=True)
                if resolved is not None:
                    decl.default_roots.add(resolved)
            if decl.default_roots:
                ctx.decls.append(decl)

    # 5) Flit
    flit_cfg = tool.get("flit")
    if isinstance(flit_cfg, dict):
        flit_mod = flit_cfg.get("module")
        if isinstance(flit_mod, dict) and "name" in flit_mod:
            raw_name = flit_mod.get("name")
            decl = _ToolRootDecl(manifest_rel=rel, source="pyproject:flit")
            if not isinstance(raw_name, str) or not _DOTTED_PACKAGE_RE.fullmatch(raw_name.strip()):
                gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
            else:
                pkg = raw_name.strip()
                rel_pkg = Path(*pkg.split("."))
                src_dir = (manifest_dir / "src").resolve()
                if src_dir.is_dir() and src_dir not in init_dirs and ((src_dir / rel_pkg).is_dir() or (src_dir / f"{rel_pkg}.py").is_file()):
                    decl.explicit_packages.add((src_dir, pkg))
                elif (manifest_dir / rel_pkg).is_dir() or (manifest_dir / f"{rel_pkg}.py").is_file():
                    decl.explicit_packages.add((manifest_dir, pkg))
                else:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "declared-package-not-found"))
            if decl.explicit_packages:
                ctx.decls.append(decl)


def _parse_setuptools_find(
    find_cfg: dict,
    manifest_dir: Path,
    repo_resolved: Path,
    init_dirs: set[Path],
    manifest_rel: str,
    decl: _ToolRootDecl,
    gaps: list[PackageRootGap],
    *,
    default_namespaces: bool,
) -> None:
    raw_where = find_cfg.get("where", ["."])
    if not isinstance(raw_where, list) or not raw_where or not all(isinstance(w, str) for w in raw_where):
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
        return
    raw_namespaces = find_cfg.get("namespaces", default_namespaces)
    if not isinstance(raw_namespaces, bool):
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
        return
    raw_include = find_cfg.get("include", ["*"])
    if not isinstance(raw_include, list) or not all(isinstance(p, str) for p in raw_include):
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
        return
    raw_exclude = find_cfg.get("exclude", [])
    if not isinstance(raw_exclude, list) or not all(isinstance(p, str) for p in raw_exclude):
        gaps.append(PackageRootGap(manifest_rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
        return
    include = tuple(p.strip() for p in raw_include if p.strip()) or ("*",)
    exclude = tuple(p.strip() for p in raw_exclude if p.strip())
    for raw_w in raw_where:
        w_dir = _resolve_declared_dir(
            manifest_dir,
            raw_w,
            repo_resolved,
            init_dirs,
            manifest_rel,
            gaps,
            allow_empty_as_dot=True,
        )
        if w_dir is None:
            continue
        decl.find_specs.append(_FindSpec(w_dir, raw_namespaces, include, exclude, manifest_rel, decl.source))
        if w_dir != manifest_dir and raw_namespaces and include == ("*",) and not exclude:
            decl.custom_roots.add(w_dir)


def _parse_setup_cfg_root_metadata(
    repo_resolved: Path,
    manifest_dir: Path,
    item: FileInventoryItem,
    init_dirs: set[Path],
    ctx: _ManifestRootContext,
    gaps: list[PackageRootGap],
) -> None:
    text = _read_bounded_manifest_text(item, repo_resolved)
    if text is None:
        ctx.metadata_skipped_or_failed = True
        return
    parser = configparser.ConfigParser(delimiters=("=",), interpolation=None)
    parser.optionxform = str
    try:
        parser.read_string(text)
    except Exception:
        ctx.metadata_skipped_or_failed = True
        return
    rel = item.relative_path
    decl = _ToolRootDecl(manifest_rel=rel, source="setup.cfg:setuptools")
    entries: list[tuple[str, str]] = []
    try:
        raw_pd = _cfg_get_ci(parser, "options", "package_dir")
        if raw_pd is not None:
            for line in raw_pd.splitlines():
                stripped = line.strip()
                if not stripped:
                    continue
                if "=" not in stripped:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    continue
                k, v = stripped.split("=", 1)
                entries.append((k.strip(), v.strip()))
        if parser.has_section("options.package_dir"):
            for k, v in sorted(parser.items("options.package_dir")):
                entries.append((k.strip(), v.strip()))
    except configparser.Error:
        ctx.metadata_skipped_or_failed = True
        return
    default_root: Path | None = None
    if entries:
        default_root = _parse_package_dir_mapping(
            entries,
            manifest_dir,
            repo_resolved,
            init_dirs,
            rel,
            decl,
            gaps,
        )

    try:
        raw_packages_opt = _cfg_get_ci(parser, "options", "packages")
        where_opt = _cfg_get_ci(parser, "options.packages.find", "where") if parser.has_section("options.packages.find") else None
        inc_opt = _cfg_get_ci(parser, "options.packages.find", "include") if parser.has_section("options.packages.find") else None
        exc_opt = _cfg_get_ci(parser, "options.packages.find", "exclude") if parser.has_section("options.packages.find") else None
    except configparser.Error:
        ctx.metadata_skipped_or_failed = True
        return
    if raw_packages_opt is not None:
        raw_packages = raw_packages_opt.strip()
        if raw_packages in {"find:", "find_namespace:"}:
            namespaces = raw_packages == "find_namespace:"
            where_vals = _split_cfg_list(where_opt) if where_opt is not None else []
            where_vals = where_vals or ["."]
            include_vals = _split_cfg_list(inc_opt) if inc_opt is not None else []
            include_vals = include_vals or ["*"]
            exclude_vals = _split_cfg_list(exc_opt) if exc_opt is not None else []
            _parse_setuptools_find(
                {"where": where_vals, "namespaces": namespaces, "include": include_vals, "exclude": exclude_vals},
                manifest_dir,
                repo_resolved,
                init_dirs,
                rel,
                decl,
                gaps,
                default_namespaces=namespaces,
            )
        elif raw_packages:
            base_dir = default_root or manifest_dir
            for pkg in _split_cfg_list(raw_packages):
                if not _DOTTED_PACKAGE_RE.fullmatch(pkg):
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "invalid-static-package-root-config"))
                    continue
                pkg_path = (base_dir.joinpath(*pkg.split("."))).resolve()
                try:
                    pkg_path.relative_to(repo_resolved)
                except ValueError:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "declared-root-escapes-repo"))
                    continue
                if pkg_path.is_dir():
                    decl.explicit_packages.add((base_dir, pkg))
                else:
                    gaps.append(PackageRootGap(rel, "PythonUnsupportedPackageRoot", "declared-package-not-found"))

    if decl.default_roots or decl.custom_roots or decl.explicit_packages or decl.find_specs:
        ctx.decls.append(decl)


def _cfg_get_ci(parser: configparser.ConfigParser, section: str, option: str) -> str | None:
    if not parser.has_section(section):
        return None
    target = option.lower()
    for key, value in parser.items(section):
        if key.lower() == target:
            return value
    return None


def _split_cfg_list(raw: str) -> list[str]:
    result: list[str] = []
    for line in raw.splitlines():
        for part in line.split(","):
            item = part.strip()
            if item:
                result.append(item)
    return result


def _nested_dict(data: dict, *keys: str) -> dict | None:
    cur: object = data
    for key in keys:
        if not isinstance(cur, dict):
            return None
        cur = cur.get(key)
    return cur if isinstance(cur, dict) else None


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
