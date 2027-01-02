package engine_test

import (
	"bytes"
	"database/sql"
	"encoding/json"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	_ "modernc.org/sqlite"

	"github.com/joefeser/tracemap/src/go/internal/engine"
	"github.com/joefeser/tracemap/src/go/internal/inventory"
	"github.com/joefeser/tracemap/src/go/internal/model"
)

func initGitRepo(t *testing.T, files map[string]string) string {
	t.Helper()
	dir := t.TempDir()
	for rel, content := range files {
		full := filepath.Join(dir, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			t.Fatalf("mkdir %s: %v", full, err)
		}
		if err := os.WriteFile(full, []byte(content), 0o644); err != nil {
			t.Fatalf("write %s: %v", full, err)
		}
	}
	runGit(t, dir, "-c", "init.defaultObjectFormat=sha1", "init", "--object-format=sha1")
	runGit(t, dir, "config", "user.email", "fixture@example.invalid")
	runGit(t, dir, "config", "user.name", "TraceMap Fixture")
	runGit(t, dir, "add", ".")
	cmd := exec.Command("git", "-C", dir, "commit", "-m", "baseline")
	cmd.Env = append(os.Environ(),
		"GIT_AUTHOR_DATE=2026-01-01T00:00:00Z",
		"GIT_COMMITTER_DATE=2026-01-01T00:00:00Z",
	)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("git commit failed: %v\n%s", err, string(out))
	}
	return dir
}

func runGit(t *testing.T, dir string, args ...string) string {
	t.Helper()
	cmd := exec.Command("git", append([]string{"-C", dir}, args...)...)
	out, err := cmd.CombinedOutput()
	if err != nil {
		t.Fatalf("git %v failed: %v\n%s", args, err, string(out))
	}
	return strings.TrimSpace(string(out))
}

func TestScanCleanSemanticModule(t *testing.T) {
	repo := initGitRepo(t, map[string]string{
		"go.mod": "module example.com/cleanapp\n\ngo 1.26.0\n",
		"internal/alpha/service.go": `package alpha

type Runner interface {
	Run(id string) string
}

type Base struct {
	Tag string
}

type Worker struct {
	Base
	Name string
}

func NewWorker(name string) *Worker {
	w := &Worker{Name: name}
	w.Name = name
	return w
}

func (w *Worker) Run(id string) string {
	copied := id
	return helper(copied)
}

func helper(v string) string {
	return v
}
`,
		"internal/beta/service.go": `package beta

type Worker struct{}

func (w *Worker) Run(id string) string { return id }
func (w Worker) ValueRun(id string) string { return id }
`,
		"cmd/app/main.go": `package main

import (
	"example.com/cleanapp/internal/alpha"
	"example.com/cleanapp/internal/beta"
)

func main() {
	w := alpha.NewWorker("a")
	_ = w.Run("1")
	b := &beta.Worker{}
	_ = b.Run("2")
	_ = beta.Worker{}.ValueRun("3")
}
`,
	})
	outDir := filepath.Join(t.TempDir(), "out")
	manifest, facts, err := engine.Scan(model.ScanOptions{
		RepoPath:        repo,
		OutputPath:      outDir,
		MaxFileByteSize: inventory.DefaultMaxFileByteSize,
	}, nil)
	if err != nil {
		t.Fatalf("clean scan failed: %v", err)
	}
	if manifest.AnalysisLevel != model.AnalysisLevelSemantic || manifest.BuildStatus != model.BuildStatusSucceeded {
		t.Fatalf("expected full semantic success, got level=%s buildStatus=%s gaps=%v", manifest.AnalysisLevel, manifest.BuildStatus, manifest.KnownGaps)
	}

	// Verify distinct full package + receiver method identities without short-name collapse.
	seenMethods := map[string]bool{}
	seenImplements := false
	seenEmbeds := false
	seenLocalAlias := false
	seenFieldAlias := false
	for _, f := range facts {
		if f.FactType == model.FactMethodDeclared && f.TargetSymbol != nil {
			seenMethods[*f.TargetSymbol] = true
			if f.EvidenceTier != model.Tier1Semantic {
				t.Fatalf("expected Tier1Semantic for %s, got %s", *f.TargetSymbol, f.EvidenceTier)
			}
		}
		if f.FactType == model.FactSymbolRelationship && f.Properties["relationshipKind"] == "ImplementsInterface" {
			if f.SourceSymbol != nil && *f.SourceSymbol == "example.com/cleanapp/internal/alpha.Worker" &&
				f.TargetSymbol != nil && *f.TargetSymbol == "example.com/cleanapp/internal/alpha.Runner" {
				seenImplements = true
			}
		}
		if f.FactType == model.FactSymbolRelationship && f.Properties["relationshipKind"] == "EmbedsType" {
			seenEmbeds = true
		}
		if f.FactType == model.FactLocalAlias {
			seenLocalAlias = true
		}
		if f.FactType == model.FactFieldAlias {
			seenFieldAlias = true
		}
	}
	for _, want := range []string{
		"example.com/cleanapp/internal/alpha.(*Worker).Run",
		"example.com/cleanapp/internal/beta.(*Worker).Run",
		"example.com/cleanapp/internal/beta.(Worker).ValueRun",
	} {
		if !seenMethods[want] {
			t.Fatalf("missing expected qualified method %q; seen=%v", want, seenMethods)
		}
	}
	if !seenImplements || !seenEmbeds || !seenLocalAlias || !seenFieldAlias {
		t.Fatalf("expected implements=%v embeds=%v localAlias=%v fieldAlias=%v", seenImplements, seenEmbeds, seenLocalAlias, seenFieldAlias)
	}

	// Verify SQLite derived tables populated cleanly.
	db, err := sql.Open("sqlite", filepath.Join(outDir, "index.sqlite"))
	if err != nil {
		t.Fatalf("open sqlite: %v", err)
	}
	defer db.Close()
	for _, table := range []string{"scan_manifest", "facts", "symbols", "symbol_occurrences", "fact_symbols", "symbol_relationships", "call_edges", "object_creations", "argument_flows", "local_aliases", "field_aliases"} {
		var count int
		if err := db.QueryRow("select count(*) from " + table).Scan(&count); err != nil {
			t.Fatalf("query %s: %v", table, err)
		}
		if count == 0 {
			t.Fatalf("expected non-zero rows in SQLite table %s", table)
		}
	}
}

func TestScanRepeatDeterminismAndDirtyMutation(t *testing.T) {
	repo := initGitRepo(t, map[string]string{
		"go.mod":  "module example.com/det\n\ngo 1.26.0\n",
		"main.go": "package main\n\nconst v = 1\n\nfunc main() { _ = v }\n",
	})
	root := t.TempDir()
	out1 := filepath.Join(root, "run1")
	out2 := filepath.Join(root, "run2")
	outOptA := filepath.Join(root, "optA")
	outOptB := filepath.Join(root, "optB")
	outDirty := filepath.Join(root, "dirty")

	m1, _, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: out1, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("run1: %v", err)
	}
	m2, _, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: out2, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("run2: %v", err)
	}
	if m1.ScanID != m2.ScanID || m1.SourceSnapshotDigest != m2.SourceSnapshotDigest {
		t.Fatalf("repeat scans diverged: %+v vs %+v", m1, m2)
	}
	for _, rel := range []string{"facts.ndjson", "report.md", "logs/analyzer.log"} {
		b1, _ := os.ReadFile(filepath.Join(out1, rel))
		b2, _ := os.ReadFile(filepath.Join(out2, rel))
		if !bytes.Equal(b1, b2) {
			t.Fatalf("non-deterministic artifact %s", rel)
		}
	}

	// Distinct exclude options must change scanId while preserving sourceSnapshotDigest.
	mA, _, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outOptA, ExcludeGlobs: []string{"__a__"}, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("optA: %v", err)
	}
	mB, _, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outOptB, ExcludeGlobs: []string{"__b__"}, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("optB: %v", err)
	}
	if mA.SourceSnapshotDigest != m1.SourceSnapshotDigest || mB.SourceSnapshotDigest != m1.SourceSnapshotDigest {
		t.Fatalf("unmatched exclude changed sourceSnapshotDigest")
	}
	if mA.ScanID == mB.ScanID {
		t.Fatalf("distinct options shared scanId %s", mA.ScanID)
	}

	// Same-size dirty mutation must change sourceSnapshotDigest and scanId at the same commitSha.
	if err := os.WriteFile(filepath.Join(repo, "main.go"), []byte("package main\n\nconst v = 2\n\nfunc main() { _ = v }\n"), 0o644); err != nil {
		t.Fatalf("mutate main.go: %v", err)
	}
	mDirty, _, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDirty, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("dirty: %v", err)
	}
	if mDirty.CommitSHA != m1.CommitSHA {
		t.Fatalf("expected same commit SHA")
	}
	if mDirty.SourceSnapshotDigest == m1.SourceSnapshotDigest || mDirty.ScanID == m1.ScanID {
		t.Fatalf("same-size dirty mutation did not change digest/scanId")
	}
}

func TestScanMidScanMutationAndStagedWriteFailurePreservePriorOutput(t *testing.T) {
	repo := initGitRepo(t, map[string]string{
		"go.mod":  "module example.com/tx\n\ngo 1.26.0\n",
		"main.go": "package main\n\nfunc main() {}\n",
	})
	outDir := filepath.Join(t.TempDir(), "out")
	if _, _, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil); err != nil {
		t.Fatalf("initial scan: %v", err)
	}
	beforeManifest, _ := os.ReadFile(filepath.Join(outDir, "scan-manifest.json"))

	// Mid-scan mutation must fail with SourceSnapshotChangedDuringScan and leave prior output intact.
	_, _, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, &engine.Hooks{
		BeforeSnapshotVerification: func() error {
			return os.WriteFile(filepath.Join(repo, "main.go"), []byte("package main\n\nfunc main() { _ = 1 }\n"), 0o644)
		},
	})
	if err == nil || !strings.Contains(err.Error(), "SourceSnapshotChangedDuringScan") {
		t.Fatalf("expected SourceSnapshotChangedDuringScan, got %v", err)
	}
	afterMutation, _ := os.ReadFile(filepath.Join(outDir, "scan-manifest.json"))
	if !bytes.Equal(beforeManifest, afterMutation) {
		t.Fatalf("prior output was modified after mid-scan mutation failure")
	}

	// Restore main.go and test staged write failure preserving prior output.
	_ = os.WriteFile(filepath.Join(repo, "main.go"), []byte("package main\n\nfunc main() {}\n"), 0o644)
	_, _, err = engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, &engine.Hooks{
		AfterManifestWrite: func() error {
			return errors.New("injected staged artifact failure")
		},
	})
	if err == nil {
		t.Fatalf("expected injected staged write failure")
	}
	afterWriteFail, _ := os.ReadFile(filepath.Join(outDir, "scan-manifest.json"))
	if !bytes.Equal(beforeManifest, afterWriteFail) {
		t.Fatalf("prior output was modified after staged write failure")
	}
}

func TestScanMissingGitAuthorityFailsClosed(t *testing.T) {
	nonGit := t.TempDir()
	_ = os.WriteFile(filepath.Join(nonGit, "main.go"), []byte("package main\nfunc main() {}\n"), 0o644)
	outDir := filepath.Join(t.TempDir(), "out")
	if _, _, err := engine.Scan(model.ScanOptions{RepoPath: nonGit, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil); err == nil {
		t.Fatalf("expected error without git authority")
	}
	if _, err := os.Stat(outDir); !os.IsNotExist(err) {
		t.Fatalf("expected no output directory created on git failure")
	}
}

func TestScanAdversarialReducedAndGaps(t *testing.T) {
	localReplace := "/" + "opt/private/local/ext"
	repo := initGitRepo(t, map[string]string{
		"go.work": "go 1.26.0\n\nuse (\n\t./svc\n)\n",
		"svc/go.mod": "module example.com/adv\n\ngo 1.26.0\n\nrequire github.com/missing/ext v1.2.3\n\nreplace github.com/missing/ext => " + localReplace + "\n",
		"svc/broken/bad.go": "package broken\n\nfunc Broken( {\n",
		"svc/cgo/native.go": "package native\n\nimport \"C\"\n\nfunc Native() {}\n",
		"svc/ext/client.go": `package ext

import (
	"github.com/missing/ext"
	"github.com/nats-io/nats.go"
	"google.golang.org/grpc"
)

func Publish(nc *nats.Conn, dynamicTopic string) {
	_ = ext.Call()
	_ = nc.Publish("orders.created", []byte("ok"))
	_ = nc.Publish(dynamicTopic, []byte("dyn"))
	_, _ = grpc.NewClient("orders.internal:9090")
}
`,
		"svc/tags/legacy.go": "// +build ignore\n\npackage tags\n\nfunc Ignored() {}\n",
	})
	outDir := filepath.Join(t.TempDir(), "out")
	manifest, facts, err := engine.Scan(model.ScanOptions{
		RepoPath:        repo,
		OutputPath:      outDir,
		MaxFileByteSize: inventory.DefaultMaxFileByteSize,
	}, nil)
	if err != nil {
		t.Fatalf("adversarial scan failed: %v", err)
	}
	if manifest.BuildStatus != model.BuildStatusFailedOrPartial {
		t.Fatalf("expected FailedOrPartial, got %s", manifest.BuildStatus)
	}

	gapKinds := map[string]bool{}
	seenMsgPub := false
	seenGrpcClient := false
	seenPkgRef := false
	for _, f := range facts {
		if f.FactType == model.FactAnalysisGap {
			gapKinds[f.Properties["gapKind"]] = true
		}
		if f.FactType == model.FactMessagePublisherSurface && f.Properties["normalizedDestinationKey"] == "orders.created" {
			seenMsgPub = true
		}
		if f.FactType == model.FactGrpcClientDetected && f.Properties["targetIdentityStatus"] == "hashed" {
			seenGrpcClient = true
		}
		if f.FactType == model.FactPackageReferenceDeclared && f.TargetSymbol != nil && *f.TargetSymbol == "github.com/missing/ext" {
			seenPkgRef = true
		}
	}
	for _, wantGap := range []string{"file-parse-error", "cgo-boundary", "missing-module", "build-constraint", "message-surface", "go-mod-replace-directive"} {
		if !gapKinds[wantGap] {
			t.Fatalf("missing expected gapKind %q; got %v", wantGap, gapKinds)
		}
	}
	if !seenMsgPub || !seenGrpcClient || !seenPkgRef {
		t.Fatalf("expected msgPub=%v grpcClient=%v pkgRef=%v", seenMsgPub, seenGrpcClient, seenPkgRef)
	}

	// Ensure private local replace path NEVER leaked into artifacts.
	for _, rel := range []string{"scan-manifest.json", "facts.ndjson", "report.md", "logs/analyzer.log", "index.sqlite"} {
		raw, _ := os.ReadFile(filepath.Join(outDir, rel))
		if bytes.Contains(raw, []byte(localReplace)) {
			t.Fatalf("local replace path leaked into %s", rel)
		}
	}
}

func TestScanSecretSafetyZeroLeakage(t *testing.T) {
	sentinels := []string{
		"SUPER_SECRET_ENV_VALUE_8811",
		"SUPER_SECRET_DSN_PASS_9922",
		"SUPER_SECRET_URL_PASS_7733",
		"SUPER_SECRET_JSON_VAL_6644",
		"SUPER_SECRET_YAML_VAL_5555",
		"BEGIN PRIVATE KEY",
	}
	repo := initGitRepo(t, map[string]string{
		"go.mod":     "module example.com/secrets\n\ngo 1.26.0\n",
		".env":       "API_KEY=SUPER_SECRET_ENV_VALUE_8811\n",
		".env.local": "DB_PASS=SUPER_SECRET_ENV_VALUE_8811\n",
		"config.json": `{"db":{"password":"SUPER_SECRET_JSON_VAL_6644"}}`,
		"config.yaml": "auth:\n  token: SUPER_SECRET_YAML_VAL_5555\n",
		"main.go": `package main

import (
	"database/sql"
	"net/http"
)

const pem = "-----BEGIN PRIVATE KEY-----\nMIIE...\n-----END PRIVATE KEY-----"

func main() {
	_, _ = sql.Open("pgx", "Server=db;User Id=admin;Password=SUPER_SECRET_DSN_PASS_9922")
	_, _ = http.Get("https://svc:SUPER_SECRET_URL_PASS_7733@api.example.invalid/api/secret")
	_ = pem
}
`,
	})
	outDir := filepath.Join(t.TempDir(), "out")
	_, facts, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("secret scan failed: %v", err)
	}
	for _, f := range facts {
		if strings.Contains(f.Evidence.FilePath, ".env") {
			t.Fatalf(".env file should never be inventoried: %s", f.Evidence.FilePath)
		}
	}
	for _, rel := range []string{"scan-manifest.json", "facts.ndjson", "report.md", "logs/analyzer.log", "index.sqlite"} {
		raw, err := os.ReadFile(filepath.Join(outDir, rel))
		if err != nil {
			t.Fatalf("read %s: %v", rel, err)
		}
		for _, sentinel := range sentinels {
			if bytes.Contains(raw, []byte(sentinel)) {
				t.Fatalf("secret sentinel %q leaked into %s", sentinel, rel)
			}
		}
	}
}

func TestScanUnicodeExclusionHostSemantics(t *testing.T) {
	if runtime.GOOS != "darwin" {
		t.Skip("NFC/NFD equivalence test targets darwin host semantics")
	}
	nfdPath := "Generated/Cafe\u0301.go"
	nfcPattern := "Generated/Café.go"
	repo := initGitRepo(t, map[string]string{
		"go.mod":  "module example.com/uni\n\ngo 1.26.0\n",
		"main.go": "package main\nfunc main() {}\n",
		nfdPath:   "package generated\nfunc Excluded() {}\n",
	})
	outDir := filepath.Join(t.TempDir(), "out")
	_, facts, err := engine.Scan(model.ScanOptions{
		RepoPath:        repo,
		OutputPath:      outDir,
		ExcludeGlobs:    []string{nfcPattern},
		MaxFileByteSize: inventory.DefaultMaxFileByteSize,
	}, nil)
	if err != nil {
		t.Fatalf("unicode exclusion scan: %v", err)
	}
	for _, f := range facts {
		if strings.Contains(f.Evidence.FilePath, "Generated/") {
			t.Fatalf("expected NFD file %s to be excluded by NFC pattern %s", f.Evidence.FilePath, nfcPattern)
		}
	}
}

func TestScanModernSampleFixture(t *testing.T) {
	sampleDir := filepath.Join("..", "..", "..", "..", "samples", "go-modern-sample")
	outDir := filepath.Join(t.TempDir(), "sample-out")
	manifest, facts, err := engine.Scan(model.ScanOptions{
		RepoPath:        sampleDir,
		OutputPath:      outDir,
		MaxFileByteSize: inventory.DefaultMaxFileByteSize,
	}, nil)
	if err != nil {
		t.Fatalf("scan samples/go-modern-sample: %v", err)
	}
	if len(facts) < 100 {
		t.Fatalf("expected rich facts from go-modern-sample, got %d", len(facts))
	}
	rawManifest, err := os.ReadFile(filepath.Join(outDir, "scan-manifest.json"))
	if err != nil {
		t.Fatalf("read manifest: %v", err)
	}
	var parsed map[string]any
	if err := json.Unmarshal(rawManifest, &parsed); err != nil {
		t.Fatalf("parse manifest: %v", err)
	}
	if parsed["scannerVersion"] != model.ScannerVersion || manifest.ScannerVersion != model.ScannerVersion {
		t.Fatalf("unexpected scannerVersion: %v", parsed["scannerVersion"])
	}
}

func TestDeclaredReceiverMethodIdentityAndPromotedCalls(t *testing.T) {
	repo := initGitRepo(t, map[string]string{
		"go.mod": "module example.com/recvs\n\ngo 1.26.0\n",
		"pkg/types.go": `package pkg

type Base struct{}

func (b *Base) PromotedPtr() string { return "ptr" }
func (b Base) PromotedVal() string  { return "val" }

type Derived struct {
	Base
}

func (d Derived) ValMethod() string  { return "dv" }
func (d *Derived) PtrMethod() string { return "dp" }

func InvokeAll() {
	ptr := &Derived{}
	val := Derived{}
	_ = ptr.ValMethod()   // pointer calling value-receiver method -> #(Derived).ValMethod
	_ = val.PtrMethod()   // addressable value calling pointer-receiver method -> #(*Derived).PtrMethod
	_ = ptr.PromotedPtr() // promoted method -> #(*Base).PromotedPtr
	_ = ptr.PromotedVal() // promoted value method via pointer -> #(Base).PromotedVal
}
`,
	})
	outDir := filepath.Join(t.TempDir(), "out")
	_, facts, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("scan failed: %v", err)
	}
	declaredMethods := map[string]bool{}
	callTargets := map[string]bool{}
	for _, f := range facts {
		if f.FactType == model.FactMethodDeclared && f.TargetSymbol != nil {
			declaredMethods[*f.TargetSymbol] = true
		}
		if f.FactType == model.FactCallEdge && f.TargetSymbol != nil {
			callTargets[*f.TargetSymbol] = true
		}
	}
	for _, want := range []string{
		"example.com/recvs/pkg.(Derived).ValMethod",
		"example.com/recvs/pkg.(*Derived).PtrMethod",
		"example.com/recvs/pkg.(*Base).PromotedPtr",
		"example.com/recvs/pkg.(Base).PromotedVal",
	} {
		if !declaredMethods[want] {
			t.Fatalf("missing declared method %q", want)
		}
		if !callTargets[want] {
			t.Fatalf("call target %q did not match declared method identity; got callTargets=%v", want, callTargets)
		}
	}
	for _, forbidden := range []string{
		"example.com/recvs/pkg.(*Derived).ValMethod",
		"example.com/recvs/pkg.(Derived).PtrMethod",
		"example.com/recvs/pkg.(*Derived).PromotedPtr",
		"example.com/recvs/pkg.(*Derived).PromotedVal",
	} {
		if callTargets[forbidden] {
			t.Fatalf("call target %q wrongly used selection receiver instead of declared receiver", forbidden)
		}
	}
}

func TestSemanticCallsNeverFallThroughToSyntaxTargets(t *testing.T) {
	repo := initGitRepo(t, map[string]string{
		"go.mod": "module example.com/nofallthrough\n\ngo 1.26.0\n",
		"pkg/calls.go": `package pkg

type OrderID string

type Runner struct {
	Callback func(string)
}

func Execute(fn func(string), r Runner, raw string) OrderID {
	id := OrderID(raw)       // type conversion, NOT a function call
	bs := []byte(raw)        // slice conversion, NOT a function call
	_ = bs
	fn(string(id))           // function parameter invocation -> dynamic-function-value-dispatch gap
	r.Callback(raw)          // struct field func invocation -> dynamic-function-value-dispatch gap
	func(x string) { _ = x }(raw) // closure invocation -> dynamic-function-value-dispatch gap
	return id
}
`,
	})
	outDir := filepath.Join(t.TempDir(), "out")
	_, facts, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("scan failed: %v", err)
	}
	dynGapCount := 0
	for _, f := range facts {
		if f.FactType == model.FactCallEdge || f.FactType == model.FactArgumentPassed {
			t.Fatalf("unexpected fabricated semantic edge %s -> %v (rule=%s tier=%s)", f.FactType, f.TargetSymbol, f.RuleID, f.EvidenceTier)
		}
		if f.FactType == model.FactAnalysisGap && f.Properties["gapKind"] == "dynamic-function-value-dispatch" {
			dynGapCount++
		}
	}
	if dynGapCount != 3 {
		t.Fatalf("expected 3 dynamic-function-value-dispatch gaps (param, field, closure), got %d", dynGapCount)
	}
}

func TestMultiBrokerReceiverProvenanceIsolation(t *testing.T) {
	repo := initGitRepo(t, map[string]string{
		"go.mod": "module example.com/brokers\n\ngo 1.26.0\n",
		"svc/pub.go": `package svc

import (
	"github.com/nats-io/nats.go"
	amqp "github.com/rabbitmq/amqp091-go"
)

type LocalPublisher struct{}

func (l *LocalPublisher) Publish(name string, payload []byte) {}

func Dispatch(nc *nats.Conn, ch *amqp.Channel, lp *LocalPublisher, mystery any) {
	_ = nc.Publish("orders.nats", []byte("a"))
	_ = ch.Publish("billing.amqp", "key", false, false, amqp.Publishing{})
	_, _ = ch.QueueDeclare("billing.queue", true, false, false, false, nil)
	lp.Publish("local.not.broker", []byte("b"))
	_ = mystery.(interface{ Publish(string) }).Publish("unproven.target")
}
`,
	})
	outDir := filepath.Join(t.TempDir(), "out")
	_, facts, err := engine.Scan(model.ScanOptions{RepoPath: repo, OutputPath: outDir, MaxFileByteSize: inventory.DefaultMaxFileByteSize}, nil)
	if err != nil {
		t.Fatalf("scan failed: %v", err)
	}
	seenNats := false
	seenAmqpPub := false
	seenAmqpQueue := false
	seenUnprovenGap := false
	for _, f := range facts {
		if f.FactType == model.FactMessagePublisherSurface {
			dest := f.Properties["normalizedDestinationKey"]
			fam := f.Properties["frameworkFamily"]
			if dest == "local.not.broker" {
				t.Fatalf("local publisher was wrongly classified as broker %s", fam)
			}
			if dest == "orders.nats" && fam == "nats" {
				seenNats = true
			}
			if dest == "billing.amqp" && fam == "amqp" {
				seenAmqpPub = true
			}
			if dest == "billing.amqp" && fam != "amqp" {
				t.Fatalf("AMQP Publish was misclassified as %s", fam)
			}
		}
		if f.FactType == model.FactMessageBindingDeclared && f.Properties["frameworkFamily"] == "amqp" && f.Properties["normalizedDestinationKey"] == "billing.queue" {
			seenAmqpQueue = true
		}
		if f.FactType == model.FactAnalysisGap && f.Properties["gapKind"] == "message-surface" && f.Properties["gapReason"] == "unproven-receiver-provenance" {
			seenUnprovenGap = true
		}
	}
	if !seenNats || !seenAmqpPub || !seenAmqpQueue || !seenUnprovenGap {
		t.Fatalf("expected nats=%v amqpPub=%v amqpQueue=%v unprovenGap=%v", seenNats, seenAmqpPub, seenAmqpQueue, seenUnprovenGap)
	}
}
