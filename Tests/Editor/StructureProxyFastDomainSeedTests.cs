using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class StructureProxyFastDomainSeedTests
    {
        static StructureProxyInput Input(StructureProxyAnalyticFixtures.Geometry mesh=null)
        {
            if(mesh==null){var builder=new StructureProxyAnalyticFixtures.Builder();builder.Rectangle(0,0,2,2);builder.Rectangle(8,0,10,2);mesh=builder.Finish();}
            int count=mesh.indices.Length/3;
            return new StructureProxyInput{Positions=mesh.positions,Indices=mesh.indices,Up=Vector3.up,
                FaceOwners=new int[count],FaceMaterials=Enumerable.Repeat(7,count).ToArray(),
                SourceTriangleIds=Enumerable.Range(100,count).ToArray(),FaceLocalTriangleIds=Enumerable.Range(0,count).ToArray(),
                Owners=new[]{new StructureProxySourceOwner{NodeId=0,LocalBounds=new Bounds(new Vector3(5,1,0),new Vector3(10,2,0)),LocalToCapture=Matrix4x4.identity}},
                Nodes=new[]{new StructureProxySourceNode{ParentId=-1,RelativePath="diagnostic-source"}}};
        }
        static StructureProxySettings Settings(bool recovery=false) => new StructureProxySettings{
            Algorithm=StructureProxyAlgorithm.PersistentEnvelope,CellSize=.1f,ContourTolerance=.05f,PlaneDistanceTolerance=.005f,
            Regions=new[]{new StructureProxyRegion{Bounds=new Bounds(new Vector3(100,100,100),Vector3.one),ProtectBoundary=true}},
            Persistent=new StructureProxyPersistentSettings{RequireExteriorEvidence=false,EnableSharedPlaneJoins=false,
                PreserveSlabOwners=false,RecoverSourceTransitions=recovery,FlattenFacadeOpenings=true}};
        static StructureProxyResult Capture(out IReadOnlyList<StructureProxyPersistentBuilder.FastDomainSeed> seeds)
            =>StructureProxyPersistentBuilder.Build(Input(),Settings(),CancellationToken.None,out seeds);

        [TestCase(false)]
        [TestCase(true)]
        public void DiagnosticSeedCaptureLeavesCompleteBuildByteIdentical(bool recovery)
        {
            var input=Input();var settings=Settings(recovery);
            var normal=StructureProxyPersistentBuilder.Build(input,settings);
            var diagnostic=StructureProxyPersistentBuilder.Build(input,settings,CancellationToken.None,out var seeds);
            CollectionAssert.AreEqual(normal.Indices,diagnostic.Indices);CollectionAssert.AreEqual(normal.TrianglePatchIds,diagnostic.TrianglePatchIds);
            Assert.AreEqual(normal.Positions.Length,diagnostic.Positions.Length);
            for(int i=0;i<normal.Positions.Length;i++)for(int axis=0;axis<3;axis++)
                Assert.AreEqual(BitConverter.ToInt32(BitConverter.GetBytes(normal.Positions[i][axis]),0),BitConverter.ToInt32(BitConverter.GetBytes(diagnostic.Positions[i][axis]),0));
            Assert.AreEqual(JsonUtility.ToJson(normal),JsonUtility.ToJson(diagnostic));
            Assert.AreEqual(2,seeds.Count);Assert.IsTrue(seeds.All(s=>s.RecoveryPass==(recovery?1:0)));
            Assert.AreEqual(0,diagnostic.PersistentEvidence.FastCandidateCompetitionAttempts);
            Assert.AreEqual(0,diagnostic.PersistentEvidence.FastCandidateCompetitionSelections);
        }

        [Test]
        public void EmptyBandsSharePatchButHaveUniqueStableDomainSeeds()
        {
            Capture(out var seeds);Capture(out var repeat);
            Assert.AreEqual(2,seeds.Count);Assert.AreEqual(seeds[0].PatchId,seeds[1].PatchId);
            Assert.AreNotEqual(seeds[0].Id,seeds[1].Id);Assert.AreNotEqual(seeds[0].DomainOrdinal,seeds[1].DomainOrdinal);
            CollectionAssert.AreEqual(seeds.Select(s=>s.Id),repeat.Select(s=>s.Id));
            Assert.AreEqual(2,seeds[0].CopyDomainSourceTriangleIds().Length);Assert.AreEqual(4,seeds[0].CopyParentSourceTriangleIds().Length);
            Assert.IsEmpty(seeds[0].CopyDomainSourceTriangleIds().Intersect(seeds[1].CopyDomainSourceTriangleIds()));
        }

        [Test]
        public void EarlierFastSeedUsesFinalParentReportAfterAnnotatedSiblingBand()
        {
            var builder=new StructureProxyAnalyticFixtures.Builder();builder.Rectangle(0,0,2,2);
            for(int y=0;y<6;y++)for(int x=0;x<6;x++)if(!(x>=2&&x<4&&y>=2&&y<4))builder.Rectangle(10+x,y,11+x,y+1);
            var mesh=builder.Finish();
            for(int i=0;i<mesh.positions.Length;i++)if(mesh.positions[i].x==13&&mesh.positions[i].y==0)
                mesh.positions[i]=new Vector3(13,-.001f,0);
            var settings=Settings();settings.Persistent.EnableBoundedBoundaryCleanup=true;
            var result=StructureProxyPersistentBuilder.Build(Input(mesh),settings,CancellationToken.None,out var seeds);
            Assert.AreEqual(1,seeds.Count);var seed=seeds[0];var report=result.Patches.Single(p=>p.Id==seed.PatchId);
            StringAssert.Contains("+BoundedBoundaryApproximation",report.GeometryKind);
            Assert.AreEqual(report.GeometryKind,seed.CopyParentReport().GeometryKind);
            Assert.AreEqual(report.OutputTriangles,seed.CopyParentReport().OutputTriangles);
            Assert.IsTrue(seed.TryMatchUnchanged(result,1000000,CancellationToken.None,out _,out _,out string reason),reason);
        }

        [Test]
        public void CallerAndExportMutationCannotChangeSeedSnapshots()
        {
            var input=Input();var settings=Settings();
            var result=StructureProxyPersistentBuilder.Build(input,settings,CancellationToken.None,out var seeds);var seed=seeds[0];
            var original=seed.CopyDomain().Faces[0].A;var originalPosition=seed.CopyPositions()[0];var sourceIds=seed.CopyDomainSourceTriangleIds();
            input.Positions[0]=Vector3.one*999;input.SourceTriangleIds[0]=999;input.FaceOwners[0]=999;input.FaceMaterials[0]=999;
            settings.Regions[0]=new StructureProxyRegion();settings.Persistent.EnableCoarseShell=true;settings.CellSize=100;
            var patch=seed.CopyDomain();patch.Faces[0].A=Vector3.back;patch.Report.Id="mutated";
            var policy=seed.CopyPolicy();policy.Regions[0]=new StructureProxyRegion();policy.Persistent.EnableCoarseShell=true;policy.CellSize=200;
            var output=seed.CopyOutput();output.Positions[0]=Vector3.back;output.Indices.Clear();output.PatchIds.Clear();
            var positions=seed.CopyPositions();positions[0]=Vector3.back;var ids=seed.CopyDomainSourceTriangleIds();ids[0]=-1;
            Assert.AreEqual(original,seed.CopyDomain().Faces[0].A);Assert.AreEqual(originalPosition,seed.CopyPositions()[0]);
            CollectionAssert.AreEqual(sourceIds,seed.CopyDomainSourceTriangleIds());
            Assert.AreEqual(.1f,seed.CopyPolicy().CellSize);Assert.IsFalse(seed.CopyPolicy().Persistent.EnableCoarseShell);
            Assert.IsTrue(seed.CopyPolicy().Regions[0].ProtectBoundary);Assert.AreEqual(7,seed.CopyFaceMaterials()[0]);
            Assert.IsTrue(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out _,out _,out _));
        }

        [Test]
        public void SeedReportNestedArraysAreDeepCopied()
        {
            var input=Input();var domain=new StructureProxyBuilder.Patch{Normal=Vector3.forward};domain.Report.Id="manual";
            domain.Report.GeometryKind="SourceSupportedEnvelopePlane";domain.Report.RemainingEnclosedHoleAreas=new[]{.25f};
            for(int t=0;t<6;t+=3)domain.Faces.Add(new StructureProxyBuilder.Face{A=input.Positions[input.Indices[t]],B=input.Positions[input.Indices[t+1]],C=input.Positions[input.Indices[t+2]],SourceIndex=t/3});
            var output=new StructureProxyGridMesher.Output();Assert.IsTrue(StructureProxyExactDomain.TryEmit(domain,Settings(),output,CancellationToken.None,out _));
            var seed=new StructureProxyPersistentBuilder.FastDomainSeed(0,0,true,domain,new StructureProxyPersistentBuilder.FastPatchSnapshot(domain,input,CancellationToken.None),input,Settings(),.055f,output,0,0,false,0,0,CancellationToken.None);
            domain.Report.RemainingEnclosedHoleAreas[0]=99;var copied=seed.CopyParentReport();copied.RemainingEnclosedHoleAreas[0]=88;
            var source=seed.CopyDomain();source.Report.RemainingEnclosedHoleAreas[0]=77;
            Assert.AreEqual(.25f,seed.CopyParentReport().RemainingEnclosedHoleAreas[0]);Assert.AreEqual(.25f,seed.CopyDomain().Report.RemainingEnclosedHoleAreas[0]);
        }

        [Test]
        public void EligibilityReturnsExactDisjointOutputTriangleOrdinals()
        {
            var result=Capture(out var seeds);var found=new HashSet<int>();
            foreach(var seed in seeds)
            {
                Assert.IsTrue(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out var triangles,out int work,out string reason),reason);
                Assert.AreEqual(seed.TriangleCount,triangles.Length);Assert.Greater(work,0);
                foreach(int triangle in triangles){Assert.IsTrue(found.Add(triangle));Assert.AreEqual(seed.PatchId,result.TrianglePatchIds[triangle]);}
            }
            Assert.AreEqual(result.TriangleCount,found.Count);
        }

        [TestCase("position")]
        [TestCase("winding")]
        [TestCase("sources")]
        [TestCase("owners")]
        [TestCase("kind")]
        [TestCase("triangle attribution")]
        public void EligibilityRejectsChangedGeometryOrCompleteAttribution(string change)
        {
            var result=Capture(out var seeds);var seed=seeds[0];
            Assert.IsTrue(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out var matched,out _,out _));int t=matched[0]*3;
            int report=Array.FindIndex(result.Patches,p=>p.Id==seed.PatchId);
            if(change=="position")result.Positions[result.Indices[t]]+=Vector3.forward*.001f;
            else if(change=="winding"){int saved=result.Indices[t+1];result.Indices[t+1]=result.Indices[t+2];result.Indices[t+2]=saved;}
            else if(change=="sources")result.PersistentEvidence.PatchSourceTriangleIds[report][0]+=10000;
            else if(change=="owners")result.PersistentEvidence.PatchOwnerIds[report][0]+=10000;
            else if(change=="kind")result.Patches[report].GeometryKind="CertifiedCoarseShell";
            else result.TrianglePatchIds[matched[0]]="other-patch";
            Assert.IsFalse(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out var output,out _,out string reason));
            Assert.IsEmpty(output);Assert.IsNotEmpty(reason);
        }

        [Test]
        public void EligibilityRejectsDuplicateOrientedTriangleEvenWithIdenticalAttribution()
        {
            var result=Capture(out var seeds);var seed=seeds[0];
            Assert.IsTrue(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out var matched,out _,out _));int t=matched[0]*3;
            result.Indices=result.Indices.Concat(result.Indices.Skip(t).Take(3)).ToArray();
            result.TrianglePatchIds=result.TrianglePatchIds.Concat(new[]{seed.PatchId}).ToArray();
            Assert.IsFalse(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out var output,out _,out _));Assert.IsEmpty(output);
        }

        [Test]
        public void EligibilityAllowsCyclicIndexRotationButNotReversal()
        {
            var result=Capture(out var seeds);var seed=seeds[0];
            Assert.IsTrue(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out var matched,out _,out _));int t=matched[0]*3;
            int saved=result.Indices[t];result.Indices[t]=result.Indices[t+1];result.Indices[t+1]=result.Indices[t+2];result.Indices[t+2]=saved;
            Assert.IsTrue(seed.TryMatchUnchanged(result,100000,CancellationToken.None,out _,out _,out _));
        }

        [TestCase(0)]
        [TestCase(1)]
        public void EligibilityQuotaAndCancellationNeverReturnPartialAssignments(int quota)
        {
            var result=Capture(out var seeds);
            Assert.IsFalse(seeds[0].TryMatchUnchanged(result,quota,CancellationToken.None,out var output,out int work,out _));
            Assert.IsEmpty(output);Assert.LessOrEqual(work,quota);
            Assert.Throws<OperationCanceledException>(()=>seeds[0].TryMatchUnchanged(result,100000,new CancellationToken(true),out _,out _,out _));
        }

        [Test]
        public void DiagnosticCaptureCancellationDoesNotExportPartialSeeds()
        {
            IReadOnlyList<StructureProxyPersistentBuilder.FastDomainSeed> seeds=null;
            Assert.Throws<OperationCanceledException>(()=>StructureProxyPersistentBuilder.Build(Input(),Settings(),new CancellationToken(true),out seeds));
            Assert.IsNotNull(seeds);Assert.IsEmpty(seeds);
        }
    }
}
