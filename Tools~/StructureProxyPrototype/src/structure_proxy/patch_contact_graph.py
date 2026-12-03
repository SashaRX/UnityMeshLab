"""Explicit planar support nodes and finite NONCOPLANAR contact records.

This analysis graph never unions different planes, merges source indices, or
recovers legacy fan connectivity. Coplanar bridges come only from the separate
frozen analysis_adjacency guards. Noncoplanar edges retain normals/dihedral and
channel evidence for an explicit recognizer to evaluate, not automatic joining.
"""
from __future__ import annotations
from dataclasses import dataclass,asdict
from collections import defaultdict
import numpy as np
from shapely.geometry import Polygon
from shapely.ops import unary_union
from .model import MeshData,freeze,plain
from .analysis_adjacency import analyze_chart_boundaries
from .connected_planar_cleanup import edges,geometry,edge_compatible
from .planar_network import basis
from .channel_roles import ChannelRoles,analyze_with_channel_roles,contact_channel_issue


@dataclass(frozen=True)
class PatchContactGraph:
    source_content_sha256:str
    nodes:tuple
    contacts:tuple
    report:dict
    def __post_init__(self):
        for key in ('nodes','contacts','report'):object.__setattr__(self,key,freeze(getattr(self,key)))



def build_patch_contact_graph(source:MeshData,*,face_ids=None,planar_analysis=None,channel_roles=ChannelRoles())->PatchContactGraph:
    """Audit selected original faces; no clipping or newly fabricated halfedges.

    All geometric edge multiplicity is checked against the FULL source, even for
    a selected region. Imported split-vertex indices remain the actual topology.
    Material/UV checks cover only channels actually supplied to MeshData.
    """
    channel_roles.validate(source)
    digest=source.digest();v=source.vertices;f=source.faces;normals,areas=geometry(v,f)
    ids=list(range(len(f))) if face_ids is None else list(face_ids)
    if any(not isinstance(i,(int,np.integer)) or i<0 or i>=len(f) for i in ids) or len(set(ids))!=len(ids):raise ValueError('Invalid selected source face IDs')
    selected=set(int(i) for i in ids)
    if not selected:raise ValueError('No selected source faces')
    # A content digest binds data, not the truth of an externally supplied graph.
    # Recompute geometric/multiplicity/channel admission under the CURRENT roles.
    analysis=analyze_with_channel_roles(source,channel_roles)
    analysis_links=analysis.links
    if planar_analysis is not None:
        if planar_analysis.source_content_sha256!=digest:raise ValueError('Planar graph source identity mismatch')
        def canonical(link):
            if len(link)!=4 or any(not isinstance(q,(int,np.integer))for q in link):
                raise ValueError('Supplied planar analysis has an unverified malformed bridge')
            i,ci,j,cj=map(int,link)
            return tuple(sorted(((i,ci),(j,cj))))
        admitted={canonical(link)for link in analysis.links}
        requested=[canonical(link)for link in planar_analysis.links]
        if len(set(requested))!=len(requested)or any(link not in admitted for link in requested):
            raise ValueError('Supplied planar analysis contains an unverified finite/channel bridge')
        # A verified caller subset may restrict analysis; it cannot add permission.
        analysis_links=tuple((a,ca,b,cb)for (a,ca),(b,cb)in requested)
    indexed=edges(f);neighbors={i:set() for i in selected};eligible_planar=[]
    for uses in indexed.values():
        if len(uses)!=2:continue
        (i,a,b),(j,x,y)=uses
        if i not in selected or j not in selected or a!=y or b!=x:continue
        ci=int(np.flatnonzero(f[i]==a)[0]);cj=int(np.flatnonzero(f[j]==x)[0])
        if contact_channel_issue(source,i,ci,j,cj,channel_roles) is None:eligible_planar.append((i,j))
    eligible_planar.extend((i,j) for i,ci,j,cj in analysis_links if i in selected and j in selected)
    for i,j in eligible_planar:
        if min(areas[i],areas[j])<=1e-20:continue
        if normals[i]@normals[j]>=1-1e-10 and np.max(abs((v[f[j]]-v[f[i,0]])@normals[i]))<=1e-8:
            neighbors[i].add(j);neighbors[j].add(i)
    labels=np.full(len(f),-1,int);nodes=[]
    for seed in sorted(selected):
        if labels[seed]>=0:continue
        index=len(nodes);n=normals[seed];anchor=v[f[seed,0]];stack=[seed];labels[seed]=index;members=[]
        while stack:
            i=stack.pop();members.append(i)
            for j in sorted(neighbors[i]):
                if labels[j]<0 and normals[j]@n>=1-1e-10 and np.max(abs((v[f[j]]-anchor)@n))<=1e-8:
                    labels[j]=index;stack.append(j)
        members=sorted(members);bb=basis(n) if areas[seed]>0 else np.eye(3)[:,:2]
        polygons=[Polygon((v[f[i]]-anchor)@bb) for i in members];domain=unary_union(polygons)
        area_sum=float(sum(q.area for q in polygons));multiplicity=area_sum-domain.area
        valid=bool(areas[seed]>1e-20 and domain.is_valid and domain.geom_type=='Polygon' and multiplicity<=max(1e-10,area_sum*1e-10))
        nodes.append(dict(id=index,source_faces=members,normal=n.tolist(),origin=anchor.tolist(),basis=bb.tolist(),
             finite_domain_wkt=domain.wkt,finite_domain_area=float(domain.area),triangle_area_sum=area_sum,
             multiplicity_excess=float(multiplicity),valid=valid,geometric_plane_residual=float(np.max(abs((v[f[members]]-anchor)@n))),
             area=float(areas[members].sum()),material_channel_present=source.materials is not None))
    groups=defaultdict(list)
    for i,face in enumerate(f):
        for ci in range(3):
            a,b=int(face[ci]),int(face[(ci+1)%3]);groups[tuple(sorted((tuple(v[a]),tuple(v[b]))))].append((i,ci,a,b))
    admitted=[];rejected=[];unmatched=0
    for uses in groups.values():
        active=[q for q in uses if q[0] in selected]
        if not active:continue
        if len(uses)==1:unmatched+=1;continue
        if len(uses)==2 and len(active)==2 and labels[uses[0][0]]==labels[uses[1][0]]:continue
        record=dict(halfedges=[dict(face=i,local_edge=ci,vertices=[a,b])for i,ci,a,b in uses])
        reason=None
        if len(uses)!=2:reason='ambiguous geometric halfedge multiplicity'
        elif len(active)!=2:reason='contact exits selected source region'
        else:
            (i,ci,a,b),(j,cj,x,y)=uses;left,right=int(labels[i]),int(labels[j]);length=float(np.linalg.norm(v[b]-v[a]))
            record.update(patch_pair=[left,right],start=v[a].tolist(),end=v[b].tolist(),length=length)
            if not nodes[left]['valid'] or not nodes[right]['valid']:reason='invalid planar support node'
            elif length<=1e-10:reason='nonpositive finite contact length'
            elif not np.array_equal(v[a],v[y]) or not np.array_equal(v[b],v[x]):reason='nonreciprocal boundary direction / mixed winding'
            elif len(indexed[tuple(sorted((a,b)))])>2 or len(indexed[tuple(sorted((x,y)))])>2:reason='nonmanifold indexed edge incidence'
            else:
                dot=float(normals[i]@normals[j]);direction=(v[b]-v[a])/length
                angle=float(np.arctan2(direction@np.cross(normals[i],normals[j]),dot))
                record.update(normal_pair=[normals[i].tolist(),normals[j].tolist()],normal_dot=dot,
                    signed_dihedral_radians=angle,convexity='convex' if angle>1e-10 else 'concave' if angle< -1e-10 else 'flat',
                    convexity_convention='atan2(edge_direction dot (left_normal cross right_normal), normal_dot); positive convex for outward winding',
                    source_content_sha256=digest,contact_kind='indexed-shared-edge' if {a,b}=={x,y} else 'reciprocal-split-boundary',
                    channel_status=dict(materials_checked=source.materials is not None,
                       checked_fields=[kind+':'+k for kind in ('vertex_attributes','corner_attributes','face_attributes')for k in getattr(source,kind)],
                       missing_fields_are_unvalidated=True))
                conflict=contact_channel_issue(source,i,ci,j,cj,channel_roles)
                record['channel_status'].update(seam_status='unknown' if conflict and conflict.startswith('unknown ') else 'discontinuous' if conflict else 'continuous_supplied_channels' if source.materials is not None or source.corner_attributes or source.vertex_attributes or source.face_attributes else 'unknown',first_detected_conflict=conflict,source_seams_removed=False)
                record['support_kind']='coplanar-contact-not-a-chart-bridge' if dot>=1-1e-10 else 'noncoplanar-finite-contact'
                if dot<=-1+1e-10:reason='opposite coplanar/double sheet support'
        if reason:record['reason']=reason;rejected.append(record)
        else:admitted.append(record)
    report=dict(stage='planar-patch-noncoplanar-contact-graph',source_content_sha256=digest,
        selected_source_faces=sorted(selected),source_file_sha256=source.provenance.get('raw_file_sha256'),
        source_channels=plain(source.provenance.get('channels',{})),channel_role_contract=asdict(channel_roles),
        planar_analysis_link_count=len(analysis_links),supplied_planar_analysis_revalidated=planar_analysis is not None,
        independently_admissible_planar_link_count=len(analysis.links),planar_node_count=len(nodes),invalid_node_ids=[q['id']for q in nodes if not q['valid']],
        admitted_contact_count=len(admitted),rejected_contact_count=len(rejected),rejected_contacts=rejected,
        unmatched_halfedges=unmatched,source_face_to_patch=labels.tolist(),topology_weld_performed=False,
        noncoplanar_patches_unioned=False,host_regeneration_performed=False,
        absent_channels_notice='Only supplied, verified channels are checked. Missing or placeholder UV/material/normal channels are unknown, not seam-preserved.',
        limits=['Full reciprocal halfedges only; partial interval reconstruction is unsupported.',
                'The graph records contacts; traversal or band recognition requires separate explicit gates.',
                'No legacy fan/owner connectivity is inferred.'])
    if source.digest()!=digest:raise RuntimeError('Source changed during patch graph construction')
    return PatchContactGraph(digest,tuple(nodes),tuple(admitted),report)
