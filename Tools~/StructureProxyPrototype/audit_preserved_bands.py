"""Audited finite band/graph reports only; never runs a host generator."""
from pathlib import Path
import argparse,json,hashlib,sys
import numpy as np
from shapely import wkt
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT/'src'))
from structure_proxy.io import load_raw_mesh,load_mesh,sha256
from structure_proxy.model import MeshData,plain
from structure_proxy.analysis_adjacency import analyze_chart_boundaries
from structure_proxy.channel_roles import ChannelRoles,analyze_with_channel_roles
from structure_proxy.patch_contact_graph import build_patch_contact_graph
from structure_proxy.band_recognizer import BandFrame,BandSettings,recognize_bands


def main():
    ap=argparse.ArgumentParser();ap.add_argument('output',type=Path);ap.add_argument('--restricted-core',action='store_true');ap.add_argument('--source-with-seams',type=Path);ap.add_argument('--source-with-seams-sha256');a=ap.parse_args();out=a.output.resolve();out.mkdir(parents=True,exist_ok=False)
    f=ROOT/'tests/fixtures';names=['reviewed-source.bin','reviewed-metadata.json','host-network.json','host-r28-reference-report.json']
    hashes={name:sha256(f/name)for name in names}
    metadata=json.loads((f/'reviewed-metadata.json').read_text());net=json.loads((f/'host-network.json').read_text());reference=json.loads((f/'host-r28-reference-report.json').read_text())
    if metadata['GeometrySha256'].lower()!=hashes['reviewed-source.bin']:raise ValueError('Metadata geometry binding mismatch')
    raw=load_raw_mesh(f/'reviewed-source.bin',expected_sha256=hashes['reviewed-source.bin'])
    if len(metadata['FaceMaterials'])!=len(raw.faces):raise ValueError('Material field length mismatch')
    # The capture producer explicitly used geometryOnly:true; all-zero material
    # labels are placeholders. Do not pass them as real material channel values.
    channels=dict(materials=dict(field_present=True,status='geometry-only placeholder, not actual assignment',validated=False),
                  uv=dict(field_present=False,status='not exported; original asset may have UV',validated=False),
                  normals=dict(field_present=False,status='not exported; geometric face normals only',validated=False))
    source=MeshData(raw.vertices,raw.faces,provenance=dict(raw_file_sha256=hashes['reviewed-source.bin'],metadata_sha256=hashes['reviewed-metadata.json'],channels=channels))
    roles=ChannelRoles()
    if a.source_with_seams is not None:
        rich=load_mesh(a.source_with_seams,expected_sha256=a.source_with_seams_sha256)
        if not np.array_equal(rich.vertices,raw.vertices) or not np.array_equal(rich.faces,raw.faces):raise ValueError('Rich source indices/positions disagree with frozen geometry')
        if rich.provenance['geometry_file_sha256']!=hashes['reviewed-source.bin'] or rich.provenance['original_metadata_sha256']!=hashes['reviewed-metadata.json']:raise ValueError('Rich source provenance binding mismatch')
        channels=dict(materials=dict(legacy_field_present=True,legacy_status='geometry-only placeholder',real_assignment_available=True,status='verified effective renderer slots',identities=len(rich.provenance['material_dictionary'])),
            uv0=dict(field_present=True,status='verified captured stream',known_vertices=int(np.sum(rich.vertex_attributes['uv0_present']))),
            uv2=dict(field_present=True,status='presence mask controls unknown entries',known_vertices=int(np.sum(rich.vertex_attributes['uv2_present'])),unknown_vertices=int(np.sum(rich.vertex_attributes['uv2_present']==0))),
            normals=dict(field_present=True,status=rich.provenance['normal_origin'],recalculated_vertices=int(np.sum(rich.vertex_attributes['normal_recalculated']))))
        provenance=plain(rich.provenance);provenance.update(channels=channels,raw_file_sha256=hashes['reviewed-source.bin'],source_with_seams_sha256=a.source_with_seams_sha256)
        source=MeshData(rich.vertices,rich.faces,rich.origin,rich.materials,rich.corner_attributes,rich.vertex_attributes,rich.face_attributes,provenance,rich.lineage,rich.face_labels)
        roles=ChannelRoles(provenance_vertex_fields=('owner_ids','uv0_present','uv0_final','uv2_present','uv2_final','normal_imported','normal_recalculated'),required_corner_channels=('uv','uv2','corner_normals'),presence_masks=(('uv','uv0_present'),('uv2','uv2_present'),('corner_normals','normal_imported')),require_materials=True)
        hashes['source-with-seams-input']=sha256(a.source_with_seams)
    before=source.digest();planar=analyze_with_channel_roles(source,roles);world=source.triangles;diag=float(np.linalg.norm(np.ptp(source.vertices,axis=0)));origin=np.array(net['origin']);up=np.array([metadata['Up'][k]for k in 'xyz']);up/=np.linalg.norm(up)
    (out/'planar-analysis.json').write_text(json.dumps(plain(planar.report),indent=2),encoding='utf-8')
    summaries=[]
    for item in reference['planes']:
        plane=next(q for q in net['planes']if q['id']==item['plane']);normal=np.array(plane['normal']);host_normal=normal*item['sourceOrientationSign'];basis=np.array(plane['basis']);frame=BandFrame(origin+normal*plane['distance'],up,host_normal)
        domain=wkt.loads(item['hostDomainWkt']);polys=list(domain.geoms)if hasattr(domain,'geoms')else[domain]
        points=np.concatenate([np.array(q.exterior.coords)for q in polys])@basis.T+normal*plane['distance']+origin
        local=(points-np.array(frame.origin))@frame.matrix;low=local.min(0);high=local.max(0)
        height_window=(float(high[1]-diag*.02),float(high[1]+diag*.04));lateral_window=(float(low[0]-diag*.05),float(high[0]+diag*.05));depth_window=(-diag*.02,diag*.02)
        settings=BandSettings(height_window,lateral_window,depth_window,float(high[1]),max(diag*.1,float(high[0]-low[0])*.2),diag*.04,diag*.04,allow_restricted_lateral_core=a.restricted_core)
        projected=(world-np.array(frame.origin))@frame.matrix
        ids=np.flatnonzero((projected[:,:,1].min(1)>=height_window[0])&(projected[:,:,1].max(1)<=height_window[1])&
             (projected[:,:,2].min(1)>=depth_window[0])&(projected[:,:,2].max(1)<=depth_window[1])&
             (projected[:,:,0].max(1)>=lateral_window[0])&(projected[:,:,0].min(1)<=lateral_window[1]))
        graph=build_patch_contact_graph(source,face_ids=ids,planar_analysis=planar,channel_roles=roles);bands=recognize_bands(source,graph,frame,settings)
        prefix='plane-'+str(plane['id'])
        (out/(prefix+'-graph.json')).write_text(json.dumps(dict(nodes=plain(graph.nodes),contacts=plain(graph.contacts),report=plain(graph.report)),indent=2),encoding='utf-8')
        (out/(prefix+'-bands.json')).write_text(json.dumps(plain(bands),indent=2),encoding='utf-8')
        summary=dict(plane_id=plane['id'],selected_source_faces=len(ids),planar_patches=len(graph.nodes),finite_contacts=len(graph.contacts),
           graph_rejections=len(graph.report['rejected_contacts']),physical_contacts_with_known_seams=sum(q['channel_status']['seam_status']=='discontinuous' for q in graph.contacts),physical_contacts_with_unknown_required_channels=sum(q['channel_status']['first_detected_conflict'] is not None and q['channel_status']['seam_status']=='unknown' for q in graph.contacts),accepted_band_groups=[dict(patches=q['patches'],normal_sequence=q['normal_sequence'],source_faces=q['source_faces'],finite_common_span=q['finite_common_span'],finite_common_intervals=q['finite_common_intervals'],core_restriction=q['core_restriction'],interface_coverage_fraction=q['interface_coverage_fraction'])for q in bands['accepted_groups']],
           rejected_band_groups=[dict(patches=q['patches'],normal_sequence=q['normal_sequence'],finite_common_span=q['finite_common_span'],interface_coverage_fraction=q['interface_coverage_fraction'],rejected_gates=q['rejected_gates'])for q in bands['rejected_groups']],
           rejected_nodes=plain(bands['rejected_nodes']),reviewed_region_derivation='Explicit frame and height/depth/lateral window from hash-bound upstream host support report; no owner/face whitelist in recognizer.')
        summaries.append(plain(summary))
    unchanged=before==source.digest()and all(hashes[name]==sha256(f/name)for name in names) and (a.source_with_seams is None or hashes['source-with-seams-input']==sha256(a.source_with_seams))
    summary=dict(status='AUDITED_GEOMETRIC_BANDS_ONLY_NO_HOST_REGENERATION',input_hashes=hashes,source_content_sha256=before,input_unchanged=unchanged,
       channels=channels,planar_analysis_links=len(planar.links),regions=summaries,
       limits=['Legacy material field is a placeholder. Only the verified rich capture, when supplied, provides real channels; UV2 masks still fail closed.',
              'Accepted geometric groups do not authorize source seam removal, host replacement or output sewing.',
              'Unknown source fan/owner connectivity is not inferred. University indexed1348 vs legacy74 remains independent evidence.'])
    if not unchanged:raise RuntimeError('Audit input changed')
    (out/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
    print(json.dumps({k:v for k,v in summary.items()if k!='regions'},indent=2))
    print(json.dumps([dict(plane=q['plane_id'],faces=q['selected_source_faces'],patches=q['planar_patches'],contacts=q['finite_contacts'],accepted=len(q['accepted_band_groups']),rejected=len(q['rejected_band_groups']))for q in summaries],indent=2))

if __name__=='__main__':main()
