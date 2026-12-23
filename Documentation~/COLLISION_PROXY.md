# Collision proxy

How a collider is made from a model without cutting the model: what engines and packages do,
what `CollisionProxy.Build` does, and what it measures on real models. The numbers come from
`Tools~/CollisionBench` and can be measured again at any time.

## How colliders are made elsewhere

The collision shapes generator before this one (`COLLISION_SHAPES.md`) cut every part of a
model into slabs until a box or a hull followed each piece. That is the same family as V-HACD
and CoACD, an automatic decomposition, and it was turned down for that reason. What engines
and packages do instead:

- **Two colliders, not one.** Unreal keeps a *simple* collision (boxes, spheres, capsules,
  convex hulls) and a *complex* one (the triangle mesh) per model
  ([Simple versus Complex Collision](https://dev.epicgames.com/documentation/en-us/unreal-engine/simple-versus-complex-collision-in-unreal-engine)).
  Unity has the same split: a non-convex MeshCollider only for what does not move (never on a
  non-kinematic Rigidbody), a convex one limited to 255 triangles, primitives and compounds of
  as few primitives as possible for what moves
  ([Mesh collider](https://docs.unity.com/en-us/engine/6000.6/manual/physics-section/physics-overview/collision-section/collider-shapes/mesh-colliders/class-mesh-collider),
  [collider types](https://docs.unity.com/en-us/engine/6000.6/manual/physics-section/physics-overview/physics-optimization/cpu/collider-types)).
  PhysX limits a convex mesh to 255 vertices and faces
  ([Geometry](https://nvidia-omniverse.github.io/PhysX/physx/5.6.0/docs/Geometry.html)).
- **What does not move gets one simplified mesh.** Unreal's *LOD for Collision* takes any LOD
  as the collision mesh, and a Nanite mesh's fallback, simplified by a share of the triangles
  or by a relative error, is what complex collision uses
  ([Nanite](https://dev.epicgames.com/documentation/en-us/unreal-engine/nanite-technical-details)).
  Unity's Asset Transformer (Pixyz) *Proxy Mesh* builds a closed mesh without insides by
  marching cubes over dilated voxels, "for mesh colliders and shadow meshes"
  ([Proxy Mesh](https://docs.unity.com/en-us/asset-transformer-sdk/2026.4/manual/functions/proxyfrommeshes.md));
  Simplygon's remeshing makes a new two-manifold mesh with its holes filled
  ([Remeshing](https://documentation.simplygon.com/SimplygonSDK_10.1.400.0/concepts/remeshing.html)).
- **What moves gets a primitive, a k-DOP or a few hulls.** Unreal's Static Mesh Editor offers
  box, sphere, capsule, 10/18/26-DOP and Auto Convex
  ([Setting Up Collisions](https://dev.epicgames.com/documentation/en-us/unreal-engine/setting-up-collisions-with-static-meshes-in-unreal-engine));
  its Mesh to Collision tool adds oriented boxes, swept hulls and the primitive of least volume
  ([ECollisionGeometryType](https://dev.epicgames.com/documentation/en-us/unreal-engine/API/Plugins/MeshModelingToolsExp/ECollisionGeometryType)).
- **Automatic decomposition is not trusted by its own authors.** Epic's FBX pipeline page:
  "Breaking up a non-convex mesh into convex primitives is a complex operation, and can give
  unpredictable results", with the advice to build `UCX_` hulls by hand
  ([FBX Static Mesh Pipeline](https://dev.epicgames.com/documentation/en-us/unreal-engine/fbx-static-mesh-pipeline-in-unreal-engine)).
  Houdini's export has the same three kinds: the mesh itself or a LOD, primitives, convex
  ([Houdini Engine, collisions](https://www.sidefx.com/docs/houdini/unreal/meshes/collisions.html)).

No public description of a studio's own pipeline was found; this rests on the engines' and
the packages' documentation.

## What a proxy is

A hand-made collider of a prop is one mesh, a simple closed shape per part of the model:
a box for a plank, a prism for a wheel, a tube of three sides for a handrail, a coarse shell
for a body, nothing for a bolt. `CollisionProxy.Build` makes that, by these rules:

- **Nothing is cut.** A separate element of the model (a piece of its surface joined through
  shared corners) stays whole from start to end.
- **An element a convex shape follows becomes that shape**: a box along the model's axes, a
  box along the element's own faces, else a hull of at most 16 corners. "Follows" is the one
  measure of `CollisionAir`: no point of the shape farther from the model than the tolerance.
- **Neighbours one shape follows are joined** (two planks side by side, a stack of boxes), the
  pair with the least air first.
- **An element inside another's shape is left out**, and so is one smaller than *Skip Pieces
  (% of part)*, unless every part is that small.
- **An element no convex shape follows stays a surface** (an L-shaped block, a bent leg, a
  shell) and is simplified by meshoptimizer on positions alone, with no regard for the render
  mesh's hard edges or UV seams: as few triangles as the tolerance allows.
- **A tube stays a tube.** An element thinner than the tolerance would fold flat within it, a
  ribbon where a handrail was. It is simplified to the tolerance with the edges along it kept
  as edges (a corner moves only along its edge, so the tube loses turns along its length), and
  then only within half its thickness, which leaves its section a few sides.
- **No part goes missing.** The simplifier's own error does not count a part it collapsed to
  nothing, so each surface is measured against its result; where some of it is farther than
  twice the tolerance, it is simplified again at half the error, and kept as it is in the end.
- **The tolerance decides, the triangles are reported.** *Max Triangles* is optional: over it
  the tolerance is raised by half, twice at most, and the result says how far it went and
  whether the limit was met.

Defaults: tolerance 2% of the model's size, no triangle limit, parts under 4% ignored, 16
corners per hull.

## Measured

23 models of a game, 15 of them with a collider made by hand. Distances as a percentage of the
model's size, mean over the models; *miss* is from the model to the collider (what it does not
cover), *air* from the collider to the model (where it stands in the air).

| collider | models | triangles | miss p95 | miss max | air p95 | air max |
|---|---:|---:|---:|---:|---:|---:|
| made by hand | 15 | 356 | 0.89 | 2.01 | 1.04 | 2.98 |
| **proxy**, tolerance 2% (default) | 23 | 330 | 0.71 | 1.69 | 0.84 | 1.78 |
| **proxy**, tolerance 1.5% | 23 | 430 | 0.50 | 1.32 | 0.57 | 1.37 |
| collision shapes (cuts) | 23 | 389 | 0.69 | 2.00 | 1.02 | 1.75 |
| Simplified (render edges kept) | 23 | 1170 | 0.13 | 0.42 | 0.17 | 0.88 |
| Convex Decomposition (V-HACD / CoACD) | 23 | 258 | 5.00 | 7.09 | 5.17 | 7.46 |

The proxy has the triangles of the hand-made colliders and stands closer to the model than
they do, on both measures. All 23 models take 22 s (the collision shapes 89 s, the convex
decomposition 438 s).

Per model, at the defaults:

| model | source tris | elements | hand tris | hand miss p95 / air p95 | proxy tris | boxes / hulls / surfaces | left out | miss p95 | air p95 | air max | s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| BabyCarriage | 4422 | 76 | 322 | 3.35 / 3.92 | 741 | 6 / 11 / 9 | 36 | 1.16 | 1.17 | 3.77 | 0.9 |
| Bench_Metal_A | 3888 | 56 | – | – | 872 | 12 / 0 / 28 | 16 | 0.59 | 0.53 | 1.86 | 0.4 |
| Carousel | 5930 | 102 | 142 | 1.35 / 0.42 | 706 | 7 / 2 / 9 | 72 | 0.70 | 0.71 | 1.48 | 1.1 |
| CourtyardBench_A | 120 | 7 | 60 | 0.63 / 0.82 | 60 | 5 / 0 / 0 | 0 | 0.61 | 0.85 | 1.44 | 0.2 |
| Dumpster | 2437 | 68 | 462 | 1.63 / 1.83 | 558 | 24 / 11 / 3 | 8 | 1.15 | 1.24 | 1.97 | 0.3 |
| Fence | 236 | 18 | – | – | 216 | 10 / 0 / 3 | 4 | 0.00 | 0.00 | 0.85 | 0.0 |
| Fence_Green | 240 | 18 | – | – | 216 | 10 / 0 / 3 | 4 | 0.00 | 0.00 | 0.26 | 0.0 |
| Generic_Chair_Office_A_01 | 684 | 10 | 104 | 1.62 / 1.82 | 231 | 6 / 1 / 3 | 0 | 1.58 | 1.38 | 2.50 | 0.0 |
| GunShelf_01_Short | 868 | 40 | 400 | 1.02 / 1.20 | 634 | 10 / 0 / 9 | 2 | 1.12 | 1.20 | 1.89 | 1.2 |
| Ladder_Handrails | 206 | 6 | – | – | 72 | 6 / 0 / 0 | 0 | 0.17 | 0.24 | 0.49 | 0.5 |
| Lamp_A | 939 | 14 | 98 | 0.30 / 0.24 | 196 | 4 / 2 / 2 | 1 | 0.48 | 0.84 | 2.10 | 0.3 |
| LongPCTable | 1544 | 33 | 420 | 0.04 / 0.59 | 334 | 12 / 2 / 3 | 12 | 0.61 | 0.96 | 1.72 | 0.4 |
| OfficeBookcase | 216 | 20 | 154 | 0.59 / 1.01 | 209 | 11 / 2 / 3 | 0 | 0.62 | 0.56 | 1.70 | 0.2 |
| Park_Bench_A | 9110 | 25 | 248 | 1.00 / 1.82 | 638 | 4 / 2 / 8 | 1 | 1.53 | 1.54 | 2.05 | 1.1 |
| Park_Gates | 13789 | 99 | 752 | 0.21 / 0.37 | 543 | 22 / 3 / 7 | 30 | 1.34 | 0.99 | 2.32 | 8.3 |
| ParkingBarrierSystem | 1166 | 13 | 84 | 0.81 / 0.92 | 92 | 3 / 2 / 0 | 7 | 0.27 | 1.05 | 4.19 | 0.3 |
| RoofFence.001 | 2130 | 38 | – | – | 156 | 13 / 0 / 0 | 2 | 0.12 | 0.58 | 0.65 | 4.3 |
| Roof_Pipe_A | 152 | 6 | – | – | 110 | 4 / 0 / 2 | 0 | 0.44 | 0.42 | 1.11 | 0.0 |
| SM_Staircase_Middle | 486 | 10 | 335 | 0.21 / 0.21 | 212 | 5 / 0 / 5 | 0 | 1.08 | 1.08 | 1.08 | 0.1 |
| SportFence_Fence_A_Short | 666 | 24 | – | – | 120 | 10 / 0 / 0 | 0 | 0.28 | 1.61 | 1.95 | 1.3 |
| Staircase_Railings_Middle | 276 | 15 | 160 | 0.32 / 0.27 | 146 | 8 / 0 / 2 | 4 | 0.24 | 0.32 | 0.77 | 0.2 |
| Storage_Pallete_Truck | 4237 | 38 | 1594 | 0.19 / 0.20 | 352 | 8 / 1 / 2 | 14 | 0.97 | 1.11 | 2.05 | 0.5 |
| brick_wall_vertical | 1176 | 1 | – | – | 175 | 0 / 0 / 1 | 0 | 1.25 | 1.01 | 2.82 | 0.0 |

*Left out* counts the elements inside another's shape and the ones under the size limit.

## Where it is weak

- **Models of tubes cost triangles.** A carousel of bent handrails is 706 triangles where the
  artist's is 142: the artist drew each rail as three long sides, the simplifier keeps four or
  five sides and more turns. A tube made as a swept section would close the gap.
- **A triangle limit is met only by a coarser tolerance**, for every part alike. Sharing a
  limit between the parts (the cheapest coarsening first: a surface to its hull, a hull to its
  box, a small part to nothing) is not done yet.
- **One element is the unit.** A model modelled as one welded shell is one surface: nothing in
  it becomes a box, and nothing of it is left out. A model of rubble (the brick wall) comes
  out as a coarse shell, which is right for it but owes nothing to the rules above.
- **Open, intersecting or doubled geometry** is taken as it is, holes a flat cap closes aside.
  A voxel shell (the Wrap planned below) is the answer for such a model.
- The surfaces need the native plugin (meshoptimizer); the boxes and hulls do not.
- Nothing here was run inside Unity: the numbers are the bench's.

## In the Collision tab

**Parts** is the tab's first mode and its default: the model as a tree of its parts (the plan
below), each part made by the method of its row. A proxy, a wrap and a LOD are kept as one mesh
(`_COL`, a non-convex MeshCollider), one shape as a hull (`_COL_Hull0`, a convex one). The
report says per part what was made: a proxy's boxes, hulls and surfaces, the fit beside the
tolerance, the small and hidden parts left out, a tolerance raised for Max Triangles; one
shape's kind and how far it stands; a wrap's pieces and cells; why Auto chose the method; or
why a part was not built.

The presets are kinds of object. Each sets whether the model moves (Body) and the model's row:
a method and the settings that method reads; the rows below keep what they set. Measured on
the same 23 models, every one made whole by the preset's method (mean per model; the three
that stand still against the model's surface, the two that move as bodies):

| preset | body | method | settings | triangles | miss p95 | miss max | air p95 | air max |
|---|---|---|---|---:|---:|---:|---:|---:|
| Static Prop | Static | Proxy | 2%, pieces under 4% left out | 330 | 0.71 | 1.73 | 0.84 | 1.80 |
| Architecture | Static | Proxy | 1%, pieces under 1% left out | 540 | 0.40 | 0.96 | 0.42 | 1.19 |
| Rubble | Static | Wrap | 64 cells, 2% | 365 | 1.33 | 2.77 | 1.30 | 2.41 |
| Dynamic Prop | Dynamic | Compound | 8 shapes a part, 2% | 126 | 1.95 | 3.75 | 3.87 | 6.54 |
| Dynamic Simple | Dynamic | Hull | 16 corners, 2% | 42 | 5.28 | 8.01 | 8.64 | 11.17 |
| hand-made (15 models) | | | | 356 | 0.89 | 2.01 | 1.04 | 2.98 |

- **Static Prop** is the proxy at its defaults: the triangles of a hand-made collider, closer
  to the model.
- **Architecture** is for what the player walks on and along. It keeps what a prop may lose: a
  step, a sill, a handrail are under 4% of a wall's size. The models measured are props, so the
  row says what a finer proxy costs (1.6 times the triangles), not how it does on a building.
  On geometry with no flat parts it has nothing to gain: a wall of loose bricks comes back as
  its source mesh (1,176 triangles) where Static Prop makes 175 and Rubble 316.
- **Rubble** is the wrap: for a heap, a ruin, a rock, parts that cross, faces left open. On
  props of clean parts it is worse than the proxy on both measures; on a staircase it rounds
  the steps. It needs the Remesh library; without it the row says so and nothing is built.
- **Dynamic Prop** is the compound of the section below, **Dynamic Simple** one hull a part:
  the pallet truck is five shapes by the first and a wedge by the second.
- **Surface** is the tab's *One Surface* way (the Simplified mode in the code) at its defaults, not
  a plan of parts.

A preset is found again from the plan: the marked one is the one whose body, method and that
method's settings the model's row has; a setting the method does not read is no difference. A
model's row that sets nothing is **Automatic**, the tab's first kind of object and what it starts
with.

## One convex shape

What moves takes a convex collider or a primitive (the survey above), and the first answer of
every engine is one shape around the whole object: Unreal's box, sphere, capsule and K-DOP
buttons and its single hull, Unity's Convex switch. `CollisionConvex.Build` makes that shape
of a model or of a part of one, and nothing else: no cut, no decomposition.

- **Hull**: the convex hull on as few corners as keep the others within half the tolerance, 16
  at most; a box in its place where a box stands no farther than the tolerance from the model.
- **Box, Capsule, Sphere** by name: the box along the node's axes, the capsule of least volume
  along one of them (around the smallest circle that holds the points seen along the axis), the
  smallest sphere around the points. A frame turned against the node's (the model's flat faces,
  the hull's) is taken only where the shape along it is under half the volume: a plank turned
  in its node gets its own box, a pallet truck no tilted one.
- **Primitive**: the one of the three that stands closest to the model on average over its
  surface (`CollisionAir.Mean`; the largest distance, at one corner of each, tells them apart
  badly). The box stays unless a round shape stands within three quarters of its air: a ball is
  a sphere, a pipe or a rod a capsule, a chair and a pram a box.

Every shape holds every point of the model, and the result says how far it stands from it at
most. On the 23 models, a shape per mesh of the model (mean per model):

| collider | triangles | miss p95 | miss max | air p95 | air max |
|---|---:|---:|---:|---:|---:|
| **hull** (16 corners) | 42 | 5.34 | 8.03 | 8.64 | 11.16 |
| **primitive** | 25 | 6.82 | 9.20 | 12.94 | 15.64 |
| Convex Decomposition, 8 hulls (V-HACD / CoACD) | 258 | 5.00 | 7.09 | 5.17 | 7.46 |

One shape stands far from a model that is not convex, as it must: a chair's hull closes the
space under the seat. That is the price of one cheap collider, and the answer to it is a shape
per part of the model (the tree of parts below), not a cut through the parts. On these models
every primitive came out a box: none of them is a ball or a rod.

A sphere and a capsule are also given as a mesh (12 sides, 62 and 74 points) that stands
around the shape, its faces on it and its corners a few hundredths of the radius out, so that
the mesh holds every point of the model as the shape does and travels as `_COL_Hull{N}` like
any hull; which primitive is closest is measured on the shapes themselves. Prepare's
Colliders step reads such a mesh back (`CollisionHullShape.TrySphere`, `TryAxisCapsule`) and
makes a SphereCollider or a CapsuleCollider of it, with the radius of the shape inside the
mesh, as it makes a BoxCollider of a box; a capsule turned against its node's axes stays a
convex MeshCollider.

## Wrap

Where the model's own parts are not worth keeping (rubble, a ruin, an organic shape, a kitbash
of parts that pass through each other, faces doubled or left open) the packages remesh (the
survey above): Pixyz's Proxy Mesh fills the model into voxels and takes the surface of the
filled volume, Simplygon's remesher makes a new closed mesh. `CollisionWrap.Build` is that: the model
filled into a grid as a solid, the surface of the solid fitted back to the model
(`RemeshNative.Voxelize`, the remesh the Remesh & Bake tab runs), its separate pieces smaller
than the detail left out, each of the rest simplified on positions alone, and the result
measured: every corner and face of the shell within twice the tolerance of it and its volume
still in it, or the piece is simplified again at a smaller error (the simplifier's own error is
no bound: a thin part of the shell folds or goes within it).

What comes out has no open edge, is one skin over parts that cross, and has nothing inside it:
a hollow part is filled, an opening narrower than a cell is shut. What it costs is the cell: a
part thinner than a cell is thickened to one or lost, a thin one may fold into a sheet of two
sides when it is simplified (asking for a shell with no such fold cost six times the triangles
on the reference models, so it is not asked), and a flat face comes back with the triangles of
a remesh, not the model's own. A box comes out as its 12 triangles, an L-shaped
prism as 24.

On the 23 models at the tolerance of 2%, by the cells along the longest side (mean per model):

| collider | triangles | miss p95 | miss max | air p95 | air max | time |
|---|---:|---:|---:|---:|---:|---:|
| wrap, 32 cells | 272 | 2.28 | 3.91 | 2.34 | 3.92 | 4 s |
| **wrap, 64 cells** (default) | 365 | 1.31 | 2.79 | 1.30 | 2.40 | 22 s |
| wrap, 96 cells | 536 | 0.99 | 2.27 | 0.93 | 2.07 | 59 s |
| wrap, 128 cells | 635 | 0.94 | 2.32 | 0.82 | 2.28 | 151 s |
| proxy (2%) | 330 | 0.71 | 1.70 | 0.84 | 1.82 | 22 s |
| hand-made (15 models) | 356 | 0.89 | 2.01 | 1.04 | 2.98 | |

These models are props made of clean parts, and on them the proxy is the better collider on
nearly every one: closer to the model on fewer triangles, with the model's own flat faces. The
wrap follows a chair (168 triangles, the artist's 104, the proxy's 231), a dumpster and a pallet
truck well; a fence of thin bars comes out thickened and wavy (miss max 6%), a carousel's
tubes as a tangle. So the proxy stays the default for what stands still, and the wrap is the
method for what the proxy cannot read: geometry with no clean parts.

## A plan over the model's parts

One method for a whole model is rarely right: a cart is a body a proxy follows, four wheels a
capsule each follows, bolts that need nothing and a handle that is a tube. `CollisionPlan` is
the model's collision as a table over its hierarchy: a row per node (the model, its groups,
its meshes), named by the node's path below the root, and on a row only what it wants
different.

- **A row sets, the rest it takes from above.** Method, tolerance, detail, corners of a hull,
  cells of a wrap, shapes of a compound, which primitive, which LOD: each is either set on the row or taken from the
  nearest row above that sets it, and the model's row takes the generators' defaults. What a
  row sets itself is known (`Resolved.own`), so the tab can mark it and give it back
  (`Reset`). The plan stores only the rows that set something.
- **Methods.** Auto, Proxy, Wrap, Compound, Hull, Primitive, a LOD of the part as it is, the
  collision mesh made by hand kept, None, and Join.
- **Auto** decides from what the part is, in this order: a part with a collision mesh made by
  hand keeps it; a part smaller than the detail (4% of the model) gets none; a part its convex
  hull follows within the tolerance is that hull; of the rest, a model that stands still gets
  a proxy and one that moves a compound, a few convex shapes of its own elements. The decision
  carries its reason in words.
- **Static or Dynamic** (*The Object*: Stands Still or Moves) is set once for the model. On a model that moves a mesh method (Proxy,
  Wrap, a LOD) named on a row is not replaced behind the user's back: the row is marked with
  why it cannot be made (PhysX does not collide a non-convex mesh on a body that moves), as is
  a LOD the part does not have or a hand-made mesh that is not there. Compound, Hull and
  Primitive are what a body that moves collides with.
- **Join** gives a part's geometry to the nearest row above that is not joined: a bolt into
  its wheel, the wheels into their group, a group into the model. A group set to Join takes
  everything below it along, and a row below it that names a method is a part of its own
  again. `Parts` lists the colliders the plan comes to: each with the row whose settings make
  it and the meshes that go into it.

The plan is pure data: nothing in it reads a mesh. The facts Auto needs are handed in by the
tab: a hand-made mesh (a collision object under the model that no saved generation of the tab
made, named after the part, or after no part at all: then it is the whole model's), the part's
LOD levels and its share of the model's size are read from the hierarchy before a mesh is
read, so a part Auto leaves alone costs nothing; how far the part's hull stands from it is
measured on the job's worker, and where the hull is the answer it is the collider.

Auto on the 23 models, each source mesh a part and no hand-made mesh counted (bench method
`auto`): 329 triangles a model against the proxy's 330, miss p95 0.71, air p95 0.83. On props
like these Auto is the proxy: one part in one model is a hull instead. It differs where a
model has convex parts of its own (crates, slabs, posts) and where the artist's mesh is there.
With the models set to Dynamic (`TARGET=dynamic`) Auto is the compound of the section below:
125 triangles, miss p95 1.95, air p95 3.87.

### The tab's tree

- A row per node of the model that holds a mesh of the source LOD or has one below it, the
  model's own row first; drawn as the Hierarchy draws a tree, with the Scene view's eye.
- After a name: the method the row comes to, how many meshes are joined into it, and after
  Generate what it made. A name in bold sets something itself.
- The picked row's method and the settings that method reads stand under the tree. A setting
  is shown at what the row comes to; changing it makes it the row's own, and one button gives
  everything the row sets back to the row above.
- A joined part's geometry is put into the frame of its first mesh's node, and its collider is
  kept on that mesh; the saved collision of the other meshes joined into it, and of a part
  with no collider, is removed with the same save.
- The plan is saved in the model's sidecar with the collision it made. From the moment it is
  changed it is also kept in a file per model under `Library/MeshLab/CollisionPlans`, so it is there
  after the window or Unity was closed, in a project without sidecars too; a sidecar that got
  another plan since (from a colleague) is the later word. A change of the plan is a step of
  Unity's Undo.
- A row's colliders keep their colour while it is picked and the others fade; an object selected
  in the scene picks its row.
- A result that made no mesh is saved too: with every part None the save takes the collision
  saved for the model out of the sidecar and its nodes out of the FBX.
- The Scene view and the tab's 3D view draw the result piece by piece, each collider's edges
  in the colour of the method that made it (`CollisionPalette`: proxy, wrap, LOD, compound,
  hull, primitive), and the result has the key to the colours of the methods it holds. A mesh
  that keeps several colliders together (a part and its elements) shows each in its own.

### The mesh made by hand, once a method is named

Auto keeps the artist's collision mesh. A row that names a method makes a collider in its
place, and two colliders for one part are one too many, so the save takes the hand-made one
out of the FBX it writes (Overwrite FBX: the model's file; Export New FBX: the new file, the
source keeps it). Before Generate the tab says which meshes the save would replace, with a button
that keeps them. One Surface and Cut into Convex Pieces follow the same rule: what they make takes
the place of the hand-made mesh, unless the user keeps it, when nothing is made for its meshes. The
rule is about what the mesh is the collision of:

- A mesh named after a part and standing beside it is that part's. It leaves once that part
  has a collider made (its own, or the one of the part it is joined into).
- A mesh named after no part is the whole model's, and one that stands beside no part of its
  name is every such part's. It leaves only when a collider was made for every one of them: while
  one part keeps it (Keep Existing, or Auto) or was not built, it stays beside what was made, and
  the result names that part.
- None, named on a part or above it, says the part has no collision: the artist's mesh leaves too.
  Auto's own None, for a part too small, is no word on it, and the mesh stays.
- A mesh left out of the generation (not included in Setup) is a part of the model all the
  same: its own hand-made mesh is not touched, and the whole model's stays while it is out.
- The mesh leaves with what stands under it (its hulls). One that holds a node that is no
  collision node, or a collision node of another name (another part's, standing under it),
  stays, and the result names the node.

The result lists each such mesh with what the save does with it, and the save's log names what
it removed. A collider that uses the removed mesh (a MeshCollider on a prefab) is left without
one until the colliders are made again, as Prepare does from the collision nodes of the file.

Mesh Lab's own collision is told from one made by hand by the sidecar's entries and, with no
sidecar beside the model, by the name a save gives its nodes (the mesh's name, `_Instance` and 16
characters): it is made again, not kept.

Not there yet: a row's path is the node's below the LODGroup's root, so a plan made on a model
nested in another prefab is that nesting's.

### A mesh's elements

Most props are one mesh: FBX root, `mesh_LOD0`, `mesh_LOD1`. Its parts are then its
**elements**, the pieces of its surface that touch nowhere (a bench's planks and its two
sides, a truck's forks and its handle), as a modelling package shows them.
`CollisionElements.Find` joins the vertices by exact position first, so a UV seam or a hard
edge splits nothing, and numbers the elements in the order of their first triangle; the plan
names an element by that number under its mesh's row (`Bench[0]#3`), which holds for as long
as the mesh's triangles are in the same order.

- An element goes into its mesh's part, unless its own row names a method: then it is a part
  of its own, made by that method with its own settings (None: it gets no collider and is left
  out of its mesh's).
- **Elements** on a row (Together / Each on Its Own, taken from the row above like every
  setting) takes every element of the meshes below apart: each is made by the row's method.
  Hull gives a hull per element; Auto gives a small element none, an element a convex shape
  follows that shape, another a proxy (or its hull on a body that moves). An element's row can
  put it back with its mesh. A hull for every element is many shapes on a prop of many pieces
  (23 a model on the reference set): the method that keeps their number down is Compound,
  below.
- The colliders made of one source mesh, of the mesh itself and of the elements taken out of
  it, are kept together as that mesh's collision: as hulls when every one is convex, else as
  one mesh that is not, which a model that stands still collides with as well (the result
  says so on each convex shape that went into it). A model that moves has convex shapes only.
- A mesh kept as its hand-made collision mesh, or made of another LOD level, is not taken
  apart: the hand-made mesh is the whole mesh's, and another level's elements are not these.
  An element of faces without area is no part.
- The tree lists a mesh's elements under its row once they were found: **Find Pieces** on
  the mesh's row (a job: the mesh read on the main thread, its elements found on the worker),
  or a generation that took them apart. The picked element's box is drawn on the model.

Measured on the 23 models, every mesh's elements apart under Auto (`run.sh bench … apart`):

| | triangles | miss p95 | miss max | air p95 | air max |
|---|---|---|---|---|---|
| hand-made (15 models) | 356 | 0.88 | 2.08 | 1.04 | 3.00 |
| Auto, a mesh one part (Static) | 329 | 0.70 | 1.71 | 0.83 | 1.78 |
| Auto, elements apart (Static) | 627 | 0.45 | 1.31 | 0.50 | 1.44 |
| one hull per mesh (Dynamic) | 42 | 5.32 | 8.02 | 8.67 | 11.13 |
| Auto, elements apart (Dynamic: a hull per element) | 413 | 1.41 | 3.10 | 3.48 | 6.24 |

On a model that stands still, taking the elements apart follows the model closer for twice the
triangles: each element is fitted by itself, where a proxy of the whole mesh joins neighbours
and leaves out what is small against the whole. On a model that moves it is the difference
between a box around a bench and the bench: a hull per plank and per side. An element that is
itself not convex (a table top in one piece with its legs) still gets one hull: nothing is cut.

### A compound for what moves

A body that moves collides with convex shapes only, and each one costs: a hull per element is
23 shapes a model on the reference set (60 on the worst), where an artist gives a prop that
moves a handful. `CollisionCompound.Build` makes a part a few convex shapes of its own
elements, none of them cut:

1. Each element (`CollisionElements`, the same ones the tree lists) starts as its convex hull.
2. An element inside another's hull is left to it: a bolt in a plate.
3. Neighbours one shape follows within the tolerance are joined: the planks of a seat.
4. An element smaller than the detail is left out, unless every one is.
5. While there are more shapes than **Max Shapes** (8), the two that one shape follows closest
   are joined, the distance allowed growing by half each round; the result says how far it
   went (`joinedAt`).
6. Each shape is a box where a box follows it within the tolerance, else a hull on at most
   Corners per Hull (16); a corner nearer than half the tolerance to a hull on fewer is left
   to it.

The joins, the boxes and the hulls are `CollisionShapes`' (the generator before the proxy, of
which only the cutting was turned down); the measure is `CollisionAir`. The shapes are kept as
the hulls of the part's source mesh, and Prepare's Collider step makes a BoxCollider of each
that is a box along its node's axes and a convex MeshCollider of the rest. Max Shapes is per
part: a model of several meshes has that many for each, unless they are joined into one row.

Measured on the 23 models as bodies that move (`TARGET=dynamic run.sh bench … hull,compound,apart`,
`MAX_SHAPES` for the limit), shapes counted per model:

| | shapes (median, most) | triangles | miss p95 | miss max | air p95 | air max |
|---|---|---|---|---|---|---|
| one hull per mesh | 1 | 42 | 5.33 | 7.99 | 8.63 | 11.16 |
| compound, Max Shapes 4 | 4, 17 | 93 | 2.58 | 4.59 | 4.37 | 7.13 |
| compound, Max Shapes 8 (default) | 8, 28 | 126 | 1.94 | 3.77 | 3.86 | 6.58 |
| compound, Max Shapes 16 | 9, 28 | 144 | 1.80 | 3.45 | 3.77 | 6.29 |
| a hull per element | 20, 60 | 413 | 1.41 | 3.10 | 3.48 | 6.24 |

Eight shapes halve what one hull leaves in the air on a third of the triangles a hull per
element takes; past eight little is gained, because what is left is not between elements but
inside them: a table top in one piece with its legs (LongPCTable: air p95 13%), a gate's frame,
a stair's flight are one element each, and one element is one convex shape here. Such a part
needs a collider made by hand, or to stand still. A pallet truck comes out as its body, its two
forks, the pole and the handle; a bench as its seat, its back and two sides.

### A triangle limit for the model

**Model Max Triangles** (beside Body, 0 for none) is a limit on the model's collider over all
the parts made: `CollisionBudget.Fit`. The parts are made as their rows say; where they come to
more than the limit, the ones made as a proxy give triangles, and nothing else does (a hull, a
compound, a wrap and a LOD count as they are; a collision mesh kept as made by hand is not
counted):

1. Each proxy is tried with its tolerance one step looser: four even steps up to 1.75× the
   tolerance (×1.15, ×1.32, ×1.52, ×1.75).
2. The step taken is the one that gives the most triangles for the distance it adds between
   the collider and the model (triangles saved / units of tolerance added): a small part with
   many triangles gives before a large one.
3. This goes on until the model fits or no proxy has a step left. A part loosened further than
   the limit needed in the end is taken back.

A part's row says in the result how far it was loosened ("Tolerance raised to fit the model's
limit of N triangles … 1.5× the tolerance"), and the result has a line for the model: within
the limit, with how many parts were loosened, or over it. **A limit the model cannot meet is
said, never forced**: the tolerance decides what a proxy is, and past 1.75× it stops being the
part's collider. Measured: at 2.25× (as far as a row's own Max Triangles may raise it) the loop
of a pallet truck's handle and of a pram's closes into a plate; at 1.75× both are still tubes.
What to do over the limit is the user's choice the result names: a higher limit, or a lighter
method for a part (a hull, a compound, None for what the player never reaches).

A part with several tries is read once (`CollisionProxy.Read`) but each try costs a build of
the part: a model over its limit takes up to four more builds per proxy, on the job's worker.

Measured on the 23 models, each source mesh a part by Auto (`run.sh bench … budget`), with the
limit at a share of what the model comes to without one (`MODEL_SHARE`):

| | triangles | miss p95 | miss max | air p95 | air max | models within the limit |
|---|---|---|---|---|---|---|
| no limit | 329 | 0.72 | 1.69 | 0.83 | 1.78 | |
| limit at 70% | 238 | 1.04 | 2.54 | 1.40 | 2.59 | 12 of 23 |
| limit at 50% | 231 | 1.12 | 2.50 | 1.52 | 2.70 | 6 of 23 |

So the limit takes about a quarter of the triangles where the model allows it, at one and a
half times the miss, and half of the models do not come down to 70%: tube models hardly give
(Bench_Metal_A 872 → 868, Generic_Chair_Office_A_01 231 → 229: a tube keeps its section at any
tolerance), and what is boxes and hulls already has nothing to give (Ladder_Handrails). Where
it gives, it gives in jumps: a fence of posts and rails becomes one thin box at the first step
(RoofFence.001 156 → 12, SportFence_Fence_A_Short 120 → 48), a dumpster's wheels become boxes
(558 → 299). The limit is a way to say what a model may cost and to see which models are over
it, not a way to make any model fit.

### The live preview

With **Live Preview** on (over Generate, the default), the tab makes the model's parts again a
moment after the plan stops changing (0.3 s) and draws them on the model, in the Scene view and
the 3D view, each collider in its method's colour; after each row's name stands what the row
came to, and a line over Generate says how many colliders and triangles the plan makes and what
the model's limit came to. Generate is then the step that keeps a result for the save: it reads
the meshes again and finds the parts the preview built in the same cache, so it builds none of
them twice, makes their meshes and measures their fit. It takes nothing from the preview on
trust: a part is found as built only by the geometry read now.

How it runs (`Editor/Tools/CollisionMeshTool.Preview.cs`):

- The editor's update drives it, as it drives the Simplified estimate; a pass of drawing only
  draws. Ten times a second the plan, the model's meshes on every level (each with its placement against the model, its counts, its
  bounds and how often the editor marked it changed) and its nodes (each one's name, the node
  it stands under, its mesh; walked again only after a hierarchy changed, so an object made
  elsewhere in the scene is no change of the model) are compared, as one key, with the key of
  the preview shown, of the run under way and of what the result was made of. A mesh edited in place with
  none of these changed is not seen by the preview; Generate reads it all the same.
- A run reads the meshes on the main thread for at most 4 ms a step, then builds on a worker
  (the same `BuildParts` Generate's job runs). A plan that changes meanwhile cancels the run;
  the strip at the bottom shows its progress and its Cancel, and a preview cancelled there does
  not start again before the plan changes.
- One build at a time: a run given up may still be inside a part when the next starts (the
  shell's native call does not look at the cancel), so the next waits its turn, looking at its
  own cancel meanwhile.
- A part is not built twice (`CollisionPartCache`). Its result is kept by what it was made of
  (`CollisionPartKey`): its geometry by its contents, every coordinate and index hashed (0.2 ms
  for 20,000 triangles, 2.4 ms for 200,000, 11 ms for 600,000), the row's settings, the body,
  the method and what Auto reads of the part. So a change of one row builds one part, a row set
  back builds none, two meshes with the same triangles under one row are built once, and a
  mesh edited in place is another part without the tab being told. A result no run asked for in
  the last four runs is let go. The model's triangle limit, the longest step of a generation,
  is fitted once for the same parts under the same limit.
- While the result is of the plan before (or of the model before: a mesh edited, a node
  moved), the rows and the views show the preview and the tab says what the result is of; back
  on what the result was made of, they show the result: a result made of the plan, the meshes
  and the nodes as they stand is what is shown, whatever preview is still held (one of a plan
  before, the one for this plan cancelled). Under the preview's lines the 3D view shows the
  source LOD, before the first Generate too.

What the preview does not do: it does not measure the fit (the miss and the air of each part
are measured by Generate), and it keeps nothing for the save. It stops when the tab is left and
is dropped with the model.

## In batch, through Prepare

The Prepare chain has a Collision step, between Materials and Colliders (`Editor/Prepare/CollisionStep.cs`),
off in a recipe until it is turned on. A model with no collision gets it made and written into its FBX:

- by the plan saved with the model (the tab's, in the sidecar) when it sets anything: a row, a triangle
  limit or a Dynamic body;
- else as the recipe's Kind of Object, one of the presets of the plan of parts (Static Prop, Architecture,
  Rubble, Dynamic Prop, Dynamic Simple).

A model that has collision (a node named as a collision mesh that holds a mesh, made by hand or by an
earlier save) is left as it is, so the step only fills what is missing and a second run changes nothing.

The making is the tab's own (`CollisionMeshTool.MakeForModel` in `CollisionMeshTool.Batch.cs`, which a
step reaches through `ModelCollision.Make`): an instance of the model in a preview scene, a tool over it
that no window shows, then the parts read, built and made as Generate's job runs them and the sidecars
staged and written as Overwrite FBX writes them. The parts go through the same cache as the tab's.

The meshes are read through a LODGroup, on the instance only: a model with none through one of all its
meshes; a model with one through its own, a mesh the group leaves out (drawn at every level) read with
its first level. A model with several LOD groups, or with a left-out mesh that is not under its group's
node, is refused with the reason and nothing is written: a collider of a part of the model only would
stand as "the model has collision" from then on.

- Apply from the Prepare tab, Tools ▸ Mesh Lab ▸ Prepare ▸ Apply and a recipe's Run on First Import: a job
  (`PrepareJob`), a model after another. The meshes are read a mesh a step, the parts are built and the FBX
  is read on workers, and only the write with its import is one step. From the menu and on import the
  progress and Cancel stand in the editor's Background Tasks and in the Mesh Lab window's strip, and each
  model's result goes to the log.
- A batch run (`PrepareBatch`): the same in the call.
- One call in the editor itself (`PrepareRunner.Apply` from code): nothing is made, the step says where to
  run it. The making takes seconds and would hold the editor.

Without the sidecar (Sidecar UV2 Mode off) the plan the step used is not kept with the model.

## Measuring again

```
Tools~/CollisionBench/run.sh test
Tools~/CollisionBench/run.sh bench <models dir> <out dir> proxy,auto,apart,compound,wrap,hull,primitive
python3 Tools~/CollisionBench/render.py <out dir> <model,model> source,hand,proxy <picture.png>
```

`TOLERANCE`, `MAX_TRIANGLES` and `MIN_DETAIL` in the environment set the proxy's settings for
a run, `RESOLUTION` the wrap's cells. See `Tools~/CollisionBench/README.md`.
