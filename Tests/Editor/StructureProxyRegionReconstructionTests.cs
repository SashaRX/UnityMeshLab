using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using R=SashaRX.UnityMeshLab.StructureProxyRegionReconstruction;
using C=SashaRX.UnityMeshLab.StructureProxyConvexRegionClipper;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyRegionReconstructionTests
    {
        static readonly Vector3[] Cube={new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(1,0,1),new Vector3(0,0,1),new Vector3(0,1,0),new Vector3(1,1,0),new Vector3(1,1,1),new Vector3(0,1,1)};
        static readonly int[] Ix={0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7};
        static StructureProxyInput Source(Vector3[] tri)=>new StructureProxyInput{Positions=Cube.Concat(tri).ToArray(),Indices=Ix.Concat(new[]{8,9,10}).ToArray(),FaceOwners=Enumerable.Repeat(0,12).Append(1).ToArray(),SourceTriangleIds=Enumerable.Range(0,13).ToArray()};
        static R.Mesh Current(Vector3[] tri,bool generated=false)=>new R.Mesh{Positions=tri,Indices=new[]{0,1,2},TrianglePatches=new[]{0},Patches=new[]{new R.Patch{Id="legacy",Kind="test",Sources=new[]{12},Owners=new[]{1},Generated=generated}}};
        static R.Part Part()=>new R.Part{Id="new-box",Kind="test",Positions=Cube,Indices=Ix,SourceTriangleIds=Enumerable.Range(0,12).ToArray()};
        static R.Region Region(bool selected=false,float top=1)=>new R.Region{Id="region",Selection=C.FromPrism("mask",Cube.Take(4).ToArray(),Vector3.up,0,top),SelectedSourceTriangleIds=Enumerable.Range(0,selected?13:12).ToArray()};
        static R.Options Options()=>new R.Options{Enabled=true,DiagnosticOnly=true,RestoreMissingSourceParts=true};
        static Vector3[] Crossing()=>new[]{new Vector3(-1,.5f,.2f),new Vector3(.5f,.5f,.2f),new Vector3(.5f,.5f,.8f)};
        static bool Run(Vector3[] tri,R.Options o,out R.Candidate c,out R.Report r,R.Mesh current=null,R.Region region=null,StructureProxySettings policy=null)=>R.TryReplace(Source(tri),current??Current(tri),new[]{region??Region()},new[]{Part()},policy??new StructureProxySettings(),o,CancellationToken.None,out c,out r);
        [Test] public void MixedLegacyTriangleIsClippedOnlyWithinNewSolid()
        {var tri=Crossing();Assert.IsTrue(Run(tri,Options(),out var c,out var r),r.Conflict);Assert.AreEqual(1,r.SplitCurrentTriangles);Assert.Greater(r.StrictRemovedFragments,0);Assert.Greater(r.RetainedFragmentTriangles,0);Assert.AreEqual(12,r.AddedTriangles);Assert.Less(r.AreaResidual,1e-6);Assert.IsTrue(c.Result.Positions.Contains(tri[0]));CollectionAssert.AreEqual(new[]{12},c.Result.Patches[0].Sources);}
        [Test] public void SelectionEnvelopeDoesNotEraseEmptySpace()
        {var tri=new[]{new Vector3(.2f,1.2f,.2f),new Vector3(.8f,1.2f,.2f),new Vector3(.2f,1.2f,.8f)};Assert.IsTrue(Run(tri,Options(),out var c,out var r,region:Region(false,2)),r.Conflict);Assert.AreEqual(0,r.FullyRemovedCurrentTriangles);Assert.AreEqual(1,r.UnchangedCurrentTriangles);Assert.AreEqual(0,r.RemovedCurrentArea);}
        [Test] public void ProtectedCrossingTriangleRemainsBitIdentical()
        {var tri=Crossing();var policy=new StructureProxySettings{Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(-.8f,.5f,.2f),new Vector3(.1f,.1f,.1f))}}};Assert.IsTrue(Run(tri,Options(),out var c,out var r,policy:policy),r.Conflict);Assert.AreEqual(1,r.ProtectedTrianglesRetained);CollectionAssert.AreEqual(tri,c.Result.Indices.Take(3).Select(i=>c.Result.Positions[i]).ToArray());}
        [Test] public void GeneratedWallAssociationNeverDeletesWall()
        {var tri=Crossing();Assert.IsTrue(Run(tri,Options(),out var c,out var r,current:Current(tri,true)),r.Conflict);Assert.AreEqual(1,r.GeneratedTrianglesRetained);CollectionAssert.AreEqual(tri,c.Result.Indices.Take(3).Select(i=>c.Result.Positions[i]).ToArray());}
        [Test] public void ExplicitImmutableRoofTriangleRemainsExact()
        {var tri=Crossing();var o=Options();o.ImmutableCurrentTriangles=new[]{0};Assert.IsTrue(Run(tri,o,out var c,out var r),r.Conflict);Assert.AreEqual(1,r.ImmutableTrianglesRetained);CollectionAssert.AreEqual(tri,c.Result.Indices.Take(3).Select(i=>c.Result.Positions[i]).ToArray());}
        [Test] public void MissingCurrentSourcePartNeedsExplicitRestorationOptIn()
        {var tri=Crossing();var o=Options();o.RestoreMissingSourceParts=false;Assert.IsFalse(Run(tri,o,out _,out var r));Assert.That(r.Conflict,Does.Contain("restoration"));}
        [Test] public void SelectedProfileCoarseningUsesBoundedAllowance()
        {var tri=new[]{new Vector3(.2f,1.2f,.2f),new Vector3(.8f,1.2f,.2f),new Vector3(.2f,1.2f,.8f)};Assert.IsTrue(Run(tri,Options(),out var c,out var r,region:Region(true,1.5f)),r.Conflict);Assert.AreEqual(1,r.FullyRemovedCurrentTriangles);Assert.Greater(r.ProfileRemovedFragments,0);Assert.AreEqual(.2,r.MaximumSelectedSourceDistance,1e-6);Assert.Contains(12,r.TransferredSupportSourceTriangleIds);Assert.Contains(12,c.Result.Patches.Last().Sources);}
        [Test] public void LargeSelectedProjectionIsRetainedOutsideProfileBound()
        {var tri=new[]{new Vector3(.2f,2,.2f),new Vector3(.8f,2,.2f),new Vector3(.2f,2,.8f)};Assert.IsTrue(Run(tri,Options(),out var c,out var r,region:Region(true,2.5f)),r.Conflict);Assert.AreEqual(1,r.SourceBoundRejectedRegions);Assert.AreEqual(1,r.UnchangedCurrentTriangles);Assert.AreEqual(0,r.RemovedCurrentArea);}
        [Test] public void CallerCoverageCellCannotAuthorizeUnsupportedDeletion()
        {var tri=Crossing();var region=Region();region.CoverageSolids=new[]{C.FromPrism("unsupported",Cube.Take(4).ToArray(),Vector3.up,0,1)};Assert.IsFalse(Run(tri,Options(),out var candidate,out var report,region:region));Assert.IsNull(candidate);Assert.That(report.Conflict,Does.Contain("Caller-supplied coverage"));Assert.AreEqual(0,report.RemovedCurrentArea);}
        [Test] public void CoplanarTetrahedronCannotEraseDistantCoplanarSelectedTriangle()
        {
            var flat=new[]{new Vector3(0,.5f,0),new Vector3(1,.5f,0),new Vector3(1,.5f,1),new Vector3(0,.5f,1)};var far=new[]{new Vector3(5,.5f,.1f),new Vector3(6,.5f,.1f),new Vector3(5,.5f,.8f)};var ix=new[]{0,1,2,0,3,1,0,2,3,1,3,2};
            var source=new StructureProxyInput{Positions=flat.Concat(far).ToArray(),Indices=ix.Concat(new[]{4,5,6}).ToArray(),SourceTriangleIds=new[]{0,1,2,3,4},FaceOwners=new[]{0,0,0,0,1}};
            var current=Current(far);current.Patches[0].Sources=new[]{4};var region=new R.Region{Id="broad",Selection=C.FromPrism("broad",new[]{new Vector3(-1,0,-1),new Vector3(7,0,-1),new Vector3(7,0,2),new Vector3(-1,0,2)},Vector3.up,0,1),SelectedSourceTriangleIds=new[]{0,1,2,3,4}};
            var part=new R.Part{Id="flat",Kind="test",Positions=flat,Indices=ix,SourceTriangleIds=new[]{0,1,2,3}};
            Assert.IsTrue(R.TryReplace(source,current,new[]{region},new[]{part},new StructureProxySettings(),Options(),CancellationToken.None,out var candidate,out var report),report.Conflict);Assert.AreEqual(1,report.UnchangedCurrentTriangles);Assert.AreEqual(0,report.RemovedCurrentArea);Assert.AreEqual(1,report.SourceBoundRejectedRegions);CollectionAssert.AreEqual(far,candidate.Result.Indices.Take(3).Select(i=>candidate.Result.Positions[i]).ToArray());
        }
        [Test] public void RequiredSourceBoundsRejectWholeProposalBeforeAnyAppend()
        {var tri=new[]{new Vector3(.2f,2,.2f),new Vector3(.8f,2,.2f),new Vector3(.2f,2,.8f)};var options=Options();options.RequireAllSelectedSourceBounds=true;Assert.IsFalse(Run(tri,options,out var candidate,out var report,region:Region(true,2.5f)));Assert.IsNull(candidate);Assert.AreEqual(0,report.RemovedCurrentArea);Assert.AreEqual(0,report.AddedTriangles);Assert.That(report.Conflict,Does.Contain("proposal-only"));}
        [Test] public void NewPartCannotCrossProtectedRegion()
        {var policy=new StructureProxySettings{Regions=new[]{new StructureProxyRegion{ProtectOpenings=true,Bounds=new Bounds(new Vector3(.5f,1,.5f),new Vector3(.1f,.1f,.1f))}}};Assert.IsFalse(Run(Crossing(),Options(),out _,out var r,policy:policy));Assert.That(r.Conflict,Does.Contain("protection"));}
        [Test] public void NewPartMustStayWithinSourceSelectionMasks()
        {var region=Region();region.Selection=C.FromPrism("too-small",Cube.Take(4).ToArray(),Vector3.up,0,.5f);Assert.IsFalse(Run(Crossing(),Options(),out _,out var r,region:region));Assert.That(r.Conflict,Does.Contain("selection"));}
    }
}


