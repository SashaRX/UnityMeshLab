#!/usr/bin/env python3
"""Split the EditMode suite into shards that run side by side (test.yml).

plan    -- the GitHub Actions matrix: one entry per shard with the Unity -testFilter
           it runs. Shards 1..N-1 each take a list of test fixtures, balanced by the
           seconds each took in a real run (the weights file); the last shard takes
           everything else, as exclusions of every fixture the others run. So every
           test runs exactly once whatever the weights say: a new or renamed fixture,
           or one too short to be listed, falls to the last shard.
weights -- the weights file from one or more tests.xml of full runs (the
           unity-editmode-results artifacts): the wall seconds of each fixture, the
           longest over the runs, and the seconds of every fixture not listed.

Unity's -testFilter is a ';'-separated list of regular expressions over the test's
full name, ORed; one that starts with '!' excludes, the exclusions ANDed. A fixture
is matched by its full name followed by anything that is no name character, so its
cases ('Name.Case'), parameterised ('Name(1)'), generic ('Name`1') and nested
('Name+Inner') forms go with it, and 'FooTests' never takes 'FooTestsMore'.

  python3 Tools~/editmode_shards.py plan --shards 4 --weights Tools~/editmode-shard-weights.txt
  python3 Tools~/editmode_shards.py weights results/*/tests.xml > Tools~/editmode-shard-weights.txt
"""
import argparse
import json
import re
import sys
import xml.etree.ElementTree as ET
from datetime import datetime

REST = '*'          # the weights file's name for every fixture it does not list
MIN_LISTED = 1.0    # seconds; a fixture shorter than this is left to the last shard
SHORT = 0.5         # seconds counted for such a fixture: result times are whole seconds


def read_weights(path):
    weights, rest = {}, 0.0
    with open(path, encoding='utf-8') as handle:
        for number, line in enumerate(handle, 1):
            line = line.strip()
            if not line or line.startswith('#'):
                continue
            parts = line.split()
            if len(parts) != 2:
                sys.exit(f'{path}:{number}: expected "<seconds> <fixture full name>", got {line!r}')
            seconds, name = float(parts[0]), parts[1]
            if name == REST:
                rest = seconds
            elif not re.fullmatch(r'[A-Za-z_]\w*(\.[A-Za-z_]\w*)+', name):
                sys.exit(f'{path}:{number}: not a fixture full name: {name!r}')
            else:
                weights[name] = seconds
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
    if shards <= 1 or not weights:
        return [{'index': 1, 'count': 1, 'filter': '', 'fixtures': 'all', 'seconds': round(sum(weights.values()) + rest)}]
    shards = min(shards, len(weights) + 1)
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
    return datetime.strptime(text.strip().rstrip('Z').strip(), '%Y-%m-%d %H:%M:%S')


def weights_from_results(paths):
    longest, rest = {}, 0.0
    for path in paths:
        root = ET.parse(path).getroot()
        if root.tag != 'test-run':
            sys.exit(f'{path}: not an NUnit result (root {root.tag})')
        run = {}
        for suite in root.iter('test-suite'):
            if suite.get('type') != 'TestFixture':
                continue
            # 'Name(1)', 'Name`1', 'Name+Inner' count towards 'Name'.
            name = re.split(r'[(`+<]', suite.get('fullname', ''), maxsplit=1)[0]
            try:
                seconds = (parse_time(suite.get('end-time')) - parse_time(suite.get('start-time'))).total_seconds()
            except (TypeError, ValueError):
                seconds = float((suite.get('duration') or '0').replace(',', '.'))
            run[name] = run.get(name, 0.0) + max(seconds, 0.0)
        run_rest = sum(max(seconds, SHORT) for seconds in run.values() if seconds < MIN_LISTED)
        rest = max(rest, run_rest)
        for name, seconds in run.items():
            if seconds >= MIN_LISTED:
                longest[name] = max(longest.get(name, 0.0), seconds)
    lines = ['# Wall seconds of each EditMode test fixture in a full run, for Tools~/editmode_shards.py.',
             '# Regenerate: python3 Tools~/editmode_shards.py weights <tests.xml>... > Tools~/editmode-shard-weights.txt',
             f'{rest:.0f} {REST}']
    lines += [f'{seconds:.0f} {name}' for name, seconds in sorted(longest.items(), key=lambda item: (-item[1], item[0]))]
    return '\n'.join(lines) + '\n'


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='command', required=True)
    plan_parser = commands.add_parser('plan')
    plan_parser.add_argument('--shards', type=int, required=True)
    plan_parser.add_argument('--weights', required=True)
    plan_parser.add_argument('--summary', action='store_true', help='print the shards for a person instead of JSON')
    weights_parser = commands.add_parser('weights')
    weights_parser.add_argument('results', nargs='+')
    args = parser.parse_args()
    if args.command == 'weights':
        sys.stdout.write(weights_from_results(args.results))
        return
    if not 1 <= args.shards <= 16:
        sys.exit(f'--shards {args.shards}: expected 1 to 16')
    matrix = plan(args.shards, *read_weights(args.weights))
    if args.summary:
        for entry in matrix:
            print(f"shard {entry['index']}/{entry['count']}: ~{entry['seconds']} s, fixtures {entry['fixtures']}, filter {len(entry['filter'])} chars")
    else:
        print(json.dumps(matrix, separators=(',', ':')))


if __name__ == '__main__':
    main()
