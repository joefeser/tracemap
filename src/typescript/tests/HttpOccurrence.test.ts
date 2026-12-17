import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { expect, it } from "vitest";
import { exportIndex } from "../src/export/IndexExporter";
import { scan } from "../src/scan/ScanEngine";

it.each(["ts", "js"])("preserves repeated %s HTTP sites independently of URL hash", async ext => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-sites-"));
  const repoPath = path.join(root, "repo");
  fs.mkdirSync(repoPath);
  try {
    const file = "Check." + ext;
    fs.writeFileSync(path.join(repoPath, "tsconfig.json"), JSON.stringify({
      compilerOptions: { allowJs: true, checkJs: true, noEmit: true }, include: [file]
    }));
    const git = (...args: string[]) => execFileSync("git", args, { cwd: repoPath });
    git("init", "-q");
    const call = 'fetch("https://example.invalid/test");';
    const source = ["export function check() {", call + call, call, call, "}"].join("\r\n");
    fs.writeFileSync(path.join(repoPath, file), source);
    git("add", ".");
    git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "--allow-empty", "-qm", "fixture");
    const result = await scan({
      repoPath, outputPath: path.join(root, "first"), projectPaths: [], includeGlobs: [],
      excludeGlobs: [], maxFileByteSize: 1024 * 1024, semantic: true
    });
    const http = result.facts.filter(f => f.factType === "HttpCallDetected");
    expect(http).toHaveLength(4);
    const ids = new Set(http.map(f => f.properties.occurrenceId));
    expect(ids.size).toBe(4);
    expect(ids).toEqual(new Set(result.facts.filter(f => f.factType === "CallEdge").map(f => f.properties.occurrenceId)));
    expect(new Set(http.map(f => f.properties.urlHash)).size).toBe(1);
    expect(JSON.stringify(http)).not.toContain("example.invalid");
    const outputPath = path.join(root, "report.json");
    await exportIndex({ indexPath: path.join(root, "first", "index.sqlite"), outputPath, format: "json" });
    const report = JSON.parse(fs.readFileSync(outputPath, "utf8"));
    expect(report.factsByType).toContainEqual({ name: "HttpCallDetected", count: 4 });
    expect(new Set(report.callEdges.map((e: { occurrenceId: string }) => e.occurrenceId))).toEqual(ids);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
