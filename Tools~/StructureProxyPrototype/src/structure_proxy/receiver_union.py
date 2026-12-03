"""Explicit finite union of NEW receivers, never an edit of the donor mesh.

Output is deliberately single-covered. Original source multiplicity and both
attribution alternatives are retained as provenance, not transferred UVs.
"""
from enum import Enum
import math
import numpy as np
from shapely.geometry import Polygon,mapping
from shapely.ops import unary_union,triangulate
from .model import MeshData,StageResult,plain
from .channel_roles import ChannelRoles
from .band_recognizer import BandFrame
from .receiver_overlap_audit import audit_receiver_overlap,contract_sha256,_domain,_local_triangles,_vertices,_affine_values


class ReceiverUnionMode(str,Enum):
    NEW_GEOMETRY_FINITE_UNION='new-geometry-finite-union'


def assemble_new_receiver_union(donor,left,right,*,mode,contract,expected_contract_sha256):
    """Return a separate geometry-only candidate bound to an independently replayed audit.

    The full receiver domains are rechecked against actual finite donor triangles,
    including outside their overlap. No bbox/hull fill, source welding, attribution
    winner or baked/render-ready status is inferred. Holes/disjoint unions are not
    supported by this restricted adapter.
    """
    if mode!=ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION:raise ValueError('An explicit new-geometry union mode is required; strict source edits are unsupported')
    if contract_sha256(contract)!=expected_contract_sha256:raise ValueError('Overlap contract hash mismatch')
    audit=audit_receiver_overlap(donor,left,right,channel_roles=ChannelRoles(**plain(contract['channel_roles'])),tolerance=contract['tolerance'])
    if contract_sha256(audit)!=expected_contract_sha256:raise ValueError('Overlap contract does not match recomputed finite evidence')
    if not audit['geometry_union_eligible']:raise ValueError('Overlap is ineligible for geometry-only union: '+audit['status'])
    frame=BandFrame(**audit['frame']);depth=float(audit['receiver_plane_depths'][0]);donor_local=_local_triangles(donor,frame);source_before=donor.digest();inputs=(left,right)
    domains=[_domain(_local_triangles(r.mesh,frame))[0]for r in inputs];union=unary_union(domains);area_tol=max(1e-12,union.area*1e-10)
    if union.geom_type!='Polygon'or len(union.interiors):raise ValueError('Restricted union requires one connected finite polygon without holes')
    per_receiver=[];finite_source={}
    for side,(r,domain)in enumerate(zip(inputs,domains)):
        finite=[];total=0.;departure=0.
        own_frame=BandFrame(**plain(r.report['frame']));own_check=audit['receiver_own_frame_checks'][side]
        domain_points=_vertices(domain)
        output_world=np.column_stack([domain_points,np.full(len(domain_points),depth)])@frame.matrix.T+np.array(frame.origin)
        output_own=(output_world-np.array(own_frame.origin))@own_frame.matrix
        output_offset=float(np.max(abs(output_own[:,2])))
        budget=float(r.report['envelope']['maximum_normal_departure']);offset=float(r.report['envelope']['maximum_offset_from_host'])
        if not math.isfinite(budget)or budget<0 or not math.isfinite(offset)or offset<0:raise ValueError('Invalid explicit receiver envelope')
        for i in r.report['qualified_donor_source_faces']:
            triangle=donor_local[i];poly=Polygon(triangle[:,:2]).intersection(domain)
            if poly.area<=0:continue
            finite.append(poly);total+=poly.area;coords=_vertices(poly);z=np.column_stack([coords,np.ones(len(coords))])@_affine_values(triangle,triangle[:,2])
            source_world=np.column_stack([coords,z.ravel()])@frame.matrix.T+np.array(frame.origin)
            receiver_world=np.column_stack([coords,np.full(len(coords),depth)])@frame.matrix.T+np.array(frame.origin)
            source_own=(source_world-np.array(own_frame.origin))@own_frame.matrix
            receiver_own=(receiver_world-np.array(own_frame.origin))@own_frame.matrix
            departure=max(departure,float(np.max(abs(source_own[:,2]-receiver_own[:,2]))));finite_source.setdefault(i,[]).append(poly)
        support=unary_union(finite);missing=float(domain.difference(support).area);excess=max(0.,float(total-support.area))
        if missing>area_tol or excess>area_tol:raise ValueError('Receiver full finite donor coverage/multiplicity proof failed')
        if departure>budget+audit['tolerance']or output_offset>offset+audit['tolerance']or own_check['maximum_absolute_offset_from_host']>offset+audit['tolerance']:raise ValueError('Receiver source envelope exceeded outside/inside overlap')
        per_receiver.append(dict(input_receiver=side,own_host_frame=plain(r.report['frame']),input_offset_in_own_host_frame=own_check['maximum_absolute_offset_from_host'],output_offset_in_own_host_frame=output_offset,finite_area=float(domain.area),unsupported_area=missing,donor_overlap_excess_area=excess,
            maximum_qualified_source_to_receiver_distance=departure,explicit_normal_departure_budget=budget,explicit_host_offset_budget=offset))
    # Triangulate only the true union. Recheck exact finite coverage and multiplicity;
    # a hull or triangulation failing these proofs is rejected, never clipped silently.
    triangles=[t for t in triangulate(union)if union.covers(t)]
    if not triangles:raise ValueError('Finite union triangulation is empty')
    triangles.sort(key=lambda p:tuple(p.bounds)+(p.area,));tri_domain=unary_union(triangles)
    difference=float(union.symmetric_difference(tri_domain).area);sum_area=float(sum(t.area for t in triangles));excess=max(0.,sum_area-tri_domain.area)
    if difference>area_tol or excess>area_tol:raise ValueError('Finite union triangulation coverage/multiplicity failed')
    vertices=[];lookup={};faces=[];lineage=[];face_provenance=[]
    finite_source={i:unary_union(p)for i,p in finite_source.items()}
    for face_id,t in enumerate(triangles):
        coords=np.array(t.exterior.coords)[:-1]
        if len(coords)!=3:raise ValueError('Triangulator returned a nontriangle')
        edge_a=coords[1]-coords[0];edge_b=coords[2]-coords[0]
        if edge_a[0]*edge_b[1]-edge_a[1]*edge_b[0]<0:coords=coords[::-1]
        indices=[]
        for x,y in coords:
            key=(float(x),float(y))
            if key not in lookup:lookup[key]=len(vertices);vertices.append([x,y,depth])
            indices.append(lookup[key])
        faces.append(indices);donors=[]
        for i,p in sorted(finite_source.items()):
            area=float(t.intersection(p).area)
            if area>0:donors.append(dict(source_face=i,finite_projected_area=area,original_source_face_ids=list(donor.lineage[i])))
        if not donors:raise ValueError('Output triangle lacks donor provenance')
        lineage.append(tuple(sorted({k for q in donors for k in q['original_source_face_ids']})))
        face_provenance.append(dict(output_face=face_id,source_alternatives=donors,donor_priority_selected=False))
    source_ids=sorted(finite_source);structural=sorted({i for r in inputs for i in r.report.get('required_structural_source_faces',())})
    world=np.array(vertices)@frame.matrix.T+np.array(frame.origin)
    provenance=dict(schema='structure-proxy.new-receiver-union.v1',mode=mode.value,immutable_donor_content_sha256=source_before,
        input_receiver_content_sha256=audit['input_receiver_content_sha256'],overlap_contract_sha256=expected_contract_sha256,
        qualified_donor_source_faces=source_ids,source_multiplicity_preserved_as_provenance=True,
        output_deliberately_single_covered=True,attributes_transferred=False,required_unwrap_and_bake=True)
    mesh=MeshData(world,np.array(faces,dtype=np.int64),provenance=provenance,lineage=tuple(lineage))
    if donor.digest()!=source_before:raise RuntimeError('Immutable donor changed')
    report=dict(schema='structure-proxy.new-receiver-union.v1',mode=mode.value,donor_content_sha256=source_before,
        input_receiver_content_sha256=audit['input_receiver_content_sha256'],input_receiver_report_sha256=audit['input_receiver_report_sha256'],
        overlap_contract_sha256=expected_contract_sha256,overlap_audit=audit,qualified_donor_source_faces=source_ids,
        required_structural_source_faces=structural,per_output_face_source_alternatives=face_provenance,frame=audit['frame'],receiver_plane_depth=depth,
        finite_union_proof=dict(input_union_polygon=mapping(union),output_area=float(tri_domain.area),input_receiver_area_sum=float(sum(p.area for p in domains)),
             deliberately_removed_receiver_overlap_area=float(sum(p.area for p in domains)-union.area),output_multiplicity_excess_area=excess,
             symmetric_difference_area=difference,maximum_input_plane_adjustment=max(abs(z-depth)for z in audit['receiver_plane_depths']),per_receiver_full_source_proof=per_receiver),
        donor_attribution_ambiguous=audit['donor_attribution_ambiguous'],donor_attribution_status=audit['donor_attribution_status'],
        source_multiplicity_preserved_as_provenance=True,output_deliberately_single_covered=True,donor_priority_selected=False,
        source_seam_preserving_simplification=False,source_indices_changed=False,source_attributes_changed=False,
        attributes_transferred=False,required_unwrap_and_bake=True,render_validated=False,bake_validated=False,
        whole_model_assembly_performed=False,status='GEOMETRY_ONLY_UNION_CANDIDATE_ATTRIBUTION_AND_BAKE_PENDING')
    return StageResult(mesh,report)
