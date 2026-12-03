import unittest
import numpy as np
from structure_proxy import MeshData
from structure_proxy.patch_contact_graph import build_patch_contact_graph
from structure_proxy.band_recognizer import BandFrame,BandSettings,recognize_bands


def profile_mesh(profile,width=10.,x0=0.,material=0):
    vertices=[];faces=[]
    for a,b in zip(profile[:-1],profile[1:]):
        start=len(vertices);vertices.extend([[x0,a[0],a[1]],[x0+width,a[0],a[1]],[x0+width,b[0],b[1]],[x0,b[0],b[1]]])
        faces.extend([[start,start+1,start+2],[start,start+2,start+3]])
    return MeshData(np.array(vertices,float),np.array(faces),materials=np.full(len(faces),material))


def settings():
    return BandSettings(height_window=(-.01,.31),lateral_window=(0.,10.),depth_window=(-.01,.41),
                        interface_height=.05,minimum_common_span=8.,maximum_height=.35,maximum_depth=.5)

class PatchBandTests(unittest.TestCase):
    def recognize(self,source):
        return recognize_bands(source,build_patch_contact_graph(source),BandFrame([0,0,0],[0,1,0],[0,0,1]),settings())
    def test_clean_l_and_z_profiles_keep_separate_patch_nodes(self):
        for points in [[(0,0),(.2,0),(.2,.3)],[(0,0),(.1,0),(.1,.2),(.2,.2)]]:
            m=profile_mesh(points);before=m.digest();g=build_patch_contact_graph(m);r=self.recognize(m)
            self.assertEqual(len(g.nodes),len(points)-1);self.assertEqual(len(r['accepted_groups']),1)
            self.assertEqual(before,m.digest());self.assertFalse(g.report['topology_weld_performed'])
            self.assertAlmostEqual(r['accepted_groups'][0]['finite_common_span'],10.)
            self.assertAlmostEqual(r['accepted_groups'][0]['interface_coverage_fraction'],1.)
    def test_signed_dihedral_is_reported_not_flattened(self):
        g=build_patch_contact_graph(profile_mesh([(0,0),(.2,0),(.2,.3)]))
        self.assertEqual(len(g.contacts),1);self.assertAlmostEqual(abs(g.contacts[0]['signed_dihedral_radians']),np.pi/2)
        self.assertIn(g.contacts[0]['convexity'],('convex','concave'))
    def test_tiny_trim_post_and_unrelated_roof_rejected(self):
        for m in [profile_mesh([(0,0),(.2,0),(.2,.3)],width=.3),profile_mesh([(0,0),(2,0),(2,.3)]),profile_mesh([(0,10),(.2,10),(.2,10.3)])]:
            self.assertFalse(self.recognize(m)['accepted_groups'])
    def test_coincident_double_sheets_and_ambiguous_branch_rejected(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)]);v=np.vstack([a.vertices,a.vertices]);f=np.vstack([a.faces,a.faces+len(a.vertices)])
        m=MeshData(v,f,materials=np.zeros(len(f),int));g=build_patch_contact_graph(m)
        self.assertFalse(self.recognize(m)['accepted_groups']);self.assertGreater(len(g.report['rejected_contacts']),0)
        extra=profile_mesh([(.2,0),(.2,-.3)]);m=MeshData(np.vstack([a.vertices,extra.vertices]),np.vstack([a.faces,extra.faces+len(a.vertices)]))
        self.assertFalse(self.recognize(m)['accepted_groups'])
    def test_opposite_winding_and_material_or_uv_seam_rejected(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)])
        f=a.faces.copy();f[2:]=f[2:,::-1]
        self.assertFalse(self.recognize(MeshData(a.vertices,f))['accepted_groups'])
        self.assertFalse(self.recognize(MeshData(a.vertices,a.faces,materials=np.array([0,0,1,1])))['accepted_groups'])
        uv=np.zeros((4,3,2));uv[2:]=1
        self.assertFalse(self.recognize(MeshData(a.vertices,a.faces,corner_attributes={'uv':uv}))['accepted_groups'])
    def test_lateral_gap_is_not_bridged(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)],width=4.);b=profile_mesh([(0,0),(.2,0),(.2,.3)],width=4.,x0=6.)
        m=MeshData(np.vstack([a.vertices,b.vertices]),np.vstack([a.faces,b.faces+len(a.vertices)]))
        r=self.recognize(m);self.assertFalse(r['accepted_groups'])
        self.assertTrue(any('common span' in str(q['rejected_gates']) for q in r['rejected_groups']))
    def test_missing_finite_interface_support_rejected(self):
        m=profile_mesh([(.1,0),(.2,0),(.2,.3)]);self.assertFalse(self.recognize(m)['accepted_groups'])
    def test_rigid_transform_and_owner_metadata_do_not_change_recognition(self):
        m=profile_mesh([(0,0),(.1,0),(.1,.2),(.2,.2)]);base=self.recognize(m)
        Q,_=np.linalg.qr(np.array([[.2,.5,.7],[.8,-.2,.3],[.4,.3,-.9]]));Q[:,0]*=np.linalg.det(Q);shift=np.array([12.,-7.,3.])
        t=MeshData(m.vertices@Q.T+shift,m.faces,materials=m.materials,provenance={'owner_ids':[999,999]})
        r=recognize_bands(t,build_patch_contact_graph(t),BandFrame(shift,Q@np.array([0,1,0]),Q@np.array([0,0,1])),settings())
        self.assertEqual(len(r['accepted_groups']),len(base['accepted_groups']))
        self.assertAlmostEqual(r['accepted_groups'][0]['finite_common_span'],10.)
    def test_source_identity_and_subset_remain_explicit(self):
        m=profile_mesh([(0,0),(.2,0),(.2,.3)]);g=build_patch_contact_graph(m,face_ids=[0,1])
        self.assertEqual(len(g.nodes),1);self.assertEqual(g.report['selected_source_faces'],(0,1))
        with self.assertRaises(ValueError):recognize_bands(MeshData(m.vertices+1,m.faces),g,BandFrame([0,0,0],[0,1,0],[0,0,1]),settings())

    def test_physical_contact_survives_known_seam_as_data(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)]);m=MeshData(a.vertices,a.faces,materials=np.array([0,0,1,1]))
        g=build_patch_contact_graph(m);self.assertEqual(len(g.contacts),1)
        self.assertEqual(g.contacts[0]['channel_status']['seam_status'],'discontinuous')
        self.assertFalse(self.recognize(m)['accepted_groups'])
    def test_coplanar_seam_is_contact_not_planar_bridge(self):
        a=profile_mesh([(0,0),(.1,0),(.2,0)]);m=MeshData(a.vertices,a.faces,materials=np.array([0,0,1,1]));g=build_patch_contact_graph(m)
        self.assertEqual(len(g.nodes),2);self.assertEqual(len(g.contacts),1)
        self.assertEqual(g.contacts[0]['support_kind'],'coplanar-contact-not-a-chart-bridge')
    def test_known_seam_cannot_truncate_z_into_false_l_acceptance(self):
        a=profile_mesh([(0,0),(.1,0),(.1,.2),(.2,.2)]);m=MeshData(a.vertices,a.faces,materials=np.array([0,0,0,0,1,1]))
        self.assertFalse(self.recognize(m)['accepted_groups'])

    def test_exact_lateral_core_can_omit_unsupported_end_corner(self):
        from dataclasses import replace
        a=profile_mesh([(0,0),(.2,0),(.2,-.3)]);v=a.vertices.copy();v[6,0]=9.7;m=MeshData(v,a.faces)
        frame=BandFrame([0,0,0],[0,1,0],[0,0,1]);cfg=replace(settings(),depth_window=(-.31,.01))
        self.assertFalse(recognize_bands(m,build_patch_contact_graph(m),frame,cfg)['accepted_groups'])
        result=recognize_bands(m,build_patch_contact_graph(m),frame,replace(cfg,allow_restricted_lateral_core=True))
        self.assertEqual(len(result['accepted_groups']),1);group=result['accepted_groups'][0]
        self.assertAlmostEqual(group['finite_common_span'],9.7)
        self.assertTrue(all(q['unsupported_area']<1e-10 for q in group['finite_source_coverage']))
    def test_restricted_core_cannot_bridge_a_source_hole(self):
        from dataclasses import replace
        from shapely.geometry import Polygon
        from shapely import constrained_delaunay_triangles
        a=profile_mesh([(0,0),(.2,0)]);vertices=a.vertices.tolist();faces=a.faces.tolist();lookup={}
        domain=Polygon([(0,0),(10,0),(10,-.3),(0,-.3)],holes=[[(4,-.1),(6,-.1),(6,-.2),(4,-.2)]])
        for triangle in constrained_delaunay_triangles(domain).geoms:
            face=[]
            for x,z in list(triangle.exterior.coords)[:3]:
                if (x,z)not in lookup:lookup[x,z]=len(vertices);vertices.append([x,.2,z])
                face.append(lookup[x,z])
            xyz=np.array(vertices)[face]
            if np.cross(xyz[1]-xyz[0],xyz[2]-xyz[0])[1]<0:face.reverse()
            faces.append(face)
        m=MeshData(np.array(vertices),np.array(faces));cfg=replace(settings(),depth_window=(-.31,.01),allow_restricted_lateral_core=True)
        result=recognize_bands(m,build_patch_contact_graph(m),BandFrame([0,0,0],[0,1,0],[0,0,1]),cfg)
        self.assertFalse(result['accepted_groups'])
        self.assertTrue(any('discontinuous' in str(q['rejected_gates'])for q in result['rejected_groups']))

    def test_partial_only_edge_overlap_is_not_fabricated_as_full_contact(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)]);v=a.vertices.copy();v[4:,0]=np.where(v[4:,0]==0,2.,8.)
        m=MeshData(v,a.faces);g=build_patch_contact_graph(m)
        self.assertEqual(len(g.contacts),0);self.assertFalse(self.recognize(m)['accepted_groups'])
    def test_real_capture_keeps_seam_contacts_but_no_strict_band(self):
        import json
        from pathlib import Path
        from structure_proxy.io import load_mesh
        from structure_proxy.channel_roles import ChannelRoles,analyze_with_channel_roles
        p=Path(__file__).parent/'fixtures';m=load_mesh(p/'source-with-seams-v2.npz',expected_sha256='baf3464bc353ad1a8a6143ed9d73df6a84539bf27c876ca123ffd96826d6a60c')
        roles=ChannelRoles(provenance_vertex_fields=('owner_ids','uv0_present','uv0_final','uv2_present','uv2_final','normal_imported','normal_recalculated'),required_corner_channels=('uv','uv2','corner_normals'),presence_masks=(('uv','uv0_present'),('uv2','uv2_present'),('corner_normals','normal_imported')),require_materials=True)
        planar=analyze_with_channel_roles(m,roles);regions=json.loads((p/'cornice-analysis-regions.json').read_text())['regions']
        for region,counts in zip(regions,[(188,270,220),(133,174,132),(128,169,132)]):
            with self.subTest(region=region['id']):
                g=build_patch_contact_graph(m,face_ids=region['source_faces'],planar_analysis=planar,channel_roles=roles)
                self.assertEqual((len(g.nodes),len(g.contacts),sum(q['channel_status']['seam_status']=='discontinuous' for q in g.contacts)),counts)
                r=recognize_bands(m,g,BandFrame(**region['frame']),BandSettings(**region['settings']))
                self.assertFalse(r['accepted_groups'])
