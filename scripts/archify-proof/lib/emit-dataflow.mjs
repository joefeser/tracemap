import {
  assertNoMachineLocalLeaks,
  canonicalJson,
  normalizePortableHtmlPath,
  sha256Hex,
} from './strict-json.mjs';

const NON_AUTHORITY_NOTICE =
  'TraceMap canonical evidence and bounded reports remain the sole authority. Archify is an optional, replaceable visualization consumer. Rendering establishes neither static correctness, runtime dispatch, SQL execution, nor schema compatibility.';

function buildLegendForProjection(projection) {
  const usedVariants = new Set(projection.flows.map((f) => f.variant || 'default'));
  const hasDatabaseNode = projection.nodes.some((n) => n.type === 'database');
  const entries = {};

  if (usedVariants.has('emphasis')) {
    entries.emphasis = { label: 'Tier1 ADO.NET op' };
  }
  if (usedVariants.has('default')) {
    entries.default = { label: 'Tier2 declared SQL ref' };
  }
  if (usedVariants.has('dashed')) {
    entries.dashed = {
      label:
        projection.mode === 'source-binding'
          ? 'Tier3 conditional AST candidate'
          : 'Tier3 syntax candidate',
    };
  }
  if (usedVariants.has('security')) {
    entries.security = { label: 'Tier4 TraceMap gap' };
  }
  if (hasDatabaseNode) {
    entries.database = { label: 'Declared SQL (review-scenario)' };
  }

  return {
    mode: Object.keys(entries).length > 0 ? 'auto' : 'hidden',
    ...(Object.keys(entries).length > 0 ? { entries } : {}),
  };
}

function buildCardsForNativeScan(projection) {
  const ctx = projection.scanContext;
  const sql = projection.sqlSummary;
  const gaps = projection.scopeGaps;
  const omissions = projection.omissions;

  const coverageCard = {
    dot: projection.hasSemanticOps ? 'emerald' : 'amber',
    title: 'Scan Coverage',
    items: [
      `Level: ${ctx.analysisLevel} · Build: ${ctx.buildStatus}`,
      `Commit: ${ctx.commitSha.slice(0, 12)} · Total facts: ${ctx.totalFacts}`,
      `Native inventory: ${ctx.inventoriedFileCount} files${sql.outsideNativeInventoryCount > 0 ? ` (${sql.outsideNativeInventoryCount} outside inventory)` : ''}`,
    ],
  };

  const sqlCard = {
    dot: 'cyan',
    title: 'SQL Operations & Joins',
    items: [
      `DatabaseOperationCandidate: ${sql.databaseOperationCandidateCount} · Admitted SQL joins: 0`,
      `SqlTextUsed: ${sql.sqlTextUsedCount} · SqlCommandDetected: ${sql.sqlCommandDetectedCount} · Dapper: ${sql.dapperCallDetectedCount}`,
      omissions.omittedSourceCount > 0 ||
      omissions.omittedOperationCount > 0 ||
      omissions.omittedFlowCount > 0
        ? `Omitted by cap: ${omissions.omittedSourceCount} callers, ${omissions.omittedOperationCount} op groups, ${omissions.omittedFlowCount} flows (see ledger)`
        : 'Omitted by cap: 0 (all observed operations and flows shown)',
    ],
  };

  const gapRuleSummary = Object.entries(gaps.byRuleId)
    .slice(0, 3)
    .map(([rule, count]) => `${rule}: ${count}`)
    .join('; ');
  const gapCard = {
    dot: 'amber',
    title: 'Gaps & Unassessed Scope',
    items: [
      `Total AnalysisGap (Tier4Unknown): ${gaps.totalAnalysisGaps}`,
      gapRuleSummary || 'No scope-level gap rules recorded',
      projection.outsideNativeInventory.length > 0
        ? `Unassessed outside inventory (via public-slice.json): ${projection.outsideNativeInventory.map((f) => f.filePath.split('/').pop()).join(', ')}`
        : `Target unavailable gaps: ${gaps.targetUnavailableCount} · Dynamic SQL gaps: ${gaps.dynamicSqlBoundaryCount}`,
    ],
  };

  const authorityCard = {
    dot: 'slate',
    title: 'Authority & Ledger',
    items: [
      'Visibility: public-fixture (no raw SQL text or local paths emitted)',
      'Edge keys E1..En map to factIds and line spans in evidence-ledger.json',
      'Absent SQL connections stay absent; Archify rendering adds zero authority',
    ],
  };

  return [coverageCard, sqlCard, gapCard, authorityCard];
}

function buildCardsForSourceBinding(projection) {
  const ctx = projection.bindingContext;
  const gaps = projection.gaps;
  const firstParam = projection.parameters[0] || null;

  const visibilityCard = {
    dot: 'amber',
    title: 'Visibility & Claim Boundary',
    items: [
      `Visibility: ${ctx.visibility} (not a public shareable projection)`,
      `Status: ${ctx.status} · Coverage: ${ctx.coverage}`,
      `Verdict: ${ctx.verdict} · Terminal DB binding: unavailable`,
    ],
  };

  const omissions = projection.omissions || { omittedTableRefCount: 0, omittedUnsupportedEdgeCount: 0 };
  const conditionalCard = {
    dot: 'cyan',
    title: 'Conditional Profile Mapping',
    items: [
      `Profile: ${ctx.profile} · Commit: ${ctx.commitSha.slice(0, 12)}`,
      `Template (${ctx.template.valuesOrigin}): ${ctx.template.databaseOwner}.${ctx.template.objectQualifier}${ctx.procedureName || ''}`,
      firstParam
        ? `Positional param [T3]: ${firstParam.sourceName}[${firstParam.sourceOrdinal}] (${firstParam.sourceType}) -> ${firstParam.sqlName} (${firstParam.declaredSqlType})`
        : omissions.omittedTableRefCount > 0
          ? `Positional param candidates: 0 · Omitted SQL table refs: ${omissions.omittedTableRefCount} (see ledger)`
          : 'Positional parameter candidates: 0',
      ...(omissions.omittedTableRefCount > 0 && firstParam
        ? [`Omitted SQL table refs (5-row cap): ${omissions.omittedTableRefCount} (see ledger)`]
        : []),
    ],
  };

  const gapCard = {
    dot: 'orange',
    title: `Explicit Tier4 Gaps (${gaps.totalGaps})`,
    items: [
      `Source-binding gaps: ${gaps.sourceBindingGapCount} (dispatch, owner/qualifier, PetaPoco transport, hydration)`,
      `SQL selection gaps: ${gaps.sqlSelectionGapCount} (SELECT * unsupported, script/session context unmodeled)`,
      'StoredProcedure intent translates to ;Exec text; final SqlCommand transport is unverified',
    ],
  };

  const authorityCard = {
    dot: 'slate',
    title: 'Authority & Ledger',
    items: [
      'Separately admitted local-only binding report; default scanner facts unchanged',
      'Edge keys E1..En map to methodSyntaxSha256 and exact spans in evidence-ledger.json',
      'No DB connection, build, or SQL execution; Archify rendering adds zero authority',
    ],
  };

  return [visibilityCard, conditionalCard, gapCard, authorityCard];
}

/**
 * Emits:
 * 1. Closed Archify Data Flow v1 JSON IR (`schema_version: 1`, `diagram_type: "dataflow"`)
 * 2. Companion `evidence-ledger.json` (deterministic, exact SHA-256 bindings)
 * 3. `provenance-bundle.json` (wrapping the closed IR + exact provenance hashes)
 */
export function emitDataflowAndLedger(projection, options) {
  const {
    generatorSha256,
    generatorVersion,
    portableOutput = 'reports/sql-evidence-dataflow.html',
    qualityProfile = 'showcase',
    trustedFixtureDigestVerified = false,
  } = options;

  const safePortableOutput = normalizePortableHtmlPath(portableOutput, 'portableOutput');
  const legend = buildLegendForProjection(projection);
  const cards =
    projection.mode === 'source-binding'
      ? buildCardsForSourceBinding(projection)
      : buildCardsForNativeScan(projection);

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
  assertNoMachineLocalLeaks(dataflowIrText, 'dataflowIr');
  const dataflowIrSha256 = sha256Hex(dataflowIrText);

  // Hash ONLY the privacy-projected bounded input + selection parameters (never raw
  // unprojected scan artifacts, preserving AGENTS.md shareable-artifact hashing rules).
  const boundedInputProjection =
    projection.mode === 'source-binding'
      ? {
          mode: projection.mode,
          visibility: projection.visibility,
          selectionParams: projection.selectionParams,
          qualityProfile,
          portableOutput: safePortableOutput,
          bindingContext: projection.bindingContext,
          parameters: projection.parameters,
          gaps: projection.gaps,
          omissions: projection.omissions,
          nodes: projection.nodes,
          edges: projection.ledgerEdges,
        }
      : {
          mode: projection.mode,
          visibility: projection.visibility,
          selectionParams: projection.selectionParams,
          qualityProfile,
          portableOutput: safePortableOutput,
          scanContext: projection.scanContext,
          sqlSummary: projection.sqlSummary,
          outsideNativeInventory: projection.outsideNativeInventory,
          scopeGaps: projection.scopeGaps,
          omissions: projection.omissions,
          nodes: projection.nodes,
          edges: projection.ledgerEdges,
        };
  const boundedInputSha256 = sha256Hex(canonicalJson(boundedInputProjection));

  const evidenceLedger = {
    schemaVersion: 'tracemap-archify-sql-evidence-ledger/1',
    authorityBoundary: NON_AUTHORITY_NOTICE,
    visibility: projection.visibility,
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
    ...(projection.mode === 'source-binding'
      ? {
          bindingContext: projection.bindingContext,
          parameters: projection.parameters,
          gaps: projection.gaps,
          omissions: projection.omissions,
          limitations: projection.limitations,
        }
      : {
          scanContext: projection.scanContext,
          sqlSummary: projection.sqlSummary,
          outsideNativeInventory: projection.outsideNativeInventory,
          scopeGaps: projection.scopeGaps,
          omissions: projection.omissions,
        }),
    nodes: projection.nodes,
    edges: projection.ledgerEdges,
  };

  const evidenceLedgerText = canonicalJson(evidenceLedger, { pretty: true });
  assertNoMachineLocalLeaks(evidenceLedgerText, 'evidence-ledger.json');
  const evidenceLedgerSha256 = sha256Hex(evidenceLedgerText);

  const provenanceBundle = {
    schemaVersion: 'tracemap-archify-sql-provenance-bundle/1',
    authorityBoundary: NON_AUTHORITY_NOTICE,
    visibility: projection.visibility,
    mode: projection.mode,
    generatorVersion,
    generatorSha256,
    boundedInputSha256,
    evidenceLedgerSha256,
    dataflowIrSha256,
    dataflowIr,
  };

  const provenanceBundleText = canonicalJson(provenanceBundle, { pretty: true });
  assertNoMachineLocalLeaks(provenanceBundleText, 'provenance-bundle.json');
  const provenanceBundleSha256 = sha256Hex(provenanceBundleText);

  return {
    dataflowIr,
    dataflowIrText,
    dataflowIrSha256,
    boundedInputSha256,
    evidenceLedger,
    evidenceLedgerText,
    evidenceLedgerSha256,
    provenanceBundle,
    provenanceBundleText,
    provenanceBundleSha256,
  };
}
