using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Pure geometry partition. A selection cell is NOT evidence that its contents may be erased.
    // The caller must separately certify removed fragments and preserve protection/provenance.
    internal static class StructureProxyConvexRegionClipper
    {
        internal sealed class Plane { internal string Id; internal Vector3 Normal; internal double Distance; }
        internal sealed class Cell { internal string Id; internal Plane[] Planes; }
        internal sealed class Options
        {
            internal double NumericalReserve = 1e-5;
            internal int MaximumPlaneTests = 2000000;
            internal Vector3[] ExactAnchors = Array.Empty<Vector3>();
        }
        internal sealed class Partition
        {
            internal Vector3[] Inside = Array.Empty<Vector3>();
            internal Vector3[][] Outside = Array.Empty<Vector3[]>();
            internal bool Split, DegenerateInput;
            internal double InputArea, InsideArea, OutsideArea, AreaResidual, MaximumCutPlaneResidual;
        }
        internal sealed class Session
        {
            readonly Options options;
            readonly CancellationToken token;
            readonly Dictionary<string, Vector3> intersections = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            readonly HashSet<Cell> validated = new HashSet<Cell>();
            internal int PlaneTests, CachedCuts, NewCuts, AnchorReuses;
            internal double MaximumAnchorMovement, MaximumCutPlaneResidual;
            internal Session(Options settings, CancellationToken cancellation)
            {
                options = settings ?? throw new ArgumentNullException(nameof(settings)); token = cancellation;
                Need(Finite(options.NumericalReserve) && options.NumericalReserve >= 0 && options.MaximumPlaneTests > 0, "Invalid clip limits.");
                foreach (var a in options.ExactAnchors ?? Array.Empty<Vector3>()) Need(Finite(a), "Invalid exact anchor.");
            }
            internal Partition ClipTriangle(Vector3 a, Vector3 b, Vector3 c, Cell cell)
            {
                token.ThrowIfCancellationRequested(); Validate(cell);
                Need(Finite(a) && Finite(b) && Finite(c), "Non-finite input triangle.");
                var result = new Partition { InputArea = TriangleArea(a, b, c) };
                if (result.InputArea == 0) { result.DegenerateInput = true; result.Outside = new[] { new[] { a, b, c } }; return result; }
                var pending = new[] { a, b, c }; var outside = new List<Vector3[]>(); double beforeResidual = MaximumCutPlaneResidual;
                foreach (var plane in cell.Planes)
                {
                    if (pending.Length < 3) break;
                    Split(pending, plane, out var inside, out var exterior);
                    if (Area(exterior) > 0) outside.Add(exterior);
                    pending = inside;
                }
                result.InsideArea = Area(pending);
                // An untouched triangle must stay bit-identical, including its original vertex order.
                if (result.InsideArea == 0) { result.Outside = new[] { new[] { a, b, c } }; result.OutsideArea = result.InputArea; return result; }
                result.Inside = pending; result.Outside = outside.ToArray(); result.OutsideArea = outside.Sum(Area);
                result.AreaResidual = Math.Abs(result.InputArea - result.InsideArea - result.OutsideArea);
                result.Split = outside.Count > 0;
                result.MaximumCutPlaneResidual = Math.Max(beforeResidual, MaximumCutPlaneResidual);
                double perimeter = (b-a).magnitude + (c-b).magnitude + (a-c).magnitude;
                Need(result.AreaResidual <= Math.Max(1e-10, options.NumericalReserve * perimeter * 8 + result.InputArea * 2e-6), "Clipped area failed conservation; no destructive use permitted.");
                return result;
            }
            internal void Validate(Cell cell)
            {
                Need(cell != null && !string.IsNullOrEmpty(cell.Id) && cell.Planes != null && cell.Planes.Length >= 4, "A bounded convex cell needs an ID and at least four planes.");
                if(validated.Contains(cell))return;
                foreach (var plane in cell.Planes)
                    Need(plane != null && Finite(plane.Normal) && Finite(plane.Distance) && Math.Abs(Dot(plane.Normal, plane.Normal)-1) <= 1e-4, "Cell planes must be finite and unit-normalized.");
                var directions=new List<double[]>{new[]{1.0,0,0},new[]{0.0,1,0},new[]{0.0,0,1}};
                for(int i=0;i<cell.Planes.Length;i++)for(int j=i+1;j<cell.Planes.Length;j++)
                {
                    var a=cell.Planes[i].Normal;var b=cell.Planes[j].Normal;
                    double x=(double)a.y*b.z-(double)a.z*b.y,y=(double)a.z*b.x-(double)a.x*b.z,z=(double)a.x*b.y-(double)a.y*b.x;
                    double length=Math.Sqrt(x*x+y*y+z*z);if(length>1e-16)directions.Add(new[]{x/length,y/length,z/length});
                }
                foreach(var direction in directions)foreach(double sign in new[]{-1.0,1.0})Need(!cell.Planes.All(p=>sign*((double)p.Normal.x*direction[0]+(double)p.Normal.y*direction[1]+(double)p.Normal.z*direction[2])<=1e-8),"Unbounded selection/coverage cell rejected: "+cell.Id);
                validated.Add(cell);
            }
            void Split(Vector3[] polygon, Plane plane, out Vector3[] inside, out Vector3[] outside)
            {
                var a = new List<Vector3>(); var b = new List<Vector3>();
                // Coplanar faces belong to the inside exactly once, never to both partitions.
                bool positive=false,negative=false;foreach(var v in polygon){int side=Side(Dot(plane.Normal,v)-plane.Distance);positive|=side>0;negative|=side<0;}
                if(!positive){inside=polygon;outside=Array.Empty<Vector3>();return;}
                if(!negative){inside=Array.Empty<Vector3>();outside=polygon;return;}
                for (int i=0;i<polygon.Length;i++)
                {
                    token.ThrowIfCancellationRequested(); Need(++PlaneTests <= options.MaximumPlaneTests, "Convex clipping work budget exhausted.");
                    var p=polygon[i]; var q=polygon[(i+1)%polygon.Length];
                    double dp=Dot(plane.Normal,p)-plane.Distance, dq=Dot(plane.Normal,q)-plane.Distance;
                    int sp=Side(dp), sq=Side(dq);
                    if(sp<=0) Add(a,p); if(sp>=0) Add(b,p);
                    if(sp*sq<0) { var cut=Intersect(p,q,plane); Add(a,cut); Add(b,cut); }
                }
                inside=Finish(a); outside=Finish(b);
            }
            int Side(double d) => d > options.NumericalReserve ? 1 : d < -options.NumericalReserve ? -1 : 0;
            Vector3 Intersect(Vector3 p, Vector3 q, Plane plane)
            {
                string pk=Key(p),qk=Key(q); if(string.CompareOrdinal(pk,qk)>0){var v=p;p=q;q=v;var k=pk;pk=qk;qk=k;}
                string key=pk+"/"+qk+"/"+Key(plane.Normal)+"/"+BitConverter.DoubleToInt64Bits(plane.Distance).ToString("X16");
                if(intersections.TryGetValue(key,out var value)){CachedCuts++;return value;}
                double dp=Dot(plane.Normal,p)-plane.Distance,dq=Dot(plane.Normal,q)-plane.Distance,t=dp/(dp-dq);
                Need(Finite(t)&&t>=0&&t<=1,"Invalid edge-plane intersection.");
                value=new Vector3((float)(p.x+((double)q.x-p.x)*t),(float)(p.y+((double)q.y-p.y)*t),(float)(p.z+((double)q.z-p.z)*t));
                Vector3 chosen=value; double nearest=double.PositiveInfinity;
                foreach(var anchor in options.ExactAnchors??Array.Empty<Vector3>())
                {
                    double delta=DistanceSquared(value,anchor);
                    if(delta>options.NumericalReserve*options.NumericalReserve||Math.Abs(Dot(plane.Normal,anchor)-plane.Distance)>options.NumericalReserve||PointSegmentSquared(anchor,p,q)>options.NumericalReserve*options.NumericalReserve)continue;
                    if(delta<nearest){nearest=delta;chosen=anchor;}
                }
                if(!double.IsPositiveInfinity(nearest)){MaximumAnchorMovement=Math.Max(MaximumAnchorMovement,Math.Sqrt(nearest));AnchorReuses++;value=chosen;}
                MaximumCutPlaneResidual=Math.Max(MaximumCutPlaneResidual,Math.Abs(Dot(plane.Normal,value)-plane.Distance));
                Need(MaximumCutPlaneResidual<=Math.Max(options.NumericalReserve,MaxCoordinate(value)*2e-7),"Cut point exceeds float numerical reserve.");
                intersections.Add(key,value);NewCuts++;return value;
            }
        }
        internal static Cell FromPrism(string id, Vector3[] footprint, Vector3 up, float bottom, float top, double reserve=1e-5)
        {
            Need(footprint!=null&&footprint.Length>=3&&Finite(up)&&Math.Abs(Dot(up,up)-1)<1e-4&&Finite(bottom)&&Finite(top)&&top>bottom,"Invalid prism.");
            var center=Vector3.zero;foreach(var p in footprint){Need(Finite(p),"Invalid prism point.");center+=p;}center/=footprint.Length;
            var planes=new List<Plane>{new Plane{Id=id+":top",Normal=up,Distance=top},new Plane{Id=id+":bottom",Normal=-up,Distance=-bottom}};
            for(int i=0;i<footprint.Length;i++)
            {
                var a=footprint[i];var b=footprint[(i+1)%footprint.Length];var edge=b-a;edge-=up*Vector3.Dot(edge,up);
                Need(edge.sqrMagnitude>1e-16,"Degenerate prism edge.");var n=UnitCross(edge,up);double d=Dot(n,a);
                if(Dot(n,center)>d){n=-n;d=-d;}
                Need(footprint.All(p=>Dot(n,p)-d<=reserve),"Prism footprint must be convex and ordered.");
                planes.Add(new Plane{Id=id+":side:"+i,Normal=n,Distance=d});
            }
            Need(Area(footprint)>1e-12,"Zero-area prism footprint.");return new Cell{Id=id,Planes=planes.ToArray()};
        }
        internal static bool IsExactFlatRectangleProfile(Vector3 a,Vector3 b,Vector3 up,float top,Vector3[] profile,double reserve=1e-5)
        {
            if(profile==null||profile.Length<2||!Finite(a)||!Finite(b)||!Finite(up)||Math.Abs(Dot(up,up)-1)>1e-4||!Finite(top)||reserve<0)return false;
            var start=a+up*top;var end=b+up*top;var edge=b-a;double length=Math.Sqrt(Dot(edge,edge));if(length<=reserve)return false;
            if(DistanceSquared(profile[0],start)>reserve*reserve||DistanceSquared(profile[profile.Length-1],end)>reserve*reserve)return false;
            double previous=-reserve;
            foreach(var point in profile){if(!Finite(point)||Math.Abs(Dot(point,up)-top)>reserve)return false;double t=Dot(point-start,edge)/length;if(t<previous-reserve||t< -reserve||t>length+reserve||PointSegmentSquared(point,start,end)>reserve*reserve)return false;previous=t;}return true;
        }
        internal static int[] Triangulate(Vector3[] polygon)
        {
            if(polygon==null||polygon.Length<3)return Array.Empty<int>();var result=new List<int>();
            for(int i=1;i<polygon.Length-1;i++)if(TriangleArea(polygon[0],polygon[i],polygon[i+1])>0){result.Add(0);result.Add(i);result.Add(i+1);}return result.ToArray();
        }
        internal static double Area(Vector3[] polygon)
        {if(polygon==null||polygon.Length<3)return 0;double a=0;for(int i=1;i<polygon.Length-1;i++)a+=TriangleArea(polygon[0],polygon[i],polygon[i+1]);return a;}
        static void Add(List<Vector3> list,Vector3 p){if(list.Count==0||!Exact(list[list.Count-1],p))list.Add(p);}
        static Vector3[] Finish(List<Vector3> list){if(list.Count>1&&Exact(list[0],list[list.Count-1]))list.RemoveAt(list.Count-1);return list.Count<3?Array.Empty<Vector3>():list.ToArray();}
        static bool Exact(Vector3 a,Vector3 b)=>Key(a)==Key(b);
        static string Key(Vector3 p)=>BitConverter.SingleToInt32Bits(p.x).ToString("X8")+BitConverter.SingleToInt32Bits(p.y).ToString("X8")+BitConverter.SingleToInt32Bits(p.z).ToString("X8");
        static Vector3 UnitCross(Vector3 a,Vector3 b){double x=(double)a.y*b.z-(double)a.z*b.y,y=(double)a.z*b.x-(double)a.x*b.z,z=(double)a.x*b.y-(double)a.y*b.x;double length=Math.Sqrt(x*x+y*y+z*z);Need(length>1e-16,"Degenerate prism side normal.");return new Vector3((float)(x/length),(float)(y/length),(float)(z/length));}
        static double MaxCoordinate(Vector3 v)=>Math.Max(Math.Abs(v.x),Math.Max(Math.Abs(v.y),Math.Abs(v.z)));
        static bool Finite(Vector3 v)=>Finite(v.x)&&Finite(v.y)&&Finite(v.z);
        static bool Finite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
        static double Dot(Vector3 a,Vector3 b)=>(double)a.x*b.x+(double)a.y*b.y+(double)a.z*b.z;
        static double DistanceSquared(Vector3 a,Vector3 b){double x=(double)a.x-b.x,y=(double)a.y-b.y,z=(double)a.z-b.z;return x*x+y*y+z*z;}
        static double PointSegmentSquared(Vector3 p,Vector3 a,Vector3 b){var d=b-a;double n=Dot(d,d),t=n==0?0:Math.Max(0,Math.Min(1,Dot(p-a,d)/n));double x=p.x-(a.x+d.x*t),y=p.y-(a.y+d.y*t),z=p.z-(a.z+d.z*t);return x*x+y*y+z*z;}
        static double TriangleArea(Vector3 a,Vector3 b,Vector3 c){double x=(double)b.x-a.x,y=(double)b.y-a.y,z=(double)b.z-a.z,u=(double)c.x-a.x,v=(double)c.y-a.y,w=(double)c.z-a.z;double cx=y*w-z*v,cy=z*u-x*w,cz=x*v-y*u;return .5*Math.Sqrt(cx*cx+cy*cy+cz*cz);}
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    }
}




