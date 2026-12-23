// PivotClosedScenes.cs — the scenes that are not open and place a model whose pivot moves.
//
// A pivot write keeps the model's instances where they stand in the open scenes and in the prefab assets (PivotConsumers):
// a scene that is not open is out of its reach, and what that scene itself places would stand off by the pivot's move. What
// it places is read from its file: a value of the moved node's position there, or an object, a collider or a LODGroup it adds
// to a node whose points move (what stands by a point of its own, as PivotConsumers keeps it in place in the open scenes). A
// scene that only holds a prefab with the model in it stores no such value, and follows the prefab.
//
// Read from the project's reference index (FileIdRebind.ProjectFiles), so on a worker; no Unity object is touched there.
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PivotClosedScenes
    {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        string guid;
        readonly HashSet<string> open = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>Whether the scenes that are not open can be read at all: only text files can.</summary>
        internal static bool CanLook => FileIdRebind.ProjectIsText;

        // The model's objects whose placement in a scene is its own to keep, and those something may be added to: a child is
        // added to a node's Transform, a component to its GameObject.
        readonly List<long> placed = new List<long>();
        readonly List<long> holds = new List<long>();

        /// <summary>The scenes found, by their paths; null before <see cref="Find"/>.</summary>
        internal List<string> Found { get; private set; }

        /// <summary>
        /// What to look for when the pivot of <paramref name="part"/> (null: the model's own) moves. Main thread. Null when
        /// the project's scenes are not text files: nothing can be read from them.
        /// </summary>
        internal static PivotClosedScenes For(GameObject model, string fbxPath, Transform part)
        {
            if (!CanLook) return null;
            var closed = new PivotClosedScenes { guid = AssetDatabase.AssetPathToGUID(fbxPath) };
            if (string.IsNullOrEmpty(closed.guid)) return null;
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (scene.isLoaded && !string.IsNullOrEmpty(scene.path)) closed.open.Add(scene.path);
            }
            // The model's own pivot: its root moves in every place that puts it somewhere, and the points of every node move
            // against what is added to it. A part's: the part, and its children, which take the move back.
            var node = part != null ? part : model.transform;
            AddId(node, closed.placed);
            if (part == null)
            {
                foreach (var each in node.GetComponentsInChildren<Transform>(true)) closed.AddHolder(each);
                return closed;
            }
            closed.AddHolder(node);
            for (int c = 0; c < node.childCount; c++) AddId(node.GetChild(c), closed.placed);
            foreach (var carried in PivotMove.Carried(node)) closed.AddHolder(carried);
            return closed;
        }

        void AddHolder(Transform node)
        {
            AddId(node, holds);
            AddId(node.gameObject, holds);
        }

        static void AddId(Object node, List<long> ids)
        {
            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(node, out _, out long id)) ids.Add(id);
        }

        /// <summary>Reads the project's files for them. A worker's stage.</summary>
        internal void Find(System.Action<float, string> progress, CancellationToken token)
        {
            var files = FileIdRebind.ProjectFiles.Read(guid, progress, token);
            using (FileIdRebind.Use(files))
            {
                var users = FileIdRebind.PlacementOverrides(guid, placed).AsEnumerable();
                token.ThrowIfCancellationRequested();
                if (holds.Count > 0) users = users.Concat(FileIdRebind.AddedAtPoint(guid, holds));
                Found = Closed(users, open);
            }
        }
#endif

        /// <summary>The scenes among <paramref name="files"/> that are not open, each once, by name.</summary>
        internal static List<string> Closed(IEnumerable<string> files, ICollection<string> open)
            => files.Where(f => f.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase) && !open.Contains(f))
                .Distinct(System.StringComparer.OrdinalIgnoreCase)
                .OrderBy(NameOf, System.StringComparer.OrdinalIgnoreCase)
                .ToList();

        internal static string NameOf(string scene) => System.IO.Path.GetFileNameWithoutExtension(scene);

        /// <summary>The scenes' names in a line, the first few.</summary>
        internal static string Names(IReadOnlyList<string> scenes, int most = 5)
            => string.Join(", ", scenes.Take(most).Select(NameOf)) + (scenes.Count > most ? $" and {scenes.Count - most} more" : "");
    }
}
