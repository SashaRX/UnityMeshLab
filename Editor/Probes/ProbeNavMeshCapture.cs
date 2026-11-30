using System.Collections.Generic;
using UnityEngine;
#if MESHLAB_AI_MODULE
using UnityEngine.AI;
#endif

namespace SashaRX.UnityMeshLab
{
    // The baked NavMesh of the open scenes as triangles: where the level's author let agents walk, the seed of the open space's
    // reachability. Main thread; the triangles are plain data. Unity's AI module is built in but can be switched off in a
    // project: without it there is no NavMesh, and Available says so.
    internal static class ProbeNavMeshCapture
    {
#if MESHLAB_AI_MODULE
        public const bool Available = true;
#else
        public const bool Available = false;
#endif

        // Triangles touching the region; source is the NavMesh area.
        public static List<ProbeTriangle> Capture(Bounds region)
        {
            var result = new List<ProbeTriangle>();
#if MESHLAB_AI_MODULE
            var mesh = NavMesh.CalculateTriangulation();
            if (mesh.vertices == null || mesh.indices == null)
                return result;
            var box = new ProbeBox(region.min, region.max);
            for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            {
                Vector3 a = mesh.vertices[mesh.indices[i]], b = mesh.vertices[mesh.indices[i + 1]], c = mesh.vertices[mesh.indices[i + 2]];
                var triangle = new ProbeTriangle(a, b, c, Vector3.Cross(b - a, c - a).normalized, mesh.areas != null && i / 3 < mesh.areas.Length ? mesh.areas[i / 3] : 0, false);
                if (triangle.Bounds.Intersects(box))
                    result.Add(triangle);
            }
#endif
            return result;
        }
    }
}
