import path from 'node:path';
import { assertSafePositiveInt, ordinalCompare, splitTopLevel } from './strict-json.mjs';

const MAX_STAGE_ROWS = 5;

function clampText(text, maxLen) {
  const s = String(text || '');
  if (s.length <= maxLen) return s;
  return `${s.slice(0, maxLen - 1)}…`;
}

function shortFileName(relPath) {
  if (!relPath) return 'unknown';
  return path.posix.basename(relPath);
}

function tierTag(tier) {
  if (tier === 'Tier1Semantic') return '[T1]';
  if (tier === 'Tier2Structural') return '[T2]';
  if (tier === 'Tier3SyntaxOrTextual') return '[T3]';
  return '[T4]';
}

function formatCallCountCompact(ch) {
  if (ch.callEvidenceTruncated) {
    return `${ch.callEvidence.length}/${ch.callEvidenceTotalCount} (trunc)`;
  }
  const count = ch.callEvidenceTotalCount ?? ch.callEvidence.length;
  return `${count} call${count === 1 ? '' : 's'}`;
}

function formatCallCountProse(ch) {
  if (ch.callEvidenceTruncated) {
    return `${ch.callEvidence.length} of ${ch.callEvidenceTotalCount} call facts (truncated)`;
  }
  const count = ch.callEvidenceTotalCount ?? ch.callEvidence.length;
  return `${count} call fact${count === 1 ? '' : 's'}`;
}

/**
 * Extracts a clean display name from a TraceMap canonical handlerId such as:
 * "visualbasic method visualbasic%20type%20ReadingRoom%25400.0.0.0%20ReadingRoom.PreviewOrder ProcessRequest(unknown%3AHttpContext)->void"
 */
export function formatHandlerDisplayName(handlerId) {
  if (!handlerId) return 'Handler Unavailable';
  const parts = handlerId.trim().split(/\s+/);
  const sigToken = parts.find((p) => p.includes('(')) || parts[parts.length - 1] || handlerId;
  const methodName = sigToken.slice(0, sigToken.indexOf('(') >= 0 ? sigToken.indexOf('(') : sigToken.length);
  let ownerShort = '';
  const typeToken = parts.find((p) => p.includes('%20type%20'));
  if (typeToken) {
    try {
      const decoded = decodeURIComponent(typeToken);
      const lastSpace = decoded.lastIndexOf(' ');
      const fullType = lastSpace >= 0 ? decoded.slice(lastSpace + 1) : decoded;
      const typeParts = splitTopLevel(fullType, '.');
      ownerShort = typeParts[typeParts.length - 1] || '';
    } catch {
      ownerShort = '';
    }
  }
  return ownerShort ? `${ownerShort}.${methodName}` : methodName;
}

function shortTargetName(targetId) {
  if (!targetId) return 'unknown';
  const parts = splitTopLevel(targetId, '.');
  return parts[parts.length - 1] || targetId;
}

function summarizeGapsByClassification(gaps) {
  const map = new Map();
  for (const g of gaps) {
    if (!map.has(g.classification)) {
      map.set(g.classification, {
        classification: g.classification,
        count: 0,
        ruleIds: new Set(),
        tiers: new Set(),
        sampleLocations: [],
        gapIds: [],
      });
    }
    const entry = map.get(g.classification);
    entry.count += 1;
    entry.ruleIds.add(g.ruleId);
    entry.tiers.add(g.evidenceTier);
    entry.gapIds.push(g.gapId);
    if (g.filePath && entry.sampleLocations.length < 3) {
      const loc = g.startLine ? `${g.filePath}:${g.startLine}` : g.filePath;
      if (!entry.sampleLocations.includes(loc)) {
        entry.sampleLocations.push(loc);
      }
    }
  }
  return [...map.values()]
    .map((e) => ({
      classification: e.classification,
      count: e.count,
      ruleIds: [...e.ruleIds].sort(ordinalCompare),
      evidenceTiers: [...e.tiers].sort(ordinalCompare),
      sampleLocations: e.sampleLocations.sort(ordinalCompare),
      gapIds: e.gapIds.sort(ordinalCompare),
    }))
    .sort((a, b) => b.count - a.count || ordinalCompare(a.classification, b.classification));
}

/**
 * Projects a local-only TraceMap webforms-modernization-packet.v1 into a compact
 * 2..3-stage Client vs. Server vs. Gaps Data Flow v1 graph + structured Explainer v1 briefing.
 *
 * Keeping the diagram to at most 3 horizontal stages ensures:
 * 1. Zero skipped-stage corridor blockers (all flows move strictly stage 0 -> 1 -> 2).
 * 2. Both standalone Data Flow v1 AND embedded Explainer v1 `--browser-check` pass
 *    Archify's strict 10px (1280px) / 75%-of-body (1440px) text readability floor
 *    using the exact same single canonical `slice-dataflow.json`.
 *
 * Epistemic contract:
 * - Strictly preserves visibility: "local-only" (never shareable/public).
 * - Explicitly separates client-side behavior (markup/JS/HTTP requests) from
 *   server-side behavior (handlers, control-state mutations, declared composition,
 *   downstream boundaries).
 * - Never promotes syntax/inferred facts to Tier1Semantic; never invents server
 *   handlers for `handler-unavailable` chains; never invents backend terminals or
 *   business capability names (`ownerNamingRequired` remains explicit).
 * - Joins HTTP client requests and server mutations strictly by exact evidence/surface
 *   identity; omits ambiguous edges instead of guessing across endpoints or pages.
 * - Enforces both Archify's 0..4 row ceiling per stage AND the shared `maxNodes`
 *   budget across all stages with explicit omission accounting.
 */
export function projectWebFormsSlice(evidence, options = {}) {
  if (evidence.kind !== 'webforms-modernization-packet') {
    throw new Error(`projectWebFormsSlice expected webforms-modernization-packet, got "${evidence.kind}".`);
  }
  const maxNodes = assertSafePositiveInt(options.maxNodes ?? 13, 'maxNodes');
  if (maxNodes < 2) {
    throw new Error(`maxNodes must be >= 2 for a valid Archify Data Flow diagram (got ${maxNodes}).`);
  }
  const maxFlows = assertSafePositiveInt(options.maxFlows ?? 18, 'maxFlows');

  const surfacesSorted = [...evidence.surfaces].sort(
    (a, b) => ordinalCompare(a.filePath, b.filePath) || ordinalCompare(a.surfaceId, b.surfaceId),
  );
  const surfaceById = new Map(surfacesSorted.map((s) => [s.surfaceId, s]));
  const controlById = new Map();
  for (const s of surfacesSorted) {
    for (const c of s.controls) {
      controlById.set(c.controlIdentity, { ...c, surfaceId: s.surfaceId, surfaceFile: s.filePath });
    }
  }

  // Sort client behaviors deterministically, prioritizing client-http-request first
  const clientBehaviorsSorted = [...evidence.clientBehaviors].sort(
    (a, b) =>
      (a.behaviorKind === 'client-http-request' ? 0 : 1) -
        (b.behaviorKind === 'client-http-request' ? 0 : 1) ||
      ordinalCompare(a.evidence.filePath, b.evidence.filePath) ||
      (a.evidence.startLine ?? 0) - (b.evidence.startLine ?? 0) ||
      ordinalCompare(a.clientBehaviorId, b.clientBehaviorId),
  );
  const serverBehaviorsSorted = [...evidence.serverBehaviors].sort(
    (a, b) =>
      ordinalCompare(a.evidence.filePath, b.evidence.filePath) ||
      (a.evidence.startLine ?? 0) - (b.evidence.startLine ?? 0) ||
      ordinalCompare(a.serverBehaviorId, b.serverBehaviorId),
  );
  const serverBehaviorHandlerKeys = new Set(
    serverBehaviorsSorted
      .filter((sb) => sb.safeMetadata.handlerName)
      .map((sb) => `${sb.surfaceId}|${sb.safeMetadata.handlerName}`),
  );

  // Prioritize chains with resolved handlers that have server control mutations or call evidence
  const chainsSorted = [...evidence.eventChains].sort((a, b) => {
    const aResolved = a.handlerId ? 0 : 1;
    const bResolved = b.handlerId ? 0 : 1;
    if (aResolved !== bResolved) return aResolved - bResolved;
    const aName = formatHandlerDisplayName(a.handlerId);
    const bName = formatHandlerDisplayName(b.handlerId);
    const aSimple = aName.includes('.') ? aName.slice(aName.lastIndexOf('.') + 1) : aName;
    const bSimple = bName.includes('.') ? bName.slice(bName.lastIndexOf('.') + 1) : bName;
    const aHasMut = serverBehaviorHandlerKeys.has(`${a.surfaceId}|${aSimple}`) ? 0 : 1;
    const bHasMut = serverBehaviorHandlerKeys.has(`${b.surfaceId}|${bSimple}`) ? 0 : 1;
    if (aHasMut !== bHasMut) return aHasMut - bHasMut;
    const aCalls = a.callEvidenceTotalCount ?? a.callEvidence.length;
    const bCalls = b.callEvidenceTotalCount ?? b.callEvidence.length;
    if (bCalls !== aCalls) return bCalls - aCalls;
    return ordinalCompare(a.chainId, b.chainId);
  });

  const boundariesSorted = [...evidence.downstreamBoundaries].sort((a, b) =>
    ordinalCompare(a.boundaryId, b.boundaryId),
  );
  const gapSummary = summarizeGapsByClassification(evidence.gaps);
  const anyCallEvidenceTruncated = chainsSorted.some((c) => c.callEvidenceTruncated);

  const nodes = [];
  const flows = [];
  const ledgerEdges = [];
  const omittedSurfaces = [];
  const omittedClientItems = [];
  const omittedChains = [];
  const omittedServerItems = [];
  const omittedGaps = [];
  const omittedFlows = [];

  function remainingNodeBudget() {
    return Math.max(0, maxNodes - nodes.length);
  }

  let edgeSeq = 0;
  function tryAddFlow({ from, to, tier, variant, label, classification = null, relationship, provenance }) {
    if (flows.length >= maxFlows) {
      omittedFlows.push({
        from,
        to,
        tier,
        relationship,
        reason: 'max-flows-cap',
        provenance,
      });
      return null;
    }
    edgeSeq += 1;
    const edgeKey = `E${edgeSeq}`;
    const flowId = `flow_${edgeKey.toLowerCase()}`;
    const flow = {
      id: flowId,
      from,
      to,
      label: `${label} · ${edgeKey}`,
      variant,
    };
    if (classification) flow.classification = classification;
    flows.push(flow);
    ledgerEdges.push({
      edgeKey,
      flowId,
      from,
      to,
      tier,
      relationship,
      provenance,
    });
    return edgeKey;
  }

  const hasClientBehaviors = clientBehaviorsSorted.length > 0;
  const resolvedChains = chainsSorted.filter((c) => c.handlerId != null);
  const unavailableChains = chainsSorted.filter((c) => c.handlerId == null);
  const downstreamGapEntry = gapSummary.find((g) => g.classification === 'DownstreamWithoutSupportedTerminal');
  const scopeGapEntries = gapSummary.filter((g) => g.classification !== 'DownstreamWithoutSupportedTerminal');

  // Shared cross-stage minimum reservations so tight maxNodes budgets remain balanced
  const stage1HasCandidates =
    resolvedChains.length > 0 ||
    unavailableChains.length > 0 ||
    surfacesSorted.some((s) =>
      s.compositionTargetIds.some((t) => !t.startsWith('webforms-surface:') && !t.startsWith('webforms-placeholder:')),
    );
  const stage2HasCandidates =
    serverBehaviorsSorted.length > 0 ||
    boundariesSorted.length > 0 ||
    Boolean(downstreamGapEntry) ||
    scopeGapEntries.length > 0;
  const minReserveStage1 = stage1HasCandidates ? 1 : 0;
  const minReserveStage2 = stage2HasCandidates && maxNodes >= 3 ? 1 : 0;

  // =========================================================================
  // Stage 0: Surfaces [T2] + Client Behaviors [T3] (or Server Controls [T2])
  // =========================================================================
  let stage0Row = 0;
  const stage0TotalBudget = Math.min(
    MAX_STAGE_ROWS,
    Math.max(1, remainingNodeBudget() - minReserveStage1 - minReserveStage2),
  );
  const maxSurfacesInStage0 = Math.min(2, stage0TotalBudget);
  const selectedSurfaces = surfacesSorted.slice(0, maxSurfacesInStage0);
  for (const dropped of surfacesSorted.slice(maxSurfacesInStage0)) {
    omittedSurfaces.push({ surfaceId: dropped.surfaceId, filePath: dropped.filePath, reason: 'stage-or-node-cap' });
  }
  const surfaceNodeIdById = new Map();
  for (const s of selectedSurfaces) {
    const id = `surface_${stage0Row + 1}`;
    surfaceNodeIdById.set(s.surfaceId, id);
    nodes.push({
      id,
      stage: 0,
      row: stage0Row,
      type: 'frontend',
      side: 'client-surface',
      label: clampText(`[T2] ${shortFileName(s.filePath)}`, 23),
      sublabel: clampText(`${s.surfaceKind} · ${s.controls.length} ctrl · L${s.startLine ?? 1}`, 34),
      explanation: `Declared Web Forms ${s.surfaceKind} surface ${s.filePath} (${s.evidence.ruleId}, ${s.evidence.evidenceTier}). Controls: ${s.controls.map((c) => `${c.declaredId}:${c.controlType}`).join(', ') || 'none'}. Static declaration only.`,
      surfaceId: s.surfaceId,
      filePath: s.filePath,
      evidenceFactIds: [s.evidence.factId],
    });
    stage0Row += 1;
  }

  const clientBehaviorNodeById = new Map();
  const clientBehaviorByFactId = new Map();
  const controlNodeBySourceId = new Map();

  if (hasClientBehaviors) {
    const groupedClient = new Map();
    for (const cb of clientBehaviorsSorted) {
      const endpoint = cb.safeMetadata.endpointDeclarationFile || 'none';
      const httpMethod = cb.safeMetadata.httpMethod || 'none';
      const evt = cb.safeMetadata.clientEventName || 'none';
      const key = `${cb.surfaceId}|${cb.behaviorKind}|${cb.evidence.filePath}:${cb.evidence.startLine}|${httpMethod}|${endpoint}|${evt}`;
      if (!groupedClient.has(key)) {
        groupedClient.set(key, { key, primary: cb, items: [] });
      }
      groupedClient.get(key).items.push(cb);
    }
    const clientGroups = [...groupedClient.values()];
    const remainingStage0 = Math.max(0, stage0TotalBudget - stage0Row);
    const selectedClient = clientGroups.slice(0, remainingStage0);
    for (const dropped of clientGroups.slice(remainingStage0)) {
      for (const item of dropped.items) {
        omittedClientItems.push({
          clientBehaviorId: item.clientBehaviorId,
          behaviorKind: item.behaviorKind,
          filePath: item.evidence.filePath,
          startLine: item.evidence.startLine,
          reason: 'stage-or-node-cap',
        });
      }
    }

    selectedClient.forEach((grp, idx) => {
      const cb = grp.primary;
      const id = `client_${idx + 1}`;
      for (const item of grp.items) {
        clientBehaviorNodeById.set(item.clientBehaviorId, id);
        if (!clientBehaviorByFactId.has(item.evidence.factId)) {
          clientBehaviorByFactId.set(item.evidence.factId, []);
        }
        clientBehaviorByFactId.get(item.evidence.factId).push({
          nodeId: id,
          behaviorKind: item.behaviorKind,
          surfaceId: item.surfaceId,
          clientBehaviorId: item.clientBehaviorId,
        });
      }
      const endpoint = cb.safeMetadata.endpointDeclarationFile;
      const httpMethod = cb.safeMetadata.httpMethod;
      const evt = cb.safeMetadata.clientEventName;
      let label;
      let sublabel;
      if (cb.behaviorKind === 'client-http-request') {
        const methodText = httpMethod && httpMethod !== 'not-applicable' ? httpMethod : 'HTTP';
        const epShort = endpoint && endpoint !== 'not-applicable' ? shortFileName(endpoint) : 'endpoint';
        const epLabel =
          epShort.endsWith('.ashx') && `${methodText} ${epShort}`.length > 18
            ? epShort.slice(0, -5)
            : epShort;
        label = clampText(`[T3] ${methodText} ${epLabel}`, 23);
        sublabel = clampText(
          `client HTTP · ${shortFileName(cb.evidence.filePath)}:L${cb.evidence.startLine ?? '?'}`,
          34,
        );
      } else {
        const evtText = evt && evt !== 'not-applicable' ? evt : cb.behaviorKind;
        label = clampText(`[T3] ${evtText}`, 23);
        sublabel = clampText(
          `client DOM · ${shortFileName(cb.evidence.filePath)}:L${cb.evidence.startLine ?? '?'}`,
          34,
        );
      }
      nodes.push({
        id,
        stage: 0,
        row: stage0Row,
        type: 'frontend',
        side: 'client-behavior',
        label,
        sublabel,
        explanation: `Client-side ${cb.behaviorKind} (${cb.evidence.evidenceTier}, ${cb.evidence.ruleId}) at ${cb.evidence.filePath}:${cb.evidence.startLine ?? '?'}. Target resolution: ${cb.targetResolution}. Static syntax candidate only; runtime dispatch unproven.`,
        behaviorKind: cb.behaviorKind,
        clientBehaviorIds: grp.items.map((x) => x.clientBehaviorId).sort(ordinalCompare),
        evidenceFactIds: grp.items.map((x) => x.evidence.factId).sort(ordinalCompare),
      });
      stage0Row += 1;
    });
  } else {
    // Zero client behaviors observed (e.g. vb-webforms-sample): show server controls / lifecycle hooks
    const eventSourceGroups = new Map();
    for (const ch of chainsSorted) {
      if (!eventSourceGroups.has(ch.eventSourceId)) {
        const ctrl = controlById.get(ch.eventSourceId);
        const surf = surfaceById.get(ch.eventSourceId);
        eventSourceGroups.set(ch.eventSourceId, {
          sourceId: ch.eventSourceId,
          surfaceId: ch.surfaceId,
          kind: ctrl ? 'control' : surf ? 'page-lifecycle' : 'source',
          label: ctrl ? `[T2] ${ctrl.declaredId}` : '[T2] Page Lifecycle',
          sublabel: ctrl
            ? `server ${ctrl.controlType} · postback`
            : `server lifecycle · ${shortFileName(surf?.filePath || 'Page')}`,
          factId: ctrl?.supportingFactId || surf?.evidence?.factId || null,
          chains: [],
        });
      }
      eventSourceGroups.get(ch.eventSourceId).chains.push(ch);
    }
    const remainingStage0 = Math.max(0, stage0TotalBudget - stage0Row);
    const sourcesList = [...eventSourceGroups.values()].slice(0, remainingStage0);
    sourcesList.forEach((src, idx) => {
      const id = `ctrl_${idx + 1}`;
      controlNodeBySourceId.set(src.sourceId, id);
      nodes.push({
        id,
        stage: 0,
        row: stage0Row,
        type: 'backend',
        side: 'server-control',
        label: clampText(src.label, 23),
        sublabel: clampText(src.sublabel, 34),
        explanation: `Declared Web Forms server ${src.kind} (${src.sourceId}). Zero client-side JS behaviors were retained in this packet.`,
        eventSourceId: src.sourceId,
        evidenceFactIds: src.factId ? [src.factId] : [],
      });
      stage0Row += 1;
    });
  }

  /**
   * Resolves the Stage 0 source node for an event chain strictly from proven binding
   * evidence (exact control ID, exact clientBehaviorId, exact shared evidence factId,
   * or surfaceId ONLY when eventSourceId === surfaceId). Never guesses across sibling
   * HTTP endpoints or attaches lifecycle chains to unrelated POST requests.
   */
  function resolveChainSourceNodeId(ch) {
    // 1. Exact server control or lifecycle trigger node
    const byCtrl = controlNodeBySourceId.get(ch.eventSourceId);
    if (byCtrl) return byCtrl;

    // 2. Direct clientBehaviorId match
    const byClientId = clientBehaviorNodeById.get(ch.eventSourceId);
    if (byClientId) return byClientId;

    // 3. Exact shared evidence factId match between chain.evidence and selected client behaviors
    if (hasClientBehaviors) {
      const matchedHttpNodeIds = new Set();
      const matchedAnyClientNodeIds = new Set();
      for (const ev of ch.evidence) {
        const directMatches = clientBehaviorByFactId.get(ev.factId) || [];
        for (const m of directMatches) {
          if (m.surfaceId !== ch.surfaceId) continue;
          matchedAnyClientNodeIds.add(m.nodeId);
          if (m.behaviorKind === 'client-http-request') {
            matchedHttpNodeIds.add(m.nodeId);
          }
        }
      }
      if (matchedHttpNodeIds.size === 1) {
        return [...matchedHttpNodeIds][0];
      }
      if (matchedHttpNodeIds.size > 1) {
        return null; // Ambiguous across multiple selected HTTP nodes: never guess
      }
      if (matchedAnyClientNodeIds.size === 1) {
        return [...matchedAnyClientNodeIds][0];
      }
      if (matchedAnyClientNodeIds.size > 1) {
        return null;
      }
    }

    // 4. Lifecycle / surface-level chain where eventSourceId is literally the surface itself
    if (ch.eventSourceId === ch.surfaceId) {
      return surfaceNodeIdById.get(ch.surfaceId) || null;
    }

    // 5. Server control whose control node was omitted from Stage 0: attach to owning surface ONLY if known control
    if (controlById.has(ch.eventSourceId)) {
      return surfaceNodeIdById.get(ch.surfaceId) || null;
    }

    // Otherwise (e.g., an unmatched client-http / angular-service source whose request was omitted or unlinked):
    // leave the edge absent instead of misattributing to an unrelated request or surface.
    return null;
  }

  // =========================================================================
  // Stage 1: Server Execution (Declared Composition, Resolved Handlers, or Handler Unavailable)
  // =========================================================================
  const stage1Budget = Math.min(
    MAX_STAGE_ROWS,
    Math.max(0, remainingNodeBudget() - minReserveStage2),
  );

  // Collect declared custom server control composition targets (non-surface, non-placeholder)
  const compTargets = [];
  const seenComp = new Set();
  for (const s of selectedSurfaces) {
    for (const t of s.compositionTargetIds) {
      if (t.startsWith('webforms-surface:') || t.startsWith('webforms-placeholder:')) continue;
      if (seenComp.has(t)) continue;
      seenComp.add(t);
      compTargets.push({ surfaceId: s.surfaceId, targetId: t });
    }
  }

  const reserveForUnavailable = unavailableChains.length > 0 && stage1Budget > 0 ? 1 : 0;
  const useCompositionInStage1 =
    compTargets.length > 0 && serverBehaviorsSorted.length === 0 && boundariesSorted.length === 0;
  const maxCompTargets = useCompositionInStage1
    ? Math.max(0, Math.min(2, stage1Budget - reserveForUnavailable - Math.min(1, resolvedChains.length)))
    : 0;
  const selectedCompTargets = compTargets.slice(0, maxCompTargets);
  for (const dropped of compTargets.slice(selectedCompTargets.length)) {
    if (useCompositionInStage1) {
      omittedServerItems.push({
        compositionTargetId: dropped.targetId,
        surfaceId: dropped.surfaceId,
        reason: 'stage-or-node-cap',
      });
    }
  }

  const remainingForHandlers = Math.max(
    0,
    Math.min(4, stage1Budget - selectedCompTargets.length - reserveForUnavailable),
  );
  const selectedResolvedChains = resolvedChains.slice(0, remainingForHandlers);
  for (const dropped of resolvedChains.slice(selectedResolvedChains.length)) {
    omittedChains.push({
      chainId: dropped.chainId,
      handlerId: dropped.handlerId,
      classification: dropped.classification,
      stopState: dropped.stopState,
      reason: 'stage-or-node-cap',
    });
  }

  // Order Stage 1 items to align with Stage 0 rows and avoid flow crossings
  const stage1Items = [];
  for (const comp of selectedCompTargets) {
    const srcId = surfaceNodeIdById.get(comp.surfaceId) || null;
    const srcNode = nodes.find((n) => n.id === srcId);
    stage1Items.push({
      kind: 'composition',
      sourceRow: srcNode ? srcNode.row : 0,
      comp,
      srcId,
    });
  }
  for (const ch of selectedResolvedChains) {
    const srcId = resolveChainSourceNodeId(ch);
    const srcNode = nodes.find((n) => n.id === srcId);
    stage1Items.push({
      kind: 'handler',
      sourceRow: srcNode ? srcNode.row : 1,
      ch,
      srcId,
    });
  }
  stage1Items.sort((a, b) => a.sourceRow - b.sourceRow);

  const handlerNodeByChainId = new Map();
  // Surface-scoped multimap: `${surfaceId}|${simpleMethodName}` -> [{ nodeId, filePath, chainId }]
  const handlerNodesBySurfaceAndName = new Map();
  let stage1Row = 0;
  let compSeq = 0;
  let handlerSeq = 0;

  for (const item of stage1Items) {
    if (stage1Row >= MAX_STAGE_ROWS || remainingNodeBudget() <= minReserveStage2) break;
    if (item.kind === 'composition') {
      compSeq += 1;
      const id = `comp_${compSeq}`;
      nodes.push({
        id,
        stage: 1,
        row: stage1Row,
        type: 'backend',
        side: 'server-composition',
        label: clampText(`[T2] ${shortTargetName(item.comp.targetId)}`, 23),
        sublabel: clampText('declared server control', 34),
        explanation: `Declared Web Forms server control composition target ${item.comp.targetId} referenced from ${surfaceById.get(item.comp.surfaceId)?.filePath || item.comp.surfaceId}. Static markup declaration only.`,
        compositionTargetId: item.comp.targetId,
        evidenceFactIds: [],
      });
      stage1Row += 1;
      if (item.srcId) {
        tryAddFlow({
          from: item.srcId,
          to: id,
          tier: 'Tier2Structural',
          variant: 'default',
          label: '[T2] declares',
          classification: 'server control',
          relationship: 'surface-declares-composition',
          provenance: {
            surfaceId: item.comp.surfaceId,
            compositionTargetId: item.comp.targetId,
            ruleId: 'legacy.webforms.composition.v1',
          },
        });
      }
    } else {
      const ch = item.ch;
      handlerSeq += 1;
      const id = `handler_${handlerSeq}`;
      const displayName = formatHandlerDisplayName(ch.handlerId);
      const simpleName = displayName.includes('.') ? displayName.slice(displayName.lastIndexOf('.') + 1) : displayName;
      const handlerEv =
        ch.evidence.find((e) => e.ruleId.includes('handler-resolution')) || ch.evidence[0];
      const hasTier1 = ch.evidenceTiers.includes('Tier1Semantic');
      const tier = hasTier1 ? 'Tier1Semantic' : 'Tier3SyntaxOrTextual';
      nodes.push({
        id,
        stage: 1,
        row: stage1Row,
        type: 'backend',
        side: 'server-handler',
        label: clampText(`${tierTag(tier)} ${simpleName}`, 23),
        sublabel: clampText(
          `${shortFileName(handlerEv?.filePath)}:L${handlerEv?.startLine ?? '?'} · ${formatCallCountCompact(ch)}`,
          34,
        ),
        explanation: `Server-side handler ${displayName} (${ch.classification}, stopState: ${ch.stopState || 'none'}, ${formatCallCountProse(ch)}). Rules: ${ch.ruleIds.join(', ')}. Static resolution only; does not prove runtime execution.`,
        chainId: ch.chainId,
        surfaceId: ch.surfaceId,
        handlerId: ch.handlerId,
        handlerDisplayName: displayName,
        classification: ch.classification,
        stopState: ch.stopState,
        callEvidenceTruncated: ch.callEvidenceTruncated,
        callEvidenceTotalCount: ch.callEvidenceTotalCount,
        evidenceFactIds: ch.evidence.map((e) => e.factId).sort(ordinalCompare),
      });
      handlerNodeByChainId.set(ch.chainId, id);
      const surfaceKey = `${ch.surfaceId}|${simpleName}`;
      if (!handlerNodesBySurfaceAndName.has(surfaceKey)) {
        handlerNodesBySurfaceAndName.set(surfaceKey, []);
      }
      handlerNodesBySurfaceAndName.get(surfaceKey).push({
        nodeId: id,
        filePath: handlerEv?.filePath || null,
        chainId: ch.chainId,
      });
      stage1Row += 1;

      if (item.srcId) {
        tryAddFlow({
          from: item.srcId,
          to: id,
          tier,
          variant: hasTier1 ? 'emphasis' : 'dashed',
          label: `${tierTag(tier)} handler`,
          classification: hasTier1 ? 'static resolve' : 'syntax bind',
          relationship: 'event-chain-handler-resolution',
          provenance: {
            chainId: ch.chainId,
            ruleIds: ch.ruleIds,
            evidenceTiers: ch.evidenceTiers,
            factIds: ch.evidence.map((e) => e.factId).sort(ordinalCompare),
          },
        });
      }
    }
  }

  let handlerUnavailableNodeId = null;
  if (unavailableChains.length > 0) {
    if (stage1Row < MAX_STAGE_ROWS && remainingNodeBudget() > minReserveStage2) {
      handlerUnavailableNodeId = 'handler_unavailable';
      nodes.push({
        id: handlerUnavailableNodeId,
        stage: 1,
        row: stage1Row,
        type: 'security',
        side: 'unresolved',
        label: '[T4] Handler Unavail',
        sublabel: clampText(
          `${unavailableChains.length} unresolved chain${unavailableChains.length === 1 ? '' : 's'}`,
          34,
        ),
        explanation: `TraceMap retained ${unavailableChains.length} handler-unavailable event chain(s). No server handler identity was proven; zero handlers invented.`,
        chainIds: unavailableChains.map((c) => c.chainId).sort(ordinalCompare),
        evidenceFactIds: unavailableChains.flatMap((c) => c.evidence.map((e) => e.factId)).sort(ordinalCompare),
      });
      stage1Row += 1;

      // Resolve EACH unresolved chain's own Stage 0 source individually (never packet-wide firstClientHttp)
      const unavailBySource = new Map();
      for (const ch of unavailableChains) {
        const fromId = resolveChainSourceNodeId(ch);
        if (!fromId) continue;
        if (!unavailBySource.has(fromId)) {
          unavailBySource.set(fromId, []);
        }
        unavailBySource.get(fromId).push(ch.chainId);
      }
      for (const fromId of [...unavailBySource.keys()].sort(ordinalCompare)) {
        const cids = unavailBySource.get(fromId).sort(ordinalCompare);
        tryAddFlow({
          from: fromId,
          to: handlerUnavailableNodeId,
          tier: 'Tier4Unknown',
          variant: 'security',
          label: '[T4] unresolved',
          classification: 'handler-unavailable',
          relationship: 'handler-unavailable-chain',
          provenance: {
            chainIds: cids,
          },
        });
      }
    } else {
      for (const ch of unavailableChains) {
        omittedChains.push({
          chainId: ch.chainId,
          handlerId: null,
          classification: ch.classification,
          stopState: ch.stopState,
          reason: 'stage-or-node-cap',
        });
      }
    }
  }

  // =========================================================================
  // Stage 2: Server State, Downstream Boundaries & Explicit Gaps [T4]
  // =========================================================================
  const stage2Budget = Math.min(MAX_STAGE_ROWS, remainingNodeBudget());
  let stage2Row = 0;
  let stage2HasServerOutcomes = false;

  // Reserve slots for explicit Tier4 gap nodes within Stage 2 budget so gaps are never crowded out
  const wantedGapSlots = (downstreamGapEntry ? 1 : 0) + (scopeGapEntries.length > 0 ? 1 : 0);
  const reservedGapSlots = Math.min(stage2Budget, wantedGapSlots);
  const maxServerOutcomeSlots = Math.max(0, stage2Budget - reservedGapSlots);

  /**
   * Resolves the Stage 1 handler node for a server control-state mutation strictly
   * within the mutation's owning surface (and disambiguated by source file when multiple
   * handlers share a simple name). Returns null if absent or ambiguous.
   */
  function resolveMutationHandlerNodeId(sb) {
    const handlerName = sb.safeMetadata.handlerName;
    if (!handlerName) return null;
    const candidates = handlerNodesBySurfaceAndName.get(`${sb.surfaceId}|${handlerName}`) || [];
    if (candidates.length === 1) {
      return candidates[0].nodeId;
    }
    if (candidates.length > 1 && sb.evidence.filePath) {
      const byFile = candidates.filter((c) => c.filePath === sb.evidence.filePath);
      if (byFile.length === 1) {
        return byFile[0].nodeId;
      }
    }
    return null;
  }

  // 1. Server control-state mutations (serverBehaviorInventory)
  for (const sb of serverBehaviorsSorted) {
    if (stage2Row >= maxServerOutcomeSlots) {
      omittedServerItems.push({
        serverBehaviorId: sb.serverBehaviorId,
        behaviorKind: sb.behaviorKind,
        filePath: sb.evidence.filePath,
        startLine: sb.evidence.startLine,
        reason: 'stage-or-node-cap',
      });
      continue;
    }
    const id = `server_beh_${stage2Row + 1}`;
    const ctrlName = sb.safeMetadata.controlId || 'control';
    const member = sb.safeMetadata.stateMember || sb.behaviorKind;
    const branch = sb.safeMetadata.branchContext || 'observed';
    const handlerName = sb.safeMetadata.handlerName || null;
    nodes.push({
      id,
      stage: 2,
      row: stage2Row,
      type: 'backend',
      side: 'server-behavior',
      label: clampText(`[T3] ${ctrlName}.${member}`, 23),
      sublabel: clampText(`${branch} · L${sb.evidence.startLine ?? '?'}`, 34),
      explanation: `Server-side ${sb.behaviorKind} (${sb.evidence.evidenceTier}, ${sb.evidence.ruleId}) in ${sb.evidence.filePath}:${sb.evidence.startLine ?? '?'}. Handler: ${handlerName || 'unspecified'}, branch: ${branch}. Syntax evidence only.`,
      serverBehaviorId: sb.serverBehaviorId,
      surfaceId: sb.surfaceId,
      evidenceFactIds: [sb.evidence.factId],
    });
    stage2HasServerOutcomes = true;
    stage2Row += 1;

    const handlerNodeId = resolveMutationHandlerNodeId(sb);
    if (handlerNodeId) {
      tryAddFlow({
        from: handlerNodeId,
        to: id,
        tier: sb.evidence.evidenceTier,
        variant: 'dashed',
        label: '[T3] mutates',
        classification: branch,
        relationship: 'server-control-state-mutation',
        provenance: {
          serverBehaviorId: sb.serverBehaviorId,
          ruleId: sb.evidence.ruleId,
          factId: sb.evidence.factId,
          filePath: sb.evidence.filePath,
          startLine: sb.evidence.startLine,
        },
      });
    }
  }

  // 2. Downstream boundaries (if any exist in packet)
  for (const db of boundariesSorted) {
    if (stage2Row >= maxServerOutcomeSlots) {
      omittedServerItems.push({
        boundaryId: db.boundaryId,
        boundaryCategory: db.boundaryCategory,
        boundaryKind: db.boundaryKind,
        reason: 'stage-or-node-cap',
      });
      continue;
    }
    const id = `boundary_${stage2Row + 1}`;
    const tier = db.evidenceTiers[0] || 'Tier3SyntaxOrTextual';
    nodes.push({
      id,
      stage: 2,
      row: stage2Row,
      type: db.boundaryCategory === 'database' ? 'database' : 'backend',
      side: 'server-boundary',
      label: clampText(`${tierTag(tier)} ${db.boundaryKind}`, 23),
      sublabel: clampText(`${db.boundaryCategory} · ${db.classification}`, 34),
      explanation: `Downstream boundary ${db.boundaryId} (${db.boundaryCategory}/${db.boundaryKind}, ${db.classification}). Static boundary evidence only.`,
      boundaryId: db.boundaryId,
      evidenceFactIds: [],
    });
    stage2HasServerOutcomes = true;
    stage2Row += 1;
    const fromId = db.chainId ? handlerNodeByChainId.get(db.chainId) : null;
    if (fromId) {
      tryAddFlow({
        from: fromId,
        to: id,
        tier,
        variant: tier === 'Tier1Semantic' ? 'emphasis' : 'dashed',
        label: `${tierTag(tier)} boundary`,
        classification: db.boundaryCategory,
        relationship: 'downstream-boundary',
        provenance: { boundaryId: db.boundaryId, chainId: db.chainId, ruleIds: db.ruleIds },
      });
    }
  }

  // 3. Explicit Tier4 Gaps (never invented; scope gaps stay disconnected!)
  if (downstreamGapEntry) {
    if (stage2Row < stage2Budget) {
      const id = 'gap_no_terminal';
      nodes.push({
        id,
        stage: 2,
        row: stage2Row,
        type: 'security',
        side: 'gap',
        label: '[T4] No Terminal Path',
        sublabel: clampText(
          `${downstreamGapEntry.count} chain${downstreamGapEntry.count === 1 ? '' : 's'} · unsupported leaf`,
          34,
        ),
        explanation: `TraceMap emitted DownstreamWithoutSupportedTerminal (${downstreamGapEntry.count}x, Tier4Unknown). Downstream calls were observed, but bounded static traversal reached no supported DB/service terminal.`,
        gapClassification: downstreamGapEntry.classification,
        gapIds: downstreamGapEntry.gapIds,
      });
      stage2Row += 1;

      for (const ch of selectedResolvedChains) {
        if (ch.stopState === 'observed-downstream-without-supported-terminal') {
          const fromId = handlerNodeByChainId.get(ch.chainId);
          if (fromId) {
            tryAddFlow({
              from: fromId,
              to: id,
              tier: 'Tier4Unknown',
              variant: 'security',
              label: '[T4] gap',
              classification: 'no supported terminal',
              relationship: 'downstream-without-supported-terminal',
              provenance: {
                chainId: ch.chainId,
                stopState: ch.stopState,
                gapIds: downstreamGapEntry.gapIds,
              },
            });
          }
        }
      }
    } else {
      omittedGaps.push({
        classification: downstreamGapEntry.classification,
        count: downstreamGapEntry.count,
        gapIds: downstreamGapEntry.gapIds,
        reason: 'stage-or-node-cap',
      });
    }
  }

  if (scopeGapEntries.length > 0) {
    if (stage2Row < stage2Budget) {
      const scopeGapTotal = scopeGapEntries.reduce((sum, g) => sum + g.count, 0);
      const topClass = scopeGapEntries[0].classification;
      const id = 'gap_scope_coverage';
      nodes.push({
        id,
        stage: 2,
        row: stage2Row,
        type: 'security',
        side: 'gap',
        label: '[T4] Scope Coverage Gap',
        sublabel: clampText(`${scopeGapTotal} gaps (${scopeGapEntries.length} kinds)`, 34),
        explanation: `Scope-level Tier4Unknown packet gaps (${scopeGapTotal} total across ${scopeGapEntries.length} classifications, top: ${topClass}). Kept disconnected from individual handlers because scope gaps are not proven per-site causes.`,
        gapClassifications: scopeGapEntries.map((g) => g.classification),
        gapIds: scopeGapEntries.flatMap((g) => g.gapIds).sort(ordinalCompare),
      });
      stage2Row += 1;
    } else {
      for (const g of scopeGapEntries) {
        omittedGaps.push({
          classification: g.classification,
          count: g.count,
          gapIds: g.gapIds,
          reason: 'stage-or-node-cap',
        });
      }
    }
  }

  // Re-index stage numbers strictly contiguously if Stage 1 happened to be empty
  const usedStageIndices = [...new Set(nodes.map((n) => n.stage))].sort((a, b) => a - b);
  const stageIndexRemap = new Map(usedStageIndices.map((oldIdx, newIdx) => [oldIdx, newIdx]));
  for (const n of nodes) {
    n.stage = stageIndexRemap.get(n.stage);
  }
  const rawStageLabels = {
    0: hasClientBehaviors ? 'Client & Surfaces' : 'Surface & Controls',
    1: 'Server Execution',
    2: stage2HasServerOutcomes ? 'State & Gaps [T4]' : 'Explicit Gaps [T4]',
  };
  const stageLabels = usedStageIndices.map((oldIdx) => rawStageLabels[oldIdx]);

  // Build complete Client vs. Server inventory rows (serialized in full in evidence-ledger.json)
  const clientServerRows = [];
  for (const cb of clientBehaviorsSorted) {
    const ep = cb.safeMetadata.endpointDeclarationFile;
    const detail =
      cb.behaviorKind === 'client-http-request' && ep && ep !== 'not-applicable'
        ? `${cb.safeMetadata.httpMethod || 'HTTP'} \`${ep}\` (${cb.targetResolution})`
        : `${cb.safeMetadata.clientEventName || cb.behaviorKind} (${cb.targetResolution})`;
    clientServerRows.push({
      side: 'Client',
      behavior: `\`${cb.behaviorKind}\` — ${detail}`,
      evidence: `\`${cb.evidence.filePath}:${cb.evidence.startLine ?? '?'}\` (${tierTag(cb.evidence.evidenceTier)}, \`${cb.evidence.ruleId}\`)`,
      tier: cb.evidence.evidenceTier,
      ruleIds: [cb.evidence.ruleId],
    });
  }
  for (const ch of chainsSorted) {
    const hasHandler = Boolean(ch.handlerId);
    const handlerName = hasHandler ? formatHandlerDisplayName(ch.handlerId) : 'handler-unavailable';
    const locEv = ch.evidence.find((e) => e.ruleId.includes('handler-resolution')) || ch.evidence[0];
    const loc = locEv?.filePath ? `\`${locEv.filePath}:${locEv.startLine ?? '?'}\`` : '`span-unavailable`';
    const tier = hasHandler
      ? ch.evidenceTiers.includes('Tier1Semantic')
        ? 'Tier1Semantic'
        : 'Tier3SyntaxOrTextual'
      : 'Tier4Unknown';
    clientServerRows.push({
      side: 'Server',
      behavior: hasHandler
        ? `Handler \`${handlerName}\` (${ch.stopState || ch.classification}, ${formatCallCountProse(ch)})`
        : `Unresolved event chain (\`${ch.classification}\`)`,
      evidence: `${loc} (${tierTag(tier)}, ${ch.ruleIds.map((r) => `\`${r}\``).join(', ')})`,
      tier,
      ruleIds: [...ch.ruleIds],
      callEvidenceTruncated: ch.callEvidenceTruncated,
      callEvidenceTotalCount: ch.callEvidenceTotalCount,
    });
  }
  for (const sb of serverBehaviorsSorted) {
    clientServerRows.push({
      side: 'Server',
      behavior: `Control mutation \`${sb.safeMetadata.controlId || 'control'}.${sb.safeMetadata.stateMember || 'state'}\` in \`${sb.safeMetadata.handlerName || 'handler'}\` (${sb.safeMetadata.branchContext || 'observed'})`,
      evidence: `\`${sb.evidence.filePath}:${sb.evidence.startLine ?? '?'}\` (${tierTag(sb.evidence.evidenceTier)}, \`${sb.evidence.ruleId}\`)`,
      tier: sb.evidence.evidenceTier,
      ruleIds: [sb.evidence.ruleId],
    });
  }
  for (const s of surfacesSorted) {
    for (const comp of s.compositionTargetIds) {
      if (comp.startsWith('webforms-surface:') || comp.startsWith('webforms-placeholder:')) continue;
      clientServerRows.push({
        side: 'Server',
        behavior: `Declared server control composition \`${comp}\` on \`${s.filePath}\``,
        evidence: `\`${s.filePath}:${s.startLine ?? 1}\` ([T2], \`legacy.webforms.composition.v1\`)`,
        tier: 'Tier2Structural',
        ruleIds: ['legacy.webforms.composition.v1'],
      });
    }
  }

  const primarySource = evidence.sources[0];
  const primaryPageSurface =
    selectedSurfaces.find((s) => s.surfaceKind === 'Page') || selectedSurfaces[0];
  const primarySurfaceFile = primaryPageSurface?.filePath || 'WebForms';
  const title =
    options.title ||
    `Web Forms Slice: ${shortFileName(primarySurfaceFile)} (local-only)`;

  return {
    mode: 'webforms-slice',
    visibility: evidence.visibility, // strictly "local-only"
    title,
    subtitle: `${evidence.coverage} · ${primarySource.analysisLevel} · Build: ${primarySource.buildStatus} · Commit ${primarySource.commitSha.slice(0, 8)} · ${evidence.summary.gapCount} Tier4 gaps`,
    stages: stageLabels.map((label) => ({ label })),
    nodes,
    flows,
    ledgerEdges,
    selectionParams: {
      mode: 'webforms-slice',
      visibility: evidence.visibility,
      maxNodes,
      maxFlows,
    },
    packetContext: {
      schemaVersion: evidence.schemaVersion,
      packetId: evidence.packetId,
      ruleId: evidence.ruleId,
      claimLevel: evidence.claimLevel,
      coverage: evidence.coverage,
      sources: evidence.sources,
      summary: {
        ...evidence.summary,
        anyCallEvidenceTruncated,
      },
      structuralSliceCandidates: evidence.structuralSliceCandidates,
    },
    clientServerRows,
    gapSummary,
    ownerQuestions: evidence.ownerQuestions,
    limitations: evidence.limitations,
    omissions: {
      omittedSurfaceCount: omittedSurfaces.length,
      omittedSurfaces,
      omittedClientItemCount: omittedClientItems.length,
      omittedClientItems,
      omittedChainCount: omittedChains.length,
      omittedChains,
      omittedServerItemCount: omittedServerItems.length,
      omittedServerItems,
      omittedGapCount: omittedGaps.length,
      omittedGaps,
      omittedFlowCount: omittedFlows.length,
      omittedFlows,
    },
  };
}
