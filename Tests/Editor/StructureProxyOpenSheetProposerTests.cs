using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using P = SashaRX.UnityMeshLab.StructureProxyOpenSheetProposer;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyOpenSheetProposerTests
    {
        internal static (F[],int[]) Grid(int n,Func<int,int,float> height)
        {
            var p=new List<F>(); var f=new List<int>();
            for(int y=0;y<=n;++y) for(int x=0;x<=n;++x) p.Add(new F((float)x/n,(float)y/n,height(x,y)));
            for(int y=0;y<n;++y) for(int x=0;x<n;++x) {int a=y*(n+1)+x,b=a+1,c=a+n+1,d=c+1; f.AddRange(new[]{a,b,d,a,d,c});}
            return(p.ToArray(),f.ToArray());
        }
        static P.Request GridRequest(float budget=.1f,int target=12)
        { var (p,f)=Grid(4,(x,y)=>(float)(.025*Math.Sin(x*1.7)*Math.Cos(y*.9))); return new P.Request(p,f,budget,target,"analytic noisy plane"); }
        static void Certified(P.Result result,float budget)
        {
            Assert.That(result.Accepted,Is.True,result.Reason);
            Assert.That(result.Certificate.Accepted&&result.Certificate.AppliesTo(result.Trace),Is.True);
            Assert.That(result.Certificate.PropagatedBound.ToDouble(),Is.LessThanOrEqualTo((double)budget));
            Assert.That(result.Trace.StepCount,Is.GreaterThan(0));
        }
        [Test] public void NoisyPlaneGeneratesSeveralNewStars() {var r=P.Generate(GridRequest());Certified(r,.1f);Assert.That(r.Trace.StepCount,Is.GreaterThan(2));}
        [Test] public void CorrugatedDiskGeneratesWithoutThickness()
        {var (p,f)=Grid(5,(x,y)=>x%2==0?0:.08f);var r=P.Generate(new P.Request(p,f,.12f,24,"corrugated disk"));Certified(r,.12f);Assert.That(r.Indices.Length,Is.LessThan(f.Length));}
        [Test] public void ZeroBudgetPlanarDiskHasExactZeroError()
        {var (p,f)=Grid(4,(x,y)=>0);var r=P.Generate(new P.Request(p,f,0,14,"plane"));Certified(r,0);Assert.That(r.Certificate.PropagatedBound.IsZero,Is.True);}
        [Test] public void TriangleTargetCannotRelaxDistanceBudget()
        {var r=P.Generate(GridRequest(.000001f,1));Assert.That(r.Indices.Length,Is.GreaterThan(3));if(r.Accepted)Certified(r,.000001f);}
        [Test] public void UnreachableTriangleTargetCanReturnCertifiedPartialReduction()
        {var (p,f)=Grid(4,(x,y)=>0);var r=P.Generate(new P.Request(p,f,0,1,"plane"));Certified(r,0);Assert.That(r.TargetReached,Is.False);Assert.That(r.Indices.Length/3,Is.EqualTo(14));}
        [Test] public void RequestAndResultArraysAreIndependentCopies()
        {var (p,f)=Grid(4,(x,y)=>0);var pc=(F[])p.Clone();var fc=(int[])f.Clone();var q=new P.Request(p,f,0,14,"immutable");p[0]=new F(9,9,9);f[0]=999;var exported=q.Indices;exported[0]=998;var r=P.Generate(q);Certified(r,0);Assert.That(q.Indices,Is.EqualTo(fc));Assert.That(q.Positions[0].X,Is.EqualTo(pc[0].X));var output=r.Indices;output[0]=997;Assert.That(r.Indices[0],Is.Not.EqualTo(997));}
        [Test] public void GenerateDoesNotMutateSource()
        {var q=GridRequest();var points=q.Positions;var faces=q.Indices;P.Generate(q);Assert.That(q.Indices,Is.EqualTo(faces));Assert.That(q.Positions.Select(p=>(p.X,p.Y,p.Z)),Is.EqualTo(points.Select(p=>(p.X,p.Y,p.Z))));}
        [Test] public void UntrustedConstructorCannotMintAcceptedResult()
        {var q=GridRequest();var real=P.Generate(q);var forged=new P.Result(new object(),q,true,"forged",real.Indices,real.Trace,real.Certificate,new StructureProxyExactGeometry.WorkBudget(1,default),new P.Counters());Assert.That(forged.Accepted,Is.False);Assert.That(forged.AppliesTo(q),Is.False);Assert.That(real.AppliesTo(q),Is.True);Assert.That(real.AppliesTo(GridRequest()),Is.False);}
        [Test] public void RepeatedRunsHaveIdenticalTraceHashes()
        {var q=GridRequest();var a=P.Generate(q);var b=P.Generate(q);Certified(a,.1f);Assert.That(a.Trace.TargetHash,Is.EqualTo(b.Trace.TargetHash));Assert.That(a.Indices,Is.EqualTo(b.Indices));Assert.That(a.WorkUsed,Is.EqualTo(b.WorkUsed));}
        [Test] public void ReorderedVerticesStillGenerateCertifiedReduction()
        {var q=GridRequest();var p=q.Positions;var f=q.Indices.Select(v=>p.Length-1-v).ToArray();Array.Reverse(p);Certified(P.Generate(new P.Request(p,f,.1f,12,"reverse indexing")),.1f);}
        [Test] public void ReorderedTrianglesStillGenerateCertifiedReduction()
        {var q=GridRequest();var f=q.Indices;var reordered=Enumerable.Range(0,f.Length/3).Reverse().SelectMany(i=>f.Skip(i*3).Take(3)).ToArray();Certified(P.Generate(new P.Request(q.Positions,reordered,.1f,12,"reverse faces")),.1f);}
        [Test] public void RotationsTranslationsAndScalesRemainCertified()
        {foreach(float scale in new[]{.001f,1f,1000f}) {var q=GridRequest();var p=q.Positions.Select(v=>new F((float)((.6*v.X-.8*v.Y)*scale+2*scale),(float)((.8*v.X+.6*v.Y)*scale-3*scale),v.Z*scale+scale)).ToArray();Certified(P.Generate(new P.Request(p,q.Indices,.1f*scale,12,"transform")),.1f*scale);}}
        [Test] public void VerticalPlaneDoesNotAssumeWorldUp()
        {var q=GridRequest();var p=q.Positions.Select(v=>new F(v.Z,v.X,v.Y)).ToArray();Certified(P.Generate(new P.Request(p,q.Indices,.1f,12,"vertical")),.1f);}
        [Test] public void HoleIsRejectedRatherThanCapped()
        {var (p,f)=Grid(3,(x,y)=>0);var ring=f.Take(8*3).Concat(f.Skip(10*3)).ToArray();var r=P.Generate(new P.Request(p,ring,.2f,2,"ring"));Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(ring));Assert.That(r.Reason,Does.Contain("open disk"));}
        [Test] public void OppositeSheetsAreRejectedNotMerged()
        {var (p,f)=Grid(2,(x,y)=>0);var second=p.Select(v=>new F(v.X,v.Y,.01f));var sf=Enumerable.Range(0,f.Length/3).SelectMany(i=>new[]{f[i*3]+p.Length,f[i*3+2]+p.Length,f[i*3+1]+p.Length});var all=f.Concat(sf).ToArray();var r=P.Generate(new P.Request(p.Concat(second).ToArray(),all,.1f,2,"opposed sheets"));Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(all));}
        [Test] public void SharedVertexFansAreRejected()
        {var p=new[]{new F(0,0,0),new F(1,0,0),new F(0,1,0),new F(-1,0,0),new F(0,-1,0)};var f=new[]{0,1,2,0,3,4};var r=P.Generate(new P.Request(p,f,1,1,"bowtie"));Assert.That(r.Accepted,Is.False);Assert.That(r.Reason,Does.Contain("vertex link"));}
        [Test] public void UnsupportedFoldedStarReturnsRaw()
        {var p=new[]{new F(0,0,0),new F(1,0,0),new F(1,1,0),new F(0,1,0),new F(2,.5f,0)};var f=new[]{0,1,4,1,2,4,2,3,4,3,0,4};var r=P.Generate(new P.Request(p,f,10,2,"folded star"));Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(f));}
        [Test] public void WorkExhaustionReturnsOriginalNotPrefix()
        {var q=GridRequest();var r=P.Generate(q,100);Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(q.Indices));Assert.That(r.Trace,Is.Null);}
        [Test] public void ExactTotalWorkBoundaryIsFailClosed()
        {var q=GridRequest();var ok=P.Generate(q);Certified(ok,.1f);Certified(P.Generate(q,ok.WorkUsed),.1f);var r=P.Generate(q,ok.WorkUsed-1);Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(q.Indices));}
        [Test] public void AttemptLimitReturnsOriginalNotPrefix()
        {var q=GridRequest();var r=P.Generate(q,maximumAttempts:1);Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(q.Indices));}
        [Test] public void StepLimitReturnsOriginalNotPrefix()
        {var q=GridRequest();var r=P.Generate(q,maximumSteps:1);Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(q.Indices));}
        [Test] public void PrecancelledInputThrowsWithoutCandidate()
        {var token=new CancellationToken(true);Assert.Throws<OperationCanceledException>(()=>P.Generate(GridRequest(),token:token));}
        [Test] public void MidflightCancellationThrowsWithoutAcceptedPrefix()
        {var (p,f)=Grid(12,(x,y)=>(float)Math.Sin(x*y)*.01f);using(var c=new CancellationTokenSource()) {c.CancelAfter(10);Assert.Throws<OperationCanceledException>(()=>P.Generate(new P.Request(p,f,.1f,2,"cancel"),token:c.Token));}}
        [Test] public void NonfiniteSourceFailsClosed()
        {var q=GridRequest();var p=q.Positions;p[0]=new F(float.NaN,0,0);var r=P.Generate(new P.Request(p,q.Indices,.1f,2,"nan"));Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(q.Indices));}
        [Test] public void RenderAndThicknessCapabilitiesFailClosed()
        {var q=GridRequest();foreach(var capability in new[]{P.Capability.RenderMesh,P.Capability.SolidThickness}) {var r=P.Generate(new P.Request(q.Positions,q.Indices,.1f,12,"unsupported",capability));Assert.That(r.Accepted,Is.False);Assert.That(r.Indices,Is.EqualTo(q.Indices));}}
        [Test] public void RequestAndWorkCapsRejectInvalidConfiguration()
        {var q=GridRequest();Assert.Throws<ArgumentException>(()=>new P.Request(q.Positions,q.Indices,-1,1,"invalid"));Assert.Throws<ArgumentException>(()=>new P.Request(q.Positions,q.Indices,.1f,0,"invalid"));Assert.Throws<ArgumentException>(()=>new P.Request(new F[4097],q.Indices,.1f,1,"oversize"));Assert.Throws<ArgumentOutOfRangeException>(()=>P.Generate(q,-1));}
        [Test] public void GeneratesTentReplacementFromSourceWithoutTraceInput()
        {
            var vertices = new[] { new F(0,0,0),new F(1,0,0),new F(1,1,0),new F(0,1,0),new F(.5f,.5f,.125f) };
            var faces = new[] { 0,1,4,1,2,4,2,3,4,3,0,4 };
            var request = new P.Request(vertices,faces,.25f,2,"analytic tent");
            var result = P.Generate(request);
            Assert.That(result.Accepted, Is.True, result.Reason);
            Assert.That(result.Indices.Length, Is.EqualTo(6));
            Assert.That(result.Certificate.Accepted && result.Certificate.AppliesTo(result.Trace), Is.True);
            Assert.That(result.Certificate.PropagatedBound.ToDouble(), Is.EqualTo(.125));
            Assert.That(result.Trace.StepCount, Is.EqualTo(1));
            Assert.That(result.Indices.Contains(4), Is.False);
        }
    }
}
