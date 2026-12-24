// SceneReferrers.cs — which components of the open scenes refer to objects about to go (the parts of a split once its file is
// written), read a few objects a step while the editor draws: each component is asked for its references, and in a level of
// a hundred thousand objects that is seconds in one step.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The components of the loaded scenes that refer to some objects (<see cref="Read"/>). True for the step the reading ends
    /// in: the owner changes them in that step. Main thread.
    /// </summary>
    internal sealed class SceneReferrers
    {
        // How often the scenes are gone through again after a change that names no object (an Undo, a scene reopened); past
        // that the owner asks every component itself, in its own step.
        const int Looks = 3;

        readonly HashSet<Object> asked;
        readonly HashSet<Component> found;

        SceneReferrers(HashSet<Object> asked, HashSet<Component> found)
        {
            this.asked = asked;
            this.found = found;
        }

        /// <summary>
        /// Asks every component of the loaded scenes, an object a step, whether it refers to one of <paramref name="objects"/>,
        /// and in the last step again those of the objects changed meanwhile. <paramref name="done"/> hears the answer in that
        /// step; it is not called when there is nothing to ask for, or when the scenes would not stand still.
        /// </summary>
        internal static IEnumerator<float> Read(IEnumerable<Object> objects, Action<SceneReferrers> done)
        {
            var asked = new HashSet<Object>(objects);
            if (asked.Count == 0) yield break;
            using var reading = new Reading(asked);
            for (int look = 0; look < Looks; look++)
            {
                // What the steps before this one changed is told to the reading in the next frame, before it begins.
                UiJob.RestOfFrame();
                yield return 0f;
                reading.Begin();
                while (reading.Next()) yield return reading.Progress;
                if (!reading.Over()) continue;
                done(new SceneReferrers(asked, reading.Found));
                yield break;
            }
        }

        /// <summary>The components to turn away from <paramref name="gone"/>; null when one of these objects was not asked for: then every component is to be asked.</summary>
        internal IReadOnlyCollection<Component> Of(IEnumerable<Object> gone) => gone.All(asked.Contains) ? found : null;

        /// <summary>The components of an object the owner changed in the step itself, asked with the others from here on.</summary>
        internal void Add(GameObject changed)
        {
            foreach (var component in changed.GetComponents<Component>())
                if (component != null) found.Add(component);
        }

        /// <summary>
        /// Told without reading the component's properties, for the kinds a scene has most of: a mesh filter and a collider
        /// refer to assets alone, a mesh renderer to two objects of the scene.
        /// </summary>
        internal static bool RefersToNone(Component component, ICollection<Object> objects)
        {
            bool Among(Object to) => to != null && objects.Contains(to);
            return component is MeshFilter || component is Collider
                || (component is MeshRenderer renderer && !Among(renderer.probeAnchor) && !Among(renderer.lightProbeProxyVolumeOverride));
        }

        // The scenes gone through object by object, told of what changes in them meanwhile.
        sealed class Reading : IDisposable
        {
            readonly HashSet<Object> asked;
            // The objects still to be asked: true for one asked with what stands under it.
            readonly Stack<(Transform at, bool below)> pending = new Stack<(Transform at, bool below)>();
            readonly List<Component> components = new List<Component>();
            // The objects changed since the reading began, by ID: true for one made or remade with what stands under it.
            readonly Dictionary<int, bool> changed = new Dictionary<int, bool>();
            bool anything, changedTaken;
            int seen;

            internal HashSet<Component> Found { get; } = new HashSet<Component>();

            internal float Progress => seen / (float)(seen + pending.Count + 1);

            internal Reading(HashSet<Object> asked)
            {
                this.asked = asked;
                Listen(this, true);
            }

            public void Dispose() => Listen(this, false);

            // The editor's notices of object changes, recorded edits and Undo / Redo, taken or given back.
            static void Listen(Reading reading, bool on)
            {
                if (on)
                {
                    ObjectChangeEvents.changesPublished += reading.Published;
                    Undo.postprocessModifications += reading.Recorded;
                    Undo.undoRedoPerformed += reading.Anything;
                }
                else
                {
                    ObjectChangeEvents.changesPublished -= reading.Published;
                    Undo.postprocessModifications -= reading.Recorded;
                    Undo.undoRedoPerformed -= reading.Anything;
                }
            }

            internal void Begin()
            {
                anything = changedTaken = false;
                seen = 0;
                changed.Clear();
                Found.Clear();
                pending.Clear();
                foreach (var root in CollisionConsumers.LoadedSceneRoots()) pending.Push((root.transform, true));
            }

            /// <summary>
            /// Asks one object: those of the scenes, then those changed since they were asked. False when none is left, or when
            /// the scenes are to be gone through from the start.
            /// </summary>
            internal bool Next()
            {
                if (anything) return false;
                if (pending.Count == 0 && !changedTaken) TakeChanged();
                if (pending.Count == 0) return false;
                var (at, below) = pending.Pop();
                // Gone since it was put here.
                if (at == null) return true;
                for (int i = 0; below && i < at.childCount; i++) pending.Push((at.GetChild(i), true));
                Ask(at);
                seen++;
                return true;
            }

            /// <summary>The last look, over the objects changed in the last frames. False when the answer does not hold all the same.</summary>
            internal bool Over()
            {
                // An edit recorded and not told yet comes through Recorded now.
                Undo.FlushUndoRecordObjects();
                if (anything) return false;
                TakeChanged();
                while (Next()) { /* each asks an object */ }
                return true;
            }

            void TakeChanged()
            {
                changedTaken = true;
                foreach (var change in changed)
                {
                    var of = EditorUtility.InstanceIDToObject(change.Key);
                    var go = of is Component component ? component.gameObject : of as GameObject;
                    if (go != null) pending.Push((go.transform, change.Value));
                }
                changed.Clear();
            }

            // Transforms are left out: their references are the hierarchy.
            static bool Refers(Component component, ICollection<Object> objects)
            {
                if (component == null || component is Transform || RefersToNone(component, objects)) return false;
                using var serialized = new SerializedObject(component);
                using var property = serialized.GetIterator();
                bool enter = true;
                while (property.Next(enter))
                {
                    if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue != null
                        && objects.Contains(property.objectReferenceValue)) return true;
                    enter = !SerializedReferences.NoneIn(property);
                }
                return false;
            }

            void Ask(Transform at)
            {
                at.GetComponents(components);
                foreach (var component in components)
                    if (Refers(component, asked)) Found.Add(component);
            }

            void Anything() => anything = true;

            void Touched(int id, bool below) => changed[id] = below || (changed.TryGetValue(id, out bool before) && before);

            void Published(ref ObjectChangeEventStream stream)
            {
                for (int i = 0; i < stream.length; i++)
                    switch (stream.GetEventType(i))
                    {
                        case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                            stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                            Touched(properties.instanceId, false);
                            break;
                        case ObjectChangeKind.CreateGameObjectHierarchy:
                            stream.GetCreateGameObjectHierarchyEvent(i, out var made);
                            Touched(made.instanceId, true);
                            break;
                        case ObjectChangeKind.ChangeGameObjectStructure:
                            stream.GetChangeGameObjectStructureEvent(i, out var structure);
                            Touched(structure.instanceId, true);
                            break;
                        case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                            stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                            Touched(hierarchy.instanceId, true);
                            break;
                        // Taken from under an object still to be asked to one asked already.
                        case ObjectChangeKind.ChangeGameObjectParent:
                            stream.GetChangeGameObjectParentEvent(i, out var moved);
                            Touched(moved.instanceId, true);
                            break;
                        // A scene or the instances of a prefab as a whole: which objects is not said.
                        case ObjectChangeKind.ChangeScene:
                        case ObjectChangeKind.UpdatePrefabInstances:
                            Anything();
                            break;
                        // An object destroyed or given another place among its siblings, an asset changed: no reference is new.
                        default: break;
                    }
            }

            UndoPropertyModification[] Recorded(UndoPropertyModification[] modifications)
            {
                foreach (var modification in modifications)
                {
                    var target = modification.currentValue?.target;
                    if (target != null && !EditorUtility.IsPersistent(target)) Touched(target.GetInstanceID(), false);
                }
                return modifications;
            }
        }
    }
}
