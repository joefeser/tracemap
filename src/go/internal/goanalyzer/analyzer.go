package goanalyzer

import (
	"bufio"
	"bytes"
	"errors"
	"fmt"
	"go/ast"
	"go/build/constraint"
	"go/importer"
	"go/parser"
	"go/token"
	"go/types"
	"os"
	"path"
	"path/filepath"
	"regexp"
	"runtime"
	"sort"
	"strconv"
	"strings"

	"github.com/joefeser/tracemap/src/go/internal/gomod"
	"github.com/joefeser/tracemap/src/go/internal/model"
	"github.com/joefeser/tracemap/src/go/internal/safety"
)

var generatedFileRe = regexp.MustCompile(`^// Code generated .* DO NOT EDIT\.$`)

type AnalysisResult struct {
	Facts               []model.CodeFact
	KnownGaps           []string
	HasGoFiles          bool
	SemanticPackages    int
	FallbackPackages    int
	TotalPackages       int
	HasReductionTrigger bool
}

type parsedGoFile struct {
	item              model.FileInventoryItem
	relDir            string
	file              *ast.File
	parseErr          error
	pkgName           string
	isTestFile        bool
	isExternalTest    bool
	isGenerated       bool
	buildConstraints  []string
	buildExcluded     bool
	importsCgo        bool
	importsReflect    bool
	importAliases     map[string]string // local alias -> import path
}

type ifaceEntry struct {
	importPath string
	name       string
	symID      string
	display    string
	iface      *types.Interface
}

type packageUnit struct {
	key            string // importPath or importPath + "_test"
	importPath     string
	pkgName        string
	relDir         string
	modPath        string
	modFileRel     string
	isMain         bool
	isExternalTest bool
	files          []*parsedGoFile
	activeFiles    []*parsedGoFile // not build-excluded, parsed AST available
	hasParseError  bool
	hasCgo         bool
	hasExcluded    bool
	hasGenerated   bool

	// Semantic checking state
	checked        bool
	checking       bool
	semanticClean  bool
	tpkg           *types.Package
	info           *types.Info
	typeErrors     []string
	missingImports map[string]struct{}
}

// Analyze parses and offline type-checks all inventoried Go packages, falling back to
// syntax/structural evidence whenever type-checking is incomplete or unavailable.
func Analyze(manifest model.ScanManifest, items []model.FileInventoryItem, modDiscovery gomod.Discovery) AnalysisResult {
	var res AnalysisResult
	fset := token.NewFileSet()

	var parsedFiles []*parsedGoFile
	for _, item := range items {
		if item.Kind != "GoSource" && item.Kind != "GoTestSource" {
			continue
		}
		res.HasGoFiles = true
		if item.Skipped {
			res.HasReductionTrigger = true
			continue
		}
		pf := parseOneGoFile(fset, item)
		parsedFiles = append(parsedFiles, pf)
	}

	if !res.HasGoFiles {
		return res
	}

	// Group parsed files into deterministic package units by (relDir, externalTest, pkgName).
	unitsByKey := make(map[string]*packageUnit)
	for _, pf := range parsedFiles {
		importPath, modInfo := modDiscovery.ResolveImportPath(pf.relDir)
		modPath := ""
		modFileRel := ""
		if modInfo != nil {
			modPath = modInfo.ModulePath
			modFileRel = modInfo.ModFileRel
		} else {
			res.HasReductionTrigger = true
		}
		unitKey := importPath
		if pf.isExternalTest {
			unitKey = importPath + "::test"
		}
		u, ok := unitsByKey[unitKey]
		if !ok {
			pkgName := pf.pkgName
			if pkgName == "" {
				pkgName = path.Base(importPath)
			}
			u = &packageUnit{
				key:            unitKey,
				importPath:     importPath,
				pkgName:        pkgName,
				relDir:         pf.relDir,
				modPath:        modPath,
				modFileRel:     modFileRel,
				isMain:         pkgName == "main",
				isExternalTest: pf.isExternalTest,
				missingImports: make(map[string]struct{}),
			}
			unitsByKey[unitKey] = u
		}
		u.files = append(u.files, pf)
		if pf.parseErr != nil {
			u.hasParseError = true
			res.HasReductionTrigger = true
		}
		if pf.importsCgo {
			u.hasCgo = true
			res.HasReductionTrigger = true
		}
		if pf.buildExcluded {
			u.hasExcluded = true
			res.HasReductionTrigger = true
		}
		if pf.isGenerated {
			u.hasGenerated = true
		}
		if !pf.buildExcluded && pf.file != nil {
			u.activeFiles = append(u.activeFiles, pf)
		}
	}

	unitKeys := make([]string, 0, len(unitsByKey))
	for k := range unitsByKey {
		unitKeys = append(unitKeys, k)
	}
	sort.Strings(unitKeys)
	res.TotalPackages = len(unitKeys)

	// Map non-external-test packages by importPath for offline local resolution.
	localByImport := make(map[string]*packageUnit)
	for _, k := range unitKeys {
		u := unitsByKey[k]
		if !u.isExternalTest {
			localByImport[u.importPath] = u
		}
	}

	imp := &offlineImporter{
		fset:          fset,
		localByImport: localByImport,
		stdCache:      make(map[string]*types.Package),
		gcImporter:    importer.ForCompiler(fset, "gc", nil),
		srcImporter:   importer.ForCompiler(fset, "source", nil),
	}

	// Type-check each package unit deterministically.
	for _, k := range unitKeys {
		u := unitsByKey[k]
		imp.checkUnit(u)
		if u.semanticClean {
			res.SemanticPackages++
		} else {
			res.FallbackPackages++
			res.HasReductionTrigger = true
		}
	}

	// Collect all compiler-resolved interfaces across cleanly checked units for types.Implements checks.
	var allInterfaces []ifaceEntry
	for _, k := range unitKeys {
		u := unitsByKey[k]
		if u.tpkg == nil {
			continue
		}
		scope := u.tpkg.Scope()
		for _, name := range scope.Names() {
			obj := scope.Lookup(name)
			tn, ok := obj.(*types.TypeName)
			if !ok || tn.IsAlias() {
				continue
			}
			if iface, ok := tn.Type().Underlying().(*types.Interface); ok && iface.NumMethods() > 0 {
				allInterfaces = append(allInterfaces, ifaceEntry{
					importPath: u.importPath,
					name:       name,
					symID:      typeSymbolID(u.importPath, name),
					display:    u.importPath + "." + name,
					iface:      iface,
				})
			}
		}
	}
	sort.Slice(allInterfaces, func(i, j int) bool {
		return allInterfaces[i].symID < allInterfaces[j].symID
	})

	// Emit facts for every package unit.
	for _, k := range unitKeys {
		u := unitsByKey[k]
		emitPackageFacts(manifest, fset, u, allInterfaces, &res)
	}

	return res
}

func parseOneGoFile(fset *token.FileSet, item model.FileInventoryItem) *parsedGoFile {
	relDir := path.Dir(item.RelativePath)
	if relDir == "." {
		relDir = ""
	}
	pf := &parsedGoFile{
		item:          item,
		relDir:        relDir,
		isTestFile:    item.Kind == "GoTestSource",
		importAliases: make(map[string]string),
	}

	data, err := os.ReadFile(item.AbsolutePath)
	if err != nil {
		pf.parseErr = err
		return pf
	}

	// Inspect header comments for generated-file marker and build constraints before parsing.
	pf.isGenerated, pf.buildConstraints, pf.buildExcluded = inspectFileDirectives(data)

	file, parseErr := parser.ParseFile(fset, item.RelativePath, data, parser.ParseComments)
	pf.file = file
	pf.parseErr = parseErr
	if file != nil {
		if file.Name != nil {
			pf.pkgName = file.Name.Name
			pf.isExternalTest = strings.HasSuffix(pf.pkgName, "_test")
		}
		for _, spec := range file.Imports {
			if spec.Path == nil {
				continue
			}
			impPath, uerr := strconv.Unquote(spec.Path.Value)
			if uerr != nil {
				continue
			}
			if impPath == "C" {
				pf.importsCgo = true
			}
			if impPath == "reflect" {
				pf.importsReflect = true
			}
			alias := defaultImportAlias(impPath)
			if spec.Name != nil && spec.Name.Name != "" && spec.Name.Name != "_" && spec.Name.Name != "." {
				alias = spec.Name.Name
			}
			pf.importAliases[alias] = impPath
		}
	}
	return pf
}

var majorVersionSegRe = regexp.MustCompile(`^v[0-9]+$`)

func defaultImportAlias(impPath string) string {
	cleaned := strings.TrimSuffix(impPath, "/")
	base := path.Base(cleaned)
	if majorVersionSegRe.MatchString(base) {
		parent := path.Dir(cleaned)
		if parent != "." && parent != "/" && parent != "" {
			base = path.Base(parent)
		}
	}
	base = strings.TrimSuffix(base, ".go")
	base = strings.TrimSuffix(base, "-go")
	return base
}

func inspectFileDirectives(data []byte) (isGenerated bool, constraints []string, excluded bool) {
	scanner := bufio.NewScanner(bytes.NewReader(data))
	var goBuildExpr constraint.Expr
	var plusBuildExprs []constraint.Expr
	seenPackage := false

	for scanner.Scan() {
		line := scanner.Text()
		trimmed := strings.TrimSpace(line)
		if generatedFileRe.MatchString(trimmed) {
			isGenerated = true
		}
		if !seenPackage {
			if strings.HasPrefix(trimmed, "package ") {
				seenPackage = true
				continue
			}
			if constraint.IsGoBuild(trimmed) {
				constraints = append(constraints, trimmed)
				if expr, err := constraint.Parse(trimmed); err == nil {
					goBuildExpr = expr
				}
			} else if constraint.IsPlusBuild(trimmed) {
				constraints = append(constraints, trimmed)
				if expr, err := constraint.Parse(trimmed); err == nil {
					plusBuildExprs = append(plusBuildExprs, expr)
				}
			}
		}
	}

	evalTag := func(tag string) bool {
		switch tag {
		case runtime.GOOS, runtime.GOARCH, "gc", "unix":
			if tag == "unix" {
				return runtime.GOOS != "windows"
			}
			return true
		case "cgo":
			return false // offline static scan never executes cgo
		}
		if strings.HasPrefix(tag, "go1.") {
			return true
		}
		return false
	}

	if goBuildExpr != nil {
		excluded = !goBuildExpr.Eval(evalTag)
	} else if len(plusBuildExprs) > 0 {
		for _, expr := range plusBuildExprs {
			if !expr.Eval(evalTag) {
				excluded = true
				break
			}
		}
	}
	return isGenerated, constraints, excluded
}

type missingModuleError struct {
	importPath string
}

func (e missingModuleError) Error() string {
	return "offline missing module/package: " + e.importPath
}

type cgoBlockedError struct{}

func (cgoBlockedError) Error() string {
	return "cgo import \"C\" is not evaluated during offline static scan"
}

type offlineImporter struct {
	fset          *token.FileSet
	localByImport map[string]*packageUnit
	stdCache      map[string]*types.Package
	gcImporter    types.Importer
	srcImporter   types.Importer
	currentUnit   *packageUnit
}

func (o *offlineImporter) Import(importPath string) (*types.Package, error) {
	if importPath == "C" {
		if o.currentUnit != nil {
			o.currentUnit.hasCgo = true
		}
		return nil, cgoBlockedError{}
	}
	if local, ok := o.localByImport[importPath]; ok {
		if local.checking {
			return nil, fmt.Errorf("import cycle involving %s", importPath)
		}
		o.checkUnit(local)
		if local.tpkg != nil {
			return local.tpkg, nil
		}
		return nil, fmt.Errorf("local package %s failed type-checking", importPath)
	}
	if isStdlibPath(importPath) {
		if pkg, ok := o.stdCache[importPath]; ok {
			return pkg, nil
		}
		if o.gcImporter != nil {
			if pkg, err := o.gcImporter.Import(importPath); err == nil && pkg != nil {
				o.stdCache[importPath] = pkg
				return pkg, nil
			}
		}
		if o.srcImporter != nil {
			if pkg, err := o.srcImporter.Import(importPath); err == nil && pkg != nil {
				o.stdCache[importPath] = pkg
				return pkg, nil
			}
		}
	}
	if o.currentUnit != nil {
		o.currentUnit.missingImports[importPath] = struct{}{}
	}
	return nil, missingModuleError{importPath: importPath}
}

func isStdlibPath(importPath string) bool {
	if importPath == "" || strings.HasPrefix(importPath, ".") {
		return false
	}
	if importPath == "unsafe" {
		return true
	}
	firstSeg, _, _ := strings.Cut(importPath, "/")
	if strings.Contains(firstSeg, ".") {
		return false
	}
	goroot := runtime.GOROOT()
	if goroot == "" {
		return false
	}
	info, err := os.Stat(filepath.Join(goroot, "src", filepath.FromSlash(importPath)))
	return err == nil && info.IsDir()
}

func (o *offlineImporter) checkUnit(u *packageUnit) {
	if u.checked || u.checking {
		return
	}
	u.checking = true
	defer func() {
		u.checking = false
		u.checked = true
	}()

	if len(u.activeFiles) == 0 {
		return
	}

	// Separate primary non-test files when checking a normal package so test-only imports
	// don't poison production package type-checking if only tests reference missing deps,
	// unless the package ONLY has test files.
	var astFiles []*ast.File
	var prodFiles []*ast.File
	for _, pf := range u.activeFiles {
		astFiles = append(astFiles, pf.file)
		if !pf.isTestFile {
			prodFiles = append(prodFiles, pf.file)
		}
	}
	checkFiles := astFiles
	if !u.isExternalTest && len(prodFiles) > 0 && len(prodFiles) < len(astFiles) {
		// Try checking all files first; if test files introduce missing imports, fall back to prodFiles.
		checkFiles = astFiles
	}

	prevUnit := o.currentUnit
	o.currentUnit = u
	defer func() { o.currentUnit = prevUnit }()

	tpkg, info, errs := o.runTypeCheck(u.importPath, checkFiles)
	if len(errs) > 0 && !u.isExternalTest && len(prodFiles) > 0 && len(prodFiles) < len(astFiles) {
		// Retry with prodFiles alone to preserve Tier1 semantic evidence for non-test files.
		u.missingImports = make(map[string]struct{})
		tpkgProd, infoProd, errsProd := o.runTypeCheck(u.importPath, prodFiles)
		if len(errsProd) == 0 && tpkgProd != nil {
			u.tpkg = tpkgProd
			u.info = infoProd
			u.typeErrors = errs // still record reduced reason because test files failed
			u.semanticClean = false
			return
		}
	}

	u.tpkg = tpkg
	u.info = info
	u.typeErrors = errs
	u.semanticClean = len(errs) == 0 && !u.hasParseError && !u.hasCgo && len(u.missingImports) == 0 && !u.hasExcluded && u.modPath != ""
}

func (o *offlineImporter) runTypeCheck(importPath string, files []*ast.File) (*types.Package, *types.Info, []string) {
	info := &types.Info{
		Types:      make(map[ast.Expr]types.TypeAndValue),
		Defs:       make(map[*ast.Ident]types.Object),
		Uses:       make(map[*ast.Ident]types.Object),
		Selections: make(map[*ast.SelectorExpr]*types.Selection),
	}
	var errs []string
	cfg := types.Config{
		Importer: o,
		Error: func(err error) {
			errs = append(errs, safety.SanitizeMessage(err.Error()))
		},
	}
	pkg, _ := cfg.Check(importPath, o.fset, files, info)
	return pkg, info, errs
}

func emitPackageFacts(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	allInterfaces []ifaceEntry,
	res *AnalysisResult,
) {
	pkgSymID := packageSymbolID(u.importPath, u.isExternalTest)
	pkgDisplay := u.importPath
	if u.isExternalTest {
		pkgDisplay = u.importPath + "_test"
	}
	projPtr := model.StrPtr(u.modFileRel)

	// Emit package identity fact anchored at first sorted file in unit.
	sort.Slice(u.files, func(i, j int) bool {
		return u.files[i].item.RelativePath < u.files[j].item.RelativePath
	})
	anchorFile := u.files[0].item.RelativePath
	pkgKind := "library"
	if u.isMain {
		pkgKind = "command"
	} else if u.isExternalTest {
		pkgKind = "external-test"
	}
	res.Facts = append(res.Facts, model.NewFact(
		manifest,
		model.FactPackageDeclared,
		model.RulePackageIdentity,
		model.Tier2Structural,
		model.NewEvidence(anchorFile, 1, 1, "GoPackageExtractor", model.ExtractorVersionMod),
		projPtr,
		model.StrPtr(u.modPath),
		model.StrPtr(pkgDisplay),
		model.StrPtr(pkgDisplay),
		safety.SanitizeProperties(map[string]string{
			"importPath":              u.importPath,
			"packageName":             u.pkgName,
			"packageKind":             pkgKind,
			"modulePath":              u.modPath,
			"isCommand":               strconv.FormatBool(u.isMain),
			"isExternalTest":          strconv.FormatBool(u.isExternalTest),
			"semanticChecked":         strconv.FormatBool(u.semanticClean),
			"fileCount":               strconv.Itoa(len(u.files)),
			"targetSymbolId":          pkgSymID,
			"targetSymbolLanguage":    "go",
			"targetSymbolKind":        "package",
			"targetSymbolDisplayName": pkgDisplay,
		}),
	))

	// Emit file-level directive gaps (generated, build constraints, parse errors, cgo, reflect).
	for _, pf := range u.files {
		if pf.isGenerated {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("GeneratedGoFile: %s", pf.item.RelativePath))
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactAnalysisGap,
				model.RuleAnalysisGap,
				model.Tier4Unknown,
				model.NewEvidence(pf.item.RelativePath, 1, 1, "GoDirectiveExtractor", model.ExtractorVersionSyntax),
				projPtr,
				model.StrPtr(pkgDisplay),
				model.StrPtr(pf.item.RelativePath),
				nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":    "generated-file",
					"importPath": u.importPath,
				}),
			))
		}
		if len(pf.buildConstraints) > 0 {
			reason := "constrained"
			if pf.buildExcluded {
				reason = "excluded-for-host-platform"
				res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("BuildConstraintExcluded: %s", pf.item.RelativePath))
			} else {
				res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("BuildConstraintActive: %s", pf.item.RelativePath))
			}
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactAnalysisGap,
				model.RuleAnalysisGap,
				model.Tier4Unknown,
				model.NewEvidence(pf.item.RelativePath, 1, 1, "GoDirectiveExtractor", model.ExtractorVersionSyntax),
				projPtr,
				model.StrPtr(pkgDisplay),
				model.StrPtr(pf.item.RelativePath),
				nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":         "build-constraint",
					"constraintState": reason,
					"buildExcluded":   strconv.FormatBool(pf.buildExcluded),
					"constraintCount": strconv.Itoa(len(pf.buildConstraints)),
					"constraintHash":  model.SHA256Hex(strings.Join(pf.buildConstraints, "\n"), 32),
					"importPath":      u.importPath,
				}),
			))
		}
		if pf.parseErr != nil {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("GoParseError: %s", pf.item.RelativePath))
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactAnalysisGap,
				model.RuleAnalysisGap,
				model.Tier4Unknown,
				model.NewEvidence(pf.item.RelativePath, 1, 1, "GoSyntaxExtractor", model.ExtractorVersionSyntax),
				projPtr,
				model.StrPtr(pkgDisplay),
				model.StrPtr(pf.item.RelativePath),
				nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":     "file-parse-error",
					"messageHash": model.SHA256Hex(pf.parseErr.Error(), 32),
					"importPath":  u.importPath,
				}),
			))
		}
		if pf.importsCgo {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("GoCgoBoundary: %s", pf.item.RelativePath))
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactAnalysisGap,
				model.RuleAnalysisGap,
				model.Tier4Unknown,
				model.NewEvidence(pf.item.RelativePath, 1, 1, "GoDirectiveExtractor", model.ExtractorVersionSyntax),
				projPtr,
				model.StrPtr(pkgDisplay),
				model.StrPtr("C"),
				nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":    "cgo-boundary",
					"importPath": u.importPath,
				}),
			))
		}
		if pf.importsReflect {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("GoReflectionBoundary: %s", pf.item.RelativePath))
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactAnalysisGap,
				model.RuleAnalysisGap,
				model.Tier4Unknown,
				model.NewEvidence(pf.item.RelativePath, 1, 1, "GoDirectiveExtractor", model.ExtractorVersionSyntax),
				projPtr,
				model.StrPtr(pkgDisplay),
				model.StrPtr("reflect"),
				nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":    "reflection-boundary",
					"importPath": u.importPath,
				}),
			))
		}
	}

	// Emit missing module / unresolved import & package gaps.
	missingList := make([]string, 0, len(u.missingImports))
	for m := range u.missingImports {
		missingList = append(missingList, m)
	}
	sort.Strings(missingList)
	for _, impPath := range missingList {
		res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("UnresolvedGoImport: %s (%s)", impPath, u.importPath))
		res.Facts = append(res.Facts, model.NewFact(
			manifest,
			model.FactAnalysisGap,
			model.RuleAnalysisGap,
			model.Tier4Unknown,
			model.NewEvidence(anchorFile, 1, 1, "GoSemanticExtractor", model.ExtractorVersionSemantic),
			projPtr,
			model.StrPtr(pkgDisplay),
			model.StrPtr(impPath),
			nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind":         "missing-module",
				"unresolvedImport": impPath,
				"importPath":      u.importPath,
			}),
		))
	}
	if !u.semanticClean && (len(u.typeErrors) > 0 || u.hasParseError || u.hasCgo) {
		res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("UnresolvedGoPackage: %s", u.importPath))
		res.Facts = append(res.Facts, model.NewFact(
			manifest,
			model.FactAnalysisGap,
			model.RuleAnalysisGap,
			model.Tier4Unknown,
			model.NewEvidence(anchorFile, 1, 1, "GoSemanticExtractor", model.ExtractorVersionSemantic),
			projPtr,
			model.StrPtr(pkgDisplay),
			model.StrPtr(pkgDisplay),
			nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind":        "unresolved-package",
				"importPath":     u.importPath,
				"typeErrorCount": strconv.Itoa(len(u.typeErrors)),
			}),
		))
	}

	// Emit symbols, relationships, calls, creations, argument flows, aliases, and enterprise boundaries.
	useSemantic := u.tpkg != nil && u.info != nil && u.semanticClean
	symbolRule := model.RuleSyntaxSymbol
	callRule := model.RuleSyntaxCall
	tier := model.Tier3SyntaxOrTextual
	extractorID := "GoSyntaxExtractor"
	extractorVer := model.ExtractorVersionSyntax
	if useSemantic {
		symbolRule = model.RuleSemanticSymbol
		callRule = model.RuleSemanticCall
		tier = model.Tier1Semantic
		extractorID = "GoSemanticExtractor"
		extractorVer = model.ExtractorVersionSemantic
	}

	for _, pf := range u.files {
		if pf.file == nil {
			continue
		}
		fileSemantic := useSemantic && !pf.buildExcluded
		fSymRule, fCallRule, fTier, fExtID, fExtVer := symbolRule, callRule, tier, extractorID, extractorVer
		if !fileSemantic {
			fSymRule = model.RuleSyntaxSymbol
			fCallRule = model.RuleSyntaxCall
			fTier = model.Tier3SyntaxOrTextual
			fExtID = "GoSyntaxExtractor"
			fExtVer = model.ExtractorVersionSyntax
		}

		// Imports
		for _, spec := range pf.file.Imports {
			if spec.Path == nil {
				continue
			}
			impPath, err := strconv.Unquote(spec.Path.Value)
			if err != nil {
				continue
			}
			start, end := nodeLines(fset, spec)
			impSymID := packageSymbolID(impPath, false)
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactImportDeclared,
				fSymRule,
				fTier,
				model.NewEvidence(pf.item.RelativePath, start, end, fExtID, fExtVer),
				projPtr,
				model.StrPtr(pkgDisplay),
				model.StrPtr(impPath),
				model.StrPtr(impPath),
				safety.SanitizeProperties(map[string]string{
					"importPath":              impPath,
					"sourcePackage":           u.importPath,
					"sourceSymbolId":          pkgSymID,
					"sourceSymbolLanguage":    "go",
					"sourceSymbolKind":        "package",
					"sourceSymbolDisplayName": pkgDisplay,
					"targetSymbolId":          impSymID,
					"targetSymbolLanguage":    "go",
					"targetSymbolKind":        "package",
					"targetSymbolDisplayName": impPath,
				}),
			))
		}

		// Declarations: types, fields, functions, methods
		for _, decl := range pf.file.Decls {
			switch d := decl.(type) {
			case *ast.GenDecl:
				if d.Tok == token.TYPE {
					for _, spec := range d.Specs {
						ts, ok := spec.(*ast.TypeSpec)
						if !ok || ts.Name == nil {
							continue
						}
						emitTypeDecl(manifest, fset, u, pf, ts, fSymRule, fTier, fExtID, fExtVer, pkgSymID, allInterfaces, fileSemantic, res)
					}
				}
			case *ast.FuncDecl:
				emitFuncDecl(manifest, fset, u, pf, d, fSymRule, fCallRule, fTier, fExtID, fExtVer, pkgSymID, fileSemantic, res)
			}
		}
	}
}

func emitTypeDecl(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	ts *ast.TypeSpec,
	ruleID, tier, extID, extVer, pkgSymID string,
	allInterfaces []ifaceEntry,
	fileSemantic bool,
	res *AnalysisResult,
) {
	typeName := ts.Name.Name
	typeDisplay := u.importPath + "." + typeName
	typeSymID := typeSymbolID(u.importPath, typeName)
	start, end := nodeLines(fset, ts)
	projPtr := model.StrPtr(u.modFileRel)

	typeKind := "defined"
	if ts.Assign.IsValid() {
		typeKind = "alias"
	} else {
		switch ts.Type.(type) {
		case *ast.StructType:
			typeKind = "struct"
		case *ast.InterfaceType:
			typeKind = "interface"
		}
	}

	res.Facts = append(res.Facts, model.NewFact(
		manifest,
		model.FactTypeDeclared,
		ruleID,
		tier,
		model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
		projPtr,
		model.StrPtr(u.importPath),
		model.StrPtr(typeDisplay),
		model.StrPtr(typeName),
		safety.SanitizeProperties(map[string]string{
			"typeName":                typeName,
			"typeKind":                typeKind,
			"namespace":               u.importPath,
			"importPath":              u.importPath,
			"exported":                strconv.FormatBool(ast.IsExported(typeName)),
			"targetSymbolId":          typeSymID,
			"targetSymbolLanguage":    "go",
			"targetSymbolKind":        typeKind,
			"targetSymbolDisplayName": typeDisplay,
			"targetContainingSymbolId": pkgSymID,
		}),
	))

	// Struct fields and embedded types
	if st, ok := ts.Type.(*ast.StructType); ok && st.Fields != nil {
		for _, field := range st.Fields.List {
			fStart, fEnd := nodeLines(fset, field)
			fTypeStr := exprTypeString(field.Type, u.info, fileSemantic)
			if len(field.Names) == 0 {
				// Embedded field
				embName := embeddedFieldName(field.Type)
				if embName == "" {
					continue
				}
				fieldDisplay := typeDisplay + "." + embName
				fieldSymID := fieldSymbolID(u.importPath, typeName, embName)
				res.Facts = append(res.Facts, model.NewFact(
					manifest,
					model.FactFieldDeclared,
					ruleID,
					tier,
					model.NewEvidence(pf.item.RelativePath, fStart, fEnd, extID, extVer),
					projPtr,
					model.StrPtr(typeDisplay),
					model.StrPtr(fieldDisplay),
					model.StrPtr(embName),
					safety.SanitizeProperties(map[string]string{
						"fieldName":                embName,
						"containingType":           typeDisplay,
						"fieldType":                fTypeStr,
						"embedded":                 "true",
						"targetSymbolId":           fieldSymID,
						"targetSymbolLanguage":     "go",
						"targetSymbolKind":         "field",
						"targetSymbolDisplayName":  fieldDisplay,
						"targetContainingSymbolId": typeSymID,
					}),
				))
				if fileSemantic && u.info != nil {
					if tv, ok := u.info.Types[field.Type]; ok && tv.Type != nil {
						if named := unwrapNamed(tv.Type); named != nil && named.Obj() != nil && named.Obj().Pkg() != nil {
							embSymID := typeSymbolID(named.Obj().Pkg().Path(), named.Obj().Name())
							embDisp := named.Obj().Pkg().Path() + "." + named.Obj().Name()
							res.Facts = append(res.Facts, model.NewFact(
								manifest,
								model.FactSymbolRelationship,
								model.RuleSemanticSymbol,
								model.Tier1Semantic,
								model.NewEvidence(pf.item.RelativePath, fStart, fEnd, extID, extVer),
								projPtr,
								model.StrPtr(typeDisplay),
								model.StrPtr(embDisp),
								nil,
								safety.SanitizeProperties(map[string]string{
									"relationshipKind":        "EmbedsType",
									"sourceSymbolId":          typeSymID,
									"sourceSymbolLanguage":    "go",
									"sourceSymbolKind":        "struct",
									"sourceSymbolDisplayName": typeDisplay,
									"targetSymbolId":          embSymID,
									"targetSymbolLanguage":    "go",
									"targetSymbolKind":        "type",
									"targetSymbolDisplayName": embDisp,
								}),
							))
						}
					}
				}
				continue
			}

			for _, nameIdent := range field.Names {
				fname := nameIdent.Name
				fieldDisplay := typeDisplay + "." + fname
				fieldSymID := fieldSymbolID(u.importPath, typeName, fname)
				props := map[string]string{
					"fieldName":                fname,
					"propertyName":             fname,
					"memberName":               fname,
					"containingType":           typeDisplay,
					"fieldType":                fTypeStr,
					"exported":                 strconv.FormatBool(ast.IsExported(fname)),
					"targetSymbolId":           fieldSymID,
					"targetSymbolLanguage":     "go",
					"targetSymbolKind":         "field",
					"targetSymbolDisplayName":  fieldDisplay,
					"targetContainingSymbolId": typeSymID,
				}
				if field.Tag != nil {
					if rawTag, err := strconv.Unquote(field.Tag.Value); err == nil {
						if jsonTag := extractStructTagKey(rawTag, "json"); jsonTag != "" && jsonTag != "-" {
							props["jsonFieldName"] = jsonTag
						}
					}
				}
				res.Facts = append(res.Facts, model.NewFact(
					manifest,
					model.FactFieldDeclared,
					ruleID,
					tier,
					model.NewEvidence(pf.item.RelativePath, fStart, fEnd, extID, extVer),
					projPtr,
					model.StrPtr(typeDisplay),
					model.StrPtr(fieldDisplay),
					model.StrPtr(fname),
					safety.SanitizeProperties(props),
				))
			}
		}
	}

	// Compiler-checked interface satisfaction (types.Implements) ONLY under Tier1Semantic!
	if fileSemantic && u.info != nil && typeKind != "interface" && !ts.Assign.IsValid() {
		if obj, ok := u.info.Defs[ts.Name]; ok && obj != nil && obj.Type() != nil {
			valType := obj.Type()
			ptrType := types.NewPointer(valType)
			for _, candidate := range allInterfaces {
				if candidate.symID == typeSymID {
					continue
				}
				valImpl := types.Implements(valType, candidate.iface)
				ptrImpl := types.Implements(ptrType, candidate.iface)
				if !valImpl && !ptrImpl {
					continue
				}
				recvForm := "pointer"
				if valImpl {
					recvForm = "value"
				}
				res.Facts = append(res.Facts, model.NewFact(
					manifest,
					model.FactSymbolRelationship,
					model.RuleSemanticSymbol,
					model.Tier1Semantic,
					model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
					projPtr,
					model.StrPtr(typeDisplay),
					model.StrPtr(candidate.display),
					nil,
					safety.SanitizeProperties(map[string]string{
						"relationshipKind":        "ImplementsInterface",
						"receiverForm":            recvForm,
						"sourceSymbolId":          typeSymID,
						"sourceSymbolLanguage":    "go",
						"sourceSymbolKind":        typeKind,
						"sourceSymbolDisplayName": typeDisplay,
						"targetSymbolId":          candidate.symID,
						"targetSymbolLanguage":    "go",
						"targetSymbolKind":        "interface",
						"targetSymbolDisplayName": candidate.display,
					}),
				))
			}
		}
	}
}

func emitFuncDecl(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	fn *ast.FuncDecl,
	symRule, callRule, tier, extID, extVer, pkgSymID string,
	fileSemantic bool,
	res *AnalysisResult,
) {
	if fn.Name == nil {
		return
	}
	start, end := nodeLines(fset, fn)
	projPtr := model.StrPtr(u.modFileRel)

	isMethod := fn.Recv != nil && len(fn.Recv.List) > 0
	var fnDisplay, fnSymID, containingType, containingSymID, recvDisplay, recvKind string
	factType := model.FactFunctionDeclared
	symKind := "function"

	if isMethod {
		factType = model.FactMethodDeclared
		symKind = "method"
		recvDisplay, recvKind = receiverDescriptor(fn.Recv.List[0].Type)
		baseRecvType := strings.TrimPrefix(recvDisplay, "*")
		containingType = u.importPath + "." + baseRecvType
		containingSymID = typeSymbolID(u.importPath, baseRecvType)
		fnDisplay = fmt.Sprintf("%s.(%s).%s", u.importPath, recvDisplay, fn.Name.Name)
		fnSymID = methodSymbolID(u.importPath, recvDisplay, fn.Name.Name)
	} else {
		containingType = u.importPath
		containingSymID = pkgSymID
		fnDisplay = fmt.Sprintf("%s.%s", u.importPath, fn.Name.Name)
		fnSymID = funcSymbolID(u.importPath, fn.Name.Name)
	}

	props := map[string]string{
		"methodName":               fn.Name.Name,
		"containingType":           containingType,
		"importPath":               u.importPath,
		"exported":                 strconv.FormatBool(ast.IsExported(fn.Name.Name)),
		"isMethod":                 strconv.FormatBool(isMethod),
		"targetSymbolId":           fnSymID,
		"targetSymbolLanguage":     "go",
		"targetSymbolKind":         symKind,
		"targetSymbolDisplayName":  fnDisplay,
		"targetContainingSymbolId": containingSymID,
	}
	if isMethod {
		props["receiverType"] = recvDisplay
		props["receiverForm"] = recvKind
	}

	res.Facts = append(res.Facts, model.NewFact(
		manifest,
		factType,
		symRule,
		tier,
		model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
		projPtr,
		model.StrPtr(containingType),
		model.StrPtr(fnDisplay),
		model.StrPtr(fn.Name.Name),
		safety.SanitizeProperties(props),
	))

	if fn.Body == nil {
		return
	}

	// Track declared parameters and bounded AST type provenance for locals/params/receiver
	// so syntax-fallback boundary extractors bind to receiver provenance instead of file-wide imports.
	paramNames := make(map[string]string) // paramName -> paramType
	varPkgTypes := make(map[string]string) // identName -> imported package path (or u.importPath for local types)
	if fn.Recv != nil {
		for _, field := range fn.Recv.List {
			pkgPath := astTypePackage(field.Type, pf.importAliases, u.importPath)
			for _, ident := range field.Names {
				if pkgPath != "" {
					varPkgTypes[ident.Name] = pkgPath
				}
			}
		}
	}
	if fn.Type != nil && fn.Type.Params != nil {
		for _, field := range fn.Type.Params.List {
			pt := exprTypeString(field.Type, u.info, fileSemantic)
			pkgPath := astTypePackage(field.Type, pf.importAliases, u.importPath)
			for _, ident := range field.Names {
				paramNames[ident.Name] = pt
				if pkgPath != "" {
					varPkgTypes[ident.Name] = pkgPath
				}
			}
		}
	}
	collectLocalVarPkgTypes(fn.Body, pf.importAliases, u.importPath, varPkgTypes)

	// Walk function body for calls, object creations, argument flows, local/field aliases, and enterprise boundaries.
	ast.Inspect(fn.Body, func(n ast.Node) bool {
		switch node := n.(type) {
		case *ast.CallExpr:
			emitCallAndBoundaryFacts(manifest, fset, u, pf, node, fnDisplay, fnSymID, paramNames, varPkgTypes, callRule, tier, extID, extVer, fileSemantic, res)
		case *ast.CompositeLit:
			emitCompositeCreation(manifest, fset, u, pf, node, fnDisplay, fnSymID, callRule, tier, extID, extVer, fileSemantic, res)
		case *ast.AssignStmt:
			emitAliasFacts(manifest, fset, u, pf, node, fnDisplay, fnSymID, paramNames, callRule, tier, extID, extVer, fileSemantic, res)
		}
		return true
	})
}

func astTypePackage(expr ast.Expr, importAliases map[string]string, localImportPath string) string {
	switch t := expr.(type) {
	case *ast.StarExpr:
		return astTypePackage(t.X, importAliases, localImportPath)
	case *ast.IndexExpr:
		return astTypePackage(t.X, importAliases, localImportPath)
	case *ast.IndexListExpr:
		return astTypePackage(t.X, importAliases, localImportPath)
	case *ast.SelectorExpr:
		if id, ok := t.X.(*ast.Ident); ok {
			if imp, found := importAliases[id.Name]; found {
				return imp
			}
		}
	case *ast.Ident:
		if !isGoPredeclaredType(t.Name) {
			return localImportPath
		}
	}
	return ""
}

func isGoPredeclaredType(name string) bool {
	switch name {
	case "any", "bool", "byte", "comparable", "complex64", "complex128", "error",
		"float32", "float64", "int", "int8", "int16", "int32", "int64",
		"rune", "string", "uint", "uint8", "uint16", "uint32", "uint64", "uintptr":
		return true
	}
	return false
}

func collectLocalVarPkgTypes(body *ast.BlockStmt, importAliases map[string]string, localImportPath string, out map[string]string) {
	if body == nil {
		return
	}
	ast.Inspect(body, func(n ast.Node) bool {
		switch stmt := n.(type) {
		case *ast.ValueSpec:
			if stmt.Type != nil {
				pkg := astTypePackage(stmt.Type, importAliases, localImportPath)
				if pkg != "" {
					for _, name := range stmt.Names {
						if name.Name != "_" {
							out[name.Name] = pkg
						}
					}
				}
			}
			for i, name := range stmt.Names {
				if name.Name == "_" || i >= len(stmt.Values) {
					continue
				}
				if pkg := rhsExprPackage(stmt.Values[i], importAliases, localImportPath); pkg != "" {
					out[name.Name] = pkg
				}
			}
		case *ast.AssignStmt:
			if len(stmt.Lhs) == len(stmt.Rhs) {
				for i := range stmt.Lhs {
					id, ok := stmt.Lhs[i].(*ast.Ident)
					if !ok || id.Name == "_" {
						continue
					}
					if pkg := rhsExprPackage(stmt.Rhs[i], importAliases, localImportPath); pkg != "" {
						out[id.Name] = pkg
					}
				}
			}
		}
		return true
	})
}

func rhsExprPackage(expr ast.Expr, importAliases map[string]string, localImportPath string) string {
	switch e := expr.(type) {
	case *ast.UnaryExpr:
		if e.Op == token.AND {
			return rhsExprPackage(e.X, importAliases, localImportPath)
		}
	case *ast.CompositeLit:
		return astTypePackage(e.Type, importAliases, localImportPath)
	case *ast.CallExpr:
		if sel, ok := e.Fun.(*ast.SelectorExpr); ok {
			if id, ok := sel.X.(*ast.Ident); ok {
				if imp, found := importAliases[id.Name]; found {
					return imp
				}
			}
		}
	}
	return ""
}

func emitCompositeCreation(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	lit *ast.CompositeLit,
	callerDisplay, callerSymID, callRule, tier, extID, extVer string,
	fileSemantic bool,
	res *AnalysisResult,
) {
	if lit.Type == nil {
		return
	}
	var createdDisplay, createdSymID string
	if fileSemantic && u.info != nil {
		if tv, ok := u.info.Types[lit.Type]; ok && tv.Type != nil {
			if named := unwrapNamed(tv.Type); named != nil && named.Obj() != nil {
				pkgPath := u.importPath
				if named.Obj().Pkg() != nil {
					pkgPath = named.Obj().Pkg().Path()
				}
				createdDisplay = pkgPath + "." + named.Obj().Name()
				createdSymID = typeSymbolID(pkgPath, named.Obj().Name())
			}
		}
		// Never fall through to syntax fallback in a cleanly type-checked file (e.g. slice/map/anonymous struct literals).
		if createdDisplay == "" {
			return
		}
	} else {
		// Syntax fallback: only emit for named struct/selector types (skip raw slice/map literals).
		switch t := lit.Type.(type) {
		case *ast.Ident:
			createdDisplay = u.importPath + "." + t.Name
			createdSymID = typeSymbolID(u.importPath, t.Name)
		case *ast.SelectorExpr:
			if id, ok := t.X.(*ast.Ident); ok {
				pkgPath := pf.importAliases[id.Name]
				if pkgPath == "" {
					pkgPath = id.Name
				}
				createdDisplay = pkgPath + "." + t.Sel.Name
				createdSymID = typeSymbolID(pkgPath, t.Sel.Name)
			}
		default:
			return
		}
	}
	start, end := nodeLines(fset, lit)
	res.Facts = append(res.Facts, model.NewFact(
		manifest,
		model.FactObjectCreated,
		callRule,
		tier,
		model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
		model.StrPtr(u.modFileRel),
		model.StrPtr(callerDisplay),
		model.StrPtr(createdDisplay),
		model.StrPtr(createdDisplay),
		safety.SanitizeProperties(map[string]string{
			"createdType":             createdDisplay,
			"creationKind":            "composite-literal",
			"sourceSymbolId":          callerSymID,
			"sourceSymbolLanguage":    "go",
			"sourceSymbolKind":        "function",
			"sourceSymbolDisplayName": callerDisplay,
			"targetSymbolId":          createdSymID,
			"targetSymbolLanguage":    "go",
			"targetSymbolKind":        "type",
			"targetSymbolDisplayName": createdDisplay,
		}),
	))
}

func emitAliasFacts(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	stmt *ast.AssignStmt,
	callerDisplay, callerSymID string,
	paramNames map[string]string,
	callRule, tier, extID, extVer string,
	fileSemantic bool,
	res *AnalysisResult,
) {
	if len(stmt.Lhs) != len(stmt.Rhs) {
		return
	}
	start, end := nodeLines(fset, stmt)
	for i := range stmt.Lhs {
		rhsIdent, ok := stmt.Rhs[i].(*ast.Ident)
		if !ok || rhsIdent.Name == "_" || rhsIdent.Name == "nil" {
			continue
		}
		originKind := "local"
		if _, isParam := paramNames[rhsIdent.Name]; isParam {
			originKind = "parameter"
		}
		originSym := callerDisplay + "(" + rhsIdent.Name + ")"
		originSymID := callerSymID + "::var:" + rhsIdent.Name
		originType := exprTypeString(rhsIdent, u.info, fileSemantic)

		switch lhs := stmt.Lhs[i].(type) {
		case *ast.Ident:
			if lhs.Name == "_" || lhs.Name == rhsIdent.Name {
				continue
			}
			aliasSym := callerDisplay + "(" + lhs.Name + ")"
			aliasSymID := callerSymID + "::var:" + lhs.Name
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactLocalAlias,
				callRule,
				tier,
				model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
				model.StrPtr(u.modFileRel),
				model.StrPtr(callerDisplay),
				model.StrPtr(aliasSym),
				nil,
				safety.SanitizeProperties(map[string]string{
					"aliasSymbolKind":         "local",
					"aliasType":               originType,
					"originSymbol":            originSym,
					"originSymbolKind":        originKind,
					"originType":              originType,
					"sourceSymbolId":          callerSymID,
					"sourceSymbolLanguage":    "go",
					"sourceSymbolKind":        "function",
					"sourceSymbolDisplayName": callerDisplay,
					"targetSymbolId":          aliasSymID,
					"targetSymbolLanguage":    "go",
					"targetSymbolKind":        "local",
					"targetSymbolDisplayName": aliasSym,
					"originSymbolId":          originSymID,
					"originSymbolLanguage":    "go",
					"originSymbolDisplayName": originSym,
				}),
			))
		case *ast.SelectorExpr:
			fieldSym := exprDisplay(lhs)
			fieldSymID := callerSymID + "::field:" + fieldSym
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactFieldAlias,
				callRule,
				tier,
				model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
				model.StrPtr(u.modFileRel),
				model.StrPtr(callerDisplay),
				model.StrPtr(fieldSym),
				nil,
				safety.SanitizeProperties(map[string]string{
					"fieldSymbol":             fieldSym,
					"fieldSymbolKind":         "field",
					"fieldType":               originType,
					"originSymbol":            originSym,
					"originSymbolKind":        originKind,
					"originType":              originType,
					"sourceSymbolId":          callerSymID,
					"sourceSymbolLanguage":    "go",
					"sourceSymbolKind":        "function",
					"sourceSymbolDisplayName": callerDisplay,
					"targetSymbolId":          fieldSymID,
					"targetSymbolLanguage":    "go",
					"targetSymbolKind":        "field",
					"targetSymbolDisplayName": fieldSym,
					"originSymbolId":          originSymID,
					"originSymbolLanguage":    "go",
					"originSymbolDisplayName": originSym,
				}),
			))
		}
	}
}

func packageSymbolID(importPath string, externalTest bool) string {
	if externalTest {
		return "go::" + importPath + "::test"
	}
	return "go::" + importPath
}

func typeSymbolID(importPath, name string) string {
	return "go::" + importPath + "#" + name
}

func fieldSymbolID(importPath, typeName, fieldName string) string {
	return "go::" + importPath + "#" + typeName + "." + fieldName
}

func funcSymbolID(importPath, name string) string {
	return "go::" + importPath + "#" + name
}

func methodSymbolID(importPath, recvDisplay, name string) string {
	return "go::" + importPath + "#(" + recvDisplay + ")." + name
}

func receiverDescriptor(expr ast.Expr) (display string, form string) {
	switch t := expr.(type) {
	case *ast.StarExpr:
		base, _ := receiverDescriptor(t.X)
		return "*" + base, "pointer"
	case *ast.Ident:
		return t.Name, "value"
	case *ast.IndexExpr:
		base, _ := receiverDescriptor(t.X)
		return base, "value"
	case *ast.IndexListExpr:
		base, _ := receiverDescriptor(t.X)
		return base, "value"
	default:
		return "unknown", "value"
	}
}

func embeddedFieldName(expr ast.Expr) string {
	switch t := expr.(type) {
	case *ast.StarExpr:
		return embeddedFieldName(t.X)
	case *ast.Ident:
		return t.Name
	case *ast.SelectorExpr:
		return t.Sel.Name
	case *ast.IndexExpr:
		return embeddedFieldName(t.X)
	case *ast.IndexListExpr:
		return embeddedFieldName(t.X)
	default:
		return ""
	}
}

func unwrapNamed(t types.Type) *types.Named {
	if ptr, ok := t.(*types.Pointer); ok {
		t = ptr.Elem()
	}
	if named, ok := t.(*types.Named); ok {
		return named
	}
	return nil
}

func exprTypeString(expr ast.Expr, info *types.Info, semantic bool) string {
	if semantic && info != nil {
		if tv, ok := info.Types[expr]; ok && tv.Type != nil {
			return tv.Type.String()
		}
	}
	return exprDisplay(expr)
}

func exprDisplay(expr ast.Expr) string {
	switch e := expr.(type) {
	case *ast.Ident:
		return e.Name
	case *ast.StarExpr:
		return "*" + exprDisplay(e.X)
	case *ast.SelectorExpr:
		return exprDisplay(e.X) + "." + e.Sel.Name
	case *ast.ArrayType:
		return "[]" + exprDisplay(e.Elt)
	case *ast.MapType:
		return "map[" + exprDisplay(e.Key) + "]" + exprDisplay(e.Value)
	case *ast.InterfaceType:
		return "interface{}"
	case *ast.Ellipsis:
		return "..." + exprDisplay(e.Elt)
	default:
		return "expr"
	}
}

func nodeLines(fset *token.FileSet, n ast.Node) (int, int) {
	if n == nil || !n.Pos().IsValid() {
		return 1, 1
	}
	start := fset.Position(n.Pos()).Line
	end := start
	if n.End().IsValid() {
		end = fset.Position(n.End()).Line
	}
	if start < 1 {
		start = 1
	}
	if end < start {
		end = start
	}
	return start, end
}

func extractStructTagKey(rawTag, key string) string {
	idx := strings.Index(rawTag, key+`:"`)
	if idx < 0 {
		return ""
	}
	rest := rawTag[idx+len(key)+2:]
	end := strings.IndexByte(rest, '"')
	if end < 0 {
		return ""
	}
	val := rest[:end]
	name, _, _ := strings.Cut(val, ",")
	return strings.TrimSpace(name)
}

// Keep unused error import lint-free if errors is referenced for checks.
var _ = errors.Is
