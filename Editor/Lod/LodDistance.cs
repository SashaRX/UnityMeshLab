using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// How far a level's surface is from its source's, both ways, at a few points a triangle:
    /// every source vertex, edge middle and triangle centre to the level, the level's edge
    /// middles and centres to the source (the level's vertices stand on the source's). The
    /// source's tree is built once for a chain. meshoptimizer's own error is an estimate
    /// that runs short along a curved border; this is the number a level is held to.
    /// Where small parts may go (pruned), a separate piece of the source counts at most its
    /// own radius: gone, it changes the picture by its size, not by its distance from the rest.
    /// </summary>
    internal sealed class LodDistance
    {
        readonly TriangleBvh source;
        readonly Vector3[] sourcePoints;
        /// <summary>Per source point, the piece it lies on (touching by position).</summary>
        readonly int[] pointPiece;
        /// <summary>Per piece, half the diagonal of its bounds.</summary>
        readonly float[] pieceRadius;

        internal LodDistance(Vector3[] positions, int[] triangles)
        {
            source = new TriangleBvh(positions, triangles);
            var pieces = Pieces(positions, triangles, out int pieceCount);
            var points = new List<Vector3>();
            var onPiece = new List<int>();
            var used = new HashSet<int>(triangles);
            foreach (int vertex in used) { points.Add(positions[vertex]); onPiece.Add(pieces[vertex]); }
            AddSamples(positions, triangles, points);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                for (int k = 0; k < 4; k++) onPiece.Add(pieces[triangles[t]]);
            sourcePoints = points.ToArray();
            pointPiece = onPiece.ToArray();
            var bounds = new Bounds[pieceCount];
            var seen = new bool[pieceCount];
            foreach (int vertex in used)
            {
                int piece = pieces[vertex];
                if (seen[piece]) bounds[piece].Encapsulate(positions[vertex]);
                else { bounds[piece] = new Bounds(positions[vertex], Vector3.zero); seen[piece] = true; }
            }
            pieceRadius = new float[pieceCount];
            for (int p = 0; p < pieceCount; p++) pieceRadius[p] = bounds[p].extents.magnitude;
        }

        /// <summary>Per vertex, its piece: vertices joined by a triangle or by the same position.</summary>
        static int[] Pieces(Vector3[] positions, int[] triangles, out int count)
        {
            var set = new DisjointSet(positions.Length);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                set.Union(triangles[t], triangles[t + 1]);
                set.Union(triangles[t], triangles[t + 2]);
            }
            var first = new Dictionary<Vector3, int>(ExactVector3Comparer.Instance);
            for (int v = 0; v < positions.Length; v++)
                if (first.TryGetValue(positions[v], out int at)) set.Union(at, v);
                else first.Add(positions[v], v);
            return set.Labels(out count);
        }

        static void AddSamples(Vector3[] positions, int[] triangles, List<Vector3> points)
        {
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Vector3 a = positions[triangles[t]], b = positions[triangles[t + 1]], c = positions[triangles[t + 2]];
                points.Add((a + b + c) / 3);
                points.Add((a + b) / 2); points.Add((b + c) / 2); points.Add((c + a) / 2);
            }
        }

        /// <param name="piecesMayGo">Small parts may be pruned: a piece counts at most its own radius.</param>
        internal float Measure(Vector3[] levelPositions, int[] level, bool piecesMayGo = false)
        {
            if (level.Length == 0) return float.PositiveInfinity;
            var tree = new TriangleBvh(levelPositions, level);
            float worstSq = 0;
            if (piecesMayGo)
            {
                var nearest = NearestSq(tree, sourcePoints);
                var pieceSq = new float[pieceRadius.Length];
                for (int i = 0; i < sourcePoints.Length; i++)
                    pieceSq[pointPiece[i]] = Mathf.Max(pieceSq[pointPiece[i]], nearest[i]);
                for (int p = 0; p < pieceSq.Length; p++)
                    worstSq = Mathf.Max(worstSq, Mathf.Min(pieceSq[p], pieceRadius[p] * pieceRadius[p]));
            }
            else
                worstSq = WorstSq(tree, sourcePoints);
            var levelPoints = new List<Vector3>();
            AddSamples(levelPositions, level, levelPoints);
            worstSq = Mathf.Max(worstSq, WorstSq(source, levelPoints.ToArray()));
            return Mathf.Sqrt(worstSq);
        }

        /// <summary>Points to a query a worker thread takes at a time.</summary>
        const int Chunk = 2048;

        /// <summary>
        /// Each point's squared distance to the tree, on the cores (the tree is only read). The
        /// same numbers as one point after another: each is its own query.
        /// </summary>
        static float[] NearestSq(TriangleBvh tree, Vector3[] points)
        {
            var distances = new float[points.Length];
            Parallel.ForEach(Partitioner.Create(0, points.Length, Chunk), range =>
            {
                for (int i = range.Item1; i < range.Item2; i++) distances[i] = tree.FindNearest(points[i]).distSq;
            });
            return distances;
        }

        /// <summary>The largest squared distance of the points to the tree, on the cores: a maximum, so the
        /// same as one point after another, whatever the order the ranges end in.</summary>
        internal static float WorstSq(TriangleBvh tree, Vector3[] points)
        {
            float worst = 0;
            var gate = new object();
            Parallel.ForEach(Partitioner.Create(0, points.Length, Chunk), range =>
            {
                float local = 0;
                for (int i = range.Item1; i < range.Item2; i++) local = Mathf.Max(local, tree.FindNearest(points[i]).distSq);
                lock (gate) worst = Mathf.Max(worst, local);
            });
            return worst;
        }
    }
}
