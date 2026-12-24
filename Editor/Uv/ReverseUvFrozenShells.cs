using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using static SashaRX.UnityMeshLab.FiniteValues;

namespace SashaRX.UnityMeshLab
{
    internal static partial class ReverseUvTransfer
    {
        internal sealed class FrozenShellPlacement
        {
            internal float x,y,rowHeight,width;
        }

        static void LoadPreparedFrozenCoordinates(Surface[][] chain,Dictionary<Surface,Vector2[]> preparedUv,int resolution,CancellationToken token)
        {
            foreach(var surface in chain.SelectMany(l=>l))
            {
                var uv=preparedUv[surface];
                if(!surface.input.usePreparedUv2 || uv.Length!=surface.positions.Length)
                    throw new InvalidOperationException("Frozen reverse requires ordinary Transfer UVs on every LOD.");
                surface.pixels=surface.indices.Select(i=>uv[i]*resolution).ToArray();
                surface.attachmentSource=CaptureShellAttachmentSource(surface,uv,token);
            }
        }

        static void InitializeFrozenShellChain(Surface[][] chain,Options options,Report report,
            ref int nextChart,ref float width,ref float height,CancellationToken token,
            Dictionary<Surface,Vector2[]> preparedUv)
        {
            // Ordinary Transfer is an immutable reference for every finer LOD.
            // Only the coarsest foundation is prepared before correspondence.
            LoadPreparedFrozenCoordinates(chain,preparedUv,options.seedResolution,token);
            // Manual resolution supplies no requested density. Measure the
            // complete prepared foundation before any repair or chart split.
            float requested=options.seedDensity>0?options.seedDensity:Density(chain[0]);
            options.seedDensity=requested;
            foreach(var surface in chain.SelectMany(l=>l))
            {
                var uv=preparedUv[surface];
                if(surface.lod==chain[0][0].lod)
                    preparedUv[surface]=uv=RepairForwardReference(surface,uv,options,token);
                surface.pixels=surface.indices.Select(i=>uv[i]*options.seedResolution).ToArray();
                AssignCharts(surface,Enumerable.Range(0,surface.faces.Length).ToArray(),ref nextChart);
                surface.preparedRegions=surface.faces.Select(f=>f.chart).ToArray();
            }
            foreach(var surface in chain.SelectMany(l=>l))
            {
                var uv=preparedUv[surface];
                var repaired=new List<(int faces,int pieces,string repair)>();int islands=0;
                foreach(var island in Enumerable.Range(0,surface.faces.Length).GroupBy(f=>surface.preparedRegions[f]))
                {
                    ++islands;
                    token.ThrowIfCancellationRequested();
                    var faces=island.ToArray();var corners=faces.SelectMany(f=>Enumerable.Range(f*3,3)).ToArray();
                    // Keep each island in a local frame. A temporary canvas
                    // offset must not round a microscopic UV edge before Repack.
                    var original=corners.Select(c=>uv[surface.indices[c]]).ToArray();
                    var frames=faces.Select(f=>surface.metricFrames[f]).ToArray();
                    var local=NormalizeFrozenDensity(original,frames,requested);
                    if(surface.lod==chain[0][0].lod)
                    {
                        var patch=corners.Select(c=>surface.positions[surface.indices[c]]).ToArray();
                        var healed=UvShellTopologyRepair.TryRepair(patch,local,RepackOptions.Default.arapIterations,token,
                            out _,frames,options.maxAnisotropy,options.comparisonBudget,options.relativeStretchTolerance);
                        if(healed!=null) local=NormalizeFrozenDensity(healed,frames,requested);
                    }
                    if(surface.lod==chain[0][0].lod && !ValidFrozenShell(surface,faces,local,options,token))
                    {
                        var patch=corners.Select(c=>surface.positions[surface.indices[c]]).ToArray();
                        string defect=FrozenShellDefect(surface,faces,local,options,token);
                        var invalid=local;
                        local=TraceShellRepair(options,defect,patch,repaired,
                            ()=>RepairPreparedShell(patch,invalid,frames,options,token,surface.attachmentSource?.ForPatch(corners,invalid,token),allowPreparedRim:true));
                        local=NormalizeFrozenDensity(local,frames,requested);
                        foreach(int f in faces) surface.faces[f].localFallback=true;
                    }
                    for(int c=0;c<corners.Length;++c) surface.pixels[corners[c]]=local[c];
                }
                if(repaired.Count>0) UvtLog.Info(UvtLog.Category.General,DescribeRepairedIslands(surface.input.key,surface.lod,islands,repaired));
                surface.sourceUvCorners=surface.pixels.ToArray();
            }
            options.seedDensity=requested;
            int cuts=0;
            foreach(var surface in chain[0])
            {
                // A UV cut duplicates a seam at existing edges. The foundation's
                // positions, triangle order and UV coordinates remain unchanged.
                var unique=new Dictionary<(Vector3,Vector2),int>();var points=new List<Vector2>();
                var indices=new int[surface.indices.Length];
                for(int c=0;c<indices.Length;++c)
                {
                    var key=(surface.positions[surface.indices[c]],surface.pixels[c]);
                    if(!unique.TryGetValue(key,out int vertex)) {vertex=points.Count;unique.Add(key,vertex);points.Add(key.Item2);}
                    indices[c]=vertex;
                }
                var plan=UvJunctionCuts.Find(points.ToArray(),indices,token,surface.firstHalves);cuts+=plan.cuts;
                foreach(var region in Enumerable.Range(0,surface.faces.Length).GroupBy(f=>plan.regions[f]))
                {
                    int chart=nextChart++;
                    var corners=region.SelectMany(f=>Enumerable.Range(f*3,3)).ToArray();
                    var origin=corners.Select(c=>surface.pixels[c]).Aggregate(Vector2.Min);
                    foreach(int c in corners) surface.pixels[c]=new Vector2(
                        (float)((double)surface.pixels[c].x-origin.x),(float)((double)surface.pixels[c].y-origin.y));
                    foreach(int f in region)
                    {
                        surface.faces[f].chart=chart;surface.faces[f].coordinateDomain=chart+1;
                        surface.faces[f].layer=0;surface.preparedRegions[f]=chart;
                    }
                }
            }
            var seedPoints=chain[0].SelectMany(s=>s.pixels).ToArray();
            width=Math.Max(16,seedPoints.Max(p=>p.x));height=Math.Max(16,seedPoints.Max(p=>p.y));
            options.frozenPlacement=new FrozenShellPlacement {x=width+options.padding,
                rowHeight=height,width=Math.Max(1024,options.seedResolution)};
            report.seedPreparation="frozen-forward-last-lod";
            UvtLog.Info(UvtLog.Category.General,$"[ReverseUV] Frozen ordinary Transfer; foundation LOD{chain[0][0].lod}: {cuts} seam edges, {chain[0].Sum(s=>s.preparedRegions.Distinct().Count())} islands. Finer UVs have not been repaired or cut.");
        }

        static void ProjectFrozenShells(Surface[] donor,Surface[] targets,Options options,
            ref int nextChart,ref float width,ref float height,CancellationToken token)
        {
            var originals=targets.ToDictionary(s=>s,s=>s.pixels.ToArray());
            List<Chart> charts;
            using (options.performance?.Measure("Donor chart BVHs", targets[0].lod)) charts=Charts(donor);
            long queries=0;
            // Face hits are anchor proposals only. No face result is published
            // independently, and no finer island is subdivided or seam-cut.
            ProjectFaces(donor,targets,charts,options,ref queries,token);
            using var shellTiming = options.performance?.Measure("Whole-shell matching and grouping", targets[0].lod);
            var proposed=targets.ToDictionary(s=>s,s=>s.pixels.ToArray());
            var records=targets.ToDictionary(s=>s,s=>s.faces.Select(f=>f.Copy()).ToArray());
            var shells=targets.SelectMany(s=>Enumerable.Range(0,s.faces.Length)
                .GroupBy(f=>s.preparedRegions[f]).Select(g=>(surface:s,faces:g.ToArray())))
                .OrderByDescending(p=>p.faces.Sum(f=>p.surface.metricFrames[f].length*p.surface.metricFrames[f].y)).ToArray();
            var accepted=new Dictionary<int,List<Vector2>>();int matches=0,newborn=0;
            var sharedPoints=new Dictionary<int,Dictionary<Vector3,Vector2?>>();
            var fresh=new List<(Surface surface,int faces,string reason)>();
            var repaired=targets.ToDictionary(s=>s,s=>new List<(int faces,int pieces,string repair)>());
            // Each new island that met an accepted sibling: its least overlap and that overlap's share of the island.
            var contacts=new List<(double area,double share)>();
            // Whole-island correspondence is an approximation between LOD
            // surfaces. Its fit budget follows the permitted geometric reach;
            // the seam/contact budget remains a separate subpixel quantity.
            float fitTolerance=Math.Max(options.boundaryToleranceTexels,
                options.projectionReach*options.seedDensity);
            foreach(var shell in shells)
            {
                token.ThrowIfCancellationRequested();var s=shell.surface;var faces=shell.faces;
                var corners=faces.SelectMany(f=>Enumerable.Range(f*3,3)).ToArray();
                var frozen=corners.Select(c=>originals[s][c]).ToArray();
                var cornerIndex=corners.Select((corner,index)=>(corner,index)).ToDictionary(p=>p.corner,p=>p.index);
                var refusals=new List<string>();
                // Per donor chart, the least overlap with its accepted siblings over every trial.
                var overlaps=new SortedDictionary<int,(double area,double share,int pairs)>();
                double Overlap(int chart,List<Vector2> earlier,Vector2[] trial)
                {
                    double area=FrozenContact(earlier,trial,options,token,out int pairs);
                    if(area>0 && (!overlaps.TryGetValue(chart,out var least) || area<least.area))
                        overlaps[chart]=(area,area/Math.Max(UvArea(trial),double.Epsilon),pairs);
                    return area;
                }
                bool Match(Vector2[] shape,out Vector2[] placement,out int group)
                {
                    placement=null;group=-1;
                    // Preserve successful rigid correspondence before considering
                    // deformation, including a lower-ranked rigid donor. Boundary
                    // rescue is last, so it cannot displace an existing affine match.
                    foreach(var method in new[] {(affine:false,boundary:false),(affine:true,boundary:false),(affine:false,boundary:true)})
                    {
                        bool affine=method.affine;
                        foreach(var candidate in faces.Where(f=>records[s][f].inherited).GroupBy(f=>records[s][f].chart)
                            .OrderByDescending(g=>g.Sum(f=>s.metricFrames[f].length*s.metricFrames[f].y)).ThenBy(g=>g.Key))
                        {
                            var anchors=candidate.SelectMany(f=>Enumerable.Range(f*3,3)).ToArray();
                            var anchorShape=anchors.Select(c=>shape[cornerIndex[c]]).ToArray();
                            var anchorTargets=anchors.Select(c=>proposed[s][c]).ToArray();
                            double residual=double.PositiveInfinity;
                            var trial=affine?FitFrozenAffine(shape,anchorShape,anchorTargets,fitTolerance,token):
                                FitFrozenShell(shape,anchorShape,anchorTargets,fitTolerance,out residual)
                                ??FitFrozenConsensus(shape,anchorShape,anchorTargets,
                                    candidate.Select(f=>s.metricFrames[f].length*s.metricFrames[f].y).ToArray(),
                                    fitTolerance,token);
                            if(affine && (trial==null || !FrozenDeformationFits(s,faces,shape,trial,options))) continue;
                            if(trial==null) {refusals.Add($"chart {candidate.Key}: anchor residual {residual:G6} px ({candidate.Count()} faces)");continue;}
                            if(!ValidFrozenShell(s,faces,trial,options,token)) {refusals.Add($"chart {candidate.Key}: whole-island quality");continue;}
                            if(accepted.TryGetValue(candidate.Key,out var earlier) && Overlap(candidate.Key,earlier,trial)>0)
                            {
                                if(!method.boundary) continue;
                                var positions=corners.Select(c=>s.positions[s.indices[c]]).ToArray();
                                var anchorFlags=corners.Select(c=>records[s][c/3].inherited && records[s][c/3].chart==candidate.Key).ToArray();
                                var anchorPixels=corners.Select(c=>proposed[s][c]).ToArray();
                                var boundary=FitFrozenSharedTranslation(trial,positions,anchorPixels,anchorFlags,
                                    sharedPoints[candidate.Key],fitTolerance,options.boundaryToleranceTexels,token);
                                if(boundary==null || !FrozenDeformationFits(s,faces,shape,boundary,options)
                                    || !ValidFrozenShell(s,faces,boundary,options,token) || Overlap(candidate.Key,earlier,boundary)>0) continue;
                                trial=boundary;
                            }
                            placement=trial;group=candidate.Key;return true;
                        }
                    }
                    return false;
                }
                Match(frozen,out var placed,out int parent);
                if(placed==null)
                {
                    placed=frozen;
                    if(!ValidFrozenShell(s,faces,placed,options,token))
                    {
                        // Only a genuinely new island is prepared once, before
                        // it is frozen and becomes a donor. Established groups
                        // and their descendants are never repaired afterwards.
                        var patch=corners.Select(c=>s.positions[s.indices[c]]).ToArray();
                        var frames=faces.Select(f=>s.metricFrames[f]).ToArray();
                        string defect=FrozenShellDefect(s,faces,placed,options,token);
                        var invalid=placed;
                        placed=TraceShellRepair(options,defect,patch,repaired[s],
                            ()=>RepairPreparedShell(patch,invalid,frames,options,token,s.attachmentSource?.ForPatch(corners,invalid,token)));
                        placed=NormalizeFrozenDensity(placed,frames,options.seedDensity);
                        for(int i=0;i<faces.Length;++i) records[s][faces[i]].localFallback=true;
                    }
                    // A repaired whole island can still have a geometric
                    // donor. Retry correspondence before declaring it new.
                    if(Match(placed,out var repairedMatch,out int repairedParent))
                    {placed=repairedMatch;parent=repairedParent;++matches;}
                    else
                    {
                        placed=PlaceFrozenNewIsland(placed,options,ref width,ref height);
                        parent=nextChart++;++newborn;
                        // First, so the log's three listed refusals keep them.
                        refusals.InsertRange(0,overlaps.Select(o=>SiblingContact(o.Key,o.Value.area,o.Value.share,o.Value.pairs)));
                        if(overlaps.Count>0) {var least=overlaps.Values.OrderBy(o=>o.area).First();contacts.Add((least.area,least.share));}
                        fresh.Add((s,faces.Length,refusals.Count==0?UnanchoredIsland(faces.Select(f=>records[s][f].rejection)):RefusedIsland(refusals)));
                        foreach(int f in faces) {records[s][f].inherited=false;records[s][f].parentLod=-1;
                            records[s][f].parentMesh=records[s][f].parentFace=-1;records[s][f].rejection="new-whole-island";
                            records[s][f].wholeMatchRefusal=refusals.Count==0?"no complete face anchors":string.Join("; ",refusals.Distinct());}
                    }
                }
                else ++matches;
                if(!accepted.TryGetValue(parent,out var occupied)) {occupied=new List<Vector2>();accepted.Add(parent,occupied);}
                occupied.AddRange(placed);
                for(int i=0;i<faces.Length;++i)
                {
                    int f=faces[i];var record=records[s][f];
                    bool anchorFits=FrozenAnchorFits(placed,i*3,proposed[s],f*3,fitTolerance);
                    if(record.chart!=parent || !anchorFits)
                    {
                        record.inherited=false;record.parentLod=record.parentMesh=record.parentFace=-1;
                        if(record.rejection!="new-whole-island") record.rejection="whole-island-extension";
                    }
                    record.chart=parent;record.coordinateDomain=parent+1;record.layer=record.projectionLayer=0;
                    record.intentionalOverlap=false;record.overlayMesh=record.overlayFace=-1;
                    s.faces[f]=record;
                    for(int k=0;k<3;++k) s.pixels[f*3+k]=placed[i*3+k];
                }
                if(!sharedPoints.TryGetValue(parent,out var shared))
                {shared=new Dictionary<Vector3,Vector2?>(ExactVector3Comparer.Instance);sharedPoints.Add(parent,shared);}
                foreach(int f in faces.Where(f=>s.faces[f].inherited))
                    for(int k=0;k<3;++k)
                    {
                        int c=f*3+k;var position=s.positions[s.indices[c]];var pixel=s.pixels[c];
                        if(!shared.TryGetValue(position,out var previous)) shared.Add(position,pixel);
                        else if(previous.HasValue && !previous.Value.Equals(pixel)) shared[position]=null;
                    }
            }
            UvtLog.Info(UvtLog.Category.General,$"[ReverseUV] Frozen cascade LOD{donor[0].lod} -> LOD{targets[0].lod}: {matches} whole-island matches, {newborn} new islands; all become the next donors; {queries} anchor queries. No finer cuts or per-face placement.");
            if(contacts.Count>0) UvtLog.Info(UvtLog.Category.General,DescribeSiblingContacts(donor[0].lod,targets[0].lod,contacts));
            foreach(var s in targets.Where(t=>repaired[t].Count>0))
                UvtLog.Info(UvtLog.Category.General,DescribeRepairedIslands(s.input.key,s.lod,shells.Count(p=>p.surface==s),repaired[s]));
            foreach(var s in targets.Where(t=>fresh.Any(i=>i.surface==t)))
                UvtLog.Info(UvtLog.Category.General,DescribeNewIslands(s.input.key,s.lod,shells.Count(p=>p.surface==s),s.faces.Length,
                    fresh.Where(i=>i.surface==s).Select(i=>(i.faces,i.reason)),options.projectionReach,fitTolerance));
        }

        /// <summary>
        /// Runs one whole-island repair with a trace and records what it did: the island's
        /// defect, the repair kept and the UV pieces it left. The repair itself is unchanged.
        /// </summary>
        static Vector2[] TraceShellRepair(Options options,string defect,Vector3[] patch,
            List<(int faces,int pieces,string repair)> repaired,Func<Vector2[]> repair)
        {
            var trace=options.repairTrace=new ReverseUvShellRepairTrace();
            try
            {
                var result=repair();
                var pieces=ShellPieces(patch,result);
                repaired.Add((patch.Length/3,pieces.Length,trace.Describe(patch.Length/3,defect,pieces)));
                return result;
            }
            finally {options.repairTrace=null;}
        }

        /// <summary>
        /// Why <see cref="ValidFrozenShell"/> refuses an island: its faces past the stretch
        /// limit with the worst of them, overlapping face pairs, collapsed and invalid faces.
        /// </summary>
        static string FrozenShellDefect(Surface surface,int[] faces,Vector2[] uv,Options options,CancellationToken token)
        {
            int stretched=0;double worst=0;
            for(int i=0;i<faces.Length;++i)
            {
                var frame=surface.metricFrames[faces[i]];int t=i*3;
                if(ReverseUvShellPrecision.Fits(frame,uv[t],uv[t+1],uv[t+2],options.maxAnisotropy)) continue;
                ++stretched;
                double metric=TriangleAnisotropy(frame,uv[t],uv[t+1],uv[t+2]);
                worst=double.IsNaN(metric)?double.PositiveInfinity:Math.Max(worst,metric);
            }
            var audit=UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {uv=uv,
                indices=Enumerable.Range(0,uv.Length).ToArray(),charts=new int[uv.Length]},token,comparisonBudget:options.comparisonBudget);
            return DescribeShellDefect(stretched,worst,options.maxAnisotropy,audit.complete?audit.pairs:-1,audit.degenerateFaces,audit.invalidFaces);
        }

        /// <summary>An island's defects in words; <paramref name="pairs"/> below zero is an overlap scan that ran out of budget.</summary>
        internal static string DescribeShellDefect(int stretched,double worst,float limit,int pairs,int collapsed,int invalid)
        {
            var parts=new List<string>();
            if(stretched>0) parts.Add($"{stretched} face{(stretched==1?"":"s")} over anisotropy {limit:G3}, worst {worst:G4}");
            if(pairs>0) parts.Add($"{pairs} overlapping face pair{(pairs==1?"":"s")}");
            if(pairs<0) parts.Add("overlap scan incomplete");
            if(collapsed>0) parts.Add($"{collapsed} collapsed");
            if(invalid>0) parts.Add($"{invalid} invalid");
            return parts.Count==0?"no defect found again":string.Join(", ",parts);
        }

        /// <summary>
        /// One mesh's ordinary Transfer islands that failed the island check and were repaired
        /// whole, largest first: each with its defect, the repair kept and, when the repair
        /// left it in several UV pieces, their sizes and why the seams between them stayed open.
        /// </summary>
        internal static string DescribeRepairedIslands(string key,int lod,int islands,IEnumerable<(int faces,int pieces,string repair)> repaired)
        {
            const int listed=6;
            var largest=repaired.OrderByDescending(i=>i.faces).ToArray();
            var parts=largest.Take(listed).Select(i=>i.repair).ToList();
            if(largest.Length>listed) parts.Add($"{largest.Length-listed} more");
            return $"[ReverseUV] LOD{lod} '{key}': {largest.Length} of {islands} ordinary island(s) repaired whole, "
                +$"{largest.Count(i=>i.pieces>1)} left in pieces. Largest: {string.Join(" | ",parts)}.";
        }

        /// <summary>
        /// One target mesh's islands that matched no donor island, largest first,
        /// each with why: a new island takes atlas space of its own, which the
        /// donor LOD leaves empty.
        /// </summary>
        internal static string DescribeNewIslands(string key,int lod,int islands,int faces,
            IEnumerable<(int faces,string reason)> fresh,float reach,float tolerance)
        {
            const int listed=6;
            var largest=fresh.OrderByDescending(i=>i.faces).ToArray();
            var parts=largest.Take(listed).Select(i=>$"{i.faces} faces: {i.reason}").ToList();
            if(largest.Length>listed) parts.Add($"{largest.Length-listed} more");
            return $"[ReverseUV] LOD{lod} '{key}': {largest.Length} of {islands} island(s) new, {largest.Sum(i=>i.faces)} of {faces} face(s) "
                +$"(reach {reach:G3}, anchor tolerance {tolerance:G3} px). Largest: {string.Join(" | ",parts)}.";
        }

        /// <summary>An island none of whose faces projected onto a donor chart, with its faces' rejections.</summary>
        internal static string UnanchoredIsland(IEnumerable<string> rejections)
            =>"no face projected onto a donor chart ("+string.Join(", ",rejections.GroupBy(r=>r??"unprojected")
                .OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key,StringComparer.Ordinal).Select(g=>$"{g.Key} {g.Count()}"))+")";

        /// <summary>
        /// A donor chart's refusal for the least overlap of an island's placements with the siblings
        /// already accepted there, in seed texels and as a share of the island. A small share is
        /// fit noise along a shared seam; a large one is surface the donor LOD does not have.
        /// </summary>
        internal static string SiblingContact(int chart,double area,double share,int pairs)
            =>$"chart {chart}: sibling contact {area:G3} px² ({share*100:G3}% of the island, {pairs} face pair{(pairs==1?"":"s")})";

        /// <summary>
        /// The new islands of one cascade step that met an accepted sibling, by the share of the
        /// island their least overlap covers, with the median and largest overlap.
        /// </summary>
        internal static string DescribeSiblingContacts(int donorLod,int targetLod,List<(double area,double share)> contacts)
        {
            var areas=contacts.Select(c=>c.area).OrderBy(a=>a).ToArray();
            double median=(areas[(areas.Length-1)/2]+areas[areas.Length/2])/2;
            var largest=contacts.OrderByDescending(c=>c.area).First();
            return $"[ReverseUV] Sibling contact LOD{donorLod} -> LOD{targetLod}: {contacts.Count} new island(s) overlapped an accepted sibling; "
                +$"their least overlap is under 1% of the island in {contacts.Count(c=>c.share<.01)}, 1-10% in {contacts.Count(c=>c.share>=.01 && c.share<.1)}, "
                +$"over 10% in {contacts.Count(c=>c.share>=.1)} (median {median:G3} px², largest {largest.area:G3} px², {largest.share*100:G3}% of its island).";
        }

        /// <summary>An anchored island's refusals by its candidate donor charts, at most three.</summary>
        internal static string RefusedIsland(List<string> refusals)
        {
            var distinct=refusals.Distinct().ToArray();
            return string.Join("; ",distinct.Take(3))+(distinct.Length>3?$"; {distinct.Length-3} more":"");
        }

        internal static Vector2[] NormalizeFrozenDensity(Vector2[] uv,
            (double length,double x,double y)[] frames,float density)
        {
            double world=frames.Sum(f=>f.length*f.y),area=0;
            for(int t=0;t<uv.Length;t+=3)
                area+=Math.Abs(((double)uv[t+1].x-uv[t].x)*((double)uv[t+2].y-uv[t].y)
                    -((double)uv[t+1].y-uv[t].y)*((double)uv[t+2].x-uv[t].x));
            if(!(area>0) || !(world>0)) return uv.ToArray();
            double scale=density*Math.Sqrt(world/area);var origin=uv.Aggregate(Vector2.Min);
            return uv.Select(p=>new Vector2((float)(((double)p.x-origin.x)*scale),
                (float)(((double)p.y-origin.y)*scale))).ToArray();
        }

        static Vector2[] FitFrozenShell(Vector2[] whole,Vector2[] source,Vector2[] target,float tolerance,out double residual)
        {
            residual=double.PositiveInfinity;
            double sx=source.Average(p=>(double)p.x),sy=source.Average(p=>(double)p.y);
            double tx=target.Average(p=>(double)p.x),ty=target.Average(p=>(double)p.y);
            Vector2[] best=null;
            foreach(int sign in new[] {1,-1})
            {
                double length=0,dot=0,cross=0;
                for(int i=0;i<source.Length;++i)
                {
                    double x=source[i].x-sx,y=(source[i].y-sy)*sign,u=target[i].x-tx,v=target[i].y-ty;
                    length+=x*x+y*y;dot+=x*u+y*v;cross+=x*v-y*u;
                }
                if(length<=0) continue;
                double a=dot/length,b=cross/length;
                Vector2 Move(Vector2 p) {double x=p.x-sx,y=(p.y-sy)*sign;
                    return new Vector2((float)(a*x-b*y+tx),(float)(b*x+a*y+ty));}
                double error=source.Select((p,i)=>Distance(Move(p),target[i])).Max();
                if(error<residual) {residual=error;best=whole.Select(Move).ToArray();}
            }
            return residual<=tolerance?best:null;
        }

        static double Distance(Vector2 a,Vector2 b)
        {double x=(double)a.x-b.x,y=(double)a.y-b.y;return Math.Sqrt(x*x+y*y);}

        // A single full-rank affine map keeps shared points and the complete
        // island topology. It is only a proposal: all anchors, per-face metric,
        // self-contact and sibling-contact audits still have to pass.
        internal static Vector2[] FitFrozenAffine(Vector2[] whole,Vector2[] source,Vector2[] target,
            float tolerance,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(source.Length<3 || source.Length!=target.Length) return null;
            double sx=source.Average(p=>(double)p.x),sy=source.Average(p=>(double)p.y);
            double tx=target.Average(p=>(double)p.x),ty=target.Average(p=>(double)p.y);
            double xx=0,xy=0,yy=0,xu=0,yu=0,xv=0,yv=0;
            for(int i=0;i<source.Length;++i)
            {
                token.ThrowIfCancellationRequested();
                double x=source[i].x-sx,y=source[i].y-sy,u=target[i].x-tx,v=target[i].y-ty;
                xx+=x*x;xy+=x*y;yy+=y*y;xu+=x*u;yu+=y*u;xv+=x*v;yv+=y*v;
            }
            double det=xx*yy-xy*xy;
            if(!(det>Math.Max(xx,yy)*Math.Max(xx,yy)*1e-12)) return null;
            double a=(xu*yy-yu*xy)/det,b=(yu*xx-xu*xy)/det;
            double c=(xv*yy-yv*xy)/det,d=(yv*xx-xv*xy)/det;
            double determinant=a*d-b*c;
            if(!(Math.Abs(determinant)>0) || double.IsInfinity(determinant)) return null;
            Vector2 Move(Vector2 p)=>new Vector2((float)(a*(p.x-sx)+b*(p.y-sy)+tx),
                (float)(c*(p.x-sx)+d*(p.y-sy)+ty));
            for(int i=0;i<source.Length;++i)
                if(!(Distance(Move(source[i]),target[i])<=tolerance)) return null;
            var result=whole.Select(Move).ToArray();
            return result.All(p=>Finite(p.x) && Finite(p.y))?result:null;
        }

        static bool FrozenDeformationFits(Surface surface,int[] faces,Vector2[] before,Vector2[] after,Options options)
        {
            for(int i=0;i<faces.Length;++i)
            {
                var frame=surface.metricFrames[faces[i]];int t=i*3;
                double oldMetric=TriangleAnisotropy(frame,before[t],before[t+1],before[t+2]);
                double metric=TriangleAnisotropy(frame,after[t],after[t+1],after[t+2]);
                if(!UvTransferTolerance.MetricFits(metric,oldMetric,options.relativeStretchTolerance)) return false;
            }
            return true;
        }

        static bool FrozenAnchorFits(Vector2[] placed,int start,Vector2[] anchors,int anchorStart,float tolerance)
        {
            for(int k=0;k<3;++k)
                if(!(Distance(placed[start+k],anchors[anchorStart+k])<=tolerance)) return false;
            return true;
        }

        static List<int> FrozenSupport(Vector2[] placed,int offset,Vector2[] anchors,int faces,float tolerance)
        {
            var supported=new List<int>();
            for(int f=0;f<faces;++f)
                if(FrozenAnchorFits(placed,offset+f*3,anchors,f*3,tolerance)) supported.Add(f);
            return supported;
        }

        internal static Vector2[] FitFrozenConsensus(Vector2[] whole,Vector2[] source,Vector2[] target,
            double[] faceAreas,float tolerance,CancellationToken token)
        {
            // A bevel can supply many tiny, inconsistent face anchors. Require
            // agreement over at least 80% of the candidate's surface area, fit
            // one similarity to that support, and leave other faces extensions.
            // The caller still audits the complete island and sibling contacts.
            const double minimumSupport=.8;
            double total=faceAreas.Sum(),bestArea=0;
            var points=whole.Concat(source).ToArray();
            Vector2[] best=null;
            foreach(int seed in Enumerable.Range(0,faceAreas.Length).OrderByDescending(f=>faceAreas[f]).Take(32))
            {
                token.ThrowIfCancellationRequested();
                var trial=FitFrozenShell(points,source.Skip(seed*3).Take(3).ToArray(),target.Skip(seed*3).Take(3).ToArray(),
                    tolerance,out _);
                if(trial==null) continue;
                var supported=FrozenSupport(trial,whole.Length,target,faceAreas.Length,tolerance);
                double area=supported.Sum(f=>faceAreas[f]);
                if(area<total*minimumSupport || area<=bestArea) continue;
                var corners=supported.SelectMany(f=>Enumerable.Range(f*3,3)).ToArray();
                var fitted=FitFrozenShell(whole,corners.Select(c=>source[c]).ToArray(),corners.Select(c=>target[c]).ToArray(),
                    tolerance,out _);
                if(fitted!=null) {best=fitted;bestArea=area;}
            }
            return best;
        }

        static bool ValidFrozenShell(Surface surface,int[] faces,Vector2[] uv,Options options,CancellationToken token)
        {
            for(int i=0;i<faces.Length;++i)
                if(!ReverseUvShellPrecision.Fits(surface.metricFrames[faces[i]],uv[i*3],uv[i*3+1],uv[i*3+2],options.maxAnisotropy)) return false;
            var audit=UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {uv=uv,
                indices=Enumerable.Range(0,uv.Length).ToArray(),charts=new int[uv.Length]},token,comparisonBudget:options.comparisonBudget);
            if(!audit.complete) throw new InvalidOperationException("Frozen shell audit exceeded its comparison budget.");
            return audit.invalidFaces==0 && audit.degenerateFaces==0 && audit.pairs==0;
        }

        /// <summary>
        /// The area, in seed texels, by which a candidate placement overlaps the siblings accepted
        /// on its donor chart (summed over overlapping face pairs); zero when it only touches them.
        /// </summary>
        static double FrozenContact(List<Vector2> earlier,Vector2[] candidate,Options options,CancellationToken token,out int pairs)
        {
            var points=earlier.Concat(candidate).ToArray();
            var scan=UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {uv=points,
                indices=Enumerable.Range(0,points.Length).ToArray(),charts=new int[points.Length]},token,comparisonBudget:options.comparisonBudget);
            if(!scan.complete) throw new InvalidOperationException("Frozen group contact audit exceeded its comparison budget.");
            pairs=scan.pairs;
            return scan.pairs>0?Math.Max(scan.pairAreaSum,double.Epsilon):0;
        }

        static double UvArea(Vector2[] uv)
        {
            double area=0;
            for(int t=0;t+2<uv.Length;t+=3) area+=Math.Abs(ForwardUvReference.Area(uv[t],uv[t+1],uv[t+2]))*.5;
            return area;
        }

        static Vector2[] PlaceFrozenNewIsland(Vector2[] uv,Options options,ref float width,ref float height)
        {
            var minimum=uv.Aggregate(Vector2.Min);var maximum=uv.Aggregate(Vector2.Max);var size=maximum-minimum;
            var cursor=options.frozenPlacement;
            if(cursor.x+size.x>cursor.width && cursor.x>0) {cursor.x=0;cursor.y+=cursor.rowHeight+options.padding;cursor.rowHeight=0;}
            // Placement is deferred until all families are known. The virtual
            // cursor records capacity; actual UVs retain their precise local frame.
            var result=uv.Select(p=>new Vector2((float)((double)p.x-minimum.x),
                (float)((double)p.y-minimum.y))).ToArray();
            cursor.x+=size.x+options.padding*2;cursor.rowHeight=Math.Max(cursor.rowHeight,size.y+options.padding);
            width=Math.Max(width,cursor.x);height=Math.Max(height,cursor.y+cursor.rowHeight);
            return result;
        }
    }
}
