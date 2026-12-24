---
name: mesh-lab
description: Check, inspect and prepare 3D models of this Unity project with the Mesh Lab package (com.sasharx.unitymeshlab) - find broken meshes, wrong scale, UV or LOD problems in FBX files, make LODs, lightmap UVs (UV2), colliders and prefabs, for one model or a whole folder. Use when asked to check, fix, optimize, prepare or describe models, FBX files, LODs, lightmap UVs or colliders in Unity, or when asked what Mesh Lab can do.
---

# Mesh Lab

Mesh Lab is an editor package in this Unity project. It runs commands for you through one C# class in the open editor:

```csharp
SashaRX.UnityMeshLab.MeshLabAgent.Run(command, arguments)   // both strings; arguments is a JSON object
SashaRX.UnityMeshLab.MeshLabAgent.Status(run)               // how a run that takes time stands
SashaRX.UnityMeshLab.MeshLabAgent.Cancel(run)
```

Each returns a JSON object as a string. Begin with `Run("help")`: it lists the commands of the installed version, what each changes, and the jobs that only a person can do in the window. `Run("help", "{\"command\": \"prepare.preview\"}")` gives a command's arguments as a JSON Schema. Trust it over this file. With the Unity CLI the same commands are in its own list, see below.

## Reach the editor

Use the first of these the project has. All need the project open in Unity, but for the last.

1. **Unity CLI** with the package `com.unity.pipeline` in `Packages/manifest.json`. Mesh Lab's commands are in its list, in the group `meshlab`; as an MCP server (`unity mcp`) it gives them to you as well. Run it in the Unity project's folder:

   ```
   unity command meshlab describe --format json
   unity command meshlab prepare_preview --models "Assets/Props;Assets/Rocks/SM_Rock.fbx" --with "LOD;Collision" --format json
   unity command meshlab prepare_apply --preview <run> --confirm --format json
   ```

   - A command's name has `_` where this file has a dot; `help` is `describe`. Its arguments are the same; a list is one value parted by `;`.
   - A call waits for its run to end, up to `--timeout` seconds (600). After that it fails as timed out, and the run goes on: `unity command meshlab wait --run <run>` waits again, `status` asks how it stands, `cancel` stops it. When your own shell allows a call less time than that, give a shorter `--timeout`.
   - The CLI makes one call at a time. While a call waits, `status`, `cancel` and `editor_status` queue behind it and may time out unanswered. To look in on a long run, start it with a short `--timeout` (20) and ask with `status`. To stop a run whose own call still waits, end that call (Ctrl+C), or tell the person to press **Cancel** in the Mesh Lab window.
   - `--confirm` says that the person has seen the preview's files and agreed. Never pass it on your own.
   - No group `meshlab` in the list: `com.unity.pipeline` is older than 1.0.0 (its version is in `Packages/manifest.json`), or this Mesh Lab is older than these instructions. `unity command script eval "return SashaRX.UnityMeshLab.MeshLabAgent.Run(null);"` answers as `help` does. For a command with arguments write the C# to a `.cs` file outside `Assets`, for example `Temp/meshlab.cs`, and pass it with `--file`.
2. **An MCP server for Unity** that runs C# (a tool named `execute_code`, `csharp-exec`, `script eval` or the like): the same line of code.
3. **No editor open**, and the project is not open in another one:
   `Unity -batchmode -projectPath <project> -executeMethod SashaRX.UnityMeshLab.MeshLabAgent.RunBatch -meshLabCommand model.validate -meshLabArguments arguments.json -meshLabAnswer answer.json -logFile unity.log`
   without `-quit`, which is refused. Both files are looked for in the Unity project's folder, not where you start Unity: give full paths when that is elsewhere. Exit code 0: all done, 1: not all of it, 2: refused. A preview and its apply are two starts.

With none of these, tell the person what is missing. Do not edit FBX, `.meta` or `_uv2data.asset` files by hand.

## Read an answer

- `state`: `done`, `running`, `failed`, `cancelled`, `refused`. Refused means nothing ran: `error` says what to mend.
- `ok` is true only when everything asked for was done. With `ok` false and `state` done, read `not_done`, `failed`, `not_reached` and each model's `outcome`.
- `running`: wait a few seconds, then `Status(run)`. Large models take minutes. Let the editor work between two calls: never wait inside the C# you send, it would stop the run.
- `result_left_out`: the result was too long. It is whole in `file`, under `result`: search that file. A list cut short has the number of its other rows beside it, as `writes_left_out`; `findings` are the most frequent, the worst first.
- `questions`: what a person would have been asked. Each was answered with Cancel. Tell the person.
- `next`: what to do now.
- Lost the run? `Status()` with no run is the last since the scripts were loaded. The last 50 are in `Library/MeshLab/Commands`, a `.json` file each, named by date and time.

## Change models

1. `editor.status`. When a scene has unsaved changes or a prefab is open (`open_prefab`), ask the person to save and to close it before you change models.
2. `models.find`, `model.inspect`, `model.validate` to see what is there. They change nothing.
3. `prepare.preview` for the models. LODs, lightmap UVs and collision are made only when the recipe has those steps on or you ask with `"with": ["LOD", "UV2", "Collision"]`. LODs and collision are made only for a model that has none. A lightmap UV is made for every model that has none made by Mesh Lab and kept beside its FBX: one that is only in the FBX is replaced. With `uv2_kept_beside_the_fbx` false in `editor.status` that is every model, on every run, and the new UV lasts only until the model is imported again: tell the person.
4. Tell the person what would change and which files are written (`writes`, and `also`: scenes, prefabs and other assets that follow a model's new names are only there), and which models are left out and why. What a step cannot make is a warning in the `findings` of the model's `steps` (`warnings` is only their number; when the result was too long, read the findings in the `file`), also when its outcome is `nothing_to_change`. **Get their consent**: files have no Undo.
5. `prepare.apply` with the preview's `run`. When it says that something changed since, preview again and ask again.
6. Report from the answer, not from the plan: what was written (`files`), what was not done and why (`not_done`), which models were left out (`left_out_of_the_preview`, `no_recipe_takes`), where the copies of the old files are (`copies`).

Do not turn `copies` off, start `prepare.apply` without consent, or cancel an operation a person started. When something in the window is the better way, open it for the person with `window.open` and say what to press: `guide.read` has a page for every tab.
