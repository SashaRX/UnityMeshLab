using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The smooth regions of a welded mesh, split at its shape edges: an edge whose faces
    /// turn by more than the feature angle, an open edge, or an edge of more than two faces.
    /// A vertex is given once per region it touches, so a simplifier that keeps attribute
    /// seams keeps every shape edge as a seam: it may slide a vertex along the edge, never
    /// across it. A shape edge that ends inside one region (a crease that fades out) cannot
    /// be a seam; its vertices are locked instead. Pure data, safe on a worker.
    /// </summary>
    internal sealed class CollisionSurfaceRegions
    {
        /// <summary>Positions per split vertex (a welded position once per region).</summary>
        internal Vector3[] positions;
        /// <summary>The faces, indexing <see cref="positions"/>; faces without area are left out.</summary>
        internal int[] indices;
        /// <summary>The welded position each split vertex came from.</summary>
        internal int[] weldedOf;
        /// <summary>Per split vertex: <see cref="MeshoptNative.VertexLock"/> or 0.</summary>
        internal byte[] locks;
        internal int regionCount;
        internal int shapeEdgeCount;

        /// <param name="welded">Distinct positions.</param>
        /// <param name="faces">Triangles indexing <paramref name="welded"/>.</param>
        /// <param name="featureAngle">Degrees; faces that turn by more meet at a shape edge.</param>
        internal static CollisionSurfaceRegions Build(Vector3[] welded, int[] faces, float featureAngle)
        {
            var kept = new List<int>(faces.Length);
            for (int f = 0; f + 2 < faces.Length; f += 3)
            {
                int a = faces[f], b = faces[f + 1], c = faces[f + 2];
                if (a == b || b == c || a == c || !MeshGeometry.HasArea(welded[a], welded[b], welded[c])) continue;
                kept.Add(a); kept.Add(b); kept.Add(c);
            }
            var tris = kept.ToArray();
            int faceCount = tris.Length / 3;
            var normals = MeshGeometry.FaceNormals(welded, tris);
            var edges = EdgeFaces(tris);
            float cosine = Mathf.Cos(Mathf.Clamp(featureAngle, 0f, 180f) * Mathf.Deg2Rad);
            var regions = new DisjointSet(faceCount);
            var shapeEdges = new List<(int a, int b)>();
            foreach (var pair in edges)
            {
                var list = pair.Value;
                if (list.Count == 2 && Vector3.Dot(normals[list[0]], normals[list[1]]) >= cosine) regions.Union(list[0], list[1]);
                else shapeEdges.Add(pair.Key);
            }
            var labels = regions.Labels(out int regionCount);
            var result = new CollisionSurfaceRegions { regionCount = regionCount, shapeEdgeCount = shapeEdges.Count };
            var split = new Dictionary<(int, int), int>();
            var splitPositions = new List<Vector3>();
            var weldedOf = new List<int>();
            result.indices = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++)
            {
                var key = (tris[i], labels[i / 3]);
                if (!split.TryGetValue(key, out int index))
                {
                    index = splitPositions.Count;
                    split.Add(key, index);
                    splitPositions.Add(welded[tris[i]]);
                    weldedOf.Add(tris[i]);
                }
                result.indices[i] = index;
            }
            result.positions = splitPositions.ToArray();
            result.weldedOf = weldedOf.ToArray();
            result.locks = new byte[result.positions.Length];
            foreach (var edge in shapeEdges)
            {
                var list = edges[edge];
                // A seam already holds the edge; inside one region nothing does but a lock.
                if (list.Count != 2 || labels[list[0]] != labels[list[1]]) continue;
                int region = labels[list[0]];
                result.locks[split[(edge.a, region)]] = MeshoptNative.VertexLock;
                result.locks[split[(edge.b, region)]] = MeshoptNative.VertexLock;
            }
            return result;
        }

        /// <summary>Faces per undirected edge, in face order.</summary>
        internal static Dictionary<(int a, int b), List<int>> EdgeFaces(int[] tris)
        {
            var edges = new Dictionary<(int, int), List<int>>(tris.Length);
            for (int f = 0; f < tris.Length / 3; f++)
                for (int k = 0; k < 3; k++)
                {
                    int a = tris[f * 3 + k], b = tris[f * 3 + (k + 1) % 3];
                    var key = a < b ? (a, b) : (b, a);
                    if (!edges.TryGetValue(key, out var list)) edges.Add(key, list = new List<int>(2));
                    list.Add(f);
                }
            return edges;
        }
    }
}
