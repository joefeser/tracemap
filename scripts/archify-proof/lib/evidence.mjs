import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import {
  assertSafePositiveInt,
  canonicalJson,
  decodeStrictUtf8,
  normalizeSafeRelativePath,
  ordinalCompare,
  parseStrictJson,
  sha256Hex,
} from './strict-json.mjs';

export const ALLOWED_TIERS = Object.freeze([
  'Tier1Semantic',
  'Tier2Structural',
  'Tier3SyntaxOrTextual',
  'Tier4Unknown',
]);

export const DEFAULT_INPUT_BUDGETS = Object.freeze({
  maxManifestBytes: 2 * 1024 * 1024,
  maxFactsBytes: 2 * 1024 * 1024 * 1024,
  maxLineBytes: 1 * 1024 * 1024,
  maxFactRows: 2_000_000,
});

const SHA1_40_PATTERN = /^[0-9a-fA-F]{40}$/;
const SHA256_64_PATTERN = /^[0-9a-f]{64}$/;
const RULE_ID_PATTERN = /^[a-z0-9][a-z0-9._-]*\.v[0-9]+$/;

const RETAINED_FACT_TYPES = new Set([
  'CSharpProjectCoverage',
  'CompilationMembership',
  'ProjectDeclared',
  'MsBuildProjectReferenceObserved',
  'AnalysisGap',
  'MethodDeclared',
  'TypeDeclared',
  'CallEdge',
  'MethodInvoked',
  'InvocationName',
  'InvocationUnresolved',
]);

const ALLOWLISTED_PROPERTIES_BY_TYPE = Object.freeze({
  CSharpProjectCoverage: [
    'targetFramework',
    'configuration',
    'load',
    'eligible',
    'analyzed',
    'syntaxSites',
    'semanticSites',
    'unknownSites',
    'unassessed',
    'diagnostic',
    'workspaceDiagnostic',
  ],
  CompilationMembership: ['status', 'membership', 'reason', 'targetFramework', 'configuration'],
  ProjectDeclared: ['projectName', 'assemblyName', 'targetFramework', 'targetFrameworks'],
  MsBuildProjectReferenceObserved: ['referenceProjectPath', 'referenceName'],
  AnalysisGap: ['gapKind', 'reason', 'diagnosticCode', 'diagnosticKind', 'coverageEffect', 'guidanceCode', 'origin', 'capabilityCode'],
  MethodDeclared: ['name', 'containingType', 'methodName', 'signature', 'modifiers', 'returnType'],
  TypeDeclared: ['name', 'typeName', 'namespace', 'kind'],
  CallEdge: [
    'callerSymbol',
    'callerName',
    'calleeSymbol',
    'calleeName',
    'calleeContainingType',
    'callKind',
    'coverageLabel',
    'callerAssemblyName',
    'callerAssemblyVersion',
    'calleeAssemblyName',
    'calleeAssemblyVersion',
    'targetSymbolAssemblyName',
    'sourceSymbolAssemblyName',
    'occurrenceId',
    'startUtf16',
    'lengthUtf16',
    'targetFramework',
    'configuration',
  ],
  MethodInvoked: [
    'containingType',
    'methodName',
    'methodKind',
    'receiverType',
    'callerAssemblyName',
    'callerAssemblyVersion',
    'calleeAssemblyName',
    'calleeAssemblyVersion',
    'targetSymbolAssemblyName',
    'sourceSymbolAssemblyName',
    'occurrenceId',
    'startUtf16',
    'lengthUtf16',
    'targetFramework',
    'configuration',
  ],
  InvocationName: [
    'invocationName',
    'receiverName',
    'expressionKind',
    'expressionHash',
    'occurrenceId',
    'startUtf16',
    'lengthUtf16',
  ],
  InvocationUnresolved: [
    'reason',
    'invocationName',
    'occurrenceId',
    'startUtf16',
    'lengthUtf16',
    'targetFramework',
    'configuration',
  ],
});

function requireNonEmptyString(value, label) {
  if (typeof value !== 'string' || value.trim().length === 0) {
    throw new Error(`${label}: expected non-empty string.`);
  }
  return value;
}

function pickAllowlistedProperties(factType, rawProperties) {
  if (rawProperties === null || typeof rawProperties !== 'object' || Array.isArray(rawProperties)) {
    throw new Error(`${factType}: properties must be a JSON object.`);
  }
  const allowlist = ALLOWLISTED_PROPERTIES_BY_TYPE[factType] || [];
  const out = {};
  for (const key of allowlist) {
    if (Object.prototype.hasOwnProperty.call(rawProperties, key)) {
      const value = rawProperties[key];
      if (value != null && typeof value !== 'string') {
        throw new Error(`${factType}.properties.${key}: expected string value.`);
      }
      if (typeof value === 'string') {
        out[key] = value;
      }
    }
  }
  return out;
}

function validateAndProjectManifest(rawManifest) {
  if (rawManifest === null || typeof rawManifest !== 'object' || Array.isArray(rawManifest)) {
    throw new Error('scan-manifest.json: root must be a JSON object.');
  }
  const scanId = requireNonEmptyString(rawManifest.scanId, 'manifest.scanId');
  const repoName = requireNonEmptyString(rawManifest.repoName, 'manifest.repoName');
  const commitSha = requireNonEmptyString(rawManifest.commitSha, 'manifest.commitSha');
  if (!SHA1_40_PATTERN.test(commitSha)) {
    throw new Error(`manifest.commitSha: expected 40-char hex SHA, got "${commitSha}".`);
  }
  const scannerVersion = requireNonEmptyString(rawManifest.scannerVersion, 'manifest.scannerVersion');
  const analysisLevel = requireNonEmptyString(rawManifest.analysisLevel, 'manifest.analysisLevel');
  const buildStatus = requireNonEmptyString(rawManifest.buildStatus, 'manifest.buildStatus');
  if (!Array.isArray(rawManifest.knownGaps)) {
    throw new Error('manifest.knownGaps: expected array.');
  }
  const knownGaps = rawManifest.knownGaps.map((item, idx) =>
    requireNonEmptyString(item, `manifest.knownGaps[${idx}]`),
  );

  const projects = Array.isArray(rawManifest.projects)
    ? rawManifest.projects
        .map((project, idx) => normalizeSafeRelativePath(project, `manifest.projects[${idx}]`))
        .sort(ordinalCompare)
    : [];

  let sourceSnapshotDigest = null;
  if (rawManifest.sourceSnapshotDigest != null) {
    if (
      typeof rawManifest.sourceSnapshotDigest !== 'string' ||
      !SHA256_64_PATTERN.test(rawManifest.sourceSnapshotDigest)
    ) {
      throw new Error('manifest.sourceSnapshotDigest: expected 64-char lowercase hex SHA-256 or null.');
    }
    sourceSnapshotDigest = rawManifest.sourceSnapshotDigest;
  }

  const extractorVersions = {};
  if (rawManifest.extractorVersions != null) {
    if (typeof rawManifest.extractorVersions !== 'object' || Array.isArray(rawManifest.extractorVersions)) {
      throw new Error('manifest.extractorVersions: expected object.');
    }
    for (const key of Object.keys(rawManifest.extractorVersions).sort(ordinalCompare)) {
      extractorVersions[key] = requireNonEmptyString(
        rawManifest.extractorVersions[key],
        `manifest.extractorVersions.${key}`,
      );
    }
  }

  return {
    scanId,
    repoName,
    commitSha: commitSha.toLowerCase(),
    scannerVersion,
    analysisLevel,
    buildStatus,
    projects,
    knownGaps: [...knownGaps].sort(ordinalCompare),
    sourceSnapshotDigest,
    extractorVersions,
  };
}

function validateAndProjectFact(rawFact, lineNumber, manifest) {
  const ctx = `facts.ndjson:${lineNumber}`;
  if (rawFact === null || typeof rawFact !== 'object' || Array.isArray(rawFact)) {
    throw new Error(`${ctx}: row must be a JSON object.`);
  }
  const factId = requireNonEmptyString(rawFact.factId, `${ctx}.factId`);
  const scanId = requireNonEmptyString(rawFact.scanId, `${ctx}.scanId`);
  const commitSha = requireNonEmptyString(rawFact.commitSha, `${ctx}.commitSha`).toLowerCase();
  if (scanId !== manifest.scanId) {
    throw new Error(`${ctx}: scanId "${scanId}" does not match manifest.scanId "${manifest.scanId}".`);
  }
  if (commitSha !== manifest.commitSha) {
    throw new Error(`${ctx}: commitSha "${commitSha}" does not match manifest.commitSha "${manifest.commitSha}".`);
  }
  const factType = requireNonEmptyString(rawFact.factType, `${ctx}.factType`);
  const ruleId = requireNonEmptyString(rawFact.ruleId, `${ctx}.ruleId`);
  if (!RULE_ID_PATTERN.test(ruleId)) {
    throw new Error(`${ctx}.ruleId: invalid rule ID "${ruleId}".`);
  }
  const evidenceTier = requireNonEmptyString(rawFact.evidenceTier, `${ctx}.evidenceTier`);
  if (!ALLOWED_TIERS.includes(evidenceTier)) {
    throw new Error(`${ctx}.evidenceTier: unsupported tier "${evidenceTier}".`);
  }

  const ev = rawFact.evidence;
  if (ev === null || typeof ev !== 'object' || Array.isArray(ev)) {
    throw new Error(`${ctx}.evidence: expected object.`);
  }
  // Never ingest raw snippets if an upstream scan was run with snippets enabled.
  const filePath = normalizeSafeRelativePath(ev.filePath, `${ctx}.evidence.filePath`);
  const startLine = assertSafePositiveInt(ev.startLine, `${ctx}.evidence.startLine`);
  const endLine = assertSafePositiveInt(ev.endLine, `${ctx}.evidence.endLine`);
  if (endLine < startLine) {
    throw new Error(`${ctx}.evidence: endLine (${endLine}) < startLine (${startLine}).`);
  }
  const extractorId = requireNonEmptyString(ev.extractorId, `${ctx}.evidence.extractorId`);
  const extractorVersion = requireNonEmptyString(ev.extractorVersion, `${ctx}.evidence.extractorVersion`);
  const projectPath = normalizeSafeRelativePath(rawFact.projectPath ?? null, `${ctx}.projectPath`, {
    allowNull: true,
  });

  if (!RETAINED_FACT_TYPES.has(factType)) {
    return {
      retained: false,
      factId,
      factType,
      evidenceTier,
      ruleId,
    };
  }

  return {
    retained: true,
    factId,
    factType,
    evidenceTier,
    ruleId,
    fact: {
      factId,
      factType,
      ruleId,
      evidenceTier,
      projectPath,
      sourceSymbol: typeof rawFact.sourceSymbol === 'string' && rawFact.sourceSymbol.length > 0 ? rawFact.sourceSymbol : null,
      targetSymbol: typeof rawFact.targetSymbol === 'string' && rawFact.targetSymbol.length > 0 ? rawFact.targetSymbol : null,
      contractElement:
        typeof rawFact.contractElement === 'string' && rawFact.contractElement.length > 0
          ? rawFact.contractElement
          : null,
      evidence: {
        filePath,
        startLine,
        endLine,
        extractorId,
        extractorVersion,
      },
      properties: pickAllowlistedProperties(factType, rawFact.properties),
    },
  };
}

/**
 * Loads scan-manifest.json and facts.ndjson strictly with duplicate-key rejection,
 * file/line/row budgets, scan/commit consistency checks, and allowlisted projection.
 */
export function loadScanEvidence(scanDir, options = {}) {
  const budgets = { ...DEFAULT_INPUT_BUDGETS, ...(options.budgets || {}) };
  const resolvedDir = path.resolve(scanDir);
  const manifestPath = path.join(resolvedDir, 'scan-manifest.json');
  const factsPath = path.join(resolvedDir, 'facts.ndjson');

  if (!fs.existsSync(manifestPath)) {
    throw new Error(`Missing required scan-manifest.json in scan directory.`);
  }
  if (!fs.existsSync(factsPath)) {
    throw new Error(`Missing required facts.ndjson in scan directory.`);
  }

  const manifestStat = fs.statSync(manifestPath);
  if (!manifestStat.isFile()) throw new Error('scan-manifest.json is not a regular file.');
  if (manifestStat.size > budgets.maxManifestBytes) {
    throw new Error(`scan-manifest.json exceeds byte budget (${manifestStat.size} > ${budgets.maxManifestBytes}).`);
  }

  const factsStat = fs.statSync(factsPath);
  if (!factsStat.isFile()) throw new Error('facts.ndjson is not a regular file.');
  if (factsStat.size > budgets.maxFactsBytes) {
    throw new Error(`facts.ndjson exceeds byte budget (${factsStat.size} > ${budgets.maxFactsBytes}).`);
  }

  const manifestBytes = fs.readFileSync(manifestPath);
  const manifestRaw = parseStrictJson(decodeStrictUtf8(manifestBytes, 'scan-manifest.json'), 'scan-manifest.json');
  const manifest = validateAndProjectManifest(manifestRaw);
  const manifestRawSha256 = sha256Hex(manifestBytes);

  // Stream facts.ndjson in 1 MiB chunks so large real-world scans (e.g. >512 MiB)
  // never exceed V8's maximum string length while hashing exact raw bytes and
  // strictly validating every line.
  const CHUNK_SIZE = 1024 * 1024;
  const factsHash = createHash('sha256');
  const seenFactIds = new Set();
  const retainedFacts = [];
  const countsByType = Object.create(null);
  const countsByTier = Object.create(null);
  let totalFactRows = 0;
  let lineNumber = 0;

  function processLineBuffer(lineBuf, currentLineNumber) {
    if (lineBuf.length === 0) return;
    if (lineBuf.length > budgets.maxLineBytes) {
      throw new Error(`facts.ndjson:${currentLineNumber}: line exceeds maxLineBytes (${budgets.maxLineBytes}).`);
    }
    const line = decodeStrictUtf8(lineBuf, `facts.ndjson:${currentLineNumber}`);
    if (line.length === 0) return;
    totalFactRows += 1;
    if (totalFactRows > budgets.maxFactRows) {
      throw new Error(`facts.ndjson: row count exceeds maxFactRows (${budgets.maxFactRows}).`);
    }
    const parsed = parseStrictJson(line, `facts.ndjson:${currentLineNumber}`);
    const projected = validateAndProjectFact(parsed, currentLineNumber, manifest);
    if (seenFactIds.has(projected.factId)) {
      throw new Error(`facts.ndjson:${currentLineNumber}: duplicate factId "${projected.factId}".`);
    }
    seenFactIds.add(projected.factId);

    countsByType[projected.factType] = (countsByType[projected.factType] || 0) + 1;
    countsByTier[projected.evidenceTier] = (countsByTier[projected.evidenceTier] || 0) + 1;
    if (projected.retained) {
      retainedFacts.push(projected.fact);
    }
  }

  const fd = fs.openSync(factsPath, 'r');
  try {
    const chunkBuf = Buffer.allocUnsafe(CHUNK_SIZE);
    let leftover = Buffer.alloc(0);
    let bytesReadTotal = 0;
    while (true) {
      const bytesRead = fs.readSync(fd, chunkBuf, 0, CHUNK_SIZE, null);
      if (bytesRead === 0) break;
      bytesReadTotal += bytesRead;
      if (bytesReadTotal > budgets.maxFactsBytes) {
        throw new Error(`facts.ndjson exceeds byte budget (${bytesReadTotal} > ${budgets.maxFactsBytes}).`);
      }
      const slice = chunkBuf.subarray(0, bytesRead);
      factsHash.update(slice);

      let start = 0;
      let nl = slice.indexOf(0x0a, start);
      while (nl !== -1) {
        let end = nl;
        let lineBuf;
        if (leftover.length > 0) {
          lineBuf = Buffer.concat([leftover, slice.subarray(start, end)]);
          leftover = Buffer.alloc(0);
        } else {
          lineBuf = slice.subarray(start, end);
        }
        if (lineBuf.length > 0 && lineBuf[lineBuf.length - 1] === 0x0d) {
          lineBuf = lineBuf.subarray(0, lineBuf.length - 1);
        }
        lineNumber += 1;
        processLineBuffer(lineBuf, lineNumber);
        start = nl + 1;
        nl = slice.indexOf(0x0a, start);
      }

      if (start < bytesRead) {
        const tail = slice.subarray(start, bytesRead);
        if (leftover.length + tail.length > budgets.maxLineBytes + 1) {
          throw new Error(`facts.ndjson:${lineNumber + 1}: line exceeds maxLineBytes (${budgets.maxLineBytes}).`);
        }
        leftover = leftover.length > 0 ? Buffer.concat([leftover, tail]) : Buffer.from(tail);
      }
    }

    if (leftover.length > 0) {
      let lineBuf = leftover;
      if (lineBuf[lineBuf.length - 1] === 0x0d) {
        lineBuf = lineBuf.subarray(0, lineBuf.length - 1);
      }
      lineNumber += 1;
      processLineBuffer(lineBuf, lineNumber);
    }
  } finally {
    fs.closeSync(fd);
  }

  const factsRawSha256 = factsHash.digest('hex');
  const fixtureDigest = sha256Hex(
    canonicalJson({
      manifestSha256: manifestRawSha256,
      factsSha256: factsRawSha256,
    }),
  );

  if (options.expectedFixtureDigest) {
    if (fixtureDigest !== options.expectedFixtureDigest.toLowerCase()) {
      throw new Error(
        `Trusted fixture digest mismatch: expected ${options.expectedFixtureDigest.toLowerCase()}, observed ${fixtureDigest}.`,
      );
    }
  }

  if (totalFactRows === 0) {
    throw new Error('facts.ndjson: contains zero fact rows.');
  }

  retainedFacts.sort((a, b) => ordinalCompare(a.factId, b.factId));

  const sortedCountsByType = {};
  for (const key of Object.keys(countsByType).sort(ordinalCompare)) {
    sortedCountsByType[key] = countsByType[key];
  }
  const sortedCountsByTier = {};
  for (const key of Object.keys(countsByTier).sort(ordinalCompare)) {
    sortedCountsByTier[key] = countsByTier[key];
  }

  return {
    manifest,
    fixtureDigest,
    totalFactRows,
    countsByType: sortedCountsByType,
    countsByTier: sortedCountsByTier,
    facts: retainedFacts,
  };
}
