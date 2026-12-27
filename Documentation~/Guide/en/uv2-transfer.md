<!-- page tab=uv2_transfer order=40 -->
# UV2 Transfer: make lightmap UVs for a model and all its LODs

Takes a model with texture UVs and makes its lightmap UVs: the second UV layout, by which Unity lays baked light on the surface. All LODs of the model get the same layout, so one island lies in one place on each of them.

Why a second layout: in the texture UVs, places often share the same spot, because the texture repeats or both halves of a model use one half of it. In a lightmap every place needs a spot of its own, or two places get one light.

> One name to know: the lightmap UVs are UV2 on this tab and **UV1 (lightmap)** over the canvas, the picture in the middle of the window. It is one set, counted from one here and from zero there. See [Words](words.md).

New here? The lesson [Make lightmap UVs for a model with LODs](lessons/uv2-transfer.md) goes through it once on your own model.

## When to use it

- The model does not move, takes baked light, and has no lightmap UVs yet. The first line of the tab then says "none".
- After a bake the model has black spots, light bleeding over edges, or patches of light from another place.
- The light on the model jumps when its LODs switch: each level was laid out in its own way.

You need something else when:

- the model should have LODs and has none yet: make them first in [LOD Gen](lod-gen.md);
- many models need lightmap UVs: turn on the step UV2 in [Prepare](prepare.md);
- the model moves: it takes its light from [light probes](light-probes.md) and needs no lightmap UVs.

For one simple mesh, Generate Lightmap UVs in Unity's import settings is often enough. This tab is for LODs that must fit each other, and for control over gaps and fineness.

## What you need first

1. The model stands in the scene and comes from an FBX of the project. Only a mesh of an FBX can be saved.
2. Every mesh has texture UVs (UV0). The new layout is built from their islands. A mesh without them has to be unwrapped in the 3D program.
3. The LODs have their texture UVs cut the same way as LOD0. Levels made in LOD Gen do.
4. To write into the FBX: the package FBX Exporter (`com.unity.formats.fbx`).
5. The project is in version control. Undo does not bring an FBX back.

## The short way

1. Select the model in the **Hierarchy** and open **Model > UV2 Transfer**.
2. Leave **Texels per meter** at 10 for now.
3. Press **Make Lightmap UVs**. The first time, the model may be reimported: a line under the button says so.
4. Look at the canvas. Press **LOD0**, **LOD1** over it: an island keeps its place and its colour.
5. Open **Check & Save** and read the first line of the box **Quality**. You want "Good for baking".
6. Press **Save UV2 into FBX**, then **Save All** in the question.
7. In Unity, mark the object as static (Contribute GI) and bake the light again. A lightmap baked before does not fit the new layout.

> Until step 6 the new UVs are only in memory. No file changes but the import settings of step 3, and closing Unity loses the UVs.

## Read the first line

It begins with "Lightmap UV (UV2, UV1 in the canvas)" and says where the lightmap UVs of the model are now:

- "none": there are none. Unity cannot bake light onto the model properly.
- "from the FBX": they are in the model's file, made in the 3D program or written by this tab.
- "from the mesh": the mesh has them, and it does not come from an FBX.
- "made by Unity at import": by Generate Lightmap UVs, for each LOD separately.
- "made here, not saved": this tab made them, and no file has them yet.
- "made here, saved in X_uv2data.asset": in a small file beside the FBX, the sidecar.
- "on the model until its next import, in no file": you tried them on the model and have not saved them.

## Choose how fine

**Texels per meter** says how many lightmap pixels the layout is made for on one meter of the surface. The line under it tells what comes out: "12.4 m² of surface, a layout of at least 64 px."

It does not make the bake finer. The bake takes its own number from Unity: Lightmap Resolution in the Lighting window, times Scale In Lightmap on the Mesh Renderer. What this setting decides is the gaps. They are counted in pixels of the layout, so if the bake gives the model fewer pixels than that, the gaps shrink and light bleeds between islands.

So the best value is the one your bake uses, as a rule Lightmap Resolution itself. If you do not know it: 5 to 20 for props, 1 to 5 for walls, ground and buildings.

## A model without a LODGroup

What the tab shows depends on what you selected:

- One mesh: the tab takes it at once. If it is a part of a larger object, **All N Meshes Under 'X'** takes that object whole (N is how many meshes it has).
- A parent with meshes under it: press **New UV2 Without LODGroup**. All its active meshes are taken as one model, collision meshes left out. The scene is not changed.
- Objects named `_LOD0`, `_LOD1` with nothing that switches them: press **Create LODGroup**. Then all of them get one layout. The button is off while a tab holds unsaved work on the model.

## Look at the new layout

The canvas shows the lightmap UVs. **Fill** under it chooses the colours:

- Islands: a colour for each island. It is the same colour on every LOD. Problems that were found are drawn on top, but not mirrored faces, which do no harm.
- Status: each island by how many of its faces are faulty. Small faults means up to 30 % of them, Bad means more. No place means that the island fitted nowhere and has no lightmap UVs.
- Island Match: one colour stands for one island of LOD0, so you see what each island of LOD1 was matched with.
- Validation: a colour for each kind of problem.
- None: only the lines.

With **Spot** on, point at an island to see it on the model in the Scene view. A double click brings the Scene view to it. **Scene preview** dresses the model in a checker: its squares should be about the same size everywhere. The other buttons are on the page [Window](window.md).

## Read the check

The box **Quality** on **Check & Save** looks at the LODs after LOD0. It says one of these:

- "Good for baking: …": every island found its place. Save.
- "Look before you bake: …": it lists what was found. Open the fold of that LOD to see how much of each mesh is touched.

What the bars mean for the bake:

- Not placed: part of the LOD found no island of LOD0. It gets wrong light. Usually its texture UVs are cut differently.
- Collapsed: a face has only one pixel or none. A dark or flat spot.
- Outside the square: its light is cut off or comes from elsewhere.
- Overlapping: two places show each other's light. "Not every overlap looked for" means that the check reached its limit of comparisons and stopped before the end, so there may be more. It happens where thousands of faces lie on one another or close together.
- Stretched: a face is far larger or smaller in the lightmap than its neighbours. Shadows look blurred or blocky there.
- Other density: a face gets far more or fewer pixels for its size than the rest of the mesh.
- Mirrored: no harm to a bake.

A model with one level has nothing to check here. Show its layout with **UV1** and choose Validation in **Fill**.

A few small faces on LOD2 are rarely seen. The same fault on a wall of LOD1 is. To find the place, tick the problem under **Show only in the canvas**, turn on **Spot** and point at what is left.

The mark **UV quality** over the canvas rates the layout you look at, LOD0 too, from 0 to 100. Green starts at 80, yellow at 60. Press it to see what took the marks away. It is a hint: a yellow mark for loose packing only costs room in the lightmap, a red one for overlap is a fault. A texture layout is often red, and that is normal: it may overlap.

## A model of many parts

With two meshes or more a list stands at the right of the canvas. As it comes, all meshes share one layout: right for a model that is one object.

- To see one mesh, click its name. Click again for all of them.
- To make the UVs of one mesh alone, click its name and press **Make Selected Only** under the main button. The other meshes keep the UVs they have. Meshes you select in the **Hierarchy** work too, when none is picked in the list. While all share one layout, the mesh is packed over the whole square and can lie over the others there: right for a try, or when only this mesh needs new UVs and gets a lightmap of its own.
- To give each mesh a layout over the whole square, tick **Atlas per mesh** and make the UVs again. It takes a lightmap for each mesh, and one mesh can be made again without the others. Good for a building of large pieces.
- To leave a mesh as it is, take its tick off: it keeps the UVs it has. Do this with **Atlas per mesh** on. In a shared layout the ticked meshes would be packed over the one left out.

The ticks say what a run works on, not what is saved. A save takes every mesh that has new UVs, ticked or not. When one mesh of the FBX stands in the model several times, the file keeps one layout for all its copies: the one made last.

## Keep the lightmap UVs of LOD0

If LOD0 was laid out for lightmaps by hand in the 3D program, the tab can give that layout to the other LODs:

1. Open **Fine-tuning** and switch off **Repack Islands**.
2. Press **Make Lightmap UVs**. LOD0 stays as it is, the others take its layout.

## Change a setting afterwards

Change it and press **Make Lightmap UVs** again: each run starts from the model's file, not from the last result. The line under the button says "The settings changed since" as long as the result is older than the settings. After **Make Selected Only** or ↻ it speaks of the mesh just made: the others keep what the settings before gave them.

A run begins by dropping the new UVs of the meshes it works on. Cancel it, and they are gone too if you had not saved them. The line then says "Cancelled: nothing new was made. The new UV2 made before, not saved, is gone too." Save first if the result before was good.

## Try a bake before you save

With the default way of saving you can bake once without touching the FBX:

1. Press **Try UV2 on the Model** on **Check & Save**.
2. Bake the light in Unity and look.
3. Good: press **Save UV2 into FBX**. Not good: press **Remove Saved UV2**.

The try also turns off Generate Lightmap UVs in the model's import settings, or Unity's own UVs would take the place of the new ones. **Remove Saved UV2** puts the import settings back as they were.

The next import of the model takes the tried UVs away. They are only on your computer, in the open editor: save them before you build the game. If you make one mesh again and try again, the other meshes keep the UVs you tried on them.

## Go back

- Not saved yet: **Discard New UV2**. If a run turned import settings off, it asks about them: **Put Them Back** or **Leave Them Off**.
- Saved beside the FBX, or tried on the model: **Remove Saved UV2**. It puts the import settings back too. First it asks, and names what goes, the unsaved work of other tabs included. While a file beside the FBX holds the UVs, the same button stands over the canvas.
- The UVs are gone, but import settings are still off: **Put Import Settings Back** on **Check & Save**. It is there only then, also after a restart of Unity.
- Written into the FBX: take the old file from version control. In a git project, **Get Version from main** at the bottom of the window puts the FBX of the branch main beside the new one, to compare.

## Controls

### Top of the tab

| Control | What it does |
|---|---|
| **Setup** | The page where you choose the model and the fineness and make the UVs. |
| **Check & Save** | The page that says if the result is good for a bake, and where you save it, try it or drop it. |
| **LODGroup** | The model the tab works on. Follows your selection in the Hierarchy. You can also drag a LODGroup here. If work on the model shown is not saved, it asks first. |

### Without a LODGroup

| Control | What it does |
|---|---|
| **New UV2 Without LODGroup** | Takes all active meshes under the selected object as one model. Changes nothing in the scene. |
| **Repeat the last LOD of parts that have fewer** | For **Create LODGroup** below it, when some parts have fewer levels than others. On: such a part shows its last level where it has no other. Off (default): it stays out of the LODGroup and is always drawn. |
| **Create LODGroup** | Makes a LODGroup from the names: `_LOD1` goes to level 1, a mesh of the same name without an ending to LOD0. If no name has a level in it, all meshes become LOD0. Meshes that are switched off go in too and are switched on. LODGroups below the selected object are replaced by the new one. Their meshes count as parts with the levels they have there, and the switch above decides about a part that has fewer than the others. Off while a tab holds unsaved work on the model. Ctrl+Z undoes it. |
| **LOD objects without a LODGroup** | Box with the objects found by their names and the level each one goes to. |
| **Without LODGroup** | Box that says how many meshes were taken as one model, or why the selected one cannot take lightmap UVs. |
| **All N Meshes Under 'X'** | There when you selected one mesh of a larger object. Takes all active meshes of that object as one model. If work on the model shown is not saved, it asks first. |

### Setup

| Control | What it does |
|---|---|
| **Texels per meter** | Lightmap pixels on a meter of surface that the layout is made for. Default 10, set in Project Settings. Set it to what your bake uses. Higher: a larger layout and narrower gaps on the model, slower to make. |
| **Resolution (px)** | Stands here instead when **Layout size from** in Fine-tuning is "A fixed resolution". The side of the layout, 256 by default. The line under it says how many texels per meter that is. |
| **Lightmap of each LOD** | Where the LODs after LOD0 take their light from. Belongs to this model only. |
| **Its own** | Default. Unity bakes every LOD into a place of its own. The safe choice. |
| **LOD0's** | Only LOD0 is baked, the others show its lightmap. Saves lightmap memory. Needs Bakery or a script that gives LOD0's lightmap to the others: Unity alone does not. |
| **Make Lightmap UVs** | Makes the layout from LOD0 and lays it on the other LODs, with the settings of Fine-tuning. A number after it, as in "(2 / 5)", says how many meshes are ticked in the list. You can go on using Unity meanwhile. |
| **Make Selected Only** | For a model of two meshes or more: makes the UVs of one mesh with its LODs, the others keep theirs. It takes the mesh you clicked in the list at the right, or the ones selected in the Hierarchy; its name stands on the button. Copies of the mesh take its UVs too. Off until a mesh is selected. While all share one layout, a mesh made alone can lie over the others: the line under the button says so. |
| **Save UV2 into FBX** | Writes the UVs into the model's FBX, of every mesh that has new ones, ticked or not. Asks first. It is the same save as **Overwrite FBX**, so it also writes what other tabs changed on this model. |
| **Save UV2 (Sidecar)** | Stands here instead when Sidecar UV2 Mode is on in Project Settings. Keeps the UVs in a file beside the FBX and puts them on the model at each import. Takes every mesh that has new ones, ticked or not. The FBX is not changed. |
| **Fine-tuning** | Fold with the five steps of the run and their settings, closed at first. The next two tables are about it. |
| **Experimental** | Fold with ways that are still being tried, all off. |

### Fine-tuning

For most models you never open it. The header says "(changed)" when a value inside is not the default.

| Control | What it does |
|---|---|
| **Defaults** | Puts every value of Fine-tuning back. The settings above it stay. |
| **Source LOD** | The level whose islands are used, LOD0 by default. Raise it only if LOD0 is broken or should be left out. |
| **LODs to work on** | For a model of one mesh: a tick for each level. An unticked level keeps the UVs it has. |
| **Check Texture UVs (UV0)** | Step 1. Counts the islands and the false seams, places where the UVs are cut in the mesh but lie together. Changes nothing. |
| **Join False Seams** | Step 2. Joins the UVs there, so an island is not split without need. |
| **Sort triangles first** | Puts the triangles in an order the graphics card reads faster. The shape stays the same. On by default. |
| **Separate Mirrored Halves** | Step 3. Halves of a model that lie on each other in the texture UVs become separate islands. Without it both halves would get one light. |
| **Separate halves by** | How far apart two islands on one spot of the texture UVs must stand on the model to count as two halves. "Best of three" (default) tries three distances and keeps the result with the fewest faults. "Island size" takes the distance from the size of each island: one try, so faster. |
| **Repack Islands** | Step 4. Packs the islands of LOD0 into the square without overlap. Switch it off to keep the lightmap UVs LOD0 already has. |
| **Transfer to LODs** | Step 5, and the button in it and on **Check & Save**. Lays the layout of LOD0 on the other LODs again, without making a new one. |

The last line of the fold says where the settings are kept. A model with a file beside its FBX, and every model in Sidecar UV2 Mode, keeps its own there from the next save on. For all others they stay on your computer, one set for the project.

### Fine-tuning: Repack Islands

| Control | What it does |
|---|---|
| **Layout size from** | "Texels per meter": the tab finds the size by the surface. "A fixed resolution": you give the size. |
| **Island spacing (px)** | Empty pixels between islands. Default 2. Raise it to 4 if light bleeds. Every pixel more leaves less room for the islands. |
| **Border spacing (px)** | Empty pixels at the edge of the square. Default 0: Unity adds a gap of its own around each object. Raise it if you put several layouts into one texture yourself. |
| **Packing** | Fold: how tightly and how long the islands are packed. |
| **Packing precision** | How much finer than a lightmap pixel the islands are placed. Default 4×. Higher: small islands get as many pixels for their size as large ones. Slower. |
| **Thorough packing** | Tries every place for every island. Tighter, slower. Works only with a **Packing precision** of 1×. |
| **Turn islands to fit** | Lets islands turn. Packs tighter. Off: each stands as in the texture UVs. |
| **Straighten islands** | Turns a slanted island upright before packing. Needs **Turn islands to fit**. Off: islands turn by quarter turns only. |
| **Largest island (px)** | An island longer than this is made smaller, so one huge island does not blow up the layout. 0 (default): no limit. |
| **Islands** | Fold: the size and shape of the islands before packing. |
| **Correct for texture shape** | For textures that are not square: gives the islands drawn for them their true proportions. Reads the size and tiling of the texture in the material. |
| **Even density** | Gives each island room by its size on the model, so the light is equally fine everywhere. Off: the islands keep the sizes of the texture UVs. |
| **Fix stretched islands** | Flattens stretched islands again, and keeps the new shape only where it is better. Needs **Even density**. |
| **Fix from a stretch of** | From what stretch an island is flattened again. Default 1.5. Lower: more islands, slower. |
| **Flattening steps** | How long each of them is worked on. Default 50. 100 to 200 for strongly twisted ones, and slower. |
| **Filled share** | How much of the square the islands are sized to fill. Default 0.75. Higher: larger islands, and a risk that all have to be made smaller to fit. Lower: room to spare. Needs **Even density**. |
| **Filtering** | Fold: room for the smoothing the graphics card does when it shows the lightmap. |
| **Extra pixel for filtering** | A pixel more around each island, so smoothing does not take a neighbour's light. On by default. |
| **Repack Only** | Packs LOD0 again and does nothing else. The other LODs keep the old layout until you press **Transfer to LODs**. |

### Experimental

All off. Try them one at a time on a model the default way does not handle.

| Control | What it does |
|---|---|
| **Cut narrow junctions** | Cuts an island in the shape of a T, an H or a frame at its narrow places, where that saves room. More seams in the light. |
| **Unfold mirrored halves** | Packs two mirrored halves that meet in one plane, like a table top, as one island. No seam in the middle. |
| **Sew cut pieces** | Packs a flat surface that was cut into pieces for the texture as one island. No seams at the cuts. |
| **Reverse UV** | Fold, only with a LODGroup: makes the layout on the simplest LOD and matches the finer ones to it. For models where Transfer to LODs fails. Its report is written to the Console. |
| **Prepare with Transfer** | On (default): the islands are first made by the five steps of Fine-tuning. Off: the lightmap UVs made last are taken. |
| **Details may overlap** | A detail may lie over the island under it and take its light, with no room of its own. |
| **Fill the square** | Tries larger islands with more space between them after packing, and keeps them if they fill the square better. |
| **Search distance** | How far from a detail its surface on the finer LOD is looked for, in units of the model. Default 0.05. Raise it when the LODs differ much in shape. |
| **Run Reverse UV** | Starts it. Replaces the lightmap UVs made here. Needs ticked meshes on two LODs. If the model must be reimported first and that would drop UVs you have not saved, it asks. |

### Check & Save

| Control | What it does |
|---|---|
| **Quality** | The verdict on the LODs after LOD0, and a fold for each. See "Read the check" above. |
| **LOD1** | Fold of one level: a bar for each mesh with the share that is placed and each problem found. |
| **Show only in the canvas** | Fold: tick problems, and the canvas draws only the faces that have them. |
| **Collapsed** | Shows faces with no size in the lightmap UVs. |
| **Outside the square** | Shows faces outside the square of the lightmap. |
| **Overlapping** | Shows faces of islands that lie on each other. |
| **Stretched** | Shows faces far larger or smaller in the lightmap than their neighbours. |
| **Other density** | Shows faces with far more or fewer pixels for their size than the rest. |
| **Mirrored** | Shows faces turned over against the texture UVs. |
| **Go to Setup** | Stands here while LOD0 has no lightmap UVs. Takes you to the page that makes them. |
| **Keep it or go back** | Box with the save button of **Setup** and the buttons below. |
| **Try UV2 on the Model** | Puts the UVs on the model until its next import, without a file. For a test bake. Turns off Generate Lightmap UVs in the import settings. Not there in Sidecar UV2 Mode: a save there does not touch the FBX anyway. |
| **Discard New UV2** | Drops the UVs that are not saved. The model shows its own again. If a run turned import settings off, it asks whether to put them back. |
| **Remove Saved UV2** | Takes the UVs made here out of the file beside the FBX, or off a model you tried them on, puts back the import settings turned off for them, and imports the model again. Asks first and names what goes. Collision and settings kept in that file stay. No Undo. |
| **Put Import Settings Back** | There only while import settings are off for UVs that are gone. Turns them on again as they were and imports the model again. Off while a tab holds unsaved work on the model. |

### Meshes

The list at the right of the canvas, for a model of two meshes or more. Up and Down move in it, Space ticks.

| Control | What it does |
|---|---|
| **Atlas per mesh** | On: each mesh with its LODs gets a layout of its own over the whole square, one lightmap for each. Off (default, set in Project Settings): all share one. |
| **All** | Ticks every mesh on every LOD. |
| **None** | Takes every tick off, so you can tick only what you need. |
| **LOD0** | Ticks or unticks this level of every mesh. A button for each level. |
| **All meshes** | Shows the whole model again after you looked at one mesh. |
| **Show its LODs** | The arrow before a mesh. It opens the levels of the mesh, each with a tick of its own. |
| **Work on this mesh** | The tick before a mesh. With it a run works on this mesh and its LODs. Without it the mesh keeps the UVs it has. A dash means that only some of its LODs are ticked: a click ticks them all. |
| **Work on this LOD** | The tick before one level of a mesh. Without it this level keeps the UVs it has. |
| **↻** | Makes this mesh again. While all share one layout, it offers to make the whole model instead: a mesh packed alone would lie over the others. To do that all the same, press **Make Selected Only**. |

A click on a name shows that mesh alone.

With Show Debug UI on in Project Settings > Mesh Lab the tab shows a few more controls, for reporting a fault: UV0 Analysis & Fix, Separate on every LOD and Advanced (debug).

## What is saved and where

- The scene: nothing. **Create LODGroup** is the exception, and you save the scene as usual.
- The import settings: before the first run Mesh Compression, Optimize Mesh and Weld Vertices are turned off, because they would change the vertices the UVs belong to. A save or a try turns off Generate Lightmap UVs too, so that Unity uses the new UVs and not its own. All four stand in the `.meta` file beside the FBX. Commit it together with the FBX. After a save leave them off: the tab says so then. What they were before is remembered until the UVs are in the FBX.
- **Save UV2 into FBX**: the FBX itself. Undo does not bring the old file back.
- **Save UV2 (Sidecar)**: a file with `_uv2data` at the end of its name, beside the FBX. Everybody who works on the project needs the file and Mesh Lab.
- **Try UV2 on the Model**: no file, only the import settings.

Which of the first two buttons stands there is decided by Sidecar UV2 Mode in Project Settings > Mesh Lab. It is off by default.

UVs that are not saved are lost without a question on Undo or Redo, on entering Play mode, and when Unity compiles changed scripts. After an Undo the window says what is gone. Closing Unity loses them too.

If you select another model, the window keeps this one until you decide, see [Window](window.md). If you take another model on this tab or close the window, you are asked first. Going to another tab does no harm.

## If something is off

- "No mesh is ticked in the list at the right." or "LOD0 is not ticked, and the layout is made from it.": press **All** in the list. For a model of one mesh the ticks are in Fine-tuning, **LODs to work on**.
- "1 of 3 meshes has no new UV2: Door_LOD2 (no texture UV (UV0))": that mesh was never unwrapped. Do it in the 3D program, or make the level again in LOD Gen.
- "… (no triangles)": that mesh is empty. Take its tick off or delete the object: there is nothing to unwrap.
- "… (no island of it matches LOD0)": the texture UVs of that level are cut differently or lie elsewhere. Make the level from LOD0 in LOD Gen, or try **Run Reverse UV**.
- "Not run. The model must first be reimported …": some meshes or some of their LODs are not ticked, and the reimport would drop their UVs. Press **All** in the list and run once. For a model of one mesh, tick every level in **LODs to work on** instead. After that you can make single meshes again.
- "Wait for … to finish, or cancel it": a run of this tab or other work of Mesh Lab is not over, a save for example. The buttons that change the model or save it are off until it ends. Its progress and **Cancel** are at the bottom of the window.
- "The new UV2 made before is still there and can be saved.", after the words of an error: the run failed and left the UVs of the run before as they were. Save them, or change what the error names and run again.
- "The new UV2 was dropped before it was saved.": you used Undo, or the model changed. Run again and save.
- "Not saved yet: …" in the tooltip of **Create LODGroup**, and the button is off: a tab holds work on this model that no file has. Save it, or drop it in that tab.
- "Not saved: 'X' does not come from a model file.": its mesh was made in Unity, so no FBX can take its UVs. Take its tick off, then save again. The other meshes are saved, its new UVs are not kept.
- "Import settings turned off for new UVs are still off: …": the UVs they were turned off for are gone. Press **Put Import Settings Back** on **Check & Save**.
- "Writing an FBX needs the package FBX Exporter": install it in the Package Manager, or turn on Sidecar UV2 Mode.
- "saved in X_uv2data.asset, not used while Sidecar UV2 Mode is off": the UVs are there, but Unity does not see them. Turn the mode on, or make the UVs again and save them into the FBX.
- The light looks wrong right after a save: the lightmap is still the old one. Bake again.
- The bake is as blurred as before: raise Lightmap Resolution in the Lighting window, or Scale In Lightmap on the object. **Texels per meter** does not do that.
- Light bleeds over edges: raise **Island spacing (px)** to 4, or set **Texels per meter** to what the bake uses.
- Unity bakes no light onto the model: it is not marked as static (Contribute GI), or its Mesh Renderer takes light from light probes and not from lightmaps.

## Good to know

- The layout is a square. With **Texels per meter** its side is a power of two from 64 to 4096 pixels.
- Islands come from the texture UVs. A surface cut into hundreds of small pieces there has as many seams in its light.
- A save into the FBX changes every scene that uses the model. Bake those scenes again too.
- The texture on the model does not change: the texture UVs stay as they are.
