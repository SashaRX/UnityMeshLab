using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // A moving object's probe: the centre of its renderers that are not baked into the lightmaps.
    internal struct ProbeMovingCentre
    {
        public Vector3 position;
        public string name;
    }

    // The moving objects of a scene (ProbeSceneRules.centreComponents: a network door, a breakable pane) and the probe each
    // gets at its centre. Their renderers take their light from the probes, and the probe at the centre is the light the
    // object is in wherever it turns or breaks. Read on the main thread.
    internal static class ProbeMovingCentres
    {
        // Wider than this the object is a holder of many (a level's network root with its leftovers), not one object.
        public const float MaxSize = 6f;
        // A flat object (a mark on the floor) gets its probe this high over it, not in the floor.
        public const float FlatHeight = .1f;
        public const float FlatLift = .5f;

        // Each moving object's probe, the objects of one place as one probe (closer than spacing). An object counts its own
        // renderers, not those of a moving object under it (a pane in a door gets its own). Left out as the scene's capture
        // leaves them: probe tooling, the hand-placed probes' root, an Exclude area's objects. skipped: why an object got none.
        public static List<ProbeMovingCentre> Find(Scene scene, ProbeSceneRules rules, float spacing, List<string> skipped = null)
        {
            var centres = new List<ProbeMovingCentre>();
            if (rules.centreComponents == null || rules.centreComponents.Count == 0 || !scene.IsValid())
                return centres;
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var all = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(false)).ToList();
            var moving = new HashSet<Transform>(all.Where(transform => rules.IsCentreObject(transform.gameObject)));
            Transform OwnerOf(Transform transform)
            {
                for (var current = transform; current != null; current = current.parent)
                    if (moving.Contains(current))
                        return current;
                return null;
            }
            var boxes = new Dictionary<Transform, Bounds>();
            foreach (var renderer in all.SelectMany(transform => transform.GetComponents<Renderer>()))
            {
                if (!renderer.enabled || !ProbeRun.UsesSpatialProbes(renderer.lightProbeUsage) || ProbeRun.Baked(renderer))
                    continue;
                var transform = renderer.transform;
                if (reference != null && transform.IsChildOf(reference) || rules.IsIgnored(transform))
                    continue;
                var owner = OwnerOf(transform);
                if (owner == null)
                    continue;
                var bounds = renderer.bounds;
                if (boxes.TryGetValue(owner, out var box))
                {
                    box.Encapsulate(bounds);
                    bounds = box;
                }
                boxes[owner] = bounds;
            }
            var kept = new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), spacing);
            foreach (var owner in all.Where(boxes.ContainsKey))
            {
                var box = boxes[owner];
                float size = Mathf.Max(box.size.x, box.size.y, box.size.z);
                if (size > MaxSize)
                {
                    skipped?.Add($"{owner.name}: {size:0.#} m across, more than one object");
                    continue;
                }
                var position = box.center;
                if (box.size.y < FlatHeight)
                    position.y = box.max.y + FlatLift;
                if (rules.Areas != null && rules.Areas.InExcludedBox(position))
                    continue;
                if (kept.Near(position))
                    continue;
                kept.Add(position);
                centres.Add(new ProbeMovingCentre { position = position, name = owner.name });
            }
            return centres;
        }

        // The probe of a moving object as a result's candidate: kept whatever the checks and the optimisation say.
        public static ProbeCandidate Candidate(ProbeMovingCentre centre, string zone) => new ProbeCandidate
        {
            position = centre.position, found = centre.position, zone = zone, purpose = ProbeCandidatePurpose.MovingCentre,
            status = ProbeCandidateStatus.Accepted, reason = $"The centre of {centre.name}, a moving object lit by the probes",
        };
    }
}
