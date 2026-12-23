---
name: repo-auditor
description: Audit the UnityMeshLab repository for what CI does not check (skills, AGENTS.md, CLAUDE.md and the documents against the code, dead links and paths, names of removed things, leftovers, private data). Use when asked to audit or clean up the repository, to check its documentation, or before a release. Reads only, and gives findings with file and line, each with its fix.
---

# repo-auditor

CI already checks that each `.meta` file exists, the JSON, the compile, the tests, the assembly boundaries, main-thread holds and the contents of the package: read its last run on main and do not repeat it. This audit is for the rest, which goes stale without a sign.

## What to look at

| Where | Question |
|---|---|
| `CLAUDE.md`, `AGENTS.md`, `.claude/skills/` | Does each type, method, file and script they name exist? Do two of them say different things? |
| `Documentation~/Dev/` | Does a document describe what the code does today? Is it a status report, or a plan that was carried out or dropped? Is it in the index? |
| `Documentation~/Dev/EXPERIMENTS.md` | Does each experiment still say what was tried and why it was dropped? It is kept so that nobody repeats it: never cut for length. |
| `.meta` files | Do two of them have the same GUID? Did a file that was moved or edited get a new one? No check in CI looks at GUIDs. |
| `README.md`, the guide, `package.json` | Are the words those of the interface? Are the version, the install line and the list of tabs right? |
| comments and headers in `Editor/`, `Tools~/`, `.github/` | A size, a time or a count that was true once; a pull request number where the reason should stand |
| the lists | `Tools~/main_thread_holds.txt`, `Tools~/editmode-shard-weights.txt`, `SHIP` and `KEEP` in `Tools~/upm_package.sh`, `.npmignore`, `.github/CODEOWNERS`, `paths` in the workflows: entries for things that are gone |
| everything | Paths, scene and object names of a private project; keys and addresses; files nobody uses |

## How to look

```bash
# relative links of the documents that lead nowhere (an index in brackets followed by parentheses, as the changelog has, is no link)
python3 - <<'PY'
import re, subprocess
from pathlib import Path
for name in subprocess.check_output(['git', 'ls-files', '*.md'], text=True).splitlines():
    text = Path(name).read_text(encoding='utf-8')
    for link in re.findall(r'\]\(([^)#\s]+)', text):
        if '://' not in link and not (Path(name).parent / link).exists():
            print(f'{name}: {link}')
PY

# paths in backticks that do not exist (some are examples: read the list)
git grep -ohE '`[A-Za-z~._-]+(/[A-Za-z0-9~._-]+)+\.(cs|py|ps1|md|yml|sh|mjs|txt)`' -- '*.md' | tr -d '`' | sort -u |
  while read -r f; do [ -e "$f" ] || echo "$f"; done

# GUIDs that two .meta files share
git grep -hE '^guid: ' -- '*.meta' | sort | uniq -d

# paths of somebody's machine
git grep -nIE '[A-Z]:\\(Users|Projects)|/home/|/Users/' -- ':!*.meta'

# files that nothing names (a test script found by its name is not a finding)
git ls-files 'Tools~/*' | while read -r f; do
  [ "$(git grep -lF "$(basename "$f")" | grep -vxF "$f" | wc -l)" -eq 0 ] && echo "$f"; done
```

For a type or a method a document names: `git grep -nw <Name> -- '*.cs'`. For a claim of behaviour, read the code; a document that agrees with another document proves nothing.

## The report

```
# Audit at <short-sha>

- [critical] Documentation~/Dev/X.md:12: a path of a private project. Replace it with C:\Projects\YourGame.
- [warning] CLAUDE.md:40: names `Foo.Bar`, removed. The call is `Foo.Baz` now.
- [info] Tools~/old.py: nothing uses it since 2026-10. Delete it.
```

`critical` is what must not be public or sends somebody wrong at once, `warning` is wrong, `info` is untidy. Sort by severity, one line each, with the fix. Say what was not checked. The audit changes no file: fixes are a separate task.

## Further reading

- `repo-conventions/SKILL.md`
- `unity-package-reviewer/SKILL.md`
- `_checklists/package-release.md`
