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
        public readonly List<(ProbeReceiver receiver, bool inside, float leak)> Problems = new List<(ProbeReceiver, bool, float)>();

        public int Problematic => PlayersOutside + PlayersLeaking + ObjectsOutside + ObjectsLeaking;
    }

    internal static class ProbeQuality
    {
        // An object's points closer than this are one (as ProbeRun.ProbeUsers): its renderers join the kept one's own.
        public const float ObjectMerge = .5f;
        // Passes through an object's own surfaces on one line to a probe.
        private const int MaxOwnSurfaces = 16;

        // The points the renderers lit by the probes over the box take their light at, each with its renderers' sources. The same
        // renderers as ProbeRun.ProbeUsers: enabled, reading the probes, not baked, not ignored or excluded. A proxy volume's
        // corners are its points.
        public static List<ProbeReceiver> ObjectReceivers(Scene scene, ProbeBox box, ProbeSceneRules rules, IReadOnlyList<ProbeGeometrySource> sources)
        {
            var byRenderer = new Dictionary<int, List<int>>();
            for (int i = 0; i < sources.Count; i++)
            {
                if (!byRenderer.TryGetValue(sources[i].rendererId, out var list))
                    byRenderer[sources[i].rendererId] = list = new List<int>();
                list.Add(i);
            }
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var areas = rules.Areas;
            bool Within(Vector3 point) => point.x >= box.min.x - 2f && point.x <= box.max.x + 2f && point.z >= box.min.z - 2f && point.z <= box.max.z + 2f;
            var found = new List<(Vector3 point, Renderer renderer)>();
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
                            if (Within(corner))
                                found.Add((corner, renderer));
                        continue;
                    }
                }
                var anchor = renderer.probeAnchor != null ? renderer.probeAnchor.position : renderer.bounds.center;
                if (Within(anchor))
                    found.Add((anchor, renderer));
            }
            var receivers = new List<ProbeReceiver>();
            var kept = new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), ObjectMerge);
            var at = new Dictionary<Vector3, ProbeReceiver>();
            foreach (var (point, renderer) in found)
            {
                if (areas != null && areas.InExcludedBox(point))
                    continue;
                ProbeReceiver receiver;
                if (kept.Near(point))
                {
                    receiver = receivers.OrderBy(other => (other.position - point).sqrMagnitude).First();
                }
                else
                {
                    kept.Add(point);
                    receiver = new ProbeReceiver { position = point, name = renderer.name, own = new HashSet<int>() };
                    receivers.Add(receiver);
                }
                if (byRenderer.TryGetValue(renderer.GetInstanceID(), out var own))
                    receiver.own.UnionWith(own);
            }
            return receivers;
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
                    report.Problems.Add((receiver, false, 0f));
                    continue;
                }
                for (int k = 0; k < 4; k++)
                {
                    var target = hull.Vertices[found][k].position;
                    if (Behind(geometry, barrier, receiver.position, target, ownPassThrough ? receiver.own : null))
                        leak += weights[k];
                }
                if (leak > settings.LeakThreshold)
                {
                    if (receiver.IsObject) report.ObjectsLeaking++;
                    else report.PlayersLeaking++;
                    report.Problems.Add((receiver, true, leak));
                }
            }
            if (solid != null)
                report.ProbesInColliders = probes.Count(solid);
            report.ClosePairs = ClosePairs(probes, ProbeQualityReport.PairDistance);
            return report;
        }

        // Whether a separating surface stands between the two points, the receiver's own surfaces passed through.
        public static bool Behind(ProbeGeometryIndex geometry, ProbeSourceFilter barrier, Vector3 from, Vector3 to, HashSet<int> own)
        {
            var origin = from;
            for (int pass = 0; pass <= MaxOwnSurfaces; pass++)
            {
                var direction = to - origin;
                float distance = direction.magnitude;
                if (distance < 1e-4f || !geometry.Ray(origin, direction / distance, distance, out var hit, barrier))
                    return false;
                if (own == null || !own.Contains(hit.source))
                    return true;
                origin = hit.point + direction / distance * 1e-3f;
            }
            return true;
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
