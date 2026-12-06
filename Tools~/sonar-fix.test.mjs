// node --test Tools~/sonar-fix.test.mjs
// Exercise the real subscription runner with fake CLIs and curl. Its hard resets
// only ever see a disposable repository; no provider or network command is used.
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('./sonar-fix.sh', import.meta.url));
const original = 'class Existing {}\n';
const prompt = 'Fix the selected findings.\nFINDINGS:\n1. key=fixture\n   rule=csharpsquid:S1172\n   message=Remove the unused parameter.\n';
const unix = { skip: process.platform === 'win32' };

// All executables visible to the script are explicitly installed here. In
// particular, curl, claude and codex never resolve to the user's real programs.
function executable(name) {
  return execFileSync('bash', ['-c', 'command -v "$1"', 'locate-test-command', name], { encoding: 'utf8' }).trim();
}

const fakeCli = String.raw`
const fs = require('node:fs');
const path = require('node:path');
const tool = path.basename(process.argv[1]);
const args = process.argv.slice(2);
const scenario = process.env.MOCK_SCENARIO;
const isRun = (tool === 'claude' && args[0] !== 'auth') || (tool === 'codex' && args[0] === 'exec');
const entry = {
  tool, args, before: fs.readFileSync('Existing.cs', 'utf8'),
  prompt: isRun ? fs.readFileSync(0, 'utf8') : null,
  credentials: Object.fromEntries(['ANTHROPIC_API_KEY', 'ANTHROPIC_AUTH_TOKEN', 'ANTHROPIC_BASE_URL',
    'OPENAI_API_KEY', 'CODEX_API_KEY', 'CODEX_AUTH_JSON', 'CLAUDE_CODE_OAUTH_TOKEN', 'ZAI_API_KEY']
    .map(key => [key, Boolean(process.env[key])])),
};
fs.appendFileSync(process.env.MOCK_TRACE, JSON.stringify(entry) + '\n');
if (tool === 'claude' && args[0] === 'auth') {
  console.log(JSON.stringify({ loggedIn: true, authMethod: scenario === 'api-login' ? 'api_key' : 'claude.ai' }));
} else if (tool === 'codex' && args[0] === 'login') {
  console.log(scenario === 'api-login' ? 'Logged in using an API key' : 'Logged in using ChatGPT');
} else if (tool === 'curl') {
  const url = args.at(-1);
  if (url !== 'https://provider.invalid/api/anthropic/v1/messages') throw Error('Unexpected provider URL: ' + url);
  const payload = JSON.parse(args[args.indexOf('--data') + 1]);
  if (payload.max_tokens !== 1) throw Error('Expected the single-token entitlement probe');
  fs.writeFileSync(args[args.indexOf('-o') + 1], JSON.stringify({ error: { code: '1113', message: 'No resource package' } }));
  process.stdout.write('429');
} else if (isRun && scenario === 'unavailable') {
  fs.writeFileSync('Existing.cs', 'partial provider edit\n');
  fs.writeFileSync('partial.tmp', 'must be removed after a failed provider\n');
  if (tool === 'claude') {
    // Claude can exit zero while its JSON result says the request failed.
    console.log(JSON.stringify({ type: 'result', subtype: 'success', is_error: true, result: 'You have hit your usage limit' }));
  } else {
    console.error('Authentication error: token expired');
    process.exitCode = 1;
  }
} else {
  throw Error('Unexpected mock command: ' + tool + ' ' + args.join(' '));
}
`;

function fixture(t, scenario, { installProviders = true } = {}) {
  const root = mkdtempSync(join(tmpdir(), 'sonar-fix-test-'));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  const bin = join(root, 'bin');
  const repo = join(root, 'repo');
  for (const directory of ['bin', 'repo', 'home', 'tmp', 'template']) mkdirSync(join(root, directory));
  for (const name of ['bash', 'git', 'env', 'grep', 'timeout', 'cat', 'rm', 'mktemp', 'mkdir', 'tee', 'head', 'tail', 'sed', 'dirname', 'basename', 'pgrep']) {
    symlinkSync(executable(name), join(bin, name));
  }
  symlinkSync(process.execPath, join(bin, 'node'));
  for (const name of installProviders ? ['claude', 'codex', 'curl'] : ['curl']) {
    writeFileSync(join(bin, name), `#!${process.execPath}\n${fakeCli}`, { mode: 0o755 });
  }
  const trace = join(root, 'calls.jsonl');
  const output = join(root, 'github-output');
  const promptFile = join(root, 'prompt.md');
  writeFileSync(trace, '');
  writeFileSync(output, '');
  writeFileSync(promptFile, prompt);
  // Do not inherit tokens, CLI homes, shell startup files or Git configuration.
  // HOME below belongs only to the child process, never the test runner/user.
  const env = {
    PATH: bin, HOME: join(root, 'home'), TMPDIR: join(root, 'tmp'), LANG: 'C',
    GIT_CONFIG_NOSYSTEM: '1', GIT_CONFIG_GLOBAL: join(root, 'no-git-config'), GIT_TERMINAL_PROMPT: '0',
    SONAR_FIX_ENV_FILE: join(root, 'no-sonar-config'), SONAR_FIXERS: 'claude,codex,zcode', SONAR_FIX_TIMEOUT: '5s',
    GITHUB_OUTPUT: output, MOCK_TRACE: trace, MOCK_SCENARIO: scenario,
    // Fake values let us verify that paid-API credentials are removed before the
    // matching provider's auth check and actual run.
    ANTHROPIC_API_KEY: 'fake-anthropic-key', ANTHROPIC_AUTH_TOKEN: 'fake-auth-token',
    ANTHROPIC_BASE_URL: 'https://unwanted-route.invalid', OPENAI_API_KEY: 'fake-openai-key', CODEX_API_KEY: 'fake-codex-key',
    ...(scenario === 'unavailable' ? { ZAI_API_KEY: 'fake-coding-plan-key', ZAI_BASE_URL: 'https://provider.invalid/api/anthropic' } : {}),
  };
  const git = (...args) => execFileSync(join(bin, 'git'), args, { cwd: repo, env, encoding: 'utf8' });
  git('init', '-q', '--template', join(root, 'template'));
  writeFileSync(join(repo, 'Existing.cs'), original);
  git('add', 'Existing.cs');
  git('-c', 'user.name=Sonar Test', '-c', 'user.email=sonar-test@example.invalid', 'commit', '-qm', 'fixture');
  const head = git('rev-parse', 'HEAD').trim();
  return {
    repo, git, head,
    run: () => spawnSync(join(bin, 'bash'), [script, promptFile], { cwd: repo, env, encoding: 'utf8', timeout: 15000 }),
    calls: () => readFileSync(trace, 'utf8').trim().split('\n').filter(Boolean).map(line => JSON.parse(line)),
    outputs: () => Object.fromEntries(readFileSync(output, 'utf8').trim().split('\n').map(line => {
      const separator = line.indexOf('=');
      return [line.slice(0, separator), line.slice(separator + 1)];
    })),
  };
}

function failedRun(result) {
  assert.equal(result.error, undefined);
  assert.equal(result.signal, null);
  assert.equal(result.status, 1, result.stdout + result.stderr);
}

test('unavailable subscriptions preserve exact #533 reasons and discard every partial edit', unix, t => {
  const f = fixture(t, 'unavailable');
  failedRun(f.run());
  assert.deepEqual(f.outputs(), { provider: 'none', tried: 'claude:quota codex:auth zcode:no-coding-plan' });
  assert.equal(f.git('status', '--porcelain'), '');
  assert.equal(f.git('rev-parse', 'HEAD').trim(), f.head);
  assert.equal(readFileSync(join(f.repo, 'Existing.cs'), 'utf8'), original);
  assert.equal(existsSync(join(f.repo, 'partial.tmp')), false);

  const calls = f.calls();
  assert.deepEqual(calls.map(call => [call.tool, call.args[0]]), [
    ['claude', 'auth'], ['claude', '-p'], ['codex', 'login'], ['codex', 'exec'], ['curl', '-sS'],
  ]);
  assert.ok(calls.every(call => call.before === original), 'a failed provider must not pass partial edits to the next provider');
  assert.deepEqual(calls.filter(call => call.prompt !== null).map(call => call.prompt), [prompt, prompt]);
  for (const call of calls.filter(call => call.tool === 'claude')) {
    assert.equal(call.credentials.ANTHROPIC_API_KEY, false);
    assert.equal(call.credentials.ANTHROPIC_AUTH_TOKEN, false);
    assert.equal(call.credentials.ANTHROPIC_BASE_URL, false);
  }
  for (const call of calls.filter(call => call.tool === 'codex')) {
    assert.equal(call.credentials.OPENAI_API_KEY, false);
    assert.equal(call.credentials.CODEX_API_KEY, false);
  }
  const codexRun = calls.find(call => call.tool === 'codex' && call.args[0] === 'exec');
  assert.equal(codexRun.credentials.CLAUDE_CODE_OAUTH_TOKEN, false);
  assert.equal(codexRun.credentials.ZAI_API_KEY, false);
  assert.equal(codexRun.credentials.CODEX_AUTH_JSON, false);
  assert.ok(codexRun.args.includes('workspace-write'));
  assert.ok(codexRun.args.includes('approval_policy="never"'));
});

test('API-key logins are refused before either provider receives findings', unix, t => {
  const f = fixture(t, 'api-login');
  failedRun(f.run());
  assert.deepEqual(f.outputs(), { provider: 'none', tried: 'claude:no-subscription-login codex:no-subscription-login zcode:no-key' });
  assert.deepEqual(f.calls().map(call => [call.tool, call.args[0]]), [['claude', 'auth'], ['codex', 'login']]);
  assert.ok(f.calls().every(call => call.prompt === null));
  assert.equal(f.git('status', '--porcelain'), '');
});

test('missing installed CLIs leave a reason for every provider without downloading a runner', unix, t => {
  const f = fixture(t, 'missing', { installProviders: false });
  failedRun(f.run());
  assert.deepEqual(f.outputs(), { provider: 'none', tried: 'claude:no-cli codex:no-cli zcode:no-cli' });
  assert.deepEqual(f.calls(), []);
  assert.equal(f.git('status', '--porcelain'), '');
});
