"""Explicit semantic versus provenance fields and fail-closed availability masks.

No field name is automatically treated as an owner/material/normal selector.
The caller supplies this channel contract based on a verified capture manifest.
Original arrays remain intact; a separate semantic view exists only for analysis.
"""
from dataclasses import dataclass,asdict
import numpy as np
from .model import MeshData,plain
from .analysis_adjacency import analyze_chart_boundaries,AnalysisAdjacency


@dataclass(frozen=True)
class ChannelRoles:
    provenance_vertex_fields:tuple=()
    required_corner_channels:tuple=()
    presence_masks:tuple=()
    require_materials:bool=False
    def validate(self,source):
        if len(set(self.provenance_vertex_fields))!=len(self.provenance_vertex_fields):raise ValueError('Duplicate provenance channel role')
        if any(k not in source.vertex_attributes for k in self.provenance_vertex_fields):raise ValueError('Declared provenance field is absent')
        if len(dict(self.presence_masks))!=len(self.presence_masks):raise ValueError('Duplicate presence-mask mapping')
        for channel,mask in self.presence_masks:
            if mask not in source.vertex_attributes:raise ValueError('Presence-mask field is absent')
            a=source.vertex_attributes[mask]
            if a.shape!=(len(source.vertices),) or not np.isin(a,[0,1]).all():raise ValueError('Presence mask must have one 0/1 value per vertex')


def semantic_view(source,roles):
    roles.validate(source)
    return MeshData(source.vertices,source.faces,source.origin,source.materials,source.corner_attributes,
        {k:v for k,v in source.vertex_attributes.items()if k not in roles.provenance_vertex_fields},
        source.face_attributes,source.provenance,source.lineage,source.face_labels)


def contact_channel_issue(source,i,ci,j,cj,roles=ChannelRoles()):
    a,b=source.faces[i,[ci,(ci+1)%3]];y,x=source.faces[j,[(cj+1)%3,cj]];masks=dict(roles.presence_masks)
    if roles.require_materials and source.materials is None:return 'unknown required material assignment'
    for name in roles.required_corner_channels:
        if name not in source.corner_attributes:return 'unknown required corner channel: '+name
        if name in masks and not np.all(source.vertex_attributes[masks[name]][[a,b,y,x]]==1):return 'unknown required channel presence: '+name
    if source.materials is not None and source.materials[i]!=source.materials[j]:return 'material seam mismatch'
    for name,data in source.face_attributes.items():
        if not np.allclose(data[i],data[j],rtol=0,atol=1e-10):return 'face attribute mismatch: '+name
    for name,data in source.vertex_attributes.items():
        if name in roles.provenance_vertex_fields:continue
        if not np.allclose(data[[a,b]],data[[y,x]],rtol=0,atol=1e-10):return 'vertex attribute mismatch: '+name
    for name,data in source.corner_attributes.items():
        if not np.allclose(data[i,[ci,(ci+1)%3]],data[j,[(cj+1)%3,cj]],rtol=0,atol=1e-10):return 'corner attribute mismatch: '+name
    return None


def analyze_with_channel_roles(source,roles=ChannelRoles()):
    digest=source.digest();view=semantic_view(source,roles);base=analyze_chart_boundaries(view);accepted=[];blocked=[];links=[]
    for rec in base.report['accepted_links']:
        left,right=rec['halfedges'];i,ci=left['face'],left['local_edge'];j,cj=right['face'],right['local_edge']
        issue=contact_channel_issue(source,i,ci,j,cj,roles);record=plain(rec);record['source_content_sha256']=digest
        if issue:record['reason']=issue;blocked.append(record)
        else:accepted.append(record);links.append((i,ci,j,cj))
    report=plain(base.report);report.update(source_content_sha256=digest,semantic_view_content_sha256=view.digest(),
        channel_roles=asdict(roles),accepted_links=accepted,accepted_link_count=len(accepted),
        rejected_links=plain(base.report['rejected_links'])+blocked,rejected_link_count=len(base.report['rejected_links'])+len(blocked),
        source_vertices_indices_attributes_unchanged=True,source_provenance_fields_ignored_for_geometry=list(roles.provenance_vertex_fields),
        required_missing_channels_fail_closed=True)
    if source.digest()!=digest:raise RuntimeError("Source changed during channel-aware analysis")
    return AnalysisAdjacency(digest,tuple(links),report)
