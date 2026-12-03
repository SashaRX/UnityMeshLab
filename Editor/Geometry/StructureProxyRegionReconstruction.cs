using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Clipper = SashaRX.UnityMeshLab.StructureProxyConvexRegionClipper;

namespace SashaRX.UnityMeshLab
{
    // Diagnostic spatial reconstruction. Patch claims are associations, never exclusive ancestry.
    internal static class StructureProxyRegionReconstruction
    {
        internal sealed class Patch { internal string Id,Kind; internal int[] Sources,Owners; internal bool Generated; }
        internal sealed class Mesh { internal Vector3[] Positions; internal int[] Indices,TrianglePatches; internal Patch[] Patches; }
        internal sealed class Part { internal string Id,Kind; internal Vector3[] Positions; internal int[] Indices,SourceTriangleIds; }
        internal sealed class Region
        {
            internal string Id;
            internal Clipper.Cell Selection;
            internal int[] SelectedSourceTriangleIds;
            // Strict convex solid coverage, distinct from the usually larger selection mask.
            internal Clipper.Cell[] CoverageSolids=Array.Empty<Clipper.Cell>();
        }
        internal sealed class Options
        {
            internal bool Enabled,DiagnosticOnly,RestoreMissingSourceParts,RequireAllSelectedSourceBounds;
            internal double MaximumSelectedProfileRelief=.75,NumericalReserve=1e-5;
            internal int MaximumPlaneTests=2000000;
            internal int[] ImmutableCurrentTriangles=Array.Empty<int>();
            internal Vector3[] ExactAnchors=Array.Empty<Vector3>();
        }
        internal sealed class Candidate { internal Mesh Result; internal int[] OriginalCurrentTriangleIds; }
        [Serializable] internal sealed class RegionProof { public string Id; public int SelectedSourceTriangles,StrictRemovedFragments,ProfileRemovedFragments; public bool SelectedSourceBoundPassed; public double MaximumSelectedSourceDistance,RemovedCurrentArea,StrictRemovedArea,ProfileRemovedArea; }
        [Serializable] internal sealed class Report
        {
            public bool Completed,DiagnosticOnly=true,SourceEquivalent,Published;
            public string Conflict;
            public int BeforeTriangles,AfterTriangles,UnchangedCurrentTriangles,SplitCurrentTriangles,FullyRemovedCurrentTriangles,RetainedFragmentTriangles,AddedTriangles,RestoredParts,GeneratedTrianglesRetained,ProtectedTrianglesRetained,ImmutableTrianglesRetained,StrictRemovedFragments,ProfileRemovedFragments,RetainedUncoveredFragments,SourceBoundRejectedRegions;
            public int FiniteUnionBoundEvaluations,FiniteUnionImprovedBounds,FiniteUnionProjectionBounds,FiniteUnionConvexEdgeBounds;
            public int RetainedSmallFragmentTriangles,SharedCutReuses,ExactAnchorReuses; public double SmallFragmentAreaThreshold,MinimumRetainedFragmentArea,MaximumCutPlaneResidual,MaximumAnchorMovement;
            public double RemovedCurrentArea,RetainedCurrentArea,InputCurrentArea,AreaResidual,MaximumSelectedSourceDistance,MaximumSelectedCurrentDistance,DeclaredProfileAllowance,NumericalReserve;
            public int[] TransferredSupportSourceTriangleIds=Array.Empty<int>(); public RegionProof[] Regions=Array.Empty<RegionProof>();
            public string Scope="Spatial diagnostic reconstruction only. Selection masks do not prove redundancy. Protected/immutable/generated triangles remain exact. Mixed legacy fragments are removed only inside reconstructed convex solids or finite surface slabs at the numerical reserve. Selected source domains may intentionally coarsen profiles within the declared bound. Outside fragments retain complete original support claims; those claims are associations, not per-face ancestry. No source equivalence, global manifoldness or production admission.";
        }
        sealed class Domain { internal StructureProxyFiniteSurfaceUnion.Prepared Union; internal Clipper.Cell Solid; internal Vector3[] P; internal int[] Ix; }
        sealed class PreparedRegion { internal Region Region; internal HashSet<int> Selected; internal bool SourceBoundPassed; internal RegionProof Proof; }
        sealed class Builder
        {
            internal readonly List<Vector3> P=new List<Vector3>();internal readonly List<int> Ix=new List<int>(),Patches=new List<int>(),Origins=new List<int>();readonly Dictionary<Vector3,int> shared=new Dictionary<Vector3,int>();
            internal void Triangle(Vector3 a,Vector3 b,Vector3 c,int patch,int origin){foreach(var p in new[]{a,b,c}){if(!shared.TryGetValue(p,out int v)){v=P.Count;P.Add(p);shared.Add(p,v);}Ix.Add(v);}Patches.Add(patch);Origins.Add(origin);}
            internal int Polygon(Vector3[] poly,int patch,int origin){var ix=Clipper.Triangulate(poly);for(int i=0;i<ix.Length;i+=3)Triangle(poly[ix[i]],poly[ix[i+1]],poly[ix[i+2]],patch,origin);return ix.Length/3;}
        }
        internal static bool TryReplace(StructureProxyInput input,Mesh current,Region[] regions,Part[] parts,StructureProxySettings policy,Options options,CancellationToken token,out Candidate candidate,out Report report)
        {
            candidate=null;report=new Report();
            try
            {
                Need(options!=null&&options.Enabled&&options.DiagnosticOnly,"Explicit diagnostic opt-in required.");
                Need(input?.SourceTriangleIds!=null&&input.FaceOwners?.Length==input.SourceTriangleIds.Length&&input.Indices?.Length==input.SourceTriangleIds.Length*3,"Complete source capture required.");
                Need(current?.Positions!=null&&current.Indices!=null&&current.TrianglePatches?.Length==current.Indices.Length/3&&current.Patches!=null&&regions?.Length>0&&parts?.Length>0&&policy!=null,"Complete current mesh, regions, parts and policy required.");
                Need(options.MaximumSelectedProfileRelief>=0&&!double.IsNaN(options.MaximumSelectedProfileRelief)&&!double.IsInfinity(options.MaximumSelectedProfileRelief),"Invalid profile allowance.");
                var lookup=input.SourceTriangleIds.Select((id,f)=>(id,f)).ToDictionary(x=>x.id,x=>x.f);
                foreach(var patch in current.Patches)ValidateClaims(patch.Sources,patch.Owners,input,lookup,patch.Generated&&(patch.Kind=="MajorFacadeClosure"||patch.Kind=="MajorEaveClosure"));
                foreach(int p in current.TrianglePatches)Need(p>=0&&p<current.Patches.Length,"Invalid current patch index.");
                var clip=new Clipper.Session(new Clipper.Options{NumericalReserve=options.NumericalReserve,MaximumPlaneTests=options.MaximumPlaneTests,ExactAnchors=options.ExactAnchors},token);
                var immutable=new HashSet<int>(options.ImmutableCurrentTriangles??Array.Empty<int>());Need(immutable.All(f=>f>=0&&f<current.TrianglePatches.Length),"Invalid immutable triangle ordinal.");
                report.SmallFragmentAreaThreshold=options.NumericalReserve*options.NumericalReserve*8;report.BeforeTriangles=current.Indices.Length/3;report.DeclaredProfileAllowance=options.MaximumSelectedProfileRelief;report.NumericalReserve=options.NumericalReserve;
                var domains=new List<Domain>();var strictCells=new List<Clipper.Cell>();var partSources=new List<int[]>();
                foreach(var part in parts)
                {
                    Need(part!=null&&!string.IsNullOrEmpty(part.Id)&&part.Positions!=null&&part.Indices?.Length>0&&part.Indices.Length%3==0&&part.SourceTriangleIds?.Length>0,"Each reconstructed part needs geometry and direct source evidence.");
                    Need(part.Indices.All(i=>i>=0&&i<part.Positions.Length)&&part.SourceTriangleIds.All(lookup.ContainsKey),"Unknown part vertex or source claim.");
                    var src=part.SourceTriangleIds.Distinct().OrderBy(x=>x).ToArray();partSources.Add(src);
                    bool matched=current.Patches.Any(p=>p.Sources.Any(src.Contains));if(!matched){Need(options.RestoreMissingSourceParts,"Missing-current source restoration is not enabled.");report.RestoredParts++;}
                    for(int f=0;f<part.Indices.Length/3;f++)
                    {
                        Need(!Protected(part.Positions,part.Indices,f,policy),"New reconstruction intersects protection: "+part.Id);
                        var poly=Triangle(part.Positions,part.Indices,f);Need(InsideUnion(poly,regions.Select(r=>r.Selection),clip,options.NumericalReserve),"New part exceeds its source-derived selection regions: "+part.Id);
                    }
                    AddPartDomains(part,domains,strictCells,options.NumericalReserve,token);
                }
                foreach(var region in regions)Need(region.CoverageSolids==null||region.CoverageSolids.Length==0,"Caller-supplied coverage solids have no verified reconstructed support and cannot authorize deletion.");
                // Existing generated geometry is immutable, but its actual finite surfaces can
                // back a selected profile. Never substitute rectangular maximum-height bounds.
                for(int pi=0;pi<current.Patches.Length;pi++)if(current.Patches[pi].Generated)
                {
                    var raw=new List<int>();for(int f=0;f<current.TrianglePatches.Length;f++)if(current.TrianglePatches[f]==pi)raw.AddRange(new[]{current.Indices[f*3],current.Indices[f*3+1],current.Indices[f*3+2]});
                    if(raw.Count==0)continue;var unique=raw.Distinct().ToArray();var map=unique.Select((v,i)=>(v,i)).ToDictionary(x=>x.v,x=>x.i);
                    AddPartDomains(new Part{Id="retained:"+current.Patches[pi].Id,Positions=unique.Select(i=>current.Positions[i]).ToArray(),Indices=raw.Select(i=>map[i]).ToArray()},domains,new List<Clipper.Cell>(),options.NumericalReserve,token);
                }
                // Source-backed selected profile approximation is independently bounded inside each selection region.
                var prepared=new List<PreparedRegion>();
                foreach(var region in regions)
                {
                    Need(region!=null&&!string.IsNullOrEmpty(region.Id)&&region.Selection!=null&&region.SelectedSourceTriangleIds?.Length>0&&region.SelectedSourceTriangleIds.All(lookup.ContainsKey),"Region lacks source-domain evidence.");
                    var p=new PreparedRegion{Region=region,Selected=new HashSet<int>(region.SelectedSourceTriangleIds),SourceBoundPassed=true,Proof=new RegionProof{Id=region.Id,SelectedSourceTriangles=region.SelectedSourceTriangleIds.Distinct().Count()}};
                    foreach(int id in p.Selected)
                    {
                        token.ThrowIfCancellationRequested();int f=lookup[id];var poly=Triangle(input.Positions,input.Indices,f);var split=clip.ClipTriangle(poly[0],poly[1],poly[2],region.Selection);if(split.InsideArea==0)continue;
                        Need(!Protected(input.Positions,input.Indices,f,policy),"Selected source-domain fragment intersects protection.");double d=Distance(split.Inside,domains,options.MaximumSelectedProfileRelief,token,report);report.MaximumSelectedSourceDistance=Math.Max(report.MaximumSelectedSourceDistance,d);p.Proof.MaximumSelectedSourceDistance=Math.Max(p.Proof.MaximumSelectedSourceDistance,d);if(d>options.MaximumSelectedProfileRelief)p.SourceBoundPassed=false;
                    }
                    p.Proof.SelectedSourceBoundPassed=p.SourceBoundPassed;if(!p.SourceBoundPassed)report.SourceBoundRejectedRegions++;prepared.Add(p);
                }
                report.Regions=prepared.Select(p=>p.Proof).ToArray();
                Need(!options.RequireAllSelectedSourceBounds||prepared.All(p=>p.SourceBoundPassed),"Selected-source profile bounds failed; reconstruction remains proposal-only. No legacy geometry removed and no proposed parts appended.");
                var output=new Builder();var patches=current.Patches.ToList();var transferred=new HashSet<int>();var sourceSelectionCache=new Dictionary<(int,int),bool>();
                for(int face=0;face<current.TrianglePatches.Length;face++)
                {
                    token.ThrowIfCancellationRequested();int pi=current.TrianglePatches[face];var patch=current.Patches[pi];var original=Triangle(current.Positions,current.Indices,face);double originalArea=Clipper.Area(original);report.InputCurrentArea+=originalArea;
                    bool protect=Protected(current.Positions,current.Indices,face,policy),locked=immutable.Contains(face);
                    if(patch.Generated||protect||locked){output.Triangle(original[0],original[1],original[2],pi,face);report.UnchangedCurrentTriangles++;report.RetainedCurrentArea+=originalArea;if(patch.Generated)report.GeneratedTrianglesRetained++;if(protect)report.ProtectedTrianglesRetained++;if(locked)report.ImmutableTrianglesRetained++;continue;}
                    var remaining=new List<Vector3[]>{original};double removed=0;
                    for(int ri=0;ri<prepared.Count;ri++)
                    {
                        var region=prepared[ri];if(remaining.Count==0)break;var next=new List<Vector3[]>();
                        if(!sourceSelectionCache.TryGetValue((pi,ri),out bool selected))
                        {
                            selected=region.SourceBoundPassed;bool evidence=false;
                            foreach(int id in patch.Sources){int f=lookup[id];var tri=Triangle(input.Positions,input.Indices,f);var s=clip.ClipTriangle(tri[0],tri[1],tri[2],region.Region.Selection);if(s.InsideArea==0)continue;evidence=true;if(!region.Selected.Contains(id))selected=false;}
                            selected&=evidence;sourceSelectionCache.Add((pi,ri),selected);
                        }
                        foreach(var polygon in remaining)
                        {
                            foreach(var tri in Triangles(polygon))
                            {
                                var split=clip.ClipTriangle(tri[0],tri[1],tri[2],region.Region.Selection);next.AddRange(split.Outside);if(split.InsideArea==0)continue;
                                double distance=selected?Distance(split.Inside,domains,options.MaximumSelectedProfileRelief,token,report):double.PositiveInfinity;
                                if(selected)report.MaximumSelectedCurrentDistance=Math.Max(report.MaximumSelectedCurrentDistance,distance);
                                if(selected&&distance<=options.MaximumSelectedProfileRelief){removed+=split.InsideArea;report.ProfileRemovedFragments++;region.Proof.ProfileRemovedFragments++;region.Proof.ProfileRemovedArea+=split.InsideArea;region.Proof.RemovedCurrentArea+=split.InsideArea;continue;}
                                var residual=new List<Vector3[]>{split.Inside};
                                foreach(var solid in strictCells)
                                {
                                    if(residual.Count==0)break;var outside=new List<Vector3[]>();foreach(var fragment in residual)foreach(var t in Triangles(fragment)){var q=clip.ClipTriangle(t[0],t[1],t[2],solid);outside.AddRange(q.Outside);if(q.InsideArea>0){removed+=q.InsideArea;report.StrictRemovedFragments++;region.Proof.StrictRemovedFragments++;region.Proof.StrictRemovedArea+=q.InsideArea;region.Proof.RemovedCurrentArea+=q.InsideArea;}}residual=outside;
                                }
                                report.RetainedUncoveredFragments+=residual.Count;next.AddRange(residual);
                            }
                        }
                        remaining=next;
                    }
                    if(removed==0){output.Triangle(original[0],original[1],original[2],pi,face);report.UnchangedCurrentTriangles++;report.RetainedCurrentArea+=originalArea;continue;}
                    transferred.UnionWith(patch.Sources);double retained=remaining.Sum(Clipper.Area);report.RemovedCurrentArea+=removed;report.RetainedCurrentArea+=retained;
                    if(remaining.Count==0)report.FullyRemovedCurrentTriangles++;else{report.SplitCurrentTriangles++;foreach(var polygon in remaining){report.RetainedFragmentTriangles+=output.Polygon(polygon,pi,face);foreach(var t in Triangles(polygon)){double area=Clipper.Area(t);if(report.MinimumRetainedFragmentArea==0||area<report.MinimumRetainedFragmentArea)report.MinimumRetainedFragmentArea=area;if(area<=report.SmallFragmentAreaThreshold)report.RetainedSmallFragmentTriangles++;}}}
                }
                // Whole-patch support claims transfer as associations, never invented face ancestry.
                report.TransferredSupportSourceTriangleIds=transferred.OrderBy(x=>x).ToArray();
                for(int i=0;i<parts.Length;i++)
                {
                    var part=parts[i];var sources=partSources[i].Concat(i==0?transferred:Enumerable.Empty<int>()).Distinct().OrderBy(x=>x).ToArray();int p=patches.Count;patches.Add(new Patch{Id=part.Id,Kind=part.Kind,Sources=sources,Owners=sources.Select(id=>input.FaceOwners[lookup[id]]).Distinct().OrderBy(x=>x).ToArray(),Generated=true});
                    for(int f=0;f<part.Indices.Length/3;f++){var t=Triangle(part.Positions,part.Indices,f);output.Triangle(t[0],t[1],t[2],p,-1);report.AddedTriangles++;}
                }
                report.SharedCutReuses=clip.CachedCuts;report.ExactAnchorReuses=clip.AnchorReuses;report.MaximumCutPlaneResidual=clip.MaximumCutPlaneResidual;report.MaximumAnchorMovement=clip.MaximumAnchorMovement;report.AfterTriangles=output.Ix.Count/3;report.AreaResidual=Math.Abs(report.InputCurrentArea-report.RemovedCurrentArea-report.RetainedCurrentArea);
                Need(report.AreaResidual<=Math.Max(1e-6,report.InputCurrentArea*1e-5),"Assembly area conservation failed.");
                candidate=new Candidate{Result=new Mesh{Positions=output.P.ToArray(),Indices=output.Ix.ToArray(),TrianglePatches=output.Patches.ToArray(),Patches=patches.ToArray()},OriginalCurrentTriangleIds=output.Origins.ToArray()};report.Completed=true;report.Conflict="";return true;
            }
            catch(InvalidOperationException ex){candidate=null;report.Conflict=ex.Message;return false;}
        }
        static void AddPartDomains(Part part,List<Domain> domains,List<Clipper.Cell> strict,double reserve,CancellationToken token)
        {
            var center=Vector3.zero;foreach(var p in part.Positions)center+=p;center/=part.Positions.Length;var planes=new List<Clipper.Plane>();var edges=new Dictionary<(int,int),int>();bool convex=true;
            for(int f=0;f<part.Indices.Length;f+=3)
            {
                var a=part.Positions[part.Indices[f]];var b=part.Positions[part.Indices[f+1]];var c=part.Positions[part.Indices[f+2]];var n=PreciseNormal(a,b,c);if(n.sqrMagnitude<.5f)continue;double d=Dot(n,a);if(Dot(n,center)>d){n=-n;d=-d;}if(part.Positions.Any(p=>Dot(n,p)-d>reserve))convex=false;
                planes.Add(new Clipper.Plane{Id=part.Id+":face:"+f/3,Normal=n,Distance=d});for(int k=0;k<3;k++){int x=part.Indices[f+k],y=part.Indices[f+(k+1)%3];var key=x<y?(x,y):(y,x);edges.TryGetValue(key,out int v);edges[key]=v+1;}
            }
            if(convex&&planes.Count>=4&&edges.Values.All(v=>v==2))
            {
                var cell=new Clipper.Cell{Id=part.Id+":solid",Planes=planes.ToArray()};bool bounded=true;
                try{new Clipper.Session(new Clipper.Options{NumericalReserve=reserve},CancellationToken.None).Validate(cell);}catch(InvalidOperationException){bounded=false;}
                // Closed index incidence is not a volume certificate: coplanar tetrahedron
                // connectivity must remain finite surface coverage, never an infinite solid.
                if(bounded&&HasVolume(part.Positions,reserve)){domains.Add(new Domain{Solid=cell,P=part.Positions,Ix=part.Indices});strict.Add(cell);return;}
            }
            if(part.Indices.Length>=6&&StructureProxyFiniteSurfaceUnion.TryPrepare(part.Positions,part.Indices,new StructureProxyFiniteSurfaceUnion.Options{NumericalReserve=reserve},token,out var union,out _))domains.Add(new Domain{Union=union});
            foreach(var t in Triangles(part.Positions,part.Indices))
            {
                var n=PreciseNormal(t[0],t[1],t[2]);if(n.sqrMagnitude<.5f)continue;double h=Dot(n,t[0]);var cell=Clipper.FromPrism(part.Id+":surface",t,n,(float)(h-reserve),(float)(h+reserve),reserve*2);strict.Add(cell);domains.Add(new Domain{P=t,Ix=new[]{0,1,2}});
            }
        }
        static Vector3 PreciseNormal(Vector3 a,Vector3 b,Vector3 c){double x=(double)b.x-a.x,y=(double)b.y-a.y,z=(double)b.z-a.z,u=(double)c.x-a.x,v=(double)c.y-a.y,w=(double)c.z-a.z;double nx=y*w-z*v,ny=z*u-x*w,nz=x*v-y*u;double length=Math.Sqrt(nx*nx+ny*ny+nz*nz);return length<=1e-16?Vector3.zero:new Vector3((float)(nx/length),(float)(ny/length),(float)(nz/length));}
        static bool HasVolume(Vector3[] p,double reserve)
        {
            if(p.Length<4)return false;double scale=p.Max(q=>(q-p[0]).magnitude);double limit=Math.Max(1e-18,scale*scale*reserve*2);
            for(int i=1;i<p.Length;i++)for(int j=i+1;j<p.Length;j++){var cross=Vector3.Cross(p[i]-p[0],p[j]-p[0]);if(cross.sqrMagnitude<1e-18f)continue;for(int k=j+1;k<p.Length;k++)if(Math.Abs(Dot(cross,p[k]-p[0]))>limit)return true;}return false;
        }
        static bool InsideUnion(Vector3[] polygon,IEnumerable<Clipper.Cell> cells,Clipper.Session clip,double reserve)
        {var remain=new List<Vector3[]>{polygon};foreach(var cell in cells){var outside=new List<Vector3[]>();foreach(var p in remain)foreach(var t in Triangles(p)){var r=clip.ClipTriangle(t[0],t[1],t[2],cell);outside.AddRange(r.Outside);}remain=outside;if(remain.Count==0)return true;}return remain.Sum(Clipper.Area)<=reserve*reserve;}
        static double Distance(Vector3[] polygon,List<Domain> domains,double limit,CancellationToken token,Report report)
        {double best=double.PositiveInfinity;foreach(var domain in domains){if(domain.Union!=null)continue;double maximum=0;foreach(var p in polygon){double d=0;if(domain.Solid==null||domain.Solid.Planes.Any(q=>Dot(q.Normal,p)>q.Distance)){d=double.PositiveInfinity;for(int f=0;f<domain.Ix.Length;f+=3)d=Math.Min(d,PointTriangleSquared(p,domain.P[domain.Ix[f]],domain.P[domain.Ix[f+1]],domain.P[domain.Ix[f+2]]));d=Math.Sqrt(d);}maximum=Math.Max(maximum,d);}best=Math.Min(best,maximum);}
            foreach(var domain in domains)if(domain.Union!=null){if(best<=0)break;var union=domain.Union;double lower=0;foreach(var point in polygon){double offset=(point.x-union.Origin.X)*union.Normal.X+(point.y-union.Origin.Y)*union.Normal.Y+(point.z-union.Origin.Z)*union.Normal.Z;lower=Math.Max(lower,Math.Abs(offset)-union.PlaneResidual);}if(lower>=best)continue;report.FiniteUnionBoundEvaluations++;StructureProxyFiniteSurfaceUnion.TryCover(domain.Union,polygon,limit,true,token,out var proof);if(!proof.HasDistanceBound||proof.MaximumDistanceBound>=best)continue;best=proof.MaximumDistanceBound;report.FiniteUnionImprovedBounds++;if(proof.UsedVerifiedConvexEdgeDistance)report.FiniteUnionConvexEdgeBounds++;else report.FiniteUnionProjectionBounds++;}return best;}
        static IEnumerable<Vector3[]> Triangles(Vector3[] polygon){var ix=Clipper.Triangulate(polygon);return Triangles(polygon,ix);}
        static IEnumerable<Vector3[]> Triangles(Vector3[] p,int[] ix){for(int f=0;f<ix.Length/3;f++)yield return Triangle(p,ix,f);}
        static Vector3[] Triangle(Vector3[] p,int[] ix,int f)=>new[]{p[ix[f*3]],p[ix[f*3+1]],p[ix[f*3+2]]};
        static void ValidateClaims(int[] sources,int[] owners,StructureProxyInput input,Dictionary<int,int> lookup,bool generated)
        {Need(sources!=null&&owners!=null&&(sources.Length>0||generated)&&sources.All(lookup.ContainsKey),"Missing/unknown support claims.");Need(sources.Select(id=>input.FaceOwners[lookup[id]]).Distinct().OrderBy(x=>x).SequenceEqual(owners.Distinct().OrderBy(x=>x)),"Owner/source support claims disagree.");}
        static bool Protected(Vector3[] p,int[] ix,int f,StructureProxySettings settings){if(settings.Regions==null)return false;var b=new Bounds(p[ix[f*3]],Vector3.zero);b.Encapsulate(p[ix[f*3+1]]);b.Encapsulate(p[ix[f*3+2]]);return settings.Regions.Any(r=>(r.ProtectBoundary||r.ProtectOpenings||r.ExcludeGeometry)&&r.Bounds.Intersects(b));}
        static double Dot(Vector3 a,Vector3 b)=>(double)a.x*b.x+(double)a.y*b.y+(double)a.z*b.z;
        static double PointTriangleSquared(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
        {
            var ab=b-a;var ac=c-a;var ap=p-a;double d1=Dot(ab,ap),d2=Dot(ac,ap);if(d1<=0&&d2<=0)return Dot(ap,ap);var bp=p-b;double d3=Dot(ab,bp),d4=Dot(ac,bp);if(d3>=0&&d4<=d3)return Dot(bp,bp);double vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0){var v=p-(a+ab*(float)(d1/(d1-d3)));return Dot(v,v);}var cp=p-c;double d5=Dot(ab,cp),d6=Dot(ac,cp);if(d6>=0&&d5<=d6)return Dot(cp,cp);double vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0){var v=p-(a+ac*(float)(d2/(d2-d6)));return Dot(v,v);}double va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0){var v=p-(b+(c-b)*(float)((d4-d3)/((d4-d3)+(d5-d6))));return Dot(v,v);}double sum=va+vb+vc;if(Math.Abs(sum)<1e-20)return Math.Min(Dot(ap,ap),Math.Min(Dot(bp,bp),Dot(cp,cp)));var r=p-(a+ab*(float)(vb/sum)+ac*(float)(vc/sum));return Dot(r,r);
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    }
}




