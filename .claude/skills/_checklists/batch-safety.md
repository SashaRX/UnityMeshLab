# Checklist: imports and batches

For a change that writes or imports assets, or touches a postprocessor.

## Before the import

- [ ] The file goes through the writer that exists for it (`FbxExport`, `SidecarStore`, `TextureAssets`, `WholeFile`).
- [ ] Files are read, edited and encoded on a worker. The main thread writes and imports.
- [ ] A Cancel before the import leaves every file as it was.

## The import

- [ ] Several files are imported in one pass: `AssetEditingScope`, `ModelImportBatch` or `ModelReimport`.
- [ ] The scope opens and closes in one step of a job, with no `yield` inside.
- [ ] Nothing is loaded from the asset database inside the scope.
- [ ] No `AssetDatabase.Refresh`: the written path is imported. No modal progress bar: the strip at the bottom of the window shows the job.
- [ ] `python3 Tools~/check_main_thread.py` passes. A new line in `Tools~/main_thread_holds.txt` is for one Unity call that cannot be split, and says so.
- [ ] One file's failure is reported and does not stop the others.

## After it

- [ ] What was written is named in the log (`UvtLog.Info`).
- [ ] Scene objects that used the meshes still use them.

## Postprocessor

- [ ] No new `AssetPostprocessor` with a model or texture callback.
- [ ] What the import has to know is an `ImportMarks` entry, and it is taken away after the import, also when the import failed.
- [ ] `GetVersion()` is raised only when a model already imported would come out differently.

## Further reading

- `unity-assetdatabase-tools/SKILL.md`
- `_shared/anti-patterns.md` (items 6 to 10)
