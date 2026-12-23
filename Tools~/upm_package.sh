#!/usr/bin/env bash
# The package as a Unity project installs it: the files of one revision that a
# project compiles, imports or reads, as a git tree. The `upm` branch is made of
# these trees (.github/workflows/upm-branch.yml).
#
#   bash "Tools~/upm_package.sh" [rev]       # prints the tree id; a summary on stderr
#   git archive "$(bash "Tools~/upm_package.sh")" | tar -x -C /tmp/meshlab-upm
#
# Unity installs a git URL by a shallow clone of one commit and copies its whole
# tree into Library/PackageCache. Folders ending in ~ are not imported, but they
# are still downloaded and copied, and Tests/ comes along whether or not the
# project lists the package in "testables". On main that is ~40 MB of
# documentation images and research data, the native sources, the tools and the
# tests round the ~11 MB a project uses.
#
# Every top-level entry of the repository is either shipped or kept on main; a
# new one is refused until it is put in one of the two lists, so nothing a
# project needs is left out and nothing heavy slips in unnoticed. A folder a
# project reads inside one that is kept back is named in SHIP_INSIDE.
set -euo pipefail

# Shipped: what a project needs (a `.meta` next to an entry goes with it).
SHIP=(
  Editor
  Runtime
  Plugins
  Shaders
  package.json
  README.md
  CHANGELOG.md
  LICENSE
  LICENSE.md
  "Third Party Notices.md"
  THIRD-PARTY-NOTICES.md
)

# Shipped out of a folder that is kept on main: the guide the window shows beside
# its tabs (Editor/Guide/GuideLibrary.cs reads it from the package).
SHIP_INSIDE=(
  Documentation~/Guide
)

# Kept on main only: development, research and the tests. The tests install
# from main (the git URL without #upm), see README "Running the tests".
KEEP=(
  Documentation~
  Tools~
  Native~
  Tests
  .github
  .claude
  .codex
  .vscode
  AGENTS.md
  CLAUDE.md
  REVIEW.md
  .gitignore
  .gitattributes
  .npmignore
  .prettierignore
)

rev="${1:-HEAD}"
commit=$(git rev-parse --verify "${rev}^{commit}")

in_list() {
  local name="$1"; shift
  local item
  for item in "$@"; do
    [ "$item" = "$name" ] && return 0
  done
  return 1
}

drop=()
unknown=()
while IFS= read -r -d '' entry; do
  base="${entry%.meta}"
  if in_list "$base" "${SHIP[@]}"; then
    continue
  elif in_list "$base" "${KEEP[@]}"; then
    drop+=("$entry")
  else
    unknown+=("$entry")
  fi
done < <(git ls-tree -z --name-only "$commit")

if [ "${#unknown[@]}" -gt 0 ]; then
  for entry in "${unknown[@]}"; do
    echo "::error::'$entry' is neither shipped nor kept on main: add it to SHIP or KEEP in Tools~/upm_package.sh" >&2
  done
  exit 1
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export GIT_INDEX_FILE="$work/index"
git read-tree "$commit"
if [ "${#drop[@]}" -gt 0 ]; then
  git --literal-pathspecs rm -r -q --cached -- "${drop[@]}"
fi
for folder in "${SHIP_INSIDE[@]}"; do
  # A revision from before the folder has nothing to put back.
  if git cat-file -e "$commit:$folder" 2>/dev/null; then
    git read-tree --prefix="$folder/" "$commit:$folder"
  fi
done
tree=$(git write-tree)
unset GIT_INDEX_FILE

if ! git cat-file -e "$tree:package.json" 2>/dev/null; then
  echo "::error::the package has no package.json" >&2
  exit 1
fi

sum() { git ls-tree -r -l "$1" | awk '{ n++; s += $4 } END { printf "%d files, %.1f MB", n, s / 1048576 }'; }
echo "Package: $(sum "$tree"); the whole revision: $(sum "$commit")" >&2
echo "Kept on main only: ${drop[*]:-nothing} (but ${SHIP_INSIDE[*]})" >&2
echo "$tree"
