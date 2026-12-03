using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyMajorRoofScaffoldTests
    {
        static Vector3[] Ring(float y=4) => new[]{new Vector3(-5,y,-3),new Vector3(-5,y,3),new Vector3(5,y,3),new Vector3(5,y,-3)};
        static StructureProxyInput Hip()
        {
            var p=Ring(5).Concat(new[]{new Vector3(-2,7,0),new Vector3(2,7,0)}).ToArray();
            var ix=new[]{0,1,4,1,2,5,1,5,4,2,3,5,3,0,4,3,4,5};
            return new StructureProxyInput{Positions=p,Indices=ix,Up=Vector3.up,FaceOwners=new[]{0,1,1,2,3,3},SourceTriangleIds=Enumerable.Range(101,6).ToArray(),Owners=new StructureProxySourceOwner[4]};
        }
        static StructureProxyMajorRoofScaffold.Options Options() => new StructureProxyMajorRoofScaffold.Options{Enabled=true,DiagnosticOnly=true,BuildCornice=false};
        static bool Build(StructureProxyInput input,Vector3[] ring,out StructureProxyMajorRoofScaffold.Candidate candidate,out StructureProxyMajorRoofScaffold.Report report,StructureProxySettings policy=null,StructureProxyMajorRoofScaffold.Options options=null)
            => StructureProxyMajorRoofScaffold.TryBuild(input,ring,policy??new StructureProxySettings(),options??Options(),CancellationToken.None,out candidate,out report);

        [Test] public void FourSourceSlopesBecomeSixSharedVerticesAndSixTriangles()
        {
            var source=Hip();var sourceBefore=(Vector3[])source.Positions.Clone();
            Assert.IsTrue(Build(source,Ring(),out var candidate,out var report),report.Conflict);
            Assert.AreEqual(4,report.RoofPlanes);Assert.AreEqual(6,candidate.Indices.Length/3);Assert.AreEqual(6,candidate.Positions.Length);
            Assert.AreEqual(4,report.BoundaryEdges);Assert.AreEqual(0,report.NonManifoldEdges);Assert.IsTrue(report.SharedRidgeEdges);
            CollectionAssert.AreEqual(sourceBefore,source.Positions);CollectionAssert.AreEqual(Enumerable.Range(101,6),candidate.Parts.Single().SourceTriangleIds);
            Assert.IsFalse(report.RawSourceEquivalent);Assert.IsFalse(report.GlobalWatertightnessProven);
        }
        [Test] public void OverhangingRoofConnectsEveryWallTopEdgeWithoutInventingSourceClaims()
        {
            var ring=Ring();for(int i=0;i<ring.Length;i++){ring[i].x*=.9f;ring[i].z*=.9f;}
            var options=Options();options.BuildCornice=true;
            Assert.IsTrue(Build(Hip(),ring,out var candidate,out var report,options:options),report.Conflict);
            Assert.AreEqual(4,report.BoundaryEdges);Assert.AreEqual(0,report.NonManifoldEdges);Assert.AreEqual(8,report.UnattributedClosureTriangles);
            var counts=new Dictionary<string,int>();
            for(int i=0;i<candidate.Indices.Length;i+=3)for(int e=0;e<3;e++){
                int a=candidate.Indices[i+e],b=candidate.Indices[i+(e+1)%3];string key=Math.Min(a,b)+":"+Math.Max(a,b);counts.TryGetValue(key,out int count);counts[key]=count+1;
            }
            foreach(var p in ring)Assert.IsTrue(candidate.Positions.Any(v=>v.Equals(p)),"Every exact wall corner must be reused.");
            foreach(var p in candidate.EaveRing)Assert.IsTrue(candidate.Positions.Any(v=>v.Equals(p)),"Every exact eave corner must be reused.");
            Assert.AreEqual(4,counts.Count(p=>p.Value==1));Assert.IsTrue(candidate.Parts.Single(p=>p.Kind=="MajorEaveClosure").SourceTriangleIds.Length==0);
        }
        [Test] public void NearbySourcePlaneFitsAreJointlyRefittedToOneSharedEaveRing()
        {
            var source=Hip();var points=new List<Vector3>();
            for(int face=0;face<source.Indices.Length/3;face++)for(int j=0;j<3;j++){
                var p=source.Positions[source.Indices[face*3+j]];if(source.FaceOwners[face]==0||source.FaceOwners[face]==2)p.y+=.001f;points.Add(p);
            }
            source.Positions=points.ToArray();source.Indices=Enumerable.Range(0,points.Count).ToArray();
            Assert.IsTrue(Build(source,Ring(),out var candidate,out var report),report.Conflict);
            Assert.AreEqual(6,candidate.Indices.Length/3);Assert.AreEqual(6,candidate.Positions.Length);Assert.AreEqual(4,report.BoundaryEdges);
            Assert.IsTrue(report.SharedEavePlaneRefit);Assert.That(report.MaximumSharedEaveRefit,Is.GreaterThan(0).And.LessThan(.01));
        }
        [Test] public void RotatingCaptureAndUpDoesNotChangeHipTopology()
        {
            var source=Hip();var rotate=Quaternion.Euler(22,41,17);source.Positions=source.Positions.Select(p=>rotate*p).ToArray();source.Up=rotate*Vector3.up;
            Assert.IsTrue(Build(source,Ring().Select(p=>rotate*p).ToArray(),out var candidate,out var report),report.Conflict);
            Assert.AreEqual(6,candidate.Indices.Length/3);Assert.AreEqual(6,candidate.Positions.Length);Assert.AreEqual(4,report.BoundaryEdges);
        }
        [Test] public void NonconvexFootprintCannotBeReplacedByGlobalHipEnvelope()
        {
            var ring=new[]{new Vector3(-5,4,-3),new Vector3(-5,4,3),new Vector3(0,4,3),new Vector3(0,4,0),new Vector3(5,4,0),new Vector3(5,4,-3)};
            Assert.IsFalse(Build(Hip(),ring,out var candidate,out var report));Assert.IsNull(candidate);Assert.That(report.RoofDecision,Does.Contain("convex"));
        }
        [Test] public void ProtectedRoofRemainsUnchangedAndUnselected()
        {
            var policy=new StructureProxySettings{Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(0,6,0),new Vector3(3,3,3))}}};
            Assert.IsFalse(Build(Hip(),Ring(),out var candidate,out var report,policy));Assert.IsNull(candidate);Assert.That(report.RoofDecision,Does.Contain("protection"));
        }
        [Test] public void DetachedDiagnosticOptInIsRequired()
        {
            var options=Options();options.DiagnosticOnly=false;Assert.IsFalse(Build(Hip(),Ring(),out _,out var report,options:options));Assert.That(report.Conflict,Does.Contain("diagnostic"));
            options.DiagnosticOnly=true;options.Enabled=false;Assert.IsFalse(Build(Hip(),Ring(),out _,out _,options:options));
        }
        [Test] public void MissingStableSourceClaimsAndWorkExhaustionFailAtomically()
        {
            var input=Hip();input.SourceTriangleIds=null;Assert.IsFalse(Build(input,Ring(),out var candidate,out _));Assert.IsNull(candidate);
            Assert.IsFalse(Build(Hip(),Ring(),out candidate,out _,new StructureProxySettings{MaxPlaneComparisons=1}));Assert.IsNull(candidate);
        }
        [Test] public void NoPlaneReductionOrSourceWindingAssumptionIsHiddenInErrorReport()
        {
            Assert.IsTrue(Build(Hip(),Ring(),out _,out var report),report.Conflict);
            Assert.That(report.SampledSourceToCandidateMaximum,Is.LessThan(1e-4));Assert.That(report.SampledCandidateToSourceMaximum,Is.LessThan(1e-4));
            Assert.That(report.SourceDistanceScope,Does.Contain("sample"));
        }
    }
}


