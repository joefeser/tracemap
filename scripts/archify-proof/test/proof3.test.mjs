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
        eventSourceId: 'webforms-client-http:preview-order',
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
          makeEv('fact-cb-1', 'legacy.webforms.inline-client-http-request.v1', 'Tier3SyntaxOrTextual', 'Shelves.aspx', 32, 35),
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

  // 5. Machine-local/absolute filePath in surface evidence
  const leaky = makeReadingRoomLikePacket();
  leaky.surfaces[0].evidence.filePath = '/opt/private/Shelves.aspx';
  const pLeaky = path.join(dir, 'leaky.json');
  fs.writeFileSync(pLeaky, JSON.stringify(leaky), 'utf8');
  assert.throws(
    () => generateWebFormsProofArtifacts({ packetJsonPath: pLeaky, outDir: path.join(dir, 'o5') }),
    /absolute path refused/i,
  );

  // 6. Non-boolean summary.truncated (e.g. string "false") fails closed instead of coercing to true
  const badTrunc = makeReadingRoomLikePacket();
  badTrunc.summary.truncated = 'false';
  const pBadTrunc = path.join(dir, 'bad-trunc.json');
  fs.writeFileSync(pBadTrunc, JSON.stringify(badTrunc), 'utf8');
  assert.throws(
    () => generateWebFormsProofArtifacts({ packetJsonPath: pBadTrunc, outDir: path.join(dir, 'o6') }),
    /summary\.truncated: expected JSON boolean/i,
  );

  // 7. Absent summary.truncated stays legacy-compatible as unknown (not coerced to false or true)
  const absentTrunc = makeReadingRoomLikePacket();
  delete absentTrunc.summary.truncated;
  const pAbsentTrunc = path.join(dir, 'absent-trunc.json');
  fs.writeFileSync(pAbsentTrunc, JSON.stringify(absentTrunc), 'utf8');
  const outAbsent = path.join(dir, 'o7');
  generateWebFormsProofArtifacts({ packetJsonPath: pAbsentTrunc, outDir: outAbsent });
  const bundleAbsent = JSON.parse(fs.readFileSync(path.join(outAbsent, 'provenance-bundle.json'), 'utf8'));
  assert.ok(bundleAbsent.explainerMarkdown.includes('| Truncated | `unknown (omitted in packet)` |'));
});

test('Proof 3 matches HTTP behaviors strictly by evidence factId, scopes mutations by surface, and resolves unresolved chains per source', () => {
  const dir = makeTempDir();

  // A) Mixed surface with 2 HTTP requests + 1 Page_Load + 1 unmatched HTTP chain
  const mixed = makeReadingRoomLikePacket();
  mixed.surfaces[0].compositionTargetIds = [];
  mixed.clientBehaviorInventory.push({
    clientBehaviorId: 'cb-http-2',
    repo: 'webforms-reading-room',
    surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
    behaviorKind: 'client-http-request',
    targetResolution: 'unique-repository-handler-file',
    safeMetadata: {
      httpMethod: 'POST',
      endpointDeclarationFile: 'SaveOrder.ashx',
      clientEventName: 'not-applicable',
    },
    evidence: makeEv('fact-cb-http-2', 'legacy.webforms.inline-client-http-request.v1', 'Tier3SyntaxOrTextual', 'Shelves.aspx', 38, 39),
  });
  mixed.eventChains.push(
    {
      chainId: 'chain-save-order',
      repo: 'webforms-reading-room',
      surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
      eventSourceId: 'webforms-client-http:save-order',
      handlerId:
        'visualbasic method visualbasic%20type%20ReadingRoom%25400.0.0.0%20ReadingRoom.SaveOrder ProcessSave(unknown%3AHttpContext)->void',
      classification: 'client-http-to-ashx-handler',
      traversalObservation: { stopState: 'no-observed-downstream-edge' },
      ruleIds: ['legacy.webforms.inline-client-http-request.v1', 'legacy.webforms.client-http-handler-resolution.v1'],
      evidenceTiers: ['Tier1Semantic', 'Tier3SyntaxOrTextual'],
      evidence: [
        makeEv('fact-cb-http-2', 'legacy.webforms.inline-client-http-request.v1', 'Tier3SyntaxOrTextual', 'Shelves.aspx', 38, 39),
        makeEv('fact-handler-save', 'legacy.webforms.client-http-handler-resolution.v1', 'Tier1Semantic', 'SaveOrder.vb', 5, 12),
      ],
      callEvidence: [],
    },
    {
      chainId: 'chain-page-load',
      repo: 'webforms-reading-room',
      surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
      eventSourceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
      handlerId:
        'visualbasic method visualbasic%20type%20ReadingRoom%25400.0.0.0%20ReadingRoom.Shelves Page_Load(unknown%3AObject)->void',
      classification: 'server-lifecycle-handler',
      traversalObservation: { stopState: 'no-observed-downstream-edge' },
      ruleIds: ['legacy.webforms.handler-resolution.v1'],
      evidenceTiers: ['Tier1Semantic'],
      evidence: [
        makeEv('fact-handler-load', 'legacy.webforms.handler-resolution.v1', 'Tier1Semantic', 'Shelves.aspx.vb', 12, 16),
      ],
      callEvidence: [],
    },
    {
      chainId: 'chain-unmatched-http',
      repo: 'webforms-reading-room',
      surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
      eventSourceId: 'webforms-client-http:unlinked',
      handlerId:
        'visualbasic method visualbasic%20type%20ReadingRoom%25400.0.0.0%20ReadingRoom.Other RunUnlinked(unknown%3AHttpContext)->void',
      classification: 'client-http-to-ashx-handler',
      traversalObservation: { stopState: 'no-observed-downstream-edge' },
      ruleIds: ['legacy.webforms.client-http-handler-resolution.v1'],
      evidenceTiers: ['Tier1Semantic'],
      evidence: [
        makeEv('fact-handler-unlinked', 'legacy.webforms.client-http-handler-resolution.v1', 'Tier1Semantic', 'Other.vb', 3, 9),
      ],
      callEvidence: [],
    },
  );
  mixed.summary.clientBehaviorCount = 3;
  mixed.summary.eventChainCount = 4;

  const pMixed = path.join(dir, 'mixed.json');
  fs.writeFileSync(pMixed, JSON.stringify(mixed), 'utf8');
  const outMixed = path.join(dir, 'out-mixed');
  generateWebFormsProofArtifacts({ packetJsonPath: pMixed, outDir: outMixed, maxNodes: 15 });
  const mixedLedger = JSON.parse(fs.readFileSync(path.join(outMixed, 'evidence-ledger.json'), 'utf8'));

  const nodeByLabel = (lbl) => mixedLedger.nodes.find((n) => n.label === lbl);
  const previewClient = nodeByLabel('[T3] POST PreviewOrder');
  const saveClient = nodeByLabel('[T3] POST SaveOrder.ashx') || nodeByLabel('[T3] POST SaveOrder');
  const surfaceNode = nodeByLabel('[T2] Shelves.aspx');
  const processHandler = nodeByLabel('[T1] ProcessRequest');
  const saveHandler = nodeByLabel('[T1] ProcessSave');
  const loadHandler = nodeByLabel('[T1] Page_Load');
  const unlinkedHandler = nodeByLabel('[T1] RunUnlinked');

  assert.ok(mixedLedger.edges.some((e) => e.from === previewClient.id && e.to === processHandler.id));
  assert.ok(mixedLedger.edges.some((e) => e.from === saveClient.id && e.to === saveHandler.id));
  // Page_Load must attach to the Page surface, NEVER to POST PreviewOrder
  assert.ok(mixedLedger.edges.some((e) => e.from === surfaceNode.id && e.to === loadHandler.id));
  assert.ok(!mixedLedger.edges.some((e) => e.from === previewClient.id && e.to === loadHandler.id));
  // Unmatched HTTP chain must NOT be attached to an unrelated request or surface
  assert.ok(!mixedLedger.edges.some((e) => e.to === unlinkedHandler.id));

  // B) Two pages with identically named Page_Load handlers -> mutations stay surface-scoped
  const twoPages = makeVbServerOnlyPacket();
  twoPages.surfaces.push({
    surfaceId: 'webforms-surface:vb-sample:Other.aspx',
    repo: 'vb-sample',
    filePath: 'Other.aspx',
    startLine: 1,
    endLine: 20,
    surfaceKind: 'Page',
    codeBehindPath: 'Other.aspx.vb',
    compositionTargetIds: [],
    controls: [],
    evidence: makeEv('fact-surf-other', 'legacy.webforms.surface.v1', 'Tier2Structural', 'Other.aspx', 1, 20),
  });
  twoPages.eventChains.push({
    chainId: 'chain-other-load',
    repo: 'vb-sample',
    surfaceId: 'webforms-surface:vb-sample:Other.aspx',
    eventSourceId: 'webforms-surface:vb-sample:Other.aspx',
    handlerId:
      'visualbasic method visualbasic%20type%20Sample%25400.0.0.0%20Sample.Other Page_Load(unknown%3AObject)->void',
    classification: 'server-lifecycle-handler',
    traversalObservation: { stopState: 'no-observed-downstream-edge' },
    ruleIds: ['legacy.webforms.handler-resolution.v1'],
    evidenceTiers: ['Tier1Semantic'],
    evidence: [
      makeEv('fact-other-load', 'legacy.webforms.handler-resolution.v1', 'Tier1Semantic', 'Other.aspx.vb', 10, 15),
    ],
    callEvidence: [],
  });
  twoPages.summary.surfaceCount = 2;
  twoPages.summary.eventChainCount = 3;

  const pTwoPages = path.join(dir, 'two-pages.json');
  fs.writeFileSync(pTwoPages, JSON.stringify(twoPages), 'utf8');
  const outTwoPages = path.join(dir, 'out-two-pages');
  generateWebFormsProofArtifacts({ packetJsonPath: pTwoPages, outDir: outTwoPages });
  const twoPagesLedger = JSON.parse(fs.readFileSync(path.join(outTwoPages, 'evidence-ledger.json'), 'utf8'));

  const defaultLoadNode = twoPagesLedger.nodes.find(
    (n) => n.side === 'server-handler' && n.surfaceId === 'webforms-surface:vb-sample:Default.aspx' && n.label === '[T1] Page_Load',
  );
  const otherLoadNode = twoPagesLedger.nodes.find(
    (n) => n.side === 'server-handler' && n.surfaceId === 'webforms-surface:vb-sample:Other.aspx' && n.label === '[T1] Page_Load',
  );
  const statusMutNode = twoPagesLedger.nodes.find((n) => n.label === '[T3] StatusLabel.text');
  assert.ok(defaultLoadNode && otherLoadNode && statusMutNode);
  assert.ok(twoPagesLedger.edges.some((e) => e.from === defaultLoadNode.id && e.to === statusMutNode.id));
  assert.ok(!twoPagesLedger.edges.some((e) => e.from === otherLoadNode.id && e.to === statusMutNode.id));

  // C) Two distinct unresolved HTTP requests -> separate per-source unresolved edges
  const multiUnavail = makeUnresolvedServicePostPacket();
  multiUnavail.clientBehaviorInventory[1].safeMetadata.endpointDeclarationFile = 'Api/Delete.ashx';
  multiUnavail.clientBehaviorInventory[1].evidence = makeEv(
    'fact-ng-2',
    'legacy.webforms.angularjs-service-http.v1',
    'Tier3SyntaxOrTextual',
    'Scripts/services.js',
    12,
    15,
  );
  const pMultiUnavail = path.join(dir, 'multi-unavail.json');
  fs.writeFileSync(pMultiUnavail, JSON.stringify(multiUnavail), 'utf8');
  const outMultiUnavail = path.join(dir, 'out-multi-unavail');
  generateWebFormsProofArtifacts({ packetJsonPath: pMultiUnavail, outDir: outMultiUnavail });
  const unavailLedger = JSON.parse(fs.readFileSync(path.join(outMultiUnavail, 'evidence-ledger.json'), 'utf8'));
  const unavailEdges = unavailLedger.edges.filter((e) => e.to === 'handler_unavailable');
  assert.equal(unavailEdges.length, 2);
  assert.deepEqual(unavailEdges[0].provenance.chainIds, ['chain-unavail-1']);
  assert.deepEqual(unavailEdges[1].provenance.chainIds, ['chain-unavail-2']);
});

test('Proof 3 enforces shared maxNodes budget, preserves callEvidenceTruncated, and serializes full >16-row inventory in evidence-ledger.json', () => {
  const dir = makeTempDir();

  // 1. maxNodes < 2 fails closed; maxNodes = 3 strictly caps total emitted nodes <= 3
  const basePacket = makeReadingRoomLikePacket();
  const pBase = path.join(dir, 'base.json');
  fs.writeFileSync(pBase, JSON.stringify(basePacket), 'utf8');
  assert.throws(
    () => generateWebFormsProofArtifacts({ packetJsonPath: pBase, outDir: path.join(dir, 'o-too-small'), maxNodes: 1 }),
    /maxNodes must be >= 2/i,
  );
  const outTight = path.join(dir, 'out-tight');
  generateWebFormsProofArtifacts({ packetJsonPath: pBase, outDir: outTight, maxNodes: 3 });
  const tightBundle = JSON.parse(fs.readFileSync(path.join(outTight, 'provenance-bundle.json'), 'utf8'));
  assert.ok(tightBundle.dataflowIr.nodes.length <= 3);

  // 2a. callEvidenceTruncated + callEvidenceTotalCount surfaced in diagram, Explainer, and ledger
  const truncCalls = makeReadingRoomLikePacket();
  truncCalls.eventChains[0].callEvidenceTruncated = true;
  truncCalls.eventChains[0].callEvidenceTotalCount = 300;
  const pTrunc = path.join(dir, 'trunc.json');
  fs.writeFileSync(pTrunc, JSON.stringify(truncCalls), 'utf8');
  const outTrunc = path.join(dir, 'out-trunc');
  generateWebFormsProofArtifacts({ packetJsonPath: pTrunc, outDir: outTrunc });

  const truncBundle = JSON.parse(fs.readFileSync(path.join(outTrunc, 'provenance-bundle.json'), 'utf8'));
  const handlerNode = truncBundle.dataflowIr.nodes.find((n) => n.id.startsWith('handler_'));
  assert.ok(handlerNode.sublabel.includes('2/300 (trunc)'));
  assert.ok(truncBundle.explainerMarkdown.includes('| Truncated | `true (chain call evidence capped)` |'));
  assert.ok(truncBundle.explainerMarkdown.includes('2 of 300 call facts (truncated)'));

  // 2b. >16 client/server rows: Explainer caps display at 16 and evidence-ledger.json serializes the complete list
  const manyRows = makeReadingRoomLikePacket();
  for (let i = 0; i < 18; i += 1) {
    manyRows.clientBehaviorInventory.push({
      clientBehaviorId: `cb-extra-${i + 1}`,
      repo: 'webforms-reading-room',
      surfaceId: 'webforms-surface:webforms-reading-room:Shelves.aspx',
      behaviorKind: 'widget-event-binding',
      targetResolution: 'no-static-target-declared',
      safeMetadata: {
        httpMethod: 'not-applicable',
        endpointDeclarationFile: 'not-applicable',
        clientEventName: `evt_${i + 1}`,
      },
      evidence: makeEv(`fact-extra-${i + 1}`, 'legacy.webforms.inline-client-behavior.v1', 'Tier3SyntaxOrTextual', 'Shelves.aspx', 40 + i),
    });
  }
  manyRows.summary.clientBehaviorCount = manyRows.clientBehaviorInventory.length;
  const pManyRows = path.join(dir, 'many-rows.json');
  fs.writeFileSync(pManyRows, JSON.stringify(manyRows), 'utf8');
  const outManyRows = path.join(dir, 'out-many-rows');
  generateWebFormsProofArtifacts({ packetJsonPath: pManyRows, outDir: outManyRows });

  const manyBundle = JSON.parse(fs.readFileSync(path.join(outManyRows, 'provenance-bundle.json'), 'utf8'));
  const manyLedger = JSON.parse(fs.readFileSync(path.join(outManyRows, 'evidence-ledger.json'), 'utf8'));
  assert.ok(manyBundle.explainerMarkdown.includes('additional rows omitted from table'));
  assert.ok(Array.isArray(manyLedger.clientServerInventory));
  assert.ok(manyLedger.clientServerInventory.length > 16);
  assert.ok(manyLedger.clientServerInventory.some((r) => r.behavior.includes('evt_18')));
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
