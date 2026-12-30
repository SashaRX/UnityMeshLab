using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A non-convex collision mesh from a render mesh: positions only, welded, simplified by
    /// meshoptimizer within an error in model units while every shape edge stays an edge
    /// (<see cref="CollisionSurfaceRegions"/>). Arrays in, arrays out: no Unity object, so it
    /// runs on a worker.
    /// </summary>
    internal static class CollisionSimplifier
    {
        internal struct Settings
        {
            /// <summary>Largest distance from the source, as a fraction of its bounds diagonal.</summary>
            internal float maxError;
            /// <summary>Degrees: faces that turn by more meet at a shape edge that is kept.</summary>
            internal float featureAngle;
            /// <summary>Upper bound on the triangles kept, as a fraction of the source's; 0 = as few as the error allows.</summary>
            internal float targetRatio;
            /// <summary>Triangles to stop at, per source mesh; 0 = as few as the error allows. Max Error stops it earlier where the shape needs more.</summary>
            internal int targetTriangles;
            /// <summary>A piece that is not closed: caps, caps and remesh, or left open (<see cref="CollisionOpenRepair"/>); a sheet stays a sheet.</summary>
            internal CollisionMeshBuilder.OpenMeshes openMeshes;

            internal static Settings Default => new Settings { maxError = DefaultMaxError, featureAngle = DefaultFeatureAngle };
        }

        // Half a percent of the diagonal: about 1 cm on a 2 m block.
        internal const float DefaultMaxError = .005f;
        // The tab's start: a budget the player cannot tell from the model on a prop, with an error cap loose
        // enough that the budget, not the error, decides on most models.
        internal const int DefaultTriangles = 256;
        internal const float BudgetMaxError = .01f;
        // A jersey barrier's kink between its two slopes turns by about 29°; 20° keeps it,
        // and a cylinder of 24 or more sides stays one smooth region.
        internal const float DefaultFeatureAngle = 20f;

        internal struct Result
        {
            internal bool ok;
            internal string error;
            internal Vector3[] positions;
            internal int[] indices;
            internal int sourceTriangles;
            /// <summary>meshoptimizer's own estimate, model units.</summary>
            internal float resultError;
            internal int shapeEdges, regions;
            /// <summary>Flat regions rebuilt, vertices taken out of them, edges flipped.</summary>
            internal CollisionPlanarRegions.Stats flat;
            /// <summary>The branch each piece took before the simplification.</summary>
            internal CollisionOpenRepair.Counts repair;
            /// <summary>The surface simplified: the source welded and repaired. The fit is measured against it.</summary>
            internal Vector3[] repairedPositions;
            internal int[] repairedIndices;
        }

        internal static bool ValidSettings(Settings settings) =>
            settings.maxError >= 0 && settings.maxError <= 1 &&
            settings.featureAngle >= 0 && settings.featureAngle <= 180 &&
            settings.targetRatio >= 0 && settings.targetRatio <= 1 && settings.targetTriangles >= 0;

        /// <summary>The ratio meshoptimizer is asked for: the tighter of the ratio and the budget over these triangles.</summary>
        internal static float TargetRatio(Settings settings, int triangles)
        {
            float ratio = settings.targetRatio;
            if (settings.targetTriangles > 0 && triangles > 0)
            {
                float budget = Mathf.Min(1f, settings.targetTriangles / (float)triangles);
                ratio = ratio > 0 ? Mathf.Min(ratio, budget) : budget;
            }
            return ratio;
        }

        const string BadSettings = "Max error must be 0-100% of the size, the shape edge angle 0-180°, the triangle ratio 0-1, the triangles 0 or more";

        internal static Result Simplify(Vector3[] positions, int[] indices, Settings settings, CancellationToken cancel = default) =>
            ValidSettings(settings)
                ? Reduce(Prepare(positions, indices, settings, cancel), settings.maxError)
                : new Result { sourceTriangles = indices.Length / 3, error = BadSettings };

        /// <summary>
        /// A mesh made ready to be simplified: welded, what is open closed as the settings ask, its shape edges found. None
        /// of it hangs on the error but a remesh, so a mesh prepared without one is reduced to any error, again and again.
        /// </summary>
        internal sealed class Prepared
        {
            internal Settings settings;
            internal int sourceTriangles;
            internal float diagonal;
            internal CollisionOpenRepair.Repaired repair;
            internal CollisionSurfaceRegions regions;
        }

        /// <param name="cancel">Looked at before each piece of the mesh that is repaired.</param>
        internal static Prepared Prepare(Vector3[] positions, int[] indices, Settings settings, CancellationToken cancel = default)
        {
            // A collider has no use for UVs or normals: corners are joined by position alone, degenerate and
            // repeated faces dropped, and a piece that is not closed closed first, so the simplification
            // works on a solid (a cap joins its flat neighbours; a border no longer pins its vertices).
            // One error budget for both: a remesh takes at most half of it, the simplification what is left.
            float diagonal = Diagonal(positions);
            var repair = CollisionOpenRepair.Repair(positions, indices, settings.openMeshes, 0, settings.maxError * diagonal * .5f, cancel);
            return new Prepared
            {
                settings = settings, sourceTriangles = indices.Length / 3, diagonal = diagonal, repair = repair,
                regions = CollisionSurfaceRegions.Build(repair.positions, repair.indices, settings.featureAngle),
            };
        }

        /// <summary>The prepared mesh within an error, a fraction of the source's diagonal: the one it was prepared at where a remesh was asked for.</summary>
        internal static Result Reduce(Prepared prepared, float maxError)
        {
            var settings = prepared.settings;
            var repair = prepared.repair;
            var welded = repair.positions;
            var regions = prepared.regions;
            var result = new Result
            {
                sourceTriangles = prepared.sourceTriangles, repair = repair.pieces, repairedPositions = welded, repairedIndices = repair.indices,
                shapeEdges = regions.shapeEdgeCount, regions = regions.regionCount,
            };
            if (regions.indices.Length == 0) { result.error = "Mesh has no faces with area"; return result; }

            float error = Mathf.Max(0, maxError * prepared.diagonal - repair.pieces.moved);
            var output = new uint[regions.indices.Length];
            int code;
            uint outCount;
            float outError;
            try
            {
                code = MeshoptNative.meshoptSimplifyConstrained(
                    PositionBytes(regions.positions), (uint)regions.positions.Length, 12,
                    Array.ConvertAll(regions.indices, i => (uint)i), (uint)regions.indices.Length,
                    null, 0, null, 0,
                    regions.locks, (uint)regions.locks.Length,
                    TargetRatio(settings, regions.indices.Length / 3), error, MeshoptNative.SimplifyErrorAbsolute,
                    output, out outCount, out outError);
            }
            // Thrown, not a result: a caller that gets a failed one goes on with the mesh as it was.
            catch (Exception e) when (CollisionMeshBuilder.IsNativeLoadFailure(e))
            {
                throw new InvalidOperationException(NativeLibraryWords.Missing, e);
            }
            if (code != 0) { result.error = $"meshoptimizer refused the mesh (code {code})"; return result; }
            Compact(welded, regions.weldedOf, output, (int)outCount, out var positionsOut, out var indicesOut);
            // meshoptimizer fans a flat area from whatever vertices it kept: rebuild those areas.
            // With no error left over the cleanup is skipped: it may move the surface only within that budget.
            var flat = FlatSettings(error, outError, settings.featureAngle);
            if (flat.planeTolerance > 0)
                CollisionPlanarRegions.Rebuild(positionsOut, indicesOut, flat,
                    out result.positions, out result.indices, out result.flat);
            else
            {
                result.positions = positionsOut;
                result.indices = indicesOut;
            }
            if (result.indices.Length == 0) { result.error = "Simplification removed all triangles; lower Max Error"; return result; }
            // Measured against the repaired surface, the fit misses what a remesh moved: the error says it.
            result.resultError = FinalError(outError, flat, result.flat) + repair.pieces.moved;
            result.ok = true;
            return result;
        }

        /// <summary>
        /// Faces within 1° (never more than the shape edge angle, so a shape edge kept by the
        /// simplification is never merged away) and near one plane are one flat area. The distance to the
        /// plane is a quarter of the error at most, and no more than a third of what meshoptimizer left of it,
        /// so the cleanup's bound (three times the distance, see <see cref="FinalError"/>) keeps the whole within the error.
        /// No error left over gives no tolerance, and the cleanup is skipped.
        /// </summary>
        internal static CollisionPlanarRegions.Settings FlatSettings(float error, float simplifyError, float featureAngle)
        {
            float left = Mathf.Max(0, error - simplifyError) / 3f;
            return new CollisionPlanarRegions.Settings { angle = Mathf.Min(CollisionPlanarRegions.DefaultAngle, featureAngle),
                planeTolerance = Mathf.Max(0, Mathf.Min(error * .25f, left)) };
        }

        /// <summary>
        /// The error after the flat cleanup: meshoptimizer's own, plus, when the cleanup took vertices out or flipped edges,
        /// its bound: every face of a flat area lies within the tolerance of its plane on either side (twice the
        /// tolerance across), and an outline vertex goes only while every outline point taken out stays within
        /// the tolerance of the new edge (once more).
        /// </summary>
        internal static float FinalError(float simplifyError, CollisionPlanarRegions.Settings flat, CollisionPlanarRegions.Stats stats) =>
            stats.removedVertices > 0 || stats.flips > 0 ? simplifyError + 3 * flat.planeTolerance : simplifyError;

        internal static float Diagonal(Vector3[] points)
        {
            if (points.Length == 0) return 0;
            Vector3 min = points[0], max = min;
            foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            return (max - min).magnitude;
        }

        static byte[] PositionBytes(Vector3[] points)
        {
            var bytes = new byte[points.Length * 12];
            Buffer.BlockCopy(MeshSimplifier.PackPositions(points), 0, bytes, 0, bytes.Length);
            return bytes;
        }

        // Back to one vertex per position, in the order the faces first use them; a face
        // that lost its area to the weld is left out.
        static void Compact(Vector3[] welded, int[] weldedOf, uint[] output, int count, out Vector3[] positions, out int[] indices)
        {
            var remap = new Dictionary<int, int>();
            var points = new List<Vector3>();
            var tris = new List<int>(count);
            for (int f = 0; f + 2 < count; f += 3)
            {
                int a = weldedOf[output[f]], b = weldedOf[output[f + 1]], c = weldedOf[output[f + 2]];
                if (a == b || b == c || a == c) continue;
                tris.Add(Slot(a)); tris.Add(Slot(b)); tris.Add(Slot(c));
            }
            positions = points.ToArray();
            indices = tris.ToArray();

            int Slot(int w)
            {
                if (!remap.TryGetValue(w, out int index)) { index = points.Count; remap.Add(w, index); points.Add(welded[w]); }
                return index;
            }
        }
    }
}
