package gitmeta

import (
	"context"
	"errors"
	"fmt"
	"os/exec"
	"path/filepath"
	"regexp"
	"strings"
	"time"

	"github.com/joefeser/tracemap/src/go/internal/model"
	"github.com/joefeser/tracemap/src/go/internal/safety"
)

var commitSHARe = regexp.MustCompile(`^[0-9a-fA-F]{40}$`)

func runGit(repo string, args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, "git", append([]string{"-C", repo}, args...)...)
	out, err := cmd.Output()
	if err != nil {
		return "", err
	}
	return strings.TrimSpace(string(out)), nil
}

// Read resolves concrete Git authority for repo. Missing commit SHA or git root fails closed.
func Read(repo string) (model.GitMetadata, error) {
	absRepo, err := filepath.Abs(repo)
	if err != nil {
		return model.GitMetadata{}, fmt.Errorf("resolve repository path: %w", err)
	}
	commit, err := runGit(absRepo, "rev-parse", "HEAD")
	if err != nil || !commitSHARe.MatchString(commit) {
		return model.GitMetadata{}, errors.New("Git commit SHA unavailable; Go scan requires a concrete git checkout with a 40-hex commit SHA")
	}
	root, err := runGit(absRepo, "rev-parse", "--show-toplevel")
	if err != nil || root == "" {
		return model.GitMetadata{}, errors.New("Git root unavailable; Go scan requires a concrete git checkout")
	}
	absRoot, err := filepath.Abs(root)
	if err != nil {
		return model.GitMetadata{}, fmt.Errorf("resolve git root: %w", err)
	}
	resolvedRoot, err := filepath.EvalSymlinks(absRoot)
	if err == nil {
		absRoot = resolvedRoot
	}

	var remotePtr *string
	if remote, rerr := runGit(absRepo, "config", "--get", "remote.origin.url"); rerr == nil && remote != "" {
		cleaned := safety.StripURLCredentials(remote)
		if cleaned != "" {
			remotePtr = &cleaned
		}
	}

	var branchPtr *string
	if branch, berr := runGit(absRepo, "rev-parse", "--abbrev-ref", "HEAD"); berr == nil && branch != "" {
		b := branch
		branchPtr = &b
	}

	repoName := filepath.Base(absRoot)
	if repoName == "" || repoName == "." || repoName == string(filepath.Separator) {
		repoName = "repository"
	}

	return model.GitMetadata{
		RepoName:    repoName,
		RemoteURL:   remotePtr,
		Branch:      branchPtr,
		CommitSHA:   strings.ToLower(commit),
		GitRootPath: absRoot,
	}, nil
}
