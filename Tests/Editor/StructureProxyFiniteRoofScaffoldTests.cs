using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyFiniteRoofScaffoldTests
    {
        static StructureProxyInput Source()
        {
            // One concave six-corner roof, with two interior fan centers; never a convex hull.
            var p=new[]{new Vector3(0,5,0),new Vector3(4,5,0),new Vector3(4,5,1),new Vector3(1,5,1),new Vector3(1,5,4),new Vector3(0,5,4),new Vector3(.5f,5,2),new Vector3(2,5,.5f)};
            var ix=new[]{0,7,1,1,7,2,2,7,3,3,7,0,0,6,3,3,6,4,4,6,5,5,6,0};
            return new StructureProxyInput{Positions=p,Indices=ix,Up=Vector3.up,FaceOwners=new int[8],SourceTriangleIds=Enumerable.Range(0,8).ToArray()};
        }
        static StructureProxyResult Current(StructureProxyInput source)=>new StructureProxyResult{Positions=source.Positions,Indices=source.Indices,TrianglePatchIds=Enumerable.Repeat("roof",source.Indices.Length/3).ToArray(),Patches=new[]{new StructureProxyPatchReport{Id="roof",Normal=Vector3.up}},PersistentEvidence=new StructureProxyPersistentReport{PatchOwnerIds=new[]{new[]{0}},PatchSourceTriangleIds=new[]{source.SourceTriangleIds}}};
        static StructureProxyFiniteRoofScaffold.Options Options()=>new StructureProxyFiniteRoofScaffold.Options{Enabled=true,DiagnosticOnly=true,MinimumRoofHeightFraction=0,MinimumOwnerAreaFraction=0};
        [Test] public void ConcaveRoofRemovesFanCentersWithoutFillingCourtyard()
        {
            var input=Source();Assert.IsTrue(StructureProxyFiniteRoofScaffold.TryBuild(input,Current(input),new StructureProxySettings(),Options(),CancellationToken.None,out var candidate,out var report),report.Conflict);
            Assert.AreEqual(4,candidate.Indices.Length/3);Assert.AreEqual(6,candidate.Positions.Length);Assert.AreEqual(0,report.ProtectedTrianglesChanged);Assert.That(report.ProjectedAreaChange,Is.LessThan(1e-5));
        }
        [Test] public void ProtectedOwnerIsNeverRebuiltOrCapped()
        {
            var input=Source();var policy=new StructureProxySettings{Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(1,5,1),Vector3.one)}}};
            Assert.IsFalse(StructureProxyFiniteRoofScaffold.TryBuild(input,Current(input),policy,Options(),CancellationToken.None,out var candidate,out var report));Assert.IsNull(candidate);Assert.AreEqual(1,report.ProtectedOwners);
        }
        [Test] public void DiagnosticOptInAndCompleteCurrentClaimsAreRequired()
        {
            var input=Source();var options=Options();options.DiagnosticOnly=false;
            Assert.IsFalse(StructureProxyFiniteRoofScaffold.TryBuild(input,Current(input),new StructureProxySettings(),options,CancellationToken.None,out _,out _));
            var current=Current(input);current.PersistentEvidence=null;Assert.IsFalse(StructureProxyFiniteRoofScaffold.TryBuild(input,current,new StructureProxySettings(),Options(),CancellationToken.None,out _,out _));
        }
    }
}
