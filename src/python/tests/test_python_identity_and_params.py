from __future__ import annotations

import inspect
import sqlite3
import subprocess
from pathlib import Path

from tracemap_py.engine import make_options, scan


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


def test_tm_py_1_src_and_regular_package_roots_avoid_collisions_and_leading_dots(tmp_path: Path) -> None:
    for layout, prefix in (("src", "src/"), ("regular", "")):
        repo = tmp_path / f"repo-{layout}"
        files = {
            "pyproject.toml": '[project]\nname = "demo"\nversion = "1.0.0"\n',
            f"{prefix}demo/__init__.py": "def init_fn() -> int:\n    return 1\n",
            f"{prefix}demo/alpha/__init__.py": "def init_fn() -> int:\n    return 2\n",
            f"{prefix}demo/alpha/util.py": "def run() -> int:\n    return 10\n",
            f"{prefix}demo/beta/__init__.py": "",
            f"{prefix}demo/beta/util.py": "def run() -> int:\n    return 20\n",
            f"{prefix}standalone.py": "def run() -> int:\n    return 30\n",
        }
        _write_files(repo, files)
        _, facts = scan(make_options(str(repo), str(tmp_path / f"out-{layout}")))

        by_file = {
            f.evidence.file_path: f.properties["targetSymbolId"]
            for f in facts
            if f.fact_type == "MethodDeclared"
        }
        assert by_file[f"{prefix}demo/__init__.py"] == "py:function:demo.init_fn"
        assert by_file[f"{prefix}demo/alpha/__init__.py"] == "py:function:demo.alpha.init_fn"
        assert by_file[f"{prefix}demo/alpha/util.py"] == "py:function:demo.alpha.util.run"
        assert by_file[f"{prefix}demo/beta/util.py"] == "py:function:demo.beta.util.run"
        assert by_file[f"{prefix}standalone.py"] == "py:function:standalone.run"
        assert all(":." not in sid for sid in by_file.values())


def test_tm_py_1_namespace_packages_src_package_and_ambiguous_roots(tmp_path: Path) -> None:
    # PEP 420 namespace packages under src/ and flat root
    ns_src = tmp_path / "ns-src"
    _write_files(
        ns_src,
        {
            "src/ns/alpha/util.py": "def run() -> int:\n    return 1\n",
            "src/ns/beta/util.py": "def run() -> int:\n    return 2\n",
        },
    )
    _, ns_src_facts = scan(make_options(str(ns_src), str(tmp_path / "out-ns-src")))
    ns_ids = {f.evidence.file_path: f.properties["targetSymbolId"] for f in ns_src_facts if f.fact_type == "MethodDeclared"}
    assert ns_ids == {
        "src/ns/alpha/util.py": "py:function:ns.alpha.util.run",
        "src/ns/beta/util.py": "py:function:ns.beta.util.run",
    }

    # Package literally named `src` (src/__init__.py exists) must not produce leading-dot IDs
    pkg_src = tmp_path / "pkg-src"
    _write_files(
        pkg_src,
        {
            "src/__init__.py": "def init_fn() -> int:\n    return 1\n",
            "src/sub.py": "def run() -> int:\n    return 2\n",
        },
    )
    _, pkg_src_facts = scan(make_options(str(pkg_src), str(tmp_path / "out-pkg-src")))
    pkg_src_ids = {f.evidence.file_path: f.properties["targetSymbolId"] for f in pkg_src_facts if f.fact_type == "MethodDeclared"}
    assert pkg_src_ids == {
        "src/__init__.py": "py:function:src.init_fn",
        "src/sub.py": "py:function:src.sub.run",
    }

    # Ambiguous duplicate module across src/demo/util.py and demo/util.py must surface uncertainty
    ambig = tmp_path / "ambig"
    _write_files(
        ambig,
        {
            "src/demo/__init__.py": "",
            "src/demo/util.py": "def run() -> int:\n    return 1\n",
            "demo/__init__.py": "",
            "demo/util.py": "def run() -> int:\n    return 2\n",
        },
    )
    _, ambig_facts = scan(make_options(str(ambig), str(tmp_path / "out-ambig")))
    assert any(
        f.fact_type == "AnalysisGap"
        and f.evidence_tier == "Tier4Unknown"
        and f.properties.get("gapKind") == "PythonAmbiguousModuleRoot"
        for f in ambig_facts
    )

    # Root-level __init__.py must avoid leading-dot IDs and surface ambiguity
    root_init = tmp_path / "root-init"
    _write_files(root_init, {"__init__.py": "def init_fn() -> int:\n    return 1\n"})
    _, root_init_facts = scan(make_options(str(root_init), str(tmp_path / "out-root-init")))
    root_fn = next(f for f in root_init_facts if f.fact_type == "MethodDeclared")
    assert root_fn.properties["targetSymbolId"] == "py:function:__init__.init_fn"
    assert ":." not in root_fn.properties["targetSymbolId"]
    assert any(
        f.fact_type == "AnalysisGap"
        and f.evidence_tier == "Tier4Unknown"
        and f.properties.get("gapKind") == "PythonRootPackageInitAmbiguous"
        for f in root_init_facts
    )


def test_tm_py_2_tracks_all_parameter_kinds_defaults_receivers_ordinals_and_field_aliases(tmp_path: Path) -> None:
    source = (
        "class Box:\n"
        "    def __init__(self, a: int, /, b: str = 'x', *args: int, flag: bool, opt: str = 'y', **kwargs: object) -> None:\n"
        "        local_val = 42\n"
        "        self.a = a\n"
        "        self.b = b\n"
        "        self.args = args\n"
        "        self.flag = flag\n"
        "        self.opt = opt\n"
        "        self.kwargs = kwargs\n"
        "        self.other = local_val\n\n"
        "    @classmethod\n"
        "    def build(cls, key: str, /, *, strict: bool = True) -> None:\n"
        "        pass\n\n"
        "    @staticmethod\n"
        "    def helper(first: int, /, second: int = 1) -> int:\n"
        "        return first + second\n\n"
        "def standalone_fn(a: int, /, b: str = 'z', *, flag: bool = False) -> None:\n"
        "    alias_a = a\n"
        "    alias_flag = flag\n"
        "    sink(a, b)\n"
    )
    # Independent Python runtime inspect.signature oracle
    ns: dict[str, object] = {}
    exec(source, ns)
    oracle_params = list(inspect.signature(ns["Box"].__init__).parameters.values())  # type: ignore[attr-defined]

    repo = tmp_path / "repo-params"
    _write_files(repo, {"standalone.py": source})
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-params")))

    init_params = sorted(
        [f for f in facts if f.fact_type == "ParameterDeclared" and f.source_symbol == "standalone.Box.__init__"],
        key=lambda f: int(f.properties["parameterOrdinal"]),
    )
    assert [f.properties["parameterName"] for f in init_params] == [p.name for p in oracle_params]
    assert [int(f.properties["parameterOrdinal"]) for f in init_params] == list(range(len(oracle_params)))
    assert [f.properties["parameterKind"] for f in init_params] == [p.kind.name.lower() for p in oracle_params]
    assert [f.properties["hasDefault"] for f in init_params] == [
        "true" if p.default is not inspect.Parameter.empty else "false" for p in oracle_params
    ]
    assert [f.properties["isReceiver"] for f in init_params] == ["true", "false", "false", "false", "false", "false", "false"]

    aliases = {
        f.properties["originSymbol"]: f.properties["originSymbolKind"]
        for f in facts
        if f.fact_type == "FieldAlias" and f.source_symbol == "standalone.Box.__init__"
    }
    assert aliases == {
        "a": "parameter",
        "b": "parameter",
        "args": "parameter",
        "flag": "parameter",
        "opt": "parameter",
        "kwargs": "parameter",
        "local_val": "name",
    }

    # @classmethod receiver vs @staticmethod non-receiver vs top-level function non-receiver
    cls_params = sorted(
        [f for f in facts if f.fact_type == "ParameterDeclared" and f.source_symbol == "standalone.Box.build"],
        key=lambda f: int(f.properties["parameterOrdinal"]),
    )
    assert [(f.properties["parameterName"], f.properties["isReceiver"]) for f in cls_params] == [
        ("cls", "true"),
        ("key", "false"),
        ("strict", "false"),
    ]
    static_params = sorted(
        [f for f in facts if f.fact_type == "ParameterDeclared" and f.source_symbol == "standalone.Box.helper"],
        key=lambda f: int(f.properties["parameterOrdinal"]),
    )
    assert [(f.properties["parameterName"], f.properties["isReceiver"]) for f in static_params] == [
        ("first", "false"),
        ("second", "false"),
    ]
    fn_params = sorted(
        [f for f in facts if f.fact_type == "ParameterDeclared" and f.source_symbol == "standalone.standalone_fn"],
        key=lambda f: int(f.properties["parameterOrdinal"]),
    )
    assert [(f.properties["parameterName"], f.properties["parameterKind"], f.properties["hasDefault"], f.properties["isReceiver"]) for f in fn_params] == [
        ("a", "positional_only", "false", "false"),
        ("b", "positional_or_keyword", "true", "false"),
        ("flag", "keyword_only", "true", "false"),
    ]
    local_aliases = {
        f.properties["aliasSymbol"]: f.properties["originSymbolKind"]
        for f in facts
        if f.fact_type == "LocalAlias" and f.source_symbol == "standalone.standalone_fn"
    }
    assert local_aliases == {"alias_a": "parameter", "alias_flag": "parameter"}


def test_tm_py_3_lexical_scoping_mixed_nesting_joins_and_shadowing_controls(tmp_path: Path) -> None:
    source = (
        "class TopBox:\n"
        "    pass\n\n"
        "def step() -> int:\n"
        "    return 0\n\n"
        "def outer_one() -> int:\n"
        "    class LocalBox:\n"
        "        def tag(self) -> int:\n"
        "            return 1\n"
        "    def step() -> int:\n"
        "        return 1\n"
        "    box = LocalBox()\n"
        "    return step() + box.tag()\n\n"
        "def outer_two() -> int:\n"
        "    class LocalBox:\n"
        "        def tag(self) -> int:\n"
        "            return 2\n"
        "    def step() -> int:\n"
        "        return 2\n"
        "    box = LocalBox()\n"
        "    return step() + box.tag()\n\n"
        "class Service:\n"
        "    def make(self) -> int:\n"
        "        class LocalBox:\n"
        "            def build(self) -> int:\n"
        "                def inner() -> int:\n"
        "                    return 3\n"
        "                return inner()\n"
        "        return LocalBox().build()\n\n"
        "def calls_module_step() -> int:\n"
        "    return step()\n\n"
        "def param_shadows_step(step) -> int:\n"
        "    return step()\n\n"
        "def local_shadows_step() -> int:\n"
        "    step = get_other()\n"
        "    return step()\n\n"
        "def conditional_redef(flag: bool) -> int:\n"
        "    if flag:\n"
        "        def step() -> int:\n"
        "            return 10\n"
        "    else:\n"
        "        def step() -> int:\n"
        "            return 20\n"
        "    return step()\n"
    )
    # Independent Python runtime __qualname__ oracle
    ns: dict[str, object] = {}
    exec(source, ns)
    assert ns["TopBox"].__qualname__ == "TopBox"  # type: ignore[attr-defined]
    assert ns["Service"].make.__qualname__ == "Service.make"  # type: ignore[attr-defined]

    repo = tmp_path / "repo-locals"
    _write_files(repo, {"standalone.py": source})
    out = tmp_path / "out-locals"
    _, facts = scan(make_options(str(repo), str(out)))

    # Module-level IDs preserved unchanged
    type_ids = {f.properties["targetSymbolId"] for f in facts if f.fact_type == "TypeDeclared"}
    method_ids = {f.properties["targetSymbolId"] for f in facts if f.fact_type == "MethodDeclared"}
    assert "py:class:standalone.TopBox" in type_ids
    assert "py:function:standalone.step" in method_ids
    assert "py:function:standalone.Service.make" in method_ids

    # Local classes and functions include enclosing lexical owners matching PEP 3155 __qualname__
    assert "py:class:standalone.outer_one.<locals>.LocalBox" in type_ids
    assert "py:class:standalone.outer_two.<locals>.LocalBox" in type_ids
    assert "py:class:standalone.Service.make.<locals>.LocalBox" in type_ids
    assert "py:function:standalone.outer_one.<locals>.step" in method_ids
    assert "py:function:standalone.outer_two.<locals>.step" in method_ids
    assert "py:function:standalone.outer_one.<locals>.LocalBox.tag" in method_ids
    assert "py:function:standalone.outer_two.<locals>.LocalBox.tag" in method_ids
    assert "py:function:standalone.Service.make.<locals>.LocalBox.build.<locals>.inner" in method_ids

    # Call joins respect lexical scoping and shadowing controls
    call_edges = [f for f in facts if f.fact_type == "CallEdge"]
    call_from = lambda src, callee: next(f for f in call_edges if f.source_symbol == src and f.contract_element == callee)

    assert call_from("standalone.outer_one", "step").properties.get("targetSymbolId") == "py:function:standalone.outer_one.<locals>.step"
    assert call_from("standalone.outer_two", "step").properties.get("targetSymbolId") == "py:function:standalone.outer_two.<locals>.step"
    assert call_from("standalone.outer_one", "LocalBox").properties.get("targetSymbolId") == "py:class:standalone.outer_one.<locals>.LocalBox"
    assert call_from("standalone.outer_two", "LocalBox").properties.get("targetSymbolId") == "py:class:standalone.outer_two.<locals>.LocalBox"
    assert call_from("standalone.Service.make.<locals>.LocalBox.build", "inner").properties.get("targetSymbolId") == "py:function:standalone.Service.make.<locals>.LocalBox.build.<locals>.inner"
    assert call_from("standalone.calls_module_step", "step").properties.get("targetSymbolId") == "py:function:standalone.step"
    # Shadowed by parameter or local variable must NOT falsely join module-level step
    assert "targetSymbolId" not in call_from("standalone.param_shadows_step", "step").properties
    assert "targetSymbolId" not in call_from("standalone.local_shadows_step", "step").properties
    assert "targetSymbolId" not in call_from("standalone.conditional_redef", "step").properties

    # Verify SQLite persisted symbol joins
    with sqlite3.connect(out / "index.sqlite") as con:
        occ_kinds = {
            row[0]
            for row in con.execute(
                "select occurrence_kind from symbol_occurrences where symbol_id = ?",
                ("py:function:standalone.outer_one.<locals>.step",),
            )
        }
        assert {"MethodDeclared", "CallEdge"} <= occ_kinds


def test_tm_py_3_review_regressions_lambda_comprehension_match_walrus_global_nonlocal_and_class_body(tmp_path: Path) -> None:
    source = (
        "class TopBox:\n"
        "    pass\n\n"
        "def step() -> int:\n"
        "    return 0\n\n"
        "def other() -> int:\n"
        "    return 99\n\n"
        "def lambda_shadow() -> int:\n"
        "    return (lambda step: step())(other)\n\n"
        "def comp_shadow() -> list[int]:\n"
        "    return [step() for step in [other]]\n\n"
        "def match_capture_shadow(payload: dict[str, object]) -> int:\n"
        "    match payload:\n"
        "        case {'callback': step}:\n"
        "            return step()\n"
        "    return 0\n\n"
        "def match_star_shadow(items: list[object]) -> int:\n"
        "    match items:\n"
        "        case [*step]:\n"
        "            return step()\n"
        "    return 0\n\n"
        "def walrus_shadow() -> int:\n"
        "    if (step := other):\n"
        "        return step()\n"
        "    return 0\n\n"
        "def global_directive_outer() -> int:\n"
        "    def step() -> int:\n"
        "        return 1\n"
        "    def inner() -> int:\n"
        "        global step\n"
        "        return step()\n"
        "    return inner()\n\n"
        "def nonlocal_rebind_outer() -> int:\n"
        "    def step() -> int:\n"
        "        return 1\n"
        "    def inner() -> int:\n"
        "        nonlocal step\n"
        "        step = other\n"
        "        return step()\n"
        "    return inner()\n\n"
        "class ClassBodyDef:\n"
        "    def step() -> int:\n"
        "        return 7\n"
        "    result = step()\n\n"
        "class ClassBodyShadow:\n"
        "    step = other\n"
        "    TopBox = other\n"
        "    res_fn = step()\n"
        "    res_cls = TopBox()\n"
        "    def method_sees_module(self) -> int:\n"
        "        return step()\n"
    )
    repo = tmp_path / "repo-py-review"
    _write_files(repo, {"standalone.py": source})
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-py-review")))

    call_edges = [f for f in facts if f.fact_type == "CallEdge"]
    call_from = lambda src, callee: next(f for f in call_edges if f.source_symbol == src and f.contract_element == callee)

    # Lambda, comprehension, match captures, walrus, global, and nonlocal must NOT falsely bind
    assert "targetSymbolId" not in call_from("standalone.lambda_shadow", "step").properties
    assert "targetSymbolId" not in call_from("standalone.comp_shadow", "step").properties
    assert "targetSymbolId" not in call_from("standalone.match_capture_shadow", "step").properties
    assert "targetSymbolId" not in call_from("standalone.match_star_shadow", "step").properties
    assert "targetSymbolId" not in call_from("standalone.walrus_shadow", "step").properties
    assert "targetSymbolId" not in call_from("standalone.global_directive_outer.<locals>.inner", "step").properties
    assert "targetSymbolId" not in call_from("standalone.nonlocal_rebind_outer.<locals>.inner", "step").properties

    # Direct class-body call to class-local def binds to ClassBodyDef.step (not module step)
    assert call_from("standalone.ClassBodyDef", "step").properties.get("targetSymbolId") == "py:function:standalone.ClassBodyDef.step"

    # Direct class-body shadow fails closed on both CallEdge and ObjectCreated
    assert "targetSymbolId" not in call_from("standalone.ClassBodyShadow", "step").properties
    assert "targetSymbolId" not in call_from("standalone.ClassBodyShadow", "TopBox").properties
    class_body_obj = next(
        f for f in facts if f.fact_type == "ObjectCreated" and f.source_symbol == "standalone.ClassBodyShadow" and f.contract_element == "TopBox"
    )
    assert "targetSymbolId" not in class_body_obj.properties

    # Method inside ClassBodyShadow skips class body per Python LEGB and still resolves module-level step
    assert call_from("standalone.ClassBodyShadow.method_sees_module", "step").properties.get("targetSymbolId") == "py:function:standalone.step"


def test_class_body_definition_order_and_enclosing_scope_decorators(tmp_path: Path) -> None:
    source = (
        "def step():\n"
        "    return lambda fn: fn\n\n"
        "def other():\n"
        "    return 0\n\n"
        "class OrderedBox:\n"
        "    before = step()\n"
        "    def step():\n"
        "        return 2\n"
        "    after = step()\n"
        "    step = other\n"
        "    after_rebind = step()\n\n"
        "@step()\n"
        "def wrapped():\n"
        "    def step():\n"
        "        return 3\n"
        "    return step()\n\n"
        "def enclosing_factory():\n"
        "    def step():\n"
        "        return lambda fn: fn\n"
        "    @step()\n"
        "    def nested():\n"
        "        def step():\n"
        "            return 4\n"
        "        return step()\n"
        "    return nested\n"
    )
    repo = tmp_path / "repo-py-order-dec"
    _write_files(repo, {"sample.py": source})
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-py-order-dec")))

    call_edges = [f for f in facts if f.fact_type == "CallEdge" and f.contract_element == "step"]
    by_line = {f.evidence.start_line: f for f in call_edges}

    # Line 8: `before = step()` executes before `OrderedBox.step` is defined -> module-level `sample.step`
    assert by_line[8].source_symbol == "sample.OrderedBox"
    assert by_line[8].properties.get("targetSymbolId") == "py:function:sample.step"

    # Line 11: `after = step()` executes after `OrderedBox.step` is defined -> `sample.OrderedBox.step`
    assert by_line[11].source_symbol == "sample.OrderedBox"
    assert by_line[11].properties.get("targetSymbolId") == "py:function:sample.OrderedBox.step"

    # Line 13: `after_rebind = step()` executes after `step = other` -> fails closed
    assert by_line[13].source_symbol == "sample.OrderedBox"
    assert "targetSymbolId" not in by_line[13].properties

    # Line 15: `@step()` on `wrapped` evaluates in module scope -> `sample.step`, NOT `wrapped.<locals>.step`
    assert by_line[15].source_symbol == "sample"
    assert by_line[15].properties.get("targetSymbolId") == "py:function:sample.step"

    # Line 19: `return step()` inside `wrapped` resolves to local `wrapped.<locals>.step`
    assert by_line[19].source_symbol == "sample.wrapped"
    assert by_line[19].properties.get("targetSymbolId") == "py:function:sample.wrapped.<locals>.step"

    # Line 24: `@step()` on `nested` evaluates in `enclosing_factory` -> `enclosing_factory.<locals>.step`
    assert by_line[24].source_symbol == "sample.enclosing_factory"
    assert by_line[24].properties.get("targetSymbolId") == "py:function:sample.enclosing_factory.<locals>.step"

    # Line 28: `return step()` inside `nested` resolves to `nested.<locals>.step`
    assert by_line[28].source_symbol == "sample.enclosing_factory.<locals>.nested"
    assert by_line[28].properties.get("targetSymbolId") == "py:function:sample.enclosing_factory.<locals>.nested.<locals>.step"


def test_class_body_compound_statements_do_not_crash_or_misbind(tmp_path: Path) -> None:
    source = (
        "def step():\n"
        "    return 1\n\n"
        "def other():\n"
        "    return 2\n\n"
        "def manager():\n"
        "    return None\n\n"
        "class IfTryBox:\n"
        "    if True:\n"
        "        def step():\n"
        "            return 10\n"
        "    else:\n"
        "        else_call = step()\n"
        "    after_if = step()\n"
        "    try:\n"
        "        value = 1\n"
        "    except Exception as err:\n"
        "        value = 2\n\n"
        "class LoopWithMatchBox:\n"
        "    for step in [other]:\n"
        "        for_call = step()\n"
        "    after_for = step()\n\n"
        "class WithBox:\n"
        "    with manager() as step:\n"
        "        with_call = step()\n\n"
        "class MatchBox:\n"
        "    match other:\n"
        "        case step:\n"
        "            match_call = step()\n"
    )
    repo = tmp_path / "repo-py-compound-class"
    _write_files(repo, {"compound.py": source})
    _, facts = scan(make_options(str(repo), str(tmp_path / "out-py-compound-class")))

    call_edges = [f for f in facts if f.fact_type == "CallEdge" and f.contract_element == "step"]
    by_line = {f.evidence.start_line: f for f in call_edges}

    # Line 15: else branch did NOT see `if`'s def step -> resolves to module `compound.step`
    assert by_line[15].properties.get("targetSymbolId") == "py:function:compound.step"
    # Line 16: after `if` conditionally defined `step` -> fails closed
    assert "targetSymbolId" not in by_line[16].properties
    # Line 24 & 25: `for step in [other]:` shadows `step` inside the loop and after it
    assert "targetSymbolId" not in by_line[24].properties
    assert "targetSymbolId" not in by_line[25].properties
    # Line 29: `with manager() as step:` shadows `step` inside the with body
    assert "targetSymbolId" not in by_line[29].properties
    # Line 34: `case step:` shadows `step` inside the match case body
    assert "targetSymbolId" not in by_line[34].properties


def test_mixed_namespace_regular_layout_and_wildcard_import_invalidation(tmp_path: Path) -> None:
    # 1) Mixed namespace/regular layout under src/: src/ns/regular/__init__.py + src/ns/helper.py
    mixed = tmp_path / "repo-mixed-ns"
    _write_files(
        mixed,
        {
            "src/ns/regular/__init__.py": "def reg_fn() -> int:\n    return 1\n",
            "src/ns/helper.py": "def help_fn() -> int:\n    return 2\n",
        },
    )
    _, mixed_facts = scan(make_options(str(mixed), str(tmp_path / "out-mixed-ns")))
    mixed_ids = {
        f.evidence.file_path: f.properties["targetSymbolId"]
        for f in mixed_facts
        if f.fact_type == "MethodDeclared"
    }
    assert mixed_ids == {
        "src/ns/regular/__init__.py": "py:function:ns.regular.reg_fn",
        "src/ns/helper.py": "py:function:ns.helper.help_fn",
    }

    # 1b) Custom source dir (`package-dir = {"": "lib"}`) with root pyproject.toml preserves `demo.*`
    lib_repo = tmp_path / "repo-lib-root"
    _write_files(
        lib_repo,
        {
            "pyproject.toml": '[project]\nname = "demo"\nversion = "1.0.0"\n[tool.setuptools.package-dir]\n"" = "lib"\n',
            "lib/demo/__init__.py": "def init_fn() -> int:\n    return 1\n",
            "lib/demo/util.py": "def run() -> int:\n    return 2\n",
        },
    )
    _, lib_facts = scan(make_options(str(lib_repo), str(tmp_path / "out-lib-root")))
    lib_ids = {
        f.evidence.file_path: f.properties["targetSymbolId"]
        for f in lib_facts
        if f.fact_type == "MethodDeclared"
    }
    assert lib_ids == {
        "lib/demo/__init__.py": "py:function:demo.init_fn",
        "lib/demo/util.py": "py:function:demo.util.run",
    }

    # 2) Wildcard import (`from replacement import *`) invalidates earlier callable bindings
    wildcard_repo = tmp_path / "repo-wildcard"
    _write_files(
        wildcard_repo,
        {
            "mod.py": (
                "def step() -> int:\n"
                "    return 1\n\n"
                "from replacement import *\n\n"
                "def after_star() -> int:\n"
                "    return 2\n\n"
                "def caller() -> int:\n"
                "    return step() + after_star()\n"
            )
        },
    )
    _, wildcard_facts = scan(make_options(str(wildcard_repo), str(tmp_path / "out-wildcard")))
    call_edges = [f for f in wildcard_facts if f.fact_type == "CallEdge" and f.source_symbol == "mod.caller"]
    step_edge = next(f for f in call_edges if f.contract_element == "step")
    after_edge = next(f for f in call_edges if f.contract_element == "after_star")
    # `step` was defined before `from replacement import *` -> must fail closed
    assert "targetSymbolId" not in step_edge.properties
    # `after_star` was defined unconditionally after `from replacement import *` -> still resolves
    assert after_edge.properties.get("targetSymbolId") == "py:function:mod.after_star"
