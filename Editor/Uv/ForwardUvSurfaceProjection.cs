using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static partial class ReverseUvTransfer
    {
        /// <summary>
        /// What a kept-face rescue did with the defective faces of a transferred
        /// layout: overlapped, collapsed or stretched past the bound. The workflow
        /// logs it, so a refused rescue says why its faces stayed as they were.
        /// </summary>
        internal sealed class ForwardRescueReport
        {
            /// <summary>Defective faces the projection kept (cleanup drops zero-area triangles).</summary>
            public int defective;
            /// <summary>Defective faces with a donor projection within the bound, before contacts were undone.</summary>
            public int projected;
            /// <summary>Defective faces whose donor projection is stretched past the bound.</summary>
            public int overStretched;
            /// <summary>Rescues undone because they newly touch another face.</summary>
            public int touching;
            /// <summary>Legacy faces whose corners were moved onto a rescue's to meet it edge to edge.</summary>
            public int sewn;
            /// <summary>Rescues returned.</summary>
            public int rescued;
            /// <summary>Defective faces with no donor face, by the projection's rejection.</summary>
            public readonly SortedDictionary<string, int> unprojected = new SortedDictionary<string, int>();
            /// <summary>Why no rescue was returned; null when one was.</summary>
            public string refusal;

            internal void Unprojected(string rejection)
            {
                unprojected.TryGetValue(rejection, out int count);
                unprojected[rejection] = count + 1;
            }

            /// <summary>The counts, as "rescued R of D defective faces (…)".</summary>
            public string Faces()
            {
                var parts = new List<string>();
                if (sewn > 0) parts.Add($"{sewn} neighbour(s) sewn to a rescue");
                if (touching > 0) parts.Add($"{touching} touching another face");
                if (overStretched > 0) parts.Add($"{overStretched} stretched past 4:1 on the donor");
                parts.AddRange(unprojected.Select(p => $"{p.Value} without a donor face ({p.Key})"));
                return $"rescued {rescued} of {defective} defective face(s)" + (parts.Count > 0 ? $" ({string.Join(", ", parts)})" : string.Empty);
            }

            public override string ToString() => refusal == null ? Faces() : $"{refusal}; {Faces()}";
        }

        /// <summary>How far, in the face's longest edge, a defective face looks past
        /// the nearest chart for one it can lie on: a LOD that flattens a step of
        /// LOD0 (a 4 cm lip over a wall set 12 cm back) finds the wall's chart.</summary>
        internal const float DonorFallbackScale = .25f;

        // UV0 matching can be locally isotropic but land on another atlas part.
        // Reuse the donor ambiguity, footprint, winding and affine checks with
        // stricter orientation. Healthy faces retain their metric bound. Only a
        // completely clean result may replace the invalid legacy atlas.
        // A target that keeps its faces (skinned or with blend shapes) rescues only
        // its defective faces, each clear of every other face, and returns any
        // rescue with its measure: the caller weighs it against the legacy layout,
        // whose measure in the same frame it may hand over.
        /// <returns>The recovered mesh with its measured quality, or default.</returns>
        internal static Task<(Mesh mesh, int[] sources, ForwardUvReference reference, TransferUvQuality quality)> RecoverForwardSurfaceAsync(
            Mesh source, Mesh target, Vector2[] legacyUv, int[] legacySources, int resolution,
            bool useAsync, Matrix4x4 renderedFrame, CancellationToken token = default,
            TransferPerformanceProfile performance = null, long comparisonBudget = 20000000, bool keepFaces = false,
            TransferUvQuality legacyQuality = null, ForwardRescueReport report = null)
            => RecoverForwardSurfaceCoreAsync(source, target, legacyUv, legacySources, resolution, useAsync, renderedFrame, token,
                performance, comparisonBudget, null, legacyQuality, keepFaces, report);

        // Seam preparation hands over the preparation its passes share (clean
        // inputs, donor, donor charts, legacy contact audit) and its measure of
        // the legacy layout. Recovery projects with its own options.
        static async Task<(Mesh mesh, int[] sources, ForwardUvReference reference, TransferUvQuality quality)> RecoverForwardSurfaceCoreAsync(
            Mesh source, Mesh target, Vector2[] legacyUv, int[] legacySources, int resolution,
            bool useAsync, Matrix4x4 renderedFrame, CancellationToken token, TransferPerformanceProfile performance,
            long comparisonBudget, ForwardSeamShared shared, TransferUvQuality legacyQuality, bool keepFaces = false,
            ForwardRescueReport report = null)
        {
            (Mesh, int[], ForwardUvReference, TransferUvQuality) Refuse(string reason)
            {
                if (report != null) { report.refusal = reason; report.rescued = 0; }
                return default;
            }
            token.ThrowIfCancellationRequested();
            var indices = target.triangles;
            var positions = target.vertices;
            if (legacyUv.Length != positions.Length || legacySources.Length != positions.Length)
                return Refuse("the transferred UVs do not match the target's vertices");
            var options = new Options {seedResolution = resolution, maxAtlasSize = resolution,
                projectionReach = .05f, normalDot = .9f, comparisonBudget = comparisonBudget,
                stretchFrame = renderedFrame, performance = performance, donorFallbackScale = DonorFallbackScale};
            var before = legacyQuality ?? TransferUvQuality.Measure(target, legacyUv, Vector2.one, renderedFrame);
            if (!before.overlapScanComplete) return Refuse("the overlap scan of the transferred layout did not finish");
            if (before.overlapPairs == 0 && before.degenerateFaces == 0
                && !(keepFaces && before.worstAnisotropy > options.maxAnisotropy)) return Refuse("no defective face");
            using var owned = shared == null ? new ForwardSeamShared() : null;
            var pass = shared ?? owned;
            if (!pass.prepared) await pass.Prepare(source, target, resolution, renderedFrame, useAsync, token);
            if (pass.unusable) return Refuse("the donor has no UV2 face within 4:1");
            var donorShells = pass.sourceFaceShells;
            // A quad is replaced, reverted and sewn whole: with its halves apart it stays no quad.
            var halves = SubmeshTopology.OtherHalves(target);
            int Mate(int f) => halves == null ? -1 : halves[f];
            var projectedFaces = new HashSet<int>();
            // Without kept faces a healthy face may be replaced too; the report counts defective ones.
            var defectiveFaces = new HashSet<int>();
            int faceCount = indices.Length / 3;
            Vector2[] uv = null;
            int[] cornerSources = null;
            bool ready = await RunForwardCpuWork(cancellation => {
                var contacts = pass.LegacyContacts(legacyUv, indices, cancellation, performance);
                if (contacts == null) {
                    if (report != null) report.refusal = "the contact audit of the transferred layout exceeded its budget";
                    return false;
                }
                var conflicts = new HashSet<int>(contacts.SelectMany(p => new[] {p.Item1, p.Item2}));
                var projected = pass.ProjectInitialCopy(options, cancellation).projected;
                var origins = projected.sourceFaces.Select(f => pass.inputs.levels[1].inputs[0].sourceFaces[f]).ToArray();
                // This recovery changes only UV seams, never the ordered triangles. A
                // target keeping its faces may also lack the zero-area triangles that
                // cleanup removed; they keep their legacy UVs.
                if (keepFaces ? !Ascending(origins, faceCount) : !origins.SequenceEqual(Enumerable.Range(0, faceCount))) {
                    if (report != null) report.refusal = "the projection does not keep the target's triangles in order";
                    return false;
                }
                var projectionOf = Enumerable.Repeat(-1, faceCount).ToArray();
                for (int p = 0; p < origins.Length; ++p) projectionOf[origins[p]] = p;
                uv = new Vector2[indices.Length];
                cornerSources = new int[indices.Length];
                // Per face: whether its projection may stand, whether it has a defect to be rid of, and whether the
                // projection is no worse than what a healthy face has.
                bool[] fits = new bool[faceCount], needed = new bool[faceCount], better = new bool[faceCount];
                for (int f = 0; f < faceCount; ++f) {
                    cancellation.ThrowIfCancellationRequested();
                    int start = f * 3, p = projectionOf[f];
                    double oldMetric = ForwardAnisotropy(positions[indices[start]], positions[indices[start + 1]],
                        positions[indices[start + 2]], legacyUv[indices[start]], legacyUv[indices[start + 1]], legacyUv[indices[start + 2]], renderedFrame);
                    // Overlapped, collapsed or stretched past the bound; cleanup's
                    // zero-area triangles have no projection and are not counted.
                    bool defective = p >= 0 && (conflicts.Contains(f) || oldMetric > options.maxAnisotropy);
                    if (defective) defectiveFaces.Add(f);
                    if (p >= 0 && projected.faces[p].inherited) {
                        double newMetric = ForwardAnisotropy(positions[indices[start]], positions[indices[start + 1]],
                            positions[indices[start + 2]], projected.pixels[p * 3], projected.pixels[p * 3 + 1], projected.pixels[p * 3 + 2], renderedFrame);
                        // A kept face is replaced only when defective: overlapped,
                        // collapsed or stretched past the bound.
                        fits[f] = newMetric <= options.maxAnisotropy;
                        needed[f] = conflicts.Contains(f) || keepFaces && oldMetric > options.maxAnisotropy;
                        better[f] = !keepFaces && UvTransferTolerance.MetricFits(newMetric, oldMetric);
                        if (report != null && defective && newMetric > options.maxAnisotropy) ++report.overStretched;
                    }
                    else if (report != null && defective) report.Unprojected(projected.faces[p].rejection ?? "not inherited");
                }
                for (int f = 0; f < faceCount; ++f) {
                    int start = f * 3, p = projectionOf[f];
                    bool replace = Replaced(f);
                    if (replace) projectedFaces.Add(f);
                    for (int k = 0; k < 3; ++k) {
                        int corner = start + k;
                        uv[corner] = replace ? projected.pixels[p * 3 + k] / resolution : legacyUv[indices[corner]];
                        cornerSources[corner] = replace ? donorShells[pass.validFaces[projected.faces[p].parentFace]] : legacySources[indices[corner]];
                    }
                }
                if (report != null) report.projected = projectedFaces.Count(defectiveFaces.Contains);
                // Settle the rescues' contacts until none is new: a contact the
                // legacy layout already had between the same two faces is no worse
                // for the rescue. A rescue that newly touches a legacy neighbour
                // across a shared vertex is first sewn to it (SewNeighbour); when
                // that does not hold, the rescue is reverted, and a reverted face
                // may uncover a contact with another rescue.
                var sewnCorners = new Dictionary<int, int>(); // corner -> rescue it was sewn to
                var sewnFaces = new HashSet<int>();
                var sewTried = new HashSet<(int, int)>();
                while (keepFaces && projectedFaces.Count > 0) {
                    UvAtlasDiagnostics.Report audit;
                    using (performance?.Accumulated("Forward seam contact audits"))
                        audit = UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {uv = uv, indices = Enumerable.Range(0, uv.Length).ToArray(),
                            charts = new int[uv.Length]}, cancellation, comparisonBudget: 2000000, collectConflicts: true);
                    if (!audit.complete) {
                        if (report != null) report.refusal = "the contact audit of the rescued faces exceeded its budget";
                        return false;
                    }
                    var fresh = audit.conflicts.Select(p => (a: System.Math.Min(p.a, p.b), b: System.Math.Max(p.a, p.b)))
                        .Where(p => !contacts.Contains(p) && (Changed(p.a) || Changed(p.b))).ToArray();
                    if (fresh.Length == 0) break;
                    var revert = new HashSet<int>();
                    var unsew = new HashSet<int>();
                    // Faces this round has already sewn or set to revert: their
                    // other contacts in this audit may be gone, so they wait for
                    // the next audit instead of being decided on a stale one.
                    var settled = new HashSet<int>();
                    foreach (var (a, b) in fresh) {
                        if (settled.Contains(a) || settled.Contains(b)) continue;
                        bool ra = projectedFaces.Contains(a), rb = projectedFaces.Contains(b);
                        if (ra != rb) {
                            int rescuedFace = ra ? a : b, neighbour = ra ? b : a;
                            if (sewTried.Add((rescuedFace, neighbour)) && SewNeighbour(rescuedFace, neighbour)) {
                                settled.Add(rescuedFace); settled.Add(neighbour);
                                if (Mate(neighbour) >= 0) settled.Add(Mate(neighbour));
                                continue;
                            }
                        }
                        settled.Add(a); settled.Add(b);
                        if (ra) Revert(a, revert, settled);
                        if (rb) Revert(b, revert, settled);
                        // A sewn face that touches a third face is unsewn; its
                        // rescue then meets the neighbour again and is reverted.
                        if (!ra && sewnFaces.Contains(a)) unsew.Add(a);
                        if (!rb && sewnFaces.Contains(b)) unsew.Add(b);
                    }
                    if (report != null) report.touching += revert.Count;
                    var partlyUnsewn = new HashSet<int>();
                    foreach (int f in revert) {
                        projectedFaces.Remove(f);
                        Restore(f);
                        foreach (int corner in sewnCorners.Where(p => p.Value == f).Select(p => p.Key).ToArray()) {
                            Unsew(corner);
                            partlyUnsewn.Add(corner / 3);
                        }
                    }
                    // A face sewn to two rescues keeps the other rescue's corners
                    // when one is reverted; that mix is checked again, and the face
                    // is unsewn whole when it no longer holds.
                    foreach (int f in partlyUnsewn)
                        if (sewnFaces.Contains(f) && !SewnFaceHolds(f)) unsew.Add(f);
                    foreach (int f in unsew.ToArray()) if (Mate(f) >= 0) unsew.Add(Mate(f));
                    foreach (int f in unsew)
                        for (int corner = f * 3; corner < f * 3 + 3; ++corner) Unsew(corner);
                }
                if (report != null) report.sewn = sewnFaces.Count;

                // A half goes without the other only where it has a defect and the quad cannot go whole.
                bool Replaced(int f) {
                    int mate = Mate(f);
                    if (mate < 0 || projectionOf[mate] < 0) return fits[f] && (needed[f] || better[f]);
                    if (!fits[f] || !fits[mate] || !Meet(System.Math.Min(f, mate))) return fits[f] && needed[f];
                    return needed[f] || needed[mate] || better[f] && better[mate];
                }

                // Whether the projections of a quad's halves a b c and a c d agree at a and at c.
                bool Meet(int first) {
                    int p = projectionOf[first] * 3, q = projectionOf[first + 1] * 3;
                    return ReverseUvRefinedMesh.SameUv(projected.pixels[p] / resolution, projected.pixels[q] / resolution)
                        && ReverseUvRefinedMesh.SameUv(projected.pixels[p + 2] / resolution, projected.pixels[q + 1] / resolution);
                }

                // The other half goes back too, unless it has a defect of its own to be rid of.
                void Revert(int f, HashSet<int> revert, HashSet<int> settled) {
                    revert.Add(f);
                    int mate = Mate(f);
                    if (mate >= 0 && !needed[mate] && projectedFaces.Contains(mate)) { revert.Add(mate); settled.Add(mate); }
                }

                bool Changed(int f) => projectedFaces.Contains(f) || sewnFaces.Contains(f);

                void Restore(int f) {
                    for (int corner = f * 3; corner < f * 3 + 3; ++corner) {
                        uv[corner] = legacyUv[indices[corner]];
                        cornerSources[corner] = legacySources[indices[corner]];
                    }
                }

                void Unsew(int corner) {
                    if (!sewnCorners.Remove(corner)) return;
                    uv[corner] = legacyUv[indices[corner]];
                    int f = corner / 3;
                    if (!sewnCorners.Keys.Any(c => c / 3 == f)) sewnFaces.Remove(f);
                }

                // A sewn face keeps its legacy winding and stays within the bound,
                // or within its legacy stretch when that was already past it.
                bool SewnFaceHolds(int f) {
                    int start = f * 3;
                    var pa = positions[indices[start]]; var pb = positions[indices[start + 1]]; var pc = positions[indices[start + 2]];
                    Vector2 la = legacyUv[indices[start]], lb = legacyUv[indices[start + 1]], lc = legacyUv[indices[start + 2]];
                    double oldMetric = ForwardAnisotropy(pa, pb, pc, la, lb, lc, renderedFrame);
                    double newMetric = ForwardAnisotropy(pa, pb, pc, uv[start], uv[start + 1], uv[start + 2], renderedFrame);
                    bool sameWinding = System.Math.Sign(MeshGeometry.Cross(lb - la, lc - la))
                        == System.Math.Sign(MeshGeometry.Cross(uv[start + 1] - uv[start], uv[start + 2] - uv[start]));
                    return sameWinding && newMetric <= System.Math.Max(options.maxAnisotropy, oldMetric);
                }

                // Puts the legacy neighbour's corners at the vertices it shares
                // with the rescue on the rescue's corners, so the two meet edge to
                // edge. Kept only when the neighbour still holds (SewnFaceHolds), a quad with both its halves.
                bool SewNeighbour(int rescuedFace, int neighbour) {
                    int mate = Mate(neighbour);
                    var sewn = mate >= 0 && !projectedFaces.Contains(mate) ? new[] {neighbour, mate} : new[] {neighbour};
                    var corners = sewn.SelectMany(f => Enumerable.Range(f * 3, 3)).ToArray();
                    var before = System.Array.ConvertAll(corners, corner => uv[corner]);
                    var moved = new List<int>();
                    foreach (int corner in corners) {
                        if (sewnCorners.ContainsKey(corner)) continue;
                        for (int r = rescuedFace * 3; r < rescuedFace * 3 + 3; ++r)
                            if (indices[r] == indices[corner] && uv[r] != uv[corner]) { uv[corner] = uv[r]; moved.Add(corner); break; }
                    }
                    if (moved.Count == 0) return false;
                    if (!sewn.All(SewnFaceHolds)) {
                        for (int k = 0; k < corners.Length; ++k) uv[corners[k]] = before[k];
                        return false;
                    }
                    foreach (int corner in moved) { sewnCorners[corner] = rescuedFace; sewnFaces.Add(corner / 3); }
                    return true;
                }

                if (projectedFaces.Count == 0 && report != null) report.refusal = "no defective face could be rescued";
                return projectedFaces.Count > 0;
            }, useAsync, token);
            if (report != null) {
                report.defective = defectiveFaces.Count;
                report.rescued = ready ? projectedFaces.Count(defectiveFaces.Contains) : 0;
            }
            if (!ready) return default;
            var faces = Enumerable.Range(0, faceCount).ToArray();
            var barycentrics = Enumerable.Range(0, indices.Length)
                .Select(i => i % 3 == 0 ? Vector3.right : i % 3 == 1 ? Vector3.up : Vector3.forward).ToArray();
            var sources = new List<int>();
            Mesh candidate = ReverseUvRefinedMesh.Copy(target, faces, barycentrics, uv,
                (vertex, corner) => sources.Add(cornerSources[corner]));
            try {
                var rescuedPositions = candidate.vertices;
                var rescuedTriangles = candidate.triangles;
                var rescuedUv = candidate.uv2;
                var after = await RunForwardCpuWork(cancellation => TransferUvQuality.Measure(rescuedPositions, rescuedTriangles, rescuedUv, Vector2.one,
                    renderedFrame, cancellation), useAsync, token);
                if (!after.overlapScanComplete) return Refuse("the overlap scan of the rescued layout did not finish");
                if (!keepFaces && (after.overlapPairs != 0 || after.invalidFaces != 0
                    || after.degenerateFaces != 0 || after.outOfBoundsVertices != 0
                    || after.worstAnisotropy > options.maxAnisotropy)) return Refuse("the recovered layout is not clean");
                var reference = ForwardUvReference.Capture(candidate, indices, legacyUv, legacySources,
                    faces, barycentrics, projectedFaces);
                var output = candidate;
                candidate = null;
                return (output, sources.ToArray(), reference, after);
            }
            finally {if (candidate) UnityEngine.Object.DestroyImmediate(candidate);}
        }

        static bool Ascending(int[] faces, int count)
        {
            for (int p = 0; p < faces.Length; ++p)
                if (faces[p] < (p == 0 ? 0 : faces[p - 1] + 1) || faces[p] >= count) return false;
            return true;
        }
    }
}
