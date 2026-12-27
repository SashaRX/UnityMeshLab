---
name: unity-assetdatabase-tools
description: ALWAYS invoke this skill when code touches AssetDatabase, AssetImporter, AssetPostprocessor or .meta files, writes an asset or an FBX, or imports, moves, copies or deletes assets. Covers which writer of Editor/Assets to use, one import pass for many files, what may hold Unity's main thread, and import marks that also work in Unity's import workers. Do not call AssetDatabase.Refresh, do not use File.Move or File.Delete on an asset the project keeps, do not add a second model postprocessor.
paths: ["**/*AssetPostprocessor*.cs", "**/*Importer*.cs", "**/Editor/Assets/*.cs"]
---

# unity-assetdatabase-tools

Imports, writes and postprocessors. Two facts decide most of it. Unity imports on the main thread and has no asynchronous form, so every import is a moment the editor stands still. And with Parallel Import on, models are imported in other processes, where the editor's static fields are empty.

Scene and prefab edits: `unity-undo-prefab-safety`.

## Use the writer that exists

| To write | Through |
|---|---|
| anything in an FBX | `FbxExport` and what it delegates to; never `ModelExporter` or an FBX document from a tool |
| the `_uv2data.asset` sidecar | `SidecarStore` |
| a texture | `TextureAssets` |
| any other file the user keeps | `WholeFile`: a temporary file beside the target, swapped in when complete |

To import again after a sidecar or an import setting changed: `ModelReimport.Start` (a job, all models in one pass). For a save of several FBX files: `ModelImportBatch`, which writes them all first, imports them together, and can still take the files back until the import begins.

## The main thread

`Tools~/check_main_thread.py` (CI) refuses a new `AssetDatabase.Refresh`, `ImportAsset`, `SaveAndReimport`, `LoadPrefabContents`, `SaveAsPrefabAsset`, `ModelExporter` call, `FindAssets`, `GetDependencies`, `GetAllAssetPaths`, `CollectDependencies`, `SaveAssets` and every modal progress bar. `Tools~/main_thread_holds.txt` lists the places that stay, each with its reason. Its rules:

- An import is one step of a `UiJob`, never inside a loop of a step, and once per written file. The imports queued in one `AssetEditingScope` (below) count as one.
- Import the path that was written. `Refresh` imports whatever else changed in the project.
- `importer.SaveAndReimport()` runs every postprocessor of the project. Set all the settings first, compare them with what is there, and import only when one differs.
- A temporary copy is not imported where a read of the file would do. Reading and editing a file is work for a worker; only the import is the main thread's.
- A project scan names what bounds it: a type and a folder, one asset, a step per asset. It is never in `OnGUI`, and moving it to a button does not make it short.

## Many files, one pass

```csharp
using (new AssetDatabase.AssetEditingScope())
{
    foreach (string path in paths)
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
}
```

- Imports wait until the scope ends and then run together, in Unity's import workers when Parallel Import is on.
- For models use `ModelImportPass.Run`: the scope, named as Unity's own call in a job's log, with a lone model imported in the editor itself. A deletion or a new folder belongs in the same pass, since each such call outside one is a refresh of its own.
- Inside the scope `LoadAssetAtPath` gives the state from before it. Read first, load the results after it.
- The scope opens and closes in one step of a job. Left open over a `yield`, it stops every import of the editor meanwhile.
- One failed import must not end the pass: catch it per file, report it, go on (`ModelReimport` shows how).
- `StartAssetEditing` without the scope needs its `StopAssetEditing` in a `finally`; a missed one leaves the editor unable to import.

## Move, rename, copy, delete

`AssetDatabase.MoveAsset`, `RenameAsset`, `CopyAsset`, `DeleteAsset`. The first two return an error text (empty when it went well), the last two a `bool`: check it. `File.Move` or `File.Delete` on an asset leaves its `.meta` behind, and with it the GUID that scenes and prefabs refer to.

`System.IO` is right for what is no asset of the project: files under `Library/`, temporary files, and the atomic swap inside `FbxExport` and `WholeFile`, which replaces a file's content and keeps its `.meta`.

Paths are relative to the project, with forward slashes and the extension.

## Postprocessors

`Uv2AssetPostprocessor` is the one postprocessor that takes part in the import of models, and only in a project with sidecars: it is compiled as one with the define `MESHLAB_SIDECAR_IMPORT` (`PostprocessorDefineManager`). Do not add another, and never a method for models or textures outside that define: Unity then imports every model of every project that installs the package (`ModelImportStepTests` fails). `OnPreprocessAsset` is the one callback of an import that costs nothing. A higher `GetVersion()` does the same in every project with sidecars. Raise the version only when a replayed sidecar would come out differently, at most once per release.

- What the editor has to tell the next import of a model goes through `ImportMarks` (a file under `Library/`), not through a static set: a static set is empty in an import worker, and the import then runs as if nothing had been said.
- A mark is taken by the import it was made for, or by its owner in a `finally`. A mark left behind changes some later import.
- Do not start an import from `OnPreprocessModel` or `OnPostprocessModel`. Note the path under `Library/` and act in the main editor once its imports are over (`PrepareOnImport`).
- With the define missing nobody takes a mark. What a project without sidecars needs on a mesh after its import goes through `Uv2ForOneImport`, in the main editor.
- `OnPostprocessAllAssets` adds nothing to an asset's import, so a watcher made of it alone (`PrepareOnImportWatcher`) costs no reimport. Keep it to noting paths; the work comes later, as a job.
- A mesh in `OnPostprocessModel` is not cleared with `mesh.Clear()` and not uploaded with `UploadMeshData()`. The comments in `Uv2AssetPostprocessor` say what goes wrong.

## Further reading

- `_checklists/batch-safety.md`
- `_shared/anti-patterns.md` (items 6 to 10)
