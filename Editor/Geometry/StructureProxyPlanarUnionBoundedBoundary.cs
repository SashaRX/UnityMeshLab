using System;
using System.Collections.Generic;
using UnityEngine;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyPlanarUnion
    {
        sealed class PolicyReference
        {
            internal readonly StructureProxyBuilder.Patch Surface=new StructureProxyBuilder.Patch();
            internal readonly List<MaskBounds> OriginalHoleBounds=new List<MaskBounds>();
            internal double Rounding,SourceSupportedBound;
            internal float SourceSampleError;
        }
        struct MaskBounds
        {
            internal double X0,Y0,Z0,X1,Y1,Z1;
        }
        static PolicyReference FreezePolicyReference(Cap policyCap,Cap sourceCap,List<List<int>> sourceLoops,
            StructureProxyBuilder.Patch source,Frame frame,Work work)
        {
            var reference=new PolicyReference();
            var positions=WorldPoints(policyCap,frame,out reference.Rounding);
            // Copy triangle coordinates, not mutable cap IDs/indices. Validation may rotate
            // anchors and optimization compacts IDs; neither may redefine this reference.
            for(int t=0;t<policyCap.Indices.Count;t+=3){
                work.Check();reference.Surface.Faces.Add(new StructureProxyBuilder.Face{
                    A=positions[policyCap.Indices[t]],B=positions[policyCap.Indices[t+1]],C=positions[policyCap.Indices[t+2]]});
            }
            var sourcePositions=WorldPoints(sourceCap,frame,out double sourceRounding);
            reference.SourceSupportedBound=(frame.High-frame.Low)*.5+(frame.Epsilon*16+frame.Residual+sourceRounding);
            reference.SourceSampleError=SampleError(source,sourcePositions,sourceCap.Indices,work);
            foreach(var loop in sourceLoops){
                work.Check();if(Area(loop,sourceCap.Points)>=0)continue;
                var bounds=new MaskBounds{X0=double.PositiveInfinity,Y0=double.PositiveInfinity,Z0=double.PositiveInfinity,
                    X1=double.NegativeInfinity,Y1=double.NegativeInfinity,Z1=double.NegativeInfinity};
                foreach(int id in loop){
                    work.Check();var p=frame.World(sourceCap.Points[id]);
                    bounds.X0=Math.Min(bounds.X0,Math.Min(p.X,(float)p.X));bounds.Y0=Math.Min(bounds.Y0,Math.Min(p.Y,(float)p.Y));bounds.Z0=Math.Min(bounds.Z0,Math.Min(p.Z,(float)p.Z));
                    bounds.X1=Math.Max(bounds.X1,Math.Max(p.X,(float)p.X));bounds.Y1=Math.Max(bounds.Y1,Math.Max(p.Y,(float)p.Y));bounds.Z1=Math.Max(bounds.Z1,Math.Max(p.Z,(float)p.Z));
                }
                reference.OriginalHoleBounds.Add(bounds);
            }
            return reference;
        }
        static double PolicyBound(PolicyReference reference,double displacement,double finalRounding,Frame frame)
        {
            // The two meshes round independently around the same flattened policy domain.
            // Source height and intentionally filled area do not enter this certificate.
            double numerical=frame.Epsilon*32+frame.Residual;
            return (reference.Rounding+finalRounding)+(displacement+numerical);
        }
        // This opt-in preserves boundary topology, not exact occupied area. Each final edge
        // owns an immutable original chain. Monotone chord projection makes that chain a
        // graph; the intervening strip is within the certified distance of BOTH boundaries.
        // Taking the maximum over those chains is nonaccumulating under sequential removals.
        static Cap BoundedBoundaryCleanup(Cap cap,List<List<int>> loops,StructureProxySettings settings,
            Frame frame,Work work,Evidence proof,float explicitLimit)
            =>BoundedBoundaryCleanupAgainstReference(cap,loops,settings,frame,work,proof,explicitLimit,null);
        static Cap BoundedBoundaryCleanupAgainstReference(Cap cap,List<List<int>> loops,StructureProxySettings settings,
            Frame frame,Work work,Evidence proof,float explicitLimit,PolicyReference reference)
        {
            var world=WorldPoints(cap,frame,out double rounding);
            double reserve=(frame.High-frame.Low)*.5+(frame.Epsilon*16+frame.Residual+rounding);
            if(reference!=null)reserve=Math.Max(reserve,PolicyBound(reference,0,rounding,frame));
            double allowance=Math.Min(explicitLimit,Math.Min(settings.ContourTolerance,settings.PlaneDistanceTolerance))-reserve;
            if(!Finite(allowance)||allowance<=0)return cap;
            var context=new BoundedBoundaryContext(cap,loops,world,frame,settings,work,allowance,reference);
            if(!context.InitialTopology())return cap;
            var result=RemoveVertices(cap,loops,work,frame,true,context);
            if(ReferenceEquals(result,cap))return cap;
            proof.BoundedBoundaryVerticesRemoved=context.Removed;
            proof.BoundaryDisplacementBound=context.Displacement;
            proof.BoundaryProjectedAreaChange=context.AreaChange.ToDouble();
            if(!Finite(proof.BoundaryProjectedAreaChange))throw new Rejected();
            return result;
        }
        static Cap RemoveCertifiedInteriorVertices(Cap cap,List<List<int>> loops,StructureProxySettings settings,Frame frame,Work work)
        {
            // Compaction changes point IDs, so rebuild the exact views before further edits.
            // Never replace the certified embedding with diagonals validated only in a
            // different floating projection (especially for permissive plane-angle settings).
            var context=new BoundedBoundaryContext(cap,loops,WorldPoints(cap,frame,out _),frame,settings,work,0);
            return context.InitialTopology()?RemoveVertices(cap,loops,work,frame,false,context):cap;
        }
        static Cap PreferValidatedStrictCap(Cap original,List<List<int>> originalLoops,Cap bounded,
            StructureProxyBuilder.Patch patch,StructureProxySettings settings,Frame frame,Work work,Evidence proof,float explicitLimit)
            =>PreferValidatedStrictCapAgainstReference(original,originalLoops,bounded,patch,settings,frame,work,proof,explicitLimit,null);
        static Cap PreferValidatedStrictCapAgainstReference(Cap original,List<List<int>> originalLoops,Cap bounded,
            StructureProxyBuilder.Patch patch,StructureProxySettings settings,Frame frame,Work work,Evidence proof,float explicitLimit,PolicyReference reference)
        {
            // Both alternatives cover the same admitted source domain. A successful local
            // boundary cleanup is not necessarily smaller than the strict polygon ear path.
            // Never compare against an absent patch or discard a newly recovered surface.
            try{
                var strict=SimplifyCaps(original,originalLoops,frame.Epsilon,work,frame);
                bool boundedValid=ValidatedCandidate(bounded,patch,settings,frame,work,proof,proof.BoundaryDisplacementBound,proof.BoundaryProjectedAreaChange,explicitLimit,reference);
                if(boundedValid&&strict.Indices.Count>bounded.Indices.Count)return bounded;
                if(!ValidatedCandidate(strict,patch,settings,frame,work,proof,0,0,double.PositiveInfinity,reference))return bounded;
                proof.BoundedBoundaryVerticesRemoved=0;proof.BoundaryDisplacementBound=0;proof.BoundaryProjectedAreaChange=0;
                return strict;
            }
            catch(Rejected){
                // Optional geometry failure may retain the bounded candidate. Exhaustion
                // never receives a fresh budget and never publishes a partial candidate.
                if(work.Used>work.Limit)throw;
                return bounded;
            }
        }
        static bool ValidatedCandidate(Cap cap,StructureProxyBuilder.Patch patch,StructureProxySettings settings,Frame frame,
            Work work,Evidence proof,double displacement,double areaChange,double explicitLimit,PolicyReference reference)
        {
            try{
                var loops=Boundary(cap,frame.Epsilon,work);
                var positions=WorldPoints(cap,frame,out double rounding);
                if(!ValidateWorld(cap,positions,frame,work))return false;
                double area=0;foreach(var loop in loops){work.Check();area+=Area(loop,cap.Points);}
                double expected=proof.SourceProjectedArea+proof.FilledProjectedArea-proof.RemovedProjectedArea+areaChange;
                if(Math.Abs(area-expected)>Math.Max(frame.Epsilon*frame.Epsilon*64,Math.Abs(expected)*1e-8))return false;
                double numerical=frame.Epsilon*16+frame.Residual+rounding;
                double bound=reference==null?(frame.High-frame.Low)*.5+numerical+displacement:PolicyBound(reference,displacement,rounding,frame);
                double limit=Math.Min(explicitLimit,Math.Min(settings.PlaneDistanceTolerance,settings.ContourTolerance));
                if(!Finite(bound)||(reference==null||Finite(explicitLimit))&&(bound>limit||Finite(explicitLimit)&&RoundUp(bound)>limit))return false;
                if(reference!=null&&Finite(explicitLimit)){
                    double cumulative=(frame.High-frame.Low)*.5+numerical+displacement;
                    if(!Finite(cumulative)||RoundUp(cumulative)>limit)return false;
                }
                if(reference!=null&&(reference.SourceSupportedBound>Math.Min(settings.PlaneDistanceTolerance,settings.ContourTolerance)||
                    reference.SourceSampleError>RoundUp(reference.SourceSupportedBound)+frame.Epsilon*16))return false;
                return SampleError(reference==null?patch:reference.Surface,positions,cap.Indices,work)<=RoundUp(bound)+frame.Epsilon*16;
            }
            catch(Rejected){if(work.Used>work.Limit)throw;return false;}
        }
        readonly struct Q
        {
            internal readonly R X,Y;
            internal Q(R x,R y){X=x;Y=y;}
        }
        sealed class BoundedBoundaryContext
        {
            readonly Cap cap;
            readonly List<List<int>> loops;
            readonly Q[] exact,rounded;
            readonly Vector3[] world;
            readonly Frame frame;
            readonly StructureProxySettings settings;
            readonly Work work;
            readonly R allowanceSquared,basisFactorSquared;
            readonly HashSet<int> protectedOpenings=new HashSet<int>();
            readonly PolicyReference policyReference;
            readonly int dominantAxis;
            internal int Removed;
            internal float Displacement;
            internal R AreaChange;

            internal BoundedBoundaryContext(Cap cap,List<List<int>> loops,Vector3[] world,Frame frame,
                StructureProxySettings settings,Work work,double allowance)
                :this(cap,loops,world,frame,settings,work,allowance,null){}
            internal BoundedBoundaryContext(Cap cap,List<List<int>> loops,Vector3[] world,Frame frame,
                StructureProxySettings settings,Work work,double allowance,PolicyReference reference)
            {
                this.cap=cap;this.loops=loops;this.world=world;this.frame=frame;this.settings=settings;this.work=work;
                policyReference=reference;
                exact=new Q[cap.Points.Count];rounded=new Q[cap.Points.Count];
                int axis=Math.Abs(frame.N.X)>=Math.Abs(frame.N.Y)&&Math.Abs(frame.N.X)>=Math.Abs(frame.N.Z)?0:Math.Abs(frame.N.Y)>=Math.Abs(frame.N.Z)?1:2;
                dominantAxis=axis;
                double direction=axis==0?frame.N.X:axis==1?frame.N.Y:frame.N.Z;
                for(int i=0;i<exact.Length;i++){
                    work.Check();exact[i]=new Q(R.FromDouble(cap.Points[i].X),R.FromDouble(cap.Points[i].Y));
                    var p=world[i];float x=axis==0?p.y:axis==1?p.z:p.x,y=axis==0?p.z:axis==1?p.x:p.y;
                    rounded[i]=direction>0?new Q(R.FromFloat(x),R.FromFloat(y)):new Q(R.FromFloat(y),R.FromFloat(x));
                }
                var allowed=R.FromDouble(allowance);allowanceSquared=allowed*allowed;
                // L1 basis lengths conservatively bound the affine map's Euclidean norm.
                // Rational evaluation avoids underestimating even this deliberately loose bound.
                R factor=R.FromDouble(Math.Abs(frame.U.X))+R.FromDouble(Math.Abs(frame.U.Y))+R.FromDouble(Math.Abs(frame.U.Z))+
                    R.FromDouble(Math.Abs(frame.V.X))+R.FromDouble(Math.Abs(frame.V.Y))+R.FromDouble(Math.Abs(frame.V.Z));
                basisFactorSquared=factor*factor;
                foreach(var loop in loops){
                    work.Check();if(LoopArea(loop,exact)>=R.Zero||!Protected(loop,cap.Points,settings,frame,true))continue;
                    foreach(int id in loop){work.Check();protectedOpenings.Add(id);}
                }
            }
            R Turn(Q a,Q b,Q c){work.Check();return (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);}
            bool On(Q p,Q a,Q b)
            {
                if(!Turn(a,b,p).IsZero)return false;
                return (p.X-a.X)*(p.X-b.X)+(p.Y-a.Y)*(p.Y-b.Y)<=R.Zero;
            }
            bool Intersects(Q a,Q b,Q c,Q d)
            {
                work.Check();
                if(Max(a.X,b.X)<Min(c.X,d.X)||Max(c.X,d.X)<Min(a.X,b.X)||Max(a.Y,b.Y)<Min(c.Y,d.Y)||Max(c.Y,d.Y)<Min(a.Y,b.Y))return false;
                var abC=Turn(a,b,c);var abD=Turn(a,b,d);var cdA=Turn(c,d,a);var cdB=Turn(c,d,b);
                return abC.Sign*abD.Sign<0&&cdA.Sign*cdB.Sign<0||On(c,a,b)||On(d,a,b)||On(a,c,d)||On(b,c,d);
            }
            bool EdgeConflict(Q[] points,int a,int b,int c,int d)
            {
                work.Check();
                // A shared endpoint is permissible only as an isolated point intersection.
                if(a==c||a==d||b==c||b==d){
                    if(a==c&&b==d||a==d&&b==c)return true;
                    int shared=a==c||a==d?a:b,other1=shared==a?b:a,other2=shared==c?d:c;
                    return On(points[other1],points[shared],points[other2])||On(points[other2],points[shared],points[other1]);
                }
                return Intersects(points[a],points[b],points[c],points[d]);
            }
            bool InTriangle(Q p,Q a,Q b,Q c)
            {
                work.Check();
                if(p.X<Min(a.X,Min(b.X,c.X))||p.X>Max(a.X,Max(b.X,c.X))||p.Y<Min(a.Y,Min(b.Y,c.Y))||p.Y>Max(a.Y,Max(b.Y,c.Y)))return false;
                int direction=Turn(a,b,c).Sign;
                if(direction==0)return On(p,a,b)||On(p,b,c)||On(p,c,a);
                return Turn(a,b,p).Sign*direction>=0&&Turn(b,c,p).Sign*direction>=0&&Turn(c,a,p).Sign*direction>=0;
            }
            static R Min(R a,R b)=>a<b?a:b;
            static R Max(R a,R b)=>a>b?a:b;
            bool Inside(Q p,List<int> loop,Q[] points)
            {
                bool inside=false;
                for(int i=0,j=loop.Count-1;i<loop.Count;j=i++){
                    work.Check();var a=points[loop[j]];var b=points[loop[i]];
                    if((a.Y>p.Y)!=(b.Y>p.Y)){
                        var turn=Turn(a,b,p);if(turn.Sign==(b.Y-a.Y).Sign)inside=!inside;
                    }
                }
                return inside;
            }
            R LoopArea(List<int> loop,Q[] points)
            {
                R area=R.Zero;for(int i=0;i<loop.Count;i++){work.Check();var a=points[loop[i]];var b=points[loop[(i+1)%loop.Count]];area+=a.X*b.Y-a.Y*b.X;}return area;
            }
            internal bool InitialTopology()
            {
                var ids=new HashSet<int>();var edges=new List<(int,int)>();
                foreach(var loop in loops){
                    if(LoopArea(loop,exact).Sign!=LoopArea(loop,rounded).Sign)return false;
                    for(int i=0;i<loop.Count;i++){work.Check();if(!ids.Add(loop[i]))return false;edges.Add((loop[i],loop[(i+1)%loop.Count]));}
                }
                for(int i=0;i<edges.Count;i++)for(int j=i+1;j<edges.Count;j++){
                    work.Check();var a=edges[i];var b=edges[j];
                    if(EdgeConflict(exact,a.Item1,a.Item2,b.Item1,b.Item2)||EdgeConflict(rounded,a.Item1,a.Item2,b.Item1,b.Item2))return false;
                }
                for(int i=0;i<loops.Count;i++)for(int j=0;j<loops.Count;j++){
                    work.Check();if(i!=j&&Inside(exact[loops[i][0]],loops[j],exact)!=Inside(rounded[loops[i][0]],loops[j],rounded))return false;
                }
                // A consistent dominant-axis orientation plus simple oriented boundaries gives
                // an embedded initial cap. Do not optimize an uncertain rounded immersion.
                for(int t=0;t<cap.Indices.Count;t+=3)if(!Positive(cap.Indices[t],cap.Indices[t+1],cap.Indices[t+2]))return false;
                return true;
            }
            internal bool CertifyChain(List<int> chain,out float displacement)
            {
                displacement=0;var a=exact[chain[0]];var b=exact[chain[chain.Count-1]];
                R dx=b.X-a.X,dy=b.Y-a.Y,length=dx*dx+dy*dy,previous=R.Zero,maximum=R.Zero;
                if(length<=R.Zero)return false;
                for(int i=1;i<chain.Count;i++){
                    work.Check();var p=exact[chain[i]];R along=(p.X-a.X)*dx+(p.Y-a.Y)*dy;
                    if(along<=previous||along>length)return false;previous=along;
                    var turn=Turn(a,b,p);R distance=turn*turn/length;
                    if(distance>maximum)maximum=distance;
                }
                R worldSquared=maximum*basisFactorSquared;
                if(worldSquared>allowanceSquared)return false;
                if(worldSquared.IsZero)return true;
                double square=worldSquared.ToDouble();if(!Finite(square)||square<=0)return false;
                double upper=Math.Sqrt(square)*(1+1e-12);
                if(!Finite(upper))return false;
                displacement=RoundUp(upper);
                if(!Finite(displacement)||R.FromFloat(displacement)*R.FromFloat(displacement)<worldSquared||
                    R.FromFloat(displacement)*R.FromFloat(displacement)>allowanceSquared)return false;
                return true;
            }
            internal bool Unprotected(List<int> chain)
            {
                foreach(int id in chain){work.Check();if(protectedOpenings.Contains(id))return false;}
                // Broad world AABBs deliberately overprotect; no boundary/opening region can
                // be crossed by a swept chain merely because its endpoints lie outside it.
                double x0=double.PositiveInfinity,y0=x0,z0=x0,x1=double.NegativeInfinity,y1=x1,z1=x1;
                foreach(int id in chain){work.Check();var p=frame.World(cap.Points[id]);
                    x0=Math.Min(x0,Math.Min(p.X,world[id].x));y0=Math.Min(y0,Math.Min(p.Y,world[id].y));z0=Math.Min(z0,Math.Min(p.Z,world[id].z));
                    x1=Math.Max(x1,Math.Max(p.X,world[id].x));y1=Math.Max(y1,Math.Max(p.Y,world[id].y));z1=Math.Max(z1,Math.Max(p.Z,world[id].z));}
                if(policyReference!=null){
                    double reserve=frame.Residual+frame.Epsilon*16;
                    foreach(var mask in policyReference.OriginalHoleBounds){
                        work.Check();
                        bool x=x0-reserve<=mask.X1&&x1+reserve>=mask.X0,y=y0-reserve<=mask.Y1&&y1+reserve>=mask.Y0,z=z0-reserve<=mask.Z1&&z1+reserve>=mask.Z0;
                        // Rounded vertices need not remain coplanar. Separation along the
                        // dropped axis cannot certify disjoint dominant-axis footprints.
                        if((dominantAxis==0||x)&&(dominantAxis==1||y)&&(dominantAxis==2||z))return false;
                    }
                }
                double padding=Math.Max(0,settings.PlaneDistanceTolerance)+Math.Max(0,settings.CellSize)*.5+frame.Residual+frame.Epsilon*16;
                foreach(var region in settings.Regions){
                    work.Check();if(!region.ProtectBoundary&&!region.ProtectOpenings)continue;var min=region.Bounds.min;var max=region.Bounds.max;
                    if(x0-padding<=max.x&&x1+padding>=min.x&&y0-padding<=max.y&&y1+padding>=min.y&&z0-padding<=max.z&&z1+padding>=min.z)return false;
                }
                return true;
            }
            internal bool SafeSweep(int a,int v,int b,Dictionary<int,int> boundary)
            {
                foreach(var edge in boundary){
                    work.Check();int c=edge.Key,d=edge.Value;
                    if(c!=a&&c!=v&&c!=b&&(InTriangle(exact[c],exact[a],exact[v],exact[b])||InTriangle(rounded[c],rounded[a],rounded[v],rounded[b])))return false;
                    if(c==a&&d==v||c==v&&d==b)continue;
                    foreach(var pair in new[]{(a,v),(v,b),(b,a)}){
                        work.Check();if(EdgeConflict(exact,pair.Item1,pair.Item2,c,d)||EdgeConflict(rounded,pair.Item1,pair.Item2,c,d))return false;
                    }
                }
                return true;
            }
            internal bool SimpleLink(List<int> link)
            {
                for(int i=0;i<link.Count;i++)for(int j=i+1;j<link.Count;j++){
                    work.Check();if(EdgeConflict(exact,link[i],link[(i+1)%link.Count],link[j],link[(j+1)%link.Count])||
                        EdgeConflict(rounded,link[i],link[(i+1)%link.Count],link[j],link[(j+1)%link.Count]))return false;
                }
                return true;
            }
            internal bool Positive(int a,int b,int c)=>Turn(exact[a],exact[b],exact[c])>R.Zero&&Turn(rounded[a],rounded[b],rounded[c])>R.Zero;
            internal List<int> TriangulateLink(List<int> link,Dictionary<(int,int),int> existingEdges)
            {
                // A simple disk need not admit a strictly positive fan from a boundary
                // vertex. Exact ears preserve every link vertex in both coordinate views.
                var boundaryEdges=new HashSet<(int,int)>();
                for(int i=0;i<link.Count;i++){work.Check();int a=link[i],b=link[(i+1)%link.Count];boundaryEdges.Add(a<b?(a,b):(b,a));}
                var remaining=new List<int>(link);var result=new List<int>();
                while(remaining.Count>3){
                    bool clipped=false;
                    for(int i=0;i<remaining.Count;i++){
                        work.Check();int a=remaining[(i+remaining.Count-1)%remaining.Count],b=remaining[i],c=remaining[(i+1)%remaining.Count];
                        if(!Positive(a,b,c)||!TryRuntimeAnchor(world[a],world[b],world[c],frame,out _))continue;
                        var diagonal=a<c?(a,c):(c,a);
                        if(existingEdges.ContainsKey(diagonal)&&!boundaryEdges.Contains(diagonal))continue;
                        bool blocked=false;
                        foreach(int id in remaining){
                            work.Check();if(id==a||id==b||id==c)continue;
                            if(InTriangle(exact[id],exact[a],exact[b],exact[c])||InTriangle(rounded[id],rounded[a],rounded[b],rounded[c])){blocked=true;break;}
                        }
                        if(blocked)continue;
                        result.Add(a);result.Add(b);result.Add(c);remaining.RemoveAt(i);clipped=true;break;
                    }
                    if(!clipped)return null;
                }
                if(!Positive(remaining[0],remaining[1],remaining[2])||!TryRuntimeAnchor(world[remaining[0]],world[remaining[1]],world[remaining[2]],frame,out _))return null;
                result.AddRange(remaining);return result;
            }
            internal bool AreaMatches(List<int> star,List<int> indices,List<int> replacement,int a,int v,int b)
            {
                R original=R.Zero,result=R.Zero;
                foreach(int t in star){work.Check();original+=Turn(exact[indices[t]],exact[indices[t+1]],exact[indices[t+2]]);}
                for(int t=0;t<replacement.Count;t+=3){work.Check();result+=Turn(exact[replacement[t]],exact[replacement[t+1]],exact[replacement[t+2]]);}
                return a<0?result==original:result==original-Turn(exact[a],exact[v],exact[b]);
            }
            internal void Accepted(int a,int v,int b,float displacement)
            {
                work.Check();Removed++;Displacement=Math.Max(Displacement,displacement);AreaChange-=Turn(exact[a],exact[v],exact[b])/2;
            }
        }
    }
}
