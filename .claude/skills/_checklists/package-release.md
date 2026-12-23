# Checklist: a release of Mesh Lab

Most merges are no release: `version-bump.yml` raises the patch after a push to main that touches `Editor/`, `Plugins/` or `Native~/`, and `upm-branch.yml` publishes main to `upm`. A release is a tag with its notes.

## The version

| Bump | When |
|---|---|
| patch | the automatic one; no release branch needed |
| minor | new tabs, new abilities, a group of changes worth announcing |
| major | a project that updates has to do something by hand: a raised Unity minimum, a sidecar or a setting that is no longer read, a removed entry point that build scripts call (`PrepareBatch.Run`) |

The class of a tab is not public API: renaming or removing one is not a major change (`AGENTS.md`).

- [ ] The version follows the table. Read `git log --oneline <previous-tag>..HEAD` and the `[Unreleased]` section.
- [ ] It is three numbers without a suffix. `meta-check.yml` and `version-bump.yml` refuse anything else.

## The release branch

- [ ] `package.json`: `version` set by hand. The bump workflow sees that the push changed it and does not raise it again.
- [ ] `CHANGELOG.md`: `## [Unreleased]` becomes `## [X.Y.Z] - YYYY-MM-DD`, with a new empty `## [Unreleased]` above. `release.yml` looks for a line that starts with `## [X.Y.Z]` and takes the text up to the next `## [`; without it the release gets generated notes and a warning.
- [ ] Each entry says what the user sees, in the words of the interface. What was added and taken back between two releases is not listed.
- [ ] `README.md` and the guide, in both languages, describe what ships.
- [ ] Nothing in the package names a path, a scene or an object of a private project.
- [ ] `bash "Tools~/upm_package.sh"` ends without an error; its file count and size are no surprise.
- [ ] Every check of the pull request is green, the four EditMode shards and `result` among them.
- [ ] What CI does not see and the release touches was run by hand (the list is in `unity-ci-validation/SKILL.md`).

## The tag

- [ ] After the merge, wait until Auto Version Bump and Build Native Libraries are done on main, and check that `version` is still the release's.
- [ ] Tag `vX.Y.Z` on that commit of main. `release.yml` stops when the tag and `package.json` differ.
- [ ] The GitHub release has the notes of the changelog.
- [ ] The tag `upm/vX.Y.Z` exists (`git ls-remote --tags origin 'upm/*'`), so that a project can pin `https://github.com/SashaRX/UnityMeshLab.git#upm/vX.Y.Z`.

## Further reading

- `repo-conventions/SKILL.md`, versions and changelog
- `unity-package-reviewer/SKILL.md`
