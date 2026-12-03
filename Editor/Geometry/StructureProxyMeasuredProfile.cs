using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Bounded source-derived reconstruction. Inputs and accepted PRIMARY are immutable.
    /// Recognition, construction and proof remain private until the entire proposal succeeds.</summary>
    internal static partial class StructureProxyMeasuredProfile
    {
        internal sealed class Proposal
        {
            internal StructureProxyInstancePrimitiveCandidate Profile;
            internal StructureProxyInstancePrimitiveCandidate[] Domains, Supports;
            internal int[] OriginalSupportPartIndices;
            internal SupportOmission[] Omissions;
            internal Proof Evidence;
            internal Vector3[][] AllowedSeams;
        }
        internal sealed class SupportOmission
        {
            internal int OriginalPartIndex;
            internal int[] TriangleIndices, InputTriangleIndices;
        }
        internal sealed class Proof
        {
            internal float MaximumSeamGap, ContinuousErrorUpperBound, LocalErrorLimit, CaptureErrorLimit;
            internal int Work, RoofSeamEdges, DoorwaySeamEdges;
            internal string Diagnostic;
        }
        internal sealed class Extraction
        {
            internal int RawUndersideBoundaryEdges;
            internal Vector3[] RawUndersideBoundary;
            internal int[] CleanToRawUndersideVertices;
            internal double MaximumCleanupDistance;
            internal Vector3[] UndersideBoundary, FrontLowerBoundary, UndersideFrontBoundary;
            internal int[] UndersideInputTriangleIndices;
            internal Vector3[][] RimHighChains, RimSourceLowChains, EndRearChains;
            internal int[][] RimInputTriangleIndices;
            internal int[] RimSupportIndices;
            internal int Work;
            internal string Diagnostic;
            internal Context Data;
            internal int[] Broad, BroadLoop, FrontLower, BroadFront;
            internal int[][] SideChains, RearChains;
            internal List<Rim> Rims;
        }
        // Deliberately not a Proposal: diagnostic construction cannot enter assembly.
        internal sealed class DiagnosticGeometry
        {
            internal StructureProxyInstancePrimitiveCandidate Mesh;
            internal StructureProxyInstancePrimitiveCandidate[] Domains;
            internal Extraction Contours;
            internal string Stage;
            internal Vector3[] RoofSupportedBoundary;
            internal Vector3[][] PrimarySeams;
        }
        internal sealed class Rejected : Exception
        {
            internal Rejected(string reason) : base(reason) { }
        }
        internal struct D
        {
            internal double X, Y, Z;
            internal D(double x, double y, double z) { X=x; Y=y; Z=z; }
            internal D(Vector3 p) : this(p.x,p.y,p.z) { }
            internal double Length => Math.Sqrt(X*X+Y*Y+Z*Z);
            internal Vector3 Float => new Vector3((float)X,(float)Y,(float)Z);
            public static D operator +(D a,D b) => new D(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
            public static D operator -(D a,D b) => new D(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            public static D operator *(D a,double b) => new D(a.X*b,a.Y*b,a.Z*b);
        }
        static double Dot(D a,D b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        static D Cross(D a,D b) => new D(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        static bool Finite(double x) => !double.IsNaN(x)&&!double.IsInfinity(x);
        static long Key(int a,int b) => ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);
        static int A(long e) => (int)(e>>32);
        static int B(long e) => (int)e;
        internal sealed class Vertex
        {
            internal Vector3 Capture;
            internal D P;
            internal bool Immutable, Keep;
        }
        internal sealed class Face
        {
            internal int Input;
            internal int[] V;
            internal D Normal;
            internal double Area, Low, High;
        }
        internal sealed class Support
        {
            internal int Index;
            internal StructureProxyInstancePrimitiveCandidate Original;
            internal D Min, Max;
            internal int[] CapFaces, TopVertices;
        }
        internal sealed class Rim
        {
            internal int[] Faces, High, Low;
            internal int SupportIndex;
        }
        internal sealed class Context
        {
            internal StructureProxyInput Input;
            internal StructureProxyResult Primary;
            internal StructureProxyInstancePrimitiveCandidate Owner;
            internal StructureProxySettings Settings;
            internal CancellationToken Token;
            internal readonly List<Vertex> Vertices=new List<Vertex>();
            internal readonly Dictionary<Vector3,int> VertexIds=new Dictionary<Vector3,int>();
            internal readonly List<Face> Faces=new List<Face>();
            internal readonly Dictionary<long,List<int>> Edges=new Dictionary<long,List<int>>();
            internal readonly Dictionary<int,int> InputFaces=new Dictionary<int,int>();
            internal readonly HashSet<int> Represented=new HashSet<int>();
            internal readonly List<Support> Supports=new List<Support>();
            internal readonly double[,] M=new double[3,4], Inv=new double[3,4];
            internal int L,U,Z,Sign,Orientation,Work;
            internal double Extent,Tolerance,Recognition,Limit,Top;
            internal void Check(int count=1)
            {
                if(Token.IsCancellationRequested)throw new Rejected("Cancelled.");
                if(count<0||Work>Settings.MaxPlaneComparisons-count)throw new Rejected("Measured-profile work budget exhausted.");
                Work+=count;
            }
            internal D Local(Vector3 p)
            {
                double[] q={Inv[0,0]*p.x+Inv[0,1]*p.y+Inv[0,2]*p.z+Inv[0,3],
                    Inv[1,0]*p.x+Inv[1,1]*p.y+Inv[1,2]*p.z+Inv[1,3],
                    Inv[2,0]*p.x+Inv[2,1]*p.y+Inv[2,2]*p.z+Inv[2,3]};
                return new D(q[L],q[U],q[Z]*Sign);
            }
            internal Vector3 Capture(D p)
            {
                double[] q=new double[3];q[L]=p.X;q[U]=p.Y;q[Z]=p.Z*Sign;
                return new Vector3((float)(M[0,0]*q[0]+M[0,1]*q[1]+M[0,2]*q[2]+M[0,3]),
                    (float)(M[1,0]*q[0]+M[1,1]*q[1]+M[1,2]*q[2]+M[1,3]),
                    (float)(M[2,0]*q[0]+M[2,1]*q[1]+M[2,2]*q[2]+M[2,3]));
            }
            internal int Vertex(Vector3 capture,bool immutable=false)
            {
                if(!Finite(capture.x)||!Finite(capture.y)||!Finite(capture.z))throw new Rejected("Nonfinite position.");
                if(!VertexIds.TryGetValue(capture,out int id)) {
                    id=Vertices.Count;VertexIds.Add(capture,id);Vertices.Add(new Vertex{Capture=capture,P=Local(capture)});
                }
                if(immutable)Vertices[id].Immutable=true;
                return id;
            }
            internal D P(int id)=>Vertices[id].P;
            internal Vector3[] Points(IEnumerable<int> ids)=>ids.Select(i=>Vertices[i].Capture).ToArray();
            internal int[] Inputs(IEnumerable<int> faces)=>faces.Select(f=>Faces[f].Input).OrderBy(i=>i).ToArray();
        }

        internal static bool TryExtract(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate measuredOwner,
            IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,
            StructureProxySettings settings,CancellationToken token,out Extraction extraction,out string reason)
        {
            extraction=null;reason=null;
            try {
                var c=Read(input,primary,measuredOwner,acceptedSupports,settings,token);
                extraction=Recognize(c);return true;
            } catch(Rejected ex) {reason=ex.Message;return false;}
        }
        static Context Read(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate owner,IReadOnlyList<StructureProxyInstancePrimitiveCandidate> supports,
            StructureProxySettings settings,CancellationToken token)
        {
            if(input==null||primary==null||owner==null||supports==null||settings==null||supports.Count==0)
                throw new Rejected("Missing measured profile inputs or accepted supports.");
            var c=new Context{Input=input,Primary=primary,Owner=owner,Settings=settings,Token=token};c.Check();
            if(input.Positions==null||input.Indices==null||input.Indices.Length%3!=0||input.FaceOwners==null||
                input.SourceTriangleIds==null||input.SourceTriangleIds.Length!=input.Indices.Length/3||
                input.FaceOwners.Length!=input.SourceTriangleIds.Length||owner.MeasuredParts==null||
                !owner.MeasuredParts.Any(p=>p!=null&&p.IsMeasuredSlab))throw new Rejected("Incomplete measured source provenance.");
            var slabs=owner.MeasuredParts.Where(p=>p!=null&&p.IsMeasuredSlab).ToArray();
            if(slabs.Length!=1)throw new Rejected("Ambiguous measured slab metadata.");
            var frame=slabs[0];
            if(frame.MeasuredUpAxis<0||frame.MeasuredUpAxis>2||frame.MeasuredDepthAxis<0||frame.MeasuredDepthAxis>2||
                frame.MeasuredUpAxis==frame.MeasuredDepthAxis||Math.Abs(frame.MeasuredDepthSign)!=1)
                throw new Rejected("Invalid measured coordinate frame.");
            c.U=frame.MeasuredUpAxis;c.Z=frame.MeasuredDepthAxis;c.L=3-c.U-c.Z;c.Sign=frame.MeasuredDepthSign;
            c.Limit=frame.MeasuredLocalErrorLimit;
            if(!Finite(c.Limit)||c.Limit<=0)throw new Rejected("Missing positive measured error limit.");
            var m=frame.MeasuredLocalToCapture;
            for(int i=0;i<3;i++)for(int j=0;j<4;j++){c.M[i,j]=m[i,j];if(!Finite(c.M[i,j]))throw new Rejected("Nonfinite measured transform.");}
            double a=c.M[0,0],b=c.M[0,1],d=c.M[0,2],e=c.M[1,0],f=c.M[1,1],g=c.M[1,2],h=c.M[2,0],j0=c.M[2,1],k=c.M[2,2];
            double det=a*(f*k-g*j0)-b*(e*k-g*h)+d*(e*j0-f*h);
            if(!Finite(det)||Math.Abs(det)<1e-15)throw new Rejected("Singular measured transform.");
            c.Inv[0,0]=(f*k-g*j0)/det;c.Inv[0,1]=(d*j0-b*k)/det;c.Inv[0,2]=(b*g-d*f)/det;
            c.Inv[1,0]=(g*h-e*k)/det;c.Inv[1,1]=(a*k-d*h)/det;c.Inv[1,2]=(d*e-a*g)/det;
            c.Inv[2,0]=(e*j0-f*h)/det;c.Inv[2,1]=(b*h-a*j0)/det;c.Inv[2,2]=(a*f-b*e)/det;
            for(int i=0;i<3;i++)c.Inv[i,3]=-(c.Inv[i,0]*c.M[0,3]+c.Inv[i,1]*c.M[1,3]+c.Inv[i,2]*c.M[2,3]);
            int parity=((c.L-c.U)*(c.U-c.Z)*(c.L-c.Z)<0)?1:-1;
            c.Orientation=(det<0?-1:1)*parity*c.Sign;
            var claims=primary.PersistentEvidence;
            if(primary.Positions==null||primary.Indices==null||primary.TrianglePatchIds==null||primary.Patches==null||
                claims?.PatchSourceTriangleIds==null||claims.PatchOwnerIds==null||
                claims.PatchSourceTriangleIds.Length!=primary.Patches.Length||claims.PatchOwnerIds.Length!=primary.Patches.Length)
                throw new Rejected("PRIMARY source attribution unavailable.");
            var sourceLookup=new Dictionary<int,int>();
            for(int face=0;face<input.SourceTriangleIds.Length;face++) {
                c.Check();if(sourceLookup.ContainsKey(input.SourceTriangleIds[face]))throw new Rejected("Duplicate stable source ID.");
                sourceLookup.Add(input.SourceTriangleIds[face],face);
            }
            for(int p=0;p<primary.Patches.Length;p++)if(primary.Patches[p].OutputTriangles>0) {
                if(claims.PatchSourceTriangleIds[p]==null)throw new Rejected("Missing PRIMARY patch source claims.");
                foreach(int id in claims.PatchSourceTriangleIds[p]) {
                    if(!sourceLookup.TryGetValue(id,out int fi))throw new Rejected("Unknown PRIMARY source claim.");
                    c.Represented.Add(fi);
                }
            }
            for(int si=0;si<supports.Count;si++) {
                c.Check();var s=supports[si];
                if(s==null||s.OwnerId!=owner.OwnerId||s.Positions==null||s.Indices==null||s.Indices.Length%3!=0||
                    s.InputTriangleIndices==null||s.SourceTriangleIds==null||s.InputTriangleIndices.Length!=s.SourceTriangleIds.Length)
                    throw new Rejected("Invalid support geometry or owner attribution.");
                for(int z=0;z<s.InputTriangleIndices.Length;z++) {
                    int fi=s.InputTriangleIndices[z];
                    if(fi<0||fi>=input.SourceTriangleIds.Length||input.FaceOwners[fi]!=owner.OwnerId||
                        input.SourceTriangleIds[fi]!=s.SourceTriangleIds[z]||c.Represented.Contains(fi))
                        throw new Rejected("Support source attribution is invalid, shared, or represented by PRIMARY.");
                    c.Represented.Add(fi);
                }
                var ps=s.Positions.Select(c.Local).ToArray();if(ps.Length==0)throw new Rejected("Empty support.");
                var sup=new Support{Index=si,Original=s,Min=new D(ps.Min(p=>p.X),ps.Min(p=>p.Y),ps.Min(p=>p.Z)),
                    Max=new D(ps.Max(p=>p.X),ps.Max(p=>p.Y),ps.Max(p=>p.Z))};c.Supports.Add(sup);
            }
            D low=new D(double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity),high=new D(double.NegativeInfinity,double.NegativeInfinity,double.NegativeInfinity);
            for(int fi=0;fi<input.Indices.Length/3;fi++)if(input.FaceOwners[fi]==owner.OwnerId) {
                c.Check();var ids=new int[3];
                for(int n=0;n<3;n++){int vi=input.Indices[fi*3+n];if(vi<0||vi>=input.Positions.Length)throw new Rejected("Invalid source vertex index.");ids[n]=c.Vertex(input.Positions[vi]);}
                if(c.Orientation<0){int save=ids[1];ids[1]=ids[2];ids[2]=save;}
                var p=c.P(ids[0]);var q=c.P(ids[1]);var r=c.P(ids[2]);var cross=Cross(q-p,r-p);double length=cross.Length;
                if(length<=0||!Finite(length))continue;
                var face=new Face{Input=fi,V=ids,Normal=cross*(1/length),Area=length*.5,Low=Math.Min(p.Y,Math.Min(q.Y,r.Y)),High=Math.Max(p.Y,Math.Max(q.Y,r.Y))};
                int local=c.Faces.Count;c.Faces.Add(face);c.InputFaces.Add(fi,local);
                for(int n=0;n<3;n++){long key=Key(ids[n],ids[(n+1)%3]);if(!c.Edges.TryGetValue(key,out var fs))c.Edges.Add(key,fs=new List<int>());fs.Add(local);}
                foreach(var v in new[]{p,q,r}){low=new D(Math.Min(low.X,v.X),Math.Min(low.Y,v.Y),Math.Min(low.Z,v.Z));high=new D(Math.Max(high.X,v.X),Math.Max(high.Y,v.Y),Math.Max(high.Z,v.Z));}
            }
            if(c.Faces.Count==0||c.Faces.Count>10000)throw new Rejected("Unsupported owner source size.");
            // Existing PRIMARY corners are mandatory seams, even if geometrically collinear.
            // Mark exact source/capture matches only; never snap or move retained geometry.
            foreach(var point in primary.Positions) {
                c.Check();if(c.VertexIds.TryGetValue(point,out int vertex))c.Vertices[vertex].Immutable=true;
            }
            c.Extent=(high-low).Length;c.Tolerance=Math.Max(c.Extent*8*1.1920928955078125e-7,1e-10);
            c.Recognition=c.Extent*.003;c.Top=c.Supports.Max(s=>s.Max.Y);
            return c;
        }
        static List<int[]> Components(Context c,Func<Face,bool> predicate)
        {
            var pending=new HashSet<int>(Enumerable.Range(0,c.Faces.Count).Where(i=>predicate(c.Faces[i])));var result=new List<int[]>();
            while(pending.Count>0) {
                int first=pending.Min();pending.Remove(first);var stack=new Stack<int>();stack.Push(first);var component=new List<int>();
                while(stack.Count>0){c.Check();int f=stack.Pop();component.Add(f);var vs=c.Faces[f].V;
                    for(int i=0;i<3;i++)foreach(int next in c.Edges[Key(vs[i],vs[(i+1)%3])])if(pending.Remove(next))stack.Push(next);}
                component.Sort();result.Add(component.ToArray());
            }
            return result.OrderByDescending(g=>g.Sum(f=>c.Faces[f].Area)).ToList();
        }
        static List<long> Boundary(Context c,IEnumerable<int> faces)
        {
            var counts=new Dictionary<long,int>();
            foreach(int f in faces){c.Check();var v=c.Faces[f].V;for(int i=0;i<3;i++){long k=Key(v[i],v[(i+1)%3]);counts.TryGetValue(k,out int count);counts[k]=count+1;}}
            if(counts.Any(p=>p.Value>2))throw new Rejected("Nonmanifold source component.");
            return counts.Where(p=>p.Value==1).Select(p=>p.Key).OrderBy(k=>k).ToList();
        }
        static int[] Chain(Context c,IEnumerable<long> source,bool closed,string stage="boundary")
        {
            var edges=source.Distinct().ToArray();var adjacency=new Dictionary<int,List<int>>();
            foreach(long edge in edges){c.Check();int a=A(edge),b=B(edge);if(!adjacency.ContainsKey(a))adjacency[a]=new List<int>();if(!adjacency.ContainsKey(b))adjacency[b]=new List<int>();adjacency[a].Add(b);adjacency[b].Add(a);}
            string Detail()
            {
                var degrees=string.Join(",",adjacency.GroupBy(p=>p.Value.Count).OrderBy(g=>g.Key).Select(g=>g.Key+":"+g.Count()));
                var ends=string.Join(";",adjacency.Where(p=>p.Value.Count==1).Select(p=> {
                    var q=c.P(p.Key);return string.Format(System.Globalization.CultureInfo.InvariantCulture,"({0:R},{1:R},{2:R})",q.X,q.Y,q.Z); }));
                var ids=string.Join(",",edges.Where(c.Edges.ContainsKey).SelectMany(e=>c.Edges[e]).Distinct()
                    .Select(f=>c.Input.SourceTriangleIds[c.Faces[f].Input]).OrderBy(id=>id));
                return stage+"; edges="+edges.Length+"; vertices="+adjacency.Count+"; degrees="+degrees+
                    "; endpoints="+ends+"; sourceIds="+ids+"; work="+c.Work+".";
            }
            if(edges.Length==0||adjacency.Any(p=>p.Value.Count>2))throw new Rejected("Empty or branching boundary: "+Detail());
            var endpoints=adjacency.Where(p=>p.Value.Count==1).Select(p=>p.Key).OrderBy(v=>v).ToArray();
            if((closed&&endpoints.Length!=0)||(!closed&&endpoints.Length!=2))throw new Rejected("Unsupported boundary loop topology: "+Detail());
            int start=closed?adjacency.Keys.Min():endpoints[0],last=-1,current=start;var result=new List<int>();
            do {c.Check();if(result.Contains(current))throw new Rejected("Repeated boundary vertex.");result.Add(current);var next=adjacency[current].Where(v=>v!=last).ToArray();if(next.Length==0)break;int saved=current;current=next[0];last=saved;}while(current!=start);
            if(result.Count!=adjacency.Count)throw new Rejected("Multiple disconnected boundary loops: "+Detail());
            return result.ToArray();
        }
        // A lateral-normal filter may also find interior doorway returns. Only the
        // component meeting the independently recognized front endpoint is an end.
        static long[] BoundaryComponentAt(Context c,IEnumerable<long> source,int seed)
        {
            var edges=source.Distinct().ToArray();var adjacent=new Dictionary<int,List<long>>();
            foreach(long edge in edges) {
                c.Check();int a=A(edge),b=B(edge);
                if(!adjacent.TryGetValue(a,out var left))adjacent.Add(a,left=new List<long>());
                if(!adjacent.TryGetValue(b,out var right))adjacent.Add(b,right=new List<long>());
                left.Add(edge);right.Add(edge);
            }
            var found=new HashSet<long>();var vertices=new HashSet<int>();var pending=new Stack<int>();pending.Push(seed);
            while(pending.Count>0) {
                c.Check();int v=pending.Pop();if(!vertices.Add(v)||!adjacent.TryGetValue(v,out var incident))continue;
                foreach(long edge in incident)if(found.Add(edge))pending.Push(A(edge)==v?B(edge):A(edge));
            }
            return found.OrderBy(edge=>edge).ToArray();
        }
        static int[] Simplify(Context c,int[] original,bool closed)
        {
            var loop=new List<int>(original);bool changed;
            do {changed=false;for(int i=closed?0:1;i<(closed?loop.Count:loop.Count-1)&&loop.Count>(closed?3:2);i++) {
                    c.Check();if(c.Vertices[loop[i]].Immutable||c.Vertices[loop[i]].Keep)continue;
                    var a=c.P(loop[(i+loop.Count-1)%loop.Count]);var p=c.P(loop[i]);var b=c.P(loop[(i+1)%loop.Count]);var d=b-a;double den=Dot(d,d);if(den<=0)continue;
                    double t=Dot(p-a,d)/den;if(t>0&&t<1&&(p-a-d*t).Length<=c.Tolerance){loop.RemoveAt(i);changed=true;break;}
                }}while(changed);
            return loop.ToArray();
        }
        static int[] Largest(Context c,List<int[]> comps,string name)
        {
            if(comps.Count==0)throw new Rejected("No "+name+" component.");
            if(comps.Count>1&&comps[0].Sum(f=>c.Faces[f].Area)<=comps[1].Sum(f=>c.Faces[f].Area)*1.5)
                throw new Rejected("Ambiguous "+name+" components.");
            return comps[0];
        }
        static Extraction Recognize(Context c)
        {
            bool Omitted(Face f)=>!c.Represented.Contains(f.Input);
            var broad=Largest(c,Components(c,f=>Omitted(f)&&f.Normal.Y<-.95&&f.Low>c.Top+c.Tolerance),"broad underside");
            var bset=new HashSet<int>(broad);var boundary=Boundary(c,broad);var rawLoop=Chain(c,boundary,true,"broadLoop");
            double low=broad.Min(i=>c.Faces[i].Low),high=broad.Max(i=>c.Faces[i].High);
            bool Adjacent(int face,HashSet<int> group){var v=c.Faces[face].V;return Enumerable.Range(0,3).Any(i=>c.Edges[Key(v[i],v[(i+1)%3])].Any(group.Contains));}
            var rimComps=Components(c,f=>Omitted(f)&&f.Normal.Y<-.1&&f.Normal.Y>-.95&&f.Low>=c.Top-c.Recognition&&f.High<=high+c.Recognition)
                .Where(g=>g.Any(f=>Adjacent(f,bset))&&g.Min(f=>c.Faces[f].Low)<low-c.Recognition).ToArray();
            var upper=c.Supports.Where(s=>Math.Abs(s.Max.Y-c.Top)<=c.Tolerance).ToArray();
            if(rimComps.Length!=upper.Length)throw new Rejected("Cap rim and upper support counts disagree.");
            var rims=new List<Rim>();var claimed=new HashSet<int>();var allRims=new HashSet<int>();
            foreach(var comp in rimComps) {
                var rb=Boundary(c,comp);var highs=rb.Where(e=>c.Edges[e].Any(bset.Contains)).ToArray();
                var rear=rb.Where(e=>c.Edges[e].Count==1).ToHashSet();
                var lows=rb.Where(e=>!highs.Contains(e)&&!rear.Contains(e)).ToArray();
                var hc=Simplify(c,Chain(c,highs,false,"rimHigh["+rims.Count+"]"),false);
                var lc=Simplify(c,Chain(c,lows,false,"rimLow["+rims.Count+"]"),false);
                if(hc.Length!=4||lc.Length!=4)throw new Rejected("Unsupported non-quadrilateral open cap chain.");
                D center=hc.Select(c.P).Aggregate(new D(),(a,b)=>a+b)*(1.0/hc.Length);
                var ordered=upper.Select(s=>new{Support=s,Distance=Math.Sqrt(Math.Pow(center.X-(s.Min.X+s.Max.X)*.5,2)+Math.Pow(center.Z-(s.Min.Z+s.Max.Z)*.5,2))}).OrderBy(x=>x.Distance).ToArray();
                if(ordered.Length==0||ordered[0].Distance>c.Limit+(ordered[0].Support.Max-ordered[0].Support.Min).Length||
                    (ordered.Length>1&&Math.Abs(ordered[0].Distance-ordered[1].Distance)<=c.Tolerance)||!claimed.Add(ordered[0].Support.Index))
                    throw new Rejected("Ambiguous cap-to-support correspondence.");
                var rim=new Rim{Faces=comp,High=hc,Low=lc,SupportIndex=ordered[0].Support.Index};rims.Add(rim);
                foreach(int f in comp)allRims.Add(f);
                foreach(int v in hc)c.Vertices[v].Keep=true; // Preserve high-chain attachment vertices during contour cleanup.
            }
            var forward=Largest(c,Components(c,f=>Omitted(f)&&f.Normal.Z>.95&&f.Low>=low-c.Recognition),"broad forward");
            var fset=new HashSet<int>(forward);var lowerEdges=new List<long>();
            foreach(long edge in Boundary(c,forward)) {
                double edgeLow=Math.Min(c.P(A(edge)).Y,c.P(B(edge)).Y);
                if(c.Edges[edge].Any(f=>!fset.Contains(f)&&(bset.Contains(f)||
                    (c.Faces[f].Normal.Z>.1&&c.Faces[f].Normal.Y<-.1&&c.Faces[f].Low<edgeLow-c.Tolerance))))lowerEdges.Add(edge);
            }
            var frontLower=Simplify(c,Chain(c,lowerEdges,false,"frontLower"),false);
            var baseFrontEdges=boundary.Where(edge=>c.Edges[edge].Any(f=>!bset.Contains(f)&&!allRims.Contains(f)&&
                c.Faces[f].Normal.Z>.1&&c.Faces[f].Low>=low-c.Recognition)).ToArray();
            var baseFront=Simplify(c,Chain(c,baseFrontEdges,false,"baseFront"),false);
            if(c.P(frontLower[0]).X>c.P(frontLower[frontLower.Length-1]).X)Array.Reverse(frontLower);
            if(c.P(baseFront[0]).X>c.P(baseFront[baseFront.Length-1]).X)Array.Reverse(baseFront);
            var sides=new int[2][];var rears=new int[2][];
            for(int side=0;side<2;side++) {
                int sign=side==0?-1:1;
                var se=boundary.Where(edge=>c.Edges[edge].Any(f=>!bset.Contains(f)&&c.Faces[f].Normal.X*sign>.8&&c.Faces[f].Normal.Y>-.1)).ToArray();
                int frontEndpoint=side==0?baseFront[0]:baseFront[baseFront.Length-1];
                se=BoundaryComponentAt(c,se,frontEndpoint);
                sides[side]=Simplify(c,Chain(c,se,false,"side["+sign+"]"),false);
                if(c.P(sides[side][0]).Z>c.P(sides[side][sides[side].Length-1]).Z)Array.Reverse(sides[side]);
                var sc=Components(c,f=>Omitted(f)&&f.Normal.X*sign>.8&&f.Normal.Y>.1&&f.Low>c.Top-c.Recognition)
                    .Where(g=>g.Any(f=>Adjacent(f,bset))).ToArray();
                if(sc.Length>1)throw new Rejected("Ambiguous lateral rear seed.");
                if(sc.Length==0)rears[side]=new[]{sides[side][0]};
                else {
                    var open=Boundary(c,sc[0]).Where(e=>c.Edges[e].Count==1).ToArray();
                    rears[side]=Simplify(c,Chain(c,open,false,"rear["+sign+"]"),false);
                    if(rears[side][0]!=sides[side][0])Array.Reverse(rears[side]);
                    if(rears[side][0]!=sides[side][0])throw new Rejected("Rear seed does not meet underside side boundary.");
                }
            }
            var clean=Simplify(c,rawLoop,true);
            double cleanupDistance=0;
            foreach(int vertex in rawLoop)if(!clean.Contains(vertex)) {
                double nearest=double.PositiveInfinity;var p=c.P(vertex);
                for(int i=0;i<clean.Length;i++) {
                    c.Check();
                    var a=c.P(clean[i]);var b=c.P(clean[(i+1)%clean.Length]);var d=b-a;double length=Dot(d,d);
                    if(length<=0)continue;double t=Math.Max(0,Math.Min(1,Dot(p-a,d)/length));
                    nearest=Math.Min(nearest,(p-a-d*t).Length);
                }
                cleanupDistance=Math.Max(cleanupDistance,nearest);
            }
            return new Extraction{Data=c,Broad=broad,BroadLoop=clean,FrontLower=frontLower,BroadFront=baseFront,SideChains=sides,RearChains=rears,Rims=rims,
                UndersideBoundary=c.Points(clean),UndersideInputTriangleIndices=c.Inputs(broad),FrontLowerBoundary=c.Points(frontLower),UndersideFrontBoundary=c.Points(baseFront),
                RimHighChains=rims.Select(r=>c.Points(r.High)).ToArray(),RimSourceLowChains=rims.Select(r=>c.Points(r.Low)).ToArray(),
                RimInputTriangleIndices=rims.Select(r=>c.Inputs(r.Faces)).ToArray(),RimSupportIndices=rims.Select(r=>r.SupportIndex).ToArray(),EndRearChains=rears.Select(c.Points).ToArray(),
                RawUndersideBoundaryEdges=boundary.Count,RawUndersideBoundary=c.Points(rawLoop),CleanToRawUndersideVertices=clean.Select(v=>Array.IndexOf(rawLoop,v)).ToArray(),
                MaximumCleanupDistance=cleanupDistance,Work=c.Work,Diagnostic="Source-edge-connected broad underside, open cap chains, forward and lateral boundary chains recognized without owner-coordinate predicates. Cleanup is tolerance-bounded recognition only, not an aperture or surface-error proof."};
        }

        internal static bool TryConstructDiagnostic(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate measuredOwner,IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,
            StructureProxySettings settings,CancellationToken token,out DiagnosticGeometry diagnostic,out string reason)
        {
            diagnostic=null;reason=null;
            if(!TryExtract(input,primary,measuredOwner,acceptedSupports,settings,token,out var extraction,out reason))return false;
            try {
                var c=extraction.Data;var domains=new List<StructureProxyInstancePrimitiveCandidate>();
                var allFaces=new List<int[]>();var allClaims=new List<int[]>();
                void Domain(string kind,List<int[]> faces,int[] claims)
                {
                    if(faces.Count==0)throw new Rejected("Empty diagnostic domain.");
                    var perFace=faces.Select(_=>(int[])claims.Clone()).ToList();
                    domains.Add(DiagnosticCandidate(c,kind,faces,perFace));allFaces.AddRange(faces);allClaims.AddRange(perFace);
                }
                Domain("underside",Triangulate(c,extraction.BroadLoop,new D(0,-1,0)),c.Inputs(extraction.Broad));
                foreach(var rim in extraction.Rims) {
                    var support=c.Supports.Single(s=>s.Index==rim.SupportIndex);
                    int[] low=MatchSupportTop(c,rim,support);var faces=new List<int[]>();
                    for(int i=0;i<rim.High.Length-1;i++) {
                        var ids=new[]{rim.High[i],rim.High[i+1],low[i+1],low[i]};
                        var n=Cross(c.P(ids[1])-c.P(ids[0]),c.P(ids[2])-c.P(ids[0]));
                        if(n.Y>0)n=n*(-1);
                        faces.AddRange(Triangulate(c,ids,n));
                    }
                    Domain("rim",faces,c.Inputs(rim.Faces));
                }
                diagnostic=new DiagnosticGeometry{Mesh=DiagnosticCandidate(c,"MeasuredProfileDiagnostic",allFaces,allClaims),
                    Domains=domains.ToArray(),Contours=extraction,Stage="underside-and-rims"};
                extraction.Work=c.Work;return true;
            } catch(Rejected ex){reason=ex.Message;return false;}
              catch(OperationCanceledException) when(token.IsCancellationRequested){reason="Cancelled.";return false;}
        }
        internal static bool TryConstructProfileDiagnostic(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate measuredOwner,IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,
            StructureProxySettings settings,CancellationToken token,out DiagnosticGeometry diagnostic,out string reason)
        {
            diagnostic=null;reason=null;
            if(!TryConstructDiagnostic(input,primary,measuredOwner,acceptedSupports,settings,token,out var lower,out reason))return false;
            try {
                var e=lower.Contours;var c=e.Data;int[] roof=RoofSupportedChain(c,e);
                var frontEdges=Enumerable.Range(0,roof.Length-1).Where(i=> {
                    var d=c.P(roof[i+1])-c.P(roof[i]);return Math.Abs(d.X)>Math.Abs(d.Z);
                }).ToArray();
                if(frontEdges.Length==0||frontEdges[0]==0||frontEdges[frontEdges.Length-1]==roof.Length-2||
                    frontEdges.Last()-frontEdges[0]+1!=frontEdges.Length)throw new Rejected("Roof front and end boundary runs are ambiguous.");
                int first=frontEdges[0],last=frontEdges.Last()+1;
                int[] roofFront=roof.Skip(first).Take(last-first+1).ToArray();
                var allFaces=new List<int[]>();var allClaims=new List<int[]>();var domains=new List<StructureProxyInstancePrimitiveCandidate>();
                void Append(StructureProxyInstancePrimitiveCandidate domain) {
                    domains.Add(domain);
                    for(int i=0;i<domain.Indices.Length;i+=3) {
                        allFaces.Add(new[]{c.Vertex(domain.Positions[domain.Indices[i]]),c.Vertex(domain.Positions[domain.Indices[i+1]]),c.Vertex(domain.Positions[domain.Indices[i+2]])});
                        allClaims.Add((int[])domain.TriangleInputTriangleIndices[i/3].Clone());
                    }
                }
                foreach(var domain in lower.Domains)Append(domain);
                var loftClaims=new List<int>();
                void Loft(string name,IEnumerable<int> supplied,D normal,int[] claims) {
                    var loop=new List<int>();foreach(int v in supplied)if(loop.Count==0||loop[loop.Count-1]!=v)loop.Add(v);
                    if(loop.Count>1&&loop[0]==loop[loop.Count-1])loop.RemoveAt(loop.Count-1);
                    var triangles=Triangulate(c,loop.ToArray(),normal);
                    Append(DiagnosticCandidate(c,name,triangles,triangles.Select(_=>(int[])claims.Clone()).ToList()));
                }
                double baseLow=e.Broad.Min(f=>c.Faces[f].Low),frontLow=e.FrontLower.Min(v=>c.P(v).Y),frontHigh=e.FrontLower.Max(v=>c.P(v).Y);
                double roofHigh=roof.Max(v=>c.P(v).Y);
                var excluded=new HashSet<int>(lower.Mesh.InputTriangleIndices);excluded.UnionWith(c.Represented);
                int[] Claims(string kind,int[] loop) {
                    var points=loop.Select(c.P).ToArray();var min=new D(points.Min(p=>p.X),points.Min(p=>p.Y),points.Min(p=>p.Z));
                    var max=new D(points.Max(p=>p.X),points.Max(p=>p.Y),points.Max(p=>p.Z));var selected=new List<int>();
                    for(int f=0;f<c.Faces.Count;f++) {
                        c.Check();var face=c.Faces[f];var n=face.Normal;double horizontal=n.X*n.X+n.Z*n.Z;
                        if(excluded.Contains(face.Input)||Math.Abs(n.Y)>=.99||horizontal<=1e-12||face.Low<baseLow-c.Tolerance||face.High>roofHigh+c.Tolerance)continue;
                        bool forward=n.Z>Math.Abs(n.X),left=-n.X>Math.Abs(n.Z),right=n.X>Math.Abs(n.Z);
                        bool bevel=face.High<=frontHigh+c.Tolerance;
                        if(!(kind=="bevel"?forward&&bevel:kind=="front"?forward&&!bevel:kind=="left"?left:right))continue;
                        // A physical end is a bounded band beside that measured end loop,
                        // not every same-owner face with a lateral normal.
                        if(face.V.Any(v=> {var p=c.P(v);return p.X<min.X-c.Limit||p.X>max.X+c.Limit||p.Z<min.Z-c.Limit||p.Z>max.Z+c.Limit;}))continue;
                        selected.Add(f);
                    }
                    if(selected.Count==0)throw new Rejected("No bounded physical source domain for diagnostic "+kind+" loft.");
                    loftClaims.AddRange(selected);return c.Inputs(selected);
                }
                if(!e.BroadFront.SequenceEqual(e.FrontLower)) {
                    var loop=e.BroadFront.Concat(e.FrontLower.Reverse()).ToArray();
                    Loft("bevel",loop,new D(0,-1,1),Claims("bevel",loop));
                }
                var frontLoop=e.FrontLower.Concat(roofFront.Reverse()).ToArray();
                Loft("front",frontLoop,new D(0,0,1),Claims("front",frontLoop));
                for(int side=0;side<2;side++) {
                    int sign=side==0?-1:1;var roofSide=side==0?roof.Take(first+1).Reverse():roof.Skip(last);
                    int lowerFront=side==0?e.FrontLower[0]:e.FrontLower[e.FrontLower.Length-1];
                    var loop=e.RearChains[side].Reverse().Concat(e.SideChains[side].Skip(1)).Concat(new[]{lowerFront}).Concat(roofSide).ToArray();
                    string kind=side==0?"left":"right";Loft(kind,loop,new D(sign,0,0),Claims(kind,loop));
                }
                ValidateLoftSourceAnchors(c,loftClaims,e.BroadFront,e.FrontLower,roof);
                diagnostic=new DiagnosticGeometry{Mesh=DiagnosticCandidate(c,"MeasuredProfileDiagnostic",allFaces,allClaims),
                    Domains=domains.ToArray(),Contours=e,Stage="profile-shell",RoofSupportedBoundary=c.Points(roof),PrimarySeams=PrimarySourceSeams(c,e,roof)};
                e.Work=c.Work;return true;
            } catch(Rejected ex){reason=ex.Message;return false;}
              catch(OperationCanceledException) when(token.IsCancellationRequested){reason="Cancelled.";return false;}
        }
        static Vector3[][] PrimarySourceSeams(Context c,Extraction extraction,int[] roof)
        {
            var seams=new List<Vector3[]>();var seen=new HashSet<long>();
            void Add(int a,int b){if(a!=b&&seen.Add(Key(a,b)))seams.Add(new[]{c.Vertices[a].Capture,c.Vertices[b].Capture});}
            for(int i=1;i<roof.Length;i++)Add(roof[i-1],roof[i]);
            var primarySources=new HashSet<int>();
            for(int p=0;p<c.Primary.Patches.Length;p++)if(c.Primary.Patches[p].OutputTriangles>0) {
                c.Check();var owners=c.Primary.PersistentEvidence.PatchOwnerIds[p];
                if(owners!=null&&owners.Contains(c.Owner.OwnerId))primarySources.UnionWith(c.Primary.PersistentEvidence.PatchSourceTriangleIds[p]);
            }
            var broad=new HashSet<int>(extraction.Broad);
            foreach(long edge in Boundary(c,extraction.Broad)) {
                c.Check();
                if(c.Edges[edge].Any(f=>!broad.Contains(f)&&primarySources.Contains(c.Input.SourceTriangleIds[c.Faces[f].Input])))Add(A(edge),B(edge));
            }
            return seams.ToArray();
        }
        static void ValidateLoftSourceAnchors(Context c,List<int> sourceFaces,params int[][] chains)
        {
            var anchors=new HashSet<long>();
            foreach(var chain in chains)for(int i=1;i<chain.Length;i++) {
                var a=c.P(chain[i-1]);var d=c.P(chain[i])-a;double squared=Dot(d,d);if(squared<=0)continue;
                foreach(long edge in c.Edges.Keys) {
                    c.Check();var p=c.P(A(edge));var q=c.P(B(edge));double u=Dot(p-a,d)/squared,v=Dot(q-a,d)/squared;
                    double t=c.Tolerance/Math.Sqrt(squared);
                    if(u>=-t&&u<=1+t&&v>=-t&&v<=1+t&&(p-a-d*u).Length<=c.Tolerance&&(q-a-d*v).Length<=c.Tolerance)anchors.Add(edge);
                }
            }
            var selected=new HashSet<int>(sourceFaces);var inputClaims=new HashSet<int>(selected.Select(f=>c.Faces[f].Input));
            foreach(var component in Components(c,f=>inputClaims.Contains(f.Input)))
                if(!Boundary(c,component).Any(anchors.Contains))throw new Rejected("Unanchored source component in bounded profile bands.");
        }
        static int[] RoofSupportedChain(Context c,Extraction extraction)
        {
            var primary=c.Primary;
            if(primary.Indices.Length%3!=0||primary.TrianglePatchIds.Length!=primary.Indices.Length/3)
                throw new Rejected("Invalid PRIMARY triangle attribution shape.");
            double minimum=extraction.Broad.Max(f=>c.Faces[f].High);var matches=new List<int>();
            var sourceByPatch=new Dictionary<int,int[]>();
            for(int patch=0;patch<primary.Patches.Length;patch++) {
                c.Check();var owners=primary.PersistentEvidence.PatchOwnerIds[patch];
                if(owners==null||owners.Length!=1||owners[0]!=c.Owner.OwnerId||primary.Patches[patch].OutputTriangles==0)continue;
                var claims=new HashSet<int>(primary.PersistentEvidence.PatchSourceTriangleIds[patch]);
                var faces=Enumerable.Range(0,c.Faces.Count).Where(i=>claims.Contains(c.Input.SourceTriangleIds[c.Faces[i].Input])).ToArray();
                if(faces.Length!=claims.Count||faces.Length==0||faces.Any(f=>c.Faces[f].Normal.Y<.95||c.Faces[f].Low<=minimum))continue;
                matches.Add(patch);sourceByPatch.Add(patch,faces);
            }
            if(matches.Count!=1)throw new Rejected("Immutable upper roof patch is missing or ambiguous.");
            int roofPatch=matches[0];var roofSources=new HashSet<int>(sourceByPatch[roofPatch]);
            var sourceBoundary=Boundary(c,roofSources);Chain(c,sourceBoundary,true,"roofSource");
            var counts=new Dictionary<long,int>();int triangles=0;var totalNormal=new D();
            for(int t=0;t<primary.Indices.Length/3;t++)if(primary.TrianglePatchIds[t]==primary.Patches[roofPatch].Id) {
                c.Check();var ids=new int[3];
                for(int k=0;k<3;k++) {
                    int index=primary.Indices[t*3+k];if(index<0||index>=primary.Positions.Length)throw new Rejected("Invalid PRIMARY roof vertex.");
                    ids[k]=c.Vertex(primary.Positions[index],true);
                }
                var normal=Cross(c.P(ids[1])-c.P(ids[0]),c.P(ids[2])-c.P(ids[0]))*c.Orientation;
                if(normal.Length==0)throw new Rejected("PRIMARY roof contains a degenerate triangle.");
                totalNormal+=normal;
                for(int k=0;k<3;k++){long edge=Key(ids[k],ids[(k+1)%3]);counts.TryGetValue(edge,out int count);counts[edge]=count+1;}
                triangles++;
            }
            // A retained roof patch may include thin nonhorizontal boundary slivers.
            // Its complete immutable incidence is authoritative; use patch orientation,
            // never discard individual PRIMARY triangles by their normal.
            if(totalNormal.Length==0||totalNormal.Y/totalNormal.Length<.95)throw new Rejected("PRIMARY roof patch orientation is inconsistent with source.");
            if(triangles!=primary.Patches[roofPatch].OutputTriangles||counts.Any(x=>x.Value>2))throw new Rejected("Invalid PRIMARY roof incidence.");
            var outer=counts.Where(x=>x.Value==1).Select(x=>x.Key).ToArray();Chain(c,outer,true,"roofPrimary");
            var supported=new List<long>();
            foreach(long edge in outer) {
                var a=c.P(A(edge));var d=c.P(B(edge))-a;double length=Dot(d,d);if(length<=0)throw new Rejected("Zero PRIMARY roof edge.");
                var intervals=new List<(double Low,double High,bool Supported)>();
                foreach(long sourceEdge in sourceBoundary) {
                    c.Check();var p=c.P(A(sourceEdge));var q=c.P(B(sourceEdge));
                    double u=Dot(p-a,d)/length,v=Dot(q-a,d)/length;
                    if((p-a-d*u).Length>c.Tolerance||(q-a-d*v).Length>c.Tolerance)continue;
                    double low=Math.Max(0,Math.Min(u,v)),high=Math.Min(1,Math.Max(u,v));if(high<=low)continue;
                    var neighbors=c.Edges[sourceEdge].Where(f=>!roofSources.Contains(f)).ToArray();
                    if(neighbors.Any(f=>c.Represented.Contains(c.Faces[f].Input)))throw new Rejected("A roof seam already has another retained source domain.");
                    intervals.Add((low,high,neighbors.Length>0));
                }
                if(intervals.Count==0)throw new Rejected("PRIMARY roof edge has no measured source-boundary coverage.");
                double covered=0,tolerance=c.Tolerance/Math.Sqrt(length);bool state=intervals[0].Supported;
                foreach(var interval in intervals.OrderBy(x=>x.Low)) {
                    if(interval.Supported!=state||interval.Low>covered+tolerance)throw new Rejected("Roof boundary support incidence is mixed or incomplete.");
                    covered=Math.Max(covered,interval.High);
                }
                if(covered<1-tolerance)throw new Rejected("PRIMARY roof boundary is not fully covered by source edges.");
                if(state)supported.Add(edge);
            }
            int[] chain=Chain(c,supported,false,"roofSupported");
            if(c.P(chain[0]).X>c.P(chain[chain.Length-1]).X)Array.Reverse(chain);
            return chain;
        }
        static List<int[]> Triangulate(Context c,int[] loop,D normal)
        {
            c.Check();var local=loop.Select(v=>c.P(v).Float).ToArray();
            if(!StructureProxySimpleDomain.TryTriangulateLoop(local,normal.Float,
                c.Settings.MaxPlaneComparisons-c.Work,c.Token,out int[] triangles,out int work,out string reason))
                throw new Rejected("Diagnostic contour triangulation rejected: "+reason);
            c.Check(work);var result=new List<int[]>();
            double[] authored=new double[3];authored[c.L]=normal.X;authored[c.U]=normal.Y;authored[c.Z]=normal.Z*c.Sign;
            var captureNormal=new D(c.Inv[0,0]*authored[0]+c.Inv[1,0]*authored[1]+c.Inv[2,0]*authored[2],
                c.Inv[0,1]*authored[0]+c.Inv[1,1]*authored[1]+c.Inv[2,1]*authored[2],
                c.Inv[0,2]*authored[0]+c.Inv[1,2]*authored[1]+c.Inv[2,2]*authored[2]);
            if(!Finite(captureNormal.Length)||captureNormal.Length<=0)throw new Rejected("Invalid transformed diagnostic normal.");
            captureNormal=captureNormal*(1/captureNormal.Length);
            for(int i=0;i<triangles.Length;i+=3) {
                int a=loop[triangles[i]],b=loop[triangles[i+1]],d=loop[triangles[i+2]];
                // Capture reverses winding for reflected local frames, just as source capture does.
                var face=c.Orientation<0?new[]{a,d,b}:new[]{a,b,d};
                ValidateCaptureFacing(c,face,captureNormal);result.Add(face);
            }
            return result;
        }
        static void ValidateCaptureFacing(Context c,int[] face,D expected)
        {
            for(int corner=0;corner<3;corner++) {
                c.Check();var a=c.Vertices[face[corner]].Capture;var b=c.Vertices[face[(corner+1)%3]].Capture;var d=c.Vertices[face[(corner+2)%3]].Capture;
                var runtime=Vector3.Cross(b-a,d-a);var u=new D(b)-new D(a);var v=new D(d)-new D(a);
                double products=(Math.Abs(u.Y*v.Z)+Math.Abs(u.Z*v.Y))*Math.Abs(expected.X)+
                    (Math.Abs(u.Z*v.X)+Math.Abs(u.X*v.Z))*Math.Abs(expected.Y)+
                    (Math.Abs(u.X*v.Y)+Math.Abs(u.Y*v.X))*Math.Abs(expected.Z);
                // Check every cyclic anchor. Reordering or rewinding an ambiguous float
                // triangle is not a proof of the intended captured orientation.
                double reserve=products*1e-6;
                if(!Finite(runtime.x)||!Finite(runtime.y)||!Finite(runtime.z)||runtime.normalized.sqrMagnitude<.99f||
                    Dot(new D(runtime),expected)<=reserve||Dot(Cross(u,v),expected)<=reserve)
                    throw new Rejected("Diagnostic capture triangle has unstable or reversed intended facing.");
            }
        }
        static int[] MatchSupportTop(Context c,Rim rim,Support support)
        {
            var mesh=support.Original;var vertices=new HashSet<int>();var caps=new List<int>();
            var edgeCounts=new Dictionary<long,int>();
            for(int i=0;i<mesh.Indices.Length;i+=3) {
                c.Check();var ids=new int[3];
                for(int j=0;j<3;j++) {
                    int index=mesh.Indices[i+j];if(index<0||index>=mesh.Positions.Length)throw new Rejected("Invalid support vertex index.");
                    ids[j]=c.Vertex(mesh.Positions[index]);
                }
                var cross=Cross(c.P(ids[1])-c.P(ids[0]),c.P(ids[2])-c.P(ids[0]))*c.Orientation;
                if(cross.Length==0||cross.Y/cross.Length<.99||ids.Any(v=>Math.Abs(c.P(v).Y-support.Max.Y)>c.Tolerance))continue;
                caps.Add(i/3);foreach(int id in ids)vertices.Add(id);
                for(int j=0;j<3;j++){long edge=Key(ids[j],ids[(j+1)%3]);edgeCounts.TryGetValue(edge,out int count);edgeCounts[edge]=count+1;}
            }
            if(caps.Count!=2||vertices.Count!=4||edgeCounts.Count(e=>e.Value==1)!=4||edgeCounts.Any(e=>e.Value>2))
                throw new Rejected("Support top is not one explicit four-corner generated cap.");
            var low=(int[])rim.Low.Clone();
            double PairCost(int[] a,int[] b)=>a.Select((v,i)=>{var d=c.P(v)-c.P(b[i]);return Dot(d,d);}).Sum();
            var reversed=low.Reverse().ToArray();double direct=PairCost(rim.High,low),reverse=PairCost(rim.High,reversed);
            if(Math.Abs(direct-reverse)<=c.Tolerance*c.Tolerance)throw new Rejected("Ambiguous high-to-low rim chain direction.");
            if(reverse<direct)low=reversed;
            var corners=vertices.OrderBy(v=>v).ToArray();var mapping=new int[4];var used=new HashSet<int>();
            for(int i=0;i<4;i++) {
                c.Check();var ordered=corners.Select(v=>new{Id=v,Distance=(c.P(v)-c.P(low[i])).Length}).OrderBy(p=>p.Distance).ToArray();
                if(ordered[0].Distance>c.Limit||ordered[1].Distance-ordered[0].Distance<=c.Tolerance||!used.Add(ordered[0].Id))
                    throw new Rejected("Ambiguous or unsupported source-rim to support-cap corner match.");
                mapping[i]=ordered[0].Id;
            }
            for(int i=0;i<3;i++)if(!edgeCounts.TryGetValue(Key(mapping[i],mapping[i+1]),out int count)||count!=1)
                throw new Rejected("Matched support corners do not preserve the open rim chain.");
            support.CapFaces=caps.ToArray();support.TopVertices=mapping;return mapping;
        }
        static StructureProxyInstancePrimitiveCandidate DiagnosticCandidate(Context c,string kind,List<int[]> faces,List<int[]> claims)
        {
            var mapping=new Dictionary<int,int>();var positions=new List<Vector3>();var indices=new List<int>();
            foreach(var face in faces)foreach(int id in face) {
                c.Check();if(!mapping.TryGetValue(id,out int index)){index=positions.Count;mapping.Add(id,index);positions.Add(c.Vertices[id].Capture);}
                indices.Add(index);
            }
            var normals=new Vector3[positions.Count];
            for(int i=0;i<indices.Count;i+=3) {
                var a=positions[indices[i]];var b=positions[indices[i+1]];var d=positions[indices[i+2]];
                var cross=Vector3.Cross(b-a,d-a);var n=cross.normalized;
                if(!Finite(cross.x)||!Finite(cross.y)||!Finite(cross.z)||!Finite(n.sqrMagnitude)||n.sqrMagnitude<.99f)
                    throw new Rejected("Diagnostic output has a float-unstable triangle normal.");
                for(int j=0;j<3;j++)normals[indices[i+j]]+=cross;
            }
            for(int i=0;i<normals.Length;i++) {
                normals[i]=normals[i].normalized;
                if(!Finite(normals[i].sqrMagnitude)||normals[i].sqrMagnitude<.99f)throw new Rejected("Diagnostic vertex normal is unstable.");
            }
            int[] inputs=claims.SelectMany(x=>x).Distinct().OrderBy(x=>x).ToArray();
            return new StructureProxyInstancePrimitiveCandidate{OwnerId=c.Owner.OwnerId,Kind=kind,StructuralRole="DiagnosticOnly",
                Positions=positions.ToArray(),Indices=indices.ToArray(),Normals=normals,InputTriangleIndices=inputs,
                SourceTriangleIds=inputs.Select(i=>c.Input.SourceTriangleIds[i]).ToArray(),TriangleInputTriangleIndices=claims.Select(x=>(int[])x.Clone()).ToArray(),
                HasContinuousSurfaceErrorBound=false};
        }

        internal static bool TryBuild(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate measuredOwner,IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,
            StructureProxySettings settings,CancellationToken token,out Proposal proposal,out string reason)
        {
            proposal=null;reason=null;
            if(!TryBuildProtectedJointDiagnostic(input,primary,measuredOwner,acceptedSupports,settings,token,out var diagnostic,out reason))return false;
            try {
                token.ThrowIfCancellationRequested();var joint=diagnostic.Joint;var proof=joint.Proof;var geometry=diagnostic.Geometry;
                if(!diagnostic.Apertures.Passed||!proof.Passed||!joint.PrimaryContacts.Passed||!joint.SupportContacts.Passed)
                    throw new Rejected("Incomplete measured profile acceptance proof.");
                float captureLimit=ProofFloatLower(proof.CaptureErrorLimit);
                float Bound(DomainCertificate certificate) {
                    if(!certificate.Passed)throw new Rejected("Uncertified measured profile source domain.");
                    float bound=ProofFloatUpper(Math.Max(certificate.CaptureForwardUpperBound,certificate.CaptureReverseUpperBound));
                    if(bound>captureLimit)throw new Rejected("Outward-rounded certificate exceeds its capture error limit.");return bound;
                }
                void Accept(StructureProxyInstancePrimitiveCandidate candidate,float bound) {
                    candidate.ContinuousSurfaceErrorUpperBound=bound;candidate.SampledCaptureSurfaceErrorUpperBound=bound;
                    candidate.HasContinuousSurfaceErrorBound=true;
                }
                float profileBound=0,allCertifiedBound=0;
                for(int i=0;i<geometry.Domains.Length;i++) {
                    float bound=Bound(proof.Domains[i]);Accept(geometry.Domains[i],bound);
                    geometry.Domains[i].StructuralRole="MeasuredProfileDomain";profileBound=Math.Max(profileBound,bound);
                }
                allCertifiedBound=profileBound;
                foreach(var certificate in joint.SupportCertificates) {
                    var support=joint.Supports[certificate.DomainIndex];
                    if(ReferenceEquals(support,acceptedSupports[certificate.DomainIndex]))
                        throw new Rejected("A modified support certificate must not mutate an accepted support.");
                    float bound=Bound(certificate);Accept(support,bound);allCertifiedBound=Math.Max(allCertifiedBound,bound);
                }
                Accept(geometry.Mesh,profileBound);geometry.Mesh.Kind="MeasuredConnectedProfile";geometry.Mesh.StructuralRole="MeasuredProfileShell";
                var slab=measuredOwner.MeasuredParts.Single(p=>p.IsMeasuredSlab);
                geometry.Mesh.MeasuredLocalToCapture=slab.MeasuredLocalToCapture;geometry.Mesh.MeasuredLocalErrorLimit=slab.MeasuredLocalErrorLimit;
                geometry.Mesh.MeasuredUpAxis=slab.MeasuredUpAxis;geometry.Mesh.MeasuredDepthAxis=slab.MeasuredDepthAxis;geometry.Mesh.MeasuredDepthSign=slab.MeasuredDepthSign;
                int roofEdges=geometry.RoofSupportedBoundary.Length-1;
                var evidence=new Proof{MaximumSeamGap=ProofFloatUpper(diagnostic.MaximumSeamGap),ContinuousErrorUpperBound=allCertifiedBound,
                    LocalErrorLimit=(float)proof.LocalErrorLimit,CaptureErrorLimit=captureLimit,Work=diagnostic.Work,
                    RoofSeamEdges=roofEdges,DoorwaySeamEdges=geometry.PrimarySeams.Length-roofEdges,
                    Diagnostic="Own-domain local/capture bidirectional interval bounds, exact source-derived projected holes and planar source-clear sections, " +
                        "and exact retained-geometry contacts passed. Generated contact corrections have an explicit maximum gap; rear openings and unchanged legacy lower support caps remain."};
                token.ThrowIfCancellationRequested();
                proposal=new Proposal{Profile=geometry.Mesh,Domains=geometry.Domains,Supports=joint.Supports,
                    OriginalSupportPartIndices=joint.OriginalSupportPartIndices,Omissions=joint.Omissions,Evidence=evidence,AllowedSeams=joint.AllowedPrimarySeams};
                return true;
            } catch(Rejected ex){reason=ex.Message;return false;}
              catch(OperationCanceledException) when(token.IsCancellationRequested){reason="Cancelled before atomic profile publication.";return false;}
        }
        static float ProofFloatUpper(double value)
        {
            if(!Finite(value)||value<0)throw new Rejected("Nonfinite or negative accepted proof bound.");
            float result=(float)value;if(!Finite(result))throw new Rejected("Accepted proof bound is not representable.");
            if((double)result<value)result=NextFloat(result,1);return result;
        }
        static float ProofFloatLower(double value)
        {
            if(!Finite(value)||value<=0)throw new Rejected("Invalid accepted proof limit.");
            float result=(float)value;if(!Finite(result))throw new Rejected("Accepted proof limit is not representable.");
            if((double)result>value)result=NextFloat(result,-1);
            if(result<=0)throw new Rejected("Accepted proof limit rounds to zero.");return result;
        }
        internal static bool ValidateAdditionalGeometry(Proposal proposal,IReadOnlyList<Vector3> positions,IReadOnlyList<int> indices,
            CancellationToken token,out string reason)
        {
            reason=null;
            if(proposal?.Profile?.Positions==null||proposal.Profile.Indices==null||proposal.AllowedSeams==null||positions==null||indices==null)
            {reason="Missing exact retained-geometry proof inputs.";return false;}
            if(indices.Count==0)return !token.IsCancellationRequested;
            var seams=new List<StructureProxyProfileIntersections.SeamSegment>();
            foreach(var segment in proposal.AllowedSeams) {
                if(segment==null||segment.Length!=2){reason="Invalid source-derived seam segment.";return false;}
                seams.Add(new StructureProxyProfileIntersections.SeamSegment(segment[0],segment[1]));
            }
            var proof=StructureProxyProfileIntersections.Certify(proposal.Profile.Positions,proposal.Profile.Indices,
                positions.ToArray(),indices.ToArray(),seams.ToArray(),1000000,token);
            reason=proof.Reason;return proof.Passed;
        }
    }
}
