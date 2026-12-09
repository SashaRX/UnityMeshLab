# LOD generator

The LOD Gen tab and Prefab Builder's Build make every level with the LOD core
(`Editor/Lod/`). It replaced the research reducer (loop removal, candidate
selection, screen guides, small-part removal, attribute correction), whose code,
tests and measurement notes were removed in the rebuild (December 2026).

## What a level is

* **From the source.** Each level is reduced from LOD0, never from the level
  before, so its error is measured against the source and does not add up.
* **Its error from the screen.** A level may move the surface by *Pixel error*
  (1 by default) pixels of a *Screen height* (1080) screen, at the height where
  the level starts to show (the transition height of the level before it). The
  error is an absolute distance in the mesh's units (`LodChainSettings`).
* **Its ratio a ceiling.** The ratio slider is the most triangles a level keeps.
  The level stops earlier where its error allows no more. When the ratio needs
  more than the error, the level may go up to *Allowance* (2×) past it, and
  stops there.
* **Measured.** Each result is measured against the source (Hausdorff distance,
  `LodDistance`); a result over its tolerance is re-run tighter, in a few runs a
  level.
* **Far levels drop specks.** From LOD2 on, meshoptimizer's Prune removes small
  disconnected pieces that the error allows to go.

## How a run goes

Generate is a job (`LodPipelineOps.Job`, a `UiJob`): the editor stays live, progress and
Cancel are in the strip at the bottom of the window, and the run goes on when another
tab is shown.

1. **Plan** (main thread): the settings checked and, from the LODGroup as it is (the
   levels a previous run made taken out), the heights the group will end with. Nothing
   changes.
2. **Read** (main thread, a mesh a step): each source mesh read once, through a readable
   copy when its Read/Write is off.
3. **Reduce** (worker): the levels of every source. Cancel stops at the next run.
4. **Write** (main thread, one Undo step): the meshes, the objects and the LODGroup. A
   group whose heights changed since Plan is refused; anything that fails here is undone
   and every mesh made destroyed.

Nothing is made before the last stage, so a cancelled run leaves the group as it was.
Prefab Builder's Build runs the same stages in one call; its per-level ↻ makes one
level's meshes again in place, as a job (`LodPipelineOps.RegenerateLevelJob`).

## What holds a level

`LodFeatures` finds what a level keeps, and each level's report names the one
that held it above its ceiling (`LodReport`):

| Feature | Kept as |
| --- | --- |
| Shape edges (faces meeting above *Shape angle*, 35°) | Protected: collapse only along the edge |
| UV0 seams, vertex-colour seams, submesh borders | Protected |
| UV2 seams | Protected with *UV2 seams = Keep*; *Free* lets them go (run UV2 Transfer per level) |
| Corners where shape edges meet | Locked on LOD1 |
| Open borders | Collapse only along themselves |

From *Free shape edges from* (LOD1) on, a level held above its ceiling by shape
edges alone is run again without them and without its corner locks; it is taken
when lighter and still within its error.

A level still above its ceiling is asked what holds it by trying: one run at its
error with each kind of protected vertex let go, then each pair, then all, until
one is lighter. meshoptimizer locks a protected vertex where more than two seams
meet (a texture island's corner on a lightmap chart's border, a seam across a
shape edge), so on a model with many islands one kind let go alone often takes
nothing away; the report then names the kinds that hold the level together and
how many triangles it would have without them ("Held by texture (UV0) seams and
lightmap (UV2) seams together, where they meet: without them about 140 tris").
Only the lightmap seams are the user's to let go (*UV2 seams = Free*, then UV2
Transfer per level).

With *Reach ratio* on (the default), a level still more than 1.5× its ceiling is
taken nearer before it is asked: one more thing let go a try at a time, in the
order of what it costs — small parts pruned (a level before LOD2 keeps them
otherwise), vertex-colour seams, UV2 seams, UV0 seams (the texture may stretch
across them), then shape edges where *Free shape edges from* allows. What one try
let go stays let go for the next, since seams of two kinds hold only together where
they meet; the level takes the last try that made it at least 5% lighter within its
allowance, and the report lists what it let go and how many triangles it had
keeping them all ("To come near its target it let go small parts …, lightmap (UV2)
seams (run UV2 Transfer for this level); keeping them it had 4,362 tris").
Material borders always stay. A pruned piece counts in the measured error as at
most its own radius: gone, it changes the picture by its size, not by its distance
from the rest. Where the surface itself holds the level after that, the report
says so and that only a larger pixel error or a later transition makes it lighter.

## Prefab instances

A LODGroup inside a prefab instance gets its levels as overrides: the new level
objects are added to the instance, the LODGroup takes its levels in place, and a
replaced level object that comes from the prefab is switched off instead of
destroyed (it cannot be destroyed in an instance; the log names it). The
instance is never unpacked.

## Native side

meshoptimizer v1.3 (pinned) through `Native~/xatlas-unity-bridge.cpp`,
`meshoptSimplifyConstrainedUpdate` (ABI 3): `meshopt_simplifyWithUpdate` with
Permissive mode, per-vertex Protect / Lock, ErrorAbsolute, PreserveFolds and
ErrorClamped. Vertex positions and attributes move to fit; tangents are turned
square to the level's normals. `LodReducer.NativeReady` refuses an older binary.

## Where the code is

| File | Role |
| --- | --- |
| `Editor/Lod/LodSurface.cs`, `LodMeshIo.cs` | A mesh as the core reads it, and a level back as a Unity mesh |
| `Editor/Lod/LodFeatures.cs` | Shape edges, seams, borders, corners |
| `Editor/Lod/LodReducer.cs` | One run of the native simplifier |
| `Editor/Lod/LodChain.cs` | The levels: error, ceilings, retries, freed shape edges |
| `Editor/Lod/LodMeasure.cs`, `LodDistance.cs` | Measures against the source |
| `Editor/Lod/LodReport.cs` | A level's note and state in words |
| `Editor/LodPipelineOps.cs` | Generate in stages (`Run`: Plan, Read, Reduce, Commit), as a job or in one call |
| `Editor/Tools/LodGenerationTool.cs` | The LOD Gen tab, on `MeshLabTab` and `Editor/Ui` |

Tests: `LodChainTests`, `LodMeasureTests` (pure, on `LodTestShapes`),
`LodCoreGenerateTests` and `LodGenerationToolTests` (in Unity).
