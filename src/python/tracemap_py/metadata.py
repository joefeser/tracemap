from __future__ import annotations

import configparser
from dataclasses import dataclass
import os
import re
import stat
import tomllib
from pathlib import Path

from .constants import EvidenceTiers, FactTypes, RuleIds, ScannerVersions
from .fact_factory import create_fact, evidence
from .hashes import sha256_hex
from .inventory import EXCLUDED_DIRS
from .models import CodeFact, ScanManifest


@dataclass(frozen=True)
class ParsedRequirement:
    name: str
    version: str
    extras: tuple[str, ...] = ()
    marker: str = ""
    direct_ref: str = ""


_MAX_INCLUDE_DEPTH = 16
_MAX_INCLUDE_EXPANSIONS = 128
_MAX_REQUIREMENTS_FILE_BYTES = 2 * 1024 * 1024

_KNOWN_GLOBAL_OPTIONS_NO_ARG = frozenset({
    "--pre",
    "--no-index",
    "--prefer-binary",
    "--require-hashes",
    "--no-deps",
})

_KNOWN_GLOBAL_OPTIONS_WITH_ARG = (
    "--index-url",
    "-i",
    "--extra-index-url",
    "--find-links",
    "-f",
    "--trusted-host",
    "--no-binary",
    "--only-binary",
    "--use-feature",
    "--config-settings",
    "-C",
)

_PER_REQ_OPTION_RE = re.compile(
    r"(?:^|\s+)(?:--hash|--install-option|--global-option|--config-settings|--no-binary|--only-binary)(?:=\S+|\s+\S+)"
)
_TRAILING_OPTION_RE = re.compile(r"(?:^|\s)(?:--[A-Za-z0-9][A-Za-z0-9_-]*|-[A-Za-z](?:=|\s|$))")

_INCLUDE_DIRECTIVE_RE = re.compile(r"^(?P<flag>-r|--requirement|-c|--constraint)(?:=|\s+)(?P<target>.+)$")
_BARE_INCLUDE_DIRECTIVE_RE = re.compile(r"^(?:-r|--requirement|-c|--constraint)\s*$")
_EDITABLE_DIRECTIVE_RE = re.compile(r"^(?:-e|--editable)(?:=|\s+).+$")

_PEP508_DIRECT_RE = re.compile(
    r"^(?P<name>[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?)"
    r"(?:\s*\[\s*(?P<extras>[A-Za-z0-9._,\s-]+?)\s*\])?"
    r"\s*@\s*(?P<ref>.+)$"
)

_PEP440_CLAUSE = r"(?:===|==|!=|<=|>=|~=|<|>)\s*[A-Za-z0-9._+*!-]+"
_PEP440_SPEC_LIST_RE = re.compile(rf"^{_PEP440_CLAUSE}(?:\s*,\s*{_PEP440_CLAUSE})*$")

_PEP508_SPEC_RE = re.compile(
    r"^(?P<name>[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?)"
    r"(?:\s*\[\s*(?P<extras>[A-Za-z0-9._,\s-]+?)\s*\])?"
    rf"(?:\s*\((?P<paren_ver>[^)]*)\)|\s*(?P<ver>{_PEP440_CLAUSE}(?:\s*,\s*{_PEP440_CLAUSE})*))?$"
)

_LOCAL_OR_URL_PREFIXES = (
    "./",
    "../",
    "/",
    "~/",
    "file:",
    "http://",
    "https://",
    "git+",
    "hg+",
    "svn+",
    "bzr+",
)

_WINDOWS_PATH_RE = re.compile(r"^(?:[A-Za-z]:[\\/]|[A-Za-z]:[^\s\\/@]+[\\/]|\.\\|\.\.\\|\\)")

_ARCHIVE_SUFFIXES = (".whl", ".tar.gz", ".tgz", ".zip", ".tar.bz2", ".tar.xz")

_SAFE_MARKER_IDENTIFIERS = frozenset({
    "os_name",
    "sys_platform",
    "platform_machine",
    "platform_python_implementation",
    "platform_release",
    "platform_system",
    "platform_version",
    "python_version",
    "python_full_version",
    "implementation_name",
    "implementation_version",
    "extra",
    "and",
    "or",
    "in",
    "not",
})

_MARKER_TOKEN_RE = re.compile(
    r"""\s*(?:(?P<str>'[^']*'|"[^"]*")|(?P<op>===|==|!=|<=|>=|~=|<>|<|>|\(|\))|(?P<id>[A-Za-z_][A-Za-z0-9_]*)|(?P<bad>.))"""
)
_SAFE_MARKER_LITERAL_RE = re.compile(r"^[A-Za-z0-9._+*! -]{0,48}$")
_CREDENTIAL_MARKER_HINT_RE = re.compile(
    r"(?:secret|token|password|passwd|apikey|api_key|bearer|credential|private_key|ghp_|github_pat_|akia|sk-)",
    re.IGNORECASE,
)


def _normalize_pep503(name: str) -> str:
    return re.sub(r"[-_.]+", "-", name.strip()).lower()


def read_package_metadata(
    repo: Path,
    manifest: ScanManifest,
    files: list[Path],
    gaps: list[str],
    *,
    admitted_include_paths: set[Path] | None = None,
    skipped_include_paths: set[Path] | None = None,
) -> tuple[dict[str, str], list[CodeFact]]:
    deps: dict[str, str] = {}
    facts: list[CodeFact] = []
    for path in sorted(files):
        rel = _rel(path, repo)
        try:
            if path.name == "pyproject.toml":
                _read_pyproject(path, rel, manifest, deps, facts)
            elif path.name == "setup.cfg":
                _read_setup_cfg(path, rel, manifest, deps, facts)
            elif path.name.startswith("requirements") and path.suffix == ".txt":
                req_deps = _deps_from_requirements(
                    path,
                    repo,
                    manifest,
                    facts,
                    admitted_include_paths=admitted_include_paths,
                    skipped_include_paths=skipped_include_paths,
                )
                deps.update(req_deps)
            elif path.name == "setup.py":
                gaps.append(f"Dynamic setup.py metadata not executed: {rel}")
                facts.append(_gap_fact(manifest, rel, "dynamic-setup", "setup.py was not executed"))
            elif path.name == "Pipfile":
                gaps.append(f"UnsupportedPythonMetadata: {rel}: Pipfile")
                facts.append(_gap_fact(manifest, rel, "unsupported-metadata", "Pipfile is inventoried but not supported; no package evidence was extracted"))
        except Exception as exc:
            gaps.append(f"PythonMetadataParseFailed: {rel}: {type(exc).__name__}")
            facts.append(_gap_fact(manifest, rel, "metadata-parse", type(exc).__name__))
    return deps, facts


def _read_pyproject(path: Path, rel: str, manifest: ScanManifest, deps: dict[str, str], facts: list[CodeFact]) -> None:
    parsed = tomllib.loads(path.read_text(encoding="utf-8-sig"))
    project = parsed.get("project", {}) if isinstance(parsed.get("project"), dict) else {}
    project_reqs = _reqs_from_list(project.get("dependencies", []))
    for req in project_reqs:
        if req.name and not req.direct_ref:
            deps[req.name] = req.version
    _append_parsed_dependency_facts(manifest, facts, rel, project_reqs, "pyproject.toml", "project.dependencies", "runtime", "pyproject")
    opt_table = project.get("optional-dependencies", {})
    if isinstance(opt_table, dict):
        for optional_name, optional in sorted(opt_table.items()):
            optional_reqs = _reqs_from_list(optional)
            _append_parsed_dependency_facts(
                manifest,
                facts,
                rel,
                optional_reqs,
                "pyproject.toml",
                f"project.optional-dependencies.{optional_name}",
                "optional",
                "pyproject",
                extra_props={"optional": "true", "optionalGroup": str(optional_name)},
            )
    tool = parsed.get("tool", {}) if isinstance(parsed.get("tool"), dict) else {}
    poetry = tool.get("poetry", {}) if isinstance(tool.get("poetry"), dict) else {}
    if poetry:
        _read_poetry_section(poetry, rel, manifest, deps, facts)
    name = project.get("name") or poetry.get("name") or ""
    version = project.get("version") or poetry.get("version") or ""
    facts.append(_package_fact(manifest, rel, 1, str(name), str(version), "pyproject.toml"))


def _read_poetry_section(poetry: dict, rel: str, manifest: ScanManifest, deps: dict[str, str], facts: list[CodeFact]) -> None:
    extras_by_pkg: dict[str, list[str]] = {}
    poetry_extras = poetry.get("extras", {})
    if isinstance(poetry_extras, dict):
        for extra_name, members in sorted(poetry_extras.items()):
            if isinstance(members, list):
                for member in members:
                    key = _normalize_pep503(str(member))
                    if key:
                        extras_by_pkg.setdefault(key, []).append(str(extra_name))

    _emit_poetry_mapping(
        poetry.get("dependencies", {}),
        rel,
        manifest,
        deps,
        facts,
        dependency_group="tool.poetry.dependencies",
        default_scope="runtime",
        extras_by_pkg=extras_by_pkg,
    )
    _emit_poetry_mapping(
        poetry.get("dev-dependencies", {}),
        rel,
        manifest,
        deps,
        facts,
        dependency_group="tool.poetry.dev-dependencies",
        default_scope="development",
        extras_by_pkg=extras_by_pkg,
    )
    groups = poetry.get("group", {})
    if isinstance(groups, dict):
        for group_name, group_body in sorted(groups.items()):
            if not isinstance(group_body, dict):
                continue
            group_optional = bool(group_body.get("optional", False))
            group_scope = "optional" if group_optional else _poetry_group_scope(str(group_name))
            _emit_poetry_mapping(
                group_body.get("dependencies", {}),
                rel,
                manifest,
                deps,
                facts,
                dependency_group=f"tool.poetry.group.{group_name}.dependencies",
                default_scope=group_scope,
                extras_by_pkg=extras_by_pkg,
                group_optional=group_optional,
                optional_group_name=str(group_name) if group_optional else None,
            )


def _poetry_group_scope(group_name: str) -> str:
    lower = group_name.strip().lower()
    if lower in {"dev", "development", "lint", "docs", "typing"}:
        return "development"
    if lower in {"test", "tests", "testing", "ci"}:
        return "test"
    return "optional"


def _emit_poetry_mapping(
    values: object,
    rel: str,
    manifest: ScanManifest,
    deps: dict[str, str],
    facts: list[CodeFact],
    *,
    dependency_group: str,
    default_scope: str,
    extras_by_pkg: dict[str, list[str]],
    group_optional: bool = False,
    optional_group_name: str | None = None,
) -> None:
    if not isinstance(values, dict):
        return
    for raw_key, raw_value in sorted(values.items()):
        name = str(raw_key).strip().lower()
        if not name or name == "python":
            continue
        linked_extras = sorted(set(extras_by_pkg.get(_normalize_pep503(name), [])))
        if isinstance(raw_value, list):
            for idx, item in enumerate(raw_value):
                if not isinstance(item, dict):
                    facts.append(_gap_fact(manifest, rel, "poetry-unsupported-dependency-entry", f"{dependency_group}.{name}[{idx}]"))
                    continue
                _emit_poetry_table_entry(
                    name,
                    item,
                    rel,
                    manifest,
                    deps,
                    facts,
                    dependency_group=dependency_group,
                    default_scope=default_scope,
                    linked_extras=linked_extras,
                    alternative_index=idx,
                    group_optional=group_optional,
                    optional_group_name=optional_group_name,
                )
        elif isinstance(raw_value, dict):
            _emit_poetry_table_entry(
                name,
                raw_value,
                rel,
                manifest,
                deps,
                facts,
                dependency_group=dependency_group,
                default_scope=default_scope,
                linked_extras=linked_extras,
                alternative_index=None,
                group_optional=group_optional,
                optional_group_name=optional_group_name,
            )
        elif isinstance(raw_value, str):
            if default_scope == "runtime":
                deps[name] = raw_value.strip()
            props = _package_properties(name, raw_value, "pyproject.toml", dependency_group, default_scope, "poetry")
            if group_optional:
                props["optional"] = "true"
                if optional_group_name:
                    props["optionalGroup"] = optional_group_name
            if linked_extras:
                props["poetryExtras"] = ",".join(linked_extras)
            snippet_hash = sha256_hex(f"{dependency_group}:{name}={raw_value}", 32)
            facts.append(
                create_fact(
                    manifest,
                    FactTypes.PACKAGE_REFERENCED,
                    RuleIds.PY_PACKAGE,
                    EvidenceTiers.TIER2,
                    evidence(rel, 1, 1, "PythonMetadataExtractor", ScannerVersions.METADATA, snippet_hash=snippet_hash),
                    target_symbol=name,
                    contract_element=name,
                    properties=props,
                )
            )
        else:
            facts.append(_gap_fact(manifest, rel, "poetry-unsupported-dependency-entry", f"{dependency_group}.{name}"))


def _emit_poetry_table_entry(
    name: str,
    table: dict,
    rel: str,
    manifest: ScanManifest,
    deps: dict[str, str],
    facts: list[CodeFact],
    *,
    dependency_group: str,
    default_scope: str,
    linked_extras: list[str],
    alternative_index: int | None,
    group_optional: bool = False,
    optional_group_name: str | None = None,
) -> None:
    is_optional = bool(table.get("optional", False)) or group_optional
    scope = "optional" if is_optional else default_scope
    version = str(table.get("version", "")).strip() if table.get("version") is not None else ""
    direct_ref = ""
    for ref_key in ("path", "git", "url"):
        if table.get(ref_key) is not None:
            direct_ref = f"{ref_key}:{table.get(ref_key)}"
            break
    extras_raw = table.get("extras")
    extras = tuple(sorted({str(e).strip().lower() for e in extras_raw if str(e).strip()})) if isinstance(extras_raw, list) else ()
    marker = str(table.get("markers", "")).strip() if table.get("markers") is not None else ""

    if scope == "runtime" and not direct_ref and alternative_index is None:
        deps[name] = version

    props = _package_properties(name, "" if direct_ref else version, "pyproject.toml", dependency_group, scope, "poetry")
    if is_optional:
        props["optional"] = "true"
        if optional_group_name:
            props["optionalGroup"] = optional_group_name
    if linked_extras:
        props["poetryExtras"] = ",".join(linked_extras)
    if extras:
        props["extras"] = ",".join(extras)
    if marker:
        props.update(_marker_properties(marker))
    if alternative_index is not None:
        props["conditionalAlternative"] = "true"
        props["alternativeIndex"] = str(alternative_index)
    if direct_ref:
        ref_hash = sha256_hex(direct_ref, 32)
        props.pop("packageVersion", None)
        props.pop("version", None)
        props["referenceKind"] = "direct-reference"
        props["referenceHash"] = ref_hash
        props["versionHash"] = ref_hash
        props["redactionReason"] = "direct-url-or-path-reference"
        tier = EvidenceTiers.TIER3
    else:
        tier = EvidenceTiers.TIER2

    snippet_repr = f"{dependency_group}:{name}:{sorted((str(k), str(v)) for k, v in table.items())}"
    facts.append(
        create_fact(
            manifest,
            FactTypes.PACKAGE_REFERENCED,
            RuleIds.PY_PACKAGE,
            tier,
            evidence(rel, 1, 1, "PythonMetadataExtractor", ScannerVersions.METADATA, snippet_hash=sha256_hex(snippet_repr, 32)),
            target_symbol=name,
            contract_element=name,
            properties=props,
        )
    )


def _read_setup_cfg(path: Path, rel: str, manifest: ScanManifest, deps: dict[str, str], facts: list[CodeFact]) -> None:
    parser = configparser.ConfigParser(delimiters=("=",))
    parser.read(path, encoding="utf-8-sig")
    name = parser.get("metadata", "name", fallback="")
    version = parser.get("metadata", "version", fallback="")
    facts.append(_package_fact(manifest, rel, 1, name, version, "setup.cfg"))
    install_requires = parser.get("options", "install_requires", fallback="")
    setup_reqs = _reqs_from_list(install_requires.splitlines())
    for req in setup_reqs:
        if req.name and not req.direct_ref:
            deps[req.name] = req.version
    _append_parsed_dependency_facts(manifest, facts, rel, setup_reqs, "setup.cfg", "options.install_requires", "runtime", "setuptools")
    if parser.has_section("options.extras_require"):
        for raw_extra_key, raw_extra in sorted(parser.items("options.extras_require")):
            extra_group, has_colon, key_marker_raw = raw_extra_key.partition(":")
            extra_group = extra_group.strip()
            key_marker = key_marker_raw.strip() if has_colon else ""
            parsed_reqs = _reqs_from_list(raw_extra.splitlines())
            if key_marker:
                extra_reqs = [
                    ParsedRequirement(
                        name=req.name,
                        version=req.version,
                        extras=req.extras,
                        marker=f"({req.marker}) and ({key_marker})" if req.marker else key_marker,
                        direct_ref=req.direct_ref,
                    )
                    for req in parsed_reqs
                ]
            else:
                extra_reqs = parsed_reqs
            if extra_group:
                _append_parsed_dependency_facts(
                    manifest,
                    facts,
                    rel,
                    extra_reqs,
                    "setup.cfg",
                    f"options.extras_require.{extra_group}",
                    "optional",
                    "setuptools",
                    extra_props={"optional": "true", "optionalGroup": extra_group},
                )
            else:
                for req in extra_reqs:
                    if req.name and not req.direct_ref:
                        deps[req.name] = req.version
                _append_parsed_dependency_facts(
                    manifest,
                    facts,
                    rel,
                    extra_reqs,
                    "setup.cfg",
                    "options.extras_require",
                    "runtime",
                    "setuptools",
                )


def _package_fact(manifest: ScanManifest, rel: str, line: int, name: str, version: str, source: str) -> CodeFact:
    return create_fact(
        manifest,
        FactTypes.PACKAGE_REFERENCED,
        RuleIds.PY_PACKAGE,
        EvidenceTiers.TIER2,
        evidence(rel, line, line, "PythonMetadataExtractor", ScannerVersions.METADATA, snippet_hash=sha256_hex(f"{source}:{name}:{version}", 32)),
        target_symbol=name or source,
        contract_element=name or source,
        properties=_package_properties(name, version, source, "project", "runtime", _package_manager(source)),
    )


def _gap_fact(
    manifest: ScanManifest,
    rel: str,
    kind: str,
    message: str,
    start_line: int = 1,
    end_line: int | None = None,
    *,
    snippet: str | None = None,
) -> CodeFact:
    return create_fact(
        manifest,
        FactTypes.ANALYSIS_GAP,
        RuleIds.PY_PACKAGE,
        EvidenceTiers.TIER4,
        evidence(
            rel,
            start_line,
            end_line or start_line,
            "PythonMetadataExtractor",
            ScannerVersions.METADATA,
            snippet_hash=sha256_hex(snippet if snippet is not None else message, 32),
        ),
        target_symbol=rel,
        properties={"gapKind": kind, "messageHash": sha256_hex(message, 32)},
    )


def _append_parsed_dependency_facts(
    manifest: ScanManifest,
    facts: list[CodeFact],
    rel: str,
    reqs: list[ParsedRequirement],
    manifest_kind: str,
    dependency_group: str,
    dependency_scope: str,
    package_manager: str,
    *,
    extra_props: dict[str, str] | None = None,
) -> None:
    for req in sorted(reqs, key=lambda item: (item.name, item.version, item.extras, item.marker, item.direct_ref)):
        props = _package_properties(
            req.name,
            "" if req.direct_ref else req.version,
            manifest_kind,
            dependency_group,
            dependency_scope,
            package_manager,
        )
        if req.extras:
            props["extras"] = ",".join(req.extras)
        if req.marker:
            props.update(_marker_properties(req.marker))
        if extra_props:
            props.update(extra_props)
        if req.direct_ref:
            ref_hash = sha256_hex(req.direct_ref, 32)
            props.pop("packageVersion", None)
            props.pop("version", None)
            props["referenceKind"] = "direct-reference"
            props["referenceHash"] = ref_hash
            props["versionHash"] = ref_hash
            props["redactionReason"] = "direct-url-or-path-reference"
            tier = EvidenceTiers.TIER3
        else:
            tier = EvidenceTiers.TIER2
        snippet_repr = f"{dependency_group}:{req.name}:{req.extras}:{req.version}:{req.direct_ref}:{req.marker}"
        facts.append(
            create_fact(
                manifest,
                FactTypes.PACKAGE_REFERENCED,
                RuleIds.PY_PACKAGE,
                tier,
                evidence(rel, 1, 1, "PythonMetadataExtractor", ScannerVersions.METADATA, snippet_hash=sha256_hex(snippet_repr, 32)),
                target_symbol=req.name,
                contract_element=req.name,
                properties=props,
            )
        )


def _reqs_from_list(values: object) -> list[ParsedRequirement]:
    reqs: list[ParsedRequirement] = []
    if not isinstance(values, list):
        return reqs
    for value in values:
        parsed = _parse_requirement_details(str(value))
        if parsed and parsed.name:
            reqs.append(parsed)
    return reqs


def _classify_requirements_file_role(filename: str) -> tuple[str, str, str]:
    """Return (file_role, scope, scope_provenance) from conventional requirements filenames."""
    lower = filename.lower()
    if lower == "requirements.txt":
        return "conventional-runtime", "runtime", "filename-convention"
    if re.fullmatch(r"(?:requirements[-_.])?constraints?(?:[-_.].+)?\.txt", lower):
        return "conventional-constraints", "constraint", "filename-convention"
    if re.fullmatch(r"requirements[-_.](?:dev|development|lint|docs|typing)(?:[-_.].+)?\.txt", lower):
        return "conventional-development", "development", "filename-convention"
    if re.fullmatch(r"requirements[-_.](?:test|tests|testing|ci)(?:[-_.].+)?\.txt", lower):
        return "conventional-test", "test", "filename-convention"
    if lower.startswith("requirements") and lower.endswith(".txt"):
        return "unknown-suffix", "unknown", "filename-convention-ambiguous"
    return "included-file", "unknown", "included-file"


def _logical_requirement_lines(text: str) -> list[tuple[int, int, str]]:
    """Join pip-style backslash-continued physical lines while preserving exact line spans."""
    raw_lines = text.splitlines()
    logical: list[tuple[int, int, str]] = []
    idx = 0
    total = len(raw_lines)
    while idx < total:
        start_line = idx + 1
        segments: list[str] = []
        end_line = start_line
        while idx < total:
            raw = raw_lines[idx]
            end_line = idx + 1
            stripped_lead = raw.lstrip()
            if not segments and (not stripped_lead or stripped_lead.startswith("#")):
                idx += 1
                break
            # Strip inline comments preceded by whitespace before checking line continuation.
            uncommented = re.sub(r"(?:^|\s+)#.*$", "", raw)
            continued = uncommented.endswith("\\") and not _is_escaped_backslash(uncommented)
            piece = uncommented[:-1] if continued else uncommented
            if piece.strip():
                segments.append(piece.strip())
            idx += 1
            if not continued:
                break
        if segments:
            logical.append((start_line, end_line, " ".join(segments)))
    return logical


def _is_escaped_backslash(raw: str) -> bool:
    count = 0
    for ch in reversed(raw):
        if ch == "\\":
            count += 1
        else:
            break
    return count % 2 == 0


def _deps_from_requirements(
    path: Path,
    repo: Path,
    manifest: ScanManifest,
    facts: list[CodeFact],
    *,
    admitted_include_paths: set[Path] | None = None,
    skipped_include_paths: set[Path] | None = None,
    max_file_byte_size: int = _MAX_REQUIREMENTS_FILE_BYTES,
) -> dict[str, str]:
    root_rel = _rel(path, repo)
    root_role, root_scope, root_provenance = _classify_requirements_file_role(path.name)
    runtime_deps: dict[str, str] = {}
    expansion_count = [0]
    _walk_requirements_file(
        path=path,
        repo=repo,
        manifest=manifest,
        facts=facts,
        runtime_deps=runtime_deps,
        root_rel=root_rel,
        root_role=root_role,
        root_scope=root_scope,
        root_provenance=root_provenance,
        edge_kind="standalone",
        included_from=None,
        effective_scope=root_scope,
        scope_conflict=False,
        chain=(path.resolve(),),
        admitted_include_paths=admitted_include_paths,
        skipped_include_paths=skipped_include_paths,
        expansion_count=expansion_count,
        max_file_byte_size=max_file_byte_size,
    )
    return runtime_deps


def _walk_requirements_file(
    *,
    path: Path,
    repo: Path,
    manifest: ScanManifest,
    facts: list[CodeFact],
    runtime_deps: dict[str, str],
    root_rel: str,
    root_role: str,
    root_scope: str,
    root_provenance: str,
    edge_kind: str,
    included_from: str | None,
    effective_scope: str,
    scope_conflict: bool,
    chain: tuple[Path, ...],
    admitted_include_paths: set[Path] | None,
    skipped_include_paths: set[Path] | None,
    expansion_count: list[int],
    max_file_byte_size: int,
    prefetched_text: str | None = None,
) -> None:
    rel = _rel(path, repo)
    target_role, target_scope, _ = _classify_requirements_file_role(path.name)
    if prefetched_text is not None:
        text = prefetched_text
    else:
        try:
            text = path.read_text(encoding="utf-8-sig")
        except (OSError, UnicodeDecodeError) as exc:
            if included_from is None:
                raise
            facts.append(_gap_fact(manifest, rel, "requirements-include-read-error", f"read failed for include {rel}: {type(exc).__name__}"))
            return
    for start_line, end_line, logical_line in _logical_requirement_lines(text):
        # 1. Include / constraint directives (-r, --requirement, -c, --constraint).
        if _BARE_INCLUDE_DIRECTIVE_RE.match(logical_line):
            facts.append(_gap_fact(manifest, rel, "requirements-malformed-option", f"missing include target at {rel}:{start_line}", start_line, end_line, snippet=logical_line))
            continue
        inc_match = _INCLUDE_DIRECTIVE_RE.match(logical_line)
        if inc_match:
            flag = inc_match.group("flag")
            raw_target = inc_match.group("target").strip().strip('"').strip("'")
            child_edge = "constraint-include" if flag in {"-c", "--constraint"} else "requirement-include"
            _follow_include(
                parent_path=path,
                parent_rel=rel,
                raw_target=raw_target,
                start_line=start_line,
                end_line=end_line,
                logical_line=logical_line,
                repo=repo,
                manifest=manifest,
                facts=facts,
                runtime_deps=runtime_deps,
                root_rel=root_rel,
                root_role=root_role,
                root_scope=root_scope,
                root_provenance=root_provenance,
                parent_edge_kind=edge_kind,
                parent_effective_scope=effective_scope,
                parent_scope_conflict=scope_conflict,
                child_edge=child_edge,
                chain=chain,
                admitted_include_paths=admitted_include_paths,
                skipped_include_paths=skipped_include_paths,
                expansion_count=expansion_count,
                max_file_byte_size=max_file_byte_size,
            )
            continue

        # 2. Editable directives (-e / --editable).
        if _EDITABLE_DIRECTIVE_RE.match(logical_line):
            _append_boundary_fact(
                manifest,
                facts,
                rel,
                path.name,
                start_line,
                end_line,
                logical_line,
                reference_kind="editable",
                redaction_reason="editable-dependency",
                root_rel=root_rel,
                root_role=root_role,
                target_role=target_role,
                edge_kind=edge_kind,
                included_from=included_from,
                scope_provenance=root_provenance,
                effective_scope=effective_scope,
                scope_conflict=scope_conflict,
            )
            continue

        # 3. Other leading options: known global pip options are skipped; unknown/malformed emit a safe gap.
        if logical_line.startswith("-"):
            if _is_known_global_option(logical_line):
                continue
            facts.append(_gap_fact(manifest, rel, "requirements-malformed-option", f"option line at {rel}:{start_line}", start_line, end_line, snippet=logical_line))
            continue

        # 4. Strip per-requirement trailing options (--hash=..., --config-settings=..., etc.).
        cleaned = _strip_per_requirement_options(logical_line)
        if not cleaned or _TRAILING_OPTION_RE.search(cleaned):
            facts.append(_gap_fact(manifest, rel, "requirements-malformed-option", f"malformed option at {rel}:{start_line}", start_line, end_line, snippet=logical_line))
            continue

        # 5. Unnamed local paths, directories, archives, or URLs/VCS refs.
        if _is_unnamed_path_or_url(cleaned):
            ref_kind = "direct-url" if ("://" in cleaned or cleaned.lower().startswith(("git+", "hg+", "svn+", "bzr+", "file:"))) else "local-path"
            _append_boundary_fact(
                manifest,
                facts,
                rel,
                path.name,
                start_line,
                end_line,
                cleaned,
                reference_kind=ref_kind,
                redaction_reason="dynamic-or-path-dependency",
                root_rel=root_rel,
                root_role=root_role,
                target_role=target_role,
                edge_kind=edge_kind,
                included_from=included_from,
                scope_provenance=root_provenance,
                effective_scope=effective_scope,
                scope_conflict=scope_conflict,
            )
            continue

        # 6. Parse PEP 508 requirement (registry or named direct reference).
        parsed = _parse_requirement_details(cleaned)
        if not parsed or not parsed.name:
            facts.append(_gap_fact(manifest, rel, "requirements-unparsed-line", f"unparsed requirement at {rel}:{start_line}", start_line, end_line, snippet=logical_line))
            continue

        props = _package_properties(
            parsed.name,
            "" if parsed.direct_ref else parsed.version,
            path.name,
            "requirements",
            effective_scope,
            "pip",
        )
        props["requirementsFileRole"] = root_role if edge_kind == "standalone" else target_role
        props["requirementsTargetRole"] = target_role
        props["requirementsEdgeKind"] = edge_kind
        props["includeRootFile"] = root_rel
        props["scopeProvenance"] = root_provenance
        if included_from is not None:
            props["includedFrom"] = included_from
        if scope_conflict:
            props["scopeConflict"] = "true"
        if parsed.extras:
            props["extras"] = ",".join(parsed.extras)
        if parsed.marker:
            props.update(_marker_properties(parsed.marker))
        if parsed.direct_ref:
            ref_hash = sha256_hex(parsed.direct_ref, 32)
            props.pop("packageVersion", None)
            props.pop("version", None)
            props["referenceKind"] = "direct-reference"
            props["referenceHash"] = ref_hash
            props["versionHash"] = ref_hash
            props["redactionReason"] = "direct-url-or-path-reference"
            tier = EvidenceTiers.TIER3
        else:
            tier = EvidenceTiers.TIER2
            if effective_scope == "runtime" and not scope_conflict:
                runtime_deps[parsed.name] = parsed.version

        facts.append(
            create_fact(
                manifest,
                FactTypes.PACKAGE_REFERENCED,
                RuleIds.PY_PACKAGE,
                tier,
                evidence(rel, start_line, end_line, "PythonMetadataExtractor", ScannerVersions.METADATA, snippet_hash=sha256_hex(logical_line, 32)),
                target_symbol=parsed.name,
                contract_element=parsed.name,
                properties=props,
            )
        )


def _follow_include(
    *,
    parent_path: Path,
    parent_rel: str,
    raw_target: str,
    start_line: int,
    end_line: int,
    logical_line: str,
    repo: Path,
    manifest: ScanManifest,
    facts: list[CodeFact],
    runtime_deps: dict[str, str],
    root_rel: str,
    root_role: str,
    root_scope: str,
    root_provenance: str,
    parent_edge_kind: str,
    parent_effective_scope: str,
    parent_scope_conflict: bool,
    child_edge: str,
    chain: tuple[Path, ...],
    admitted_include_paths: set[Path] | None,
    skipped_include_paths: set[Path] | None,
    expansion_count: list[int],
    max_file_byte_size: int,
) -> None:
    if not raw_target or "://" in raw_target or raw_target.startswith(("/", "~")) or _WINDOWS_PATH_RE.match(raw_target):
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-unsupported", f"unsupported include at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    if len(chain) >= _MAX_INCLUDE_DEPTH:
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-depth-limit", f"include depth limit at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    if expansion_count[0] >= _MAX_INCLUDE_EXPANSIONS:
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-expansion-limit", f"include expansion limit at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    repo_resolved = repo.resolve()
    candidate = (parent_path.parent / raw_target).resolve()
    try:
        rel_parts = candidate.relative_to(repo_resolved).parts
    except ValueError:
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-unsupported", f"escape include at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    if any(part in EXCLUDED_DIRS for part in rel_parts):
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-unsupported", f"excluded include at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    if candidate in chain:
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-cycle", f"cycle at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    if not candidate.is_file():
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-missing", f"missing include at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    if skipped_include_paths is not None and candidate in skipped_include_paths:
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-skipped", f"skipped include at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return
    if admitted_include_paths is not None and candidate not in admitted_include_paths:
        facts.append(_gap_fact(manifest, parent_rel, "requirements-include-excluded", f"excluded include at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return

    prefetched_text, read_gap_kind = _read_repo_local_include_text(repo_resolved, rel_parts, max_file_byte_size)
    if read_gap_kind is not None or prefetched_text is None:
        facts.append(_gap_fact(manifest, parent_rel, read_gap_kind or "requirements-include-read-error", f"secure include read failed at {parent_rel}:{start_line}", start_line, end_line, snippet=logical_line))
        return

    expansion_count[0] += 1
    target_role, target_scope, _ = _classify_requirements_file_role(candidate.name)
    # Constraint edges always keep constraint scope; requirement edges never elevate dev/test/unknown to runtime
    # and mark conflicting target filename hints (e.g. -r requirements-constraints.txt) explicitly ambiguous.
    if parent_edge_kind == "constraint-include" or child_edge == "constraint-include":
        next_edge = "constraint-include"
        next_scope = "constraint"
        next_conflict = False
    else:
        next_edge = "requirement-include"
        next_scope, next_conflict = _combine_requirement_include_scope(parent_effective_scope, target_role, target_scope, parent_scope_conflict)

    _walk_requirements_file(
        path=candidate,
        repo=repo,
        manifest=manifest,
        facts=facts,
        runtime_deps=runtime_deps,
        root_rel=root_rel,
        root_role=root_role,
        root_scope=root_scope,
        root_provenance=f"{root_provenance}+{next_edge}",
        edge_kind=next_edge,
        included_from=parent_rel,
        effective_scope=next_scope,
        scope_conflict=next_conflict,
        chain=chain + (candidate,),
        admitted_include_paths=admitted_include_paths,
        skipped_include_paths=skipped_include_paths,
        expansion_count=expansion_count,
        max_file_byte_size=max_file_byte_size,
        prefetched_text=prefetched_text,
    )


def _read_repo_local_include_text(
    repo_resolved: Path,
    rel_parts: tuple[str, ...],
    max_file_byte_size: int,
) -> tuple[str | None, str | None]:
    """Open and read a validated repo-local include without following symlinks on any segment."""
    if not rel_parts:
        return None, "requirements-include-unsupported"
    o_nofollow = getattr(os, "O_NOFOLLOW", 0)
    o_directory = getattr(os, "O_DIRECTORY", 0)
    if os.open in getattr(os, "supports_dir_fd", set()) and o_nofollow:
        dir_fd: int | None = None
        file_fd: int | None = None
        try:
            dir_fd = os.open(repo_resolved, os.O_RDONLY | o_directory)
            for segment in rel_parts[:-1]:
                next_fd = os.open(segment, os.O_RDONLY | o_directory | o_nofollow, dir_fd=dir_fd)
                os.close(dir_fd)
                dir_fd = next_fd
            file_fd = os.open(rel_parts[-1], os.O_RDONLY | o_nofollow, dir_fd=dir_fd)
            st = os.fstat(file_fd)
            if not stat.S_ISREG(st.st_mode):
                return None, "requirements-include-unsupported"
            if st.st_size > max_file_byte_size:
                return None, "requirements-include-skipped"
            with os.fdopen(file_fd, "rb", closefd=True) as handle:
                file_fd = None
                raw = handle.read(max_file_byte_size + 1)
            if len(raw) > max_file_byte_size:
                return None, "requirements-include-skipped"
            return raw.decode("utf-8-sig"), None
        except UnicodeDecodeError:
            return None, "requirements-include-read-error"
        except OSError:
            return None, "requirements-include-read-error"
        finally:
            if file_fd is not None:
                os.close(file_fd)
            if dir_fd is not None:
                os.close(dir_fd)
    # Fallback on platforms without dir_fd / O_NOFOLLOW (e.g., Windows): verify no symlink segments and bounded read.
    current = repo_resolved
    for segment in rel_parts:
        current = current / segment
        if current.is_symlink():
            return None, "requirements-include-unsupported"
    try:
        st = current.stat()
        if not stat.S_ISREG(st.st_mode):
            return None, "requirements-include-unsupported"
        if st.st_size > max_file_byte_size:
            return None, "requirements-include-skipped"
        with current.open("rb") as handle:
            raw = handle.read(max_file_byte_size + 1)
        if len(raw) > max_file_byte_size:
            return None, "requirements-include-skipped"
        return raw.decode("utf-8-sig"), None
    except (OSError, UnicodeDecodeError):
        return None, "requirements-include-read-error"


def _combine_requirement_include_scope(
    parent_scope: str,
    target_role: str,
    target_scope: str,
    parent_conflict: bool,
) -> tuple[str, bool]:
    if parent_conflict or parent_scope == "ambiguous":
        return "ambiguous", True
    if target_role == "conventional-constraints":
        return "ambiguous", True
    if parent_scope in {"development", "test"}:
        # Never elevate dev/test root to runtime even when it includes requirements.txt.
        if target_scope in {"runtime", "unknown", parent_scope}:
            return parent_scope, False
        return "ambiguous", True
    if parent_scope == "runtime":
        if target_role in {"conventional-runtime", "included-file"}:
            return "runtime", False
        return "ambiguous", True
    if parent_scope == "unknown":
        return "unknown", False
    return parent_scope, False


def _append_boundary_fact(
    manifest: ScanManifest,
    facts: list[CodeFact],
    rel: str,
    filename: str,
    start_line: int,
    end_line: int,
    raw_text: str,
    *,
    reference_kind: str,
    redaction_reason: str,
    root_rel: str,
    root_role: str,
    target_role: str,
    edge_kind: str,
    included_from: str | None,
    scope_provenance: str,
    effective_scope: str = "unknown",
    scope_conflict: bool = False,
) -> None:
    ref_hash = sha256_hex(raw_text, 32)
    props: dict[str, str] = {
        "dependencyScope": effective_scope,
        "ecosystem": "python",
        "includeRootFile": root_rel,
        "manifestKind": filename,
        "packageManager": "pip",
        "referenceKind": reference_kind,
        "referenceHash": ref_hash,
        "redactionReason": redaction_reason,
        "requirementsEdgeKind": edge_kind,
        "requirementsFileRole": root_role if edge_kind == "standalone" else target_role,
        "requirementsTargetRole": target_role,
        "scopeProvenance": scope_provenance,
        "sourceKind": "manifest",
        "surfaceKind": "package-config",
        "versionHash": ref_hash,
    }
    if included_from is not None:
        props["includedFrom"] = included_from
    if scope_conflict:
        props["scopeConflict"] = "true"
    facts.append(
        create_fact(
            manifest,
            FactTypes.PACKAGE_REFERENCED,
            RuleIds.PY_PACKAGE,
            EvidenceTiers.TIER3,
            evidence(rel, start_line, end_line, "PythonMetadataExtractor", ScannerVersions.METADATA, snippet_hash=ref_hash),
            target_symbol="dependency-boundary",
            properties=props,
        )
    )


def _is_known_global_option(line: str) -> bool:
    stripped = line.strip()
    if stripped in _KNOWN_GLOBAL_OPTIONS_NO_ARG:
        return True
    for flag in _KNOWN_GLOBAL_OPTIONS_WITH_ARG:
        if stripped.startswith(flag + " ") or stripped.startswith(flag + "="):
            rest = stripped[len(flag) + 1:].strip()
            return bool(rest)
    return False


def _strip_per_requirement_options(line: str) -> str:
    return _PER_REQ_OPTION_RE.sub("", line).strip()


def _is_unnamed_path_or_url(line: str) -> bool:
    stripped = line.strip()
    lower = stripped.lower()
    if lower.startswith(_LOCAL_OR_URL_PREFIXES):
        return True
    if _WINDOWS_PATH_RE.match(stripped):
        return True
    if "://" in stripped and " @ " not in stripped and "@" not in stripped.split()[0]:
        return True
    head = stripped.split(";", 1)[0].strip()
    if head.endswith("/") or head.endswith("\\"):
        return True
    if "@" not in head and ("/" in head or "\\" in head):
        return True
    if head.lower().endswith(_ARCHIVE_SUFFIXES) and "@" not in head:
        return True
    return False


def _parse_requirement_details(value: str) -> ParsedRequirement | None:
    text = re.sub(r"(?:^|\s+)#.*$", "", value).strip()
    if not text or text.startswith("-"):
        return None
    body, sep, marker_raw = text.partition(";")
    body = body.strip()
    marker = marker_raw.strip() if sep else ""

    direct_match = _PEP508_DIRECT_RE.match(body)
    if direct_match:
        name = direct_match.group("name").lower()
        extras = _parse_extras(direct_match.group("extras"))
        direct_ref = direct_match.group("ref").strip()
        if not direct_ref:
            return None
        return ParsedRequirement(name=name, version="", extras=extras, marker=marker, direct_ref=direct_ref)

    spec_match = _PEP508_SPEC_RE.match(body)
    if not spec_match:
        return None
    paren_ver = spec_match.group("paren_ver")
    if paren_ver is not None:
        paren_clean = paren_ver.strip()
        if paren_clean and not _PEP440_SPEC_LIST_RE.match(paren_clean):
            return None
        version = paren_clean
    else:
        version = (spec_match.group("ver") or "").strip()
    name = spec_match.group("name").lower()
    extras = _parse_extras(spec_match.group("extras"))
    return ParsedRequirement(name=name, version=version, extras=extras, marker=marker)


def _parse_extras(raw: str | None) -> tuple[str, ...]:
    if not raw:
        return ()
    return tuple(sorted({part.strip().lower() for part in raw.split(",") if part.strip()}))


def _parse_requirement(value: str) -> tuple[str, str]:
    parsed = _parse_requirement_details(value)
    if not parsed or parsed.direct_ref:
        return "", ""
    return parsed.name, parsed.version


def _is_safe_environment_marker(marker: str) -> bool:
    if len(marker) > 256 or _unsafe_package_version(marker) or _CREDENTIAL_MARKER_HINT_RE.search(marker):
        return False
    pos = 0
    saw_token = False
    while pos < len(marker):
        match = _MARKER_TOKEN_RE.match(marker, pos)
        if not match or match.group("bad") is not None:
            return False
        pos = match.end()
        if match.group("id") is not None:
            saw_token = True
            if match.group("id") not in _SAFE_MARKER_IDENTIFIERS:
                return False
        elif match.group("str") is not None:
            saw_token = True
            inner = match.group("str")[1:-1]
            if not _SAFE_MARKER_LITERAL_RE.match(inner) or _CREDENTIAL_MARKER_HINT_RE.search(inner):
                return False
        elif match.group("op") is not None:
            saw_token = True
        else:
            break
    return saw_token


def _marker_properties(marker: str) -> dict[str, str]:
    trimmed = marker.strip()
    if not trimmed:
        return {}
    if not _is_safe_environment_marker(trimmed):
        return {"markerHash": sha256_hex(trimmed, 32), "markerRedactionReason": "unsafe-environment-marker"}
    return {"environmentMarker": trimmed}


def _package_properties(
    name: str,
    version: str,
    manifest_kind: str,
    dependency_group: str,
    dependency_scope: str,
    package_manager: str,
) -> dict[str, str]:
    props = {
        "dependencyGroup": dependency_group,
        "dependencyScope": dependency_scope,
        "ecosystem": "python",
        "manifestKind": manifest_kind,
        "metadataSource": manifest_kind,
        "name": name,
        "packageManager": package_manager,
        "packageName": name,
        "sourceKind": "manifest",
        "surfaceKind": "package-config",
    }
    props.update(_version_properties(version))
    return props


def _version_properties(version: str) -> dict[str, str]:
    trimmed = version.strip()
    if not trimmed:
        return {"packageVersion": "", "version": ""}
    if _unsafe_package_version(trimmed):
        return {"versionHash": sha256_hex(trimmed, 32), "redactionReason": "unsafe-package-version"}
    return {"packageVersion": trimmed, "version": trimmed}


def _unsafe_package_version(value: str) -> bool:
    lower = value.lower()
    return (
        "://" in value
        or "\\" in value
        or value.startswith("/")
        or value.startswith("./")
        or value.startswith("../")
        or lower.startswith("file:")
        or lower.startswith("git+")
        or "${" in value
        or "$(" in value
        or "%" in value
    )


def _package_manager(source: str) -> str:
    if source == "pyproject.toml":
        return "pyproject"
    if source == "setup.cfg":
        return "setuptools"
    if source.startswith("requirements"):
        return "pip"
    return "python"


def _rel(path: Path, repo: Path) -> str:
    return str(path.resolve().relative_to(repo.resolve())).replace("\\", "/")
