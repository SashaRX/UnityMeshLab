using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // Reads a scene by its ProbeSceneRules without changing it: no temporary objects, colliders or physics queries. Main thread.
    // The geometry inside the region is past ProbeSceneCapture.MaxTriangles: a smaller region may fit.
    internal sealed class ProbeSnapshotTooLargeException : InvalidOperationException
    {
        public ProbeSnapshotTooLargeException(string message) : base(message) { }
    }

    internal static class ProbeSceneCapture
    {
        public const long MaxTriangles = 8_000_000;

        // The scene's visible geometry inside region as a snapshot, each submesh with its role, zone and object.
        // proxyMaxSize > 0: furniture objects whose bounds are at most this size on every axis are captured as their bounding box
        // (closed, so no free space between chair legs or inside small props). Only for space analysis; exact checks use real meshes.
        public static ProbeGeometrySnapshot Capture(Scene scene, Bounds region, ProbeSceneRules rules, float proxyMaxSize = 0f)
        {
            ProbeGeometrySnapshot snapshot = null;
            ProbeHierarchyWalk.Drain(CaptureSteps(scene, region, rules, proxyMaxSize, null, read => snapshot = read));
            return snapshot;
        }

        // Capture in steps, for a region of a level's size: a step is yielded whenever due says so (null: never), the same
        // snapshot, its sources in the same order, goes to take. An object destroyed between two steps is passed over.
        internal static IEnumerator<float> CaptureSteps(Scene scene, Bounds region, ProbeSceneRules rules, float proxyMaxSize, Func<bool> due,
            Action<ProbeGeometrySnapshot> take)
        {
            ProbeSceneObjects objects = null;
            using (var walk = ProbeSceneObjects.ReadSteps(scene, due, read => objects = read))
                while (walk.MoveNext())
                    yield return .4f * walk.Current;
            using (var steps = CaptureSteps(objects, region, rules, proxyMaxSize, due, take))
                while (steps.MoveNext())
                    yield return .4f + .6f * steps.Current;
        }

        // The same from the scene's objects read before (ProbeSceneObjects), for many regions of one scene. Inactive objects
        // stay out: the geometry is taken as it was in the scene when they were read.
        internal static IEnumerator<float> CaptureSteps(ProbeSceneObjects sceneObjects, Bounds region, ProbeSceneRules rules, float proxyMaxSize, Func<bool> due,
            Action<ProbeGeometrySnapshot> take)
        {
            var excluded = ReferenceRoot(sceneObjects.Scene, rules);
            var movers = new ProbeCentreObjects(rules);
            var snapshot = new ProbeGeometrySnapshot();
            var meshIndices = new Dictionary<Mesh, int>();
            var objects = new Dictionary<Transform, SceneObject>();
            var entries = new List<(int mesh, Matrix4x4 matrix, ProbeGeometrySource[] sources, SceneObject owner)>();
            for (int i = 0; i < sceneObjects.Renderers.Count; i++)
            {
                if (due != null && due())
                    yield return .8f * i / sceneObjects.Renderers.Count;
                var (renderer, bounds) = sceneObjects.Renderers[i];
                if (!region.Intersects(bounds) || renderer == null || !renderer.enabled)
                    continue;
                var transform = renderer.transform;
                if ((excluded != null && transform.IsChildOf(excluded)) || rules.IsIgnored(transform))
                    continue;

                var filter = renderer.GetComponent<MeshFilter>();
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null)
                    continue;

                if (!meshIndices.TryGetValue(mesh, out int meshIndex))
                {
                    var (vertices, submeshes) = ProbeMeshReader.Read(mesh);
                    meshIndex = snapshot.AddMesh(vertices, submeshes);
                    meshIndices.Add(mesh, meshIndex);
                }

                var group = ObjectOf(transform, rules, sceneObjects.Extents);
                if (!objects.TryGetValue(group, out var owner))
                {
                    owner = new SceneObject(group, renderer.bounds);
                    objects.Add(group, owner);
                }
                var sources = Sources(renderer, mesh, rules, movers, group.name);
                owner.Add(renderer, mesh, sources);
                entries.Add((meshIndex, transform.localToWorldMatrix, sources, owner));
            }

            var boxed = new HashSet<SceneObject>();
            foreach (var entry in entries)
            {
                if (due != null && due())
                    yield return .8f;
                if (IsProxy(entry.sources, entry.owner.Bounds, proxyMaxSize))
                {
                    if (boxed.Add(entry.owner))
                        snapshot.AddBox(entry.owner.Bounds, entry.sources[0]);
                    continue;
                }
                snapshot.AddInstance(entry.mesh, entry.matrix, entry.sources);
                if (snapshot.TriangleCount > MaxTriangles)
                    throw new ProbeSnapshotTooLargeException($"Geometry snapshot exceeds {MaxTriangles} triangles. Narrow the region.");
            }

            foreach (var owner in objects.Values)
            {
                if (due != null && due())
                    yield return .9f;
                owner.Describe();
            }
            take(snapshot);
        }

        // The lamps that light the bake inside region: active point, spot and area lights that are not realtime (a realtime
        // light never reaches a probe; the sun lights everything and has no pool). Left out as the geometry is: under an ignored
        // object, under the hand-placed probes' root, in an excluded box or outside the calculation's volume. sceneObjects: the
        // scene's objects read before; null: the scene is walked for its lights.
        public static List<ProbeLamp> Lamps(Scene scene, Bounds region, ProbeSceneRules rules, bool unity = true, bool bakery = false,
            ProbeSceneObjects sceneObjects = null)
        {
            var bakeryLamps = bakery ? ProbeBakeryLights.Local(scene, region, rules, sceneObjects?.BakeryLights) : new List<(Transform owner, ProbeLamp lamp)>();
            var lamps = bakeryLamps.Select(entry => entry.lamp).ToList();
            if (!unity)
                return lamps;
            // A Unity companion light on the same transform is not a second baked emitter.
            var bakeryOwners = new HashSet<Transform>(bakeryLamps.Select(entry => entry.owner));
            var excluded = ReferenceRoot(scene, rules);
            foreach (var light in sceneObjects?.Lights ?? scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Light>(false)))
            {
                if (light == null)
                    continue;
                var transform = light.transform;
                if (!light.isActiveAndEnabled || light.type == LightType.Directional || light.lightmapBakeType == LightmapBakeType.Realtime || light.intensity <= 0f
                    || bakeryOwners.Contains(transform))
                    continue;
                var position = transform.position;
                if (!region.Contains(position) || (excluded != null && transform.IsChildOf(excluded)) || rules.IsIgnored(transform))
                    continue;
                if (rules.Areas != null && rules.Areas.InExcludedBox(position))
                    continue;
                // An area light has no range of its own: the candidates take their default reach.
                bool ranged = light.type == LightType.Point || light.type == LightType.Spot;
                lamps.Add(new ProbeLamp(PathOf(transform), position, light.type == LightType.Point ? Vector3.down : transform.forward, ranged ? light.range : 0f, FixtureRenderers(transform, rules)));
            }
            return lamps;
        }

        // An explicit object boundary only: a light with its own meshes, a model ancestor, or one object filed under an
        // object container. A shared room/props folder must not let the ray pass an unrelated nearby object as a fixture.
        internal static int[] FixtureRenderers(Transform light, ProbeSceneRules rules)
        {
            var fixture = light;
            for (var current = light; current != null; current = current.parent)
            {
                if (rules.IsZone(current) || rules.IsOpenGround(current)
                    || rules.objectContainers != null && rules.objectContainers.Contains(current.name)
                    || rules.architectureContainers != null && rules.architectureContainers.Contains(current.name))
                {
                    if (current == light)
                        return Array.Empty<int>();
                    break;
                }
                bool model = current.TryGetComponent<MeshRenderer>(out _) || current.TryGetComponent<LODGroup>(out _);
                bool filedObject = current.parent != null && rules.objectContainers != null && rules.objectContainers.Contains(current.parent.name);
                // A bulb can render itself and still belong to a larger fixture with a sibling shade. Prefer that nearest
                // explicit ancestor before falling back to the light's own subtree, including through socket/helper nodes.
                if (current != light && (model || filedObject))
                {
                    fixture = current;
                    break;
                }
            }
            return fixture.GetComponentsInChildren<MeshRenderer>(false)
                .Where(renderer => renderer.enabled && !rules.IsIgnored(renderer.transform) && !rules.IsArchitecture(renderer.transform))
                .Select(renderer => renderer.SessionId()).ToArray();
        }

        // An object by the rules larger than this on some axis is a group of objects, not one: a level's doors, counters and
        // stairs gathered under one root, props filed under no object container (the scene root is then the object).
        public const float MaxObjectSize = 6f;

        // The object a renderer belongs to (ProbeSceneRules.ObjectOf); when that is larger than MaxObjectSize, its child on the
        // way down to the renderer, and so on until one fits or the renderer itself is reached.
        public static Transform ObjectOf(Transform transform, ProbeSceneRules rules, Dictionary<Transform, float> extents)
        {
            var group = rules.ObjectOf(transform);
            while (group != transform && Extent(group, extents) > MaxObjectSize)
            {
                var child = transform;
                while (child.parent != group)
                    child = child.parent;
                group = child;
            }
            return group;
        }

        // The longest side of the box around an object's enabled renderers.
        private static float Extent(Transform group, Dictionary<Transform, float> extents)
        {
            if (extents.TryGetValue(group, out float extent))
                return extent;
            var renderers = group.GetComponentsInChildren<MeshRenderer>(false).Where(renderer => renderer.enabled).ToArray();
            if (renderers.Length > 0)
            {
                var bounds = renderers[0].bounds;
                foreach (var renderer in renderers)
                    bounds.Encapsulate(renderer.bounds);
                extent = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            }
            extents[group] = extent;
            return extent;
        }

        // Zones of the scene by their keys (ProbeZoneKeys) with the bounds of their enabled architecture renderers: props filed
        // under a zone can sit far from the room. All renderers only for a zone without architecture; a zone without renderers
        // is left out.
        public static Dictionary<string, Bounds> Zones(Scene scene, ProbeSceneRules rules) => Keyed(ZoneBoxes(scene, rules), rules.ForScene(scene));

        // Boxes of rooms read before (ZoneBoxesSteps) by the keys the rules have of them (ProbeSceneRules.ForScene).
        internal static Dictionary<string, Bounds> Keyed(List<(Transform zone, Bounds bounds)> boxes, ProbeSceneRules keyed)
        {
            var zones = new Dictionary<string, Bounds>();
            foreach (var (zone, bounds) in boxes)
                zones[keyed.KeyOf(zone)] = bounds;
            return zones;
        }

        // The same per zone object: two buildings may each hold a zone of one name, and each has its own box. With a volume
        // among the scene's areas (ProbeAreaKind.Volume), only the zones whose box has its middle in it.
        public static List<(Transform zone, Bounds bounds)> ZoneBoxes(Scene scene, ProbeSceneRules rules, bool withinVolume = true)
        {
            List<(Transform zone, Bounds bounds)> zones = null;
            ProbeSceneStructureReader.RunToEnd(ZoneBoxesSteps(scene, rules, read => zones = read, withinVolume));
            return zones;
        }

        // A zone's renderers a step boxes.
        private const int ZoneStep = 256;

        // ZoneBoxes in the short steps of a job's sliced stage: the walk over the scene for its zones, then a few hundred of a
        // zone's renderers a step (one zone may hold a whole level: boxed in one step it held the editor). An object destroyed
        // between two steps is passed over; take gets the boxes at the end.
        public static IEnumerator<float> ZoneBoxesSteps(Scene scene, ProbeSceneRules rules, Action<List<(Transform zone, Bounds bounds)>> take,
            bool withinVolume = true)
        {
            List<Transform> found = null;
            using (var steps = ProbeZoneKeys.ZoneObjectsSteps(scene, rules, read => found = read, inactive: false))
            {
                while (steps.MoveNext())
                    yield return .5f * steps.Current;
            }
            var zones = new List<(Transform zone, Bounds bounds)>();
            for (int index = 0; index < found.Count; index++)
            {
                var zone = found[index];
                using (var steps = ZoneBoxSteps(zone, rules, withinVolume, bounds => zones.Add((zone, bounds))))
                {
                    while (steps.MoveNext())
                        yield return .5f + .5f * (index + steps.Current) / found.Count;
                }
            }
            // A room destroyed after the step that boxed it is no room.
            zones.RemoveAll(zone => zone.zone == null);
            take(zones);
        }

        // The box around one zone's enabled renderers, its shell's when it has one, a few hundred of them a step. take is not
        // called for a zone without renderers, nor for one whose middle stands outside the calculation's volume (withinVolume):
        // that is not one of the scene's rooms.
        private static IEnumerator<float> ZoneBoxSteps(Transform zone, ProbeSceneRules rules, bool withinVolume, Action<Bounds> take)
        {
            UiJob.Doing("listing a room's renderers");
            var renderers = zone != null ? zone.GetComponentsInChildren<MeshRenderer>(false) : Array.Empty<MeshRenderer>();
            Bounds all = default, shell = default;
            bool any = false, shelled = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (i % ZoneStep == 0)
                {
                    yield return i / (float)renderers.Length;
                    UiJob.Doing("the box around a room");
                }
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled)
                    continue;
                var bounds = renderer.bounds;
                Grow(ref all, ref any, bounds);
                if (rules.BoundsRoom(renderer.transform, zone))
                    Grow(ref shell, ref shelled, bounds);
            }
            var box = shelled ? shell : all;
            if (any && (!withinVolume || rules.Areas == null || rules.Areas.InVolume(box.center)))
                take(box);
        }

        private static void Grow(ref Bounds box, ref bool any, Bounds added)
        {
            if (any)
                box.Encapsulate(added);
            else
                box = added;
            any = true;
        }

        // The root that holds the probes placed by hand; it is kept out of the geometry. Null when the scene has none.
        public static Transform ReferenceRoot(Scene scene, ProbeSceneRules rules)
        {
            if (string.IsNullOrEmpty(rules.referenceRoot))
                return null;
            var root = scene.GetRootGameObjects().FirstOrDefault(candidate => candidate.name == rules.referenceRoot);
            return root != null ? root.transform : null;
        }

        // Positions of the probes placed by hand: the sphere colliders under the reference root.
        public static List<Vector3> ReferencePoints(Scene scene, ProbeSceneRules rules)
        {
            var root = ReferenceRoot(scene, rules);
            return root != null
                ? root.GetComponentsInChildren<SphereCollider>(true).Select(sphere => sphere.transform.position).ToList()
                : new List<Vector3>();
        }

        public static bool IsProxy(IReadOnlyList<ProbeGeometrySource> sources, Bounds groupBounds, float proxyMaxSize) =>
            proxyMaxSize > 0f
            && sources.All(source => source.kind == ProbeGeometryClass.Furniture)
            && groupBounds.size.x <= proxyMaxSize && groupBounds.size.y <= proxyMaxSize && groupBounds.size.z <= proxyMaxSize;

        // The turn about up of an object that stands upright, on whichever of its axes: a model from an editor with z up (3ds Max)
        // keeps its z over it in Unity too, and its box still follows its walls. For one that stands on another axis than y the
        // turn is the one nearest none that its horizontal axes give. A tilted object: none.
        internal static Quaternion Upright(Quaternion rotation)
        {
            if ((rotation * Vector3.up).y > .95f)
                return Quaternion.Euler(0f, rotation.eulerAngles.y, 0f);
            var axes = new[] { rotation * Vector3.right, rotation * Vector3.up, rotation * Vector3.forward };
            int up = Array.FindIndex(axes, axis => Mathf.Abs(axis.y) > .95f);
            if (up < 0)
                return Quaternion.identity;
            var side = axes[(up + 1) % 3];
            float yaw = Mathf.Atan2(side.x, side.z) * Mathf.Rad2Deg;
            return Quaternion.Euler(0f, yaw - 90f * Mathf.Round(yaw / 90f), 0f);
        }

        // Box around the points in the axes of the object (yaw only, so the box stays upright); a tilted object uses world axes.
        public static (Vector3 center, Quaternion rotation, Vector3 extents) OrientedBox(Transform group, List<Vector3> points) =>
            OrientedBox(Upright(group.rotation), points);

        // The same in axes read before.
        private static (Vector3 center, Quaternion rotation, Vector3 extents) OrientedBox(Quaternion rotation, List<Vector3> points)
        {
            var inverse = Quaternion.Inverse(rotation);
            var min = Vector3.positiveInfinity;
            var max = Vector3.negativeInfinity;
            foreach (var point in points)
            {
                var local = inverse * point;
                min = Vector3.Min(min, local);
                max = Vector3.Max(max, local);
            }
            return (rotation * ((min + max) * .5f), rotation, (max - min) * .5f);
        }

        public static string PathOf(Transform transform) => HierarchyPath.Of(transform);

        private static ProbeGeometrySource[] Sources(MeshRenderer renderer, Mesh mesh, ProbeSceneRules rules, ProbeCentreObjects movers, string group)
        {
            var transform = renderer.transform;
            string path = PathOf(transform);
            string area = rules.ZoneOf(transform);
            bool architecture = rules.IsArchitecture(transform);
            bool moves = !GameObjectUtility.AreStaticEditorFlagsSet(renderer.gameObject, StaticEditorFlags.ContributeGI);
            // With no moving objects named in the rules, a piece not baked into the lighting is taken to open, unless it is the
            // shell: the level's walls are walls for the light whether they are baked or not.
            bool opens = movers.Any ? movers.IsPart(transform) : moves && !architecture;
            bool castsShadows = renderer.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off;
            var materials = renderer.sharedMaterials;
            var sources = new ProbeGeometrySource[mesh.subMeshCount];
            for (int submesh = 0; submesh < sources.Length; submesh++)
            {
                bool transparent = rules.IsGlass(submesh < materials.Length ? materials[submesh] : null);
                sources[submesh] = new ProbeGeometrySource
                {
                    path = path,
                    rendererId = renderer.SessionId(),
                    kind = Kind(transparent, architecture),
                    area = area,
                    group = group,
                    architecture = architecture,
                    transparent = transparent,
                    moves = moves,
                    opens = opens,
                    castsShadows = castsShadows,
                    material = submesh < materials.Length ? materials[submesh] : null,
                };
            }
            return sources;
        }

        private static ProbeGeometryClass Kind(bool transparent, bool architecture)
        {
            if (transparent)
                return ProbeGeometryClass.Glass;
            return architecture ? ProbeGeometryClass.Architecture : ProbeGeometryClass.Furniture;
        }

        // One object of the scene (ProbeSceneRules.ObjectOf) gathered from its renderers.
        private sealed class SceneObject
        {
            public Bounds Bounds;
            private readonly Quaternion _rotation;
            private float _thickness;
            private readonly List<Vector3> _corners = new List<Vector3>();
            private readonly List<ProbeGeometrySource> _sources = new List<ProbeGeometrySource>();

            // The object's axes are read with its first renderer: the object may be gone when it is described.
            public SceneObject(Transform group, Bounds first)
            {
                Bounds = first;
                _rotation = Upright(group.rotation);
            }

            public void Add(MeshRenderer renderer, Mesh mesh, ProbeGeometrySource[] sources)
            {
                Bounds.Encapsulate(renderer.bounds);
                // Thickness and corners from the mesh's own box, so a poster on a rotated wall stays thin.
                var local = mesh.bounds;
                var scaled = Vector3.Scale(local.size, Abs(renderer.transform.lossyScale));
                _thickness = Mathf.Max(_thickness, Mathf.Min(scaled.x, Mathf.Min(scaled.y, scaled.z)));
                var matrix = renderer.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var sign = new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
                    _corners.Add(matrix.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, sign)));
                }
                _sources.AddRange(sources);
            }

            public void Describe()
            {
                var size = Bounds.size;
                var (center, rotation, extents) = OrientedBox(_rotation, _corners);
                foreach (var source in _sources)
                {
                    source.groupBounds = Bounds;
                    source.groupSize = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
                    source.groupThickness = _thickness;
                    source.groupCenter = center;
                    source.groupRotation = rotation;
                    source.groupExtents = extents;
                }
            }

            private static Vector3 Abs(Vector3 value) => new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
        }
    }
}
