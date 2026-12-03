"""Independent synthetic periodic-profile proof and simplification regressions."""
import copy
from fractions import Fraction as Q
import unittest

import numpy as np

try:
    from structure_proxy import profile_metric as metric
except ImportError:
    metric = None


def profile(rings=((0, 1), (1, 1.0625), (2, 1)), count=6):
    # No original model coordinates, IDs, fixtures or prototype imports.
    polygon = {4: [(1, 0), (0, 1), (-1, 0), (0, -1)],
               6: [(2, 0), (1, 2), (-1, 2), (-2, 0), (-1, -2), (1, -2)]}[count]
    vertices = [[r*x, y, r*z] for y, r in rings for x, z in polygon]
    uv = [[i, j] for j in range(len(rings)) for i in range(count)]
    faces = []
    for j in range(len(rings)-1):
        for i in range(count):
            a = j*count+i
            b = j*count+(i+1) % count
            c, d = b+count, a+count
            faces.extend(((a, b, c), (a, c, d)))
    return dict(vertices=np.array(vertices, float), faces=np.array(faces, int),
                uv=np.array(uv, int), angular_count=count,
                source_face_ids=np.arange(len(faces))+100,
                vertex_raw_ids=[[500+i] for i in range(len(vertices))],
                ring_ids=np.repeat(np.arange(len(rings))+20, count))


def ends(ref):
    count = ref['angular_count']
    return set(range(count)) | set(range(len(ref['vertices'])-count, len(ref['vertices'])))


def geometry_faces(mesh):
    return sorted(tuple(sorted(tuple(v) for v in mesh['vertices'][face])) for face in mesh['faces'])


class ProfileMetricTests(unittest.TestCase):
    def setUp(self):
        self.assertIsNotNone(metric, 'Reusable profile metric core must exist')

    def test_default_whole_star_retains_legacy_cdt_triangle_order(self):
        ref = profile()
        incident, triangles = metric.removal_faces(ref, 6)
        np.testing.assert_array_equal(incident, [1, 10, 11, 12, 13, 22])
        np.testing.assert_array_equal(triangles,
                                     [[11, 5, 0], [13, 12, 7], [0, 7, 12], [11, 0, 12]])
        default, report = metric.simplify_profile(ref, .25, ends(ref))
        explicit, _ = metric.simplify_profile(ref, .25, ends(ref), triangulation='whole_star')
        np.testing.assert_array_equal(default['faces'], explicit['faces'])
        self.assertEqual(report['triangulation_strategy'], 'whole_star')

    def test_four_angle_profile_and_reversed_source_winding_stay_open(self):
        ref = profile(count=4)
        ref['faces'] = ref['faces'][:, ::-1].copy()
        out, report = metric.simplify_profile(ref, .25, ends(ref), triangulation='profile_chord')
        self.assertEqual(len(out['faces']), 8)
        self.assertEqual(report['topology']['boundary_loop_lengths'], [4, 4])
        self.assertEqual(report['surface']['maximum_squared_exact'], Q(1, 256))
        self.assertEqual(report['surface']['flipped_patch_count'], 0)

    def test_chord_strategy_vertex_reindexing_does_not_change_geometry(self):
        ref = profile()
        out, _ = metric.simplify_profile(ref, .25, ends(ref), triangulation='profile_chord')
        permutation = np.random.default_rng(93).permutation(len(ref['vertices']))
        inverse = np.argsort(permutation)
        permuted = copy.deepcopy(ref)
        for name in ('vertices', 'uv', 'ring_ids'):
            permuted[name] = ref[name][permutation]
        permuted['vertex_raw_ids'] = [ref['vertex_raw_ids'][i] for i in permutation]
        permuted['faces'] = inverse[ref['faces']]
        protected = {int(inverse[i]) for i in ends(ref)}
        other, _ = metric.simplify_profile(permuted, .25, protected, triangulation='profile_chord')
        self.assertEqual(geometry_faces(out), geometry_faces(other))

    def test_exact_clip_and_evaluation_preserve_float_rationals(self):
        square = [(Q(0), Q(0)), (Q(2), Q(0)), (Q(2), Q(2)), (Q(0), Q(2))]
        tri = [(Q(0), Q(0)), (Q(3), Q(0)), (Q(0), Q(3))]
        clipped = metric.clip_exact(square, tri)
        self.assertEqual(abs(metric.signed_area(clipped)), Q(7))
        value = metric.evaluate_exact((Q(1, 3), Q(1, 3)),
            [(0, 0), (1, 0), (0, 1)], [(0.1, 0, 0), (0.2, 0, 0), (0.4, 0, 0)])
        self.assertEqual(value[0], (Q(0.1)+Q(0.2)+Q(0.4))/3)
        self.assertNotEqual(value[0], Q(7, 30))

    def test_periodic_seam_unwrap_is_not_specific_to_eight_angles(self):
        np.testing.assert_array_equal(metric.unwrap([[5, 0], [0, 0], [0, 1]], 6),
                                      [[-1, 0], [0, 0], [0, 1]])
        np.testing.assert_array_equal(metric.unwrap([[4, 0], [0, 0], [1, 1]], 5, center=0),
                                      [[-1, 0], [0, 0], [1, 1]])

    def test_identity_overlay_has_exact_zero_and_complete_face_provenance(self):
        ref = profile()
        result = metric.surface_bound(ref, ref)
        self.assertEqual(result['maximum_squared_exact'], Q(0))
        self.assertEqual(result['parameter_double_area'], 24)
        self.assertEqual(result['flipped_patch_count'], 0)
        self.assertEqual(result['face_sources'], [[int(i)] for i in ref['source_face_ids']])

    def test_zero_budget_keeps_a_genuinely_nonplanar_profile(self):
        ref = profile()
        out, report = metric.simplify_profile(ref, 0, ends(ref), triangulation='profile_chord')
        np.testing.assert_array_equal(out['faces'], ref['faces'])
        self.assertEqual(report['accepted_removals'], 0)
        self.assertEqual(report['surface']['maximum_squared_exact'], 0)

    def test_positive_budget_reduces_changed_surface_with_exact_certificate(self):
        ref = profile()
        before = copy.deepcopy(ref)
        out, report = metric.simplify_profile(ref, Q(1, 4), ends(ref), triangulation='profile_chord')
        self.assertLess(len(out['faces']), len(ref['faces']))
        bound = report['surface']['maximum_squared_exact']
        self.assertGreater(bound, 0)
        self.assertLessEqual(bound, Q(1, 16))
        self.assertEqual(metric.topology(out['faces'])['boundary_loop_lengths'], [6, 6])
        self.assertEqual(metric.topology(out['faces'])['winding_conflicts'], 0)
        self.assertTrue(all(out['face_sources']))
        self.assertEqual(set().union(*map(set, out['face_sources'])), set(ref['source_face_ids']))
        np.testing.assert_array_equal(ref['faces'], before['faces'])
        np.testing.assert_array_equal(ref['vertices'], before['vertices'])
        self.assertEqual(out['vertex_raw_ids'], ref['vertex_raw_ids'])

    def test_exact_budget_equality_and_one_ulp_below_do_not_use_rounded_distance(self):
        ref = profile()
        protected = set(range(len(ref['vertices'])))-{6}
        out, report = metric.simplify_profile(ref, Q(1, 8), protected, triangulation='profile_chord')
        self.assertEqual(len(out['faces']), 22)
        self.assertEqual(report['surface']['maximum_squared_exact'], Q(1, 64))
        out, report = metric.simplify_profile(ref, np.nextafter(0.125, 0), protected, triangulation='profile_chord')
        self.assertEqual(report['accepted_removals'], 0)
        self.assertEqual(len(out['faces']), 24)

    def test_contact_knots_and_same_height_ledge_remain(self):
        ref = profile(((0, 1), (0.5, 1), (1, 1), (1, 1.125), (2, 1.125)))
        protected = ends(ref) | set(range(12, 24))
        ledge = [tuple(f) for f in ref['faces'] if set(f) <= set(range(12, 24))]
        self.assertEqual(len(ledge), 12)
        out, report = metric.simplify_profile(ref, 0, protected, triangulation='profile_chord')
        self.assertGreater(report['accepted_removals'], 0)
        self.assertTrue(protected <= set(out['faces'].flat))
        self.assertTrue(set(ledge) <= {tuple(f) for f in out['faces']})
        self.assertEqual(report['surface']['maximum_squared_exact'], 0)

    def test_missing_open_end_protection_fails_instead_of_capping(self):
        ref = profile()
        with self.assertRaisesRegex(ValueError, 'boundary|open.end'):
            metric.simplify_profile(ref, 1, set())

    def test_explicit_normal_limit_can_prevent_geometry_change(self):
        ref = profile()
        out, report = metric.simplify_profile(ref, 1, ends(ref), normal_limit=0, triangulation='profile_chord')
        self.assertEqual(report['accepted_removals'], 0)
        np.testing.assert_array_equal(out['faces'], ref['faces'])

    def test_source_face_order_and_ids_do_not_choose_removal_ties(self):
        ref = profile()
        out, _ = metric.simplify_profile(ref, .25, ends(ref), triangulation='profile_chord')
        shuffled = copy.deepcopy(ref)
        shuffled['faces'] = shuffled['faces'][::-1].copy()
        shuffled['source_face_ids'] = np.arange(len(ref['faces']))*11+900
        other, _ = metric.simplify_profile(shuffled, .25, ends(shuffled), triangulation='profile_chord')
        self.assertEqual(geometry_faces(out), geometry_faces(other))

    def test_exact_rigid_coordinate_frame_change_preserves_decisions(self):
        ref = profile()
        out, report = metric.simplify_profile(ref, .25, ends(ref), triangulation='profile_chord')
        moved = copy.deepcopy(ref)
        moved['vertices'] = ref['vertices'][:, [2, 0, 1]]*[-1, -1, 1]+[16, -8, 4]
        other, other_report = metric.simplify_profile(moved, .25, ends(moved), triangulation='profile_chord')
        self.assertEqual([x['knot'] for x in report['history']],
                         [x['knot'] for x in other_report['history']])
        self.assertEqual(report['surface']['maximum_squared_exact'],
                         other_report['surface']['maximum_squared_exact'])
        self.assertEqual(sorted(map(tuple, out['faces'])), sorted(map(tuple, other['faces'])))

    def test_invalid_parameter_cover_and_geometric_degeneracy_are_rejected(self):
        ref = profile()
        bad = copy.deepcopy(ref)
        bad['faces'][1] = bad['faces'][0]
        with self.assertRaises(ValueError):
            metric.simplify_profile(bad, 1, ends(bad))
        bad = copy.deepcopy(ref)
        bad['vertices'][6] = bad['vertices'][0]
        with self.assertRaisesRegex(ValueError, 'degenerate'):
            metric.surface_bound(bad, bad)

    def test_candidate_parameter_overlap_is_not_certified(self):
        ref = profile()
        candidate = copy.deepcopy(ref)
        candidate['faces'] = np.vstack((ref['faces'], ref['faces'][0]))
        with self.assertRaises(ValueError):
            metric.surface_bound(ref, candidate)

    def test_reversed_candidate_winding_is_reported_not_absolutized(self):
        ref = profile()
        candidate = copy.deepcopy(ref)
        candidate['faces'] = ref['faces'][:, ::-1].copy()
        result = metric.surface_bound(ref, candidate)
        self.assertGreater(result['flipped_patch_count'], 0)
        self.assertEqual(result['maximum_normal_degrees'], 180)

    def test_nonfinite_or_negative_budget_is_rejected(self):
        ref = profile()
        for budget in (-1, float('nan'), float('inf')):
            with self.subTest(budget=budget), self.assertRaises(ValueError):
                metric.simplify_profile(ref, budget, ends(ref), triangulation='profile_chord')


if __name__ == '__main__':
    unittest.main()
