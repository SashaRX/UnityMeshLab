using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Guarded = SashaRX.UnityMeshLab.StructureProxyNativeSurfaceSimplifier;
using Components = SashaRX.UnityMeshLab.StructureProxySourceComponents;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyGuardedComponentTests
    {
        internal static StructureProxyInput Make(Vector3[] positions, int[] indices, int[] owners = null, int[] ids = null)
        {
            int count = indices.Length / 3;
            return new StructureProxyInput {
                Positions = positions, Indices = indices, FaceOwners = owners ?? new int[count],
                SourceTriangleIds = ids ?? Enumerable.Range(100, count).ToArray(),
                FaceLocalTriangleIds = Enumerable.Range(0, count).ToArray(), FaceMaterials = new int[count]
            };
        }
        internal static StructureProxyInput Tetra(float x = 0) => Make(new[] {
            new Vector3(x, 0, 0), new Vector3(x + 1, 0, 0), new Vector3(x, 1, 0), new Vector3(x, 0, 1)
        }, new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 });
        internal static StructureProxyInput Grid(int n = 5)
        {
            var positions = new List<Vector3>(); var indices = new List<int>();
            for (int y = 0; y <= n; ++y) for (int x = 0; x <= n; ++x) positions.Add(new Vector3(x, y, 0));
            for (int y = 0; y < n; ++y) for (int x = 0; x < n; ++x) {
                int a = y * (n + 1) + x, b = a + 1, c = a + n + 1, d = c + 1;
                indices.AddRange(new[] { a, b, c, b, d, c });
            }
            return Make(positions.ToArray(), indices.ToArray());
        }
        internal static StructureProxyInput Combine(StructureProxyInput a, StructureProxyInput b)
        {
            var result = Make(a.Positions.Concat(b.Positions).ToArray(), a.Indices.Concat(b.Indices.Select(i => i + a.Positions.Length)).ToArray());
            return result;
        }
        sealed class FakeNative : Guarded.INativeBackend
        {
            internal int Version = 1, VersionCalls, Calls, Status;
            internal Exception VersionFailure, CallFailure;
            internal Func<uint[], uint[]> Proposal = indices => indices;
            internal Action DuringCall;
            internal byte[] LastLocks;
            internal uint[] LastIndices;
            internal bool MutateArguments;
            internal uint? CountOverride;
            internal float Qem;
            public int ConstraintVersion() { ++VersionCalls; if (VersionFailure != null) throw VersionFailure; return Version; }
            public int Simplify(byte[] bytes, uint[] indices, byte[] locks, float ratio, float error, uint[] output, out uint count, out float qem)
            {
                ++Calls; if (CallFailure != null) throw CallFailure;
                LastLocks = (byte[])locks.Clone(); LastIndices = (uint[])indices.Clone();
                uint[] candidate = Proposal(indices); Array.Copy(candidate, output, Math.Min(candidate.Length, output.Length));
                count = CountOverride ?? (uint)candidate.Length; qem = Qem;
                if (MutateArguments) { Array.Clear(bytes, 0, bytes.Length); Array.Clear(indices, 0, indices.Length); Array.Clear(locks, 0, locks.Length); }
                DuringCall?.Invoke(); return Status;
            }
        }
        static Guarded.Result Build(StructureProxyInput input, FakeNative backend = null, byte[] locks = null, CancellationToken token = default, int attempts = 3) =>
            Guarded.Build(input, new Guarded.Settings(maximumAttempts: attempts), locks, token, backend ?? new FakeNative());

        sealed class CachedIdentityCertifier : Guarded.IReplacementCertifier
        {
            Guarded.Certificate cached;
            public Guarded.Certificate Certify(Guarded.ReplacementRequest request, CancellationToken token) =>
                cached ?? (cached = new Guarded.ExactSourceCertifier().Certify(request, token));
        }
        sealed class TestOnlyCertifier : Guarded.IReplacementCertifier, Guarded.IAssemblyCertifier
        {
            internal bool ClaimExact;
            internal Guarded.AssemblyCertificate CachedAssembly;
            public Guarded.Certificate Certify(Guarded.ReplacementRequest request, CancellationToken token)
            {
                var gate = ClaimExact ? Guarded.Gate.ExactSourceUnchanged : Guarded.Gate.Certified;
                return new Guarded.Certificate(request, gate, gate, gate, gate, "Test-only injected gate; not a production geometric certificate.");
            }
            public Guarded.AssemblyCertificate Certify(Guarded.AssemblyRequest request, CancellationToken token) =>
                CachedAssembly ?? (CachedAssembly = new Guarded.AssemblyCertificate(request, Guarded.Gate.Certified, Guarded.Gate.Certified,
                    Guarded.Gate.Certified, "Test-only assembly binding."));
        }
        static StructureProxyInput CenteredSquare() => Make(new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0), new Vector3(.5f, .5f, 0) },
            new[] { 0, 1, 4, 1, 3, 4, 3, 2, 4, 2, 0, 4 });
        static FakeNative SquareReduction() => new FakeNative { Proposal = _ => new uint[] { 0, 1, 3, 0, 3, 2 } };

        [Test] public void ConstructorInputsCannotMutateInventoryAfterCertificateIssuance()
        {
            var input = Tetra(); var captured = Components.Build(input, 100);
            var faceList = new List<int> { 3, 2, 1, 0 };
            var component = new Components.Component(captured.Source, faceList, 0);
            bool callerFaceOrderPreserved = faceList.SequenceEqual(new[] { 3, 2, 1, 0 });
            var componentList = new List<Components.Component> { component };
            int[] faceComponents = captured.FaceComponents.ToArray(), slots = captured.PositionSlots.ToArray();
            byte[] locks = captured.RequiredLocks.ToArray();
            var inventory = new Components.Inventory(captured.Source, componentList, faceComponents, slots, locks, 1);
            var request = new Guarded.ReplacementRequest(inventory, component, input.Indices);
            var certificate = new Guarded.ExactSourceCertifier().Certify(request, default);
            var assemblyComponents = Build(input).Components.ToList();
            var assemblyRequest = new Guarded.AssemblyRequest(inventory, assemblyComponents);
            // Synthetic certificate tests object binding only, not geometric proof.
            var assemblyCertificate = new Guarded.AssemblyCertificate(assemblyRequest, Guarded.Gate.Certified,
                Guarded.Gate.Certified, Guarded.Gate.Certified, "Binding-only regression.");
            string fingerprint = component.Fingerprint;

            faceList[0] = 999; faceList.Clear();
            componentList[0] = Components.Build(Tetra(30), 100).Components[0]; componentList.Clear();
            faceComponents[0] = 99; slots[0] = 88; locks[0] = MeshoptNative.VertexLock;
            assemblyComponents.Clear();

            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, component.Faces);
            Assert.AreEqual(1, inventory.Components.Count); Assert.AreSame(component, inventory.Components[0]);
            CollectionAssert.AreEqual(captured.FaceComponents, inventory.FaceComponents);
            CollectionAssert.AreEqual(captured.PositionSlots, inventory.PositionSlots);
            CollectionAssert.AreEqual(captured.RequiredLocks, inventory.RequiredLocks);
            Assert.AreEqual(fingerprint, inventory.Components[0].Fingerprint);
            Assert.IsTrue(certificate.BoundAndPassed(request));
            Assert.AreEqual(1, assemblyRequest.Components.Count);
            Assert.AreSame(component, assemblyRequest.Inventory.Components[0]);
            Assert.IsTrue(assemblyCertificate.BoundAndPassed(assemblyRequest));
            Assert.IsTrue(callerFaceOrderPreserved, "Constructor must not sort caller-owned data.");
        }

        [Test] public void CachedIdentityCertificatesCannotAuthorizeDifferentProposalOrCapture()
        {
            var certifier = new CachedIdentityCertifier();
            var first = Guarded.Build(CenteredSquare(), new Guarded.Settings(maximumAttempts: 1), backend: new FakeNative(), certifier: certifier);
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.NativeReplacement, first.Components[0].Disposition);
            foreach (var input in new[] { CenteredSquare(), Tetra(20) }) {
                var backend = input.Positions.Length == 5 ? SquareReduction() : new FakeNative();
                var result = Guarded.Build(input, new Guarded.Settings(maximumAttempts: 1), backend: backend, certifier: certifier);
                Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
                Assert.IsTrue(result.Components[0].Reason.Contains("binding"));
            }
        }
        [Test] public void ExactUnchangedClaimsAreIndependentlyVerified()
        {
            var result = Guarded.Build(CenteredSquare(), new Guarded.Settings(maximumAttempts: 1), backend: SquareReduction(),
                certifier: new TestOnlyCertifier { ClaimExact = true });
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
            Assert.IsTrue(result.Components[0].Reason.Contains("exact-identity"));
        }
        [Test] public void LocalCertificatesCannotSkipFinalAssemblyAndFallbackClosure()
        {
            var result = Guarded.Build(CenteredSquare(), new Guarded.Settings(maximumAttempts: 1), backend: SquareReduction(), certifier: new TestOnlyCertifier());
            Assert.AreEqual(4, result.GlobalIndices.Count / 3);
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
            Assert.IsTrue(result.Components[0].Reason.Contains("RAW closure"));
        }
        [Test] public void ChangedResultRetainsImmutableOriginalGeometryDonorAndStaleAssemblyCannotPass()
        {
            var input = CenteredSquare(); var originalPositions = (Vector3[])input.Positions.Clone(); var originalIndices = (int[])input.Indices.Clone();
            var certifier = new TestOnlyCertifier();
            var result = Guarded.Build(input, new Guarded.Settings(maximumAttempts: 1), backend: SquareReduction(), certifier: certifier, assemblyCertifier: certifier);
            Assert.AreEqual(2, result.GlobalIndices.Count / 3); Assert.AreEqual(4, result.SourceGeometryDonor.FaceCount);
            Assert.IsTrue(result.Ledger.OutputFaces.All(f => f.ExactSourceFaceId == -1));
            Array.Clear(input.Indices, 0, input.Indices.Length); Array.Clear(input.Positions, 0, input.Positions.Length);
            CollectionAssert.AreEqual(originalPositions, result.SourceGeometryDonor.CopyPositions());
            for (int i = 0; i < originalIndices.Length; ++i) Assert.AreEqual(originalIndices[i], result.SourceGeometryDonor.Vertex(i));
            var stale = Guarded.Build(CenteredSquare(), new Guarded.Settings(maximumAttempts: 1), backend: SquareReduction(), certifier: certifier, assemblyCertifier: certifier);
            Assert.AreEqual(4, stale.GlobalIndices.Count / 3); Assert.IsTrue(stale.Components[0].Reason.Contains("RAW closure"));
        }
        [Test] public void VertexBudgetIsCheckedBeforeCloningAndBackendProbeEvenWithNoFaces()
        {
            var native = new FakeNative();
            var excessive = Make(new Vector3[7], new[] { 0, 1, 2 });
            Assert.Throws<ArgumentException>(() => Guarded.Build(excessive, new Guarded.Settings(maximumSourceFaces: 2), backend: native));
            var empty = Make(new Vector3[7], Array.Empty<int>());
            Assert.Throws<ArgumentException>(() => Guarded.Build(empty, new Guarded.Settings(maximumSourceFaces: 2), backend: native));
            Assert.AreEqual(0, native.VersionCalls);
        }

        [Test] public void EdgeComponentsVertexAssembliesAndNearCracksAreDistinct()
        {
            var input = Make(new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0),
                Vector3.left, Vector3.down, new Vector3(0, 0, .0000001f), new Vector3(-1, 0, .0000001f), new Vector3(0, -1, .0000001f) },
                new[] { 0, 1, 2, 1, 3, 2, 0, 4, 5, 6, 7, 8 });
            var inventory = Components.Build(input, 100);
            Assert.AreEqual(3, inventory.Components.Count); Assert.AreEqual(2, inventory.AssemblyCount);
            CollectionAssert.AreEquivalent(Enumerable.Range(0, 4), inventory.Components.SelectMany(c => c.Faces));
            Assert.AreEqual(inventory.Components[0].AssemblyId, inventory.Components[1].AssemblyId);
            Assert.AreNotEqual(inventory.Components[0].AssemblyId, inventory.Components[2].AssemblyId);
            foreach (int v in new[] { 0, 1, 2, 4, 5 }) Assert.AreEqual(MeshoptNative.VertexLock, inventory.RequiredLocks[v]);
            Assert.AreEqual(0, inventory.RequiredLocks[3]); Assert.AreEqual(0, inventory.RequiredLocks[6]);
        }
        [Test] public void CoincidentOwnersAreNotMergedButTheirStarsAreProtected()
        {
            var input = Make(new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.down },
                new[] { 0, 1, 2, 1, 0, 3 }, new[] { 7, 9 });
            var inventory = Components.Build(input, 100);
            Assert.AreEqual(2, inventory.Components.Count); Assert.AreEqual(1, inventory.AssemblyCount);
            Assert.IsTrue(inventory.RequiredLocks.All(v => v == MeshoptNative.VertexLock));
        }
        [Test] public void ComponentIdsAndFingerprintsSurviveReorderedFaces()
        {
            var input = Combine(Tetra(), Tetra(3)); var first = Components.Build(input, 100);
            int count = input.FaceOwners.Length;
            input.Indices = Enumerable.Range(0, count).Reverse().SelectMany(f => input.Indices.Skip(f * 3).Take(3)).ToArray();
            Array.Reverse(input.SourceTriangleIds); Array.Reverse(input.FaceLocalTriangleIds); Array.Reverse(input.FaceOwners); Array.Reverse(input.FaceMaterials);
            var second = Components.Build(input, 100);
            CollectionAssert.AreEqual(first.Components.Select(c => c.Id), second.Components.Select(c => c.Id));
            CollectionAssert.AreEqual(first.Components.Select(c => c.Fingerprint), second.Components.Select(c => c.Fingerprint));
        }
        [Test] public void CaptureAndReturnedPositionsAreDetachedFromDonorArrays()
        {
            var input = Tetra(); var positions = (Vector3[])input.Positions.Clone(); var indices = (int[])input.Indices.Clone();
            var ids = (int[])input.SourceTriangleIds.Clone(); var local = (int[])input.FaceLocalTriangleIds.Clone(); var materials = (int[])input.FaceMaterials.Clone();
            var owners = (int[])input.FaceOwners.Clone();
            var result = Build(input, new FakeNative { MutateArguments = true });
            CollectionAssert.AreEqual(positions, input.Positions); CollectionAssert.AreEqual(indices, input.Indices);
            CollectionAssert.AreEqual(ids, input.SourceTriangleIds); CollectionAssert.AreEqual(local, input.FaceLocalTriangleIds);
            CollectionAssert.AreEqual(materials, input.FaceMaterials); CollectionAssert.AreEqual(owners, input.FaceOwners);
            var copy = result.CopyPositions(); copy[0] = Vector3.one * 500;
            Assert.AreEqual(positions[0], result.CopyPositions()[0]);
            var inventory = Components.Build(input, 100); input.Positions[0] = Vector3.one * 100;
            Assert.AreEqual(positions[0], inventory.Source.Position(0));
        }
        [Test] public void CompactRemappingPropagatesProtectAndLockToAllPositionWedges()
        {
            var input = Make(new[] { Vector3.one * 90, Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(1, 1, 0), Vector3.right, Vector3.up }, new[] { 1, 2, 3, 5, 4, 6 });
            var locks = new byte[input.Positions.Length]; locks[2] = MeshoptNative.VertexProtect; locks[3] = MeshoptNative.VertexLock;
            var native = new FakeNative(); Build(input, native, locks);
            CollectionAssert.AreEqual(new byte[] { 0, 2, 1, 0, 2, 1 }, native.LastLocks);
            CollectionAssert.AreEqual(new uint[] { 0, 1, 2, 4, 3, 5 }, native.LastIndices);
            Assert.AreEqual(2, locks[2]); Assert.AreEqual(0, locks[5]);
        }
        [Test] public void InvalidMasksCountsAndIndicesNeverReachNative()
        {
            var input = Tetra(); var native = new FakeNative();
            Assert.Throws<ArgumentException>(() => Build(input, native, new byte[3]));
            Assert.Throws<ArgumentException>(() => Build(input, native, new byte[] { 0, 0, 0, 4 }));
            input.Indices[0] = 100;
            Assert.Throws<ArgumentException>(() => Build(input, native));
            Assert.AreEqual(0, native.VersionCalls); Assert.AreEqual(0, native.Calls);
        }
        [Test] public void MissingAbiAndEntryPointNeverUseUnconstrainedNative()
        {
            foreach (var native in new[] { new FakeNative { Version = 0 }, new FakeNative { Version = 2 },
                new FakeNative { VersionFailure = new EntryPointNotFoundException() }, new FakeNative { VersionFailure = new DllNotFoundException() } }) {
                var result = Build(Tetra(), native);
                Assert.AreEqual(0, native.Calls); Assert.AreEqual(4, result.GlobalIndices.Count / 3);
                Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
            }
            var missingCall = Build(Tetra(), new FakeNative { CallFailure = new EntryPointNotFoundException() });
            Assert.IsTrue(missingCall.Components[0].Reason.Contains("unavailable"));
        }
        [Test] public void ClosedVolumeSurvivesAndGlobalReverseFallsBack()
        {
            var input = Tetra(100000); var accepted = Build(input);
            Assert.IsTrue(accepted.Components[0].SourceClosedVolume); Assert.Greater(accepted.Components[0].OutputSignedVolume, 0);
            var reverse = new FakeNative { Proposal = indices => Enumerable.Range(0, indices.Length / 3)
                .SelectMany(f => new[] { indices[f * 3], indices[f * 3 + 2], indices[f * 3 + 1] }).ToArray() };
            var rejected = Build(input, reverse);
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, rejected.Components[0].Disposition);
            Assert.IsTrue(rejected.Components[0].Reason.Contains("reversed"));
            Assert.AreEqual(accepted.Components[0].SourceSignedVolume, rejected.Components[0].OutputSignedVolume);
        }
        [Test] public void OppositeFlatFacesAreNotAClosedVolume()
        {
            var input = Make(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2, 0, 2, 1 });
            var result = Build(input);
            Assert.IsFalse(result.Components[0].SourceClosedVolume); Assert.AreEqual(2, result.GlobalIndices.Count / 3);
            Assert.AreEqual(0, result.Components[0].Attempts.Count);
        }
        [Test] public void DegenerateDuplicateWindingAndNonmanifoldProposalsFallbackWholeComponent()
        {
            var proposals = new[] {
                new uint[] { 0, 0, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 },
                new uint[] { 0, 2, 1, 0, 2, 1, 1, 2, 3, 2, 0, 3 },
                new uint[] { 0, 1, 2, 0, 1, 3, 1, 2, 3, 2, 0, 3 },
                new uint[] { 0, 2, 1, 0, 1, 3, 0, 1, 2, 2, 0, 3 }
            };
            foreach (var proposal in proposals) {
                var input = Tetra(); var result = Build(input, new FakeNative { Proposal = _ => proposal });
                Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
                CollectionAssert.AreEqual(input.Indices, result.GlobalIndices);
                CollectionAssert.AreEqual(input.SourceTriangleIds, result.Components[0].ExactSourceIds);
                Assert.IsTrue(result.Components[0].Reason.Contains("invalid topology"));
            }
        }
        [Test] public void InvalidNativeStatusCountIndexAndErrorAreRejected()
        {
            var cases = new[] { new FakeNative { Status = 7 }, new FakeNative { CountOverride = 0 }, new FakeNative { CountOverride = 100 },
                new FakeNative { CountOverride = 2 }, new FakeNative { Qem = float.NaN }, new FakeNative { Qem = -1 },
                new FakeNative { Proposal = _ => new uint[] { 0, 1, 100 } } };
            foreach (var native in cases) {
                var result = Build(Tetra(), native);
                Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
                Assert.AreEqual(3, native.Calls); Assert.AreEqual(4, result.GlobalIndices.Count / 3);
            }
        }
        [Test] public void TinyDisconnectedComponentsAreNeverPrunedAndFailureIsLocal()
        {
            var input = Combine(Tetra(), Make(new[] { new Vector3(10, 0, 0), new Vector3(10.00001f, 0, 0), new Vector3(10, .00001f, 0) }, new[] { 0, 1, 2 }));
            var native = new FakeNative { Proposal = indices => indices.Length == 3 ? Array.Empty<uint>() : indices };
            var result = Build(input, native);
            Assert.AreEqual(5, result.GlobalIndices.Count / 3); Assert.AreEqual(5, result.Ledger.SourceFaces.Count);
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.NativeReplacement, result.Components[0].Disposition);
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[1].Disposition);
            Assert.IsTrue(result.Ledger.SourceFaces.All(f => f.RetainedAsBakeDonor));
        }
        [Test] public void NativeFaceReorderRetainsExactAttribution()
        {
            var input = Tetra(); var native = new FakeNative { Proposal = indices => Enumerable.Range(0, indices.Length / 3).Reverse()
                .SelectMany(f => new[] { indices[f * 3 + 1], indices[f * 3 + 2], indices[f * 3] }).ToArray() };
            var result = Build(input, native);
            CollectionAssert.AreEqual(input.SourceTriangleIds.Reverse(), result.Ledger.OutputFaces.Select(f => f.ExactSourceFaceId));
            Assert.IsTrue(result.Ledger.OutputFaces.All(f => f.GeneratingComponentId == "0:100"));
            Assert.AreEqual(Guarded.Gate.ExactSourceUnchanged, result.Components[0].Attempts[0].Certificate.SourceRelativeCrossings);
        }
        [Test] public void RetriesAreBoundedDeterministicAndLockBoundaryOnLastTier()
        {
            var native = new FakeNative { Proposal = _ => Array.Empty<uint>() };
            var a = Build(Grid(), native); var b = Build(Grid(), native);
            Assert.AreEqual(6, native.Calls);
            CollectionAssert.AreEqual(a.Components[0].Attempts.Select(x => (x.TargetRatio, x.AbsoluteQemTarget, x.Reason)),
                b.Components[0].Attempts.Select(x => (x.TargetRatio, x.AbsoluteQemTarget, x.Reason)));
            Assert.AreEqual(0, a.Components[0].Attempts[0].CompactLocks.Count(v => v != 0));
            Assert.AreEqual(20, a.Components[0].Attempts[2].CompactLocks.Count(v => (v & MeshoptNative.VertexLock) != 0));
        }
        [Test] public void CancellationBeforeAndDuringNativeReturnsNoPartialResult()
        {
            var input = Combine(Tetra(), Tetra(3)); var original = (int[])input.Indices.Clone();
            using (var cancellation = new CancellationTokenSource()) {
                cancellation.Cancel(); Guarded.Result published = null;
                Assert.Throws<OperationCanceledException>(() => published = Build(input, token: cancellation.Token)); Assert.IsNull(published);
            }
            using (var cancellation = new CancellationTokenSource()) {
                var native = new FakeNative { DuringCall = () => cancellation.Cancel() }; Guarded.Result published = null;
                Assert.Throws<OperationCanceledException>(() => published = Build(input, native, token: cancellation.Token));
                Assert.IsNull(published); Assert.AreEqual(1, native.Calls);
            }
            CollectionAssert.AreEqual(original, input.Indices);
        }
        [Test] public void SourceDefectsAndWorkLimitsRetainWholeRawDomains()
        {
            var input = Tetra(); var result = Guarded.Build(input, new Guarded.Settings(maximumComponentFaces: 2), backend: new FakeNative());
            Assert.AreEqual(0, result.Components[0].Attempts.Count); Assert.AreEqual(4, result.GlobalIndices.Count / 3);
            Assert.Throws<ArgumentException>(() => Guarded.Build(input, new Guarded.Settings(maximumSourceFaces: 2), backend: new FakeNative()));
            input.Indices[1] = input.Indices[0]; result = Build(input);
            Assert.IsTrue(result.Components.All(c => c.Disposition == StructureProxyCoverageLedger.Disposition.RawComponentFallback));
            Assert.AreEqual(4, result.Ledger.SourceFaces.Count);
        }
        [Test] public void ChangedPlanarTriangulationIsDiagnosticUntilExactCertificatesExist()
        {
            var input = Make(new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) }, new[] { 0, 1, 2, 1, 3, 2 });
            var native = new FakeNative { Proposal = _ => new uint[] { 0, 1, 3, 0, 3, 2 } };
            var result = Build(input, native, attempts: 1);
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
            Assert.AreEqual(Guarded.Gate.Unavailable, result.Components[0].Attempts[0].Certificate.Apertures);
            CollectionAssert.AreEqual(input.Indices, result.GlobalIndices);
        }
        [Test] public void RealAbiOneUsesConstrainedZeroAttributePathAndPreservesTetra()
        {
            Assert.AreEqual(1, MeshoptNative.meshoptConstraintVersion());
            var input = Tetra(); var result = Guarded.Build(input, new Guarded.Settings(.25f, 1));
            Assert.AreEqual(1, result.NativeAbi); Assert.AreEqual(4, result.GlobalIndices.Count / 3);
            Assert.IsTrue(result.Components[0].SourceClosedVolume); Assert.Greater(result.Components[0].OutputSignedVolume, 0);
            Assert.Greater(result.Components[0].Attempts.Count, 0);
        }
        [Test] public void RealNativeDiagnosticReductionDoesNotBecomeAcceptedReduction()
        {
            var input = Grid(10); var result = Guarded.Build(input, new Guarded.Settings(.25f, .1f));
            Assert.IsTrue(result.Components[0].Attempts.Any(a => a.NativeStatus == 0 && a.OutputTriangles > 0 && a.OutputTriangles < 200));
            Assert.AreEqual(200, result.GlobalIndices.Count / 3);
            Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
        }
        [Test] public void RealNativeAbiRejectsInvalidLockCountMaskAndIndex()
        {
            var vertices = new byte[36]; var data = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }; Buffer.BlockCopy(data, 0, vertices, 0, vertices.Length);
            int Call(byte[] locks, uint count, uint[] indices) => MeshoptNative.meshoptSimplifyConstrained(vertices, 3, 12, indices, 3,
                Array.Empty<float>(), 0, Array.Empty<float>(), 0, locks, count, .5f, 1, MeshoptNative.SimplifyErrorAbsolute, new uint[3], out _, out _);
            Assert.AreNotEqual(0, Call(new byte[3], 2, new uint[] { 0, 1, 2 }));
            Assert.AreNotEqual(0, Call(new byte[] { 0, 4, 0 }, 3, new uint[] { 0, 1, 2 }));
            Assert.AreNotEqual(0, Call(new byte[3], 3, new uint[] { 0, 1, 3 }));
        }
    }
}
