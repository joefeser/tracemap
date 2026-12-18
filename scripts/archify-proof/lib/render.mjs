import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import {
  canonicalJson,
  decodeStrictUtf8,
  parseStrictJson,
  sha256Hex,
} from './strict-json.mjs';

const MAX_BUFFER = 64 * 1024 * 1024;

function readArchifyVersion(archifyBinPath) {
  const pkgPath = path.resolve(path.dirname(archifyBinPath), '..', 'package.json');
  if (!fs.existsSync(pkgPath)) {
    throw new Error(`Unable to locate Archify package.json next to ${archifyBinPath}`);
  }
  const pkg = parseStrictJson(decodeStrictUtf8(fs.readFileSync(pkgPath), 'archify/package.json'), 'archify/package.json');
  return typeof pkg.version === 'string' ? pkg.version : 'unknown';
}

function runArchifyCli(archifyBinPath, args, cwd) {
  const env = {
    ...process.env,
    ARCHIFY_UPDATE_CHECK_DISABLED: '1',
    ARCHIFY_UPDATE_NOTICE_DISABLED: '1',
  };
  const result = spawnSync(process.execPath, [archifyBinPath, ...args], {
    cwd,
    env,
    encoding: 'utf8',
    maxBuffer: MAX_BUFFER,
  });
  if (result.error) {
    throw new Error(`Archify invocation failed (${args[0]}): ${result.error.message}`);
  }
  return result;
}

/**
 * Materializes a closed Archify IR (architecture or dataflow) from a verified provenance
 * bundle, runs offline validate + finalize (with ARCHIFY_UPDATE_CHECK_DISABLED=1 on the
 * parent), verifies input IR bytes were not mutated (rejecting citation auto-repair), and
 * writes a separate run-record.json outside the deterministic ledger/bundle.
 */
export function renderDiagramWithArchify({
  outDir,
  provenanceBundle,
  diagramType,
  irText,
  irShaField,
  irFilename,
  htmlFilename,
  archifyBinPath,
  qualityProfile = 'showcase',
  forbiddenHtmlSubstrings = [],
}) {
  if (diagramType !== 'architecture' && diagramType !== 'dataflow') {
    throw new Error(`Unsupported Archify diagramType "${diagramType}".`);
  }
  if (!archifyBinPath || !fs.existsSync(archifyBinPath)) {
    throw new Error(`Archify CLI not found at "${archifyBinPath}".`);
  }

  const resolvedOut = path.resolve(outDir);
  const renderDir = path.join(resolvedOut, 'render');
  const receiptsDir = path.join(renderDir, 'receipts');
  fs.mkdirSync(receiptsDir, { recursive: true });

  const archifyVersion = readArchifyVersion(archifyBinPath);
  const archifyCliSha256 = sha256Hex(fs.readFileSync(archifyBinPath));
  const irPath = path.join(renderDir, irFilename);
  const htmlPath = path.join(renderDir, htmlFilename);

  // Verify bundle provenance fields and IR payload hash before writing
  const expectedGeneratorSha = provenanceBundle.generatorSha256;
  const expectedBoundedInputSha = provenanceBundle.boundedInputSha256;
  const expectedLedgerSha = provenanceBundle.evidenceLedgerSha256;
  const expectedIrSha = provenanceBundle[irShaField];
  if (!expectedGeneratorSha || !/^[0-9a-f]{64}$/.test(expectedGeneratorSha)) {
    throw new Error('Bundle is missing a valid 64-char hex generatorSha256.');
  }
  if (!expectedBoundedInputSha || !/^[0-9a-f]{64}$/.test(expectedBoundedInputSha)) {
    throw new Error('Bundle is missing a valid 64-char hex boundedInputSha256.');
  }
  if (!expectedIrSha || !/^[0-9a-f]{64}$/.test(expectedIrSha)) {
    throw new Error(`Bundle is missing a valid 64-char hex ${irShaField}.`);
  }
  const actualIrShaBefore = sha256Hex(irText);
  if (actualIrShaBefore !== expectedIrSha) {
    throw new Error(`Bundle IR digest mismatch before render: expected ${expectedIrSha}, got ${actualIrShaBefore}.`);
  }

  fs.writeFileSync(irPath, irText, 'utf8');

  // 1. Validate with layout
  const validateResult = runArchifyCli(
    archifyBinPath,
    ['validate', diagramType, irPath, '--json', '--with-layout', '--quality', qualityProfile],
    renderDir,
  );
  const validateReceipt = validateResult.stdout.trim()
    ? JSON.parse(validateResult.stdout)
    : null;
  if (validateResult.status !== 0) {
    throw new Error(
      `Archify validate failed (exit ${validateResult.status}): ${validateResult.stderr || validateResult.stdout}`,
    );
  }

  // 2. Finalize (deliver + check --require-provenance + browser-check --require-provenance)
  const finalizeResult = runArchifyCli(
    archifyBinPath,
    [
      'finalize',
      diagramType,
      irPath,
      htmlPath,
      '--quality',
      qualityProfile,
      '--no-update-notice',
      '--json',
      '--out-dir',
      receiptsDir,
    ],
    renderDir,
  );

  // 3. Reject any input mutation (including Archify autoRepair of source citations!)
  const actualIrShaAfter = sha256Hex(fs.readFileSync(irPath));
  if (actualIrShaAfter !== expectedIrSha) {
    throw new Error(
      `Refused: Archify finalize modified the input IR bytes (before=${expectedIrSha}, after=${actualIrShaAfter}).`,
    );
  }

  const finalizeReceipt = finalizeResult.stdout.trim()
    ? JSON.parse(finalizeResult.stdout)
    : null;

  if (finalizeReceipt && finalizeReceipt.autoRepair) {
    throw new Error('Refused: Archify finalize reported citation autoRepair; regenerate from canonical TraceMap facts.');
  }

  if (finalizeResult.status !== 0 || finalizeReceipt?.status !== 'pass') {
    throw new Error(
      `Archify finalize did not pass (exit ${finalizeResult.status}, status=${finalizeReceipt?.status}): ${finalizeResult.stderr || finalizeResult.stdout}`,
    );
  }

  if (!fs.existsSync(htmlPath)) {
    throw new Error(`Archify finalize exited 0 but did not produce ${htmlFilename}.`);
  }

  const htmlBytes = fs.readFileSync(htmlPath);
  const htmlText = htmlBytes.toString('utf8');
  for (const forbidden of forbiddenHtmlSubstrings) {
    if (htmlText.includes(forbidden)) {
      throw new Error(`Refused: delivered HTML contains forbidden misleading label "${forbidden}".`);
    }
  }
  const htmlSha256 = sha256Hex(htmlBytes);

  const runRecord = {
    schemaVersion: 'tracemap-archify-run-record/1',
    note: 'Execution metadata and rendered HTML digests are kept separate from deterministic IR and evidence-ledger artifacts.',
    diagramType,
    generatorSha256: expectedGeneratorSha,
    boundedInputSha256: expectedBoundedInputSha,
    evidenceLedgerSha256: expectedLedgerSha,
    nodeVersion: process.versions.node,
    archifyVersion,
    archifyCliSha256,
    qualityProfile,
    offlineEnv: {
      ARCHIFY_UPDATE_CHECK_DISABLED: '1',
      ARCHIFY_UPDATE_NOTICE_DISABLED: '1',
    },
    inputIrSha256Before: actualIrShaBefore,
    inputIrSha256After: actualIrShaAfter,
    inputIrUnmodified: actualIrShaBefore === actualIrShaAfter,
    validateStatus: validateReceipt?.status || 'ok',
    finalizeStatus: finalizeReceipt?.status || 'ok',
    finalizeGates: finalizeReceipt?.gates || null,
    deliveredHtml: {
      relativePath: `render/${htmlFilename}`,
      sha256: htmlSha256,
      bytes: htmlBytes.byteLength,
    },
  };

  const runRecordPath = path.join(renderDir, 'run-record.json');
  fs.writeFileSync(runRecordPath, canonicalJson(runRecord, { pretty: true }), 'utf8');

  return {
    runRecord,
    runRecordPath,
    irPath,
    htmlPath,
    receiptsDir,
    validateReceipt,
    finalizeReceipt,
  };
}

/**
 * Backward-compatible Architecture v1 wrapper used by Proof #1.
 */
export function renderWithArchify({
  outDir,
  provenanceBundle,
  architectureIrText,
  archifyBinPath,
  qualityProfile = 'showcase',
}) {
  return renderDiagramWithArchify({
    outDir,
    provenanceBundle,
    diagramType: 'architecture',
    irText: architectureIrText,
    irShaField: 'architectureIrSha256',
    irFilename: 'architecture.json',
    htmlFilename: 'call-neighborhood.html',
    archifyBinPath,
    qualityProfile,
  });
}
