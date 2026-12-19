#!/usr/bin/env node
/**
 * TraceMap Proof #3: Zero-dependency Node ESM projection from a local-only TraceMap
 * `webforms-modernization-packet.v1` (`webforms-modernization.json`) to complementary
 * Archify Data Flow v1 + Archify Explainer v1 (embedding the exact Data Flow IR via
 * relative `@diagram`) + companion local-only provenance ledger.
 *
 * Non-authority contract: TraceMap webforms-modernization-packet.v1 remains authoritative.
 * Archify is an optional, replaceable local-only visualization consumer.
 */

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { emitWebFormsArtifacts } from './lib/emit-webforms.mjs';
import { projectWebFormsSlice } from './lib/project-webforms.mjs';
import { renderWebFormsPairWithArchify } from './lib/render.mjs';
import {
  canonicalJson,
  decodeStrictUtf8,
  ordinalCompare,
  parseStrictJson,
  sha256Hex,
} from './lib/strict-json.mjs';
import { loadWebFormsPacketEvidence } from './lib/webforms-evidence.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

export const WEBFORMS_GENERATOR_VERSION = 'tracemap-archify-proof3/0.1.0';

const WEBFORMS_GENERATOR_SOURCE_FILES = Object.freeze([
  'lib/emit-webforms.mjs',
  'lib/project-webforms.mjs',
  'lib/render.mjs',
  'lib/strict-json.mjs',
  'lib/webforms-evidence.mjs',
  'tracemap-webforms-to-archify.mjs',
]);

export function computeWebFormsGeneratorSha256() {
  const entries = {};
  for (const rel of [...WEBFORMS_GENERATOR_SOURCE_FILES].sort(ordinalCompare)) {
    const abs = path.join(__dirname, rel);
    entries[rel] = sha256Hex(fs.readFileSync(abs));
  }
  return sha256Hex(canonicalJson(entries));
}

export function verifyWebFormsBundleDirectory(bundleDir) {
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

  if (bundle.visibility !== 'local-only' || ledger.visibility !== 'local-only') {
    throw new Error('Tamper or policy violation: Web Forms bundle and ledger must have visibility "local-only".');
  }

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

  if (typeof bundle.explainerMarkdown !== 'string') {
    throw new Error('Tamper detected: bundle.explainerMarkdown missing.');
  }
  const actualMdSha = sha256Hex(bundle.explainerMarkdown);
  if (bundle.explainerMarkdownSha256 !== actualMdSha) {
    throw new Error(
      `Tamper detected: bundle.explainerMarkdownSha256 (${bundle.explainerMarkdownSha256}) != payload (${actualMdSha}).`,
    );
  }
  if (ledger.explainer?.markdownSha256 !== actualMdSha) {
    throw new Error(
      `Tamper detected: ledger.explainer.markdownSha256 (${ledger.explainer?.markdownSha256}) != payload (${actualMdSha}).`,
    );
  }

  if (ledger.generator?.sha256 !== bundle.generatorSha256) {
    throw new Error('Tamper detected: generatorSha256 mismatch between bundle and ledger.');
  }
  if (ledger.boundedInput?.sha256 !== bundle.boundedInputSha256) {
    throw new Error('Tamper detected: boundedInputSha256 mismatch between bundle and ledger.');
  }

  const irFile = path.join(resolved, 'render', 'slice-dataflow.json');
  if (fs.existsSync(irFile)) {
    const materializedSha = sha256Hex(fs.readFileSync(irFile));
    if (materializedSha !== actualIrSha) {
      throw new Error(
        `Tamper detected: render/slice-dataflow.json (${materializedSha}) != bundle payload (${actualIrSha}).`,
      );
    }
  }

  const mdFile = path.join(resolved, 'render', 'slice-explainer.archify.md');
  if (fs.existsSync(mdFile)) {
    const materializedMdSha = sha256Hex(fs.readFileSync(mdFile));
    if (materializedMdSha !== actualMdSha) {
      throw new Error(
        `Tamper detected: render/slice-explainer.archify.md (${materializedMdSha}) != bundle payload (${actualMdSha}).`,
      );
    }
  }

  const runRecordFile = path.join(resolved, 'render', 'run-record.json');
  if (fs.existsSync(runRecordFile)) {
    const runRecord = parseStrictJson(
      decodeStrictUtf8(fs.readFileSync(runRecordFile), 'render/run-record.json'),
      'render/run-record.json',
    );
    if (runRecord.visibility !== 'local-only') {
      throw new Error('Tamper detected: render/run-record.json visibility must be "local-only".');
    }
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
    if (runRecord.inputExplainerSha256After !== actualMdSha) {
      throw new Error('Tamper detected: render/run-record.json inputExplainerSha256After mismatch.');
    }
  }

  return {
    ok: true,
    visibility: bundle.visibility,
    generatorSha256: bundle.generatorSha256,
    boundedInputSha256: bundle.boundedInputSha256,
    evidenceLedgerSha256: actualLedgerSha,
    dataflowIrSha256: actualIrSha,
    explainerMarkdownSha256: actualMdSha,
  };
}

export function generateWebFormsProofArtifacts({
  packetJsonPath,
  outDir,
  title = null,
  maxNodes = 12,
  maxFlows = 18,
  qualityProfile = 'showcase',
  portableOutput = 'reports/slice-dataflow.html',
  expectedFixtureDigest = null,
  render = false,
  archifyBin = null,
}) {
  if (!packetJsonPath) {
    throw new Error('--packet-json is required.');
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

  const evidence = loadWebFormsPacketEvidence(packetJsonPath, { expectedFixtureDigest });
  const projection = projectWebFormsSlice(evidence, { maxNodes, maxFlows, title });
  const generatorSha256 = computeWebFormsGeneratorSha256();
  const emitted = emitWebFormsArtifacts(projection, {
    generatorSha256,
    generatorVersion: WEBFORMS_GENERATOR_VERSION,
    portableOutput,
    embeddedDiagramFilename: 'slice-dataflow.json',
    qualityProfile,
    trustedFixtureDigestVerified: Boolean(expectedFixtureDigest),
  });

  const ledgerPath = path.join(resolvedOut, 'evidence-ledger.json');
  const bundlePath = path.join(resolvedOut, 'provenance-bundle.json');
  fs.writeFileSync(ledgerPath, emitted.evidenceLedgerText, 'utf8');
  fs.writeFileSync(bundlePath, emitted.provenanceBundleText, 'utf8');

  let renderResult = null;
  if (render) {
    renderResult = renderWebFormsPairWithArchify({
      outDir: resolvedOut,
      provenanceBundle: emitted.provenanceBundle,
      dataflowIrText: emitted.dataflowIrText,
      explainerMarkdownText: emitted.explainerMarkdownText,
      archifyBinPath: archifyBin,
      qualityProfile,
    });
  }

  const verification = verifyWebFormsBundleDirectory(resolvedOut);

  return {
    outDir: resolvedOut,
    visibility: projection.visibility,
    fixtureDigest: evidence.fixtureDigest,
    generatorSha256,
    boundedInputSha256: emitted.boundedInputSha256,
    dataflowIrSha256: emitted.dataflowIrSha256,
    explainerMarkdownSha256: emitted.explainerMarkdownSha256,
    evidenceLedgerSha256: emitted.evidenceLedgerSha256,
    provenanceBundleSha256: emitted.provenanceBundleSha256,
    ledgerPath,
    bundlePath,
    verification,
    renderResult,
    summary: {
      visibility: projection.visibility,
      packetId: evidence.packetId,
      coverage: evidence.coverage,
      stageCount: emitted.dataflowIr.stages.length,
      nodeCount: emitted.dataflowIr.nodes.length,
      flowCount: emitted.dataflowIr.flows.length,
      clientBehaviorCount: evidence.summary.clientBehaviorCount,
      serverBehaviorCount: evidence.summary.serverBehaviorCount,
      eventChainCount: evidence.summary.eventChainCount,
      gapCount: evidence.summary.gapCount,
    },
  };
}

function parseCliArgs(argv) {
  const opts = {
    render: false,
    verifyBundle: null,
    maxNodes: 12,
    maxFlows: 18,
    quality: 'showcase',
    portableOutput: 'reports/slice-dataflow.html',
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
      case '--packet-json':
        opts.packetJsonPath = next;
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
    '  node tracemap-webforms-to-archify.mjs --packet-json <webforms-modernization.json> --out-dir <fresh-dir>',
    '       [--title <text>] [--max-nodes 12] [--max-flows 18] [--quality showcase|standard]',
    '       [--expected-fixture-digest <sha256>] [--render --archify-bin <path/to/archify.mjs>]',
    '  node tracemap-webforms-to-archify.mjs --verify-bundle <out-dir>',
  ].join('\n');
}

function main() {
  const opts = parseCliArgs(process.argv.slice(2));
  if (opts.help || process.argv.length <= 2) {
    console.log(usage());
    return;
  }

  if (opts.verifyBundle) {
    const result = verifyWebFormsBundleDirectory(opts.verifyBundle);
    console.log(canonicalJson(result, { pretty: true }));
    return;
  }

  if (!opts.packetJsonPath) throw new Error('--packet-json is required.');
  if (!opts.outDir) throw new Error('--out-dir is required.');

  const result = generateWebFormsProofArtifacts({
    packetJsonPath: opts.packetJsonPath,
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
        visibility: result.visibility,
        fixtureDigest: result.fixtureDigest,
        generatorSha256: result.generatorSha256,
        boundedInputSha256: result.boundedInputSha256,
        dataflowIrSha256: result.dataflowIrSha256,
        explainerMarkdownSha256: result.explainerMarkdownSha256,
        evidenceLedgerSha256: result.evidenceLedgerSha256,
        provenanceBundleSha256: result.provenanceBundleSha256,
        summary: result.summary,
        rendered: Boolean(result.renderResult),
        dataflowFinalizeStatus: result.renderResult?.runRecord?.dataflow?.finalizeStatus || null,
        explainerFinalizeStatus: result.renderResult?.runRecord?.explainer?.finalizeStatus || null,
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
