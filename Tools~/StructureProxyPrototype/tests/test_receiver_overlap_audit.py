import unittest
from dataclasses import replace
import numpy as np
from structure_proxy.model import MeshData,StageResult
from structure_proxy.band_recognizer import BandFrame
from structure_proxy.receiver_overlap_audit import audit_receiver_overlap


def sheet(x0,x1,depth=.3):
    return np.array([[x0,0,depth],[x1,0,depth],[x1,1,depth],[x0,1,depth]],float),np.array([[0,1,2],[0,2,3]])


def scene(distinct=False,right_depth=.3,uv_seam=False):
    a,f=sheet(0,3)
    if distinct:
        b,g=sheet(1,4,right_depth);a=np.vstack([a,b]);f=np.vstack([f,g+4])
    attrs={'uv':np.zeros((len(f),3,2))}
    if uv_seam and distinct:attrs['uv'][2:]+=10
    return MeshData(a,f,materials=np.zeros(len(f),int),corner_attributes=attrs)


def receiver(donor,x0,x1,ids,depth=.2):
    v,f=sheet(x0,x1,depth)
    mesh=MeshData(v,f,provenance={'mode':'new-geometry-for-bake','donor_content_sha256':donor.digest()})
    return StageResult(mesh,dict(schema='structure-proxy.new-receiver.v1',mode='new-geometry-for-bake',donor_content_sha256=donor.digest(),qualified_donor_source_faces=ids,
        frame=dict(origin=[0,0,0],up=[0,1,0],host_normal=[0,0,1]),envelope=dict(maximum_donor_normal_angle_degrees=5.,maximum_normal_departure=.2,maximum_offset_from_host=.5)))


class ReceiverOverlapAuditTests(unittest.TestCase):
    def test_shared_donor_subset_has_unique_finite_coverage_without_assembly(self):
        d=scene();r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[0,1]))
        self.assertTrue(r['receiver_planes_same_oriented_coplanar']);self.assertAlmostEqual(r['finite_overlap_area'],1.)
        self.assertEqual(r['qualified_donor_set_intersection'],[0,1]);self.assertEqual(r['maximum_distinct_donor_multiplicity'],1)
        self.assertEqual(r['status'],'geometry-union-candidate-only');self.assertFalse(r['assembly_performed'])
    def test_distinct_coincident_donors_block_even_with_same_material(self):
        d=scene(True);r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[2,3]))
        self.assertEqual(r['qualified_donor_set_intersection'],[]);self.assertEqual(r['maximum_distinct_donor_multiplicity'],2)
        self.assertEqual(r['ordering_classes'],['coincident-distinct-donors']);self.assertFalse(r['assembly_admitted'])
        self.assertIn('coincident',r['status'])
    def test_distinct_source_depths_are_reported_not_merged(self):
        d=scene(True,.4);r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[2,3]))
        self.assertIn('right-front',r['ordering_classes']);self.assertFalse(r['assembly_admitted'])
        self.assertAlmostEqual(max(c['maximum_source_depth_difference']for c in r['finite_cells']),.1)
    def test_different_receiver_planes_block(self):
        d=scene();r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[0,1],depth=.21))
        self.assertFalse(r['receiver_planes_same_oriented_coplanar']);self.assertEqual(r['status'],'blocked-receiver-plane-mismatch')
    def test_coincident_uv_conflict_remains_explicit(self):
        d=scene(True,uv_seam=True);r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[2,3]))
        self.assertTrue(any('uv' in c['conflicting_corner_channels']for c in r['finite_cells']));self.assertFalse(r['attributes_transferred'])
    def test_incomplete_qualified_donor_support_blocks(self):
        d=scene();r=audit_receiver_overlap(d,receiver(d,0,2,[0]),receiver(d,1,3,[0,1]))
        self.assertGreater(r['unsupported_overlap_area_by_receiver'][0],0);self.assertEqual(r['status'],'blocked-incomplete-donor-coverage')
    def test_changed_donor_binding_rejected(self):
        d=scene();a=receiver(d,0,2,[0,1]);bad=scene(True)
        with self.assertRaisesRegex(ValueError,'donor'):audit_receiver_overlap(bad,a,a)
    def test_rigid_transform_preserves_overlap_proof(self):
        d=scene(True,uv_seam=True);a=receiver(d,0,2,[0,1]);b=receiver(d,1,3,[2,3]);before=d.digest()
        expected=audit_receiver_overlap(d,a,b)
        theta=.73;c,s=np.cos(theta),np.sin(theta);rot=np.array([[c,0,s],[0,1,0],[-s,0,c]]);shift=np.array([12,-5,9])
        dd=MeshData(d.vertices@rot.T+shift,d.faces,materials=d.materials,corner_attributes=d.corner_attributes)
        def moved(r):
            f=dict(origin=shift.tolist(),up=(np.array([0,1,0])@rot.T).tolist(),host_normal=(np.array([0,0,1])@rot.T).tolist())
            from structure_proxy.model import plain
            q=plain(r.report);q['frame']=f;q['donor_content_sha256']=dd.digest()
            return StageResult(MeshData(r.mesh.vertices@rot.T+shift,r.mesh.faces,provenance={'mode':'new-geometry-for-bake','donor_content_sha256':dd.digest()}),q)
        actual=audit_receiver_overlap(dd,moved(a),moved(b));self.assertEqual(actual['status'],expected['status']);self.assertAlmostEqual(actual['finite_overlap_area'],expected['finite_overlap_area']);self.assertEqual(d.digest(),before)

    def test_equal_affine_uv_maps_are_not_confused_with_different_corner_samples(self):
        a=scene(True);uv=a.vertices[a.faces][:,:,:2];d=MeshData(a.vertices,a.faces,materials=a.materials,corner_attributes={'uv':uv})
        r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[2,3]))
        self.assertTrue(r['geometry_union_eligible']);self.assertFalse(r['donor_attribution_ambiguous'])
        self.assertTrue(all(c['affine_corner_map_maximum_difference']['uv']<1e-10 for c in r['finite_cells']))
    def test_material_conflict_blocks_attribution_not_geometry(self):
        a=scene(True);d=MeshData(a.vertices,a.faces,materials=np.array([0,0,1,1]),corner_attributes=a.corner_attributes)
        r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[2,3]))
        self.assertTrue(r['geometry_union_eligible']);self.assertTrue(r['donor_attribution_ambiguous'])
    def test_multiple_donors_within_one_receiver_are_not_a_single_sheet(self):
        d=scene(True);r=audit_receiver_overlap(d,receiver(d,0,2,[0,1,2,3]),receiver(d,1,3,[2,3]))
        self.assertFalse(r['geometry_union_eligible']);self.assertEqual(r['status'],'blocked-multiple-donors-within-one-receiver')
    def test_crossing_source_depth_is_not_coplanar_support(self):
        a=scene(True);v=a.vertices.copy();v[4:,2]+=.04*(v[4:,0]-1.5);d=MeshData(v,a.faces)
        r=audit_receiver_overlap(d,receiver(d,0,2,[0,1]),receiver(d,1,3,[2,3]))
        self.assertFalse(r['geometry_union_eligible']);self.assertEqual(r['status'],'blocked-different-or-crossing-source-depth')
        self.assertIn('crossing-or-depth-touch',r['ordering_classes'])
