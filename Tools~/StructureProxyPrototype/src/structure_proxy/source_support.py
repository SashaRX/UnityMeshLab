"""Read-only raw-surface evidence for proposed finite boundary contacts.

This does not move or reconstruct geometry. Both incident face orientations must
have same-oriented source triangle support along the full proposed contact interval. Triangles
are selected by normal and finite plane distance, then their projected finite
domains are intersected with the interval. A positive length interval alone does
not authorize a bridge between arbitrary source-unbacked islands.
"""
import numpy as np
from shapely.geometry import Polygon,LineString
from shapely.ops import unary_union
from .planar_network import c,basis

class SourceSurfaceSupport:
    def __init__(self,vertices,faces,*,distance_tolerance=0.002,normal_dot_tolerance=1e-5,coverage_fraction=0.999,source_label='raw source'):
        self.v=np.asarray(vertices,float);self.f=np.asarray(faces,int);self.tris=self.v[self.f]
        self.n,self.a=c.geometry(self.v,self.f)
        self.distance_tolerance=distance_tolerance;self.normal_dot_tolerance=normal_dot_tolerance
        self.coverage_fraction=coverage_fraction;self.source_label=source_label
    def __call__(self,rec,v,f):
        a,b=np.array(rec['start']),np.array(rec['end']);length=np.linalg.norm(b-a)
        normals,_=c.geometry(v,f[rec['faces']]);parts=[]
        for normal in normals:
            ids=np.flatnonzero((self.n@normal>1-self.normal_dot_tolerance)&(self.a>0))
            if len(ids):
                distance=np.max(abs((self.tris[ids]-a)@normal),axis=1)
                ids=ids[distance<=self.distance_tolerance]
            bb=basis(normal); line=LineString(np.array([a,b])@bb);polys=[];source_ids=[]
            for i in ids:
                poly=Polygon(self.tris[i]@bb)
                if poly.distance(line)<=self.distance_tolerance:
                    polys.append(poly);source_ids.append(int(i))
            if polys:
                domain=unary_union(polys); covered=domain.buffer(self.distance_tolerance,quad_segs=1).intersection(line).length
                fraction=min(1.,covered/max(line.length,1e-30))
            else:fraction=0.
            parts.append(dict(covered_fraction=float(fraction),source_faces=source_ids))
        return dict(supported=all(p['covered_fraction']>=self.coverage_fraction for p in parts),kind='finite same-oriented raw surface domains on both incident orientations',
                    source=self.source_label,distance_tolerance=self.distance_tolerance,normal_dot_tolerance=self.normal_dot_tolerance,
                    required_coverage_fraction=self.coverage_fraction,incident_support=parts)
