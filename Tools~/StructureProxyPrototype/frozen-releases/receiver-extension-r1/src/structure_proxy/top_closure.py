"""Cover a reviewed header with a verified source-backed upward-facing top."""
from __future__ import annotations
from dataclasses import dataclass,asdict
import numpy as np
from shapely.geometry import Polygon,box
from shapely.ops import unary_union
from .model import MeshData,StageResult,plain
from .reviewed_section import SectionSettings,reviewed_section,triangle_soup


@dataclass(frozen=True)
class TopClosureSettings:
    level_tolerance:float=.02
    minimum_coverage:float=.99
    normal_threshold:float=.98
    def __post_init__(self):
        if not np.isfinite(self.level_tolerance) or self.level_tolerance<=0:raise ValueError('Positive finite level tolerance required')
        if not 0<self.minimum_coverage<=1:raise ValueError('minimum_coverage must be inside (0,1]')
        if not 0<self.normal_threshold<=1:raise ValueError('normal_threshold must be inside (0,1]')


def groups(values,weights,tol):
    order=np.argsort(values);out=[]
    for i in order:
        if not out or values[i]-out[-1][-1][0]>tol:out.append([])
        out[-1].append((float(values[i]),float(weights[i])))
    return [float(np.average([v for v,w in q],weights=[w for v,w in q])) for q in out]

def close_reviewed_header(section_result:StageResult,source:MeshData,settings:TopClosureSettings=TopClosureSettings())->StageResult:
    """Fail if no upward source cohort covers the finite header footprint.

    The source identity must match the reviewed section producer. The closure is
    a source-derived envelope, not proof of literal raw-surface coincidence.
    """
    r=plain(section_result.report)
    if r.get('input_content_sha256')!=source.digest():raise ValueError('Section source identity mismatch')
    mesh=section_result.mesh
    if mesh.corner_attributes or mesh.vertex_attributes or mesh.face_attributes or mesh.materials is not None:
        raise NotImplementedError('Top closure attribute/material transfer is not implemented')
    F=np.array(r['frame']);o=np.array(r['origin']);world=mesh.triangles.copy();local=(world-o)@F;oldtop=float(r['header']['top'])
    if F.shape!=(3,3) or not np.allclose(F.T@F,np.eye(3),atol=1e-10,rtol=0) or np.linalg.det(F)<0:
        raise ValueError('Invalid reviewed orthonormal frame')
    hi=[];capids=[]
    for p in r['pieces']:
        if set(p['inputKinds'])&{'main-header-fascia','main-header-end-return'}:hi.extend(range(p['outputStart'],p['outputStop']))
        if 'source-supported-header-top-closure' in p['inputKinds']:capids.extend(range(p['outputStart'],p['outputStop']))
    if not hi:raise ValueError('Input lacks explicit structural fascia/end-return provenance')
    hi=np.array(hi);topverts=local[hi][abs(local[hi,:,1]-oldtop)<settings.level_tolerance*.01];sl,sr=topverts[:,0].min(),topverts[:,0].max();back,front=topverts[:,2].min(),topverts[:,2].max();footprint=box(sl,back,sr,front)
    sourceids=np.array(r['sourceFaces'],dtype=np.int64);t=(source.triangles[sourceids]-o)@F;cr=np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0]);area=np.linalg.norm(cr,axis=1)/2;n=cr/np.maximum(2*area[:,None],1e-20);cent=t.mean(1);up=n[:,1]>settings.normal_threshold
    if not footprint.is_valid or footprint.area<=0:raise ValueError('Degenerate header footprint')
    modes=groups(cent[up,1],area[up],settings.level_tolerance);candidates=[]
    for level in modes:
        if level<oldtop-settings.level_tolerance:continue
        mask=up&(abs(cent[:,1]-level)<settings.level_tolerance);dom=unary_union([Polygon(tr[:,[0,2]]) for tr in t[mask]]);coverage=footprint.intersection(dom).area/footprint.area
        candidates.append({'level':level,'coverage':coverage,'sourceProjectedArea':dom.area,'sourceFaceIds':sourceids[mask].tolist(),'sourceHeightRange':[float(t[mask,:,1].min()),float(t[mask,:,1].max())],'sourceFootprintWkt':dom.wkt})
    eligible=[q for q in candidates if q['coverage']>=settings.minimum_coverage]
    if not eligible:raise ValueError('No upward source layer covers the header footprint at requested coverage')
    selected=min(eligible,key=lambda q:q['level']);level=selected['level'];snap=settings.level_tolerance*.01;changed=[]
    # Canonical corner positions make the three old sides and new top share edges.
    for i in hi:
        for j in range(3):
            if abs(local[i,j,1]-oldtop)>=snap:continue
            local[i,j,1]=level
            for axis,ends in [(0,[sl,sr]),(2,[back,front])]:
                closest=min(ends,key=lambda x:abs(x-local[i,j,axis]))
                if abs(closest-local[i,j,axis])<snap:local[i,j,axis]=closest
            changed.append([int(i),j])
    localcap=np.array([[[sl,level,back],[sl,level,front],[sr,level,front]],[[sl,level,back],[sr,level,front],[sr,level,back]]])
    if capids and capids!=list(range(min(capids),min(capids)+2)):raise ValueError('Closure provenance must identify two consecutive faces')
    if capids:
        if len(capids)!=2:raise ValueError('Existing closure is not the expected rectangular two-triangle cap')
        local[capids]=localcap;added=0;start=min(capids)
    else:start=len(local);local=np.concatenate([local,localcap]);added=2
    output=local@F.T+o
    if not added and abs(level-oldtop)<1e-12:
        output=world.copy();changed=[]
    r['triangles']=len(output);r['header']['top']=level;r['claim']='Source-supported closed-top header with source-section entrance; whole model remains an open-shell diagnostic, not a baked asset.'
    if added:r['pieces'].append({'axis':1,'sign':1,'distance':level,'inputKinds':['source-supported-header-top-closure'],'triangles':2,'outputStart':start,'outputStop':start+2})
    for p in r['pieces']:
        if p.get('inputKinds')==['source-supported-header-top-closure']:p['distance']=level
    r['omissions']=[q for q in r['omissions'] if not q.startswith('Separate highest top cap omitted.')]
    r['omissions'].append('Fine lip geometry and separate decorative slab thickness remain abstracted; one horizontal top closure is retained at the covering source up-layer.')
    r['topClosure']={'rule':'Choose nearest upward source plane cohort covering at least minimumCoverage of existing source-derived header boundary; extend fascia/end-return upper vertices to that level and close with +up winding. Do not synthesize a detached decorative slab.','minimumCoverage':settings.minimum_coverage,'previousHeaderTop':oldtop,'selectedLayer':selected,'consideredLayers':candidates,'footprintWkt':footprint.wkt,'footprintArea':footprint.area,'heightChange':level-oldtop,'addedTriangles':added,'topFaceRange':[start,start+2],'adjustedSideVertices':changed,'sourceContentSha256':source.digest(),'parentContentSha256':section_result.mesh.digest()}
    cap=output[start:start+2];cross=np.cross(cap[:,1]-cap[:,0],cap[:,2]-cap[:,0]);normals=cross/np.linalg.norm(cross,axis=1)[:,None]
    dot=normals@F[:,1]
    cap_domain=unary_union([Polygon(tr[:,[0,2]]) for tr in localcap])
    uncovered=footprint.difference(cap_domain).area
    if np.min(dot)<1-1e-10 or uncovered>1e-10:raise RuntimeError('Closure failed upward winding or finite footprint coverage')
    lineage=list(mesh.lineage)
    cap_lineage=tuple(selected['sourceFaceIds'])
    if added:lineage.extend([cap_lineage,cap_lineage])
    else:
        for i in capids:lineage[i]=cap_lineage
    result=triangle_soup(output,provenance={'stage':'source-supported-top-closure','parent':plain(mesh.provenance)},lineage=tuple(lineage))
    r.update(stage='reviewed-section-with-top',completed_top_closure=True,output_content_sha256=result.digest(),
             closure_settings=asdict(settings),top_validation={'minimum_actual_up_normal_dot':float(np.min(dot)),
             'missing_footprint_area':float(uncovered),'source_coverage':float(selected['coverage']),
             'single_sided_upward_covering':True},
             topology_contract='Explicit disconnected triangles. Top face positions cover the boundary; indexed seam construction is separate.')
    return StageResult(result,r)


def reviewed_section_with_top(source,source_face_ids,up,section_settings=SectionSettings(),top_settings=TopClosureSettings()):
    intermediate=reviewed_section(source,source_face_ids,up,section_settings)
    try:return close_reviewed_header(intermediate,source,top_settings)
    except (ValueError,IndexError) as exc:raise ValueError('Reviewed header closure unsupported: '+str(exc)) from exc
