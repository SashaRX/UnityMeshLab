using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // A place where Unity reads the probes: the centre of the player's capsule over ground the player reaches, or the point a
    // renderer lit by the probes takes its light at (the centre of its bounds, or its anchor). An object's own geometry is
    // not a wall between it and the probes: its point is inside it, and every line from there leaves through its own surface.
    internal sealed class ProbeReceiver
    {
        public Vector3 position;
        public string zone;
        // The object whose point this is (null: the player's capsule).
        public string name;
        // Which object it is, where names repeat: its group of the geometry, else its LODGroup, else its name (ObjectReceivers).
        public string key;
        // The geometry sources of the object's own renderers: passed through by the check from behind a wall.
        public HashSet<int> own;
        // Their renderers (ProbeGeometrySource.rendererId): the same geometry in another snapshot of the scene.
        public HashSet<int> ownRenderers;

        public bool IsObject => name != null;

        // One receiver in two measures of a run: by its point and the object it is of (none: the player's place). Each measure
        // has receivers of its own, and a player's place or two objects can share a point.
        public sealed class SamePlace : IEqualityComparer<ProbeReceiver>
        {
            public static readonly SamePlace Instance = new SamePlace();
            public bool Equals(ProbeReceiver a, ProbeReceiver b) => ExactVector3Comparer.Instance.Equals(a.position, b.position) && a.name == b.name && a.key == b.key;
            public int GetHashCode(ProbeReceiver receiver) => ExactVector3Comparer.Instance.GetHashCode(receiver.position);
        }
    }

    // How the probes serve the receivers, the measure every way of placing them is compared by (docs: the probes' rethink).
    // Outside: no tetrahedron holds the receiver, Unity extrapolates. Leaking: probes the receiver sees only through a wall
    // (the shell, glass that separates light, a closed leaf) weigh more than the threshold in its blend.
    internal sealed class ProbeQualityReport
    {
        public int Probes;
        public int Players, PlayersOutside, PlayersLeaking;
        public int Objects, ObjectsOutside, ObjectsLeaking;
        // Probes inside a collider: in the bake their light is the inside of a model.
        public int ProbesInColliders;
        // Probes at the centres of moving objects (ProbeMovingCentres): inside their models on purpose, where the object takes
        // its light, and no part of the bake. Not counted among the probes in colliders.
        public int ProbesInMovingObjects;
        // Pairs of probes closer than PairDistance.
        public int ClosePairs;
        // Pairs closer than PairDistance of two probes at openings (a door's or a window's jambs, on its two sides or faces):
        // put so on purpose, each for its own side's light, and not counted among ClosePairs.
        public int OpeningPairs;
        public const float PairDistance = .6f;
        // wall: the geometry source of the surface before the heaviest probe seen through one (-1: none).
        public readonly List<(ProbeReceiver receiver, bool inside, float leak, int wall)> Problems = new List<(ProbeReceiver, bool, float, int)>();
        // The probes a problem's receiver sees through a wall, each with its weight in the receiver's blend: who lights it
        // from behind one (receivers inside the probes with light from behind a wall only).
        public readonly Dictionary<ProbeReceiver, List<(Vector3 probe, float weight)>> Behind = new Dictionary<ProbeReceiver, List<(Vector3, float)>>();
        // The light from behind a wall that is under the threshold, no problem of its receiver (none written: no such light): how far a place's light moved between two measures is read from it.
        public readonly Dictionary<ProbeReceiver, float> Slight = new Dictionary<ProbeReceiver, float>(ProbeReceiver.SamePlace.Instance);

        public int Problematic => PlayersOutside + PlayersLeaking + ObjectsOutside + ObjectsLeaking;
    }

    // What a calculation measured its whole set against, kept with its result: another set of the same scene (the draft) is
    // measured against the same receivers, geometry and walls, and the two measures compare.
    internal sealed class ProbeQualityCheck
    {
        public IReadOnlyList<ProbeReceiver> Receivers;
        public ProbeGeometryIndex Geometry;
        public ProbeSourceFilter Barrier;
        public ProbeLayoutSettings Settings;
        // The geometry sources the barrier and a problem's wall index go by.
        public IReadOnlyList<ProbeGeometrySource> Sources;
    }

    internal static class ProbeQuality
    {
        // An object's points closer than this are one: its renderers join the kept one's own.
        public const float ObjectMerge = .5f;

        // The objects of a scene the probes light, read once a run.
        internal sealed class LitObjects
        {
            // The points the renderers lit by the probes take their light at, each with its renderer: enabled, reading the probes
            // and not baked into the lightmaps (no Contribute GI, or Receive GI from the probes), at any height (a sign high on
            // a pole). Each is taken where Unity samples its light: the middle of its own bounds, its probe anchor, or its Light
            // Probe Proxy Volume's corners and middle. Left out as the scene's capture leaves them: probe tooling, the
            // hand-placed probes' root, an Exclude area's objects and points in its boxes.
            public readonly List<(Vector3 point, int renderer, string name)> Points = new List<(Vector3 point, int renderer, string name)>();
            // The renderers of each LODGroup of the scene, by each of them (instance ids): the levels of one model are one
            // object. A level lit by the probes takes its light inside the model, and the level the geometry holds (most often
            // LOD0, baked while the lower ones read the probes) is no wall between it and them; three levels are not three
            // objects.
            public readonly Dictionary<int, int[]> LodSiblings = new Dictionary<int, int[]>();
        }

        // In one call, on the main thread: a scene of a level's size goes by LitObjectSteps instead.
        public static LitObjects ReadLitObjects(Scene scene, ProbeSceneRules rules)
        {
            LitObjects objects = null;
            ProbeHierarchyWalk.Drain(LitObjectSteps(scene, rules, null, read => objects = read));
            return objects;
        }

        // The same in steps: one is yielded whenever due says so (null: never). An object destroyed between two of them is
        // passed over. Main thread.
        internal static IEnumerator<float> LitObjectSteps(Scene scene, ProbeSceneRules rules, Func<bool> due, Action<LitObjects> take)
        {
            var renderers = new List<Renderer>();
            var groups = new List<LODGroup>();
            var ownRenderers = new List<Renderer>();
            var ownGroups = new List<LODGroup>();
            using (var walk = ProbeHierarchyWalk.Objects(scene.GetRootGameObjects(), false, go =>
                   {
                       go.GetComponents(ownRenderers);
                       renderers.AddRange(ownRenderers);
                       go.GetComponents(ownGroups);
                       groups.AddRange(ownGroups);
                       return false;
                   }, due))
                while (walk.MoveNext())
                    yield return .4f * walk.Current;
            var objects = new LitObjects();
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            for (int i = 0; i < renderers.Count; i++)
            {
                if (due != null && due())
                    yield return .4f + .4f * i / renderers.Count;
                if (renderers[i] != null)
                    AddLit(objects.Points, renderers[i], reference, rules);
            }
            for (int i = 0; i < groups.Count; i++)
            {
                if (due != null && due())
                    yield return .8f + .2f * i / groups.Count;
                if (groups[i] != null)
                    AddSiblings(objects.LodSiblings, groups[i]);
            }
            take(objects);
        }

        private static void AddLit(List<(Vector3 point, int renderer, string name)> found, Renderer renderer, Transform reference, ProbeSceneRules rules)
        {
            if (!renderer.enabled || !ProbeRun.UsesSpatialProbes(renderer.lightProbeUsage) || ProbeRun.Baked(renderer))
                return;
            var areas = rules.Areas;
            var transform = renderer.transform;
            if (reference != null && transform.IsChildOf(reference) || rules.IsIgnored(transform) || areas != null && areas.IsExcluded(transform))
                return;
            if (renderer.lightProbeUsage == LightProbeUsage.UseProxyVolume)
            {
                var volume = renderer.lightProbeProxyVolumeOverride != null
                    ? renderer.lightProbeProxyVolumeOverride.GetComponent<LightProbeProxyVolume>() : renderer.GetComponent<LightProbeProxyVolume>();
                if (volume != null)
                {
                    foreach (var corner in ProbeRun.ProxyCorners(volume, renderer))
                        if (areas == null || !areas.InExcludedBox(corner))
                            found.Add((corner, renderer.SessionId(), renderer.name));
                    return;
                }
            }
            var anchor = renderer.probeAnchor != null ? renderer.probeAnchor.position : renderer.bounds.center;
            if (areas == null || !areas.InExcludedBox(anchor))
                found.Add((anchor, renderer.SessionId(), renderer.name));
        }

        private static void AddSiblings(Dictionary<int, int[]> siblings, LODGroup group)
        {
            var ids = group.GetLODs().Where(level => level.renderers != null).SelectMany(level => level.renderers)
                .Where(renderer => renderer != null).Select(renderer => renderer.SessionId()).Distinct().ToArray();
            if (ids.Length < 2)
                return;
            foreach (int id in ids)
                siblings[id] = ids;
        }

        // The largest group of the geometry taken as one object's own (as ProbeMovingCentres.MaxSize).
        public const float OwnGroupSize = ProbeMovingCentres.MaxSize;

        // The receivers of the points within the box (in plan, 2 m round it: a big model across its edge may have its middle far
        // outside), the points closer than ObjectMerge one, each with the geometry sources of its renderers (indices into
        // `sources`, the list the geometry checked against is built of) and of the rest of its object: no wall between it and the
        // probes round it. A car window's middle stands in the cabin, and its light came "from behind a wall" through the car's
        // own glass and doors.
        // lodSiblings: the scene's (LitObjects.LodSiblings); with it a renderer's own geometry is that of every level of its LODGroup, and
        // the levels of one model are one receiver (null: each renderer by itself).
        public static List<ProbeReceiver> ObjectReceivers(IEnumerable<(Vector3 point, int renderer, string name)> points, ProbeBox box,
            IReadOnlyList<ProbeGeometrySource> sources, IReadOnlyDictionary<int, int[]> lodSiblings = null)
        {
            var byRenderer = new Dictionary<int, List<int>>();
            for (int i = 0; i < sources.Count; i++)
            {
                if (!byRenderer.TryGetValue(sources[i].rendererId, out var list))
                    byRenderer[sources[i].rendererId] = list = new List<int>();
                list.Add(i);
            }
            bool Within(Vector3 point) => point.x >= box.min.x - 2f && point.x <= box.max.x + 2f && point.z >= box.min.z - 2f && point.z <= box.max.z + 2f;
            var receivers = new List<ProbeReceiver>();
            // Points are merged only within one object (its group of the geometry, else its name): two objects on the two
            // sides of a thin wall stay two receivers, each seeing the probes from its own side with its own geometry.
            var kept = new Dictionary<string, (ProbeOutdoorOptimizer.SpatialSet near, List<ProbeReceiver> mine)>(StringComparer.Ordinal);
            foreach (var (point, renderer, name) in points)
            {
                if (!Within(point))
                    continue;
                int[] levels = null;
                lodSiblings?.TryGetValue(renderer, out levels);
                var parts = OwnParts(byRenderer, renderer, levels);
                // The first of the object's parts that stands in a group, in the geometry's order: the same from every level.
                string group = parts?.OrderBy(part => part).Select(part => GroupKey(sources[part])).FirstOrDefault(named => named != null);
                // A model none of whose levels the geometry holds is still one object: by its LODGroup, not by a level's name.
                string key = group != null ? "g:" + group : levels != null ? "l:" + levels.Min() : "n:" + name;
                if (!kept.TryGetValue(key, out var objectPoints))
                    kept[key] = objectPoints = (new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), ObjectMerge), new List<ProbeReceiver>());
                ProbeReceiver receiver;
                if (objectPoints.near.Near(point))
                    receiver = objectPoints.mine.OrderBy(other => (other.position - point).sqrMagnitude).First();
                else
                {
                    objectPoints.near.Add(point);
                    receiver = new ProbeReceiver { position = point, name = name, key = key, own = new HashSet<int>() };
                    receivers.Add(receiver);
                    objectPoints.mine.Add(receiver);
                }
                if (parts != null)
                    receiver.own.UnionWith(parts);
            }
            AddOwnGroups(receivers, sources);
            foreach (var receiver in receivers)
                receiver.ownRenderers = new HashSet<int>(receiver.own.Select(source => sources[source].rendererId));
            return receivers;
        }

        // The geometry sources of a renderer, and of the other levels of its LODGroup (null: none of them is in the geometry).
        private static List<int> OwnParts(Dictionary<int, List<int>> byRenderer, int renderer, int[] levels)
        {
            byRenderer.TryGetValue(renderer, out var parts);
            if (levels == null)
                return parts;
            var all = parts != null ? new List<int>(parts) : new List<int>();
            foreach (int level in levels.Where(level => level != renderer))
                if (byRenderer.TryGetValue(level, out var more))
                    all.AddRange(more);
            return all.Count > 0 ? all : null;
        }

        // One object of the geometry: its group's name and where its box stands (centimetres), so two windows of one name far
        // apart are two objects, each its own geometry and no other's (null: in no group).
        private static string GroupKey(ProbeGeometrySource source) =>
            string.IsNullOrEmpty(source.group) ? null
                : $"{source.group}@{Mathf.RoundToInt(source.groupBounds.center.x * 100f)},{Mathf.RoundToInt(source.groupBounds.center.y * 100f)},{Mathf.RoundToInt(source.groupBounds.center.z * 100f)}";

        // The rest of each receiver's object: its other parts in the same group of the geometry (a door's glass, a window's
        // frame, a car's other windows), a group no larger than an object and with no architecture in it.
        private static void AddOwnGroups(List<ProbeReceiver> receivers, IReadOnlyList<ProbeGeometrySource> sources)
        {
            var byGroup = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var notObject = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                string key = GroupKey(source);
                if (key == null)
                    continue;
                if (source.architecture || source.groupSize > OwnGroupSize)
                    notObject.Add(key);
                if (!byGroup.TryGetValue(key, out var list))
                    byGroup[key] = list = new List<int>();
                list.Add(i);
            }
            foreach (var receiver in receivers)
            {
                var groups = receiver.own.Select(index => GroupKey(sources[index])).Where(group => group != null && !notObject.Contains(group)).Distinct().ToList();
                foreach (string group in groups)
                    receiver.own.UnionWith(byGroup[group]);
            }
        }

        // What separates light for a measure of places away from the layout that found the leaves (this one, the rooms' final check,
        // the open space's check of the rooms' places): ProbeLayout.Separates, and the fixed furniture leaves the rooms' layouts
        // took as walls. A leaf that opens stays out.
        public static ProbeSourceFilter Barrier(IReadOnlyList<ProbeGeometrySource> sources, ProbeLayoutSettings settings, IEnumerable<string> doorLeaves = null)
        {
            var leaves = new HashSet<string>(doorLeaves ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            return new ProbeSourceFilter(source => source >= 0 && source < sources.Count && (ProbeLayout.Separates(sources[source], settings)
                || (sources[source].kind == ProbeGeometryClass.Furniture && !sources[source].opens && leaves.Contains(sources[source].group))));
        }

        // The receivers against a probe set as Unity tetrahedralizes it. barrier: what separates light (ProbeLayout.Separates
        // and the closed leaves); ownPassThrough off measures as the layouts have (an object's own surface is a wall).
        // In one call, on the caller's thread: a set of a level's size goes by Prepare and Evaluate instead.
        public static ProbeQualityReport Measure(IReadOnlyList<Vector3> probes, IReadOnlyList<ProbeReceiver> receivers, ProbeGeometryIndex geometry,
            ProbeSourceFilter barrier, ProbeLayoutSettings settings, ProbeLayout.Tetrahedralizer tetrahedralize, Func<Vector3, bool> solid,
            bool ownPassThrough = true, ISet<Vector3> insideOnPurpose = null) =>
            Evaluate(Prepare(probes, settings, tetrahedralize, solid, insideOnPurpose), receivers, geometry, barrier, settings, default, ownPassThrough);

        // The measure's main-thread half: Unity's tetrahedra of the set (an editor call) and its probes in colliders (physics).
        internal sealed class Prepared
        {
            public IReadOnlyList<Vector3> Probes;
            // Null with fewer than four probes: every receiver is outside them.
            public ProbeLayout.Hull Hull;
            public int ProbesInColliders;
            public int ProbesInMovingObjects;
            // The probes at openings (null: none known): a close pair of two of them is counted apart.
            public ISet<Vector3> AtOpenings;

            // The probes a place's blend takes, the corners of its tetrahedron with their weights; none outside the probes.
            public List<(Vector3 probe, float weight)> Reads(Vector3 place)
            {
                var read = new List<(Vector3, float)>(4);
                var weights = default(Vector4);
                int found = Hull != null ? Hull.Find(place, out weights) : -1;
                for (int k = 0; found >= 0 && k < 4; k++)
                    if (weights[k] > 1e-4f)
                        read.Add((Hull.Vertices[found][k].position, weights[k]));
                return read;
            }
        }

        // insideOnPurpose: where a moving object's probe stands at its centre, inside its model (ProbeMovingCentres): those of
        // the probes are counted apart, not as probes in colliders.
        public static Prepared Prepare(IReadOnlyList<Vector3> probes, ProbeLayoutSettings settings, ProbeLayout.Tetrahedralizer tetrahedralize, Func<Vector3, bool> solid,
            IEnumerable<Vector3> insideOnPurpose = null, IEnumerable<Vector3> atOpenings = null)
        {
            var candidates = probes.Select(position => new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted }).ToList();
            var onPurpose = new HashSet<Vector3>(insideOnPurpose ?? Enumerable.Empty<Vector3>(), ExactVector3Comparer.Instance);
            return new Prepared
            {
                Probes = probes,
                Hull = candidates.Count < 4 ? null : ProbeLayout.Hull.Build(candidates, tetrahedralize, settings.HullBucket),
                ProbesInColliders = solid != null ? probes.Count(probe => !onPurpose.Contains(probe) && solid(probe)) : 0,
                ProbesInMovingObjects = probes.Count(onPurpose.Contains),
                AtOpenings = atOpenings == null ? null : new HashSet<Vector3>(atOpenings, ExactVector3Comparer.Instance),
            };
        }

        // Prepare for a set of a level's size, as the stages of a tab's job: Steps on the main thread (Unity's tetrahedra in the
        // one call they are, then the probes in colliders a few hundred a step), Finish on the worker (the tetrahedra mapped to
        // the probes, tens of thousands of them). The same Prepared as Prepare gives.
        internal sealed class Preparing
        {
            // The probes a step of Steps asks the physics about.
            private const int ColliderStep = 256;

            private readonly IReadOnlyList<Vector3> _probes;
            private readonly ProbeLayoutSettings _settings;
            private readonly ProbeLayout.Tetrahedralizer _tetrahedralize;
            private readonly Func<Func<Vector3, bool>> _solid;
            private readonly HashSet<Vector3> _onPurpose;
            private readonly IEnumerable<Vector3> _atOpenings;
            private List<ProbeCandidate> _candidates;
            private int[] _indices;
            private Vector3[] _positions;
            private int _inColliders;

            public Preparing(IReadOnlyList<Vector3> probes, ProbeLayoutSettings settings, ProbeLayout.Tetrahedralizer tetrahedralize,
                Func<Func<Vector3, bool>> solid, IEnumerable<Vector3> insideOnPurpose = null, IEnumerable<Vector3> atOpenings = null)
            {
                _probes = probes;
                _settings = settings;
                _tetrahedralize = tetrahedralize;
                _solid = solid;
                _onPurpose = new HashSet<Vector3>(insideOnPurpose ?? Enumerable.Empty<Vector3>(), ExactVector3Comparer.Instance);
                _atOpenings = atOpenings;
            }

            // Main thread. solid is asked for when its step comes (the physics is synced there, a step of its own).
            public IEnumerator<float> Steps()
            {
                _candidates = _probes.Select(position => new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted }).ToList();
                yield return 0f;
                if (_candidates.Count >= 4)
                {
                    // One call of Unity's over every probe (60 to 80 ms for 8,000 of them): nothing in it is ours to split.
                    UiJob.UnityCall("Lightmapping.Tetrahedralize");
                    ProbeLayout.Hull.Tetrahedralized(_candidates, _tetrahedralize, out _indices, out _positions);
                    yield return .5f;
                }
                UiJob.Doing("the physics synced with the scene");
                var solid = _solid?.Invoke();
                yield return .5f;
                if (solid == null)
                    yield break;
                UiJob.Doing(InColliders);
                for (int i = 0; i < _probes.Count; i++)
                {
                    if (!_onPurpose.Contains(_probes[i]) && solid(_probes[i]))
                        _inColliders++;
                    if (i % ColliderStep != ColliderStep - 1)
                        continue;
                    yield return .5f + .5f * i / _probes.Count;
                    UiJob.Doing(InColliders);
                }
            }

            private const string InColliders = "the probes in colliders";

            // Any thread, after Steps ran to their end.
            public Prepared Finish() => new Prepared
            {
                Probes = _probes,
                Hull = _indices == null ? null : ProbeLayout.Hull.Build(_candidates, _indices, _positions, _settings.HullBucket),
                ProbesInColliders = _inColliders,
                ProbesInMovingObjects = _probes.Count(_onPurpose.Contains),
                AtOpenings = _atOpenings == null ? null : new HashSet<Vector3>(_atOpenings, ExactVector3Comparer.Instance),
            };
        }

        // The other half, no Unity object in it: the receivers in the tetrahedra and the walls between them and the probes. On a
        // worker for a set of a level's size (tens of thousands of receivers, a ray to each probe of a receiver's tetrahedron).
        public static ProbeQualityReport Evaluate(Prepared prepared, IReadOnlyList<ProbeReceiver> receivers, ProbeGeometryIndex geometry,
            ProbeSourceFilter barrier, ProbeLayoutSettings settings, CancellationToken cancel = default, bool ownPassThrough = true)
        {
            var probes = prepared.Probes;
            var hull = prepared.Hull;
            var report = new ProbeQualityReport { Probes = probes.Count, ProbesInColliders = prepared.ProbesInColliders, ProbesInMovingObjects = prepared.ProbesInMovingObjects };
            for (int i = 0; i < receivers.Count; i++)
            {
                if ((i & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var receiver = receivers[i];
                if (receiver.IsObject) report.Objects++;
                else report.Players++;
                var weights = default(Vector4);
                int found = hull != null ? hull.Find(receiver.position, out weights) : -1;
                bool inside = found >= 0;
                int wall = -1;
                List<(Vector3, float)> behind = null;
                float leak = inside ? LeakAt(hull, found, weights, receiver, geometry, barrier, ownPassThrough, out wall, ref behind) : 0f;
                if (inside && !(leak > settings.LeakThreshold))
                {
                    if (leak > 0f)
                        report.Slight[receiver] = leak;
                    continue;
                }
                CountProblem(report, receiver, inside);
                report.Problems.Add((receiver, inside, leak, wall));
                if (behind != null)
                    report.Behind[receiver] = behind;
            }
            cancel.ThrowIfCancellationRequested();
            report.ClosePairs = ClosePairs(probes, ProbeQualityReport.PairDistance, prepared.AtOpenings, out report.OpeningPairs);
            return report;
        }

        // The weight of the probes of a receiver's tetrahedron that it sees only through a wall, and the surface before the
        // heaviest of them (-1: none); behind takes each of them with its weight.
        static float LeakAt(ProbeLayout.Hull hull, int found, Vector4 weights, ProbeReceiver receiver, ProbeGeometryIndex geometry, ProbeSourceFilter barrier,
            bool ownPassThrough, out int wall, ref List<(Vector3, float)> behind)
        {
            wall = -1;
            float leak = 0f, heaviest = 0f;
            for (int k = 0; k < 4; k++)
            {
                var target = hull.Vertices[found][k].position;
                if (!Wall(geometry, barrier, receiver.position, target, ownPassThrough ? receiver.own : null, out var hit))
                    continue;
                leak += weights[k];
                (behind ??= new List<(Vector3, float)>(4)).Add((target, weights[k]));
                if (weights[k] > heaviest)
                {
                    heaviest = weights[k];
                    wall = hit.source;
                }
            }
            return leak;
        }

        // A receiver with a problem: outside the probes, or inside them with light from behind a wall.
        static void CountProblem(ProbeQualityReport report, ProbeReceiver receiver, bool inside)
        {
            if (receiver.IsObject && inside) report.ObjectsLeaking++;
            else if (receiver.IsObject) report.ObjectsOutside++;
            else if (inside) report.PlayersLeaking++;
            else report.PlayersOutside++;
        }

        // The first separating surface between two points, the receiver's own surfaces (null: none) passed through: the one test of
        // light from behind a wall for a receiver, in the measure, the rooms' layout and the open ground.
        public static bool Wall(ProbeGeometryIndex geometry, ProbeSourceFilter barrier, Vector3 from, Vector3 to, HashSet<int> own, out ProbeSurfaceHit hit)
        {
            hit = default;
            var direction = to - from;
            float distance = direction.magnitude;
            // Its own surfaces left out of the ray, not stepped past: a wall closer behind one than any step still stops it.
            return distance >= 1e-4f && ProbeOutdoorOptimizer.RayPastOwn(geometry, from, direction / distance, distance, barrier, own, out hit);
        }

        // Pairs of probes closer than the distance, each pair once.
        public static int ClosePairs(IReadOnlyList<Vector3> probes, float distance) => ClosePairs(probes, distance, null, out _);

        // atOpenings: the probes at openings (null: none); a pair of two of them goes to `openingPairs`, not to the count.
        public static int ClosePairs(IReadOnlyList<Vector3> probes, float distance, ISet<Vector3> atOpenings, out int openingPairs)
        {
            openingPairs = 0;
            var opening = new bool[probes.Count];
            for (int i = 0; atOpenings != null && i < probes.Count; i++)
                opening[i] = atOpenings.Contains(probes[i]);
            var cells = new Dictionary<Vector3Int, List<int>>();
            Vector3Int Cell(Vector3 p) => new Vector3Int(Mathf.FloorToInt(p.x / distance), Mathf.FloorToInt(p.y / distance), Mathf.FloorToInt(p.z / distance));
            for (int i = 0; i < probes.Count; i++)
            {
                var cell = Cell(probes[i]);
                if (!cells.TryGetValue(cell, out var list))
                    cells[cell] = list = new List<int>();
                list.Add(i);
            }
            int pairs = 0;
            float squared = distance * distance;
            for (int i = 0; i < probes.Count; i++)
            {
                var cell = Cell(probes[i]);
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            if (!cells.TryGetValue(cell + new Vector3Int(x, y, z), out var list))
                                continue;
                            foreach (int j in list)
                            {
                                if (j <= i || (probes[j] - probes[i]).sqrMagnitude >= squared)
                                    continue;
                                if (opening[i] && opening[j])
                                    openingPairs++;
                                else
                                    pairs++;
                            }
                        }
            }
            return pairs;
        }
    }
}
