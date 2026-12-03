import json
import tempfile
import unittest
from pathlib import Path
import numpy as np
from structure_proxy import MeshData, CleanupSettings, NetworkSettings, cleanup_mesh, network_mesh, generate
from structure_proxy.io import load_mesh, write_snapshot, sha256
from test_planar_network import grid, two_planes

class ApiTests(unittest.TestCase):
    def test_input_arrays_are_copied_and_immutable(self):
        v,f=grid(); mesh=MeshData(v,f); v[:]=8
        self.assertNotEqual(mesh.vertices[0,0],8)
        with self.assertRaises(ValueError): mesh.vertices[0,0]=1
        with self.assertRaises(ValueError): mesh.vertices.setflags(write=True)
    def test_fractional_indices_are_rejected(self):
        v,f=grid()
        with self.assertRaises(ValueError): MeshData(v,f.astype(float)+.25)
    def test_cleanup_preserves_all_supplied_attributes(self):
        v,f=grid();mesh=MeshData(v,f,vertex_attributes={'uv':v[:,:2]},face_attributes={'category':np.ones(len(f))})
        result=cleanup_mesh(mesh);self.assertEqual(len(result.mesh.faces),2)
        np.testing.assert_allclose(result.mesh.vertex_attributes['uv'][result.mesh.faces],result.mesh.vertices[result.mesh.faces][...,:2])
        np.testing.assert_array_equal(result.mesh.face_attributes['category'],np.ones(2))
        self.assertEqual(len(mesh.faces),8)
    def test_face_attribute_seam_is_a_constraint(self):
        v,f=grid();m=MeshData(v,f,face_attributes={'category':np.arange(len(f))})
        self.assertEqual(len(cleanup_mesh(m).mesh.faces),len(f))
    def test_bounded_requires_support_and_explicit_protection(self):
        v,f=two_planes();m=MeshData(v,f)
        with self.assertRaises(ValueError): network_mesh(m,NetworkSettings(mode='bounded'))
    def test_settings_limits(self):
        for value in [-1, float('nan'), float('inf')]:
            with self.assertRaises(ValueError): CleanupSettings(plane_tolerance=value)
        with self.assertRaises(ValueError): NetworkSettings(displacement_limit=.001)
    def test_snapshot_hash_roundtrip_and_no_overwrite(self):
        v,f=grid();r=cleanup_mesh(MeshData(v,f,origin=[4,5,6],corner_attributes={'uv':v[f][...,:2]}))
        with tempfile.TemporaryDirectory() as d:
            out=Path(d)/'one.npz';write_snapshot(r,out)
            again=load_mesh(out,expected_sha256=sha256(out));self.assertEqual(again.digest(),r.mesh.digest())
            with self.assertRaises(FileExistsError):write_snapshot(r,out)
            with self.assertRaises(ValueError):load_mesh(out,expected_sha256='0'*64)
    def test_generate_rejects_unsupported_automation(self):
        with self.assertRaises(NotImplementedError):generate(None)
    def test_cleanup_reproducible(self):
        v,f=grid();m=MeshData(v,f);a=cleanup_mesh(m);b=cleanup_mesh(m)
        self.assertEqual(a.mesh.digest(),b.mesh.digest());self.assertEqual(a.report,b.report)

    def test_unknown_channels_and_inconsistent_world_triangles_rejected(self):
        v,f=grid()
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/'unknown.npz';np.savez(p,vertices=v,faces=f,unknown=np.zeros(1))
            with self.assertRaisesRegex(ValueError,'Unknown'):load_mesh(p,expected_sha256=sha256(p))
            p=Path(d)/'wrong.npz';np.savez(p,vertices=v,faces=f,triangles=v[f]+1)
            with self.assertRaisesRegex(ValueError,'disagree'):load_mesh(p,expected_sha256=sha256(p))
    def test_plane_provenance_labels_are_not_material_seams(self):
        v,f=grid();m=MeshData(v,f,face_labels={'planes':np.arange(len(f))})
        r=cleanup_mesh(m);self.assertEqual(len(r.mesh.faces),2)
        np.testing.assert_array_equal(r.mesh.face_labels['planes'],[-1,-1])
        self.assertEqual(set(r.mesh.lineage[0]),set(range(len(f))))
    def test_snapshot_reserves_existing_companion_without_overwrite(self):
        v,f=grid();r=cleanup_mesh(MeshData(v,f))
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/'x.npz';p.with_suffix('.json').write_text('keep')
            with self.assertRaises(FileExistsError):write_snapshot(r,p)
            self.assertEqual(p.with_suffix('.json').read_text(),'keep');self.assertFalse(p.exists())
    def test_input_hash_rechecked_before_output(self):
        v,f=grid();r=cleanup_mesh(MeshData(v,f))
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/'input';p.write_text('old');h=sha256(p);p.write_text('new');out=Path(d)/'x.npz'
            with self.assertRaises(ValueError):write_snapshot(r,out,inputs=[(p,h)])
            self.assertFalse(out.exists())

    def test_protected_vertices_cannot_be_changed_by_pre_cleanup_weld(self):
        v,f=grid();m=MeshData(v,f);before=m.digest()
        with self.assertRaisesRegex(NotImplementedError,'protected'):
            cleanup_mesh(m,CleanupSettings(weld_tolerance=0),protected_vertices=[0])
        self.assertEqual(before,m.digest())
