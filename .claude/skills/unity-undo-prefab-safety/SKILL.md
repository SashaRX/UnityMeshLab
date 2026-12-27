---
name: unity-undo-prefab-safety
description: ALWAYS invoke this skill when code modifies a Unity scene GameObject, Component, prefab asset or prefab instance override, or when using Undo, PrefabUtility, PrefabStage or EditorUtility.SetDirty. Covers which call records what, the order around prefab instances, one undo step per action, edits inside a prefab asset through EditTargetWrite, and temporary meshes. The mandatory sequence is Undo.RecordObject BEFORE the change and PrefabUtility.RecordPrefabInstancePropertyModifications AFTER it on a prefab instance.
paths: ["**/Editor/**/*.cs"]
---

# unity-undo-prefab-safety

Rules for making every change of a scene undoable and every edit of a prefab safe. Imports, moves and FBX writes: `unity-assetdatabase-tools`.

## Which object is being changed

| What | How | Undo |
|---|---|---|
| An object of an open scene, or of a prefab open in Prefab Mode | `Undo.RecordObject`, then the change | Yes |
| A prefab instance in a scene (its override) | the same, then `PrefabUtility.RecordPrefabInstancePropertyModifications` | Yes |
| A prefab asset on disk | its loaded contents, saved: `EditTargetWrite.Run` in a tab | No: the button's text says so |

A tab that lets the user choose the level (this instance, the variant, the base prefab) writes its edit once, against a root and a map, and hands it to `EditTargetWrite.Run`. That runs it on the scene with Undo or in the prefab's contents.

## What `Undo.RecordObject` does not record

`Undo.RecordObject(obj, name)` records the serialized fields of one object. These have calls of their own:

| Change | Call |
|---|---|
| another parent | `Undo.SetTransformParent(child, parent, name)` |
| order among siblings | `Undo.RegisterFullObjectHierarchyUndo(root, name)` before it |
| a new component | `Undo.AddComponent<T>(go)` |
| a new object | `Undo.RegisterCreatedObjectUndo(go, name)` right after it is made |
| an object or component removed | `Undo.DestroyObjectImmediate(obj)` |
| the contents of a mesh | `Undo.RegisterCompleteObjectUndo(mesh, name)` |

A new object is registered before anything else is recorded on it. Components added to it before that go with it.

## Order

```csharp
Undo.RecordObject(filter, "Assign Mesh");                               // before the change
filter.sharedMesh = mesh;
if (PrefabUtility.IsPartOfPrefabInstance(filter))
    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);    // after it
```

Recorded after the change, the undo holds the changed state. Without the last call the override of a prefab instance is lost when the scene is loaded again. A change made through `SerializedObject.ApplyModifiedProperties` does both by itself.

## One action, one undo step

```csharp
using (MeshHygieneUtility.BeginUndoGroup("Weld Meshes"))
{
    foreach (var filter in filters)
        Replace(filter);
}
```

One press of a button is undone by one Ctrl+Z. An operation that spreads over several frames as a job makes its scene changes in its last stage, in one step, so that a Cancel before it leaves the scene as it was.

## Prefab assets

`EditTargetWrite.Run` loads the contents, maps the scene's objects to them, runs the edit, saves when something changed and unloads. In code that has no scene object the pattern is

```csharp
var contents = PrefabUtility.LoadPrefabContents(path);
try
{
    if (Edit(contents))
    {
        PrefabUtility.SaveAsPrefabAsset(contents, path, out bool saved);
        if (!saved) throw new InvalidOperationException($"'{path}' could not be saved.");
    }
}
finally { PrefabUtility.UnloadPrefabContents(contents); }
```

- `LoadPrefabContents` and `SaveAsPrefabAsset` import on the main thread. A new place needs its line in `Tools~/main_thread_holds.txt`. `PrefabUtility.EditPrefabContentsScope` does the same work and saves even when nothing changed.
- Never change what `AssetDatabase.LoadAssetAtPath<GameObject>` returns.
- Loaded contents are not in Undo's history, so objects in them are destroyed at once and not through `Undo`: `EditTargetWrite.Destroy` picks the right one for an edit that runs on both.
- The contents of a variant are an instance of its base: a value set there is recorded with `RecordPrefabInstancePropertyModifications` too, or it may be missing from the saved variant.
- A prefab that is open in Prefab Mode is edited there, not on disk behind the user's back: ask `PrefabStageUtility.GetCurrentPrefabStage()`, which is null outside Prefab Mode.
- An instance made to be saved as a prefab is destroyed in a `finally`.

## Meshes

- `sharedMesh`, never `MeshFilter.mesh`: in edit mode it makes a copy that nobody destroys.
- The mesh of an imported model is never changed. Copy it, change the copy, assign the copy with Undo. For a mesh of the model shown in the window `MeshHygieneUtility.PrepareWritable` does this, a mesh that other renderers share included; a fix of many meshes goes through `MeshEditBatch`, a copy a step of the job and all of them put in place in its last step.
- A mesh the package made (a working copy, a preview, a stage's result) is destroyed when it is replaced or its owner goes, unless a scene object, an asset or an undo step still uses it.
- `RestoreWorkingMeshes()` runs before the LODGroup context is cleared or changed: until then the scene's renderers show working meshes.

## `SetDirty` and `MarkSceneDirty`

`EditorUtility.SetDirty(asset)` marks an asset for saving and records no undo; it stands beside `Undo.RecordObject`, not instead of it. `EditorSceneManager.MarkSceneDirty` is needed only for a change that `RecordObject` did not see.

## Further reading

- `_checklists/undo-safety.md`, `_checklists/prefab-safety.md`
- `_shared/anti-patterns.md` (items 1 to 5, 14, 15)
