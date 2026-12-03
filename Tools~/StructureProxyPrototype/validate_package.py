"""Reproduce package QA into a new directory without any diagnostic-folder dependency."""
from pathlib import Path
import argparse
import hashlib
import json
import os
import platform
import subprocess
import sys
import tempfile
import numpy as np
import scipy
import shapely

ROOT=Path(__file__).resolve().parent
FIXTURES=ROOT/'tests/fixtures'
def sha(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()


def main():
    ap=argparse.ArgumentParser();ap.add_argument('output',type=Path);a=ap.parse_args();out=a.output.resolve();out.mkdir(parents=True,exist_ok=False)
    before={p.name:sha(p) for p in FIXTURES.iterdir() if p.is_file()}
    env=dict(os.environ,PYTHONPATH=str(ROOT/'src'),PYTHONDONTWRITEBYTECODE='1')
    runs=[]
    def run(label,args,cwd):
        p=subprocess.run([sys.executable]+args,cwd=cwd,env=env,text=True,capture_output=True)
        (out/(label+'.log')).write_text(p.stdout+p.stderr,encoding='utf-8')
        runs.append(dict(label=label,returncode=p.returncode))
        if p.returncode:raise RuntimeError(label+' failed; inspect its log')
    with tempfile.TemporaryDirectory() as temp:
        run('unit-tests',['-m','unittest','discover','-s',str(ROOT/'tests'),'-p','test_*.py','-v'],temp)
        f=FIXTURES
        run('bounded-cli',['-m','structure_proxy','network',str(f/'office-r16.npz'),str(out/'bounded.npz'),
            '--expected-sha256',sha(f/'office-r16.npz'),'--mode','bounded','--support-contract','proxy-sheet',
            '--provenance',str(f/'office-r16-producer.json'),'--provenance-sha256',sha(f/'office-r16-producer.json'),
            '--protected-faces',str(f/'office-protected-faces.json'),'--protected-faces-sha256',sha(f/'office-protected-faces.json'),
            '--contract-manifest',str(f/'office-r16-bounded-contract.json'),'--contract-sha256',sha(f/'office-r16-bounded-contract.json')],temp)
        metadata=json.loads((f/'reviewed-metadata.json').read_text())
        run('reviewed-section-cli',['-m','structure_proxy','reviewed-section',str(f/'reviewed-source.bin'),str(out/'reviewed-closed-top.npz'),
            '--expected-sha256',sha(f/'reviewed-source.bin'),'--region',str(f/'reviewed-region.json'),'--region-sha256',sha(f/'reviewed-region.json'),
            '--up']+[str(metadata['Up'][k]) for k in 'xyz'],temp)
        run('oriented-audit-cli',['-m','structure_proxy','audit-source',str(f/'office-r16.npz'),str(out/'oriented-audit.npz'),
            '--expected-sha256',sha(f/'office-r16.npz'),'--raw-source',str(f/'reviewed-source.bin'),'--raw-source-sha256',sha(f/'reviewed-source.bin')],temp)
    with np.load(out/'bounded.npz') as actual,np.load(FIXTURES/'office-r16-bounded-reference.npz') as expected:
        bounded_parity=all(np.array_equal(actual[k],expected[k]) for k in ('vertices','faces','origin','triangles'))
    with np.load(out/'reviewed-closed-top.npz') as actual,np.load(FIXTURES/'section-top-reference.npz') as expected:
        section_parity=np.array_equal(actual['triangles'],expected['triangles'])
    after={p.name:sha(p) for p in FIXTURES.iterdir() if p.is_file()}
    audit=json.loads((out/'oriented-audit.json').read_text())
    summary=dict(status='PASS_OFFLINE_STAGES_ONLY',runs=runs,fixtures_unchanged=before==after,fixture_hashes=after,
         bounded_geometry_matches_190_face_reference=bounded_parity,closed_top_matches_76_face_reference=section_parity,
         strict_old_office_raw_orientation_audit_passed=audit['passed'],strict_old_office_raw_orientation_failed_faces=len(audit['failed_faces']),
         runtime=dict(python=platform.python_version(),numpy=np.__version__,scipy=scipy.__version__,shapely=shapely.__version__),
         limits=['Office whole-model geometry is not accepted by this regression.',
                 'University checks only preserved 64-face and unsplit 24-face fixtures, not whole-model generation.',
                 'No Unity/C# integration, automatic region discovery, automatic host/body generation, bake, or 5000-face claim.'])
    if not bounded_parity or not section_parity or before!=after or audit['passed']:raise RuntimeError('Unexpected integration result')
    (out/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
    print(json.dumps(summary,indent=2))

if __name__=='__main__':main()
