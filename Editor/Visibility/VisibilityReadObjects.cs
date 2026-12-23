// VisibilityReadObjects.cs — what a run found of the open scenes' objects beyond the looks of their renderers: which were
// on, what each holds that a run reads (a renderer, a mesh, a LODGroup, a terrain, a collider, a NavMesh component), on
// which layer, and which stand in an open door. An edit of an object after the run is held against it
// (VisibilitySceneChanges): an invisible wall turned off, a collider taken away and a wall named as a door are told from a
// crate with another name. With it the doors themselves, one test for the run and for the edits after it. Reads Unity
// objects: main thread.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Which objects are (part of) a door that stands open: named or marked as one, or under one that is. Each is asked once.</summary>
    internal sealed class VisibilityDoors
    {
        readonly VisibilitySettings settings;
        readonly ProbeSceneRules rules = ProbeSceneRules.Project;
        readonly Dictionary<Transform, Transform> known = new Dictionary<Transform, Transform>();

        internal VisibilityDoors(VisibilitySettings settings) { this.settings = settings; }

        /// <summary>The door the object is, or the nearest above it; null: none, or doors are not taken as open.</summary>
        internal Transform Of(Transform transform)
        {
            if (!settings.doorsOpen || transform == null) return null;
            if (known.TryGetValue(transform, out var door)) return door;
            door = Named(transform.name) || rules.IsCentreObject(transform.gameObject) ? transform : Of(transform.parent);
            known[transform] = door;
            return door;
        }

        // A word of the name (split at separators, case changes and digits: "SM_DoorLeft_01" is SM Door Left 01) starts with
        // a door word, case ignored: "Doors", "Doorway"; "Indoor" does not.
        bool Named(string name)
        {
            if (settings.doorWords == null || settings.doorWords.Count == 0) return false;
            foreach (var word in MeshNaming.ParseTags(name).Words)
                foreach (var door in settings.doorWords)
                    if (!string.IsNullOrWhiteSpace(door) && word.StartsWith(door.Trim(), StringComparison.OrdinalIgnoreCase))
                        return true;
            return false;
        }
    }

    internal sealed class VisibilityReadObjects
    {
        // One object that was on: what it holds that a run reads (Parts), its layer, and whether the settings take it.
        struct Found
        {
            public long parts;
            public int layer;
            public bool walked, wanted, judged;
        }

        readonly VisibilitySettings settings;
        readonly Dictionary<int, Found> on = new Dictionary<int, Found>();
        // The objects with something a run reads on them or under them, and those of them in an open door.
        readonly HashSet<int> held = new HashSet<int>(), inDoor = new HashSet<int>();
        readonly List<Component> own = new List<Component>();

        internal VisibilityReadObjects(VisibilitySettings settings) { this.settings = settings; }

        /// <summary>Notes an object as the run finds it (doors: the run's own); one that is off plays no part in a run, and is left out.</summary>
        internal void Note(GameObject go, VisibilityDoors doors)
        {
            if (!go.activeInHierarchy) return;
            var found = Look(go);
            on[go.GetInstanceID()] = found;
            if (found.parts == 0) return;
            // Up to an object noted already: what is over that one was noted with it.
            for (var t = go.transform; t != null; t = t.parent)
            {
                int id = t.gameObject.GetInstanceID();
                if (!held.Add(id)) break;
                if (doors.Of(t) != null) inDoor.Add(id);
            }
        }

        internal bool WasOn(GameObject go) => on.ContainsKey(go.GetInstanceID());

        /// <summary>Whether a run read something on the object of the id or under it.</summary>
        internal bool Held(int id) => held.Contains(id);

        /// <summary>Whether the object holds the same components that a run reads as it did then; one that was off held none.</summary>
        internal bool SameParts(GameObject go) => (on.TryGetValue(go.GetInstanceID(), out var was) ? was.parts : 0) == Look(go).parts;

        /// <summary>
        /// Whether an object with something on it or under it became (part of) an open door, or stopped being one, in words
        /// that go on after "'Panel_03'"; null: neither.
        /// </summary>
        internal string Door(GameObject go)
        {
            bool door = new VisibilityDoors(settings).Of(go.transform) != null;
            if (door == inDoor.Contains(go.GetInstanceID()) || !VisibilitySceneChanges.HasGeometry(go, false)) return null;
            return door ? "counts as an open door now" : "no longer counts as an open door";
        }

        /// <summary>
        /// What else of the object itself bears on a run and is other than it was, in the same words: its layer, its tag, its
        /// static flags; null: nothing. For an object that was on and is.
        /// </summary>
        internal string Own(GameObject go)
        {
            if (!on.TryGetValue(go.GetInstanceID(), out var was)) return null;
            var now = Look(go);
            if (now.parts == 0) return null;
            // What stops the player may not stop them on another layer; a mesh is judged alike on every layer the settings take.
            if (was.layer != now.layer && (now.walked || was.wanted != now.wanted)) return "was put on another layer";
            return was.wanted != now.wanted || was.judged != now.judged ? "changed its tag or its static flags" : null;
        }

        Found Look(GameObject go)
        {
            var found = new Found { layer = go.layer, wanted = VisibilityScene.Wanted(go, settings), judged = VisibilityScene.Judged(go, settings) };
            go.GetComponents(own);
            foreach (var component in own)
            {
                // A script that is missing.
                if (component == null || component is Transform) continue;
                bool walked = VisibilityWalkingChanges.Walked(component);
                if (!walked && !(component is Renderer || component is MeshFilter || component is LODGroup)) continue;
                found.walked |= walked;
                // How many, over the sum of their ids: another order is the same.
                found.parts += (1L << 40) + component.GetInstanceID();
            }
            own.Clear();
            return found;
        }
    }
}
