// ProbeSceneStructureReader.cs — a scene's hierarchy read into the plain nodes ProbeSceneStructure works on: each active
// object down to the first one that holds a renderer or a LOD group (a model: what lies under it is counted into it), with
// the boxes of its enabled mesh renderers by shape and what the project's rules already call it. Main thread; one pass over
// the scene, nothing in it changed. Left out as the scene's capture leaves them: probe tooling, the hand-placed probes' root,
// an Exclude area's objects.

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
