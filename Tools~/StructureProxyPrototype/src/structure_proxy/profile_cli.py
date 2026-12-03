"""Separate opt-in CLI for one source-derived profile; frozen main CLI is unchanged."""
import argparse,hashlib,json,sys
from pathlib import Path
from .io import checked_bytes,load_mesh,load_raw_mesh,snapshot_bytes,write_snapshot,module_hashes,sha256
from .model import plain
from .profile_pipeline import build_profile_candidate


def load_profile_inputs(path,expected_sha256):
    path=Path(path).resolve();raw,_=checked_bytes(path,expected_sha256);contract=json.loads(raw)
    if not isinstance(contract,dict):raise ValueError('Profile contract must be an object')
    bindings=contract.get('inputs');files=[(path,expected_sha256)]
    if not isinstance(bindings,dict):raise ValueError('Profile inputs must be an object')
    if not {'donor','full_source'} <= set(bindings):raise ValueError('Profile inputs require donor and full_source bindings')
    if set(bindings)-{'donor','full_source','original_archive'}:raise ValueError('Unknown profile input binding')
    def checked_entry(name):
        entry=bindings[name]
        if not isinstance(entry,dict):raise ValueError('Profile input binding must be an object')
        if not isinstance(entry.get('path'),str) or not entry['path']:raise ValueError('Profile input path must be a nonempty string')
        digest=entry.get('sha256')
        if not isinstance(digest,str) or len(digest)!=64 or any(c not in '0123456789abcdefABCDEF' for c in digest):raise ValueError('Profile input SHA256 must contain 64 hexadecimal characters')
        p=(path.parent/entry['path']).resolve();checked_bytes(p,entry['sha256']);files.append((p,entry['sha256']));return p,entry
    p,d=checked_entry('donor');donor=load_mesh(p,expected_sha256=d['sha256']);p,full=checked_entry('full_source')
    if full['format']=='raw-indexed-mesh':full_source=load_raw_mesh(p,expected_sha256=full['sha256'])
    elif full['format']=='npz-indexed-mesh':full_source=load_mesh(p,expected_sha256=full['sha256'])
    else:raise ValueError('Unsupported explicit full-source format')
    archive=None
    if 'original_archive'in bindings:archive=checked_entry('original_archive')
    return donor,full_source,contract,files,archive


def run_profile_cli(contract_path,contract_sha256,output,*,shape_budget_m,normal_limit_degrees,triangulation='whole_star'):
    output=Path(output).resolve()
    if output.exists():raise FileExistsError('Profile output exists; refusing overwrite')
    donor,full_source,contract,inputs,archive=load_profile_inputs(contract_path,contract_sha256)
    result=build_profile_candidate(donor,full_source,contract,shape_budget_m=shape_budget_m,normal_limit_degrees=normal_limit_degrees,triangulation=triangulation)
    for p,h in inputs:checked_bytes(p,h)
    output.mkdir(parents=True,exist_ok=False)
    raw=snapshot_bytes(donor);(output/'donor.npz').write_bytes(raw)
    if archive:
        p,e=archive;content,_=checked_bytes(p,e['sha256']);(output/'original-source-archive.npz').write_bytes(content)
    report=write_snapshot(result,output/'candidate.npz',inputs=inputs)
    receipt=dict(schema='structure-proxy.profile-bundle.v1',complete=True,mode='new-geometry-profile',input_contract_sha256=contract_sha256,
        donor_snapshot_sha256=hashlib.sha256(raw).hexdigest(),donor_content_sha256=donor.digest(),
        original_source_archive_sha256=None if archive is None else archive[1]['sha256'],original_archive_scope='Exact retained bytes of the explicitly bound input evidence archive; no new attributes or UVs inferred.',
        output_snapshot_sha256=report['output_sha256'],output_content_sha256=result.mesh.digest(),triangles=len(result.mesh.faces),
        exact_source_contact_segments=len(contract['finite_contacts']),all_supplied_full_source_faces_scanned=len(full_source.faces),
        source_arrays_changed=False,source_seam_preserving_simplification=False,attributes_transferred=False,
        required_unwrap_and_bake=True,render_validated=False,bake_validated=False,whole_building_generation=False,module_sha256=module_hashes())
    for p,h in inputs:checked_bytes(p,h)
    (output/'complete.json').write_text(json.dumps(receipt,indent=2),encoding='utf-8')
    return receipt


def main(argv=None):
    parser=argparse.ArgumentParser(description='Explicit source-derived open periodic profile receiver; no whole-building or bake claim.')
    parser.add_argument('--contract',required=True,type=Path);parser.add_argument('--contract-sha256',required=True);parser.add_argument('--output',required=True,type=Path)
    parser.add_argument('--shape-budget-m',required=True,type=float);parser.add_argument('--normal-limit-degrees',required=True,type=float)
    parser.add_argument('--triangulation',choices=('whole_star','profile_chord'),default='whole_star');args=parser.parse_args(argv)
    try:receipt=run_profile_cli(args.contract,args.contract_sha256,args.output,shape_budget_m=args.shape_budget_m,normal_limit_degrees=args.normal_limit_degrees,triangulation=args.triangulation)
    except (ValueError,KeyError,FileExistsError)as error:
        print(json.dumps(dict(status='REJECTED',reason=str(error),output_admitted=False)),file=sys.stderr);return 2
    print(json.dumps(receipt,indent=2));return 0


if __name__=='__main__':raise SystemExit(main())
