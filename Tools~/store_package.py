#!/usr/bin/env python3
"""Makes the package as it goes to the Unity Asset Store: the one of the `upm` branch
(Tools~/upm_package.sh) without what the store does not take.

The store's submission guidelines, 1.2 (last updated 2026-10-23), refuse a component whose
licence keeps a product open (GPL, LGPL) or asks for attribution as Apache 2.0 does, and want
the others listed in `Third-Party Notices.txt`. So this leaves out

  - `meshlab-rays`, the library with Intel Embree (Apache-2.0): Mesh Lab then casts its rays in
    C# or Burst, as it does on macOS;
  - the READMEs, the repository's page on GitHub with how to install from there: the guide is
    in the package, and the window shows it;

and holds the rest to the rules: every library is in the notices and the other way
round, each licence there is one the store takes, there is no program, no path is too long,
no namespace has "Unity" in it.
A rule that is broken ends it with an error. What only a person can settle before a submission
is listed at the end and is no error.

    python3 Tools~/store_package.py --out <folder> [--rev HEAD]   # <folder>/com.sasharx.unitymeshlab
    python3 Tools~/store_package.py --check [--rev HEAD]          # only the rules; CI runs this
    python3 Tools~/store_package.py --self-test

It takes committed files, not the working tree. To submit, put the folder into the Packages/
folder of a Unity project and upload it with Unity's Asset Store Publishing Tools.
"""
import argparse
import io
import json
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import tempfile

ROOT = Path(__file__).resolve().parent.parent
LEFT_OUT = (
    'Plugins/x86_64/meshlab-rays.dll',
    'Plugins/x86_64/libmeshlab-rays.so',
    'README.md',
    'README.ru.md',
)
LEFT_OUT_LIBRARIES = ('meshlab-rays',)
NOTICES = 'THIRD-PARTY-NOTICES.md'
STORE_NOTICES = 'Third-Party Notices.txt'
LICENCES = ('MIT', 'BSD-2-Clause', 'BSD-3-Clause', 'Zlib', 'public domain')
LIBRARY_FILES = ('.dll', '.so', '.dylib')
PROGRAMS = ('.exe', '.apk', '.msi', '.bat', '.cmd', '.com', '.ps1', '.sh', '.app')  # an .app is a folder
PATH_LIMIT = 140  # guideline 2.1.e says 150, Unity's own validation of a package 140; counted from the project's root, the strictest
MANIFEST = ('name', 'displayName', 'version', 'unity', 'unityRelease', 'author', 'description')  # 5.2.e
ROW = re.compile(r'^\| (?!Project \|)(?!-)(.+?) \| `([^`]+)` \| (.+?) \|$')


def store_notices(text):
    """The notices without the rows and the texts of what is left out."""
    left = {name for name, library, _ in rows(text) if library in LEFT_OUT_LIBRARIES}
    kept, skipping = [], False
    for line in text.splitlines():
        row = ROW.match(line)
        if row and row.group(1) in left:
            continue
        if line.startswith('## '):
            skipping = line[3:].strip() in left
        if not skipping:
            kept.append(line)
    return '\n'.join(kept).rstrip() + '\n'


def rows(text):
    """(project, library, licence) of the table at the top of the notices."""
    return [m.groups() for m in map(ROW.match, text.splitlines()) if m]


def library_of(path):
    name = Path(path).stem
    return name[3:] if name.startswith('lib') else name


def make(files, notices_name=NOTICES):
    """The store's files from the package's: {path: bytes}. Raises ValueError for one that should be there and is not."""
    missing = [path for path in (*LEFT_OUT, notices_name, 'package.json') if path not in files]
    if missing:
        raise ValueError('not in the package: ' + ', '.join(missing) + ' (renamed? then Tools~/store_package.py too)')
    left = {path + end for path in LEFT_OUT for end in ('', '.meta')}
    made = {path: data for path, data in files.items() if path not in left}
    made[STORE_NOTICES] = store_notices(made.pop(notices_name).decode('utf-8')).encode('utf-8')
    if notices_name + '.meta' in made:
        made[STORE_NOTICES + '.meta'] = made.pop(notices_name + '.meta')
    return made


def broken_rules(files):
    found = []
    notices = files[STORE_NOTICES].decode('utf-8')
    listed = rows(notices)
    if not listed:
        found.append(f'{STORE_NOTICES}: no table of the third-party projects')
    for project, _, licence in listed:
        if licence not in LICENCES:
            found.append(f'{STORE_NOTICES}: {project} is under {licence}, which is not among the licences known to pass')
    for name in ('Apache License', 'GNU ', 'Mozilla Public License'):
        if name in notices:
            found.append(f'{STORE_NOTICES}: still has the text "{name.strip()}"')
    named = {library for _, library, _ in listed}
    there = {library_of(path) for path in files if path.lower().endswith(LIBRARY_FILES)}
    found += [f'{STORE_NOTICES}: the library {library} is not in it' for library in sorted(there - named)]
    found += [f'{STORE_NOTICES}: names {library}, which is not in the package' for library in sorted(named - there)]
    found += [f'{path}: a program' for path in sorted(files)
              if any(part.endswith(PROGRAMS) for part in path.lower().split('/'))]
    spaces = {m for path, data in files.items() if path.endswith('.cs')
              for m in re.findall(r'^\s*namespace\s+([\w.]+)', data.decode('utf-8-sig'), re.M)}
    found += [f'the namespace {space} has "Unity" in it (guideline 2.5.a)' for space in sorted(spaces) if 'unity' in space.lower()]
    package = json.loads(files['package.json'])['name']
    for path in sorted(files):
        length = len(f'Packages/{package}/{path}')
        if length >= PATH_LIMIT:
            found.append(f'{path}: {length} characters from the project\'s root, the store takes less than {PATH_LIMIT}')
    return found


def still_open(files):
    """What the store asks for and only a person can settle."""
    found = []
    manifest = json.loads(files['package.json'])
    missing = [field for field in MANIFEST if field not in manifest]
    if missing:
        found.append(f'package.json has no {", ".join(missing)} (guideline 5.2.e)')
    return found


def package_files(rev):
    tree = subprocess.run(['bash', str(ROOT / 'Tools~/upm_package.sh'), rev], cwd=ROOT, check=True,
                          stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True).stdout.strip()
    archive = subprocess.run(['git', 'archive', '--format=tar', tree], cwd=ROOT, check=True, stdout=subprocess.PIPE).stdout
    with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
        return {member.name: tar.extractfile(member).read() for member in tar if member.isfile()}


def write(files, folder):
    for path, data in files.items():
        target = folder / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)


def self_test():
    notices = '\n'.join([
        '# Third-party notices', '', '| Project | In | Licence |', '|---|---|---|', '| one | `kept` | MIT |',
        '| Embree | `meshlab-rays` | Apache-2.0 |', '', '## one', 'text of one', '', '## Embree', 'Apache License', '### inside',
        'more', '', '## two', 'text of two', ''])
    files = {path: b'' for path in LEFT_OUT}
    files.update({path + '.meta': b'' for path in LEFT_OUT})
    files.update({
        NOTICES: notices.encode(), NOTICES + '.meta': b'guid', 'Plugins/x86_64/kept.dll': b'', 'Plugins/x86_64/libkept.so': b'',
        'package.json': b'{"name": "a.b", "unity": "6000.0"}', 'Editor/A.cs': b'namespace My.Thing\n{\n}\n'})
    made = make(files)
    assert not [path for path in made if 'rays' in path or path.startswith('README') or path.startswith(NOTICES)], made
    assert made[STORE_NOTICES + '.meta'] == b'guid'
    text = made[STORE_NOTICES].decode()
    assert 'Embree' not in text and 'more' not in text and 'text of one' in text and 'text of two' in text, text
    assert broken_rules(made) == [], broken_rules(made)
    assert any('unityRelease' in line for line in still_open(made))

    def broken(change, word):
        case = dict(made)
        change(case)
        assert any(word in line for line in broken_rules(case)), (word, broken_rules(case))

    broken(lambda f: f.update({'Plugins/new.dll': b''}), 'the library new is not in it')
    broken(lambda f: f.update({'Plugins/OTHER.DLL': b''}), 'the library OTHER is not in it')
    broken(lambda f: [f.pop(path) for path in list(f) if 'kept' in path], 'names kept')
    broken(lambda f: f.update({STORE_NOTICES: text.replace('| MIT |', '| GPL-3.0 |').encode()}), 'GPL-3.0')
    broken(lambda f: f.update({STORE_NOTICES: (text + 'Apache License').encode()}), 'still has')
    broken(lambda f: f.update({STORE_NOTICES: b''}), 'no table')
    broken(lambda f: f.update({'Editor/B.cs': b'namespace My.UnityThing\n{\n}\n'}), 'My.UnityThing')
    broken(lambda f: f.update({'Editor/run.exe': b''}), 'a program')
    broken(lambda f: f.update({'Plugins/Tool.app/Contents/MacOS/Tool': b''}), 'a program')
    broken(lambda f: f.update({'Editor/' + 'x' * 150 + '.cs': b''}), 'characters')
    try:
        make({path: data for path, data in files.items() if path != LEFT_OUT[0]})
    except ValueError as error:
        assert LEFT_OUT[0] in str(error)
    else:
        raise AssertionError('a library that is gone is not noticed')
    with tempfile.TemporaryDirectory() as folder:
        write(made, Path(folder))
        assert (Path(folder) / STORE_NOTICES).read_text() == text
    print('store_package: self-test ok')


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    what = parser.add_mutually_exclusive_group(required=True)
    what.add_argument('--out', type=Path, help='the folder to put the package into')
    what.add_argument('--check', action='store_true', help='only hold the package to the rules')
    what.add_argument('--self-test', action='store_true')
    parser.add_argument('--rev', default='HEAD', help='the revision to take (HEAD)')
    args = parser.parse_args()
    if args.self_test:
        self_test()
        return 0
    try:
        files = make(package_files(args.rev))
    except ValueError as error:
        print(f'::error::store_package: {error}')
        return 1
    found = broken_rules(files)
    for line in found:
        print(f'::error::store_package: {line}')
    if found:
        return 1
    size = sum(map(len, files.values())) / 1048576
    print(f'store_package: {len(files)} files, {size:.1f} MB, no rule of the store broken that can be checked here')
    for line in still_open(files):
        print(f'  before a submission: {line}')
    if args.out:
        folder = args.out / json.loads(files['package.json'])['name']
        if folder.exists():
            print(f'store_package: {folder} is there already; give another folder or take it away first')
            return 1
        write(files, folder)
        print(f'store_package: written to {folder}')
    return 0


if __name__ == '__main__':
    sys.exit(main())
