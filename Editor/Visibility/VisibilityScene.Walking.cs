// VisibilityScene.Walking.cs — where the player walks in the open scenes (the walking the places lie on), read in steps so
// the editor is not held: WalkingRead. What needs Unity runs on the main thread in short steps (the hierarchy walked a few
// objects a step, Unity's NavMesh read, the A* graph read a few nodes a step, a NavMesh built from the colliders by Unity's
// own asynchronous build); what is plain data runs on a worker over copies taken before (the triangles filtered, the ground
// kept, the rooms behind doors joined, the parkour climbed), and a wall test the joining asks for runs on the workers
// against the walls read once into a tree (VisibilityWalls): no physics ray on the main thread. Read whole (inSteps off) the same steps run one after the other
// in one call, as before: ReadWalking and ReadNavMesh do that, and give the same walking.
// A read that is given up (Cancel, a script reload, an error) cancels its worker, cancels and destroys the NavMesh data it
// built; a read during which a scene was opened, closed or created gives no walking.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class VisibilityScene
    {
        /// <summary>
        /// Where the player walks in the open scenes for these settings, read in steps (Run, for a UiJob's sliced stage) or
        /// whole (Drain). Walking and Error once over; Timings says where the time went.
        /// </summary>
        internal sealed class WalkingRead : IDisposable
        {
            /// <summary>A frame's time for the read's main-thread steps, seconds: the job's slice (UiJob.InSlices).</summary>
            internal const double SliceSeconds = .006;
            // A main-thread step's share of time before it gives the frame back, ms. The job's slice holds several.
            const double StepMs = 1.0;
            // A frame's time for the wall tests a worker asks for, per step, ms.
            const double PumpMs = 1.0;

            readonly VisibilitySettings settings;
            readonly Func<Collider, bool> walls;
            readonly bool inSteps;
            readonly CaptureSceneNavMesh captureLevel;
            // The objects judged, whose bounds set each scene's build region, and the notes.
            readonly VisibilityScene region;
            readonly bool regionGiven;
            readonly CancellationTokenSource cancel = new CancellationTokenSource();
            readonly MainCalls calls;
            readonly Stopwatch step = new Stopwatch();
            Task working;
            // The build region of each scene that needed one: a renderer that reaches past it later changes the walking
            // (VisibilityWalkingChanges).
            readonly List<VisibilityWalking.Region> regions = new List<VisibilityWalking.Region>();
            // The NavMesh builds under way: Dispose frees them, wherever the steps were given up.
            readonly List<ProbeNavMeshBuild> builds = new List<ProbeNavMeshBuild>();
            bool scenesChanged, disposed, watching;
            float progress;

            /// <summary>
            /// A read of the walking for these settings, its region set by the objects a run judges; walls: whether a collider
            /// stops the player in a NavMesh built from the colliders (null: the settings' doors stand open).
            /// </summary>
            internal WalkingRead(VisibilitySettings settings, bool inSteps, Func<Collider, bool> walls = null)
                : this(settings, walls ?? new Reader(settings).Walls, inSteps, new VisibilityScene(), false, null) { }

            /// <summary>The NavMesh alone for a scene already captured (ReadNavMesh): its targets set the regions, its notes are added to.</summary>
            internal WalkingRead(VisibilitySettings settings, Func<Collider, bool> walls, bool inSteps, VisibilityScene region, bool regionGiven,
                CaptureSceneNavMesh captureLevel)
            {
                this.settings = settings;
                this.walls = walls;
                this.inSteps = inSteps;
                this.region = region;
                this.regionGiven = regionGiven;
                this.captureLevel = captureLevel;
                calls = new MainCalls(cancel.Token, inline: !inSteps);
            }

            /// <summary>The walking; null until the read ended well.</summary>
            internal VisibilityWalking Walking { get; private set; }

            /// <summary>Why there is no walking; null while the read goes well.</summary>
            internal string Error { get; private set; }

            /// <summary>What the read does now, in words, for the progress strip.</summary>
            internal string Doing { get; private set; }

            internal VisibilityReadTimings Timings { get; } = new VisibilityReadTimings();

            // The NavMesh's triangles as ReadNavMesh gives them, once the read ended well.
            internal Vector3[] Vertices { get; private set; }
            internal int[] Indices { get; private set; }

            /// <summary>The read in steps, each timed; Dispose (also of the steps given up half-way) frees what it holds.</summary>
            internal IEnumerator<float> Run()
            {
                var inner = Steps();
                try
                {
                    while (true)
                    {
                        Timings.StepFrom(Timings.Now);
                        step.Restart();
                        bool more;
                        try { more = inner.MoveNext(); }
                        finally { Timings.StepTo(Timings.Now, UiJob.SliceFrames); }
                        if (!more) break;
                        if (scenesChanged)
                        {
                            Fail(ScenesChangedWords);
                            yield break;
                        }
                        yield return inner.Current;
                    }
                    if (scenesChanged)
                        Fail(ScenesChangedWords);
                }
                finally
                {
                    inner.Dispose();
                    Dispose();
                }
            }

            const string ScenesChangedWords = "A scene was opened or closed while the walking was read: read it again for the scenes as they are now.";

            /// <summary>Whether a scene was opened, closed or created while the walking was read (it gave no walking then).</summary>
            internal bool ScenesChanged => scenesChanged;

            /// <summary>The read whole, in one call.</summary>
            internal void Drain() => ProbeHierarchyWalk.Drain(Run());

            void Fail(string why)
            {
                if (Error == null) Error = why;
                Walking = null;
                Vertices = null;
                Indices = null;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                Watch(false);
                cancel.Cancel();
                foreach (var build in builds) build.Dispose();
                builds.Clear();
                Timings.Finish();
                // A worker still at its data when the read is given up ends on its own (it reads its token often, and a wall
                // test it waits for is cancelled); nothing of it is used, and scripts reload once it has ended.
                if (working != null && !working.IsCompleted)
                {
                    try { working.Wait(2, CancellationToken.None); }
                    catch (AggregateException)
                    {
                        // Its error or its cancellation is of no use now: the read is given up.
                    }
                }
                if (working != null && !working.IsCompleted)
                    UiJob.LeaveBehind("Visibility", "Reading where the player walks", working, cancel);
                else
                    cancel.Dispose();
                var (kept, made) = VisibilityWalkingMemo.Take();
                if (kept + made > 0)
                    UvtLog.Info($"[Visibility] Reading where the player walks: {UiNumber.Count(kept)} tests taken from earlier reads (nothing near them changed), {UiNumber.Count(made)} made.");
                if (inSteps || Timings.Total > 1000)
                    UvtLog.Info(Timings.Report("[Visibility] Reading where the player walks" + (Error != null ? " (" + Error + ")" : Walking == null && Vertices == null ? " (given up)" : "")));
            }

            void Watch(bool on)
            {
                if (on == watching) return;
                watching = on;
                if (on)
                {
                    EditorSceneManager.sceneOpened += Opened;
                    EditorSceneManager.sceneClosed += Closed;
                    EditorSceneManager.newSceneCreated += Created;
                }
                else
                {
                    EditorSceneManager.sceneOpened -= Opened;
                    EditorSceneManager.sceneClosed -= Closed;
                    EditorSceneManager.newSceneCreated -= Created;
                }
            }

            void Opened(Scene scene, OpenSceneMode mode) => scenesChanged = true;
            void Closed(Scene scene) => scenesChanged = true;
            void Created(Scene scene, NewSceneSetup setup, NewSceneMode mode) => scenesChanged = true;

            // Whether the step has had its share: the frame goes back to the editor. Never while read whole.
            bool Due()
            {
                if (!inSteps || step.Elapsed.TotalMilliseconds < StepMs) return false;
                step.Restart();
                return true;
            }

            VisibilityReadTimings.Part Begin(string scene, string name)
            {
                Doing = string.IsNullOrEmpty(scene) ? name : scene + ": " + name;
                return Timings.Begin(scene, name);
            }

            // Plain-data work on a worker (in the call, read whole), its answer to take on the main thread. The frames it
            // runs answer the wall tests it asks for.
            IEnumerator<float> Pure<T>(string scene, string name, Func<CancellationToken, T> work, Action<T> take)
            {
                var part = Begin(scene, name);
                var token = cancel.Token;
                if (!inSteps)
                {
                    take(work(token));
                    yield break;
                }
                var task = Task.Run(() =>
                {
                    var clock = Stopwatch.StartNew();
                    try { return work(token); }
                    finally { Timings.Worker(part, clock.Elapsed.TotalMilliseconds); }
                }, token);
                working = task;
                while (!task.IsCompleted)
                {
                    if (!calls.Pump(PumpMs, task)) UiJob.RestOfFrame();
                    yield return progress;
                }
                working = null;
                take(task.GetAwaiter().GetResult());
            }

            // How many workers test walls at once: the tests ask nothing of the main thread, read whole as in steps.
            static int Workers => Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1));

            // The colliders that stop the player read a root's at a time on the main thread, then built into a tree on a worker.
            IEnumerator<float> Walls(Func<Collider, bool> blocks, Action<VisibilityWalls> take)
            {
                Begin("", "Walls: the colliders that stop the player");
                var capture = new VisibilityWalls.Capture(blocks);
                float from = progress;
                var reading = capture.Run(Due);
                while (reading.MoveNext()) yield return progress = from;
                bool taken = false;
                var build = Pure("", "Walls: their triangles in a tree", token => VisibilityWalls.Build(capture, token), read => { taken = true; take(read); });
                try
                {
                    while (build.MoveNext()) yield return progress;
                }
                finally
                {
                    // Left before the tree was taken (cancelled, stopped): the build still running frees what it makes.
                    if (!taken && working is Task<VisibilityWalls> left) DisposeWhenDone(left);
                }
            }

            // A tree from a worker the read no longer waits for: freed when that worker ends, never while it runs.
            static void DisposeWhenDone(Task<VisibilityWalls> task) =>
                task.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result?.Dispose(); }, TaskScheduler.Default);

            // The walls' tree once the read is over: at once, or when the worker still testing it ends.
            void Release(VisibilityWalls walls)
            {
                if (walls == null) return;
                var still = working;
                if (still != null && !still.IsCompleted)
                    still.ContinueWith(_ => walls.Dispose(), TaskScheduler.Default);
                else
                    walls.Dispose();
            }

            IEnumerator<float> Steps()
            {
                Watch(true);
                if (!regionGiven)
                {
                    using (var objects = Region())
                        while (objects.MoveNext()) yield return progress;
                }
                using (var navMesh = NavMesh(region, walls))
                    while (navMesh.MoveNext()) yield return progress;
                if (Error != null || Vertices == null) yield break;
                var walking = new VisibilityWalking { vertices = Vertices, indices = Indices, key = VisibilityWalking.Key(settings) };
                walking.notes.AddRange(region.notes);
                walking.regions.AddRange(regions);
                Walking = walking;
                progress = 1f;
            }

            // The objects a run judges, read without their meshes: their bounds set each scene's build region.
            IEnumerator<float> Region()
            {
                Begin("", "Objects: walking the hierarchy");
                var listing = new Listing(settings);
                var walk = listing.Run(Due);
                while (walk.MoveNext()) yield return progress = .1f * walk.Current;
                Begin("", "Objects: their bounds");
                foreach (var listed in listing.Result)
                {
                    if (listed.isTarget && listed.gameObject != null)
                    {
                        bool any = false;
                        Bounds bounds = default;
                        foreach (var r in listed.judged)
                        {
                            if (r == null) continue;
                            if (any) bounds.Encapsulate(r.bounds);
                            else { bounds = r.bounds; any = true; }
                        }
                        if (any) region.targets.Add(new VisibilityTarget { gameObject = listed.gameObject, group = listed.group, bounds = bounds });
                    }
                    if (Due()) yield return progress;
                }
            }

            // Notes a scene's build region (none: an empty one, which any renderer of the scene reaches past).
            void NoteRegion(Scene scene, bool any, Bounds bounds) =>
                regions.Add(new VisibilityWalking.Region
                {
                    scene = VisibilityWalkingChanges.SceneKey(scene),
                    handle = scene.handle,
                    bounds = any ? bounds : new Bounds(new Vector3(float.NaN, float.NaN, float.NaN), Vector3.zero),
                });

            // ReadNavMesh's work in steps: Vertices and Indices, or Error.
            IEnumerator<float> NavMesh(VisibilityScene scene, Func<Collider, bool> walls)
            {
                var all = new Bounds(Vector3.zero, Vector3.one * 1e7f);
                var triangles = new List<ProbeTriangle>();
                // Unity's baked NavMesh of every open scene, read once: an additive scene's own capture leaves it out.
                var baked = new List<ProbeTriangle>();
                if (SceneManager.sceneCount > 1)
                {
                    Begin("", "Unity's NavMesh: read (CalculateTriangulation)");
                    var mesh = ProbeNavMeshCapture.Triangulate();
                    yield return progress;
                    var filter = Pure("", "Unity's NavMesh: its triangles", _ => ProbeNavMeshCapture.FromTriangulation(mesh, all), baked.AddRange);
                    while (filter.MoveNext()) yield return progress;
                    triangles.AddRange(baked);
                    if (triangles.Count > 0)
                        scene.notes.Add("Places read from Unity's baked NavMesh of the open scenes.");
                }

                var rules = ProbeSceneRules.Project;
                // The lowest pose the player takes: a passage only crouched through is walked too.
                float pose = settings.crouchEyeHeight > .05f ? Mathf.Min(settings.eyeHeight, settings.crouchEyeHeight) : settings.eyeHeight;
                var walk = new ProbeOutdoorSettings { PoseHeight = Mathf.Max(.5f, pose), AgentRadius = Mathf.Max(.05f, settings.playerRadius) };
                // A collider the room build kept as a wall, the same test: it stops the player on any layer (Ignore Raycast too),
                // is not in an excluded area, and is not open (a door). Main thread: asked once per collider when the walls are read.
                var references = new Dictionary<Scene, (Transform root, ProbeSceneRules rules)>();
                // The open doors' colliders, as the walls are read (OpenedByDoors).
                var doors = new List<Bounds>();
                bool Blocks(Collider collider)
                {
                    if (collider == null) return false;
                    var owner = collider.gameObject.scene;
                    // The rules as they are: room keys (ForScene) play no part in a wall test, and finding them walks a whole scene.
                    if (!references.TryGetValue(owner, out var reference))
                        references[owner] = reference = (ProbeSceneCapture.ReferenceRoot(owner, rules), rules);
                    if (!ProbeColliderCapture.StopsPlayer(collider, reference.root, reference.rules.playerLayer)
                        || reference.rules.Areas != null && reference.rules.Areas.IsExcluded(collider.transform))
                        return false;
                    if (walls == null || walls(collider)) return true;
                    // Would stop the player but stands open: a door, whose room the level's unwalkable part may hold.
                    doors.Add(collider.bounds);
                    return false;
                }
                // The walls as triangles in a tree, read once when a wall test is first needed: the tests run on the workers,
                // never a physics ray on the main thread.
                VisibilityWalls wallTree = null;
                bool Walled(Vector3 from, Vector3 to) => Obstructed(from, to, wallTree.Crossed);
                bool OverWalled(Vector3 from, Vector3 to) => OverObstructed(from, to, wallTree.Crossed);
                try
                {

                    // Every scene's floors a NavMesh built from the colliders walks, and every level's unwalkable part: what parkour
                    // climbs onto, and what it never does.
                    var climbing = new List<ProbeTriangle>();
                    var climbingUnwalkable = new List<ProbeTriangle>();
                    Type astarType = null;
                    bool astarLooked = false;
                    int sceneCount = SceneManager.sceneCount;
                    for (int s = 0; s < SceneManager.sceneCount; s++)
                    {
                        var each = SceneManager.GetSceneAt(s);
                        if (!each.isLoaded) continue;
                        string name = each.name;
                        float sceneFrom = .1f + .75f * s / Mathf.Max(1, sceneCount);
                        progress = sceneFrom;
                        // The level's unwalkable part, read only from its own NavMesh (a capture passed in has none).
                        var unwalkable = new List<ProbeTriangle>();
                        string source = null;
                        var local = new List<ProbeTriangle>();
                        if (captureLevel != null)
                        {
                            Begin(name, "The level's NavMesh (given)");
                            local = captureLevel(each, out source);
                        }
                        else
                        {
                            if (!astarLooked)
                            {
                                Begin("", "A* Pathfinding: its type");
                                astarType = ProbeAstarCapture.AstarType();
                                astarLooked = true;
                            }
                            var level = CaptureLevel(each, astarType, local, unwalkable, named => source = named);
                            while (level.MoveNext()) yield return progress;
                        }
                        // Every level's unwalkable part is climbed onto only, also one from a scene that adds no floors of its own.
                        climbingUnwalkable.AddRange(unwalkable);
                        bool built = false;
                        // Everything a NavMesh built from the colliders walks, reached or not: what parkour climbs onto.
                        List<ProbeTriangle> climbable = null;
                        // The scene's build region, read once when first needed.
                        bool regionRead = false, hasRegion = false;
                        Bounds sceneRegion = default;
                        // A scene whose region the baked NavMesh already covers keeps its authored bounds: no NavMesh is built from its
                        // colliders past where its own bake lets the player walk.
                        if (local.Count == 0 && ProbeNavMeshCapture.Available)
                        {
                            bool ownBake = false;
                            var bake = OwnBake(each, found => ownBake = found);
                            while (bake.MoveNext()) yield return progress;
                            if (!ownBake)
                            {
                                var regionSteps = NavigationRegionSteps(scene, each, (any, bounds) => { hasRegion = any; sceneRegion = bounds; NoteRegion(each, any, bounds); });
                                while (regionSteps.MoveNext()) yield return progress;
                                regionRead = true;
                                bool covered = false;
                                if (hasRegion)
                                {
                                    var cover = Pure(name, "Baked NavMesh: covers the region?", _ => Covers(baked, sceneRegion), found => covered = found);
                                    while (cover.MoveNext()) yield return progress;
                                }
                                if (hasRegion && !covered)
                                {
                                    // The rules as they are: the build reads the reference root, the player's layer and the areas, never
                                    // the room keys ForScene would walk the whole scene for.
                                    using (var build = new ProbeNavMeshBuild(each, sceneRegion, rules, ProbeNavMeshCapture.AgentFor(walk), walls, null, inSteps))
                                    {
                                        var building = Build(name, "NavMesh from its colliders", build);
                                        while (building.MoveNext()) yield return progress;
                                        var buildRegion = sceneRegion;
                                        var keep = Pure(name, "NavMesh from its colliders: what it added, the ground kept", token =>
                                        {
                                            var added = build.Built ? ProbeNavMeshCapture.Added(build.Before, build.After, buildRegion) : new List<ProbeTriangle>();
                                            var ground = ProbeNavMeshCapture.KeepGround(added, walk.GroundShare, out _, walk.MaxRaisedFloor, token);
                                            // A graph whose nodes are all unwalkable gives no places, and the built walking stays off them too.
                                            if (unwalkable.Count > 0) ground = OffUnwalkable(ground, unwalkable, token);
                                            return (added, ground);
                                        }, result => { climbable = result.added; local = result.ground; });
                                        while (keep.MoveNext()) yield return progress;
                                        builds.Remove(build);
                                    }
                                    source = "a NavMesh built for the player from the colliders";
                                    built = true;
                                }
                            }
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
                            && ProbeNavMeshCapture.Available)
                        {
                            if (!regionRead)
                            {
                                var regionSteps = NavigationRegionSteps(scene, each, (any, bounds) => { hasRegion = any; sceneRegion = bounds; NoteRegion(each, any, bounds); });
                                while (regionSteps.MoveNext()) yield return progress;
                            }
                            if (hasRegion)
                            {
                                // Every open scene's colliders block: a building of another scene stops this one's walking at its walls.
                                using (var build = new ProbeNavMeshBuild(each, sceneRegion, rules, ProbeNavMeshCapture.AgentFor(walk), walls, Loaded(), inSteps))
                                {
                                    var building = Build(name, "NavMesh of the rooms from the colliders", build);
                                    while (building.MoveNext()) yield return progress;
                                    var buildRegion = sceneRegion;
                                    var added = Pure(name, "NavMesh of the rooms: what it added",
                                        _ => build.Built ? ProbeNavMeshCapture.Added(build.Before, build.After, buildRegion) : new List<ProbeTriangle>(),
                                        result => climbable = result);
                                    while (added.MoveNext()) yield return progress;
                                    builds.Remove(build);
                                }
                                if (settings.walkIntoRooms)
                                {
                                    if (wallTree == null)
                                    {
                                        // Disposed when the read is left mid-way, so a tree it was still building is freed too.
                                        using (var reading = Walls(Blocks, read => wallTree = read))
                                            while (reading.MoveNext()) yield return progress;
                                    }
                                    List<ProbeTriangle> joined = null;
                                    var built2 = climbable;
                                    var doorsNow = doors.ToArray();
                                    float opened = 0f;
                                    var join = Pure(name, "Rooms behind doors: pieces joined (wall rays on workers)",
                                        token =>
                                        {
                                            var shut = OpenedByDoors(unwalkable, doorsNow, out float let, token);
                                            return (Joined(built2, reach, RoomReach, Walled, shut, token, Workers, wallTree.Cells), let);
                                        },
                                        result => { joined = result.Item1; opened = result.Item2; });
                                    while (join.MoveNext()) yield return progress;
                                    if (opened > 0f)
                                        scene.notes.Add($"Rooms in {each.name} its NavMesh marks unwalkable but an open door leads into (its graph " +
                                            $"scanned with the doors shut) are walked: {UiNumber.Of(opened, "0")} m².");
                                    if (joined.Count > 0)
                                    {
                                        triangles.AddRange(joined);
                                        reach.AddRange(joined);
                                        scene.notes.Add($"Places in {each.name} added past its NavMesh's edge (rooms behind doors), walked from the colliders: {UiNumber.Of(Area(joined), "0")} m².");
                                    }
                                }
                            }
                        }
                        if (!settings.parkour || climbable == null || climbable.Count == 0) continue;
                        // Climbed once for every open scene together: a chain of moves crosses from one scene's floors to another's.
                        climbing.AddRange(climbable);
                    }
                    progress = .85f;
                    if (climbing.Count > 0 && triangles.Count > 0)
                    {
                        if (wallTree == null)
                        {
                            // Disposed when the read is left mid-way, so a tree it was still building is freed too.
                            using (var reading = Walls(Blocks, read => wallTree = read))
                                while (reading.MoveNext()) yield return progress;
                        }
                        List<ProbeTriangle> climbed = null;
                        var doorsAll = doors.ToArray();
                        var climb = Pure("", "Parkour: floors climbed (wall rays on workers)",
                            token => Climbed(climbing, triangles, Parkour.For(settings, walk.AgentRadius), OverWalled,
                                OpenedByDoors(climbingUnwalkable, doorsAll, out _, token), token, Workers, wallTree.Cells),
                            result => climbed = result);
                        while (climb.MoveNext()) yield return progress;
                        if (climbed.Count > 0)
                        {
                            triangles.AddRange(climbed);
                            scene.notes.Add($"Places added where parkour gets the player (climbing up to {UiNumber.Of(settings.climbHeight, "0.##")} m, " +
                                $"jumping {UiNumber.Of(settings.jumpGap, "0.##")} m, dropping {UiNumber.Of(settings.dropHeight, "0.##")} m): {UiNumber.Of(Area(climbed), "0")} m².");
                        }
                    }
                    progress = .95f;
                    if (triangles.Count == 0 && !ProbeNavMeshCapture.Available)
                    {
                        Fail("The tab cannot tell where the player can stand: Unity's AI module (com.unity.modules.ai) is off in this project, and the open " +
                            "scenes have no A* Pathfinding graph. Turn on AI among the built-in packages in the Package Manager, then press Calculate.");
                        yield break;
                    }
                    if (triangles.Count == 0)
                    {
                        Fail("The tab does not know where the player can stand: the open scenes have no NavMesh (Unity's or A* Pathfinding's), and none " +
                            "could be built from their colliders. Bake one (Window ▸ AI ▸ Navigation), give the floors colliders, or check the Player Layer in " +
                            "the scene rules (Project Settings ▸ Mesh Lab).");
                        yield break;
                    }
                    Vector3[] vertices = null;
                    int[] indices = null;
                    var flat = Pure("", "The walking as one mesh", token =>
                    {
                        var v = new Vector3[triangles.Count * 3];
                        var i = new int[triangles.Count * 3];
                        for (int t = 0; t < triangles.Count; t++)
                        {
                            if ((t & 4095) == 0) token.ThrowIfCancellationRequested();
                            v[t * 3] = triangles[t].a;
                            v[t * 3 + 1] = triangles[t].b;
                            v[t * 3 + 2] = triangles[t].c;
                            i[t * 3] = t * 3;
                            i[t * 3 + 1] = t * 3 + 1;
                            i[t * 3 + 2] = t * 3 + 2;
                        }
                        return (v, i);
                    }, result => { vertices = result.v; indices = result.i; });
                    while (flat.MoveNext()) yield return progress;
                    Vertices = vertices;
                    Indices = indices;
                }
                finally
                {
                    Release(wallTree);
                }
            }

            // CaptureLevel in steps: the scene's own A* graph with other scenes open, else Unity's NavMesh, else its A* graph.
            IEnumerator<float> CaptureLevel(Scene scene, Type astarType, List<ProbeTriangle> local, List<ProbeTriangle> unwalkable, Action<string> source)
            {
                string name = scene.name;
                if (SceneManager.sceneCount > 1)
                {
                    var astar = new List<ProbeTriangle>();
                    string named = null;
                    var read = AstarRead(scene, astarType, astar, unwalkable, found => named = found);
                    while (read.MoveNext()) yield return progress;
                    // Unity's triangulation is of every open scene together and says no triangle's scene: with others open it
                    // is not taken (the run builds the walking from this scene's colliders instead).
                    if (astar.Count > 0)
                    {
                        local.AddRange(astar);
                        source(named);
                    }
                    yield break;
                }
                Begin(name, "Unity's NavMesh: read (CalculateTriangulation)");
                var mesh = ProbeNavMeshCapture.Triangulate();
                yield return progress;
                List<ProbeTriangle> unity = null;
                var filter = Pure(name, "Unity's NavMesh: its triangles", _ => ProbeNavMeshCapture.FromTriangulation(mesh, new Bounds(Vector3.zero, Vector3.one * 1e7f)),
                    result => unity = result);
                while (filter.MoveNext()) yield return progress;
                if (unity.Count > 0)
                {
                    local.AddRange(unity);
                    source("Unity's baked NavMesh");
                    yield break;
                }
                var graph = AstarRead(scene, astarType, local, unwalkable, source);
                while (graph.MoveNext()) yield return progress;
            }

            // A scene's A* graph in steps, each part of it timed as its own (its cache is read on a worker).
            IEnumerator<float> AstarRead(Scene scene, Type astarType, List<ProbeTriangle> into, List<ProbeTriangle> unwalkable, Action<string> source)
            {
                var part = Begin(scene.name, "A* graph: read");
                return ProbeAstarCapture.Capturing(scene, astarType, into, unwalkable, source, Due,
                    stage => part = Begin(scene.name, stage), ms => Timings.Worker(part, ms), cancel.Token);
            }

            // HasOwnBake in steps: a NavMeshSurface with data (the hierarchy walked, inactive objects too), else the scene file
            // read on a worker.
            IEnumerator<float> OwnBake(Scene scene, Action<bool> found)
            {
                Begin(scene.name, "Own bake: NavMeshSurface components");
                var behaviours = new List<Behaviour>();
                var walk = ProbeHierarchyWalk.Components(scene.GetRootGameObjects(), true, behaviours, Due);
                while (walk.MoveNext()) yield return progress;
                foreach (var behaviour in behaviours)
                {
                    if (behaviour == null || behaviour.GetType().Name != "NavMeshSurface") continue;
                    var data = behaviour.GetType().GetProperty("navMeshData")?.GetValue(behaviour) as UnityEngine.Object;
                    if (data != null)
                    {
                        found(true);
                        yield break;
                    }
                }
                string path = scene.path;
                var file = Pure(scene.name, "Own bake: the scene file's NavMeshSettings", _ => SceneFileBake(path), found);
                while (file.MoveNext()) yield return progress;
            }

            // NavigationRegion in steps.
            IEnumerator<float> NavigationRegionSteps(VisibilityScene captured, Scene scene, Action<bool, Bounds> take)
            {
                Begin(scene.name, "Build region: the colliders");
                Bounds bounds = default;
                bool any = false;
                foreach (var target in captured.targets)
                {
                    if (target.gameObject == null || target.gameObject.scene != scene) continue;
                    if (any) bounds.Encapsulate(target.bounds);
                    else { bounds = target.bounds; any = true; }
                    // An edit of its mesh that moves the bounds moves the region (VisibilityWalkingChanges); a part's LODGroup
                    // is noted whole, as it is when it is one object.
                    VisibilityWalkingChanges.NoteRegionMeshes(target.group != null ? target.group : target.gameObject);
                    if (Due()) yield return progress;
                }
                var colliders = new List<Collider>();
                var walk = ProbeHierarchyWalk.Components(scene.GetRootGameObjects(), false, colliders, Due);
                while (walk.MoveNext()) yield return progress;
                foreach (var collider in colliders)
                {
                    if (collider == null || !collider.enabled || collider.isTrigger) continue;
                    if (any) bounds.Encapsulate(collider.bounds);
                    else { bounds = collider.bounds; any = true; }
                    if (Due()) yield return progress;
                }
                if (any) bounds.Expand(2f);
                take(any, bounds);
            }

            // A build's steps, each of its stages timed as a part of its own; the frames Unity builds in are given back.
            IEnumerator<float> Build(string scene, string what, ProbeNavMeshBuild build)
            {
                builds.Add(build);
                try
                {
                    var inner = BuildSteps(scene, what, build);
                    while (inner.MoveNext()) yield return inner.Current;
                }
                // An edit of a mesh the build read changes the walking (VisibilityWalkingChanges).
                finally { VisibilityWalkingChanges.NoteColliderMeshes(build.SourceMeshes); }
            }

            IEnumerator<float> BuildSteps(string scene, string what, ProbeNavMeshBuild build)
            {
                string doing = null;
                var steps = build.Run(Due);
                while (true)
                {
                    if (build.Doing != doing)
                    {
                        doing = build.Doing;
                        Begin(scene, what + ": " + (doing ?? "starting"));
                    }
                    if (!steps.MoveNext()) break;
                    if (build.Doing != doing)
                    {
                        doing = build.Doing;
                        Begin(scene, what + ": " + doing);
                    }
                    if (build.Waiting) UiJob.RestOfFrame();
                    yield return progress;
                }
            }
        }

        /// <summary>
        /// Calls workers need made on the main thread (a physics ray): a worker asks and waits, the main thread answers
        /// in its steps, a short share of a frame each (Pump), every call asked meanwhile, from any number of workers at once.
        /// Read whole (inline) a call is made where it is asked.
        /// </summary>
        internal sealed class MainCalls
        {
            // How long Pump waits for the workers' next call before it gives the frame back, ms.
            const double WaitMs = .1;

            sealed class Asked
            {
                internal Func<bool> made;
                internal bool answer;
                internal Exception failure;
                internal readonly SemaphoreSlim done = new SemaphoreSlim(0);
            }

            readonly CancellationToken token;
            readonly bool inline;
            readonly System.Collections.Concurrent.ConcurrentQueue<Asked> queue = new System.Collections.Concurrent.ConcurrentQueue<Asked>();
            long answered;

            internal MainCalls(CancellationToken token, bool inline)
            {
                this.token = token;
                this.inline = inline;
            }

            /// <summary>How many calls were answered.</summary>
            internal long Answered => Interlocked.Read(ref answered);

            /// <summary>
            /// How many workers may ask at once: one here when the calls are made where they are asked (they are on the main
            /// thread then), else as many as the machine has cores to spare.
            /// </summary>
            internal int Workers => inline ? 1 : Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1));

            /// <summary>On a worker: the call made on the main thread, its answer once it is made. Throws when cancelled.</summary>
            internal bool Call(Func<bool> made)
            {
                if (inline) return made();
                token.ThrowIfCancellationRequested();
                var asked = new Asked { made = made };
                queue.Enqueue(asked);
                // A call asked but never answered (the read is cancelled) is let go by the token; Pump answers none after.
                asked.done.Wait(token);
                asked.done.Dispose();
                if (asked.failure != null) ExceptionDispatchInfo.Capture(asked.failure).Throw();
                return asked.answer;
            }

            /// <summary>
            /// On the main thread: makes the calls the workers ask for, for up to budget ms; true when it made any. Gives
            /// the frame back as soon as no worker has asked for a moment (they are at their own work) or the work has ended.
            /// </summary>
            internal bool Pump(double budget, Task worker)
            {
                var clock = Stopwatch.StartNew();
                bool any = false;
                while (clock.Elapsed.TotalMilliseconds < budget && !token.IsCancellationRequested)
                {
                    if (!queue.TryDequeue(out var asked))
                    {
                        double from = clock.Elapsed.TotalMilliseconds;
                        bool got = false;
                        while (!worker.IsCompleted && clock.Elapsed.TotalMilliseconds - from < WaitMs)
                        {
                            if (queue.TryDequeue(out asked)) { got = true; break; }
                            Thread.SpinWait(20);
                        }
                        if (!got) break;
                    }
                    try { asked.answer = asked.made(); }
                    catch (Exception error) { asked.failure = error; asked.answer = false; }
                    Interlocked.Increment(ref answered);
                    any = true;
                    try { asked.done.Release(); }
                    catch (ObjectDisposedException) { /* the worker stopped waiting: the read was cancelled */ }
                }
                return any;
            }
        }
    }
}
