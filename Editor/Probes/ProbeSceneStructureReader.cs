// ProbeSceneStructureReader.cs — a scene's hierarchy read into the plain nodes ProbeSceneStructure works on: each active
// object down to the first one that holds a renderer or a LOD group (a model: what lies under it is counted into it), with
// the boxes of its enabled mesh renderers by shape and what the project's rules already call it. Main thread; one pass over
// the scene, nothing in it changed. Left out as the scene's capture leaves them: probe tooling, the hand-placed probes' root,
// an Exclude area's objects.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed class ProbeSceneStructureRead
    {
        public List<ProbeStructureNode> Nodes = new List<ProbeStructureNode>();
        // The object of each node, by the node's index.
        public List<Transform> Objects = new List<Transform>();
        // Which children each node's object had when they were read, as a key of their instance IDs in order; 0 where they
        // were not read (a model, open ground).
        public List<int> ChildKeys = new List<int>();
        // Where each node's object stood when it was read, as its local-to-world matrix.
        public List<Matrix4x4> Placements = new List<Matrix4x4>();
        // The scene read and how many roots it had then; -1 before a read.
        public Scene Scene;
        public int RootCount = -1;

        // Whether the objects read still stand as they were read: none deleted, switched off, moved (in place or under another
        // parent) or renamed, and none added to the scene's roots or to an object whose children were read, nor taken from it
        // (a stepped read lets the user edit the scene between two steps). On the main thread.
        public bool StillAsRead()
        {
            if (RootCount >= 0 && (!Scene.IsValid() || !Scene.isLoaded || Scene.rootCount != RootCount))
                return false;
            for (int i = 0; i < Objects.Count; i++)
            {
                if (!StandsAsRead(i))
                    return false;
            }
            return true;
        }

        // A node's object as it was read: there, switched on, under the same parent, named, placed, with the same children.
        bool StandsAsRead(int i)
        {
            var transform = Objects[i];
            if (transform == null || !transform.gameObject.activeSelf || transform.name != Nodes[i].name)
                return false;
            int parent = Nodes[i].parent;
            if (transform.parent != (parent < 0 ? null : Objects[parent]) || transform.localToWorldMatrix != Placements[i])
                return false;
            return ChildKeys[i] == 0 || ChildKey(transform) == ChildKeys[i];
        }

        // An object's children by their instance IDs in order (never 0 for one that was read: 0 marks a node not read).
        internal static int ChildKey(Transform parent)
        {
            unchecked
            {
                int key = 17 + parent.childCount;
                for (int i = 0; i < parent.childCount; i++)
                    key = key * 31 + parent.GetChild(i).GetInstanceID();
                return key == 0 ? 1 : key;
            }
        }
    }

    // A scene's hierarchy read into nodes an object a step: from a job's sliced stage (Steps), the editor drawing between the
    // steps, or all at once (ProbeSceneStructureReader.Read). An object destroyed between two steps is passed over.
    internal sealed class ProbeSceneStructureReading
    {
        readonly Scene scene;
        readonly ProbeSceneRules rules;
        readonly ProbeStructureSettings settings;
        readonly List<MeshRenderer> renderers = new List<MeshRenderer>();
        readonly List<Material> materials = new List<Material>();
        readonly List<Collider> colliders = new List<Collider>();
        readonly List<MonoBehaviour> behaviours = new List<MonoBehaviour>();
        // Whether each object under the model in hand is ignored, itself or under an ignored one: asked once an object.
        readonly Dictionary<Transform, bool> within = new Dictionary<Transform, bool>();
        readonly List<Transform> path = new List<Transform>();
        // Every object read: one moved under a part not read yet while the read went on is read once.
        readonly HashSet<Transform> read = new HashSet<Transform>();
        Transform reference;

        public ProbeSceneStructureRead Result { get; } = new ProbeSceneStructureRead();

        public ProbeSceneStructureReading(Scene scene, ProbeSceneRules rules, ProbeStructureSettings settings = null)
        {
            this.scene = scene;
            this.rules = rules;
            this.settings = settings ?? new ProbeStructureSettings();
        }

        // One object read a step, a model's or open ground's parts a few hundred a step; the progress is the share of the
        // scene's roots done.
        public IEnumerator<float> Steps()
        {
            if (!scene.IsValid() || !scene.isLoaded)
                yield break;
            reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var roots = scene.GetRootGameObjects();
            Result.Scene = scene;
            Result.RootCount = roots.Length;
            for (int index = 0; index < roots.Length; index++)
            {
                var root = roots[index];
                if (root == null || !root.activeSelf || root.transform == reference)
                    continue;
                float done = index / (float)roots.Length;
                var rootTransform = root.transform;
                int rootNode = Add(rootTransform, -1);
                yield return done;
                while (ReadsLeaf())
                    yield return done;
                // Destroyed during the step: the other roots are read on.
                if (rootTransform == null || rootNode < 0 || Leaf(Result.Nodes[rootNode]))
                    continue;
                using (var below = Below(rootTransform, rootNode))
                {
                    while (below.MoveNext())
                        yield return done;
                }
            }
        }

        // What lies under a root's node, an object a step.
        IEnumerator<float> Below(Transform root, int rootNode)
        {
            // Each level of the walk: an object's node, its children as they stood when it was reached (a child deleted between
            // two steps shifts no sibling out of the walk) and the next of them to read.
            var stack = new Stack<(int node, Transform[] children, int next)>();
            stack.Push((rootNode, Children(rootNode, root), 0));
            while (stack.Count > 0)
            {
                var (node, children, next) = stack.Pop();
                if (next >= children.Length)
                    continue;
                stack.Push((node, children, next + 1));
                var child = children[next];
                // Destroyed between two steps: what lies under it is gone with it.
                if (child == null || !child.gameObject.activeSelf)
                    continue;
                int childNode = Add(child, node);
                if (childNode >= 0 && !Leaf(Result.Nodes[childNode]))
                    stack.Push((childNode, Children(childNode, child), 0));
                yield return 0f;
                while (ReadsLeaf())
                    yield return 0f;
            }
        }

        // A node's children as they stand now, their count kept for StillAsRead.
        Transform[] Children(int node, Transform parent)
        {
            var children = new Transform[parent.childCount];
            Result.ChildKeys[node] = ProbeSceneStructureRead.ChildKey(parent);
            for (int i = 0; i < children.Length; i++)
                children[i] = parent.GetChild(i);
            return children;
        }

        // Nothing under it is read: a model's parts are counted into it, and open ground is the open space's.
        static bool Leaf(ProbeStructureNode node) => node.model || node.openGround;

        // The object's node; -1 for one that is not read, with what lies under it.
        int Add(Transform transform, int parent)
        {
            if (!read.Add(transform) || Ignored(transform))
                return -1;
            var node = new ProbeStructureNode { name = transform.name, parent = parent };
            node.room = rules.IsZone(transform);
            node.shellContainer = rules.Areas != null && rules.Areas.ShellObjects.Contains(transform);
            node.openGround = !node.room && rules.IsOpenGround(transform);
            // A mesh switched off is not drawn and not baked: its object is a folder like any other, read through.
            node.model = (transform.TryGetComponent<MeshRenderer>(out var own) && own.enabled) || transform.TryGetComponent<LODGroup>(out _);
            // A folder's own colliders (its children are nodes of their own); a model's or open ground's with those under it
            // (nothing under them is read) and its renderers, the first of them now and the rest in the steps after this one.
            node.colliders = 0;
            if (Leaf(node))
                BeginLeaf(node, transform);
            else
                AddOwnColliders(node, transform);
            Result.Nodes.Add(node);
            Result.Objects.Add(transform);
            Result.ChildKeys.Add(0);
            Result.Placements.Add(transform.localToWorldMatrix);
            return Result.Nodes.Count - 1;
        }

        void AddOwnColliders(ProbeStructureNode node, Transform transform)
        {
            transform.GetComponents(colliders);
            foreach (var collider in colliders)
                AddCollider(node, collider, null);
        }

        // The colliders and renderers a step reads of a model or of open ground: a street's container holds thousands of each,
        // and read in one step it held the editor.
        const int LeafStep = 256;

        // And the longest a step reads them for (seconds; a test sets it). A part read for the first time since the scene was
        // opened may have its mesh, its materials and its collider's shape brought in by Unity, from a disk not read lately:
        // on Level_Plan the scene's first read had 14 steps of 20 to 45 ms, each an object with what it holds, where the
        // same read made again had none over 5.
        internal double LeafSeconds = 0.004;

        // The model or open ground whose parts are being read (null: none), its object, and the next of its colliders and
        // renderers (listed when it was reached) to read.
        ProbeStructureNode leaf;
        Transform leafRoot;
        int nextCollider, nextRenderer;

        void BeginLeaf(ProbeStructureNode node, Transform transform)
        {
            within.Clear();
            UiJob.Doing("listing the colliders and renderers of a model or of open ground");
            transform.GetComponentsInChildren(false, colliders);
            transform.GetComponentsInChildren(false, renderers);
            leaf = node;
            leafRoot = transform;
            nextCollider = nextRenderer = 0;
            UiJob.Doing("the first colliders and renderers of a model or of open ground");
            ReadLeaf();
        }

        // Whether a model or open ground had parts left to read, and read the next of them: a step of its own each time.
        bool ReadsLeaf()
        {
            if (leaf == null)
                return false;
            UiJob.Doing("the colliders and renderers of a model or of open ground");
            ReadLeaf();
            return true;
        }

        // The next colliders and renderers of the model in hand, a step's worth; the model destroyed ends its reading.
        void ReadLeaf()
        {
            if (leafRoot != null && ReadParts())
                return;
            leaf = null;
            leafRoot = null;
        }

        // Up to LeafStep parts, for LeafSeconds at most; a part destroyed between two steps is passed over. Whether parts are
        // left for the next step.
        bool ReadParts()
        {
            int left = LeafStep;
            long until = Stopwatch.GetTimestamp() + (long)(LeafSeconds * Stopwatch.Frequency);
            while (left > 0 && nextCollider < colliders.Count)
            {
                var collider = colliders[nextCollider++];
                if (collider != null)
                    AddCollider(leaf, collider, leafRoot);
                left = Left(left, until);
            }
            while (left > 0 && nextRenderer < renderers.Count)
            {
                var renderer = renderers[nextRenderer++];
                if (renderer != null)
                    AddRenderer(leaf, renderer, leafRoot);
                left = Left(left, until);
            }
            return nextCollider < colliders.Count || nextRenderer < renderers.Count;
        }

        // The parts a step may still read after one more: none past the step's time, so the part just read is its last and
        // at least one is read a step, however slow.
        static int Left(int left, long until) => Stopwatch.GetTimestamp() >= until ? 0 : left - 1;

        // model: the model the collider lies under (null for a folder's own collider, which no part of a model hides).
        void AddCollider(ProbeStructureNode node, Collider collider, Transform model)
        {
            if (!ProbeColliderCapture.StopsPlayer(collider, reference, rules.playerLayer) || model != null && IgnoredWithin(collider.transform, model))
                return;
            node.colliders++;
            // Where it stands: a room whose collision is filed in a folder beside it finds it by its box.
            if (node.hasColliderBounds)
                node.colliderBounds.Encapsulate(collider.bounds);
            else
                node.colliderBounds = collider.bounds;
            node.hasColliderBounds = true;
            node.colliderBoxes.Add(collider.bounds);
        }

        void AddRenderer(ProbeStructureNode node, MeshRenderer renderer, Transform root)
        {
            if (!renderer.enabled || IgnoredWithin(renderer.transform, root))
                return;
            if (node.openGround)
            {
                // Ground contributes its extent, not the shell/floor counts that identify a room.
                if (node.hasBounds) node.bounds.Encapsulate(renderer.bounds);
                else { node.bounds = renderer.bounds; node.hasBounds = true; }
            }
            else
            {
                var bounds = renderer.bounds;
                bool baked = GameObjectUtility.AreStaticEditorFlagsSet(renderer.gameObject, StaticEditorFlags.ContributeGI);
                // The materials are asked for only where the answer counts.
                ProbeSceneStructure.AddRenderer(node, bounds, baked, settings, baked && ProbeSceneStructure.ShellSized(bounds) && Opaque(renderer));
            }
        }

        // Whether a submesh is drawn with no glass, as ProbeSceneCapture reads the calculation's geometry: a submesh past the
        // renderer's materials is none.
        bool Opaque(MeshRenderer renderer)
        {
            if (!renderer.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null)
                return false;
            renderer.GetSharedMaterials(materials);
            for (int submesh = 0; submesh < filter.sharedMesh.subMeshCount; submesh++)
            {
                if (!rules.IsGlass(submesh < materials.Count ? materials[submesh] : null))
                    return true;
            }
            return false;
        }

        // Whether an object under a model is ignored, itself or under an ignored one, up to the model. A model's renderers
        // share their parents, so each object is asked once. A loop up the parents, not a call per level: a deep hierarchy
        // must not run out of stack.
        bool IgnoredWithin(Transform child, Transform root)
        {
            path.Clear();
            bool ignored = false;
            for (var at = child; at != null && at != root; at = at.parent)
            {
                if (within.TryGetValue(at, out bool known))
                {
                    ignored = known;
                    break;
                }
                path.Add(at);
            }
            // Down from the topmost object not yet asked: an object is ignored when the one over it is, or by itself.
            for (int i = path.Count - 1; i >= 0; i--)
            {
                ignored = ignored || Ignored(path[i]);
                within[path[i]] = ignored;
            }
            return ignored;
        }

        // The object's own part of ProbeSceneRules.IsIgnored: what is over it was asked on the way down.
        bool Ignored(Transform transform)
        {
            if (rules.Areas != null && rules.Areas.Excluded.Contains(transform))
                return true;
            if (rules.ignoredNamespaces == null || rules.ignoredNamespaces.Count == 0)
                return false;
            transform.GetComponents(behaviours);
            foreach (var behaviour in behaviours)
            {
                // Missing scripts come back as null.
                if (behaviour != null && rules.IgnoresNamespace(behaviour.GetType().Namespace))
                    return true;
            }
            return false;
        }
    }

    internal static class ProbeSceneStructureReader
    {
        // The whole scene in one call (tests, a synchronous caller): ProbeSceneStructureReading's steps run to their end.
        public static ProbeSceneStructureRead Read(Scene scene, ProbeSceneRules rules, ProbeStructureSettings settings = null)
        {
            var reading = new ProbeSceneStructureReading(scene, rules, settings);
            RunToEnd(reading.Steps());
            return reading.Result;
        }

        // Steps run in this call, one after another: the synchronous form of a reading made for a job's sliced stage.
        internal static void RunToEnd(IEnumerator<float> steps)
        {
            using (steps)
            {
                while (steps.MoveNext())
                {
                    // Each step does its own part; nothing waits between them.
                }
            }
        }

        // Where a player stands under a roof in a box (ProbeStructureSettings.MinPlayerShare), read through the physics of the
        // scene's colliders that stop the player (ProbeColliderCapture.StopsPlayer: the hand-placed probes and an Exclude area's
        // objects left out): the share of the box's columns, at most PlayerColumns of them, where a ray down meets a floor that a
        // player's capsule stands on, with a collider over the head within RoofReach. 0 in a box narrower than the player. Main thread:
        // a few hundred physics queries a box, asked only for the found rooms.
        public static Func<Bounds, float> PlayerSpace(Scene scene, ProbeSceneRules rules, ProbeStructureSettings settings = null)
        {
            settings = settings ?? new ProbeStructureSettings();
            var excluded = ProbeSceneCapture.ReferenceRoot(scene, rules);
            int layer = rules.playerLayer;
            int mask = 0;
            for (int other = 0; other < 32; other++)
            {
                if (!Physics.GetIgnoreLayerCollision(layer, other))
                    mask |= 1 << other;
            }
            var overlaps = new Collider[32];
            Physics.SyncTransforms();
            // The scene's own physics world: a scene with local physics is not the default one (Codex, PR 881).
            var physics = scene.GetPhysicsScene();
            bool Stops(Collider collider) => collider.gameObject.scene == scene && ProbeColliderCapture.StopsPlayer(collider, excluded, layer)
                && (rules.Areas == null || !rules.Areas.IsExcluded(collider.transform));

            // The first collider that stops the player along a ray, past those that do not.
            bool Cast(Vector3 origin, Vector3 direction, float reach, out RaycastHit stop)
            {
                for (int step = 0; step < MaxPasses && reach > 0f; step++)
                {
                    if (!physics.Raycast(origin, direction, out stop, reach, mask, QueryTriggerInteraction.Ignore))
                        return false;
                    if (Stops(stop.collider))
                        return true;
                    float passed = stop.distance + RayStep;
                    origin += direction * passed;
                    reach -= passed;
                }
                stop = default;
                return false;
            }

            bool Stands(RaycastHit floor)
            {
                // On a slope the capsule's foot is lifted by what the floor climbs under its radius.
                float slope = Mathf.Sqrt(Mathf.Max(0f, 1f - floor.normal.y * floor.normal.y)) / floor.normal.y;
                float foot = FootGap + settings.PlayerRadius * (1f + slope);
                var low = floor.point + Vector3.up * foot;
                var high = floor.point + Vector3.up * Mathf.Max(foot, settings.MinRoomHeight - settings.PlayerRadius);
                int count = physics.OverlapCapsule(low, high, settings.PlayerRadius, overlaps, mask, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    if (Stops(overlaps[i]))
                        return false;
                }
                return Cast(floor.point + Vector3.up * settings.MinRoomHeight, Vector3.up, settings.RoofReach, out _);
            }

            // A box read once: the analysis runs again over the same nodes when the found rooms are taken.
            var known = new Dictionary<Bounds, float>();
            return box =>
            {
                if (known.TryGetValue(box, out float share))
                    return share;
                return known[box] = Share(box);
            };

            float Share(Bounds box)
            {
                float inset = settings.PlayerRadius;
                float sizeX = box.size.x - 2f * inset, sizeZ = box.size.z - 2f * inset;
                // Narrower than the player (a facade's shell): nobody stands in it, which is an answer and no box left unread.
                if (sizeX <= 0f || sizeZ <= 0f)
                    return 0f;
                float step = Mathf.Max(settings.PlayerColumnStep, Mathf.Sqrt(sizeX * sizeZ / settings.PlayerColumns));
                int countX = Mathf.Max(1, Mathf.FloorToInt(sizeX / step) + 1), countZ = Mathf.Max(1, Mathf.FloorToInt(sizeZ / step) + 1);
                float startX = box.center.x - (countX - 1) * step * .5f, startZ = box.center.z - (countZ - 1) * step * .5f;
                int roofed = 0;
                for (int x = 0; x < countX; x++)
                {
                    for (int z = 0; z < countZ; z++)
                    {
                        var origin = new Vector3(startX + x * step, box.max.y + RayStep, startZ + z * step);
                        float bottom = box.min.y - RayStep;
                        // Down through the column, floor after floor: a storey's floor under the roof over it.
                        for (int floor = 0; floor < MaxPasses && origin.y > bottom; floor++)
                        {
                            if (!Cast(origin, Vector3.down, origin.y - bottom, out var hit))
                                break;
                            origin.y = hit.point.y - RayStep;
                            if (hit.normal.y >= FloorNormal && Stands(hit))
                            {
                                roofed++;
                                break;
                            }
                        }
                    }
                }
                return roofed / (float)(countX * countZ);
            }
        }

        // Passes of AnalyseSteps at most: the second asks for no box the first did not (see there); a third is a guard.
        private const int MaxAnalysePasses = 3;

        // The analysis with the player's space (PlayerSpace: physics, the main thread only) read between its passes. A pass is
        // pure: on a worker with onWorker (a job's sliced step waits for it a frame at a time), else in this call. A box the
        // physics has not answered yet is answered NaN (no verdict) and listed; the listed boxes are read on the main thread a box
        // a step, then the pass runs again with their answers. The share is asked only in a pass's last judgement (the found
        // rooms no player stands in), after every decision it could change, so the second pass asks for the same boxes and is
        // the analysis Analyse would give with playerShare itself. take gets the report on the main thread.
        public static IEnumerator<float> AnalyseSteps(IReadOnlyList<ProbeStructureNode> nodes, ProbeStructureSettings settings,
            Func<Bounds, float> playerShare, bool onWorker, Action<ProbeStructureReport> take)
        {
            var answered = new Dictionary<Bounds, float>();
            ProbeStructureReport report = null;
            for (int pass = 1; pass <= MaxAnalysePasses; pass++)
            {
                List<Bounds> asked = null;
                // Disposed with this iterator (a job's Cancel): the pass's wait then cancels its worker and leaves it behind.
                using (var analysis = AnalysisPass(nodes, settings, playerShare == null ? null : answered, onWorker, (analysed, missing) =>
                {
                    report = analysed;
                    asked = missing;
                }))
                {
                    while (analysis.MoveNext())
                        yield return .5f * analysis.Current;
                }
                if (asked.Count == 0)
                    break;
                for (int i = 0; i < asked.Count; i++)
                {
                    UiJob.Doing("the player's space of a found room's box, through the physics");
                    if (!answered.ContainsKey(asked[i]))
                        answered[asked[i]] = playerShare(asked[i]);
                    yield return .5f + .5f * (i + 1) / asked.Count;
                }
            }
            take(report);
        }

        // One pure pass of the analysis over the shares answered so far (null: the player's space is not read); take gets the
        // report and the boxes it asked for that were not answered.
        private static IEnumerator<float> AnalysisPass(IReadOnlyList<ProbeStructureNode> nodes, ProbeStructureSettings settings,
            Dictionary<Bounds, float> answered, bool onWorker, Action<ProbeStructureReport, List<Bounds>> take)
        {
            // The pass's own copy and list: a worker left behind by a cancel writes to nothing the main thread reads.
            var known = answered == null ? null : new Dictionary<Bounds, float>(answered);
            var asked = new List<Bounds>();
            Func<Bounds, float> share = null;
            if (known != null)
                share = box =>
                {
                    if (known.TryGetValue(box, out float value))
                        return value;
                    asked.Add(box);
                    return float.NaN;
                };
            if (!onWorker)
            {
                take(ProbeSceneStructure.Analyse(nodes, settings, share), asked);
                yield break;
            }
            using (var wait = UiJob.Wait("Analysing the structure", token => ProbeSceneStructure.Analyse(nodes, settings, share),
                analysed => take(analysed, asked), .5f))
            {
                while (wait.MoveNext())
                    yield return wait.Current;
            }
        }

        // A floor faces up at least this much (45°); a ray steps this far past what it met; the capsule's foot stands this far
        // over the floor; a column is passed through at most this many times.
        private const float FloorNormal = .7f, RayStep = .02f, FootGap = .05f;
        private const int MaxPasses = 16;

        // The analysis's settings with what the project's rules and the scene's areas give it: the names of the shell's
        // containers (the rules' and those a Rooms area already read from the structure) and the calculation's volume.
        public static ProbeStructureSettings SettingsFor(ProbeSceneRules rules)
        {
            var settings = new ProbeStructureSettings();
            if (rules.architectureContainers != null)
                settings.ShellContainers.AddRange(rules.architectureContainers);
            if (rules.Areas != null)
            {
                // Inferred shell objects are carried on their individual nodes.
                settings.VolumeEnabled = rules.Areas.HasVolume;
                settings.Volume.AddRange(rules.Areas.VolumeBoxes);
            }
            return settings;
        }
    }
}
