import unittest
from fractions import Fraction as Q
import numpy as np
from structure_proxy.model import MeshData
from structure_proxy.profile_contacts import verify_source_contacts,protected_profile_knots,verify_profile_contacts,scan_profile_exterior,audit_profile_self_intersections
from structure_proxy.profile_predicates import vec


def donor():
    v=np.array([[0,0,0],[2,0,0],[0,2,0],[.5,.5,-1],[.5,.5,1],[1,.5,0]],float)
    return MeshData(v,np.array([[0,1,2],[3,4,5]]),lineage=((100,),(200,)))


def contact():return dict(body_source_face=100,outside_source_face=200,endpoints=[[Q(1,2),Q(1,2),Q(0)],[Q(1),Q(1,2),Q(0)]])


def mesh():
    d=donor();return dict(vertices=d.vertices[:3],faces=np.array([[0,1,2]]),source_face_ids=np.array([100]),face_sources=[[100]])


class ProfileContactTests(unittest.TestCase):
    def test_rational_values_do_not_roundtrip_through_float(self):
        self.assertEqual(vec([Q(1,3),0,0])[0],Q(1,3))
    def test_exact_original_and_candidate_finite_contact(self):
        r=verify_source_contacts(donor(),[100],[contact()],origin=[0,0,0]);self.assertTrue(r['passed']);self.assertEqual(r['finite_segments'],1)
        p=verify_profile_contacts(mesh(),[contact()],origin=[0,0,0]);self.assertTrue(p['passed']);self.assertEqual(p['endpoints_preserved'],2)
        self.assertEqual(protected_profile_knots(mesh(),[contact()]),{0,1,2})
    def test_moved_contact_endpoint_is_not_authorized(self):
        q=contact();q['endpoints'][1][2]=Q(1,100)
        with self.assertRaisesRegex(ValueError,'[Ff]inite'):verify_source_contacts(donor(),[100],[q],origin=[0,0,0])
    def test_wrong_body_or_outside_face_binding_is_rejected(self):
        q=contact();q['outside_source_face']=999
        with self.assertRaises(ValueError):verify_source_contacts(donor(),[100],[q],origin=[0,0,0])
        with self.assertRaises(ValueError):verify_source_contacts(donor(),[200],[contact()],origin=[0,0,0])
    def test_collapsed_segment_is_not_positive_length_contact(self):
        q=contact();q['endpoints'][1]=q['endpoints'][0]
        with self.assertRaises(ValueError):verify_source_contacts(donor(),[100],[q],origin=[0,0,0])
    def test_changed_candidate_support_fails(self):
        m=mesh();m['vertices']=m['vertices']+np.array([0,0,.01]);r=verify_profile_contacts(m,[contact()],origin=[0,0,0]);self.assertFalse(r['passed'])
    def test_exterior_scan_verifies_existing_contact(self):
        r=scan_profile_exterior(donor(),[100],mesh(),[contact()],origin=[0,0,0]);self.assertTrue(r['passed']);self.assertEqual(r['contacts'],1)
    def test_exterior_scan_rejects_unlisted_contact(self):
        r=scan_profile_exterior(donor(),[100],mesh(),[],origin=[0,0,0]);self.assertFalse(r['passed']);self.assertEqual(r['new_or_changed_contact_count'],1)
    def test_exact_shared_edge_is_allowed_but_double_sheet_is_not(self):
        v=np.array([[0,0,0],[1,0,0],[1,1,0],[0,1,0]],float);m=dict(vertices=v,faces=np.array([[0,1,2],[0,2,3]]))
        self.assertTrue(audit_profile_self_intersections(m)['passed']);m['faces']=np.array([[0,1,2],[0,1,2]])
        self.assertFalse(audit_profile_self_intersections(m)['passed'])
