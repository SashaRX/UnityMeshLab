# LOD generator

How a model's LOD levels are made (`Editor/Lod/`). The LOD Gen tab, the LOD step of Prepare (`ModelLods.cs`) and LOD Setup's
**Remake…** on one level all go through it.

## What a level is

- **From the source.** Each level is reduced from LOD0 and never from the level before, so its error is measured against the
  source and does not add up.
- **Its error from the screen.** A level may move the surface by its **pixel error** (1 by default) on a screen of **Screen
  height** pixels (1,080), at the height where the level starts to show: the transition height of the level before it.
  `LodChainSettings` turns that into a distance in the mesh's units.
- **Its triangle limit a ceiling.** **Triangle limit** is the most triangles a level keeps, in percent of the source's. The
  level stops earlier where its error allows no more. When the limit needs more than the error, the level may go up to
  **Extra error** (2 times) past it and stops there. The tab keeps each limit as a share of the level the run starts after
  (`LodGenerationTool.LimitsAfter`), and **Lighter per level** (3) sets them all.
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
| Hard edges, *shape edges* in the code: faces that meet at more than **Hard edge angle** (35°) | Protected: they collapse only along the edge |
| Texture (UV0) seams, vertex colour seams (over 0.02 in a channel), borders between materials | Protected |
| Lightmap (UV2) seams | Protected with **Lightmap seams** at Keep; Free lets them go, and the level needs UV2 Transfer |
| Corners, where hard edges end, branch or turn by more than that angle | Locked, on LOD1 only |
| Open borders | Collapse only along themselves |

A split in the normals alone, at an angle below the hard edge angle, holds nothing: such vertices are joined before the
reduction and their normals averaged. A vertex that two submeshes use is split first, so the reducer sees a material's
border.

From **Hard edges may go** (LOD1) on, a level that hard edges alone hold above its ceiling is run again without them and
without locked corners. It is taken when it is lighter and within its allowance (twice its error by default).

**Naming what holds.** A level above its ceiling is asked by trying: one run at its error with each kind let go, then each
pair, then all, until one is lighter by enough: the level reaches its ceiling, or loses at least a tenth of its triangles
(`LodChain.Holds`). When every release brings only a little, the report names the surface, where a larger pixel error helps.
One kind alone often frees nothing: meshoptimizer locks a protected vertex
where more than two seams meet, such as the corner of a texture island on the border of a lightmap chart. The report then names
the kinds that hold the level together, and the count without them.

**If still too heavy** is **Give Up Seams** by default. A level more than 1.5 times its ceiling lets go one more thing at a
time, in the order of what it costs: small parts (before LOD2 they stay otherwise), vertex colour seams, UV2 seams, UV0
seams, then hard edges where they may go. What a try let go stays let go for the next one, since two kinds may hold only
where they meet. The level takes the last try that made it at least 5% lighter within its allowance, and the report lists
what went. Seams that a try let go and that came back are not named on their own as what holds the level: without them it was no
lighter within its error, so the surface holds it, and a larger pixel error is what helps. Borders between materials always stay: past one, a triangle would take another material's place. **Keep All
Seams** tries none of this: the level stays as heavy as its seams make it. A level that let its lightmap seams go carries a
warning: its lightmap UVs are made again with UV2 Transfer before a bake.

A pruned piece counts in the measured error by its own radius at most. Gone, it changes the picture by its size, not by its
distance from the rest.

## A model with quads

With **Keep Quads** on in the import settings a mesh comes with its quads, and the quads and the triangles of one material are two
submeshes. The core works on triangles all the same, and uses what the quads tell:

- **One material is one surface.** `LodMeshSource.MaterialOf` reads from the renderer which submeshes show one material. No border
  is kept between them. Taken for two materials, a turned leg kept every vertex between its quads and its caps.
- **A diagonal is no hard edge.** Both halves of a quad get one normal, and the line between them is never a shape edge. A bent
  quad showed one before.
- **Whole edge loops go first.** `LodQuadLoops` follows the loops of a quad surface and takes out those whose loss, by estimate, stays
  within the level's error; `LodChain.WithoutLoops` reduces what is left and measures it. The result is taken only when it is at
  least 2% lighter than the level made the usual way, within the same error, and gives up no seam that one keeps. It is not
  tried on a level that reached its ceiling, nor where the loops hold less than a twentieth of the triangles. A loop never leaves
  along a seam, a hard edge or a material's border.
- **Written as quads.** `QuadPairing` puts a level's triangles back into quads when the FBX is written: pairs that share both vertices,
  within 10° of one plane, with corners of 20 to 160°. Each quad starts at the edge its triangles share, where Unity cuts it
  again, so the import shows the triangles that were looked at. This is done only when Keep Quads is on and the source mesh in the
  file has quads. In the scene a level is triangles until it is saved.

Measured outside Unity on 2026-12-24 on 13 quad models (chess pieces, a car, a helmet, heads; `_cc1` is one step of Catmull-Clark),
three levels with the default settings, triangles before → after:

| Model | Source | LOD1 | LOD2 | LOD3 |
|---|---:|---:|---:|---:|
| rook_cc1 | 6,128 | 5,426 → 4,347 | 4,493 → 2,930 | 1,884 → 1,884 |
| pawn_cc1 | 4,704 | 2,952 → 2,884 | 2,400 → 1,718 | 964 → 692 |
| bishop | 1,804 | 1,288 → 1,300 | 1,024 → 1,024 | 940 → 672 |
| helmet_cc1 | 464 | 396 → 396 | 348 → 340 | 262 → 180 |

Turned shapes gain 20 to 35% on some of the levels that the error holds, by whole rings: they use up the pixel error that stayed
unused before (rook_cc1's LOD1 went from 0.41 to 0.99 of a pixel). A level that reaches its ceiling gains nothing. Free forms (a car's
body, a head) lose up to 11% on the far level and are within 1% of before elsewhere, heavier at worst by that 1%. 31 to 98% of a
level's triangles pair into quads. The run takes about twice as long where the loops are tried (0.3 to 3 s a model here).

## How a run goes

`LodPipelineOps.Job` is a `UiJob` over a `LodPipelineOps.Run`:

1. **Plan** (main thread). The settings are checked, and the heights the group will end with are worked out from the LODGroup as
   it is, without the levels an earlier run made. Nothing changes.
2. **Read** (main thread, a mesh a step). Each source mesh once, through a readable copy when its Read/Write is off. Only what
   Unity must be asked for: the arrays the generator works on are made of it by the worker (`LodMeshSource.Surface`).
3. **Reduce** (workers). The levels of every source, the sources side by side and the heaviest first, one core left to the
   editor. A source's levels follow from it and the settings alone, so they are those it gets alone. The same holds for the trial
   runs that find what holds a level above its ceiling. Cancel stops at the next run of the reducer.
4. **Build** (main thread, a mesh a step). The meshes of the levels.
5. **Commit** (main thread, one Undo step). The objects and the LODGroup. A group that changed since Plan is refused; when anything
   fails here, all of it is undone and every new mesh destroyed.

Nothing is made in the scene before the last stage.

- **Live preview** (`LodGenerationTool.Preview.cs`) runs Plan, Read and Reduce in the background a quarter of a second after
  the last change. A newer change drops it, and leaving the tab drops it with all it kept. Read goes a mesh a step on the
  editor's update, within the budget all previews share (`UiPreviewScheduler`). `LodSourceCache` keeps the read meshes, their
  features and their measures, so a changed slider costs only the reduction. The 3D view builds the shown level's meshes the
  same way, a few a repaint. A change elsewhere in the scene leaves the preview alone. Generate writes the levels the preview
  has when the settings are still those.
- **Reduce LOD0** makes LOD0 lighter too. The renderers take the reduced mesh as a scene edit, and `LodSourceReductions`
  remembers the full mesh: the other levels are made from that one, also in the next run. Turned off, it puts the full mesh
  back at the next run, until the FBX is overwritten, which replaces the full mesh in the file, or Unity restarts. It works
  only when the generated levels follow LOD0 directly, and not while LOD0 holds UV work that is not saved.
- **One level again**: LOD Setup's **Remake This Level** (`LodPipelineOps.RegenerateLevelJob`). The renderers of the level
  take new meshes made from the LOD0 mesh with the same name key. The objects stay. With LOD0 reduced it takes the reduced
  mesh the renderers show and measures against it; only Generate takes the full one behind it.
- **Prepare** makes the levels on an instance of the model in a preview scene and writes them into the FBX. A model that has
  levels is left as it is, and one whose mesh is on the model's root is refused until Preserve Hierarchy is on in its import
  settings: a level is written beside a node under the root.

In a prefab instance the levels are overrides: new objects are added, the LODGroup takes its levels in place, and an old level
object that comes from the prefab is switched off, since an instance cannot lose it. The instance is never unpacked.

The object that holds the LODGroup keeps its name; any other LOD0 object is renamed `<name>_LOD0`, and the Result box names
it.

## Levels made again

A run replaces the levels the tab made before (`LodPipelineOps.MadeAgain`). Once Overwrite FBX has written them they belong
to the model, and **Start at** chooses the first level to make: the free one after them, or one of theirs, which the run then
replaces. The levels before it stay, each in its slot. After a run the tab starts at the same level again for that LODGroup.
That choice is lost when scripts compile: the tab then starts at the free level, and a note under Start at names the level to
choose to make the others again.

A run is refused, with nothing changed, when a level it would replace has an object that cannot go
(`RefuseUnsafeReplacement`): one with no MeshFilter, since the generator makes static meshes only; one with the LODGroup or a
renderer that stays on it or below it; one with a component of its own (a collider, a script) or another object below it. The
last case does not count on an object that a prefab owns, which is switched off and not destroyed.

**A generated level's mesh is in no file until a save.** In Prefab Mode, or on an instance whose changes can be applied, the
Result box says so: a prefab saved or applied before Overwrite FBX would keep levels without meshes.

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
| `Editor/Lod/LodFeatures.cs` | Hard edges, seams, borders, corners |
| `Editor/Lod/LodQuadLoops.cs` | The edge loops of a quad surface that a level can do without |
| `Editor/Core/Geometry/QuadPairing.cs` | Triangles back into quads, for the FBX |
| `Editor/Lod/LodReducer.cs` | One run of the native simplifier |
| `Editor/Lod/LodChain.cs` | The levels: error, ceilings, retries, what is let go |
| `Editor/Lod/LodDistance.cs` | Measures against the source |
| `Editor/Lod/LodReport.cs` | A level's result in words |
| `Editor/Lod/LodSourceCache.cs`, `LodSourceReductions.cs` | What is kept between runs; the full mesh behind a reduced LOD0 |
| `Editor/Lod/ModelLods.cs` | The levels of a model asset, for Prepare |
| `Editor/LodPipelineOps.cs` | The run in stages, one level again |
| `Editor/Tools/LodGenerationTool.cs`, `.Preview.cs` | The tab |

Everything from `LodSurface` to `LodReport` is pure data and runs on a worker, except `LodMeshIo`: it reads and makes Unity
meshes, on the main thread.

Tests: `LodChainTests`, `LodMeasureTests` (with `LodMeasure`) and `LodDistanceFallbackTests` work on shapes made in code (`LodTestShapes`,
`LodFurnitureShapes`), `LodQuadTests` on turned shapes of quads. `LodCoreGenerateTests`, `LodGenerationToolTests`, `LodLivePreviewTests`, `LodReduceSourceTests`,
`LodSaveSourceRenameTests` and `LodKeepQuadsSaveTests` run the stages on objects in a scene.
