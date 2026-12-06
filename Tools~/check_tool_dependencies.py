#!/usr/bin/env python3
"""Reject direct dependencies on concrete tabs in Editor code.

Libraries and tools communicate through contracts and shared services. This is a
source-level guard; runtime module validation additionally resolves declarations.
"""
import argparse
from pathlib import Path
import re
import tempfile


LITERALS_AND_COMMENTS = re.compile(
    r'/\*[\s\S]*?\*/|//[^\r\n]*|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\''
)
# A class with a base list: its modifiers, its name, the list (with any `where` clauses after it).
CLASS = re.compile(r'((?:(?:public|internal|private|protected|sealed|abstract|static|partial|new)\s+)*)class\s+(\w+)(?:\s*<[^<>{;]*>)?\s*:\s*([^{;]*)')
TOOL_CONTRACT = 'IUvTool'
ATTRIBUTES = re.compile(r'(?:\[[^\]]*\]\s*)+$')
SCOPES = re.compile(
    r'\bnamespace\s+([\w.]+)\s*([;{])'
    r'|\b(?:record(?:\s+(?:class|struct))?(?=\s+\w+\s*[({<:;])|class|struct|interface|enum)\s+(\w+)'
    r'|\bdelegate\s+[\w.<>\[\],?\s]+?\s+(\w+)\s*[<(]'
    r'|[{}]'
)
USING = re.compile(r'^\s*(?:global\s+)?using\s+([\w.]+)\s*;', re.M)
TOOLS_DIR = 'Tools'


def declarations(code):
    """Return ([(type name, namespace, top-level)], namespaces the file opens).

    Top-level means only namespace scopes enclose the type; a nested type is
    reached through its owner. Braces are tracked as a scope stack so nested
    namespace blocks and file-scoped namespaces both resolve correctly.
    """
    file_namespace, stack, types, namespaces = '', [], [], set()
    for token in SCOPES.finditer(code):
        namespace = '.'.join(part for part in [file_namespace, *(s for s in stack if s)] if part)
        if token.group(1):
            opened = f'{namespace}.{token.group(1)}' if namespace else token.group(1)
            namespaces.add(opened)
            if token.group(2) == ';':
                file_namespace = token.group(1)
            else:
                stack.append(token.group(1))
        elif token.group(3) or token.group(4):
            types.append((token.group(3) or token.group(4), namespace, all(stack)))
        elif token.group() == '{':
            stack.append(None)
        elif stack:
            stack.pop()
    return types, namespaces


def sees(namespace, file_namespaces, usings):
    """C# name lookup reaches a namespace's types from inside it, its children, or a using directive."""
    return (not namespace or namespace in usings
            or any(f == namespace or f.startswith(namespace + '.') for f in file_namespaces))


def outer_types(bases):
    """A base list without its generic arguments: Box<Base> names Box, not Base."""
    depth = 0
    outer = []
    for char in bases:
        if char == '<':
            depth += 1
        elif char == '>':
            depth = max(0, depth - 1)
        elif depth == 0:
            outer.append(char)
    return ''.join(outer)


def tools(sources):
    """The tabs: (path, declaration) of every concrete class that is an IUvTool.

    A tab names IUvTool in its base list or derives from an abstract class that does
    (a shared base of tabs, itself derived from one or not). Such a base is a contract
    like the interface: it needs no declaration and tabs may name it.
    """
    classes = [(path, match) for path, code in sources.items() for match in CLASS.finditer(code)]

    def names_one_of(match, contracts):
        bases = outer_types(re.split(r'\bwhere\b', match.group(3))[0])
        return any(re.search(r'\b' + re.escape(contract) + r'\b', bases) for contract in contracts)

    contracts = {TOOL_CONTRACT}
    grew = True
    while grew:
        grew = False
        for _, match in classes:
            if 'abstract' in match.group(1).split() and match.group(2) not in contracts and names_one_of(match, contracts):
                contracts.add(match.group(2))
                grew = True
    return [(path, match) for path, match in classes
            if 'abstract' not in match.group(1).split() and names_one_of(match, contracts)]


def scan(root):
    sources = {
        path: LITERALS_AND_COMMENTS.sub(lambda match: '\n' * match.group().count('\n'), path.read_text(encoding='utf-8-sig'))
        for path in sorted(root.rglob('*.cs'))
    }
    owners = {}
    findings = []
    for path, declaration in tools(sources):
        code = sources[path]
        name = declaration.group(2)
        owners[name] = path
        attributes = ATTRIBUTES.search(code[:declaration.start()])
        if attributes is None or not re.search(r'\bMeshLabTool(?:Attribute)?\b', attributes.group()):
            findings.append((path, code.count('\n', 0, declaration.start()) + 1,
                             f'{name} needs a MeshLabTool library dependency declaration'))
    for name, owner in owners.items():
        reference = re.compile(r'\b' + re.escape(name) + r'\b')
        for path, code in sources.items():
            if path == owner or is_tool_part(name, owner, path, sources):
                continue
            # A partial declaration of the tool beside other types names the tool without depending on it.
            declared = [m.span(1) for m in re.finditer(r'\bpartial\s+class\s+(' + re.escape(name) + r')\b', code)]
            for match in reference.finditer(code):
                if match.span() in declared:
                    continue
                findings.append((path, code.count('\n', 0, match.start()) + 1,
                                 f'direct dependency on {name}; use a shared library or contract'))
    findings.extend(tool_folder_findings(root, sources, owners))
    return owners, findings


def is_tool_part(name, owner, path, sources):
    """Another part of a partial tool is the tool itself, not a dependency on it: the file declares
    `partial class <name>` in the tool's namespace and no other top-level type."""
    code = sources[path]
    if not re.search(r'\bpartial\s+class\s+' + re.escape(name) + r'\b', code):
        return False
    owner_namespaces = {ns for n, ns, top in declarations(sources[owner])[0] if n == name and top}
    top_level = [(n, ns) for n, ns, top in declarations(code)[0] if top]
    return bool(top_level) and all(n == name and ns in owner_namespaces for n, ns in top_level)


def tool_folder_findings(root, sources, owners):
    """Code outside Tools/ that resolves to a top-level type declared under Tools/."""
    parsed = {path: declarations(code) for path, code in sources.items()}
    in_tools = {path for path in sources if path.relative_to(root).parts[0] == TOOLS_DIR}
    elsewhere = {}
    for path, (types, _) in parsed.items():
        if path not in in_tools:
            for name, namespace, top_level in types:
                if top_level:
                    elsewhere.setdefault(name, set()).add(namespace)
    for owner in sorted(in_tools):
        for name, namespace, top_level in parsed[owner][0]:
            if not top_level or name in owners:
                continue
            reference = re.compile(r'\b' + re.escape(name) + r'\b')
            qualified = re.compile(r'\b' + re.escape(f'{namespace}.{name}') + r'\b') if namespace else None
            for path, code in sources.items():
                if path in in_tools:
                    continue
                types, namespaces = parsed[path]
                usings = set(USING.findall(code))
                # A same-named type the file declares or can see elsewhere wins (or is a compile error).
                shadowed = any(n == name for n, _, _ in types) or any(
                    ns != namespace and sees(ns, namespaces, usings) for ns in elsewhere.get(name, ()))
                if shadowed or not sees(namespace, namespaces, usings):
                    matches = qualified.finditer(code) if qualified else ()
                else:
                    matches = reference.finditer(code)
                for match in matches:
                    yield (path, code.count('\n', 0, match.start()) + 1,
                           f'library code depends on {name} from {TOOLS_DIR}/; move it to the library that owns it')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--editor-root', type=Path, default=Path(__file__).resolve().parents[1] / 'Editor')
    parser.add_argument('--self-test', action='store_true')
    args = parser.parse_args()
    if args.self_test:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            tool = root / 'Tab.cs'
            library = root / 'Library.cs'
            tool.write_text('[MeshLabTool("tab")] public class Tab : IUvTool {}', encoding='utf-8')
            library.write_text('class Library { string name = "Tab"; } // Tab\n/* Tab */', encoding='utf-8')
            assert not scan(root)[1], 'Comments and strings must not create dependencies'
            library.write_text('class Library { Tab tool; }', encoding='utf-8')
            assert any('direct dependency' in item[2] for item in scan(root)[1]), 'Concrete tool references must fail'
            tool.write_text('public class Tab : IUvTool {}', encoding='utf-8')
            assert any('declaration' in item[2] for item in scan(root)[1]), 'Undeclared tools must fail'
            for modifiers in ('public partial', 'internal sealed partial', 'private', ''):
                tool.write_text(f'[MeshLabTool("tab")][Obsolete] {modifiers} class Tab :\n BaseClass,\n IUvTool {{}}', encoding='utf-8')
                library.write_text('class Library {}', encoding='utf-8')
                assert 'Tab' in scan(root)[0] and not scan(root)[1], modifiers
                library.write_text('class Library { Tab tool; }', encoding='utf-8')
                assert scan(root)[1], f'Multi-line {modifiers} tool dependencies must fail'
            tool.write_text('[MeshLabTool("tab")] public partial class Tab : IUvTool {}', encoding='utf-8')
            library.write_text('public partial class Tab { Tab self; }', encoding='utf-8')
            assert not scan(root)[1], 'Another part of a partial tool is no dependency'
            library.write_text('public partial class Tab { }\nclass Library { Tab tool; }', encoding='utf-8')
            assert scan(root)[1], 'A file with another top-level type is checked even beside a partial part'
            library.write_text('public partial class Tab { }\nclass Library { }', encoding='utf-8')
            assert not scan(root)[1], 'A partial declaration beside another type is no dependency by itself'
            library.write_text('public partial class Tab { }\nclass Library {\n Tab tool; }', encoding='utf-8')
            assert [item[1] for item in scan(root)[1]] == [3], 'The finding points at the reference in Library'
            tool.write_text('namespace A { [MeshLabTool("tab")] public partial class Tab : IUvTool {} }', encoding='utf-8')
            library.write_text('namespace B { public partial class Tab { } class Library { A.Tab tool; } }', encoding='utf-8')
            assert scan(root)[1], 'A partial class of the same name in another namespace is not the tool'
            library.write_text('namespace A { public partial class Tab { Tab self; } }', encoding='utf-8')
            assert not scan(root)[1], 'A part in the tool namespace is the tool'
            base = 'public abstract class Base : IUvTool {}\n'
            tool.write_text(base + '[MeshLabTool("tab")] public class Tab : Base {}', encoding='utf-8')
            library.write_text('class Library { Base contract; }', encoding='utf-8')
            assert set(scan(root)[0]) == {'Tab'} and not scan(root)[1], \
                'A tab on an abstract base is a tool; the base is a contract tabs and libraries may name'
            library.write_text('class Library { Tab tool; }', encoding='utf-8')
            assert any('direct dependency on Tab' in item[2] for item in scan(root)[1]), 'A tab on a base is still no dependency'
            library.write_text('class Library {}', encoding='utf-8')
            tool.write_text(base + 'public class Tab : Base {}', encoding='utf-8')
            assert [item[1] for item in scan(root)[1]] == [2], 'A tab on a base still needs its declaration'
            tool.write_text(base + 'abstract class Panel<T> : Base where T : class {}\n[MeshLabTool("tab")] sealed class Tab : Panel<int> {}',
                            encoding='utf-8')
            assert set(scan(root)[0]) == {'Tab'} and not scan(root)[1], 'A base of a base is a contract too'
            tool.write_text(base + '[MeshLabTool("tab")] public class Tab : Base {}', encoding='utf-8')
            library.write_text('class Box<T> {}\nclass Library : Box<Base> {}', encoding='utf-8')
            assert set(scan(root)[0]) == {'Tab'} and not scan(root)[1], \
                'A contract as a generic argument of a base is no inheritance: the class is no tab'
            library.write_text('class Library {}', encoding='utf-8')
            tool.write_text('class Holder<T> where T : IUvTool {}\ninterface IUvToolBusy {}\nclass Gate : IUvToolBusy {}', encoding='utf-8')
            assert not scan(root)[0] and not scan(root)[1], 'A constraint or a longer name is not the contract'
            tool.write_text('[MeshLabTool("tab")] public partial class Tab : IUvTool {}', encoding='utf-8')
            library.write_text('class Library {}', encoding='utf-8')
            tools_folder = root / TOOLS_DIR
            tools_folder.mkdir()

            def tool_folder(code):
                library.write_text(code, encoding='utf-8')
                return [item for item in scan(root)[1] if 'from Tools/' in item[2]]

            tool.write_text('[MeshLabTool("tab")] public class Tab : IUvTool { enum Kind { A } }', encoding='utf-8')
            (tools_folder / 'Panel.cs').write_text('namespace N {\n class Panel { struct Result {} }\n}', encoding='utf-8')
            assert not tool_folder('namespace N { class Library { enum Kind { B } Result result; } }'), \
                'Nested types are not tool-folder dependencies'
            assert tool_folder('namespace N { class Library { Panel panel; } }'), 'Library use of a tool-folder type must fail'
            assert not tool_folder('class Library { Panel panel; }'), 'A namespace the file cannot see is not a dependency'
            (tools_folder / 'Other.cs').write_text('namespace N { class Other { Panel panel; } }', encoding='utf-8')
            assert not tool_folder('class Library {}'), 'Tool-folder types may be shared between tool-folder files'
            (tools_folder / 'Intent.cs').write_text('namespace N;\npublic enum Intent { None }\nclass Holder { class Inner {} }', encoding='utf-8')
            assert tool_folder('namespace N { class Library { Intent intent; } }'), 'File-scoped namespace types count as top-level'
            assert not tool_folder('namespace N { class Library { Inner inner; } }'), \
                'A type nested under a file-scoped namespace is not top-level'
            (tools_folder / 'Deep.cs').write_text('namespace A { namespace B { enum Deep { X } } }', encoding='utf-8')
            assert tool_folder('namespace A.B.C { class Library { Deep deep; } }'), 'Types in nested namespace blocks count as top-level'
            assert tool_folder('using A.B;\nclass Library { Deep deep; }'), 'A using directive makes a tool-folder type visible'
            assert tool_folder('class Library { A.B.Deep deep; }'), 'Qualified references must fail'
            assert not tool_folder('namespace A { class Library { Deep deep; } }'), 'A parent namespace does not see child types'
            (tools_folder / 'Settings.cs').write_text('namespace ToolUi { class Settings {} }', encoding='utf-8')
            (root / 'Shared.cs').write_text('namespace Shared { class Settings {} }', encoding='utf-8')
            assert not tool_folder('namespace Shared { class Library { Settings settings; } }'), \
                'A same-named type in another namespace is not a dependency'
            assert not tool_folder('using ToolUi;\nnamespace Shared { class Library { Settings settings; } }'), \
                'An ambiguous simple name is left to the compiler'
            assert tool_folder('namespace Shared { class Library { ToolUi.Settings settings; } }'), \
                'A qualified reference to the tool-folder type still fails'
            (tools_folder / 'Pair.cs').write_text('namespace N { public readonly record struct Pair(int A); }', encoding='utf-8')
            found = tool_folder('namespace N { class Library { Pair pair; } }')
            assert any('Pair from Tools/' in item[2] for item in found), 'Record declarations capture the type name'
            (tools_folder / 'Callback.cs').write_text('namespace N { public delegate Task<bool> ExportCallback(int a); }', encoding='utf-8')
            found = tool_folder('namespace N { class Library { ExportCallback callback; } }')
            assert any('ExportCallback from Tools/' in item[2] for item in found), 'Delegate declarations are types'
            assert not tool_folder('namespace N { class Library { void M() { System.Action a = delegate (int x) { }; } } }'), \
                'Anonymous delegates declare no type'
        print('tool dependency guard self-test passed')
        return 0
    owners, findings = scan(args.editor_root)
    for path, line, reason in findings:
        print(f'{path}:{line}: {reason}')
    print(f'checked {len(owners)} tool declarations; {len(findings)} dependency violation(s)')
    return 1 if findings else 0


if __name__ == '__main__':
    raise SystemExit(main())
