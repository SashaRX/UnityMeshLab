// ReplayedMeshCheck.cs — after the import of a model with an old sidecar, one that keeps whole meshes: whether the imported
// meshes still are as the replay left them. Another postprocessor, or Unity itself, may change them after ours, and the
// saved UV2 then stands on other vertices.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The imported meshes that wait to be held against the vertices and faces their sidecar entries keep. One model's
    /// meshes are listed or one mesh is read an editor update, so an import of many models is not followed by one long step.
    /// </summary>
    internal static class ReplayedMeshCheck
    {
        /// <summary>How far a vertex may stand from its stored place, as its coordinates are rounded.</summary>
        const float SamePlace = 1e-6f;

        static readonly List<(string path, IReadOnlyDictionary<string, MeshUv2Entry> stored)> models =
            new List<(string, IReadOnlyDictionary<string, MeshUv2Entry>)>();
        static readonly List<(string path, Mesh mesh, MeshUv2Entry stored)> meshes = new List<(string, Mesh, MeshUv2Entry)>();

        /// <summary>
        /// Checks the model at <paramref name="modelPath"/> once its import is over: the meshes <paramref name="stored"/>
        /// names, none for an empty one. Of an earlier import of the same model nothing is checked any more.
        /// </summary>
        internal static void AfterImport(string modelPath, IReadOnlyDictionary<string, MeshUv2Entry> stored)
        {
            models.RemoveAll(model => model.path == modelPath);
            meshes.RemoveAll(item => item.path == modelPath);
            if (stored == null || stored.Count == 0) return;
            models.Add((modelPath, stored));
            UiLater.RunOnce(Step);
        }

        /// <summary>The models with a mesh still to be read. For tests.</summary>
        internal static bool Waits(string modelPath)
            => models.Exists(model => model.path == modelPath) || meshes.Exists(item => item.path == modelPath);

        static void Step()
        {
            if (meshes.Count > 0)
            {
                var (_, mesh, stored) = meshes[0];
                meshes.RemoveAt(0);
                if (mesh != null) Check(mesh, stored);
            }
            else if (models.Count > 0)
            {
                var (path, stored) = models[0];
                models.RemoveAt(0);
                foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (asset is Mesh mesh && stored.TryGetValue(mesh.name, out var entry)) meshes.Add((path, mesh, entry));
            }
            if (models.Count + meshes.Count > 0) UiLater.RunOnce(Step);
        }

        static void Check(Mesh mesh, MeshUv2Entry stored)
        {
            Mesh readable = null;
            bool isCopy = false;
            try
            {
                readable = MeshAccess.Readable(mesh, out isCopy);
                string difference = Difference(readable.vertices, readable.triangles, stored);
                if (difference != null)
                    UvtLog.Warn($"[UV2 POST-IMPORT] '{mesh.name}': Unity MODIFIED mesh after postprocessor! {difference}");
                else
                    UvtLog.Verbose($"[UV2 POST-IMPORT] '{mesh.name}': OK — mesh unchanged after import ({mesh.vertexCount} verts)");
            }
            catch (InvalidOperationException error)
            {
                UvtLog.Warn($"[UV2 POST-IMPORT] validation failed: {error.Message}");
            }
            finally
            {
                if (isCopy) UnityEngine.Object.DestroyImmediate(readable);
            }
        }

        /// <summary>
        /// What of the stored vertices and faces a mesh of these <paramref name="positions"/> and <paramref name="triangles"/>
        /// no longer has, for the log; null when it has them all as stored.
        /// </summary>
        internal static string Difference(Vector3[] positions, int[] triangles, MeshUv2Entry stored)
        {
            var storedPositions = stored.optimizedPositions;
            var storedTriangles = stored.optimizedTriangles;
            int moved = 0, farthest = -1;
            float farthestDistance = 0f;
            for (int i = 0; i < Math.Min(positions.Length, storedPositions.Length); i++)
            {
                float distance = Vector3.Distance(positions[i], storedPositions[i]);
                if (distance <= SamePlace) continue;
                moved++;
                if (distance > farthestDistance) { farthestDistance = distance; farthest = i; }
            }
            int otherCorners = 0;
            for (int i = 0; i < Math.Min(triangles.Length, storedTriangles.Length); i++)
                if (triangles[i] != storedTriangles[i]) otherCorners++;

            if (positions.Length == storedPositions.Length && triangles.Length == storedTriangles.Length && moved == 0 && otherCorners == 0)
                return null;
            return $"verts={positions.Length}(exp={storedPositions.Length}), tris={triangles.Length}(exp={storedTriangles.Length}), " +
                   $"posMismatch={moved}(maxDev={farthestDistance:E3}@{farthest}), triMismatch={otherCorners}";
        }
    }
}
