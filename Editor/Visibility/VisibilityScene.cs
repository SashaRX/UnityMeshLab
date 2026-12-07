// VisibilityScene.cs — what the Visibility tab reads from the open scenes on the main thread: the objects to judge (a
// LODGroup is one object, judged by its first LOD that has renderers; any other renderer is one object), every triangle
// that blocks the view in world space (opaque renderers, the terrains' heightmaps), and the places the player can stand
// on, read from the NavMesh as the Light Probes tab reads it. The analysis runs on this copy off the main thread.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The settings of a visibility run, kept with the tab's state.</summary>
    [Serializable]
    internal sealed class VisibilitySettings
    {
        // Metres between two places the player stands on (a grid over the NavMesh); with denserAtEdges, in the open.
        public float viewpointSpacing = 3f;
        // Places denser at the walking's edges (walls, corners, doorways, ledges), edgeSpacing apart there, the gap growing
        // to viewpointSpacing away from them (VisibilityPlaces). Off: one grid of viewpointSpacing.
        public bool denserAtEdges = true;
        public float edgeSpacing = 1f;
        // The standing eye over the NavMesh; a crouching eye; the standing eye raised by a jump. 0: no crouch, no jump.
        // The jump as the game's controller makes it: 4 m/s up against gravity 10 m/s² tops at 0.8 m.
        public float eyeHeight = 1.7f, crouchEyeHeight = 1f, jumpHeight = .8f;
        // The player's radius in a NavMesh built from the colliders (the controller's capsule, 0.45 m): a passage narrower
        // than twice it is not walked, a ledge or a box top narrower is not stood on.
        public float playerRadius = .45f;
        // The furthest an eye sees, 0: no limit.
        public float maxDistance = 300f;
        // Points on each object's surface, spread by area.
        public int samplesPerObject = 32;
        // An object seen at fewer than this share of its points is mostly hidden.
        public float mostlyHiddenShare = .1f;
        // A face seen from behind counts (double-sided materials, foliage).
        public bool backFaces;
        // Alpha-cutout materials (VisibilityCutout.IsCutout: the alpha-test queue, a clip switch or keyword) block the view
        // but where their texture's alpha is under the cutoff; off, they never block. Transparent ones (3000+) never do.
        public bool cutoutOccludes = true;
        public bool terrainOccludes = true;
        public bool staticOnly;
        public int layers = ~0;
        // More places than this and the spacing is widened until they fit.
        public int maxViewpoints = 40000;
        // Doors stand open: an object whose name or a parent's has a word starting with one of doorWords ("Door_01", "Gate"),
        // or that carries a component of Project Settings' Probe at Centre list (a network door), blocks neither the view nor
        // the walk of a NavMesh built from the colliders. It is still judged.
        public bool doorsOpen = true;
        public List<string> doorWords = new List<string> { "door", "gate" };
        // Glass does not block the view: Project Settings' glass words and transparent materials, and a material set up as
        // transparent (URP / HDRP surface, RenderType tag) whatever its render queue.
        public bool glassClear = true;
        // The views from the eyes rendered on the GPU first (VisibilityRaster) choose which eyes get rays first;
        // all remaining eyes are checked before an object is called hidden. Off, or without compute shaders: rays alone.
        public bool render = true;
        // Pixels a side of each of the six views of an eye.
        public int renderSize = 256;
        // A level's own NavMesh (a bots' A* graph, a bake) often stops at a building's door: the rooms past it, walked on a
        // NavMesh built from the colliders with the doors open, are added where they join the level's walking.
        public bool walkIntoRooms = true;
        // Parkour: the player also gets onto what a NavMesh built from the colliders walks but no walk reaches (a box, a
        // ledge, a roof, the next roof over a gap): climbing up to climbHeight, jumping across up to jumpGap, dropping down
        // up to dropHeight from where the player already is, again from each place so reached (VisibilityScene.Climbed).
        // The level's unwalkable part stays out.
        public bool parkour = true;
        // Defaults from the game's controller (FPSControllerSettings_Generic, Player health): warp (mantle) up to 2.1 m; a jump
        // of 4 m/s against gravity 10 m/s² stays 0.8 s in the air, 4.4 m at a 5.5 m/s sprint; a fall faster than 9 m/s (4 m)
        // hurts.
        public float climbHeight = 2.1f, jumpGap = 4f, dropHeight = 4f;

        public VisibilitySettings Clone()
        {
            var copy = (VisibilitySettings)MemberwiseClone();
            copy.doorWords = doorWords == null ? new List<string>() : new List<string>(doorWords);
            return copy;
        }
    }

    /// <summary>Where the player walks, as a run reads it for its settings: the walkable triangles and how they were found.</summary>
    internal sealed class VisibilityWalking
    {
        public Vector3[] vertices = Array.Empty<Vector3>();
        public int[] indices = Array.Empty<int>();
        public readonly List<string> notes = new List<string>();
        // The settings it was read for, as Key words them.
        public string key;

        // The settings the walking depends on: the region's objects, the player's lowest pose and radius, the rooms behind doors, the doors,
        // the parkour reach.
        internal static string Key(VisibilitySettings s) => string.Join("|", s.layers, s.staticOnly, s.walkIntoRooms, s.doorsOpen,
            s.doorWords == null ? "" : string.Join(",", s.doorWords), s.eyeHeight.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            s.crouchEyeHeight.ToString("R", System.Globalization.CultureInfo.InvariantCulture), s.parkour,
            s.playerRadius.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            s.climbHeight.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            s.jumpGap.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            s.dropHeight.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>One object judged as a whole: a LODGroup or a renderer.</summary>
    internal sealed class VisibilityTarget
    {
        public string name, path;
        public GameObject gameObject;
        // Every renderer the object turns off with (all LODs of a LODGroup).
        public Renderer[] renderers;
        // The renderers whose geometry was judged (a LODGroup's first LOD with any renderable, wanted renderer).
        public Renderer[] judged;
        public Bounds bounds;
        public int triangleCount;
        // Triangles of the judged geometry, as indices into VisibilityScene.vertices; sampled for points.
        internal int[] triangles;
        // The judged geometry's vertices are VisibilityScene.vertices[vertexStart, vertexEnd).
        internal int vertexStart, vertexEnd;
        // Some of the judged triangles do not block the view (glass, an open door): a render, which draws only blocking ones,
        // can miss it.
        internal bool seeThrough;
    }

    internal sealed partial class VisibilityScene
    {
        public Vector3[] vertices;
        // Triangles that block the view, indices into vertices.
        public int[] occluders;
        // The holes of the blocking triangles drawn with a cutout material, per triangle of occluders; null: none has any.
        public TriangleAlphaClip clip;
        public List<VisibilityTarget> targets = new List<VisibilityTarget>();
        // Where the player stands (on the NavMesh); the eyes are above.
        public Vector3[] ground = Array.Empty<Vector3>();
        // Every place of the fine grid ground was picked from, one per grid column and storey (null: ground itself), and
        // that grid's spacing: what the under-the-ground check reads.
        public Vector3[] floor;
        public float floorSpacing;
        // The eyes of the run over the places (standing, crouching, jumping): a result's seenFrom indexes them. Kept by
        // ReleaseGeometry.
        public Vector3[] eyes = Array.Empty<Vector3>();
        public float spacingUsed;
        public readonly List<string> notes = new List<string>();

        const int TerrainGridMax = 512;

        /// <summary>
        /// Drops what only the calculation reads (the scene's triangles, the targets' faces): a kept result lists, paints and
        /// turns off without them, and a level's copy runs to hundreds of megabytes.
        /// </summary>
        internal void ReleaseGeometry()
        {
            vertices = Array.Empty<Vector3>();
            occluders = Array.Empty<int>();
            clip = null;
            foreach (var target in targets) target.triangles = Array.Empty<int>();
            floor = null;
        }

        /// <summary>Reads the open scenes. Returns null with an error when there is nothing to work on.</summary>
        public static VisibilityScene Capture(VisibilitySettings settings, out string error) => Capture(settings, null, out error);

        /// <summary>
        /// As Capture; walking, when given, is the walking read for these settings since the scenes last changed (the tab's
        /// preview), and is not read again.
        /// </summary>
        internal static VisibilityScene Capture(VisibilitySettings settings, VisibilityWalking walking, out string error)
        {
            var reading = new Reading(settings, walking);
            using (var objects = reading.Objects())
            {
                bool more;
                do more = objects.MoveNext();
                while (more);
            }
            reading.Walking();
            reading.Places();
            error = reading.Error;
            return reading.Scene;
        }

        /// <summary>
        /// A read of the open scenes in the pieces a job runs, so that the editor is not held meanwhile: Objects on the main
        /// thread, an object a step; Walking on the main thread in one call (a NavMesh is read or built whole); Places on any
        /// thread. Capture runs the three in one call. A piece does nothing once the read has failed (Error).
        /// </summary>
        internal sealed class Reading
        {
            readonly VisibilitySettings settings;
            readonly Reader reader;
            readonly VisibilityScene scene = new VisibilityScene();
            VisibilityWalking walking;
            // The reused mesh a skinned renderer is baked into, while Objects runs.
            Mesh baked;
            bool placed;

            internal Reading(VisibilitySettings settings, VisibilityWalking walking)
            {
                this.settings = settings;
                this.walking = walking;
                reader = new Reader(settings);
            }

            /// <summary>The scene read; null until Places ended well.</summary>
            internal VisibilityScene Scene => placed ? scene : null;

            /// <summary>Why there is nothing to work on; null while the read goes well.</summary>
            internal string Error { get; private set; }

            /// <summary>
            /// The objects' triangles, then the terrains': a step each, its value the share done. An object destroyed between
            /// two steps is left out. Dispose (also of a read given up half-way) drops the mesh cache and the baked mesh.
            /// </summary>
            internal IEnumerator<float> Objects()
            {
                var verts = new List<Vector3>(1 << 16);
                var occluders = new Blocking();
                var unreadable = new List<string>();
                try
                {
                    using (ProbeMeshReader.Session())
                    {
                        var objects = ListObjects(settings, out var terrains);
                        if (!settings.terrainOccludes) terrains.Clear();
                        float steps = Mathf.Max(1, objects.Count + terrains.Count);
                        for (int i = 0; i < objects.Count; i++)
                        {
                            AddObject(objects[i], verts, occluders, unreadable);
                            yield return (i + 1) / steps;
                        }

                        for (int t = 0; t < terrains.Count; t++)
                        {
                            if (TerrainBlocks(terrains[t])) AddTerrain(terrains[t], verts, occluders.indices);
                            yield return (objects.Count + t + 1) / steps;
                        }
                    }
                }
                finally
                {
                    if (baked != null) UnityEngine.Object.DestroyImmediate(baked);
                    baked = null;
                }

                AddNotes(scene, unreadable, reader);
                scene.vertices = verts.ToArray();
                scene.occluders = occluders.indices.ToArray();
                scene.clip = occluders.Clip(reader.cutout, verts.Count);
                if (scene.targets.Count == 0) Error = "No renderers to judge in the open scenes (check Layers and Static only).";
            }

            void AddObject(Listed listed, List<Vector3> verts, Blocking occluders, List<string> unreadable)
            {
                var go = listed.gameObject;
                if (go == null) return;
                var target = new VisibilityTarget { name = go.name, path = PathOf(go.transform), gameObject = go, renderers = listed.all };
                AddTarget(scene, target, listed.judged, listed.isTarget, reader, verts, occluders, unreadable, ref baked);
            }

            /// <summary>Where the player walks, unless the walking was given. Main thread.</summary>
            internal void Walking()
            {
                if (Error != null || walking != null) return;
                walking = ReadWalking(settings, reader, out string error);
                Error = error;
            }

            /// <summary>
            /// The places on the walking's NavMesh (VisibilityPlaces), the fine grid under them and the notes into the scene;
            /// the spacing is widened while there are more than the settings allow. Pure data, no Unity object is read: safe
            /// on a worker. Throws when cancelled.
            /// </summary>
            internal void Places(System.Threading.CancellationToken cancel = default)
            {
                if (Error != null) return;
                if (walking == null)
                {
                    Error = "Where the player walks was not read.";
                    return;
                }
                scene.notes.AddRange(walking.notes);
                var layout = VisibilityPlaces.Place(walking.vertices, walking.indices, settings, cancel);
                if (layout == null)
                {
                    Error = "The NavMesh is too large for the place limit even at a wide spacing.";
                    return;
                }
                scene.spacingUsed = layout.spacing;
                scene.floor = layout.floor;
                scene.floorSpacing = layout.edgeSpacing;
                if (layout.widened)
                    scene.notes.Add($"The NavMesh gave more than {settings.maxViewpoints} places; spacing widened to {PlaceSpacing(layout)}.");
                scene.ground = layout.places;
                placed = scene.ground != null;
            }

            // A terrain that is there to block the view (not destroyed since the objects were listed, on, with its data).
            static bool TerrainBlocks(Terrain terrain) => terrain != null && terrain.enabled && terrain.terrainData != null;
        }

        // What the capture skipped or took as see-through, as notes.
        static void AddNotes(VisibilityScene scene, List<string> unreadable, Reader reader)
        {
            if (unreadable.Count > 0)
                scene.notes.Add($"{unreadable.Count} object(s) skipped, their meshes cannot be read: " +
                    string.Join(", ", unreadable.GetRange(0, Math.Min(5, unreadable.Count))) + (unreadable.Count > 5 ? ", …" : ""));
            if (reader.doors.Count > 0)
                scene.notes.Add($"{reader.doors.Count} door(s) taken as open, they do not block the view: " + Sample(reader.doors));
            if (reader.glass.Count > 0)
                scene.notes.Add($"{reader.glass.Count} material(s) taken as glass, they do not block the view: " + Sample(reader.glass));
            var cutout = reader.cutout;
            if (cutout.cutout.Count > 0)
                scene.notes.Add(reader.settings.cutoutOccludes
                    ? $"{cutout.cutout.Count} cutout material(s), the view passes through their holes: " + Sample(cutout.cutout)
                    : $"{cutout.cutout.Count} cutout material(s) taken as see-through (Cutout blocks the view is off): " + Sample(cutout.cutout));
            if (cutout.unread.Count > 0)
                scene.notes.Add($"{cutout.unread.Count} cutout material(s) let the view through, their holes cannot be read (a texture " +
                    "that cannot be read, an atlas cell picked per object): " + Sample(cutout.unread));
        }

        // An object of the open scenes as a run takes it: a LODGroup (every LOD's renderers, judged by its first LOD with any)
        // or a renderer in no LODGroup; isTarget: judged, not only blocking (Static only).
        internal struct Listed
        {
            public GameObject gameObject;
            public Renderer[] all, judged;
            public bool isTarget;
        }

        // The open scenes' objects a run reads, in the order it reads them, and their terrains.
        static List<Listed> ListObjects(VisibilitySettings settings, out List<Terrain> terrains)
        {
            var groups = new List<LODGroup>();
            var renderers = new List<Renderer>();
            terrains = new List<Terrain>();
            foreach (var root in LoadedRoots())
            {
                groups.AddRange(root.GetComponentsInChildren<LODGroup>(false));
                renderers.AddRange(root.GetComponentsInChildren<Renderer>(false));
                terrains.AddRange(root.GetComponentsInChildren<Terrain>(false));
            }

            var listed = new List<Listed>();
            var handled = new HashSet<Renderer>();
            foreach (var group in groups)
            {
                if (!group.enabled || !Wanted(group.gameObject, settings)) continue;
                var all = new List<Renderer>();
                var judged = Lods(group, settings, all);
                if (judged == null) continue;
                foreach (var r in all) handled.Add(r);
                listed.Add(new Listed { gameObject = group.gameObject, all = all.ToArray(), judged = judged, isTarget = Judged(group.gameObject, settings) });
            }
            foreach (var r in renderers)
            {
                if (handled.Contains(r) || !Renderable(r) || !Wanted(r.gameObject, settings)) continue;
                listed.Add(new Listed { gameObject = r.gameObject, all = new[] { r }, judged = new[] { r }, isTarget = Judged(r.gameObject, settings) });
            }
            return listed;
        }

        static List<GameObject> LoadedRoots()
        {
            var roots = new List<GameObject>();
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var loaded = SceneManager.GetSceneAt(s);
                if (loaded.isLoaded) roots.AddRange(loaded.GetRootGameObjects());
            }
            return roots;
        }

        // A LODGroup's renderers into all, each once; the first LOD's with any renderable, wanted one (null: none).
        static Renderer[] Lods(LODGroup group, VisibilitySettings settings, List<Renderer> all)
        {
            Renderer[] judged = null;
            foreach (var lod in group.GetLODs())
            {
                var valid = new List<Renderer>();
                foreach (var r in lod.renderers)
                    if (Renderable(r) && Wanted(r.gameObject, settings) && !all.Contains(r)) { all.Add(r); valid.Add(r); }
                if (judged == null && valid.Count > 0) judged = valid.ToArray();
            }
            return judged;
        }

        /// <summary>
        /// Where the player walks in the open scenes for these settings: the NavMesh (ReadNavMesh), its build region set by
        /// the objects a run judges, read without their meshes. Null with an error when there is none.
        /// </summary>
        internal static VisibilityWalking ReadWalking(VisibilitySettings settings, out string error) =>
            ReadWalking(settings, new Reader(settings), out error);

        static VisibilityWalking ReadWalking(VisibilitySettings settings, Reader reader, out string error)
        {
            var region = new VisibilityScene();
            foreach (var listed in ListObjects(settings, out _))
            {
                if (!listed.isTarget) continue;
                var bounds = listed.judged[0].bounds;
                foreach (var r in listed.judged) bounds.Encapsulate(r.bounds);
                region.targets.Add(new VisibilityTarget { gameObject = listed.gameObject, bounds = bounds });
            }
            if (!ReadNavMesh(region, settings, out var vertices, out var indices, out error, walls: reader.Walls)) return null;
            var walking = new VisibilityWalking { vertices = vertices, indices = indices, key = VisibilityWalking.Key(settings) };
            walking.notes.AddRange(region.notes);
            return walking;
        }

        static string Sample(ICollection<string> names)
        {
            var first = new List<string>(names);
            if (first.Count > 5) first.RemoveRange(5, first.Count - 5);
            return string.Join(", ", first) + (names.Count > 5 ? ", …" : "");
        }

        /// <summary>What a run takes as open (doors) and clear (glass), read once per object and material.</summary>
        sealed class Reader
        {
            public readonly VisibilitySettings settings;
            readonly ProbeSceneRules rules = ProbeSceneRules.Project;
            readonly Dictionary<Transform, bool> open = new Dictionary<Transform, bool>();
            readonly Dictionary<Material, bool> clear = new Dictionary<Material, bool>();
            // The cutout materials' masks, read as they are met.
            public readonly VisibilityCutout cutout = new VisibilityCutout();
            // Names for the notes: the doors' objects, the glass materials.
            public readonly SortedSet<string> doors = new SortedSet<string>(StringComparer.Ordinal), glass = new SortedSet<string>(StringComparer.Ordinal);

            public Reader(VisibilitySettings settings) { this.settings = settings; }

            /// <summary>Whether the object is (part of) a door that stands open: it or a parent is named or marked as one.</summary>
            public bool Open(Transform transform)
            {
                if (!settings.doorsOpen || transform == null) return false;
                if (open.TryGetValue(transform, out bool known)) return known;
                bool result;
                if (NamedDoor(transform.name) || rules.IsCentreObject(transform.gameObject))
                {
                    result = true;
                    doors.Add(transform.name);
                }
                else result = Open(transform.parent);
                open[transform] = result;
                return result;
            }

            // A word of the name (split at separators, case changes and digits: "SM_DoorLeft_01" is SM Door Left 01) starts with
            // a door word, case ignored: "Doors", "Doorway"; "Indoor" does not.
            bool NamedDoor(string name)
            {
                if (settings.doorWords == null || settings.doorWords.Count == 0) return false;
                foreach (var word in MeshNaming.ParseTags(name).Words)
                    foreach (var door in settings.doorWords)
                        if (!string.IsNullOrWhiteSpace(door) && word.StartsWith(door.Trim(), StringComparison.OrdinalIgnoreCase))
                            return true;
                return false;
            }

            /// <summary>
            /// How the material's triangles block the view: VisibilityCutout.Solid, VisibilityCutout.Clear, or the mask of a
            /// cutout material (an index into cutout's masks).
            /// </summary>
            public int Surface(Material material)
            {
                if (material == null) return VisibilityCutout.Solid;
                if (!clear.TryGetValue(material, out bool isGlass))
                {
                    isGlass = settings.glassClear && (rules.IsGlass(material) || SetUpTransparent(material));
                    clear[material] = isGlass;
                    if (isGlass) glass.Add(material.name);
                }
                if (isGlass || material.renderQueue >= (int)RenderQueue.Transparent) return VisibilityCutout.Clear;
                if (!VisibilityCutout.IsCutout(material)) return VisibilityCutout.Solid;
                if (settings.cutoutOccludes) return cutout.Mask(material);
                cutout.cutout.Add(material.name);
                return VisibilityCutout.Clear;
            }

            // A material the pipeline draws as transparent whatever queue it was given: URP's _Surface 1, HDRP's _SurfaceType 1,
            // or a "Transparent" RenderType tag.
            static bool SetUpTransparent(Material material)
            {
                if (material.HasProperty("_Surface") && material.GetFloat("_Surface") > .5f) return true;
                if (material.HasProperty("_SurfaceType") && material.GetFloat("_SurfaceType") > .5f) return true;
                return string.Equals(material.GetTag("RenderType", false, ""), "Transparent", StringComparison.OrdinalIgnoreCase);
            }

            /// <summary>Whether a collider of the scene stops the player in a NavMesh built from the colliders: not an open door's.</summary>
            public bool Walls(Collider collider) => !Open(collider.transform);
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
            return (settings.layers & (1 << go.layer)) != 0;
        }

        // Static only chooses what is judged; a moving object still blocks the view.
        static bool Judged(GameObject go, VisibilitySettings settings) => !settings.staticOnly || go.isStatic;

        // The blocking triangles as they are read: their vertex indices, the mask of each (VisibilityCutout.Solid for none),
        // and the UVs of the vertices of a cutout material's triangles (zero elsewhere).
        sealed class Blocking
        {
            public readonly List<int> indices = new List<int>(1 << 16);
            readonly List<int> maskOf = new List<int>(1 << 14);
            readonly List<Vector2> uvs = new List<Vector2>();

            public void Add(int a, int b, int c, int mask)
            {
                // Triangles added without a mask (a terrain's) are solid.
                while (maskOf.Count < indices.Count / 3) maskOf.Add(VisibilityCutout.Solid);
                indices.Add(a); indices.Add(b); indices.Add(c);
                maskOf.Add(mask);
            }

            /// <summary>The UVs of vertices [first, first + uv.Length).</summary>
            public void SetUvs(int first, Vector2[] uv)
            {
                while (uvs.Count < first) uvs.Add(Vector2.zero);
                for (int i = 0; i < uv.Length; i++)
                    if (first + i < uvs.Count) uvs[first + i] = uv[i];
                    else uvs.Add(uv[i]);
            }

            public TriangleAlphaClip Clip(VisibilityCutout cutout, int vertexCount)
            {
                if (cutout.MaskCount == 0) return null;
                while (maskOf.Count < indices.Count / 3) maskOf.Add(VisibilityCutout.Solid);
                while (uvs.Count < vertexCount) uvs.Add(Vector2.zero);
                return cutout.Clip(maskOf.ToArray(), uvs.ToArray());
            }
        }

        // An object that is not judged only adds its blocking triangles.
        static void AddTarget(VisibilityScene scene, VisibilityTarget target, Renderer[] judged, bool isTarget, Reader reader,
            List<Vector3> verts, Blocking occluders, List<string> unreadable, ref Mesh baked)
        {
            target.judged = judged;
            var own = new List<int>();
            int vertexStart = verts.Count;
            bool any = false, seeThrough = false;
            Bounds bounds = default;
            foreach (var r in judged)
            {
                // Destroyed since the objects were listed: a read in steps lets the editor change the scene between two.
                if (r == null || !AddRenderer(r, reader, verts, occluders, own, unreadable, ref baked, ref seeThrough)) continue;
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (own.Count == 0 || !isTarget) return;
            target.triangles = own.ToArray();
            target.triangleCount = own.Count / 3;
            target.bounds = bounds;
            target.vertexStart = vertexStart;
            target.vertexEnd = verts.Count;
            target.seeThrough = seeThrough;
            scene.targets.Add(target);
        }

        // One renderer's vertices in world space, its triangles into own and the blocking ones with their masks; false when
        // it has none or its mesh cannot be read. seeThrough is set when a submesh does not block.
        static bool AddRenderer(Renderer r, Reader reader, List<Vector3> verts, Blocking occluders, List<int> own,
            List<string> unreadable, ref Mesh baked, ref bool seeThrough)
        {
            Vector3[] local;
            int[][] submeshes;
            try
            {
                (local, submeshes) = ReadRenderer(r, ref baked);
            }
            catch (InvalidOperationException)
            {
                unreadable.Add(r.name);
                return false;
            }
            if (local.Length == 0) return false;

            // A mirrored transform flips the winding (Unity renders it the other way round): the faces' order is swapped
            // back so the sampled normals face out. BakeMesh's scale keeps the sign of the renderer's own scale.
            Matrix4x4 matrix = r.transform.localToWorldMatrix;
            bool mirrored = matrix.determinant < 0f;
            int first = verts.Count;
            foreach (var v in local) verts.Add(matrix.MultiplyPoint3x4(v));
            var materials = r.sharedMaterials;
            bool open = reader.Open(r.transform);
            // The UVs are read for the first cutout submesh; without them its holes are not known, and its cutout triangles let
            // the view through, as with cutout off.
            int uvs = 0;
            for (int s = 0; s < submeshes.Length; s++)
            {
                var tris = submeshes[s];
                if (tris.Length < 3) continue;
                var surfaces = open ? ClearOnly : SubmeshSurfaces(materials, s, submeshes.Length, reader);
                if (surfaces[0] >= 0 && uvs == 0) uvs = ReadUvs(r, baked, first, local.Length, occluders) ? 1 : -1;
                if (surfaces[0] >= 0 && uvs < 0) surfaces = ClearOnly;
                if (surfaces[0] == VisibilityCutout.Clear) seeThrough = true;
                AddSubmesh(tris, first, mirrored, surfaces, own, occluders);
            }
            return true;
        }

        /// <summary>
        /// A renderer's triangles in its local space: a MeshRenderer's mesh as it is, a skinned one in the pose its bones stand
        /// in now. baked is the reused mesh a skinned renderer is baked into. Throws InvalidOperationException for a mesh that
        /// cannot be read.
        /// </summary>
        internal static (Vector3[] local, int[][] submeshes) ReadRenderer(Renderer r, ref Mesh baked)
        {
            if (!(r is SkinnedMeshRenderer skinned))
                return ProbeMeshReader.Read(r.GetComponent<MeshFilter>().sharedMesh);
            // The pose as it stands in the editor. useScale: true compensates the renderer's scale (Unity 6: "the baked Mesh is
            // the same size as the original"), so the vertices are in the renderer's local space and the full localToWorld
            // matrix (parent scale and mirroring included) places them, as for a MeshRenderer. SkinnedMeshPose.Bake: in edit mode a plain
            // BakeMesh can return the last evaluated pose, not the bones' current one.
            if (baked == null) baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            SkinnedMeshPose.Bake(skinned, baked);
            var submeshes = new int[baked.subMeshCount][];
            for (int s = 0; s < submeshes.Length; s++)
                submeshes[s] = baked.GetTopology(s) == MeshTopology.Triangles ? baked.GetTriangles(s) : Array.Empty<int>();
            return (baked.vertices, submeshes);
        }

        static readonly int[] ClearOnly = { VisibilityCutout.Clear };

        // A submesh's triangles into the object's own and, for each surface but Clear, the blocking ones with its mask: a
        // submesh drawn by two cutout materials blocks where either draws it.
        static void AddSubmesh(int[] tris, int first, bool mirrored, int[] surfaces, List<int> own, Blocking occluders)
        {
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int a = first + tris[i], b = first + tris[i + 1], c = first + tris[i + 2];
                if (mirrored) (b, c) = (c, b);
                own.Add(a); own.Add(b); own.Add(c);
                foreach (int surface in surfaces)
                    if (surface != VisibilityCutout.Clear) occluders.Add(a, b, c, surface);
            }
        }

        // The renderer's first UV channel for its vertices from first on (a skinned one's from its baked pose); false when
        // it has none.
        static bool ReadUvs(Renderer r, Mesh baked, int first, int count, Blocking occluders)
        {
            Vector2[] uv;
            if (r is SkinnedMeshRenderer) uv = baked != null ? baked.uv : Array.Empty<Vector2>();
            else uv = ProbeMeshReader.ReadUv0(r.GetComponent<MeshFilter>().sharedMesh);
            if (uv.Length != count) return false;
            occluders.SetUvs(first, uv);
            return true;
        }

        // How a submesh blocks: Solid, Clear, or its masks. Materials past the last submesh draw it again (Unity's
        // multi-pass): the last submesh blocks where any of them draws it (Solid if one is, else each mask, else Clear).
        static int[] SubmeshSurfaces(Material[] materials, int submesh, int submeshCount, Reader reader)
        {
            if (materials.Length == 0) return new[] { VisibilityCutout.Solid };
            if (submesh >= materials.Length) return new[] { reader.Surface(materials[materials.Length - 1]) };
            if (submesh < submeshCount - 1) return new[] { reader.Surface(materials[submesh]) };
            var masks = new List<int>();
            for (int m = submesh; m < materials.Length; m++)
            {
                int next = reader.Surface(materials[m]);
                if (next == VisibilityCutout.Solid) return new[] { next };
                if (next >= 0 && !masks.Contains(next)) masks.Add(next);
            }
            return masks.Count > 0 ? masks.ToArray() : ClearOnly;
        }

        // The heightmap at most TerrainGridMax quads a side; each vertex takes the lowest height of every quad it is a corner
        // of, so each coarse quad lies under the real terrain everywhere in it (a wrong "hidden" costs more than a wrong
        // "visible").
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
            int reach = step;
            for (int z = 0; z < n; z++)
            {
                int hz = Mathf.Min(z * step, res - 1);
                for (int x = 0; x < n; x++)
                {
                    int hx = Mathf.Min(x * step, res - 1);
                    float low = float.MaxValue;
                    for (int dz = Mathf.Max(0, hz - reach); dz <= Mathf.Min(res - 1, hz + reach); dz++)
                        for (int dx = Mathf.Max(0, hx - reach); dx <= Mathf.Min(res - 1, hx + reach); dx++)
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

        internal delegate List<ProbeTriangle> CaptureSceneNavMesh(Scene scene, out string source);

        // CaptureLevel chooses a scene's A* graph in an additive setup, or Unity/A* for a single scene. A scene with neither
        // builds its own walking, regardless of what another scene supplied. Visibility judges ALL open scenes, so it also
        // keeps the global Unity NavMesh once: unlike a one-scene probe run it need not assign those triangles to a scene.
        internal static bool ReadNavMesh(VisibilityScene scene, VisibilitySettings settings, out Vector3[] vertices, out int[] indices,
            out string error, CaptureSceneNavMesh captureLevel = null, Func<Collider, bool> walls = null)
        {
            vertices = null;
            indices = null;
            var triangles = new List<ProbeTriangle>();
            // Unity's baked NavMesh of every open scene, read once: an additive scene's own capture leaves it out.
            var baked = new List<ProbeTriangle>();
            if (SceneManager.sceneCount > 1)
            {
                baked.AddRange(ProbeNavMeshCapture.Capture(new Bounds(Vector3.zero, Vector3.one * 1e7f)));
                triangles.AddRange(baked);
                if (triangles.Count > 0)
                    scene.notes.Add("Places read from Unity's baked NavMesh of the open scenes.");
            }

            var rules = ProbeSceneRules.Project;
            // The lowest pose the player takes: a passage only crouched through is walked too.
            float pose = settings.crouchEyeHeight > .05f ? Mathf.Min(settings.eyeHeight, settings.crouchEyeHeight) : settings.eyeHeight;
            var walk = new ProbeOutdoorSettings { PoseHeight = Mathf.Max(.5f, pose), AgentRadius = Mathf.Max(.05f, settings.playerRadius) };
            // A collider the room build kept as a wall, the same test: it stops the player on any layer (Ignore Raycast too),
            // is not in an excluded area, and is not open (a door).
            var references = new Dictionary<Scene, (Transform root, ProbeSceneRules rules)>();
            bool Blocks(Collider collider)
            {
                var owner = collider.gameObject.scene;
                if (!references.TryGetValue(owner, out var reference))
                {
                    var own = rules.ForScene(owner);
                    references[owner] = reference = (ProbeSceneCapture.ReferenceRoot(owner, own), own);
                }
                return ProbeColliderCapture.StopsPlayer(collider, reference.root, reference.rules.playerLayer)
                    && !(reference.rules.Areas != null && reference.rules.Areas.IsExcluded(collider.transform))
                    && (walls == null || walls(collider));
            }
            // Every scene's floors a NavMesh built from the colliders walks, and every level's unwalkable part: what parkour
            // climbs onto, and what it never does.
            var climbing = new List<ProbeTriangle>();
            var climbingUnwalkable = new List<ProbeTriangle>();
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var each = SceneManager.GetSceneAt(s);
                if (!each.isLoaded) continue;
                // The level's unwalkable part, read only from its own NavMesh (a capture passed in has none).
                var unwalkable = new List<ProbeTriangle>();
                string source;
                var local = captureLevel != null ? captureLevel(each, out source) : ProbeNavMeshCapture.CaptureLevel(each, out source, unwalkable);
                // Every level's unwalkable part stays out of parkour, also one from a scene that adds no floors of its own.
                climbingUnwalkable.AddRange(unwalkable);
                bool built = false;
                // Everything a NavMesh built from the colliders walks, reached or not: what parkour climbs onto.
                List<ProbeTriangle> climbable = null;
                // A scene whose region the baked NavMesh already covers keeps its authored bounds: no NavMesh is built from its
                // colliders past where its own bake lets the player walk.
                if (local.Count == 0 && ProbeNavMeshCapture.Available && !HasOwnBake(each)
                    && NavigationRegion(scene, each, out var region) && !Covers(baked, region))
                {
                    climbable = ProbeNavMeshCapture.Build(each, region, rules.ForScene(each), ProbeNavMeshCapture.AgentFor(walk), walls);
                    local = ProbeNavMeshCapture.KeepGround(climbable, walk.GroundShare, out _, walk.MaxRaisedFloor);
                    // A graph whose nodes are all unwalkable gives no places, and the built walking stays off them too.
                    if (unwalkable.Count > 0) local = OffUnwalkable(local, unwalkable);
                    source = "a NavMesh built for the player from the colliders";
                    built = true;
                }
                if (local.Count > 0)
                {
                    triangles.AddRange(local);
                    scene.notes.Add($"Places in {each.name} read from {source}.");
                }
                var reach = new List<ProbeTriangle>(local);
                if (!built) reach.AddRange(baked);
                // The scene's own walking, or with other scenes open the global bake (no triangle says its scene), is
                // extended into the rooms behind its doors, and climbed from.
                if (!built && (settings.walkIntoRooms || settings.parkour) && (local.Count > 0 || baked.Count > 0)
                    && ProbeNavMeshCapture.Available && NavigationRegion(scene, each, out var rooms))
                {
                    // Every open scene's colliders block: a building of another scene stops this one's walking at its walls.
                    climbable = ProbeNavMeshCapture.Build(each, rooms, rules.ForScene(each), ProbeNavMeshCapture.AgentFor(walk), walls, Loaded());
                    if (settings.walkIntoRooms)
                    {
                        Physics.SyncTransforms();
                        var added = Joined(climbable, reach, RoomReach, (from, to) => Obstructed(from, to, Blocks), unwalkable);
                        if (added.Count > 0)
                        {
                            triangles.AddRange(added);
                            reach.AddRange(added);
                            scene.notes.Add($"Places in {each.name} added past its NavMesh's edge (rooms behind doors), walked from the colliders: {Area(added):0} m².");
                        }
                    }
                }
                if (!settings.parkour || climbable == null || climbable.Count == 0) continue;
                // Climbed once for every open scene together: a chain of moves crosses from one scene's floors to another's.
                climbing.AddRange(climbable);
            }
            if (climbing.Count > 0 && triangles.Count > 0)
            {
                Physics.SyncTransforms();
                var climbed = Climbed(climbing, triangles, Parkour.For(settings, walk.AgentRadius), (from, to) => OverObstructed(from, to, Blocks),
                    climbingUnwalkable);
                if (climbed.Count > 0)
                {
                    triangles.AddRange(climbed);
                    scene.notes.Add($"Places added where parkour gets the player (climbing up to {settings.climbHeight:0.##} m, " +
                        $"jumping {settings.jumpGap:0.##} m, dropping {settings.dropHeight:0.##} m): {Area(climbed):0} m².");
                }
            }
            if (triangles.Count == 0 && !ProbeNavMeshCapture.Available)
            {
                error = "The open scenes have no A* Pathfinding navmesh graph, and Unity's AI module (com.unity.modules.ai) is off in this project, " +
                    "so there is no Unity NavMesh to read or build: the tab needs one to know where the player can stand.";
                return false;
            }
            if (triangles.Count == 0)
            {
                error = "The open scenes have no NavMesh (Unity's or A* Pathfinding's) and none could be built from their colliders: " +
                    "bake one (Window ▸ AI ▸ Navigation) or check the player layer in Project Settings ▸ Mesh Lab, so the tab knows where the player can stand.";
                return false;
            }
            vertices = new Vector3[triangles.Count * 3];
            indices = new int[triangles.Count * 3];
            for (int t = 0; t < triangles.Count; t++)
            {
                vertices[t * 3] = triangles[t].a;
                vertices[t * 3 + 1] = triangles[t].b;
                vertices[t * 3 + 2] = triangles[t].c;
                indices[t * 3] = t * 3;
                indices[t * 3 + 1] = t * 3 + 1;
                indices[t * 3 + 2] = t * 3 + 2;
            }
            error = null;
            return true;
        }

        static List<Scene> Loaded()
        {
            var scenes = new List<Scene>();
            for (int s = 0; s < SceneManager.sceneCount; s++)
                if (SceneManager.GetSceneAt(s).isLoaded) scenes.Add(SceneManager.GetSceneAt(s));
            return scenes;
        }

        // How near a piece of the built walking must come to the level's own NavMesh to be reached from it, metres.
        internal const float RoomReach = 1f;

        // How high above both floors the line between a built point and the level's walking is tested for a wall, metres:
        // over a kerb or a step, through a wall.
        const float ConnectHeight = .5f;

        // Whether a wall (a collider the blocks test keeps: an open door is none) stands between two floor points. Every
        // layer is queried: a wall on Ignore Raycast still stops the player.
        static bool Obstructed(Vector3 from, Vector3 to, Func<Collider, bool> blocks)
        {
            var a = from + Vector3.up * ConnectHeight;
            var b = to + Vector3.up * ConnectHeight;
            var d = b - a;
            float length = d.magnitude;
            if (length < 1e-4f) return false;
            foreach (var hit in Physics.RaycastAll(a, d / length, length, Physics.AllLayers, QueryTriggerInteraction.Ignore))
                if (blocks(hit.collider)) return true;
            return false;
        }

        // The pieces of the built walking that touch the level's walking (come within reach of one of its triangles, with
        // nothing that blocks between the two: a sealed room a thin wall away is not reached), less their triangles the level's
        // walking already covers whole: the rooms behind its doors. A piece it never touches (a roof, a closed courtyard) is
        // left out, as the level's own NavMesh left it out.
        // The level's unwalkable part (its author's: an A* graph's nodes that are not Walkable) is never walked into: a built
        // triangle near it is dropped before the pieces are found, so no room is reached across it either.
        internal static List<ProbeTriangle> Joined(List<ProbeTriangle> built, List<ProbeTriangle> level, float reach,
            Func<Vector3, Vector3, bool> blocked = null, List<ProbeTriangle> unwalkable = null)
        {
            var result = new List<ProbeTriangle>();
            if (built.Count == 0 || level.Count == 0)
                return result;
            if (unwalkable != null && unwalkable.Count > 0)
                built = OffUnwalkable(built, unwalkable);
            var near = new TriangleCells(level, reach);
            // A point on the same floor (closer than a wall is thick) needs no wall test.
            const float overlap = .05f;
            bool Near(Vector3 p) => near.Any(p, (q, d) => blocked == null || d <= overlap * overlap || !blocked(p, q));

            var pieces = Pieces(built);
            var labels = pieces.Labels(out int count);
            var touches = new bool[count];
            var known = new bool[built.Count];
            // Each built triangle is tested at points a reach apart over its whole face: it touches the level's walking when
            // one is near it (an overlap anywhere inside, whatever the two triangulations), and the level has it already only
            // when every one is.
            for (int i = 0; i < built.Count; i++)
            {
                var t = built[i];
                float edge = Mathf.Max((t.b - t.a).magnitude, Mathf.Max((t.c - t.b).magnitude, (t.a - t.c).magnitude));
                // No cap below a reach a step: the builder's tiles keep a triangle's edges to tens of metres.
                bool all = true, any = false;
                foreach (var p in Samples(t, reach))
                {
                    if (Near(p)) any = true;
                    else all = false;
                }
                known[i] = all;
                if (any) touches[labels[i]] = true;
            }
            for (int i = 0; i < built.Count; i++)
                if (touches[labels[i]] && !known[i]) result.Add(built[i]);
            return result;
        }

        // How near the level's unwalkable part a built point must lie for its triangle to be dropped, metres: more than the
        // distance from any point of a triangle to its nearest sample a metre apart, so a strip of any width is found.
        internal const float UnwalkableReach = .75f;

        // The built triangles none of whose points comes near the level's unwalkable part.
        internal static List<ProbeTriangle> OffUnwalkable(List<ProbeTriangle> built, List<ProbeTriangle> unwalkable)
        {
            var near = new TriangleCells(unwalkable, UnwalkableReach);
            var kept = new List<ProbeTriangle>(built.Count);
            foreach (var t in built)
            {
                bool off = true;
                foreach (var p in Samples(t, 1f))
                    if (near.Any(p, null)) { off = false; break; }
                if (off) kept.Add(t);
            }
            return kept;
        }

        // Points over a triangle's whole face at most a step apart, its corners included.
        static IEnumerable<Vector3> Samples(ProbeTriangle t, float step)
        {
            float edge = Mathf.Max((t.b - t.a).magnitude, Mathf.Max((t.c - t.b).magnitude, (t.a - t.c).magnitude));
            // No cap below a step apart: the builder's tiles keep a triangle's edges to tens of metres.
            int n = Mathf.Clamp(Mathf.CeilToInt(edge / step), 1, 512);
            for (int u = 0; u <= n; u++)
                for (int v = 0; v <= n - u; v++)
                    yield return t.a + (t.b - t.a) * (u / (float)n) + (t.c - t.a) * (v / (float)n);
        }

        // Triangles found by the points within reach of them, through cells on the ground.
        sealed class TriangleCells
        {
            readonly List<ProbeTriangle> triangles;
            readonly float reach, size;
            readonly Dictionary<Vector2Int, List<int>> cells = new Dictionary<Vector2Int, List<int>>();
            // Triangles wider than 64 cells a side are not put in cells: every point is tested against them.
            readonly List<int> large = new List<int>();

            public TriangleCells(List<ProbeTriangle> triangles, float reach)
            {
                this.triangles = triangles;
                this.reach = reach;
                size = Mathf.Max(2f, reach * 2f);
                for (int i = 0; i < triangles.Count; i++)
                {
                    var box = triangles[i].Bounds;
                    // Grown by the reach: a point in a cell next to the triangle's still finds it.
                    var lo = Cell(box.min - new Vector3(reach, 0f, reach), size);
                    var hi = Cell(box.max + new Vector3(reach, 0f, reach), size);
                    if (hi.x - lo.x >= 64 || hi.y - lo.y >= 64)
                    {
                        large.Add(i);
                        continue;
                    }
                    for (int x = lo.x; x <= hi.x; x++)
                        for (int z = lo.y; z <= hi.y; z++)
                        {
                            var key = new Vector2Int(x, z);
                            if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                            list.Add(i);
                        }
                }
            }

            // Whether a triangle lies within reach of p whose nearest point q (at squared distance d) accept takes; null
            // takes any.
            // Whether a triangle lies within reach of p that accept takes, given the triangle and its point nearest p.
            public bool AnyTriangle(Vector3 p, Func<ProbeTriangle, Vector3, bool> accept) =>
                cells.TryGetValue(Cell(p, size), out var list) && Within(p, list, accept) || Within(p, large, accept);

            bool Within(Vector3 p, List<int> list, Func<ProbeTriangle, Vector3, bool> accept)
            {
                foreach (int i in list)
                {
                    var t = triangles[i];
                    var q = TriangleBvh.ClosestPointOnTriangle(p, t.a, t.b, t.c, out _);
                    if ((q - p).sqrMagnitude <= reach * reach && accept(t, q)) return true;
                }
                return false;
            }

            public bool Any(Vector3 p, Func<Vector3, float, bool> accept) =>
                cells.TryGetValue(Cell(p, size), out var list) && Within(p, list, accept) || Within(p, large, accept);

            bool Within(Vector3 p, List<int> list, Func<Vector3, float, bool> accept)
            {
                foreach (int i in list)
                {
                    var t = triangles[i];
                    var q = TriangleBvh.ClosestPointOnTriangle(p, t.a, t.b, t.c, out _);
                    float d = (q - p).sqrMagnitude;
                    if (d <= reach * reach && (accept == null || accept(q, d))) return true;
                }
                return false;
            }
        }

        static Vector2Int Cell(Vector3 p, float size) => new Vector2Int(Mathf.FloorToInt(p.x / size), Mathf.FloorToInt(p.z / size));

        // How near a corner must lie to another triangle for the two to be one piece, metres.
        const float PieceWeld = .02f;

        // The built walking's pieces: two triangles are one when a corner of either lies on the other (a shared corner, or a
        // T-junction where a corner meets the middle of an edge: Unity's triangulation does not promise shared vertices).
        static DisjointSet Pieces(List<ProbeTriangle> built)
        {
            var pieces = new DisjointSet(built.Count);
            const float size = 2f;
            var cells = new Dictionary<Vector2Int, List<int>>();
            for (int i = 0; i < built.Count; i++)
            {
                var box = built[i].Bounds;
                var lo = Cell(box.min - new Vector3(PieceWeld, 0f, PieceWeld), size);
                var hi = Cell(box.max + new Vector3(PieceWeld, 0f, PieceWeld), size);
                for (int x = lo.x; x <= hi.x; x++)
                    for (int z = lo.y; z <= hi.y; z++)
                    {
                        var key = new Vector2Int(x, z);
                        if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                        list.Add(i);
                    }
            }
            for (int i = 0; i < built.Count; i++)
            {
                var t = built[i];
                foreach (var corner in new[] { t.a, t.b, t.c })
                {
                    if (!cells.TryGetValue(Cell(corner, size), out var list)) continue;
                    foreach (int j in list)
                    {
                        if (j == i) continue;
                        var o = built[j];
                        if ((TriangleBvh.ClosestPointOnTriangle(corner, o.a, o.b, o.c, out _) - corner).sqrMagnitude <= PieceWeld * PieceWeld)
                            pieces.Union(i, j);
                    }
                }
            }
            return pieces;
        }

        // Whether a triangle of the baked NavMesh reaches into the region: another scene's bake already walks there. A
        // triangle's box is tested, not its centre, so a large triangle crossing the region's edge counts too.
        static bool Covers(List<ProbeTriangle> baked, Bounds region)
        {
            foreach (var t in baked)
            {
                var box = new Bounds(t.a, Vector3.zero);
                box.Encapsulate(t.b);
                box.Encapsulate(t.c);
                if (region.Intersects(box)) return true;
            }
            return false;
        }

        // Whether the scene carries a NavMesh bake of its own, wherever it lies and whatever the targets' layers: its
        // Navigation window bake (the scene file's NavMeshSettings) or a NavMeshSurface with data. Such a scene is never
        // given a NavMesh built from its colliders, which could add places its bake does not let the player reach.
        static bool HasOwnBake(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
                foreach (var behaviour in root.GetComponentsInChildren<Behaviour>(true))
                {
                    if (behaviour == null || behaviour.GetType().Name != "NavMeshSurface") continue;
                    var data = behaviour.GetType().GetProperty("navMeshData")?.GetValue(behaviour) as UnityEngine.Object;
                    if (data != null) return true;
                }
            return SceneFileBake(scene.path);
        }

        // A text scene's NavMeshSettings name its baked NavMeshData; {fileID: 0} is no bake. A binary or unsaved scene is
        // read as having none, and the baked triangles' region check still applies to it.
        static bool SceneFileBake(string path)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return false;
            try
            {
                bool settings = false;
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    if (line.StartsWith("NavMeshSettings:", StringComparison.Ordinal)) settings = true;
                    else if (line.StartsWith("--- ", StringComparison.Ordinal)) settings = false;
                    else if (settings && line.TrimStart().StartsWith("m_NavMeshData:", StringComparison.Ordinal))
                        return !line.Contains("fileID: 0}");
                }
            }
            catch (System.IO.IOException) { return false; }
            return false;
        }

        // Only this scene's targets and solid colliders set its build bounds. Colliders include the floor below a raised
        // target, even if it has no renderer; another scene's distant targets must not enlarge this build or ground filter.
        static bool NavigationRegion(VisibilityScene captured, Scene scene, out Bounds region)
        {
            region = default;
            bool any = false;
            foreach (var target in captured.targets)
            {
                if (target.gameObject == null || target.gameObject.scene != scene) continue;
                if (any) region.Encapsulate(target.bounds);
                else { region = target.bounds; any = true; }
            }
            foreach (var root in scene.GetRootGameObjects())
                foreach (var collider in root.GetComponentsInChildren<Collider>(false))
                {
                    if (!collider.enabled || collider.isTrigger) continue;
                    if (any) region.Encapsulate(collider.bounds);
                    else { region = collider.bounds; any = true; }
                }
            if (any) region.Expand(2f);
            return any;
        }

        static bool AnyHole(bool[,] solid, int z0, int z1, int x0, int x1)
        {
            for (int z = z0; z < z1; z++)
                for (int x = x0; x < x1; x++)
                    if (!solid[z, x]) return true;
            return false;
        }

        internal static string PlaceSpacing(VisibilityPlaces.Layout layout) =>
            layout.edgeSpacing < layout.spacing - 1e-4f ? $"{layout.edgeSpacing:0.##} m at the edges, {layout.spacing:0.##} m in the open" : $"{layout.spacing:0.##} m";

        internal static Vector3[] GridOnTriangles(Vector3[] vertices, int[] indices, float spacing, int limit)
        {
            var cells = VisibilityPlaces.Cells(vertices, indices, spacing, limit);
            return cells == null ? null : VisibilityPlaces.Flatten(cells);
        }

        /// <summary>
        /// Whether the editor's object changes can alter what a run read: anything but a property change of a renderer the
        /// tab itself turned on or off whose view signature (ViewSignature) is still the one recorded with the toggle.
        /// </summary>
        internal static bool Outdated(ref ObjectChangeEventStream stream, Dictionary<int, string> toggled)
        {
            for (int i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) == ObjectChangeKind.ChangeGameObjectOrComponentProperties)
                {
                    stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                    if (toggled != null && toggled.TryGetValue(properties.instanceId, out var signature)
                        && EditorUtility.InstanceIDToObject(properties.instanceId) is Renderer renderer && ViewSignature(renderer) == signature)
                        continue;
                }
                return true;
            }
            return false;
        }

        /// <summary>What of a renderer, besides being on, bears on the view: its materials, shadow mode and a skinned one's mesh.</summary>
        internal static string ViewSignature(Renderer renderer)
        {
            var parts = new List<string> { renderer.shadowCastingMode.ToString() };
            // A skinned renderer holds its mesh itself (a MeshRenderer's is on its MeshFilter, another component's change).
            if (renderer is SkinnedMeshRenderer skinned)
                parts.Add(skinned.sharedMesh == null ? "mesh:0" : "mesh:" + skinned.sharedMesh.GetInstanceID());
            foreach (var material in renderer.sharedMaterials)
                parts.Add(material == null ? "0" : material.GetInstanceID() + ":" + material.renderQueue);
            return string.Join("|", parts);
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
