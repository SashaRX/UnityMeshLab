"""Limited finite extruded-band recognition over a separate patch-contact graph.

This is read-only analysis, not host regeneration. It admits only shallow,
wide, unbranched axis-profile chains with continuous finite contact and source
support. It never converts a contact component into one plane or welds indices.
"""
from __future__ import annotations
from dataclasses import dataclass,asdict
import numpy as np
from shapely.geometry import Polygon,box,LineString
from shapely.ops import unary_union
from .model import freeze,plain


@dataclass(frozen=True)
class BandFrame:
    origin:object
    up:object
    host_normal:object
    def __post_init__(self):
        o=np.asarray(self.origin,float);u=np.asarray(self.up,float);n=np.asarray(self.host_normal,float)
        if any(a.shape!=(3,) or not np.isfinite(a).all() for a in (o,u,n)) or min(np.linalg.norm(u),np.linalg.norm(n))<=0:raise ValueError('Invalid explicit band frame')
        u=u/np.linalg.norm(u);n=n/np.linalg.norm(n)
        if abs(u@n)>1e-8:raise ValueError('Host normal must be perpendicular to explicit up')
        for key,a in [('origin',o),('up',u),('host_normal',n)]:object.__setattr__(self,key,tuple(float(x)for x in a))
    @property
    def matrix(self):
        u=np.array(self.up);n=np.array(self.host_normal);return np.c_[np.cross(u,n),u,n]


@dataclass(frozen=True)
class BandSettings:
    height_window:tuple
    lateral_window:tuple
    depth_window:tuple
    interface_height:float
    minimum_common_span:float
    maximum_height:float
    maximum_depth:float
    minimum_span_to_height_ratio:float=4.
    normal_role_minimum_dot:float=.98
    finite_tolerance:float=1e-8
    maximum_profile_patches:int=5
    allow_restricted_lateral_core:bool=False
    permitted_sequences:tuple=(('front','up'),('front','down'),('front','up','front'),('front','down','front'),('up','front','down'),('down','front','up'))
    def __post_init__(self):
        for name in ('height_window','lateral_window','depth_window'):
            q=getattr(self,name)
            if len(q)!=2 or not np.isfinite(q).all() or q[1]<=q[0]:raise ValueError('Invalid '+name)
        for name in ('minimum_common_span','maximum_height','maximum_depth','minimum_span_to_height_ratio','finite_tolerance'):
            if not np.isfinite(getattr(self,name)) or getattr(self,name)<=0:raise ValueError('Invalid '+name)
        if not np.isfinite(self.interface_height) or not 0<self.normal_role_minimum_dot<=1:raise ValueError('Invalid interface/normal settings')
        if self.finite_tolerance>1e-8:raise ValueError('Finite contact tolerance cannot exceed 1e-8')
        if self.maximum_profile_patches<2:raise ValueError('Profile must admit at least two patches')


def merge_intervals(intervals,tolerance):
    output=[]
    for lo,hi in sorted((float(min(q)),float(max(q)))for q in intervals):
        if hi-lo<=tolerance:continue
        if output and lo<=output[-1][1]+tolerance:output[-1][1]=max(output[-1][1],hi)
        else:output.append([lo,hi])
    return output


def intersect_intervals(left,right,tolerance):
    return merge_intervals([[max(a,c),min(b,d)]for a,b in left for c,d in right if min(b,d)-max(a,c)>tolerance],tolerance)


def subtract_intervals(intervals,blocked,tolerance):
    result=[list(q)for q in intervals]
    for lo,hi in merge_intervals(blocked,tolerance):
        remaining=[]
        for a,b in result:
            if hi<=a or lo>=b:remaining.append([a,b]);continue
            if lo-a>tolerance:remaining.append([a,lo])
            if b-hi>tolerance:remaining.append([hi,b])
        result=remaining
    return result


def _area_parts(g):
    if g.is_empty:return []
    if g.geom_type=='Polygon':return [g]
    return [p for part in getattr(g,'geoms',[])for p in _area_parts(part)]


def _line_ranges(geometry,tolerance):
    if geometry.is_empty:return []
    if geometry.geom_type in ('LineString','LinearRing'):
        x=np.array(geometry.coords)[:,0];return [[float(x.min()),float(x.max())]] if np.ptp(x)>tolerance else []
    return [interval for part in getattr(geometry,'geoms',[])for interval in _line_ranges(part,tolerance)]


def recognize_bands(source,graph,frame:BandFrame,settings:BandSettings):
    if source.digest()!=graph.source_content_sha256:raise ValueError('Patch graph source identity mismatch')
    matrix=frame.matrix;world=source.vertices+source.origin;local=(world-np.array(frame.origin))@matrix;tol=settings.finite_tolerance
    nodes={int(n['id']):n for n in graph.nodes};eligible={};node_rejections=[]
    roles={}
    for pid,node in nodes.items():
        points=local[source.faces[list(node['source_faces'])]].reshape(-1,3);lo=points.min(0);hi=points.max(0)
        n=np.array(node['normal']);un=float(n@np.array(frame.up));hn=float(n@np.array(frame.host_normal));lat=float(n@matrix[:,0])
        role='front' if hn>=settings.normal_role_minimum_dot else 'up' if un>=settings.normal_role_minimum_dot else 'down' if un<=-settings.normal_role_minimum_dot else 'unsupported'
        roles[pid]=role;reasons=[]
        if not node['valid']:reasons.append('invalid finite planar node')
        if role=='unsupported' or abs(lat)>np.sqrt(max(0.,1-settings.normal_role_minimum_dot**2))+tol:reasons.append('unsupported profile normal / unrelated roof or side patch')
        if lo[1]<settings.height_window[0]-tol or hi[1]>settings.height_window[1]+tol:reasons.append('outside finite height window')
        if lo[2]<settings.depth_window[0]-tol or hi[2]>settings.depth_window[1]+tol:reasons.append('outside finite depth window')
        if min(hi[0],settings.lateral_window[1])-max(lo[0],settings.lateral_window[0])<=tol:reasons.append('outside finite lateral window')
        rec=dict(patch=pid,normal_role=role,bounds=[lo.tolist(),hi.tolist()],source_faces=list(node['source_faces']))
        if reasons:rec['rejected_gates']=reasons;node_rejections.append(rec)
        else:eligible[pid]=rec
    relations={};contact_rejections=[]
    for cid,contact in enumerate(graph.contacts):
        pair=tuple(sorted(contact['patch_pair']));a,b=(np.array([contact['start'],contact['end']])+source.origin-np.array(frame.origin))@matrix
        d=b-a;length=np.linalg.norm(d);reasons=[]
        if abs(d[0])/max(length,1e-30)<1-1e-8:reasons.append('contact is not a lateral profile extrusion interval')
        if any(i not in eligible for i in pair):reasons.append('contact reaches an ineligible profile patch')
        if contact.get('support_kind')!='noncoplanar-finite-contact':reasons.append('coplanar chart contact is not a noncoplanar profile transition')
        if contact['channel_status'].get('first_detected_conflict'):
            reasons.append('strict recognizer stops at unavailable required channel' if contact['channel_status']['seam_status']=='unknown' else 'strict recognizer stops at a known attribute/material seam')
        if reasons:contact_rejections.append(dict(contact=cid,patch_pair=pair,rejected_gates=reasons));continue
        r=relations.setdefault(pair,dict(patch_pair=pair,contacts=[],intervals=[],profile_stations=[],dihedrals=[],convexities=[]))
        r['contacts'].append(cid);r['intervals'].append([float(min(a[0],b[0])),float(max(a[0],b[0]))]);r['profile_stations'].append(((a+b)/2)[1:].tolist());r['dihedrals'].append(contact['signed_dihedral_radians']);r['convexities'].append(contact['convexity'])
    for r in relations.values():
        r['intervals']=merge_intervals(r['intervals'],tol)
        stations=np.array(r['profile_stations']);r['station_variation']=float(np.max(np.ptp(stations,axis=0)))
        r['valid_station']=r['station_variation']<=tol
    adjacent={i:set()for i in eligible}
    for a,b in relations:adjacent[a].add(b);adjacent[b].add(a)
    unseen=set(eligible);components=[]
    while unseen:
        seed=min(unseen);unseen.remove(seed);todo=[seed];group=[]
        while todo:
            a=todo.pop();group.append(a)
            for b in sorted(adjacent[a]&unseen):unseen.remove(b);todo.append(b)
        components.append(sorted(group))
    accepted=[];rejected=[]
    for group in components:
        reasons=[];internal=[r for pair,r in relations.items()if set(pair)<=set(group)]
        if len(group)<2:reasons.append('no reciprocal noncoplanar profile contact')
        if len(group)>settings.maximum_profile_patches:reasons.append('too many profile patches')
        if any(set(q['patch_pair'])&set(group) and any(x.startswith('strict recognizer stops at ')for x in q['rejected_gates']) for q in contact_rejections):reasons.append('profile continuation reaches a known seam barrier')
        if any(len(adjacent[i])>2 for i in group):reasons.append('branched profile contact graph')
        ends=[i for i in group if len(adjacent[i])==1]
        if len(group)>=2 and len(ends)!=2:reasons.append('cyclic or branched profile graph')
        if any(not r['valid_station']for r in internal):reasons.append('contact is not one finite transverse profile station')
        order=[]
        if len(ends)==2 and not any(len(adjacent[i])>2 for i in group):
            current=min(ends);previous=None
            while current is not None:
                order.append(current);nexts=adjacent[current]-({previous}if previous is not None else set());previous,current=current,(next(iter(nexts))if nexts else None)
                if current in order:break
        sequence=tuple(roles[i]for i in order)
        if not any(sequence==tuple(q)or sequence==tuple(q)[::-1]for q in settings.permitted_sequences):reasons.append('normal sequence is not an admitted finite L/Z profile')
        points=local[source.faces[[i for pid in group for i in nodes[pid]['source_faces']]]].reshape(-1,3);lo=points.min(0);hi=points.max(0);height=float(hi[1]-lo[1]);depth=float(hi[2]-lo[2])
        if height>settings.maximum_height+tol:reasons.append('profile exceeds shallow height limit')
        if depth>settings.maximum_depth+tol:reasons.append('profile exceeds finite depth limit')
        common=[list(settings.lateral_window)]
        for pid in group:
            bounds=eligible[pid]['bounds'];common=intersect_intervals(common,[[bounds[0][0],bounds[1][0]]],tol)
        for r in internal:common=intersect_intervals(common,r['intervals'],tol)
        core_restriction=dict(enabled=settings.allow_restricted_lateral_core,initial_intervals=[q[:]for q in common],blocked_lateral_projections=[])
        if settings.allow_restricted_lateral_core:
            blocked=[]
            for pid in group:
                node=nodes[pid];n=np.array(node['normal']);transverse=np.cross(n,matrix[:,0]);transverse/=np.linalg.norm(transverse)
                ts=source.faces[list(node['source_faces'])];xy=np.stack([local[:,0],(world-np.array(frame.origin))@transverse],axis=1)
                domain=unary_union([Polygon(xy[t])for t in ts]);uv=xy[ts].reshape(-1,2);t0,t1=float(uv[:,1].min()),float(uv[:,1].max())
                for x0,x1 in common:
                    strip=box(x0,t0,x1,t1);missing=strip.difference(domain)
                    for part in _area_parts(missing):
                        if part.area>max(1e-10,strip.area*1e-9):
                            lo_x,_,hi_x,_=part.bounds;blocked.append([lo_x,hi_x]);core_restriction['blocked_lateral_projections'].append(dict(patch=pid,interval=[lo_x,hi_x],unsupported_area=float(part.area)))
            common=subtract_intervals(common,blocked,tol)
        core_restriction['retained_intervals']=[q[:]for q in common]
        span=max((b-a for a,b in common),default=0.)
        if len(common)!=1:reasons.append('discontinuous or absent finite common span')
        if span+tol<settings.minimum_common_span:reasons.append('finite common span is too narrow')
        if span/max(height,tol)<settings.minimum_span_to_height_ratio:reasons.append('profile is not wide relative to height')
        surface_checks=[];interface_intervals=[]
        if len(common)==1:
            x0,x1=common[0]
            for pid in group:
                node=nodes[pid];n=np.array(node['normal']);transverse=np.cross(n,matrix[:,0]);transverse/=np.linalg.norm(transverse)
                ts=source.faces[list(node['source_faces'])];xy=np.stack([local[:,0],(world-np.array(frame.origin))@transverse],axis=1)
                polygons=[Polygon(xy[t])for t in ts];domain=unary_union(polygons);uv=xy[ts].reshape(-1,2);t0,t1=float(uv[:,1].min()),float(uv[:,1].max());strip=box(x0,t0,x1,t1)
                missing=float(strip.difference(domain).area);fraction=1-missing/max(strip.area,1e-30)
                surface_checks.append(dict(patch=pid,rectangle_area=float(strip.area),unsupported_area=missing,coverage_fraction=fraction))
                if missing>max(1e-10,strip.area*1e-9):reasons.append('finite source patch does not cover the common extrusion strip')
                if roles[pid]=='front':
                    front=unary_union([Polygon(local[t][:,:2])for t in ts]);line=LineString([[x0,settings.interface_height],[x1,settings.interface_height]])
                    interface_intervals.extend(_line_ranges(front.intersection(line),tol))
        interface_intervals=merge_intervals(interface_intervals,tol)
        interface=intersect_intervals(common,interface_intervals,tol);covered=sum(b-a for a,b in interface);coverage=min(1.,covered/max(span,1e-30))
        if not len(common)==1 or len(interface)!=1 or coverage<1-1e-9:reasons.append('continuous finite host-interface support is missing')
        rec=dict(patches=group,ordered_profile_patches=order,normal_sequence=sequence,source_faces=sorted(i for pid in group for i in nodes[pid]['source_faces']),
            bounds=[lo.tolist(),hi.tolist()],profile_height=height,profile_depth=depth,relations=internal,
            finite_common_intervals=common,finite_common_span=float(span),core_restriction=core_restriction,interface_intervals=interface,
            interface_coverage_fraction=float(coverage),finite_source_coverage=surface_checks,
            rejected_gates=sorted(set(reasons)))
        (rejected if reasons else accepted).append(rec)
    return freeze(dict(stage='limited-finite-band-recognition',source_content_sha256=source.digest(),frame=asdict(frame),settings=asdict(settings),
          accepted_groups=accepted,rejected_groups=rejected,rejected_nodes=node_rejections,rejected_contacts=contact_rejections,
          graph_rejected_contact_count=len(graph.report['rejected_contacts']),topology_weld_performed=False,host_regeneration_performed=False,
          acceptance_scope='Audited geometric band support only, not source seam preservation, automatic host replacement or bake certification.',
          source_channels=plain(graph.report.get('source_channels',{})),
          limits=['Only the declared L/Z normal sequences and explicit frame/window are supported.',
                  'No branch, partial-edge conformance, interior intersection, gap bridge or legacy fan recovery.']))
