// The JSON bundle is the source of truth for both the fixer and the backlog.
// selected.txt and prompt.md are derived files: old artifacts can contain an
// empty selection even when findings.json contains advisory findings (#533).
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { buildFixPrompt, findingList, isAdvisory, selectFixFindings } from './sonar-pr-check.mjs';

function validateFinding(finding, index) {
  if (!finding || typeof finding !== 'object' || Array.isArray(finding)
    || ['key', 'rule', 'path'].some((key) => typeof finding[key] !== 'string' || !finding[key].trim())
    || ['label', 'message'].some((key) => typeof finding[key] !== 'string')
    || (finding.line !== null && (!Number.isInteger(finding.line) || finding.line < 1))) {
    throw new Error(`Invalid finding ${index + 1} in findings.json; no fixer runs.`);
  }
  // A stale or incorrect artifact flag must not turn a gating rule into advisory.
  return { ...finding, advisory: isAdvisory(finding) };
}

export function readAutofixBundle(directory, { head, pr }) {
  if (!/^[0-9a-f]{40}$/.test(head ?? '') || !Number.isSafeInteger(pr) || pr < 1) {
    throw new Error('A full PR head SHA and positive PR number are required.');
  }
  const { meta, findings } = JSON.parse(readFileSync(join(directory, 'findings.json'), 'utf8'));
  if (meta?.head !== head) {
    return { status: 'stale', reason: 'The findings head does not match the PR head; no fixer runs.' };
  }
  if (meta.mode !== 'pr' || meta.pr !== pr) {
    throw new Error('The findings bundle is not for this pull request; no fixer runs.');
  }
  if (!Array.isArray(findings)) {
    throw new Error('findings.json must contain a findings array; no fixer runs.');
  }
  const all = findings.map(validateFinding);
  const gating = all.filter((finding) => !finding.advisory);
  const advisory = all.filter((finding) => finding.advisory);
  // Legacy bundles have no max. Their PR batch limit was 12.
  const selected = selectFixFindings(all, { mode: 'pr', max: meta.max ?? 12 });
  const status = selected.length > 0 ? 'ready' : (all.length > 0 ? 'advisory-only' : 'empty');
  return { status, meta, findings: all, gating, advisory, selected };
}

export function prepareAutofixBundle(directory, expected) {
  const batch = readAutofixBundle(directory, expected);
  if (batch.status === 'stale') return batch;
  // Rebuild BOTH inputs, including a missing/empty/stale text file, from the
  // same verified JSON and the same policy the producer uses. Never run an
  // artifact-supplied prompt independently of its selected findings.
  writeFileSync(join(directory, 'selected.txt'), findingList(batch.selected));
  writeFileSync(join(directory, 'prompt.md'), buildFixPrompt(batch.selected, { mode: 'pr', prNumber: expected.pr }));
  return batch;
}

export function batchSummary(batch) {
  if (batch.status === 'stale') return batch.reason;
  return `${batch.gating.length} gating, ${batch.advisory.length} advisory; ${batch.selected.length} selected for autofix.`
    + (batch.status === 'advisory-only' ? ' Advisory findings remain in the scan artifact and summary; no subscription fixer runs.' : '')
    + (batch.status === 'empty' ? ' No findings; no subscription fixer runs.' : '');
}

// Keep EVERY unresolved finding, including those beyond the fixer's batch limit
// and advisory findings in mixed bundles. Chunk the text instead of silently
// truncating it at GitHub's comment size limit. The artifact link identifies the
// original scan even after the PR branch has moved.
export function unresolvedComments(batch, { reason, tried, runUrl, artifactName }, maxChars = 30000) {
  if (batch.status === 'stale' || batch.findings.length === 0) {
    throw new Error('Cannot report an empty or stale findings bundle.');
  }
  if (!Number.isInteger(maxChars) || maxChars < 1000 || maxChars > 50000) {
    throw new Error('Invalid backlog comment size limit.');
  }
  const sections = [];
  if (batch.gating.length > 0) {
    sections.push('GATING FINDINGS (unresolved, including findings outside the attempted batch)', findingList(batch.gating));
  }
  if (batch.advisory.length > 0) {
    sections.push('ADVISORY FINDINGS (reported only; not sent to the PR fixer)', findingList(batch.advisory));
  }
  // Scanner data stays inside a code fence, even if a message contains backticks.
  const text = sections.join('\n').replace(/```/g, '~~~');
  const chunks = [];
  let remaining = text;
  while (remaining.length > maxChars) {
    const newline = remaining.lastIndexOf('\n', maxChars);
    let end = newline > 0 ? newline + 1 : maxChars;
    // A long line may cross the limit inside a Unicode surrogate pair. Keep
    // both halves in one comment so UTF-8 encoding cannot replace either half.
    if (/^[\uDC00-\uDFFF]$/.test(remaining[end]) && /^[\uD800-\uDBFF]$/.test(remaining[end - 1])) end -= 1;
    chunks.push(remaining.slice(0, end));
    remaining = remaining.slice(end);
  }
  if (remaining) chunks.push(remaining);
  return chunks.map((chunk, index) => [
    `### PR #${batch.meta.pr} — unresolved Sonar batch${chunks.length > 1 ? ` (${index + 1}/${chunks.length})` : ''}`,
    '',
    `Head: \`${batch.meta.head}\``,
    `Reason: **${reason}**`,
    `Providers: ${tried ? `\`${tried}\`` : '(fixer did not run)'}`,
    `Source: [SonarQube run and artifact \`${artifactName}\`](${runUrl})`,
    '',
    batchSummary(batch),
    '',
    '<details><summary>Findings</summary>',
    '',
    '```text',
    chunk,
    '```',
    '</details>',
  ].join('\n'));
}
