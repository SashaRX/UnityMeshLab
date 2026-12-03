using System.Collections.Generic;using System.Threading;using NUnit.Framework;using UnityEngine;
namespace SashaRX.UnityMeshLab.Tests {
 public class StructureProxySourceApertureTests {
  static readonly int[] Quad={0,1,2,0,2,3};
  static readonly StructureProxyApertureGuard.Chart[] XY={new StructureProxyApertureGuard.Chart(new Vector3(1,0,0),new Vector3(0,1,0))};
  static Vector3[] Rectangle(float a,float b,float c,float d,float z=0)=>new[]{new Vector3(a,b,z),new Vector3(c,b,z),new Vector3(c,d,z),new Vector3(a,d,z)};
  static void Frame(out Vector3[] p,out int[] ix){var ps=new List<Vector3>();var ids=new List<int>();foreach(var q in new[]{Rectangle(0,0,4,1),Rectangle(0,3,4,4),Rectangle(0,1,1,3),Rectangle(3,1,4,3)}){int start=ps.Count;ps.AddRange(q);foreach(int i in Quad)ids.Add(i+start);}p=ps.ToArray();ix=ids.ToArray();}
  static StructureProxyApertureGuard.SourceMouth[] None=>new StructureProxyApertureGuard.SourceMouth[0];
  [Test] public void ExteriorApproximationDoesNotBecomeAnApertureFailure(){Frame(out var p,out var ix);var r=StructureProxyApertureGuard.CertifySourceApertures(p,ix,Rectangle(-.25f,0,.25f,1),Quad,XY,None);Assert.IsTrue(r.Passed,r.Reason);Assert.AreEqual(1,r.ClosedHoleCount);}
  [Test] public void PartialFillingOfActualHoleStillRejects(){Frame(out var p,out var ix);var r=StructureProxyApertureGuard.CertifySourceApertures(p,ix,Rectangle(.5f,2,1.25f,2.5f),Quad,XY,None);Assert.IsFalse(r.Passed);StringAssert.Contains("aperture",r.Reason);Assert.GreaterOrEqual(r.BoundarySourceTriangleIndex,0);}
  static void Rim(out Vector3[] p,out int[] ix,out StructureProxyApertureGuard.SourceMouth mouth){p=new[]{new Vector3(-2,2,0),new Vector3(-2,2,2),new Vector3(2,2,2),new Vector3(2,2,0),new Vector3(-1,1,0),new Vector3(-1,1,1),new Vector3(1,1,1),new Vector3(1,1,0)};var ids=new List<int>();for(int i=0;i<3;i++){ids.AddRange(new[]{i,i+1,i+5,i,i+5,i+4});}ix=ids.ToArray();mouth=new StructureProxyApertureGuard.SourceMouth(new[]{0,1,2,3},new[]{4,5,6,7},new[]{0,1,2,3,4,5});}
  [Test] public void SourceOwnedRearCapRejectsButFrontRimIsNotMistakenForIt(){Rim(out var p,out var ix,out var mouth);var empty=new int[0];var pass=StructureProxyApertureGuard.CertifySourceApertures(p,ix,p,empty,XY,new[]{mouth});Assert.IsTrue(pass.Passed,pass.Reason);var cap=Rectangle(-.5f,1.25f,.5f,1.75f);var fail=StructureProxyApertureGuard.CertifySourceApertures(p,ix,cap,Quad,XY,new[]{mouth});Assert.IsFalse(fail.Passed);StringAssert.Contains("mouth",fail.Reason);}
  [Test] public void NoncoplanarCrossingOfMouthInteriorRejects(){Rim(out var p,out var ix,out var mouth);var crossing=new[]{new Vector3(0,1.5f,-1),new Vector3(0,1.5f,1),new Vector3(.25f,1.5f,1)};var r=StructureProxyApertureGuard.CertifySourceApertures(p,ix,crossing,new[]{0,1,2},XY,new[]{mouth});Assert.IsFalse(r.Passed);StringAssert.Contains("mouth",r.Reason);}
  [Test] public void NonplanarOrNonBoundaryEndpointClosureRejects(){Rim(out var p,out var ix,out var mouth);p[7]=new Vector3(1,1,.125f);Assert.IsFalse(StructureProxyApertureGuard.CertifySourceApertures(p,ix,p,new int[0],XY,new[]{mouth}).Passed);Rim(out p,out ix,out mouth);mouth=new StructureProxyApertureGuard.SourceMouth(new[]{0,2,3},new[]{4,5,6,7},new[]{0,1,2,3,4,5});Assert.IsFalse(StructureProxyApertureGuard.CertifySourceApertures(p,ix,p,new int[0],XY,new[]{mouth}).Passed);}
  [Test] public void ExistingSourceInsideEndpointClosureRejectsAuthority(){Rim(out var p,out var ix,out var mouth);var ps=new List<Vector3>(p);var ids=new List<int>(ix);ps.AddRange(Rectangle(-.5f,1.25f,.5f,1.75f));foreach(int i in Quad)ids.Add(i+8);var r=StructureProxyApertureGuard.CertifySourceApertures(ps,ids,ps,new int[0],XY,new[]{mouth});Assert.IsFalse(r.Passed);StringAssert.Contains("source",r.Reason);}
  [Test] public void EdgeOnSourceWallsStillEncloseAProtectedHole(){
   var p=new List<Vector3>();var ix=new List<int>();
   foreach(var q in new[]{Rectangle(0,0,4,1),Rectangle(0,1,1,4),Rectangle(3,1,4,4),new[]{new Vector3(1,4,0),new Vector3(3,4,0),new Vector3(3,4,1),new Vector3(1,4,1)}}){int offset=p.Count;p.AddRange(q);foreach(int i in Quad)ix.Add(i+offset);}
   var result=StructureProxyApertureGuard.CertifySourceApertures(p,ix,Rectangle(1.5f,2,2.5f,3),Quad,XY,None);
   Assert.IsFalse(result.Passed);Assert.AreEqual(1,result.ClosedHoleCount);Assert.GreaterOrEqual(result.CandidateTriangleIndex,0);
  }
  [Test] public void DanglingEdgeOnWallDoesNotInventAClosedHole(){
   var p=new List<Vector3>(Rectangle(0,0,1,1));p.AddRange(new[]{new Vector3(1,.5f,0),new Vector3(2,.5f,0),new Vector3(2,.5f,1)});
   var ix=new List<int>(Quad);ix.AddRange(new[]{4,5,6});var result=StructureProxyApertureGuard.CertifySourceApertures(p,ix,Rectangle(1.5f,.6f,2,.8f),Quad,XY,None);
   Assert.IsTrue(result.Passed,result.Reason);Assert.AreEqual(0,result.ClosedHoleCount);
  }
  [Test] public void ReflectedShearedTranslatedSourceChartsPreserveTheirHole(){
   Frame(out var p,out var ix);var candidate=Rectangle(1.25f,1.25f,1.75f,1.75f);
   Vector3 Transform(Vector3 v)=>new Vector3(1024-2*v.x+v.y,-512+3*v.y,v.z);
   for(int i=0;i<p.Length;i++)p[i]=Transform(p[i]);for(int i=0;i<candidate.Length;i++)candidate[i]=Transform(candidate[i]);
   var result=StructureProxyApertureGuard.CertifySourceApertures(p,ix,candidate,Quad,XY,None);Assert.IsFalse(result.Passed);Assert.AreEqual(1,result.ClosedHoleCount);
  }
  [Test] public void ProtectedProofRejectsExhaustionCancellationAndMalformedSelection(){
   Frame(out var p,out var ix);var candidate=Rectangle(-1,0,0,1);
   Assert.IsFalse(StructureProxyApertureGuard.CertifySourceApertures(p,ix,candidate,Quad,XY,None,0).Passed);
   Assert.IsFalse(StructureProxyApertureGuard.CertifySourceApertures(p,ix,candidate,Quad,XY,None,100,new CancellationToken(true)).Passed);
   Assert.IsFalse(StructureProxyApertureGuard.CertifySourceApertures(p,new[]{-1,0,1},candidate,Quad,XY,None).Passed);
  }
  [Test] public void RefinedSourceSectionAllowsExistingOccupiedAreaButRejectsEveryClearCell(){
   Rim(out var p,out var ix,out var mouth);var ps=new List<Vector3>(p);var ids=new List<int>(ix);var occupied=Rectangle(-.5f,1.25f,.5f,1.5f);ps.AddRange(occupied);foreach(int i in Quad)ids.Add(i+8);
   var allowed=StructureProxyApertureGuard.CertifySourceSections(ps,ids,occupied,Quad,XY,new[]{mouth});Assert.IsTrue(allowed.Passed,allowed.Reason);
   var blocked=StructureProxyApertureGuard.CertifySourceSections(ps,ids,Rectangle(-.25f,1.6f,.25f,1.8f),Quad,XY,new[]{mouth});Assert.IsFalse(blocked.Passed);StringAssert.Contains("section",blocked.Reason);
  }
  [Test] public void FullyOccupiedSourceEnvelopeCannotClaimAnOpenMouth(){
   Rim(out var p,out var ix,out var mouth);var ps=new List<Vector3>(p);ps.AddRange(new[]{p[0],p[3],p[7],p[4]});var ids=new List<int>(ix);foreach(int i in Quad)ids.Add(i+8);
   var result=StructureProxyApertureGuard.CertifySourceSections(ps,ids,ps,new int[0],XY,new[]{mouth});Assert.IsFalse(result.Passed);StringAssert.Contains("occupied",result.Reason);
  }
  [Test] public void SourceSectionSegmentBarrierIsOccupiedButBothAdjacentClearCellsStayProtected(){
   Rim(out var p,out var ix,out var mouth);var barrier=new[]{new Vector3(-.5f,1.5f,-1),new Vector3(.5f,1.5f,1),new Vector3(.5f,1.5f,-1)};var ps=new List<Vector3>(p);ps.AddRange(barrier);var ids=new List<int>(ix);ids.AddRange(new[]{8,9,10});
   var allowed=StructureProxyApertureGuard.CertifySourceSections(ps,ids,barrier,new[]{0,1,2},XY,new[]{mouth});Assert.IsTrue(allowed.Passed,allowed.Reason);
   Assert.IsFalse(StructureProxyApertureGuard.CertifySourceSections(ps,ids,Rectangle(-.25f,1.6f,.25f,1.8f),Quad,XY,new[]{mouth}).Passed);
   Assert.IsFalse(StructureProxyApertureGuard.CertifySourceSections(ps,ids,Rectangle(-.25f,1.2f,.25f,1.4f),Quad,XY,new[]{mouth}).Passed);
  }
 }
}

