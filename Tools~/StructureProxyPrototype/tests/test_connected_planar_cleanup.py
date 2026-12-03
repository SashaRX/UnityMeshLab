import unittest
import numpy as np
from structure_proxy.connected_planar_cleanup import cleanup, safe_weld


def grid(nx=2, ny=2, z=0.):
    v=np.array([(x/nx,y/ny,z) for y in range(ny+1) for x in range(nx+1)],float)
    f=[]
    for y in range(ny):
        for x in range(nx):
            a=y*(nx+1)+x; b=a+1; c=a+nx+1; d=c+1
            f.extend([[a,b,d],[a,d,c]])
    return v,np.array(f)

class CleanupTests(unittest.TestCase):
    def test_subdivided_rectangle_becomes_two_triangles(self):
        v,f=grid(); r=cleanup(v,f)
        self.assertEqual(len(r.faces),2)
        self.assertAlmostEqual(r.report['area_before'],r.report['area_after'],12)
        self.assertEqual(r.report['topology_before']['edge_components'],1)
        self.assertEqual(r.report['topology_after']['edge_components'],1)

    def test_disconnected_overlapping_and_near_parallel_stay_separate(self):
        v,f=grid(); v=np.vstack([v,v,v+[0,0,1e-10]])
        f=np.vstack([f,f+9,f+18]); r=cleanup(v,f)
        self.assertGreaterEqual(len(r.faces),6)
        self.assertLessEqual(len(r.faces),24)
        self.assertEqual(r.report['topology_after']['edge_components'],3)
        self.assertTrue(all(len(set(int(x)//9 for x in face))==1 for face in r.faces))

    def test_hole_is_not_filled(self):
        v,f=grid(3,3); f=np.delete(f,[8,9],axis=0); r=cleanup(v,f)
        self.assertEqual(len(r.faces),8)
        self.assertAlmostEqual(r.report['area_after'],8/9,12)

    def test_point_touch_islands_do_not_connect(self):
        v,f=grid(); vv,ff=grid(); vv+=np.array([1,1,0]);
        v=np.vstack([v,vv[1:]]); remap=np.r_[8,np.arange(9,17)]; f=np.vstack([f,remap[ff]])
        r=cleanup(v,f)
        self.assertEqual(r.report['topology_after']['edge_components'],2)
        self.assertIn(8,r.faces)

    def test_tjunction_endpoint_is_protected(self):
        v,f=grid(); v=np.vstack([v,[.5,0,1],[.5,-1,1]]); f=np.vstack([f,[1,9,10]])
        r=cleanup(v,f)
        self.assertIn(1,r.faces[:len(r.faces)-1])
        self.assertEqual(r.report['topology_after']['edge_components'],2)

    def test_material_seam_is_kept(self):
        v,f=grid(); mats=np.array([0,0,1,1,0,0,1,1]); r=cleanup(v,f,materials=mats)
        self.assertEqual(len(r.faces),6) # seam midpoint is constrained on both patches
        self.assertEqual(set(r.materials),{0,1})

    def test_uv_seam_and_nonlinear_uv_are_kept(self):
        v,f=grid(); uv=v[f][...,:2].copy(); uv[2:4]+=10; uv[6:8]+=10
        r=cleanup(v,f,corner_attributes={'uv':uv})
        self.assertEqual(len(r.faces),6)
        self.assertEqual(r.corner_attributes['uv'].shape,(6,3,2))
        uv=v[f][...,:2].copy(); uv[f==4]+=.2
        r=cleanup(v,f,corner_attributes={'uv':uv})
        self.assertEqual(len(r.faces),8)

    def test_nonmanifold_and_opposite_faces_are_conservative(self):
        v,f=grid(1,1); f=np.vstack([f,f[0][::-1]]); r=cleanup(v,f)
        self.assertEqual(len(r.faces),3)
        self.assertTrue(np.array_equal(r.faces,f))

    def test_weld_never_joins_disconnected_sheets(self):
        v,f=grid(1,1); v=np.vstack([v,v]); f=np.vstack([f,f+4])
        w=safe_weld(v,f,tolerance=1e-5)
        self.assertTrue(np.array_equal(w.faces,f))
        self.assertEqual(w.report['accepted_vertex_merges'],0)

    def test_weld_rejects_collapse(self):
        v=np.array([[0,0,0],[1e-8,0,0],[0,1,0],[1,1,0]],float); f=np.array([[0,1,2],[1,3,2]])
        w=safe_weld(v,f,tolerance=1e-6)
        self.assertTrue(np.array_equal(w.faces,f))
        self.assertEqual(w.report['accepted_vertex_merges'],0)

    def test_weld_rejects_boundary_glue_that_creates_a_hole(self):
        # Annular strip with a duplicate radial boundary, connected by the other sectors.
        v=np.array([[-2,-2,0],[2,-2,0],[2,2,0],[-2,2,0],[-1,-1,0],[1,-1,0],[1,1,0],[-1,1,0],[-2,-2,0],[-1,-1,0]],float)
        f=np.array([[0,1,5],[0,5,4],[1,2,6],[1,6,5],[2,3,7],[2,7,6],[3,8,9],[3,9,7]])
        w=safe_weld(v,f,tolerance=0)
        self.assertEqual(w.report['accepted_vertex_merges'],0)
        self.assertEqual(w.report['topology_after']['nonmanifold_edges'],0)

    def test_weld_closes_zero_width_slit_without_topology_change(self):
        v=np.array([[0,0,0],[1,0,0],[0,1,0],[-1,0,0],[0,-1,0],[1,0,0]],float)
        f=np.array([[0,1,2],[0,2,3],[0,3,4],[0,4,5]])
        w=safe_weld(v,f,tolerance=0)
        self.assertEqual(w.report['accepted_vertex_merges'],1)
        self.assertEqual(w.report['topology_after']['edge_components'],1)

    def test_weld_respects_material_and_uv_seams(self):
        v=np.array([[0,0,0],[1,0,0],[0,1,0],[-1,0,0],[0,-1,0],[1,0,0]],float)
        f=np.array([[0,1,2],[0,2,3],[0,3,4],[0,4,5]])
        w=safe_weld(v,f,tolerance=0,materials=np.array([0,0,0,1]))
        self.assertEqual(w.report['accepted_vertex_merges'],0)
        uv=v[f][...,:2].copy(); uv[-1]+=1
        w=safe_weld(v,f,tolerance=0,corner_attributes={'uv':uv})
        self.assertEqual(w.report['accepted_vertex_merges'],0)

    def test_disconnected_far_patches_each_simplify(self):
        v,f=grid(); r=cleanup(np.vstack([v,v+[2,0,0]]),np.vstack([f,f+9]))
        self.assertEqual(len(r.faces),4)
        self.assertEqual(r.report['topology_after']['edge_components'],2)

    def test_collinear_removal_does_not_create_shared_edge_with_other_island(self):
        v,f=grid(2,1); v=np.vstack([v,[.5,-1,0]]); f=np.vstack([f,[2,0,6]])
        r=cleanup(v,f)
        self.assertEqual(len(r.faces),4)
        self.assertEqual(r.report['topology_after']['edge_components'],2)
        self.assertIsNone(r.report['rollback'])

    def test_arbitrary_plane_rotation_and_orientation(self):
        v,f=grid(4,3)
        rotation,_=np.linalg.qr(np.array([[.2,.5,.7],[.8,-.2,.3],[.4,.3,-.9]]))
        for q in (np.eye(3),rotation):
            for faces in (f,f[:,::-1]):
                vv=v@q+[100,-34,7]; r=cleanup(vv,faces)
                self.assertEqual(len(r.faces),2)
                np.testing.assert_array_equal(r.vertices,vv)
                self.assertAlmostEqual(r.report['area_before'],r.report['area_after'],10)

    def test_continuous_affine_uv_survives_retriangulation(self):
        v,f=grid(); uv=v[f][...,:2]*[3,7]+[20,50]
        r=cleanup(v,f,corner_attributes={'uv':uv})
        self.assertEqual(len(r.faces),2)
        np.testing.assert_allclose(r.corner_attributes['uv'],v[r.faces][...,:2]*[3,7]+[20,50])

    def test_explicit_junction_constraint_is_kept(self):
        v,f=grid(); r=cleanup(v,f,protected_vertices=[1])
        self.assertIn(1,r.faces)
        self.assertEqual(len(r.faces),3)

if __name__=='__main__': unittest.main(verbosity=2)

