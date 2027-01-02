import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { expect, it } from "vitest";
import { scan } from "../src/scan/ScanEngine";

it.each(["ts", "js"])("distinguishes %s program inputs, excluded siblings and failed configs", async ext => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-projects-"));
  const repoPath = path.join(root, "repo");
  fs.mkdirSync(repoPath);
  try {
    const write = (file: string, text: string) => fs.writeFileSync(path.join(repoPath, file), text);
    const git = (...args: string[]) => execFileSync("git", args, { cwd: repoPath });
    git("init", "-q");
    const config = JSON.stringify({
      compilerOptions: { allowJs: true, checkJs: true, noEmit: true },
      include: ["Check." + ext], exclude: ["Excluded." + ext, "Imported." + ext]
    });
    write("tsconfig.json", config);
    write("Check." + ext, 'import { run } from "./Imported"; run();');
    const calls = "function one() {} export function run() { one(); one(); }";
    write("Imported." + ext, calls);
    write("Excluded." + ext, calls);
    const run = (name: string, semantic = true) => {
      git("add", ".");
      git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "--allow-empty", "-qm", name);
      return scan({ repoPath, outputPath: path.join(root, name), projectPaths: [], includeGlobs: [],
        excludeGlobs: [], maxFileByteSize: 1024 * 1024, semantic });
    };
    const first = await run("first");
    const member = (result: typeof first, name: string) => result.facts.find(f =>
      f.factType === "CompilationMembership" && f.evidence.filePath === name + "." + ext);
    const count = (name: string, kind: string) => first.facts.filter(f =>
      f.evidence.filePath === name + "." + ext && f.factType === kind).length;
    expect(count("Excluded", "InvocationName")).toBe(ext === "ts" ? 2 : 0);
    expect(count("Excluded", "MethodInvoked")).toBe(0);
    expect(first.manifest.buildStatus).toBe("FailedOrPartial");
    expect(first.facts.find(f => f.factType === "ProjectDeclared")?.properties)
      .toMatchObject({ diagnosticCount: "0", configFailed: "false" });
    expect(member(first, "Check")?.properties.reason).toBe("project-root");
    expect(member(first, "Imported")?.properties.reason).toBe("program-dependency");
    expect(count("Imported", "MethodInvoked")).toBe(2);
    expect(member(first, "Excluded")?.properties).toMatchObject({
      membership: "excluded", analysis: ext === "ts" ? "syntax-only" : "omitted", reason: "outside-loaded-programs"
    });
    expect(fs.readFileSync(path.join(root, "first/report.md"), "utf8")).toContain("Excluded." + ext);
    write("tsconfig.json", "{");
    const failed = await run("failed");
    expect(member(failed, "Excluded")?.properties.membership).toBe("unknown");
    expect(member(failed, "Excluded")?.evidenceTier).toBe("Tier4Unknown");
    const disabled = await run("disabled", false);
    expect(member(disabled, "Check")?.properties.reason).toBe("semantic-disabled");
    expect(disabled.manifest.buildStatus).toBe("NotRun");
    write("tsconfig.json", config);
    fs.unlinkSync(path.join(repoPath, "Excluded." + ext));
    fs.mkdirSync(path.join(repoPath, "another"));
    write("another/tsconfig.json", JSON.stringify({
      compilerOptions: { allowJs: true, checkJs: true, noEmit: true }, files: ["../Imported." + ext]
    }));
    const complete = await run("complete");
    const owners = complete.facts.filter(f => f.factType === "CompilationMembership" &&
      f.evidence.filePath === "Imported." + ext).map(f => f.projectPath).sort();
    expect(owners).toEqual(["another/tsconfig.json", "tsconfig.json"]);
    expect(fs.readFileSync(path.join(root, "complete/report.md"), "utf8")).toContain("| `checker-visited` | 2 |");
    expect(complete.manifest.buildStatus).toBe("Succeeded");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
