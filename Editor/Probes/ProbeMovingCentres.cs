using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // A moving object's probe: the centre of its renderers that are not baked into the lightmaps, or a side of a leaf of it
    // that takes part in the bake.
    internal struct ProbeMovingCentre
    {
        public Vector3 position;
        public string name;
        // A side of a leaf that takes part in the bake (ProbeMovingCentres.Sides), not a centre.
        public bool side;
        // A centre's object: the box of the renderers it is the centre of (ProbeMovingCentres.Serves).
        public Bounds box;
    }

    // The moving objects of a scene (ProbeSceneRules.centreComponents: a network door, a breakable pane) and the probes each
    // gets. Their renderers take their light from the probes, and the probe at the centre is the light the object is in
    // wherever it turns or breaks. A leaf that takes part in the bake (Contribute GI, Receive GI from the probes, casting
    // shadows: a door's leaf on Level_Plan) shades a probe inside it, so a leaf gets two probes instead, one at each of its
    // sides, where the leaf is while it opens. Read on the main thread.
    internal static class ProbeMovingCentres
    {
        // Wider than this the object is a holder of many (a level's network root with its leftovers), not one object.
        public const float MaxSize = 6f;
        // A flat object (a mark on the floor) gets its probe this high over it, not in the floor.
        public const float FlatHeight = .1f;
        public const float FlatLift = .5f;
        // A side's probe is at least this far off the leaf's face, out of the shade the leaf casts in the bake.
        public const float SideGap = .15f;
        // A leaf with no hinge (it slides, or turns about its middle): its sides this far off its middle at most.
        public const float MaxSide = .6f;
        // A hinged leaf opening to one side sweeps a quarter of a disc as wide as the leaf; the middle of that quarter is this
        // share of the leaf's width from the hinge along the closed leaf and off it: 4 / 3π.
        public static readonly float SweepMiddle = 4f / (3f * Mathf.PI);
        // A transform of a leaf is its hinge when it stands at an edge of the leaf: within this share of the leaf's width of
        // the edge, and within this of the leaf's plane.
        public const float HingeEdge = .15f;
        public const float HingePlane = .25f;
        // Pulled in towards the leaf by this much while a side is in a collider.
        private const float SideStep = .1f;

        // Each moving object's probes, the probes of one place as one (closer than spacing). An object counts its own
        // renderers, not those of a moving object under it (a pane in a door gets its own). Left out as the scene's capture
        // leaves them: probe tooling, the hand-placed probes' root, an Exclude area's objects. skipped: why an object got none,
        // or fewer.
        public static List<ProbeMovingCentre> Find(Scene scene, ProbeSceneRules rules, float spacing, List<string> skipped = null)
        {
            var centres = new List<ProbeMovingCentre>();
            ProbeHierarchyWalk.Drain(FindSteps(scene, rules, spacing, skipped, null, centres));
            return centres;
        }

        // Find in steps, the probes into centres: a step is yielded whenever due says so (null: never), an object destroyed
        // between two steps is passed over.
        internal static IEnumerator<float> FindSteps(Scene scene, ProbeSceneRules rules, float spacing, List<string> skipped, Func<bool> due,
            List<ProbeMovingCentre> centres)
        {
            var marked = new ProbeCentreObjects(rules);
            if (!marked.Any || !scene.IsValid())
                yield break;
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var all = new List<Transform>();
            var renderers = new List<Renderer>();
            var moving = new HashSet<Transform>();
            var own = new List<Component>();
            using (var walk = ProbeHierarchyWalk.Objects(scene.GetRootGameObjects(), false, go =>
                   {
                       all.Add(go.transform);
                       go.GetComponents(own);
                       foreach (var component in own)
                       {
                           if (marked.Marks(component))
                               moving.Add(go.transform);
                           if (component is Renderer renderer)
                               renderers.Add(renderer);
                       }
                       return false;
                   }, due))
                while (walk.MoveNext())
                    yield return .5f * walk.Current;
            Transform OwnerOf(Transform transform)
            {
                for (var current = transform; current != null; current = current.parent)
                    if (moving.Contains(current))
                        return current;
                return null;
            }
            void Grow(Dictionary<Transform, Bounds> boxes, Transform owner, Bounds bounds)
            {
                if (boxes.TryGetValue(owner, out var box))
                {
                    box.Encapsulate(bounds);
                    bounds = box;
                }
                boxes[owner] = bounds;
            }
            var whole = new Dictionary<Transform, Bounds>();
            var free = new Dictionary<Transform, Bounds>();
            var inBake = new Dictionary<Transform, List<Renderer>>();
            for (int i = 0; i < renderers.Count; i++)
            {
                if (due != null && due())
                    yield return .5f + .3f * i / renderers.Count;
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !ProbeRun.UsesSpatialProbes(renderer.lightProbeUsage) || ProbeRun.Baked(renderer))
                    continue;
                var owner = OwnerOf(renderer.transform);
                if (owner == null)
                    continue;
                Grow(whole, owner, renderer.bounds);
                if (ShadesInTheBake(renderer))
                {
                    if (!inBake.TryGetValue(owner, out var leaves))
                        inBake[owner] = leaves = new List<Renderer>();
                    leaves.Add(renderer);
                }
                else
                    Grow(free, owner, renderer.bounds);
            }
            var solid = inBake.Count > 0 ? ProbeRun.ColliderTest(scene) : null;
            var kept = new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), spacing);
            void Add(Vector3 position, string name, bool side, Bounds box = default)
            {
                if (rules.Areas != null && rules.Areas.InExcludedBox(position) || kept.Near(position))
                    return;
                kept.Add(position);
                centres.Add(new ProbeMovingCentre { position = position, name = name, side = side, box = box });
            }
            // An owner destroyed after its part was filed is passed over below, as one destroyed before.
            var parts = new List<(Transform owner, Bounds rest, List<Leaf> leaves)>();
            foreach (var owner in all.Where(transform => transform != null && whole.ContainsKey(transform)))
            {
                if (due != null && due())
                    yield return .8f;
                if (owner == null || reference != null && owner.IsChildOf(reference) || rules.IsIgnored(owner))
                    continue;
                var box = whole[owner];
                float size = Mathf.Max(box.size.x, box.size.y, box.size.z);
                if (size > MaxSize)
                {
                    skipped?.Add($"{owner.name}: {UiNumber.Of(size, "0.#")} m across, more than one object");
                    continue;
                }
                var leaves = inBake.TryGetValue(owner, out var shading) ? Leaves(owner, shading.Where(leaf => leaf != null).ToList()) : new List<Leaf>();
                foreach (var leaf in leaves)
                {
                    int sides = 0;
                    foreach (var position in Sides(leaf, solid))
                    {
                        Add(position, owner.name, true);
                        sides++;
                    }
                    if (sides < 2)
                        skipped?.Add($"{owner.name}: {2 - sides} of a leaf's sides in a collider however near the leaf");
                }
                if (free.TryGetValue(owner, out var rest))
                    parts.Add((owner, rest, leaves));
            }
            foreach (var (name, rest, leaves) in Objects(parts.Where(part => part.owner != null).Select(part => (part.owner.root, part.rest, part.owner.name, part.leaves)).ToList(), skipped))
            {
                var centre = rest.center;
                if (rest.size.y < FlatHeight)
                    centre.y = rest.max.y + FlatLift;
                if (leaves.Any(leaf => leaf.Holds(centre, SideGap)))
                {
                    skipped?.Add($"{name}: the centre of its other renderers is in a leaf that takes part in the bake; the leaf's sides have its probes");
                    continue;
                }
                Add(centre, name, false, rest);
            }
        }

        // Moving parts closer than this to each other (their boxes) are parts of one object.
        public const float PartGap = .3f;

        // The moving objects whose centres get a probe. A model's moving parts are one object: a car's windows, each a breakable
        // network object of its own (Level_Plan's Taz2109_Window/Taz2109_Glass_A..G), are one object of the car, its centre
        // the middle of them all. Each window's centre was a probe of its own, seven inside the cabin 0.5-0.8 m apart, and the
        // check put pairs round the car against their light through its body: a clump of 17 (another car's six windows, each
        // under its own door, 13). Parts are one object when they stand under one root of the scene, each within PartGap of
        // another, and together no more than MaxSize across, wherever the hierarchy files them; doors along a corridor stand
        // apart and stay objects of their own. The object is named by the part named first. Pure data: the root only groups.
        internal static List<(string name, Bounds rest, List<Leaf> leaves)> Objects(
            IReadOnlyList<(Transform root, Bounds rest, string name, List<Leaf> leaves)> parts, List<string> skipped = null) =>
            ObjectParts(parts, skipped).Select(group => (group.name, group.rest, group.members.SelectMany(member => parts[member].leaves).ToList())).ToList();

        // The same objects with the parts each is made of, by their index in parts.
        internal static List<(string name, Bounds rest, List<int> members)> ObjectParts(
            IReadOnlyList<(Transform root, Bounds rest, string name, List<Leaf> leaves)> parts, List<string> skipped = null)
        {
            var join = new DisjointSet(parts.Count);
            // Root by root, swept along x: only parts whose boxes come within PartGap along x are compared (a level's thousands
            // of moving parts are no pair by pair).
            foreach (var root in Enumerable.Range(0, parts.Count).GroupBy(i => parts[i].root))
            {
                var order = root.OrderBy(i => parts[i].rest.min.x).ToArray();
                for (int a = 0; a < order.Length; a++)
                {
                    var near = parts[order[a]].rest;
                    near.Expand(PartGap * 2f);
                    for (int b = a + 1; b < order.Length && parts[order[b]].rest.min.x <= near.max.x; b++)
                        if (near.Intersects(parts[order[b]].rest))
                            join.Union(order[a], order[b]);
                }
            }
            var objects = new List<(string name, Bounds rest, List<int> members)>();
            foreach (var group in Enumerable.Range(0, parts.Count).GroupBy(join.Find).OrderBy(group => group.Key))
            {
                var members = group.ToList();
                var rest = parts[members[0]].rest;
                foreach (int member in members)
                    rest.Encapsulate(parts[member].rest);
                if (members.Count > 1 && Mathf.Max(rest.size.x, rest.size.y, rest.size.z) <= MaxSize)
                {
                    string name = parts[members[0]].name;
                    skipped?.Add($"{name} and {members.Count - 1} more: moving parts of one object, one probe at their middle");
                    objects.Add((name, rest, members));
                    continue;
                }
                foreach (int member in members)
                    objects.Add((parts[member].name, parts[member].rest, new List<int> { member }));
            }
            return objects;
        }

        // Whether a renderer lit by the probes shades them in the bake: it contributes to the global illumination and casts
        // shadows (one that casts none blocks no light).
        internal static bool ShadesInTheBake(Renderer renderer) =>
            GameObjectUtility.AreStaticEditorFlagsSet(renderer.gameObject, StaticEditorFlags.ContributeGI)
            && renderer.shadowCastingMode != ShadowCastingMode.Off;

        // A leaf as it stands in the scene, the pose it is baked in: its box along its width (along), height (up) and
        // thickness (across), and the hinge it turns on, if it has one.
        internal struct Leaf
        {
            public Vector3 centre, along, up, across, hinge;
            public float width, height, thickness;
            public bool hinged;

            public bool Holds(Vector3 point, float margin)
            {
                var offset = point - centre;
                return Mathf.Abs(Vector3.Dot(offset, along)) <= width * .5f + margin && Mathf.Abs(Vector3.Dot(offset, up)) <= height * .5f + margin
                    && Mathf.Abs(Vector3.Dot(offset, across)) <= thickness * .5f + margin;
            }
        }

        // The leaves of a moving object among its renderers that take part in the bake: those that turn on one hinge (the
        // LODs of a leaf, its parts) as one leaf, those with none as one leaf about the biggest one's axes.
        internal static List<Leaf> Leaves(Transform owner, List<Renderer> renderers)
        {
            var groups = new List<(Transform frame, Vector3 hinge, bool hinged, List<Renderer> renderers)>();
            foreach (var renderer in renderers)
            {
                var hinge = HingeOf(renderer, owner);
                var frame = hinge ?? renderers.OrderByDescending(other => other.bounds.size.sqrMagnitude).First().transform;
                var at = hinge != null ? hinge.position : Vector3.zero;
                int index = groups.FindIndex(group => group.hinged == (hinge != null) && (!group.hinged || (group.hinge - at).sqrMagnitude < .05f * .05f));
                if (index < 0)
                    groups.Add((frame, at, hinge != null, new List<Renderer> { renderer }));
                else
                    groups[index].renderers.Add(renderer);
            }
            var leaves = new List<Leaf>();
            foreach (var group in groups)
            {
                var (along, up, across) = Axes(group.frame, group.renderers[0]);
                var origin = group.hinged ? group.hinge : group.frame.position;
                Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
                foreach (var corner in group.renderers.SelectMany(Corners))
                {
                    var offset = corner - origin;
                    var local = new Vector3(Vector3.Dot(offset, along), Vector3.Dot(offset, up), Vector3.Dot(offset, across));
                    min = Vector3.Min(min, local);
                    max = Vector3.Max(max, local);
                }
                var middle = (min + max) * .5f;
                leaves.Add(new Leaf
                {
                    centre = origin + along * middle.x + up * middle.y + across * middle.z,
                    along = along, up = up, across = across, hinge = group.hinge, hinged = group.hinged,
                    width = max.x - min.x, height = max.y - min.y, thickness = max.z - min.z,
                });
            }
            return leaves;
        }

        // The probes at a leaf's two sides, at the height of its middle: of a hinged leaf the middle of the quarter it sweeps
        // opening to that side (where its renderer's centre is while it opens), of one with no hinge off its middle across
        // it; at least SideGap off its face. A side in a collider is pulled in towards the leaf, and left out if it stays in one.
        internal static IEnumerable<Vector3> Sides(Leaf leaf, System.Func<Vector3, bool> solid)
        {
            var start = leaf.centre;
            float off = Mathf.Max(Mathf.Min(leaf.width * .5f, MaxSide), leaf.thickness * .5f + SideGap);
            if (leaf.hinged)
            {
                float fromHinge = Vector3.Dot(leaf.centre - leaf.hinge, leaf.along);
                start += leaf.along * (Mathf.Sign(fromHinge) * SweepMiddle * leaf.width - fromHinge);
                off = Mathf.Max(SweepMiddle * leaf.width, leaf.thickness * .5f + SideGap);
            }
            float least = leaf.thickness * .5f + SideGap;
            foreach (float side in new[] { -1f, 1f })
                for (float distance = off; distance >= least - 1e-4f; distance -= SideStep)
                {
                    var position = start + leaf.across * (side * Mathf.Max(distance, least));
                    if (solid != null && solid(position))
                        continue;
                    yield return position;
                    break;
                }
        }

        // The transform a leaf turns on: the first of the renderer's and its parents' up to the object that stands at an edge
        // of the renderer's box along its width, by the box's plane. None: the leaf slides, or turns about its middle.
        private static Transform HingeOf(Renderer renderer, Transform owner)
        {
            for (var current = renderer.transform; current != null; current = current.parent)
            {
                var (along, _, across) = Axes(current, renderer);
                float lo = float.PositiveInfinity, hi = float.NegativeInfinity, near = float.PositiveInfinity, far = float.NegativeInfinity;
                foreach (var corner in Corners(renderer))
                {
                    var offset = corner - current.position;
                    lo = Mathf.Min(lo, Vector3.Dot(offset, along));
                    hi = Mathf.Max(hi, Vector3.Dot(offset, along));
                    near = Mathf.Min(near, Vector3.Dot(offset, across));
                    far = Mathf.Max(far, Vector3.Dot(offset, across));
                }
                float width = hi - lo;
                bool atEdge = Mathf.Abs(lo) <= HingeEdge * width || Mathf.Abs(hi) <= HingeEdge * width;
                if (width > 0f && atEdge && near <= HingePlane && far >= -HingePlane)
                    return current;
                if (current == owner)
                    break;
            }
            return null;
        }

        // A frame's axes for a renderer: across its thinnest side, up the one nearest the world's up of the other two, along
        // the last.
        private static (Vector3 along, Vector3 up, Vector3 across) Axes(Transform frame, Renderer renderer)
        {
            var axes = new[] { frame.right, frame.up, frame.forward };
            var extents = new float[3];
            foreach (var corner in Corners(renderer))
                for (int axis = 0; axis < 3; axis++)
                    extents[axis] = Mathf.Max(extents[axis], Mathf.Abs(Vector3.Dot(corner - renderer.bounds.center, axes[axis])));
            int thin = extents[0] <= extents[1] && extents[0] <= extents[2] ? 0 : extents[1] <= extents[2] ? 1 : 2;
            int a = (thin + 1) % 3, b = (thin + 2) % 3;
            int vertical = Mathf.Abs(Vector3.Dot(axes[a], Vector3.up)) >= Mathf.Abs(Vector3.Dot(axes[b], Vector3.up)) ? a : b;
            int width = vertical == a ? b : a;
            var up = axes[vertical];
            if (Vector3.Dot(up, Vector3.up) < 0f)
                up = -up;
            return (axes[width], up, axes[thin]);
        }

        // The corners of a renderer's own box in the world: its mesh's box turned with it, or the world box for a renderer
        // without a mesh filter.
        private static IEnumerable<Vector3> Corners(Renderer renderer)
        {
            var mesh = renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            var local = mesh != null ? mesh.bounds : renderer.bounds;
            var matrix = mesh != null ? renderer.transform.localToWorldMatrix : Matrix4x4.identity;
            for (int i = 0; i < 8; i++)
            {
                var sign = new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
                yield return matrix.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, sign));
            }
        }

        // The probe of a moving object as a result's candidate: kept whatever the checks and the optimisation say.
        public static ProbeCandidate Candidate(ProbeMovingCentre centre, string zone) => new ProbeCandidate
        {
            position = centre.position, found = centre.position, zone = zone, purpose = ProbeCandidatePurpose.MovingCentre,
            status = ProbeCandidateStatus.Accepted, reason = centre.side
                ? $"A side of a leaf of {centre.name}, a moving object lit by the probes: the leaf takes part in the bake and shades a probe inside it"
                : CentreReason + $"{centre.name}, a moving object lit by the probes",
        };

        // Whether a centre's probe is the light of an object's point: the point is in the box of the centre's own renderers.
        // A point near the centre is not enough: another object behind a thin wall is near it too.
        public static bool Serves(ProbeMovingCentre centre, Vector3 point)
        {
            if (centre.side)
                return false;
            var box = centre.box;
            box.Expand(ServedMargin * 2f);
            return box.Contains(point);
        }

        public const float ServedMargin = .05f;

        private const string CentreReason = "The centre of ";

        // Whether a draft's probe is a moving object's centre (not a side of a leaf): it stands in the object's model on purpose.
        // One moved by hand no longer does: where it stands now is checked as any probe's place.
        public static bool IsCentre(ProbeDraftEntry probe) => probe.purpose == ProbeCandidatePurpose.MovingCentre
            && probe.origin == ProbeDraftOrigin.Generated
            && probe.reason != null && probe.reason.StartsWith(CentreReason, System.StringComparison.Ordinal);
    }
}
