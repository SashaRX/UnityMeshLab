# Light Probes placement: audit and the next scheme

Research of 17 and 18 December 2026: an audit of the calculation behind the Light
Probes tab at version 1.2.586, read from the code and from the Level_Plan run
reports of 16 and 17 December (7509 probes, 962 s). It says where each probe came
from, where the stages worked against each other, and what was to replace them.
Comments in `Editor/Probes` name its sections, so their numbers stay.

How the calculation works today is in [LIGHT_PROBES](LIGHT_PROBES.md); what other
tools do is in [PRIOR_ART](PRIOR_ART.md).

Nothing here was measured in Unity by the author: the numbers are the reports',
the causes are read from the code unless a line says otherwise.

## What came of it

Read in the code on 2026-12-23. Sections 1 to 3 describe the calculation before the
scheme; it still stands in the code as the *(old)* choice of **Placement**, to be removed.

| Step of section 5 | State |
|---|---|
| 1. Roles | Done: `ProbeRoles`. A few readers of reason words are left beside it: `ProbeResultSummary.ClassOf` (a probe's colour), `ProbeMovingCentres.IsCentre`, the count of repairs in `ProbeRun`, the count of the shadow volumes' probes in `ProbeStructurePlacement`, and in `ProbeOutdoorOptimizer` `IsEnvelope` and the mark of a support (`SetCause`) |
| 2. Openings joined | Open. A room still puts its own pairs (`ProbeCandidateGenerator.AddOpenings`), and `ProbeQuality` counts the two sides of an opening apart |
| 3. Object corners outside; the windows' outer face left to the open space | The corners are done in both ways of placing. The outer face is still the room's (`AddOutsideOpenings`) |
| 4. The air as one volume | Done for the open space over its columns of floors (`ProbeAirField`, `ProbeOutline`, `ProbeStructurePlacement`), not as one voxel grid of the level. There is no `ProbeSites` type: the sites live inside the placement |
| 5. The same for rooms | Done: `ProbeRoomStructure`. The room's layout (coverage, thinning) still runs after it |
| 6. The last pass and the referee | Partly. Both exist; the set is measured whole, not only where it changed, and a room's layout still adds and thins. `Prune`, `Trim`, `Compose`, `SunGaps` run only in the old way |
| 7. The old stages removed | Open |

Of section 4.5: a room with no probes gives its places to the open space
(`ProbeOutdoorSurface.OpenWithoutRoomProbes`). The times of 4.6 were not measured.

## 1. The pipeline (as of 1.2.586)

A run (`ProbeRun`) is two calculations that share almost nothing, and three
clean-ups after them.

### 1.1 Rooms (`ProbeRun.RoomByRoom`)

Per room, on a voxel grid of the room's box:

1. `ProbeSpaceAnalysis.Run`: solid / free / reachable cells, leaks, portals.
   A room with no cell the player reaches has no volume at all.
2. `ProbeCandidateGenerator.Run`: probes **by structure**: portal pairs, the
   room side and the outer face of windows, corners, protrusions, furniture
   tops and feet, lamps, then `AddFill` in the open middle.
3. `ProbeLayout.Steps`: probes **by error**. Use points (where the player or an
   object is) are located in the tetrahedra; a point outside them gets a
   Coverage probe, one taking weight from behind a wall an Isolation probe.
   Then `Thin`, `PruneIsolation`, `Optimize` take probes out again.
4. `ProbeAssembly.Merge` joins the rooms (duplicates within 0.35 m), pass 2
   (`RefineAndMeasure`) repeats step 3 per room against its neighbours' probes,
   pass 3 measures.

### 1.2 Open space (`ProbeRun.OutdoorSteps`)

On columns of floors the player reaches (`ProbeOutdoorSurface`):

1. `ProbeOutdoorPlacement.Place`: probes **by structure**, taken in a fixed
   order of kinds, each kind with a spacing: shadow outline (`ProbeShadowEdges`),
   entrances, wall corners (columns' and `ProbeWallCorners`), cover edges, sun
   edges, rim, fill.
2. `ProbeOutdoorOptimizer.Run`: probes **by error**, in this order: `Rounds`
   (`AddChecked` pairs at the worst places, `Prune`, `Trim`, the budget),
   `SunGaps`, `Clear`, `Merge`, `GroundSupports`, `Clear`, `Compose` (supports
   in the rooms), each followed by a whole measurement of every place.

### 1.3 After both

`ProbeRun.FinalPass` (`ProbeFinalPass`: probes out of colliders, close pairs
merged, changes that harmed a place undone), `ProbeMovingCentres`, and after a
bake `ProbeBakedPrediction` / `ProbeBakedRefine`.

## 2. Where a probe comes from (Level_Plan, 17.12 23:45)

| Source | Probes | By |
|---|---|---|
| Rooms, all kinds | 3897 | structure + error |
| Open space, shadow outline | 1145 | structure |
| Open space, supports of a repair | ~1100 | error |
| Open space, check additions (outside / leak / sun / sky) | 969 | error |
| Open space, cover edges | 293 | structure |
| Open space, wall corners | ~60 (16 aslant) | structure |
| Room windows (inside + outer face) | 369 | structure |

About half of the open space still stands because a check failed, not because
something is there. In 21 rooms nothing stands at all.

## 3. What is wrong

### 3.1 Four notions of a probe's importance

What a probe is worth is decided in four places that do not know each other:

| Where | How | Used by |
|---|---|---|
| `ProbeLayout.Removable` | purpose is `FurnitureEdge` or `Coverage` | room merge, thinning |
| `ProbeWeights.OfPurpose` | purpose → 1 / 1.5 / 2 / 3 / Fixed | final pass, outdoor merge |
| `ProbeOutdoorPlacement.Priority`, `Pinned` | **the reason's text** (`StartsWith("Outer corner of a wall")`, `Contains(", the pair on the place's side of the wall")`) | outdoor merge, prune, trim, budget |
| `ProbeFinalPass.Probe.rank` | set by `ProbeRun` per origin | final pass without weights |

A room's corner is 3, an open-space corner 4 × its weight, a room's opening is
Fixed, an open-space entrance is "pinned". 25 decisions in `Editor/Probes` read
a reason string; a stage that appends to a reason (`; taken out to keep to the
budget…`) can change what a later stage thinks the probe is. Every complaint of
those two days ("merge by a system of priorities", piles at one place while
another is empty) ended in one of these tables being patched alone.

### 3.2 Structure is found twice, differently

A wall corner is found by `ProbeCandidateGenerator.AddCorners` in a room (voxel
clusters, 35° / 60°) and by `ProbeOutdoorPlacement.Corners` +
`ProbeWallCorners` outside (column patterns, outline polygons). An opening is a
portal pair in a room and an "entrance" outside; both are placed, and the final
pass leaves them as "opening pairs" 0.3 to 0.45 m apart (152 portal pairs in the
report). A room window gets up to four probes inside and four on the outer face
whatever the open space puts in front of it. Props (a van, a crate, a stall)
have corners in a room (furniture) and none outside.

### 3.3 Add, take out, add again

One measure (a place takes weight from behind a wall) drives six stages that
each add or remove on their own: rooms' Isolation + `TakeBackUseless` +
`PruneIsolation`; outside `AddChecked` + `Prune` + `Trim` + `GroundSupports` +
`Compose` (875 supports tried and taken back for 430 kept, 171 s). Each ends
with a measurement of all ~85 000 places (1.8 s each, 136 calls, 241 s). A
probe's fate depends on the order of stages more than on what it stands for:
the shadow probes were first pruned (351 of 841 lost), then exempted, then
re-weighted.

### 3.4 A room is all or nothing

A room's probes need a reachable cell, an architecture floor, a box that holds
free space and a zone that the rules name. When one is missing the room is
silently empty (FairStall, the service garage, tents, roofs: 21 rooms) and
nothing else is asked to cover it: the open space leaves "its" places closed.

### 3.5 Time

962 s for a level is two thirds measurement of things that did not change:
rooms 627 s (93 rooms one at a time, each its own grid, candidates 125 s, use
points 90 s), open space 335 s (places measured 241 s, Compose 171 s inside).

## 4. The next scheme

One idea: **a probe stands at a site, a site is a feature of the scene, and one
list of sites serves rooms and open space alike.** The error check stops being
a source of probes and becomes a referee.

### 4.1 `ProbeRole`: one typed importance (refactor, no change of result)

A probe's role:

`Manual`, `MovingCentre`, `Opening` (portal, entrance, window), `Corner`
(walls, protrusions), `ShadowVertex`, `ShadowRun`, `CoverEdge`, `ObjectCorner`,
`ObjectEdge` (furniture, props), `Support`, `Lamp`, `Rim`, `Fill`, `Repair`.

`ProbeRoles` is the one reader (`Room(purpose)`, `Outdoor(reason)`) and the one
table: weight, the open ground's priority, whether a clean-up may take it.
`Removable`, `OfPurpose`, `Priority`, `Pinned`, `ForTheLightsChange` and the
budget's order read it; no stage reads a reason itself (the reason stays as
words for the report). The first PR keeps today's numbers, so the tests stand
and the result is the same; the table still has two columns (a corner is 3 in a
room's merge and 4 on the open ground) that become one with 4.2 and 4.3, when a
site carries its role from where it is made.

### 4.2 `ProbeSites`: structure once

One pass over the scene's geometry (rays through `ProbeGeometryIndex`), not
per room and not per column:

- **Openings** from the leaks and portals of the space analysis and from the
  doorsteps of the surface, joined: one opening, one set of probes (jambs low
  and high on each side), owned by neither room. Ends "opening pairs".
- **Corners** from the walls' outline at two heights (the polygon reading of
  `ProbeWallCorners`, which is already orientation-free), indoors and out.
- **Object corners**: top and bottom corners of the oriented box of each static
  object over a size (van, garage, stall, crate stack), outside as in rooms.
- **Light features**: the vertices of the shadow's outline, cover and arch
  rings, lamps' pools.
- **Fill**: a coarse lattice only where no site is within the fill spacing.

A site carries its role, its weight (role × `ProbeWeights` surroundings) and
the feature it came from, so the report can say "this van: 8 sites, 6 kept".

### 4.3 One selection

Sites are taken heaviest first; a site is skipped when a kept site of the same
side of every wall stands within the radius its role gives (weighted Poisson
disc). That is today's `Taken` / `Merge` / `ProbeAssembly.Merge` /
`ProbeFinalPass` close-pair merge as one rule applied once. No stage adds a
probe that a later one must merge.

### 4.4 The check as a referee

One measurement of the player's places against the selected set. A place that
fails **heavily** (leak over `HeavyLeak`, outside the probes) asks for a
`Support` site at the wall it leaks through, which enters the same selection
with its own weight. Light failures are left to the blend and reported. One
round, at most two; no Prune, Trim, Compose as separate stages.

### 4.5 A room is a label, not a container

Sites exist whether or not a room's volume was found; the room only names them
in the list and the report. A closed stall or a garage the player cannot enter
gets its openings, corners and object corners like anything else. `ProbeRoomRun
.Empty` then means "nothing is there", not "the analysis failed".

### 4.6 Time

Measure only what changed: a probe added or removed changes the tetrahedra in
its neighbourhood, so only the places inside the changed tetrahedra are located
again (the lookup is already by cells). With one or two rounds instead of 136
measurements the open space's 335 s should fall under a minute; the rooms' use
points and candidates run for all rooms on the workers at once, not one room
read ahead. To be measured on Level_Plan, not promised.

### 4.7 The air as one volume: slices, light volumes, the last pass

What 4.2 to 4.4 stand on. Today the rooms have a voxel grid of their air and
the open space has columns of floors; the sun's shadow is an outline on the
ground at two heights. The next scheme reads the level's free air once:

- **The air in voxels.** One grid of the free air over the whole level, rooms
  and open space alike (`ProbeVoxelGrid` grown to the level in tiles), each
  cell with what it stands in: the room's label or none, how much of the sky
  it sees, whether the sun reaches it, how far the nearest surface is.
  (As built, `ProbeAirField`, a cell keeps no share of the sky: its light is
  read by the ray to the sun and the one straight up.)
- **Slices.** The grid is read a layer at a time, at the heights the probes
  stand at and between them: a layer's free outline gives the corners of walls
  and objects, the openings and the passages as polygons, the same way for a
  room and for a yard. The slices are also what the debug view shows.
- **Light volumes.** Cells of one light (sun / shadow, open sky / covered, a
  room's light) joined into volumes in 3D. A shadow is a volume with faces and
  vertices, not a line on the ground: a probe stands at a volume's vertices and
  along the edges where three volumes meet, low and high by the volume's own
  height (the top of a van's shadow, the pool of light under an arch).
  Done for the sun's shadow (asked for on 18.12: probes by the shadow's volume,
  where it touches the thing and where it begins, then along the penumbra): cut
  along the sun a shadow is a wedge, tip on the ground, foot at what throws it,
  top at its edge, the slanted side between. Each shadow-side corner of the
  ground's outline is a tip; a ray to the sun gives the top (a pair at the
  thing's edge), a ray down beside the thing the foot (low and high), and the
  slanted side a pair every `PenumbraSpacing` past the penumbra, every
  `ShadowHighSpacing` once the pair is more than `ShadowHigh` (3 m) over the
  floor. Over the air's 3 m these are read by rays, not cells
  (`ProbeStructurePlacement.ShadowVolume.cs`).
- **Sites.** The vertices of the slices' outlines and of the light volumes are
  the sites of 4.2, weighed by role and by how much the light differs across.
- **The last pass and the last refinement.** After the selection, one pass over
  the whole set: each probe moved within its own light volume to where the
  blend's error over the places round it is least (never across a volume's
  face), pairs that the move brought together merged by weight, and only then
  the check's additions for heavy errors, measured locally. Shown in the
  report as its own stage with what moved and what it gained.

## 5. Order of work

Each step a PR that leaves the tab working; a run report of Level_Plan between
them.

1. `ProbeRole` + `ProbeRoles` table, every priority read from it (no change of
   result).
2. Openings joined: one probe set per opening for the room and the open space.
3. Object corners in the open space (top and bottom), room windows' outer face
   left to the open space where it has probes.
4. The air as one volume (4.7): the level's voxel air with its light, the
   slices and the light volumes, shown in the debug view first; then
   `ProbeSites` from them + one selection for the open space, behind a switch
   beside the present placement; compared on Level_Plan by count, failing
   places and time.
5. The same for rooms; the room as a label. Done: `ProbeRoomStructure` (the
   room's reachable voxel air as places, `ProbeOutdoorSurface.FromSpace`, the
   same `ProbeAirField` and `ProbeStructurePlacement` at a room's scale; the
   lamps and the room's check after it), behind **Placement** in the rooms'
   Fine-tuning, on by default. Kept for now: the room's layout (coverage, thinning)
   after it.
6. The last pass with the last refinement (4.7) and the referee check with local
   measurement; `Prune` / `Trim` / `Compose` / `SunGaps` out.
7. The old stages removed, settings in the tab cut to what is left.
