#!/usr/bin/env node
/**
 * TraceMap Proof #1: Zero-dependency Node ESM projection from existing TraceMap
 * scan-manifest.json + facts.ndjson to Archify Architecture v1 + companion
 * provenance-bearing evidence ledger.
 *
 * Non-authority contract: TraceMap canonical facts and reducers remain authoritative.
 * Archify is an optional, replaceable visualization consumer.
 */

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { emitArchitectureAndLedger } from './lib/emit-architecture.mjs';
import { loadScanEvidence } from './lib/evidence.mjs';
import { listSemanticCallers, projectCallerNeighborhood } from './lib/project.mjs';
import { renderWithArchify } from './lib/render.mjs';
import {
  canonicalJson,
  decodeStrictUtf8,
  ordinalCompare,
  parseStrictJson,
  sha256Hex,
} from './lib/strict-json.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

export const GENERATOR_VERSION = 'tracemap-archify-proof1/0.1.0';

const GENERATOR_SOURCE_FILES = Object.freeze([
  'lib/emit-architecture.mjs',
  'lib/evidence.mjs',
  'lib/project.mjs',
  'lib/render.mjs',
  'lib/strict-json.mjs',
  'tracemap-to-archify.mjs',
]);

export function computeGeneratorSha256() {
  const entries = {};
  for (const rel of [...GENERATOR_SOURCE_FILES].sort(ordinalCompare)) {
    const abs = path.join(__dirname, rel);
    entries[rel] = sha256Hex(fs.readFileSync(abs));
  }
  return sha256Hex(canonicalJson(entries));
}

export function verifyBundleDirectory(bundleDir) {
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

  const recomputedIrText = canonicalJson(bundle.architectureIr, { pretty: true });
  const actualIrSha = sha256Hex(recomputedIrText);
  if (bundle.architectureIrSha256 !== actualIrSha) {
    throw new Error(
      `Tamper detected: bundle.architectureIrSha256 (${bundle.architectureIrSha256}) != payload (${actualIrSha}).`,
    );
  }
  if (ledger.architectureIr?.sha256 !== actualIrSha) {
    throw new Error(
      `Tamper detected: ledger.architectureIr.sha256 (${ledger.architectureIr?.sha256}) != payload (${actualIrSha}).`,
    );
  }
  if (ledger.generator?.sha256 !== bundle.generatorSha256) {
    throw new Error('Tamper detected: generatorSha256 mismatch between bundle and ledger.');
  }
  if (ledger.boundedInput?.sha256 !== bundle.boundedInputSha256) {
    throw new Error('Tamper detected: boundedInputSha256 mismatch between bundle and ledger.');
  }

  const irFile = path.join(resolved, 'render', 'architecture.json');
  if (fs.existsSync(irFile)) {
    const materializedSha = sha256Hex(fs.readFileSync(irFile));
    if (materializedSha !== actualIrSha) {
      throw new Error(
        `Tamper detected: render/architecture.json (${materializedSha}) != bundle payload (${actualIrSha}).`,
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
    if (runRecord.inputIrSha256After !== actualIrSha) {
      throw new Error('Tamper detected: render/run-record.json inputIrSha256After mismatch.');
    }
  }

  return {
    ok: true,
    generatorSha256: bundle.generatorSha256,
    boundedInputSha256: bundle.boundedInputSha256,
    evidenceLedgerSha256: actualLedgerSha,
    architectureIrSha256: actualIrSha,
  };
}

export function generateProofArtifacts({
  scanDir,
  caller,
  project = null,
  outDir,
  maxComponents = 12,
  maxConnections = 18,
  qualityProfile = 'showcase',
  portableOutput = 'reports/call-neighborhood.html',
  expectedFixtureDigest = null,
  render = false,
  archifyBin = null,
}) {
  const resolvedOut = path.resolve(outDir);
  if (fs.existsSync(resolvedOut)) {
    const existing = fs.readdirSync(resolvedOut);
    if (existing.length > 0) {
      throw new Error(`Refused to overwrite non-empty output directory: ${resolvedOut}`);
    }
  } else {
    fs.mkdirSync(resolvedOut, { recursive: true });
  }

  const evidence = loadScanEvidence(scanDir, { expectedFixtureDigest });
  const projection = projectCallerNeighborhood(evidence, {
    caller,
    project,
    maxComponents,
    maxConnections,
  });

  const generatorSha256 = computeGeneratorSha256();
  const emitted = emitArchitectureAndLedger(projection, {
    generatorSha256,
    generatorVersion: GENERATOR_VERSION,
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
    renderResult = renderWithArchify({
      outDir: resolvedOut,
      provenanceBundle: emitted.provenanceBundle,
      architectureIrText: emitted.architectureIrText,
      archifyBinPath: archifyBin,
      qualityProfile,
    });
  }

  const verification = verifyBundleDirectory(resolvedOut);

  return {
    outDir: resolvedOut,
    fixtureDigest: evidence.fixtureDigest,
    generatorSha256,
    boundedInputSha256: emitted.boundedInputSha256,
    architectureIrSha256: emitted.architectureIrSha256,
    evidenceLedgerSha256: emitted.evidenceLedgerSha256,
    provenanceBundleSha256: emitted.provenanceBundleSha256,
    ledgerPath,
    bundlePath,
    verification,
    renderResult,
    summary: {
      caller: projection.caller.symbol,
      projectPath: projection.caller.projectPath,
      siteCounts: projection.siteCounts,
      componentCount: emitted.architectureIr.components.length,
      connectionCount: emitted.architectureIr.connections.length,
      omittedTargetCount: emitted.evidenceLedger.omissions.omittedTargetCount,
    },
  };
}

function parseCliArgs(argv) {
  const opts = {
    listCallers: false,
    render: false,
    verifyBundle: null,
    maxComponents: 12,
    maxConnections: 18,
    quality: 'showcase',
    portableOutput: 'reports/call-neighborhood.html',
  };
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (arg === '--help' || arg === '-h') {
      opts.help = true;
      continue;
    }
    if (arg === '--list-callers') {
      opts.listCallers = true;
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
      case '--scan-dir':
        opts.scanDir = next;
        break;
      case '--caller':
        opts.caller = next;
        break;
      case '--project':
        opts.project = next;
        break;
      case '--out-dir':
        opts.outDir = next;
        break;
      case '--max-components':
        opts.maxComponents = Number.parseInt(next, 10);
        break;
      case '--max-connections':
        opts.maxConnections = Number.parseInt(next, 10);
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
    '  node tracemap-to-archify.mjs --scan-dir <dir> --list-callers [--project <path>]',
    '  node tracemap-to-archify.mjs --scan-dir <dir> --caller <symbol> --out-dir <fresh-dir>',
    '       [--project <path>] [--max-components 12] [--max-connections 18]',
    '       [--quality showcase|standard] [--expected-fixture-digest <sha256>]',
    '       [--render --archify-bin <path/to/archify.mjs>]',
    '  node tracemap-to-archify.mjs --verify-bundle <out-dir>',
  ].join('\n');
}

function main() {
  const opts = parseCliArgs(process.argv.slice(2));
  if (opts.help || process.argv.length <= 2) {
    console.log(usage());
    return;
  }

  if (opts.verifyBundle) {
    const result = verifyBundleDirectory(opts.verifyBundle);
    console.log(canonicalJson(result, { pretty: true }));
    return;
  }

  if (!opts.scanDir) {
    throw new Error('--scan-dir is required.');
  }

  if (opts.listCallers) {
    const evidence = loadScanEvidence(opts.scanDir, {
      expectedFixtureDigest: opts.expectedFixtureDigest,
    });
    const callers = listSemanticCallers(evidence).filter(
      (c) => !opts.project || c.projectPath === opts.project,
    );
    console.log(canonicalJson({ fixtureDigest: evidence.fixtureDigest, callers }, { pretty: true }));
    return;
  }

  if (!opts.caller) throw new Error('--caller is required.');
  if (!opts.outDir) throw new Error('--out-dir is required.');

  const result = generateProofArtifacts({
    scanDir: opts.scanDir,
    caller: opts.caller,
    project: opts.project || null,
    outDir: opts.outDir,
    maxComponents: opts.maxComponents,
    maxConnections: opts.maxConnections,
    qualityProfile: opts.quality,
    portableOutput: opts.portableOutput,
    expectedFixtureDigest: opts.expectedFixtureDigest || null,
    render: opts.render,
    archifyBin: opts.archifyBin || null,
  });

  console.log(
    canonicalJson(
      {
        fixtureDigest: result.fixtureDigest,
        generatorSha256: result.generatorSha256,
        boundedInputSha256: result.boundedInputSha256,
        architectureIrSha256: result.architectureIrSha256,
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
