<!-- page order=3 -->
# Whole jobs, from the first tab to the last

Which tabs a model goes through, in what order, and where you save on the way.

Every step here is short and leads to the page of its tab, where the settings are explained.

## The order, and why

1. **Repair the model.** A fault you leave in goes into every copy made of it.
2. **Pivots, names, parts.** Everything later is made from these meshes.
3. **LOD levels.** Lightmap UVs and baked shading are laid on every level, so the levels come first.
4. **Lightmap UVs**, then **baked shading** and leaf normals.
5. **Collision.** Its shape is taken from the finished model.
6. **Colliders and the prefab**, last. The prefab is what you place in your levels.

Leave out every step your model does not need.

> Save with **Overwrite FBX** after each tab. Until then the work is only in memory: Play mode, Ctrl+Z or a compiled script can take it away, and some tabs work only on meshes that are already in the file.

Before you begin, put the project into version control. No tab can bring back a file it has written.

## A prop or a part of a building that stands still

A crate, a wall, a machine: it never moves, and its light is baked.

1. Drag the FBX into a scene and click it in the **Hierarchy**.
2. [Cleanup](cleanup.md): check the model and fix what is wrong. Save.
3. [reStruct](restruct.md): only if the pivot, the names or the parts are wrong.
4. [LOD Gen](lod-gen.md): **Create LODGroup** if there is none, **Generate**, save.
5. [UV2 Transfer](uv2-transfer.md): **Make Lightmap UVs**, look at **Check & Save**, save.
6. [Collision](collision.md): **Static Prop** or **Architecture**, **Generate**, save.
7. **Make Colliders…** in the same tab: it opens Prepare or LOD Setup, which make the colliders.
8. Place the prefab in your level. In [LOD Setup](lod-setup.md) set the distance at which each level is shown.
9. Mark the object as static (Contribute GI) and bake the light.

A small prop seen only from near needs no LODs. For the collision it still needs a LODGroup with one level: the tab Collision offers to add it.

## A thing that moves

A thrown can, a door, a cart. It differs from the one above in three places:

- **No lightmap UVs.** Baked light does not lie on a thing that moves: it takes its light from [light probes](light-probes.md).
- **Collision: Dynamic Simple** for one lump, **Dynamic Prop** for several. Only convex shapes work with a Rigidbody.
- **Not Static.** The recipe a project starts with marks the prefab Static. Read "Prepare things that move" on the page [Prepare](prepare.md) before you press Apply.

The Rigidbody itself you add in the Inspector.

## A tree or a bush

1. [Cleanup](cleanup.md): check the model.
2. [LOD Gen](lod-gen.md): make the levels, save.
3. [Foliage Normals](foliage-normals.md): give the leaves of all levels one soft light, save.
4. [Baking](baking.md): only if your shader reads shading from the vertex colours. It makes the inside of the crown darker.
5. [Collision](collision.md): in the tree **Parts** set the leaves to None, so that only the trunk collides.

## A heavy building in the background

A model of many pieces and materials that is seen only from afar.

1. [Remesh & Bake](remesh-bake.md): one new mesh with one material. **Save as New Model**, then **Place in Scene**.
2. [LOD Gen](lod-gen.md): make levels of the new model, save.
3. [UV2 Transfer](uv2-transfer.md): only if it takes baked light.
4. [Collision](collision.md): only if the player can reach it.

The original stays in the project as it was.

## Many models at once

[Prepare](prepare.md) takes whole folders through the same order: it checks and repairs, sets import settings and materials, makes LODs, lightmap UVs, collision, colliders and a prefab.

1. Take one model of the kind through the tabs by hand. You learn which settings fit.
2. Put these settings into a recipe: [Project Settings](settings.md).
3. Select all the models in the **Project** window. Press **Preview**, read the table, then press **Apply**.

What was made by hand stays: Prepare makes LODs, lightmap UVs and collision only for a model that has none.

## An occlusion map for a material

1. [Baking](baking.md): choose **Textures**, press **Bake Texture AO**, then **Save AO TGA**.
2. [Texture Packer](texture-packer.md): put the file into the channel your shader reads. For the Standard and URP Lit materials of Unity that is G.
3. Put the packed texture into the slots of the material.

## The light of a level

1. Everything that stands still has lightmap UVs and is static. For many models use Prepare.
2. [Visibility](visibility.md): find what the player never sees and turn it off.
3. [Light Probes](light-probes.md): place the probes that light what moves, and write them to a group.
4. Bake the light in Unity (Window > Rendering > Lighting).
5. Come back to Light Probes: its last step finds the probes that came out wrong.

> What is never seen can still throw a shadow or keep the sun out of a room. **Keep their shadows** in Visibility leaves the shadows. If you turn objects off after a bake, bake again and look at the light.

## The model was exported again

Someone changed the model in Blender, Maya or 3ds Max and exported it over the old FBX. The new file knows nothing of what Mesh Lab wrote into the old one.

What is gone from the file:

- LOD levels, collision meshes, leaf normals and baked vertex colours
- lightmap UVs that were saved into the FBX
- new pivots, names and parts from reStruct, and repairs from Cleanup

What stays:

- the import settings and the material links: they are in the `.meta` file
- the prefab, with your changes on it. Colliders whose mesh was in the FBX are empty until the collision is made again
- lightmap UVs in the `_uv2data` file, while **Sidecar UV2 Mode** is on. If the meshes themselves changed, make them anew
- the settings of Collision and the layers of Baking, so making them again is a press of a button

How to go on:

1. Go through the same tabs in the same order.
2. If Prepare made the LODs or the collision, its tab shows the box **Exported Again**: press **Prepare Again**.

When a model is exported often, do as much as you can in the 3D program (pivots, names, repairs) and let a recipe of Prepare make the rest.

## Work in a team

Commit these together:

- the FBX and its `.meta` file
- the file with `_uv2data` at the end of its name, if there is one. Unity reads it only where Mesh Lab is installed
- the prefab and the textures
- `ProjectSettings/MeshLabSettings.asset`: the recipes and the rules of the project

Some things are kept on your computer only, in the folder Library: the layers of Baking, the areas and the draft of Light Probes, the backups of reStruct, the settings of Collision for a model without a `_uv2data` file. Others do not get them with the project.
