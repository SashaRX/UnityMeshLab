using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Rebuild a proven convex, single-boundary planar domain without raster stair steps.
    /// This is not a hull: every retained corner belongs to the actual source boundary and an
    /// aperture, concavity, inconsistent edge, or area discrepancy rejects the candidate.</summary>
    internal static class StructureProxyExactDomain
    {
        struct Edge { internal int A, B, Count; }
        internal static bool TryEmit(StructureProxyBuilder.Patch patch, StructureProxySettings settings,
            StructureProxyGridMesher.Output output, CancellationToken token, out int boundaryVertices)
            => TryEmit(patch, settings, output, token, out boundaryVertices, out _, out _, out _);

        internal static bool TryEmit(StructureProxyBuilder.Patch patch, StructureProxySettings settings,
            StructureProxyGridMesher.Output output, CancellationToken token, out int boundaryVertices,
            out bool bounded, out float errorBound, out float measuredSampleError)
        {
            boundaryVertices = 0; bounded = false; errorBound = 0; measuredSampleError = 0;
            if (settings.ExtrusionDepth > 0 || patch.Faces.Count > 4096) return false;
            var points = new List<Vector3>(); var ids = new Dictionary<Vector3, int>();
            var edges = new Dictionary<(int, int), Edge>(); double sourceArea = 0;
            foreach (var face in patch.Faces)
            {
                token.ThrowIfCancellationRequested(); var vertices = new[] { face.A, face.B, face.C }; var triangle = new int[3];
                for (int k = 0; k < 3; ++k)
                {
                    if (!ids.TryGetValue(vertices[k], out int id)) { id = points.Count; ids.Add(vertices[k], id); points.Add(vertices[k]); }
                    triangle[k] = id;
                }
                double projectedArea = Vector3.Dot(Vector3.Cross(face.B - face.A, face.C - face.A), patch.Normal) * .5;
                if (projectedArea <= 0) return false;
                sourceArea += projectedArea;
                for (int k = 0; k < 3; ++k)
                {
                    int a = triangle[k], b = triangle[(k + 1) % 3]; if (a == b) return false;
                    var key = (Math.Min(a, b), Math.Max(a, b));
                    if (edges.TryGetValue(key, out var edge))
                    { if (edge.Count != 1 || edge.A != b || edge.B != a) return false; edge.Count = 2; edges[key] = edge; }
                    else edges.Add(key, new Edge { A = a, B = b, Count = 1 });
                }
            }
            var outgoing = new Dictionary<int, int>(); var incoming = new HashSet<int>(); int seed = int.MaxValue;
            foreach (var edge in edges.Values) if (edge.Count == 1)
            {
                if (outgoing.ContainsKey(edge.A) || !incoming.Add(edge.B)) return false;
                outgoing.Add(edge.A, edge.B); seed = Math.Min(seed, edge.A);
            }
            if (outgoing.Count < 3 || outgoing.Count > 512) return false;
            var loop = new List<int>(); int current = seed;
            do
            {
                token.ThrowIfCancellationRequested(); loop.Add(current);
                if (!outgoing.TryGetValue(current, out current) || loop.Count > outgoing.Count) return false;
            } while (current != seed);
            if (loop.Count != outgoing.Count) return false; // More than one boundary: hole or island.
            float length = 1; for (int i = 0; i < loop.Count; ++i) length = Mathf.Max(length, Vector3.Distance(points[loop[i]], points[loop[(i + 1) % loop.Count]]));
            double epsilon = length * length * 1e-7;
            var clean = new List<int>();
            for (int i = 0; i < loop.Count; ++i)
            {
                var a = points[loop[(i + loop.Count - 1) % loop.Count]]; var b = points[loop[i]]; var c = points[loop[(i + 1) % loop.Count]];
                var cross = Vector3.Cross(b - a, c - b); double turn = Vector3.Dot(cross, patch.Normal);
                if (turn < 0) return false; // No replacement of even a small concavity by a hull chord.
                if (cross.sqrMagnitude == 0 && Vector3.Dot(b - a, c - b) >= 0) continue;
                clean.Add(loop[i]);
            }
            if (clean.Count < 3) return false;
            // Positive local turns alone do not prove convexity (a star can have them). Require
            // every corner in every oriented boundary half-plane in the chosen projection.
            for (int i = 0; i < clean.Count; ++i)
            {
                token.ThrowIfCancellationRequested(); var a = points[clean[i]]; var b = points[clean[(i + 1) % clean.Count]];
                foreach (int id in clean)
                    if (Vector3.Dot(Vector3.Cross(b - a, points[id] - a), patch.Normal) < -epsilon) return false;
            }
            var first = points[clean[0]]; double area = 0;
            for (int i = 1; i + 1 < clean.Count; ++i)
            {
                double triangleArea = Vector3.Dot(Vector3.Cross(points[clean[i]] - first, points[clean[i + 1]] - first), patch.Normal) * .5;
                if (triangleArea <= epsilon) return false; area += triangleArea;
            }
            if (Math.Abs(area - sourceArea) > Math.Max(1e-6, Math.Abs(sourceArea) * 1e-5)) return false;
            // Both source and rebuilt triangles cover the same convex projected domain. Their
            // normal-height values are convex combinations of these source vertices. Therefore
            // the complete source height range bounds BOTH directions of surface distance at
            // corresponding projected points, not just the tested centroids.
            double low = 0, high = 0; var normal = patch.Normal.normalized;
            foreach (var point in points)
            {
                double h = (double)normal.x * (point.x - first.x) + (double)normal.y * (point.y - first.y) + (double)normal.z * (point.z - first.z);
                low = Math.Min(low, h); high = Math.Max(high, h);
            }
            errorBound = (float)(high - low); bounded = errorBound > length * 2e-6f;
            if (bounded && (settings.PlaneDistanceTolerance <= 0 || settings.ContourTolerance <= 0 ||
                errorBound > Math.Min(settings.PlaneDistanceTolerance, settings.ContourTolerance))) return false;
            if (bounded)
            {
                var capPoints = new Vector3[clean.Count]; for (int i = 0; i < clean.Count; ++i) capPoints[i] = points[clean[i]];
                var capIndices = new int[(clean.Count - 2) * 3];
                for (int i = 1; i + 1 < clean.Count; ++i) { capIndices[(i - 1) * 3] = 0; capIndices[(i - 1) * 3 + 1] = i; capIndices[(i - 1) * 3 + 2] = i + 1; }
                var sourceIndices = new int[patch.Faces.Count * 3];
                for (int i = 0; i < patch.Faces.Count; ++i) { var f = patch.Faces[i]; sourceIndices[i * 3] = ids[f.A]; sourceIndices[i * 3 + 1] = ids[f.B]; sourceIndices[i * 3 + 2] = ids[f.C]; }
                var sourcePoints = points.ToArray();
                measuredSampleError = Math.Max(SampleError(sourcePoints, sourceIndices, new TriangleBvh(capPoints, capIndices), token),
                    SampleError(capPoints, capIndices, new TriangleBvh(sourcePoints, sourceIndices), token));
                if (measuredSampleError > errorBound + length * 2e-6f) return false;
            }
            int start = output.Positions.Count; foreach (int id in clean) output.Positions.Add(points[id]);
            for (int i = 1; i + 1 < clean.Count; ++i)
            { output.Indices.Add(start); output.Indices.Add(start + i); output.Indices.Add(start + i + 1); output.PatchIds.Add(patch.Report.Id); }
            boundaryVertices = clean.Count; return true;
        }

        static float SampleError(Vector3[] points, int[] indices, TriangleBvh target, CancellationToken token)
        {
            float maximum = 0;
            foreach (var point in points) { token.ThrowIfCancellationRequested(); maximum = Mathf.Max(maximum, Mathf.Sqrt(target.FindNearest(point).distSq)); }
            for (int i = 0; i < indices.Length; i += 3)
            {
                token.ThrowIfCancellationRequested(); var center = (points[indices[i]] + points[indices[i + 1]] + points[indices[i + 2]]) / 3;
                maximum = Mathf.Max(maximum, Mathf.Sqrt(target.FindNearest(center).distSq));
            }
            return maximum;
        }
    }
}
