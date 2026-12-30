import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'

const lane = readFileSync(new URL('../.agent-control/lanes/pr-review-loop.yaml', import.meta.url), 'utf8')
const runbook = readFileSync(new URL('../docs/PR_REVIEW_LOOP.md', import.meta.url), 'utf8')

function blockAfter(pattern, indentation) {
  const match = lane.match(pattern)
  assert.ok(match, `missing lane block: ${pattern}`)
  const start = match.index + match[0].length
  const lines = lane.slice(start).split('\n')
  const body = []
  for (const line of lines) {
    if (line.trim() && line.length - line.trimStart().length < indentation) break
    body.push(line)
  }
  return body.join('\n')
}

const quorum = blockAfter(/^      trustedCodeReview:\s*$/m, 8)
const baz = blockAfter(/^    baz:\s*$/m, 6)
const qodo = blockAfter(/^    qodo:\s*$/m, 6)
const codex = blockAfter(/^    codex:\s*$/m, 6)
const claudeLocal = blockAfter(/^    claude-local:\s*$/m, 6)
const localReviewFallback = blockAfter(/^  localReviewFallback:\s*$/m, 4)
const reviewFreshnessPolicy = blockAfter(/^  reviewFreshnessPolicy:\s*$/m, 4)

function boundedCurrentHeadRecoveryEligible({ codexCurrent, bazCurrent, qodoRequestCountZero }) {
  return /minimumReturned:\s*1\b/.test(quorum)
    && /preferAllReturned:\s*false\b/.test(quorum)
    && /requirement:\s*disabled\b/.test(qodo)
    && /waitUntilReturnedBeforeProcessing:\s*false\b/.test(qodo)
    && /requestRetryCeiling:\s*0\b/.test(qodo)
    && /authority:\s*trusted_exact_head\b/.test(baz)
    && /- trustedCodeReview\b/.test(baz)
    && /^      maxFixCycles: 5\s*$/m.test(baz)
    && /requirement:\s*required\b/.test(codex)
    && /waitUntilReturnedBeforeProcessing:\s*true\b/.test(codex)
    && codexCurrent && bazCurrent && qodoRequestCountZero
}

test('TraceMap admits stable ACK v0.5.2 through v0.5.x with required review capabilities', () => {
  assert.match(lane, /requiredVersion:\s*">=0\.5\.2 <0\.6\.0"/)
  assert.match(runbook, /ACK `>=0\.5\.2 <0\.6\.0`/)
  assert.match(runbook, /v0\.5\.6/)
  assert.match(runbook, /d8a78c7e4a1c7157e64f8bfdb19946e1e18dec28/)
  assert.doesNotMatch(runbook, /v0\.5\.[01]\b/)
  assert.match(lane, /- trustedHostedReviewerQuorum/)
  assert.match(runbook, /Qodo is disabled: do not request or await it/)
  assert.match(lane, /- reviewQuorum/)
  assert.match(lane, /- requiredReviewerBatching/)
  assert.equal(boundedCurrentHeadRecoveryEligible({
    codexCurrent: true,
    bazCurrent: true,
    qodoRequestCountZero: true,
  }), true)
})

test('hosted and freshness cycle limits match the documented scoped contract', () => {
  assert.match(baz, /^      maxFixCycles: 5\s*$/m)
  assert.doesNotMatch(baz, /localReviewFallback:/)
  assert.match(reviewFreshnessPolicy, /^    maxFreshReviewFixCycles: 6\s*$/m)
  assert.match(runbook, /Baz has at most five finding\/fix cycles/)
  assert.match(runbook, /Codex freshness recovery allows at most six fix cycles/)
})

test('stale Codex or stale Baz cannot satisfy the consumer lane contract', () => {
  assert.equal(boundedCurrentHeadRecoveryEligible({
    codexCurrent: false,
    bazCurrent: true,
    qodoRequestCountZero: true,
  }), false)
  assert.equal(boundedCurrentHeadRecoveryEligible({
    codexCurrent: true,
    bazCurrent: false,
    qodoRequestCountZero: true,
  }), false)
  assert.equal(boundedCurrentHeadRecoveryEligible({
    codexCurrent: true,
    bazCurrent: true,
    qodoRequestCountZero: false,
  }), false)
})

test('TraceMap disables Claude and its automatic fallback together', () => {
  assert.match(claudeLocal, /provider:\s*claude-code\b/)
  assert.match(claudeLocal, /enabled:\s*false\b/)
  assert.match(localReviewFallback, /reviewer:\s*claude-local\b/)
  assert.match(localReviewFallback, /enabled:\s*false\b/)
  assert.match(runbook, /Direct Claude and its automatic local fallback are disabled/)
})

test('WITS publication opt-in substitutes only Baz and retains owner and CI gates', () => {
  const policy = JSON.parse(readFileSync(new URL('../.agent-control/lanes/wits-publication-review.json', import.meta.url), 'utf8'))
  assert.deepEqual(policy, {
    version: 1,
    repository: 'joefeser/tracemap',
    publisher: 'wits-shopout-publisher[bot]',
    requireVerifiedWitsPublication: true,
    replaceReviewer: 'baz',
    requiredReviewer: 'codex',
    requireCleanExactHeadReview: true,
    requireGreenChecks: true,
    requireGitHubApproval: true,
    requireOwnerPasskeyMerge: true,
  })
  assert.match(baz, /authority:\s*trusted_exact_head\b/)
})
