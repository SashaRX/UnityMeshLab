"""Opt-in, bounded numerical contact correction, never a distance-bucket weld.

Contacts require a positive-length near-collinear boundary interval, an explicit
producer/source support contract, compatible attributes/materials and opposed
boundary directions. Fixed patch normals are simultaneous linear constraints.
Overlapping parallel sheets and point-only meetings are rejected. Vertices move
only in a constrained least-norm solution, with a hard reported displacement cap.
"""
import numpy as np
from .planar_network import c,patch_partition,basis,interpolate,interval_candidates
from shapely.geometry import Polygon
from scipy.sparse import coo_matrix
from scipy.sparse.linalg import lsqr


def numerical_contacts(v,f,limit):
    boundary=[u[0] for u in c.edges(f).values() if len(u)==1];ns,_=c.geometry(v,f);out=[]
    for k,(i,a,b) in enumerate(boundary):
        d=v[b]-v[a];length=np.linalg.norm(d)
        if length<limit*10:continue
        d/=length
        for j,x,y in boundary[k+1:]:
            if i==j:continue
            e=v[y]-v[x];el=np.linalg.norm(e)
            if el<limit*10 or d@(e/el)>-1+1e-10:continue
            pp=v[[x,y]]-v[a];ts=pp@d;dist=np.linalg.norm(pp-ts[:,None]*d,axis=1)
            if max(dist)>limit or max(dist)<1e-8:continue
            lo=max(0.,float(min(ts)));hi=min(length,float(max(ts)))
            if hi-lo<limit*10:continue
            rec=dict(faces=[i,j],source_faces=[[i],[j]],edges=[[a,b],[x,y]],start=(v[a]+lo*d).tolist(),end=(v[a]+hi*d).tolist(),length=hi-lo,max_line_distance=float(max(dist)))
            if abs(ns[i]@ns[j])>1-1e-10:
                bb=basis(ns[i]);aa=Polygon(v[f[i]]@bb);zz=Polygon(v[f[j]]@bb)
                if aa.intersection(zz).area>1e-14:rec['reject']='parallel overlapping or double sheets'
                elif ns[i]@ns[j]<0:rec['reject']='opposite planar orientation'
            out.append(rec)
    return out


def snap_numerical_contacts(v,f,*,contact_support,materials=None,corner_attributes=None,
                             displacement_limit=0.0005,protected_vertices=(),attribute_tolerance=1e-10):
    v,f,attrs=c.validate_input(v,f,materials,corner_attributes);mats=None if materials is None else np.asarray(materials)
    if not 0<displacement_limit<=0.0005:raise ValueError('This diagnostic bounds numerical corrections to at most 0.5 mm')
    candidates=numerical_contacts(v,f,displacement_limit);accepted=[];rejected=[];protected=set(protected_vertices)
    for rec in candidates:
        if 'reject' not in rec:
            i,j=rec['faces'];evidence=contact_support(rec,v,f);rec['support']=evidence
            if not evidence.get('supported'):rec['reject']='no producer/source support contract'
            elif any(z in protected for edge in rec['edges'] for z in edge):rec['reject']='protected geometry'
            elif mats is not None and mats[i]!=mats[j]:rec['reject']='material seam'
            else:
                for k,a in attrs.items():
                    for point in (rec['start'],rec['end']):
                        if not np.allclose(interpolate(v,f[i],a[i],point),interpolate(v,f[j],a[j],point),atol=attribute_tolerance,rtol=0):rec['reject']='attribute seam: '+k
        (rejected if 'reject' in rec else accepted).append(rec)
    if not accepted:return v.copy(),dict(accepted_contacts=[],rejected_contacts=rejected,moved_vertices=[],max_displacement=0.,rollback=None)
    patches,_=patch_partition(v,f,mats,attrs,1e-8,attribute_tolerance);normals,areas=c.geometry(v,f)
    rows=[];cols=[];values=[];rhs=[]
    def equation(coefficients,target):
        row=len(rhs);rhs.append(float(target))
        for col,value in coefficients:
            if value:rows.append(row);cols.append(col);values.append(float(value))
    # A patch gets a single offset variable, not independently perturbed normals.
    # Offset units are lightly weighted so the minimum solution favors geometry,
    # while hard constraints retain exact parallel orientation of each patch.
    for pi,ids in enumerate(patches):
        normal=normals[ids[0]]
        for z in np.unique(f[ids]):equation([(int(z)*3+k,normal[k]) for k in range(3)]+[(len(v)*3+pi,-1)],0)
    for z in protected:
        for k in range(3):equation([(int(z)*3+k,1)],0)
    exact_constraints=[]
    for rec in interval_candidates(v,f,1e-8):
        if 'reject' in rec: continue
        rec['source_faces']=[[i] for i in rec['faces']]
        if not contact_support(rec,v,f).get('supported'): continue
        i,j=rec['faces']
        if mats is not None and mats[i]!=mats[j]: continue
        if any(not np.allclose(interpolate(v,f[i],a[i],point),interpolate(v,f[j],a[j],point),atol=attribute_tolerance,rtol=0) for a in attrs.values() for point in (rec['start'],rec['end'])): continue
        exact_constraints.append(rec)
    for rec in accepted+exact_constraints:
        a,b=rec['edges'][0];x,y=rec['edges'][1]
        for p,q,r,s in ((a,b,x,y),(x,y,a,b)):
            d=v[q]-v[p];dd=d@d
            for z in (r,s):
                t=float((v[z]-v[p])@d/dd)
                if -displacement_limit/np.sqrt(dd)<=t<=1+displacement_limit/np.sqrt(dd):
                    if np.linalg.norm(v[z]-v[p])<=displacement_limit: t=0.
                    elif np.linalg.norm(v[z]-v[q])<=displacement_limit: t=1.
                    else: t=min(1.,max(0.,t))
                    target=v[p]+t*d-v[z]
                    for k in range(3):equation([(z*3+k,1),(p*3+k,-(1-t)),(q*3+k,-t)],target[k])
    matrix=coo_matrix((values,(rows,cols)),shape=(len(rhs),len(v)*3+len(patches))).tocsr()
    solution=lsqr(matrix,np.array(rhs),atol=1e-13,btol=1e-13,iter_lim=10000)
    delta=solution[0][:len(v)*3].reshape(-1,3);result=v+delta
    if protected: result[list(protected)]=v[list(protected)]
    delta=result-v
    residual=float(np.max(abs(matrix@solution[0]-rhs)));dist=np.linalg.norm(delta,axis=1)
    nn,aa=c.geometry(result,f);dot=np.sum(nn*normals,axis=1);max_plane_error=0.
    for ids in patches:
        n=normals[ids[0]];offsets=(result[np.unique(f[ids])]-v[np.unique(f[ids])])@n
        max_plane_error=max(max_plane_error,float(np.ptp(offsets)))
    reason=None
    if residual>1e-8:reason='inconsistent simultaneous contact/plane constraints'
    if dist.max()>displacement_limit+1e-12:reason='displacement cap exceeded'
    if np.any(aa<1e-16) or np.any(dot<1-1e-10):reason='orientation changed'
    if max_plane_error>1e-8:reason='plane orientation constraint failed'
    report=dict(accepted_contacts=accepted,rejected_contacts=rejected,existing_exact_contact_constraints=exact_constraints,displacement_limit=displacement_limit,
                max_displacement=float(dist.max()),max_constraint_residual=residual,max_patch_plane_error=max_plane_error,
                max_normal_dot_change=float(np.max(abs(1-dot))),area_before=float(areas.sum()),area_after=float(aa.sum()),
                moved_vertices=[dict(vertex=int(i),delta=delta[i].tolist(),distance=float(dist[i])) for i in np.flatnonzero(dist>1e-12)],
                bounds_before=[v[np.unique(f)].min(0).tolist(),v[np.unique(f)].max(0).tolist()],
                bounds_after=[result[np.unique(f)].min(0).tolist(),result[np.unique(f)].max(0).tolist()],rollback=reason)
    if reason:return v.copy(),report
    return result,report




