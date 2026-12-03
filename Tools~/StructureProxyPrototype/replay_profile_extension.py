"""Replay the reviewed single-component fixture through the generic profile CLI API.

No supplied ring/role map is read. All source inputs and each new output directory
are hash-bound/exclusive. Frozen diagnostics remain untouched.
"""
import argparse,json,sys
from pathlib import Path
import numpy as np
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT/'src'))
from structure_proxy.profile_cli import run_profile_cli
from structure_proxy.io import sha256,load_mesh


def oriented_triangles(vertices,faces):
    result=[]
    for triangle in vertices[faces]:
        points=[tuple(map(float,p))for p in triangle];result.append(min(tuple(points[i:]+points[:i])for i in range(3)))
    return sorted(result)


def main():
    p=argparse.ArgumentParser();p.add_argument('output',type=Path);a=p.parse_args();out=a.output.resolve();out.mkdir(parents=True,exist_ok=False)
    fixture=ROOT/'tests/fixtures/profile-extension';contract=fixture/'component-contract.json';expected='2462411ad9d51b9623b8002b43ec0eb84caf081e2a497c08b91632ef6d82bd65'
    assert sha256(contract)==expected;inputs=json.loads(contract.read_text())['inputs'];before={k:sha256(fixture/v['path'])for k,v in inputs.items()};rows=[]
    for budget,count,name in ((0.,256,'0.0'),(.025,240,'0.025'),(.05,220,'0.05')):
        folder=out/('budget-'+name);receipt=run_profile_cli(contract,expected,folder,shape_budget_m=budget,normal_limit_degrees=75.,triangulation='whole_star')
        result=load_mesh(folder/'candidate.npz',expected_sha256=receipt['output_snapshot_sha256']);report=json.loads((folder/'candidate.json').read_text());gold=np.load(fixture/('golden-profile-'+name+'.npz'))
        same=oriented_triangles(result.vertices+result.origin,result.faces)==oriented_triangles(gold['vertices'],gold['faces']);assert len(result.faces)==count
        assert report['passed_geometric_contact_gates']and report['reference_exterior_scan']['scan_complete']and report['candidate_exterior_scan']['scan_complete']
        assert (folder/'original-source-archive.npz').read_bytes()==(fixture/'original-indexed-source-evidence.npz').read_bytes()
        rows.append(dict(budget_m=budget,triangles=len(result.faces),used_vertices=len(result.vertices),npz_sha256=receipt['output_snapshot_sha256'],content_sha256=result.digest(),
            literal_oriented_triangle_multiset_matches_diagnostic_baseline=same,surface=report['metric']['surface'],topology=report['output_topology'],
            finite_contacts=report['mandatory_contact_proof']['finite_segments_preserved'],exact_endpoints=report['mandatory_contact_proof']['endpoints_preserved'],
            full_source_faces=report['candidate_exterior_scan']['full_source_face_count'],exterior_pairs=report['candidate_exterior_scan']['broadphase_pairs'],
            new_or_changed_contacts=report['candidate_exterior_scan']['new_or_changed_contact_count'],unallowed_self_intersections=report['self_intersection_audit']['unallowed_count'],
            ledge_policy=report['ledge_policy'],same_height_ledge_knots=report['same_height_ledge_knots'],original_source_archive_byte_identical=True,
            receiver_channels_transferred=False,bake_validated=False))
        print('budget',budget,'triangles',len(result.faces),'golden_literal_geometry_equal',same,flush=True)
    after={k:sha256(fixture/v['path'])for k,v in inputs.items()};assert before==after
    summary=dict(schema='structure-proxy.profile-replay.v1',input_contract_sha256=expected,input_hashes_before=before,input_hashes_after=after,
        results=rows,ring_profile_or_legacy_role_map_consumed=False,original_source_files_unchanged=True,automatic_component_or_axis_discovery=False,
        whole_building_generation=False,render_validated=False,bake_validated=False,scope='Single reviewed component and source-derived ring-chain, exact provided-source contact scan; not whole University or a 5000-triangle solver.')
    (out/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')


if __name__=='__main__':main()
