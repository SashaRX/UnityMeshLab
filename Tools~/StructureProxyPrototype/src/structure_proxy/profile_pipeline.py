"""Explicit immutable-source open periodic profile pipeline, not a building solver."""
import json,math
import numpy as np
from .model import MeshData,StageResult,plain
from .profile_chain import extract_profile_chain
from .profile_metric import simplify_profile,topology,surface_bound
from .profile_contacts import verify_source_contacts,protected_profile_knots,verify_profile_contacts,scan_profile_exterior,audit_profile_self_intersections
from .profile_predicates import decode_exact,json_exact


def _source_ids(source):
    if any(len(q)!=1 for q in source.lineage):raise ValueError('Original singleton source lineage required')
    ids=[q[0]for q in source.lineage]
    if len(set(ids))!=len(ids):raise ValueError('Ambiguous source face identity')
    return ids,{fid:i for i,fid in enumerate(ids)}


def _validated_contract(donor,full_source,contract):
    allowed={'schema','mode','inputs','donor_content_sha256','full_source_content_sha256','component_source_face_ids','axis','radial_hint','level_tolerance','geometry_tolerance','contact_origin','finite_contacts','ledge_policy','producer_provenance'}
    if set(contract)-allowed:raise ValueError('Unknown profile contract fields: '+str(sorted(set(contract)-allowed)))
    if contract.get('schema')!='structure-proxy.profile-component.v1':raise ValueError('Unsupported profile contract schema')
    if contract.get('mode')!='new-geometry-profile':raise ValueError('Explicit new-geometry-profile mode required')
    if contract['donor_content_sha256']!=donor.digest()or contract['full_source_content_sha256']!=full_source.digest():raise ValueError('Profile source identity mismatch')
    ids,lookup=_source_ids(donor);full_ids,full_lookup=_source_ids(full_source);body=contract['component_source_face_ids']
    if not body or len(set(body))!=len(body)or any(not isinstance(i,int)or isinstance(i,bool)for i in body)or not set(body)<=set(ids):raise ValueError('Invalid explicit component face set')
    if not set(ids)<=set(full_ids):raise ValueError('Donor source identities not contained by full source')
    actual=donor.triangles;full=full_source.triangles
    if not np.array_equal(actual,full[[full_lookup[i]for i in ids]]):raise ValueError('Donor/full-source literal oriented triangle identity mismatch')
    if contract['ledge_policy']not in ('protect-all-ledge-knots','bounded-feature-approximation'):raise ValueError('Explicit same-height ledge policy required')
    origin=np.asarray(contract['contact_origin'],float)
    if origin.shape!=(3,)or not np.isfinite(origin).all():raise ValueError('Invalid explicit contact coordinate origin')
    contacts=decode_exact(contract['finite_contacts'])
    source_contact_proof=verify_source_contacts(donor,body,contacts,origin=origin)
    return [lookup[i]for i in body],contacts,origin,source_contact_proof


def build_profile_candidate(donor:MeshData,full_source:MeshData,contract,*,shape_budget_m,normal_limit_degrees,triangulation='whole_star'):
    """Extract, simplify and prove one explicit component with complete provided-source scans.

    Shape and normal budgets never relax exact finite contacts. The frame is an
    explicit input hypothesis, not a world-axis/owner selector. All donor channels
    remain separate. No section IDs or precomputed ring correspondence are accepted.
    """
    if not math.isfinite(shape_budget_m)or shape_budget_m<0:raise ValueError('Invalid shape budget')
    if not math.isfinite(normal_limit_degrees)or not 0<=normal_limit_degrees<90:raise ValueError('Invalid explicit normal-angle budget')
    donor_before=donor.digest();full_before=full_source.digest()
    rows,contacts,origin,source_contact_proof=_validated_contract(donor,full_source,contract)
    ref=extract_profile_chain(donor,rows,axis=contract['axis'],radial_hint=contract.get('radial_hint'),level_tolerance=contract['level_tolerance'],geometry_tolerance=contract['geometry_tolerance'])
    ref['face_sources']=[[int(i)]for i in ref['source_face_ids']]
    reference_scan=scan_profile_exterior(full_source,ref['source_face_ids'],ref,contacts,origin=origin)
    if not reference_scan['passed']:raise ValueError('Original reference contact inventory is incomplete or inconsistent with the full-source scan')
    protected=protected_profile_knots(ref,contacts)
    ledge_rings={r for b in ref['report']['bands']if b['same_axial_level']for r in b['rings']}
    if contract['ledge_policy']=='protect-all-ledge-knots':protected.update(int(i)for i in np.flatnonzero(np.isin(ref['uv'][:,1],list(ledge_rings))))
    candidate,metric=simplify_profile(ref,shape_budget_m,protected,normal_limit=normal_limit_degrees,triangulation=triangulation)
    mandatory=verify_profile_contacts(candidate,contacts,origin=origin)
    if not mandatory['passed']:raise ValueError('Candidate lost an exact finite contact segment')
    self_audit=audit_profile_self_intersections(candidate)
    if not self_audit['passed']:raise ValueError('Candidate has an illegal exact finite self-intersection')
    candidate_scan=scan_profile_exterior(full_source,ref['source_face_ids'],candidate,contacts,origin=origin)
    if not candidate_scan['passed']:raise ValueError('Candidate introduced a new/changed/ambiguous exterior contact or lost a mandatory interval')
    used=np.unique(candidate['faces']);remap=np.full(len(candidate['vertices']),-1,np.int64);remap[used]=np.arange(len(used));faces=remap[candidate['faces']]
    retained=set(map(int,used));ledge=[]
    for ring in sorted(ledge_rings):
        original=set(map(int,np.flatnonzero(ref['uv'][:,1]==ring)));remaining=original&retained
        if len(remaining)<3:raise ValueError('Candidate collapsed a same-height ledge ring')
        ledge.append(dict(parameter_ring=ring,original_knots=len(original),retained_knots=len(remaining),removed_knots=sorted(original-remaining),literal_all_knots_preserved=remaining==original))
    if donor.digest()!=donor_before or full_source.digest()!=full_before:raise RuntimeError('Immutable source changed')
    provenance=dict(schema='structure-proxy.new-profile-receiver.v1',mode='new-geometry-profile',donor_content_sha256=donor_before,full_source_content_sha256=full_before,
        source_face_ids=list(map(int,ref['source_face_ids'])),receiver_knots=list(map(int,used)),receiver_knot_donor_vertex_rows=[ref['vertex_raw_ids'][int(i)]for i in used],
        parameter_coordinates_are_texture_uv=False,source_attributes_transferred=False,required_unwrap_and_bake=True)
    mesh=MeshData(candidate['vertices'][used],faces,vertex_attributes={'profile_parameter':candidate['uv'][used]},lineage=tuple(tuple(row)for row in candidate['face_sources']),provenance=provenance)
    report=dict(schema='structure-proxy.new-profile-receiver.v1',mode='new-geometry-profile',passed_geometric_contact_gates=True,
        donor_content_sha256=donor_before,full_source_content_sha256=full_before,component_source_face_ids=list(map(int,ref['source_face_ids'])),
        frame_input=dict(axis=contract['axis'],radial_hint=contract.get('radial_hint')),extraction=ref['report'],metric=metric,source_contact_proof=source_contact_proof,
        mandatory_contact_proof=mandatory,reference_exterior_scan=reference_scan,candidate_exterior_scan=candidate_scan,self_intersection_audit=self_audit,
        output_topology=topology(faces),ledge_policy=contract['ledge_policy'],same_height_ledge_knots=ledge,
        source_material_values=None if donor.materials is None else plain(np.unique(donor.materials[rows])),source_material_labels_preserved_on_donor=True,
        source_channels=dict(vertex=list(donor.vertex_attributes),corner=list(donor.corner_attributes),face=list(donor.face_attributes)),
        original_source_arrays_changed=False,canonical_source_topology=False,source_seam_preserving_simplification=False,
        source_uv_or_shading_normals_transferred=False,parameter_coordinates_are_texture_uv=False,required_unwrap_and_bake=True,render_validated=False,bake_validated=False,
        whole_building_generation=False,scope='One explicit source-derived periodic component and the complete supplied-source exterior scan; not automatic component discovery or a triangle-budget building solver.',
        limitations=['Explicit axial/radial input frame and monotone unbranched convex equal-size rings are required.',
                    'Exact coordinate knot identities are a new receiver hypothesis with source-corner and finite-incidence proof, not a source weld.',
                    'Shape budget is separate from exact contact constraints and from any numerical welding tolerance.',
                    'Whole-star triangulation preserves the historical strategy and its disclosed parameter-gauge/face-order tie sensitivity.',
                    'Bounded-feature ledge policy may remove individual ledge knots; only protect-all policy promises literal knot retention.',
                    'Material render bindings, perspective/bake views, unwrap and texture transfer remain unverified.'])
    report=json.loads(json.dumps(plain(report),default=json_exact,allow_nan=False))
    return StageResult(mesh,report)
