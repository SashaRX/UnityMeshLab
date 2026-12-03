using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyInstancePrimitivesAssemblyTests
    {
        static StructureProxyInput Input(params Matrix4x4[] transforms) => StructureProxyInstancePrimitivesTests.Input(
            StructureProxyInstancePrimitivesTests.Prism(), transforms);
        static StructureProxyResult Empty() => new StructureProxyResult {
            Positions = Array.Empty<Vector3>(), Indices = Array.Empty<int>(), TrianglePatchIds = Array.Empty<string>(),
            Patches = Array.Empty<StructureProxyPatchReport>(), PersistentEvidence = new StructureProxyPersistentReport {
                PatchOwnerIds = Array.Empty<int[]>(), PatchSourceTriangleIds = Array.Empty<int[]>(), PatchReasons = Array.Empty<string>() } };
        static StructureProxyResult Represented(StructureProxyInstancePrimitiveCandidate c, params int[] owners) => new StructureProxyResult {
            Positions = c.Positions, Indices = c.Indices, TrianglePatchIds = Enumerable.Repeat("existing", c.Indices.Length / 3).ToArray(),
            Patches = new[] { new StructureProxyPatchReport { Id = "existing", OutputTriangles = c.Indices.Length / 3 } },
            PersistentEvidence = new StructureProxyPersistentReport { PatchOwnerIds = new[] { owners },
                PatchSourceTriangleIds = new[] { c.SourceTriangleIds }, PatchReasons = new[] { "existing" } } };

        [TestCase("MeasuredConnectedProfile")]
        [TestCase("underside")]
        [TestCase("rim")]
        [TestCase("bevel")]
        [TestCase("front")]
        [TestCase("left")]
        [TestCase("right")]
        public void CoherentSourceAdmissionIsIndependentOfPhysicalDomainLabel(string kind)
        {
            var input=Input(Matrix4x4.identity);var primary=Empty();
            primary.Patches=new[]{new StructureProxyPatchReport{Id="retained",OutputTriangles=1}};
            primary.PersistentEvidence.PatchOwnerIds=new[]{new[]{0}};
            primary.PersistentEvidence.PatchSourceTriangleIds=new[]{new[]{input.SourceTriangleIds[0]}};
            var candidate=new StructureProxyInstancePrimitiveCandidate{OwnerId=0,Kind=kind,
                InputTriangleIndices=new[]{1},SourceTriangleIds=new[]{input.SourceTriangleIds[1]}};
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var type=typeof(StructureProxyInstancePrimitiveAssembly);
            Assert.IsTrue((bool)type.GetMethod("UnrepresentedSourceDomain",flags).Invoke(null,new object[]{input,primary,candidate}));
            Assert.IsFalse((bool)type.GetMethod("UnrepresentedParts",flags).Invoke(null,new object[]{input,primary,candidate}),
                "The ordinary partial-owner fallback must keep its legacy kind restriction.");
        }

        [TestCase("represented")]
        [TestCase("duplicate")]
        [TestCase("wrong-source")]
        [TestCase("whole-owner")]
        public void CoherentSourceAdmissionRetainsEveryProvenanceRestriction(string defect)
        {
            var input=Input(Matrix4x4.identity);var primary=Empty();
            primary.Patches=new[]{new StructureProxyPatchReport{Id="retained",OutputTriangles=1}};
            primary.PersistentEvidence.PatchOwnerIds=new[]{new[]{0}};
            primary.PersistentEvidence.PatchSourceTriangleIds=new[]{new[]{input.SourceTriangleIds[0]}};
            int[] faces=defect=="represented"?new[]{0}:defect=="duplicate"?new[]{1,1}:
                defect=="whole-owner"?Enumerable.Range(0,input.Indices.Length/3).ToArray():new[]{1};
            var candidate=new StructureProxyInstancePrimitiveCandidate{OwnerId=0,Kind="MeasuredConnectedProfile",
                InputTriangleIndices=faces,SourceTriangleIds=faces.Select(f=>input.SourceTriangleIds[f]).ToArray()};
            if(defect=="wrong-source")candidate.SourceTriangleIds[0]=input.SourceTriangleIds[0];
            var method=typeof(StructureProxyInstancePrimitiveAssembly).GetMethod("UnrepresentedSourceDomain",
                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
            Assert.IsFalse((bool)method.Invoke(null,new object[]{input,primary,candidate}));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ProvenProfileExteriorRequiresItsTriangleDomainFirstHit(bool matchingDomain)
        {
            var outer = StructureProxyInstancePrimitivesTests.Prism();
            int triangleCount = outer.indices.Length / 3;
            var combined = new RemeshNative.IndexedMesh {
                positions = outer.positions.Concat(outer.positions.Select(p => p * .5f)).ToArray(),
                indices = outer.indices.Concat(outer.indices.Select(i => i + outer.positions.Length)).ToArray() };
            var input = StructureProxyInstancePrimitivesTests.Input(combined, Matrix4x4.identity);
            var candidate = new StructureProxyInstancePrimitiveCandidate {
                OwnerId = 0, Positions = outer.positions, Indices = outer.indices,
                InputTriangleIndices = Enumerable.Range(0, triangleCount * 2).ToArray(),
                HasContinuousSurfaceErrorBound = true,
                TriangleInputTriangleIndices = Enumerable.Range(0, triangleCount)
                    .Select(_ => Enumerable.Range(matchingDomain ? 0 : triangleCount, triangleCount).ToArray()).ToArray() };
            var method = typeof(StructureProxyInstancePrimitiveAssembly).GetMethod("Exterior",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            bool visible = (bool)method.Invoke(null, new object[] {
                candidate, input, new TriangleBvh(input.Positions, input.Indices), 100f, CancellationToken.None });
            Assert.AreEqual(matchingDomain, visible,
                "Another attributed profile domain cannot lend exterior visibility to this face.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PartialSlabRebuildsOnlyUnrepresentedProvenSurfaces(bool mirrored)
        {
            var mesh = StructureProxyInstancePrimitivesTests.Subdivide(StructureProxyInstancePrimitivesTests.LayeredPortico());
            var transform = mirrored ? Matrix4x4.TRS(new Vector3(10, 3, -2), Quaternion.Euler(0, 37, 0), new Vector3(-2, 1, .7f)) : Matrix4x4.identity;
            var input = StructureProxyInstancePrimitivesTests.Input(mesh, transform);
            // Match Capture's winding reversal for a mirrored instance.
            if (mirrored) for (int i = 0; i < input.Indices.Length; i += 3)
            { int saved = input.Indices[i + 1]; input.Indices[i + 1] = input.Indices[i + 2]; input.Indices[i + 2] = saved; }
            var beforePositions = (Vector3[])input.Positions.Clone(); var beforeIndices = (int[])input.Indices.Clone();
            var top = Enumerable.Range(0, mesh.indices.Length / 3).Where(f =>
            {
                var a = mesh.positions[mesh.indices[f * 3]]; var b = mesh.positions[mesh.indices[f * 3 + 1]]; var c = mesh.positions[mesh.indices[f * 3 + 2]];
                return Mathf.Min(a.y, Mathf.Min(b.y, c.y)) > 4.9f && Vector3.Dot(Vector3.Cross(b - a, c - a).normalized, Vector3.up) > .99f;
            }).ToArray();
            var primary = Empty(); primary.Positions = input.Positions;
            primary.Indices = top.SelectMany(f => input.Indices.Skip(f * 3).Take(3)).ToArray();
            primary.TrianglePatchIds = Enumerable.Repeat("existing-top", top.Length).ToArray();
            primary.Patches = new[] { new StructureProxyPatchReport { Id = "existing-top", OutputTriangles = top.Length } };
            primary.PersistentEvidence.PatchOwnerIds = new[] { new[] { 0 } };
            primary.PersistentEvidence.PatchSourceTriangleIds = new[] { top.Select(f => input.SourceTriangleIds[f]).ToArray() };
            primary.PersistentEvidence.PatchReasons = new[] { "Existing top only" };
            primary.SourceTriangles = input.Indices.Length / 3; primary.OmittedTriangles = primary.SourceTriangles - top.Length;
            var settings = new StructureProxySettings { MaxTriangleCount = top.Length + 1 };
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates, settings);
            Assert.AreEqual(1, result.AddedOwners);
            Assert.Greater(result.Result.TriangleCount, top.Length + 24, "Missing slab domains must supplement the two posts.");
            Assert.IsTrue(result.Result.BudgetExceeded, "All recovered surface triangles count against the unchanged budget.");
            CollectionAssert.AreEqual(primary.Indices, result.Result.Indices.Take(primary.Indices.Length));
            var topIds = new System.Collections.Generic.HashSet<int>(top.Select(f => input.SourceTriangleIds[f]));
            foreach (var ids in result.Result.PersistentEvidence.PatchSourceTriangleIds.Skip(1)) Assert.IsFalse(ids.Any(topIds.Contains));
            var localPositions = result.Result.Positions.Select(p => transform.inverse.MultiplyPoint3x4(p)).ToArray();
            Assert.Less(new TriangleBvh(localPositions, result.Result.Indices).Raycast(new Vector3(0, 2, .5f), Vector3.forward, 3).triangleIndex, 0);
            CollectionAssert.AreEqual(beforePositions, input.Positions); CollectionAssert.AreEqual(beforeIndices, input.Indices);
            Assert.IsFalse(candidates.Candidates[0].HasContinuousSurfaceErrorBound);
            Assert.IsTrue(candidates.Candidates[0].MeasuredParts.All(p => !p.HasContinuousSurfaceErrorBound));
            var sourceBvh = new TriangleBvh(input.Positions, input.Indices);
            var bounds = new Bounds(input.Positions[0], Vector3.zero); foreach (var p in input.Positions) bounds.Encapsulate(p);
            float epsilon = Mathf.Max(bounds.size.magnitude * .00001f, .000001f);
            float rayLength = Mathf.Max(bounds.size.magnitude * 2, .001f);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var type = typeof(StructureProxyInstancePrimitiveAssembly);
            var open = (System.Collections.Generic.List<StructureProxyInstancePrimitiveCandidate>)type.GetMethod("OpenSurfaceCandidates", flags).Invoke(null,
                new object[] { input, candidates.Candidates[0].MeasuredParts.Last(), topIds, settings, sourceBvh, epsilon, CancellationToken.None });
            Assert.IsNotEmpty(open);
            Assert.IsTrue(open.All(p => p.HasContinuousSurfaceErrorBound && p.ContinuousSurfaceErrorUpperBound >= 0));
            var mixed = (StructureProxyInstancePrimitiveCandidate)type.GetMethod("DisjointParts", flags).Invoke(null,
                new object[] { input, primary, candidates.Candidates[0], settings,
                    new System.Collections.Generic.List<Vector3>(primary.Positions), new System.Collections.Generic.List<int>(primary.Indices),
                    sourceBvh, rayLength, epsilon, CancellationToken.None, new System.Collections.Generic.List<string>(), false });
            Assert.IsNotNull(mixed); Assert.IsFalse(mixed.HasContinuousSurfaceErrorBound,
                "A mixed aggregate containing sampled box fits must not present its default zero as a proven exact bound.");

            // Regress the ordinary fallback path independently of the profile recognizer:
            // a rebuilt slab face can have a larger error than the earlier owner fit.
            var owner = candidates.Candidates[0]; owner.SampledCaptureSurfaceErrorUpperBound = 0;
            foreach (var part in owner.MeasuredParts) part.IsMeasuredSlab = false;
            var shiftedSlab = owner.MeasuredParts.Last(); var shift = transform.MultiplyVector(Vector3.forward * .05f);
            for (int i = 0; i < shiftedSlab.Positions.Length; i++) shiftedSlab.Positions[i] += shift;
            mixed = (StructureProxyInstancePrimitiveCandidate)type.GetMethod("DisjointParts", flags).Invoke(null,
                new object[] { input, primary, owner, settings,
                    new System.Collections.Generic.List<Vector3>(primary.Positions), new System.Collections.Generic.List<int>(primary.Indices),
                    sourceBvh, rayLength, epsilon, CancellationToken.None, new System.Collections.Generic.List<string>(), false });
            Assert.IsNotNull(mixed);
            Assert.Greater(mixed.SampledCaptureSurfaceErrorUpperBound, .025f,
                "The mixed report must include accepted offset surface bounds, not retain the zero owner bound.");
            Assert.IsFalse(mixed.HasContinuousSurfaceErrorBound);
            CollectionAssert.AreEqual(beforePositions, input.Positions); CollectionAssert.AreEqual(beforeIndices, input.Indices);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OpenSurfaceOverlapGuardRejectsOpposingCapsButAllowsTouchingEdges(bool boundaryOnly)
        {
            var candidate = new StructureProxyInstancePrimitiveCandidate { Positions = new[] { Vector3.zero, Vector3.right,
                Vector3.one - Vector3.forward, Vector3.up }, Indices = new[] { 0, 1, 2, 0, 2, 3 } };
            var existing = candidate.Positions.Select(p => p + (boundaryOnly ? Vector3.right : Vector3.zero)).ToList();
            var reversed = new System.Collections.Generic.List<int> { 0, 2, 1, 0, 3, 2 };
            var type = typeof(StructureProxyInstancePrimitiveAssembly);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var args = new object[] { candidate, existing, reversed, 1e-6f, CancellationToken.None };
            Assert.IsFalse((bool)type.GetMethod("Overlaps", flags).Invoke(null, args), "Legacy same-facing behavior remains unchanged.");
            Assert.AreEqual(!boundaryOnly, (bool)type.GetMethod("OverlapsAnyFacing", flags).Invoke(null, args));
        }

        [Test]
        public void FullyOmittedExteriorSupportIsAddedWithPlanarProvenanceAndFullBudget()
        {
            var input = Input(Matrix4x4.identity); var settings = new StructureProxySettings { MaxTriangleCount = 1 };
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, Empty(), candidates, settings);
            Assert.AreEqual(1, result.AddedOwners);
            Assert.AreEqual(12, result.Result.TriangleCount);
            Assert.IsTrue(result.Result.BudgetExceeded);
            Assert.AreEqual(12, result.Result.Patches.Length);
            Assert.IsTrue(result.Result.Patches.All(p => p.Normal.sqrMagnitude > .99f));
            Assert.IsTrue(result.Result.PersistentEvidence.PatchOwnerIds.All(o => o.SequenceEqual(new[] { 0 })));
        }

        [Test]
        public void PartialStructuralPartsLeaveRearLayerCountedAsOmitted()
        {
            var input = StructureProxyInstancePrimitivesTests.Input(
                StructureProxyInstancePrimitivesTests.LayeredPortico(), Matrix4x4.identity);
            var settings = new StructureProxySettings();
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            Assert.AreEqual(1, candidates.Candidates.Count);
            Assert.AreEqual("MeasuredStructuralParts", candidates.Candidates[0].Kind);
            var primary = Empty(); primary.SourceTriangles = input.Indices.Length / 3;
            primary.OmittedTriangles = primary.SourceTriangles;
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates, settings);
            Assert.AreEqual(1, result.AddedOwners);
            Assert.AreEqual(12, result.Result.OmittedTriangles, "The excluded rear layer must remain omitted.");
            Assert.AreEqual(primary.SourceTriangles, primary.OmittedTriangles, "Do not mutate the primary result.");
            foreach (var sources in result.Result.PersistentEvidence.PatchSourceTriangleIds)
                CollectionAssert.AreEqual(candidates.Candidates[0].SourceTriangleIds, sources);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PartlyRepresentedOwnerOnlyAcceptsStrictDisjointMeasuredParts(bool sharedSource)
        {
            var input = StructureProxyInstancePrimitivesTests.Input(
                StructureProxyInstancePrimitivesTests.LayeredPortico(), Matrix4x4.identity);
            var settings = new StructureProxySettings();
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            Assert.AreEqual("MeasuredStructuralParts", candidates.Candidates[0].Kind);
            var primary = Empty(); primary.Positions = input.Positions; primary.Indices = input.Indices.Take(36).ToArray();
            primary.TrianglePatchIds = Enumerable.Repeat("rear", 12).ToArray();
            primary.SourceTriangles = input.Indices.Length / 3; primary.OmittedTriangles = primary.SourceTriangles - 12;
            primary.Patches = new[] { new StructureProxyPatchReport { Id = "rear", OutputTriangles = 12 } };
            primary.PersistentEvidence.PatchOwnerIds = new[] { new[] { 0 } };
            primary.PersistentEvidence.PatchReasons = new[] { "rear layer already represented" };
            primary.PersistentEvidence.PatchSourceTriangleIds = new[] { sharedSource
                ? input.SourceTriangleIds.ToArray() : input.SourceTriangleIds.Take(12).ToArray() };
            var originalParts = candidates.Candidates[0].MeasuredParts;
            var originalPartIndices = originalParts.Select(p => (int[])p.Indices.Clone()).ToArray();
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates, settings);
            Assert.AreEqual(sharedSource ? 0 : 1, result.AddedOwners);
            Assert.AreEqual(sharedSource ? 12 : 48, result.Result.TriangleCount);
            Assert.AreEqual(12, primary.TriangleCount, "Do not alter existing geometry or provenance.");
            Assert.AreEqual(36, primary.OmittedTriangles);
            for (int i = 0; i < originalParts.Length; i++)
                CollectionAssert.AreEqual(originalPartIndices[i], originalParts[i].Indices,
                    "Missing supported PRIMARY roof must reject the profile without removing any generated support cap.");
            Assert.IsFalse(result.Decisions.Any(d => d.Contains("(coherent measured profile with atomic support-cap replacement)")),
                "A rejected recognizer must not be reported as an accepted profile.");
            Assert.IsTrue(result.Decisions.Any(d => d.StartsWith("Owner 0: coherent measured profile rejected: ")),
                "The rejected recognizer must retain its explicit rejection diagnostic.");
            if (!sharedSource) Assert.AreEqual(0, result.Result.OmittedTriangles);
        }

        [Test]
        public void RepresentedSlabDoesNotPreventIndependentOmittedSupportsOrGetDuplicated()
        {
            var input = StructureProxyInstancePrimitivesTests.Input(
                StructureProxyInstancePrimitivesTests.LayeredPortico(), Matrix4x4.identity);
            var settings = new StructureProxySettings();
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            var primary = Empty(); primary.Positions = input.Positions;
            primary.Indices = input.Indices.Take(36).Concat(input.Indices.Skip(108)).ToArray();
            primary.TrianglePatchIds = Enumerable.Repeat("rear-and-slab", 24).ToArray();
            primary.SourceTriangles = 48; primary.OmittedTriangles = 24;
            primary.Patches = new[] { new StructureProxyPatchReport { Id = "rear-and-slab", OutputTriangles = 24 } };
            primary.PersistentEvidence.PatchOwnerIds = new[] { new[] { 0 } };
            primary.PersistentEvidence.PatchReasons = new[] { "rear and lintel already represented" };
            primary.PersistentEvidence.PatchSourceTriangleIds = new[] {
                input.SourceTriangleIds.Take(12).Concat(input.SourceTriangleIds.Skip(36)).ToArray() };
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates, settings);
            Assert.AreEqual(1, result.AddedOwners); Assert.AreEqual(48, result.Result.TriangleCount);
            Assert.AreEqual(0, result.Result.OmittedTriangles);
            Assert.AreEqual(24, primary.TriangleCount);
            foreach (var sources in result.Result.PersistentEvidence.PatchSourceTriangleIds.Skip(1))
                Assert.IsTrue(sources.All(id => id >= 112 && id < 136), "Only previously omitted support faces may be claimed.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnyPrimaryOwnerContributionIncludingMixedPatchRejectsSupplement(bool mixed)
        {
            var input = Input(Matrix4x4.identity); var settings = new StructureProxySettings();
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            var primary = Represented(candidates.Candidates[0], mixed ? new[] { 0, 99 } : new[] { 0 });
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates, settings);
            Assert.AreEqual(0, result.AddedOwners); Assert.AreEqual(1, result.RejectedRepresentedOwners);
            Assert.AreEqual(12, result.Result.TriangleCount);
        }

        [Test]
        public void UnattributedSameFacingSurfaceOverlapRejectsInsteadOfDuplicating()
        {
            var input = Input(Matrix4x4.identity); var settings = new StructureProxySettings();
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            var primary = Represented(candidates.Candidates[0], 99);
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates, settings);
            Assert.AreEqual(0, result.AddedOwners); Assert.AreEqual(1, result.RejectedOverlapOwners);
        }

        [Test]
        public void IdenticalInstancesRetainIndependentExteriorDecisions()
        {
            var input = Input(Matrix4x4.identity, Matrix4x4.Scale(new Vector3(10, 2, 10)), Matrix4x4.Translate(Vector3.right * 10));
            var settings = new StructureProxySettings();
            var candidates = StructureProxyInstancePrimitives.Build(input, settings);
            candidates.Candidates.RemoveAll(c => c.OwnerId == 1);
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, Empty(), candidates, settings);
            Assert.AreEqual(1, result.AddedOwners); Assert.AreEqual(1, result.RejectedInteriorOwners);
            Assert.IsTrue(result.Result.PersistentEvidence.PatchOwnerIds.All(o => o.SequenceEqual(new[] { 2 })));
        }

        [Test]
        public void ProtectedBreakAndCancellationLeavePrimaryGeometryUntouched()
        {
            var input = Input(Matrix4x4.identity); var settings = new StructureProxySettings();
            var candidates = StructureProxyInstancePrimitives.Build(input, settings); var primary = Empty();
            settings.Regions = new[] { new StructureProxyRegion { Bounds = new Bounds(Vector3.zero, Vector3.one), ProtectBoundary = true } };
            var result = StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates, settings);
            Assert.AreEqual(1, result.RejectedProtectedOwners); Assert.AreEqual(0, primary.TriangleCount);
            Assert.Throws<OperationCanceledException>(() => StructureProxyInstancePrimitiveAssembly.Supplement(input, primary, candidates,
                settings, new CancellationToken(true)));
            Assert.AreEqual(0, primary.TriangleCount);
        }
    }
}
