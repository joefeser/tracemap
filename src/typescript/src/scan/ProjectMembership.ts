import path from "node:path";
import { LoadedProject } from "../extractors/TypeScriptProjectLoader";
import { createEvidence, createFact } from "../facts/FactFactory";
import { CodeFact, EvidenceTiers, FactTypes, FileInventoryItem, ScanManifest } from "../facts/Models";
import { RuleIds, ScannerVersions } from "../facts/RuleIds";

// Preserve every observed owner. A file absent from all loaded programs gets
// one scan-scoped row, never a speculative file × project cross product.
export function* projectMembership(manifest: ScanManifest, inventory: readonly FileInventoryItem[],
  projects: readonly LoadedProject[], semantic: boolean, loadFailed: boolean): Generator<CodeFact> {
  const sources = new Map(inventory.filter(item => /\.[tj]sx?$/.test(item.relativePath) && item.kind !== "drizzle-config")
    .map(item => [path.resolve(item.absolutePath), item]));
  const visited = new Set<string>();
  function row(file: string, projectPath: string | null, membership: string, analysis: string, reason: string) {
    return createFact(manifest, FactTypes.CompilationMembership, RuleIds.TypeScriptMembership,
      membership === "unknown" ? EvidenceTiers.Tier4Unknown : EvidenceTiers.Tier2Structural,
      createEvidence(file, 1, 1, "typescript-project", ScannerVersions.TypeScriptProjectExtractor),
      { projectPath, properties: { membership, analysis, reason } });
  }
  for (const project of projects) {
    const roots = new Set(project.parsed.fileNames.map(file => path.resolve(file)));
    for (const source of project.sourceFiles) {
      const file = path.resolve(source.fileName);
      const item = sources.get(file);
      if (!item) continue;
      visited.add(file);
      yield row(item.relativePath, project.projectPath, "included", "checker-visited",
        roots.has(file) ? "project-root" : "program-dependency");
    }
  }
  const absentReason = !semantic ? "semantic-disabled"
    : loadFailed ? "project-load-failed"
    : projects.length === 0 ? "no-loaded-project"
    : projects.some(p => p.configFailed || p.skippedFiles.size > 0) ? "incomplete-program"
    : "outside-loaded-programs";
  for (const [file, item] of sources) {
    if (visited.has(file)) continue;
    const reason = item.skipped ? "file-size-limit" : absentReason;
    const fallback = !item.skipped && /\.tsx?$/.test(file);
    yield row(item.relativePath, null, reason === "outside-loaded-programs" ? "excluded" : "unknown",
      fallback ? "syntax-only" : "omitted", reason);
  }
}
