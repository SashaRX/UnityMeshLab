// FbxMeshData.cs — a mesh in FBX terms (control points, polygons, per-corner layer
// values), built from a Unity-space triangle mesh through an FbxSpaceFit. The FBX SDK
// side (FbxStructureEdit) writes it into a document as it is.
//
// Plain arrays in and out: no UnityEngine and no FBX SDK types.

using System;
using System.Collections.Generic;

namespace SashaRX.UnityMeshLab
{
    internal sealed class FbxMeshData
    {
        /// <summary>xyz per control point, FBX mesh space.</summary>
        public double[] controlPoints;
        public int[] polygonSizes;
        /// <summary>Control point per corner, polygon by polygon.</summary>
        public int[] polygonVertices;
        /// <summary>Material index (on the node) per polygon; null writes no material element.</summary>
        public int[] polygonMaterials;
        /// <summary>xyz per corner; null writes no normals.</summary>
        public double[] normals;
        /// <summary>UV sets in FBX set order, uv per corner.</summary>
        public readonly List<double[]> uvs = new List<double[]>();
        public readonly List<string> uvNames = new List<string>();
        /// <summary>rgba per corner; null writes no colours.</summary>
        public double[] colors;
        /// <summary>xyz per corner each; null writes no tangent frame.</summary>
        public double[] tangents, binormals;

        public int CornerCount => polygonVertices.Length;

        /// <summary>A Unity-space triangle (or quad) mesh, flattened.</summary>
        internal sealed class Source
        {
            public float[] positions;
            /// <summary>Face indices of each submesh: triangles, or quads where <see cref="submeshFaceSizes"/> says 4.</summary>
            public int[][] submeshTriangles;
            /// <summary>Corners per face of each submesh; null means triangles throughout.</summary>
            public int[] submeshFaceSizes;
            public float[] normals;
            /// <summary>xyzw per vertex (w: bitangent sign); null writes no tangent frame.</summary>
            public float[] tangents;
            /// <summary>uv per vertex of each FBX UV set, in FBX set order.</summary>
            public readonly List<float[]> uvs = new List<float[]>();
            public readonly List<string> uvNames = new List<string>();
            public float[] colors;
            /// <summary>The mesh's submesh each list of faces is of, for its material; null: its own place.</summary>
            public int[] submeshOf;

            /// <summary>
            /// Each submesh of triangles as the quads its triangles make (<see cref="QuadPairing"/>) and the triangles
            /// left over, a list of faces each: a mesh made anew from one of quads goes into the file as quads too. No
            /// pair crosses a seam, since the halves share both vertices. Pure data, safe on a worker.
            /// </summary>
            internal void PairIntoQuads()
            {
                var points = new UnityEngine.Vector3[positions.Length / 3];
                for (int v = 0; v < points.Length; v++) points[v] = new UnityEngine.Vector3(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);
                var faces = new List<int[]>();
                var sizes = new List<int>();
                var of = new List<int>();
                for (int s = 0; s < submeshTriangles.Length; s++)
                {
                    int size = submeshFaceSizes != null && s < submeshFaceSizes.Length ? submeshFaceSizes[s] : 3;
                    int submesh = submeshOf != null ? submeshOf[s] : s;
                    if (size != 3 || submeshTriangles[s] == null) { Add(submeshTriangles[s], size, submesh); continue; }
                    QuadPairing.Pair(points, submeshTriangles[s], out var quads, out var left);
                    if (quads.Length > 0) Add(quads, 4, submesh);
                    Add(left, 3, submesh);
                }
                submeshTriangles = faces.ToArray();
                submeshFaceSizes = sizes.ToArray();
                submeshOf = of.ToArray();

                void Add(int[] list, int size, int submesh) { faces.Add(list); sizes.Add(size); of.Add(submesh); }
            }
        }

        /// <summary>
        /// The FBX mesh for <paramref name="source"/>: vertices at one position share a control
        /// point, every triangle is a polygon, normals / UVs / colours are per corner.
        /// <paramref name="reverseWinding"/> undoes the reversal the import applies to a
        /// mirrored mesh (<see cref="FbxSpaceFit.WindingRelation"/> = -1), so a reimport gives
        /// the triangles back as they are. Faces without area (corners on fewer than three
        /// distinct points, or on one line) are left out. A quad with two neighbouring corners at
        /// one place shows a triangle and stays a quad, the second of them on a point of its own.
        /// </summary>
        internal static FbxMeshData FromTriangles(Source source, FbxSpaceFit fit, bool reverseWinding, int[] submeshMaterials)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (fit == null) throw new ArgumentNullException(nameof(fit));
            int vertexCount = source.positions.Length / 3;
            var weld = Weld(source.positions);

            var data = new FbxMeshData();
            var cornerVertex = data.BuildPolygons(source, weld, fit, reverseWinding, submeshMaterials);
            int corners = cornerVertex.Count;

            if (source.normals != null && source.normals.Length == vertexCount * 3)
            {
                data.normals = new double[corners * 3];
                for (int c = 0; c < corners; c++)
                {
                    int v = cornerVertex[c];
                    fit.NormalToFbx(source.normals[v * 3], source.normals[v * 3 + 1], source.normals[v * 3 + 2],
                        out data.normals[c * 3], out data.normals[c * 3 + 1], out data.normals[c * 3 + 2]);
                }
            }
            if (data.normals != null && source.tangents != null && source.tangents.Length == vertexCount * 4)
                data.WriteTangentFrame(source, fit, cornerVertex);
            for (int set = 0; set < source.uvs.Count; set++)
            {
                if (source.uvs[set] == null || source.uvs[set].Length != vertexCount * 2) break; // a set must exist at every corner, and sets go in order
                data.uvs.Add(PerCorner(source.uvs[set], 2, cornerVertex));
                data.uvNames.Add(set < source.uvNames.Count && !string.IsNullOrEmpty(source.uvNames[set]) ? source.uvNames[set] : "UVChannel_" + (set + 1));
            }
            if (source.colors != null && source.colors.Length == vertexCount * 4)
                data.colors = PerCorner(source.colors, 4, cornerVertex);
            return data;
        }

        // Point index of every vertex: vertices at one exact position share a point.
        static int[] Weld(float[] positions)
        {
            var pointOfKey = new Dictionary<FbxCornerMatch.PositionKey, int>();
            var pointOfVertex = new int[positions.Length / 3];
            for (int v = 0; v < pointOfVertex.Length; v++)
            {
                var key = new FbxCornerMatch.PositionKey(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);
                if (!pointOfKey.TryGetValue(key, out int point)) pointOfKey[key] = point = pointOfKey.Count;
                pointOfVertex[v] = point;
            }
            return pointOfVertex;
        }

        // Fills control points, polygons and materials; returns the source vertex of every corner.
        List<int> BuildPolygons(Source source, int[] pointOfVertex, FbxSpaceFit fit, bool reverseWinding, int[] submeshMaterials)
        {
            var cornerVertex = new List<int>();
            var corners = new List<int>();
            var sizes = new List<int>();
            var points = new List<double>();
            bool hasMaterials = submeshMaterials != null && submeshMaterials.Length > 0;
            var materials = hasMaterials ? new List<int>() : null;
            var controlPointOf = new Dictionary<int, int>(); // weld point → control point, in first use
            int AddPoint(int v)
            {
                fit.ToFbx(source.positions[v * 3], source.positions[v * 3 + 1], source.positions[v * 3 + 2], out double x, out double y, out double z);
                points.Add(x); points.Add(y); points.Add(z);
                return points.Count / 3 - 1;
            }
            for (int s = 0; s < source.submeshTriangles.Length; s++)
            {
                var indices = source.submeshTriangles[s] ?? Array.Empty<int>();
                int size = source.submeshFaceSizes != null && s < source.submeshFaceSizes.Length ? source.submeshFaceSizes[s] : 3;
                int submesh = source.submeshOf != null ? source.submeshOf[s] : s;
                var face = new int[size];
                for (int f = 0; f + size <= indices.Length; f += size)
                {
                    // Reversed: the first corner stays, the rest run backwards.
                    for (int k = 0; k < size; k++) face[k] = indices[f + (reverseWinding && k > 0 ? size - k : k)];
                    if (Degenerate(face, pointOfVertex, source.positions)) continue;
                    for (int k = 0; k < size; k++)
                    {
                        int v = face[k], cp;
                        // No polygon holds a control point twice.
                        if (HeldBefore(face, k, pointOfVertex)) cp = AddPoint(v);
                        else if (!controlPointOf.TryGetValue(pointOfVertex[v], out cp)) controlPointOf[pointOfVertex[v]] = cp = AddPoint(v);
                        corners.Add(cp);
                        cornerVertex.Add(v);
                    }
                    sizes.Add(size);
                    materials?.Add(submeshMaterials[Math.Min(submesh, submeshMaterials.Length - 1)]);
                }
            }
            controlPoints = points.ToArray();
            polygonVertices = corners.ToArray();
            polygonSizes = sizes.ToArray();
            polygonMaterials = materials?.ToArray();
            return cornerVertex;
        }

        // Whether an earlier corner of the face stands at the place of corner k.
        static bool HeldBefore(int[] face, int k, int[] pointOfVertex)
        {
            for (int i = 0; i < k; i++)
                if (pointOfVertex[face[i]] == pointOfVertex[face[k]]) return true;
            return false;
        }

        // A face whose corners do not land on as many distinct points, or that spans no area
        // (collinear corners): a polygon without a normal (checklist: no degenerate polygons).
        // Not a quad with two neighbouring corners at one place: Unity shows the triangle it is, and
        // left out it is a hole. It is no triangle for the file either: with Keep Quads the import
        // puts the triangles of a material into a submesh apart from its quads.
        static bool Degenerate(int[] face, int[] pointOfVertex, float[] positions)
        {
            for (int i = 0; i < face.Length; i++)
                for (int j = i + 1; j < face.Length; j++)
                {
                    bool neighbours = j == i + 1 || j == i + face.Length - 1;
                    if (pointOfVertex[face[i]] == pointOfVertex[face[j]] && !(face.Length == 4 && neighbours)) return true;
                }
            // Remove only zero-area faces. Thin authored faces must survive a UV
            // save. Rebase Newell's sum to the first point to avoid cancellation.
            int origin = face[0] * 3;
            double ox = positions[origin], oy = positions[origin + 1], oz = positions[origin + 2];
            double nx = 0, ny = 0, nz = 0;
            for (int i = 0; i < face.Length; i++)
            {
                int a = face[i] * 3, b = face[(i + 1) % face.Length] * 3;
                double ax = positions[a] - ox, ay = positions[a + 1] - oy, az = positions[a + 2] - oz;
                double bx = positions[b] - ox, by = positions[b + 1] - oy, bz = positions[b + 2] - oz;
                nx += (ay - by) * (az + bz);
                ny += (az - bz) * (ax + bx);
                nz += (ax - bx) * (ay + by);
            }
            return nx == 0 && ny == 0 && nz == 0;
        }

        // Tangent and binormal per corner. Unity keeps a tangent and the bitangent's sign; the
        // FBX keeps both vectors, so the binormal is rebuilt as cross(normal, tangent) · sign in
        // Unity space and both go back as directions through the inverse map.
        void WriteTangentFrame(Source source, FbxSpaceFit fit, List<int> cornerVertex)
        {
            tangents = new double[cornerVertex.Count * 3];
            binormals = new double[cornerVertex.Count * 3];
            for (int c = 0; c < cornerVertex.Count; c++)
            {
                int v = cornerVertex[c];
                float tx = source.tangents[v * 4], ty = source.tangents[v * 4 + 1], tz = source.tangents[v * 4 + 2], w = source.tangents[v * 4 + 3];
                float nx = source.normals[v * 3], ny = source.normals[v * 3 + 1], nz = source.normals[v * 3 + 2];
                float bx = (ny * tz - nz * ty) * w, by = (nz * tx - nx * tz) * w, bz = (nx * ty - ny * tx) * w;
                fit.DirectionToFbx(tx, ty, tz, out tangents[c * 3], out tangents[c * 3 + 1], out tangents[c * 3 + 2]);
                fit.DirectionToFbx(bx, by, bz, out binormals[c * 3], out binormals[c * 3 + 1], out binormals[c * 3 + 2]);
            }
        }

        static double[] PerCorner(float[] perVertex, int arity, List<int> cornerVertex)
        {
            var values = new double[cornerVertex.Count * arity];
            for (int c = 0; c < cornerVertex.Count; c++)
                for (int k = 0; k < arity; k++) values[c * arity + k] = perVertex[cornerVertex[c] * arity + k];
            return values;
        }
    }
}
