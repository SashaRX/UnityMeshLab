#!/usr/bin/env python3
"""Split the EditMode suite into shards that run side by side (test.yml).

plan    -- the GitHub Actions matrix: one entry per shard with the Unity -testFilter
           it runs. Shards 1..N-1 each take a list of test fixtures, balanced by the
           seconds each took in a real run (the weights file); the last shard takes
           everything else, as exclusions of every fixture the others run. So every
           test runs exactly once whatever the weights say: a new or renamed fixture,
           or one too short to be listed, falls to the last shard.
weights -- weights from full or sharded NUnit results: the longest duration of
           each fixture, then the SUM of the unlisted fixtures' longest durations.
verify  -- validate the downloaded shard artifacts against their saved matrix,
           including NUnit's unfiltered Assembly testcasecount. An optional full
           result from the SAME commit/template also compares test identities.

Unity's -testFilter is a ';'-separated list of regular expressions over the test's
full name, ORed; one that starts with '!' excludes, the exclusions ANDed. A fixture
is matched by its full name followed by anything that is no name character, so its
cases ('Name.Case'), parameterised ('Name(1)'), generic ('Name`1') and nested
('Name+Inner') forms go with it, and 'FooTests' never takes 'FooTestsMore'.

  python3 Tools~/editmode_shards.py plan --shards 4 --weights Tools~/editmode-shard-weights.txt
  python3 Tools~/editmode_shards.py weights results/*/tests.xml > Tools~/editmode-shard-weights.txt
"""
import argparse
from collections import Counter
import json
import math
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET
from datetime import datetime

REST = '*'          # the weights file's name for every fixture it does not list
MIN_LISTED = 1.0    # seconds; a fixture shorter than this is left to the last shard
SHORT = 0.5         # estimate only when timestamp-only results lose subsecond timing
RESULTS = {'Passed': 'passed', 'Failed': 'failed', 'Skipped': 'skipped', 'Inconclusive': 'inconclusive'}


def validate_weights(weights, rest):
    if not math.isfinite(rest) or rest < 0:
        raise ValueError('unlisted fixture weight must be finite and nonnegative')
    for name, seconds in weights.items():
        if not re.fullmatch(r'[A-Za-z_]\w*(\.[A-Za-z_]\w*)+', name):
            raise ValueError(f'not a fixture full name: {name!r}')
        if not math.isfinite(seconds) or seconds <= 0:
            raise ValueError(f'{name}: fixture weight must be finite and positive')
        parts = name.split('.')
        for end in range(2, len(parts)):
            ancestor = '.'.join(parts[:end])
            if ancestor in weights:
                raise ValueError(f'overlapping fixture names: {ancestor!r} and {name!r}')


def read_weights(path):
    weights, rest = {}, 0.0
    seen = set()
    with open(path, encoding='utf-8') as handle:
        for number, line in enumerate(handle, 1):
            line = line.strip()
            if not line or line.startswith('#'):
                continue
            parts = line.split()
            if len(parts) != 2:
                raise ValueError(f'{path}:{number}: expected "<seconds> <fixture full name>", got {line!r}')
            seconds, name = float(parts[0]), parts[1]
            if name in seen:
                raise ValueError(f'{path}:{number}: duplicate fixture weight: {name!r}')
            seen.add(name)
            if name == REST:
                rest = seconds
            else:
                weights[name] = seconds
    validate_weights(weights, rest)
    return weights, rest


def fixture_regexes(names):
    """One regex per namespace, matching any of its fixtures and everything under them."""
    by_namespace = {}
    for name in names:
        namespace, fixture = name.rsplit('.', 1)
        by_namespace.setdefault(namespace, []).append(fixture)
    return ['^' + re.escape(namespace) + r'\.(?:' + '|'.join(sorted(fixtures)) + r')(?!\w)'
            for namespace, fixtures in sorted(by_namespace.items())]


def plan(shards, weights, rest):
    if not 1 <= shards <= 16:
        raise ValueError(f'--shards {shards}: expected 1 to 16')
    validate_weights(weights, rest)
    if shards <= 1 or not weights:
        return [{'index': 1, 'count': 1, 'filter': '', 'fixtures': 'all', 'seconds': round(sum(weights.values()) + rest)}]
    # Do not create a guaranteed empty remainder shard when no tail is known.
    shards = min(shards, len(weights) + (1 if rest > 0 else 0))
    loads = [0.0] * shards
    loads[-1] = rest                       # the last shard also runs every unlisted fixture
    members = [[] for _ in range(shards)]
    # Longest first, each to the shard that would end soonest (ties: the lower index).
    for name, seconds in sorted(weights.items(), key=lambda item: (-item[1], item[0])):
        target = min(range(shards), key=lambda i: (loads[i], i))
        loads[target] += seconds
        members[target].append(name)
    listed = [name for index in range(shards - 1) for name in members[index]]
    matrix = []
    for index in range(shards):
        if index < shards - 1:
            if not members[index]:
                continue
            text = ';'.join(fixture_regexes(members[index]))
            fixtures = str(len(members[index]))
        else:
            text = ';'.join('!' + regex for regex in fixture_regexes(listed))
            fixtures = f'{len(members[index])} listed + the rest'
        matrix.append({'index': len(matrix) + 1, 'count': 0, 'filter': text,
                       'fixtures': fixtures, 'seconds': round(loads[index])})
    for entry in matrix:
        entry['count'] = len(matrix)
    return matrix


def parse_time(text):
    return datetime.fromisoformat(text.strip().replace('Z', '+00:00'))


def fixture_durations(root):
    """Aggregate parameterised/nested forms before comparing separate runs."""
    run = {}
    for suite in root.iter('test-suite'):
        if suite.get('type') != 'TestFixture':
            continue
        name = re.split(r'[(`+<]', suite.get('fullname', ''), maxsplit=1)[0]
        if suite.get('duration'):
            seconds = float(suite.get('duration').replace(',', '.'))
        else:
            start, end = suite.get('start-time'), suite.get('end-time')
            seconds = (parse_time(end) - parse_time(start)).total_seconds()
            if seconds == 0 and '.' not in start and '.' not in end:
                seconds = SHORT  # Legacy whole-second timestamps cannot distinguish 0 from 0.9 s.
        if not math.isfinite(seconds) or seconds < 0:
            raise ValueError(f'{name}: invalid fixture duration {seconds}')
        run[name] = run.get(name, 0.0) + seconds
    return run


def weights_from_results(paths):
    longest = {}
    for path in paths:
        root = ET.parse(path).getroot()
        if root.tag != 'test-run':
            raise ValueError(f'{path}: not an NUnit result (root {root.tag})')
        for name, seconds in fixture_durations(root).items():
            longest[name] = max(longest.get(name, 0.0), seconds)
    listed = {name: seconds for name, seconds in longest.items() if seconds >= MIN_LISTED}
    # Precise NUnit durations include genuinely fast/zero fixtures. A blanket floor
    # reserves phantom time for hundreds of them and leaves the remainder shard light.
    rest = sum(seconds for name, seconds in longest.items() if name not in listed)
    validate_weights(listed, rest)
    lines = ['# Longest fixture seconds across full or sharded NUnit results, for Tools~/editmode_shards.py.',
             '# Regenerate: python3 Tools~/editmode_shards.py weights <tests.xml>... > Tools~/editmode-shard-weights.txt',
             f'{rest:.3f} {REST}']
    lines += [f'{seconds:.3f} {name}' for name, seconds in sorted(listed.items(), key=lambda item: (-item[1], item[0]))]
    return '\n'.join(lines) + '\n'


def matches(test_filter, fullname):
    """Evaluate generated filters; repository case names are checked against .NET too."""
    patterns = test_filter.split(';') if test_filter else []
    includes = [pattern for pattern in patterns if not pattern.startswith('!')]
    excludes = [pattern[1:] for pattern in patterns if pattern.startswith('!')]
    return ((not includes or any(re.search(pattern, fullname) for pattern in includes))
            and not any(re.search(pattern, fullname) for pattern in excludes))


def validate_matrix(matrix):
    if not isinstance(matrix, list) or not 1 <= len(matrix) <= 16:
        raise ValueError('matrix must contain 1 to 16 shards')
    for index, entry in enumerate(matrix, 1):
        if not isinstance(entry, dict) or type(entry.get('index')) is not int or entry['index'] != index:
            raise ValueError('matrix indices must be consecutive, ordered, and start at 1')
        if type(entry.get('count')) is not int or entry['count'] != len(matrix):
            raise ValueError(f'shard {index}: matrix count is inconsistent')
        if not isinstance(entry.get('filter'), str) or (not entry['filter'] and len(matrix) != 1):
            raise ValueError(f'shard {index}: missing/empty filter')
        for pattern in entry['filter'].split(';') if entry['filter'] else []:
            if not pattern or pattern == '!':
                raise ValueError(f'shard {index}: empty filter expression')
            re.compile(pattern[1:] if pattern.startswith('!') else pattern)


def integer_attribute(element, attribute, path):
    value = element.get(attribute, '')
    if not re.fullmatch(r'\d+', value):
        raise ValueError(f'{path}: missing or invalid {element.tag} {attribute}: {value!r}')
    return int(value)


def read_result(path):
    """Read identities with multiplicity; NUnit display names need not be unique."""
    root = ET.parse(path).getroot()
    if root.tag != 'test-run':
        raise ValueError(f'{path}: not an NUnit test-run')
    if root.get('result', '').split(':', 1)[0] not in {'Passed', 'Skipped', 'Inconclusive'}:
        raise ValueError(f'{path}: failed or unknown run result {root.get("result")!r}')
    identities, counts, discovered, case_ids = Counter(), Counter({key: 0 for key in RESULTS.values()}), {}, set()

    def visit(element, assembly=None):
        if element.tag == 'test-suite':
            if element.get('result') == 'Failed':
                raise ValueError(f'{path}: failed suite {element.get("fullname")!r}')
            if element.get('type') == 'Assembly':
                assembly = element.get('name')
                if not assembly or assembly in discovered:
                    raise ValueError(f'{path}: missing or duplicate Assembly name {assembly!r}')
                discovered[assembly] = integer_attribute(element, 'testcasecount', path)
        if element.tag == 'test-case':
            fullname, case_id = element.get('fullname'), element.get('id')
            if not assembly or not fullname or not case_id:
                raise ValueError(f'{path}: test-case must have an Assembly, fullname and id')
            if (assembly, case_id) in case_ids:
                raise ValueError(f'{path}: duplicate test-case id {case_id!r}')
            case_ids.add((assembly, case_id))
            result = element.get('result')
            if result not in RESULTS:
                raise ValueError(f'{path}: unknown case result {result!r}')
            identities[(assembly, fullname)] += 1
            counts[RESULTS[result]] += 1
        for child in element:
            visit(child, assembly)

    visit(root)
    if not discovered:
        raise ValueError(f'{path}: no Assembly discovery counts')
    for attribute in RESULTS.values():
        if integer_attribute(root, attribute, path) != counts[attribute]:
            raise ValueError(f'{path}: {attribute} count differs from test-case results')
    total = sum(counts.values())
    if integer_attribute(root, 'total', path) != total or integer_attribute(root, 'testcasecount', path) != total:
        raise ValueError(f'{path}: root total/testcasecount differs from test-case count')
    if counts['failed'] or not counts['passed']:
        raise ValueError(f'{path}: failed tests or no passing tests')
    return identities, counts, discovered


def verify(matrix, results_root, references=()):
    """Require all artifacts and all discovered instances exactly in their shard."""
    validate_matrix(matrix)
    results_root = Path(results_root)
    expected = {f'unity-editmode-results-{entry["index"]}' for entry in matrix}
    found = {path.name for path in results_root.glob('unity-editmode-results-*')}
    if found != expected:
        raise ValueError(f'artifact set mismatch: missing {sorted(expected - found)}, unexpected {sorted(found - expected)}')
    all_cases, totals, discovered, owners, shards = Counter(), Counter(), {}, {}, []
    for entry in matrix:
        path = results_root / f'unity-editmode-results-{entry["index"]}' / 'tests.xml'
        cases, counts, assembly_counts = read_result(path)
        for assembly, count in assembly_counts.items():
            if assembly in discovered and discovered[assembly] != count:
                raise ValueError(f'{path}: Assembly {assembly!r} discovery count changed across shards')
            discovered[assembly] = count
        for identity in cases:
            if identity in owners:
                raise ValueError(f'{path}: cross-shard duplicate {identity[1]!r} also in shard {owners[identity]}')
            selection = [shard['index'] for shard in matrix if matches(shard['filter'], identity[1])]
            if selection != [entry['index']]:
                raise ValueError(f'{path}: {identity[1]!r} matches shards {selection}, expected only {entry["index"]}')
            owners[identity] = entry['index']
        all_cases.update(cases)
        totals.update(counts)
        shards.append({'index': entry['index'], 'total': sum(cases.values()), **dict(counts)})
    observed = Counter()
    for (assembly, _), count in all_cases.items():
        observed[assembly] += count
    if dict(observed) != discovered:
        raise ValueError(f'aggregate cases do not cover Assembly discovery: observed {dict(observed)}, discovered {discovered}')
    if references:
        reference = Counter()
        for path in references:
            reference.update(read_result(path)[0])
        missing, unexpected = reference - all_cases, all_cases - reference
        if missing or unexpected:
            raise ValueError(f'reference identity mismatch: {sum(missing.values())} missing, {sum(unexpected.values())} unexpected instances')
    return {'status': 'passed', 'total': sum(all_cases.values()), **dict(totals),
            'unique_fullnames_by_assembly': len(all_cases),
            'same_shard_duplicate_name_instances': sum(count - 1 for count in all_cases.values()),
            'cross_shard_duplicates': 0, 'discovered_by_assembly': discovered,
            'reference_checked': bool(references), 'shards': shards}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='command', required=True)
    plan_parser = commands.add_parser('plan')
    plan_parser.add_argument('--shards', type=int, required=True)
    plan_parser.add_argument('--weights', required=True)
    plan_parser.add_argument('--summary', action='store_true', help='print the shards for a person instead of JSON')
    weights_parser = commands.add_parser('weights')
    weights_parser.add_argument('results', nargs='+')
    verify_parser = commands.add_parser('verify')
    verify_parser.add_argument('--matrix', required=True)
    verify_parser.add_argument('--results-root', required=True)
    verify_parser.add_argument('--reference', nargs='+', default=[])
    verify_parser.add_argument('--json', help='also save the verification report')
    args = parser.parse_args()
    if args.command == 'weights':
        sys.stdout.write(weights_from_results(args.results))
        return
    if args.command == 'verify':
        try:
            matrix = json.loads(Path(args.matrix).read_text(encoding='utf-8-sig'))
            report = verify(matrix, args.results_root, args.reference)
        except (OSError, ValueError, TypeError, ET.ParseError, re.error) as error:
            if args.json:
                failure = {'status': 'failed', 'error': str(error)}
                Path(args.json).write_text(json.dumps(failure, indent=2) + '\n', encoding='utf-8')
            raise
        text = json.dumps(report, indent=2) + '\n'
        if args.json:
            Path(args.json).write_text(text, encoding='utf-8')
        sys.stdout.write(text)
        return
    # This branch only measures (Tools~/RayCompare): one fixture on one runner, never the suite. Not for main.
    matrix = [{'index': 1, 'count': 1, 'filter': r'RayBackendBench', 'seconds': 180, 'fixtures': 1}]
    if args.summary:
        for entry in matrix:
            print(f"shard {entry['index']}/{entry['count']}: ~{entry['seconds']} s, fixtures {entry['fixtures']}, filter {len(entry['filter'])} chars")
    else:
        print(json.dumps(matrix, separators=(',', ':')))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, TypeError, ET.ParseError, re.error) as error:
        sys.exit(f'EditMode shards: {error}')
