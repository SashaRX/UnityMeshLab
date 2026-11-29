using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // A regular scene/prefab save is not a mesh export. Serialize imported references,
    // then put the unexported edits back in the open editor without a new undo action.
    [InitializeOnLoad]
    internal static class FbxSceneSaveGuard
    {
        [Serializable]
        sealed class ColliderLink
        {
            public MeshCollider Collider;
            public Mesh Edit;
            public string Guid, Path, Name;
            public long Id;
            // The FBX can move after the edit; its GUID finds it again.
            public string CurrentPath => !string.IsNullOrEmpty(Guid) && AssetDatabase.GUIDToAssetPath(Guid) is string moved &&
                !string.IsNullOrEmpty(moved) ? moved : Path;
        }

        sealed class ColliderRegistry : ScriptableSingleton<ColliderRegistry>
        {
            [SerializeField] List<ColliderLink> links = new();
            internal static List<ColliderLink> Links => instance.links;
        }

        static List<ColliderLink> Colliders => ColliderRegistry.Links;
        static readonly List<Action> Pending = new();

        static FbxSceneSaveGuard()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Resume;
        }

        internal static void TrackCollider(MeshCollider target, Mesh source, Mesh edit)
        {
            if (target == null || source == null || edit == null) return;
            Colliders.RemoveAll(l => l.Collider == null || l.Edit == null);
            string path = AssetDatabase.GetAssetPath(source);
            long id = 0;
            string guid = null, name = source.name;
            if (IsFbx(path))
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out guid, out id);
            else
            {
                var previous = Colliders.Find(l => l.Collider == target && l.Edit == source);
                if (previous == null) return;
                guid = previous.Guid;
                path = previous.CurrentPath;
                id = previous.Id;
                name = previous.Name;
            }

            Colliders.Add(new ColliderLink { Collider = target, Edit = edit, Guid = guid, Path = path, Name = name, Id = id });
        }

        internal static void Suspend(IEnumerable<GameObject> roots)
        {
            int before = Pending.Count;
            try
            {
                foreach (var root in roots)
                {
                    if (root == null) continue;
                    foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var edit = filter.sharedMesh;
                        if (edit == null || EditorUtility.IsPersistent(edit) ||
                            !SceneEditRegistry.TryGetImported(filter, edit, out var source) ||
                            !IsFbx(AssetDatabase.GetAssetPath(source))) continue;
                        AddSwap(() => filter != null ? filter.sharedMesh : null, m => filter.sharedMesh = m, source, edit);
                    }

                    foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
                    {
                        var edit = collider.sharedMesh;
                        if (edit == null || EditorUtility.IsPersistent(edit)) continue;
                        var link = Colliders.Find(l => l.Collider == collider && l.Edit == edit);
                        if (link == null) continue;
                        var source = SceneEditRegistry.FindImported(link.CurrentPath, link.Id, link.Name);
                        if (source != null)
                            AddSwap(() => collider != null ? collider.sharedMesh : null, m => collider.sharedMesh = m, source, edit);
                    }
                }
            }
            finally
            {
                if (Pending.Count > 0)
                {
                    // Delay also covers a canceled save with no sceneSaved/prefabSaved notification.
                    EditorApplication.delayCall -= Resume;
                    EditorApplication.delayCall += Resume;
                    int count = Pending.Count - before;
                    if (count > 0)
                        UvtLog.Warn($"[Save] {count} unexported mesh reference(s) were excluded from the scene/prefab save. " +
                                    "The edits remain in this session. Export to FBX before closing it.");
                }
            }
        }

        static void AddSwap(Func<Mesh> get, Action<Mesh> set, Mesh source, Mesh edit)
        {
            set(source);
            Pending.Add(() =>
            {
                if (source != null && edit != null && get() == source) set(edit);
            });
        }

        internal static void Resume()
        {
            EditorApplication.delayCall -= Resume;
            var pending = Pending.ToArray();
            Pending.Clear();
            foreach (var restore in pending) restore();
        }

        static bool IsFbx(string path) => !string.IsNullOrEmpty(path) &&
            path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
    }
}
