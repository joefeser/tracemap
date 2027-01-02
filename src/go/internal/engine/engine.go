package engine

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"

	"github.com/joefeser/tracemap/src/go/internal/auxextract"
	"github.com/joefeser/tracemap/src/go/internal/gitmeta"
	"github.com/joefeser/tracemap/src/go/internal/goanalyzer"
	"github.com/joefeser/tracemap/src/go/internal/gomod"
	"github.com/joefeser/tracemap/src/go/internal/inventory"
	"github.com/joefeser/tracemap/src/go/internal/model"
	"github.com/joefeser/tracemap/src/go/internal/safety"
	"github.com/joefeser/tracemap/src/go/internal/storage"
)

// Hooks allows deterministic unit tests to inject mid-scan mutations or staged write failures.
type Hooks struct {
	BeforeSnapshotVerification func() error
	AfterManifestWrite         func() error
}

// Scan executes a complete deterministic offline Go scan and atomically writes all 5 required artifacts.
func Scan(opts model.ScanOptions, hooks *Hooks) (model.ScanManifest, []model.CodeFact, error) {
	if strings.TrimSpace(opts.RepoPath) == "" {
		return model.ScanManifest{}, nil, errors.New("--repo is required")
	}
	if strings.TrimSpace(opts.OutputPath) == "" {
		return model.ScanManifest{}, nil, errors.New("--out is required")
	}
	absRepo, err := filepath.Abs(opts.RepoPath)
	if err != nil {
		return model.ScanManifest{}, nil, fmt.Errorf("resolve --repo: %w", err)
	}
	if resolved, rerr := filepath.EvalSymlinks(absRepo); rerr == nil {
		absRepo = resolved
	}
	info, err := os.Stat(absRepo)
	if err != nil || !info.IsDir() {
		return model.ScanManifest{}, nil, fmt.Errorf("repository path does not exist or is not a directory: %s", opts.RepoPath)
	}
	absOut, err := filepath.Abs(opts.OutputPath)
	if err != nil {
		return model.ScanManifest{}, nil, fmt.Errorf("resolve --out: %w", err)
	}
	if resolvedOut, rerr := filepath.EvalSymlinks(absOut); rerr == nil {
		absOut = resolvedOut
	}
	if isSameOrParent(absOut, absRepo) {
		return model.ScanManifest{}, nil, errors.New("output path cannot be the repository path or one of its parents")
	}

	gitInfo, err := gitmeta.Read(absRepo)
	if err != nil {
		return model.ScanManifest{}, nil, err
	}

	items, err := inventory.Discover(absRepo, opts)
	if err != nil {
		return model.ScanManifest{}, nil, err
	}

	snapshotDigest := inventory.SourceSnapshotDigest(items)
	repoIdentity := gitInfo.RepoName
	if gitInfo.RemoteURL != nil && *gitInfo.RemoteURL != "" {
		repoIdentity = *gitInfo.RemoteURL
	}
	scanID := inventory.CreateScanID(repoIdentity, gitInfo.CommitSHA, snapshotDigest, opts, model.ScannerVersion)

	scanRootRel := "."
	if rel, rerr := filepath.Rel(gitInfo.GitRootPath, absRepo); rerr == nil && rel != "" && !strings.HasPrefix(rel, "..") {
		scanRootRel = filepath.ToSlash(rel)
	}
	scanRootHash := model.SHA256Hex(absRepo, 32)
	gitRootHash := model.SHA256Hex(gitInfo.GitRootPath, 32)

	var solutions, projects []string
	for _, it := range items {
		switch it.Kind {
		case "GoWorkspace":
			solutions = append(solutions, it.RelativePath)
		case "GoModule":
			projects = append(projects, it.RelativePath)
		}
	}
	sort.Strings(solutions)
	sort.Strings(projects)
	if solutions == nil {
		solutions = []string{}
	}
	if projects == nil {
		projects = []string{}
	}

	baseManifest := model.ScanManifest{
		ScanID:               scanID,
		RepoName:             gitInfo.RepoName,
		RemoteURL:            gitInfo.RemoteURL,
		Branch:               gitInfo.Branch,
		CommitSHA:            gitInfo.CommitSHA,
		ScannerVersion:       model.ScannerVersion,
		ScannedAt:            time.Now().UTC().Format(time.RFC3339),
		AnalysisLevel:        model.AnalysisLevelSemantic,
		BuildStatus:          model.BuildStatusSucceeded,
		Solutions:            solutions,
		Projects:             projects,
		TargetFrameworks:     []string{"go"},
		KnownGaps:            []string{},
		ScanRootRelativePath: &scanRootRel,
		ScanRootPathHash:     &scanRootHash,
		GitRootHash:          &gitRootHash,
		SourceSnapshotDigest: snapshotDigest,
		ExtractorVersions: map[string]string{
			"GoRepoExtractor":     model.ExtractorVersionRepo,
			"GoInventoryExtractor": model.ExtractorVersionInv,
			"GoModExtractor":      model.ExtractorVersionMod,
			"GoSemanticExtractor": model.ExtractorVersionSemantic,
			"GoSyntaxExtractor":   model.ExtractorVersionSyntax,
			"GoBoundaryExtractor": model.ExtractorVersionBoundary,
			"GoAuxExtractor":      model.ExtractorVersionAux,
		},
	}

	var allFacts []model.CodeFact
	var allGaps []string

	// File inventory facts & max-size skip gaps
	hasSkipped := false
	for _, it := range items {
		allFacts = append(allFacts, model.NewFact(
			baseManifest,
			model.FactFileInventoried,
			model.RuleFileInventory,
			model.Tier2Structural,
			model.NewEvidence(it.RelativePath, 1, 1, "GoInventoryExtractor", model.ExtractorVersionInv),
			nil, nil, model.StrPtr(it.RelativePath), model.StrPtr(it.RelativePath),
			safety.SanitizeProperties(map[string]string{
				"path":      it.RelativePath,
				"kind":      it.Kind,
				"sizeBytes": strconv.FormatInt(it.SizeBytes, 10),
				"skipped":   strconv.FormatBool(it.Skipped),
			}),
		))
		if it.Skipped {
			hasSkipped = true
			allGaps = append(allGaps, fmt.Sprintf("FileSkippedMaxSize: %s", it.RelativePath))
			allFacts = append(allFacts, model.NewFact(
				baseManifest,
				model.FactAnalysisGap,
				model.RuleFileInventory,
				model.Tier4Unknown,
				model.NewEvidence(it.RelativePath, 1, 1, "GoInventoryExtractor", model.ExtractorVersionInv),
				nil, nil, model.StrPtr(it.RelativePath), nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":   "file-skipped-max-size",
					"sizeBytes": strconv.FormatInt(it.SizeBytes, 10),
				}),
			))
		}
	}

	// Module & workspace metadata discovery
	var modDiscovery gomod.Discovery
	if !opts.NoMetadata {
		modDiscovery = gomod.Discover(baseManifest, items)
		allFacts = append(allFacts, modDiscovery.Facts...)
		allGaps = append(allGaps, modDiscovery.KnownGaps...)
	}

	// Go semantic + syntax fallback + enterprise boundary extraction
	goRes := goanalyzer.Analyze(baseManifest, items, modDiscovery)
	allFacts = append(allFacts, goRes.Facts...)
	allGaps = append(allGaps, goRes.KnownGaps...)

	// Checked-in .sql, .proto, and config files
	auxFacts, auxGaps := auxextract.ExtractAll(baseManifest, items)
	allFacts = append(allFacts, auxFacts...)
	allGaps = append(allGaps, auxGaps...)

	// Determine honest coverage / build status labels.
	analysisLevel := model.AnalysisLevelSyntax
	buildStatus := model.BuildStatusNotRun
	if goRes.HasGoFiles {
		switch {
		case goRes.SemanticPackages > 0 && goRes.FallbackPackages == 0 && !goRes.HasReductionTrigger && !hasSkipped && len(modDiscovery.KnownGaps) == 0:
			analysisLevel = model.AnalysisLevelSemantic
			buildStatus = model.BuildStatusSucceeded
		case goRes.SemanticPackages > 0:
			analysisLevel = model.AnalysisLevelSemanticReduced
			buildStatus = model.BuildStatusFailedOrPartial
		default:
			analysisLevel = model.AnalysisLevelSyntax
			buildStatus = model.BuildStatusFailedOrPartial
		}
	}

	uniqueGaps := dedupeSortStrings(allGaps)
	finalManifest := baseManifest
	finalManifest.AnalysisLevel = analysisLevel
	finalManifest.BuildStatus = buildStatus
	finalManifest.KnownGaps = uniqueGaps

	// Repository & BuildStatus facts using finalized coverage labels
	repoEv := model.NewEvidence(".", 1, 1, "GoRepoExtractor", model.ExtractorVersionRepo)
	allFacts = append(allFacts,
		model.NewFact(
			finalManifest,
			model.FactRepoScanned,
			model.RuleRepoManifest,
			model.Tier2Structural,
			repoEv,
			nil, nil, model.StrPtr(finalManifest.RepoName), nil,
			safety.SanitizeProperties(map[string]string{
				"repoName":  finalManifest.RepoName,
				"commitSha": finalManifest.CommitSHA,
			}),
		),
		model.NewFact(
			finalManifest,
			model.FactBuildStatus,
			model.RuleRepoManifest,
			model.Tier2Structural,
			repoEv,
			nil, nil, model.StrPtr(finalManifest.RepoName), nil,
			safety.SanitizeProperties(map[string]string{
				"analysisLevel":    finalManifest.AnalysisLevel,
				"buildStatus":      finalManifest.BuildStatus,
				"semanticPackages": strconv.Itoa(goRes.SemanticPackages),
				"fallbackPackages": strconv.Itoa(goRes.FallbackPackages),
			}),
		),
	)

	finalFacts := dedupeSortFacts(allFacts)

	// Post-extraction snapshot re-verification BEFORE publishing!
	if hooks != nil && hooks.BeforeSnapshotVerification != nil {
		if err := hooks.BeforeSnapshotVerification(); err != nil {
			return model.ScanManifest{}, nil, err
		}
	}
	verifiedItems, err := inventory.Discover(absRepo, opts)
	if err != nil {
		return model.ScanManifest{}, nil, fmt.Errorf("SourceSnapshotChangedDuringScan: %w", err)
	}
	if !inventory.Equal(items, verifiedItems) || inventory.SourceSnapshotDigest(verifiedItems) != snapshotDigest {
		return model.ScanManifest{}, nil, errors.New("SourceSnapshotChangedDuringScan")
	}

	var afterManifest func() error
	if hooks != nil {
		afterManifest = hooks.AfterManifestWrite
	}
	if err := storage.WriteOutputs(absOut, finalManifest, finalFacts, uniqueGaps, afterManifest); err != nil {
		return model.ScanManifest{}, nil, err
	}
	return finalManifest, finalFacts, nil
}

func isSameOrParent(candidate, target string) bool {
	rel, err := filepath.Rel(candidate, target)
	if err != nil {
		return false
	}
	return rel == "." || (!strings.HasPrefix(rel, ".."+string(filepath.Separator)) && rel != "..")
}

func dedupeSortStrings(in []string) []string {
	if len(in) == 0 {
		return []string{}
	}
	seen := make(map[string]struct{}, len(in))
	out := make([]string, 0, len(in))
	for _, s := range in {
		cleaned := safety.SanitizeMessage(strings.TrimSpace(s))
		if cleaned == "" {
			continue
		}
		if _, ok := seen[cleaned]; !ok {
			seen[cleaned] = struct{}{}
			out = append(out, cleaned)
		}
	}
	sort.Strings(out)
	return out
}

func dedupeSortFacts(in []model.CodeFact) []model.CodeFact {
	byID := make(map[string]model.CodeFact, len(in))
	for _, f := range in {
		if _, exists := byID[f.FactID]; !exists {
			byID[f.FactID] = f
		}
	}
	out := make([]model.CodeFact, 0, len(byID))
	for _, f := range byID {
		out = append(out, f)
	}
	sort.Slice(out, func(i, j int) bool {
		return out[i].FactID < out[j].FactID
	})
	return out
}
