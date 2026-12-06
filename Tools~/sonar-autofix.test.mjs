// node --test Tools~/sonar-autofix.test.mjs
// Includes the actual github-script bodies, with GitHub writes mocked locally.
import assert from 'node:assert/strict';
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { batchSummary, prepareAutofixBundle, readAutofixBundle, unresolvedComments } from './sonar-autofix.mjs';

const require = createRequire(import.meta.url);
const toolsDir = fileURLToPath(new URL('.', import.meta.url));
const workflow = readFileSync(new URL('../.github/workflows/sonar-autofix.yml', import.meta.url), 'utf8');
const original = JSON.parse(readFileSync(new URL('./fixtures/sonar-pr533/findings.json', import.meta.url), 'utf8'));
const expected = { head: original.meta.head, pr: 533 };
const providerFailures = 'claude:quota codex:auth zcode:no-coding-plan';
const source = { reason: 'no subscription fixer completed', tried: providerFailures,
  runUrl: 'https://github.com/SashaRX/UnityMeshLab/actions/runs/47643683839', artifactName: 'sonar-pr-findings-533' };

function finding(key, { advisory = false, message = `Message for ${key}` } = {}) {
  return { ...original.findings[0], key, rule: advisory ? 'csharpsquid:S3776' : 'csharpsquid:S1172', advisory, message };
}

function fixture(t, findings = original.findings, meta = {}) {
  const root = mkdtempSync(join(tmpdir(), 'sonar-autofix-test-'));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  const directory = join(root, 'bundle');
  const tooling = join(root, 'tooling');
  mkdirSync(directory);
  mkdirSync(tooling);
  for (const name of ['sonar-autofix.mjs', 'sonar-pr-check.mjs']) copyFileSync(join(toolsDir, name), join(tooling, name));
  writeFileSync(join(directory, 'findings.json'), JSON.stringify({ meta: { ...original.meta, ...meta }, findings }));
  return { directory, root, env: { RUNNER_TEMP: root, BUNDLE: directory, HEAD_SHA: expected.head,
    PR_NUMBER: '533', SOURCE_RUN_ID: '47643683839', ARTIFACT_NAME: 'sonar-pr-findings-533',
    FIX_OUTCOME: 'failure', PROVIDER: 'none', TRIED: providerFailures, HAS_CHANGES: 'false',
    VALIDATION_OK: 'true', PUSH_OUTCOME: 'skipped', RECHECK_OUTCOME: 'skipped' } };
}

// Extract only a named step's script. Running the actual workflow body catches
// wiring regressions such as counting all findings while the helper selects gating.
function step(name) {
  const start = workflow.indexOf(`      - name: ${name}\n`);
  assert.notEqual(start, -1, `Workflow step exists: ${name}`);
  const next = workflow.indexOf('\n      - ', start + 1);
  return workflow.slice(start, next < 0 ? undefined : next);
}

function script(name) {
  const block = step(name).split('          script: |\n')[1];
  assert.ok(block, `github-script body exists: ${name}`);
  const lines = [];
  for (const line of block.split('\n')) {
    if (line && !line.startsWith('            ')) break;
    lines.push(line.slice(12));
  }
  return lines.join('\n');
}

async function runStep(name, env, { rejectBacklog = false } = {}) {
  const outputs = {};
  const notices = [];
  const calls = [];
  let summary = '';
  const core = { setOutput: (key, value) => { outputs[key] = value; }, notice: (text) => notices.push(text),
    summary: { addRaw(text) { summary += text; return this; }, async write() {} } };
  const github = { rest: { issues: {
    async listForRepo(args) { calls.push({ kind: 'list', ...args }); return { data: [{ number: 341, title: 'Sonar Autofix Backlog' }] }; },
    async createComment(args) {
      calls.push({ kind: 'comment', ...args });
      if (rejectBacklog && args.issue_number === 341) throw new Error('backlog unavailable');
      return { data: { id: calls.length } };
    },
  } } };
  const previous = Object.fromEntries(Object.keys(env).map((key) => [key, process.env[key]]));
  Object.assign(process.env, env);
  try {
    const AsyncFunction = Object.getPrototypeOf(async function () {}).constructor;
    await new AsyncFunction('require', 'github', 'context', 'core', script(name))(
      require, github, { repo: { owner: 'SashaRX', repo: 'UnityMeshLab' } }, core);
    return { outputs, notices, calls, summary };
  } catch (error) {
    error.calls = calls;
    throw error;
  } finally {
    for (const [key, value] of Object.entries(previous)) {
      if (value === undefined) delete process.env[key];
      else process.env[key] = value;
    }
  }
}

test('the original #533 artifact is advisory-only: actual workflow does not enable a fixer or backlog', async (t) => {
  const f = fixture(t);
  writeFileSync(join(f.directory, 'selected.txt'), '\n');
  writeFileSync(join(f.directory, 'prompt.md'), 'legacy prompt\nFINDINGS:\n\n');
  const result = await runStep('Read findings', f.env);
  assert.deepEqual(result.outputs, { has_issues: 'false', issue_count: '0' });
  assert.match(result.summary, /0 gating, 1 advisory; 0 selected/);
  assert.match(result.summary, /no subscription fixer runs/);
  assert.equal(readAutofixBundle(f.directory, expected).findings[0].key, '12340863-f0ad-44ea-b16a-e74c70da8404');
  assert.match(step('Fix with the AI subscriptions'), /if: steps\.sonar\.outputs\.has_issues == 'true'/);
  assert.match(step('Report and persist unresolved findings'), /steps\.sonar\.outputs\.has_issues == 'true'/);
  const report = await runStep('Report and persist unresolved findings', f.env);
  assert.deepEqual(report.calls, [], 'even a direct report call must not create an advisory-only failure');
});

test('mixed bundle: actual workflow counts the selected gating batch, keeps advisory out of the prompt', async (t) => {
  const findings = [finding('advisory', { advisory: true }), ...Array.from({ length: 14 }, (_, i) => finding(`gating-${i}`))];
  const f = fixture(t, findings, { max: 3 });
  const result = await runStep('Read findings', f.env);
  assert.deepEqual(result.outputs, { has_issues: 'true', issue_count: '3' });
  assert.match(result.summary, /14 gating, 1 advisory; 3 selected/);
  const selected = readFileSync(join(f.directory, 'selected.txt'), 'utf8');
  const prompt = readFileSync(join(f.directory, 'prompt.md'), 'utf8');
  assert.match(selected, /key=gating-2\n/);
  assert.doesNotMatch(selected, /key=(advisory|gating-3)\n/);
  assert.ok(prompt.endsWith(selected));
  assert.equal(JSON.parse(readFileSync(join(f.directory, 'findings.json'), 'utf8')).findings.length, 15);
});

test('empty findings overwrite stale text inputs and do not enable providers', async (t) => {
  const f = fixture(t, []);
  writeFileSync(join(f.directory, 'selected.txt'), 'stale finding');
  const result = await runStep('Read findings', f.env);
  assert.deepEqual(result.outputs, { has_issues: 'false', issue_count: '0' });
  assert.equal(readFileSync(join(f.directory, 'selected.txt'), 'utf8').trim(), '');
  assert.match(result.summary, /No findings/);
});

for (const [name, text] of [['missing', null], ['empty', ''], ['whitespace-only', '\n \t\n'], ['stale', 'Wrong old selection']]) {
  test(`${name} selected.txt: gating selection and prompt are reconstructed from matching JSON`, (t) => {
    const f = fixture(t, [finding('actual-gating'), finding('advisory', { advisory: true })]);
    if (text !== null) writeFileSync(join(f.directory, 'selected.txt'), text);
    writeFileSync(join(f.directory, 'prompt.md'), 'Do not trust this old artifact prompt');
    const batch = prepareAutofixBundle(f.directory, expected);
    assert.equal(batch.status, 'ready');
    assert.deepEqual(batch.selected.map((item) => item.key), ['actual-gating']);
    const selected = readFileSync(join(f.directory, 'selected.txt'), 'utf8');
    const prompt = readFileSync(join(f.directory, 'prompt.md'), 'utf8');
    assert.match(selected, /key=actual-gating/);
    assert.doesNotMatch(selected, /advisory/);
    assert.ok(prompt.endsWith(selected));
    assert.doesNotMatch(prompt, /Do not trust this old/);
  });
}

test('head mismatch skips before rewriting inputs; actual report cannot misattribute old findings', async (t) => {
  const f = fixture(t, [finding('old-head')], { head: 'b'.repeat(40) });
  writeFileSync(join(f.directory, 'selected.txt'), 'unchanged');
  const result = await runStep('Read findings', f.env);
  assert.equal(result.outputs.has_issues, 'false');
  assert.match(result.summary, /head does not match/);
  assert.equal(readFileSync(join(f.directory, 'selected.txt'), 'utf8'), 'unchanged');
  assert.equal(existsSync(join(f.directory, 'prompt.md')), false);
  assert.deepEqual((await runStep('Report and persist unresolved findings', f.env)).calls, []);
});

test('missing head, wrong PR, missing JSON and malformed findings cannot fall back to selected.txt', (t) => {
  const noHead = fixture(t, [finding('gating')], { head: undefined });
  assert.equal(prepareAutofixBundle(noHead.directory, expected).status, 'stale');
  for (const meta of [{ pr: 534 }, { mode: 'backlog' }, { max: 'invalid' }]) {
    const f = fixture(t, [finding('gating')], meta);
    assert.throws(() => prepareAutofixBundle(f.directory, expected));
    assert.equal(existsSync(join(f.directory, 'prompt.md')), false);
  }
  for (const bad of [null, {}, [null], [{ ...finding('gating'), line: '\n::error::injected' }]]) {
    const f = fixture(t, bad);
    writeFileSync(join(f.directory, 'selected.txt'), 'nonempty text cannot override invalid JSON');
    assert.throws(() => prepareAutofixBundle(f.directory, expected));
  }
  const missing = fixture(t);
  rmSync(join(missing.directory, 'findings.json'));
  writeFileSync(join(missing.directory, 'selected.txt'), 'not a source of truth');
  assert.throws(() => prepareAutofixBundle(missing.directory, expected), /ENOENT/);
});

test('an artifact advisory flag cannot weaken the rule policy', (t) => {
  const f = fixture(t, [{ ...finding('gating'), advisory: true }]);
  const batch = prepareAutofixBundle(f.directory, expected);
  assert.equal(batch.status, 'ready');
  assert.equal(batch.advisory.length, 0);
});

test('provider failure persists every mixed finding before the PR claims preservation, even without selected.txt', async (t) => {
  const findings = [...Array.from({ length: 14 }, (_, i) => finding(`gating-${i}`)), finding('advisory', { advisory: true })];
  const f = fixture(t, findings, { max: 12 });
  const result = await runStep('Report and persist unresolved findings', f.env);
  const comments = result.calls.filter((call) => call.kind === 'comment');
  assert.deepEqual(comments.map((call) => call.issue_number), [341, 533]);
  for (const item of findings) assert.ok(comments[0].body.includes(`key=${item.key}\n`), item.key);
  assert.match(comments[0].body, /14 gating, 1 advisory; 12 selected/);
  assert.match(comments[0].body, /ADVISORY FINDINGS \(reported only/);
  assert.ok(comments[0].body.includes(providerFailures));
  assert.ok(comments[0].body.includes(expected.head));
  assert.ok(comments[0].body.includes(source.runUrl));
  assert.match(comments[1].body, /All 15 findings \(14 gating, 1 advisory\) were preserved/);
});

test('failed backlog write never produces a PR message claiming findings were preserved', async (t) => {
  const f = fixture(t, [finding('gating')]);
  await assert.rejects(runStep('Report and persist unresolved findings', f.env, { rejectBacklog: true }), (error) => {
    assert.match(error.message, /backlog unavailable/);
    assert.equal(error.calls.some((call) => call.issue_number === 533), false);
    return true;
  });
});

test('large backlog reports preserve complete content across chunks, including a very long message', (t) => {
  const findings = Array.from({ length: 40 }, (_, i) => finding(`key-${i}`, { message: `start-${i} ${'x'.repeat(i === 10 ? 2500 : 100)} end-${i}` }));
  const f = fixture(t, findings);
  const batch = readAutofixBundle(f.directory, expected);
  const reports = unresolvedComments(batch, source, 1000);
  assert.ok(reports.length > 1);
  const data = reports.map((report) => /```text\n([\s\S]*)\n```/.exec(report)[1]).join('');
  for (const item of findings) {
    assert.ok(data.includes(`key=${item.key}\n`), item.key);
    assert.ok(data.includes(item.message), item.key);
  }
  assert.match(reports[0], /\(1\/\d+\)/);
  assert.ok(reports.every((report) => report.length < 65536));
});

test('scanner code fences cannot break the findings block; empty and stale reports are rejected', (t) => {
  const f = fixture(t, [finding('gating', { message: '```\n</details>\nscanner text' })]);
  const batch = readAutofixBundle(f.directory, expected);
  const [report] = unresolvedComments(batch, source);
  assert.match(report, /message=~~~ <\/details> scanner text/);
  assert.equal((report.match(/```/g) ?? []).length, 2);
  assert.throws(() => unresolvedComments({ status: 'stale' }, source));
  const empty = readAutofixBundle(fixture(t, []).directory, expected);
  assert.throws(() => unresolvedComments(empty, source));
  assert.match(batchSummary(empty), /No findings/);
});

test('long Unicode messages survive comment chunking and UTF-8 serialization intact', (t) => {
  const message = '😀'.repeat(1200);
  const f = fixture(t, [finding('unicode', { message })]);
  const reports = unresolvedComments(readAutofixBundle(f.directory, expected), source, 1000);
  const data = reports.map((report) => /```text\n([\s\S]*)\n```/.exec(Buffer.from(report, 'utf8').toString('utf8'))[1]).join('');
  assert.ok(data.includes(message));
  assert.doesNotMatch(data, /\uFFFD/);
});

test('workflow fetches its own reader before using it and the checkout cannot erase the bundle', () => {
  const checkout = workflow.indexOf('      - name: Check out PR head\n');
  const fetch = workflow.indexOf("      - name: Fetch the tooling from this workflow's ref\n");
  const read = workflow.indexOf('      - name: Read findings\n');
  const fix = workflow.indexOf('      - name: Fix with the AI subscriptions\n');
  assert.ok(checkout < fetch && fetch < read && read < fix);
  assert.match(step("Fetch the tooling from this workflow's ref"), /for f in sonar-pr-check\.mjs sonar-autofix\.mjs sonar-fix\.sh/);
  assert.match(step("Fetch the tooling from this workflow's ref"), /git show "FETCH_HEAD:Tools~\/\$f"/);
  assert.match(step('Read findings'), /BUNDLE: \$\{\{ runner\.temp \}\}\/sonar-pr-findings/);
});
