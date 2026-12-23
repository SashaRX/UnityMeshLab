# Structural collision generation

The Collision tab starts its *Cut into Convex Pieces* way with **Structural**: boxes and profiles
where they follow, the rest cut. Use **Detailed** for the whole mesh cut in one go, or **Coarse
Pieces** for nearby pieces prepared, grouped and cut without the simple shapes.

Structural generation follows the selected source LOD hierarchy in child order.
Each renderer node is an independent boundary, including separate instances of a
shared mesh. Within a mesh, geometric shared edges identify connected elements;
nearby elements with compatible principal planes can form a structural group.
A packed mesh with no authored child parts relies on this geometry analysis.

For each group, the generator first tries an oriented box. It compares both
surfaces and additionally samples a grid on every box face. An accepted box is a
final shape, not an input to another decomposition.

Thin groups use their least-thickness PCA axis as the extrusion direction. The
other two axes define one projection. A convex profile is extruded between the
group's depth bounds. Large empty regions in the projected footprint or excessive
sampled surface error trigger triangle clipping and independent profile fitting.
Splits retain faces crossing the plane. Profile reduction removes supporting
edges outward, preserving the outline and contact points. The smallest passing
profile is used; Max Verts/Hull is a ceiling, not a target.

If simple fitting cannot meet the tolerance and shared hull budget, the existing
element preparation and 3D decomposition handle that group. The analysis foldout
shows the source path, chosen shape, sampled fit and reason for each fallback.

**Shape Fit (%)** is relative to each group's oriented bounds diagonal. The
Structural preset uses 7.5%, with up to 8 shapes per source mesh and 16 vertices per mesh hull. Lower it
to retain more detail, potentially requiring more shapes or 3D decomposition.
This percentage is independent of V-HACD Volume Error. Surface and gap checks are
sampled estimates; they do not prove an exact distance bound or preserve every
small hole. Flat surfaces receive a minimum thickness of 0.1% of the group diagonal.

**Apply to Scene** uses a native BoxCollider for fitted boxes when both the local
and world transform can represent the box without shear. Otherwise it bakes the
full matrix into a convex mesh proxy. Placement and removal participate in Undo.
Preview, sidecar and FBX retain the matching mesh proxies. Sidecars additionally
save optional shape metadata; existing sidecars remain mesh-only. Reimport and
FBX export use the mesh proxies, not native Unity BoxCollider components.
New entries have a stable instance key derived from the source mesh name and
root-relative hierarchy path. Separate nodes sharing a mesh retain separate
entries and placements in both document saves and normalized rebuilds. Legacy
entries continue to use mesh-name lookup.
Regeneration prunes missing source paths within the current hierarchy scope,
retaining valid excluded nodes and other scopes. Superseded keys remain as cleanup
metadata so document saves remove old legacy or moved-instance collision nodes.
Cleanup refuses a managed collision container that contains unrelated children.
Document saves validate every scoped source path even when collider geometry is
unchanged; a stale path refuses the save before any document changes. Regenerate
collision results after renaming or reparenting their source nodes.
Scene-only hierarchies use scoped paths only when they match the imported model.
A unique source mesh otherwise retains mesh-name lookup; unresolved multiple
instances refuse the save before replacing any sidecar entries. Partial manual
hierarchies cannot prune other model scopes. A mesh replacement at the same path
replaces that instance's entry, including its old managed-node cleanup identity.
Document metadata stores the exact FBX path, resolving an omitted outer wrapper
once; later writes do not accept arbitrary new ancestor prefixes.
Collision occlusion baking converts applied BoxColliders into temporary box
meshes alongside mesh hulls and destroys those proxies after the bake batch.

On the packed Park_Bench_A LOD0 (3,832 source triangles), the Structural preset
produces two boxes for seat/back and six profiles for the side structures. The
portable proxies have 96 triangles, compared with 224 in the earlier Coarse
Parts result. Native boxes have no mesh triangle cost when applied to the scene.

![Coarse Parts and Structural collider geometry](Images/collision-structural-bench.png)

This comparison renders the exported mesh data from the same source mesh and
camera; it is not a Unity preview screenshot. The original surface is shown in
gray behind the collision proxies.

## Openings stay open (2026-12-02)

Shape Fit, Element Fit and Volume Error are relative to a part: its bounds diagonal or
its volume. A relative tolerance closes every opening narrower than twice the tolerance,
and on a long part that is a doorway. **Keep Openings Wider Than** (model units, 0.2 by
default on the tab, 0 turns it off) is an absolute limit over all three:

- the fit tolerance of a box or a profile, and the reach of an element's replacement,
  stop at half of it;
- hulls are measured by how far their own surface lies from the model's surface. A hull
  face bridging a doorway is half the doorway's width away from the model. While that
  distance is over half the limit, V-HACD runs again at a volume error of 40, 10 and 1%,
  and the result whose hulls lie closest to the model is kept.

Detail narrower than the limit is still closed, as the presets intend. The presets do
not change the limit.

Measured outside Unity with the package's own fitting code and its native V-HACD, on
closed meshes built from 5 cm cells. "Opening closed" is the share of the opening's
volume inside a collision shape. Structural preset, 8 hulls:

| Model | Before | With the limit at 0.2 |
|---|---|---|
| Wall 6 x 3 m, door 0.6 m | 1 box, 100% closed | 8 hulls, 11% |
| Wall 6 x 3 m, door 0.9 m | 1 box, 100% closed | 8 hulls, 2% |
| Wall 6 x 3 m, door 1.2 m | 2 profiles, 50% closed | 8 hulls, 2% |
| Wall 6 x 3 m, window 1.2 x 1.2 m | 1 box, 100% closed | 8 hulls, 15% |
| L block 1 x 1 x 0.5 m | 1 hull, 54% closed | 2 hulls, 10% |
| Trough 1.5 x 0.6 x 0.5 m | 1 hull, 100% closed | 8 hulls, 10% |
| Table, chair, solid box | unchanged | unchanged |

The solid of every model stays fully covered. A retry costs about a second per part.

Limits. The profile fitter cuts only at a quarter, a half and three quarters of a
profile, so under the tighter tolerance it refuses a wall with a doorway and the wall
goes to V-HACD: eight hulls where a cut at the doorway's edges would need three boxes.
With a hull budget too small to split (2 hulls for the wall with the 0.9 m door) the
opening stays 58% closed: the limit cannot add hulls. Not yet run on project models or
inside Unity.

## Hulls become colliders (2026-12-02)

A convex result is written as a `{key}_COL` container of `{key}_COL_Hull{N}` mesh nodes.
The Prepare tab's **Colliders** step turns each into a collider by its name and its mesh:

| Collision node | Collider |
|---|---|
| `_COL` (a simplified mesh, or one authored in a DCC) | non-convex MeshCollider, as before |
| `_COL_Hull{N}` | convex MeshCollider |
| `_COL_Hull{N}`, a box along its node's axes, the node at the model root's placement | BoxCollider with the box's centre and size |
| `_COL_Hull{N}`, a mesh around a sphere, the node at the root's placement and scaled alike along its axes | SphereCollider with the centre and the radius of the sphere inside the mesh |
| `_COL_Hull{N}`, a mesh around a capsule along one of its node's axes, placed and scaled so | CapsuleCollider with that centre, radius, height and axis |
| `_COL_Hull{N}` without volume (a sheet) | non-convex MeshCollider and a warning: no convex collider can be cooked from it |

A box is read from the mesh itself (every vertex at a corner of the mesh's bounds, every
corner taken, within a ten-thousandth of the diagonal), so a box authored in a DCC as a
hull node is one too. A box turned against its node's axes stays a convex MeshCollider
of eight vertices: no transform is changed to fit a BoxCollider to it. So does a box on a
node off the root's placement: that offset may yet be baked into the mesh (`FbxCollisionPlacement`, or the
sidecar placing collision at the root), which a mesh collider follows and a box's centre would not.

A sphere and a capsule are read from the mesh too (2026-12-09), as the Collision tab's One
Shape mode writes them and as a DCC may: every vertex at one distance from a middle (a
sphere) or from the line between its ends' middles along the longest side of its bounds (a
capsule), and its faces within a tenth of that distance, so that a cube, whose corners lie
on a sphere too, is none. The radius is the nearest face's: the shape inside the mesh, which
is the one the mesh was made around. A capsule turned against the axes and a cylinder with
flat ends stay convex MeshColliders, and so does a round hull under a scale that differs along
the axes: Unity scales a sphere and a capsule by the largest axis, a mesh by each.

A hull's MeshCollider from an earlier run is made convex on the next one; it is not
replaced by a primitive. Remove it and run the step again for one. A hull that
collides as a box, a sphere or a capsule has lost its mesh, and a later run reads that
collider as its collider (its surface is still bound).

Cleanup's "has collision mesh but no collider" fix gives every hull of the first
container a convex MeshCollider; before, only the first hull got one, non-convex.

### The frame a box is fitted in

The box of **Prefer Simple Shapes** was fitted in the principal (PCA) frame of the part's
vertices. Detail on one side of a part built along its axes turns that frame towards the
detail, and the box then stands off the part: the box fit failed, or passed with a box
turned against the part. The box is now also fitted along the part's own axes, and that
one is taken when it lies as close to the part's surface (within a ten-thousandth of the
diagonal); a part turned against its axes keeps its principal frame. Measured outside
Unity with the package's fitting code, "error" is the largest distance between the box
and the part's surface:

| Part | Principal frame | Along the axes |
|---|---|---|
| Slab 4 x 2.5 x 0.2 m | 0 deg, error 0 | the same box |
| The slab with a sill 0.6 x 0.05 x 0.1 m near one end | turned 2.9 deg, error 0.22 m | error 0.10 m (the sill's depth) |
| The slab with six slats 2 cm deep on one side | turned 20.5 deg, error 1.31 m | error 0.02 m |
| Crate 1 m with a batten 2 cm high on its lid | turned 37.1 deg, error 0.73 m | error 0.02 m |
| Beam 4 x 0.2 x 0.2 m turned 28.6 deg | error 0, kept | not taken |

Not covered: a part turned against its axes that also carries detail on one side still
gets a turned principal frame (the crate above, turned 28.6 deg: no box fits it either
way), and goes on to profiles or decomposition as before.
