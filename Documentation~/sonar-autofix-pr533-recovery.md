# Sonar Autofix PR #533 — recovered findings

Investigated 2026-12-06. Original ZIP bytes were downloaded with the GitHub connector's `download_workflow_artifact` action, extracted locally, and SHA-256 checked against the GitHub artifact metadata. All three digests matched. No Sonar provider was invoked during this investigation and no external messages were sent. The original artifact JSON is retained as a regression fixture; this document records the recovery.

## Exact recovery

All three scan bundles contain the same logical advisory in separate throwaway Sonar projects:

- Rule: `csharpsquid:S3776`.
- Location: `Editor/Visibility/VisibilityAnalysis.cs:314`, method `NearestEyes`.
- Message: “Refactor this method to reduce its Cognitive Complexity from 33 to the 15 allowed.”
- MQR impact: `HIGH MAINTAINABILITY`; legacy severity `CRITICAL`; type `CODE_SMELL`.
- `advisory: true`; each scan reports `total=0`, `severe=0`, `advisory=1`, `has_findings=false`.
- `selected.txt`: exactly one byte `0x0a` in all three original artifacts.
- `prompt.md`: empty `FINDINGS:` payload in all three original artifacts.
- `findings.json` and `summary.md`: the advisory above is present.

These are **three records of one logical advisory across three heads**, not three different defects. The logical advisory is recovered completely, including its original issue key for each run.

| Scan run | Analysed head | Artifact | Sonar issue key | Empty backlog comment |
|---|---|---|---|---|
| [47642463923](https://github.com/SashaRX/UnityMeshLab/actions/runs/47642463923) | `f00e36428c0f2006c2999b119024de44e175f3d4` | [15984358749](https://github.com/SashaRX/UnityMeshLab/actions/runs/47642463923/artifacts/15984358749) | `49b4c9d6-f814-43e1-a64c-c0c3f9c97288` | [7456455484](https://github.com/SashaRX/UnityMeshLab/issues/341#issuecomment-7456455484) |
| [47643156233](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643156233) | `6451d6fa6efe263cffc5e4f3189f3653c5984c03` | [15985560094](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643156233/artifacts/15985560094) | `50e8ce42-5668-4323-b727-53a110626b54` | [7456546364](https://github.com/SashaRX/UnityMeshLab/issues/341#issuecomment-7456546364) |
| [47643683839](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643683839) | `963088b4931cf5530402df34915bd243d5febb1e` | [15985620854](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643683839/artifacts/15985620854) | `12340863-f0ad-44ea-b16a-e74c70da8404` | [7456615781](https://github.com/SashaRX/UnityMeshLab/issues/341#issuecomment-7456615781) |

## Evidence and cause

The producer selected only gating findings for `selected.txt` and the fixer prompt. The reusable workflow enabled its fix step from the complete `findings.length`. Consequently each advisory-only bundle triggered all three subscription providers with no selected finding. The unresolved report trusted the existing, empty `selected.txt`, producing an empty Findings section in #341.

The scans themselves succeeded with their existing advisory policy. There is no evidence of a gating finding lost in these three runs.

Provider results are identical in all three autofix jobs:

- `claude:quota`: the historical logs report the weekly usage limit and zero model tokens.
- `codex:auth`: the historical logs report a 401 during token refresh.
- `zcode:no-coding-plan`: the historical logs report the absence of a GLM Coding Plan package (1113).
- Outcome: none. No change was pushed by the autofix jobs.

The three throwaway Sonar projects were deleted after their bundles were uploaded, as intended. Recovery therefore uses the archived scan results, rather than a new Sonar query.

## Artifact integrity

| Artifact ID | Bytes | SHA-256 |
|---|---:|---|
| 15984358749 | 2535 | `b04647345a8d5920ff782e945161e766188be26be4a97d5890860161efd9d4f2` |
| 15985560094 | 2533 | `a5bf2a8e88801513bf32dfbbd67d68ed3dddfc37a18685ce3ff8637911b72542` |
| 15985620854 | 2532 | `1fb96e74742515611a8bfdb966ddb96ba935683ac89c31cc3fd821fd75cf488b` |

Metadata expiry dates are 2026-12-13 at 11:14:23, 11:21:44 and 11:27:20 UTC respectively. The local copies preserve all original four files and the ZIPs.

`resolved: true` in these JSON entries is the producer's repository-path resolution flag (`resolved !== null`), not a Sonar resolution status. It must not be described as an already-fixed issue.

## Regression fixture

[`Tools~/fixtures/sonar-pr533/findings.json`](../Tools~/fixtures/sonar-pr533/findings.json)
is a byte-for-byte copy of `findings.json` from artifact `15985620854`, with
no regenerated keys or inferred fields. The expected metadata is:

- PR: `533`.
- Head: `963088b4931cf5530402df34915bd243d5febb1e`.
- Sonar issue key: `12340863-f0ad-44ea-b16a-e74c70da8404`.
- One advisory, zero gating findings.

The original fixture intentionally has the old producer's schema. Its
`selected.txt` companion was one newline; an absent file and an empty file
must both be tested independently of the complete findings JSON.

## Ready-to-review restoration

The drafts below preserve the historical provider failure and restore each
original advisory with its own key, head and artifact link. No draft has
been published. Publishing or editing GitHub comments requires the user's
explicit confirmation. These texts do not reclassify S3776 as gating and
do not claim a code fix to `NearestEyes`.

## Fix and validation

The patch was prepared from main `33aab06201cb3743d5e7f54932f90c69493843b9`
on local branch `fix/sonar-autofix-findings`. The scanner and the workflow now
share the bounded gating selection. A matching `findings.json` rebuilds both
`selected.txt` and `prompt.md`; a different head or PR cannot supply a fix batch.
The backlog report reads all findings from JSON, keeps advisory and unattempted
gating entries, and splits long reports into complete comments instead of
truncating them. The workflow persists the backlog before telling the PR that
its findings were preserved.

Observed local test run: Node `v24.22.3`, Linux, **36 passed, 0 failed, 0 skipped**:

| Suite | Passed | Coverage |
|---|---:|---|
| `sonar-pr-check.test.mjs` | 17 | Existing scanner core plus producer/selection contract |
| `sonar-autofix.test.mjs` | 16 | Original #533 fixture, actual workflow scripts, missing/empty text inputs, mixed batches, head/PR validation, complete backlog persistence |
| `sonar-fix.test.mjs` | 3 | Actual shell script with fake local providers, quota/auth/no-plan, refused API-key login and missing CLI |

```bash
node --test Tools~/sonar-pr-check.test.mjs Tools~/sonar-autofix.test.mjs Tools~/sonar-fix.test.mjs
```

The provider tests run in disposable Git repositories, with an isolated child
environment and allowlisted local commands. They do not call real providers or
the network. Run them on Linux/WSL; Windows skips the three shell-provider tests.
The new `sonar-tools` job in `meta-check.yml` runs all three suites without Sonar
credentials, a Unity licence or a model subscription.

Additional checks: both edited workflows parsed as YAML; all six inline Bash
steps of `sonar-autofix.yml` passed `bash -n`; both production JavaScript modules
passed `node --check`; `sonar-fix.sh` passed `bash -n`; `git diff --check` passed.

For each of the three original archives, the old workflow's actual Read/Report
scripts were replayed with local GitHub mocks. Every replay produced
`has_issues=true`, `issue_count=1`, and **zero characters** inside the backlog
Findings block. The patched reader on copies of the same bundles returned
`advisory-only`, zero selected findings, and the original advisory key intact.

No live Sonar scan, GitHub workflow run, provider call, push or comment update
was performed as part of validating this patch. `ADVISORY_RULES`, scanner
exclusions and issue states were not changed. A subsequent authorized GitHub
run will verify the complete runner integration.

## Reproducibility

The archive checksums above permit independent verification of the original ZIPs. The large historical job logs and archives are not included in the repository; the exact final findings JSON is retained in the small regression fixture.

An authenticated local GitHub CLI can independently retrieve each original bundle:

```bash
gh run download 47642463923 --repo SashaRX/UnityMeshLab --name sonar-pr-findings-533 --dir recovered/47642463923
gh run download 47643156233 --repo SashaRX/UnityMeshLab --name sonar-pr-findings-533 --dir recovered/47643156233
gh run download 47643683839 --repo SashaRX/UnityMeshLab --name sonar-pr-findings-533 --dir recovered/47643683839
```

No unavailable historical data is needed to reconstruct these three findings. A new live Sonar analysis would be required to determine whether the advisory still exists after later code changes; this recovery reports only the three analysed heads.


### Replacement draft for comment 7456455484

Target: [original backlog comment](https://github.com/SashaRX/UnityMeshLab/issues/341#issuecomment-7456455484).

````markdown
### PR #533 — unresolved Sonar batch

Head: `f00e36428c0f2006c2999b119024de44e175f3d4`
Reason: **no subscription fixer completed (not logged in, quota exhausted, timed out or failed)**
Providers: `claude:quota codex:auth zcode:no-coding-plan`

Recovery from the original [Sonar findings artifact](https://github.com/SashaRX/UnityMeshLab/actions/runs/47642463923/artifacts/15984358749): this scan contained **0 gating findings and 1 advisory finding**. The original `selected.txt` was one newline, because the fixer batch selected only gating findings. The advisory below was present in `findings.json` and `summary.md`; it was not sent to the fixer. This recovery does not change the Sonar rule policy or claim that the finding was fixed.

<details><summary>Findings — recovered advisory</summary>

```text
1. key=49b4c9d6-f814-43e1-a64c-c0c3f9c97288
   rule=csharpsquid:S3776
   severity=HIGH MAINTAINABILITY (legacy CRITICAL)
   advisory=true (reported, not gating)
   path=Editor/Visibility/VisibilityAnalysis.cs
   line=314
   method=NearestEyes
   message=Refactor this method to reduce its Cognitive Complexity from 33 to the 15 allowed.
```

</details>

Source: [scan job](https://github.com/SashaRX/UnityMeshLab/actions/runs/47642463923/job/146059757529).
Original artifact SHA-256: `b04647345a8d5920ff782e945161e766188be26be4a97d5890860161efd9d4f2` (downloaded archive digest verified).
The `resolved: true` field in this bundle means its file path was resolved to a repository file; it does **not** mean that the Sonar issue was fixed.
````

### Replacement draft for comment 7456546364

Target: [original backlog comment](https://github.com/SashaRX/UnityMeshLab/issues/341#issuecomment-7456546364).

````markdown
### PR #533 — unresolved Sonar batch

Head: `6451d6fa6efe263cffc5e4f3189f3653c5984c03`
Reason: **no subscription fixer completed (not logged in, quota exhausted, timed out or failed)**
Providers: `claude:quota codex:auth zcode:no-coding-plan`

Recovery from the original [Sonar findings artifact](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643156233/artifacts/15985560094): this scan contained **0 gating findings and 1 advisory finding**. The original `selected.txt` was one newline, because the fixer batch selected only gating findings. The advisory below was present in `findings.json` and `summary.md`; it was not sent to the fixer. This recovery does not change the Sonar rule policy or claim that the finding was fixed.

<details><summary>Findings — recovered advisory</summary>

```text
1. key=50e8ce42-5668-4323-b727-53a110626b54
   rule=csharpsquid:S3776
   severity=HIGH MAINTAINABILITY (legacy CRITICAL)
   advisory=true (reported, not gating)
   path=Editor/Visibility/VisibilityAnalysis.cs
   line=314
   method=NearestEyes
   message=Refactor this method to reduce its Cognitive Complexity from 33 to the 15 allowed.
```

</details>

Source: [scan job](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643156233/job/146061981422).
Original artifact SHA-256: `a5bf2a8e88801513bf32dfbbd67d68ed3dddfc37a18685ce3ff8637911b72542` (downloaded archive digest verified).
The `resolved: true` field in this bundle means its file path was resolved to a repository file; it does **not** mean that the Sonar issue was fixed.
````

### Replacement draft for comment 7456615781

Target: [original backlog comment](https://github.com/SashaRX/UnityMeshLab/issues/341#issuecomment-7456615781).

````markdown
### PR #533 — unresolved Sonar batch

Head: `963088b4931cf5530402df34915bd243d5febb1e`
Reason: **no subscription fixer completed (not logged in, quota exhausted, timed out or failed)**
Providers: `claude:quota codex:auth zcode:no-coding-plan`

Recovery from the original [Sonar findings artifact](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643683839/artifacts/15985620854): this scan contained **0 gating findings and 1 advisory finding**. The original `selected.txt` was one newline, because the fixer batch selected only gating findings. The advisory below was present in `findings.json` and `summary.md`; it was not sent to the fixer. This recovery does not change the Sonar rule policy or claim that the finding was fixed.

<details><summary>Findings — recovered advisory</summary>

```text
1. key=12340863-f0ad-44ea-b16a-e74c70da8404
   rule=csharpsquid:S3776
   severity=HIGH MAINTAINABILITY (legacy CRITICAL)
   advisory=true (reported, not gating)
   path=Editor/Visibility/VisibilityAnalysis.cs
   line=314
   method=NearestEyes
   message=Refactor this method to reduce its Cognitive Complexity from 33 to the 15 allowed.
```

</details>

Source: [scan job](https://github.com/SashaRX/UnityMeshLab/actions/runs/47643683839/job/146063669420).
Original artifact SHA-256: `1fb96e74742515611a8bfdb966ddb96ba935683ac89c31cc3fd821fd75cf488b` (downloaded archive digest verified).
The `resolved: true` field in this bundle means its file path was resolved to a repository file; it does **not** mean that the Sonar issue was fixed.
````
