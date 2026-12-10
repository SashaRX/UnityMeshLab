# Collision bench

The Collision tab's generator on real models, outside Unity: the package's own code, built by
`Tools~/compile_check.py`, run on OBJ files, and every collider measured against its model.
A change to the generator is judged by these numbers before anyone opens the editor.

```
Tools~/CollisionBench/run.sh test                                   # the collision tests (NUnitLite)
Tools~/CollisionBench/run.sh fbx   <dir with .fbx> <models dir>     # FBX → OBJ (needs assimp)
Tools~/CollisionBench/run.sh bench <models dir> <out dir> [methods] [name filter]
```

Methods: `proxy` (the default: the model's parts whole, `CollisionProxy.Build`; settings from the
environment: `TOLERANCE`, `MAX_TRIANGLES`, `MIN_DETAIL`), `hull` and `primitive` (one convex shape
per mesh, `CollisionConvex.Build`: its hull, or the closest of box, capsule and sphere;
`TOLERANCE`, `MAX_VERTICES`), `wrap` (a voxel shell around the model and its simplification,
`CollisionWrap.Build`: `RESOLUTION`, `TOLERANCE`, `MIN_DETAIL`), `auto` (the plan's Auto rule on
each source mesh as a part of its own, `CollisionPlan.Decide`: none under the detail, its hull
where one follows it, else a proxy, or a compound with `TARGET=dynamic`; `TOLERANCE`, `MIN_DETAIL`, `MAX_SHAPES`;
the line of a model says what each part came to), `apart` (the same rule on each element of
each mesh, `CollisionElements.Find`: the plan's Elements ▸ Each on Its Own; with
`TARGET=dynamic` a hull per element), `budget` (Auto on each source mesh, or with `APART=1` on
each element, then the model's triangle limit over those parts, `CollisionBudget.Fit`:
`MODEL_TRIANGLES`, or `MODEL_SHARE` of what the model comes to without a limit; `MODEL_LOOSEN`
for how far a part's tolerance may go; the line of a model says the limit, the triangles before
and after, the parts loosened and `OVER` when it is not met), `compound` (a mesh as a few convex shapes of its whole
elements, `CollisionCompound.Build`: `TOLERANCE`, `MAX_SHAPES`, `MIN_DETAIL`, `MAX_VERTICES`), `shapes` (the collision shapes
pipeline, `CollisionShapes.Build`: `TOLERANCE`, `MAX_SHAPES`, `MIN_DETAIL`), `simplified`
(`CollisionSimplifier.Simplify`: `TRIANGLES`, `MAX_ERROR`, `FEATURE_ANGLE`) and `convex` (the
convex decomposition, through `CollisionMeshBuilder`). Several are given comma separated. With `PARTS_PARALLEL=1` a model's source meshes are built side by side, as the tab builds its parts (not `budget`); the time of a line is then the model's on the cores.

A model is one OBJ; its groups (`g`, or objects `o`) are its meshes. A group named as a
collision mesh (`_COL`, `_Collider`, `_Collision`, read by `MeshNaming`) is the hand-made
collider: it is left out of the source and measured as the method `hand`. LOD levels above 0
are left out too; a mesh without a LOD suffix is always part of the source.

## What comes out

Per model in the out dir: `<model>.source.obj`, `<model>.hand.obj` when the model has one,
`<model>.<method>.obj` (a group per shape), `models.txt` (the models of the last run, the ones
`metrics.py` measures) and `metrics.json`. A run first removes what an
earlier run left of each model it takes, the results of methods it does not run too. The table `metrics.py` prints:

| column | meaning |
|---|---|
| tris, pcs | triangles and shapes of the collider |
| miss mean / p95 / max | from points on the model to the collider: what the collider does not cover |
| air mean / p95 / max | from points on the collider to the model: where the collider stands in the air |

Both distances are a percentage of the model's diagonal, over 4000 points. `render.py` draws
the results side by side:

```
python3 Tools~/CollisionBench/render.py <out dir> <model,model> source,hand,proxy <picture.png>
```

## How it runs without Unity

- `compile_check.py` builds the package's assemblies against Unity's reference assemblies.
- `Bench/` is a console program whose assembly carries the tests' name, so the package's
  internals are open to it; it also compiles the collision tests of `Tests/Editor/`.
- The reference `UnityEngine.dll` has no bodies for the calls the engine makes natively
  (`Quaternion.LookRotation`, the log handler, `EditorPrefs`). `Shim/` holds managed stand-ins,
  `Patch/` writes them into copies of the two assemblies (Mono.Cecil). Add a stand-in when a
  run stops on `SecurityException: ECall methods must be packaged into a system module`.
- `proxy`, `simplified`, `convex` and the proxy's tests call the native plugin; `run.sh` builds
  it for this machine from a copy of `Native~/`, so `Plugins/` is not touched.

Needs the .NET 8 SDK, python3 (`numpy trimesh rtree scipy`, `matplotlib` for pictures), cmake
and a C++ compiler for the native plugin. Work files go to
`$COLLISION_BENCH_WORK` (default: `meshlab-collision-bench` in the temp folder).

Models are not kept in the repository: point the bench at a folder of your own.
