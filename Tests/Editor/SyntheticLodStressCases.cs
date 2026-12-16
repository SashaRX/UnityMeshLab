using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Test inputs whose texture coordinates are changed after their lightmap reference is
    /// frozen. UV0 values never come from the reference. A split duplicates a target corner
    /// and its donor index together; a weld requires equal reference values so the answer
    /// stays representable, and keeps one equivalent corner's donor index.
    /// </summary>
    internal static class SyntheticLodStressCases
    {
        internal const string Offset = "uv0-offset";
        internal const string Scale = "uv0-scale";
        internal const string MirroredShells = "uv0-mirror-shells";
        internal const string AddedSeams = "uv0-added-seams";
        internal const string RemovedSeams = "uv0-removed-seams";
        internal const string MovedSeams = "uv0-moved-seams";
        internal const string Combined = "uv0-combined";

        internal static readonly Vector2 TextureOffset = new Vector2(.375f, -.1875f);
        internal static readonly Vector2 TextureScale = new Vector2(1.75f, .625f);
        internal static readonly Vector2 TexturePivot = new Vector2(.125f, .25f);
        internal static readonly Vector2 SeamOffset = new Vector2(.3125f, -.15625f);

        /// <summary>
        /// Small analytic sources, independent of an importer or native reducer. The last
        /// two cover a texture seam inside one lightmap chart and an isotropically mapped
        /// strip 4096 times longer than it is wide. All reference faces have nonzero area.
        /// </summary>
        internal static IEnumerable<(string name, LodSurface surface)> Sources()
        {
            yield return ("sheet", Sheet(false));
            yield return ("mirrored-reference", Sheet(true));
            yield return ("uv0-seam-sheet", SeamSheet());
            yield return ("thin-strip", ThinStrip());
        }

        /// <summary>
        /// Independent changes, each starting from the same baseline. The baseline itself
        /// is not returned. Seam removal/movement is emitted only when a real texture seam
        /// at coincident vertices with the same normal and reference can be removed; absent
        /// scenarios must not be represented by an unchanged input. A lightmap seam with
        /// different reference values is never welded, even if UV0 would be continuous.
        /// </summary>
        internal static IEnumerable<SyntheticLodReference.Case> Variants(SyntheticLodReference.Case baseline)
        {
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));

            var shifted = Copy(baseline, Offset);
            Translate(shifted.uv0, TextureOffset);
            yield return shifted;

            var scaled = Copy(baseline, Scale);
            Rescale(scaled.uv0);
            yield return scaled;

            var mirrored = Copy(baseline, MirroredShells);
            MirrorAlternateShells(mirrored);
            yield return mirrored;

            var split = Copy(baseline, AddedSeams, corners: true);
            SplitAlternatingFaces(split);
            yield return split;

            var joined = Copy(baseline, RemovedSeams);
            if (JoinTextureSeams(joined)) {
                yield return joined;
                // Start afresh: callers may inspect or mutate a previously yielded case.
                var moved = Copy(baseline, MovedSeams);
                JoinTextureSeams(moved);
                if (MoveSeam(moved)) yield return moved;
            }

            // The shells are mirrored while the vertices are still shared, as in the mirror case; the corners are
            // split after, for the added seams.
            var shaped = Copy(baseline, Combined);
            MirrorAlternateShells(shaped);
            Rescale(shaped.uv0);
            Translate(shaped.uv0, TextureOffset);
            var combined = Copy(shaped, Combined, corners: true);
            combined.name = shaped.name;
            SplitAlternatingFaces(combined);
            yield return combined;
        }

        static SyntheticLodReference.Case Copy(SyntheticLodReference.Case baseline, string scenario, bool corners = false)
        {
            int count = corners ? baseline.triangles.Length : baseline.positions.Length;
            var copy = new SyntheticLodReference.Case {
                name = baseline.name + " / " + scenario, profile = baseline.profile, scenario = scenario, geometry = baseline.geometry,
                source = baseline.source, sourceTriangles = (int[])baseline.sourceTriangles.Clone(),
                allowedError = baseline.allowedError, reachedError = baseline.reachedError, level = baseline.level,
                independentReference = baseline.independentReference,
                positions = new Vector3[count], normals = baseline.normals == null ? null : new Vector3[count],
                uv0 = new Vector2[count], reference = new Vector2[count], vertexSource = new int[count],
                triangles = (int[])baseline.triangles.Clone()
            };
            for (int v = 0; v < count; v++) {
                int from = corners ? baseline.triangles[v] : v;
                copy.positions[v] = baseline.positions[from];
                if (copy.normals != null) copy.normals[v] = baseline.normals[from];
                copy.uv0[v] = baseline.uv0[from];
                copy.reference[v] = baseline.reference[from];
                copy.vertexSource[v] = baseline.vertexSource[from];
                if (corners) copy.triangles[v] = v;
            }
            return copy;
        }

        static void Translate(Vector2[] uv, Vector2 offset)
        {
            for (int v = 0; v < uv.Length; v++) uv[v] += offset;
        }

        static void Rescale(Vector2[] uv)
        {
            for (int v = 0; v < uv.Length; v++) {
                var delta = uv[v] - TexturePivot;
                uv[v] = TexturePivot + new Vector2(delta.x * TextureScale.x, delta.y * TextureScale.y);
            }
        }

        static void MirrorAlternateShells(SyntheticLodReference.Case target)
        {
            // Use the same indexed shell extraction as the transfer, without the withheld UV2.
            var shells = UvShellExtractor.Extract(target.uv0, target.triangles);
            for (int s = 0; s < shells.Count; s += 2)
                foreach (int v in shells[s].vertexIndices)
                    target.uv0[v] = new Vector2(shells[s].boundsMin.x + shells[s].boundsMax.x - target.uv0[v].x, target.uv0[v].y);
        }

        static void SplitAlternatingFaces(SyntheticLodReference.Case target)
        {
            for (int f = 1; f < target.triangles.Length / 3; f += 2)
                for (int c = 0; c < 3; c++) target.uv0[target.triangles[f * 3 + c]] += SeamOffset;
        }

        // Equality is exact: close but separate geometry, or a hard normal edge, is not a
        // texture seam. Adding zero gives +0 and -0 the same key, as in the reference chart map.
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value + 0f);

        static bool JoinTextureSeams(SyntheticLodReference.Case target)
        {
            var first = new Dictionary<(int, int, int, int, int, int, int, int), int>();
            var from = new List<int>();
            var remap = new int[target.positions.Length];
            for (int v = 0; v < target.positions.Length; v++) {
                Vector3 p = target.positions[v], n = target.normals == null ? Vector3.zero : target.normals[v];
                Vector2 reference = target.reference[v];
                var key = (Bits(p.x), Bits(p.y), Bits(p.z), Bits(n.x), Bits(n.y), Bits(n.z), Bits(reference.x), Bits(reference.y));
                if (!first.TryGetValue(key, out int canonical)) {
                    canonical = from.Count; first.Add(key, canonical); from.Add(v);
                }
                remap[v] = canonical;
            }
            if (from.Count == target.positions.Length) return false;
            for (int c = 0; c < target.triangles.Length; c++) target.triangles[c] = remap[target.triangles[c]];
            Reindex(target, from);
            return true;
        }

        static void Reindex(SyntheticLodReference.Case target, List<int> from)
        {
            target.positions = Pick(target.positions, from); target.normals = Pick(target.normals, from);
            target.uv0 = Pick(target.uv0, from); target.reference = Pick(target.reference, from);
            target.vertexSource = Pick(target.vertexSource, from);
        }

        static T[] Pick<T>(T[] values, List<int> from)
        {
            if (values == null) return null;
            var result = new T[from.Count];
            for (int v = 0; v < result.Length; v++) result[v] = values[from[v]];
            return result;
        }

        static bool MoveSeam(SyntheticLodReference.Case target)
        {
            // Choose the second-longest geometric axis, not UV0/UV2. On the seam sheet this
            // puts a new horizontal seam across its old vertical one. A general mesh gets
            // the same deterministic face partition; no vertex position is moved.
            var low = target.positions[0]; var high = low;
            foreach (var p in target.positions) { low = Vector3.Min(low, p); high = Vector3.Max(high, p); }
            var span = high - low;
            var axes = new[] { 0, 1, 2 };
            Array.Sort(axes, (a, b) => span[b].CompareTo(span[a]) != 0 ? span[b].CompareTo(span[a]) : a.CompareTo(b));
            int axis = axes[1];
            float middle = (low[axis] + high[axis]) * .5f;
            var upper = new bool[target.triangles.Length / 3];
            for (int f = 0; f < target.triangles.Length / 3; f++) {
                float center = 0;
                for (int c = 0; c < 3; c++) center += target.positions[target.triangles[f * 3 + c]][axis];
                upper[f] = center / 3 > middle;
            }
            var sides = new int[target.positions.Length];
            for (int c = 0; c < target.triangles.Length; c++) sides[target.triangles[c]] |= upper[c / 3] ? 2 : 1;
            if (Array.IndexOf(sides, 3) < 0) return false; // No shared corner crosses this partition: no moved seam.

            var first = new Dictionary<(int, bool), int>();
            var from = new List<int>(); var shifted = new List<bool>();
            for (int c = 0; c < target.triangles.Length; c++) {
                int old = target.triangles[c]; bool side = upper[c / 3];
                if (!first.TryGetValue((old, side), out int replacement)) {
                    replacement = from.Count; first.Add((old, side), replacement); from.Add(old); shifted.Add(side);
                }
                target.triangles[c] = replacement;
            }
            Reindex(target, from);
            for (int v = 0; v < target.uv0.Length; v++) if (shifted[v]) target.uv0[v] += SeamOffset;
            return true;
        }

        static LodSurface Sheet(bool mirrorReference)
        {
            var builder = new Builder();
            for (int square = 0; square < 2; square++) {
                int first = builder.positions.Count;
                foreach (var corner in UnitCorners) {
                    var p = new Vector3(square * 1.25f + corner.x, corner.y, 0);
                    var uv0 = new Vector2(.125f + square * .5f + corner.x * .25f, .125f + corner.y * .25f);
                    var reference = new Vector2(.125f + square * .5f + (mirrorReference && square == 0 ? 1 - corner.x : corner.x) * .25f,
                        .125f + corner.y * .25f);
                    builder.Vertex(p, uv0, reference);
                }
                builder.Quad(first);
            }
            return builder.Surface();
        }

        static LodSurface SeamSheet()
        {
            var builder = new Builder();
            for (int x = 0; x < 2; x++) {
                var grid = new int[3, 2];
                for (int y = 0; y < 3; y++)
                    for (int i = 0; i < 2; i++) {
                        var p = new Vector3((x + i) * .5f, y * .5f, 0);
                        var lightmap = new Vector2(.125f + p.x * .5f, .125f + p.y * .5f);
                        // The equal UV2 values at x=.5 are authored independently of the UV0 seam.
                        var texture = new Vector2(.125f + p.x * .5f, .125f + p.y * .5f)
                            + (x == 0 ? Vector2.zero : new Vector2(.25f, -.125f));
                        grid[y, i] = builder.positions.Count;
                        builder.Vertex(p, texture, lightmap);
                    }
                for (int y = 0; y < 2; y++) builder.Quad(grid[y, 0], grid[y, 1], grid[y + 1, 1], grid[y + 1, 0]);
            }
            return builder.Surface();
        }

        static LodSurface ThinStrip()
        {
            var builder = new Builder();
            foreach (var corner in UnitCorners) {
                var p = new Vector3(corner.x, corner.y / 4096, 0);
                builder.Vertex(p, new Vector2(.125f + p.x * .25f, .25f + p.y * .25f),
                    new Vector2(.125f + p.x * .5f, .125f + p.y * .5f));
            }
            builder.Quad(0);
            return builder.Surface();
        }

        static readonly Vector2[] UnitCorners = { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };

        sealed class Builder
        {
            internal readonly List<Vector3> positions = new List<Vector3>();
            readonly List<Vector3> normals = new List<Vector3>();
            readonly List<Vector2> uv0 = new List<Vector2>(), reference = new List<Vector2>();
            readonly List<int> triangles = new List<int>();

            internal void Vertex(Vector3 p, Vector2 texture, Vector2 lightmap)
            {
                positions.Add(p); normals.Add(Vector3.forward); uv0.Add(texture); reference.Add(lightmap);
            }

            internal void Quad(int first) => Quad(first, first + 1, first + 2, first + 3);

            internal void Quad(int a, int b, int c, int d) => triangles.AddRange(new[] { a, b, c, a, c, d });

            internal LodSurface Surface() => new LodSurface(positions.ToArray(), new[] { triangles.ToArray() }, normals.ToArray(), uv0.ToArray(), reference.ToArray());
        }
    }
}
