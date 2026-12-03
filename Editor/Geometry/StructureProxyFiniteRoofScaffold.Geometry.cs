using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyFiniteRoofScaffold
    {
        readonly struct P {internal readonly double X,Y;internal P(double x,double y){X=x;Y=y;}public static P operator +(P a,P b)=>new P(a.X+b.X,a.Y+b.Y);public static P operator -(P a,P b)=>new P(a.X-b.X,a.Y-b.Y);public static P operator *(P a,double t)=>new P(a.X*t,a.Y*t);internal double Length=>Math.Sqrt(X*X+Y*Y);}
        sealed class Segment {internal P A,B;internal Vector3 SourceA,SourceB;internal readonly List<double> Cuts=new List<double>{0,1};}
        static double Cross(P a,P b)=>a.X*b.Y-a.Y*b.X;
        static double Dot(P a,P b)=>a.X*b.X+a.Y*b.Y;
        static void BuildBoundary(Domain domain,Pool pool,Work work)
        {
            var frame=pool.Frame;var triangles=new List<P[]>();var segments=new List<Segment>();
            foreach(var face in domain.Faces){var points=new[]{face.A,face.B,face.C};var p=points.Select(frame.Project).ToArray();Need(Cross(p[1]-p[0],p[2]-p[0])>frame.Epsilon*frame.Epsilon,"Degenerate or non-upward projected source triangle.");triangles.Add(p);for(int i=0;i<3;i++)segments.Add(new Segment{A=p[i],B=p[(i+1)%3],SourceA=points[i],SourceB=points[(i+1)%3]});}
            for(int i=0;i<segments.Count;i++)for(int j=i+1;j<segments.Count;j++){work.Take();Split(segments[i],segments[j],frame.Epsilon);}
            var edges=new HashSet<(int,int)>();
            foreach(var segment in segments){var d=segment.B-segment.A;double length=d.Length;if(length<frame.Epsilon)continue;var sorted=segment.Cuts.OrderBy(t=>t).ToArray();var cuts=new List<double>();foreach(double t in sorted)if(cuts.Count==0||t-cuts[cuts.Count-1]>1e-9)cuts.Add(t);
                for(int i=0;i+1<cuts.Count;i++){
                    work.Take();double a=cuts[i],b=cuts[i+1];if((b-a)*length<frame.Epsilon*.1)continue;var midpoint=segment.A+d*((a+b)*.5);var normal=new P(-d.Y,d.X)*(1/length);double offset=Math.Min((b-a)*length*.001,frame.Epsilon*.1);
                    bool left=Covered(midpoint+normal*offset,triangles),right=Covered(midpoint-normal*offset,triangles);if(left==right)continue;
                    var pa=segment.SourceA+(segment.SourceB-segment.SourceA)*(float)a;var pb=segment.SourceA+(segment.SourceB-segment.SourceA)*(float)b;var qa=frame.Project(pa);var qb=frame.Project(pb);
                    int na=pool.Get(pa,domain.A*qa.X+domain.B*qa.Y+domain.C,domain.Area),nb=pool.Get(pb,domain.A*qb.X+domain.B*qb.Y+domain.C,domain.Area);if(na==nb)continue;
                    edges.Add(left?(na,nb):(nb,na));
                }
            }
            var outgoing=new Dictionary<int,List<int>>();var incoming=new Dictionary<int,int>();
            foreach(var e in edges){if(!outgoing.TryGetValue(e.Item1,out var list)){list=new List<int>();outgoing.Add(e.Item1,list);}list.Add(e.Item2);incoming.TryGetValue(e.Item2,out int n);incoming[e.Item2]=n+1;}
            Need(edges.Count>=3&&outgoing.All(p=>incoming.TryGetValue(p.Key,out int n)&&n==p.Value.Count),"Arranged domain has an open boundary.");
            var remaining=new HashSet<(int,int)>(edges);
            while(remaining.Count>0){var seed=remaining.OrderBy(e=>e.Item1).ThenBy(e=>e.Item2).First();var edge=seed;var loop=new List<int>();
                while(true){work.Take();Need(remaining.Remove(edge),"Boundary revisits an edge.");loop.Add(edge.Item1);if(edge.Item2==seed.Item1)break;
                    var direction=pool.Nodes[edge.Item2].P-pool.Nodes[edge.Item1].P;int next=-1;double best=double.NegativeInfinity;
                    foreach(int target in outgoing[edge.Item2]){if(!remaining.Contains((edge.Item2,target)))continue;var turn=pool.Nodes[target].P-pool.Nodes[edge.Item2].P;double angle=Math.Atan2(Cross(direction,turn),Dot(direction,turn));if(angle>best){best=angle;next=target;}}
                    Need(next>=0,"Boundary ends before closing.");edge=(edge.Item2,next);
                }
                Need(loop.Distinct().Count()==loop.Count,"Boundary self-touch cannot be triangulated as a simple domain.");
                double area=0;for(int i=0;i<loop.Count;i++)area+=Cross(pool.Nodes[loop[i]].P,pool.Nodes[loop[(i+1)%loop.Count]].P);
                Need(area>frame.Epsilon*frame.Epsilon,"Hole or reversed roof boundary is unsupported; retain source rather than cap.");domain.Loops.Add(loop);
            }
        }        static bool Covered(P p,List<P[]> triangles)
        {
            foreach(var tri in triangles)if(Cross(tri[1]-tri[0],p-tri[0])>=0&&Cross(tri[2]-tri[1],p-tri[1])>=0&&Cross(tri[0]-tri[2],p-tri[2])>=0)return true;return false;
        }
        static void Split(Segment a,Segment b,double epsilon)
        {
            var da=a.B-a.A;var db=b.B-b.A;double den=Cross(da,db);
            if(Math.Abs(den)>epsilon*1e-3*Math.Max(da.Length,db.Length)){
                double ta=Cross(b.A-a.A,db)/den,tb=Cross(b.A-a.A,da)/den;if(ta>=-1e-9&&ta<=1+1e-9&&tb>=-1e-9&&tb<=1+1e-9){a.Cuts.Add(Math.Max(0,Math.Min(1,ta)));b.Cuts.Add(Math.Max(0,Math.Min(1,tb)));}return;
            }
            void Endpoint(P p,Segment s){var d=s.B-s.A;double dd=Dot(d,d);if(dd<=1e-20)return;double t=Dot(p-s.A,d)/dd;if(t>=-1e-9&&t<=1+1e-9&&(p-s.A-d*t).Length<=epsilon)s.Cuts.Add(Math.Max(0,Math.Min(1,t)));}
            Endpoint(a.A,b);Endpoint(a.B,b);Endpoint(b.A,a);Endpoint(b.B,a);
        }
        static int ConformSharedBoundaries(List<Domain> domains,Pool pool,Work work)
        {
            var all=domains.Where(d=>d.Rebuilt).SelectMany(d=>d.Loops).SelectMany(l=>l).Distinct().ToArray();int inserted=0;
            foreach(var domain in domains.Where(d=>d.Rebuilt))foreach(var loop in domain.Loops){var original=loop.ToArray();loop.Clear();for(int i=0;i<original.Length;i++){
                int a=original[i],b=original[(i+1)%original.Length];loop.Add(a);var start=pool.Nodes[a].P;var delta=pool.Nodes[b].P-start;double length=Dot(delta,delta);if(length<1e-20)continue;
                var cuts=new List<(double,int)>();foreach(int id in all){work.Take();if(id==a||id==b||original.Contains(id))continue;var p=pool.Nodes[id];double t=Dot(p.P-start,delta)/length;if(t<=1e-8||t>=1-1e-8||(p.P-start-delta*t).Length>pool.Frame.Epsilon)continue;
                    double height=pool.Nodes[a].H+(pool.Nodes[b].H-pool.Nodes[a].H)*t;if(Math.Abs(p.H-height)>pool.Options.MaximumJointHeightDifference)continue;cuts.Add((t,id));}
                foreach(var cut in cuts.OrderBy(p=>p.Item1)){loop.Add(cut.Item2);inserted++;}
            }}return inserted;
        }
        static void RemoveStraight(List<int> loop,Pool pool,Dictionary<int,int> usage)
        {
            bool changed=true;while(changed&&loop.Count>3){changed=false;for(int i=0;i<loop.Count;i++){
                int id=loop[i];if(pool.Nodes[id].Anchor.HasValue||usage[id]>1)continue;var a=pool.Nodes[loop[(i+loop.Count-1)%loop.Count]].P;var b=pool.Nodes[loop[(i+1)%loop.Count]].P;var p=pool.Nodes[id].P;var d=b-a;double t=Dot(p-a,d)/Dot(d,d);
                if(t>0&&t<1&&(p-a-d*t).Length<=pool.Frame.Epsilon){loop.RemoveAt(i);changed=true;break;}
            }}
        }
        static void Edges(int[] ix,out int boundary,out int nonManifold){var counts=new Dictionary<(int,int),int>();for(int i=0;i<ix.Length;i+=3)for(int e=0;e<3;e++){int a=ix[i+e],b=ix[i+(e+1)%3];var key=(Math.Min(a,b),Math.Max(a,b));counts.TryGetValue(key,out int n);counts[key]=n+1;}boundary=counts.Count(p=>p.Value==1);nonManifold=counts.Count(p=>p.Value>2);}
        static double Sample(Vector3[] p,int[] ix,Vector3[] target,int[] targetIx,Work work)
        {
            double maximum=0;for(int i=0;i<ix.Length;i+=3){var a=p[ix[i]];var b=p[ix[i+1]];var c=p[ix[i+2]];foreach(var point in new[]{a,b,c,(a+b+c)/3}){double best=double.PositiveInfinity;for(int j=0;j<targetIx.Length;j+=3){work.Take();best=Math.Min(best,Distance(point,target[targetIx[j]],target[targetIx[j+1]],target[targetIx[j+2]]));}maximum=Math.Max(maximum,Math.Sqrt(best));}}return maximum;
        }
        static double Distance(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
        {
            var ab=b-a;var ac=c-a;var ap=p-a;double d1=Vector3.Dot(ab,ap),d2=Vector3.Dot(ac,ap);if(d1<=0&&d2<=0)return ap.sqrMagnitude;var bp=p-b;double d3=Vector3.Dot(ab,bp),d4=Vector3.Dot(ac,bp);if(d3>=0&&d4<=d3)return bp.sqrMagnitude;
            double vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0)return(p-(a+ab*(float)(d1/(d1-d3)))).sqrMagnitude;var cp=p-c;double d5=Vector3.Dot(ab,cp),d6=Vector3.Dot(ac,cp);if(d6>=0&&d5<=d6)return cp.sqrMagnitude;
            double vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0)return(p-(a+ac*(float)(d2/(d2-d6)))).sqrMagnitude;double va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0)return(p-(b+(c-b)*(float)((d4-d3)/(d4-d3+d5-d6)))).sqrMagnitude;
            double inverse=1/(va+vb+vc);return(p-(a+ab*(float)(vb*inverse)+ac*(float)(vc*inverse))).sqrMagnitude;
        }
    }
}


