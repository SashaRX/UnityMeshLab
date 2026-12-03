"""Freeze auditable source-derived planar-network snapshots (no source mutation)."""
from pathlib import Path
import argparse,json,hashlib,numpy as np
from shapely.geometry import Polygon
from shapely.ops import unary_union
from . import planar_network as p
from .bounded_contact import snap_numerical_contacts
from .source_support import SourceSurfaceSupport

def sha(path):return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def validate_surface(v,f,r):
    # Independently group by oriented source plane via provenance, including
    # disconnected coplanar patches. Finite union AND multiplicity area are checked.
    normals,area=p.c.geometry(v,f);groups=[];labels=[]
    for i,n in enumerate(normals):
        d=float(v[f[i,0]]@n);match=None
        for k,g in enumerate(groups):
            if n@g['normal']>1-1e-10 and max(abs(v[f[i]]@g['normal']-g['offset']))<1e-8:match=k;break
        if match is None:match=len(groups);groups.append(dict(normal=n,offset=d,input=[],output=[]))
        groups[match]['input'].append(i);labels.append(match)
    output_normals,output_areas=p.c.geometry(r.vertices,r.faces)
    minimum_normal_dot=1.0
    for i,ids in enumerate(r.source_faces):
        if not ids:raise RuntimeError("missing source provenance")
        dots=normals[ids]@output_normals[i];minimum_normal_dot=min(minimum_normal_dot,float(dots.min()))
        if output_areas[i]<=0 or np.any(dots<1-1e-10):raise RuntimeError("output winding differs from oriented input source faces")
        labs={labels[x] for x in ids}
        if len(labs)!=1:raise RuntimeError('output provenance crosses distinct planes')
        groups[next(iter(labs))]['output'].append(i)
    details=[]
    for g in groups:
        bb=p.basis(g['normal']);a=[Polygon(v[t]@bb) for t in f[g['input']]];b=[Polygon(r.vertices[t]@bb) for t in r.faces[g['output']]]
        aa=unary_union(a);zz=unary_union(b);difference=float(aa.symmetric_difference(zz).area);delta=sum(x.area for x in b)-sum(x.area for x in a)
        # A conformance endpoint may differ only at the stated numerical epsilon.
        tolerance=max(1e-8,aa.area*1e-9)
        if difference>tolerance or abs(delta)>tolerance:raise RuntimeError(f'finite plane coverage mismatch {difference}, {delta}')
        details.append(dict(input_faces=g['input'],output_faces=g['output'],union_area_before=float(aa.area),union_area_after=float(zz.area),
                            symmetric_difference=difference,multiplicity_area_delta=float(delta),normal=g['normal'].tolist(),offset=g['offset']))
    return dict(minimum_input_output_normal_dot=minimum_normal_dot,oriented_plane_groups=len(groups),max_symmetric_difference=max(x['symmetric_difference'] for x in details),
                sum_symmetric_difference=sum(x['symmetric_difference'] for x in details),max_multiplicity_area_delta=max(abs(x['multiplicity_area_delta']) for x in details),groups=details)
