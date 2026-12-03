import unittest,numpy as np
from structure_proxy.bounded_contact import snap_numerical_contacts
from structure_proxy.planar_network import process,c
from test_planar_network import grid,approved

class BoundedTests(unittest.TestCase):
 def panels(self,gap=.000366):
  v,f=grid(1,1);return np.vstack([v,v+[1,0,gap]]),np.vstack([f,f+4])
 def test_adjacent_numerical_plane_offsets_merge(self):
  v,f=self.panels();vv,report=snap_numerical_contacts(v,f,contact_support=approved)
  self.assertIsNone(report['rollback']);self.assertLessEqual(report['max_displacement'],.0005)
  r=process(vv,f,contact_support=approved);self.assertEqual(len(r.faces),2)
  n,_=c.geometry(v,f);nn,_=c.geometry(vv,f);np.testing.assert_allclose(nn,n,atol=1e-10)
 def test_near_layer_double_not_welded(self):
  v,f=grid(1,1);v=np.vstack([v,v+[0,0,.0002]]);f=np.vstack([f,f[:,::-1]+4]);vv,r=snap_numerical_contacts(v,f,contact_support=approved)
  np.testing.assert_array_equal(vv,v);self.assertEqual(r['accepted_contacts'],[])
 def test_unbacked_numerical_gap_preserved(self):
  v,f=self.panels(.0001);vv,r=snap_numerical_contacts(v,f,contact_support=lambda *args:dict(supported=False))
  np.testing.assert_array_equal(vv,v)
 def test_point_only_near_contact_not_joined(self):
  v,f=grid(1,1);v=np.vstack([v,v+[1,1,.0001]]);f=np.vstack([f,f+4]);vv,r=snap_numerical_contacts(v,f,contact_support=approved)
  np.testing.assert_array_equal(vv,v)
 def test_intentional_45mm_gap_is_outside_cap(self):
  v,f=self.panels(.045);vv,r=snap_numerical_contacts(v,f,contact_support=approved);np.testing.assert_array_equal(vv,v)
 def test_material_boundary_preserved(self):
  v,f=self.panels();vv,r=snap_numerical_contacts(v,f,contact_support=approved,materials=np.array([0,0,1,1]));np.testing.assert_array_equal(vv,v)
 def test_uv_boundary_preserved(self):
  v,f=self.panels();uv=v[f][...,:2].copy();uv[2:]+=10;vv,r=snap_numerical_contacts(v,f,contact_support=approved,corner_attributes={'uv':uv});np.testing.assert_array_equal(vv,v)
 def test_protected_vertices_unchanged(self):
  v,f=self.panels();vv,r=snap_numerical_contacts(v,f,contact_support=approved,protected_vertices=[0,1,2,3]);np.testing.assert_array_equal(vv,v)
 def test_limit_cannot_expand(self):
  v,f=self.panels()
  with self.assertRaises(ValueError):snap_numerical_contacts(v,f,contact_support=approved,displacement_limit=.01)
 def test_existing_t_intervals_are_preserved(self):
  # Three coplanar strips, center has boundary midpoint not indexed in front.
  v,f=grid(2,1); v[:,0]*=2
  w,g=grid(1,1);w[:,0]+=2;w[:,2]=.0003
  v=np.vstack([v,w]);f=np.vstack([f,g+6])
  vv,report=snap_numerical_contacts(v,f,contact_support=approved);self.assertIsNone(report['rollback'])
  r=process(vv,f,contact_support=approved,collinear_tolerance=1e-8);self.assertEqual(len(r.faces),2)

if __name__=='__main__':unittest.main(verbosity=2)
