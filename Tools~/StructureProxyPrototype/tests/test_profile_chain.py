"""Source-only periodic extraction; fixtures deliberately have no role graph."""
import importlib
import sys
import unittest
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src'))
from structure_proxy.model import MeshData


def profile_source(n=6, levels=(0., .7, 1.4, 2.2), radii=(1., .8, 1.1, .9), *, split=True, twist=None):
    """Hand-defined complete bands, optionally independent raw corners."""
    vertices = []
    for j, (height, radius) in enumerate(zip(levels, radii)):
        angle = np.arange(n) * (2 * np.pi / n) + (0. if twist is None else twist[j])
        vertices.extend(np.column_stack((radius * np.cos(angle), .7 * radius * np.sin(angle), np.full(n, height))))
    faces = []
    for j in range(len(levels) - 1):
        for i in range(n):
            a, b = j*n+i, j*n+(i+1)%n
            c, d = (j+1)*n+i, (j+1)*n+(i+1)%n
            faces.extend(((a, b, c), (b, d, c)))
    v, f = np.asarray(vertices), np.asarray(faces)
    if split:
        v, f = v[f].reshape(-1, 3), np.arange(f.size).reshape(-1, 3)
    return MeshData(v, f, materials=np.arange(len(f)) % 3,
                    vertex_attributes={'uv': np.arange(len(v)*2).reshape(len(v), 2)},
                    face_labels={'owner': np.arange(len(f)) % 4},
                    lineage=tuple((2000+i,) for i in range(len(f))))


def clone(source, *, vertices=None, faces=None, lineage=None, origin=None):
    f = source.faces if faces is None else np.asarray(faces)
    return MeshData(source.vertices if vertices is None else vertices, f,
                    origin=source.origin if origin is None else origin,
                    lineage=source.lineage if lineage is None and len(f)==len(source.faces) else
                            (() if lineage is None else lineage))


class ProfileChainTests(unittest.TestCase):
    def extract(self, source, ids=None, **kwargs):
        # An absent public API is a normal red assertion before implementation.
        spec = importlib.util.find_spec('structure_proxy.profile_chain')
        self.assertIsNotNone(spec, 'source-derived profile chain extractor is missing')
        module = importlib.import_module('structure_proxy.profile_chain')
        return module.extract_profile_chain(source, np.arange(len(source.faces)) if ids is None else ids,
                                            axis=kwargs.pop('axis', [0, 0, 1]),
                                            radial_hint=kwargs.pop('radial_hint', [1, 0, 0]), **kwargs)

    def literal(self, source, result):
        rows = result['source_face_rows']
        np.testing.assert_array_equal(result['vertices'][result['faces']], source.triangles[rows])
        np.testing.assert_array_equal(result['source_raw_faces'], source.faces[rows])
        self.assertEqual(result['source_face_ids'].tolist(), [source.lineage[i][0] for i in rows])
        for face, raw in zip(result['faces'], source.faces[rows]):
            for knot, vertex in zip(face, raw):
                self.assertIn(int(vertex), result['vertex_raw_ids'][knot])
        report = result['report']
        self.assertEqual(report['boundary_loop_lengths'], [result['angular_count']]*2)
        self.assertTrue(report['literal_source_corner_proof'])
        self.assertTrue(report['finite_incidence_verified'])
        self.assertTrue(report['full_self_intersection_audit'])
        self.assertTrue(report['self_intersection_audit']['passed'])
        self.assertFalse(report['canonical_source_topology'])
        self.assertFalse(report['source_indices_changed'])
        self.assertFalse(report['source_channels_transferred'])

    def test_extracts_split_raw_corners_without_mutating_channels(self):
        source = profile_source()
        before = source.digest()
        result = self.extract(source)
        self.assertEqual((len(result['vertices']), len(result['faces'])), (24, 36))
        self.assertEqual(result['report']['ring_count'], 4)
        self.literal(source, result)
        self.assertEqual(before, source.digest())
        self.assertEqual(sum(map(len, result['vertex_raw_ids'])), len(source.vertices))

    def test_second_form_five_sides_and_explicit_subset(self):
        source = profile_source(5, levels=(0., .4, 1.8), radii=(.6, 1.3, 1.), twist=(0., .04, -.03))
        far = np.array([[10., 0., 0.], [11., 0., 0.], [10., 1., 0.]])
        extended = MeshData(np.vstack((source.vertices, far)), np.vstack((source.faces, len(source.vertices)+np.arange(3))),
                            lineage=source.lineage+((9001,),))
        result = self.extract(extended, np.arange(len(source.faces)))
        self.assertEqual((result['angular_count'], result['report']['ring_count']), (5, 3))
        self.literal(extended, result)

    def test_nested_same_height_ledge_is_two_distinct_rings(self):
        source = profile_source(levels=(0., .8, .8, 1.7), radii=(1., 1., .7, .8))
        result = self.extract(source)
        self.assertEqual(result['report']['ring_count'], 4)
        self.assertEqual(result['report']['axial_level_count'], 3)
        self.assertEqual(result['report']['same_level_band_count'], 1)
        self.literal(source, result)

    def test_face_vertex_owner_permutation_and_reversed_face_selection(self):
        source = profile_source(split=False)
        baseline = self.extract(source)
        rng = np.random.default_rng(773)
        vp, fp = rng.permutation(len(source.vertices)), rng.permutation(len(source.faces))
        inverse = np.argsort(vp)
        changed = MeshData(source.vertices[vp], inverse[source.faces[fp]],
                           face_labels={'owner': np.full(len(fp), 8773)},
                           lineage=tuple(source.lineage[i] for i in fp))
        result = self.extract(changed, np.arange(len(fp))[::-1])
        np.testing.assert_array_equal(result['vertices'], baseline['vertices'])
        np.testing.assert_array_equal(result['uv'], baseline['uv'])
        self.literal(changed, result)
        self.assertEqual(result['report']['ring_count'], baseline['report']['ring_count'])

    def test_rigid_transform_rotates_axis_and_gauge_and_retains_literal_surface(self):
        source = profile_source(levels=(0., .8, .8, 1.7), radii=(1., 1., .7, .8))
        matrix, _ = np.linalg.qr(np.array([[.3, -.6, .8], [.5, .7, -.2], [.9, .1, .4]]))
        if np.linalg.det(matrix)<0: matrix[:, 0] *= -1
        moved = clone(source, vertices=source.vertices @ matrix.T, origin=[9., -5., 18.])
        a, b = self.extract(source), self.extract(moved, axis=matrix[:, 2], radial_hint=matrix[:, 0])
        np.testing.assert_allclose(b['vertices'], a['vertices'] @ matrix.T + moved.origin, atol=1e-13)
        np.testing.assert_array_equal(a['uv'], b['uv'])
        self.literal(moved, b)

    def test_reversed_axis_retains_the_same_two_open_ends(self):
        source = profile_source()
        a, b = self.extract(source), self.extract(source, axis=[0., 0., -1.])
        self.literal(source, b)
        self.assertEqual(a['report']['ring_count'], b['report']['ring_count'])
        self.assertEqual(b['vertices'][b['ring_ids']==0, 2].tolist(), [2.2]*6)

    def test_declared_level_tolerance_does_not_round_or_move_corners(self):
        source = profile_source(split=False)
        v = source.vertices.copy(); v[:, 2] += np.tile(np.linspace(-2e-7, 2e-7, 6), 4)
        source = clone(source, vertices=v)
        result = self.extract(source, level_tolerance=1e-6)
        self.literal(source, result)
        self.assertGreater(result['report']['maximum_level_spread'], 0)
        with self.assertRaises(ValueError): self.extract(source, level_tolerance=1e-9)

    def test_duplicate_coincident_sheet_is_rejected(self):
        source = profile_source(split=False)
        duplicated = clone(source, faces=np.vstack((source.faces, source.faces)), lineage=())
        with self.assertRaises(ValueError): self.extract(duplicated)

    def test_reverse_winding_duplicate_sheet_is_rejected(self):
        source = profile_source(split=False)
        duplicated = clone(source, faces=np.vstack((source.faces, source.faces[:, ::-1])), lineage=())
        with self.assertRaises(ValueError): self.extract(duplicated)

    def test_broken_ring_and_missing_cell_are_rejected(self):
        source = profile_source(split=False)
        for removed in ([0], [0, 1, 12, 13, 24, 25]):
            with self.subTest(removed=removed):
                with self.assertRaises(ValueError): self.extract(clone(source, faces=np.delete(source.faces, removed, axis=0)))

    def test_branched_strip_is_rejected(self):
        source = profile_source(split=False)
        branch = profile_source(levels=(.7, 1.1), radii=(.8, .4), split=False)
        mesh = MeshData(np.vstack((source.vertices, branch.vertices)), np.vstack((source.faces, branch.faces+len(source.vertices))))
        with self.assertRaises(ValueError): self.extract(mesh)

    def test_nonperiodic_cross_band_correspondence_is_rejected(self):
        source = profile_source(split=False)
        f = source.faces.copy(); final = f>=18
        remap = np.array([18, 20, 19, 21, 22, 23])
        f[final] = remap[f[final]-18]
        with self.assertRaises(ValueError): self.extract(clone(source, faces=f))

    def test_half_step_correspondence_is_ambiguous(self):
        # Circular rings at half a sector leave two equally valid shear gauges.
        source = profile_source(n=8, levels=(0., 1.), radii=(1., 1.), split=False, twist=(0., np.pi/8))
        v = source.vertices.copy(); v[:, 1] /= .7
        with self.assertRaisesRegex(ValueError, 'ambiguous'):
            self.extract(clone(source, vertices=v))

    def test_symmetric_undeclared_radial_gauge_is_ambiguous(self):
        source = profile_source(split=False)
        with self.assertRaisesRegex(ValueError, 'ambiguous'):
            self.extract(source, radial_hint=None)

    def test_concave_ring_is_rejected(self):
        source = profile_source(split=False)
        v = source.vertices.copy(); v[7, :2] *= .1
        with self.assertRaises(ValueError): self.extract(clone(source, vertices=v))

    def test_touching_or_retraced_nonlocal_band_is_rejected(self):
        source = profile_source(levels=(0., 1., .5, 2.), radii=(1., .8, .9, .7))
        with self.assertRaises(ValueError): self.extract(source)

    def test_crossing_same_level_rings_require_full_finite_self_audit(self):
        source = profile_source(levels=(0., .8, .8, 1.7), radii=(1., 1., .7, .8), split=False)
        vertices = source.vertices.copy()
        vertices[12:, 0] += .8
        with self.assertRaisesRegex(ValueError, 'self-intersection'):
            self.extract(clone(source, vertices=vertices))
    def test_unique_source_derived_gauge_matches_explicit_gauge(self):
        source = profile_source(5)
        explicit = self.extract(source)
        derived = self.extract(source, radial_hint=None)
        np.testing.assert_array_equal(derived['vertices'], explicit['vertices'])
        np.testing.assert_array_equal(derived['uv'], explicit['uv'])
        self.literal(source, derived)

    def test_near_coincident_raw_corner_is_never_welded_by_tolerance(self):
        source = profile_source()
        vertices = source.vertices.copy()
        vertices[0, 0] += 1e-9
        with self.assertRaises(ValueError):
            self.extract(clone(source, vertices=vertices), geometry_tolerance=1e-6)

    def test_one_reversed_face_is_not_silently_reoriented(self):
        source = profile_source(split=False)
        faces = source.faces.copy()
        faces[0] = faces[0, ::-1]
        with self.assertRaisesRegex(ValueError, 'winding'):
            self.extract(clone(source, faces=faces))

    def test_axial_tolerance_chaining_is_ambiguous(self):
        source = profile_source(split=False)
        vertices = source.vertices.copy()
        vertices[:6, 2] = [0., .75e-6, 1.5e-6, 0., .75e-6, 1.5e-6]
        with self.assertRaisesRegex(ValueError, 'ambiguous axial'):
            self.extract(clone(source, vertices=vertices), level_tolerance=1e-6)
    def test_bad_selection_axis_tolerance_and_multi_face_lineage_fail_closed(self):
        source = profile_source()
        for ids, kwargs in [([0, 0], {}), ([-1], {}), ([.5], {}), ([], {}),
                            (None, {'axis': [0, 0, 0]}), (None, {'level_tolerance': -1}),
                            (None, {'geometry_tolerance': float('nan')})]:
            with self.subTest(ids=ids, kwargs=kwargs):
                with self.assertRaises(ValueError): self.extract(source, ids, **kwargs)
        bad = clone(source, lineage=((100, 101),)+source.lineage[1:])
        with self.assertRaises(ValueError): self.extract(bad)


if __name__ == '__main__': unittest.main()


