using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyMajorFacadeScaffold
    {
        readonly struct HorizontalSpan
        {
            internal readonly float Low,High;
            internal HorizontalSpan(float low,float high){Low=low;High=high;}
        }
        static List<HorizontalSpan> SourceIntervals(Context c,PlaneGroup group,Vector3 tangent,float fallbackLow,float fallbackHigh,Options options)
        {
            var spans=new List<HorizontalSpan>();
            foreach(int id in group.Patches.SelectMany(p=>p.Sources).Distinct()) {
                c.Work.Take();var p=Points(c.Source.Positions,c.Source.Indices,c.Sources[id]);var normal=Vector3.Cross(p[1]-p[0],p[2]-p[0]).normalized;
                if(Vector3.Dot(normal,group.N)<.995f||p.Any(q=>Math.Abs(Vector3.Dot(q,group.N)-group.D)>options.PlaneGroupingDistance))continue;
                float low=p.Min(q=>Vector3.Dot(q,tangent)),high=p.Max(q=>Vector3.Dot(q,tangent));if(high>low)spans.Add(new HorizontalSpan(low,high));
            }
            if(spans.Count==0)return new List<HorizontalSpan>{new HorizontalSpan(fallbackLow,fallbackHigh)};
            return MergeSpans(spans,options.MaximumBakeApertureSpan,c.Work);
        }
        static List<HorizontalSpan> MergeSpans(IEnumerable<HorizontalSpan> source,float maximumGap,Work work)
        {
            var result=new List<HorizontalSpan>();
            foreach(var span in source.OrderBy(s=>s.Low).ThenBy(s=>s.High)) {
                work.Take();if(result.Count==0||span.Low>result[result.Count-1].High+maximumGap)result.Add(span);
                else {var last=result[result.Count-1];result[result.Count-1]=new HorizontalSpan(last.Low,Math.Max(last.High,span.High));}
            }
            return result;
        }
        static int[][] AssignIntervalSources(Context c,PlaneGroup group,Vector3 tangent,List<HorizontalSpan> spans)
        {
            var assigned=spans.Select(s=>new List<int>()).ToArray();
            foreach(int id in group.Patches.SelectMany(p=>p.Sources).Distinct().OrderBy(x=>x)) {
                c.Work.Take();var points=Points(c.Source.Positions,c.Source.Indices,c.Sources[id]);float center=points.Average(p=>Vector3.Dot(p,tangent));
                int best=0;float distance=float.PositiveInfinity;
                for(int i=0;i<spans.Count;i++){c.Work.Take();float d=Math.Max(0,Math.Max(spans[i].Low-center,center-spans[i].High));if(d<distance){distance=d;best=i;}}
                assigned[best].Add(id);
            }
            return assigned.Select(a=>a.ToArray()).ToArray();
        }
        static double ProjectedCurrentArea(Context c,PlaneGroup group,Vector3 tangent,float low,float high)
        {
            double area=0;
            foreach(var patch in group.Patches)foreach(int face in patch.Faces) {
                c.Work.Take();var polygon=Points(c.Current.Positions,c.Current.Indices,face).Select(p=>((double)Vector3.Dot(p,tangent),(double)Vector3.Dot(p,c.Up))).ToList();
                polygon=ClipHorizontal(polygon,low,true,c.Work);polygon=ClipHorizontal(polygon,high,false,c.Work);
                double twice=0;for(int i=0;i<polygon.Count;i++){var a=polygon[i];var b=polygon[(i+1)%polygon.Count];twice+=a.Item1*b.Item2-b.Item1*a.Item2;}area+=Math.Abs(twice)*.5;
            }
            return area;
        }
        static List<(double,double)> ClipHorizontal(List<(double,double)> polygon,double x,bool keepGreater,Work work)
        {
            var result=new List<(double,double)>();if(polygon.Count==0)return result;
            var a=polygon[polygon.Count-1];bool insideA=keepGreater?a.Item1>=x:a.Item1<=x;
            foreach(var b in polygon){work.Take();bool insideB=keepGreater?b.Item1>=x:b.Item1<=x;
                if(insideA!=insideB){double t=(x-a.Item1)/(b.Item1-a.Item1);result.Add((x,a.Item2+(b.Item2-a.Item2)*t));}if(insideB)result.Add(b);a=b;insideA=insideB;}
            return result;
        }
        static bool TallReturnJoins(WallPanel candidate,List<WallPanel> panels,Vector3 up,float limit,Work work)
        {
            var ends=new[]{new HashSet<int>(),new HashSet<int>()};
            for(int i=0;i<panels.Count;i++) {
                work.Take();var p=panels[i];if(ReferenceEquals(p,candidate)||p.TallNarrowReturn||Math.Min(p.Top,candidate.Top)-Math.Max(p.Bottom,candidate.Bottom)<(candidate.Top-candidate.Bottom)*.5f)continue;
                float determinant=Vector3.Dot(candidate.Normal,Vector3.Cross(p.Normal,up));if(Math.Abs(determinant)<.2f)continue;
                var intersection=(Vector3.Cross(p.Normal,up)*candidate.PlaneDistance+Vector3.Cross(up,candidate.Normal)*p.PlaneDistance)/determinant;
                if(Math.Min((intersection-p.A).magnitude,(intersection-p.B).magnitude)>limit)continue;
                if((intersection-candidate.A).magnitude<=limit)ends[0].Add(i);if((intersection-candidate.B).magnitude<=limit)ends[1].Add(i);
            }
            return ends[0].Any(a=>ends[1].Any(b=>a!=b));
        }
        static void StabilizePanelFamilies(List<WallPanel> panels,List<FacadeDiagnostic> diagnostics,Vector3 up,Options options,Work work)
        {
            bool changed;
            do {
                changed=false;var incomplete=new HashSet<string>(StringComparer.Ordinal);
                foreach(var panel in panels) {
                    work.Take();if(panel.PatchIds.Length==0||panel.FamilyComponentCount<=1)continue;
                    int count=0;foreach(var other in panels){work.Take();if(panel.PatchIds.SequenceEqual(other.PatchIds))count++;}
                    if(count!=panel.FamilyComponentCount)foreach(string id in panel.PatchIds)incomplete.Add(id);
                }
                for(int i=panels.Count-1;i>=0;i--) {
                    work.Take();var panel=panels[i];bool atomic=panel.PatchIds.Any(incomplete.Contains);
                    bool missingReturn=!atomic&&panel.TallNarrowReturn&&!TallReturnJoins(panel,panels,up,options.MaximumCornerJoin,work);
                    if(!atomic&&!missingReturn)continue;
                    var diagnostic=diagnostics.Single(d=>d.Id==panel.Id);
                    diagnostic.Decision=atomic?"Atomic split family retained unchanged: not every source-supported interval passed selection/protection.":"Tall narrow plane does not join two retained major facade intervals; original domain retained.";
                    diagnostic.AfterTriangles=diagnostic.BeforeTriangles;panels.RemoveAt(i);changed=true;
                }
            } while(changed);
        }
        sealed class BaseFace
        {
            internal Vector3[] P;
            internal Vector3 N;
            internal float Low,High;
            internal double Area;
            internal int SourceId;
        }
        sealed class GroundVote
        {
            internal WallPanel Panel;
            internal float Height,OriginalBottom;
            internal double Weight,Coverage;
            internal int[] Sources;
        }
        static void ExtendFromSourceGroundBands(Context c,List<WallPanel> panels,Options options,Report report)
        {
            var targets=panels.Where(p=>p.Top-p.Bottom>=options.MinimumFacadeSpan*2).ToArray();if(targets.Length==0)return;
            float maximumBottom=targets.Max(p=>p.Bottom);var faces=new List<BaseFace>();
            for(int face=0;face<c.Source.Indices.Length/3;face++) {
                c.Work.Take();var p=Points(c.Source.Positions,c.Source.Indices,face);float low=p.Min(q=>Vector3.Dot(q,c.Up)),high=p.Max(q=>Vector3.Dot(q,c.Up));
                if(low>=maximumBottom-.3f||high>=maximumBottom+.3f)continue;
                var normal=Vector3.Cross(p[1]-p[0],p[2]-p[0]);double area=normal.magnitude*.5;normal=normal.normalized;
                if(area<=1e-10||Math.Abs(Vector3.Dot(normal,c.Up))>.02f||Protected(BoundsOf(p),c.Policy.Regions))continue;
                faces.Add(new BaseFace{P=p,N=normal,Low=low,High=high,Area=area,SourceId=c.Source.SourceTriangleIds[face]});
            }
            var votes=new List<GroundVote>();
            foreach(var panel in targets) {
                c.Work.Take();var tangent=(panel.B-panel.A).normalized;float x0=Vector3.Dot(panel.A,tangent),x1=Vector3.Dot(panel.B,tangent);if(x0>x1){float save=x0;x0=x1;x1=save;}
                var bins=new Dictionary<int,List<(BaseFace,float,float,double)>>();
                foreach(var f in faces) {
                    c.Work.Take();if(f.Low>=panel.Bottom-.3f||f.High>=panel.Bottom+.3f||Vector3.Dot(f.N,panel.Normal)<.99f||f.P.Any(p=>Math.Abs(Vector3.Dot(p,panel.Normal)-panel.PlaneDistance)>options.MaximumBakedRelief))continue;
                    float lo=f.P.Min(p=>Vector3.Dot(p,tangent)),hi=f.P.Max(p=>Vector3.Dot(p,tangent));float overlap=Math.Min(x1,hi)-Math.Max(x0,lo);if(overlap<=0||hi<=lo)continue;
                    int bin=Mathf.RoundToInt(f.Low/.05f);if(!bins.TryGetValue(bin,out var list))bins.Add(bin,list=new List<(BaseFace,float,float,double)>());
                    list.Add((f,Math.Max(x0,lo),Math.Min(x1,hi),f.Area*overlap/(hi-lo)));
                }
                if(bins.Count==0)continue;var chosen=bins.OrderByDescending(b=>b.Value.Sum(v=>v.Item4)).ThenBy(b=>b.Key).First().Value;
                double weight=chosen.Sum(v=>v.Item4);var union=MergeSpans(chosen.Select(v=>new HorizontalSpan(v.Item2,v.Item3)),0,c.Work);double coverage=union.Sum(s=>(double)s.High-s.Low)/(x1-x0);
                if(weight<options.MinimumFacadeArea*.05||coverage<.35)continue;
                double cumulative=0;float height=chosen[0].Item1.Low;foreach(var v in chosen.OrderBy(v=>v.Item1.Low)){c.Work.Take();cumulative+=v.Item4;height=v.Item1.Low;if(cumulative>=weight*.5)break;}
                votes.Add(new GroundVote{Panel=panel,Height=height,Weight=weight,Coverage=coverage,OriginalBottom=panel.Bottom,Sources=chosen.Select(v=>v.Item1.SourceId).Distinct().OrderBy(x=>x).ToArray()});
            }
            if(votes.Count==0)return;
            // Independent facade votes establish shared floor stations. A small isolated prop
            // cannot drag an entire building down to its lowest vertex.
            foreach(var cluster in votes.GroupBy(v=>Mathf.RoundToInt(v.OriginalBottom/Math.Max(.05f,options.MaximumHeightJoin)))) {
                var heightMode=cluster.GroupBy(v=>Mathf.RoundToInt(v.Height/.05f)).OrderByDescending(g=>g.Sum(v=>v.Weight)).First().ToArray();
                float ground=heightMode.Min(v=>v.Height),old=heightMode.Select(v=>v.OriginalBottom).OrderBy(x=>x).ElementAt(heightMode.Length/2);
                foreach(var panel in targets) {
                    c.Work.Take();if(Math.Abs(panel.OriginalBottom-old)>options.MaximumHeightJoin||ground>=panel.Bottom||panel.Bottom-ground>options.MinimumFacadeSpan*2)continue;
                    var vote=heightMode.FirstOrDefault(v=>ReferenceEquals(v.Panel,panel));
                    bool neighboring=heightMode.Any(v=>Math.Min(Math.Min((panel.A-v.Panel.A).magnitude,(panel.A-v.Panel.B).magnitude),Math.Min((panel.B-v.Panel.A).magnitude,(panel.B-v.Panel.B).magnitude))<=options.MaximumCornerJoin);
                    if(vote==null&&!neighboring)continue;
                    var oldBottom=panel.Bottom;panel.Bottom=ground;if(Protected(PanelBounds(panel,c.Up),c.Policy.Regions)){panel.Bottom=oldBottom;continue;}
                    report.GroundExtendedPanels++;panel.HasDistributedSourceGround=vote!=null;panel.GroundEvidence=vote==null?"Shared ground station inherited only from connected source-supported facade neighbors.":"Area-weighted source base-band mode; finite supporting interval coverage="+vote.Coverage.ToString("G6")+". Whole-panel extension is explicit opaque facade policy.";
                    panel.OutlineSourceTriangleIds=panel.OutlineSourceTriangleIds.Concat(vote==null?heightMode.SelectMany(v=>v.Sources):vote.Sources).Distinct().OrderBy(x=>x).ToArray();
                }
            }
        }

        [Serializable] internal sealed class DomainProof
        {
            public bool Passed;
            public string PatchId,Reason;
            public string[] BackingPanelIds=Array.Empty<string>();
            public int[] SourceTriangleIds=Array.Empty<int>(),OwnerIds=Array.Empty<int>();
            public int CurrentTriangles,SourceTriangles;
            public long Work;
            public double MaximumCurrentNormalOffset,MaximumSourceNormalOffset,NumericalProjectionReserve;
            public bool JoinedBoundaryReliefPolicy,UsedJoinedCornerRelief,UsedSourceGroundSkirt;
            public double MaximumTangentialBoundaryRelief,MaximumGroundSkirtRelief,AllowedJoinedCornerRelief,AllowedGroundSkirtRelief;
        }
        /// <summary>Complete current patch AND its actual source claims must fit the finite convex
        /// wall union. Owner-level overlap is only provenance association, never a deletion gate.
        /// No arbitrary subset is retired. Protected source/current geometry fails closed.</summary>
        internal static bool CanRetirePatchToWalls(StructureProxyInput input,StructureProxyResult current,string patchId,
            WallPanel[] panels,StructureProxySettings policy,float maximumRelief,CancellationToken token,out DomainProof proof)
        {
            return CanRetirePatchToWalls(input,current,patchId,panels,policy,new Options{MaximumBakedRelief=maximumRelief},token,out proof);
        }
        internal static bool CanRetirePatchToWalls(StructureProxyInput input,StructureProxyResult current,string patchId,
            WallPanel[] panels,StructureProxySettings policy,Options options,CancellationToken token,out DomainProof proof)
        {
            proof=new DomainProof{PatchId=patchId};Work work=null;
            try {
                Require(options!=null&&policy!=null&&policy.MaxPlaneComparisons>0&&panels!=null&&panels.Length>0,"Invalid covered-domain inputs.");Validate(options);
                work=new Work(policy.MaxPlaneComparisons,token);var c=Read(input,current,policy,work);var patch=c.Patches.SingleOrDefault(p=>p.Id==patchId);Require(patch!=null,"Unknown complete current patch.");
                return CoverPatchDomain(c,patch,panels.ToList(),options,out proof);
            } catch(Rejected ex){proof.Reason=ex.Message;return false;}
            finally {proof.Work=work?.Used??0;}
        }
        static bool CoverPatchDomain(Context c,Patch patch,List<WallPanel> panels,Options options,out DomainProof proof)
        {
            long before=c.Work.Used;proof=new DomainProof{PatchId=patch.Id,SourceTriangleIds=(int[])patch.Sources.Clone(),OwnerIds=(int[])patch.Owners.Clone(),CurrentTriangles=patch.Faces.Count,SourceTriangles=patch.Sources.Length,JoinedBoundaryReliefPolicy=options.AllowJoinedBoundaryRelief,AllowedJoinedCornerRelief=options.AllowJoinedBoundaryRelief?options.MaximumJoinedCornerRelief:0,AllowedGroundSkirtRelief=options.AllowJoinedBoundaryRelief?options.MaximumSourceGroundSkirt:0};
            if(patch.Protected||patch.Faces.Count==0||patch.Sources.Length==0){proof.Reason="Missing complete patch or protected current/source geometry.";return false;}
            var backings=new HashSet<string>(StringComparer.Ordinal);var allowances=BoundaryAllowances(panels,c.Up,options,c.Work);
            foreach(int face in patch.Faces) {
                c.Work.Take();if(!FinitePanelCover(Points(c.Current.Positions,c.Current.Indices,face),panels,c.Up,options,allowances,c.Work,out int selected,out double offset,out double reserve,out double tangentRelief,out double groundRelief)){proof.Reason="Complete current patch extends outside finite wall projection or relief band.";return false;}
                backings.Add(panels[selected].Id);proof.MaximumCurrentNormalOffset=Math.Max(proof.MaximumCurrentNormalOffset,offset);proof.NumericalProjectionReserve=Math.Max(proof.NumericalProjectionReserve,reserve);RecordBoundaryRelief(proof,tangentRelief,groundRelief,reserve);
            }
            foreach(int id in patch.Sources) {
                c.Work.Take();var points=Points(c.Source.Positions,c.Source.Indices,c.Sources[id]);
                if(Protected(BoundsOf(points),c.Policy.Regions)||!FinitePanelCover(points,panels,c.Up,options,allowances,c.Work,out int selected,out double offset,out double reserve,out double tangentRelief,out double groundRelief)){proof.Reason="Actual complete source claims extend outside finite wall policy domain or protection.";return false;}
                backings.Add(panels[selected].Id);proof.MaximumSourceNormalOffset=Math.Max(proof.MaximumSourceNormalOffset,offset);proof.NumericalProjectionReserve=Math.Max(proof.NumericalProjectionReserve,reserve);RecordBoundaryRelief(proof,tangentRelief,groundRelief,reserve);
            }
            proof.BackingPanelIds=backings.OrderBy(x=>x,StringComparer.Ordinal).ToArray();proof.Passed=true;proof.Reason="Complete current and actual source-claim triangles fit finite wall domains under the reported relief policy; protected geometry is absent. Retire this whole domain only in joint assembly.";proof.Work=c.Work.Used-before;return true;
        }
        static void RecordBoundaryRelief(DomainProof proof,double tangent,double ground,double reserve)
        {
            proof.MaximumTangentialBoundaryRelief=Math.Max(proof.MaximumTangentialBoundaryRelief,tangent);proof.MaximumGroundSkirtRelief=Math.Max(proof.MaximumGroundSkirtRelief,ground);
            proof.UsedJoinedCornerRelief|=tangent>reserve;proof.UsedSourceGroundSkirt|=ground>reserve;
        }
        static bool VerifiedJoinedCorner(WallPanel panel,bool atA,List<WallPanel> panels,Vector3 up,Work work)
        {
            var point=atA?panel.A:panel.B;int corner=atA?panel.CornerA:panel.CornerB;
            foreach(var other in panels) {
                work.Take();if(ReferenceEquals(panel,other)||Math.Min(panel.Top,other.Top)<=Math.Max(panel.Bottom,other.Bottom))continue;
                if(Math.Abs(Vector3.Dot(panel.Normal,Vector3.Cross(other.Normal,up)))<.2f)continue;
                if((corner==other.CornerA&&point.Equals(other.A))||(corner==other.CornerB&&point.Equals(other.B)))return true;
            }
            return false;
        }
        static (double Left,double Right,double Below)[] BoundaryAllowances(List<WallPanel> panels,Vector3 up,Options options,Work work)
        {
            var result=new (double Left,double Right,double Below)[panels.Count];if(!options.AllowJoinedBoundaryRelief)return result;
            for(int i=0;i<panels.Count;i++){work.Take();var p=panels[i];result[i]=(VerifiedJoinedCorner(p,true,panels,up,work)?options.MaximumJoinedCornerRelief:0,VerifiedJoinedCorner(p,false,panels,up,work)?options.MaximumJoinedCornerRelief:0,p.HasDistributedSourceGround?options.MaximumSourceGroundSkirt:0);}
            return result;
        }
        static bool FinitePanelCover(Vector3[] points,List<WallPanel> panels,Vector3 up,Options options,(double Left,double Right,double Below)[] allowances,Work work,out int selected,out double maximum,out double reserve,out double tangentRelief,out double groundRelief)
        {
            selected=-1;maximum=double.PositiveInfinity;reserve=0;tangentRelief=0;groundRelief=0;
            for(int i=0;i<panels.Count;i++) {
                work.Take();var p=panels[i];var edge=p.B-p.A;double length=edge.magnitude;if(length<=0)continue;var tangent=edge/(float)length;
                double left=allowances[i].Left,right=allowances[i].Right,below=allowances[i].Below;
                double numerical=Math.Max(1e-6,Math.Max(length,p.Top-p.Bottom)*1e-6),offset=0,tx=0,gy=0;bool covered=true;
                foreach(var point in points) {
                    work.Take();var delta=point-p.A;double x=(double)delta.x*tangent.x+(double)delta.y*tangent.y+(double)delta.z*tangent.z;
                    double y=(double)point.x*up.x+(double)point.y*up.y+(double)point.z*up.z;
                    double height=(double)point.x*p.Normal.x+(double)point.y*p.Normal.y+(double)point.z*p.Normal.z-p.PlaneDistance;
                    if(x<-left-numerical||x>length+right+numerical||y<p.Bottom-below-numerical||y>p.Top+numerical||Math.Abs(height)>options.MaximumBakedRelief){covered=false;break;}
                    offset=Math.Max(offset,Math.Abs(height));tx=Math.Max(tx,Math.Max(0,Math.Max(-x,x-length)));gy=Math.Max(gy,Math.Max(0,p.Bottom-y));
                }
                if(covered&&p.TopProfile.Length>2)covered=ProfileTriangleCovered(points,p,up,numerical,work,left,right,below);
                if(covered&&offset<maximum){selected=i;maximum=offset;reserve=numerical;tangentRelief=tx;groundRelief=gy;}
            }
            return selected>=0;
        }
    }
}
