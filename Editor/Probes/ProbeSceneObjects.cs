// ProbeSceneObjects.cs — the objects of a scene a run picks each room's from: one walk over the scene, in steps, instead of
// a walk for every room, every pass and every region read around it. Which of them a room takes is asked by the boxes kept
// here first; what else there is to know of an object (the rules' answers, its mesh, its place) is read of the few in the
// region, at the time. An object destroyed since the walk is null here: whoever reads the lists passes it over. Main thread.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed class ProbeSceneObjects
    {
        internal readonly Scene Scene;
        // Each list in GetComponentsInChildren order, root after root: a snapshot's sources and the colliders' names are in the
        // order of these, and a tie between two triangles goes by it.
        internal readonly List<(MeshRenderer renderer, Bounds bounds)> Renderers = new List<(MeshRenderer renderer, Bounds bounds)>();
        internal readonly List<(Collider collider, Bounds bounds)> Colliders = new List<(Collider collider, Bounds bounds)>();
        internal readonly List<Light> Lights = new List<Light>();
        internal readonly List<MonoBehaviour> BakeryLights = new List<MonoBehaviour>();
        // The longest side of the box around each object asked about (ProbeSceneCapture.ObjectOf), kept with the lists: a
        // group of a whole level is walked once.
        internal readonly Dictionary<Transform, float> Extents = new Dictionary<Transform, float>();

        private ProbeSceneObjects(Scene scene) => Scene = scene;

        // The scene's active objects; the renderers without those that are only lower levels of a LODGroup. A step is yielded
        // whenever due says so (null: never), its value the share of the walk done.
        internal static IEnumerator<float> ReadSteps(Scene scene, Func<bool> due, Action<ProbeSceneObjects> take)
        {
            var roots = scene.GetRootGameObjects();
            var secondaryLods = new HashSet<Renderer>();
            using (var lods = SecondaryLodSteps(roots, secondaryLods, due))
                while (lods.MoveNext())
                    yield return .5f * lods.Current;
            var objects = new ProbeSceneObjects(scene);
            var own = new List<Component>();
            using (var walk = ProbeHierarchyWalk.Objects(roots, false, go =>
                   {
                       go.GetComponents(own);
                       foreach (var component in own)
                           objects.Add(component, secondaryLods);
                       return false;
                   }, due))
                while (walk.MoveNext())
                    yield return .5f + .5f * walk.Current;
            take(objects);
        }

        private void Add(Component component, HashSet<Renderer> secondaryLods)
        {
            switch (component)
            {
                case MeshRenderer renderer when !secondaryLods.Contains(renderer):
                    Renderers.Add((renderer, renderer.bounds));
                    break;
                case Collider collider:
                    Colliders.Add((collider, collider.bounds));
                    break;
                case Light light:
                    Lights.Add(light);
                    break;
                case MonoBehaviour behaviour when ProbeBakeryLights.IsSource(behaviour):
                    BakeryLights.Add(behaviour);
                    break;
            }
        }

        // The renderers that are only lower levels of a LODGroup (one of an inactive object too), into secondary.
        private static IEnumerator<float> SecondaryLodSteps(GameObject[] roots, HashSet<Renderer> secondary, Func<bool> due)
        {
            var groups = new List<LODGroup>();
            using (var walk = ProbeHierarchyWalk.Components(roots, true, groups, due))
                while (walk.MoveNext())
                    yield return walk.Current;
            var primary = new HashSet<Renderer>();
            foreach (var lodGroup in groups)
            {
                if (due != null && due())
                    yield return 1f;
                if (lodGroup == null)
                    continue;
                var lods = lodGroup.GetLODs();
                for (int lod = 0; lod < lods.Length; lod++)
                {
                    foreach (var renderer in lods[lod].renderers.Where(renderer => renderer != null))
                        (lod == 0 ? primary : secondary).Add(renderer);
                }
            }
            secondary.ExceptWith(primary);
        }
    }
}
