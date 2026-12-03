"""Replay hash-bound Office reviewed cores as SEPARATE new receiver proposals.

No Unity scene or donor mutation, no host reconstruction of the full model,
no unwrap/bake. Complete donor snapshots accompany the new geometry.
"""
from pathlib import Path
import argparse,json,sys
import numpy as np
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT/'src'))
from structure_proxy.io import load_mesh,sha256
from structure_proxy.model import plain
from structure_proxy.channel_roles import ChannelRoles
from structure_proxy.band_recognizer import BandFrame,BandSettings
from structure_proxy.bake_abstraction import AbstractionMode,ReceiverEnvelope,build_new_receivers,write_receiver_batch


def main():
    ap=argparse.ArgumentParser();ap.add_argument('output',type=Path);a=ap.parse_args();out=a.output.resolve();out.mkdir(parents=True,exist_ok=False)
    fixture=ROOT/'tests/fixtures';path=fixture/'source-with-seams-v2.npz';expected='baf3464bc353ad1a8a6143ed9d73df6a84539bf27c876ca123ffd96826d6a60c'
    donor=load_mesh(path,expected_sha256=expected);before=donor.digest();regions=json.loads((fixture/'cornice-analysis-regions.json').read_text())['regions']
    roles=ChannelRoles(provenance_vertex_fields=('owner_ids','uv0_present','uv0_final','uv2_present','uv2_final','normal_imported','normal_recalculated'),required_corner_channels=('uv','uv2','corner_normals'),presence_masks=(('uv','uv0_present'),('uv2','uv2_present'),('corner_normals','normal_imported')),require_materials=True)
    diagonal=float(np.linalg.norm(np.ptp(donor.vertices,axis=0)));envelope=ReceiverEnvelope(diagonal*.002,diagonal*.02);summaries=[]
    for region in regions:
        batch=build_new_receivers(donor,mode=AbstractionMode.NEW_GEOMETRY_FOR_BAKE,frame=BandFrame(**region['frame']),recognition_settings=BandSettings(**region['settings']),envelope=envelope,donor_channel_roles=roles,face_ids=region['source_faces'],donor_normal_channel='corner_normals')
        folder=out/('plane-'+str(region['id']));manifest=write_receiver_batch(batch,folder)
        restored=load_mesh(folder/'donor.npz',expected_sha256=manifest['donor_snapshot']['sha256'])
        if restored.digest()!=donor.digest():raise RuntimeError('Donor roundtrip changed channels or geometry')
        summaries.append(dict(region=region['id'],new_receiver_count=len(batch.receivers),new_triangles=sum(len(r.mesh.faces)for r in batch.receivers),
            receivers=[dict(content_sha256=r.mesh.digest(),source_core_interval=r.report['finite_support_proof']['core_interval'],
               source_depth_range=r.report['finite_support_proof']['source_depth_range'],receiver_plane_depth=r.report['receiver_plane_depth'],
               bounded_shift=r.report['finite_support_proof']['maximum_source_to_receiver_distance'],projected_coverage=r.report['finite_support_proof']['projected_receiver_coverage'],
               qualified_donor_faces=r.report['qualified_donor_source_faces'],required_structural_faces=r.report['required_structural_source_faces'],
               rejected_mapping_breakdown=dict(perpendicular=sum(abs(q['normal_angle_degrees']-90)<1e-8 and q['geometric_projection_status']=='rejected'for q in r.report['per_source_face_mapping']),
                   front_zero_clipped_area=sum(q['normal_angle_degrees']<1e-8 and q['clipped_source_area']<=1e-14 and q['geometric_projection_status']=='rejected'for q in r.report['per_source_face_mapping'])))for r in batch.receivers],
            overlap_conflicts=batch.report['receiver_overlap_conflicts'],rejected_receivers=batch.report['rejected_receivers'],full_donor_roundtrip_equal=True))
    if donor.digest()!=before or sha256(path)!=expected:raise RuntimeError('Donor changed')
    report=dict(schema='structure-proxy.receiver-replay.v1',mode=AbstractionMode.NEW_GEOMETRY_FOR_BAKE.value,source_npz_sha256=expected,donor_content_sha256=before,
        reviewed_regions_sha256=sha256(fixture/'cornice-analysis-regions.json'),source_diagonal=diagonal,
        explicit_normal_departure_budget=diagonal*.002,explicit_host_offset_budget=diagonal*.02,
        regions=summaries,new_receiver_count=sum(q['new_receiver_count']for q in summaries),new_triangles=sum(q['new_triangles']for q in summaries),
        donor_unchanged=True,required_unwrap_and_bake=True,render_validated=False,bake_validated=False,
        source_seam_preserving_simplification=False,full_host_regeneration_performed=False,whole_model_assembly_performed=False,
        limitations=['Only exact source-covered restricted cores become separate candidate receivers.',
                    'Upward/perpendicular donor faces are not qualified for a vertical receiver; retain structural geometry or provide separate receivers.',
                    'Original r28 host geometry is not reconstructed or replaced; unsupported ends remain unresolved.',
                    'Receiver overlap conflicts, material asset resolution, view tests, unwrap and bake remain pending.'])
    (out/'summary.json').write_text(json.dumps(plain(report),indent=2),encoding='utf-8');print(json.dumps(plain(report),indent=2))

if __name__=='__main__':main()
