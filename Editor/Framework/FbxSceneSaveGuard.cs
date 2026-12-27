using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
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

        /// <summary>Whether <paramref name="collider"/> shows a tracked mesh edit that no file holds yet.</summary>
        internal static bool HoldsUnsavedEdit(MeshCollider collider)
        {
            var edit = collider != null ? collider.sharedMesh : null;
            return edit != null && !EditorUtility.IsPersistent(edit) && Colliders.Exists(l => l.Collider == collider && l.Edit == edit);
        }

        internal static void Suspend(IEnumerable<GameObject> roots)
        {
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
                        AddSwap(filter, () => filter != null ? filter.sharedMesh : null, m => filter.sharedMesh = m, source, edit);
                        SwapMaterials(filter, source, edit);
                    }

                    foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
                    {
                        var edit = collider.sharedMesh;
                        if (edit == null || EditorUtility.IsPersistent(edit)) continue;
                        var link = Colliders.Find(l => l.Collider == collider && l.Edit == edit);
                        if (link == null) continue;
                        var source = SceneEditRegistry.FindImported(link.CurrentPath, link.Id, link.Name);
                        if (source != null)
                            AddSwap(collider, () => collider != null ? collider.sharedMesh : null, m => collider.sharedMesh = m, source, edit);
                    }
                }
            }
            finally
            {
                if (Pending.Count > 0)
                {
                    // Delay also covers a canceled save with no sceneSaved/prefabSaved notification.
                    UiLater.RunOnce(Resume);
                }
            }
        }

        static void AddSwap(Component owner, Func<Mesh> get, Action<Mesh> set, Mesh source, Mesh edit)
        {
            // One line per reference, with the object as the Console entry's context: a click on
            // the entry shows which object in the Hierarchy holds the edit.
            UvtLog.Warn($"[Save] '{HierarchyPath(owner.transform)}' ({owner.GetType().Name}): mesh '{edit.name}' is an edit not saved to " +
                        $"'{AssetDatabase.GetAssetPath(source)}' yet, so the scene/prefab was saved with the file's mesh '{source.name}'. " +
                        "The edit remains in this session. Export to FBX before closing it.", owner.gameObject);
            set(source);
            Pending.Add(() =>
            {
                if (source != null && edit != null && get() == source) set(edit);
            });
        }

        // With Keep Quads a save of channels alone can have cut a quad of the file since the edit was made: the file's mesh
        // then has a submesh more than the edit, and is saved with the edit's materials on the faces they are for.
        static void SwapMaterials(MeshFilter filter, Mesh source, Mesh edit)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (edit.subMeshCount == source.subMeshCount || !filter.TryGetComponent<Renderer>(out var renderer)) return;
            var own = renderer.sharedMaterials;
            // A renderer without a slot draws nothing, and is saved so.
            if (own.Length == 0) return;
            var onFile = MaterialSlotConsumers.OnFile(edit, own, source);
            if (onFile.SequenceEqual(own)) return;
            Give(onFile);
            Pending.Add(() =>
            {
                if (filter != null && filter.sharedMesh == edit && renderer != null && renderer.sharedMaterials.SequenceEqual(onFile)) Give(own);
            });

            void Give(Material[] materials)
            {
                renderer.sharedMaterials = materials;
                if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
#endif
        }

        internal static void Resume()
        {
            UiLater.Cancel(Resume);
            var pending = Pending.ToArray();
            Pending.Clear();
            foreach (var restore in pending) restore();
        }

        static string HierarchyPath(Transform node)
            => node == node.root ? node.name : AnimationUtility.CalculateTransformPath(node, null);

        static bool IsFbx(string path) => !string.IsNullOrEmpty(path) &&
            path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
    }
}
