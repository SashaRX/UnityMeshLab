"""Revalidate a completed profile replay under the current assembly gates."""
import argparse
import json
from pathlib import Path
import sys
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT/'src'))
from structure_proxy.io import sha256, checked_bytes, load_raw_mesh, load_mesh, write_snapshot
from structure_proxy.model import StageResult
from structure_proxy.profile_admission import assemble_profile_replacements
from replay_profile_admission import save


def main():
    p=argparse.ArgumentParser();p.add_argument('input_bundle',type=Path);p.add_argument('output',type=Path);a=p.parse_args()
    previous=a.input_bundle.resolve();out=a.output.resolve()
    inputs=json.loads((previous/'inputs.json').read_text())
    summary=json.loads((previous/'summary.json').read_text())
    source=load_raw_mesh(inputs['source'],expected_sha256=inputs['source_sha256'])
    files=[(Path(inputs['source']),inputs['source_sha256']),(Path(inputs['inventory']),inputs['inventory_sha256']),
           (previous/'summary.json',sha256(previous/'summary.json'))]
    entries=[]
    for row in summary['groups']:
        row['bundle_path']=str(previous/('group-%06d'%row['group']))
        if row['status']!='admitted-replacement':continue
        folder=Path(row['bundle_path']);contract_path=folder/'component-contract.json';mesh_path=folder/'receiver/candidate.npz';report_path=mesh_path.with_suffix('.json')
        receipt=json.loads((folder/'receiver/complete.json').read_text())
        checked_bytes(contract_path,receipt['input_contract_sha256'])
        if receipt['output_snapshot_sha256']!=row['candidate_snapshot_sha256']:raise ValueError('Conflicting candidate receipt')
        mesh=load_mesh(mesh_path,expected_sha256=receipt['output_snapshot_sha256'])
        contract=json.loads(contract_path.read_text());report=json.loads(report_path.read_text())
        if mesh.digest()!=receipt['output_content_sha256'] or mesh.digest()!=row['candidate_content_sha256']:raise ValueError('Candidate content mismatch')
        entries.append(dict(contract=contract,result=StageResult(mesh,report)))
        files.extend([(contract_path,receipt['input_contract_sha256']),(mesh_path,receipt['output_snapshot_sha256']),(report_path,sha256(report_path))])
    result=assemble_profile_replacements(source,entries)
    out.mkdir(parents=True,exist_ok=False)
    receipt=write_snapshot(result,out/'assembly.npz',inputs=files)
    summary['assembly']={k:receipt[k] for k in ('output_faces','replacement_faces','retained_source_faces','replaced_source_faces','output_sha256','output_content_sha256')}
    summary['independently_revalidated_assembly']=True
    summary['original_replay_bundle']=str(previous)
    summary['assembly_input_files']=[dict(path=str(p),sha256=h) for p,h in files]
    save(out/'inputs.json',inputs)
    save(out/'summary.json',summary)
    print(json.dumps(summary['assembly'],indent=2),flush=True)


if __name__=='__main__':main()
