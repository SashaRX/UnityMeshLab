import unittest
from pathlib import Path
import numpy as np
from structure_proxy.planar_network import process,conform,simplify_network,c,interval_candidates
from structure_proxy.source_support import SourceSurfaceSupport


def approved(rec,v,f):return {'supported':True,'kind':'test fixture source-supported sheet contract'}

def grid(nx=2,ny=2):
 v=np.array([(x/nx,y/ny,0) for y in range(ny+1) for x in range(nx+1)],float);f=[]
 for y in range(ny):
  for x in range(nx):
   a=y*(nx+1)+x;b=a+1;cc=a+nx+1;d=cc+1;f.extend([[a,b,d],[a,d,cc]])
 return v,np.array(f)

def two_planes():
 # Two aligned 2x1 strips; their shared edge has an artificial midpoint.
 v,f=grid(2,1);v[:,0]*=2
 w=v.copy();w[:,2]=w[:,1];w[:,1]=0
 return np.vstack([v,w]),np.vstack([f,f[:,::-1]+len(v)])

class NetworkTests(unittest.TestCase):
 def test_grid_removes_real_planar_interior_edges(self):
  v,f=grid();r=process(v,f);self.assertEqual(len(r.faces),2);self.assertEqual(r.report['triangles_removed_net'],6)
 def test_two_orthogonal_planes_share_contracted_chain(self):
  v,f=two_planes();r=process(v,f,contact_support=approved)
  self.assertEqual(len(r.faces),4);self.assertGreaterEqual(r.report['conformance']['accepted_vertex_merges'],3)
  self.assertEqual(r.report['after']['edge_components'],1);self.assertEqual(r.report['after']['nonmanifold_edges'],0)
  self.assertTrue(any(len(x['incident_patches'])==2 for x in r.report['simplification']['removed_collinear_vertices']))
 def test_no_source_evidence_cannot_bridge_islands(self):
  v,f=two_planes();r=process(v,f);self.assertEqual(r.report['after']['edge_components'],2)
  self.assertEqual(r.report['conformance']['accepted_vertex_merges'],0)
 def test_positive_length_partial_contact_conforms_t(self):
  v=np.array([[0,0,0],[2,0,0],[2,1,0],[0,1,0],[1,0,0],[1,0,1],[2,0,1],[2,0,0]],float)
  f=np.array([[0,1,2],[0,2,3],[4,5,6],[4,6,7]])
  r=process(v,f,contact_support=approved);self.assertEqual(len(r.faces),5)
  self.assertEqual(r.report['after']['edge_components'],1);self.assertIn(4,r.faces)
  self.assertEqual(r.report['conformance']['conformance_added_triangles'],1)
 def test_point_touch_never_creates_edge_bridge(self):
  v,f=grid(1,1);v=np.vstack([v,v+[1,1,0]]);f=np.vstack([f,f+4]);r=process(v,f,contact_support=approved)
  self.assertEqual(r.report['after']['edge_components'],2);self.assertEqual(r.report['conformance']['accepted_vertex_merges'],0)
 def test_nearby_parallel_layers_stay_separate(self):
  v,f=grid();v=np.vstack([v,v+[0,0,1e-7]]);f=np.vstack([f,f+9]);r=process(v,f,contact_support=approved)
  self.assertEqual(r.report['after']['edge_components'],2);self.assertEqual(len(r.faces),4)
 def test_exact_double_sheets_are_not_merged(self):
  v,f=grid(1,1);v=np.vstack([v,v]);f=np.vstack([f,f+4]);r=process(v,f,contact_support=approved)
  self.assertEqual(len(r.faces),4);self.assertEqual(r.report['conformance']['accepted_vertex_merges'],0)
  self.assertTrue(any('double' in x['reject'] for x in r.report['conformance']['rejected_contacts']))
 def test_partial_coplanar_overlapping_sheets_are_not_merged(self):
  v,f=grid(1,1);v=np.vstack([v,v+[.5,0,0]]);f=np.vstack([f,f+4]);r=process(v,f,contact_support=approved)
  self.assertEqual(r.report['after']['edge_components'],2);self.assertAlmostEqual(c.geometry(r.vertices,r.faces)[1].sum(),2)
 def test_disjoint_collinear_edges_do_not_extend(self):
  v,f=grid(1,1);v=np.vstack([v,v+[2,0,0]]);f=np.vstack([f,f+4]);r=process(v,f,contact_support=approved)
  self.assertEqual(r.report['after']['edge_components'],2)
 def test_coplanar_adjacent_source_supported_sheets_merge(self):
  v,f=grid(1,1);v=np.vstack([v,v+[1,0,0]]);f=np.vstack([f,f+4]);r=process(v,f,contact_support=approved)
  self.assertEqual(len(r.faces),2);self.assertEqual(r.report['after']['edge_components'],1)
 def test_hole_is_preserved(self):
  v,f=grid(3,3);f=np.delete(f,[8,9],axis=0);r=process(v,f)
  self.assertEqual(len(r.faces),8);self.assertAlmostEqual(c.geometry(v,r.faces)[1].sum(),8/9)
  self.assertEqual(c.surface_signature(f),c.surface_signature(r.faces))
 def test_material_seam_forbids_weld(self):
  v,f=two_planes();m=np.r_[np.zeros(4,int),np.ones(4,int)];r=process(v,f,materials=m,contact_support=approved)
  self.assertEqual(r.report['conformance']['accepted_vertex_merges'],0);self.assertEqual(set(r.materials),{0,1})
 def test_uv_seam_forbids_weld(self):
  v,f=two_planes();uv=v[f][...,:2].copy();uv[4:]+=10;r=process(v,f,corner_attributes={'uv':uv},contact_support=approved)
  self.assertEqual(r.report['conformance']['accepted_vertex_merges'],0)
 def test_corner_normal_seam_forbids_weld(self):
  v,f=two_planes();n,_=c.geometry(v,f);attrs=np.repeat(n[:,None,:],3,axis=1);r=process(v,f,corner_attributes={'normal':attrs},contact_support=approved)
  self.assertEqual(r.report['conformance']['accepted_vertex_merges'],0)
 def test_affine_uv_preserved(self):
  v,f=grid();uv=v[f][...,:2];r=process(v,f,corner_attributes={'uv':uv});self.assertEqual(len(r.faces),2)
  np.testing.assert_allclose(r.corner_attributes['uv'],v[r.faces][...,:2])
 def test_nonaffine_uv_preserved_by_refusal(self):
  v,f=grid();uv=v[f][...,:2].copy();uv[f==4]+=.2;r=process(v,f,corner_attributes={'uv':uv});self.assertEqual(len(r.faces),8)
 def test_protected_collinear_vertex_remains(self):
  v,f=grid(2,1);r=simplify_network(v,f,protected_vertices=[1]);self.assertIn(1,r.faces)
 def test_nonmanifold_is_not_hidden(self):
  v,f=grid(1,1);f=np.vstack([f,f[0][::-1]]);r=process(v,f);self.assertEqual(len(r.faces),3)
 def test_raw_source_interval_evidence(self):
  v,f=two_planes();support=SourceSurfaceSupport(v,f,distance_tolerance=1e-10);r=process(v,f,contact_support=support)
  self.assertEqual(len(r.faces),4);self.assertEqual(r.report['after']['edge_components'],1)
 def test_raw_source_missing_incident_sheet_blocks_contact(self):
  v,f=two_planes();support=SourceSurfaceSupport(v,f[:4],distance_tolerance=1e-10);r=process(v,f,contact_support=support)
  self.assertEqual(r.report['after']['edge_components'],2)
 def test_open_rear_not_filled(self):
  v,f=two_planes();r=process(v,f,contact_support=approved)
  self.assertAlmostEqual(c.geometry(v,f)[1].sum(),c.geometry(v,r.faces)[1].sum());self.assertGreater(r.report['after']['boundary_edges'],0)
 def test_actual_fixture_shared_cornice_midpoints(self):
  path=Path(__file__).parent/'fixtures'/'office-r16.npz'
  z=np.load(path);r=process(z['vertices'],z['faces'],contact_support=approved)
  self.assertEqual(r.report['before']['triangles'],202);self.assertEqual(r.report['after']['triangles'],202)
  self.assertEqual(r.report['conformance']['accepted_vertex_merges'],9)
  self.assertEqual(len(r.report['simplification']['removed_collinear_vertices']),2)
  self.assertEqual(r.report['edges_removed_net'],10);self.assertEqual(r.report['after']['nonmanifold_edges'],0)
  np.testing.assert_array_equal(r.vertices,z['vertices'])

if __name__=='__main__':unittest.main(verbosity=2)
