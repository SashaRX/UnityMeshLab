// VisibilityHiddenRecord.cs — what the Visibility tab turned off in a scene, kept so it can be shown back later: after a
// restart, a reload of the scene, long after Undo has forgotten it. One file per scene under Library/ (editor data, not an
// asset: nothing in the project changes by it), an entry per object the tab judged (a LODGroup or a renderer) with its
// renderers, all by GlobalObjectId. The tab adds an entry when it turns an object's renderers off; a renderer leaves it
// once the scene is saved with it on or without it, so an Undo or a scene closed unsaved never loses one; Forget drops at once.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    internal sealed class VisibilityHiddenRecord
    {
        /// <summary>A renderer that stayed on for its shadow alone (VisibilityRendererSwitch), with the shadow mode it had.</summary>
        [Serializable]
        internal sealed class KeptShadow
        {
            public string renderer;
            public int former;
        }

        /// <summary>One object the tab turned off: its renderers, and what the list shows of it.</summary>
        [Serializable]
        internal sealed class Entry
        {
            // The object's GlobalObjectId (a LODGroup's GameObject, a renderer's), the key of the entry.
            public string id;
            // The renderers turned off with it, by GlobalObjectId.
            public List<string> renderers = new List<string>();
            // Those of them that were not turned off but left as casters of shadows only.
            public List<KeptShadow> shadows = new List<KeptShadow>();
            // Its name and Hierarchy path when it was turned off.
            public string name, path;
            // What the run found ("Never seen", "Mostly hidden", ...), and when it was turned off (UTC, ISO 8601).
            public string state, when;

            /// <summary>The shadow mode the renderer had before its shadow alone was kept; Shadows Only when that is not known.</summary>
            internal ShadowCastingMode Former(string rendererId)
            {
                var kept = shadows.Find(s => s.renderer == rendererId);
                return kept == null ? ShadowCastingMode.ShadowsOnly : (ShadowCastingMode)kept.former;
            }
        }

        [Serializable]
        sealed class Saved
        {
            public List<Entry> entries = new List<Entry>();
        }

        public readonly string scenePath;
        // Changed only here, with byId: each entry by its id.
        public readonly List<Entry> entries = new List<Entry>();
        readonly Dictionary<string, Entry> byId = new Dictionary<string, Entry>(StringComparer.Ordinal);
        // The file could not be read (held by another program): it is set aside by the first save, not overwritten.
        bool keepOldFile;

        VisibilityHiddenRecord(string scenePath) { this.scenePath = scenePath ?? ""; }

        /// <summary>Records are editor data, not assets: under Library/, one file per scene.</summary>
        public static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/VisibilityHidden"));

        internal static string PathFor(string folder, string scenePath) => ProbeDraft.PathFor(folder, scenePath);

        /// <summary>
        /// The scene's record, empty when there is none, it is damaged (set aside, not deleted) or it could not be read. An
        /// unsaved scene has none: its objects have no lasting id.
        /// </summary>
        internal static VisibilityHiddenRecord Load(string folder, string scenePath)
        {
            var record = new VisibilityHiddenRecord(scenePath);
            if (string.IsNullOrEmpty(scenePath)) return record;
            var read = ProbeJsonFile.Read(PathFor(folder, scenePath), json =>
            {
                ProbeJsonFile.RequireArray(json, "entries");
                var saved = JsonUtility.FromJson<Saved>(json);
                if (saved?.entries == null || saved.entries.Exists(e => e == null || string.IsNullOrEmpty(e.id)))
                    throw new InvalidDataException("Invalid Visibility record entries.");
                foreach (var entry in saved.entries)
                {
                    entry.renderers ??= new List<string>();
                    entry.shadows ??= new List<KeptShadow>();
                    record.Add(entry);
                }
            });
            record.keepOldFile = read == ProbeJsonRead.Unreadable;
            return record;
        }

        /// <summary>Writes the record whole, or deletes its file when it holds nothing. An unsaved scene's is not written.</summary>
        internal void Save(string folder)
        {
            if (string.IsNullOrEmpty(scenePath)) return;
            string path = PathFor(folder, scenePath);
            if (keepOldFile)
            {
                ProbeJsonFile.KeepAside(path);
                keepOldFile = false;
            }
            if (entries.Count == 0)
            {
                try { File.Delete(path); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
                return;
            }
            var saved = new Saved();
            saved.entries.AddRange(entries);
            ProbeJsonFile.Write(path, JsonUtility.ToJson(saved, true));
        }

        /// <summary>
        /// Adds the entry. One of the same object (turned off again) takes its state, name and time, and keeps the renderers
        /// it held besides the new ones: each was turned off by the tab.
        /// </summary>
        internal void Add(Entry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.id)) return;
            bool again = byId.TryGetValue(entry.id, out var before);
            byId[entry.id] = entry;
            if (!again) { entries.Add(entry); return; }
            foreach (var rid in before.renderers)
            {
                if (entry.renderers.Contains(rid)) continue;
                entry.renderers.Add(rid);
                entry.shadows.AddRange(before.shadows.FindAll(s => s.renderer == rid));
            }
            entries[entries.IndexOf(before)] = entry;
        }

        /// <summary>Drops the object's entry; true when there was one.</summary>
        internal bool Remove(string id) => byId.TryGetValue(id, out var entry) && Remove(entry);

        bool Remove(Entry entry) => byId.Remove(entry.id) && entries.Remove(entry);

        /// <summary>
        /// Drops the renderers from the object's entry (they are on again), and the entry once it holds none; true when the
        /// record changed. An object with two results (a LODGroup and a root renderer outside its LODs) keeps the other's.
        /// </summary>
        internal bool RemoveRenderers(string id, IEnumerable<string> rendererIds)
        {
            if (!byId.TryGetValue(id, out var entry)) return false;
            int before = entry.renderers.Count;
            foreach (var rid in rendererIds)
            {
                entry.renderers.Remove(rid);
                entry.shadows.RemoveAll(s => s.renderer == rid);
            }
            return entry.renderers.Count == 0 ? Remove(entry) : entry.renderers.Count != before;
        }

        /// <summary>
        /// The other scene's entries, for this scene saved from it under another path (Save As): each id rebound from the
        /// old scene asset's GUID to the new one, the objects' own parts of the id unchanged. An entry already here stays.
        /// </summary>
        internal void TakeFrom(VisibilityHiddenRecord other, string oldGuid, string newGuid)
        {
            foreach (var e in other.entries)
            {
                var entry = new Entry { id = Rebind(e.id, oldGuid, newGuid), name = e.name, path = e.path, state = e.state, when = e.when };
                foreach (var rid in e.renderers) entry.renderers.Add(Rebind(rid, oldGuid, newGuid));
                foreach (var kept in e.shadows)
                    entry.shadows.Add(new KeptShadow { renderer = Rebind(kept.renderer, oldGuid, newGuid), former = kept.former });
                if (!byId.ContainsKey(entry.id)) Add(entry);
            }
        }

        /// <summary>A GlobalObjectId's text with its scene asset's GUID changed (GlobalObjectId_V1-type-guid-object-prefab).</summary>
        internal static string Rebind(string id, string oldGuid, string newGuid)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(oldGuid)) return id;
            string mark = "-" + oldGuid + "-";
            int at = id.IndexOf(mark, StringComparison.Ordinal);
            return at < 0 ? id : id.Substring(0, at) + "-" + newGuid + "-" + id.Substring(at + mark.Length);
        }

        // ── Unity objects, main thread ──

        // Objects whose lasting ids are asked for at once: the question is slow, and a few hundred hold the editor visibly.
        internal const int IdsAtOnce = 32;

        /// <summary>The object's lasting id; null when it has none (an unsaved scene, an object not in a scene).</summary>
        internal static string IdOf(UnityEngine.Object target) => IdsOf(new[] { target })[0];

        /// <summary>
        /// The objects' lasting ids in their order, null for one that has none. One question to Unity: more than IdsAtOnce
        /// objects are asked for in steps (Asking).
        /// </summary>
        internal static string[] IdsOf(IReadOnlyList<UnityEngine.Object> objects)
        {
            if (objects.Count == 0) return Array.Empty<string>();
            var asked = new UnityEngine.Object[objects.Count];
            for (int i = 0; i < asked.Length; i++)
                if (InASavedScene(objects[i])) asked[i] = objects[i];
            var answers = new GlobalObjectId[asked.Length];
            GlobalObjectId.GetGlobalObjectIdsSlow(asked, answers);
            var ids = new string[asked.Length];
            for (int i = 0; i < ids.Length; i++)
                if (asked[i] != null && answers[i].identifierType != 0 && answers[i].targetObjectId != 0) ids[i] = answers[i].ToString();
            return ids;
        }

        static bool InASavedScene(UnityEngine.Object target)
        {
            if (target == null) return false;
            var gameObject = target is Component component ? component.gameObject : target as GameObject;
            return gameObject == null || !string.IsNullOrEmpty(gameObject.scene.path);
        }

        /// <summary>
        /// The objects' lasting ids into <paramref name="ids"/>, IdsAtOnce a step, the step's value the share done; null for one
        /// that has none. One destroyed between two steps is left out.
        /// </summary>
        internal static IEnumerator<float> Asking(IReadOnlyList<UnityEngine.Object> objects, Dictionary<UnityEngine.Object, string> ids)
        {
            var some = new List<UnityEngine.Object>(IdsAtOnce);
            for (int i = 0; i < objects.Count; i++)
            {
                if (objects[i] != null) some.Add(objects[i]);
                if (some.Count < IdsAtOnce && i < objects.Count - 1) continue;
                Ask(some, ids);
                some.Clear();
                yield return (i + 1f) / objects.Count;
            }
        }

        /// <summary>The objects' lasting ids into <paramref name="ids"/>, in one question.</summary>
        internal static void Ask(IReadOnlyList<UnityEngine.Object> objects, Dictionary<UnityEngine.Object, string> ids)
        {
            var asked = IdsOf(objects);
            for (int i = 0; i < asked.Length; i++)
                if (objects[i] != null) ids[objects[i]] = asked[i];
        }

        /// <summary>The objects of the ids, in their order; null for one that is not loaded or gone.</summary>
        internal static UnityEngine.Object[] Resolve(IReadOnlyList<string> ids)
        {
            var parsed = new GlobalObjectId[ids.Count];
            var valid = new bool[ids.Count];
            for (int i = 0; i < ids.Count; i++) valid[i] = !string.IsNullOrEmpty(ids[i]) && GlobalObjectId.TryParse(ids[i], out parsed[i]);
            var objects = new UnityEngine.Object[ids.Count];
            GlobalObjectId.GlobalObjectIdentifiersToObjectsSlow(parsed, objects);
            for (int i = 0; i < ids.Count; i++)
                if (!valid[i]) objects[i] = null;
            return objects;
        }

        /// <summary>
        /// The entry for an object the tab turns off: its id and its renderers' ids, its name and path now. Null when the
        /// object has no lasting id (its scene was never saved). former: the shadow mode, by instance id, of each renderer
        /// that stayed on for its shadow alone. ids: the lasting ids of the object and the renderers (Ask).
        /// </summary>
        internal static Entry EntryFor(GameObject gameObject, IReadOnlyList<Renderer> renderers, string path, string state,
            Dictionary<UnityEngine.Object, string> ids, IReadOnlyDictionary<int, ShadowCastingMode> former = null)
        {
            if (gameObject == null || !ids.TryGetValue(gameObject, out string id) || id == null) return null;
            var entry = new Entry { id = id, name = gameObject.name, path = path, state = state, when = DateTime.UtcNow.ToString("o") };
            foreach (var r in renderers)
            {
                if (r == null || !ids.TryGetValue(r, out string rid) || rid == null || entry.renderers.Contains(rid)) continue;
                entry.renderers.Add(rid);
                if (former != null && r.shadowCastingMode == ShadowCastingMode.ShadowsOnly && former.TryGetValue(r.GetInstanceID(), out var mode))
                    entry.shadows.Add(new KeptShadow { renderer = rid, former = (int)mode });
            }
            return entry;
        }
    }
}
