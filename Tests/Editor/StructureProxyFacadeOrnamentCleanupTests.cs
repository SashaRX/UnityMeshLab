using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyFacadeOrnamentCleanupTests
    {
        sealed class Fixture
        {
            internal readonly List<Vector3> P=new List<Vector3>();internal readonly List<int> Owners=new List<int>();internal readonly List<int> Local=new List<int>();
            internal readonly List<string> Ids=new List<string>(),Kinds=new List<string>();internal readonly List<int[]> Claims=new List<int[]>();internal readonly List<Vector3[]> Output=new List<Vector3[]>();
            internal StructureProxyInput Source;internal StructureProxyResult Current;internal StructureProxySettings Policy=new StructureProxySettings();
            internal void Add(string id,string kind,Vector3[] points,int owner,Vector3[] current=null)
            {
                int first=Owners.Count,local=Owners.Count(x=>x==owner);P.AddRange(points);Owners.AddRange(Enumerable.Repeat(owner,points.Length/3));Local.AddRange(Enumerable.Range(local,points.Length/3));Ids.Add(id);Kinds.Add(kind);Claims.Add(Enumerable.Range(first,points.Length/3).Select(i=>i+100).ToArray());Output.Add(current??points);
            }
            internal void Finish(bool repeat=false)
            {
                Source=new StructureProxyInput{Positions=P.ToArray(),Indices=Enumerable.Range(0,P.Count).ToArray(),SourceTriangleIds=Enumerable.Range(100,Owners.Count).ToArray(),FaceOwners=Owners.ToArray(),FaceLocalTriangleIds=Local.ToArray(),Nodes=new StructureProxySourceNode[4],Owners=Enumerable.Range(0,4).Select(i=>new StructureProxySourceOwner{NodeId=i,SourceMeshId=repeat&&i>0?"repeated":"mesh"+i,GeometrySignature=repeat&&i>0?"identical":"geometry"+i,LocalToCapture=Matrix4x4.Translate(i==2&&repeat?new Vector3(10,0,0):Vector3.zero)}).ToArray()};
                var p=Output.SelectMany(x=>x).ToArray();Current=new StructureProxyResult{Positions=p,Indices=Enumerable.Range(0,p.Length).ToArray(),SourceTriangles=Owners.Count,TrianglePatchIds=Output.SelectMany((o,i)=>Enumerable.Repeat(Ids[i],o.Length/3)).ToArray(),Patches=Ids.Select((id,i)=>new StructureProxyPatchReport{Id=id,GeometryKind=Kinds[i],Normal=Vector3.forward,OutputTriangles=Output[i].Length/3,SourceTriangles=Claims[i].Length}).ToArray(),PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=Claims.ToArray(),PatchOwnerIds=Claims.Select(c=>c.Select(id=>Owners[id-100]).Distinct().ToArray()).ToArray()}};
            }
        }
        static Vector3[] Quad(float x0,float x1,float y0,float y1,float z)=>new[]{new Vector3(x0,y0,z),new Vector3(x1,y0,z),new Vector3(x1,y1,z),new Vector3(x0,y0,z),new Vector3(x1,y1,z),new Vector3(x0,y1,z)};
        static Fixture Make(float reach=.15f,float height=2.95f,float width=2,bool splitBacking=false,bool repeat=false)
        {
            var f=new Fixture();f.Add("wall","OpaquePersistentFacade",Quad(0,20,0,splitBacking?4:17,0),0);if(splitBacking)f.Add("wall-upper","OpaquePersistentFacade",Quad(0,20,4,17,0),0);var q=Quad(2,2+width,1,1+height,reach);f.Add("detail","SourceSupportedEnvelopePlane",q,1);if(repeat)f.Add("twin","SourceSupportedEnvelopePlane",q.Select(p=>p+new Vector3(10,0,0)).ToArray(),2);f.Finish(repeat);return f;
        }
        static bool Run(Fixture f,out StructureProxyFacadeOrnamentCleanup.Candidate candidate,out StructureProxyFacadeOrnamentCleanup.Report report,StructureProxyFacadeOrnamentCleanup.Options options=null,CancellationToken token=default)=>StructureProxyFacadeOrnamentCleanup.TryBuild(f.Source,f.Current,f.Policy,options??new StructureProxyFacadeOrnamentCleanup.Options{Enabled=true},token,out candidate,out report);
        [Test] public void ThinDetailUsesArchitecturalFacadeHeightNotLowerTierHeight()
        {
            var f=Make(splitBacking:true);Assert.IsTrue(Run(f,out var c,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);Assert.AreEqual(4,c.Result.TriangleCount);Assert.IsTrue(r.Decisions.Any(d=>d.OwnerId==1&&d.Role=="ThinFacadeDetail"));Assert.IsTrue(c.Result.TrianglePatchIds.All(id=>id.StartsWith("wall")));
        }
        [Test] public void ThinHorizontalBandHasItsOwnBoundedReachButDeepBalconyFails()
        {
            var f=Make(1.4f,.75f,8);Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);f=Make(3,.75f,8);Assert.IsTrue(Run(f,out _,out r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void FiniteBackingHoleNeverBecomesInfinitePlaneSupport()
        {
            var f=new Fixture();f.Add("left","OpaquePersistentFacade",Quad(0,2,0,17,0),0);f.Add("right","OpaquePersistentFacade",Quad(4,20,0,17,0),0);f.Add("detail","SourceSupportedEnvelopePlane",Quad(2.1f,3.9f,1,3.9f,.1f),1);f.Finish();Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void MixedPatchKeepsUnbackedOutsideTriangleAndAllSupportClaims()
        {
            var f=Make();var extra=Quad(21,22,1,2,.1f).Take(3).ToArray();f.Output[1]=f.Output[1].Concat(extra).ToArray();f.Finish();Assert.IsTrue(Run(f,out var c,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);Assert.AreEqual(3,c.Result.TriangleCount);int record=Array.FindIndex(c.Result.Patches,p=>p.Id=="detail");CollectionAssert.AreEqual(f.Claims[1],c.Result.PersistentEvidence.PatchSourceTriangleIds[record]);CollectionAssert.AreEqual(extra,c.Result.Positions.Skip(6).ToArray());
        }
        [Test] public void CompleteRetirementTransfersSupportWithoutDeletingBacking()
        {
            var f=Make();Assert.IsTrue(Run(f,out var c,out var r),r.Conflict);CollectionAssert.AreEquivalent(f.Source.SourceTriangleIds,c.Result.PersistentEvidence.PatchSourceTriangleIds[0]);CollectionAssert.AreEqual(f.Output[0],c.Result.Positions);CollectionAssert.AreEqual(new[]{0,1},c.OriginalCurrentTriangleIds);
        }
        [Test] public void GeneratedOrExplicitlyImmutableDetailsStayExact()
        {
            var f=Make();f.Kinds[1]="MajorSupport";f.Finish();Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);f=Make();Assert.IsTrue(Run(f,out _,out r,new StructureProxyFacadeOrnamentCleanup.Options{Enabled=true,ImmutableCurrentTriangleIds=new[]{2,3}}),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void ProtectedRepeatNeedsExplicitRefinementAndIndependentStrictBacking()
        {
            var f=Make(repeat:true);f.Policy.Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(3,2.5f,.15f),new Vector3(3,4,.4f))}};Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(0,r.RefinedProtectedTriangles);Assert.AreEqual(2,r.RetiredTriangles);Assert.IsTrue(Run(f,out var c,out r,new StructureProxyFacadeOrnamentCleanup.Options{Enabled=true,RefineProtectionForRepeatedOrnaments=true}),r.Conflict);Assert.AreEqual(2,r.RefinedProtectedTriangles);Assert.AreEqual(4,r.RetiredTriangles);Assert.AreEqual(1,c.ProtectionEvidence.Length);Assert.IsTrue(r.Retirements.All(x=>x.SourceMembershipAccepted&&x.FiniteBackingCoverageAccepted));
        }
        [Test] public void ChangedRepeatedGeometryAndExplicitExclusionNeverExempt()
        {
            var f=Make(repeat:true);f.Policy.Regions=new[]{new StructureProxyRegion{ExcludeGeometry=true,Bounds=new Bounds(new Vector3(3,2.5f,.15f),new Vector3(3,4,.4f))}};Assert.IsTrue(Run(f,out _,out var r,new StructureProxyFacadeOrnamentCleanup.Options{Enabled=true,RefineProtectionForRepeatedOrnaments=true}),r.Conflict);Assert.AreEqual(0,r.RefinedProtectedTriangles);
        }
        [Test] public void MildlyWarpedActualBackingChargesItsMeasuredResidual()
        {
            var f=Make();f.Output[0]=f.Output[0].Select(p=>p+new Vector3(0,0,p.x>.1f?.006f:0)).ToArray();f.Finish();Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);Assert.Greater(r.Decisions.Single(d=>d.OwnerId==1&&d.Selected).MaximumBackingPlaneResidual,0);Assert.Less(r.Decisions.Single(d=>d.OwnerId==1&&d.Selected).MaximumBackingPlaneResidual,.025f);
        }
        [Test] public void ExcessivelyWarpedBackingCannotBecomeAnInventedSupportPlane()
        {
            var f=Make();f.Output[0]=f.Output[0].Select(p=>p+new Vector3(0,0,p.x>.1f?.2f:0)).ToArray();f.Finish();Assert.IsFalse(Run(f,out var c,out _));Assert.IsNull(c);
        }
        [Test] public void SourceShapeAloneDoesNotAuthorizeFartherCurrentProjection()
        {
            var f=Make(1.4f,.75f,8);f.Output[1]=f.Output[1].Select(p=>p+new Vector3(0,0,.2f)).ToArray();f.Finish();Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void ReservedStructuralSourceAndUnjoinedEdgeOverflowStayExact()
        {
            var f=Make();Assert.IsTrue(Run(f,out _,out var r,new StructureProxyFacadeOrnamentCleanup.Options{Enabled=true,ReservedSourceTriangleIds=f.Claims[1]}),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);f=Make(.1f,.75f,8);f.Output[1]=f.Output[1].Select(p=>p-new Vector3(2.1f,0,0)).ToArray();f.Finish();Assert.IsTrue(Run(f,out _,out r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void CapturedUpAndRigidCoordinatePermutationDoNotChangeRetirement()
        {
            var f=Make();Func<Vector3,Vector3> map=p=>new Vector3(p.z,p.x,p.y);f.Source.Positions=f.Source.Positions.Select(map).ToArray();f.Source.Up=Vector3.forward;f.Current.Positions=f.Current.Positions.Select(map).ToArray();foreach(var patch in f.Current.Patches)patch.Normal=Vector3.right;Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);
        }
        [Test] public void GeometricFitWithoutMatchingSourceClaimsCannotAuthorizeDeletion()
        {
            var f=Make();f.Current.PersistentEvidence.PatchSourceTriangleIds[1]=f.Claims[0];Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void IntersectingOtherOwnerSourceClaimsKeepAnAmbiguousCurrentTriangle()
        {
            var f=Make();f.Add("competing","SourceSupportedEnvelopePlane",new[]{new Vector3(-10,0,.15f),new Vector3(30,0,.15f),new Vector3(0,30,.15f)},3,Array.Empty<Vector3>());f.Claims[1]=f.Claims[1].Concat(f.Claims[2]).ToArray();f.Finish();Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void AdjacentSourceBandDomainsCoverAWholeCurrentTriangleAcrossTheirSeam()
        {
            var f=new Fixture();f.Add("wall","OpaquePersistentFacade",Quad(0,20,0,17,0),0);f.Add("band","SourceSupportedEnvelopePlane",Quad(2,6,5,5.75f,1.4f),1,Quad(2,10,5,5.75f,1.4f));f.Add("right-source","SourceSupportedEnvelopePlane",Quad(6,10,5,5.75f,1.4f),2,Array.Empty<Vector3>());f.Claims[1]=f.Claims[1].Concat(f.Claims[2]).ToArray();f.Finish();Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);Assert.IsTrue(r.Decisions.Any(d=>d.Id.StartsWith("joined-")&&d.RetiredCurrentTriangles==2&&d.OwnerIds.Length==2));
        }
        [Test] public void DistantUnclassifiedProtectedClaimsKeepMixedPatchExact()
        {
            var f=Make();f.Add("uncertain-source","SourceSupportedEnvelopePlane",Quad(30,31,1,12,.15f),3,Array.Empty<Vector3>());f.Claims[1]=f.Claims[1].Concat(f.Claims[2]).ToArray();f.Finish();f.Policy.Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(30.5f,6,.15f),new Vector3(2,14,1))}};Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(0,r.RetiredTriangles);
        }
        [Test] public void OnlyFiniteBackedFacesOfAnUnprotectedOrnamentalSourceCanRetire()
        {
            var f=new Fixture();f.Add("wall","OpaquePersistentFacade",Quad(0,20,0,17,0),0);var inside=Quad(19.5f,19.8f,2,12,.1f);var outside=Quad(20.5f,20.8f,2,12,.1f);f.Add("strip","SourceSupportedEnvelopePlane",inside.Concat(outside).ToArray(),1);f.Finish();Assert.IsTrue(Run(f,out var c,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);Assert.AreEqual(4,c.Result.TriangleCount);Assert.IsTrue(r.Decisions.Any(d=>d.Selected&&!d.CompleteOwner));CollectionAssert.AreEqual(outside,c.Result.Positions.Skip(6).ToArray());
        }
        [Test] public void DisconnectedLegacyOpaqueStripsCannotMakeThemselvesImmutableBackings()
        {
            var f=new Fixture();f.Add("wall","OpaquePersistentFacade",Quad(0,20,0,17,0),0);var strips=Quad(2,2.5f,2,2.3f,.1f).Concat(Quad(2,2.5f,10,10.3f,.1f)).ToArray();f.Add("strips","OpaquePersistentFacade",strips,1);f.Finish();Assert.IsTrue(Run(f,out _,out var r),r.Conflict);Assert.AreEqual(4,r.RetiredTriangles);
        }
        [Test] public void DisconnectedCoherentWallComponentsRemainFiniteBackingsWithoutFillingTheirGap()
        {
            var f=new Fixture();f.Add("wall","OpaquePersistentFacade",Quad(0,5,0,17,0).Concat(Quad(12,20,0,17,0)).ToArray(),0);f.Add("inside","SourceSupportedEnvelopePlane",Quad(2,4,1,3.9f,.1f),1);f.Add("in-gap","SourceSupportedEnvelopePlane",Quad(7,9,1,3.9f,.1f),2);f.Finish();Assert.IsTrue(Run(f,out var c,out var r),r.Conflict);Assert.AreEqual(2,r.RetiredTriangles);Assert.IsTrue(c.Result.TrianglePatchIds.Contains("in-gap"));Assert.AreEqual(4,c.Result.TrianglePatchIds.Count(id=>id=="wall"));
        }
        [Test] public void MissingOptInWorkExhaustionAndCancellationPublishNoPartialMesh()
        {
            var f=Make();Assert.IsFalse(Run(f,out var c,out _,new StructureProxyFacadeOrnamentCleanup.Options()));Assert.IsNull(c);Assert.IsFalse(Run(f,out c,out _,new StructureProxyFacadeOrnamentCleanup.Options{Enabled=true,MaximumWork=1}));Assert.IsNull(c);using(var token=new CancellationTokenSource()){token.Cancel();Assert.Throws<OperationCanceledException>(()=>Run(f,out _,out _,token:token.Token));}
        }
    }
}
