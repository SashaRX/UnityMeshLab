// VisibilityScene.cs — what the Visibility tab reads from the open scenes on the main thread: the objects to judge (a
// LODGroup is one object, judged by its first LOD that has renderers; any other renderer is one object), every triangle
// that blocks the view in world space (opaque renderers, the terrains' heightmaps), and the places the player can stand
// on, read from the baked NavMesh. The analysis runs on this copy off the main thread.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
#if MESHLAB_AI_MODULE
using UnityEngine.AI;
#endif

namespace SashaRX.UnityMeshLab
{
    /// <summary>The settings of a visibility run, kept with the tab's state.</summary>
    [Serializable]
    internal sealed class VisibilitySettings
    {
        // Metres between two places the player stands on (a grid over the NavMesh).
        public float viewpointSpacing = 3f;
        // The eye over the NavMesh; a second height (crouch, a higher camera), 0 for none.
        public float eyeHeight = 1.7f, secondEyeHeight;
        // The furthest an eye sees, 0: no limit.
        public float maxDistance = 300f;
        // Points on each object's surface, spread by area.
        public int samplesPerObject = 32;
        // An object seen at fewer than this share of its points is mostly hidden.
        public float mostlyHiddenShare = .1f;
        // A face seen from behind counts (double-sided materials, foliage).
        public bool backFaces;
        // Alpha-cutout materials (render queue 2450–2999) block the view; transparent ones (3000+) never do.
        public bool cutoutOccludes;
        public bool terrainOccludes = true;
        public bool staticOnly;
        public int layers = ~0;
        // More places than this and the spacing is widened until they fit.
        public int maxViewpoints = 40000;

        public VisibilitySettings Clone() => (VisibilitySettings)MemberwiseClone();
    }

    /// <summary>One object judged as a whole: a LODGroup or a renderer.</summary>
    internal sealed class VisibilityTarget
    {
        public string name, path;
        public GameObject gameObject;
        // Every renderer the object turns off with (all LODs of a LODGroup).
        public Renderer[] renderers;
        public Bounds bounds;
        public int triangleCount;
        // Triangles of the judged geometry, as indices into VisibilityScene.vertices; sampled for points.
        internal int[] triangles;
    }

    internal sealed class VisibilityScene
    {
        public Vector3[] vertices;
        // Triangles that block the view, indices into vertices.
        public int[] occluders;
        public List<VisibilityTarget> targets = new List<VisibilityTarget>();
        // Where the player stands (on the NavMesh); the eyes are above.
        public Vector3[] ground = Array.Empty<Vector3>();
        public float spacingUsed;
        public readonly List<string> notes = new List<string>();

        const int TerrainGridMax = 512;
        const float FloorBucket = 2f;

        /// <summary>Reads the open scenes. Returns null with an error when there is nothing to work on.</summary>
        public static VisibilityScene Capture(VisibilitySettings settings, out string error)
        {
            error = null;
            var scene = new VisibilityScene();
            var verts = new List<Vector3>(1 << 16);
            var occluders = new List<int>(1 << 16);
            var handled = new HashSet<Renderer>();
            var unreadable = new List<string>();
            Mesh baked = null;
            try
            {
                using (ProbeMeshReader.Session())
                {
                    var groups = new List<LODGroup>();
                    var renderers = new List<Renderer>();
                    var terrains = new List<Terrain>();
                    for (int s = 0; s < SceneManager.sceneCount; s++)
                    {
                        var loaded = SceneManager.GetSceneAt(s);
                        if (!loaded.isLoaded) continue;
                        foreach (var root in loaded.GetRootGameObjects())
                        {
                            groups.AddRange(root.GetComponentsInChildren<LODGroup>(false));
                            renderers.AddRange(root.GetComponentsInChildren<Renderer>(false));
                            terrains.AddRange(root.GetComponentsInChildren<Terrain>(false));
                        }
                    }

                    foreach (var group in groups)
                    {
                        if (!group.enabled || !Wanted(group.gameObject, settings)) continue;
                        var lods = group.GetLODs();
                        var all = new List<Renderer>();
                        Renderer[] judged = null;
                        foreach (var lod in lods)
                        {
                            var valid = new List<Renderer>();
                            foreach (var r in lod.renderers)
                                if (Renderable(r) && !all.Contains(r)) { all.Add(r); valid.Add(r); }
                            if (judged == null && valid.Count > 0) judged = valid.ToArray();
                        }
                        if (judged == null) continue;
                        foreach (var r in all) handled.Add(r);
                        var target = new VisibilityTarget
                        {
                            name = group.name, path = PathOf(group.transform), gameObject = group.gameObject, renderers = all.ToArray(),
                        };
                        AddTarget(scene, target, judged, settings, verts, occluders, unreadable, ref baked);
                    }

                    foreach (var r in renderers)
                    {
                        if (handled.Contains(r) || !Renderable(r) || !Wanted(r.gameObject, settings)) continue;
                        var target = new VisibilityTarget
                        {
                            name = r.name, path = PathOf(r.transform), gameObject = r.gameObject, renderers = new[] { r },
                        };
                        AddTarget(scene, target, target.renderers, settings, verts, occluders, unreadable, ref baked);
                    }

                    if (settings.terrainOccludes)
                        foreach (var terrain in terrains)
                            if (terrain.enabled && terrain.terrainData != null)
                                AddTerrain(terrain, verts, occluders);
                }
            }
            finally
            {
                if (baked != null) UnityEngine.Object.DestroyImmediate(baked);
            }

            if (unreadable.Count > 0)
                scene.notes.Add($"{unreadable.Count} object(s) skipped, their meshes cannot be read: " +
                    string.Join(", ", unreadable.GetRange(0, Math.Min(5, unreadable.Count))) + (unreadable.Count > 5 ? ", …" : ""));
            scene.vertices = verts.ToArray();
            scene.occluders = occluders.ToArray();
            if (scene.targets.Count == 0)
            {
                error = "No renderers to judge in the open scenes (check Layers and Static only).";
                return null;
            }

            scene.ground = Viewpoints(settings, scene, out error);
            if (scene.ground == null) return null;
            return scene;
        }

        static bool Renderable(Renderer r)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) return false;
            if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) return false;
            if (r is MeshRenderer) { var f = r.GetComponent<MeshFilter>(); return f != null && f.sharedMesh != null; }
            return r is SkinnedMeshRenderer skinned && skinned.sharedMesh != null;
        }

        static bool Wanted(GameObject go, VisibilitySettings settings)
        {
            if (go.CompareTag("EditorOnly") || (go.hideFlags & HideFlags.HideInHierarchy) != 0) return false;
            if ((settings.layers & (1 << go.layer)) == 0) return false;
            return !settings.staticOnly || go.isStatic;
        }

        static void AddTarget(VisibilityScene scene, VisibilityTarget target, Renderer[] judged, VisibilitySettings settings,
            List<Vector3> verts, List<int> occluders, List<string> unreadable, ref Mesh baked)
        {
            var own = new List<int>();
            bool any = false;
            Bounds bounds = default;
            foreach (var r in judged)
            {
                Vector3[] local;
                int[][] submeshes;
                Matrix4x4 matrix = r.transform.localToWorldMatrix;
                try
                {
                    if (r is SkinnedMeshRenderer skinned)
                    {
                        // The pose as it stands in the editor, in the renderer's own space (scale included by the matrix).
                        if (baked == null) baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                        skinned.BakeMesh(baked, true);
                        local = baked.vertices;
                        submeshes = new int[baked.subMeshCount][];
                        for (int s = 0; s < submeshes.Length; s++)
                            submeshes[s] = baked.GetTopology(s) == MeshTopology.Triangles ? baked.GetTriangles(s) : Array.Empty<int>();
                        matrix = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                    }
                    else
                    {
                        (local, submeshes) = ProbeMeshReader.Read(r.GetComponent<MeshFilter>().sharedMesh);
                    }
                }
                catch (InvalidOperationException)
                {
                    unreadable.Add(r.name);
                    continue;
                }
                if (local.Length == 0) continue;

                // A mirrored transform flips the winding (Unity renders it the other way round): the faces' order is swapped
                // back so the sampled normals face out. BakeMesh's scale keeps the sign of the renderer's own scale.
                bool mirrored = r.transform.localToWorldMatrix.determinant < 0f;
                int first = verts.Count;
                foreach (var v in local) verts.Add(matrix.MultiplyPoint3x4(v));
                var materials = r.sharedMaterials;
                for (int s = 0; s < submeshes.Length; s++)
                {
                    var tris = submeshes[s];
                    if (tris.Length < 3) continue;
                    var material = materials.Length == 0 ? null : materials[Math.Min(s, materials.Length - 1)];
                    bool blocks = Blocks(material, settings);
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        int a = first + tris[i], b = first + tris[i + 1], c = first + tris[i + 2];
                        if (mirrored) (b, c) = (c, b);
                        own.Add(a); own.Add(b); own.Add(c);
                        if (blocks) { occluders.Add(a); occluders.Add(b); occluders.Add(c); }
                    }
                }
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (own.Count == 0) return;
            target.triangles = own.ToArray();
            target.triangleCount = own.Count / 3;
            target.bounds = bounds;
            scene.targets.Add(target);
        }

        static bool Blocks(Material material, VisibilitySettings settings)
        {
            if (material == null) return true;
            int queue = material.renderQueue;
            if (queue >= (int)RenderQueue.Transparent) return false;
            if (queue >= (int)RenderQueue.AlphaTest) return settings.cutoutOccludes;
            return true;
        }

        // The heightmap at most TerrainGridMax quads a side; each vertex takes the lowest height around it so a coarser
        // terrain never rises over what lies on the real one (a wrong "hidden" costs more than a wrong "visible").
        static void AddTerrain(Terrain terrain, List<Vector3> verts, List<int> occluders)
        {
            var data = terrain.terrainData;
            int res = data.heightmapResolution;
            if (res < 2) return;
            var heights = data.GetHeights(0, 0, res, res);
            int step = Mathf.Max(1, Mathf.CeilToInt((res - 1) / (float)TerrainGridMax));
            int n = (res - 1) / step + 1;
            if ((n - 1) * step < res - 1) n++;
            Vector3 size = data.size, origin = terrain.GetPosition();
            // Holes: true where the terrain is solid, one per heightmap cell.
            var solid = data.GetHoles(0, 0, res - 1, res - 1);
            int first = verts.Count;
            int half = step / 2;
            for (int z = 0; z < n; z++)
            {
                int hz = Mathf.Min(z * step, res - 1);
                for (int x = 0; x < n; x++)
                {
                    int hx = Mathf.Min(x * step, res - 1);
                    float low = float.MaxValue;
                    for (int dz = Mathf.Max(0, hz - half); dz <= Mathf.Min(res - 1, hz + half); dz++)
                        for (int dx = Mathf.Max(0, hx - half); dx <= Mathf.Min(res - 1, hx + half); dx++)
                            low = Mathf.Min(low, heights[dz, dx]);
                    verts.Add(origin + new Vector3(hx / (float)(res - 1) * size.x, low * size.y, hz / (float)(res - 1) * size.z));
                }
            }
            for (int z = 0; z + 1 < n; z++)
                for (int x = 0; x + 1 < n; x++)
                {
                    // A quad over any hole is left out (a coarser quad can only see more, never less).
                    if (AnyHole(solid, z * step, Mathf.Min((z + 1) * step, res - 1), x * step, Mathf.Min((x + 1) * step, res - 1)))
                        continue;
                    int a = first + z * n + x, b = a + 1, c = a + n, d = c + 1;
                    occluders.Add(a); occluders.Add(c); occluders.Add(b);
                    occluders.Add(b); occluders.Add(c); occluders.Add(d);
                }
        }

        // The baked NavMesh's triangles; false with the reason when there are none or the AI module is off.
        static bool ReadNavMesh(out Vector3[] vertices, out int[] indices, out string error)
        {
#if MESHLAB_AI_MODULE
            var navMesh = NavMesh.CalculateTriangulation();
            vertices = navMesh.vertices;
            indices = navMesh.indices;
            error = vertices == null || indices == null || indices.Length < 3
                ? "The open scenes have no baked NavMesh: bake one (Window ▸ AI ▸ Navigation) so the tab knows where the player can stand."
                : null;
#else
            vertices = null;
            indices = null;
            error = "Unity's AI module (com.unity.modules.ai) is off in this project: the tab needs the NavMesh to know where the player can stand.";
#endif
            return error == null;
        }

        static bool AnyHole(bool[,] solid, int z0, int z1, int x0, int x1)
        {
            for (int z = z0; z < z1; z++)
                for (int x = x0; x < x1; x++)
                    if (!solid[z, x]) return true;
            return false;
        }

        // Places on the NavMesh on a world grid of the spacing (one per cell and floor), a triangle smaller than a cell
        // giving its centre; the spacing is widened while there are more than the settings allow.
        static Vector3[] Viewpoints(VisibilitySettings settings, VisibilityScene scene, out string error)
        {
            if (!ReadNavMesh(out var vertices, out var indices, out error))
                return null;
            float spacing = Mathf.Max(.25f, settings.viewpointSpacing);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var points = GridOnTriangles(vertices, indices, spacing, settings.maxViewpoints);
                if (points != null)
                {
                    scene.spacingUsed = spacing;
                    if (spacing > settings.viewpointSpacing + 1e-4f)
                        scene.notes.Add($"The NavMesh gave more than {settings.maxViewpoints} places at {settings.viewpointSpacing:0.##} m; spacing widened to {spacing:0.##} m.");
                    return points;
                }
                spacing *= 1.5f;
            }
            error = "The NavMesh is too large for the place limit even at a wide spacing.";
            return null;
        }

        internal static Vector3[] GridOnTriangles(Vector3[] vertices, int[] indices, float spacing, int limit)
        {
            var cells = new Dictionary<(int, int, int), Vector3>();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
                bool any = false;
                float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float minZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), maxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                for (int gx = Mathf.CeilToInt(minX / spacing - .5f); (gx + .5f) * spacing <= maxX; gx++)
                    for (int gz = Mathf.CeilToInt(minZ / spacing - .5f); (gz + .5f) * spacing <= maxZ; gz++)
                    {
                        float px = (gx + .5f) * spacing, pz = (gz + .5f) * spacing;
                        if (!OnTriangleXZ(a, b, c, px, pz, out float y)) continue;
                        any = true;
                        var key = (gx, Mathf.FloorToInt(y / FloorBucket), gz);
                        if (!cells.ContainsKey(key))
                        {
                            cells[key] = new Vector3(px, y, pz);
                            if (cells.Count > limit) return null;
                        }
                    }
                if (any) continue;
                var centre = (a + b + c) / 3f;
                var small = (Mathf.FloorToInt(centre.x / spacing), Mathf.FloorToInt(centre.y / FloorBucket), Mathf.FloorToInt(centre.z / spacing));
                if (!cells.ContainsKey(small))
                {
                    cells[small] = centre;
                    if (cells.Count > limit) return null;
                }
            }
            var result = new Vector3[cells.Count];
            cells.Values.CopyTo(result, 0);
            return result;
        }

        static bool OnTriangleXZ(Vector3 a, Vector3 b, Vector3 c, float x, float z, out float y)
        {
            y = 0f;
            float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
            if (Mathf.Abs(d) < 1e-8f) return false;
            float u = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / d;
            float v = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / d;
            float w = 1f - u - v;
            if (u < 0f || v < 0f || w < 0f) return false;
            y = u * a.y + v * b.y + w * c.y;
            return true;
        }

        internal static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}
