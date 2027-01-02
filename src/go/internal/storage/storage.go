package storage

import (
	"database/sql"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"

	_ "modernc.org/sqlite"

	"github.com/joefeser/tracemap/src/go/internal/model"
)

// WriteOutputs stages all 5 required TraceMap artifacts in a sibling temp directory and
// atomically publishes them to outDir. Prior completed output is preserved on any failure.
func WriteOutputs(
	outDir string,
	manifest model.ScanManifest,
	facts []model.CodeFact,
	analyzerLogLines []string,
	afterManifestWrite func() error,
) error {
	absOut, err := filepath.Abs(outDir)
	if err != nil {
		return fmt.Errorf("resolve output dir: %w", err)
	}
	if info, statErr := os.Stat(absOut); statErr == nil {
		if !info.IsDir() || !canReplaceOutputDir(absOut) {
			return fmt.Errorf("output path already exists and is not a TraceMap output directory: %s", absOut)
		}
	}
	if err := os.MkdirAll(filepath.Dir(absOut), 0o755); err != nil {
		return fmt.Errorf("create output parent dir: %w", err)
	}

	staging, err := os.MkdirTemp(filepath.Dir(absOut), ".tracemap-go-"+filepath.Base(absOut)+"-")
	if err != nil {
		return fmt.Errorf("create staging dir: %w", err)
	}
	cleanupStaging := true
	defer func() {
		if cleanupStaging {
			_ = os.RemoveAll(staging)
		}
	}()

	if err := os.MkdirAll(filepath.Join(staging, "logs"), 0o755); err != nil {
		return fmt.Errorf("create staging logs dir: %w", err)
	}

	sortedFacts := make([]model.CodeFact, len(facts))
	copy(sortedFacts, facts)
	sort.Slice(sortedFacts, func(i, j int) bool {
		return sortedFacts[i].FactID < sortedFacts[j].FactID
	})

	manifestBytes, err := marshalManifest(manifest)
	if err != nil {
		return err
	}
	if err := os.WriteFile(filepath.Join(staging, "scan-manifest.json"), manifestBytes, 0o644); err != nil {
		return fmt.Errorf("write scan-manifest.json: %w", err)
	}
	if afterManifestWrite != nil {
		if err := afterManifestWrite(); err != nil {
			return err
		}
	}
	if err := writeFactsNDJSON(filepath.Join(staging, "facts.ndjson"), sortedFacts); err != nil {
		return err
	}
	if err := writeSQLite(filepath.Join(staging, "index.sqlite"), manifest, manifestBytes, sortedFacts); err != nil {
		return err
	}
	report := RenderReport(manifest, sortedFacts)
	if err := os.WriteFile(filepath.Join(staging, "report.md"), []byte(report), 0o644); err != nil {
		return fmt.Errorf("write report.md: %w", err)
	}
	logBody := ""
	if len(analyzerLogLines) > 0 {
		logBody = strings.Join(analyzerLogLines, "\n") + "\n"
	}
	if err := os.WriteFile(filepath.Join(staging, "logs", "analyzer.log"), []byte(logBody), 0o644); err != nil {
		return fmt.Errorf("write logs/analyzer.log: %w", err)
	}

	// Atomic sibling swap preserving prior output on failure.
	previous := staging + ".previous"
	previousMoved := false
	if _, statErr := os.Stat(absOut); statErr == nil {
		if err := os.Rename(absOut, previous); err != nil {
			return fmt.Errorf("stage previous output backup: %w", err)
		}
		previousMoved = true
	}
	if err := os.Rename(staging, absOut); err != nil {
		if previousMoved {
			_ = os.Rename(previous, absOut)
		}
		return fmt.Errorf("publish staged scan output: %w", err)
	}
	cleanupStaging = false
	if previousMoved {
		_ = os.RemoveAll(previous)
	}
	return nil
}

func canReplaceOutputDir(dir string) bool {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return false
	}
	if len(entries) == 0 {
		return true
	}
	names := make(map[string]struct{}, len(entries))
	for _, e := range entries {
		names[e.Name()] = struct{}{}
	}
	for _, req := range []string{"scan-manifest.json", "facts.ndjson", "index.sqlite", "report.md"} {
		if _, ok := names[req]; !ok {
			return false
		}
	}
	return true
}

func marshalManifest(m model.ScanManifest) ([]byte, error) {
	raw, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		return nil, fmt.Errorf("marshal manifest: %w", err)
	}
	return append(raw, '\n'), nil
}

func writeFactsNDJSON(path string, facts []model.CodeFact) error {
	var b strings.Builder
	for _, f := range facts {
		raw, err := json.Marshal(f)
		if err != nil {
			return fmt.Errorf("marshal fact %s: %w", f.FactID, err)
		}
		b.Write(raw)
		b.WriteByte('\n')
	}
	if err := os.WriteFile(path, []byte(b.String()), 0o644); err != nil {
		return fmt.Errorf("write facts.ndjson: %w", err)
	}
	return nil
}

const sqliteSchema = `
create table scan_manifest (
  scan_id text primary key,
  repo text not null,
  commit_sha text not null,
  scanner_version text not null,
  scanned_at text not null,
  analysis_level text not null,
  build_status text not null,
  manifest_json text not null
);

create table facts (
  fact_id text primary key,
  scan_id text not null,
  repo text not null,
  commit_sha text not null,
  project_path text,
  fact_type text not null,
  rule_id text not null,
  evidence_tier text not null,
  source_symbol text,
  target_symbol text,
  contract_element text,
  file_path text not null,
  start_line integer not null,
  end_line integer not null,
  snippet_hash text,
  extractor_id text not null,
  extractor_version text not null,
  properties_json text not null
);

create table symbols (
  scan_id text not null,
  symbol_id text not null,
  language text not null,
  symbol_kind text not null,
  display_name text not null,
  assembly_name text,
  assembly_version text,
  containing_symbol_id text,
  declaration_symbol_id text,
  primary key (scan_id, symbol_id)
);

create table symbol_occurrences (
  occurrence_id text primary key,
  scan_id text not null,
  symbol_id text not null,
  fact_id text not null,
  role text not null,
  occurrence_kind text not null,
  evidence_tier text not null,
  rule_id text not null,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create table fact_symbols (
  fact_id text not null,
  scan_id text not null,
  symbol_id text not null,
  role text not null,
  primary key (fact_id, symbol_id, role)
);

create table symbol_relationships (
  relationship_id text primary key,
  scan_id text not null,
  source_symbol_id text not null,
  target_symbol_id text not null,
  relationship_kind text not null,
  rule_id text not null,
  evidence_tier text not null,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create table call_edges (
  fact_id text primary key,
  scan_id text not null,
  repo text not null,
  commit_sha text not null,
  evidence_tier text not null,
  rule_id text not null,
  caller_symbol text,
  caller_assembly_name text,
  caller_assembly_version text,
  callee_symbol text not null,
  callee_assembly_name text,
  callee_assembly_version text,
  callee_containing_type text,
  call_kind text,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create table object_creations (
  fact_id text primary key,
  scan_id text not null,
  repo text not null,
  commit_sha text not null,
  evidence_tier text not null,
  rule_id text not null,
  caller_symbol text,
  caller_assembly_name text,
  caller_assembly_version text,
  created_type text not null,
  created_type_assembly_name text,
  created_type_assembly_version text,
  constructor_symbol text,
  assigned_to text,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create table argument_flows (
  fact_id text primary key,
  scan_id text not null,
  repo text not null,
  commit_sha text not null,
  evidence_tier text not null,
  rule_id text not null,
  caller_symbol text,
  caller_assembly_name text,
  caller_assembly_version text,
  callee_symbol text not null,
  callee_assembly_name text,
  callee_assembly_version text,
  call_kind text,
  parameter_ordinal integer not null,
  parameter_name text not null,
  parameter_type text,
  argument_ordinal integer not null,
  argument_expression_kind text,
  argument_expression_hash text,
  argument_symbol text,
  argument_symbol_kind text,
  argument_type text,
  argument_assembly_name text,
  argument_assembly_version text,
  argument_source_file text,
  argument_source_start_line integer,
  argument_source_end_line integer,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create table local_aliases (
  fact_id text primary key,
  scan_id text not null,
  repo text not null,
  commit_sha text not null,
  evidence_tier text not null,
  rule_id text not null,
  containing_symbol text,
  alias_symbol text not null,
  alias_symbol_kind text,
  alias_type text,
  origin_symbol text not null,
  origin_symbol_kind text,
  origin_type text,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create table field_aliases (
  fact_id text primary key,
  scan_id text not null,
  repo text not null,
  commit_sha text not null,
  evidence_tier text not null,
  rule_id text not null,
  containing_symbol text,
  field_symbol text not null,
  field_symbol_kind text,
  field_type text,
  origin_symbol text not null,
  origin_symbol_kind text,
  origin_type text,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create table parameter_forward_edges (
  fact_id text primary key,
  scan_id text not null,
  repo text not null,
  commit_sha text not null,
  evidence_tier text not null,
  rule_id text not null,
  source_method_symbol text not null,
  source_parameter_symbol text not null,
  source_node_key text not null,
  target_method_symbol text not null,
  target_parameter_name text not null,
  target_parameter_type text,
  target_parameter_symbol text not null,
  target_node_key text not null,
  target_assembly_name text,
  target_assembly_version text,
  file_path text not null,
  start_line integer not null,
  end_line integer not null
);

create index ix_facts_type on facts(fact_type);
create index ix_facts_rule on facts(rule_id);
create index ix_facts_target_symbol on facts(target_symbol);
create index ix_facts_contract_element on facts(contract_element);
create index ix_facts_file on facts(file_path);
create index ix_symbols_display on symbols(display_name);
create index ix_symbols_kind on symbols(symbol_kind);
create index ix_symbol_occurrences_symbol on symbol_occurrences(scan_id, symbol_id);
create index ix_fact_symbols_symbol on fact_symbols(scan_id, symbol_id);
create index ix_symbol_relationships_source on symbol_relationships(scan_id, source_symbol_id);
create index ix_symbol_relationships_target on symbol_relationships(scan_id, target_symbol_id);
create index ix_call_edges_caller on call_edges(caller_symbol);
create index ix_call_edges_callee on call_edges(callee_symbol);
create index ix_object_creations_type on object_creations(created_type);
create index ix_argument_flows_callee on argument_flows(callee_symbol);
create index ix_local_aliases_alias on local_aliases(containing_symbol, alias_symbol, start_line);
create index ix_local_aliases_origin on local_aliases(origin_symbol);
create index ix_field_aliases_field on field_aliases(containing_symbol, field_symbol, start_line);
create index ix_field_aliases_origin on field_aliases(origin_symbol);
create index ix_parameter_forward_edges_source on parameter_forward_edges(source_node_key);
create index ix_parameter_forward_edges_target on parameter_forward_edges(target_node_key);
`

func writeSQLite(dbPath string, manifest model.ScanManifest, manifestBytes []byte, facts []model.CodeFact) error {
	db, err := sql.Open("sqlite", dbPath)
	if err != nil {
		return fmt.Errorf("open sqlite %s: %w", dbPath, err)
	}
	defer db.Close()

	if _, err := db.Exec(sqliteSchema); err != nil {
		return fmt.Errorf("create sqlite schema: %w", err)
	}

	tx, err := db.Begin()
	if err != nil {
		return fmt.Errorf("begin sqlite tx: %w", err)
	}
	defer func() { _ = tx.Rollback() }()

	if _, err := tx.Exec(
		`insert into scan_manifest (scan_id, repo, commit_sha, scanner_version, scanned_at, analysis_level, build_status, manifest_json)
		 values (?, ?, ?, ?, ?, ?, ?, ?)`,
		manifest.ScanID,
		manifest.RepoName,
		manifest.CommitSHA,
		manifest.ScannerVersion,
		manifest.ScannedAt,
		manifest.AnalysisLevel,
		manifest.BuildStatus,
		strings.TrimSpace(string(manifestBytes)),
	); err != nil {
		return fmt.Errorf("insert scan_manifest: %w", err)
	}

	factStmt, err := tx.Prepare(`insert into facts
		(fact_id, scan_id, repo, commit_sha, project_path, fact_type, rule_id, evidence_tier,
		 source_symbol, target_symbol, contract_element, file_path, start_line, end_line, snippet_hash,
		 extractor_id, extractor_version, properties_json)
		values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`)
	if err != nil {
		return fmt.Errorf("prepare facts insert: %w", err)
	}
	defer factStmt.Close()

	symStmt, err := tx.Prepare(`insert into symbols
		(scan_id, symbol_id, language, symbol_kind, display_name, assembly_name, assembly_version, containing_symbol_id, declaration_symbol_id)
		values (?, ?, ?, ?, ?, ?, ?, ?, ?)
		on conflict(scan_id, symbol_id) do update set
		  declaration_symbol_id = coalesce(symbols.declaration_symbol_id, excluded.declaration_symbol_id)`)
	if err != nil {
		return fmt.Errorf("prepare symbols insert: %w", err)
	}
	defer symStmt.Close()

	occStmt, err := tx.Prepare(`insert or ignore into symbol_occurrences
		(occurrence_id, scan_id, symbol_id, fact_id, role, occurrence_kind, evidence_tier, rule_id, file_path, start_line, end_line)
		values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`)
	if err != nil {
		return fmt.Errorf("prepare symbol_occurrences insert: %w", err)
	}
	defer occStmt.Close()

	factSymStmt, err := tx.Prepare(`insert or ignore into fact_symbols (fact_id, scan_id, symbol_id, role) values (?, ?, ?, ?)`)
	if err != nil {
		return fmt.Errorf("prepare fact_symbols insert: %w", err)
	}
	defer factSymStmt.Close()

	for _, f := range facts {
		propsJSON := model.CanonicalPropsString(f.Properties)
		if _, err := factStmt.Exec(
			f.FactID,
			f.ScanID,
			f.Repo,
			f.CommitSHA,
			nullStr(f.ProjectPath),
			f.FactType,
			f.RuleID,
			f.EvidenceTier,
			nullStr(f.SourceSymbol),
			nullStr(f.TargetSymbol),
			nullStr(f.ContractElement),
			f.Evidence.FilePath,
			f.Evidence.StartLine,
			f.Evidence.EndLine,
			nullStr(f.Evidence.SnippetHash),
			f.Evidence.ExtractorID,
			f.Evidence.ExtractorVersion,
			propsJSON,
		); err != nil {
			return fmt.Errorf("insert fact %s: %w", f.FactID, err)
		}

		for _, role := range []string{"source", "target", "argument", "parameter", "origin", "constructor"} {
			symID := f.Properties[role+"SymbolId"]
			if symID == "" {
				continue
			}
			lang := propOr(f.Properties, role+"SymbolLanguage", "go")
			kind := propOr(f.Properties, role+"SymbolKind", "unknown")
			disp := propOr(f.Properties, role+"SymbolDisplayName", symID)
			if _, err := symStmt.Exec(
				f.ScanID,
				symID,
				lang,
				kind,
				disp,
				optProp(f.Properties, role+"SymbolAssemblyName"),
				optProp(f.Properties, role+"SymbolAssemblyVersion"),
				optProp(f.Properties, role+"ContainingSymbolId"),
				optProp(f.Properties, role+"DeclarationSymbolId"),
			); err != nil {
				return fmt.Errorf("insert symbol %s: %w", symID, err)
			}
			occID := "occ-" + model.SHA256Hex(f.FactID+"|"+role+"|"+symID, 20)
			if _, err := occStmt.Exec(
				occID, f.ScanID, symID, f.FactID, role, f.FactType, f.EvidenceTier, f.RuleID,
				f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
			); err != nil {
				return fmt.Errorf("insert occurrence: %w", err)
			}
			if _, err := factSymStmt.Exec(f.FactID, f.ScanID, symID, role); err != nil {
				return fmt.Errorf("insert fact_symbols: %w", err)
			}
		}

		if err := insertDerivedRows(tx, f); err != nil {
			return err
		}
	}

	if err := tx.Commit(); err != nil {
		return fmt.Errorf("commit sqlite tx: %w", err)
	}
	return nil
}

func insertDerivedRows(tx *sql.Tx, f model.CodeFact) error {
	p := f.Properties
	switch f.FactType {
	case model.FactSymbolRelationship:
		srcID := p["sourceSymbolId"]
		tgtID := p["targetSymbolId"]
		relKind := p["relationshipKind"]
		if srcID != "" && tgtID != "" && relKind != "" {
			_, err := tx.Exec(
				`insert or ignore into symbol_relationships
				 (relationship_id, scan_id, source_symbol_id, target_symbol_id, relationship_kind, rule_id, evidence_tier, file_path, start_line, end_line)
				 values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
				f.FactID, f.ScanID, srcID, tgtID, relKind, f.RuleID, f.EvidenceTier,
				f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
			)
			return err
		}
	case model.FactCallEdge:
		if f.TargetSymbol != nil {
			_, err := tx.Exec(
				`insert or ignore into call_edges
				 (fact_id, scan_id, repo, commit_sha, evidence_tier, rule_id, caller_symbol, caller_assembly_name, caller_assembly_version,
				  callee_symbol, callee_assembly_name, callee_assembly_version, callee_containing_type, call_kind, file_path, start_line, end_line)
				 values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
				f.FactID, f.ScanID, f.Repo, f.CommitSHA, f.EvidenceTier, f.RuleID,
				nullStr(f.SourceSymbol), optProp(p, "callerAssemblyName"), optProp(p, "callerAssemblyVersion"),
				*f.TargetSymbol, optProp(p, "calleeAssemblyName"), optProp(p, "calleeAssemblyVersion"),
				optProp(p, "calleeContainingType"), optProp(p, "callKind"),
				f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
			)
			return err
		}
	case model.FactObjectCreated:
		if f.TargetSymbol != nil {
			_, err := tx.Exec(
				`insert or ignore into object_creations
				 (fact_id, scan_id, repo, commit_sha, evidence_tier, rule_id, caller_symbol, caller_assembly_name, caller_assembly_version,
				  created_type, created_type_assembly_name, created_type_assembly_version, constructor_symbol, assigned_to, file_path, start_line, end_line)
				 values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
				f.FactID, f.ScanID, f.Repo, f.CommitSHA, f.EvidenceTier, f.RuleID,
				nullStr(f.SourceSymbol), optProp(p, "callerAssemblyName"), optProp(p, "callerAssemblyVersion"),
				*f.TargetSymbol, optProp(p, "createdTypeAssemblyName"), optProp(p, "createdTypeAssemblyVersion"),
				optProp(p, "constructorSymbol"), optProp(p, "assignedTo"),
				f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
			)
			return err
		}
	case model.FactArgumentPassed:
		if f.TargetSymbol != nil {
			paramOrd, _ := strconv.Atoi(p["parameterOrdinal"])
			argOrd, _ := strconv.Atoi(p["argumentOrdinal"])
			if _, err := tx.Exec(
				`insert or ignore into argument_flows
				 (fact_id, scan_id, repo, commit_sha, evidence_tier, rule_id, caller_symbol, caller_assembly_name, caller_assembly_version,
				  callee_symbol, callee_assembly_name, callee_assembly_version, call_kind, parameter_ordinal, parameter_name, parameter_type,
				  argument_ordinal, argument_expression_kind, argument_expression_hash, argument_symbol, argument_symbol_kind, argument_type,
				  argument_assembly_name, argument_assembly_version, argument_source_file, argument_source_start_line, argument_source_end_line,
				  file_path, start_line, end_line)
				 values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
				f.FactID, f.ScanID, f.Repo, f.CommitSHA, f.EvidenceTier, f.RuleID,
				nullStr(f.SourceSymbol), optProp(p, "callerAssemblyName"), optProp(p, "callerAssemblyVersion"),
				*f.TargetSymbol, optProp(p, "calleeAssemblyName"), optProp(p, "calleeAssemblyVersion"),
				optProp(p, "callKind"), paramOrd, propOr(p, "parameterName", "unknown"), optProp(p, "parameterType"),
				argOrd, optProp(p, "argumentExpressionKind"), optProp(p, "argumentExpressionHash"),
				optProp(p, "argumentSymbol"), optProp(p, "argumentSymbolKind"), optProp(p, "argumentType"),
				optProp(p, "argumentAssemblyName"), optProp(p, "argumentAssemblyVersion"),
				optProp(p, "argumentSourceFile"), optIntProp(p, "argumentSourceStartLine"), optIntProp(p, "argumentSourceEndLine"),
				f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
			); err != nil {
				return err
			}
			// Direct parameter-to-parameter forwarding row
			if p["argumentSymbolKind"] == "parameter" && f.SourceSymbol != nil && p["argumentSymbol"] != "" && p["parameterName"] != "" {
				srcParamSym := propOr(p, "sourceParameterSymbol", *f.SourceSymbol+"("+p["argumentSymbol"]+")")
				tgtParamSym := propOr(p, "targetParameterSymbol", *f.TargetSymbol+"("+p["parameterName"]+")")
				_, err := tx.Exec(
					`insert or ignore into parameter_forward_edges
					 (fact_id, scan_id, repo, commit_sha, evidence_tier, rule_id, source_method_symbol, source_parameter_symbol, source_node_key,
					  target_method_symbol, target_parameter_name, target_parameter_type, target_parameter_symbol, target_node_key,
					  target_assembly_name, target_assembly_version, file_path, start_line, end_line)
					 values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
					f.FactID, f.ScanID, f.Repo, f.CommitSHA, f.EvidenceTier, f.RuleID,
					*f.SourceSymbol, srcParamSym, srcParamSym,
					*f.TargetSymbol, p["parameterName"], optProp(p, "parameterType"), tgtParamSym, tgtParamSym,
					optProp(p, "calleeAssemblyName"), optProp(p, "calleeAssemblyVersion"),
					f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
				)
				return err
			}
		}
	case model.FactLocalAlias:
		if f.TargetSymbol != nil {
			_, err := tx.Exec(
				`insert or ignore into local_aliases
				 (fact_id, scan_id, repo, commit_sha, evidence_tier, rule_id, containing_symbol, alias_symbol, alias_symbol_kind, alias_type,
				  origin_symbol, origin_symbol_kind, origin_type, file_path, start_line, end_line)
				 values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
				f.FactID, f.ScanID, f.Repo, f.CommitSHA, f.EvidenceTier, f.RuleID,
				nullStr(f.SourceSymbol), *f.TargetSymbol, optProp(p, "aliasSymbolKind"), optProp(p, "aliasType"),
				propOr(p, "originSymbol", "unknown"), optProp(p, "originSymbolKind"), optProp(p, "originType"),
				f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
			)
			return err
		}
	case model.FactFieldAlias:
		if f.TargetSymbol != nil {
			_, err := tx.Exec(
				`insert or ignore into field_aliases
				 (fact_id, scan_id, repo, commit_sha, evidence_tier, rule_id, containing_symbol, field_symbol, field_symbol_kind, field_type,
				  origin_symbol, origin_symbol_kind, origin_type, file_path, start_line, end_line)
				 values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
				f.FactID, f.ScanID, f.Repo, f.CommitSHA, f.EvidenceTier, f.RuleID,
				nullStr(f.SourceSymbol), propOr(p, "fieldSymbol", *f.TargetSymbol), optProp(p, "fieldSymbolKind"), optProp(p, "fieldType"),
				propOr(p, "originSymbol", "unknown"), optProp(p, "originSymbolKind"), optProp(p, "originType"),
				f.Evidence.FilePath, f.Evidence.StartLine, f.Evidence.EndLine,
			)
			return err
		}
	}
	return nil
}

// RenderReport produces a deterministic Markdown summary report without timestamps or local paths.
func RenderReport(manifest model.ScanManifest, facts []model.CodeFact) string {
	byType := make(map[string]int)
	byTier := make(map[string]int)
	byRule := make(map[string]int)
	var sqlPatterns []model.CodeFact
	for _, f := range facts {
		byType[f.FactType]++
		byTier[f.EvidenceTier]++
		byRule[f.RuleID]++
		if f.FactType == model.FactQueryPatternDetected && f.Properties["sqlSourceKind"] != "" {
			sqlPatterns = append(sqlPatterns, f)
		}
	}

	var b strings.Builder
	b.WriteString("# TraceMap Go Scan Report\n\n")
	fmt.Fprintf(&b, "- Repo: `%s`\n", manifest.RepoName)
	fmt.Fprintf(&b, "- Commit SHA: `%s`\n", manifest.CommitSHA)
	fmt.Fprintf(&b, "- Scanner: `%s`\n", manifest.ScannerVersion)
	fmt.Fprintf(&b, "- Analysis level: `%s`\n", manifest.AnalysisLevel)
	fmt.Fprintf(&b, "- Build status: `%s`\n", manifest.BuildStatus)
	fmt.Fprintf(&b, "- Source snapshot digest: `%s`\n\n", manifest.SourceSnapshotDigest)

	b.WriteString("## Fact Counts\n\n| Fact type | Count |\n| --- | ---: |\n")
	for _, k := range sortedKeys(byType) {
		fmt.Fprintf(&b, "| `%s` | %d |\n", k, byType[k])
	}

	b.WriteString("\n## Evidence Tiers\n\n| Tier | Count |\n| --- | ---: |\n")
	for _, k := range sortedKeys(byTier) {
		fmt.Fprintf(&b, "| `%s` | %d |\n", k, byTier[k])
	}

	b.WriteString("\n## Rules\n\n| Rule | Count |\n| --- | ---: |\n")
	for _, k := range sortedKeys(byRule) {
		fmt.Fprintf(&b, "| `%s` | %d |\n", k, byRule[k])
	}

	b.WriteString("\n## Query Patterns\n\n")
	b.WriteString("- SQL query-pattern rows are static shape evidence only; they do not prove runtime execution, database schema existence, dialect validity, generated SQL equivalence, or branch feasibility.\n\n")
	if len(sqlPatterns) == 0 {
		b.WriteString("- None found.\n")
	} else {
		for _, f := range sqlPatterns {
			op := propOr(f.Properties, "operationName", "unknown")
			tbl := propOr(f.Properties, "tableName", propOr(f.Properties, "tableNames", "unknown"))
			cols := propOr(f.Properties, "columnNames", "none")
			src := propOr(f.Properties, "sqlSourceKind", "unknown")
			shape := propOr(f.Properties, "queryShapeHash", "n/a")
			fmt.Fprintf(&b, "- `%s` on `%s` columns `%s` source `%s` shape `%s` (%s) at `%s:%d`\n",
				op, tbl, cols, src, shape, f.EvidenceTier, f.Evidence.FilePath, f.Evidence.StartLine)
		}
	}

	b.WriteString("\n## Known Gaps\n\n")
	if len(manifest.KnownGaps) == 0 {
		b.WriteString("- None recorded.\n")
	} else {
		for _, g := range manifest.KnownGaps {
			fmt.Fprintf(&b, "- %s\n", g)
		}
	}

	b.WriteString("\n## Go Adapter Limitations\n\n")
	b.WriteString("- Offline static analysis only: target Go code is never compiled into binaries or executed, and external modules are never downloaded.\n")
	b.WriteString("- Interface dispatch, reflection, cgo, build-constrained excluded files, generated code, and dynamic HTTP/SQL/gRPC/message targets remain explicit Tier4Unknown gaps.\n")
	b.WriteString("- Raw source snippets, DSNs/connection strings, credentials, and configuration values are omitted by default.\n")
	b.WriteString("- Static evidence does not prove runtime reachability, live endpoint behavior, database execution, broker delivery, deployment, or change impact without a reducer.\n")
	return b.String()
}

func sortedKeys(m map[string]int) []string {
	keys := make([]string, 0, len(m))
	for k := range m {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	return keys
}

func nullStr(p *string) any {
	if p == nil {
		return nil
	}
	return *p
}

func optProp(p map[string]string, k string) any {
	if v, ok := p[k]; ok && strings.TrimSpace(v) != "" {
		return v
	}
	return nil
}

func optIntProp(p map[string]string, k string) any {
	if v, ok := p[k]; ok && strings.TrimSpace(v) != "" {
		if n, err := strconv.Atoi(v); err == nil {
			return n
		}
	}
	return nil
}

func propOr(p map[string]string, k, fallback string) string {
	if v, ok := p[k]; ok && strings.TrimSpace(v) != "" {
		return v
	}
	return fallback
}
