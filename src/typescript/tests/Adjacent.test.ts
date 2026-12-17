import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { expect, it } from "vitest";
import { scan } from "../src/scan/ScanEngine";

it.each(["ts", "js"])("retains physical %s secondary witnesses and callback argument parents", async ext => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-adj-"));
  const repoPath = path.join(root, "repo");
  fs.mkdirSync(repoPath);
  try {
    const git = (...args: string[]) => execFileSync("git", args, { cwd: repoPath });
    fs.writeFileSync(path.join(repoPath, "tsconfig.json"), JSON.stringify({
      compilerOptions: { allowJs: true, checkJs: true, noEmit: true }
    }));
    const operations = ["new Widget()", "x.value", "one(x)", 'document.addEventListener("click", () => one(x))'];
    const source = [
      "class Widget { value = 0 }", "function one(x = new Widget()) {}", "function test(x = new Widget()) {",
      ...operations.map(op => [op + "; " + op, op, op].join(";\r\n") + ";"), "}"
    ].join("\r\n");
    fs.writeFileSync(path.join(repoPath, "Check." + ext), source);
    git("init", "-q");
    git("add", ".");
    git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
    const result = await scan({ repoPath, outputPath: path.join(root, "out"), projectPaths: [],
      includeGlobs: [], excludeGlobs: [], maxFileByteSize: 1024 * 1024, semantic: true });
    const rows = (type: string, start: number, tier = "Tier1Semantic") => result.facts.filter(f =>
      f.factType === type && f.evidenceTier === tier && f.evidence.startLine >= start && f.evidence.startLine < start + 3);
    for (const [type, start] of [["ObjectCreated", 4], ["PropertyAccessed", 7], ["ArgumentPassed", 10]] as const) {
      const facts = rows(type, start);
      expect(facts).toHaveLength(4);
      expect(new Set(facts.map(f => f.properties.occurrenceId)).size).toBe(4);
      if (ext === "ts" && type !== "ArgumentPassed") {
        expect(rows(type === "PropertyAccessed" ? "MemberAccessName" : type, start, "Tier3SyntaxOrTextual")
          .map(f => f.properties.occurrenceId).sort()).toEqual(facts.map(f => f.properties.occurrenceId).sort());
      }
    }
    const callbacks = rows("ArgumentPassed", 13).filter(f => f.properties.argumentOrdinal === "1");
    const calls = rows("MethodInvoked", 13);
    expect(calls.filter(f => f.properties.methodName === "one")).toHaveLength(4);
    expect(new Set(callbacks.map(f => f.properties.occurrenceId)).size).toBe(4);
    expect(callbacks.map(f => f.properties.parentOccurrenceId).sort()).toEqual(
      calls.filter(f => f.properties.methodName === "addEventListener").map(f => f.properties.occurrenceId).sort());
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
