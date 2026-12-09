"""Bench results side by side: a row per model, a column per method.

    python3 render.py <out dir> <model,model> <method,method> <picture.png>

Needs numpy and matplotlib.
"""
import sys,os,numpy as np
import matplotlib; matplotlib.use('Agg')
import matplotlib.pyplot as plt
from mpl_toolkits.mplot3d.art3d import Poly3DCollection
def load(path):
    V=[];G=[];cur=None
    for l in open(path):
        if l.startswith('v '): V.append([float(x) for x in l.split()[1:4]])
        elif l.startswith('g '): cur=[];G.append(cur)
        elif l.startswith('f '): cur.append([int(t.split('/')[0])-1 for t in l.split()[1:4]])
    return np.array(V),G
def draw(ax,path,title,elev,azim,color_groups):
    if not os.path.exists(path): ax.set_title(title+' (none)');ax.axis('off');return
    V,G=load(path)
    V=V[:,[0,2,1]]  # y up -> z up
    cm=plt.get_cmap('tab20')
    n=0
    for gi,F in enumerate(G):
        if not F: continue
        F=np.array(F);tri=V[F]
        nrm=np.cross(tri[:,1]-tri[:,0],tri[:,2]-tri[:,0]);ln=np.linalg.norm(nrm,axis=1);ln[ln==0]=1;nrm/=ln[:,None]
        light=np.array([.4,-.6,.7]);sh=.45+.55*np.abs(nrm@light)
        base=np.array(cm(gi%20)[:3]) if color_groups else np.array([.7,.7,.72])
        col=np.clip(sh[:,None]*base[None,:],0,1)
        pc=Poly3DCollection(tri,facecolors=col,edgecolors=(0,0,0,.35),linewidths=.25)
        ax.add_collection3d(pc);n+=len(F)
    mn=V.min(0);mx=V.max(0);c=(mn+mx)/2;r=(mx-mn).max()/2
    ax.set_xlim(c[0]-r,c[0]+r);ax.set_ylim(c[1]-r,c[1]+r);ax.set_zlim(c[2]-r,c[2]+r)
    ax.set_box_aspect((1,1,1));ax.view_init(elev=elev,azim=azim);ax.axis('off');ax.set_title(f'{title}  {n} tris',fontsize=9)
out=sys.argv[1];models=sys.argv[2].split(',');methods=sys.argv[3].split(',');dst=sys.argv[4]
fig=plt.figure(figsize=(4*len(methods),4*len(models)))
for r,m in enumerate(models):
    for c,me in enumerate(methods):
        ax=fig.add_subplot(len(models),len(methods),r*len(methods)+c+1,projection='3d')
        draw(ax,f'{out}/{m}.{me}.obj',f'{m} / {me}',22,-55,me!='source')
plt.tight_layout();plt.savefig(dst,dpi=70);print(dst)
