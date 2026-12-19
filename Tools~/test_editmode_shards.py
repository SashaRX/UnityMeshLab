"""License-free regression tests for planning and auditing the real NUnit shards."""
from collections import Counter
from copy import deepcopy
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

import editmode_shards as shards


class ShardsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def weights(self, text):
        path = self.root / 'weights.txt'
        path.write_text(text, encoding='utf-8')
        return shards.read_weights(path)

    def result(self, path, names, discovered=None, outcomes=None, assembly='Tests.dll'):
        outcomes = outcomes or ['Passed'] * len(names)
        counts = Counter(outcomes)
        attrs = {value: str(counts[key]) for key, value in shards.RESULTS.items()}
        root = ET.Element('test-run', result='Passed', total=str(len(names)),
                          testcasecount=str(len(names)), **attrs)
        suite = ET.SubElement(root, 'test-suite', type='Assembly', name=assembly,
                              testcasecount=str(discovered if discovered is not None else len(names)), result='Passed')
        for index, (name, result) in enumerate(zip(names, outcomes)):
            ET.SubElement(suite, 'test-case', id=str(index), fullname=name, result=result)
        path.parent.mkdir(parents=True, exist_ok=True)
        ET.ElementTree(root).write(path, encoding='utf-8', xml_declaration=True)
        return path

    def rewrite(self, path, change):
        tree = ET.parse(path)
        change(tree.getroot())
        tree.write(path, encoding='utf-8', xml_declaration=True)

    def two_shards(self):
        matrix = shards.plan(2, {'T.First': 10, 'T.Second': 10}, 0)
        paths = [self.result(self.root / f'unity-editmode-results-{index}' / 'tests.xml',
                             [name], 2)
                 for index, name in enumerate(['T.First.Case', 'T.Second.Case'], 1)]
        return matrix, paths

    def test_partition_all_forms_and_unknowns_for_1_4_6_16_shards(self):
        weights = {f'T.Fixture{i}': float(25 - i) for i in range(20)}
        weights.update({'T.FooTests': 14, 'T.FooTestsMore': 13, 'Different.Namespace.Other': 12})
        names = [name + suffix for name in weights
                 for suffix in ['.Case', '(1).Case', '`1.Case', '+Inner.Case', '<Int32>.Case']]
        names += ['T.NewFixture.Case', 'Renamed.Namespace.Case', 'T.FooTests_Deep.Case',
                  'T.FooTests9.Case', 'T.FooTestsMoreNew.Case']
        for count in (1, 4, 6, 16):
            matrix = shards.plan(count, weights, 17)
            shards.validate_matrix(matrix)
            for name in names:
                with self.subTest(shards=count, name=name):
                    selected = [entry['index'] for entry in matrix if shards.matches(entry['filter'], name)]
                    self.assertEqual(len(selected), 1)
            self.assertTrue(shards.matches(matrix[-1]['filter'], 'T.BrandNew.Case'))

    def test_fixture_prefix_does_not_capture_similarly_named_class(self):
        pattern = ';'.join(shards.fixture_regexes(['T.FooTests']))
        self.assertTrue(shards.matches(pattern, 'T.FooTests.Case'))
        for name in ('T.FooTestsMore.Case', 'T.FooTests2.Case', 'T.FooTests_Name.Case'):
            self.assertFalse(shards.matches(pattern, name))

    def test_plan_is_deterministic_and_does_not_create_empty_known_tail(self):
        weights = {f'T.Fixture{i}': 10 for i in range(16)}
        self.assertEqual(shards.plan(4, weights, 5), shards.plan(4, dict(reversed(list(weights.items()))), 5))
        self.assertEqual(shards.plan(16, {'T.Only': 10}, 0)[0]['filter'], '')
        self.assertEqual(len(shards.plan(16, {}, 0)), 1)

    def test_lpt_balances_measured_fixture_loads(self):
        matrix = shards.plan(4, {f'T.Fixture{i}': seconds for i, seconds in enumerate([40, 30, 20, 10, 10, 10, 10, 10])}, 20)
        self.assertEqual([entry['seconds'] for entry in matrix], [40, 40, 40, 40])

    def test_invalid_weights_fail_instead_of_silently_changing_partition(self):
        invalid = ['nan T.A', 'inf T.A', '-1 T.A', '0 T.A', 'nan *', '-1 *',
                   '1 T.A\n2 T.A', '1 *\n2 *', '1 no_namespace', '1 T.Bad+Nested',
                   '1 T.Parent\n2 T.Parent.Child', 'bad T.A', '1 T.A extra']
        for text in invalid:
            with self.subTest(text=text), self.assertRaises(ValueError):
                self.weights(text)
        self.assertEqual(self.weights('# comment\n0 *\n1 T.A\n'), ({'T.A': 1}, 0))

    def test_invalid_shard_count_rejected(self):
        for count in (0, -1, 17):
            with self.subTest(count=count), self.assertRaises(ValueError):
                shards.plan(count, {'T.A': 1}, 0)

    def duration_result(self, name, fixtures):
        root = ET.Element('test-run')
        for fullname, duration in fixtures:
            ET.SubElement(root, 'test-suite', type='TestFixture', fullname=fullname, duration=str(duration))
        path = self.root / name
        ET.ElementTree(root).write(path)
        return path

    def test_weights_sum_tail_over_shards_take_max_per_fixture_and_do_not_double_count(self):
        first = self.duration_result('a.xml', [('T.Heavy', 20.123), ('T.ShortA', 0.2), ('T.Promoted', 0.7)])
        second = self.duration_result('b.xml', [('T.Heavy', 10), ('T.ShortB', 0.8), ('T.Promoted', 2.25)])
        weights, rest = self.weights(shards.weights_from_results([first, second, first]))
        self.assertEqual(weights, {'T.Heavy': 20.123, 'T.Promoted': 2.25})
        self.assertAlmostEqual(rest, 1.0)  # Exact tails, no repeated run, no promoted fixture.

    def test_precise_fast_fixture_tail_has_no_artificial_floor(self):
        path = self.duration_result('fast.xml', [(f'T.Fast{i}', 0.001) for i in range(100)] + [('T.Zero', 0)])
        weights, rest = self.weights(shards.weights_from_results([path]))
        self.assertEqual(weights, {})
        self.assertAlmostEqual(rest, 0.1)

    def test_parameterized_and_nested_durations_sum_before_run_maximum(self):
        first = self.duration_result('a.xml', [('T.Foo(1)', 2.1), ('T.Foo(2)', 3.2), ('T.Foo+Nested', 1.2)])
        second = self.duration_result('b.xml', [('T.Foo`1', 4)])
        weights, rest = self.weights(shards.weights_from_results([first, second]))
        self.assertAlmostEqual(weights['T.Foo'], 6.5)
        self.assertEqual(rest, 0)

    def test_fixture_duration_has_fractional_precision_and_wall_time_fallback(self):
        root = ET.fromstring('<test-run><test-suite type="TestFixture" fullname="T.A" duration="1,125" start-time="2026-12-19 00:00:00Z" end-time="2026-12-19 00:00:01Z"/><test-suite type="TestFixture" fullname="T.B" start-time="2026-12-19T00:00:00Z" end-time="2026-12-19T00:00:01.75Z"/></test-run>')
        self.assertEqual(shards.fixture_durations(root), {'T.A': 1.125, 'T.B': 1.75})
        zero = ET.fromstring('<test-run><test-suite type="TestFixture" fullname="T.PreciseZero" duration="0"/><test-suite type="TestFixture" fullname="T.TimestampOnly" start-time="2026-12-19 00:00:00Z" end-time="2026-12-19 00:00:00Z"/></test-run>')
        self.assertEqual(shards.fixture_durations(zero), {'T.PreciseZero': 0, 'T.TimestampOnly': 0.5})
        for duration in ('nan', 'inf', '-1'):
            with self.subTest(duration=duration), self.assertRaises(ValueError):
                shards.fixture_durations(ET.fromstring(f'<test-run><test-suite type="TestFixture" fullname="T.A" duration="{duration}"/></test-run>'))

    def test_complete_results_pass_and_count_skipped_and_inconclusive(self):
        matrix = shards.plan(1, {}, 0)
        self.result(self.root / 'unity-editmode-results-1' / 'tests.xml',
                    ['T.A.Pass', 'T.A.Skip', 'T.A.Inconclusive'], outcomes=['Passed', 'Skipped', 'Inconclusive'])
        report = shards.verify(matrix, self.root)
        self.assertEqual((report['total'], report['passed'], report['skipped'], report['inconclusive'], report['failed']),
                         (3, 1, 1, 1, 0))
        self.assertFalse(report['reference_checked'])

    def test_missing_artifact_and_unexpected_artifact_fail(self):
        matrix, paths = self.two_shards()
        paths[1].unlink()
        with self.assertRaises(FileNotFoundError):
            shards.verify(matrix, self.root)
        paths[1].parent.rmdir()
        with self.assertRaisesRegex(ValueError, 'artifact set mismatch'):
            shards.verify(matrix, self.root)
        self.result(paths[1], ['T.Second.Case'], 2)
        (self.root / 'unity-editmode-results-3').mkdir()
        with self.assertRaisesRegex(ValueError, 'unexpected'):
            shards.verify(matrix, self.root)

    def test_empty_or_corrupted_xml_fails(self):
        matrix, paths = self.two_shards()
        for text in ('', '<test-run>', '<html/>'):
            with self.subTest(text=text):
                paths[0].write_text(text)
                with self.assertRaises((ValueError, ET.ParseError)):
                    shards.verify(matrix, self.root)

    def test_count_header_cannot_hide_a_missing_case(self):
        matrix, paths = self.two_shards()
        self.rewrite(paths[0], lambda root: root.set('total', '2'))
        with self.assertRaisesRegex(ValueError, 'root total/testcasecount'):
            shards.verify(matrix, self.root)

    def test_missing_case_with_consistent_selected_headers_fails_discovery_count(self):
        matrix, paths = self.two_shards()
        for path in paths:
            self.rewrite(path, lambda root: root.find('test-suite').set('testcasecount', '3'))
        with self.assertRaisesRegex(ValueError, 'do not cover Assembly discovery'):
            shards.verify(matrix, self.root)

    def test_discovery_count_changed_or_missing_fails(self):
        matrix, paths = self.two_shards()
        self.rewrite(paths[1], lambda root: root.find('test-suite').set('testcasecount', '3'))
        with self.assertRaisesRegex(ValueError, 'discovery count changed'):
            shards.verify(matrix, self.root)
        self.rewrite(paths[1], lambda root: root.find('test-suite').attrib.pop('testcasecount'))
        with self.assertRaisesRegex(ValueError, 'missing or invalid'):
            shards.verify(matrix, self.root)

    def test_duplicate_assembly_identity_fails(self):
        matrix, paths = self.two_shards()
        self.rewrite(paths[0], lambda root: root.append(deepcopy(root.find('test-suite'))))
        with self.assertRaisesRegex(ValueError, 'duplicate Assembly'):
            shards.verify(matrix, self.root)

    def test_tests_in_wrong_shard_and_overlapping_filters_fail(self):
        matrix, paths = self.two_shards()
        self.result(paths[0], ['T.Other.Case'], 2)
        with self.assertRaisesRegex(ValueError, 'matches shards'):
            shards.verify(matrix, self.root)
        self.result(paths[0], ['T.First.Case'], 2)
        matrix[1]['filter'] = '^T\\.'
        with self.assertRaisesRegex(ValueError, 'matches shards'):
            shards.verify(matrix, self.root)

    def test_cross_shard_duplicate_rejected(self):
        matrix, paths = self.two_shards()
        self.result(paths[1], ['T.First.Case'], 2)
        with self.assertRaisesRegex(ValueError, 'cross-shard duplicate'):
            shards.verify(matrix, self.root)

    def test_same_shard_duplicate_names_preserve_testcase_instances(self):
        matrix = shards.plan(1, {}, 0)
        path = self.root / 'unity-editmode-results-1' / 'tests.xml'
        self.result(path, ['T.A.Array([1,2])'] * 3)
        report = shards.verify(matrix, self.root)
        self.assertEqual(report['total'], 3)
        self.assertEqual(report['unique_fullnames_by_assembly'], 1)
        self.assertEqual(report['same_shard_duplicate_name_instances'], 2)
        self.rewrite(path, lambda root: list(root.iter('test-case'))[1].set('id', '0'))
        with self.assertRaisesRegex(ValueError, 'duplicate test-case id'):
            shards.verify(matrix, self.root)

    def test_failed_case_suite_or_all_skipped_cannot_pass(self):
        matrix, paths = self.two_shards()
        for outcome in ('Failed', 'Skipped', 'Inconclusive'):
            with self.subTest(outcome=outcome):
                self.result(paths[0], ['T.First.Case'], 2, outcomes=[outcome])
                with self.assertRaisesRegex(ValueError, 'failed tests or no passing'):
                    shards.verify(matrix, self.root)
        self.result(paths[0], ['T.First.Case'], 2)
        self.rewrite(paths[0], lambda root: root.find('test-suite').set('result', 'Failed'))
        with self.assertRaisesRegex(ValueError, 'failed suite'):
            shards.verify(matrix, self.root)

    def test_result_counters_are_checked_against_cases(self):
        matrix, paths = self.two_shards()
        self.rewrite(paths[0], lambda root: root.set('passed', '99'))
        with self.assertRaisesRegex(ValueError, 'passed count differs'):
            shards.verify(matrix, self.root)

    def test_optional_reference_compares_identities_and_multiplicity(self):
        matrix, _ = self.two_shards()
        reference = self.result(self.root / 'reference.xml', ['T.First.Case', 'T.Second.Case'])
        self.assertTrue(shards.verify(matrix, self.root, [reference])['reference_checked'])
        self.result(reference, ['T.First.Case', 'T.Replaced.Case'])
        with self.assertRaisesRegex(ValueError, '1 missing, 1 unexpected'):
            shards.verify(matrix, self.root, [reference])

    def test_invalid_matrix_cannot_pass(self):
        matrix, _ = self.two_shards()
        bad = [[], {}, matrix + [matrix[0]], [{**matrix[0], 'count': 1}, matrix[1]],
               [{**matrix[0], 'index': True}, matrix[1]], [{**matrix[0], 'filter': ''}, matrix[1]],
               [{**matrix[0], 'filter': '!'}, matrix[1]]]
        for value in bad:
            with self.subTest(value=value), self.assertRaises(ValueError):
                shards.verify(value, self.root)

    def test_cli_saves_report_and_fails_nonzero_for_invalid_artifact(self):
        matrix, paths = self.two_shards()
        matrix_path, report_path = self.root / 'matrix.json', self.root / 'report.json'
        matrix_path.write_text(json.dumps(matrix))
        command = [sys.executable, str(Path(shards.__file__)), 'verify', '--matrix', str(matrix_path),
                   '--results-root', str(self.root), '--json', str(report_path)]
        result = subprocess.run(command, text=True, capture_output=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads(report_path.read_text())['total'], 2)
        paths[0].unlink()
        for invalid in ('missing', 'corrupt'):
            with self.subTest(artifact=invalid):
                if invalid == 'corrupt':
                    paths[0].write_text('<test-run>')
                result = subprocess.run(command, text=True, capture_output=True)
                self.assertNotEqual(result.returncode, 0)
                self.assertIn('EditMode shards:', result.stderr)
                report = json.loads(report_path.read_text())
                self.assertEqual(report['status'], 'failed')
                self.assertTrue(report['error'])
                self.assertIn(report['error'], result.stderr)
                self.assertNotIn('total', report)  # No stale success from the first invocation.


if __name__ == '__main__':
    unittest.main()
