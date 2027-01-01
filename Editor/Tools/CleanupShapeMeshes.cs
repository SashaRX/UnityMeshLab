// CleanupShapeMeshes.cs — what Cleanup's Show sends to the graphics card for the problems it
// marks: a line mesh and a point mesh per shape for the 3D view, and per UV layout a batch of each
// for the UV canvas. They are made when a shape is first drawn and kept until the shapes go: the
// edges of a dense mesh, gathered anew at every repaint, held the window ten times a second.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    internal sealed class CleanupShapeMeshes : IDisposable
    {
        const float LineWidth = 2f, PointSize = 7f;
        // Half the side of a point's square on the canvas: a share of the layout, and never less than so many pixels.
        const float UvPointShare = .003f, UvPointPixels = 2.5f;
        // A batch of more than so many corners is put together on a worker, and drawn when it is there.
        const int UvAtOnce = 20000;

        readonly Dictionary<FindingShape, (Mesh lines, Mesh points)> kept = new Dictionary<FindingShape, (Mesh, Mesh)>();
        readonly UvPreviewGeometry layouts = new UvPreviewGeometry();
        object layout;

        /// <summary>Called when a batch put together on a worker is there to be drawn.</summary>
        internal Action Ready { get => layouts.Ready; set => layouts.Ready = value; }

        /// <summary>The shape's edges, its faces' own among them, two vertex indices each.</summary>
        internal static List<int> Segments(FindingShape shape)
        {
            var pairs = new List<int>(shape.triangles.Count * 2 + shape.edges.Count);
            for (int t = 0; t + 2 < shape.triangles.Count; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    pairs.Add(shape.triangles[t + k]);
                    pairs.Add(shape.triangles[t + (k + 1) % 3]);
                }
            pairs.AddRange(shape.edges);
            return pairs;
        }

        internal void Draw(MeshViewport3D view, FindingShape shape, Matrix4x4 matrix)
        {
            var (lines, points) = Meshes(shape);
            view.DrawLineMesh(lines, matrix, CleanupPalette.ProblemLine, LineWidth);
            view.DrawPointCloud(points, matrix, CleanupPalette.ProblemPoint, PointSize);
        }

        /// <summary>The meshes the 3D view draws of a shape, each null when the shape has none of its kind.</summary>
        internal (Mesh lines, Mesh points) Meshes(FindingShape shape)
        {
            if (kept.TryGetValue(shape, out var meshes)) return meshes;
            var pairs = Segments(shape);
            if (pairs.Count > 0)
            {
                meshes.lines = NewMesh("Cleanup problem edges", shape.positions);
                meshes.lines.SetIndices(pairs.ToArray(), MeshTopology.Lines, 0, false);
            }
            if (shape.points.Count > 0)
                meshes.points = NewMesh("Cleanup problem points", shape.points.ConvertAll(i => shape.positions[i]).ToArray());
            kept.Add(shape, meshes);
            return meshes;
        }

        static Mesh NewMesh(string name, Vector3[] positions)
            => new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32, vertices = positions };

        /// <summary>
        /// Says which layout the canvas shows: its channel, its mode, its version. The batches of the one before go, whose
        /// UV arrays the canvas may have let go too.
        /// </summary>
        internal void ShowLayout(object shown)
        {
            if (Equals(layout, shown)) return;
            layout = shown;
            layouts.Dispose();
        }

        /// <summary>
        /// The shape at its vertices' places in <paramref name="uv"/>, on the canvas whose tile stands at x, y in this size.
        /// A batch keeps its places in the layout, so a pan or a zoom draws the same one again.
        /// </summary>
        internal void DrawUv(Material material, FindingShape shape, Vector2[] uv, float x, float y, float size)
        {
            // Below the least size in pixels the squares follow the zoom, in steps, so that most of a zoom draws the same batch.
            float half = Mathf.Max(UvPointShare, Mathf.Pow(2, Mathf.Ceil(4 * Mathf.Log(UvPointPixels / size, 2)) / 4));
            var lines = Batch(uv, shape, "lines", null, MeshTopology.Lines, shape.triangles.Count * 2 + shape.edges.Count,
                build => AddSegments(build, shape, uv));
            var points = Batch(uv, shape, "points", half, MeshTopology.Triangles, shape.points.Count * 6,
                build => AddPoints(build, shape, uv, half));
            material.SetPass(0);
            var matrix = UvPreviewGeometry.Matrix(x, y, size);
            if (lines) Graphics.DrawMeshNow(lines, matrix);
            if (points) Graphics.DrawMeshNow(points, matrix);
        }

        Mesh Batch(Vector2[] uv, FindingShape shape, string kind, object state, MeshTopology topology, int corners, Action<UvPreviewGeometry.Builder> build)
            => corners == 0 ? null : layouts.Get(uv, shape, kind, state, topology, build, corners > UvAtOnce ? UvPreviewGeometry.Turn.Worker : UvPreviewGeometry.Turn.Now);

        static void AddSegments(UvPreviewGeometry.Builder build, FindingShape shape, Vector2[] uv)
        {
            build.SetColor(CleanupPalette.ProblemLine);
            var pairs = Segments(shape);
            for (int i = 0; i + 1 < pairs.Count; i += 2)
            {
                Vector2 a = uv[pairs[i]], b = uv[pairs[i + 1]];
                // A UV that is not a number has no place on the canvas.
                if (!Finite(a) || !Finite(b)) continue;
                build.Vertex(a); build.Vertex(b);
            }
        }

        static void AddPoints(UvPreviewGeometry.Builder build, FindingShape shape, Vector2[] uv, float half)
        {
            build.SetColor(CleanupPalette.ProblemPoint);
            foreach (int i in shape.points)
            {
                if (!Finite(uv[i])) continue;
                Vector2 low = uv[i] - new Vector2(half, half), high = uv[i] + new Vector2(half, half);
                Vector2 left = new Vector2(low.x, high.y), right = new Vector2(high.x, low.y);
                build.Vertex(low); build.Vertex(right); build.Vertex(high);
                build.Vertex(low); build.Vertex(high); build.Vertex(left);
            }
        }

        /// <summary>Lets every mesh go. The next shape drawn makes its own.</summary>
        public void Dispose()
        {
            foreach (var (lines, points) in kept.Values)
            {
                if (lines) UnityEngine.Object.DestroyImmediate(lines);
                if (points) UnityEngine.Object.DestroyImmediate(points);
            }
            kept.Clear();
            layouts.Dispose();
        }
    }
}
