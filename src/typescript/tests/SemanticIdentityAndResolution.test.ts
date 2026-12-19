import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import initSqlJs from "sql.js";
import ts from "typescript";
import { describe, expect, it } from "vitest";
import { FactTypes } from "../src/facts/Models";
import { scan } from "../src/scan/ScanEngine";
import { findSqlJsFile } from "../src/storage/SqliteIndexWriter";

function createTsFixtureRepo(root: string, name: string, files: Record<string, string>): string {
  const repoPath = path.join(root, name);
  fs.mkdirSync(repoPath, { recursive: true });
  fs.writeFileSync(
    path.join(repoPath, "package.json"),
    JSON.stringify({ name: "demo", version: "1.0.0", exports: { ".": "./src/index.ts" } }, null, 2)
  );
  fs.writeFileSync(
    path.join(repoPath, "tsconfig.json"),
    JSON.stringify(
      {
        compilerOptions: {
          target: "ES2022",
          module: "NodeNext",
          moduleResolution: "NodeNext",
          strict: true,
          noEmit: true,
          skipLibCheck: true
        },
        include: ["src/**/*.ts"]
      },
      null,
      2
    )
  );
  for (const [rel, content] of Object.entries(files)) {
    const filePath = path.join(repoPath, rel);
    fs.mkdirSync(path.dirname(filePath), { recursive: true });
    fs.writeFileSync(filePath, content, "utf8");
  }
  const git = (...args: string[]) => execFileSync("git", args, { cwd: repoPath });
  git("init", "-q");
  git("add", ".");
  git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
  return repoPath;
}

function runTsScan(repoPath: string, outputPath: string) {
  return scan({
    repoPath,
    outputPath,
    projectPaths: [],
    includeGlobs: [],
    excludeGlobs: [],
    maxFileByteSize: 1024 * 1024,
    semantic: true
  });
}

describe("TypeScript semantic identity, alias resolution, and overload binding", () => {
  it("TM-TS-1: qualifies member and nested symbol identities by enclosing type, namespace, and static/instance while keeping merges intact", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-ts1-"));
    try {
      const repoPath = createTsFixtureRepo(root, "repo", {
        "src/core.ts": [
          "export interface Readable { id: string; read(x: number): number; }",
          "export class Alpha implements Readable {",
          "  static id: string = 'alpha-static';",
          "  id: string = 'a';",
          "  static run(x: number): number { return x + 10; }",
          "  run(x: number): number { return x + 1; }",
          "  read(x: number): number { return x; }",
          "}",
          "export class Beta implements Readable {",
          "  static id: string = 'beta-static';",
          "  id: string = 'b';",
          "  static run(x: number): number { return x * 10; }",
          "  run(x: number): number { return x * 2; }",
          "  read(x: number): number { return x; }",
          "}",
          "export namespace Service {",
          "  export type Config = { retries: number };",
          "  export class Worker {",
          "    run(x: number): number { return x; }",
          "  }",
          "}",
          "export type Config = { global: boolean };",
          "export interface Merged { a: string; }",
          "export interface Merged { b: number; }",
          "export function exercise(a: Alpha, b: Beta, w: Service.Worker): number {",
          "  const p1 = a.id;",
          "  const p2 = b.id;",
          "  const p3 = Alpha.id;",
          "  const p4 = Beta.id;",
          "  return a.run(1) + b.run(2) + Alpha.run(3) + Beta.run(4) + w.run(5) + p1.length + p2.length + p3.length + p4.length;",
          "}"
        ].join("\n")
      });

      const out = path.join(root, "out");
      const { facts } = await runTsScan(repoPath, out);

      const methodDecls = facts.filter((f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic");
      const alphaRun = methodDecls.find((f) => f.evidence.startLine === 6)!;
      const betaRun = methodDecls.find((f) => f.evidence.startLine === 13)!;
      const alphaStaticRun = methodDecls.find((f) => f.evidence.startLine === 5)!;
      const betaStaticRun = methodDecls.find((f) => f.evidence.startLine === 12)!;
      const workerRun = methodDecls.find((f) => f.evidence.startLine === 19)!;

      const runIds = [alphaRun, betaRun, alphaStaticRun, betaStaticRun, workerRun].map((f) => f.properties.targetSymbolId);
      expect(new Set(runIds).size).toBe(5);

      const propDecls = facts.filter((f) => f.factType === FactTypes.PropertyDeclared && f.evidenceTier === "Tier1Semantic");
      const readableId = propDecls.find((f) => f.evidence.startLine === 1)!;
      const alphaStaticId = propDecls.find((f) => f.evidence.startLine === 3)!;
      const alphaId = propDecls.find((f) => f.evidence.startLine === 4)!;
      const betaStaticId = propDecls.find((f) => f.evidence.startLine === 10)!;
      const betaId = propDecls.find((f) => f.evidence.startLine === 11)!;
      expect(new Set([readableId, alphaStaticId, alphaId, betaStaticId, betaId].map((f) => f.properties.targetSymbolId)).size).toBe(5);

      const typeDecls = facts.filter((f) => f.factType === FactTypes.TypeDeclared && f.evidenceTier === "Tier1Semantic");
      const nestedConfig = typeDecls.find((f) => f.evidence.startLine === 17)!;
      const topConfig = typeDecls.find((f) => f.evidence.startLine === 22)!;
      expect(nestedConfig.properties.targetSymbolId).not.toBe(topConfig.properties.targetSymbolId);
      expect(nestedConfig.properties.targetSymbolId).toContain("Service.Config#");

      // Legitimate merged interface declarations must not split.
      const mergedDecls = typeDecls.filter((f) => f.contractElement === "Merged");
      expect(mergedDecls).toHaveLength(2);
      expect(mergedDecls[0].properties.targetSymbolId).toBe(mergedDecls[1].properties.targetSymbolId);

      // Call edges join each exact method declaration (instance vs static, Alpha vs Beta vs Service.Worker).
      const runCalls = facts.filter(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === 30
      );
      expect(runCalls.map((f) => f.properties.targetSymbolId).sort()).toEqual([...runIds].sort());

      // Property accesses join each exact property declaration.
      const propReads = facts.filter(
        (f) =>
          f.factType === FactTypes.PropertyAccessed &&
          f.evidenceTier === "Tier1Semantic" &&
          f.contractElement === "id" &&
          f.evidence.startLine >= 26 &&
          f.evidence.startLine <= 29
      );
      expect(propReads.map((f) => f.properties.targetSymbolId)).toEqual([
        alphaId.properties.targetSymbolId,
        betaId.properties.targetSymbolId,
        alphaStaticId.properties.targetSymbolId,
        betaStaticId.properties.targetSymbolId
      ]);

      // Verify persisted SQLite symbols join declarations and calls.
      const sqlJs = await initSqlJs({ locateFile: (file) => findSqlJsFile(file) });
      const db = new sqlJs.Database(fs.readFileSync(path.join(out, "index.sqlite")));
      try {
        for (const id of runIds) {
          const rows = db.exec(
            `select count(distinct occurrence_kind) from symbol_occurrences where symbol_id = '${id.replaceAll("'", "''")}' and occurrence_kind in ('MethodDeclared', 'CallEdge')`
          );
          expect(Number(rows[0]?.values[0]?.[0])).toBe(2);
        }
      } finally {
        db.close();
      }
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("TM-TS-1b: keeps merged type/value declarations coherent across type and value positions", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-ts1-merged-"));
    try {
      const repoPath = createTsFixtureRepo(root, "repo", {
        "src/index.ts": [
          "export interface Companion { host: string; }",
          "export const Companion = { create(host: string): Companion { return { host }; } };",
          "export type UserId = string;",
          "export function UserId(raw: string): UserId { return raw; }",
          "export class Host implements Companion { host: string = 'localhost'; }",
          "export const id = UserId('u1');"
        ].join("\n")
      });

      const { facts } = await runTsScan(repoPath, path.join(root, "out"));
      const companionType = facts.find(
        (f) => f.factType === FactTypes.TypeDeclared && f.evidenceTier === "Tier1Semantic" && f.contractElement === "Companion"
      )!;
      const implRel = facts.find(
        (f) => f.factType === FactTypes.SymbolRelationship && f.evidenceTier === "Tier1Semantic" && f.properties.relationshipKind === "ImplementsInterface"
      )!;
      expect(companionType.properties.targetSymbolId).toContain("Companion#");
      expect(implRel.properties.targetSymbolId).toBe(companionType.properties.targetSymbolId);

      const userIdType = facts.find(
        (f) => f.factType === FactTypes.TypeDeclared && f.evidenceTier === "Tier1Semantic" && f.contractElement === "UserId"
      )!;
      const userIdFn = facts.find(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.contractElement === "UserId"
      )!;
      const userIdCall = facts.find(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === 6
      )!;
      expect(userIdType.properties.targetSymbolId).toContain("UserId#");
      expect(userIdFn.properties.targetSymbolId).toContain("UserId(string).");
      expect(userIdType.properties.targetSymbolId).not.toBe(userIdFn.properties.targetSymbolId);
      expect(userIdCall.properties.targetSymbolId).toBe(userIdFn.properties.targetSymbolId);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("TM-TS-2: resolves valid import and barrel aliases for calls and heritage while preserving alias evidence and #975 fail-closed gaps", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-ts2-"));
    try {
      const repoPath = createTsFixtureRepo(root, "valid", {
        "src/core.ts": [
          "export interface Readable { id: string; }",
          "export class Base { tag: string = 'base'; }",
          "export function compute(x: number): number { return x + 10; }",
          "export function ok(value: any) { return value; }"
        ].join("\n"),
        "src/barrel.ts": 'export { compute, compute as runCompute, Readable, Readable as IReadable, Base, ok } from "./core.js";\n',
        "src/star.ts": 'export * from "./core.js";\n',
        "src/consumer.ts": [
          'import { compute as directCompute } from "./core.js";',
          'import { compute, runCompute, type Readable, type IReadable, Base, ok } from "./barrel.js";',
          'import * as ns from "./barrel.js";',
          'import { compute as starCompute } from "./star.js";',
          "export class Impl extends Base implements Readable { id: string = 'i'; }",
          "export class AliasImpl implements IReadable { id: string = 'j'; }",
          "export function remote(): number {",
          "  ok(1);",
          "  return directCompute(1) + compute(2) + runCompute(3) + ns.runCompute(4) + starCompute(5);",
          "}"
        ].join("\n")
      });

      const out = path.join(root, "out-valid");
      const { facts } = await runTsScan(repoPath, out);

      // Independent TypeScript compiler checker oracle on the same fixture
      const prog = ts.createProgram(
        ["src/core.ts", "src/barrel.ts", "src/star.ts", "src/consumer.ts"].map((f) => path.join(repoPath, f)),
        { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.NodeNext, moduleResolution: ts.ModuleResolutionKind.NodeNext, strict: true }
      );
      const checker = prog.getTypeChecker();
      const coreSf = prog.getSourceFile(path.join(repoPath, "src/core.ts"))!;
      const consumerSf = prog.getSourceFile(path.join(repoPath, "src/consumer.ts"))!;
      const coreComputeDecl = coreSf.statements.find((s) => ts.isFunctionDeclaration(s) && s.name?.text === "compute")!;
      let oracleComputeCount = 0;
      const walk = (n: ts.Node) => {
        if (ts.isCallExpression(n) && n.getText(consumerSf).toLowerCase().includes("compute")) {
          const sym = checker.getSymbolAtLocation(ts.isPropertyAccessExpression(n.expression) ? n.expression.name : n.expression)!;
          const resolved = sym.flags & ts.SymbolFlags.Alias ? checker.getAliasedSymbol(sym) : sym;
          expect(resolved.valueDeclaration).toBe(coreComputeDecl);
          oracleComputeCount++;
        }
        ts.forEachChild(n, walk);
      };
      walk(consumerSf);
      expect(oracleComputeCount).toBe(5);

      const coreComputeDeclFact = facts.find(
        (f) =>
          f.factType === FactTypes.MethodDeclared &&
          f.evidenceTier === "Tier1Semantic" &&
          f.evidence.filePath === "src/core.ts" &&
          f.contractElement === "compute"
      )!;
      const coreReadableDeclFact = facts.find(
        (f) =>
          f.factType === FactTypes.TypeDeclared &&
          f.evidenceTier === "Tier1Semantic" &&
          f.evidence.filePath === "src/core.ts" &&
          f.contractElement === "Readable"
      )!;
      const coreBaseDeclFact = facts.find(
        (f) =>
          f.factType === FactTypes.TypeDeclared &&
          f.evidenceTier === "Tier1Semantic" &&
          f.evidence.filePath === "src/core.ts" &&
          f.contractElement === "Base"
      )!;

      const computeCalls = facts.filter(
        (f) =>
          f.factType === FactTypes.CallEdge &&
          f.evidenceTier === "Tier1Semantic" &&
          f.evidence.filePath === "src/consumer.ts" &&
          f.evidence.startLine === 9
      );
      expect(computeCalls).toHaveLength(5);
      for (const call of computeCalls) {
        expect(call.properties.targetSymbolId).toBe(coreComputeDeclFact.properties.targetSymbolId);
        expect(call.properties.localAlias).toBeTruthy();
        expect(call.properties.occurrenceId).toBeTruthy();
      }
      expect(computeCalls.map((c) => c.properties.localAlias).sort()).toEqual([
        "compute",
        "directCompute",
        "runCompute",
        "runCompute",
        "starCompute"
      ]);
      expect(new Set(computeCalls.map((c) => c.properties.occurrenceId)).size).toBe(5);

      const rels = facts.filter(
        (f) => f.factType === FactTypes.SymbolRelationship && f.evidence.filePath === "src/consumer.ts"
      );
      const implReadable = rels.find((f) => f.sourceSymbol === "Impl" && f.properties.relationshipKind === "ImplementsInterface")!;
      const implBase = rels.find((f) => f.sourceSymbol === "Impl" && f.properties.relationshipKind === "ExtendsClass")!;
      const aliasImplReadable = rels.find((f) => f.sourceSymbol === "AliasImpl" && f.properties.relationshipKind === "ImplementsInterface")!;
      expect(implReadable.properties.targetSymbolId).toBe(coreReadableDeclFact.properties.targetSymbolId);
      expect(implBase.properties.targetSymbolId).toBe(coreBaseDeclFact.properties.targetSymbolId);
      expect(aliasImplReadable.properties.targetSymbolId).toBe(coreReadableDeclFact.properties.targetSymbolId);
      expect(aliasImplReadable.properties.localAlias).toBe("IReadable");

      // Negative control (#975 protection): missing, cyclic, and ambiguous star re-export must NOT gain false Tier1Semantic certainty.
      const brokenRepo = createTsFixtureRepo(root, "broken", {
        "src/a.ts": [
          "export function dup(): number { return 1; }",
          "export interface IAmbig { a: number; }",
          'export { cyc } from "./b.js";'
        ].join("\n"),
        "src/b.ts": [
          "export function dup(): number { return 2; }",
          "export interface IAmbig { b: string; }",
          'export { cyc } from "./a.js";'
        ].join("\n"),
        "src/ambig.ts": ['export * from "./a.js";', 'export * from "./b.js";'].join("\n"),
        "src/resolved.ts": ['export * from "./a.js";', 'export * from "./b.js";', 'export { dup } from "./b.js";'].join("\n"),
        "src/ok.ts": "export function ok(value: any) { return value; }\n",
        "src/use.ts": [
          'import { missing as absentFn, type MissingIface } from "./absent.js";',
          'import { cyc } from "./a.js";',
          'import { dup, type IAmbig } from "./ambig.js";',
          'import { dup as resolvedDup } from "./resolved.js";',
          'import { ok } from "./ok.js";',
          "export class BadMissing implements MissingIface {}",
          "export class BadAmbig implements IAmbig { a = 1; b = ''; }",
          "absentFn();",
          "cyc();",
          "dup();",
          "resolvedDup();",
          "ok(1);"
        ].join("\n")
      });

      const brokenRes = await runTsScan(brokenRepo, path.join(root, "out-broken"));
      expect(brokenRes.manifest.buildStatus).toBe("FailedOrPartial");
      const brokenCalls = brokenRes.facts.filter(
        (f) => f.evidenceTier === "Tier1Semantic" && (f.factType === FactTypes.CallEdge || f.factType === FactTypes.MethodInvoked)
      );
      // Lines 8 (absentFn), 9 (cyc), 10 (ambiguous dup) must NOT produce Tier1Semantic call facts
      expect(brokenCalls.filter((f) => [8, 9, 10].includes(f.evidence.startLine))).toHaveLength(0);
      // Lines 11 (explicitly disambiguated dup -> b.ts) and 12 (valid any-typed ok) MUST resolve
      const resolvedDupCall = brokenCalls.find((f) => f.factType === FactTypes.CallEdge && f.evidence.startLine === 11)!;
      const bDupDecl = brokenRes.facts.find(
        (f) =>
          f.factType === FactTypes.MethodDeclared &&
          f.evidenceTier === "Tier1Semantic" &&
          f.evidence.filePath === "src/b.ts" &&
          f.contractElement === "dup"
      )!;
      expect(resolvedDupCall.properties.targetSymbolId).toBe(bDupDecl.properties.targetSymbolId);
      expect(brokenCalls.filter((f) => f.evidence.startLine === 12)).toHaveLength(2);

      // Missing and ambiguous heritage must NOT produce Tier1Semantic SymbolRelationship
      const brokenRels = brokenRes.facts.filter(
        (f) => f.factType === FactTypes.SymbolRelationship && f.evidence.filePath === "src/use.ts"
      );
      expect(brokenRels).toHaveLength(0);

      // Gaps must explicitly preserve local aliases and reasons
      const callGaps = brokenRes.facts.filter((f) => f.properties.gapKind === "UnresolvedImportCall");
      expect(callGaps.map((g) => g.properties.localAlias).sort()).toEqual(["absentFn", "cyc", "dup"]);
      expect(callGaps.find((g) => g.properties.localAlias === "dup")?.properties.reason).toBe("ambiguous-import-alias");
      const heritageGaps = brokenRes.facts.filter((f) => f.properties.gapKind === "UnresolvedImportHeritage");
      expect(heritageGaps.map((g) => g.properties.localAlias).sort()).toEqual(["IAmbig", "MissingIface"]);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("TM-TS-3: binds disjoint overloads independently of declaration order while preserving order-sensitive overloads and family joins", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-ts3-"));
    try {
      const orderA = [
        "export function clean(x: number): number;",
        "export function clean(x: string): string;",
        "export function clean(x: number | string): number | string { return x; }",
        "export class Formatter {",
        "  format(x: number): string;",
        "  format(x: string): string;",
        "  format(x: number | string): string { return String(x); }",
        "}",
        "export function single(x: number): number { return x; }",
        "export const s1 = clean('hi');",
        "export const n1 = clean(42);",
        "export const f1 = new Formatter().format('hi');",
        "export const f2 = new Formatter().format(7);",
        "export const u1 = single(3);"
      ].join("\n");
      const orderB = [
        "export function clean(x: string): string;",
        "export function clean(x: number): number;",
        "export function clean(x: number | string): number | string { return x; }",
        "export class Formatter {",
        "  format(x: string): string;",
        "  format(x: number): string;",
        "  format(x: number | string): string { return String(x); }",
        "}",
        "export function single(x: number): number { return x; }",
        "export const s1 = clean('hi');",
        "export const n1 = clean(42);",
        "export const f1 = new Formatter().format('hi');",
        "export const f2 = new Formatter().format(7);",
        "export const u1 = single(3);"
      ].join("\n");

      const repoA = createTsFixtureRepo(root, "orderA", { "src/index.ts": orderA });
      const repoB = createTsFixtureRepo(root, "orderB", { "src/index.ts": orderB });
      const resA = await runTsScan(repoA, path.join(root, "outA"));
      const resB = await runTsScan(repoB, path.join(root, "outB"));

      const callIdAt = (facts: typeof resA.facts, line: number) =>
        facts.find((f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === line)!;

      // Both orders bind clean('hi') -> clean(string). and clean(42) -> clean(number).
      expect(callIdAt(resA.facts, 10).properties.targetSymbolId).toMatch(/clean\(string\)\.$/);
      expect(callIdAt(resB.facts, 10).properties.targetSymbolId).toMatch(/clean\(string\)\.$/);
      expect(callIdAt(resA.facts, 10).properties.targetSymbolId).toBe(callIdAt(resB.facts, 10).properties.targetSymbolId);

      expect(callIdAt(resA.facts, 11).properties.targetSymbolId).toMatch(/clean\(number\)\.$/);
      expect(callIdAt(resB.facts, 11).properties.targetSymbolId).toMatch(/clean\(number\)\.$/);
      expect(callIdAt(resA.facts, 11).properties.targetSymbolId).toBe(callIdAt(resB.facts, 11).properties.targetSymbolId);

      // Class method overloads also bind accurately and remain qualified by Formatter.
      expect(callIdAt(resA.facts, 12).properties.targetSymbolId).toMatch(/Formatter\.format\(string\)\.$/);
      expect(callIdAt(resB.facts, 12).properties.targetSymbolId).toMatch(/Formatter\.format\(string\)\.$/);
      expect(callIdAt(resA.facts, 13).properties.targetSymbolId).toMatch(/Formatter\.format\(number\)\.$/);
      expect(callIdAt(resB.facts, 13).properties.targetSymbolId).toMatch(/Formatter\.format\(number\)\.$/);

      // Stable declaration-family join connects all overloads, implementation, and calls across both orders.
      const cleanDeclsA = resA.facts.filter(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.contractElement === "clean"
      );
      const cleanDeclsB = resB.facts.filter(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.contractElement === "clean"
      );
      expect(cleanDeclsA.map((f) => f.properties.targetSymbolId).sort()).toEqual(
        cleanDeclsB.map((f) => f.properties.targetSymbolId).sort()
      );
      expect(new Set(cleanDeclsA.map((f) => f.properties.targetSymbolId)).size).toBe(3);
      const familyA = cleanDeclsA[0].properties.targetDeclarationSymbolId;
      expect(familyA).toBeTruthy();
      for (const fact of [...cleanDeclsA, ...cleanDeclsB, callIdAt(resA.facts, 10), callIdAt(resA.facts, 11), callIdAt(resB.facts, 10), callIdAt(resB.facts, 11)]) {
        expect(fact.properties.targetDeclarationSymbolId).toBe(familyA);
      }

      // Genuinely order-sensitive overloads: do NOT blindly sort signatures.
      const sensA = createTsFixtureRepo(root, "sensA", {
        "src/index.ts": [
          "export function pick(x: number): 'num';",
          "export function pick(x: number | string): 'wide';",
          "export function pick(x: number | string): 'num' | 'wide' { return typeof x === 'number' ? 'num' : 'wide'; }",
          "export const chosen = pick(1);"
        ].join("\n")
      });
      const sensB = createTsFixtureRepo(root, "sensB", {
        "src/index.ts": [
          "export function pick(x: number | string): 'wide';",
          "export function pick(x: number): 'num';",
          "export function pick(x: number | string): 'num' | 'wide' { return typeof x === 'number' ? 'num' : 'wide'; }",
          "export const chosen = pick(1);"
        ].join("\n")
      });
      const resSensA = await runTsScan(sensA, path.join(root, "outSensA"));
      const resSensB = await runTsScan(sensB, path.join(root, "outSensB"));
      const pickA = callIdAt(resSensA.facts, 4);
      const pickB = callIdAt(resSensB.facts, 4);
      expect(pickA.properties.targetSymbolId).toMatch(/pick\(number\)\.$/);
      expect(pickB.properties.targetSymbolId).toMatch(/pick\(string \| number\)\.$/);
      expect(pickA.properties.targetDeclarationSymbolId).toBe(pickB.properties.targetDeclarationSymbolId);

      // Unmatched overload call (TS2769) must NOT fabricate a resolved overload target.
      const unmatched = createTsFixtureRepo(root, "unmatched", {
        "src/index.ts": [
          "export function clean(x: number): number;",
          "export function clean(x: string): string;",
          "export function clean(x: number | string): number | string { return x; }",
          "export const bad = clean(true as boolean);"
        ].join("\n")
      });
      const unmatchedRes = await runTsScan(unmatched, path.join(root, "outUnmatched"));
      expect(unmatchedRes.manifest.buildStatus).toBe("FailedOrPartial");
      const badCalls = unmatchedRes.facts.filter(
        (f) => f.evidenceTier === "Tier1Semantic" && (f.factType === FactTypes.CallEdge || f.factType === FactTypes.MethodInvoked) && f.evidence.startLine === 4
      );
      expect(badCalls).toHaveLength(0);
      const overloadGap = unmatchedRes.facts.find(
        (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedOverloadCall" && f.evidence.startLine === 4
      );
      expect(overloadGap).toBeDefined();
      expect(overloadGap?.properties.reason).toBe("no-overload-matches-call");
      expect(overloadGap?.properties.targetDeclarationSymbolId).toMatch(/clean\(\*\)\.$/);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("review regressions: generic call joins, CommonJS export= default import, nested TS2769 attribution, aliased new, and unresolved local alias gap", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tm-ts-review-"));
    try {
      // 1) Generic function/method calls must join uninstantiated declaration signature
      const genRepo = createTsFixtureRepo(root, "generic", {
        "src/index.ts": [
          "export function id<T>(x: T): T { return x; }",
          "export class Box { wrap<T>(x: T): T { return x; } }",
          "export const a = id(123);",
          "export const b = id('hello');",
          "export const c = new Box().wrap(true);"
        ].join("\n")
      });
      const genRes = await runTsScan(genRepo, path.join(root, "out-gen"));
      const idDecl = genRes.facts.find(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.contractElement === "id"
      )!;
      const wrapDecl = genRes.facts.find(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.contractElement === "wrap"
      )!;
      expect(idDecl.properties.targetSymbolId).toMatch(/id\(T\)\.$/);
      expect(wrapDecl.properties.targetSymbolId).toMatch(/Box\.wrap\(T\)\.$/);
      const idCall1 = genRes.facts.find((f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === 3)!;
      const idCall2 = genRes.facts.find((f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === 4)!;
      const wrapCall = genRes.facts.find((f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === 5)!;
      expect(idCall1.properties.targetSymbolId).toBe(idDecl.properties.targetSymbolId);
      expect(idCall2.properties.targetSymbolId).toBe(idDecl.properties.targetSymbolId);
      expect(wrapCall.properties.targetSymbolId).toBe(wrapDecl.properties.targetSymbolId);

      // 2) CommonJS `export =` default import under esModuleInterop: true vs missing ES default export
      const cjsRepo = path.join(root, "cjs");
      fs.mkdirSync(path.join(cjsRepo, "src"), { recursive: true });
      fs.writeFileSync(path.join(cjsRepo, "package.json"), JSON.stringify({ name: "demo", version: "1.0.0" }, null, 2));
      fs.writeFileSync(
        path.join(cjsRepo, "tsconfig.json"),
        JSON.stringify({
          compilerOptions: { target: "ES2022", module: "CommonJS", esModuleInterop: true, strict: true, noEmit: true, skipLibCheck: true },
          include: ["src/**/*.ts"]
        }, null, 2)
      );
      fs.writeFileSync(path.join(cjsRepo, "src/cjs.ts"), "function cjsWork(x: number): number { return x + 1; }\nexport = cjsWork;\n");
      fs.writeFileSync(path.join(cjsRepo, "src/esm.ts"), "export function namedOnly(x: number): number { return x; }\n");
      fs.writeFileSync(path.join(cjsRepo, "src/core.ts"), "export class Base { tag: string = 'base'; }\n");
      fs.writeFileSync(path.join(cjsRepo, "src/barrel.ts"), 'export { Base as BaseAlias } from "./core";\n');
      fs.writeFileSync(
        path.join(cjsRepo, "src/use.ts"),
        [
          'import work from "./cjs";',
          'import missingDefault from "./esm";',
          'import { BaseAlias } from "./barrel";',
          'import { absentFn } from "./absent";',
          "export const r1 = work(1);",
          "export const r2 = missingDefault();",
          "export const b1 = new BaseAlias();",
          "export const localMissing = absentFn;"
        ].join("\n")
      );
      const git = (...args: string[]) => execFileSync("git", args, { cwd: cjsRepo });
      git("init", "-q");
      git("add", ".");
      git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");

      const cjsRes = await runTsScan(cjsRepo, path.join(root, "out-cjs"));
      const cjsDecl = cjsRes.facts.find(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/cjs.ts"
      )!;
      const workCall = cjsRes.facts.find(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 5
      )!;
      expect(workCall).toBeDefined();
      expect(workCall.properties.targetSymbolId).toBe(cjsDecl.properties.targetSymbolId);
      expect(workCall.properties.localAlias).toBe("work");

      // Missing ES default export still fails closed
      expect(
        cjsRes.facts.filter((f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === 6)
      ).toHaveLength(0);
      expect(
        cjsRes.facts.some((f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedImportCall" && f.properties.localAlias === "missingDefault")
      ).toBe(true);

      // Renamed class import preserves localAlias on `new BaseAlias()` and resolves to core Base#
      const baseDecl = cjsRes.facts.find(
        (f) => f.factType === FactTypes.TypeDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/core.ts" && f.contractElement === "Base"
      )!;
      const objCreated = cjsRes.facts.find(
        (f) => f.factType === FactTypes.ObjectCreated && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 7
      )!;
      expect(objCreated.properties.targetSymbolId).toBe(baseDecl.properties.targetSymbolId);
      expect(objCreated.properties.localAlias).toBe("BaseAlias");

      // Unresolved import behind local alias emits AnalysisGap instead of silently dropping
      const localAliasGap = cjsRes.facts.find(
        (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedImportLocalAlias" && f.properties.localAlias === "absentFn"
      );
      expect(localAliasGap).toBeDefined();
      expect(localAliasGap?.properties.aliasSymbol).toBe("localMissing");
      expect(localAliasGap?.properties.reason).toBe("missing-target-or-call-signature");

      // 3) Nested TS2769 attributes only to the innermost affected call (`inner`), keeping valid `outer(number).`
      const nestedRepo = createTsFixtureRepo(root, "nested-overload", {
        "src/index.ts": [
          "export function inner(x: number): number;",
          "export function inner(x: string): number;",
          "export function inner(x: number | string): number { return 1; }",
          "export function outer(x: number): string;",
          "export function outer(x: string): string;",
          "export function outer(x: number | string): string { return String(x); }",
          "export const res = outer(inner(true as boolean));"
        ].join("\n")
      });
      const nestedRes = await runTsScan(nestedRepo, path.join(root, "out-nested"));
      const outerCall = nestedRes.facts.find(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.contractElement === "outer" && f.evidence.startLine === 7
      );
      expect(outerCall).toBeDefined();
      expect(outerCall?.properties.targetSymbolId).toMatch(/outer\(number\)\.$/);
      const innerCallEdges = nestedRes.facts.filter(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.contractElement === "inner" && f.evidence.startLine === 7
      );
      expect(innerCallEdges).toHaveLength(0);
      const overloadGaps = nestedRes.facts.filter(
        (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedOverloadCall" && f.evidence.startLine === 7
      );
      expect(overloadGaps).toHaveLength(1);
      expect(overloadGaps[0].contractElement).toBe("inner");
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("gates export= synthetic defaults, resolves export= named members, keys ambient cycles by module, and keeps outer TS2769 on argument calls", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tracemap-ts-review-round2-"));
    try {
      // 1) export= without esModuleInterop/allowSyntheticDefaultImports fails closed on default imports,
      //    while valid named imports from `export = Namespace` still resolve cleanly.
      const strictCjsRepo = path.join(root, "strict-cjs");
      fs.mkdirSync(path.join(strictCjsRepo, "src"), { recursive: true });
      fs.writeFileSync(path.join(strictCjsRepo, "package.json"), JSON.stringify({ name: "demo", version: "1.0.0" }, null, 2));
      fs.writeFileSync(
        path.join(strictCjsRepo, "tsconfig.json"),
        JSON.stringify({
          compilerOptions: {
            target: "ES2022",
            module: "CommonJS",
            esModuleInterop: false,
            allowSyntheticDefaultImports: false,
            strict: true,
            noEmit: true,
            skipLibCheck: true
          },
          include: ["src/**/*.ts"]
        }, null, 2)
      );
      fs.writeFileSync(
        path.join(strictCjsRepo, "src/cjs-class.ts"),
        "class Widget { tag = 'w'; }\nexport = Widget;\n"
      );
      fs.writeFileSync(
        path.join(strictCjsRepo, "src/cjs-ns.ts"),
        "namespace API {\n  export function work(x: number): number { return x + 1; }\n}\nexport = API;\n"
      );
      fs.writeFileSync(
        path.join(strictCjsRepo, "src/use.ts"),
        [
          'import Widget from "./cjs-class";',
          'import { work } from "./cjs-ns";',
          'import { missing } from "./cjs-ns";',
          "export const w = new Widget();",
          "export const ok = work(1);",
          "export const bad = missing();"
        ].join("\n")
      );
      const initGit = (repoDir: string) => {
        execFileSync("git", ["init", "-q"], { cwd: repoDir });
        execFileSync("git", ["add", "."], { cwd: repoDir });
        execFileSync("git", ["-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture"], { cwd: repoDir });
      };
      initGit(strictCjsRepo);

      const strictCjsRes = await runTsScan(strictCjsRepo, path.join(root, "out-strict-cjs"));
      // Default import of `export = Widget` without interop fails closed
      expect(
        strictCjsRes.facts.filter(
          (f) => f.factType === FactTypes.ObjectCreated && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 4
        )
      ).toHaveLength(0);
      expect(
        strictCjsRes.facts.some(
          (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedImportObjectCreation" && f.properties.localAlias === "Widget"
        )
      ).toBe(true);

      // Named import `import { work } from "./cjs-ns"` resolves to API.work
      const apiWorkDecl = strictCjsRes.facts.find(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/cjs-ns.ts" && f.contractElement === "work"
      );
      expect(apiWorkDecl).toBeDefined();
      const apiWorkCall = strictCjsRes.facts.find(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 5
      );
      expect(apiWorkCall).toBeDefined();
      expect(apiWorkCall?.properties.targetSymbolId).toBe(apiWorkDecl?.properties.targetSymbolId);

      // Missing named import from `export = API` still fails closed
      expect(
        strictCjsRes.facts.some(
          (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedImportCall" && f.properties.localAlias === "missing"
        )
      ).toBe(true);

      // 2) Separate ambient modules in a single .d.ts file do not trigger false alias-cycle detection
      const ambientRepo = createTsFixtureRepo(root, "ambient-reexport", {
        "src/types.d.ts": [
          'declare module "core" {',
          "  export function work(x: number): number;",
          "}",
          'declare module "barrel" {',
          '  export { work } from "core";',
          "}"
        ].join("\n"),
        "src/use.ts": [
          'import { work } from "barrel";',
          "export const value = work(1);"
        ].join("\n")
      });
      const ambientRes = await runTsScan(ambientRepo, path.join(root, "out-ambient"));
      const ambientCoreDecl = ambientRes.facts.find(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/types.d.ts" && f.contractElement === "work"
      );
      expect(ambientCoreDecl).toBeDefined();
      const ambientWorkCall = ambientRes.facts.find(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 2
      );
      expect(ambientWorkCall).toBeDefined();
      expect(ambientWorkCall?.properties.targetSymbolId).toBe(ambientCoreDecl?.properties.targetSymbolId);
      expect(
        ambientRes.facts.some(
          (f) => f.factType === FactTypes.AnalysisGap && f.properties.reason === "cyclic-import-alias"
        )
      ).toBe(false);

      // 3) Outer TS2769 anchored on an argument call `outer(okInner())` or `outer(badInner(true))`
      //    must NOT be suppressed by the descendant call.
      const outerFailRepo = createTsFixtureRepo(root, "outer-overload-fail", {
        "src/index.ts": [
          "export function okInner(): boolean { return true; }",
          "export function badInner(x: number): boolean;",
          "export function badInner(x: string): boolean;",
          "export function badInner(x: number | string): boolean { return true; }",
          "export function outer(x: number): void;",
          "export function outer(x: string): void;",
          "export function outer(x: number | string): void {}",
          "export const a = outer(okInner());",
          "export const b = outer(badInner(true as boolean));"
        ].join("\n")
      });
      const outerFailRes = await runTsScan(outerFailRepo, path.join(root, "out-outer-fail"));
      // Line 8: `outer(okInner())` -> `okInner` resolves, `outer` emits UnresolvedOverloadCall (no CallEdge)
      expect(
        outerFailRes.facts.filter(
          (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.contractElement === "outer" && f.evidence.startLine === 8
        )
      ).toHaveLength(0);
      expect(
        outerFailRes.facts.filter(
          (f) => f.factType === FactTypes.MethodInvoked && f.evidenceTier === "Tier1Semantic" && f.contractElement === "outer" && f.evidence.startLine === 8
        )
      ).toHaveLength(0);
      expect(
        outerFailRes.facts.some(
          (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedOverloadCall" && f.contractElement === "outer" && f.evidence.startLine === 8
        )
      ).toBe(true);
      expect(
        outerFailRes.facts.some(
          (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.contractElement === "okInner" && f.evidence.startLine === 8
        )
      ).toBe(true);

      // Line 9: `outer(badInner(true))` -> BOTH `outer` and `badInner` emit UnresolvedOverloadCall
      expect(
        outerFailRes.facts.filter(
          (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.startLine === 9
        )
      ).toHaveLength(0);
      const line9Gaps = outerFailRes.facts
        .filter((f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedOverloadCall" && f.evidence.startLine === 9)
        .map((f) => f.contractElement)
        .sort();
      expect(line9Gaps).toEqual(["badInner", "outer"]);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("supports node16/preserve default interop, blocks default via export *, and keeps canonical file ID for merged declarations", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tracemap-ts-review-round3-"));
    try {
      const initGit = (repoDir: string) => {
        execFileSync("git", ["init", "-q"], { cwd: repoDir });
        execFileSync("git", ["add", "."], { cwd: repoDir });
        execFileSync("git", ["-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture"], { cwd: repoDir });
      };

      // 1) module: Preserve with interop options unset enables synthetic default imports for `export =`
      const preserveRepo = path.join(root, "preserve-cjs");
      fs.mkdirSync(path.join(preserveRepo, "src"), { recursive: true });
      fs.writeFileSync(path.join(preserveRepo, "package.json"), JSON.stringify({ name: "demo", version: "1.0.0" }, null, 2));
      fs.writeFileSync(
        path.join(preserveRepo, "tsconfig.json"),
        JSON.stringify({
          compilerOptions: { target: "ES2022", module: "Preserve", strict: true, noEmit: true, skipLibCheck: true },
          include: ["src/**/*.ts"]
        }, null, 2)
      );
      fs.writeFileSync(path.join(preserveRepo, "src/cjs-class.ts"), "class Box { id = 1; }\nexport = Box;\n");
      fs.writeFileSync(path.join(preserveRepo, "src/cjs-fn.ts"), "function run(x: number): number { return x; }\nexport = run;\n");
      fs.writeFileSync(
        path.join(preserveRepo, "src/use.ts"),
        [
          'import Box from "./cjs-class";',
          'import run from "./cjs-fn";',
          "export const b = new Box();",
          "export const v = run(1);"
        ].join("\n")
      );
      initGit(preserveRepo);

      const preserveRes = await runTsScan(preserveRepo, path.join(root, "out-preserve"));
      const boxDecl = preserveRes.facts.find(
        (f) => f.factType === FactTypes.TypeDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/cjs-class.ts" && f.contractElement === "Box"
      );
      const boxCreated = preserveRes.facts.find(
        (f) => f.factType === FactTypes.ObjectCreated && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 3
      );
      expect(boxDecl).toBeDefined();
      expect(boxCreated).toBeDefined();
      expect(boxCreated?.properties.targetSymbolId).toBe(boxDecl?.properties.targetSymbolId);

      const fnDecl = preserveRes.facts.find(
        (f) => f.factType === FactTypes.MethodDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/cjs-fn.ts" && f.contractElement === "run"
      );
      const fnCall = preserveRes.facts.find(
        (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 4
      );
      expect(fnDecl).toBeDefined();
      expect(fnCall).toBeDefined();
      expect(fnCall?.properties.targetSymbolId).toBe(fnDecl?.properties.targetSymbolId);

      // 2) `export *` must NOT forward `default` exports
      const starDefaultRepo = createTsFixtureRepo(root, "star-default", {
        "src/a.ts": "export default class Thing { tag = 't'; }\n",
        "src/barrel.ts": 'export * from "./a";\n',
        "src/use.ts": [
          'import Thing from "./barrel";',
          "export class Sub extends Thing {}",
          "export const t = new Thing();"
        ].join("\n")
      });
      const starDefaultRes = await runTsScan(starDefaultRepo, path.join(root, "out-star-default"));
      expect(
        starDefaultRes.facts.filter(
          (f) => f.factType === FactTypes.ObjectCreated && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts"
        )
      ).toHaveLength(0);
      expect(
        starDefaultRes.facts.filter(
          (f) => f.factType === FactTypes.SymbolRelationship && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts"
        )
      ).toHaveLength(0);
      expect(
        starDefaultRes.facts.some(
          (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedImportObjectCreation" && f.properties.localAlias === "Thing"
        )
      ).toBe(true);
      expect(
        starDefaultRes.facts.some(
          (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedImportHeritage" && f.properties.localAlias === "Thing"
        )
      ).toBe(true);

      // 3) Cross-file merged interfaces share one canonical file identity across declarations and usages
      const mergedRepo = createTsFixtureRepo(root, "cross-file-merged", {
        "src/a.ts": "interface Shared { a: string; }\n",
        "src/b.ts": "interface Shared { b: number; }\n",
        "src/use.ts": "class Impl implements Shared { a = 'x'; b = 1; }\n"
      });
      const mergedRes = await runTsScan(mergedRepo, path.join(root, "out-merged"));
      const declA = mergedRes.facts.find(
        (f) => f.factType === FactTypes.TypeDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/a.ts" && f.contractElement === "Shared"
      );
      const declB = mergedRes.facts.find(
        (f) => f.factType === FactTypes.TypeDeclared && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/b.ts" && f.contractElement === "Shared"
      );
      const implRel = mergedRes.facts.find(
        (f) => f.factType === FactTypes.SymbolRelationship && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.properties.relationshipKind === "ImplementsInterface"
      );
      expect(declA).toBeDefined();
      expect(declB).toBeDefined();
      expect(implRel).toBeDefined();
      expect(declB?.properties.targetSymbolId).toBe(declA?.properties.targetSymbolId);
      expect(implRel?.properties.targetSymbolId).toBe(declA?.properties.targetSymbolId);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("preserves dependency identity across local augmentations and traces local re-exports of ambiguous barrels", async () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "tracemap-ts-review-round4-"));
    try {
      // 1) Local module augmentation (`src/a-aug.d.ts`) must not hijack `node_modules/ext-lib` symbol identity
      const augRepo = createTsFixtureRepo(root, "dep-aug", {
        "node_modules/ext-lib/package.json": JSON.stringify({ name: "ext-lib", version: "2.3.4", types: "index.d.ts" }, null, 2),
        "node_modules/ext-lib/index.d.ts": "export interface ExtThing { id: string; }\n",
        "src/a-aug.d.ts": [
          "export {};",
          'declare module "ext-lib" {',
          "  interface ExtThing {",
          "    extra: number;",
          "  }",
          "}"
        ].join("\n"),
        "src/use.ts": [
          'import type { ExtThing } from "ext-lib";',
          "export class LocalImpl implements ExtThing {",
          "  id = 'a';",
          "  extra = 1;",
          "}"
        ].join("\n")
      });
      const augRes = await runTsScan(augRepo, path.join(root, "out-dep-aug"));
      const implRel = augRes.facts.find(
        (f) => f.factType === FactTypes.SymbolRelationship && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.properties.relationshipKind === "ImplementsInterface"
      );
      expect(implRel).toBeDefined();
      expect(implRel?.properties.targetSymbolId).toBe("typescript package ext-lib 2.3.4 index ExtThing#");

      // 2) Forwarding an ambiguous barrel through `import { work } from "./barrel"; export { work };` must fail closed
      const fwdRepo = createTsFixtureRepo(root, "forward-ambiguous", {
        "src/a.ts": "export function work(): number { return 1; }\n",
        "src/b.ts": "export function work(): number { return 2; }\n",
        "src/barrel.ts": 'export * from "./a";\nexport * from "./b";\n',
        "src/forward.ts": 'import { work } from "./barrel";\nexport { work };\n',
        "src/use.ts": 'import { work } from "./forward";\nexport const out = work();\n'
      });
      const fwdRes = await runTsScan(fwdRepo, path.join(root, "out-forward-ambig"));
      expect(
        fwdRes.facts.filter(
          (f) => f.factType === FactTypes.CallEdge && f.evidenceTier === "Tier1Semantic" && f.evidence.filePath === "src/use.ts" && f.evidence.startLine === 2
        )
      ).toHaveLength(0);
      expect(
        fwdRes.facts.some(
          (f) => f.factType === FactTypes.AnalysisGap && f.properties.gapKind === "UnresolvedImportCall" && f.properties.localAlias === "work" && f.properties.reason === "ambiguous-import-alias"
        )
      ).toBe(true);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });
});
