import unittest
import numpy as np
from structure_proxy.model import MeshData,StageResult,plain
from structure_proxy.receiver_overlap_audit import audit_receiver_overlap,contract_sha256
from structure_proxy.receiver_union import ReceiverUnionMode,assemble_new_receiver_union
from test_receiver_overlap_audit import scene,receiver


class ReceiverUnionTests(unittest.TestCase):
    def setup_pair(self,distinct=True,uv_seam=True):
        d=scene(distinct,uv_seam=uv_seam);a=receiver(d,0,2,[0,1]);b=receiver(d,1,3,[2,3]if distinct else [0,1])
        c=audit_receiver_overlap(d,a,b);return d,a,b,c
    def union(self,d,a,b,c,mode=ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION):
        return assemble_new_receiver_union(d,a,b,mode=mode,contract=c,expected_contract_sha256=contract_sha256(c))
    def test_explicit_geometry_union_keeps_both_donors_and_ambiguity(self):
        d,a,b,c=self.setup_pair();before=d.digest();r=self.union(d,a,b,c)
        self.assertEqual(d.digest(),before);self.assertEqual(set(r.report['qualified_donor_source_faces']),{0,1,2,3})
        self.assertTrue(r.report['donor_attribution_ambiguous']);self.assertFalse(r.report['bake_validated'])
        self.assertFalse(r.report['source_seam_preserving_simplification']);self.assertFalse(r.mesh.corner_attributes);self.assertIsNone(r.mesh.materials)
        self.assertAlmostEqual(r.report['finite_union_proof']['output_area'],3.)
        self.assertAlmostEqual(r.report['finite_union_proof']['deliberately_removed_receiver_overlap_area'],1.)
        self.assertLess(r.report['finite_union_proof']['output_multiplicity_excess_area'],1e-12)
    def test_strict_mode_cannot_union_new_geometry(self):
        d,a,b,c=self.setup_pair()
        with self.assertRaisesRegex(ValueError,'explicit'):self.union(d,a,b,c,mode='strict-attribute-preserving')
    def test_contract_tampering_is_rejected_even_if_rehashed(self):
        d,a,b,c=self.setup_pair();c=dict(c);c['finite_overlap_area']=4.
        with self.assertRaisesRegex(ValueError,'recomputed'):self.union(d,a,b,c)
    def test_wrong_contract_hash_is_rejected(self):
        d,a,b,c=self.setup_pair()
        with self.assertRaisesRegex(ValueError,'hash'):assemble_new_receiver_union(d,a,b,mode=ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION,contract=c,expected_contract_sha256='0'*64)
    def test_different_source_depth_is_blocked(self):
        d=scene(True,right_depth=.4);a=receiver(d,0,2,[0,1]);b=receiver(d,1,3,[2,3]);c=audit_receiver_overlap(d,a,b)
        with self.assertRaisesRegex(ValueError,'ineligible'):self.union(d,a,b,c)
    def test_unsupported_receiver_end_is_not_filled(self):
        d,a,b,c=self.setup_pair();a=receiver(d,-1,2,[0,1]);c=audit_receiver_overlap(d,a,b)
        with self.assertRaisesRegex(ValueError,'full finite'):self.union(d,a,b,c)
    def test_source_envelope_is_rechecked_outside_overlap(self):
        d,a,b,c=self.setup_pair();q=plain(a.report);q['envelope']['maximum_normal_departure']=.01;a=StageResult(a.mesh,q);c=audit_receiver_overlap(d,a,b)
        with self.assertRaisesRegex(ValueError,'envelope'):self.union(d,a,b,c)
    def test_repeat_is_deterministic_and_input_receivers_unchanged(self):
        d,a,b,c=self.setup_pair();before=[a.mesh.digest(),b.mesh.digest()];r=self.union(d,a,b,c);rr=self.union(d,a,b,c)
        self.assertEqual(r.mesh.digest(),rr.mesh.digest());self.assertEqual(r.report,rr.report);self.assertEqual(before,[a.mesh.digest(),b.mesh.digest()])
