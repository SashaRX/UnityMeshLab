using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Budget = SashaRX.UnityMeshLab.StructureProxyExactGeometry.WorkBudget;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Strict containment in explicitly supplied exact linear projections. A successful
    /// chart creates no new source-clear complete ray, including exterior notches and tiny holes.
    /// This is a finite-chart certificate, not an assertion about all possible 3D directions.
    /// Callers own source selection and chart completeness. No area/distance tolerance is used.</summary>
    internal static partial class StructureProxyApertureGuard
    {
        const int MaximumTriangles = 10000, MaximumCharts = 16, MaximumCells = 16384;
        internal readonly struct Chart
        {
            internal readonly Q UX, UY, UZ, VX, VY, VZ;
            internal Chart(Vector3 u, Vector3 v) : this(Q.FromFloat(u.x), Q.FromFloat(u.y), Q.FromFloat(u.z),
                Q.FromFloat(v.x), Q.FromFloat(v.y), Q.FromFloat(v.z)) { }
            internal Chart(Q ux, Q uy, Q uz, Q vx, Q vy, Q vz)
            { UX=ux; UY=uy; UZ=uz; VX=vx; VY=vy; VZ=vz; }
            internal bool Valid => !(UY*VZ-UZ*VY).IsZero || !(UZ*VX-UX*VZ).IsZero || !(UX*VY-UY*VX).IsZero;
            internal P Project(Vector3 p)
            {
                Q x=Q.FromFloat(p.x), y=Q.FromFloat(p.y), z=Q.FromFloat(p.z);
                return new P(UX*x+UY*y+UZ*z,VX*x+VY*y+VZ*z);
            }
        }
        internal sealed class Result
        {
            internal bool Passed;
            internal string Reason;
            internal int Work, ChartIndex=-1, CandidateTriangleIndex=-1;
            internal Q WitnessU, WitnessV;
        }
        internal readonly struct P
        {
            internal readonly Q X,Y;
            internal P(Q x,Q y) { X=x; Y=y; }
            internal bool Same(P other) => X==other.X && Y==other.Y;
        }
        readonly struct Bounds
        {
            internal readonly Q X0,Y0,X1,Y1;
            internal Bounds(IReadOnlyList<P> p)
            {
                X0=X1=p[0].X; Y0=Y1=p[0].Y;
                for(int i=1;i<p.Count;i++) { X0=Min(X0,p[i].X); X1=Max(X1,p[i].X); Y0=Min(Y0,p[i].Y); Y1=Max(Y1,p[i].Y); }
            }
            internal bool InteriorOverlaps(Bounds b) => X0<b.X1 && b.X0<X1 && Y0<b.Y1 && b.Y0<Y1;
        }
        sealed class Triangle
        {
            internal P[] Raw;
            internal List<P> Polygon;
            internal Bounds Box;
        }
        readonly struct Interval
        {
            internal readonly Q Low,High;
            internal Interval(Q low,Q high) { Low=low; High=high; }
        }
        static Q Min(Q a,Q b) => a<b?a:b;
        static Q Max(Q a,Q b) => a>b?a:b;
        static Q Cross(P a,P b,P c) => (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static P Mix(P a,P b,Q t) => new P(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t);
        static Q Area2(IReadOnlyList<P> p)
        {
            Q result=0;
            for(int i=0;i<p.Count;i++) { var q=p[(i+1)%p.Count]; result+=p[i].X*q.Y-p[i].Y*q.X; }
            return result;
        }
        static List<P> Clean(List<P> input,Budget work)
        {
            var p=new List<P>();
            foreach(var v in input) { work.Step(); if(p.Count==0 || !p[p.Count-1].Same(v))p.Add(v); }
            if(p.Count>1 && p[0].Same(p[p.Count-1]))p.RemoveAt(p.Count-1);
            bool changed=true;
            while(changed && p.Count>=3) {
                changed=false;
                for(int i=0;i<p.Count;i++) { work.Step();
                    if(!Cross(p[(i+p.Count-1)%p.Count],p[i],p[(i+1)%p.Count]).IsZero)continue;
                    p.RemoveAt(i);changed=true;break;
                }
            }
            if(p.Count<3)return new List<P>();
            Q area=Area2(p);
            if(area.IsZero)return new List<P>();
            if(area.Sign<0)p.Reverse();
            return p;
        }
        static List<P> Clip(List<P> polygon,P a,P b,int sign,Budget work)
        {
            var output=new List<P>();
            for(int i=0;i<polygon.Count;i++) {
                work.Step();P p=polygon[i],q=polygon[(i+1)%polygon.Count];
                Q s=Cross(a,b,p)*sign,t=Cross(a,b,q)*sign;
                if(s.Sign>=0)output.Add(p);
                if(s.Sign*t.Sign<0)output.Add(Mix(p,q,s/(s-t)));
            }
            return Clean(output,work);
        }
        static void Subtract(List<P> polygon,Triangle source,List<List<P>> output,Budget work)
        {
            work.Step();
            if(source.Polygon.Count==0 || !new Bounds(polygon).InteriorOverlaps(source.Box)) { output.Add(polygon);return; }
            var remaining=polygon;
            for(int edge=0;edge<source.Polygon.Count && remaining.Count>0;edge++) {
                P a=source.Polygon[edge],b=source.Polygon[(edge+1)%source.Polygon.Count];
                var outside=Clip(remaining,a,b,-1,work);
                if(outside.Count>0)output.Add(outside);
                if(output.Count>MaximumCells)throw new Rejected("Exact aperture cell budget exhausted.");
                remaining=Clip(remaining,a,b,1,work);
            }
        }
        static bool OnSegment(P p,P a,P b) => Cross(a,b,p).IsZero &&
            p.X>=Min(a.X,b.X) && p.X<=Max(a.X,b.X) && p.Y>=Min(a.Y,b.Y) && p.Y<=Max(a.Y,b.Y);
        static bool Contains(P point,Triangle triangle,Budget work)
        {
            if(triangle.Polygon.Count==0) {
                for(int i=0;i<3;i++) { work.Step();if(OnSegment(point,triangle.Raw[i],triangle.Raw[(i+1)%3]))return true; }
                return false;
            }
            for(int i=0;i<triangle.Polygon.Count;i++) { work.Step();if(Cross(triangle.Polygon[i],triangle.Polygon[(i+1)%triangle.Polygon.Count],point).Sign<0)return false; }
            return true;
        }
        static void Extremes(IReadOnlyList<P> p,out P a,out P b)
        {
            a=b=p[0];
            foreach(var q in p) {
                if(q.X<a.X || (q.X==a.X && q.Y<a.Y))a=q;
                if(q.X>b.X || (q.X==b.X && q.Y>b.Y))b=q;
            }
        }
        static bool SegmentCoverage(P a,P b,Triangle source,Budget work,out Interval interval)
        {
            Q low=0,high=1;
            if(source.Polygon.Count>0) {
                for(int i=0;i<source.Polygon.Count;i++) {
                    work.Step();P p=source.Polygon[i],q=source.Polygon[(i+1)%source.Polygon.Count];
                    Q start=Cross(p,q,a),change=Cross(p,q,b)-start;
                    if(change.IsZero) { if(start.Sign<0){interval=default;return false;} }
                    else if(change.Sign>0)low=Max(low,-start/change);
                    else high=Min(high,-start/change);
                    if(low>high){interval=default;return false;}
                }
                interval=new Interval(low,high);return true;
            }
            work.Step();Extremes(source.Raw,out P c,out P d);
            Q dx=b.X-a.X,dy=b.Y-a.Y,ex=d.X-c.X,ey=d.Y-c.Y;
            Q den=dx*ey-dy*ex;
            if(!den.IsZero) {
                Q t=((c.X-a.X)*ey-(c.Y-a.Y)*ex)/den;
                Q u=((c.X-a.X)*dy-(c.Y-a.Y)*dx)/den;
                interval=new Interval(t,t);return t>=Q.Zero && t<=Q.One && u>=Q.Zero && u<=Q.One;
            }
            if(!Cross(a,b,c).IsZero){interval=default;return false;}
            Q t0=dx.IsZero?(c.Y-a.Y)/dy:(c.X-a.X)/dx;
            Q t1=dx.IsZero?(d.Y-a.Y)/dy:(d.X-a.X)/dx;
            low=Max(Q.Zero,Min(t0,t1));high=Min(Q.One,Max(t0,t1));interval=new Interval(low,high);return low<=high;
        }
        static bool CoveredDegenerate(P[] raw,Triangle[] source,Budget work,out P witness)
        {
            Extremes(raw,out P a,out P b);witness=a;
            if(a.Same(b)) {
                foreach(var triangle in source)if(Contains(a,triangle,work))return true;
                return false;
            }
            var intervals=new List<Interval>();
            foreach(var triangle in source)if(SegmentCoverage(a,b,triangle,work,out var interval))intervals.Add(interval);
            // Keep proof-limit exceptions outside Array.Sort's comparer wrapper.
            for(int i=1;i<intervals.Count;i++) {
                var item=intervals[i];int j=i-1;
                while(j>=0) { work.Step();if(intervals[j].Low<=item.Low)break;intervals[j+1]=intervals[j];--j; }
                intervals[j+1]=item;
            }
            Q covered=0;
            foreach(var interval in intervals) {
                work.Step();
                if(interval.Low>covered){witness=Mix(a,b,(covered+interval.Low)/2);return false;}
                covered=Max(covered,interval.High);if(covered>=Q.One)return true;
            }
            witness=Mix(a,b,(covered+1)/2);return false;
        }
        static Triangle[] Project(IReadOnlyList<Vector3> positions,IReadOnlyList<int> indices,Chart chart,Budget work)
        {
            var projected=new P[positions.Count];
            for(int i=0;i<positions.Count;i++){work.Step();projected[i]=chart.Project(positions[i]);}
            var result=new Triangle[indices.Count/3];
            for(int i=0;i<result.Length;i++) {
                work.Step();var raw=new[]{projected[indices[i*3]],projected[indices[i*3+1]],projected[indices[i*3+2]]};
                var polygon=Clean(new List<P>(raw),work);result[i]=new Triangle{Raw=raw,Polygon=polygon,Box=new Bounds(raw)};
            }
            return result;
        }
        static void Validate(IReadOnlyList<Vector3> positions,IReadOnlyList<int> indices,string label,Budget work)
        {
            if(positions==null || indices==null || indices.Count%3!=0 || indices.Count/3>MaximumTriangles || positions.Count>MaximumTriangles*3)
                throw new Rejected("Invalid or unsupported "+label+" mesh size.");
            foreach(int index in indices){work.Step();if(index<0 || index>=positions.Count)throw new Rejected("Invalid "+label+" vertex index.");}
        }
        internal static Result Certify(IReadOnlyList<Vector3> sourcePositions,IReadOnlyList<int> sourceIndices,
            IReadOnlyList<Vector3> candidatePositions,IReadOnlyList<int> candidateIndices,IReadOnlyList<Chart> charts,
            int maxWork=2000000,CancellationToken token=default)
        {
            var result=new Result();Budget work=null;
            try {
                work=new Budget(maxWork,token);work.Step();
                if(charts==null || charts.Count==0 || charts.Count>MaximumCharts)throw new Rejected("Missing or unsupported exact aperture charts.");
                Validate(sourcePositions,sourceIndices,"source",work);Validate(candidatePositions,candidateIndices,"candidate",work);
                if(sourceIndices.Count==0)throw new Rejected("No source coverage for exact aperture proof.");
                for(int chartIndex=0;chartIndex<charts.Count;chartIndex++) {
                    work.Step();result.ChartIndex=chartIndex;Chart chart=charts[chartIndex];
                    if(!chart.Valid)throw new Rejected("Singular exact aperture chart.");
                    Triangle[] source=Project(sourcePositions,sourceIndices,chart,work),candidate=Project(candidatePositions,candidateIndices,chart,work);
                    for(int i=0;i<candidate.Length;i++) {
                        work.Step();result.CandidateTriangleIndex=i;P witness;
                        if(candidate[i].Polygon.Count==0) {
                            if(CoveredDegenerate(candidate[i].Raw,source,work,out witness))continue;
                        } else {
                            var cells=new List<List<P>>{candidate[i].Polygon};
                            foreach(var triangle in source) {
                                work.Step();var next=new List<List<P>>();
                                foreach(var cell in cells)Subtract(cell,triangle,next,work);
                                if(next.Count>MaximumCells)throw new Rejected("Exact aperture cell budget exhausted.");
                                cells=next;if(cells.Count==0)break;
                            }
                            if(cells.Count==0)continue;
                            Q x=0,y=0;foreach(var p in cells[0]){x+=p.X;y+=p.Y;}
                            witness=new P(x/cells[0].Count,y/cells[0].Count);
                        }
                        result.WitnessU=witness.X;result.WitnessV=witness.Y;
                        throw new Rejected("Candidate projection intrudes into source-clear space.");
                    }
                }
                result.Passed=true;result.Reason="Every supplied exact chart preserves source-clear space.";
            } catch(Rejected rejected) { result.Reason=rejected.Message; }
            result.Work=work?.Used??0;return result;
        }
    }
}

