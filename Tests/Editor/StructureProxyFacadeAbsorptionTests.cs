using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyFacadeAbsorptionTests
    {
        sealed class Fixture
        {
            internal StructureProxyInput Input;
            internal StructureProxyResult Current;
            internal StructureProxySettings Policy = new StructureProxySettings();
        }

        static Vector3[] Quad(float x0, float y0, float x1, float y1, float z) => new[] {
            new Vector3(x0,y0,z), new Vector3(x1,y0,z), new Vector3(x1,y1,z),
            new Vector3(x0,y0,z), new Vector3(x1,y1,z), new Vector3(x0,y1,z) };

        static Fixture Create(float recess = .04f, bool hole = false, bool outside = false)
        {
            var wall = hole ? Quad(0,0,4,1,0).Concat(Quad(0,1,1,4,0)).Concat(Quad(3,1,4,4,0)).Concat(Quad(1,3,3,4,0)).ToArray()
                : Quad(0,0,4,4,0);
            var detail = Quad(outside ? -1 : 1,1,2,2,-recess);
            var positions = wall.Concat(detail).ToArray();
            int wallFaces = wall.Length / 3, faces = positions.Length / 3;
            var owners = Enumerable.Range(0, faces).Select(i => i < wallFaces ? 0 : 1).ToArray();
            var sources = Enumerable.Range(0, faces).Select(i => 100 + i * 7).ToArray();
            var f = new Fixture();
            f.Input = new StructureProxyInput { Positions = positions, Indices = Enumerable.Range(0,positions.Length).ToArray(),
                SourceTriangleIds = sources, FaceOwners = owners, FaceMaterials = owners,
                Owners = new[] { new StructureProxySourceOwner { NodeId = 1 }, new StructureProxySourceOwner { NodeId = 2, GeometrySignature = "repeat" } },
                Nodes = new[] { new StructureProxySourceNode { ParentId = -1 }, new StructureProxySourceNode { ParentId = 0 }, new StructureProxySourceNode { ParentId = 0 } } };
            f.Current = new StructureProxyResult { Positions = (Vector3[])positions.Clone(), Indices = (int[])f.Input.Indices.Clone(),
                TrianglePatchIds = owners.Select(o => o == 0 ? "wall" : "detail").ToArray(),
                Patches = new[] { new StructureProxyPatchReport { Id = "wall", GeometryKind = "OpaquePersistentFacade", Normal = Vector3.forward, SourceTriangles = wallFaces, OutputTriangles = wallFaces },
                    new StructureProxyPatchReport { Id = "detail", GeometryKind = "SourceSupportedEnvelopePlane", Normal = Vector3.forward, SourceTriangles = 2, OutputTriangles = 2 } },
                PersistentEvidence = new StructureProxyPersistentReport {
                    PatchSourceTriangleIds = new[] { sources.Take(wallFaces).ToArray(), sources.Skip(wallFaces).ToArray() },
                    PatchOwnerIds = new[] { new[] { 0 }, new[] { 1 } } } };
            // A second captured instance supplies positive template identity evidence. It is not
            // emitted by this baseline, and its source claim must not be reassigned by absorption.
            var repeat = detail.Select(p => p+new Vector3(10,0,0)).ToArray(); int repeatOffset = f.Input.Positions.Length;
            f.Input.Positions = f.Input.Positions.Concat(repeat).ToArray();
            f.Input.Indices = f.Input.Indices.Concat(Enumerable.Range(repeatOffset,repeat.Length)).ToArray();
            f.Input.SourceTriangleIds = f.Input.SourceTriangleIds.Concat(new[] { 800,801 }).ToArray();
            f.Input.FaceOwners = f.Input.FaceOwners.Concat(new[] { 2,2 }).ToArray();
            f.Input.FaceMaterials = f.Input.FaceMaterials.Concat(new[] { 1,1 }).ToArray();
            f.Input.Owners = f.Input.Owners.Concat(new[] { new StructureProxySourceOwner { NodeId = 3,GeometrySignature = "repeat" } }).ToArray();
            f.Input.Nodes = f.Input.Nodes.Concat(new[] { new StructureProxySourceNode { ParentId = 0 } }).ToArray();
            return f;
        }

        static bool Build(Fixture f, out StructureProxyFacadeAbsorption.Candidate candidate,
            out StructureProxyFacadeAbsorption.Report report, float depth = .055f, bool diagnostic = false) =>
            StructureProxyFacadeAbsorption.TryBuild(f.Input, f.Current, f.Policy,
                new StructureProxyFacadeAbsorption.Options { Enabled = true, MaximumRecessDepth = depth, DiagnosticOnly = diagnostic },
                CancellationToken.None, out candidate, out report);

        [Test]
        public void DefaultIsOffAndNoProductionToleranceIsRelaxed()
        {
            var f = Create();
            Assert.IsFalse(StructureProxyFacadeAbsorption.TryBuild(f.Input,f.Current,f.Policy,
                new StructureProxyFacadeAbsorption.Options(),CancellationToken.None,out var candidate,out var report));
            Assert.IsNull(candidate); Assert.IsFalse(report.Completed);
            Assert.IsFalse(Build(f,out candidate,out report,.25f));
            StringAssert.Contains("diagnostic",report.Conflict.ToLowerInvariant());
        }

        [Test]
        public void ShallowHierarchyDetailIsAbsorbedIntoUnmovedWallWithCompleteProvenance()
        {
            var f = Create(); var source = (Vector3[])f.Input.Positions.Clone(); var before = (int[])f.Current.Indices.Clone();
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.AreEqual(2,report.RemovedTriangles); Assert.AreEqual(2,candidate.Indices.Length/3);
            Assert.AreEqual(0,report.WallDisplacement); Assert.AreEqual(0,report.CandidateToOriginalUpperBound);
            Assert.LessOrEqual(report.OriginalToCandidateUpperBound,.055f);
            CollectionAssert.AreEqual(f.Current.Positions,candidate.Positions);
            CollectionAssert.AreEqual(before.Take(6),candidate.Indices);
            CollectionAssert.AreEquivalent(f.Current.PersistentEvidence.PatchSourceTriangleIds.SelectMany(x=>x),candidate.PatchSourceTriangleIds.Single());
            CollectionAssert.AreEqual(new[] { 0,1 },candidate.PatchOwnerIds.Single());
            CollectionAssert.AreEqual(source,f.Input.Positions); CollectionAssert.AreEqual(before,f.Current.Indices);
            Assert.IsTrue(report.Decisions.Any(d=>d.Selected&&d.ExactProjectedSourceCoverage&&d.ExactProjectedCurrentCoverage));
            Assert.IsFalse(report.RawSourceReverseRecertified);
        }

        [Test]
        public void RecessAndFrontProjectionAreSeparateAndLargerDepthIsDiagnosticOnly()
        {
            var f = Create(.202f);
            Assert.IsFalse(Build(f,out _,out var strict));
            Assert.IsFalse(Build(f,out _,out _,.2f,true));
            Assert.IsTrue(Build(f,out _,out var diagnostic,.25f,true),diagnostic.Conflict);
            Assert.IsTrue(diagnostic.DiagnosticOnly);
            Assert.Greater(diagnostic.Decisions.Single(d=>d.Selected).SourceRecessUpperBound,.2f);
            f = Create(-.12f);
            Assert.IsFalse(Build(f,out _,out _,.25f,true),"A recess diagnostic cannot flatten a projecting balcony/column.");
        }

        [Test]
        public void SourceAndCurrentCoverageMustBothBeCompleteIncludingHolesAndExteriorNotches()
        {
            Assert.IsFalse(Build(Create(hole:true),out _,out _));
            Assert.IsFalse(Build(Create(outside:true),out _,out _));
            var f = Create(); f.Input.Positions = (Vector3[])f.Input.Positions.Clone(); f.Input.Positions[6] = new Vector3(-1,1,-.04f);
            Assert.IsFalse(Build(f,out _,out _),"Current cap coverage is not complete original source coverage.");
        }

        [Test]
        public void ProtectedRemovedDetailRejectsButUnchangedWallMayCrossProtection()
        {
            var f = Create();
            f.Policy.Regions = new[] { new StructureProxyRegion { ProtectOpenings = true, Bounds = new Bounds(new Vector3(1.5f,1.5f,-.04f),Vector3.one) } };
            Assert.IsFalse(Build(f,out _,out _));
            f.Policy.Regions[0] = new StructureProxyRegion { ProtectBoundary = true, Bounds = new Bounds(new Vector3(3.5f,3.5f,0),new Vector3(.25f,.25f,.25f)) };
            Assert.IsTrue(Build(f,out _,out var report),report.Conflict);
        }

        [Test]
        public void BudgetExhaustionAndCancellationNeverReturnPartialCandidate()
        {
            var f = Create(); f.Policy.MaxPlaneComparisons = 1;
            Assert.IsFalse(Build(f,out var candidate,out var report)); Assert.IsNull(candidate); Assert.IsFalse(report.Completed);
            f.Policy.MaxPlaneComparisons = 20000000;
            Assert.Throws<OperationCanceledException>(()=>StructureProxyFacadeAbsorption.TryBuild(f.Input,f.Current,f.Policy,
                new StructureProxyFacadeAbsorption.Options { Enabled = true },new CancellationToken(true),out _,out _));
        }

        static void Append(Fixture f,Vector3[] points,string id,string kind,int owner,int firstSourceId)
        {
            int sourceOffset = f.Input.Positions.Length,currentOffset = f.Current.Positions.Length,count = points.Length/3;
            int[] sources = Enumerable.Range(firstSourceId,count).ToArray();
            f.Input.Positions = f.Input.Positions.Concat(points).ToArray();
            f.Input.Indices = f.Input.Indices.Concat(Enumerable.Range(sourceOffset,points.Length)).ToArray();
            f.Input.FaceOwners = f.Input.FaceOwners.Concat(Enumerable.Repeat(owner,count)).ToArray();
            f.Input.FaceMaterials = f.Input.FaceMaterials.Concat(Enumerable.Repeat(owner+3,count)).ToArray();
            f.Input.SourceTriangleIds = f.Input.SourceTriangleIds.Concat(sources).ToArray();
            while (f.Input.Owners.Length <= owner) {
                int node = f.Input.Nodes.Length;
                f.Input.Owners = f.Input.Owners.Concat(new[] { new StructureProxySourceOwner { NodeId = node,GeometrySignature = "repeat" } }).ToArray();
                f.Input.Nodes = f.Input.Nodes.Concat(new[] { new StructureProxySourceNode { ParentId = 0 } }).ToArray();
            }
            f.Current.Positions = f.Current.Positions.Concat(points).ToArray();
            f.Current.Indices = f.Current.Indices.Concat(Enumerable.Range(currentOffset,points.Length)).ToArray();
            f.Current.TrianglePatchIds = f.Current.TrianglePatchIds.Concat(Enumerable.Repeat(id,count)).ToArray();
            f.Current.Patches = f.Current.Patches.Concat(new[] { new StructureProxyPatchReport { Id = id,GeometryKind = kind,Normal = Vector3.forward,SourceTriangles = count,OutputTriangles = count } }).ToArray();
            var e = f.Current.PersistentEvidence;
            e.PatchSourceTriangleIds = e.PatchSourceTriangleIds.Concat(new[] { sources }).ToArray();
            e.PatchOwnerIds = e.PatchOwnerIds.Concat(new[] { new[] { owner } }).ToArray();
        }

        [Test]
        public void JointSiblingDetailsAbsorbTogetherAndKeepMaterialsForFutureBake()
        {
            var f = Create(); Append(f,Quad(2,2,3,3,-.03f),"detail-two","SourceSupportedEnvelopePlane",3,200);
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.AreEqual(4,report.RemovedTriangles); Assert.AreEqual(2,report.Decisions.Count(d=>d.Selected));
            CollectionAssert.AreEquivalent(f.Current.PersistentEvidence.PatchSourceTriangleIds.SelectMany(x=>x),candidate.PatchSourceTriangleIds.Single());
            CollectionAssert.AreEqual(new[] { 0,1,3 },candidate.PatchOwnerIds.Single());
            CollectionAssert.AreEqual(new[] { 0,1,6 },candidate.PatchMaterialIds.Single());
            Assert.AreEqual(2,candidate.Indices.Length/3);
        }

        [Test]
        public void WholeOwnerDepthProtectsLargeColumnEvenWhenItsFrontCapIsShallow()
        {
            var f = Create();
            // This captured back cap is not emitted, but belongs to the same source owner as the detail.
            var back = Quad(1,1,2,2,-1);
            int offset = f.Input.Positions.Length;
            f.Input.Positions = f.Input.Positions.Concat(back).ToArray();
            f.Input.Indices = f.Input.Indices.Concat(Enumerable.Range(offset,back.Length)).ToArray();
            f.Input.SourceTriangleIds = f.Input.SourceTriangleIds.Concat(new[] { 900,901 }).ToArray();
            f.Input.FaceOwners = f.Input.FaceOwners.Concat(new[] { 1,1 }).ToArray();
            f.Input.FaceMaterials = f.Input.FaceMaterials.Concat(new[] { 1,1 }).ToArray();
            Assert.IsFalse(Build(f,out _,out var report,.25f,true));
            Assert.Greater(report.Decisions.Single(d=>d.BackingPatchId == "wall").WholeOwnerThicknessUpperBound,.9);
        }

        [Test]
        public void ExistingFacadePolicyCanBeDisabledAndSourceOwnerCanSpanNonSiblingNodes()
        {
            var f = Create(); f.Policy.Persistent.FlattenFacadeOpenings = false;
            Assert.IsFalse(Build(f,out _,out var report)); StringAssert.Contains("policy",report.Conflict);
            f = Create();
            f.Input.Nodes = f.Input.Nodes.Concat(new[] { new StructureProxySourceNode { ParentId = 0 } }).ToArray();
            f.Input.Nodes[2].ParentId = f.Input.Nodes.Length-1;
            Assert.IsTrue(Build(f,out _,out report),report.Conflict);
        }

        [Test]
        public void LostAbsorbedDetailContactsAreExplicitPolicyDiagnosticsNotRetainedWallMotion()
        {
            var f = Create();
            // A protected retained thin strip touches the removed frame away from the wall plane.
            Append(f,Quad(2,1,3,2,-.04f),"retained-strip","SourceSupportedEnvelopePlane",3,200);
            f.Policy.Regions = new[] { new StructureProxyRegion { ProtectBoundary = true,
                Bounds = new Bounds(new Vector3(2.75f,1.5f,-.04f),new Vector3(.1f,.1f,.1f)) } };
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            var decision = report.Decisions.Single(d=>d.Selected);
            Assert.AreEqual("detail",decision.DetailPatchId); Assert.IsFalse(decision.ExternalDetailContactsPreserved);
            StringAssert.Contains("diagnostic",decision.ExternalDetailContactDiagnostic);
            CollectionAssert.AreEqual(f.Current.Indices.Take(6).Concat(f.Current.Indices.Skip(12)),candidate.Indices);
            Assert.AreEqual(0,report.WallDisplacement);
        }

        [Test]
        public void OmittedOwnerSourceBeyondFootprintOrProtectionCannotBeHiddenByPatchSubset()
        {
            var f = Create();
            var extra = Quad(-1,1,0,2,-.04f); int offset = f.Input.Positions.Length;
            f.Input.Positions = f.Input.Positions.Concat(extra).ToArray();
            f.Input.Indices = f.Input.Indices.Concat(Enumerable.Range(offset,extra.Length)).ToArray();
            f.Input.SourceTriangleIds = f.Input.SourceTriangleIds.Concat(new[] { 900,901 }).ToArray();
            f.Input.FaceOwners = f.Input.FaceOwners.Concat(new[] { 1,1 }).ToArray();
            f.Input.FaceMaterials = f.Input.FaceMaterials.Concat(new[] { 1,1 }).ToArray();
            Assert.IsFalse(Build(f,out _,out var report));
            StringAssert.Contains("source-owner projection",report.Decisions.Single(d=>d.BackingPatchId == "wall").Reason);
            f.Policy.Regions = new[] { new StructureProxyRegion { ProtectOpenings = true,
                Bounds = new Bounds(new Vector3(-.5f,1.5f,-.04f),new Vector3(.1f,.1f,.1f)) } };
            Assert.IsFalse(Build(f,out _,out report));
            StringAssert.Contains("protected",report.Decisions.Single().Reason);
        }

        [Test]
        public void ZeroOutputPatchMetadataIsRetainedWithoutBecomingARemovalCandidate()
        {
            var f = Create();
            f.Current.Patches = f.Current.Patches.Concat(new[] { new StructureProxyPatchReport {
                Id = "omitted",GeometryKind = "Omitted",SourceTriangles = 0,OutputTriangles = 0 } }).ToArray();
            var e = f.Current.PersistentEvidence;
            e.PatchSourceTriangleIds = e.PatchSourceTriangleIds.Concat(new[] { Array.Empty<int>() }).ToArray();
            e.PatchOwnerIds = e.PatchOwnerIds.Concat(new[] { Array.Empty<int>() }).ToArray();
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            CollectionAssert.Contains(candidate.PatchIds,"omitted");
            Assert.IsFalse(report.Decisions.Any(d=>d.DetailPatchId == "omitted"));
        }

        [Test]
        public void TruncatedProvenanceCountAndCrossClaimedRemovalAreRejected()
        {
            var f = Create(); f.Current.PersistentEvidence.PatchSourceTriangleIds[1] = f.Current.PersistentEvidence.PatchSourceTriangleIds[1].Take(1).ToArray();
            Assert.IsFalse(Build(f,out _,out var report)); StringAssert.Contains("source count",report.Conflict);
            f = Create();
            f.Current.Patches = f.Current.Patches.Concat(new[] { new StructureProxyPatchReport { Id = "other-claim",SourceTriangles = 2 } }).ToArray();
            var e = f.Current.PersistentEvidence;
            e.PatchSourceTriangleIds = e.PatchSourceTriangleIds.Concat(new[] { (int[])e.PatchSourceTriangleIds[1].Clone() }).ToArray();
            e.PatchOwnerIds = e.PatchOwnerIds.Concat(new[] { new[] { 1 } }).ToArray();
            Assert.IsFalse(Build(f,out _,out report)); Assert.IsTrue(report.Completed);
            StringAssert.Contains("shared",report.Decisions.Single().Reason);
        }

        [Test]
        public void UniqueOrUnidentifiedOwnersStayEvenWhenTheyAreThinAndBehindTheWall()
        {
            var f = Create(); f.Input.Owners[1].GeometrySignature = null;
            Assert.IsFalse(Build(f,out _,out var report)); StringAssert.Contains("repeated",report.Decisions.Single().Reason);
            f = Create(); f.Input.Owners[2].GeometrySignature = "different";
            Assert.IsFalse(Build(f,out _,out report)); Assert.AreEqual(1,report.Decisions.Single().RepeatedOwnerCount);
            f = Create(); f.Input.Owners[1].SourceMeshId = "mesh-one"; f.Input.Owners[2].SourceMeshId = "mesh-two";
            Assert.IsFalse(Build(f,out _,out report));
        }

        [Test]
        public void MissingOrInconsistentAttributionAndHierarchyFailClosed()
        {
            var f = Create(); f.Current.PersistentEvidence.PatchSourceTriangleIds[1] = new[] { 999999,999998 };
            Assert.IsFalse(Build(f,out _,out _));
            f = Create(); f.Input.Nodes[2].ParentId = 2;
            Assert.IsFalse(Build(f,out _,out _));
            f = Create(); f.Current.PersistentEvidence.PatchOwnerIds[1] = new[] { 0 };
            Assert.IsFalse(Build(f,out _,out _));
        }
    }
}
