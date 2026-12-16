import { compilerText } from "../src/symbols/CompilerText";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { expect, it } from "vitest";
import { scan } from "../src/scan/ScanEngine";


it("keeps dynamic imports portable and distinct across checkout roots", async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-portable-"));
  try {
    const runs = [];
    for (const checkout of ["one", "two"]) {
      const repoPath = path.join(root, checkout, "repo");
      fs.mkdirSync(repoPath, { recursive: true });
      const git = (...args: string[]) => execFileSync("git", args, { cwd: repoPath });
      if (checkout === "one") {
        fs.writeFileSync(path.join(repoPath, "tsconfig.json"), '{"compilerOptions":{"target":"es2022","module":"esnext"}}');
        for (const dir of ["a", "b"]) {
          fs.mkdirSync(path.join(repoPath, dir));
          fs.writeFileSync(path.join(repoPath, dir, "lib.ts"), "export function work() {}");
        }
        fs.writeFileSync(path.join(repoPath, "main.ts"), 'import("./a/lib").then(c => c.work()); import("./b/lib").then(c => c.work());');
        git("init", "-q");
        git("add", ".");
        git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
      } else {
        git("clone", "-q", path.join(root, "one", "repo"), ".");
      }
      const outputPath = path.join(root, checkout, "out");
      const { facts } = await scan({ repoPath, outputPath, projectPaths: [], includeGlobs: [],
        excludeGlobs: [], maxFileByteSize: 1024 * 1024, semantic: true });
      const symbols = facts.filter(f => f.evidenceTier === "Tier1Semantic").map(f => f.properties);
      expect(JSON.stringify(symbols)).toContain("a/lib");
      expect(JSON.stringify(symbols)).toContain("b/lib");
      runs.push(symbols);
      for (const file of ["facts.ndjson", "index.sqlite", "report.md"]) {
        expect(fs.readFileSync(path.join(outputPath, file)).includes(path.basename(root))).toBe(false);
      }
    }
    expect(runs[0]).toEqual(runs[1]);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

it("projects external and truncated checker paths without publishing roots", () => {
  expect(compilerText("/project", 'typeof import("/elsewhere/secret")')).toBe('typeof import("<external-module>")');
  expect(compilerText("/project", '"C:/elsewhere/secret...')).toBe('"<external-module>');
});
