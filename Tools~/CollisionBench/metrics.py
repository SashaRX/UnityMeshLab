"""How far a collider is from its model, for every model of a bench run.

    python3 metrics.py <out dir> <methods, comma separated>

Reads <model>.source.obj and <model>.<method>.obj from the out dir, for the models the last
bench run took (models.txt; every source in the folder when the file is not there). For each pair:
miss = from points on the model to the collider (what the collider does not cover),
air  = from points on the collider to the model (where the collider stands in the air),
both as a percentage of the model's diagonal: mean, 95th percentile, maximum over 4000 points.
Needs numpy, trimesh, rtree and scipy.
"""
import sys,glob,os,json
import numpy as np,trimesh
def load(path):
    V=[];F=[]
    for l in open(path):
        if l.startswith('v '): V.append([float(x) for x in l.split()[1:4]])
        elif l.startswith('f '):
            F.append([int(t.split('/')[0])-1 for t in l.split()[1:4]])
    if not F: return None
    return trimesh.Trimesh(np.array(V),np.array(F),process=False)
def groups(path): return sum(1 for l in open(path) if l.startswith('g '))
def samples(m,n=4000):
    np.random.seed(1)
    p,_=trimesh.sample.sample_surface(m,n); return p
def dist(points,m):
    _,d,_=trimesh.proximity.closest_point(m,points); return d
def row(src,col):
    diag=np.linalg.norm(src.extents)
    a=dist(samples(src),col)/diag*100   # model -> collider: what the collider misses
    b=dist(samples(col),src)/diag*100   # collider -> model: where the collider stands in air
    return dict(tris=len(col.faces),miss_mean=a.mean(),miss_p95=np.percentile(a,95),miss_max=a.max(),air_mean=b.mean(),air_p95=np.percentile(b,95),air_max=b.max())
out=sys.argv[1]; methods=sys.argv[2].split(',')
res={}
listed=os.path.join(out,'models.txt')
if os.path.exists(listed): sources=[f'{out}/{name}.source.obj' for name in open(listed).read().split('\n') if name]
else: sources=sorted(glob.glob(out+'/*.source.obj'))
for sp in sources:
    model=os.path.basename(sp)[:-11]; src=load(sp) if os.path.exists(sp) else None
    if src is None: continue
    for m in methods:
        p=f'{out}/{model}.{m}.obj'
        if not os.path.exists(p): res[(model,m)]=None; continue
        col=load(p)
        if col is None: res[(model,m)]=None; continue
        r=row(src,col); r['pieces']=groups(p); res[(model,m)]=r
print(f'{"model":28s} {"method":15s} {"tris":>5s} {"pcs":>4s} | miss mean/p95/max % | air mean/p95/max %')
for (model,m),r in res.items():
    if r is None: print(f'{model:28s} {m:15s}  -- none --'); continue
    print(f'{model:28s} {m:15s} {r["tris"]:5d} {r["pieces"]:4d} | {r["miss_mean"]:5.2f} {r["miss_p95"]:5.2f} {r["miss_max"]:5.2f} | {r["air_mean"]:5.2f} {r["air_p95"]:5.2f} {r["air_max"]:5.2f}')
print()
for m in methods:
    rs=[r for (mo,mm),r in res.items() if mm==m and r]
    if rs: print(f'{m:15s} n={len(rs):2d} tris={np.mean([r["tris"] for r in rs]):7.0f} miss_p95={np.mean([r["miss_p95"] for r in rs]):5.2f} miss_max={np.mean([r["miss_max"] for r in rs]):5.2f} air_p95={np.mean([r["air_p95"] for r in rs]):5.2f} air_max={np.mean([r["air_max"] for r in rs]):5.2f}')
json.dump({f'{k[0]}|{k[1]}':v for k,v in res.items()},open(out+'/metrics.json','w'))
