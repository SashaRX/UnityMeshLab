"""Explicit read-only audit, then geometry-only union of two separate proposals.

Usage: python replay_receiver_union.py BATCH_FOLDER NEW_OUTPUT --batch-contract-sha256 SHA --receivers 0 1
Only NEW_OUTPUT is written. Complete donor snapshot is retained in this bundle.
"""
from pathlib import Path
import argparse,json,hashlib,sys
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT/'src'))
from structure_proxy.io import checked_bytes,load_mesh,sha256,snapshot_bytes,write_snapshot,module_hashes
from structure_proxy.model import StageResult,plain
from structure_proxy.channel_roles import ChannelRoles
from structure_proxy.receiver_overlap_audit import audit_receiver_overlap,contract_sha256
from structure_proxy.receiver_union import ReceiverUnionMode,assemble_new_receiver_union


def main():
    p=argparse.ArgumentParser();p.add_argument('batch',type=Path);p.add_argument('output',type=Path);p.add_argument('--batch-contract-sha256',required=True);p.add_argument('--receivers',type=int,nargs=2,required=True);a=p.parse_args()
    root=a.batch.resolve();manifest_path=root/'contract.json';raw,_=checked_bytes(manifest_path,a.batch_contract_sha256);batch=json.loads(raw);inputs=[(manifest_path,a.batch_contract_sha256)]
    if batch['schema']!='structure-proxy.receiver-batch.v1'or batch['mode']!='new-geometry-for-bake':raise ValueError('Expected explicit new receiver batch')
    def bounded(name):
        q=(root/name).resolve()
        if not q.is_relative_to(root):raise ValueError('Input path escapes receiver batch')
        return q
    ds=batch['donor_snapshot'];dp=bounded(ds['path']);donor=load_mesh(dp,expected_sha256=ds['sha256']);inputs.append((dp,ds['sha256']));results=[]
    if len(set(a.receivers))!=2:raise ValueError('Two distinct receiver entries required')
    for i in a.receivers:
        if i<0 or i>=len(batch['receiver_snapshots']):raise ValueError('Receiver index out of range')
        e=batch['receiver_snapshots'][i];mp=bounded(e['path']);mesh=load_mesh(mp,expected_sha256=e['sha256']);rp=bounded(e['report']);rb,_=checked_bytes(rp,e['report_sha256']);report=json.loads(rb);report.pop('npz_sha256')
        results.append(StageResult(mesh,report));inputs.extend([(mp,e['sha256']),(rp,e['report_sha256'])])
    audit=audit_receiver_overlap(donor,*results,channel_roles=ChannelRoles(**batch['donor_channel_roles']));audit_hash=contract_sha256(audit)
    candidate=assemble_new_receiver_union(donor,*results,mode=ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION,contract=audit,expected_contract_sha256=audit_hash)
    out=a.output.resolve();out.mkdir(parents=True,exist_ok=False)
    (out/'overlap-contract.json').write_text(json.dumps(audit,indent=2),encoding='utf-8')
    donor_bytes=snapshot_bytes(donor);(out/'donor.npz').write_bytes(donor_bytes)
    report=write_snapshot(candidate,out/'union-candidate.npz',inputs=inputs)
    verification=dict(schema='structure-proxy.receiver-union-replay.v1',mode=ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION.value,
        input_batch_contract_sha256=a.batch_contract_sha256,input_receiver_ids=a.receivers,
        overlap_contract_canonical_sha256=audit_hash,overlap_contract_file_sha256=sha256(out/'overlap-contract.json'),
        donor_snapshot_sha256=hashlib.sha256(donor_bytes).hexdigest(),donor_content_sha256=donor.digest(),
        full_donor_roundtrip_equal=load_mesh(out/'donor.npz',expected_sha256=hashlib.sha256(donor_bytes).hexdigest()).digest()==donor.digest(),
        output_npz_sha256=report['output_sha256'],output_triangles=len(candidate.mesh.faces),
        geometry_union_proof=plain(candidate.report['finite_union_proof']),donor_attribution_status=candidate.report['donor_attribution_status'],
        source_weld_performed=False,source_seam_preserving_simplification=False,attributes_transferred=False,
        required_unwrap_and_bake=True,render_validated=False,bake_validated=False,whole_model_assembly_performed=False,module_sha256=module_hashes())
    for path,h in inputs:checked_bytes(path,h)
    (out/'summary.json').write_text(json.dumps(verification,indent=2),encoding='utf-8');print(json.dumps(verification,indent=2))


if __name__=='__main__':main()
