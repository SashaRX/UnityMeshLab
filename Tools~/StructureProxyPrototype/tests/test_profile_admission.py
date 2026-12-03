import importlib
import unittest
import numpy as np
from structure_proxy.model import MeshData
from structure_proxy.profile_inventory import inventory_source_profiles
from structure_proxy.profile_chain import extract_profile_chain
from structure_proxy.profile_pipeline import build_profile_candidate
from test_profile_chain import profile_source


def module(test):
    spec = importlib.util.find_spec('structure_proxy.profile_admission')
    test.assertIsNotNone(spec, 'Generic profile admission stage is missing')
    return importlib.import_module('structure_proxy.profile_admission')


def bare_profile(offset=(0, 0, 0)):
    p = profile_source(levels=(0., 2., 4., 6.), radii=(1., 1., 1., 1.), split=False)
    return MeshData(p.vertices + offset, p.faces)


class ProfileAdmissionTests(unittest.TestCase):
    def test_symmetric_radial_gauge_is_discovered_without_owner_or_axis_hint(self):
        api = module(self)
        source = bare_profile()
        group = inventory_source_profiles(source)['groups'][0]
        prepared = api.prepare_discovered_profile(source, group, level_tolerance=1e-7)
        self.assertEqual(prepared['contract']['component_source_face_ids'], list(range(len(source.faces))))
        self.assertTrue(prepared['report']['extraction']['self_intersection_audit']['passed'])
        self.assertTrue(prepared['report']['contact_discovery']['passed'])
        self.assertEqual(prepared['contract']['finite_contacts'], [])
        result = build_profile_candidate(prepared['donor'], source, prepared['contract'],
                                         shape_budget_m=.001, normal_limit_degrees=10., triangulation='profile_chord')
        self.assertLess(len(result.mesh.faces), len(source.faces))

    def test_exact_segment_discovery_includes_outside_triangle_in_donor(self):
        api = module(self)
        source = bare_profile()
        # A triangle meeting one bottom edge, with no coplanar overlap.
        a, b = source.vertices[:2]
        vertices = np.vstack((source.vertices, [a, b, (a+b)/2 + [0, 0, -1]]))
        full = MeshData(vertices, np.vstack((source.faces, [len(source.vertices)+i for i in range(3)])))
        group = inventory_source_profiles(source)['groups'][0]
        ref = extract_profile_chain(source, np.arange(len(source.faces)), axis=[0, 0, 1], radial_hint=[1, 0, 0])
        ref['face_sources'] = [[int(i)] for i in ref['source_face_ids']]
        discovered = api.discover_finite_contacts(full, ref, origin=[0, 0, 0])
        # Point-only incidental contacts at adjacent edge endpoints are unsupported,
        # and must not be silently ignored while reporting segment completeness.
        self.assertFalse(discovered['report']['passed'])
        self.assertGreaterEqual(len(discovered['finite_contacts']), 1)
        self.assertGreater(discovered['report']['unsupported_contact_count'], 0)

    def test_contact_scan_cannot_use_relabelled_source(self):
        api = module(self)
        source = bare_profile()
        group = inventory_source_profiles(source)['groups'][0]
        source2 = MeshData(source.vertices + [1, 0, 0], source.faces)
        group['source_face_lineage'][0] = [9999]
        with self.assertRaisesRegex(ValueError, 'lineage'):
            api.prepare_discovered_profile(source2, group, level_tolerance=1e-7)

    def test_geometry_only_assembly_retains_every_nonreplaced_source_face(self):
        api = module(self)
        a, b = bare_profile(), bare_profile((9, 0, 0))
        full = MeshData(np.vstack((a.vertices, b.vertices)), np.vstack((a.faces, b.faces + len(a.vertices))))
        entries = []
        for group in inventory_source_profiles(full)['groups']:
            prepared = api.prepare_discovered_profile(full, group, level_tolerance=1e-7)
            result = build_profile_candidate(prepared['donor'], full, prepared['contract'],
                                             shape_budget_m=.001, normal_limit_degrees=10., triangulation='profile_chord')
            entries.append(dict(contract=prepared['contract'], result=result))
        output = api.assemble_profile_replacements(full, entries[:1])
        self.assertEqual(output.report['retained_source_faces'], len(b.faces))
        self.assertEqual(output.report['replaced_source_faces'], len(a.faces))
        np.testing.assert_array_equal(output.mesh.triangles[:len(b.faces)], full.triangles[len(a.faces):])
        self.assertFalse(output.report['bake_validated'])
        self.assertFalse(output.report['source_channels_transferred'])
        self.assertLess(len(output.mesh.faces), len(full.faces))

    def test_overlapping_replacement_scopes_are_refused(self):
        api = module(self)
        source = bare_profile()
        prepared = api.prepare_discovered_profile(source, inventory_source_profiles(source)['groups'][0], level_tolerance=1e-7)
        result = build_profile_candidate(prepared['donor'], source, prepared['contract'],
                                         shape_budget_m=0, normal_limit_degrees=10.)
        entry = dict(contract=prepared['contract'], result=result)
        with self.assertRaisesRegex(ValueError, 'overlap'):
            api.assemble_profile_replacements(source, [entry, entry])

class ProfileAssemblySafetyTests(unittest.TestCase):
    def test_modified_receiver_knot_cannot_reuse_an_admission_report(self):
        from structure_proxy.model import StageResult
        api = module(self)
        source = bare_profile()
        prepared = api.prepare_discovered_profile(source, inventory_source_profiles(source)['groups'][0], level_tolerance=1e-7)
        result = build_profile_candidate(prepared['donor'], source, prepared['contract'],
                                         shape_budget_m=.001, normal_limit_degrees=75., triangulation='profile_chord')
        vertices = result.mesh.vertices.copy()
        vertices[0] += [1e-5, 0, 0]
        changed = MeshData(vertices, result.mesh.faces, vertex_attributes=result.mesh.vertex_attributes,
                           lineage=result.mesh.lineage, provenance=result.mesh.provenance)
        with self.assertRaisesRegex(ValueError, 'source knot'):
            api.assemble_profile_replacements(source, [dict(contract=prepared['contract'], result=StageResult(changed, result.report))])

    def test_face_order_does_not_change_discovered_parameter_gauge(self):
        api = module(self)
        source = bare_profile()
        order = np.arange(len(source.faces))[::-1]
        reversed_source = MeshData(source.vertices, source.faces[order], lineage=tuple(source.lineage[i] for i in order))
        a = api.prepare_discovered_profile(source, inventory_source_profiles(source)['groups'][0], level_tolerance=1e-7)
        b = api.prepare_discovered_profile(reversed_source, inventory_source_profiles(reversed_source)['groups'][0], level_tolerance=1e-7)
        np.testing.assert_allclose(a['contract']['radial_hint'], b['contract']['radial_hint'], atol=1e-14)
        self.assertEqual(set(a['contract']['component_source_face_ids']), set(b['contract']['component_source_face_ids']))

    def test_rotation_and_translation_preserve_extraction_and_contact_admission(self):
        api = module(self)
        source = bare_profile()
        q, _ = np.linalg.qr(np.array([[1., 3., 4.], [2., 7., 1.], [4., 2., 8.]]))
        transformed = MeshData(source.vertices @ q + [81, -14, 29], source.faces)
        group = inventory_source_profiles(transformed)['groups'][0]
        result = api.prepare_discovered_profile(transformed, group, level_tolerance=1e-7)
        self.assertTrue(result['report']['contact_discovery']['passed'])
        self.assertEqual(result['report']['extraction']['ring_count'], 4)

class ProfileFiniteContactPositiveTests(unittest.TestCase):
    def test_exact_interior_segment_contract_and_assembly(self):
        api = module(self)
        ring = [(1., 1.), (-1., 1.), (-1., -1.), (1., -1.)]
        vertices = np.array([(x, y, z) for z in (0., 2., 4., 6.) for x, y in ring])
        faces = []
        for j in range(3):
            for i in range(4):
                a, b = j*4+i, j*4+(i+1)%4
                c, d = (j+1)*4+i, (j+1)*4+(i+1)%4
                faces.extend(((a, b, c), (b, d, c)))
        outside = np.array([[.25, 1.125, .75], [.75, .875, 1.25], [-.25, .875, .25]])
        full = MeshData(np.vstack((vertices, outside)), np.vstack((faces, [16, 17, 18])))
        group = next(g for g in inventory_source_profiles(full)['groups'] if g['status'] == 'ring-screen-candidate')
        prepared = api.prepare_discovered_profile(full, group, level_tolerance=1e-7)
        self.assertEqual(prepared['report']['contact_discovery']['finite_contact_count'], 1)
        self.assertEqual(prepared['report']['contact_discovery']['unsupported_contact_count'], 0)
        self.assertEqual(len(prepared['donor'].faces), 25)
        result = build_profile_candidate(prepared['donor'], full, prepared['contract'],
                                         shape_budget_m=0, normal_limit_degrees=10, triangulation='profile_chord')
        self.assertEqual(len(result.mesh.faces), 10)
        self.assertEqual(result.report['metric']['surface']['maximum_m'], 0)
        self.assertEqual(result.report['mandatory_contact_proof']['finite_segments_preserved'], 1)
        assembly = api.assemble_profile_replacements(full, [dict(contract=prepared['contract'], result=result)])
        self.assertEqual(len(assembly.mesh.faces), 11)
        np.testing.assert_array_equal(assembly.mesh.triangles[0], outside)
