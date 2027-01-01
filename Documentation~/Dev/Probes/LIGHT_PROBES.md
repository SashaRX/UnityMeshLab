# Light probes: how the calculation works

What the Light Probes tab runs between **Calculate** and the baked result: how a scene is read, where the probes
come from, what checks them, and what the checks after a bake measure. How to use the tab is in the user's guide.
Why probes stand where they do was worked out in [PLACEMENT_AUDIT](PLACEMENT_AUDIT.md), what others do is in
[PRIOR_ART](PRIOR_ART.md), how to test a change is in [TESTS](TESTS.md).

**The placement is in active work.** Two ways of placing stand in the code side by side, for the rooms and for the
open ground, each behind a `StructurePlacement` switch that the tab turns on by default (**Placement** under
**Fine-tuning**, on view only with Show Debug UI on or while the old way is chosen):

| | **By structure** (today's) | The old way, to be removed |
|---|---|---|
| Rooms | `ProbeRoomStructure` | **By candidates (old)**: `ProbeCandidateGenerator.Run` |
| Open ground | `ProbeStructurePlacement` over `ProbeAirField` | **By rounds (old)**: `ProbeOutdoorPlacement`, then the rounds of `ProbeOutdoorOptimizer` |

Do not build on the old ways. When they go, their settings (`ProbeOutdoorSettings` from the target down to the
merge) and their part of the tab's Fine-tuning go with them. Not all of their files can go, because both ways share
parts of them:

- `ProbeCandidateGenerator`: the openings, the lamps, and the checks of one place (`Check`, `ReachableNear`,
  `InsideSolid`, `LocalFloorAndCeiling`), used by the layout, the assembly and the draft too;
- `ProbeOutdoorOptimizer`: it reads the player's places (`ReadPlacesSteps`), clears probes from colliders (`Clear`)
  and holds `SpatialSet`; its rounds (`Run`) are the old part;
- `ProbeOutdoorPlacement`, `ProbeShadowEdges`, `ProbeObjectCorners`: the words a probe's reason begins with.
  `ProbeRoles` and `ProbeResultSummary` read a role and a colour from those words.

Level_Plan in the numbers below is one large real level: rooms, streets, garages, an indoor market. The numbers are
those of their date and are not promises for another scene.

## Where the code is

`Editor/Probes/` is an assembly of its own that sees only `Editor/Core/`. "Main" in the table: reads Unity objects,
main thread only. Everything else is plain data in and out and runs on a worker.

| Part | Code | |
|---|---|---|
| One calculation, from the scene to a result | `ProbeRun`, `ProbeRunSettings`, `ProbeRunResult` | main (`Advance`) |
| What a scene is made of | `ProbeSceneRules` (the project's names), `ProbeAreaSet` (areas drawn by hand, a file of the project per scene; a copy under Library/ offered back when the project loses it, `ProbeAreasLost.cs`), `ProbeAreaUndo` (their edits as Undo steps), `ProbeSceneStructure` + `ProbeSceneStructureReader` (rooms from the Hierarchy) | readers main |
| Reading geometry | `ProbeSceneCapture`, `ProbeGeometrySnapshot`, `ProbeColliderCapture`, `ProbeMeshReader`, `ProbeHierarchyWalk`, `ProbeBakeryLights`, `ProbeMovingCentres` | main |
| Where the player walks | `ProbeNavMeshCapture`, `ProbeNavMeshBuild`, `ProbeAstarCache` | main; the A* cache's bytes on a worker |
| A room's space | `ProbeVoxelGrid`, `ProbeSpaceAnalysis` (free and reachable air, openings, leaks), `ProbeAssembly` (rooms run one by one, put together), `ProbeSurround` (the probes round one room) | |
| The open ground | `ProbeOutdoorScope` (its region; main), `ProbeOutdoorSurface` (columns with floors), `ProbeRoomFinder` (rooms from the geometry alone) | |
| Placement | `ProbeAirField`, `ProbeOutline`, `ProbeStructurePlacement` (with `.Cover`, `.ShadowVolume`), `ProbeRoomStructure`, `ProbeCandidateGenerator` (openings, lamps), `ProbeDensity` | |
| Placement, the old way (parts shared, see above) | `ProbeOutdoorPlacement`, `ProbeOutdoorOptimizer`, `ProbeShadowEdges`, `ProbeWallCorners`, `ProbeObjectCorners`, `ProbeSupportQueue` | the optimizer main |
| What a probe is for and what it weighs | `ProbeRoles`, `ProbeWeights` | |
| Checks | `ProbeLayout` (a room's), `ProbeQuality` (the whole set's), `ProbeFinalPass` | `ProbeLayout` main: the tetrahedra are an editor call; what it reads of a room alone (`ReadRoom`: its use points, its walls for light), a large check past its tetrahedra (`Aside`) and the final check on a worker |
| Between a result and a group | `ProbeDraft`, `ProbeDraftChecks`, `ProbeGroupsOverview` | main |
| After a bake | `BakedProbeCheck`, `ProbeBakedPrediction`, `ProbeBakedRefine`, `ProbeRefinePath`, `ProbeLightDebug` | main to read |
| Words, reports, pictures | `ProbeResultSummary`, `ProbeRunReport`, `ProbeDebugView`, `ProbeTimings`, `ProbePalette` | |
| Rays | `ProbeGeometryIndex` (`ProbeGeometry.cs`), `ProbeRayAcceleration`, `Editor/Burst/ProbeBurstRays.cs` | |
| Measuring a point or a walk | `ProbeInfluence` (which four probes light a point, through which walls), `ProbeRoute` (a walk: where the probes' sun changes against the true sun; today the tests' only) | |

The tab (`Editor/Tools/LightProbes*.cs`) drives a run and draws; it calls no stage itself, groups no points and
tests no probe. It says before a run what would make it useless: a project on Adaptive Probe Volumes, where Unity
ignores every Light Probe Group, and a Unity Terrain, whose ground is not read (`LightProbesPipeline.cs`).

Words on the screen differ from the code's in places: a zone is a room, the open space the open ground, a redundant
probe an unneeded one, a gap a missing probe, the structure of the Hierarchy the hierarchy.

## How a run goes

`ProbeRun.Calculation` is one run: the ticked rooms first, then the open ground with the rooms' new probes (and the
draft's kept ones) already standing. The owner calls `Advance` on the main thread until it returns false; the worker
part goes on between the calls. Script reloads are held while it runs. A run goes on when another tab is shown, waits
between its parts while that tab's job holds the strip, and stops when the window closes. Cancelled, it gives back the
result that stood before it; with none before, the rooms stay when the cancel came in the open ground. The rooms take
85 % of the progress bar (`RoomsShare`): on Level_Plan they were about 380 s of 440.

Other entries: `Outdoor` (the open ground alone), `PlayerSpace` (only where the player can be: what the finder of
rooms reads), and a run over boxes instead of zones for found rooms.

### Which rooms

A room is an object of the Hierarchy and the world box around its renderers. Its key is its name while no other room
has it, else its path (`ProbeZoneKeys`): a level's buildings repeat a module's room names.

Rooms come from three places:

- **the rules and the areas**: `ProbeSceneRules` (one set per project in Project Settings, Mesh Lab, Scene Rules;
  never a scene's name in code), corrected per scene by the areas (`ProbeAreaSet`);
- **the structure of the Hierarchy** (`ProbeSceneStructure`, **Rooms from the hierarchy** in the tab): contents,
  nesting, names, and a collider that stops the player. It goes by mesh boxes. The tab adds such an area by itself at
  the first Calculate, once: switched off or deleted it stays away, but an Undo of the adding lets the next Calculate
  add it again (`ProbeAreaSet.structureByDefault` goes into the Undo step with the areas). A room nobody has ticked or
  unticked is *undecided*: the run calculates it and its own space analysis decides (`NoteStanding`). With no place to
  stand it gives its probes up before the open ground is read, and its box is the open ground's
  (`LeaveRoomsNobodyStandsIn`);
- **the geometry** (`ProbeRoomFinder`, **Rooms from the geometry**): open places the surface reads as a room (a ceiling
  over them, walls on most sides, under 35 % of the sky), joined where the player steps from one to the next, split at
  doorways up to 1.8 m, their shape as boxes. On by default in the tab: a `PlayerSpace` run comes before the
  calculation, and its unnamed rooms are calculated as "Found room N". If that read fails, the named rooms are
  calculated without it.

`ProbeEnteredFloors` (from the same `PlayerSpace` read) limits where a room's walk may start: the floor of a garage
behind a shut door is a place to stand that nobody comes to.

### One room

1. The scene is captured on the main thread within the box and `Margin`: triangles with their role (architecture,
   furniture, glass), colliders, lamps. Furniture up to `ProxyMaxSize` is a box for the space analysis only; exact
   checks use the mesh. A door leaf is a wall for light and probes unless it *opens*: with moving types named in the
   rules (Probe at Centre) only those open; with none named, a leaf without Contribute GI is taken to open, never
   the shell.
2. `ProbeSpaceAnalysis` fills a voxel grid (5 cm cells) turned along the room's main walls: free air, the air the
   player's pose reaches, openings between rooms and to the outside, leaks. Cracks up to 0.3 m are sealed for the
   leak search.
3. The placement (next section) gives candidates, each checked against the grid, the surfaces and its neighbours.
4. `ProbeLayout` tetrahedralizes them with Unity's own `Lightmapping.Tetrahedralize` and works in rounds: a use
   point (heights 0.5, 1 and 1.5 m, every 0.5 m) that is outside the probes or takes too much light from behind a
   wall gets a probe; then probes the others predict well are thinned out.

Several rooms that fit one grid (40 million cells) are read together. Else `RoomByRoom`: each room alone, a room
that fails does not stop the others, `ProbeAssembly` puts them together, each room is laid out again against the
assembled set and then measured on the final one. The second layout does not take the whole set but the probes that the
room's tetrahedra can have for corners whatever it changes (`ProbeSurround`), which gives the same tetrahedra there: it asks
Unity for new ones at every probe it tries to leave out, and a level's take tens of milliseconds each time. The next room is read ahead while one is calculated. A single room
too large for a grid takes a coarser cell, the finest that fits, up to 0.25 m, and the notes say so (Level_Plan: the
Market's hall 0.06 m, the Univer's 0.13 m).

### The open ground

1. The region (`ProbeOutdoorScope`): the Street areas (**Streets**), everything outside the rooms (**Outside rooms**),
   or the selection. A choice with nothing to take falls back to the streets, else to everything outside the rooms, and
   the tab says so. Rooms in the region are left out.
2. The floors (`ProbeOutdoorSurface`): rays down through the colliders every 0.5 m; a place has 1.7 m free over it
   and a slope of 45° at most. A bridge over a road is two floors.
3. Where the player gets to: spread from the level's NavMesh (Unity's, else the A* graph; its unwalkable nodes are
   never walked into) over steps of 0.4 m and climbs of up to 2.1 m onto level tops, never through a wall. With no
   NavMesh in the region one is built for the player, read and dropped again (`ProbeNavMeshBuild`); pieces under a
   tenth of the largest, or more than 6 m over the ground, are left out. Without Unity's AI module: the large pieces
   of ground a player walks over without a break.
4. What is overhead (`MarkCover`, 8 m up) and, for the check's rounds, in the sun (`MarkSun`; the placement by structure
   reads the sun in the air), the kind of each place (`Classify`: open, covered, a room), thin walls (`MarkRoomWalls`).
5. The placement, then the checks below.

The sun is `RenderSettings.sun`, else the brightest directional light, only when it is baked or mixed; with Bakery
lights on, Bakery's brightest direct light first.

## Placement by structure

The idea (reasons in [PLACEMENT_AUDIT](PLACEMENT_AUDIT.md), 4.7): the light changes where the shape of the air
changes. So probes are read from the outlines of bodies of air of one light, not from a lattice and not from places
that failed a check.

1. **The air** (`ProbeAirField`). Cells over every place the player gets to, in layers that follow the floors. Each
   cell's light: in the sun (also under a roof the sun reaches), in the sun's shadow, under cover, in a room. Cells
   of one light with nothing between them are one volume.
2. **The outlines** (`ProbeOutline`). Each volume is outlined in the low layer and in the layer of the high probes;
   the edge is straightened and its turns are vertices. A staircase of cells along a slanting edge is no corner: a
   run of steps that fits one line is taken out first. A cell goes on to the next only on the same floor, so two
   floors over one column have their own outlines, and a drop is an edge.
3. **The sites**. Each vertex gives a site inside its light. What stands outside names its role: the sun's shadow, a
   cover's edge, a way in, a wall's corner, a thing up to 12 m across, the rim of the ground.
4. **The shadow's volume** (`.ShadowVolume.cs`). Cut along the sun a shadow is a wedge. From each corner of it on
   the ground a ray to the sun finds its top, where a pair stands under and over the thing's edge; a ray down finds
   its foot; the slanted side gets pairs past the penumbra, every 4 m up to 3 m over the floor and every 8 m above.
   A shadow of a thing under 3 m over the floor gets none of this: the two layers hold it.
5. **One selection**. The heaviest site first: the role's priority times how much the light changes across it times
   how sharp the turn is. A site gives way to a chosen one of its light and layer within its role's spacing, and to
   any chosen one within the merge distance, only when nothing stands between. Then a large volume gets a sparse
   support.
6. **The last pass**. A probe that touches another light moves into its own, one in a surface moves out, two of one
   light close to each other become the heavier one.

| | Open ground (`ProbeStructurePlacementSettings`, `ProbeAirSettings`) | Rooms (`ProbeRoomStructure`) |
|---|---|---|
| Cell, layer step, height of the air | 1 m, 0.5 m, 3 m | 0.5 m, 0.25 m, 3 m, over columns of 0.25 m |
| Low and high probe over the floor | 0.5 m, 2.5 m | 0.45 m, 2.2 m |
| Outline straightened to; least face; least turn | 0.75 m; 1.5 m; 30° | 0.3 m; 0.6 m; 30° |
| A site inside its light | 0.75 m | 0.35 m, at a corner 0.2 m from each wall |
| Spacing at a turn, an edge, the rim | 1.5, 2.5, 8 m | 0.8, 1.5, 4 m |
| Support of a large volume | 12 m | **Fill every** (3 m) |
| Merge distance; reach of the last pass | 1 m; 1.5 m | 0.5 m; 0.6 m |

**Open ground density** (`ProbeDensity`: Sparse, Balanced, Dense, Maximum) multiplies the open ground's spacings (turn,
edge, rim, support, the shadow's side) by 1.5, 1, 0.7 or 0.5. It never touches the merge distance: that is what one
probe is, not how many there are.

What a room adds:

- the openings first, from `ProbeCandidateGenerator.AddOpenings`: a pair across a door between rooms, a window's
  pair on both faces; an opening up to 1.5 m wide has one line of them in its middle, a wider one a line at each jamb,
  and a window whose low and high probes would stand closer than 0.5 m one height;
- along a wall where the floor rises, a site every 0.75 m of rise and at the foot and the head; under a slab that
  starts a metre or more lower than the ceiling beside it, a support by each wall that carries it, its place read by
  rays at the real edge and not at the cells' (`.Cover.cs`). A mouth's support is never replaced by a probe in air
  whose ceiling is a metre higher or lower, and two sites on floors a metre or more apart never replace each other.
  They were added because a flight of stairs leaked through its own slab;
- the lamps' pools last (`Lamps`): on the lamp's axis, 1.2 m off what it lights or half way, past its own fixture
  (0.4 m), none under 0.6 m of room, one for lamps closer than 1.5 m. Baked and mixed point, spot and area lights;
  Bakery's Point Light and Light Mesh through their serialized fields, with no reference to Bakery.

`ProbeLayout` still runs after a room's placement, but asks only for heavy errors (`FixLeak` = `HeavyLeak`).

## The checks

**Heavy and light errors.** `LeakThreshold` (0.1) is the share of light from behind a wall that is *reported*.
`HeavyLeak` (0.25) is the share that gets a *probe*. It was 0.5 until 2026-12-22: that left about 580 places of
Level_Plan between 0.25 and 0.5 unfixed.

**The referee** (`ProbeStructurePlacement.Referee`) is all that is left of repairs on the open ground by structure.
After one measurement of the whole set, a place of the player outside the probes gets a pair, and one with a heavy
leak a probe at the place itself, none closer than 4 m to another on its floor. The rooms' places with heavy leaks
are taken too, since the street's probes can spoil a room through its wall (Level_Plan, 2026-12-22: 37 bad places of
the Market with the rooms' probes, 253 with the street's added). `TakeBackHarm` takes back a referee's probe that
did more harm than good to the places whose blend reads it, each counted by the probe's weight there; a pair through
a wall (`ProbeWallPairs`) must have done some good. How far a place's light moved is read from the light it really had:
the measure keeps the light under `LeakThreshold` too (`ProbeQualityReport.Slight`). Taken to have been at the threshold,
ten places lit from nothing to 0.17 counted for no harm. A place's error is its share of light from behind a wall squared
(a place outside the probes counts as 1), and harm and good are the error moved. By the plain share a broken window at
0.79, plain to see, lost its probe for ten places at 0.17 or less, and a pair stayed that lit an entrance from 0.22 to
0.44 for taking 0.27 off three places together.

**What is left** (`ProbeRun.RefereeLeft`), up to two rounds over the set as the referee and the pairs leave it: the
places lit heavily now (a pair can make one after the referee has looked), the groups and the objects below. A round's
probes are measured together and each must have done some good; the second round answers what the first one's
probes lit. A place whose
probe was taken back gets no other, an object only one half a metre or more from it.

**Groups** (`ProbeStructurePlacement.LeakGroups`): places each lit a little through a wall, too little for the referee, by
one and the same probe. The set is measured with the referee's probes in it (one of them is often the probe that lights
the group); where a group takes `GroupLeak` (1.0, a whole place's light) or more within the referee's spacing, one probe
goes to the place that sees the most of it, and stays only if the places' light got better with it. On a real level: 14
probes, 649 places lit from behind a wall down to 579.

**Objects** (`ProbeStructurePlacement.ObjectProbes`), in the same rounds and over the same measure: an object takes its
light at one point, most often the middle of its model, where no probe can stand. One with more than `HeavyLeak` of it
from behind a wall gets a probe in the nearest free air that point sees past its own surfaces, at its height and at most
2 m off, passing over a spot where a probe stands; none where another object's probe stands within `ObjectSpacing` (2 m) in its sight. `TakeBackHarm` holds them to
the objects and the player's places alike. On a real level: 36 probes, 47 objects with a heavy leak down to 15, and with
the light counted as above 574 places lit from behind a wall down to 551. Two lamps against
a ceiling and a pouf on the floor got none, most likely for want of free air at their height (inferred, not logged).

**Clearing from colliders** is one query, the same in the run, in the measure and in the refinement after a bake:
`Physics.CheckSphere` of 0.05 m in the scene's physics world, on the default raycast layers. A volume on Ignore
Raycast is no wall. A blocked probe searches for a free place first; if none fits it is rejected.

**The final pass** (`ProbeFinalPass`) is the one step that sees the rooms' probes, the open ground's and the kept
ones together. It merges a probe into another closer than 0.6 m with nothing between, and moves one out of a
collider by half a metre at most. Probes at openings, kept ones, the sides of moving leaves and hand-placed ones are
not touched, and two of the open ground are left to their own placement. Then the set is measured again, and what
made a place worse is taken back: one that had no problem and has one now, and one that had, left outside the probes or
with over 0.1 more of its light from behind a wall (a lamp went from 0.23 to 0.61 while only the former counted).

**The measure** (`ProbeQuality`) is one for every way of placing and for the draft: the whole set as Unity
tetrahedralizes it, against the rooms' places of the player, the open ground's and the objects lit by probes. It
counts places outside, places with light from behind a wall, probes in colliders, pairs closer than 0.6 m (the two
sides of an opening apart). Compare two calculations by this line, never by the numbers each step counted for
itself.

**Weights** (`ProbeWeights`). No two probes are merged without them. A weight is what the probe was put for times
how closed its place is (surfaces within 1.5 m along 26 directions). The lighter goes. The one left keeps its place
when it is heavier by a quarter or the two places differ; only two alike on a straight run become one between them.
The sun counts too: a place at a shadow's edge weighs twice, and a lit and a shaded place are never alike. Before
weights, the middle of two probes was taken whatever stood round them.

**Roles** (`ProbeRoles`) is the one table of what follows from a probe's purpose: whether it may be thinned, its
weight in a merge, its rank in the final pass. Before it four places decided this apart and disagreed.

**Moving objects** (`ProbeMovingCentres`): the probe at a door's or a crate's centre stands inside the object on
purpose; no check moves it, and the measure counts it apart. A leaf in the bake darkens a probe inside it, so it
gets one on each side: for a hinged leaf at the middle of the quarter it sweeps, 4/(3π) of its width from the hinge
(0.38 m for a 0.9 m leaf). Parts of one model under one scene root closer than 0.3 m are one object: a car's seven
windows once made a clump of 17 probes. Larger than 6 m: none.

## Rays

`ProbeGeometryIndex` is the only way to ask the scene's triangles from the probes. It answers through, in this
order:

1. **Native** (`TriangleRays`, the `meshlab-rays` plugin; [NATIVE_RAYS](../Native/NATIVE_RAYS.md)). Agrees with the
   tree up to ties. Switch: **Fast Ray Queries** in Project Settings, Mesh Lab, Debug.
2. **Burst** (`ProbeBurstRays`, com.unity.burst 1.8 and com.unity.collections 2.1 or later), through the hook
   `ProbeRayAcceleration`. Bit for bit the C# answers (`ProbeBurstRaysTests`).
3. **C#** (`TriangleBvh`). Also a query whose filter is a delegate, and a tree deeper than the kernel's stack.

A filter is a `ProbeSourceFilter`, built once for a pass: each new one costs a call per source.

Burst against C# on a replica of Level_Plan (before the native library; other editors running), the same 2,633 room probes and
730 of the open ground: rooms 1,020 to 971 s, open ground 159 to 101 s, the final check 48 to 33 s, coverage and
leaks on the final set 49 to 32 s, supports 21 to 6 s, the clean-up 15 to 5 s. In the rooms rays were about a
twentieth of the time: reading a room, its space and its use points, and the passes over the tetrahedra, are the
rest. Speeding the rays up further will not make rooms fast.

`ProbeTimings` writes the time of each phase into a result's notes. The A* graph is read from its cache's bytes on a
worker because the package's own load held the editor for 718 ms on Level_Plan (155,000 nodes).

The scene is read in steps of an update's slice (`ProbeOutdoorScope.ReadSteps`, `ProbeSceneCapture.CaptureSteps`,
`ProbeColliderCapture.Steps`, `ProbeMovingCentres.FindSteps`; each has its one-call form, the same steps drained), the
triangles made of what was read on a worker. What does not change with the region is read once: the rooms' keys and
boxes, and the scene's renderers, colliders and lamps in the order of the Hierarchy (`ProbeSceneObjects`), out of which
each room of each pass picks those its box meets. The final pass reads no colliders and no lamps: it measures links and
coverage, not the space. An open space's NavMesh is built by Unity's asynchronous update, which ends only when the
editor has frames: a test that advances a run in a loop sets `ProbeRun.NavMeshInSteps` to false.

The object lists are a sliced index of live objects, not an immutable scene snapshot. `ProbeRun` listens for scene
changes, scene closure and project changes (including asset reimports). A notification cancels its workers and stops
resuming scene-reading steps; it publishes no result. Project changes are deliberately conservative and can cancel a
run after an unrelated asset edit. Scripts that mutate data without notifying the editor must explicitly restart the
calculation. `Dispose` hands unfinished workers and their cancellation source to `UiJob` before releasing its own reload
lock. Iterator cleanup releases that lock even when cleanup throws. `ProbeNavMeshBuild.Run` is single-use; disposing
its enumerator releases native data too, and an owner disposed between slices cannot resume allocation.

## After a bake

The thresholds below are the defaults of the step's **Fine-tuning**.

**Dark probes** (`BakedProbeCheck`, **Find Dark Probes**): the average light (the constant SH term as luminance) at most
0.001, or under a fifth (**Dark: times darker**, 5) of the median of the probes it shares an edge with.

**Missing and unneeded probes** (`ProbeBakedPrediction`, **Find Missing and Unneeded Probes**): each probe is taken out
and its light predicted from the others as Unity would. The error is over 32 directions, relative to how bright the
place is (at least 0.02); probe occlusion counts when the bake has it. Probes are coloured so that no two neighbours
share a colour and each colour is taken out at once: a few dozen tetrahedralizations for a level, not one per probe.

- Error over 1 (**Missing: light off by**), or occlusion off by a half: too few probes there. An edge of 3 m or more
  (**Missing: farther than**) to a neighbour that differs as much, no collider between, a floor within 2.6 m under its
  middle: a gap.
- Error under 0.05 (**Unneeded: off by less**): redundant. Colour counts too (shares of red, green, blue off by over
  0.03): a probe by a warm lamp among white ones of the same brightness holds what they do not.
- A probe on the hull has nothing to predict it and is never redundant.
- `TakeOut` takes only probes no two of which are neighbours: each was measured with its neighbours in place.
- A gap is called the sun's shadow only when `RenderSettings.sun` is a Mixed Shadowmask light, its channel is its
  own and that channel itself changes. Else it is "Shadowmask": an occlusion change alone does not say which light.

On a baked level of 6,800 probes the median error was 0.25 and the 90th percentile 0.8; nearly every gap over 3 m
crossed the sun's shadow on open ground.

**Refine the Draft from the Bake** (`ProbeBakedRefine`) does both checks' work on the draft at once, and measures the
bake first when that was not done. It is refused unless at least half of the draft's probes stand where a baked one
does (`DraftNotBakedWords`): an empty draft, or another group's, would take the few missing probes alone, and the
write would put them in place of the whole baked group. A dark probe moves towards a lit neighbour, 0.25 m a step and
1.5 m at most, to the first free place in its sight, 0.5 m from others; with none it is deleted when it stands in
geometry. `ProbeRefinePath` checks the whole way: leaving the solid it starts in is no permission to cross the next
wall. Redundant neighbours of a dark probe wait for the next bake. The draft's identity and version are checked before
every resumed step.

The bake says where a probe is wrong, not what the light is a step away. So the loop is write, bake, refine, a round
per bake.

**The light debug export** (`ProbeLightDebug`, *Tools ▸ Mesh Lab ▸ Diagnostics ▸ Light Probes — Export Light Debug*,
with **Show Debug UI** on) is for work on placement cues away from the project. It writes tab-separated files under
`Logs/MeshLabLightDebug/`; about 1.5 minutes on Level_Plan.

| File | Holds |
|---|---|
| `summary.txt` | Pipeline, mixed lighting mode, counts of baked probes against the scene's (a difference: the bake is of another layout), ray lengths, the box read |
| `baked_probes.tsv` | Per probe: SH (L0 per channel, L1 length), open sky (share of 160 rays that leave the geometry), whether it sees the sun, albedo round it, lamps seen and unseen, its reflection probe, its room |
| `reflection_probes.tsv` | Box, importance, blend, baked texture, mean luminance of each cubemap face |
| `materials.tsv` | Base colour, the texture's mean colour, the albedo of both. -1: the texture could not be read or is transparent all over; such ones are left out of the means and counted in the summary. A shader or texture that did not load reads as white |
| `lights.tsv`, `scene_probes.tsv`, `moving.tsv` | The lights; the probes of the scene's groups; the moving objects' probes and why an object got none |

Rays pass what the bake does not see (no Contribute GI, glass). If the geometry in the box is past the snapshot's
limit, the ray lengths are halved, down to 50 m, and the summary says so.

## The draft

`ProbeDraft` stands between a result and a `LightProbeGroup`, per scene under `Library/`. A new result replaces only
generated probes nobody touched. Added, moved and pinned probes stay, and a place a probe was deleted from stays empty
(within 0.1 m). A group carries no rooms and no purposes, so probes loaded from one count as placed by hand until the
next result covers their place: a loaded probe that is not pinned stays only where the calculation did not work. A
write is one Undo step and is read back and compared. Whether a draft is written is read from its group (`IsHeldBy`:
the same probes in the same places) and not remembered, so it holds after an Undo or an edit of the group by hand.

Calculating and editing change nothing in the scene. What does, each as an Undo step: the write, and in the **Groups**
step a group's tick and **Remove Duplicates**. The areas and the draft take part in Undo too, though they live outside
the scene; each tells its own steps from the rest (`ProbeAreaUndo.Restore`, `ProbeDraft.TookUndo`), so an Undo elsewhere
leaves them alone.

`ProbeSceneChanges` says whether an editor change touches what a run read (geometry, colliders, the Hierarchy); a
group or a light does not. A result out of date cannot be taken into the draft.

## The old way, by rounds: what it measured

Kept because the numbers say what not to try again. The rounds put a pair of probes at the places whose light was
wrong, measured again, and at the end took out, merged and supported. All on Level_Plan or its replica, December
2026.

| Tried | Result |
|---|---|
| Pairs across the sun's shadow where an edge between two probes crosses it | Places with the sun off by over 0.25: 18 % to about 13 %, for some 2,500 probes. A pair at the edge's middle or a probe on the crossing did less |
| Two such passes against one | 3,359 probes against 3,054; leaking places 338 against 328 of 16,893. One is enough |
| No limit between pairs of rounds against 1.5 m apart (crossings 0.75 m) | 5,561 probes against 4,627; probes with three others within a metre 511 against 83; sun wrong 14.7 / 11.3 % against 15.1 / 12.4 % (west / east) |
| Crossings 1.5 m apart | 11 such probes, but the sun wrong at 16.6 / 14.9 % |
| `Compose`: supports for probes that light a room through a wall | 166 supports at 2,868 street probes or fewer: rooms' failing places 2.45 to 1.88 %, all 4.46 to 4.08 % |
| Merging at 1.25 m, target 2 % | 657 of 4,660 probes out, piles 79 to 3 |
| How many probes the rounds put by themselves | 1,791 of 4,242 (2026-12-17) |

A pair at a failed place piles up by a shadow no probe sees whole (a car's, a skip's): the reason the structure way
exists.

## Limits

- Terrain colliders are not read: ground made of a Terrain is missing. The tab warns of it before a calculation and a note
  counts them after.
- The player's reach depends on colliders; a room without them is reachable everywhere.
- A room's box is in world axes. Beside a room turned to the axes the open ground's probes keep further away than
  its walls are. Found rooms have turned boxes.
- An obstacle thinner than a column (0.5 m) can be missed by the open ground's rays.
- The structure of the Hierarchy goes by mesh boxes: a room of small pieces only, or one whose floor is filed
  elsewhere, reads as no room, and a prop the size of a wall counts as one.
- A lamp gives one probe on its axis: none at the edge of its pool, none for a lamp of the open ground. An emissive
  mesh is no lamp.
- Before a bake only the sun's shadow is known. Lamps and bounced light are not.
- A room open to the sky (a ruin) is classified by one test, under 35 % of the sky (`RoomSky`).
- A result is of the scene at the moment of Calculate.
