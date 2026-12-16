import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { expect, it } from "vitest";
import { scan } from "../src/scan/ScanEngine";

it.each(["ts", "js"])("distinguishes %s aliases from resolved call targets", async ext => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-import-"));
  const repoPath = path.join(root, "repo");
  fs.mkdirSync(repoPath);
  try {
    fs.writeFileSync(path.join(repoPath, "tsconfig.json"), JSON.stringify({
      compilerOptions: { allowJs: true, checkJs: true, noEmit: true }
    }));
    fs.writeFileSync(path.join(repoPath, "lib." + ext), ext === "ts"
      ? "export function ok(value: any) { return value; }"
      : "/** @param {any} value */ export function ok(value) { return value; }");
    fs.writeFileSync(path.join(repoPath, "main." + ext), [
      'import {missing as alias} from "./absent";',
      'import {ok} from "./lib";',
      'alias(); alias();',
      'ok(1); ok(2);'
    ].join("\n"));
    const git = (...args: string[]) => execFileSync("git", args, { cwd: repoPath });
    git("init", "-q");
    git("add", ".");
    git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
    const outputPath = path.join(root, "out");
    const { facts, manifest } = await scan({ repoPath, outputPath, projectPaths: [], includeGlobs: [],
      excludeGlobs: [], maxFileByteSize: 1024 * 1024, semantic: true });
    expect(manifest.buildStatus).toBe("FailedOrPartial");
    const calls = facts.filter(f => f.evidenceTier === "Tier1Semantic" && ["MethodInvoked", "CallEdge"].includes(f.factType));
    expect(calls.filter(f => f.evidence.startLine === 3)).toHaveLength(0);
    expect(calls.filter(f => f.evidence.startLine === 4)).toHaveLength(4);
    const gaps = facts.filter(f => f.properties.gapKind === "UnresolvedImportCall");
    expect(gaps).toHaveLength(2);
    expect(new Set(gaps.map(f => f.properties.occurrenceId)).size).toBe(2);
    expect(fs.readFileSync(path.join(outputPath, "report.md"), "utf8")).toContain("UnresolvedImportCall");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
