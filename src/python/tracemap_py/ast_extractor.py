from __future__ import annotations

import ast
from dataclasses import dataclass, field
from pathlib import Path
from typing import Iterable

from .constants import EvidenceTiers, FactTypes, RuleIds, ScannerVersions
from .fact_factory import create_fact, evidence
from .hashes import sha256_hex
from .inventory import module_name
from .models import CodeFact, ScanManifest
from .route import combine_paths, normalize_path_key
from .sql_text import is_sql_like, operation_name, query_shape_properties, text_hash


HTTP_METHODS = {"get": "GET", "post": "POST", "put": "PUT", "patch": "PATCH", "delete": "DELETE", "head": "HEAD", "options": "OPTIONS"}


@dataclass
class PythonContext:
    repo: Path
    package_roots: list[Path]
    dependencies: dict[str, str]
    import_aliases: dict[str, str] = field(default_factory=dict)
    resolved_router_prefixes: dict[str, str] = field(default_factory=dict)
    imports: set[str] = field(default_factory=set)
    app_vars: set[str] = field(default_factory=set)
    router_prefixes: dict[str, str] = field(default_factory=dict)
    flask_vars: set[str] = field(default_factory=set)
    sqlalchemy_imported: bool = False


@dataclass(frozen=True)
class ClassContext:
    symbol: str
    is_pydantic: bool
    is_dataclass: bool
    is_sqlalchemy: bool
    table_name: str | None = None


@dataclass(frozen=True)
class ScopeFrame:
    kind: str  # "module", "class", "function", or "expression"
    name: str
    symbol: str
    local_defs: dict[str, tuple[str, str] | None] = field(default_factory=dict)
    import_aliases: dict[str, str] = field(default_factory=dict)
    non_import_bindings: set[str] = field(default_factory=set)
    global_names: frozenset[str] = frozenset()
    nonlocal_names: frozenset[str] = frozenset()
    reserved_locals: frozenset[str] = frozenset()
    sticky_non_imports: frozenset[str] = frozenset()


@dataclass(frozen=True)
class ParsedPythonFile:
    path: Path
    rel: str
    module: str
    root: ast.Module


@dataclass(frozen=True)
class PythonPrepass:
    aliases_by_file: dict[str, dict[str, str]]
    router_prefixes_by_file: dict[str, dict[str, str]]
    flask_vars_by_file: dict[str, set[str]]


def extract_python_files(repo: Path, manifest: ScanManifest, files: list[Path], package_roots: list[Path], dependencies: dict[str, str], gaps: list[str]) -> list[CodeFact]:
    facts: list[CodeFact] = []
    parsed: list[ParsedPythonFile] = []
    for path in sorted(files):
        rel = str(path.resolve().relative_to(repo.resolve())).replace("\\", "/")
        if path.suffix.lower() == ".pyi":
            gaps.append(f"PythonStubSkipped: {rel}")
            facts.append(_gap(manifest, rel, "python-stub", "pyi stubs are out of MVP scope"))
            continue
        try:
            text = path.read_text(encoding="utf-8")
            root = ast.parse(text, filename=rel)
        except SyntaxError as exc:
            gaps.append(f"PythonParseFailed: {rel}:{exc.lineno or 1}")
            facts.append(_gap(manifest, rel, "parse-error", exc.msg, exc.lineno or 1))
            continue
        except (OSError, UnicodeDecodeError) as exc:
            gaps.append(f"PythonReadFailed: {rel}: {type(exc).__name__}")
            facts.append(_gap(manifest, rel, "read-error", type(exc).__name__))
            continue
        parsed.append(ParsedPythonFile(path, rel, module_name(path, repo, package_roots), root))

    files_by_module: dict[str, list[str]] = {}
    for item in parsed:
        files_by_module.setdefault(item.module, []).append(item.rel)
    ambiguous_modules = {mod for mod, rels in files_by_module.items() if len(rels) > 1}
    for item in parsed:
        if item.module == "__init__" and item.rel == "__init__.py":
            gaps.append(f"PythonRootPackageInitAmbiguous: {item.rel}")
            facts.append(create_fact(
                manifest, FactTypes.ANALYSIS_GAP, RuleIds.PY_BOUNDARY, EvidenceTiers.TIER4,
                evidence(item.rel, 1, 1, "PythonAstExtractor", ScannerVersions.AST),
                target_symbol=item.rel,
                properties={
                    "gapKind": "PythonRootPackageInitAmbiguous",
                    "reason": "root-level-init-depends-on-checkout-directory-name",
                    "moduleName": item.module,
                },
            ))
        if item.module in ambiguous_modules:
            gaps.append(f"PythonAmbiguousModuleRoot: {item.module} ({item.rel})")
            facts.append(create_fact(
                manifest, FactTypes.ANALYSIS_GAP, RuleIds.PY_BOUNDARY, EvidenceTiers.TIER4,
                evidence(item.rel, 1, 1, "PythonAstExtractor", ScannerVersions.AST),
                target_symbol=item.rel,
                properties={
                    "gapKind": "PythonAmbiguousModuleRoot",
                    "reason": "duplicate-module-name-across-roots",
                    "moduleName": item.module,
                },
            ))

    prepass = _prepass_python_files(parsed)
    for item in parsed:
        aliases = prepass.aliases_by_file.get(item.rel, {})
        ctx = PythonContext(
            repo,
            package_roots,
            dependencies,
            import_aliases=dict(aliases),
            resolved_router_prefixes=prepass.router_prefixes_by_file.get(item.rel, {}),
            flask_vars=prepass.flask_vars_by_file.get(item.rel, set()),
        )
        _seed_context_imports(ctx, aliases)
        visitor = AstVisitor(manifest, item.rel, item.module, ctx, item.root)
        visitor.visit(item.root)
        facts.extend(visitor.facts)
    return facts


class AstVisitor(ast.NodeVisitor):
    def __init__(self, manifest: ScanManifest, rel: str, module: str, ctx: PythonContext, module_root: ast.Module | None = None):
        self.manifest = manifest
        self.rel = rel
        self.module = module
        self.ctx = ctx
        self.facts: list[CodeFact] = []
        self.scope_stack: list[ScopeFrame] = []
        self.class_context_stack: list[ClassContext] = []
        self.parameters_stack: list[set[str]] = []
        self._decorated_function_stack: list[str] = []
        self.module_defs: dict[str, tuple[str, str] | None] = (
            _collect_scope_bindings(module_root.body, module, "module", set()) if module_root is not None else {}
        )
        _, rebound_globals = (
            _collect_nested_external_rebindings(module_root.body) if module_root is not None else (set(), set())
        )
        self.module_frame = ScopeFrame(
            "module",
            module,
            module,
            self.module_defs,
            {},
            set(rebound_globals),
            sticky_non_imports=frozenset(rebound_globals),
        )
        self.module_final_frame = (
            _compute_final_module_http_frame(module_root.body, module, self.module_defs, frozenset(rebound_globals))
            if module_root is not None
            else self.module_frame
        )

    def visit_Module(self, node: ast.Module) -> None:
        self._visit_http_scoped_statements(node.body, self.module_frame)

    def _current_owner_frame(self) -> ScopeFrame | None:
        for frame in reversed(self.scope_stack):
            if frame.kind != "expression":
                return frame
        return None

    @property
    def containing_symbol(self) -> str | None:
        owner = self._current_owner_frame()
        return owner.symbol if owner is not None else self.module

    def _current_owner_symbol(self) -> str:
        owner = self._current_owner_frame()
        return owner.symbol if owner is not None else self.module

    def _child_symbol(self, name: str) -> str:
        parent = self._current_owner_frame()
        if parent is None:
            return _module_symbol(self.module, name)
        if parent.kind == "function":
            return f"{parent.symbol}.<locals>.{name}"
        return f"{parent.symbol}.{name}"

    def _current_class_symbol(self) -> str | None:
        return self.class_context_stack[-1].symbol if self.class_context_stack else None

    def _in_direct_class_body(self) -> bool:
        return bool(self.scope_stack and self.scope_stack[-1].kind == "class")

    def _resolve_lexical_callable(self, name: str) -> tuple[str, str] | None:
        if self.scope_stack and self.scope_stack[-1].kind == "class":
            # Direct class-body execution consults the immediate class namespace before falling back.
            class_defs = self.scope_stack[-1].local_defs
            if name in class_defs:
                return class_defs[name]
            if "*" in class_defs:
                return None
        for frame in reversed(self.scope_stack):
            # Per Python LEGB rules, enclosing class bodies are skipped for methods, closures, lambdas, and comprehensions.
            if frame.kind == "class":
                continue
            if name in frame.local_defs:
                return frame.local_defs[name]
            if "*" in frame.local_defs:
                return None
        if name in self.module_defs:
            return self.module_defs[name]
        return None

    def _record_import_limit(self, node: ast.Import | ast.ImportFrom) -> None:
        # One observation per statement, including relative and multi-name imports.
        self.facts.append(create_fact(
            self.manifest, FactTypes.ANALYSIS_GAP, RuleIds.PY_IMPORT_RESOLUTION, EvidenceTiers.TIER4,
            self._span(node, "PythonAstExtractor", ScannerVersions.AST),
            target_symbol=self.rel,
            properties={
                "gapKind": "PythonImportResolutionNotAttempted",
                "resolutionState": "not-attempted",
                "reason": "static-syntax-only",
                "startByteColumn": node.col_offset,
                "endByteColumn": node.end_col_offset,
            },
        ))

    def visit_Import(self, node: ast.Import) -> None:
        self._record_import_limit(node)
        for alias in node.names:
            root = alias.name.split(".")[0]
            self.ctx.imports.add(root)
            if alias.asname:
                self.ctx.import_aliases[alias.asname] = alias.name
            else:
                self.ctx.import_aliases[root] = root
            if root == "sqlalchemy":
                self.ctx.sqlalchemy_imported = True
        self.generic_visit(node)

    def visit_ImportFrom(self, node: ast.ImportFrom) -> None:
        self._record_import_limit(node)
        resolved_module = _resolve_import_from_module(
            self.module,
            self.rel.endswith("/__init__.py") or self.rel == "__init__.py",
            node.level,
            node.module,
        )
        if resolved_module:
            root = resolved_module.split(".")[0]
            if node.level == 0:
                self.ctx.imports.add(root)
                if root == "sqlalchemy":
                    self.ctx.sqlalchemy_imported = True
            for alias in node.names:
                if alias.name != "*":
                    self.ctx.import_aliases[alias.asname or alias.name] = f"{resolved_module}.{alias.name}"
        elif node.level > 0:
            for alias in node.names:
                if alias.name != "*":
                    self.ctx.import_aliases.pop(alias.asname or alias.name, None)
        self.generic_visit(node)

    def visit_Assign(self, node: ast.Assign) -> None:
        self._record_framework_assignment(node)
        self._record_config_assignment(node)
        self._record_class_column_assignment(node)
        self._record_field_alias(node)
        self._record_local_alias(node)
        self.generic_visit(node)

    def visit_AnnAssign(self, node: ast.AnnAssign) -> None:
        if self._in_direct_class_body() and isinstance(node.target, ast.Name):
            containing = self._current_class_symbol() or self.module
            self._field_fact(node, node.target.id, containing, _safe_name(node.annotation), node.value)
        self.generic_visit(node)

    def visit_ClassDef(self, node: ast.ClassDef) -> None:
        owner = self._current_owner_symbol()
        symbol = self._child_symbol(node.name)
        bases = [_safe_name(base) for base in node.bases]
        is_pydantic = any(base.endswith("BaseModel") for base in bases)
        is_dataclass = any(_decorator_name(dec).endswith("dataclass") for dec in node.decorator_list)
        table_name = _tablename(node.body)
        is_sqlalchemy = self.ctx.sqlalchemy_imported and (any(base.endswith(("Base", "DeclarativeBase")) for base in bases) or table_name is not None)
        tier = EvidenceTiers.TIER2 if is_pydantic or is_dataclass else EvidenceTiers.TIER3
        rule = RuleIds.PYDANTIC if is_pydantic else RuleIds.DATACLASS if is_dataclass else RuleIds.PY_DECLARATIONS
        self.facts.append(
            create_fact(
                self.manifest,
                FactTypes.TYPE_DECLARED,
                rule,
                tier,
                self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                source_symbol=owner,
                target_symbol=symbol,
                contract_element=node.name,
                properties={**_symbol_props("target", _symbol_id(symbol, "class"), "class", symbol), "name": node.name, "typeName": node.name, "namespace": owner, "targetSymbol": symbol},
            )
        )
        for base in bases:
            if base:
                self.facts.append(
                    create_fact(
                        self.manifest,
                        FactTypes.SYMBOL_RELATIONSHIP,
                        RuleIds.PY_RELATIONSHIP,
                        EvidenceTiers.TIER3,
                        self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                        source_symbol=symbol,
                        target_symbol=base,
                        properties={**_symbol_props("source", _symbol_id(symbol, "class"), "class", symbol), "sourceSymbolId": _symbol_id(symbol, "class"), "targetSymbolId": _symbol_id(base, "class"), "relationshipKind": "ExtendsClass"},
                    )
                )
        class_frame = ScopeFrame("class", node.name, symbol, {}, {}, set())
        self.scope_stack.append(class_frame)
        self.class_context_stack.append(ClassContext(symbol, is_pydantic, is_dataclass, is_sqlalchemy, table_name))
        self._visit_class_statements(node.body, class_frame)
        self.class_context_stack.pop()
        self.scope_stack.pop()

    def _merge_class_bindings(
        self,
        target: dict[str, tuple[str, str] | None],
        incoming: dict[str, tuple[str, str] | None],
        *,
        force_shadow: bool = False,
    ) -> None:
        if "*" in incoming:
            for existing in list(target):
                target[existing] = None
            target["*"] = None
        for name, binding in incoming.items():
            if name == "*":
                continue
            if force_shadow or binding is None or name in target:
                target[name] = None
            else:
                target[name] = binding

    @staticmethod
    def _reset_defs(target: dict[str, tuple[str, str] | None], snapshot: dict[str, tuple[str, str] | None]) -> None:
        target.clear()
        target.update(snapshot)

    @staticmethod
    def _shadow_walrus(expr: ast.AST | None, target: dict[str, tuple[str, str] | None]) -> None:
        walrus_names: set[str] = set()
        _collect_walrus_names(expr, walrus_names)
        for name in walrus_names:
            target[name] = None

    @staticmethod
    def _shadow_targets(node: ast.AST | None, target: dict[str, tuple[str, str] | None]) -> None:
        names: set[str] = set()
        _collect_target_names(node, names)
        for name in names:
            target[name] = None

    @staticmethod
    def _merge_branch_shadows(
        before: dict[str, tuple[str, str] | None],
        branches: list[dict[str, tuple[str, str] | None]],
    ) -> dict[str, tuple[str, str] | None]:
        merged = dict(before)
        for branch_defs in branches:
            for name, binding in branch_defs.items():
                if name not in before or before[name] != binding:
                    merged[name] = None
        return merged

    @staticmethod
    def _snapshot_http_state(frame: ScopeFrame) -> tuple[dict[str, str], set[str]]:
        return dict(frame.import_aliases), set(frame.non_import_bindings)

    @staticmethod
    def _restore_http_state(frame: ScopeFrame, snapshot: tuple[dict[str, str], set[str]]) -> None:
        frame.import_aliases.clear()
        frame.import_aliases.update(snapshot[0])
        frame.non_import_bindings.clear()
        frame.non_import_bindings.update(snapshot[1])

    @staticmethod
    def _merge_http_states(
        before: tuple[dict[str, str], set[str]],
        branches: list[tuple[dict[str, str], set[str]]],
        sticky_non_imports: frozenset[str],
    ) -> tuple[dict[str, str], set[str]]:
        if not branches:
            return dict(before[0]), set(before[1]) | set(sticky_non_imports)
        before_imports, before_non_imports = before
        merged_non_imports: set[str] = set(before_non_imports) | set(sticky_non_imports)
        for _, branch_non_imports in branches:
            merged_non_imports.update(branch_non_imports)
        all_import_keys = set(before_imports)
        for branch_imports, _ in branches:
            all_import_keys.update(branch_imports)
        merged_imports: dict[str, str] = {}
        for key in all_import_keys:
            if key in merged_non_imports:
                continue
            targets = [branch_imports.get(key) for branch_imports, _ in branches]
            if all(t is not None and t == targets[0] for t in targets):
                merged_imports[key] = targets[0]  # type: ignore[assignment]
            elif any(t is not None and t != before_imports.get(key) for t in targets):
                # Branch conditionally bound/rebound this name to a different or unguaranteed target.
                if key in before_imports:
                    merged_non_imports.add(key)
        return merged_imports, merged_non_imports

    def _visit_http_scoped_statements(
        self,
        statements: list[ast.stmt],
        frame: ScopeFrame,
        *,
        unreachable: bool = False,
    ) -> None:
        for stmt in statements:
            if isinstance(stmt, ast.If):
                self.visit(stmt.test)
                self._apply_walrus_http_shadow(stmt.test, frame)
                before = self._snapshot_http_state(frame)
                body_unreachable = unreachable or _is_static_false_guard(stmt.test)
                self._visit_http_scoped_statements(stmt.body, frame, unreachable=body_unreachable)
                after_body = self._snapshot_http_state(frame)
                self._restore_http_state(frame, before)
                self._visit_http_scoped_statements(stmt.orelse, frame, unreachable=unreachable)
                after_else = self._snapshot_http_state(frame)
                self._restore_http_state(
                    frame,
                    self._merge_http_states(before, [after_body, after_else], frame.sticky_non_imports),
                )
                continue
            if isinstance(stmt, (ast.Try, ast.TryStar)):
                before = self._snapshot_http_state(frame)
                branch_states: list[tuple[dict[str, str], set[str]]] = []
                self._visit_http_scoped_statements(stmt.body, frame, unreachable=unreachable)
                after_body = self._snapshot_http_state(frame)
                branch_states.append(after_body)
                after_try_shadowed = self._merge_http_states(before, [before, after_body], frame.sticky_non_imports)
                for handler in stmt.handlers:
                    self._restore_http_state(frame, after_try_shadowed)
                    if handler.type is not None:
                        self.visit(handler.type)
                    if handler.name:
                        self._mark_frame_non_import(frame, handler.name)
                    self._visit_http_scoped_statements(handler.body, frame, unreachable=unreachable)
                    branch_states.append(self._snapshot_http_state(frame))
                if stmt.orelse:
                    self._restore_http_state(frame, after_body)
                    self._visit_http_scoped_statements(stmt.orelse, frame, unreachable=unreachable)
                    branch_states.append(self._snapshot_http_state(frame))
                merged_before_finally = self._merge_http_states(before, branch_states, frame.sticky_non_imports)
                self._restore_http_state(frame, merged_before_finally)
                if stmt.finalbody:
                    self._visit_http_scoped_statements(stmt.finalbody, frame, unreachable=unreachable)
                continue
            if isinstance(stmt, (ast.For, ast.AsyncFor)):
                self.visit(stmt.iter)
                self._apply_walrus_http_shadow(stmt.iter, frame)
                before = self._snapshot_http_state(frame)
                self._apply_target_http_shadow(stmt.target, frame)
                self._visit_http_scoped_statements(stmt.body, frame, unreachable=unreachable)
                after_body = self._snapshot_http_state(frame)
                branch_states = [before, after_body]
                if stmt.orelse:
                    self._restore_http_state(
                        frame,
                        self._merge_http_states(before, [before, after_body], frame.sticky_non_imports),
                    )
                    self._visit_http_scoped_statements(stmt.orelse, frame, unreachable=unreachable)
                    branch_states.append(self._snapshot_http_state(frame))
                self._restore_http_state(
                    frame,
                    self._merge_http_states(before, branch_states, frame.sticky_non_imports),
                )
                continue
            if isinstance(stmt, ast.While):
                self.visit(stmt.test)
                self._apply_walrus_http_shadow(stmt.test, frame)
                before = self._snapshot_http_state(frame)
                self._visit_http_scoped_statements(stmt.body, frame, unreachable=unreachable or _is_static_false_guard(stmt.test))
                after_body = self._snapshot_http_state(frame)
                branch_states = [before, after_body]
                if stmt.orelse:
                    self._restore_http_state(
                        frame,
                        self._merge_http_states(before, [before, after_body], frame.sticky_non_imports),
                    )
                    self._visit_http_scoped_statements(stmt.orelse, frame, unreachable=unreachable)
                    branch_states.append(self._snapshot_http_state(frame))
                self._restore_http_state(
                    frame,
                    self._merge_http_states(before, branch_states, frame.sticky_non_imports),
                )
                continue
            if isinstance(stmt, (ast.With, ast.AsyncWith)):
                for item in stmt.items:
                    self.visit(item.context_expr)
                    self._apply_walrus_http_shadow(item.context_expr, frame)
                    self._apply_target_http_shadow(item.optional_vars, frame)
                self._visit_http_scoped_statements(stmt.body, frame, unreachable=unreachable)
                continue
            if isinstance(stmt, ast.Match):
                self.visit(stmt.subject)
                self._apply_walrus_http_shadow(stmt.subject, frame)
                before = self._snapshot_http_state(frame)
                branch_states = [before]
                for case in stmt.cases:
                    self._restore_http_state(frame, before)
                    pnames: set[str] = set()
                    _collect_pattern_names(case.pattern, pnames)
                    for name in pnames:
                        self._mark_frame_non_import(frame, name)
                    if case.guard is not None:
                        self.visit(case.guard)
                        self._apply_walrus_http_shadow(case.guard, frame)
                    self._visit_http_scoped_statements(case.body, frame, unreachable=unreachable)
                    branch_states.append(self._snapshot_http_state(frame))
                self._restore_http_state(
                    frame,
                    self._merge_http_states(before, branch_states, frame.sticky_non_imports),
                )
                continue
            self.visit(stmt)
            self._apply_stmt_http_binding(stmt, frame, unreachable=unreachable)

    def _visit_class_statements(
        self,
        statements: list[ast.stmt],
        class_frame: ScopeFrame,
        conditional: bool = False,
        unreachable: bool = False,
    ) -> None:
        defs = class_frame.local_defs
        for stmt in statements:
            if isinstance(stmt, ast.If):
                self.visit(stmt.test)
                self._shadow_walrus(stmt.test, defs)
                self._apply_walrus_http_shadow(stmt.test, class_frame)
                before = dict(defs)
                before_http = self._snapshot_http_state(class_frame)
                body_unreachable = unreachable or _is_static_false_guard(stmt.test)
                self._visit_class_statements(stmt.body, class_frame, conditional=True, unreachable=body_unreachable)
                after_body = dict(defs)
                after_body_http = self._snapshot_http_state(class_frame)
                self._reset_defs(defs, before)
                self._restore_http_state(class_frame, before_http)
                self._visit_class_statements(stmt.orelse, class_frame, conditional=True, unreachable=unreachable)
                after_else = dict(defs)
                after_else_http = self._snapshot_http_state(class_frame)
                self._reset_defs(defs, self._merge_branch_shadows(before, [after_body, after_else]))
                self._restore_http_state(
                    class_frame,
                    self._merge_http_states(before_http, [after_body_http, after_else_http], class_frame.sticky_non_imports),
                )
                continue
            if isinstance(stmt, (ast.Try, ast.TryStar)):
                before = dict(defs)
                before_http = self._snapshot_http_state(class_frame)
                branch_results: list[dict[str, tuple[str, str] | None]] = []
                branch_http: list[tuple[dict[str, str], set[str]]] = []
                self._visit_class_statements(stmt.body, class_frame, conditional=True, unreachable=unreachable)
                after_body = dict(defs)
                after_body_http = self._snapshot_http_state(class_frame)
                branch_results.append(after_body)
                branch_http.append(after_body_http)
                after_try_shadowed = self._merge_branch_shadows(before, [after_body])
                after_try_http = self._merge_http_states(before_http, [before_http, after_body_http], class_frame.sticky_non_imports)
                for handler in stmt.handlers:
                    self._reset_defs(defs, after_try_shadowed)
                    self._restore_http_state(class_frame, after_try_http)
                    if handler.type is not None:
                        self.visit(handler.type)
                    if handler.name:
                        defs[handler.name] = None
                        self._mark_frame_non_import(class_frame, handler.name)
                    self._visit_class_statements(handler.body, class_frame, conditional=True, unreachable=unreachable)
                    branch_results.append(dict(defs))
                    branch_http.append(self._snapshot_http_state(class_frame))
                if stmt.orelse:
                    self._reset_defs(defs, after_body)
                    self._restore_http_state(class_frame, after_body_http)
                    self._visit_class_statements(stmt.orelse, class_frame, conditional=True, unreachable=unreachable)
                    branch_results.append(dict(defs))
                    branch_http.append(self._snapshot_http_state(class_frame))
                merged_before_finally = self._merge_branch_shadows(before, branch_results)
                merged_http_before_finally = self._merge_http_states(before_http, branch_http, class_frame.sticky_non_imports)
                if stmt.finalbody:
                    self._reset_defs(defs, merged_before_finally)
                    self._restore_http_state(class_frame, merged_http_before_finally)
                    self._visit_class_statements(stmt.finalbody, class_frame, conditional=True, unreachable=unreachable)
                    branch_results.append(dict(defs))
                    merged_http_before_finally = self._snapshot_http_state(class_frame)
                self._reset_defs(defs, self._merge_branch_shadows(before, branch_results))
                self._restore_http_state(class_frame, merged_http_before_finally)
                continue
            if isinstance(stmt, (ast.For, ast.AsyncFor)):
                self.visit(stmt.iter)
                self._shadow_walrus(stmt.iter, defs)
                self._apply_walrus_http_shadow(stmt.iter, class_frame)
                before = dict(defs)
                before_http = self._snapshot_http_state(class_frame)
                self._shadow_targets(stmt.target, defs)
                self._apply_target_http_shadow(stmt.target, class_frame)
                for name in _collect_scope_bindings(stmt.body, class_frame.symbol, "class", set()):
                    defs[name] = None
                self._visit_class_statements(stmt.body, class_frame, conditional=True, unreachable=unreachable)
                after_body = dict(defs)
                after_body_http = self._snapshot_http_state(class_frame)
                after_loop_shadowed = self._merge_branch_shadows(before, [after_body])
                branch_results = [after_body]
                branch_http = [before_http, after_body_http]
                if stmt.orelse:
                    self._reset_defs(defs, after_loop_shadowed)
                    self._restore_http_state(
                        class_frame,
                        self._merge_http_states(before_http, [before_http, after_body_http], class_frame.sticky_non_imports),
                    )
                    self._visit_class_statements(stmt.orelse, class_frame, conditional=True, unreachable=unreachable)
                    branch_results.append(dict(defs))
                    branch_http.append(self._snapshot_http_state(class_frame))
                self._reset_defs(defs, self._merge_branch_shadows(before, branch_results))
                self._restore_http_state(
                    class_frame,
                    self._merge_http_states(before_http, branch_http, class_frame.sticky_non_imports),
                )
                continue
            if isinstance(stmt, ast.While):
                self.visit(stmt.test)
                self._shadow_walrus(stmt.test, defs)
                self._apply_walrus_http_shadow(stmt.test, class_frame)
                before = dict(defs)
                before_http = self._snapshot_http_state(class_frame)
                for name in _collect_scope_bindings(stmt.body, class_frame.symbol, "class", set()):
                    defs[name] = None
                self._visit_class_statements(stmt.body, class_frame, conditional=True, unreachable=unreachable or _is_static_false_guard(stmt.test))
                after_body = dict(defs)
                after_body_http = self._snapshot_http_state(class_frame)
                after_loop_shadowed = self._merge_branch_shadows(before, [after_body])
                branch_results = [after_body]
                branch_http = [before_http, after_body_http]
                if stmt.orelse:
                    self._reset_defs(defs, after_loop_shadowed)
                    self._restore_http_state(
                        class_frame,
                        self._merge_http_states(before_http, [before_http, after_body_http], class_frame.sticky_non_imports),
                    )
                    self._visit_class_statements(stmt.orelse, class_frame, conditional=True, unreachable=unreachable)
                    branch_results.append(dict(defs))
                    branch_http.append(self._snapshot_http_state(class_frame))
                self._reset_defs(defs, self._merge_branch_shadows(before, branch_results))
                self._restore_http_state(
                    class_frame,
                    self._merge_http_states(before_http, branch_http, class_frame.sticky_non_imports),
                )
                continue
            if isinstance(stmt, (ast.With, ast.AsyncWith)):
                for item in stmt.items:
                    self.visit(item.context_expr)
                    self._shadow_walrus(item.context_expr, defs)
                    self._shadow_targets(item.optional_vars, defs)
                    self._apply_walrus_http_shadow(item.context_expr, class_frame)
                    self._apply_target_http_shadow(item.optional_vars, class_frame)
                self._visit_class_statements(stmt.body, class_frame, conditional=conditional, unreachable=unreachable)
                continue
            if isinstance(stmt, ast.Match):
                self.visit(stmt.subject)
                self._shadow_walrus(stmt.subject, defs)
                self._apply_walrus_http_shadow(stmt.subject, class_frame)
                before = dict(defs)
                before_http = self._snapshot_http_state(class_frame)
                branch_results = []
                branch_http = [before_http]
                for case in stmt.cases:
                    self._reset_defs(defs, before)
                    self._restore_http_state(class_frame, before_http)
                    pattern_names: set[str] = set()
                    _collect_pattern_names(case.pattern, pattern_names)
                    for name in pattern_names:
                        defs[name] = None
                        self._mark_frame_non_import(class_frame, name)
                    if case.guard is not None:
                        self.visit(case.guard)
                        self._shadow_walrus(case.guard, defs)
                        self._apply_walrus_http_shadow(case.guard, class_frame)
                    self._visit_class_statements(case.body, class_frame, conditional=True, unreachable=unreachable)
                    branch_results.append(dict(defs))
                    branch_http.append(self._snapshot_http_state(class_frame))
                self._reset_defs(defs, self._merge_branch_shadows(before, branch_results))
                self._restore_http_state(
                    class_frame,
                    self._merge_http_states(before_http, branch_http, class_frame.sticky_non_imports),
                )
                continue
            self.visit(stmt)
            stmt_bindings = _collect_scope_bindings([stmt], class_frame.symbol, "class", set())
            self._merge_class_bindings(defs, stmt_bindings, force_shadow=conditional)
            self._apply_stmt_http_binding(stmt, class_frame, unreachable=unreachable)

    @staticmethod
    def _mark_frame_non_import(frame: ScopeFrame, name: str) -> None:
        if name in frame.global_names or name in frame.nonlocal_names:
            return
        frame.non_import_bindings.add(name)
        frame.import_aliases.pop(name, None)

    @classmethod
    def _apply_walrus_http_shadow(cls, expr: ast.AST | None, frame: ScopeFrame) -> None:
        names: set[str] = set()
        _collect_walrus_names(expr, names)
        for name in names:
            cls._mark_frame_non_import(frame, name)

    @classmethod
    def _apply_target_http_shadow(cls, target: ast.AST | None, frame: ScopeFrame) -> None:
        names: set[str] = set()
        _collect_target_names(target, names)
        for name in names:
            cls._mark_frame_non_import(frame, name)

    @classmethod
    def _apply_stmt_http_binding(cls, stmt: ast.stmt, frame: ScopeFrame, *, unreachable: bool) -> None:
        if isinstance(stmt, (ast.Global, ast.Nonlocal)):
            return
        if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
            cls._mark_frame_non_import(frame, stmt.name)
            for dec in stmt.decorator_list:
                cls._apply_walrus_http_shadow(dec, frame)
            for default in stmt.args.defaults:
                cls._apply_walrus_http_shadow(default, frame)
            for default in stmt.args.kw_defaults:
                cls._apply_walrus_http_shadow(default, frame)
            return
        if isinstance(stmt, ast.ClassDef):
            cls._mark_frame_non_import(frame, stmt.name)
            for dec in stmt.decorator_list:
                cls._apply_walrus_http_shadow(dec, frame)
            for base in stmt.bases:
                cls._apply_walrus_http_shadow(base, frame)
            for kw in stmt.keywords:
                cls._apply_walrus_http_shadow(kw.value, frame)
            return
        if isinstance(stmt, ast.Assign):
            for target in stmt.targets:
                cls._apply_target_http_shadow(target, frame)
            cls._apply_walrus_http_shadow(stmt.value, frame)
            return
        if isinstance(stmt, (ast.AnnAssign, ast.AugAssign)):
            if isinstance(stmt, ast.AugAssign) or stmt.value is not None:
                cls._apply_target_http_shadow(stmt.target, frame)
            cls._apply_walrus_http_shadow(stmt.value, frame)
            return
        if isinstance(stmt, ast.Delete):
            for target in stmt.targets:
                cls._apply_target_http_shadow(target, frame)
            return
        if isinstance(stmt, ast.Import):
            for alias in stmt.names:
                root = alias.name.split(".")[0]
                local = alias.asname or root
                if local in frame.global_names or local in frame.nonlocal_names:
                    continue
                if unreachable or local in frame.sticky_non_imports:
                    continue
                frame.non_import_bindings.discard(local)
                frame.import_aliases[local] = alias.name if alias.asname else root
            return
        if isinstance(stmt, ast.ImportFrom):
            if stmt.module and stmt.level == 0:
                for alias in stmt.names:
                    if alias.name == "*":
                        frame.import_aliases.clear()
                    else:
                        local = alias.asname or alias.name
                        if local in frame.global_names or local in frame.nonlocal_names:
                            continue
                        if unreachable or local in frame.sticky_non_imports:
                            continue
                        frame.non_import_bindings.discard(local)
                        frame.import_aliases[local] = f"{stmt.module}.{alias.name}"
            else:
                for alias in stmt.names:
                    if alias.name != "*":
                        cls._mark_frame_non_import(frame, alias.asname or alias.name)
            return
        cls._apply_walrus_http_shadow(stmt, frame)

    def visit_Lambda(self, node: ast.Lambda) -> None:
        for default in node.args.defaults:
            self.visit(default)
        for default in node.args.kw_defaults:
            if default is not None:
                self.visit(default)
        param_names = {
            *(arg.arg for arg in node.args.posonlyargs),
            *(arg.arg for arg in node.args.args),
            *(arg.arg for arg in node.args.kwonlyargs),
        }
        if node.args.vararg is not None:
            param_names.add(node.args.vararg.arg)
        if node.args.kwarg is not None:
            param_names.add(node.args.kwarg.arg)
        walrus_names: set[str] = set()
        _collect_walrus_names(node.body, walrus_names)
        shadow_defs: dict[str, tuple[str, str] | None] = {name: None for name in param_names | walrus_names}
        self.scope_stack.append(ScopeFrame("expression", "<lambda>", self._current_owner_symbol(), shadow_defs, {}, set(param_names | walrus_names)))
        self.visit(node.body)
        self.scope_stack.pop()

    def visit_ListComp(self, node: ast.ListComp) -> None:
        self._visit_comprehension(node.generators, [node.elt])

    def visit_SetComp(self, node: ast.SetComp) -> None:
        self._visit_comprehension(node.generators, [node.elt])

    def visit_GeneratorExp(self, node: ast.GeneratorExp) -> None:
        self._visit_comprehension(node.generators, [node.elt])

    def visit_DictComp(self, node: ast.DictComp) -> None:
        self._visit_comprehension(node.generators, [node.key, node.value])

    def _visit_comprehension(self, generators: list[ast.comprehension], inner_exprs: list[ast.expr]) -> None:
        if not generators:
            for expr in inner_exprs:
                self.visit(expr)
            return
        # In Python 3, the outermost iterator evaluates in the enclosing scope.
        self.visit(generators[0].iter)
        comp_names: set[str] = set()
        for gen in generators:
            _collect_target_names(gen.target, comp_names)
        shadow_defs: dict[str, tuple[str, str] | None] = {name: None for name in comp_names}
        self.scope_stack.append(ScopeFrame("expression", "<comprehension>", self._current_owner_symbol(), shadow_defs, {}, set(comp_names)))
        for if_expr in generators[0].ifs:
            self.visit(if_expr)
        for gen in generators[1:]:
            self.visit(gen.iter)
            for if_expr in gen.ifs:
                self.visit(if_expr)
        for expr in inner_exprs:
            self.visit(expr)
        self.scope_stack.pop()

    def visit_FunctionDef(self, node: ast.FunctionDef) -> None:
        self._visit_function(node)

    def visit_AsyncFunctionDef(self, node: ast.AsyncFunctionDef) -> None:
        self._visit_function(node)

    def visit_Call(self, node: ast.Call) -> None:
        self._record_route(node)
        self._record_http_client(node)
        self._record_config_read(node)
        self._record_sql_call(node)
        self._record_invocation(node)
        self._record_object_creation(node)
        self._record_argument_flow(node)
        self.generic_visit(node)

    def visit_Subscript(self, node: ast.Subscript) -> None:
        self._record_config_subscript(node)
        self.generic_visit(node)

    def visit_Attribute(self, node: ast.Attribute) -> None:
        self.facts.append(
            create_fact(
                self.manifest,
                FactTypes.MEMBER_ACCESS_NAME,
                RuleIds.PY_INVOCATION,
                EvidenceTiers.TIER3,
                self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                source_symbol=self.containing_symbol,
                target_symbol=node.attr,
                contract_element=node.attr,
                properties={**self._occurrence(node), "memberName": node.attr, "name": node.attr, "expressionHash": _node_hash(node.value)},
            )
        )
        self.generic_visit(node)

    def _visit_function(self, node: ast.FunctionDef | ast.AsyncFunctionDef) -> None:
        in_class = self._in_direct_class_body()
        owner = self._current_owner_symbol()
        symbol = self._child_symbol(node.name)
        self.facts.append(
            create_fact(
                self.manifest,
                FactTypes.METHOD_DECLARED,
                RuleIds.PY_DECLARATIONS,
                EvidenceTiers.TIER3,
                self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                source_symbol=owner,
                target_symbol=symbol,
                contract_element=node.name,
                properties={**_symbol_props("target", _symbol_id(symbol, "function"), "function", symbol), "methodName": node.name, "name": node.name, "containingType": owner},
            )
        )
        # Decorators evaluate in the enclosing scope before the decorated function frame is entered.
        self._decorated_function_stack.append(symbol)
        try:
            for decorator in node.decorator_list:
                self.visit(decorator)
        finally:
            self._decorated_function_stack.pop()
        extracted_params = _extract_parameters(node, in_class)
        params = {arg.arg for arg, _, _, _ in extracted_params}
        local_defs = _collect_scope_bindings(node.body, symbol, "function", params)
        global_names, nonlocal_names, local_bound_names = _collect_scope_declarations(node.body, params)
        nested_nonlocals, _ = _collect_nested_external_rebindings(node.body)
        sticky_non_imports = frozenset(nested_nonlocals - global_names - nonlocal_names)
        initial_non_imports = (set(params) | set(sticky_non_imports)) - global_names - nonlocal_names
        func_frame = ScopeFrame(
            "function",
            node.name,
            symbol,
            local_defs,
            {},
            initial_non_imports,
            global_names=global_names,
            nonlocal_names=nonlocal_names,
            reserved_locals=local_bound_names,
            sticky_non_imports=sticky_non_imports,
        )
        self.scope_stack.append(func_frame)
        self.parameters_stack.append(params)
        for index, (arg, param_kind, has_default, is_receiver) in enumerate(extracted_params):
            param_symbol = f"{symbol}({arg.arg})"
            self.facts.append(
                create_fact(
                    self.manifest,
                    FactTypes.PARAMETER_DECLARED,
                    RuleIds.PY_DECLARATIONS,
                    EvidenceTiers.TIER3,
                    evidence(self.rel, getattr(arg, "lineno", node.lineno), getattr(arg, "end_lineno", node.lineno), "PythonAstExtractor", ScannerVersions.AST),
                    source_symbol=symbol,
                    target_symbol=param_symbol,
                    contract_element=arg.arg,
                    properties={
                        **_symbol_props("target", _symbol_id(param_symbol, "parameter"), "parameter", param_symbol),
                        "parameterName": arg.arg,
                        "parameterType": _safe_name(arg.annotation),
                        "parameterOrdinal": index,
                        "parameterKind": param_kind,
                        "hasDefault": "true" if has_default else "false",
                        "isReceiver": "true" if is_receiver else "false",
                    },
                )
            )
        self._visit_http_scoped_statements(node.body, func_frame)
        self.parameters_stack.pop()
        self.scope_stack.pop()

    def _field_fact(self, node: ast.AST, name: str, containing: str, annotation: str, value: ast.AST | None) -> None:
        target = f"{containing}.{name}"
        context = self.class_context_stack[-1] if self.class_context_stack else None
        tier = EvidenceTiers.TIER2 if context and (context.is_pydantic or context.is_dataclass or context.is_sqlalchemy) else EvidenceTiers.TIER3
        self.facts.append(
            create_fact(
                self.manifest,
                FactTypes.FIELD_DECLARED,
                RuleIds.PY_DECLARATIONS,
                tier,
                self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                source_symbol=containing,
                target_symbol=target,
                contract_element=target,
                properties={"fieldName": name, "memberName": name, "fieldType": annotation, "containingType": containing, "targetSymbol": target},
            )
        )
        if context and (context.is_pydantic or context.is_dataclass):
            rule = RuleIds.PYDANTIC if context.is_pydantic else RuleIds.DATACLASS
            self.facts.append(
                create_fact(
                    self.manifest,
                    FactTypes.SERIALIZER_CONTRACT_MEMBER,
                    rule,
                    EvidenceTiers.TIER2,
                    self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                    source_symbol=containing,
                    target_symbol=target,
                    contract_element=target,
                    properties={"contractName": containing.split(".")[-1], "memberName": name, "fieldName": name, "containingType": containing, "targetSymbol": target},
                )
            )
        if context and context.is_sqlalchemy and _is_sqlalchemy_column_value(self._call_name(value) if isinstance(value, ast.Call) else ""):
            self._column_fact(node, name, containing, value)

    def _column_fact(self, node: ast.AST, name: str, containing: str, value: ast.AST | None) -> None:
        target = f"{containing}.{name}"
        column_name = _first_call_string(value) or name
        self.facts.append(
            create_fact(
                self.manifest,
                FactTypes.DATABASE_COLUMN_MAPPING,
                RuleIds.SQLALCHEMY,
                EvidenceTiers.TIER2,
                self._span(node, "PythonAstExtractor", ScannerVersions.INTEGRATION),
                source_symbol=containing,
                target_symbol=target,
                contract_element=target,
                properties={"tableName": self.class_context_stack[-1].table_name if self.class_context_stack else None, "columnName": column_name, "fieldName": name, "memberName": name, "containingType": containing, "targetSymbol": target},
            )
        )

    def _record_framework_assignment(self, node: ast.Assign) -> None:
        if len(node.targets) != 1 or not isinstance(node.targets[0], ast.Name) or not isinstance(node.value, ast.Call):
            return
        target = node.targets[0].id
        call = self._call_name(node.value)
        if call.endswith("FastAPI"):
            self.ctx.app_vars.add(target)
        if call.endswith("APIRouter"):
            prefix = self.ctx.resolved_router_prefixes.get(target) or _kw_literal(node.value, "prefix") or ""
            self.ctx.app_vars.add(target)
            self.ctx.router_prefixes[target] = prefix
        if call.endswith("Flask") or call.endswith("Blueprint"):
            self.ctx.flask_vars.add(target)

    def _record_config_assignment(self, node: ast.Assign) -> None:
        if not self.rel.endswith(".py") or "config" not in self.rel.lower():
            return
        if len(node.targets) != 1 or not isinstance(node.targets[0], ast.Name):
            return
        if not isinstance(node.value, (ast.Constant, ast.List, ast.Tuple, ast.Dict)):
            return
        key = node.targets[0].id
        self.facts.append(create_fact(self.manifest, FactTypes.CONFIG_KEY_DECLARED, RuleIds.CONFIG, EvidenceTiers.TIER2, self._span(node, "PythonAstExtractor", ScannerVersions.CONFIG), source_symbol=self.containing_symbol, target_symbol=key, contract_element=key, properties={"keyPath": key, "name": key, "valueKind": node.value.__class__.__name__}))

    def _record_class_column_assignment(self, node: ast.Assign) -> None:
        if not self._in_direct_class_body() or not self.class_context_stack or not self.class_context_stack[-1].is_sqlalchemy:
            return
        if len(node.targets) != 1 or not isinstance(node.targets[0], ast.Name):
            return
        if not _is_sqlalchemy_column_value(self._call_name(node.value)):
            return
        containing = self._current_class_symbol() or self.module
        self._column_fact(node, node.targets[0].id, containing, node.value)

    def _record_field_alias(self, node: ast.Assign) -> None:
        if len(node.targets) != 1 or not isinstance(node.targets[0], ast.Attribute):
            return
        target = node.targets[0]
        if _safe_name(target.value) != "self" or not isinstance(node.value, (ast.Name, ast.Attribute)):
            return
        containing = self.containing_symbol or self.module
        class_symbol = self._current_class_symbol()
        field_symbol = f"{class_symbol}.{target.attr}" if class_symbol else f"{self.module}.{target.attr}"
        origin = _safe_name(node.value)
        origin_kind = "parameter" if self.parameters_stack and isinstance(node.value, ast.Name) and node.value.id in self.parameters_stack[-1] else "name"
        origin_symbol = _scoped_value_symbol(containing, origin)
        self.facts.append(
            create_fact(
                self.manifest,
                FactTypes.FIELD_ALIAS,
                RuleIds.PY_ARGUMENT,
                EvidenceTiers.TIER3,
                self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                source_symbol=containing,
                target_symbol=field_symbol,
                contract_element=target.attr,
                properties={
                    **_symbol_props("target", _symbol_id(field_symbol, "field"), "field", field_symbol),
                    **_symbol_props("origin", _symbol_id(origin_symbol, origin_kind), origin_kind, origin_symbol),
                    "fieldSymbol": field_symbol,
                    "fieldSymbolKind": "field",
                    "originSymbol": origin,
                    "originSymbolKind": origin_kind,
                    "expressionHash": _node_hash(node.value),
                },
            )
        )

    def _record_route(self, node: ast.Call) -> None:
        if not isinstance(node.func, ast.Attribute):
            return
        receiver = self._resolve_name(_name_of(node.func.value))
        method = HTTP_METHODS.get(node.func.attr)
        route_literal = _first_string(node)
        if not receiver or not route_literal:
            return
        is_fastapi = receiver in self.ctx.app_vars and ("fastapi" in self.ctx.imports or "fastapi" in self.ctx.dependencies)
        local_receiver = _name_of(node.func.value)
        is_flask = (local_receiver in self.ctx.flask_vars or receiver in self.ctx.flask_vars) and ("flask" in self.ctx.imports or "flask" in self.ctx.dependencies)
        if not (is_fastapi or is_flask):
            return
        methods = [method] if method else _methods_kw(node) or ["ANY"]
        prefix = self.ctx.router_prefixes.get(receiver, "")
        full_path = combine_paths(prefix, route_literal)
        template, key = normalize_path_key(full_path)
        for http_method in methods:
            rule = RuleIds.FASTAPI if is_fastapi else RuleIds.FLASK if is_flask else RuleIds.PY_BOUNDARY
            tier = EvidenceTiers.TIER2 if is_fastapi or is_flask else EvidenceTiers.TIER3
            handler = self._decorated_function_stack[-1] if self._decorated_function_stack else (self.containing_symbol or self.module)
            self.facts.append(
                create_fact(
                    self.manifest,
                    FactTypes.HTTP_ROUTE_BINDING,
                    rule,
                    tier,
                    self._span(node, "PythonAstExtractor", ScannerVersions.INTEGRATION),
                    source_symbol=handler,
                    target_symbol=handler,
                    contract_element=handler,
                    properties={"httpMethod": http_method, "methodName": handler.split(".")[-1], "normalizedPathTemplate": template, "normalizedPathKey": key, "routeTemplate": route_literal, "targetSymbol": handler},
                )
            )

    def _resolve_http_client_receiver(self, head: str) -> tuple[str, str]:
        """Resolve an HTTP-client receiver head strictly from in-file lexical/import bindings.

        Package metadata never binds a Python receiver. Returns (resolved_target, binding_state)
        where binding_state is one of 'imported', 'shadowed-local', 'shadowed-module', 'unbound'.
        """
        force_global = False
        if self.scope_stack and self.scope_stack[-1].kind == "class":
            frame = self.scope_stack[-1]
            if head in frame.global_names:
                force_global = True
            elif head in frame.non_import_bindings:
                return head, "shadowed-local"
            elif head in frame.import_aliases:
                return frame.import_aliases[head], "imported"
        if not force_global:
            for frame in reversed(self.scope_stack):
                if frame.kind == "class":
                    continue
                if head in frame.global_names:
                    force_global = True
                    break
                if head in frame.nonlocal_names:
                    continue
                if head in frame.non_import_bindings:
                    return head, "shadowed-local"
                if head in frame.import_aliases:
                    return frame.import_aliases[head], "imported"
                if head in frame.reserved_locals:
                    return head, "unbound"
        in_function = any(frame.kind == "function" for frame in self.scope_stack)
        module_state = self.module_final_frame if in_function else self.module_frame
        if head in module_state.non_import_bindings:
            return head, "shadowed-module"
        if head in module_state.import_aliases:
            return module_state.import_aliases[head], "imported"
        return head, "unbound"

    def _record_http_client(self, node: ast.Call) -> None:
        raw_name = _call_name(node)
        if not raw_name:
            return
        raw_head, sep, tail = raw_name.partition(".")
        resolved_head, binding_state = self._resolve_http_client_receiver(raw_head)
        resolved_name = resolved_head + (sep + tail if sep else "")
        parts = resolved_name.split(".")
        if len(parts) < 2 or parts[0] not in {"requests", "httpx"}:
            return
        method = parts[-1].upper()
        if method == "REQUEST":
            method = (_literal_arg(node, 0) or "ANY").upper()
            url = _literal_arg(node, 1)
        else:
            url = _literal_arg(node, 0)
        props: dict[str, object] = {
            **self._occurrence(node),
            "httpMethod": method,
            "methodName": parts[-1],
            "receiverBinding": binding_state,
            "targetSymbol": resolved_name,
        }
        if url:
            template, key = normalize_path_key(url)
            props.update({"urlHash": sha256_hex(url, 32), "normalizedPathTemplate": template, "normalizedPathKey": key, "urlPath": template})
            if binding_state == "imported":
                tier = EvidenceTiers.TIER2
            else:
                tier = EvidenceTiers.TIER3
                props["tierReason"] = (
                    "local-binding-shadows-http-client-name"
                    if binding_state == "shadowed-local"
                    else "module-binding-shadows-http-client-name"
                    if binding_state == "shadowed-module"
                    else "no-in-file-import-binding"
                )
        else:
            props.update({"urlKind": "dynamic", "dynamicReason": "non-literal-url"})
            if binding_state != "imported":
                props["tierReason"] = (
                    "local-binding-shadows-http-client-name"
                    if binding_state == "shadowed-local"
                    else "module-binding-shadows-http-client-name"
                    if binding_state == "shadowed-module"
                    else "no-in-file-import-binding"
                )
            tier = EvidenceTiers.TIER3
        self.facts.append(create_fact(self.manifest, FactTypes.HTTP_CALL_DETECTED, RuleIds.HTTP_CLIENT, tier, self._span(node, "PythonAstExtractor", ScannerVersions.INTEGRATION), source_symbol=self.containing_symbol, target_symbol=resolved_name, contract_element=resolved_name, properties=props))

    def _record_config_read(self, node: ast.Call) -> None:
        name = self._call_name(node)
        if name not in {"os.getenv", "environ.get", "os.environ.get"}:
            return
        key = _literal_arg(node, 0)
        if not key:
            self.facts.append(create_fact(self.manifest, FactTypes.ANALYSIS_GAP, RuleIds.CONFIG, EvidenceTiers.TIER4, self._span(node, "PythonAstExtractor", ScannerVersions.CONFIG), source_symbol=self.containing_symbol, target_symbol="dynamic-config-key", properties={"gapKind": "dynamic-config-key", "expressionHash": _node_hash(node)}))
            return
        self.facts.append(create_fact(self.manifest, FactTypes.CONFIG_KEY_DECLARED, RuleIds.CONFIG, EvidenceTiers.TIER2, self._span(node, "PythonAstExtractor", ScannerVersions.CONFIG), source_symbol=self.containing_symbol, target_symbol=key, contract_element=key, properties={"keyPath": key, "name": key, "accessKind": name}))

    def _record_config_subscript(self, node: ast.Subscript) -> None:
        if self._resolve_name(_safe_name(node.value)) != "os.environ":
            return
        key = _constant_string(node.slice)
        if not key:
            self.facts.append(create_fact(self.manifest, FactTypes.ANALYSIS_GAP, RuleIds.CONFIG, EvidenceTiers.TIER4, self._span(node, "PythonAstExtractor", ScannerVersions.CONFIG), source_symbol=self.containing_symbol, target_symbol="dynamic-config-key", properties={"gapKind": "dynamic-config-key", "expressionHash": _node_hash(node)}))
            return
        self.facts.append(create_fact(self.manifest, FactTypes.CONFIG_KEY_DECLARED, RuleIds.CONFIG, EvidenceTiers.TIER2, self._span(node, "PythonAstExtractor", ScannerVersions.CONFIG), source_symbol=self.containing_symbol, target_symbol=key, contract_element=key, properties={"keyPath": key, "name": key, "accessKind": "os.environ[]"}))

    def _record_sql_call(self, node: ast.Call) -> None:
        literal = _first_string(node)
        call = self._call_name(node)
        if not literal:
            if call.endswith(".execute") or call.endswith(".executemany") or call.endswith("text") or any(isinstance(arg, (ast.JoinedStr, ast.BinOp)) for arg in node.args):
                self.facts.append(create_fact(self.manifest, FactTypes.ANALYSIS_GAP, RuleIds.SQL, EvidenceTiers.TIER4, self._span(node, "PythonAstExtractor", ScannerVersions.SQL), source_symbol=self.containing_symbol, target_symbol="dynamic-sql", properties={"gapKind": "dynamic-sql", "dynamicReason": "non-literal-sql-argument", "expressionHash": _node_hash(node)}))
            return
        if not (call.endswith(".execute") or call.endswith(".executemany") or call.endswith("text") or is_sql_like(literal)):
            return
        source_kind = "orm-text" if call.endswith("text") else "dbapi-execute" if ".execute" in call else "literal-string"
        tier = EvidenceTiers.TIER2 if call.endswith("text") and "sqlalchemy" in self.ctx.imports else EvidenceTiers.TIER3
        site = self._occurrence(node)
        span = self._span(node, "PythonAstExtractor", ScannerVersions.SQL)
        self.facts.append(create_fact(self.manifest, FactTypes.SQL_TEXT_USED, RuleIds.SQL, tier, span, source_symbol=self.containing_symbol, target_symbol=self.containing_symbol or "sql-literal", properties={**site, "textHash": text_hash(literal), "textLength": len(literal), "operationName": operation_name(literal), "sqlSourceKind": source_kind, "targetSymbol": self.containing_symbol or "sql-literal"}))
        pattern_props = query_shape_properties(literal, source_kind)
        if pattern_props.get("queryShapeHash"):
            target = pattern_props.get("tableName") or self.containing_symbol or "sql-literal"
            self.facts.append(create_fact(self.manifest, FactTypes.QUERY_PATTERN_DETECTED, RuleIds.SQL, tier, span, source_symbol=self.containing_symbol, target_symbol=target, contract_element=target, properties={**site, **pattern_props, "targetSymbol": target}))

    def _occurrence(self, node: ast.expr) -> dict[str, object]:
        # CPython reports UTF-8 byte columns, even for decoded Unicode input.
        site: dict[str, object] = {}
        if node.end_lineno is not None and node.end_col_offset is not None:
            key = f"{self.rel}|{node.lineno}|{node.col_offset}|{node.end_lineno}|{node.end_col_offset}"
            site = {
                "startByteColumn": node.col_offset,
                "endByteColumn": node.end_col_offset,
                "occurrenceId": "py1-" + sha256_hex(key, 32),
            }
        return site

    def _record_invocation(self, node: ast.Call) -> None:
        name = self._call_name(node)
        if not name:
            return
        site = self._occurrence(node)
        lexical_target = self._resolve_lexical_callable(node.func.id) if isinstance(node.func, ast.Name) else None
        source_props: dict[str, str] = {}
        owner_frame = self._current_owner_frame()
        if owner_frame is not None:
            source_props = _symbol_props("source", _symbol_id(owner_frame.symbol, owner_frame.kind), owner_frame.kind, owner_frame.symbol)
        target_props: dict[str, str] = {}
        if lexical_target is not None:
            target_sym, target_kind = lexical_target
            target_props = _symbol_props("target", _symbol_id(target_sym, target_kind), target_kind, target_sym)
        self.facts.append(create_fact(self.manifest, FactTypes.INVOCATION_NAME, RuleIds.PY_INVOCATION, EvidenceTiers.TIER3, self._span(node, "PythonAstExtractor", ScannerVersions.AST), source_symbol=self.containing_symbol, target_symbol=name, contract_element=name.split(".")[-1], properties={**site, "methodName": name.split(".")[-1], "name": name.split(".")[-1], "targetSymbol": name, "expressionHash": _node_hash(node.func)}))
        self.facts.append(create_fact(self.manifest, FactTypes.CALL_EDGE, RuleIds.PY_CALLGRAPH, EvidenceTiers.TIER3, self._span(node, "PythonAstExtractor", ScannerVersions.AST), source_symbol=self.containing_symbol, target_symbol=name, contract_element=name.split(".")[-1], properties={**site, **source_props, **target_props, "callKind": "Invocation", "methodName": name.split(".")[-1], "targetSymbol": name}))

    def _record_object_creation(self, node: ast.Call) -> None:
        name = self._call_name(node)
        if not name or not name.split(".")[-1][:1].isupper():
            return
        assigned = ""
        lexical_target = self._resolve_lexical_callable(node.func.id) if isinstance(node.func, ast.Name) else None
        target_props: dict[str, str] = {}
        if lexical_target is not None and lexical_target[1] == "class":
            target_sym, target_kind = lexical_target
            target_props = _symbol_props("target", _symbol_id(target_sym, target_kind), target_kind, target_sym)
        self.facts.append(create_fact(self.manifest, FactTypes.OBJECT_CREATED, RuleIds.PY_OBJECT, EvidenceTiers.TIER3, self._span(node, "PythonAstExtractor", ScannerVersions.AST), source_symbol=self.containing_symbol, target_symbol=name, contract_element=name.split(".")[-1], properties={**self._occurrence(node), **target_props, "createdType": name, "typeName": name.split(".")[-1], "constructorSymbol": name, "assignedTo": assigned, "argumentCount": len(node.args)}))

    def _record_argument_flow(self, node: ast.Call) -> None:
        if not self.parameters_stack:
            return
        params = self.parameters_stack[-1]
        callee = self._call_name(node)
        if not callee:
            return
        for idx, arg in enumerate(node.args):
            if isinstance(arg, ast.Name) and arg.id in params:
                source_parameter_symbol = f"{self.containing_symbol}({arg.id})" if self.containing_symbol else arg.id
                target_parameter_name = f"arg{idx}"
                target_parameter_symbol = f"{callee}({target_parameter_name})"
                self.facts.append(
                    create_fact(
                        self.manifest,
                        FactTypes.ARGUMENT_PASSED,
                        RuleIds.PY_ARGUMENT,
                        EvidenceTiers.TIER3,
                        self._span(arg, "PythonAstExtractor", ScannerVersions.AST),
                        source_symbol=self.containing_symbol,
                        target_symbol=callee,
                        contract_element=callee.split(".")[-1],
                        properties={
                            **self._occurrence(arg),
                            "parentOccurrenceId": self._occurrence(node).get("occurrenceId"),
                            **_symbol_props("argument", _symbol_id(source_parameter_symbol, "parameter"), "parameter", source_parameter_symbol),
                            **_symbol_props("parameter", _symbol_id(target_parameter_symbol, "unresolved-parameter"), "unresolved-parameter", target_parameter_symbol),
                            "parameterOrdinal": idx,
                            "parameterName": target_parameter_name,
                            "parameterIdentityStatus": "unresolvedOrdinalPlaceholder",
                            "argumentOrdinal": idx,
                            "argumentExpressionKind": "Name",
                            "argumentExpressionHash": _node_hash(arg),
                            "argumentSymbol": arg.id,
                            "argumentSymbolKind": "parameter",
                            "sourceParameterSymbol": source_parameter_symbol,
                            "targetParameterSymbol": target_parameter_symbol,
                            "targetSymbol": callee,
                        },
                    )
                )

    def _record_local_alias(self, node: ast.Assign) -> None:
        if len(node.targets) != 1 or not isinstance(node.targets[0], ast.Name):
            return
        if not isinstance(node.value, (ast.Name, ast.Attribute)):
            return
        alias = node.targets[0].id
        origin = _safe_name(node.value)
        alias_symbol = f"{self.containing_symbol}({alias})" if self.containing_symbol else alias
        origin_kind = "parameter" if self.parameters_stack and isinstance(node.value, ast.Name) and node.value.id in self.parameters_stack[-1] else "name"
        origin_symbol = _scoped_value_symbol(self.containing_symbol, origin)
        self.facts.append(
            create_fact(
                self.manifest,
                FactTypes.LOCAL_ALIAS,
                RuleIds.PY_ARGUMENT,
                EvidenceTiers.TIER3,
                self._span(node, "PythonAstExtractor", ScannerVersions.AST),
                source_symbol=self.containing_symbol,
                target_symbol=alias,
                contract_element=alias,
                properties={
                    **_symbol_props("target", _symbol_id(alias_symbol, "local"), "local", alias_symbol),
                    **_symbol_props("origin", _symbol_id(origin_symbol, origin_kind), origin_kind, origin_symbol),
                    "aliasSymbol": alias,
                    "aliasSymbolKind": "local",
                    "originSymbol": origin,
                    "originSymbolKind": origin_kind,
                    "expressionHash": _node_hash(node.value),
                },
            )
        )

    def _call_name(self, node: ast.AST | None) -> str:
        if not isinstance(node, ast.Call):
            return ""
        return self._resolve_name(_call_name(node))

    def _resolve_name(self, value: str) -> str:
        if not value:
            return value
        head, sep, tail = value.partition(".")
        resolved = self.ctx.import_aliases.get(head)
        if not resolved:
            return value
        return resolved + (sep + tail if sep else "")

    def _span(self, node: ast.AST, extractor: str, version: str):
        return evidence(self.rel, getattr(node, "lineno", 1), getattr(node, "end_lineno", getattr(node, "lineno", 1)), extractor, version)


def _gap(manifest: ScanManifest, rel: str, kind: str, message: str, line: int = 1) -> CodeFact:
    return create_fact(manifest, FactTypes.ANALYSIS_GAP, RuleIds.PY_BOUNDARY, EvidenceTiers.TIER4, evidence(rel, line, line, "PythonAstExtractor", ScannerVersions.AST), target_symbol=rel, properties={"gapKind": kind, "messageHash": sha256_hex(message, 32)})


def _prepass_python_files(files: list[ParsedPythonFile]) -> PythonPrepass:
    aliases_by_file: dict[str, dict[str, str]] = {}
    local_router_prefixes: dict[str, str] = {}
    local_flask_vars: set[str] = set()
    include_prefixes: dict[str, str] = {}
    for item in files:
        aliases = _import_aliases(item.root, item.module, item.path.name == "__init__.py")
        aliases_by_file[item.rel] = aliases
        for node in ast.walk(item.root):
            if isinstance(node, ast.Assign) and len(node.targets) == 1 and isinstance(node.targets[0], ast.Name) and isinstance(node.value, ast.Call):
                call = _resolve_alias(_call_name(node.value), aliases)
                if call.endswith("APIRouter"):
                    local_router_prefixes[f"{item.module}.{node.targets[0].id}"] = _kw_literal(node.value, "prefix") or ""
                if call.endswith("Flask") or call.endswith("Blueprint"):
                    local_flask_vars.add(_module_symbol(item.module, node.targets[0].id))
            if isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute) and node.func.attr == "include_router" and node.args:
                router_symbol = _resolve_router_symbol(_safe_name(node.args[0]), item.module, aliases)
                if router_symbol:
                    include_prefixes[router_symbol] = _kw_literal(node, "prefix") or ""
    include_prefixes = _normalize_include_prefixes(include_prefixes, local_router_prefixes)
    router_prefixes_by_file: dict[str, dict[str, str]] = {}
    for item in files:
        aliases = aliases_by_file.get(item.rel, {})
        module_prefixes: dict[str, str] = {}
        for symbol, local_prefix in local_router_prefixes.items():
            module, _, local_name = symbol.rpartition(".")
            if module != item.module:
                continue
            module_prefixes[local_name] = combine_paths(include_prefixes.get(symbol, ""), local_prefix)
        for local_name, imported in aliases.items():
            if imported in local_router_prefixes:
                module_prefixes[local_name] = combine_paths(include_prefixes.get(imported, ""), local_router_prefixes[imported])
        if module_prefixes:
            router_prefixes_by_file[item.rel] = module_prefixes
    flask_vars_by_file = _flask_vars_by_file(files, aliases_by_file, local_flask_vars)
    return PythonPrepass(aliases_by_file, router_prefixes_by_file, flask_vars_by_file)


def _flask_vars_by_file(files: list[ParsedPythonFile], aliases_by_file: dict[str, dict[str, str]], local_flask_vars: set[str]) -> dict[str, set[str]]:
    result: dict[str, set[str]] = {}
    for item in files:
        aliases = aliases_by_file.get(item.rel, {})
        module_vars: set[str] = set()
        for symbol in local_flask_vars:
            module, _, local_name = symbol.rpartition(".")
            if module == item.module:
                module_vars.add(local_name)
                module_vars.add(symbol)
        for local_name, imported in aliases.items():
            if any(_symbols_match(imported, flask_symbol) for flask_symbol in local_flask_vars):
                module_vars.add(local_name)
                module_vars.add(imported)
        if module_vars:
            result[item.rel] = module_vars
    return result


def _normalize_include_prefixes(include_prefixes: dict[str, str], local_router_prefixes: dict[str, str]) -> dict[str, str]:
    normalized = dict(include_prefixes)
    for symbol, prefix in include_prefixes.items():
        parts = symbol.split(".")
        if len(parts) > 2:
            normalized.setdefault(".".join(parts[1:]), prefix)
        candidates = [
            candidate
            for candidate in local_router_prefixes
            if symbol == candidate or symbol.endswith("." + candidate) or candidate.endswith("." + symbol)
        ]
        if len(candidates) == 1:
            normalized.setdefault(candidates[0], prefix)
    return normalized


def _module_symbol(module: str, name: str) -> str:
    return f"{module}.{name}" if module else name


def _symbols_match(left: str, right: str) -> bool:
    return left == right or left.endswith("." + right) or right.endswith("." + left)


def _resolve_import_from_module(
    current_module: str,
    is_package_init: bool,
    level: int,
    module: str | None,
) -> str | None:
    if level == 0:
        return module
    if not current_module or current_module == "__init__":
        return None
    package_parts = current_module.split(".") if is_package_init else current_module.split(".")[:-1]
    ascend = level - 1
    if ascend >= len(package_parts):
        return None
    base_parts = package_parts[: len(package_parts) - ascend]
    if module:
        full_parts = [*base_parts, *module.split(".")]
    else:
        full_parts = base_parts
    return ".".join(full_parts) if full_parts else None


def _import_aliases(root: ast.Module, current_module: str = "", is_package_init: bool = False) -> dict[str, str]:
    aliases: dict[str, str] = {}
    for node in root.body:
        if isinstance(node, ast.Import):
            for alias in node.names:
                root_name = alias.name.split(".")[0]
                if alias.asname:
                    aliases[alias.asname] = alias.name
                else:
                    aliases[root_name] = root_name
        elif isinstance(node, ast.ImportFrom):
            resolved_module = _resolve_import_from_module(current_module, is_package_init, node.level, node.module)
            if resolved_module:
                for alias in node.names:
                    if alias.name != "*":
                        aliases[alias.asname or alias.name] = f"{resolved_module}.{alias.name}"
            elif node.level > 0:
                for alias in node.names:
                    if alias.name != "*":
                        aliases.pop(alias.asname or alias.name, None)
    return aliases


def _resolve_router_symbol(value: str, module: str, aliases: dict[str, str]) -> str:
    if not value:
        return ""
    resolved = _resolve_alias(value, aliases)
    if "." in resolved:
        return resolved
    return f"{module}.{resolved}"


def _resolve_alias(value: str, aliases: dict[str, str]) -> str:
    head, sep, tail = value.partition(".")
    resolved = aliases.get(head)
    if not resolved:
        return value
    return resolved + (sep + tail if sep else "")


def _seed_context_imports(ctx: PythonContext, aliases: dict[str, str]) -> None:
    for target in aliases.values():
        root = target.split(".", 1)[0]
        ctx.imports.add(root)
        if root == "sqlalchemy":
            ctx.sqlalchemy_imported = True


def _safe_name(node: ast.AST | None) -> str:
    if node is None:
        return ""
    if isinstance(node, ast.Name):
        return node.id
    if isinstance(node, ast.Attribute):
        base = _safe_name(node.value)
        return f"{base}.{node.attr}" if base else node.attr
    if isinstance(node, ast.Subscript):
        return _safe_name(node.value)
    if isinstance(node, ast.Call):
        return _safe_name(node.func)
    if isinstance(node, ast.Constant):
        return str(node.value)
    return node.__class__.__name__


def _call_name(node: ast.Call) -> str:
    return _safe_name(node.func)


def _name_of(node: ast.AST) -> str:
    return _safe_name(node)


def _decorator_name(node: ast.AST) -> str:
    return _safe_name(node.func if isinstance(node, ast.Call) else node)


def _first_string(node: ast.Call) -> str | None:
    return _literal_arg(node, 0)


def _literal_arg(node: ast.Call, index: int) -> str | None:
    if index >= len(node.args):
        return None
    value = node.args[index]
    return value.value if isinstance(value, ast.Constant) and isinstance(value.value, str) else None


def _kw_literal(node: ast.Call, key: str) -> str | None:
    for keyword in node.keywords:
        if keyword.arg == key and isinstance(keyword.value, ast.Constant) and isinstance(keyword.value.value, str):
            return keyword.value.value
    return None


def _methods_kw(node: ast.Call) -> list[str] | None:
    for keyword in node.keywords:
        if keyword.arg == "methods" and isinstance(keyword.value, (ast.List, ast.Tuple)):
            result = [elt.value.upper() for elt in keyword.value.elts if isinstance(elt, ast.Constant) and isinstance(elt.value, str)]
            return result or None
    return None


def _constant_string(node: ast.AST) -> str | None:
    if isinstance(node, ast.Constant) and isinstance(node.value, str):
        return node.value
    return None


def _first_call_string(node: ast.AST | None) -> str | None:
    if not isinstance(node, ast.Call) or not node.args:
        return None
    return _constant_string(node.args[0])


def _is_sqlalchemy_column_value(name: str) -> bool:
    return name.endswith("Column") or name.endswith("mapped_column")


def _tablename(statements: Iterable[ast.stmt]) -> str | None:
    for stmt in statements:
        if not _is_tablename_assignment(stmt):
            continue
        value = stmt.value if isinstance(stmt, (ast.Assign, ast.AnnAssign)) else None
        return _constant_string(value) if value else None
    return None


def _is_tablename_assignment(node: ast.stmt) -> bool:
    if isinstance(node, ast.Assign) and len(node.targets) == 1:
        target = node.targets[0]
    elif isinstance(node, ast.AnnAssign):
        target = node.target
    else:
        return False
    return isinstance(target, ast.Name) and target.id == "__tablename__"


def _node_hash(node: ast.AST) -> str:
    return sha256_hex(ast.dump(node, include_attributes=False), 32)


def _symbol_id(display: str, kind: str) -> str:
    return f"py:{kind}:{display}"


def _scoped_value_symbol(containing: str | None, display: str) -> str:
    return f"{containing}({display})" if containing else display


def _symbol_props(role: str, symbol_id: str, kind: str, display: str) -> dict[str, str]:
    return {
        f"{role}SymbolId": symbol_id,
        f"{role}SymbolLanguage": "python",
        f"{role}SymbolKind": kind,
        f"{role}SymbolDisplayName": display,
    }


def _extract_parameters(
    node: ast.FunctionDef | ast.AsyncFunctionDef,
    in_class: bool,
) -> list[tuple[ast.arg, str, bool, bool]]:
    decorators = {_decorator_name(dec).split(".")[-1] for dec in node.decorator_list}
    has_receiver = in_class and "staticmethod" not in decorators

    positional = [*node.args.posonlyargs, *node.args.args]
    default_offset = len(positional) - len(node.args.defaults)
    result: list[tuple[ast.arg, str, bool, bool]] = []
    for idx, arg in enumerate(node.args.posonlyargs):
        result.append((arg, "positional_only", idx >= default_offset, has_receiver and len(result) == 0))
    for offset, arg in enumerate(node.args.args):
        pos_idx = len(node.args.posonlyargs) + offset
        result.append((arg, "positional_or_keyword", pos_idx >= default_offset, has_receiver and len(result) == 0))
    if node.args.vararg is not None:
        result.append((node.args.vararg, "var_positional", False, False))
    for kw_arg, kw_default in zip(node.args.kwonlyargs, node.args.kw_defaults):
        result.append((kw_arg, "keyword_only", kw_default is not None, False))
    if node.args.kwarg is not None:
        result.append((node.args.kwarg, "var_keyword", False, False))
    return result


def _collect_target_names(target: ast.AST | None, names: set[str]) -> None:
    if target is None:
        return
    if isinstance(target, ast.Name):
        names.add(target.id)
    elif isinstance(target, (ast.Tuple, ast.List)):
        for elt in target.elts:
            _collect_target_names(elt, names)
    elif isinstance(target, ast.Starred):
        _collect_target_names(target.value, names)


def _collect_pattern_names(pattern: ast.pattern | None, names: set[str]) -> None:
    if pattern is None:
        return
    if isinstance(pattern, ast.MatchAs):
        if pattern.name:
            names.add(pattern.name)
        _collect_pattern_names(pattern.pattern, names)
    elif isinstance(pattern, ast.MatchStar):
        if pattern.name:
            names.add(pattern.name)
    elif isinstance(pattern, ast.MatchMapping):
        if pattern.rest:
            names.add(pattern.rest)
        for sub in pattern.patterns:
            _collect_pattern_names(sub, names)
    elif isinstance(pattern, ast.MatchSequence):
        for sub in pattern.patterns:
            _collect_pattern_names(sub, names)
    elif isinstance(pattern, ast.MatchClass):
        for sub in pattern.patterns:
            _collect_pattern_names(sub, names)
        for sub in pattern.kwd_patterns:
            _collect_pattern_names(sub, names)
    elif isinstance(pattern, ast.MatchOr):
        for sub in pattern.patterns:
            _collect_pattern_names(sub, names)


def _collect_walrus_names(node: ast.AST | None, names: set[str]) -> None:
    if node is None:
        return
    if isinstance(node, (ast.Lambda, ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
        return
    if isinstance(node, ast.NamedExpr) and isinstance(node.target, ast.Name):
        names.add(node.target.id)
    for child in ast.iter_child_nodes(node):
        _collect_walrus_names(child, names)


def _collect_nested_external_rebindings(statements: list[ast.stmt]) -> tuple[set[str], set[str]]:
    """Return (rebound_nonlocal_names, rebound_global_names) mutated inside nested functions."""
    nonlocal_names: set[str] = set()
    rebound_globals: set[str] = set()

    def scan_func(fn: ast.FunctionDef | ast.AsyncFunctionDef) -> None:
        fn_globals: set[str] = set()
        fn_nonlocals: set[str] = set()
        fn_assigned: set[str] = set()

        def walk_fn_body(stmts: list[ast.stmt]) -> None:
            for stmt in stmts:
                if isinstance(stmt, ast.Global):
                    fn_globals.update(stmt.names)
                elif isinstance(stmt, ast.Nonlocal):
                    fn_nonlocals.update(stmt.names)
                elif isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
                    fn_assigned.add(stmt.name)
                    scan_func(stmt)
                elif isinstance(stmt, ast.ClassDef):
                    fn_assigned.add(stmt.name)
                    for sub in stmt.body:
                        if isinstance(sub, (ast.FunctionDef, ast.AsyncFunctionDef)):
                            scan_func(sub)
                else:
                    if isinstance(stmt, ast.Assign):
                        for t in stmt.targets:
                            _collect_target_names(t, fn_assigned)
                    elif isinstance(stmt, (ast.AnnAssign, ast.AugAssign)):
                        if isinstance(stmt, ast.AugAssign) or stmt.value is not None:
                            _collect_target_names(stmt.target, fn_assigned)
                    elif isinstance(stmt, ast.Delete):
                        for t in stmt.targets:
                            _collect_target_names(t, fn_assigned)
                    elif isinstance(stmt, ast.Import):
                        for alias in stmt.names:
                            fn_assigned.add(alias.asname or alias.name.split(".")[0])
                    elif isinstance(stmt, ast.ImportFrom):
                        for alias in stmt.names:
                            if alias.name != "*":
                                fn_assigned.add(alias.asname or alias.name)
                    elif isinstance(stmt, (ast.For, ast.AsyncFor)):
                        _collect_target_names(stmt.target, fn_assigned)
                    elif isinstance(stmt, (ast.With, ast.AsyncWith)):
                        for item in stmt.items:
                            _collect_target_names(item.optional_vars, fn_assigned)
                    elif isinstance(stmt, ast.Match):
                        for case in stmt.cases:
                            _collect_pattern_names(case.pattern, fn_assigned)
                    _collect_walrus_names(stmt, fn_assigned)
                    for child_list in (
                        getattr(stmt, "body", None),
                        getattr(stmt, "orelse", None),
                        getattr(stmt, "finalbody", None),
                    ):
                        if isinstance(child_list, list):
                            walk_fn_body(child_list)
                    if isinstance(stmt, (ast.Try, ast.TryStar)):
                        for handler in stmt.handlers:
                            if handler.name:
                                fn_assigned.add(handler.name)
                            walk_fn_body(handler.body)
                    elif isinstance(stmt, ast.Match):
                        for case in stmt.cases:
                            walk_fn_body(case.body)

        walk_fn_body(fn.body)
        nonlocal_names.update(fn_nonlocals & fn_assigned)
        rebound_globals.update(fn_globals & fn_assigned)

    for stmt in statements:
        if isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
            scan_func(stmt)
        elif isinstance(stmt, ast.ClassDef):
            for sub in stmt.body:
                if isinstance(sub, (ast.FunctionDef, ast.AsyncFunctionDef)):
                    scan_func(sub)
        else:
            for node in ast.walk(stmt):
                if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
                    scan_func(node)

    return nonlocal_names, rebound_globals


def _is_static_false_guard(expr: ast.expr) -> bool:
    if isinstance(expr, ast.Constant) and expr.value in (False, 0):
        return True
    if isinstance(expr, ast.Name) and expr.id == "TYPE_CHECKING":
        return True
    if isinstance(expr, ast.Attribute) and expr.attr == "TYPE_CHECKING":
        return True
    return False


def _collect_scope_declarations(
    statements: list[ast.stmt],
    param_names: set[str],
) -> tuple[frozenset[str], frozenset[str], frozenset[str]]:
    """Collect compile-time (global_names, nonlocal_names, local_bound_names) for a function scope."""
    global_names: set[str] = set()
    nonlocal_names: set[str] = set()
    bound_names: set[str] = set(param_names)

    def walk(stmts: list[ast.stmt]) -> None:
        for stmt in stmts:
            if isinstance(stmt, ast.Global):
                global_names.update(stmt.names)
            elif isinstance(stmt, ast.Nonlocal):
                nonlocal_names.update(stmt.names)
            elif isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
                bound_names.add(stmt.name)
                for dec in stmt.decorator_list:
                    _collect_walrus_names(dec, bound_names)
                for default in stmt.args.defaults:
                    _collect_walrus_names(default, bound_names)
                for default in stmt.args.kw_defaults:
                    _collect_walrus_names(default, bound_names)
            elif isinstance(stmt, ast.ClassDef):
                bound_names.add(stmt.name)
                for dec in stmt.decorator_list:
                    _collect_walrus_names(dec, bound_names)
                for base in stmt.bases:
                    _collect_walrus_names(base, bound_names)
                for kw in stmt.keywords:
                    _collect_walrus_names(kw.value, bound_names)
            elif isinstance(stmt, ast.Assign):
                for t in stmt.targets:
                    _collect_target_names(t, bound_names)
                _collect_walrus_names(stmt.value, bound_names)
            elif isinstance(stmt, ast.AnnAssign):
                if isinstance(stmt.target, ast.Name):
                    bound_names.add(stmt.target.id)
                elif stmt.value is not None:
                    _collect_target_names(stmt.target, bound_names)
                _collect_walrus_names(stmt.value, bound_names)
            elif isinstance(stmt, ast.AugAssign):
                _collect_target_names(stmt.target, bound_names)
                _collect_walrus_names(stmt.value, bound_names)
            elif isinstance(stmt, ast.Delete):
                for t in stmt.targets:
                    _collect_target_names(t, bound_names)
            elif isinstance(stmt, ast.Import):
                for alias in stmt.names:
                    bound_names.add(alias.asname or alias.name.split(".")[0])
            elif isinstance(stmt, ast.ImportFrom):
                for alias in stmt.names:
                    if alias.name != "*":
                        bound_names.add(alias.asname or alias.name)
            elif isinstance(stmt, ast.If):
                _collect_walrus_names(stmt.test, bound_names)
                walk(stmt.body)
                walk(stmt.orelse)
            elif isinstance(stmt, (ast.For, ast.AsyncFor)):
                _collect_walrus_names(stmt.iter, bound_names)
                _collect_target_names(stmt.target, bound_names)
                walk(stmt.body)
                walk(stmt.orelse)
            elif isinstance(stmt, ast.While):
                _collect_walrus_names(stmt.test, bound_names)
                walk(stmt.body)
                walk(stmt.orelse)
            elif isinstance(stmt, (ast.With, ast.AsyncWith)):
                for item in stmt.items:
                    _collect_walrus_names(item.context_expr, bound_names)
                    _collect_target_names(item.optional_vars, bound_names)
                walk(stmt.body)
            elif isinstance(stmt, (ast.Try, ast.TryStar)):
                walk(stmt.body)
                for handler in stmt.handlers:
                    if handler.name:
                        bound_names.add(handler.name)
                    walk(handler.body)
                walk(stmt.orelse)
                walk(stmt.finalbody)
            elif isinstance(stmt, ast.Match):
                _collect_walrus_names(stmt.subject, bound_names)
                for case in stmt.cases:
                    _collect_pattern_names(case.pattern, bound_names)
                    _collect_walrus_names(case.guard, bound_names)
                    walk(case.body)
            else:
                _collect_walrus_names(stmt, bound_names)

    walk(statements)
    local_only = bound_names - global_names - nonlocal_names
    return frozenset(global_names), frozenset(nonlocal_names), frozenset(local_only)


def _compute_final_module_http_frame(
    statements: list[ast.stmt],
    module: str,
    module_defs: dict[str, tuple[str, str] | None],
    rebound_globals: frozenset[str],
) -> ScopeFrame:
    """Compute final end-of-module HTTP import/shadow state for deferred function-body resolution."""
    frame = ScopeFrame("module", module, module, module_defs, {}, set(rebound_globals), sticky_non_imports=rebound_globals)

    def walk(stmts: list[ast.stmt], *, unreachable: bool = False) -> None:
        for stmt in stmts:
            if isinstance(stmt, ast.If):
                AstVisitor._apply_walrus_http_shadow(stmt.test, frame)
                before = AstVisitor._snapshot_http_state(frame)
                walk(stmt.body, unreachable=unreachable or _is_static_false_guard(stmt.test))
                after_body = AstVisitor._snapshot_http_state(frame)
                AstVisitor._restore_http_state(frame, before)
                walk(stmt.orelse, unreachable=unreachable)
                after_else = AstVisitor._snapshot_http_state(frame)
                AstVisitor._restore_http_state(
                    frame,
                    AstVisitor._merge_http_states(before, [after_body, after_else], frame.sticky_non_imports),
                )
            elif isinstance(stmt, (ast.Try, ast.TryStar)):
                before = AstVisitor._snapshot_http_state(frame)
                branch_states: list[tuple[dict[str, str], set[str]]] = []
                walk(stmt.body, unreachable=unreachable)
                after_body = AstVisitor._snapshot_http_state(frame)
                branch_states.append(after_body)
                after_try = AstVisitor._merge_http_states(before, [before, after_body], frame.sticky_non_imports)
                for handler in stmt.handlers:
                    AstVisitor._restore_http_state(frame, after_try)
                    if handler.name:
                        AstVisitor._mark_frame_non_import(frame, handler.name)
                    walk(handler.body, unreachable=unreachable)
                    branch_states.append(AstVisitor._snapshot_http_state(frame))
                if stmt.orelse:
                    AstVisitor._restore_http_state(frame, after_body)
                    walk(stmt.orelse, unreachable=unreachable)
                    branch_states.append(AstVisitor._snapshot_http_state(frame))
                AstVisitor._restore_http_state(
                    frame,
                    AstVisitor._merge_http_states(before, branch_states, frame.sticky_non_imports),
                )
                if stmt.finalbody:
                    walk(stmt.finalbody, unreachable=unreachable)
            elif isinstance(stmt, (ast.For, ast.AsyncFor)):
                AstVisitor._apply_walrus_http_shadow(stmt.iter, frame)
                before = AstVisitor._snapshot_http_state(frame)
                AstVisitor._apply_target_http_shadow(stmt.target, frame)
                walk(stmt.body, unreachable=unreachable)
                after_body = AstVisitor._snapshot_http_state(frame)
                branch_states = [before, after_body]
                if stmt.orelse:
                    AstVisitor._restore_http_state(
                        frame,
                        AstVisitor._merge_http_states(before, [before, after_body], frame.sticky_non_imports),
                    )
                    walk(stmt.orelse, unreachable=unreachable)
                    branch_states.append(AstVisitor._snapshot_http_state(frame))
                AstVisitor._restore_http_state(
                    frame,
                    AstVisitor._merge_http_states(before, branch_states, frame.sticky_non_imports),
                )
            elif isinstance(stmt, ast.While):
                AstVisitor._apply_walrus_http_shadow(stmt.test, frame)
                before = AstVisitor._snapshot_http_state(frame)
                walk(stmt.body, unreachable=unreachable or _is_static_false_guard(stmt.test))
                after_body = AstVisitor._snapshot_http_state(frame)
                branch_states = [before, after_body]
                if stmt.orelse:
                    AstVisitor._restore_http_state(
                        frame,
                        AstVisitor._merge_http_states(before, [before, after_body], frame.sticky_non_imports),
                    )
                    walk(stmt.orelse, unreachable=unreachable)
                    branch_states.append(AstVisitor._snapshot_http_state(frame))
                AstVisitor._restore_http_state(
                    frame,
                    AstVisitor._merge_http_states(before, branch_states, frame.sticky_non_imports),
                )
            elif isinstance(stmt, (ast.With, ast.AsyncWith)):
                for item in stmt.items:
                    AstVisitor._apply_walrus_http_shadow(item.context_expr, frame)
                    AstVisitor._apply_target_http_shadow(item.optional_vars, frame)
                walk(stmt.body, unreachable=unreachable)
            elif isinstance(stmt, ast.Match):
                AstVisitor._apply_walrus_http_shadow(stmt.subject, frame)
                before = AstVisitor._snapshot_http_state(frame)
                branch_states = [before]
                for case in stmt.cases:
                    AstVisitor._restore_http_state(frame, before)
                    pnames: set[str] = set()
                    _collect_pattern_names(case.pattern, pnames)
                    for name in pnames:
                        AstVisitor._mark_frame_non_import(frame, name)
                    AstVisitor._apply_walrus_http_shadow(case.guard, frame)
                    walk(case.body, unreachable=unreachable)
                    branch_states.append(AstVisitor._snapshot_http_state(frame))
                AstVisitor._restore_http_state(
                    frame,
                    AstVisitor._merge_http_states(before, branch_states, frame.sticky_non_imports),
                )
            else:
                AstVisitor._apply_stmt_http_binding(stmt, frame, unreachable=unreachable)

    walk(statements)
    return frame


def _collect_scope_bindings(
    statements: list[ast.stmt],
    owner_symbol: str,
    owner_kind: str,
    param_names: set[str],
) -> dict[str, tuple[str, str] | None]:
    bindings: dict[str, tuple[str, str] | None] = {name: None for name in param_names}

    def mark_shadow(name: str) -> None:
        bindings[name] = None

    def mark_target(target: ast.AST | None) -> None:
        names: set[str] = set()
        _collect_target_names(target, names)
        for name in names:
            mark_shadow(name)

    def mark_expr_walrus(expr: ast.AST | None) -> None:
        walrus_names: set[str] = set()
        _collect_walrus_names(expr, walrus_names)
        for name in walrus_names:
            mark_shadow(name)

    def walk_block(stmts: list[ast.stmt], conditional: bool) -> None:
        for stmt in stmts:
            if isinstance(stmt, (ast.Global, ast.Nonlocal)):
                # Fail closed on global/nonlocal directives rather than misbinding across scopes.
                for name in stmt.names:
                    mark_shadow(name)
            elif isinstance(stmt, (ast.FunctionDef, ast.AsyncFunctionDef)):
                for dec in stmt.decorator_list:
                    mark_expr_walrus(dec)
                for default in stmt.args.defaults:
                    mark_expr_walrus(default)
                for default in stmt.args.kw_defaults:
                    mark_expr_walrus(default)
                child_sym = f"{owner_symbol}.<locals>.{stmt.name}" if owner_kind == "function" else _module_symbol(owner_symbol, stmt.name)
                if conditional or stmt.name in bindings:
                    mark_shadow(stmt.name)
                else:
                    bindings[stmt.name] = (child_sym, "function")
            elif isinstance(stmt, ast.ClassDef):
                for dec in stmt.decorator_list:
                    mark_expr_walrus(dec)
                for base in stmt.bases:
                    mark_expr_walrus(base)
                for kw in stmt.keywords:
                    mark_expr_walrus(kw.value)
                child_sym = f"{owner_symbol}.<locals>.{stmt.name}" if owner_kind == "function" else _module_symbol(owner_symbol, stmt.name)
                if conditional or stmt.name in bindings:
                    mark_shadow(stmt.name)
                else:
                    bindings[stmt.name] = (child_sym, "class")
            elif isinstance(stmt, ast.Assign):
                for t in stmt.targets:
                    mark_target(t)
                mark_expr_walrus(stmt.value)
            elif isinstance(stmt, ast.AnnAssign):
                mark_target(stmt.target)
                mark_expr_walrus(stmt.value)
            elif isinstance(stmt, ast.AugAssign):
                mark_target(stmt.target)
                mark_expr_walrus(stmt.value)
            elif isinstance(stmt, ast.Delete):
                for t in stmt.targets:
                    mark_target(t)
            elif isinstance(stmt, ast.Import):
                for alias in stmt.names:
                    mark_shadow(alias.asname or alias.name.split(".")[0])
            elif isinstance(stmt, ast.ImportFrom):
                for alias in stmt.names:
                    if alias.name == "*":
                        # Wildcard imports can overwrite any prior binding in this scope with unknown targets.
                        for existing in list(bindings):
                            bindings[existing] = None
                        bindings["*"] = None
                    else:
                        mark_shadow(alias.asname or alias.name)
            elif isinstance(stmt, ast.If):
                mark_expr_walrus(stmt.test)
                walk_block(stmt.body, True)
                walk_block(stmt.orelse, True)
            elif isinstance(stmt, (ast.For, ast.AsyncFor)):
                mark_expr_walrus(stmt.iter)
                mark_target(stmt.target)
                walk_block(stmt.body, True)
                walk_block(stmt.orelse, True)
            elif isinstance(stmt, ast.While):
                mark_expr_walrus(stmt.test)
                walk_block(stmt.body, True)
                walk_block(stmt.orelse, True)
            elif isinstance(stmt, (ast.With, ast.AsyncWith)):
                for item in stmt.items:
                    mark_expr_walrus(item.context_expr)
                    mark_target(item.optional_vars)
                walk_block(stmt.body, conditional)
            elif isinstance(stmt, (ast.Try, ast.TryStar)):
                walk_block(stmt.body, True)
                for handler in stmt.handlers:
                    if handler.name:
                        mark_shadow(handler.name)
                    walk_block(handler.body, True)
                walk_block(stmt.orelse, True)
                walk_block(stmt.finalbody, True)
            elif isinstance(stmt, ast.Match):
                mark_expr_walrus(stmt.subject)
                for case in stmt.cases:
                    pattern_names: set[str] = set()
                    _collect_pattern_names(case.pattern, pattern_names)
                    for name in pattern_names:
                        mark_shadow(name)
                    mark_expr_walrus(case.guard)
                    walk_block(case.body, True)
            else:
                mark_expr_walrus(stmt)

    walk_block(statements, False)
    nonlocal_names, rebound_globals = _collect_nested_external_rebindings(statements)
    if owner_kind == "function":
        for name in nonlocal_names:
            if name in bindings:
                bindings[name] = None
    elif owner_kind == "module":
        for name in rebound_globals:
            if name in bindings:
                bindings[name] = None
    return bindings
