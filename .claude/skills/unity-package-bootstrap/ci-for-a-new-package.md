# CI for a new package: GameCI

UnityMeshLab does not use this: its tests run on its own Unity machines (`unity-ci-validation/SKILL.md`). For a new
package without such a machine this workflow on GitHub's runners is the place to start. It needs a Unity licence that
can be activated there; without one it skips the tests and stays green.

Add it as `.github/workflows/ci.yml` after the check for leftover placeholders: that check would take `${{ }}` for one.

```yaml
name: ci
on:
  push:
    branches: [main]
    tags: ['v*']
  pull_request:
    branches: [main]

permissions:
  contents: read

jobs:
  check-license:
    runs-on: ubuntu-latest
    outputs:
      has-license: ${{ steps.check.outputs.has-license }}
    steps:
      - id: check
        env:
          HAS_PERSONAL: ${{ secrets.UNITY_LICENSE != '' }}
          HAS_PRO: ${{ secrets.UNITY_SERIAL != '' && secrets.UNITY_EMAIL != '' && secrets.UNITY_PASSWORD != '' }}
        run: |
          if [ "$HAS_PERSONAL" = "true" ] || [ "$HAS_PRO" = "true" ]; then
            echo "has-license=true" >> "$GITHUB_OUTPUT"
          else
            echo "has-license=false" >> "$GITHUB_OUTPUT"
            echo "::notice::Unity licence secrets not configured, the tests are skipped."
          fi

  editmode:
    needs: check-license
    if: needs.check-license.outputs.has-license == 'true'
    runs-on: ubuntu-latest
    permissions:
      contents: read
      checks: write
    strategy:
      fail-fast: false
      matrix:
        unity-version: ['6000.0.33f1']
    steps:
      - uses: actions/checkout@v4
        with: { lfs: true }
      - uses: actions/cache@v4
        with:
          path: Library
          key: Library-${{ matrix.unity-version }}-${{ hashFiles('Packages/**/*.json', '**/*.asmdef') }}
          restore-keys: |
            Library-${{ matrix.unity-version }}-
      - uses: game-ci/unity-test-runner@v4
        env:
          UNITY_LICENSE: ${{ secrets.UNITY_LICENSE }}
          UNITY_SERIAL: ${{ secrets.UNITY_SERIAL }}
          UNITY_EMAIL: ${{ secrets.UNITY_EMAIL }}
          UNITY_PASSWORD: ${{ secrets.UNITY_PASSWORD }}
        with:
          unityVersion: ${{ matrix.unity-version }}
          testMode: editmode
          artifactsPath: artifacts/${{ matrix.unity-version }}
          githubToken: ${{ secrets.GITHUB_TOKEN }}
      - uses: actions/upload-artifact@v4
        if: always()
        with:
          name: test-results-${{ matrix.unity-version }}
          path: artifacts/**/*.xml

  summary:
    needs: [check-license, editmode]
    if: always()
    runs-on: ubuntu-latest
    steps:
      # Skipped is fine when the gate ran and found no licence; a failure or a cancelled run is not.
      - env:
          GATE: ${{ needs.check-license.result }}
          RESULT: ${{ needs.editmode.result }}
        run: '[ "$GATE" = "success" ] && { [ "$RESULT" = "success" ] || [ "$RESULT" = "skipped" ]; }'

  release:
    needs: summary
    # Without always() a skipped editmode further up skips this job too.
    if: always() && needs.summary.result == 'success' && startsWith(github.ref, 'refs/tags/v')
    runs-on: ubuntu-latest
    permissions:
      contents: write
    steps:
      - uses: actions/checkout@v4
      - uses: softprops/action-gh-release@v2
        with:
          generate_release_notes: true
```

## Before the first run

- Replace each `@vN` with the commit of the action's current release, the version in a comment beside it.
- The matrix names full Unity versions (`6000.0.33f1`, never `6000.0`): the package's minimum and the current LTS.
- The test runner opens a Unity project. When the repository is only a package, read the action's own documentation on
  testing a package.

## The licence

- Unity no longer activates a Personal licence by hand (`.alf` to `.ulf`). A Personal project has three ways:
  1. Keep the licence gate above. The tests are skipped, and a green run then says nothing about the package: add jobs
     that need no Unity (`.meta` files, `package.json`, a compile against reference assemblies).
  2. Try the `.ulf` of a machine where Unity is active, encoded with `base64 -w0` or as it is, in the secret
     `UNITY_LICENSE`. The file is bound to that machine and usually fails on a hosted runner.
     It stands in `C:\ProgramData\Unity\Unity_lic.ulf` on Windows, `/Library/Application Support/Unity/Unity_lic.ulf` on
     macOS, `~/.local/share/unity3d/Unity/Unity_lic.ulf` on Linux.
  3. A self-hosted runner on a machine with an active Unity, as UnityMeshLab has.
- Pro and Enterprise: the secrets `UNITY_SERIAL`, `UNITY_EMAIL` and `UNITY_PASSWORD`.
- A pull request from a fork gets no secrets, so the gate skips the tests there too.
- The `summary` job is the one to require in the branch's protection. Without it a skipped matrix shows as a skipped
  check, and a protection rule may take that for a failure.
- A test job that fails within seconds has no licence variables: look at the gate first.
