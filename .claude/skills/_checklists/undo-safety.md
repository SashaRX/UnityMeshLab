# Checklist: undo

For a change that alters objects or components of a scene.

- [ ] `Undo.RecordObject` stands before the change, on the object that changes.
- [ ] A new parent goes through `Undo.SetTransformParent`, a new component through `Undo.AddComponent`, a removal through `Undo.DestroyObjectImmediate`.
- [ ] A new object is registered with `Undo.RegisterCreatedObjectUndo` before anything is recorded on it.
- [ ] On a prefab instance `PrefabUtility.RecordPrefabInstancePropertyModifications` follows the change.
- [ ] One press of a button is one undo step (`MeshHygieneUtility.BeginUndoGroup`).
- [ ] Raw `DestroyImmediate`, `AddComponent` and `transform.parent =` are left only on temporary objects, on objects registered as created in the same step, and in prefab contents.
- [ ] `sharedMesh` is read and assigned, never `mesh`, and an imported mesh is never written to.
- [ ] After Ctrl+Z the tab does not show a result of the undone state: it hears the change (`OnRefresh`, `Undo.undoRedoPerformed`) and marks its result stale.
- [ ] A test undoes the operation and compares the scene with the state before it.

To find candidates:

```bash
git grep -nE '\.AddComponent<|DestroyImmediate|transform\.parent = ' -- Editor/<your files>
```

## Further reading

- `unity-undo-prefab-safety/SKILL.md`
- `_checklists/prefab-safety.md`
