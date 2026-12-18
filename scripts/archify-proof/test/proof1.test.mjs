import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import {
  computeGeneratorSha256,
  generateProofArtifacts,
  verifyBundleDirectory,
} from '../tracemap-to-archify.mjs';
import { loadScanEvidence } from '../lib/evidence.mjs';
import { extractSimpleMethodName } from '../lib/project.mjs';
import { canonicalJson, parseStrictJson, sha256Hex } from '../lib/strict-json.mjs';

const TEST_COMMIT = '33b8fbe440ab665b8423599789db1f34d2a500fc';
const CALLER_SYM =
  'global::Client.Caller.Check(global::PublicLib.IWork i, global::PublicLib.Base b, global::PublicLib.Worker w, global::Client.Buffer stream, dynamic late)';

function makeTempDir(prefix = 'tracemap-proof1-test-') {
  return fs.mkdtempSync(path.join(os.tmpdir(), prefix));
}

function writeSyntheticScan(dir, { manifestOverrides = {}, facts = null, rawFactsText = null } = {}) {
  const manifest = {
    scanId: 'scan-test-0001',
    repoName: 'synthetic-sdk-control',
    remoteUrl: null,
    branch: 'main',
    commitSha: TEST_COMMIT,
    scannerVersion: 'tracemap-milestone16',
    scannedAt: '2026-12-18T00:00:00+00:00',
    analysisLevel: 'Level1SemanticAnalysisReduced',
    buildStatus: 'FailedOrPartial',
    solutions: [],
    projects: ['App/App.csproj'],
    targetFrameworks: ['net10.0'],
    knownGaps: ['Workspace diagnostic category: ProjectInputUnavailable. Native output was redacted.'],
    sourceSnapshotDigest: 'a'.repeat(64),
    ...manifestOverrides,
  };
  fs.writeFileSync(path.join(dir, 'scan-manifest.json'), `${JSON.stringify(manifest, null, 2)}\n`, 'utf8');

  if (rawFactsText !== null) {
    fs.writeFileSync(path.join(dir, 'facts.ndjson'), rawFactsText, 'utf8');
    return;
  }

  const defaultFacts = facts || buildSdkControlFacts(manifest.scanId, manifest.commitSha);
  const ndjson = `${defaultFacts.map((f) => JSON.stringify(f)).join('\n')}\n`;
  fs.writeFileSync(path.join(dir, 'facts.ndjson'), ndjson, 'utf8');
}

function fact(scanId, commitSha, fields) {
  return {
    factId: fields.factId,
    scanId,
    repo: 'synthetic-sdk-control',
    commitSha,
    projectPath: fields.projectPath ?? null,
    factType: fields.factType,
    ruleId: fields.ruleId,
    evidenceTier: fields.evidenceTier,
    sourceSymbol: fields.sourceSymbol ?? null,
    targetSymbol: fields.targetSymbol ?? null,
    contractElement: fields.contractElement ?? null,
    evidence: {
      filePath: fields.filePath,
      startLine: fields.startLine,
      endLine: fields.endLine ?? fields.startLine,
      snippetHash: null,
      extractorId: fields.extractorId || 'csharp-semantic',
      extractorVersion: fields.extractorVersion || '0.23.0',
    },
    properties: fields.properties || {},
  };
}

function buildSdkControlFacts(scanId, commitSha) {
  const proj = 'App/App.csproj';
  const file = 'App/Caller.cs';
  return [
    // Scope-level coverage + workspace gap (must stay at scope level!)
    fact(scanId, commitSha, {
      factId: 'cov-1',
      projectPath: proj,
      factType: 'CSharpProjectCoverage',
      ruleId: 'csharp.workspace.unknown.v1',
      evidenceTier: 'Tier4Unknown',
      filePath: proj,
      startLine: 1,
      properties: {
        load: 'partial',
        targetFramework: 'net10.0',
        configuration: 'unknown',
        eligible: 'unknown',
        analyzed: '2',
        syntaxSites: '6',
        semanticSites: '4',
        unknownSites: '1',
        unassessed: '0',
        diagnostic: 'CS0246',
        workspaceDiagnostic: 'ProjectInputUnavailable',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'gap-scope-1',
      projectPath: proj,
      factType: 'AnalysisGap',
      ruleId: 'csharp.semantic.workspace.v1',
      evidenceTier: 'Tier4Unknown',
      filePath: proj,
      startLine: 1,
      properties: {
        diagnosticKind: 'ProjectInputUnavailable',
        diagnosticCode: 'CS0246',
        coverageEffect: 'Reduced',
      },
    }),
    // Enclosing MethodDeclared span L8..L31
    fact(scanId, commitSha, {
      factId: 'decl-check',
      factType: 'MethodDeclared',
      ruleId: 'csharp.syntax.declarations.v1',
      evidenceTier: 'Tier3SyntaxOrTextual',
      targetSymbol: 'Check',
      filePath: file,
      startLine: 8,
      endLine: 31,
      extractorId: 'csharp-syntax',
      extractorVersion: '0.6.0',
      properties: { name: 'Check' },
    }),
    // L20: stream.WriteByte((byte)1) -> inherited MemoryStream.WriteByte(byte)
    fact(scanId, commitSha, {
      factId: 'syn-edge-l20',
      factType: 'CallEdge',
      ruleId: 'csharp.syntax.callgraph.v1',
      evidenceTier: 'Tier3SyntaxOrTextual',
      sourceSymbol: 'Check',
      targetSymbol: 'WriteByte',
      filePath: file,
      startLine: 20,
      extractorId: 'csharp-syntax',
      extractorVersion: '0.6.0',
      properties: {
        callerName: 'Check',
        calleeName: 'WriteByte',
        callKind: 'SyntaxInvocation',
        occurrenceId: 'cs1-l20-writebyte-byte',
        startUtf16: '436',
        lengthUtf16: '25',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-edge-l20',
      projectPath: proj,
      factType: 'CallEdge',
      ruleId: 'csharp.semantic.callgraph.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::System.IO.MemoryStream.WriteByte(byte value)',
      filePath: file,
      startLine: 20,
      properties: {
        callKind: 'SemanticMethodInvocation',
        callerAssemblyName: 'App',
        calleeAssemblyName: 'System.Private.CoreLib',
        occurrenceId: 'cs1-l20-writebyte-byte',
        startUtf16: '436',
        lengthUtf16: '25',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-mi-l20',
      projectPath: proj,
      factType: 'MethodInvoked',
      ruleId: 'csharp.semantic.methodinvocation.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::System.IO.MemoryStream.WriteByte(byte value)',
      filePath: file,
      startLine: 20,
      properties: {
        calleeAssemblyName: 'System.Private.CoreLib',
        occurrenceId: 'cs1-l20-writebyte-byte',
        startUtf16: '436',
        lengthUtf16: '25',
      },
    }),
    // L21: stream.WriteByte("x") -> local Client.Buffer.WriteByte(string)
    fact(scanId, commitSha, {
      factId: 'syn-edge-l21',
      factType: 'CallEdge',
      ruleId: 'csharp.syntax.callgraph.v1',
      evidenceTier: 'Tier3SyntaxOrTextual',
      sourceSymbol: 'Check',
      targetSymbol: 'WriteByte',
      filePath: file,
      startLine: 21,
      extractorId: 'csharp-syntax',
      extractorVersion: '0.6.0',
      properties: {
        callerName: 'Check',
        calleeName: 'WriteByte',
        callKind: 'SyntaxInvocation',
        occurrenceId: 'cs1-l21-writebyte-string',
        startUtf16: '465',
        lengthUtf16: '21',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-edge-l21',
      projectPath: proj,
      factType: 'CallEdge',
      ruleId: 'csharp.semantic.callgraph.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::Client.Buffer.WriteByte(string label)',
      filePath: file,
      startLine: 21,
      properties: {
        callKind: 'SemanticMethodInvocation',
        callerAssemblyName: 'App',
        calleeAssemblyName: 'App',
        occurrenceId: 'cs1-l21-writebyte-string',
        startUtf16: '465',
        lengthUtf16: '21',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-mi-l21',
      projectPath: proj,
      factType: 'MethodInvoked',
      ruleId: 'csharp.semantic.methodinvocation.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::Client.Buffer.WriteByte(string label)',
      filePath: file,
      startLine: 21,
      properties: {
        calleeAssemblyName: 'App',
        occurrenceId: 'cs1-l21-writebyte-string',
        startUtf16: '465',
        lengthUtf16: '21',
      },
    }),
    // L23: late.Run() -> Tier4 InvocationUnresolved + Tier3 syntax name
    fact(scanId, commitSha, {
      factId: 'syn-edge-l23',
      factType: 'CallEdge',
      ruleId: 'csharp.syntax.callgraph.v1',
      evidenceTier: 'Tier3SyntaxOrTextual',
      sourceSymbol: 'Check',
      targetSymbol: 'Run',
      filePath: file,
      startLine: 23,
      extractorId: 'csharp-syntax',
      extractorVersion: '0.6.0',
      properties: {
        callerName: 'Check',
        calleeName: 'Run',
        callKind: 'SyntaxInvocation',
        occurrenceId: 'cs1-l23-late-run',
        startUtf16: '520',
        lengthUtf16: '10',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'unres-l23',
      projectPath: proj,
      factType: 'InvocationUnresolved',
      ruleId: 'csharp.workspace.unknown.v1',
      evidenceTier: 'Tier4Unknown',
      filePath: file,
      startLine: 23,
      properties: {
        occurrenceId: 'cs1-l23-late-run',
        startUtf16: '520',
        lengthUtf16: '10',
      },
    }),
    // L25: syntax-only object creation candidate (no semantic witness)
    fact(scanId, commitSha, {
      factId: 'syn-ctor-l25',
      factType: 'CallEdge',
      ruleId: 'csharp.syntax.callgraph.v1',
      evidenceTier: 'Tier3SyntaxOrTextual',
      sourceSymbol: 'Check',
      targetSymbol: 'InvalidOperationException',
      filePath: file,
      startLine: 25,
      extractorId: 'csharp-syntax',
      extractorVersion: '0.6.0',
      properties: {
        callerName: 'Check',
        calleeName: 'InvalidOperationException',
        callKind: 'SyntaxObjectCreation',
      },
    }),
    // L30: Two distinct same-line invocations Tools.One(); Tools.One();
    fact(scanId, commitSha, {
      factId: 'syn-edge-l30-a',
      factType: 'CallEdge',
      ruleId: 'csharp.syntax.callgraph.v1',
      evidenceTier: 'Tier3SyntaxOrTextual',
      sourceSymbol: 'Check',
      targetSymbol: 'One',
      filePath: file,
      startLine: 30,
      extractorId: 'csharp-syntax',
      extractorVersion: '0.6.0',
      properties: {
        callerName: 'Check',
        calleeName: 'One',
        callKind: 'SyntaxInvocation',
        occurrenceId: 'cs1-l30-occ-a',
        startUtf16: '632',
        lengthUtf16: '11',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-edge-l30-a',
      projectPath: proj,
      factType: 'CallEdge',
      ruleId: 'csharp.semantic.callgraph.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::PublicLib.Tools.One()',
      filePath: file,
      startLine: 30,
      properties: {
        callKind: 'SemanticMethodInvocation',
        callerAssemblyName: 'App',
        calleeAssemblyName: 'Lib',
        occurrenceId: 'cs1-l30-occ-a',
        startUtf16: '632',
        lengthUtf16: '11',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-mi-l30-a',
      projectPath: proj,
      factType: 'MethodInvoked',
      ruleId: 'csharp.semantic.methodinvocation.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::PublicLib.Tools.One()',
      filePath: file,
      startLine: 30,
      properties: {
        calleeAssemblyName: 'Lib',
        occurrenceId: 'cs1-l30-occ-a',
        startUtf16: '632',
        lengthUtf16: '11',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'syn-edge-l30-b',
      factType: 'CallEdge',
      ruleId: 'csharp.syntax.callgraph.v1',
      evidenceTier: 'Tier3SyntaxOrTextual',
      sourceSymbol: 'Check',
      targetSymbol: 'One',
      filePath: file,
      startLine: 30,
      extractorId: 'csharp-syntax',
      extractorVersion: '0.6.0',
      properties: {
        callerName: 'Check',
        calleeName: 'One',
        callKind: 'SyntaxInvocation',
        occurrenceId: 'cs1-l30-occ-b',
        startUtf16: '645',
        lengthUtf16: '11',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-edge-l30-b',
      projectPath: proj,
      factType: 'CallEdge',
      ruleId: 'csharp.semantic.callgraph.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::PublicLib.Tools.One()',
      filePath: file,
      startLine: 30,
      properties: {
        callKind: 'SemanticMethodInvocation',
        callerAssemblyName: 'App',
        calleeAssemblyName: 'Lib',
        occurrenceId: 'cs1-l30-occ-b',
        startUtf16: '645',
        lengthUtf16: '11',
      },
    }),
    fact(scanId, commitSha, {
      factId: 'sem-mi-l30-b',
      projectPath: proj,
      factType: 'MethodInvoked',
      ruleId: 'csharp.semantic.methodinvocation.v1',
      evidenceTier: 'Tier1Semantic',
      sourceSymbol: CALLER_SYM,
      targetSymbol: 'global::PublicLib.Tools.One()',
      filePath: file,
      startLine: 30,
      properties: {
        calleeAssemblyName: 'Lib',
        occurrenceId: 'cs1-l30-occ-b',
        startUtf16: '645',
        lengthUtf16: '11',
      },
    }),
  ];
}

test('strict JSON parser rejects duplicate keys at any depth', () => {
  assert.throws(() => parseStrictJson('{"a": 1, "a": 2}', 'dup-root'), /duplicate object key "a"/);
  assert.throws(() => parseStrictJson('{"nested": {"x": 1, "x": 3}}', 'dup-nested'), /duplicate object key "x"/);
  assert.throws(() => parseStrictJson('{"a": 1} trailing', 'trailing'), /trailing characters/);
  assert.deepEqual(parseStrictJson('{"b": [1, true, null, "ok"]}', 'valid'), { b: [1, true, null, 'ok'] });
});

test('SDK control preserves WriteByte overloads, same-line occurrences, Tier3 candidate, Tier4 unresolved, and scope gaps', () => {
  const scanDir = makeTempDir('proof1-sdk-scan-');
  const outA = makeTempDir('proof1-sdk-outA-');
  const outB = makeTempDir('proof1-sdk-outB-');
  try {
    writeSyntheticScan(scanDir);

    const loaded = loadScanEvidence(scanDir);
    const runA = generateProofArtifacts({
      scanDir,
      caller: CALLER_SYM,
      project: 'App/App.csproj',
      outDir: outA,
      expectedFixtureDigest: loaded.fixtureDigest,
    });
    const runB = generateProofArtifacts({
      scanDir,
      caller: CALLER_SYM,
      project: 'App/App.csproj',
      outDir: outB,
      expectedFixtureDigest: loaded.fixtureDigest,
    });

    // Gate 3: Byte-identical deterministic outputs across fresh runs
    assert.equal(runA.evidenceLedgerSha256, runB.evidenceLedgerSha256);
    assert.equal(runA.provenanceBundleSha256, runB.provenanceBundleSha256);
    assert.equal(runA.architectureIrSha256, runB.architectureIrSha256);
    assert.equal(runA.generatorSha256, computeGeneratorSha256());
    assert.deepEqual(
      fs.readFileSync(path.join(outA, 'evidence-ledger.json')),
      fs.readFileSync(path.join(outB, 'evidence-ledger.json')),
    );
    assert.deepEqual(
      fs.readFileSync(path.join(outA, 'provenance-bundle.json')),
      fs.readFileSync(path.join(outB, 'provenance-bundle.json')),
    );

    const ledger = JSON.parse(fs.readFileSync(path.join(outA, 'evidence-ledger.json'), 'utf8'));
    const bundle = JSON.parse(fs.readFileSync(path.join(outA, 'provenance-bundle.json'), 'utf8'));
    const ir = bundle.architectureIr;

    // Gate 2: Distinct WriteByte overloads preserved (byte vs string)
    const t1Targets = ledger.elements.components
      .filter((c) => c.classification === 'Tier1Semantic')
      .map((c) => c.targetSymbol);
    assert.ok(t1Targets.includes('global::System.IO.MemoryStream.WriteByte(byte value)'));
    assert.ok(t1Targets.includes('global::Client.Buffer.WriteByte(string label)'));

    // Gate 2: Two distinct same-line occurrences at L30 preserved with both semantic + syntax witnesses
    const l30Sites = ledger.sites.filter((s) => s.startLine === 30);
    assert.equal(l30Sites.length, 2);
    assert.deepEqual(
      l30Sites.map((s) => s.occurrenceId),
      ['cs1-l30-occ-a', 'cs1-l30-occ-b'],
    );
    assert.deepEqual(
      l30Sites.map((s) => s.startUtf16),
      [632, 645],
    );
    for (const s of l30Sites) {
      assert.equal(s.semanticCallWitnesses.length, 1);
      assert.equal(s.semanticMethodWitnesses.length, 1);
      assert.equal(s.syntaxCallWitnesses.length, 1);
    }

    // Epistemic invariants on Archify IR:
    // - No component uses type: "external" (prevents implying a real external dependency for gaps)
    // - All components suppress misleading role icons (icon: "none") and hide role legend
    assert.equal(ir.meta.legend.mode, 'hidden');
    for (const comp of ir.components) {
      assert.equal(comp.icon, 'none');
      assert.notEqual(comp.type, 'external');
    }

    // - Tier3 and Tier4 edges must be dashed and textually labeled; never default/emphasis
    for (const conn of ledger.elements.connections) {
      const irConn = ir.connections.find((c) => c.id === conn.id);
      assert.ok(irConn);
      if (conn.classification === 'Tier1Semantic') {
        assert.equal(irConn.variant, 'emphasis');
        assert.match(irConn.label, /\[T1\]/);
      } else if (conn.classification === 'Tier3SyntaxOrTextual') {
        assert.equal(irConn.variant, 'dashed');
        assert.match(irConn.label, /\[T3\]/);
      } else if (conn.classification === 'Tier4Unknown') {
        assert.equal(irConn.variant, 'dashed');
        assert.match(irConn.label, /\[T4\]/);
      }
    }

    // Scope-level gaps stay at scope level (not synthetic call edges)
    assert.equal(ledger.scopeGaps.length, 1);
    assert.equal(ledger.projectCoverage.length, 1);
    assert.equal(ledger.projectCoverage[0].load, 'partial');
    assert.equal(ir.connections.length, 5); // 3 Tier1 + 1 Tier3 ctor + 1 Tier4 unresolved
  } finally {
    fs.rmSync(scanDir, { recursive: true, force: true });
    fs.rmSync(outA, { recursive: true, force: true });
    fs.rmSync(outB, { recursive: true, force: true });
  }
});

test('refuses Tier1 promotion when semantic CallEdge lacks matching MethodInvoked witness', () => {
  const scanDir = makeTempDir('proof1-nomi-scan-');
  const outDir = makeTempDir('proof1-nomi-out-');
  try {
    const facts = [
      fact('scan-test-0001', TEST_COMMIT, {
        factId: 'sem-edge-only',
        projectPath: 'App/App.csproj',
        factType: 'CallEdge',
        ruleId: 'csharp.semantic.callgraph.v1',
        evidenceTier: 'Tier1Semantic',
        sourceSymbol: CALLER_SYM,
        targetSymbol: 'global::PublicLib.Tools.One()',
        filePath: 'App/Caller.cs',
        startLine: 10,
        properties: {
          callKind: 'SemanticMethodInvocation',
          occurrenceId: 'cs1-orphan-sem',
        },
      }),
    ];
    writeSyntheticScan(scanDir, { facts });
    generateProofArtifacts({ scanDir, caller: CALLER_SYM, outDir });
    const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
    assert.equal(ledger.siteCounts.tier1Semantic, 0);
    assert.equal(ledger.siteCounts.tier4Unresolved, 1);
  } finally {
    fs.rmSync(scanDir, { recursive: true, force: true });
    fs.rmSync(outDir, { recursive: true, force: true });
  }
});

test('enforces caps deterministically while preserving epistemic tier representation and exact omission records', () => {
  const scanDir = makeTempDir('proof1-cap-scan-');
  const outDir = makeTempDir('proof1-cap-out-');
  try {
    writeSyntheticScan(scanDir);
    // Cap at 4 components (caller + 3 targets) when 5 target groups exist (3 T1 + 1 T3 + 1 T4)
    generateProofArtifacts({
      scanDir,
      caller: CALLER_SYM,
      outDir,
      maxComponents: 4,
      maxConnections: 3,
    });
    const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
    const displayedTiers = new Set(ledger.elements.connections.map((c) => c.classification));
    assert.equal(ledger.elements.connections.length, 3);
    assert.ok(displayedTiers.has('Tier1Semantic'));
    assert.ok(displayedTiers.has('Tier3SyntaxOrTextual'));
    assert.ok(displayedTiers.has('Tier4Unknown'));
    assert.equal(ledger.omissions.omittedTargetCount, 2);
    assert.equal(ledger.omissions.omittedTargets.length, 2);
  } finally {
    fs.rmSync(scanDir, { recursive: true, force: true });
    fs.rmSync(outDir, { recursive: true, force: true });
  }
});

test('fail-closed on tampered bundle, wrong fixture digest, mismatched commit, and machine-local paths', () => {
  const scanDir = makeTempDir('proof1-fail-scan-');
  const outDir = makeTempDir('proof1-fail-out-');
  try {
    writeSyntheticScan(scanDir);
    // Wrong expected fixture digest must fail closed
    assert.throws(
      () =>
        generateProofArtifacts({
          scanDir,
          caller: CALLER_SYM,
          outDir,
          expectedFixtureDigest: '0'.repeat(64),
        }),
      /Trusted fixture digest mismatch/,
    );

    // Valid run, then tamper 1 character in evidence-ledger.json
    const freshOut = makeTempDir('proof1-tamper-out-');
    try {
      generateProofArtifacts({ scanDir, caller: CALLER_SYM, outDir: freshOut });
      const ledgerPath = path.join(freshOut, 'evidence-ledger.json');
      const original = fs.readFileSync(ledgerPath, 'utf8');
      fs.writeFileSync(ledgerPath, original.replace('synthetic-sdk-control', 'tampered-repo-name'), 'utf8');
      assert.throws(() => verifyBundleDirectory(freshOut), /Tamper detected/);
    } finally {
      fs.rmSync(freshOut, { recursive: true, force: true });
    }

    // Mismatched commit SHA inside facts.ndjson must fail closed
    const badCommitDir = makeTempDir('proof1-badcommit-');
    try {
      writeSyntheticScan(badCommitDir, {
        facts: [
          fact('scan-test-0001', '1'.repeat(40), {
            factId: 'bad-commit',
            factType: 'MethodDeclared',
            ruleId: 'csharp.syntax.declarations.v1',
            evidenceTier: 'Tier3SyntaxOrTextual',
            filePath: 'App/Caller.cs',
            startLine: 1,
          }),
        ],
      });
      assert.throws(() => loadScanEvidence(badCommitDir), /commitSha .* does not match/);
    } finally {
      fs.rmSync(badCommitDir, { recursive: true, force: true });
    }

    // Machine-local absolute path inside facts.ndjson must fail closed
    const badPathDir = makeTempDir('proof1-badpath-');
    try {
      writeSyntheticScan(badPathDir, {
        facts: [
          fact('scan-test-0001', TEST_COMMIT, {
            factId: 'abs-path',
            factType: 'MethodDeclared',
            ruleId: 'csharp.syntax.declarations.v1',
            evidenceTier: 'Tier3SyntaxOrTextual',
            filePath: ['', 'Users', 'example', 'private', 'Caller.cs'].join('/'),
            startLine: 1,
          }),
        ],
      });
      assert.throws(() => loadScanEvidence(badPathDir), /absolute path refused|unsafe or machine-local/);
    } finally {
      fs.rmSync(badPathDir, { recursive: true, force: true });
    }

    // Duplicate JSON key in facts.ndjson must fail closed
    const dupKeyDir = makeTempDir('proof1-dupkey-');
    try {
      writeSyntheticScan(dupKeyDir, {
        rawFactsText: '{"factId":"f1","factId":"f2","scanId":"scan-test-0001"}\n',
      });
      assert.throws(() => loadScanEvidence(dupKeyDir), /duplicate object key "factId"/);
    } finally {
      fs.rmSync(dupKeyDir, { recursive: true, force: true });
    }
  } finally {
    fs.rmSync(scanDir, { recursive: true, force: true });
    fs.rmSync(outDir, { recursive: true, force: true });
  }
});

test('preserves method name and enclosing MethodDeclared span when containing type is generic', () => {
  assert.equal(extractSimpleMethodName('global::Demo.Worker<T>.Run()'), 'Run');
  assert.equal(extractSimpleMethodName('global::Demo.Outer<System.String, System.Int32>.Inner<U>.Lookup<V>(V key)'), 'Lookup');
  assert.equal(extractSimpleMethodName('global::Demo.Plain.Check(int x)'), 'Check');

  const scanDir = makeTempDir('proof1-generic-scan-');
  const outDir = makeTempDir('proof1-generic-out-');
  const genericCaller = 'global::Demo.Worker<T>.Run()';
  try {
    const facts = [
      // Declaration spans L10..L30; semantic call is at L20, unresolved at L25, syntax-only at L28
      fact('scan-test-0001', TEST_COMMIT, {
        factId: 'decl-generic-run',
        factType: 'MethodDeclared',
        ruleId: 'csharp.syntax.declarations.v1',
        evidenceTier: 'Tier3SyntaxOrTextual',
        targetSymbol: 'Run',
        filePath: 'App/Worker.cs',
        startLine: 10,
        endLine: 30,
        extractorId: 'csharp-syntax',
        extractorVersion: '0.6.0',
        properties: { name: 'Run' },
      }),
      fact('scan-test-0001', TEST_COMMIT, {
        factId: 'sem-edge-l20',
        projectPath: 'App/App.csproj',
        factType: 'CallEdge',
        ruleId: 'csharp.semantic.callgraph.v1',
        evidenceTier: 'Tier1Semantic',
        sourceSymbol: genericCaller,
        targetSymbol: 'global::Demo.Helper<System.String>.Format<T>(T value)',
        filePath: 'App/Worker.cs',
        startLine: 20,
        properties: {
          callKind: 'SemanticMethodInvocation',
          callerAssemblyName: 'App',
          calleeAssemblyName: 'App',
          occurrenceId: 'cs1-gen-l20',
          startUtf16: '200',
          lengthUtf16: '12',
        },
      }),
      fact('scan-test-0001', TEST_COMMIT, {
        factId: 'sem-mi-l20',
        projectPath: 'App/App.csproj',
        factType: 'MethodInvoked',
        ruleId: 'csharp.semantic.methodinvocation.v1',
        evidenceTier: 'Tier1Semantic',
        sourceSymbol: genericCaller,
        targetSymbol: 'global::Demo.Helper<System.String>.Format<T>(T value)',
        filePath: 'App/Worker.cs',
        startLine: 20,
        properties: {
          calleeAssemblyName: 'App',
          occurrenceId: 'cs1-gen-l20',
          startUtf16: '200',
          lengthUtf16: '12',
        },
      }),
      fact('scan-test-0001', TEST_COMMIT, {
        factId: 'unres-l25',
        projectPath: 'App/App.csproj',
        factType: 'InvocationUnresolved',
        ruleId: 'csharp.workspace.unknown.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: 'App/Worker.cs',
        startLine: 25,
        properties: {
          occurrenceId: 'cs1-gen-l25',
          startUtf16: '250',
          lengthUtf16: '9',
        },
      }),
      fact('scan-test-0001', TEST_COMMIT, {
        factId: 'syn-l28',
        factType: 'CallEdge',
        ruleId: 'csharp.syntax.callgraph.v1',
        evidenceTier: 'Tier3SyntaxOrTextual',
        sourceSymbol: 'Run',
        targetSymbol: 'FallbackCall',
        filePath: 'App/Worker.cs',
        startLine: 28,
        extractorId: 'csharp-syntax',
        extractorVersion: '0.6.0',
        properties: {
          callerName: 'Run',
          calleeName: 'FallbackCall',
          callKind: 'SyntaxInvocation',
          occurrenceId: 'cs1-gen-l28',
          startUtf16: '280',
          lengthUtf16: '14',
        },
      }),
    ];
    writeSyntheticScan(scanDir, { facts });
    generateProofArtifacts({ scanDir, caller: genericCaller, project: 'App/App.csproj', outDir });
    const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
    const bundle = JSON.parse(fs.readFileSync(path.join(outDir, 'provenance-bundle.json'), 'utf8'));
    assert.equal(ledger.caller.simpleName, 'Run');
    assert.equal(ledger.caller.spanProvenance, 'MethodDeclared');
    assert.equal(ledger.caller.startLine, 10);
    assert.equal(ledger.caller.endLine, 30);
    assert.equal(ledger.siteCounts.tier1Semantic, 1);
    assert.equal(ledger.siteCounts.tier3SyntaxOnly, 1);
    assert.equal(ledger.siteCounts.tier4Unresolved, 1);
    // Sibling invariant check: generic target type with dotted type arg renders clean label
    const t1Comp = bundle.architectureIr.components.find((c) => c.id === 't1_1');
    assert.equal(t1Comp.label, 'Format<T>(T)');
    assert.match(t1Comp.sublabel, /Helper<String>/);
  } finally {
    fs.rmSync(scanDir, { recursive: true, force: true });
    fs.rmSync(outDir, { recursive: true, force: true });
  }
});

test('refuses absolute, traversal, or non-html portableOutput and unsafe project filters', () => {
  const scanDir = makeTempDir('proof1-port-scan-');
  const outDir = makeTempDir('proof1-port-out-');
  try {
    writeSyntheticScan(scanDir);
    for (const badOutput of [
      '/tmp/private-report.html',
      '../escape.html',
      'reports/not-html.txt',
      'C:\\temp\\report.html',
    ]) {
      assert.throws(
        () =>
          generateProofArtifacts({
            scanDir,
            caller: CALLER_SYM,
            outDir: path.join(outDir, sha256Hex(badOutput).slice(0, 8)),
            portableOutput: badOutput,
          }),
        /absolute path refused|unsafe or machine-local|must end in \.html/,
      );
    }
    assert.throws(
      () =>
        generateProofArtifacts({
          scanDir,
          caller: CALLER_SYM,
          project: '/tmp/private.csproj',
          outDir: path.join(outDir, 'bad-proj'),
        }),
      /absolute path refused|unsafe or machine-local/,
    );
  } finally {
    fs.rmSync(scanDir, { recursive: true, force: true });
    fs.rmSync(outDir, { recursive: true, force: true });
  }
});

test('optional live Archify 3.3.5 showcase validate + finalize gate (when ARCHIFY_BIN is set)', async (t) => {
  const archifyBin = process.env.ARCHIFY_BIN;
  if (!archifyBin || !fs.existsSync(archifyBin)) {
    t.skip('Set ARCHIFY_BIN=/path/to/archify/bin/archify.mjs to run live Archify finalize check.');
    return;
  }
  const scanDir = makeTempDir('proof1-archify-scan-');
  const outDir = makeTempDir('proof1-archify-out-');
  try {
    writeSyntheticScan(scanDir);
    const result = generateProofArtifacts({
      scanDir,
      caller: CALLER_SYM,
      project: 'App/App.csproj',
      outDir,
      qualityProfile: 'showcase',
      render: true,
      archifyBin,
    });
    const runRecord = result.renderResult.runRecord;
    assert.equal(runRecord.inputIrUnmodified, true);
    assert.equal(runRecord.finalizeStatus, 'pass');
    assert.equal(runRecord.generatorSha256, result.generatorSha256);
    assert.equal(runRecord.boundedInputSha256, result.boundedInputSha256);
    assert.equal(runRecord.evidenceLedgerSha256, result.evidenceLedgerSha256);
    assert.match(runRecord.archifyCliSha256, /^[0-9a-f]{64}$/);
    assert.equal(runRecord.offlineEnv.ARCHIFY_UPDATE_CHECK_DISABLED, '1');
    assert.ok(fs.existsSync(result.renderResult.htmlPath));

    // Tampering with render/run-record.json generatorSha256 must fail verifyBundleDirectory
    const runRecordPath = result.renderResult.runRecordPath;
    const rawRunRecord = fs.readFileSync(runRecordPath, 'utf8');
    fs.writeFileSync(
      runRecordPath,
      rawRunRecord.replace(result.generatorSha256, '0'.repeat(64)),
      'utf8',
    );
    assert.throws(() => verifyBundleDirectory(outDir), /Tamper detected: render\/run-record\.json generatorSha256/);
  } finally {
    fs.rmSync(scanDir, { recursive: true, force: true });
    fs.rmSync(outDir, { recursive: true, force: true });
  }
});
