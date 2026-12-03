using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached, bounded ABI-1 adapter. Native QEM error is not a Hausdorff
    /// certificate. No Unity objects, scene publication or implicit unconstrained fallback.</summary>
    internal static class StructureProxyNativeSurfaceSimplifier
    {
        internal sealed class Settings
        {
            internal readonly float TargetRatio, AbsoluteQemError;
            internal readonly int MaximumAttempts, MaximumSourceFaces, MaximumComponentFaces;
            internal Settings(float targetRatio = .25f, float absoluteQemError = .05f,
                int maximumAttempts = 3, int maximumSourceFaces = 200000, int maximumComponentFaces = 10000)
            {
                if (!StructureProxySourceComponents.Finite(targetRatio) || targetRatio <= 0 || targetRatio > 1 ||
                    !StructureProxySourceComponents.Finite(absoluteQemError) || absoluteQemError < 0 ||
                    maximumAttempts < 1 || maximumAttempts > 3 || maximumSourceFaces < 1 || maximumComponentFaces < 1)
                    throw new ArgumentException("Invalid bounded simplification settings.");
                TargetRatio = targetRatio; AbsoluteQemError = absoluteQemError; MaximumAttempts = maximumAttempts;
                MaximumSourceFaces = maximumSourceFaces; MaximumComponentFaces = maximumComponentFaces;
            }
        }

        internal interface INativeBackend
        {
            int ConstraintVersion();
            int Simplify(byte[] vertexData, uint[] indices, byte[] locks, float ratio, float error,
                uint[] output, out uint outputCount, out float qemError);
        }

        internal sealed class NativeBackend : INativeBackend
        {
            public int ConstraintVersion() => MeshoptNative.meshoptConstraintVersion();
            public int Simplify(byte[] vertexData, uint[] indices, byte[] locks, float ratio, float error,
                uint[] output, out uint outputCount, out float qemError) =>
                MeshoptNative.meshoptSimplifyConstrained(vertexData, (uint)locks.Length, 12,
                    indices, (uint)indices.Length, Array.Empty<float>(), 0, Array.Empty<float>(), 0,
                    locks, (uint)locks.Length, ratio, error, MeshoptNative.SimplifyErrorAbsolute,
                    output, out outputCount, out qemError);
        }

        // Capability boundary for the next increment: all four gates must be proved by
        // a real source-bound implementation. This increment supplies only exact identity.
        // No configurable "trust native", success Boolean or assumed contact permission.
        internal enum Gate { Unavailable, Rejected, ExactSourceUnchanged, Certified }
        internal sealed class Certificate
        {
            internal readonly ReplacementRequest Request;
            internal readonly Gate SurfaceDistance, SourceRelativeCrossings, Apertures, DomainAndAttributes;
            internal readonly string Reason;
            internal bool Passed => Pass(SurfaceDistance) && Pass(SourceRelativeCrossings) && Pass(Apertures) && Pass(DomainAndAttributes);
            static bool Pass(Gate gate) => gate == Gate.ExactSourceUnchanged || gate == Gate.Certified;
            internal Certificate(ReplacementRequest request, Gate surfaceDistance, Gate crossings, Gate apertures, Gate domainAndAttributes, string reason)
            { Request = request; SurfaceDistance = surfaceDistance; SourceRelativeCrossings = crossings; Apertures = apertures; DomainAndAttributes = domainAndAttributes; Reason = reason; }
            internal bool BoundAndPassed(ReplacementRequest request)
            {
                if (!ReferenceEquals(Request, request) || !Passed) return false;
                bool claimsUnchanged = SurfaceDistance == Gate.ExactSourceUnchanged || SourceRelativeCrossings == Gate.ExactSourceUnchanged ||
                    Apertures == Gate.ExactSourceUnchanged || DomainAndAttributes == Gate.ExactSourceUnchanged;
                return !claimsUnchanged || TryExactSourceIds(request.Inventory.Source, request.Component, request.GlobalIndices, out _);
            }
        }
        internal interface IReplacementCertifier
        {
            // The immutable request binds this evaluation to source + exact float32 proposal.
            // Crossings means source-relative locus and affected neighbours, not pair counts.
            Certificate Certify(ReplacementRequest request, CancellationToken token);
        }
        internal sealed class ReplacementRequest
        {
            internal readonly StructureProxySourceComponents.Inventory Inventory;
            internal readonly StructureProxySourceComponents.Component Component;
            internal readonly ReadOnlyCollection<int> GlobalIndices;
            internal ReplacementRequest(StructureProxySourceComponents.Inventory inventory, StructureProxySourceComponents.Component component, int[] indices)
            { Inventory = inventory; Component = component; GlobalIndices = Array.AsReadOnly((int[])indices.Clone()); }
        }
        internal sealed class ExactSourceCertifier : IReplacementCertifier
        {
            public Certificate Certify(ReplacementRequest request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                bool identical = TryExactSourceIds(request.Inventory.Source, request.Component, request.GlobalIndices, out _);
                var gate = identical ? Gate.ExactSourceUnchanged : Gate.Unavailable;
                return new Certificate(request, gate, gate, gate, gate, identical ? "Exact oriented source-index multiset unchanged." :
                    "Changed proposal is diagnostic-only: continuous distance, source-relative crossing, aperture and attribute/domain certificates unavailable.");
            }
        }

        internal sealed class AssemblyRequest
        {
            internal readonly StructureProxySourceComponents.Inventory Inventory;
            internal readonly ReadOnlyCollection<ComponentResult> Components;
            internal AssemblyRequest(StructureProxySourceComponents.Inventory inventory, List<ComponentResult> components)
            { Inventory = inventory; Components = components.ToList().AsReadOnly(); }
        }
        internal interface IAssemblyCertifier
        {
            // Must validate the final float32 assembly, including changed/RAW neighbour
            // interactions and unchanged crossing loci. Local certificates are insufficient.
            AssemblyCertificate Certify(AssemblyRequest request, CancellationToken token);
        }
        internal sealed class AssemblyCertificate
        {
            internal readonly AssemblyRequest Request;
            internal readonly Gate SourceRelativeCrossings, Apertures, DomainCoverage;
            internal readonly string Reason;
            internal AssemblyCertificate(AssemblyRequest request, Gate crossings, Gate apertures, Gate coverage, string reason)
            { Request = request; SourceRelativeCrossings = crossings; Apertures = apertures; DomainCoverage = coverage; Reason = reason; }
            internal bool BoundAndPassed(AssemblyRequest request) => ReferenceEquals(Request, request) &&
                SourceRelativeCrossings == Gate.Certified && Apertures == Gate.Certified && DomainCoverage == Gate.Certified;
        }

        internal sealed class Attempt
        {
            internal readonly int Number, NativeStatus, OutputTriangles;
            internal readonly float TargetRatio, AbsoluteQemTarget, NativeQemError;
            internal readonly string Reason;
            internal readonly ReadOnlyCollection<int> DiagnosticGlobalIndices;
            internal readonly ReadOnlyCollection<byte> CompactLocks;
            internal readonly Certificate Certificate;
            internal Attempt(int number, int nativeStatus, float ratio, float error, float qem,
                string reason, int[] indices, byte[] locks, Certificate certificate)
            {
                Number = number; NativeStatus = nativeStatus; TargetRatio = ratio; AbsoluteQemTarget = error; NativeQemError = qem;
                Reason = reason; OutputTriangles = indices.Length / 3; DiagnosticGlobalIndices = Array.AsReadOnly((int[])indices.Clone());
                CompactLocks = Array.AsReadOnly((byte[])locks.Clone()); Certificate = certificate;
            }
        }
        internal sealed class ComponentResult
        {
            internal readonly StructureProxySourceComponents.Component Component;
            internal readonly StructureProxyCoverageLedger.Disposition Disposition;
            internal readonly string Reason, BaselineTopology;
            internal readonly double SourceSignedVolume, OutputSignedVolume, SourceArea;
            internal readonly bool SourceClosedVolume;
            internal readonly ReadOnlyCollection<int> GlobalIndices, ExactSourceIds;
            internal readonly ReadOnlyCollection<Attempt> Attempts;
            internal ComponentResult(StructureProxySourceComponents.Component component, StructureProxyCoverageLedger.Disposition disposition,
                string reason, string baseline, double sourceVolume, double outputVolume, double area, bool closed,
                int[] indices, int[] sourceIds, List<Attempt> attempts)
            {
                Component = component; Disposition = disposition; Reason = reason; BaselineTopology = baseline;
                SourceSignedVolume = sourceVolume; OutputSignedVolume = outputVolume; SourceArea = area; SourceClosedVolume = closed;
                GlobalIndices = Array.AsReadOnly((int[])indices.Clone()); ExactSourceIds = Array.AsReadOnly((int[])sourceIds.Clone()); Attempts = attempts.AsReadOnly();
            }
        }
        internal sealed class Result
        {
            readonly Vector3[] positions;
            // Original per-face corners/provenance survive even if the caller discards
            // or mutates its input after this build. This is geometry donation evidence,
            // not the full RemeshSource UV/material/texture bake payload.
            internal readonly StructureProxySourceComponents.Capture SourceGeometryDonor;
            internal readonly ReadOnlyCollection<int> GlobalIndices;
            internal readonly ReadOnlyCollection<ComponentResult> Components;
            internal readonly StructureProxyCoverageLedger Ledger;
            internal readonly int NativeAbi;
            internal Vector3[] CopyPositions() => (Vector3[])positions.Clone();
            internal Result(StructureProxySourceComponents.Inventory inventory, List<ComponentResult> components, int nativeAbi)
            {
                SourceGeometryDonor = inventory.Source;
                positions = inventory.Source.CopyPositions(); Components = components.AsReadOnly(); NativeAbi = nativeAbi;
                GlobalIndices = components.SelectMany(c => c.GlobalIndices).ToList().AsReadOnly();
                Ledger = new StructureProxyCoverageLedger(inventory, components, GlobalIndices.Count / 3);
            }
        }

        internal static Result Build(StructureProxyInput input, Settings settings, byte[] sourceLocks = null,
            CancellationToken token = default, INativeBackend backend = null, IReplacementCertifier certifier = null,
            IAssemblyCertifier assemblyCertifier = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            token.ThrowIfCancellationRequested();
            var inventory = StructureProxySourceComponents.Build(input, settings.MaximumSourceFaces, token);
            byte[] locks = PropagateLocks(inventory, sourceLocks, token);
            backend = backend ?? new NativeBackend(); certifier = certifier ?? new ExactSourceCertifier();
            int abi = 0; string abiReason = "Native ABI 1 required.";
            try { abi = backend.ConstraintVersion(); }
            catch (Exception e) when (UnavailableNative(e)) { abiReason = "Constrained native unavailable: " + e.GetType().Name; }
            var results = new List<ComponentResult>();
            foreach (var component in inventory.Components) {
                token.ThrowIfCancellationRequested();
                results.Add(BuildComponent(inventory, component, settings, locks, abi, abiReason, backend, certifier, token));
            }
            if (results.Any(c => c.ExactSourceIds.Any(id => id < 0))) {
                var request = new AssemblyRequest(inventory, results);
                var certificate = assemblyCertifier?.Certify(request, token);
                token.ThrowIfCancellationRequested();
                if (certificate == null || !certificate.BoundAndPassed(request)) {
                    // Bounded fallback closure: restore every changed domain together,
                    // so the returned assembly is exactly the source multiset again.
                    for (int i = 0; i < results.Count; ++i) {
                        var previous = results[i];
                        if (!previous.ExactSourceIds.Any(id => id < 0)) continue;
                        var source = inventory.Source;
                        int[] raw = previous.Component.Faces.SelectMany(f => new[] { source.Vertex(f * 3), source.Vertex(f * 3 + 1), source.Vertex(f * 3 + 2) }).ToArray();
                        results[i] = new ComponentResult(previous.Component, StructureProxyCoverageLedger.Disposition.RawComponentFallback,
                            "Final assembled source-relative crossing/aperture/domain certificate unavailable or unbound; RAW closure.",
                            previous.BaselineTopology, previous.SourceSignedVolume, previous.SourceSignedVolume, previous.SourceArea,
                            previous.SourceClosedVolume, raw, previous.Component.Faces.Select(source.SourceId).ToArray(), previous.Attempts.ToList());
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            // The only publication is this detached return, after all domains and ledger succeed.
            var result = new Result(inventory, results, abi);
            token.ThrowIfCancellationRequested();
            return result;
        }

        internal static byte[] PropagateLocks(StructureProxySourceComponents.Inventory inventory, byte[] supplied, CancellationToken token = default)
        {
            int count = inventory.Source.VertexCount;
            if (supplied != null && supplied.Length != count) throw new ArgumentException("One lock byte per source vertex required.");
            var bySlot = new Dictionary<int, byte>();
            for (int v = 0; v < count; ++v) {
                if ((v & 1023) == 0) token.ThrowIfCancellationRequested();
                byte value = supplied == null ? (byte)0 : supplied[v];
                if ((value & ~(MeshoptNative.VertexLock | MeshoptNative.VertexProtect)) != 0) throw new ArgumentException("Unknown Lock/Protect mask.");
                int slot = inventory.PositionSlots[v]; bySlot.TryGetValue(slot, out byte previous);
                bySlot[slot] = (byte)(previous | value | inventory.RequiredLocks[v]);
            }
            var result = new byte[count];
            for (int v = 0; v < count; ++v) {
                if ((v & 1023) == 0) token.ThrowIfCancellationRequested();
                result[v] = bySlot[inventory.PositionSlots[v]];
            }
            return result;
        }

        static ComponentResult BuildComponent(StructureProxySourceComponents.Inventory inventory,
            StructureProxySourceComponents.Component component, Settings settings, byte[] sourceLocks,
            int abi, string abiReason, INativeBackend backend, IReplacementCertifier certifier, CancellationToken token)
        {
            var source = inventory.Source; var attempts = new List<Attempt>();
            int[] raw = component.Faces.SelectMany(f => new[] { source.Vertex(f * 3), source.Vertex(f * 3 + 1), source.Vertex(f * 3 + 2) }).ToArray();
            int[] rawIds = component.Faces.Select(source.SourceId).ToArray();
            int[] vertices = raw.Distinct().OrderBy(i => i).ToArray();
            var localMap = new Dictionary<int, int>();
            var positions = new Vector3[vertices.Length]; var compactLocks = new byte[vertices.Length];
            for (int i = 0; i < vertices.Length; ++i) { localMap.Add(vertices[i], i); positions[i] = source.Position(vertices[i]); compactLocks[i] = sourceLocks[vertices[i]]; }
            int[] local = raw.Select(v => localMap[v]).ToArray();
            double volume = SignedVolume(positions, local), area = Area(positions, local);
            string baselineDescription = "Not inspected: component work limit.";
            bool closed = false;
            ComponentResult Raw(string reason) => new ComponentResult(component, StructureProxyCoverageLedger.Disposition.RawComponentFallback,
                reason, baselineDescription, volume, volume, area, closed, raw, rawIds, attempts);
            if (component.Faces.Count > settings.MaximumComponentFaces) return Raw("Component work limit; exact RAW retained.");
            var baseline = RemeshTopology.Inspect(positions, local, token); baselineDescription = baseline.Description;
            closed = baseline.Valid && baseline.boundary.Count == 0 && RemeshTopology.ClosedVolumeFaces(positions, local, token).All(v => v);
            if (!baseline.Valid) return Raw("Source defects retained exactly; source-relative defect locus validator unavailable.");
            if (abi != 1) return Raw(abiReason);
            float[] floats = positions.SelectMany(p => new[] { p.x, p.y, p.z }).ToArray();
            var bytes = new byte[floats.Length * sizeof(float)]; Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
            var nativeIndices = local.Select(i => (uint)i).ToArray();
            string lastReason = "No proposal accepted.";
            for (int attempt = 0; attempt < settings.MaximumAttempts; ++attempt) {
                token.ThrowIfCancellationRequested();
                float ratio = Math.Min(1, settings.TargetRatio + attempt * (1 - settings.TargetRatio) / 3);
                float error = settings.AbsoluteQemError / (1 << attempt);
                byte[] currentLocks = (byte[])compactLocks.Clone();
                if (attempt == 2) LockBoundary(baseline, currentLocks);
                var output = new uint[local.Length]; uint outputCount; float qem;
                int status;
                // Native receives private copies even under a hostile/test backend.
                try { status = backend.Simplify((byte[])bytes.Clone(), (uint[])nativeIndices.Clone(), (byte[])currentLocks.Clone(), ratio, error, output, out outputCount, out qem); }
                catch (Exception e) when (UnavailableNative(e)) { return Raw("Constrained call unavailable: " + e.GetType().Name); }
                token.ThrowIfCancellationRequested();
                int[] candidate = Array.Empty<int>(); int[] candidateGlobal = Array.Empty<int>(); Certificate certificate = null; bool certified = false;
                if (status != 0) lastReason = "Native status " + status;
                else if (!StructureProxySourceComponents.Finite(qem) || qem < 0) lastReason = "Invalid native QEM error.";
                else if (outputCount == 0 || outputCount > output.Length || outputCount % 3 != 0) lastReason = "Invalid or empty native index count.";
                else if (output.Take((int)outputCount).Any(i => i >= positions.Length)) lastReason = "Native index out of range.";
                else {
                    candidate = output.Take((int)outputCount).Select(i => (int)i).ToArray();
                    candidateGlobal = candidate.Select(i => vertices[i]).ToArray();
                    lastReason = ValidateTopology(positions, local, candidate, baseline, currentLocks, closed, volume, token);
                    if (lastReason == null) {
                        var request = new ReplacementRequest(inventory, component, candidateGlobal);
                        certificate = certifier.Certify(request, token);
                        token.ThrowIfCancellationRequested();
                        certified = certificate != null && certificate.BoundAndPassed(request);
                        lastReason = certificate == null ? "Replacement certificate unavailable." :
                            certificate.Passed && !certified ? "Replacement certificate binding or exact-identity claim invalid." : certificate.Reason;
                    }
                }
                attempts.Add(new Attempt(attempt, status, ratio, error, qem, lastReason, candidateGlobal, currentLocks, certificate));
                if (certified) {
                    if (!TryExactSourceIds(source, component, candidateGlobal, out int[] sourceIds)) sourceIds = Enumerable.Repeat(-1, candidateGlobal.Length / 3).ToArray();
                    return new ComponentResult(component, StructureProxyCoverageLedger.Disposition.NativeReplacement, certificate.Reason,
                        baselineDescription, volume, SignedVolume(positions, candidate), area, closed, candidateGlobal, sourceIds, attempts);
                }
            }
            return Raw(lastReason);
        }

        static bool UnavailableNative(Exception exception) => exception is DllNotFoundException || exception is EntryPointNotFoundException || exception is BadImageFormatException;

        static void LockBoundary(RemeshTopology.Snapshot baseline, byte[] locks)
        {
            var slots = new HashSet<int>();
            foreach (var pair in baseline.edges) if (pair.Value.count == 1) { slots.Add(pair.Key.Item1); slots.Add(pair.Key.Item2); }
            for (int i = 0; i < locks.Length; ++i) if (slots.Contains(baseline.slots[i])) locks[i] |= MeshoptNative.VertexLock;
        }

        internal static string ValidateTopology(Vector3[] positions, int[] source, int[] output, RemeshTopology.Snapshot baseline,
            byte[] locks, bool closed, double sourceVolume, CancellationToken token)
        {
            var result = RemeshTopology.Inspect(positions, output, token);
            if (!result.Valid) return "Introduced invalid topology: " + result.Description;
            if (!result.PreservesComponents(baseline, false)) return "Changed component count/Euler topology.";
            if (!result.PreservesBoundary(baseline)) return "Changed exact source boundary.";
            // Required anchors must occur, and every fully locked source-star triangle
            // must survive with orientation. Locking vertices alone is not this proof.
            var used = new HashSet<int>(output); var triangles = new HashSet<(int, int, int)>();
            for (int i = 0; i < output.Length; i += 3) triangles.Add(OrientedKey(output[i], output[i + 1], output[i + 2]));
            for (int i = 0; i < source.Length; i += 3) {
                bool all = true;
                for (int k = 0; k < 3; ++k) {
                    int v = source[i + k]; bool locked = (locks[v] & MeshoptNative.VertexLock) != 0;
                    if (locked && !used.Contains(v)) return "Required source lock lost.";
                    all &= locked;
                }
                if (all && !triangles.Contains(OrientedKey(source[i], source[i + 1], source[i + 2]))) return "Required source star changed.";
            }
            if (closed) {
                double volume = SignedVolume(positions, output);
                if (result.boundary.Count != 0 || !RemeshTopology.ClosedVolumeFaces(positions, output, token).All(v => v) ||
                    Math.Sign(volume) != Math.Sign(sourceVolume) || Math.Abs(volume) <= Math.Abs(sourceVolume) * 1e-9)
                    return "Closed source volume collapsed, opened or reversed.";
            }
            return null;
        }

        internal static bool TryExactSourceIds(StructureProxySourceComponents.Capture source,
            StructureProxySourceComponents.Component component, IReadOnlyList<int> output, out int[] sourceIds)
        {
            sourceIds = null;
            if (output.Count != component.Faces.Count * 3) return false;
            var map = new Dictionary<(int, int, int), Queue<int>>();
            foreach (int f in component.Faces) {
                var key = OrientedKey(source.Vertex(f * 3), source.Vertex(f * 3 + 1), source.Vertex(f * 3 + 2));
                if (!map.TryGetValue(key, out var ids)) map.Add(key, ids = new Queue<int>());
                ids.Enqueue(source.SourceId(f));
            }
            var result = new int[output.Count / 3];
            for (int i = 0; i < result.Length; ++i) {
                var key = OrientedKey(output[i * 3], output[i * 3 + 1], output[i * 3 + 2]);
                if (!map.TryGetValue(key, out var ids) || ids.Count == 0) return false;
                result[i] = ids.Dequeue();
            }
            sourceIds = result; return true;
        }
        static (int, int, int) OrientedKey(int a, int b, int c) => a <= b && a <= c ? (a, b, c) : b <= c ? (b, c, a) : (c, a, b);

        internal static double SignedVolume(Vector3[] positions, int[] indices)
        {
            if (indices.Length == 0) return 0;
            var origin = positions[indices[0]]; double sum = 0, compensation = 0;
            for (int i = 0; i < indices.Length; i += 3) {
                var a = positions[indices[i]]; var b = positions[indices[i + 1]]; var c = positions[indices[i + 2]];
                double ax = (double)a.x - origin.x, ay = (double)a.y - origin.y, az = (double)a.z - origin.z;
                double bx = (double)b.x - origin.x, by = (double)b.y - origin.y, bz = (double)b.z - origin.z;
                double cx = (double)c.x - origin.x, cy = (double)c.y - origin.y, cz = (double)c.z - origin.z;
                double term = (ax * (by * cz - bz * cy) + ay * (bz * cx - bx * cz) + az * (bx * cy - by * cx)) / 6 - compensation;
                double next = sum + term; compensation = (next - sum) - term; sum = next;
            }
            return sum;
        }
        static double Area(Vector3[] positions, int[] indices)
        {
            double area = 0;
            for (int i = 0; i < indices.Length; i += 3) {
                var a = positions[indices[i]]; var b = positions[indices[i + 1]]; var c = positions[indices[i + 2]];
                double ax = (double)b.x - a.x, ay = (double)b.y - a.y, az = (double)b.z - a.z;
                double bx = (double)c.x - a.x, by = (double)c.y - a.y, bz = (double)c.z - a.z;
                double x = ay * bz - az * by, y = az * bx - ax * bz, z = ax * by - ay * bx;
                area += Math.Sqrt(x * x + y * y + z * z) / 2;
            }
            return area;
        }
    }
}
