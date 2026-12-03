using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using E=SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R=SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
namespace SashaRX.UnityMeshLab
{
    // Detached inclusion evidence only. Projected receiver non-overlap is verified here.
    // The consuming pipeline must bind the finite receiver, donor IDs and depth evidence.
    internal static class ReceiverProjectedCoverage
    {
        readonly struct P{internal readonly R X,Y;internal P(R x,R y){X=x;Y=y;}public static P operator +(P a,P b)=>new P(a.X+b.X,a.Y+b.Y);public static P operator -(P a,P b)=>new P(a.X-b.X,a.Y-b.Y);public static P operator *(P a,R b)=>new P(a.X*b,a.Y*b);}
        static R Orient(P a,P b,P c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static R Area(List<P> p){R area=0;for(int i=0;i<p.Count;++i){var a=p[i];var b=p[(i+1)%p.Count];area+=a.X*b.Y-a.Y*b.X;}return area.Sign<0?-area:area;}
        static P Project(Vector3 p,int drop)=>drop==0?new P(R.FromFloat(p.y),R.FromFloat(p.z)):drop==1?new P(R.FromFloat(p.x),R.FromFloat(p.z)):new P(R.FromFloat(p.x),R.FromFloat(p.y));
        static List<P> Triangle(Vector3[] p,int[] ix,int at,int drop){var t=new List<P>{Project(p[ix[at]],drop),Project(p[ix[at+1]],drop),Project(p[ix[at+2]],drop)};if(Orient(t[0],t[1],t[2]).Sign<0)t.Reverse();return t;}
        static List<P> Clip(List<P> from,List<P> to,E.WorkBudget work)
        {
            var poly=new List<P>(from);
            for(int edge=0;edge<3&&poly.Count>0;++edge){var a=to[edge];var b=to[(edge+1)%3];var next=new List<P>();var x=poly[poly.Count-1];R dx=Orient(a,b,x);
                foreach(var y in poly){work.Step();R dy=Orient(a,b,y);if((dx.Sign<0)!=(dy.Sign<0))next.Add(x+(y-x)*(dx/(dx-dy)));if(dy.Sign>=0)next.Add(y);x=y;dx=dy;}poly=next;
            }return poly;
        }
        static bool Segment(P a,P b,List<List<P>> receiver,E.WorkBudget work)
        {
            var ranges=new List<(R,R)>();foreach(var t in receiver){R lo=0,hi=1;bool valid=true;for(int edge=0;edge<3;++edge){work.Step();R x=Orient(t[edge],t[(edge+1)%3],a),delta=Orient(t[edge],t[(edge+1)%3],b)-x;
                if(delta.IsZero){if(x.Sign<0){valid=false;break;}}
                else {R bound=-x/delta;if(delta.Sign>0){if(bound>lo)lo=bound;}else if(bound<hi)hi=bound;}
                if(lo>hi){valid=false;break;}}
                if(valid&&lo<=1&&hi>=0)ranges.Add((lo<0?0:lo,hi>1?1:hi));}
            ranges.Sort((x,y)=>x.Item1.CompareTo(y.Item1));R covered=0;foreach(var range in ranges){work.Step();if(range.Item1>covered)return false;if(range.Item2>covered)covered=range.Item2;if(covered>=1)return true;}return false;
        }
        internal static bool Prove(Vector3[] positions,int[] donor,int[] receiver,int drop,int maximumWork,out string reason,out int used,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();var work=new E.WorkBudget(maximumWork,token);
            try{
                if(positions==null||donor==null||receiver==null||donor.Length==0||donor.Length%3!=0||receiver.Length==0||receiver.Length%3!=0||donor.Length>8192*3||receiver.Length>512*3||drop<0||drop>2)throw new E.ProofRejectedException("Invalid bounded inclusion capture.");
                var target=new List<List<P>>();for(int i=0;i<receiver.Length;i+=3){work.Step();var t=Triangle(positions,receiver,i,drop);if(Area(t).IsZero)throw new E.ProofRejectedException("Degenerate receiver projection.");target.Add(t);}
                // Authenticate the no-overlap premise locally rather than trusting caller metadata.
                for(int i=0;i<target.Count;++i)for(int j=i+1;j<target.Count;++j){work.Step();if(!Area(Clip(target[i],target[j],work)).IsZero)throw new E.ProofRejectedException("Receiver projection overlaps.");}
                for(int i=0;i<donor.Length;i+=3){work.Step();var source=Triangle(positions,donor,i,drop);R area=Area(source);
                    if(area.IsZero){for(int k=0;k<3;++k)if(!Segment(source[k],source[(k+1)%3],target,work))throw new E.ProofRejectedException("Degenerate donor projection extends outside receiver.");continue;}
                    R covered=0;foreach(var t in target){work.Step();covered+=Area(Clip(source,t,work));}if(covered!=area)throw new E.ProofRejectedException("Complete donor projection is not covered by receiver.");
                }
                token.ThrowIfCancellationRequested();reason="Exact float32 projected inclusion for every complete donor triangle and degenerate segment; receiver projection is nonoverlapping. No 3D support, material or bake equivalence claimed.";used=work.Used;return true;
            }catch(E.ProofRejectedException error){token.ThrowIfCancellationRequested();reason=error.Message;used=work.Used;return false;}
            catch(IndexOutOfRangeException){reason="Index outside inclusion capture.";used=work.Used;return false;}
        }
    }
}
