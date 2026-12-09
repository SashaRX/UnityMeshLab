// ProbeNavMeshBuild.cs — one NavMesh built from the colliders that stop the player (ProbeNavMeshCapture.Build), in steps so
// the editor is not held: the colliders are gathered a few objects a step, the build runs as Unity's own asynchronous
// NavMesh update (NavMeshBuilder.UpdateNavMeshDataAsync, on Unity's job threads) watched from the editor update, and the
// NavMesh is read before and after the data is added. Read whole in one call (inSteps off) it builds with
// NavMeshBuilder.BuildNavMeshData, which is the same data made in one call. The built data is the build's own: Dispose
// cancels a build in flight, takes the data off the NavMesh and destroys it, also after an error, and every build still
// alive when scripts reload or the editor quits is disposed then.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
#if MESHLAB_AI_MODULE
using UnityEngine.AI;
#endif

namespace SashaRX.UnityMeshLab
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

        static readonly HashSet<ProbeNavMeshBuild> alive = new HashSet<ProbeNavMeshBuild>();

        [InitializeOnLoadMethod]
        static void WatchReloads()
        {
            AssemblyReloadEvents.beforeAssemblyReload += DisposeAlive;
            EditorApplication.quitting += DisposeAlive;
        }

        // Builds a reload or the editor's end left behind: their data goes with them.
        static void DisposeAlive()
        {
            foreach (var build in new List<ProbeNavMeshBuild>(alive)) build.Dispose();
        }

        /// <summary>How many builds hold data now (tests: none after a read, cancelled or not).</summary>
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

        /// <summary>What the step under way does, in words (for the progress strip).</summary>
        internal string Doing { get; private set; }

        /// <summary>
        /// The build, in steps (in one call when inSteps is off): a step is yielded whenever due says so while the colliders
        /// are gathered, each frame while Unity builds, and between the two reads of the NavMesh. Main thread.
        /// </summary>
        internal IEnumerator<float> Run(Func<bool> due)
        {
#if MESHLAB_AI_MODULE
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
                        colliders.Add(source);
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
            Doing = $"building a NavMesh from {colliders.Count} colliders";
            alive.Add(this);
            if (inSteps)
            {
                // BuildNavMeshData is this data and this update made in one call.
                data = new NavMeshData(settings.agentTypeID) { position = Vector3.zero, rotation = Quaternion.identity, hideFlags = HideFlags.HideAndDontSave };
                building = NavMeshBuilder.UpdateNavMeshDataAsync(data, settings, colliders, region);
                if (building == null)
                    yield break;
                while (!building.isDone)
                    yield return building.progress;
                building = null;
            }
            else
            {
                data = NavMeshBuilder.BuildNavMeshData(settings, colliders, region, Vector3.zero, Quaternion.identity);
                if (data == null)
                    yield break;
                data.hideFlags = HideFlags.HideAndDontSave;
            }

            // Unity exposes only a global triangulation: what the build added is what is there with its data less what was
            // there before. Both are read in one step, so no other NavMesh data can come between them, and the data is on
            // the NavMesh only within it.
            Doing = "reading the NavMesh before and after its data is added";
            if (inSteps) yield return 1f;
            Before = ProbeNavMeshCapture.Triangulate();
            instance = NavMesh.AddNavMeshData(data);
            try { After = ProbeNavMeshCapture.Triangulate(); }
            finally { Free(); }
            Built = true;
#else
            // Without Unity's AI module there is no NavMesh to build.
            Doing = null;
            Sources = 0;
            Built = false;
            Before = After = default;
            yield break;
#endif
        }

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
                if (data != null) UnityEngine.Object.DestroyImmediate(data);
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
