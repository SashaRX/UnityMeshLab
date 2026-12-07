using System;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A part that is not closed (a barrier without its underside, a prop with a hole) made
    /// closed before it is decomposed, so CoACD can take it and the opening guard does not read
    /// the missing underside as an opening. First each hole is closed by a flat cap
    /// (<see cref="RemeshPlanarCap"/> on its own outline, every cap checked against the
    /// surface); what caps cannot close (a hole that is not flat, edges shared by three faces)
    /// is, when asked, voxel-remeshed into a closed solid (<see cref="RemeshNative"/>) on cells
    /// small enough to keep the openings the settings keep. Arrays in, arrays out.
    /// </summary>
    internal static class CollisionOpenRepair
    {
        internal enum Outcome { Closed, Capped, Remeshed, Open }

        /// <summary>Cells across the part's diagonal at most, and at least, for the remesh.</summary>
        internal const int MinResolution = 32, MaxResolution = 256;

        // A hole's outline counts as flat within this fraction of the part's diagonal.
        const float CapFlatness = .002f;

        internal struct Repaired
        {
            internal Outcome outcome;
            /// <summary>Welded, without degenerate or repeated faces; closed unless <see cref="Outcome.Open"/>.</summary>
            internal Vector3[] positions;
            internal int[] indices;
            internal int capsAdded;
            /// <summary>Why the part stays open, when it does.</summary>
            internal string reason;
        }

        internal static Repaired Repair(Vector3[] positions, int[] indices, CollisionMeshBuilder.OpenMeshes mode, float maxClosedGap)
        {
            CollisionCoacd.Weld(positions, indices, out var welded, out var faces);
            var result = new Repaired { outcome = Outcome.Open, positions = welded, indices = faces };
            if (faces.Length == 0) { result.reason = "no faces with area"; return result; }
            if (CollisionCoacd.Closed(faces)) { result.outcome = Outcome.Closed; return result; }
            if (mode == CollisionMeshBuilder.OpenMeshes.Leave) { result.reason = "open edges left as they are"; return result; }
            if (TryCaps(welded, faces, ref result)) return result;
            if (mode == CollisionMeshBuilder.OpenMeshes.Remesh) TryRemesh(welded, faces, maxClosedGap, ref result);
            return result;
        }

        static bool TryCaps(Vector3[] welded, int[] faces, ref Repaired result)
        {
            try
            {
                float tolerance = CollisionSimplifier.Diagonal(welded) * CapFlatness;
                var support = RemeshPlanarCap.Prepare(welded, faces, "all", CancellationToken.None,
                    mode: RemeshClosureMode.Caps, planeTolerance: tolerance, continueOnRefusal: true);
                CollisionCoacd.Weld(support.positions, support.indices, out var capped, out var cappedFaces);
                if (!CollisionCoacd.Closed(cappedFaces))
                {
                    result.reason = support.loopFailures.Count > 0
                        ? $"{support.loopFailures.Count} of {support.loops} holes could not take a flat cap"
                        : "edges shared by more than two faces";
                    return false;
                }
                result = new Repaired { outcome = Outcome.Capped, positions = capped, indices = cappedFaces, capsAdded = support.loops };
                return true;
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
            {
                result.reason = e.Message;
                return false;
            }
        }

        /// <summary>
        /// Cells across the diagonal: a third of the largest gap kept open per cell, so a kept
        /// opening is three cells wide; without a gap the remesher's own default.
        /// </summary>
        internal static int Resolution(float diagonal, float maxClosedGap)
        {
            return Mathf.Clamp(Needed(diagonal, maxClosedGap), MinResolution, MaxResolution);
        }

        /// <summary>
        /// Cells across the diagonal the kept openings need, unclamped; over
        /// <see cref="MaxResolution"/> the remesh would close them, so it is refused.
        /// </summary>
        internal static int Needed(float diagonal, float maxClosedGap)
        {
            if (!(maxClosedGap > 0) || !(diagonal > 0)) return 128;
            double cells = Math.Ceiling(diagonal / (maxClosedGap / 3.0));
            return cells > int.MaxValue ? int.MaxValue : (int)cells;
        }

        static void TryRemesh(Vector3[] welded, int[] faces, float maxClosedGap, ref Repaired result)
        {
            try
            {
                float diagonal = CollisionSimplifier.Diagonal(welded);
                int needed = Needed(diagonal, maxClosedGap);
                if (needed > MaxResolution)
                {
                    result.reason = $"remesh refused: keeping openings of {maxClosedGap.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} needs {needed} cells across, over {MaxResolution}";
                    return;
                }
                RemeshNative.CheckAvailable(() => { });
                var settings = new RemeshSettings { voxelResolution = Resolution(diagonal, maxClosedGap) };
                var voxels = RemeshNative.Voxelize(welded, faces, settings, CancellationToken.None);
                var simple = RemeshNative.Simplify(voxels, settings, CancellationToken.None, out _);
                CollisionCoacd.Weld(simple.positions, simple.indices, out var remeshed, out var remeshedFaces);
                if (!CollisionCoacd.Closed(remeshedFaces)) { result.reason = "the remesh is not closed"; return; }
                result = new Repaired { outcome = Outcome.Remeshed, positions = remeshed, indices = remeshedFaces };
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
            {
                result.reason = "remesh: " + e.Message;
            }
        }
    }
}
