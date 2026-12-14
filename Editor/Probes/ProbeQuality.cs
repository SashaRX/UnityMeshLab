using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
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
        // The geometry sources of the object's own renderers: passed through by the check from behind a wall.
        public HashSet<int> own;
        // Their renderers (ProbeGeometrySource.rendererId): the same geometry in another snapshot of the scene.
        public HashSet<int> ownRenderers;

        public bool IsObject => name != null;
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
        // Pairs of probes closer than PairDistance.
        public int ClosePairs;
        public const float PairDistance = .6f;
        // wall: the geometry source of the surface before the heaviest probe seen through one (-1: none).
        public readonly List<(ProbeReceiver receiver, bool inside, float leak, int wall)> Problems = new List<(ProbeReceiver, bool, float, int)>();

        public int Problematic => PlayersOutside + PlayersLeaking + ObjectsOutside + ObjectsLeaking;
    }

    internal static class ProbeQuality
    {
        // An object's points closer than this are one (as ProbeRun.ProbeUsers): its renderers join the kept one's own.
        public const float ObjectMerge = .5f;

        // The points the renderers lit by the probes take their light at, each with its renderer: enabled, reading the probes, not
        // baked, not ignored or excluded (as ProbeRun.ProbeUsers). A proxy volume's corners are its points. Read once a run.
        public static List<(Vector3 point, int renderer, string name)> ObjectPoints(Scene scene, ProbeSceneRules rules)
        {
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var areas = rules.Areas;
            var found = new List<(Vector3, int, string)>();
            foreach (var renderer in scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Renderer>(false)))
            {
                if (!renderer.enabled || !ProbeRun.UsesSpatialProbes(renderer.lightProbeUsage) || ProbeRun.Baked(renderer))
                    continue;
                var transform = renderer.transform;
                if (reference != null && transform.IsChildOf(reference) || rules.IsIgnored(transform) || areas != null && areas.IsExcluded(transform))
                    continue;
                if (renderer.lightProbeUsage == LightProbeUsage.UseProxyVolume)
                {
                    var volume = renderer.lightProbeProxyVolumeOverride != null
                        ? renderer.lightProbeProxyVolumeOverride.GetComponent<LightProbeProxyVolume>() : renderer.GetComponent<LightProbeProxyVolume>();
                    if (volume != null)
                    {
                        foreach (var corner in ProbeRun.ProxyCorners(volume, renderer))
                            if (areas == null || !areas.InExcludedBox(corner))
                                found.Add((corner, renderer.GetInstanceID(), renderer.name));
                        continue;
                    }
                }
                var anchor = renderer.probeAnchor != null ? renderer.probeAnchor.position : renderer.bounds.center;
                if (areas == null || !areas.InExcludedBox(anchor))
                    found.Add((anchor, renderer.GetInstanceID(), renderer.name));
            }
            return found;
        }

        // The largest group of the geometry taken as one object's own (as ProbeMovingCentres.MaxSize).
        public const float OwnGroupSize = ProbeMovingCentres.MaxSize;

        public static List<ProbeReceiver> ObjectReceivers(Scene scene, ProbeBox box, ProbeSceneRules rules, IReadOnlyList<ProbeGeometrySource> sources) =>
            ObjectReceivers(ObjectPoints(scene, rules), box, sources);

        // The receivers of the points within the box (in plan, 2 m round it), the points closer than ObjectMerge one, each with
        // the geometry sources of its renderers (indices into `sources`, the list the geometry checked against is built of).
        public static List<ProbeReceiver> ObjectReceivers(IEnumerable<(Vector3 point, int renderer, string name)> points, ProbeBox box,
            IReadOnlyList<ProbeGeometrySource> sources)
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
                byRenderer.TryGetValue(renderer, out var parts);
                string group = parts != null && parts.Count > 0 ? GroupKey(sources[parts[0]]) : null;
                string key = group != null ? "g:" + group : "n:" + name;
                if (!kept.TryGetValue(key, out var objectPoints))
                    kept[key] = objectPoints = (new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), ObjectMerge), new List<ProbeReceiver>());
                ProbeReceiver receiver;
                if (objectPoints.near.Near(point))
                    receiver = objectPoints.mine.OrderBy(other => (other.position - point).sqrMagnitude).First();
                else
                {
                    objectPoints.near.Add(point);
                    receiver = new ProbeReceiver { position = point, name = name, own = new HashSet<int>() };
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

        // The receivers against a probe set as Unity tetrahedralizes it. barrier: what separates light (ProbeLayout.Separates
        // and the closed leaves); ownPassThrough off measures as the layouts have (an object's own surface is a wall).
        public static ProbeQualityReport Measure(IReadOnlyList<Vector3> probes, IReadOnlyList<ProbeReceiver> receivers, ProbeGeometryIndex geometry,
            ProbeSourceFilter barrier, ProbeLayoutSettings settings, ProbeLayout.Tetrahedralizer tetrahedralize, Func<Vector3, bool> solid,
            bool ownPassThrough = true)
        {
            var report = new ProbeQualityReport { Probes = probes.Count };
            var candidates = probes.Select(position => new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted }).ToList();
            var hull = candidates.Count < 4 ? null : ProbeLayout.Hull.Build(candidates, tetrahedralize, settings.HullBucket);
            foreach (var receiver in receivers)
            {
                if (receiver.IsObject) report.Objects++;
                else report.Players++;
                float leak = 0f;
                var weights = default(Vector4);
                int found = hull != null ? hull.Find(receiver.position, out weights) : -1;
                if (found < 0)
                {
                    if (receiver.IsObject) report.ObjectsOutside++;
                    else report.PlayersOutside++;
                    report.Problems.Add((receiver, false, 0f, -1));
                    continue;
                }
                int wall = -1;
                float heaviest = 0f;
                for (int k = 0; k < 4; k++)
                {
                    var target = hull.Vertices[found][k].position;
                    if (!Wall(geometry, barrier, receiver.position, target, ownPassThrough ? receiver.own : null, out var hit))
                        continue;
                    leak += weights[k];
                    if (weights[k] > heaviest)
                    {
                        heaviest = weights[k];
                        wall = hit.source;
                    }
                }
                if (leak > settings.LeakThreshold)
                {
                    if (receiver.IsObject) report.ObjectsLeaking++;
                    else report.PlayersLeaking++;
                    report.Problems.Add((receiver, true, leak, wall));
                }
            }
            if (solid != null)
                report.ProbesInColliders = probes.Count(solid);
            report.ClosePairs = ClosePairs(probes, ProbeQualityReport.PairDistance);
            return report;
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
        public static int ClosePairs(IReadOnlyList<Vector3> probes, float distance)
        {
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
                                if (j > i && (probes[j] - probes[i]).sqrMagnitude < squared)
                                    pairs++;
                        }
            }
            return pairs;
        }
    }
}
