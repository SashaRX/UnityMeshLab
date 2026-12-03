"""Reconstruct finite structural-host domains without donor silhouette fringes."""
import numpy as np
from shapely.geometry import Polygon
from shapely.ops import unary_union

def polygons(g):
 if g.is_empty:return []
 if g.geom_type=='Polygon':return [g]
 return [p for g in getattr(g,'geoms',[])for p in polygons(g)]

def evidence(region,donor,max_extent,max_area):
 if region.is_empty or region.area<=1e-12:return None
 ps=polygons(region)
 if len(ps)!=1:return None
 extent=np.ptp(np.array(ps[0].exterior.coords),axis=0)
 if region.area>max_area or extent.max()>max_extent:return None
 coverage=region.intersection(donor).area/region.area
 if coverage<.995:return None
 return dict(area=float(region.area),extent=extent.tolist(),donorCoverage=float(coverage),regionWkt=region.wkt)

def reconstruct_host(host,donor,tolerance,max_extent,max_area):
 """Only finite hole/notch closures; never let donor exterior define the host.

 Notches require both existing structural continuations to follow the chord,
 and a bounded swept area with donor evidence. Largest openings are retained.
 """
 report=dict(notches=[],holes=[],rejectedHoles=[]);out=[]
 for ci,poly in enumerate(polygons(host)):
  retained=[]
  for hi,ring in enumerate(poly.interiors):
   region=Polygon(ring);ev=evidence(region,donor,max_extent,max_area)
   if ev is None:retained.append(ring);report['rejectedHoles'].append(dict(component=ci,hole=hi,area=region.area,regionWkt=region.wkt))
   else:report['holes'].append(dict(component=ci,hole=hi,**ev))
  poly=Polygon(poly.exterior,retained)
  # At most one deletion per source boundary node: bounded, no retry schedule.
  maximum=len(poly.exterior.coords)
  for iteration in range(maximum):
   points=np.asarray(poly.exterior.coords)[:-1];count=len(points);choices=[]
   for i in range(count):
    a=points[i];incoming=a-points[(i-1)%count];li=np.linalg.norm(incoming)
    if li<=1e-12:continue
    for skip in range(3,count-1):
     j=(i+skip)%count;b=points[j];outgoing=points[(j+1)%count]-b;lo=np.linalg.norm(outgoing);chord=b-a;lc=np.linalg.norm(chord)
     if min(lo,lc)<=1e-12:continue
     if incoming@chord/(li*lc)<.9998 or outgoing@chord/(lo*lc)<.9998:continue
     # Same-line continuity uses existing contour precision, not a new close.
     if abs(incoming[0]*chord[1]-incoming[1]*chord[0])/li>tolerance:continue
     if abs(outgoing[0]*chord[1]-outgoing[1]*chord[0])/lo>tolerance:continue
     # Keep the complementary boundary arc and close it from a back to b.
     keep=[points[(j+k)%count]for k in range(count-skip+1)]
     if len(keep)<3:continue
     cand=Polygon(keep,poly.interiors)
     if not cand.is_valid:continue
     # The operation fills a notch, never removes a structural region.
     if poly.difference(cand).area>1e-8:continue
     region=cand.difference(poly);ev=evidence(region,donor,max_extent,max_area)
     if ev is not None:choices.append((skip,region.area,i,j,cand,ev))
   if not choices:break
   _,_,i,j,poly,ev=max(choices,key=lambda x:(x[0],x[1],-x[2],-x[3]))
   report['notches'].append(dict(component=ci,iteration=iteration,chord=[points[i].tolist(),points[j].tolist()],**ev))
   poly=poly.simplify(tolerance,preserve_topology=True)
  out.append(poly)
 result=unary_union(out)
 if len(polygons(result))!=len(polygons(host)):raise ValueError('Host components merged: reject domain')
 report.update(hostArea=float(host.area),resultArea=float(result.area),inputExteriorVertices=sum(len(p.exterior.coords)-1 for p in polygons(host)),outputExteriorVertices=sum(len(p.exterior.coords)-1 for p in polygons(result)),donorFringeOutsideHostArea=float(donor.difference(result).area))
 return result,report

def retain_fringe(host, previous):
 return previous.difference(host)

