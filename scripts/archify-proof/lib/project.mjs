import {
  assertSafePositiveInt,
  normalizeSafeRelativePath,
  ordinalCompare,
  splitTopLevel,
} from './strict-json.mjs';

export const DEFAULT_PROJECTION_CAPS = Object.freeze({
  maxComponents: 12,
  maxConnections: 18,
});

const SEMANTIC_CALLGRAPH_RULE = 'csharp.semantic.callgraph.v1';
const SEMANTIC_METHOD_RULE = 'csharp.semantic.methodinvocation.v1';
const SYNTAX_CALLGRAPH_RULE = 'csharp.syntax.callgraph.v1';
const SYNTAX_INVOCATION_RULE = 'csharp.syntax.invocation.v1';
const WORKSPACE_UNKNOWN_RULE = 'csharp.workspace.unknown.v1';

export function extractSimpleMethodName(symbol) {
  if (!symbol) return '';
  // Strip parameter list starting at the first top-level '(' (outside generic '<...>')
  let depthAngle = 0;
  let parenIdx = -1;
  for (let i = 0; i < symbol.length; i += 1) {
    const ch = symbol[i];
    if (ch === '<') depthAngle += 1;
    else if (ch === '>') depthAngle = Math.max(0, depthAngle - 1);
    else if (ch === '(' && depthAngle === 0) {
      parenIdx = i;
      break;
    }
  }
  const withoutParams = parenIdx >= 0 ? symbol.slice(0, parenIdx) : symbol;
  const segments = splitTopLevel(withoutParams, '.');
  const memberSegment = segments[segments.length - 1] || '';
  const genericIdx = memberSegment.indexOf('<');
  return genericIdx >= 0 ? memberSegment.slice(0, genericIdx) : memberSegment;
}

function parseOptionalNonNegInt(raw) {
  if (raw == null || raw === '') return null;
  if (!/^\d+$/.test(raw)) return null;
  const parsed = Number(raw);
  return Number.isSafeInteger(parsed) ? parsed : null;
}

/**
 * Summarizes CSharpProjectCoverage and scope-level AnalysisGap facts without
 * ever attributing project/workspace gaps to specific call sites.
 */
function buildScopeContext(evidence) {
  const projectCoverage = evidence.facts
    .filter((f) => f.factType === 'CSharpProjectCoverage')
    .map((f) => ({
      factId: f.factId,
      projectPath: f.projectPath,
      ruleId: f.ruleId,
      evidenceTier: f.evidenceTier,
      load: f.properties.load || 'unknown',
      targetFramework: f.properties.targetFramework || 'unknown',
      configuration: f.properties.configuration || 'unknown',
      eligible: f.properties.eligible || 'unknown',
      analyzed: f.properties.analyzed || 'unknown',
      syntaxSites: f.properties.syntaxSites || 'unknown',
      semanticSites: f.properties.semanticSites || 'unknown',
      unknownSites: f.properties.unknownSites || 'unknown',
      unassessed: f.properties.unassessed || 'unknown',
      diagnostic: f.properties.diagnostic || 'none',
      workspaceDiagnostic: f.properties.workspaceDiagnostic || 'none',
    }))
    .sort(
      (a, b) =>
        ordinalCompare(a.projectPath, b.projectPath) ||
        ordinalCompare(a.targetFramework, b.targetFramework) ||
        ordinalCompare(a.configuration, b.configuration) ||
        ordinalCompare(a.factId, b.factId),
    );

  // Aggregate AnalysisGap facts by (scope, ruleId, diagnosticKind, diagnosticCode, gapKind)
  // keeping counts exact and witness samples bounded.
  const gapMap = new Map();
  for (const f of evidence.facts) {
    if (f.factType !== 'AnalysisGap') continue;
    const scope = f.projectPath || '<workspace>';
    const diagnosticKind = f.properties.diagnosticKind || f.properties.gapKind || 'unspecified';
    const diagnosticCode = f.properties.diagnosticCode || f.properties.guidanceCode || 'none';
    const coverageEffect = f.properties.coverageEffect || 'unknown';
    const key = `${scope}|${f.ruleId}|${diagnosticKind}|${diagnosticCode}|${coverageEffect}`;
    let entry = gapMap.get(key);
    if (!entry) {
      entry = {
        scope,
        ruleId: f.ruleId,
        evidenceTier: f.evidenceTier,
        diagnosticKind,
        diagnosticCode,
        coverageEffect,
        count: 0,
        sampleFactIds: [],
      };
      gapMap.set(key, entry);
    }
    entry.count += 1;
    if (entry.sampleFactIds.length < 5) {
      entry.sampleFactIds.push(f.factId);
    }
  }

  const scopeGaps = [...gapMap.values()].sort(
    (a, b) =>
      ordinalCompare(a.scope, b.scope) ||
      ordinalCompare(a.ruleId, b.ruleId) ||
      ordinalCompare(a.diagnosticKind, b.diagnosticKind) ||
      ordinalCompare(a.diagnosticCode, b.diagnosticCode),
  );

  return { projectCoverage, scopeGaps };
}

/**
 * Lists distinct semantic callers available in the scan with their project,
 * file, and semantic call count, in deterministic ordinal order.
 */
export function listSemanticCallers(evidence) {
  const byCaller = new Map();
  for (const f of evidence.facts) {
    if (
      f.factType !== 'CallEdge' ||
      f.evidenceTier !== 'Tier1Semantic' ||
      f.ruleId !== SEMANTIC_CALLGRAPH_RULE ||
      f.properties.callKind !== 'SemanticMethodInvocation' ||
      !f.sourceSymbol
    ) {
      continue;
    }
    const key = `${f.projectPath || ''}|${f.sourceSymbol}`;
    let row = byCaller.get(key);
    if (!row) {
      row = {
        callerSymbol: f.sourceSymbol,
        projectPath: f.projectPath,
        filePath: f.evidence.filePath,
        semanticCallCount: 0,
        distinctTargets: new Set(),
      };
      byCaller.set(key, row);
    }
    row.semanticCallCount += 1;
    if (f.targetSymbol) row.distinctTargets.add(f.targetSymbol);
  }
  return [...byCaller.values()]
    .map((r) => ({
      callerSymbol: r.callerSymbol,
      projectPath: r.projectPath,
      filePath: r.filePath,
      semanticCallCount: r.semanticCallCount,
      distinctTargetCount: r.distinctTargets.size,
    }))
    .sort(
      (a, b) =>
        ordinalCompare(a.projectPath, b.projectPath) ||
        ordinalCompare(a.filePath, b.filePath) ||
        ordinalCompare(a.callerSymbol, b.callerSymbol),
    );
}

/**
 * Builds a deterministic, bounded one-hop call neighborhood projection for one
 * exact semantic caller symbol.
 *
 * Rules enforced:
 * - Tier1 selected targets require BOTH a Tier1 csharp.semantic.callgraph.v1
 *   CallEdge with callKind === "SemanticMethodInvocation" AND a matching Tier1
 *   csharp.semantic.methodinvocation.v1 MethodInvoked witness at the same site.
 * - Sites are grouped by physical occurrence (filePath + occurrenceId, or
 *   explicit span fallback when occurrenceId is absent such as object creation),
 *   preserving every witness across tiers without subtracting counts.
 * - Syntax rows with projectPath === null are associated only within the
 *   caller's exact file and enclosing MethodDeclared span (or callerName match),
 *   never broadcast across unrelated projects.
 * - Tier4 InvocationUnresolved sites stay explicitly unresolved (retaining any
 *   co-located Tier3 syntax invocation name as a candidate name only, never as a
 *   selected target).
 * - Scope-level CSharpProjectCoverage and AnalysisGap records stay at scope
 *   level and are never attached as synthetic call edges.
 */
export function projectCallerNeighborhood(evidence, options) {
  const callerQuery = options.caller;
  if (typeof callerQuery !== 'string' || callerQuery.trim().length === 0) {
    throw new Error('Projection requires an explicit --caller symbol.');
  }
  const projectFilter = normalizeSafeRelativePath(options.project ?? null, 'project', {
    allowNull: true,
  });
  const maxComponents = assertSafePositiveInt(
    options.maxComponents ?? DEFAULT_PROJECTION_CAPS.maxComponents,
    'maxComponents',
  );
  const maxConnections = assertSafePositiveInt(
    options.maxConnections ?? DEFAULT_PROJECTION_CAPS.maxConnections,
    'maxConnections',
  );
  if (maxComponents < 2) {
    throw new Error('maxComponents must be at least 2 (caller + at least 1 target).');
  }

  const { projectCoverage, scopeGaps } = buildScopeContext(evidence);

  // 1. Collect all Tier1 semantic CallEdge facts for the requested caller.
  const matchingSemanticEdges = evidence.facts.filter(
    (f) =>
      f.factType === 'CallEdge' &&
      f.evidenceTier === 'Tier1Semantic' &&
      f.ruleId === SEMANTIC_CALLGRAPH_RULE &&
      f.properties.callKind === 'SemanticMethodInvocation' &&
      f.sourceSymbol === callerQuery &&
      (projectFilter === null || f.projectPath === projectFilter),
  );

  if (matchingSemanticEdges.length === 0) {
    throw new Error(
      `No Tier1Semantic SemanticMethodInvocation CallEdge facts found for caller "${callerQuery}"` +
        (projectFilter ? ` in project "${projectFilter}"` : '') +
        '.',
    );
  }

  // Verify unambiguous project/file ownership for the caller (fail closed on ambiguity).
  const callerProjects = [...new Set(matchingSemanticEdges.map((f) => f.projectPath || '<projectless>'))].sort(
    ordinalCompare,
  );
  if (callerProjects.length > 1) {
    throw new Error(
      `Caller "${callerQuery}" appears in multiple projects (${callerProjects.join(', ')}); pass --project to disambiguate.`,
    );
  }
  const callerProject = matchingSemanticEdges[0].projectPath;
  const callerFiles = [...new Set(matchingSemanticEdges.map((f) => f.evidence.filePath))].sort(ordinalCompare);
  if (callerFiles.length > 1) {
    throw new Error(
      `Caller "${callerQuery}" spans multiple files (${callerFiles.join(', ')}); single-file caller scope required for Proof 1.`,
    );
  }
  const callerFile = callerFiles[0];
  const callerAssembly = matchingSemanticEdges[0].properties.callerAssemblyName || null;
  const callerSimpleName = extractSimpleMethodName(callerQuery);

  // 2. Locate enclosing MethodDeclared span in callerFile covering the semantic calls.
  const minSemLine = Math.min(...matchingSemanticEdges.map((f) => f.evidence.startLine));
  const maxSemLine = Math.max(...matchingSemanticEdges.map((f) => f.evidence.endLine));
  const candidateDecls = evidence.facts.filter(
    (f) =>
      f.factType === 'MethodDeclared' &&
      f.evidence.filePath === callerFile &&
      f.evidence.startLine <= minSemLine &&
      f.evidence.endLine >= maxSemLine &&
      (f.targetSymbol === callerSimpleName || f.properties.name === callerSimpleName),
  );

  let callerSpan;
  let callerDeclFactId = null;
  let spanProvenance;
  if (candidateDecls.length > 0) {
    candidateDecls.sort(
      (a, b) =>
        a.evidence.endLine - a.evidence.startLine - (b.evidence.endLine - b.evidence.startLine) ||
        a.evidence.startLine - b.evidence.startLine ||
        ordinalCompare(a.factId, b.factId),
    );
    const chosen = candidateDecls[0];
    callerSpan = { startLine: chosen.evidence.startLine, endLine: chosen.evidence.endLine };
    callerDeclFactId = chosen.factId;
    spanProvenance = 'MethodDeclared';
  } else {
    callerSpan = { startLine: minSemLine, endLine: maxSemLine };
    spanProvenance = 'semantic-call-bounds';
  }

  // 3. Index all physical sites inside callerFile + callerSpan (preserving all witnesses per site).
  // Keyed strictly by occurrenceId when present, or explicit span+kind+target when absent (e.g. SyntaxObjectCreation).
  const siteMap = new Map();

  function getOrCreateSite(siteKey, base) {
    let site = siteMap.get(siteKey);
    if (!site) {
      site = {
        siteKey,
        siteKind: base.siteKind,
        filePath: base.filePath,
        projectPath: base.projectPath,
        occurrenceId: base.occurrenceId,
        startLine: base.startLine,
        endLine: base.endLine,
        startUtf16: base.startUtf16,
        lengthUtf16: base.lengthUtf16,
        targetFramework: base.targetFramework || 'unknown',
        configuration: base.configuration || 'unknown',
        semanticCallWitnesses: [],
        semanticMethodWitnesses: [],
        syntaxCallWitnesses: [],
        syntaxInvocationWitnesses: [],
        unresolvedWitnesses: [],
      };
      siteMap.set(siteKey, site);
    } else {
      if (site.projectPath === null && base.projectPath !== null) site.projectPath = base.projectPath;
      if (site.startUtf16 === null && base.startUtf16 !== null) site.startUtf16 = base.startUtf16;
      if (site.lengthUtf16 === null && base.lengthUtf16 !== null) site.lengthUtf16 = base.lengthUtf16;
      if (site.targetFramework === 'unknown' && base.targetFramework && base.targetFramework !== 'unknown') {
        site.targetFramework = base.targetFramework;
      }
      if (site.configuration === 'unknown' && base.configuration && base.configuration !== 'unknown') {
        site.configuration = base.configuration;
      }
    }
    return site;
  }

  function inCallerSpan(f) {
    return (
      f.evidence.filePath === callerFile &&
      f.evidence.startLine >= callerSpan.startLine &&
      f.evidence.endLine <= callerSpan.endLine
    );
  }

  // 3a. Semantic CallEdges for this exact caller
  for (const f of matchingSemanticEdges) {
    const occ = f.properties.occurrenceId || null;
    const startUtf16 = parseOptionalNonNegInt(f.properties.startUtf16);
    const lengthUtf16 = parseOptionalNonNegInt(f.properties.lengthUtf16);
    const siteKey = occ
      ? `occ:${occ}`
      : `sem:${f.evidence.startLine}:${f.evidence.endLine}:${f.factId}`;
    const site = getOrCreateSite(siteKey, {
      siteKind: 'invocation',
      filePath: f.evidence.filePath,
      projectPath: f.projectPath,
      occurrenceId: occ,
      startLine: f.evidence.startLine,
      endLine: f.evidence.endLine,
      startUtf16,
      lengthUtf16,
      targetFramework: f.properties.targetFramework,
      configuration: f.properties.configuration,
    });
    site.semanticCallWitnesses.push({
      factId: f.factId,
      ruleId: f.ruleId,
      evidenceTier: f.evidenceTier,
      callKind: f.properties.callKind,
      calleeSymbol: f.targetSymbol || f.properties.calleeSymbol || null,
      calleeContainingType: f.properties.calleeContainingType || null,
      calleeAssemblyName: f.properties.calleeAssemblyName || f.properties.targetSymbolAssemblyName || null,
      extractorId: f.evidence.extractorId,
      extractorVersion: f.evidence.extractorVersion,
    });
  }

  // 3b. Semantic MethodInvoked witnesses for this exact caller
  for (const f of evidence.facts) {
    if (
      f.factType !== 'MethodInvoked' ||
      f.evidenceTier !== 'Tier1Semantic' ||
      f.ruleId !== SEMANTIC_METHOD_RULE ||
      f.sourceSymbol !== callerQuery ||
      f.projectPath !== callerProject ||
      !inCallerSpan(f)
    ) {
      continue;
    }
    const occ = f.properties.occurrenceId || null;
    const startUtf16 = parseOptionalNonNegInt(f.properties.startUtf16);
    const lengthUtf16 = parseOptionalNonNegInt(f.properties.lengthUtf16);
    const siteKey = occ
      ? `occ:${occ}`
      : `sem-mi:${f.evidence.startLine}:${f.evidence.endLine}:${f.factId}`;
    const site = getOrCreateSite(siteKey, {
      siteKind: 'invocation',
      filePath: f.evidence.filePath,
      projectPath: f.projectPath,
      occurrenceId: occ,
      startLine: f.evidence.startLine,
      endLine: f.evidence.endLine,
      startUtf16,
      lengthUtf16,
      targetFramework: f.properties.targetFramework,
      configuration: f.properties.configuration,
    });
    site.semanticMethodWitnesses.push({
      factId: f.factId,
      ruleId: f.ruleId,
      evidenceTier: f.evidenceTier,
      targetSymbol: f.targetSymbol,
      containingType: f.properties.containingType || null,
      methodName: f.properties.methodName || null,
      receiverType: f.properties.receiverType || null,
      calleeAssemblyName: f.properties.calleeAssemblyName || f.properties.targetSymbolAssemblyName || null,
      extractorId: f.evidence.extractorId,
      extractorVersion: f.evidence.extractorVersion,
    });
  }

  // 3c. Tier4 InvocationUnresolved sites in this project within callerSpan
  for (const f of evidence.facts) {
    if (
      f.factType !== 'InvocationUnresolved' ||
      f.evidenceTier !== 'Tier4Unknown' ||
      f.ruleId !== WORKSPACE_UNKNOWN_RULE ||
      f.projectPath !== callerProject ||
      !inCallerSpan(f)
    ) {
      continue;
    }
    const occ = f.properties.occurrenceId || null;
    const startUtf16 = parseOptionalNonNegInt(f.properties.startUtf16);
    const lengthUtf16 = parseOptionalNonNegInt(f.properties.lengthUtf16);
    const siteKey = occ
      ? `occ:${occ}`
      : `unres:${f.evidence.startLine}:${f.evidence.endLine}:${f.factId}`;
    const site = getOrCreateSite(siteKey, {
      siteKind: 'invocation',
      filePath: f.evidence.filePath,
      projectPath: f.projectPath,
      occurrenceId: occ,
      startLine: f.evidence.startLine,
      endLine: f.evidence.endLine,
      startUtf16,
      lengthUtf16,
      targetFramework: f.properties.targetFramework,
      configuration: f.properties.configuration,
    });
    site.unresolvedWitnesses.push({
      factId: f.factId,
      ruleId: f.ruleId,
      evidenceTier: f.evidenceTier,
      reason: f.properties.reason || 'no-selected-roslyn-method',
      extractorId: f.evidence.extractorId,
      extractorVersion: f.evidence.extractorVersion,
    });
  }

  // 3d. Tier3 Syntax CallEdge and InvocationName witnesses within callerFile + callerSpan
  // Note: syntax rows carry projectPath === null; we never re-assign them to callerProject,
  // we only co-locate them by exact file + span (and occurrenceId when present).
  for (const f of evidence.facts) {
    if (!inCallerSpan(f)) continue;
    if (f.factType === 'CallEdge' && f.evidenceTier === 'Tier3SyntaxOrTextual' && f.ruleId === SYNTAX_CALLGRAPH_RULE) {
      const callKind = f.properties.callKind || 'SyntaxInvocation';
      // Filter by enclosing callerName if present so nested unrelated members don't bleed in
      if (f.sourceSymbol && f.sourceSymbol !== callerSimpleName) continue;
      const occ = f.properties.occurrenceId || null;
      const startUtf16 = parseOptionalNonNegInt(f.properties.startUtf16);
      const lengthUtf16 = parseOptionalNonNegInt(f.properties.lengthUtf16);
      const siteKey = occ
        ? `occ:${occ}`
        : `syn:${callKind}:${f.evidence.startLine}:${f.evidence.endLine}:${f.targetSymbol || ''}:${f.factId}`;
      const site = getOrCreateSite(siteKey, {
        siteKind: callKind === 'SyntaxObjectCreation' ? 'object-creation' : 'invocation',
        filePath: f.evidence.filePath,
        projectPath: null,
        occurrenceId: occ,
        startLine: f.evidence.startLine,
        endLine: f.evidence.endLine,
        startUtf16,
        lengthUtf16,
      });
      site.syntaxCallWitnesses.push({
        factId: f.factId,
        ruleId: f.ruleId,
        evidenceTier: f.evidenceTier,
        callKind,
        calleeName: f.targetSymbol || f.properties.calleeName || null,
        extractorId: f.evidence.extractorId,
        extractorVersion: f.evidence.extractorVersion,
      });
    } else if (
      f.factType === 'InvocationName' &&
      f.evidenceTier === 'Tier3SyntaxOrTextual' &&
      f.ruleId === SYNTAX_INVOCATION_RULE
    ) {
      const occ = f.properties.occurrenceId || null;
      const startUtf16 = parseOptionalNonNegInt(f.properties.startUtf16);
      const lengthUtf16 = parseOptionalNonNegInt(f.properties.lengthUtf16);
      const siteKey = occ
        ? `occ:${occ}`
        : `inv:${f.evidence.startLine}:${f.evidence.endLine}:${f.factId}`;
      // Only attach InvocationName if it matches an already-seen occurrence in this caller,
      // or falls strictly inside the MethodDeclared body span when callerSpan came from MethodDeclared.
      if (!siteMap.has(siteKey) && spanProvenance !== 'MethodDeclared') continue;
      const site = getOrCreateSite(siteKey, {
        siteKind: 'invocation',
        filePath: f.evidence.filePath,
        projectPath: null,
        occurrenceId: occ,
        startLine: f.evidence.startLine,
        endLine: f.evidence.endLine,
        startUtf16,
        lengthUtf16,
      });
      site.syntaxInvocationWitnesses.push({
        factId: f.factId,
        ruleId: f.ruleId,
        evidenceTier: f.evidenceTier,
        invocationName: f.properties.invocationName || f.targetSymbol || null,
        receiverName: f.properties.receiverName || null,
        expressionHash: f.properties.expressionHash || null,
        extractorId: f.evidence.extractorId,
        extractorVersion: f.evidence.extractorVersion,
      });
    }
  }

  // 4. Classify every physical site strictly without promoting weak evidence.
  const sites = [...siteMap.values()]
    .map((site) => {
      // Deterministic sort of witness arrays
      site.semanticCallWitnesses.sort((a, b) => ordinalCompare(a.factId, b.factId));
      site.semanticMethodWitnesses.sort((a, b) => ordinalCompare(a.factId, b.factId));
      site.syntaxCallWitnesses.sort((a, b) => ordinalCompare(a.factId, b.factId));
      site.syntaxInvocationWitnesses.sort((a, b) => ordinalCompare(a.factId, b.factId));
      site.unresolvedWitnesses.sort((a, b) => ordinalCompare(a.factId, b.factId));

      // Strict Tier1 requirement: CallEdge(SemanticMethodInvocation) AND matching MethodInvoked target
      let classification;
      let displayTarget;
      let targetAssembly = null;
      let candidateName =
        site.syntaxInvocationWitnesses[0]?.invocationName ||
        site.syntaxCallWitnesses[0]?.calleeName ||
        null;

      const matchedSemanticEdge = site.semanticCallWitnesses[0] || null;
      const matchedMethodWitness = matchedSemanticEdge
        ? site.semanticMethodWitnesses.find((m) => m.targetSymbol === matchedSemanticEdge.calleeSymbol) || null
        : null;

      if (matchedSemanticEdge && matchedMethodWitness && matchedSemanticEdge.calleeSymbol) {
        classification = 'Tier1Semantic';
        displayTarget = matchedSemanticEdge.calleeSymbol;
        targetAssembly =
          matchedSemanticEdge.calleeAssemblyName || matchedMethodWitness.calleeAssemblyName || null;
      } else if (site.unresolvedWitnesses.length > 0) {
        classification = 'Tier4Unknown';
        displayTarget = candidateName ? `unresolved:${candidateName}` : 'unresolved:<unknown>';
      } else if (site.syntaxCallWitnesses.length > 0 || site.syntaxInvocationWitnesses.length > 0) {
        classification = 'Tier3SyntaxOrTextual';
        displayTarget = candidateName || '<unnamed-candidate>';
      } else {
        // Semantic CallEdge lacking matching MethodInvoked witness -> refuse Tier1 promotion!
        classification = 'Tier4Unknown';
        displayTarget = 'unresolved:<incomplete-semantic-witness>';
      }

      return {
        ...site,
        classification,
        displayTarget,
        targetAssembly,
        candidateName,
      };
    })
    .sort(
      (a, b) =>
        a.startLine - b.startLine ||
        (a.startUtf16 ?? -1) - (b.startUtf16 ?? -1) ||
        ordinalCompare(a.occurrenceId, b.occurrenceId) ||
        ordinalCompare(a.siteKey, b.siteKey),
    );

  // 5. Group physical sites into bounded target nodes (one target node per distinct target/category).
  // - Tier1Semantic: one target per exact calleeSymbol
  // - Tier3SyntaxOrTextual: one target per (siteKind, candidateName)
  // - Tier4Unknown (site-level InvocationUnresolved): grouped into one explicit Unresolved Invocations
  //   boundary summary node (so unresolved sites NEVER invent fake concrete targets!)
  const targetGroups = new Map();
  for (const site of sites) {
    let groupKey;
    let groupKind;
    let targetSymbol;
    let labelHint;
    if (site.classification === 'Tier1Semantic') {
      groupKey = `T1|${site.displayTarget}`;
      groupKind = 'semantic-target';
      targetSymbol = site.displayTarget;
      labelHint = site.displayTarget;
    } else if (site.classification === 'Tier3SyntaxOrTextual') {
      groupKey = `T3|${site.siteKind}|${site.displayTarget}`;
      groupKind = site.siteKind === 'object-creation' ? 'syntax-object-creation' : 'syntax-candidate';
      targetSymbol = site.displayTarget;
      labelHint = site.displayTarget;
    } else {
      groupKey = 'T4|unresolved-invocations';
      groupKind = 'unresolved-invocations';
      targetSymbol = null;
      labelHint = 'Unresolved invocations';
    }

    let group = targetGroups.get(groupKey);
    if (!group) {
      group = {
        groupKey,
        classification: site.classification,
        groupKind,
        targetSymbol,
        labelHint,
        targetAssembly: site.targetAssembly,
        sites: [],
        candidateNames: new Set(),
      };
      targetGroups.set(groupKey, group);
    }
    group.sites.push(site);
    if (site.candidateName) group.candidateNames.add(site.candidateName);
  }

  const tierRank = {
    Tier1Semantic: 1,
    Tier2Structural: 2,
    Tier3SyntaxOrTextual: 3,
    Tier4Unknown: 4,
  };

  const allGroups = [...targetGroups.values()]
    .map((g) => ({
      ...g,
      candidateNames: [...g.candidateNames].sort(ordinalCompare),
      siteCount: g.sites.length,
    }))
    .sort(
      (a, b) =>
        (tierRank[a.classification] || 9) - (tierRank[b.classification] || 9) ||
        b.siteCount - a.siteCount ||
        ordinalCompare(a.groupKey, b.groupKey),
    );

  // 6. Apply deterministic component & connection caps while guaranteeing representation of
  // each present epistemic tier when cap >= 4 so unknowns/candidates are never silently pushed off.
  const maxTargetNodes = Math.min(maxComponents - 1, maxConnections);
  const selectedGroups = [];
  const selectedKeys = new Set();

  if (allGroups.length <= maxTargetNodes) {
    for (const g of allGroups) {
      selectedGroups.push(g);
      selectedKeys.add(g.groupKey);
    }
  } else {
    // First reserve 1 slot for each present epistemic category (in deterministic order)
    for (const tier of ['Tier1Semantic', 'Tier3SyntaxOrTextual', 'Tier4Unknown']) {
      if (selectedGroups.length >= maxTargetNodes) break;
      const firstOfTier = allGroups.find((g) => g.classification === tier && !selectedKeys.has(g.groupKey));
      if (firstOfTier) {
        selectedGroups.push(firstOfTier);
        selectedKeys.add(firstOfTier.groupKey);
      }
    }
    // Fill remaining slots in canonical rank order
    for (const g of allGroups) {
      if (selectedGroups.length >= maxTargetNodes) break;
      if (!selectedKeys.has(g.groupKey)) {
        selectedGroups.push(g);
        selectedKeys.add(g.groupKey);
      }
    }
    // Re-sort selectedGroups canonically
    selectedGroups.sort(
      (a, b) =>
        (tierRank[a.classification] || 9) - (tierRank[b.classification] || 9) ||
        b.siteCount - a.siteCount ||
        ordinalCompare(a.groupKey, b.groupKey),
    );
  }

  const omittedGroups = allGroups.filter((g) => !selectedKeys.has(g.groupKey));

  const siteCounts = {
    total: sites.length,
    tier1Semantic: sites.filter((s) => s.classification === 'Tier1Semantic').length,
    tier3SyntaxOnly: sites.filter((s) => s.classification === 'Tier3SyntaxOrTextual').length,
    tier4Unresolved: sites.filter((s) => s.classification === 'Tier4Unknown').length,
  };

  return {
    manifest: evidence.manifest,
    fixtureDigest: evidence.fixtureDigest,
    selectionParams: {
      caller: callerQuery,
      project: projectFilter,
      maxComponents,
      maxConnections,
      hops: 1,
    },
    caller: {
      symbol: callerQuery,
      simpleName: callerSimpleName,
      projectPath: callerProject,
      assemblyName: callerAssembly,
      filePath: callerFile,
      startLine: callerSpan.startLine,
      endLine: callerSpan.endLine,
      declarationFactId: callerDeclFactId,
      spanProvenance,
    },
    projectCoverage,
    scopeGaps,
    siteCounts,
    sites,
    selectedGroups,
    omittedGroups,
  };
}
