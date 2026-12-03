import json,subprocess,sys,tempfile,unittest
from pathlib import Path
from structure_proxy.io import snapshot_bytes,sha256,load_mesh
from test_profile_pipeline import shape,contract


class ProfileCliTests(unittest.TestCase):
    def setup_files(self,directory):
        d=shape();p=Path(directory);(p/'source.npz').write_bytes(snapshot_bytes(d));c=contract(d);c['inputs']=dict(donor=dict(path='source.npz',sha256=sha256(p/'source.npz')),full_source=dict(path='source.npz',sha256=sha256(p/'source.npz'),format='npz-indexed-mesh'));(p/'contract.json').write_text(json.dumps(c));return p,d
    def run_cli(self,p,out,sha=None):
        return subprocess.run([sys.executable,'-m','structure_proxy.profile_cli','--contract',str(p/'contract.json'),'--contract-sha256',sha or sha256(p/'contract.json'),'--shape-budget-m','0','--normal-limit-degrees','75','--output',str(out)],capture_output=True,text=True)
    def test_explicit_cli_writes_complete_immutable_bundle(self):
        with tempfile.TemporaryDirectory()as tmp:
            p,d=self.setup_files(tmp);r=self.run_cli(p,p/'out');self.assertEqual(r.returncode,0,r.stderr+r.stdout);c=json.loads((p/'out/complete.json').read_text());self.assertTrue(c['complete']);self.assertFalse(c['bake_validated'])
            restored=load_mesh(p/'out/donor.npz',expected_sha256=c['donor_snapshot_sha256']);self.assertEqual(restored.digest(),d.digest())
    def test_wrong_contract_hash_does_not_create_output(self):
        with tempfile.TemporaryDirectory()as tmp:
            p,d=self.setup_files(tmp);r=self.run_cli(p,p/'out','0'*64);self.assertNotEqual(r.returncode,0);self.assertIn('SHA256 mismatch',json.loads(r.stderr)['reason']);self.assertFalse((p/'out').exists())
    def test_existing_output_is_never_overwritten(self):
        with tempfile.TemporaryDirectory()as tmp:
            p,d=self.setup_files(tmp);(p/'out').mkdir();(p/'out/marker').write_text('immutable');r=self.run_cli(p,p/'out');self.assertNotEqual(r.returncode,0);self.assertIn('refusing overwrite',json.loads(r.stderr)['reason']);self.assertEqual((p/'out/marker').read_text(),'immutable')

    def test_malformed_bindings_reject_without_output(self):
        for bindings in (None, [], {}, {'donor': []}, {'donor': {'path': 3, 'sha256': '0'*64}, 'full_source': {}}):
            with self.subTest(bindings=bindings), tempfile.TemporaryDirectory() as tmp:
                p, _ = self.setup_files(tmp)
                c = json.loads((p/'contract.json').read_text())
                c['inputs'] = bindings
                (p/'contract.json').write_text(json.dumps(c))
                r = self.run_cli(p, p/'out')
                self.assertEqual(r.returncode, 2)
                self.assertEqual(json.loads(r.stderr)['status'], 'REJECTED')
                self.assertFalse((p/'out').exists())
