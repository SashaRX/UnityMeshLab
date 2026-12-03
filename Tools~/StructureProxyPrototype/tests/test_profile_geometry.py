import unittest,numpy as np
from structure_proxy.profile_geometry import simplify_profile
class ProfileBasisTests(unittest.TestCase):
 def setUp(self):
  self.p=np.array([[0,0,0],[0,.30,0],[.05,.35,0],[1,.35,0],[1.05,.30,0],[1.05,0,0]],float);self.axis=np.array([0.,0.,1.]);self.tol=.06
 def mesh(self,p,axis):
  simple=simplify_profile(p,axis,self.tol);lo=simple;hi=simple+axis*8
  return simple,np.array([tr for j in range(len(simple)-1)for tr in [[lo[j],hi[j],hi[j+1]],[lo[j],hi[j+1],lo[j+1]]]])
 def test_xy_xz_yz_and_arbitrary_rotation_equivalence(self):
  base,bt=self.mesh(self.p,self.axis)
  arbitrary,_=np.linalg.qr(np.array([[.2,.5,.7],[.8,-.2,.3],[.4,.3,-.9]]))
  for Q in [np.eye(3),np.array([[1,0,0],[0,0,1],[0,-1,0]]),np.array([[0,1,0],[0,0,1],[1,0,0]]),arbitrary]:
   with self.subTest(Q=Q.tolist()):
    shift=np.array([12.,-7.,3.]);p,t=self.mesh(self.p@Q+shift,self.axis@Q)
    self.assertEqual(p.shape,base.shape);self.assertEqual(t.shape,bt.shape);np.testing.assert_allclose((p-shift)@Q.T,base,atol=1e-12);np.testing.assert_allclose((t-shift)@Q.T,bt,atol=1e-12)
 def test_transverse_width_and_depth_survive(self):
  # Regression: old XY-only Shapely call erased the XZ side of a post.
  Q=np.array([[1,0,0],[0,0,1],[0,-1,0]]);p,t=self.mesh(self.p@Q,self.axis@Q);back=p@Q.T
  self.assertGreater(np.ptp(back[:,1]),.3);self.assertGreater(np.ptp(back[:,0]),1.)
 def test_translation_does_not_change_profile(self):
  a=simplify_profile(self.p,self.axis,self.tol);b=simplify_profile(self.p+1000,self.axis,self.tol)-1000;np.testing.assert_allclose(a,b,atol=1e-10)
if __name__=='__main__':unittest.main()
