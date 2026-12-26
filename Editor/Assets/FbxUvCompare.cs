// FbxUvCompare.cs — whether a working mesh's UV channel is the one its FBX holds, read from the corner tags.
//
// Which UVs of a working mesh are edits used to be asked of a copy of the FBX imported for that alone. The tagged copy
// every write imports holds the same UVs, a value per corner of the file; what it cannot hold is what Unity makes of
// them on an untagged import: values of one point nearer than 0.002 become one (FbxSourceDocument.PreserveSmallUvSeams).
// So the answer is one of three: the same, an edit, or values so near that only an untagged import can tell.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Pure data, safe on a worker.</summary>
    internal static class FbxUvCompare
    {
        internal enum Answer
        {
            /// <summary>Every face holds the file's values: no edit.</summary>
            Kept,
            /// <summary>A corner stands where the file has a point, with a value the file does not have near it.</summary>
            Edited,
            /// <summary>Neither can be shown: an untagged import has to say.</summary>
            Unsure,
        }

        /// <summary>
        /// A value further than this from every value the file has at its point is not one the import joined with them:
        /// twice the distance within which Unity joins UV values of a point.
        /// </summary>
        internal const float Far = 0.004f;

        /// <summary>One side of the comparison: values by vertex (or by corner of the file), and the faces that use them.</summary>
        internal sealed class Side
        {
            /// <summary>Three per vertex.</summary>
            internal float[] positions;
            /// <summary>UV0, which tells coincident faces apart; null when there is none, or when it is the channel compared.</summary>
            internal Vector2[] uv0;
            internal Vector2[] values;
            /// <summary>The vertices of the faces, one face after another; -1 for one that is not known.</summary>
            internal int[] faces;
            internal int[] faceSizes;

            internal (int, int, int) Point(int v) => (Bits(positions[v * 3]), Bits(positions[v * 3 + 1]), Bits(positions[v * 3 + 2]));
        }

        internal static Answer Compare(Side mesh, Side file)
        {
            if (file.values == null || Array.IndexOf(file.faces, -1) >= 0) return Answer.Unsure;
            if (SameFaces(mesh, file)) return TwinsDiffer(file) ? Answer.Unsure : Answer.Kept;
            return HasFarValue(mesh, file) ? Answer.Edited : Answer.Unsure;
        }

        /// <summary>Whether every face holds the file's values, for a caller that has nothing better to ask: not kept is an edit.</summary>
        internal static bool Keeps(Side mesh, Side file) => SameFaces(mesh, file) && !TwinsDiffer(file);

        /// <summary>
        /// Whether <paramref name="file"/>, read from an import, has the values that stand in the file (<paramref name="own"/>,
        /// two per corner, NaN for none), not ones that a postprocessor of the project put in their place.
        /// </summary>
        internal static bool ShowsOwnValues(Side file, double[] own)
            => Array.TrueForAll(file.faces, c => SameComponent(file.values[c].x, (float)own[c * 2])
                && SameComponent(file.values[c].y, (float)own[c * 2 + 1]));

        // Use the corner key's precision and signed-zero rule. A missing FBX value cannot confirm a match.
        static bool SameComponent(float imported, float stored)
            => float.IsFinite(stored) && Bits(imported) == Bits(stored);

        // The same faces, as many times each, in whatever order: a corner is its place, its UV0 and its value. A face with
        // fewer than three distinct corners has no area and may be left out on import.
        static bool SameFaces(Side mesh, Side file)
        {
            if ((mesh.uv0 == null) != (file.uv0 == null)) return false;
            var corners = new Dictionary<Corner, int>();
            var left = CountFaces(file, corners, out int count);
            foreach (var face in Faces(mesh, v => corners.TryGetValue(new Corner(mesh, v), out int id) ? id : Unknown))
            {
                // A corner the file does not have comes first: the smallest of the ids.
                if (face.Item1 != Unknown && TooFewCorners(face)) continue;
                if (!left.TryGetValue(face, out int n) || n == 0) return false;
                left[face] = n - 1;
                count--;
            }
            return count == 0;
        }

        // How many times the file holds each of its faces, those with an area; its corners get their ids.
        static Dictionary<(int, int, int, int), int> CountFaces(Side file, Dictionary<Corner, int> corners, out int count)
        {
            var times = new Dictionary<(int, int, int, int), int>();
            count = 0;
            foreach (var face in Faces(file, v => IdOf(corners, new Corner(file, v))))
            {
                if (TooFewCorners(face)) continue;
                times[face] = times.TryGetValue(face, out int n) ? n + 1 : 1;
                count++;
            }
            return times;
        }

        // Whether two faces of the file lie on one another, alike in UV0 and not in the value: the same values may have changed
        // places between them, and only what is not compared here (colours, other UVs) could show it.
        static bool TwinsDiffer(Side file)
        {
            Dictionary<Corner, int> corners = new Dictionary<Corner, int>(), places = new Dictionary<Corner, int>();
            var faceAt = new Dictionary<(int, int, int, int), (int, int, int, int)>();
            var faces = Faces(file, v => IdOf(corners, new Corner(file, v)));
            foreach (var (face, place) in faces.Zip(Faces(file, v => IdOf(places, new Corner(file, v, withValue: false))), (face, place) => (face, place)))
            {
                if (!faceAt.TryGetValue(place, out var other)) faceAt.Add(place, face);
                else if (face != other) return true;
            }
            return false;
        }

        // The id of a corner of the mesh that the file does not have.
        const int Unknown = -1;

        static bool TooFewCorners((int a, int b, int c, int d) face)
        {
            if (face.a != face.b && face.b != face.c && face.c != face.a) return false;
            // A quad with three distinct corners still spans a triangle.
            return face.d == Triangle || (face.a == face.b && face.b == face.c)
                || face.d == face.a || face.d == face.b || face.d == face.c;
        }

        static int IdOf(Dictionary<Corner, int> corners, Corner corner)
        {
            if (corners.TryGetValue(corner, out int id)) return id;
            id = corners.Count;
            corners.Add(corner, id);
            return id;
        }

        // Each face as the ids of its corners, turned to the smallest of its turns: the winding counts, the start does not.
        static IEnumerable<(int, int, int, int)> Faces(Side side, Func<int, int> id)
        {
            int at = 0;
            foreach (int size in side.faceSizes)
            {
                int a = id(side.faces[at]), b = id(side.faces[at + 1]), c = id(side.faces[at + 2]);
                if (size == 4)
                {
                    int d = id(side.faces[at + 3]);
                    yield return Smaller(Smaller((a, b, c, d), (b, c, d, a)), Smaller((c, d, a, b), (d, a, b, c)));
                }
                else yield return Smaller(Smaller((a, b, c, Triangle), (b, c, a, Triangle)), (c, a, b, Triangle));
                at += size;
            }
        }

        // In a triangle's place for a fourth corner; no corner has this id.
        const int Triangle = -2;

        static (int, int, int, int) Smaller((int, int, int, int) a, (int, int, int, int) b) => a.CompareTo(b) <= 0 ? a : b;

        // A corner of the mesh at a point of the file, its value far from each the file has there. One shows an edit: the
        // import gives a point no value but the file's own, or one of two it joined.
        static bool HasFarValue(Side mesh, Side file)
        {
            var valuesAt = new Dictionary<(int, int, int), List<Vector2>>();
            foreach (int c in file.faces)
            {
                var point = file.Point(c);
                if (!valuesAt.TryGetValue(point, out var values))
                {
                    values = new List<Vector2>(2);
                    valuesAt.Add(point, values);
                }
                if (!values.Contains(file.values[c])) values.Add(file.values[c]);
            }
            var seen = new bool[mesh.values.Length];
            foreach (int v in mesh.faces)
            {
                if (seen[v]) continue;
                seen[v] = true;
                if (valuesAt.TryGetValue(mesh.Point(v), out var values) && !values.Exists(value => Near(value, mesh.values[v]))) return true;
            }
            return false;
        }

        static bool Near(Vector2 a, Vector2 b) => Math.Abs(a.x - b.x) <= Far && Math.Abs(a.y - b.y) <= Far;

        // −0 is +0, as the write compares values.
        static int Bits(float value) => value == 0f ? 0 : BitConverter.SingleToInt32Bits(value);

        readonly struct Corner : IEquatable<Corner>
        {
            readonly (int, int, int) point;
            readonly int u0, v0, u, v;

            internal Corner(Side side, int vertex, bool withValue = true)
            {
                point = side.Point(vertex);
                u0 = side.uv0 == null ? 0 : Bits(side.uv0[vertex].x);
                v0 = side.uv0 == null ? 0 : Bits(side.uv0[vertex].y);
                u = withValue ? Bits(side.values[vertex].x) : 0;
                v = withValue ? Bits(side.values[vertex].y) : 0;
            }

            public bool Equals(Corner other)
                => point.Equals(other.point) && u0 == other.u0 && v0 == other.v0 && u == other.u && v == other.v;

            public override bool Equals(object obj) => obj is Corner corner && Equals(corner);

            public override int GetHashCode() => HashCode.Combine(point.Item1, point.Item2, point.Item3, u0, v0, u, v);
        }
    }
}
