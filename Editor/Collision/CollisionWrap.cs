using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A model's collider as a shell wrapped around it: the model is filled into voxels, the
    /// surface of the filled volume is taken as one closed mesh, and that mesh is simplified on
    /// positions alone. What the model is made of does not matter to it: rubble, organic shapes,
    /// parts that pass through each other, open or doubled faces all come out as one skin, with
    /// what lies inside gone and openings narrower than a cell closed. The cell is what it costs:
    /// a part thinner than a cell is thickened to one or lost (and may fold into a sheet of two
    /// sides when simplified), and flat faces come back with the triangles of a remesh, not the
    /// model's own. So it is the answer where the model's own parts
    /// are not worth keeping (<see cref="CollisionProxy"/> keeps them). Arrays in, arrays out;
    /// needs the native plugin; safe on a worker.
    /// </summary>
    internal static class CollisionWrap
    {
        internal struct Settings
        {
            /// <summary>Cells of the grid along the model's longest side: an opening narrower than a cell is closed, a part thinner than one is lost or thickened.</summary>
            internal int resolution;
            /// <summary>How far the simplified shell may stand from the voxel surface, as a fraction of the model's diagonal.</summary>
            internal float tolerance;
            /// <summary>Separate pieces of the shell smaller than this fraction of the diagonal are left out.</summary>
            internal float minDetail;

            internal static Settings Default => new Settings { resolution = 64, tolerance = .02f, minDetail = .04f };
        }

        internal sealed class Result
        {
            internal bool ok;
            internal string error;
            internal Vector3[] positions;
            internal int[] indices;
            /// <summary>Closed pieces of the shell kept, and small ones left out.</summary>
            internal int pieces, leftOut;
            /// <summary>Model units: a voxel's side, and the simplification's tolerance.</summary>
            internal float cell, tolerance;
            /// <summary>The shell's triangles before the simplification, and after.</summary>
            internal int voxelTriangles, triangles;
        }

        static readonly object VoxelGate = new object();

        internal const int MinResolution = 8;
        internal const int MaxResolution = 256;

        internal static bool ValidSettings(Settings settings) =>
            settings.resolution >= MinResolution && settings.resolution <= MaxResolution &&
            settings.tolerance > 0 && settings.tolerance <= .25f && settings.minDetail >= 0 && settings.minDetail <= .5f;

        internal static Result Build(Vector3[] positions, int[] indices, Settings settings, CancellationToken cancel = default, Action<float> progress = null)
        {
            var result = new Result();
            if (!ValidSettings(settings)) { result.error = $"Cells must be {MinResolution}-{MaxResolution}, the tolerance over 0 and at most 25% of the size"; return result; }
            if (!CollisionShapes.HasArea(positions, indices)) { result.error = "The mesh has no faces with area"; return result; }
            float diagonal = CollisionSimplifier.Diagonal(positions);
            if (!(diagonal > 0)) { result.error = "The mesh has no size"; return result; }
            result.cell = LongestSide(positions) / (settings.resolution - 2);
            result.tolerance = settings.tolerance * diagonal;

            RemeshNative.IndexedMesh voxels;
            // One shell is filled at a time: the native voxel remesh is not known to be safe from two threads and holds
            // a large grid. The rest of a wrap, the simplification and its checks, runs beside other parts' builds.
            while (!Monitor.TryEnter(VoxelGate, 100))
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Invoke(0); // waiting is no stall
            }
            try
            {
                RemeshNative.CheckAvailable(() => { });
                voxels = RemeshNative.Voxelize(positions, indices, new RemeshSettings { voxelResolution = settings.resolution }, cancel, "Wrap Cells");
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
            {
                result.error = "The voxel shell could not be made: " + e.Message;
                return result;
            }
            finally
            {
                Monitor.Exit(VoxelGate);
            }
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(.5f);
            CollisionCoacd.Weld(voxels.positions, voxels.indices, out var welded, out var faces);
            result.voxelTriangles = faces.Length / 3;

            // The shell's closed pieces: the grid is filled as a solid, so a hollow inside the model has no skin of its own.
            var kept = CollisionPiece.Islands(welded, faces);
            float detail = settings.minDetail * diagonal;
            var large = kept.FindAll(piece => piece.Diagonal >= detail);
            if (large.Count > 0) { result.leftOut = kept.Count - large.Count; kept = large; }

            var points = new List<Vector3>();
            var triangles = new List<int>();
            for (int k = 0; k < kept.Count; k++)
            {
                cancel.ThrowIfCancellationRequested();
                var made = Simplified(kept[k], result.tolerance, cancel);
                int start = points.Count;
                points.AddRange(made.positions);
                foreach (int index in made.indices) triangles.Add(start + index);
                progress?.Invoke(.5f + .5f * (k + 1) / kept.Count);
            }
            result.pieces = kept.Count;
            result.positions = points.ToArray();
            result.indices = triangles.ToArray();
            result.triangles = result.indices.Length / 3;
            result.ok = result.triangles > 0;
            if (!result.ok) result.error = "The voxel shell is empty";
            return result;
        }

        // A piece of the shell with fewer triangles, on positions alone, simplified at the tolerance. The simplifier's
        // error is no bound on where the result stands (a thin part of the shell can fold or go), so the result is
        // measured: every corner and face of the piece within twice the tolerance of it, and the piece's volume still
        // in it (a slab folded into a sheet stands near every corner and holds nothing). Where it fails, again at a
        // smaller error; the finest that was made where none passes.
        static (Vector3[] positions, int[] indices) Simplified(CollisionPiece piece, float tolerance, CancellationToken cancel)
        {
            float diagonal = piece.Diagonal;
            if (!(diagonal > 0)) return (piece.points, piece.triangles);
            double volume = SignedVolume(piece.points, piece.triangles);
            (Vector3[] positions, int[] indices) finest = (piece.points, piece.triangles);
            float error = tolerance;
            for (int attempt = 0; attempt < Attempts; attempt++, error *= ErrorStep)
            {
                cancel.ThrowIfCancellationRequested();
                var simplified = CollisionSimplifier.Simplify(piece.points, piece.triangles, new CollisionSimplifier.Settings
                {
                    maxError = Mathf.Min(1f, error / diagonal), featureAngle = 180,
                    openMeshes = CollisionMeshBuilder.OpenMeshes.Leave,
                });
                if (!simplified.ok) continue;
                finest = (simplified.positions, simplified.indices);
                if (SignedVolume(simplified.positions, simplified.indices) >= volume * KeptVolume &&
                    CollisionProxy.Covers(piece, simplified.positions, simplified.indices, tolerance * Reach))
                    return finest;
            }
            return finest;
        }

        // The errors tried run from the tolerance down to a twentieth of it.
        const int Attempts = 9;
        const float ErrorStep = .7f;
        const double KeptVolume = .5;
        const float Reach = 2f;

        // The grid spans the longest side of the model's bounds, less a cell of padding at each end.
        static float LongestSide(Vector3[] positions)
        {
            Vector3 min = positions[0], max = positions[0];
            foreach (var p in positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            var size = max - min;
            return Mathf.Max(size.x, Mathf.Max(size.y, size.z));
        }

        static double SignedVolume(Vector3[] positions, int[] indices)
        {
            double volume = 0;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]];
                volume += (double)a.x * ((double)b.y * c.z - (double)b.z * c.y)
                        - (double)a.y * ((double)b.x * c.z - (double)b.z * c.x)
                        + (double)a.z * ((double)b.x * c.y - (double)b.y * c.x);
            }
            return volume / 6;
        }
    }
}
