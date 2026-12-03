import copy
import unittest
import numpy as np
from structure_proxy import MeshData
from structure_proxy.contracts import ProxySheetContract,SCHEMA
from structure_proxy.planar_network import interval_candidates,process
from test_planar_network import two_planes

class ContractTests(unittest.TestCase):
    def setUp(self):
        v,f=two_planes();self.mesh=MeshData(v,f)
        self.observed=[q for q in interval_candidates(v,f,1e-8) if 'reject' not in q]
        self.manifest=dict(schema=SCHEMA,input_sha256='1'*64,input_content_sha256=self.mesh.digest(),producer_report_sha256='2'*64,
            protected_faces_sha256='3'*64,protected_face_ids=[],mode='exact',max_displacement_m=0.,declaration='Reviewed paired source-derived sheets for this test.',
            allowed_contacts=[dict(source_face_pair=q['faces'],start=q['start'],end=q['end'],evidence='Synthetic adjacent sheet construction') for q in self.observed])
    def make(self,m):
        return ProxySheetContract(m,self.mesh,input_sha256='1'*64,producer_report_sha256='2'*64,protected_faces_sha256='3'*64,protected_faces=[],mode='exact')
    def test_empty_arbitrary_json_is_not_evidence(self):
        with self.assertRaises(ValueError):self.make({})
    def test_input_and_producer_and_protection_bindings(self):
        for key in ['input_sha256','input_content_sha256','producer_report_sha256','protected_faces_sha256']:
            m=copy.deepcopy(self.manifest);m[key]='0'*64
            with self.subTest(key=key),self.assertRaises(ValueError):self.make(m)
        m=copy.deepcopy(self.manifest);m['protected_face_ids']=[0]
        with self.assertRaises(ValueError):self.make(m)
    def test_valid_finite_contract_permits_only_scoped_contact(self):
        oracle=self.make(self.manifest);q=copy.deepcopy(self.observed[0]);q['source_faces']=[[i] for i in q['faces']]
        self.assertTrue(oracle(q,self.mesh.vertices,self.mesh.faces)['supported'])
        q['end']=(np.array(q['end'])+[0,0,1]).tolist()
        self.assertFalse(oracle(q,self.mesh.vertices,self.mesh.faces)['supported'])
    def test_fabricated_interval_rejected(self):
        m=copy.deepcopy(self.manifest);m['allowed_contacts'][0]['end']=[1,3,8]
        with self.assertRaisesRegex(ValueError,'actual'):self.make(m)
    def test_undeclared_contact_is_not_authorized(self):
        m=copy.deepcopy(self.manifest);m['allowed_contacts']=[];oracle=self.make(m)
        self.assertFalse(oracle(self.observed[0],self.mesh.vertices,self.mesh.faces)['supported'])
    def test_declared_finite_contacts_compose_with_network(self):
        r=process(self.mesh.vertices,self.mesh.faces,contact_support=self.make(self.manifest))
        self.assertEqual(len(r.faces),4);self.assertEqual(r.report['after']['edge_components'],1)
