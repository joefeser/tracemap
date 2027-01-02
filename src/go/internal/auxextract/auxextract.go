package auxextract

import (
	"bufio"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"

	"github.com/joefeser/tracemap/src/go/internal/model"
	"github.com/joefeser/tracemap/src/go/internal/safety"
	"github.com/joefeser/tracemap/src/go/internal/sqlshape"
)

var (
	protoPackageRe = regexp.MustCompile(`^\s*package\s+([A-Za-z_][A-Za-z0-9_.]*)\s*;`)
	protoServiceRe = regexp.MustCompile(`^\s*service\s+([A-Za-z_][A-Za-z0-9_]*)\s*\{`)
	protoRpcRe     = regexp.MustCompile(`^\s*rpc\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(`)
	yamlKeyRe      = regexp.MustCompile(`^(\s*)([A-Za-z_][A-Za-z0-9_.-]*)\s*:(.*)$`)
	iniSectionRe   = regexp.MustCompile(`^\s*\[([^\]]+)\]\s*$`)
	kvKeyRe        = regexp.MustCompile(`^\s*([A-Za-z_][A-Za-z0-9_.-]*)\s*=`)
)

// ExtractAll processes checked-in .sql, .proto, and config files without exposing values/secrets.
func ExtractAll(manifest model.ScanManifest, items []model.FileInventoryItem) ([]model.CodeFact, []string) {
	var facts []model.CodeFact
	var gaps []string
	for _, item := range items {
		if item.Skipped {
			continue
		}
		switch item.Kind {
		case "SqlFile":
			f, g := extractSQLFile(manifest, item)
			facts = append(facts, f...)
			gaps = append(gaps, g...)
		case "ProtoFile":
			f, g := extractProtoFile(manifest, item)
			facts = append(facts, f...)
			gaps = append(gaps, g...)
		case "ConfigFile":
			f, g := extractConfigFile(manifest, item)
			facts = append(facts, f...)
			gaps = append(gaps, g...)
		}
	}
	return facts, gaps
}

func extractSQLFile(manifest model.ScanManifest, item model.FileInventoryItem) ([]model.CodeFact, []string) {
	data, err := os.ReadFile(item.AbsolutePath)
	if err != nil {
		return nil, []string{fmt.Sprintf("SqlFileUnreadable: %s", item.RelativePath)}
	}
	text := strings.TrimSpace(string(data))
	if text == "" {
		return []model.CodeFact{
			model.NewFact(
				manifest,
				model.FactAnalysisGap,
				model.RuleAnalysisGap,
				model.Tier4Unknown,
				model.NewEvidence(item.RelativePath, 1, 1, "GoSqlFileExtractor", model.ExtractorVersionAux),
				nil, nil, model.StrPtr(item.RelativePath), nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":         "sql-file-empty",
					"sqlSourceKind":   "sql-file",
					"frameworkFamily": "unknown",
					"engineEvidence":  "unknown",
				}),
			),
		}, []string{fmt.Sprintf("SqlFileEmpty: %s", item.RelativePath)}
	}

	lineCount := strings.Count(string(data), "\n") + 1
	ev := model.NewEvidence(item.RelativePath, 1, lineCount, "GoSqlFileExtractor", model.ExtractorVersionAux)
	sourceKind := "sql-file"
	lowerPath := strings.ToLower(item.RelativePath)
	if strings.Contains(lowerPath, "migration") {
		sourceKind = "migration-file"
	}

	textProps := map[string]string{
		"textHash":        sqlshape.TextHash(text),
		"textLength":      strconv.Itoa(len(text)),
		"sqlSourceKind":   sourceKind,
		"frameworkFamily": "unknown",
		"engineEvidence":  "unknown",
	}
	if op := sqlshape.OperationName(text); op != "" {
		textProps["operationName"] = op
	}
	facts := []model.CodeFact{
		model.NewFact(
			manifest,
			model.FactSqlTextUsed,
			model.RuleSqlDatabase,
			model.Tier2Structural,
			ev,
			nil,
			nil,
			model.StrPtr(item.RelativePath),
			model.StrPtr(item.RelativePath),
			safety.SanitizeProperties(textProps),
		),
	}

	if sqlshape.IsSQLLike(text) {
		shapeProps := sqlshape.Properties(text, sourceKind, "unknown", "unknown")
		facts = append(facts, model.NewFact(
			manifest,
			model.FactQueryPatternDetected,
			model.RuleSqlDatabase,
			model.Tier2Structural,
			ev,
			nil,
			nil,
			model.StrPtr(item.RelativePath),
			model.StrPtr(shapeProps["tableName"]),
			safety.SanitizeProperties(shapeProps),
		))
	}
	return facts, nil
}

func extractProtoFile(manifest model.ScanManifest, item model.FileInventoryItem) ([]model.CodeFact, []string) {
	f, err := os.Open(item.AbsolutePath)
	if err != nil {
		return nil, []string{fmt.Sprintf("ProtoFileUnreadable: %s", item.RelativePath)}
	}
	defer f.Close()

	var facts []model.CodeFact
	pkgName := ""
	currentService := ""
	braceDepth := 0
	serviceStartDepth := -1

	scanner := bufio.NewScanner(f)
	lineNo := 0
	for scanner.Scan() {
		lineNo++
		line := scanner.Text()
		trimmed := strings.TrimSpace(line)
		if strings.HasPrefix(trimmed, "//") {
			continue
		}
		if m := protoPackageRe.FindStringSubmatch(line); len(m) == 2 {
			pkgName = m[1]
		}
		if m := protoServiceRe.FindStringSubmatch(line); len(m) == 2 {
			currentService = m[1]
			serviceStartDepth = braceDepth
			fullName := currentService
			if pkgName != "" {
				fullName = pkgName + "." + currentService
			}
			symID := "proto::service:" + fullName
			facts = append(facts, model.NewFact(
				manifest,
				model.FactGrpcServiceRegistered,
				model.RuleGrpcSurface,
				model.Tier2Structural,
				model.NewEvidence(item.RelativePath, lineNo, lineNo, "GoProtoExtractor", model.ExtractorVersionAux),
				nil,
				nil,
				model.StrPtr(fullName),
				model.StrPtr(fullName),
				safety.SanitizeProperties(map[string]string{
					"serviceName":             fullName,
					"protoPackage":            pkgName,
					"surfaceOrigin":           "proto-declaration",
					"targetSymbolId":          symID,
					"targetSymbolLanguage":    "proto",
					"targetSymbolKind":        "service",
					"targetSymbolDisplayName": fullName,
				}),
			))
		} else if currentService != "" {
			if m := protoRpcRe.FindStringSubmatch(line); len(m) == 2 {
				fullService := currentService
				if pkgName != "" {
					fullService = pkgName + "." + currentService
				}
				rpcName := fullService + "/" + m[1]
				symID := "proto::rpc:" + rpcName
				facts = append(facts, model.NewFact(
					manifest,
					model.FactGrpcServiceRegistered,
					model.RuleGrpcSurface,
					model.Tier2Structural,
					model.NewEvidence(item.RelativePath, lineNo, lineNo, "GoProtoExtractor", model.ExtractorVersionAux),
					nil,
					model.StrPtr(fullService),
					model.StrPtr(rpcName),
					model.StrPtr(rpcName),
					safety.SanitizeProperties(map[string]string{
						"serviceName":             fullService,
						"rpcMethod":               m[1],
						"protoPackage":            pkgName,
						"surfaceOrigin":           "proto-rpc-declaration",
						"targetSymbolId":          symID,
						"targetSymbolLanguage":    "proto",
						"targetSymbolKind":        "rpc",
						"targetSymbolDisplayName": rpcName,
					}),
				))
			}
		}
		braceDepth += strings.Count(line, "{") - strings.Count(line, "}")
		if currentService != "" && braceDepth <= serviceStartDepth {
			currentService = ""
			serviceStartDepth = -1
		}
	}
	return facts, nil
}

func extractConfigFile(manifest model.ScanManifest, item model.FileInventoryItem) ([]model.CodeFact, []string) {
	data, err := os.ReadFile(item.AbsolutePath)
	if err != nil {
		return nil, []string{fmt.Sprintf("ConfigFileUnreadable: %s", item.RelativePath)}
	}
	ext := strings.ToLower(filepath.Ext(item.RelativePath))
	type keyOcc struct {
		keyPath string
		line    int
	}
	var keys []keyOcc
	switch ext {
	case ".json":
		var parsed any
		if err := json.Unmarshal(data, &parsed); err != nil {
			return []model.CodeFact{
				model.NewFact(
					manifest,
					model.FactAnalysisGap,
					model.RuleAnalysisGap,
					model.Tier4Unknown,
					model.NewEvidence(item.RelativePath, 1, 1, "GoConfigExtractor", model.ExtractorVersionAux),
					nil, nil, model.StrPtr(item.RelativePath), nil,
					safety.SanitizeProperties(map[string]string{
						"gapKind": "config-parse-error",
						"format":  "json",
					}),
				),
			}, []string{fmt.Sprintf("ConfigParseError: %s", item.RelativePath)}
		}
		var flat []string
		collectJSONKeys(parsed, "", &flat)
		sort.Strings(flat)
		for _, k := range flat {
			keys = append(keys, keyOcc{keyPath: k, line: 1})
		}
	case ".yaml", ".yml":
		type stackEntry struct {
			indent int
			key    string
		}
		var stack []stackEntry
		lines := strings.Split(string(data), "\n")
		for idx, raw := range lines {
			trimmed := strings.TrimSpace(raw)
			if trimmed == "" || strings.HasPrefix(trimmed, "#") || trimmed == "---" || strings.HasPrefix(trimmed, "- ") {
				continue
			}
			m := yamlKeyRe.FindStringSubmatch(raw)
			if len(m) < 4 {
				continue
			}
			indent := len(m[1])
			key := m[2]
			for len(stack) > 0 && stack[len(stack)-1].indent >= indent {
				stack = stack[:len(stack)-1]
			}
			stack = append(stack, stackEntry{indent: indent, key: key})
			parts := make([]string, len(stack))
			for i, s := range stack {
				parts[i] = s.key
			}
			keys = append(keys, keyOcc{keyPath: strings.Join(parts, "."), line: idx + 1})
		}
	case ".toml", ".ini", ".cfg":
		section := ""
		lines := strings.Split(string(data), "\n")
		for idx, raw := range lines {
			trimmed := strings.TrimSpace(raw)
			if trimmed == "" || strings.HasPrefix(trimmed, "#") || strings.HasPrefix(trimmed, ";") {
				continue
			}
			if m := iniSectionRe.FindStringSubmatch(raw); len(m) == 2 {
				section = strings.TrimSpace(strings.Trim(m[1], "[]"))
				continue
			}
			if m := kvKeyRe.FindStringSubmatch(raw); len(m) == 2 {
				k := m[1]
				if section != "" {
					k = section + "." + k
				}
				keys = append(keys, keyOcc{keyPath: k, line: idx + 1})
			}
		}
	}

	seen := make(map[string]struct{}, len(keys))
	facts := make([]model.CodeFact, 0, len(keys))
	for _, occ := range keys {
		if occ.keyPath == "" {
			continue
		}
		if safety.UnsafeCategory(occ.keyPath) != "" {
			continue
		}
		if _, dup := seen[occ.keyPath]; dup {
			continue
		}
		seen[occ.keyPath] = struct{}{}
		// Emit ONLY key path metadata — NEVER config values!
		facts = append(facts, model.NewFact(
			manifest,
			model.FactConfigKeyDeclared,
			model.RuleConfigSurface,
			model.Tier2Structural,
			model.NewEvidence(item.RelativePath, occ.line, occ.line, "GoConfigExtractor", model.ExtractorVersionAux),
			nil,
			nil,
			model.StrPtr(occ.keyPath),
			model.StrPtr(occ.keyPath),
			safety.SanitizeProperties(map[string]string{
				"keyPath":      occ.keyPath,
				"name":         lastSegment(occ.keyPath),
				"configOrigin": "config-file",
				"format":       strings.TrimPrefix(ext, "."),
			}),
		))
	}
	return facts, nil
}

func collectJSONKeys(node any, prefix string, out *[]string) {
	m, ok := node.(map[string]any)
	if !ok {
		return
	}
	names := make([]string, 0, len(m))
	for k := range m {
		names = append(names, k)
	}
	sort.Strings(names)
	for _, k := range names {
		full := k
		if prefix != "" {
			full = prefix + "." + k
		}
		*out = append(*out, full)
		if nested, isMap := m[k].(map[string]any); isMap {
			collectJSONKeys(nested, full, out)
		}
	}
}

func lastSegment(keyPath string) string {
	if idx := strings.LastIndex(keyPath, "."); idx >= 0 {
		return keyPath[idx+1:]
	}
	return keyPath
}
