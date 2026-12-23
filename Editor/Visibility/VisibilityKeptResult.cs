// VisibilityKeptResult.cs — the last result of the Visibility tab for the scenes it was calculated in, kept on disk: a run
// takes minutes, and a script compiling, Play Mode with a domain reload or the window closing all lose what is only in
// memory. One file per set of open scenes under Library/ (editor data, not an asset), the objects and their renderers by
// GlobalObjectId; a scene never saved gives none, so its result is not kept. The places and who saw what are left out: they
// are large, and only a picture. Whether the scene still is what the result describes is known only while it was watched
// since: the watch outlives a reload of the scripts (SessionState) but not the editor, nor a scene opened anew.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityKeptResult
    {
        /// <summary>One judged object as kept: VisibilityResult and its VisibilityTarget, the scene's objects by lasting id.</summary>
        [Serializable]
        internal sealed class Row
        {
            public string id, name, path;
            // Every renderer it turns off with, the first `judged` of them those it was judged by.
            public List<string> renderers = new List<string>();
            public int judged;
            // A part of a LODGroup: the LODGroup's object, what its parts share, how many parts it has.
            public string group;
            public List<string> groupRest = new List<string>();
            public int groupParts;
            public int state, samples, seen, triangles;
            public bool underGround, tooFar, isStatic;
            public float nearestSeen;
            public Vector3 centre, size;
        }

        [Serializable]
        internal sealed class Kept
        {
            // When it was calculated (UTC, ISO 8601), and the open scenes' paths.
            public string when, scenes;
            public int places;
            public VisibilitySettings settings;
            public List<string> notes = new List<string>(), warnings = new List<string>();
            public List<Row> rows = new List<Row>();

            internal DateTime Time => DateTime.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
                ? time.ToLocalTime() : default;
        }

        public static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/VisibilityResult"));

        /// <summary>The open scenes as a result is kept for them: their paths in order, a line each; null when one was never saved.</summary>
        internal static string OpenScenes()
        {
            var paths = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                if (string.IsNullOrEmpty(scene.path)) return null;
                paths.Add(scene.path);
            }
            return Scenes(paths);
        }

        /// <summary>
        /// The loaded scenes by their handles in this editor session, in order: the same for scenes saved under other paths,
        /// and known of a scene never saved. A scene opened again is another one.
        /// </summary>
        internal static string Loaded()
        {
            var handles = new List<int>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded) handles.Add(scene.handle);
            }
            handles.Sort();
            return string.Join(",", handles);
        }

        /// <summary>Whether the scenes of an earlier <see cref="Loaded"/> are all loaded still, others beside them or not.</summary>
        internal static bool StillLoaded(string loaded)
        {
            string[] now = Loaded().Split(',');
            return Array.TrueForAll(loaded.Split(','), handle => Array.IndexOf(now, handle) >= 0);
        }

        internal static string Scenes(List<string> paths)
        {
            if (paths.Count == 0) return null;
            paths.Sort(StringComparer.Ordinal);
            return string.Join("\n", paths);
        }

        // The file's name tells the first scene and how many more; the hash in it tells the set.
        internal static string PathFor(string folder, string scenes) => ProbeDraft.PathFor(folder, Short(scenes));

        static string Short(string scenes)
        {
            string[] paths = scenes.Split('\n');
            if (paths.Length == 1) return paths[0];
            uint hash = 2166136261;
            foreach (char c in scenes) hash = unchecked((hash ^ c) * 16777619u);
            return $"{paths[0]}+{paths.Length - 1}-{hash:x8}";
        }

        internal static bool Exists(string folder, string scenes) => scenes != null && File.Exists(PathFor(folder, scenes));

        // ── To disk ──

        // Objects whose lasting ids are asked for at once: the question is slow, and a few hundred hold the editor visibly.
        const int IdsAtOnce = 32;

        /// <summary>
        /// The result as it is kept, gathered into <paramref name="kept"/> a few objects a step (their ids are the slow part).
        /// An object of no lasting id is left out. Main thread.
        /// </summary>
        internal static IEnumerator<float> Gather(IReadOnlyList<VisibilityResult> results, Kept kept)
        {
            var objects = new List<Object>();
            var rows = new List<(Row row, int first)>();
            for (int i = 0; i < results.Count; i++)
            {
                var target = results[i].target;
                if (target.gameObject != null)
                {
                    rows.Add((RowOf(results[i]), objects.Count));
                    objects.Add(target.gameObject);
                    objects.Add(target.group);
                    objects.AddRange(target.renderers);
                    if (target.groupRest != null) objects.AddRange(target.groupRest);
                }
                if (objects.Count < IdsAtOnce && i < results.Count - 1) continue;
                var ids = Ids(objects);
                foreach (var (row, first) in rows)
                    if (Fill(row, ids, first)) kept.rows.Add(row);
                objects.Clear();
                rows.Clear();
                yield return (i + 1f) / results.Count;
            }
        }

        static Row RowOf(VisibilityResult r)
        {
            var target = r.target;
            var row = new Row
            {
                name = target.name, path = target.path, judged = target.judged?.Length ?? target.renderers.Length, groupParts = target.groupParts,
                state = (int)r.state, samples = r.samples, seen = r.seen, triangles = target.triangleCount, underGround = r.underGround,
                tooFar = r.tooFar, isStatic = target.isStatic, nearestSeen = r.nearestSeen, centre = target.bounds.center, size = target.bounds.size,
            };
            // Their numbers, for Fill: the ids are asked for in one batch.
            foreach (var _ in target.renderers) row.renderers.Add(null);
            if (target.groupRest != null)
                foreach (var _ in target.groupRest) row.groupRest.Add(null);
            return row;
        }

        // The row's ids out of the batch's, in the order Gather put its objects in; false when the object has none.
        static bool Fill(Row row, string[] ids, int first)
        {
            row.id = ids[first];
            row.group = ids[first + 1];
            for (int i = 0; i < row.renderers.Count; i++) row.renderers[i] = ids[first + 2 + i];
            for (int i = 0; i < row.groupRest.Count; i++) row.groupRest[i] = ids[first + 2 + row.renderers.Count + i];
            return !string.IsNullOrEmpty(row.id);
        }

        static string[] Ids(List<Object> objects)
        {
            var asked = new GlobalObjectId[objects.Count];
            GlobalObjectId.GetGlobalObjectIdsSlow(objects.ToArray(), asked);
            var ids = new string[objects.Count];
            for (int i = 0; i < ids.Length; i++)
                ids[i] = objects[i] == null || asked[i].identifierType == 0 || asked[i].targetObjectId == 0 ? "" : asked[i].ToString();
            return ids;
        }

        /// <summary>Writes the result whole, for its scenes, over the one kept before. Pure data: safe on a worker.</summary>
        internal static void Write(string folder, Kept kept) =>
            ProbeJsonFile.Write(PathFor(folder, kept.scenes), JsonUtility.ToJson(kept));

        // ── From disk ──

        /// <summary>
        /// The result kept for the scenes; null when there is none, or its file is damaged (set aside, not deleted) or of
        /// another set of scenes. Pure data: safe on a worker.
        /// </summary>
        internal static Kept Read(string folder, string scenes)
        {
            Kept read = null;
            var outcome = ProbeJsonFile.Read(PathFor(folder, scenes), json =>
            {
                ProbeJsonFile.RequireArray(json, "rows");
                read = JsonUtility.FromJson<Kept>(json);
                if (read?.rows == null || read.rows.Exists(row => row == null || string.IsNullOrEmpty(row.id) || row.renderers == null))
                    throw new InvalidDataException("Invalid Visibility result rows.");
            });
            return outcome == ProbeJsonRead.Read && read != null && read.scenes == scenes ? read : null;
        }

        /// <summary>
        /// The kept rows as results over the open scenes' objects; one whose object is gone is left out. Main thread; finding
        /// the objects is one call of Unity's over all of them.
        /// </summary>
        internal static List<VisibilityResult> Results(Kept kept)
        {
            var ids = new List<string>();
            foreach (var row in kept.rows)
            {
                ids.Add(row.id);
                ids.Add(row.group);
                ids.AddRange(row.renderers);
                ids.AddRange(row.groupRest);
            }
            UiJob.UnityCall("finding the kept result's objects");
            var objects = VisibilityHiddenRecord.Resolve(ids);
            var results = new List<VisibilityResult>(kept.rows.Count);
            // The parts of a LODGroup share one array of what is no part's (VisibilityTarget.groupRest).
            var rests = new Dictionary<GameObject, Renderer[]>();
            int at = 0;
            foreach (var row in kept.rows)
            {
                var go = objects[at++] as GameObject;
                var group = objects[at++] as GameObject;
                var renderers = Take(objects, ref at, row.renderers.Count, out int judged, row.judged);
                var rest = Take(objects, ref at, row.groupRest.Count, out _, 0);
                if (go == null || renderers.Length == 0) continue;
                if (group == null) rest = null;
                else if (rests.TryGetValue(group, out var shared)) rest = shared;
                else rests[group] = rest;
                results.Add(ResultOf(row, go, group, renderers, judged, rest));
            }
            return results;
        }

        static VisibilityResult ResultOf(Row row, GameObject go, GameObject group, Renderer[] renderers, int judged, Renderer[] rest)
        {
            var judgedBy = renderers;
            if (judged > 0 && judged < renderers.Length)
            {
                judgedBy = new Renderer[judged];
                Array.Copy(renderers, judgedBy, judged);
            }
            var target = new VisibilityTarget
            {
                name = row.name, path = row.path, gameObject = go, renderers = renderers, group = group, groupRest = rest,
                groupParts = row.groupParts, bounds = new Bounds(row.centre, row.size), triangleCount = row.triangles,
                triangles = Array.Empty<int>(), isStatic = row.isStatic,
                judged = judgedBy,
            };
            return new VisibilityResult
            {
                target = target, state = (VisibilityState)Mathf.Clamp(row.state, 0, (int)VisibilityState.Visible), samples = row.samples,
                seen = row.seen, underGround = row.underGround, tooFar = row.tooFar, nearestSeen = row.nearestSeen,
            };
        }

        // The next count objects as renderers, those gone left out; judged: how many of the first wanted are left.
        static Renderer[] Take(Object[] objects, ref int at, int count, out int judged, int wanted)
        {
            var found = new List<Renderer>(count);
            judged = 0;
            for (int i = 0; i < count; i++)
            {
                if (!(objects[at++] is Renderer renderer) || renderer == null) continue;
                found.Add(renderer);
                if (i < wanted) judged++;
            }
            return found.ToArray();
        }

        // ── Whether the scene still is what the result describes ──

        internal const string WatchedKey = "MeshLab.Visibility.KeptResult.Watched", ChangeKey = "MeshLab.Visibility.KeptResult.Change";

        /// <summary>The tab shows a result and watches the scenes itself (it knows more of what its run read): this watch waits.</summary>
        internal static bool TabWatches { get; private set; }

        internal static void WatchedByTab(bool on) => TabWatches = on;

        /// <summary>
        /// The kept result is watched from here on, over a reload of the scripts too. change: what is known to have changed
        /// since it was calculated (null: nothing); "": whether anything did is not known, and no watch from now on can tell.
        /// </summary>
        internal static void Fresh(Kept kept, string change = null)
        {
            SessionState.EraseString(ChangeKey);
            if (change != null && change.Length == 0)
            {
                SessionState.EraseString(WatchedKey);
                return;
            }
            SessionState.SetString(WatchedKey, kept.scenes + "\n" + kept.when);
            Changed(change);
        }

        /// <summary>The scenes changed since: the kept result is out of date, and what says so is remembered with it.</summary>
        internal static void Changed(string what)
        {
            if (string.IsNullOrEmpty(what) || SessionState.GetString(WatchedKey, "").Length == 0) return;
            string named = SessionState.GetString(ChangeKey, "");
            if (named.Length == 0 || VisibilitySceneChanges.Outranks(what, named)) SessionState.SetString(ChangeKey, what);
        }

        /// <summary>An import or a deletion of assets that may change what a run read, told to the tab in the words after "since the result".</summary>
        internal static event Action<string> GeometryImported;

        /// <summary>Assets were imported or deleted: a model exported again gives the scenes other walls, and no scene changed for it.</summary>
        internal static void AssetsChanged(string[] imported, string[] deleted)
        {
            string what = VisibilitySceneChanges.Imported(imported, deleted, AssetDatabase.GetMainAssetTypeAtPath);
            if (what == null) return;
            Changed(what);
            GeometryImported?.Invoke(what);
        }

        /// <summary>
        /// What changed since the result was calculated, in the words after "since": null when nothing did, by the watch;
        /// "" when it was not watched all along, so nobody knows.
        /// </summary>
        internal static string ChangeSince(Kept kept)
        {
            if (SessionState.GetString(WatchedKey, "") != kept.scenes + "\n" + kept.when) return "";
            string what = SessionState.GetString(ChangeKey, "");
            return what.Length == 0 ? null : what;
        }

        [InitializeOnLoadMethod]
        static void Watch()
        {
            ObjectChangeEvents.changesPublished -= OnChanges;
            ObjectChangeEvents.changesPublished += OnChanges;
            // Opened anew, a scene is as its file has it: edits the result was calculated with may be gone.
            EditorSceneManager.sceneOpened -= OnOpened;
            EditorSceneManager.sceneOpened += OnOpened;
        }

        static void OnOpened(Scene scene, OpenSceneMode mode) => SessionState.EraseString(WatchedKey);

        static void OnChanges(ref ObjectChangeEventStream stream)
        {
            // Play Mode gives the scenes back as they were.
            if (TabWatches || EditorApplication.isPlaying || SessionState.GetString(WatchedKey, "").Length == 0) return;
            string named = SessionState.GetString(ChangeKey, "");
            if (named.Length > 0 && !VisibilitySceneChanges.IsOfAFile(named)) return;
            string what = VisibilitySceneChanges.First(ref stream, new VisibilitySceneChanges.Read { toggled = VisibilityWalkingCache.OwnToggles });
            if (what != null) Changed(what);
        }
    }
}
