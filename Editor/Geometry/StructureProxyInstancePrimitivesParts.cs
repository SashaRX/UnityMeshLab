using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Bounded structural hypothesis from a measured thin rear layer, separated projecting
    /// supports and an overhead slab. No semantic names, asset coordinates or owner-wide convex hull.</summary>
    internal static class StructureProxyInstancePrimitivesParts
    {
        internal sealed class Fit
        {
            internal RemeshNative.IndexedMesh Mesh;
            internal int[] SourceFaces;
            // Matching arrays in deterministic support-band/slab order. Face lists can
            // overlap at shared boundaries; each attribution independently passes containment.
            internal RemeshNative.IndexedMesh[] PartMeshes;
            internal int[][] PartSourceFaces;
            internal Vector3 FacadeNormal;
            // Retain the measured frame for subsequent structural reconstruction. Do not
            // rediscover height/depth from dimensions after an instance transform.
            internal int UpAxis, DepthAxis, DepthSign;
            internal float FacadeDistance, SampledError, ErrorLimit;
            internal string Diagnostic;
        }
        sealed class Support
        {
            internal Bounds Bounds;
            internal readonly List<int> Faces = new List<int>();
        }

        internal static Fit Build(Vector3[] points, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (points == null || points.Length < 3 || points.Length % 3 != 0) return null;
            foreach (var point in points)
                if (float.IsNaN(point.x) || float.IsInfinity(point.x) || float.IsNaN(point.y) ||
                    float.IsInfinity(point.y) || float.IsNaN(point.z) || float.IsInfinity(point.z)) return null;
            var bounds = BoundsOf(points); float diagonal = bounds.size.magnitude;
            Fit best = null;
            for (int depth = 0; depth < 3; depth++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    token.ThrowIfCancellationRequested();
                    if (!DepthGap(points, bounds, depth, sign, out float boundary, out float rear)) continue;
                    for (int up = 0; up < 3; up++)
                    {
                        if (up == depth) continue;
                        int lateral = 3 - depth - up;
                        var fit = BuildFrame(points, bounds, depth, sign, up, lateral, boundary, rear, diagonal, token);
                        if (fit != null && (best == null || fit.SampledError < best.SampledError)) best = fit;
                    }
                }
            return best;
        }

        static bool DepthGap(Vector3[] points, Bounds bounds, int axis, int sign, out float boundary, out float rear)
        {
            boundary = rear = 0; float span = bounds.size[axis];
            if (span <= bounds.size.magnitude * .03f) return false;
            var values = new List<float>(); foreach (var p in points) values.Add(sign * p[axis]); values.Sort();
            float largest = 0; int split = -1;
            for (int i = 1; i < values.Count; i++)
            {
                float gap = values[i] - values[i - 1];
                float rearWidth = values[i - 1] - values[0], frontWidth = values[values.Count - 1] - values[i];
                if (gap < span * .2f || rearWidth > span * .2f || frontWidth < span * .2f || gap <= largest) continue;
                largest = gap; split = i;
            }
            if (split < 0) return false;
            boundary = values[split]; rear = (values[0] + values[split - 1]) * .5f;
            return true;
        }

        static Fit BuildFrame(Vector3[] points, Bounds owner, int depth, int sign, int up, int lateral,
            float boundary, float rear, float diagonal, CancellationToken token)
        {
            float height = owner.size[up], width = owner.size[lateral], epsilon = diagonal * .003f;
            if (height < width * .3f || height > width * 3) return null;
            // Find a measured lintel underside before joining vertical patches. Without
            // this clipping, a coplanar front face joins both posts through the lintel.
            float measuredTop = float.MaxValue;
            foreach (var horizontal in VerticalPatches(points, up, epsilon, token, false))
            {
                var b = horizontal.Bounds;
                float near = sign > 0 ? b.min[depth] : -b.max[depth];
                if (near >= boundary - epsilon && b.size[lateral] >= width * .5f &&
                    b.center[up] >= owner.min[up] + height * .7f && b.center[up] <= owner.max[up] - height * .03f)
                    measuredTop = Mathf.Min(measuredTop, b.center[up]);
            }
            var groups = new List<Support>();
            var patches = VerticalPatches(points, up, epsilon, token, true, measuredTop);
            foreach (var patch in patches)
            {
                var b = patch.Bounds;
                float near = sign > 0 ? b.min[depth] : -b.max[depth];
                if (near < boundary - epsilon || b.size[up] < height * .38f || b.size[lateral] > width * .2f) continue;
                var support = new Support { Bounds = b }; support.Faces.AddRange(patch.Faces);
                // Merge touching cross sections, independent of triangulation and split vertices.
                for (int i = groups.Count - 1; i >= 0; i--)
                {
                    var g = groups[i].Bounds;
                    if (b.min[lateral] > g.max[lateral] + epsilon || b.max[lateral] < g.min[lateral] - epsilon ||
                        b.min[depth] > g.max[depth] + epsilon || b.max[depth] < g.min[depth] - epsilon) continue;
                    b.Encapsulate(g); support.Bounds = b; support.Faces.AddRange(groups[i].Faces); groups.RemoveAt(i);
                }
                groups.Add(support);
            }
            if (groups.Count < 2) return null;
            float front = float.MinValue;
            foreach (var g in groups) front = Mathf.Max(front, sign * g.Bounds.center[depth]);
            groups.RemoveAll(g => front - sign * g.Bounds.center[depth] > owner.size[depth] * .15f);
            if (groups.Count < 2 || groups.Count > 4) return null;
            groups.Sort((a, b) => a.Bounds.center[lateral].CompareTo(b.Bounds.center[lateral]));
            float commonTop = float.MaxValue;
            foreach (var g in groups) commonTop = Mathf.Min(commonTop, g.Bounds.max[up]);
            commonTop = Mathf.Min(commonTop, measuredTop);
            if (commonTop < owner.min[up] + height * .7f || commonTop > owner.max[up] - height * .03f) return null;
            var parts = new List<Bounds>(); var retained = new HashSet<int>();
            // Keep the measured footprint for passage checks, but never extrude the widest
            // base through a narrower shaft. Every height interval must have source support.
            for (int i = 1; i < groups.Count; i++)
                if (groups[i].Bounds.min[lateral] - groups[i - 1].Bounds.max[lateral] < width * .2f) return null;
            foreach (var g in groups)
            {
                var bands = SupportBands(points, g.Bounds, owner.min[up], commonTop, up, lateral,
                    depth, epsilon, width, token);
                if (bands == null) return null;
                parts.AddRange(bands);
            }
            var slabMin = owner.min; var slabMax = owner.max; slabMin[up] = commonTop;
            if (sign > 0) slabMin[depth] = boundary; else slabMax[depth] = -boundary;
            var slab = new Bounds(); slab.SetMinMax(slabMin, slabMax); parts.Add(slab);
            var vertices = new List<Vector3>(); var indices = new List<int>();
            var partMeshes = new List<RemeshNative.IndexedMesh>();
            foreach (var part in parts)
            {
                var box = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds { origin = Vector3.zero,
                    axes = new[] { Vector3.right, Vector3.up, Vector3.forward }, min = part.min, max = part.max });
                partMeshes.Add(box);
                int offset = vertices.Count; vertices.AddRange(box.positions);
                foreach (int index in box.indices) indices.Add(index + offset);
            }
            var mesh = new RemeshNative.IndexedMesh { positions = vertices.ToArray(), indices = indices.ToArray() };
            var sourceIndices = new int[points.Length]; for (int i = 0; i < points.Length; i++) sourceIndices[i] = i;
            var bvh = new TriangleBvh(points, sourceIndices);
            float maxSquared = 0;
            for (int f = 0; f < mesh.indices.Length; f += 3)
            {
                token.ThrowIfCancellationRequested();
                var a = mesh.positions[mesh.indices[f]]; var b = mesh.positions[mesh.indices[f + 1]]; var c = mesh.positions[mesh.indices[f + 2]];
                for (int y = 0; y <= 12; y++) for (int x = 0; x <= 12 - y; x++)
                    maxSquared = Mathf.Max(maxSquared, bvh.FindNearest(a + (b - a) * (x / 12f) + (c - a) * (y / 12f)).distSq);
            }
            float error = Mathf.Sqrt(maxSquared), limit = Mathf.Min(diagonal * .04f, owner.size[depth] * .15f);
            if (error > limit) return null;
            // Only fully contained source faces are counted as represented. AABB overlap alone
            // would claim a crossing detail face even though most of it remains outside the parts.
            var partFaces = new List<int>[parts.Count];
            for (int i = 0; i < partFaces.Length; i++) partFaces[i] = new List<int>();
            for (int f = 0; f < points.Length; f += 3)
            {
                var b = new Bounds(points[f], Vector3.zero); b.Encapsulate(points[f + 1]); b.Encapsulate(points[f + 2]);
                for (int i = 0; i < parts.Count; i++)
                {
                    var domain = parts[i]; domain.Expand(epsilon * 2);
                    if (!domain.Contains(b.min) || !domain.Contains(b.max)) continue;
                    retained.Add(f / 3); partFaces[i].Add(f / 3);
                }
            }
            var partSourceFaces = new int[parts.Count][];
            for (int i = 0; i < parts.Count; i++) partSourceFaces[i] = partFaces[i].ToArray();
            var normal = Vector3.zero; normal[depth] = sign;
            var faces = new int[retained.Count]; retained.CopyTo(faces); Array.Sort(faces);
            return new Fit { Mesh = mesh, SourceFaces = faces, PartMeshes = partMeshes.ToArray(),
                PartSourceFaces = partSourceFaces, FacadeNormal = normal, FacadeDistance = rear,
                UpAxis = up, DepthAxis = depth, DepthSign = sign,
                SampledError = error, ErrorLimit = limit, Diagnostic = "Measured depth-gap structural parts=" + parts.Count + "; depth axis=" + depth +
                    "; split=" + boundary.ToString("G6") + "; rear=" + rear.ToString("G6") + "; sampled candidate-to-source error=" + error.ToString("G6") +
                    "; limit=" + limit.ToString("G6") + "; source detail outside parts remains bake-only; passage between supports retained" };
        }
        // Coplanar connected patches, rather than individual triangles, supply tall-face
        // evidence. Splitting a planar quad into smaller triangles must not erase a post.
        static List<Support> VerticalPatches(Vector3[] points, int up, float epsilon, CancellationToken token, bool vertical = true, float ceiling = float.MaxValue)
        {
            var patches = new List<Support>();
            var normals = new List<Vector3>(); var distances = new List<float>();
            for (int f = 0; f < points.Length; f += 3)
            {
                token.ThrowIfCancellationRequested();
                var normal = Vector3.Cross(points[f + 1] - points[f], points[f + 2] - points[f]);
                if (normal.sqrMagnitude < 1e-16f) continue;
                normal.Normalize();
                if (vertical ? Mathf.Abs(normal[up]) > .25f : Mathf.Abs(normal[up]) < .95f) continue;
                // Canonical sign makes winding and mirrored inputs equivalent.
                int axis = Mathf.Abs(normal.x) > Mathf.Abs(normal.y) ? 0 : 1;
                if (Mathf.Abs(normal.z) > Mathf.Abs(normal[axis])) axis = 2;
                if (normal[axis] < 0) normal = -normal;
                float distance = Vector3.Dot(normal, points[f]);
                var polygon = ClipHeight(new List<Vector3> { points[f], points[f + 1], points[f + 2] }, up, ceiling, false);
                if (polygon.Count < 3) continue;
                var patch = new Support { Bounds = new Bounds(polygon[0], Vector3.zero) };
                foreach (var point in polygon) patch.Bounds.Encapsulate(point);
                if (vertical && patch.Bounds.size[up] <= epsilon * .0001f) continue;
                patch.Faces.Add(f / 3);
                // Repeat after a merge: input face order must not strand a connected patch.
                bool merged;
                do
                {
                    merged = false;
                    for (int i = patches.Count - 1; i >= 0; i--)
                    {
                        if (Vector3.Dot(normal, normals[i]) < .99999f || Mathf.Abs(distance - distances[i]) > epsilon * .05f) continue;
                        var expanded = patch.Bounds; expanded.Expand(epsilon * .1f);
                        if (!expanded.Intersects(patches[i].Bounds)) continue;
                        patch.Bounds.Encapsulate(patches[i].Bounds); patch.Faces.AddRange(patches[i].Faces);
                        patches.RemoveAt(i); normals.RemoveAt(i); distances.RemoveAt(i); merged = true;
                    }
                } while (merged);
                patches.Add(patch); normals.Add(normal); distances.Add(distance);
            }
            return patches;
        }

        static List<Bounds> SupportBands(Vector3[] points, Bounds footprint, float bottom, float top,
            int up, int lateral, int depth, float epsilon, float width, CancellationToken token)
        {
            var faces = new List<int>(); var levels = new List<float> { bottom, top };
            var minimum = footprint.min; var maximum = footprint.max;
            for (int f = 0; f < points.Length; f += 3)
            {
                bool inside = true;
                for (int c = 0; c < 3; c++)
                {
                    var p = points[f + c];
                    if (p[lateral] < minimum[lateral] - epsilon || p[lateral] > maximum[lateral] + epsilon ||
                        p[depth] < minimum[depth] - epsilon || p[depth] > maximum[depth] + epsilon) inside = false;
                }
                if (!inside) continue;
                faces.Add(f);
                for (int c = 0; c < 3; c++)
                    if (points[f + c][up] > bottom && points[f + c][up] < top) levels.Add(points[f + c][up]);
            }
            levels.Sort();
            // Only merge floating-point duplicates, not short measured detail intervals.
            float precision = Mathf.Max(1e-7f, epsilon * .0001f);
            var unique = new List<float>();
            foreach (float level in levels)
                if (unique.Count == 0 || level - unique[unique.Count - 1] > precision) unique.Add(level);
            if (unique.Count > 2048) return null;
            unique[unique.Count - 1] = top;
            var bands = new List<Bounds>();
            for (int i = 1; i < unique.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                float low = unique[i - 1], high = unique[i];
                bool found = false; var bounds = new Bounds();
                foreach (int f in faces)
                {
                    float faceLow = Mathf.Min(points[f][up], Mathf.Min(points[f + 1][up], points[f + 2][up]));
                    float faceHigh = Mathf.Max(points[f][up], Mathf.Max(points[f + 1][up], points[f + 2][up]));
                    // Horizontal boundary faces do not support an entire height interval.
                    if (faceLow >= high - precision || faceHigh <= low + precision) continue;
                    var polygon = new List<Vector3> { points[f], points[f + 1], points[f + 2] };
                    polygon = ClipHeight(polygon, up, low, true);
                    polygon = ClipHeight(polygon, up, high, false);
                    foreach (var point in polygon)
                    {
                        if (!found) { bounds = new Bounds(point, Vector3.zero); found = true; }
                        else bounds.Encapsulate(point);
                    }
                }
                if (!found) return null;
                var min = bounds.min; var max = bounds.max; min[up] = low; max[up] = high;
                bounds.SetMinMax(min, max);
                if (bands.Count > 0)
                {
                    var previous = bands[bands.Count - 1];
                    if (Mathf.Abs(previous.min[lateral] - min[lateral]) <= epsilon &&
                        Mathf.Abs(previous.max[lateral] - max[lateral]) <= epsilon &&
                        Mathf.Abs(previous.min[depth] - min[depth]) <= epsilon &&
                        Mathf.Abs(previous.max[depth] - max[depth]) <= epsilon)
                    { previous.Encapsulate(bounds); bands[bands.Count - 1] = previous; continue; }
                }
                bands.Add(bounds);
                if (bands.Count > 2048) return null;
            }
            // Numerical-height slivers belong to an adjacent measured band, not a gap.
            // Merge into the preceding band (the first one into its successor), keeping
            // their union. The unchanged surface-distance check validates that union.
            for (int i = 0; i < bands.Count && bands.Count > 1;)
            {
                if (bands[i].size[up] > epsilon) { i++; continue; }
                int adjacent = i == 0 ? 1 : i - 1;
                var joined = bands[adjacent]; joined.Encapsulate(bands[i]);
                bands[adjacent] = joined; bands.RemoveAt(i);
                if (i > 0) i--;
            }
            if (bands.Count == 0 || bands.Count > 64) return null;
            foreach (var band in bands)
                if (band.size[lateral] <= epsilon || band.size[depth] <= epsilon || band.size[lateral] > width * .22f) return null;
            return bands;
        }

        static List<Vector3> ClipHeight(List<Vector3> polygon, int axis, float level, bool above)
        {
            var result = new List<Vector3>();
            if (polygon.Count == 0) return result;
            var previous = polygon[polygon.Count - 1]; bool previousInside = above ? previous[axis] >= level : previous[axis] <= level;
            foreach (var current in polygon)
            {
                bool inside = above ? current[axis] >= level : current[axis] <= level;
                if (inside != previousInside)
                    result.Add(previous + (current - previous) * ((level - previous[axis]) / (current[axis] - previous[axis])));
                if (inside) result.Add(current);
                previous = current; previousInside = inside;
            }
            return result;
        }

        internal sealed class SurfaceDomain
        {
            internal RemeshNative.IndexedMesh Mesh;
            internal int[] SourceFaces;
            internal Vector3 Normal;
            internal float ContinuousErrorBound;
        }

        // Reconstruct missing box surfaces from proven source domains, never a rectangle
        // or a source-triangle fallback. Shared/protected domains remain with the primary.
        internal static List<SurfaceDomain> SurfaceDomains(Vector3[] points, int[] faceIds,
            RemeshNative.IndexedMesh box, HashSet<int> represented, float limit,
            StructureProxySettings settings, CancellationToken token)
        {
            var result = new List<SurfaceDomain>();
            if (points == null || faceIds == null || points.Length != faceIds.Length * 3 || limit <= 0) return result;
            var boxBounds = BoundsOf(box.positions);
            boxBounds.Expand(Mathf.Max(1e-6f, boxBounds.size.magnitude * 1e-5f) * 2);
            var seen = new List<Vector3>();
            for (int f = 0; f < box.indices.Length; f += 3)
            {
                token.ThrowIfCancellationRequested();
                var origin = box.positions[box.indices[f]];
                var normal = Vector3.Cross(box.positions[box.indices[f + 1]] - origin,
                    box.positions[box.indices[f + 2]] - origin).normalized;
                if (normal.sqrMagnitude < .5f || seen.Exists(n => Vector3.Dot(n, normal) > .9999f)) continue;
                seen.Add(normal);
                var projected = new List<StructureProxyBuilder.Face>(); var displacement = new Dictionary<int, float>();
                var representedTriangles = new List<StructureProxyBuilder.Face>();
                for (int i = 0; i < faceIds.Length; i++)
                {
                    var a = points[i * 3]; var b = points[i * 3 + 1]; var c = points[i * 3 + 2];
                    var cross = Vector3.Cross(b - a, c - a);
                    if (cross.sqrMagnitude < 1e-16f || Vector3.Dot(cross.normalized, normal) < .95f) continue;
                    float da = Vector3.Dot(a - origin, normal), db = Vector3.Dot(b - origin, normal), dc = Vector3.Dot(c - origin, normal);
                    float error = Mathf.Max(Mathf.Abs(da), Mathf.Max(Mathf.Abs(db), Mathf.Abs(dc)));
                    if (error > limit) continue;
                    a -= normal * da; b -= normal * db; c -= normal * dc;
                    if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) <= 1e-12f) continue;
                    var projectedFace = new StructureProxyBuilder.Face { A = a, B = b, C = c, Normal = normal, SourceIndex = faceIds[i] };
                    if (represented.Contains(faceIds[i])) { representedTriangles.Add(projectedFace); continue; }
                    if (!boxBounds.Contains(a) || !boxBounds.Contains(b) || !boxBounds.Contains(c)) continue;
                    projected.Add(projectedFace);
                    displacement[faceIds[i]] = error;
                }
                if (projected.Count < 2) continue;
                foreach (var domain in ConnectedSurfaceDomains(projected, normal, token))
                {
                    var output = new StructureProxyGridMesher.Output();
                    var domainSettings = new StructureProxySettings { ExtrusionDepth = 0,
                        PlaneDistanceTolerance = limit, ContourTolerance = limit, MaxPlaneComparisons = settings.MaxPlaneComparisons };
                    if (!StructureProxyExactDomain.TryEmit(domain, domainSettings, output, token, out int corners) &&
                        !StructureProxySimpleDomain.TryEmit(domain, domainSettings, output, token, out corners)) continue;
                    // A newly reconstructed minimal quadrilateral is useful even when its
                    // source already used two triangles. This is not a source-triangle copy
                    // fallback: arbitrary triangles and unsimplified decorative contours reject.
                    bool minimalQuad = corners == 4 && output.Indices.Count == 6 && domain.Faces.Count >= 2;
                    if (output.Indices.Count == 0 || output.Indices.Count / 3 >= domain.Faces.Count && !minimalQuad) continue;
                    // Removing represented triangles must not allow a new domain to cover
                    // their projected footprint. Boundary-only contact is allowed; positive
                    // projected area overlap rejects even when the surfaces differ in depth.
                    if (OverlapsRepresentedProjection(output, representedTriangles, normal, token)) continue;
                    float error = 0; var ids = new List<int>();
                    foreach (var face in domain.Faces) { ids.Add(face.SourceIndex); error = Mathf.Max(error, displacement[face.SourceIndex]); }
                    ids.Sort();
                    // Domain validators establish equal projected coverage. At each projected
                    // point the original triangle height is a convex combination of its vertex
                    // heights: max vertex displacement therefore bounds both full surfaces.
                    result.Add(new SurfaceDomain { Mesh = new RemeshNative.IndexedMesh {
                        positions = output.Positions.ToArray(), indices = output.Indices.ToArray() },
                        SourceFaces = ids.ToArray(), Normal = normal, ContinuousErrorBound = error });
                }
            }
            return result;
        }

        static bool OverlapsRepresentedProjection(StructureProxyGridMesher.Output output,
            List<StructureProxyBuilder.Face> represented, Vector3 normal, CancellationToken token)
        {
            for (int f = 0; f < output.Indices.Count; f += 3)
            {
                token.ThrowIfCancellationRequested();
                var triangle = new[] { output.Positions[output.Indices[f]], output.Positions[output.Indices[f + 1]], output.Positions[output.Indices[f + 2]] };
                foreach (var face in represented)
                {
                    var other = new[] { face.A, face.B, face.C };
                    if (!SeparatedProjection(triangle, other, normal) && !SeparatedProjection(other, triangle, normal)) return true;
                }
            }
            return false;
        }

        static bool SeparatedProjection(Vector3[] a, Vector3[] b, Vector3 normal)
        {
            for (int i = 0; i < 3; i++)
            {
                var axis = Vector3.Cross(normal, a[(i + 1) % 3] - a[i]);
                if (axis.sqrMagnitude == 0) continue;
                double amin = double.PositiveInfinity, amax = double.NegativeInfinity;
                double bmin = double.PositiveInfinity, bmax = double.NegativeInfinity;
                for (int j = 0; j < 3; j++)
                {
                    double ap = (double)axis.x * (a[j].x - a[0].x) + (double)axis.y * (a[j].y - a[0].y) + (double)axis.z * (a[j].z - a[0].z);
                    double bp = (double)axis.x * (b[j].x - a[0].x) + (double)axis.y * (b[j].y - a[0].y) + (double)axis.z * (b[j].z - a[0].z);
                    amin = Math.Min(amin, ap); amax = Math.Max(amax, ap); bmin = Math.Min(bmin, bp); bmax = Math.Max(bmax, bp);
                }
                if (Math.Min(amax, bmax) <= Math.Max(amin, bmin)) return true;
            }
            return false;
        }

        static List<StructureProxyBuilder.Patch> ConnectedSurfaceDomains(List<StructureProxyBuilder.Face> faces,
            Vector3 normal, CancellationToken token)
        {
            var vertices = new Dictionary<Vector3, int>(); var edges = new Dictionary<(int, int), int>();
            var parent = new int[faces.Count]; for (int i = 0; i < parent.Length; i++) parent[i] = i;
            for (int i = 0; i < faces.Count; i++)
            {
                token.ThrowIfCancellationRequested(); var face = faces[i]; var points = new[] { face.A, face.B, face.C }; var ids = new int[3];
                for (int c = 0; c < 3; c++)
                {
                    if (!vertices.TryGetValue(points[c], out int id)) { id = vertices.Count; vertices.Add(points[c], id); }
                    ids[c] = id;
                }
                for (int c = 0; c < 3; c++)
                {
                    var edge = (Math.Min(ids[c], ids[(c + 1) % 3]), Math.Max(ids[c], ids[(c + 1) % 3]));
                    if (edges.TryGetValue(edge, out int other))
                    {
                        int left = i, right = other;
                        while (parent[left] != left) left = parent[left];
                        while (parent[right] != right) right = parent[right];
                        parent[left] = right;
                    }
                    else edges.Add(edge, i);
                }
            }
            var groups = new Dictionary<int, StructureProxyBuilder.Patch>();
            for (int i = 0; i < faces.Count; i++)
            {
                int root = i; while (parent[root] != root) root = parent[root];
                if (!groups.TryGetValue(root, out var patch))
                { patch = new StructureProxyBuilder.Patch { Normal = normal }; patch.Report.Id = "measured-open-domain"; groups.Add(root, patch); }
                patch.Faces.Add(faces[i]);
            }
            return new List<StructureProxyBuilder.Patch>(groups.Values);
        }

        static Bounds BoundsOf(Vector3[] points)
        {
            var bounds = new Bounds(points[0], Vector3.zero); foreach (var p in points) bounds.Encapsulate(p); return bounds;
        }
    }
}
