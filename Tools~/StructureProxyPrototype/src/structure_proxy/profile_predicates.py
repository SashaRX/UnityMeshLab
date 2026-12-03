"""Exact rational predicates/distances for nondegenerate finite source triangles.
Floats are interpreted as their exact stored binary values, not uncertain real
capture positions. No geometric epsilon, float dot product or rounded decision.
"""
from fractions import Fraction as Q
import math

def vec(p):
    result=tuple(x if isinstance(x,Q) else Q(float(x)) for x in p)
    if len(result)!=3:raise ValueError('expected 3D point')
    return result

def sub(a,b):return tuple(x-y for x,y in zip(a,b))
def add(a,b):return tuple(x+y for x,y in zip(a,b))
def mul(a,k):return tuple(x*k for x in a)
def dot(a,b):return sum(x*y for x,y in zip(a,b))
def cross(a,b):return (a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])
def edges(t):return [(t[i],t[(i+1)%3]) for i in range(3)]
def normal(t):return cross(sub(t[1],t[0]),sub(t[2],t[0]))
def inside(p,t,n):return all(dot(cross(sub(b,a),sub(p,a)),n)>=0 for a,b in edges(t))
def point_segment(p,a,b):
    e=sub(b,a);u=max(Q(0),min(Q(1),dot(sub(p,a),e)/dot(e,e)))
    return add(a,mul(e,u))
def separation(a,b,na,nb):
    ea=[sub(y,x) for x,y in edges(a)];eb=[sub(y,x) for x,y in edges(b)]
    axes=[na,nb]+[cross(x,y) for x in ea for y in eb]+[cross(n,e) for n in (na,nb) for e in ea+eb]
    for axis in axes:
        if not any(axis):continue
        pa=[dot(axis,p) for p in a];pb=[dot(axis,p) for p in b]
        gap=max(min(pb)-max(pa),min(pa)-max(pb))
        if gap>0:return dict(axis=axis,intervalA=(min(pa),max(pa)),intervalB=(min(pb),max(pb)),gap=gap,lowerDistanceSquared=gap*gap/dot(axis,axis))
    return None

def analyze(triangle_a,triangle_b):
    a=tuple(vec(p) for p in triangle_a);b=tuple(vec(p) for p in triangle_b)
    if len(a)!=3 or len(b)!=3:raise ValueError('expected two triangles')
    na=normal(a);nb=normal(b)
    if not any(na) or not any(nb):raise ValueError('degenerate source triangle')
    certificate=separation(a,b,na,nb)
    candidates=[]
    def offer(p,q):candidates.append((dot(sub(p,q),sub(p,q)),p,q))
    # Vertex/face and vertex/edge closest features.
    for left,right,n,swap in ((a,b,nb,False),(b,a,na,True)):
        for p in left:
            q=sub(p,mul(n,dot(sub(p,right[0]),n)/dot(n,n)))
            if inside(q,right,n):offer(q,p) if swap else offer(p,q)
            for x,y in edges(right):
                q=point_segment(p,x,y);offer(q,p) if swap else offer(p,q)
        # Explicit exact segment-plane intersection with finite triangle support.
        for p,q in edges(left):
            dp=dot(sub(p,right[0]),n);dq=dot(sub(q,right[0]),n)
            if dp==dq:continue
            u=dp/(dp-dq)
            if 0<=u<=1:
                point=add(p,mul(sub(q,p),u))
                if inside(point,right,n):offer(point,point)
    # Interior/interior closest segment features; boundaries covered above.
    for p,p1 in edges(a):
        u=sub(p1,p)
        for q,q1 in edges(b):
            v=sub(q1,q);w=sub(p,q);aa=dot(u,u);bb=dot(u,v);cc=dot(v,v);dd=dot(u,w);ee=dot(v,w);den=aa*cc-bb*bb
            if den:
                s=(bb*ee-cc*dd)/den;t=(aa*ee-bb*dd)/den
                if 0<=s<=1 and 0<=t<=1:offer(add(p,mul(u,s)),add(q,mul(v,t)))
    d,p,q=min(candidates,key=lambda x:x[0]);hits=sorted(set(x[1] for x in candidates if x[0]==0))
    coplanar=not any(cross(na,nb)) and dot(sub(b[0],a[0]),na)==0
    if certificate is not None:
        if d<=0:raise AssertionError('separation/contact contradiction')
        return dict(status='separated',distanceSquared=d,closestPoints=(p,q),certificate=certificate,witnesses=[],coplanar=coplanar)
    if hits:return dict(status='contact',distanceSquared=Q(0),closestPoints=(p,q),certificate=None,witnesses=hits,coplanar=coplanar)
    # SAT nonseparation alone is not promoted to a contact claim.
    return dict(status='ambiguous',distanceSquared=d,closestPoints=(p,q),certificate=None,witnesses=[],coplanar=coplanar)

def json_exact(value):
    if isinstance(value,Q):return dict(numerator=str(value.numerator),denominator=str(value.denominator))
    raise TypeError(type(value).__name__)


def lerp(a,b,t):return tuple(x+t*(y-x) for x,y in zip(a,b))

def exact_zero_area(points):
    tri=tuple(map(vec,points));n=normal(tri);pairs=[(dot(sub(tri[j],tri[i]),sub(tri[j],tri[i])),i,j) for i in range(3) for j in range(i+1,3)];length,i,j=max(pairs)
    return dict(zero_area=not any(n),cross_product=n,squared_double_area=dot(n,n),dimension=0 if length==0 else (1 if not any(n) else 2),extent_endpoints=[tri[i],tri[j]],squared_extent_length=length)

def in_triangle(point,tri):
    n=normal(tri)
    return any(n) and dot(n,sub(point,tri[0]))==0 and all(dot(cross(sub(b,a),sub(point,a)),n)>=0 for a,b in zip(tri,tri[1:]+tri[:1]))

def lower_dimensional_contact(points,triangle):
    cert=exact_zero_area(points)
    if not cert['zero_area']:raise ValueError('Positive-area source cannot be quarantined')
    tri=list(map(vec,triangle));n=normal(tri)
    if not any(n):raise ValueError('Target must have exact positive area')
    a,b=cert['extent_endpoints'];d0=dot(n,sub(a,tri[0]));d1=dot(n,sub(b,tri[0]));low,high=Q(0),Q(1)
    if d0 or d1:
        if d0==d1:return dict(kind='separated',witnesses=[])
        t=d0/(d0-d1);p=lerp(a,b,t)
        return dict(kind='point',witnesses=[p],parameter=t) if 0<=t<=1 and in_triangle(p,tri) else dict(kind='separated',witnesses=[])
    for x,y in zip(tri,tri[1:]+tri[:1]):
        base=dot(cross(sub(y,x),sub(a,x)),n);slope=dot(cross(sub(y,x),sub(b,a)),n)
        if slope==0:
            if base<0:return dict(kind='separated',witnesses=[])
        elif slope>0:low=max(low,-base/slope)
        else:high=min(high,-base/slope)
    if low>high:return dict(kind='separated',witnesses=[])
    p,q=lerp(a,b,low),lerp(a,b,high)
    return dict(kind='point' if p==q else 'segment',witnesses=[p] if p==q else [p,q],parameter_interval=[low,high],covers_whole_extent=low==0 and high==1)


def decode_exact(value):
    if isinstance(value,dict)and set(value)=={'numerator','denominator'}:return Q(int(value['numerator']),int(value['denominator']))
    if isinstance(value,dict):return {k:decode_exact(v)for k,v in value.items()}
    if isinstance(value,list):return [decode_exact(v)for v in value]
    return value
