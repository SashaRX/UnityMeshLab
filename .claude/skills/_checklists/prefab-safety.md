# Checklist: prefabs

For a change that edits a prefab asset, a prefab instance, or an object in Prefab Mode.

- [ ] It is clear which of the three is edited, and the button says it. An edit of a prefab asset is not undone by Ctrl+Z.
- [ ] A tab edits through `EditTargetWrite.Run`, a Prepare step through its `PrepareContext`. The tab or step does not load the prefab itself.
- [ ] Objects are matched between the instance and the contents by Unity's prefab link, never by name.
- [ ] `LoadPrefabContents` has its `UnloadPrefabContents` in a `finally`, and the prefab is saved only when the edit changed something.
- [ ] The result of `SaveAsPrefabAsset` is checked.
- [ ] Nothing loaded with `LoadAssetAtPath<GameObject>` is changed.
- [ ] A prefab open in Prefab Mode is edited in its stage, or the operation says why it cannot run.
- [ ] A temporary instance is destroyed in a `finally`.
- [ ] A change on an instance, also inside a variant's contents, is recorded with `RecordPrefabInstancePropertyModifications`.
- [ ] A new load or save has its line in `Tools~/main_thread_holds.txt`.

## Further reading

- `unity-undo-prefab-safety/SKILL.md`
- `_checklists/undo-safety.md`
