"""Coordinate-supported contact conformance and global planar-network reduction.

No coordinate bucket welds, no proximity bridges, no coplanar overlap union.
The optional contact_support callback authorizes each positive-length interval;
without it, cross-component contacts are diagnostic only. Attributes are explicit
per-corner fields. Material/attribute discontinuities forbid contact welding.
"""
from __future__ import annotations
from collections import defaultdict
from pathlib import Path
import importlib.util, sys, json, hashlib, argparse
import numpy as np
from shapely.geometry import Polygon
from shapely.ops import unary_union
from shapely import constrained_delaunay_triangles

# Reuse the validated immutable indexed topology helpers.
from . import connected_planar_cleanup as c


def basis(normal):
    u=np.cross(normal,np.eye(3)[np.argmin(abs(normal))]); u/=np.linalg.norm(u)
    return np.c_[u,np.cross(normal,u)]


def patch_partition(v,f,mats,attrs,plane_tolerance,attribute_tolerance):
    normals,areas=c.geometry(v,f); adj=defaultdict(list)
    for uses in c.edges(f).values():
        if len(uses)!=2: continue
        (i,a,b),(j,cc,d)=uses
        if (a,b)!=(d,cc): continue
        if c.edge_compatible(f,i,j,a,b,mats,attrs,attribute_tolerance): adj[i].append(j);adj[j].append(i)
    labels=np.full(len(f),-1,int); patches=[]
    for seed in range(len(f)):
        if labels[seed]>=0:continue
        label=len(patches);todo=[seed];labels[seed]=label;ids=[]
        while todo:
            i=todo.pop();ids.append(i)
            for j in adj[i]:
                if labels[j]>=0 or normals[seed]@normals[j]<1-1e-10:continue
                if np.max(abs((v[f[j]]-v[f[seed,0]])@normals[seed]))>plane_tolerance:continue
                labels[j]=label;todo.append(j)
        patches.append(sorted(ids))
    return patches,labels


def interpolate(v,face,data,point):
    a,b,cc=v[face]; mat=np.c_[b-a,cc-a]; t=np.linalg.lstsq(mat,point-a,rcond=None)[0]
    return (1-t[0]-t[1])*data[0]+t[0]*data[1]+t[1]*data[2]


def interval_candidates(v,f,tolerance):
    boundary=[x[0] for x in c.edges(f).values() if len(x)==1]
    normals,_=c.geometry(v,f);out=[]
    for k,(i,a,b) in enumerate(boundary):
        delta=v[b]-v[a];length=np.linalg.norm(delta)
        if length<=tolerance:continue
        direction=delta/length
        for j,x,y in boundary[k+1:]:
            if i==j:continue
            pp=v[[x,y]]-v[a];ts=pp@direction
            if np.max(np.linalg.norm(pp-ts[:,None]*direction,axis=1))>tolerance:continue
            lo=max(0.,float(min(ts)));hi=min(float(length),float(max(ts)))
            if hi-lo<=max(tolerance,1e-12):continue
            rec=dict(faces=[i,j],edges=[[a,b],[x,y]],start=(v[a]+lo*direction).tolist(),
                     end=(v[a]+hi*direction).tolist(),length=hi-lo)
            dot=float(normals[i]@normals[j]);rec['normal_dot']=dot
            if abs(dot)>1-1e-10:
                bb=basis(normals[i]); aa=v[f[i]]@bb;zz=v[f[j]]@bb
                if Polygon(aa).intersection(Polygon(zz)).area>max(tolerance**2,1e-16):
                    rec['reject']='overlapping or double coplanar sheets'
                elif dot<0:rec['reject']='opposite coplanar orientation'
            if np.dot(v[b]-v[a],v[y]-v[x])>=0:
                rec.setdefault('reject','same-direction boundary orientation')
            out.append(rec)
    return out


def triangulate_polygon_ids(v,loops,normal):
    bb=basis(normal); xy=v@bb
    signed=lambda loop:sum(c.cross2(xy[a],xy[b]) for a,b in zip(loop,loop[1:]+loop[:1]))/2
    outer=max(range(len(loops)),key=lambda j:abs(signed(loops[j])))
    if signed(loops[outer])<=0 or any(signed(loop)>=0 for j,loop in enumerate(loops) if j!=outer):
        raise ValueError('ambiguous boundary nesting')
    polygon=Polygon(xy[loops[outer]],[xy[l] for j,l in enumerate(loops) if j!=outer])
    if not polygon.is_valid:raise ValueError('invalid polygon')
    lookup={tuple(xy[i]):i for loop in loops for i in loop};out=[]
    for triangle in constrained_delaunay_triangles(polygon).geoms:
        face=[lookup[tuple(p)] for p in list(triangle.exterior.coords)[:3]]
        if c.cross2(xy[face[1]]-xy[face[0]],xy[face[2]]-xy[face[0]])<0:face[1],face[2]=face[2],face[1]
        out.append(face)
    return np.array(out,np.int64),polygon,bb


def apply_contact(v,f,mats,attrs,provenance,rec,tolerance,attribute_tolerance):
    """Split only the two incident edges, then weld equal interval endpoints."""
    i,j=rec['faces']; a,b=rec['edges'][0]; x,y=rec['edges'][1]
    if mats is not None and mats[i]!=mats[j]:raise ValueError('material seam')
    start,end=np.array(rec['start']),np.array(rec['end'])
    for name,data in attrs.items():
        for p in (start,end):
            if not np.allclose(interpolate(v,f[i],data[i],p),interpolate(v,f[j],data[j],p),atol=attribute_tolerance,rtol=0):
                raise ValueError('attribute seam: '+name)
    remap=np.arange(len(v)); merges=[]
    for old in (a,b):
        for other in (x,y):
            if old!=other and np.linalg.norm(v[old]-v[other])<=tolerance:
                root=min(remap[old],remap[other]);gone=max(remap[old],remap[other])
                remap[remap==gone]=root
                if gone!=root:merges.append([int(gone),int(root)])
    edge_points={tuple(sorted((a,b))):[a,b],tuple(sorted((x,y))):[x,y]}
    for p,q,r,s in ((a,b,x,y),(x,y,a,b)):
        d=v[q]-v[p]; dd=d@d
        for z in (r,s):
            t=(v[z]-v[p])@d/dd
            if tolerance/np.sqrt(dd)<t<1-tolerance/np.sqrt(dd):edge_points[tuple(sorted((p,q)))].append(z)
    out=[];out_attrs={k:[] for k in attrs};out_mats=[];out_prov=[];split_additions=0
    normals,areas=c.geometry(v,f)
    for fi,face in enumerate(f):
        loop=[]; split=False
        for u,w in zip(face,np.roll(face,-1)):
            pts=edge_points.get(tuple(sorted((int(u),int(w)))),[int(u),int(w)])
            pts=sorted(set(pts),key=lambda z:float((v[z]-v[u])@(v[w]-v[u])))
            loop.extend(pts[:-1]);split|=len(pts)>2
        loop=list(dict.fromkeys(int(remap[z]) for z in loop))
        if len(loop)<3:raise ValueError('face collapse')
        if split:
            new,_,_=triangulate_polygon_ids(v,[loop],normals[fi]);split_additions+=len(new)-1
        else:new=np.array([remap[face]])
        nn,aa=c.geometry(v,new)
        if np.any(aa<1e-16) or np.any(nn@normals[fi]<1-1e-8):raise ValueError('degenerate or flipped conformance')
        if abs(aa.sum()-areas[fi])>max(areas[fi]*1e-10,tolerance*max(1,np.sqrt(areas[fi]))*4):raise ValueError('conformance area changed')
        out.extend(new);out_prov.extend([provenance[fi]]*len(new))
        if mats is not None:out_mats.extend([mats[fi]]*len(new))
        for k,data in attrs.items():
            out_attrs[k].extend([[interpolate(v,face,data[fi],v[z]) for z in tri] for tri in new])
    out=np.array(out,np.int64)
    if len({tuple(sorted(tri)) for tri in out})<len(out):raise ValueError('duplicate face')
    if c.topology(out)['nonmanifold_edges']>c.topology(f)['nonmanifold_edges']:raise ValueError('nonmanifold edge')
    # Whole vertex links may already be disconnected at point-only contacts. Do
    # not worsen a healthy link when merging two separate sheets.
    for old,new in merges:
        if c.manifold_vertex(f,old) and c.manifold_vertex(f,new) and not c.manifold_vertex(out,new):
            raise ValueError('nonmanifold vertex link')
    return out,None if mats is None else np.array(out_mats),{k:np.array(a) for k,a in out_attrs.items()},out_prov,merges,split_additions


def conform(v,f,*,materials=None,corner_attributes=None,contact_support=None,tolerance=1e-8,attribute_tolerance=1e-10):
    v,f,attrs=c.validate_input(v,f,materials,corner_attributes);mats=None if materials is None else np.asarray(materials).copy()
    before=c.topology(f);provenance=[[i] for i in range(len(f))]; accepted=[];rejected=[];merged=[];additions=0
    # Restart after each successful operation so face IDs and boundary ownership
    # always refer to current indexed topology, never stale coordinate buckets.
    blocked=set()
    while True:
        changed=False;labels,_=c.components(f)
        for rec in interval_candidates(v,f,tolerance):
            key=tuple(sorted(tuple(sorted(e)) for e in rec['edges']))
            if key in blocked:continue
            if 'reject' in rec:rejected.append(rec);blocked.add(key);continue
            rec['source_faces']=[sorted({x for fi in [i] for x in provenance[fi]}) for i in rec['faces']]
            if contact_support is None:
                evidence={'supported':bool(labels[rec['faces'][0]]==labels[rec['faces'][1]]),'kind':'existing indexed edge component'}
            else:evidence=contact_support(rec,v,f)
            rec['support']=evidence
            if not evidence.get('supported',False):rec['reject']='no source-supported contact interval';rejected.append(rec);blocked.add(key);continue
            try:
                ff,mm,aa,pp,merges,added=apply_contact(v,f,mats,attrs,provenance,rec,tolerance,attribute_tolerance)
                if len(ff)==len(f) and np.array_equal(ff,f):raise ValueError('no topology change')
                f,mats,attrs,provenance=ff,mm,aa,pp;merged.extend(merges);additions+=added
                rec.update(vertex_merges=merges,added_triangles=added);accepted.append(rec);changed=True;break
            except (ValueError,KeyError) as exc:rec['reject']=str(exc);rejected.append(rec);blocked.add(key)
        if not changed:break
    return c.Result(v,f,mats,attrs,provenance,dict(before=before,after=c.topology(f),accepted_contacts=accepted,rejected_contacts=rejected,
                   accepted_vertex_merges=len(merged),vertex_remap=merged,conformance_added_triangles=additions,
                   max_vertex_displacement=max((float(np.linalg.norm(v[a]-v[b])) for a,b in merged),default=0.)))


def simplify_network(v,f,*,materials=None,corner_attributes=None,protected_vertices=(),plane_tolerance=1e-8,
                     collinear_tolerance=1e-10,attribute_tolerance=1e-10):
    v,f,attrs=c.validate_input(v,f,materials,corner_attributes);mats=None if materials is None else np.asarray(materials)
    patches,labels=patch_partition(v,f,mats,attrs,plane_tolerance,attribute_tolerance)
    normals,areas=c.geometry(v,f);records=[];patchdata=[];incident=defaultdict(set);protected=set(protected_vertices)
    for pi,ids in enumerate(patches):
        old=f[ids]; rec=dict(input_faces=ids,input_triangles=len(ids),changed=False)
        data=dict(ids=ids,old=old,valid=False,rec=rec)
        for z in np.unique(old):incident[int(z)].add(pi)
        try:
            if any(len(c.edges(f)[e])>2 for e in c.edges(old)):raise ValueError('incident nonmanifold edge')
            loops=c.boundary_loops(old);bb=basis(normals[ids[0]]);xy=v@bb
            domain=unary_union([Polygon(xy[t]) for t in old]);area=sum(Polygon(xy[t]).area for t in old)
            if abs(area-domain.area)>max(area*1e-10,1e-14):raise ValueError('overlapping faces')
            coeff={}
            for k,a in attrs.items():
                design=np.c_[xy[old.ravel()],np.ones(old.size)];values=a[ids].reshape(old.size,-1)
                coeff[k]=np.linalg.lstsq(design,values,rcond=None)[0]
                if np.max(abs(design@coeff[k]-values))>attribute_tolerance:raise ValueError('nonaffine attribute '+k)
            data.update(valid=True,loops=loops,normal=normals[ids[0]],domain=domain,xy=xy,basis=bb)
        except ValueError as exc:rec['reason']=str(exc);protected.update(int(z) for z in np.unique(old))
        patchdata.append(data);records.append(rec)
    # Geometric point-only connections not approved by interval conformance must
    # not disappear. A coordinate match alone still does not authorize welding.
    used=np.unique(f)
    for ka,a in enumerate(used):
        for b in used[ka+1:]:
            if np.linalg.norm(v[a]-v[b])<=plane_tolerance and incident[int(a)]!=incident[int(b)]:
                protected.update([int(a),int(b)])
    removed=[]; max_deviation=0.
    while True:
        occurrence=defaultdict(list)
        for pi,data in enumerate(patchdata):
            if not data['valid']:continue
            for li,loop in enumerate(data['loops']):
                for k,z in enumerate(loop):occurrence[z].append((pi,li,loop[k-1],loop[(k+1)%len(loop)]))
        changed=False
        for z,refs in sorted(occurrence.items()):
            if z in protected or {pi for pi,_,_,_ in refs}!=incident[z]:continue
            if len(refs)!=len(incident[z]):continue
            # A network contraction must use the same two neighboring indices in
            # every incident sheet. A T or structural corner therefore stays.
            if len(incident[z])>1 and len({tuple(sorted((a,b))) for _,_,a,b in refs})!=1:continue
            deviations=[];good=True
            for pi,li,a,b in refs:
                loop=patchdata[pi]['loops'][li];d=v[b]-v[a];dd=d@d
                if len(loop)<=3 or dd<=0:good=False;break
                t=(v[z]-v[a])@d/dd;dev=np.linalg.norm(v[z]-(v[a]+t*d));deviations.append(float(dev))
                if not 0<t<1 or dev>collinear_tolerance:good=False;break
            if not good:continue
            for pi,li,a,b in refs:patchdata[pi]['loops'][li].remove(z)
            removed.append(dict(vertex=z,incident_patches=sorted(incident[z]),neighbors=[int(refs[0][2]),int(refs[0][3])],deviation=max(deviations)))
            max_deviation=max(max_deviation,max(deviations));changed=True;break
        if not changed:break
    out=[];out_mats=[];out_attrs={k:[] for k in attrs};out_labels=[];provenance=[];failed=False
    for pi,data in enumerate(patchdata):
        ids=data['ids'];old=data['old'];new=old;rec=data['rec'];newattrs={k:a[ids] for k,a in attrs.items()}
        if data['valid']:
            try:
                boundary={z for loop in data['loops'] for z in loop}
                if any(len(incident[int(z)])>1 and int(z) not in boundary and int(z) not in {r['vertex'] for r in removed} for z in np.unique(old)):
                    raise ValueError('interior point junction')
                proposed,polygon,bb=triangulate_polygon_ids(v,data['loops'],data['normal'])
                tolerance=max(areas[ids].sum()*1e-10,collinear_tolerance*max(1,polygon.length)*2,1e-14)
                coverage=polygon.symmetric_difference(data['domain']).area
                nn,aa=c.geometry(v,proposed)
                if coverage>tolerance or abs(aa.sum()-areas[ids].sum())>tolerance:raise ValueError('coverage or area changed')
                if np.any(aa<1e-16) or np.any(nn@data['normal']<1-1e-10):raise ValueError('degenerate or flipped triangle')
                if c.components(proposed)[1]!=1:raise ValueError('disconnected patch')
                if len(proposed)>len(old):raise ValueError('triangle increase')
                if len(proposed)==len(old) and not any(r['vertex'] in np.unique(old) for r in removed): proposed=old.copy()
                new=proposed;rec.update(output_triangles=len(new),changed=not np.array_equal(new,old),coverage_symmetric_difference=float(coverage),area_delta=float(aa.sum()-areas[ids].sum()),holes=len(data['loops'])-1)
                newattrs={}
                for k,a in attrs.items():
                    byvertex={int(z):a[i,j] for i in ids for j,z in enumerate(f[i])}
                    newattrs[k]=np.array([[byvertex[int(z)] for z in tri] for tri in new])
            except (ValueError,KeyError) as exc:
                rec['reason']=str(exc)
                if any(x['vertex'] in np.unique(old) and len(x['incident_patches'])>1 for x in removed):failed=True
        out.extend(new);out_labels.extend([pi]*len(new));provenance.extend([[i] for i in ids] if np.array_equal(new,old) else [ids]*len(new))
        if mats is not None:out_mats.extend([mats[ids[0]]]*len(new))
        for k in attrs:out_attrs[k].extend(newattrs[k])
    out=np.array(out,np.int64); before=c.topology(f);after=c.topology(out);rollback=None
    if failed:rollback='incident patch refused shared contraction'
    if c.cross_patch_adjacency(f,labels)!=c.cross_patch_adjacency(out,out_labels):rollback='patch contact graph changed'
    if after['edge_components']!=before['edge_components']:rollback='edge components changed'
    if after['nonmanifold_edges']>before['nonmanifold_edges']:rollback='new nonmanifold edge'
    if rollback:out=f;out_mats=mats;out_attrs=attrs;provenance=[[i] for i in range(len(f))];after=before
    return c.Result(v,out,None if mats is None else np.array(out_mats),{k:np.array(a) for k,a in out_attrs.items()},provenance,
                    dict(before=before,after=after,removed_collinear_vertices=[] if rollback else removed,max_collinear_deviation=max_deviation,
                         rollback=rollback,patches=records,area_before=float(areas.sum()),area_after=float(c.geometry(v,out)[1].sum()),
                         exact_input_positions=True,patch_contact_graph_preserved=rollback is None))


def process(v,f,*,materials=None,corner_attributes=None,contact_support=None,tolerance=1e-8,collinear_tolerance=1e-10):
    w=conform(v,f,materials=materials,corner_attributes=corner_attributes,contact_support=contact_support,tolerance=tolerance)
    r=simplify_network(w.vertices,w.faces,materials=w.materials,corner_attributes=w.corner_attributes,
                       plane_tolerance=tolerance,collinear_tolerance=collinear_tolerance)
    r.source_faces=[sorted({x for i in ids for x in w.source_faces[i]}) for ids in r.source_faces]
    r.report=dict(before=c.topology(f),after=c.topology(r.faces),conformance=w.report,simplification=r.report,
                  triangles_removed_net=len(f)-len(r.faces),edges_removed_net=len(c.edges(f))-len(c.edges(r.faces)),
                  attribute_channels=list((corner_attributes or {}).keys()),material_channel_present=materials is not None,
                  absent_channels_notice='Absent UV/material/normal channels cannot be validated.',
                  tolerances=dict(contact=tolerance,collinear=collinear_tolerance))
    return r



