import json
import tempfile
import unittest
from dataclasses import replace
from pathlib import Path
import numpy as np
from structure_proxy import MeshData
from structure_proxy.bake_abstraction import AbstractionMode,ReceiverEnvelope,build_new_receivers,write_receiver_batch
from structure_proxy.band_recognizer import BandFrame,BandSettings
from structure_proxy.channel_roles import ChannelRoles
from structure_proxy.io import load_mesh,sha256
from test_patch_bands import profile_mesh,settings


def donor():
    a=profile_mesh([(0,0),(.2,0),(.2,.3)])
    normals=np.cross(a.vertices[a.faces[:,1]]-a.vertices[a.faces[:,0]],a.vertices[a.faces[:,2]]-a.vertices[a.faces[:,0]])
    normals/=np.linalg.norm(normals,axis=1)[:,None]
    # Deliberate chart seam: source must remain complete even when receiver is new.
    uv=np.zeros((len(a.faces),3,2));uv[2:]+=10
    return MeshData(a.vertices,a.faces,materials=a.materials,corner_attributes={'uv':uv,'corner_normals':np.repeat(normals[:,None,:],3,axis=1)})

class BakeAbstractionTests(unittest.TestCase):
    def build(self,source=None,mode=AbstractionMode.NEW_GEOMETRY_FOR_BAKE,budget=.16):
        return build_new_receivers(source or donor(),mode=mode,frame=BandFrame([0,0,0],[0,1,0],[0,0,1]),
          recognition_settings=replace(settings(),allow_restricted_lateral_core=True),
          envelope=ReceiverEnvelope(maximum_normal_departure=budget,maximum_offset_from_host=.2),
          donor_channel_roles=ChannelRoles(required_corner_channels=('uv','corner_normals'),require_materials=True))
    def test_strict_mode_cannot_silently_synthesize_new_receivers(self):
        with self.assertRaisesRegex(ValueError,'strict'):self.build(mode=AbstractionMode.STRICT_ATTRIBUTE_PRESERVING)
    def test_new_receiver_has_no_fabricated_uv_and_donor_is_immutable(self):
        m=donor();before=m.digest();r=self.build(m)
        self.assertEqual(len(r.receivers),1);self.assertIs(r.donor,m);self.assertEqual(m.digest(),before)
        receiver=r.receivers[0].mesh;self.assertEqual(len(receiver.faces),2)
        self.assertFalse(receiver.corner_attributes);self.assertFalse(receiver.vertex_attributes);self.assertIsNone(receiver.materials)
        self.assertTrue(r.report['required_unwrap_and_bake']);self.assertFalse(r.report['render_validated']);self.assertFalse(r.report['bake_validated'])
        self.assertFalse(r.report['source_seam_preserving_simplification'])
        self.assertGreater(r.report['retained_donor_seam_contacts'],0)
    def test_envelope_cap_is_enforced_without_fill_or_fallback(self):
        r=self.build(budget=.1);self.assertFalse(r.receivers)
        self.assertTrue(any('envelope' in q['reason']for q in r.report['rejected_receivers']))
    def test_receiver_has_100_percent_finite_projection_support(self):
        r=self.build();p=r.receivers[0].report['finite_support_proof']
        self.assertAlmostEqual(p['projected_receiver_coverage'],1.)
        self.assertLessEqual(p['maximum_source_to_receiver_distance'],.16)
        self.assertAlmostEqual(p['maximum_source_to_receiver_distance'],.15)
    def test_writer_preserves_full_donor_channels_and_refuses_overwrite(self):
        r=self.build()
        with tempfile.TemporaryDirectory() as d:
            dest=Path(d)/'new';write_receiver_batch(r,dest)
            restored=load_mesh(dest/'donor.npz',expected_sha256=sha256(dest/'donor.npz'))
            self.assertEqual(restored.digest(),r.donor.digest())
            np.testing.assert_array_equal(restored.corner_attributes['uv'],r.donor.corner_attributes['uv'])
            manifest=json.loads((dest/'contract.json').read_text());self.assertEqual(manifest['mode'],'new-geometry-for-bake')
            with self.assertRaises(FileExistsError):write_receiver_batch(r,dest)
    def test_unsupported_end_corner_is_not_filled_by_new_receiver(self):
        a=profile_mesh([(0,0),(.2,0),(.2,-.3)]);v=a.vertices.copy();v[6,0]=9.7
        m=MeshData(v,a.faces,materials=a.materials,corner_attributes={'uv':np.zeros((4,3,2)),'corner_normals':np.zeros((4,3,3))})
        result=build_new_receivers(m,mode=AbstractionMode.NEW_GEOMETRY_FOR_BAKE,frame=BandFrame([0,0,0],[0,1,0],[0,0,1]),recognition_settings=replace(settings(),depth_window=(-.31,.01),allow_restricted_lateral_core=True),envelope=ReceiverEnvelope(.16,.2),donor_channel_roles=ChannelRoles())
        self.assertEqual(len(result.receivers),1);self.assertLessEqual(result.receivers[0].mesh.triangles[:,:,0].max(),9.7+1e-10)

    def test_perpendicular_faces_remain_structural_not_qualified_donors(self):
        r=self.build();report=r.receivers[0].report;mapping=report['per_source_face_mapping']
        front=[q for q in mapping if q['source_face'] in (0,1)];fold=[q for q in mapping if q['source_face'] in (2,3)]
        self.assertTrue(all(q['geometric_projection_status']=='qualified' and q['bake_status']=='pending' for q in front))
        self.assertTrue(all(q['geometric_projection_status']=='rejected' and q['projected_area_degenerate'] for q in fold))
        self.assertTrue(all(abs(q['normal_angle_degrees']-90)<1e-8 for q in fold))
        self.assertEqual(set(report['required_structural_source_faces']),{2,3})
        self.assertTrue(r.report['structural_geometry_retention_required'])

    def test_required_unknown_uv2_fails_closed_in_new_mode(self):
        a=donor();attrs=dict(a.corner_attributes);attrs['uv2']=np.zeros((len(a.faces),3,2))
        m=MeshData(a.vertices,a.faces,materials=a.materials,corner_attributes=attrs,vertex_attributes={'has_uv2':np.zeros(len(a.vertices),dtype=np.uint8)})
        r=build_new_receivers(m,mode=AbstractionMode.NEW_GEOMETRY_FOR_BAKE,frame=BandFrame([0,0,0],[0,1,0],[0,0,1]),recognition_settings=replace(settings(),allow_restricted_lateral_core=True),envelope=ReceiverEnvelope(.16,.2),donor_channel_roles=ChannelRoles(provenance_vertex_fields=('has_uv2',),required_corner_channels=('uv2',),presence_masks=(('uv2','has_uv2'),)))
        self.assertFalse(r.receivers)
        self.assertTrue(any(q.get('unavailable_required_channels')for q in r.report['rejected_receivers']))
    def test_overlapping_receiver_proposals_remain_separate_and_flagged(self):
        a=profile_mesh([(0,0),(.2,0),(.2,.3)],x0=0);b=profile_mesh([(0,0),(.2,0),(.2,.3)],x0=9.9)
        m=MeshData(np.vstack([a.vertices,b.vertices]),np.vstack([a.faces,b.faces+len(a.vertices)]))
        r=build_new_receivers(m,mode=AbstractionMode.NEW_GEOMETRY_FOR_BAKE,frame=BandFrame([0,0,0],[0,1,0],[0,0,1]),recognition_settings=replace(settings(),lateral_window=(0,20),allow_restricted_lateral_core=True),envelope=ReceiverEnvelope(.16,.2))
        self.assertEqual(len(r.receivers),2);self.assertEqual(len(r.report['receiver_overlap_conflicts']),1)
        self.assertAlmostEqual(r.report['receiver_overlap_conflicts'][0]['projected_overlap_area'],.02)
        self.assertFalse(r.report['assembly_admitted'])

    def test_batch_manifest_binds_each_receiver_report(self):
        with tempfile.TemporaryDirectory() as d:
            dest=Path(d)/'new';manifest=write_receiver_batch(self.build(),dest)
            entry=manifest['receiver_snapshots'][0]
            self.assertIn('report_sha256',entry)
            self.assertEqual(entry['report_sha256'],sha256(dest/entry['report']))
