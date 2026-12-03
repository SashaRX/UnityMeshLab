using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using T = SashaRX.UnityMeshLab.StructureProxyOpenSheetTraceCertificate;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
namespace SashaRX.UnityMeshLab.Tests {
public class StructureProxyOpenSheetTraceCertificateTests {
internal static F[] Points()=>new[]{new F(0,0,0),new F(1,0,0),new F(1,1,0),new F(0,1,0),new F(.5f,.5f,.25f)};
internal static int[] Fan()=>new[]{0,1,4,1,2,4,2,3,4,3,0,4};
internal static int[] Flat()=>new[]{0,1,2,0,2,3};
static T.Step Op(F[] p,int[] before,int[] after,int number,int vertex,int[] old,int[] next)=>new T.Step(number,vertex,old,next,new F(1,0,0),new F(0,1,0),T.StateHash(p,before),T.StateHash(p,after));
static T.Request Capture(F[] p,int[] source,int[] target,params T.Step[] steps)=>new T.Request(p,source,target,steps,T.StateHash(p,source),T.StateHash(p,target));
internal static T.Request Tent(){var p=Points();var a=Fan();var b=Flat();return Capture(p,a,b,Op(p,a,b,0,4,a,b));}
static T.Request Disjoint(){var p=Points().Concat(Points().Select(v=>new F(v.X+3,v.Y,v.Z*2))).ToArray();var a=Fan();var b=Fan().Select(i=>i+5).ToArray();var x=Flat();var y=Flat().Select(i=>i+5).ToArray();var source=a.Concat(b).ToArray();var middle=b.Concat(x).ToArray();var target=x.Concat(y).ToArray();return Capture(p,source,target,Op(p,source,middle,0,4,a,x),Op(p,middle,target,1,9,b,y));}
static T.Request Overlap(){var p=new[]{new F(0,0,0),new F(3,0,0),new F(3,2,0),new F(0,2,0),new F(1,1,.25f),new F(2,1,.5f)};var source=new[]{0,1,4,1,5,4,1,2,5,2,3,5,3,4,5,3,0,4};var old=new[]{0,1,4,1,5,4,3,4,5,3,0,4};var next=new[]{0,1,5,0,5,3};var middle=new[]{1,2,5,2,3,5,0,1,5,0,5,3};var target=Flat();return Capture(p,source,target,Op(p,source,middle,0,4,old,next),Op(p,middle,target,1,5,middle,target));}
static T.Request Change(T.Request r,F[] p=null,int[] source=null,int[] target=null,T.Step[] steps=null,string sourceHash=null,string targetHash=null)=>new T.Request(p??r.Positions,source??r.Source,target??r.Target,steps??Enumerable.Range(0,r.StepCount).Select(r.Operation).ToArray(),sourceHash??r.SourceHash,targetHash??r.TargetHash);
static void Reject(T.Request r,string reason){var c=T.Certify(r);Assert.That(c.Accepted,Is.False);Assert.That(c.Reason,Does.Contain(reason));Assert.That(c.PropagatedBound,Is.EqualTo(R.Zero));Assert.That(c.SumBound,Is.EqualTo(R.Zero));Assert.That(c.FinalFaceCount,Is.Zero);}
[Test] public void OutwardRootMustNotRoundIrrationalDown(){var r=T.OutwardRoot(new R(2,1));var lower=r-new R(1,1000000000);Assert.That(r*r>=new R(2,1),Is.True);Assert.That(lower*lower<new R(2,1),Is.True);}
[Test] public void ExactRootHasNoExtraRounding(){Assert.That(T.OutwardRoot(new R(1,16)),Is.EqualTo(new R(1,4)));Assert.That(T.OutwardRoot(R.Zero),Is.EqualTo(R.Zero));}
[Test] public void SubNanometerRootRoundsOutward(){Assert.That(T.OutwardRoot(new R(1,4000000000000000000)),Is.EqualTo(new R(1,1000000000)));}
[Test] public void OneTentReplacementHasContinuousQuarterMeterBound(){var c=T.Certify(Tent());Assert.That(c.Accepted,Is.True,c.Reason);Assert.That(c.SumBound,Is.EqualTo(new R(1,4)));Assert.That(c.PropagatedBound,Is.EqualTo(new R(1,4)));}
[Test] public void DisjointReplacementsUseMaximumNotSum(){var c=T.Certify(Disjoint());Assert.That(c.Accepted,Is.True,c.Reason);Assert.That(c.SumBound,Is.EqualTo(new R(3,4)));Assert.That(c.PropagatedBound,Is.EqualTo(new R(1,2)));}
[Test] public void UnchangedFacesKeepTheirOwnBounds(){var c=T.Certify(Disjoint());Assert.That(c.Accepted,Is.True,c.Reason);Assert.That(c.FinalFaceBound(0),Is.EqualTo(new R(1,4)));Assert.That(c.FinalFaceBound(1),Is.EqualTo(new R(1,4)));Assert.That(c.FinalFaceBound(2),Is.EqualTo(new R(1,2)));}
[Test] public void OverlappingSuccessiveStarsComposeContinuously(){var c=T.Certify(Overlap());Assert.That(c.Accepted,Is.True,c.Reason);Assert.That(c.CertifiedSteps,Is.EqualTo(2));Assert.That(c.Row(0).LocalBound,Is.EqualTo(new R(3,16)));Assert.That(c.PropagatedBound,Is.EqualTo(new R(11,16)));Assert.That(c.SumBound,Is.EqualTo(new R(11,16)));}
[Test] public void SameReplacementCannotBeAppliedTwice(){var r=Tent();Reject(Change(r,steps:new[]{r.Operation(0),r.Operation(0)}),"operation number");}
[Test] public void MissingOperationRejectsFinalMismatch(){Reject(Change(Disjoint(),steps:new[]{Disjoint().Operation(0)}),"final state mismatch");}
[Test] public void AllMissingOperationsReject(){Reject(Change(Tent(),steps:Array.Empty<T.Step>()),"final state mismatch");}
[Test] public void SkippedOperationNumberRejects(){var r=Tent();var o=r.Operation(0);Reject(Change(r,steps:new[]{new T.Step(1,o.RemovedVertex,o.OldFaces,o.NewFaces,o.U,o.V,o.Before,o.After)}),"operation number");}
[Test] public void ReorderedOperationsReject(){var r=Disjoint();Reject(Change(r,steps:new[]{r.Operation(1),r.Operation(0)}),"operation number");}
[Test] public void ReorderedWithRenumberingRejectsStateHash(){var r=Disjoint();var o=r.Operation(1);Reject(Change(r,steps:new[]{new T.Step(0,o.RemovedVertex,o.OldFaces,o.NewFaces,o.U,o.V,o.Before,o.After),r.Operation(0)}),"before-state mismatch");}
[Test] public void TamperedOldFaceRejects(){var r=Tent();var o=r.Operation(0);var old=o.OldFaces;old[0]=1;Reject(Change(r,steps:new[]{new T.Step(0,4,old,o.NewFaces,o.U,o.V,o.Before,o.After)}),"exact complete current vertex star");}
[Test] public void PartialOldStarRejects(){var r=Tent();var o=r.Operation(0);Reject(Change(r,steps:new[]{new T.Step(0,4,o.OldFaces.Take(9).ToArray(),o.NewFaces,o.U,o.V,o.Before,o.After)}),"exact complete current vertex star");}
[Test] public void TamperedAfterStateRejects(){var r=Tent();var o=r.Operation(0);Reject(Change(r,steps:new[]{new T.Step(0,4,o.OldFaces,o.NewFaces,o.U,o.V,o.Before,"tampered")}),"after-state authentication");}
[Test] public void ModifiedSourceCoordinateRejects(){var r=Tent();var p=r.Positions;p[0]=new F(.125f,0,0);Reject(Change(r,p:p),"Source state authentication");}
[Test] public void ModifiedSourceFaceRejects(){var r=Tent();var a=r.Source;a[0]=1;Reject(Change(r,source:a),"Source state authentication");}
[Test] public void ModifiedTargetRejects(){var r=Tent();var b=r.Target;b[0]=1;Reject(Change(r,target:b),"Target state authentication");}
[Test] public void ChangedPatchBoundaryRejects(){var r=Tent();var o=r.Operation(0);var b=new[]{0,1,2};Reject(Capture(r.Positions,r.Source,b,new T.Step(0,4,o.OldFaces,b,o.U,o.V,o.Before,T.StateHash(r.Positions,b))),"Changed indexed patch boundary");}
[Test] public void ReversedWindingRejects(){var r=Tent();var o=r.Operation(0);var b=new[]{0,2,1,0,3,2};Reject(Capture(r.Positions,r.Source,b,new T.Step(0,4,o.OldFaces,b,o.U,o.V,o.Before,T.StateHash(r.Positions,b))),"Changed indexed patch boundary");}
[Test] public void NewUnrepresentedVertexRejects(){var r=Tent();var o=r.Operation(0);var b=new[]{0,1,7,0,7,3};Reject(Capture(r.Positions,r.Source,b,new T.Step(0,4,o.OldFaces,b,o.U,o.V,o.Before,T.StateHash(r.Positions,b))),"unrepresented vertex");}
[Test] public void BoundaryVertexRemovalRejects(){var p=Points();var a=new[]{0,1,4,1,2,4};var b=new[]{0,1,2};Reject(Capture(p,a,b,Op(p,a,b,0,4,a,b)),"Changed indexed patch boundary");}
[Test] public void VertexPinchedSourceRejects(){var p=Points().Concat(new[]{new F(-1,0,0),new F(-1,-1,0)}).ToArray();var a=new[]{0,1,2,0,5,6};Reject(Capture(p,a,a),"vertex link");}
[Test] public void DuplicateTriangleRejects(){var p=Points();var a=new[]{0,1,2,0,1,2};Reject(Capture(p,a,a),"Duplicate indexed triangle");}
[Test] public void NonmanifoldEdgeRejects(){var p=Points();var a=new[]{0,1,2,1,0,3,0,1,4};Reject(Capture(p,a,a),"Nonmanifold edge");}
[Test] public void ProjectedFoldRejectsLocalProof(){var r=Tent();var o=r.Operation(0);Reject(Change(r,steps:new[]{new T.Step(0,4,o.OldFaces,o.NewFaces,new F(1,0,0),new F(0,-1,0),o.Before,o.After)}),"Local exact proof rejected");}
[Test] public void RequestsAndOperationsCopyCallerArrays(){var p=Points();var a=Fan();var b=Flat();var op=Op(p,a,b,0,4,a,b);var ops=new[]{op};var r=Capture(p,a,b,ops);p[0]=new F(float.NaN,0,0);a[0]=-9;b[0]=-8;ops[0]=null;var c=T.Certify(r);Assert.That(c.Accepted,Is.True,c.Reason);}
[Test] public void ReturnedCopiesCannotModifyCapturedBoundsOrFaces(){var r=Tent();r.Source[0]=-1;r.Target[0]=-1;r.Positions[0]=new F(float.NaN,0,0);r.Operation(0).OldFaces[0]=-1;var c=T.Certify(r);Assert.That(c.Accepted,Is.True,c.Reason);}
[Test] public void StaleCertificateCannotApplyToAnotherCapture(){var r=Tent();var c=T.Certify(r);Assert.That(c.AppliesTo(r),Is.True);Assert.That(c.AppliesTo(Tent()),Is.False);}
[Test] public void FaceBoundsAreRecomputedForIndependentRequests(){var a=T.Certify(Tent());var r=Tent();var p=r.Positions;p[4]=new F(.5f,.5f,.5f);var b=T.Certify(Capture(p,r.Source,r.Target,Op(p,r.Source,r.Target,0,4,r.Source,r.Target)));Assert.That(a.PropagatedBound,Is.EqualTo(new R(1,4)));Assert.That(b.PropagatedBound,Is.EqualTo(new R(1,2)));}
[Test] public void ForgedAuthorityCannotMintCertificate(){var c=new T.Certificate(new object(),Tent(),true,"fake",R.One,R.One,0,-1,new List<T.StepResult>(),new List<R>{R.One});Assert.That(c.Accepted,Is.False);Assert.That(c.PropagatedBound,Is.EqualTo(R.Zero));}
[Test] public void ExactWorkBudgetBoundaryFailsClosed(){var r=Tent();var good=T.Certify(r);Assert.That(good.Accepted,Is.True);foreach(int limit in new[]{0,10,100,good.WorkUsed-1}){var c=T.Certify(r,limit);Assert.That(c.Accepted,Is.False);Assert.That(c.Reason,Does.Contain("budget"));}Assert.That(T.Certify(r,good.WorkUsed).Accepted,Is.True);}
[Test] public void PreCancelledTraceThrows(){using(var c=new CancellationTokenSource()){c.Cancel();Assert.Throws<OperationCanceledException>(()=>T.Certify(Tent(),10000000,c.Token));}}
[Test] public void NonfiniteSourceRejects(){var p=Points();p[4]=new F(0,0,float.NaN);Reject(Capture(p,Fan(),Fan()),"Nonfinite");}
[Test] public void IdentityTraceKeepsZeroBounds(){var p=Points();var r=Capture(p,Fan(),Fan());var c=T.Certify(r);Assert.That(c.Accepted,Is.True,c.Reason);Assert.That(c.PropagatedBound,Is.EqualTo(R.Zero));}
[Test] public void CollinearUntouchedSourceFaceRejects(){var p=new[]{new F(0,0,0),new F(1,0,0),new F(2,0,0)};var a=new[]{0,1,2};Reject(Capture(p,a,a),"Degenerate 3D source triangle");}
[Test] public void OverlappingStarsWithChangedProjectionKeepHistory(){var r=Overlap();var a=r.Operation(0);var b=r.Operation(1);var changed=new T.Step(1,b.RemovedVertex,b.OldFaces,b.NewFaces,new F(1,0,.125f),new F(0,1,0),b.Before,b.After);var c=T.Certify(Change(r,steps:new[]{a,changed}));Assert.That(c.Accepted,Is.True,c.Reason);Assert.That(c.PropagatedBound,Is.EqualTo(new R(3,16)+T.OutwardRoot(new R(65,256))));}
[Test] public void OversizedSourceCaptureRejectsBeforeCopy(){Assert.Throws<SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException>(()=>new T.Request(new F[4097],Fan(),Flat(),Array.Empty<T.Step>(),"x","y"));}
[Test] public void InvalidWorkBudgetThrows(){Assert.Throws<ArgumentOutOfRangeException>(()=>T.Certify(Tent(),-1));Assert.Throws<ArgumentOutOfRangeException>(()=>T.Certify(Tent(),50000001));}
[Test] public void NegativeSquaredRootRejects(){Assert.Throws<SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException>(()=>T.OutwardRoot(new R(-1,1)));}
}}
