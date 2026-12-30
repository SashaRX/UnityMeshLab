<!-- page tab=remesh_bake order=110 -->
# Remesh & Bake: make one light mesh out of a heavy model

Takes a model of many meshes and materials and builds one new mesh with one material that looks like it. The original is not changed: the result is saved as a new model beside it.

The tab makes a cast of the model. It lays a new surface over the original, takes away the triangles the shape does not need, gives the new mesh UVs (the flat map its textures lie on), and paints the look of the original onto new textures. That last step is called baking.

New here? Take the lesson [Make one light mesh out of a heavy model](lessons/remesh-bake.md).

## When to use it

- A building or a prop in the background is put together from many pieces and materials. Every material slot costs a draw call; the result has one.
- Parts run through each other or hide faces nobody sees. Here one new surface is built around all of it.
- Something far away can be a box or a rough block with its look in the texture.

Another tab is the right one when the model:

- keeps its UVs and materials and needs lighter copies: [LOD Gen](lod-gen.md)
- needs only lightmap UVs: [UV2 Transfer](uv2-transfer.md)
- needs a collider: [Collision](collision.md)
- has faults to repair: [Cleanup](cleanup.md)

Do not use it for glass, leaf cards and other see-through surfaces: the result is opaque. A character comes out as a statue, in the pose it stands in and without bones. Terrain is not read.

## What you need first

- **The model in the open scene.** Select its root in the **Hierarchy**: the object all its parts stand under. If you select one part, only that part is rebuilt. In a model with a LODGroup any part will do: the tab takes the whole model and reads LOD0.
- **Texture UVs (UV0) on every mesh and a material in every slot.** Meshes without them are left out, and after a run the tab names them. Meshes that are switched off, lower LODs and collision meshes are not read either.
- **The Built-in pipeline or URP.** In HDRP, or with another render pipeline, the buttons that run and save are off.
- **The package FBX Exporter**, to get an FBX. Without it the mesh is saved as a Unity asset, and the original's FBX cannot be replaced.

With nothing selected the tab says "No model selected", and its buttons are off: "Select a model in the Hierarchy first."

## The short way

1. Click the root of the model in the **Hierarchy** and open **Surface > Remesh & Bake**.
2. Read the line in the box **Original model**: "14 meshes, 120,000 triangles, 8.2 m across." Too few meshes? You selected a part.
3. Leave the settings as they are for the first run. Only read the line under **Voxel resolution**: "1 voxel = 6.4 cm: smaller details and gaps are lost."
4. Press **Run All Stages**. It takes from seconds to minutes. You can use other tabs meanwhile. **Cancel** stands in the strip at the bottom of the window and keeps the stages that were finished.
5. In the right column click the tile **Source**, then **Result**, and compare them in the canvas. **Textures** shows the new textures.
6. Press **Save as New Model**. The line under the button names the folder: a new one in `remesh` beside the original.
7. Press **Place in Scene**, or go on with **LOD Gen**, **UV2 Transfer** or **Collision**. The result has no LODs, no lightmap UVs and no collider yet.

> Until step 6 the result is only in memory. Play mode or a script change drops it without asking.

## Make the result better

Change a setting, then press **Bake** at the end of the stage **4 Bake**. It first runs the earlier stages that are out of date, and no others. **Run All Stages** reads the model again and makes everything anew. If the old result is not saved, the tab asks first: **Discard** lets it go.

- Details are round, gaps have closed up: raise **Voxel resolution**. It takes more time and memory.
- Railings, cables, handles or bolts are gone: in **1 Remesh** the line "Left out: 12 small parts, 3 thin parts." has a button **Show Parts**. Lower **Skip parts under** and **Skip rods under (voxels)**, or tick **Bake left-out parts** in **4 Bake** to keep them as a picture on the texture.
- Too many triangles: raise **Maximum error** in **2 Simplify**. Round places have become angular: lower it.
- The texture is blurred: raise **Texture size**. The whole model shares one texture.
- Magenta spots, "0.4% of the texture found no original (magenta).": raise **Search distance** in **4 Bake**. Repeat if spots stay.
- A wall wears colours of what stands behind it: lower **Search distance**.

To judge the shape alone, turn off **Baked colour** and **Baked normal map** in the right column.

## Make a box or a block for the distance

1. Set **Shape** to **Box per part** (one box around each mesh) or **Rough hull** (a blocky outline that keeps an L or T plan, a yard and roof steps).
2. Set **Texture size** to 512 or 1024: from far away more is not seen.
3. Press **Run All Stages** and look at the result from every side.
4. A side shows what stands across a yard: lower **Search depth** in **4 Bake**. A side is smeared: raise it. Then press **Bake**. The line "12% of the texture has nothing of the original behind it" is usual here.
5. Press **Save as New Model**. The tab does not put the block into the original's LODGroup: do that in the Inspector of the LODGroup.

## Bake the light in

For a model far away that never moves and whose light never changes.

1. Light the scene as it will be in the game. Bake its lightmaps first, if it has them.
2. Put the Scene view's camera where the player will look from: the shine is taken from there.
3. Set **Bake mode** to **Lit look** and press **Run All Stages**.

Light, shadows and reflections are now in one texture, and the material is unlit: the lights of the scene do not change it any more.

## Close the holes of an open model

Use it when walls have no thickness or the bottom is open, and the new surface comes out torn or hollow.

1. Open **1 Remesh**, tick **Close holes** and set **Method** to **Automatic**.
2. Press **Read Model**. It reads the model, puts the lids on and stops. The canvas turns to **Holes**.
3. Orange and purple are lids, cyan is the edge of a hole, red is a hole that could not be closed. Pick a red one in the list **Hole** to read why.
4. While a hole is open, **Remesh** stops with an error. Try another **Method**, or turn **Close holes** off.
5. Press **Bake** to run the rest.

The lids take their colour from the original next to them. A lid with nothing of it within the search distance comes out magenta: raise **Search distance** in **4 Bake**.

A lid nobody sees, such as the bottom of a house, only costs triangles. Click the tile **Simplified**, Shift-click the lid in the 3D view, press **Remove Picked Lids**, then **Bake**.

## Keep the parts separate

For doors, wheels and other parts that move or are switched on their own.

1. Tick **Keep hierarchy** in **1 Remesh**.
2. Lower **Texture size**: every part gets a material and a set of textures of its own, each of that size.
3. Press **Run All Stages**. The list **Part** in the right column picks the part whose textures and UVs you look at.

## Replace the original file

Only when every scene and prefab that uses the FBX should show the new mesh. There is no Undo: commit the project first.

1. Press **Replace Source FBX…**. A window counts what goes from the file: LOD levels, collision meshes, other objects, animations, saved UV2.
2. Press **Save All** there, or **Cancel**.

The textures, the material and a prefab go into the folder `remesh`, as with a new model. If the save stops after the FBX was replaced, the tab says so. The result is still there then: **Save as New Model** writes all of it into a folder of its own.

## Controls

### Original model

| Control | What it does |
|---|---|
| **Original model** | The model the new mesh is made from, and its size: meshes, triangles, metres across. Check here that you took the whole model. |
| **Source root** | The object that is rebuilt, with everything under it. It follows the selection in the Hierarchy; an object dragged into the field stays until the selection changes. While a result is not saved the tab stays with its model. |

### Main settings

| Control | What it does |
|---|---|
| **Main settings** | What decides the result most. For a first run the defaults will do. The rest stands in the four stages below. |
| **Shape** | What the new mesh is. Model surface (default) follows the original. Box per part and Rough hull are for the distance. The look comes from the original in all three. |
| **Voxel resolution** | How fine the new surface is: small cubes (voxels) along the longest side, 128 by default. Higher keeps smaller details and takes more memory and time. Lower is faster and rounder. Only for Model surface. |
| **Hull resolution** | How closely the block follows the outline, 24 by default. Lower gives a simpler block. Only for Rough hull. |
| **Hull triangles** | About how many triangles the block gets, 120 by default. More keeps smaller steps of the outline. Only for Rough hull. |
| **Stop at triangles** | Simplify stops as soon as the mesh is down to this many triangles. 0 (default): it goes on until Maximum error stops it. So a number here never gives fewer triangles than 0 does: for fewer, raise Maximum error. With Keep hierarchy it counts for each part. |
| **Texture size** | Width and height of each new texture, 2048 by default. Larger is sharper and takes more memory in the game. |
| **Bake mode** | Materials (default): colour, normals, metallic, occlusion and emission, lit by the game. Lit look: the model as the scene lights it now, in one texture with an unlit material. |
| **Reset All Settings** | Puts every setting of the tab back, the four stages' too. It asks first. Use it when the last model needed unusual settings: the same ones serve every model. Off while nothing is changed. |

### Run and result

| Control | What it does |
|---|---|
| **Run All Stages** | Reads the model again and makes everything from it: surface, fewer triangles, UVs, textures. The box with the result and the buttons below appears after it. |
| **Result of 'House'** | The new model as the last run made it, under the name of your model: triangles, vertices, size of the textures. (not saved) stands in the title until you save it. |
| **Normalize transform** | On (default): the saved model has position 0, rotation 0, scale 1 and the size it has in the scene now. Off: its root keeps the original's rotation and scale, as it always does with Keep hierarchy. |
| **Save as New Model** | Writes the result into a new folder. The original stays as it is. While a finished result is not saved, this is the main button of the tab. |
| **Replace Source FBX…** | Writes the result over the original's own FBX and removes everything else from that file. It asks first. Off when the original does not come from one FBX. |
| **Show in Project** | After a save: selects the saved prefab in the Project window. |
| **Place in Scene** | Puts the saved model where the original stands, and after Replace Source FBX also with the original's rotation and scale. Undo takes it out again. Both then stand in one place: switch one of them off to see the other. |
| **LOD Gen** | Places the saved model in the scene and opens LOD Gen on it, to make its lower LODs. |
| **UV2 Transfer** | The same for its lightmap UVs. |
| **Collision** | The same for its collider. |
| **FBX Export Settings…** | Opens Project Settings > Mesh Lab: whether FBX files are written as binary or as text. |

### 1 Remesh

Each stage is a closed fold. Its title says what it holds ("2,340 tris") or will do. "(settings changed)", "(an earlier stage changed)" or "(the model changed)" there means that the result was made before the change; "(of another model)", that you have selected another model since. Press the button of the stage to make it anew.

| Control | What it does |
|---|---|
| **Show Left-Out Meshes** | Selects the meshes the last run could not take. Give them UVs or a material and run again. Shown only when there are any. |
| **Show Parts** | Beside "Left out: …": paints the parts that were left out, as Show left-out parts does. |
| **Skip parts under** | Leaves out loose pieces smaller than this part of the model: bolts, handles, debris. 0.02 by default; the line under it says how much that is on your model. Higher gives a simpler mesh. 0 keeps everything. |
| **Skip rods under (voxels)** | Leaves out pipes, cables and railings thinner than this many voxels, 1 by default: the remesh would break them into crumbs. Flat sheets stay. To keep a rod, raise Voxel resolution or lower this. |
| **Show left-out parts** | Paints the original in the Scene view and in the view here: green is kept, orange is small, red is thin. In the Scene view grey is what is not read at all. It follows the two sliders above, before any run. |
| **Ignore LOD1 and lower** | On (default): leaves out meshes whose names end in _LOD1, _LOD2 and so on. Turn it off only when such a name is no lower LOD in your model. |
| **Keep hierarchy** | Rebuilds every mesh on its own and saves them as separate objects, each with its own material and textures. Off (default): one mesh, the cheapest to draw. |
| **Close holes** | Puts lids on open edges, so the model becomes solid. Every hole then has to be closed: one that cannot be stops the whole run, so press Read Model first and look at the holes. Not for Box per part, and not together with Two-sided shell. |
| **Method** | How a hole is closed. Flat lids. Curved lids: for round and saddle-shaped openings. Join two holes: a tunnel between them, needs exactly two hole numbers. Automatic: chooses for each hole; begin with it when there are many. |
| **All holes** | On (default): closes every hole. Off: only the ones you list. |
| **Hole numbers** | The holes to close, with commas: 0,1. The numbers stand in the list Hole after Read Model. |
| **Fine-tuning** | Settings that few models need; the rows down to Flatness tolerance are in it. Every stage has such a fold. (changed) in its title: something in it is not at its default. |
| **Defaults** | Beside a Fine-tuning: puts back only what is in that fold, at once. |
| **Fit to original** | On (default): moves the new surface onto the original's. Off: it keeps the steps of the voxels; faster and seldom wanted. |
| **Two-sided shell** | Gives open sheets a thin body of their own instead of treating the model as solid. For models that are mostly open sheets: cloth, single walls. |
| **Trim to original** | On (default): removes the back and the rim the remesh gives an open sheet. Turn it off to keep the thin body. |
| **Back sides** | Whether the back of a face is a surface too. As the materials show is right for most. Always: when a shader draws both sides without saying so. Never: only the fronts. |
| **Lids when joining fails** | Two holes that cannot be joined get a flat lid each. With Join two holes and Automatic. |
| **Lids over a corner** | Lets one lid bend along a line, for a hole that runs around a corner. |
| **Flatness tolerance** | How far the edge of a hole may be from flat and still get a flat lid, in the model's own units. Higher closes more uneven holes. |
| **Read Model** | Reads the meshes and textures, closes the holes and stops. Look at the holes and at what is left out before the long part. |
| **Remesh** | Builds the new surface. |

### 2 Simplify

**Even triangles**, **Keep folds** and **Remove small parts** stand in **Fine-tuning**.

| Control | What it does |
|---|---|
| **Simplify** | The button takes away triangles the shape does not need. The switch in the title turns the stage off: then every triangle of the remesh stays, which is a lot. |
| **Maximum error** | How far the surface may move, as a part of the model's longest side; 0.01 by default, and the line under it says it in centimetres. Higher gives fewer triangles and a coarser shape. |
| **Even triangles** | Off (default) spends triangles where the shape needs them. Light and Strong keep them alike in size, for surfaces that bend or are painted per vertex. |
| **Keep folds** | On (default): keeps the line where a surface folds back on itself, as at the edge of a thin sheet. |
| **Remove small parts** | Drops loose pieces smaller than the allowed error. Tick it when crumbs float around the result. |

### 3 Normals & UV

The rows from **Normal weighting** to **Best packing (slow)** stand in **Fine-tuning**. Those from **Island growth** to **Passes** are only for Standard.

| Control | What it does |
|---|---|
| **Hard edges** | Which edges look sharp in the light. At UV islands (default) is best with the baked normal map. By angle: where faces meet sharply. None: everything smooth. |
| **Hard over angle** | Faces that meet at more than this many degrees get a hard edge, 60 by default. Shown with the two choices that use an angle. |
| **Space between islands** | Pixels left free around each UV island, 8 by default. More keeps colours from bleeding over when the texture is seen from far; it leaves less room for detail. |
| **Unwrap method** | Standard (default): careful islands. Dense: fills the texture better and is faster, with more stretch; after Cancel it takes a few seconds to stop. |
| **Pack islands** | Only for Dense: whether the islands stay where they were cut or are packed again. Leave it on Automatic. |
| **Stretch limit** | Only for Dense: lower stretches less and makes more islands. 4.2 by default. |
| **Fewer islands** | On (default): tries two more ways to cut the mesh and keeps the one with fewer islands, which means fewer seams. It can take three times as long. Only for Standard. |
| **Merge islands** | Off at first. Joins neighbouring islands whose edges fit, for fewer seams. |
| **Normal weighting** | Which faces decide the shading of a smooth corner. Larger faces count more (default) keeps large flat faces flat. Sharper corners count more suits bevels. |
| **Normal smoothing** | Evens out the shading, 1 by default. Higher hides small dents of the remesh and softens the shape. |
| **Island growth** | Higher: fewer, larger islands that stretch more. 2 by default. |
| **Avoid bends** | Higher: flatter islands with less stretch, and more of them. 2 by default. |
| **Cut at hard edges** | How much islands prefer to end on hard edges, where a seam does not show. 4 by default; at 1000 they always do. |
| **Straight borders** | How much islands prefer straight borders, which pack closer. 6 by default. |
| **Compact islands** | How much islands prefer a compact shape to a long, thin one. 0.5 by default. |
| **Passes** | How often the islands are improved. More takes longer; past a few it changes little. |
| **Largest island area** | No island gets larger than this, in the model's own units squared. 0: no limit. |
| **Longest island border** | No island's border gets longer than this, in the model's own units. 0: no limit. |
| **Rotate islands** | On (default): islands are turned to fill the texture better. Turn it off when the direction of a pattern matters. |
| **Align to 4×4 blocks** | Starts islands on blocks of 4×4 pixels, so compressed textures bleed less at the borders. It packs a little looser. |
| **Best packing (slow)** | Tries every place for every island: a fuller texture for a much longer wait. For the last run. |
| **Unwrap** | Makes the UVs and the normals. Until then the canvas says Temporary UVs: a flat projection, only for looking. |

### 4 Bake

The rows from **Adapt search distance** to **Use the GPU** stand in **Fine-tuning**. The first two of them are only for Model surface.

| Control | What it does |
|---|---|
| **Search distance** | How far from the new surface the bake looks for the original, as a part of the model's size; 0.02 by default. Raise it when magenta spots stay; lower it when a wall takes colours from what stands behind it. |
| **Search depth** | The same for Box per part and Rough hull: how deep behind a face the bake looks, 0.1 by default. Deeper takes longer. |
| **Bake left-out parts** | Paints the small parts and rods that were left out onto the texture: bolts and railings stay visible as a picture. |
| **Vertex colour** | Copies the original's vertex colours (RGB) onto the new mesh, for shaders that read them. |
| **Vertex alpha** | Copies the original's vertex alpha, for shaders that use it as a mask. |
| **Bake AO** | Calculates the soft shadows in corners and gaps (ambient occlusion) for the occlusion texture. It adds minutes on large models. Off (default): the original's own occlusion map is copied. The rows down to With the material's AO show while it is on. |
| **AO rays** | Rays from each point, 64 by default. More is smoother and slower. |
| **AO radius (of size)** | How far away a surface still darkens another, as a part of the model's size; 0.2 by default. Too large: everything turns grey. Too small: only the tightest corners darken. |
| **AO ground plane** | The model stands on a ground that darkens it from below. |
| **AO darkness** | How dark the closed places get. Above 1 is darker. |
| **AO favours straight rays** | On (default): what stands straight in front of a surface darkens it more. Off: harder shadows. |
| **AO ignores distance** | On: anything within the radius darkens fully. Off (default): what is farther darkens less. |
| **AO ignores back faces** | On (default): a face seen from behind does not darken. Less false shadow on thin walls. |
| **AO uses normal map** | On (default): the bumps of the material's normal map darken too. |
| **AO ray offset (of size)** | How far off the surface a ray starts. Raise it when flat surfaces get dark spots. |
| **AO ground gap (of size)** | How far below the model the ground is. Shown with AO ground plane on. |
| **With the material's AO** | Multiplies the calculated AO by the original's own occlusion map, to keep what is painted there. |
| **Adapt search distance** | On (default): measures how far the original is at each place and looks that far, up to 8 times the distance above. |
| **Smooth directions** | Evens out the directions the bake looks in, 2 by default. Raise it when straight lines come out wavy. |
| **Samples per pixel** | How many looks at the original make one pixel, 4 by default. More gives smoother edges and fine patterns and takes that much longer. |
| **Extra bleed (px)** | How far the colour of an island is spread past its border, 64 by default. It hides seams when the texture is seen small. |
| **Tint by vertex colour** | On (default): multiplies the colour by the original's vertex colour. Turn it off when the original's shader ignores vertex colour. |
| **Use the GPU** | On (default): bakes on the graphics card, several times faster on large textures. Turn it off if the driver gives trouble. |
| **Bake** | Makes the textures. Press it after any change: the earlier stages that are out of date run first. |

### The right column

| Control | What it does |
|---|---|
| **Stages** | Shows the five tiles. A click on a tile shows that stage in the canvas. Green is ready, amber is out of date, blue is being made. Grey is not made yet and cannot be clicked. |
| **Source** | The original, as the tab reads it. |
| **Holes** | The holes of the original and the lids that close them. |
| **Remeshed** | The new surface, before its triangles are reduced. |
| **Simplified** | The same with its triangles reduced. |
| **Result** | The finished mesh with its UVs and textures. |
| **Textures** | Shows the baked textures in place of the tiles. |
| **Texture** | Which one: Base color, Normal, Metallic and smoothness, Occlusion (AO) or Emission. |
| **Part** | With Keep hierarchy: the part whose textures, UVs and numbers are shown. |
| **Show 3D** | Turns the canvas from the UVs to the model. |
| **Baked colour** | Off shows the plain shape, to judge the mesh itself. |
| **Baked normal map** | Off shows only what the triangles give. |
| **Show search distance** | On the tile Result, with Shape at Model surface: orange is where the bake starts to look, blue is where it stops. The original has to lie between the two. |
| **Show trimmed faces** | On the tile Remeshed: green stays; red, the back of a sheet, and orange, its rim, were removed by Trim to original. |
| **Read Again** | Reads the original once more, after "The original cannot be shown". |
| **Faces shown** | On the tile Holes: everything, the original only, or the lids only. |
| **Find hole** | Lists only the holes with these letters: a mesh's name or a hole's number. |
| **Only holes not closed** | Lists only the holes no lid could be made for. |
| **Hole** | The hole to mark in the canvas. The two arrow buttons under it go to the hole before and the next one. |
| **Show lids** | On the tile Simplified, after Close holes: purple is a lid, orange is part lid and part original, yellow is picked. |
| **Largest lid (m²)** | The area up to which Pick Lids by Area takes lids, in square metres of the scene, at the size the model had when it was read. At 0 it takes none. |
| **Pick Lids by Area** | Picks every lid up to that area. One lid: Shift-click it in the 3D view. |
| **Pick All Lids** | Picks every face that is wholly lid. |
| **Clear Pick** | Picks nothing. |
| **Remove Picked Lids** | Opens the picked holes again in the new mesh, to save triangles nobody sees. Press Bake after it. |
| **Put Lids Back** | Brings the removed lids back, until Simplify runs again. |

## What is saved and where

**Save as New Model** writes a new folder beside the original: `remesh/<Name>_Remesh`. In it:

- `<Name>.fbx`: the mesh `<Name>_LOD0`
- `<Name>.prefab`: the model with its material, ready to place
- `<Name>.mat`: the material (Standard, or Lit in URP; an unlit one for Lit look)
- `BaseColor.png`, `Normal.png`, `MetallicSmoothness.png`, `Occlusion.png`, and `Emission.exr` when the original emits light

With **Keep hierarchy** every part has its own material and textures, with its name in front. A second save makes a folder with a number; the line under the button names it beforehand. If the original has no folder of its own under Assets, the tab asks for one.

- The scene does not change. The new model comes into it only by **Place in Scene** or one of the three buttons that open the next tab.
- Undo takes the placed model out. It does not delete files: delete the folder. A replaced FBX comes back only from version control.
- Another tab, or a click on a part of the original, changes nothing. A click on another model keeps the result too: a line under the tabs says "Not saved: the remeshed model (Remesh & Bake). 'House' stays until you decide." **Go Back** selects the original again. **Work on** drops the result.
- Closing the window asks first. Save keeps the window open, so that you can save the result here; Discard loses it.
- The settings are kept on your computer, one set for every model.

## If something is off

- **"Select a model in the Hierarchy first."** What you selected has no mesh: a light or an empty object. Select the model in the scene.
- **The tab stays with the old model.** Its result is not saved. Save it, or press **Work on** in the line under the tabs.
- **"3 of 14 meshes were left out: Roof (no UV0), Door (empty material slot)."** Press **Show Left-Out Meshes**. Put a material into the empty slot, or give the mesh UVs in a 3D editor, and run again. "over 512 MiB of textures": rebuild the model in smaller groups.
- **"The model has no mesh to remesh: every one is switched off, a lower LOD or a collision mesh."** Switch the objects on. If the names end in _LOD1 and are no LODs, turn off **Ignore LOD1 and lower**.
- **"Every part is under the size limits, so nothing is left to remesh."** Lower **Skip parts under** and **Skip rods under (voxels)**. The same helps with "The remesh came out empty.", or raise **Voxel resolution**.
- **"The new surface needs more than five million triangles. Lower 'Voxel resolution'."** The cubes are too small for this model. With **Shape** at Rough hull the message names **Hull resolution**.
- **"The new surface came out empty. Raise 'Voxel resolution'."** The cubes are too large for this model, and nothing of it was left. With **Shape** at Rough hull the message names **Hull resolution**.
- **"The islands do not fit into one texture. Lower 'Space between islands' in Normals & UV, or take a larger 'Texture size'."** Do one of the two and press **Bake**.
- **"12% of the texture has nothing of the original behind it and takes the colour beside it."** Usual for a box or a hull: a corner of the box has nothing behind it. If a whole side is smeared, raise **Search depth** and press **Bake**.
- **"House.fbx is replaced by the new model already, but the save did not finish: …"** The result is still in memory. Press **Save as New Model**. The old file comes back only from version control.
- **"2 notes on meshes and materials: see the Console."** Something of a material could not be baked as it is: transparency, detail maps, a shader of your own. Compare the colours before you save.
- **"The original model is no longer in the scene, and a lit bake reads the light around it."** Lit look needs the original where it stands. Select it and press **Run All Stages**.
- **"Mesh Lab's library for this system is missing or does not fit this version of the package."** Update the package and restart Unity. If the message also names 'Unwrap method', only Dense is affected: set **Unwrap method** to Standard and go on.
- **"Remesh & Bake makes materials for the Built-in Render Pipeline and URP only."** The project uses another render pipeline, so the buttons that run and save are off.

## Good to know

- What is smaller than a voxel is lost or melts together. A long model gets coarser voxels than a short one with the same **Voxel resolution**.
- With a box or a hull the alpha of `BaseColor.png` is 0 where nothing of the model stands behind the face. A shader that clips by alpha cuts the box to the outline of the model.
