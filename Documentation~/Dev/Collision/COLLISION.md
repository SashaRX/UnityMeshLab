# Collision

How the Collision tab makes a collider, why it makes it that way, what it measures on real models, and what was tried
and turned down. The numbers come from `Tools~/CollisionBench` (outside Unity) and are of December 2026, when each
generator was made; they can be measured again at any time (last section). Nothing here was measured inside Unity.

## Where the code is

| Part | Code |
|---|---|
| The generators, pure data, safe on a worker | `Editor/Collision/`: `CollisionProxy`, `CollisionWrap`, `CollisionCompound`, `CollisionConvex`; `CollisionShapes` (joins, boxes, hulls), `CollisionPiece` (a piece with its hull), `CollisionElements` (a mesh's elements), `CollisionFramed` (a mesh as Proxy and Compound start from it: its holes closed, its corners along its own axes) |
| The one measure of a shape | `CollisionAir` |
| Which method a part gets, and what is inherited | `CollisionPlan` |
| The model's triangle limit | `CollisionBudget` |
| Parts already built | `CollisionPartCache` |
| The tab's Per Part way, its live preview, its use from Prepare | `Editor/Tools/CollisionMeshTool.Parts.cs`, `.Preview.cs`, `.Batch.cs` |
| The One Surface and Cut into Convex Pieces ways | `Editor/Tools/CollisionMeshTool.cs`, `Editor/CollisionMeshBuilder.cs`, `Editor/Geometry/Collision*.cs` |
| What a run made, what a save writes and takes out, the colliders after it | `Editor/Tools/CollisionMeshTool.Result.cs` |
| The settings and the plan between sessions, and their Undo | `Editor/Tools/CollisionMeshTool.Settings.cs`, `CollisionMeshToolPlans.cs`, `CollisionMeshToolState.cs` |
| The Scene view and the 3D view, the row of a picked object | `Editor/Tools/CollisionMeshTool.Scene.cs` |
| The hull | `Editor/Core/Geometry/ConvexHull.cs` |
| A hull mesh read back as a primitive | `Editor/Geometry/CollisionHullShape.cs`, used by `Editor/Prepare/ColliderStep.cs` |
| Presets, words, colours | `CollisionPresets`, `CollisionReport`, `CollisionPalette` in `Editor/Geometry/` |

**How to Make It** in the tab offers three ways, and the code and the tables below name two of them differently: **Per
Part** is `CollisionMode.Parts`, the plan; **One Surface** is `Simplified`, one mesh per source mesh with its render
edges kept; **Cut into Convex Pieces** is `ConvexDecomposition`.

Rules a change must keep: a part is never cut to fit shapes to it, a shape is judged by `CollisionAir` alone, a hull is
built by `ConvexHull` alone, and a part of the plan is built only through `CollisionPartCache`. A change to a generator
is measured with the bench and shown as pictures beside the hand-made colliders before it is proposed.

## How colliders are made elsewhere

- **Two colliders, not one.** Unreal keeps a *simple* collision (boxes, spheres, capsules, convex hulls) and a *complex*
  one (the triangle mesh) per model ([Simple versus Complex
  Collision](https://dev.epicgames.com/documentation/en-us/unreal-engine/simple-versus-complex-collision-in-unreal-engine)).
  Unity has the same split: a non-convex MeshCollider only for what does not move (never on a non-kinematic Rigidbody),
  a convex one limited to 255 triangles, primitives and compounds of as few primitives as possible for what moves ([Mesh
  collider](https://docs.unity.com/en-us/engine/6000.6/manual/physics-section/physics-overview/collision-section/collider-shapes/mesh-colliders/class-mesh-collider),
  [collider
  types](https://docs.unity.com/en-us/engine/6000.6/manual/physics-section/physics-overview/physics-optimization/cpu/collider-types)).
  PhysX limits a convex mesh to 255 vertices and faces
  ([Geometry](https://nvidia-omniverse.github.io/PhysX/physx/5.6.0/docs/Geometry.html)).
- **What does not move gets one simplified mesh.** Unreal's *LOD for Collision* takes any LOD as the collision mesh, and
  a Nanite mesh's fallback, simplified by a share of the triangles or by a relative error, is what complex collision
  uses ([Nanite](https://dev.epicgames.com/documentation/en-us/unreal-engine/nanite-technical-details)). Unity's Asset
  Transformer (Pixyz) *Proxy Mesh* builds a closed mesh without insides by marching cubes over dilated voxels, "for mesh
  colliders and shadow meshes" ([Proxy
  Mesh](https://docs.unity.com/en-us/asset-transformer-sdk/2026.4/manual/functions/proxyfrommeshes.md)); Simplygon's
  remeshing makes a new two-manifold mesh with its holes filled
  ([Remeshing](https://documentation.simplygon.com/SimplygonSDK_10.1.400.0/concepts/remeshing.html)).
- **What moves gets a primitive, a k-DOP or a few hulls.** Unreal's Static Mesh Editor offers box, sphere, capsule,
  10/18/26-DOP and Auto Convex ([Setting Up
  Collisions](https://dev.epicgames.com/documentation/en-us/unreal-engine/setting-up-collisions-with-static-meshes-in-unreal-engine));
  its Mesh to Collision tool adds oriented boxes, swept hulls and the primitive of least volume
  ([ECollisionGeometryType](https://dev.epicgames.com/documentation/en-us/unreal-engine/API/Plugins/MeshModelingToolsExp/ECollisionGeometryType)).
- **Automatic decomposition is not trusted by its own authors.** Epic's FBX pipeline page: "Breaking up a non-convex
  mesh into convex primitives is a complex operation, and can give unpredictable results", with the advice to build
  `UCX_` hulls by hand ([FBX Static Mesh
  Pipeline](https://dev.epicgames.com/documentation/en-us/unreal-engine/fbx-static-mesh-pipeline-in-unreal-engine)).
  Houdini's export has the same three kinds: the mesh itself or a LOD, primitives, convex ([Houdini Engine,
  collisions](https://www.sidefx.com/docs/houdini/unreal/meshes/collisions.html)).

No public description of a studio's own pipeline was found; this rests on the documentation of the engines and the
packages.

## One measure

Every generator asks one question of a shape, with one number for an answer.

**Air** is how far a convex shape stands from the model's surface, at the farthest point of the shape. A point of the
shape inside a closed part of the model is at distance 0. `CollisionAir` lays points over the shape's faces (800 at
most, 120 for a quick look) and asks for the nearest point of the model's surface.

A shape *follows* a piece of the model when its air is within the **tolerance**, a share of the part's size. Nothing
else is asked: no concavity, no volume ratio, no fill threshold. The result is the rule an artist uses: a gap narrower
than twice the tolerance is closed by the shape that bridges it, a wider one stays open.

Boxes are laid along the node's own axes or along the directions of the part's large flat faces (`CollisionFrame`),
never along principal axes (PCA): detail on one side of a part turns that frame towards the detail. Measured on
2026-12-02 (error is the largest distance between the box and the part's surface):

| Part | Principal frame | Along the part's axes |
|---|---|---|
| Slab 4 x 2.5 x 0.2 m with a sill near one end | turned 2.9 degrees, error 0.22 m | error 0.10 m, the sill's depth |
| The slab with six slats 2 cm deep on one side | turned 20.5 degrees, error 1.31 m | error 0.02 m |
| Crate 1 m with a batten 2 cm high on its lid | turned 37.1 degrees, error 0.73 m | error 0.02 m |

## The proxy, for what stands still

What artists build by hand is one mesh, a simple closed shape per part of the model: a box for a plank, a prism for a
wheel, a tube of three sides for a handrail, a coarse shell for a body, nothing for a bolt; 60 triangles for a bench, a
few hundred for a gate. A gap a player cannot enter is closed. `CollisionProxy.Build` makes that:

- **Nothing is cut.** An element of the model (a piece of its surface that touches nothing else) stays whole. Holes a
  flat cap closes are closed first (`CollisionOpenRepair`): a missing underside is no opening.
- **An element a convex shape follows becomes that shape**: a box, else a hull of at most 16 corners.
- **Neighbours one shape follows are joined** (two planks side by side), the pair with the least air first.
- **An element inside another's shape is left out**, and so is one smaller than **Skip Pieces (% of part)**, unless
  every element is that small. On a part left to Auto the same setting is **Skip Parts (% of model)**, and it also
  decides which parts get no collider at all.
- **An element no convex shape follows stays a surface** (an L-shaped block, a bent leg) and is simplified by
  meshoptimizer on positions alone: the render mesh's hard edges and UV seams mean nothing to a collider.
- **A tube stays a tube.** An element thinner than the tolerance would fold flat within it, a ribbon where a handrail
  was. It is simplified with the edges along it kept as edges, and then only within half its thickness.
- **No part goes missing.** The simplifier's own error does not count a part it collapsed to nothing, so each surface is
  measured against its result; where some of it is farther than twice the error, it is simplified again at half the
  error, four tries in all. If none of them holds, it is kept as it is.
- **The tolerance decides, the triangles are reported.** With *Max Triangles* set, the tolerance is raised by half,
  twice at most, and the result says how far it went and whether the limit was met.

Defaults: tolerance 2%, no triangle limit, parts under 4% left out, 16 corners a hull.

### Measured

23 models of a game, 15 of them with a collider made by hand. Distances are a percentage of the model's size, mean over
the models. *Miss* is from the model to the collider (what it does not cover), *air* from the collider to the model
(where it stands in the air).

| Collider | Models | Triangles | Miss p95 | Miss max | Air p95 | Air max |
|---|---:|---:|---:|---:|---:|---:|
| made by hand | 15 | 356 | 0.89 | 2.01 | 1.04 | 2.98 |
| **proxy**, tolerance 2% (default) | 23 | 330 | 0.71 | 1.69 | 0.84 | 1.78 |
| **proxy**, tolerance 1.5% | 23 | 430 | 0.50 | 1.32 | 0.57 | 1.37 |
| shapes, the generator before it (cuts) | 23 | 389 | 0.69 | 2.00 | 1.02 | 1.75 |
| One Surface (render edges kept) | 23 | 1170 | 0.13 | 0.42 | 0.17 | 0.88 |
| Cut into Convex Pieces (V-HACD / CoACD, 8 hulls) | 23 | 258 | 5.00 | 7.09 | 5.17 | 7.46 |

The proxy has the triangles of the hand-made colliders and stands closer to the model on both measures. All 23 models
took 22 s (the shapes 89 s, the convex decomposition 438 s).

Per model, at the defaults:

| model | source tris | elements | hand tris | hand miss p95 / air p95 | proxy tris | boxes / hulls / surfaces | left out | miss p95 | air p95 | air max | s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| BabyCarriage | 4422 | 76 | 322 | 3.35 / 3.92 | 741 | 6 / 11 / 9 | 36 | 1.16 | 1.17 | 3.77 | 0.9 |
| Bench_Metal_A | 3888 | 56 | - | - | 872 | 12 / 0 / 28 | 16 | 0.59 | 0.53 | 1.86 | 0.4 |
| Carousel | 5930 | 102 | 142 | 1.35 / 0.42 | 706 | 7 / 2 / 9 | 72 | 0.70 | 0.71 | 1.48 | 1.1 |
| CourtyardBench_A | 120 | 7 | 60 | 0.63 / 0.82 | 60 | 5 / 0 / 0 | 0 | 0.61 | 0.85 | 1.44 | 0.2 |
| Dumpster | 2437 | 68 | 462 | 1.63 / 1.83 | 558 | 24 / 11 / 3 | 8 | 1.15 | 1.24 | 1.97 | 0.3 |
| Fence | 236 | 18 | - | - | 216 | 10 / 0 / 3 | 4 | 0.00 | 0.00 | 0.85 | 0.0 |
| Fence_Green | 240 | 18 | - | - | 216 | 10 / 0 / 3 | 4 | 0.00 | 0.00 | 0.26 | 0.0 |
| Generic_Chair_Office_A_01 | 684 | 10 | 104 | 1.62 / 1.82 | 231 | 6 / 1 / 3 | 0 | 1.58 | 1.38 | 2.50 | 0.0 |
| GunShelf_01_Short | 868 | 40 | 400 | 1.02 / 1.20 | 634 | 10 / 0 / 9 | 2 | 1.12 | 1.20 | 1.89 | 1.2 |
| Ladder_Handrails | 206 | 6 | - | - | 72 | 6 / 0 / 0 | 0 | 0.17 | 0.24 | 0.49 | 0.5 |
| Lamp_A | 939 | 14 | 98 | 0.30 / 0.24 | 196 | 4 / 2 / 2 | 1 | 0.48 | 0.84 | 2.10 | 0.3 |
| LongPCTable | 1544 | 33 | 420 | 0.04 / 0.59 | 334 | 12 / 2 / 3 | 12 | 0.61 | 0.96 | 1.72 | 0.4 |
| OfficeBookcase | 216 | 20 | 154 | 0.59 / 1.01 | 209 | 11 / 2 / 3 | 0 | 0.62 | 0.56 | 1.70 | 0.2 |
| Park_Bench_A | 9110 | 25 | 248 | 1.00 / 1.82 | 638 | 4 / 2 / 8 | 1 | 1.53 | 1.54 | 2.05 | 1.1 |
| Park_Gates | 13789 | 99 | 752 | 0.21 / 0.37 | 543 | 22 / 3 / 7 | 30 | 1.34 | 0.99 | 2.32 | 8.3 |
| ParkingBarrierSystem | 1166 | 13 | 84 | 0.81 / 0.92 | 92 | 3 / 2 / 0 | 7 | 0.27 | 1.05 | 4.19 | 0.3 |
| RoofFence.001 | 2130 | 38 | - | - | 156 | 13 / 0 / 0 | 2 | 0.12 | 0.58 | 0.65 | 4.3 |
| Roof_Pipe_A | 152 | 6 | - | - | 110 | 4 / 0 / 2 | 0 | 0.44 | 0.42 | 1.11 | 0.0 |
| SM_Staircase_Middle | 486 | 10 | 335 | 0.21 / 0.21 | 212 | 5 / 0 / 5 | 0 | 1.08 | 1.08 | 1.08 | 0.1 |
| SportFence_Fence_A_Short | 666 | 24 | - | - | 120 | 10 / 0 / 0 | 0 | 0.28 | 1.61 | 1.95 | 1.3 |
| Staircase_Railings_Middle | 276 | 15 | 160 | 0.32 / 0.27 | 146 | 8 / 0 / 2 | 4 | 0.24 | 0.32 | 0.77 | 0.2 |
| Storage_Pallete_Truck | 4237 | 38 | 1594 | 0.19 / 0.20 | 352 | 8 / 1 / 2 | 14 | 0.97 | 1.11 | 2.05 | 0.5 |
| brick_wall_vertical | 1176 | 1 | - | - | 175 | 0 / 0 / 1 | 0 | 1.25 | 1.01 | 2.82 | 0.0 |

*Left out* counts the elements inside another's shape and the ones under the size limit.

### Where it is weak

- **Models of tubes cost triangles.** A carousel of bent handrails is 706 triangles where the artist's is 142: the
  artist drew each rail as three long sides, the simplifier keeps four or five and more turns. A tube made as a swept
  section would close the gap.
- **One element is the unit.** A model made as one welded shell is one surface: nothing in it becomes a box and nothing
  of it is left out.
- **Open, intersecting or doubled geometry** is taken as it is, apart from holes a flat cap closes. The wrap is for it.
- The surfaces need the native plugin (meshoptimizer). The boxes and hulls do not.

## The wrap, for geometry with no clean parts

Rubble, a ruin, an organic shape, a kitbash of parts that pass through each other, faces doubled or left open: there the
packages remesh (the survey above), and so does `CollisionWrap.Build`. The model is filled into a grid as a solid
(`RemeshNative.Voxelize`, the remesh of Remesh & Bake), the surface of the solid is fitted back to the model, pieces
smaller than the detail are left out, and each of the rest is simplified on positions alone and measured: every corner
and face of the shell within twice the tolerance of the result, and at least half of its volume still in it, or it is
simplified again at a smaller error. The simplifier's own error is no bound: a thin part of the shell folds or goes
within it.

The result has no open edge, is one skin over parts that cross, and has nothing inside. The price is the cell: a part
thinner than a cell is thickened to one or lost, an opening narrower than a cell is shut, a thin part may fold into a
sheet of two sides. Asking for a shell with no such fold cost six times the triangles on the reference models, so it is
not asked.

It needs the Remesh library of Project Settings ▸ Mesh Lab. With that library off the row of a part set to Wrap says so
and nothing is built for it.

By the cells along the longest side, tolerance 2%:

| Collider | Triangles | Miss p95 | Miss max | Air p95 | Air max | Time, all models |
|---|---:|---:|---:|---:|---:|---:|
| wrap, 32 cells | 272 | 2.28 | 3.91 | 2.34 | 3.92 | 4 s |
| **wrap, 64 cells** (default) | 365 | 1.31 | 2.79 | 1.30 | 2.40 | 22 s |
| wrap, 96 cells | 536 | 0.99 | 2.27 | 0.93 | 2.07 | 59 s |
| wrap, 128 cells | 635 | 0.94 | 2.32 | 0.82 | 2.28 | 151 s |
| proxy (2%) | 330 | 0.71 | 1.70 | 0.84 | 1.82 | 22 s |

These models are props of clean parts, and the proxy is the better collider on nearly every one. A fence of thin bars
comes out of the wrap thickened and wavy (miss max 6%), a carousel's tubes as a tangle. So the proxy is the default and
the wrap is for what the proxy cannot read.

## One convex shape

`CollisionConvex.Build` makes one shape around a part, and holds every point of it:

- **Hull**: on as few corners as keep the others within half the tolerance, 16 at most; a box in its place where a box
  stands no farther than the tolerance.
- **Box, Capsule, Sphere** by name. A frame turned against the node's is taken only where the shape along it is under
  half the volume: a plank turned in its node gets its own box, a pallet truck no tilted one.
- **Primitive**: the one of the three that stands closest on average (`CollisionAir.Mean`; the largest distance, at one
  corner of each, tells them apart badly). The box stays unless a round shape stands within three quarters of its air.

A sphere and a capsule are also kept as a mesh (62 and 74 points) that stands around the shape, so that they travel
through the FBX as `_COL_Hull{N}` like any hull and are read back as primitives (below).

One shape per mesh, on the 23 models:

| Collider | Triangles | Miss p95 | Miss max | Air p95 | Air max |
|---|---:|---:|---:|---:|---:|
| **hull** (16 corners) | 42 | 5.34 | 8.03 | 8.64 | 11.16 |
| **primitive** | 25 | 6.82 | 9.20 | 12.94 | 15.64 |

Every primitive here came out a box: none of the models is a ball or a rod. The sphere and the capsule are not measured on
a real model.

A chair's hull closes the space under the seat. That is the price of one cheap collider, and the answer to it is a shape
per part, not a cut through the parts.

## The compound, for what moves and is more than one lump

A body that moves collides with convex shapes only, and each one costs: a hull per element is 23 shapes a model on the
reference set, 60 on the worst, where an artist gives a handful. `CollisionCompound.Build` makes a part a few convex
shapes of its own elements, none of them cut: each element starts as its hull, one inside another's hull is left to it,
neighbours one shape follows are joined, small ones are left out, and while there are more than **Max Shapes** (8) the
two that one shape follows closest are joined, the distance allowed growing by half each round. The result says how far
it went. Each shape ends as a box where a box follows it, else as a hull. Max Shapes is per part.

| As a body that moves | Shapes (median, most) | Triangles | Miss p95 | Miss max | Air p95 | Air max |
|---|---|---:|---:|---:|---:|---:|
| one hull per mesh | 1 | 42 | 5.33 | 7.99 | 8.63 | 11.16 |
| compound, Max Shapes 4 | 4, 17 | 93 | 2.58 | 4.59 | 4.37 | 7.13 |
| **compound, Max Shapes 8** (default) | 8, 28 | 126 | 1.94 | 3.77 | 3.86 | 6.58 |
| compound, Max Shapes 16 | 9, 28 | 144 | 1.80 | 3.45 | 3.77 | 6.29 |
| a hull per element | 20, 60 | 413 | 1.41 | 3.10 | 3.48 | 6.24 |

Past eight little is gained, because what is left is not between elements but inside them: a table top in one piece with
its legs, a gate's frame, a flight of stairs are one element each, and one element is one convex shape here. Such a part
needs a collider made by hand, or to stand still.

## The plan over a model's parts

One method for a whole model is rarely right: a cart is a body, four wheels, bolts that need no collider and
a handle that is a tube. `CollisionPlan` is the model's collision as rows over its hierarchy, named by the node's path
below the root. It is pure data: the facts Auto needs are handed in by the tab.

- **A row sets only what it wants different** and takes the rest from the nearest row above that sets it. The plan
  stores only the rows that set something.
- **Auto** decides in this order, and says why: a part with a collision mesh made by hand keeps it; a part smaller than
  the detail gets none; a part its hull follows is that hull; of the rest, a model that stands still gets a proxy and
  one that moves a compound.
- **The Object** is set once for the model: **Stands Still** (static) or **Moves** (dynamic). A mesh method (Proxy,
  Wrap, LOD) named on a model that moves is not replaced behind the user's back: the row is marked with why it cannot be
  made, since PhysX does not collide a non-convex mesh on a body that moves.
- **Join** gives a part's geometry to the nearest row above that is not joined.
- **Keep Existing** (`Keep`) leaves the part the collision mesh that is in the model.
- **Elements**, the *pieces* of the tab. They stand under their mesh's row once **Find Pieces**, or a run that took them
  apart, has found them; the row's **Pieces** setting says whether they are one part (**Together**) or parts of their
  own (**Each on Its Own**). An element is named by number (`Bench[0]#3`), numbered in the order of the first triangles,
  so the name holds while the mesh's triangles keep their order. Vertices are joined by exact position first: a UV seam
  or a hard edge splits nothing. An element cannot be a LOD, a hand-made mesh or a compound.
- **What is kept.** The colliders made of one source mesh, its own and its elements', are kept together: as hulls when
  every one is convex, else as one mesh that is not.

Auto on the 23 models, each mesh a part: 329 triangles against the proxy's 330, miss p95 0.71, air p95 0.83. On props
like these Auto is the proxy. Taking every element apart, each made by Auto:

| | Triangles | Miss p95 | Miss max | Air p95 | Air max |
|---|---:|---:|---:|---:|---:|
| Auto, a mesh one part (Static) | 329 | 0.70 | 1.71 | 0.83 | 1.78 |
| Auto, elements apart (Static) | 627 | 0.45 | 1.31 | 0.50 | 1.44 |
| one hull per mesh (Dynamic) | 42 | 5.32 | 8.02 | 8.67 | 11.13 |
| Auto, elements apart (Dynamic, a hull per element) | 413 | 1.41 | 3.10 | 3.48 | 6.24 |

On a model that stands still this follows the model closer for twice the triangles: a proxy of the whole mesh joins
neighbours and leaves out what is small against the whole.

### Presets

The presets are kinds of object, offered under **What Is It?**: a body and the model's row, one method and its settings.
The tab starts with **Automatic**, a plan that sets nothing; a recipe of Prepare starts with Static Prop. Which kind is
pressed is read back from the plan (`CollisionPresets.Matching`), and a setting the method does not read is no
difference. Each measured on the 23 models as the method of every part:

| Preset | Body | Method | Settings | Triangles | Miss p95 | Miss max | Air p95 | Air max |
|---|---|---|---|---:|---:|---:|---:|---:|
| Static Prop | Static | Proxy | 2%, pieces under 4% left out | 330 | 0.71 | 1.73 | 0.84 | 1.80 |
| Architecture | Static | Proxy | 1%, pieces under 1% left out | 540 | 0.40 | 0.96 | 0.42 | 1.19 |
| Rubble | Static | Wrap | 64 cells, 2% | 365 | 1.33 | 2.77 | 1.30 | 2.41 |
| Dynamic Prop | Dynamic | Compound | 8 shapes a part, 2% | 126 | 1.95 | 3.75 | 3.87 | 6.54 |
| Dynamic Simple | Dynamic | Hull | 16 corners, 2% | 42 | 5.28 | 8.01 | 8.64 | 11.17 |

- **Architecture** keeps what a prop may lose: a step, a sill, a handrail are under 4% of a wall's size. The models
  measured are props, so its row says what a finer proxy costs, not how it does on a building. A wall of loose bricks
  has nothing to gain from it: it comes back as its source mesh (1,176 triangles), where Static Prop makes 175 and
  Rubble 316.
- **Surface**, the sixth preset, is the One Surface way at its defaults and no plan of parts. Its button says **Ground /
  Shell**. The plan keeps it with its settings (`CollisionPlan.OneSurface`), beside the rows of the parts, so a model
  stays one surface for the team and in Prepare; Convex Pieces alone is a setting of the project.

### The model's triangle limit

`CollisionBudget.Fit` holds a model to a number of triangles over all its parts (**Model Max Triangles**). Only parts
made as a proxy give triangles. Each is tried looser in four even steps, up to 1.75 times its tolerance, and the step
taken is the one that gives the most triangles for the distance it adds, until the model fits or no step is left; a part
loosened further than needed is taken back. The steps of every proxy are built side by side before the choice and kept,
so moving the limit builds nothing again.

**A limit the model cannot meet is said, never forced.** Past 1.75 the proxy stops being the part's collider: at 2.25
the loop of a pallet truck's handle and of a pram's closes into a plate, at 1.75 both are still tubes.

| Limit, as a share of what the model comes to without one | Triangles | Miss p95 | Miss max | Air p95 | Air max | Models within it |
|---|---:|---:|---:|---:|---:|---|
| none | 329 | 0.72 | 1.69 | 0.83 | 1.78 | |
| 70% | 238 | 1.04 | 2.54 | 1.40 | 2.59 | 12 of 23 |
| 50% | 231 | 1.12 | 2.50 | 1.52 | 2.70 | 6 of 23 |

Models of tubes hardly give (Bench_Metal_A 872 to 868), boxes and hulls have nothing to give, and a fence of posts and
rails gives in one jump (RoofFence.001 156 to 12). The limit is a way to see which models are over it, not a way to make
any model fit.

## How the tab builds and previews

- Generate and the live preview build through the same `BuildParts`, on a worker, a core left to the editor. Wraps are
  started first; only their voxel fill, which is large and native, runs one at a time. One Surface, its triangle estimate
  and the fit take a mesh per core through the same loop, `CollisionShapes.EachLong`; the meshes of Rebuild Solid, which
  fills the same grid, go in turn.
- **A part is built once.** `CollisionPartKey` hashes the part's geometry by its contents, the row's settings, the body,
  the decided method and the facts Auto read. A change of one row builds one part, and a mesh edited in place is another
  part without the tab being told. A result no run asked for in the last four runs is dropped. Hashing cost 0.2 ms for
  20,000 triangles and 11 ms for 600,000.
- **The preview** starts 0.3 s after the plan stops changing, reads the meshes for at most 4 ms a step and keeps nothing
  for the save. It compares the model by its meshes' counts, submesh topology/index ranges/base vertices, bounds, placement and dirty count, so a mesh edited in
  place with none of these changed is not seen by it. A change of the plan reads no mesh again: the preview keeps what it
  read while those stand. A model refresh (including mesh Undo/Redo), a project change, returning to the tab and toggling
  Live Preview discard both the read cache and the completed/in-flight preview; clearing only the arrays would leave
  an unchanged preview key current forever. A completed worker's key is checked again before publication. Generate
  also retires that snapshot, reads the meshes itself and takes nothing from the preview on trust. Built parts still
  reuse their content keys. An external script that edits geometry without changing the stamp or notifying the window
  must trigger a refresh (toggling Live Preview also rereads it); before saving, run Generate again. These cheap stamps,
  including the generated-result save gate, are not content fingerprints. There is no periodic full-geometry scan.
- One build at a time: a cancelled run may still be inside a native call when the next one starts, so the next waits its
  turn.
- The preview does not measure the fit. Generate does.
- The Unity 6000.7.1f1 regression profile is in [Collision preview validation](../Tests/COLLISION_PREVIEW_6000_7.md).
- In the Scene view and the 3D view the colliders of the picked row keep their colour and the others fade; an object
  selected in the scene picks its row.
- **A result can be saved while its settings, its plan and its model stand.** After a change of any of them the save
  waits for another Generate. The result itself is dropped only when the meshes it was made of are gone, so an Undo or a
  refresh of the window costs nothing.
- Every change of the plan or of a setting is a step of Unity's Undo (`IUvToolUndo`, `CollisionMeshToolState`).

## What a save does to collision already in the model

The save goes through the FBX's document (`FbxStructureWrite`, see [FBX](../Fbx/FBX.md)) and the sidecar.

- The saved collision of a part that has no collider any more leaves the file, also when the result made no mesh at all.
- So does collision Mesh Lab made for the same parts from another level (**Made From**).
- **A collision mesh made by hand** leaves once every part it is the collision of has a collider made or is named None.
  A mesh named after a part and standing beside it is that part's; one named after no part is the whole model's. It
  stays, with the reason said, when one of its parts keeps it, was not built, is a mesh left out of the run, or got no
  collider because **Auto** found it too small: only a None the user named is a decision about the hand-made mesh.
- It leaves with its own hulls. One that holds a node that is no collision node, or another part's, stays.
- Over Generate the tab names the hand-made meshes the save would take out, with **Keep It** beside them. In Per Part it
  sets Keep Existing on their parts. The other two ways follow the same rule but have no parts to set it on: there the
  choice is kept per model, nothing is made for those meshes, and **Replace It** takes it back.
- **Mesh Lab knows its own collision** by the sidecar's entries, and with no sidecar by the name a save gives the node:
  the source mesh's name, `_Instance` and 16 hexadecimal digits of its path's hash
  (`CollisionHierarchyAnalyzer.InstanceMesh`). Such a node is made again, never kept as made by hand.
- A MeshCollider in a prefab or a scene that used the removed mesh has no mesh afterwards, until the colliders are made
  again from the collision nodes of the file: by **Make Colliders** in the tab, which runs Prepare's Colliders step
  alone on the model in the scene, with or without a recipe, or by Prepare.
- **Remove from FBX…** takes every collision node out of the file.
- The plan is saved in the model's sidecar with the collision it made. From the moment it is changed it is also a file
  under `Library/MeshLab/CollisionPlans/`, by the model's GUID, so it outlives the window and Unity, and in a project
  without sidecars it is all there is. When the sidecar holds another plan than the one that file was changed from, a
  colleague's through version control, the sidecar's is the later word. The settings of the other two ways are the
  project's, in the editor preferences.
- An entry is keyed by the mesh's name and its path below the root, so two nodes that share a mesh keep their own
  collision. A source renamed or moved since then refuses the save: generate again.
- A row's path is the node's path below the root of the model as it is shown, so a plan made on a model nested in
  another prefab holds for that nesting.

### Hulls read back as colliders

A convex result is a `{key}_COL` node with `{key}_COL_Hull{N}` meshes under it; a mesh result is the `{key}_COL` mesh.
Prepare's Colliders step makes the components:

| Collision node | Collider |
|---|---|
| `_COL` | non-convex MeshCollider |
| `_COL_Hull{N}` | convex MeshCollider |
| a hull that is a box along its node's axes, on a node at the root's placement | BoxCollider |
| a hull around a sphere, or around a capsule along one of its node's axes, placed so and scaled alike along the axes | SphereCollider, CapsuleCollider |
| a hull without volume | non-convex MeshCollider and a warning: no convex collider can be cooked from it |

- The shape is read from the mesh, within a ten-thousandth of its diagonal, so a box authored in a modelling program is
  one too.
- A box on a node off the root's placement stays a mesh: that offset may yet be baked into the mesh, which a mesh
  collider follows and a box's centre would not.
- A round hull under an uneven scale stays a mesh: Unity scales a sphere and a capsule by the largest axis, a mesh by
  each.
- An earlier run's convex MeshCollider is not replaced by a primitive.

## In Prepare

The Collision step (`Editor/Prepare/CollisionStep.cs`, off in a recipe until turned on) makes the collision of a model
that has none, by the plan saved with the model when that sets anything, else as the recipe's **Kind of Object**. A
model that has collision is left as it is, so a second run changes nothing. The making is the tab's own
(`CollisionMeshTool.MakeForModel` over an instance in a preview scene, reached through `ModelCollision.Make`), with the
same cache.

- A model with several LOD groups, or with a mesh outside its group that is not under the group's node, is refused and
  nothing is written: a collider of a part of the model would stand as "the model has collision" from then on.
- One call from code in the open editor (`PrepareRunner.Apply`) makes nothing and says where to run it: the making takes
  seconds and would hold the editor. The Prepare tab, its menu items, a recipe's Run on First Import and `PrepareBatch`
  make it.

## Cut into Convex Pieces, the way that was there before

CoACD and V-HACD, kept as the third way for a model no method of the plan suits. It stood five times farther from the
models than a hand-made collider, filled openings, took up to 164 s for one model and made nothing for a mesh of two of
them. **Cutting Method** chooses between CoACD (**By Planes**, the default) and V-HACD (**By Voxels**); a piece that is
not closed is cut by voxels either way.

CoACD is built with two parts of ours (`Native~/src/coacd/`), so that the package holds nothing under the LGPL or the
MPL: the triangulation that closes a cut, in place of the CDT library, and the Sobol points, in place of its `sobol.cpp`.
The points are the same to the bit. The triangles of a cut can come in another order, so the hulls differ about as much as
with another seed. Measured on 2026-12-24 outside Unity, 24 closed shapes (12, as they are and turned), 3 seeds each,
concavity 0.05: the same shapes were cut and the same one was refused before and after, the number of hulls was
692 before and 687 after in all (the middle of each three), and it took no longer.

Three buttons set it up:

- **Detailed**: the decomposition alone, 16 hulls.
- **Coarse Pieces**: the mesh's elements grouped and prepared before the decomposition, 8 hulls.
- **Structural**, the one it starts with: Coarse Pieces, and before each group is decomposed a box is tried, then convex
  profiles extruded along its thinnest axis. It exists because a decomposition of slats and boards gives lumps where two
  boxes and a few prisms are the part. On a packed park bench (3,832 triangles) it made two boxes and six profiles, 96
  triangles, where Coarse Pieces made 224. A group nothing simple follows within **Shape Fit** (7.5% of its diagonal)
  goes to the decomposition.

**Keep Openings Wider Than** (0.2 units, `CollisionOpeningGuard`) is there because every other limit of this way is
relative to a part, and a relative tolerance closes any opening narrower than twice itself: on a long wall that is a
doorway. The limit is absolute: a fit stops at half of it, and while hulls stand farther than that from the model the
decomposition runs again finer (V-HACD at a volume error of 40, 10 and 1%, CoACD at a concavity of 0.03, 0.02 and 0.01)
and the closest result is kept. Measured outside Unity on 2026-12-02 with V-HACD, Structural, 8 hulls; "closed" is the
share of the opening inside a shape:

| Model | Without the limit | With the limit at 0.2 |
|---|---|---|
| Wall 6 x 3 m, door 0.9 m | 1 box, 100% closed | 8 hulls, 2% |
| Wall 6 x 3 m, door 1.2 m | 2 profiles, 50% closed | 8 hulls, 2% |
| Wall 6 x 3 m, window 1.2 x 1.2 m | 1 box, 100% closed | 8 hulls, 15% |
| Trough 1.5 x 0.6 x 0.5 m | 1 hull, 100% closed | 8 hulls, 10% |

Its limits: the profile fitter cuts only at a quarter, a half and three quarters, so a wall with a doorway costs eight
hulls where three boxes would do; and a hull budget too small to split (2 hulls for the wall with the 0.9 m door) leaves
the opening 58% closed, since the limit cannot add hulls.

## Turned down: cutting the parts into shapes

`CollisionShapes.Build` was the tab's default before the proxy. It cut an element its hull did not follow by planes
along the model's axes, peeling the largest slab a hull followed from one of its six sides, and joined back what the
cuts took apart without need. Its numbers were close to the hand-made colliders' (first table above) and it was turned
down all the same: cutting is the family of V-HACD and CoACD, an automatic decomposition of what the artist would have
kept whole. A staircase came to 43 shapes, rubble and cloth ran into the shape limit, and it was four times slower than
the proxy. Do not bring it back for its numbers.

With the settings of the presets the tab had then, mean over the models of the first table (distances as a percentage of
the model's size, p95 of 4000 points):

| Preset | Tolerance | Max Shapes | Triangles | Miss p95 | Air p95 | Air max |
|---|---:|---:|---:|---:|---:|---:|
| Static | 1.5% | 32 | 389 | 0.69 | 1.02 | 1.75 |
| Static Rough | 3% | 12 | 161 | 1.46 | 2.00 | 3.23 |
| Dynamic | 2% | 8 | 172 | 1.64 | 2.22 | 4.00 |
| Dynamic Light | 3% | 4 | 95 | 2.50 | 3.42 | 6.37 |
| Convex Decomposition before it, 8 hulls | | | 258 | 5.00 | 5.17 | 7.46 |

The table of each model is in the history: `git show fa3b76c4:Documentation~/COLLISION_SHAPES.md`.

What it left is in use: `Absorb`, `Join`, `Box`, `Hull` and `Sheet` of `CollisionShapes` are the joins, boxes and hulls
of the proxy, the compound and the single shape. `Build` itself is called only by its tests and the bench, to compare
with.

## Turned down: using the quads of a Keep Quads import

A model imported with Keep Quads is read as its triangles, and its colliders are those of the same model imported without it
(`KeepQuadsTabsTests`). Using the quads for more was measured outside Unity on 2026-12-24, on 12 quad models, with what every
surface here goes through, `CollisionSimplifier`:

| Tried | Result |
|---|---|
| Whole edge loops out before the reduction (as LOD Gen does), Max Error 0.5, 1 and 2% | 0 to 12% fewer triangles, the distance to the model grown by about the same share; heavier on some |
| The same at a limit of 256 triangles | the same fit |
| A quad's diagonal never a shape edge | 0 to 3% fewer triangles |
| Convex shapes | nothing to use: a hull stands on the points, whichever way the faces are cut |

A collider keeps no seams and no normals, so the simplifier already takes the rings out where the error allows it. A
MeshCollider works on triangles, so quads in the collision mesh would save nothing either.

## Measuring again

```
Tools~/CollisionBench/run.sh test
Tools~/CollisionBench/run.sh fbx   <folder with .fbx> <models dir>
Tools~/CollisionBench/run.sh bench <models dir> <out dir> proxy,auto,apart,compound,wrap,hull,primitive,budget
python3 Tools~/CollisionBench/render.py <out dir> <model,model> source,hand,proxy <picture.png>
```

The methods, their settings and the columns are in [the bench's README](../../../Tools~/CollisionBench/README.md). The
models are not in the repository: a comparison needs both runs on the same folder of models.
