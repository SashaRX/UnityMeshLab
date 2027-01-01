// ProbeNavMeshBuild.cs — one NavMesh built from the colliders that stop the player (ProbeNavMeshCapture.Build), in steps so
// the editor is not held: the colliders are gathered a few objects a step, the build runs as Unity's own asynchronous
// NavMesh update (NavMeshBuilder.UpdateNavMeshDataAsync, on Unity's job threads) watched from the editor update, and the
// NavMesh is read before and after the data is added. Read whole in one call (inSteps off) it builds with
// NavMeshBuilder.UpdateNavMeshData, the same update made in one call. A build that ended well keeps its data (Kept, by its
// scene, region and agent) for the next build of the same: Unity's update then rebuilds only the tiles whose colliders
// changed, so a read after a small edit builds a few tiles and not the scene. Dispose cancels a build in flight and takes
// the data off the NavMesh; data of a build given up or failed is destroyed, never kept. Kept data goes when its scene
// closes, when scripts reload or the editor quits.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
#if MESHLAB_AI_MODULE
using UnityEngine.AI;
#endif

namespace SashaRX.MeshLab
{
    /// <summary>Unity's NavMesh triangulation as plain arrays (NavMesh.CalculateTriangulation's).</summary>
    internal struct ProbeNavMeshTriangulation
    {
        public Vector3[] vertices;
        public int[] indices;
        public int[] areas;

        public int TriangleCount => indices == null ? 0 : indices.Length / 3;
    }

    internal sealed class ProbeNavMeshBuild : IDisposable
    {
#if MESHLAB_AI_MODULE
        readonly Scene scene;
        readonly Bounds region;
        readonly ProbeSceneRules rules;
        readonly ProbeNavMeshCapture.Agent agent;
        readonly Func<Collider, bool> walls;
        readonly IReadOnlyList<Scene> also;
        readonly bool inSteps;
        NavMeshData data;
        NavMeshDataInstance instance;
        AsyncOperation building;
#endif
        bool disposed;
        bool started;

        static readonly HashSet<ProbeNavMeshBuild> alive = new HashSet<ProbeNavMeshBuild>();

#if MESHLAB_AI_MODULE
        // Data of builds that ended well, by KeyOf, the oldest first: taken by the next build of the same key. With it the
        // scenes whose colliders are in it: it goes when one of them is closed.
        static readonly List<(string key, Scene[] scenes, NavMeshData data)> kept = new List<(string key, Scene[] scenes, NavMeshData data)>();
        // How many builds' data is kept at most: a level and its additive scenes, each with its rooms build.
        const int KeptMost = 8;
#endif

        [InitializeOnLoadMethod]
        static void WatchReloads()
        {
            AssemblyReloadEvents.beforeAssemblyReload += DisposeAlive;
            EditorApplication.quitting += DisposeAlive;
#if MESHLAB_AI_MODULE
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosed -= SceneClosed;
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosed += SceneClosed;
#endif
        }

        // Builds a reload or the editor's end left behind: their data goes with them, and so does the data kept.
        static void DisposeAlive()
        {
            foreach (var build in new List<ProbeNavMeshBuild>(alive)) build.Dispose();
            ForgetKept();
        }

        /// <summary>How many builds' data is kept for the next build of the same scene, region and agent.</summary>
        internal static int Kept
        {
            get
            {
#if MESHLAB_AI_MODULE
                return kept.Count;
#else
                return 0;
#endif
            }
        }

        /// <summary>Destroys the data kept: the next build of any scene builds every tile.</summary>
        internal static void ForgetKept()
        {
#if MESHLAB_AI_MODULE
            foreach (var entry in kept)
                if (entry.data != null) UnityEngine.Object.DestroyImmediate(entry.data);
            kept.Clear();
#endif
        }

#if MESHLAB_AI_MODULE
        static void SceneClosed(Scene closed)
        {
            foreach (var build in new List<ProbeNavMeshBuild>(alive))
                if (build.scene == closed || build.UsesScene(closed)) build.Dispose();
            for (int i = kept.Count - 1; i >= 0; i--)
            {
                if (Array.IndexOf(kept[i].scenes, closed) < 0) continue;
                if (kept[i].data != null) UnityEngine.Object.DestroyImmediate(kept[i].data);
                kept.RemoveAt(i);
            }
        }

        bool UsesScene(Scene other)
        {
            if (also != null)
                foreach (var item in also)
                    if (item == other) return true;
            return false;
        }

        // The build's identity for keeping its data: its scene (and the scenes whose colliders it also takes), its region
        // and the agent's settings. A NavMeshData is built for one agent in one region; its colliders may change freely.
        static string KeyOf(Scene scene, IReadOnlyList<Scene> also, Bounds region, NavMeshBuildSettings settings)
        {
            var key = new System.Text.StringBuilder();
            key.Append(scene.path).Append('#').Append(scene.SessionId());
            if (also != null)
                foreach (var other in also)
                    if (other != scene) key.Append('+').Append(other.path);
            string F(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            key.Append('|').Append(F(region.center.x)).Append(',').Append(F(region.center.y)).Append(',').Append(F(region.center.z))
               .Append('|').Append(F(region.size.x)).Append(',').Append(F(region.size.y)).Append(',').Append(F(region.size.z))
               .Append('|').Append(settings.agentTypeID).Append(',').Append(F(settings.agentRadius)).Append(',').Append(F(settings.agentHeight))
               .Append(',').Append(F(settings.agentClimb)).Append(',').Append(F(settings.agentSlope));
            return key.ToString();
        }

        // The data kept for the key, taken out of the pool (the build owns it now); null when none is kept.
        static NavMeshData TakeKept(string key)
        {
            for (int i = 0; i < kept.Count; i++)
            {
                if (kept[i].key != key) continue;
                var data = kept[i].data;
                kept.RemoveAt(i);
                if (data != null) return data;
                return null;
            }
            return null;
        }

        // A build's data, after it ended well, kept for the next build of its key; the oldest go past KeptMost.
        static void Keep(string key, Scene[] scenes, NavMeshData data)
        {
            kept.Add((key, scenes, data));
            while (kept.Count > KeptMost)
            {
                if (kept[0].data != null) UnityEngine.Object.DestroyImmediate(kept[0].data);
                kept.RemoveAt(0);
            }
        }

        string key;
        bool keep;
#endif

        /// <summary>How many builds are active, including source collection (tests: none after a read, cancelled or not).</summary>
        internal static int Alive => alive.Count;

        internal ProbeNavMeshBuild(Scene scene, Bounds region, ProbeSceneRules rules, ProbeNavMeshCapture.Agent agent,
            Func<Collider, bool> walls, IReadOnlyList<Scene> also, bool inSteps)
        {
#if MESHLAB_AI_MODULE
            this.scene = scene;
            this.region = region;
            this.rules = rules;
            this.agent = agent;
            this.walls = walls;
            this.also = also;
            this.inSteps = inSteps;
#endif
        }

        /// <summary>How many colliders went into the build.</summary>
        internal int Sources { get; private set; }

        /// <summary>The instances of the meshes the build's mesh colliders are made of: an edit of one changes the build.</summary>
        internal readonly HashSet<int> SourceMeshes = new HashSet<int>();

        /// <summary>Whether data was built: Before and After then hold the NavMesh without and with it.</summary>
        internal bool Built { get; private set; }

        internal ProbeNavMeshTriangulation Before { get; private set; }
        internal ProbeNavMeshTriangulation After { get; private set; }

        /// <summary>Whether Unity's asynchronous build is under way: nothing to do on the main thread until it is done.</summary>
        internal bool Waiting
        {
            get
            {
#if MESHLAB_AI_MODULE
                return building != null && !building.isDone;
#else
                return false;
#endif
            }
        }

        /// <summary>How the NavMesh is read before the build's data is added and with it (tests: a read that fails).</summary>
        internal Func<ProbeNavMeshTriangulation> Triangulate { get; set; } = ProbeNavMeshCapture.Triangulate;

        /// <summary>What the step under way does, in words (for the progress strip).</summary>
        internal string Doing { get; private set; }

        /// <summary>
        /// The build, in steps (in one call when inSteps is off): a step is yielded whenever due says so while the colliders
        /// are gathered, each frame while Unity builds, and between the two reads of the NavMesh. Main thread.
        /// </summary>
        internal IEnumerator<float> Run(Func<bool> due)
        {
            if (disposed || started) throw new InvalidOperationException("A NavMesh build can only run once before disposal.");
            started = true;
            alive.Add(this);
            try
            {
#if MESHLAB_AI_MODULE
                using (var steps = BuildSteps(due))
                    while (!disposed && steps.MoveNext())
                        yield return steps.Current;
#else
                // Without Unity's AI module there is no NavMesh to build.
                Doing = null;
                Sources = 0;
                Built = false;
                Before = After = default;
                yield break;
#endif
            }
            finally
            {
                Free();
                alive.Remove(this);
            }
        }

#if MESHLAB_AI_MODULE
        private IEnumerator<float> BuildSteps(Func<bool> due)
        {
            Doing = "gathering the colliders";
            var colliders = new List<NavMeshBuildSource>();
            var scenes = new List<Scene> { scene };
            if (also != null)
                foreach (var other in also)
                    if (other != scene && other.isLoaded) scenes.Add(other);
            var found = new List<Collider>();
            foreach (var each in scenes)
            {
                if (!each.IsValid() || !each.isLoaded) continue;
                var reference = ProbeSceneCapture.ReferenceRoot(each, rules);
                found.Clear();
                var walk = ProbeHierarchyWalk.Components(each.GetRootGameObjects(), false, found, due);
                while (walk.MoveNext()) yield return 0f;
                foreach (var collider in found)
                {
                    if (collider == null) continue;
                    if (ProbeColliderCapture.StopsPlayer(collider, reference, rules.playerLayer) && region.Intersects(collider.bounds)
                        && !(rules.Areas != null && rules.Areas.IsExcluded(collider.transform)) && (walls == null || walls(collider))
                        && ProbeNavMeshCapture.Source(collider) is NavMeshBuildSource source)
                    {
                        colliders.Add(source);
                        if (collider is MeshCollider meshCollider && meshCollider.sharedMesh != null)
                            SourceMeshes.Add(meshCollider.sharedMesh.SessionId());
                    }
                    if (due != null && due()) yield return 0f;
                }
            }
            Sources = colliders.Count;
            if (colliders.Count == 0)
                yield break;

            // A copy of the project's first agent's settings: the project's own list is not touched.
            var settings = NavMesh.GetSettingsByIndex(0);
            settings.agentRadius = agent.Radius;
            settings.agentHeight = agent.Height;
            settings.agentClimb = agent.Climb;
            settings.agentSlope = agent.Slope;
            key = KeyOf(scene, also, region, settings);
            // The last build of the same scene, region and agent: Unity rebuilds only the tiles whose colliders changed.
            data = TakeKept(key);
            bool again = data != null;
            Doing = again ? $"updating the NavMesh from {colliders.Count} colliders (changed tiles only)" : $"building a NavMesh from {colliders.Count} colliders";
            if (data == null)
                data = new NavMeshData(settings.agentTypeID) { position = Vector3.zero, rotation = Quaternion.identity, hideFlags = HideFlags.HideAndDontSave };
            if (inSteps)
            {
                building = NavMeshBuilder.UpdateNavMeshDataAsync(data, settings, colliders, region);
                if (building == null)
                    yield break;
                while (!building.isDone)
                    yield return building.progress;
                building = null;
            }
            else if (!NavMeshBuilder.UpdateNavMeshData(data, settings, colliders, region))
                yield break;

            // Unity exposes only a global triangulation: what the build added is what is there with its data less what was
            // there before. Both are read in one step, so no other NavMesh data can come between them, and the data is on
            // the NavMesh only within it.
            Doing = "reading the NavMesh before and after its data is added";
            if (inSteps) yield return 1f;
            Before = Triangulate();
            instance = NavMesh.AddNavMeshData(data);
            if (!instance.valid)
                throw new InvalidOperationException("The temporary NavMesh data could not be registered.");
            try
            {
                After = Triangulate();
                // Read well: the data is kept for the next build of the same.
                keep = true;
            }
            finally { Free(); }
            Built = true;
        }
#endif

        // Takes the data off the NavMesh and destroys it; cancels a build in flight first.
        void Free()
        {
#if MESHLAB_AI_MODULE
            try
            {
                if (building != null && !building.isDone && data != null) NavMeshBuilder.Cancel(data);
            }
            finally
            {
                building = null;
                if (instance.valid) instance.Remove();
                instance = default;
                // A build that ended well leaves its data for the next one; one given up or failed may hold half an update.
                if (data != null)
                {
                    if (keep && key != null) Keep(key, new List<Scene>(also ?? Array.Empty<Scene>()) { scene }.ToArray(), data);
                    else UnityEngine.Object.DestroyImmediate(data);
                }
                keep = false;
                data = null;
                alive.Remove(this);
            }
#endif
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Free();
            // The triangulations are of the whole NavMesh: not kept once the build is over.
            Before = After = default;
        }
    }
}
