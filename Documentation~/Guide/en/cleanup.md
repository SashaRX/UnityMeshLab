<!-- page tab=cleanup order=10 -->
# Cleanup: check a model and fix it

Reads a model in the scene and lists what is wrong with its levels, colliders, materials, meshes and import settings, a line for each finding. What can be repaired safely it repairs at the press of a button; the rest it shows on the model.

New here? Take the lesson [Check a model and decide what to fix](lessons/cleanup.md).

## When to use it

- A model has come from another person or from a shop, and you want to know if it is sound.
- Something looks wrong: a black face, a part that is drawn twice, a collision mesh seen in the game.
- LOD levels, collision or lightmap UVs were made, and you want to look over the model before a bake.
- One material of the model must be replaced by another, or the model has too many draw calls.

Another tab is the right one when:

- many models must follow the rules of a project: [Prepare](prepare.md);
- a level must be made, moved or shown at another distance: [LOD Gen](lod-gen.md), [LOD Setup](lod-setup.md);
- a collider must be made: [Collision](collision.md);
- the lightmap UVs themselves are bad: [UV2 Transfer](uv2-transfer.md);
- objects must be renamed inside the FBX: [reStruct](restruct.md).

## What you need first

1. The model stands in the scene. A file in the **Project** window is not enough: drag it into the scene.
2. The model, or any object of it, is selected in the **Hierarchy**.

What the tab says until then:

- "Nothing selected": select a model or a mesh in the **Hierarchy**.
- "'Crate' is a file of the project": you selected the file. Drag it into the scene and select it there.
- "No meshes under 'Crate'": the object holds no mesh that can be seen. Collision meshes and the meshes of a LODGroup below it do not count.
- "'Crate' has no LODGroup": the model has no LOD levels. That is no fault. Press **Check These 5 Meshes**: nothing changes, the tab only takes the meshes in. **Add LODGroup to 'Crate'** is for a model that is to get levels.

## The short way

1. Select the model in the **Hierarchy** and open **Model > Cleanup**. Without LOD levels, press **Check These N Meshes**.
2. Open **Hierarchy** and press **Check All**. Read the lines: each says what is wrong and what the fix does.
3. Take the tick off every line you want to leave as it is. Look twice at a line that ends in "Fix deletes it."
4. Look at **Fix Scene to**, then press **Fix All**.
5. Open **Materials**, press **Check** in the row **Material slots**, then **Fix**.
6. Open **Mesh Data** and press **Check All**. Press **Fix** in each row that offers it.
7. Press **Overwrite FBX** and confirm in the window that opens. Repaired meshes are kept only this way.
8. Save the scene (Ctrl+S): what was changed on the objects stays there.

It worked when the rows say OK and the yellow line at the top ("not saved yet") is gone.

## Read a row

- · Not checked yet.
- ✓ Nothing is wrong.
- **!** An observation: worth a look, often meant so.
- ✗ An error: it breaks the model in the game, in the bake or at the import.
- ↻ "(out of date)": something changed after the check. Check again.

The button of a row says **Check** at first. After a check it turns into **Fix** if the tab can repair what it found. If something was found and the button still says **Check**, there is no safe repair: the fault goes back to the 3D program, or it is no fault at all.

A closed fold says in its title what is inside, for example "2 errors, 1 observation". Not every model has to reach OK everywhere: errors come first, observations are yours to judge.

## Put levels, names and colliders right

The fold **Hierarchy** has two rows. **Scene** looks at the LODGroup and the names, **Colliders** at the collision meshes.

Lines of **Scene** you will meet most often:

- "in no level of the LODGroup, so it is drawn at every distance. Fix deletes it.": the object is left over. If you need it, take the tick off and move it into a level in [LOD Setup](lod-setup.md), or give its name the ending `_LOD1`.
- "the LODGroup's levels are not what the _LOD names say": the fix sorts the objects by their names. If the number of levels changes, the distances become 50, 25, 12.5 % and so on.
- "has a collision mesh and no collider": the fix adds a MeshCollider.
- "in LOD0 without _LOD0 in its name" and "the name has characters other than A–Z, a–z, 0–9 and _": the fix renames the object in the scene. In the FBX it keeps its name.

Lines of **Colliders**:

- "a collision mesh that is drawn in the game": the fix turns off its renderer, not its collider.
- "a collision mesh no collider uses": the fix adds a MeshCollider.
- "the same collision mesh as Crate_COL": the fix deletes the copy.
- "has normals, tangents, UVs, which no collider reads": the fix takes them off. The mesh gets smaller, the collision stays.

**Fix Scene to** says where the fixes of **Scene** go. If the object is a copy of a prefab, the prefab is chosen at first: a yellow line says "Changes Crate.prefab at once. No Undo.", and every copy changes. Choose Instance to change only the object in the scene, with Undo. **Colliders** is always fixed on the object in the scene.

## Put materials right, or replace one

Press **Check** in **Material slots**. What it finds:

- a slot without a material, or with a preview material left on: the fix puts the material of LOD0 there. If LOD0 has none either, pick one in the Inspector;
- a level with another material than LOD0: take the tick off if the lighter level is meant to have its own;
- more slots than the mesh has parts: the fix removes the last ones;
- one material in two slots: the fix joins them, which saves a draw call;
- "a material in the file is named "Lit"": there is no **Fix** for it. **Overwrite FBX** writes the right name.

To replace a material on the whole model:

1. In **Replace Material**, choose the old one in **Material**.
2. Put the new one into **Replace with**.
3. Press **Replace**. Every object and every level gets it.
4. Press **Overwrite FBX** if the FBX is to have it too. Without that only this object in the scene has it.

## Repair the meshes

1. Open **Mesh Data** and press **Check All**. The strip at the bottom shows the progress.
2. Under a row with a finding stand its meshes. Press **Show** beside one: the 3D and the UV view turn to its level and draw the faults, lines in red and points in yellow. The Scene view does not show them.
3. Press **Fix** where it is offered. The row checks itself again. Rows that the fix may have changed say "(out of date)".
4. Look at the model. Ctrl+Z takes the last fix back; the rows then have to be checked again.
5. Press **Overwrite FBX**.

For most of the other rows the repair is in the 3D program: open the model there, repair, export it again. **Zero UV area** is repaired by new lightmap UVs in [UV2 Transfer](uv2-transfer.md).

> The yellow line at the top, "3 meshes changed, not saved yet: Overwrite FBX keeps them. Saving the scene does not.", means what it says. A repaired mesh is a copy that lives until Unity closes or the scene is loaded again.

## Clean the FBX file itself

The row **FBX geometry** looks into the file and finds what Unity hides at the import: doubled corners, polygons without area, polygons that stand there twice, points nothing uses.

**Fix in FBX…** first asks which files it may write, then writes and imports them. Ctrl+Z does not bring the old file back. Everything else in the file stays: polygons, UVs, normals, smoothing, weights.

## Fewer objects or fewer materials per object

**Split / Merge**, under the rows of **Mesh Data**, lists two things that are no faults:

- **Multi-material**: meshes that wear more than one material. **Split Selected** makes an object of each material.
- **Same material**: objects of one level that wear the same material. **Merge Selected** makes one object of them, which costs one draw call.

After **Check** every line has a tick. Leave it only on what you want, read "Removes … creates …" under the line, then press the button. **Overwrite FBX** writes the new objects into the file.

Do not merge parts that must move apart, such as a door and its frame.

## Add or remove what a mesh carries

After **Check All** the fold **Mesh Attributes** says what each mesh has: normals, tangents, colours, UV sets. The buttons below are the wish list for all meshes. Turn off what no shader reads, and the mesh gets smaller. **Apply** makes it so.

Read the yellow line "Apply removes …" first: what a channel holds is gone. UV1 is most often the lightmap UV, and baked shading lies in the colours.

## Get import settings ready for lightmap UVs

**Import Settings** matters only for a model whose lightmap UVs come from Mesh Lab. Four settings of Unity change them at the import: Generate Lightmap UVs, Weld Vertices, Mesh Compression, Optimize Mesh.

- On a model with such UVs they are an error. Press **Fix and Reimport**.
- On any other model the lines say "No fault now". A model fresh from the 3D program shows two of them, because Unity turns these settings on by default. Leave them.

## Controls

### Every row

| Control | What it does |
|---|---|
| **Check** | Reads the model for this row only. Changes nothing. |
| **Fix** | Repairs what the row found, then checks it again. Of lines with a tick it takes only the ticked ones. One Undo step, except when it writes into a prefab or a file. |
| **Check All** | In **Hierarchy** it checks **Scene** and **Colliders**, in **Mesh Data** every row, **Split / Merge** included. Changes nothing. **Materials** and **Import Settings** have one row each and its own **Check**. |
| **Show** | Draws the faults in the 3D and UV views of this window. In a row: of all its meshes. Beside a mesh: of that one, and points at it in the **Hierarchy**. Press it again in the row to hide them. |
| **Ping** | Points at the object in the **Hierarchy**, where a fault has no place to draw. |
| **Show All N Meshes** | A row lists its first five meshes. This lists all of them. |
| **Show Fewer** | Back to the first five. |

A line with a tick is taken by **Fix**, a line without it is left alone. A line that has no tick has no repair. Keys in such a list: Up and Down move, Space sets the tick.

### Before there is a model

| Control | What it does |
|---|---|
| **Add LODGroup to 'X'** | Adds a LODGroup, the component that switches LOD levels, with every mesh below the object as LOD0. One Undo step. The model then disappears when it is lower than half the screen: change that in LOD Setup. |

Two more buttons carry a number:

- **Check These 5 Meshes** (or **Check This Mesh**) takes the meshes below the object in as one model without levels. Nothing changes.
- **All 5 Meshes Under 'Crate'** appears when you selected one mesh of a larger object. It takes in the whole object.

### Hierarchy

| Control | What it does |
|---|---|
| **Hierarchy** | Checks of the levels, the names and the colliders. |
| **Fix Scene** to | Where the fixes of **Scene** are written: the object in the scene (Instance) or one of its prefabs. A prefab is saved at once, without Undo. Your choice is kept. For an FBX placed in the scene there is nothing to choose, and it is a line: "Fix Scene → Instance". |
| **Fix All** | Fixes the ticked lines of **Scene** and **Colliders**. |
| **Scene** | Objects in no level, levels that differ from the names, a mesh on the root, a missing collider, bad names. |
| **Colliders** | Collision meshes that are drawn, that no collider uses, that stand there twice, or that carry what physics does not read. |

### Materials

| Control | What it does |
|---|---|
| **Materials** | Checks of the materials, and the box that replaces one. |
| **Material slots** | Empty slots, preview materials left on, levels that differ from LOD0, slots too many, one material in two slots, wrong names in the FBX. |
| **Replace Material** | Puts one material of the model in place of another. |
| **Material** | The material to replace. The list holds those of the model. |
| **Replace with** | The new material. It must be a file of the project. |
| **Replace** | Replaces it on every object of the model. One Undo step. |

### Mesh Data

| Control | What it does |
|---|---|
| **Mesh Data** | Checks of the meshes themselves. |
| **Weld** | How equal points are joined. Strict (at first) joins only points that agree in everything, and nothing changes to the eye. By Position joins points in one place with one normal even if their UVs differ: it destroys UV seams, so the texture may slide. Leave it on Strict unless you know why. A save uses it too. |
| **False seams** | Points split for no reason. The fix joins them: fewer vertices, the same look. |
| **Weld by position** | The same row while **Weld** is set to By Position. |
| **Empty channels** | UV sets that hold only zeros. The fix takes them off. Vertex colours of only zeros are reported and kept: they may be a mask. |
| **Degenerate tris** | Triangles without area. They are not seen, and they spoil normals and bakes. The fix removes them. |
| **Duplicate faces** | The same triangle twice in one place: drawn twice for nothing, and the two share their spot in the lightmap. The fix removes the copies. |
| **Unused vertices** | Points no triangle uses. The fix removes them. |
| **FBX geometry** | The same kinds of faults in the FBX file, which Unity hides at the import. |
| **Fix in FBX…** | Asks which files to write, cleans them and imports them again. No Undo. |
| **NaN / Inf** | Broken numbers in the mesh. The model may vanish or bake wrong. Export it again from the 3D program. |
| **Normals, tangents** | Directions that are zero or of a wrong length: the light on the surface is wrong. The fix repairs them. Zero tangents stay: use the button **Tangents**. |
| **Open, non-manifold** | Edges shared by three or more faces: a fault, repaired in the 3D program. Open edges are counted too. They are no fault on a card or a plane; on a closed body they show a hole. |
| **Flipped winding** | Faces turned the other way than their neighbours: they are seen from behind and bake dark. Flip them in the 3D program. |
| **Zero UV area** | Faces that are a point or a line in the lightmap UV: baked light smears on them. In the texture UV (UV0) it is no fault, palettes are made so. |
| **Empty submeshes** | Parts of a mesh with no triangle: their material costs a draw call and draws nothing. The fix removes them with their slots. |
| **Bone weights** | Vertices of a character whose weights do not add up to one, or with more than four bones. Repair in the 3D program. |
| **Scale, size** | A mirrored scale, or an object larger than 1,000 m or smaller than 1 mm. Most often the units of the export are wrong. |
| **Vertices and triangles** | After a check: the size of every level and every mesh, and the difference to LOD0. |

### Split / Merge

| Control | What it does |
|---|---|
| **Multi-material** | Meshes with more than one material. No fault. |
| **Split Selected** | Makes an object of each material of the ticked meshes and removes the meshes. One Undo step. |
| **Same material** | Objects of one level with one material. No fault. |
| **Merge Selected** | Makes one object of each ticked group and removes the others. One Undo step. |

### Mesh Attributes

| Control | What it does |
|---|---|
| **Mesh Attributes** | What each mesh carries. It fills after **Check All**. |
| **Normals** | Here: every mesh is to have normals. The button of the same name under **Recalculate / Optimize** makes them anew from the faces: hand-made normals are lost, and an edge with split points, at a UV seam too, becomes hard. |
| **Tangents** | Here: every mesh is to have tangents; normal maps need them. The button of the same name under **Recalculate / Optimize** makes them anew from the normals and UV0. |
| **Colors** | Every mesh is to have vertex colours. Added ones are white. |
| **UV0** | Every mesh is to have the texture UVs. There is a button for each set, UV0 to UV7. UV1 is the lightmap UV. An added set is all zero. |
| **Apply** | Adds what is missing and removes what is off, on every mesh. One Undo step. Off while there is nothing to change. |

### Recalculate / Optimize

| Control | What it does |
|---|---|
| **Recalculate / Optimize** | Four buttons that work on every mesh of the model, whatever the checks found. **Normals** and **Tangents** are told about above. |
| **Bounds** | Fits the box around each mesh to its points. Use it when a model vanishes at the edge of the screen. |
| **Optimize Mesh** | Joins equal points and puts triangles into the order a graphics card reads fastest. The save may not keep it: the FBX has an order of its own. |

### Import Settings

| Control | What it does |
|---|---|
| **Import Settings** | The settings by which Unity reads the FBX. |
| **FBX importers** | Settings that change the lightmap UVs made by Mesh Lab. |
| **Fix and Reimport** | Turns off Generate Lightmap UVs, Weld Vertices, Mesh Compression and Optimize Mesh, and imports the FBX again. No Undo: turn them on in the Inspector if you want them back. |

## What is saved and where

- Fixes of **Colliders**, **Material slots** and **Scene** (on Instance) stand on the objects in the scene. Save the scene. Written to a prefab, they are saved at once.
- Repaired, split and merged meshes, changed channels and normals are copies in the open scene. **Overwrite FBX** writes them into the model's file, **Export New FBX** into a new one. Saving the scene does not keep them: close Unity before the save, and they are lost.
- **Fix in FBX…** and **Fix and Reimport** change the file or its import settings at once.
- Ctrl+Z takes back every fix on the object in the scene, a step at a time. It does not take back a fix written into a prefab, **Fix in FBX…**, **Fix and Reimport** or **Overwrite FBX**. For those, keep the project in version control. In a git project **Get Version from main** puts the FBX as it is on the branch main beside this one.

> The save writes every change made to this model in any tab, not only in this one.

## If something is off

- "Nothing found to fix: press Check All first." and "No ticked line below has a fix.": why **Fix All** is off.
- "2 lines stay after the fix: it could not mend what the object has. The Console may say why.": repair these by hand.
- "1 line stays after the fix: the copy in the scene has a value of its own over Crate.prefab's.": the prefab is repaired, this copy keeps its own value. Set **Fix Scene to** to Instance and press **Fix** again.
- All copies of the prefab changed, and you wanted one: **Fix Scene to** stood on the prefab. Undo does not help. Take the file from version control.
- An object was deleted that you need: press Ctrl+Z if **Fix Scene to** was Instance, check again, and take the tick off its line.
- A repaired mesh is broken again after you opened the scene: it was not written with **Overwrite FBX**.
- The model looks torn or its texture slides after a fix: **Weld** was set to By Position. Press Ctrl+Z, set it to Strict, check again.
- Edges look sharper after **Normals**: its fresh normals split at UV seams. Press Ctrl+Z.
- "There is nothing to draw: these problems have no place on the model.": read the line instead.
- "2 mesh(es) could not be read and were not checked": select the FBX in the **Project** window, tick Read/Write in the Inspector, press Apply.
- "unused vertex(es) on Body stay" and similar lines: a character with bones or blend shapes keeps its faces and points. Repair it in the 3D program.
- "This FBX imports no materials (its import settings)": the new material stays in the scene. To write it into the FBX, turn on the import of materials in the Inspector first.
- All rows say "not checked" again: you selected another model, pressed Ctrl+Z, or a save imported the file.
- The save buttons are off, or a press writes nothing: read the line under them and the Console. A model without an FBX file cannot be saved into one.

## Good to know

- No button checks all four folds at once.
- Collision meshes are found by the end of their names: `_COL`, `_COL_Hull0`, `_Collider`, `_Collision`.
- Names are checked on the root and on the objects right under it, not deeper.
- Without a LODGroup the row **Scene** checks only names and colliders.
- **Fix in FBX…** and the save need Unity's package FBX Exporter (`com.unity.formats.fbx`).
