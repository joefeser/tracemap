import fs from 'node:fs';
import path from 'node:path';
import {
  assertSafeNonNegativeInt,
  assertSafePositiveInt,
  decodeStrictUtf8,
  normalizeSafeRelativePath,
  ordinalCompare,
  parseStrictJson,
  sha256Hex,
} from './strict-json.mjs';

export const DEFAULT_WEBFORMS_BUDGETS = Object.freeze({
  maxPacketBytes: 32 * 1024 * 1024,
});

const ALLOWED_TIERS = new Set([
  'Tier1Semantic',
  'Tier2Structural',
  'Tier3SyntaxOrTextual',
  'Tier4Unknown',
]);

function assertNonEmptyString(value, label) {
  if (typeof value !== 'string' || value.trim().length === 0) {
    throw new Error(`${label}: expected non-empty string.`);
  }
  return value;
}

function assertArray(value, label) {
  if (!Array.isArray(value)) {
    throw new Error(`${label}: expected array.`);
  }
  return value;
}

function assertAllowedTier(value, label) {
  if (!ALLOWED_TIERS.has(value)) {
    throw new Error(`${label}: unknown evidence tier ${JSON.stringify(value)}.`);
  }
  return value;
}

function assertOptionalBoolean(value, label, defaultValue) {
  if (value === undefined) return defaultValue;
  if (typeof value !== 'boolean') {
    throw new Error(`${label}: expected JSON boolean, got ${value === null ? 'null' : typeof value}.`);
  }
  return value;
}

function validateEvidenceRecord(raw, label) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    throw new Error(`${label}: expected evidence object.`);
  }
  const factId = assertNonEmptyString(raw.factId, `${label}.factId`);
  const ruleId = assertNonEmptyString(raw.ruleId, `${label}.ruleId`);
  const evidenceTier = assertAllowedTier(raw.evidenceTier, `${label}.evidenceTier`);
  const coverageLabel = typeof raw.coverageLabel === 'string' ? raw.coverageLabel : 'unknown';
  const commitSha = assertNonEmptyString(raw.commitSha, `${label}.commitSha`);
  const filePath = normalizeSafeRelativePath(raw.filePath, `${label}.filePath`, { allowNull: true });
  const startLine =
    raw.startLine != null ? assertSafeNonNegativeInt(raw.startLine, `${label}.startLine`) : null;
  const endLine =
    raw.endLine != null ? assertSafeNonNegativeInt(raw.endLine, `${label}.endLine`) : null;
  if (startLine != null && endLine != null && endLine < startLine) {
    throw new Error(`${label}: endLine (${endLine}) < startLine (${startLine}).`);
  }
  const extractorId = assertNonEmptyString(raw.extractorId, `${label}.extractorId`);
  const extractorVersion = assertNonEmptyString(raw.extractorVersion, `${label}.extractorVersion`);
  const supportingFactIds = Array.isArray(raw.supportingFactIds)
    ? raw.supportingFactIds.map((id, i) => assertNonEmptyString(id, `${label}.supportingFactIds[${i}]`)).sort(ordinalCompare)
    : [];
  const limitations = Array.isArray(raw.limitations)
    ? raw.limitations.filter((x) => typeof x === 'string')
    : [];
  return {
    factId,
    ruleId,
    evidenceTier,
    coverageLabel,
    commitSha,
    filePath,
    startLine,
    endLine,
    extractorId,
    extractorVersion,
    supportingFactIds,
    limitations,
  };
}

function projectSafeMetadata(raw, label) {
  if (raw == null) return {};
  if (typeof raw !== 'object' || Array.isArray(raw)) {
    throw new Error(`${label}: safeMetadata must be an object.`);
  }
  const out = {};
  for (const key of Object.keys(raw).sort(ordinalCompare)) {
    const val = raw[key];
    if (val == null) continue;
    if (typeof val !== 'string' && typeof val !== 'number' && typeof val !== 'boolean') continue;
    const str = String(val);
    if (
      (key === 'endpointDeclarationFile' || key === 'declarationFile') &&
      str !== 'not-applicable' &&
      str !== 'unresolved'
    ) {
      out[key] = normalizeSafeRelativePath(str, `${label}.${key}`);
    } else {
      out[key] = str;
    }
  }
  return out;
}

/**
 * Loads and strictly validates a local-only TraceMap webforms-modernization-packet.v1
 * JSON artifact (`webforms-modernization.json`).
 *
 * Enforces:
 * - RFC 8259 duplicate-key rejection & fatal UTF-8 decoding
 * - schemaVersion === 'webforms-modernization-packet.v1'
 * - claimLevel === 'local-only' (fails closed on non-local packets)
 * - required array containers present (never silently defaulted to [])
 * - safe relative paths across all surfaces, behaviors, event chains, boundaries, and gaps
 */
export function loadWebFormsPacketEvidence(packetJsonPath, options = {}) {
  const budgets = { ...DEFAULT_WEBFORMS_BUDGETS, ...(options.budgets || {}) };
  const resolved = path.resolve(packetJsonPath);
  if (!fs.existsSync(resolved)) {
    throw new Error(`Web Forms modernization packet not found: ${resolved}`);
  }
  const stat = fs.statSync(resolved);
  if (stat.size > budgets.maxPacketBytes) {
    throw new Error(`webforms-modernization.json exceeds byte budget (${stat.size} > ${budgets.maxPacketBytes}).`);
  }
  const bytes = fs.readFileSync(resolved);
  const fixtureDigest = sha256Hex(bytes);

  if (options.expectedFixtureDigest && fixtureDigest !== options.expectedFixtureDigest) {
    throw new Error(
      `Web Forms packet digest mismatch: expected ${options.expectedFixtureDigest}, got ${fixtureDigest}. Refusing altered input.`,
    );
  }

  const raw = parseStrictJson(
    decodeStrictUtf8(bytes, 'webforms-modernization.json'),
    'webforms-modernization.json',
  );
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    throw new Error('webforms-modernization.json: expected JSON object.');
  }

  if (raw.schemaVersion !== 'webforms-modernization-packet.v1') {
    throw new Error(
      `webforms-modernization.json: unsupported schemaVersion ${JSON.stringify(raw.schemaVersion)}.`,
    );
  }
  if (raw.claimLevel !== 'local-only') {
    throw new Error(
      `webforms-modernization.json: expected claimLevel "local-only", got ${JSON.stringify(raw.claimLevel)}.`,
    );
  }

  const packetId = assertNonEmptyString(raw.packetId, 'webforms-modernization.json.packetId');
  const ruleId = assertNonEmptyString(raw.ruleId, 'webforms-modernization.json.ruleId');
  const coverage = assertNonEmptyString(raw.coverage, 'webforms-modernization.json.coverage');

  const rawSources = assertArray(raw.sources, 'webforms-modernization.json.sources');
  if (rawSources.length === 0) {
    throw new Error('webforms-modernization.json.sources: expected at least one scan source.');
  }
  const sources = rawSources.map((src, i) => {
    const label = `webforms-modernization.json.sources[${i}]`;
    return {
      sourceId: assertNonEmptyString(src.sourceId, `${label}.sourceId`),
      repositoryId: assertNonEmptyString(src.repositoryId, `${label}.repositoryId`),
      scanId: assertNonEmptyString(src.scanId, `${label}.scanId`),
      commitSha: assertNonEmptyString(src.commitSha, `${label}.commitSha`),
      analysisLevel: assertNonEmptyString(src.analysisLevel, `${label}.analysisLevel`),
      buildStatus: assertNonEmptyString(src.buildStatus, `${label}.buildStatus`),
    };
  });

  if (!raw.summary || typeof raw.summary !== 'object' || Array.isArray(raw.summary)) {
    throw new Error('webforms-modernization.json.summary: expected object.');
  }
  const summary = {
    projectCount: assertSafeNonNegativeInt(raw.summary.projectCount, 'summary.projectCount'),
    surfaceCount: assertSafeNonNegativeInt(raw.summary.surfaceCount, 'summary.surfaceCount'),
    eventChainCount: assertSafeNonNegativeInt(raw.summary.eventChainCount, 'summary.eventChainCount'),
    downstreamBoundaryCount: assertSafeNonNegativeInt(raw.summary.downstreamBoundaryCount, 'summary.downstreamBoundaryCount'),
    identityStateCount: assertSafeNonNegativeInt(raw.summary.identityStateCount, 'summary.identityStateCount'),
    batchDataMovementCount: assertSafeNonNegativeInt(raw.summary.batchDataMovementCount, 'summary.batchDataMovementCount'),
    structuralSliceCandidateCount: assertSafeNonNegativeInt(raw.summary.structuralSliceCandidateCount, 'summary.structuralSliceCandidateCount'),
    gapCount: assertSafeNonNegativeInt(raw.summary.gapCount, 'summary.gapCount'),
    clientBehaviorCount: assertSafeNonNegativeInt(raw.summary.clientBehaviorCount, 'summary.clientBehaviorCount'),
    serverBehaviorCount: assertSafeNonNegativeInt(raw.summary.serverBehaviorCount, 'summary.serverBehaviorCount'),
    truncated: assertOptionalBoolean(raw.summary.truncated, 'summary.truncated', null),
    truncationReasons: assertArray(raw.summary.truncationReasons, 'summary.truncationReasons').map(String),
    coverageReductionReasons: assertArray(
      raw.summary.coverageReductionReasons,
      'summary.coverageReductionReasons',
    ).map(String),
  };

  const surfaces = assertArray(raw.surfaces, 'webforms-modernization.json.surfaces').map((s, i) => {
    const label = `surfaces[${i}]`;
    const evidence = validateEvidenceRecord(s.evidence, `${label}.evidence`);
    const controls = Array.isArray(s.controls)
      ? s.controls.map((c, j) => ({
          controlIdentity: assertNonEmptyString(c.controlIdentity, `${label}.controls[${j}].controlIdentity`),
          declaredId: typeof c.declaredId === 'string' ? c.declaredId : 'unnamed',
          controlType: typeof c.controlType === 'string' ? c.controlType : 'unknown',
          supportingFactId: assertNonEmptyString(c.supportingFactId, `${label}.controls[${j}].supportingFactId`),
        }))
      : [];
    const compositionTargetIds = Array.isArray(s.compositionTargetIds)
      ? s.compositionTargetIds.map(String).sort(ordinalCompare)
      : [];
    return {
      surfaceId: assertNonEmptyString(s.surfaceId, `${label}.surfaceId`),
      surfaceKind: assertNonEmptyString(s.surfaceKind, `${label}.surfaceKind`),
      projectId: typeof s.projectId === 'string' ? s.projectId : 'project-unassigned',
      filePath: evidence.filePath || 'unknown-surface',
      startLine: evidence.startLine,
      evidence,
      controls,
      compositionTargetIds,
    };
  });

  const clientBehaviors = assertArray(
    raw.clientBehaviorInventory,
    'webforms-modernization.json.clientBehaviorInventory',
  ).map((b, i) => {
    const label = `clientBehaviorInventory[${i}]`;
    return {
      clientBehaviorId: assertNonEmptyString(b.clientBehaviorId, `${label}.clientBehaviorId`),
      behaviorKind: assertNonEmptyString(b.behaviorKind, `${label}.behaviorKind`),
      surfaceId: assertNonEmptyString(b.surfaceId, `${label}.surfaceId`),
      selectorKind: typeof b.selectorKind === 'string' ? b.selectorKind : 'not-applicable',
      targetResolution: assertNonEmptyString(b.targetResolution, `${label}.targetResolution`),
      safeMetadata: projectSafeMetadata(b.safeMetadata, `${label}.safeMetadata`),
      evidence: validateEvidenceRecord(b.evidence, `${label}.evidence`),
      limitations: Array.isArray(b.limitations) ? b.limitations.map(String) : [],
    };
  });

  const serverBehaviors = assertArray(
    raw.serverBehaviorInventory,
    'webforms-modernization.json.serverBehaviorInventory',
  ).map((b, i) => {
    const label = `serverBehaviorInventory[${i}]`;
    return {
      serverBehaviorId: assertNonEmptyString(b.serverBehaviorId, `${label}.serverBehaviorId`),
      behaviorKind: assertNonEmptyString(b.behaviorKind, `${label}.behaviorKind`),
      surfaceId: assertNonEmptyString(b.surfaceId, `${label}.surfaceId`),
      targetResolution: assertNonEmptyString(b.targetResolution, `${label}.targetResolution`),
      safeMetadata: projectSafeMetadata(b.safeMetadata, `${label}.safeMetadata`),
      evidence: validateEvidenceRecord(b.evidence, `${label}.evidence`),
      limitations: Array.isArray(b.limitations) ? b.limitations.map(String) : [],
    };
  });

  const eventChains = assertArray(raw.eventChains, 'webforms-modernization.json.eventChains').map((c, i) => {
    const label = `eventChains[${i}]`;
    const evList = assertArray(c.evidence, `${label}.evidence`).map((e, j) =>
      validateEvidenceRecord(e, `${label}.evidence[${j}]`),
    );
    const callEvidence = Array.isArray(c.callEvidence)
      ? c.callEvidence.map((ce, j) => ({
          callEvidenceId: assertNonEmptyString(ce.callEvidenceId, `${label}.callEvidence[${j}].callEvidenceId`),
          calleeName: typeof ce.calleeName === 'string' ? ce.calleeName : 'unknown',
          callKind: typeof ce.callKind === 'string' ? ce.callKind : 'unknown',
          resolution: typeof ce.resolution === 'string' ? ce.resolution : 'unknown',
          technologyFamily: typeof ce.technologyFamily === 'string' ? ce.technologyFamily : 'unresolved',
          evidence: validateEvidenceRecord(ce.evidence, `${label}.callEvidence[${j}].evidence`),
        }))
      : [];
    return {
      chainId: assertNonEmptyString(c.chainId, `${label}.chainId`),
      surfaceId: assertNonEmptyString(c.surfaceId, `${label}.surfaceId`),
      eventSourceId: assertNonEmptyString(c.eventSourceId, `${label}.eventSourceId`),
      handlerId: typeof c.handlerId === 'string' && c.handlerId.trim().length > 0 ? c.handlerId : null,
      classification: assertNonEmptyString(c.classification, `${label}.classification`),
      ruleIds: Array.isArray(c.ruleIds) ? c.ruleIds.map(String).sort(ordinalCompare) : [],
      evidenceTiers: Array.isArray(c.evidenceTiers)
        ? c.evidenceTiers.map((t, j) => assertAllowedTier(t, `${label}.evidenceTiers[${j}]`))
        : [],
      stopState: c.traversalObservation?.stopState || null,
      callEvidenceTruncated: assertOptionalBoolean(
        c.callEvidenceTruncated,
        `${label}.callEvidenceTruncated`,
        false,
      ),
      callEvidenceTotalCount:
        c.callEvidenceTotalCount !== undefined
          ? assertSafeNonNegativeInt(c.callEvidenceTotalCount, `${label}.callEvidenceTotalCount`)
          : callEvidence.length,
      evidence: evList,
      callEvidence,
      limitations: Array.isArray(c.limitations) ? c.limitations.map(String) : [],
    };
  });

  const downstreamBoundaries = assertArray(
    raw.downstreamBoundaries,
    'webforms-modernization.json.downstreamBoundaries',
  ).map((b, i) => {
    const label = `downstreamBoundaries[${i}]`;
    return {
      boundaryId: assertNonEmptyString(b.boundaryId, `${label}.boundaryId`),
      chainId: typeof b.chainId === 'string' ? b.chainId : null,
      boundaryCategory: assertNonEmptyString(b.boundaryCategory, `${label}.boundaryCategory`),
      boundaryKind: assertNonEmptyString(b.boundaryKind, `${label}.boundaryKind`),
      classification: assertNonEmptyString(b.classification, `${label}.classification`),
      evidenceTiers: Array.isArray(b.evidenceTiers)
        ? b.evidenceTiers.map((t, j) => assertAllowedTier(t, `${label}.evidenceTiers[${j}]`))
        : [],
      ruleIds: Array.isArray(b.ruleIds) ? b.ruleIds.map(String).sort(ordinalCompare) : [],
    };
  });

  const identityStateInventory = assertArray(
    raw.identityStateInventory,
    'webforms-modernization.json.identityStateInventory',
  );
  const batchDataMovementInventory = assertArray(
    raw.batchDataMovementInventory,
    'webforms-modernization.json.batchDataMovementInventory',
  );

  const structuralSliceCandidates = assertArray(
    raw.structuralSliceCandidates,
    'webforms-modernization.json.structuralSliceCandidates',
  ).map((cand, i) => {
    const label = `structuralSliceCandidates[${i}]`;
    return {
      candidateId: assertNonEmptyString(cand.candidateId || cand.sliceId || `slice-${i + 1}`, `${label}.candidateId`),
      ownerNamingRequired: assertOptionalBoolean(
        cand.ownerNamingRequired,
        `${label}.ownerNamingRequired`,
        true,
      ),
      surfaceIds: Array.isArray(cand.surfaceIds) ? cand.surfaceIds.map(String).sort(ordinalCompare) : [],
      surfaceCount:
        typeof cand.surfaceCount === 'number'
          ? assertSafeNonNegativeInt(cand.surfaceCount, `${label}.surfaceCount`)
          : Array.isArray(cand.surfaceIds)
            ? cand.surfaceIds.length
            : 0,
      limitations: Array.isArray(cand.limitations) ? cand.limitations.map(String) : [],
    };
  });

  const gaps = assertArray(raw.gaps, 'webforms-modernization.json.gaps').map((g, i) => {
    const label = `gaps[${i}]`;
    const filePath = normalizeSafeRelativePath(g.filePath, `${label}.filePath`, { allowNull: true });
    const startLine =
      g.startLine != null ? assertSafePositiveInt(g.startLine, `${label}.startLine`) : null;
    const endLine = g.endLine != null ? assertSafePositiveInt(g.endLine, `${label}.endLine`) : null;
    if (startLine != null && endLine != null && endLine < startLine) {
      throw new Error(`${label}: endLine (${endLine}) < startLine (${startLine}).`);
    }
    return {
      gapId: assertNonEmptyString(g.gapId, `${label}.gapId`),
      classification: assertNonEmptyString(g.classification, `${label}.classification`),
      scopeKind: typeof g.scopeKind === 'string' ? g.scopeKind : 'unknown',
      scopeId: typeof g.scopeId === 'string' ? g.scopeId : 'unresolved',
      ruleId: assertNonEmptyString(g.ruleId, `${label}.ruleId`),
      evidenceTier: assertAllowedTier(g.evidenceTier, `${label}.evidenceTier`),
      coverageLabel: typeof g.coverageLabel === 'string' ? g.coverageLabel : 'unknown',
      filePath,
      startLine,
      endLine,
      supportingFactIds: Array.isArray(g.supportingFactIds)
        ? g.supportingFactIds.map(String).sort(ordinalCompare)
        : [],
      limitations: Array.isArray(g.limitations) ? g.limitations.map(String) : [],
    };
  });

  const ownerQuestions = assertArray(
    raw.ownerQuestions,
    'webforms-modernization.json.ownerQuestions',
  ).map((q, i) => assertNonEmptyString(q, `ownerQuestions[${i}]`));

  const limitations = assertArray(
    raw.limitations,
    'webforms-modernization.json.limitations',
  ).map((l, i) => assertNonEmptyString(l, `limitations[${i}]`));

  return {
    kind: 'webforms-modernization-packet',
    fixtureDigest,
    schemaVersion: raw.schemaVersion,
    packetId,
    ruleId,
    visibility: raw.claimLevel, // strictly "local-only"
    claimLevel: raw.claimLevel,
    coverage,
    sources,
    summary,
    surfaces,
    clientBehaviors,
    serverBehaviors,
    eventChains,
    downstreamBoundaries,
    identityStateCount: identityStateInventory.length,
    batchDataMovementCount: batchDataMovementInventory.length,
    structuralSliceCandidates,
    gaps,
    ownerQuestions,
    limitations,
  };
}
