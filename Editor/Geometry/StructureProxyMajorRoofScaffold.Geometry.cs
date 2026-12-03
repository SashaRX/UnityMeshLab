using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyMajorRoofScaffold
    {
        readonly struct P2
        {
            internal readonly double X,Y;
            internal P2(double x,double y){X=x;Y=y;}
            public static P2 operator +(P2 a,P2 b)=>new P2(a.X+b.X,a.Y+b.Y);
            public static P2 operator -(P2 a,P2 b)=>new P2(a.X-b.X,a.Y-b.Y);
            public static P2 operator *(P2 a,double b)=>new P2(a.X*b,a.Y*b);
            internal double Length=>Math.Sqrt(X*X+Y*Y);
        }
        sealed class MeshBuilder
        {
            internal readonly List<Vector3> Points=new List<Vector3>();
            internal readonly List<int> Indices=new List<int>();
            readonly double epsilonSquared;
            internal MeshBuilder(double epsilon){epsilonSquared=epsilon*epsilon;}
            internal int Vertex(Vector3 p)
            {
                for(int i=0;i<Points.Count;i++)if((Points[i]-p).sqrMagnitude<=epsilonSquared)return i;
                int next=Points.Count;Points.Add(p);return next;
            }
            internal void Triangle(Vector3 a,Vector3 b,Vector3 c)
            {
                if(Vector3.Cross(b-a,c-a).sqrMagnitude<=1e-16)return;
                int x=Vertex(a),y=Vertex(b),z=Vertex(c);if(x==y||y==z||z==x)return;
                Indices.Add(x);Indices.Add(y);Indices.Add(z);
            }
            internal void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d){Triangle(a,b,c);Triangle(a,c,d);}
            internal void Polygon(IReadOnlyList<Vector3> p,Vector3 outward)
            {
                for(int i=1;i+1<p.Count;i++)if(Vector3.Dot(Vector3.Cross(p[i]-p[0],p[i+1]-p[0]),outward)>=0)Triangle(p[0],p[i],p[i+1]);else Triangle(p[0],p[i+1],p[i]);
            }
        }
        static double Cross(P2 a,P2 b)=>a.X*b.Y-a.Y*b.X;
        static double Dot(P2 a,P2 b)=>a.X*b.X+a.Y*b.Y;
        static double SignedArea(IReadOnlyList<P2> p){double area=0;for(int i=0;i<p.Count;i++)area+=Cross(p[i],p[(i+1)%p.Count]);return area*.5;}
        static bool Convex(IReadOnlyList<P2> p)
        {
            double sign=Math.Sign(SignedArea(p));for(int i=0;i<p.Count;i++)if(Cross(p[(i+1)%p.Count]-p[i],p[(i+2)%p.Count]-p[(i+1)%p.Count])*sign<-1e-8)return false;return true;
        }
        static bool Simple(IReadOnlyList<P2> p)
        {
            for(int a=0;a<p.Count;a++)for(int b=a+1;b<p.Count;b++) {
                int an=(a+1)%p.Count,bn=(b+1)%p.Count;if(a==b||a==bn||an==b)continue;
                var da=p[an]-p[a];var db=p[bn]-p[b];double denominator=Cross(da,db);if(Math.Abs(denominator)<1e-12)continue;
                double t=Cross(p[b]-p[a],db)/denominator,u=Cross(p[b]-p[a],da)/denominator;if(t>1e-9&&t<1-1e-9&&u>1e-9&&u<1-1e-9)return false;
            }return true;
        }
        static List<P2> Hull(IEnumerable<P2> source,double tolerance)
        {
            var sorted=source.OrderBy(p=>p.X).ThenBy(p=>p.Y).ToArray();var unique=new List<P2>();foreach(var p in sorted)if(unique.Count==0||(p-unique[unique.Count-1]).Length>tolerance)unique.Add(p);
            if(unique.Count<3)return unique;var lower=new List<P2>();var upper=new List<P2>();
            foreach(var p in unique){while(lower.Count>=2&&Cross(lower[lower.Count-1]-lower[lower.Count-2],p-lower[lower.Count-1])<=tolerance)lower.RemoveAt(lower.Count-1);lower.Add(p);}
            for(int i=unique.Count-1;i>=0;i--){var p=unique[i];while(upper.Count>=2&&Cross(upper[upper.Count-1]-upper[upper.Count-2],p-upper[upper.Count-1])<=tolerance)upper.RemoveAt(upper.Count-1);upper.Add(p);}
            lower.RemoveAt(lower.Count-1);upper.RemoveAt(upper.Count-1);lower.AddRange(upper);return lower;
        }
        static List<P2> Clip(IReadOnlyList<P2> polygon,double a,double b,double c,double tolerance=1e-10)
        {
            var result=new List<P2>();if(polygon.Count==0)return result;
            for(int i=0;i<polygon.Count;i++) {
                var p=polygon[i];var q=polygon[(i+1)%polygon.Count];double dp=a*p.X+b*p.Y+c,dq=a*q.X+b*q.Y+c;
                bool insideP=dp<=tolerance,insideQ=dq<=tolerance;
                if(insideP)result.Add(p);if(insideP!=insideQ){double t=dp/(dp-dq);result.Add(p+(q-p)*t);}
            }
            for(int i=result.Count-1;i>=0&&result.Count>1;i--)if((result[i]-result[(i+1)%result.Count]).Length<1e-8)result.RemoveAt(i);return result;
        }
        static double DistanceToRing(P2 p,IReadOnlyList<P2> ring)
        {
            double best=double.PositiveInfinity;for(int i=0;i<ring.Count;i++){var a=ring[i];var d=ring[(i+1)%ring.Count]-a;double t=Math.Max(0,Math.Min(1,Dot(p-a,d)/Dot(d,d)));best=Math.Min(best,(p-a-d*t).Length);}return best;
        }
        static bool Inside(P2 p,IReadOnlyList<P2> ring)
        {
            bool inside=false;for(int i=0,j=ring.Count-1;i<ring.Count;j=i++)if((ring[i].Y>p.Y)!=(ring[j].Y>p.Y)&&p.X<(ring[j].X-ring[i].X)*(p.Y-ring[i].Y)/(ring[j].Y-ring[i].Y)+ring[i].X)inside=!inside;return inside;
        }
        static P2[] Offset(IReadOnlyList<P2> ring,double[] offsets)
        {
            var result=new P2[ring.Count];double sign=Math.Sign(SignedArea(ring));
            for(int i=0;i<ring.Count;i++){
                int previous=(i+ring.Count-1)%ring.Count;var a=ring[i]-ring[previous];var b=ring[(i+1)%ring.Count]-ring[i];
                Require(a.Length>1e-9&&b.Length>1e-9,"Coincident cornice corners.");a=a*(1/a.Length);b=b*(1/b.Length);
                var p=ring[i]+new P2(a.Y,-a.X)*(sign*offsets[previous]);var q=ring[i]+new P2(b.Y,-b.X)*(sign*offsets[i]);
                double den=Cross(a,b);result[i]=Math.Abs(den)<1e-8?(p+q)*.5:p+a*(Cross(q-p,b)/den);
                Require((result[i]-ring[i]).Length<=Math.Max(offsets[previous],offsets[i])*6+1e-5,"Unbounded cornice miter.");
            }
            Require(Simple(result),"Offset cornice intersects itself.");return result;
        }
        static void CountEdges(int[] indices,out int boundary,out int nonManifold)
        {
            var counts=new Dictionary<long,int>();for(int i=0;i<indices.Length;i+=3)for(int e=0;e<3;e++){
                int a=indices[i+e],b=indices[i+(e+1)%3];long key=((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);counts.TryGetValue(key,out int count);counts[key]=count+1;}
            boundary=counts.Count(p=>p.Value==1);nonManifold=counts.Count(p=>p.Value>2);
        }
        static void Measure(List<Part> parts,SourceFace[] faces,Work work,Report report)
        {
            foreach(var part in parts) {
                var selected=new HashSet<int>(part.SourceTriangleIds);var source=faces.Where(f=>selected.Contains(f.StableId)).ToArray();if(source.Length==0)continue;
                foreach(var f in source)foreach(var p in new[]{f.A,f.B,f.C,(f.A+f.B+f.C)/3}) {
                    double best=double.PositiveInfinity;
                    for(int i=0;i<part.Indices.Length;i+=3){work.Take();best=Math.Min(best,PointTriangleSquared(p,part.Positions[part.Indices[i]],part.Positions[part.Indices[i+1]],part.Positions[part.Indices[i+2]]));}
                    report.SampledSourceToCandidateMaximum=Math.Max(report.SampledSourceToCandidateMaximum,Math.Sqrt(best));report.SourceSamples++;
                }
                for(int i=0;i<part.Indices.Length;i+=3) {
                    var a=part.Positions[part.Indices[i]];var b=part.Positions[part.Indices[i+1]];var c=part.Positions[part.Indices[i+2]];
                    foreach(var p in new[]{a,b,c,(a+b+c)/3}){double best=double.PositiveInfinity;foreach(var f in source){work.Take();best=Math.Min(best,PointTriangleSquared(p,f.A,f.B,f.C));}
                        report.SampledCandidateToSourceMaximum=Math.Max(report.SampledCandidateToSourceMaximum,Math.Sqrt(best));report.CandidateSamples++;}
                }
            }
        }
        static void MeasureCorniceOutline(P2[] outer,SourceFace[] source,Frame frame,Work work,Report report)
        {
            Vector3 Flat(Vector3 p){var q=frame.Project(p);return new Vector3((float)q.X,(float)q.Y,0);}
            var triangles=source.Select(f=>new[]{Flat(f.A),Flat(f.B),Flat(f.C)}).ToArray();
            for(int edge=0;edge<outer.Length;edge++)foreach(var point in new[]{outer[edge],(outer[edge]+outer[(edge+1)%outer.Length])*.5}){
                var p=new Vector3((float)point.X,(float)point.Y,0);double best=double.PositiveInfinity;
                foreach(var tri in triangles){work.Take();double distance;
                    if(Vector3.Cross(tri[1]-tri[0],tri[2]-tri[0]).sqrMagnitude<=1e-16)distance=Math.Min(SegmentSquared(p,tri[0],tri[1]),Math.Min(SegmentSquared(p,tri[1],tri[2]),SegmentSquared(p,tri[2],tri[0])));
                    else distance=PointTriangleSquared(p,tri[0],tri[1],tri[2]);best=Math.Min(best,distance);
                }
                report.CorniceOutlineSamples++;report.SampledCorniceOutlineToSourceMaximum=Math.Max(report.SampledCorniceOutlineToSourceMaximum,Math.Sqrt(best));
            }
        }
        static double SegmentSquared(Vector3 p,Vector3 a,Vector3 b)
        {
            var d=b-a;double length=d.sqrMagnitude;if(length<1e-20)return(p-a).sqrMagnitude;
            double t=Math.Max(0,Math.Min(1,Vector3.Dot(p-a,d)/length));return(p-a-d*(float)t).sqrMagnitude;
        }
        static double PointTriangleSquared(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
        {
            var ab=b-a;var ac=c-a;var ap=p-a;double d1=Vector3.Dot(ab,ap),d2=Vector3.Dot(ac,ap);if(d1<=0&&d2<=0)return ap.sqrMagnitude;
            var bp=p-b;double d3=Vector3.Dot(ab,bp),d4=Vector3.Dot(ac,bp);if(d3>=0&&d4<=d3)return bp.sqrMagnitude;
            double vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0)return (p-(a+ab*(float)(d1/(d1-d3)))).sqrMagnitude;
            var cp=p-c;double d5=Vector3.Dot(ab,cp),d6=Vector3.Dot(ac,cp);if(d6>=0&&d5<=d6)return cp.sqrMagnitude;
            double vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0)return (p-(a+ac*(float)(d2/(d2-d6)))).sqrMagnitude;
            double va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0)return (p-(b+(c-b)*(float)((d4-d3)/(d4-d3+d5-d6)))).sqrMagnitude;
            double inverse=1/(va+vb+vc);return (p-(a+ab*(float)(vb*inverse)+ac*(float)(vc*inverse))).sqrMagnitude;
        }
    }
}

