using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Read-only whole-polygon proof against an actual finite coplanar triangle union.
    /// Subtracts triangles, preserving holes and disconnected components. No inferred hull is used
    /// unless hull-minus-union is separately certified, including any numerical residual distance.</summary>
    internal static class StructureProxyFiniteSurfaceUnion
    {
        [Serializable] internal sealed class Options { public double NumericalReserve=1e-5; public int MaximumWork=2000000; }
        [Serializable] internal sealed class PreparationReport
        {
            public bool Prepared,ConvexUnionCertified; public string Reason;
            public int TargetTriangles,DegenerateTargetTriangles;public long Work;
            public double MaximumPlaneResidual,HullUncoveredArea,ConvexUnionNumericalDeviation,NumericalAreaReserve;
        }
        [Serializable] internal sealed class CoverageProof
        {
            public bool Passed,HasDistanceBound,ProjectedFootprintCovered,UsedVerifiedConvexEdgeDistance,TargetUnionConvexCertified;
            public string Reason;public long Work;public int UncoveredPolygons;
            public double DeclaredMaximumDistance,MaximumNormalOffset,MaximumDistanceBound,UncoveredSourceArea,UncoveredProjectedArea,NumericalFootprintDeviation,NumericalAreaReserve,TargetPlaneResidual;
            public string Scope="Whole convex source polygon against actual finite coplanar target triangles. Strict mode does not pad open edges or fill holes. Optional edge distance uses a separately certified convex union, never an unverified hull or infinite plane. Numerical residuals are bounded and reported. This proof does not authorize removal of protected or unselected geometry.";
        }
        internal sealed class Prepared
        {
            internal D Origin,Normal,U,V;internal Face[] Faces;internal D[] Hull;internal bool Convex;
            internal double PlaneResidual,HullDeviation;internal Options Settings;
        }
        internal readonly struct D
        {
            internal readonly double X,Y,Z;internal D(double x,double y,double z){X=x;Y=y;Z=z;}internal D(Vector3 p){X=p.x;Y=p.y;Z=p.z;}
            public static D operator +(D a,D b)=>new D(a.X+b.X,a.Y+b.Y,a.Z+b.Z);public static D operator -(D a,D b)=>new D(a.X-b.X,a.Y-b.Y,a.Z-b.Z);public static D operator *(D a,double t)=>new D(a.X*t,a.Y*t,a.Z*t);public static D operator /(D a,double t)=>a*(1/t);
        }
        internal sealed class Face { internal D A,B,C;internal P2 A2,B2,C2;internal double Orientation; }
        internal readonly struct P2 {internal readonly double X,Y;internal P2(double x,double y){X=x;Y=y;} }
        sealed class Reject:Exception {internal Reject(string message):base(message){} }
        sealed class Work
        {
            internal long Used;readonly long maximum;readonly CancellationToken token;
            internal Work(Options options,CancellationToken cancellation){maximum=options.MaximumWork;token=cancellation;}
            internal void Take(int n=1){token.ThrowIfCancellationRequested();Need(n>=0&&Used<=maximum-n,"Finite union proof work budget exhausted.");Used+=n;}
        }
        internal static bool TryPrepare(Vector3[] positions,int[] indices,Options options,CancellationToken token,out Prepared prepared,out PreparationReport report)
        {
            prepared=null;report=new PreparationReport();Work work=null;
            try
            {
                Validate(options);work=new Work(options,token);work.Take();Need(positions!=null&&indices!=null&&indices.Length>=3&&indices.Length%3==0&&indices.All(i=>i>=0&&i<positions.Length),"Invalid finite target mesh.");
                var raw=new List<D[]>();D origin=default,normal=default;bool first=true;
                for(int i=0;i<indices.Length;i+=3){work.Take();var a=new D(positions[indices[i]]);var b=new D(positions[indices[i+1]]);var c=new D(positions[indices[i+2]]);Need(Finite(a)&&Finite(b)&&Finite(c),"Non-finite target vertex.");var cross=Cross(b-a,c-a);double length=Length(cross);if(length<=1e-16){report.DegenerateTargetTriangles++;continue;}var n=cross/length;if(first){origin=a;normal=n;first=false;}Need(Math.Abs(Dot(n,normal))>=1-1e-8,"Folded target triangles are not a coplanar union.");raw.Add(new[]{a,b,c});}
                Need(raw.Count>0,"No nondegenerate target triangle.");double residual=raw.SelectMany(t=>t).Max(p=>Math.Abs(Dot(p-origin,normal)));Need(residual<=options.NumericalReserve,"Target vertices exceed coplanarity reserve.");
                var axis=Math.Abs(normal.X)<.7?new D(1,0,0):new D(0,1,0);var u=Unit(Cross(normal,axis));var v=Cross(normal,u);
                var p=new Prepared{Origin=origin,Normal=normal,U=u,V=v,PlaneResidual=residual,Settings=new Options{NumericalReserve=options.NumericalReserve,MaximumWork=options.MaximumWork}};
                p.Faces=raw.Select(t=>MakeFace(p,t)).ToArray();p.Hull=Hull(p,raw.SelectMany(t=>t).ToArray());Need(p.Hull.Length>=3,"Target projected hull is degenerate.");
                var remaining=Subtract(p,p.Hull,work);double uncovered=remaining.Sum(Area);double deviation=ResidualDistance(remaining,p.Faces,p,work);p.Convex=uncovered<=options.NumericalReserve*options.NumericalReserve&&deviation<=options.NumericalReserve;p.HullDeviation=p.Convex?deviation:0;
                report.TargetTriangles=p.Faces.Length;report.MaximumPlaneResidual=residual;report.HullUncoveredArea=uncovered;report.NumericalAreaReserve=options.NumericalReserve*options.NumericalReserve;report.ConvexUnionCertified=p.Convex;report.ConvexUnionNumericalDeviation=p.HullDeviation;report.Prepared=true;report.Reason="Actual finite coplanar target union prepared.";prepared=p;return true;
            }
            catch(Reject ex){report.Reason=ex.Message;return false;}
            finally{report.Work=work?.Used??0;}
        }
        internal static bool TryCover(Prepared target,Vector3[] convexPolygon,double maximumDistance,bool allowVerifiedConvexEdgeDistance,CancellationToken token,out CoverageProof proof)
        {
            proof=new CoverageProof{DeclaredMaximumDistance=maximumDistance};Work work=null;
            try
            {
                Need(target!=null&&convexPolygon!=null&&convexPolygon.Length>=3&&Finite(maximumDistance)&&maximumDistance>=0,"Invalid coverage target, polygon or bound.");work=new Work(target.Settings,token);work.Take();var polygon=convexPolygon.Select(p=>new D(p)).ToArray();ValidateConvex(polygon,target.Settings.NumericalReserve);
                proof.TargetUnionConvexCertified=target.Convex;proof.TargetPlaneResidual=target.PlaneResidual;proof.NumericalAreaReserve=target.Settings.NumericalReserve*target.Settings.NumericalReserve;proof.MaximumNormalOffset=polygon.Max(p=>Math.Abs(Dot(p-target.Origin,target.Normal)));
                var remaining=Subtract(target,polygon,work);proof.UncoveredPolygons=remaining.Count;proof.UncoveredSourceArea=remaining.Sum(Area);proof.UncoveredProjectedArea=remaining.Sum(p=>ProjectedArea(target,p));
                double deviation=proof.UncoveredSourceArea<=proof.NumericalAreaReserve?ResidualDistance(remaining,target.Faces,target,work):double.PositiveInfinity;
                proof.ProjectedFootprintCovered=proof.UncoveredSourceArea<=proof.NumericalAreaReserve&&deviation<=target.Settings.NumericalReserve;
                if(proof.ProjectedFootprintCovered){proof.NumericalFootprintDeviation=deviation;proof.HasDistanceBound=true;proof.MaximumDistanceBound=Math.Sqrt(proof.MaximumNormalOffset*proof.MaximumNormalOffset+deviation*deviation)+target.PlaneResidual;}
                else if(allowVerifiedConvexEdgeDistance&&target.Convex)
                {
                    // Distance to a certified convex finite set is convex. Its maximum on a
                    // convex polygon is bounded by the vertex distances; no vertex-only union shortcut.
                    double bound=0;foreach(var point in polygon){work.Take(target.Hull.Length-2);double distance=double.PositiveInfinity;for(int i=1;i<target.Hull.Length-1;i++)distance=Math.Min(distance,PointTriangleSquared(point,target.Hull[0],target.Hull[i],target.Hull[i+1]));bound=Math.Max(bound,Math.Sqrt(distance));}
                    proof.HasDistanceBound=true;proof.UsedVerifiedConvexEdgeDistance=true;proof.MaximumDistanceBound=bound+target.HullDeviation+target.PlaneResidual;
                }
                if(!proof.HasDistanceBound){proof.Reason=allowVerifiedConvexEdgeDistance&&!target.Convex?"Missing finite footprint coverage; target union is not certified convex (hole or concavity remains).":"Missing finite footprint coverage; strict mode never pads an open edge.";return false;}
                proof.Passed=proof.MaximumDistanceBound<=maximumDistance;proof.Reason=proof.Passed?"Complete finite union coverage satisfies the declared bound.":"Finite footprint is covered, but the distance/normal bound exceeds the declared maximum.";return proof.Passed;
            }
            catch(Reject ex){proof.Reason=ex.Message;return false;}
            finally{proof.Work=work?.Used??0;}
        }
        static List<D[]> Subtract(Prepared p,D[] polygon,Work work)
        {
            var remaining=new List<D[]>{polygon};foreach(var face in p.Faces){var next=new List<D[]>();foreach(var fragment in remaining){work.Take();var pending=fragment;foreach(var edge in new[]{(face.A2,face.B2),(face.B2,face.C2),(face.C2,face.A2)}){if(pending.Length<3)break;Split(p,pending,edge.Item1,edge.Item2,face.Orientation,work,out var inside,out var outside);if(Area(outside)>0)next.Add(outside);pending=inside;}}remaining=next;if(remaining.Count==0)break;}return remaining;
        }
        static void Split(Prepared p,D[] polygon,P2 a,P2 b,double orientation,Work work,out D[] inside,out D[] outside)
        {
            var values=new double[polygon.Length];bool positive=false,negative=false;for(int i=0;i<polygon.Length;i++){work.Take();values[i]=orientation*Cross2(a,b,Project(p,polygon[i]));positive|=values[i]>0;negative|=values[i]<0;}
            if(!negative){inside=polygon;outside=Array.Empty<D>();return;}if(!positive){inside=Array.Empty<D>();outside=polygon;return;}
            var left=new List<D>();var right=new List<D>();for(int i=0;i<polygon.Length;i++){int j=(i+1)%polygon.Length;double d=values[i],e=values[j];var v=polygon[i];if(d>=0)Add(left,v);if(d<=0)Add(right,v);if((d>0&&e<0)||(d<0&&e>0)){var cut=v+(polygon[j]-v)*(d/(d-e));Add(left,cut);Add(right,cut);}}
            inside=Finish(left);outside=Finish(right);
        }
        static double ResidualDistance(List<D[]> remaining,Face[] faces,Prepared p,Work work)
        {
            double maximum=0;foreach(var polygon in remaining){double best=double.PositiveInfinity;foreach(var face in faces){double local=0;foreach(var point in polygon){work.Take();var projected=Lift(p,Project(p,point));local=Math.Max(local,Math.Sqrt(PointTriangleSquared(projected,face.A,face.B,face.C)));}best=Math.Min(best,local);}maximum=Math.Max(maximum,best);}return maximum;
        }
        static Face MakeFace(Prepared p,D[] raw){var a=Project(p,raw[0]);var b=Project(p,raw[1]);var c=Project(p,raw[2]);double area=Cross2(a,b,c);Need(Math.Abs(area)>1e-18,"Degenerate projected target triangle.");return new Face{A=Lift(p,a),B=Lift(p,b),C=Lift(p,c),A2=a,B2=b,C2=c,Orientation=area>0?1:-1};}
        static D[] Hull(Prepared p,D[] points)
        {
            var xy=points.Select(q=>Project(p,q)).OrderBy(q=>q.X).ThenBy(q=>q.Y).ToArray();var unique=new List<P2>();foreach(var q in xy)if(unique.Count==0||q.X!=unique[unique.Count-1].X||q.Y!=unique[unique.Count-1].Y)unique.Add(q);if(unique.Count<3)return Array.Empty<D>();
            var lower=new List<P2>();foreach(var q in unique){while(lower.Count>=2&&Cross2(lower[lower.Count-2],lower[lower.Count-1],q)<=0)lower.RemoveAt(lower.Count-1);lower.Add(q);}var upper=new List<P2>();for(int i=unique.Count-1;i>=0;i--){var q=unique[i];while(upper.Count>=2&&Cross2(upper[upper.Count-2],upper[upper.Count-1],q)<=0)upper.RemoveAt(upper.Count-1);upper.Add(q);}lower.RemoveAt(lower.Count-1);upper.RemoveAt(upper.Count-1);return lower.Concat(upper).Select(q=>Lift(p,q)).ToArray();
        }
        static void ValidateConvex(D[] polygon,double reserve)
        {
            Need(polygon.All(Finite),"Non-finite source polygon.");D n=default;bool found=false;for(int i=1;i<polygon.Length-1;i++){var cross=Cross(polygon[i]-polygon[0],polygon[i+1]-polygon[0]);if(Length(cross)>1e-16){n=Unit(cross);found=true;break;}}Need(found,"Degenerate source polygon cannot authorize retirement.");Need(polygon.All(p=>Math.Abs(Dot(p-polygon[0],n))<=reserve),"Source polygon is not planar.");
            for(int i=0;i<polygon.Length;i++){var a=polygon[i];var b=polygon[(i+1)%polygon.Length];var c=polygon[(i+2)%polygon.Length];Need(Dot(Cross(b-a,c-b),n)>=-1e-12,"Source polygon must be convex and ordered.");}
        }
        static double ProjectedArea(Prepared p,D[] polygon){if(polygon.Length<3)return 0;var a=Project(p,polygon[0]);double area=0;for(int i=1;i<polygon.Length-1;i++)area+=Math.Abs(Cross2(a,Project(p,polygon[i]),Project(p,polygon[i+1])))*.5;return area;}
        static double Area(D[] polygon){if(polygon.Length<3)return 0;double area=0;for(int i=1;i<polygon.Length-1;i++)area+=Length(Cross(polygon[i]-polygon[0],polygon[i+1]-polygon[0]))*.5;return area;}
        static P2 Project(Prepared p,D q){q=q-p.Origin;return new P2(Dot(q,p.U),Dot(q,p.V));}static D Lift(Prepared p,P2 q)=>p.Origin+p.U*q.X+p.V*q.Y;
        static double Cross2(P2 a,P2 b,P2 c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static double Dot(D a,D b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;static D Cross(D a,D b)=>new D(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);static double Length(D p)=>Math.Sqrt(Dot(p,p));static D Unit(D p)=>p/Length(p);
        static void Add(List<D> list,D p){if(list.Count==0||!Same(list[list.Count-1],p))list.Add(p);}static D[] Finish(List<D> p){if(p.Count>1&&Same(p[0],p[p.Count-1]))p.RemoveAt(p.Count-1);return p.Count>=3?p.ToArray():Array.Empty<D>();}static bool Same(D a,D b)=>a.X==b.X&&a.Y==b.Y&&a.Z==b.Z;
        static bool Finite(D p)=>Finite(p.X)&&Finite(p.Y)&&Finite(p.Z);static bool Finite(double x)=>!double.IsNaN(x)&&!double.IsInfinity(x);
        static void Validate(Options o){Need(o!=null&&Finite(o.NumericalReserve)&&o.NumericalReserve>0&&o.MaximumWork>0,"Invalid finite union options.");}
        static void Need(bool value,string message){if(!value)throw new Reject(message);}
        static double PointTriangleSquared(D p,D a,D b,D c)
        {
            var ab=b-a;var ac=c-a;var ap=p-a;double d1=Dot(ab,ap),d2=Dot(ac,ap);if(d1<=0&&d2<=0)return Dot(ap,ap);var bp=p-b;double d3=Dot(ab,bp),d4=Dot(ac,bp);if(d3>=0&&d4<=d3)return Dot(bp,bp);double vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0){var r=p-(a+ab*(d1/(d1-d3)));return Dot(r,r);}var cp=p-c;double d5=Dot(ab,cp),d6=Dot(ac,cp);if(d6>=0&&d5<=d6)return Dot(cp,cp);double vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0){var r=p-(a+ac*(d2/(d2-d6)));return Dot(r,r);}double va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0){var r=p-(b+(c-b)*((d4-d3)/((d4-d3)+(d5-d6))));return Dot(r,r);}double denominator=va+vb+vc;Need(Math.Abs(denominator)>1e-30,"Degenerate target distance calculation.");var delta=p-(a+ab*(vb/denominator)+ac*(vc/denominator));return Dot(delta,delta);
        }
    }
}
