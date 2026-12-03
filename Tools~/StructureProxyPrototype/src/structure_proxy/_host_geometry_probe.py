"""UNQUALIFIED HOST PROBE. Never use this as an approved generation stage.

The actual-indexed-source variant changes r28 geometry and is intentionally
rejected. See HOST_EXTENSION_STATUS.md and host-indexed-difference.json.
"""
"""Rebuild finite structural wall hosts without projected decorative fringe contours.
Edge-connected source support patches select hosts; donors close bounded openings.
Broad source base strips supply one lower continuation level, not decorative corners.
"""
from pathlib import Path
import argparse,json,struct,hashlib,numpy as np
from shapely.geometry import Polygon,box,LineString
from shapely.ops import unary_union,transform
from shapely import wkt,constrained_delaunay_triangles
from .host_domain_rules import reconstruct_host,polygons

def build_host_geometry(v,f,owners,net,z):
    """Pure frozen-r28 geometric recipe using supplied indexed source connectivity.

    This private core returns triangles and provenance, never globally welds them.
    Public entry points must validate the upstream source/network/base contract.
    """
    raw=v[f];origin=z['origin']
    diag=float(np.linalg.norm(np.ptp(v,axis=0)));planes=[q for q in net['planes']if not wkt.loads(q['domainWkt']).is_empty];ns=np.array([q['normal']for q in planes]);areas=np.array([wkt.loads(q['domainWkt']).area for q in planes]);frames=[]
    for n in ns:
     for m in ns:
      if abs(n@m)<.05:
       mm=m-n*(m@n);mm/=np.linalg.norm(mm);F=np.c_[n,mm,np.cross(n,mm)];frames.append((float(sum(areas*np.max(abs(ns@F),axis=1)**4)),F))
    frame=max(frames,key=lambda x:x[0])[1];sloped=np.max(abs(ns@frame),axis=1)<.999;result=(ns[sloped]*areas[sloped,None]).sum(0);up=frame[:,np.argmax(abs(result@frame))];up*=1 if up@result>=0 else -1
    # Explicit limited-model eligibility before changing any geometry.
    from .roof_envelope_gate import validate_convex_roof
    roof_planes=[q for q in planes if np.array(q['normal'])@up>.5]
    roof_vertices={}
    for q in roof_planes:
     domain=wkt.loads(q['domainWkt'])
     if domain.geom_type!='Polygon' or len(domain.interiors):
      raise RuntimeError('Unsupported finite roof: expected one simple polygon per plane, with no holes.')
     roof_vertices[q['id']]=np.array(domain.exterior.coords)@np.array(q['basis']).T+np.array(q['normal'])*q['distance']
    roof_gate=validate_convex_roof(roof_planes,roof_vertices,up,diag*.0002)
    if not roof_gate['supported']:raise RuntimeError('Unsupported convex-roof stage: '+json.dumps(roof_gate))
    raw_roof_ids=np.unique(np.concatenate([q['sourceFaces']for q in roof_planes]));raw_roof_points=raw[raw_roof_ids].reshape(-1,3)-origin
    roof_gate['sourceUpperEnvelopeMaximumViolation']=max(float(np.max(raw_roof_points@q['normal']-q['distance']))for q in roof_planes)
    roof_gate['sourceEnvelopeTolerance']=diag*.002
    if roof_gate['sourceUpperEnvelopeMaximumViolation']>roof_gate['sourceEnvelopeTolerance']:
     raise RuntimeError('Unsupported source roof: RAW support exceeds the explicit coarse envelope displacement tolerance.')
    cr=np.cross(raw[:,1]-raw[:,0],raw[:,2]-raw[:,0]);ar=np.linalg.norm(cr,axis=1)/2;norm=cr/np.maximum(2*ar[:,None],1e-20);replacements={};reports=[]
    # Shared-coordinate edge connectivity is geometric and independent of owner IDs.
    sourcefaces=f
    def edge_components(ids):
     links={};adj={int(i):set()for i in ids}
     for fi in ids:
      face=sourcefaces[fi]
      for u,vv in zip(face,np.roll(face,-1)):
       e=tuple(sorted((int(u),int(vv))))
       for other in links.get(e,[]):adj[int(fi)].add(other);adj[other].add(int(fi))
       links.setdefault(e,[]).append(int(fi))
     unseen=set(adj);groups=[]
     while unseen:
      start=min(unseen);unseen.remove(start);pending=[start];group=[]
      while pending:
       current=pending.pop();group.append(current)
       for nb in adj[current]&unseen:unseen.remove(nb);pending.append(nb)
      groups.append(group)
     return groups
    for plane in planes:
     pid=plane['id'];n=np.array(plane['normal']);basis=np.array(plane['basis']);d=plane['distance']
     if abs(n@up)>.1:continue
     residual=np.max(abs((raw-origin)@n-d),axis=1);parallel=abs(norm@n)>.995;eligible=np.flatnonzero(parallel&(residual<=diag*.0007));patches=edge_components(eligible);hostids=[];support_records=[]
     for ids in patches:
      pts=(raw[ids].reshape(-1,3)-origin)@basis;span=np.ptp(pts,axis=0);area=float(ar[ids].sum())
      if area>=diag*diag*.002 and span.min()>=diag*.04:
       hostids.extend(ids);support_records.append(dict(sourceFaceIds=ids,area=area,projectedExtent=span.tolist(),maximumPlaneResidual=float(residual[ids].max())))
     if not hostids:continue
     donorids=np.flatnonzero((residual<=diag*.014)&~np.isin(np.arange(len(raw)),hostids));hostowners=np.unique(owners[hostids]).tolist();donorowners=np.unique(owners[donorids]).tolist()
     def project_ids(ids):
      pp=[Polygon((x-origin)@basis)for x in raw[ids]];return unary_union([q for q in pp if q.area>1e-10])
     host=project_ids(hostids).buffer(diag*.00003,join_style=2).buffer(-diag*.00003,join_style=2).simplify(diag*.0001,preserve_topology=True);donor=project_ids(donorids)
     structural,proof=reconstruct_host(host,donor,diag*.0001,diag*.08,diag*diag*.004)
     up2=up@basis;up2/=np.linalg.norm(up2);horizontal=np.array([up2[1],-up2[0]]);F=np.c_[horizontal,up2]
     def to_local(x,y,z=None):
      q=np.array([x,y]).T@F;return q[...,0],q[...,1]
     def from_local(x,y,z=None):
      q=np.array([x,y]).T@F.T;return q[...,0],q[...,1]
     local=transform(to_local,structural);bounds=local.bounds;base_candidates=[]
     # Base support is a union of finite parallel RAW footprints below the host,
     # not a whole-owner or source-object classification. Decorative upper bands
     # cannot affect this lower continuation level.
     baseids=np.flatnonzero(residual<=diag*.02);base_projection=transform(to_local,project_ids(baseids));band=box(bounds[0],bounds[1]-diag*.08,bounds[2],bounds[1]+diag*.0001);base_projection=base_projection.intersection(band).buffer(diag*.00003,join_style=2).buffer(-diag*.00003,join_style=2)
     for poly in polygons(base_projection):
      lo=np.array(poly.bounds[:2]);hi=np.array(poly.bounds[2:]);width,height=hi-lo
      if height<diag*.02 or width<2*height:continue
      if hi[1]<bounds[1]-diag*.003:continue
      base_candidates.append(dict(sourceFaceIds=baseids.tolist(),floor=float(lo[1]),top=float(hi[1]),width=float(width),finiteSupportDomainWkt=poly.wkt))
     # Upper contact band is finite source support connected to the literal host
     # top, with broad lateral coverage. Only its height is used; decorative side
     # corners and donor notches never become the structural host contour.
     upperids=np.flatnonzero(residual<=diag*.02);upper_projection=transform(to_local,project_ids(upperids));upper_band=box(bounds[0]-diag*.05,bounds[3]-diag*.008,bounds[2]+diag*.05,bounds[3]+diag*.04);upper_projection=upper_projection.intersection(upper_band).buffer(diag*.00003,join_style=2).buffer(-diag*.00003,join_style=2);top_candidates=[]
     for poly in polygons(upper_projection):
      q=poly.bounds;width=q[2]-q[0];height=q[3]-q[1]
      if q[1]>bounds[3]+diag*.0002 or q[3]<=bounds[3]+diag*.0002:continue
      if width<(bounds[2]-bounds[0])*.2 or width<2*height:continue
      top_candidates.append(dict(top=float(q[3]),width=float(width),finiteSupportDomainWkt=poly.wkt,sourceCandidateFaceIds=upperids.tolist()))
     # Prefer a finite retained roof-eave boundary as the upper contact. This
     # bridges the structural cornice thickness without importing donor x-corners.
     roof_edges=[]
     for roof in planes:
      rn=np.array(roof['normal'])
      if abs(rn@up)<.5:continue
      ts=z['triangles'][z['plane_ids']==roof['id']];counts={}
      for face in ts:
       for q,rr in zip(face,np.roll(face,-1,axis=0)):
        key=tuple(sorted((tuple(np.round(q,8)),tuple(np.round(rr,8)))));counts[key]=counts.get(key,0)+1
      for key,count in counts.items():
       if count!=1:continue
       edge=np.array(key);coords=(edge-origin)@basis@F;span=abs(coords[1,0]-coords[0,0]);height=float(coords[:,1].max());normaldist=float(np.max(abs((edge-origin)@n-d)))
       if span<diag*.1 or np.ptp(coords[:,1])>diag*.0002:continue
       if normaldist>diag*.04 or not(bounds[3]<height<bounds[3]+diag*.05):continue
       overlap=max(0.,min(coords[:,0].max(),bounds[2])-max(coords[:,0].min(),bounds[0]))
       if overlap<min(span,bounds[2]-bounds[0])*.5:continue
        # Continue the finite eave inward to the wall/roof plane intersection,
       # rather than stopping at the lower overhanging eave height.
       signed=(edge-origin)@n-d;onwall=edge-signed[:,None]*n
       shift=(roof['distance']-(onwall-origin)@rn)/(rn@up);contact=onwall+shift[:,None]*up
       roof_domain=wkt.loads(roof['domainWkt']);rb=np.array(roof['basis']);mid=contact.mean(0);finite=roof_domain.buffer(diag*.0001).covers(__import__('shapely').geometry.Point((mid-origin)@rb))
       if not finite:continue
       contactheight=float(((contact-origin)@basis@F)[:,1].mean())
       roof_edges.append(dict(roofPlane=roof['id'],worldEdge=edge.tolist(),worldWallRoofContact=contact.tolist(),top=contactheight,overlap=overlap,normalDistance=normaldist,finiteRoofMidpointSupported=True))
     # Broad finite source contact bands; narrow donors cannot choose the interface.
     top=None
     if top_candidates:
      tc=sorted(top_candidates,key=lambda q:q['top']);weights=np.array([q['width']for q in tc]);top=tc[np.searchsorted(np.cumsum(weights),sum(weights)/2)]['top']
     if roof_edges:top=min(q['top']for q in roof_edges)
     floor=None;floor_support=None
     if base_candidates:
      reference=LineString([(bounds[0],bounds[1]+diag*.0001),(bounds[2],bounds[1]+diag*.0001)]);required=local.intersection(reference).length*.8
      levels=sorted(set(float(y)for poly in polygons(base_projection)for x,y in poly.exterior.coords if y<bounds[1]))
      for level in levels:
       probe=LineString([(bounds[0],level+diag*.000001),(bounds[2],level+diag*.000001)]);supported=base_projection.intersection(probe).length
       if supported>=required:
        floor=level;floor_support=dict(requiredAggregateWidth=required,supportedWidth=float(supported),probeHeight=level+diag*.000001,rule='First lower level with80% of structural-host aggregate lateral support; narrow columnfeet cannot set floor.');break
      if floor is None:floor=bounds[1]
      extended=[]
      for poly in polygons(local):
       outer=np.array(poly.exterior.coords);outer[outer[:,1]<=bounds[1]+diag*.0002,1]=floor
       extended.append(Polygon(outer,[np.array(r.coords)for r in poly.interiors]))
      local=unary_union(extended)
     if top is not None:
      extended=[]
      for poly in polygons(local):
       outer=np.array(poly.exterior.coords);outer[outer[:,1]>=bounds[3]-diag*.0002,1]=top;extended.append(Polygon(outer,[np.array(r.coords)for r in poly.interiors]))
      local=unary_union(extended)
     contact_bands=[]
     # Source-connected shallow upper components identify structural cornice contact
     # levels. Tall wall patches and isolated post/trim pieces cannot set this band.
     raw_local=(raw-origin)@basis@F;lowest=raw_local[:,:,1].min(1);highest=raw_local[:,:,1].max(1)
     upper_component_ids=np.flatnonzero((residual<=diag*.02)&(lowest>=bounds[3]-diag*.02)&(highest<=bounds[3]+diag*.04))
     for ids in edge_components(upper_component_ids):
      footprint=transform(to_local,project_ids(ids))
      if footprint.is_empty or footprint.area<=1e-12:continue
      xmin,ymin,xmax,ymax=footprint.bounds;width=xmax-xmin;height=ymax-ymin
      if height<=diag*.0001 or width<4*height or width<(bounds[2]-bounds[0])*.2:continue
      if ymin>bounds[3] or ymax<bounds[3]:continue
      if top is None:continue
      band=box(max(xmin,bounds[0]-diag*.05),ymin,min(xmax,bounds[2]+diag*.05),top)
      local=unary_union([local,band]);contact_bands.append(dict(bottom=ymin,top=top,lateralBounds=[xmin,xmax],sourceFaceIds=ids,sourceFootprintArea=footprint.area,rectangleArea=band.area,rule='Broad edge-connected shallow source component spanning host top supplies bounded contact strip; no owner selector.'))
     # Clip the extended contact receiver below every upward roof support plane.
     # This is a convex-roof gate, not a general solution for non-convex roof sets.
     roof_clips=[]
     for roof in planes:
      rn=np.array(roof['normal']);rd=roof['distance']
      if rn@up<.5:continue
      # Sutherland-Hodgman clipping of a large finite domain against one halfspace.
      limit=diag*4;ring=[[-limit,-limit],[limit,-limit],[limit,limit],[-limit,limit]]
      coeff=(basis@F).T@rn;constant=rd-d*(n@rn)
      result=[]
      for aa,bb in zip(ring,ring[1:]+ring[:1]):
       aa=np.array(aa);bb=np.array(bb);sa=aa@coeff-constant;sb=bb@coeff-constant
       if sa<=0:result.append(aa)
       if (sa<=0)!=(sb<=0):result.append(aa+(bb-aa)*sa/(sa-sb))
      if len(result)<3:continue
      previous=local.area;local=local.intersection(Polygon(result));roof_clips.append(dict(roofPlane=roof['id'],removedProjectedArea=float(previous-local.area)))
     orientation_sum=float(sum(ar[hostids]*(norm[hostids]@n)));orientation_sign=1 if orientation_sum>=0 else -1
     clean=transform(from_local,local).simplify(diag*.001,preserve_topology=True);ts=[]
     for poly in polygons(clean):
      for face in constrained_delaunay_triangles(poly).geoms:
       xyz=np.array(face.exterior.coords)[:3]@basis.T+n*d+origin
       if np.cross(xyz[1]-xyz[0],xyz[2]-xyz[0])@n*orientation_sign<0:xyz=xyz[[0,2,1]]
       ts.append(xyz)
     replacements[pid]=np.array(ts);reports.append(dict(plane=pid,sourceOrientationAreaSum=orientation_sum,sourceOrientationSign=orientation_sign,finiteContactBands=contact_bands,roofHalfspaceClips=roof_clips,hostOwners=hostowners,donorOwners=donorowners,supportPatches=support_records,classificationMaximumPatchResidual=diag*.0007,ownerIndependentGeometry=True,baseCandidates=base_candidates,selectedSourceBaseFloor=floor,floorSupportProbe=floor_support,upperContactCandidates=top_candidates,selectedSourceContactTop=top,retainedRoofContactEdges=roof_edges,hostDomainWkt=host.wkt,structuralDomainWkt=structural.wkt,resultDomainWkt=clean.wkt,sourceOpeningProof=proof,sourceHostFaceIds=hostids,outputTriangles=len(ts),contourRule='Only source host boundary and collinear donor-supported small-opening closure. Broad lower strips supply floor continuation; donor fringes cannot create outer corners or notches.'))
    
    keep=np.flatnonzero(~np.isin(z['plane_ids'],list(replacements)));out=[*z['triangles'][keep]];labels=z['plane_ids'][keep].tolist();ranges=[]
    for pid,ts in replacements.items():
     start=len(out);out.extend(ts);labels.extend([pid]*len(ts));ranges.append(dict(plane=pid,outputFaceStart=start,outputFaceStop=len(out)))
    out=np.array(out)
    report=dict(roofEligibility=roof_gate,candidateTriangles=len(out),retainedBaseFaceIds=keep.tolist(),
                retainedBaseGeometryExact=bool(np.array_equal(out[:len(keep)],z['triangles'][keep])),
                planes=reports,replacementRanges=ranges,source_connectivity='actual supplied indexed faces; no coordinate bucket merge',
                source_roof_envelope_budget_fraction=.002,finite_roof_consistency_fraction=.0002)
    return out,np.array(labels),report
