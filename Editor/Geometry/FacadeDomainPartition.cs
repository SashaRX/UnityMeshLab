using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
namespace SashaRX.UnityMeshLab
{
    // Proposal partition only. Exact or bounded certificates independently decide every replacement.
    internal static class FacadeDomainPartition
    {
        sealed class Dsu{readonly int[] p;internal Dsu(int n){p=Enumerable.Range(0,n).ToArray();}internal int Find(int a){while(p[a]!=a){p[a]=p[p[a]];a=p[a];}return a;}internal void Join(int a,int b){a=Find(a);b=Find(b);if(a!=b)p[Math.Max(a,b)]=Math.Min(a,b);}}
        internal static int[][] Build(StructureProxySourceComponents.Inventory inventory,CancellationToken token=default)
        {
            var source=inventory.Source;int count=source.FaceCount;var normal=new (double x,double y,double z,double d)[count];var valid=new bool[count];var groups=new Dsu(count);
            var edges=new Dictionary<(int,int,int,int),List<int>>();
            for(int f=0;f<count;++f){if((f&1023)==0)token.ThrowIfCancellationRequested();var a=source.Position(source.Vertex(f*3));var b=source.Position(source.Vertex(f*3+1));var c=source.Position(source.Vertex(f*3+2));
                double bx=(double)b.x-a.x,by=(double)b.y-a.y,bz=(double)b.z-a.z,cx=(double)c.x-a.x,cy=(double)c.y-a.y,cz=(double)c.z-a.z;
                double nx=by*cz-bz*cy,ny=bz*cx-bx*cz,nz=bx*cy-by*cx,len=Math.Sqrt(nx*nx+ny*ny+nz*nz);valid[f]=len>0;if(valid[f]){nx/=len;ny/=len;nz/=len;normal[f]=(nx,ny,nz,nx*a.x+ny*a.y+nz*a.z);}
                for(int k=0;k<3;++k){int s=inventory.PositionSlots[source.Vertex(f*3+k)],t=inventory.PositionSlots[source.Vertex(f*3+(k+1)%3)];var key=(source.Owner(f),source.Material(f),Math.Min(s,t),Math.Max(s,t));if(!edges.TryGetValue(key,out var list))edges.Add(key,list=new List<int>());list.Add(f);}
            }
            foreach(var pair in edges.Values){token.ThrowIfCancellationRequested();if(pair.Count!=2)continue;int a=pair[0],b=pair[1];if(!valid[a]||!valid[b])continue;var x=normal[a];var y=normal[b];
                if(x.x*y.x+x.y*y.y+x.z*y.z<1-1e-7)continue;
                bool near=true;for(int k=0;k<3;++k){var p=source.Position(source.Vertex(b*3+k));if(Math.Abs(x.x*p.x+x.y*p.y+x.z*p.z-x.d)>.0002)near=false;}
                if(near)groups.Join(a,b);
            }
            var output=new Dictionary<int,List<int>>();for(int f=0;f<count;++f){if((f&1023)==0)token.ThrowIfCancellationRequested();int root=groups.Find(f);if(!output.TryGetValue(root,out var list))output.Add(root,list=new List<int>());list.Add(f);}
            return output.Values.OrderBy(x=>x[0]).Select(x=>x.ToArray()).ToArray();
        }
    }
}
