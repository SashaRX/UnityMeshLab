using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Reconstruct a single simple source boundary, preserving concavity and rejecting holes.</summary>
    internal static class StructureProxySimpleDomain
    {
        struct Edge { internal int A, B, Count; }
        /// <summary>Triangulate one simple projected loop without moving or removing any corner.
        /// Indices address the original input and face the supplied normal, regardless of loop winding.
        /// Failure never publishes partial indices; cancellation throws. This intentionally does not
        /// share the source-domain cleanup or float acceptance policy used by TryEmit.</summary>
        internal static bool TryTriangulateLoop(IReadOnlyList<Vector3> points, Vector3 normal,
            int maximumWork, CancellationToken token, out int[] indices, out int work, out string reason)
        {
            indices = Array.Empty<int>(); work = 0; reason = null;
            token.ThrowIfCancellationRequested();
            if (points == null || points.Count < 3 || points.Count > 512)
            { reason = "A loop must contain between 3 and 512 corners."; return false; }
            if (!LoopFinite(normal) || !LoopFinite(normal.sqrMagnitude) || normal.sqrMagnitude <= 0)
            { reason = "The loop normal is not finite and float-stable."; return false; }
            normal = normal.normalized;
            if (!LoopFinite(normal) || normal.sqrMagnitude < .5f)
            { reason = "The loop normal cannot be normalized in float precision."; return false; }
            if (maximumWork <= 0)
            { reason = "Loop triangulation work limit exhausted."; return false; }

            for (int i = 0; i < points.Count; i++)
            {
                if (!LoopStep(maximumWork, token, ref work, out reason)) return false;
                if (!LoopFinite(points[i]))
                { reason = "The loop contains a nonfinite corner."; return false; }
            }
            double signedArea = 0, absoluteArea = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if (!LoopStep(maximumWork, token, ref work, out reason)) return false;
                var a = points[(i + points.Count - 1) % points.Count];
                var b = points[i]; var c = points[(i + 1) % points.Count];
                if (LoopProjectedDot(b, c, b, c, normal) <= 0)
                { reason = "The loop contains a zero projected edge."; return false; }
                if (LoopTurn(a, b, c, normal) == 0 && LoopProjectedDot(a, b, b, c, normal) <= 0)
                { reason = "Adjacent loop edges overlap or turn back."; return false; }
                double area = LoopTurn(points[0], b, c, normal);
                signedArea += area; absoluteArea += Math.Abs(area);
            }
            if (Math.Abs(signedArea) <= absoluteArea * 1e-14)
            { reason = "The loop has zero or numerically ambiguous projected area."; return false; }

            // Inclusive tests reject nonadjacent contact as well as proper intersections.
            // No snapping, tolerance welding or removal of projected-collinear seams occurs.
            for (int i = 0; i < points.Count; i++)
                for (int j = i + 1; j < points.Count; j++)
                {
                    if (!LoopStep(maximumWork, token, ref work, out reason)) return false;
                    if (j == i + 1 || (i == 0 && j == points.Count - 1)) continue;
                    if (LoopEdgesIntersect(points[i], points[(i + 1) % points.Count],
                        points[j], points[(j + 1) % points.Count], normal))
                    { reason = "Nonadjacent loop edges cross, touch or overlap."; return false; }
                }

            var remaining = new List<int>(points.Count);
            for (int i = 0; i < points.Count; i++) remaining.Add(signedArea > 0 ? i : points.Count - 1 - i);
            var triangles = new List<int>((points.Count - 2) * 3);
            while (remaining.Count > 3)
            {
                bool clipped = false;
                for (int i = 0; i < remaining.Count; i++)
                {
                    if (!LoopStep(maximumWork, token, ref work, out reason)) return false;
                    int a = remaining[(i + remaining.Count - 1) % remaining.Count];
                    int b = remaining[i], c = remaining[(i + 1) % remaining.Count];
                    if (!LoopStableTriangle(points[a], points[b], points[c], normal)) continue;
                    // A stable ear is not useful if its removal leaves a float-degenerate final face.
                    if (remaining.Count == 4 && !LoopStableTriangle(points[a], points[c],
                        points[remaining[(i + 2) % remaining.Count]], normal)) continue;
                    bool blocked = false;
                    foreach (int k in remaining)
                    {
                        if (!LoopStep(maximumWork, token, ref work, out reason)) return false;
                        if (k == a || k == b || k == c) continue;
                        if (LoopTurn(points[a], points[b], points[k], normal) >= 0 &&
                            LoopTurn(points[b], points[c], points[k], normal) >= 0 &&
                            LoopTurn(points[c], points[a], points[k], normal) >= 0)
                        { blocked = true; break; }
                    }
                    if (blocked) continue;
                    triangles.Add(a); triangles.Add(b); triangles.Add(c);
                    remaining.RemoveAt(i); clipped = true; break;
                }
                if (!clipped)
                { reason = "No nondegenerate, float-stable ear preserves every loop corner."; return false; }
            }
            triangles.AddRange(remaining);
            double emittedArea = 0;
            for (int i = 0; i < triangles.Count; i += 3)
            {
                if (!LoopStep(maximumWork, token, ref work, out reason)) return false;
                var a = points[triangles[i]]; var b = points[triangles[i + 1]]; var c = points[triangles[i + 2]];
                if (!LoopStableTriangle(a, b, c, normal))
                { reason = "A loop triangle has a zero or float-unstable normal."; return false; }
                emittedArea += LoopTurn(a, b, c, normal);
            }
            if (Math.Abs(emittedArea - Math.Abs(signedArea)) > absoluteArea * 1e-12)
            { reason = "Triangulated area does not match the original loop."; return false; }
            indices = triangles.ToArray(); return true;
        }

        static bool LoopStep(int maximumWork, CancellationToken token, ref int work, out string reason)
        {
            token.ThrowIfCancellationRequested();
            reason = null;
            if (work >= maximumWork) { reason = "Loop triangulation work limit exhausted."; return false; }
            work++; return true;
        }

        static bool LoopFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool LoopFinite(Vector3 value) => LoopFinite(value.x) && LoopFinite(value.y) && LoopFinite(value.z);

        static double LoopTurn(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
        {
            double x = (double)b.x - a.x, y = (double)b.y - a.y, z = (double)b.z - a.z;
            double u = (double)c.x - a.x, v = (double)c.y - a.y, w = (double)c.z - a.z;
            return (y * w - z * v) * normal.x + (z * u - x * w) * normal.y + (x * v - y * u) * normal.z;
        }

        static double LoopProjectedDot(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
        {
            double x = (double)b.x - a.x, y = (double)b.y - a.y, z = (double)b.z - a.z;
            double u = (double)d.x - c.x, v = (double)d.y - c.y, w = (double)d.z - c.z;
            double ax = y * normal.z - z * normal.y, ay = z * normal.x - x * normal.z, az = x * normal.y - y * normal.x;
            double bx = v * normal.z - w * normal.y, by = w * normal.x - u * normal.z, bz = u * normal.y - v * normal.x;
            return ax * bx + ay * by + az * bz;
        }

        static bool LoopEdgesIntersect(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
        {
            double abC = LoopTurn(a, b, c, normal), abD = LoopTurn(a, b, d, normal);
            double cdA = LoopTurn(c, d, a, normal), cdB = LoopTurn(c, d, b, normal);
            if (abC == 0 && abD == 0 && cdA == 0 && cdB == 0)
            {
                double end = LoopProjectedDot(a, b, a, b, normal);
                double cAlong = LoopProjectedDot(a, b, a, c, normal), dAlong = LoopProjectedDot(a, b, a, d, normal);
                return Math.Max(cAlong, dAlong) >= 0 && Math.Min(cAlong, dAlong) <= end;
            }
            return !((abC > 0 && abD > 0) || (abC < 0 && abD < 0) ||
                (cdA > 0 && cdB > 0) || (cdA < 0 && cdB < 0));
        }

        static bool LoopStableTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
        {
            var cross = Vector3.Cross(b - a, c - a);
            if (!LoopFinite(cross) || !LoopFinite(cross.sqrMagnitude) || cross.normalized.sqrMagnitude < .5f)
                return false;
            float facing = Vector3.Dot(cross, normal);
            if (!LoopFinite(facing) || facing <= 0) return false;
            double x = (double)b.x - a.x, y = (double)b.y - a.y, z = (double)b.z - a.z;
            double u = (double)c.x - a.x, v = (double)c.y - a.y, w = (double)c.z - a.z;
            // Conservative float arithmetic error bound, not a geometric cleanup tolerance.
            // Near-cancelling products cannot certify a stable orientation in the output mesh.
            double products = (Math.Abs(y * w) + Math.Abs(z * v)) * Math.Abs(normal.x) +
                (Math.Abs(z * u) + Math.Abs(x * w)) * Math.Abs(normal.y) +
                (Math.Abs(x * v) + Math.Abs(y * u)) * Math.Abs(normal.z);
            double error = products * 1e-6;
            return facing > error && LoopTurn(a, b, c, normal) > error;
        }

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
            long work = 0;
            var clean = new List<int>(loop);
            // Reject all nonadjacent intersections, including touching and overlapping edges.
            for (int i = 0; i < clean.Count; ++i)
                for (int j = i + 1; j < clean.Count; ++j)
                {
                    token.ThrowIfCancellationRequested();
                    if (++work > settings.MaxPlaneComparisons) return false;
                    if (j == i + 1 || (i == 0 && j == clean.Count - 1)) continue;
                    var a = points[clean[i]]; var b = points[clean[(i + 1) % clean.Count]];
                    var c = points[clean[j]]; var d = points[clean[(j + 1) % clean.Count]];
                    double abC = Turn(a,b,c,patch.Normal), abD = Turn(a,b,d,patch.Normal);
                    double cdA = Turn(c,d,a,patch.Normal), cdB = Turn(c,d,b,patch.Normal);
                    if (abC == 0 && abD == 0 && cdA == 0 && cdB == 0)
                    {
                        // Collinear supporting lines do not imply intersecting segments.
                        // Compare extents along the boundary edge in the patch projection;
                        // touching endpoints and overlapping intervals still reject.
                        var along = Vector3.Cross(patch.Normal, Vector3.Cross(b - a, patch.Normal));
                        double end = Vector3.Dot(b - a, along);
                        double cAlong = Vector3.Dot(c - a, along), dAlong = Vector3.Dot(d - a, along);
                        if (Math.Max(cAlong, dAlong) < 0 || Math.Min(cAlong, dAlong) > end) continue;
                    }
                    if (abC * abD <= 0 && cdA * cdB <= 0) return false;
                }
            // Remove only an exactly forward-collinear middle vertex. Its two boundary
            // segments and their replacement are the same closed segment, so projected
            // coverage, concavities, heights and the continuous error bound are unchanged.
            // Validate the original loop above first: cleanup must not hide a crossing.
            bool removed;
            do
            {
                removed = false;
                for (int i = 0; i < clean.Count && clean.Count > 3; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (++work > settings.MaxPlaneComparisons) return false;
                    var a = points[clean[(i + clean.Count - 1) % clean.Count]];
                    var b = points[clean[i]]; var c = points[clean[(i + 1) % clean.Count]];
                    if (!ExactlyBetween(a, b, c)) continue;
                    clean.RemoveAt(i); removed = true; break;
                }
            } while (removed);
            var remaining = new List<int>();
            for (int i = 0; i < clean.Count; ++i) remaining.Add(i);
            var capIndicesList = new List<int>();
            while (remaining.Count > 3)
            {
                token.ThrowIfCancellationRequested(); bool clipped = false;
                for (int i = 0; i < remaining.Count; ++i)
                {
                    token.ThrowIfCancellationRequested();
                    if (++work > settings.MaxPlaneComparisons) return false;
                    int a = remaining[(i + remaining.Count - 1) % remaining.Count];
                    int b = remaining[i], c = remaining[(i + 1) % remaining.Count];
                    var pa = points[clean[a]]; var pb = points[clean[b]]; var pc = points[clean[c]];
                    if (Turn(pa,pb,pc,patch.Normal) <= epsilon) continue;
                    bool blocked = false;
                    foreach (int k in remaining)
                    {
                        token.ThrowIfCancellationRequested();
                        if (++work > settings.MaxPlaneComparisons) return false;
                        if (k == a || k == b || k == c) continue;
                        var p = points[clean[k]];
                        if (Turn(pa,pb,p,patch.Normal) >= -epsilon &&
                            Turn(pb,pc,p,patch.Normal) >= -epsilon &&
                            Turn(pc,pa,p,patch.Normal) >= -epsilon) { blocked = true; break; }
                    }
                    if (blocked) continue;
                    capIndicesList.Add(a); capIndicesList.Add(b); capIndicesList.Add(c);
                    remaining.RemoveAt(i); clipped = true; break;
                }
                if (!clipped) return false;
            }
            capIndicesList.AddRange(remaining);
            var capIndices = capIndicesList.ToArray();
            var first = points[clean[0]]; double area = 0;
            for (int i = 0; i < capIndices.Length; i += 3)
            {
                double triangleArea = Turn(points[clean[capIndices[i]]], points[clean[capIndices[i+1]]],
                    points[clean[capIndices[i+2]]], patch.Normal) * .5;
                if (triangleArea <= epsilon) return false;
                area += triangleArea;
            }
            if (Math.Abs(area - sourceArea) > Math.Max(1e-6, Math.Abs(sourceArea) * 1e-5)) return false;
            // Both source and rebuilt triangles cover the same simple projected domain. Their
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
                var sourceIndices = new int[patch.Faces.Count * 3];
                for (int i = 0; i < patch.Faces.Count; ++i) { var f = patch.Faces[i]; sourceIndices[i * 3] = ids[f.A]; sourceIndices[i * 3 + 1] = ids[f.B]; sourceIndices[i * 3 + 2] = ids[f.C]; }
                var sourcePoints = points.ToArray();
                measuredSampleError = Math.Max(SampleError(sourcePoints, sourceIndices, new TriangleBvh(capPoints, capIndices), token),
                    SampleError(capPoints, capIndices, new TriangleBvh(sourcePoints, sourceIndices), token));
                if (measuredSampleError > errorBound + length * 2e-6f) return false;
            }
            int start = output.Positions.Count; foreach (int id in clean) output.Positions.Add(points[id]);
            for (int i = 0; i < capIndices.Length; i += 3)
            { output.Indices.Add(start + capIndices[i]); output.Indices.Add(start + capIndices[i+1]); output.Indices.Add(start + capIndices[i+2]); output.PatchIds.Add(patch.Report.Id); }
            boundaryVertices = clean.Count; return true;
        }

        static bool ExactlyBetween(Vector3 a, Vector3 b, Vector3 c)
        {
            // No tolerance or squared-float underflow test: do not turn a shallow corner
            // into a straight edge. Differences/products are evaluated in double precision.
            double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
            double vx = (double)c.x - b.x, vy = (double)c.y - b.y, vz = (double)c.z - b.z;
            return uy * vz - uz * vy == 0 && uz * vx - ux * vz == 0 && ux * vy - uy * vx == 0 &&
                ux * vx + uy * vy + uz * vz >= 0;
        }

        static double Turn(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
            => Vector3.Dot(Vector3.Cross(b - a, c - a), normal);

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
