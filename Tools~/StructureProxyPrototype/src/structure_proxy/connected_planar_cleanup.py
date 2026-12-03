"""Conservative indexed, edge-connected coplanar cleanup. No global planar union.

Indices, not coordinate buckets, define adjacency. All output coordinates are
existing input coordinates. Seam-bearing attributes must be continuous and affine
on a patch; otherwise that patch is retained. Only an already edge-connected
component may have a duplicated boundary welded. See README for the contract.
"""
from __future__ import annotations
from collections import defaultdict
from dataclasses import dataclass, field
from pathlib import Path
import argparse
import hashlib
import json
import numpy as np
from shapely.geometry import Polygon
from shapely.ops import unary_union
from shapely import constrained_delaunay_triangles


@dataclass
class Result:
    vertices: np.ndarray
    faces: np.ndarray
    materials: np.ndarray | None = None
    corner_attributes: dict = field(default_factory=dict)
    source_faces: list = field(default_factory=list)
    report: dict = field(default_factory=dict)


def edges(faces):
    result=defaultdict(list)
    for i,face in enumerate(faces):
        for j in range(3):
            a,b=int(face[j]),int(face[(j+1)%3])
            result[tuple(sorted((a,b)))].append((i,a,b))
    return result


def components(faces):
    adj=[set() for _ in faces]
    for uses in edges(faces).values():
        for i,_,_ in uses:
            adj[i].update(j for j,_,_ in uses if i!=j)
    labels=np.full(len(faces),-1,int); count=0
    for seed in range(len(faces)):
        if labels[seed]>=0: continue
        labels[seed]=count; todo=[seed]
        while todo:
            i=todo.pop()
            for j in adj[i]:
                if labels[j]<0: labels[j]=count; todo.append(j)
        count+=1
    return labels,count


def topology(faces):
    es=edges(faces)
    return dict(vertices_used=int(len(np.unique(faces))), triangles=len(faces),
                edges=len(es),boundary_edges=sum(len(u)==1 for u in es.values()),
                nonmanifold_edges=sum(len(u)>2 for u in es.values()),
                edge_components=components(faces)[1])


def surface_signature(faces):
    """Per-component Euler characteristic and boundary cycle count.

    Malformed boundary graphs are not approved for welding. This deliberately
    prevents sewing two sides of a slit into a new hole or handle.
    """
    labels,count=components(faces); result=[]
    for label in range(count):
        part=faces[labels==label]; es=edges(part); boundary=defaultdict(set)
        for uses in es.values():
            if len(uses)==1:
                _,a,b=uses[0]; boundary[a].add(b); boundary[b].add(a)
        if any(len(ns)!=2 for ns in boundary.values()): return None
        remaining=set(boundary); cycles=0
        while remaining:
            seed=next(iter(remaining)); todo=[seed]; remaining.remove(seed)
            while todo:
                for j in boundary[todo.pop()]:
                    if j in remaining: remaining.remove(j); todo.append(j)
            cycles+=1
        result.append((int(len(np.unique(part))-len(es)+len(part)),cycles))
    return result


def geometry(vertices,faces):
    t=vertices[faces]; cross=np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0])
    twice=np.linalg.norm(cross,axis=1)
    normal=np.divide(cross,twice[:,None],out=np.zeros_like(cross),where=twice[:,None]>0)
    return normal,twice/2


def validate_input(vertices,faces,materials,attrs):
    v=np.asarray(vertices,float); f=np.asarray(faces,np.int64)
    if v.ndim!=2 or v.shape[1]!=3 or f.ndim!=2 or f.shape[1]!=3:
        raise ValueError('Expected vertices (V,3), indexed faces (F,3)')
    if not len(f) or not np.isfinite(v).all() or f.min()<0 or f.max()>=len(v):
        raise ValueError('Empty, nonfinite, or out-of-range mesh')
    if materials is not None and np.asarray(materials).shape!=(len(f),):
        raise ValueError('materials must have one value per face')
    attrs={k:np.asarray(a) for k,a in (attrs or {}).items()}
    for k,a in attrs.items():
        if a.shape[:2]!=(len(f),3) or not np.issubdtype(a.dtype,np.number) or not np.isfinite(a).all():
            raise ValueError(f'{k}: numeric finite corner attribute with shape (F,3,...) required')
    return v.copy(),f.copy(),attrs


def corner_value(attrs,name,faces,face,vertex):
    return attrs[name][face,int(np.flatnonzero(faces[face]==vertex)[0])]


def edge_compatible(faces,i,j,a,b,materials,attrs,attribute_tolerance):
    if materials is not None and materials[i]!=materials[j]: return False
    return all(np.allclose(corner_value(attrs,k,faces,i,v),corner_value(attrs,k,faces,j,v),
                           atol=attribute_tolerance,rtol=0) for k in attrs for v in (a,b))


def manifold_vertex(faces,vertex):
    link=defaultdict(set)
    for face in faces:
        if vertex in face:
            a,b=[int(v) for v in face if v!=vertex]
            link[a].add(b); link[b].add(a)
    if not link: return True
    if any(len(n)>2 for n in link.values()): return False
    todo=[next(iter(link))]; seen=set(todo)
    while todo:
        for j in link[todo.pop()]:
            if j not in seen: seen.add(j); todo.append(j)
    return len(seen)==len(link)


def safe_weld(vertices,faces,*,materials=None,corner_attributes=None,tolerance=0.,attribute_tolerance=1e-10):
    """Weld matching reverse boundary edges within an existing component only.

    No isolated coordinate weld and no component bridge. Default exact position;
    positive tolerance is explicit and every displacement is recorded. A weld is
    rejected if it changes a face orientation, collapses a face, duplicates a
    triangle, produces a nonmanifold edge/link, or joins old edge components.
    """
    if tolerance<0: raise ValueError('Negative tolerance')
    v,f,attrs=validate_input(vertices,faces,materials,corner_attributes)
    before=topology(f); merged=[]; rejected=[]; moves=[]
    initial_f=f.copy(); original_components,_=components(f)
    initial_norm,initial_area=geometry(v,f)
    # Restart after each accepted pair. This small prototype favors explicit safety.
    while True:
        es=edges(f); boundary=[u[0] for u in es.values() if len(u)==1]
        labels,_=components(f); accepted=False
        for k,(i,a,b) in enumerate(boundary):
            for j,c,d in boundary[k+1:]:
                if i==j or labels[i]!=labels[j] or (a==d and b==c): continue
                if np.linalg.norm(v[a]-v[d])>tolerance or np.linalg.norm(v[b]-v[c])>tolerance: continue
                reason=None
                if materials is not None:
                    for x,y in ((a,d),(b,c)):
                        left={materials[fi] for fi,face in enumerate(f) if x in face}
                        right={materials[fi] for fi,face in enumerate(f) if y in face}
                        if left!=right: reason='material seam'
                if initial_norm[i]@initial_norm[j]<1-1e-10: reason='normal seam'
                for name in attrs:
                    for x,y in ((a,d),(b,c)):
                        # Full one-ring attribute signatures, not just one endpoint corner.
                        vals=[attrs[name][fi,ci] for fi,face in enumerate(f) for ci,z in enumerate(face) if z in (x,y)]
                        if any(not np.allclose(q,vals[0],rtol=0,atol=attribute_tolerance) for q in vals): reason='attribute seam'
                pairs=[(max(a,d),min(a,d)),(max(b,c),min(b,c))]
                candidate=f.copy()
                for old,new in pairs: candidate[candidate==old]=new
                norms,area=geometry(v,candidate)
                if np.any(area<=np.maximum(initial_area*1e-12,1e-20)): reason='face collapse'
                if np.any(np.sum(norms*initial_norm,axis=1)<1-1e-8): reason='orientation change'
                if len({tuple(sorted(t)) for t in candidate})!=len(candidate): reason='duplicate face'
                if any(len(u)>2 for u in edges(candidate).values()): reason='nonmanifold edge'
                if any(not manifold_vertex(candidate,new) for _,new in pairs): reason='nonmanifold vertex link'
                original_signature=surface_signature(f)
                if original_signature is None or surface_signature(candidate)!=original_signature: reason='Euler characteristic or boundary cycle count changed'
                for uses in edges(candidate).values():
                    if len({int(original_components[fi]) for fi,_,_ in uses})>1: reason='component bridge'
                if reason:
                    rejected.append(dict(edges=[[a,b],[c,d]],reason=reason)); continue
                f=candidate; accepted=True
                for old,new in pairs:
                    if old!=new:
                        merged.append([old,new]); moves.append(float(np.linalg.norm(v[old]-v[new])))
                break
            if accepted: break
        if not accepted: break
    return Result(v,f,None if materials is None else np.asarray(materials).copy(),attrs,
                  [[i] for i in range(len(f))],
                  dict(accepted_vertex_merges=len(merged),vertex_remap=merged,rejected_candidates=rejected,
                       tolerance=tolerance,max_vertex_displacement=max(moves,default=0.),
                       topology_before=before,topology_after=topology(f),
                       changed_face_count=int(np.any(initial_f!=f,axis=1).sum())))


def boundary_loops(faces):
    es=edges(faces); out={}; incoming={}
    for uses in es.values():
        if len(uses)>2: raise ValueError('nonmanifold patch edge')
        if len(uses)==2:
            if uses[0][1:]!=uses[1][1:][::-1]: raise ValueError('inconsistent orientation')
            continue
        _,a,b=uses[0]
        if a in out or b in incoming: raise ValueError('ambiguous boundary junction')
        out[a]=b; incoming[b]=a
    if not out or set(out)!=set(incoming): raise ValueError('open or absent boundary')
    loops=[]; remaining=set(out)
    while remaining:
        start=min(remaining); loop=[]; a=start
        while a in remaining:
            remaining.remove(a); loop.append(a); a=out[a]
        if a!=start or len(loop)<3: raise ValueError('invalid boundary loop')
        loops.append(loop)
    return loops


def cross2(a,b): return a[0]*b[1]-a[1]*b[0]


def simplify_loop(loop,uv,protected,tolerance,forbidden_new_edges=()):
    loop=list(loop); removed=[]; max_dist=0.
    changed=True
    while changed and len(loop)>3:
        changed=False
        for k,b in enumerate(loop):
            if b in protected: continue
            a,c=loop[k-1],loop[(k+1)%len(loop)]
            if tuple(sorted((a,c))) in forbidden_new_edges: continue
            d=uv[c]-uv[a]; length=np.linalg.norm(d)
            if length==0: continue
            distance=abs(cross2(d,uv[b]-uv[a]))/length
            t=(uv[b]-uv[a])@d/(length*length)
            if distance<=tolerance and 0<t<1:
                removed.append(b); max_dist=max(max_dist,float(distance)); loop.pop(k); changed=True; break
    return loop,removed,max_dist


def cross_patch_adjacency(faces,labels):
    result=set()
    for uses in edges(faces).values():
        labs=sorted({int(labels[i]) for i,_,_ in uses})
        result.update((a,b) for k,a in enumerate(labs) for b in labs[k+1:])
    return result


def cleanup(vertices,faces,*,materials=None,corner_attributes=None,protected_vertices=(),
            plane_tolerance=1e-8,collinear_tolerance=1e-10,normal_tolerance=1e-10,
            attribute_tolerance=1e-10):
    """Retriangulate only edge-connected, consistently oriented planar patches.

    All face material boundaries and corner attribute seams are constraints.
    Cross-patch joint vertices are retained, including coordinate-coincident
    T-junction endpoints without welded indices. An ambiguous patch is unchanged.
    """
    if min(plane_tolerance,collinear_tolerance,normal_tolerance,attribute_tolerance)<0: raise ValueError('Negative tolerance')
    v,f,attrs=validate_input(vertices,faces,materials,corner_attributes)
    mats=None if materials is None else np.asarray(materials)
    normals,areas=geometry(v,f); es=edges(f); adjacency=defaultdict(list)
    for uses in es.values():
        if len(uses)!=2: continue
        (i,a,b),(j,c,d)=uses
        if a!=d or b!=c or areas[i]==0 or areas[j]==0: continue
        if edge_compatible(f,i,j,a,b,mats,attrs,attribute_tolerance): adjacency[i].append(j); adjacency[j].append(i)
    labels=np.full(len(f),-1,int); patches=[]
    for seed in range(len(f)):
        if labels[seed]>=0: continue
        label=len(patches); labels[seed]=label; todo=[seed]; patch=[]
        n=normals[seed]; anchor=v[f[seed,0]]
        while todo:
            i=todo.pop(); patch.append(i)
            for j in adjacency[i]:
                if labels[j]>=0: continue
                if normals[j]@n<1-normal_tolerance: continue
                if np.max(np.abs((v[f[j]]-anchor)@n))>plane_tolerance: continue
                labels[j]=label; todo.append(j)
        patches.append(sorted(patch))
    output=[]; output_mats=[]; output_attrs={k:[] for k in attrs}; provenance=[]; records=[]; output_labels=[]
    for label,ids in enumerate(patches):
        old=f[ids]; new=old.copy(); new_attrs={k:attrs[k][ids] for k in attrs}
        rec=dict(input_faces=ids,input_triangles=len(ids),output_triangles=len(ids),changed=False)
        try:
            if len(ids)<=1: raise ValueError('single face')
            if any(len(es[e])>2 for e in edges(old)): raise ValueError('incident nonmanifold edge')
            n=normals[ids[0]]; u=np.eye(3)[np.argmin(abs(n))]; u=np.cross(n,u); u/=np.linalg.norm(u)
            basis=np.c_[u,np.cross(n,u)]; xy=(v-v[old[0,0]])@basis
            loops=boundary_loops(old)
            # Outside index references AND coordinate coincident outside corners protect joints.
            outside=f[np.flatnonzero(labels!=label)]; outside_indices=np.unique(outside)
            protected=set(int(x) for x in protected_vertices)|set(int(x) for x in outside_indices)
            patch_vertices=np.unique(old)
            for vid in patch_vertices:
                if vid in protected: continue
                if len(outside_indices) and np.any(np.linalg.norm(v[outside_indices]-v[vid],axis=1)<=plane_tolerance): protected.add(int(vid))
            boundary_ids={x for loop in loops for x in loop}
            if any(int(x) in protected and int(x) not in boundary_ids for x in patch_vertices):
                raise ValueError('constrained interior junction')
            # An affine field survives edge removal exactly; nonlinear fields do not.
            for k,a in attrs.items():
                design=np.c_[xy[old.reshape(-1)],np.ones(old.size)]
                data=a[ids].reshape(old.size,-1)
                coeff=np.linalg.lstsq(design,data,rcond=None)[0]
                if np.max(abs(design@coeff-data))>attribute_tolerance: raise ValueError(f'nonaffine {k}')
            newloops=[]; removed=[]; max_shift=0.
            for loop in loops:
                forbidden_new_edges=set(edges(outside))-set(edges(old))
                cleaned,dropped,shift=simplify_loop(loop,xy,protected,collinear_tolerance,forbidden_new_edges)
                newloops.append(cleaned); removed.extend(dropped); max_shift=max(max_shift,shift)
            signed=lambda loop: sum(cross2(xy[a],xy[b]) for a,b in zip(loop,loop[1:]+loop[:1]))/2
            exterior=max(range(len(newloops)),key=lambda i:abs(signed(newloops[i])))
            outer=newloops[exterior]; holes=[l for i,l in enumerate(newloops) if i!=exterior]
            if signed(outer)<=0 or any(signed(h)>=0 for h in holes): raise ValueError('ambiguous loop nesting/orientation')
            polygon=Polygon(xy[outer],[xy[h] for h in holes])
            if not polygon.is_valid: raise ValueError('invalid boundary polygon')
            old_polys=[Polygon(xy[face]) for face in old]; domain=unary_union(old_polys)
            area_tol=max(float(areas[ids].sum())*1e-10,plane_tolerance**2*10)
            if abs(sum(p.area for p in old_polys)-domain.area)>area_tol: raise ValueError('overlapping source faces')
            if polygon.symmetric_difference(domain).area>area_tol: raise ValueError('boundary coverage differs')
            lookup={tuple(xy[z]):int(z) for loop in newloops for z in loop}
            new=[]
            for tri in constrained_delaunay_triangles(polygon).geoms:
                face=[lookup[tuple(p)] for p in list(tri.exterior.coords)[:3]]
                if cross2(xy[face[1]]-xy[face[0]],xy[face[2]]-xy[face[0]])<0: face[1],face[2]=face[2],face[1]
                new.append(face)
            new=np.array(new,dtype=np.int64)
            if len(new)>=len(old): raise ValueError('no triangle reduction')
            newnorm,newarea=geometry(v,new)
            if np.any(newarea<=1e-20) or np.any(newnorm@n<1-normal_tolerance): raise ValueError('degenerate or flipped result')
            if abs(newarea.sum()-areas[ids].sum())>area_tol: raise ValueError('3D area changed')
            union=unary_union([Polygon(xy[t]) for t in new])
            coverage=union.symmetric_difference(domain).area
            if coverage>area_tol or abs(sum(Polygon(xy[t]).area for t in new)-union.area)>area_tol: raise ValueError('triangulation coverage differs')
            if components(new)[1]!=1: raise ValueError('triangulation disconnected')
            rec.update(changed=True,output_triangles=len(new),removed_vertices=removed,
                       protected_vertices=sorted(protected&set(int(x) for x in patch_vertices)),
                       max_collinear_deviation=max_shift,coverage_symmetric_difference=float(coverage),
                       area_delta=float(newarea.sum()-areas[ids].sum()),holes=len(holes))
            new_attrs={}
            for k,a in attrs.items():
                byvertex={int(vertex):a[i,c] for i in ids for c,vertex in enumerate(f[i])}
                new_attrs[k]=np.array([[byvertex[int(vertex)] for vertex in face] for face in new])
        except (ValueError,KeyError) as exc:
            rec['reason']=str(exc); new=old.copy(); new_attrs={k:attrs[k][ids] for k in attrs}
        output.extend(new); output_labels.extend([label]*len(new))
        provenance.extend([ids[:] for _ in new] if rec['changed'] else [[i] for i in ids])
        if mats is not None: output_mats.extend([mats[ids[0]]]*len(new) if rec['changed'] else mats[ids])
        for k in attrs: output_attrs[k].extend(new_attrs[k])
        rec['output_start']=len(output)-len(new); rec['output_stop']=len(output); records.append(rec)
    result=np.array(output,np.int64)
    before=topology(f); after=topology(result); proposed_after=after.copy()
    rollback=None
    if cross_patch_adjacency(f,labels)!=cross_patch_adjacency(result,output_labels): rollback='cross-patch adjacency changed'
    if before['edge_components']!=after['edge_components']: rollback='edge components changed'
    if after['nonmanifold_edges']>before['nonmanifold_edges']: rollback='new nonmanifold edge'
    if rollback:
        result=f.copy(); after=before.copy(); output_mats=[] if mats is None else mats.copy()
        output_attrs=attrs.copy(); provenance=[[i] for i in range(len(f))]
    return Result(v,result,None if mats is None else np.asarray(output_mats),
                  {k:np.asarray(a) for k,a in output_attrs.items()},provenance,
                  dict(triangles_before=len(f),triangles_after=len(result),area_before=float(areas.sum()),
                       area_after=float(geometry(v,result)[1].sum()),topology_before=before,topology_after=after,
                       rollback=rollback,proposed_topology=proposed_after,patches=records,attribute_channels=list(attrs),
                       material_channel_present=mats is not None,
                       missing_attribute_validation='Absent UV/material/normal channels cannot be validated; no such validation is claimed.',
                       tolerances=dict(plane=plane_tolerance,collinear=collinear_tolerance,normal_dot=normal_tolerance,
                                       attribute=attribute_tolerance),max_output_vertex_displacement=0.))

