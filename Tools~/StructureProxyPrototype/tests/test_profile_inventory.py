import sys
import unittest
from pathlib import Path
import numpy as np
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src'))
from structure_proxy.profile_inventory import inventory_source_profiles
from structure_proxy.model import MeshData
from test_profile_chain import profile_source, clone


class ProfileInventoryTests(unittest.TestCase):
    def test_split_source_is_hypothesis_not_topology(self):
        source = profile_source(levels=(0., 2., 4., 6.))
        before = source.digest()
        report = inventory_source_profiles(source)
        self.assertEqual(report['indexed_component_count'], len(source.faces))
        self.assertEqual(report['hypothesis_group_count'], 1)
        self.assertEqual(report['group_status_counts'], {'ring-screen-candidate': 1})
        self.assertFalse(report['canonical_topology'])
        self.assertEqual(report['output_receivers_admitted'], 0)
        self.assertEqual(before, source.digest())

    def test_disconnected_profiles_and_partition_coverage(self):
        source = profile_source(levels=(0., 2., 4., 6.))
        pair = MeshData(np.concatenate((source.vertices, source.vertices + [9, 0, 0])),
                        np.concatenate((source.faces, source.faces + len(source.vertices))))
        report = inventory_source_profiles(pair)
        self.assertEqual(report['group_status_counts'], {'ring-screen-candidate': 2})
        rows = [r for g in report['groups'] for r in g['source_face_rows']]
        self.assertEqual(sorted(rows), list(range(len(pair.faces))))

    def test_rigid_transform(self):
        source = profile_source(levels=(0., 2., 4., 6.))
        q, _ = np.linalg.qr(np.array([[1., 3., 4.], [2., 7., 1.], [4., 2., 8.]]))
        transformed = clone(source, vertices=source.vertices @ q + [81, -14, 29])
        self.assertEqual(inventory_source_profiles(transformed)['group_status_counts'],
                         inventory_source_profiles(source)['group_status_counts'])

    def test_duplicate_sheets_not_grouped(self):
        source = profile_source()
        duplicate = MeshData(source.vertices, np.concatenate((source.faces, source.faces)))
        report = inventory_source_profiles(duplicate)
        self.assertNotIn('ring-screen-candidate', report['group_status_counts'])
        self.assertGreater(report['geometric_edge_counts']['ambiguous_multiplicity'], 0)

    def test_limit_is_unassessed_not_rejected(self):
        report = inventory_source_profiles(profile_source(), maximum_group_faces=1)
        self.assertEqual(report['group_status_counts'], {'unassessed-size-limit': 1})

    def test_missing_triangle_rejected(self):
        source = profile_source()
        report = inventory_source_profiles(clone(source, faces=source.faces[:-1]))
        self.assertNotIn('ring-screen-candidate', report['group_status_counts'])

    def test_invalid_settings(self):
        for value in (0, -1, float('nan'), float('inf')):
            with self.assertRaises(ValueError):
                inventory_source_profiles(profile_source(), level_tolerance=value)
        for value in (0, True, 1.5):
            with self.assertRaises(ValueError):
                inventory_source_profiles(profile_source(), maximum_group_faces=value)


if __name__ == '__main__':
    unittest.main()

class ProfileInventoryAdditionalTests(unittest.TestCase):
    def test_face_order_and_owner_labels_do_not_select_groups(self):
        source = profile_source(levels=(0., 2., 4., 6.))
        order = np.arange(len(source.faces))[::-1]
        reordered = MeshData(source.vertices, source.faces[order],
                             face_labels={'owner': np.full(len(order), 987654)},
                             lineage=tuple(source.lineage[i] for i in order))
        left, right = inventory_source_profiles(source), inventory_source_profiles(reordered)
        self.assertEqual(left['group_status_counts'], right['group_status_counts'])
        self.assertEqual(sorted(sum(left['groups'][0]['source_face_lineage'], [])),
                         sorted(sum(right['groups'][0]['source_face_lineage'], [])))

    def test_subtolerance_gap_is_not_welded(self):
        source = profile_source(levels=(0., 2., 4., 6.))
        vertices = source.vertices.copy()
        vertices[:3] += [1e-9, 0, 0]
        report = inventory_source_profiles(clone(source, vertices=vertices))
        self.assertGreater(report['hypothesis_group_count'], 1)
        self.assertNotIn('ring-screen-candidate', report['group_status_counts'])

    def test_reversed_face_has_nonreciprocal_edges(self):
        source = profile_source(levels=(0., 2., 4., 6.))
        faces = source.faces.copy()
        faces[0] = faces[0][::-1]
        report = inventory_source_profiles(clone(source, faces=faces))
        self.assertGreater(report['geometric_edge_counts']['nonreciprocal'], 0)
        self.assertNotIn('ring-screen-candidate', report['group_status_counts'])

if __name__ == '__main__':
    unittest.main()

