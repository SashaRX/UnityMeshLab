// ChangeWatch.cs — whether an open scene or the project changed while a job reads who uses a model and writes the
// model's file. The editor runs between the job's steps: an object moved meanwhile would be put back where it was read, one
// made meanwhile would not be kept in place. A job looks at Changed before the step it cannot take back, and stops there.
//
// Not counted: the contents of the prefabs a read loads (they stand in preview scenes) and, while the file is written
// (WritingFile), the temporary copies the write imports.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed class ChangeWatch : IDisposable
    {
        /// <summary>Whether something changed since <see cref="Start"/>; holds its answer after <see cref="Stop"/>.</summary>
        internal bool Changed { get; private set; }

        internal bool Watching { get; private set; }

        /// <summary>
        /// While the file is written: the write's own temporary imports change the project, so only what names its asset,
        /// the asset events and the imports of prefabs, tells a change of the user's from them.
        /// </summary>
        internal bool WritingFile { get; set; }

        // The temporary copies seen while the file is written, by GUID: one deleted has no path left to tell it by.
        readonly HashSet<GUID> temporary = new HashSet<GUID>();

        // The roots of the open scenes whose objects changed; null when nobody asks for them.
        readonly HashSet<GameObject> changedRoots;

        /// <param name="changedRoots">Takes the root of every object of an open scene that changes, for a job that reads those again instead of stopping.</param>
        internal ChangeWatch(HashSet<GameObject> changedRoots = null) => this.changedRoots = changedRoots;

        /// <summary>The prefabs under Assets/ imported or moved to, and those deleted or moved away, after each batch of imports.</summary>
        internal static event Action<List<string>, List<string>> PrefabsChanged;

        /// <summary>
        /// The assets imported or moved to, after each batch of imports. EditorApplication.projectChanged is no word for it:
        /// Unity does not raise it for a file imported again where it stands.
        /// </summary>
        internal static event Action<List<string>> Imported;

        /// <summary>Called by the project's one watcher of imports, on the main thread.</summary>
        internal static void AfterImports(IEnumerable<string> present, IEnumerable<string> gone)
        {
            try
            {
                if (Imported != null)
                {
                    var imported = present.ToList();
                    if (imported.Count > 0) Imported(imported);
                }
            }
            finally
            {
                // A failed preview notification must not hide prefab changes from a file write in progress.
                if (PrefabsChanged != null)
                {
                    List<string> stand = present.Where(IsPrefab).ToList(), left = gone.Where(IsPrefab).ToList();
                    if (stand.Count + left.Count > 0) PrefabsChanged(stand, left);
                }
            }
        }

        static bool IsPrefab(string path)
            => path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);

        /// <summary>Watches from here on, whatever changed before forgotten.</summary>
        internal void Start()
        {
            Changed = false;
            WritingFile = false;
            if (Watching) return;
            Watching = true;
            ObjectChangeEvents.changesPublished += ObjectsChanged;
            EditorApplication.projectChanged += ProjectChanged;
            PrefabsChanged += PrefabsImported;
            EditorSceneManager.sceneOpened += SceneOpened;
        }

        internal void Stop()
        {
            WritingFile = false;
            if (!Watching) return;
            Watching = false;
            ObjectChangeEvents.changesPublished -= ObjectsChanged;
            EditorApplication.projectChanged -= ProjectChanged;
            PrefabsChanged -= PrefabsImported;
            EditorSceneManager.sceneOpened -= SceneOpened;
        }

        public void Dispose() => Stop();

        // A scene opened meanwhile: its objects were not there to be read.
        void SceneOpened(Scene scene, OpenSceneMode mode)
        {
            if (EditorSceneManager.IsPreviewScene(scene)) return;
            Changed = true;
            if (changedRoots != null) NoteRoots(scene, 0);
        }

        // An asset made, moved, duplicated, deleted or imported meanwhile (a prefab that may hold the model).
        void ProjectChanged()
        {
            if (!WritingFile) Changed = true;
        }

        // A prefab copied into the project or changed outside the editor while the file is written: no asset event names it.
        void PrefabsImported(List<string> present, List<string> gone)
        {
            if (WritingFile && present.Concat(gone).Any(p => !IsTemporaryPath(p))) Changed = true;
        }

        // A change of an asset, or of an object in an open scene.
        void ObjectsChanged(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length && (!Changed || changedRoots != null); i++)
            {
                if (changedRoots != null && stream.GetEventType(i) == ObjectChangeKind.UpdatePrefabInstances) NoteInstances(ref stream, i);
                Changed |= IsAssetChange(stream.GetEventType(i)) ? !(WritingFile && Temporary(ref stream, i)) : InOpenScene(ref stream, i);
            }
        }

        // The instances of an open scene that follow a prefab changed meanwhile.
        void NoteInstances(ref ObjectChangeEventStream stream, int i)
        {
            stream.GetUpdatePrefabInstancesEvent(i, out var e);
            if (!e.scene.IsValid() || EditorSceneManager.IsPreviewScene(e.scene)) return;
            var updated = e.UpdatedIds();
            for (int at = 0; at < updated.Length; at++) NoteRoots(e.scene, updated[at]);
        }

        static bool IsAssetChange(ObjectChangeKind kind)
            => kind == ObjectChangeKind.CreateAssetObject || kind == ObjectChangeKind.ChangeAssetObjectProperties
            || kind == ObjectChangeKind.DestroyAssetObject || kind == ObjectChangeKind.UpdatePrefabInstances;

        // An asset event of one of the write's temporary copies, which do not count.
        bool Temporary(ref ObjectChangeEventStream stream, int i)
        {
            GUID guid;
            switch (stream.GetEventType(i))
            {
                case ObjectChangeKind.CreateAssetObject: { stream.GetCreateAssetObjectEvent(i, out var e); guid = e.guid; break; }
                case ObjectChangeKind.ChangeAssetObjectProperties: { stream.GetChangeAssetObjectPropertiesEvent(i, out var e); guid = e.guid; break; }
                case ObjectChangeKind.DestroyAssetObject: { stream.GetDestroyAssetObjectEvent(i, out var e); guid = e.guid; break; }
                default: return false;
            }
            if (temporary.Contains(guid)) return true;
            if (!IsTemporaryPath(AssetDatabase.GUIDToAssetPath(guid.ToString()))) return false;
            temporary.Add(guid);
            return true;
        }

        static bool IsTemporaryPath(string assetPath)
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            => FbxChannelWrite.IsTemporary(assetPath);
#else
            => false;
#endif

        bool InOpenScene(ref ObjectChangeEventStream stream, int i)
        {
            Scene scene;
            // The object that changed. 0: no one object that is still there, so any of the scene may have.
            int of = 0;
            switch (stream.GetEventType(i))
            {
                case ObjectChangeKind.ChangeScene: { stream.GetChangeSceneEvent(i, out var e); scene = e.scene; break; }
                case ObjectChangeKind.CreateGameObjectHierarchy: { stream.GetCreateGameObjectHierarchyEvent(i, out var e); (scene, of) = (e.scene, e.SessionId()); break; }
                case ObjectChangeKind.ChangeGameObjectStructureHierarchy: { stream.GetChangeGameObjectStructureHierarchyEvent(i, out var e); (scene, of) = (e.scene, e.SessionId()); break; }
                case ObjectChangeKind.ChangeGameObjectStructure: { stream.GetChangeGameObjectStructureEvent(i, out var e); (scene, of) = (e.scene, e.SessionId()); break; }
                case ObjectChangeKind.ChangeGameObjectParent: { stream.GetChangeGameObjectParentEvent(i, out var e); (scene, of) = (e.newScene, e.SessionId()); break; }
                case ObjectChangeKind.ChangeGameObjectOrComponentProperties: { stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var e); (scene, of) = (e.scene, e.SessionId()); break; }
                case ObjectChangeKind.DestroyGameObjectHierarchy: { stream.GetDestroyGameObjectHierarchyEvent(i, out var e); scene = e.scene; break; }
                default: return false;
            }
            if (!scene.IsValid() || EditorSceneManager.IsPreviewScene(scene)) return false;
            if (changedRoots != null) NoteRoots(scene, of);
            return true;
        }

        void NoteRoots(Scene scene, int of)
        {
            var changed = of != 0 ? SessionIds.ToObject(of) : null;
            var transform = changed is GameObject gameObject ? gameObject.transform : (changed as Component)?.transform;
            if (transform != null) changedRoots.Add(transform.root.gameObject);
            else if (of == 0 && scene.isLoaded) changedRoots.UnionWith(scene.GetRootGameObjects());
        }
    }
}
