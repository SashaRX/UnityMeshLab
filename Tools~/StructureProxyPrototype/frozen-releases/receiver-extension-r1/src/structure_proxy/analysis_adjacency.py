"""Opt-in auxiliary chart adjacency for SOURCE ANALYSIS, never a topology weld.

Coordinates only find candidates. An admitted link additionally requires a
unique reciprocal full boundary halfedge, positive length, same-oriented
coplanar support, unambiguous geometric multiplicity and continuity of every
supplied channel. Original positions, indices and attributes are never changed.
This graph is not enabled by cleanup/network or by strict host analysis.
"""
from __future__ import annotations
from dataclasses import dataclass,asdict
from collections import defaultdict
import math
import numpy as np
from .model import MeshData,freeze
from .connected_planar_cleanup import edges,geometry


@dataclass(frozen=True)
class AnalysisAdjacencySettings:
    plane_tolerance:float=1e-8
    normal_dot_tolerance:float=1e-10
    attribute_tolerance:float=1e-10
    minimum_edge_length:float=1e-10
    def __post_init__(self):
        for name,value in asdict(self).items():
            if not math.isfinite(value) or value<0:raise ValueError('Invalid '+name)
        if self.plane_tolerance>1e-8 or self.normal_dot_tolerance>1e-10 or self.attribute_tolerance>1e-10:
            raise ValueError('Analysis graph cannot relax validated geometric/attribute guards')


@dataclass(frozen=True)
class AnalysisAdjacency:
    source_content_sha256:str
    links:tuple
    report:dict
    def __post_init__(self):
        object.__setattr__(self,'links',tuple(tuple(int(i) for i in q) for q in self.links))
        object.__setattr__(self,'report',freeze(self.report))
    def components(self,source:MeshData,face_ids):
        if source.digest()!=self.source_content_sha256:raise ValueError('Analysis graph source identity mismatch')
        values=list(face_ids)
        if any(not isinstance(i,(int,np.integer)) for i in values):raise ValueError('Source face IDs must be integers')
        ids=set(int(i) for i in values)
        if any(i<0 or i>=len(source.faces) for i in ids):raise ValueError('Out-of-range source face')
        adjacent={i:set() for i in ids}
        for uses in edges(source.faces).values():
            used=[i for i,_,_ in uses if i in ids]
            for i in used:adjacent[i].update(j for j in used if j!=i)
        for i,ci,j,cj in self.links:
            if i in ids and j in ids:adjacent[i].add(j);adjacent[j].add(i)
        unseen=set(ids);groups=[]
        while unseen:
            seed=min(unseen);unseen.remove(seed);stack=[seed];group=[]
            while stack:
                i=stack.pop();group.append(i)
                for j in sorted(adjacent[i]&unseen):unseen.remove(j);stack.append(j)
            groups.append(sorted(group))
        return groups


def analyze_chart_boundaries(source:MeshData,settings=AnalysisAdjacencySettings())->AnalysisAdjacency:
    """Build a content-bound *analysis* graph with a complete admission report.

    Missing UV/material channels remain unvalidated. No source chart seam is
    removed or certified; graph edges only group finite geometric evidence.
    File SHA256, if known, is retained from source provenance in addition to the
    canonical content hash. Unsupported unknown channels must be mapped before
    MeshData creation; the normal NPZ loader refuses them.
    """
    digest=source.digest();v=source.vertices;f=source.faces;indexed=edges(f);normals,areas=geometry(v,f)
    # Hash exact endpoint pairs only to find possible reciprocal finite edges.
    # This map neither joins vertices nor defines graph membership by itself.
    groups=defaultdict(list)
    for i,face in enumerate(f):
        for ci in range(3):
            a,b=int(face[ci]),int(face[(ci+1)%3]);key=tuple(sorted((tuple(v[a]),tuple(v[b]))))
            groups[key].append((i,ci,a,b))
    accepted=[];rejected=[];unmatched=0
    for uses in groups.values():
        boundary=[q for q in uses if len(indexed[tuple(sorted(q[2:]))])==1]
        if not boundary:continue
        if len(uses)==1:unmatched+=1;continue
        record=dict(halfedges=[dict(face=i,local_edge=ci,vertices=[a,b]) for i,ci,a,b in uses])
        reason=None
        if len(uses)!=2 or len(boundary)!=2:reason='ambiguous geometric edge multiplicity or non-boundary incidence'
        if reason is None:
            (i,ci,a,b),(j,cj,x,y)=uses;length=float(np.linalg.norm(v[b]-v[a]))
            record.update(length=length,start=v[a].tolist(),end=v[b].tolist())
            if length<=settings.minimum_edge_length or min(areas[i],areas[j])<=1e-20:reason='degenerate finite edge or face'
            elif i==j:reason='self contact'
            elif not np.array_equal(v[a],v[y]) or not np.array_equal(v[b],v[x]):reason='not reciprocal boundary direction'
            else:
                dot=float(normals[i]@normals[j]);residual=float(np.max(abs((v[f[j]]-v[a])@normals[i])))
                record.update(normal_dot=dot,plane_residual=residual)
                if dot<1-settings.normal_dot_tolerance or residual>settings.plane_tolerance:reason='not same-oriented coplanar support'
                elif source.materials is not None and source.materials[i]!=source.materials[j]:reason='material mismatch'
                else:
                    for k,data in source.face_attributes.items():
                        if not np.allclose(data[i],data[j],atol=settings.attribute_tolerance,rtol=0):reason='face attribute mismatch: '+k
                    for k,data in source.vertex_attributes.items():
                        if not np.allclose(data[[a,b]],data[[y,x]],atol=settings.attribute_tolerance,rtol=0):reason='vertex attribute mismatch: '+k
                    for k,data in source.corner_attributes.items():
                        if not np.allclose(data[i,[ci,(ci+1)%3]],data[j,[(cj+1)%3,cj]],atol=settings.attribute_tolerance,rtol=0):reason='corner attribute mismatch: '+k
        if reason is None:
            record.update(admitted=True,analysis_only=True,source_content_sha256=digest)
            accepted.append(record)
        else:record['reason']=reason;rejected.append(record)
    links=tuple((q['halfedges'][0]['face'],q['halfedges'][0]['local_edge'],q['halfedges'][1]['face'],q['halfedges'][1]['local_edge']) for q in accepted)
    channels=[group+':'+k for group in ('vertex_attributes','corner_attributes','face_attributes') for k in getattr(source,group)]
    report=dict(stage='auxiliary-source-analysis-adjacency',source_content_sha256=digest,source_file_sha256=source.provenance.get('raw_file_sha256'),
                coordinate_convention='source vertices relative to supplied origin',origin=source.origin.tolist(),settings=asdict(settings),accepted_links=accepted,rejected_links=rejected,unmatched_boundary_halfedges=unmatched,
                accepted_link_count=len(accepted),rejected_link_count=len(rejected),material_channel_present=source.materials is not None,
                validated_attribute_channels=channels,unknown_channel_status='Unknown channels are not accepted by the typed loader; no hidden channel is validated.',
                absent_channels_notice='Absent UV/material/normal channels are not validated. Analysis links do not authorize seam removal.',
                topology_weld_performed=False,source_vertices_indices_attributes_unchanged=True,enabled_by_default=False,
                rule='Unique full reciprocal finite boundary halfedges, same-oriented coplanarity and supplied-channel continuity; graph only.')
    if source.digest()!=digest:raise RuntimeError('Input changed during source analysis')
    return AnalysisAdjacency(digest,links,report)
