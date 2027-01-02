import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { expect, it } from "vitest";
import { exportIndex } from "../src/export/IndexExporter";
import { scan } from "../src/scan/ScanEngine";

it.each(["ts", "js"])("retains physical %s call witnesses across scan and export", async ext => {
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
    for (const nl of ["\n", "\r\n"]) {
      const source = [
        "export function one(x = 0) { return x; }",
        "export function check() {",
        "  one(); one();",
        "  one();",
        "  one();",
        "  one(1); one(2);",
        "  one(one());",
        "  one().toString();",
        "  one(", "    1);",
        '  const label = "é😀";\tone();',
        "  const callback = () => one();",
        "}"
      ].join(nl);
      fs.writeFileSync(path.join(repoPath, file), source);
      git("add", ".");
      git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "--allow-empty", "-qm", "fixture");
      const run = (name: string, semantic = true) => scan({
        repoPath, outputPath: path.join(root, name + nl.length), projectPaths: [], includeGlobs: [],
        excludeGlobs: [], maxFileByteSize: 1024 * 1024, semantic
      });
      const result = await run("first");
      const calls = result.facts.filter(f => ["CallEdge", "MethodInvoked", "InvocationName"].includes(f.factType));
      const expected = ["one()", "one()", "one()", "one()", "one(1)", "one(2)", "one(one())", "one()",
        "one().toString()", "one()", "one(" + nl + "    1)", "one()", "one()"];
      const tiers = ext === "ts" ? ["Tier1Semantic", "Tier3SyntaxOrTextual"] : ["Tier1Semantic"];
      expect(calls).toHaveLength(expected.length * 2 * tiers.length);
      expect(new Set(calls.map(f => f.properties.occurrenceId)).size).toBe(expected.length);
      for (const tier of tiers) {
        const edges = calls.filter(f => f.factType === "CallEdge" && f.evidenceTier === tier);
        expect(edges.map(f => {
          const start = Number(f.properties.startUtf16);
          return source.slice(start, start + Number(f.properties.lengthUtf16));
        }).sort()).toEqual([...expected].sort());
      }
      const indexPath = path.join(root, "first" + nl.length, "index.sqlite");
      const outputPath = path.join(root, "edges.json");
      await exportIndex({ indexPath, outputPath, format: "json" });
      const exported = JSON.parse(fs.readFileSync(outputPath, "utf8")).callEdges;
      const graph = path.join(root, "graph.mmd");
      await exportIndex({ indexPath, outputPath: graph, format: "mermaid" });
      const text = fs.readFileSync(graph, "utf8");
      for (const edge of calls.filter(f => f.factType === "CallEdge")) {
        expect(exported).toContainEqual(expect.objectContaining({ factId: edge.factId, occurrenceId: edge.properties.occurrenceId }));
        expect(text).toContain(edge.factId);
      }
      expect((await run("repeat")).facts).toEqual(result.facts);
      fs.writeFileSync(path.join(repoPath, file), "import { missing } from './absent';\nmissing(); missing();\nconst x = ;");
      const partial = await run("broken");
      expect(partial.manifest.buildStatus).not.toBe("Succeeded");
      if (ext === "ts") {
        const fallback = await run("fallback", false);
        const edges = fallback.facts.filter(f => f.factType === "CallEdge");
        expect(edges).toHaveLength(2);
        expect(edges.every(f => f.evidenceTier === "Tier3SyntaxOrTextual")).toBe(true);
      }
    }
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
}, 60000);
