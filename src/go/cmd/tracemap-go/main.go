package main

import (
	"flag"
	"fmt"
	"os"
	"strings"

	"github.com/joefeser/tracemap/src/go/internal/engine"
	"github.com/joefeser/tracemap/src/go/internal/inventory"
	"github.com/joefeser/tracemap/src/go/internal/model"
)

type multiFlag []string

func (m *multiFlag) String() string {
	return strings.Join(*m, ",")
}

func (m *multiFlag) Set(val string) error {
	if strings.TrimSpace(val) != "" {
		*m = append(*m, val)
	}
	return nil
}

func main() {
	os.Exit(run(os.Args[1:]))
}

func run(args []string) int {
	if len(args) == 0 {
		printUsage()
		return 1
	}
	switch args[0] {
	case "scan":
		return runScan(args[1:])
	case "--version", "-version", "version":
		fmt.Println(model.ScannerVersion)
		return 0
	case "--help", "-h", "help":
		printUsage()
		return 0
	default:
		fmt.Fprintf(os.Stderr, "Unknown command %q\n", args[0])
		printUsage()
		return 1
	}
}

func runScan(args []string) int {
	fs := flag.NewFlagSet("scan", flag.ContinueOnError)
	fs.SetOutput(os.Stderr)

	var repo string
	var out string
	var maxFileSize string
	var noMetadata bool
	var projects multiFlag
	var includes multiFlag
	var excludes multiFlag

	fs.StringVar(&repo, "repo", "", "Repository root directory to scan (required)")
	fs.StringVar(&out, "out", "", "Output directory for TraceMap artifacts (required)")
	fs.Var(&projects, "project", "Optional relative project/module path to scope the scan (repeatable)")
	fs.Var(&includes, "include", "Optional slash-separated include glob (repeatable)")
	fs.Var(&excludes, "exclude", "Optional slash-separated exclude glob (repeatable)")
	fs.StringVar(&maxFileSize, "max-file-byte-size", "", "Maximum file size in bytes (e.g. 1048576, 512kb, 2mb)")
	fs.BoolVar(&noMetadata, "no-metadata", false, "Skip go.mod/go.work metadata parsing")

	if err := fs.Parse(args); err != nil {
		return 1
	}
	if strings.TrimSpace(repo) == "" || strings.TrimSpace(out) == "" {
		fmt.Fprintln(os.Stderr, "scan requires --repo <dir> and --out <dir>")
		return 1
	}

	maxBytes, err := inventory.ParseByteSize(maxFileSize)
	if err != nil {
		fmt.Fprintf(os.Stderr, "invalid --max-file-byte-size: %v\n", err)
		return 1
	}

	opts := model.ScanOptions{
		RepoPath:        repo,
		OutputPath:      out,
		ProjectPaths:    []string(projects),
		IncludeGlobs:    []string(includes),
		ExcludeGlobs:    []string(excludes),
		MaxFileByteSize: maxBytes,
		NoMetadata:      noMetadata,
	}

	manifest, facts, err := engine.Scan(opts, nil)
	if err != nil {
		fmt.Fprintf(os.Stderr, "tracemap-go scan failed: %v\n", err)
		return 1
	}
	fmt.Printf("Scanned %s (%s): %d facts, level=%s, buildStatus=%s\n",
		manifest.RepoName, manifest.CommitSHA[:12], len(facts), manifest.AnalysisLevel, manifest.BuildStatus)
	return 0
}

func printUsage() {
	fmt.Fprintln(os.Stderr, "Usage: tracemap-go scan --repo <dir> --out <dir> [--project <path>] [--include <glob>] [--exclude <glob>] [--max-file-byte-size <size>] [--no-metadata]")
}
