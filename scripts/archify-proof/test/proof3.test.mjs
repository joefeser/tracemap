import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import {
  computeWebFormsGeneratorSha256,
  generateWebFormsProofArtifacts,
  verifyWebFormsBundleDirectory,
} from '../tracemap-webforms-to-archify.mjs';
import { formatHandlerDisplayName } from '../lib/project-webforms.mjs';
import { canonicalJson, sha256Hex } from '../lib/strict-json.mjs';

function makeTempDir(prefix = 'tracemap-archify-p3-') {
  return fs.mkdtempSync(path.join(os.tmpdir(), prefix));
}

function makeEv(factId, ruleId, evidenceTier, filePath, startLine, endLine = startLine) {
  return {
    factId,
    ruleId,
    evidenceTier,
    commitSha: '9adba803a7860000000000000000000000000000',
    filePath,
    startLine,
    endLine,
    extractorId: 'legacy.webforms.extractor',
    extractorVersion: '1.0.0',
  };
}

function makeReadingRoomLikePacket(overrides = {}) {
  const base = {
    schemaVersion: 'webforms-modernization-packet.v1',
    packetId: 'packet-reading-room-test',
    ruleId: 'legacy.webforms.modernization-packet.v1',
    claimLevel: 'local-only',
    coverage: 'reduced-static-webforms-modernization',
    sources: [
      {
        sourceId: 'source-reading-room-1',
        repositoryId: 'webforms-reading-room',
        scanId: 'scan-reading-room-1',
        commitSha: '9adba803a7860000000000000000000000000000',
        analysisLevel: 'Level1SemanticAnalysisReduced',
        buildStatus: 'FailedOrPartial',
      },
    ],
    summary: {
      projectCount: 1,
      surfaceCount: 1,
      eventChainCount: 1,
      downstreamBoundaryCount: 0,
      clientBehaviorCount: 2,
      serverBehaviorCount: 0,
      identityStateCount: 0,
      batchDataMovementCount: 0,
      gapCount: 3,
      structuralSliceCandidateCount: 1,
      truncated: false,
      truncationReasons: [],
      coverageReductionReasons: ['ProjectLoadFailedOrPartial'],
    },
    surfaces: [
      {
        surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
        repo: 'webforms-reading-room',
        filePath: 'Shelves.aspx',
        startLine: 1,
        endLine: 40,
        surfaceKind: 'Page',
        codeBehindPath: 'Shelves.aspx.vb',
        compositionTargetIds: [
          'ReadingRoom.DeskNotice',
          'ReadingRoom.ShelfCards',
        ],
        controls: [
          {
            controlIdentity: 'ctrl:CardList',
            declaredId: 'CardList',
            controlType: 'ShelfCards',
            supportingFactId: 'fact-ctrl-1',
          },
          {
            controlIdentity: 'ctrl:Notice',
            declaredId: 'Notice',
            controlType: 'DeskNotice',
            supportingFactId: 'fact-ctrl-2',
          },
        ],
        evidence: makeEv('fact-surface-1', 'legacy.webforms.surface.v1', 'Tier2Structural', 'Shelves.aspx', 1, 40),
      },
    ],
    eventChains: [
      {
        chainId: 'chain-preview-order',
        repo: 'webforms-reading-room',
        surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
        eventSourceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
        handlerId:
          'visualbasic method visualbasic%20type%20ReadingRoom%25400.0.0.0%20ReadingRoom.PreviewOrder ProcessRequest(unknown%3AHttpContext)->void',
        classification: 'client-http-to-ashx-handler',
        traversalObservation: {
          stopState: 'observed-downstream-without-supported-terminal',
        },
        ruleIds: [
          'legacy.webforms.inline-client-http-request.v1',
          'legacy.webforms.client-http-handler-resolution.v1',
          'legacy.webforms.event-flow.v1',
        ],
        evidenceTiers: ['Tier1Semantic', 'Tier3SyntaxOrTextual'],
        evidence: [
          makeEv('fact-handler-1', 'legacy.webforms.client-http-handler-resolution.v1', 'Tier1Semantic', 'PreviewOrder.vb', 7, 18),
        ],
        callEvidence: [
          {
            callEvidenceId: 'ce-1',
            calleeName: 'Form',
            callKind: 'member-access',
            resolution: 'syntax-only',
            technologyFamily: 'webforms',
            evidence: makeEv('fact-call-1', 'legacy.vb.call.v1', 'Tier3SyntaxOrTextual', 'PreviewOrder.vb', 10),
          },
          {
            callEvidenceId: 'ce-2',
            calleeName: 'Write',
            callKind: 'invocation',
            resolution: 'syntax-only',
            technologyFamily: 'webforms',
            evidence: makeEv('fact-call-2', 'legacy.vb.call.v1', 'Tier3SyntaxOrTextual', 'PreviewOrder.vb', 14),
          },
        ],
      },
    ],
    downstreamBoundaries: [],
    clientBehaviorInventory: [
      {
        clientBehaviorId: 'cb-http-1',
        repo: 'webforms-reading-room',
        surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
        behaviorKind: 'client-http-request',
        targetResolution: 'unique-repository-handler-file',
        safeMetadata: {
          httpMethod: 'POST',
          endpointDeclarationFile: 'PreviewOrder.ashx',
          clientEventName: 'not-applicable',
        },
        evidence: makeEv('fact-cb-1', 'legacy.webforms.inline-client-http-request.v1', 'Tier3SyntaxOrTextual', 'Shelves.aspx', 32, 35),
      },
      {
        clientBehaviorId: 'cb-dom-1',
        repo: 'webforms-reading-room',
        surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
        behaviorKind: 'widget-event-binding',
        targetResolution: 'no-static-target-declared',
        safeMetadata: {
          httpMethod: 'not-applicable',
          endpointDeclarationFile: 'not-applicable',
          clientEventName: 'sortable:update',
        },
        evidence: makeEv('fact-cb-2', 'legacy.webforms.inline-client-behavior.v1', 'Tier3SyntaxOrTextual', 'Shelves.aspx', 26, 30),
      },
    ],
    serverBehaviorInventory: [],
    identityStateInventory: [],
    batchDataMovementInventory: [],
    gaps: [
      {
        gapId: 'gap-1',
        repo: 'webforms-reading-room',
        classification: 'DownstreamWithoutSupportedTerminal',
        ruleId: 'legacy.webforms.event-flow.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: null,
        startLine: null,
        endLine: null,
        message: 'Downstream calls observed without supported DB/service terminal.',
      },
      {
        gapId: 'gap-2',
        repo: 'webforms-reading-room',
        classification: 'UnsupportedExpressionOrScope',
        ruleId: 'legacy.webforms.inline-client-behavior.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: 'Shelves.aspx',
        startLine: 22,
        endLine: 22,
        message: 'Dynamic script expression could not be statically resolved.',
      },
      {
        gapId: 'gap-3',
        repo: 'webforms-reading-room',
        classification: 'EvidenceCoverageLabelUnavailable',
        ruleId: 'legacy.webforms.modernization-packet.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: null,
        startLine: null,
        endLine: null,
        message: 'Coverage label reduced due to partial project load.',
      },
    ],
    structuralSliceCandidates: [
      {
        candidateId: 'slice-1',
        surfaceIds: ['webforms-surface:webforms-reading-room:Shelves.aspx'],
        eventChainIds: ['chain-preview-order'],
        ownerNamingRequired: true,
        groupingBasis: 'static-surface-composition',
      },
    ],
    ownerQuestions: [
      'Confirm whether PreviewOrder.ashx persists shelf order to an external store outside this repository.',
      'Assign an owner-validated business capability name for this structural slice.',
    ],
    limitations: [
      'Static analysis only; runtime event dispatch and browser execution are not proven.',
      'Absence of a downstream boundary does not prove absence of server-side persistence.',
    ],
  };
  return { ...base, ...overrides };
}

function makeVbServerOnlyPacket() {
  return makeReadingRoomLikePacket({
    packetId: 'packet-vb-server-only-test',
    summary: {
      projectCount: 1,
      surfaceCount: 1,
      eventChainCount: 2,
      downstreamBoundaryCount: 0,
      clientBehaviorCount: 0,
      serverBehaviorCount: 2,
      identityStateCount: 0,
      batchDataMovementCount: 0,
      gapCount: 2,
      structuralSliceCandidateCount: 1,
      truncated: false,
      truncationReasons: [],
      coverageReductionReasons: ['ProjectLoadFailedOrPartial'],
    },
    surfaces: [
      {
        surfaceId: 'webforms-surface:vb-sample:Default.aspx',
        repo: 'vb-sample',
        filePath: 'Default.aspx',
        startLine: 1,
        endLine: 30,
        surfaceKind: 'Page',
        codeBehindPath: 'Default.aspx.vb',
        compositionTargetIds: [],
        controls: [
          {
            controlIdentity: 'ctrl:SaveButton',
            declaredId: 'SaveButton',
            controlType: 'Button',
            supportingFactId: 'fact-btn-1',
          },
        ],
        evidence: makeEv('fact-surf-vb', 'legacy.webforms.surface.v1', 'Tier2Structural', 'Default.aspx', 1, 30),
      },
    ],
    clientBehaviorInventory: [],
    eventChains: [
      {
        chainId: 'chain-page-load',
        repo: 'vb-sample',
        surfaceId: 'webforms-surface:vb-sample:Default.aspx',
        eventSourceId: 'webforms-surface:vb-sample:Default.aspx',
        handlerId:
          'visualbasic method visualbasic%20type%20Sample%25400.0.0.0%20Sample._Default Page_Load(unknown%3AObject)->void',
        classification: 'server-lifecycle-handler',
        traversalObservation: {
          stopState: 'no-observed-downstream-edge',
        },
        ruleIds: ['legacy.webforms.event-binding.v1', 'legacy.webforms.handler-resolution.v1'],
        evidenceTiers: ['Tier1Semantic'],
        evidence: [
          makeEv('fact-load-1', 'legacy.webforms.handler-resolution.v1', 'Tier1Semantic', 'Default.aspx.vb', 21, 26),
        ],
        callEvidence: [],
      },
      {
        chainId: 'chain-save-click',
        repo: 'vb-sample',
        surfaceId: 'webforms-surface:vb-sample:Default.aspx',
        eventSourceId: 'ctrl:SaveButton',
        handlerId:
          'visualbasic method visualbasic%20type%20Sample%25400.0.0.0%20Sample._Default SaveButton_Click(unknown%3AObject)->void',
        classification: 'server-control-postback',
        traversalObservation: {
          stopState: 'observed-downstream-without-supported-terminal',
        },
        ruleIds: ['legacy.webforms.event-binding.v1', 'legacy.webforms.handler-resolution.v1'],
        evidenceTiers: ['Tier1Semantic'],
        evidence: [
          makeEv('fact-save-1', 'legacy.webforms.handler-resolution.v1', 'Tier1Semantic', 'Default.aspx.vb', 33, 38),
        ],
        callEvidence: [
          {
            callEvidenceId: 'ce-save-1',
            calleeName: 'SaveRecord',
            callKind: 'invocation',
            resolution: 'syntax-only',
            technologyFamily: 'vb',
            evidence: makeEv('fact-save-call-1', 'legacy.vb.call.v1', 'Tier3SyntaxOrTextual', 'Default.aspx.vb', 35),
          },
        ],
      },
    ],
    serverBehaviorInventory: [
      {
        serverBehaviorId: 'sb-1',
        repo: 'vb-sample',
        surfaceId: 'webforms-surface:vb-sample:Default.aspx',
        behaviorKind: 'control-state-mutation',
        targetResolution: 'declared-server-control',
        safeMetadata: {
          controlId: 'StatusLabel',
          stateMember: 'text',
          branchContext: 'if',
          handlerName: 'Page_Load',
        },
        evidence: makeEv('fact-sb-1', 'legacy.webforms.server-control-state.v1', 'Tier3SyntaxOrTextual', 'Default.aspx.vb', 23),
      },
      {
        serverBehaviorId: 'sb-2',
        repo: 'vb-sample',
        surfaceId: 'webforms-surface:vb-sample:Default.aspx',
        behaviorKind: 'control-state-mutation',
        targetResolution: 'declared-server-control',
        safeMetadata: {
          controlId: 'HeadingLabel',
          stateMember: 'text',
          branchContext: 'unconditional',
          handlerName: 'Page_Load',
        },
        evidence: makeEv('fact-sb-2', 'legacy.webforms.server-control-state.v1', 'Tier3SyntaxOrTextual', 'Default.aspx.vb', 24),
      },
    ],
    gaps: [
      {
        gapId: 'gap-vb-1',
        repo: 'vb-sample',
        classification: 'DownstreamWithoutSupportedTerminal',
        ruleId: 'legacy.webforms.event-flow.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: null,
        startLine: null,
        endLine: null,
        message: 'Downstream call without supported terminal.',
      },
      {
        gapId: 'gap-vb-2',
        repo: 'vb-sample',
        classification: 'EvidenceCoverageLabelUnavailable',
        ruleId: 'legacy.webforms.modernization-packet.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: null,
        startLine: null,
        endLine: null,
        message: 'Coverage reduced.',
      },
    ],
  });
}

function makeUnresolvedServicePostPacket() {
  return makeReadingRoomLikePacket({
    packetId: 'packet-service-post-test',
    summary: {
      projectCount: 1,
      surfaceCount: 2,
      eventChainCount: 2,
      downstreamBoundaryCount: 0,
      clientBehaviorCount: 2,
      serverBehaviorCount: 0,
      identityStateCount: 0,
      batchDataMovementCount: 0,
      gapCount: 2,
      structuralSliceCandidateCount: 1,
      truncated: false,
      truncationReasons: [],
      coverageReductionReasons: ['SyntaxOnlyScan'],
    },
    surfaces: [
      {
        surfaceId: 'webforms-surface:svc:Layout.master',
        repo: 'svc',
        filePath: 'Layout.master',
        startLine: 1,
        endLine: 20,
        surfaceKind: 'Master',
        codeBehindPath: null,
        compositionTargetIds: [],
        controls: [],
        evidence: makeEv('fact-master', 'legacy.webforms.surface.v1', 'Tier2Structural', 'Layout.master', 1, 20),
      },
      {
        surfaceId: 'webforms-surface:svc:Page.aspx',
        repo: 'svc',
        filePath: 'Page.aspx',
        startLine: 1,
        endLine: 25,
        surfaceKind: 'Page',
        codeBehindPath: null,
        compositionTargetIds: [],
        controls: [],
        evidence: makeEv('fact-page', 'legacy.webforms.surface.v1', 'Tier2Structural', 'Page.aspx', 1, 25),
      },
    ],
    clientBehaviorInventory: [
      {
        clientBehaviorId: 'cb-ng-1',
        repo: 'svc',
        surfaceId: 'webforms-surface:svc:Page.aspx',
        behaviorKind: 'client-http-request',
        targetResolution: 'operator-mounted-handler-file',
        safeMetadata: {
          httpMethod: 'POST',
          endpointDeclarationFile: 'Api/Save.ashx',
          clientEventName: 'not-applicable',
        },
        evidence: makeEv('fact-ng-1', 'legacy.webforms.angularjs-service-http.v1', 'Tier3SyntaxOrTextual', 'Scripts/services.js', 5, 8),
      },
      {
        clientBehaviorId: 'cb-ng-2',
        repo: 'svc',
        surfaceId: 'webforms-surface:svc:Page.aspx',
        behaviorKind: 'client-http-request',
        targetResolution: 'operator-mounted-handler-file',
        safeMetadata: {
          httpMethod: 'POST',
          endpointDeclarationFile: 'Api/Save.ashx',
          clientEventName: 'not-applicable',
        },
        evidence: makeEv('fact-ng-2', 'legacy.webforms.angularjs-service-http.v1', 'Tier3SyntaxOrTextual', 'Scripts/services.js', 5, 8),
      },
    ],
    eventChains: [
      {
        chainId: 'chain-unavail-1',
        repo: 'svc',
        surfaceId: 'webforms-surface:svc:Page.aspx',
        eventSourceId: 'cb-ng-1',
        handlerId: null,
        classification: 'handler-unavailable',
        traversalObservation: { stopState: 'handler-unavailable' },
        ruleIds: ['legacy.webforms.angularjs-service-http.v1'],
        evidenceTiers: ['Tier4Unknown'],
        evidence: [
          makeEv('fact-ng-1', 'legacy.webforms.angularjs-service-http.v1', 'Tier4Unknown', 'Scripts/services.js', 5, 8),
        ],
        callEvidence: [],
      },
      {
        chainId: 'chain-unavail-2',
        repo: 'svc',
        surfaceId: 'webforms-surface:svc:Page.aspx',
        eventSourceId: 'cb-ng-2',
        handlerId: null,
        classification: 'handler-unavailable',
        traversalObservation: { stopState: 'handler-unavailable' },
        ruleIds: ['legacy.webforms.angularjs-service-http.v1'],
        evidenceTiers: ['Tier4Unknown'],
        evidence: [
          makeEv('fact-ng-2', 'legacy.webforms.angularjs-service-http.v1', 'Tier4Unknown', 'Scripts/services.js', 5, 8),
        ],
        callEvidence: [],
      },
    ],
    gaps: [
      {
        gapId: 'gap-svc-1',
        repo: 'svc',
        classification: 'HandlerIdentityUnavailable',
        ruleId: 'legacy.webforms.angularjs-service-http.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: 'Scripts/services.js',
        startLine: 5,
        endLine: 8,
        message: 'Could not resolve handler type for Save.ashx.',
      },
      {
        gapId: 'gap-svc-2',
        repo: 'svc',
        classification: 'SyntaxOnlyCoverage',
        ruleId: 'legacy.webforms.modernization-packet.v1',
        evidenceTier: 'Tier4Unknown',
        filePath: null,
        startLine: null,
        endLine: null,
        message: 'Scan ran at syntax level only.',
      },
    ],
  });
}

test('formatHandlerDisplayName decodes canonical TraceMap VB/C# handler IDs cleanly', () => {
  assert.equal(
    formatHandlerDisplayName(
      'visualbasic method visualbasic%20type%20ReadingRoom%25400.0.0.0%20ReadingRoom.PreviewOrder ProcessRequest(unknown%3AHttpContext)->void',
    ),
    'PreviewOrder.ProcessRequest',
  );
  assert.equal(formatHandlerDisplayName(null), 'Handler Unavailable');
});

test('Proof 3 preserves client vs server separation, local-only visibility, relative Explainer embed, and determinism', () => {
  const dirA = makeTempDir();
  const dirB = makeTempDir();
  const packetPath = path.join(dirA, 'webforms-modernization.json');
  fs.writeFileSync(packetPath, JSON.stringify(makeReadingRoomLikePacket(), null, 2), 'utf8');

  const outA = path.join(dirA, 'out-a');
  const outB = path.join(dirB, 'out-b');
  const resA = generateWebFormsProofArtifacts({ packetJsonPath: packetPath, outDir: outA });
  const resB = generateWebFormsProofArtifacts({ packetJsonPath: packetPath, outDir: outB });

  assert.equal(resA.visibility, 'local-only');
  assert.equal(resA.generatorSha256, computeWebFormsGeneratorSha256());
  assert.equal(resA.boundedInputSha256, resB.boundedInputSha256);
  assert.equal(resA.dataflowIrSha256, resB.dataflowIrSha256);
  assert.equal(resA.explainerMarkdownSha256, resB.explainerMarkdownSha256);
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
  assert.equal(bundle.visibility, 'local-only');
  assert.equal(ledger.visibility, 'local-only');

  // Verify 3-stage compact layout with zero corridor blockers and clear Client vs Server separation
  assert.equal(bundle.dataflowIr.stages.length, 3);
  assert.equal(bundle.dataflowIr.stages[0].label, 'Client & Surfaces');
  assert.equal(bundle.dataflowIr.stages[1].label, 'Server Execution');
  assert.equal(bundle.dataflowIr.stages[2].label, 'Explicit Gaps [T4]');
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T3] POST PreviewOrder'));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T3] sortable:update'));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T1] ProcessRequest'));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T4] No Terminal Path'));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T4] Scope Coverage Gap'));

  // Scope coverage gap must NOT have incoming or outgoing flows
  const scopeFlows = bundle.dataflowIr.flows.filter(
    (f) => f.from === 'gap_scope_coverage' || f.to === 'gap_scope_coverage',
  );
  assert.equal(scopeFlows.length, 0);

  // Never emit Archify's misleading default "async batch" label
  assert.ok(!JSON.stringify(bundle.dataflowIr).toLowerCase().includes('async batch'));

  // Explainer embeds the single canonical Data Flow IR via relative source path and preserves ownerNamingRequired
  assert.ok(bundle.explainerMarkdown.includes('@diagram dataflow id=slice-flow source=slice-dataflow.json'));
  assert.ok(bundle.explainerMarkdown.includes('ownerNamingRequired=true'));
  assert.ok(bundle.explainerMarkdown.includes('local-only'));
  assert.ok(bundle.explainerMarkdown.includes('- [ ] Confirm whether PreviewOrder.ashx persists shelf order'));

  // Verification passes cleanly
  const verified = verifyWebFormsBundleDirectory(outA);
  assert.equal(verified.ok, true);
  assert.equal(verified.visibility, 'local-only');
});

test('Proof 3 server-only packet (0 client behaviors) does not fabricate client behavior and projects control-state mutations', () => {
  const dir = makeTempDir();
  const packetPath = path.join(dir, 'vb-packet.json');
  fs.writeFileSync(packetPath, JSON.stringify(makeVbServerOnlyPacket(), null, 2), 'utf8');

  const outDir = path.join(dir, 'out');
  generateWebFormsProofArtifacts({ packetJsonPath: packetPath, outDir });
  const bundle = JSON.parse(fs.readFileSync(path.join(outDir, 'provenance-bundle.json'), 'utf8'));

  assert.equal(bundle.dataflowIr.stages[0].label, 'Surface & Controls');
  assert.equal(bundle.dataflowIr.stages[2].label, 'State & Gaps [T4]');
  assert.ok(!bundle.dataflowIr.nodes.some((n) => n.id.startsWith('client_')));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T2] SaveButton'));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T3] StatusLabel.text'));
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.label === '[T3] HeadingLabel.text'));
  assert.ok(
    bundle.explainerMarkdown.includes(
      'Zero client-side JS behaviors were retained; start from declared server controls and page lifecycle hooks.',
    ),
  );
});

test('Proof 3 handler-unavailable packet emits [T4] Handler Unavail without fabricating handlers and titles by Page surface', () => {
  const dir = makeTempDir();
  const packetPath = path.join(dir, 'svc-packet.json');
  fs.writeFileSync(packetPath, JSON.stringify(makeUnresolvedServicePostPacket(), null, 2), 'utf8');

  const outDir = path.join(dir, 'out');
  generateWebFormsProofArtifacts({ packetJsonPath: packetPath, outDir });
  const bundle = JSON.parse(fs.readFileSync(path.join(outDir, 'provenance-bundle.json'), 'utf8'));

  assert.equal(bundle.dataflowIr.meta.title, 'Web Forms Slice: Page.aspx (local-only)');
  assert.ok(bundle.dataflowIr.nodes.some((n) => n.id === 'handler_unavailable'));
  assert.ok(!bundle.dataflowIr.nodes.some((n) => n.id.startsWith('handler_1')));
  assert.ok(bundle.dataflowIr.flows.some((f) => f.to === 'handler_unavailable' && f.variant === 'security'));
});

test('Proof 3 boundedInputSha256 hashes only privacy-projected input (discarded extra fields do not change output)', () => {
  const dir = makeTempDir();
  const cleanPacket = makeReadingRoomLikePacket();
  const noisyPacket = {
    ...makeReadingRoomLikePacket(),
    privateOperatorNote: 'sensitive-unprojected-annotation-never-hashed',
  };
  const pClean = path.join(dir, 'clean.json');
  const pNoisy = path.join(dir, 'noisy.json');
  fs.writeFileSync(pClean, JSON.stringify(cleanPacket, null, 2), 'utf8');
  fs.writeFileSync(pNoisy, JSON.stringify(noisyPacket, null, 2), 'utf8');

  const outClean = path.join(dir, 'out-clean');
  const outNoisy = path.join(dir, 'out-noisy');
  const resClean = generateWebFormsProofArtifacts({ packetJsonPath: pClean, outDir: outClean });
  const resNoisy = generateWebFormsProofArtifacts({ packetJsonPath: pNoisy, outDir: outNoisy });

  assert.notEqual(resClean.fixtureDigest, resNoisy.fixtureDigest);
  assert.equal(resClean.boundedInputSha256, resNoisy.boundedInputSha256);
  assert.equal(
    fs.readFileSync(path.join(outClean, 'evidence-ledger.json'), 'utf8'),
    fs.readFileSync(path.join(outNoisy, 'evidence-ledger.json'), 'utf8'),
  );
  assert.equal(
    fs.readFileSync(path.join(outClean, 'provenance-bundle.json'), 'utf8'),
    fs.readFileSync(path.join(outNoisy, 'provenance-bundle.json'), 'utf8'),
  );
});

test('Proof 3 fails closed on non-local-only claimLevel, duplicate JSON keys, missing required arrays, digest mismatch, and unsafe paths', () => {
  const dir = makeTempDir();

  // 1. Non-local-only claimLevel
  const pShareable = path.join(dir, 'shareable.json');
  fs.writeFileSync(pShareable, JSON.stringify(makeReadingRoomLikePacket({ claimLevel: 'shareable' })), 'utf8');
  assert.throws(
    () => generateWebFormsProofArtifacts({ packetJsonPath: pShareable, outDir: path.join(dir, 'o1') }),
    /local-only/i,
  );

  // 2. Duplicate JSON key
  const pDup = path.join(dir, 'dup.json');
  fs.writeFileSync(pDup, '{"schemaVersion":"webforms-modernization-packet.v1","schemaVersion":"webforms-modernization-packet.v1"}', 'utf8');
  assert.throws(
    () => generateWebFormsProofArtifacts({ packetJsonPath: pDup, outDir: path.join(dir, 'o2') }),
    /duplicate/i,
  );

  // 3. Missing required array (gaps)
  const missingGaps = makeReadingRoomLikePacket();
  delete missingGaps.gaps;
  const pMissing = path.join(dir, 'missing-gaps.json');
  fs.writeFileSync(pMissing, JSON.stringify(missingGaps), 'utf8');
  assert.throws(
    () => generateWebFormsProofArtifacts({ packetJsonPath: pMissing, outDir: path.join(dir, 'o3') }),
    /gaps/i,
  );

  // 4. expectedFixtureDigest mismatch
  const pValid = path.join(dir, 'valid.json');
  fs.writeFileSync(pValid, JSON.stringify(makeReadingRoomLikePacket()), 'utf8');
  assert.throws(
    () =>
      generateWebFormsProofArtifacts({
        packetJsonPath: pValid,
        outDir: path.join(dir, 'o4'),
        expectedFixtureDigest: '0'.repeat(64),
      }),
    /digest mismatch/i,
  );

  // 5. Machine-local filePath in surface evidence
  const leaky = makeReadingRoomLikePacket();
  leaky.surfaces[0].evidence.filePath = '/Users/someone/secret/Shelves.aspx';
  const pLeaky = path.join(dir, 'leaky.json');
  fs.writeFileSync(pLeaky, JSON.stringify(leaky), 'utf8');
  assert.throws(
    () => generateWebFormsProofArtifacts({ packetJsonPath: pLeaky, outDir: path.join(dir, 'o5') }),
    /absolute path refused/i,
  );
});

test('Proof 3 records explicit stage-row and flow-cap omissions and detects bundle tampering', () => {
  const dir = makeTempDir();
  const manyPacket = makeReadingRoomLikePacket({
    surfaces: [1, 2, 3, 4].map((n) => ({
      surfaceId: `webforms-surface:repo:Page${n}.aspx`,
      repo: 'repo',
      filePath: `Page${n}.aspx`,
      startLine: 1,
      endLine: 10,
      surfaceKind: 'Page',
      codeBehindPath: null,
      compositionTargetIds: [],
      controls: [],
      evidence: makeEv(`fact-s-${n}`, 'legacy.webforms.surface.v1', 'Tier2Structural', `Page${n}.aspx`, 1, 10),
    })),
    summary: {
      projectCount: 1,
      surfaceCount: 4,
      eventChainCount: 1,
      downstreamBoundaryCount: 0,
      clientBehaviorCount: 2,
      serverBehaviorCount: 0,
      identityStateCount: 0,
      batchDataMovementCount: 0,
      gapCount: 3,
      structuralSliceCandidateCount: 1,
      truncated: false,
      truncationReasons: [],
      coverageReductionReasons: ['ProjectLoadFailedOrPartial'],
    },
  });
  const pMany = path.join(dir, 'many.json');
  fs.writeFileSync(pMany, JSON.stringify(manyPacket), 'utf8');

  const outDir = path.join(dir, 'out-many');
  generateWebFormsProofArtifacts({ packetJsonPath: pMany, outDir, maxFlows: 1 });
  const ledger = JSON.parse(fs.readFileSync(path.join(outDir, 'evidence-ledger.json'), 'utf8'));
  assert.equal(ledger.omissions.omittedSurfaceCount, 2);
  assert.ok(ledger.omissions.omittedFlowCount >= 1);

  // Tamper with explainerMarkdown in provenance-bundle.json -> verifyWebFormsBundleDirectory must fail closed
  const bundlePath = path.join(outDir, 'provenance-bundle.json');
  const tampered = JSON.parse(fs.readFileSync(bundlePath, 'utf8'));
  tampered.explainerMarkdown += '\n- tampered\n';
  fs.writeFileSync(bundlePath, canonicalJson(tampered, { pretty: true }), 'utf8');
  assert.throws(() => verifyWebFormsBundleDirectory(outDir), /Tamper detected/i);
});

test('Proof 3 live Archify Data Flow v1 + Explainer v1 (--browser-check) end-to-end when ARCHIFY_BIN is set', (t) => {
  const archifyBin = process.env.ARCHIFY_BIN;
  if (!archifyBin) {
    t.skip('Set ARCHIFY_BIN=/path/to/archify.mjs to run live Archify Proof 3 rendering test.');
    return;
  }

  const dir = makeTempDir('tracemap-archify-p3-live-');
  const packetPath = path.join(dir, 'reading-room.json');
  fs.writeFileSync(packetPath, JSON.stringify(makeReadingRoomLikePacket(), null, 2), 'utf8');

  const outDir = path.join(dir, 'out-live');
  const res = generateWebFormsProofArtifacts({
    packetJsonPath: packetPath,
    outDir,
    render: true,
    archifyBin,
  });

  assert.equal(res.visibility, 'local-only');
  assert.equal(res.renderResult.runRecord.dataflow.finalizeStatus, 'pass');
  assert.equal(res.renderResult.runRecord.explainer.finalizeStatus, 'pass');
  assert.equal(res.renderResult.runRecord.explainer.browserCheckRequested, true);
  assert.equal(res.renderResult.runRecord.explainer.finalizeGates['browser-check'], 'pass');
  assert.equal(res.renderResult.runRecord.inputIrSha256Before, res.renderResult.runRecord.inputIrSha256After);
  assert.equal(
    res.renderResult.runRecord.inputExplainerSha256Before,
    res.renderResult.runRecord.inputExplainerSha256After,
  );

  const dfHtml = fs.readFileSync(path.join(outDir, 'render', 'slice-dataflow.html'), 'utf8');
  const expHtml = fs.readFileSync(path.join(outDir, 'render', 'slice-explainer.html'), 'utf8');
  assert.ok(!dfHtml.toLowerCase().includes('async batch'));
  assert.ok(!expHtml.toLowerCase().includes('async batch'));
  assert.equal(sha256Hex(fs.readFileSync(path.join(outDir, 'render', 'slice-dataflow.json'))), res.dataflowIrSha256);
  assert.equal(
    sha256Hex(fs.readFileSync(path.join(outDir, 'render', 'slice-explainer.archify.md'))),
    res.explainerMarkdownSha256,
  );

  const verified = verifyWebFormsBundleDirectory(outDir);
  assert.equal(verified.ok, true);
});
