package model

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"sort"
	"strings"
)

const (
	ScannerVersion           = "tracemap-go/0.1.0"
	ExtractorVersionRepo     = "0.1.0"
	ExtractorVersionInv      = "0.1.0"
	ExtractorVersionMod      = "0.1.0"
	ExtractorVersionSemantic = "0.1.0"
	ExtractorVersionSyntax   = "0.1.0"
	ExtractorVersionBoundary = "0.1.0"
	ExtractorVersionAux      = "0.1.0"
)

const (
	Tier1Semantic        = "Tier1Semantic"
	Tier2Structural      = "Tier2Structural"
	Tier3SyntaxOrTextual = "Tier3SyntaxOrTextual"
	Tier4Unknown         = "Tier4Unknown"
)

const (
	AnalysisLevelSemantic        = "Level1SemanticAnalysis"
	AnalysisLevelSemanticReduced = "Level1SemanticAnalysisReduced"
	AnalysisLevelSyntax          = "Level3SyntaxAnalysis"

	BuildStatusSucceeded       = "Succeeded"
	BuildStatusFailedOrPartial = "FailedOrPartial"
	BuildStatusNotRun          = "NotRun"
)

const (
	RuleRepoManifest    = "go.repo.manifest.v1"
	RuleFileInventory   = "go.file.inventory.v1"
	RuleModuleManifest  = "go.module.manifest.v1"
	RulePackageIdentity = "go.package.identity.v1"
	RuleSemanticSymbol  = "go.semantic.symbol.v1"
	RuleSemanticCall    = "go.semantic.call.v1"
	RuleSyntaxSymbol    = "go.syntax.symbol.v1"
	RuleSyntaxCall      = "go.syntax.call.v1"
	RuleHttpServer      = "go.http.server.v1"
	RuleHttpClient      = "go.http.client.v1"
	RuleGrpcSurface     = "go.grpc.surface.v1"
	RuleSqlDatabase     = "go.sql.database.v1"
	RuleConfigSurface   = "go.config.surface.v1"
	RuleMessageSurface  = "go.message.surface.v1"
	RuleAnalysisGap     = "go.analysis.gap.v1"
)

const (
	FactRepoScanned              = "RepositoryScanned"
	FactBuildStatus              = "BuildStatus"
	FactFileInventoried          = "FileInventoried"
	FactPackageDeclared          = "PackageDeclared"
	FactPackageReferenceDeclared = "PackageReferenceDeclared"
	FactTypeDeclared             = "TypeDeclared"
	FactFieldDeclared            = "FieldDeclared"
	FactMethodDeclared           = "MethodDeclared"
	FactFunctionDeclared         = "FunctionDeclared"
	FactImportDeclared           = "ImportDeclared"
	FactSymbolRelationship       = "SymbolRelationship"
	FactCallEdge                 = "CallEdge"
	FactObjectCreated            = "ObjectCreated"
	FactArgumentPassed           = "ArgumentPassed"
	FactLocalAlias               = "LocalAlias"
	FactFieldAlias               = "FieldAlias"
	FactHttpRouteBinding         = "HttpRouteBinding"
	FactHttpCallDetected         = "HttpCallDetected"
	FactGrpcServiceRegistered    = "GrpcServiceRegistered"
	FactGrpcClientDetected       = "GrpcClientDetected"
	FactSqlTextUsed              = "SqlTextUsed"
	FactQueryPatternDetected     = "QueryPatternDetected"
	FactConfigKeyDeclared        = "ConfigKeyDeclared"
	FactMessagePublisherSurface  = "MessagePublisherSurface"
	FactMessageConsumerSurface   = "MessageConsumerSurface"
	FactMessageBindingDeclared   = "MessageBindingDeclared"
	FactAnalysisGap              = "AnalysisGap"
)

type EvidenceSpan struct {
	FilePath         string  `json:"filePath"`
	StartLine        int     `json:"startLine"`
	EndLine          int     `json:"endLine"`
	SnippetHash      *string `json:"snippetHash"`
	ExtractorID      string  `json:"extractorId"`
	ExtractorVersion string  `json:"extractorVersion"`
}

func NewEvidence(filePath string, startLine, endLine int, extractorID, extractorVersion string) EvidenceSpan {
	if startLine < 1 {
		startLine = 1
	}
	if endLine < startLine {
		endLine = startLine
	}
	return EvidenceSpan{
		FilePath:         filePath,
		StartLine:        startLine,
		EndLine:          endLine,
		SnippetHash:      nil,
		ExtractorID:      extractorID,
		ExtractorVersion: extractorVersion,
	}
}

type ScanManifest struct {
	ScanID               string            `json:"scanId"`
	RepoName             string            `json:"repoName"`
	RemoteURL            *string           `json:"remoteUrl"`
	Branch               *string           `json:"branch"`
	CommitSHA            string            `json:"commitSha"`
	ScannerVersion       string            `json:"scannerVersion"`
	ScannedAt            string            `json:"scannedAt"`
	AnalysisLevel        string            `json:"analysisLevel"`
	BuildStatus          string            `json:"buildStatus"`
	Solutions            []string          `json:"solutions"`
	Projects             []string          `json:"projects"`
	TargetFrameworks     []string          `json:"targetFrameworks"`
	KnownGaps            []string          `json:"knownGaps"`
	ScanRootRelativePath *string           `json:"scanRootRelativePath"`
	ScanRootPathHash     *string           `json:"scanRootPathHash"`
	GitRootHash          *string           `json:"gitRootHash"`
	SourceSnapshotDigest string            `json:"sourceSnapshotDigest"`
	ExtractorVersions    map[string]string `json:"extractorVersions,omitempty"`
}

type CodeFact struct {
	FactID          string            `json:"factId"`
	ScanID          string            `json:"scanId"`
	Repo            string            `json:"repo"`
	CommitSHA       string            `json:"commitSha"`
	ProjectPath     *string           `json:"projectPath"`
	FactType        string            `json:"factType"`
	RuleID          string            `json:"ruleId"`
	EvidenceTier    string            `json:"evidenceTier"`
	SourceSymbol    *string           `json:"sourceSymbol"`
	TargetSymbol    *string           `json:"targetSymbol"`
	ContractElement *string           `json:"contractElement"`
	Evidence        EvidenceSpan      `json:"evidence"`
	Properties      map[string]string `json:"properties"`
}

type FileInventoryItem struct {
	RelativePath string
	AbsolutePath string
	Kind         string
	SizeBytes    int64
	Skipped      bool
	ContentHash  string
}

type GitMetadata struct {
	RepoName    string
	RemoteURL   *string
	Branch      *string
	CommitSHA   string
	GitRootPath string
}

type ScanOptions struct {
	RepoPath        string
	OutputPath      string
	ProjectPaths    []string
	IncludeGlobs    []string
	ExcludeGlobs    []string
	MaxFileByteSize int64
	NoMetadata      bool
}

func SHA256Hex(value string, length int) string {
	sum := sha256.Sum256([]byte(value))
	encoded := hex.EncodeToString(sum[:])
	if length <= 0 || length >= len(encoded) {
		return encoded
	}
	return encoded[:length]
}

func SHA256Bytes(data []byte) string {
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}

func StrPtr(s string) *string {
	if strings.TrimSpace(s) == "" {
		return nil
	}
	v := s
	return &v
}

func NewFact(
	manifest ScanManifest,
	factType string,
	ruleID string,
	tier string,
	ev EvidenceSpan,
	projectPath *string,
	sourceSymbol *string,
	targetSymbol *string,
	contractElement *string,
	props map[string]string,
) CodeFact {
	cleanProps := make(map[string]string, len(props))
	for k, v := range props {
		if strings.TrimSpace(k) == "" {
			continue
		}
		cleanProps[k] = v
	}

	keyParts := []string{
		manifest.ScanID,
		manifest.CommitSHA,
		factType,
		ruleID,
		tier,
		deref(projectPath),
		deref(sourceSymbol),
		deref(targetSymbol),
		deref(contractElement),
		ev.FilePath,
		fmt.Sprintf("%d", ev.StartLine),
		fmt.Sprintf("%d", ev.EndLine),
		ev.ExtractorID,
		ev.ExtractorVersion,
		CanonicalPropsString(cleanProps),
	}
	factID := "go-" + SHA256Hex(strings.Join(keyParts, "|"), 24)
	return CodeFact{
		FactID:          factID,
		ScanID:          manifest.ScanID,
		Repo:            manifest.RepoName,
		CommitSHA:       manifest.CommitSHA,
		ProjectPath:     projectPath,
		FactType:        factType,
		RuleID:          ruleID,
		EvidenceTier:    tier,
		SourceSymbol:    sourceSymbol,
		TargetSymbol:    targetSymbol,
		ContractElement: contractElement,
		Evidence:        ev,
		Properties:      cleanProps,
	}
}

func CanonicalPropsString(props map[string]string) string {
	if len(props) == 0 {
		return "{}"
	}
	keys := make([]string, 0, len(props))
	for k := range props {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	var b strings.Builder
	b.WriteByte('{')
	for i, k := range keys {
		if i > 0 {
			b.WriteByte(',')
		}
		kb, _ := json.Marshal(k)
		vb, _ := json.Marshal(props[k])
		b.Write(kb)
		b.WriteByte(':')
		b.Write(vb)
	}
	b.WriteByte('}')
	return b.String()
}

func deref(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}
