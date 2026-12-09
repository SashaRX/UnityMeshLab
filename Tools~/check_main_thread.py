#!/usr/bin/env python3
"""Reject new code that holds Unity's main thread.

Mesh Lab must never freeze the editor: long work runs on a worker or in short slices
(UiJob.OnWorker / UiJob.InSlices), with Cancel clickable all along. A few constructs
hold the main thread for as long as the work takes, and each place that still uses one
is listed with its reason in Tools~/main_thread_holds.txt:

  at-once      UiJob.AtOnce(...): one call on the main thread, the editor waits for it.
  sync-run     UvProgress.Begin(...) outside UiJob: an operation that owns the progress
               strip and runs to its end in the caller's frame.
  block-wait   .GetAwaiter().GetResult(), Task.WaitAll(...), .Wait(), Process.WaitForExit: the caller waits
               for a task (allowed on a task known to be complete, and listed so).
  sleep        Thread.Sleep(...).
  modal-bar    EditorUtility.DisplayProgressBar / DisplayCancelableProgressBar.
  refresh      AssetDatabase.Refresh(): reimports whatever changed in the project.
  import       AssetDatabase.ImportAsset, SaveAndReimport, PrefabUtility.LoadPrefabContents /
               SaveAsPrefabAsset, ModelExporter.Export: a synchronous import or export of an
               asset; Unity has no asynchronous form, and it runs third-party postprocessors too.
               Each place says whose file it imports and why it cannot be avoided; one is never
               inside a loop of a step, and a temporary copy is not imported where a read of the
               file would do.
  fbx-load     FbxSourceDocument.Load(...): the FBX SDK reads a whole file. Allowed on a worker
               (no Unity object in it), and listed so; on the main thread it is a hold.
  project-scan AssetDatabase.FindAssets / GetDependencies / GetAllAssetPaths,
               EditorUtility.CollectDependencies, Resources.FindObjectsOfTypeAll: work that grows
               with the project or the open scenes. A large project turns one call into minutes:
               each place says what bounds it (a name filter, one asset, a step per asset).
  save-assets  AssetDatabase.SaveAssets, EditorSceneManager.OpenScene: writes every dirty asset,
               or loads a whole scene, in one call.

The list holds a count per file and kind. A file with more of a kind than listed fails
(a new hold: make the work a worker stage or slices instead, or, for a Unity call that
cannot be split, list it with the reason). A file with fewer fails too (the list is
stale: lower the count, so it only ever shrinks).
"""
import argparse
from pathlib import Path
import re
import sys
import tempfile



KINDS = {
    'at-once': re.compile(r'\.\s*AtOnce\s*\('),
    'sync-run': re.compile(r'\bUvProgress\s*\.\s*Begin\s*\('),
    'block-wait': re.compile(r'\.\s*GetAwaiter\s*\(\s*\)\s*\.\s*GetResult\s*\(|\bTask\s*\.\s*WaitAll\s*\(|\.\s*Wait\s*\(\s*\)|\.\s*WaitForExit\s*\('),
    'sleep': re.compile(r'\bThread\s*\.\s*Sleep\s*\('),
    'modal-bar': re.compile(r'\bEditorUtility\s*\.\s*Display(?:Cancelable)?ProgressBar\s*\('),
    'refresh': re.compile(r'\bAssetDatabase\s*\.\s*Refresh\s*\('),
    'import': re.compile(r'\bAssetDatabase\s*\.\s*ImportAsset\s*\(|\.\s*SaveAndReimport\b|\bPrefabUtility\s*\.\s*(?:LoadPrefabContents|SaveAsPrefabAsset\w*)\s*\(|\bModelExporter\s*\.\s*Export\w*\s*\('),
    'fbx-load': re.compile(r'\bFbxSourceDocument\s*\.\s*Load\s*\('),
    'project-scan': re.compile(r'\bAssetDatabase\s*\.\s*(?:FindAssets|GetDependencies|GetAllAssetPaths)\s*\(|\bEditorUtility\s*\.\s*CollectDependencies\s*\(|\bResources\s*\.\s*FindObjectsOfTypeAll\b'),
    'save-assets': re.compile(r'\bAssetDatabase\s*\.\s*SaveAssets\s*\(|\bEditorSceneManager\s*\.\s*OpenScene\s*\('),
}

# Where the constructs themselves are defined: not a use.
OWNERS = {
    'sync-run': {'Editor/Core/Ui/UiJob.cs', 'Editor/Core/Framework/UvProgress.cs'},
}

LIST = 'Tools~/main_thread_holds.txt'


def strip(code):
    """Blank out comments and literal text, keeping line breaks so line numbers hold.

    The code inside an interpolated string's holes ({...}) is kept: a call there runs
    like any other. Verbatim (@"...", $@"...", @$"...") and raw-free C# strings are
    handled; nested holes and strings inside holes are followed by a small stack.
    """
    out = list(code)
    i, n = 0, len(code)

    def blank(a, b):
        for k in range(a, b):
            if out[k] != '\n':
                out[k] = ' '

    def string_end(i, interpolated, verbatim):
        """Blank a string starting at its opening quote i; returns the index after it."""
        start = i
        i += 1
        text_from = i
        while i < n:
            c = code[i]
            if verbatim and c == '"':
                if i + 1 < n and code[i + 1] == '"':
                    i += 2
                    continue
                blank(text_from, i)
                return i + 1
            if not verbatim and c == '\\':
                i += 2
                continue
            if not verbatim and c == '"':
                blank(text_from, i)
                return i + 1
            if not verbatim and c == '\n':
                blank(text_from, i)
                return i
            if interpolated and c == '{':
                if i + 1 < n and code[i + 1] == '{':
                    i += 2
                    continue
                blank(text_from, i)
                i = code_end(i + 1)
                text_from = i
                continue
            i += 1
        blank(text_from, n)
        return n

    def code_end(i):
        """Scan code inside a hole from i to its closing brace; returns the index after it."""
        depth = 0
        while i < n:
            j = token(i)
            if j is not None:
                i = j
                continue
            c = code[i]
            if c == '{':
                depth += 1
            elif c == '}':
                if depth == 0:
                    return i + 1
                depth -= 1
            i += 1
        return n

    def token(i):
        """A comment, string or char starting at i: blanked, returns the index after it; else None."""
        if code.startswith('//', i):
            j = code.find('\n', i)
            j = n if j < 0 else j
            blank(i, j)
            return j
        if code.startswith('/*', i):
            j = code.find('*/', i + 2)
            j = n if j < 0 else j + 2
            blank(i, j)
            return j
        for prefix, interpolated, verbatim in (('$@"', True, True), ('@$"', True, True), ('$"', True, False), ('@"', False, True), ('"', False, False)):
            if code.startswith(prefix, i):
                return string_end(i + len(prefix) - 1, interpolated, verbatim)
        if code[i] == "'":
            j = i + 1
            while j < n and code[j] not in "'\n":
                j += 2 if code[j] == '\\' else 1
            j = min(j + 1, n)
            blank(i + 1, j - 1)
            return j
        return None

    while i < n:
        j = token(i)
        i = j if j is not None else i + 1
    return ''.join(out)


def scan(root):
    """{(path, kind): [line numbers]} for every hold under Editor/."""
    found = {}
    for file in sorted((root / 'Editor').rglob('*.cs')):
        rel = file.relative_to(root).as_posix()
        code = strip(file.read_text(encoding='utf-8-sig', errors='replace'))
        for kind, pattern in KINDS.items():
            if rel in OWNERS.get(kind, ()):
                continue
            for match in pattern.finditer(code):
                found.setdefault((rel, kind), []).append(code.count('\n', 0, match.start()) + 1)
    return found


def read_list(path):
    """{(path, kind): (count, reason)}; a malformed line is an error."""
    listed, errors = {}, []
    if not path.exists():
        return listed, errors
    for number, line in enumerate(path.read_text(encoding='utf-8').splitlines(), 1):
        text = line.strip()
        if not text or text.startswith('#'):
            continue
        parts = [p.strip() for p in text.split('|', 3)]
        if len(parts) != 4 or parts[1] not in KINDS or not parts[2].isdigit() or not parts[3]:
            errors.append(f'{LIST}:{number}: expected "path | kind | count | reason" with a kind of {", ".join(KINDS)}')
            continue
        key = (parts[0], parts[1])
        if key in listed:
            errors.append(f'{LIST}:{number}: {parts[0]} {parts[1]} is listed twice')
            continue
        listed[key] = (int(parts[2]), parts[3])
    return listed, errors


def check(root):
    found = scan(root)
    listed, errors = read_list(root / LIST)
    for key in sorted(set(found) | set(listed)):
        lines = found.get(key, [])
        allowed = listed.get(key, (0, ''))[0]
        path, kind = key
        if len(lines) > allowed:
            where = ', '.join(f'{path}:{n}' for n in lines)
            errors.append(f'{path}: {len(lines)} {kind} where {allowed} are listed ({where}). This holds Unity\'s main thread: '
                          f'run the work as a UiJob worker stage or in short slices. Only a Unity call that cannot be split may be '
                          f'listed in {LIST}, with its reason.')
        elif len(lines) < allowed:
            errors.append(f'{path}: {len(lines)} {kind} where {allowed} are listed: lower the count in {LIST} '
                          f'(or remove the line at 0), so the list only shrinks.')
    return errors


def self_test():
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        (root / 'Editor' / 'Core' / 'Ui').mkdir(parents=True)
        (root / 'Tools~').mkdir()
        (root / 'Editor' / 'Core' / 'Ui' / 'UiJob.cs').write_text('void S(){ UvProgress.Begin("x"); }')
        tab = root / 'Editor' / 'Tab.cs'
        tab.write_text(
            '// job.AtOnce("in a comment", () => {});\n'
            'var s = "AtOnce( in a string .Wait() Thread.Sleep(";\n'
            'new UiJob("t")\n'
            '    .AtOnce("Writing", () => Write())\n'
            '    .OnWorker("Work", w => Work(w));\n'
            'task.GetAwaiter().GetResult();\n')
        listing = root / LIST
        listing.write_text('Editor/Tab.cs | at-once | 1 | The FBX import cannot be split.\n'
                           'Editor/Tab.cs | block-wait | 1 | The task is complete when read.\n')
        assert check(root) == [], check(root)
        tab.write_text(tab.read_text() + 'var t = $"{(x ? "a" : "b")} {{AtOnce(}} @{y}";\nvar v = @"a "" .Wait() b";\n')
        assert check(root) == [], check(root)
        tab.write_text(tab.read_text() + 'Log($"held {task.GetAwaiter().GetResult()} s");\n')
        errors = check(root)
        assert len(errors) == 1 and 'block-wait' in errors[0] and 'Tab.cs:9' in errors[0], errors
        tab.write_text(tab.read_text().replace('Log($"held {task.GetAwaiter().GetResult()} s");\n', ''))
        tab.write_text(tab.read_text() + 'job.AtOnce("More", () => {});\n')
        errors = check(root)
        assert len(errors) == 1 and 'at-once' in errors[0] and 'Tab.cs:9' in errors[0], errors
        tab.write_text('task.GetAwaiter().GetResult();\n')
        errors = check(root)
        assert len(errors) == 1 and 'lower the count' in errors[0], errors
        listing.write_text('Editor/Tab.cs | block-wait | 1 |\n')
        assert any('expected' in e for e in check(root)), check(root)
        listing.write_text('Editor/Tab.cs | block-wait | 1 | ok\n')
        (root / 'Editor' / 'Other.cs').write_text('System.Threading.Thread.Sleep(5); AssetDatabase.Refresh(); x.Wait();\n'
                                                  'EditorUtility.DisplayCancelableProgressBar("a", "b", 0);\n')
        kinds = sorted(e.split(' ')[2] for e in check(root))
        assert kinds == ['block-wait', 'modal-bar', 'refresh', 'sleep'], kinds
        (root / 'Editor' / 'Other.cs').write_text('AssetDatabase.ImportAsset(p); importer.SaveAndReimport(); Run(imp.SaveAndReimport);\n'
                                                  'using var d = FbxSourceDocument.Load(p); AssetDatabase.FindAssets("t:Prefab");\n'
                                                  'AssetDatabase.GetDependencies(p, true); AssetDatabase.SaveAssets(); PrefabUtility.LoadPrefabContents(p);\n')
        errors = check(root)
        counts = {e.split(' ')[2]: int(e.split(' ')[1]) for e in errors}
        assert counts == {'import': 4, 'fbx-load': 1, 'project-scan': 2, 'save-assets': 1}, errors
    print('check_main_thread self-test passed')


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--root', default=Path(__file__).resolve().parent.parent, type=Path)
    parser.add_argument('--self-test', action='store_true')
    parser.add_argument('--print', action='store_true', help='print what is found, in the list\'s form')
    args = parser.parse_args()
    if args.self_test:
        self_test()
        return 0
    if args.print:
        for (path, kind), lines in sorted(scan(args.root).items()):
            print(f'{path} | {kind} | {len(lines)} | lines {", ".join(map(str, lines))}')
        return 0
    errors = check(args.root)
    for error in errors:
        print('error: ' + error)
    if errors:
        return 1
    print('No new place holds the main thread.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
