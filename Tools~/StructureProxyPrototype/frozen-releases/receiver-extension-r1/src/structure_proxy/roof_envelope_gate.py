"""Conservative convex finite-roof eligibility; does not discover roofs."""
import numpy as np
from shapely.geometry import Polygon
from shapely.ops import unary_union

def validate_convex_roof(planes, vertices_by_plane, up, tolerance):
    up=np.asarray(up,float); up=up/np.linalg.norm(up)
    chosen=[p for p in planes if np.dot(p['normal'],up)>.5 and len(vertices_by_plane.get(p['id'],[]))]
    if not chosen:return {'supported':False,'reason':'No finite upward roof supports.'}
    vertices=np.concatenate([np.asarray(vertices_by_plane[p['id']],float)for p in chosen])
    violations=[]
    for p in chosen:
        worst=float(np.max(vertices@np.asarray(p['normal'])-p['distance']))
        if worst>tolerance:violations.append({'plane':p['id'],'maximumViolation':worst})
    if violations:return {'supported':False,'reason':'Finite roof supports are not one consistent convex upper envelope.','violations':violations}
    # Project footprints to the up-orthogonal plane. Separate roof islands and
    # unsupported openings cannot be bridged by the plane halfspaces.
    axis=np.eye(3)[np.argmin(abs(up))];u=np.cross(up,axis);u/=np.linalg.norm(u);v=np.cross(up,u)
    domains=[]
    for p in chosen:
        pts=np.asarray(vertices_by_plane[p['id']],float)
        poly=Polygon(np.c_[pts@u,pts@v])
        if not poly.is_valid:return {'supported':False,'reason':'Roof boundary ordering is invalid.'}
        domains.append(poly)
    footprint=unary_union(domains).buffer(tolerance).buffer(-tolerance)
    if footprint.geom_type!='Polygon' or len(footprint.interiors):return {'supported':False,'reason':'Roof footprint is disconnected or contains holes.'}
    return {'supported':True,'planeIds':[p['id']for p in chosen],'maximumViolation':max(float(np.max(vertices@p['normal']-p['distance']))for p in chosen),'footprintArea':footprint.area,'tolerance':tolerance}
