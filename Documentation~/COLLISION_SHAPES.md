# Collision shapes

> Superseded. Cutting a model's parts into boxes was turned down; the generator that keeps
> every part whole is `CollisionProxy`, described in `COLLISION_PROXY.md`, and the Shapes mode
> has left the Collision tab for it. This page stays for its measurements of the generators before.

The Collision tab's generator, rebuilt from what a hand-made collider is. This page says what
the generator before it made on real models, how the new one works, and what it measures.
The numbers come from `Tools~/CollisionBench` and can be measured again at any time.

## What was wrong

The generator had two modes. **Convex Decomposition** gave the model to V-HACD or CoACD and
then tried to repair the answer: part groups, element preparation, shape fitting, an opening
guard, retries. **Simplified** decimated the surface.

Neither was ever measured against colliders made by hand. On 23 models of a game, 15 of them
with a hand-made collider, the picture is this (distances as a percentage of the model's
size, mean over the models):

| collider | models | triangles | miss p95 | miss max | air p95 | air max |
|---|---:|---:|---:|---:|---:|---:|
| made by hand | 15 | 356 | 0.89 | 2.01 | 1.03 | 2.94 |
| **shapes** (new) | 23 | 389 | 0.69 | 2.00 | 1.02 | 1.75 |
| Simplified (before) | 23 | 1170 | 0.13 | 0.42 | 0.17 | 0.88 |
| Convex Decomposition (before) | 23 | 258 | 5.00 | 7.09 | 5.17 | 7.46 |

- The convex decomposition stands five times farther from the model than a hand-made
  collider, fills openings, took up to 164 s for one model (438 s for all of them, against 89 s for
  the new generator) and made nothing for a mesh of two of them.
- The simplified mesh is close to the model, but with three times the triangles of a
  hand-made collider on average and ten times on some: its budget of 256 is not kept on a
  model of several elements.

What the artists build is neither. A hand-made collider is **a few boxes and simple convex
prisms, one per part of the model, all in one mesh**: a seat, a back, four legs; a bin and its
four wheels; from 60 triangles for a bench to a few hundred for a gate. Small parts (bolts, handles, wires) have no shape; a gap a
player cannot enter is closed, a gap they can enter is open.

## One measure

Every decision of the new generator is taken by one measure against one tolerance.

> **Air**: how far a convex shape stands from the model's surface, at the farthest point of
> the shape. A point of the shape inside the model's solid is at distance 0.

A shape *follows* a piece of the model when its air is within the **tolerance**, a fraction
of the model's size (1.5% by default: 3 cm on a 2 m model). Nothing else is asked of a shape:
no concavity, no volume ratio, no fill threshold, no profile fit. The consequence is the rule
an artist uses: a gap narrower than twice the tolerance is closed by the shape that bridges
it, a wider one stays open.

`CollisionAir` measures it: points over the shape's faces, each to the nearest point of the
model's surface (`TriangleBvh`), and a point behind a closed surface counts as inside.

## The pipeline

`CollisionShapes.Build(positions, indices, settings)`, arrays in and shapes out, safe on a
worker, managed code only:

1. **Repair.** Holes a flat cap closes are closed (`CollisionOpenRepair`): a missing underside
   is no opening.
2. **Frame.** The model's own axes (`CollisionFrame`): its node's axes when its large flat
   faces lie along them, else the directions of those faces. Every cut and every box is
   along them, never along a PCA frame.
3. **Elements.** The separate pieces of the mesh (`CollisionPiece.Islands`), each with its
   convex hull (`ConvexHull`, a quickhull of the package's own).
4. **Cut.** An element its hull follows is done. Another is cut by a plane along an axis: the
   largest slab a hull follows is peeled from one of its six sides, and the rest is cut
   again. A table top with its apron becomes a slab and four boards.
5. **Absorb and join.** A piece inside a larger piece's hull goes. Then any two pieces are
   joined while the hull of both still follows the model: what the cuts took apart without
   need comes back together, and elements that touch become one shape.
6. **Leave out.** A piece smaller than *Ignore Parts Under* (4% of the size) gets no shape,
   unless the model is made of such pieces only.
7. **Keep Max Shapes.** While there are more shapes than asked for, the nearest are joined at
   1.5 times the tolerance, then again; the result says how far the shapes then stand from
   the model.
8. **Finish.** A piece becomes a box along the model's axes when that box follows it, else a
   box along its own flat faces, else its hull reduced to a few corners (16 by default).

A piece without volume (a card, a plate without thickness) is a thin box in its own plane,
the least rectangle around its outline, and is measured and cut as that box: an L-shaped
plate becomes two.

The answer is a list of shapes (box or hull, each a closed mesh) with the counts the tab's
report words: elements, pieces, parts left out, the tolerance the shapes were joined at.

## Measured

`shapes` at its defaults (tolerance 1.5%, 32 shapes, parts under 4% left out), against the
hand-made collider of the same model where there is one:

| model | hand: tris | miss p95 | air p95 | air max | shapes: tris | shapes | miss p95 | air p95 | air max | s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| BabyCarriage | 322 | 3.31 | 3.95 | 9.37 | 654 | 32 | 1.38 | 1.99 | 3.07 | 9.1 |
| Bench_Metal_A | – | – | – | – | 722 | 58 | 0.41 | 0.75 | 1.55 | 2.2 |
| Carousel | 142 | 1.30 | 0.42 | 1.03 | 410 | 32 | 1.01 | 1.01 | 2.09 | 4.9 |
| CourtyardBench_A | 60 | 0.63 | 0.84 | 2.35 | 60 | 5 | 0.62 | 0.81 | 1.81 | 0.2 |
| Dumpster | 462 | 1.74 | 1.91 | 3.95 | 672 | 42 | 1.30 | 1.37 | 2.30 | 8.2 |
| Fence | – | – | – | – | 256 | 20 | 0.27 | 0.27 | 1.17 | 0.7 |
| Fence_Green | – | – | – | – | 256 | 20 | 0.31 | 0.25 | 1.35 | 0.5 |
| Generic_Chair_Office_A_01 | 104 | 1.66 | 1.74 | 3.90 | 402 | 27 | 1.26 | 1.89 | 2.64 | 0.5 |
| GunShelf_01_Short | 400 | 1.02 | 1.20 | 2.88 | 510 | 40 | 0.88 | 1.49 | 1.94 | 9.0 |
| Ladder_Handrails | – | – | – | – | 120 | 10 | 0.16 | 0.26 | 0.47 | 1.4 |
| Lamp_A | 98 | 0.32 | 0.22 | 1.32 | 154 | 8 | 0.41 | 0.83 | 1.30 | 0.9 |
| LongPCTable | 420 | 0.04 | 0.42 | 2.95 | 596 | 48 | 0.61 | 1.26 | 1.66 | 6.0 |
| OfficeBookcase | 154 | 0.61 | 1.01 | 2.13 | 240 | 20 | 0.51 | 0.75 | 1.07 | 1.8 |
| Park_Bench_A | 248 | 1.02 | 1.80 | 6.21 | 404 | 32 | 1.18 | 1.18 | 1.47 | 5.3 |
| Park_Gates | 752 | 0.22 | 0.34 | 2.13 | 1204 | 97 | 0.85 | 1.35 | 1.89 | 17.6 |
| ParkingBarrierSystem | 84 | 0.81 | 0.88 | 4.19 | 92 | 5 | 0.35 | 0.78 | 4.19 | 0.4 |
| RoofFence.001 | – | – | – | – | 156 | 13 | 0.12 | 0.58 | 0.65 | 4.6 |
| Roof_Pipe_A | – | – | – | – | 238 | 20 | 0.47 | 1.13 | 1.27 | 0.8 |
| SM_Staircase_Middle | 335 | 0.21 | 0.21 | 0.40 | 480 | 43 | 1.08 | 1.43 | 1.56 | 2.7 |
| SportFence_Fence_A_Short | – | – | – | – | 276 | 23 | 0.31 | 0.88 | 1.49 | 0.8 |
| Staircase_Railings_Middle | 160 | 0.32 | 0.27 | 0.54 | 188 | 17 | 0.24 | 0.65 | 1.44 | 0.5 |
| Storage_Pallete_Truck | 1594 | 0.19 | 0.19 | 0.72 | 320 | 20 | 1.18 | 1.08 | 1.57 | 2.0 |
| brick_wall_vertical | – | – | – | – | 542 | 32 | 1.02 | 1.48 | 2.33 | 8.8 |
| **mean** | **356** | **0.89** | **1.03** | **2.94** | **389** | | **0.69** | **1.02** | **1.75** | 3.9 |

`miss` is what the collider does not cover (from the model to the collider), `air` where it
stands away from the model (from the collider to the model); the 95th percentile and the
maximum of 4000 points, as a percentage of the model's size. Time is for the whole model on
four cores.

With the settings of the tab's presets, mean over the models:

| preset | tolerance | Max Shapes | parts left out under | triangles | miss p95 | air p95 | air max |
|---|---:|---:|---:|---:|---:|---:|---:|
| Static | 1.5% | 32 | 4% | 389 | 0.69 | 1.02 | 1.75 |
| Static Rough | 3% | 12 | 6% | 161 | 1.46 | 2.00 | 3.23 |
| Dynamic | 2% | 8 | 5% | 172 | 1.64 | 2.22 | 4.00 |
| Dynamic Light | 3% | 4 | 8% | 95 | 2.50 | 3.42 | 6.37 |
| Convex Decomposition before, 8 hulls | | | | 258 | 5.00 | 5.17 | 7.46 |

Max Shapes is per mesh of the model, so a model of several meshes has more.

## Where it is weak

- **Rubble and cloth** (a pile of bricks, a pram's hood): no few convex shapes follow them.
  The generator answers with its Max Shapes of hulls, joined beyond the tolerance, and says
  so. A wrapped and simplified surface suits them better (planned, below).
- **A building's shell, stairs, ground**: thin walls around rooms are a surface, not a set of
  solids, and every step of a staircase is a shape of its own (43 shapes for the staircase
  above). The Simplified mode is for them.
- **Time** grows with the number of elements: 18 s for the slowest of these models (six meshes), 0.2 to 9 s for the others.
  The work runs on a worker and can be cancelled.
- Nothing here was run inside Unity: the numbers are from the package's code built and run
  outside the editor.

## In the tab

**Shapes** is the Collision tab's first mode and its default. Its settings are the three
numbers above (Tolerance, Max Shapes, Ignore Parts Under; Corners per Hull under Fine-tuning)
and how the result is kept:

- **One Mesh**: all the shapes in one `_COL` mesh, a non-convex MeshCollider, as the hand-made
  colliders are. For an object that does not move.
- **Convex Hulls**: a `_COL_Hull{N}` mesh per shape, each a convex collider. For an object
  that moves. Prepare's Colliders step makes a box along its node's axes a BoxCollider.

The presets are the rows of the table above (Static, Static Rough, Dynamic, Dynamic Light)
and **Surface**, the Simplified mode at its defaults. The result says, per source mesh, how
many shapes and boxes were made, the fit measured both ways, whether every shape is within
the tolerance or how far the shapes joined for Max Shapes stand from the model (a warning),
and how many small parts were left out. The work is a job on a worker: progress and Cancel
in the strip at the bottom of the window.

**Convex Decomp** (CoACD / V-HACD) stays as the third mode, with its settings as they were,
for a model Shapes does not suit.

## What follows

1. **Simplified** keeps its triangle budget on a model of many elements.
2. **Wrap**: a remeshed and simplified shell for rubble and organic models.
3. The layers built around V-HACD and CoACD (part groups, element preparation, shape
   fitting, the opening guard) leave the package once Shapes has been used on real work.

## Measuring again

```
Tools~/CollisionBench/run.sh fbx   <folder with .fbx> <models>
Tools~/CollisionBench/run.sh bench <models> <out> shapes,simplified,convex
```

See `Tools~/CollisionBench/README.md`. A change to the generator comes with these numbers.
