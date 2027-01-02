import path from 'node:path';
import { assertSafePositiveInt, ordinalCompare, splitTopLevel } from './strict-json.mjs';

function clampText(text, maxLen) {
  const s = String(text || '');
  if (s.length <= maxLen) return s;
  return `${s.slice(0, maxLen - 1)}…`;
}

function shortFileName(relPath) {
  if (!relPath) return 'unknown';
  return path.posix.basename(relPath);
}

function shortTypeName(fullType) {
  if (!fullType) return 'unknown';
  const parts = splitTopLevel(fullType, '.');
  return parts[parts.length - 1] || fullType;
}

function shortMethodLabel(displayName, fallbackMethod) {
  if (displayName) {
    // Example: "string Contracts.ReadGood()" or "object Contracts.Execute(string procedure)"
    const parenIdx = displayName.indexOf('(');
    const head = parenIdx === -1 ? displayName : displayName.slice(0, parenIdx);
    const spaceParts = head.trim().split(/\s+/);
    const qualified = spaceParts[spaceParts.length - 1] || head;
    const dotParts = splitTopLevel(qualified, '.');
    const method = dotParts[dotParts.length - 1] || fallbackMethod || qualified;
    const owner = dotParts.length >= 2 ? dotParts[dotParts.length - 2] : '';
    return owner ? `${owner}.${method}` : method;
  }
  return fallbackMethod || 'unknown';
}

function simpleMethodNameOnly(displayName) {
  if (!displayName) return null;
  const parenIdx = displayName.indexOf('(');
  const head = parenIdx === -1 ? displayName : displayName.slice(0, parenIdx);
  const spaceParts = head.trim().split(/\s+/);
  const qualified = spaceParts[spaceParts.length - 1] || head;
  const dotParts = splitTopLevel(qualified, '.');
  return dotParts[dotParts.length - 1] || null;
}

const MAX_STAGE_ROWS = 5;

function tierTag(tier) {
  if (tier === 'Tier1Semantic') return '[T1]';
  if (tier === 'Tier2Structural') return '[T2]';
  if (tier === 'Tier3SyntaxOrTextual') return '[T3]';
  return '[T4]';
}

function summarizeGapsByRule(gaps) {
  const counts = Object.create(null);
  for (const g of gaps) {
    const key = g.ruleId || 'unknown';
    counts[key] = (counts[key] || 0) + 1;
  }
  return Object.fromEntries(
    Object.entries(counts).sort(([a], [b]) => ordinalCompare(a, b)),
  );
}

/**
 * Projects a native TraceMap scan (scan-manifest.json + facts.ndjson + optional
 * independent public-slice.json admission receipt) into a bounded Data Flow v1 model.
 *
 * Epistemic contract:
 * - Absence stays absent: never invent SQL target nodes or edges that TraceMap did not emit.
 * - Outside-inventory files (e.g. .SqlDataProvider) come strictly from comparing an
 *   independent slice receipt against native FileInventoried facts, never by fabricating
 *   per-file AnalysisGap facts.
 * - Incidental Tier3 candidates (e.g. ExecuteNonQuery) remain Tier3 and are never
 *   promoted into a selected reader join.
 */
export function projectNativeSqlScan(evidence, options = {}) {
  if (evidence.kind !== 'native-scan') {
    throw new Error(`projectNativeSqlScan expected native-scan evidence, got "${evidence.kind}".`);
  }
  const maxNodes = assertSafePositiveInt(options.maxNodes ?? 12, 'maxNodes');
  const maxFlows = assertSafePositiveInt(options.maxFlows ?? 18, 'maxFlows');

  const dbCandidates = evidence.facts
    .filter((f) => f.factType === 'DatabaseOperationCandidate')
    .sort((a, b) =>
      ordinalCompare(a.evidence.filePath, b.evidence.filePath) ||
      (a.evidence.startLine ?? 0) - (b.evidence.startLine ?? 0) ||
      ordinalCompare(a.factId, b.factId),
    );

  const allGaps = evidence.facts.filter((f) => f.factType === 'AnalysisGap');
  const memberDeclarations = evidence.facts.filter(
    (f) =>
      (f.factType === 'MethodDeclared' || f.factType === 'PropertyDeclared') &&
      f.evidence.filePath &&
      f.evidence.startLine != null &&
      f.evidence.endLine != null &&
      f.evidence.endLine >= f.evidence.startLine,
  );
  const memberDeclsByFile = new Map();
  for (const m of memberDeclarations) {
    const fp = m.evidence.filePath;
    if (!memberDeclsByFile.has(fp)) memberDeclsByFile.set(fp, []);
    memberDeclsByFile.get(fp).push(m);
  }
  function findUniqueEnclosingMemberSpan(filePath, line, expectedName) {
    if (!filePath || line == null) return null;
    const candidates = (memberDeclsByFile.get(filePath) || []).filter((m) => {
      if (line < m.evidence.startLine || line > m.evidence.endLine) return false;
      if (expectedName && m.properties.name && m.properties.name !== expectedName) return false;
      return true;
    });
    if (candidates.length === 0) return null;
    // Choose the innermost enclosing span only if it is uniquely narrowest (no tie/ambiguity).
    candidates.sort(
      (a, b) =>
        (a.evidence.endLine - a.evidence.startLine) - (b.evidence.endLine - b.evidence.startLine) ||
        a.evidence.startLine - b.evidence.startLine,
    );
    const best = candidates[0];
    const bestWidth = best.evidence.endLine - best.evidence.startLine;
    if (
      candidates.length > 1 &&
      candidates[1].evidence.endLine - candidates[1].evidence.startLine === bestWidth
    ) {
      return null;
    }
    return `${filePath}:${best.evidence.startLine}-${best.evidence.endLine}`;
  }
  const sqlTextUsed = evidence.facts.filter((f) => f.factType === 'SqlTextUsed');
  const sqlCommandDetected = evidence.facts.filter((f) => f.factType === 'SqlCommandDetected');
  const dapperCalls = evidence.facts.filter((f) => f.factType === 'DapperCallDetected');
  const coverageRecords = evidence.facts.filter((f) => f.factType === 'CSharpProjectCoverage');

  // Index explicit line-level AnalysisGap facts by (filePath, startLine) so we only attach
  // target-unavailable / dynamic-sql edges when TraceMap ACTUALLY emitted a paired gap fact.
  const targetUnavailableGaps = allGaps.filter(
    (g) => g.properties.classification === 'DatabaseOperationTargetUnavailable',
  );
  const dynamicSqlGaps = allGaps.filter(
    (g) => g.properties.gapKind === 'dynamic-sql-boundary',
  );
  const targetGapBySite = new Map();
  for (const g of targetUnavailableGaps) {
    const key = `${g.evidence.filePath || ''}:${g.evidence.startLine ?? 0}`;
    if (!targetGapBySite.has(key)) targetGapBySite.set(key, []);
    targetGapBySite.get(key).push(g);
  }
  const dynamicGapBySite = new Map();
  const dynamicGapBySpanAndMethod = new Map();
  for (const g of dynamicSqlGaps) {
    const siteKey = `${g.evidence.filePath || ''}:${g.evidence.startLine ?? 0}`;
    if (!dynamicGapBySite.has(siteKey)) dynamicGapBySite.set(siteKey, []);
    dynamicGapBySite.get(siteKey).push(g);
    if (g.properties.targetSymbol && g.evidence.filePath && g.evidence.startLine != null) {
      const spanKey = findUniqueEnclosingMemberSpan(
        g.evidence.filePath,
        g.evidence.startLine,
        g.properties.targetSymbol,
      );
      if (spanKey) {
        const key = `${spanKey}|${g.properties.targetSymbol}`;
        if (!dynamicGapBySpanAndMethod.has(key)) dynamicGapBySpanAndMethod.set(key, []);
        dynamicGapBySpanAndMethod.get(key).push(g);
      }
    }
  }

  const hasSemanticOps = dbCandidates.some((c) => c.evidenceTier === 'Tier1Semantic');
  const nodes = [];
  const flows = [];
  const ledgerEdges = [];
  const omittedSources = [];
  const omittedOperations = [];
  const omittedFlows = [];

  // Stage 2 boundary nodes (unconnected when no paired TraceMap gap fact exists!)
  const stage2Nodes = [];
  let hasTargetUnavailableNode = false;
  let hasDynamicBoundaryNode = false;

  const hasDynamicCandidates = dbCandidates.some(
    (c) => c.properties.commandTextAvailability === 'dynamic',
  );
  if (hasSemanticOps) {
    if (targetUnavailableGaps.length > 0) {
      hasTargetUnavailableNode = true;
      stage2Nodes.push({
        id: 'gap_target_unavailable',
        stage: 2,
        type: 'security',
        label: clampText('[T4] DB Target Unavail', 24),
        sublabel: clampText(`${targetUnavailableGaps.length} gaps · no SQL catalog`, 36),
        explanation:
          'TraceMap emitted DatabaseOperationTargetUnavailable (Tier4Unknown) for each static ADO.NET operation because no SQL schema/catalog was admitted; commandText hashes do not identify deployed objects.',
        evidenceFactIds: targetUnavailableGaps.map((g) => g.factId).sort(ordinalCompare),
      });
    }
    if (dynamicSqlGaps.length > 0 || hasDynamicCandidates) {
      hasDynamicBoundaryNode = true;
      const dynGapLabel =
        dynamicSqlGaps.length > 0
          ? `${dynamicSqlGaps.length} non-literal SQL gap${dynamicSqlGaps.length === 1 ? '' : 's'}`
          : 'dynamic commandText op';
      stage2Nodes.push({
        id: 'gap_dynamic_sql',
        stage: 2,
        type: 'security',
        label: clampText('[T4] Dynamic SQL Gap', 24),
        sublabel: clampText(dynGapLabel, 36),
        explanation:
          'Dynamic SQL boundary (Tier4Unknown): backed by span-matched dynamic-sql-boundary gaps when uniquely joinable, or directly by DatabaseOperationCandidate commandTextAvailability="dynamic" for constructors/ambiguous spans.',
        evidenceFactIds: dynamicSqlGaps.map((g) => g.factId).sort(ordinalCompare),
      });
    }
  } else {
    // Syntax-only / unresolved native scan (e.g., DNN 908 slice): absence stays visually and structurally absent!
    stage2Nodes.push({
      id: 'absent_sql_join',
      stage: 2,
      type: 'security',
      label: clampText('No Admitted SQL Join', 24),
      sublabel: clampText('0 DB targets · reader unavail', 36),
      explanation:
        'Native static scan emitted zero facts connecting any C# method to a SQL procedure or table. Absent connections remain absent (zero incoming arrows).',
      evidenceFactIds: [],
    });
  }

  if (evidence.outsideNativeInventory.length > 0) {
    const sqlOutside = evidence.outsideNativeInventory.filter((f) =>
      /\.(sqldataprovider|sql)$/i.test(f.filePath),
    );
    const headlineFile = sqlOutside[0]
      ? shortFileName(sqlOutside[0].filePath)
      : shortFileName(evidence.outsideNativeInventory[0].filePath);
    stage2Nodes.push({
      id: 'outside_native_inventory',
      stage: 2,
      type: 'security',
      label: clampText('Outside Inventory', 24),
      sublabel: clampText(`${evidence.outsideNativeInventory.length} unassessed (${headlineFile})`, 36),
      explanation:
        'Identified by comparing independent public-slice.json against native FileInventoried/RepoScanned facts. Absence from inventory is not a fabricated per-file AnalysisGap fact.',
      evidenceFactIds: evidence.repoScanned ? [evidence.repoScanned.factId] : [],
      outsideFiles: evidence.outsideNativeInventory,
    });
  }

  // Group Stage 1 ADO.NET operation signatures deterministically
  const opGroupMap = new Map();
  for (const cand of dbCandidates) {
    const methodName = cand.properties.methodName || 'unknown';
    const opKind = cand.properties.operationKind || 'candidate';
    const cmdType = cand.properties.commandTypeEvidence || 'unspecified';
    const cmdAvail = cand.properties.commandTextAvailability || 'unavailable';
    const tier = cand.evidenceTier;
    const key = `${tier}|${methodName}|${opKind}|${cmdType}|${cmdAvail}`;
    if (!opGroupMap.has(key)) {
      opGroupMap.set(key, {
        key,
        tier,
        methodName,
        opKind,
        cmdType,
        cmdAvail,
        candidates: [],
      });
    }
    opGroupMap.get(key).candidates.push(cand);
  }

  const allOpGroups = [...opGroupMap.values()].sort(
    (a, b) => b.candidates.length - a.candidates.length || ordinalCompare(a.key, b.key),
  );

  // Precompute ambiguity guards by exact enclosing MethodDeclared span so a gap
  // never attaches across overloads (e.g. Run(int) vs Run(string)), across sibling
  // types with the same method name, or across multiple dynamic groups in one body.
  const dynamicOpGroupsBySpanKey = new Map();
  for (const group of allOpGroups) {
    if (group.cmdAvail !== 'dynamic') continue;
    for (const c of group.candidates) {
      const callerMethod = simpleMethodNameOnly(c.properties.sourceSymbolDisplayName);
      if (!callerMethod) continue;
      const spanKey = findUniqueEnclosingMemberSpan(
        c.evidence.filePath,
        c.evidence.startLine,
        callerMethod,
      );
      if (!spanKey) continue;
      const key = `${spanKey}|${callerMethod}`;
      if (!dynamicOpGroupsBySpanKey.has(key)) {
        dynamicOpGroupsBySpanKey.set(key, new Set());
      }
      dynamicOpGroupsBySpanKey.get(key).add(group.key);
    }
  }

  // Budget remaining nodes across Stage 1 (operations) and Stage 0 (sources/callers).
  // Archify dataflow v1 enforces row indices 0..4 (max 5 nodes per stage).
  const reservedStage2 = stage2Nodes.length;
  const remainingForStages01 = Math.max(2, maxNodes - reservedStage2);
  const maxOpNodes = Math.min(
    MAX_STAGE_ROWS,
    allOpGroups.length,
    Math.max(1, Math.min(4, Math.floor(remainingForStages01 / 2))),
  );
  const selectedOpGroups = allOpGroups.slice(0, maxOpNodes);
  for (const dropped of allOpGroups.slice(maxOpNodes)) {
    omittedOperations.push({
      key: dropped.key,
      tier: dropped.tier,
      siteCount: dropped.candidates.length,
      factIds: dropped.candidates.map((c) => c.factId).sort(ordinalCompare),
    });
  }

  const selectedOpKeySet = new Set(selectedOpGroups.map((g) => g.key));
  const opNodeIdByKey = new Map();
  selectedOpGroups.forEach((group, idx) => {
    const id = `op_${idx + 1}`;
    opNodeIdByKey.set(group.key, id);
    const cmdDetail =
      group.cmdType !== 'unspecified'
        ? `${group.cmdType === 'StoredProcedure' ? 'StoredProc' : group.cmdType} · ${group.cmdAvail === 'hash-only-constant' ? 'hash' : group.cmdAvail}`
        : `${group.opKind} · no cmdText`;
    nodes.push({
      id,
      stage: 1,
      row: idx,
      type: 'backend',
      label: clampText(`${tierTag(group.tier)} ${group.methodName}`, 24),
      sublabel: clampText(`${cmdDetail} · ${group.candidates.length} site${group.candidates.length === 1 ? '' : 's'}`, 36),
      explanation: `TraceMap ${group.tier} DatabaseOperationCandidate group (${group.methodName}, ${cmdDetail}). Static API evidence only; no SQL execution or target binding.`,
      tier: group.tier,
      siteCount: group.candidates.length,
      evidenceFactIds: group.candidates.map((c) => c.factId).sort(ordinalCompare),
    });
  });

  // Group Stage 0 sources by (caller symbol if semantic, else source file)
  const sourceGroupMap = new Map();
  for (const cand of dbCandidates) {
    const opKey = `${cand.evidenceTier}|${cand.properties.methodName || 'unknown'}|${cand.properties.operationKind || 'candidate'}|${cand.properties.commandTypeEvidence || 'unspecified'}|${cand.properties.commandTextAvailability || 'unavailable'}`;
    if (!selectedOpKeySet.has(opKey)) continue;
    const isSemanticCaller = Boolean(cand.properties.sourceSymbolDisplayName);
    const sourceKey = isSemanticCaller
      ? `${cand.evidence.filePath || ''}|${cand.properties.sourceSymbolDisplayName}`
      : `${cand.evidence.filePath || 'unknown'}`;
    if (!sourceGroupMap.has(sourceKey)) {
      sourceGroupMap.set(sourceKey, {
        key: sourceKey,
        filePath: cand.evidence.filePath || 'unknown',
        displayName: cand.properties.sourceSymbolDisplayName || null,
        candidatesByOp: new Map(),
        allCandidates: [],
      });
    }
    const entry = sourceGroupMap.get(sourceKey);
    entry.allCandidates.push(cand);
    if (!entry.candidatesByOp.has(opKey)) entry.candidatesByOp.set(opKey, []);
    entry.candidatesByOp.get(opKey).push(cand);
  }

  // Deterministic representative ordering: select at least one caller per selected
  // operation group first (aligned to its op row to prevent crossings), then fill
  // remaining Stage 0 slots up to MAX_STAGE_ROWS.
  const opRowByKey = new Map(selectedOpGroups.map((g, idx) => [g.key, idx]));
  const allSourceGroups = [...sourceGroupMap.values()].sort((a, b) => {
    const aMinLine = Math.min(...a.allCandidates.map((c) => c.evidence.startLine ?? 0));
    const bMinLine = Math.min(...b.allCandidates.map((c) => c.evidence.startLine ?? 0));
    return (
      ordinalCompare(a.filePath, b.filePath) ||
      aMinLine - bMinLine ||
      ordinalCompare(a.key, b.key)
    );
  });

  const maxSourceNodes = Math.min(
    MAX_STAGE_ROWS,
    selectedOpGroups.length > 1 ? selectedOpGroups.length : MAX_STAGE_ROWS,
    Math.max(1, maxNodes - reservedStage2 - selectedOpGroups.length),
  );
  const selectedSources = [];
  const selectedSourceKeys = new Set();
  for (const opGroup of selectedOpGroups) {
    if (selectedSources.length >= maxSourceNodes) break;
    const match = allSourceGroups.find(
      (s) => !selectedSourceKeys.has(s.key) && s.candidatesByOp.has(opGroup.key),
    );
    if (match) {
      selectedSources.push(match);
      selectedSourceKeys.add(match.key);
    }
  }
  for (const src of allSourceGroups) {
    if (selectedSources.length >= maxSourceNodes) break;
    if (!selectedSourceKeys.has(src.key)) {
      selectedSources.push(src);
      selectedSourceKeys.add(src.key);
    }
  }
  // Align selected Stage 0 callers to their primary target operation's row index
  // to avoid unnecessary edge crossings in automatic showcase layout.
  selectedSources.sort((a, b) => {
    const aRow = Math.min(...[...a.candidatesByOp.keys()].map((k) => opRowByKey.get(k) ?? 99));
    const bRow = Math.min(...[...b.candidatesByOp.keys()].map((k) => opRowByKey.get(k) ?? 99));
    return aRow - bRow || ordinalCompare(a.key, b.key);
  });

  for (const dropped of allSourceGroups) {
    if (selectedSourceKeys.has(dropped.key)) continue;
    omittedSources.push({
      filePath: dropped.filePath,
      displayName: dropped.displayName,
      siteCount: dropped.allCandidates.length,
      factIds: dropped.allCandidates.map((c) => c.factId).sort(ordinalCompare),
    });
  }

  let edgeSeq = 0;
  selectedSources.forEach((src, idx) => {
    const id = `src_${idx + 1}`;
    const label = src.displayName
      ? shortMethodLabel(src.displayName, shortFileName(src.filePath))
      : shortFileName(src.filePath);
    const lines = [...new Set(src.allCandidates.map((c) => c.evidence.startLine).filter(Boolean))].sort(
      (a, b) => a - b,
    );
    const lineSummary = lines.length > 0 ? `L${lines.join(', L')}` : 'line unavailable';
    const sublabel = src.displayName
      ? `${shortFileName(src.filePath)} · ${lineSummary}`
      : `${src.allCandidates.length} site${src.allCandidates.length === 1 ? '' : 's'} · ${lineSummary}`;
    nodes.push({
      id,
      stage: 0,
      row: idx,
      type: 'backend',
      label: clampText(label, 22),
      sublabel: clampText(sublabel, 34),
      explanation: src.displayName
        ? `Compiled C# caller ${src.displayName} in ${src.filePath} (${lineSummary}).`
        : `Syntax-scanned file ${src.filePath} (${lineSummary}); no compiler semantic workspace loaded.`,
      filePath: src.filePath,
      displayName: src.displayName,
      evidenceFactIds: src.allCandidates.map((c) => c.factId).sort(ordinalCompare),
    });

    for (const [opKey, cands] of [...src.candidatesByOp.entries()].sort(([a], [b]) => ordinalCompare(a, b))) {
      const opNodeId = opNodeIdByKey.get(opKey);
      const tier = cands[0].evidenceTier;
      const relationship = tier === 'Tier1Semantic' ? 'compiled-ado-operation' : 'incidental-syntax-candidate';
      if (flows.length >= maxFlows) {
        omittedFlows.push({
          from: id,
          to: opNodeId,
          tier,
          relationship,
          reason: 'max-flows-cap',
          factIds: cands.map((c) => c.factId).sort(ordinalCompare),
        });
        continue;
      }
      edgeSeq += 1;
      const edgeKey = `E${edgeSeq}`;
      const hashes = [...new Set(cands.map((c) => c.properties.commandTextHash).filter(Boolean))].sort(
        ordinalCompare,
      );
      const classification =
        cands[0].properties.commandTextAvailability === 'dynamic'
          ? 'dynamic'
          : hashes.length > 0
            ? `hash ${hashes[0].slice(0, 8)}`
            : 'no cmdText';
      const variant = tier === 'Tier1Semantic' ? 'emphasis' : 'dashed';
      flows.push({
        id: `flow_${edgeKey.toLowerCase()}`,
        from: id,
        to: opNodeId,
        label: `${tierTag(tier)} ${edgeKey}`,
        classification,
        variant,
      });
      ledgerEdges.push({
        edgeKey,
        flowId: `flow_${edgeKey.toLowerCase()}`,
        from: id,
        to: opNodeId,
        tier,
        relationship,
        commandTextAvailability: cands[0].properties.commandTextAvailability || 'unavailable',
        commandTextHashes: hashes,
        sites: cands.map((c) => ({
          factId: c.factId,
          ruleId: c.ruleId,
          evidenceTier: c.evidenceTier,
          filePath: c.evidence.filePath,
          startLine: c.evidence.startLine,
          endLine: c.evidence.endLine,
          methodName: c.properties.methodName || null,
          operationKind: c.properties.operationKind || null,
          commandTypeEvidence: c.properties.commandTypeEvidence || null,
          commandTextHash: c.properties.commandTextHash || null,
          targetIdentityStatus: c.properties.targetIdentityStatus || 'unavailable',
          extractorId: c.evidence.extractorId,
          extractorVersion: c.evidence.extractorVersion,
        })),
      });
    }
  });

  // Add Stage 2 nodes with explicit row order
  stage2Nodes.forEach((n, idx) => {
    nodes.push({
      ...n,
      row: idx,
    });
  });

  // Connect Stage 1 -> Stage 2 ONLY when TraceMap emitted actual paired line-level AnalysisGap facts!
  if (hasSemanticOps) {
    for (const group of selectedOpGroups) {
      const opNodeId = opNodeIdByKey.get(group.key);
      const pairedTargetGaps = [];
      const seenTargetGapIds = new Set();
      for (const c of group.candidates) {
        const key = `${c.evidence.filePath || ''}:${c.evidence.startLine ?? 0}`;
        const matches = targetGapBySite.get(key) || [];
        for (const g of matches) {
          if (
            g.properties.methodName &&
            c.properties.methodName &&
            g.properties.methodName !== c.properties.methodName
          ) {
            continue;
          }
          if (!seenTargetGapIds.has(g.factId)) {
            seenTargetGapIds.add(g.factId);
            pairedTargetGaps.push(g);
          }
        }
      }
      if (hasTargetUnavailableNode && pairedTargetGaps.length > 0) {
        if (flows.length >= maxFlows) {
          omittedFlows.push({
            from: opNodeId,
            to: 'gap_target_unavailable',
            tier: 'Tier4Unknown',
            relationship: 'paired-target-unavailable-gap',
            reason: 'max-flows-cap',
            factIds: pairedTargetGaps.map((g) => g.factId).sort(ordinalCompare),
          });
        } else {
          edgeSeq += 1;
          const edgeKey = `E${edgeSeq}`;
          flows.push({
            id: `flow_${edgeKey.toLowerCase()}`,
            from: opNodeId,
            to: 'gap_target_unavailable',
            label: `[T4] ${edgeKey}`,
            classification: `${pairedTargetGaps.length} gap${pairedTargetGaps.length === 1 ? '' : 's'}`,
            variant: 'security',
          });
          ledgerEdges.push({
            edgeKey,
            flowId: `flow_${edgeKey.toLowerCase()}`,
            from: opNodeId,
            to: 'gap_target_unavailable',
            tier: 'Tier4Unknown',
            relationship: 'paired-target-unavailable-gap',
            sites: pairedTargetGaps.map((g) => ({
              factId: g.factId,
              ruleId: g.ruleId,
              evidenceTier: g.evidenceTier,
              filePath: g.evidence.filePath,
              startLine: g.evidence.startLine,
              endLine: g.evidence.endLine,
              classification: g.properties.classification || null,
            })),
          });
        }
      }
      if (hasDynamicBoundaryNode && group.cmdAvail === 'dynamic') {
        // Match dynamic-sql-boundary gaps strictly by exact (filePath, startLine),
        // or by exact shared enclosing MethodDeclared span when that span has a
        // single dynamic operation group (never guessing across overloads/siblings).
        const matchedDynamicGaps = [];
        const seenGapIds = new Set();
        for (const c of group.candidates) {
          const siteKey = `${c.evidence.filePath || ''}:${c.evidence.startLine ?? 0}`;
          for (const g of dynamicGapBySite.get(siteKey) || []) {
            if (!seenGapIds.has(g.factId)) {
              seenGapIds.add(g.factId);
              matchedDynamicGaps.push(g);
            }
          }
          const callerMethod = simpleMethodNameOnly(c.properties.sourceSymbolDisplayName);
          if (callerMethod) {
            const spanKey = findUniqueEnclosingMemberSpan(
              c.evidence.filePath,
              c.evidence.startLine,
              callerMethod,
            );
            if (spanKey) {
              const key = `${spanKey}|${callerMethod}`;
              if ((dynamicOpGroupsBySpanKey.get(key)?.size ?? 0) === 1) {
                for (const g of dynamicGapBySpanAndMethod.get(key) || []) {
                  if (!seenGapIds.has(g.factId)) {
                    seenGapIds.add(g.factId);
                    matchedDynamicGaps.push(g);
                  }
                }
              }
            }
          }
        }
        if (matchedDynamicGaps.length > 0) {
          if (flows.length >= maxFlows) {
            omittedFlows.push({
              from: opNodeId,
              to: 'gap_dynamic_sql',
              tier: 'Tier4Unknown',
              relationship: 'dynamic-sql-boundary-gap',
              reason: 'max-flows-cap',
              factIds: matchedDynamicGaps.map((g) => g.factId).sort(ordinalCompare),
            });
          } else {
            edgeSeq += 1;
            const edgeKey = `E${edgeSeq}`;
            flows.push({
              id: `flow_${edgeKey.toLowerCase()}`,
              from: opNodeId,
              to: 'gap_dynamic_sql',
              label: `[T4] ${edgeKey}`,
              classification: 'dynamic SQL',
              variant: 'security',
            });
            ledgerEdges.push({
              edgeKey,
              flowId: `flow_${edgeKey.toLowerCase()}`,
              from: opNodeId,
              to: 'gap_dynamic_sql',
              tier: 'Tier4Unknown',
              relationship: 'dynamic-sql-boundary-gap',
              sites: matchedDynamicGaps.map((g) => ({
                factId: g.factId,
                ruleId: g.ruleId,
                evidenceTier: g.evidenceTier,
                filePath: g.evidence.filePath,
                startLine: g.evidence.startLine,
                endLine: g.evidence.endLine,
                gapKind: g.properties.gapKind || null,
                dynamicReason: g.properties.dynamicReason || null,
              })),
            });
          }
        } else {
          // For constructors or ambiguous member spans where no dynamic-sql-boundary
          // AnalysisGap can be unambiguously joined, emit the dynamic-SQL boundary edge
          // backed strictly by the candidate's own commandTextAvailability="dynamic"
          // witness (never borrowing an unjoined gap from another overload or sibling).
          if (flows.length >= maxFlows) {
            omittedFlows.push({
              from: opNodeId,
              to: 'gap_dynamic_sql',
              tier: 'Tier4Unknown',
              relationship: 'dynamic-command-text-unjoined',
              reason: 'max-flows-cap',
              factIds: group.candidates.map((c) => c.factId).sort(ordinalCompare),
            });
          } else {
            edgeSeq += 1;
            const edgeKey = `E${edgeSeq}`;
            flows.push({
              id: `flow_${edgeKey.toLowerCase()}`,
              from: opNodeId,
              to: 'gap_dynamic_sql',
              label: `[T4] ${edgeKey}`,
              classification: 'dynamic cmdText',
              variant: 'security',
            });
            ledgerEdges.push({
              edgeKey,
              flowId: `flow_${edgeKey.toLowerCase()}`,
              from: opNodeId,
              to: 'gap_dynamic_sql',
              tier: 'Tier4Unknown',
              relationship: 'dynamic-command-text-unjoined',
              sites: group.candidates.map((c) => ({
                factId: c.factId,
                ruleId: c.ruleId,
                evidenceTier: c.evidenceTier,
                filePath: c.evidence.filePath,
                startLine: c.evidence.startLine,
                endLine: c.evidence.endLine,
                commandTextAvailability: c.properties.commandTextAvailability || 'dynamic',
              })),
            });
          }
        }
      }
    }
  }

  const stageLabels = hasSemanticOps
    ? ['Compiled C# Callers', 'ADO.NET Operations', 'Explicit TraceMap Gaps']
    : ['Syntax-Scanned Files', 'Incidental Candidates', 'Absent / Unassessed'];

  const title =
    options.title ||
    (hasSemanticOps
      ? 'TraceMap Native SQL Operations (Compiled Control)'
      : 'TraceMap Native SQL Evidence (No Admitted Join)');

  return {
    mode: 'native-scan',
    visibility: 'public-fixture',
    title,
    subtitle: `${evidence.manifest.analysisLevel} · Build: ${evidence.manifest.buildStatus} · Commit ${evidence.manifest.commitSha.slice(0, 8)} · ${dbCandidates.length} DatabaseOperationCandidate · ${allGaps.length} AnalysisGap`,
    hasSemanticOps,
    stages: stageLabels.map((label) => ({ label })),
    nodes,
    flows,
    ledgerEdges,
    selectionParams: {
      mode: 'native-scan',
      maxNodes,
      maxFlows,
      hasSliceReceipt: Boolean(evidence.sliceReceipt),
    },
    scanContext: {
      scanId: evidence.manifest.scanId,
      commitSha: evidence.manifest.commitSha,
      analysisLevel: evidence.manifest.analysisLevel,
      buildStatus: evidence.manifest.buildStatus,
      remoteUrl: evidence.manifest.remoteUrl,
      totalFacts: evidence.totalFacts,
      inventoriedFileCount: evidence.inventoriedFiles.length,
      repoScannedFileCount: evidence.repoScanned?.properties?.fileCount || null,
    },
    sqlSummary: {
      databaseOperationCandidateCount: dbCandidates.length,
      sqlTextUsedCount: sqlTextUsed.length,
      sqlCommandDetectedCount: sqlCommandDetected.length,
      dapperCallDetectedCount: dapperCalls.length,
      admittedSqlJoinCount: 0,
      outsideNativeInventoryCount: evidence.outsideNativeInventory.length,
    },
    outsideNativeInventory: evidence.outsideNativeInventory,
    scopeGaps: {
      totalAnalysisGaps: allGaps.length,
      byRuleId: summarizeGapsByRule(allGaps),
      targetUnavailableCount: targetUnavailableGaps.length,
      dynamicSqlBoundaryCount: dynamicSqlGaps.length,
      projectCoverageRecords: coverageRecords.map((r) => ({
        factId: r.factId,
        ruleId: r.ruleId,
        properties: r.properties,
      })),
    },
    omissions: {
      omittedSourceCount: omittedSources.length,
      omittedSources,
      omittedOperationCount: omittedOperations.length,
      omittedOperations,
      omittedFlowCount: omittedFlows.length,
      omittedFlows,
    },
  };
}

/**
 * Projects a separately admitted local-only sqlserver-source-binding/1 report
 * (binding.local.json) into a 5-stage Archify Data Flow v1 model.
 *
 * Epistemic contract:
 * - Preserves visibility: "local-only" explicitly across IR, ledger, and bundle.
 * - Keeps all 5 C# AST observations and the conditional positional mapping strictly at
 *   Tier3SyntaxOrTextual (dashed), never promoted to Tier1Semantic.
 * - Keeps declared SQL definitions and their table reference strictly at Tier2Structural
 *   (default solid), labeled as review-scenario / declared-definition-only.
 * - Surfaces all explicit Tier4Unknown gaps without dropping or hiding any boundary.
 */
export function projectSourceBinding(evidence, options = {}) {
  if (evidence.kind !== 'source-binding') {
    throw new Error(`projectSourceBinding expected source-binding evidence, got "${evidence.kind}".`);
  }

  const obsByRole = new Map();
  for (const obs of evidence.observations) {
    obsByRole.set(obs.role, obs);
  }
  const requiredRoles = ['entry', 'provider', 'connection', 'helper', 'formatter'];
  for (const role of requiredRoles) {
    if (!obsByRole.has(role)) {
      throw new Error(`binding.local.json is missing required observation role "${role}".`);
    }
  }

  const sqlObjById = new Map(evidence.sqlObjects.map((o) => [o.id, o]));
  const targetProc = evidence.sqlObjectId ? sqlObjById.get(evidence.sqlObjectId) || null : null;

  const entryObs = obsByRole.get('entry');
  const providerObs = obsByRole.get('provider');
  const connectionObs = obsByRole.get('connection');
  const helperObs = obsByRole.get('helper');
  const formatterObs = obsByRole.get('formatter');

  const isSupported = (obs) => obs.status === 'profile-shape-supported';
  const formatObsSpan = (obs) =>
    obs.span ? `L${obs.span.startLine}-${obs.span.endLine}` : `${obs.status} · span unavail`;
  const formatObsExplainLoc = (obs) =>
    obs.span
      ? `${obs.span.filePath}:${obs.span.startLine}-${obs.span.endLine}`
      : 'span unavailable';
  const obsNodeType = (obs) => (obs.tier === 'Tier4Unknown' || !isSupported(obs) ? 'security' : 'backend');

  // 5 clean left-to-right stages (within Archify dataflow 2..5 stage ceiling).
  // Stage 3 always exists because role_formatter is placed at stage 3; Stage 4 is
  // included only when at least one SQL table reference is emitted.
  const stages = [
    { label: 'Entry & Provider [T3]' },
    { label: 'Connection [T3]' },
    { label: 'Helper [T3]' },
    { label: targetProc ? 'Formatter & Proc' : 'Formatter [T3]' },
    { label: 'SQL Table Ref [T2]' },
  ];

  const nodes = [
    {
      id: 'role_entry',
      stage: 0,
      row: 0,
      type: obsNodeType(entryObs),
      label: clampText(`${tierTag(entryObs.tier)} ${entryObs.methodName}`, 23),
      sublabel: clampText(`${shortTypeName(entryObs.typeName)} · ${formatObsSpan(entryObs)}`, 34),
      explanation: `Bounded AST observation (${entryObs.status}, ${entryObs.tier}, ${entryObs.ruleId}) on ${entryObs.typeName}.${entryObs.methodName} in ${formatObsExplainLoc(entryObs)}.`,
      role: 'entry',
      observation: entryObs,
    },
    {
      id: 'role_provider',
      stage: 0,
      row: 1,
      type: obsNodeType(providerObs),
      label: clampText(`${tierTag(providerObs.tier)} ${shortTypeName(providerObs.typeName)}`, 23),
      sublabel: clampText(`${providerObs.methodName} · ${formatObsSpan(providerObs)}`, 34),
      explanation: `Bounded AST observation (${providerObs.status}, ${providerObs.tier}, ${providerObs.ruleId}) on ${providerObs.typeName}.${providerObs.methodName} in ${formatObsExplainLoc(providerObs)}. Owner/qualifier properties unverified.`,
      role: 'provider',
      observation: providerObs,
    },
    {
      id: 'role_connection',
      stage: 1,
      row: 0,
      type: obsNodeType(connectionObs),
      label: clampText(`${tierTag(connectionObs.tier)} ${connectionObs.methodName}`, 23),
      sublabel: clampText(`SqlDbConnProv · ${formatObsSpan(connectionObs)}`, 34),
      explanation: `Bounded AST observation (${connectionObs.status}, ${connectionObs.tier}, ${connectionObs.ruleId}) on ${connectionObs.typeName}.${connectionObs.methodName} in ${formatObsExplainLoc(connectionObs)}. Configured dispatch unverified.`,
      role: 'connection',
      observation: connectionObs,
    },
    {
      id: 'role_helper',
      stage: 2,
      row: 0,
      type: obsNodeType(helperObs),
      label: clampText(`${tierTag(helperObs.tier)} ${shortTypeName(helperObs.typeName)}`, 23),
      sublabel: clampText(`${helperObs.methodName} · ${formatObsSpan(helperObs)}`, 34),
      explanation: `Bounded AST observation (${helperObs.status}, ${helperObs.tier}, ${helperObs.ruleId}) on ${helperObs.typeName}.${helperObs.methodName} in ${formatObsExplainLoc(helperObs)}. External PetaPoco transport unverified.`,
      role: 'helper',
      observation: helperObs,
    },
    {
      id: 'role_formatter',
      stage: 3,
      row: targetProc ? 1 : 0,
      type: obsNodeType(formatterObs),
      label: clampText(`${tierTag(formatterObs.tier)} ${shortTypeName(formatterObs.typeName)}`, 23),
      sublabel: clampText(`GenExecProcSql · ${formatObsSpan(formatterObs)}`, 34),
      explanation: `Bounded AST observation (${formatterObs.status}, ${formatterObs.tier}, ${formatterObs.ruleId}) on ${formatterObs.typeName}.${formatterObs.methodName} in ${formatObsExplainLoc(formatterObs)}. StoredProcedure intent becomes ;Exec text.`,
      role: 'formatter',
      observation: formatterObs,
    },
  ];

  const flows = [];
  const ledgerEdges = [];
  const omittedUnsupportedEdges = [];
  let edgeSeq = 0;

  function addEdge({ from, to, tier, variant, label, classification = null, relationship, provenance }) {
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
    if (classification) {
      flow.classification = classification;
    }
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
  }

  function addGatedWrapperEdge(sourceObs, targetObs, edgeSpec) {
    if (!isSupported(sourceObs) || !isSupported(targetObs)) {
      omittedUnsupportedEdges.push({
        from: edgeSpec.from,
        to: edgeSpec.to,
        relationship: edgeSpec.relationship,
        sourceRole: sourceObs.role,
        sourceStatus: sourceObs.status,
        targetRole: targetObs.role,
        targetStatus: targetObs.status,
        reason: 'observation-profile-shape-not-supported',
      });
      return;
    }
    addEdge(edgeSpec);
  }

  addGatedWrapperEdge(entryObs, providerObs, {
    from: 'role_entry',
    to: 'role_provider',
    tier: entryObs.tier,
    variant: 'dashed',
    label: '[T3] AST',
    relationship: 'conditional-wrapper-chain',
    provenance: {
      ruleId: entryObs.ruleId,
      sourceSpan: entryObs.span,
      targetSpan: providerObs.span,
      sourceMethodSyntaxSha256: entryObs.methodSyntaxSha256,
      targetMethodSyntaxSha256: providerObs.methodSyntaxSha256,
      unresolvedBoundary: 'virtual-provider-dispatch-unverified',
    },
  });

  addGatedWrapperEdge(providerObs, connectionObs, {
    from: 'role_provider',
    to: 'role_connection',
    tier: providerObs.tier,
    variant: 'dashed',
    label: '[T3] AST provider',
    classification: `${evidence.template.valuesOrigin} template`,
    relationship: 'conditional-provider-forward',
    provenance: {
      ruleId: providerObs.ruleId,
      sourceSpan: providerObs.span,
      targetSpan: connectionObs.span,
      sourceMethodSyntaxSha256: providerObs.methodSyntaxSha256,
      targetMethodSyntaxSha256: connectionObs.methodSyntaxSha256,
    },
  });

  addGatedWrapperEdge(connectionObs, helperObs, {
    from: 'role_connection',
    to: 'role_helper',
    tier: connectionObs.tier,
    variant: 'dashed',
    label: '[T3] 5-arg forward',
    classification: 'configured dispatch unverified',
    relationship: 'conditional-connection-forward',
    provenance: {
      ruleId: connectionObs.ruleId,
      sourceSpan: connectionObs.span,
      targetSpan: helperObs.span,
      sourceMethodSyntaxSha256: connectionObs.methodSyntaxSha256,
      targetMethodSyntaxSha256: helperObs.methodSyntaxSha256,
    },
  });

  addGatedWrapperEdge(helperObs, formatterObs, {
    from: 'role_helper',
    to: 'role_formatter',
    tier: helperObs.tier,
    variant: 'dashed',
    label: '[T3] Exec formatter',
    classification: 'StoredProc -> ;Exec text',
    relationship: 'conditional-positional-formatter',
    provenance: {
      ruleId: helperObs.ruleId,
      sourceSpan: helperObs.span,
      targetSpan: formatterObs.span,
      sourceMethodSyntaxSha256: helperObs.methodSyntaxSha256,
      targetMethodSyntaxSha256: formatterObs.methodSyntaxSha256,
    },
  });

  if (targetProc) {
    nodes.push({
      id: 'sql_proc_target',
      stage: 3,
      row: 0,
      type: 'database',
      label: clampText(`[T2] ${targetProc.name}`, 23),
      sublabel: clampText(`${targetProc.schema} · L${targetProc.span.startLine} · shape ${targetProc.resultShapeCompleteness || 'unknown'}`, 34),
      explanation: `Separately selected SQL procedure (${targetProc.tier}, ${targetProc.ruleId}). Owner/qualifier (${evidence.template.databaseOwner}/${evidence.template.objectQualifier}) are ${evidence.template.valuesOrigin} settings, not deployed proof.`,
      sqlObject: targetProc,
    });

    if (evidence.status === 'conditional-profile-candidate' && isSupported(helperObs)) {
      const firstParam = evidence.parameters[0] || null;
      const paramText = firstParam
        ? `${firstParam.sourceName}[${firstParam.sourceOrdinal}] -> ${firstParam.sqlName}`
        : evidence.status;
      addEdge({
        from: 'role_helper',
        to: 'sql_proc_target',
        tier: evidence.tier,
        variant: 'dashed',
        label: '[T3] conditional',
        classification: paramText,
        relationship: evidence.status,
        provenance: {
          ruleId: evidence.ruleId,
          status: evidence.status,
          sqlObjectId: targetProc.id,
          parameters: evidence.parameters,
          transportGap: 'external-petapoco-parameter-and-command-transport-unverified',
        },
      });
    } else {
      omittedUnsupportedEdges.push({
        from: 'role_helper',
        to: 'sql_proc_target',
        relationship: 'conditional-procedure-binding',
        sourceRole: helperObs.role,
        sourceStatus: helperObs.status,
        bindingStatus: evidence.status,
        reason: 'binding-or-helper-not-supported',
      });
    }
  }

  // Only emit Stage 4 table nodes from actual admitted sqlEvidence.dependencies rows,
  // deduplicated by targetId and capped at MAX_STAGE_ROWS (rows 0..4) with omissions recorded.
  const allReferencedDeps = evidence.sqlDependencies
    .filter((dep) => dep.sourceId === targetProc?.id && dep.targetId && sqlObjById.has(dep.targetId))
    .sort((a, b) => ordinalCompare(a.targetId, b.targetId) || a.span.startLine - b.span.startLine);

  const uniqueReferencedTargets = [];
  const seenTargetIds = new Set();
  for (const dep of allReferencedDeps) {
    if (seenTargetIds.has(dep.targetId)) continue;
    seenTargetIds.add(dep.targetId);
    uniqueReferencedTargets.push(dep);
  }

  const selectedReferencedTargets = uniqueReferencedTargets.slice(0, MAX_STAGE_ROWS);
  const omittedTableRefs = uniqueReferencedTargets.slice(MAX_STAGE_ROWS).map((dep) => ({
    targetId: dep.targetId,
    schema: dep.schema,
    name: dep.name,
    resolution: dep.resolution,
    span: dep.span,
    reason: 'max-stage-rows-cap',
  }));

  if (selectedReferencedTargets.length > 0) {
    selectedReferencedTargets.forEach((dep, idx) => {
      const tbl = sqlObjById.get(dep.targetId);
      const tblNodeId = `sql_table_${idx + 1}`;
      nodes.push({
        id: tblNodeId,
        stage: 4,
        row: idx,
        type: 'database',
        label: clampText(`[T2] ${tbl.name}`, 23),
        sublabel: clampText(`${tbl.schema} · ${tbl.columnCount ?? '?'} cols · L${tbl.span.startLine}`, 34),
        explanation: `Selected CREATE TABLE definition (${tbl.tier}, ${tbl.ruleId}). Declared columns describe the selected batch only, not deployed schema.`,
        sqlObject: tbl,
      });
      addEdge({
        from: 'sql_proc_target',
        to: tblNodeId,
        tier: dep.tier,
        variant: 'default',
        label: '[T2] declared ref',
        classification: dep.resolution,
        relationship: 'declared-sql-definition-reference',
        provenance: {
          ruleId: dep.ruleId,
          resolution: dep.resolution,
          span: dep.span,
          targetId: dep.targetId,
        },
      });
    });
  }

  // Always retain stages 0..3 because role_formatter is placed at stage 3.
  const effectiveStages = selectedReferencedTargets.length > 0 ? stages : stages.slice(0, 4);

  return {
    mode: 'source-binding',
    visibility: evidence.visibility, // strictly "local-only"
    title:
      options.title ||
      `Conditional SQL Binding: ${evidence.procedureName || 'unknown'} (${evidence.visibility})`,
    subtitle: `${evidence.profile} · ${evidence.status} · coverage=${evidence.coverage} · ${evidence.template.valuesOrigin} (${evidence.template.databaseOwner}.${evidence.template.objectQualifier}*) · ${evidence.sourceGaps.length + evidence.sqlGaps.length} Tier4 gaps`,
    stages: effectiveStages,
    nodes,
    flows,
    ledgerEdges,
    selectionParams: {
      mode: 'source-binding',
      profile: evidence.profile,
      visibility: evidence.visibility,
    },
    bindingContext: {
      repository: evidence.repository,
      commitSha: evidence.commitSha,
      profile: evidence.profile,
      visibility: evidence.visibility,
      status: evidence.status,
      coverage: evidence.coverage,
      verdict: evidence.verdict,
      dispatchValuesOrigin: evidence.dispatchValuesOrigin,
      template: evidence.template,
      procedureName: evidence.procedureName,
      sqlObjectId: evidence.sqlObjectId,
      ruleId: evidence.ruleId,
      tier: evidence.tier,
      extractorVersion: evidence.extractorVersion,
      upstreamProvenance: evidence.provenance,
    },
    parameters: evidence.parameters,
    gaps: {
      totalGaps: evidence.sourceGaps.length + evidence.sqlGaps.length,
      sourceBindingGapCount: evidence.sourceGaps.length,
      sqlSelectionGapCount: evidence.sqlGaps.length,
      sourceGaps: evidence.sourceGaps,
      sqlGaps: evidence.sqlGaps,
    },
    omissions: {
      omittedTableRefCount: omittedTableRefs.length,
      omittedTableRefs,
      omittedUnsupportedEdgeCount: omittedUnsupportedEdges.length,
      omittedUnsupportedEdges,
    },
    limitations: evidence.limitations,
  };
}
