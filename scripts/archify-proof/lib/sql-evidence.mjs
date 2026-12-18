import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import {
  assertSafeNonNegativeInt,
  assertSafePositiveInt,
  canonicalJson,
  decodeStrictUtf8,
  normalizeSafeRelativePath,
  ordinalCompare,
  parseStrictJson,
  sha256Hex,
} from './strict-json.mjs';

export const DEFAULT_BUDGETS = Object.freeze({
  maxManifestBytes: 1024 * 1024,
  maxFactsBytes: 2 * 1024 * 1024 * 1024,
  maxFactsRows: 2_000_000,
  maxLineBytes: 512 * 1024,
  maxBindingBytes: 16 * 1024 * 1024,
  maxSliceReceiptBytes: 1024 * 1024,
});

const ALLOWED_TIERS = new Set([
  'Tier1Semantic',
  'Tier2Structural',
  'Tier3SyntaxOrTextual',
  'Tier4Unknown',
]);

const RETAINED_SQL_FACT_TYPES = new Set([
  'RepoScanned',
  'FileInventoried',
  'MethodDeclared',
  'PropertyDeclared',
  'DatabaseOperationCandidate',
  'SqlCommandDetected',
  'SqlTextUsed',
  'DapperCallDetected',
  'AnalysisGap',
  'CSharpProjectCoverage',
]);

const ALLOWED_PROP_KEYS = new Set([
  'fileCount',
  'name',
  'path',
  'relativePath',
  'methodName',
  'operationKind',
  'receiverType',
  'commandTextAvailability',
  'commandTextHash',
  'commandTypeEvidence',
  'frameworkFamily',
  'sourceSymbolDisplayName',
  'sourceContainingSymbolId',
  'targetSymbolDisplayName',
  'targetIdentityStatus',
  'connectionEvidence',
  'parameterDirectionKinds',
  'parameterTypeNames',
  'coverageLabel',
  'operationName',
  'sqlSourceKind',
  'textHash',
  'textLength',
  'containingType',
  'containingMethod',
  'classification',
  'gapKind',
  'dynamicReason',
  'targetSymbol',
  'reason',
  'projectPath',
  'projectName',
  'coverageState',
]);

const HEX64_RE = /^[0-9a-f]{64}$/;

function assertNonEmptyString(value, label) {
  if (typeof value !== 'string' || value.trim().length === 0) {
    throw new Error(`${label}: expected non-empty string.`);
  }
  return value;
}

function assertHex64(value, label) {
  if (typeof value !== 'string' || !HEX64_RE.test(value)) {
    throw new Error(`${label}: expected 64-char lowercase hex SHA-256.`);
  }
  return value;
}

function assertAllowedTier(value, label) {
  if (!ALLOWED_TIERS.has(value)) {
    throw new Error(`${label}: unknown evidence tier ${JSON.stringify(value)}.`);
  }
  return value;
}

function validateSpan(span, label) {
  if (!span || typeof span !== 'object' || Array.isArray(span)) {
    throw new Error(`${label}: span must be an object.`);
  }
  const filePath = normalizeSafeRelativePath(span.filePath, `${label}.filePath`, { allowNull: false });
  const startLine = assertSafePositiveInt(span.startLine, `${label}.startLine`);
  const endLine = assertSafePositiveInt(span.endLine, `${label}.endLine`);
  if (endLine < startLine) {
    throw new Error(`${label}: endLine (${endLine}) < startLine (${startLine}).`);
  }
  return { filePath, startLine, endLine };
}

function projectAllowlistedProperties(rawProps, label) {
  if (rawProps == null) return {};
  if (typeof rawProps !== 'object' || Array.isArray(rawProps)) {
    throw new Error(`${label}: properties must be an object.`);
  }
  const out = {};
  for (const key of Object.keys(rawProps).sort(ordinalCompare)) {
    if (!ALLOWED_PROP_KEYS.has(key)) continue;
    const value = rawProps[key];
    if (value == null) continue;
    if (typeof value !== 'string' && typeof value !== 'number' && typeof value !== 'boolean') {
      continue;
    }
    const str = String(value);
    if (key === 'projectPath' || key === 'path' || key === 'relativePath') {
      out[key] = normalizeSafeRelativePath(str, `${label}.properties.${key}`);
    } else {
      out[key] = str;
    }
  }
  return out;
}

function validateManifest(raw) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    throw new Error('scan-manifest.json: expected JSON object.');
  }
  const scanId = assertNonEmptyString(raw.scanId, 'scan-manifest.json.scanId');
  const commitSha = assertNonEmptyString(raw.commitSha, 'scan-manifest.json.commitSha');
  const analysisLevel = assertNonEmptyString(raw.analysisLevel, 'scan-manifest.json.analysisLevel');
  const buildStatus = assertNonEmptyString(raw.buildStatus, 'scan-manifest.json.buildStatus');
  return {
    scanId,
    commitSha,
    analysisLevel,
    buildStatus,
    remoteUrl: typeof raw.remoteUrl === 'string' ? raw.remoteUrl : null,
  };
}

function validateAndProjectSqlFact(raw, manifest, rowNumber) {
  const label = `facts.ndjson:${rowNumber}`;
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    throw new Error(`${label}: expected JSON object.`);
  }
  const factId = assertNonEmptyString(raw.factId, `${label}.factId`);
  const factType = assertNonEmptyString(raw.factType, `${label}.factType`);
  const evidenceTier = assertAllowedTier(raw.evidenceTier, `${label}.evidenceTier`);
  const ruleId = assertNonEmptyString(raw.ruleId, `${label}.ruleId`);

  if (raw.scanId !== manifest.scanId) {
    throw new Error(`${label}: scanId mismatch (${raw.scanId} != ${manifest.scanId}).`);
  }
  if (raw.commitSha !== manifest.commitSha) {
    throw new Error(`${label}: commitSha mismatch (${raw.commitSha} != ${manifest.commitSha}).`);
  }

  const ev = raw.evidence;
  if (!ev || typeof ev !== 'object' || Array.isArray(ev)) {
    throw new Error(`${label}: missing evidence object.`);
  }
  const extractorId = assertNonEmptyString(ev.extractorId, `${label}.evidence.extractorId`);
  const extractorVersion = assertNonEmptyString(ev.extractorVersion, `${label}.evidence.extractorVersion`);
  const filePath = normalizeSafeRelativePath(ev.filePath, `${label}.evidence.filePath`, { allowNull: true });

  let startLine = null;
  let endLine = null;
  if (ev.startLine != null) {
    startLine = assertSafeNonNegativeInt(ev.startLine, `${label}.evidence.startLine`);
  }
  if (ev.endLine != null) {
    endLine = assertSafeNonNegativeInt(ev.endLine, `${label}.evidence.endLine`);
  }
  if (startLine != null && endLine != null && endLine < startLine) {
    throw new Error(`${label}: evidence.endLine (${endLine}) < startLine (${startLine}).`);
  }

  if (!RETAINED_SQL_FACT_TYPES.has(factType)) {
    return { factId, factType, evidenceTier, ruleId, retained: false };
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
      evidenceTier,
      ruleId,
      evidence: {
        filePath,
        startLine,
        endLine,
        extractorId,
        extractorVersion,
      },
      properties: projectAllowlistedProperties(raw.properties, label),
    },
  };
}

/**
 * Loads and verifies an optional independent public-slice.json admission receipt
 * (such as from scripts/dnn-sql-validation/public_slice.py).
 */
export function loadSliceReceipt(sliceReceiptPath, expectedCommitSha, budgets = DEFAULT_BUDGETS) {
  const resolved = path.resolve(sliceReceiptPath);
  if (!fs.existsSync(resolved)) {
    throw new Error(`Slice receipt not found: ${resolved}`);
  }
  const stat = fs.statSync(resolved);
  if (stat.size > budgets.maxSliceReceiptBytes) {
    throw new Error(`public-slice.json exceeds byte budget (${stat.size} > ${budgets.maxSliceReceiptBytes}).`);
  }
  const bytes = fs.readFileSync(resolved);
  const sha256 = sha256Hex(bytes);
  const parsed = parseStrictJson(decodeStrictUtf8(bytes, 'public-slice.json'), 'public-slice.json');
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
    throw new Error('public-slice.json: expected JSON object.');
  }

  const upstream = assertNonEmptyString(parsed.upstream, 'public-slice.json.upstream');
  const revision = assertNonEmptyString(parsed.revision, 'public-slice.json.revision');
  const release = assertNonEmptyString(parsed.release, 'public-slice.json.release');
  assertHex64(parsed.generatorSha256, 'public-slice.json.generatorSha256');
  assertHex64(parsed.boundedInputSha256, 'public-slice.json.boundedInputSha256');

  if (expectedCommitSha && revision !== expectedCommitSha) {
    throw new Error(
      `Slice receipt revision mismatch: public-slice.json (${revision}) != scan commitSha (${expectedCommitSha}).`,
    );
  }

  if (!parsed.files || typeof parsed.files !== 'object' || Array.isArray(parsed.files)) {
    throw new Error('public-slice.json.files: expected object mapping relative path -> sha256.');
  }
  const files = {};
  for (const rawKey of Object.keys(parsed.files).sort(ordinalCompare)) {
    const safePath = normalizeSafeRelativePath(rawKey, `public-slice.json.files["${rawKey}"]`);
    const hash = assertHex64(parsed.files[rawKey], `public-slice.json.files["${safePath}"]`);
    files[safePath] = hash;
  }

  // Recompute boundedInputSha256 using public_slice.py's exact compact sorted-key JSON contract
  const projection = {
    files,
    release,
    revision,
    upstream,
  };
  const recomputed = sha256Hex(JSON.stringify(projection));
  if (recomputed !== parsed.boundedInputSha256) {
    throw new Error(
      `Slice receipt boundedInputSha256 mismatch: expected ${parsed.boundedInputSha256}, computed ${recomputed}.`,
    );
  }

  return {
    sha256,
    upstream,
    revision,
    release,
    generatorSha256: parsed.generatorSha256,
    boundedInputSha256: parsed.boundedInputSha256,
    files,
  };
}

/**
 * Streams scan-manifest.json and facts.ndjson for Proof #2 native SQL evidence,
 * optionally cross-checking an independent public-slice.json admission receipt to
 * identify files outside native RepoScanned/FileInventoried inventory without
 * fabricating per-file AnalysisGap facts.
 */
export function loadSqlScanEvidence(scanDir, options = {}) {
  const budgets = { ...DEFAULT_BUDGETS, ...(options.budgets || {}) };
  const resolvedDir = path.resolve(scanDir);
  const manifestPath = path.join(resolvedDir, 'scan-manifest.json');
  const factsPath = path.join(resolvedDir, 'facts.ndjson');

  if (!fs.existsSync(manifestPath)) {
    throw new Error(`Missing scan-manifest.json in ${resolvedDir}`);
  }
  if (!fs.existsSync(factsPath)) {
    throw new Error(`Missing facts.ndjson in ${resolvedDir}`);
  }

  const manifestStat = fs.statSync(manifestPath);
  if (manifestStat.size > budgets.maxManifestBytes) {
    throw new Error(`scan-manifest.json exceeds byte budget (${manifestStat.size} > ${budgets.maxManifestBytes}).`);
  }
  const manifestBytes = fs.readFileSync(manifestPath);
  const manifestSha256 = sha256Hex(manifestBytes);
  const manifest = validateManifest(
    parseStrictJson(decodeStrictUtf8(manifestBytes, 'scan-manifest.json'), 'scan-manifest.json'),
  );

  const factsStat = fs.statSync(factsPath);
  if (factsStat.size > budgets.maxFactsBytes) {
    throw new Error(`facts.ndjson exceeds byte budget (${factsStat.size} > ${budgets.maxFactsBytes}).`);
  }

  let sliceReceipt = null;
  if (options.sliceReceiptPath) {
    sliceReceipt = loadSliceReceipt(options.sliceReceiptPath, manifest.commitSha, budgets);
  }

  const factsHash = createHash('sha256');
  const seenFactIds = new Set();
  const countsByType = Object.create(null);
  const countsByTier = Object.create(null);
  const retainedFacts = [];

  let totalRows = 0;
  let lineIndex = 0;
  const CHUNK_SIZE = 1024 * 1024;
  const readBuf = Buffer.allocUnsafe(CHUNK_SIZE);
  let carry = Buffer.alloc(0);

  function processLineBuffer(lineBuf) {
    lineIndex += 1;
    let trimmed = lineBuf;
    if (trimmed.length > 0 && trimmed[trimmed.length - 1] === 0x0d) {
      trimmed = trimmed.subarray(0, trimmed.length - 1);
    }
    if (trimmed.length === 0) return;
    if (trimmed.length > budgets.maxLineBytes) {
      throw new Error(`facts.ndjson:${lineIndex}: line exceeds byte budget (${trimmed.length} > ${budgets.maxLineBytes}).`);
    }
    totalRows += 1;
    if (totalRows > budgets.maxFactsRows) {
      throw new Error(`facts.ndjson exceeds row budget (${totalRows} > ${budgets.maxFactsRows}).`);
    }
    const lineText = decodeStrictUtf8(trimmed, `facts.ndjson:${lineIndex}`);
    const parsed = parseStrictJson(lineText, `facts.ndjson:${lineIndex}`);
    const projected = validateAndProjectSqlFact(parsed, manifest, lineIndex);
    if (seenFactIds.has(projected.factId)) {
      throw new Error(`facts.ndjson:${lineIndex}: duplicate factId "${projected.factId}".`);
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
    let bytesRead = 0;
    while ((bytesRead = fs.readSync(fd, readBuf, 0, CHUNK_SIZE, null)) > 0) {
      const chunk = readBuf.subarray(0, bytesRead);
      factsHash.update(chunk);
      let start = 0;
      let nl = chunk.indexOf(0x0a, start);
      while (nl !== -1) {
        const piece = chunk.subarray(start, nl);
        const lineBuf = carry.length > 0 ? Buffer.concat([carry, piece]) : piece;
        carry = Buffer.alloc(0);
        processLineBuffer(lineBuf);
        start = nl + 1;
        nl = chunk.indexOf(0x0a, start);
      }
      if (start < bytesRead) {
        const rest = chunk.subarray(start);
        carry = carry.length > 0 ? Buffer.concat([carry, rest]) : Buffer.from(rest);
        if (carry.length > budgets.maxLineBytes + 2) {
          throw new Error(`facts.ndjson:${lineIndex + 1}: line exceeds byte budget (${carry.length} > ${budgets.maxLineBytes}).`);
        }
      }
    }
    if (carry.length > 0) {
      processLineBuffer(carry);
    }
  } finally {
    fs.closeSync(fd);
  }

  const factsSha256 = factsHash.digest('hex');
  const fixtureDigest = sha256Hex(
    canonicalJson({
      factsSha256,
      manifestSha256,
      sliceReceiptSha256: sliceReceipt ? sliceReceipt.sha256 : null,
    }),
  );

  if (options.expectedFixtureDigest && fixtureDigest !== options.expectedFixtureDigest) {
    throw new Error(
      `Fixture digest mismatch: expected ${options.expectedFixtureDigest}, got ${fixtureDigest}. Refusing altered input.`,
    );
  }

  const repoScanned = retainedFacts.filter((f) => f.factType === 'RepoScanned');
  const inventoriedFiles = new Set();
  for (const f of retainedFacts) {
    if (f.factType !== 'FileInventoried') continue;
    const p = f.evidence.filePath || f.properties.relativePath || f.properties.path;
    if (p) inventoriedFiles.add(p);
  }

  let outsideNativeInventory = [];
  if (sliceReceipt) {
    outsideNativeInventory = Object.keys(sliceReceipt.files)
      .filter((relPath) => !inventoriedFiles.has(relPath))
      .sort(ordinalCompare)
      .map((relPath) => ({
        filePath: relPath,
        sha256: sliceReceipt.files[relPath],
        attribution: 'independent-slice-receipt-vs-native-inventory',
        status: 'unassessed-outside-native-inventory',
      }));
  }

  return {
    kind: 'native-scan',
    manifest,
    manifestSha256,
    factsSha256,
    fixtureDigest,
    totalFacts: totalRows,
    countsByType: Object.fromEntries(
      Object.entries(countsByType).sort(([a], [b]) => ordinalCompare(a, b)),
    ),
    countsByTier: Object.fromEntries(
      Object.entries(countsByTier).sort(([a], [b]) => ordinalCompare(a, b)),
    ),
    repoScanned: repoScanned[0] || null,
    inventoriedFiles: [...inventoriedFiles].sort(ordinalCompare),
    sliceReceipt,
    outsideNativeInventory,
    facts: retainedFacts,
  };
}

/**
 * Loads and strictly validates a TraceMap local-only sqlserver-source-binding/1 report
 * (binding.local.json). Fails closed on non-local visibility, duplicate keys, unsafe
 * paths, missing hashes, or mismatched source/SQL commit context.
 */
export function loadSourceBindingEvidence(bindingJsonPath, options = {}) {
  const budgets = { ...DEFAULT_BUDGETS, ...(options.budgets || {}) };
  const resolved = path.resolve(bindingJsonPath);
  if (!fs.existsSync(resolved)) {
    throw new Error(`Binding report not found: ${resolved}`);
  }
  const stat = fs.statSync(resolved);
  if (stat.size > budgets.maxBindingBytes) {
    throw new Error(`binding.local.json exceeds byte budget (${stat.size} > ${budgets.maxBindingBytes}).`);
  }
  const bytes = fs.readFileSync(resolved);
  const bindingSha256 = sha256Hex(bytes);

  if (options.expectedFixtureDigest && bindingSha256 !== options.expectedFixtureDigest) {
    throw new Error(
      `Binding digest mismatch: expected ${options.expectedFixtureDigest}, got ${bindingSha256}. Refusing altered input.`,
    );
  }

  const raw = parseStrictJson(decodeStrictUtf8(bytes, 'binding.local.json'), 'binding.local.json');
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    throw new Error('binding.local.json: expected JSON object.');
  }

  if (raw.version !== 'sqlserver-source-binding/1') {
    throw new Error(`binding.local.json: unsupported version ${JSON.stringify(raw.version)}.`);
  }
  if (raw.visibility !== 'local-only') {
    throw new Error(
      `binding.local.json: expected visibility "local-only", got ${JSON.stringify(raw.visibility)}.`,
    );
  }

  const generatorSha256 = assertHex64(raw.generatorSha256, 'binding.local.json.generatorSha256');
  const boundedInputSha256 = assertHex64(raw.boundedInputSha256, 'binding.local.json.boundedInputSha256');
  const sqlEvidenceSha256 = assertHex64(raw.sqlEvidenceSha256, 'binding.local.json.sqlEvidenceSha256');
  const sqlGeneratorSha256 = assertHex64(raw.sqlGeneratorSha256, 'binding.local.json.sqlGeneratorSha256');
  const sqlParserSha256 = assertHex64(raw.sqlParserSha256, 'binding.local.json.sqlParserSha256');
  const sourceParserSha256 = assertHex64(raw.sourceParserSha256, 'binding.local.json.sourceParserSha256');

  const ruleId = assertNonEmptyString(raw.ruleId, 'binding.local.json.ruleId');
  const tier = assertAllowedTier(raw.tier, 'binding.local.json.tier');
  const extractorVersion = assertNonEmptyString(raw.extractorVersion, 'binding.local.json.extractorVersion');
  const coverage = assertNonEmptyString(raw.coverage, 'binding.local.json.coverage');
  const verdict = assertNonEmptyString(raw.verdict, 'binding.local.json.verdict');
  const status = assertNonEmptyString(raw.status, 'binding.local.json.status');

  const input = raw.input;
  if (!input || typeof input !== 'object' || Array.isArray(input)) {
    throw new Error('binding.local.json.input: expected object.');
  }
  if (input.version !== 'sqlserver-source-binding-input/1' || input.visibility !== 'local-only') {
    throw new Error('binding.local.json.input: expected local-only sqlserver-source-binding-input/1.');
  }
  const repository = assertNonEmptyString(input.repository, 'binding.local.json.input.repository');
  const commitSha = assertNonEmptyString(input.commitSha, 'binding.local.json.input.commitSha');
  const profile = assertNonEmptyString(input.profile, 'binding.local.json.input.profile');
  const dispatchValuesOrigin = assertNonEmptyString(
    input.dispatchValuesOrigin,
    'binding.local.json.input.dispatchValuesOrigin',
  );
  const template = input.template || {};
  const databaseOwner = assertNonEmptyString(template.databaseOwner, 'binding.local.json.input.template.databaseOwner');
  const objectQualifier = typeof template.objectQualifier === 'string' ? template.objectQualifier : '';
  const valuesOrigin = assertNonEmptyString(template.valuesOrigin, 'binding.local.json.input.template.valuesOrigin');

  const sqlEvidence = raw.sqlEvidence;
  if (!sqlEvidence || typeof sqlEvidence !== 'object' || Array.isArray(sqlEvidence)) {
    throw new Error('binding.local.json.sqlEvidence: expected object.');
  }
  if (
    sqlEvidence.version !== 'sqlserver-local-selected-definitions/1' ||
    sqlEvidence.visibility !== 'local-only'
  ) {
    throw new Error(
      'binding.local.json.sqlEvidence: expected local-only sqlserver-local-selected-definitions/1.',
    );
  }
  if (sqlEvidence.input?.contextCommitSha !== commitSha) {
    throw new Error(
      `binding.local.json: sqlEvidence contextCommitSha (${sqlEvidence.input?.contextCommitSha}) != commitSha (${commitSha}).`,
    );
  }

  if (!Array.isArray(raw.observations) || raw.observations.length === 0) {
    throw new Error('binding.local.json.observations: expected non-empty array.');
  }
  const observations = raw.observations.map((obs, idx) => {
    const label = `binding.local.json.observations[${idx}]`;
    const role = assertNonEmptyString(obs.role, `${label}.role`);
    const status = assertNonEmptyString(obs.status, `${label}.status`);
    const obsRuleId = assertNonEmptyString(obs.ruleId, `${label}.ruleId`);
    const obsTier = assertAllowedTier(obs.tier, `${label}.tier`);
    const typeName = assertNonEmptyString(obs.typeName, `${label}.typeName`);
    const methodName = assertNonEmptyString(obs.methodName, `${label}.methodName`);
    const sourceFileSha256 = assertHex64(obs.sourceFileSha256, `${label}.sourceFileSha256`);
    const allowPartialNulls = obsTier === 'Tier4Unknown' && status !== 'profile-shape-supported';
    const methodSyntaxSha256 =
      obs.methodSyntaxSha256 == null && allowPartialNulls
        ? null
        : assertHex64(obs.methodSyntaxSha256, `${label}.methodSyntaxSha256`);
    const span =
      obs.span == null && allowPartialNulls
        ? null
        : validateSpan(obs.span, `${label}.span`);
    return {
      role,
      status,
      ruleId: obsRuleId,
      tier: obsTier,
      typeName,
      methodName,
      sourceFileSha256,
      methodSyntaxSha256,
      span,
    };
  });

  if (!Array.isArray(raw.parameters)) {
    throw new Error('binding.local.json.parameters: expected array.');
  }
  const parameters = raw.parameters.map((param, idx) => {
    const label = `binding.local.json.parameters[${idx}]`;
    return {
      status: assertNonEmptyString(param.status, `${label}.status`),
      sourceName: assertNonEmptyString(param.sourceName, `${label}.sourceName`),
      sourceOrdinal: assertSafeNonNegativeInt(param.sourceOrdinal, `${label}.sourceOrdinal`),
      sourceType: assertNonEmptyString(param.sourceType, `${label}.sourceType`),
      sqlObjectId: assertNonEmptyString(param.sqlObjectId, `${label}.sqlObjectId`),
      sqlName: assertNonEmptyString(param.sqlName, `${label}.sqlName`),
      sqlOrdinal: assertSafeNonNegativeInt(param.sqlOrdinal, `${label}.sqlOrdinal`),
      declaredSqlType: assertNonEmptyString(param.declaredSqlType, `${label}.declaredSqlType`),
      ruleId: assertNonEmptyString(param.ruleId, `${label}.ruleId`),
      tier: assertAllowedTier(param.tier, `${label}.tier`),
      sourceSpan: validateSpan(param.sourceSpan, `${label}.sourceSpan`),
      sqlSpan: validateSpan(param.sqlSpan, `${label}.sqlSpan`),
    };
  });

  if (!Array.isArray(sqlEvidence.objects)) {
    throw new Error('binding.local.json.sqlEvidence.objects: expected array.');
  }
  const sqlObjects = sqlEvidence.objects.map((obj, idx) => {
    const label = `binding.local.json.sqlEvidence.objects[${idx}]`;
    return {
      id: assertNonEmptyString(obj.id, `${label}.id`),
      kind: assertNonEmptyString(obj.kind, `${label}.kind`),
      schema: assertNonEmptyString(obj.schema, `${label}.schema`),
      name: assertNonEmptyString(obj.name, `${label}.name`),
      ruleId: assertNonEmptyString(obj.ruleId, `${label}.ruleId`),
      tier: assertAllowedTier(obj.tier, `${label}.tier`),
      span: validateSpan(obj.span, `${label}.span`),
      parameterCount: Array.isArray(obj.parameters) ? obj.parameters.length : 0,
      columnCount: Array.isArray(obj.table?.columns) ? obj.table.columns.length : null,
      resultShapeCompleteness: obj.resultShape?.completeness || null,
      resultShapeUnknownReason: obj.resultShape?.unknownReason || null,
    };
  });

  if (!Array.isArray(sqlEvidence.dependencies)) {
    throw new Error('binding.local.json.sqlEvidence.dependencies: expected array.');
  }
  const sqlDependencies = sqlEvidence.dependencies.map(
    (dep, idx) => {
      const label = `binding.local.json.sqlEvidence.dependencies[${idx}]`;
      return {
        sourceId: assertNonEmptyString(dep.sourceId, `${label}.sourceId`),
        targetId: typeof dep.targetId === 'string' ? dep.targetId : null,
        kind: assertNonEmptyString(dep.kind, `${label}.kind`),
        schema: assertNonEmptyString(dep.schema, `${label}.schema`),
        name: assertNonEmptyString(dep.name, `${label}.name`),
        resolution: assertNonEmptyString(dep.resolution, `${label}.resolution`),
        ruleId: assertNonEmptyString(dep.ruleId, `${label}.ruleId`),
        tier: assertAllowedTier(dep.tier, `${label}.tier`),
        span: validateSpan(dep.span, `${label}.span`),
      };
    },
  );

  if (!Array.isArray(raw.gaps)) {
    throw new Error('binding.local.json.gaps: expected array.');
  }
  const sourceGaps = raw.gaps.map((gap, idx) => {
    const label = `binding.local.json.gaps[${idx}]`;
    return {
      scope: 'source-binding',
      kind: assertNonEmptyString(gap.kind, `${label}.kind`),
      ruleId: assertNonEmptyString(gap.ruleId, `${label}.ruleId`),
      tier: assertAllowedTier(gap.tier, `${label}.tier`),
      role: typeof gap.role === 'string' ? gap.role : null,
      span: gap.span ? validateSpan(gap.span, `${label}.span`) : null,
    };
  });

  if (!Array.isArray(sqlEvidence.gaps)) {
    throw new Error('binding.local.json.sqlEvidence.gaps: expected array.');
  }
  const sqlGaps = sqlEvidence.gaps.map((gap, idx) => {
    const label = `binding.local.json.sqlEvidence.gaps[${idx}]`;
    return {
      scope: 'sql-selection',
      kind: assertNonEmptyString(gap.kind, `${label}.kind`),
      ruleId: assertNonEmptyString(gap.ruleId, `${label}.ruleId`),
      tier: assertAllowedTier(gap.tier, `${label}.tier`),
      role: null,
      span: gap.span ? validateSpan(gap.span, `${label}.span`) : null,
    };
  });

  return {
    kind: 'source-binding',
    fixtureDigest: bindingSha256,
    bindingSha256,
    version: raw.version,
    visibility: raw.visibility,
    repository,
    commitSha,
    profile,
    dispatchValuesOrigin,
    template: {
      databaseOwner,
      objectQualifier,
      valuesOrigin,
    },
    coverage,
    verdict,
    status,
    procedureName: typeof raw.procedureName === 'string' ? raw.procedureName : null,
    sqlObjectId: typeof raw.sqlObjectId === 'string' ? raw.sqlObjectId : null,
    ruleId,
    tier,
    extractorVersion,
    provenance: {
      generatorSha256,
      boundedInputSha256,
      sourceParserVersion: assertNonEmptyString(raw.sourceParserVersion, 'binding.local.json.sourceParserVersion'),
      sourceParserSha256,
      sqlEvidenceSha256,
      sqlGeneratorSha256,
      sqlParserVersion: assertNonEmptyString(sqlEvidence.parserVersion, 'binding.local.json.sqlEvidence.parserVersion'),
      sqlParserSha256,
      sqlClaimLevel: assertNonEmptyString(sqlEvidence.claimLevel, 'binding.local.json.sqlEvidence.claimLevel'),
    },
    observations,
    parameters,
    sqlObjects,
    sqlDependencies,
    sourceGaps,
    sqlGaps,
    limitations: [
      ...(Array.isArray(raw.limitations) ? raw.limitations : []),
      ...(Array.isArray(sqlEvidence.limitations) ? sqlEvidence.limitations : []),
    ],
  };
}
