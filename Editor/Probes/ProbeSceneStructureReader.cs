// ProbeSceneStructureReader.cs — a scene's hierarchy read into the plain nodes ProbeSceneStructure works on: each active
// object down to the first one that holds a renderer or a LOD group (a model: what lies under it is counted into it), with
// the boxes of its enabled mesh renderers by shape and what the project's rules already call it. Main thread; one pass over
// the scene, nothing in it changed. Left out as the scene's capture leaves them: probe tooling, the hand-placed probes' root,
// an Exclude area's objects.

using System;
using System.Collections.Generic;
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
    }

    internal static class ProbeSceneStructureReader
    {
        public static ProbeSceneStructureRead Read(Scene scene, ProbeSceneRules rules, ProbeStructureSettings settings = null)
        {
            settings = settings ?? new ProbeStructureSettings();
            var read = new ProbeSceneStructureRead();
            if (!scene.IsValid() || !scene.isLoaded)
                return read;
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var renderers = new List<MeshRenderer>();
            var colliders = new List<Collider>();
            var behaviours = new List<MonoBehaviour>();
            // Whether each object under the model in hand is ignored, itself or under an ignored one: asked once an object.
            var within = new Dictionary<Transform, bool>();
            var path = new List<Transform>();
            // Each level of the walk: an object's node and the next of its children to read.
            var stack = new Stack<(Transform parent, int node, int next)>();
            foreach (var root in scene.GetRootGameObjects())
            {
                if (!root.activeSelf || root.transform == reference)
                    continue;
                int rootNode = Add(root.transform, -1);
                if (rootNode < 0 || Leaf(read.Nodes[rootNode]))
                    continue;
                stack.Push((root.transform, rootNode, 0));
                while (stack.Count > 0)
                {
                    var (parent, node, next) = stack.Pop();
                    if (next >= parent.childCount)
                        continue;
                    stack.Push((parent, node, next + 1));
                    var child = parent.GetChild(next);
                    if (!child.gameObject.activeSelf)
                        continue;
                    int childNode = Add(child, node);
                    if (childNode >= 0 && !Leaf(read.Nodes[childNode]))
                        stack.Push((child, childNode, 0));
                }
            }
            return read;

            // Nothing under it is read: a model's parts are counted into it, and open ground is the open space's.
            bool Leaf(ProbeStructureNode node) => node.model || node.openGround;

            // The object's node; -1 for one that is not read, with what lies under it.
            int Add(Transform transform, int parent)
            {
                if (Ignored(transform))
                    return -1;
                var node = new ProbeStructureNode { name = transform.name, parent = parent };
                node.room = rules.IsZone(transform);
                node.shellContainer = rules.Areas != null && rules.Areas.ShellObjects.Contains(transform);
                node.openGround = !node.room && rules.IsOpenGround(transform);
                // A mesh switched off is not drawn and not baked: its object is a folder like any other, read through.
                node.model = (transform.TryGetComponent<MeshRenderer>(out var own) && own.enabled) || transform.TryGetComponent<LODGroup>(out _);
                // A model's or open ground's colliders with those under it (nothing under them is read); a folder's own (its
                // children are nodes of their own).
                if (Leaf(node))
                {
                    within.Clear();
                    transform.GetComponentsInChildren(false, colliders);
                }
                else
                    transform.GetComponents(colliders);
                node.colliders = 0;
                foreach (var collider in colliders)
                {
                    if (!ProbeColliderCapture.StopsPlayer(collider, reference, rules.playerLayer) || Leaf(node) && IgnoredWithin(collider.transform, transform))
                        continue;
                    node.colliders++;
                    // Where it stands: a room whose collision is filed in a folder beside it finds it by its box.
                    if (node.hasColliderBounds)
                        node.colliderBounds.Encapsulate(collider.bounds);
                    else
                        node.colliderBounds = collider.bounds;
                    node.hasColliderBounds = true;
                    node.colliderBoxes.Add(collider.bounds);
                }
                if (node.model || node.openGround)
                {
                    within.Clear();
                    transform.GetComponentsInChildren(false, renderers);
                    foreach (var renderer in renderers)
                    {
                        if (!renderer.enabled || IgnoredWithin(renderer.transform, transform))
                            continue;
                        if (node.openGround)
                        {
                            // Ground contributes its extent, not the shell/floor counts that identify a room.
                            if (node.hasBounds) node.bounds.Encapsulate(renderer.bounds);
                            else { node.bounds = renderer.bounds; node.hasBounds = true; }
                        }
                        else
                            ProbeSceneStructure.AddRenderer(node, renderer.bounds,
                                GameObjectUtility.AreStaticEditorFlagsSet(renderer.gameObject, StaticEditorFlags.ContributeGI), settings);
                    }
                }
                read.Nodes.Add(node);
                read.Objects.Add(transform);
                return read.Nodes.Count - 1;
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

        // Where a player stands under a roof in a box (ProbeStructureSettings.MinPlayerShare), read through the physics of the
        // scene's colliders that stop the player (ProbeColliderCapture.StopsPlayer: the hand-placed probes and an Exclude area's
        // objects left out): the share of the box's columns, at most PlayerColumns of them, where a ray down meets a floor that a
        // player's capsule stands on, with a collider over the head within RoofReach. NaN when the box has no column. Main thread:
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
                if (sizeX <= 0f || sizeZ <= 0f)
                    return float.NaN;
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
