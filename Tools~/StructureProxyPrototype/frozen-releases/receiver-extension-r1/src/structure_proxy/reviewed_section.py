"""Explicit reviewed-region paired sections; automatic semantic discovery is unsupported.

This is an intermediate open-top construction. Use reviewed_section_with_top
for a completed reviewed-region candidate; a missing covering layer is an error.
No coordinate deduplication is used to infer source or generated adjacency.
"""
from __future__ import annotations
from dataclasses import dataclass,asdict
from collections import defaultdict
import numpy as np
from shapely.geometry import Polygon,box
from shapely import constrained_delaunay_triangles
from shapely.ops import unary_union
from .model import MeshData,StageResult,plain


@dataclass(frozen=True)
class SectionSettings:
    tolerance: float=.02
    lobe_fraction: float=.75
    horizontal_normal_threshold: float=.98
    front_normal_threshold: float=.99
    minimum_top_area: float=.1
    def __post_init__(self):
        if not np.isfinite(self.tolerance) or self.tolerance<=0:raise ValueError('Positive finite section tolerance required')
        if not 0<self.lobe_fraction<1:raise ValueError('lobe_fraction must be inside (0,1)')
        for value in (self.horizontal_normal_threshold,self.front_normal_threshold):
            if not 0<value<=1:raise ValueError('Normal thresholds must be inside (0,1]')
        if not np.isfinite(self.minimum_top_area) or self.minimum_top_area<0:raise ValueError('Invalid minimum_top_area')


def triangle_soup(world,*,provenance,lineage):
    """Explicitly disconnected triangles, not a fabricated indexed manifold."""
    world=np.asarray(world,float)
    return MeshData(world.reshape(-1,3),np.arange(world.size//3,dtype=np.int64).reshape(-1,3),
                    provenance=provenance,lineage=lineage)


def cluster(vals,weights,tol):
    order=np.argsort(vals);out=[]
    for i in order:
        if not out or vals[i]-out[-1]['max']>tol:out.append({'values':[],'weights':[],'max':float(vals[i])})
        out[-1]['values'].append(float(vals[i]));out[-1]['weights'].append(float(weights[i]));out[-1]['max']=float(vals[i])
    return [(float(np.average(g['values'],weights=g['weights'])),float(sum(g['weights']))) for g in out]

def polys(g):
    if g.is_empty:return []
    return [g] if g.geom_type=='Polygon' else [p for q in g.geoms for p in polys(q)]

def section(t,height,tol):
    segs=[]
    for tri in t:
        pts=[]
        for a,b in zip(tri,np.roll(tri,-1,axis=0)):
            if (a[1]-height)*(b[1]-height)<0:
                p=a+(b-a)*(height-a[1])/(b[1]-a[1]);pts.append(p[[0,2]])
        if len(pts)==2 and np.linalg.norm(pts[1]-pts[0])>tol*.01:segs.append(np.array(pts))
    xx=np.concatenate([s[:,0] for s in segs]);xc=np.array([v for v,_ in cluster(xx,np.ones(len(xx)),tol)])
    bins=[]
    for a,b in zip(xc[:-1],xc[1:]):
        mid=(a+b)/2;zs=[]
        for s in segs:
            if s[:,0].min()-tol*.01<=mid<=s[:,0].max()+tol*.01 and abs(s[1,0]-s[0,0])>tol*.01:
                zs.append(s[0,1]+(s[1,1]-s[0,1])*(mid-s[0,0])/(s[1,0]-s[0,0]))
        if zs:bins.append([a,b,max(zs)])
    zz=cluster(np.array([b[2] for b in bins]),np.array([b[1]-b[0] for b in bins]),tol)
    for b in bins:b[2]=min(zz,key=lambda p:abs(p[0]-b[2]))[0]
    merged=[]
    for b in bins:
        if merged and abs(merged[-1][2]-b[2])<1e-9 and abs(merged[-1][1]-b[0])<tol:merged[-1][1]=b[1]
        else:merged.append(b)
    return merged

def lobes(bins,fraction):
    heights=[b[2] for b in bins];cut=min(heights)+(max(heights)-min(heights))*fraction;out=[]
    for b in bins:
        if b[2]<=cut:continue
        if out and abs(out[-1][-1][1]-b[0])<1e-8:out[-1].append(b)
        else:out.append([b])
    return out,cut

def profile(bins,base):
    p=[[bins[0][0],base],[bins[0][0],bins[0][2]]]
    for i,b in enumerate(bins):
        p.append([b[1],b[2]])
        if i+1<len(bins):p.append([b[1],bins[i+1][2]])
    p.append([bins[-1][1],base]);return Polygon(p).simplify(1e-9)

def reviewed_section(source:MeshData,source_face_ids,up,settings:SectionSettings=SectionSettings())->StageResult:
    """Extract an intermediate from caller-reviewed raw faces, not a whole building.

    The region must expose two nested support profiles, a portal, soffit and
    fascia. Failure to find unambiguous evidence is not replaced by a box.
    Coordinate units are meters; area settings are square meters.
    """
    ids=np.asarray(source_face_ids)
    if ids.ndim!=1 or not len(ids) or not np.issubdtype(ids.dtype,np.integer) or ids.min()<0 or ids.max()>=len(source.faces) or len(np.unique(ids))!=len(ids):
        raise ValueError('Reviewed region requires unique valid integer sourceFaceIds')
    if source.corner_attributes or source.vertex_attributes or source.face_attributes or source.materials is not None:
        raise NotImplementedError('Reviewed section attribute/material transfer is not implemented')
    up=np.array(up,float,copy=True)
    if up.shape!=(3,) or not np.isfinite(up).all() or np.linalg.norm(up)==0:raise ValueError('A finite nonzero up vector is required')
    up/=np.linalg.norm(up);raw=source.triangles[ids]
    cr=np.cross(raw[:,1]-raw[:,0],raw[:,2]-raw[:,0]);area=np.linalg.norm(cr,axis=1)/2;n=cr/np.maximum(2*area[:,None],1e-20);hn=n-(n@up)[:,None]*up;_,V=np.linalg.eigh((hn.T*area)@hn);front=V[:,-1];direction=float(front@(hn*area[:,None]).sum(0))
    if abs(direction)<1e-12:raise ValueError('Reviewed region has ambiguous forward direction')
    front*=np.sign(direction);right=np.cross(up,front);F=np.c_[right,up,front]
    projected=raw@F;origin=right*((projected[:,:,0].min()+projected[:,:,0].max())/2)+front*projected[:,:,2].min();t=(raw-origin)@F;nn=n@F;ymin=t[:,:,1].min();ymax=t[:,:,1].max();H=ymax-ymin;cent=t.mean(1)
    ups=nn[:,1]>settings.horizontal_normal_threshold;downs=nn[:,1]<-settings.horizontal_normal_threshold
    up_modes=cluster(cent[ups,1],area[ups],settings.tolerance);down_modes=cluster(cent[downs,1],area[downs],settings.tolerance)
    step=max([(y,w) for y,w in up_modes if ymin+.1*H<y<ymin+.8*H],key=lambda p:p[1])[0]
    soffit=max([(y,w) for y,w in down_modes if y>step+.2*H],key=lambda p:p[1])[0]
    low=section(t,(ymin+step)/2,settings.tolerance);high=section(t,(step+soffit)/2,settings.tolerance);ll,lc=lobes(low,settings.lobe_fraction);hl,hc=lobes(high,settings.lobe_fraction)
    if len(ll)!=2 or len(hl)!=2:raise ValueError('Reviewed stage requires exactly two unambiguous paired section lobes')
    low_ranges=[(q[0][0],q[-1][1]) for q in ll];back_candidates=[b for b in high if not any(b[0]>=lo-settings.tolerance and b[1]<=hi+settings.tolerance for lo,hi in low_ranges)]
    back_modes=cluster(np.array([b[2] for b in back_candidates]),np.array([b[1]-b[0] for b in back_candidates]),settings.tolerance)
    depth_floor=min(b[2] for b in high)+.2*(max(b[2] for b in high)-min(b[2] for b in high));base=max([p for p in back_modes if p[0]>depth_floor],key=lambda p:p[1])[0]
    triangles=[];labels=[];records=[]
    def add(ts,label):
        start=len(triangles);triangles.extend(ts);labels.extend([label]*len(ts));records.append({'kind':label,'start':start,'stop':len(triangles),'triangles':len(ts)})
    def quad(p,label):add([np.array(p)[[0,1,2]],np.array(p)[[0,2,3]]],label)
    def vertical(poly,lo,hi,label):
        for p,q in zip(np.array(poly.exterior.coords)[:-1],np.array(poly.exterior.coords)[1:]):
            if abs(p[1]-base)<1e-8 and abs(q[1]-base)<1e-8:continue
            quad([[p[0],lo,p[1]],[q[0],lo,q[1]],[q[0],hi,q[1]],[p[0],hi,p[1]]],label)
    supports=[]
    for j,lb in enumerate(ll):
        match=[hb for hb in hl if min(lb[-1][1],hb[-1][1])-max(lb[0][0],hb[0][0])>settings.tolerance]
        if len(match)!=1:raise ValueError('Section lobes cannot be matched unambiguously')
        hb=[b.copy() for b in match[0]];hb[0][0]=lb[0][0];hb[-1][1]=lb[-1][1]
        lp=profile(lb,base);hp=profile(hb,base)
        if hp.difference(lp).area>settings.tolerance**2:raise ValueError('Upper profile is not nested in lower profile')
        vertical(lp,ymin,step,'support-lower');vertical(hp,step,soffit,'support-upper')
        for p in polys(lp.difference(hp)):
            for tr in constrained_delaunay_triangles(p).geoms:
                coords=np.array(tr.exterior.coords)[:3];ts=np.c_[coords[:,0],np.full(3,step),coords[:,1]]
                if np.cross(ts[1]-ts[0],ts[2]-ts[0])[1]<0:ts=ts[[0,2,1]]
                add([ts],'support-step-ledge')
        supports.append({'lowerProfile':list(lp.exterior.coords),'upperProfile':list(hp.exterior.coords),'height':[float(ymin),float(step),float(soffit)]})
    # Portal evidence is the second major down-facing plane mode below the structural soffit.
    portal_modes=[p for p in down_modes if step< p[0] <soffit-settings.tolerance*2]
    ceiling=max(portal_modes,key=lambda p:p[1])[0];cm=downs&(abs(cent[:,1]-ceiling)<settings.tolerance*2);cp=t[cm];xmin=cp[:,:,0].min();xmax=cp[:,:,0].max();rear=cp[:,:,2].min()
    # Source major recess depth is retained; shallow nested frame/plinth layers are explicitly removed.
    for j,s in enumerate(supports):
        lo=min(p[0] for p in s['lowerProfile']);hi=max(p[0] for p in s['lowerProfile'])
        inner=hi if (lo+hi)/2<0 else lo;edge=xmin if (lo+hi)/2<0 else xmax
        wall=[[inner,ymin,base],[edge,ymin,base],[edge,soffit,base],[inner,soffit,base]]
        quad(wall if edge>inner else wall[::-1],'flat-side-wall-receiver')
    quad([[xmin,ymin,rear],[xmax,ymin,rear],[xmax,ceiling,rear],[xmin,ceiling,rear]],'flat-door-recess-receiver')
    for x in [xmin,xmax]:
        reveal=[[x,ymin,rear],[x,ymin,base],[x,ceiling,base],[x,ceiling,rear]]
        quad(reveal[::-1] if x==xmin else reveal,'portal-deep-reveal')
    quad([[xmin,ceiling,rear],[xmax,ceiling,rear],[xmax,ceiling,base],[xmin,ceiling,base]],'portal-inner-ceiling')
    quad([[xmin,ceiling,base],[xmax,ceiling,base],[xmax,soffit,base],[xmin,soffit,base]],'portal-upper-band')
    sm=downs&(abs(cent[:,1]-soffit)<settings.tolerance*2);sq=t[sm];sl=sq[:,:,0].min();sr=sq[:,:,0].max();sz=sq[:,:,2].max()
    # Preserve main header/front fascia; omit only separate highest top slab.
    front_mask=(nn[:,2]>settings.front_normal_threshold)&(cent[:,1]>soffit+settings.tolerance)
    fm=cluster(cent[front_mask,2],area[front_mask],settings.tolerance)
    fascia_depth=max(fm,key=lambda p:p[1])[0]
    fmask=front_mask&(abs(cent[:,2]-fascia_depth)<settings.tolerance)
    fq=t[fmask];sl=fq[:,:,0].min();sr=fq[:,:,0].max()
    top_modes=[p for p in up_modes if p[0]>soffit+settings.tolerance and p[1]>settings.minimum_top_area]
    fascia_top=min(top_modes,key=lambda p:p[0])[0]
    quad([[sl,soffit,base],[sr,soffit,base],[sr,soffit,fascia_depth],[sl,soffit,fascia_depth]],'structural-soffit-open-sheet')
    quad([[sl,soffit,fascia_depth],[sr,soffit,fascia_depth],[sr,fascia_top,fascia_depth],[sl,fascia_top,fascia_depth]],'main-header-fascia')
    for x in [sl,sr]:
        end=[[x,soffit,base],[x,soffit,fascia_depth],[x,fascia_top,fascia_depth],[x,fascia_top,base]]
        quad(end if x==sl else end[::-1],'main-header-end-return')
    # Merge coplanar contiguous vertical rectangles into actual L-shaped side polygons.
    ts=np.array(triangles);groups=defaultdict(list)
    for i,tr in enumerate(ts):
        cr=np.cross(tr[1]-tr[0],tr[2]-tr[0]);n=cr/np.linalg.norm(cr);axis=np.argmax(abs(n));sign=np.sign(n[axis]);k=(axis,int(sign),round(float(tr[:,axis].mean()),7));groups[k].append(i)
    out=[];pieces=[]
    for (axis,sign,d),ii in groups.items():
        other=[i for i in range(3) if i!=axis];dom=unary_union([Polygon(ts[i][:,other]) for i in ii]);start=len(out)
        for p in polys(dom):
            p=p.simplify(1e-7,preserve_topology=True)
            for tr in constrained_delaunay_triangles(p).geoms:
                coords=np.array(tr.exterior.coords)[:3];xyz=np.zeros((3,3));xyz[:,axis]=d;xyz[:,other]=coords
                if np.cross(xyz[1]-xyz[0],xyz[2]-xyz[0])[axis]*sign<0:xyz=xyz[[0,2,1]]
                out.append(xyz)
        pieces.append({'axis':int(axis),'sign':int(sign),'distance':d,'inputKinds':sorted(set(labels[i] for i in ii)),'triangles':len(out)-start,'outputStart':start,'outputStop':len(out)})
    out=np.array(out);world=out@F.T+origin
    report={'claim':'Source-section diagnostic, not universal or bake certified. Exact stepped support profiles are generic to this explicit audit ROI. Main soffit is an open sheet; global junction topology remains unvalidated.','triangles':len(out),'unmergedTriangles':len(ts),'sourceFaces':ids.tolist(),'frame':F.tolist(),'origin':origin.tolist(),'upModes':up_modes,'downModes':down_modes,'stepHeight':step,'soffitHeight':soffit,'baseDepth':base,'header':{'frontDepth':fascia_depth,'top':fascia_top,'xBounds':[float(sl),float(sr)]},'portal':{'xBounds':[float(xmin),float(xmax)],'ceiling':ceiling,'backDepth':rear},'supports':supports,'lowerSection':low,'upperSection':high,'pieces':pieces,'omissions':['Shallow wall plinth step and nested portal raised trim are flattened into unvalidated receiver candidates.','Door frame, fanlight and glazing are represented by a single recessed receiver.','Separate highest top cap omitted. Main fascia and end returns retained with bevels abstracted; source details remain donors, no bake performed.'],'limitations':['No guarantee of watertight topology; source is an open shell and soffit/support junctions may have T-junctions.','No actual bake, UVs, material, screen-space validation or general-model acceptance test.','Audit ROI is supplied, not automatic semantic entrance discovery.','Parameter lobe-fraction requires an exposed nested section and may not generalize to arbitrary architectures.']}
    report.update(stage='reviewed-section-intermediate',settings=asdict(settings),input_content_sha256=source.digest(),
                  automatic_discovery_supported=False,completed_top_closure=False,
                  topology_contract='Explicit disconnected construction triangles. No coordinate-only weld; boundary conformance is separate.')
    lineage=tuple(tuple(int(i) for i in ids) for _ in world)
    mesh=triangle_soup(world,provenance={'stage':'reviewed-section-intermediate','raw_source':plain(source.provenance)},lineage=lineage)
    report['output_content_sha256']=mesh.digest()
    return StageResult(mesh,report)
