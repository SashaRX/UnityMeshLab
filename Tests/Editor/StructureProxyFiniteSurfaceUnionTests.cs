using System;using System.Linq;using System.Threading;using NUnit.Framework;using UnityEngine;using U=SashaRX.UnityMeshLab.StructureProxyFiniteSurfaceUnion;
namespace SashaRX.UnityMeshLab.Tests
{
 public class StructureProxyFiniteSurfaceUnionTests
 {
  static Vector3 V(float x,float y,float z=0)=>new Vector3(x,y,z);
  static readonly Vector3[] Square={V(0,0),V(2,0),V(2,2),V(0,2)};static readonly int[] SquareIx={0,1,2,0,2,3};
  static U.Prepared Prepare(Vector3[] p=null,int[] ix=null){Assert.IsTrue(U.TryPrepare(p??Square,ix??SquareIx,new U.Options(),CancellationToken.None,out var result,out var report),report.Reason);return result;}
  [Test] public void WholeTriangleAcrossDiagonalIsCovered()
  {var p=Prepare();Assert.IsTrue(U.TryCover(p,new[]{V(.1f,1.5f,.25f),V(1.8f,.2f,.25f),V(1.8f,1.5f,.25f)},.3,false,CancellationToken.None,out var r),r.Reason);Assert.IsTrue(r.ProjectedFootprintCovered);Assert.AreEqual(.25,r.MaximumDistanceBound,1e-8);}
  [Test] public void StrictModeRejectsMissingFiniteFootprint()
  {Assert.IsFalse(U.TryCover(Prepare(),new[]{V(1.9f,.5f,.1f),V(2.1f,.5f,.1f),V(1.9f,1.5f,.1f)},.3,false,CancellationToken.None,out var r));Assert.Greater(r.UncoveredSourceArea,0);Assert.That(r.Reason,Does.Contain("footprint"));}
  [Test] public void VerifiedConvexEdgeDistanceRemainsFinite()
  {Assert.IsTrue(U.TryCover(Prepare(),new[]{V(1.9f,.5f,.1f),V(2.1f,.5f,.1f),V(1.9f,1.5f,.1f)},.15,true,CancellationToken.None,out var r),r.Reason);Assert.IsTrue(r.UsedVerifiedConvexEdgeDistance);Assert.AreEqual(Math.Sqrt(.02),r.MaximumDistanceBound,1e-6);Assert.IsFalse(U.TryCover(Prepare(),new[]{V(8,0),V(9,0),V(8,1)},.75,true,CancellationToken.None,out _));}
  static U.Prepared Ring(bool duplicate=false)
  {var p=new[]{V(0,0),V(3,0),V(3,1),V(0,1),V(0,2),V(3,2),V(3,3),V(0,3),V(0,1),V(1,1),V(1,2),V(0,2),V(2,1),V(3,1),V(3,2),V(2,2)};var ix=Enumerable.Range(0,4).SelectMany(i=>new[]{i*4,i*4+1,i*4+2,i*4,i*4+2,i*4+3}).ToArray();if(duplicate)ix=ix.Concat(ix.Take(6)).ToArray();return Prepare(p,ix);}
  [Test] public void HoleIsNotFilledByHullOrVertexContainment()
  {var p=Ring();var source=new[]{V(.4f,.5f,.1f),V(2.6f,.5f,.1f),V(1.5f,2.6f,.1f)};Assert.IsFalse(U.TryCover(p,source,.75,false,CancellationToken.None,out var r));Assert.Greater(r.UncoveredSourceArea,.5);Assert.IsFalse(r.TargetUnionConvexCertified);Assert.IsFalse(U.TryCover(p,source,.75,true,CancellationToken.None,out _));}
  [Test] public void OverlappingTargetTrianglesCannotHideHoleByAreaSum()
  {var p=Ring(true);Assert.IsFalse(U.TryCover(p,new[]{V(.4f,.5f),V(2.6f,.5f),V(1.5f,2.6f)},.75,true,CancellationToken.None,out var r));Assert.IsFalse(r.TargetUnionConvexCertified);}
  [Test] public void FullyCoveredPieceOfNonConvexUnionCanPassStrictly()
  {Assert.IsTrue(U.TryCover(Ring(),new[]{V(.2f,.2f,.2f),V(2.8f,.2f,.2f),V(.2f,.8f,.2f)},.3,false,CancellationToken.None,out var r),r.Reason);Assert.IsFalse(r.TargetUnionConvexCertified);}
  [Test] public void FoldedTargetNeverPretendsToBeCoplanar()
  {var p=(Vector3[])Square.Clone();p[3].z=.2f;Assert.IsFalse(U.TryPrepare(p,SquareIx,new U.Options(),CancellationToken.None,out _,out var r));Assert.That(r.Reason,Does.Contain("Folded"));}
  [Test] public void NormalBoundFailureIsDistinctFromMissingFootprint()
  {Assert.IsFalse(U.TryCover(Prepare(),new[]{V(.2f,.2f,.8f),V(1.8f,.2f,.8f),V(.2f,1.8f,.8f)},.75,false,CancellationToken.None,out var r));Assert.IsTrue(r.ProjectedFootprintCovered);Assert.That(r.Reason,Does.Contain("normal bound"));}
  [Test] public void EdgeOnProjectionOfVerticalPolygonStillNeedsFullCoverage()
  {Assert.IsTrue(U.TryCover(Prepare(),new[]{V(1,.2f,-.1f),V(1,1.8f,-.1f),V(1,1.8f,.1f)},.2,false,CancellationToken.None,out var r),r.Reason);Assert.IsFalse(U.TryCover(Prepare(),new[]{V(1,.2f,-.1f),V(1,2.8f,-.1f),V(1,2.8f,.1f)},.2,false,CancellationToken.None,out _));}
  [Test] public void ReadOnlyProofNeverChangesSourceOrTarget()
  {var target=(Vector3[])Square.Clone();var indices=(int[])SquareIx.Clone();var source=new[]{V(.2f,.2f,.1f),V(1.8f,.2f,.1f),V(.2f,1.8f,.1f)};var before=(Vector3[])source.Clone();var p=Prepare(target,indices);U.TryCover(p,source,.2,false,CancellationToken.None,out _);CollectionAssert.AreEqual(Square,target);CollectionAssert.AreEqual(SquareIx,indices);CollectionAssert.AreEqual(before,source);}
  [Test] public void ConvexityIsRequiredOfSourcePolygon()
  {Assert.IsFalse(U.TryCover(Prepare(),new[]{V(.1f,.1f),V(1.8f,.1f),V(.3f,.3f),V(1.8f,1.8f),V(.1f,1.8f)},.1,false,CancellationToken.None,out var r));Assert.That(r.Reason,Does.Contain("convex"));}
  [Test] public void WorkLimitAndCancellationCannotReturnCoverage()
  {Assert.IsFalse(U.TryPrepare(Square,SquareIx,new U.Options{MaximumWork=1},CancellationToken.None,out _,out var r));Assert.That(r.Reason,Does.Contain("budget"));Assert.Throws<OperationCanceledException>(()=>U.TryCover(Prepare(),new[]{V(.1f,.1f),V(1.8f,.1f),V(.1f,1.8f)},.1,false,new CancellationToken(true),out _));}
 }
}
