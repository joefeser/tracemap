import { compilerText, moduleName } from "../src/symbols/CompilerText";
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
        fs.writeFileSync(path.join(repoPath, "routes.ts"),
          'export function visit(route: "/users" | "/orders") {} visit("/users"); visit("/orders");');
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
      const args = symbols.filter(p => p.parameterName === "route");
      expect(args.map(p => p.argumentType).sort()).toEqual(['"/orders"', '"/users"']);
      for (const arg of args) expect(arg.parameterType).toBe('"/users" | "/orders"');
      expect(symbols.some(p => p.targetSymbolId?.includes('visit("/users" | "/orders")'))).toBe(true);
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
  expect(moduleName("/project", '"C:/elsewhere/secret...')).toBe('"<external-module>');
});

it("keeps UNC module identity within the same share and repository", () => {
  const root = String.raw`\\host\share\repo`;
  expect(compilerText(root, 'typeof import("//host/share/repo/a/lib")')).toBe('typeof import("./a/lib")');
  expect(compilerText(root, 'typeof import("//host/share/repo2/a")')).toBe('typeof import("<external-module>")');
  expect(compilerText(root, 'typeof import("//host/other/repo/a")')).toBe('typeof import("<external-module>")');
});

it.each([
  '`/${string}` | ',
  'f(`id-${string}`,typeof ',
  '`a${string} import("/users") ${number}` | ',
  '`a${`b${string}`}c${{ key: string }["key"]}` | ',
  '"import(\\"/users\\")" | '
])("projects only the real import after %s", prefix => {
  expect(compilerText("/project", prefix + 'import("/project/lib").Route'))
    .toBe(prefix + 'import("./lib").Route');
});

it("projects actual imports inside template substitutions and preserves template text", () => {
  const text = '`prefix${import("/project/id").Id} import("/literal") ${import("/project/name").Name}`';
  expect(compilerText("/project", text)).toBe(text.replaceAll("/project/", "./"));
});
