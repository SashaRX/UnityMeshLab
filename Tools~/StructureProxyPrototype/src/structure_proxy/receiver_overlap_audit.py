"""Read-only finite-domain receiver overlap and donor attribution audit.

This never joins source indices. Coincident, distinct donor faces stay distinct.
A geometric union can be eligible while UV/material attribution remains blocked.
"""
from dataclasses import asdict
import hashlib,json,math
import numpy as np
from shapely.geometry import Polygon,mapping
from shapely.ops import unary_union,polygonize
from .model import plain
from .band_recognizer import BandFrame
from .channel_roles import ChannelRoles


def contract_sha256(report):
    return hashlib.sha256(json.dumps(plain(report),sort_keys=True,separators=(',',':'),allow_nan=False).encode()).hexdigest()


def _polygons(value):
    if value.geom_type=='Polygon':return [value] if value.area>0 else []
    if value.geom_type in ('MultiPolygon','GeometryCollection'):return [p for g in value.geoms for p in _polygons(g)]
    return []


def _vertices(poly):
    return np.array([xy for p in _polygons(poly) for ring in (p.exterior,*p.interiors)for xy in list(ring.coords)[:-1]],float)


def _local_triangles(mesh,frame):
    return (mesh.triangles-np.array(frame.origin))@frame.matrix


def _domain(triangles):
    polygons=[Polygon(t[:,:2])for t in triangles]
    return unary_union(polygons),float(sum(p.area for p in polygons))


def _affine_values(triangle,values):
    return np.linalg.solve(np.column_stack([triangle[:,:2],np.ones(3)]),np.asarray(values).reshape(3,-1))


def audit_receiver_overlap(donor,left,right,*,channel_roles=ChannelRoles(),tolerance=1e-8):
    """Prove finite overlap, per-cell source multiplicity, depth and affine channels.

    Geometry-only admission allows distinct coincident donors and retains them all;
    it never picks a winning UV, material, normal or owner. Different/crossing depth
    sheets, incomplete support and noncoplanar receiver planes are blocked.
    """
    if not math.isfinite(tolerance)or not 0<tolerance<=1e-7:raise ValueError('Tight finite audit tolerance required')
    channel_roles.validate(donor);digest=donor.digest();results=(left,right)
    for r in results:
        if r.report.get('schema')!='structure-proxy.new-receiver.v1'or r.report.get('mode')!='new-geometry-for-bake':raise ValueError('Only explicit new receiver proposals can be audited')
        if r.report.get('donor_content_sha256')!=digest or r.mesh.provenance.get('donor_content_sha256')!=digest:raise ValueError('Changed or unrelated donor binding')
        if r.mesh.corner_attributes or r.mesh.vertex_attributes or r.mesh.materials is not None:raise ValueError('New receiver must not carry fabricated source attributes')
    own_frame_checks=[]
    for side,r in enumerate(results):
        own_frame=BandFrame(**plain(r.report['frame']))
        own_triangles=_local_triangles(r.mesh,own_frame)
        own_cross=np.cross(own_triangles[:,1]-own_triangles[:,0],own_triangles[:,2]-own_triangles[:,0])
        own_length=np.linalg.norm(own_cross,axis=1);own_depth=float(np.mean(own_triangles[:,:,2]))
        own_residual=float(np.max(abs(own_triangles[:,:,2]-own_depth)))
        oriented_planar=bool(np.all(own_length>1e-20)and np.all(own_cross[:,2]/np.maximum(own_length,1e-30)>1-1e-10)and own_residual<=tolerance)
        offset=float(np.max(abs(own_triangles[:,:,2])));cap=float(r.report['envelope']['maximum_offset_from_host'])
        if not math.isfinite(cap)or cap<0:raise ValueError('Invalid explicit receiver host offset envelope')
        own_frame_checks.append(dict(receiver=side,frame=asdict(own_frame),actual_receiver_plane_depth_in_own_frame=own_depth,
            maximum_absolute_offset_from_host=offset,explicit_host_offset_budget=cap,planarity_residual_in_own_frame=own_residual,
            same_oriented_planar_geometry=oriented_planar,host_offset_within_budget=offset<=cap+tolerance))
    own_frames_valid=all(q['same_oriented_planar_geometry']and q['host_offset_within_budget']for q in own_frame_checks)
    frame=BandFrame(**plain(left.report['frame']));local=[_local_triangles(r.mesh,frame)for r in results]
    domains=[];valid_planes=[];depths=[];receiver_self_overlap=[]
    for triangles in local:
        domain,total=_domain(triangles);domains.append(domain);depth=float(np.mean(triangles[:,:,2]));depths.append(depth)
        cross=np.cross(triangles[:,1]-triangles[:,0],triangles[:,2]-triangles[:,0]);length=np.linalg.norm(cross,axis=1)
        valid_planes.append(bool(np.all(length>1e-20)and np.all(cross[:,2]/length>1-1e-10)and np.max(abs(triangles[:,:,2]-depth))<=tolerance))
        receiver_self_overlap.append(max(0.,total-domain.area))
    same_planes=bool(all(valid_planes)and abs(depths[0]-depths[1])<=tolerance)
    overlap=domains[0].intersection(domains[1]);area=float(overlap.area);area_tol=max(1e-12,area*1e-10)
    donor_local=_local_triangles(donor,frame);entries=[];sets=[];qualification_issues=[];masks=dict(channel_roles.presence_masks)
    for side,r in enumerate(results):
        ids=list(r.report['qualified_donor_source_faces'])
        if len(set(ids))!=len(ids)or any(not isinstance(i,int)or not 0<=i<len(donor.faces)for i in ids):raise ValueError('Malformed donor face IDs')
        sets.append(set(ids));current=[]
        max_angle=float(r.report['envelope']['maximum_donor_normal_angle_degrees'])
        if not 0<=max_angle<90:raise ValueError('Invalid donor normal-angle qualification')
        for i in ids:
            t=donor_local[i];cross=np.cross(t[1]-t[0],t[2]-t[0]);length=np.linalg.norm(cross);poly=Polygon(t[:,:2]);angle=float(np.degrees(np.arccos(np.clip(cross[2]/max(length,1e-30),-1,1))))
            missing=[]
            if channel_roles.require_materials and donor.materials is None:missing.append('materials')
            for name in channel_roles.required_corner_channels:
                if name not in donor.corner_attributes or (name in masks and not np.all(donor.vertex_attributes[masks[name]][donor.faces[i]]==1)):missing.append(name)
            if length<=1e-20 or poly.area<=max(1e-14,length*.5*1e-10)or angle>max_angle+1e-8 or missing:
                qualification_issues.append(dict(receiver=side,source_face=i,angle=angle,unavailable_required_channels=missing));continue
            finite=poly.intersection(overlap)
            if finite.area>0:current.append(dict(face=i,finite=finite,depth=_affine_values(t,t[:,2]),corner={k:_affine_values(t,v[i])for k,v in donor.corner_attributes.items()}))
        entries.append(current)
    covered=[unary_union([e['finite']for e in side])for side in entries]
    missing=[float(overlap.difference(c).area)for c in covered]
    # The boundary arrangement creates cells with a constant active donor set.
    lines=[overlap.boundary]+[e['finite'].boundary for side in entries for e in side]
    cells=[]
    if area>0:
        partition=polygonize(unary_union(lines))
        for p in partition:
            if overlap.covers(p.representative_point()):cells.extend(_polygons(p.intersection(overlap)))
    cells.sort(key=lambda p:tuple(p.bounds)+(p.area,))
    if len(cells)>10000:raise ValueError('Finite-cell audit budget exceeded; no fallback approximation')
    records=[];orders=set();max_multiplicity=0;all_single_per_side=True
    for cell in cells:
        point=cell.representative_point();active=[[e for e in side if e['finite'].covers(point)]for side in entries]
        ids=[sorted(e['face']for e in side)for side in active];distinct=set(ids[0])|set(ids[1]);max_multiplicity=max(max_multiplicity,len(distinct));all_single_per_side&=all(len(q)==1 for q in ids)
        coords=_vertices(cell);xy1=np.column_stack([coords,np.ones(len(coords))]);pairorders=[];maxdepth=0.;conflicts=set();field_deltas={};material_values=[]
        for side in active:
            for e in side:
                if donor.materials is not None:material_values.append(plain(donor.materials[e['face']]))
        for a in active[0]:
            for b in active[1]:
                diff=(xy1@(b['depth']-a['depth'])).ravel();lo,hi=float(diff.min()),float(diff.max());maxdepth=max(maxdepth,abs(lo),abs(hi))
                if a['face']==b['face']:order='same-source-face'
                elif abs(lo)<=tolerance and abs(hi)<=tolerance:order='coincident-distinct-donors'
                elif lo>tolerance:order='right-front'
                elif hi<-tolerance:order='left-front'
                else:order='crossing-or-depth-touch'
                pairorders.append(order);orders.add(order)
                for name in donor.corner_attributes:
                    delta=float(np.max(abs(xy1@(a['corner'][name]-b['corner'][name]))));field_deltas[name]=max(field_deltas.get(name,0.),delta)
                    if delta>tolerance:conflicts.add(name)
        if not all(active):orders.add('missing-donor')
        ranges=[]
        for side in active:
            values=[xy1@e['depth']for e in side]
            ranges.append([float(np.min(values)),float(np.max(values))]if values else None)
        records.append(dict(finite_polygon=mapping(cell),area=float(cell.area),source_faces_by_receiver=ids,distinct_donor_count=len(distinct),
            source_depth_ranges_by_receiver=ranges,ordering_classes=sorted(set(pairorders)),maximum_source_depth_difference=maxdepth,
            conflicting_corner_channels=sorted(conflicts),affine_corner_map_maximum_difference=field_deltas,
            material_ids=sorted(set(material_values),key=str),material_conflict=len(set(material_values))>1))
    cell_domain=unary_union(cells);partition_error=float(overlap.symmetric_difference(cell_domain).area)
    same_depth=bool(orders<= {'same-source-face','coincident-distinct-donors'})
    geometry_eligible=bool(own_frames_valid and same_planes and area>area_tol and max(missing)<=area_tol and not qualification_issues and all_single_per_side and same_depth and partition_error<=area_tol and max(receiver_self_overlap)<=area_tol)
    attribution_ambiguous=bool(any(c['conflicting_corner_channels']or c['material_conflict']for c in records))
    if any(not q['same_oriented_planar_geometry']for q in own_frame_checks):status='blocked-receiver-own-frame-geometry'
    elif any(not q['host_offset_within_budget']for q in own_frame_checks):status='blocked-receiver-own-frame-envelope'
    elif not same_planes:status='blocked-receiver-plane-mismatch'
    elif area<=area_tol:status='blocked-no-positive-area-overlap'
    elif max(missing)>area_tol or qualification_issues:status='blocked-incomplete-donor-coverage'
    elif not all_single_per_side:status='blocked-multiple-donors-within-one-receiver'
    elif not same_depth:status='blocked-different-or-crossing-source-depth'
    elif not geometry_eligible:status='blocked-finite-domain-proof'
    elif 'coincident-distinct-donors'in orders:status='geometry-union-candidate-with-coincident-donors'
    else:status='geometry-union-candidate-only'
    if donor.digest()!=digest:raise RuntimeError('Immutable donor changed')
    return dict(schema='structure-proxy.receiver-overlap-audit.v1',donor_content_sha256=digest,
        input_receiver_content_sha256=[r.mesh.digest()for r in results],input_receiver_report_sha256=[contract_sha256(r.report)for r in results],
        channel_roles=asdict(channel_roles),tolerance=tolerance,frame=asdict(frame),receiver_planes_same_oriented_coplanar=same_planes,
        receiver_plane_depths=depths,receiver_own_frame_checks=own_frame_checks,receiver_self_overlap_areas=receiver_self_overlap,finite_overlap_area=area,finite_overlap_polygon=mapping(overlap),
        qualified_donor_set_intersection=sorted(sets[0]&sets[1]),qualified_donor_sets=[sorted(s)for s in sets],
        unsupported_overlap_area_by_receiver=missing,qualification_issues=qualification_issues,finite_cells=records,partition_symmetric_difference_area=partition_error,
        maximum_distinct_donor_multiplicity=max_multiplicity,ordering_classes=sorted(orders),geometry_union_eligible=geometry_eligible,
        donor_attribution_ambiguous=attribution_ambiguous,donor_attribution_status='blocked-non-equivalent-affine-channel-or-material-mapping'if attribution_ambiguous else 'mapping-equivalent-on-audited-overlap-only',
        source_multiplicity_preserved_as_provenance=True,output_multiplicity_would_be_deliberately_single_covered=True,
        attributes_transferred=False,source_indices_changed=False,assembly_admitted=False,assembly_performed=False,
        bake_validated=False,status=status)
