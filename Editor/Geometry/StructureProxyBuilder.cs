using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Experimental array-only reconstruction. It clusters geometric planes, samples their
    /// occupied domains, and builds new conforming rectangle/contour topology. No source naming,
    /// AssetDatabase, physics scene, Unity Mesh allocation, global hull, or source-triangle fallback.
    /// Features narrower than a cell can alias. Reports and independent silhouette QA are required.</summary>
    internal static class StructureProxyBuilder
    {
        internal const int Revision = 5;
        internal sealed class Face
        {
            internal Vector3 A, B, C, Normal;
            internal float Area, Distance;
            internal int SourceIndex;
        }

        internal sealed class Patch
        {
            internal Vector3 Normal, U, V;
            internal float Distance;
            internal readonly List<Face> Faces = new List<Face>();
            internal readonly StructureProxyPatchReport Report = new StructureProxyPatchReport();
        }

        internal static StructureProxyResult Build(Vector3[] positions, int[] indices,
            StructureProxySettings settings, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            Validate(positions, indices, settings);
            int omitted;
            var faces = ReadFaces(positions, indices, settings, token, out omitted);
            var patches = GroupPlanes(faces, settings, token);
            TriangleBvh bvh = settings.SampleVisibility || settings.CullOccludedPatches
                ? new TriangleBvh(positions, indices) : null;
            var output = new StructureProxyGridMesher.Output();
            var reports = new List<StructureProxyPatchReport>();
            long totalCells = 0;
            int filled = 0;
            float rayLength = Extent(positions) * 2 + settings.CellSize;
            foreach (var patch in patches)
            {
                token.ThrowIfCancellationRequested();
                InspectVisibility(patch, bvh, settings, rayLength, token);
                var report = patch.Report;
                if (report.CulledByVisibilitySamples)
                {
                    omitted += patch.Faces.Count;
                    reports.Add(report);
                    continue;
                }
                foreach (var domain in StructureProxyGridMesher.PartitionEmptyBands(patch, settings, token))
                {
                    var grid = StructureProxyGridMesher.Rasterize(domain, settings, ref totalCells, token);
                    grid.ApplyPolicy(domain, settings, token);
                    int before = output.Indices.Count;
                    EmitWithContourFallback(grid, domain, settings, output, token);
                    report.OutputTriangles += (output.Indices.Count - before) / 3;
                    report.OccupiedCells += grid.OccupiedCount;
                    report.FilledHoles += grid.FilledHoles;
                    report.RemovedComponents += grid.RemovedComponents;
                    report.OriginalBoundaryVertices += grid.OriginalBoundaryVertices;
                    report.SimplifiedBoundaryVertices += grid.SimplifiedBoundaryVertices;
                    filled += grid.FilledHoles;
                }
                if (report.OutputTriangles == 0) omitted += patch.Faces.Count;
                reports.Add(report);
            }
            token.ThrowIfCancellationRequested();
            return new StructureProxyResult
            {
                Positions = output.Positions.ToArray(), Indices = output.Indices.ToArray(),
                TrianglePatchIds = output.PatchIds.ToArray(), Patches = reports.ToArray(),
                SourceTriangles = indices.Length / 3, OmittedTriangles = omitted, FilledHoles = filled,
                BudgetExceeded = output.Indices.Count / 3 > settings.MaxTriangleCount
            };
        }

        // A simplified contour that crosses itself refuses only its own plane: retry that
        // plane at half the contour tolerance, then exact raster edges, instead of failing
        // the whole proxy. Emit adds nothing to the output when it throws.
        static void EmitWithContourFallback(StructureProxyGridMesher grid, Patch domain,
            StructureProxySettings settings, StructureProxyGridMesher.Output output, CancellationToken token)
        {
            var attempt = settings;
            while (true)
            {
                try { grid.Emit(domain, attempt, output, token); return; }
                catch (InvalidOperationException error) when (attempt.ContourTolerance > 0 &&
                    error.Message.Contains("contours intersect"))
                {
                    attempt = attempt.Clone();
                    attempt.ContourTolerance = attempt.ContourTolerance > settings.CellSize * .25f ? attempt.ContourTolerance * .5f : 0;
                }
            }
        }

        internal static void ValidateSettings(StructureProxySettings settings) =>
            Validate(Array.Empty<Vector3>(), Array.Empty<int>(), settings);

        static void Validate(Vector3[] p, int[] ix, StructureProxySettings s)
        {
            if (p == null || ix == null || s == null) throw new ArgumentNullException("Reconstruction input");
            if (ix.Length % 3 != 0) throw new ArgumentException("Triangle indices must be a multiple of three.");
            if (!Finite(s.CellSize) || s.CellSize <= 0 || !Finite(s.PlaneDistanceTolerance) || s.PlaneDistanceTolerance < 0 ||
                !Finite(s.ContourTolerance) || s.ContourTolerance < 0 ||
                !Finite(s.PlaneAngleDegrees) || s.PlaneAngleDegrees < 0 || s.PlaneAngleDegrees >= 90 ||
                !Finite(s.MinimumComponentArea) || s.MinimumComponentArea < 0 ||
                !Finite(s.MaximumHoleArea) || s.MaximumHoleArea < 0 ||
                !Finite(s.MaximumHoleDiameter) || s.MaximumHoleDiameter < 0 ||
                !Finite(s.ExtrusionDepth) || s.ExtrusionDepth < 0 ||
                !Finite(s.MaximumThicknessProbe) || s.MaximumThicknessProbe < 0 ||
                !Finite(s.MaximumGapWidth) || s.MaximumGapWidth < 0 ||
                !Finite(s.MinimumFeatureWidth) || s.MinimumFeatureWidth < 0 ||
                s.MaxGridCells < 1 || s.MaxTotalGridCells < 1 || s.MaxTriangleCount < 1 || s.MaxPlaneComparisons < 1)
                throw new ArgumentException("Invalid structure proxy tolerances or resource limits.");
            foreach (var v in p) if (!Finite(v.x) || !Finite(v.y) || !Finite(v.z))
                throw new ArgumentException("Non-finite source position.");
            foreach (int index in ix) if (index < 0 || index >= p.Length)
                throw new ArgumentException("Source triangle index is out of range.");
            if (s.Regions == null) throw new ArgumentException("Regions must not be null.");
            foreach (var region in s.Regions)
            {
                var c = region.Bounds.center; var e = region.Bounds.extents;
                if (!Finite(c.x) || !Finite(c.y) || !Finite(c.z) || !Finite(e.x) || !Finite(e.y) || !Finite(e.z) || e.x < 0 || e.y < 0 || e.z < 0)
                    throw new ArgumentException("Invalid reconstruction region bounds.");
            }
        }

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static List<Face> ReadFaces(Vector3[] p, int[] ix, StructureProxySettings s,
            CancellationToken token, out int omitted)
        {
            var faces = new List<Face>(); omitted = 0;
            for (int i = 0; i < ix.Length; i += 3)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                var a = p[ix[i]]; var b = p[ix[i + 1]]; var c = p[ix[i + 2]];
                var cross = Vector3.Cross(b - a, c - a); float area = cross.magnitude * .5f;
                if (!Finite(area)) throw new ArgumentException("Source triangle scale exceeds finite geometry arithmetic.");
                bool excluded = area <= 1e-10f;
                foreach (var region in s.Regions)
                    if (region.ExcludeGeometry && region.Bounds.Contains(a) && region.Bounds.Contains(b) && region.Bounds.Contains(c)) excluded = true;
                if (excluded) { ++omitted; continue; }
                var normal = cross.normalized;
                faces.Add(new Face { A = a, B = b, C = c, Normal = normal,
                    Area = area, Distance = Vector3.Dot(normal, a), SourceIndex = i / 3 });
            }
            faces.Sort((a, b) => { int area = b.Area.CompareTo(a.Area); return area != 0 ? area : a.SourceIndex.CompareTo(b.SourceIndex); });
            return faces;
        }

        internal static List<Patch> GroupPlanes(List<Face> faces, StructureProxySettings s, CancellationToken token)
        {
            var patches = new List<Patch>(); int trials = 0;
            float cosine = Mathf.Cos(s.PlaneAngleDegrees * Mathf.Deg2Rad);
            if (faces.Count == 0) return patches;
            // Anchor distance coordinates to the input, not world zero. For an accepted pair,
            // |dFace-dPatch| <= tolerance + |nFace-nPatch| * |A-anchor|.
            // The chord bound also bounds each normal coordinate independently. Padding covers
            // float dot-product/normalization rounding; exact acceptance below remains unchanged.
            Vector3 anchor = faces[0].A;
            double radius = 0, coordinateScale = 1, maxNormalSquared = 1;
            foreach (var f in faces)
            {
                token.ThrowIfCancellationRequested();
                maxNormalSquared = Math.Max(maxNormalSquared, (double)f.Normal.x * f.Normal.x +
                    (double)f.Normal.y * f.Normal.y + (double)f.Normal.z * f.Normal.z);
                foreach (var v in new[] { f.A, f.B, f.C })
                {
                    radius = Math.Max(radius, (v - anchor).magnitude);
                    coordinateScale = Math.Max(coordinateScale, Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z))));
                }
            }
            // Float-normalized vectors need not have exactly unit length. Include their measured
            // lengths and dot-product roundoff, especially when the requested angle is zero.
            double normalRadius = Math.Sqrt(Math.Max(0, 2.0 * (maxNormalSquared - cosine)) +
                8 * 1.1920928955078125e-7 * maxNormalSquared);
            double distanceRadius = s.PlaneDistanceTolerance + normalRadius * radius + coordinateScale * 1e-5;
            var bins = new Dictionary<(int, int, int, long), List<int>>();
            var candidates = new List<int>();
            foreach (var face in faces)
            {
                token.ThrowIfCancellationRequested(); Patch selected = null;
                candidates.Clear();
                double distance = CenteredDistance(face.Normal, face.Distance, anchor);
                int xmin = NormalBin(face.Normal.x - normalRadius, normalRadius), xmax = NormalBin(face.Normal.x + normalRadius, normalRadius);
                int ymin = NormalBin(face.Normal.y - normalRadius, normalRadius), ymax = NormalBin(face.Normal.y + normalRadius, normalRadius);
                int zmin = NormalBin(face.Normal.z - normalRadius, normalRadius), zmax = NormalBin(face.Normal.z + normalRadius, normalRadius);
                long dmin = DistanceBin(distance - distanceRadius, distanceRadius), dmax = DistanceBin(distance + distanceRadius, distanceRadius);
                for (int x = xmin; x <= xmax; ++x)
                for (int y = ymin; y <= ymax; ++y)
                for (int z = zmin; z <= zmax; ++z)
                for (long d = dmin; d <= dmax; ++d)
                    if (bins.TryGetValue((x, y, z, d), out var bucket)) candidates.AddRange(bucket);
                // Identical selection to the old linear scan, independent of dictionary order.
                candidates.Sort();
                foreach (int candidate in candidates)
                {
                    var patch = patches[candidate];
                    if (++trials > s.MaxPlaneComparisons) throw new InvalidOperationException("Plane grouping comparison limit exceeded; no partial candidate published.");
                    if ((trials & 1023) == 0) token.ThrowIfCancellationRequested();
                    if (Vector3.Dot(face.Normal, patch.Normal) < cosine ||
                        Mathf.Abs(Vector3.Dot(face.A, patch.Normal) - patch.Distance) > s.PlaneDistanceTolerance ||
                        Mathf.Abs(Vector3.Dot(face.B, patch.Normal) - patch.Distance) > s.PlaneDistanceTolerance ||
                        Mathf.Abs(Vector3.Dot(face.C, patch.Normal) - patch.Distance) > s.PlaneDistanceTolerance) continue;
                    selected = patch; break;
                }
                if (selected == null)
                {
                    var u = Vector3.Cross(Mathf.Abs(face.Normal.y) < .9f ? Vector3.up : Vector3.right, face.Normal).normalized;
                    selected = new Patch { Normal = face.Normal, Distance = face.Distance, U = u, V = Vector3.Cross(face.Normal, u) };
                    selected.Report.Id = string.Format(CultureInfo.InvariantCulture, "plane:{0:R},{1:R},{2:R}:{3:R}", face.Normal.x, face.Normal.y, face.Normal.z, face.Distance);
                    selected.Report.Normal = face.Normal; selected.Report.PlaneDistance = face.Distance;
                    selected.Report.GeometryKind = s.ExtrusionDepth > 0 ? "ExplicitDepthPlanarVolume" : "PlanarSurface";
                    var key = (NormalBin(face.Normal.x, normalRadius), NormalBin(face.Normal.y, normalRadius),
                        NormalBin(face.Normal.z, normalRadius), DistanceBin(distance, distanceRadius));
                    if (!bins.TryGetValue(key, out var bucket)) bins.Add(key, bucket = new List<int>());
                    bucket.Add(patches.Count);
                    patches.Add(selected);
                }
                selected.Faces.Add(face); selected.Report.SourceArea += face.Area; ++selected.Report.SourceTriangles;
            }
            return patches;
        }

        static double CenteredDistance(Vector3 n, float distance, Vector3 anchor) =>
            distance - ((double)n.x * anchor.x + (double)n.y * anchor.y + (double)n.z * anchor.z);
        static int NormalBin(double value, double width) => (int)Math.Floor(value / width);
        static long DistanceBin(double value, double width) => (long)Math.Floor(value / width);

        static float Extent(Vector3[] points)
        {
            if (points.Length == 0) return 0;
            var min = points[0]; var max = min;
            foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            return (max - min).magnitude;
        }

        static void InspectVisibility(Patch patch, TriangleBvh bvh, StructureProxySettings s,
            float rayLength, CancellationToken token)
        {
            if (bvh == null) return;
            var report = patch.Report; var thickness = new List<float>();
            int samples = Math.Min(16, patch.Faces.Count); float epsilon = Mathf.Max(1e-5f, s.CellSize * .001f);
            bool protectedPatch = false;
            for (int i = 0; i < samples; ++i)
            {
                token.ThrowIfCancellationRequested(); var f = patch.Faces[i]; var p = (f.A + f.B + f.C) / 3;
                ++report.VisibilitySamples;
                if (bvh.Raycast(p + patch.Normal * epsilon, patch.Normal, rayLength).triangleIndex < 0) ++report.ExteriorSamples;
                var hit = bvh.Raycast(p - patch.Normal * epsilon, -patch.Normal, s.MaximumThicknessProbe);
                if (hit.triangleIndex >= 0 && hit.triangleIndex != f.SourceIndex) thickness.Add(hit.t + epsilon);
            }
            foreach (var f in patch.Faces)
            {
                token.ThrowIfCancellationRequested();
                var min = Vector3.Min(f.A, Vector3.Min(f.B, f.C));
                var max = Vector3.Max(f.A, Vector3.Max(f.B, f.C));
                var faceBounds = new Bounds((min + max) * .5f, max - min);
                foreach (var region in s.Regions)
                    if ((region.ProtectOpenings || region.ProtectBoundary) && region.Bounds.Intersects(faceBounds)) protectedPatch = true;
            }
            thickness.Sort(); report.ThicknessSamples = thickness.Count;
            report.EstimatedThickness = thickness.Count > 0 ? thickness[thickness.Count / 2] : 0;
            // Opt-in heuristic, explicitly not proof of full projected coverage or uniform thickness.
            report.CulledByVisibilitySamples = s.CullOccludedPatches && !protectedPatch && report.VisibilitySamples > 0 && report.ExteriorSamples == 0;
        }
    }
}
