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

/**
 * Materializes both a closed Archify Data Flow v1 IR and a complementary Explainer v1
 * Markdown draft referencing that IR via relative `@diagram dataflow source=...`,
 * runs offline `validate` + `finalize` for both (explicitly passing `--browser-check`
 * for Explainer), refuses any input mutation or auto-repair on either input file, and
 * writes a single unified run-record.json outside the deterministic ledger/bundle.
 */
export function renderWebFormsPairWithArchify({
  outDir,
  provenanceBundle,
  dataflowIrText,
  explainerMarkdownText,
  archifyBinPath,
  qualityProfile = 'showcase',
  dataflowIrFilename = 'slice-dataflow.json',
  dataflowHtmlFilename = 'slice-dataflow.html',
  explainerMdFilename = 'slice-explainer.archify.md',
  explainerHtmlFilename = 'slice-explainer.html',
  forbiddenHtmlSubstrings = ['>async batch<', '"async batch"'],
}) {
  if (!archifyBinPath || !fs.existsSync(archifyBinPath)) {
    throw new Error(`Archify CLI not found at "${archifyBinPath}".`);
  }

  const resolvedOut = path.resolve(outDir);
  const renderDir = path.join(resolvedOut, 'render');
  const diagramReceiptsDir = path.join(renderDir, 'receipts-dataflow');
  const explainerReceiptsDir = path.join(renderDir, 'receipts-explainer');
  fs.mkdirSync(diagramReceiptsDir, { recursive: true });
  fs.mkdirSync(explainerReceiptsDir, { recursive: true });

  const expectedGeneratorSha = provenanceBundle.generatorSha256;
  const expectedBoundedInputSha = provenanceBundle.boundedInputSha256;
  const expectedLedgerSha = provenanceBundle.evidenceLedgerSha256;
  const expectedIrSha = provenanceBundle.dataflowIrSha256;
  const expectedMdSha = provenanceBundle.explainerMarkdownSha256;

  for (const [name, value] of [
    ['generatorSha256', expectedGeneratorSha],
    ['boundedInputSha256', expectedBoundedInputSha],
    ['evidenceLedgerSha256', expectedLedgerSha],
    ['dataflowIrSha256', expectedIrSha],
    ['explainerMarkdownSha256', expectedMdSha],
  ]) {
    if (!value || !/^[0-9a-f]{64}$/.test(value)) {
      throw new Error(`Bundle is missing a valid 64-char hex ${name}.`);
    }
  }

  const actualIrShaBefore = sha256Hex(dataflowIrText);
  if (actualIrShaBefore !== expectedIrSha) {
    throw new Error(`Dataflow IR digest mismatch before render: expected ${expectedIrSha}, got ${actualIrShaBefore}.`);
  }
  const actualMdShaBefore = sha256Hex(explainerMarkdownText);
  if (actualMdShaBefore !== expectedMdSha) {
    throw new Error(`Explainer markdown digest mismatch before render: expected ${expectedMdSha}, got ${actualMdShaBefore}.`);
  }

  const archifyVersion = readArchifyVersion(archifyBinPath);
  const archifyCliSha256 = sha256Hex(fs.readFileSync(archifyBinPath));

  const irPath = path.join(renderDir, dataflowIrFilename);
  const dataflowHtmlPath = path.join(renderDir, dataflowHtmlFilename);
  const mdPath = path.join(renderDir, explainerMdFilename);
  const explainerHtmlPath = path.join(renderDir, explainerHtmlFilename);

  fs.writeFileSync(irPath, dataflowIrText, 'utf8');
  fs.writeFileSync(mdPath, explainerMarkdownText, 'utf8');

  // 1. Validate & finalize standalone Data Flow v1
  const valDf = runArchifyCli(
    archifyBinPath,
    ['validate', 'dataflow', irPath, '--json', '--with-layout', '--quality', qualityProfile],
    renderDir,
  );
  if (valDf.status !== 0) {
    throw new Error(`Archify validate dataflow failed (exit ${valDf.status}): ${valDf.stderr || valDf.stdout}`);
  }
  const valDfReceipt = valDf.stdout.trim() ? JSON.parse(valDf.stdout) : null;

  const finDf = runArchifyCli(
    archifyBinPath,
    [
      'finalize',
      'dataflow',
      irPath,
      dataflowHtmlPath,
      '--quality',
      qualityProfile,
      '--no-update-notice',
      '--json',
      '--out-dir',
      diagramReceiptsDir,
    ],
    renderDir,
  );
  const finDfReceipt = finDf.stdout.trim() ? JSON.parse(finDf.stdout) : null;
  if (finDfReceipt?.autoRepair) {
    throw new Error('Refused: Archify finalize dataflow reported citation autoRepair.');
  }
  if (finDf.status !== 0 || finDfReceipt?.status !== 'pass') {
    throw new Error(
      `Archify finalize dataflow did not pass (exit ${finDf.status}, status=${finDfReceipt?.status}): ${finDf.stderr || finDf.stdout}`,
    );
  }
  if (!fs.existsSync(dataflowHtmlPath)) {
    throw new Error(`Archify finalize dataflow did not produce ${dataflowHtmlFilename}.`);
  }

  // 2. Validate & finalize Explainer v1 (explicitly requesting --browser-check!)
  const valExp = runArchifyCli(
    archifyBinPath,
    ['validate', 'explainer', mdPath, '--json', '--quality', qualityProfile],
    renderDir,
  );
  if (valExp.status !== 0) {
    throw new Error(`Archify validate explainer failed (exit ${valExp.status}): ${valExp.stderr || valExp.stdout}`);
  }
  const valExpReceipt = valExp.stdout.trim() ? JSON.parse(valExp.stdout) : null;

  const finExp = runArchifyCli(
    archifyBinPath,
    [
      'finalize',
      'explainer',
      mdPath,
      explainerHtmlPath,
      '--browser-check',
      '--quality',
      qualityProfile,
      '--no-update-notice',
      '--json',
      '--out-dir',
      explainerReceiptsDir,
    ],
    renderDir,
  );
  const finExpReceipt = finExp.stdout.trim() ? JSON.parse(finExp.stdout) : null;
  if (finExpReceipt?.autoRepair) {
    throw new Error('Refused: Archify finalize explainer reported citation autoRepair.');
  }
  if (finExp.status !== 0 || finExpReceipt?.status !== 'pass') {
    throw new Error(
      `Archify finalize explainer did not pass (exit ${finExp.status}, status=${finExpReceipt?.status}): ${finExp.stderr || finExp.stdout}`,
    );
  }
  if (!fs.existsSync(explainerHtmlPath)) {
    throw new Error(`Archify finalize explainer did not produce ${explainerHtmlFilename}.`);
  }

  // 3. Reject any input byte mutation on either materialized input
  const actualIrShaAfter = sha256Hex(fs.readFileSync(irPath));
  if (actualIrShaAfter !== expectedIrSha) {
    throw new Error(`Refused: Archify modified ${dataflowIrFilename} bytes during render.`);
  }
  const actualMdShaAfter = sha256Hex(fs.readFileSync(mdPath));
  if (actualMdShaAfter !== expectedMdSha) {
    throw new Error(`Refused: Archify modified ${explainerMdFilename} bytes during render.`);
  }

  const dfHtmlBytes = fs.readFileSync(dataflowHtmlPath);
  const dfHtmlText = dfHtmlBytes.toString('utf8');
  const expHtmlBytes = fs.readFileSync(explainerHtmlPath);
  const expHtmlText = expHtmlBytes.toString('utf8');

  for (const forbidden of forbiddenHtmlSubstrings) {
    if (dfHtmlText.includes(forbidden)) {
      throw new Error(`Refused: delivered dataflow HTML contains forbidden misleading label "${forbidden}".`);
    }
    if (expHtmlText.includes(forbidden)) {
      throw new Error(`Refused: delivered explainer HTML contains forbidden misleading label "${forbidden}".`);
    }
  }

  const runRecord = {
    schemaVersion: 'tracemap-archify-webforms-run-record/1',
    visibility: provenanceBundle.visibility,
    note: 'Local-only execution metadata and rendered HTML digests are kept separate from deterministic IR, Explainer source, and evidence-ledger artifacts.',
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
    inputExplainerSha256Before: actualMdShaBefore,
    inputExplainerSha256After: actualMdShaAfter,
    inputExplainerUnmodified: actualMdShaBefore === actualMdShaAfter,
    dataflow: {
      validateStatus: valDfReceipt?.status || 'ok',
      finalizeStatus: finDfReceipt?.status || 'ok',
      finalizeGates: finDfReceipt?.gates || null,
      deliveredHtml: {
        relativePath: `render/${dataflowHtmlFilename}`,
        sha256: sha256Hex(dfHtmlBytes),
        bytes: dfHtmlBytes.byteLength,
      },
    },
    explainer: {
      browserCheckRequested: true,
      validateStatus: valExpReceipt?.status || 'ok',
      finalizeStatus: finExpReceipt?.status || 'ok',
      finalizeGates: finExpReceipt?.gates || null,
      deliveredHtml: {
        relativePath: `render/${explainerHtmlFilename}`,
        sha256: sha256Hex(expHtmlBytes),
        bytes: expHtmlBytes.byteLength,
      },
    },
  };

  const runRecordPath = path.join(renderDir, 'run-record.json');
  fs.writeFileSync(runRecordPath, canonicalJson(runRecord, { pretty: true }), 'utf8');

  return {
    runRecord,
    runRecordPath,
    irPath,
    dataflowHtmlPath,
    mdPath,
    explainerHtmlPath,
  };
}
