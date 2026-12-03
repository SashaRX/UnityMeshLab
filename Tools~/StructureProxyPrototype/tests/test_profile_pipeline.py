import unittest
import numpy as np
from structure_proxy.model import MeshData
from structure_proxy.profile_pipeline import build_profile_candidate


def shape():
    n=6;v=[]
    for z,r in [(0.,1.),(.4,1.),(.4,1.2),(1.,1.2)]:
        v.extend([[r*np.cos(2*np.pi*i/n),r*np.sin(2*np.pi*i/n),z]for i in range(n)])
    f=[]
    for j in range(3):
        for i in range(n):
            a=j*n+i;b=j*n+(i+1)%n;c=(j+1)*n+(i+1)%n;d=(j+1)*n+i;f.extend([[a,b,c],[a,c,d]])
    return MeshData(np.array(v),np.array(f),materials=np.zeros(len(f),int),corner_attributes={'uv':np.arange(len(f)*6).reshape(len(f),3,2)/100},lineage=tuple((100+i,)for i in range(len(f))))


def contract(d,full=None):
    full=full or d
    return dict(schema='structure-proxy.profile-component.v1',mode='new-geometry-profile',donor_content_sha256=d.digest(),full_source_content_sha256=full.digest(),component_source_face_ids=[q[0]for q in d.lineage],axis=[0,0,1],radial_hint=[1,0,0],level_tolerance=1e-7,geometry_tolerance=1e-10,contact_origin=[0,0,0],finite_contacts=[],ledge_policy='protect-all-ledge-knots')


class ProfilePipelineTests(unittest.TestCase):
    def test_second_shape_zero_control_preserves_open_ledge_and_immutable_channels(self):
        d=shape();before=d.digest();r=build_profile_candidate(d,d,contract(d),shape_budget_m=0,normal_limit_degrees=75)
        self.assertEqual(before,d.digest());self.assertEqual(len(r.mesh.faces),len(d.faces));self.assertTrue(r.report['passed_geometric_contact_gates']);self.assertFalse(r.report['bake_validated'])
        self.assertEqual(r.report['extraction']['same_level_band_count'],1);self.assertEqual(r.report['output_topology']['boundary_loop_lengths'],(6,6));self.assertFalse(r.mesh.corner_attributes)
    def test_unbound_source_contract_is_rejected(self):
        d=shape();c=contract(d);c['donor_content_sha256']='0'*64
        with self.assertRaisesRegex(ValueError,'identity'):build_profile_candidate(d,d,c,shape_budget_m=0,normal_limit_degrees=75)
    def test_legacy_ring_ids_are_not_an_input_contract(self):
        d=shape();c=contract(d);c['source_rings']=[1,2]
        with self.assertRaisesRegex(ValueError,'Unknown'):build_profile_candidate(d,d,c,shape_budget_m=0,normal_limit_degrees=75)
    def test_strict_attribute_simplification_cannot_select_new_profile(self):
        d=shape();c=contract(d);c['mode']='strict-attribute-preserving'
        with self.assertRaisesRegex(ValueError,'mode'):build_profile_candidate(d,d,c,shape_budget_m=0,normal_limit_degrees=75)
    def test_complete_exterior_scan_rejects_unlisted_contact(self):
        d=shape();v=np.vstack([d.vertices,[[0,0,.2],[2,0,.2],[0,2,.2]]]);f=np.vstack([d.faces,[[len(d.vertices),len(d.vertices)+1,len(d.vertices)+2]]]);full=MeshData(v,f,lineage=d.lineage+((999,),))
        with self.assertRaisesRegex(ValueError,'reference.*contact'):build_profile_candidate(d,full,contract(d,full),shape_budget_m=0,normal_limit_degrees=75)
    def test_component_row_provenance_must_match_full_source_exactly(self):
        d=shape();full=MeshData(d.vertices+np.array([0,0,.01]),d.faces,lineage=d.lineage)
        with self.assertRaisesRegex(ValueError,'literal'):build_profile_candidate(d,full,contract(d,full),shape_budget_m=0,normal_limit_degrees=75)
