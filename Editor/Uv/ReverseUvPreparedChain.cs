using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static partial class ReverseUvTransfer
    {
        static void InitializePreparedChain(Surface[][] chain,Options options,ref int nextChart,
            ref float width,ref float height,CancellationToken token,Dictionary<Surface,Vector2[]> preparedUv)
        {
            foreach(var surface in chain.SelectMany(l=>l))
            {
                token.ThrowIfCancellationRequested();
                var uv=preparedUv[surface];
                if(!surface.input.usePreparedUv2 || uv.Length!=surface.positions.Length)
                    throw new InvalidOperationException("Reverse regrouping requires the complete ordinary Transfer output.");
                surface.pixels=surface.indices.Select(i=>uv[i]*options.seedResolution).ToArray();
                surface.attachmentSource=CaptureShellAttachmentSource(surface,uv,token);
            }
            float density=Density(chain[0]);
            if(!(density>0)) density=options.seedDensity>0?options.seedDensity:options.seedResolution;
            foreach(var surface in chain.SelectMany(l=>l))
            {
                token.ThrowIfCancellationRequested();
                // Freeze ordinary shells before any projection. A repaired shell
                // supplies valid donor coordinates in an independent local frame;
                // the whole chain is placed together by the final pack.
                AssignCharts(surface,Enumerable.Range(0,surface.faces.Length).ToArray(),ref nextChart);
                surface.preparedRegions=surface.faces.Select(f=>f.chart).ToArray();
                surface.sourceUvCorners=surface.pixels.ToArray();
                var scan=UvAtlasDiagnostics.Measure(Atlas(new[] {surface}),token,
                    comparisonBudget:options.comparisonBudget,collectConflicts:true);
                if(!scan.complete) throw new InvalidOperationException("Ordinary Transfer input audit exceeded its budget.");
                var bad=new HashSet<int>(scan.conflicts.SelectMany(p=>new[] {p.a,p.b}));
                foreach(int f in Enumerable.Range(0,surface.faces.Length))
                    if(Anisotropy(surface,f)>options.maxAnisotropy) bad.Add(f);
                foreach(var shell in Enumerable.Range(0,surface.faces.Length).GroupBy(f=>surface.preparedRegions[f]))
                {
                    var faces=shell.ToArray();
                    if(!faces.Any(bad.Contains)) continue;
                    var patch=faces.SelectMany(f=>Enumerable.Range(f*3,3).Select(c=>surface.positions[surface.indices[c]])).ToArray();
                    var coordinates=faces.SelectMany(f=>Enumerable.Range(f*3,3).Select(c=>surface.pixels[c])).ToArray();
                    var frames=faces.Select(f=>surface.metricFrames[f]).ToArray();
                    var original=(Vector2[])coordinates.Clone();
                    var attachmentCorners=faces.SelectMany(f=>Enumerable.Range(f*3,3)).ToArray();
                    coordinates=RepairPreparedShell(patch,coordinates,frames,options,token,surface.attachmentSource?.ForPatch(attachmentCorners,coordinates,token));
                    double worldArea=frames.Sum(f=>f.length*f.y),uvArea=0;
                    for(int t=0;t<coordinates.Length;t+=3)
                        uvArea+=Math.Abs(((double)coordinates[t+1].x-coordinates[t].x)*((double)coordinates[t+2].y-coordinates[t].y)
                            -((double)coordinates[t+1].y-coordinates[t].y)*((double)coordinates[t+2].x-coordinates[t].x));
                    var minimum=coordinates.Aggregate(Vector2.Min);
                    double scale=density*Math.Sqrt(worldArea/uvArea);
                    coordinates=coordinates.Select(p=>new Vector2((float)(((double)p.x-minimum.x)*scale),
                        (float)(((double)p.y-minimum.y)*scale))).ToArray();
                    coordinates=RepairPreparedSharedCorners(patch,coordinates,frames,options.maxAnisotropy,token);
                    var aligned=AlignPreparedRepair(coordinates,original,frames,options);
                    if(aligned!=null && !ReverseUvShellPrecision.Stabilize(coordinates,aligned,frames,options.maxAnisotropy,token)) aligned=null;
                    if(surface.packingCoordinates==null) surface.packingCoordinates=new Vector2[surface.pixels.Length];
                    for(int i=0;i<faces.Length;++i)
                    {
                        surface.faces[faces[i]].localFallback=true;
                        surface.faces[faces[i]].coordinateDomain=aligned==null?shell.Key+1:0;
                        for(int k=0;k<3;++k)
                        {
                            surface.packingCoordinates[faces[i]*3+k]=coordinates[i*3+k];
                            surface.pixels[faces[i]*3+k]=(aligned??coordinates)[i*3+k];
                        }
                    }
                    UvtLog.Info($"[ReverseUV] Whole-shell repair LOD{surface.lod} '{surface.input.key}': {faces.Length} faces; geometry and original shell membership retained.");
                }
            }
            // Retain a repaired shell in the common Forward frame when its
            // healthy faces anchor it uniquely. Contacts with another same-LOD
            // shell detach the complete repair, never its individual triangles.
            foreach(var level in chain)
            {
                var refs=level.SelectMany(s=>Enumerable.Range(0,s.faces.Length).Select(f=>(s,f))).ToArray();
                var active=refs.Where(p=>p.s.faces[p.f].coordinateDomain==0).ToArray();
                var scan=UvAtlasDiagnostics.Measure(CorrespondenceGeometry(active),token,comparisonBudget:options.comparisonBudget,collectConflicts:true);
                if(!scan.complete) throw new InvalidOperationException("Prepared shell repair contact audit exceeded its budget.");
                var regions=new Dictionary<Surface,Dictionary<int,int[]>>();
                foreach(var (a,b) in scan.conflicts)
                    foreach(int index in new[] {a,b})
                    {
                        var (s,f)=active[index];
                        if(!s.faces[f].localFallback) continue;
                        int region=s.preparedRegions[f];
                        // Detached by an earlier contact, with all of its faces.
                        if(s.faces[f].coordinateDomain==region+1) continue;
                        if(!regions.TryGetValue(s,out var faces))
                        {faces=FacesByRegion(s);regions.Add(s,faces);}
                        foreach(int t in faces[region])
                        {
                            s.faces[t].coordinateDomain=region+1;
                            for(int k=0;k<3;++k) s.pixels[t*3+k]=s.packingCoordinates[t*3+k];
                        }
                    }
            }
            foreach(var surface in chain.SelectMany(l=>l)) surface.sourceUvCorners=surface.pixels.ToArray();
            if(options.seedDensity>0)
            {
                // Forward xatlas dimensions may include oversampling. Return to
                // bake density before measuring correspondence tolerance/padding.
                // A binary scale preserves every Float32 coordinate exactly and
                // applies equally to every LOD, including repaired input faces.
                float scale=(float)Math.Pow(2,Math.Ceiling(Math.Log(options.seedDensity/density,2)));
                if(float.IsNaN(scale) || float.IsInfinity(scale) || scale<=0)
                    throw new InvalidOperationException("Prepared Transfer density is invalid.");
                foreach(var surface in chain.SelectMany(l=>l))
                {
                    for(int c=0;c<surface.pixels.Length;++c)
                    {
                        surface.pixels[c]*=scale;
                        if(surface.packingCoordinates!=null) surface.packingCoordinates[c]*=scale;
                    }
                    surface.sourceUvCorners=surface.pixels.ToArray();
                }
                width*=scale;height*=scale;options.seedDensity=density*scale;
            }
        }

        internal static Vector2[] AlignPreparedRepair(Vector2[] repaired,Vector2[] original,
            (double length,double x,double y)[] frames,Options options)
        {
            var healthy=Enumerable.Range(0,frames.Length).Where(f=>TriangleAnisotropy(frames[f],
                original[f*3],original[f*3+1],original[f*3+2])<=options.maxAnisotropy)
                .SelectMany(f=>Enumerable.Range(f*3,3)).ToArray();
            return healthy.Length<3?null:FitShell(repaired,healthy.Select(i=>repaired[i]).ToArray(),
                healthy.Select(i=>original[i]).ToArray(),options.boundaryToleranceTexels,out _);
        }

        static Vector2[] RepairPreparedShell(Vector3[] corners,Vector2[] uv,
            (double length,double x,double y)[] frames,Options options,CancellationToken token,ReverseUvAttachmentSource.Scope attachmentScope=null,
            bool allowPreparedRim=false)
        {
            // A different valid seed can worsen a later whole-shell match.
            // Keep the established repair unless every face also fits its result.
            long comparisons=0;
            var baseline=RepairPreparedShellExisting(corners,uv,frames,options,token,
                count=>comparisons+=count,attachmentScope);
            long remaining=options.comparisonBudget-comparisons;
            if(allowPreparedRim && remaining>0 && TryRepairPreparedRim(corners,uv,frames,options,token,out var wholeRim,remaining)
                && PreparedRimFitsBaseline(corners,wholeRim,baseline,frames,options))
            {
                options.repairTrace?.KeepRim();
                return wholeRim;
            }
            return baseline;
        }

        static Vector2[] RepairPreparedShellExisting(Vector3[] corners,Vector2[] uv,
            (double length,double x,double y)[] frames,Options options,CancellationToken token,
            Action<long> recordComparisons,ReverseUvAttachmentSource.Scope attachmentScope)
        {
            string refusal=null;
            bool Valid(Vector2[] candidate)
            {
                for(int f=0;f<frames.Length;++f)
                {
                    double anisotropy=TriangleAnisotropy(frames[f],candidate[f*3],candidate[f*3+1],candidate[f*3+2]);
                    if(!(anisotropy<=options.maxAnisotropy))
                    {refusal=$"face {f}: anisotropy {anisotropy:G6}, intrinsic {frames[f]}, UV {candidate[f*3].ToString("G9")} / {candidate[f*3+1].ToString("G9")} / {candidate[f*3+2].ToString("G9")}";return false;}
                }
                var scan=UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {uv=candidate,
                    indices=Enumerable.Range(0,candidate.Length).ToArray(),charts=new int[candidate.Length]},token,
                    comparisonBudget:options.comparisonBudget);
                recordComparisons(scan.comparisons);
                refusal=$"contacts {scan.pairs}, collapsed {scan.degenerateFaces}, complete {scan.complete}";
                return scan.complete && scan.pairs==0 && scan.degenerateFaces==0;
            }
            var trace=options.repairTrace;
            var shared=RepairPreparedSharedCorners(corners,uv,frames,options.maxAnisotropy,token);
            if(Valid(shared)) {trace?.Keep(ReverseUvShellRepairTrace.SharedCorners);return shared;}
            // A flat connected patch has an exact whole-shell projection. The
            // acceptance check also rejects folds and near-edge-on faces.
            int largest=Enumerable.Range(0,frames.Length).OrderByDescending(f=>frames[f].length*frames[f].y).First()*3;
            var origin=corners[largest];
            var tangent=MeshGeometry.UnitDirection(corners[largest+1]-origin);
            var normal=MeshGeometry.UnitDirection(Vector3.Cross(corners[largest+1]-origin,corners[largest+2]-origin));
            var bitangent=Vector3.Cross(normal,tangent);
            double span=corners.Max(p=>(p-origin).magnitude);
            if(corners.All(p=>Math.Abs(Vector3.Dot(p-origin,normal))<=span*.001))
            {
                var planar=corners.Select(p=>{
                    double x=(double)p.x-origin.x,y=(double)p.y-origin.y,z=(double)p.z-origin.z;
                    return new Vector2((float)(x*tangent.x+y*tangent.y+z*tangent.z),
                        (float)(x*bitangent.x+y*bitangent.y+z*bitangent.z));
                }).ToArray();
                if(Valid(planar)) {trace?.Keep(ReverseUvShellRepairTrace.Planar);return planar;}
            }
            var arap=ReverseUvSeed.RepairAuthoredCharts(corners,(Vector2[])uv.Clone(),new int[uv.Length],token,out _);
            if(Valid(arap)) {trace?.Keep(ReverseUvShellRepairTrace.Relaxed);return arap;}
            return ParameterizePreparedShell(corners,uv,frames,options,token,attachmentScope,origin,span,Valid,()=>refusal);
        }

        static Vector2[] ParameterizePreparedShell(Vector3[] corners,Vector2[] uv,
            (double length,double x,double y)[] frames,Options options,CancellationToken token,
            ReverseUvAttachmentSource.Scope attachmentScope,Vector3 origin,double span,
            Func<Vector2[],bool> valid,Func<string> refusal)
        {
            // Rebuild only the failed shell, using native chart parameterization.
            // The original triangle count and corner identities must survive.
            XatlasRepack.AcquireNativeSessionForRequiredWork("Reverse shell parameterization",token);
            XatlasAtlas atlas=null;
            try
            {
                token.ThrowIfCancellationRequested();
                var indices=PreparedNativeIndices(corners,out var vertices);
                // xatlas has an absolute area epsilon. Use a detached,
                // recentered chart-sized metric so small genuine input faces
                // are not silently ignored as zero-area native faces.
                double nativeScale=1024/Math.Max(span,1e-20);
                var positions=vertices.SelectMany(p=>new[] {(float)(((double)p.x-origin.x)*nativeScale),
                    (float)(((double)p.y-origin.y)*nativeScale),(float)(((double)p.z-origin.z)*nativeScale)}).ToArray();
                atlas=new XatlasAtlas(token);
                if(XatlasNative.xatlasAddMesh(positions,null,(uint)vertices.Count,indices,(uint)indices.Length)!=0)
                    throw new InvalidOperationException("Connected reverse input shell could not be parameterized.");
                XatlasNative.xatlasComputeCharts();
                XatlasNative.xatlasPackCharts(0,(uint)options.padding,0,512,1,0,0,0,0);
                // A pack a Cancel stopped has no result to check.
                token.ThrowIfCancellationRequested();
                int count=XatlasNative.xatlasGetOutputVertexCount(0);
                if(count<=0 || XatlasNative.xatlasGetOutputIndexCount(0)!=indices.Length)
                    throw new InvalidOperationException("Reverse shell parameterization changed the triangle count.");
                var xref=new uint[count];var coordinates=new float[count*2];var charts=new uint[count];var output=new uint[indices.Length];
                if(XatlasNative.xatlasGetOutputVertexData(0,xref,coordinates,charts,count)!=count
                    || XatlasNative.xatlasGetOutputIndices(0,output,output.Length)!=output.Length)
                    throw new InvalidOperationException("Incomplete reverse shell parameterization.");
                var candidate=new Vector2[corners.Length];
                uint width=XatlasNative.xatlasGetAtlasWidth(),height=XatlasNative.xatlasGetAtlasHeight();
                for(int i=0;i<candidate.Length;++i)
                {
                    if(output[i]>=count || xref[output[i]]!=indices[i])
                        throw new InvalidOperationException("Reverse shell parameterization changed source face identity.");
                    candidate[i]=new Vector2(coordinates[output[i]*2]*width,coordinates[output[i]*2+1]*height);
                }
                var trace=options.repairTrace;
                if(valid(candidate))
                {
                    trace?.Keep(ReverseUvShellRepairTrace.Native,ShellPieces(corners,candidate).Length);
                    return AttachPreparedShells(corners,uv,candidate,frames,options,token,out _,attachmentScope);
                }
                var stitched=RepairPreparedSharedCorners(corners,candidate,frames,options.maxAnisotropy,token);
                if(valid(stitched)) {trace?.Keep(ReverseUvShellRepairTrace.NativeStitched,ShellPieces(corners,stitched).Length);return stitched;}
                // Native parameterization may inflate a near-collinear face
                // for rasterization. Relax the connected output chart rather
                // than detach that face into an intrinsic triangle island.
                var relaxed=ReverseUvSeed.RepairAuthoredCharts(corners,candidate,new int[candidate.Length],token,out _);
                if(valid(relaxed)) {trace?.Keep(ReverseUvShellRepairTrace.NativeRelaxed,ShellPieces(corners,relaxed).Length);return relaxed;}
                throw new InvalidOperationException("Connected reverse shell repair failed its metric/contact audit: "+refusal()+"; no triangle-island fallback was published.");
            }
            finally {try {atlas?.Dispose();} finally {XatlasRepack.ReleaseNativeSession();}}
        }

        static uint[] PreparedNativeIndices(Vector3[] corners,out List<Vector3> vertices)
        {
                vertices=new List<Vector3>();var unique=new Dictionary<Vector3,uint>(ExactVector3Comparer.Instance);var indices=new uint[corners.Length];
                for(int i=0;i<corners.Length;++i)
                {
                    if(!unique.TryGetValue(corners[i],out uint vertex)) {vertex=(uint)vertices.Count;vertices.Add(corners[i]);unique.Add(corners[i],vertex);}
                    indices[i]=vertex;
                }
            return indices;
        }

        // Unity's == takes two positions for one when they are nearer than this; a little over it, since
        // the corners the grid finds are still compared with ==.
        const float SamePositionSquared=1.01e-10f;

        internal static Vector2[] RepairPreparedSharedCorners(Vector3[] corners,Vector2[] uv,
            (double length,double x,double y)[] frames,float limit,CancellationToken token)
        {
            var output=(Vector2[])uv.Clone();
            // Most shells have no face over the limit and need no search for shared corners.
            PointGrid places=null;
            var move=new SharedCornerMove(corners,output,frames);var best=new SharedCornerMove(corners,output,frames);
            for(int pass=0;pass<8;++pass)
            {
                bool changed=false;
                for(int f=0;f<frames.Length;++f)
                {
                    token.ThrowIfCancellationRequested();double old=move.Metric(f);
                    if(old<=limit) continue;
                    if(places==null) places=new PointGrid(corners,SamePositionSquared);
                    int t=f*3;var rest=new[] {(x:0d,y:0d),(x:frames[f].length,y:0d),(x:frames[f].x,y:frames[f].y)};
                    bool found=false;double bestMetric=old;
                    for(int third=0;third<3;++third)
                    {
                        int a=(third+1)%3,b=(third+2)%3;
                        double ex=rest[b].x-rest[a].x,ey=rest[b].y-rest[a].y;
                        double px=rest[third].x-rest[a].x,py=rest[third].y-rest[a].y;
                        double length=Math.Sqrt(ex*ex+ey*ey);
                        double ux=(double)output[t+b].x-output[t+a].x,uy=(double)output[t+b].y-output[t+a].y;
                        double uvLength=Math.Sqrt(ux*ux+uy*uy);
                        if(length<=0 || uvLength<=0) continue;
                        double along=(px*ex+py*ey)/(length*length),height=Math.Abs(ex*py-ey*px)/(length*length);
                        double cross=ux*((double)output[t+third].y-output[t+a].y)-uy*((double)output[t+third].x-output[t+a].x);
                        double sign=cross<0?-1:1;
                        var point=new Vector2((float)(output[t+a].x+ux*along-uy*height*sign),
                            (float)(output[t+a].y+uy*along+ux*height*sign));
                        move.Take(t+third,point,places);
                        if(!move.Fits(f,limit,bestMetric,out double metric)) continue;
                        (move,best)=(best,move);bestMetric=metric;found=true;
                    }
                    if(!found) continue;
                    best.Apply();changed=true;
                }
                if(!changed) break;
            }
            return output;
        }

        // One shared UV vertex moves everywhere in its chart; no incident face is detached and no edge is
        // cut. A move is tried in place and taken back, so that it costs its own faces and not the chart.
        sealed class SharedCornerMove
        {
            readonly Vector3[] corners;
            readonly Vector2[] uv;
            readonly (double length,double x,double y)[] frames;
            readonly List<int> near=new List<int>(),moved=new List<int>();
            readonly List<Vector2> before=new List<Vector2>();
            readonly HashSet<int> faces=new HashSet<int>();
            Vector2 point;

            internal SharedCornerMove(Vector3[] corners,Vector2[] uv,(double length,double x,double y)[] frames)
            {this.corners=corners;this.uv=uv;this.frames=frames;}

            internal double Metric(int f)=>TriangleAnisotropy(frames[f],uv[f*3],uv[f*3+1],uv[f*3+2]);

            /// <summary>The move of the UV vertex at a corner, with every corner that shares its place in the model and in the chart.</summary>
            internal void Take(int corner,Vector2 to,PointGrid places)
            {
                point=to;near.Clear();moved.Clear();before.Clear();faces.Clear();
                places.Within(corners[corner],near);var from=uv[corner];
                foreach(int c in near)
                    if(corners[c]==corners[corner] && uv[c]==from)
                    {moved.Add(c);before.Add(uv[c]);faces.Add(c/3);}
            }

            /// <summary>Whether the move brings a face under the best metric so far and leaves its neighbours within the limit or no worse.</summary>
            internal bool Fits(int face,float limit,double bestMetric,out double metric)
            {
                var old=faces.Where(n=>n!=face).Select(n=>(n,metric:Metric(n))).ToArray();
                Apply();metric=Metric(face);
                bool fits=metric<bestMetric && !old.Any(n=>Metric(n.n)>Math.Max(limit,n.metric));
                for(int i=0;i<moved.Count;++i) uv[moved[i]]=before[i];
                return fits;
            }

            internal void Apply() {foreach(int c in moved) uv[c]=point;}
        }

        // The faces of each prepared region, in their order in the mesh.
        static Dictionary<int,int[]> FacesByRegion(Surface surface)
            =>Enumerable.Range(0,surface.faces.Length).GroupBy(f=>surface.preparedRegions[f]).ToDictionary(g=>g.Key,g=>g.ToArray());

        static void ProjectPreparedChain(Surface[] donor,Surface[] targets,Options options,CancellationToken token)
        {
            var originals=targets.ToDictionary(s=>s,s=>s.pixels.ToArray());
            var originalFaces=targets.ToDictionary(s=>s,s=>s.faces.Select(f=>f.Copy()).ToArray());
            List<Chart> charts;
            using (options.performance?.Measure("Donor chart BVHs", targets[0].lod)) charts=Charts(donor);
            var parents=charts.ToDictionary(c=>c.id);long queries=0;
            ProjectFaces(donor,targets,charts,options,ref queries,token);
            using var shellTiming = options.performance?.Measure("Prepared-shell grouping and underlays", targets[0].lod);
            var moved=new HashSet<(Surface,int)>();
            var regions=targets.ToDictionary(s=>s,FacesByRegion);
            foreach(var surface in targets)
                foreach(var (region,faces) in regions[surface])
                {
                    token.ThrowIfCancellationRequested();
                    bool samePlace=faces.All(f=>surface.faces[f].inherited
                        && surface.faces[f].coordinateDomain==originalFaces[surface][f].coordinateDomain && Enumerable.Range(0,3).All(k=>
                        (surface.pixels[f*3+k]-originals[surface][f*3+k]).magnitude<=options.boundaryToleranceTexels));
                    if(!samePlace && TryKeepChartShape(surface,faces,parents,options,token))
                    {moved.Add((surface,region));continue;}
                    foreach(int f in faces)
                    {
                        var face=surface.faces[f];
                        bool matching=face.inherited && face.coordinateDomain==originalFaces[surface][f].coordinateDomain && Enumerable.Range(0,3).All(k=>
                            (surface.pixels[f*3+k]-originals[surface][f*3+k]).magnitude<=options.boundaryToleranceTexels);
                        for(int k=0;k<3;++k) surface.pixels[f*3+k]=originals[surface][f*3+k];
                        if(!matching) surface.faces[f]=originalFaces[surface][f].Copy();
                    }
                }
            ResolveOverlaps(targets,options,token);
            // A moved shell must be accepted with every face of its prepared
            // island. All unchanged islands remain in their original shared frame.
            bool changed;
            do
            {
                changed=false;
                var refs=targets.SelectMany(s=>Enumerable.Range(0,s.faces.Length).Select(f=>(s,f))).ToArray();
                var reject=new HashSet<(Surface,int)>();
                foreach(var pair in moved)
                    if(regions[pair.Item1][pair.Item2].Any(f=>!pair.Item1.faces[f].inherited)) reject.Add(pair);
                foreach(var part in CorrespondenceDomains(refs))
                {
                    var scan=UvAtlasDiagnostics.Measure(part.geometry,token,comparisonBudget:options.comparisonBudget,collectConflicts:true);
                    if(!scan.complete) throw new InvalidOperationException("Prepared chart contact audit exceeded its budget.");
                    foreach(var (localA,localB) in scan.conflicts)
                    {
                        int a=part.faces[localA],b=part.faces[localB];
                        var x=refs[a];var y=refs[b];
                        if(IsOrderedOverlap(x.s.faces[x.f],y.s.faces[y.f])) continue;
                        if(moved.Contains((x.s,x.s.preparedRegions[x.f]))) reject.Add((x.s,x.s.preparedRegions[x.f]));
                        if(moved.Contains((y.s,y.s.preparedRegions[y.f]))) reject.Add((y.s,y.s.preparedRegions[y.f]));
                    }
                }
                foreach(var (surface,region) in reject)
                {
                    foreach(int f in regions[surface][region])
                    {
                        surface.faces[f]=originalFaces[surface][f].Copy();
                        for(int k=0;k<3;++k) surface.pixels[f*3+k]=originals[surface][f*3+k];
                    }
                    moved.Remove((surface,region));changed=true;
                }
                if(changed) ResolveOverlaps(targets,options,token);
            } while(changed);
            UvtLog.Info(UvtLog.Category.General,$"[ReverseUV] Regroup prepared Transfer: {targets.Sum(s=>s.preparedRegions.Distinct().Count())} intact islands; {moved.Count} whole projected shells; no new projection cuts.");
        }
    }
}
