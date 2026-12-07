using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// How far a level's surface is from its source's, both ways, at a few points a triangle:
    /// every source vertex, edge middle and triangle centre to the level, the level's edge
    /// middles and centres to the source (the level's vertices stand on the source's). The
    /// source's tree is built once for a chain. meshoptimizer's own error is an estimate
    /// that runs short along a curved border; this is the number a level is held to.
    /// </summary>
    internal sealed class LodDistance
    {
        readonly Vector3[] positions;
        readonly TriangleBvh source;
        readonly Vector3[] sourcePoints;

        internal LodDistance(Vector3[] positions, int[] triangles)
        {
            this.positions = positions;
            source = new TriangleBvh(positions, triangles);
            var points = new List<Vector3>();
            var used = new HashSet<int>(triangles);
            foreach (int vertex in used) points.Add(positions[vertex]);
            AddSamples(positions, triangles, points);
            sourcePoints = points.ToArray();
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

        internal float Measure(Vector3[] levelPositions, int[] level)
        {
            if (level.Length == 0) return float.PositiveInfinity;
            var tree = new TriangleBvh(levelPositions, level);
            float worstSq = 0;
            foreach (var point in sourcePoints) worstSq = Mathf.Max(worstSq, tree.FindNearest(point).distSq);
            var levelPoints = new List<Vector3>();
            AddSamples(levelPositions, level, levelPoints);
            foreach (var point in levelPoints) worstSq = Mathf.Max(worstSq, source.FindNearest(point).distSq);
            return Mathf.Sqrt(worstSq);
        }
    }
}
