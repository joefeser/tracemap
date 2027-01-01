from __future__ import annotations

import importlib.util
import subprocess
from pathlib import Path

import pytest

from tracemap_py.constants import RuleIds, ScannerVersions
from tracemap_py.engine import make_options, scan


ROOT = Path(__file__).resolve().parents[3]


def _git_init(repo: Path) -> None:
    subprocess.run(["git", "init", "-q"], cwd=repo, check=True)
    subprocess.run(["git", "add", "."], cwd=repo, check=True)
    subprocess.run(
        ["git", "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture"],
        cwd=repo,
        check=True,
    )


def _write_files(repo: Path, files: dict[str, str]) -> None:
    repo.mkdir(parents=True, exist_ok=True)
    for rel, content in files.items():
        target = repo / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content, encoding="utf-8")
    _git_init(repo)


def _method_ids(facts) -> dict[str, str]:
    return {
        f.evidence.file_path: f.properties["targetSymbolId"]
        for f in facts
        if f.fact_type == "MethodDeclared"
    }


def _root_gaps(facts):
    return [
        f
        for f in facts
        if f.fact_type == "AnalysisGap"
        and f.rule_id == RuleIds.PY_BOUNDARY
        and f.evidence_tier == "Tier4Unknown"
        and f.properties.get("gapKind")
        in {
            "PythonAmbiguousPackageRoot",
            "PythonConflictingPackageRoot",
            "PythonUnsupportedPackageRoot",
        }
    ]


@pytest.mark.parametrize(
    ("label", "manifest_files"),
    [
        (
            "pyproject-setuptools-packages",
            {
                "pyproject.toml": (
                    '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                    '[tool.setuptools]\npackages = ["ns.alpha"]\n'
                ),
            },
        ),
        (
            "pyproject-setuptools-find",
            {
                "pyproject.toml": (
                    '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                    '[tool.setuptools.packages.find]\nwhere = ["."]\ninclude = ["ns*"]\n'
                ),
            },
        ),
        (
            "pyproject-setuptools-package-dir-dot",
            {
                "pyproject.toml": (
                    '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                    '[tool.setuptools.package-dir]\n"" = "."\n'
                ),
            },
        ),
        (
            "pyproject-setuptools-package-dir-explicit",
            {
                "pyproject.toml": (
                    '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                    '[tool.setuptools.package-dir]\n"ns.alpha" = "ns/alpha"\n'
                ),
            },
        ),
        (
            "setup-cfg-find-namespace",
            {
                "setup.cfg": (
                    "[metadata]\nname = ns-alpha\nversion = 1.0.0\n"
                    "[options]\npackages = find_namespace:\n"
                    "[options.packages.find]\nwhere = .\ninclude = ns*\n"
                ),
            },
        ),
        (
            "setup-cfg-explicit-packages",
            {
                "setup.cfg": (
                    "[metadata]\nname = ns-alpha\nversion = 1.0.0\n"
                    "[options]\npackages =\n    ns.alpha\n"
                ),
            },
        ),
        (
            "setup-cfg-package-dir-section",
            {
                "setup.cfg": (
                    "[metadata]\nname = ns-alpha\nversion = 1.0.0\n"
                    "[options.package_dir]\nns.alpha = ns/alpha\n"
                ),
            },
        ),
        (
            "pyproject-poetry-packages",
            {
                "pyproject.toml": (
                    '[tool.poetry]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                    'packages = [{ include = "ns" }]\n'
                ),
            },
        ),
        (
            "pyproject-flit-module",
            {
                "pyproject.toml": (
                    '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                    '[tool.flit.module]\nname = "ns.alpha"\n'
                ),
            },
        ),
        (
            "pyproject-hatch-packages",
            {
                "pyproject.toml": (
                    '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                    '[tool.hatch.build.targets.wheel]\npackages = ["ns"]\n'
                ),
            },
        ),
    ],
)
def test_flat_namespace_with_positive_packaging_evidence_preserves_prefix_and_import_agreement(
    tmp_path: Path,
    label: str,
    manifest_files: dict[str, str],
) -> None:
    repo = tmp_path / f"repo-{label}"
    files = {
        **manifest_files,
        "ns/alpha/__init__.py": "def init_fn() -> int:\n    return 1\n",
        "ns/alpha/util.py": "def run() -> int:\n    return 2\n",
        "ns/alpha/caller.py": (
            "from ns.alpha.util import run\n"
            "from ns.alpha import util as alpha_util\n"
            "import ns.alpha.util\n"
            "from .util import run as rel_run\n"
            "from . import util as rel_util\n\n"
            "def invoke() -> int:\n"
            "    return run() + alpha_util.run() + ns.alpha.util.run() + rel_run() + rel_util.run()\n"
        ),
    }
    _write_files(repo, files)
    _, facts = scan(make_options(str(repo), str(tmp_path / f"out-{label}")))

    ids = _method_ids(facts)
    assert ids["ns/alpha/__init__.py"] == "py:function:ns.alpha.init_fn"
    assert ids["ns/alpha/util.py"] == "py:function:ns.alpha.util.run"
    assert ids["ns/alpha/caller.py"] == "py:function:ns.alpha.caller.invoke"
    assert not any(sid == "py:function:alpha.util.run" for sid in ids.values())

    # Every import-derived call target agrees with the declared `ns.alpha.util.run` symbol.
    run_calls = [
        f
        for f in facts
        if f.fact_type == "CallEdge"
        and f.source_symbol == "ns.alpha.caller.invoke"
        and f.contract_element == "run"
    ]
    assert len(run_calls) == 5
    assert {f.target_symbol for f in run_calls} == {"ns.alpha.util.run"}

    assert _root_gaps(facts) == []


@pytest.mark.parametrize(
    ("label", "manifest_files"),
    [
        (
            "pyproject-setuptools-package-dir-lib",
            {
                "pyproject.toml": (
                    '[project]\nname = "demo"\nversion = "1.0.0"\n'
                    '[tool.setuptools.package-dir]\n"" = "lib"\n'
                ),
            },
        ),
        (
            "pyproject-setuptools-find-lib",
            {
                "pyproject.toml": (
                    '[project]\nname = "demo"\nversion = "1.0.0"\n'
                    '[tool.setuptools.packages.find]\nwhere = ["lib"]\n'
                ),
            },
        ),
        (
            "setup-cfg-package-dir-lib",
            {
                "setup.cfg": (
                    "[metadata]\nname = demo\nversion = 1.0.0\n"
                    "[options]\npackage_dir =\n    = lib\npackages = find:\n"
                    "[options.packages.find]\nwhere = lib\n"
                ),
            },
        ),
        (
            "pyproject-poetry-from-lib",
            {
                "pyproject.toml": (
                    '[tool.poetry]\nname = "demo"\nversion = "1.0.0"\n'
                    'packages = [{ include = "demo", from = "lib" }]\n'
                ),
            },
        ),
        (
            "pyproject-pdm-package-dir-lib",
            {
                "pyproject.toml": (
                    '[project]\nname = "demo"\nversion = "1.0.0"\n'
                    '[tool.pdm.build]\npackage-dir = "lib"\n'
                ),
            },
        ),
        (
            "pyproject-hatch-sources-lib",
            {
                "pyproject.toml": (
                    '[project]\nname = "demo"\nversion = "1.0.0"\n'
                    '[tool.hatch.build.targets.wheel]\nsources = ["lib"]\n'
                ),
            },
        ),
    ],
)
def test_custom_lib_source_root_keeps_demo_prefix_and_import_agreement(
    tmp_path: Path,
    label: str,
    manifest_files: dict[str, str],
) -> None:
    repo = tmp_path / f"repo-{label}"
    files = {
        **manifest_files,
        "lib/demo/__init__.py": "def init_fn() -> int:\n    return 1\n",
        "lib/demo/util.py": "def run() -> int:\n    return 2\n",
        "lib/demo/caller.py": (
            "from demo.util import run\n"
            "import demo.util\n"
            "from .util import run as rel_run\n\n"
            "def invoke() -> int:\n"
            "    return run() + demo.util.run() + rel_run()\n"
        ),
    }
    _write_files(repo, files)
    _, facts = scan(make_options(str(repo), str(tmp_path / f"out-{label}")))

    ids = _method_ids(facts)
    assert ids == {
        "lib/demo/__init__.py": "py:function:demo.init_fn",
        "lib/demo/util.py": "py:function:demo.util.run",
        "lib/demo/caller.py": "py:function:demo.caller.invoke",
    }
    assert not any("lib.demo" in sid for sid in ids.values())

    run_calls = [
        f
        for f in facts
        if f.fact_type == "CallEdge"
        and f.source_symbol == "demo.caller.invoke"
        and f.contract_element == "run"
    ]
    assert len(run_calls) == 3
    assert {f.target_symbol for f in run_calls} == {"demo.util.run"}
    assert _root_gaps(facts) == []


def test_custom_lib_root_also_preserves_nested_namespace_packages(tmp_path: Path) -> None:
    repo = tmp_path / "repo-lib-ns"
    _write_files(
        repo,
        {
            "pyproject.toml": (
                '[project]\nname = "ns-demo"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"" = "lib"\n'
            ),
            "lib/ns/alpha/__init__.py": "def init_fn() -> int:\n    return 1\n",
            "lib/ns/alpha/util.py": "def run() -> int:\n    return 2\n",
            "lib/ns/helper.py": "def help_fn() -> int:\n    return 3\n",
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-lib-ns")))

    assert _method_ids(facts) == {
        "lib/ns/alpha/__init__.py": "py:function:ns.alpha.init_fn",
        "lib/ns/alpha/util.py": "py:function:ns.alpha.util.run",
        "lib/ns/helper.py": "py:function:ns.helper.help_fn",
    }
    assert _root_gaps(facts) == []


def test_nested_projects_and_src_controls_are_isolated_from_root_manifest(tmp_path: Path) -> None:
    repo = tmp_path / "repo-monorepo"
    _write_files(
        repo,
        {
            "pyproject.toml": (
                '[project]\nname = "root-ns"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"" = "."\n'
            ),
            "ns/rootpkg/__init__.py": "",
            "ns/rootpkg/util.py": "def run() -> int:\n    return 1\n",
            "services/api/pyproject.toml": (
                '[project]\nname = "api"\nversion = "1.0.0"\n'
                '[tool.setuptools]\npackages = ["ns.api"]\n'
            ),
            "services/api/ns/api/__init__.py": "",
            "services/api/ns/api/handler.py": "def handle() -> int:\n    return 2\n",
            "services/worker/pyproject.toml": (
                '[project]\nname = "worker"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"" = "lib"\n'
            ),
            "services/worker/lib/worker/__init__.py": "",
            "services/worker/lib/worker/job.py": "def work() -> int:\n    return 3\n",
            "services/plain/pyproject.toml": '[project]\nname = "plain"\nversion = "1.0.0"\n',
            "services/plain/plain/__init__.py": "",
            "services/plain/plain/mod.py": "def run() -> int:\n    return 4\n",
            "services/srcproj/pyproject.toml": '[project]\nname = "srcproj"\nversion = "1.0.0"\n',
            "services/srcproj/src/ns/svc/__init__.py": "",
            "services/srcproj/src/ns/svc/app.py": "def serve() -> int:\n    return 5\n",
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-monorepo")))

    assert _method_ids(facts) == {
        "ns/rootpkg/util.py": "py:function:ns.rootpkg.util.run",
        "services/api/ns/api/handler.py": "py:function:ns.api.handler.handle",
        "services/worker/lib/worker/job.py": "py:function:worker.job.work",
        "services/plain/plain/mod.py": "py:function:plain.mod.run",
        "services/srcproj/src/ns/svc/app.py": "py:function:ns.svc.app.serve",
    }
    assert _root_gaps(facts) == []


def test_flat_namespace_without_positive_packaging_evidence_exposes_uncertainty(tmp_path: Path) -> None:
    # 1) Bare pyproject.toml without package/root metadata
    bare_repo = tmp_path / "repo-bare"
    _write_files(
        bare_repo,
        {
            "pyproject.toml": '[project]\nname = "demo"\nversion = "1.0.0"\n',
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    bare_manifest, bare_facts = scan(make_options(str(bare_repo), str(tmp_path / "out-bare")))
    bare_gaps = _root_gaps(bare_facts)
    assert any(
        g.properties.get("gapKind") == "PythonAmbiguousPackageRoot"
        and g.properties.get("candidateRoots") == ".;ns"
        and g.properties.get("packagePath") == "ns/alpha"
        for g in bare_gaps
    )
    assert any(item.startswith("PythonAmbiguousPackageRoot:") for item in bare_manifest.known_gaps)

    # 2) setup.py-only repo must NEVER execute setup.py and must expose root uncertainty
    sentinel = tmp_path / "setup-executed.txt"
    setup_py_repo = tmp_path / "repo-setup-py"
    _write_files(
        setup_py_repo,
        {
            "setup.py": (
                f"from pathlib import Path\n"
                f"Path({str(sentinel)!r}).write_text('executed')\n"
                "raise RuntimeError('setup.py must never be executed')\n"
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, setup_facts = scan(make_options(str(setup_py_repo), str(tmp_path / "out-setup-py")))
    assert not sentinel.exists()
    assert any(
        g.properties.get("gapKind") == "PythonAmbiguousPackageRoot"
        and g.properties.get("reason") == "dynamic-setup-py-package-root-unproven"
        for g in _root_gaps(setup_facts)
    )

    # 3) setup.cfg `packages = find:` explicitly disables namespace discovery -> insufficient for ns/alpha
    find_non_ns_repo = tmp_path / "repo-find-non-ns"
    _write_files(
        find_non_ns_repo,
        {
            "setup.cfg": (
                "[metadata]\nname = demo\nversion = 1.0.0\n"
                "[options]\npackages = find:\n"
                "[options.packages.find]\nwhere = .\n"
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, find_non_ns_facts = scan(make_options(str(find_non_ns_repo), str(tmp_path / "out-find-non-ns")))
    assert any(g.properties.get("gapKind") == "PythonAmbiguousPackageRoot" for g in _root_gaps(find_non_ns_facts))

    # 4) Positive evidence for `ns.alpha` does NOT silently claim an undeclared sibling `extra/beta`
    partial_repo = tmp_path / "repo-partial"
    _write_files(
        partial_repo,
        {
            "pyproject.toml": (
                '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                '[tool.setuptools]\npackages = ["ns.alpha"]\n'
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
            "extra/beta/__init__.py": "",
            "extra/beta/mod.py": "def run() -> int:\n    return 2\n",
        },
    )
    _, partial_facts = scan(make_options(str(partial_repo), str(tmp_path / "out-partial")))
    partial_ids = _method_ids(partial_facts)
    assert partial_ids["ns/alpha/util.py"] == "py:function:ns.alpha.util.run"
    partial_gaps = _root_gaps(partial_facts)
    assert len(partial_gaps) == 1
    assert partial_gaps[0].properties.get("gapKind") == "PythonAmbiguousPackageRoot"
    assert partial_gaps[0].properties.get("packagePath") == "extra/beta"

    # 5) pyproject.toml packages.find with namespaces = false -> insufficient for ns/alpha
    pyproj_non_ns = tmp_path / "repo-pyproj-non-ns"
    _write_files(
        pyproj_non_ns,
        {
            "pyproject.toml": (
                '[project]\nname = "demo"\nversion = "1.0.0"\n'
                '[tool.setuptools.packages.find]\nwhere = ["."]\nnamespaces = false\n'
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, pyproj_non_ns_facts = scan(make_options(str(pyproj_non_ns), str(tmp_path / "out-pyproj-non-ns")))
    assert any(g.properties.get("gapKind") == "PythonAmbiguousPackageRoot" for g in _root_gaps(pyproj_non_ns_facts))

    # 6) Oversized pyproject.toml skipped by max_file_byte_size -> metadata unavailable -> ambiguity exposed
    oversized_repo = tmp_path / "repo-oversized"
    _write_files(
        oversized_repo,
        {
            "pyproject.toml": (
                '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                '[tool.setuptools]\npackages = ["ns.alpha"]\n'
                + ("# padding\n" * 40)
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, oversized_facts = scan(make_options(str(oversized_repo), str(tmp_path / "out-oversized"), max_file_byte_size=128))
    assert any(
        g.properties.get("gapKind") == "PythonAmbiguousPackageRoot"
        and g.properties.get("reason") == "skipped-or-unparseable-metadata-package-root-unproven"
        for g in _root_gaps(oversized_facts)
    )


def test_conflicting_static_metadata_exposes_conflict_gap(tmp_path: Path) -> None:
    # 1) pyproject.toml declares ns.alpha at `.` while setup.cfg declares package_dir = ns
    conflict_repo = tmp_path / "repo-conflict-files"
    _write_files(
        conflict_repo,
        {
            "pyproject.toml": (
                '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                '[tool.setuptools]\npackages = ["ns.alpha"]\n'
            ),
            "setup.cfg": (
                "[metadata]\nname = ns-alpha\nversion = 1.0.0\n"
                "[options]\npackage_dir =\n    = ns\n"
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    conflict_manifest, conflict_facts = scan(make_options(str(conflict_repo), str(tmp_path / "out-conflict-files")))
    assert any(
        g.properties.get("gapKind") == "PythonConflictingPackageRoot"
        for g in _root_gaps(conflict_facts)
    )
    assert any(item.startswith("PythonConflictingPackageRoot:") for item in conflict_manifest.known_gaps)

    # 2) package-dir points to `lib` while packages.find where points to `.` covering `lib/demo`
    conflict_internal = tmp_path / "repo-conflict-internal"
    _write_files(
        conflict_internal,
        {
            "pyproject.toml": (
                '[project]\nname = "demo"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"" = "lib"\n'
                '[tool.setuptools.packages.find]\nwhere = ["."]\n'
            ),
            "lib/demo/__init__.py": "",
            "lib/demo/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, internal_facts = scan(make_options(str(conflict_internal), str(tmp_path / "out-conflict-internal")))
    assert any(
        g.properties.get("gapKind") == "PythonConflictingPackageRoot"
        for g in _root_gaps(internal_facts)
    )

    # 3) Declared root itself contains __init__.py
    pkg_root = tmp_path / "repo-root-is-pkg"
    _write_files(
        pkg_root,
        {
            "pyproject.toml": (
                '[project]\nname = "demo"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"" = "demo"\n'
            ),
            "demo/__init__.py": "",
            "demo/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, pkg_root_facts = scan(make_options(str(pkg_root), str(tmp_path / "out-root-is-pkg")))
    assert any(
        g.properties.get("gapKind") == "PythonConflictingPackageRoot"
        and g.properties.get("reason") == "declared-root-is-package"
        for g in _root_gaps(pkg_root_facts)
    )

    # 4) Conflicting default source roots across pyproject.toml (`lib`) and setup.cfg (`alt`)
    conflict_default = tmp_path / "repo-conflict-default"
    _write_files(
        conflict_default,
        {
            "pyproject.toml": (
                '[project]\nname = "demo"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"" = "lib"\n'
            ),
            "setup.cfg": (
                "[metadata]\nname = demo\nversion = 1.0.0\n"
                "[options]\npackage_dir =\n    = alt\n"
            ),
            "lib/demo/__init__.py": "",
            "lib/demo/util.py": "def run() -> int:\n    return 1\n",
            "alt/other.py": "def other() -> int:\n    return 2\n",
        },
    )
    _, conflict_default_facts = scan(make_options(str(conflict_default), str(tmp_path / "out-conflict-default")))
    assert any(
        g.properties.get("gapKind") == "PythonConflictingPackageRoot"
        and g.properties.get("reason") == "conflicting-default-source-roots"
        and g.properties.get("candidateRoots") == "alt;lib"
        for g in _root_gaps(conflict_default_facts)
    )


def test_unsupported_or_unsafe_package_root_metadata_emits_safe_gaps(tmp_path: Path) -> None:
    # 1) Non-identity package-dir mapping (`"demo" = "renamed_dir"`)
    remap_repo = tmp_path / "repo-remap"
    _write_files(
        remap_repo,
        {
            "pyproject.toml": (
                '[project]\nname = "demo"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"demo" = "renamed_dir"\n'
            ),
            "renamed_dir/__init__.py": "",
            "renamed_dir/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, remap_facts = scan(make_options(str(remap_repo), str(tmp_path / "out-remap")))
    assert any(
        g.properties.get("gapKind") == "PythonUnsupportedPackageRoot"
        and g.properties.get("reason") == "non-identity-package-dir-mapping"
        for g in _root_gaps(remap_facts)
    )

    # 2) Repo-escaping / absolute path in package-dir must never leak raw path into facts or gaps
    escape_repo = tmp_path / "repo-escape"
    _write_files(
        escape_repo,
        {
            "pyproject.toml": (
                '[project]\nname = "demo"\nversion = "1.0.0"\n'
                '[tool.setuptools.package-dir]\n"" = "/tmp/secret-outside-root"\n'
            ),
            "demo/__init__.py": "",
            "demo/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    escape_manifest, escape_facts = scan(make_options(str(escape_repo), str(tmp_path / "out-escape")))
    assert any(
        g.properties.get("gapKind") == "PythonUnsupportedPackageRoot"
        and g.properties.get("reason") == "declared-root-escapes-repo"
        for g in _root_gaps(escape_facts)
    )
    serialized = " ".join(str(f.to_json()) for f in escape_facts) + " ".join(escape_manifest.known_gaps)
    assert "secret-outside-root" not in serialized

    # 3) Poetry `to=` remap, Hatch non-empty sources remap, missing declared root, and malformed `where`
    unsupported_cases = [
        (
            "poetry-to",
            '[tool.poetry]\nname = "demo"\nversion = "1.0.0"\npackages = [{ include = "demo", to = "relocated" }]\n',
            "unsupported-poetry-package-to-remap",
        ),
        (
            "hatch-remap",
            '[project]\nname = "demo"\nversion = "1.0.0"\n[tool.hatch.build.targets.wheel.sources]\n"src_a" = "pkg_b"\n',
            "unsupported-hatch-sources-remap",
        ),
        (
            "missing-root",
            '[project]\nname = "demo"\nversion = "1.0.0"\n[tool.setuptools.package-dir]\n"" = "nonexistent_dir"\n',
            "declared-root-missing",
        ),
        (
            "malformed-where",
            '[project]\nname = "demo"\nversion = "1.0.0"\n[tool.setuptools.packages.find]\nwhere = "lib"\n',
            "invalid-static-package-root-config",
        ),
    ]
    for case_name, pyproject_body, expected_reason in unsupported_cases:
        case_repo = tmp_path / f"repo-{case_name}"
        _write_files(
            case_repo,
            {
                "pyproject.toml": pyproject_body,
                "demo/__init__.py": "",
                "demo/util.py": "def run() -> int:\n    return 1\n",
            },
        )
        _, case_facts = scan(make_options(str(case_repo), str(tmp_path / f"out-{case_name}")))
        assert any(
            g.properties.get("gapKind") == "PythonUnsupportedPackageRoot"
            and g.properties.get("reason") == expected_reason
            for g in _root_gaps(case_facts)
        )


def test_no_metadata_flag_disables_static_root_parsing_and_exposes_uncertainty(tmp_path: Path) -> None:
    repo = tmp_path / "repo-no-meta"
    _write_files(
        repo,
        {
            "pyproject.toml": (
                '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                '[tool.setuptools]\npackages = ["ns.alpha"]\n'
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-no-meta"), no_metadata=True))
    assert any(
        g.properties.get("gapKind") == "PythonAmbiguousPackageRoot"
        and g.properties.get("reason") == "metadata-disabled-package-root-unproven"
        for g in _root_gaps(facts)
    )


def test_namespace_root_outputs_are_deterministic_and_conformant(tmp_path: Path) -> None:
    spec = importlib.util.spec_from_file_location("validate_adapter_artifacts", ROOT / "scripts/validate-adapter-artifacts.py")
    assert spec is not None and spec.loader is not None
    validator = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(validator)

    repo = tmp_path / "repo-ns-det"
    _write_files(
        repo,
        {
            "pyproject.toml": (
                '[project]\nname = "ns-alpha"\nversion = "1.0.0"\n'
                '[tool.setuptools]\npackages = ["ns.alpha"]\n'
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
            "extra/beta/__init__.py": "",
            "extra/beta/mod.py": "def run() -> int:\n    return 2\n",
        },
    )
    out1 = tmp_path / "out1"
    out2 = tmp_path / "out2"
    m1, f1 = scan(make_options(str(repo), str(out1)))
    m2, f2 = scan(make_options(str(repo), str(out2)))

    assert m1.scanner_version == ScannerVersions.TRACE_MAP_PY == "python-adapter/0.5.0"
    assert m1.scan_id == m2.scan_id
    assert m1.source_snapshot_digest == m2.source_snapshot_digest
    assert [f.to_json() for f in f1] == [f.to_json() for f in f2]
    assert validator.validate_output(out1) == []
    assert validator.validate_output(out2) == []


def test_setup_cfg_percent_encoded_url_does_not_abort_root_discovery(tmp_path: Path) -> None:
    repo = tmp_path / "repo-setup-cfg-percent"
    _write_files(
        repo,
        {
            "setup.cfg": (
                "[metadata]\nname = ns-alpha\nversion = 1.0.0\n"
                "[options]\n"
                "install_requires =\n"
                "    demo @ https://example.org/demo%20pkg.whl\n"
                "packages = find_namespace:\n"
                "[options.packages.find]\n"
                "where = .\n"
                "include = ns*\n"
            ),
            "ns/alpha/__init__.py": "",
            "ns/alpha/util.py": "def run() -> int:\n    return 1\n",
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-setup-cfg-percent")))

    ids = _method_ids(facts)
    assert ids["ns/alpha/util.py"] == "py:function:ns.alpha.util.run"
    assert _root_gaps(facts) == []


def test_relative_import_beyond_top_level_package_fails_closed(tmp_path: Path) -> None:
    repo = tmp_path / "repo-rel-import-bounds"
    _write_files(
        repo,
        {
            "pyproject.toml": (
                '[project]\nname = "rel-bounds"\nversion = "1.0.0"\n'
                '[tool.setuptools]\npackages = ["a", "ns.alpha"]\n'
            ),
            "standalone.py": (
                "from .util import run as bad_top_1\n"
                "from ..util import run as bad_top_2\n"
                "def call_top() -> int:\n"
                "    return bad_top_1() + bad_top_2()\n"
            ),
            "a/__init__.py": (
                "from .util import run as ok_init\n"
                "from ..util import run as bad_init\n"
                "def call_init() -> int:\n"
                "    return ok_init() + bad_init()\n"
            ),
            "a/util.py": "def run() -> int:\n    return 1\n",
            "a/caller.py": (
                "from .util import run as ok_caller\n"
                "from ..util import run as bad_caller\n"
                "def call_a() -> int:\n"
                "    return ok_caller() + bad_caller()\n"
            ),
            "ns/alpha/__init__.py": (
                "from .util import run as ok_ns_init\n"
                "from ..beta import run as ok_ns_parent\n"
                "from ...util import run as bad_ns_init\n"
                "def call_ns_init() -> int:\n"
                "    return ok_ns_init() + ok_ns_parent() + bad_ns_init()\n"
            ),
            "ns/alpha/util.py": "def run() -> int:\n    return 2\n",
            "ns/alpha/caller.py": (
                "from .util import run as ok_ns_caller\n"
                "from ..beta import run as ok_ns_sibling\n"
                "from ...util import run as bad_ns_caller\n"
                "def call_ns() -> int:\n"
                "    return ok_ns_caller() + ok_ns_sibling() + bad_ns_caller()\n"
            ),
        },
    )
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-rel-import-bounds")))

    calls_by_source: dict[str, set[str]] = {}
    for fact in facts:
        if fact.fact_type == "CallEdge" and fact.source_symbol:
            calls_by_source.setdefault(fact.source_symbol, set()).add(fact.target_symbol or "")

    # Out-of-bounds relative imports remain unresolved local names (never fabricated top-level `util.run`).
    assert calls_by_source["standalone.call_top"] == {"bad_top_1", "bad_top_2"}
    assert calls_by_source["a.call_init"] == {"a.util.run", "bad_init"}
    assert calls_by_source["a.caller.call_a"] == {"a.util.run", "bad_caller"}
    assert calls_by_source["ns.alpha.call_ns_init"] == {"ns.alpha.util.run", "ns.beta.run", "bad_ns_init"}
    assert calls_by_source["ns.alpha.caller.call_ns"] == {"ns.alpha.util.run", "ns.beta.run", "bad_ns_caller"}
