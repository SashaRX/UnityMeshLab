// ProbeAreaUndo.cs — a scene's areas as Unity's Undo sees them. The areas are plain data in a file of the project, which Undo
// knows nothing of: this object holds them as text, each edit is recorded on it, and after an Undo or a Redo the areas are
// read back from it. With them goes whether the area that reads the rooms from the hierarchy was put in once: an Undo that
// takes that area away leaves it to be put in again, or its rooms would be left out of every calculation from then on. And
// whether the areas the project lost were put back (ProbeAreaSet.LostIsTaken): undone, they are offered again. The other flags
// are the calculation's own.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class ProbeAreaUndo : ScriptableObject
    {
        [Serializable]
        private sealed class Saved
        {
            public List<ProbeArea> areas = new List<ProbeArea>();
            public bool structureByDefault, lostTaken;
        }

        [SerializeField] private string json;
        // The text as the last edit or the last Undo left it: another one means that an Undo step of the areas was undone.
        [NonSerialized] private string _known;

        public static ProbeAreaUndo Of(ProbeAreaSet set)
        {
            var undo = CreateInstance<ProbeAreaUndo>();
            undo.hideFlags = HideFlags.DontSave;
            undo.json = undo._known = Text(set);
            return undo;
        }

        private static string Text(ProbeAreaSet set) => Text(set, set.structureByDefault);

        private static string Text(ProbeAreaSet set, bool structureByDefault) =>
            JsonUtility.ToJson(new Saved { areas = set.areas, structureByDefault = structureByDefault, lostTaken = set.LostIsTaken });

        // An edit already made to the set becomes an Undo step; nothing changed: none.
        public void Record(ProbeAreaSet set, string label)
        {
            string now = Text(set);
            if (now == json)
                return;
            // The flag alone changed (the hierarchy's area was there already when a calculation asked for it): kept for the next
            // step, but a step of its own would undo nothing the user can see.
            if (Text(set, !set.structureByDefault) == json)
            {
                json = _known = now;
                return;
            }
            Undo.RecordObject(this, label);
            json = _known = now;
            Undo.FlushUndoRecordObjects();
        }

        // After an Undo or a Redo: the set's areas as they are now by this object. False when the step was of something else.
        public bool Restore(ProbeAreaSet set)
        {
            if (json == _known)
                return false;
            _known = json;
            // The objects found for the entries are kept: looking one up again is slow in a large scene.
            var found = new Dictionary<string, Transform>();
            foreach (var item in set.areas.SelectMany(area => area.objects))
                if (!string.IsNullOrEmpty(item.id) && item.found != null)
                    found[item.id] = item.found;
            var saved = JsonUtility.FromJson<Saved>(json);
            set.areas = saved.areas;
            set.structureByDefault = saved.structureByDefault;
            set.LostIsTaken = saved.lostTaken;
            foreach (var item in set.areas.SelectMany(area => area.objects))
                if (!string.IsNullOrEmpty(item.id) && found.TryGetValue(item.id, out var transform))
                    item.found = transform;
            return true;
        }

        // The areas are no longer shown: their steps leave the Undo history with the object.
        public void Release()
        {
            Undo.ClearUndo(this);
            DestroyImmediate(this);
        }
    }
}
