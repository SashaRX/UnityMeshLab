// VisibilityScene.cs — what the Visibility tab reads from the open scenes on the main thread: the objects to judge (a
// LODGroup, judged by its first LOD that has renderers, is one object, or a part per mesh name when that LOD holds
// several: Listing.Parts; any other renderer is one object), every triangle that blocks the view in world space (opaque renderers, the terrains' heightmaps), and the places the player can stand
// on, read from the NavMesh as the Light Probes tab reads it. The analysis runs on this copy off the main thread.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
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
        // A face seen from behind counts on every object. Off: only on one whose material draws both faces
        // (VisibilityTarget.bothSides), as far as its settings tell.
        public bool backFaces;
        // Alpha-cutout materials (VisibilityCutout.IsCutout: the alpha-test queue, a clip switch or keyword) block the view
        // but where their texture's alpha is under the cutoff; off, they never block. Transparent ones (3000+) never do.
        public bool cutoutOccludes = true;
        public bool terrainOccludes = true;
        public bool staticOnly;
        // A LODGroup whose judged LOD holds meshes of several names (a fence's "Fence_LOD0", "Fence_Front_LOD0",
        // "Fence_Back_LOD0") is judged a part per name, each with its own verdict (VisibilityScene.Listing.Parts). Off: every
        // LODGroup is one object.
        public bool lodParts = true;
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
        // An object no view showed (and not narrower than a few pixels, no glass or open door) is tried from its nearest
        // eyes alone and called hidden when none sees it, the remaining eyes in reach left untried: far faster on a large
        // level, where proving an object hidden casts its points' lines to every eye, but a sliver seen only from far
        // through a gap no pixel caught is missed. Off: every eye in reach is tried first.
        public bool trustViews;
        // A level's own NavMesh (a bots' A* graph, a bake) often stops at a building's door: the rooms past it, walked on a
        // NavMesh built from the colliders with the doors open, are added where they join the level's walking.
        public bool walkIntoRooms = true;
        // Parkour: the player also gets onto what a NavMesh built from the colliders walks but no walk reaches (a box, a
        // ledge, a roof, the next roof over a gap): climbing up to climbHeight, jumping across up to jumpGap, dropping down
        // up to dropHeight from where the player already is, again from each place so reached (VisibilityScene.Climbed).
        // The level's unwalkable part is reached by a climb more than a step up alone (Climbed: a container's floor a bot's graph
        // does not vault onto), and the rooms an open door leads into are walked (OpenedByDoors).
        public bool parkour = true;
        // Defaults from the game's controller (FPSControllerSettings_Generic, Player health): warp (mantle) up to 2.1 m; a jump
        // of 4 m/s against gravity 10 m/s² stays 0.8 s in the air, 4.4 m at a 5.5 m/s sprint; a fall faster than 9 m/s (4 m)
        // hurts.
        public float climbHeight = 2.1f, jumpGap = 4f, dropHeight = 4f;

        /// <summary>The boxes of the tab's settings, each with its own way back to the defaults; the Player's are the project's (VisibilityPlayer).</summary>
        internal enum Part { Player, Places, Objects, Blockers }

        internal bool IsDefault(Part part)
        {
            var d = new VisibilitySettings();
            switch (part)
            {
                case Part.Player:
                    return VisibilityPlayer.Project.Is(this);
                case Part.Places:
                    return denserAtEdges == d.denserAtEdges && walkIntoRooms == d.walkIntoRooms
                        && Mathf.Approximately(edgeSpacing, d.edgeSpacing) && Mathf.Approximately(viewpointSpacing, d.viewpointSpacing);
                case Part.Objects:
                    return layers == d.layers && staticOnly == d.staticOnly && lodParts == d.lodParts && Mathf.Approximately(mostlyHiddenShare, d.mostlyHiddenShare);
                default:
                    return cutoutOccludes == d.cutoutOccludes && terrainOccludes == d.terrainOccludes && glassClear == d.glassClear
                        && doorsOpen == d.doorsOpen && string.Join(",", doorWords ?? d.doorWords) == string.Join(",", d.doorWords);
            }
        }

        internal void Reset(Part part)
        {
            var d = new VisibilitySettings();
            switch (part)
            {
                case Part.Player:
                    VisibilityPlayer.Project.PutInto(this);
                    break;
                case Part.Places:
                    (denserAtEdges, walkIntoRooms) = (d.denserAtEdges, d.walkIntoRooms);
                    (edgeSpacing, viewpointSpacing) = (d.edgeSpacing, d.viewpointSpacing);
                    break;
                case Part.Objects:
                    (layers, staticOnly, lodParts, mostlyHiddenShare) = (d.layers, d.staticOnly, d.lodParts, d.mostlyHiddenShare);
                    break;
                default:
                    (cutoutOccludes, terrainOccludes) = (d.cutoutOccludes, d.terrainOccludes);
                    (glassClear, doorsOpen, doorWords) = (d.glassClear, d.doorsOpen, d.doorWords);
                    break;
            }
        }

        /// <summary>What the player does to get about, as a choice of the crouch, the jump and the parkour reach together.</summary>
        internal enum Movement { Walks, WalksCrouchesJumps, ClimbsAndDrops, Own }

        /// <summary>The movement the values amount to: one of the three, or the user's own.</summary>
        internal Movement Moves
        {
            get
            {
                foreach (var movement in new[] { Movement.Walks, Movement.WalksCrouchesJumps, Movement.ClimbsAndDrops })
                {
                    var set = Clone();
                    set.Move(movement);
                    if (set.parkour == parkour && (set.crouchEyeHeight, set.jumpHeight, set.climbHeight, set.jumpGap, set.dropHeight)
                            .Equals((crouchEyeHeight, jumpHeight, climbHeight, jumpGap, dropHeight)))
                        return movement;
                }
                return Movement.Own;
            }
        }

        /// <summary>
        /// Sets the crouch, the jump and the parkour reach for the movement; Own leaves them. The eye height stays. The numbers are
        /// those of the project's player, the usual ones for what that player does not do.
        /// </summary>
        internal void Move(Movement movement)
        {
            if (movement == Movement.Own) return;
            var usual = new VisibilityPlayer();
            var d = VisibilityPlayer.Project;
            var reach = d.climbHeight > 0f || d.jumpGap > 0f || d.dropHeight > 0f ? d : usual;
            if (d.crouchEyeHeight <= 0f && d.jumpHeight <= 0f) d = usual;
            bool low = movement != Movement.Walks;
            crouchEyeHeight = low ? d.crouchEyeHeight : 0f;
            jumpHeight = low ? d.jumpHeight : 0f;
            parkour = movement == Movement.ClimbsAndDrops;
            // The reach plays no part without parkour, and stays as the user set it.
            if (parkour) (climbHeight, jumpGap, dropHeight) = (reach.climbHeight, reach.jumpGap, reach.dropHeight);
        }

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
        // The region each scene's NavMesh was built over, where one was (VisibilityWalkingChanges: a renderer reaching past it
        // changes the walking; in a scene with none, renderers play no part).
        public readonly List<Region> regions = new List<Region>();

        internal struct Region
        {
            // VisibilityWalkingChanges.SceneKey: the scene's path, or an unsaved one's handle.
            public string scene;
            // NaN: the scene had nothing to build over, and any renderer of it reaches past.
            public Bounds bounds;
            // The scene's handle in this editor session (not kept on disk): a save under a new path renames the region.
            public int handle;
        }

        // Taken from a file another editor session wrote: the meshes it was built from are not known here.
        [NonSerialized] public bool fromDisk;
        // VisibilityWalkingCache's count of disk drops when the file was read.
        [NonSerialized] internal int diskDrops;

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

    /// <summary>One object judged as a whole: a LODGroup, a part of one (the meshes of one name) or a renderer.</summary>
    internal sealed class VisibilityTarget
    {
        public string name, path;
        // A LODGroup's GameObject, a renderer's, or a part's first judged renderer's.
        public GameObject gameObject;
        // Every renderer the object turns off with (all LODs of a LODGroup; a part's meshes in every LOD).
        public Renderer[] renderers;
        // A part of a LODGroup: the LODGroup's GameObject; null for any other object.
        public GameObject group;
        // A part of a LODGroup: the later LODs' renderers that are no part's (a mesh merged from the parts, an impostor),
        // the same array on every part of the group. They show nothing of their own once every part is gone.
        public Renderer[] groupRest;
        // A part of a LODGroup: how many parts the LODGroup was listed as (a part whose mesh cannot be read is not judged).
        public int groupParts;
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
        // A material of it draws both faces (VisibilityScene.BothSides): a face seen from behind counts.
        internal bool bothSides;
        // It, or a renderer it is judged by, carries a static flag. Without one it may move into view, or away, in the game.
        internal bool isStatic;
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
        // What the run read and took as open, and what of it makes the result worse than it could be (meshes left out, holes
        // not read, places further apart): the second is the user's to act on.
        public readonly List<string> notes = new List<string>(), warnings = new List<string>();
        // Every renderer the run read, by instance id, with a hash of what of it bears on the view (ViewSignature), and every
        // material with how it blocks (SurfaceSignature): whether a later edit changes any of it (VisibilitySceneChanges).
        // Null in a result kept from an earlier session: not known.
        internal Dictionary<int, int> readRenderers = new Dictionary<int, int>();
        internal Dictionary<int, string> readMaterials = new Dictionary<int, string>();
        // The objects the run found on, with what else of them it read; null: not known.
        internal VisibilityReadObjects readObjects;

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
        /// thread, an object a step; WalkingSteps in short main-thread steps with its plain-data work on a worker
        /// (WalkingRead); Places on any thread. Capture runs the three in one call (Walking). A piece does nothing once the
        /// read has failed (Error).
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
                scene.readObjects = new VisibilityReadObjects(settings);
            }

            /// <summary>The scene read; null until Places ended well.</summary>
            internal VisibilityScene Scene => placed ? scene : null;

            /// <summary>Why there is nothing to work on; null while the read goes well.</summary>
            internal string Error { get; private set; }

            /// <summary>The read failed for want of a place the player walks: the scene rules (the player layer) may be why.</summary>
            internal bool NoWalking { get; private set; }

            /// <summary>
            /// The objects' triangles, a step each, then the terrains', a band of rows a step; a step's value is the share done.
            /// An object destroyed between two steps is left out. Dispose (also of a read given up half-way) drops the mesh cache and the baked mesh.
            /// </summary>
            internal IEnumerator<float> Objects()
            {
                var collected = new Gathered();
                var unreadable = new List<string>();
                try
                {
                    using (ProbeMeshReader.Session())
                    {
                        // The hierarchy walked a few objects a step (the objects' share of the progress starts after it).
                        var listing = new Listing(settings) { Met = go => scene.readObjects.Note(go, reader.open) };
                        var clock = Stopwatch.StartNew();
                        var walk = listing.Run(() =>
                        {
                            if (clock.Elapsed.TotalMilliseconds < 1.0) return false;
                            clock.Restart();
                            return true;
                        });
                        while (walk.MoveNext()) yield return 0f;
                        var objects = listing.Result;
                        var terrains = listing.Terrains;
                        if (!settings.terrainOccludes) terrains.Clear();
                        float steps = Mathf.Max(1, objects.Count + terrains.Count);
                        for (int i = 0; i < objects.Count; i++)
                        {
                            AddObject(objects[i], collected, unreadable);
                            yield return (i + 1) / steps;
                        }

                        for (int t = 0; t < terrains.Count; t++)
                        {
                            if (TerrainBlocks(terrains[t]))
                            {
                                var bands = AddTerrain(terrains[t], collected);
                                while (bands.MoveNext()) yield return (objects.Count + t + bands.Current) / steps;
                            }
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
                scene.readMaterials = reader.surfaces;
                // The triangles are put together on a worker (Places): a level's run to hundreds of megabytes, whose copies
                // held the editor in one step.
                gathered = collected;
                if (scene.targets.Count == 0)
                    Error = settings.staticOnly
                        ? "Nothing to judge: Static only is on, and no object of the open scenes on the chosen Layers is marked static."
                        : "Nothing to judge: the open scenes have no object with a mesh, turned on, on the chosen Layers.";
            }

            // What Objects read, put together by Places.
            Gathered gathered;

            void AddObject(Listed listed, Gathered into, List<string> unreadable)
            {
                var go = listed.gameObject;
                if (go == null) return;
                var target = new VisibilityTarget
                {
                    name = listed.group == null ? go.name : listed.group.name + " / " + MeshNaming.StripLod(go.name),
                    path = PathOf(go.transform), gameObject = go, renderers = listed.all, group = listed.group, groupRest = listed.groupRest,
                    groupParts = listed.groupParts,
                };
                Note(listed.all);
                Note(listed.groupRest);
                AddTarget(scene, target, listed.judged, listed.isTarget, reader, into, unreadable, ref baked);
            }

            // The renderers read, as they stand (Listing took each: on, on a wanted layer).
            void Note(Renderer[] renderers)
            {
                if (renderers == null) return;
                foreach (var r in renderers)
                    if (r != null) scene.readRenderers[r.GetInstanceID()] = ViewSignature(r).GetHashCode();
            }

            /// <summary>
            /// Where the player walks, unless the walking was given, in one call (NavMeshBuilder.BuildNavMeshData, not the
            /// asynchronous build a job's steps wait for over frames). Main thread.
            /// </summary>
            internal void Walking()
            {
                if (Error != null || walking != null) return;
                var read = new WalkingRead(settings, inSteps: false, reader.Walls);
                read.Drain();
                walking = read.Walking;
                NoWalking = read.Error != null;
                Error = read.Error ?? (walking == null ? "Where the player walks was not read." : null);
            }

            /// <summary>
            /// Where the player walks, unless the walking was given, in short main-thread steps for a job's sliced stage
            /// (WalkingRead); WalkingDoing says what it does now. Given up half-way (Dispose), it frees what it held and gives
            /// no walking.
            /// </summary>
            internal IEnumerator<float> WalkingSteps()
            {
                if (Error != null || walking != null) yield break;
                var read = new WalkingRead(settings, inSteps: true, reader.Walls);
                walkingRead = read;
                var steps = read.Run();
                try
                {
                    while (steps.MoveNext()) yield return steps.Current;
                }
                finally
                {
                    steps.Dispose();
                    walkingRead = null;
                }
                walking = WalkingMade = read.Walking;
                NoWalking = read.Error != null;
                Error = read.Error ?? (walking == null ? "Where the player walks was not read." : null);
            }

            WalkingRead walkingRead;

            /// <summary>What the walking's read does now, in words; null while it is not under way.</summary>
            internal string WalkingDoing => walkingRead?.Doing;

            /// <summary>The walking WalkingSteps read from the scenes, for the caller to keep; null when it was given, or not read.</summary>
            internal VisibilityWalking WalkingMade { get; private set; }

            /// <summary>
            /// Waits for a walking kept on disk (VisibilityWalkingCache.Load, started under this Generation) and takes it in
            /// place of a read, unless the scenes changed since. A step a frame, on the main thread, before WalkingSteps.
            /// </summary>
            internal IEnumerator<float> Kept(System.Threading.Tasks.Task<VisibilityWalking> load, int generation)
            {
                while (!load.IsCompleted)
                {
                    UiJob.RestOfFrame();
                    yield return 0f;
                }
                if (walking != null || load.Status != System.Threading.Tasks.TaskStatus.RanToCompletion) yield break;
                if (VisibilityWalkingCache.Adopt(load.Result, generation)) walking = load.Result;
            }

            /// <summary>
            /// The places on the walking's NavMesh (VisibilityPlaces), the fine grid under them and the notes into the scene;
            /// the spacing is widened while there are more than the settings allow. Pure data, no Unity object is read: safe
            /// on a worker. Throws when cancelled.
            /// </summary>
            internal void Places(System.Threading.CancellationToken cancel = default)
            {
                if (Error != null) return;
                if (gathered != null)
                {
                    gathered.Assemble(scene, reader.cutout, cancel);
                    gathered = null;
                }
                if (walking == null)
                {
                    Error = "Where the player walks was not read.";
                    return;
                }
                scene.notes.AddRange(walking.notes);
                var layout = VisibilityPlaces.Place(walking.vertices, walking.indices, settings, cancel);
                if (layout == null)
                {
                    Error = VisibilityPlaces.TooManyWords;
                    return;
                }
                scene.spacingUsed = layout.spacing;
                scene.floor = layout.floor;
                scene.floorSpacing = layout.edgeSpacing;
                if (layout.widened)
                    scene.warnings.Add($"The level is too large for the Place limit ({UiNumber.Count(settings.maxViewpoints)}): the places stand further apart, " +
                        $"{PlaceSpacing(layout)}, and an object seen only through a small gap can be missed. Raise Place limit under Fine-tuning for a closer look.");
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
                scene.warnings.Add($"{unreadable.Count} object(s) left out, their meshes cannot be read: they are not listed and do not block the view: " +
                    string.Join(", ", unreadable.GetRange(0, Math.Min(5, unreadable.Count))) + (unreadable.Count > 5 ? ", …" : "") +
                    ". Turn on Read/Write in the import settings of their models.");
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
                scene.warnings.Add($"{cutout.unread.Count} cutout material(s) let the view through whole, their holes cannot be read (a texture " +
                    "that cannot be read, an atlas cell picked per object), so more can show as Visible than is: " + Sample(cutout.unread));
        }

        // An object of the open scenes as a run takes it: a LODGroup (every LOD's renderers, judged by its first LOD with any),
        // a part of one (Listing.Parts: group is the LODGroup's GameObject, groupRest the later LODs' renderers of no part)
        // or a renderer in no LODGroup; isTarget: judged, not only blocking (Static only).
        internal struct Listed
        {
            public GameObject gameObject, group;
            public Renderer[] all, judged, groupRest;
            public int groupParts;
            public bool isTarget;
        }

        /// <summary>
        /// The open scenes' objects a run reads, in the order it reads them, and their terrains, in steps:
        /// the hierarchies walked a few objects a step (the LODGroups, renderers and
        /// terrains in GetComponentsInChildren order), then the objects listed from them. A step is yielded whenever due says
        /// so; an object destroyed between two steps is left out. Main thread.
        /// </summary>
        internal sealed class Listing
        {
            readonly VisibilitySettings settings;

            internal Listing(VisibilitySettings settings) { this.settings = settings; }

            internal List<Listed> Result { get; } = new List<Listed>();
            internal List<Terrain> Terrains { get; } = new List<Terrain>();
            /// <summary>Told of every object walked, whatever is on it; null: nobody is.</summary>
            internal Action<GameObject> Met { get; set; }

            internal IEnumerator<float> Run(Func<bool> due)
            {
                var groups = new List<LODGroup>();
                var renderers = new List<Renderer>();
                var roots = LoadedRoots();
                var ownGroups = new List<LODGroup>();
                var ownRenderers = new List<Renderer>();
                var ownTerrains = new List<Terrain>();
                // Each root as GetComponentsInChildren(false) walks it (ProbeHierarchyWalk).
                var walk = ProbeHierarchyWalk.Objects(roots, false, go =>
                {
                    go.GetComponents(ownGroups);
                    go.GetComponents(ownRenderers);
                    go.GetComponents(ownTerrains);
                    groups.AddRange(ownGroups);
                    renderers.AddRange(ownRenderers);
                    Terrains.AddRange(ownTerrains);
                    Met?.Invoke(go);
                    return false;
                }, due);
                while (walk.MoveNext()) yield return .8f * walk.Current;

                var handled = new HashSet<Renderer>();
                foreach (var group in groups)
                {
                    if (due != null && due()) yield return .8f;
                    if (group == null || !group.enabled || !Wanted(group.gameObject, settings)) continue;
                    var all = new List<Renderer>();
                    var judged = Lods(group, settings, all);
                    if (judged == null) continue;
                    foreach (var r in all) handled.Add(r);
                    bool isTarget = Judged(group.gameObject, settings);
                    if (!settings.lodParts || !Parts(group.gameObject, all, judged, isTarget, Result))
                        Result.Add(new Listed { gameObject = group.gameObject, all = all.ToArray(), judged = judged, isTarget = isTarget });
                }
                foreach (var r in renderers)
                {
                    if (due != null && due()) yield return .9f;
                    if (r == null || handled.Contains(r) || !Renderable(r) || !Wanted(r.gameObject, settings)) continue;
                    Result.Add(new Listed { gameObject = r.gameObject, all = new[] { r }, judged = new[] { r }, isTarget = Judged(r.gameObject, settings) });
                }
                Terrains.RemoveAll(terrain => terrain == null);
            }

            /// <summary>
            /// A LODGroup as its parts, when its judged LOD holds renderers of two names or more (the name without its LOD
            /// suffix, case ignored: "Fence_LOD0", "Fence_Front_LOD0" and "Fence_Back_LOD0" are three). A part is the judged
            /// LOD's renderers of one name and the later LODs' of the same name ("Fence_Back_LOD1"), judged and turned off
            /// alone: a back panel no place sees no longer rides on the front the player walks past. The later LODs' renderers
            /// of no part's name (a mesh merged from the parts) are every part's groupRest. False, and nothing added, when the
            /// judged LOD holds one name: the LODGroup is one object.
            /// </summary>
            /// <param name="all">The LODGroup's renderers as Lods lists them: the judged LOD's first.</param>
            internal static bool Parts(GameObject group, List<Renderer> all, Renderer[] judged, bool isTarget, List<Listed> into)
            {
                var names = new List<string>();
                var byName = new Dictionary<string, List<Renderer>>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in judged)
                {
                    string name = MeshNaming.StripLod(r.gameObject.name) ?? "";
                    if (!byName.TryGetValue(name, out var own))
                    {
                        byName[name] = own = new List<Renderer>();
                        names.Add(name);
                    }
                    own.Add(r);
                }
                if (names.Count < 2) return false;

                var judgedCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in names) judgedCount[name] = byName[name].Count;
                var rest = new List<Renderer>();
                for (int i = judged.Length; i < all.Count; i++)
                {
                    if (byName.TryGetValue(MeshNaming.StripLod(all[i].gameObject.name) ?? "", out var own)) own.Add(all[i]);
                    else rest.Add(all[i]);
                }
                var groupRest = rest.ToArray();
                foreach (string name in names)
                {
                    var own = byName[name];
                    into.Add(new Listed
                    {
                        gameObject = own[0].gameObject, group = group, all = own.ToArray(),
                        judged = own.GetRange(0, judgedCount[name]).ToArray(), groupRest = groupRest, groupParts = names.Count,
                        isTarget = isTarget,
                    });
                }
                return true;
            }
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
        /// the objects a run judges, read without their meshes. Null with an error when there is none. In one call: a job
        /// reads it in steps (Reading.WalkingSteps, WalkingRead).
        /// </summary>
        internal static VisibilityWalking ReadWalking(VisibilitySettings settings, out string error)
        {
            var read = new WalkingRead(settings, inSteps: false);
            read.Drain();
            error = read.Error;
            return read.Walking;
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
            public readonly VisibilityDoors open;
            // The doors whose names the notes have.
            readonly HashSet<Transform> noted = new HashSet<Transform>();
            readonly Dictionary<Material, bool> clear = new Dictionary<Material, bool>();
            // The cutout materials' masks, read as they are met.
            public readonly VisibilityCutout cutout = new VisibilityCutout();
            // Every material met, by instance id, with how it blocks the view.
            public readonly Dictionary<int, string> surfaces = new Dictionary<int, string>();
            readonly Dictionary<Material, bool> bothSides = new Dictionary<Material, bool>();
            // Names for the notes: the doors' objects, the glass materials.
            public readonly SortedSet<string> doors = new SortedSet<string>(StringComparer.Ordinal), glass = new SortedSet<string>(StringComparer.Ordinal);

            public Reader(VisibilitySettings settings)
            {
                this.settings = settings;
                open = new VisibilityDoors(settings);
            }

            /// <summary>Whether the object is (part of) a door that stands open: it or a parent is named or marked as one.</summary>
            public bool Open(Transform transform)
            {
                var door = open.Of(transform);
                if (door is null) return false;
                // A door destroyed between two steps of the read has no name to give.
                if (noted.Add(door) && door != null) doors.Add(door.name);
                return true;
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
                    surfaces[material.GetInstanceID()] = SurfaceSignature(material);
                    if (isGlass) glass.Add(material.name);
                }
                if (isGlass || material.renderQueue >= (int)RenderQueue.Transparent) return VisibilityCutout.Clear;
                if (!VisibilityCutout.IsCutout(material)) return VisibilityCutout.Solid;
                if (settings.cutoutOccludes) return cutout.Mask(material);
                cutout.cutout.Add(material.name);
                return VisibilityCutout.Clear;
            }

            /// <summary>Whether one of the materials draws both faces, each asked once.</summary>
            public bool AnyBothSides(Material[] materials)
            {
                foreach (var material in materials)
                {
                    if (material == null) continue;
                    if (!bothSides.TryGetValue(material, out bool both)) bothSides[material] = both = BothSides(material);
                    if (both) return true;
                }
                return false;
            }

            /// <summary>Whether a collider of the scene stops the player in a NavMesh built from the colliders: not an open door's.</summary>
            public bool Walls(Collider collider) => !Open(collider.transform);
        }

        // A material the pipeline draws as transparent whatever queue it was given: URP's _Surface 1, HDRP's _SurfaceType 1,
        // or a "Transparent" RenderType tag.
        static bool SetUpTransparent(Material material)
        {
            if (material.HasProperty("_Surface") && material.GetFloat("_Surface") > .5f) return true;
            if (material.HasProperty("_SurfaceType") && material.GetFloat("_SurfaceType") > .5f) return true;
            return string.Equals(material.GetTag("RenderType", false, ""), "Transparent", StringComparison.OrdinalIgnoreCase);
        }

        // Where a shader keeps which face it leaves undrawn, and a switch that draws both.
        static readonly string[] CullNames = { "_Cull", "_CullMode", "_CullingMode" };
        static readonly string[] BothSidesNames = { "_DoubleSidedEnable", "_TwoSided", "_DoubleSided", "_DoubleSidedMode" };

        /// <summary>
        /// Whether the material shows a face from behind, as its settings tell: a cull mode that is not the back's, or a
        /// double-sided switch. A shader that culls nothing with no property for it cannot be told
        /// (VisibilitySettings.backFaces covers it).
        /// </summary>
        internal static bool BothSides(Material material)
        {
            if (material == null) return false;
            foreach (var name in CullNames)
                if (material.HasProperty(name) && Mathf.RoundToInt(material.GetFloat(name)) != (int)CullMode.Back) return true;
            foreach (var name in BothSidesNames)
                if (material.HasProperty(name) && material.GetFloat(name) > .5f) return true;
            return false;
        }

        internal static bool Renderable(Renderer r)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) return false;
            if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) return false;
            if (r is MeshRenderer) { var f = r.GetComponent<MeshFilter>(); return f != null && f.sharedMesh != null; }
            return r is SkinnedMeshRenderer skinned && skinned.sharedMesh != null;
        }

        internal static bool Wanted(GameObject go, VisibilitySettings settings)
        {
            if (go.CompareTag("EditorOnly") || (go.hideFlags & HideFlags.HideInHierarchy) != 0) return false;
            return (settings.layers & (1 << go.layer)) != 0;
        }

        // Static only chooses what is judged; a moving object still blocks the view.
        internal static bool Judged(GameObject go, VisibilitySettings settings) => !settings.staticOnly || go.isStatic;

        // What the objects' read takes from each renderer and terrain on the main thread (Unity's arrays, the renderer's
        // matrix, how each submesh blocks), in the order it reads them; Assemble puts the scene's vertices, blocking triangles,
        // their masks and the targets' triangles together from it, plain data on any thread, in the order a read whole made them.
        sealed class Gathered
        {
            readonly List<Piece> pieces = new List<Piece>();
            readonly List<TerrainPiece> terrains = new List<TerrainPiece>();
            // Vertices so far: where the next piece's start.
            internal int vertexCount;
            bool anyUv;

            internal sealed class Piece
            {
                public Vector3[] local;
                public Matrix4x4 matrix;
                public bool mirrored;
                public int first;
                public int[][] submeshes;
                // Per submesh: how it blocks (VisibilityScene.SubmeshSurfaces), null for a submesh left out (fewer than 3 indices).
                public int[][] surfaces;
                // The first UV channel of a renderer with a cutout submesh; null for none.
                public Vector2[] uv;
                // The object the renderer is judged for: its triangles go to its own; null when it is not judged.
                public VisibilityTarget target;
            }

            sealed class TerrainPiece
            {
                public float[,] heights;
                public bool[,] solid;
                public int res;
                public Vector3 size, origin;
                public int first;
            }

            internal void Add(Piece piece)
            {
                pieces.Add(piece);
                vertexCount += piece.local.Length;
                anyUv |= piece.uv != null;
            }

            internal void AddTerrain(float[,] heights, bool[,] solid, int res, Vector3 size, Vector3 origin)
            {
                var piece = new TerrainPiece { heights = heights, solid = solid, res = res, size = size, origin = origin, first = vertexCount };
                vertexCount += TerrainSide(res) * TerrainSide(res);
                terrains.Add(piece);
            }

            /// <summary>
            /// The scene's vertices, blocking triangles and their holes, and each judged object's triangles. Plain data: safe on
            /// a worker. Throws OperationCanceledException when cancelled.
            /// </summary>
            internal void Assemble(VisibilityScene scene, VisibilityCutout cutout, System.Threading.CancellationToken cancel)
            {
                var vertices = new Vector3[vertexCount];
                int blocking = 0;
                var own = new Dictionary<VisibilityTarget, int>();
                foreach (var piece in pieces)
                {
                    cancel.ThrowIfCancellationRequested();
                    var local = piece.local;
                    var matrix = piece.matrix;
                    for (int i = 0; i < local.Length; i++) vertices[piece.first + i] = matrix.MultiplyPoint3x4(local[i]);
                    for (int s = 0; s < piece.submeshes.Length; s++)
                    {
                        if (piece.surfaces[s] == null) continue;
                        int count = piece.submeshes[s].Length / 3;
                        foreach (int surface in piece.surfaces[s])
                            if (surface != VisibilityCutout.Clear) blocking += count;
                        if (piece.target != null)
                        {
                            own.TryGetValue(piece.target, out int had);
                            own[piece.target] = had + count;
                        }
                    }
                }
                var terrainTriangles = new List<int>[terrains.Count];
                for (int t = 0; t < terrains.Count; t++)
                {
                    cancel.ThrowIfCancellationRequested();
                    terrainTriangles[t] = TerrainGrid(terrains[t], vertices);
                    blocking += terrainTriangles[t].Count / 3;
                }

                var occluders = new int[blocking * 3];
                bool masked = cutout.MaskCount > 0;
                var maskOf = masked ? new int[blocking] : null;
                var triangles = new Dictionary<VisibilityTarget, int[]>();
                var filled = new Dictionary<VisibilityTarget, int>();
                foreach (var pair in own) { triangles[pair.Key] = new int[pair.Value * 3]; filled[pair.Key] = 0; }
                int at = 0;
                foreach (var piece in pieces)
                {
                    cancel.ThrowIfCancellationRequested();
                    int[] into = null;
                    int intoAt = 0;
                    // A renderer with vertices and no triangle (a line or point mesh) gave its object none: no array.
                    if (piece.target != null && triangles.TryGetValue(piece.target, out into)) intoAt = filled[piece.target];
                    for (int s = 0; s < piece.submeshes.Length; s++)
                    {
                        var surfaces = piece.surfaces[s];
                        if (surfaces == null) continue;
                        var tris = piece.submeshes[s];
                        int first = piece.first;
                        for (int i = 0; i + 2 < tris.Length; i += 3)
                        {
                            int a = first + tris[i], b = first + tris[i + 1], c = first + tris[i + 2];
                            if (piece.mirrored) (b, c) = (c, b);
                            if (into != null)
                            {
                                into[intoAt++] = a; into[intoAt++] = b; into[intoAt++] = c;
                            }
                            foreach (int surface in surfaces)
                            {
                                if (surface == VisibilityCutout.Clear) continue;
                                if (masked) maskOf[at / 3] = surface;
                                occluders[at++] = a; occluders[at++] = b; occluders[at++] = c;
                            }
                        }
                    }
                    if (into != null) filled[piece.target] = intoAt;
                }
                // A terrain's triangles are solid.
                foreach (var list in terrainTriangles)
                    foreach (int index in list)
                    {
                        if (masked && at % 3 == 0) maskOf[at / 3] = VisibilityCutout.Solid;
                        occluders[at++] = index;
                    }

                foreach (var pair in triangles) pair.Key.triangles = pair.Value;
                scene.vertices = vertices;
                scene.occluders = occluders;
                scene.clip = null;
                if (masked)
                {
                    // The UVs of the cutout renderers' vertices, zero elsewhere.
                    var uvs = new Vector2[vertexCount];
                    if (anyUv)
                        foreach (var piece in pieces)
                            if (piece.uv != null) Array.Copy(piece.uv, 0, uvs, piece.first, piece.uv.Length);
                    scene.clip = cutout.Clip(maskOf, uvs);
                }
            }

            // The heightmap at most TerrainGridMax quads a side; each vertex takes the lowest height of every quad it is a corner
            // of, so each coarse quad lies under the real terrain everywhere in it (a wrong "hidden" costs more than a wrong
            // "visible"). Its vertices into vertices from its first on; its triangles returned.
            static List<int> TerrainGrid(TerrainPiece piece, Vector3[] vertices)
            {
                int res = piece.res;
                var heights = piece.heights;
                int step = TerrainStep(res);
                int n = TerrainSide(res);
                Vector3 size = piece.size, origin = piece.origin;
                int first = piece.first;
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
                        vertices[first + z * n + x] = origin + new Vector3(hx / (float)(res - 1) * size.x, low * size.y, hz / (float)(res - 1) * size.z);
                    }
                }
                var occluders = new List<int>();
                for (int z = 0; z + 1 < n; z++)
                    for (int x = 0; x + 1 < n; x++)
                    {
                        // A quad over any hole is left out (a coarser quad can only see more, never less).
                        if (AnyHole(piece.solid, z * step, Mathf.Min((z + 1) * step, res - 1), x * step, Mathf.Min((x + 1) * step, res - 1)))
                            continue;
                        int a = first + z * n + x, b = a + 1, c = a + n, d = c + 1;
                        occluders.Add(a); occluders.Add(c); occluders.Add(b);
                        occluders.Add(b); occluders.Add(c); occluders.Add(d);
                    }
                return occluders;
            }
        }

        static int TerrainStep(int res) => Mathf.Max(1, Mathf.CeilToInt((res - 1) / (float)TerrainGridMax));

        // Vertices a side of a terrain's coarse grid.
        static int TerrainSide(int res)
        {
            int step = TerrainStep(res);
            int n = (res - 1) / step + 1;
            if ((n - 1) * step < res - 1) n++;
            return n;
        }

        // An object that is not judged only adds its blocking triangles.
        static void AddTarget(VisibilityScene scene, VisibilityTarget target, Renderer[] judged, bool isTarget, Reader reader,
            Gathered gathered, List<string> unreadable, ref Mesh baked)
        {
            target.judged = judged;
            int vertexStart = gathered.vertexCount;
            int own = 0;
            bool any = false, seeThrough = false;
            Bounds bounds = default;
            foreach (var r in judged)
            {
                // Destroyed since the objects were listed: a read in steps lets the editor change the scene between two.
                if (r == null || !AddRenderer(r, reader, gathered, isTarget ? target : null, unreadable, ref baked, ref seeThrough, ref own)) continue;
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (own == 0 || !isTarget) return;
            // Its triangles are put together with the scene's (Gathered.Assemble).
            target.triangleCount = own;
            target.bounds = bounds;
            target.vertexStart = vertexStart;
            target.vertexEnd = gathered.vertexCount;
            target.seeThrough = seeThrough;
            target.isStatic = target.gameObject.isStatic || target.group != null && target.group.isStatic
                || Array.Exists(judged, r => r != null && r.gameObject.isStatic);
            scene.targets.Add(target);
        }

        // One renderer's mesh as read, its matrix and how each submesh blocks, into gathered; false when it has none or its
        // mesh cannot be read. seeThrough is set when a submesh does not block; own counts the triangles it gives its object.
        static bool AddRenderer(Renderer r, Reader reader, Gathered gathered, VisibilityTarget target, List<string> unreadable,
            ref Mesh baked, ref bool seeThrough, ref int own)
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
            var piece = new Gathered.Piece
            {
                local = local, matrix = matrix, mirrored = matrix.determinant < 0f, first = gathered.vertexCount, submeshes = submeshes,
                surfaces = new int[submeshes.Length][], target = target,
            };
            var materials = r.sharedMaterials;
            if (target != null && reader.AnyBothSides(materials)) target.bothSides = true;
            bool open = reader.Open(r.transform);
            // The UVs are read for the first cutout submesh; without them its holes are not known, and its cutout triangles let
            // the view through, as with cutout off.
            int uvs = 0;
            for (int s = 0; s < submeshes.Length; s++)
            {
                var tris = submeshes[s];
                if (tris.Length < 3) continue;
                var surfaces = open ? ClearOnly : SubmeshSurfaces(materials, s, submeshes.Length, reader);
                if (surfaces[0] >= 0 && uvs == 0)
                {
                    piece.uv = ReadUvs(r, baked, local.Length);
                    uvs = piece.uv != null ? 1 : -1;
                }
                if (surfaces[0] >= 0 && uvs < 0) surfaces = ClearOnly;
                if (surfaces[0] == VisibilityCutout.Clear) seeThrough = true;
                piece.surfaces[s] = surfaces;
                own += tris.Length / 3;
            }
            gathered.Add(piece);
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
                submeshes[s] = MeshFaces.Triangles(baked, s);
            return (baked.vertices, submeshes);
        }

        static readonly int[] ClearOnly = { VisibilityCutout.Clear };

        // The renderer's first UV channel, one per vertex (a skinned one's from its baked pose); null when it has none.
        static Vector2[] ReadUvs(Renderer r, Mesh baked, int count)
        {
            Vector2[] uv;
            if (r is SkinnedMeshRenderer) uv = baked != null ? baked.uv : Array.Empty<Vector2>();
            else uv = ProbeMeshReader.ReadUv0(r.GetComponent<MeshFilter>().sharedMesh);
            return uv.Length == count ? uv : null;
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

        // Rows of a terrain read in one step: half a million samples of the largest terrain there is.
        const int TerrainBand = 128;

        // A terrain's heightmap and holes, read on the main thread a band of rows a step, its value the share read: a large one
        // holds millions of samples. Its grid is made in Gathered.Assemble. One destroyed or resized between two steps is left out.
        static IEnumerator<float> AddTerrain(Terrain terrain, Gathered gathered)
        {
            var data = terrain.terrainData;
            int res = data.heightmapResolution;
            if (res < 2) yield break;
            var heights = new float[res, res];
            // Holes: true where the terrain is solid, one per heightmap cell.
            int cells = res - 1;
            var solid = new bool[cells, cells];
            for (int z = 0; z < res; z += TerrainBand)
            {
                if (z > 0)
                {
                    yield return z / (float)res;
                    if (terrain == null || data == null || data.heightmapResolution != res) yield break;
                }
                int rows = Mathf.Min(TerrainBand, res - z), cellRows = Mathf.Min(TerrainBand, cells - z);
                Buffer.BlockCopy(data.GetHeights(0, z, res, rows), 0, heights, z * res * sizeof(float), rows * res * sizeof(float));
                if (cellRows > 0) Buffer.BlockCopy(data.GetHoles(0, z, cells, cellRows), 0, solid, z * cells, cellRows * cells);
            }
            gathered.AddTerrain(heights, solid, res, data.size, terrain.GetPosition());
        }

        internal delegate List<ProbeTriangle> CaptureSceneNavMesh(Scene scene, out string source);

        // CaptureLevel chooses a scene's A* graph in an additive setup, or Unity/A* for a single scene. A scene with neither
        // builds its own walking, regardless of what another scene supplied. Visibility judges ALL open scenes, so it also
        // keeps the global Unity NavMesh once: unlike a one-scene probe run it need not assign those triangles to a scene.
        internal static bool ReadNavMesh(VisibilityScene scene, VisibilitySettings settings, out Vector3[] vertices, out int[] indices,
            out string error, CaptureSceneNavMesh captureLevel = null, Func<Collider, bool> walls = null)
        {
            var read = new WalkingRead(settings, walls, inSteps: false, scene, regionGiven: true, captureLevel);
            read.Drain();
            vertices = read.Vertices;
            indices = read.Indices;
            error = read.Error;
            return error == null && vertices != null;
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

        // Whether a wall stands between two floor points: crossed says whether one stands on a segment (VisibilityWalls, on
        // any thread).
        internal static bool Obstructed(Vector3 from, Vector3 to, Func<Vector3, Vector3, bool> crossed) =>
            crossed(from + Vector3.up * ConnectHeight, to + Vector3.up * ConnectHeight);

        // The pieces of the built walking that touch the level's walking (come within reach of one of its triangles, with
        // nothing that blocks between the two: a sealed room a thin wall away is not reached), less their triangles the level's
        // walking already covers whole: the rooms behind its doors. A piece it never touches (a roof, a closed courtyard) is
        // left out, as the level's own NavMesh left it out.
        // The level's unwalkable part (its author's: an A* graph's nodes that are not Walkable) is never walked into: a built
        // triangle near it is dropped before the pieces are found, so no room is reached across it either.
        // workers: how many threads test the triangles at once (1: this one alone). Over 1 only when blocked may be asked from
        // any thread, as the walls' tree may (VisibilityWalls): the result is the same either way.
        internal static List<ProbeTriangle> Joined(List<ProbeTriangle> built, List<ProbeTriangle> level, float reach,
            Func<Vector3, Vector3, bool> blocked = null, List<ProbeTriangle> unwalkable = null, System.Threading.CancellationToken cancel = default,
            int workers = 1, VisibilityCellHashes wallCells = null)
        {
            var result = new List<ProbeTriangle>();
            if (built.Count == 0 || level.Count == 0)
                return result;
            // A triangle's answer hangs on the level's floors and the walls within reach of it alone: kept across reads under
            // their hashes (VisibilityWalkingMemo), when the walls tested are known by theirs (or none are tested).
            bool memo = blocked == null || wallCells != null;
            var floorCells = memo ? new VisibilityCellHashes(VisibilityCellHashes.FloorCell, level) : null;
            ulong setting = VisibilityCellHashes.Mix(0x4A4F494Eul ^ VisibilityCellHashes.Of(reach) ^ (blocked == null ? 1ul : 2ul));
            if (unwalkable != null && unwalkable.Count > 0)
                built = OffUnwalkable(built, unwalkable, cancel);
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
            // Each triangle on its own: what one finds never changes another's test, so the order they run in does not matter.
            var anyNear = new bool[built.Count];
            ForEach(built.Count, workers, cancel, i =>
            {
                var t = built[i];
                VisibilityWalkingMemo.Key key = default;
                bool keyed = false;
                if (memo)
                {
                    var box = t.Bounds;
                    var grow = new Vector3(reach + .05f, 0f, reach + .05f);
                    ulong walls = 0;
                    keyed = floorCells.Around(box.min - grow, box.max + grow, out ulong floors)
                        && (wallCells == null || wallCells.Around(box.min - grow, box.max + grow, out walls));
                    if (keyed)
                    {
                        key = new VisibilityWalkingMemo.Key(setting ^ VisibilityCellHashes.Triangle(t.a, t.b, t.c), floors, walls);
                        if (VisibilityWalkingMemo.TryGet(key, out byte answer))
                        {
                            known[i] = (answer & 1) != 0;
                            anyNear[i] = (answer & 2) != 0;
                            return;
                        }
                    }
                }
                // No cap below a reach a step: the builder's tiles keep a triangle's edges to tens of metres.
                bool all = true, any = false;
                foreach (var p in Samples(t, reach))
                {
                    if (Near(p)) any = true;
                    else all = false;
                }
                known[i] = all;
                anyNear[i] = any;
                if (keyed) VisibilityWalkingMemo.Put(key, (byte)((all ? 1 : 0) | (any ? 2 : 0)));
            });
            for (int i = 0; i < built.Count; i++)
                if (anyNear[i]) touches[labels[i]] = true;
            for (int i = 0; i < built.Count; i++)
                if (touches[labels[i]] && !known[i]) result.Add(built[i]);
            return result;
        }

        // Runs body for 0..count-1, on up to workers threads at once (1: here, in order); throws when cancelled.
        static void ForEach(int count, int workers, System.Threading.CancellationToken cancel, Action<int> body)
        {
            if (workers <= 1 || count < 2)
            {
                for (int i = 0; i < count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    body(i);
                }
                return;
            }
            var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cancel };
            try
            {
                System.Threading.Tasks.Parallel.For(0, count, options, i =>
                {
                    cancel.ThrowIfCancellationRequested();
                    body(i);
                });
            }
            catch (AggregateException error)
            {
                // A cancel stays a cancel; a failure is thrown as itself.
                cancel.ThrowIfCancellationRequested();
                var first = error.Flatten().InnerExceptions[0];
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            }
        }

        // How near the level's unwalkable part a built point must lie for its triangle to be dropped, metres: more than the
        // distance from any point of a triangle to its nearest sample a metre apart, so a strip of any width is found.
        internal const float UnwalkableReach = .75f;

        // How near an open door's collider a piece of the level's unwalkable part must come to be the room behind it, metres:
        // past the wall the door stands in and the strip a bots' graph leaves free round a shut door.
        internal const float DoorReach = 1.5f;

        // The level's unwalkable part less its pieces (triangles joined at corners) that an open door's collider (doors: their
        // world bounds) comes within DoorReach of. A bots' A* graph is scanned with the doors shut, and a tool that marks every
        // node no bot reaches as unwalkable marks the rooms behind them too (a basement, a house's ground floor): such a room is
        // the player's, walked through the open door. A piece no door opens (one its author painted off) stays out.
        // opened: the area of the pieces let in, m². Pure data: safe on a worker.
        internal static List<ProbeTriangle> OpenedByDoors(List<ProbeTriangle> unwalkable, IReadOnlyList<Bounds> doors, out float opened,
            System.Threading.CancellationToken cancel = default)
        {
            opened = 0f;
            if (unwalkable == null || unwalkable.Count == 0 || doors == null || doors.Count == 0) return unwalkable;
            // The doors' boxes, grown by the reach, in cells on the ground.
            const float size = 4f;
            var cells = new Dictionary<Vector2Int, List<int>>();
            var grown = new Bounds[doors.Count];
            for (int d = 0; d < doors.Count; d++)
            {
                var box = doors[d];
                box.Expand(DoorReach * 2f);
                grown[d] = box;
                var lo = Cell(box.min, size);
                var hi = Cell(box.max, size);
                if ((long)(hi.x - lo.x + 1) * (hi.y - lo.y + 1) > 64) continue;
                for (int x = lo.x; x <= hi.x; x++)
                    for (int z = lo.y; z <= hi.y; z++)
                    {
                        var key = new Vector2Int(x, z);
                        if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                        list.Add(d);
                    }
            }
            if (cells.Count == 0) return unwalkable;
            var labels = Pieces(unwalkable).Labels(out int count);
            var open = new bool[count];
            for (int i = 0; i < unwalkable.Count; i++)
            {
                if ((i & 1023) == 0) cancel.ThrowIfCancellationRequested();
                if (open[labels[i]]) continue;
                var t = unwalkable[i];
                var box = t.Bounds;
                var lo = Cell(box.min, size);
                var hi = Cell(box.max, size);
                for (int x = lo.x; x <= hi.x && !open[labels[i]]; x++)
                    for (int z = lo.y; z <= hi.y && !open[labels[i]]; z++)
                    {
                        if (!cells.TryGetValue(new Vector2Int(x, z), out var list)) continue;
                        foreach (int d in list)
                        {
                            if (!grown[d].Intersects(new Bounds(box.Center, box.Size))) continue;
                            // The triangle itself, not only its box, within reach of the door's: its point nearest the door, or
                            // one of its points a quarter metre apart (a corner of the grown box the nearest point passes by).
                            if (!Within(grown[d], t)) continue;
                            open[labels[i]] = true;
                            break;
                        }
                    }
            }
            var kept = new List<ProbeTriangle>(unwalkable.Count);
            var let = new List<ProbeTriangle>();
            for (int i = 0; i < unwalkable.Count; i++)
                (open[labels[i]] ? let : kept).Add(unwalkable[i]);
            opened = Area(let);
            return kept;
        }

        // Whether a point of the triangle lies in the box: the point nearest its centre, else one of points a quarter metre apart.
        static bool Within(Bounds box, ProbeTriangle t)
        {
            if (box.Contains(TriangleBvh.ClosestPointOnTriangle(box.center, t.a, t.b, t.c, out _))) return true;
            foreach (var p in Samples(t, .25f))
                if (box.Contains(p)) return true;
            return false;
        }

        // The built triangles none of whose points comes near the level's unwalkable part.
        internal static List<ProbeTriangle> OffUnwalkable(List<ProbeTriangle> built, List<ProbeTriangle> unwalkable,
            System.Threading.CancellationToken cancel = default) => OffUnwalkable(built, unwalkable, out _, cancel);

        // The same, with the triangles near the unwalkable part as `on`.
        internal static List<ProbeTriangle> OffUnwalkable(List<ProbeTriangle> built, List<ProbeTriangle> unwalkable,
            out List<ProbeTriangle> on, System.Threading.CancellationToken cancel = default)
        {
            var near = new TriangleCells(unwalkable, UnwalkableReach);
            var kept = new List<ProbeTriangle>(built.Count);
            on = new List<ProbeTriangle>();
            foreach (var t in built)
            {
                cancel.ThrowIfCancellationRequested();
                bool off = true;
                foreach (var p in Samples(t, 1f))
                    if (near.Any(p, null)) { off = false; break; }
                (off ? kept : on).Add(t);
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
        // Navigation window bake (the scene file's NavMeshSettings) or a NavMeshSurface with data (WalkingRead.OwnBake). Such a
        // scene is never given a NavMesh built from its colliders, which could add places its bake does not let the player reach.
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

        // Only this scene's targets and solid colliders set its build bounds (WalkingRead.NavigationRegionSteps). Colliders
        // include the floor below a raised target, even if it has no renderer; another scene's distant targets must not
        // enlarge this build or ground filter.

        // Whether a terrain has a hole in its cells from (x0, z0) up to (x1, z1); solid: true where there is ground, by row.
        internal static bool AnyHole(bool[,] solid, int z0, int z1, int x0, int x1)
        {
            for (int z = z0; z < z1; z++)
                for (int x = x0; x < x1; x++)
                    if (!solid[z, x]) return true;
            return false;
        }

        internal static string PlaceSpacing(VisibilityPlaces.Layout layout) =>
            layout.edgeSpacing < layout.spacing - 1e-4f ? $"{UiNumber.Of(layout.edgeSpacing, "0.##")} m at the edges, {UiNumber.Of(layout.spacing, "0.##")} m in the open" : $"{UiNumber.Of(layout.spacing, "0.##")} m";

        internal static Vector3[] GridOnTriangles(Vector3[] vertices, int[] indices, float spacing, int limit)
        {
            var cells = VisibilityPlaces.Cells(vertices, indices, spacing, limit);
            return cells == null ? null : VisibilityPlaces.Flatten(cells);
        }

        /// <summary>
        /// What of a renderer, besides being shown at all (on, its shadow mode not Shadows Only), bears on the view: its
        /// materials and a skinned one's mesh.
        /// </summary>
        internal static string ViewSignature(Renderer renderer)
        {
            var parts = new List<string>();
            // A skinned renderer holds its mesh itself (a MeshRenderer's is on its MeshFilter, another component's change).
            if (renderer is SkinnedMeshRenderer skinned)
                parts.Add(skinned.sharedMesh == null ? "mesh:0" : "mesh:" + skinned.sharedMesh.GetInstanceID());
            foreach (var material in renderer.sharedMaterials)
                parts.Add(material == null ? "0" : material.GetInstanceID() + ":" + material.renderQueue);
            return string.Join("|", parts);
        }

        /// <summary>What of a material bears on the view: whether it blocks, where its holes are cut, which faces it shows.</summary>
        internal static string SurfaceSignature(Material material)
        {
            string surface = material.renderQueue + "|" + (SetUpTransparent(material) ? "clear" : "") + "|" + (BothSides(material) ? "both" : "");
            if (!VisibilityCutout.IsCutout(material)) return surface;
            var (texture, property) = VisibilityCutout.AlphaTexture(material);
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            return string.Join("|", surface, VisibilityCutout.Cutoff(material).ToString("R", invariant),
                VisibilityCutout.ColourAlpha(material).ToString("R", invariant),
                texture == null ? "" : texture.GetInstanceID() + "|" + VisibilityCutout.Tiling(material, property).ToString("F4"));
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
