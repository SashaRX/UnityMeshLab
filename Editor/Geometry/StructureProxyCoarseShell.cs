using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Default-off consolidation of a complete, already admitted source chart.
    /// The caller owns admission and checks conflicts with retained geometry. This helper
    /// creates a fresh plane, preserves the exact projected source/reference domains and
    /// protected reference boundary segments, and certifies both complete surface directions.
    /// Failure never returns a partial candidate or changes source/reference arrays.</summary>
    internal static class StructureProxyCoarseShell
    {
        internal const int Revision = 2;
        [Serializable]
        internal sealed class Options
        {
            public bool Enabled;
            public float MaximumSurfaceError = .055f;
            public int MaximumProofDepth = 20;
        }
        internal sealed class Chart
        {
            // Complete provenance of the current selected family, never a covered-face subset.
            internal int[] InputTriangleIndices;
            internal Vector3 Normal;
            internal Vector3[] ReferencePositions;
            internal int[] ReferenceIndices;
        }
        internal sealed class Candidate
        {
            internal Vector3[] Positions;
            internal int[] Indices, InputTriangleIndices, SourceTriangleIds;
            internal int OwnerId, MaterialId;
        }
        internal sealed class Proof
        {
            internal bool Passed, ExactProjectedFootprint, ProtectedBoundaryPreserved, UsedCommonProjectionHeightBound;
            internal string Conflict;
            internal double SourceToShellUpperBound, ShellToSourceUpperBound;
            internal long Work;
            internal int ProtectedEdges, BeforeTriangles, AfterTriangles;
        }
        sealed class Conflict : Exception
        {
            internal Conflict(string reason) : base(reason) { }
        }
        sealed class Budget
        {
            internal readonly int Limit;
            internal readonly CancellationToken Token;
            internal long Used;
            internal Budget(int limit, CancellationToken token) { Limit=limit; Token=token; }
            internal int Remaining => (int)Math.Max(0, (long)Limit-Used);
            internal void Take(int amount=1)
            {
                Token.ThrowIfCancellationRequested();
                Require(amount>=0 && Used+amount<=Limit,"Shared coarse-shell work budget exhausted.");
                Used+=amount;
            }
            internal void Charge(long amount)
            {
                Token.ThrowIfCancellationRequested();
                Require(amount>=0,"Invalid delegated proof work.");
                Used+=amount;
                Require(Used<=Limit,"Shared coarse-shell work budget exhausted.");
            }
        }
        readonly struct Segment
        {
            internal readonly Vector3 A,B;
            internal Segment(Vector3 a,Vector3 b) { A=a; B=b; }
        }
        readonly struct ExactPoint
        {
            internal readonly Q X,Y,Z;
            internal ExactPoint(Vector3 p) { X=Q.FromFloat(p.x); Y=Q.FromFloat(p.y); Z=Q.FromFloat(p.z); }
            internal ExactPoint(Q x,Q y,Q z) { X=x; Y=y; Z=z; }
            public static ExactPoint operator -(ExactPoint a,ExactPoint b) => new ExactPoint(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            internal Q Axis(int axis) => axis==0?X:axis==1?Y:Z;
        }

        internal static bool TryBuild(StructureProxyInput input, Chart chart, StructureProxySettings policy,
            Options options, CancellationToken token, out Candidate candidate, out Proof proof)
        {
            token.ThrowIfCancellationRequested(); candidate=null; proof=new Proof(); Budget work=null;
            if(options==null || !options.Enabled) { proof.Conflict="Coarse-shell reconstruction is disabled."; return false; }
            try
            {
                Require(policy!=null && policy.MaxPlaneComparisons>0,"Missing positive shared work budget.");
                work=new Budget(policy.MaxPlaneComparisons,token); work.Take();
                Require(Finite(options.MaximumSurfaceError) && options.MaximumSurfaceError>=0,
                    "Maximum coarse-shell surface error must be finite and nonnegative.");
                Require(options.MaximumProofDepth>=0 && options.MaximumProofDepth<=48,"Invalid continuous-proof depth limit.");
                Require(input!=null && input.Positions!=null && input.Indices!=null && input.Indices.Length%3==0,
                    "Missing detached source geometry.");
                int faceCount=input.Indices.Length/3;
                Require(input.SourceTriangleIds!=null && input.SourceTriangleIds.Length==faceCount,
                    "Complete stable source-triangle provenance is required.");
                Require(input.FaceOwners!=null && input.FaceOwners.Length==faceCount,
                    "Complete source ownership is required.");
                Require(input.FaceMaterials==null || input.FaceMaterials.Length==faceCount,"Invalid source material provenance.");
                Require(chart!=null && chart.InputTriangleIndices!=null && chart.InputTriangleIndices.Length>0 &&
                    chart.InputTriangleIndices.Length<=4096,"Missing or unsupported complete chart provenance.");
                Require(Finite(chart.Normal) && NormSquared(chart.Normal)>1e-20,"Invalid chart normal.");
                Require(Finite(policy.PlaneAngleDegrees) && policy.PlaneAngleDegrees>=0 && policy.PlaneAngleDegrees<90,
                    "Invalid co-directional chart angle policy.");
                Require(policy.ExtrusionDepth==0,"Extruded chart consolidation is unsupported.");
                ValidateRegions(policy.Regions,work);
                var selected=new HashSet<int>(); var sourceIds=new HashSet<int>();
                var sourcePositions=new List<Vector3>(); var sourceIndices=new List<int>();
                var ordered=(int[])chart.InputTriangleIndices.Clone(); Array.Sort(ordered);
                var provenance=new int[ordered.Length]; int owner=-1,material=-1;
                var patch=new StructureProxyBuilder.Patch { Normal=chart.Normal };
                patch.Report.Id="coarse-source-chart";
                for(int i=0;i<ordered.Length;i++)
                {
                    work.Take(); int f=ordered[i];
                    Require(f>=0 && f<faceCount && selected.Add(f),"Invalid or duplicate source face in complete chart provenance.");
                    int sourceId=input.SourceTriangleIds[f], currentOwner=input.FaceOwners[f];
                    int currentMaterial=input.FaceMaterials==null?-1:input.FaceMaterials[f];
                    Require(sourceId>=0 && sourceIds.Add(sourceId),"Invalid or duplicate stable source-triangle identifier.");
                    Require(currentOwner>=0,"Unknown source ownership cannot be consolidated.");
                    if(i==0) { owner=currentOwner; material=currentMaterial; }
                    Require(owner==currentOwner,"A coarse chart cannot cross source owners.");
                    Require(material==currentMaterial,"A coarse chart cannot cross source materials.");
                    var a=SourcePoint(input,f*3); var b=SourcePoint(input,f*3+1); var c=SourcePoint(input,f*3+2);
                    Require(CompatibleFacing(a,b,c,chart.Normal,policy.PlaneAngleDegrees),
                        "Source faces are not consistently co-directional with the chart.");
                    int start=sourcePositions.Count; sourcePositions.Add(a); sourcePositions.Add(b); sourcePositions.Add(c);
                    sourceIndices.Add(start); sourceIndices.Add(start+1); sourceIndices.Add(start+2);
                    patch.Faces.Add(new StructureProxyBuilder.Face { A=a,B=b,C=c,SourceIndex=f }); provenance[i]=sourceId;
                }
                CompactReference(chart,policy.PlaneAngleDegrees,work,out var referencePositions,out var referenceIndices);
                proof.BeforeTriangles=referenceIndices.Length/3;
                // Construction is a detached proposal under the explicit coarse-stage contract.
                // Legacy clustering/contour settings remain untouched. All accepted geometry
                // still passes exact domains, original protection and independent interval proofs.
                var localPolicy=CopyPolicy(policy,work.Remaining,options.MaximumSurfaceError);
                var rebuilt=new StructureProxyGridMesher.Output();
                bool built=StructureProxyPlanarUnion.TryEmit(patch,localPolicy,rebuilt,token,out var union);
                work.Charge(union.WorkComparisons);
                Require(built,"Fresh source-union reconstruction rejected: "+union.RejectionStage);
                Require(union.FilledHoles==0 && union.RemovedComponents==0 && union.HasGlobalSurfaceErrorBound,
                    "Intentional aperture filling or component removal has no global two-way certificate in this prototype.");
                proof.AfterTriangles=rebuilt.Indices.Count/3;
                Require(proof.AfterTriangles<proof.BeforeTriangles,"Certified replacement must reduce the current family triangle count.");
                Require(union.SupportedSurfaceErrorBound<=options.MaximumSurfaceError,
                    "The fitted-plane bound exceeds the explicit coarse-shell surface limit.");
                var positions=rebuilt.Positions.ToArray(); var indices=rebuilt.Indices.ToArray();
                var source=sourcePositions.ToArray(); var sourceIx=sourceIndices.ToArray();
                var projection=new[]{Projection(chart.Normal)};
                CheckProjection(source,sourceIx,positions,indices,projection,work,"candidate outside complete source projection");
                CheckProjection(positions,indices,source,sourceIx,projection,work,"source projection missing from candidate");
                CheckProjection(referencePositions,referenceIndices,positions,indices,projection,work,"candidate outside reference projection");
                CheckProjection(positions,indices,referencePositions,referenceIndices,projection,work,"reference projection missing from candidate");
                proof.ExactProjectedFootprint=true;
                CheckProtectedBoundary(referencePositions,referenceIndices,positions,indices,chart.Normal,policy,work,proof);
                proof.ProtectedBoundaryPreserved=true;
                bool fiberCertified=TryCommonProjectionHeightBound(source,positions,chart.Normal,
                    options.MaximumSurfaceError,work.Remaining,token,out double fiberBound,out long fiberWork);
                work.Charge(fiberWork);
                if(fiberCertified) {
                    proof.SourceToShellUpperBound=proof.ShellToSourceUpperBound=fiberBound;
                    proof.UsedCommonProjectionHeightBound=true;
                } else {
                    var forward=StructureProxySurfaceDistanceCertificate.Certify(source,sourceIx,positions,indices,
                        options.MaximumSurfaceError,work.Remaining,options.MaximumProofDepth,token);
                    work.Charge(forward.Work);
                    Require(forward.Passed,"Complete source-to-shell certificate rejected: "+forward.Reason);
                    proof.SourceToShellUpperBound=forward.UpperBound;
                    var reverse=StructureProxySurfaceDistanceCertificate.Certify(positions,indices,source,sourceIx,
                        options.MaximumSurfaceError,work.Remaining,options.MaximumProofDepth,token);
                    work.Charge(reverse.Work);
                    Require(reverse.Passed,"Complete shell-to-source certificate rejected: "+reverse.Reason);
                    proof.ShellToSourceUpperBound=reverse.UpperBound;
                }
                token.ThrowIfCancellationRequested();
                candidate=new Candidate { Positions=positions,Indices=indices,InputTriangleIndices=ordered,
                    SourceTriangleIds=provenance,OwnerId=owner,MaterialId=material };
                proof.Passed=true; proof.Conflict=string.Empty; return true;
            }
            catch(Conflict rejected) { proof.Conflict=rejected.Message; return false; }
            catch(StructureProxyExactGeometry.ProofRejectedException rejected)
            { token.ThrowIfCancellationRequested(); proof.Conflict=rejected.Message; return false; }
            finally { proof.Work=work?.Used??0; }
        }
        static StructureProxySettings CopyPolicy(StructureProxySettings s,int remaining,float surfaceError) => new StructureProxySettings {
            CellSize=s.CellSize,ContourTolerance=surfaceError,PlaneDistanceTolerance=surfaceError,
            PlaneAngleDegrees=s.PlaneAngleDegrees,MinimumComponentArea=s.MinimumComponentArea,FillSmallHoles=s.FillSmallHoles,
            MaximumHoleArea=s.MaximumHoleArea,MaximumHoleDiameter=s.MaximumHoleDiameter,ExtrusionDepth=s.ExtrusionDepth,
            Regions=s.Regions==null?Array.Empty<StructureProxyRegion>():(StructureProxyRegion[])s.Regions.Clone(),
            MaxPlaneComparisons=remaining };
        static Vector3 SourcePoint(StructureProxyInput input,int index)
        {
            int id=input.Indices[index]; Require(id>=0 && id<input.Positions.Length,"Invalid source vertex index.");
            var point=input.Positions[id]; Require(Finite(point),"Nonfinite source position."); return point;
        }
        static void CompactReference(Chart chart,float angle,Budget work,out Vector3[] positions,out int[] indices)
        {
            Require(chart.ReferencePositions!=null && chart.ReferenceIndices!=null && chart.ReferenceIndices.Length>0 &&
                chart.ReferenceIndices.Length%3==0 && chart.ReferenceIndices.Length/3<=10000,"Invalid current family reference geometry.");
            var map=new Dictionary<int,int>(); var list=new List<Vector3>(); indices=new int[chart.ReferenceIndices.Length];
            for(int i=0;i<indices.Length;i++) {
                work.Take(); int id=chart.ReferenceIndices[i];
                Require(id>=0 && id<chart.ReferencePositions.Length,"Invalid reference vertex index.");
                if(!map.TryGetValue(id,out int local)) {
                    var point=chart.ReferencePositions[id];Require(Finite(point),"Nonfinite reference position.");
                    local=list.Count;map.Add(id,local);list.Add(point);
                }
                indices[i]=local;
            }
            positions=list.ToArray();
            for(int i=0;i<indices.Length;i+=3) {
                work.Take(); var a=positions[indices[i]];var b=positions[indices[i+1]];var c=positions[indices[i+2]];
                Require(CompatibleFacing(a,b,c,chart.Normal,angle),"Reference faces are not consistently co-directional with the chart.");
                var cross=Vector3.Cross(b-a,c-a);
                Require(cross.sqrMagnitude>1e-16f && Finite(cross),"Reference contains runtime-degenerate triangles.");
            }
        }
        static bool CompatibleFacing(Vector3 a,Vector3 b,Vector3 c,Vector3 normal,float angle)
        {
            double ux=(double)b.x-a.x,uy=(double)b.y-a.y,uz=(double)b.z-a.z;
            double vx=(double)c.x-a.x,vy=(double)c.y-a.y,vz=(double)c.z-a.z;
            double x=uy*vz-uz*vy,y=uz*vx-ux*vz,z=ux*vy-uy*vx;
            double squared=x*x+y*y+z*z,dot=x*normal.x+y*normal.y+z*normal.z;
            double cosine=Math.Cos(angle*Math.PI/180);
            return Finite(squared) && squared>0 && dot>0 && dot*dot>=squared*NormSquared(normal)*cosine*cosine;
        }
        static int ProjectionAxis(Vector3 normal)
        {
            float x=Math.Abs(normal.x),y=Math.Abs(normal.y),z=Math.Abs(normal.z);
            return x>=y && x>=z?0:y>=z?1:2;
        }
        static StructureProxyApertureGuard.Chart Projection(Vector3 normal)
        {
            int axis=ProjectionAxis(normal);
            if(axis==0)return new StructureProxyApertureGuard.Chart(new Vector3(0,1,0),new Vector3(0,0,1));
            if(axis==1)return new StructureProxyApertureGuard.Chart(new Vector3(1,0,0),new Vector3(0,0,1));
            return new StructureProxyApertureGuard.Chart(new Vector3(1,0,0),new Vector3(0,1,0));
        }
        /// <summary>Conditional height-range bound, NOT a standalone surface-equivalence proof.
        /// The caller must first prove equality of the complete closed occupied projections
        /// under Projection(normal). Its kernel is the exact unit coordinate axis e_k.
        /// For any two points on one fiber, ||p-q||=|normal.(p-q)|/|normal[k]|.
        /// Every triangle's linear height lies between its vertex extrema. Cross-extrema of
        /// the two complete surfaces therefore bound both directions, including overlapping
        /// layers and degenerate projections. Exact dyadic input arithmetic includes the
        /// emitted float-plane residual; no normalized basis or ideal-plane assumption is used.</summary>
        internal static bool TryCommonProjectionHeightBound(Vector3[] source,Vector3[] candidate,
            Vector3 normal,float limit,int maxWork,CancellationToken token,out double upperBound,out long used)
        {
            token.ThrowIfCancellationRequested();upperBound=double.PositiveInfinity;used=0;
            var work=new Budget(maxWork,token);
            try {
                work.Take();
                Require(source!=null && source.Length>0 && candidate!=null && candidate.Length>0,
                    "Empty common-projection height input.");
                Require(Finite(normal) && NormSquared(normal)>0 && Finite(limit) && limit>=0,
                    "Invalid common-projection height input.");
                int axis=ProjectionAxis(normal);var n=new ExactPoint(normal);
                Q divisor=n.Axis(axis);if(divisor.Sign<0)divisor=-divisor;
                Require(!divisor.IsZero,"Projection kernel is parallel to the selected height functional.");
                HeightRange(source,n,work,out Q sourceMin,out Q sourceMax);
                HeightRange(candidate,n,work,out Q candidateMin,out Q candidateMax);
                work.Take();Q bound=sourceMax-candidateMin,other=candidateMax-sourceMin;
                if(other>bound)bound=other;bound/=divisor;
                if(bound>Q.FromFloat(limit))return false;
                double reported=bound.ToDouble();
                Require(Finite(reported) && reported>=0,"Unrepresentable common-projection height bound.");
                // BigInteger casts and division may each round. Verify the reported bound
                // against the exact rational; do not assume a single ULP is sufficient.
                for(int step=0;step<8;step++) {
                    work.Take();
                    if(Q.FromDouble(reported)>=bound) {
                        Require(reported<=limit,"Upward height bound exceeds the requested limit.");
                        upperBound=reported;return true;
                    }
                    reported=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(reported)+1);
                    Require(Finite(reported),"Unrepresentable upward height bound.");
                }
                return false;
            }
            catch(Conflict) {token.ThrowIfCancellationRequested();return false;}
            catch(StructureProxyExactGeometry.ProofRejectedException) {token.ThrowIfCancellationRequested();return false;}
            finally {used=work.Used;}
        }
        static void HeightRange(Vector3[] vertices,ExactPoint normal,Budget work,out Q min,out Q max)
        {
            min=max=Q.Zero;
            for(int i=0;i<vertices.Length;i++) {
                work.Take();Require(Finite(vertices[i]),"Nonfinite common-projection vertex.");
                var p=new ExactPoint(vertices[i]);Q height=normal.X*p.X+normal.Y*p.Y+normal.Z*p.Z;
                if(i==0 || height<min)min=height;if(i==0 || height>max)max=height;
            }
        }
        static void CheckProjection(Vector3[] source,int[] sourceIndices,Vector3[] target,int[] targetIndices,
            StructureProxyApertureGuard.Chart[] charts,Budget work,string label)
        {
            work.Take();var result=StructureProxyApertureGuard.Certify(source,sourceIndices,target,targetIndices,charts,work.Remaining,work.Token);
            work.Charge(result.Work);Require(result.Passed,"Exact projected-domain conflict ("+label+"): "+result.Reason);
        }
        static void ValidateRegions(StructureProxyRegion[] regions,Budget work)
        {
            if(regions==null)return;
            foreach(var region in regions) {work.Take();var size=region.Bounds.size;
                Require(Finite(region.Bounds.center) && Finite(size) && size.x>=0 && size.y>=0 && size.z>=0,
                    "Invalid protection region bounds.");}
        }
        static List<Segment> Boundary(Vector3[] positions,int[] indices,Budget work)
        {
            var ids=new Dictionary<Vector3,int>();var points=new List<Vector3>();var local=new int[positions.Length];
            for(int i=0;i<positions.Length;i++) {work.Take();var point=positions[i];if(!ids.TryGetValue(point,out int id)){id=points.Count;ids.Add(point,id);points.Add(point);}local[i]=id;}
            var edges=new Dictionary<(int,int),int>();
            for(int i=0;i<indices.Length;i+=3)for(int k=0;k<3;k++) {work.Take();int a=local[indices[i+k]],b=local[indices[i+(k+1)%3]];
                Require(a!=b,"Collapsed reference/candidate edge.");var key=(Math.Min(a,b),Math.Max(a,b));edges.TryGetValue(key,out int balance);edges[key]=balance+(a<b?1:-1);}
            var result=new List<Segment>();foreach(var edge in edges)if(edge.Value!=0)result.Add(new Segment(points[edge.Key.Item1],points[edge.Key.Item2]));
            return result;
        }
        static bool Protected(Segment edge,Vector3 normal,StructureProxySettings policy,Budget work)
        {
            if(policy.Regions==null)return false;
            double length=Math.Sqrt(NormSquared(normal));
            foreach(var region in policy.Regions) {
                work.Take();
                if(!region.ProtectBoundary && !region.ProtectOpenings)continue;
                var min=region.Bounds.min;var max=region.Bounds.max;bool overlap=true;
                for(int axis=0;axis<3;axis++) {
                    double pad=Math.Abs(Component(normal,axis))/length*policy.PlaneDistanceTolerance;
                    double lo=Math.Min(Component(edge.A,axis),Component(edge.B,axis))-pad;
                    double hi=Math.Max(Component(edge.A,axis),Component(edge.B,axis))+pad;
                    if(lo>Component(max,axis) || hi<Component(min,axis)){overlap=false;break;}
                }
                if(overlap)return true;
            }
            return false;
        }
        static void CheckProtectedBoundary(Vector3[] reference,int[] referenceIndices,Vector3[] candidate,int[] candidateIndices,
            Vector3 normal,StructureProxySettings policy,Budget work,Proof proof)
        {
            var before=Boundary(reference,referenceIndices,work);var after=Boundary(candidate,candidateIndices,work);
            foreach(var edge in before) {
                work.Take();if(!Protected(edge,normal,policy,work))continue;
                ++proof.ProtectedEdges;Require(CoveredSegment(edge,after,work),"Protected reference boundary segment would move or disappear.");
            }
        }
        static bool Collinear(ExactPoint delta,ExactPoint point) =>
            (delta.Y*point.Z-delta.Z*point.Y).IsZero && (delta.Z*point.X-delta.X*point.Z).IsZero &&
            (delta.X*point.Y-delta.Y*point.X).IsZero;
        static bool CoveredSegment(Segment edge,List<Segment> candidates,Budget work)
        {
            var a=new ExactPoint(edge.A);var delta=new ExactPoint(edge.B)-a;
            int axis=Math.Abs((double)edge.B.x-edge.A.x)>=Math.Abs((double)edge.B.y-edge.A.y)?0:1;
            if(Math.Abs((double)edge.B.z-edge.A.z)>Math.Abs(Component(edge.B,axis)-Component(edge.A,axis)))axis=2;
            var spans=new List<(Q low,Q high)>();
            foreach(var candidate in candidates) {
                work.Take();var c=new ExactPoint(candidate.A)-a;var d=new ExactPoint(candidate.B)-a;
                if(!Collinear(delta,c)||!Collinear(delta,d))continue;
                Q t0=c.Axis(axis)/delta.Axis(axis),t1=d.Axis(axis)/delta.Axis(axis);
                Q low=t0<t1?t0:t1,high=t0>t1?t0:t1;if(low<Q.Zero)low=Q.Zero;if(high>Q.One)high=Q.One;
                if(low<=high)spans.Add((low,high));
            }
            for(int i=1;i<spans.Count;i++) {var span=spans[i];int j=i-1;while(j>=0){work.Take();if(spans[j].low<=span.low)break;spans[j+1]=spans[j];--j;}spans[j+1]=span;}
            Q covered=0;foreach(var span in spans){work.Take();if(span.low>covered)return false;if(span.high>covered)covered=span.high;if(covered>=Q.One)return true;}
            return false;
        }
        static double Component(Vector3 p,int axis) => axis==0?p.x:axis==1?p.y:p.z;
        static double NormSquared(Vector3 p) => (double)p.x*p.x+(double)p.y*p.y+(double)p.z*p.z;
        static bool Finite(Vector3 p) => Finite(p.x)&&Finite(p.y)&&Finite(p.z);
        static bool Finite(double value) => !double.IsNaN(value)&&!double.IsInfinity(value);
        static void Require(bool condition,string reason) { if(!condition)throw new Conflict(reason); }
    }
}
