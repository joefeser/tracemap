import fs from "node:fs/promises";
import path from "node:path";
import { CodeFact, EvidenceTiers, FactTypes, FileInventoryItem, ScanManifest, ScanOptions, ScanResult } from "../facts/Models";
import { createEvidence, createFact } from "../facts/FactFactory";
import { RuleIds, ScannerVersions } from "../facts/RuleIds";
import { collectFileInventory } from "./FileInventory";
import { getGitMetadata } from "./GitMetadataProvider";
import { projectMembership } from "./ProjectMembership";
import { AnalysisGapCollector } from "./AnalysisGapCollector";
import { aggregateDiagnostics } from "./DiagnosticAggregator";
import { extractPackageFacts } from "../extractors/PackageJsonExtractor";
import { extractConfigFacts } from "../extractors/ConfigExtractor";
import { declarativeConfigSnapshotProjection, extractDeclarativeDatabaseSettingsFacts } from "../extractors/DeclarativeDatabaseSettingsExtractor";
import { LoadedProjectSet, loadTypeScriptProjects } from "../extractors/TypeScriptProjectLoader";
import { extractSyntaxFacts } from "../extractors/TypeScriptSyntaxExtractor";
import { extractSemanticFacts } from "../extractors/TypeScriptSemanticExtractor";
import { extractIntegrationFacts } from "../extractors/IntegrationExtractor";
import { extractAngularTemplateFacts } from "../extractors/AngularTemplateBindingExtractor";
import { extractBase44Facts } from "../extractors/Base44EvidenceExtractor";
import { writeFactsJsonl } from "../storage/JsonlFactWriter";
import { writeManifest } from "../storage/ManifestWriter";
import { writeSqliteIndex } from "../storage/SqliteIndexWriter";
import { writeMarkdownReport } from "../reporting/MarkdownReportWriter";
import { hash, hashBytes } from "../util/Hash";
import { isUnderPath } from "../util/Paths";

type ScanTestHooks = {
  afterInventoryCapture?: () => void | Promise<void>;
  afterProjectLoad?: () => void | Promise<void>;
  beforeSnapshotVerification?: () => void | Promise<void>;
  afterManifestWrite?: () => void | Promise<void>;
};

type SnapshotFileToken = {
  byteLength: number;
  digest: string;
  text: string;
};

type CapturedInventoryFiles = {
  tokens: ReadonlyMap<string, SnapshotFileToken>;
  contents: ReadonlyMap<string, string>;
};

const requiredOutputArtifacts = ["scan-manifest.json", "facts.ndjson", "index.sqlite", "report.md", "logs/analyzer.log"] as const;

export async function scan(options: ScanOptions, testHooks: ScanTestHooks = {}): Promise<ScanResult> {
  const repoPath = path.resolve(options.repoPath);
  const outputPath = path.resolve(options.outputPath);
  await ensureRepo(repoPath);
  ensureSafeOutputPath(repoPath, outputPath);
  await ensureReplaceableOutputPath(outputPath);

  const git = await getGitMetadata(repoPath);
  if (git.commitSha === "unknown") {
    throw new Error("TraceMap TypeScript scan requires git commit SHA. Run inside a git checkout with at least one commit.");
  }
  const inventory = await collectFileInventory(options);
  const initialFileTokens = await captureInventoryFileTokens(inventory);
  await testHooks.afterInventoryCapture?.();
  const projectSet = options.semantic
    ? await loadProjectsWithFallback(repoPath, options, inventory, initialFileTokens.contents)
    : { projects: [], compilerInputTokens: [], loadErrorHash: null };
  const projects = projectSet.projects;
  await testHooks.afterProjectLoad?.();
  const sourceSnapshotDigest = await createSourceSnapshotDigest(inventory, projectSet.compilerInputTokens, initialFileTokens.tokens);
  const manifest: ScanManifest = {
    scanId: createScanId(git, sourceSnapshotDigest, options),
    repoName: git.repoName,
    remoteUrl: git.remoteUrl,
    branch: git.branch,
    commitSha: git.commitSha,
    scannerVersion: ScannerVersions.TraceMapTypeScript,
    scannedAt: new Date().toISOString(),
    analysisLevel: "Level3SyntaxAnalysis",
    buildStatus: "NotRun",
    solutions: [],
    projects: [],
    targetFrameworks: [],
    knownGaps: [...git.knownGaps],
    scanRootRelativePath: git.gitRootPath ? normalizeManifestPath(path.relative(await fs.realpath(git.gitRootPath), await fs.realpath(repoPath))) : ".",
    scanRootPathHash: hash(repoPath),
    gitRootHash: git.gitRootPath ? hash(path.resolve(git.gitRootPath)) : null,
    sourceSnapshotDigest
  };
  const gapCollector = new AnalysisGapCollector();
  if (projectSet.loadErrorHash) {
    gapCollector.add(manifest, "project-load", "Semantic project loading failed; syntax and non-code extraction continued.", ".", 1, {
      errorHash: projectSet.loadErrorHash
    });
  }
  for (const gitGap of git.knownGaps) {
    gapCollector.add(manifest, "git-metadata", gitGap);
  }

  const facts: CodeFact[] = [];
  facts.push(...inventoryFacts(manifest, inventory));
  for (const skipped of inventory.filter((item) => item.skipped)) {
    gapCollector.add(
      manifest,
      "file-size-limit",
      "File exceeded max byte-size threshold.",
      skipped.relativePath,
      1,
      isSecretBearingDeclarativeConfigKind(skipped.kind)
        ? { sizeBytesRedacted: "true" }
        : { sizeBytes: skipped.sizeBytes }
    );
  }
  facts.push(...await extractPackageFacts(manifest, repoPath, inventory, gapCollector));
  facts.push(...await extractConfigFacts(manifest, inventory));
  facts.push(...await extractDeclarativeDatabaseSettingsFacts(manifest, repoPath, inventory, facts, gapCollector));
  facts.push(...await extractBase44Facts(manifest, inventory));

  manifest.projects = projects.map((project) => project.projectPath).sort();
  manifest.targetFrameworks = [...new Set(projects.map((project) => String(project.parsed.options.target ? project.parsed.options.target : "default")))].sort();
  if (options.semantic && projects.length === 0 && !projectSet.loadErrorHash) {
    gapCollector.add(manifest, "project-load", "No project was loaded. TypeScript syntax fallback only.");
  }
  for (const project of projects) {
    facts.push(projectFact(manifest, project.projectPath, project.diagnostics.length, project.configFailed));
    for (const diagnostic of aggregateDiagnostics(project.diagnostics, repoPath)) {
      gapCollector.add(manifest, diagnostic.category, `TypeScript diagnostic ${diagnostic.code}`, diagnostic.filePath, diagnostic.startLine, {
        diagnosticCode: diagnostic.code,
        count: diagnostic.count,
        messageHash: diagnostic.messageHash
      });
    }
    for (const skipped of [...project.skippedFiles].filter((file) => path.resolve(file).startsWith(repoPath))) {
      gapCollector.add(manifest, "file-size-limit", "Compiler host skipped oversized file.", path.relative(repoPath, skipped).replaceAll("\\", "/"));
    }
  }

  for (const row of projectMembership(manifest, inventory, projects, options.semantic, !!projectSet.loadErrorHash)) {
    facts.push(row);
    if (row.properties.membership !== "included" && options.semantic && row.properties.reason !== "file-size-limit") {
      gapCollector.add(manifest, "SourceOutsideProgram", "Inventoried source lacked semantic analysis.",
        row.evidence.filePath, 1, { reason: row.properties.reason, analysis: row.properties.analysis });
    }
  }
  facts.push(...await extractSyntaxFacts(manifest, inventory));
  facts.push(...await extractAngularTemplateFacts(manifest, inventory));
  if (options.semantic && projects.length > 0) {
    const semantic = await extractSemanticFacts(repoPath, manifest, projects);
    if (semantic.some(f => f.ruleId === RuleIds.TypeScriptImportCallGap)) {
      gapCollector.record("UnresolvedImportCall", "An imported call lacks a resolved target or call signature.");
    }
    facts.push(...semantic);
    facts.push(...extractIntegrationFacts(repoPath, manifest, projects));
  }

  facts.push(...gapCollector.facts());
  manifest.knownGaps = [...new Set([...manifest.knownGaps, ...gapCollector.messages()])].sort();
  const fullSemantic = options.semantic && projects.length > 0 && manifest.commitSha !== "unknown" && manifest.knownGaps.length === 0;
  manifest.analysisLevel = fullSemantic ? "Level1SemanticAnalysis" : options.semantic && projects.length > 0 ? "Level1SemanticAnalysisReduced" : "Level3SyntaxAnalysis";
  manifest.buildStatus = fullSemantic ? "Succeeded" : options.semantic && projects.length > 0 ? "FailedOrPartial" : "NotRun";

  const result: ScanResult = { manifest, facts: dedupeFacts(facts), inventory };
  await testHooks.beforeSnapshotVerification?.();
  const verifiedInventory = await collectFileInventory(options);
  const verifiedProjectSet = options.semantic
    ? await loadProjectsWithFallback(repoPath, options, verifiedInventory)
    : { projects: [], compilerInputTokens: [], loadErrorHash: null };
  if (await createSourceSnapshotDigest(verifiedInventory, verifiedProjectSet.compilerInputTokens) !== sourceSnapshotDigest) {
    throw new Error("SourceSnapshotChangedDuringScan");
  }
  await writeOutputTransaction(outputPath, async (stagingPath) => {
    await fs.mkdir(path.join(stagingPath, "logs"), { recursive: true });
    await writeManifest(path.join(stagingPath, "scan-manifest.json"), result.manifest);
    await testHooks.afterManifestWrite?.();
    await writeFactsJsonl(path.join(stagingPath, "facts.ndjson"), result.facts);
    await writeSqliteIndex(path.join(stagingPath, "index.sqlite"), result.manifest, result.facts);
    await writeMarkdownReport(path.join(stagingPath, "report.md"), result);
    await fs.writeFile(path.join(stagingPath, "logs", "analyzer.log"), analyzerLog(result), "utf8");
  });
  return result;
}

async function loadProjectsWithFallback(
  repoPath: string,
  options: ScanOptions,
  inventory: readonly FileInventoryItem[],
  capturedFileContents: ReadonlyMap<string, string> = new Map()
): Promise<LoadedProjectSet & { loadErrorHash: string | null }> {
  try {
    return { ...(await loadTypeScriptProjects(repoPath, options, inventory, capturedFileContents)), loadErrorHash: null };
  } catch (error) {
    const message = error instanceof Error ? `${error.name}:${error.message}` : "unknown-project-load-error";
    return { projects: [], compilerInputTokens: [], loadErrorHash: hash(message, 16) };
  }
}

async function writeOutputTransaction(outputPath: string, write: (stagingPath: string) => Promise<void>): Promise<void> {
  const parent = path.dirname(outputPath);
  await fs.mkdir(parent, { recursive: true });
  const stagingPath = await fs.mkdtemp(path.join(parent, `.tracemap-${path.basename(outputPath)}-`));
  const previousPath = `${stagingPath}.previous`;
  let previousMoved = false;
  try {
    await write(stagingPath);
    try {
      await fs.rename(outputPath, previousPath);
      previousMoved = true;
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code !== "ENOENT") {
        throw error;
      }
    }
    try {
      await fs.rename(stagingPath, outputPath);
    } catch (error) {
      if (previousMoved) {
        await fs.rename(previousPath, outputPath);
        previousMoved = false;
      }
      throw error;
    }
    if (previousMoved) {
      await fs.rm(previousPath, { recursive: true, force: true }).catch(() => undefined);
      previousMoved = false;
    }
  } finally {
    await fs.rm(stagingPath, { recursive: true, force: true });
  }
}

function normalizeManifestPath(value: string): string {
  return !value || value === "." ? "." : value.replaceAll("\\", "/");
}

async function createSourceSnapshotDigest(
  inventory: readonly { relativePath: string; absolutePath: string; kind: string; sizeBytes: number; skipped: boolean }[],
  compilerInputTokens: readonly string[],
  fileTokens?: ReadonlyMap<string, SnapshotFileToken>
): Promise<string> {
  const segments: string[] = ["scan-truth-source-snapshot/v2\0"];
  for (const item of [...inventory].sort((left, right) => left.relativePath < right.relativePath ? -1 : left.relativePath > right.relativePath ? 1 : 0)) {
    if (item.skipped) {
      if (isSecretBearingDeclarativeConfigKind(item.kind)) {
        segments.push(`${item.relativePath}\0${item.kind}\0skipped-before-analysis\0`);
      } else {
        segments.push(`${item.relativePath}\0${item.kind}\0${item.sizeBytes}\0skipped-before-analysis\0`);
      }
    } else if (isSecretBearingDeclarativeConfigKind(item.kind)) {
      const token = fileTokens?.get(path.resolve(item.absolutePath));
      const text = token ? token.text : await fs.readFile(item.absolutePath, "utf8");
      const safeProjection = declarativeConfigSnapshotProjection(item.kind, item.relativePath, text);
      segments.push(`${item.relativePath}\0${item.kind}\0secret-safe-projection\0${hashBytes(Buffer.from(safeProjection, "utf8"))}\0`);
    } else {
      const token = fileTokens?.get(path.resolve(item.absolutePath));
      if (token) {
        segments.push(`${item.relativePath}\0${item.kind}\0${token.byteLength}\0${token.digest}\0`);
      } else {
        const content = await fs.readFile(item.absolutePath);
        segments.push(`${item.relativePath}\0${item.kind}\0${content.byteLength}\0${hashBytes(content)}\0`);
      }
    }
  }
  segments.push("compiler-inputs\0", ...compilerInputTokens);
  return hashBytes(Buffer.from(segments.join(""), "utf8"));
}

function isSecretBearingDeclarativeConfigKind(kind: string): kind is "prisma-schema" | "drizzle-config" {
  return kind === "prisma-schema" || kind === "drizzle-config";
}

async function captureInventoryFileTokens(
  inventory: readonly { absolutePath: string; skipped: boolean }[]
): Promise<CapturedInventoryFiles> {
  const tokens = new Map<string, SnapshotFileToken>();
  const contents = new Map<string, string>();
  for (const item of inventory) {
    if (item.skipped) continue;
    const content = await fs.readFile(item.absolutePath);
    const normalizedPath = path.resolve(item.absolutePath);
    const text = content.toString("utf8");
    tokens.set(normalizedPath, { byteLength: content.byteLength, digest: hashBytes(content), text });
    contents.set(normalizedPath, text);
  }
  return { tokens, contents };
}

function createScanId(
  git: { repoName: string; remoteUrl: string | null; commitSha: string },
  sourceSnapshotDigest: string,
  options: ScanOptions
): string {
  const repoIdentity = git.remoteUrl && git.remoteUrl.trim().length > 0 ? git.remoteUrl : git.repoName;
  const optionSignature = JSON.stringify({
    excludeGlobs: [...options.excludeGlobs].sort(),
    includeGlobs: [...options.includeGlobs].sort(),
    maxFileByteSize: options.maxFileByteSize,
    projectPaths: [...options.projectPaths].sort(),
    scannerVersion: ScannerVersions.TraceMapTypeScript,
    semantic: options.semantic
  });
  return `scan-${hash(`${repoIdentity}|${git.commitSha}|${sourceSnapshotDigest}|${optionSignature}`, 20)}`;
}

function ensureSafeOutputPath(repoPath: string, outputPath: string): void {
  const parsed = path.parse(outputPath);
  if (outputPath === parsed.root) {
    throw new Error(`Unsafe output path: ${outputPath}. Choose a dedicated TraceMap output directory.`);
  }
  if (outputPath === repoPath || isUnderPath(repoPath, outputPath)) {
    throw new Error(`Unsafe output path: ${outputPath}. Output cannot be the repository root or an ancestor of it.`);
  }
}

async function ensureReplaceableOutputPath(outputPath: string): Promise<void> {
  try {
    const stat = await fs.stat(outputPath);
    if (!stat.isDirectory()) {
      throw new Error(`Output artifact set is not replaceable: ${outputPath}`);
    }
    const entries = await fs.readdir(outputPath, { withFileTypes: true });
    if (entries.length === 0) {
      return;
    }
    const complete = await Promise.all(requiredOutputArtifacts.map(async (relative) => {
      try {
        return (await fs.stat(path.join(outputPath, relative))).isFile();
      } catch {
        return false;
      }
    }));
    const allowedRootEntries = new Set([
      "scan-manifest.json",
      "facts.ndjson",
      "index.sqlite",
      "report.md",
      "logs",
      "base44-evidence.json",
      "base44-evidence.md",
      "base44-evidence.html"
    ]);
    const rootOwned = entries.every((entry) => allowedRootEntries.has(entry.name));
    const logEntries = await fs.readdir(path.join(outputPath, "logs"), { withFileTypes: true }).catch(() => []);
    const logsOwned = logEntries.length === 1 && logEntries[0].isFile() && logEntries[0].name === "analyzer.log";
    if (!complete.every(Boolean) || !rootOwned || !logsOwned) {
      throw new Error(`Output artifact set is not replaceable: ${outputPath}`);
    }
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === "ENOENT") {
      return;
    }
    throw error;
  }
}

function inventoryFacts(manifest: ScanManifest, inventory: readonly { relativePath: string; kind: string; sizeBytes: number; skipped: boolean }[]): CodeFact[] {
  return inventory.map((item) =>
    createFact(
      manifest,
      FactTypes.FileInventoried,
      RuleIds.FileInventory,
      EvidenceTiers.Tier2Structural,
      createEvidence(item.relativePath, 1, 1, "file-inventory", ScannerVersions.FileInventoryExtractor),
      {
        targetSymbol: item.relativePath,
        properties: {
          name: path.basename(item.relativePath),
          fileKind: item.kind,
          ...(isSecretBearingDeclarativeConfigKind(item.kind)
            ? { sizeBytesRedacted: "true" }
            : { sizeBytes: item.sizeBytes }),
          skipped: item.skipped
        }
      }
    )
  );
}

function projectFact(manifest: ScanManifest, projectPath: string, diagnosticCount: number, configFailed: boolean): CodeFact {
  return createFact(
    manifest,
    FactTypes.ProjectDeclared,
    RuleIds.TypeScriptProject,
    EvidenceTiers.Tier2Structural,
    createEvidence(projectPath, 1, 1, "typescript-project", ScannerVersions.TypeScriptProjectExtractor),
    { targetSymbol: projectPath, properties: { name: projectPath, projectPath, projectKind: "tsconfig", diagnosticCount, configFailed } }
  );
}

function dedupeFacts(facts: CodeFact[]): CodeFact[] {
  const byId = new Map<string, CodeFact>();
  for (const fact of facts) {
    byId.set(fact.factId, fact);
  }
  return [...byId.values()].sort((left, right) =>
    left.evidence.filePath.localeCompare(right.evidence.filePath)
    || left.evidence.startLine - right.evidence.startLine
    || left.factType.localeCompare(right.factType)
    || left.factId.localeCompare(right.factId)
  );
}

function analyzerLog(result: ScanResult): string {
  return [
    `TraceMap TypeScript scanner ${result.manifest.scannerVersion}`,
    `repo=${result.manifest.repoName}`,
    `commitSha=${result.manifest.commitSha}`,
    `analysisLevel=${result.manifest.analysisLevel}`,
    `buildStatus=${result.manifest.buildStatus}`,
    `files=${result.inventory.length}`,
    `facts=${result.facts.length}`,
    `knownGaps=${result.manifest.knownGaps.length}`,
    ""
  ].join("\n");
}

async function ensureRepo(repoPath: string): Promise<void> {
  const stat = await fs.stat(repoPath).catch(() => null);
  if (!stat?.isDirectory()) {
    throw new Error(`Repository path does not exist: ${repoPath}`);
  }
}
