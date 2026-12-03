"""EXPLICIT new receiver geometry for future unwrap/bake; never source simplification.

The full donor MeshData is retained unchanged, including UV/material/normal data,
mask and chart provenance. A separate geometry-only analysis view may traverse
physical source seams. New receiver meshes contain no fabricated transferred
attributes. Render/bake validation and scene assembly are deliberately absent.
"""
from __future__ import annotations
from dataclasses import dataclass,asdict
from enum import Enum
from pathlib import Path
import hashlib,json,math
import numpy as np
from shapely.geometry import Polygon,box
from shapely.ops import unary_union
from .model import MeshData,StageResult,plain,freeze
from .io import snapshot_bytes,module_hashes
from .channel_roles import ChannelRoles
from .patch_contact_graph import build_patch_contact_graph
from .band_recognizer import recognize_bands


class AbstractionMode(str,Enum):
    STRICT_ATTRIBUTE_PRESERVING='strict-attribute-preserving'
    NEW_GEOMETRY_FOR_BAKE='new-geometry-for-bake'


@dataclass(frozen=True)
class ReceiverEnvelope:
    maximum_normal_departure:float
    maximum_offset_from_host:float
    plane_placement:str='minimax-source-depth'
    maximum_donor_normal_angle_degrees:float=5.
    def __post_init__(self):
        for name in ('maximum_normal_departure','maximum_offset_from_host'):
            if not math.isfinite(getattr(self,name))or getattr(self,name)<0:raise ValueError('Invalid explicit '+name)
        if not math.isfinite(self.maximum_donor_normal_angle_degrees) or not 0<=self.maximum_donor_normal_angle_degrees<90:raise ValueError('Donor normal-angle gate must be inside [0,90) degrees')
        if self.plane_placement!='minimax-source-depth':raise ValueError('Unsupported receiver placement policy')


@dataclass(frozen=True)
class ReceiverBatch:
    donor:MeshData
    receivers:tuple
    report:dict
    def __post_init__(self):
        object.__setattr__(self,'receivers',tuple(self.receivers));object.__setattr__(self,'report',freeze(self.report))


def _clip_lateral(polygon,threshold,keep_greater):
    result=[]
    for a,b in zip(polygon,np.roll(polygon,-1,axis=0)):
        sa=(a[0]-threshold)*(1 if keep_greater else -1);sb=(b[0]-threshold)*(1 if keep_greater else -1)
        if sa>=0:result.append(a)
        if (sa>=0)!=(sb>=0):result.append(a+(b-a)*sa/(sa-sb))
    return np.array(result).reshape(-1,3)


def build_new_receivers(donor:MeshData,*,mode:AbstractionMode,frame,recognition_settings,envelope:ReceiverEnvelope,
                        donor_channel_roles=ChannelRoles(),face_ids=None,donor_normal_channel=None)->ReceiverBatch:
    """Create separate, budgeted receiver proposals over exact source-covered cores.

    The mode argument is required. strict-attribute-preserving does not enter
    this API. Source attributes may have intentional seams; they stay on the
    immutable donor. Geometric projection/envelope evidence is not a bake proof.
    """
    if mode!=AbstractionMode.NEW_GEOMETRY_FOR_BAKE:raise ValueError('strict mode cannot synthesize new receivers; use the unchanged cleanup/network APIs')
    if not recognition_settings.allow_restricted_lateral_core:raise ValueError('Explicit source-covered restricted-core analysis must be enabled')
    donor_channel_roles.validate(donor);before=donor.digest()
    if donor_normal_channel is not None and (donor_normal_channel not in donor.corner_attributes or donor.corner_attributes[donor_normal_channel].shape!=(len(donor.faces),3,3)):raise ValueError('Explicit donor normal channel must be a (F,3,3) corner field')
    geometry=MeshData(donor.vertices,donor.faces,donor.origin,provenance=dict(role='geometry-only analysis view, not donor replacement',immutable_donor_content_sha256=before),lineage=donor.lineage,face_labels=donor.face_labels)
    graph=build_patch_contact_graph(geometry,face_ids=face_ids)
    recognition=recognize_bands(geometry,graph,frame,recognition_settings)
    donor_graph=build_patch_contact_graph(donor,face_ids=face_ids,channel_roles=donor_channel_roles)
    source_local=(donor.triangles-np.array(frame.origin))@frame.matrix
    receivers=[];rejected=[]
    for band_id,band in enumerate(recognition['accepted_groups']):
        ids=list(band['source_faces']);x0,x1=band['finite_common_intervals'][0];clipped=[];used=[]
        for i in ids:
            poly=_clip_lateral(source_local[i],x0,True)
            if len(poly):poly=_clip_lateral(poly,x1,False)
            if len(poly)>=3:clipped.append(poly);used.append(i)
        if not clipped:rejected.append(dict(band=band_id,reason='no finite donor support after core clipping'));continue
        points=np.concatenate(clipped);low=points.min(0);high=points.max(0);depth=float((low[2]+high[2])/2);height0=float(low[1]);height1=float(high[1]);rectangle=box(x0,height0,x1,height1)
        if rectangle.area<=1e-20:rejected.append(dict(band=band_id,reason='degenerate finite receiver footprint'));continue
        per_face=[];qualified=[];structural=[];projected=[]
        for source_face,poly in zip(used,clipped):
            tri=donor.triangles[source_face];cross=np.cross(tri[1]-tri[0],tri[2]-tri[0]);dot=float(np.clip(cross@np.array(frame.host_normal)/max(np.linalg.norm(cross),1e-30),-1,1));angle=float(np.degrees(np.arccos(dot)))
            projected_poly=Polygon(poly[:,:2]);projected_area=float(projected_poly.area)
            clipped_area=float(sum(np.linalg.norm(np.cross(poly[k]-poly[0],poly[k+1]-poly[0]))*.5 for k in range(1,len(poly)-1)))
            degenerate=projected_area<=max(1e-14,clipped_area*1e-10)
            unknown=[];masks=dict(donor_channel_roles.presence_masks)
            if donor_channel_roles.require_materials and donor.materials is None:unknown.append('materials')
            for channel in donor_channel_roles.required_corner_channels:
                if channel not in donor.corner_attributes or (channel in masks and not np.all(donor.vertex_attributes[masks[channel]][donor.faces[source_face]]==1)):unknown.append(channel)
            geometric_pass=bool(not degenerate and angle<=envelope.maximum_donor_normal_angle_degrees+1e-8)
            passes=geometric_pass and not unknown
            captured_angles=None
            if donor_normal_channel is not None:
                field=donor.corner_attributes[donor_normal_channel][source_face];length=np.linalg.norm(field,axis=1)
                captured_angles=[None if l<=1e-20 else float(np.degrees(np.arccos(np.clip(n@np.array(frame.host_normal)/l,-1,1))))for n,l in zip(field,length)]
            per_face.append(dict(angle_basis='geometric source triangle normal; captured imported-normal angles reported separately',source_face=source_face,original_source_face_ids=list(donor.lineage[source_face]),normal_dot=dot,normal_angle_degrees=angle,
                projected_area=projected_area,clipped_source_area=clipped_area,projected_area_fraction=projected_area/max(clipped_area,1e-30),projected_area_degenerate=degenerate,
                geometric_projection_status='qualified' if passes else 'pending' if geometric_pass and unknown else 'rejected',unavailable_required_channels=unknown,bake_status='pending' if passes else 'pending-missing-source-channel' if geometric_pass and unknown else 'not-qualified-for-this-receiver',
                disposition='candidate donor pending bake/view/material validation' if passes else 'retain structural geometry or create separate receiver',
                captured_normal_angles_degrees=captured_angles,normals_recalculated=False))
            if passes:qualified.append(source_face);projected.append(projected_poly)
            else:structural.append(source_face)
        domain=unary_union(projected);missing=float(rectangle.difference(domain).area)
        departure=float(np.max(abs(points[:,2]-depth)));offset=abs(depth)
        if departure>envelope.maximum_normal_departure+1e-10 or offset>envelope.maximum_offset_from_host+1e-10:
            rejected.append(dict(band=band_id,reason='explicit receiver envelope exceeded',maximum_normal_departure=departure,offset_from_host=offset,budget=asdict(envelope)));continue
        if missing>max(1e-10,rectangle.area*1e-9):rejected.append(dict(band=band_id,reason='receiver finite projection lacks complete qualified donor support',unsupported_area=missing,unavailable_required_channels=sorted({x for q in per_face for x in q['unavailable_required_channels']}),per_source_face_mapping=per_face));continue
        local=np.array([[x0,height0,depth],[x1,height0,depth],[x1,height1,depth],[x0,height1,depth]])
        world=local@frame.matrix.T+np.array(frame.origin);faces=np.array([[0,1,2],[0,2,3]])
        raw_faces=tuple(sorted({j for i in used for j in donor.lineage[i]}))
        provenance=dict(schema='structure-proxy.new-receiver.v1',mode=mode.value,donor_content_sha256=before,
            source_face_ids=used,source_original_face_ids=raw_faces,source_patch_ids=list(band['patches']),
            attributes_transferred=False,required_unwrap_and_bake=True)
        mesh=MeshData(world,faces,provenance=provenance,lineage=(raw_faces,raw_faces))
        seams=[plain(c)for c in donor_graph.contacts if c['channel_status'].get('first_detected_conflict')and all(h['face']in ids for h in c['halfedges'])]
        normal_dots=[]
        for i in used:
            tr=donor.triangles[i];cross=np.cross(tr[1]-tr[0],tr[2]-tr[0]);normal_dots.append(float(cross@np.array(frame.host_normal)/max(np.linalg.norm(cross),1e-30)))
        report=dict(stage='new-geometry-for-bake-receiver',schema='structure-proxy.new-receiver.v1',mode=mode.value,
           donor_content_sha256=before,source_face_ids=used,source_original_face_ids=raw_faces,source_patch_ids=list(band['patches']),qualified_donor_source_faces=qualified,required_structural_source_faces=structural,per_source_face_mapping=per_face,
           source_band=plain(band),frame=asdict(frame),envelope=asdict(envelope),receiver_plane_depth=depth,
           finite_support_proof=dict(contract='100% finite projected donor support plus explicit bounded depth envelope; not literal raw-plane equality',
                coverage_uses_only_angle_qualified_nondegenerate_faces=True,projected_receiver_area=float(rectangle.area),unsupported_projected_area=missing,projected_receiver_coverage=1-missing/rectangle.area,
                maximum_source_to_receiver_distance=departure,maximum_receiver_to_source_plane_distance_bound=departure,
                offset_from_host=offset,core_interval=[x0,x1],source_height_range=[height0,height1],source_depth_range=[float(low[2]),float(high[2])],
                donor_normal_dot_receiver_min=min(normal_dots),donor_normal_dot_receiver_max=max(normal_dots)),
           retained_donor_seam_contacts=seams,source_indices_changed=False,source_attributes_changed=False,
           source_seam_preserving_simplification=False,attributes_transferred=False,required_unwrap_and_bake=True,
           render_validated=False,bake_validated=False,material_assets_resolved_for_bake=False,
           limitations=['New receiver geometry, not a seam-preserving edit of source.',
                       'Projected support and plane distance do not establish view-dependent bake correctness. Perpendicular/degenerate source faces are NOT qualified donors.',
                       'No unsupported end fill, no automatic receiver sewing or whole-model assembly.'])
        receivers.append(StageResult(mesh,report))
    overlaps=[]
    for i,left in enumerate(receivers):
        for j in range(i+1,len(receivers)):
            right=receivers[j]
            if abs(left.report['receiver_plane_depth']-right.report['receiver_plane_depth'])>1e-8:continue
            a=(left.mesh.triangles-np.array(frame.origin))@frame.matrix;b=(right.mesh.triangles-np.array(frame.origin))@frame.matrix
            aa=unary_union([Polygon(t[:,:2])for t in a]);bb=unary_union([Polygon(t[:,:2])for t in b]);area=float(aa.intersection(bb).area)
            if area>1e-10:overlaps.append(dict(receivers=[i,j],projected_overlap_area=area,action='requires separate assembly decision; no automatic union or clipping'))
    if donor.digest()!=before:raise RuntimeError('Immutable donor changed')
    report=dict(schema='structure-proxy.receiver-batch.v1',mode=mode.value,donor_content_sha256=before,
       donor_source_provenance=plain(donor.provenance),donor_channel_roles=asdict(donor_channel_roles),
       donor_arrays_preserved=True,donor_vertex_count=len(donor.vertices),donor_face_count=len(donor.faces),
       geometry_analysis_content_sha256=geometry.digest(),recognition=plain(recognition),new_receiver_count=len(receivers),
       rejected_receivers=rejected,structural_geometry_retention_required=any(bool(r.report['required_structural_source_faces'])for r in receivers),
       required_structural_source_faces=sorted({i for r in receivers for i in r.report['required_structural_source_faces']}),
       per_receiver_donor_mapping_required=True,retained_donor_seam_contacts=sum(bool(c['channel_status'].get('first_detected_conflict'))for c in donor_graph.contacts),
       source_seam_preserving_simplification=False,source_topology_weld_performed=False,
       required_unwrap_and_bake=True,render_validated=False,bake_validated=False,material_assets_resolved_for_bake=False,
       whole_model_assembly_performed=False,receiver_outputs_are_separate=True,receiver_overlap_conflicts=overlaps,assembly_admitted=False,
       status='NEW_RECEIVER_PROPOSALS_REQUIRE_UNWRAP_BAKE_AND_VIEW_QA')
    return ReceiverBatch(donor,tuple(receivers),report)


def write_receiver_batch(batch:ReceiverBatch,destination):
    """Write a NEW receiver bundle with complete donor snapshot and explicit schema.

    Each receiver remains separate; no across-receiver coordinate merge or hidden
    overwrite occurs. The final contract.json is the completion marker.
    """
    path=Path(destination);path.mkdir(parents=True,exist_ok=False)
    donor_bytes=snapshot_bytes(batch.donor);(path/'donor.npz').write_bytes(donor_bytes);entries=[]
    for i,result in enumerate(batch.receivers):
        name=f'receiver-{i:03d}.npz';data=snapshot_bytes(result.mesh);(path/name).write_bytes(data)
        report=plain(result.report);report['npz_sha256']=hashlib.sha256(data).hexdigest();report_name=f'receiver-{i:03d}.json'
        report_bytes=json.dumps(report,indent=2,allow_nan=False).encode('utf-8');(path/report_name).write_bytes(report_bytes)
        entries.append(dict(path=name,sha256=report['npz_sha256'],report=report_name,report_sha256=hashlib.sha256(report_bytes).hexdigest(),content_sha256=result.mesh.digest()))
    contract=plain(batch.report);contract.update(donor_snapshot=dict(path='donor.npz',sha256=hashlib.sha256(donor_bytes).hexdigest()),
        receiver_snapshots=entries,module_sha256=module_hashes())
    (path/'contract.json').write_text(json.dumps(contract,indent=2),encoding='utf-8')
    return contract
