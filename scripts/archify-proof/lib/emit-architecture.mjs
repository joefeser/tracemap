import {
  assertNoMachineLocalLeaks,
  canonicalJson,
  normalizePortableHtmlPath,
  ordinalCompare,
  sha256Hex,
  splitTopLevel,
} from './strict-json.mjs';

export const NON_AUTHORITY_NOTICE =
  'Derived static visualization projection only. TraceMap canonical facts and reducers remain authoritative. Rendering establishes neither static correctness, runtime dispatch, execution, nor migration authority.';

function stripGlobalPrefix(symbol) {
  return String(symbol || '').replace(/global::/g, '');
}

function formatTargetLabelAndType(symbol, maxLabelLen = 30) {
  const clean = stripGlobalPrefix(symbol);
  let depthAngle = 0;
  let parenIdx = -1;
  for (let i = 0; i < clean.length; i += 1) {
    const ch = clean[i];
    if (ch === '<') depthAngle += 1;
    else if (ch === '>') depthAngle = Math.max(0, depthAngle - 1);
    else if (ch === '(' && depthAngle === 0) {
      parenIdx = i;
      break;
    }
  }
  const head = parenIdx >= 0 ? clean.slice(0, parenIdx) : clean;
  const paramsRaw = parenIdx >= 0 ? clean.slice(parenIdx + 1, clean.lastIndexOf(')')) : '';
  const parts = splitTopLevel(head, '.');
  const methodName = parts[parts.length - 1] || head;
  const ownerRaw = parts.length >= 2 ? parts[parts.length - 2] : '';
  const ownerType = ownerRaw.replace(/(?:[A-Za-z_][A-Za-z0-9_]*\.)+([A-Za-z_][A-Za-z0-9_]*)/g, '$1');

  let shortParams = '';
  let paramCount = 0;
  if (paramsRaw.trim().length > 0) {
    // Split top-level comma-separated parameters (respecting generic <...>)
    const params = [];
    let depth = 0;
    let cur = '';
    for (const ch of paramsRaw) {
      if (ch === '<') depth += 1;
      else if (ch === '>') depth = Math.max(0, depth - 1);
      if (ch === ',' && depth === 0) {
        params.push(cur);
        cur = '';
      } else {
        cur += ch;
      }
    }
    if (cur.trim()) params.push(cur);
    paramCount = params.length;
    const types = params.map((param) => {
      const trimmed = param.trim().replace(/\s*=.*$/, '');
      const tokens = trimmed.split(/\s+/);
      const typeToken = tokens.length >= 2 ? tokens.slice(0, -1).join(' ') : tokens[0];
      return typeToken.replace(/(?:[A-Za-z_][A-Za-z0-9_]*\.)+([A-Za-z_][A-Za-z0-9_]*)/g, '$1');
    });
    shortParams = types.join(', ');
  }

  let label = parenIdx >= 0 ? `${methodName}(${shortParams})` : methodName;
  if (label.length > maxLabelLen && paramCount > 0) {
    label = `${methodName}(${paramCount}p)`;
  }
  if (label.length > maxLabelLen) {
    label = `${label.slice(0, maxLabelLen - 1)}…`;
  }
  return { label, ownerType };
}

function shortenMethodLabel(symbol, maxLen = 30) {
  const { label, ownerType } = formatTargetLabelAndType(symbol, maxLen);
  const combined = ownerType ? `${ownerType}.${label}` : label;
  return combined.length <= maxLen ? combined : label;
}

function formatLines(sites) {
  const lines = [...new Set(sites.map((s) => s.startLine))].sort((a, b) => a - b);
  if (lines.length === 0) return 'L?';
  if (lines.length <= 3) return lines.map((l) => `L${l}`).join(',');
  return `L${lines[0]}..L${lines[lines.length - 1]}`;
}

function collectGroupWitnesses(group) {
  const factIds = new Set();
  const ruleIds = new Set();
  const tiers = new Set();
  const occurrenceIds = new Set();
  const extractorVersions = new Set();
  const lines = new Set();

  for (const site of group.sites) {
    lines.add(site.startLine);
    if (site.occurrenceId) occurrenceIds.add(site.occurrenceId);
    for (const w of [
      ...site.semanticCallWitnesses,
      ...site.semanticMethodWitnesses,
      ...site.syntaxCallWitnesses,
      ...site.syntaxInvocationWitnesses,
      ...site.unresolvedWitnesses,
    ]) {
      factIds.add(w.factId);
      ruleIds.add(w.ruleId);
      tiers.add(w.evidenceTier);
      extractorVersions.add(`${w.extractorId}/${w.extractorVersion}`);
    }
  }

  return {
    factIds: [...factIds].sort(ordinalCompare),
    ruleIds: [...ruleIds].sort(ordinalCompare),
    evidenceTiers: [...tiers].sort(ordinalCompare),
    occurrenceIds: [...occurrenceIds].sort(ordinalCompare),
    extractorVersions: [...extractorVersions].sort(ordinalCompare),
    lines: [...lines].sort((a, b) => a - b),
  };
}

function truncateExplanation(text, maxLen = 1180) {
  if (text.length <= maxLen) return text;
  return `${text.slice(0, maxLen - 15)} ...[truncated]`;
}

/**
 * Emits:
 * - architectureIr: strict Archify Architecture v1 JSON (layout: auto, quality_profile: showcase)
 * - evidenceLedger: companion provenance-bearing ledger mapping every diagram element to TraceMap facts
 * - provenanceBundle: canonical envelope holding closed IR payload + generator/input/IR digests
 */
export function emitArchitectureAndLedger(projection, options = {}) {
  const generatorSha256 = options.generatorSha256;
  const generatorVersion = options.generatorVersion || 'tracemap-archify-proof1/0.1.0';
  const portableOutput = normalizePortableHtmlPath(
    options.portableOutput ?? 'reports/call-neighborhood.html',
    'portableOutput',
  );
  const qualityProfile = options.qualityProfile || 'showcase';
  const trustedFixtureDigestVerified = Boolean(options.trustedFixtureDigestVerified);

  if (!generatorSha256 || !/^[0-9a-f]{64}$/.test(generatorSha256)) {
    throw new Error('emitArchitectureAndLedger requires a 64-char hex generatorSha256.');
  }

  const { manifest, caller, projectCoverage, scopeGaps, siteCounts, sites, selectedGroups, omittedGroups } = projection;
  const callerProjCoverage =
    projectCoverage.find((c) => c.projectPath === caller.projectPath) || projectCoverage[0] || null;

  const isPartial =
    manifest.buildStatus !== 'Succeeded' ||
    manifest.analysisLevel !== 'Level1SemanticAnalysis' ||
    manifest.knownGaps.length > 0 ||
    projectCoverage.some((c) => c.load !== 'loaded');

  const coverageBanner = isPartial
    ? `PARTIAL (${manifest.analysisLevel}; build: ${manifest.buildStatus})`
    : `LOADED (${manifest.analysisLevel}; build: ${manifest.buildStatus})`;

  // 1. Build components (using icon: "none" and hidden role legend so Archify's system-role
  //    component types never misrepresent static code symbols or unknowns as runtime services).
  const components = [];
  const componentLedger = [];

  const callerShort = shortenMethodLabel(caller.symbol, 34);
  const callerSublabel = `${caller.assemblyName || caller.projectPath || 'unknown'} · L${caller.startLine}-${caller.endLine}`;
  const callerExplanation = truncateExplanation(
    [
      `Caller: ${stripGlobalPrefix(caller.symbol)}`,
      `Project: ${caller.projectPath || '<projectless>'} | File: ${caller.filePath}:${caller.startLine}-${caller.endLine} (${caller.spanProvenance})`,
      `Physical sites in caller: ${siteCounts.total} total (${siteCounts.tier1Semantic} T1 selected, ${siteCounts.tier3SyntaxOnly} T3 syntax-only, ${siteCounts.tier4Unresolved} T4 unresolved).`,
      `Scan: ${manifest.repoName} @ ${manifest.commitSha.slice(0, 12)} | ${coverageBanner}.`,
      NON_AUTHORITY_NOTICE,
    ].join(' '),
  );

  components.push({
    id: 'caller',
    type: 'backend',
    icon: 'none',
    label: callerShort,
    sublabel: callerSublabel.length <= 44 ? callerSublabel : `${caller.assemblyName || 'caller'} · L${caller.startLine}-${caller.endLine}`,
    tag: isPartial ? 'CALLER · PARTIAL' : 'CALLER · LOADED',
    emphasis: true,
    explanation: callerExplanation,
  });

  componentLedger.push({
    id: 'caller',
    role: 'caller',
    symbol: caller.symbol,
    projectPath: caller.projectPath,
    assemblyName: caller.assemblyName,
    filePath: caller.filePath,
    startLine: caller.startLine,
    endLine: caller.endLine,
    declarationFactId: caller.declarationFactId,
    spanProvenance: caller.spanProvenance,
  });

  const connections = [];
  const connectionLedger = [];
  const ledgerKeyCardItems = [];

  let t1Idx = 0;
  let t3Idx = 0;
  let t4Idx = 0;
  let edgeIdx = 0;

  for (const group of selectedGroups) {
    edgeIdx += 1;
    const edgeKey = `E${edgeIdx}`;
    const edgeId = `e${edgeIdx}`;
    const witnesses = collectGroupWitnesses(group);
    const lineSummary = formatLines(group.sites);

    let compId;
    let compType;
    let compLabel;
    let compSublabel;
    let compTag;
    let edgeVariant;
    let edgeLabel;
    let compExplanation;

    if (group.classification === 'Tier1Semantic') {
      t1Idx += 1;
      compId = `t1_${t1Idx}`;
      compType = 'backend';
      const formatted = formatTargetLabelAndType(group.targetSymbol, 30);
      compLabel = formatted.label;
      const asm = group.targetAssembly || 'assembly-unknown';
      const ownerPrefix = formatted.ownerType ? `${formatted.ownerType} · ` : '';
      const siteSuffix = `${group.siteCount} site${group.siteCount === 1 ? '' : 's'}`;
      const subWithAsm = `${ownerPrefix}${asm} · ${siteSuffix}`;
      compSublabel = subWithAsm.length <= 38 ? subWithAsm : `${ownerPrefix}${siteSuffix}`;
      compTag = 'T1 SELECTED';
      edgeVariant = 'emphasis';
      edgeLabel = `${edgeKey} [T1] ${group.siteCount === 1 ? 'selected' : `selected ×${group.siteCount}`}`;
      compExplanation = truncateExplanation(
        [
          `Compiler-selected target (Tier1Semantic): ${stripGlobalPrefix(group.targetSymbol)}`,
          `Assembly: ${asm} | Sites: ${group.siteCount} (${lineSummary})`,
          `Occurrences: ${witnesses.occurrenceIds.join(', ') || 'none'}`,
          `Rules: ${witnesses.ruleIds.join(', ')}`,
          `Witness fact IDs: ${witnesses.factIds.slice(0, 8).join(', ')}${witnesses.factIds.length > 8 ? ` (+${witnesses.factIds.length - 8} more)` : ''}`,
          `Static Roslyn selection in recorded project context; does not establish runtime dispatch or execution.`,
        ].join(' '),
      );
      ledgerKeyCardItems.push(
        `${edgeKey} [T1 selected, ${lineSummary}]: ${stripGlobalPrefix(group.targetSymbol)} (${asm}; ${group.siteCount} site${group.siteCount === 1 ? '' : 's'})`,
      );
    } else if (group.classification === 'Tier3SyntaxOrTextual') {
      t3Idx += 1;
      compId = `t3_${t3Idx}`;
      compType = 'messagebus';
      const compactHint = String(group.labelHint || '').replace(/,\s+/g, ',');
      const rawName = group.groupKind === 'syntax-object-creation' ? compactHint : compactHint;
      compLabel = rawName.length <= 30 ? rawName : `${rawName.slice(0, 29)}…`;
      compSublabel =
        group.groupKind === 'syntax-object-creation'
          ? `syntax new · ${group.siteCount} site${group.siteCount === 1 ? '' : 's'}`
          : `syntax name · ${group.siteCount} site${group.siteCount === 1 ? '' : 's'}`;
      compTag = 'T3 CANDIDATE';
      edgeVariant = 'dashed';
      edgeLabel = `${edgeKey} [T3] ${group.siteCount === 1 ? 'candidate' : `candidate ×${group.siteCount}`}`;
      compExplanation = truncateExplanation(
        [
          `Syntax candidate (Tier3SyntaxOrTextual, NOT compiler-selected): ${rawName}`,
          `Kind: ${group.groupKind} | Sites: ${group.siteCount} (${lineSummary})`,
          `Rules: ${witnesses.ruleIds.join(', ')}`,
          `Witness fact IDs: ${witnesses.factIds.slice(0, 8).join(', ')}`,
          `Limitation: Syntax-only name observation; no Roslyn semantic target signature was established.`,
        ].join(' '),
      );
      ledgerKeyCardItems.push(
        `${edgeKey} [T3 syntax candidate, ${lineSummary}]: ${rawName} (name only; no semantic binding)`,
      );
    } else {
      t4Idx += 1;
      compId = `t4_${t4Idx}`;
      // Deliberately use "security" tint with icon:"none" and hidden role legend (NEVER "external")
      // so unresolved invocation counts are never misread as a resolved external dependency.
      compType = 'security';
      compLabel = `Unresolved Calls (${group.siteCount})`;
      const namesPreview =
        group.candidateNames.length > 0
          ? `names: ${group.candidateNames.slice(0, 3).join(', ')}${group.candidateNames.length > 3 ? ', …' : ''}`
          : 'no Roslyn method symbol';
      compSublabel = namesPreview.length <= 40 ? namesPreview : `${namesPreview.slice(0, 39)}…`;
      compTag = 'T4 UNRESOLVED';
      edgeVariant = 'dashed';
      edgeLabel = `${edgeKey} [T4] unresolved ×${group.siteCount}`;
      compExplanation = truncateExplanation(
        [
          `Unresolved invocation sites (Tier4Unknown): ${group.siteCount} site(s) at ${lineSummary}.`,
          `Co-located syntax candidate names (unverified): ${group.candidateNames.join(', ') || 'none'}.`,
          `Occurrences: ${witnesses.occurrenceIds.join(', ') || 'none'}`,
          `Rules: ${witnesses.ruleIds.join(', ')}`,
          `Limitation: Roslyn reported no resolved method symbol (InvocationUnresolved). No target signature or assembly is invented.`,
        ].join(' '),
      );
      ledgerKeyCardItems.push(
        `${edgeKey} [T4 unresolved, ${lineSummary}]: ${group.siteCount} InvocationUnresolved site(s); syntax names: ${group.candidateNames.join(', ') || 'none'}`,
      );
    }

    components.push({
      id: compId,
      type: compType,
      icon: 'none',
      label: compLabel,
      sublabel: compSublabel,
      tag: compTag,
      explanation: compExplanation,
    });

    connections.push({
      id: edgeId,
      from: 'caller',
      to: compId,
      label: edgeLabel,
      variant: edgeVariant,
    });

    componentLedger.push({
      id: compId,
      role: group.groupKind,
      classification: group.classification,
      targetSymbol: group.targetSymbol,
      targetAssembly: group.targetAssembly,
      candidateNames: group.candidateNames,
      siteCount: group.siteCount,
      ...witnesses,
    });

    connectionLedger.push({
      id: edgeId,
      key: edgeKey,
      from: 'caller',
      to: compId,
      classification: group.classification,
      edgeLabel,
      variant: edgeVariant,
      siteCount: group.siteCount,
      ...witnesses,
    });
  }

  // 2. Build bottom cards (Coverage & Scope, Evidence Tiers & Non-Authority, Omissions, Ledger Key Index)
  const coverageItems = [
    `Repo: ${manifest.repoName} @ ${manifest.commitSha} (scanner: ${manifest.scannerVersion})`,
    `Status: ${coverageBanner}`,
  ];
  if (callerProjCoverage) {
    coverageItems.push(
      `Caller project (${callerProjCoverage.projectPath}): load=${callerProjCoverage.load}, tfm=${callerProjCoverage.targetFramework}, config=${callerProjCoverage.configuration}, eligible=${callerProjCoverage.eligible}, analyzed=${callerProjCoverage.analyzed}`,
    );
    coverageItems.push(
      `Project site totals: syntax=${callerProjCoverage.syntaxSites}, semantic=${callerProjCoverage.semanticSites}, unresolved=${callerProjCoverage.unknownSites}, unassessed=${callerProjCoverage.unassessed} (diag=${callerProjCoverage.diagnostic}; workspace=${callerProjCoverage.workspaceDiagnostic})`,
    );
  }
  if (manifest.knownGaps.length > 0) {
    coverageItems.push(
      `Scan-level known gaps (${manifest.knownGaps.length}): scope-level diagnostics apply to project/workspace scope, not proven per-site causes.`,
    );
  }

  const omissionItems = [
    `Caps: maxComponents=${projection.selectionParams.maxComponents}, maxConnections=${projection.selectionParams.maxConnections} (1-hop from caller).`,
    `Displayed: ${components.length} components (${selectedGroups.length} target groups), ${connections.length} connections covering ${selectedGroups.reduce((sum, g) => sum + g.siteCount, 0)} of ${siteCounts.total} physical sites.`,
    omittedGroups.length === 0
      ? 'Omitted target groups: 0 (all caller sites represented).'
      : `Omitted target groups: ${omittedGroups.length} (${omittedGroups.reduce((sum, g) => sum + g.siteCount, 0)} sites omitted; see evidence-ledger.json omissions).`,
  ];

  const cards = [
    {
      dot: isPartial ? 'amber' : 'emerald',
      title: isPartial ? 'Partial Coverage & Scope Limits' : 'Scan Coverage & Scope',
      items: coverageItems,
    },
    {
      dot: 'cyan',
      title: 'Evidence Tiers & Non-Authority',
      items: [
        '[T1] solid emphasized: Roslyn compiler-selected target (CallEdge + MethodInvoked witnesses).',
        '[T3] dashed: Syntax-only candidate name (no semantic binding).',
        '[T4] dashed: InvocationUnresolved (no Roslyn method symbol; no target invented).',
        NON_AUTHORITY_NOTICE,
      ],
    },
    {
      dot: omittedGroups.length > 0 ? 'orange' : 'slate',
      title: 'Selection Caps & Omissions',
      items: omissionItems,
    },
    {
      dot: 'violet',
      title: 'Ledger Key Index (E1..En)',
      items: ledgerKeyCardItems,
    },
  ];

  // 3. Assemble strict Archify Architecture v1 IR
  const architectureIr = {
    schema_version: 1,
    diagram_type: 'architecture',
    meta: {
      title: `${callerShort} · 1-Hop Static Call Neighborhood`,
      output: portableOutput,
      quality_profile: qualityProfile,
      feedback_links: false,
      legend: {
        mode: 'hidden',
      },
    },
    layout: {
      mode: 'auto',
    },
    components,
    connections,
    cards,
  };

  // Canonical ordinal-sorted pretty JSON (matches JSON.stringify(parsed, null, 2) + '\n')
  const architectureIrText = canonicalJson(architectureIr, { pretty: true });
  assertNoMachineLocalLeaks(architectureIrText, 'architectureIr');
  const architectureIrSha256 = sha256Hex(architectureIrText);
  const architectureIrBytes = Buffer.byteLength(architectureIrText, 'utf8');

  // 4. Compute boundedInputSha256 over the privacy-projected bounded input + selection parameters
  const boundedInputProjection = {
    manifest: {
      scanId: manifest.scanId,
      repoName: manifest.repoName,
      commitSha: manifest.commitSha,
      scannerVersion: manifest.scannerVersion,
      analysisLevel: manifest.analysisLevel,
      buildStatus: manifest.buildStatus,
      projects: manifest.projects,
      knownGaps: manifest.knownGaps,
      sourceSnapshotDigest: manifest.sourceSnapshotDigest,
    },
    selectionParams: projection.selectionParams,
    caller,
    projectCoverage,
    scopeGaps,
    sites,
  };
  const boundedInputSha256 = sha256Hex(canonicalJson(boundedInputProjection));

  // 5. Build companion evidence ledger
  const evidenceLedger = {
    schemaVersion: 'tracemap-archify-ledger/1',
    nonAuthorityNotice: NON_AUTHORITY_NOTICE,
    generator: {
      name: 'tracemap-archify-proof1',
      version: generatorVersion,
      sha256: generatorSha256,
    },
    boundedInput: {
      sha256: boundedInputSha256,
      trustedFixtureDigestVerified,
      scanId: manifest.scanId,
      repoName: manifest.repoName,
      commitSha: manifest.commitSha,
      scannerVersion: manifest.scannerVersion,
      analysisLevel: manifest.analysisLevel,
      buildStatus: manifest.buildStatus,
      sourceSnapshotDigest: manifest.sourceSnapshotDigest,
      knownGaps: manifest.knownGaps,
      selectionParams: projection.selectionParams,
    },
    architectureIr: {
      schemaVersion: 1,
      diagramType: 'architecture',
      qualityProfile,
      portableOutput,
      sha256: architectureIrSha256,
      bytes: architectureIrBytes,
    },
    caller,
    projectCoverage,
    scopeGaps,
    siteCounts,
    sites,
    elements: {
      components: componentLedger,
      connections: connectionLedger,
    },
    omissions: {
      cappedComponents: projection.selectionParams.maxComponents,
      cappedConnections: projection.selectionParams.maxConnections,
      omittedTargetCount: omittedGroups.length,
      omittedSiteCount: omittedGroups.reduce((sum, g) => sum + g.siteCount, 0),
      omittedTargets: omittedGroups.map((g) => ({
        groupKey: g.groupKey,
        classification: g.classification,
        groupKind: g.groupKind,
        targetSymbol: g.targetSymbol,
        targetAssembly: g.targetAssembly,
        candidateNames: g.candidateNames,
        siteCount: g.siteCount,
        ...collectGroupWitnesses(g),
      })),
    },
  };

  const evidenceLedgerText = canonicalJson(evidenceLedger, { pretty: true });
  assertNoMachineLocalLeaks(evidenceLedgerText, 'evidenceLedger');
  const evidenceLedgerSha256 = sha256Hex(evidenceLedgerText);

  // 6. Provenance-bearing bundle enclosing the closed IR payload
  const provenanceBundle = {
    schemaVersion: 'tracemap-archify-bundle/1',
    nonAuthorityNotice: NON_AUTHORITY_NOTICE,
    generatorSha256,
    boundedInputSha256,
    evidenceLedgerSha256,
    architectureIrSha256,
    architectureIr,
  };
  const provenanceBundleText = canonicalJson(provenanceBundle, { pretty: true });
  assertNoMachineLocalLeaks(provenanceBundleText, 'provenanceBundle');
  const provenanceBundleSha256 = sha256Hex(provenanceBundleText);

  return {
    architectureIr,
    architectureIrText,
    architectureIrSha256,
    evidenceLedger,
    evidenceLedgerText,
    evidenceLedgerSha256,
    provenanceBundle,
    provenanceBundleText,
    provenanceBundleSha256,
    boundedInputSha256,
  };
}
