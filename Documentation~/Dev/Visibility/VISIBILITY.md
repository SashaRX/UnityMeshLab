# Visibility: how the calculation works and how to test it

The Visibility tab (`Editor/Tools/VisibilityTool.cs`; `.Actions.cs` for turning off and prefabs, `.Kept.cs` for the
result kept on disk) finds the objects of a scene that the player never sees. Eyes are put over every place the player
can walk to, and each object is asked whether a straight line reaches any eye. How to use the tab is in the user's
guide.

## The rule everything follows

A wrong "visible" costs a few triangles. A wrong "never seen" makes something disappear from the game. So wherever the
calculation does not know, it leans to visible: a texture whose holes cannot be read lets the view through, a coarse
terrain lies under the real one, an unreadable mesh blocks nothing, an object no eye is near enough to judge is called
too far and not hidden, and **Never seen** is said only after every eye in reach was tried. The one exception is a
setting, **Trust the views**, off by default.

It is still a sampled model: the eyes tried, the points tried, the triangles read. It does not prove that nobody can
ever see a piece of an object. The question before anything is turned off says so: "the player saw no part of it from
any place that was tried. A very small gap can be missed".

## Where the code is

| Part | Code | Runs on |
|---|---|---|
| Objects to judge, blocking triangles, terrains | `VisibilityScene` (`Reading.Objects`) | main thread, an object a step; the triangles are put together on a worker |
| Where the player walks | `VisibilityScene.Walking.cs` (`WalkingRead`), `.Parkour.cs` | short main-thread steps; the tests on workers |
| Its wall tests | `VisibilityWalls`: the colliders as triangles, no physics query | read on the main thread, asked from anywhere |
| Keeping a walking that was read | `VisibilityWalkingCache`, `VisibilityWalkingChanges`, `VisibilityWalkingMemo`, `VisibilityCellHashes` | |
| Places on the walking | `VisibilityPlaces`, live in the tab through `VisibilityPlacePreview` | worker |
| Eyes, points, lines, a state per object | `VisibilityAnalysis`, `VisibilityEyeGrid` | worker |
| The blocking triangles in the pieces the views are drawn in | `VisibilityPieces` | worker |
| What each eye's rendered views show | `VisibilityRaster`, `Shaders/VisibilityId.shader`, `Shaders/VisibilityMark.compute` | main thread and GPU |
| A line's setup, the Burst path | `VisibilityLine`, `VisibilityRayAcceleration`, `Editor/Burst/VisibilityBurstRays.cs` | worker |
| Cutout materials | `VisibilityCutout` (a material's alpha as a mask), `TriangleAlphaClip` (the mask on a ray) | read on the main thread |
| Whether an edit can change a result | `VisibilitySceneChanges`, against what the run read (`VisibilityReadObjects`) | main thread |
| The last result, kept on disk | `VisibilityKeptResult` | main thread, the file on a worker |
| Taking a renderer out of the picture and back | `VisibilityRendererSwitch` | main thread |
| What the tab turned off | `VisibilityHiddenRecord` (per scene, under `Library/`), its list `Editor/Tools/VisibilityTurnedOff.cs` | main thread |
| Prefab Variants without the hidden meshes | `Editor/Assets/HiddenMeshVariants.cs` | main thread |

Rules a change must keep: places are laid out only by `VisibilityPlaces`, a line is set up only by `VisibilityLine`,
and nothing in `VisibilityAnalysis` touches a Unity object.

## How a run goes

1. **Objects.** A LODGroup is one object, or one per name in its first LOD (**Parts of a LOD Group**); any other
   renderer is one. An object that is not judged still blocks the view. Glass, transparent materials and open doors
   block nothing. A cutout material (the alpha-test queue, an alpha clip keyword or the TransparentCutout tag)
   blocks but through its holes.
2. **Walking.** The level's own NavMesh (Unity's, or the A* graph of each scene that has one). With **Walk into
   rooms** a second NavMesh is built from the colliders with the doors open, and its pieces that touch the level's
   walking are added: a bake often stops at a building's door. A piece that touches nothing (a roof) is left out.
   With **Parkour** the floors within a climb, a jump or a drop are added, again from each floor so reached, in up
   to 16 rounds. The part of a level's graph its author marked unwalkable is not walked into, except through an open
   door.
3. **Places.** On the walking, closer at its edges (walls, corners, doorways, ledges), where the view changes over a
   step, and sparser in the open. Over the place limit the spacing is widened until they fit.
4. **Eyes.** Standing, crouching and at the top of a jump over each place, under a ceiling lower.
5. **Views.** With **Render on the GPU**, six 90° views from each eye, each object in its own number; the compute
   shader marks which objects each view shows. Up to 128 eyes are kept for an object. The eyes go to the graphics card
   in batches as large as fit a few ms, timed anew once a second, and the answers are read back frames later, in the
   order of the eyes. Without compute shaders the run is rays alone.
   A failed or incomplete readback discards the views. Cancel releases idle buffers immediately. An unfinished
   request keeps its own buffer until the callback or an editor update sees completion or error. The 120 s timeout
   ends the calculation only. Retiring requests count against the three slots on a restart, with rays alone when
   none are free. Only before assembly reload or editor exit can cleanup wait for a specific outstanding request.
6. **Rays.** Points are spread over each object's surface by area, the same points every time. A point stops at the
   first eye that sees it. The eyes that showed the object are asked first. A face counts from the front; from behind
   too on an object whose material says it draws both faces (a cull mode that is not Back, a double-sided switch). A
   shader that culls nothing and has no such property cannot be told, so **Every object from both sides** counts
   both on every object.

| What was found | State |
|---|---|
| Seen at **Mostly hidden under** (10 %) of its points or more | Visible |
| Seen at fewer | Mostly hidden |
| A view shows it, but no sampled point is reached: up to 1,024 of its faces are tried, and one is seen | Mostly hidden |
| No point seen from any eye in reach | Hidden: "Never seen" |
| No eye within **Max view distance** of the object, or of any of its points (a sky dome, a ring of mountains) | Hidden and `tooFar`: "Too far" |

Too far means nobody looked, so it is kept apart from Never seen (`VisibilityResult.NeverSeen`): neither the button
that turns objects off nor the prefabs take such an object. Code that acts on a result asks `NeverSeen`, never the
state alone.

Rays go through the `meshlab-rays` plugin (`TriangleRays`), else Burst, else C#; see [NATIVE_RAYS](../Native/NATIVE_RAYS.md).

## Why a view that shows nothing is not enough

The views are fast but have pixels. An opening narrower than a pixel is missed, and the object behind it looks
hidden. The size of the object says nothing about the size of the opening.

`VisibilityGpuVerificationTests` holds the case: a target of 2 × 2 m, a wall with a slit of 4 mm, 256 near eyes that
see only the wall, and one far eye that sees one of the 32 points through the slit. An earlier version asked the 256
nearest eyes of an object no view showed and stopped there.

| | Lines asked | Answer |
|---|---|---|
| 256 nearest eyes only | 32 × 256 = 8,192 | Hidden, which is wrong |
| Every eye | 32 × 257 = 8,224 | Mostly hidden, 1 of 32 points |

So the 256 nearest eyes are only the first pass (`VerifyEyes`). If none sees the object, all others in reach are
asked before it is called Hidden. The price: with 40,000 places, three eyes each and 32 points, an object nobody
sees can cost 3.84 million lines. On a large level that proof takes most of the time.

**Trust the views** stops after the first pass. A sliver seen only from far away through a gap no pixel caught is
then missed. Narrow objects (under 3 pixels from their nearest eye), glass and open doors are still asked in full.

The promise is about Hidden only. For a visible object the share of points and the nearest distance can differ
between a run with views and one with rays alone, because the views change which eyes are asked first.

## Acting on a result

**Turn Off Never Seen** takes the listed objects that are Never seen, and the mostly hidden ones only with **Mostly
hidden too** on; the question before it counts them. A row's **Off** turns off that object whatever its state. **Make
Prefabs Without Them** takes Never seen only. With **Keep their shadows** a renderer that casts a shadow is not turned
off but set to Shadows Only, which a run leaves out as it does one that is off; the record keeps the shadow mode it had.

`SetRenderers` refuses while a run is in flight, also one that is done and not published yet, and refuses an out of
date result until the user takes it with **Use It Anyway**. **Turn Off Never Seen** asks Unity for the objects' lasting
ids first, 32 a step with the editor live, and checks the same once more when it has them: nothing goes off that the
record could not turn back on. A cancelled or failed run publishes no result. `SetRenderers` does not look at the views
again: the full check was made by the run. Verifying only the chosen objects at the button was turned down,
because it needs results marked as incomplete and both ways of turning off to know about them.

A result goes out of date only through an edit that can change what is seen, and the tab names it: a mesh, a renderer
or a LODGroup added, moved, turned off or deleted, a collider or a NavMesh component, a layer, a door's name, how a
material blocks, an imported model or prefab, other scenes open. A light, a script's field, a colour or an empty object
does not count, nor does turning off what the tab found never seen. Turning off an object the player does see counts:
what stood behind it can come into view.

The last result is kept for the set of open scenes under `Library/MeshLab/VisibilityResult`, objects by
`GlobalObjectId`, without the places and who saw what. A scene never saved keeps none. Taken back, it is marked out of
date unless the scenes were watched all the time since: a script reload keeps the watch, an editor restart or a scene
opened anew ends it. A reload of the scripts waits up to 60 s for the file.

## Keeping what was read

Reading where the player walks takes seconds to minutes on a large level, so it is read once and kept in memory and,
for saved scenes, in up to 12 files under `Library/`: by the live places, and by a run that had to read it, unless the
scenes changed there meanwhile. Memory holds as many, and no more than 8 million vertices together (the last one asked for
stays also when it alone is larger); what was longest not asked for goes first.

- Only an edit that touches it drops it: a collider, a NavMesh or A* component, a renderer that reaches past the
  region built over. A mesh swapped for a working copy, a light or a script does not.
- After such an edit only the slow tests near it are made again. An answer is kept under a hash of the triangles
  near it, in columns over the ground, that does not depend on their order. Unity's NavMesh is rebuilt on its
  changed tiles only.
- What cannot be told after the fact (an object destroyed, a scene changed as a whole) counts as touching it.
- A file is taken for the scenes as they stood: their paths, saved files and NavMesh folders, and for a scene with
  unsaved changes a mark of those changes. A scene opened again without saving starts a new mark, so the places of the
  discarded changes are not taken for others.

`VisibilityReadTimings` writes to the log where a read spent its time. To time the read itself, in one call against in
steps, with a Cancel in the middle: *Tools ▸ Mesh Lab ▸ Diagnostics ▸ Visibility Walking Timing* on the open scenes
(with **Show Debug UI** on in Project Settings, Mesh Lab), or `VisibilityWalkingBench.RunBatch` on a copy of a level
(the arguments stand at the head of `Editor/Diagnostics/VisibilityWalkingBench.cs`). It saves nothing in the scene and
writes `Library/MeshLab/VisibilityWalkingBench.json`.

## How to test

**The rules** are in the ordinary EditMode suite (`Visibility*Tests`). `Tools~/compile_check.py` does not define
`MESHLAB_AI_MODULE`, so it does not compile the tests that need a NavMesh: a green compile says nothing about them.

**The two runners** below are for what needs a real engine. Each copies the package into a new temporary project,
pins Test Framework 1.6.0 and FBX Exporter 5.1.5, and never opens the game project. They need Windows PowerShell 5.1
or later, Unity 6000.2.6f2 with a license, and the packages from the registry or the cache. A skipped, missing or
inconclusive case fails the run; the least number of cases per fixture stands in the script and is raised with the
fixture. `-quit` is left out on purpose: the Test Runner has to write its XML before the editor exits. The temporary
project stays for looking into a failure.

```powershell
# The final check after the views, without a graphics card
.\Tools~\run-visibility-gpu-tests.ps1 -Mode Headless -UnityEditor $unity -ArtifactsPath C:\Temp\Visibility
# The same and the real views: raster, compute shader, readback
.\Tools~\run-visibility-gpu-tests.ps1 -Mode Gpu -ForceD3D11 -UnityEditor $unity -ArtifactsPath C:\Temp\Visibility
# Walking: rooms behind doors, parkour, walls, the cache
.\Tools~\run-visibility-navmesh-tests.ps1 -UnityEditor $unity -ArtifactsPath C:\Temp\Visibility
```

Without `-ForceD3D11` the editor takes its default graphics API. Each run leaves `tests.xml`, `unity.log`,
`run-info.json` and `source-sha256.json`; the first also `measurements.txt` (line counts, the graphics card) and
`case-results.json`.

What the GPU mode can say: whether the slit gives a pixel depends on the card, so the test only reports it and
compares the final state with rays alone. Two controls keep a broken readback from passing: a target in the open
must be marked by the views, and one behind a closed wall must not.

The 400-eye case checks that the async run actually queued a request, checks cancellation and reuse, and compares
the ordered sample with the synchronous run. Its measurements are main-thread Step elapsed times (p95 and max at
the same 2 ms budget) and samples of memory allocated by Unity across the whole editor. These exclude time spent
between Steps from the timings, including callbacks delivered between them. Memory samples are not VRAM usage.
For a separate capture, add `-CaptureProfile` to either runner. Inspect `profile.raw` in the Unity Profiler,
select the test interval on the Main Thread and exclude project import. Memory statistics are in `unity.log`.
The NavMesh runner uses `-nographics` and does not exercise GPU readback.

What the walking tests build, each with a control that has to fail:

| Case | Expected |
|---|---|
| A room behind an open door, in several open scenes | Places inside, its object Visible; Hidden with **Walk into rooms** off |
| A closed room behind a thin wall, also on the Ignore Raycast layer | No places inside, though it is near |
| Ground in one scene, walls in another | The walls of the other scene still stop the player |
| A passage only a crouching player fits | Walked with a crouch height, not without |
| A roof, a platform that touches nothing | No places |
| A trigger, a layer the player passes, the root of the hand-placed probes | Do not close a room |

A NavMesh of the scene has to be the same before and after each capture, also after a failure half way.

**The rays**, on copies of real levels: which of the plugin, Burst and C# is how fast, and whether they agree. Rays
only, no views.

```powershell
pwsh -File .\Tools~\run-visibility-ray-bench.ps1 -ProjectPath C:\Projects\YourGame -UnityPath $unity `
  -SceneSet 'Assets/Levels/Level.unity;Assets/Levels/Level_Interior.unity' -Output D:\Temp\VisibilityRays
```

A set is the scenes of one level. Close the project in the editor first. The scenes are copied inside the project
and the copies deleted at the end (`-KeepCopies` keeps them); the originals are hashed before and after. Every path
takes the same eyes and points: one warm-up round and `-Repeat` (3) measured ones. `report.json` gives per path the
build of the tree, the casting, the whole run and the peak of memory; `objects.csv` the state of every object. Read
the objects two paths judge differently first, the false "Never seen" above all. A path that falls back to another
(no plugin, no Burst kernel) makes the run invalid, never slower.

## Limits

- An object is judged at its sampled points (32 by default). A small visible corner of a large object can be missed;
  raise **Points per object** for such a level.
- Moving objects are read as they stand in the editor. A door counts as open however it stands while **Doors are
  open** is on; with it off a door is read as it stands too. A skinned mesh is read in the pose of its bones.
- A terrain blocks with at most 512 quads a side.
- Beyond **Max view distance** nothing is looked at. An object hidden from the eyes within it is Never seen, though an
  eye further away may have it in the open.
