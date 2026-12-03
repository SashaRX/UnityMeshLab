import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import numpy as np
from structure_proxy import MeshData,NetworkSettings,CleanupSettings,network_mesh,cleanup_mesh,ValidatedBase,generate
from structure_proxy.io import load_mesh,sha256,write_snapshot,snapshot_bytes
from structure_proxy import connected_planar_cleanup as c

P=Path(__file__).parent/'fixtures'
def support(rec,v,f):return {'supported':True,'kind':'source-derived regression fixture contract; not literal raw support'}

class IntegrationTests(unittest.TestCase):
    def test_office_bounded_matches_frozen_geometry(self):
        m=load_mesh(P/'office-r16.npz',expected_sha256=sha256(P/'office-r16.npz'))
        r=network_mesh(m,NetworkSettings(mode='bounded'),contact_support=support,protected_faces=range(126,202))
        z=np.load(P/'office-r16-bounded-reference.npz')
        self.assertEqual(len(r.mesh.faces),190)
        np.testing.assert_array_equal(r.mesh.faces,z['faces']);np.testing.assert_array_equal(r.mesh.vertices,z['vertices'])
        self.assertLessEqual(r.report['bounded_contact']['max_displacement'],.0005)
        self.assertEqual(r.report['protected_faces_checked'],76)
    def test_university_seamed_preserves_nonmanifold_contract(self):
        m=load_mesh(P/'university-seamed.npz',expected_sha256=sha256(P/'university-seamed.npz'))
        for stage in [cleanup_mesh,lambda m:cleanup_mesh(m,CleanupSettings(weld_tolerance=0)),lambda m:network_mesh(m,contact_support=support)]:
            r=stage(m);self.assertEqual(len(r.mesh.faces),64)
            self.assertEqual(sum(len(u)==4 for u in c.edges(r.mesh.faces).values()),10)
            self.assertEqual(c.topology(m.faces),c.topology(r.mesh.faces))
            np.testing.assert_array_equal(r.mesh.vertices,m.vertices)
            self.assertTrue(all(len(q)==1 for q in r.mesh.lineage))
    def test_university_unsplit_does_not_claim_interior_seams(self):
        # The independent producer supplies sourceFaceIds; map them explicitly, never discard them.
        with np.load(P/'university-unsplit.npz',allow_pickle=False) as z:
            m=MeshData(z['vertices'],z['faces'],z.get('origin',np.zeros(3)),lineage=tuple((int(i),) for i in z['sourceFaceIds']))
        r=network_mesh(m,contact_support=support);self.assertEqual(len(r.mesh.faces),24)
        self.assertEqual(sum(len(u)==4 for u in c.edges(r.mesh.faces).values()),0)
        self.assertIn('arbitrary interior intersections',r.report['limitations'][0])
    def test_generate_records_every_explicit_stage(self):
        m=load_mesh(P/'university-seamed.npz',expected_sha256=sha256(P/'university-seamed.npz'))
        r=generate(ValidatedBase(m,'fixture producer','1'*64),[cleanup_mesh,lambda x:network_mesh(x)])
        self.assertEqual(len(r.report['stages']),2);self.assertEqual(len(r.mesh.faces),64)
    def test_snapshot_bytes_repeat_exactly(self):
        m=load_mesh(P/'university-seamed.npz',expected_sha256=sha256(P/'university-seamed.npz'))
        self.assertEqual(snapshot_bytes(m),snapshot_bytes(m))
    def test_package_copies_and_cli_run_outside_repository(self):
        # This process sees only the package copy and a supplied fixture.
        source=Path(__file__).parents[1]/'src'/'structure_proxy'
        with tempfile.TemporaryDirectory() as d:
            root=Path(d);shutil.copytree(source,root/'structure_proxy',ignore=shutil.ignore_patterns('__pycache__'))
            fixture=root/'input.npz';fixture.write_bytes((P/'university-seamed.npz').read_bytes())
            env=dict(os.environ,PYTHONPATH=str(root),PYTHONDONTWRITEBYTECODE='1')
            command=[sys.executable,'-m','structure_proxy','cleanup',str(fixture),str(root/'output.npz'),'--expected-sha256',sha256(fixture)]
            run=subprocess.run(command,cwd=root,env=env,capture_output=True,text=True)
            self.assertEqual(run.returncode,0,run.stderr);self.assertEqual(json.loads(run.stdout)['triangles'],64)
            again=subprocess.run(command,cwd=root,env=env,capture_output=True,text=True)
            self.assertNotEqual(again.returncode,0);self.assertIn('overwrite',again.stderr)
            bad=command.copy();bad[5]=str(root/'wrong.npz');bad[-1]='0'*64
            run=subprocess.run(bad,cwd=root,env=env,capture_output=True,text=True)
            self.assertNotEqual(run.returncode,0);self.assertFalse((root/'wrong.npz').exists())
