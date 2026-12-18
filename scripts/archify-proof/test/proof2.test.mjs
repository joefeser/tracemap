import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { sha256Hex } from '../lib/strict-json.mjs';
import {
  generateSqlProofArtifacts,
  verifySqlBundleDirectory,
} from '../tracemap-sql-to-archify.mjs';

function makeTempDir(prefix) {
  return fs.mkdtempSync(path.join(os.tmpdir(), prefix));
}

function writeNativeScanFixture(dir, { manifest, facts, sliceReceipt = null }) {
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, 'scan-manifest.json'), `${JSON.stringify(manifest, null, 2)}\n`, 'utf8');
  fs.writeFileSync(
    path.join(dir, 'facts.ndjson'),
    `${facts.map((f) => JSON.stringify(f)).join('\n')}\n`,
    'utf8',
  );
  let sliceReceiptPath = null;
  if (sliceReceipt) {
    sliceReceiptPath = path.join(dir, 'public-slice.json');
    fs.writeFileSync(sliceReceiptPath, `${JSON.stringify(sliceReceipt, null, 2)}\n`, 'utf8');
  }
  return { scanDir: dir, sliceReceiptPath };
}

function buildDnnLikeNativeFixture(rootDir) {
  const commitSha = '33b8fbe440ab665b8423599789db1f34d2a500fc';
  const scanId = 'scan-dnn-sql-test';
  const upstream = 'https://github.com/dnnsoftware/Dnn.Platform.git';
  const manifest = {
    scanId,
    commitSha,
    analysisLevel: 'Level3SyntaxAnalysis',
    buildStatus: 'NotRun',
    remoteUrl: upstream,
  };
  const files = {
    'DNN Platform/Library/Data/DataProvider.cs': sha256Hex('DataProvider'),
    'DNN Platform/Library/Data/PetaPoco/PetaPocoHelper.cs': sha256Hex('PetaPocoHelper'),
    'DNN Platform/Library/Data/SqlDatabaseConnectionProvider.cs': sha256Hex('SqlDbConn'),
    'DNN Platform/Website/Providers/DataProviders/SqlDataProvider/DotNetNuke.Schema.SqlDataProvider':
      sha256Hex('SqlSchema'),
    'LICENSE': sha256Hex('MIT'),
    'NOTICE.md': sha256Hex('NOTICE'),
  };
  const bounded = { files, release: 'v9.13.8', revision: commitSha, upstream };
  const sliceReceipt = {
    ...bounded,
    generatorSha256: sha256Hex('public_slice.py'),
    boundedInputSha256: sha256Hex(JSON.stringify(bounded)),
  };

  const baseEv = (filePath, line, extractorId = 'database-op') => ({
    filePath,
    startLine: line,
    endLine: line,
    extractorId,
    extractorVersion: '1.0.0',
  });

  const facts = [
    {
      factId: 'fact-repo-1',
      scanId,
      commitSha,
      factType: 'RepoScanned',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: baseEv(null, 0, 'repo-manifest'),
      properties: { fileCount: '4' },
    },
    {
      factId: 'fact-inv-1',
      scanId,
      commitSha,
      factType: 'FileInventoried',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: baseEv('DNN Platform/Library/Data/DataProvider.cs', 1, 'repo-manifest'),
      properties: {},
    },
    {
      factId: 'fact-inv-2',
      scanId,
      commitSha,
      factType: 'FileInventoried',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: baseEv('DNN Platform/Library/Data/PetaPoco/PetaPocoHelper.cs', 1, 'repo-manifest'),
      properties: {},
    },
    {
      factId: 'fact-inv-3',
      scanId,
      commitSha,
      factType: 'FileInventoried',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: baseEv('DNN Platform/Library/Data/SqlDatabaseConnectionProvider.cs', 1, 'repo-manifest'),
      properties: {},
    },
    {
      factId: 'fact-inv-4',
      scanId,
      commitSha,
      factType: 'FileInventoried',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: baseEv('public-slice.json', 1, 'repo-manifest'),
      properties: {},
    },
    {
      factId: 'fact-db-1',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: baseEv('DNN Platform/Library/Data/PetaPoco/PetaPocoHelper.cs', 80),
      properties: {
        methodName: 'ExecuteNonQuery',
        operationKind: 'execute-candidate',
        commandTextAvailability: 'unavailable',
        receiverType: 'System.Data.SqlClient.SqlCommand',
      },
    },
    {
      factId: 'fact-db-2',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: baseEv('DNN Platform/Library/Data/PetaPoco/PetaPocoHelper.cs', 125),
      properties: {
        methodName: 'ExecuteNonQuery',
        operationKind: 'execute-candidate',
        commandTextAvailability: 'unavailable',
        receiverType: 'System.Data.SqlClient.SqlCommand',
      },
    },
    {
      factId: 'fact-db-3',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: baseEv('DNN Platform/Library/Data/SqlDatabaseConnectionProvider.cs', 28),
      properties: {
        methodName: 'ExecuteNonQuery',
        operationKind: 'execute-candidate',
        commandTextAvailability: 'unavailable',
        receiverType: 'System.Data.SqlClient.SqlCommand',
      },
    },
    {
      factId: 'fact-gap-1',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'csharp.semantic.workspace.v1',
      evidence: baseEv(null, 0, 'workspace'),
      properties: { reason: 'No project file found' },
    },
  ];

  return writeNativeScanFixture(rootDir, { manifest, facts, sliceReceipt });
}

function buildLocalSourceBindingFixture(rootDir, { visibility = 'local-only' } = {}) {
  const h = (label) => sha256Hex(label);
  const commitSha = '33b8fbe440ab665b8423599789db1f34d2a500fc';
  const binding = {
    version: 'sqlserver-source-binding/1',
    visibility,
    generatorSha256: h('gen'),
    boundedInputSha256: h('bounded'),
    extractorVersion: 'sqlserver-source-binding/1',
    ruleId: 'database.sqlserver.source-procedure-candidate.v1',
    tier: 'Tier3SyntaxOrTextual',
    sourceParserVersion: 'Microsoft.CodeAnalysis.CSharp/5.3.0.0',
    sourceParserSha256: h('roslyn'),
    sqlEvidenceSha256: h('sqlev'),
    sqlGeneratorSha256: h('gen'),
    sqlParserSha256: h('scriptdom'),
    coverage: 'partial',
    verdict: 'no-aggregate-clean-verdict',
    status: 'conditional-profile-candidate',
    procedureName: 'GetRoleGroups',
    sqlObjectId: 'sql-proc-1',
    input: {
      version: 'sqlserver-source-binding-input/1',
      visibility: 'local-only',
      repository: 'dnn',
      commitSha,
      profile: 'dnn-reader-wrapper/1',
      dispatchValuesOrigin: 'review-scenario',
      template: {
        databaseOwner: 'dbo',
        objectQualifier: 'DnnTrial_',
        valuesOrigin: 'review-scenario',
      },
    },
    sqlEvidence: {
      version: 'sqlserver-local-selected-definitions/1',
      visibility: 'local-only',
      claimLevel: 'offline-definitions-not-deployment-or-call-binding',
      parserVersion: 'Microsoft.SqlServer.TransactSql.ScriptDom/170.191.0',
      input: {
        contextRepository: 'dnn',
        contextCommitSha: commitSha,
      },
      objects: [
        {
          id: 'sql-tbl-1',
          kind: 'table',
          schema: 'dbo',
          name: 'DnnTrial_RoleGroups',
          ruleId: 'database.sqlserver.local-definitions.v1',
          tier: 'Tier2Structural',
          span: { filePath: 'DotNetNuke.Schema.SqlDataProvider', startLine: 7127, endLine: 7137 },
          parameters: [],
          table: { columns: [{ name: 'RoleGroupID' }, { name: 'PortalID' }] },
          resultShape: null,
        },
        {
          id: 'sql-proc-1',
          kind: 'procedure',
          schema: 'dbo',
          name: 'DnnTrial_GetRoleGroups',
          ruleId: 'database.sqlserver.local-definitions.v1',
          tier: 'Tier2Structural',
          span: { filePath: 'DotNetNuke.Schema.SqlDataProvider', startLine: 19151, endLine: 19157 },
          parameters: [{ name: '@PortalID', declaredType: 'int', direction: 'input' }],
          table: null,
          resultShape: { completeness: 'unknown', unknownReason: 'selected-script-context-not-modeled' },
        },
      ],
      dependencies: [
        {
          sourceId: 'sql-proc-1',
          targetId: 'sql-tbl-1',
          kind: 'relation',
          schema: 'dbo',
          name: 'DnnTrial_RoleGroups',
          resolution: 'declared-definition-only',
          ruleId: 'database.sqlserver.local-definition-reference.v1',
          tier: 'Tier2Structural',
          span: { filePath: 'DotNetNuke.Schema.SqlDataProvider', startLine: 19155, endLine: 19155 },
        },
      ],
      gaps: [
        {
          kind: 'select-star-unsupported',
          ruleId: 'database.sqlserver.local-definitions.v1',
          tier: 'Tier4Unknown',
          span: { filePath: 'DotNetNuke.Schema.SqlDataProvider', startLine: 19154, endLine: 19154 },
        },
      ],
      limitations: ['Selected procedure result shapes remain unknown.'],
    },
    observations: [
      {
        role: 'entry',
        status: 'profile-shape-supported',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier3SyntaxOrTextual',
        typeName: 'DotNetNuke.Data.DataProvider',
        methodName: 'GetRoleGroups',
        sourceFileSha256: h('entry-f'),
        methodSyntaxSha256: h('entry-m'),
        span: { filePath: 'Data/DataProvider.cs', startLine: 1917, endLine: 1920 },
      },
      {
        role: 'provider',
        status: 'profile-shape-supported',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier3SyntaxOrTextual',
        typeName: 'DotNetNuke.Data.SqlDataProvider',
        methodName: 'ExecuteReader',
        sourceFileSha256: h('prov-f'),
        methodSyntaxSha256: h('prov-m'),
        span: { filePath: 'Data/SqlDataProvider.cs', startLine: 72, endLine: 75 },
      },
      {
        role: 'connection',
        status: 'profile-shape-supported',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier3SyntaxOrTextual',
        typeName: 'DotNetNuke.Data.SqlDatabaseConnectionProvider',
        methodName: 'ExecuteReader',
        sourceFileSha256: h('conn-f'),
        methodSyntaxSha256: h('conn-m'),
        span: { filePath: 'Data/SqlDatabaseConnectionProvider.cs', startLine: 51, endLine: 54 },
      },
      {
        role: 'helper',
        status: 'profile-shape-supported',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier3SyntaxOrTextual',
        typeName: 'DotNetNuke.Data.PetaPoco.PetaPocoHelper',
        methodName: 'ExecuteReader',
        sourceFileSha256: h('help-f'),
        methodSyntaxSha256: h('help-m'),
        span: { filePath: 'Data/PetaPoco/PetaPocoHelper.cs', startLine: 143, endLine: 171 },
      },
      {
        role: 'formatter',
        status: 'profile-shape-supported',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier3SyntaxOrTextual',
        typeName: 'DotNetNuke.Data.DataUtil',
        methodName: 'GenerateExecuteStoredProcedureSql',
        sourceFileSha256: h('fmt-f'),
        methodSyntaxSha256: h('fmt-m'),
        span: { filePath: 'Data/DataUtil.cs', startLine: 18, endLine: 47 },
      },
    ],
    parameters: [
      {
        status: 'conditional-positional-candidate',
        sourceName: 'portalId',
        sourceOrdinal: 0,
        sourceType: 'int',
        sqlObjectId: 'sql-proc-1',
        sqlName: '@PortalID',
        sqlOrdinal: 0,
        declaredSqlType: 'int',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier3SyntaxOrTextual',
        sourceSpan: { filePath: 'Data/DataProvider.cs', startLine: 1917, endLine: 1917 },
        sqlSpan: { filePath: 'DotNetNuke.Schema.SqlDataProvider', startLine: 19152, endLine: 19152 },
      },
    ],
    gaps: [
      {
        kind: 'virtual-provider-dispatch-unverified',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier4Unknown',
        role: null,
        span: null,
      },
      {
        kind: 'external-petapoco-parameter-and-command-transport-unverified',
        ruleId: 'database.sqlserver.source-procedure-candidate.v1',
        tier: 'Tier4Unknown',
        role: null,
        span: null,
      },
    ],
    limitations: ['Local-only conditional AST candidate; never compiler-resolved or executed.'],
  };
  fs.mkdirSync(rootDir, { recursive: true });
  const filePath = path.join(rootDir, 'binding.local.json');
  fs.writeFileSync(filePath, `${JSON.stringify(binding, null, 2)}\n`, 'utf8');
  return filePath;
}

test('native DNN SQL scan keeps absent SQL join absent and attributes outside-inventory files via slice receipt', () => {
  const tmp = makeTempDir('tracemap-proof2-native-');
  const { scanDir, sliceReceiptPath } = buildDnnLikeNativeFixture(path.join(tmp, 'scan'));
  const outA = path.join(tmp, 'out-a');
  const outB = path.join(tmp, 'out-b');

  const resA = generateSqlProofArtifacts({
    mode: 'native-scan',
    scanDir,
    sliceReceiptPath,
    outDir: outA,
  });
  const resB = generateSqlProofArtifacts({
    mode: 'native-scan',
    scanDir,
    sliceReceiptPath,
    outDir: outB,
  });

  // Determinism across fresh output directories
  assert.equal(
    fs.readFileSync(path.join(outA, 'evidence-ledger.json'), 'utf8'),
    fs.readFileSync(path.join(outB, 'evidence-ledger.json'), 'utf8'),
  );
  assert.equal(
    fs.readFileSync(path.join(outA, 'provenance-bundle.json'), 'utf8'),
    fs.readFileSync(path.join(outB, 'provenance-bundle.json'), 'utf8'),
  );

  const bundle = JSON.parse(fs.readFileSync(path.join(outA, 'provenance-bundle.json'), 'utf8'));
  const ledger = JSON.parse(fs.readFileSync(path.join(outA, 'evidence-ledger.json'), 'utf8'));
  const ir = bundle.dataflowIr;

  assert.equal(ir.diagram_type, 'dataflow');
  assert.equal(ledger.sqlSummary.admittedSqlJoinCount, 0);
  assert.equal(ledger.sqlSummary.databaseOperationCandidateCount, 3);
  assert.equal(ledger.outsideNativeInventory.length, 3);
  assert.ok(
    ledger.outsideNativeInventory.some((f) => f.filePath.endsWith('DotNetNuke.Schema.SqlDataProvider')),
  );

  // Absence stays absent: zero incoming flows to absent_sql_join or outside_native_inventory
  assert.equal(
    ir.flows.filter((f) => f.to === 'absent_sql_join' || f.to === 'outside_native_inventory').length,
    0,
  );
  // Legend never says "async batch"
  assert.equal(ir.meta.legend.entries.dashed.label, 'Tier3 syntax candidate');
  assert.ok(!JSON.stringify(ir).toLowerCase().includes('async batch'));
  // No fabricated per-file AnalysisGap for .SqlDataProvider
  assert.equal(ledger.scopeGaps.totalAnalysisGaps, 1);
  assert.equal(resA.verification.ok, true);
  assert.equal(resB.verification.ok, true);
});

test('local-only conditional source binding preserves Tier3 status, local-only visibility, and Tier4 gaps', () => {
  const tmp = makeTempDir('tracemap-proof2-binding-');
  const bindingPath = buildLocalSourceBindingFixture(path.join(tmp, 'in'));
  const outA = path.join(tmp, 'out-a');
  const outB = path.join(tmp, 'out-b');

  const resA = generateSqlProofArtifacts({
    mode: 'source-binding',
    bindingJsonPath: bindingPath,
    outDir: outA,
  });
  const resB = generateSqlProofArtifacts({
    mode: 'source-binding',
    bindingJsonPath: bindingPath,
    outDir: outB,
  });

  assert.equal(resA.visibility, 'local-only');
  assert.equal(
    fs.readFileSync(path.join(outA, 'provenance-bundle.json'), 'utf8'),
    fs.readFileSync(path.join(outB, 'provenance-bundle.json'), 'utf8'),
  );

  const bundle = JSON.parse(fs.readFileSync(path.join(outA, 'provenance-bundle.json'), 'utf8'));
  const ledger = JSON.parse(fs.readFileSync(path.join(outA, 'evidence-ledger.json'), 'utf8'));
  const ir = bundle.dataflowIr;

  assert.equal(ir.stages.length, 5);
  assert.equal(ir.nodes.length, 7);
  assert.equal(ir.flows.length, 6);
  // First 5 hops (AST wrapper + conditional procedure binding) must stay dashed Tier3
  for (const edge of ledger.edges.slice(0, 5)) {
    assert.equal(edge.tier, 'Tier3SyntaxOrTextual');
  }
  assert.equal(ledger.edges[5].tier, 'Tier2Structural');
  assert.equal(ledger.gaps.totalGaps, 3);
  assert.equal(ir.meta.legend.entries.dashed.label, 'Tier3 conditional AST candidate');
  assert.equal(ir.meta.legend.entries.default.label, 'Tier2 declared SQL ref');
  assert.ok(!JSON.stringify(ir).toLowerCase().includes('async batch'));
  assert.equal(resB.verification.ok, true);
});

test('refuses non-local binding visibility, duplicate JSON keys, digest mismatch, and machine-local paths', () => {
  const tmp = makeTempDir('tracemap-proof2-refuse-');

  // 1. Non-local visibility on binding.local.json must fail closed
  const badVisPath = buildLocalSourceBindingFixture(path.join(tmp, 'bad-vis'), {
    visibility: 'public',
  });
  assert.throws(
    () =>
      generateSqlProofArtifacts({
        mode: 'source-binding',
        bindingJsonPath: badVisPath,
        outDir: path.join(tmp, 'out-bad-vis'),
      }),
    /expected visibility "local-only"/,
  );

  // 2. Duplicate JSON keys in binding report must fail closed
  const dupPath = path.join(tmp, 'dup.json');
  fs.writeFileSync(dupPath, '{"version":"sqlserver-source-binding/1","version":"sqlserver-source-binding/1"}\n', 'utf8');
  assert.throws(
    () =>
      generateSqlProofArtifacts({
        mode: 'source-binding',
        bindingJsonPath: dupPath,
        outDir: path.join(tmp, 'out-dup'),
      }),
    /duplicate object key "version"/,
  );

  // 3. Expected fixture digest mismatch must fail closed
  const goodBinding = buildLocalSourceBindingFixture(path.join(tmp, 'good'));
  assert.throws(
    () =>
      generateSqlProofArtifacts({
        mode: 'source-binding',
        bindingJsonPath: goodBinding,
        expectedFixtureDigest: '0'.repeat(64),
        outDir: path.join(tmp, 'out-mismatch'),
      }),
    /Binding digest mismatch/,
  );

  // 4. Machine-local path inside portableOutput must fail closed
  const privateOutputPath = ['', 'tmp', 'private-sql-report.html'].join('/');
  assert.throws(
    () =>
      generateSqlProofArtifacts({
        mode: 'source-binding',
        bindingJsonPath: goodBinding,
        portableOutput: privateOutputPath,
        outDir: path.join(tmp, 'out-priv'),
      }),
    /absolute path refused|unsafe or machine-local path refused/,
  );
});

test('verifySqlBundleDirectory fails closed on tampered ledger, IR, or run-record', () => {
  const tmp = makeTempDir('tracemap-proof2-tamper-');
  const bindingPath = buildLocalSourceBindingFixture(path.join(tmp, 'in'));
  const outDir = path.join(tmp, 'out');
  generateSqlProofArtifacts({
    mode: 'source-binding',
    bindingJsonPath: bindingPath,
    outDir,
  });

  // Tamper evidence-ledger.json
  const ledgerPath = path.join(outDir, 'evidence-ledger.json');
  const originalLedger = fs.readFileSync(ledgerPath, 'utf8');
  fs.writeFileSync(ledgerPath, `${originalLedger} `, 'utf8');
  assert.throws(() => verifySqlBundleDirectory(outDir), /Tamper detected/);
  fs.writeFileSync(ledgerPath, originalLedger, 'utf8');

  // Tamper render/run-record.json
  const renderDir = path.join(outDir, 'render');
  fs.mkdirSync(renderDir, { recursive: true });
  fs.writeFileSync(
    path.join(renderDir, 'run-record.json'),
    JSON.stringify({ generatorSha256: '0'.repeat(64) }),
    'utf8',
  );
  assert.throws(() => verifySqlBundleDirectory(outDir), /Tamper detected/);
});

test('compiled semantic SQL control enforces 5-row stage ceiling and attaches paired Tier4 gaps', () => {
  const tmp = makeTempDir('tracemap-proof2-semantic-');
  const scanId = 'scan-sdk-sql-test';
  const commitSha = 'a'.repeat(40);
  const manifest = {
    scanId,
    commitSha,
    analysisLevel: 'Level1SemanticAnalysis',
    buildStatus: 'Succeeded',
    remoteUrl: null,
  };
  const facts = [
    {
      factId: 'fact-repo',
      scanId,
      commitSha,
      factType: 'RepoScanned',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: { filePath: null, startLine: 0, endLine: 0, extractorId: 'm', extractorVersion: '1' },
      properties: { fileCount: '1' },
    },
  ];
  for (let i = 1; i <= 7; i += 1) {
    facts.push({
      factId: `fact-op-${i}`,
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Contracts.cs', startLine: i * 10, endLine: i * 10, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: `string Contracts.Op${i}()`,
        methodName: i === 7 ? 'ExecuteScalar' : 'ExecuteReader',
        operationKind: i === 7 ? 'scalar-candidate' : 'select-candidate',
        commandTypeEvidence: 'StoredProcedure',
        commandTextAvailability: i === 7 ? 'dynamic' : 'hash-only-constant',
        commandTextHash: i === 7 ? '' : sha256Hex(`proc-${i}`),
        targetIdentityStatus: 'unavailable',
      },
    });
    facts.push({
      factId: `fact-gap-target-${i}`,
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Contracts.cs', startLine: i * 10, endLine: i * 10, extractorId: 'db', extractorVersion: '1' },
      properties: { classification: 'DatabaseOperationTargetUnavailable' },
    });
  }
  facts.push({
    factId: 'fact-gap-dyn',
    scanId,
    commitSha,
    factType: 'AnalysisGap',
    evidenceTier: 'Tier4Unknown',
    ruleId: 'database.sql.text.v1',
    evidence: { filePath: 'csharp/Contracts.cs', startLine: 70, endLine: 70, extractorId: 'sql', extractorVersion: '1' },
    properties: { gapKind: 'dynamic-sql-boundary', dynamicReason: 'non-literal-sql-argument' },
  });

  const { scanDir } = writeNativeScanFixture(path.join(tmp, 'scan'), { manifest, facts });
  const outDir = path.join(tmp, 'out');
  generateSqlProofArtifacts({ mode: 'native-scan', scanDir, outDir });

  const bundle = JSON.parse(fs.readFileSync(path.join(outDir, 'provenance-bundle.json'), 'utf8'));
  const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
  for (const node of bundle.dataflowIr.nodes) {
    assert.ok(node.row >= 0 && node.row <= 4, `Node ${node.id} row ${node.row} exceeded 0..4`);
  }
  assert.ok(ledger.omissions.omittedSourceCount > 0, 'Expected omitted callers recorded when > 5 rows');
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.id === 'gap_target_unavailable'));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.id === 'gap_dynamic_sql'));
  assert.equal(bundle.dataflowIr.meta.legend.entries.emphasis.label, 'Tier1 ADO.NET op');
  assert.equal(bundle.dataflowIr.meta.legend.entries.security.label, 'Tier4 TraceMap gap');
});

const ARCHIFY_BIN = process.env.ARCHIFY_BIN || null;

test('boundedInputSha256 hashes privacy-projected evidence only and ignores discarded manifest metadata', () => {
  const tmp = makeTempDir('tracemap-proof2-privacy-hash-');
  const fixA = buildDnnLikeNativeFixture(path.join(tmp, 'scan-a'));
  const fixB = buildDnnLikeNativeFixture(path.join(tmp, 'scan-b'));

  // Inject an unprojected private metadata field into scan-b's raw scan-manifest.json
  const manifestBPath = path.join(fixB.scanDir, 'scan-manifest.json');
  const manifestB = JSON.parse(fs.readFileSync(manifestBPath, 'utf8'));
  manifestB.localMachineNote = 'private-workstation-metadata-should-not-affect-shareable-hash';
  fs.writeFileSync(manifestBPath, `${JSON.stringify(manifestB, null, 2)}\n`, 'utf8');

  const outA = path.join(tmp, 'out-a');
  const outB = path.join(tmp, 'out-b');
  const resA = generateSqlProofArtifacts({
    mode: 'native-scan',
    scanDir: fixA.scanDir,
    sliceReceiptPath: fixA.sliceReceiptPath,
    outDir: outA,
  });
  const resB = generateSqlProofArtifacts({
    mode: 'native-scan',
    scanDir: fixB.scanDir,
    sliceReceiptPath: fixB.sliceReceiptPath,
    outDir: outB,
  });

  // Raw fixture digests differ because scan-b has extra raw bytes,
  // but shareable boundedInputSha256 and ledger/bundle bytes stay identical!
  assert.notEqual(resA.fixtureDigest, resB.fixtureDigest);
  assert.equal(resA.boundedInputSha256, resB.boundedInputSha256);
  assert.equal(
    fs.readFileSync(path.join(outA, 'evidence-ledger.json'), 'utf8'),
    fs.readFileSync(path.join(outB, 'evidence-ledger.json'), 'utf8'),
  );
  const ledgerText = fs.readFileSync(path.join(outA, 'evidence-ledger.json'), 'utf8');
  assert.ok(!ledgerText.includes('manifestSha256'));
  assert.ok(!ledgerText.includes('factsSha256'));
});

test('partial source-binding with null sqlObjectId, unsupported helper, and Tier4Unknown null span/hash stays valid', () => {
  const tmp = makeTempDir('tracemap-proof2-partial-binding-');
  const bindingPath = buildLocalSourceBindingFixture(path.join(tmp, 'in'));
  const raw = JSON.parse(fs.readFileSync(bindingPath, 'utf8'));
  raw.status = 'unknown';
  raw.sqlObjectId = null;
  raw.parameters = [];
  // Mark connection as Tier4Unknown with null span & null methodSyntaxSha256 (valid partial producer output)
  raw.observations[2].tier = 'Tier4Unknown';
  raw.observations[2].status = 'method-unavailable';
  raw.observations[2].methodSyntaxSha256 = null;
  raw.observations[2].span = null;
  // Mark helper as profile-shape-unsupported
  raw.observations[3].status = 'profile-shape-unsupported';
  fs.writeFileSync(bindingPath, `${JSON.stringify(raw, null, 2)}\n`, 'utf8');

  const outDir = path.join(tmp, 'out');
  const res = generateSqlProofArtifacts({
    mode: 'source-binding',
    bindingJsonPath: bindingPath,
    outDir,
    ...(ARCHIFY_BIN ? { render: true, archifyBin: ARCHIFY_BIN } : {}),
  });

  const bundle = JSON.parse(fs.readFileSync(path.join(outDir, 'provenance-bundle.json'), 'utf8'));
  const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
  const ir = bundle.dataflowIr;

  // Stage 3 must be retained for role_formatter even when targetProc is null
  assert.equal(ir.stages.length, 4);
  for (const node of ir.nodes) {
    assert.ok(node.stage < ir.stages.length, `Node ${node.id} stage ${node.stage} out of bounds`);
  }
  // Only entry -> provider (both profile-shape-supported) should be emitted
  assert.equal(ir.flows.length, 1);
  assert.equal(ir.flows[0].from, 'role_entry');
  assert.equal(ir.flows[0].to, 'role_provider');
  assert.equal(ledger.omissions.omittedUnsupportedEdgeCount, 3);
  if (ARCHIFY_BIN) {
    assert.equal(res.renderResult.runRecord.finalizeStatus, 'pass');
  }
});

test('refuses missing or non-array gap containers in binding.local.json', () => {
  const tmp = makeTempDir('tracemap-proof2-missing-gaps-');
  const bindingPath = buildLocalSourceBindingFixture(path.join(tmp, 'in'));
  const raw = JSON.parse(fs.readFileSync(bindingPath, 'utf8'));
  delete raw.gaps;
  fs.writeFileSync(bindingPath, `${JSON.stringify(raw, null, 2)}\n`, 'utf8');
  assert.throws(
    () => generateSqlProofArtifacts({ mode: 'source-binding', bindingJsonPath: bindingPath, outDir: path.join(tmp, 'out1') }),
    /binding\.local\.json\.gaps: expected array/,
  );

  const bindingPath2 = buildLocalSourceBindingFixture(path.join(tmp, 'in2'));
  const raw2 = JSON.parse(fs.readFileSync(bindingPath2, 'utf8'));
  raw2.sqlEvidence.gaps = null;
  fs.writeFileSync(bindingPath2, `${JSON.stringify(raw2, null, 2)}\n`, 'utf8');
  assert.throws(
    () => generateSqlProofArtifacts({ mode: 'source-binding', bindingJsonPath: bindingPath2, outDir: path.join(tmp, 'out2') }),
    /binding\.local\.json\.sqlEvidence\.gaps: expected array/,
  );
});

test('records flow-cap omissions and isolates dynamic-sql-boundary gaps by call-site/method instead of whole file', () => {
  const tmp = makeTempDir('tracemap-proof2-flowcap-dyn-');
  const scanId = 'scan-dyn-test';
  const commitSha = 'b'.repeat(40);
  const manifest = {
    scanId,
    commitSha,
    analysisLevel: 'Level1SemanticAnalysis',
    buildStatus: 'Succeeded',
    remoteUrl: null,
  };
  const facts = [
    {
      factId: 'fact-repo',
      scanId,
      commitSha,
      factType: 'RepoScanned',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: { filePath: null, startLine: 0, endLine: 0, extractorId: 'm', extractorVersion: '1' },
      properties: { fileCount: '1' },
    },
    {
      factId: 'fact-method-execa',
      scanId,
      commitSha,
      factType: 'MethodDeclared',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'csharp.syntax.declarations.v1',
      evidence: { filePath: 'csharp/Multi.cs', startLine: 16, endLine: 22, extractorId: 'syn', extractorVersion: '1' },
      properties: { name: 'ExecA' },
    },
    {
      factId: 'fact-method-execb',
      scanId,
      commitSha,
      factType: 'MethodDeclared',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'csharp.syntax.declarations.v1',
      evidence: { filePath: 'csharp/Multi.cs', startLine: 36, endLine: 44, extractorId: 'syn', extractorVersion: '1' },
      properties: { name: 'ExecB' },
    },
    {
      factId: 'fact-op-a',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Multi.cs', startLine: 20, endLine: 20, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: 'object Multi.ExecA(string sql)',
        methodName: 'ExecuteScalar',
        operationKind: 'scalar-candidate',
        commandTypeEvidence: 'StoredProcedure',
        commandTextAvailability: 'dynamic',
        targetIdentityStatus: 'unavailable',
      },
    },
    {
      factId: 'fact-op-b',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Multi.cs', startLine: 40, endLine: 40, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: 'int Multi.ExecB(string sql)',
        methodName: 'ExecuteNonQuery',
        operationKind: 'execute-candidate',
        commandTypeEvidence: 'Text',
        commandTextAvailability: 'dynamic',
        targetIdentityStatus: 'unavailable',
      },
    },
    // Dynamic gap belongs ONLY to ExecA, NOT ExecB
    {
      factId: 'fact-gap-dyn-a',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.sql.text.v1',
      evidence: { filePath: 'csharp/Multi.cs', startLine: 18, endLine: 18, extractorId: 'sql', extractorVersion: '1' },
      properties: { gapKind: 'dynamic-sql-boundary', dynamicReason: 'non-literal-sql-argument', targetSymbol: 'ExecA' },
    },
    // Unrelated dynamic gap in Wrapper should NOT be attached to ExecA or ExecB
    {
      factId: 'fact-gap-dyn-wrapper',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.sql.text.v1',
      evidence: { filePath: 'csharp/Multi.cs', startLine: 10, endLine: 10, extractorId: 'sql', extractorVersion: '1' },
      properties: { gapKind: 'dynamic-sql-boundary', dynamicReason: 'non-literal-sql-argument', targetSymbol: 'Wrapper' },
    },
  ];

  const { scanDir } = writeNativeScanFixture(path.join(tmp, 'scan'), { manifest, facts });
  const outFull = path.join(tmp, 'out-full');
  generateSqlProofArtifacts({ mode: 'native-scan', scanDir, outDir: outFull });
  const ledgerFull = JSON.parse(fs.readFileSync(path.join(outFull, 'evidence-ledger.json'), 'utf8'));
  const dynEdges = ledgerFull.edges.filter((e) => e.relationship === 'dynamic-sql-boundary-gap');
  assert.equal(dynEdges.length, 1);
  assert.deepEqual(
    dynEdges[0].sites.map((s) => s.factId),
    ['fact-gap-dyn-a'],
  );

  // Flow cap truncation must record omitted flows explicitly (src->op_2 + op_1->dyn + op_2->dyn = 3 omitted)
  const outCapped = path.join(tmp, 'out-capped');
  generateSqlProofArtifacts({ mode: 'native-scan', scanDir, outDir: outCapped, maxFlows: 1 });
  const ledgerCapped = JSON.parse(fs.readFileSync(path.join(outCapped, 'evidence-ledger.json'), 'utf8'));
  assert.equal(ledgerCapped.dataflowIr.flowCount, 1);
  assert.equal(ledgerCapped.omissions.omittedFlowCount, 3);
});

test('caps Stage 4 SQL table references at 5 rows and records omitted table references', () => {
  const tmp = makeTempDir('tracemap-proof2-table-cap-');
  const bindingPath = buildLocalSourceBindingFixture(path.join(tmp, 'in'));
  const raw = JSON.parse(fs.readFileSync(bindingPath, 'utf8'));
  raw.sqlEvidence.objects = [raw.sqlEvidence.objects.find((o) => o.id === 'sql-proc-1')];
  raw.sqlEvidence.dependencies = [];
  for (let i = 1; i <= 7; i += 1) {
    const id = `sql-tbl-${i}`;
    raw.sqlEvidence.objects.push({
      id,
      kind: 'table',
      schema: 'dbo',
      name: `DnnTrial_Table${i}`,
      ruleId: 'database.sqlserver.local-definitions.v1',
      tier: 'Tier2Structural',
      span: { filePath: 'DotNetNuke.Schema.SqlDataProvider', startLine: 100 + i * 10, endLine: 105 + i * 10 },
      parameters: [],
      table: { columns: [{ name: 'Id' }] },
      resultShape: null,
    });
    raw.sqlEvidence.dependencies.push({
      sourceId: 'sql-proc-1',
      targetId: id,
      kind: 'relation',
      schema: 'dbo',
      name: `DnnTrial_Table${i}`,
      resolution: 'declared-definition-only',
      ruleId: 'database.sqlserver.local-definition-reference.v1',
      tier: 'Tier2Structural',
      span: { filePath: 'DotNetNuke.Schema.SqlDataProvider', startLine: 19155, endLine: 19155 },
    });
  }
  fs.writeFileSync(bindingPath, `${JSON.stringify(raw, null, 2)}\n`, 'utf8');

  const outDir = path.join(tmp, 'out');
  generateSqlProofArtifacts({ mode: 'source-binding', bindingJsonPath: bindingPath, outDir });
  const bundle = JSON.parse(fs.readFileSync(path.join(outDir, 'provenance-bundle.json'), 'utf8'));
  const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
  const stage4Nodes = bundle.dataflowIr.nodes.filter((n) => n.stage === 4);
  assert.equal(stage4Nodes.length, 5);
  for (const n of stage4Nodes) {
    assert.ok(n.row >= 0 && n.row <= 4);
  }
  assert.equal(ledger.omissions.omittedTableRefCount, 2);
});

test('refuses ambiguous method-fallback dynamic gaps across multiple op groups or same-named methods, and filters target gaps by methodName', () => {
  const tmp = makeTempDir('tracemap-proof2-ambig-gaps-');
  const scanId = 'scan-ambig-test';
  const commitSha = 'c'.repeat(40);
  const manifest = {
    scanId,
    commitSha,
    analysisLevel: 'Level1SemanticAnalysis',
    buildStatus: 'Succeeded',
    remoteUrl: null,
  };
  const facts = [
    {
      factId: 'fact-repo',
      scanId,
      commitSha,
      factType: 'RepoScanned',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: { filePath: null, startLine: 0, endLine: 0, extractorId: 'm', extractorVersion: '1' },
      properties: { fileCount: '1' },
    },
    // Case 1: Single method Run() with TWO distinct dynamic operation groups on L20 & L25
    {
      factId: 'fact-run-reader',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 20, endLine: 20, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: 'void Worker.Run(string sql)',
        methodName: 'ExecuteReader',
        operationKind: 'select-candidate',
        commandTypeEvidence: 'Text',
        commandTextAvailability: 'dynamic',
        targetIdentityStatus: 'unavailable',
      },
    },
    {
      factId: 'fact-run-scalar',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 20, endLine: 20, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: 'void Worker.Run(string sql)',
        methodName: 'ExecuteScalar',
        operationKind: 'scalar-candidate',
        commandTypeEvidence: 'StoredProcedure',
        commandTextAvailability: 'dynamic',
        targetIdentityStatus: 'unavailable',
      },
    },
    // Same-line target gap explicitly names ExecuteReader -> must attach ONLY to ExecuteReader, not ExecuteScalar
    {
      factId: 'fact-target-reader-only',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 20, endLine: 20, extractorId: 'db', extractorVersion: '1' },
      properties: { classification: 'DatabaseOperationTargetUnavailable', methodName: 'ExecuteReader' },
    },
    // Dynamic gap at L18 with targetSymbol=Run must NOT attach via method fallback because Run has 2 dynamic op groups
    {
      factId: 'fact-dyn-run-ambig',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.sql.text.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 18, endLine: 18, extractorId: 'sql', extractorVersion: '1' },
      properties: { gapKind: 'dynamic-sql-boundary', targetSymbol: 'Run' },
    },
    // Case 2: Overload Run(int id) has a dynamic-sql-boundary gap (L52) with NO ADO.NET candidate,
    // while sibling overload Run(string sql) (L60..L70) has a dynamic ExecuteNonQuery at L65.
    // The L52 gap MUST NOT attach to Run(string sql)!
    {
      factId: 'fact-method-run-int',
      scanId,
      commitSha,
      factType: 'MethodDeclared',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'csharp.syntax.declarations.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 50, endLine: 56, extractorId: 'syn', extractorVersion: '1' },
      properties: { name: 'Overloaded' },
    },
    {
      factId: 'fact-method-run-str',
      scanId,
      commitSha,
      factType: 'MethodDeclared',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'csharp.syntax.declarations.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 60, endLine: 70, extractorId: 'syn', extractorVersion: '1' },
      properties: { name: 'Overloaded' },
    },
    {
      factId: 'fact-dyn-overload-int-only',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.sql.text.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 52, endLine: 52, extractorId: 'sql', extractorVersion: '1' },
      properties: { gapKind: 'dynamic-sql-boundary', targetSymbol: 'Overloaded' },
    },
    {
      factId: 'fact-op-overload-str',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 65, endLine: 65, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: 'int TypeA.Overloaded(string sql)',
        methodName: 'ExecuteNonQuery',
        operationKind: 'execute-candidate',
        commandTypeEvidence: 'Text',
        commandTextAvailability: 'dynamic',
        targetIdentityStatus: 'unavailable',
      },
    },
    {
      factId: 'fact-method-run-multi',
      scanId,
      commitSha,
      factType: 'MethodDeclared',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'csharp.syntax.declarations.v1',
      evidence: { filePath: 'csharp/Ambig.cs', startLine: 15, endLine: 25, extractorId: 'syn', extractorVersion: '1' },
      properties: { name: 'Run' },
    },
  ];

  const { scanDir } = writeNativeScanFixture(path.join(tmp, 'scan'), { manifest, facts });
  const outDir = path.join(tmp, 'out');
  generateSqlProofArtifacts({ mode: 'native-scan', scanDir, outDir });

  const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
  // Ambiguous dynamic-sql-boundary gaps stay at scope level (never cross-attached to another overload/op);
  // dynamic operations without a unique span match still get dynamic-command-text-unjoined backed ONLY by their own candidate factId.
  const dynBoundaryEdges = ledger.edges.filter((e) => e.relationship === 'dynamic-sql-boundary-gap');
  assert.equal(dynBoundaryEdges.length, 0);
  const dynFallbackEdges = ledger.edges.filter((e) => e.relationship === 'dynamic-command-text-unjoined');
  assert.equal(dynFallbackEdges.length, 3);
  for (const edge of dynFallbackEdges) {
    assert.ok(edge.sites.every((s) => s.factId !== 'fact-dyn-run-ambig' && s.factId !== 'fact-dyn-overload-int-only'));
  }
  assert.equal(ledger.scopeGaps.dynamicSqlBoundaryCount, 2);
  // Same-line target gap attaches ONLY to ExecuteReader (1 edge, not 2)
  const targetEdges = ledger.edges.filter((e) => e.relationship === 'paired-target-unavailable-gap');
  assert.equal(targetEdges.length, 1);
  assert.deepEqual(
    targetEdges[0].sites.map((s) => s.factId),
    ['fact-target-reader-only'],
  );
});

test('supports constructor-scoped dynamic SQL (own witness) and PropertyDeclared enclosing-span dynamic gaps', () => {
  const tmp = makeTempDir('tracemap-proof2-ctor-prop-');
  const scanId = 'scan-ctor-prop';
  const commitSha = 'd'.repeat(40);
  const manifest = {
    scanId,
    commitSha,
    analysisLevel: 'Level1SemanticAnalysis',
    buildStatus: 'Succeeded',
    remoteUrl: null,
  };
  const facts = [
    {
      factId: 'fact-repo',
      scanId,
      commitSha,
      factType: 'RepoScanned',
      evidenceTier: 'Tier2Structural',
      ruleId: 'repo.manifest.v1',
      evidence: { filePath: null, startLine: 0, endLine: 0, extractorId: 'm', extractorVersion: '1' },
      properties: { fileCount: '1' },
    },
    // Constructor has NO MethodDeclared fact; gap on L10, candidate on L12 -> gets dynamic-command-text-unjoined (not dropped!)
    {
      factId: 'fact-ctor-op',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Members.cs', startLine: 12, endLine: 12, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: 'Members.Members(string sql)',
        methodName: 'ExecuteNonQuery',
        operationKind: 'execute-candidate',
        commandTypeEvidence: 'Text',
        commandTextAvailability: 'dynamic',
        targetIdentityStatus: 'unavailable',
      },
    },
    {
      factId: 'fact-ctor-gap',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.sql.text.v1',
      evidence: { filePath: 'csharp/Members.cs', startLine: 10, endLine: 10, extractorId: 'sql', extractorVersion: '1' },
      properties: { gapKind: 'dynamic-sql-boundary', targetSymbol: '.ctor' },
    },
    // Property has PropertyDeclared L20..L28 -> gap on L22 matches candidate on L25 cleanly!
    {
      factId: 'fact-prop-decl',
      scanId,
      commitSha,
      factType: 'PropertyDeclared',
      evidenceTier: 'Tier3SyntaxOrTextual',
      ruleId: 'csharp.syntax.declarations.v1',
      evidence: { filePath: 'csharp/Members.cs', startLine: 20, endLine: 28, extractorId: 'syn', extractorVersion: '1' },
      properties: { name: 'DynamicCount' },
    },
    {
      factId: 'fact-prop-op',
      scanId,
      commitSha,
      factType: 'DatabaseOperationCandidate',
      evidenceTier: 'Tier1Semantic',
      ruleId: 'database.operation.call-pattern.v1',
      evidence: { filePath: 'csharp/Members.cs', startLine: 25, endLine: 25, extractorId: 'db', extractorVersion: '1' },
      properties: {
        sourceSymbolDisplayName: 'int Members.DynamicCount',
        methodName: 'ExecuteScalar',
        operationKind: 'scalar-candidate',
        commandTypeEvidence: 'StoredProcedure',
        commandTextAvailability: 'dynamic',
        targetIdentityStatus: 'unavailable',
      },
    },
    {
      factId: 'fact-prop-gap',
      scanId,
      commitSha,
      factType: 'AnalysisGap',
      evidenceTier: 'Tier4Unknown',
      ruleId: 'database.sql.text.v1',
      evidence: { filePath: 'csharp/Members.cs', startLine: 22, endLine: 22, extractorId: 'sql', extractorVersion: '1' },
      properties: { gapKind: 'dynamic-sql-boundary', targetSymbol: 'DynamicCount' },
    },
  ];

  const { scanDir } = writeNativeScanFixture(path.join(tmp, 'scan'), { manifest, facts });
  const outDir = path.join(tmp, 'out');
  generateSqlProofArtifacts({ mode: 'native-scan', scanDir, outDir });
  const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));

  const propEdge = ledger.edges.find((e) => e.relationship === 'dynamic-sql-boundary-gap');
  assert.ok(propEdge, 'PropertyDeclared enclosing span should match fact-prop-gap');
  assert.deepEqual(
    propEdge.sites.map((s) => s.factId),
    ['fact-prop-gap'],
  );

  const ctorEdge = ledger.edges.find((e) => e.relationship === 'dynamic-command-text-unjoined');
  assert.ok(ctorEdge, 'Constructor dynamic op should retain gap_dynamic_sql edge backed by its own candidate witness');
  assert.deepEqual(
    ctorEdge.sites.map((s) => s.factId),
    ['fact-ctor-op'],
  );
});

test(
  'live Archify v3.3.5 showcase validate + finalize passes for both native-scan and source-binding without async batch',
  { skip: !ARCHIFY_BIN },
  () => {
    const tmp = makeTempDir('tracemap-proof2-live-');
    const { scanDir, sliceReceiptPath } = buildDnnLikeNativeFixture(path.join(tmp, 'scan'));
    const nativeRes = generateSqlProofArtifacts({
      mode: 'native-scan',
      scanDir,
      sliceReceiptPath,
      outDir: path.join(tmp, 'out-native'),
      render: true,
      archifyBin: ARCHIFY_BIN,
    });
    assert.equal(nativeRes.renderResult.runRecord.finalizeStatus, 'pass');
    assert.equal(nativeRes.renderResult.runRecord.inputIrUnmodified, true);

    const bindingPath = buildLocalSourceBindingFixture(path.join(tmp, 'binding'));
    const bindingRes = generateSqlProofArtifacts({
      mode: 'source-binding',
      bindingJsonPath: bindingPath,
      outDir: path.join(tmp, 'out-binding'),
      render: true,
      archifyBin: ARCHIFY_BIN,
    });
    assert.equal(bindingRes.renderResult.runRecord.finalizeStatus, 'pass');
    assert.equal(bindingRes.renderResult.runRecord.inputIrUnmodified, true);
  },
);
