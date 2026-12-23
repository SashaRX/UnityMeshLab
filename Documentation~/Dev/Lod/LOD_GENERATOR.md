# LOD generator

How a model's LOD levels are made (`Editor/Lod/`). The LOD Gen tab, the LOD step of Prepare (`ModelLods.cs`) and Prefab
Builder's ↻ on one level all go through it.

## What a level is

- **From the source.** Each level is reduced from LOD0 and never from the level before, so its error is measured against the
  source and does not add up.
- **Its error from the screen.** A level may move the surface by its *pixel error* (1 by default) on a screen of *Screen
  height* pixels (1,080), at the height where the level starts to show: the transition height of the level before it.
  `LodChainSettings` turns that into a distance in the mesh's units.
- **Its ratio a ceiling.** The ratio is the most triangles a level keeps. The level stops earlier where its error allows no
  more. When the ratio needs more than the error, the level may go up to *Allowance* (2 times) past it and stops there.
- **Measured.** meshoptimizer's own error is an estimate that runs short along a curved border. Each result is therefore
  measured against the source both ways, at vertices, edge middles and triangle centres (`LodDistance`). A result over its
  limit by more than 2% is made again with a tighter error, in at most six runs a level and three more for each thing let go
  below.
- **Never heavier than the one before.** A level that comes out no lighter takes the mesh of the level before, and the report
  says so.
- **Far levels drop specks.** From LOD2 on, meshoptimizer's Prune takes out small separate pieces that the error allows to go.

## What holds a level

`LodFeatures` finds what a level keeps. The level's report names what held it above its ceiling (`LodReport`).

| Feature | Kept as |
|---|---|
| Shape edges: faces that meet at more than *Shape angle* (35°) | Protected: they collapse only along the edge |
| Texture (UV0) seams, vertex colour seams (over 0.02 in a channel), borders between materials | Protected |
| Lightmap (UV2) seams | Protected with *UV2 seams* = Keep; Free lets them go, and the level needs UV2 Transfer |
| Corners, where shape edges end, branch or turn by more than the shape angle | Locked, on LOD1 only |
| Open borders | Collapse only along themselves |

A split in the normals alone, at an angle below the shape angle, holds nothing: such vertices are joined before the reduction and
their normals averaged. A vertex that two submeshes use is split first, so the reducer sees a material's border.

From *Free shape edges from* (LOD1) on, a level that shape edges alone hold above its ceiling is run again without them and
without locked corners. It is taken when it is lighter and within its allowance (twice its error by default).

**Naming what holds.** A level above its ceiling is asked by trying: one run at its error with each kind let go, then each
pair, then all, until one is lighter. One kind alone often frees nothing: meshoptimizer locks a protected vertex
where more than two seams meet, such as the corner of a texture island on the border of a lightmap chart. The report then names
the kinds that hold the level together, and the count without them.

**Reach ratio** (on by default). A level more than 1.5 times its ceiling lets go one more thing at a time, in the order of
what it costs: small parts (before LOD2 they stay otherwise), vertex colour seams, UV2 seams, UV0 seams, then shape edges
where they may go. What a try let go stays let go for the next one, since two kinds may hold only where they meet. The level
takes the last try that made it at least 5% lighter within its allowance, and the report lists what went. Borders
between materials always stay: past one, a triangle would take another material's place.

A pruned piece counts in the measured error by its own radius at most. Gone, it changes the picture by its size, not by its
distance from the rest.

## How a run goes

`LodPipelineOps.Job` is a `UiJob` over a `LodPipelineOps.Run`:

1. **Plan** (main thread). The settings are checked, and the heights the group will end with are worked out from the LODGroup as
   it is, without the levels an earlier run made. Nothing changes.
2. **Read** (main thread, a mesh a step). Each source mesh once, through a readable copy when its Read/Write is off.
3. **Reduce** (worker). The levels of every source. Cancel stops at the next run of the reducer.
4. **Build** (main thread, a mesh a step). The meshes of the levels.
5. **Commit** (main thread, one Undo step). The objects and the LODGroup. A group that changed since Plan is refused; when anything
   fails here, all of it is undone and every new mesh destroyed.

Nothing is made in the scene before the last stage.

- **Live preview** (`LodGenerationTool.Preview.cs`) runs Plan, Read and Reduce in the background a quarter of a second after the
  last change. `LodSourceCache` keeps the read meshes, their features and their measures, so a changed slider costs only the
  reduction. Generate writes the levels the preview has when the settings are still those.
- **Reduce LOD0** makes LOD0 lighter too. The renderers take the reduced mesh as a scene edit, and `LodSourceReductions` remembers
  the full mesh: the other levels are made from that one, also in the next run. Turned off, it puts the full mesh back. It works
  only when the generated levels follow LOD0 directly, and not while LOD0 holds UV work that is not saved.
- **One level again** (`LodPipelineOps.RegenerateLevelJob`). The renderers of the level take new meshes made from the LOD0
  mesh with the same name key. The objects stay. With LOD0 reduced it takes the reduced mesh the renderers show and measures
  against it; only Generate takes the full one behind it.
- **Prepare** makes the levels on an instance of the model in a preview scene and writes them into the FBX. A model that has
  levels is left as it is.

In a prefab instance the levels are overrides: new objects are added, the LODGroup takes its levels in place, and an old level
object that comes from the prefab is switched off, since an instance cannot lose it. The instance is never unpacked.

The object that holds the LODGroup keeps its name; any other LOD0 object is renamed `<name>_LOD0`.

## Native side

meshoptimizer 1.3, pinned in `Native~/CMakeLists.txt`, through `Native~/xatlas-unity-bridge.cpp`. The generator calls
`meshoptSimplifyConstrainedUpdate`: `meshopt_simplifyWithUpdate` with the options Permissive, ErrorAbsolute, PreserveFolds and
ErrorClamped, and with Protect or Lock per vertex. The kept vertices and their normals move to where they fit the source best.
Tangents are turned square to the new normals. `LodReducer.NativeReady` refuses a library whose `meshoptConstraintVersion` is
below 3.

## Where the code is

| File | Role |
|---|---|
| `Editor/Lod/LodSurface.cs`, `LodMeshIo.cs` | A mesh as the core reads it, and a level back as a Unity mesh |
| `Editor/Lod/LodFeatures.cs` | Shape edges, seams, borders, corners |
| `Editor/Lod/LodReducer.cs` | One run of the native simplifier |
| `Editor/Lod/LodChain.cs` | The levels: error, ceilings, retries, what is let go |
| `Editor/Lod/LodMeasure.cs`, `LodDistance.cs` | Measures against the source |
| `Editor/Lod/LodReport.cs` | A level's result in words |
| `Editor/Lod/LodSourceCache.cs`, `LodSourceReductions.cs` | What is kept between runs; the full mesh behind a reduced LOD0 |
| `Editor/Lod/ModelLods.cs` | The levels of a model asset, for Prepare |
| `Editor/LodPipelineOps.cs` | The run in stages, one level again |
| `Editor/Tools/LodGenerationTool.cs`, `.Preview.cs` | The tab |

Everything from `LodSurface` to `LodReport` is pure data and runs on a worker, except `LodMeshIo`: it reads and makes Unity
meshes, on the main thread.

Tests: `LodChainTests`, `LodMeasureTests` and `LodDistanceFallbackTests` work on shapes made in code (`LodTestShapes`,
`LodFurnitureShapes`). `LodCoreGenerateTests`, `LodGenerationToolTests`, `LodLivePreviewTests`, `LodReduceSourceTests` and
`LodSaveSourceRenameTests` run the stages on objects in a scene.
