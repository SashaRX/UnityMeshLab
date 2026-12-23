// PivotDraftStore.cs — reStruct's edits of a model's tree not written yet, kept per FBX for the editor's session.
//
// The tab shows one model at a time: selecting another used to drop the edits of the first without a word, and so did a
// script recompile and closing the window. The edits of each model are kept here instead, by the FBX's GUID (it stands when
// the file is moved), in the editor's session state, which outlives a recompile and ends with the editor. They are given
// back when the model is shown again and reads as it did; a model whose tree changed meanwhile has no place for them.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PivotDraftStore
    {
        /// <summary>The edits waiting for one model.</summary>
        [Serializable]
        internal sealed class Kept
        {
            public string key;
            public string path;
            /// <summary>The model's tree the edits were made on (<see cref="Signature"/>).</summary>
            public string tree;
            /// <summary>The instance they were made on, to select it again; it may be gone.</summary>
            public int instance;
            public int changes;
            public PivotHierarchyDraft.Saved draft;
        }

        [Serializable]
        sealed class All
        {
            public List<Kept> kept = new List<Kept>();
        }

        const string StateKey = "SashaRX.UnityMeshLab.reStruct.Drafts";
        static All all;

        // Read once per script load, then in memory: the tab asks on every repaint.
        static List<Kept> Items
        {
            get
            {
                if (all != null) return all.kept;
                string json = SessionState.GetString(StateKey, "");
                try { all = json.Length > 0 ? JsonUtility.FromJson<All>(json) : null; }
                catch (ArgumentException) { all = null; }
                all ??= new All();
                all.kept ??= new List<Kept>();
                return all.kept;
            }
        }

        static void Write() => SessionState.SetString(StateKey, JsonUtility.ToJson(all));

        /// <summary>What a model is kept under: its GUID, or its path while the project gives it none.</summary>
        internal static string KeyOf(string fbxPath)
        {
            string guid = AssetDatabase.AssetPathToGUID(fbxPath);
            return string.IsNullOrEmpty(guid) ? fbxPath : guid;
        }

        /// <summary>A model's tree as text: each node's parent and name. Edits fit only the tree they were made on.</summary>
        internal static string Signature(IEnumerable<(string name, int parent)> nodes)
            => string.Join("|", nodes.Select(n => $"{n.parent}:{n.name}"));

        /// <summary>Keeps the edits of the model at <paramref name="fbxPath"/> as they are now; with none left, its record goes.</summary>
        internal static void Keep(string fbxPath, string tree, int instance, PivotHierarchyDraft draft)
        {
            string key = KeyOf(fbxPath);
            int removed = Items.RemoveAll(k => k.key == key);
            if (draft != null && draft.Changed)
                Items.Add(new Kept { key = key, path = fbxPath, tree = tree, instance = instance, changes = draft.ChangeCount, draft = draft.Save() });
            else if (removed == 0) return;
            Write();
        }

        /// <summary>The edits of the model are written, or reverted.</summary>
        internal static void Forget(string fbxPath)
        {
            string key = KeyOf(fbxPath);
            if (Items.RemoveAll(k => k.key == key) > 0) Write();
        }

        /// <summary>
        /// The edits waiting for the model, over its <paramref name="nodes"/> as they are now; null when there are none.
        /// <paramref name="dropped"/>: how many had to go because the model's tree is another one now.
        /// </summary>
        internal static PivotHierarchyDraft Take(string fbxPath, string tree, IReadOnlyList<(string name, int parent, bool hasMesh)> nodes, out int dropped)
        {
            dropped = 0;
            string key = KeyOf(fbxPath);
            var kept = Items.Find(k => k.key == key);
            if (kept == null) return null;
            var draft = kept.tree == tree ? PivotHierarchyDraft.Load(nodes, kept.draft) : null;
            if (draft != null) return draft;
            dropped = kept.changes;
            Forget(fbxPath);
            return null;
        }

        /// <summary>The models with edits not written yet, other than the one at <paramref name="except"/> (null: all).</summary>
        internal static IEnumerable<Kept> Waiting(string except)
        {
            if (Items.Count == 0) return Enumerable.Empty<Kept>();
            string key = except != null ? KeyOf(except) : null;
            return Items.Where(k => k.key != key);
        }
    }
}
