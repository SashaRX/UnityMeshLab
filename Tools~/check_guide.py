#!/usr/bin/env python3
"""Holds the guide (Documentation~/Guide) to the interface it describes.

The guide is read twice: on GitHub, and in the window beside the tabs, where a page
answers what the control under the pointer does and a lesson points at a control by the
words on it. A label renamed in code would leave both pointing at nothing, silently.

  - the pages and the lessons are the same files in both languages, with the same marks
    (tab, order, a step's target, whether a done step stays) and the same controls in
    their tables;
  - a page is of a tab there is, has a title and a first paragraph (its card), and its
    mark says only what the window reads; every tab but Start has its page;
  - a control named in bold in a table, and every part of a lesson's target, stands in
    Editor code as a string;
  - a link leads to a file, and each folder's README.md lists every page.

    python3 Tools~/check_guide.py              # the check; exits 1 on a finding
    python3 Tools~/check_guide.py --self-test
"""
import argparse
from pathlib import Path
import re
import sys
import tempfile

LANGUAGES = ('en', 'ru')
INDEX = 'README'
MARK = re.compile(r'^\s*<!--\s*(page|lesson|step)\b(.*?)-->\s*$')
VALUE = re.compile(r'([a-z-]+)=(?:"([^"]*)"|(\S+))')
BOLD = re.compile(r'\*\*(.+?)\*\*')
LINK = re.compile(r'(?<!!)\[[^\]]+\]\(([^)\s]+)\)')
DONE = {'next', 'model', 'tab', 'press', 'finish', 'visible'}
# What a step's mark may say (Editor/Guide/GuideLesson.cs).
STEP = {'tab', 'target', 'done', 'stay'}
# What a page's or a lesson's mark may say (GuidePage.Take in Editor/Guide/GuideLibrary.cs).
HEAD = {'tab', 'order', 'job', 'minutes'}
# The tab whose page is the window's (GuidePane.WindowPage).
START = 'start'
# A comment, or a string: verbatim, plain. An interpolated one is a string whose holes are read as a number.
TOKENS = re.compile(r'/\*[\s\S]*?\*/|//[^\r\n]*|(\$@|@\$)"((?:""|[^"])*)"|@"((?:""|[^"])*)"|(\$?)"((?:\\.|[^"\\\n])*)"|\'(?:\\.|[^\'\\])+\'')
TAB_ID = re.compile(r'new HubTabInfo\(\s*(?:"([^"]+)"|StartId)')


def key(label):
    """UiLandmarks.Key: a label without what changes on it. Kept in step with it by the shared cases of the tests."""
    out, space, i = [], False, 0
    while i < len(label):
        c = label[i]
        if c == '<' and i + 1 < len(label) and (label[i + 1].isalpha() or label[i + 1] == '/'):
            end = label.find('>', i)
            i = len(label) if end < 0 else end + 1
            continue
        if c in ':(\u25b8\n' or (c == "'" and not label[max(0, i - 1):i].strip()):
            if out:
                break
        elif c in '\u2026*' or (c == '.' and i == len(label) - 1) or (c.isdigit() and not of_a_word(label, i)) or stands_for_a_count(label, i):
            pass
        elif c.isspace():
            space = bool(out)
        else:
            if space:
                out.append(' ')
                space = False
            out.append(c.lower())
        i += 1
    # A setting each LOD has is one control, whichever LOD it stands for.
    return re.sub(r'^lod\d+ ', 'lod ', ''.join(out))


def stands_for_a_count(label, at):
    """"Fix N meshes": the N of a page is the number on the button."""
    return label[at] == 'N' and not label[max(0, at - 1):at].isalnum() and not label[at + 1:at + 2].isalnum()


def of_a_word(label, at):
    start = end = at
    while start > 0 and label[start - 1].isdigit():
        start -= 1
    while end < len(label) - 1 and label[end + 1].isdigit():
        end += 1
    return (start > 0 and label[start - 1].isalpha()) or (end < len(label) - 1 and label[end + 1].isalpha())


def unescape(text):
    text = re.sub(r'\\u([0-9a-fA-F]{4})', lambda m: chr(int(m.group(1), 16)), text)
    return text.replace('\\n', '\n').replace('\\"', '"').replace('\\\\', '\\')


def labels_in(code):
    """The keys of every string of a source file."""
    found = set()
    for token in TOKENS.finditer(code):
        if token.group(1):
            text, holes = token.group(2).replace('""', '"'), True
        elif token.group(3) is not None:
            text, holes = token.group(3).replace('""', '"'), False
        elif token.group(5) is not None:
            text, holes = unescape(token.group(5)), bool(token.group(4))
        else:
            continue
        if holes:
            text = re.sub(r'\{[^{}]*\}', '0', text)
        # A menu's or a tooltip's string holds no label of its own past its first line; "Tools/A/B" ends in one.
        for part in {text, text.rsplit('/', 1)[-1]}:
            name = key(part)
            if name:
                found.add(name)
    return found


# "LOD" + i, "UV" + channel, a mesh channel's name: labels put together in code.
MADE = [re.compile(r'lod\d'), re.compile(r'uv\d')]


def values(mark):
    return {m.group(1): m.group(2) if m.group(2) is not None else m.group(3) for m in VALUE.finditer(mark)}


class Page:
    def __init__(self, path, root):
        self.path = path
        self.id = path.stem
        self.where = path.relative_to(root).as_posix()
        self.kind, self.head, self.title, self.summary = None, {}, None, False
        self.steps, self.controls, self.links, self.problems = [], [], [], []
        fenced = False
        for number, line in enumerate(path.read_text(encoding='utf-8').splitlines(), 1):
            if line.strip().startswith('```'):
                fenced = not fenced
                continue
            if not fenced:
                self.read(line, number)

    def read(self, line, number):
        mark = MARK.match(line)
        if mark:
            self.take(mark.group(1), values(mark.group(2)), number)
            return
        self.links += [(number, target) for target in LINK.findall(line)]
        text = line.strip()
        if text.startswith('# ') and self.title is None:
            self.title = text[2:]
        elif text.startswith('## ') and self.kind == 'lesson':
            self.steps.append({'title': text[3:], 'line': number, 'mark': {}})
        elif text.startswith('|'):
            first = text.strip('|').split('|')[0]
            self.controls += [(number, name.replace('`', '')) for name in BOLD.findall(first)]
        elif text and text[0] not in '#><-|!' and self.title is not None and not self.steps:
            self.summary = True

    def take(self, name, head, number):
        if name == 'step':
            if not self.steps:
                self.problems.append((number, 'a step before the first "## " heading'))
            else:
                self.steps[-1]['mark'] = head
        else:
            self.kind, self.head = name, head


def tabs_of(editor):
    source = editor / 'Framework' / 'HubTabGroups.cs'
    return {m.group(1) or 'start' for m in TAB_ID.finditer(source.read_text(encoding='utf-8-sig'))}


def check(root):
    guide, editor = root / 'Documentation~' / 'Guide', root / 'Editor'
    problems = []

    def say(page, line, words):
        problems.append((f'Documentation~/Guide/{page.where}', line, words))

    known, tabs = set(), tabs_of(editor)
    for source in editor.rglob('*.cs'):
        known |= labels_in(source.read_text(encoding='utf-8-sig'))

    def drawn(label):
        name = key(label)
        return name in known or any(made.fullmatch(name) for made in MADE)

    books = {}
    for language in LANGUAGES:
        folder = guide / language
        pages = {p.relative_to(folder).as_posix(): Page(p, guide) for p in sorted(folder.rglob('*.md'))}
        books[language] = pages
        index = pages.get(INDEX + '.md')
        listed = {(folder / target.split('#')[0]).resolve() for _, target in index.links} if index else set()
        if index is None:
            problems.append((f'Documentation~/Guide/{language}', 1, 'no README.md: the list of the pages on GitHub'))
        for page in pages.values():
            for line, words in page.problems:
                say(page, line, words)
            for line, target in page.links:
                if '://' not in target and target[0] != '#' and not (page.path.parent / target.split('#')[0]).exists():
                    say(page, line, f'the link leads to no file: {target}')
            if page.id == INDEX:
                continue
            if index is not None and page.path.resolve() not in listed:
                say(page, 1, f'{language}/README.md does not list it')
            if page.kind is None:
                say(page, 1, 'no <!-- page … --> or <!-- lesson … --> mark')
            for name in sorted(set(page.head) - HEAD):
                say(page, 1, f'a {page.kind} has no "{name}": it takes {", ".join(sorted(HEAD))}')
            if page.head.get('job') not in (None, 'yes'):
                say(page, 1, f'job={page.head["job"]}: a page is a whole job with job=yes, or has no job')
            if not page.title or not page.summary:
                say(page, 1, 'no "# " title with a first paragraph under it: its card has no words')
            for tab in [page.head.get('tab')] + [step['mark'].get('tab') for step in page.steps]:
                if tab is not None and tab not in tabs:
                    say(page, 1, f'no tab has the id {tab} (Editor/Framework/HubTabGroups.cs)')
            for line, name in page.controls:
                if not drawn(name):
                    say(page, line, f'no string of Editor code is the label "{name}"')
            for step in page.steps:
                done = step['mark'].get('done', 'next')
                if done not in DONE:
                    say(page, step['line'], f'done={done} is none of {", ".join(sorted(DONE))}')
                for name in sorted(set(step['mark']) - STEP):
                    say(page, step['line'], f'a step has no "{name}": it takes {", ".join(sorted(STEP))}')
                stay = step['mark'].get('stay')
                if stay not in (None, 'yes'):
                    say(page, step['line'], f'stay={stay}: a step stays with stay=yes, or has no stay')
                elif stay and done == 'next':
                    say(page, step['line'], 'stay=yes on a step that waits for Next anyway: say what makes it done (done=press, ...)')
                if done in ('press', 'finish', 'visible') and not step['mark'].get('target'):
                    say(page, step['line'], f'done={done} waits for a control and names none (target)')
                for part in step['mark'].get('target', '').split('>'):
                    if part.strip() and not drawn(part.strip()):
                        say(page, step['line'], f'no string of Editor code is the label "{part.strip()}"')

    for language in LANGUAGES:
        paged = {page.head.get('tab') for page in books[language].values() if page.kind == 'page'}
        for tab in sorted(tabs - paged - {START}):
            problems.append((f'Documentation~/Guide/{language}', 1, f'the tab {tab} has no page (<!-- page tab={tab} … -->)'))

    first, other = books['en'], books['ru']
    for name in sorted(set(first) ^ set(other)):
        problems.append((f'Documentation~/Guide/{"en" if name in first else "ru"}/{name}', 1, 'the other language has no such page'))
    for name in sorted(set(first) & set(other)):
        a, b = first[name], other[name]
        if a.head != b.head:
            say(b, 1, f'its mark differs from en: {b.head} / {a.head}')
        if [s['mark'] for s in a.steps] != [s['mark'] for s in b.steps]:
            say(b, 1, 'its steps (their number or their marks) differ from en')
        mine, theirs = {key(n) for _, n in a.controls}, {key(n) for _, n in b.controls}
        if mine != theirs:
            say(b, 1, 'its tables name other controls than en: ' + ', '.join(sorted(mine ^ theirs)))
    return problems


def self_test():
    for drawn, named in [('Fix 3 meshes', 'Fix 12 meshes'), ('Fix 3 meshes', 'Fix N meshes'), ('NaN / Inf', 'nan / inf'), ("Work on 'Crate'", 'Work on'), ('Fine-tuning (changed)', 'Fine-tuning'), ('Target: UV0', 'Target'),
                         ('Save\u2026', 'Save'), ('\u25b8 Source', 'Source'), ('<b>Check All</b>', 'check all'),
                         ('LOD2 pixel error', 'LOD0 pixel error'), ('LOD12 triangle limit, %', 'LOD N triangle limit, %')]:
        assert key(drawn) == key(named), (drawn, key(drawn), key(named))
    assert key('UV1') != key('UV2') and key('3D') == '3d'
    assert key('LOD0') != key('LOD1') and key('LOD0 (S)') == 'lod0' and key('LOD1 pixel error') != key('LOD1 triangle limit, %')
    assert labels_in('var a = $"Fix {n} meshes"; // "Not a label"') == {'fix meshes'}
    assert labels_in(r'x("Quote \"a\"", @"C:""b""", "Tools/Mesh Lab/Open")') >= {'quote "a"', 'open'}

    with tempfile.TemporaryDirectory() as folder:
        root = Path(folder)

        def write(path, text):
            (root / path).parent.mkdir(parents=True, exist_ok=True)
            (root / path).write_text(text, encoding='utf-8')

        write('Editor/Framework/HubTabGroups.cs', 'new HubTabInfo("cleanup", "Check a model", "Words.")')
        write('Editor/Tools/CleanupTool.cs', 'UiActions.Button("Check All", "Reads."); UiSection.Fold("Mesh Data");')
        page = '<!-- page tab=cleanup order=1 -->\n# Cleanup\n\nWords.\n\n| Control | |\n|---|---|\n| **Check All** | Reads. |\n'
        lesson = '<!-- lesson tab=cleanup order=1 -->\n# First\n\nWords.\n\n## Do it\n<!-- step target="Mesh Data > Check All" done=press -->\n\nPress.\n'
        for language in LANGUAGES:
            base = f'Documentation~/Guide/{language}/'
            write(base + 'README.md', '# Guide\n\n- [Cleanup](cleanup.md)\n- [First](lessons/first.md)\n')
            write(base + 'cleanup.md', page)
            write(base + 'lessons/first.md', lesson)
        assert check(root) == [], check(root)
        for language in LANGUAGES:
            write(f'Documentation~/Guide/{language}/cleanup.md', page.replace('order=1', 'order=1 job=yes'))
            write(f'Documentation~/Guide/{language}/lessons/first.md', lesson.replace('order=1', 'order=1 minutes=5'))
        assert check(root) == [], check(root)
        for language in LANGUAGES:
            write(f'Documentation~/Guide/{language}/cleanup.md', page)
        for language in LANGUAGES:
            write(f'Documentation~/Guide/{language}/lessons/first.md', lesson.replace('done=press', 'done=press stay=yes'))
        assert check(root) == [], check(root)
        for language in LANGUAGES:
            write(f'Documentation~/Guide/{language}/lessons/first.md', lesson)

        for path, text, words in [
                ('ru/cleanup.md', page.replace('Check All', 'Check Everything'), 'no string of Editor code'),
                ('ru/cleanup.md', page.replace('tab=cleanup', 'tab=clean'), 'no tab has the id'),
                ('ru/cleanup.md', page.replace('tab=cleanup', 'tab=clean'), 'the tab cleanup has no page'),
                ('ru/cleanup.md', page.replace('order=1', 'order=1 jobs=yes'), 'a page has no "jobs"'),
                ('ru/cleanup.md', page.replace('order=1', 'order=1 job=no'), 'a whole job with job=yes'),
                ('ru/lessons/first.md', lesson.replace('order=1', 'order=1 minute=5'), 'a lesson has no "minute"'),
                ('ru/cleanup.md', page + '\n[gone](gone.md)\n', 'leads to no file'),
                ('ru/lessons/first.md', lesson.replace('Mesh Data > ', ''), 'its steps'),
                ('ru/lessons/first.md', lesson.replace('done=press', 'done=pres'), 'is none of'),
                ('ru/lessons/first.md', lesson.replace('done=press', 'done=press stay=yes'), 'its steps'),
                ('ru/lessons/first.md', lesson.replace('done=press', 'done=press stay=no'), 'stays with stay=yes'),
                ('ru/lessons/first.md', lesson.replace('done=press', 'stay=yes'), 'waits for Next anyway'),
                ('ru/lessons/first.md', lesson.replace('done=press', 'done=press stays=yes'), 'a step has no "stays"'),
                ('ru/README.md', '# Guide\n\n- [Cleanup](cleanup.md)\n', 'does not list it')]:
            before = (root / 'Documentation~/Guide' / path).read_text(encoding='utf-8')
            write('Documentation~/Guide/' + path, text)
            assert any(words in found for _, _, found in check(root)), (words, check(root))
            write('Documentation~/Guide/' + path, before)
        (root / 'Documentation~/Guide/ru/cleanup.md').unlink()
        assert any('no such page' in found for _, _, found in check(root))
    print('check_guide: self-test passed')


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('--self-test', action='store_true')
    if parser.parse_args().self_test:
        self_test()
        return 0
    problems = check(Path(__file__).resolve().parent.parent)
    for path, line, words in problems:
        print(f'::error file={path},line={line}::{words}')
    print(f'check_guide: {len(problems)} finding(s)' if problems else 'check_guide: the guide matches the interface')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main())
