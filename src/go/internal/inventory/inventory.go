package inventory

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path"
	"path/filepath"
	"runtime"
	"sort"
	"strconv"
	"strings"

	"golang.org/x/text/unicode/norm"

	"github.com/joefeser/tracemap/src/go/internal/model"
)

const DefaultMaxFileByteSize int64 = 1_048_576

var excludedDirNames = map[string]struct{}{
	".git":         {},
	"vendor":       {},
	"node_modules": {},
	"build":        {},
	"dist":         {},
	"bin":          {},
	".idea":        {},
	".vscode":      {},
	".tracemap":    {},
	"__pycache__":  {},
	".venv":        {},
	"obj":          {},
}

var configExts = map[string]struct{}{
	".json": {},
	".yaml": {},
	".yml":  {},
	".toml": {},
	".ini":  {},
	".cfg":  {},
}

// ParseByteSize parses human-friendly byte size strings like "1048576", "512kb", "2mb".
func ParseByteSize(raw string) (int64, error) {
	trimmed := strings.TrimSpace(strings.ToLower(raw))
	if trimmed == "" {
		return DefaultMaxFileByteSize, nil
	}
	multiplier := int64(1)
	switch {
	case strings.HasSuffix(trimmed, "mb"):
		multiplier = 1_000_000
		trimmed = strings.TrimSuffix(trimmed, "mb")
	case strings.HasSuffix(trimmed, "m"):
		multiplier = 1_000_000
		trimmed = strings.TrimSuffix(trimmed, "m")
	case strings.HasSuffix(trimmed, "kb"):
		multiplier = 1_000
		trimmed = strings.TrimSuffix(trimmed, "kb")
	case strings.HasSuffix(trimmed, "k"):
		multiplier = 1_000
		trimmed = strings.TrimSuffix(trimmed, "k")
	case strings.HasSuffix(trimmed, "b"):
		trimmed = strings.TrimSuffix(trimmed, "b")
	}
	val, err := strconv.ParseFloat(strings.TrimSpace(trimmed), 64)
	if err != nil || val <= 0 {
		return 0, fmt.Errorf("invalid max-file-byte-size %q", raw)
	}
	return int64(val * float64(multiplier)), nil
}

// Classify returns the TraceMap Go inventory file kind or "" when unsupported/excluded.
func Classify(fileName string) string {
	lower := strings.ToLower(fileName)
	ext := strings.ToLower(filepath.Ext(fileName))
	// Secret-safety boundary: never inventory, read, or hash .env files.
	if lower == ".env" || strings.HasPrefix(lower, ".env.") || ext == ".env" {
		return ""
	}
	switch fileName {
	case "go.mod":
		return "GoModule"
	case "go.work":
		return "GoWorkspace"
	case "go.sum", "go.work.sum":
		return "GoSum"
	}
	if ext == ".go" {
		if strings.HasSuffix(lower, "_test.go") {
			return "GoTestSource"
		}
		return "GoSource"
	}
	if ext == ".proto" {
		return "ProtoFile"
	}
	if ext == ".sql" {
		return "SqlFile"
	}
	if _, ok := configExts[ext]; ok {
		return "ConfigFile"
	}
	return ""
}

// Discover walks the selected scan scope, reads every non-skipped selected file's bytes
// to compute per-file content hashes, and fails closed if a selected file cannot be read.
func Discover(repoRoot string, opts model.ScanOptions) ([]model.FileInventoryItem, error) {
	absRepo, err := canonicalPath(repoRoot)
	if err != nil {
		return nil, fmt.Errorf("resolve repo root: %w", err)
	}
	absOut, err := canonicalPath(opts.OutputPath)
	if err != nil {
		return nil, fmt.Errorf("resolve output path: %w", err)
	}

	roots, err := scopeRoots(absRepo, opts.ProjectPaths)
	if err != nil {
		return nil, err
	}

	maxSize := opts.MaxFileByteSize
	if maxSize <= 0 {
		maxSize = DefaultMaxFileByteSize
	}

	byRel := make(map[string]model.FileInventoryItem)
	for _, root := range roots {
		info, err := os.Stat(root)
		if err != nil {
			if errors.Is(err, os.ErrNotExist) {
				continue
			}
			return nil, fmt.Errorf("SourceInventoryIncomplete: cannot stat %s: %w", root, err)
		}
		if !info.IsDir() {
			if err := visitFile(absRepo, absOut, root, info, opts, maxSize, byRel); err != nil {
				return nil, err
			}
			continue
		}
		err = filepath.WalkDir(root, func(p string, d fs.DirEntry, walkErr error) error {
			if walkErr != nil {
				return fmt.Errorf("SourceInventoryIncomplete: walk error: %w", walkErr)
			}
			if d.IsDir() {
				if p != root {
					name := d.Name()
					if _, skip := excludedDirNames[name]; skip {
						return filepath.SkipDir
					}
					if isSameOrSubpath(p, absOut) {
						return filepath.SkipDir
					}
				}
				return nil
			}
			if d.Type()&os.ModeSymlink != 0 {
				return nil
			}
			fi, statErr := d.Info()
			if statErr != nil {
				return fmt.Errorf("SourceInventoryIncomplete: stat file: %w", statErr)
			}
			if !fi.Mode().IsRegular() {
				return nil
			}
			return visitFile(absRepo, absOut, p, fi, opts, maxSize, byRel)
		})
		if err != nil {
			return nil, err
		}
	}

	items := make([]model.FileInventoryItem, 0, len(byRel))
	for _, item := range byRel {
		items = append(items, item)
	}
	sort.Slice(items, func(i, j int) bool {
		return items[i].RelativePath < items[j].RelativePath
	})
	return items, nil
}

func visitFile(
	absRepo, absOut, filePath string,
	fi fs.FileInfo,
	opts model.ScanOptions,
	maxSize int64,
	byRel map[string]model.FileInventoryItem,
) error {
	if isSameOrSubpath(filePath, absOut) {
		return nil
	}
	relNative, err := filepath.Rel(absRepo, filePath)
	if err != nil {
		return nil
	}
	rel := filepath.ToSlash(relNative)
	if rel == "." || strings.HasPrefix(rel, "../") || rel == ".." {
		return nil
	}
	if len(opts.IncludeGlobs) > 0 && !MatchesAny(rel, opts.IncludeGlobs) {
		return nil
	}
	if len(opts.ExcludeGlobs) > 0 && MatchesAny(rel, opts.ExcludeGlobs) {
		return nil
	}
	kind := Classify(filepath.Base(filePath))
	if kind == "" {
		return nil
	}
	if opts.NoMetadata && (kind == "GoModule" || kind == "GoWorkspace" || kind == "GoSum") {
		return nil
	}
	size := fi.Size()
	skipped := size > maxSize
	contentHash := ""
	if !skipped {
		data, readErr := os.ReadFile(filePath)
		if readErr != nil {
			return fmt.Errorf("SourceInventoryIncomplete: unreadable selected file %s: %w", rel, readErr)
		}
		size = int64(len(data))
		contentHash = model.SHA256Bytes(data)
	}
	byRel[rel] = model.FileInventoryItem{
		RelativePath: rel,
		AbsolutePath: filePath,
		Kind:         kind,
		SizeBytes:    size,
		Skipped:      skipped,
		ContentHash:  contentHash,
	}
	return nil
}

// SourceSnapshotDigest computes the domain-separated lowercase 64-hex SHA-256 digest over
// ordered repo-relative path, file kind, byte length, and actual analyzed bytes (or closed skip marker).
func SourceSnapshotDigest(items []model.FileInventoryItem) string {
	h := sha256.New()
	h.Write([]byte("tracemap.go.snapshot.v1\n"))
	for _, item := range items {
		state := "analyzed:" + item.ContentHash
		if item.Skipped {
			state = "skipped:max-file-byte-size"
		}
		fmt.Fprintf(h, "%d:%s|%s|%d|%s\n", len(item.RelativePath), item.RelativePath, item.Kind, item.SizeBytes, state)
	}
	return hex.EncodeToString(h.Sum(nil))
}

// CreateScanID derives a deterministic scan ID from repo identity, commit SHA, analyzed-byte
// snapshot digest, normalized scan options, and scanner version.
func CreateScanID(repoIdentity, commitSHA, snapshotDigest string, opts model.ScanOptions, scannerVersion string) string {
	projects := normalizedSlice(opts.ProjectPaths)
	includes := normalizedSlice(opts.IncludeGlobs)
	excludes := normalizedSlice(opts.ExcludeGlobs)
	maxSize := opts.MaxFileByteSize
	if maxSize <= 0 {
		maxSize = DefaultMaxFileByteSize
	}
	payload := strings.Join([]string{
		"tracemap.go.scan-id.v1",
		repoIdentity,
		commitSHA,
		snapshotDigest,
		scannerVersion,
		"projects=" + strings.Join(projects, ","),
		"include=" + strings.Join(includes, ","),
		"exclude=" + strings.Join(excludes, ","),
		fmt.Sprintf("maxBytes=%d", maxSize),
		fmt.Sprintf("noMetadata=%t", opts.NoMetadata),
	}, "\n")
	return "scan-go-" + model.SHA256Hex(payload, 24)
}

// MatchesAny checks whether relPath matches any glob pattern using host filesystem comparison semantics.
// Persisted paths remain untouched; NFC normalization applies on darwin.
func MatchesAny(relPath string, patterns []string) bool {
	compPath := comparablePath(relPath)
	for _, pat := range patterns {
		if matchGlob(compPath, comparablePath(pat)) {
			return true
		}
	}
	return false
}

func comparablePath(p string) string {
	p = strings.ReplaceAll(p, "\\", "/")
	p = strings.TrimPrefix(p, "./")
	if runtime.GOOS == "darwin" {
		p = norm.NFC.String(p)
		p = strings.ToLower(p)
	} else if runtime.GOOS == "windows" {
		p = strings.ToLower(p)
	}
	return p
}

// matchGlob supports `*` within one segment, `?` within one segment, `**` across segments,
// and `**/` spanning zero or more directories.
func matchGlob(target, pattern string) bool {
	if pattern == "" {
		return false
	}
	targetSegs := strings.Split(target, "/")
	patSegs := strings.Split(pattern, "/")
	return matchSegments(targetSegs, patSegs)
}

func matchSegments(target, pat []string) bool {
	for len(pat) > 0 {
		if pat[0] == "**" {
			// Skip consecutive **
			for len(pat) > 1 && pat[1] == "**" {
				pat = pat[1:]
			}
			if len(pat) == 1 {
				return true
			}
			// ** matches 0 or more target segments
			for i := 0; i <= len(target); i++ {
				if matchSegments(target[i:], pat[1:]) {
					return true
				}
			}
			return false
		}
		if len(target) == 0 {
			return false
		}
		matched, err := path.Match(pat[0], target[0])
		if err != nil || !matched {
			return false
		}
		target = target[1:]
		pat = pat[1:]
	}
	return len(target) == 0
}

func scopeRoots(absRepo string, projectPaths []string) ([]string, error) {
	if len(projectPaths) == 0 {
		return []string{absRepo}, nil
	}
	roots := make([]string, 0, len(projectPaths))
	for _, p := range projectPaths {
		trimmed := strings.TrimSpace(p)
		if trimmed == "" {
			continue
		}
		candidate := trimmed
		if !filepath.IsAbs(candidate) {
			candidate = filepath.Join(absRepo, candidate)
		}
		absCand, err := canonicalPath(candidate)
		if err != nil {
			continue
		}
		if isSameOrSubpath(absCand, absRepo) {
			roots = append(roots, absCand)
		}
	}
	if len(roots) == 0 {
		return []string{absRepo}, nil
	}
	sort.Strings(roots)
	return roots, nil
}

func canonicalPath(p string) (string, error) {
	abs, err := filepath.Abs(p)
	if err != nil {
		return "", err
	}
	resolved, err := filepath.EvalSymlinks(abs)
	if err == nil {
		return resolved, nil
	}
	return abs, nil
}

func isSameOrSubpath(target, base string) bool {
	rel, err := filepath.Rel(base, target)
	if err != nil {
		return false
	}
	return rel == "." || (!strings.HasPrefix(rel, ".."+string(filepath.Separator)) && rel != "..")
}

func normalizedSlice(in []string) []string {
	out := make([]string, 0, len(in))
	for _, v := range in {
		trimmed := strings.TrimSpace(strings.ReplaceAll(v, "\\", "/"))
		if trimmed != "" {
			out = append(out, trimmed)
		}
	}
	sort.Strings(out)
	return out
}

// Equal compares two sorted inventories for exact snapshot verification.
func Equal(a, b []model.FileInventoryItem) bool {
	if len(a) != len(b) {
		return false
	}
	for i := range a {
		if a[i] != b[i] {
			return false
		}
	}
	return true
}
