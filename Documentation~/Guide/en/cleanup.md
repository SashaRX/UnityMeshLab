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
- "'Crate' has only skinned meshes": its meshes move with bones, as a character's do. Without a LODGroup this tab takes only meshes without bones. **Tools > Mesh Lab > Validate Models** checks the meshes of a model with bones too.
- "'Crate' has no LODGroup": the model has no LOD levels. That is no fault. Press **Check These 5 Meshes**: nothing changes, the tab only takes the meshes in. **Add LODGroup to 'Crate'** is for a model that has levels or is to get them.

## The short way

1. Select the model in the **Hierarchy** and open **Model > Cleanup**. Without LOD levels, press **Check These N Meshes**.
2. Press **Check Model**. It runs every check of the tab and changes nothing. The folds with something found open by themselves.
3. Read the lines in **Hierarchy**: each says what is wrong and what the fix does. Take the tick off every line you want to leave as it is. A line under **Scene** that would delete an object starts without its tick: set it only if the object can go. Look twice at a line that says "Fix deletes it." under **Colliders**: that fix removes a copy.
4. Look at **Fix Scene to**, then press **Fix All**.
5. In **Materials** and **Mesh Data** press **Fix** in each row that offers it. If **Import Settings** is open too, read "Get import settings ready for lightmap UVs" below before you press **Fix and Reimport…**: it cannot be undone.
6. Press **Overwrite FBX** and confirm in the window that opens. Repaired meshes are kept only this way.
7. Save the scene (Ctrl+S): what was changed on the objects stays there.

It worked when the rows say OK and the yellow line at the top ("not saved yet") is gone.

## Read a row

- · Not checked yet.
- ✓ Nothing is wrong.
- **!** An observation: worth a look, often meant so.
- ✗ An error: it breaks the model in the game, in the bake or at the import.
- ↻ "(out of date)": something changed after the check. The button of the row looks again first, also when it says **Fix**.
- ⏭ "nothing read": the row has nothing to look at, because the meshes of the model have bones or its levels are empty. It does not mean OK.

The button of a row says **Check** at first. After a check it turns into **Fix** if the tab can repair what it found. If something was found and the button still says **Check**, there is no safe repair: the fault goes back to the 3D program, or it is no fault at all.

A closed fold says in its title what is inside, for example "2 errors, 1 observation". Not every model has to reach OK everywhere: errors come first, observations are yours to judge.

## Put levels, names and colliders right

The fold **Hierarchy** has two rows. **Scene** looks at the LODGroup and the names, **Colliders** at the collision meshes.

Lines of **Scene** you will meet most often:

- "in no level of the LODGroup, so it is drawn at every distance. Fix deletes it only with a tick here.": the object is left over. Set the tick to delete it. How to put it into a level instead is written below. A line with no place for a tick is a part the LODGroup shows nothing of: maybe it was left out on purpose, so nothing deletes it.
- "Fix puts it into its level with the LODGroup's own line, and deletes it only with a tick here.": the LODGroup has no mesh for this LOD of the part yet. Leave this line without its tick. The LODGroup's own line is the next one of this list, and it keeps its tick.
- "the LODGroup's levels are not what the _LOD names say": the fix sorts the objects by their names. "the distances stay" while the number of levels does, else the fix "sets new distances": 50, 25, 12.5 % and so on, and the model is hidden only below 1 % of the screen.
- "the object with the LODGroup draws a mesh itself, which no level hides": the fix moves that mesh into a new object with `_LOD0` in its name, shows it at LOD0 alone and fills the levels by the names. The other objects keep their names. Take the tick off if this mesh is to be seen at every distance.
- "has a collision mesh and no collider": the fix adds a MeshCollider.
- "in LOD0 without _LOD0 in its name" and "the name has characters other than A–Z, a–z, 0–9 and _": the fix renames the object in the scene or in the prefab. In the FBX it keeps its name.

To keep an object that stands in no level:

1. Give it the name of its part with the ending of its level, for example `Crate_LOD2` beside `Crate_LOD0`.
2. On a copy of a prefab, set **Fix Scene to** to Instance: the new name is only in the scene.
3. Press **Check All**. The line about the LODGroup's levels appears: leave its tick on. The object's own line has no tick: leave it so.
4. Press **Fix** in the row **Scene**. It fills the levels by the names, and the object is in.

If the object's own line says no word about a level, its level already shows a mesh of that part. Leave the line without a tick, and drag the object into a level of the LODGroup in the Inspector.

Lines of **Colliders**:

- "a collision mesh that is drawn in the game": the fix turns off its renderer, not its collider. If no collider uses the mesh yet, it adds one.
- "a collision mesh no collider uses": the fix adds a MeshCollider, for a `_COL_Hull0` a convex one.
- "the same collision mesh as Crate_COL, in the same place": the fix deletes the copy. One mesh used at two places is no copy.
- "has normals, tangents, UVs, which no collider reads": the fix takes them off. The mesh gets smaller, the collision stays. A mesh of an FBX has no such line.

**Fix Scene to** says where the fixes of **Scene** go. If the object is a copy of a prefab, the prefab is chosen at first: a yellow line says "Changes Crate.prefab at once. No Undo. The file as it was is kept.", and every copy changes. After a fix **Show Backup** opens the folder with the prefab as it was. Choose Instance to change only the object in the scene, with Undo. **Colliders** is always fixed on the object in the scene.

## Put materials right, or replace one

Press **Check** in **Material slots**. What it finds:

- a slot without a material, or with a preview material left on: the fix puts the material of LOD0 there. If LOD0 has none either, pick one in the Inspector;
- a level with another material than LOD0: take the tick off if the lighter level is meant to have its own;
- more slots than the mesh has parts: the fix removes the last ones;
- one material in two slots, which costs a draw call more: the FBX keeps its slots, so join them in the 3D program. Only on a mesh that is in no FBX the fix joins them;
- "a material in the file is named "Lit"": there is no **Fix** for it. Rename the material in the 3D program and export the model again.

To replace a material on the whole model:

1. In **Replace Material**, choose the old one in **Material**.
2. Put the new one into **Replace with**.
3. Press **Replace**. Every object and every level gets it.
4. Press **Overwrite FBX** if the FBX is to have it too. Without that only this object in the scene has it.

## Repair the meshes

1. Press **Check Model**, or open **Mesh Data** and press **Check All** there for the meshes alone. The strip at the bottom shows the progress.
2. Under a row with a finding stand its meshes. Press **Show** beside one: the 3D and the UV view turn to its level and draw the faults, lines in red and points in yellow. Orange lines that are there without **Show** are the edges of the UV islands: **Borders** under the canvas turns them off. The Scene view does not show the faults. If the two views had to turn to another level, the Scene view is held on it until you press **Auto** over the 3D view.
3. Press **Fix** where it is offered. The row checks itself again. Rows that the fix may have changed say "(out of date)".
4. Look at the model. Ctrl+Z takes the last fix back; the rows then have to be checked again.
5. Press **Overwrite FBX**.

For most of the other rows the repair is in the 3D program: open the model there, repair, export it again. **Zero UV area** is repaired by new lightmap UVs in [UV2 Transfer](uv2-transfer.md).

> The yellow line at the top, "3 meshes changed, not saved yet: Overwrite FBX keeps them. Saving the scene does not.", means what it says. A repaired mesh is a copy that lives until Unity closes or the scene is loaded again.

## Clean the FBX file itself

The row **FBX geometry** looks into the file and finds what Unity hides at the import: doubled corners, polygons without area, polygons that stand there twice, points nothing uses.

**Fix in FBX…** first lists the files and asks, and of several you pick the ones to write. Then it writes and imports them. Ctrl+Z does not bring the old file back. Everything else in the file stays: polygons, UVs, normals, smoothing, weights.

## Fewer objects or fewer materials per object

**Split / Merge**, under the rows of **Mesh Data**, lists two things that are no faults. Their rows keep the ✓, and the title of the fold does not count them:

- **Multi-material**: meshes that wear more than one material. **Split Selected** makes an object of each material.
- **Same material**: objects of one level that wear the same material. **Merge Selected** makes one object of them, which costs one draw call.

After **Check** every line has a tick. Leave it only on what you want, read "Removes … creates …" under the line, then press the button. **Overwrite FBX** writes the new objects into the file.

Do not merge parts that must move apart, such as a door and its frame.

## Add or remove what a mesh carries

After **Check Model** or **Check All** the fold **Mesh Attributes** says what each mesh has: normals, tangents, colours, UV sets. The buttons below are the wish list for all meshes. Turn off what no shader reads, and the mesh gets smaller. **Apply** makes it so.

Read the yellow line "Apply removes …" first: what a channel holds is gone. UV1 is most often the lightmap UV, and baked shading lies in the colours.

## Get import settings ready for lightmap UVs

**Import Settings** matters only for a model whose lightmap UVs come from Mesh Lab. Four settings of Unity change them at the import: Generate Lightmap UVs, Weld Vertices, Mesh Compression, Optimize Mesh.

- On a model with such UVs they are an error, a line for each. Press **Fix and Reimport…**: it names the files and asks before it changes them.
- On any other model the row says OK. Point at the OK to read which of these settings are on. Unity turns two of them on by itself: leave them.

## Controls

### The whole model

| Control | What it does |
|---|---|
| **Check Model** | Runs every check of the four folds, in the background. Changes nothing. The folds with something found open, and a line under the button says how many errors and observations there are in all. After a fix that leaves rows out of date the line is gone until you press the button again. |

### Every row

| Control | What it does |
|---|---|
| **Check** | Reads the model for this row only. Changes nothing. |
| **Fix** | Repairs what the row found, then checks it again. Of lines with a tick it takes only the ticked ones. One Undo step, except when it writes into a prefab or a file. |
| **Check All** | In **Hierarchy** it checks **Scene** and **Colliders**, in **Mesh Data** every row, **Split / Merge** included. Changes nothing. **Materials** and **Import Settings** have one row each and its own **Check**. |
| **Show** | Draws the faults in the canvas, on the model and in its UVs. In a row: of all its meshes. Beside a mesh: of that one, and points at it in the **Hierarchy**. When the views turn to another level for it, the Scene view is held on that level until you press **Auto** over the 3D view. Press it again in the row to hide them. |
| **Ping** | Points at the object in the **Hierarchy**, where a fault has no place to draw. |
| **Show All N Meshes** | A row lists its first five meshes. This lists all of them. |
| **Show All N Lines** | A list with ticks shows its first twenty lines. This lists all of them. **Fix**, **Split Selected** and **Merge Selected** take every ticked line, also one that is not listed. |
| **Show Fewer** | Back to the first ones. |
| **Tick** | The tick before a line. With it **Fix** repairs the line, without it the line is left alone. A line that has no place for a tick has no repair. |

Keys in a list with ticks: Up and Down move, Space sets the tick.

### Before there is a model

| Control | What it does |
|---|---|
| **Check These N Meshes** | Takes the meshes below the object in as one model without levels. Changes nothing. |
| **Check This Mesh** | The same for an object with one mesh. |
| **All N Meshes Under 'X'** | There when you selected one mesh of a larger object. Takes in the whole object. |
| **Add LODGroup to 'X'** | Adds a LODGroup, the component that switches LOD levels, and sorts the meshes into levels by their names. Their LODs that are switched off go in too and are switched on. With no `_LOD1` in any name there is one level. Several levels switch at 50, 25, 12.5 % and so on. The model is hidden only below 1 % of the screen. A LODGroup further down stays with its meshes. One Undo step. |
| **Repeat the last LOD of parts that have fewer** | On: a part with fewer levels than the others shows its last one where it has no other. Off (at first): it stays out of the LODGroup and is always drawn. The same switch as in LOD Gen, LOD Setup and UV2 Transfer. |

### Hierarchy

| Control | What it does |
|---|---|
| **Hierarchy** | Checks of the levels, the names and the colliders. |
| **Fix Scene** to | Where the fixes of **Scene** are written: the object in the scene (Instance) or one of its prefabs. A prefab is saved at once, without Undo, and the file as it was is kept. Your choice is kept. For an FBX placed in the scene there is nothing to choose, and it is a line: "Fix Scene → Instance", or "Fix Scene → Scene object" for an object that is no copy of a file. |
| **Fix All** | Fixes the ticked lines of **Scene** and **Colliders**. |
| **Scene** | Objects in no level, levels that differ from the names, a mesh on the root, a missing collider, bad names. |
| **Colliders** | Collision meshes that are drawn, that no collider uses, that stand twice in one place, or that carry what physics does not read. |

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
| **False seams** | Points split for no reason. The fix joins them: fewer vertices, the same look. The border between two materials is not counted: Unity keeps points of its own for each material there. |
| **Weld by position** | The same row while **Weld** is set to By Position. |
| **Empty channels** | UV sets that hold only zeros. The fix takes them off. Vertex colours of only zeros are reported and kept: they may be a mask. |
| **Degenerate tris** | Triangles without area. They are not seen, and they spoil normals and bakes. The fix removes them. |
| **Duplicate faces** | The same triangle twice in one place: drawn twice for nothing, and the two share their spot in the lightmap. The fix removes the copies. |
| **Unused vertices** | Points no triangle uses. The fix removes them. |
| **FBX geometry** | The same kinds of faults in the FBX file, which Unity hides at the import. |
| **Fix in FBX…** | Lists the files and asks first, then cleans them and imports them again. No Undo. |
| **NaN / Inf** | Broken numbers in the mesh. The model may vanish or bake wrong. Export it again from the 3D program. |
| **Normals, tangents** | Directions that are zero or of a wrong length: the light on the surface is wrong. The fix repairs them. Zero tangents stay: use **Recalculate Tangents**. |
| **Open, non-manifold** | Edges shared by three or more faces: a fault, repaired in the 3D program. Open edges are counted too. They are no fault on a card or a plane; on a closed body they show a hole. |
| **Flipped winding** | Faces turned the other way than their neighbours: they are seen from behind and bake dark. Flip them in the 3D program. |
| **Zero UV area** | Faces that are a point or a line in the lightmap UV: baked light smears on them. In the texture UV (UV0) it is no fault, palettes are made so. |
| **Empty submeshes** | Parts of a mesh with no triangle: their material costs a draw call and draws nothing. The fix removes them with their slots. On a mesh of an FBX there is no fix: the file keeps its slots. Take that material off the object in the 3D program. |
| **Bone weights** | Vertices whose bone weights do not add up to one, or with more than four bones. Only for a mesh with weights on a plain Mesh Renderer: a character is not read. Repair in the 3D program. |
| **Scale, size** | A mirrored scale, or an object larger than 1,000 m or smaller than 1 mm. Most often the units of the export are wrong. |
| **Vertices and triangles** | After a check: the size of every level and every mesh, and the difference to LOD0. |

### Split / Merge

| Control | What it does |
|---|---|
| **Multi-material** | Meshes with more than one material. No fault. Its **Check** looks for **Same material** too. |
| **Tick to split** | The tick before a mesh in this list. With it **Split Selected** takes the mesh apart, without it the mesh stays whole. |
| **Split Selected** | Makes an object of each material of the ticked meshes and removes the meshes. One Undo step. |
| **Same material** | Objects of one level with one material. No fault. Its **Check** looks for **Multi-material** too. |
| **Tick to merge** | The tick before a group in this list. With it **Merge Selected** makes one object of the group, without it its objects stay apart. |
| **Merge Selected** | Makes one object of each ticked group and removes the others. One that has objects under it or one more component, such as a collider or a script, stays without its mesh. One Undo step. |

### Mesh Attributes

| Control | What it does |
|---|---|
| **Mesh Attributes** | What each mesh carries. It fills after **Check Model** or **Check All**. |
| **Normals** | Every mesh is to have normals: they decide how light falls on it. Added ones are made from the faces. |
| **Tangents** | Every mesh is to have tangents: normal maps need them. Added ones are made from the normals and UV0. |
| **Colors** | Every mesh is to have vertex colours. Added ones are white. |
| **UV0** | Every mesh is to have the texture UVs. There is a button for each set, UV0 to UV7. UV1 is the lightmap UV. An added set is all zero. |
| **Apply** | Adds what is missing and removes what is off, on every mesh. One Undo step. Off while there is nothing to change. |

### Recalculate / Optimize

| Control | What it does |
|---|---|
| **Recalculate / Optimize** | Four buttons that work on every mesh of the model, whatever the checks found. They are off when its levels have only meshes with bones. |
| **Recalculate Normals** | Makes the normals anew from the faces: hand-made normals are lost, and an edge with split points, at a UV seam too, becomes hard. One Undo step. |
| **Recalculate Tangents** | Makes the tangents anew from the normals and UV0. Use it when a normal map looks wrong. One Undo step. |
| **Recalculate Bounds** | Fits the box around each mesh to its points. Use it when a model vanishes at the edge of the screen. One Undo step. |
| **Optimize Mesh** | Joins equal points and puts triangles into the order a graphics card reads fastest. A mesh with bones or blend shapes stays as it is. The save may not keep the new order: the FBX has an order of its own. One Undo step. |

### Import Settings

| Control | What it does |
|---|---|
| **Import Settings** | The settings by which Unity reads the FBX. |
| **FBX importers** | Settings that change the lightmap UVs made by Mesh Lab. OK on a model that has no such UVs. |
| **Fix and Reimport…** | Names the FBX files and asks first. Then it turns off Generate Lightmap UVs, Weld Vertices, Mesh Compression and Optimize Mesh and imports the files again. No Undo: turn them on in the Inspector if you want them back. |

## What is saved and where

- Fixes of **Colliders**, **Material slots** and **Scene** (on Instance) stand on the objects in the scene. Save the scene. Written to a prefab, they are saved at once. **Overwrite FBX** writes changed materials into the FBX too.
- Repaired, split and merged meshes, changed channels and normals are copies in the open scene. **Overwrite FBX** writes them into the model's file, **Export New FBX** into a new one. Saving the scene does not keep them: close Unity before the save, and they are lost.
- **Fix in FBX…** and **Fix and Reimport…** change the file or its import settings at once.
- Ctrl+Z takes back every fix on the object in the scene, a step at a time. It does not take back a fix written into a prefab, **Fix in FBX…**, **Fix and Reimport…** or **Overwrite FBX**. For those, keep the project in version control. In a git project **Get Version from main** puts the FBX as it is on the branch main beside this one.

> The save writes what stands on the model's meshes, also from other tabs. A result that another tab still holds, such as new lightmap UVs, is saved in that tab.

## If something is off

- "Not checked yet: press Check Model or Check All.", "Nothing found to fix." and "No ticked line below has a fix.": why **Fix All** is off.
- **Fix** of the row **Scene**, **Fix All**, **Fix and Reimport…**, **Add LODGroup** or **Check These 5 Meshes** is off, and its tooltip begins with "Not saved yet": another tab holds a result that would be lost. The tooltip names it. Save it, or drop it in its tab.
- **Fix** of a row under **Mesh Data**, **Split Selected**, **Merge Selected**, **Apply** or a button of **Recalculate / Optimize** is off, and its tooltip says "The model has new UV2 that is not saved": a save writes that UV2 with the meshes it was made on, and the repair would be missing. In [UV2 Transfer](uv2-transfer.md) save it, or press **Discard New UV2**. The checks work meanwhile.
- "2 lines stay after the fix: it could not mend what the object has. The Console may say why.": repair these by hand.
- "1 line stays after the fix: the copy in the scene has a value of its own over Crate.prefab's.": the prefab is repaired, this copy keeps its own value. Set **Fix Scene to** to Instance and press **Fix** again.
- All copies of the prefab changed, and you wanted one: **Fix Scene to** stood on the prefab. Undo does not help. Press **Show Backup** under that setting: the folder holds the prefab as it was, and its README.txt says how to put it back.
- An object was deleted that you need: its line had the tick. Press Ctrl+Z if **Fix Scene to** was Instance; if it was a prefab, put the file back from **Show Backup**.
- A repaired mesh is broken again after you opened the scene: it was not written with **Overwrite FBX**.
- The model looks torn or its texture slides after a fix: **Weld** was set to By Position. Press Ctrl+Z, set it to Strict, check again.
- Edges look sharper after **Recalculate Normals**: its fresh normals split at UV seams. Press Ctrl+Z.
- "There is nothing to draw: these problems have no place on the model.": read the line instead.
- "2 mesh(es) could not be read and were not checked": select the FBX in the **Project** window, tick Read/Write in the Inspector, press Apply.
- "unused vertex(es) on Body stay" and similar lines: a mesh with bones or blend shapes keeps its faces, and one with blend shapes its points and seams too. Repair it in the 3D program.
- "This FBX imports no materials (its import settings)": the new material stays in the scene. To write it into the FBX, turn on the import of materials in the Inspector first.
- All rows say "not checked" again: you selected another model, pressed Ctrl+Z, or a save imported the file.
- The save buttons are off, or a press writes nothing: read the line under them and the Console. A model without an FBX file cannot be saved into one.

## Good to know

- Collision meshes are found by the end of their names: `_COL`, `_COL_Hull0`, `_Collider`, `_Collision`.
- Names are checked on the root and on the objects right under it, not deeper.
- Without a LODGroup the row **Scene** checks only names and colliders.
- The meshes of a character with bones are not read by **Materials**, **Mesh Data** and **Import Settings**. When the levels hold no other meshes, the rows there say "nothing read: skinned meshes". When they do, a line over the folds counts the ones left out: "1 skinned mesh is not read". The checks of **Hierarchy** work on such a model too.
- **Fix in FBX…** and the save need Unity's package FBX Exporter (`com.unity.formats.fbx`).
