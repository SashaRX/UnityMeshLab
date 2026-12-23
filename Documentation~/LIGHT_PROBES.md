# Light Probes

Open **Tools → Mesh Lab → Open Mesh Lab → Light Probes**. The tab calculates where
light probes belong in a level's rooms and on its open ground, lets you edit the
result, and writes it to a Light Probe Group. Calculating and editing change
nothing in the scene. What changes it, each in one Undo step: **Write**, and in
the **Groups** step a group's tick and **Remove Duplicates**.

The tab works in steps, the column at its left: **Areas** (optional: which parts
of the scene are street, rooms or left out, the volume the calculation stays in,
and which rooms the hierarchy and the geometry show), **Calculate** the rooms and
the open ground, **Draft** (take the result, edit it in the Scene view, write it
to a group), and **After a Bake** (which probes came out dark, which are not
needed, where one is missing). **Groups** lists the scene's groups. A panel in the
Scene view holds the legend, the toggles for links, problem places and dark
probes, and **Next problem ›**; **Scene Panel** in the header takes it off and
leaves the probes drawn, **Show in Scene** beside it turns all of the tab's
drawing off.

## What the calculation needs from a scene

A scene is read by its **Scene Rules** (the button in the header, or
**Edit → Project Settings → Mesh Lab → Scene Rules**). One set of rules serves
the whole project:

| Rule | Default | Meaning |
|---|---|---|
| Room Name Prefix | `Area_` | An object whose name starts with it, with renderers under it, is a room |
| Open Ground Container | `OutdoorArea` | An object named as a room under (or itself) one of this name is the street, not a room |
| Shell Container | `StaticModules` | Children of a room holding its walls, floors, ceilings |
| Object Container | `StaticModules`, `StaticProps`, `DynamicProps` | Children of a room holding what stands in it |
| Glass Word | `glass` | A material with one of these in its name is glass |
| Transparent Is Glass | on | A transparent material is glass too |
| Ignored Namespace | `MagicLightProbes` | Objects carrying components of these namespaces are skipped |
| Probe at Centre | none | An object carrying a component of one of these types (class name, or with its namespace) gets a probe at the centre of its moving renderers, or two at the sides of a leaf in the bake (below) |
| Reference Root | `Probs` | Hand-placed probes under an object of this name are compared with the result |
| Player Layer | 3 | Colliders that collide with this layer stop the player |

A room is the object, not its name. Where buildings repeat a module's room
names, each room is known by its path in the Hierarchy
(`BigBuildings/Univer/Area_0_0`); a room whose name is its own is known by the
name. The room list shows where such a room is, a run and the draft use the
path, and a draft of an earlier version is filed under the paths by where its
probes stand.

A room is the box around its renderers. The player's reach is found from the
colliders that stop the player layer, so a room needs colliders on what the
player cannot walk through: without them the whole room counts as reachable,
furniture included.

A probe tool's own helper objects are not the only thing a scene may hold that
the rules get wrong; the **Areas** step (below) corrects them per scene.

Two kinds of openings are read as well as walls: a door or window leaf that is not
baked into the lighting (no Contribute GI flag) moves, so it closes no opening and
the probes go on both sides of it; and one object larger than 6 m across (a
level's networks or pipes as one prefab) is read as its children, so it is no
single piece of furniture that closes every opening it touches.

A moving object (a network door, a breakable pane, a loot crate: an object whose
component is named in **Probe at Centre**) gets one probe at the centre of its
renderers that are not baked into the lightmaps; baked parts (a frame) do not
count, and a moving object under another (a pane in a door) gets its own. The
probe stands inside the object on purpose: no check moves or removes it, and the
draft's checks leave it be. A flat one (a mark on the floor) gets it 0.5 m over
it; one wider than 6 m holds many objects and gets none. One in a room's box is
the room's calculation's; one outside every room is Open Space's, fixed as the
rooms' probes are and outside its probe budget. Probes closer than the minimum
spacing are one. The object takes its light at that probe, so it is no use point
of its room's repairs, and the measure of the whole set counts such a probe
apart from the probes in colliders.

A leaf that takes part in the bake (Contribute GI with Receive GI from the
probes, casting shadows: the door leaves of Level_Plan) shades a probe inside it,
and the bake darkens the probe at its centre. Such a leaf gets two probes
instead, one at each side, at the height of its middle, as it stands in the
scene. A leaf on a hinge (a transform of it at an edge of the leaf) gets them at
the middle of the quarter it sweeps opening to that side: 4/3π of its width from
the hinge along the closed leaf and off it (0.38 m for a 0.9 m leaf), where its
renderer's centre is while it opens. A leaf with no hinge (it slides) gets them
straight off its middle, half its width off, at most 0.6 m. Either is at least
0.15 m off its face. A side in a collider comes in towards the leaf by 0.1 m at a
time and is left out if it stays in one. The object's other renderers (a pane in
the leaf) get no centre when it falls in the leaf; a leaf out of the bake keeps
its probe at the centre.

**Calculate** is for enclosed rooms. A room open to the outside is reported as
not enclosed (see below) and gets fewer useful probes. The ground outside the
rooms is the other half of the same calculation, the **open ground** (Open
Space, below).

## Areas

An area is a part of the open scene picked by hand, kept per scene under
`Library/MeshLab/ProbeAreas` (never in the scene or in git). **Street**,
**Rooms**, **Exclude** and **Volume** under **New area** add one of the objects
selected in the Hierarchy, or an empty one with none selected; each picks the
union of:

* objects from the Hierarchy (**Add Selected**; found again after a rename or a
  move; a lost one is listed as missing),
* a rule: name prefix, tag and layer, every field that is set must match; the
  highest matching object is picked with all under it,
* boxes (**Add Box**), moved and sized in the Scene view with **Edit** on.

| Kind | What it does |
|---|---|
| Street | Open ground wherever it is filed: Open Space takes its colliders as the region when nothing is selected, and a zone under it is no room |
| Rooms | An object holding zones names them as a group; an object holding none is a room itself |
| Exclude | Its objects are not read at all, and the open space puts no probe in its boxes |
| Volume | The calculation's volume: its boxes and the boxes around its objects. With one on, nothing outside is calculated |

An area can be switched off without deleting it. With no areas the project's
scene rules alone apply.

### The calculation's volume

A **Volume** area bounds the whole calculation: draw one box over the part of
the level that matters, or add the object that holds it (its box is the box
around its renderers and colliders). Several boxes and objects make one volume.
While a Volume area is on:

* a room whose box has its middle outside the volume is not listed in **2 Calculate**
  and is not calculated;
* a room the volume cuts gets no probe in its part outside the volume, the
  probes of its moving objects (doors, breakable panes) included; the probes
  placed by hand outside the volume are left out of the comparison, and the
  draft's check asks for no probe there (it goes by the volume of the
  calculation the draft is checked against);
* the open space's region is cut to the box around the volume's boxes it
  reaches, what of that region lies in none of them is closed like an Exclude
  box, and no probe is put outside the volume. A volume that holds none of the
  open space stops Open Space with a message saying so.

An enabled Volume with no valid bounds deliberately calculates nothing; the
Areas step warns about it. Add a box or a geometry-bearing object before
calculating, or switch the Volume off.
With no Volume area the whole scene is calculated, as before.

### Rooms from the hierarchy

**Look for Rooms** in the fold **Rooms from the hierarchy** of step 1 reads the
open scene's hierarchy and says which objects are rooms, with nothing listed by
hand and no project's names built in; **Look Again** reads it anew. It goes by
four things a level's hierarchy shows whatever its naming:

* **contents**: a room holds its shell, at least three walls and floors (or one
  shell cast as one mesh) standing over half of its own footprint, in a box at
  least 1.5 m wide and 1.8 m tall. A mesh is a wall, a floor or a shell by the
  shape of its box. An object with a mesh of its own is one model, counted with
  what lies under it; a mesh switched off does not count, so a folder that
  keeps one (a placeholder on a room's root) is read through like any folder;
* **nesting**: rooms stand side by side, the layers of one room (walls, props,
  moving things) lie over each other. An object whose folders stand apart as
  rooms is a group of rooms (a level, a building, a floor) and is read through;
  an object whose folders overlay each other is a room. A folder far wider than
  the rooms beside it that holds most of them is open ground. A folder around
  one room and things outside it (a level with its one building and its ground)
  is read through to that room;
* **names**: a folder named like the rooms beside it (`Area_3` next to `Area_0`
  and `Area_1`) is a room even when its walls are filed elsewhere;
* **colliders**: a room it reads by its contents holds at least one collider
  that stops the player, on its meshes or in a folder under it. Meshes with
  nothing to stand on or bump into (background blocks, trees, billboards) are
  scenery however much they look like a room. The rooms the rules name are
  kept either way.

The rooms the project's rules and the areas already name stay as they are. The
section then shows how many rooms are named and how many it read itself (their
boxes are drawn in the Scene view while **Show** is on), the start of a name
most rooms share when it is not the project's Room Name Prefix, and what the rooms
keep their contents under: each name their folders repeat, with what it mostly
holds (walls and floors, props, nothing baked).

**Take These Rooms** adds one Rooms area named *Rooms from the hierarchy* with
the rule **Rooms from the hierarchy** ticked: the rooms the hierarchy shows
become rooms of the calculation, read again at every calculation, so a room
added to the scene later is taken too. It is the switch **Rooms from the
hierarchy** of step 2, on by default: the first **Calculate** in a scene adds the
area by itself, once. Switched off or deleted it is not added again; after an Undo
of the adding the next **Calculate** adds it again. (An area of a version before
this one keeps its old name, *Rooms by structure*.) What the rooms keep their
walls and floors under is then read as their shell whatever it is named, beside
the containers the project's rules name, and the list of problems below follows
at once, without **Look Again**. Any Rooms area can have the rule ticked; switch
the area off or delete it to go back to the rules alone.

A room the hierarchy shows and the room list has not decided yet goes into the
next **Calculate**, and that calculation decides it by the room's own space
analysis: a room with a place the player reaches under its own air is ticked
when the run ends, one with none (a box the player gets to only over its roof
or a ledge) is no room. It gives its probes up before the open space is read,
stays unticked, and its box is the open space's; the run's notes name it. A run
that is cancelled or fails decides nothing. Ticking such a room in the list
calculates it as a room from then on, and a room of the hierarchy left
unticked is always the open space's.

Under the summary the section lists what is wrong with the hierarchy for a
calculation, each with **Select** for the objects it is about:

| Problem | Meaning |
|---|---|
| Named as rooms and holding no mesh | A zone, or a folder named like the rooms beside it, is empty: not calculated |
| Rooms inside other rooms | A zone under another zone: the outer room's box still covers the inner one |
| Read as rooms and not named by the rules | Rooms the rules miss: probes come from Open Space only, until a Rooms area takes them |
| Walls and floors under no container the rules name | The rules read a room's shell from named containers (`StaticModules`); under another name the walls are read as furniture, and corners and openings are not found |
| Rooms whose boxes overlap | A probe in the shared part is filed by the box, so it may land in the wrong room |
| Many times larger than the other rooms | Several rooms or open ground may be filed as one |
| Objects in a room's box and filed outside the room | A room's furniture and walls are read from under the room |
| Outside the calculation's volume | Rooms a Volume area leaves out |

Looking for them changes nothing in the scene and nothing in the calculation
until the rooms are taken.

## The tab

The steps stand in a column on the left, in the order the work goes: **1 Areas**,
**2 Calculate**, **3 Draft**, **4 After a Bake**, then **Groups**.
Each shows its state under its name (areas, rooms ticked, the draft's probes),
and Calculate has its button right under it. (Rooms and Open Space were two
steps; a tab saved on Open Space opens on Calculate.) The chosen step fills the right side: its name, a line
on what it does, its big action button, a few plain settings and the rest under
**Fine-tuning** (a fold with **Defaults**; **(changed)** when it differs). A tab
too narrow for them shows the steps as a row of tabs instead. While a
calculation runs, its bar and **Cancel** stand in the strip at the bottom of the
Mesh Lab window. It goes on while another tab is shown, and one started while
that strip holds another tab's work waits for its end; only closing the window
stops it.

Under the header a line beginning **Next:** says what to do now, by what the
tab holds: Calculate (again when the scene changed), take the result into the
draft, write the draft to a Light Probe Group, bake the lighting in Unity, check
the bake, refine the draft from it. The button beside it opens the step that is
done in; for a result not yet taken it is **Take Result** and takes it at once.
Whether the draft is written is read from its group: the same probes in the same
places.

If Refine finishes without changing the draft, Next stops suggesting it for
the same inputs. It can suggest Refine again after the draft, measurement,
findings, selected room, thresholds or relevant scene geometry/areas change.
The hint reuses that completed result; drawing the header does not plan a
refinement.

## Calculate

One calculation with two engines inside: the ticked rooms first, then the open
ground outside them (**Open ground**, below), as one run with one progress bar,
one **Cancel** and one result (`ProbeRun.Calculation`). The open ground is
checked with the rooms' new probes and with the draft's probes of the rooms not
calculated now, as Unity will join them. With no room ticked, the button is
**Calculate Rooms Found + Open Ground** while **Rooms from the hierarchy** or
**Rooms from the geometry** is there to find some, and **Calculate Open Ground**
with both off: then only the open ground is calculated. Cancelled in
the open ground, the rooms' result stands (cut short, with a note) when no result
stood before the run; else that one comes back. **Take
Result** brings both halves in, each replacing only its own
generated probes, and **Save Report** writes the rooms' report and then the
open ground's. A street area's own **Calculate This Street** (step 1), the
right click **Calculate Only This Room** and **Calculate These Rooms** of the
found rooms keep their runs.

Tick the rooms in the list (Search, **All shown**, **None**; the chips of **Show
only** narrow it: **No probes**, **Problems**, **Not calculated** and **By hand**,
the rooms with hand-placed probes) and press **Calculate**. The list is a tree
like the Hierarchy: each room under the objects that hold it. A group's tick
ticks every room under it (mixed when only some are ticked); folded groups are
remembered, and a search unfolds everything it keeps. Drag the line under the
list to make it taller or shorter; the height is kept between sessions. The
editor is not blocked; the header names the stage, and **Cancel** stops the run.
Rooms too large for one voxel grid are calculated one at a time and put
together. A room too large for one grid alone (over 40 000 000 cells at **Cell
size**) is calculated at the coarsest cell that fits, rounded up to the
centimetre, up to 0.25 m, the same in each pass, and the notes say so (on
Level_Plan the Market's hall at 0.06 m, the Univer's at 0.13 m; both were
skipped before). Past 0.25 m it is not calculated and the note says why (a
background or a whole level filed as a room).

Settings. **Player** with **Glass blocks light**, **Rooms** (what finds them),
**Open ground** and **Open ground density** are on view; the rest is under one
**Fine-tuning**, the rooms' sections first, then the open ground's (below). Each
group has a picture drawn from its values, with a blue handle to drag each
measure by; a line under a setting says what more or less of it does, and its
tooltip holds the detail.

**The player and the scene**

* **Lowest player pose**: Lying, Crouching, Standing or Custom radius and height.
  It decides where the player can get; lying gets into the most places.
* **Glass blocks light**: on, a glazed opening is a wall to the layout and
  gets no probes on its outer side. Off, for clear windows the light goes
  through: probes on both sides are blended across it. Either way a window
  whose glass never breaks or opens (no moving object of the rules) is a wall
  like a door that never opens, and gets no probes on its jambs; a pane that
  opens in play keeps them.

**Rooms**

* **Cell size, m**: the voxel, the precision of the space calculation. Half the
  size is about eight times slower.
* **Look around rooms, m**: how far past a room's box the space is looked at.
* **Small objects as boxes, m**: objects smaller than this are taken as
  their boxes.
* **Min probe distance, m**: of two probes of one room in line of sight closer
  than this one is unneeded.
* **Openness off by less**: a probe is unneeded when the others tell how open its
  place is to within this. 0: none is.
* **Fill every, m** (3 by default; 0: off): volume fill. The corners, openings
  and furniture put probes along the walls and round objects; the open middle
  of a room gets a probe wherever a place is further than this from every other
  probe of the room, the farthest place first, 1.2 m over the floor (and every
  spacing above it in a tall space), at least 0.5 m from every surface. A room
  under about 1.4 spacings across gets none; a room gets 64 at most. These
  probes are never thinned: the spacing sets how many there are.
* **Unity lamps** (on by default): every baked or mixed point, spot and
  area light of the rooms gets one probe in its pool of light: on the lamp's
  axis (straight down for a point light), 1.2 m off the first surface it lights
  or half way to it when the lamp hangs lower. The lamp's own fixture (surfaces
  nearer than 0.4 m) is passed. A lamp less than 0.6 m from what it lights, or
  with nothing in its range, gets none; lamps whose pools are closer than 1.5 m
  and see each other share one. Realtime lights and directional lights get
  none.
* **Bakery lights** (on by default, independent of Unity lamps; a scene without
  Bakery's components is not changed by it, and a run walks the scene for them
  once, not for each room): reads active
  Bakery Point Light and Light Mesh components without requiring the Bakery
  package. Point cutoff and projection determine the ray (Omni and Cubemap use
  the same downward heuristic as Unity Point); a mesh uses its triangle-area
  weighted world centre and Bakery emitting normal, including mirrored scale. A Unity companion light on the same
  transform is counted only once. This is still one axial probe per emitter,
  not a local-light penumbra or intensity-gradient solver. For the open ground, the
  same switch prefers the brightest active Bakery Direct Light as the single
  sun, with an approximate angular width from Shadow Spread; otherwise the
  Unity sun is used. The Bakery sun skips the reference root and ignored objects.
  **Defaults** of Fine-tuning turn the switch on again. Bakery Sky Light has no local
  probe and its cubemap is not sampled by this visibility solver.

**Open ground**: on view, what of it is calculated (below) and **Open ground
density**:
*Sparse*, *Balanced* (the defaults), *Dense* and *Maximum* set the places allowed
to fail (15, 8, 4, 2 %) and how far apart new pairs and crossings stand (2 / 1.5,
1.5 / 0.75, 1 / 0.5, 0.75 / 0.5 m) for the placement by rounds, where other
values read as Custom, and for the placement by structure (the default) how far
apart its probes stand: 1.5, 1, 0.7 and 0.5 times the spacings below (turns,
edges, the rim, the support of large volumes, the shadow's slanted side;
`ProbeDensity`). The distance under which two probes are one stays. Under
**Fine-tuning**, only with **Placement** at *By rounds (old)* (**Placement** itself
is on view with Show Debug UI on, or while the old way is chosen), in the order of
its steps:

1. *Start*: **Grid step, m** (no two probes of the open ground further
   apart) and **Extra where light changes** (probes at the edge of what is overhead
   and by the ways into rooms).
2. *Goal*: **Allowed wrong places, %** and **Probe limit (0: none)**.
3. *Wrong place*: **Sun tolerance** (0.25) and **Sky tolerance** (0.15), the
   blend of the probes against the light found by rays.
4. *Rounds*: **Max rounds**; **New pairs at least, m** (1.5): a pair
   a round adds stands this far across from the pairs of the rounds before;
   **Pairs from, × tolerance** (2): a place gets a pair only when it is off by
   this many times the tolerance.
5. *Shadow edges*: **Along the edge, m** (6) and **Under a cover's edge, m** (3),
   the probes put before the rounds; **Passes** across the sun's shadow (1) and
   **Crossings at least, m** (0.75), see below.
6. *Clean-up*: **Remove unneeded** and **Removal tolerance** (0.1), how much
   worse a failing place may get.
7. *Merge*: **Merge closer than, m** (1.25). Last, when every probe is placed
   (the passes across the sun's shadow too), two probes or pairs put for
   different places that ended up closer than this across, on one level,
   become one at their middle when no place that passed fails for it and no
   failing place gets worse by more than the clean-up's tolerance; a merge a
   place blames is undone. Three rounds, so a row of three can become one.
   The report counts the probes merged. 0: off.

### Open Space

The open ground is Calculate's second half: the probes outside the rooms over
the ground the player can stand on. It reads the scene by the same rules.

* The box **Open ground** says what is calculated: **Streets** (the Street areas,
  the default when there are any), **Outside rooms** (the box around the colliders
  that stop the player and are filed under no room, streets or not) or
  **Selection** (the box around the colliders of the objects selected in
  the Hierarchy, so a part of a large scene can be calculated alone). A selection
  never narrows the run unless **Selection** is chosen. A choice with nothing to
  take (**Selection** and nothing selected, **Streets** and no Street area) falls
  back to the streets, or to everything outside the rooms, and a line under the
  buttons says so.
* The rooms in the region are left to **Calculate**: no probe of the open space
  is put inside a room's box. A room that is selected (or holds a selected
  object) is taken as open space, for a yard filed as a room.
* The ground is found by rays down through the colliders, every 0.5 m: a place
  with 1.7 m of free height over a surface no steeper than 45°. A bridge over a
  road is two floors.
* Where the player gets to is spread from the scene's baked NavMesh over steps
  and slopes, never through a wall or a fence. The part of an A* Pathfinding
  graph its author made unwalkable (nodes that are not Walkable, drawn red in
  the Scene view) is never walked into, even where the ground goes on into it;
  a note counts the places it keeps out. Without a baked NavMesh in the
  region one is built for the player (their height, step and slope, a 0.2 m
  body) from the colliders that stop the player, read and dropped again: the
  scene and its NavMesh are unchanged. Pieces of it smaller than a tenth of the
  largest (a kiosk's roof, a wall's top) are left out, and a note says the
  NavMesh was built. With the AI module switched off in the project the ground is
  what a player walks over without a break: the largest such piece and every
  piece of at least a tenth of it. A roof no stairs lead to, the top of a kiosk
  or a ledge is a piece of its own, and one smaller than that tenth gets no
  probes (a roof larger than it is kept); a note counts what was left out.
* A street filed like a room (an object named as a zone, `Area_0_0` under
  `OutdoorArea`) is open ground, not a room: Project Settings ▸ Mesh Lab ▸ Scene
  Rules ▸ **Open Ground Container** names the objects whose zones are
  streets. Such a zone is not offered as a room either.
* By rounds, the start is sparse: no two neighbours of one level further apart
  than **Grid step** (12 m), each place with a probe 0.5 m over the ground and one
  2.5 m over it, lower under a canopy, per floor. A probe that would stand inside a
  model moves to the nearest free place by it. Where the light changes (**Extra
  where light changes**) probes stand about 6 m apart: on both sides of the edge of
  what is overhead (a canopy, an arcade, a bridge), and by the ways into rooms,
  where the rooms' own probes begin.

The result is drawn like the rooms' one and goes into the draft with **Take
Result**. The draft keeps the two apart: a new lattice replaces the lattice, a
new calculation of the rooms replaces the rooms' probes. With render geometry,
Open Space measures coverage and light from behind walls; in a collider-only
region it still clears probes from colliders, but does not measure lighting.

Cleanup and the check of a written group are one query: `Physics.CheckSphere`
of radius 0.05 m in the scene's own physics world, on the default raycast layers,
with triggers as the project's Physics settings have them. A volume on Ignore
Raycast (a render effect's or a zone's box over the street) is no wall: a probe in
it stays. A blocked probe searches up first, at increasing distances up to 2 m; a
level-shell probe searches outward first, up to 8 m. A destination must also stay
outside Exclude boxes, keep the minimum distance from other probes (including room
probes), and keep the render geometry's minimum clearance. If no destination fits,
the probe is rejected. Cleanup runs in batches; cancelling a pass leaves its
pending moves and rejections unapplied.

#### Across the sun's shadow

The check's places stand 2 m apart and pass any blend within a body's width of
the sun's shadow, so after it the tetrahedra still cross the shadow's edges
with edges 3 to 7 m long, and a moving object sees the shadow smeared over
them. Passes follow the check (no budget, a sun to look at; one by default,
**Passes** under Fine-tuning; it was two. On Level_Plan, calculated after the
same rooms, one pass gave 3 054 open-ground probes against two passes' 3 359,
and the rooms' places leaking light came to 328 of 16 893 against 338): the
probes and
the rooms' are tetrahedralized, each probe gets the sun it sees, and an edge at
least 3 m long between a probe in the sun and one in the shadow, the others
predicting the probe badly, no wall across it and its middle over the ground
the player reaches, gets a pair: 0.8 m either way along the edge from where the
shadow crosses it (a quarter of the edge at most). A point in a model, in a
collider, in an Exclude box or by another probe is left out. On Level_Plan the
share of the player's points with the sun off by more than 0.25 went from 18 %
to about 13 % for some 2 500 probes; a pair at the middle of the edge, or a
probe on the crossing itself, did less.

Neither the rounds nor the passes pile pairs by a shadow no probe at the two
heights sees whole (a car's, a skip's): a place a pair beside it did not fix got
another pair half a metre further each round. A pair of a round now stands 1.5 m
across from the pairs of the rounds before (on its level), and a crossing of the
shadow 0.75 m from one that got a pair. On Level_Plan the open space came to
4 627 probes instead of 5 561, the probes with three others within a metre from
511 to 83, and the share of the player's points with the sun off by over 0.25
from 14.7 / 11.3 % (west / east) to 15.1 / 12.4 %; crossings 1.5 m apart left 11
such probes and 16.6 / 14.9 %.

#### Corners of buildings

Walking round the corner of a building, the player should not take the light of
probes on the building's other side. Open Space reads the corners from the
ground the player reaches: an outer corner (two open sides with the wall between
them), an inner corner (two walls that meet). Each face must run 1.5 m with open
ground in front of it and a wall must stand there at the player's height, so a
seam between two meshes of one face, a gap of a few centimetres between two
modules, a pilaster or a crate against a wall makes no corner. An outer corner
gets probes on its bisector and on each face 2 m back from the turn, an inner
corner one in its niche, all 0.75 m off the faces. The points a metre off the
faces, from 3 m before the turn to 3 m after it, are measured with the open
ground's places, and the check repairs a failing one on the near side of the
wall it takes light through.

What stands on the open ground and is no wall has corners too: a van, a
container, a stall, a stack of crates. A static, opaque object at least 1.2 m
across its narrow side and 1.2 m tall, and no wider than 12 m, gets a pair of
probes at each of the four corners of its box in its own axes (so parked aslant
it has the same four), 0.5 m off both faces, on the ground it stands on: the
low probe at the foot of the corner, the high one at the height of its top or
over the player's head. A corner counts only where the object itself is met
within half a metre of its box's corner, so a tree, whose box holds air at its
corners, gets none. These probes weigh as the probes at a shadow's or a cover's
edge do: the clean-up by the places' measure leaves them, and in a merge they
give way to a wall's corner.

With a budget (the most probes) the check spends it where it still gains: it may
go a quarter over it while adding, then takes out the probes the places lean on
least, measuring again each time, until the budget holds.

#### The whole set at the end

Open Space runs with the rooms' probes already placed and does not move them,
but Unity joins both into one set, and a room behind a facade or under a slab
can end up in a tetrahedron with the street's probes or a neighbour's through
the wall. The last step measures the whole set: points round every probe of the
rooms (1 and 2 m off in eight directions, level with it and half a metre over
it, seen from it with no wall between, in a room) on one tetrahedralization of
the rooms' and the open space's probes. Points that take their heaviest light
through a wall or a slab from one probe (two or more points for it) get one
support among them, on their side of the wall, the most-blamed probes first,
48 at a time, each probe tried once. A support a place of the street, a room's
point by its opening or a point round the rooms that passed fails for goes
back, and a round that leaves no fewer points failing goes back whole. The
supports are pinned and count in the budget. `ProbeOutdoorSettings.Compose`
turns it off (in code, not in the tab). On Level_Plan with the street at most
2,868 probes: 166 supports, the rooms' failing points from 2.45 % to 1.88 %,
every point from 4.46 % to 4.08 %, the west vestibule's point from 0.129 to none
through the ceiling.

#### Inspect a point

**Inspect a point** in the Scene view's panel: a click on a floor picks the
place a metre over it (a click on a wall, the place 0.3 m off it). The Scene
view shows the tetrahedron of the probes that lights it, the weight of each of
its four probes, a line to each (red when a wall stands between, with a cross
where the line meets it) and the tetrahedron's edges (dotted where one crosses
geometry); the panel names the walls. The probes are those shown: the draft,
else the result, else every Light Probe Group of the scene that is on. With an
open-space result the walls are the calculation's; otherwise every collider of
the scene counts. Esc ends it.

### The result

Probes are shown in the Scene view, coloured by class: what the probe does for
the light, whichever calculation placed it. A room's probes and the open space's
share the classes.

| Colour | Class | Probes |
|---|---|---|
| Orange | Corners | Wall corners and protrusions of a room; the outer and inner corners of buildings in the open space |
| Blue | Props | Over furniture, low beside it and at its edges |
| White | Fill | The space between the other probes: the open middle of a large room (**Fill every, m**), the open ground between the places where the light changes, its rim, and what the checks add (coverage, isolation, a place outside the probes or lit through a wall) |
| Green | Light | Where the light changes: both sides of a door; a window without glass (or with glass, when glass does not separate light) also gets a pair on its outer face, and a door into a part of the scene filed under no room gets its room side; the pool of light of a baked lamp (**Unity lamps**, **Bakery lights**); in the open space the edge of a cover, the edge of the sun's shadow and the way into a room |
| Magenta | By hand | Placed by hand |
| Cyan | Moving | At the centre of a moving object, or at a side of its leaf in the bake (Probe at Centre) |

A room's probe is classed by what placed it; an open-space probe by the reason
written on it (click the probe to read it).

A calculation that reached the open space ends with one measure of the whole
set, the same for every way of placing probes (`ProbeQuality`): the open space's
probes and the rooms' beside them, as Unity will tetrahedralize them, against
the rooms' places of the player, the open ground's and the objects lit by the
probes. The result panel says it in one line: how many places of the player and
how many objects are outside the probes or take light from behind a wall, how
many probes stand in colliders and how many pairs are closer than 0.6 m. Compare
two calculations by this line, not by the numbers each step counted for itself.
Rooms calculated alone, without the open space, have no such line.

After that measure comes the final pass over the whole set, the one step that
looks at the rooms' new probes, the open space's and the probes that stay
together. Each calculation before it looked only at its own probes. The pass
merges a probe into another closer than 0.6 m with nothing between the two (an
open-space probe beside a room's, two probes of rooms calculated one after
another), and moves a probe that stands in a collider to the nearest free place,
up to half a metre away. Of a close pair the probe that fills space goes before
one at a corner or a prop, and a probe another was merged into stays, so no
probe ends up standing for a place further away than a merge goes. Probes at
openings, probes the draft keeps, the sides
of moving leaves and probes placed by hand are never touched, and two probes of
the open space are left to its own optimizer. The set is then measured again: a
place of the player or an object that passed before and fails after takes back
the changes it leans on, so the pass leaves no place worse than it found it. The
result's line is the measure of the set the pass left, and the layout's notes
say how many probes were merged, moved and taken back, with the counts before
and after. A probe the pass took out or moved says so in its reason.

No two probes are merged without their weights (`ProbeWeights`). A probe's
weight is what it was put for (a corner or a ledge three times a probe put to
fill, a prop's twice) times how closed its place is: the walls, the floor and
the ceiling within 1.5 m along 26 directions, a near surface counting by the
square of how near it is. So a probe in a corner weighs more than one by a
straight wall, and that more than one in the open. Of two merged probes the
lighter goes. The one that stays keeps its place when it is the heavier by a
quarter, or when the two places differ (one in a corner and one on the wall
beside it, one by a wall and one away from it). Only two probes of a like weight
on a straight run, places that see the same surfaces at the same distances,
become one probe between them, nearer the heavier by the weights. The same holds
for the merge inside the open space, which until now put the kept probe halfway
whatever stood around the two. A place in the open can still stand where the
light changes, so each place is also read towards the sun, itself and half a
metre to each side: a place at the edge of the sun's shadow weighs twice as
much, and a lit place and a shaded one are never taken as alike, so no probe is
put between them. Before a bake only the sun's shadow is known this way; the
light of lamps and the bounced light are not. After a bake a probe's weight also grows with the
light and the probe occlusion it holds that its neighbours do not predict, so
the probe at the edge of a shadow is the one that stays.

Click a probe to read why it is there and how it was checked. **Links** draws the
lines between the probes Unity blends light between, as a Light Probe Group shows
them. **Hand-placed** compares with the probes under the Reference Root: a circle
is a hand-placed probe, a cross is one with no calculated probe near it.

**Places to look at** lists, by room, the places the player can be at that are
outside the probes or get light from behind a wall; **Show ›** walks the camera
through a room's places. **Notes of the calculation** follow: a room that is not
enclosed, glazed openings, door leaves taken as walls, and the ways out into a
part of the scene filed under no room (a stairwell, a corridor without a zone).
A probe is never put outside its own room's box: a corner found further out is
turned down. A room the calculation could not start in (no floor of its own with
room over it inside its box) gets no probes and a note saying so: its floor is
usually filed under another room, or has no collider.

If the scene's geometry, colliders or hierarchy change during or after the
calculation, a warning says the result is out of date and **Take Result** is
disabled, including when the change happens between cleanup batches. Editing a
light probe group or a light does not count. Press Calculate again to bring the
result up to date before taking it into the draft.

The key of the probes' kinds (corners, props, fill, light, by hand, moving) is a
row of switches, under the result and in the Draft step: a kind switched off is
left out of the Scene view, so one kind is looked at alone; **All** brings every
kind back. The filter only shows and hides.

### Save Report

**Save Report** writes the calculation as a text file under
`Library/MeshLab/ProbeReports` (one per scene, the last one saved) and shows it in
the file browser. It holds what was asked for, the time and the numbers, the
places a room is not enclosed with the renderers and colliders next to each,
glazed openings, the openings between rooms the player has no way through with
the colliders standing in them, the layout's notes and problem places, the
hand-placed probes without a match, and every probe with its reason and check.
A run made room by room lists its probes and numbers without the space part.
The notes end with the time of each phase of the run (Unity's tetrahedralization,
the lookup of the tetrahedra, the predictor of thinning, the use points, the
edges through walls, the rooms' space) and the memory it took.

Under its first line the file has the whole set's measure (see The result): the
counts, the player's problem places room by room, and up to 30 objects with a
problem, each with the surface most of its wrong light comes past.

Read it when a room gets odd probes: "not enclosed" lines name the hole and what
is next to it (a renderer that is inactive, disabled or not read by the run is
the usual cause), and "opening closed to the player" lines name the collider
standing in a doorway.

## Draft

The draft is the set of probes between a result and a group. It is kept per
scene under `Library/` and survives closing the editor.

* **Take Result** puts the calculated probes into the draft. Probes you added,
  moved or pinned stay, and a place you deleted a probe from stays empty. Two
  probes of the result closer than 0.1 m come in once.
* **Load Group** brings in the probes of the Light Probe Group selected in the
  Hierarchy, to edit them and write them back (asked first when the draft holds
  probes). A group carries no rooms and no purposes, so its probes stand as
  placed by hand. The next **Take Result** replaces them where the calculation
  worked, in the rooms it calculated and on the open ground outside every room,
  and leaves those in the rooms left unticked and every pinned one; the
  Calculate step says so while the draft holds such probes.
* **Pin All** pins every probe of the draft, so that a later **Take Result** keeps
  them all.
* **Clear** empties the draft (Undo brings it back, also after another tab was shown, while the
  scene and the window stay open).

With **Editing in Scene** on: click selects a probe, Shift+click adds to the
selection, the arrows move it, Ctrl+click on a surface puts a new probe 15 cm off
it, Delete removes, P pins (a pinned probe survives a recalculation), Esc clears
the selection. Undo works.

The draft's probes are checked as you edit. Duplicates are always looked for.
A probe inside a model, too close to a surface, or where the player cannot be
is found only after a Calculate of these rooms in this scene, made on one grid:
with no calculation, one from another scene, or one made room by room, the
panel says that only duplicates are looked for. **Measure the Draft's Coverage**
needs the same calculation and runs its own check on the draft: is every place
the player can be at inside the probes, and is light from behind a wall mixed
in. It goes by the geometry of that Calculate and adds or removes nothing.
After a Calculate that reached the open space, the button also measures the
draft by the whole set's measure (see The result), against the same places,
objects and walls, and shows the draft's line over the calculation's own: this
is how an edited draft, or one calculated room by room, compares with the
calculation. That measure runs as the tab's job and is of the probes as they
were at the press: edit the draft and it is gone.

### Write

**Group** in the box **Write to** is the Light Probe Group whose probes the draft
replaces; empty makes a new group at the root of the scene (**Create a Light Probe
Group and Write**). The draft is what the group holds
after the write: when it does not hold some of the group's probes (probes added
at the gaps after a bake into a draft that never loaded the group), the panel
says how many the write takes away. Load the group into the draft first to keep
them, or write the draft as a new group beside it. Writing is one Undo step. Other probe
groups of the scene are listed with a warning: they stay and are blended with
the new one, and a write never changes them. Untick the ones no longer needed in
the **Groups** step: a bake then leaves them out.

## After a bake

**Find Dark Probes** reads the baked probes and lists the ones that are black or
much darker than their neighbours, usually a probe inside a model or behind a
wall. A dark probe is one whose average light (the constant term of its
spherical harmonics, as luminance) is at most 0.001, or is lower than the median
of its neighbours (the probes it shares a tetrahedron edge with, the ones Unity
blends it with) divided by **Dark: times darker** (5 by default, under
**Fine-tuning**; the slider changes the list at once, without reading the bake
again).

Three kinds are told apart, each with its own ring colour in the Scene view and
picked by **Kind**: **No light data** (magenta: every coefficient is zero,
nothing reached the probe or it was never baked), **Black** (red: almost no
light, but not nothing) and **Darker than neighbours** (orange: lit, but many
times darker than the probes around it).

**Room** narrows the list and the marks to the dark probes inside one room's box
(the smallest box when rooms nest), or to those outside every room. **Mark**
turns the black spheres in the Scene view off and on; **Clear** forgets the
findings. **Show** frames one. **To Draft** selects the probe in the draft, to
move or delete it and write the group back; a draft that does not hold the probe
is replaced by the probe's group, asked first.

After a write that changed a group, the tab warns that the baked probes are the
ones from before it, until the next bake. The mark is kept only while the editor
runs: after a restart or a script reload there is no warning, though the bake
is still the old one.

### Export light debug

**Tools > Mesh Lab > Diagnostics > Light Probes — Export Light Debug** writes what
the open scene's bake holds into `Logs/MeshLabLightDebug/<scene>_<time>/`. It is
for working on placement away from the project. It reads only: nothing in the
scene or the assets changes. It takes about 1.5 minutes on Level_Plan. The
folder holds tab-separated files:

- `summary.txt`: the render pipeline, the mixed lighting mode, the lights, and
  the count of reflection probes and of baked probes against the scene's. A
  different count means the bake is of another layout. It also gives the ray
  lengths and the box the render geometry was read over.
- `baked_probes.tsv`, one row per baked probe:
  - its SH: L0 per channel and the L1 length;
  - the open sky (cosine-weighted share of 160 rays of 300 m that leave the
    geometry) and whether it sees the sun (a ray of 1000 m);
  - the mean albedo of the surfaces round it (all, below, above), the rays that
    hit and their mean length;
  - the baked and mixed point and spot lights round it, seen and unseen;
  - the reflection probe it is in, and its room.
- `reflection_probes.tsv`: each reflection probe's box, importance, blend and
  baked texture, with the mean luminance of each face of its cubemap.
- `materials.tsv`: each material's base colour, its texture's mean colour and
  the albedo read from them. The albedo is the luminance of the two multiplied
  channel by channel, linear in a linear project. An alpha-clipped material's
  texture is weighted by its alpha. A texture that cannot be read, or a clipped
  one that is transparent all over, gives -1 and is left out of the probes'
  means; `summary.txt` counts the two apart. A shader or texture that did not load reads
  as white.

The render geometry is read over the box that holds every ray from the baked
probes, so a ray that leaves it has nothing in its way. If the geometry in that
box is past the snapshot's limit, both lengths are halved (down to 50 m) and
`summary.txt` says so. The rays pass what the bake does not see: objects
without Contribute GI and glass. The sun's and the lamps' rays also pass what
casts no shadows.
- `lights.tsv`, `scene_probes.tsv` (the probes in the scene's groups), and
  `moving.tsv` (the Probe at Centre probes, centres and leaf sides, and why an
  object got none).

### Missing and unneeded probes

**Find Missing and Unneeded Probes** asks of every baked probe how well the
others tell its light. The probe is taken out and its light at its own place
interpolated from the others the way Unity lights a moving object there: over
the tetrahedron of the remaining probes that holds the place. The difference
against its own baked light, over the whole sphere (32 directions, as luminance)
and divided by how bright the place is (at least 0.02), is its error; the probe
occlusion is compared too when the bake has it (Shadowmask contains baked
shadows of Mixed lights, including Point lights; an occlusion change alone does
not identify the sun). The probes are coloured so that no two of a colour are
neighbours, and each colour is taken out at once: their holes in the
tetrahedralization do not touch, so one tetrahedralization of the rest per
colour (a few dozen for a level) predicts each probe as if it alone were gone.

The thresholds are under **Fine-tuning**:

* **Missing: light off by** (1 by default): a probe predicted worse than this,
  or whose occlusion is off by a half, stands where the light changes faster
  than the probes follow. It is marked red. An edge from it to a neighbour whose
  light differs as much, at least **Missing: farther than** long (3 m), with no
  collider between the two, is a **gap**: a green point at its middle, where a
  probe is missing. Through a wall a probe in the middle would mend nothing,
  so such edges are left out, and so are edges whose middle has no floor (a
  collider facing up) within 2.6 m under it: probes over the roofs are joined
  by long edges across the sun's shadow where nobody walks. The gaps are listed the most smeared first (the
  difference times the edge's length: how far a moving object sees the change
  spread), a gap within half the length of a worse one is the same place, and a
  gap whose ends differ in occlusion is labelled **Shadowmask**. It is labelled
  **sun's shadow** only when the assigned `RenderSettings.sun` is an active
  Directional Light with valid Mixed Shadowmask bake metadata, no other baked
  light claims its channel, and that channel itself reaches the occlusion
  threshold. Missing or ambiguous source metadata stays **Shadowmask**.
  The gap's displayed difference is the RMS luminance difference divided by
  the mean brightness of its two ends (at least 0.02), or the largest absolute
  occlusion-channel difference scaled by **Missing: light off by** / 0.5,
  whichever is larger. Source attribution changes neither this score nor placement.
* On a baked level of 6 800 probes the error's median was 0.25 and its 90th
  percentile 0.8; nearly every gap over 3 m crossed the sun's shadow on open
  ground. A denser **Open ground density** puts probes on both sides of more of
  them before the bake.
* **Unneeded: off by less** (0.05 by default): a probe predicted better than this
  gives no light the others do not give already. It is marked grey. The light's
  colour counts as well as its brightness: a probe by a warm lamp among probes
  in white light of the same brightness holds what they do not (the shares of
  red, green and blue of its mean light differ from the predicted ones by more
  than 0.03) and is not unneeded; neither is one whose probe occlusion the
  others miss. A dark place has no colour to tell.
* A probe on the hull of the others has nothing to predict it and is never
  unneeded; a dark probe (see above) is not a change of light, and the probes
  it weighs on by more than a quarter are not called short of a probe.

Every probe the others predict has a **value**, 0 to 1: what it holds that they
do not give, the largest of its light's error, its probe occlusion's and its
colour's, each against its threshold. The panel gives the value's median and
90th percentile and lists the probes of the room chosen by value, the least
first (what a budget would take out first) or, with **Most first**, the ones
the light of the place hangs on; **Show** frames a probe. **By value** beside
**Mark** colours every such probe in the Scene view from blue-grey (holds
little) to yellow (holds much), larger as it holds more, in place of the
verdicts' marks. A probe on the hull or a dark one has no value and is not
drawn then.

The panel gives the error's median, 90th and 99th percentile, so the thresholds
can be set by the scene's own numbers, and lists the gaps by room. The scene is
not changed; two buttons change the draft, for the room chosen or every room.
What they did is kept with the draft, so Undo gives it back with the probes
and another room may follow; a probe or a gap is never taken twice from one
measurement, and a probe next to one taken out stays for the next:

* **Take N Unneeded Out of the Draft** deletes the unneeded probes no two of
  which share a tetrahedron, the one that holds the least first (its value:
  the light, the probe occlusion and the colour the others do not predict,
  each against its threshold, the largest of the three). Each was measured with the probes around it in
  place, so they can go together; a neighbour of one taken out waits for the
  next measurement. A pinned probe stays, and so does a baked probe the draft
  does not hold (further than 0.1 m from every probe of it). A recalculation
  leaves their places empty, as after Delete.
* **Add N Missing to the Draft** adds a pinned probe in the middle of each
  gap listed, in the room of the probe the gap starts at. It is off while the
  draft is not the group that was baked (see Refine the draft).

Write the draft and bake, then measure again: probes move from where the light
is told already to where it changes, a round per bake. The measurement is
refused while the bake is older than a write from this tab, and warns when the
groups that are on hold another number of probes than the bake.

### Refine the draft

**Refine the Draft from the Bake** does both checks' work on the draft in one
step and one Undo step. The draft must hold the probes that were baked: with an
empty draft, or one that holds fewer than half of them, the button is off and says
to open the baked group in the draft first (**Edit** in the Groups step, or
**Load Group** in step 3). It measures the bake first when **Find Missing and
Unneeded Probes** was not run on it, then reads what the baked probes hold:

* A **dark probe** (all zero or black; one only darker than its neighbours
  counts when it stands inside geometry, otherwise it is a lit probe in a
  shadow and stays) is moved toward the nearest lit probe Unity blends it
  with (a probe in a shadow is one too): to the first place on the way that is outside geometry, 0.25 m a step
  and 1.5 m at most, when the lit probe is seen from there, the place is in the
  same room's box and no other current draft probe is within 0.5 m. Both
  spacing and the movement limit use the draft's current positions, including
  small edits still matched to baked probes; planned moves and deletions update
  occupied positions. A probe inside geometry may leave its starting solid,
  but the entire path to the candidate must cross no further wall, even when
  the wall is thinner than a sampling step or belongs to the same mesh collider.
  A nearby surface touching the clearance sphere is not permission to cross it.
  Open or ambiguously enclosed rendered geometry is handled conservatively;
  permitting an exit requires a closed source and a clear path after its first
  outward face. A probe in the open crosses no geometry. If that neighbour gives
  no place the next nearest is tried. With no place at all, a probe inside
  geometry is deleted from the draft and a probe in the open stays where it is
  and is counted in the message.
* The **unneeded probes** that can go at once are deleted, as **Take N
  Unneeded Out of the Draft** does, except the neighbours of a dark probe
  that was moved or deleted: their error was measured with that probe in
  place, so they wait for the next bake.
* A pinned probe is added at each **gap**, as **Add N Missing to the Draft**
  does, unless the draft has a probe at that place already or a dark probe of
  the same step is moved to within 0.5 m of it.

Inside geometry means a collider at the place (a sphere of 0.05 m) and, where
the last Calculate measured its whole set, the rendered geometry it read as
well: a model with no collider holds a probe too. The thresholds are the ones
under **Fine-tuning**, and a room chosen in **Missing and unneeded probes** narrows
the refinement to that room. Pinned probes and baked probes the draft does not
hold are left alone, and what was taken from a measurement is kept with the
draft, so a second press on the same bake changes nothing, also for a dark probe
put back by hand where the bake had it (pin it, or bake again).

Where the last Calculate measured its whole set by the common measure, the
draft is measured the same way before and after the change and both are shown
in a line, as a warning when more receivers have a problem or more probes are
in colliders than before.

The draft's identity and version are checked before each resumed planning
step. An edit during planning discards the partial plan before it can read old
indices or apply changes. An edit during the initial preparation is included
in the new plan and drops the earlier quality comparison. Editing after the
change also suppresses the before/after comparison. **Clear**, a new bake, or
a different draft invalidates the old job's eventual result; it cannot bring
cleared marks back. A change already applied remains available as one Undo step.

The baked data tells where a probe is wrong, not what the light is a step
away: a moved probe's new place is free and in sight of a lit probe, and only
the next bake shows its light. Write the draft, bake and refine again for
what is left, a round per bake.

## Debug view

With **Project Settings → Mesh Lab → Debug → Show Debug UI** on, the result
gains **Debug: the voxel grid, every candidate, the run's numbers**: a slice of
the voxel grid at a chosen layer (geometry, free space, where the player can be,
not enclosed, openings), the candidates the run rejected with their reasons, and
the problem places. A run made room by room has no one grid to show.

### The air's structure (Open Space)

**Open ground → Placement → By structure** (on by default; the setting is on view
with Show Debug UI on, or while the old way is chosen) places
the open ground's probes from the structure of its air instead of the check's
rounds:

1. **The air.** Cells of 1 m over every place the player gets to, in layers
   half a metre apart from 0.5 m to 3 m over the floor (the layers follow the
   floors). Each cell's light: in the sun (also under a roof the sun reaches),
   in the sun's shadow, under cover, in a room. Cells of one light with nothing
   between them are one volume: a shadow is a body of air.
2. **The outlines.** Each volume is outlined in the low layer and in the layer
   of the high probes: the cells' edge traced, straightened to 0.75 m, and its
   turns of 30° or more between faces of 1.5 m or more are its vertices. A
   staircase of cells along a slanting edge is no corner, at any angle of the
   edge to the grid: a run of steps that fits one straight line is taken out
   before the straightening. A wall standing free
   inside one light (the air joined round both its ends) is outline too: its
   free ends are vertices, each of them where it branches. The outline follows
   the floors: a cell goes on to the next only where the two stand on one
   floor, each the other's nearest within the step between levels. So two
   floors over one column (a landing and the ground under it, a bridge and the
   road) each have their outline, and a drop higher than that step is an edge
   (a landing's open end, a podium's side). An outline that passes a place
   twice (both faces of a thin wall, a landing and the ground under it) has its
   steps taken out run by run all the same.
3. **The sites.** Each vertex gives a site 0.75 m inside its light. What stands
   outside it names it: the other side of the sun's shadow, a cover's edge, a
   room (a way in), a wall's corner, a thing standing in the air up to 12 m
   across (a van, a kiosk), or the rim of the ground. Holes under 1.5 m² (a
   post, a trunk) have no corners. A wall is looked for along the vertex's
   bisector and straight out of both its faces (a landing's end between its
   side walls has a wall along one face only); a wall's free end is the wall's
   corner by the outline itself, a drop's end the rim. The site stands on its
   vertex's own floor.
   **The shadow's volume.** Cut along the sun, a thing's shadow is a wedge: its
   tip on the ground, its foot where it meets the thing, its top at the thing's
   edge, the slanted side between. Each corner of a shadow on the ground (its
   shadow side) is a tip: a ray to the sun finds the top, where a probe stands
   just under the thing's edge with its pair over it in the sun; a ray down
   beside the thing finds the foot, a low and a high probe; and the slanted
   side gets a pair every 4 m over the high layer, one in the shadow and one in
   the sun, each past the penumbra (as wide as the sun's disc looks from the
   thing's edge). A probe is kept only where its side's light stands and off
   the surfaces; a shadow of a thing under 3 m is left to the two layers. These
   stand over the air's 3 m, read by rays.
4. **One selection.** The heaviest site first: its role's priority times how
   much the light changes across it times how sharp the turn is. A site gives
   way to a chosen one of its own light and layer within its role's spacing
   (1.5 m at a turn, 2.5 m at an edge, 8 m on the rim) and to any chosen one
   within 1 m, only when nothing stands between the two sites. A large volume then gets a probe wherever none of its own stands
   in sight within 12 m: the blend's support, sparse on purpose. A probe behind
   a wall or a slab is no support (the ground under a landing has its own).
5. **The last pass.** A probe whose cell touches another light moves to the
   nearest cell of its own light that does not, within 1.5 m (past the edge's
   half light), and one in a surface to the nearest free cell of its light; two
   of one light and layer within 1 m merge into the heavier when they see each other.

The set is then cleared from the colliders and measured once. **The referee**
gives a probe only to a heavy error: a player's place outside the probes, or
one taking more than half its light from behind a wall: an outside place a
pair, low and high over its floor, a leaking one a probe at the place itself,
no two within 4 m. The set is then measured whole with the final pass. The
settings 1 to 7 of the open ground (the rounds and their merge) are not used and
not on view.

With Show Debug UI on, **Air layers in Scene view** in the Debug fold draws one
layer under the result, the cells round the view's pivot, each in its light's
colour; **Volumes** gives each volume a shade of it. The report's notes say how
much air stands in each light, in how many volumes, how many vertices were
read and what the last pass moved and merged.

### The air's structure (rooms)

**Rooms: 2 Place the probes → Placement → By structure** (on by default; on view
as the open ground's is) places a
room's probes the same way, in place of the candidate generator's corners,
openings, furniture and fill:

1. **The air.** The room's voxel grid gives the air (the grid stands along the
   room's main walls: the direction most of the wall area has, within 5°, so a
   flight of stairs or a partition aslant does not turn it): on columns 0.25 m apart,
   each run of cells the player reaches is a place, from its foot up to the
   first solid cell (the ceiling). Its cells of 0.5 m in layers a quarter of a
   metre apart, each with its light: under the ceiling, or in the sun that
   comes through a window (the sun as the open ground reads it; the scene is
   read up to 40 m towards the sun, so a building across the street shades it).
2. **The outlines and sites.** As in the open ground, at a room's scale: the
   outline straightened to 0.3 m, faces of 0.6 m, a site 0.35 m inside its
   light, and a corner's site 0.2 m from each of its walls (found by rays
   straight out of the corner's faces: the cells' outline runs up to a cell off
   the walls, and the corners' probes have to hold the places by the walls
   between them); along a wall where the floor rises (a flight of stairs, a
   ramp), a site at every 0.75 m of rise and at its foot and head (where the
   floor leaves a level stretch or comes to one); where one ground goes in
   under a slab a metre or more lower than the ceiling beside it (a stair
   landing, a gallery), a site by each wall that carries the slab. The sampled
   columns discover the ceiling drop; upward rays locate the physical edge
   along the wall, and the site stands 0.2 m inside that edge. Its high position
   is limited by the actual underside at the final position, including where
   slabs overlap. The raster loop's next edge does not determine this offset.
   That edge site is added beside the one the outline gives, which stays as an
   ordinary corner and holds the air it stands in (under a flight that ends at
   the slab). Under a cover whose ceiling comes down along a wall (a flight's
   underside), a site at every 0.75 m of the ceiling's fall, as along a rising
   floor. A corner whose face ends at a drop (a landing's open end) stands
   0.2 m back from the drop's edge, found by rays down along the face, as it
   stands 0.2 m from a wall; one past the end of the wall beside it reads that
   wall from its own cell. A room's corner, a door's jamb where the air goes on through it, a
   thing standing in the room, the edge of the sun's pool, in the low (0.45 m,
   a little under the lowest height the check reads the light at) and the high
   (2.2 m) layer.
3. **One selection and the last pass**, with the spacings 0.8 m at a turn,
   1.5 m at an edge, the fill **Fill every** apart (3 m by default), a probe
   moved at most 0.6 m into its own light, two within 0.5 m merged. Selection
   and merging both require visibility. A mouth's support cannot be replaced
   by one in air whose ceiling is a metre or more higher or lower, even when
   the low probes see each other below the slab. This keeps the support under
   the cover without adding a dense row along every tread. A mouth's support
   and a corner give way to each other only within the merge distance, never
   by the spacing of the turns, and two sites on floors a metre or more apart
   (a landing's corner and the floor's high site just past its edge) never
   replace each other.
4. **The openings** as before, put first: the pair across a door between
   rooms and a window's pair on both its faces (the outer one outside the
   room's air, the blend's support through the window).
5. **The lamps' pools** as before, each probe checked against the room's grid
   and filed under the room it stands in; the air past a door is the
   neighbour's.

The thinning and the tetrahedra after it are as before. *By candidates (old)*:
the candidate generator.

## Speed: rays in Burst

With com.unity.burst (1.8 or later) and com.unity.collections (2.1 or later) in
the project, the placement's rays and nearest-surface queries walk the scene's
triangle tree in a Burst kernel (`Editor/Burst/ProbeBurstRays.cs`) instead of
C#: whether a place is free or seen from a probe, the walls between probes,
the open space's ground, sun and walls, the light debug export. The kernel
gives the C# walk's answers bit for bit (`ProbeBurstRaysTests`), so a run
places the same probes with Burst and without it. Without the packages, or
with Burst compilation off (**Jobs → Burst → Enable Compilation**), the C# walk
runs as before. A query with a filter of its own written as a delegate, and a
tree deeper than the kernel's stack, take the C# walk too.

Measured on the Level_Plan replica (DESKTOP-SASHA, other editors running):
the same 2,633 room probes and 730 open-space probes, rooms 1,020 → 971 s,
Open Space 159 → 101 s. The steps made of rays went 1.5 to 3 times faster
(the final check 48 → 33 s, coverage and leaks on the final set 49 → 32 s, the
supports in the rooms 21 → 6 s, taking out the probes no place needs 15 → 5 s),
but in the rooms the rays are about a twentieth of the time: reading a room,
its space, its use points and the coverage passes on the tetrahedra take the
rest.

## Limits

* An open space is refined only at the edge of what is straight overhead and
  at doorsteps: the shadow a wall or a tree throws sideways is not looked for,
  and coverage is not measured against the rooms' probes next to it.
* A doorstep is found through the colliders: a door closed by a collider is a
  wall.
* A room's box is the box around its walls in world axes: next to a room turned
  to the axes the lattice keeps a little further away than the walls are.
* Terrain colliders are not read: ground made of a Terrain is missing, and a
  note counts the colliders left out.
* The player's reach depends on colliders; a room without them is reachable
  everywhere.
* A result is of the scene at the moment of Calculate; the checks of the draft
  go by the same geometry until the next one.
* Reading rooms from the hierarchy goes by the boxes of the meshes, not by their
  triangles: a room built of small pieces only (no piece 1.8 m tall or 1.5 m
  long), or one whose floor is filed under another object, reads as no room,
  and a prop the size of a wall counts as one. It reads active objects down to
  the first that holds a mesh or a LOD group.
* Volume fill goes by distance to the other probes only, not by how the light
  changes across the room; in rooms it stands at one height per 3 m of the
  room's height.
* A lamp's probe stands on the lamp's axis only: the edge of its pool gets
  none, and a lamp of the open space (a street lamp) gets none. A lamp is read
  from the Light component; an emissive mesh is not a lamp.
