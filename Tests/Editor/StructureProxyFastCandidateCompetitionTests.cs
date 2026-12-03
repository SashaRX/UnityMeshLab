using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public partial class StructureProxyPlanarUnionTests
    {
        static StructureProxyGridMesher.Output FastCandidate(StructureProxyBuilder.Patch patch, StructureProxySettings settings)
        {
            var output = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyExactDomain.TryEmit(patch, settings, output, CancellationToken.None, out _) ||
                StructureProxySimpleDomain.TryEmit(patch, settings, output, CancellationToken.None, out _));
            return output;
        }

        [TestCase(-.001f)]
        [TestCase(.001f)]
        public void FastCompetitionSelectsFewerCertifiedTrianglesWithoutPublishing(float height)
        {
            var source = Kink(height);
            var patch = Patch(source.Indices.Select(i => source.Positions[i]).ToArray());
            var settings = Settings(); var fast = FastCandidate(patch, settings);
            var positions = fast.Positions.ToArray(); var indices = fast.Indices.ToArray();
            long remaining = 20000000;
            Assert.IsTrue(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out var candidate, out var proof), proof.RejectionStage);
            Assert.Less(candidate.Indices.Count, fast.Indices.Count);
            Assert.IsTrue(proof.HasGlobalSurfaceErrorBound);
            Assert.AreEqual(0, proof.FilledHoles); Assert.AreEqual(0, proof.RemovedComponents);
            Assert.LessOrEqual(proof.ErrorBound, .055f); Assert.Greater(proof.WorkComparisons, 0);
            Assert.AreEqual(20000000 - proof.WorkComparisons, remaining);
            CollectionAssert.AreEqual(positions, fast.Positions); CollectionAssert.AreEqual(indices, fast.Indices);
            Assert.AreEqual(0, patch.Report.OutputTriangles);
            Assert.IsTrue(candidate.PatchIds.All(id => id == patch.Report.Id));
        }

        [Test]
        public void FastCompetitionPrefersFastOnEqualCount()
        {
            var patch = Patch(Rectangle(0, 0, 2, 2)); var settings = Settings();
            var fast = FastCandidate(patch, settings); long remaining = 20000000;
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out var candidate, out var proof));
            Assert.IsNull(candidate); Assert.Greater(proof.WorkComparisons, 0);
            Assert.AreEqual(6, fast.Indices.Count);
        }

        [TestCase(0L)]
        [TestCase(1L)]
        public void FastCompetitionExhaustionKeepsFastAndDoesNotReplenish(long quota)
        {
            var source = Kink(-.001f); var patch = Patch(source.Indices.Select(i => source.Positions[i]).ToArray());
            var settings = Settings(); var fast = FastCandidate(patch, settings);
            var original = fast.Indices.ToArray(); long remaining = quota;
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out var candidate, out var proof));
            Assert.IsNull(candidate); Assert.AreEqual(0, remaining);
            Assert.GreaterOrEqual(proof.WorkComparisons, quota);
            CollectionAssert.AreEqual(original, fast.Indices);
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out candidate, out proof));
            Assert.AreEqual(0, proof.WorkComparisons); Assert.AreEqual(0, remaining);
        }

        [Test]
        public void FastCompetitionDebitsSuccessfulButUnselectedAttemptsFromOnePool()
        {
            var patch = Patch(Rectangle(0, 0, 2, 2)); var settings = Settings();
            var fast = FastCandidate(patch, settings); long remaining = 20000000;
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out _, out var first));
            long afterFirst = remaining;
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out _, out var second));
            Assert.Greater(first.WorkComparisons, 0); Assert.Greater(second.WorkComparisons, 0);
            Assert.AreEqual(20000000 - first.WorkComparisons, afterFirst);
            Assert.AreEqual(afterFirst - second.WorkComparisons, remaining);
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        public void FastCompetitionCannotMoveProtectedBoundaryOrOpening(bool boundary, bool opening)
        {
            var source = Kink(-.001f); var patch = Patch(source.Indices.Select(i => source.Positions[i]).ToArray());
            var settings = Settings();
            settings.Regions = new[] { new StructureProxyRegion { Bounds = new Bounds(Vector3.one, Vector3.one * 10),
                ProtectBoundary = boundary, ProtectOpenings = opening } };
            var fast = FastCandidate(patch, settings); var original = fast.Indices.ToArray(); long remaining = 20000000;
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out var candidate, out _));
            Assert.IsNull(candidate); CollectionAssert.AreEqual(original, fast.Indices);
        }

        [Test]
        public void FastCompetitionCannotApplyComponentRemovalOrFillPolicy()
        {
            var source = Kink(-.001f); var patch = Patch(source.Indices.Select(i => source.Positions[i]).ToArray());
            var settings = Settings(); settings.MinimumComponentArea = 100; settings.FillSmallHoles = true;
            settings.MaximumHoleArea = 100; settings.MaximumHoleDiameter = 100;
            var fast = FastCandidate(patch, settings); long remaining = 20000000;
            Assert.IsTrue(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out var candidate, out var proof));
            Assert.Greater(candidate.Indices.Count, 0); Assert.IsTrue(proof.HasGlobalSurfaceErrorBound);
            Assert.AreEqual(0, proof.RemovedComponents); Assert.AreEqual(0, proof.FilledHoles);
            Assert.AreEqual(100, settings.MinimumComponentArea); Assert.IsTrue(settings.FillSmallHoles);
        }

        [TestCase(0f)]
        [TestCase(float.NaN)]
        public void FastCompetitionOptionalProofFailureLeavesFastUntouched(float limit)
        {
            var source = Kink(-.001f); var patch = Patch(source.Indices.Select(i => source.Positions[i]).ToArray());
            var settings = Settings(); var fast = FastCandidate(patch, settings); var original = fast.Indices.ToArray();
            long remaining = 20000000;
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, limit,
                ref remaining, CancellationToken.None, out var candidate, out _));
            Assert.IsNull(candidate); CollectionAssert.AreEqual(original, fast.Indices);
        }

        [Test]
        public void FastCompetitionCancellationPropagatesWithoutPublication()
        {
            var patch = Patch(Rectangle(0, 0, 2, 2)); var settings = Settings();
            var fast = FastCandidate(patch, settings); long remaining = 20000000;
            Assert.Throws<OperationCanceledException>(() => StructureProxyPersistentBuilder.TryImproveFastCandidate(
                patch, settings, fast, .055f, ref remaining, new CancellationToken(true), out _, out _));
            Assert.AreEqual(20000000, remaining); Assert.AreEqual(6, fast.Indices.Count);
        }

        [Test]
        public void FastCompetitionSkipsAlreadyMinimalTriangle()
        {
            var patch = Patch(Vector3.zero, Vector3.right, Vector3.up); var settings = Settings();
            var fast = FastCandidate(patch, settings); long remaining = 20000000;
            Assert.IsFalse(StructureProxyPersistentBuilder.TryImproveFastCandidate(patch, settings, fast, .055f,
                ref remaining, CancellationToken.None, out var candidate, out var proof));
            Assert.IsNull(candidate); Assert.AreEqual(0, proof.WorkComparisons); Assert.AreEqual(20000000, remaining);
        }

        [Test]
        public void DetachedCandidateAppendOffsetsIndicesAndCancellationIsAtomic()
        {
            var patch = Patch(Rectangle(0, 0, 2, 2)); var fast = FastCandidate(patch, Settings());
            var output = new StructureProxyGridMesher.Output(); output.Positions.Add(Vector3.back);
            Assert.Throws<OperationCanceledException>(() => StructureProxyPersistentBuilder.AppendCandidate(fast, output, new CancellationToken(true)));
            Assert.AreEqual(1, output.Positions.Count); Assert.IsEmpty(output.Indices); Assert.IsEmpty(output.PatchIds);
            StructureProxyPersistentBuilder.AppendCandidate(fast, output, CancellationToken.None);
            CollectionAssert.AreEqual(fast.Indices.Select(i => i + 1), output.Indices);
            CollectionAssert.AreEqual(fast.PatchIds, output.PatchIds);
            Assert.AreEqual(Vector3.back, output.Positions[0]);
        }
    }
}
