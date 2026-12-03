import numpy as np
from shapely.geometry import LineString

def simplify_profile(points,axis,tolerance):
 """Simplify in the actual transverse plane; Shapely ignores Z ordinates."""
 p=np.asarray(points,float);axis=np.asarray(axis,float);axis=axis/np.linalg.norm(axis)
 e=np.eye(3)[abs(axis).argmin()];u=np.cross(axis,e);u/=np.linalg.norm(u);basis=np.c_[u,np.cross(axis,u)];center=p[0]
 uv=(p-center)@basis;simple=np.array(LineString(uv).simplify(tolerance,preserve_topology=False).coords)
 return center+simple@basis.T
