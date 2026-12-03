using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Explicit detached diagnostic entry point. Not called by RemeshPipeline,
    /// not a settings option and not authority to publish simplified geometry.</summary>
    internal static class StructureProxyGuardedDiagnostic
    {
        internal sealed class Report
        {
            internal bool DiagnosticOnly => true;
            internal bool CanPublish => false;
            internal readonly int SourceTriangles, RetainedTriangles, UnapprovedProposalTriangles;
            internal readonly StructureProxyNativeSurfaceSimplifier.Result RetainedOutput;
            internal readonly StructureProxyGuardedDonorSnapshot UnfilteredDonor;
            internal readonly ReadOnlyCollection<string> Warnings;
            internal Report(StructureProxyNativeSurfaceSimplifier.Result result, StructureProxyGuardedDonorSnapshot donor)
            {
                RetainedOutput = result; UnfilteredDonor = donor;
                SourceTriangles = donor.TriangleCount; RetainedTriangles = result.GlobalIndices.Count / 3;
                UnapprovedProposalTriangles = result.Components.Sum(component => component.Attempts
                    .Where(attempt => attempt.NativeStatus == 0 && attempt.OutputTriangles > 0)
                    .Select(attempt => attempt.OutputTriangles).DefaultIfEmpty(component.GlobalIndices.Count / 3).Min());
                Warnings = Array.AsReadOnly(new[] {
                    "Diagnostic only: no scene, hierarchy, settings, cache or live StructureProxy output was changed.",
                    "Native proposal counts are unapproved diagnostics. Native QEM is not a Hausdorff bound.",
                    "Changed proposals retain RAW while exact source-relative crossing/aperture/distance/domain certificates are unavailable.",
                    donor.HasExternalLightmapHandles ? "Captured managed donor data is frozen; external Unity lightmap handles are retained, not their resource bytes." :
                        "Captured managed donor arrays and material pixels are frozen; no bake has been run."
                });
            }
        }

        internal static Report Build(RemeshSource unfilteredSource, StructureProxyNativeSurfaceSimplifier.Settings settings,
            CancellationToken token = default, long maximumDonorArrayBytes = 256L * 1024 * 1024,
            StructureProxyNativeSurfaceSimplifier.INativeBackend backend = null)
        {
            if (unfilteredSource == null) throw new ArgumentNullException(nameof(unfilteredSource));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            token.ThrowIfCancellationRequested();
            RequireCompleteSource(unfilteredSource, settings);
            StructureProxyGuardedDonorSnapshot.RequireCompletedReadbacks(unfilteredSource);
            var donor = new StructureProxyGuardedDonorSnapshot(unfilteredSource, maximumDonorArrayBytes, token);
            // Read the captured independent copy, not mutable caller arrays, through the
            // real RemeshSource provenance seam. Only the safe default certifier is used.
            var detached = donor.CreateDetachedCopy(token);
            var result = StructureProxyNativeSurfaceSimplifier.Build(detached.ToStructureProxyInput(), settings, token: token, backend: backend);
            token.ThrowIfCancellationRequested();
            var report = new Report(result, donor);
            token.ThrowIfCancellationRequested(); return report;
        }

        static void RequireCompleteSource(RemeshSource source, StructureProxyNativeSurfaceSimplifier.Settings settings)
        {
            if (source.positions == null || source.indices == null || source.indices.Length % 3 != 0 ||
                source.sourceTriangleIds == null || source.sourceTriangleIds.Length != source.indices.Length / 3 ||
                source.sourceTriangleCount != source.indices.Length / 3)
                throw new ArgumentException("Diagnostic caller requires the complete unfiltered source donor and original face IDs.");
            if (source.sourceTriangleCount > settings.MaximumSourceFaces || source.positions.Length > (long)settings.MaximumSourceFaces * 3)
                throw new ArgumentException("Diagnostic capture exceeds the configured source budget.");
            var seen = new bool[source.sourceTriangleCount];
            foreach (int id in source.sourceTriangleIds) {
                if ((uint)id >= (uint)seen.Length || seen[id]) throw new ArgumentException("Complete original source face ID coverage required.");
                seen[id] = true;
            }
            foreach (int index in source.indices)
                if ((uint)index >= (uint)source.positions.Length) throw new ArgumentException("Source index out of range.");
        }
    }
}
