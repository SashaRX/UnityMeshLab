# Prepare: a game's surface on a collider

The Colliders step can put a game's component on each collider's object and set one field of it to the surface asset
the part is made of (wood, concrete, metal). The code is `Editor/Prepare/SurfaceBinding.cs`; where the settings are and
what each means to a user is in the guide, [Settings](../../Guide/en/settings.md), "Prepare: Collider Surfaces". The
package names no game type: `ISurfaceBinding` is the extension point, `ComponentSurfaceBinding` works by type names.

It makes no surface asset, reads nothing inside one and never sets `Collider.sharedMaterial`.

## Rules that are easy to miss

1. **The field is written through `SerializedObject`; the component's setter is not called.** What a game's setter does
   beside storing the reference (a cache, a tag) does not happen. The field is named as it is serialized, an underscore
   included, and may be private with `[SerializeField]`.
2. **A surface word is the beginning of one word of a name.** Names are split at separators, changes of case and digits.
   `wood` finds `Crate_Wooden`; `reinforced_concrete` is two words and never finds anything. The first rule of the list
   that fits wins, and a new rule goes to its end: `metalgrate` is read as `metal`. For a special surface take a word that
   begins with no other surface's word, and give it the asset's real name.
3. **Of several assets with the name, the nearest wins**: the one that shares the most leading folders with the target,
   then the first by path. A scene object counts from its scene's folder, a model from its own, so the two can find
   different assets. Keep the names unique.
4. **A collision node's material may be the only sign of its surface, and its renderer is removed.** The materials are
   read before that, and what was bound stays. But if the asset was missing on that run, the next one has nothing to
   read. Preview warns of the missing asset: add it before Apply, or put the surface into the node's name.

The surface is looked for in the part's name, then in the names of its materials (the node's own, then, for a collision
node, those of the render meshes with the same `MeshNaming.GroupKey`), then in the model's name. The first that names
one wins.

## What to look at before a batch

| Case | What happens |
|---|---|
| One node drawn with a wood and a metal material | The first material that names a surface decides for the whole collider. Nothing is split and nothing warns |
| The component already holds a surface | It stays, also when the name says another; no asset is looked up |
| No surface found, or no asset of that name | A warning. No component is added; the collider is still made |
| Apply once more | What is bound is kept; no second component |
| The root already has a MeshCollider with a mesh | It stays the main collider. Its surface is read from its mesh's name as a part's, then from that part's materials, then from the model's name. Collision nodes it does not stand for get their collider and surface on their own nodes |
| The asset is added after a run that missed it | A later Apply binds it, as long as something left still says the surface: the node's name (for the root its collider mesh's, or its own when the collider is a box, a sphere or a capsule), a material of the part's render meshes, or the model's name. The collision node's own material is gone by then |
| The largest collision node goes to the root | The root gets the surface. The node is removed when it holds nothing but its mesh, renderer and collider; else it stays, and its own surface component is not carried over |
| Several colliders on one object | They share the one component |

For an object of two materials, make two collision parts named for them, such as `Seat_Wood_COL` and `Frame_Metal_COL`.

**Tests:** `PrepareCollidersTests` in `Tests/Editor/`, the cases named `ComponentBinding_…` and `Resolve_…`.
