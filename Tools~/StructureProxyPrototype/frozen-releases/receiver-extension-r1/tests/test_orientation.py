import unittest
import numpy as np
from structure_proxy import MeshData
from structure_proxy.source_support import SourceSurfaceSupport
from structure_proxy.orientation_audit import audit_source_orientation
from structure_proxy.surface_validation import validate_surface
from structure_proxy.connected_planar_cleanup import Result
from test_planar_network import two_planes,grid

class OrientationTests(unittest.TestCase):
    def test_raw_contact_refuses_reverse_winding(self):
        v,f=two_planes();oracle=SourceSurfaceSupport(v,f[:,::-1],distance_tolerance=1e-10)
        rec=dict(start=[0,0,0],end=[2,0,0],faces=[0,4])
        self.assertFalse(oracle(rec,v,f)['supported'])
    def test_oriented_audit_reports_reversed_source_not_success(self):
        v,f=grid(1,1);m=MeshData(v,f);source=MeshData(v,f[:,::-1]);r=audit_source_orientation(m,source)
        self.assertFalse(r.report['passed']);self.assertEqual(len(r.report['failed_faces']),2)
        self.assertEqual(r.report['faces'][0]['same_oriented_coverage'],0)
        self.assertAlmostEqual(r.report['faces'][0]['reverse_oriented_coverage'],1)
        with self.assertRaises(ValueError):audit_source_orientation(m,source,require_coverage=True)
    def test_oriented_audit_passes_same_winding(self):
        v,f=grid();m=MeshData(v,f);self.assertTrue(audit_source_orientation(m,m).report['passed'])
    def test_network_proof_does_not_accept_projection_of_flipped_faces(self):
        v,f=grid(1,1);result=Result(v,f[:,::-1],source_faces=[[0],[1]])
        with self.assertRaisesRegex(RuntimeError,'winding'):validate_surface(v,f,result)
