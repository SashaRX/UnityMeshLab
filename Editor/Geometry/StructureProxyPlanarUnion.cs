using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Build a fresh plane from the occupied union of projected source triangles.
    /// The sweep includes every source-edge intersection, unions intervals before triangulation,
    /// and never substitutes a hull, bounding rectangle, or raw source triangles. All work is
    /// private until geometry, topology, numerical bounds and the requested aperture policy pass.</summary>
    internal static partial class StructureProxyPlanarUnion
    {
        internal sealed class Evidence
        {
            internal int BoundaryVertices, FilledHoles, RemovedComponents;
            internal string RejectionStage;
            internal float SweepRotationDegrees;
            internal long WorkComparisons;
            internal float[] EnclosedHoleAreas = Array.Empty<float>();
            internal float[] OriginalEnclosedHoleAreas = Array.Empty<float>();
            internal Vector3[][] OriginalBoundaryLoops = Array.Empty<Vector3[]>();
            internal float ErrorBound, SupportedSurfaceErrorBound, MeasuredSampleError;
            internal double FilledProjectedArea, RemovedProjectedArea, SourceProjectedArea, OutputProjectedArea;
            internal int BoundedBoundaryVerticesRemoved;
            internal float BoundaryDisplacementBound;
            internal double BoundaryProjectedAreaChange;
            internal bool HasPolicySurfaceErrorBound;
            internal float PolicySurfaceErrorBound, MeasuredPolicySampleError;
            internal string SourceDiagnosticScope, PolicyReferenceScope;
            internal bool Bounded, HasGlobalSurfaceErrorBound;
        }
        struct P
        {
            internal double X, Y;
            internal P(double x, double y) { X = x; Y = y; }
        }
        struct D
        {
            internal double X, Y, Z;
            internal D(double x, double y, double z) { X = x; Y = y; Z = z; }
            internal D(Vector3 v) { X = v.x; Y = v.y; Z = v.z; }
            public static D operator +(D a, D b) => new D(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
            public static D operator -(D a, D b) => new D(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            public static D operator *(D a, double b) => new D(a.X*b,a.Y*b,a.Z*b);
        }
        struct Segment { internal P A, B; }
        struct Interval { internal int Low, High; internal double L, H; }
        sealed class Slab { internal double X0, X1; internal int Low, High; }
        struct DirectedEdge { internal int A, B, Count; }
        sealed class Cap
        {
            internal readonly List<P> Points = new List<P>();
            internal readonly List<int> Indices = new List<int>();
        }
        sealed class Rejected : Exception { internal int Line; internal Rejected([System.Runtime.CompilerServices.CallerLineNumber] int line=0) { Line=line; } }
        sealed class Work
        {
            internal long Used;
            internal int Limit;
            internal CancellationToken Token;
            internal void Check()
            {
                if ((++Used & 255) == 0) Token.ThrowIfCancellationRequested();
                if (Used > Limit) throw new Rejected();
            }
        }
        sealed class Frame
        {
            internal D Origin, U, V, N, PolicyU, PolicyV;
            internal double SweepCos, SweepSin;
            internal double Low = double.PositiveInfinity, High = double.NegativeInfinity;
            internal double Extent = 1, Residual, Epsilon, MinimumNormalAlignment;
            internal P Project(Vector3 point)
            {
                var d = new D(point)-Origin; double u = Dot(d,U), v = Dot(d,V), h = Dot(d,N);
                Low = Math.Min(Low,h); High = Math.Max(High,h);
                Residual = Math.Max(Residual,Length(d-(U*u+V*v+N*h)));
                // A retry must not reduce the minimum feature-separation guard merely by
                // rotating its coordinates. Retain at least the original frame's scale.
                double policyExtent=Math.Max(Math.Abs(Dot(d,PolicyU)),Math.Abs(Dot(d,PolicyV)));
                Extent = Math.Max(Extent,Math.Max(policyExtent,Math.Max(Math.Abs(u),Math.Abs(v))));
                return new P(u,v);
            }
            internal D World(P p) => Origin+U*p.X+V*p.Y+N*((Low+High)*.5);
        }

        internal static bool TryEmit(StructureProxyBuilder.Patch patch, StructureProxySettings settings,
            StructureProxyGridMesher.Output output, CancellationToken token, out Evidence evidence,
            bool enableBoundedBoundaryCleanup=false,float maximumBoundedBoundarySurfaceError=.055f)
        {
            token.ThrowIfCancellationRequested(); evidence = new Evidence();
            if(enableBoundedBoundaryCleanup&&(!Finite(maximumBoundedBoundarySurfaceError)||maximumBoundedBoundarySurfaceError<0)){evidence.RejectionStage="boundary settings";return false;}
            if (patch.Faces.Count == 0 || patch.Faces.Count > 4096 || settings.ExtrusionDepth != 0) return false;
            var work = new Work { Limit = settings.MaxPlaneComparisons, Token = token };
            // Distinct source events can be nearly coincident in one sweep direction without
            // a narrow geometric feature. Retry only numerical failures in fixed universal
            // directions, never change the fitted plane or replenish the total work budget.
            foreach (double degrees in new[] { 0.0, 23.0, 45.0 })
            {
                token.ThrowIfCancellationRequested();
                bool accepted=TryEmitBasis(patch,settings,output,work,degrees,out evidence,enableBoundedBoundaryCleanup,maximumBoundedBoundarySurfaceError);
                evidence.WorkComparisons=work.Used;
                if(accepted)return true;
                if(work.Used>work.Limit||!NumericalFailure(evidence.RejectionStage))return false;
            }
            return false;
        }
        static bool NumericalFailure(string stage)
        {
            if(stage==null)return false;
            int separator=stage.IndexOf(':');if(separator>=0)stage=stage.Substring(0,separator);
            return stage=="events"||stage=="union"||stage=="triangulation"||stage=="boundary"||
                stage=="float geometry"||stage=="sampling";
        }
        static bool TryEmitBasis(StructureProxyBuilder.Patch patch, StructureProxySettings settings,
            StructureProxyGridMesher.Output output, Work work, double degrees, out Evidence evidence,
            bool enableBoundedBoundaryCleanup,float maximumBoundedBoundarySurfaceError)
        {
            evidence=new Evidence { SweepRotationDegrees=(float)degrees };
            try
            {
                var frame = MakeFrame(patch,settings,degrees);
                evidence.RejectionStage="projection";
                var segments = ReadSegments(patch,frame,work);
                frame.Epsilon = frame.Extent * 1e-10;
                evidence.RejectionStage="events";
                var events = Events(segments,frame.Epsilon,work);
                evidence.RejectionStage="union";
                var slabs = UnionSlabs(segments,events,frame.Epsilon,work);
                evidence.RejectionStage="triangulation";
                var sourceCap = Triangulate(slabs,segments,frame.Epsilon,work);
                evidence.RejectionStage="boundary";
                sourceCap=Conform(sourceCap,work);
                var sourceLoops = Boundary(sourceCap,frame.Epsilon,work);
                var proof = new Evidence { SweepRotationDegrees=(float)degrees };
                var sourceHoles = new List<float>();
                foreach (var loop in sourceLoops) { double area=Area(loop,sourceCap.Points); proof.SourceProjectedArea+=area; if(area<0) sourceHoles.Add((float)-area); }
                proof.OriginalEnclosedHoleAreas=sourceHoles.ToArray();
                proof.OriginalBoundaryLoops=WorldLoops(sourceLoops,sourceCap.Points,frame);
                evidence.RejectionStage="policy";
                var finalCap = ApplyPolicy(sourceCap,sourceLoops,settings,frame,proof,work);
                finalCap=Conform(finalCap,work);
                var finalLoops = Boundary(finalCap,frame.Epsilon,work);
                var slabCap=finalCap;
                var slabLoops=finalLoops;
                PolicyReference policyReference=enableBoundedBoundaryCleanup&&proof.FilledHoles>0&&proof.RemovedComponents==0
                    ?FreezePolicyReference(slabCap,sourceCap,sourceLoops,patch,frame,work):null;
                if(enableBoundedBoundaryCleanup&&proof.RemovedComponents==0)
                    finalCap=BoundedBoundaryCleanupAgainstReference(finalCap,finalLoops,settings,frame,work,proof,maximumBoundedBoundarySurfaceError,policyReference);
                if(proof.BoundedBoundaryVerticesRemoved>0){
                    finalLoops=Boundary(finalCap,frame.Epsilon,work);
                    finalCap=RemoveCertifiedInteriorVertices(finalCap,finalLoops,settings,frame,work);
                    finalCap=PreferValidatedStrictCapAgainstReference(slabCap,slabLoops,finalCap,patch,settings,frame,work,proof,maximumBoundedBoundarySurfaceError,policyReference);
                }else if(policyReference!=null){
                    // A filled footprint may freeze every boundary edit while its interior
                    // still admits exact retopology. This changes no policy boundary or area.
                    finalCap=RemoveCertifiedInteriorVertices(finalCap,finalLoops,settings,frame,work);
                    finalCap=PreferValidatedStrictCapAgainstReference(slabCap,slabLoops,finalCap,patch,settings,frame,work,proof,maximumBoundedBoundarySurfaceError,policyReference);
                }else finalCap=SimplifyCaps(finalCap,finalLoops,frame.Epsilon,work,frame);
                finalLoops=Boundary(finalCap,frame.Epsilon,work);
                var positions = WorldPoints(finalCap,frame,out double rounding);
                evidence.RejectionStage="float geometry";
                if(!ValidateWorld(finalCap,positions,frame,work))
                {
                    // Ear clipping is optional. Float conversion can collapse an otherwise
                    // valid double-precision ear while the conforming union slabs remain
                    // representable. Retry ONLY that geometric optimization failure, using
                    // the same fresh source-union cap after the identical aperture policy.
                    // Cancellation and work exhaustion still propagate to the outer reject.
                    if(ReferenceEquals(finalCap,slabCap))return false;
                    finalCap=slabCap;
                    proof.BoundedBoundaryVerticesRemoved=0;proof.BoundaryDisplacementBound=0;proof.BoundaryProjectedAreaChange=0;
                    finalLoops=Boundary(finalCap,frame.Epsilon,work);
                    positions=WorldPoints(finalCap,frame,out rounding);
                    if(!ValidateWorld(finalCap,positions,frame,work))return false;
                }
                var holes = new List<float>();
                foreach (var loop in finalLoops) { proof.BoundaryVertices+=loop.Count; double area=Area(loop,finalCap.Points); proof.OutputProjectedArea+=area; if(area<0) holes.Add((float)-area); }
                proof.EnclosedHoleAreas=holes.ToArray();
                evidence.RejectionStage="area";
                double expectedArea=proof.SourceProjectedArea+proof.FilledProjectedArea-proof.RemovedProjectedArea+proof.BoundaryProjectedAreaChange;
                if(Math.Abs(expectedArea-proof.OutputProjectedArea)>Math.Max(frame.Epsilon*frame.Epsilon*64,Math.Abs(expectedArea)*1e-8))return false;
                // Orthogonal projection covers the complete source union. At any projected
                // point, every source sheet has height in [Low,High], and at least one sheet
                // exists. Midrange flattening therefore bounds both continuous directions.
                // Basis round-trip residual is bounded on each source triangle by its vertices;
                // emitted float rounding is bounded on every new triangle in the same way.
                evidence.RejectionStage="surface bound";
                double numerical = frame.Epsilon * 16 + frame.Residual + rounding;
                double bound = policyReference==null?(frame.High-frame.Low)*.5+numerical+proof.BoundaryDisplacementBound:policyReference.SourceSupportedBound;
                if (!Finite(bound)) return false;
                proof.ErrorBound=proof.SupportedSurfaceErrorBound=RoundUp(bound);
                proof.Bounded=bound>0;
                proof.HasGlobalSurfaceErrorBound=proof.FilledHoles==0 && proof.RemovedComponents==0;
                double limit=Math.Min(settings.PlaneDistanceTolerance,settings.ContourTolerance);
                if(proof.BoundedBoundaryVerticesRemoved>0&&policyReference==null)limit=Math.Min(limit,maximumBoundedBoundarySurfaceError);
                if (bound>limit) return false;
                if(proof.BoundedBoundaryVerticesRemoved>0&&proof.ErrorBound>limit)return false;
                // This diagnostic is not the proof. It checks the unmodified occupied union,
                // deliberately excluding authorized hole filling and component removal.
                var supportedPositions=WorldPoints(sourceCap,frame,out _);
                evidence.RejectionStage="sampling";
                proof.MeasuredSampleError=policyReference!=null?policyReference.SourceSampleError:enableBoundedBoundaryCleanup&&proof.FilledHoles==0&&proof.RemovedComponents==0
                    ?SampleError(patch,positions,finalCap.Indices,work):SampleError(patch,supportedPositions,sourceCap.Indices,work);
                if(proof.MeasuredSampleError>proof.ErrorBound+frame.Epsilon*16) return false;
                if(policyReference!=null){
                    proof.SourceDiagnosticScope="Original source versus pre-policy source union; excludes intentional fills.";
                    proof.PolicyReferenceScope="Frozen post-policy occupied cap, including approved hole fills.";
                    double policyBound=PolicyBound(policyReference,proof.BoundaryDisplacementBound,rounding,frame);
                    proof.PolicySurfaceErrorBound=RoundUp(policyBound);
                    proof.MeasuredPolicySampleError=SampleError(policyReference.Surface,positions,finalCap.Indices,work);
                    double policyLimit=Math.Min(maximumBoundedBoundarySurfaceError,Math.Min(settings.PlaneDistanceTolerance,settings.ContourTolerance));
                    if(proof.BoundedBoundaryVerticesRemoved>0){
                        // Separate reference certificates must not stack two independent
                        // tolerances on supported source material outside approved fills.
                        double cumulative=(frame.High-frame.Low)*.5+numerical+proof.BoundaryDisplacementBound;
                        if(!Finite(cumulative)||RoundUp(cumulative)>policyLimit)return false;
                    }
                    proof.HasPolicySurfaceErrorBound=Finite(policyBound)&&proof.PolicySurfaceErrorBound<=policyLimit&&
                        proof.MeasuredPolicySampleError<=proof.PolicySurfaceErrorBound+frame.Epsilon*16;
                    if(proof.BoundedBoundaryVerticesRemoved>0&&!proof.HasPolicySurfaceErrorBound)return false;
                }
                evidence.RejectionStage="output limit";
                if (output.Indices.Count/3+finalCap.Indices.Count/3>2000000) return false;
                work.Token.ThrowIfCancellationRequested();
                int offset=output.Positions.Count;
                output.Positions.AddRange(positions);
                foreach(int id in finalCap.Indices) output.Indices.Add(offset+id);
                for(int i=0;i<finalCap.Indices.Count;i+=3) output.PatchIds.Add(patch.Report.Id);
                evidence=proof; return true;
            }
            catch(Rejected rejection) { evidence.RejectionStage += ":"+rejection.Line; return false; }
            catch(StructureProxyExactGeometry.ProofRejectedException) { evidence.RejectionStage="boundary exact arithmetic";return false; }
        }

        static Frame MakeFrame(StructureProxyBuilder.Patch patch,StructureProxySettings settings,double degrees)
        {
            var n=new D(patch.Normal); double length=Length(n);
            if(!Finite(length)||length<1e-10) throw new Rejected();
            n=n*(1/length);
            // A canonical axis is also a valid fitted-plane normal. Select it only extremely
            // close to an axis; all source heights are then recomputed in this chosen frame.
            // This avoids spurious micro-slabs from imported axis normals with float noise.
            if(Math.Abs(n.X)>1-1e-10) n=new D(Math.Sign(n.X),0,0);
            else if(Math.Abs(n.Y)>1-1e-10) n=new D(0,Math.Sign(n.Y),0);
            else if(Math.Abs(n.Z)>1-1e-10) n=new D(0,0,Math.Sign(n.Z));
            var axis=Math.Abs(n.Z)<.9?new D(0,0,1):new D(0,1,0);
            var u=Cross(axis,n); u=u*(1/Length(u)); var v=Cross(n,u);
            double radians=degrees*Math.PI/180,cos=Math.Cos(radians),sin=Math.Sin(radians);
            return new Frame {Origin=new D(patch.Faces[0].A),N=n,U=u*cos+v*sin,V=v*cos-u*sin,
                PolicyU=u,PolicyV=v,SweepCos=cos,SweepSin=sin,
                MinimumNormalAlignment=Math.Cos(Math.Max(0,Math.Min(90,settings.PlaneAngleDegrees))*Math.PI/180)};
        }
        static List<Segment> ReadSegments(StructureProxyBuilder.Patch patch,Frame frame,Work work)
        {
            var result=new List<Segment>();
            foreach(var face in patch.Faces)
            {
                work.Check(); var a=frame.Project(face.A);var b=frame.Project(face.B);var c=frame.Project(face.C);
                if(!Finite(a.X)||!Finite(a.Y)||!Finite(b.X)||!Finite(b.Y)||!Finite(c.X)||!Finite(c.Y)||Turn(a,b,c)<=0) throw new Rejected();
                result.Add(Canonical(a,b)); result.Add(Canonical(b,c)); result.Add(Canonical(c,a));
            }
            return result;
        }
        static Segment Canonical(P a,P b) => a.X<b.X||a.X==b.X&&a.Y<b.Y?new Segment {A=a,B=b}:new Segment {A=b,B=a};
        static List<double> Events(List<Segment> segments,double epsilon,Work work)
        {
            var xs=new SortedSet<double>(); foreach(var s in segments) {xs.Add(s.A.X);xs.Add(s.B.X);}
            double? lastSourceX=null;
            foreach(double x in xs){work.Check();if(lastSourceX.HasValue&&x-lastSourceX.Value<=epsilon*8)throw new Rejected();lastSourceX=x;}
            for(int i=0;i<segments.Count;i++) for(int j=i+1;j<segments.Count;j++)
            {
                work.Check(); var a=segments[i];var b=segments[j];
                if(Math.Max(a.A.X,a.B.X)<Math.Min(b.A.X,b.B.X)||Math.Max(b.A.X,b.B.X)<Math.Min(a.A.X,a.B.X)||
                    Math.Max(a.A.Y,a.B.Y)<Math.Min(b.A.Y,b.B.Y)||Math.Max(b.A.Y,b.B.Y)<Math.Min(a.A.Y,a.B.Y)) continue;
                double ux=a.B.X-a.A.X,uy=a.B.Y-a.A.Y,vx=b.B.X-b.A.X,vy=b.B.Y-b.A.Y;
                double denominator=ux*vy-uy*vx;
                if(denominator==0) continue; // Collinear overlaps are resolved by interval union.
                double dx=b.A.X-a.A.X,dy=b.A.Y-a.A.Y;
                double t=(dx*vy-dy*vx)/denominator,s=(dx*uy-dy*ux)/denominator;
                if(t<=0||t>=1||s<=0||s>=1) continue;
                double x=a.A.X+t*ux;
                if(!Finite(x)) throw new Rejected(); xs.Add(x);
            }
            // Only arithmetic-scale event clustering is allowed, and is charged to the
            // displacement bound. A source opening at or below this scale is ambiguous and
            // will fail the topology / minimum-separation checks instead of being filled.
            var result=new List<double>();
            foreach(double x in xs) {work.Check(); if(result.Count==0||x-result[result.Count-1]>epsilon) result.Add(x);}
            return result;
        }
        static List<Slab> UnionSlabs(List<Segment> segments,List<double> xs,double epsilon,Work work)
        {
            var result=new List<Slab>(); var previous=new List<Slab>();
            for(int i=0;i+1<xs.Count;i++)
            {
                double x0=xs[i],x1=xs[i+1],middle=(x0+x1)*.5;
                var intervals=new List<Interval>();
                for(int t=0;t<segments.Count;t+=3)
                {
                    int low=-1,high=-1; double l=double.PositiveInfinity,h=double.NegativeInfinity;
                    for(int k=0;k<3;k++) {
                        work.Check(); var edge=segments[t+k];
                        if(middle<=Math.Min(edge.A.X,edge.B.X)||middle>=Math.Max(edge.A.X,edge.B.X)) continue;
                        double y=Y(edge,middle);
                        if(y<l){l=y;low=t+k;} if(y>h){h=y;high=t+k;}
                    }
                    if(low>=0&&high>=0&&h>l) intervals.Add(new Interval{Low=low,High=high,L=l,H=h});
                }
                intervals.Sort((a,b)=>a.L!=b.L?a.L.CompareTo(b.L):a.H.CompareTo(b.H));
                var united=new List<Interval>();
                foreach(var next in intervals)
                {
                    work.Check();
                    if(united.Count>0){var prior=united[united.Count-1];double gap=next.L-prior.H;
                        if(gap>0&&gap<=epsilon*8&&!SameLine(segments[next.Low],segments[prior.High]))throw new Rejected();}
                    if(united.Count==0||next.L>united[united.Count-1].H&&!SameLine(segments[next.Low],segments[united[united.Count-1].High])) united.Add(next);
                    else {var old=united[united.Count-1];if(next.H>old.H){old.H=next.H;old.High=next.High;united[united.Count-1]=old;}}
                }
                previous=Coalesce(united,previous,result,segments,x0,x1,work);
            }
            return result;
        }
        static List<Slab> Coalesce(List<Interval> intervals,List<Slab> previous,List<Slab> result,List<Segment> segments,double x0,double x1,Work work)
        {
            var current=new List<Slab>();
            foreach(var interval in intervals)
            {
                Slab found=null;
                foreach(var old in previous) {work.Check();if(old.X1==x0&&SameLine(segments[old.Low],segments[interval.Low])&&SameLine(segments[old.High],segments[interval.High])){found=old;break;}}
                if(found==null){found=new Slab{X0=x0,X1=x1,Low=interval.Low,High=interval.High};result.Add(found);} else found.X1=x1;
                current.Add(found);
            }
            return current;
        }
        static bool SameLine(Segment a,Segment b)
        {
            return Collinear(a.A,a.B,b.A)&&Collinear(a.A,a.B,b.B);
        }
        static bool Collinear(P a,P b,P c)
        {
            // A scale-relative floating determinant error bound, never an absolute angular
            // tolerance (an absolute tolerance would erase corners next to very short edges).
            double first=(b.X-a.X)*(c.Y-a.Y),second=(b.Y-a.Y)*(c.X-a.X);
            return Math.Abs(first-second)<=(Math.Abs(first)+Math.Abs(second))*1.5e-14;
        }
        static Cap Triangulate(List<Slab> slabs,List<Segment> segments,double epsilon,Work work)
        {
            var cap=new Cap(); var ys=new Dictionary<double,List<double>>();
            foreach(var slab in slabs) {
                AddY(ys,slab.X0,Y(segments[slab.Low],slab.X0)); AddY(ys,slab.X0,Y(segments[slab.High],slab.X0));
                AddY(ys,slab.X1,Y(segments[slab.Low],slab.X1)); AddY(ys,slab.X1,Y(segments[slab.High],slab.X1));
            }
            foreach(var values in ys.Values) values.Sort();
            var ids=new Dictionary<(long,long),int>(); double expected=0,actual=0;
            foreach(var slab in slabs)
            {
                work.Check();double l0=Y(segments[slab.Low],slab.X0),l1=Y(segments[slab.Low],slab.X1),h0=Y(segments[slab.High],slab.X0),h1=Y(segments[slab.High],slab.X1);
                if(h0<l0-epsilon||h1<l1-epsilon) throw new Rejected();
                expected+=(slab.X1-slab.X0)*(h0-l0+h1-l1)*.5;
                var polygon=new List<int>();
                AddVertex(polygon,new P(slab.X0,l0),cap,ids,epsilon);
                AddVertex(polygon,new P(slab.X1,l1),cap,ids,epsilon);
                foreach(double y in ys[slab.X1]) {work.Check();if(y>l1+epsilon&&y<h1-epsilon) AddVertex(polygon,new P(slab.X1,y),cap,ids,epsilon);}
                AddVertex(polygon,new P(slab.X1,h1),cap,ids,epsilon);
                AddVertex(polygon,new P(slab.X0,h0),cap,ids,epsilon);
                var left=ys[slab.X0];for(int j=left.Count-1;j>=0;j--){work.Check();if(left[j]>l0+epsilon&&left[j]<h0-epsilon) AddVertex(polygon,new P(slab.X0,left[j]),cap,ids,epsilon);}
                if(polygon.Count>1&&polygon[0]==polygon[polygon.Count-1]) polygon.RemoveAt(polygon.Count-1);
                if(polygon.Count<3) throw new Rejected();
                if(polygon.Count<=4) {
                    // A conforming slab can have three collinear boundary vertices. Its
                    // other diagonal triangulates the same convex occupied polygon without
                    // deleting the contact vertex or emitting a zero-area boundary triangle.
                    if(polygon.Count==4&&(Turn(cap.Points[polygon[0]],cap.Points[polygon[1]],cap.Points[polygon[2]])<=0||
                        Turn(cap.Points[polygon[0]],cap.Points[polygon[2]],cap.Points[polygon[3]])<=0)){
                        AddTriangle(polygon[0],polygon[1],polygon[3],cap,ref actual);
                        AddTriangle(polygon[1],polygon[2],polygon[3],cap,ref actual);
                    }else{
                        AddTriangle(polygon[0],polygon[1],polygon[2],cap,ref actual);
                        if(polygon.Count==4)AddTriangle(polygon[0],polygon[2],polygon[3],cap,ref actual);
                    }
                }
                else {
                    double cx=0,cy=0;foreach(int id in polygon){cx+=cap.Points[id].X;cy+=cap.Points[id].Y;}
                    var center=new List<int>();AddVertex(center,new P(cx/polygon.Count,cy/polygon.Count),cap,ids,epsilon);
                    for(int j=0;j<polygon.Count;j++) AddTriangle(center[0],polygon[j],polygon[(j+1)%polygon.Count],cap,ref actual);
                }
            }
            if(cap.Indices.Count==0||Math.Abs(actual-expected)>Math.Max(epsilon*epsilon*32,Math.Abs(expected)*1e-8)) throw new Rejected();
            return cap;
        }
        static void AddY(Dictionary<double,List<double>> ys,double x,double y)
        {if(!ys.TryGetValue(x,out var values))ys.Add(x,values=new List<double>());values.Add(y);}
        static void AddVertex(List<int> polygon,P point,Cap cap,Dictionary<(long,long),int> ids,double epsilon)
        {
            long x=(long)Math.Round(point.X/epsilon),y=(long)Math.Round(point.Y/epsilon); int id=-1;
            for(long dx=-1;dx<=1&&id<0;dx++)for(long dy=-1;dy<=1;dy++)
                if(ids.TryGetValue((x+dx,y+dy),out int existing)&&Distance(cap.Points[existing],point)<=epsilon){id=existing;break;}
            if(id<0){id=cap.Points.Count;cap.Points.Add(point);if(ids.ContainsKey((x,y)))throw new Rejected();ids.Add((x,y),id);}
            if(polygon.Count==0||polygon[polygon.Count-1]!=id)polygon.Add(id);
        }
        static void AddTriangle(int a,int b,int c,Cap cap,ref double area)
        {
            double cross=Turn(cap.Points[a],cap.Points[b],cap.Points[c]); if(cross<=0)throw new Rejected();
            cap.Indices.Add(a);cap.Indices.Add(b);cap.Indices.Add(c);area+=cross*.5;
        }
        static List<List<int>> Boundary(Cap cap,double epsilon,Work work)
        {
            var edges=new Dictionary<(int,int),DirectedEdge>();
            for(int t=0;t<cap.Indices.Count;t+=3)for(int k=0;k<3;k++){
                work.Check();int a=cap.Indices[t+k],b=cap.Indices[t+(k+1)%3];var key=(Math.Min(a,b),Math.Max(a,b));
                if(edges.TryGetValue(key,out var edge)){if(edge.Count!=1||edge.A!=b||edge.B!=a)throw new Rejected();edge.Count=2;edges[key]=edge;}
                else edges.Add(key,new DirectedEdge{A=a,B=b,Count=1});
            }
            var boundary=new List<DirectedEdge>();
            var outgoing=new Dictionary<int,List<int>>();
            foreach(var edge in edges.Values)if(edge.Count==1){
                int id=boundary.Count;boundary.Add(edge);
                if(!outgoing.TryGetValue(edge.A,out var list))outgoing.Add(edge.A,list=new List<int>());list.Add(id);
            }
            var nextEdges=new int[boundary.Count];var incoming=new HashSet<int>();
            for(int i=0;i<boundary.Count;i++){
                work.Check();var edge=boundary[i];
                if(!outgoing.TryGetValue(edge.B,out var candidates))throw new Rejected();
                var a=cap.Points[edge.A];var b=cap.Points[edge.B];
                int selected=-1;double best=double.NegativeInfinity;
                foreach(int id in candidates){
                    work.Check();var c=cap.Points[boundary[id].B];
                    double cross=(b.X-a.X)*(c.Y-b.Y)-(b.Y-a.Y)*(c.X-b.X);
                    double dot=(b.X-a.X)*(c.X-b.X)+(b.Y-a.Y)*(c.Y-b.Y);
                    if(cross==0&&dot<0)throw new Rejected();
                    double angle=Math.Atan2(cross,dot);
                    if(angle>best){best=angle;selected=id;}
                    else if(angle==best)throw new Rejected();
                }
                if(selected<0||!incoming.Add(selected))throw new Rejected();nextEdges[i]=selected;
            }
            var used=new bool[boundary.Count];var loops=new List<List<int>>();
            for(int seed=0;seed<boundary.Count;seed++){
                if(used[seed])continue;var loop=new List<int>();int current=seed;
                do{work.Check();if(used[current])throw new Rejected();used[current]=true;loop.Add(boundary[current].A);current=nextEdges[current];}while(current!=seed);
                if(loop.Count<3||Area(loop,cap.Points)==0)throw new Rejected();loops.Add(loop);
            }
            // Validate all boundaries, including between islands and holes. Proven point-contact
            // sectors are traced separately; crossings and unresolved T contacts reject.

            for(int i=0;i<boundary.Count;i++)for(int j=i+1;j<boundary.Count;j++){
                work.Check();var a=boundary[i];var b=boundary[j];
                if(a.A==b.A||a.A==b.B||a.B==b.A||a.B==b.B)continue;
                if(SegmentsNear(cap.Points[a.A],cap.Points[a.B],cap.Points[b.A],cap.Points[b.B],0))throw new Rejected();
            }
            foreach(var loop in loops){int depth=0;foreach(var other in loops){work.Check();if(loop!=other&&!LoopsTouch(loop,other)&&Inside(cap.Points[loop[0]],other,cap.Points,work))depth++;}if((Area(loop,cap.Points)>0)!=(depth%2==0))throw new Rejected();}
            return loops;
        }
        static bool LoopsTouch(List<int> a,List<int> b){var ids=new HashSet<int>(a);foreach(int id in b)if(ids.Contains(id))return true;return false;}
        static Cap ApplyPolicy(Cap cap,List<List<int>> loops,StructureProxySettings settings,Frame frame,Evidence proof,Work work)
        {
            var areas=new double[loops.Count];var parents=new int[loops.Count];var keep=new bool[loops.Count];
            for(int i=0;i<loops.Count;i++){areas[i]=Area(loops[i],cap.Points);parents[i]=-1;keep[i]=true;}
            for(int i=0;i<loops.Count;i++)for(int j=0;j<loops.Count;j++){
                work.Check();if(i==j||Math.Abs(areas[j])<=Math.Abs(areas[i])||LoopsTouch(loops[i],loops[j]))continue;
                if(Inside(cap.Points[loops[i][0]],loops[j],cap.Points,work)&&(parents[i]<0||Math.Abs(areas[j])<Math.Abs(areas[parents[i]])))parents[i]=j;
            }
            for(int i=0;i<loops.Count;i++)if(areas[i]>0){
                double material=areas[i];for(int j=0;j<loops.Count;j++)if(parents[j]==i)material+=areas[j];
                if(material<settings.MinimumComponentArea&&!Protected(loops[i],cap.Points,settings,frame,false)){
                    proof.RemovedComponents++;proof.RemovedProjectedArea+=material;keep[i]=false;
                    for(int j=0;j<loops.Count;j++)if(parents[j]==i)keep[j]=false;
                }
            }
            if(settings.FillSmallHoles&&settings.MaximumHoleArea>0&&settings.MaximumHoleDiameter>0)
                for(int i=0;i<loops.Count;i++)if(keep[i]&&areas[i]<0){
                    bool touches=false;for(int j=0;j<loops.Count;j++){work.Check();if(i!=j&&LoopsTouch(loops[i],loops[j]))touches=true;}
                    double empty=-areas[i];for(int j=0;j<loops.Count;j++)if(parents[j]==i)empty-=areas[j];
                    Bounds2(loops[i],cap.Points,frame,out double x0,out double y0,out double x1,out double y1);
                    double diagonal=Math.Sqrt((x1-x0)*(x1-x0)+(y1-y0)*(y1-y0));
                    if(touches||empty>settings.MaximumHoleArea||diagonal>settings.MaximumHoleDiameter||Protected(loops[i],cap.Points,settings,frame,true))continue;
                    keep[i]=false;proof.FilledHoles++;proof.FilledProjectedArea+=empty;
                    for(int j=0;j<loops.Count;j++){int ancestor=parents[j];while(ancestor>=0&&ancestor!=i){work.Check();ancestor=parents[ancestor];}if(ancestor==i)keep[j]=false;}
                }
            if(proof.FilledHoles==0&&proof.RemovedComponents==0)return cap;
            var segments=new List<Segment>();var xs=new SortedSet<double>();
            for(int i=0;i<loops.Count;i++)if(keep[i])for(int j=0;j<loops[i].Count;j++){
                var a=cap.Points[loops[i][j]];var b=cap.Points[loops[i][(j+1)%loops[i].Count]];segments.Add(Canonical(a,b));xs.Add(a.X);
            }
            if(segments.Count==0)throw new Rejected();
            var xvalues=new List<double>(xs);var slabs=new List<Slab>();var previous=new List<Slab>();
            for(int i=0;i+1<xvalues.Count;i++){
                double middle=(xvalues[i]+xvalues[i+1])*.5;var active=new List<int>();
                for(int j=0;j<segments.Count;j++){work.Check();var edge=segments[j];if(middle>edge.A.X&&middle<edge.B.X)active.Add(j);}
                active.Sort((a,b)=>Y(segments[a],middle).CompareTo(Y(segments[b],middle)));
                if(active.Count%2!=0)throw new Rejected();var intervals=new List<Interval>();
                for(int j=0;j<active.Count;j+=2){work.Check();if(Y(segments[active[j]],middle)>=Y(segments[active[j+1]],middle))throw new Rejected();intervals.Add(new Interval{Low=active[j],High=active[j+1]});}
                previous=Coalesce(intervals,previous,slabs,segments,xvalues[i],xvalues[i+1],work);
            }
            return Triangulate(slabs,segments,frame.Epsilon,work);
        }
        static bool Protected(List<int> loop,List<P> points,StructureProxySettings settings,Frame frame,bool opening)
        {
            // Conservative contact test, including protection wholly inside a hole/component.
            // The raster path protects whole cells: expand by a half-cell and plane tolerance.
            double x0=double.PositiveInfinity,y0=x0,z0=x0,x1=double.NegativeInfinity,y1=x1,z1=x1;
            foreach(int id in loop){var p=frame.World(points[id]);x0=Math.Min(x0,p.X);y0=Math.Min(y0,p.Y);z0=Math.Min(z0,p.Z);x1=Math.Max(x1,p.X);y1=Math.Max(y1,p.Y);z1=Math.Max(z1,p.Z);}
            double ex=(Math.Abs(frame.PolicyU.X)+Math.Abs(frame.PolicyV.X))*settings.CellSize*.5+Math.Abs(frame.N.X)*settings.PlaneDistanceTolerance;
            double ey=(Math.Abs(frame.PolicyU.Y)+Math.Abs(frame.PolicyV.Y))*settings.CellSize*.5+Math.Abs(frame.N.Y)*settings.PlaneDistanceTolerance;
            double ez=(Math.Abs(frame.PolicyU.Z)+Math.Abs(frame.PolicyV.Z))*settings.CellSize*.5+Math.Abs(frame.N.Z)*settings.PlaneDistanceTolerance;
            foreach(var region in settings.Regions){
                if(!region.ProtectOpenings&&(opening||!region.ProtectBoundary))continue;
                var min=region.Bounds.min;var max=region.Bounds.max;
                if(x0-ex<=max.x&&x1+ex>=min.x&&y0-ey<=max.y&&y1+ey>=min.y&&z0-ez<=max.z&&z1+ez>=min.z)return true;
            }
            return false;
        }
        static void Bounds2(List<int> loop,List<P> points,Frame frame,out double x0,out double y0,out double x1,out double y1)
        {
            // Hole diameter is a policy decision, so measure in the original fixed frame.
            // Rotating the computational sweep must not change which openings may be filled.
            x0=y0=double.PositiveInfinity;x1=y1=double.NegativeInfinity;
            foreach(int id in loop){var p=points[id];
                double x=frame.SweepCos*p.X-frame.SweepSin*p.Y,y=frame.SweepSin*p.X+frame.SweepCos*p.Y;
                x0=Math.Min(x0,x);y0=Math.Min(y0,y);x1=Math.Max(x1,x);y1=Math.Max(y1,y);}
        }
        static Cap Conform(Cap original,Work work)
        {
            var result=new Cap();result.Points.AddRange(original.Points);double area=0;
            for(int t=0;t<original.Indices.Count;t+=3){
                var polygon=new List<int>();
                for(int k=0;k<3;k++){
                    int a=original.Indices[t+k],b=original.Indices[t+(k+1)%3];var pa=original.Points[a];var pb=original.Points[b];
                    polygon.Add(a);var splits=new List<(double,int)>();double dx=pb.X-pa.X,dy=pb.Y-pa.Y,length=dx*dx+dy*dy;
                    for(int j=0;j<original.Points.Count;j++){
                        work.Check();if(j==a||j==b)continue;var p=original.Points[j];
                        if(Turn(pa,pb,p)!=0)continue;double along=((p.X-pa.X)*dx+(p.Y-pa.Y)*dy)/length;
                        if(along>0&&along<1)splits.Add((along,j));
                    }
                    splits.Sort((x,y)=>x.Item1.CompareTo(y.Item1));foreach(var split in splits)polygon.Add(split.Item2);
                }
                if(polygon.Count==3)AddTriangle(polygon[0],polygon[1],polygon[2],result,ref area);
                else{
                    var a=original.Points[original.Indices[t]];var b=original.Points[original.Indices[t+1]];var c=original.Points[original.Indices[t+2]];
                    int center=result.Points.Count;result.Points.Add(new P((a.X+b.X+c.X)/3,(a.Y+b.Y+c.Y)/3));
                    for(int i=0;i<polygon.Count;i++)AddTriangle(center,polygon[i],polygon[(i+1)%polygon.Count],result,ref area);
                }
            }
            return result;
        }
        static Cap SimplifyCaps(Cap cap,List<List<int>> loops,double epsilon,Work work,Frame frame)
        {
            foreach(var loop in loops)if(Area(loop,cap.Points)<0||new HashSet<int>(loop).Count!=loop.Count){
                var reduced=RemoveCollinearBoundaryVertices(cap,loops,work,frame);
                if(!ReferenceEquals(reduced,cap))loops=Boundary(reduced,epsilon,work);
                return RemoveInteriorVertices(reduced,loops,work,frame);
            }
            var indices=new List<int>();
            // The requested plane must also be representable by the runtime float mesh.
            // Reject an unstable ear, not the polygon: another diagonal can preserve the
            // identical boundary without generating a collapsed or badly aligned triangle.
            var world=WorldPoints(cap,frame,out _);
            var projected=new List<P>();foreach(var point in world){var d=new D(point)-frame.Origin;projected.Add(new P(Dot(d,frame.U),Dot(d,frame.V)));}
            foreach(var original in loops){
                var loop=new List<int>(original);bool changed=true;
                while(changed&&loop.Count>3){changed=false;for(int i=0;i<loop.Count;i++){
                    work.Check();var a=cap.Points[loop[(i+loop.Count-1)%loop.Count]];var b=cap.Points[loop[i]];var c=cap.Points[loop[(i+1)%loop.Count]];
                    if(PointSegmentDistance(b,a,c)<=epsilon&&(b.X-a.X)*(c.X-b.X)+(b.Y-a.Y)*(c.Y-b.Y)>=0){loop.RemoveAt(i);changed=true;break;}
                }}
                // Certify each replacement against its complete ORIGINAL boundary chain,
                // not only the most recently removed vertex (which could accumulate drift).
                for(int i=0;i<loop.Count;i++){
                    int start=original.IndexOf(loop[i]),end=original.IndexOf(loop[(i+1)%loop.Count]);
                    for(int j=(start+1)%original.Count;j!=end;j=(j+1)%original.Count){work.Check();if(PointSegmentDistance(cap.Points[original[j]],cap.Points[loop[i]],cap.Points[loop[(i+1)%loop.Count]])>epsilon)return cap;}
                }
                double expected=Area(loop,cap.Points),actual=0;var remaining=new List<int>(loop);
                while(remaining.Count>3){bool clipped=false;
                    for(int i=0;i<remaining.Count;i++){
                        work.Check();int ai=remaining[(i+remaining.Count-1)%remaining.Count],bi=remaining[i],ci=remaining[(i+1)%remaining.Count];
                        var a=cap.Points[ai];var b=cap.Points[bi];var c=cap.Points[ci];double cross=Turn(a,b,c);if(cross<=0||Turn(projected[ai],projected[bi],projected[ci])<=0||!TryRuntimeAnchor(world[ai],world[bi],world[ci],frame,out _))continue;
                        bool blocked=false;
                        foreach(int id in remaining){work.Check();if(id==ai||id==bi||id==ci)continue;var p=cap.Points[id];if(Turn(a,b,p)>=0&&Turn(b,c,p)>=0&&Turn(c,a,p)>=0||Turn(projected[ai],projected[bi],projected[id])>=0&&Turn(projected[bi],projected[ci],projected[id])>=0&&Turn(projected[ci],projected[ai],projected[id])>=0){blocked=true;break;}}
                        if(blocked)continue;
                        indices.Add(ai);indices.Add(bi);indices.Add(ci);actual+=cross*.5;remaining.RemoveAt(i);clipped=true;break;
                    }
                    if(!clipped)return cap;
                }
                double last=Turn(cap.Points[remaining[0]],cap.Points[remaining[1]],cap.Points[remaining[2]])*.5;
                if(last<=0||Turn(projected[remaining[0]],projected[remaining[1]],projected[remaining[2]])<=0||!TryRuntimeAnchor(world[remaining[0]],world[remaining[1]],world[remaining[2]],frame,out _))return cap;actual+=last;indices.AddRange(remaining);
                if(Math.Abs(actual-expected)>Math.Max(epsilon*epsilon*32,Math.Abs(expected)*1e-8))return cap;
            }
            var result=new Cap();var map=new Dictionary<int,int>();
            foreach(int old in indices){if(!map.TryGetValue(old,out int id)){id=result.Points.Count;map.Add(old,id);result.Points.Add(cap.Points[old]);}result.Indices.Add(id);}
            return result.Indices.Count<cap.Indices.Count?result:cap;
        }
        // Collapse only a complete disk star into a fan from one of its existing neighbours.
        // Every boundary vertex and edge is immutable, including hole and point-contact edges.
        // A simple link, positive fan and absent external diagonals certify a local replacement,
        // rather than trusting an area match (which alone cannot exclude overlap).
        static Cap RemoveInteriorVertices(Cap cap,List<List<int>> loops,Work work,Frame frame)
            => RemoveVertices(cap,loops,work,frame,false);
        static Cap RemoveCollinearBoundaryVertices(Cap cap,List<List<int>> loops,Work work,Frame frame)
            => RemoveVertices(cap,loops,work,frame,true);
        static Cap RemoveVertices(Cap cap,List<List<int>> loops,Work work,Frame frame,bool boundaryMode,BoundedBoundaryContext bounded=null)
        {
            var boundary=new HashSet<int>();
            foreach(var loop in loops)foreach(int id in loop){work.Check();boundary.Add(id);}
            var previousBoundary=new Dictionary<int,int>();var nextBoundary=new Dictionary<int,int>();
            var originalBoundary=new Dictionary<int,List<int>>();var ambiguous=new HashSet<int>();
            if(boundaryMode)foreach(var loop in loops)for(int i=0;i<loop.Count;i++){
                work.Check();int id=loop[i];if(originalBoundary.ContainsKey(id)){ambiguous.Add(id);continue;}
                originalBoundary.Add(id,loop);previousBoundary.Add(id,loop[(i+loop.Count-1)%loop.Count]);nextBoundary.Add(id,loop[(i+1)%loop.Count]);
            }
            var world=WorldPoints(cap,frame,out _);var projected=new List<P>();
            foreach(var point in world){work.Check();var d=new D(point)-frame.Origin;projected.Add(new P(Dot(d,frame.U),Dot(d,frame.V)));}
            var indices=new List<int>(cap.Indices);var incident=new HashSet<int>[cap.Points.Count];
            var edges=new Dictionary<(int,int),int>();
            for(int i=0;i<incident.Length;i++){work.Check();incident[i]=new HashSet<int>();}
            void Register(int t,int delta)
            {
                for(int k=0;k<3;k++){
                    work.Check();int a=indices[t+k],b=indices[t+(k+1)%3];
                    if(delta>0)incident[a].Add(t);else incident[a].Remove(t);
                    var key=a<b?(a,b):(b,a);edges.TryGetValue(key,out int count);
                    if(count+delta==0)edges.Remove(key);else edges[key]=count+delta;
                }
            }
            for(int t=0;t<indices.Count;t+=3)Register(t,1);
            bool changed=false;
            bool anotherPass;
            do{
            anotherPass=false;
            for(int vertex=0;vertex<incident.Length;vertex++){
                work.Check();if(boundaryMode?(!boundary.Contains(vertex)||ambiguous.Contains(vertex)||incident[vertex].Count<2):(boundary.Contains(vertex)||incident[vertex].Count<3))continue;
                int previous=-1,followingBoundary=-1;
                float candidateDisplacement=0;
                if(boundaryMode){
                    previous=previousBoundary[vertex];followingBoundary=nextBoundary[vertex];
                    if(previous==followingBoundary||ambiguous.Contains(previous)||ambiguous.Contains(followingBoundary))continue;
                    // Certify the entire original chain, not just the latest removed vertex.
                    // Exact tests in both projections AND rounded 3D world coordinates disallow
                    // near-collinear corners and cumulative boundary drift without a tolerance.
                    var original=originalBoundary[vertex];bool straight=true;var chain=bounded==null?null:new List<int>{previous};
                    for(int j=(original.IndexOf(previous)+1)%original.Count;original[j]!=followingBoundary;j=(j+1)%original.Count){
                        work.Check();int id=original[j];
                        if(bounded!=null){chain.Add(id);continue;}
                        if(!ExactlyBetween(cap.Points[previous],cap.Points[id],cap.Points[followingBoundary])||
                            !ExactlyBetween(projected[previous],projected[id],projected[followingBoundary])||
                            !ExactlyBetween(world[previous],world[id],world[followingBoundary])){straight=false;break;}
                    }
                    if(!straight)continue;
                    if(bounded!=null){
                        chain.Add(followingBoundary);
                        if(!bounded.CertifyChain(chain,out candidateDisplacement)||!bounded.Unprotected(chain)||
                            !bounded.SafeSweep(previous,vertex,followingBoundary,nextBoundary))continue;
                    }
                    var chord=previous<followingBoundary?(previous,followingBoundary):(followingBoundary,previous);
                    if(edges.ContainsKey(chord))continue;
                }
                var star=new List<int>(incident[vertex]);star.Sort();
                var next=new Dictionary<int,int>();var incoming=new HashSet<int>();bool valid=true;double oldArea=0;
                foreach(int t in star){
                    work.Check();int k=indices[t]==vertex?0:indices[t+1]==vertex?1:2;
                    int a=indices[t+(k+1)%3],b=indices[t+(k+2)%3];
                    double turn=Turn(cap.Points[vertex],cap.Points[a],cap.Points[b]);
                    if(turn<=0||next.ContainsKey(a)||!incoming.Add(b)){valid=false;break;}
                    next.Add(a,b);oldArea+=turn;
                }
                if(!valid)continue;
                var link=new List<int>();int start=boundaryMode?followingBoundary:indices[star[0]]==vertex?indices[star[0]+1]:indices[star[0]],current=start;
                if(boundaryMode&&(incoming.Contains(start)||next.ContainsKey(previous)))continue;
                do{work.Check();if(link.Count>=star.Count||!next.TryGetValue(current,out int following)){valid=false;break;}link.Add(current);current=following;}while(current!=(boundaryMode?previous:start));
                if(!valid||link.Count!=star.Count)continue;
                if(boundaryMode)link.Add(previous);
                if(bounded!=null&&!bounded.SimpleLink(link))continue;
                for(int i=0;i<link.Count&&valid;i++)for(int j=i+1;j<link.Count;j++){
                    work.Check();if(j==i+1||i==0&&j==link.Count-1)continue;
                    int a=link[i],b=link[(i+1)%link.Count],c=link[j],d=link[(j+1)%link.Count];
                    if(SegmentsNear(cap.Points[a],cap.Points[b],cap.Points[c],cap.Points[d],0)||SegmentsNear(projected[a],projected[b],projected[c],projected[d],0)){valid=false;break;}
                }
                if(!valid)continue;
                List<int> replacement=null;
                for(int anchor=0;anchor<link.Count&&replacement==null;anchor++){
                    var candidate=new List<int>();double area=0;valid=true;int a=link[anchor];
                    for(int k=1;k+1<link.Count;k++){
                        work.Check();int b=link[(anchor+k)%link.Count],c=link[(anchor+k+1)%link.Count];
                        double turn=Turn(cap.Points[a],cap.Points[b],cap.Points[c]);
                        if(turn<=0||Turn(projected[a],projected[b],projected[c])<=0||!TryRuntimeAnchor(world[a],world[b],world[c],frame,out _)){valid=false;break;}
                        if(bounded!=null&&!bounded.Positive(a,b,c)){valid=false;break;}
                        // Every new diagonal must be absent outside this star. Existing link
                        // edges are retained; an extra diagonal would duplicate a face/edge.
                        if(k>1&&edges.ContainsKey(a<b?(a,b):(b,a))){valid=false;break;}
                        area+=turn;candidate.Add(a);candidate.Add(b);candidate.Add(c);
                    }
                    if(valid&&(bounded!=null?bounded.AreaMatches(star,indices,candidate,previous,vertex,followingBoundary):Math.Abs(area-oldArea)<=Math.Abs(oldArea)*1e-12))replacement=candidate;
                }
                if(replacement==null&&bounded!=null){
                    var ears=bounded.TriangulateLink(link,edges);
                    if(ears!=null&&bounded.AreaMatches(star,indices,ears,previous,vertex,followingBoundary))replacement=ears;
                }
                if(replacement==null)continue;
                foreach(int t in star)Register(t,-1);
                for(int i=0;i<star.Count;i++){
                    work.Check();int t=star[i];
                    if(i*3<replacement.Count){for(int k=0;k<3;k++)indices[t+k]=replacement[i*3+k];Register(t,1);}
                    else indices[t]=indices[t+1]=indices[t+2]=-1;
                }
                if(boundaryMode){nextBoundary[previous]=followingBoundary;previousBoundary[followingBoundary]=previous;nextBoundary.Remove(vertex);previousBoundary.Remove(vertex);}
                if(boundaryMode)bounded?.Accepted(previous,vertex,followingBoundary,candidateDisplacement);
                changed=anotherPass=true;
            }
            // Each accepted edit removes at least one triangle. Keep original point/chain
            // IDs until convergence so later passes cannot reset the displacement certificate.
            }while(bounded!=null&&anotherPass);
            if(!changed)return cap;
            var result=new Cap();var map=new Dictionary<int,int>();
            foreach(int old in indices){work.Check();if(old<0)continue;if(!map.TryGetValue(old,out int id)){id=result.Points.Count;map.Add(old,id);result.Points.Add(cap.Points[old]);}result.Indices.Add(id);}
            return result;
        }
        static bool ExactlyBetween(P a,P p,P b)
            => Turn(a,p,b)==0&&(p.X-a.X)*(b.X-p.X)+(p.Y-a.Y)*(b.Y-p.Y)>0;
        static bool ExactlyBetween(Vector3 a,Vector3 p,Vector3 b)
        {
            var ap=new D(p)-new D(a);var pb=new D(b)-new D(p);
            return Squared(Cross(ap,pb))==0&&Dot(ap,pb)>0;
        }
        static Vector3[] WorldPoints(Cap cap,Frame frame,out double rounding)
        {
            rounding=0;var result=new Vector3[cap.Points.Count];
            for(int i=0;i<result.Length;i++){var d=frame.World(cap.Points[i]);var p=new Vector3((float)d.X,(float)d.Y,(float)d.Z);rounding=Math.Max(rounding,Length(d-new D(p)));result[i]=p;}
            return result;
        }
        static Vector3[][] WorldLoops(List<List<int>> loops,List<P> points,Frame frame)
        {
            var result=new Vector3[loops.Count][];for(int i=0;i<result.Length;i++){result[i]=new Vector3[loops[i].Count];for(int j=0;j<result[i].Length;j++){var p=frame.World(points[loops[i][j]]);result[i][j]=new Vector3((float)p.X,(float)p.Y,(float)p.Z);}}return result;
        }
        static bool ValidateWorld(Cap cap,Vector3[] points,Frame frame,Work work)
        {
            var unique=new HashSet<Vector3>();foreach(var p in points){work.Check();if(!unique.Add(p))return false;}
            for(int i=0;i<cap.Indices.Count;i+=3){
                work.Check();int a=cap.Indices[i],b=cap.Indices[i+1],c=cap.Indices[i+2];
                if(Dot(Cross(new D(points[b])-new D(points[a]),new D(points[c])-new D(points[a])),frame.N)<=0||
                    !TryRuntimeAnchor(points[a],points[b],points[c],frame,out int rotation))return false;
                if(rotation==1){cap.Indices[i]=b;cap.Indices[i+1]=c;cap.Indices[i+2]=a;}
                else if(rotation==2){cap.Indices[i]=c;cap.Indices[i+1]=a;cap.Indices[i+2]=b;}
            }
            return true;
        }
        static bool TryRuntimeAnchor(Vector3 a,Vector3 b,Vector3 c,Frame frame,out int rotation)
        {
            // Cyclic reindexing preserves vertices, winding, edges and occupied area. It
            // only chooses a subtraction origin that avoids float cross-product cancellation.
            // The minimum squared cross matches the reconstruction audit's degeneracy gate;
            // triangles below it are retriangulated or cause atomic candidate rejection.
            rotation=-1;double best=-1;var normal=new Vector3((float)frame.N.X,(float)frame.N.Y,(float)frame.N.Z);
            for(int i=0;i<3;i++){
                var cross=Vector3.Cross(b-a,c-a);float squared=cross.sqrMagnitude,turn=Vector3.Dot(cross,normal);
                if(squared>1e-16f&&turn>0&&!float.IsNaN(turn)&&!float.IsInfinity(turn)){
                    double alignment=(double)turn*turn/squared;
                    if(alignment>=frame.MinimumNormalAlignment*frame.MinimumNormalAlignment&&alignment>best){best=alignment;rotation=i;}
                }
                var old=a;a=b;b=c;c=old;
            }
            return rotation>=0;
        }
        static float SampleError(StructureProxyBuilder.Patch patch,Vector3[] positions,List<int> indices,Work work)
        {
            double maximum=0;
            foreach(var f in patch.Faces)foreach(var p in new[]{new D(f.A),new D(f.B),new D(f.C),Centroid(f.A,f.B,f.C)}){
                double nearest=double.PositiveInfinity;
                for(int i=0;i<indices.Count;i+=3){work.Check();nearest=Math.Min(nearest,TriangleDistance(p,new D(positions[indices[i]]),new D(positions[indices[i+1]]),new D(positions[indices[i+2]])));}
                maximum=Math.Max(maximum,nearest);
            }
            var samples=new List<D>(); foreach(var point in positions)samples.Add(new D(point));
            for(int i=0;i<indices.Count;i+=3)samples.Add(Centroid(positions[indices[i]],positions[indices[i+1]],positions[indices[i+2]]));
            foreach(var p in samples){double nearest=double.PositiveInfinity;foreach(var f in patch.Faces){work.Check();nearest=Math.Min(nearest,TriangleDistance(p,new D(f.A),new D(f.B),new D(f.C)));}maximum=Math.Max(maximum,nearest);}
            return (float)Math.Sqrt(maximum);
        }
        // A diagnostic sample must lie on its triangle. Casting its barycentric center to float
        // can move it off a tilted plane by an ULP and falsely reject an exact reconstruction.
        static D Centroid(Vector3 a,Vector3 b,Vector3 c)=>(new D(a)+new D(b)+new D(c))*(1d/3);
        static double TriangleDistance(D p,D a,D b,D c)
        {
            var ab=b-a;var ac=c-a;var ap=p-a;double d1=Dot(ab,ap),d2=Dot(ac,ap);if(d1<=0&&d2<=0)return Dot(ap,ap);
            var bp=p-b;double d3=Dot(ab,bp),d4=Dot(ac,bp);if(d3>=0&&d4<=d3)return Dot(bp,bp);
            double vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0)return Squared(p-(a+ab*(d1/(d1-d3))));
            var cp=p-c;double d5=Dot(ab,cp),d6=Dot(ac,cp);if(d6>=0&&d5<=d6)return Dot(cp,cp);
            double vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0)return Squared(p-(a+ac*(d2/(d2-d6))));
            double va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0)return Squared(p-(b+(c-b)*((d4-d3)/(d4-d3+d5-d6))));
            double inverse=1/(va+vb+vc);return Squared(p-(a+ab*(vb*inverse)+ac*(vc*inverse)));
        }
        static double Y(Segment s,double x)=>x==s.A.X?s.A.Y:x==s.B.X?s.B.Y:s.A.Y+(x-s.A.X)*(s.B.Y-s.A.Y)/(s.B.X-s.A.X);
        static double Turn(P a,P b,P c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static double Area(List<int> loop,List<P> points){double area=0;for(int i=0;i<loop.Count;i++){var a=points[loop[i]];var b=points[loop[(i+1)%loop.Count]];area+=a.X*b.Y-a.Y*b.X;}return area*.5;}
        static bool Inside(P p,List<int> loop,List<P> points,Work work){bool inside=false;for(int i=0,j=loop.Count-1;i<loop.Count;j=i++){work.Check();var a=points[loop[i]];var b=points[loop[j]];if((a.Y>p.Y)!=(b.Y>p.Y)&&p.X<(b.X-a.X)*(p.Y-a.Y)/(b.Y-a.Y)+a.X)inside=!inside;}return inside;}
        static bool SegmentsNear(P a,P b,P c,P d,double epsilon)
        {
            if(Turn(a,b,c)*Turn(a,b,d)<0&&Turn(c,d,a)*Turn(c,d,b)<0)return true;
            return PointSegmentDistance(a,c,d)<=epsilon||PointSegmentDistance(b,c,d)<=epsilon||PointSegmentDistance(c,a,b)<=epsilon||PointSegmentDistance(d,a,b)<=epsilon;
        }
        static double PointSegmentDistance(P p,P a,P b){double dx=b.X-a.X,dy=b.Y-a.Y,l=dx*dx+dy*dy;double t=l==0?0:Math.Max(0,Math.Min(1,((p.X-a.X)*dx+(p.Y-a.Y)*dy)/l));return Distance(p,new P(a.X+t*dx,a.Y+t*dy));}
        static double Distance(P a,P b)=>Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
        static double Dot(D a,D b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        static D Cross(D a,D b)=>new D(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        static double Squared(D d)=>Dot(d,d);
        static double Length(D d)=>Math.Sqrt(Squared(d));
        static bool Finite(double d)=>!double.IsNaN(d)&&!double.IsInfinity(d);
        static float RoundUp(double d){float f=(float)d;return f>=d?f:(float)(d*(1+1.2e-7)+1e-30);}
    }
}
