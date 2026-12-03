using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Experimental element-wise far proxy. The capture is split by owner (renderer):
    /// elements below the drop size vanish, small or repeated compact elements (air
    /// conditioners, boxes, vents) become their mesh's oriented bounds with the faces that rest
    /// against the structure removed, and everything else is rebuilt by planar reconstruction.
    /// Sizes are in capture units; the bench scales them to the far footprint's pixel.</summary>
    internal static class StructureProxyHierarchy
    {
        internal const int Revision = 4;

        // Every box triangle carries this patch id; its report counts the boxes in RemovedComponents
        // (pieces replaced), their source faces and the triangles they emit.
        internal const string BoxPatchId = "element-boxes";
        // The planar emitter's ceiling, applied while boxes are appended.
        const int HardTriangleLimit = 2000000;

        internal enum ElementKind { Structure, Box, Dropped }

        // One connected piece of one owner's mesh: combined meshes (all windows, all units)
        // are split into their pieces, each judged alone.
        internal sealed class Element
        {
            internal int Owner, Uses;
            internal readonly List<int> Faces = new List<int>();
            internal Bounds Local;          // in the owner's mesh space
            internal Vector3 Size;          // Local's edge lengths in capture space
            internal float Extent, Area, Fill;
            internal ElementKind Kind;
        }

        internal static StructureProxyResult Build(StructureProxyInput input, StructureProxySettings settings,
            CancellationToken token, out List<Element> elements)
        {
            token.ThrowIfCancellationRequested();
            if (input?.Positions == null || input.Indices == null || input.FaceOwners == null || input.Owners == null)
                throw new ArgumentException("Hierarchical reconstruction requires captured owners.");
            var h = settings.Hierarchy ?? new StructureProxyHierarchySettings();
            int faceCount = Math.Min(input.Indices.Length / 3, input.FaceOwners.Length);
            elements = Components(input, faceCount, token);
            var shapes = new Dictionary<(int, int, int, int), int>();
            foreach (var e in elements) { var k = ShapeKey(e); shapes[k] = shapes.TryGetValue(k, out int n) ? n + 1 : 1; }
            foreach (var e in elements)
            {
                e.Uses = shapes[ShapeKey(e)];
                float boxArea = BoxArea(e.Size);
                e.Fill = boxArea > 0 ? e.Area / boxArea : 0;
                float limit = e.Uses > 1 ? h.InstanceBoxSize : h.ElementBoxSize;
                if (e.Extent < h.DropSize) e.Kind = ElementKind.Dropped;
                else if (e.Extent < limit) e.Kind = e.Fill >= h.MinimumBoxFill ? ElementKind.Box
                    : e.Extent < h.SparseDropSize ? ElementKind.Dropped : ElementKind.Structure;
                else e.Kind = ElementKind.Structure;
            }

            // Structure pieces (and faces without an owner) go through planar reconstruction.
            var structure = new List<int>();
            var claimed = new bool[faceCount];
            int omitted = 0;
            foreach (var e in elements)
            {
                foreach (int f in e.Faces) claimed[f] = true;
                if (e.Kind == ElementKind.Dropped) omitted += e.Faces.Count;
                if (e.Kind != ElementKind.Structure) continue;
                foreach (int f in e.Faces) { structure.Add(input.Indices[f * 3]); structure.Add(input.Indices[f * 3 + 1]); structure.Add(input.Indices[f * 3 + 2]); }
            }
            for (int f = 0; f < faceCount; ++f)
                if (!claimed[f]) { structure.Add(input.Indices[f * 3]); structure.Add(input.Indices[f * 3 + 1]); structure.Add(input.Indices[f * 3 + 2]); }
            var structureIndices = structure.ToArray();
            var planar = structureIndices.Length > 0
                ? StructureProxyBuilder.Build(input.Positions, structureIndices, settings, token)
                : new StructureProxyResult { Positions = Array.Empty<Vector3>(), Indices = Array.Empty<int>(),
                    TrianglePatchIds = Array.Empty<string>(), Patches = Array.Empty<StructureProxyPatchReport>() };

            var positions = new List<Vector3>(planar.Positions); var indices = new List<int>(planar.Indices);
            var patchIds = new List<string>(planar.TrianglePatchIds ?? Array.Empty<string>());
            var contact = structureIndices.Length > 0 ? new TriangleBvh(input.Positions, structureIndices, token) : null;
            int boxes = 0, boxSourceFaces = 0, planarTriangles = indices.Count / 3;
            for (int i = 0; i < elements.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                var e = elements[i];
                if (e.Kind != ElementKind.Box) continue;
                var sides = BoxSides(input.Owners[e.Owner].LocalToCapture, e.Local, contact, h.ContactDistance);
                // Relief: a piece standing off its wall, roof or floor by less than the limit is
                // left to the bake, like a window frame or a flat panel.
                bool relief = false;
                foreach (var side in sides) if (side.Contact && side.Depth < h.MinimumProtrusion) relief = true;
                if (relief) { e.Kind = ElementKind.Dropped; omitted += e.Faces.Count; continue; }
                ++boxes; boxSourceFaces += e.Faces.Count;
                foreach (var side in sides)
                {
                    if (side.Contact) continue;
                    if (indices.Count / 3 + 2 > HardTriangleLimit) throw new InvalidOperationException("Hard reconstruction output limit exceeded.");
                    EmitSide(side, positions, indices, patchIds, BoxPatchId);
                }
            }
            var patches = new List<StructureProxyPatchReport>(planar.Patches ?? Array.Empty<StructureProxyPatchReport>());
            patches.Add(new StructureProxyPatchReport { Id = BoxPatchId, GeometryKind = "ElementBoxes",
                SourceTriangles = boxSourceFaces, OutputTriangles = indices.Count / 3 - planarTriangles, RemovedComponents = boxes });
            return new StructureProxyResult
            {
                Positions = positions.ToArray(), Indices = indices.ToArray(), TrianglePatchIds = patchIds.ToArray(),
                Patches = patches.ToArray(), SourceTriangles = input.Indices.Length / 3,
                OmittedTriangles = planar.OmittedTriangles + omitted, FilledHoles = planar.FilledHoles,
                BudgetExceeded = indices.Count / 3 > settings.MaxTriangleCount
            };
        }

        // Faces of one owner sharing a welded vertex form one piece.
        static List<Element> Components(StructureProxyInput input, int faceCount, CancellationToken token)
        {
            var slot = MeshGeometry.WeldPositions(input.Positions, out _);
            var sets = new DisjointSet(faceCount);
            var first = new Dictionary<(int owner, int slot), int>();
            for (int f = 0; f < faceCount; ++f)
            {
                if ((f & 4095) == 0) token.ThrowIfCancellationRequested();
                int o = input.FaceOwners[f];
                if (o < 0 || o >= input.Owners.Length) continue;
                for (int k = 0; k < 3; ++k)
                {
                    var key = (o, slot[input.Indices[f * 3 + k]]);
                    if (first.TryGetValue(key, out int g)) sets.Union(f, g); else first.Add(key, f);
                }
            }
            var labels = sets.Labels(out int count);
            var byLabel = new Element[count];
            var result = new List<Element>();
            for (int f = 0; f < faceCount; ++f)
            {
                int o = input.FaceOwners[f];
                if (o < 0 || o >= input.Owners.Length) continue;
                var e = byLabel[labels[f]];
                if (e == null) { e = byLabel[labels[f]] = new Element { Owner = o }; result.Add(e); }
                e.Faces.Add(f);
            }
            foreach (var e in result)
            {
                var toLocal = input.Owners[e.Owner].LocalToCapture.inverse; bool any = false;
                foreach (int f in e.Faces)
                {
                    var a = input.Positions[input.Indices[f * 3]]; var b = input.Positions[input.Indices[f * 3 + 1]];
                    var c = input.Positions[input.Indices[f * 3 + 2]];
                    e.Area += Vector3.Cross(b - a, c - a).magnitude * .5f;
                    foreach (var p in new[] { a, b, c })
                    {
                        var q = toLocal.MultiplyPoint3x4(p);
                        if (any) e.Local.Encapsulate(q); else { e.Local = new Bounds(q, Vector3.zero); any = true; }
                    }
                }
                var m = input.Owners[e.Owner].LocalToCapture; var size = e.Local.size;
                e.Size = new Vector3(m.MultiplyVector(Vector3.right * size.x).magnitude,
                    m.MultiplyVector(Vector3.up * size.y).magnitude, m.MultiplyVector(Vector3.forward * size.z).magnitude);
                e.Extent = e.Size.magnitude;
            }
            return result;
        }

        // Same piece shape up to rotation: sorted capture-space sizes (1 cm) and face count.
        static (int, int, int, int) ShapeKey(Element e)
        {
            var s = new[] { e.Size.x, e.Size.y, e.Size.z }; Array.Sort(s);
            return (Mathf.RoundToInt(s[0] * 100), Mathf.RoundToInt(s[1] * 100), Mathf.RoundToInt(s[2] * 100), e.Faces.Count);
        }

        static float BoxArea(Vector3 e) => 2 * (e.x * e.y + e.y * e.z + e.z * e.x);

        struct Side { internal Vector3[] Corners; internal Vector3 Normal; internal float Depth; internal bool Contact; }

        // The piece's local bounds as a box in capture space. A side whose inset sample points
        // mostly find structure within contactDistance straight outward lies against a wall,
        // roof or floor (the back of an air conditioner, the bottom of a vent); Depth is the
        // box's size along the side's normal.
        static List<Side> BoxSides(Matrix4x4 m, Bounds b, TriangleBvh contact, float contactDistance)
        {
            var sides = new List<Side>(6);
            var center = m.MultiplyPoint3x4(b.center);
            for (int axis = 0; axis < 3; ++axis)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                var corners = new Vector3[4];
                for (int k = 0; k < 4; ++k)
                {
                    var local = b.center; var ext = b.extents;
                    local[axis] += sign * ext[axis];
                    local[u] += (k == 1 || k == 2 ? 1 : -1) * ext[u];
                    local[v] += (k >= 2 ? 1 : -1) * ext[v];
                    corners[k] = m.MultiplyPoint3x4(local);
                }
                var faceCenter = (corners[0] + corners[1] + corners[2] + corners[3]) * .25f;
                var normal = Vector3.Cross(corners[1] - corners[0], corners[3] - corners[0]);
                if (normal.sqrMagnitude < 1e-12f) continue; // flat element: this side has no area
                normal.Normalize();
                if (Vector3.Dot(normal, faceCenter - center) < 0) { normal = -normal; Array.Reverse(corners); }
                int hits = 0;
                if (contact != null && contactDistance > 0)
                    for (int k = -1; k < 4; ++k)
                    {
                        var p = k < 0 ? faceCenter : Vector3.Lerp(faceCenter, corners[k], .7f);
                        if (contact.Raycast(p - normal * (contactDistance * .05f), normal, contactDistance * 1.05f).triangleIndex >= 0) ++hits;
                    }
                sides.Add(new Side { Corners = corners, Normal = normal, Depth = 2 * Vector3.Dot(faceCenter - center, normal), Contact = hits >= 3 });
            }
            return sides;
        }

        static void EmitSide(Side side, List<Vector3> positions, List<int> indices, List<string> patchIds, string id)
        {
            var corners = side.Corners; var normal = side.Normal;
            {
                int first = positions.Count;
                positions.AddRange(corners);
                // Corners run around the face; wind both triangles to face along the outward normal.
                bool flip = Vector3.Dot(Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]), normal) < 0;
                Add(indices, patchIds, id, first, first + (flip ? 2 : 1), first + (flip ? 1 : 2));
                Add(indices, patchIds, id, first, first + (flip ? 3 : 2), first + (flip ? 2 : 3));
            }
        }

        static void Add(List<int> indices, List<string> ids, string id, int a, int b, int c)
        {
            indices.Add(a); indices.Add(b); indices.Add(c); ids.Add(id);
        }
    }
}
