import unittest
import numpy as np
from structure_proxy.model import MeshData,StageResult,plain
from structure_proxy.analysis_adjacency import AnalysisAdjacency
from structure_proxy.channel_roles import ChannelRoles,analyze_with_channel_roles
from structure_proxy.patch_contact_graph import build_patch_contact_graph
from structure_proxy.receiver_overlap_audit import audit_receiver_overlap,contract_sha256
from structure_proxy.receiver_union import ReceiverUnionMode,assemble_new_receiver_union
from test_patch_bands import profile_mesh
from test_receiver_overlap_audit import scene,receiver


class ExtensionBoundaryRegressionTests(unittest.TestCase):
    def test_right_receiver_own_host_offset_is_not_left_frame_offset(self):
        d=scene();a=receiver(d,0,2,[0,1]);b=receiver(d,1,3,[0,1]);q=plain(b.report);q['frame']['origin']=[0,0,100];b=StageResult(b.mesh,q)
        c=audit_receiver_overlap(d,a,b)
        self.assertFalse(c['geometry_union_eligible'])
        self.assertAlmostEqual(c['receiver_own_frame_checks'][1]['maximum_absolute_offset_from_host'],99.8)
        with self.assertRaisesRegex(ValueError,'ineligible'):assemble_new_receiver_union(d,a,b,mode=ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION,contract=c,expected_contract_sha256=contract_sha256(c))
    def test_distinct_valid_host_origins_are_checked_independently(self):
        d=scene();a=receiver(d,0,2,[0,1]);b=receiver(d,1,3,[0,1]);q=plain(b.report);q['frame']['origin']=[7,8,-.1];b=StageResult(b.mesh,q)
        c=audit_receiver_overlap(d,a,b);self.assertTrue(c['geometry_union_eligible'])
        r=assemble_new_receiver_union(d,a,b,mode=ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION,contract=c,expected_contract_sha256=contract_sha256(c))
        proof=r.report['finite_union_proof']['per_receiver_full_source_proof']
        self.assertAlmostEqual(proof[0]['input_offset_in_own_host_frame'],.2);self.assertAlmostEqual(proof[1]['input_offset_in_own_host_frame'],.3)
        self.assertAlmostEqual(proof[1]['maximum_qualified_source_to_receiver_distance'],.1)
    def test_right_declared_normal_must_match_actual_world_receiver(self):
        d=scene();a=receiver(d,0,2,[0,1]);b=receiver(d,1,3,[0,1]);q=plain(b.report);q['frame']['host_normal']=[0,0,-1];b=StageResult(b.mesh,q)
        c=audit_receiver_overlap(d,a,b);self.assertFalse(c['geometry_union_eligible']);self.assertFalse(c['receiver_own_frame_checks'][1]['same_oriented_planar_geometry'])
    def test_right_rotated_host_frame_cannot_hide_nonplanarity(self):
        d=scene();a=receiver(d,0,2,[0,1]);b=receiver(d,1,3,[0,1]);q=plain(b.report);q['frame']['host_normal']=[.1,0,1];b=StageResult(b.mesh,q)
        self.assertFalse(audit_receiver_overlap(d,a,b)['geometry_union_eligible'])
    def test_forged_matching_digest_nonmatching_halfedge_bridge_rejected(self):
        m=profile_mesh([(0,0),(.1,0),(.2,0),(.2,.3)]);fake=AnalysisAdjacency(m.digest(),((0,0,2,0),),{'forged':True})
        with self.assertRaisesRegex(ValueError,'unverified'):build_patch_contact_graph(m,planar_analysis=fake)
    def test_geometrically_real_bridge_cannot_cross_material_seam(self):
        a=profile_mesh([(0,0),(.1,0),(.2,0),(.2,.3)]);m=MeshData(a.vertices,a.faces,materials=np.array([0,0,1,1,1,1]));fake=AnalysisAdjacency(m.digest(),((1,1,2,0),),{})
        with self.assertRaisesRegex(ValueError,'unverified'):build_patch_contact_graph(m,planar_analysis=fake)
    def test_geometrically_real_bridge_cannot_cross_uv_seam(self):
        a=profile_mesh([(0,0),(.1,0),(.2,0)]);uv=np.zeros((4,3,2));uv[2:]=1;m=MeshData(a.vertices,a.faces,corner_attributes={'uv':uv});fake=AnalysisAdjacency(m.digest(),((1,1,2,0),),{})
        with self.assertRaisesRegex(ValueError,'unverified'):build_patch_contact_graph(m,planar_analysis=fake)
    def test_cached_analysis_under_weaker_channel_roles_is_revalidated(self):
        a=profile_mesh([(0,0),(.1,0),(.2,0)]);m=MeshData(a.vertices,a.faces,vertex_attributes={'semantic':np.array([0,0,0,0,1,1,1,1])})
        weak=analyze_with_channel_roles(m,ChannelRoles(provenance_vertex_fields=('semantic',)));self.assertTrue(weak.links)
        with self.assertRaisesRegex(ValueError,'unverified'):build_patch_contact_graph(m,planar_analysis=weak,channel_roles=ChannelRoles())
    def test_honest_cached_analysis_remains_usable_after_revalidation(self):
        m=profile_mesh([(0,0),(.1,0),(.2,0)]);cached=analyze_with_channel_roles(m);expected=build_patch_contact_graph(m);actual=build_patch_contact_graph(m,planar_analysis=cached)
        self.assertEqual(actual.nodes,expected.nodes);self.assertEqual(actual.contacts,expected.contacts)
        self.assertTrue(actual.report['supplied_planar_analysis_revalidated'])
