using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyOpenCorniceScaffoldTests
    {
        static StructureProxyInput Source()
        {
            var p = new[] { new Vector3(-.5f,5,-.5f),new Vector3(4.5f,5,-.5f),new Vector3(4.5f,6,4.5f),new Vector3(-.5f,6,4.5f),
                new Vector3(0,4,0),new Vector3(4,4,0),new Vector3(4,4,-.5f),new Vector3(0,4,-.5f),new Vector3(0,5,-.5f),new Vector3(4,5,-.5f) };
            var ix = new[] {0,3,2,0,2,1,4,5,6,4,6,7,7,6,9,7,9,8};
            return new StructureProxyInput { Positions=p,Indices=ix,FaceOwners=new[]{0,0,1,1,1,1},SourceTriangleIds=Enumerable.Range(0,6).ToArray(),Up=Vector3.up };
        }
        static StructureProxyResult Current(StructureProxyInput s) => new StructureProxyResult
        {
            Positions=s.Positions,Indices=s.Indices,TrianglePatchIds=new[]{"roof","roof","cornice","cornice","cornice","cornice"},
            Patches=new[]{new StructureProxyPatchReport{Id="roof"},new StructureProxyPatchReport{Id="cornice"}},
            PersistentEvidence=new StructureProxyPersistentReport{PatchOwnerIds=new[]{new[]{0},new[]{1}},PatchSourceTriangleIds=new[]{new[]{0,1},new[]{2,3,4,5}}}
        };
        static StructureProxyOpenCorniceScaffold.WallRun Wall() => new StructureProxyOpenCorniceScaffold.WallRun
        {Id="ordinary",CornerA=0,CornerB=1,Normal=Vector3.back,TopProfile=new[]{new Vector3(0,4,0),new Vector3(4,4,0)}};
        static StructureProxyOpenCorniceScaffold.Options Options() => new StructureProxyOpenCorniceScaffold.Options
        {Enabled=true,DiagnosticOnly=true,MinimumRoofHeightFraction=0,MinimumRoofAreaFraction=0};
        [Test] public void ExactOpenEaveAndWallEndpointsAreReused()
        {
            var s=Source(); Assert.IsTrue(StructureProxyOpenCorniceScaffold.TryBuild(s,Current(s),new[]{Wall()},new StructureProxySettings(),Options(),CancellationToken.None,out var c,out var r),r.Conflict);
            Assert.AreEqual(1,r.JoinedRuns);Assert.AreEqual(2,r.UnjoinedTerminals);Assert.IsFalse(r.GlobalWatertightnessProven);
            Assert.IsTrue(c.Positions.Contains(s.Positions[0]));Assert.IsTrue(c.Positions.Contains(s.Positions[1]));
            Assert.IsTrue(c.Positions.Contains(Wall().TopProfile[0]));Assert.IsTrue(c.Positions.Contains(Wall().TopProfile[1]));
            CollectionAssert.AreEquivalent(new[]{2,3,4,5},c.SourceTriangleIds);Assert.IsFalse(c.ReplacedCurrentTriangles.Contains(0));
        }
        [Test] public void LegacyMaximumOnlyGableIsNotTreatedAsOrdinaryBand()
        {
            var s=Source();var g=Wall();g.Id="gable";g.TopProfile=new[]{new Vector3(0,4.6f,0),new Vector3(1,4.6f,0)};
            Assert.IsTrue(StructureProxyOpenCorniceScaffold.TryBuild(s,Current(s),new[]{Wall(),g},new StructureProxySettings(),Options(),CancellationToken.None,out _,out var r),r.Conflict);
            Assert.AreEqual(1,r.JoinedRuns);Assert.That(r.Runs.Single(x=>x.WallId=="gable").Decision,Does.Contain("Skipped"));
        }
        [Test] public void ExpandedClaimsRetainProtectedCurrentTriangleExactly()
        {
            var s=Source();var current=Current(s);var extra=new[]{new Vector3(10,4,0),new Vector3(11,4,0),new Vector3(10,5,0)};
            s.Positions=s.Positions.Concat(extra).ToArray();s.Indices=s.Indices.Concat(new[]{10,11,12}).ToArray();s.FaceOwners=s.FaceOwners.Concat(new[]{2}).ToArray();s.SourceTriangleIds=s.SourceTriangleIds.Concat(new[]{6}).ToArray();
            current.Positions=s.Positions;current.Indices=s.Indices;current.TrianglePatchIds=current.TrianglePatchIds.Concat(new[]{"cornice"}).ToArray();current.PersistentEvidence.PatchOwnerIds[1]=new[]{1,2};current.PersistentEvidence.PatchSourceTriangleIds[1]=new[]{2,3,4,5,6};
            var policy=new StructureProxySettings{Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(10.5f,4.5f,0),new Vector3(2,2,2))}}};
            Assert.IsTrue(StructureProxyOpenCorniceScaffold.TryBuild(s,current,new[]{Wall()},policy,Options(),CancellationToken.None,out var c,out var r),r.Conflict);
            Assert.AreEqual(1,r.ProtectedCurrentTrianglesRetained);Assert.AreEqual(1,r.ClaimClosureOwners);
            Assert.IsTrue(Enumerable.Range(0,c.Indices.Length/3).Any(f=>Enumerable.Range(0,3).All(j=>c.Positions[c.Indices[f*3+j]].Equals(extra[j]))));
        }
        [Test] public void MixedClaimsCannotClipTallWallTriangle()
        {
            var s=Source();var current=Current(s);var wall=new[]{new Vector3(0,0,0),new Vector3(4,0,0),new Vector3(0,4,0)};
            s.Positions=s.Positions.Concat(wall).ToArray();s.Indices=s.Indices.Concat(new[]{10,11,12}).ToArray();s.FaceOwners=s.FaceOwners.Concat(new[]{2}).ToArray();s.SourceTriangleIds=s.SourceTriangleIds.Concat(new[]{6}).ToArray();
            current.Positions=s.Positions;current.Indices=s.Indices;current.TrianglePatchIds=current.TrianglePatchIds.Concat(new[]{"cornice"}).ToArray();current.PersistentEvidence.PatchOwnerIds[1]=new[]{1,2};current.PersistentEvidence.PatchSourceTriangleIds[1]=new[]{2,3,4,5,6};
            Assert.IsTrue(StructureProxyOpenCorniceScaffold.TryBuild(s,current,new[]{Wall()},new StructureProxySettings(),Options(),CancellationToken.None,out var c,out var r),r.Conflict);
            Assert.IsTrue(Enumerable.Range(0,c.Indices.Length/3).Any(f=>Enumerable.Range(0,3).All(j=>c.Positions[c.Indices[f*3+j]].Equals(wall[j]))));
        }
        [Test] public void RequiresExplicitDiagnosticOptIn()
        {var s=Source();var o=Options();o.DiagnosticOnly=false;Assert.IsFalse(StructureProxyOpenCorniceScaffold.TryBuild(s,Current(s),new[]{Wall()},new StructureProxySettings(),o,CancellationToken.None,out _,out _));}
    }
}
