using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The AO bake's blurs are the vertex paint library's (Editor/VertexPaint/VertexSmoothing).
    public static partial class VertexAOBaker
    {
        public static float[] BlurAO(float[] ao, int[] triangles, int vertexCount, int iterations, float strength,
            Vector3[] positions = null, Vector3[] normals = null, Vector2[] uv0 = null,
            bool crossHardEdges = true, bool crossUvSeams = true)
            => VertexSmoothing.Edges(ao, triangles, vertexCount, iterations, strength, positions, normals, uv0,
                crossHardEdges, crossUvSeams);

        /// <summary>
        /// 3D spatial blur — ignores mesh topology entirely.
        /// Each vertex averages AO of all vertices within radius, across any mesh/seam/edge.
        /// </summary>
        public static float[] BlurAO3D(float[] ao, Vector3[] positions, int iterations, float strength, float radius)
            => VertexSmoothing.Space(ao, positions, iterations, strength, radius);
    }
}
