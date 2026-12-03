import json
import unittest
from pathlib import Path
import numpy as np
from scipy.spatial import cKDTree
from structure_proxy.io import load_raw_mesh,sha256
from structure_proxy.model import MeshData
from structure_proxy.reviewed_section import reviewed_section,SectionSettings
from structure_proxy.top_closure import reviewed_section_with_top,close_reviewed_header,TopClosureSettings

P=Path(__file__).parent/'fixtures'

class ReviewedSectionTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source=load_raw_mesh(P/'reviewed-source.bin',expected_sha256=sha256(P/'reviewed-source.bin'))
        cls.ids=json.loads((P/'reviewed-region.json').read_text())['sourceFaceIds']
        m=json.loads((P/'reviewed-metadata.json').read_text());cls.up=np.array([m['Up'][k] for k in 'xyz'])
        cls.result=reviewed_section_with_top(cls.source,cls.ids,cls.up)
    def test_closed_top_positive_reference_is_coordinate_exact(self):
        reference=np.load(P/'section-top-reference.npz')['triangles']
        np.testing.assert_array_equal(self.result.mesh.triangles,reference)
        self.assertEqual(len(self.result.mesh.faces),76)
        self.assertEqual(self.result.report['top_validation']['minimum_actual_up_normal_dot'],1.)
        self.assertEqual(self.result.report['top_validation']['missing_footprint_area'],0.)
    def test_old_open_top_is_only_an_intermediate(self):
        r=reviewed_section(self.source,self.ids,self.up)
        self.assertEqual(len(r.mesh.faces),74);self.assertFalse(r.report['completed_top_closure'])
        np.testing.assert_array_equal(r.mesh.triangles,np.load(P/'section-reference.npz')['triangles'])
    def test_source_coordinates_do_not_invent_indexed_adjacency(self):
        r=self.result
        self.assertEqual(len(np.unique(r.mesh.faces)),len(r.mesh.faces)*3)
        self.assertFalse(r.report['automatic_discovery_supported'])
    def test_upward_top_coverage_failure_is_explicit(self):
        # This source covers 99.9969%, not 100%, of the finite footprint.
        with self.assertRaisesRegex(ValueError,'covers'):
            reviewed_section_with_top(self.source,self.ids,self.up,top_settings=TopClosureSettings(minimum_coverage=1.))
    def test_source_identity_change_rejected(self):
        other=MeshData(self.source.vertices+1,self.source.faces)
        with self.assertRaisesRegex(ValueError,'identity'):close_reviewed_header(self.result,other)
    def test_closure_is_idempotent(self):
        r=close_reviewed_header(self.result,self.source)
        np.testing.assert_array_equal(r.mesh.triangles,self.result.mesh.triangles)
        self.assertEqual(len(r.mesh.faces),76)
    def test_rigid_transform_and_scale_equivariance(self):
        c=np.cos(.47);s=np.sin(.47);rot=np.array([[c,0,s],[0,1,0],[-s,0,c]])@np.array([[1,0,0],[0,c,-s],[0,s,c]])
        for scale,R,shift in [(1.,rot,np.array([15.3,8.4,-11.7])),(2.,np.eye(3),np.zeros(3))]:
            with self.subTest(scale=scale):
                source=MeshData((self.source.vertices*scale)@R.T+shift,self.source.faces)
                result=reviewed_section_with_top(source,self.ids,self.up@R.T,
                    SectionSettings(tolerance=.02*scale,minimum_top_area=.1*scale**2),TopClosureSettings(level_tolerance=.02*scale))
                self.assertEqual(len(result.mesh.faces),76)
                target=(self.result.mesh.triangles*scale)@R.T+shift
                err=max(cKDTree(result.mesh.triangles.reshape(-1,3)).query(target.reshape(-1,3))[0].max(),cKDTree(target.reshape(-1,3)).query(result.mesh.triangles.reshape(-1,3))[0].max())
                self.assertLess(err,1e-6*scale)  # Producer groups generated planes to 7 decimal places.
                self.assertGreater(result.report['top_validation']['minimum_actual_up_normal_dot'],1-1e-12)
