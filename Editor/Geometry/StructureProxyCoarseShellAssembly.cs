using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [Serializable]
    internal sealed class StructureProxyCoarseShellAssemblyReport
    {
        public int AttemptedFamilies, AcceptedFamilies, ConflictedFamilies, UnattemptedPatches;
        public int BeforeTriangles, AfterTriangles;
        public long Work;
        public double MaximumSourceToShellUpperBound, MaximumShellToSourceUpperBound;
        public StructureProxyCoarseShellFamilyDiagnostic[] Families;
    }

    [Serializable]
    internal sealed class StructureProxyCoarseShellFamilyDiagnostic
    {
        public string[] PatchIds;
        public string Decision;
        public int BeforeTriangles, AfterTriangles;
        public long Work;
        public double SourceToShellUpperBound, ShellToSourceUpperBound;
    }

    /// <summary>Detached, post-join coarse-shell replacement. Existing admission and recovery are
    /// immutable inputs. Each complete family either retains its current geometry or is replaced
    /// after independent support, footprint, protection and retained-neighbor certificates.</summary>
    internal static class StructureProxyCoarseShellAssembly
    {
        internal const int Revision = 1;
        sealed class Work
        {
            readonly long maximum;
            internal long Used;
            internal Work(int maximum) { this.maximum = maximum; }
            internal int Remaining => (int)Math.Max(0, maximum - Used);
            internal bool Take(long count)
            {
                if (count < 0 || count > maximum - Used) { Used = maximum; return false; }
                Used += count; return true;
            }
        }

        internal static void Apply(StructureProxyInput input, StructureProxySettings settings,
            List<StructureProxyBuilder.Patch> admittedFamilies, StructureProxyGridMesher.Output output,
            List<StructureProxyPatchReport> reports, List<string> reasons,
            List<int[]> sourceIds, List<int[]> ownerIds, StructureProxyPersistentReport persistent,
            CancellationToken token)
        {
            if (!settings.Persistent.EnableCoarseShell) return;
            token.ThrowIfCancellationRequested();
            var diagnostics = new List<StructureProxyCoarseShellFamilyDiagnostic>();
            var report = new StructureProxyCoarseShellAssemblyReport { BeforeTriangles = output.Indices.Count / 3 };
            var budget = new Work(settings.MaxPlaneComparisons);
            var assigned = new bool[admittedFamilies.Count];
            for (int seed = 0; seed < admittedFamilies.Count; ++seed) {
                token.ThrowIfCancellationRequested(); if (assigned[seed]) continue;
                if (budget.Remaining == 0) break;
                long startWork = budget.Used;
                var group = ProposeFamily(input, admittedFamilies, assigned, seed,
                    settings.Persistent.MaximumCoarseShellSurfaceError, settings.PlaneAngleDegrees, budget, token);
                var ids = new HashSet<string>(group.Select(i => reports[i].Id), StringComparer.Ordinal);
                var diagnostic = new StructureProxyCoarseShellFamilyDiagnostic { PatchIds = ids.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                    BeforeTriangles = group.Sum(i => reports[i].OutputTriangles), AfterTriangles = group.Sum(i => reports[i].OutputTriangles) };
                diagnostics.Add(diagnostic); ++report.AttemptedFamilies;
                var reference = Extract(output, id => ids.Contains(id), budget, token);
                if (reference == null) { Conflict("Shared coarse-shell work budget exhausted."); break; }
                diagnostic.BeforeTriangles = diagnostic.AfterTriangles = reference.Indices.Count / 3;
                if (group.Any(i => reports[i].FilledHoles != 0 || reports[i].RemovedComponents != 0)) {
                    Conflict("Current reference has filled apertures or removed source components; source equivalence is unsupported."); continue;
                }
                var exactFaces = group.SelectMany(i => admittedFamilies[i].Faces).Select(f => f.SourceIndex).Distinct().OrderBy(i => i).ToArray();
                if (!budget.Take(exactFaces.Length)) { Conflict("Shared coarse-shell work budget exhausted."); break; }
                var policy = new StructureProxySettings { MaxPlaneComparisons = budget.Remaining,
                    CellSize = settings.CellSize, ContourTolerance = settings.ContourTolerance,
                    PlaneDistanceTolerance = settings.PlaneDistanceTolerance, PlaneAngleDegrees = settings.PlaneAngleDegrees,
                    MinimumComponentArea = settings.MinimumComponentArea, FillSmallHoles = settings.FillSmallHoles,
                    MaximumHoleArea = settings.MaximumHoleArea, MaximumHoleDiameter = settings.MaximumHoleDiameter,
                    Regions = settings.Regions, ExtrusionDepth = settings.ExtrusionDepth };
                var chart = new StructureProxyCoarseShell.Chart { Normal = admittedFamilies[seed].Normal,
                    InputTriangleIndices = exactFaces, ReferencePositions = reference.Positions.ToArray(), ReferenceIndices = reference.Indices.ToArray() };
                var options = new StructureProxyCoarseShell.Options { Enabled = true,
                    MaximumSurfaceError = settings.Persistent.MaximumCoarseShellSurfaceError };
                bool built = StructureProxyCoarseShell.TryBuild(input, chart, policy, options, token, out var candidate, out var proof);
                token.ThrowIfCancellationRequested();
                bool withinWork = budget.Take(proof.Work);
                if (!built || !withinWork) { Conflict(withinWork ? proof.Conflict : "Shared coarse-shell work budget exhausted."); continue; }
                if (!candidate.InputTriangleIndices.SequenceEqual(exactFaces) ||
                    !candidate.SourceTriangleIds.OrderBy(i => i).SequenceEqual(exactFaces.Select(i => input.SourceTriangleIds[i]).OrderBy(i => i))) {
                    Conflict("Candidate provenance differs from the complete admitted source family."); continue;
                }
                if (!proof.Passed || !proof.ExactProjectedFootprint || !proof.ProtectedBoundaryPreserved ||
                    candidate.Indices.Length >= reference.Indices.Count) {
                    Conflict("Replacement lacks a complete certificate or triangle savings against the current family."); continue;
                }
                var retained = Extract(output, id => !ids.Contains(id), budget, token);
                if (retained == null) { Conflict("Shared coarse-shell work budget exhausted."); break; }
                if (retained.Indices.Count != 0) {
                    var seams = new StructureProxyProfileIntersections.SeamSegment[reference.Indices.Count];
                    if (!budget.Take(seams.Length)) { Conflict("Shared coarse-shell work budget exhausted."); break; }
                    for (int i = 0; i < reference.Indices.Count; i += 3)
                        for (int edge = 0; edge < 3; ++edge)
                            seams[i + edge] = new StructureProxyProfileIntersections.SeamSegment(
                                reference.Positions[reference.Indices[i + edge]], reference.Positions[reference.Indices[i + (edge + 1) % 3]]);
                    var contacts = StructureProxyProfileIntersections.Certify(candidate.Positions, candidate.Indices,
                        retained.Positions.ToArray(), retained.Indices.ToArray(), seams, budget.Remaining, token);
                    token.ThrowIfCancellationRequested();
                    withinWork = budget.Take(contacts.Work);
                    if (!contacts.Passed || !withinWork) {
                        Conflict(withinWork ? "Retained-neighbor conflict: " + contacts.Reason : "Shared coarse-shell work budget exhausted."); continue;
                    }
                }
                // Every failure above leaves the entire existing family untouched. The result is
                // still detached; only the caller's final complete-result budget gate can publish it.
                if (!budget.Take(output.Indices.Count + candidate.Indices.Length)) { Conflict("Shared coarse-shell work budget exhausted."); break; }
                Replace(output, ids, reports[seed].Id, candidate.Positions, candidate.Indices, token);
                var merged = new StructureProxyPatchReport {
                    Id = reports[seed].Id, Normal = Vector3.Cross(candidate.Positions[candidate.Indices[1]] - candidate.Positions[candidate.Indices[0]],
                        candidate.Positions[candidate.Indices[2]] - candidate.Positions[candidate.Indices[0]]).normalized,
                    SourceArea = group.Sum(i => reports[i].SourceArea), SourceTriangles = exactFaces.Length,
                    OutputTriangles = candidate.Indices.Length / 3,
                    OriginalBoundaryVertices = group.Sum(i => reports[i].OriginalBoundaryVertices),
                    SimplifiedBoundaryVertices = candidate.Positions.Length, GeometryKind = "CertifiedCoarseShell",
                    RemainingEnclosedHoleAreas = group.SelectMany(i => reports[i].RemainingEnclosedHoleAreas).ToArray()
                };
                merged.PlaneDistance = Vector3.Dot(merged.Normal, candidate.Positions[candidate.Indices[0]]);
                reports[seed] = merged;
                reasons[seed] = "Independently interval-certified coarse shell with exact projected source/reference footprint and retained-neighbor contact proof.";
                sourceIds[seed] = candidate.SourceTriangleIds.OrderBy(i => i).ToArray();
                ownerIds[seed] = group.SelectMany(i => ownerIds[i]).Distinct().OrderBy(i => i).ToArray();
                foreach (int index in group) if (index != seed) reports[index] = null;
                ++report.AcceptedFamilies;
                diagnostic.Decision = "Accepted certified replacement; final complete-result budget gate still applies.";
                diagnostic.AfterTriangles = candidate.Indices.Length / 3;
                diagnostic.SourceToShellUpperBound = proof.SourceToShellUpperBound;
                diagnostic.ShellToSourceUpperBound = proof.ShellToSourceUpperBound;
                diagnostic.Work = budget.Used - startWork;
                report.MaximumSourceToShellUpperBound = Math.Max(report.MaximumSourceToShellUpperBound, proof.SourceToShellUpperBound);
                report.MaximumShellToSourceUpperBound = Math.Max(report.MaximumShellToSourceUpperBound, proof.ShellToSourceUpperBound);

                void Conflict(string reason)
                {
                    ++report.ConflictedFamilies; diagnostic.Decision = "Conflict: " + reason;
                    diagnostic.Work = budget.Used - startWork;
                }
            }
            token.ThrowIfCancellationRequested();
            for (int i = reports.Count - 1; i >= 0; --i) if (reports[i] == null) {
                reports.RemoveAt(i); reasons.RemoveAt(i); sourceIds.RemoveAt(i); ownerIds.RemoveAt(i);
            }
            report.UnattemptedPatches = assigned.Count(value => !value);
            report.AfterTriangles = output.Indices.Count / 3; report.Work = budget.Used;
            report.Families = diagnostics.ToArray(); persistent.CoarseShellEvidence = report;
        }

        static List<int> ProposeFamily(StructureProxyInput input, List<StructureProxyBuilder.Patch> patches,
            bool[] assigned, int seed, float error, float angleDegrees, Work budget, CancellationToken token)
        {
            var result = new List<int> { seed }; assigned[seed] = true;
            var normal = patches[seed].Normal;
            if (!Signature(input, patches[seed], budget, token, out int owner, out int material)) return result;
            double cosine = Math.Cos(angleDegrees * Math.PI / 180d);
            double minimum = double.PositiveInfinity, maximum = double.NegativeInfinity;
            if (!Heights(patches[seed], normal, ref minimum, ref maximum, budget, token)) return result;
            for (int i = seed + 1; i < patches.Count; ++i) {
                token.ThrowIfCancellationRequested(); if (assigned[i]) continue;
                if (!budget.Take(1)) break;
                if (Vector3.Dot(normal, patches[i].Normal) < cosine ||
                    !Signature(input, patches[i], budget, token, out int otherOwner, out int otherMaterial) || otherOwner != owner || otherMaterial != material) continue;
                double low = minimum, high = maximum;
                if (!Heights(patches[i], normal, ref low, ref high, budget, token)) break;
                // This only proposes a chart. It is not a distance proof or selection permission.
                if (high - low > 2d * error) continue;
                minimum = low; maximum = high; assigned[i] = true; result.Add(i);
            }
            return result;
        }

        static bool Signature(StructureProxyInput input, StructureProxyBuilder.Patch patch,
            Work budget, CancellationToken token, out int owner, out int material)
        {
            owner = material = -1; if (patch.Faces.Count == 0) return false;
            int first = patch.Faces[0].SourceIndex; owner = input.FaceOwners[first]; material = input.FaceMaterials[first];
            foreach (var face in patch.Faces) {
                token.ThrowIfCancellationRequested(); if (!budget.Take(1)) return false;
                if (input.FaceOwners[face.SourceIndex] != owner || input.FaceMaterials[face.SourceIndex] != material) return false;
            }
            return true;
        }
        static bool Heights(StructureProxyBuilder.Patch patch, Vector3 normal, ref double minimum,
            ref double maximum, Work budget, CancellationToken token)
        {
            foreach (var face in patch.Faces) {
                token.ThrowIfCancellationRequested(); if (!budget.Take(3)) return false;
                foreach (var p in new[] { face.A, face.B, face.C }) {
                    double d = (double)normal.x * p.x + (double)normal.y * p.y + (double)normal.z * p.z;
                    minimum = Math.Min(minimum, d); maximum = Math.Max(maximum, d);
                }
            }
            return true;
        }
        static StructureProxyGridMesher.Output Extract(StructureProxyGridMesher.Output output,
            Func<string, bool> included, Work budget, CancellationToken token)
        {
            var result = new StructureProxyGridMesher.Output(); var remap = new Dictionary<int, int>();
            for (int f = 0; f < output.PatchIds.Count; ++f) {
                token.ThrowIfCancellationRequested(); if (!budget.Take(1)) return null;
                if (!included(output.PatchIds[f])) continue;
                result.PatchIds.Add(output.PatchIds[f]);
                for (int j = 0; j < 3; ++j) {
                    int old = output.Indices[3 * f + j];
                    if (!remap.TryGetValue(old, out int index)) { index = result.Positions.Count; remap.Add(old, index); result.Positions.Add(output.Positions[old]); }
                    result.Indices.Add(index);
                }
            }
            return result;
        }
        static void Replace(StructureProxyGridMesher.Output output, HashSet<string> family,
            string id, Vector3[] positions, int[] indices, CancellationToken token)
        {
            var next = new StructureProxyGridMesher.Output(); var remap = new Dictionary<int, int>(); bool emitted = false;
            for (int f = 0; f < output.PatchIds.Count; ++f) {
                token.ThrowIfCancellationRequested();
                if (family.Contains(output.PatchIds[f])) {
                    if (!emitted) {
                        int offset = next.Positions.Count; next.Positions.AddRange(positions);
                        foreach (int i in indices) next.Indices.Add(offset + i);
                        for (int i = 0; i < indices.Length / 3; ++i) next.PatchIds.Add(id);
                        emitted = true;
                    }
                    continue;
                }
                next.PatchIds.Add(output.PatchIds[f]);
                for (int j = 0; j < 3; ++j) {
                    int old = output.Indices[3 * f + j];
                    if (!remap.TryGetValue(old, out int index)) { index = next.Positions.Count; remap.Add(old, index); next.Positions.Add(output.Positions[old]); }
                    next.Indices.Add(index);
                }
            }
            token.ThrowIfCancellationRequested();
            output.Positions.Clear(); output.Positions.AddRange(next.Positions);
            output.Indices.Clear(); output.Indices.AddRange(next.Indices);
            output.PatchIds.Clear(); output.PatchIds.AddRange(next.PatchIds);
        }
    }
}
