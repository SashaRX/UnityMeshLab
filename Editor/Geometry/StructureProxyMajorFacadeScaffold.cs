using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Diagnostic architectural scaffold, deliberately independent of ornament contours.
    /// Broad admitted opaque facades propose whole panels. Plane intersections and floor/eave
    /// stations are shared before triangulation. Small source-owner relief may become bake donors;
    /// projecting structural owners and every protected domain remain unchanged. This does not
    /// certify material baking, visibility, raw-source equivalence or publication readiness.</summary>
    internal static partial class StructureProxyMajorFacadeScaffold
    {
        internal const int Revision=8;
        [Serializable] internal sealed class Options
        {
            public bool Enabled;
            public float MinimumFacadeArea=4,MinimumFacadeSpan=2,PlaneGroupingDistance=.18f;
            public float MaximumCornerJoin=.5f,MaximumHeightJoin=.3f,MaximumBakedRelief=.75f;
            public bool RecoverRectangularBody=true;
            public int[] ReservedOwnerIds=Array.Empty<int>();
            public float MaximumFilledAreaFraction=.65f;
            public float MaximumBakeApertureSpan=1.5f;
            public bool RetireCoveredPatchDomains=true;
            // Explicit diagnostic silhouette policy; disabled unless the caller opts in.
            public bool AllowJoinedBoundaryRelief;
            public float MaximumJoinedCornerRelief=.25f,MaximumSourceGroundSkirt=.10f;
            public bool AbsorbSmallRelief=true;
        }
        internal sealed class WallPanel
        {
            internal Vector3 A,B,Normal;
            internal float Bottom,Top,PlaneDistance;
            internal float BodyTop;
            internal Vector3[] TopProfile=Array.Empty<Vector3>();
            internal int[] TopProfileSourceTriangleIds=Array.Empty<int>();
            internal string TopProfileEvidence;
            internal double MaximumTopProfileSourcePlaneDistance;
            internal string Id;
            internal string[] PatchIds;
            internal int[] SourceTriangleIds,OwnerIds;
            internal int CornerA,CornerB;
            internal int FamilyComponentCount=1;
            internal bool InferredClosure,TallNarrowReturn;
            internal string GroundEvidence;
            internal bool HasDistributedSourceGround;
            internal int[] OutlineSourceTriangleIds=Array.Empty<int>();
            internal float OriginalBottom,OriginalTop;
            internal double CurrentProjectedArea,PanelArea,MaximumCornerMovement,MaximumPlaneResidual;
        }
        internal sealed class Candidate
        {
            internal StructureProxyResult Result;
            internal Vector3[] Positions;
            internal int[] Indices;
            internal string[] TrianglePatchIds;
            internal WallPanel[] WallPanels;
            internal Vector3[][] RoofFootprints;
            internal Vector3 Up;
            internal int[][] PatchSourceTriangleIds,PatchOwnerIds;
        }
        [Serializable] internal sealed class FacadeDiagnostic
        {
            public string Id,Decision;
            public string[] PatchIds;
            public int BeforeTriangles,AfterTriangles;
            public double Width,Height,CurrentProjectedArea,PanelArea,IntentionallyFilledProjectedArea,MaximumPlaneResidual,MaximumCornerMovement,MaximumHeightMovement;
        }
        [Serializable] internal sealed class Report
        {
            public bool Completed,DiagnosticOnly=true,BudgetExceeded,RawSourceEquivalent;
            public int BeforeTriangles,AfterTriangles,WallPanels,WallTriangles,RetainedTriangles,AbsorbedTriangles,AbsorbedOwners,SharedCorners,ClosedRoofFootprints;
            public long Work;
            public double MaximumAbsorbedSourceDistance,MaximumAbsorbedCurrentDistance,MaximumAbsorbedInteriorDistance;
            public string Conflict;
            public bool RecoveredRectangularBody;
            public int InferredClosureWalls;
            public int BoundedTopProfiles;
            public double RemovedUnsupportedUpperRectangleArea,MaximumTopProfileSourcePlaneDistance;
            public int SourceSupportedReturns,SplitFacadeIntervals,ProposedSplitFacadeIntervals,GroundExtendedPanels,RetiredCoveredPatchDomains;
            public DomainProof[] CoveredDomains=Array.Empty<DomainProof>();
            public float RecoveredGroundHeight;
            public string BodyRecoveryEvidence;
            public string Scope="Fresh major-facade architectural panels with shared corners; intentional opaque facade/window/relief baking policy. Protected domains and projecting structural owners retained. No raw-source reverse certificate, material bake, all-view silhouette or retained-contact approval.";
            public FacadeDiagnostic[] Facades=Array.Empty<FacadeDiagnostic>();
            public string[] Warnings=Array.Empty<string>();
        }
        sealed class Rejected:Exception {internal Rejected(string message):base(message){}}
        sealed class Work
        {
            internal long Used;
            readonly long limit;
            readonly CancellationToken token;
            internal Work(int maximum,CancellationToken cancellation){limit=maximum;token=cancellation;}
            internal void Take(long amount=1){token.ThrowIfCancellationRequested();Require(amount>=0&&amount<=limit-Used,"Major-facade work budget exhausted.");Used+=amount;}
        }
        sealed class Patch
        {
            internal string Id;
            internal int[] Sources,Owners;
            internal List<int> Faces=new List<int>();
            internal StructureProxyPatchReport Report;
            internal bool Wall,Protected,Reserved;
            internal Bounds Bounds;
        }
        sealed class PlaneGroup
        {
            internal Vector3 N;
            internal float D;
            internal List<Patch> Patches=new List<Patch>();
        }
        sealed class Context
        {
            internal StructureProxyInput Source;
            internal StructureProxyResult Current;
            internal StructureProxySettings Policy;
            internal Vector3 Up;
            internal Work Work;
            internal Patch[] Patches;
            internal Dictionary<int,int> Sources;
            internal List<int>[] OwnerFaces;
            internal bool RecoveredBody;
        }
        internal static bool TryBuild(StructureProxyInput input,StructureProxyResult current,StructureProxySettings policy,
            Options options,CancellationToken token,out Candidate candidate,out Report report)
        {
            candidate=null;report=new Report();var diagnostics=new List<FacadeDiagnostic>();Work work=null;
            try {
                token.ThrowIfCancellationRequested();Require(options!=null&&options.Enabled,"Major-facade diagnostic scaffold is disabled.");
                Validate(options);Require(policy!=null&&policy.MaxPlaneComparisons>0&&policy.Persistent!=null&&policy.Persistent.FlattenFacadeOpenings,"Opaque-facade policy and positive work budget are required.");
                work=new Work(policy.MaxPlaneComparisons,token);var c=Read(input,current,policy,work);
                var reserved=new HashSet<int>(options.ReservedOwnerIds??Array.Empty<int>());
                foreach(var patch in c.Patches)patch.Reserved=patch.Owners.Any(reserved.Contains);
                report.BeforeTriangles=current.TriangleCount;
                var panels=SelectPanels(c,options,diagnostics,report);
                Require(panels.Count>0,"No broad unprotected opaque-facade family qualified for an architectural panel.");
                if(options.RecoverRectangularBody)RecoverRectangularBody(c,panels,options,diagnostics,report);
                if(!c.RecoveredBody)ExtendFromSourceGroundBands(c,panels,options,report);
                JoinCorners(panels,c.Up,options,work);JoinHeights(panels,options,work);
                // A shared intersection must not move a previously safe panel into protection.
                for(int i=panels.Count-1;i>=0;i--)if(Protected(PanelBounds(panels[i],c.Up),policy.Regions)) {
                    diagnostics.Single(d=>d.Id==panels[i].Id).Decision="Shared-corner panel intersects protection; original facade retained.";panels.RemoveAt(i);
                }
                StabilizePanelFamilies(panels,diagnostics,c.Up,options,work);
                Require(panels.Count>0,"All major facades intersect protected geometry or have incomplete split families after common-corner construction.");
                AssignCorners(panels,work);
                RecoverBoundedTopProfiles(c,panels,options,report);
                var replaced=new HashSet<string>(panels.SelectMany(p=>p.PatchIds),StringComparer.Ordinal);
                var absorbed=new Dictionary<string,int>(StringComparer.Ordinal);
                if(options.AbsorbSmallRelief)AbsorbRelief(c,panels,replaced,options,absorbed,report);
                candidate=Assemble(c,panels,replaced,absorbed,diagnostics,report);
                report.AfterTriangles=candidate.Indices.Length/3;report.WallPanels=panels.Count;
                report.SourceSupportedReturns=panels.Count(p=>p.TallNarrowReturn);
                report.GroundExtendedPanels=panels.Count(p=>p.GroundEvidence!=null&&p.Bottom<p.OriginalBottom);
                report.SplitFacadeIntervals=panels.Where(p=>p.PatchIds.Length>0).GroupBy(p=>p.PatchIds[0]).Sum(g=>Math.Max(0,g.Count()-1));
                report.SharedCorners=panels.SelectMany(p=>new[]{p.CornerA,p.CornerB}).Distinct().Count();
                report.ClosedRoofFootprints=candidate.RoofFootprints.Length;report.BudgetExceeded=report.AfterTriangles>policy.MaxTriangleCount;
                report.Completed=true;report.Conflict=string.Empty;
                report.Warnings=new[]{"Geometry-only scaffold: FaceMaterials may be placeholders; no baked appearance is claimed.",
                    "Added opaque panel area and absorbed relief are intentional diagnostic policy changes, not raw-source equivalence.",
                    "In a recovered closed rectangular body, source geometry inside its opaque volume is hidden; exterior excursion and interior surface distance are reported separately.",
                    "Protected facades can leave an open scaffold perimeter; retained geometry is preserved, but global contact and silhouette QA remain required."};
                return true;
            } catch(Rejected ex){candidate=null;report.Conflict=ex.Message;return false;}
            finally {report.Work=work?.Used??0;report.Facades=diagnostics.ToArray();}
        }
        static void Validate(Options o)
        {
            foreach(float value in new[]{o.MinimumFacadeArea,o.MinimumFacadeSpan,o.PlaneGroupingDistance,o.MaximumCornerJoin,o.MaximumHeightJoin,o.MaximumBakedRelief,o.MaximumFilledAreaFraction,o.MaximumBakeApertureSpan,o.MaximumJoinedCornerRelief,o.MaximumSourceGroundSkirt})
                Require(Finite(value)&&value>=0,"Invalid diagnostic scaffold option.");
            Require(o.MinimumFacadeArea>0&&o.MinimumFacadeSpan>0&&o.MaximumFilledAreaFraction<1,"Invalid facade scale or filled-area fraction.");
            Require(o.MaximumJoinedCornerRelief<=.25f&&o.MaximumSourceGroundSkirt<=.10f,"Boundary-relief policy exceeds the diagnostic limits.");
        }
        static Context Read(StructureProxyInput input,StructureProxyResult current,StructureProxySettings policy,Work work)
        {
            Require(input?.Positions!=null&&input.Indices!=null&&input.Indices.Length%3==0&&input.Owners!=null&&input.Nodes!=null&&input.Nodes.Length>0,"Missing immutable source geometry/hierarchy.");
            Require(Finite(input.Up)&&input.Up.sqrMagnitude>.1f,"Invalid source up axis.");int faces=input.Indices.Length/3;
            Require(input.SourceTriangleIds?.Length==faces&&input.FaceOwners?.Length==faces,"Missing complete source attribution.");
            Require(current?.Positions!=null&&current.Indices!=null&&current.Indices.Length%3==0&&current.TrianglePatchIds?.Length==current.Indices.Length/3&&current.Patches!=null,"Missing current geometry.");
            var evidence=current.PersistentEvidence;
            Require(evidence?.PatchSourceTriangleIds?.Length==current.Patches.Length&&evidence.PatchOwnerIds?.Length==current.Patches.Length,"Missing complete current provenance.");
            var sources=new Dictionary<int,int>();var ownerFaces=new List<int>[input.Owners.Length];
            for(int o=0;o<ownerFaces.Length;o++)ownerFaces[o]=new List<int>();
            for(int f=0;f<faces;f++){work.Take();int id=input.SourceTriangleIds[f],owner=input.FaceOwners[f];Require(id>=0&&!sources.ContainsKey(id)&&owner>=0&&owner<ownerFaces.Length,"Invalid source ID/owner.");sources.Add(id,f);ownerFaces[owner].Add(f);}
            var patches=new Dictionary<string,Patch>(StringComparer.Ordinal);
            for(int p=0;p<current.Patches.Length;p++) {
                work.Take();var r=current.Patches[p];Require(r!=null&&!string.IsNullOrEmpty(r.Id)&&evidence.PatchSourceTriangleIds[p]!=null&&evidence.PatchOwnerIds[p]!=null,"Missing patch identity/claims.");
                int[] ids=evidence.PatchSourceTriangleIds[p].Distinct().OrderBy(x=>x).ToArray();foreach(int id in ids){work.Take();Require(sources.ContainsKey(id),"Unknown source claim.");}
                int[] owners=ids.Select(id=>input.FaceOwners[sources[id]]).Distinct().OrderBy(x=>x).ToArray();
                Require(owners.SequenceEqual(evidence.PatchOwnerIds[p].Distinct().OrderBy(x=>x)),"Source/owner claims disagree.");
                bool wall=r.GeometryKind!=null&&r.GeometryKind.StartsWith("OpaquePersistentFacade",StringComparison.Ordinal);
                if(patches.TryGetValue(r.Id,out var existing)){Require(existing.Wall==wall,"Aliased facade policy conflict.");existing.Sources=existing.Sources.Concat(ids).Distinct().OrderBy(x=>x).ToArray();existing.Owners=existing.Owners.Concat(owners).Distinct().OrderBy(x=>x).ToArray();}
                else patches.Add(r.Id,new Patch{Id=r.Id,Sources=ids,Owners=owners,Report=r,Wall=wall});
            }
            for(int f=0;f<current.TriangleCount;f++){work.Take();Require(patches.TryGetValue(current.TrianglePatchIds[f],out var patch),"Unknown current patch identity.");patch.Faces.Add(f);}
            foreach(var patch in patches.Values) {
                work.Take();var points=patch.Faces.SelectMany(f=>Points(current.Positions,current.Indices,f)).ToArray();patch.Bounds=BoundsOf(points);
                patch.Protected=Protected(patch.Bounds,policy.Regions);
                foreach(int id in patch.Sources){work.Take();if(Protected(BoundsOf(Points(input.Positions,input.Indices,sources[id])),policy.Regions))patch.Protected=true;}
            }
            return new Context{Source=input,Current=current,Policy=policy,Up=input.Up.normalized,Work=work,Patches=patches.Values.ToArray(),Sources=sources,OwnerFaces=ownerFaces};
        }
        static List<WallPanel> SelectPanels(Context c,Options options,List<FacadeDiagnostic> diagnostics,Report report)
        {
            var groups=new List<PlaneGroup>();
            foreach(var patch in c.Patches.Where(p=>p.Wall&&p.Faces.Count>0).OrderByDescending(p=>p.Report.SourceArea).ThenBy(p=>p.Id,StringComparer.Ordinal)) {
                c.Work.Take();if(patch.Protected){diagnostics.Add(new FacadeDiagnostic{Id=patch.Id,PatchIds=new[]{patch.Id},BeforeTriangles=patch.Faces.Count,AfterTriangles=patch.Faces.Count,Decision="Protected facade retained unchanged."});continue;}
                var n=patch.Report.Normal;Require(Finite(n),"Nonfinite facade normal.");n=(n-c.Up*Vector3.Dot(n,c.Up)).normalized;if(n.sqrMagnitude<.9f)continue;
                var points=patch.Faces.SelectMany(f=>Points(c.Current.Positions,c.Current.Indices,f)).ToArray();float d=points.Average(p=>Vector3.Dot(p,n));
                var group=groups.FirstOrDefault(g=>Vector3.Dot(g.N,n)>.999f&&Math.Abs(g.D-d)<=options.PlaneGroupingDistance&&g.Patches.Any(p=>Expanded(p.Bounds,options.MaximumCornerJoin).Intersects(patch.Bounds)));
                if(group==null){group=new PlaneGroup{N=n,D=d};groups.Add(group);}group.Patches.Add(patch);
            }
            var panels=new List<WallPanel>();int serial=0;
            foreach(var group in groups) {
                c.Work.Take();var h=Vector3.Cross(c.Up,group.N).normalized;float x0=float.PositiveInfinity,x1=float.NegativeInfinity,y0=x0,y1=x1,lowD=x0,highD=x1;
                foreach(var patch in group.Patches)foreach(int f in patch.Faces) {
                    c.Work.Take();foreach(var q in Points(c.Current.Positions,c.Current.Indices,f)){float x=Vector3.Dot(q,h),y=Vector3.Dot(q,c.Up),d=Vector3.Dot(q,group.N);x0=Math.Min(x0,x);x1=Math.Max(x1,x);y0=Math.Min(y0,y);y1=Math.Max(y1,y);lowD=Math.Min(lowD,d);highD=Math.Max(highD,d);}
                }
                var spans=SourceIntervals(c,group,h,x0,x1,options);if(spans.Count>1)report.ProposedSplitFacadeIntervals+=spans.Count-1;
                var sourceSets=AssignIntervalSources(c,group,h,spans);
                for(int spanIndex=0;spanIndex<spans.Count;spanIndex++) {
                    c.Work.Take();var span=spans[spanIndex];double area=ProjectedCurrentArea(c,group,h,span.Low,span.High);
                    double rectangle=(double)(span.High-span.Low)*(y1-y0);var diagnostic=new FacadeDiagnostic{Id="major-facade:"+serial++,PatchIds=group.Patches.Select(p=>p.Id).ToArray(),BeforeTriangles=spanIndex==0?group.Patches.Sum(p=>p.Faces.Count):0,AfterTriangles=0,Width=span.High-span.Low,Height=y1-y0,CurrentProjectedArea=area,PanelArea=rectangle,IntentionallyFilledProjectedArea=Math.Max(0,rectangle-area)};
                    diagnostics.Add(diagnostic);float width=span.High-span.Low,height=y1-y0;
                    bool narrow=width<options.MinimumFacadeSpan;
                    if(rectangle<options.MinimumFacadeArea||height<options.MinimumFacadeSpan||(narrow&&(width<options.MinimumFacadeSpan*.1f||height<options.MinimumFacadeSpan*2))){diagnostic.Decision="Facade below major-panel scale; retained.";continue;}
                    if(rectangle>0&&Math.Max(0,rectangle-area)/rectangle>options.MaximumFilledAreaFraction){diagnostic.Decision="Major missing facade fraction exceeds explicit opaque-fill policy; retained.";continue;}
                    float plane=(lowD+highD)*.5f;var sources=sourceSets[spanIndex];
                    var panel=new WallPanel{Id=diagnostic.Id,A=group.N*plane+h*span.Low,B=group.N*plane+h*span.High,Normal=group.N,PlaneDistance=plane,Bottom=y0,Top=y1,OriginalBottom=y0,OriginalTop=y1,TallNarrowReturn=narrow,FamilyComponentCount=spans.Count,
                        PatchIds=diagnostic.PatchIds,SourceTriangleIds=sources,OwnerIds=sources.Select(id=>c.Source.FaceOwners[c.Sources[id]]).Distinct().OrderBy(x=>x).ToArray(),CurrentProjectedArea=area,PanelArea=rectangle,MaximumPlaneResidual=Math.Max(plane-lowD,highD-plane)};
                    if(Protected(PanelBounds(panel,c.Up),c.Policy.Regions)){diagnostic.Decision="Coarse whole-wall panel would enter protected region; retained.";continue;}
                    diagnostic.Decision="Source horizontal-interval facade panel selected; shared-corner assembly pending.";panels.Add(panel);
                }
            }
            StabilizePanelFamilies(panels,diagnostics,c.Up,options,c.Work);
            return panels;
        }
        // Recover a genuinely simple body from broad source planes and its source roof/section
        // outline. This branch is never used for a protected or multi-step footprint. A missing
        // side is an explicit diagnostic closure, with NO invented direct wall source claims.
        static void RecoverRectangularBody(Context c,List<WallPanel> panels,Options options,List<FacadeDiagnostic> diagnostics,Report report)
        {
            if(panels.Count<3||panels.Count>4||(c.Policy.Regions??Array.Empty<StructureProxyRegion>()).Any(r=>r.ProtectBoundary||r.ProtectOpenings||r.ExcludeGeometry))return;
            int first=-1,opposite=-1;
            for(int i=0;i<panels.Count&&first<0;i++)for(int j=i+1;j<panels.Count;j++)if(Vector3.Dot(panels[i].Normal,panels[j].Normal)<-.999f){first=i;opposite=j;break;}
            if(first<0)return;var n=panels[first].Normal;var side=panels.FirstOrDefault(p=>Math.Abs(Vector3.Dot(p.Normal,n))<.01f);if(side==null)return;
            var other=side.Normal;
            if(panels.Any(p=>Math.Max(Math.Abs(Vector3.Dot(p.Normal,n)),Math.Abs(Vector3.Dot(p.Normal,other)))<.999f))return;
            var directions=new[]{n,-n,other,-other};var bySide=new WallPanel[4];
            foreach(var panel in panels){int index=Array.FindIndex(directions,d=>Vector3.Dot(d,panel.Normal)>.999f);if(index<0||bySide[index]!=null)return;bySide[index]=panel;}
            float top=panels.Select(p=>p.Top).OrderBy(x=>x).ElementAt(panels.Count/2),ground=panels.Min(p=>p.Bottom);
            var roofPoints=new List<Vector3>();var roofSources=new List<int>();var sectionPoints=new List<Vector3>();var sectionSources=new List<int>();
            for(int f=0;f<c.Source.Indices.Length/3;f++) {
                c.Work.Take();var points=Points(c.Source.Positions,c.Source.Indices,f);var cross=Vector3.Cross(points[1]-points[0],points[2]-points[0]);float twiceArea=cross.magnitude;
                if(twiceArea<=1e-8f)continue;var normal=cross/twiceArea;float vertical=Vector3.Dot(normal,c.Up);
                float low=points.Min(p=>Vector3.Dot(p,c.Up)),high=points.Max(p=>Vector3.Dot(p,c.Up));
                if(vertical>.5f&&vertical<.999f&&twiceArea>=2&&low>top+.15f){roofPoints.AddRange(points);roofSources.Add(c.Source.SourceTriangleIds[f]);}
                if(Math.Abs(vertical)>.02f||high>top+.05f||low>top-.2f)continue;
                bool near=false;foreach(var panel in panels){c.Work.Take();if(Math.Abs(Vector3.Dot(normal,panel.Normal))>.995f&&points.All(p=>Math.Abs(Vector3.Dot(p,panel.Normal)-panel.PlaneDistance)<=options.MaximumBakedRelief)){near=true;break;}}
                if(!near)continue;sectionPoints.AddRange(points);sectionSources.Add(c.Source.SourceTriangleIds[f]);ground=Math.Min(ground,low);
            }
            if(sectionPoints.Count==0)return;
            var distances=new float[4];for(int i=0;i<4;i++)if(bySide[i]!=null)distances[i]=bySide[i].PlaneDistance;
            var overhangs=new List<float>();if(roofPoints.Count>0)for(int i=0;i<4;i++)if(bySide[i]!=null){float roof=roofPoints.Max(p=>Vector3.Dot(p,directions[i]));float inset=roof-distances[i];if(inset>=0&&inset<Math.Min(5,top-ground))overhangs.Add(inset);}
            bool roofInference=overhangs.Count>=3&&overhangs.Max()-overhangs.Min()<=options.MaximumCornerJoin;
            float commonInset=roofInference?overhangs.OrderBy(x=>x).ElementAt(overhangs.Count/2):0;
            for(int i=0;i<4;i++)if(bySide[i]==null) {
                distances[i]=roofInference?roofPoints.Max(p=>Vector3.Dot(p,directions[i]))-commonInset:sectionPoints.Max(p=>Vector3.Dot(p,directions[i]));
                var inferred=new WallPanel{Id="major-body-inferred-side:"+i,Normal=directions[i],PlaneDistance=distances[i],Bottom=ground,Top=top,OriginalBottom=ground,OriginalTop=top,InferredClosure=true,
                    PatchIds=Array.Empty<string>(),SourceTriangleIds=Array.Empty<int>(),OwnerIds=Array.Empty<int>(),OutlineSourceTriangleIds=(roofInference?roofSources:sectionSources).Distinct().OrderBy(x=>x).ToArray()};
                bySide[i]=inferred;panels.Add(inferred);report.InferredClosureWalls++;
                diagnostics.Add(new FacadeDiagnostic{Id=inferred.Id,PatchIds=Array.Empty<string>(),Decision="Explicit diagnostic closure: source roof/section outline supports extent; no direct wall surface exists or is claimed."});
            }
            // All four corners are solved once from the same four planes, not from inset window
            // patch endpoints. This is the architecture's body frame for walls, roof and attachments.
            var corners=new Vector3[2,2];
            for(int a=0;a<2;a++)for(int b=0;b<2;b++) {
                var na=directions[a];var nb=directions[b+2];float determinant=Vector3.Dot(na,Vector3.Cross(nb,c.Up));
                if(Math.Abs(determinant)<.9f)return;corners[a,b]=(Vector3.Cross(nb,c.Up)*distances[a]+Vector3.Cross(c.Up,na)*distances[b+2])/determinant;
            }
            for(int i=0;i<4;i++) {
                var panel=bySide[i];var a=i<2?corners[i,0]:corners[0,i-2];var b=i<2?corners[i,1]:corners[1,i-2];
                if(Vector3.Dot(b-a,Vector3.Cross(c.Up,panel.Normal))<0){var save=a;a=b;b=save;}
                panel.MaximumCornerMovement=Math.Max(panel.MaximumCornerMovement,Math.Max((panel.A-a).magnitude,(panel.B-b).magnitude));
                if(panel.InferredClosure)panel.MaximumCornerMovement=0;
                panel.A=a;panel.B=b;panel.Bottom=ground;panel.Top=top;panel.PanelArea=(b-a).magnitude*(top-ground);
                var diagnostic=diagnostics.Single(d=>d.Id==panel.Id);diagnostic.Width=(b-a).magnitude;diagnostic.Height=top-ground;diagnostic.PanelArea=panel.PanelArea;
                diagnostic.IntentionallyFilledProjectedArea=Math.Max(0,panel.PanelArea-panel.CurrentProjectedArea);
            }
            c.RecoveredBody=true;report.RecoveredRectangularBody=true;report.RecoveredGroundHeight=ground;
            report.BodyRecoveryEvidence=roofInference?"Source vertical masonry/column sections recover ground; three matched roof overhangs infer the missing side from the source roof outline. Closure has no direct surface claims.":"Source vertical masonry/column section extrema recover ground and any missing side. Missing-side closure is diagnostic and has no direct surface claims.";
        }
        static void JoinCorners(List<WallPanel> panels,Vector3 up,Options options,Work work)
        {
            var pairs=new List<(int,int,int,int,Vector3,float)>();
            for(int i=0;i<panels.Count;i++)for(int j=i+1;j<panels.Count;j++) {
                work.Take();var a=panels[i];var b=panels[j];if(Math.Min(a.Top,b.Top)<=Math.Max(a.Bottom,b.Bottom))continue;
                float det=Vector3.Dot(a.Normal,Vector3.Cross(b.Normal,up));if(Math.Abs(det)<.2f)continue;
                var p=(Vector3.Cross(b.Normal,up)*a.PlaneDistance+Vector3.Cross(up,a.Normal)*b.PlaneDistance)/det;
                for(int ea=0;ea<2;ea++)for(int eb=0;eb<2;eb++){work.Take();float da=((ea==0?a.A:a.B)-p).magnitude,db=((eb==0?b.A:b.B)-p).magnitude;if(da<=options.MaximumCornerJoin&&db<=options.MaximumCornerJoin)pairs.Add((i,j,ea,eb,p,da+db));}
            }
            var assigned=new HashSet<int>();
            foreach(var pair in pairs.OrderBy(p=>p.Item6).ThenBy(p=>p.Item1).ThenBy(p=>p.Item2)) {
                work.Take();int ia=pair.Item1*2+pair.Item3,ib=pair.Item2*2+pair.Item4;if(assigned.Contains(ia)||assigned.Contains(ib))continue;
                var a=panels[pair.Item1];var b=panels[pair.Item2];var p=pair.Item5;
                a.MaximumCornerMovement=Math.Max(a.MaximumCornerMovement,((pair.Item3==0?a.A:a.B)-p).magnitude);
                b.MaximumCornerMovement=Math.Max(b.MaximumCornerMovement,((pair.Item4==0?b.A:b.B)-p).magnitude);
                if(pair.Item3==0)a.A=p;else a.B=p;if(pair.Item4==0)b.A=p;else b.B=p;assigned.Add(ia);assigned.Add(ib);
            }
        }
        static void JoinHeights(List<WallPanel> panels,Options options,Work work)
        {
            // Deterministic height clusters use their full span, preventing transitive drift.
            foreach(bool top in new[]{false,true}) {
                var sorted=panels.OrderBy(p=>top?p.Top:p.Bottom).ToArray();int i=0;
                while(i<sorted.Length){work.Take();int j=i+1;float low=top?sorted[i].Top:sorted[i].Bottom;while(j<sorted.Length&&(top?sorted[j].Top:sorted[j].Bottom)-low<=options.MaximumHeightJoin){work.Take();j++;}
                    float value=top?sorted[(i+j-1)/2].Top:sorted[(i+j-1)/2].Bottom;for(int k=i;k<j;k++){work.Take();if(top)sorted[k].Top=value;else sorted[k].Bottom=value;}i=j;
                }
            }
        }
        static void AssignCorners(List<WallPanel> panels,Work work)
        {
            var map=new Dictionary<Vector3,int>();foreach(var p in panels){work.Take();if(!map.TryGetValue(p.A,out int a)){a=map.Count;map.Add(p.A,a);}if(!map.TryGetValue(p.B,out int b)){b=map.Count;map.Add(p.B,b);}p.CornerA=a;p.CornerB=b;}
        }
        static void AbsorbRelief(Context c,List<WallPanel> panels,HashSet<string> replaced,Options options,Dictionary<string,int> absorbed,Report report)
        {
            var eligible=new Dictionary<int,bool>();var distances=new Dictionary<int,double>();var interiorDistances=new Dictionary<int,double>();
            foreach(var patch in c.Patches.Where(p=>!replaced.Contains(p.Id)&&p.Faces.Count>0&&!p.Protected&&!p.Reserved&&!p.Wall)) {
                c.Work.Take();bool ownerSafe=true;
                foreach(int owner in patch.Owners) {
                    c.Work.Take();if(!eligible.TryGetValue(owner,out bool safe)) {
                        safe=c.OwnerFaces[owner].Count>0&&!(options.ReservedOwnerIds??Array.Empty<int>()).Contains(owner);double maximum=0,interior=0;
                        float top=panels.Max(p=>p.Top);
                        foreach(int f in c.OwnerFaces[owner]) {
                            c.Work.Take();var points=Points(c.Source.Positions,c.Source.Indices,f);
                            if(points.Any(p=>Vector3.Dot(p,c.Up)>top+.15f)||Protected(BoundsOf(points),c.Policy.Regions)||!NearBodyPolicy(c,points,panels,options.MaximumBakedRelief,out _,out double distance,out double interiorDistance)){safe=false;break;}maximum=Math.Max(maximum,distance);interior=Math.Max(interior,interiorDistance);
                        }
                        eligible.Add(owner,safe);distances.Add(owner,maximum);interiorDistances.Add(owner,interior);
                    }
                    if(!safe){ownerSafe=false;break;}
                }
                if(!ownerSafe)continue;
                int backing=-1;double currentMaximum=0;bool currentSafe=true;
                foreach(int f in patch.Faces){c.Work.Take();if(!NearBodyPolicy(c,Points(c.Current.Positions,c.Current.Indices,f),panels,options.MaximumBakedRelief,out int panel,out double distance,out _)){currentSafe=false;break;}if(backing<0)backing=panel;currentMaximum=Math.Max(currentMaximum,distance);}
                if(!currentSafe||backing<0)continue;
                absorbed.Add(patch.Id,backing);report.AbsorbedTriangles+=patch.Faces.Count;
                report.MaximumAbsorbedCurrentDistance=Math.Max(report.MaximumAbsorbedCurrentDistance,currentMaximum);
                foreach(int owner in patch.Owners){report.MaximumAbsorbedSourceDistance=Math.Max(report.MaximumAbsorbedSourceDistance,distances[owner]);report.MaximumAbsorbedInteriorDistance=Math.Max(report.MaximumAbsorbedInteriorDistance,interiorDistances[owner]);}
            }
            if(!c.RecoveredBody&&options.RetireCoveredPatchDomains) {
                var proofs=new List<DomainProof>();
                foreach(var patch in c.Patches.Where(p=>!replaced.Contains(p.Id)&&!absorbed.ContainsKey(p.Id)&&p.Faces.Count>0&&!p.Protected)) {
                    c.Work.Take();if(!CoverPatchDomain(c,patch,panels,options,out var proof))continue;
                    absorbed.Add(patch.Id,Array.FindIndex(panels.ToArray(),p=>p.Id==proof.BackingPanelIds[0]));
                    proofs.Add(proof);report.RetiredCoveredPatchDomains++;report.AbsorbedTriangles+=patch.Faces.Count;
                    report.MaximumAbsorbedCurrentDistance=Math.Max(report.MaximumAbsorbedCurrentDistance,proof.MaximumCurrentNormalOffset);
                    report.MaximumAbsorbedSourceDistance=Math.Max(report.MaximumAbsorbedSourceDistance,proof.MaximumSourceNormalOffset);
                }
                report.CoveredDomains=proofs.ToArray();
            }
            report.AbsorbedOwners=c.Patches.Where(p=>absorbed.ContainsKey(p.Id)).SelectMany(p=>p.Owners).Distinct().Count();
        }
        static bool NearBodyPolicy(Context c,Vector3[] points,List<WallPanel> panels,float limit,out int selected,out double distance,out double interiorDistance)
        {
            interiorDistance=0;
            if(!c.RecoveredBody)return NearPanel(points,panels,c.Up,limit,c.Work,out selected,out distance);
            // For a source-recovered CLOSED rectangular body, geometry wholly inside the opaque
            // volume is hidden geometry, not a facade-displacement error. Bound only the outward
            // excursion. Every vertex of every complete source owner is tested; centroids and a
            // successful subset never authorize removing a projecting owner. Roof owners and
            // reserved structural owners have already failed the independent admission gates.
            NearPanel(points,panels,c.Up,float.PositiveInfinity,c.Work,out selected,out double nearestSurface);
            float bottom=panels.Min(p=>p.Bottom),top=panels.Max(p=>p.Top);distance=0;bool hasInterior=false;
            foreach(var point in points) {
                c.Work.Take();double squared=0;bool inside=true;
                foreach(var panel in panels){c.Work.Take();double outward=Vector3.Dot(point,panel.Normal)-panel.PlaneDistance;if(outward>0){squared+=outward*outward;inside=false;}}
                double height=Vector3.Dot(point,c.Up);double vertical=Math.Max(0,Math.Max(bottom-height,height-top));squared+=vertical*vertical;
                if(vertical>0)inside=false;if(inside)hasInterior=true;distance=Math.Max(distance,Math.Sqrt(squared));
            }
            if(hasInterior)interiorDistance=nearestSurface;
            return selected>=0&&distance<=limit;
        }
        static bool NearPanel(Vector3[] points,List<WallPanel> panels,Vector3 up,float limit,Work work,out int selected,out double distance)
        {
            selected=-1;distance=double.PositiveInfinity;
            for(int i=0;i<panels.Count;i++) {
                work.Take();var p=panels[i];if(p.TopProfile.Length>2&&!ProfileTriangleCovered(points,p,up,1e-5,work))continue;var ab=p.B-p.A;double squared=Vector3.Dot(ab,ab);if(squared<=0)continue;double maximum=0;
                foreach(var q in points){double height=Vector3.Dot(q,up);var horizontal=q-up*(float)height;double t=Vector3.Dot(horizontal-p.A,ab)/squared;t=Math.Max(0,Math.Min(1,t));var closest=p.A+ab*(float)t+up*Mathf.Clamp((float)height,p.Bottom,p.Top);maximum=Math.Max(maximum,(q-closest).magnitude);}
                if(maximum<distance){distance=maximum;selected=i;}
            }
            return selected>=0&&distance<=limit;
        }
        static Candidate Assemble(Context c,List<WallPanel> panels,HashSet<string> replaced,Dictionary<string,int> absorbed,List<FacadeDiagnostic> diagnostics,Report report)
        {
            var vertices=new List<Vector3>();var indices=new List<int>();var ids=new List<string>();var records=new List<StructureProxyPatchReport>();var sources=new List<int[]>();var owners=new List<int[]>();
            foreach(var patch in c.Patches) {
                c.Work.Take();if(replaced.Contains(patch.Id)||absorbed.ContainsKey(patch.Id))continue;
                foreach(int f in patch.Faces){c.Work.Take();int offset=vertices.Count;vertices.AddRange(Points(c.Current.Positions,c.Current.Indices,f));indices.AddRange(new[]{offset,offset+1,offset+2});ids.Add(patch.Id);}
                if(patch.Faces.Count==0)continue;records.Add(CloneReport(patch.Report,patch.Id,patch.Sources.Length,patch.Faces.Count));sources.Add(patch.Sources);owners.Add(patch.Owners);report.RetainedTriangles+=patch.Faces.Count;
            }
            var shared=new Dictionary<Vector3,int>();
            for(int panelIndex=0;panelIndex<panels.Count;panelIndex++) {
                c.Work.Take();var p=panels[panelIndex];int before=indices.Count;
                EmitProfilePanel(p,c.Up,c.Work,vertices,indices,ids,shared);
                int count=(indices.Count-before)/3;report.WallTriangles+=count;
                var donors=c.Patches.Where(x=>absorbed.TryGetValue(x.Id,out int backing)&&backing==panelIndex).ToArray();
                p.SourceTriangleIds=p.SourceTriangleIds.Concat(donors.SelectMany(x=>x.Sources)).Distinct().OrderBy(x=>x).ToArray();p.OwnerIds=p.OwnerIds.Concat(donors.SelectMany(x=>x.Owners)).Distinct().OrderBy(x=>x).ToArray();
                records.Add(new StructureProxyPatchReport{Id=p.Id,GeometryKind=p.InferredClosure?"MajorFacadeClosure":"DiagnosticMajorFacadeScaffold",Normal=p.Normal,PlaneDistance=p.PlaneDistance,SourceTriangles=p.SourceTriangleIds.Length,OutputTriangles=count});sources.Add(p.SourceTriangleIds);owners.Add(p.OwnerIds);
                var diag=diagnostics.Single(x=>x.Id==p.Id);diag.AfterTriangles=count;diag.Width=(p.B-p.A).magnitude;diag.Height=p.Top-p.Bottom;diag.PanelArea=ProfileArea(p,c.Up);diag.IntentionallyFilledProjectedArea=Math.Max(0,diag.PanelArea-p.CurrentProjectedArea);diag.MaximumCornerMovement=p.MaximumCornerMovement;diag.MaximumPlaneResidual=p.MaximumPlaneResidual;diag.MaximumHeightMovement=Math.Max(Math.Abs(p.Bottom-p.OriginalBottom),Math.Abs(p.Top-p.OriginalTop));diag.Decision="Fresh whole-facade panel; shared plane corners and floor/eave heights; diagnostic QA required.";
            }
            var result=new StructureProxyResult{Positions=vertices.ToArray(),Indices=indices.ToArray(),TrianglePatchIds=ids.ToArray(),Patches=records.ToArray(),SourceTriangles=c.Current.SourceTriangles,OmittedTriangles=c.Current.OmittedTriangles,FilledHoles=c.Current.FilledHoles,BudgetExceeded=indices.Count/3>c.Policy.MaxTriangleCount,
                PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=sources.ToArray(),PatchOwnerIds=owners.ToArray(),PatchReasons=records.Select(r=>r.GeometryKind).ToArray()}};
            return new Candidate{Result=result,Positions=result.Positions,Indices=result.Indices,TrianglePatchIds=result.TrianglePatchIds,WallPanels=panels.ToArray(),RoofFootprints=Footprints(panels,c.Up,c.Work),Up=c.Up,PatchSourceTriangleIds=sources.ToArray(),PatchOwnerIds=owners.ToArray()};
        }
        static Vector3[][] Footprints(List<WallPanel> panels,Vector3 up,Work work)
        {
            var edges=new Dictionary<int,List<int>>();for(int i=0;i<panels.Count;i++)foreach(int corner in new[]{panels[i].CornerA,panels[i].CornerB}){work.Take();if(!edges.TryGetValue(corner,out var list))edges.Add(corner,list=new List<int>());list.Add(i);}
            var used=new HashSet<int>();var rings=new List<Vector3[]>();
            for(int seed=0;seed<panels.Count;seed++) {
                work.Take();if(used.Contains(seed))continue;var points=new List<Vector3>();var visited=new HashSet<int>();int face=seed,corner=panels[seed].CornerA,start=corner;bool closed=false;
                while(visited.Add(face)){work.Take();var p=panels[face];if(!edges.TryGetValue(corner,out var adjacent)||adjacent.Count!=2)break;
                    var other=panels[adjacent[0]==face?adjacent[1]:adjacent[0]];float top=Math.Max(EndpointTop(p,corner==p.CornerA,up),EndpointTop(other,corner==other.CornerA,up));points.Add((p.CornerA==corner?p.A:p.B)+up*top);
                    corner=p.CornerA==corner?p.CornerB:p.CornerA;if(corner==start){closed=true;break;}if(!edges.TryGetValue(corner,out var next)||next.Count!=2)break;face=next[0]==face?next[1]:next[0];}
                foreach(int i in visited)used.Add(i);if(closed&&points.Count>=3){double area=0;for(int j=0;j<points.Count;j++)area+=Vector3.Dot(Vector3.Cross(points[j],points[(j+1)%points.Count]),up);if(area<0)points.Reverse();rings.Add(points.ToArray());}
            }
            return rings.ToArray();
        }
        static void Emit(Vector3 a,Vector3 b,Vector3 c,Vector3 normal,string id,List<Vector3> vertices,List<int> indices,List<string> ids,Dictionary<Vector3,int> shared)
        {
            var n=Vector3.Cross(b-a,c-a);Require(n.sqrMagnitude>1e-12f,"Degenerate major wall panel.");if(Vector3.Dot(n,normal)<0){var save=b;b=c;c=save;}
            foreach(var point in new[]{a,b,c}){if(!shared.TryGetValue(point,out int index)){index=vertices.Count;shared.Add(point,index);vertices.Add(point);}indices.Add(index);}ids.Add(id);
        }
        static StructureProxyPatchReport CloneReport(StructureProxyPatchReport p,string id,int source,int output)=>new StructureProxyPatchReport{Id=id,GeometryKind=p.GeometryKind,Normal=p.Normal,PlaneDistance=p.PlaneDistance,SourceTriangles=source,OutputTriangles=output};
        static Vector3[] Points(Vector3[] p,int[] ix,int f){var r=new Vector3[3];for(int j=0;j<3;j++){int i=ix[f*3+j];Require(i>=0&&i<p.Length&&Finite(p[i]),"Invalid/nonfinite geometry point.");r[j]=p[i];}return r;}
        static Bounds BoundsOf(Vector3[] p){if(p.Length==0)return new Bounds();var b=new Bounds(p[0],Vector3.zero);foreach(var x in p)b.Encapsulate(x);return b;}
        static Bounds PanelBounds(WallPanel p,Vector3 up)=>BoundsOf(new[]{p.A+up*p.Bottom,p.B+up*p.Bottom,p.A+up*p.Top,p.B+up*p.Top});
        static Bounds Expanded(Bounds b,float amount){b.Expand(amount*2);return b;}
        static bool Protected(Bounds b,StructureProxyRegion[] regions)=>regions!=null&&regions.Any(r=>(r.ProtectBoundary||r.ProtectOpenings||r.ExcludeGeometry)&&b.Intersects(r.Bounds));
        static bool Finite(float x)=>!float.IsNaN(x)&&!float.IsInfinity(x);
        static bool Finite(Vector3 p)=>Finite(p.x)&&Finite(p.y)&&Finite(p.z);
        static void Require(bool condition,string reason){if(!condition)throw new Rejected(reason);}
    }
}
