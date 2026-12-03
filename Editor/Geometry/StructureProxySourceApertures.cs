using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Budget = SashaRX.UnityMeshLab.StructureProxyExactGeometry.WorkBudget;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyApertureGuard
    {
        /// <summary>Source-owned U-strip boundary chains. Only their measured endpoints close
        /// the proposed mouth. The selected source patch must have precisely this one boundary.</summary>
        internal sealed class SourceMouth
        {
            internal readonly int[] BoundaryA, BoundaryB, SourceTriangleIndices;
            internal SourceMouth(int[] boundaryA,int[] boundaryB,int[] sourceTriangleIndices)
            {
                BoundaryA=boundaryA==null?null:(int[])boundaryA.Clone();
                BoundaryB=boundaryB==null?null:(int[])boundaryB.Clone();
                SourceTriangleIndices=sourceTriangleIndices==null?null:(int[])sourceTriangleIndices.Clone();
            }
        }
        internal sealed class SourceApertureResult
        {
            internal bool Passed;
            internal string Reason;
            internal int Work, ClosedHoleCount, ValidatedMouthCount, ProtectedSectionCells;
            internal int ChartIndex=-1, MouthIndex=-1, CandidateTriangleIndex=-1;
            internal Q WitnessU,WitnessV;
            internal int BoundarySourceTriangleIndex=-1, BoundarySourceVertexIndexA=-1, BoundarySourceVertexIndexB=-1;
            internal Q BoundaryAU,BoundaryAV,BoundaryBU,BoundaryBV;
        }
        readonly struct V3 : IEquatable<V3>
        {
            internal readonly Q X,Y,Z;
            internal V3(Q x,Q y,Q z){X=x;Y=y;Z=z;}
            internal V3(Vector3 v):this(Q.FromFloat(v.x),Q.FromFloat(v.y),Q.FromFloat(v.z)){}
            public static V3 operator +(V3 a,V3 b)=>new V3(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
            public static V3 operator -(V3 a,V3 b)=>new V3(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            public static V3 operator *(V3 a,Q b)=>new V3(a.X*b,a.Y*b,a.Z*b);
            internal bool Zero=>X.IsZero&&Y.IsZero&&Z.IsZero;
            public bool Equals(V3 other)=>X==other.X&&Y==other.Y&&Z==other.Z;
            public override bool Equals(object value)=>value is V3 other&&Equals(other);
            public override int GetHashCode()=>unchecked((X.GetHashCode()*397^Y.GetHashCode())*397^Z.GetHashCode());
        }
        sealed class MouthPlane
        {
            internal V3 Origin,Normal;
            internal int Drop;
            internal List<P> Polygon;
            internal P Project(V3 v)=>Drop==0?new P(v.Y,v.Z):Drop==1?new P(v.X,v.Z):new P(v.X,v.Y);
        }
        sealed class SectionDomain
        {
            internal Triangle[] Source;
            internal List<List<P>> Cells;
        }
        static V3 Cross3(V3 a,V3 b)=>new V3(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        static Q Dot3(V3 a,V3 b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        static long EdgeKey(int a,int b)=>((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);
        static bool SharePositiveEdge(P a,P b,P c,P d,Budget work)
        {
            work.Step();if(!Cross(a,b,c).IsZero||!Cross(a,b,d).IsZero)return false;
            return a.X!=b.X?Max(Min(a.X,b.X),Min(c.X,d.X))<Min(Max(a.X,b.X),Max(c.X,d.X)):
                Max(Min(a.Y,b.Y),Min(c.Y,d.Y))<Min(Max(a.Y,b.Y),Max(c.Y,d.Y));
        }
        static bool Touches(List<P> a,List<P> b,Budget work)
        {
            for(int i=0;i<a.Count;i++)for(int j=0;j<b.Count;j++)
                if(SharePositiveEdge(a[i],a[(i+1)%a.Count],b[j],b[(j+1)%b.Count],work))return true;
            return false;
        }
        static bool FreeAdjacency(List<P> a,List<P> b,List<Triangle> barriers,Budget work)
        {
            for(int i=0;i<a.Count;i++)for(int j=0;j<b.Count;j++) {
                P p=a[i],q=a[(i+1)%a.Count],r=b[j],s=b[(j+1)%b.Count];
                if(!SharePositiveEdge(p,q,r,s,work))continue;
                var ends=new List<P>();foreach(var point in new[]{p,q,r,s})if(OnSegment(point,p,q)&&OnSegment(point,r,s))ends.Add(point);
                Extremes(ends,out var low,out var high);
                // A positive-length free subinterval joins the two open complement cells.
                if(!CoveredDegenerate(new[]{low,high,low},barriers.ToArray(),work,out _))return true;
            }
            return false;
        }
        static List<List<P>> EnclosedCells(Triangle[] source,Budget work,out int holeCount)
        {
            var positive=new List<Triangle>();var points=new List<P>();
            foreach(var triangle in source){points.AddRange(triangle.Raw);if(triangle.Polygon.Count>0)positive.Add(triangle);}
            if(positive.Count==0)throw new Rejected("Source aperture chart has no two-dimensional source domain.");
            var solid=positive.ToArray();var barriers=new List<Triangle>();
            foreach(var triangle in source)if(triangle.Polygon.Count==0&&!CoveredDegenerate(triangle.Raw,solid,work,out _)) {
                Extremes(triangle.Raw,out var a,out var b);if(a.Same(b))continue;
                bool duplicate=false;foreach(var previous in barriers){work.Step();Extremes(previous.Raw,out var p,out var q);if(a.Same(p)&&b.Same(q)){duplicate=true;break;}}
                if(!duplicate)barriers.Add(triangle);
            }
            var box=new Bounds(points);Q padding=Max(box.X1-box.X0,box.Y1-box.Y0)+1;
            var outer=new List<P>{new P(box.X0-padding,box.Y0-padding),new P(box.X1+padding,box.Y0-padding),
                new P(box.X1+padding,box.Y1+padding),new P(box.X0-padding,box.Y1+padding)};
            var cells=new List<List<P>>{outer};
            foreach(var triangle in solid){var next=new List<List<P>>();foreach(var cell in cells)Subtract(cell,triangle,next,work);cells=next;
                if(cells.Count>MaximumCells)throw new Rejected("Exact aperture cell budget exhausted.");}
            // Edge-on source triangles are finite barriers, not filled area. Partition at their
            // supporting lines, then join only across subintervals not covered by the barriers.
            foreach(var barrier in barriers){Extremes(barrier.Raw,out var a,out var b);var next=new List<List<P>>();
                foreach(var cell in cells){work.Step();var mask=new Triangle{Polygon=cell,Raw=Array.Empty<P>(),Box=new Bounds(cell)};
                    if(!SegmentCoverage(a,b,mask,work,out var span)||span.Low==span.High){next.Add(cell);continue;}
                    var left=Clip(cell,a,b,1,work);var right=Clip(cell,a,b,-1,work);
                    if(left.Count>0)next.Add(left);if(right.Count>0)next.Add(right);
                    if(next.Count>MaximumCells)throw new Rejected("Exact aperture barrier cell budget exhausted.");}
                cells=next;
            }
            var roots=new int[cells.Count];var bounds=new Bounds[cells.Count];
            for(int i=0;i<cells.Count;i++){roots[i]=i;bounds[i]=new Bounds(cells[i]);}
            int Root(int i){while(roots[i]!=i){roots[i]=roots[roots[i]];i=roots[i];}return i;}
            for(int i=0;i<cells.Count;i++)for(int j=0;j<i;j++){
                work.Step();var a=bounds[i];var b=bounds[j];
                if(a.X0>b.X1||b.X0>a.X1||a.Y0>b.Y1||b.Y0>a.Y1)continue;
                if(FreeAdjacency(cells[i],cells[j],barriers,work))roots[Root(i)]=Root(j);
            }
            var exterior=new HashSet<int>();var all=new HashSet<int>();
            for(int i=0;i<cells.Count;i++){int root=Root(i);all.Add(root);if(Touches(cells[i],outer,work))exterior.Add(root);}
            holeCount=all.Count-exterior.Count;var result=new List<List<P>>();
            for(int i=0;i<cells.Count;i++)if(!exterior.Contains(Root(i)))result.Add(cells[i]);
            return result;
        }
        static void BoundaryWitness(Triangle[] source,IReadOnlyList<int> indices,P witness,SourceApertureResult result,Budget work)
        {
            Q best=0;bool found=false;
            for(int f=0;f<source.Length;f++)for(int i=0;i<source[f].Polygon.Count;i++) {
                work.Step();var a=source[f].Polygon[i];var b=source[f].Polygon[(i+1)%source[f].Polygon.Count];
                if(Cross(a,b,witness).Sign>=0)continue;
                Q dx=b.X-a.X,dy=b.Y-a.Y,length=dx*dx+dy*dy;
                if(length.IsZero)continue;
                Q t=Max(Q.Zero,Min(Q.One,((witness.X-a.X)*dx+(witness.Y-a.Y)*dy)/length));
                var p=Mix(a,b,t);Q distance=(p.X-witness.X)*(p.X-witness.X)+(p.Y-witness.Y)*(p.Y-witness.Y);
                if(found&&distance>=best)continue;found=true;best=distance;
                result.BoundarySourceTriangleIndex=f;result.BoundaryAU=a.X;result.BoundaryAV=a.Y;result.BoundaryBU=b.X;result.BoundaryBV=b.Y;
                for(int k=0;k<3;k++){if(source[f].Raw[k].Same(a))result.BoundarySourceVertexIndexA=indices[f*3+k];if(source[f].Raw[k].Same(b))result.BoundarySourceVertexIndexB=indices[f*3+k];}
            }
        }
        static bool IntrudesMask(Triangle candidate,List<P> mask,Triangle[] source,Budget work,out P witness)
        {
            witness=default;
            if(candidate.Polygon.Count>0){
                if(!candidate.Box.InteriorOverlaps(new Bounds(mask)))return false;
                var clipped=candidate.Polygon;
                for(int i=0;i<mask.Count&&clipped.Count>0;i++)clipped=Clip(clipped,mask[i],mask[(i+1)%mask.Count],1,work);
                if(clipped.Count==0)return false;
                Q x=0,y=0;foreach(var p in clipped){x+=p.X;y+=p.Y;}witness=new P(x/clipped.Count,y/clipped.Count);return true;
            }
            Extremes(candidate.Raw,out var a,out var b);
            var face=new Triangle{Polygon=mask,Raw=Array.Empty<P>(),Box=new Bounds(mask)};
            if(a.Same(b)){
                if(!Contains(a,face,work))return false;
                foreach(var triangle in source)if(Contains(a,triangle,work))return false;
                witness=a;return true;
            }
            if(!SegmentCoverage(a,b,face,work,out var interval))return false;
            var p0=Mix(a,b,interval.Low);var p1=Mix(a,b,interval.High);
            return !CoveredDegenerate(new[]{p0,p1,p0},source,work,out witness);
        }
        static MouthPlane ValidateMouth(SourceMouth descriptor,V3[] positions,IReadOnlyList<int> indices,Budget work)
        {
            if(descriptor==null||descriptor.BoundaryA==null||descriptor.BoundaryB==null||descriptor.SourceTriangleIndices==null||
                descriptor.BoundaryA.Length<2||descriptor.BoundaryB.Length<2||descriptor.BoundaryA.Length>256||descriptor.BoundaryB.Length>256||
                descriptor.SourceTriangleIndices.Length==0||descriptor.SourceTriangleIndices.Length>MaximumTriangles)
                throw new Rejected("Invalid source mouth authority.");
            var canonical=new Dictionary<V3,int>();var ids=new int[positions.Length];
            for(int i=0;i<positions.Length;i++){work.Step();if(!canonical.TryGetValue(positions[i],out int id)){id=canonical.Count;canonical.Add(positions[i],id);}ids[i]=id;}
            int[] Chain(int[] chain){var result=new int[chain.Length];for(int i=0;i<chain.Length;i++){work.Step();
                    if(chain[i]<0||chain[i]>=positions.Length)throw new Rejected("Invalid source mouth chain vertex.");result[i]=ids[chain[i]];}return result;}
            int[] a=Chain(descriptor.BoundaryA),b=Chain(descriptor.BoundaryB);
            var chainVertices=new HashSet<int>();foreach(int id in a)if(!chainVertices.Add(id))throw new Rejected("Ambiguous source mouth boundary.");
            foreach(int id in b)if(!chainVertices.Add(id))throw new Rejected("Ambiguous source mouth boundary.");
            var expected=new HashSet<long>();for(int i=1;i<a.Length;i++)expected.Add(EdgeKey(a[i-1],a[i]));
            for(int i=1;i<b.Length;i++)expected.Add(EdgeKey(b[i-1],b[i]));expected.Add(EdgeKey(a[0],b[0]));expected.Add(EdgeKey(a[a.Length-1],b[b.Length-1]));
            var edges=new Dictionary<long,List<int>>();var selected=new HashSet<int>();
            foreach(int face in descriptor.SourceTriangleIndices){work.Step();if(face<0||face>=indices.Count/3||!selected.Add(face))throw new Rejected("Invalid source mouth patch triangle.");
                int x=indices[3*face],y=indices[3*face+1],z=indices[3*face+2];
                if(Cross3(positions[y]-positions[x],positions[z]-positions[x]).Zero)throw new Rejected("Degenerate source mouth patch.");
                var tri=new[]{ids[x],ids[y],ids[z]};for(int j=0;j<3;j++){long edge=EdgeKey(tri[j],tri[(j+1)%3]);if(!edges.TryGetValue(edge,out var adjacent)){adjacent=new List<int>();edges.Add(edge,adjacent);}adjacent.Add(face);if(adjacent.Count>2)throw new Rejected("Nonmanifold source mouth patch.");}}
            var actual=new HashSet<long>();foreach(var edge in edges)if(edge.Value.Count==1)actual.Add(edge.Key);
            if(!actual.SetEquals(expected))throw new Rejected("Source mouth chains do not describe the complete patch boundary.");
            var neighbors=new Dictionary<int,List<int>>();foreach(int face in selected)neighbors.Add(face,new List<int>());
            foreach(var edge in edges)if(edge.Value.Count==2){neighbors[edge.Value[0]].Add(edge.Value[1]);neighbors[edge.Value[1]].Add(edge.Value[0]);}
            var visited=new HashSet<int>();var pending=new Stack<int>();pending.Push(descriptor.SourceTriangleIndices[0]);
            while(pending.Count>0){work.Step();int face=pending.Pop();if(!visited.Add(face))continue;foreach(int next in neighbors[face])pending.Push(next);}
            if(visited.Count!=selected.Count)throw new Rejected("Disconnected source mouth patch.");
            var endpoints=new[]{positions[descriptor.BoundaryA[0]],positions[descriptor.BoundaryA[descriptor.BoundaryA.Length-1]],
                positions[descriptor.BoundaryB[descriptor.BoundaryB.Length-1]],positions[descriptor.BoundaryB[0]]};
            var n=Cross3(endpoints[1]-endpoints[0],endpoints[2]-endpoints[0]);
            if(n.Zero||!Dot3(n,endpoints[3]-endpoints[0]).IsZero)throw new Rejected("Nonplanar source mouth endpoint closure.");
            var plane=new MouthPlane{Origin=endpoints[0],Normal=n,Drop=!n.X.IsZero?0:!n.Y.IsZero?1:2};
            var polygon=new List<P>();foreach(var point in endpoints)polygon.Add(plane.Project(point));
            Q orientation=Area2(polygon);if(orientation.IsZero)throw new Rejected("Degenerate source mouth closure.");if(orientation.Sign<0)polygon.Reverse();
            for(int i=0;i<4;i++)if(Cross(polygon[i],polygon[(i+1)%4],polygon[(i+2)%4]).Sign<=0)throw new Rejected("Nonconvex or ambiguous source mouth closure.");
            plane.Polygon=polygon;return plane;
        }
        static bool SectionIntrudes(V3[] triangle,MouthPlane plane,Budget work,out P witness)
        {
            var hits=new List<V3>();var distances=new Q[3];for(int i=0;i<3;i++)distances[i]=Dot3(plane.Normal,triangle[i]-plane.Origin);
            void Add(V3 p){foreach(var existing in hits)if(existing.Equals(p))return;hits.Add(p);}
            for(int i=0;i<3;i++){work.Step();int next=(i+1)%3;if(distances[i].IsZero)Add(triangle[i]);
                if(distances[i].Sign*distances[next].Sign<0)Add(triangle[i]+(triangle[next]-triangle[i])*(distances[i]/(distances[i]-distances[next])));}
            witness=default;if(hits.Count==0)return false;
            var projected=new List<P>();foreach(var point in hits)projected.Add(plane.Project(point));
            if(hits.Count>=3){var polygon=Clean(projected,work);for(int i=0;i<plane.Polygon.Count&&polygon.Count>0;i++)polygon=Clip(polygon,plane.Polygon[i],plane.Polygon[(i+1)%plane.Polygon.Count],1,work);
                if(polygon.Count>0){Q x=0,y=0;foreach(var point in polygon){x+=point.X;y+=point.Y;}witness=new P(x/polygon.Count,y/polygon.Count);return true;}}
            Extremes(projected,out var a,out var b);
            if(a.Same(b))witness=a;
            else {var mask=new Triangle{Polygon=plane.Polygon,Raw=Array.Empty<P>(),Box=new Bounds(plane.Polygon)};
                if(!SegmentCoverage(a,b,mask,work,out var interval))return false;witness=Mix(a,b,(interval.Low+interval.High)/2);}
            for(int i=0;i<plane.Polygon.Count;i++)if(Cross(plane.Polygon[i],plane.Polygon[(i+1)%plane.Polygon.Count],witness).Sign<=0)return false;
            return true;
        }
        static V3[] Face(V3[] positions,IReadOnlyList<int> indices,int face)=>new[]{positions[indices[face*3]],positions[indices[face*3+1]],positions[indices[face*3+2]]};
        static Triangle SectionTriangle(V3[] triangle,MouthPlane plane,Budget work)
        {
            var points=new List<V3>();var distances=new Q[3];for(int i=0;i<3;i++)distances[i]=Dot3(plane.Normal,triangle[i]-plane.Origin);
            void Add(V3 p){foreach(var existing in points)if(existing.Equals(p))return;points.Add(p);}
            for(int i=0;i<3;i++){work.Step();int next=(i+1)%3;if(distances[i].IsZero)Add(triangle[i]);
                if(distances[i].Sign*distances[next].Sign<0)Add(triangle[i]+(triangle[next]-triangle[i])*(distances[i]/(distances[i]-distances[next])));}
            if(points.Count==0)return null;
            var raw=new P[3];for(int i=0;i<3;i++)raw[i]=plane.Project(points[i<points.Count?i:0]);
            return new Triangle{Raw=raw,Polygon=Clean(new List<P>(raw),work),Box=new Bounds(raw)};
        }
        static SectionDomain RefineSourceSection(V3[] source,IReadOnlyList<int> indices,MouthPlane plane,Budget work)
        {
            var sections=new List<Triangle>();var cells=new List<List<P>>{plane.Polygon};
            for(int f=0;f<indices.Count/3;f++){work.Step();var section=SectionTriangle(Face(source,indices,f),plane,work);if(section!=null)sections.Add(section);}
            foreach(var section in sections)if(section.Polygon.Count>0){
                var next=new List<List<P>>();foreach(var cell in cells)Subtract(cell,section,next,work);cells=next;
                if(cells.Count>MaximumCells)throw new Rejected("Source section cell budget exhausted.");
            }
            if(cells.Count==0)throw new Rejected("Source mouth envelope is fully occupied; no protected opening is established.");
            foreach(var section in sections)if(section.Polygon.Count==0){
                Extremes(section.Raw,out var a,out var b);if(a.Same(b))continue;var next=new List<List<P>>();
                foreach(var cell in cells){work.Step();var mask=new Triangle{Polygon=cell,Raw=Array.Empty<P>(),Box=new Bounds(cell)};
                    if(!SegmentCoverage(a,b,mask,work,out var span)||span.Low==span.High){next.Add(cell);continue;}
                    var left=Clip(cell,a,b,1,work);var right=Clip(cell,a,b,-1,work);
                    if(left.Count>0)next.Add(left);if(right.Count>0)next.Add(right);
                    if(next.Count>MaximumCells)throw new Rejected("Source section barrier cell budget exhausted.");
                }
                cells=next;
            }
            return new SectionDomain{Source=sections.ToArray(),Cells=cells};
        }

        /// <summary>Protects exactly the closed holes derived from supplied source charts, plus
        /// validated source-owned planar mouths. Exterior silhouette changes alone are allowed.
        /// It does not certify unspecified mouths, arbitrary interior volumes or every 3D view.
        /// Missing/ambiguous source authority, nonplanarity and exhausted work fail closed.</summary>
        internal static SourceApertureResult CertifySourceApertures(IReadOnlyList<Vector3> sourcePositions,IReadOnlyList<int> sourceIndices,
            IReadOnlyList<Vector3> candidatePositions,IReadOnlyList<int> candidateIndices,IReadOnlyList<Chart> charts,
            IReadOnlyList<SourceMouth> mouths,int maxWork=2000000,CancellationToken token=default)
            =>CertifySourceAuthority(sourcePositions,sourceIndices,candidatePositions,candidateIndices,charts,mouths,false,maxWork,token);

        static SourceApertureResult CertifySourceAuthority(IReadOnlyList<Vector3> sourcePositions,IReadOnlyList<int> sourceIndices,
            IReadOnlyList<Vector3> candidatePositions,IReadOnlyList<int> candidateIndices,IReadOnlyList<Chart> charts,
            IReadOnlyList<SourceMouth> mouths,bool refineSections,int maxWork,CancellationToken token)
        {
            var result=new SourceApertureResult();Budget work=null;
            try {
                work=new Budget(maxWork,token);work.Step();Validate(sourcePositions,sourceIndices,"source",work);Validate(candidatePositions,candidateIndices,"candidate",work);
                if(sourceIndices.Count==0||charts==null||charts.Count==0||charts.Count>MaximumCharts||mouths==null||mouths.Count>32)
                    throw new Rejected("Missing or unsupported source aperture authority.");
                var source3=new V3[sourcePositions.Count];var candidate3=new V3[candidatePositions.Count];
                for(int i=0;i<source3.Length;i++){work.Step();source3[i]=new V3(sourcePositions[i]);}
                for(int i=0;i<candidate3.Length;i++){work.Step();candidate3[i]=new V3(candidatePositions[i]);}
                // Validate mouth authority before accepting any projected-hole result.
                var planes=new List<MouthPlane>();var sections=new List<SectionDomain>();
                for(int m=0;m<mouths.Count;m++){result.MouthIndex=m;var plane=ValidateMouth(mouths[m],source3,sourceIndices,work);
                    if(refineSections){var section=RefineSourceSection(source3,sourceIndices,plane,work);sections.Add(section);result.ProtectedSectionCells+=section.Cells.Count;}
                    else for(int f=0;f<sourceIndices.Count/3;f++)if(SectionIntrudes(Face(source3,sourceIndices,f),plane,work,out _))
                            throw new Rejected("Measured source mouth endpoint closure is not empty in the source.");
                    planes.Add(plane);result.ValidatedMouthCount++;}
                for(int m=0;m<planes.Count;m++){result.MouthIndex=m;
                    for(int f=0;f<candidateIndices.Count/3;f++){
                        P witness=default;bool intrusion=false;var triangle=Face(candidate3,candidateIndices,f);
                        if(refineSections){var candidateSection=SectionTriangle(triangle,planes[m],work);
                            if(candidateSection!=null)foreach(var cell in sections[m].Cells)if(IntrudesMask(candidateSection,cell,sections[m].Source,work,out witness)){intrusion=true;break;}}
                        else intrusion=SectionIntrudes(triangle,planes[m],work,out witness);
                        if(intrusion){result.CandidateTriangleIndex=f;result.WitnessU=witness.X;result.WitnessV=witness.Y;
                            throw new Rejected(refineSections?"Candidate geometry intersects a protected source-clear section cell.":"Candidate geometry intersects protected source mouth interior.");}
                    }}
                result.MouthIndex=-1;
                for(int c=0;c<charts.Count;c++){work.Step();result.ChartIndex=c;if(!charts[c].Valid)throw new Rejected("Singular source aperture chart.");
                    var source=Project(sourcePositions,sourceIndices,charts[c],work);var candidate=Project(candidatePositions,candidateIndices,charts[c],work);
                    var holes=EnclosedCells(source,work,out int count);result.ClosedHoleCount+=count;
                    for(int f=0;f<candidate.Length;f++)foreach(var cell in holes){work.Step();if(!IntrudesMask(candidate[f],cell,source,work,out var witness))continue;
                        result.CandidateTriangleIndex=f;result.WitnessU=witness.X;result.WitnessV=witness.Y;BoundaryWitness(source,sourceIndices,witness,result,work);throw new Rejected("Candidate projection intersects protected source aperture interior.");}}
                result.Passed=true;result.Reason=refineSections?"Specified source-derived closed apertures and all source-clear cells of the validated planar sections are preserved.":
                    "Specified source-derived closed apertures and validated planar mouths are preserved.";
            }catch(Rejected rejection){result.Reason=rejection.Message;}
            result.Work=work?.Used??0;return result;
        }
        /// <summary>Section-based authority: refine each validated source endpoint envelope by
        /// the exact intersection of ALL supplied source triangles with its plane. Coplanar
        /// occupied area is removed; finite intersection segments partition the remaining cells.
        /// Every source-clear cell is protected, without area filtering or component selection.
        /// Fully occupied envelopes reject. This does not certify arbitrary interior volumes.</summary>
        internal static SourceApertureResult CertifySourceSections(IReadOnlyList<Vector3> sourcePositions,IReadOnlyList<int> sourceIndices,
            IReadOnlyList<Vector3> candidatePositions,IReadOnlyList<int> candidateIndices,IReadOnlyList<Chart> charts,
            IReadOnlyList<SourceMouth> mouths,int maxWork=2000000,CancellationToken token=default)
            =>CertifySourceAuthority(sourcePositions,sourceIndices,candidatePositions,candidateIndices,charts,mouths,true,maxWork,token);
    }
}
