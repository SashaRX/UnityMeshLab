using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyCoarseShellAssemblyTests
    {
        sealed class Context
        {
            internal StructureProxyInput Input;
            internal StructureProxySettings Settings;
            internal readonly List<StructureProxyBuilder.Patch> Families = new List<StructureProxyBuilder.Patch>();
            internal readonly StructureProxyGridMesher.Output Output = new StructureProxyGridMesher.Output();
            internal readonly List<StructureProxyPatchReport> Reports = new List<StructureProxyPatchReport>();
            internal readonly List<string> Reasons = new List<string>();
            internal readonly List<int[]> Sources = new List<int[]>(), Owners = new List<int[]>();
            internal readonly StructureProxyPersistentReport Report = new StructureProxyPersistentReport();
            internal void Apply(CancellationToken token = default) => StructureProxyCoarseShellAssembly.Apply(
                Input, Settings, Families, Output, Reports, Reasons, Sources, Owners, Report, token);
        }
        static Context Fan(float warp = 0)
        {
            var positions = new[] { Vector3.zero, new Vector3(4, 0, warp), new Vector3(4, 4, 0),
                new Vector3(0, 4, warp), new Vector3(2, 2, 0) };
            var indices = new[] { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4 };
            var c = new Context { Input = new StructureProxyInput { Positions = positions, Indices = indices,
                FaceOwners = new int[4], FaceMaterials = new int[4], SourceTriangleIds = new[] { 11, 19, 23, 41 },
                Owners = new[] { new StructureProxySourceOwner { NodeId = 0, LocalBounds = new Bounds(new Vector3(2,2,0), new Vector3(4,4,.1f)), LocalToCapture = Matrix4x4.identity } },
                Nodes = new[] { new StructureProxySourceNode { ParentId = -1 } } },
                Settings = new StructureProxySettings { Algorithm = StructureProxyAlgorithm.PersistentEnvelope } };
            c.Settings.Persistent.EnableCoarseShell = true;
            c.Settings.Persistent.EnableSharedPlaneJoins = false;
            var patch = new StructureProxyBuilder.Patch { Normal = Vector3.forward, U = Vector3.right, V = Vector3.up };
            patch.Report.Id = "complete-family"; patch.Report.Normal = Vector3.forward;
            patch.Report.OutputTriangles = patch.Report.SourceTriangles = 4; patch.Report.SourceArea = 16;
            patch.Report.OriginalBoundaryVertices = 4;
            for (int f = 0; f < 4; ++f) patch.Faces.Add(new StructureProxyBuilder.Face { SourceIndex = f,
                A = positions[indices[3*f]], B = positions[indices[3*f+1]], C = positions[indices[3*f+2]], Normal = Vector3.forward });
            c.Families.Add(patch); c.Reports.Add(patch.Report); c.Reasons.Add("admitted source family");
            c.Sources.Add(new[] { 11,19,23,41 }); c.Owners.Add(new[] { 0 });
            c.Output.Positions.AddRange(positions); c.Output.Indices.AddRange(indices);
            c.Output.PatchIds.AddRange(Enumerable.Repeat(patch.Report.Id, 4));
            return c;
        }

        [Test]
        public void CertifiedReplacementKeepsCompleteProvenanceAndOriginalCaptureUntouched()
        {
            var c = Fan(); var positions = (Vector3[])c.Input.Positions.Clone(); var indices = (int[])c.Input.Indices.Clone();
            c.Apply();
            Assert.AreEqual(1, c.Report.CoarseShellEvidence.AcceptedFamilies,
                string.Join("; ", c.Report.CoarseShellEvidence.Families.Select(f => f.Decision)));
            Assert.AreEqual(2, c.Output.Indices.Count / 3);
            Assert.AreEqual("CertifiedCoarseShell", c.Reports[0].GeometryKind);
            CollectionAssert.AreEqual(new[] { 11, 19, 23, 41 }, c.Sources[0]);
            CollectionAssert.AreEqual(positions, c.Input.Positions); CollectionAssert.AreEqual(indices, c.Input.Indices);
            Assert.AreEqual(4, c.Report.CoarseShellEvidence.BeforeTriangles);
            Assert.AreEqual(2, c.Report.CoarseShellEvidence.AfterTriangles);
            Assert.LessOrEqual(c.Report.CoarseShellEvidence.MaximumSourceToShellUpperBound, .055f);
            Assert.LessOrEqual(c.Report.CoarseShellEvidence.MaximumShellToSourceUpperBound, .055f);
        }

        [Test]
        public void UncertifiedProtectedFamilyRemainsByteForByteUnchanged()
        {
            var c = Fan(.04f); c.Settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(2,2,0), new Vector3(5,5,1)), ProtectBoundary = true } };
            AssertUnchanged(c);
            Assert.AreEqual(1, c.Report.CoarseShellEvidence.ConflictedFamilies);
            Assert.AreEqual(0, c.Report.CoarseShellEvidence.AcceptedFamilies);
        }

        [Test]
        public void FailedAttemptConsumesOnlySharedWorkCapAndNeverPublishesPartialFamily()
        {
            var c = Fan(); c.Settings.MaxPlaneComparisons = 1;
            AssertUnchanged(c);
            Assert.AreEqual(1, c.Report.CoarseShellEvidence.ConflictedFamilies);
            Assert.LessOrEqual(c.Report.CoarseShellEvidence.Work, 1);
        }

        [Test]
        public void ActualApertureExceptionRejectsButUnusedAperturePolicyDoesNot()
        {
            var c = Fan(); c.Settings.FillSmallHoles = true; c.Settings.MaximumHoleArea = 10; c.Settings.MaximumHoleDiameter = 10;
            c.Apply(); Assert.AreEqual(1, c.Report.CoarseShellEvidence.AcceptedFamilies);
            c = Fan(); c.Reports[0].FilledHoles = 1; AssertUnchanged(c);
            Assert.AreEqual(1, c.Report.CoarseShellEvidence.ConflictedFamilies);
        }

        [Test]
        public void RetainedInteriorCrossingRejectsCompleteFamilyWithoutPartialPublication()
        {
            var c = Fan();
            var a = new Vector3(2,-1,-1); var b = new Vector3(2,5,-1); var d = new Vector3(2,2,1);
            int offset = c.Input.Positions.Length;
            c.Input.Positions = c.Input.Positions.Concat(new[] { a,b,d }).ToArray();
            c.Input.Indices = c.Input.Indices.Concat(new[] { offset,offset+1,offset+2 }).ToArray();
            c.Input.FaceOwners = new int[5]; c.Input.FaceMaterials = new int[5];
            c.Input.SourceTriangleIds = c.Input.SourceTriangleIds.Concat(new[] { 43 }).ToArray();
            var patch = new StructureProxyBuilder.Patch { Normal = Vector3.right };
            patch.Faces.Add(new StructureProxyBuilder.Face { A=a,B=b,C=d,Normal=Vector3.right,SourceIndex=4 });
            patch.Report.Id = "retained-crossing"; patch.Report.Normal = Vector3.right;
            patch.Report.SourceTriangles = patch.Report.OutputTriangles = 1;
            c.Families.Add(patch); c.Reports.Add(patch.Report); c.Reasons.Add("retained source family");
            c.Sources.Add(new[] {43}); c.Owners.Add(new[] {0});
            c.Output.Positions.AddRange(new[] {a,b,d}); c.Output.Indices.AddRange(new[] {offset,offset+1,offset+2});
            c.Output.PatchIds.Add(patch.Report.Id);
            AssertUnchanged(c);
            Assert.AreEqual(0, c.Report.CoarseShellEvidence.AcceptedFamilies);
            Assert.That(c.Report.CoarseShellEvidence.Families[0].Decision, Does.Contain("Retained-neighbor conflict"));
        }

        [Test]
        public void CompleteMixedMaterialFamilyCannotBeReplacedByOneMaterialSubset()
        {
            var c = Fan(); c.Input.FaceMaterials[3] = 7;
            AssertUnchanged(c);
            Assert.AreEqual(0, c.Report.CoarseShellEvidence.AcceptedFamilies);
            Assert.That(c.Report.CoarseShellEvidence.Families[0].Decision, Does.Contain("materials"));
        }

        [Test]
        public void DisabledCoarseShellDoesNotChangeGeometryReportsOrDiagnostics()
        {
            var c = Fan(); c.Settings.Persistent.EnableCoarseShell = false;
            c.Settings.Persistent.MaximumCoarseShellSurfaceError = .12f;
            var report = c.Reports[0]; AssertUnchanged(c);
            Assert.AreSame(report, c.Reports[0]); Assert.IsNull(c.Report.CoarseShellEvidence);
        }

        [Test]
        public void IndividuallyCertifiedSavingsAreRetainedBeforeFinalGlobalBudgetGate()
        {
            var c = Fan(); c.Settings.MaxTriangleCount = 1;
            c.Apply(); Assert.AreEqual(2, c.Output.Indices.Count / 3);
            Assert.Greater(c.Output.Indices.Count / 3, c.Settings.MaxTriangleCount);
            Assert.AreEqual(1, c.Report.CoarseShellEvidence.AcceptedFamilies);
        }

        [Test]
        public void CancellationLeavesDetachedFamilyUnchanged()
        {
            var c = Fan(); var before = c.Output.Indices.ToArray();
            Assert.Throws<OperationCanceledException>(() => c.Apply(new CancellationToken(true)));
            CollectionAssert.AreEqual(before, c.Output.Indices);
            Assert.IsNull(c.Report.CoarseShellEvidence);
        }

        static void AssertUnchanged(Context c)
        {
            var positions = c.Output.Positions.ToArray(); var indices = c.Output.Indices.ToArray(); var ids = c.Output.PatchIds.ToArray();
            var sources = c.Sources.Select(s => s.ToArray()).ToArray();
            c.Apply();
            CollectionAssert.AreEqual(positions, c.Output.Positions); CollectionAssert.AreEqual(indices, c.Output.Indices);
            CollectionAssert.AreEqual(ids, c.Output.PatchIds);
            for (int i = 0; i < sources.Length; ++i) CollectionAssert.AreEqual(sources[i], c.Sources[i]);
        }
    }
}
