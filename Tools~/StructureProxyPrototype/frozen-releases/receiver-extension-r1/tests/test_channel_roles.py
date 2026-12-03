import unittest
import numpy as np
from structure_proxy import MeshData
from structure_proxy.channel_roles import ChannelRoles,analyze_with_channel_roles
from structure_proxy.patch_contact_graph import build_patch_contact_graph
from test_patch_bands import profile_mesh

class ChannelRoleTests(unittest.TestCase):
    def test_missing_uv2_is_unknown_not_zero_equality(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)]);m=MeshData(a.vertices,a.faces,corner_attributes={'uv2':np.zeros((4,3,2))},vertex_attributes={'present':np.zeros(8,dtype=np.uint8)})
        roles=ChannelRoles(provenance_vertex_fields=('present',),required_corner_channels=('uv2',),presence_masks=(('uv2','present'),))
        graph=build_patch_contact_graph(m,channel_roles=roles)
        self.assertGreater(len(graph.contacts),0)
        self.assertTrue(any(q['channel_status']['seam_status']=='unknown' for q in graph.contacts))
    def test_owner_labels_are_only_ignored_when_declared_provenance(self):
        a=profile_mesh([(0,0),(.1,0),(.2,0)]);m=MeshData(a.vertices,a.faces,vertex_attributes={'owner':np.array([0]*4+[99]*4)})
        self.assertEqual(len(analyze_with_channel_roles(m,ChannelRoles()).links),0)
        r=analyze_with_channel_roles(m,ChannelRoles(provenance_vertex_fields=('owner',)))
        self.assertEqual(len(r.links),1);self.assertEqual(r.source_content_sha256,m.digest())
    def test_required_missing_material_is_unknown_barrier(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)]);m=MeshData(a.vertices,a.faces)
        g=build_patch_contact_graph(m,channel_roles=ChannelRoles(require_materials=True))
        self.assertEqual(g.contacts[0]['channel_status']['seam_status'],'unknown')

    def test_real_capture_owner_renumber_does_not_change_semantic_graph(self):
        from pathlib import Path
        from structure_proxy.io import load_mesh,sha256
        from structure_proxy.model import plain
        p=Path(__file__).parent/'fixtures'/'source-with-seams-v2.npz'
        source=load_mesh(p,expected_sha256='baf3464bc353ad1a8a6143ed9d73df6a84539bf27c876ca123ffd96826d6a60c')
        fields=('owner_ids','uv0_present','uv0_final','uv2_present','uv2_final','normal_imported','normal_recalculated')
        roles=ChannelRoles(provenance_vertex_fields=fields,required_corner_channels=('uv','uv2','corner_normals'),presence_masks=(('uv','uv0_present'),('uv2','uv2_present'),('corner_normals','normal_imported')),require_materials=True)
        attrs=dict(source.vertex_attributes);attrs['owner_ids']=np.zeros_like(attrs['owner_ids']);labels=dict(source.face_labels);labels['owner_ids']=np.zeros_like(labels['owner_ids'])
        changed=MeshData(source.vertices,source.faces,source.origin,source.materials,source.corner_attributes,attrs,source.face_attributes,source.provenance,source.lineage,labels)
        first=analyze_with_channel_roles(source,roles);second=analyze_with_channel_roles(changed,roles)
        self.assertEqual(first.links,second.links);self.assertEqual(len(first.links),78)
        np.testing.assert_array_equal(source.vertices,changed.vertices);np.testing.assert_array_equal(source.faces,changed.faces)
