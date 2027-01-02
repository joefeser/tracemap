import {
  assertNoMachineLocalLeaks,
  canonicalJson,
  normalizePortableHtmlPath,
  sha256Hex,
} from './strict-json.mjs';

const NON_AUTHORITY_NOTICE =
  'TraceMap webforms-modernization-packet.v1 remains the sole static evidence authority. Archify Data Flow and Explainer views are optional, replaceable local-only visualization consumers. Rendering establishes neither runtime reachability, business intent, nor migration authority.';

function escapePipeCell(text) {
  return String(text || '')
    .replace(/\r?\n/g, ' ')
    .replace(/\|/g, '\\|')
    .trim();
}

function buildLegendForWebForms(projection) {
  const usedVariants = new Set(projection.flows.map((f) => f.variant || 'default'));
  const hasDatabaseNode = projection.nodes.some((n) => n.type === 'database');
  const entries = {};

  if (usedVariants.has('emphasis')) {
    entries.emphasis = { label: 'Tier1 handler' };
  }
  if (usedVariants.has('default')) {
    entries.default = { label: 'Tier2 markup' };
  }
  if (usedVariants.has('dashed')) {
    entries.dashed = { label: 'Tier3 syntax' };
  }
  if (usedVariants.has('security')) {
    entries.security = { label: 'Tier4 gap' };
  }
  if (hasDatabaseNode) {
    entries.database = { label: 'DB boundary' };
  }

  return {
    mode: Object.keys(entries).length > 0 ? 'auto' : 'hidden',
    ...(Object.keys(entries).length > 0 ? { entries } : {}),
  };
}

function formatTruncatedStatus(sum) {
  if (sum.truncated === true && sum.anyCallEvidenceTruncated) {
    return 'true (packet and call evidence capped)';
  }
  if (sum.truncated === true) {
    return 'true';
  }
  if (sum.anyCallEvidenceTruncated) {
    return 'true (chain call evidence capped)';
  }
  if (sum.truncated === null) {
    return 'unknown (omitted in packet)';
  }
  return 'false';
}

function buildCardsForWebForms(projection) {
  const ctx = projection.packetContext;
  const src = ctx.sources[0];
  const sum = ctx.summary;
  const om = projection.omissions;
  const totalOmitted =
    om.omittedSurfaceCount +
    om.omittedClientItemCount +
    om.omittedChainCount +
    om.omittedServerItemCount +
    (om.omittedGapCount || 0) +
    om.omittedFlowCount;

  return [
    {
      dot: 'amber',
      title: 'Local-Only & Coverage',
      items: [
        `Claim level: ${ctx.claimLevel} (never share outside owner-approved local storage)`,
        `Coverage: ${ctx.coverage} · Build: ${src.buildStatus}`,
        `Source commit: ${src.commitSha.slice(0, 12)} · Analysis: ${src.analysisLevel}`,
      ],
    },
    {
      dot: 'cyan',
      title: 'Client vs. Server Summary',
      items: [
        `Surfaces: ${sum.surfaceCount} · Client behaviors: ${sum.clientBehaviorCount} · Server behaviors: ${sum.serverBehaviorCount}`,
        `Event chains: ${sum.eventChainCount} · Downstream boundaries: ${sum.downstreamBoundaryCount}`,
        totalOmitted > 0
          ? `Diagram omissions by cap: ${totalOmitted} items (full inventory in evidence-ledger.json)`
          : 'Diagram omissions by cap: 0 (all retained slice elements represented)',
      ],
    },
    {
      dot: 'orange',
      title: `Explicit Gaps (${sum.gapCount})`,
      items: [
        `Gap classifications: ${projection.gapSummary.length} (${projection.gapSummary.slice(0, 2).map((g) => `${g.classification}: ${g.count}`).join('; ') || 'none'})`,
        `Packet truncated: ${formatTruncatedStatus(sum)} · Reduction reasons: ${sum.coverageReductionReasons.length}`,
        'Absence of a backend terminal is not proof that the slice has no backend behavior',
      ],
    },
    {
      dot: 'slate',
      title: 'Owner Decision Boundary',
      items: [
        `Structural slice candidates: ${sum.structuralSliceCandidateCount} (ownerNamingRequired: true)`,
        `Owner questions to resolve: ${projection.ownerQuestions.length} (see Explainer checklist)`,
        'Static evidence only; no runtime execution, business intent, or target design inferred',
      ],
    },
  ];
}

function buildExplainerMarkdown(projection, { embeddedDiagramFilename, qualityProfile }) {
  const ctx = projection.packetContext;
  const src = ctx.sources[0];
  const sum = ctx.summary;
  const firstSurface = projection.nodes.find((n) => n.side === 'client-surface');
  const firstClient = projection.nodes.find(
    (n) => n.side === 'client-behavior' || n.side === 'server-control',
  );
  const firstHandler = projection.nodes.find(
    (n) => n.side === 'server-handler' || n.side === 'unresolved',
  );
  const firstGap = projection.nodes.find((n) => n.side === 'gap');

  const scopeText = `local-only · ${src.analysisLevel} · ${sum.gapCount} gaps`;
  const lines = [];

  lines.push(`# ${projection.title} {#webforms-briefing}`);
  lines.push('');
  lines.push(
    `This local-only static slice covers \`${sum.surfaceCount}\` surface(s), \`${sum.clientBehaviorCount}\` client behavior(s), \`${sum.eventChainCount}\` event chain(s), and \`${sum.gapCount}\` explicit gaps.`,
  );
  lines.push('');
  lines.push(
    `- Static packet coverage is \`${ctx.coverage}\` with build status \`${src.buildStatus}\` at commit \`${src.commitSha.slice(0, 12)}\`.`,
  );
  lines.push(
    `- Client markup and script candidates stay separated from server handlers, server mutations, and unresolved boundaries.`,
  );
  lines.push(
    `- Downstream boundaries retained: \`${sum.downstreamBoundaryCount}\`; structural slice naming still requires an owner (\`ownerNamingRequired=true\`).`,
  );
  lines.push(
    `- All findings come strictly from \`webforms-modernization.json\` (\`${ctx.packetId}\`) with no runtime execution or inferred business intent.`,
  );
  lines.push('');
  lines.push(`@answer scope="${scopeText}"`);
  lines.push(`@meta locale=en quality_profile=${qualityProfile}`);
  lines.push('');

  // Panel 1: Embedded Data Flow Diagram + Guided Operator Steps
  lines.push('## How do client and server pieces connect in this slice? {#slice-map}');
  lines.push('');
  lines.push(
    `@diagram dataflow id=slice-flow source=${embeddedDiagramFilename} title="${projection.title}"`,
  );
  lines.push('');
  lines.push('@steps id=slice-walkthrough');
  if (firstSurface) {
    lines.push(
      `| step-surface | ${escapePipeCell(firstSurface.label)} | Start with declared Web Forms markup surfaces (\`${sum.surfaceCount}\` surface(s)); static declarations do not prove runtime activation. | slice-flow | ${firstSurface.id} |`,
    );
  }
  if (firstClient) {
    const clientNote =
      sum.clientBehaviorCount > 0
        ? `Review \`${sum.clientBehaviorCount}\` client-side syntax behavior(s) separately from server postback handlers.`
        : 'Zero client-side JS behaviors were retained; start from declared server controls and page lifecycle hooks.';
    lines.push(
      `| step-client | ${escapePipeCell(firstClient.label)} | ${escapePipeCell(clientNote)} | slice-flow | ${firstClient.id} |`,
    );
  }
  if (firstHandler) {
    const handlerNote =
      firstHandler.side === 'unresolved'
        ? 'No server handler identity was statically proven; inspect unresolved bindings before assuming server code.'
        : `Inspect statically resolved server handlers (\`${sum.eventChainCount}\` chain(s)) and their retained call evidence.`;
    lines.push(
      `| step-handler | ${escapePipeCell(firstHandler.label)} | ${escapePipeCell(handlerNote)} | slice-flow | ${firstHandler.id} |`,
    );
  }
  if (firstGap) {
    lines.push(
      `| step-gaps | ${escapePipeCell(firstGap.label)} | Check all \`${sum.gapCount}\` explicit Tier4 gaps before treating any missing backend path as absence. | slice-flow | ${firstGap.id} |`,
    );
  }
  lines.push('');

  // Panel 2: Client vs Server Inventory Table
  lines.push('## Which behaviors are client-side versus server-side? {#client-server}');
  lines.push('');
  lines.push(
    'Each row maps an observed behavior to its exact source span, evidence tier, and TraceMap rule.',
  );
  lines.push('');
  lines.push('| Side | Observed behavior | Evidence |');
  lines.push('| --- | --- | --- |');
  const maxTableRows = 16;
  const shownRows = projection.clientServerRows.slice(0, maxTableRows);
  for (const row of shownRows) {
    const badge =
      row.tier === 'Tier1Semantic'
        ? ' {good:Tier1}'
        : row.tier === 'Tier4Unknown'
          ? ' {bad:Gap}'
          : row.tier === 'Tier3SyntaxOrTextual'
            ? ' {caution:Tier3}'
            : '';
    lines.push(
      `| ${escapePipeCell(row.side)} | ${escapePipeCell(row.behavior)}${badge} | ${escapePipeCell(row.evidence)} |`,
    );
  }
  if (projection.clientServerRows.length > maxTableRows) {
    lines.push(
      `| Note | \`${projection.clientServerRows.length - maxTableRows}\` additional rows omitted from table | Inspect \`evidence-ledger.json\` for the complete list |`,
    );
  }
  lines.push('');

  // Panel 3: Coverage Gaps & Non-Claims
  lines.push('## What evidence is missing or reduced? {#gaps-and-limits}');
  lines.push('');
  lines.push('@facts');
  lines.push(`| Packet ID | \`${ctx.packetId}\` |`);
  lines.push(`| Visibility | \`${ctx.claimLevel}\` (local operator use only) |`);
  lines.push(`| Coverage | \`${ctx.coverage}\` |`);
  lines.push(`| Truncated | \`${formatTruncatedStatus(sum)}\` |`);
  lines.push(`| Downstream boundaries | \`${sum.downstreamBoundaryCount}\` retained |`);
  lines.push(`| Identity / batch items | \`${sum.identityStateCount}\` identity · \`${sum.batchDataMovementCount}\` batch |`);
  lines.push('');
  if (projection.gapSummary.length > 0) {
    lines.push('| Gap classification | Count | Sample location |');
    lines.push('| --- | --- | --- |');
    for (const g of projection.gapSummary.slice(0, 12)) {
      const sampleLoc = g.sampleLocations.length > 0 ? `\`${g.sampleLocations[0]}\`` : '`scope-level`';
      lines.push(`| \`${escapePipeCell(g.classification)}\` | ${g.count} | ${sampleLoc} |`);
    }
    lines.push('');
  }
  lines.push('@callout level=warning title="Local-only static boundary and non-claims"');
  lines.push(
    '| Keep this briefing and its companion ledger in owner-controlled local storage only. |',
  );
  lines.push(
    '| Static evidence does not prove runtime reachability, event firing, persistence, business intent, or migration safety. |',
  );
  lines.push('');

  // Panel 4: Operator Modernization Decisions
  lines.push('## What must an operator decide before modernizing this slice? {#owner-decisions}');
  lines.push('');
  lines.push('@callout level=open-question title="Owner capability naming required"');
  lines.push(
    '| TraceMap groups surfaces strictly by static composition and never infers business capability names. Assign an owner-validated slice name before planning target architecture. |',
  );
  lines.push('');
  for (const q of projection.ownerQuestions) {
    lines.push(`- [ ] ${q.replace(/\r?\n/g, ' ').trim()}`);
  }
  lines.push('');

  return `${lines.join('\n')}`;
}

/**
 * Emits:
 * 1. Closed Archify Data Flow v1 JSON IR (`schema_version: 1`, `diagram_type: "dataflow"`)
 * 2. Complementary Archify Explainer v1 Markdown (`slice-explainer.archify.md`)
 * 3. Companion local-only `evidence-ledger.json`
 * 4. `provenance-bundle.json` binding exact generator & projected-input digests
 */
export function emitWebFormsArtifacts(projection, options) {
  const {
    generatorSha256,
    generatorVersion,
    portableOutput = 'reports/slice-dataflow.html',
    embeddedDiagramFilename = 'slice-dataflow.json',
    qualityProfile = 'showcase',
    trustedFixtureDigestVerified = false,
  } = options;

  if (projection.visibility !== 'local-only') {
    throw new Error(`Refused: Web Forms artifacts must remain local-only (got "${projection.visibility}").`);
  }

  const safePortableOutput = normalizePortableHtmlPath(portableOutput, 'portableOutput');
  const legend = buildLegendForWebForms(projection);
  const cards = buildCardsForWebForms(projection);

  const dataflowIr = {
    schema_version: 1,
    diagram_type: 'dataflow',
    meta: {
      title: projection.title,
      subtitle: projection.subtitle,
      output: safePortableOutput,
      quality_profile: qualityProfile,
      feedback_links: false,
      legend,
    },
    stages: projection.stages,
    nodes: projection.nodes.map((node) => ({
      id: node.id,
      type: node.type,
      label: node.label,
      sublabel: node.sublabel,
      explanation: node.explanation,
      icon: 'none',
      stage: node.stage,
      row: node.row,
    })),
    flows: projection.flows.map((flow) => ({
      id: flow.id,
      from: flow.from,
      to: flow.to,
      label: flow.label,
      ...(flow.classification ? { classification: flow.classification } : {}),
      variant: flow.variant,
    })),
    cards,
  };

  const dataflowIrText = canonicalJson(dataflowIr, { pretty: true });
  assertNoMachineLocalLeaks(dataflowIrText, 'slice-dataflow.json');
  const dataflowIrSha256 = sha256Hex(dataflowIrText);

  const explainerMarkdownText = buildExplainerMarkdown(projection, {
    embeddedDiagramFilename,
    qualityProfile,
  });
  assertNoMachineLocalLeaks(explainerMarkdownText, 'slice-explainer.archify.md');
  const explainerMarkdownSha256 = sha256Hex(explainerMarkdownText);

  // Hash ONLY the privacy-projected packet evidence and selection parameters
  const boundedInputProjection = {
    mode: projection.mode,
    visibility: projection.visibility,
    selectionParams: projection.selectionParams,
    qualityProfile,
    portableOutput: safePortableOutput,
    packetContext: projection.packetContext,
    clientServerRows: projection.clientServerRows,
    gapSummary: projection.gapSummary,
    ownerQuestions: projection.ownerQuestions,
    omissions: projection.omissions,
    nodes: projection.nodes,
    edges: projection.ledgerEdges,
  };
  const boundedInputSha256 = sha256Hex(canonicalJson(boundedInputProjection));

  const evidenceLedger = {
    schemaVersion: 'tracemap-archify-webforms-evidence-ledger/1',
    authorityBoundary: NON_AUTHORITY_NOTICE,
    visibility: 'local-only',
    mode: projection.mode,
    generator: {
      version: generatorVersion,
      sha256: generatorSha256,
    },
    boundedInput: {
      sha256: boundedInputSha256,
      trustedFixtureDigestVerified: Boolean(trustedFixtureDigestVerified),
      selectionParams: projection.selectionParams,
      qualityProfile,
      portableOutput: safePortableOutput,
    },
    dataflowIr: {
      schemaVersion: 1,
      diagramType: 'dataflow',
      sha256: dataflowIrSha256,
      stageCount: dataflowIr.stages.length,
      nodeCount: dataflowIr.nodes.length,
      flowCount: dataflowIr.flows.length,
    },
    explainer: {
      schemaVersion: 1,
      embeddedDiagramFilename,
      markdownSha256: explainerMarkdownSha256,
      panelCount: 4,
    },
    packetContext: projection.packetContext,
    clientServerInventory: projection.clientServerRows,
    gapSummary: projection.gapSummary,
    ownerQuestions: projection.ownerQuestions,
    limitations: projection.limitations,
    omissions: projection.omissions,
    nodes: projection.nodes,
    edges: projection.ledgerEdges,
  };

  const evidenceLedgerText = canonicalJson(evidenceLedger, { pretty: true });
  assertNoMachineLocalLeaks(evidenceLedgerText, 'evidence-ledger.json');
  const evidenceLedgerSha256 = sha256Hex(evidenceLedgerText);

  const provenanceBundle = {
    schemaVersion: 'tracemap-archify-webforms-provenance-bundle/1',
    authorityBoundary: NON_AUTHORITY_NOTICE,
    visibility: 'local-only',
    mode: projection.mode,
    generatorVersion,
    generatorSha256,
    boundedInputSha256,
    evidenceLedgerSha256,
    dataflowIrSha256,
    explainerMarkdownSha256,
    dataflowIr,
    explainerMarkdown: explainerMarkdownText,
  };

  const provenanceBundleText = canonicalJson(provenanceBundle, { pretty: true });
  assertNoMachineLocalLeaks(provenanceBundleText, 'provenance-bundle.json');
  const provenanceBundleSha256 = sha256Hex(provenanceBundleText);

  return {
    dataflowIr,
    dataflowIrText,
    dataflowIrSha256,
    explainerMarkdownText,
    explainerMarkdownSha256,
    boundedInputSha256,
    evidenceLedger,
    evidenceLedgerText,
    evidenceLedgerSha256,
    provenanceBundle,
    provenanceBundleText,
    provenanceBundleSha256,
  };
}
