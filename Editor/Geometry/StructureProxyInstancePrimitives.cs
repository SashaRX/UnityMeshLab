using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class StructureProxyInstancePrimitiveResult
    {
        internal readonly List<StructureProxyInstancePrimitiveCandidate> Candidates = new List<StructureProxyInstancePrimitiveCandidate>();
        internal int TemplatesBuilt, TemplateReuses, RejectedOwners, ProtectedOwners;
        internal readonly List<string> OwnerDiagnostics = new List<string>();
    }

    internal sealed class StructureProxyInstancePrimitiveCandidate
    {
        internal int OwnerId;
        internal StructureProxyInstancePrimitiveCandidate[] MeasuredParts;
        internal Matrix4x4 MeasuredLocalToCapture;
        internal int MeasuredUpAxis = -1, MeasuredDepthAxis = -1, MeasuredDepthSign;
        internal bool IsMeasuredSlab;
        internal bool HasMeasuredProfile;
        internal bool IsSourceBackedPanel;
        internal float MeasuredLocalErrorLimit, ContinuousSurfaceErrorUpperBound;
        // Zero is a valid bound for a proven flat domain; unpopulated/mixed bounds
        // are distinguished explicitly instead of being reported as exact geometry.
        internal bool HasContinuousSurfaceErrorBound;
        internal Vector3[] Positions, Normals;
        internal int[] Indices, SourceTriangleIds, InputTriangleIndices;
        internal int[][] TriangleInputTriangleIndices;
        internal string Kind, TemplateIdentity, StructuralRole;
        internal float RelativeSurfaceError, RelativeAreaError, SampledCaptureSurfaceErrorUpperBound;
    }

    /// <summary>Detached, conservative evidence only. Never decides exterior visibility or publishes
    /// geometry. Fitting is cached in owner-local space; visibility and replacement stay per instance.
    /// Surface errors are sampled bounds, not a mathematical Hausdorff guarantee.</summary>
    internal static class StructureProxyInstancePrimitives
    {
        internal const int Revision = 8;
        const float SurfaceFraction = .002f, AreaFraction = .02f;
        const int MaximumOwnerTriangles = 10000, FaceSampleSteps = 12;
        sealed class Template
        {
            internal Vector3[] Evidence;
            internal int[] LocalIds, SourceFaces;
            internal RemeshNative.IndexedMesh Mesh;
            internal Template[] Parts;
            internal int MeasuredUpAxis = -1, MeasuredDepthAxis = -1, MeasuredDepthSign;
            internal bool IsMeasuredSlab;
            internal float SurfaceError, AreaError, AbsoluteSurfaceError, MeasuredLocalErrorLimit;
            internal string Kind, Diagnostic;
        }

        internal static StructureProxyInstancePrimitiveResult Build(StructureProxyInput input,
            StructureProxySettings settings, CancellationToken token = default)
        {
            if (input == null || settings == null) throw new ArgumentNullException(nameof(input));
            token.ThrowIfCancellationRequested();
            var result = new StructureProxyInstancePrimitiveResult();
            if (input.Owners == null || input.FaceOwners == null || input.Positions == null || input.Indices == null)
                return result;
            var groups = new SortedDictionary<int, List<int>>();
            for (int f = 0; f < input.Indices.Length / 3; f++)
            {
                if (f >= input.FaceOwners.Length) break;
                int owner = input.FaceOwners[f];
                if (owner < 0 || owner >= input.Owners.Length) continue;
                if (!groups.TryGetValue(owner, out var list)) groups.Add(owner, list = new List<int>());
                list.Add(f);
            }
            var cache = new Dictionary<string, List<Template>>();
            foreach (var pair in groups)
            {
                token.ThrowIfCancellationRequested();
                var owner = input.Owners[pair.Key];
                float determinant = owner.LocalToCapture.determinant;
                if (!Finite(determinant) || Mathf.Abs(determinant) < 1e-12f || pair.Value.Count > MaximumOwnerTriangles)
                { result.OwnerDiagnostics.Add("Owner " + pair.Key + ": invalid/singular transform or owner triangle resource limit"); result.RejectedOwners++; continue; }
                var local = ReadLocal(input, pair.Value, owner.LocalToCapture.inverse);
                if (local != null && Protected(input, pair.Value, settings.Regions)) {
                    result.ProtectedOwners++; result.RejectedOwners++;
                    result.OwnerDiagnostics.Add("Owner " + pair.Key + ": rejected: protected/excluded source bounds");
                    continue;
                }
                if (local == null)
                { result.OwnerDiagnostics.Add("Owner " + pair.Key + ": invalid local geometry"); result.RejectedOwners++; continue; }
                if (settings.Persistent != null && settings.Persistent.SupplementInstancePrimitives && pair.Value.Count == 2) {
                    if (StructureProxyThinPanel.TryBuild(input, pair.Key, pair.Value, settings, token, out var panel, out string panelReason))
                        result.Candidates.Add(panel);
                    else result.RejectedOwners++;
                    result.OwnerDiagnostics.Add("Owner " + pair.Key + ": planar panel " + panelReason);
                    continue;
                }
                int[] ids = LocalIds(input, pair.Value);
                string key = owner.GeometrySignature;
                Template template = null;
                if (ids != null && !string.IsNullOrEmpty(key) && cache.TryGetValue(key, out var bucket))
                    foreach (var cached in bucket)
                        if (Matches(cached, local, ids)) { template = cached; result.TemplateReuses++; break; }
                if (template == null)
                {
                    template = Fit(local, ids, token);
                    result.TemplatesBuilt++;
                    if (ids != null && !string.IsNullOrEmpty(key))
                    {
                        if (!cache.TryGetValue(key, out var entries)) cache.Add(key, entries = new List<Template>());
                        entries.Add(template);
                    }
                }
                result.OwnerDiagnostics.Add("Owner " + pair.Key + ": " + template.Diagnostic);
                if (template.Mesh == null) { result.RejectedOwners++; continue; }
                result.Candidates.Add(Instance(input, pair.Key, pair.Value, template, key));
            }
            return result;
        }

        static Vector3[] ReadLocal(StructureProxyInput input, List<int> faces, Matrix4x4 inverse)
        {
            var points = new Vector3[faces.Count * 3];
            for (int i = 0; i < points.Length; i++)
            {
                int index = input.Indices[faces[i / 3] * 3 + i % 3];
                if (index < 0 || index >= input.Positions.Length) return null;
                var p = inverse.MultiplyPoint3x4(input.Positions[index]);
                if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z)) return null;
                points[i] = p;
            }
            return points;
        }

        static bool Protected(StructureProxyInput input, List<int> faces, StructureProxyRegion[] regions)
        {
            if (regions == null || regions.Length == 0) return false;
            var bounds = new Bounds(input.Positions[input.Indices[faces[0] * 3]], Vector3.zero);
            foreach (int f in faces) for (int c = 0; c < 3; c++) bounds.Encapsulate(input.Positions[input.Indices[f * 3 + c]]);
            foreach (var region in regions)
                if ((region.ProtectBoundary || region.ProtectOpenings || region.ExcludeGeometry) && bounds.Intersects(region.Bounds)) return true;
            return false;
        }

        static int[] LocalIds(StructureProxyInput input, List<int> faces)
        {
            if (input.FaceLocalTriangleIds == null || input.FaceLocalTriangleIds.Length != input.Indices.Length / 3) return null;
            var ids = new int[faces.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = input.FaceLocalTriangleIds[faces[i]];
            return ids;
        }

        static bool Matches(Template template, Vector3[] points, int[] ids)
        {
            if (template.Evidence.Length != points.Length || template.LocalIds.Length != ids.Length) return false;
            var bounds = BoundsOf(points);
            float tolerance = Mathf.Max(1e-6f, bounds.size.magnitude * .00001f);
            for (int i = 0; i < ids.Length; i++) if (ids[i] != template.LocalIds[i]) return false;
            // Capture reverses corners under a mirrored transform. Local triangle identity is
            // unchanged; compare the three points bijectively rather than their winding order.
            for (int f = 0; f < points.Length; f += 3)
            {
                int used = 0;
                for (int corner = 0; corner < 3; corner++)
                {
                    int match = -1;
                    for (int other = 0; other < 3; other++)
                        if ((used & (1 << other)) == 0 && (points[f + corner] - template.Evidence[f + other]).sqrMagnitude <= tolerance * tolerance)
                        { match = other; break; }
                    if (match < 0) return false;
                    used |= 1 << match;
                }
            }
            return true;
        }

        static Template Fit(Vector3[] points, int[] ids, CancellationToken token)
        {
            var template = new Template { Evidence = points, LocalIds = ids };
            var bounds = BoundsOf(points);
            var size = bounds.size;
            float diagonal = size.magnitude, minimum = Mathf.Min(size.x, Mathf.Min(size.y, size.z));
            template.Diagnostic = "local extent=" + size.ToString("G6") + "; measured minimum=" + minimum.ToString("G6");
            if (minimum <= diagonal * .00001f || diagonal <= 1e-6f)
            { template.Diagnostic += "; rejected zero/near-zero thickness"; return template; }
            var indices = new int[points.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            var source = new RemeshNative.IndexedMesh { positions = points, indices = indices };
            var bvh = new TriangleBvh(points, indices);
            float tolerance = Mathf.Min(diagonal * SurfaceFraction, minimum * .05f);
            float area = Area(source);
            template.Diagnostic += "; source area=" + area.ToString("G6") + "; tolerance=" + tolerance.ToString("G6");
            // Try every local axis: upright supports, slabs and rotated authored modules all qualify.
            for (int axis = 0; axis < 3; axis++)
            {
                token.ThrowIfCancellationRequested();
                var profile = Hull(points, axis);
                if (profile.Count < 3 || profile.Count > 32)
                { template.Diagnostic += "; axis " + axis + " rejected profile corners=" + profile.Count; continue; }
                var mesh = CollisionShapeFitter.Extrude(profile, bounds.min[axis], bounds.max[axis]);
                for (int i = 0; i < mesh.positions.Length; i++)
                {
                    var p = mesh.positions[i]; var q = Vector3.zero;
                    q[(axis + 1) % 3] = p.x; q[(axis + 2) % 3] = p.y; q[axis] = p.z;
                    mesh.positions[i] = q;
                }
                float areaError = Mathf.Abs(Area(mesh) - area) / Mathf.Max(area, 1e-12f);
                template.Diagnostic += "; axis " + axis + " areaError=" + areaError.ToString("G6");
                if (areaError > AreaFraction) continue;
                float error = CollisionElementPreprocessor.MaxSurfaceDistance(source, mesh);
                template.Diagnostic += "; sampledError=" + error.ToString("G6");
                if (error > tolerance) continue;
                error = Mathf.Max(error, DenseError(mesh, bvh, token));
                template.Diagnostic += "; sampledError=" + error.ToString("G6");
                if (error > tolerance) continue;
                if (template.Mesh != null && mesh.indices.Length >= template.Mesh.indices.Length) continue;
                template.Mesh = mesh;
                template.AbsoluteSurfaceError = error;
                template.SurfaceError = error / diagonal;
                template.AreaError = areaError;
                template.Diagnostic += "; accepted axis=" + axis;
                template.Kind = profile.Count == 4 ? "MeasuredPrism4" : "MeasuredConvexPrism";
            }
            if (template.Mesh == null && minimum > diagonal * .03f)
                FitStructuralParts(template, points, diagonal, token);
            if (template.Mesh == null && minimum > diagonal * .03f)
                FitPlanarTemplate(template, source, diagonal, minimum, token);
            return template;
        }

        static void FitStructuralParts(Template template, Vector3[] points, float diagonal, CancellationToken token)
        {
            var parts = StructureProxyInstancePrimitivesParts.Build(points, token);
            if (parts == null || parts.Mesh.indices.Length >= points.Length || parts.SourceFaces.Length == 0) return;
            // This is a partial-owner hypothesis. Never attribute the excluded rear layer or
            // bake-only detail to the retained supports/slab, including on cached instances.
            template.Mesh = parts.Mesh;
            template.SourceFaces = parts.SourceFaces;
            if (parts.PartMeshes != null && parts.PartSourceFaces != null) {
                template.Parts = new Template[parts.PartMeshes.Length];
                for (int i = 0; i < template.Parts.Length; i++) template.Parts[i] = new Template {
                    Mesh = parts.PartMeshes[i], SourceFaces = parts.PartSourceFaces[i], Kind = "MeasuredStructuralParts",
                    MeasuredUpAxis = parts.UpAxis, MeasuredDepthAxis = parts.DepthAxis, MeasuredDepthSign = parts.DepthSign,
                    IsMeasuredSlab = i == template.Parts.Length - 1,
                    MeasuredLocalErrorLimit = parts.ErrorLimit,
                    AbsoluteSurfaceError = parts.SampledError, SurfaceError = parts.SampledError / diagonal };
            }
            template.Kind = "MeasuredStructuralParts";
            template.AbsoluteSurfaceError = parts.SampledError;
            template.SurfaceError = parts.SampledError / diagonal;
            var retained = new int[parts.SourceFaces.Length * 3];
            for (int i = 0; i < parts.SourceFaces.Length; i++)
                for (int corner = 0; corner < 3; corner++) retained[i * 3 + corner] = parts.SourceFaces[i] * 3 + corner;
            float area = Area(new RemeshNative.IndexedMesh { positions = points, indices = retained });
            template.AreaError = Mathf.Abs(Area(parts.Mesh) - area) / Mathf.Max(area, 1e-12f);
            template.Diagnostic += "; " + parts.Diagnostic;
        }

        static void FitPlanarTemplate(Template template, RemeshNative.IndexedMesh source, float diagonal,
            float minimum, CancellationToken token)
        {
            // Composite owners such as a portico are not convex. Reconstruct their separate measured
            // planes, keeping ALL openings and disconnected domains. Never hull the whole owner.
            float reach = Mathf.Min(diagonal * .015f, minimum * .08f);
            var policy = new StructureProxySettings { CellSize = reach * .25f, ContourTolerance = reach * .25f,
                PlaneDistanceTolerance = reach * .15f, PlaneAngleDegrees = 2, MinimumComponentArea = reach * reach,
                FillSmallHoles = false, SampleVisibility = false, CullOccludedPatches = false,
                MaxTriangleCount = 5000, MaxTotalGridCells = 2000000, MaxGridCells = 1000000 };
            StructureProxyResult rebuilt;
            try { rebuilt = StructureProxyBuilder.Build(source.positions, source.indices, policy, token); }
            catch (InvalidOperationException error)
            { template.Diagnostic += "; planar reconstruction rejected: " + error.Message; return; }
            if (rebuilt.Indices.Length == 0 || rebuilt.Indices.Length >= source.indices.Length)
            { template.Diagnostic += "; planar reconstruction not simpler"; return; }
            var mesh = new RemeshNative.IndexedMesh { positions = rebuilt.Positions, indices = rebuilt.Indices };
            float errorBound = CollisionElementPreprocessor.MaxSurfaceDistance(source, mesh);
            errorBound = Mathf.Max(errorBound, DenseError(mesh, new TriangleBvh(source.positions, source.indices), token));
            template.Diagnostic += "; planar sampledError=" + errorBound.ToString("G6") + "; planar limit=" + reach.ToString("G6") +
                "; planar triangles=" + rebuilt.TriangleCount;
            if (errorBound > reach) return;
            template.Mesh = mesh; template.Kind = "OwnerPlanarTemplate";
            template.AbsoluteSurfaceError = errorBound; template.SurfaceError = errorBound / diagonal;
            template.AreaError = Mathf.Abs(Area(mesh) - Area(source)) / Mathf.Max(Area(source), 1e-12f);
            template.Diagnostic += "; accepted separate planar domains, no hole filling";
        }

        static float DenseError(RemeshNative.IndexedMesh mesh, TriangleBvh target, CancellationToken token)
        {
            float squared = 0;
            for (int f = 0; f < mesh.indices.Length; f += 3)
            {
                token.ThrowIfCancellationRequested();
                var a = mesh.positions[mesh.indices[f]];
                var b = mesh.positions[mesh.indices[f + 1]];
                var c = mesh.positions[mesh.indices[f + 2]];
                for (int y = 0; y <= FaceSampleSteps; y++) for (int x = 0; x <= FaceSampleSteps - y; x++)
                    squared = Mathf.Max(squared, target.FindNearest(a + (b - a) * (x / (float)FaceSampleSteps) +
                        (c - a) * (y / (float)FaceSampleSteps)).distSq);
            }
            return Mathf.Sqrt(squared);
        }

        static List<Vector2> Hull(Vector3[] points, int axis)
        {
            var sorted = new List<Vector2>();
            foreach (var point in points) sorted.Add(new Vector2(point[(axis + 1) % 3], point[(axis + 2) % 3]));
            sorted.Sort((a, b) => a.x == b.x ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            var unique = new List<Vector2>();
            foreach (var p in sorted) if (unique.Count == 0 || p != unique[unique.Count - 1]) unique.Add(p);
            var hull = new List<Vector2>();
            foreach (var p in unique)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], p - hull[hull.Count - 1]) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            int lower = hull.Count;
            for (int i = unique.Count - 2; i >= 0; i--)
            {
                var p = unique[i];
                while (hull.Count > lower && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], p - hull[hull.Count - 1]) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        static StructureProxyInstancePrimitiveCandidate Instance(StructureProxyInput input, int ownerId,
            List<int> faces, Template template, string identity)
        {
            var transform = input.Owners[ownerId].LocalToCapture;
            var normalTransform = transform.inverse.transpose;
            var source = template.Mesh;
            var positions = new Vector3[source.indices.Length];
            var normals = new Vector3[positions.Length]; var indices = new int[positions.Length];
            bool mirrored = transform.determinant < 0;
            for (int f = 0; f < source.indices.Length; f += 3)
            {
                var a = source.positions[source.indices[f]];
                var b = source.positions[source.indices[f + 1]];
                var c = source.positions[source.indices[f + 2]];
                var normal = normalTransform.MultiplyVector(Vector3.Cross(b - a, c - a).normalized).normalized;
                for (int k = 0; k < 3; k++)
                {
                    positions[f + k] = transform.MultiplyPoint3x4(source.positions[source.indices[f + k]]);
                    normals[f + k] = normal;
                    indices[f + k] = f + (mirrored && k > 0 ? 3 - k : k);
                }
            }
            var attributed = template.SourceFaces == null ? faces.ToArray() : new int[template.SourceFaces.Length];
            if (template.SourceFaces != null)
                for (int i = 0; i < attributed.Length; i++) attributed[i] = faces[template.SourceFaces[i]];
            var original = new int[attributed.Length];
            for (int i = 0; i < original.Length; i++) original[i] = input.SourceTriangleIds != null &&
                attributed[i] < input.SourceTriangleIds.Length ? input.SourceTriangleIds[attributed[i]] : attributed[i];
            var candidate = new StructureProxyInstancePrimitiveCandidate { OwnerId = ownerId, Positions = positions,
                MeasuredLocalToCapture = transform, MeasuredLocalErrorLimit = template.MeasuredLocalErrorLimit,
                MeasuredUpAxis = template.MeasuredUpAxis, MeasuredDepthAxis = template.MeasuredDepthAxis,
                MeasuredDepthSign = template.MeasuredDepthSign, IsMeasuredSlab = template.IsMeasuredSlab,
                Normals = normals, Indices = indices, SourceTriangleIds = original, InputTriangleIndices = attributed,
                Kind = template.Kind, TemplateIdentity = identity, StructuralRole = Role(positions, input, template.Kind), RelativeSurfaceError = template.SurfaceError,
                RelativeAreaError = template.AreaError, SampledCaptureSurfaceErrorUpperBound = template.AbsoluteSurfaceError *
                    Mathf.Sqrt(transform.MultiplyVector(Vector3.right).sqrMagnitude + transform.MultiplyVector(Vector3.up).sqrMagnitude +
                    transform.MultiplyVector(Vector3.forward).sqrMagnitude) };
            if (template.Parts != null) {
                candidate.MeasuredParts = new StructureProxyInstancePrimitiveCandidate[template.Parts.Length];
                for (int i = 0; i < template.Parts.Length; i++) {
                    var part = Instance(input, ownerId, faces, template.Parts[i], identity);
                    part.StructuralRole = candidate.StructuralRole;
                    candidate.MeasuredParts[i] = part;
                }
            }
            return candidate;
        }

        // Scale/context evidence, not a semantic name classifier. Final visibility and support joins
        // must still be checked by the consumer; a skinny rail is never labelled a substantial column.
        static string Role(Vector3[] points, StructureProxyInput input, string kind)
        {
            float sceneScale = BoundsOf(input.Positions).size.magnitude;
            var up = input.Up.sqrMagnitude > 1e-10f ? input.Up.normalized : Vector3.up;
            var right = Vector3.Cross(up, Mathf.Abs(up.x) < .8f ? Vector3.right : Vector3.forward).normalized;
            var forward = Vector3.Cross(up, right);
            var projected = new Vector3[points.Length];
            for (int i = 0; i < points.Length; i++) projected[i] = new Vector3(Vector3.Dot(points[i], right),
                Vector3.Dot(points[i], up), Vector3.Dot(points[i], forward));
            var size = BoundsOf(projected).size;
            float width = Mathf.Min(size.x, size.z), broad = Mathf.Max(size.x, size.z);
            if (width >= sceneScale * .004f && size.y >= sceneScale * .04f && size.y >= broad * 2)
                return "SubstantialVerticalSupport";
            if (size.y <= width * .2f && width >= sceneScale * .02f) return "HorizontalSlab";
            if (width < sceneScale * .004f && size.y > broad * 2) return "ThinVerticalMember";
            if ((kind == "OwnerPlanarTemplate" || kind == "MeasuredStructuralParts") && width >= sceneScale * .03f && size.y >= sceneScale * .05f)
                return "MeasuredStructuralAssembly";
            return "MeasuredOwnerSolid";
        }
        static Bounds BoundsOf(Vector3[] points)
        {
            var bounds = new Bounds(points[0], Vector3.zero);
            foreach (var p in points) bounds.Encapsulate(p);
            return bounds;
        }
        static float Area(RemeshNative.IndexedMesh mesh)
        {
            float area = 0;
            for (int i = 0; i < mesh.indices.Length; i += 3)
                area += Vector3.Cross(mesh.positions[mesh.indices[i + 1]] - mesh.positions[mesh.indices[i]],
                    mesh.positions[mesh.indices[i + 2]] - mesh.positions[mesh.indices[i]]).magnitude * .5f;
            return area;
        }
        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
    }
}



