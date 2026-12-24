// ChangeWatch.cs — whether an open scene or the project changed while a job reads who uses a model and writes the
// model's file. The editor runs between the job's steps: an object moved meanwhile would be put back where it was read, one
// made meanwhile would not be kept in place. A job looks at Changed before the step it cannot take back, and stops there.
//
// Not counted: the contents of the prefabs a read loads (they stand in preview scenes) and, while the file is written
// (WritingFile), the temporary copies the write imports.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed class ChangeWatch : IDisposable
    {
        /// <summary>Whether something changed since <see cref="Start"/>; holds its answer after <see cref="Stop"/>.</summary>
        internal bool Changed { get; private set; }

        internal bool Watching { get; private set; }

        /// <summary>
        /// While the file is written: the write's own temporary imports change the project, so only the asset events,
        /// which name their asset, tell a change of the user's from them.
        /// </summary>
        internal bool WritingFile { get; set; }

        // The temporary copies seen while the file is written, by GUID: one deleted has no path left to tell it by.
        readonly HashSet<GUID> temporary = new HashSet<GUID>();

        /// <summary>Watches from here on, whatever changed before forgotten.</summary>
        internal void Start()
        {
            Changed = false;
            WritingFile = false;
            if (Watching) return;
            Watching = true;
            ObjectChangeEvents.changesPublished += ObjectsChanged;
            EditorApplication.projectChanged += ProjectChanged;
        }

        internal void Stop()
        {
            WritingFile = false;
            if (!Watching) return;
            Watching = false;
            ObjectChangeEvents.changesPublished -= ObjectsChanged;
            EditorApplication.projectChanged -= ProjectChanged;
        }

        public void Dispose() => Stop();

        // An asset made, moved, duplicated, deleted or imported meanwhile (a prefab that may hold the model).
        void ProjectChanged()
        {
            if (!WritingFile) Changed = true;
        }

        // A change of an asset, or of an object in an open scene.
        void ObjectsChanged(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length && !Changed; i++)
                Changed = IsAssetChange(stream.GetEventType(i)) ? !(WritingFile && Temporary(ref stream, i)) : InOpenScene(ref stream, i);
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

        static bool InOpenScene(ref ObjectChangeEventStream stream, int i)
        {
            Scene scene;
            switch (stream.GetEventType(i))
            {
                case ObjectChangeKind.ChangeScene: { stream.GetChangeSceneEvent(i, out var e); scene = e.scene; break; }
                case ObjectChangeKind.CreateGameObjectHierarchy: { stream.GetCreateGameObjectHierarchyEvent(i, out var e); scene = e.scene; break; }
                case ObjectChangeKind.ChangeGameObjectStructureHierarchy: { stream.GetChangeGameObjectStructureHierarchyEvent(i, out var e); scene = e.scene; break; }
                case ObjectChangeKind.ChangeGameObjectStructure: { stream.GetChangeGameObjectStructureEvent(i, out var e); scene = e.scene; break; }
                case ObjectChangeKind.ChangeGameObjectParent: { stream.GetChangeGameObjectParentEvent(i, out var e); scene = e.newScene; break; }
                case ObjectChangeKind.ChangeGameObjectOrComponentProperties: { stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var e); scene = e.scene; break; }
                case ObjectChangeKind.DestroyGameObjectHierarchy: { stream.GetDestroyGameObjectHierarchyEvent(i, out var e); scene = e.scene; break; }
                default: return false;
            }
            return scene.IsValid() && !EditorSceneManager.IsPreviewScene(scene);
        }
    }
}
