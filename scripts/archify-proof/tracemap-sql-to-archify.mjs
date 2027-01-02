#!/usr/bin/env node
/**
 * TraceMap Proof #2: Zero-dependency Node ESM projection from TraceMap SQL evidence
 * (native scan-manifest.json + facts.ndjson + optional public-slice.json OR separately
 * admitted local-only sqlserver-source-binding/1 binding.local.json) to Archify
 * Data Flow v1 + companion provenance-bearing evidence ledger.
 *
 * Non-authority contract: TraceMap canonical facts and bounded reports remain authoritative.
 * Archify is an optional, replaceable visualization consumer.
 */

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { emitDataflowAndLedger } from './lib/emit-dataflow.mjs';
import { projectNativeSqlScan, projectSourceBinding } from './lib/project-sql.mjs';
import { renderDiagramWithArchify } from './lib/render.mjs';
import { loadSourceBindingEvidence, loadSqlScanEvidence } from './lib/sql-evidence.mjs';
import {
  canonicalJson,
  decodeStrictUtf8,
  ordinalCompare,
  parseStrictJson,
  sha256Hex,
} from './lib/strict-json.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

export const SQL_GENERATOR_VERSION = 'tracemap-archify-proof2/0.1.0';

const SQL_GENERATOR_SOURCE_FILES = Object.freeze([
  'lib/emit-dataflow.mjs',
  'lib/project-sql.mjs',
  'lib/render.mjs',
  'lib/sql-evidence.mjs',
  'lib/strict-json.mjs',
  'tracemap-sql-to-archify.mjs',
]);

export function computeSqlGeneratorSha256() {
  const entries = {};
  for (const rel of [...SQL_GENERATOR_SOURCE_FILES].sort(ordinalCompare)) {
    const abs = path.join(__dirname, rel);
    entries[rel] = sha256Hex(fs.readFileSync(abs));
  }
  return sha256Hex(canonicalJson(entries));
}

export function verifySqlBundleDirectory(bundleDir) {
  const resolved = path.resolve(bundleDir);
  const ledgerPath = path.join(resolved, 'evidence-ledger.json');
  const bundlePath = path.join(resolved, 'provenance-bundle.json');
  if (!fs.existsSync(ledgerPath) || !fs.existsSync(bundlePath)) {
    throw new Error('Bundle verification requires evidence-ledger.json and provenance-bundle.json.');
  }

  const ledgerBytes = fs.readFileSync(ledgerPath);
  const bundleBytes = fs.readFileSync(bundlePath);
  const ledger = parseStrictJson(decodeStrictUtf8(ledgerBytes, 'evidence-ledger.json'), 'evidence-ledger.json');
  const bundle = parseStrictJson(decodeStrictUtf8(bundleBytes, 'provenance-bundle.json'), 'provenance-bundle.json');

  const actualLedgerSha = sha256Hex(ledgerBytes);
  if (bundle.evidenceLedgerSha256 !== actualLedgerSha) {
    throw new Error(
      `Tamper detected: bundle.evidenceLedgerSha256 (${bundle.evidenceLedgerSha256}) != actual (${actualLedgerSha}).`,
    );
  }

  const recomputedIrText = canonicalJson(bundle.dataflowIr, { pretty: true });
  const actualIrSha = sha256Hex(recomputedIrText);
  if (bundle.dataflowIrSha256 !== actualIrSha) {
    throw new Error(
      `Tamper detected: bundle.dataflowIrSha256 (${bundle.dataflowIrSha256}) != payload (${actualIrSha}).`,
    );
  }
  if (ledger.dataflowIr?.sha256 !== actualIrSha) {
    throw new Error(
      `Tamper detected: ledger.dataflowIr.sha256 (${ledger.dataflowIr?.sha256}) != payload (${actualIrSha}).`,
    );
  }
  if (ledger.generator?.sha256 !== bundle.generatorSha256) {
    throw new Error('Tamper detected: generatorSha256 mismatch between bundle and ledger.');
  }
  if (ledger.boundedInput?.sha256 !== bundle.boundedInputSha256) {
    throw new Error('Tamper detected: boundedInputSha256 mismatch between bundle and ledger.');
  }
  if (ledger.visibility !== bundle.visibility) {
    throw new Error('Tamper detected: visibility mismatch between bundle and ledger.');
  }

  const irFile = path.join(resolved, 'render', 'dataflow.json');
  if (fs.existsSync(irFile)) {
    const materializedSha = sha256Hex(fs.readFileSync(irFile));
    if (materializedSha !== actualIrSha) {
      throw new Error(
        `Tamper detected: render/dataflow.json (${materializedSha}) != bundle payload (${actualIrSha}).`,
      );
    }
  }

  const runRecordFile = path.join(resolved, 'render', 'run-record.json');
  if (fs.existsSync(runRecordFile)) {
    const runRecord = parseStrictJson(
      decodeStrictUtf8(fs.readFileSync(runRecordFile), 'render/run-record.json'),
      'render/run-record.json',
    );
    if (runRecord.generatorSha256 !== bundle.generatorSha256) {
      throw new Error('Tamper detected: render/run-record.json generatorSha256 mismatch.');
    }
    if (runRecord.boundedInputSha256 !== bundle.boundedInputSha256) {
      throw new Error('Tamper detected: render/run-record.json boundedInputSha256 mismatch.');
    }
    if (runRecord.evidenceLedgerSha256 !== actualLedgerSha) {
      throw new Error('Tamper detected: render/run-record.json evidenceLedgerSha256 mismatch.');
    }
    if (runRecord.inputIrSha256After !== actualIrSha) {
      throw new Error('Tamper detected: render/run-record.json inputIrSha256After mismatch.');
    }
  }

  return {
    ok: true,
    mode: bundle.mode,
    visibility: bundle.visibility,
    generatorSha256: bundle.generatorSha256,
    boundedInputSha256: bundle.boundedInputSha256,
    evidenceLedgerSha256: actualLedgerSha,
    dataflowIrSha256: actualIrSha,
  };
}

export function generateSqlProofArtifacts({
  mode,
  scanDir = null,
  sliceReceiptPath = null,
  bindingJsonPath = null,
  outDir,
  title = null,
  maxNodes = 12,
  maxFlows = 18,
  qualityProfile = 'showcase',
  portableOutput = 'reports/sql-evidence-dataflow.html',
  expectedFixtureDigest = null,
  render = false,
  archifyBin = null,
}) {
  if (mode !== 'native-scan' && mode !== 'source-binding') {
    throw new Error(`Invalid mode "${mode}"; expected "native-scan" or "source-binding".`);
  }

  const resolvedOut = path.resolve(outDir);
  if (fs.existsSync(resolvedOut)) {
    const existing = fs.readdirSync(resolvedOut);
    if (existing.length > 0) {
      throw new Error(`Refused to overwrite non-empty output directory: ${resolvedOut}`);
    }
  } else {
    fs.mkdirSync(resolvedOut, { recursive: true });
  }

  let evidence;
  let projection;
  if (mode === 'native-scan') {
    if (!scanDir) throw new Error('--scan-dir is required for --mode native-scan.');
    evidence = loadSqlScanEvidence(scanDir, {
      sliceReceiptPath,
      expectedFixtureDigest,
    });
    projection = projectNativeSqlScan(evidence, { maxNodes, maxFlows, title });
  } else {
    if (!bindingJsonPath) throw new Error('--binding-json is required for --mode source-binding.');
    evidence = loadSourceBindingEvidence(bindingJsonPath, { expectedFixtureDigest });
    projection = projectSourceBinding(evidence, { title });
  }

  const generatorSha256 = computeSqlGeneratorSha256();
  const emitted = emitDataflowAndLedger(projection, {
    generatorSha256,
    generatorVersion: SQL_GENERATOR_VERSION,
    portableOutput,
    qualityProfile,
    trustedFixtureDigestVerified: Boolean(expectedFixtureDigest),
  });

  const ledgerPath = path.join(resolvedOut, 'evidence-ledger.json');
  const bundlePath = path.join(resolvedOut, 'provenance-bundle.json');
  fs.writeFileSync(ledgerPath, emitted.evidenceLedgerText, 'utf8');
  fs.writeFileSync(bundlePath, emitted.provenanceBundleText, 'utf8');

  let renderResult = null;
  if (render) {
    renderResult = renderDiagramWithArchify({
      outDir: resolvedOut,
      provenanceBundle: emitted.provenanceBundle,
      diagramType: 'dataflow',
      irText: emitted.dataflowIrText,
      irShaField: 'dataflowIrSha256',
      irFilename: 'dataflow.json',
      htmlFilename: 'sql-evidence-dataflow.html',
      archifyBinPath: archifyBin,
      qualityProfile,
      forbiddenHtmlSubstrings: ['>async batch<', '"async batch"'],
    });
  }

  const verification = verifySqlBundleDirectory(resolvedOut);

  return {
    outDir: resolvedOut,
    mode,
    visibility: projection.visibility,
    fixtureDigest: evidence.fixtureDigest,
    generatorSha256,
    boundedInputSha256: emitted.boundedInputSha256,
    dataflowIrSha256: emitted.dataflowIrSha256,
    evidenceLedgerSha256: emitted.evidenceLedgerSha256,
    provenanceBundleSha256: emitted.provenanceBundleSha256,
    ledgerPath,
    bundlePath,
    verification,
    renderResult,
    summary: {
      mode,
      visibility: projection.visibility,
      stageCount: emitted.dataflowIr.stages.length,
      nodeCount: emitted.dataflowIr.nodes.length,
      flowCount: emitted.dataflowIr.flows.length,
    },
  };
}

function parseCliArgs(argv) {
  const opts = {
    mode: null,
    render: false,
    verifyBundle: null,
    maxNodes: 12,
    maxFlows: 18,
    quality: 'showcase',
    portableOutput: 'reports/sql-evidence-dataflow.html',
  };
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (arg === '--help' || arg === '-h') {
      opts.help = true;
      continue;
    }
    if (arg === '--render') {
      opts.render = true;
      continue;
    }
    const next = argv[i + 1];
    if (next === undefined || next.startsWith('--')) {
      throw new Error(`Missing value for option ${arg}.`);
    }
    switch (arg) {
      case '--mode':
        opts.mode = next;
        break;
      case '--scan-dir':
        opts.scanDir = next;
        break;
      case '--slice-receipt':
        opts.sliceReceiptPath = next;
        break;
      case '--binding-json':
        opts.bindingJsonPath = next;
        break;
      case '--out-dir':
        opts.outDir = next;
        break;
      case '--title':
        opts.title = next;
        break;
      case '--max-nodes':
        opts.maxNodes = Number.parseInt(next, 10);
        break;
      case '--max-flows':
        opts.maxFlows = Number.parseInt(next, 10);
        break;
      case '--quality':
        if (next !== 'standard' && next !== 'showcase') {
          throw new Error(`Invalid --quality "${next}"; expected standard or showcase.`);
        }
        opts.quality = next;
        break;
      case '--portable-output':
        opts.portableOutput = next;
        break;
      case '--expected-fixture-digest':
        opts.expectedFixtureDigest = next;
        break;
      case '--archify-bin':
        opts.archifyBin = next;
        break;
      case '--verify-bundle':
        opts.verifyBundle = next;
        break;
      default:
        throw new Error(`Unknown option: ${arg}`);
    }
    i += 1;
  }
  return opts;
}

function usage() {
  return [
    'Usage:',
    '  node tracemap-sql-to-archify.mjs --mode native-scan --scan-dir <dir> --out-dir <fresh-dir>',
    '       [--slice-receipt <public-slice.json>] [--max-nodes 12] [--max-flows 18]',
    '       [--quality showcase|standard] [--expected-fixture-digest <sha256>]',
    '       [--render --archify-bin <path/to/archify.mjs>]',
    '  node tracemap-sql-to-archify.mjs --mode source-binding --binding-json <binding.local.json> --out-dir <fresh-dir>',
    '       [--quality showcase|standard] [--expected-fixture-digest <sha256>]',
    '       [--render --archify-bin <path/to/archify.mjs>]',
    '  node tracemap-sql-to-archify.mjs --verify-bundle <out-dir>',
  ].join('\n');
}

function main() {
  const opts = parseCliArgs(process.argv.slice(2));
  if (opts.help || process.argv.length <= 2) {
    console.log(usage());
    return;
  }

  if (opts.verifyBundle) {
    const result = verifySqlBundleDirectory(opts.verifyBundle);
    console.log(canonicalJson(result, { pretty: true }));
    return;
  }

  if (!opts.mode) throw new Error('--mode (native-scan|source-binding) is required.');
  if (!opts.outDir) throw new Error('--out-dir is required.');

  const result = generateSqlProofArtifacts({
    mode: opts.mode,
    scanDir: opts.scanDir || null,
    sliceReceiptPath: opts.sliceReceiptPath || null,
    bindingJsonPath: opts.bindingJsonPath || null,
    outDir: opts.outDir,
    title: opts.title || null,
    maxNodes: opts.maxNodes,
    maxFlows: opts.maxFlows,
    qualityProfile: opts.quality,
    portableOutput: opts.portableOutput,
    expectedFixtureDigest: opts.expectedFixtureDigest || null,
    render: opts.render,
    archifyBin: opts.archifyBin || null,
  });

  console.log(
    canonicalJson(
      {
        mode: result.mode,
        visibility: result.visibility,
        fixtureDigest: result.fixtureDigest,
        generatorSha256: result.generatorSha256,
        boundedInputSha256: result.boundedInputSha256,
        dataflowIrSha256: result.dataflowIrSha256,
        evidenceLedgerSha256: result.evidenceLedgerSha256,
        provenanceBundleSha256: result.provenanceBundleSha256,
        summary: result.summary,
        rendered: Boolean(result.renderResult),
        finalizeStatus: result.renderResult?.runRecord?.finalizeStatus || null,
        deliveredHtmlSha256: result.renderResult?.runRecord?.deliveredHtml?.sha256 || null,
      },
      { pretty: true },
    ),
  );
}

if (process.argv[1] && path.resolve(process.argv[1]) === __filename) {
  try {
    main();
  } catch (error) {
    console.error(`error: ${error.message}`);
    process.exit(1);
  }
}
