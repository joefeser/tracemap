package gomod

import (
	"fmt"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strconv"
	"strings"

	"golang.org/x/mod/modfile"

	"github.com/joefeser/tracemap/src/go/internal/model"
	"github.com/joefeser/tracemap/src/go/internal/safety"
)

type ModuleInfo struct {
	RootRelDir string // "" for repo root, else slash-separated relative dir
	ModFileRel string
	ModulePath string
	GoVersion  string
	Requires   []RequireInfo
	Replaces   []ReplaceInfo
}

type RequireInfo struct {
	Path     string
	Version  string
	Indirect bool
	Line     int
}

type ReplaceInfo struct {
	OldPath string
	NewPath string
	Line    int
}

type WorkspaceInfo struct {
	WorkFileRel string
	GoVersion   string
	UseDirs     []string
}

type Discovery struct {
	Modules    []ModuleInfo
	Workspaces []WorkspaceInfo
	Facts      []model.CodeFact
	KnownGaps  []string
}

// Discover parses all non-skipped go.mod and go.work files in inventory offline without network calls.
func Discover(manifest model.ScanManifest, items []model.FileInventoryItem) Discovery {
	var result Discovery
	for _, item := range items {
		if item.Skipped {
			continue
		}
		switch item.Kind {
		case "GoModule":
			mod, facts, gaps := parseGoMod(manifest, item)
			if mod != nil {
				result.Modules = append(result.Modules, *mod)
			}
			result.Facts = append(result.Facts, facts...)
			result.KnownGaps = append(result.KnownGaps, gaps...)
		case "GoWorkspace":
			work, facts, gaps := parseGoWork(manifest, item)
			if work != nil {
				result.Workspaces = append(result.Workspaces, *work)
			}
			result.Facts = append(result.Facts, facts...)
			result.KnownGaps = append(result.KnownGaps, gaps...)
		}
	}
	// Sort longest root first so nested sub-modules match before parent modules.
	sort.Slice(result.Modules, func(i, j int) bool {
		if len(result.Modules[i].RootRelDir) != len(result.Modules[j].RootRelDir) {
			return len(result.Modules[i].RootRelDir) > len(result.Modules[j].RootRelDir)
		}
		return result.Modules[i].RootRelDir < result.Modules[j].RootRelDir
	})
	return result
}

// ResolveImportPath returns the full module-qualified Go import path and owning module info
// for a repo-relative package directory ("" or "." for repo root).
func (d Discovery) ResolveImportPath(relDir string) (importPath string, mod *ModuleInfo) {
	normDir := strings.Trim(strings.TrimSpace(strings.ReplaceAll(relDir, "\\", "/")), "/")
	if normDir == "." {
		normDir = ""
	}
	for i := range d.Modules {
		m := &d.Modules[i]
		if m.RootRelDir == "" {
			if normDir == "" {
				return m.ModulePath, m
			}
			return path.Join(m.ModulePath, normDir), m
		}
		if normDir == m.RootRelDir {
			return m.ModulePath, m
		}
		if strings.HasPrefix(normDir, m.RootRelDir+"/") {
			sub := strings.TrimPrefix(normDir, m.RootRelDir+"/")
			return path.Join(m.ModulePath, sub), m
		}
	}
	if normDir == "" {
		return "moduleless", nil
	}
	return "moduleless/" + normDir, nil
}

func parseGoMod(manifest model.ScanManifest, item model.FileInventoryItem) (*ModuleInfo, []model.CodeFact, []string) {
	var facts []model.CodeFact
	var gaps []string
	data, err := os.ReadFile(item.AbsolutePath)
	if err != nil {
		gaps = append(gaps, fmt.Sprintf("GoModUnreadable: %s", item.RelativePath))
		facts = append(facts, model.NewFact(
			manifest,
			model.FactAnalysisGap,
			model.RuleModuleManifest,
			model.Tier4Unknown,
			model.NewEvidence(item.RelativePath, 1, 1, "GoModExtractor", model.ExtractorVersionMod),
			model.StrPtr(item.RelativePath),
			nil,
			model.StrPtr(item.RelativePath),
			nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind": "go-mod-unreadable",
				"path":    item.RelativePath,
			}),
		))
		return nil, facts, gaps
	}

	parsed, err := modfile.Parse(item.RelativePath, data, nil)
	if err != nil {
		parsed, err = modfile.ParseLax(item.RelativePath, data, nil)
	}
	if err != nil || parsed == nil || parsed.Module == nil || strings.TrimSpace(parsed.Module.Mod.Path) == "" {
		gaps = append(gaps, fmt.Sprintf("GoModParseError: %s", item.RelativePath))
		facts = append(facts, model.NewFact(
			manifest,
			model.FactAnalysisGap,
			model.RuleModuleManifest,
			model.Tier4Unknown,
			model.NewEvidence(item.RelativePath, 1, 1, "GoModExtractor", model.ExtractorVersionMod),
			model.StrPtr(item.RelativePath),
			nil,
			model.StrPtr(item.RelativePath),
			nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind": "go-mod-parse-error",
				"path":    item.RelativePath,
			}),
		))
		return nil, facts, gaps
	}

	rootDir := path.Dir(item.RelativePath)
	if rootDir == "." {
		rootDir = ""
	}
	goVer := ""
	if parsed.Go != nil {
		goVer = strings.TrimSpace(parsed.Go.Version)
	}
	modPath := strings.TrimSpace(parsed.Module.Mod.Path)
	modLine := 1
	if parsed.Module.Syntax != nil && parsed.Module.Syntax.Start.Line > 0 {
		modLine = parsed.Module.Syntax.Start.Line
	}

	modSymID := "go::module:" + modPath
	props := safety.SanitizeProperties(map[string]string{
		"modulePath":            modPath,
		"manifestKind":          "go.mod",
		"goVersion":             goVer,
		"targetSymbolId":        modSymID,
		"targetSymbolLanguage":  "go",
		"targetSymbolKind":      "module",
		"targetSymbolDisplayName": modPath,
	})
	facts = append(facts, model.NewFact(
		manifest,
		model.FactPackageDeclared,
		model.RuleModuleManifest,
		model.Tier2Structural,
		model.NewEvidence(item.RelativePath, modLine, modLine, "GoModExtractor", model.ExtractorVersionMod),
		model.StrPtr(item.RelativePath),
		nil,
		model.StrPtr(modPath),
		model.StrPtr(modPath),
		props,
	))

	info := &ModuleInfo{
		RootRelDir: rootDir,
		ModFileRel: item.RelativePath,
		ModulePath: modPath,
		GoVersion:  goVer,
	}

	for _, req := range parsed.Require {
		line := 1
		if req.Syntax != nil && req.Syntax.Start.Line > 0 {
			line = req.Syntax.Start.Line
		}
		info.Requires = append(info.Requires, RequireInfo{
			Path:     req.Mod.Path,
			Version:  req.Mod.Version,
			Indirect: req.Indirect,
			Line:     line,
		})
		depSymID := "go::module:" + req.Mod.Path
		reqProps := safety.SanitizeProperties(map[string]string{
			"packageName":             req.Mod.Path,
			"packageVersion":          req.Mod.Version,
			"indirect":                strconv.FormatBool(req.Indirect),
			"ecosystem":               "go",
			"manifestKind":            "go.mod",
			"sourceSymbolId":          modSymID,
			"sourceSymbolLanguage":    "go",
			"sourceSymbolKind":        "module",
			"sourceSymbolDisplayName": modPath,
			"targetSymbolId":          depSymID,
			"targetSymbolLanguage":    "go",
			"targetSymbolKind":        "module",
			"targetSymbolDisplayName": req.Mod.Path,
		})
		facts = append(facts, model.NewFact(
			manifest,
			model.FactPackageReferenceDeclared,
			model.RuleModuleManifest,
			model.Tier2Structural,
			model.NewEvidence(item.RelativePath, line, line, "GoModExtractor", model.ExtractorVersionMod),
			model.StrPtr(item.RelativePath),
			model.StrPtr(modPath),
			model.StrPtr(req.Mod.Path),
			model.StrPtr(req.Mod.Path),
			reqProps,
		))
	}

	for _, rep := range parsed.Replace {
		line := 1
		if rep.Syntax != nil && rep.Syntax.Start.Line > 0 {
			line = rep.Syntax.Start.Line
		}
		// Never persist local absolute filesystem paths from replace directives.
		newLabel := rep.New.Path
		if filepath.IsAbs(newLabel) || safety.UnsafeCategory(newLabel) != "" {
			newLabel = "local-replace:" + model.SHA256Hex(newLabel, 16)
		}
		info.Replaces = append(info.Replaces, ReplaceInfo{
			OldPath: rep.Old.Path,
			NewPath: newLabel,
			Line:    line,
		})
		facts = append(facts, model.NewFact(
			manifest,
			model.FactAnalysisGap,
			model.RuleModuleManifest,
			model.Tier4Unknown,
			model.NewEvidence(item.RelativePath, line, line, "GoModExtractor", model.ExtractorVersionMod),
			model.StrPtr(item.RelativePath),
			model.StrPtr(modPath),
			model.StrPtr(rep.Old.Path),
			nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind":     "go-mod-replace-directive",
				"oldModule":   rep.Old.Path,
				"replaceHash": model.SHA256Hex(rep.New.Path, 32),
			}),
		))
		gaps = append(gaps, fmt.Sprintf("GoModReplaceDirective: %s", rep.Old.Path))
	}

	return info, facts, gaps
}

func parseGoWork(manifest model.ScanManifest, item model.FileInventoryItem) (*WorkspaceInfo, []model.CodeFact, []string) {
	var facts []model.CodeFact
	var gaps []string
	data, err := os.ReadFile(item.AbsolutePath)
	if err != nil {
		gaps = append(gaps, fmt.Sprintf("GoWorkUnreadable: %s", item.RelativePath))
		return nil, facts, gaps
	}
	parsed, err := modfile.ParseWork(item.RelativePath, data, nil)
	if err != nil || parsed == nil {
		gaps = append(gaps, fmt.Sprintf("GoWorkParseError: %s", item.RelativePath))
		facts = append(facts, model.NewFact(
			manifest,
			model.FactAnalysisGap,
			model.RuleModuleManifest,
			model.Tier4Unknown,
			model.NewEvidence(item.RelativePath, 1, 1, "GoModExtractor", model.ExtractorVersionMod),
			model.StrPtr(item.RelativePath),
			nil,
			model.StrPtr(item.RelativePath),
			nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind": "go-work-parse-error",
				"path":    item.RelativePath,
			}),
		))
		return nil, facts, gaps
	}

	goVer := ""
	if parsed.Go != nil {
		goVer = strings.TrimSpace(parsed.Go.Version)
	}
	useDirs := make([]string, 0, len(parsed.Use))
	baseDir := path.Dir(item.RelativePath)
	for _, u := range parsed.Use {
		if filepath.IsAbs(u.Path) || safety.UnsafeCategory(u.Path) != "" {
			gaps = append(gaps, fmt.Sprintf("GoWorkAbsoluteUseOmitted: %s", item.RelativePath))
			continue
		}
		joined := path.Clean(path.Join(baseDir, strings.ReplaceAll(u.Path, "\\", "/")))
		if strings.HasPrefix(joined, "..") {
			gaps = append(gaps, fmt.Sprintf("GoWorkOutOfRepoUse: %s", item.RelativePath))
			continue
		}
		useDirs = append(useDirs, joined)
	}
	sort.Strings(useDirs)

	facts = append(facts, model.NewFact(
		manifest,
		model.FactPackageDeclared,
		model.RuleModuleManifest,
		model.Tier2Structural,
		model.NewEvidence(item.RelativePath, 1, 1, "GoModExtractor", model.ExtractorVersionMod),
		model.StrPtr(item.RelativePath),
		nil,
		model.StrPtr(item.RelativePath),
		model.StrPtr(item.RelativePath),
		safety.SanitizeProperties(map[string]string{
			"manifestKind": "go.work",
			"goVersion":    goVer,
			"useDirs":      strings.Join(useDirs, ";"),
			"useCount":     strconv.Itoa(len(useDirs)),
		}),
	))

	return &WorkspaceInfo{
		WorkFileRel: item.RelativePath,
		GoVersion:   goVer,
		UseDirs:     useDirs,
	}, facts, gaps
}
