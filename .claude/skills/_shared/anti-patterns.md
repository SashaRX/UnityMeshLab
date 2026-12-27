# Anti-patterns

Every entry is a symptom, a root cause and a fix. The skills refer to entries by number: a new one goes to the end, a removed one leaves its number unused. Keep entries short; explanations belong in the SKILL.md.

## Undo and prefab pitfalls

**1. `Undo.RecordObject` on reparenting silently fails.**
Root cause: `RecordObject` only records serialized property deltas; transform parent changes require `RegisterFullObjectHierarchyUndo` or `Undo.SetTransformParent`.
Fix: use `Undo.SetTransformParent(child, newParent, "Reparent")` for parenting operations.

**2. `AddComponent<T>()` recorded with `RecordObject` is lost on undo.**
Root cause: `RecordObject` does not capture component creation.
Fix: use `Undo.AddComponent<T>(gameObject)`; it records the creation atomically.

**3. Prefab instance override changes are not serialized.**
Root cause: `RecordObject` alone marks the object dirty but does not mark the override on the prefab instance.
Fix: call `Undo.RecordObject(obj, name)` first, mutate, then `PrefabUtility.RecordPrefabInstancePropertyModifications(obj)`. Both calls, in that order, for every instance edit.

**4. `DestroyImmediate` inside a batch is unundoable.**
Root cause: `Object.DestroyImmediate` bypasses the undo system.
Fix: use `Undo.DestroyObjectImmediate(obj)` for scene objects; raw `DestroyImmediate` is for temporary objects and for a prefab's loaded contents, where undo does not apply.

**5. `RegisterCreatedObjectUndo` called after subsequent `RecordObject` entries loses the prior state.**
Root cause: the create-undo entry is inserted at the current group head; later `RecordObject` entries are orphaned across the group boundary.
Fix: call `Undo.RegisterCreatedObjectUndo(obj, name)` immediately after creation, before any further modification.

## AssetDatabase pitfalls

**6. `File.Move` / `File.Delete` on a Unity asset orphans the `.meta` file and breaks GUID links.**
Root cause: GUID-to-path resolution uses the sibling `.meta` file, which direct filesystem ops leave behind.
Fix: always use `AssetDatabase.MoveAsset`, `AssetDatabase.RenameAsset`, `AssetDatabase.CopyAsset`, `AssetDatabase.DeleteAsset`.

**7. `StartAssetEditing` without paired `StopAssetEditing` locks the editor.**
Root cause: the counter is reference-counted; unreleased increments prevent the asset pipeline from draining.
Fix: `using (new AssetDatabase.AssetEditingScope())`; a manual `StartAssetEditing` only with its `StopAssetEditing` in a `finally`.

**8. Querying `AssetDatabase.LoadAssetAtPath` between Start/Stop returns stale or null.**
Root cause: imports are deferred until `StopAssetEditing`; query APIs see pre-batch state.
Fix: do all queries before entering the batch, or split the batch around the query.

**9. `AssetDatabase.Refresh()` after writing a file.**
Root cause: `Refresh` scans the project and imports whatever changed in it, with the editor held meanwhile; in a loop it does so every time.
Fix: import the written paths, several in one `AssetEditingScope`. CI refuses a new `Refresh`.

**10. A static field that tells the postprocessor something.**
Root cause: with Parallel Import on, a model is imported in another process, where the field is empty.
Fix: a mark in a file under `Library/` (`ImportMarks`), taken away by the import or by its owner.

## Serialization pitfalls

**11. `serializedObject.Update()` called mid-modification discards unapplied changes.**
Root cause: `Update()` copies the target back into the serialized object, overwriting in-progress edits.
Fix: call `Update()` exactly once at the top of `OnInspectorGUI` and `ApplyModifiedProperties()` exactly once at the bottom.

**12. `ApplyModifiedProperties` forgotten.**
Root cause: serialized property writes remain in the in-memory SerializedObject but never reach the target.
Fix: end every `OnInspectorGUI` and every `PropertyDrawer.OnGUI` with `ApplyModifiedProperties()`, or `EndProperty()` for drawers.

**13. Direct mutation of `target` / `targets` inside a CustomEditor.**
Root cause: direct field writes bypass undo and prefab override recording.
Fix: always edit via `serializedObject.FindProperty(...)` and `ApplyModifiedProperties()`.

**14. `MeshFilter.mesh` in edit mode leaks a cloned mesh every access.**
Root cause: `mesh` auto-clones the shared asset for the caller; the clone is never destroyed.
Fix: use `sharedMesh` in editor code; a copy is made with `Object.Instantiate` and destroyed by whoever made it.

**15. Editing `sharedMesh` mutates the asset for all instances.**
Root cause: `sharedMesh` is the authored asset; modifications persist across the project.
Fix: change a copy and assign it with Undo (`MeshHygieneUtility.PrepareWritable` for a mesh of the shown model, `MeshEditBatch` for many).

## Packaging pitfalls

**16. `Samples/` without a trailing tilde ships into consumer compilation.**
Root cause: folders without `~` suffix are imported by AssetDatabase into the consumer project.
Fix: rename to `Samples~` and declare entries in the `samples` array of `package.json`.

**17. Asmdef with both `includePlatforms` and `excludePlatforms` populated.**
Root cause: Unity accepts one of the two lists; the other must be `[]`. Both empty means every platform.
Fix: pick one and clear the other.

**18. A library that names a type of the assembly above it.**
Root cause: assembly references go one way. Runtime cannot see Editor; here Core, Probes and Visibility cannot see the main editor assembly.
Fix: move the shared code down, or let the upper assembly set a hook in the lower one on load (`ProbeSceneRules.ProjectSource`).

**19. An API newer than the package's minimum Unity version, without a gate.**
Root cause: CI runs a newer Unity than the minimum, so it compiles there and fails for a user.
Fix: `_shared/version-gates.md`.

**20. Missing `.meta` files in git.**
Root cause: `.gitignore` excludes `.meta` patterns inadvertently.
Fix: commit every `.meta` file next to its asset; `meta-check.yml` names a missing one.

## Skill-authoring pitfalls

**21. Description shorter than 80 characters.**
Root cause: terse descriptions undertrigger the skill.
Fix: include what the skill does plus a `Use when …` clause naming file extensions, API names, and domain nouns.

**22. First-person or second-person voice in description (`I can …`, `You should …`).**
Root cause: violates Anthropic's frontmatter best practice for skill descriptions.
Fix: rewrite in third person imperative (`Processes …`, `Audits …`).

**23. Frontmatter keys outside the allowed set (`version`, `keywords`, `tags`, `author`).**
Root cause: Claude.ai rejects unknown keys at validation time.
Fix: keep frontmatter to `name`, `description`, `license`, `allowed-tools`, `metadata`, plus Claude Code extensions (`when_to_use`, `paths`, `model`, `effort`, `argument-hint`, `disable-model-invocation`, `user-invocable`, `context`, `agent`, `hooks`, `shell`).

**24. SKILL.md body over 500 lines.**
Root cause: Anthropic's 5,000-token Level-2 budget is exceeded; auto-compaction truncates the body.
Fix: split overflow content into `references/` files and link from SKILL.md one level deep.

**25. Windows backslash paths in skill text.**
Root cause: breaks path resolution on Linux/macOS CI and in `raw.githubusercontent.com` URLs.
Fix: always use forward slashes.

**26. Prettier reflows single-line YAML descriptions into folded scalars.**
Root cause: Prettier wraps long YAML string values; the parser then reads a truncated prefix.
Fix: keep `.claude/skills/**/SKILL.md` in `.prettierignore`, and leave each description on one line. A colon followed by a space inside it also breaks the YAML.

**27. Time-sensitive language (`Before August 2025 use old API`).**
Root cause: the statement goes stale; Claude keeps citing outdated guidance.
Fix: say what holds now; what was before is in the changelog and in git.

**28. Descriptions too long for the listing.**
Root cause: a description is limited to 1,024 characters, and `description` + `when_to_use` is cut at 1,536 in the skill listing; past the listing's whole budget (`SLASH_COMMAND_TOOL_CHAR_BUDGET`) the descriptions of the least used skills are dropped and only their names stay.
Fix: the trigger words first, and about 500 characters at most.

**29. "ALWAYS invoke this skill" on every skill.**
Root cause: the directive form triggers more reliably than "Use when …", until every skill has it and none stands out.
Fix: keep it for the three or four skills whose rules are broken most often.

**30. A skill that repeats a document.**
Root cause: two copies drift apart, and the skill keeps teaching the old one.
Fix: the skill says what to do and names the document or the script that holds the rule.

## Further reading

- `_shared/naming-conventions.md`, `_shared/version-gates.md`
- `_checklists/undo-safety.md`, `_checklists/prefab-safety.md`, `_checklists/batch-safety.md`, `_checklists/package-release.md`
