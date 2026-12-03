using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using S=SashaRX.UnityMeshLab.StructureProxySourceComponents;
using Dg=SashaRX.UnityMeshLab.PerforatedFacadeProxyDiagnostic;
using E=SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R=SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Geometric eligibility computed only from a frozen source. No names, JSON flags,
    /// history files, texture assumptions or semantic window certainty. Receiver output is diagnostic.</summary>
    internal static class PerforatedWindowEligibility
    {
        static readonly object authority=new object();
        internal sealed class Selection
        {
            readonly object grant;
            readonly S.Capture source;
            readonly Dg.DomainWork domain;
            readonly int[] loops,donors;
            readonly Dictionary<int,int[]> donorFaces;
            internal int DomainId=>domain.Id;
            internal int[] Loops=>(int[])loops.Clone();
            internal int[] DonorOwners=>(int[])donors.Clone();
            internal readonly double MinimumCoverage,MaximumDepth;
            internal readonly int ExpectedDonorTriangles;
            internal Selection(object key,S.Capture capture,Dg.DomainWork bound,List<Aperture> apertures,Dictionary<int,Owner> owners)
            {
                grant=key;source=capture;domain=bound;loops=apertures.Select(a=>a.Loop).OrderBy(i=>i).ToArray();donors=apertures.SelectMany(a=>a.Donors).Distinct().OrderBy(i=>i).ToArray();donorFaces=donors.ToDictionary(i=>i,i=>(int[])owners[i].Faces.Clone());
                MinimumCoverage=apertures.Min(a=>a.Coverage);MaximumDepth=apertures.Max(a=>a.Depth);ExpectedDonorTriangles=donors.Sum(i=>owners[i].Faces.Length);
            }
            internal bool AppliesTo(S.Capture capture,Dg.DomainWork value)=>ReferenceEquals(grant,authority)&&ReferenceEquals(source,capture)&&ReferenceEquals(domain,value)&&loops.Length>0;
            internal bool DepthAppliesTo(S.Capture capture,int owner,int[] faces)=>ReferenceEquals(grant,authority)&&ReferenceEquals(source,capture)&&MaximumDepth<=.65&&donorFaces.TryGetValue(owner,out var expected)&&expected.SequenceEqual(faces);
        }
        internal readonly struct V
        {
            internal readonly double X,Y,Z;internal V(double x,double y,double z){X=x;Y=y;Z=z;}internal V(Vector3 p){X=p.x;Y=p.y;Z=p.z;}
            public static V operator +(V a,V b)=>new V(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
            public static V operator -(V a,V b)=>new V(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            public static V operator *(V a,double b)=>new V(a.X*b,a.Y*b,a.Z*b);
        }
        readonly struct Q{internal readonly double X,Y;internal Q(double x,double y){X=x;Y=y;}}
        internal readonly struct P
        {
            internal readonly R X,Y;internal P(R x,R y){X=x;Y=y;}
            public static P operator +(P a,P b)=>new P(a.X+b.X,a.Y+b.Y);
            public static P operator -(P a,P b)=>new P(a.X-b.X,a.Y-b.Y);
            public static P operator *(P a,R b)=>new P(a.X*b,a.Y*b);
        }
        internal sealed class Aperture
        {
            internal Dg.DomainWork Domain;internal int Loop,Drop;
            internal int[] Vertices,Donors;
            internal V Origin,Normal,U,VAxis,Min,Max;
            internal double Short,Long,Area,MinU,MaxU,MinV,MaxV,Coverage,Depth;
            internal List<P> Polygon;
        }
        internal sealed class Owner
        {
            internal int Id;internal int[] Faces,Vertices;internal V Min,Max;
        }
        sealed class DonorCandidate
        {internal Owner Owner;internal List<List<P>> Triangles;internal double Maximum,MinimumSigned,MaximumSigned;}
        internal static List<Selection> Find(S.Capture source,StructureProxySourceNode[] nodes,List<Dg.DomainWork> domains,Dg.Policy policy,Dg.Budget total,CancellationToken token,List<string> warnings,List<Dg.WithheldDonor> withheld)
        {
            var apertureList=new List<Aperture>();var scope=policy.ReceiverOwnerScope==null?null:new HashSet<int>(policy.ReceiverOwnerScope);
            foreach(var domain in domains){token.ThrowIfCancellationRequested();if(domain.Reduction?.Accepted!=true||scope!=null&&!scope.Contains(domain.Owner))continue;
                for(int i=0;i<domain.Reduction.BoundaryLoops.Length;++i){if(domain.Reduction.BoundarySigns[i]>=0)continue;if(apertureList.Count>=1024||!total.CanSpend(4096)){warnings.Add("Aperture measurement count/work cap exhausted; additional geometry retained.");return new List<Selection>();}total.Take(4096);var a=Measure(domain,i);if(a!=null)apertureList.Add(a);}
            }
            long discoveryCharge=(long)apertureList.Count*apertureList.Count+(long)source.FaceCount*4+source.VertexCount;
            if(!total.CanSpend(discoveryCharge)){warnings.Add("Repeated-family and donor-index work budget unavailable; base retained.");return new List<Selection>();}total.Take(discoveryCharge);
            var repeated=new List<Aperture>();foreach(var a in apertureList)foreach(var b in apertureList){token.ThrowIfCancellationRequested();if(!ReferenceEquals(a,b)&&SameFamily(a,b)){repeated.Add(a);break;}}
            var owners=BuildOwners(source,token);var accepted=new List<Aperture>();int rejected=0;
            foreach(var a in repeated.OrderByDescending(x=>x.Area)){
                token.ThrowIfCancellationRequested();if(!total.CanSpend(policy.MaximumEligibilityWork)){warnings.Add("Aperture eligibility work cap reached; additional windows remain base geometry.");break;}
                var work=new E.WorkBudget(policy.MaximumEligibilityWork,token);
                try{
                    var residual=new List<List<P>>{new List<P>(a.Polygon)};R area=Area2(a.Polygon);var donorOwners=new List<int>();double depth=0;var candidates=new List<DonorCandidate>();
                    foreach(var owner in owners.Values){work.Step();if(owner.Id==a.Domain.Owner||owner.Faces.Length>policy.MaximumDonorOwnerFaces||!BroadOverlap(a,owner))continue;
                        if(!FitsPrism(source,a,owner,work,out double maximum,out double minimumSigned,out double maximumSigned))continue;
                        if(!CoherentOwnerDepth(source,a,owner,work)){withheld.Add(new Dg.WithheldDonor(a.Domain.Id,a.Loop,owner.Id,"Complete owner spans disconnected signed-depth intervals; cannot bridge layers."));continue;}
                        var triangles=new List<List<P>>();bool contributes=false;
                        foreach(int f in owner.Faces){work.Step();var tri=new List<P>{Project(source.Position(source.Vertex(f*3)),a.Drop),Project(source.Position(source.Vertex(f*3+1)),a.Drop),Project(source.Position(source.Vertex(f*3+2)),a.Drop)};R signed=SignedArea2(tri);if(signed.IsZero)continue;if(signed.Sign<0)tri.Reverse();if(!Area2(Clip(a.Polygon,tri,work)).IsZero)contributes=true;triangles.Add(tri);}
                        if(!contributes)continue;
                        if(!SameAssembly(nodes,a.Domain.Node,source.Node(owner.Faces[0]),work)){withheld.Add(new Dg.WithheldDonor(a.Domain.Id,a.Loop,owner.Id,"Unknown, invalid or outside immediate assembly ancestry; no coverage credit or retirement."));continue;}
                        Need(candidates.Count<policy.MaximumDonorCandidates,"Donor-candidate count cap exceeded.");candidates.Add(new DonorCandidate{Owner=owner,Triangles=triangles,Maximum=maximum,MinimumSigned=minimumSigned,MaximumSigned=maximumSigned});
                    }
                    foreach(var candidate in NearestCoherentLayer(candidates,a,withheld,work)){
                        R before=0;foreach(var part in residual)before+=Area2(part);
                        var previous=residual;residual=new List<List<P>>(residual);
                        foreach(var triangle in candidate.Triangles){if(residual.Count==0)break;var next=new List<List<P>>();foreach(var part in residual){work.Step();Subtract(part,triangle,next,work);Need(next.Count<=policy.MaximumUnionPieces,"Donor union fragment cap exceeded.");}residual=next;}
                        R after=0;foreach(var part in residual)after+=Area2(part);
                        if(after>=before){residual=previous;withheld.Add(new Dg.WithheldDonor(a.Domain.Id,a.Loop,candidate.Owner.Id,"No marginal aperture coverage in deterministic source-owner order; retained candidate."));continue;}
                        donorOwners.Add(candidate.Owner.Id);depth=Math.Max(depth,candidate.Maximum);
                    }
                    R uncovered=0;foreach(var polygon in residual){work.Step();uncovered+=Area2(polygon);}Need(area.Sign>0&&uncovered<=area&&donorOwners.Count>0,"No finite donor coverage.");
                    R covered=area-uncovered;
                    // Exact projected union area. Overlapping frame/glass triangles are subtracted
                    // from disjoint uncovered pieces, never counted multiple times.
                    Need(covered*10>=area*9,"Actual finite donor union covers less than90% of aperture.");
                    a.Donors=donorOwners.ToArray();a.Coverage=ToDouble(covered/area);a.Depth=depth;accepted.Add(a);
                }catch(E.ProofRejectedException){token.ThrowIfCancellationRequested();++rejected;}
                finally{total.Take(work.Used);}
            }
            if(withheld.Count>0)warnings.Add(withheld.Count+" donor candidates withheld by conservative assembly-affiliation, signed-layer or marginal-coverage policy. This is not a visibility certificate.");
            if(rejected>0)warnings.Add(rejected+" aperture candidates retained because donor coverage or a resource gate failed.");
            return accepted.GroupBy(a=>a.Domain).Select(g=>new Selection(authority,source,g.Key,g.ToList(),owners)).OrderByDescending(s=>s.ExpectedDonorTriangles).ThenBy(s=>s.DomainId).ToList();
        }
        static List<DonorCandidate> NearestCoherentLayer(List<DonorCandidate> candidates,Aperture aperture,List<Dg.WithheldDonor> withheld,E.WorkBudget work)
        {
            if(candidates.Count==0)return candidates;
            // Conservative layer policy: only the interval-connected normal-depth group nearest
            // the aperture plane can contribute. Disjoint front/back layers are ambiguous and
            // stay geometry. Interval connectivity is only a policy screen, not physical
            // connectivity, occlusion or visual equivalence.
            double Distance(DonorCandidate c)=>c.MinimumSigned<=0&&c.MaximumSigned>=0?0:Math.Min(Math.Abs(c.MinimumSigned),Math.Abs(c.MaximumSigned));
            var first=candidates.OrderBy(Distance).ThenBy(c=>c.Maximum).ThenBy(c=>c.Owner.Id).First();double low=first.MinimumSigned,high=first.MaximumSigned;var included=new HashSet<DonorCandidate>{first};
            bool changed=true;while(changed){changed=false;foreach(var c in candidates){work.Step();if(included.Contains(c)||c.MaximumSigned<low||c.MinimumSigned>high)continue;included.Add(c);low=Math.Min(low,c.MinimumSigned);high=Math.Max(high,c.MaximumSigned);changed=true;}}
            if(candidates.Any(c=>!included.Contains(c)&&Distance(c)<=Distance(first)+.0002)){
                foreach(var c in candidates)withheld.Add(new Dg.WithheldDonor(aperture.Domain.Id,aperture.Loop,c.Owner.Id,"Equally near disjoint signed-depth layers are ambiguous; complete aperture retained."));return new List<DonorCandidate>();}
            foreach(var c in candidates)if(!included.Contains(c))withheld.Add(new Dg.WithheldDonor(aperture.Domain.Id,aperture.Loop,c.Owner.Id,"Ambiguous disjoint signed-depth layer; no coverage credit or retirement."));
            return candidates.Where(included.Contains).OrderBy(c=>c.Owner.Id).ToList();
        }
        static bool CoherentOwnerDepth(S.Capture source,Aperture aperture,Owner owner,E.WorkBudget work)
        {
            var intervals=new List<(double low,double high)>();
            foreach(int face in owner.Faces){work.Step(3);double low=double.PositiveInfinity,high=double.NegativeInfinity;for(int k=0;k<3;++k){double d=Dot(new V(source.Position(source.Vertex(face*3+k)))-aperture.Origin,aperture.Normal);low=Math.Min(low,d);high=Math.Max(high,d);}intervals.Add((low,high));}
            work.Step(owner.Faces.Length*(1+(int)Math.Ceiling(Math.Log(Math.Max(1,owner.Faces.Length),2))));intervals.Sort((a,b)=>a.low.CompareTo(b.low));double end=intervals[0].high;
            for(int i=1;i<intervals.Count;++i){work.Step();if(intervals[i].low>end)return false;end=Math.Max(end,intervals[i].high);}return true;
        }
        static bool SameAssembly(StructureProxySourceNode[] nodes,int wallNode,int donorNode,E.WorkBudget work)
        {
            // Captured parent identity is a conservative affiliation gate, not semantic certainty.
            // Without this evidence, unrelated foreground/recessed layers are retained even if
            // their projections overlap. No hierarchy strings or mesh names are consulted.
            if(nodes==null||!ValidTreePath(nodes,wallNode,work)||!ValidTreePath(nodes,donorNode,work))return false;
            int assembly=nodes[wallNode].ParentId>=0?nodes[wallNode].ParentId:wallNode;
            if((uint)assembly>=(uint)nodes.Length)return false;
            for(int depth=0;depth<2;++depth){donorNode=nodes[donorNode].ParentId;if(donorNode==assembly)return true;if((uint)donorNode>=(uint)nodes.Length)return false;}
            return false;
        }
        static bool ValidTreePath(StructureProxySourceNode[] nodes,int node,E.WorkBudget work)
        {for(int depth=0;depth<128;++depth){work.Step();if((uint)node>=(uint)nodes.Length)return false;node=nodes[node].ParentId;if(node==-1)return true;}return false;}
        static Dictionary<int,Owner> BuildOwners(S.Capture source,CancellationToken token)
        {
            var groups=new Dictionary<int,List<int>>();for(int f=0;f<source.FaceCount;++f){if((f&1023)==0)token.ThrowIfCancellationRequested();int owner=source.Owner(f);if(!groups.TryGetValue(owner,out var list))groups.Add(owner,list=new List<int>());list.Add(f);}
            var result=new Dictionary<int,Owner>();foreach(var pair in groups){token.ThrowIfCancellationRequested();var vertices=new HashSet<int>();foreach(int f in pair.Value)for(int k=0;k<3;++k)vertices.Add(source.Vertex(f*3+k));var points=vertices.Select(v=>new V(source.Position(v))).ToArray();result.Add(pair.Key,new Owner{Id=pair.Key,Faces=pair.Value.ToArray(),Vertices=vertices.ToArray(),Min=new V(points.Min(p=>p.X),points.Min(p=>p.Y),points.Min(p=>p.Z)),Max=new V(points.Max(p=>p.X),points.Max(p=>p.Y),points.Max(p=>p.Z))});}return result;
        }
        static Aperture Measure(Dg.DomainWork domain,int loop)
        {
            int[] local=domain.Reduction.BoundaryLoops[loop];if(local.Length<3||local.Length>64)return null;var points=local.Select(i=>new V(domain.Compact.Input.Positions[i])).ToArray();
            var a=new Aperture{Domain=domain,Loop=loop,Drop=domain.Reduction.ProjectionDrop,Vertices=local.Select(i=>domain.Compact.OriginalVertices[i]).ToArray()};
            a.Origin=points.Aggregate(new V(0,0,0),(x,y)=>x+y)*(1.0/points.Length);V normal=new V(0,0,0);double longest=0;V axis=default;
            for(int i=0;i<points.Length;++i){var p=points[i]-a.Origin;var q=points[(i+1)%points.Length]-a.Origin;normal+=Cross(p,q);V edge=q-p;double length=Dot(edge,edge);if(length>longest){longest=length;axis=edge;}}
            if(Dot(normal,normal)==0||longest==0)return null;a.Normal=Unit(normal);a.U=Unit(axis);a.VAxis=Unit(Cross(a.Normal,a.U));
            Q[] projected=points.Select(p=>new Q(Dot(p-a.Origin,a.U),Dot(p-a.Origin,a.VAxis))).ToArray();
            if(!PhysicalShape(projected,out double shortSpan,out double longSpan,out double area))return null;
            a.Short=shortSpan;a.Long=longSpan;a.Area=area;a.MinU=projected.Min(p=>p.X);a.MaxU=projected.Max(p=>p.X);a.MinV=projected.Min(p=>p.Y);a.MaxV=projected.Max(p=>p.Y);
            a.Min=new V(points.Min(p=>p.X),points.Min(p=>p.Y),points.Min(p=>p.Z));a.Max=new V(points.Max(p=>p.X),points.Max(p=>p.Y),points.Max(p=>p.Z));a.Polygon=local.Select(i=>Project(domain.Compact.Input.Positions[i],a.Drop)).ToList();if(SignedArea2(a.Polygon).Sign<0)a.Polygon.Reverse();
            for(int i=0;i<a.Polygon.Count;++i)if(Orient(a.Polygon[i],a.Polygon[(i+1)%a.Polygon.Count],a.Polygon[(i+2)%a.Polygon.Count]).Sign<0)return null;
            return a;
        }
        internal static bool MeasurePhysical(Vector3[] points,out double shortSpan,out double longSpan,out double area)
        {
            shortSpan=longSpan=area=0;if(points==null||points.Length<3||points.Length>64)return false;V origin=new V(points[0]),normal=default,axis=default;double longest=0;
            for(int i=0;i<points.Length;++i){V a=new V(points[i])-origin,b=new V(points[(i+1)%points.Length])-origin;normal+=Cross(a,b);V edge=b-a;double length=Dot(edge,edge);if(length>longest){longest=length;axis=edge;}}
            if(Dot(normal,normal)==0||longest==0)return false;V u=Unit(axis),v=Unit(Cross(Unit(normal),u));return PhysicalShape(points.Select(p=>new Q(Dot(new V(p)-origin,u),Dot(new V(p)-origin,v))).ToArray(),out shortSpan,out longSpan,out area);
        }
        static bool PhysicalShape(Q[] points,out double shortSpan,out double longSpan,out double area)
        {
            shortSpan=longSpan=0;area=0;for(int i=0;i<points.Length;++i)area+=points[i].X*points[(i+1)%points.Length].Y-points[i].Y*points[(i+1)%points.Length].X;area=Math.Abs(area)*.5;
            double best=double.PositiveInfinity;
            for(int i=0;i<points.Length;++i){double dx=points[(i+1)%points.Length].X-points[i].X,dy=points[(i+1)%points.Length].Y-points[i].Y,len=Math.Sqrt(dx*dx+dy*dy);if(len==0)continue;dx/=len;dy/=len;double minX=double.PositiveInfinity,minY=double.PositiveInfinity,maxX=double.NegativeInfinity,maxY=double.NegativeInfinity;
                foreach(var p in points){double x=p.X*dx+p.Y*dy,y=-p.X*dy+p.Y*dx;minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);}double xspan=maxX-minX,yspan=maxY-minY,bbox=xspan*yspan;if(bbox<best){best=bbox;shortSpan=Math.Min(xspan,yspan);longSpan=Math.Max(xspan,yspan);}}
            return !double.IsNaN(best)&&!double.IsInfinity(best)&&best>0&&area/best>=.97&&shortSpan>=.4&&shortSpan<=3.2&&longSpan>=.8&&longSpan<=3.2&&area<=6;
        }
        static bool SameFamily(Aperture a,Aperture b)
        {
            if(a.Domain.Owner!=b.Domain.Owner||a.Domain.Material!=b.Domain.Material||Math.Abs(Dot(a.Normal,b.Normal))<.99999||Math.Abs(a.Short/b.Short-1)>=.03||Math.Abs(a.Long/b.Long-1)>=.03)return false;
            var delta=a.Origin-b.Origin;double planeDistance=Math.Abs(Dot(delta,a.Normal));double inPlane=Dot(delta,delta)-planeDistance*planeDistance;
            return inPlane>a.Short*a.Short*.25;
        }
        static bool BroadOverlap(Aperture a,Owner owner)
        {
            double px=Math.Abs(a.Normal.X)*.65+Math.Abs(a.U.X)*(a.MaxU-a.MinU)*.175+Math.Abs(a.VAxis.X)*(a.MaxV-a.MinV)*.175;
            double py=Math.Abs(a.Normal.Y)*.65+Math.Abs(a.U.Y)*(a.MaxU-a.MinU)*.175+Math.Abs(a.VAxis.Y)*(a.MaxV-a.MinV)*.175;
            double pz=Math.Abs(a.Normal.Z)*.65+Math.Abs(a.U.Z)*(a.MaxU-a.MinU)*.175+Math.Abs(a.VAxis.Z)*(a.MaxV-a.MinV)*.175;
            return owner.Max.X>=a.Min.X-px&&owner.Min.X<=a.Max.X+px&&owner.Max.Y>=a.Min.Y-py&&owner.Min.Y<=a.Max.Y+py&&owner.Max.Z>=a.Min.Z-pz&&owner.Min.Z<=a.Max.Z+pz;
        }
        static bool FitsPrism(S.Capture source,Aperture a,Owner owner,E.WorkBudget work,out double maximum,out double minimumSigned,out double maximumSigned)
        {
            minimumSigned=double.PositiveInfinity;maximumSigned=double.NegativeInfinity;maximum=0;double minU=double.PositiveInfinity,maxU=double.NegativeInfinity,minV=double.PositiveInfinity,maxV=double.NegativeInfinity;
            foreach(int vertex in owner.Vertices){work.Step();V d=new V(source.Position(vertex))-a.Origin;double signedDepth=Dot(d,a.Normal);minimumSigned=Math.Min(minimumSigned,signedDepth);maximumSigned=Math.Max(maximumSigned,signedDepth);double depth=Math.Abs(signedDepth);maximum=Math.Max(maximum,depth);if(depth>.65)return false;double u=Dot(d,a.U),v=Dot(d,a.VAxis);minU=Math.Min(minU,u);maxU=Math.Max(maxU,u);minV=Math.Min(minV,v);maxV=Math.Max(maxV,v);}
            if(maxU<a.MinU||minU>a.MaxU||maxV<a.MinV||minV>a.MaxV||maxU-minU>(a.MaxU-a.MinU)*1.35||maxV-minV>(a.MaxV-a.MinV)*1.35)return false;
            double boxArea=(maxU-minU)*(maxV-minV),overlap=Math.Max(0,Math.Min(maxU,a.MaxU)-Math.Max(minU,a.MinU))*Math.Max(0,Math.Min(maxV,a.MaxV)-Math.Max(minV,a.MinV));
            return boxArea>0&&overlap/boxArea>=.65;
        }
        static List<P> Half(List<P> polygon,P a,P b,bool inside,E.WorkBudget work)
        {
            var output=new List<P>();if(polygon.Count==0)return output;P x=polygon[polygon.Count-1];R dx=Orient(a,b,x);bool xin=inside?dx.Sign>=0:dx.Sign<=0;
            foreach(var y in polygon){work.Step();R dy=Orient(a,b,y);bool yin=inside?dy.Sign>=0:dy.Sign<=0;if(xin!=yin)output.Add(x+(y-x)*(dx/(dx-dy)));if(yin)output.Add(y);x=y;dx=dy;xin=yin;}return output;
        }
        static List<P> Clip(List<P> source,List<P> triangle,E.WorkBudget work)
        {var p=new List<P>(source);for(int i=0;i<3&&p.Count>0;++i)p=Half(p,triangle[i],triangle[(i+1)%3],true,work);return p;}
        static void Subtract(List<P> source,List<P> triangle,List<List<P>> output,E.WorkBudget work)
        {
            if(Area2(Clip(source,triangle,work)).IsZero){output.Add(source);return;}
            var remaining=source;for(int i=0;i<3&&remaining.Count>0;++i){var outside=Half(remaining,triangle[i],triangle[(i+1)%3],false,work);if(!Area2(outside).IsZero)output.Add(outside);remaining=Half(remaining,triangle[i],triangle[(i+1)%3],true,work);}
        }
        static P Project(Vector3 p,int drop)=>drop==0?new P(R.FromFloat(p.y),R.FromFloat(p.z)):drop==1?new P(R.FromFloat(p.x),R.FromFloat(p.z)):new P(R.FromFloat(p.x),R.FromFloat(p.y));
        static R Orient(P a,P b,P c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static R SignedArea2(List<P> p){R area=0;for(int i=0;i<p.Count;++i){P a=p[i],b=p[(i+1)%p.Count];area+=a.X*b.Y-a.Y*b.X;}return area;}
        static R Area2(List<P> p){R area=SignedArea2(p);return area.Sign<0?-area:area;}
        static double ToDouble(R r){double value=(double)r.Numerator/(double)r.Denominator;return double.IsNaN(value)?Math.Exp(System.Numerics.BigInteger.Log(r.Numerator)-System.Numerics.BigInteger.Log(r.Denominator)):value;}
        static V Cross(V a,V b)=>new V(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        static double Dot(V a,V b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        static V Unit(V a)=>a*(1/Math.Sqrt(Dot(a,a)));
        static void Need(bool ok,string reason){if(!ok)throw new E.ProofRejectedException(reason);}
    }
}
