# Architecture

Read this first when you change Mesh Lab's code. It says which assembly holds what, how a tab is made, how long work
runs, how a mesh travels from the FBX and back, and where native code is called. The rules an agent works by are in
`CLAUDE.md` and `AGENTS.md`; the look of a tab is in [UI_GUIDELINES](UI_GUIDELINES.md).

The package is editor only (`com.sasharx.unitymeshlab`). Everything is in the namespace `SashaRX.MeshLab`.

## Assemblies

| Assembly | Folder | References |
|---|---|---|
| `SashaRX.UnityMeshLab.Core` | `Editor/Core/` | none of ours |
| `SashaRX.UnityMeshLab.Probes` | `Editor/Probes/` | Core |
| `SashaRX.UnityMeshLab.Visibility` | `Editor/Visibility/` | Core, Probes |
| `SashaRX.UnityMeshLab.Editor` | the rest of `Editor/` | Core, Probes, Visibility, Unity's FBX Exporter |
| `SashaRX.UnityMeshLab.Burst.Editor` | `Editor/Burst/` | all four, Burst, Collections |
| `SashaRX.UnityMeshLab.UnityCli.Editor` | `Editor/UnityCli/` | Editor, Core, Unity's Pipeline |

- A file in Core, Probes or Visibility never names a type of the main assembly. What it needs from there comes through a
  hook that the main assembly sets on load: `MeshLabProjectSettings` sets `ProbeSceneRules.ProjectSource`.
- `Burst.Editor` compiles only in a project with `com.unity.burst` 1.8.0 and `com.unity.collections` 2.1.0 or later. Its
  classes put their kernels into hooks (`TriangleBvhAcceleration`, `ProbeRayAcceleration`, `VisibilityRayAcceleration`,
  `ReverseUvRasterAcceleration`). Without them the C# path runs and gives the same answers.
- `UnityCli.Editor` compiles only in a project with `com.unity.pipeline` 1.0.0 or later: the commands for AI agents and
  scripts in the list of the Unity CLI ([COMMANDS.md](Agents/COMMANDS.md)).
- FBX code of the main assembly stands under `#if LIGHTMAP_UV_TOOL_FBX_EXPORTER`, defined when `com.unity.formats.fbx` is
  in the project.
- Internals are opened to the assemblies that use them and to the tests: `CoreAssemblyInfo.cs`, `ProbesAssemblyInfo.cs`
  and `VisibilityAssemblyInfo.cs`, and for the main assembly `Editor/Remesh/RemeshAssemblyInfo.cs`.
- Tests: `Tests/Editor/` (EditMode) and `Tests.Fixtures`, the components the tests need.
- `python3 Tools~/compile_check.py` builds each asmdef but Burst's as its own project, so a reach across a boundary fails
  there as it fails in Unity. The Burst assembly is compiled only by Unity;
  `UnityCli` is built against a stub of Unity's package.

## Folders under Editor/

| Folder | What is in it |
|---|---|
| `Core/` | What every assembly uses: log, progress, `UiJob`, `UiTheme`, `WholeFile`, `MeshNaming`, `TriangleBvh`, `TriangleRays`, `DisjointSet` and the other geometry basics |
| `Framework/` | The hub window (`UvToolHub`), its two rows of tabs (`HubTabGroups`), the shared state (`UvToolContext`), the tab interfaces, the canvas, the 3D view, temporary previews |
| `Guide/` | The user's guide (`Documentation~/Guide`) read and drawn beside the tab, its lessons, the frame around the control a lesson speaks of |
| `Tools/` | The tabs |
| `Ui/` | The controls a tab draws with: fields, buttons, sections, lists, trees, steps |
| `Settings/` | Project Settings ▸ Mesh Lab, and the per-user choice of the ray backend |
| `Assets/` | Every write to disk: FBX, sidecar, textures, variants, and the relink of scenes and prefabs afterwards ([FBX](Fbx/FBX.md)) |
| `Mesh/` | Work on one mesh or its hierarchy: readable copies, vertex channels, split and merge, pivot, LOD hierarchy, simplifier |
| `Geometry/` | Maths with no scene in it: UV charts, foliage proxies, hole closing for the remesh, collision helpers and presets, the GPU BVH |
| `Uv/` | UV2 Transfer: the workflow, Reverse UV, chart operations, layout topology |
| `Lod/` | The LOD generator ([LOD_GENERATOR](Lod/LOD_GENERATOR.md)) |
| `Collision/` | The collider generators and the plan of a model's collision ([COLLISION](Collision/COLLISION.md)) |
| `Remesh/` | Remesh & Bake: voxel remesh, simplify, refine, unwrap, bake ([REMESH_AND_BAKE](Remesh/REMESH_AND_BAKE.md)) |
| `Baking/` | Vertex AO and source AO bakers ([VERTEX_PAINT](Surface/VERTEX_PAINT.md)) |
| `VertexPaint/` | Per-vertex fields, blends, blurs and the layer stack ([VERTEX_PAINT](Surface/VERTEX_PAINT.md)) |
| `Foliage/` | Foliage Normals: pipeline, LOD selection, preview ([FOLIAGE_NORMALS](Surface/FOLIAGE_NORMALS.md)) |
| `Textures/` | The channel packer ([TEXTURE_PACKER](Surface/TEXTURE_PACKER.md)) |
| `Cleanup/` | The checks and fixes of the Cleanup tab |
| `Commands/` | Mesh Lab for AI agents and scripts: commands by name, JSON in and out, over the Prepare chain and a model's facts ([COMMANDS](Agents/COMMANDS.md)) |
| `Prepare/` | The chain from a model to a prefab: requirements, steps, recipes, batch run; a game's surface component on the colliders ([SURFACE_BINDING](Prepare/SURFACE_BINDING.md)) |
| `Probes/`, `Visibility/` | The calculations behind the Light Probes and Visibility tabs ([LIGHT_PROBES](Probes/LIGHT_PROBES.md), [VISIBILITY](Visibility/VISIBILITY.md)) |
| `Diagnostics/`, `Bench/` | Debug reports, captures and replays, the smoke run, the sweep and the benchmark; the order of **Tools ▸ Mesh Lab ▸ Diagnostics** (`DiagnosticsMenu`), whose items need Show Debug UI |
| `Burst/` | The Burst kernels behind the hooks |
| `UnityCli/` | The commands in the Unity CLI's list |
| `Editor/*.cs` | The transfer core (`GroupedShellTransfer`, `HierarchicalRepack`, `XatlasRepack`, `Uv0Analyzer`, `UvShellExtractor` and others), the native wrappers, `LodPipelineOps`, `Uv2DataAsset`, `Uv2AssetPostprocessor` |

Outside `Editor/`: `Shaders/` (compute and preview shaders), `Native~/` (C++ and Rust sources), `Plugins/` (their builds),
`Tools~/` (checks for CI and benches outside Unity), `Tests/`.

## A tab

A tab is a class that Mesh Lab finds by itself:

```csharp
[MeshLabTool("my_tool", MeshLabLibraries.Geometry)]
internal sealed class MyTool : MeshLabTab
{
    public override string ToolName => "My Tool";
    public override string ToolId => "my_tool";     // the same id as in the attribute
    public override int ToolOrder => 70;            // its place among the tabs HubTabGroups does not name
    public override void OnDrawSidebar() { }
}
```

- `MeshLabModuleRegistry` (`Framework/MeshLabModules.cs`) takes every type derived from `IUvTool`. The attribute names
  the libraries the tab calls. The list of ids is `MeshLabLibraries` in the same file; the registry adds `mesh_view` (the
  shared 2D and 3D view) by itself to every tab that is not an `IUvToolFullWindow`.
- Where a tab stands is said by `Framework/HubTabGroups.cs`: its group in the window's first row, its place in the second,
  its job in the user's words, and whether its canvas opens in UV. A tab of ours is added there; one that a project added
  comes last, in the group **Other**. The tab's page in the guide, in both languages, is part of the tab
  (`Tools~/check_guide.py` holds its labels against the code).
- A library can need others (`UvTransfer` needs `Uv`, `Assets` and `Simplification`). Turning one off therefore also takes
  out the tabs that reach it through another library and never named it. A tab without the attribute is left out without a
  line in the log. Two tabs with one id are both left out, and one whose constructor or activation throws is too; the log
  names each.
- The user turns tabs off in Project Settings ▸ Mesh Lab ▸ **Tabs Shown** and libraries under **Debug ▸ Shared Libraries**;
  the hub's **Settings** button opens the page. A tab turned off leaves its libraries on for the others. The setting is the
  project's, has nothing to do with Show Debug UI, and takes no code out of the assembly.
- Tabs never call each other: shared work goes into a library, and so does a type that a library and a tab share.
- `Tools~/check_tool_dependencies.py` (CI) refuses a tab without the attribute, any code that names another tab's class,
  and code outside `Editor/Tools/` that uses a top-level type declared there. It does not check that the libraries listed
  are the ones the tab calls: that is for the review.
- `MeshLabTab` gives `Context`, `Canvas`, `Repaint`, `Later`, `Run(job)`, `LoadPreferences` / `SavePreferences`, and the
  gate through which the hub sees a busy tab. `OnActivated` and `OnDeactivating` are called as the tab is shown and left.
  Leaving a tab never stops its work; closing the window does (`OnClosing`). `OnRefresh` tells a tab that the model changed,
  also a tab at work behind the shown one.
- The tab's drawing goes through `Editor/Ui/`. A tab listed in `Tests/Editor/UiMigratedTabsTests.cs` fails the test when
  it draws a colour or a size of its own. Drawing only draws: no scan of the scene or the project in `OnGUI`.

What a tab adds to the hub it says by an interface of `Framework/IUvTool.cs`:

| Interface | What it says |
|---|---|
| `IUvToolFullWindow` | No canvas: Start, Texture Packer, Light Probes, Visibility, Prepare |
| `IUvTool3D`, `IUvTool3DInput`, `IUvToolUvContent` | Its own content, and its own input, in the 3D view and on the canvas |
| `IUvToolPreviewLod` | It follows the hub's LOD row where it has a choice of level of its own |
| `IUvToolRightSidebar`, `IUvToolMeshPanel` | A column at the right of the canvas |
| `IUvToolFbxExport`, `IUvToolSave`, `IUvToolOwnSave` | What the save buttons at the foot write and in which words, or that the tab has a save of its own ([FBX](Fbx/FBX.md)) |
| `IUvToolAssetLifecycle` | It is called before and after a write of files |
| `IUvToolUnsaved`, `IUvToolWorkRoot` | It holds work that is only in memory, and on which object |
| `IUvToolModelPick` | It works on one of an object's models at a time: the Target fold's Model rows are the choice (reStruct) |
| `IUvToolUndo` | Its settings are steps of Unity's Undo |
| `IUvToolBusy`, `IUvToolBackground`, `IUvToolOwnWork` | It has work in flight, for its button and the strip at the bottom. `MeshLabTab` implements all three |
| `IUvToolWindowPreferences`, `IUvToolRestoreWindowPreferences` | It keeps settings of its own with the window's |
| `IUvToolDebugOnly` (in `Diagnostics/DebugUi.cs`) | It is hidden while Show Debug UI is off |

`LightmapTransferTool` (UV2 Transfer, over `UvTransferWorkflow`), `CleanupTool` and `PrefabBuilderTool` (LOD Setup) implement
`IUvTool` directly. They are older than `MeshLabTab`. Two more classes are not named as their tabs are: `PivotTool` is
reStruct, `VertexColorBakingTool` is Baking.

## Long work

Unity's main thread is never held. A tab's long operation is a `UiJob` (`Core/Ui/UiJob.cs`), made of stages:

- `OnWorker`: a worker thread, over arrays read before. No Unity object is touched there.
- `InSlices`: the main thread, a few steps a frame, about 8 ms at a time. For reads of meshes, scene edits, imports.
- `AtOnce`: one call of Unity that cannot be split.

One job runs at a time; `UiJob.BusyReason` is the reason on every button that would start another. Progress and **Cancel**
stand in the strip at the bottom of the window. What a job saves it saves in its last stages, each file whole or not at
all (`WholeFile`), so a cancelled job leaves nothing half done.

A watchdog ends a stage that hangs: a worker with no sign of life for its `stallSeconds` (300 by default) fails the job, a
main-thread step over 0.05 s is named in the log. A worker that ignores Cancel for 5 s is left behind and never killed: it
may hold a native library's state.

A background preview is no job. It is stepped from the editor's update with a worker for the calculation, and a newer
change drops the older run. LOD Gen's goes through `PreviewWork`; Collision (`PreviewStep`) and Visibility's places
(`VisibilityPlacePreview.Step`) have a stepper of their own. LOD Gen's and Collision's show in the strip as the tab's own
work (`IUvToolOwnWork`). Visibility reads where the player walks as a `UiJob`, in the strip like any other; laying the
places out after it is the background step, and it does not show there. The reads for a tab's picture in the 3D view (Remesh & Bake, Foliage
Normals, Baking) share one small budget per frame through `UiPreviewScheduler`.

`Tools~/check_main_thread.py` (CI) refuses calls that hold the editor. `Tools~/main_thread_holds.txt` lists the places that
may, each with its reason; the list only shrinks. Work put off past the current event goes through `UiLater.Run`:
`EditorApplication.delayCall` does not run while Unity's window is out of focus.

## A mesh from the FBX and back

1. **Selection.** The hub follows the Hierarchy's selection until a tab holds work that is in no file yet (`IUvToolUnsaved`).
   Then the model stays, a line under the tabs offers to go back to it or to drop the work, and Unity asks before the window
   closes (`UvToolHub.Model.cs`). A button that would read the model again takes `UvToolContext.ModelKeptBy` as its reason to
   be off. The hub gives a LODGroup to `UvToolContext.Refresh` and a renderer without one to `RefreshStandalone`. They make one `MeshEntry` per
   renderer. `fbxMesh` is the imported mesh and is never changed. `originalMesh` is the working copy. `sceneEditMesh` is an
   edit made with Undo (Cleanup's, a reduced LOD0), and `Baseline` is that edit or else the import. `repackedMesh` and
   `transferredMesh` are the results of UV2 Transfer.
2. **Reading.** An import with Read/Write off is read through `MeshAccess.Readable`, which makes a hidden copy. The
   importer's setting is not touched.
3. **Working.** Results are shown by swapping meshes on the scene's renderers. `RestoreWorkingMeshes` puts the originals back
   and destroys the copies when another model is shown, on an Undo and when the window closes. An Undo that was only a tab's
   own setting (`IUvToolUndo`) leaves the model as it is. `SceneEditRegistry` keeps the link from an edit to its import
   across a script reload.
4. **Saving UV2 without the FBX.** With Sidecar UV2 Mode on, UV2 Transfer's **Save UV2 (Sidecar)** stores the result in the
   sidecar, `<model>_uv2data.asset` beside the FBX (`SidecarStore`, `Uv2DataAsset`), and reimports. `Uv2AssetPostprocessor`
   puts the UV2 on the imported mesh, on this and on every later import. The sidecar also holds collision hulls, collision
   placed at the root and tool settings. That class is compiled only with the define that turning the mode on puts into the
   Player Settings (`PostprocessorDefineManager`), so a project without sidecars has nothing of ours in its models' import.
   With the mode off the tab saves into the FBX, and **Try UV2 on the Model** puts the UV2 on the meshes after one import
   (`Uv2ForOneImport`).
5. **Saving into the FBX.** The footer's **Overwrite FBX** and **Export New FBX** go through `MeshAssetOperations` to
   `FbxExport`. The FBX document itself is edited through the FBX SDK: `FbxChannelWrite` for UVs, normals and colours,
   `FbxStructureWrite` for LOD levels, collision and changed faces. What was not edited stays as it was in the file. A
   rebuild through Unity's exporter runs only when the edit is refused and the user agrees to it. Remesh writes a new
   model through that exporter too: `FbxExport.ExportFile` is the one place that calls `ModelExporter`.
6. **After the write.** The file is swapped in whole, reimported, and the scene is linked to the new meshes. A write
   answers with an `FbxWriteOutcome` (not written, unchanged, written, written without an import setting it needs).

Tabs never call `ModelExporter` and never open a `Uv2DataAsset` themselves.

## Native code

| Library | Source | Called by |
|---|---|---|
| `xatlas-unity` | `Native~/xatlas-unity-bridge.cpp`, `Native~/src/` | `XatlasNative` (pack and unwrap: one session at a time in the process), `MeshoptNative` (simplify, optimise), `MeshSimplifier` (simplify bare geometry, for Remesh & Bake), `ConvexDecompNative` (CoACD, V-HACD), `RemeshNative` (voxel remesh, unwrap), `ReverseUvOccupancySearch`, `MeshGeometry` |
| `meshlab-rays` | `Native~/src/meshlab_rays.cpp`, `Native~/src/rays/` | `TriangleRays` ([NATIVE_RAYS](Native/NATIVE_RAYS.md)); `TriangleBvh` where it does not load |
| `meshlab_foil` | `Native~/foil/` (Rust) | `FoilNative`, for the Foil unwrap of Remesh & Bake |

What happens with a binary that is missing or older than the code differs by the caller:

| Caller | With an old or a missing binary |
|---|---|
| `RemeshNative`, `FoilNative` | Compare the version the library reports and refuse with a message that says what to install |
| The LOD generator | Asks `meshoptConstraintVersion` in `LodReducer.NativeReady` and refuses with the reason |
| `TriangleRays` | Falls back to `TriangleBvh`; the log only says that the rays are managed |
| `ReverseUvOccupancySearch`, `MeshGeometry` | Fall back to C# without a word |
| `XatlasNative`, `ConvexDecompNative` | Check no version. A missing export ends in an `EntryPointNotFoundException`, which some callers catch: without CoACD a part goes to V-HACD, without the stop call a pack runs to its end after Cancel |

The binaries in `Plugins/` are built by the **Build Native Libraries** workflow and committed. A local CMake build copies
its result into `Plugins/` unless `MESHLAB_COPY_PLUGINS` is off.

## Known debts

What is left open of the December 2026 audit of the code, checked again on 23 December 2026:

- **Transfer core.** 44 files, about 30,600 lines, stand in the root of `Editor/`. Moving them needs their `.meta` files
  moved along, and no other change in the same pull request.
- **Mesh work inside tabs.** `NormalizeHierarchy`, `GroupMeshChildrenByMaterial` and `NormalizeChildScales` are methods of
  `PrefabBuilderTool` (LOD Setup); hull reports and convex or simplified colliders are made in `CollisionMeshTool`. They
  belong in `Mesh/` and `Collision/`, where a test can reach them without a window.
- **Libraries that name the hub.** `TextureChannelPackerWindow` and `MeshLabProjectSettingsPage` call static methods of
  `UvToolHub`. `CheckerTexturePreview`, `UvTransferWorkflow` (`UvTransferWorkflow.MeshParts.cs`) and
  `TransferDiagnosticCommands` look for its open window by type.
- **Small copies.** About 14 private 2-D cross products and several triangle areas differ in precision or sign: each caller
  must keep its own meaning when they are joined. `ShellFillSeams` welds positions by value, `MeshGeometry.WeldPositions`
  by bits, which tells -0 from +0. `VisibilityCellHashes` has its own `Finite`. `"_LOD" + n` is put together by hand in a
  few places beside `MeshNaming.LodName`.
- **Drawing.** `UvToolHub.cs` still has colours of its own for the strip at the bottom, the dividers and the switches in the
  canvas.

One result of that audit is worth remembering: Unity's hash of a `Vector3` collides on lattices. 100,000 points on a 0.5 m
lattice gave 4,620 distinct hashes, and the comparer `ExactVector3Comparer` took a weld from 405 ms to 77 ms (.NET 8). Every
`Dictionary` or `HashSet` keyed by `Vector3` takes that comparer.
