<!-- page tab=vertex_color_baking order=100 -->
# Baking: bake shading or colour into a model

Takes a model in the scene and writes soft shadows, colours or the scene's light into the points of its meshes, or into a texture. It also saves copies of a model in other colours.

First time here? Take the lesson [Bake soft shadows into a prop](lessons/baking.md).

## When to use it

- A prop looks flat: its corners and gaps are as bright as the rest. Bake **ambient occlusion** (AO), the soft shadow of places that are closed in.
- A shader needs a mask in the vertex colours: dirt from the ground up, moss on top, a tint per plank.
- You need one model in several colours without a material for each.
- A model needs an occlusion map of its own, taken from a more detailed one.

Another tab or tool is the right one for:

- a new mesh with new UVs and all its textures: [Remesh & Bake](remesh-bake.md)
- the light of a whole level: that is Unity's Lighting window, and [UV2 Transfer](uv2-transfer.md) makes the UVs it needs

Make LOD levels ([LOD Gen](lod-gen.md)) before you bake: then every level gets the shading.

## Vertices or a texture

The first choice on the tab is where the result goes.

- **Vertices**: a value in every point of the mesh (see vertex colour in [Words](words.md)). No texture is needed. The detail is as fine as the mesh: a wall of two triangles has only its corners, so nothing in its middle can turn dark.
- **Textures**: an image laid out in the model's UVs. The detail depends on its size, not on the mesh. The model needs UVs without overlaps, and you put the texture into the material yourself.

> Your material has to read the result. Unity's own Lit and Standard materials do not show vertex colours. Before you bake into **Vertices**, find out which channel your shader reads. If it reads none, choose **Textures**.

## What you need first

- The model in an open scene, selected in the **Hierarchy**: an object with a mesh, or one with a LODGroup (the Unity component that holds LOD levels).
- For a room, a group of props or a model of several meshes without a LODGroup: **Hierarchy Mode** on, and their parent selected.
- For **Textures**: UVs in the set your material reads.
- To save into the FBX: the package FBX Exporter (`com.unity.formats.fbx`).

Until a model is there the tab says "No model selected". Skinned meshes, the ones that move with bones, are not taken. Select a character, and the tab says "This model cannot be baked" and why, or goes on showing the model you had before.

## The short way

Soft shadows in the vertex colours of one model:

1. Select the model in the **Hierarchy**.
2. Open **Surface**, then **Baking**. Leave **Vertices** and **AO** pressed.
3. In **Target** choose the channel your shader reads. At first it is R of the vertex colours.
4. Press **Bake Vertex AO**. The Scene view shows the result in grey instead of the materials: white is open, black is closed in.
5. Too weak or too strong? Move **Contrast** and **Brightness** under Adjust. That needs no new bake.
6. Press **Overwrite FBX** at the bottom, then **Save All** in the window that opens. What the preview shows is what is written.

**Apply (Not Saved)** is not needed for the save. It is there to see the result under your own materials first.

## Get the shading right

Judge it on the canvas of the window or in Unity's Scene view: the preview stands in both. **Wire** and **Borders** under the canvas take the lines off. The preview steps aside while another tab is open or the scene is saved, and comes back by itself. After **Hide** or **Apply (Not Saved)** it is off until you bake again or turn **Show on Model** on.

- Everything is grey: **Radius** is too large. Every wall reaches every other.
- Only the tightest corners are dark: **Radius** is too small. It follows the size of the model until you set it; **Auto** gives that back.
- The shading is spotty: take more **Rays**, or raise **Smooth Along Surface**.
- The bottom is dark, but the object hangs or stands on a wall: turn **Ground Plane** off.
- Whole faces are black beside open ones: raise **Fix Black Faces**.
- To see the other levels, press **LOD1** and so on over the canvas: the Scene view follows.

When you change a setting of the box Bake, the result says "The settings changed since this bake: bake again to use them." The settings under Adjust work at once.

## Shade a room or a group of props

1. Turn **Hierarchy Mode** on and select the parent of the objects. Every visible mesh under it is listed under **Meshes**.
2. Untick what should stay as it is.
3. Press **Bake Vertex AO**. The objects shade each other. Unticked meshes close by shade them too.
4. One mesh came out wrong? Change a setting and press **Rebake** in its row. The others keep their result.
5. In **FBX Files**, in the box Show and Apply, untick the files a save must not touch. Then press **Overwrite FBX**.

LOD levels are not told apart in this mode. For a model with a LODGroup, turn it off.

## Bake how thin a model is

A shader uses it for light that shines through leaves or wax. Set **Bake Type** to Thickness and bake as above: white is thin, black is thick.

## Colour a model with layers

Press **Vertices**, then **Colours**. The colours are made of layers, as in an image editor: the top one lies over the others. The model keeps its look until your first change.

1. The stack starts with one layer, Solid. Change its **Colour** in the box Layer: the model takes it in the Scene view.
2. **Add Layer** puts another over it. **Fill** says what it lays on.
3. **Add Mask** keeps the layer to a part of the model.
4. **Blend** and **Opacity** mix it with what is under it.
5. **Overwrite FBX** saves the colours.

What **Fill** can be:

- Solid: one colour.
- Ramp: a gradient over the model. Choose it for the first layer, and you have a mask that is black at the bottom and white at the top.
- Palette: a colour from your list for each piece, submesh or mesh. This is how each plank gets a tint of its own.
- Existing: the colours the mesh has now.
- Lighting: the light of the scene at each point.

For a mask in one channel, leave only its letter pressed in **Writes**: the other channels stay as they are.

Example, moss on what faces up:

1. **Add Layer** and make its **Colour** green.
2. **Add Mask**, and set its **Field** to Facing. The direction is up already, and the walls of the model stay free.
3. Open **Shape** under the mask and set **Softness** to 0.2: the border of the moss blends. **Edge** stands at 0.8. A lower one lets the moss climb onto slopes.

> A model that has vertex colours starts with them: **Start from Existing** is on and the first layer multiplies. So a baked occlusion is not lost by itself. If the tab says "These meshes already have vertex colours", look at what it is about to replace.

You can apply, save and go on with the layers as often as you like. A stack that starts from the existing colours is always worked out from the ones the meshes had before it, also after a restart of Unity. The tab then says "These meshes already hold this stack's result."

## Save a model in other colours

Each variant becomes an FBX of its own beside the model's.

1. Select the model in the scene. If it is an instance of a prefab, each variant gets a prefab too.
2. Press **Vertices**, then **Colours**. In **Variants** press **Add Colour Variant** for each colour. Give it a name and a colour. **Add Stack as Variant** keeps the whole stack instead.
3. **Edit** opens a variant in the stack above. **Close** brings the model's own stack back. Press it before **Overwrite FBX**: while a variant is open, a save puts its colours into the model's own FBX.
4. Press **Export Variants**. A model Crate.fbx with a variant Red gives Crate_Red.fbx, and for a prefab a Prefab Variant that shows it.
5. For a prefab the box Prefab Variants then offers to put a variant in place of the instances you had selected. **Keep the Scene as It Is** closes the offer.

The export does not change the model's own FBX.

> If a variant's FBX or prefab is there already, a window asks which to replace. A prefab is replaced whole: what you added to it by hand, a component or a changed value, is gone.

## Bake an occlusion texture

1. Press **Textures**, then **AO**.
2. **Bake Into**: the LOD that gets the texture, or All LODs for a texture each. The choice is there only for a model with several levels.
3. **Target UV**: the set your material reads the texture with. For most materials that is UV0.
4. **Bake From**: leave it empty to shade the model by itself. Or drag in a more detailed model that stands in the same place in the scene.
5. Press **Bake Texture AO**. The canvas shows the texture on the model.
6. Press **Save AO TGA** and choose a place in the project.
7. Put the file into the Occlusion slot of the material. **Show in Project** finds it. The tab changes no material.

To put it into one texture with other masks, go on to [Texture Packer](texture-packer.md).

## Bake the scene's light into a texture

For far copies and unlit materials: the texture holds the model's colours together with light and shadow. Press **Textures**, then **Lighting**, **Bake Texture Lighting** and **Save Lit TGA**. Put the file into the colour slot of an unlit material.

The light is then fixed. If the lamps move, bake again.

## Controls

### The parts of the tab

| Control | What it does |
|---|---|
| **Vertices** | Bakes into the points of the meshes. No texture is needed. |
| **Textures** | Bakes into a texture laid out in the model's own UVs. |
| **AO** | Soft shadows in corners and gaps. Under Vertices also how thin the model is. |
| **Colours** | Vertex colours made of layers, and the model's colour variants. |
| **Lighting** | The model as the scene lights it, as a texture. |
| **Hide** | Takes the preview off: the Scene view shows the model's materials again. The result stays. |
| **Hierarchy Mode** | Off: works on the selected model. On: works on every visible mesh under the selected object. With a result that is not saved it asks before it switches, for that result would be lost. |
| **Bake** | The settings of a bake. |
| **Result** | What the last bake or the stack came to, and whether it is saved. |
| **Adjust** | Changes a baked result at once, without a new bake. |
| **Show and Apply** | Shows a baked result on the model and tries it in the meshes, before you save it. |

### Meshes (Hierarchy Mode)

A tick means the mesh is baked, painted and saved. A click on a name selects the object; the list stays.

| Control | What it does |
|---|---|
| **Meshes** | The meshes under the selected object. Closed, it says how many are ticked. |
| **All**, **None** | Ticks every mesh, or unticks every one. |
| **Invert** | In this list: ticks what is left out and unticks the rest. In the Shape of a layer: turns 1 into 0 and 0 into 1. |
| **Rows** | How many rows the lists show before they scroll. |
| **Bake Alone**, **Rebake** | Bakes this one mesh by the settings of the box Bake. The others keep their result. Rebake stands where the mesh has a result already. |
| **FBX Files** | A tick for each file the meshes come from: only the ticked ones are written by **Overwrite FBX**. It stands in the box Show and Apply, in Colours in the box Result. |

### Bake

These settings stand under AO, in Vertices and in Textures. Where the default differs, both are given.

| Control | What it does |
|---|---|
| **Bake Type** | Vertices only. Ambient Occlusion: white in the open, black in a crevice. Thickness: white where the model is thin. |
| **Target** | Vertices only. The channel that takes the result; the others stay. RGB writes one value into all three. UV0 and UV1 hold the layout of the textures and of the lightmap: do not write there while the model needs them. |
| **Radius** | How far away a surface can still darken another. Larger: softer and wider shadows, up to all grey. Vertices: in metres, a fifth of the model's diagonal at first, for Thickness its shortest side. Textures: a part of the model's size, 0.2. |
| **Auto** | Lets the radius follow the size of the model again. |
| **Rays** | How many directions are looked in from each point. More: smoother and slower. Vertices 256, Textures 64. |
| **Ground Plane** | The model stands on a ground that darkens it from below. Off for what hangs. On in Vertices, off in Textures. |
| **Fine-tuning** | What rarely needs a change. (changed) after the title says something in it is not at its default. |
| **Defaults** | Puts the values under Fine-tuning back. |
| **Bake Vertex AO** | Bakes and shows the result on the model. Nothing is saved yet. |
| **Load from Mesh** | Takes the values already in the target channel as the result, to adjust them and save them again. |

### Bake: Fine-tuning

With **Bake Type** at Thickness only the first four stand here, and **Ground Plane** is not in the box above.

| Control | What it does |
|---|---|
| **Device** | GPU: fast. CPU: slower, works on every machine. Both give the same result. |
| **Darkness** | How dark closed places get. It takes a new bake; **Contrast** under Adjust does not. |
| **Favour Straight Rays** | On: what stands straight in front darkens more than what stands to the side, as with real light. Off: every direction counts the same. |
| **Ignore Distance** | On: everything within the radius darkens fully. Off: farther things darken less. |
| **Ignore Back Faces** | A face seen from behind does not darken. Turn it off for one-sided planes that should cast shadow both ways. |
| **Ground Offset** | How far under the model's lowest point the ground is. Vertices: in metres. Textures: a part of the model's size. |
| **Shadow From** | Vertices only. This Object's Meshes Too: other meshes close by darken what you bake, if they stand under the same LODGroup or prefab. For a mesh in neither of them, and in Hierarchy Mode, under the same top object of the scene. The Baked Meshes: only what you bake does. |
| **Nearby Within** | Vertices only. Which meshes count as near: within this many times the size of the baked mesh, never farther than the radius. |
| **Colliders Cast Too** | Vertices only. Collision meshes darken too, each in place of the mesh it belongs to. |

### Adjust

The smoothing settings also stand under the Blur folds of the layers. The finer ones, from **Surface Strength** to **Cross UV Seams** and from **Space Strength** to **Space Radius**, show only while the number of times above them is over 0.

| Control | What it does |
|---|---|
| **Brightness** | Above 0 lighter, below 0 darker. |
| **Contrast** | Above 1 darks and lights drift apart, below 1 the result is flatter. |
| **Smooth Along Surface** | Smooths from point to point along the surface, this many times. 0: off. |
| **Surface Strength** | How much each of these times changes. |
| **Cross Hard Edges** | Off: the smoothing stops at hard edges. |
| **Cross UV Seams** | Off: the smoothing stops at the borders of UV islands. |
| **Smooth in Space** | Smooths over everything close by, also between pieces that do not touch. 0: off. |
| **Space Strength** | How much each of these times changes. |
| **Space Radius** | How far around a point that smoothing reaches, in metres. |
| **Fix Black Faces** | Lightens faces that turned black because one of their corners is buried in another mesh. Not there for a baked thickness, where black means thick. |
| **Match LODs** | Every lower LOD takes the values LOD0 has at the same place, so nothing jumps when the levels switch. The stack of layers has the same setting. Not there in Hierarchy Mode. |
| **Reset** | Puts every adjustment back. |

### Show and Apply

| Control | What it does |
|---|---|
| **Show on Model** | Shows the result on the model instead of its materials, on the canvas and in the Scene view. Nothing is written. |
| **Only a Part of the Model** | Limits Apply and Overwrite FBX to a part. Closed, it says to what. |
| **Selected Object Only** | Only the object selected in the Hierarchy is written. |
| **One Submesh Only** | Only the part of it under one material is written. The mesh goes on counting as not saved. |
| **Submesh** | Which part, in the order of the object's materials. |
| **Apply (Not Saved)** | Writes the result into the meshes in memory, to see it under your materials. Undo takes it back. It is lost when the model is imported again. |
| **Clear** | Drops the result. What was applied or saved stays. |

### Colours: Stack

The tick before a layer turns it on or off. A click on its name opens it in the box Layer.

| Control | What it does |
|---|---|
| **Stack** | The layers. With a variant open, its name stands in the title. |
| **Back to the Model's Stack** | Closes the variant that is open. It keeps its changes. |
| **Start from Existing** | On: the layers lie over the colours the meshes have. Off: over the base colour. |
| **Base Colour** | The colour under the first layer. |
| **▲**, **▼** | Moves the layer up or down in the stack. |
| **−** | Removes what stands in its row: a layer, a colour of the palette, a variant. The files of a variant stay. Ctrl+Z does not bring back what was removed. |
| **Add Layer** | A new layer on top, white at first. |
| **Duplicate** | A copy of the chosen layer over it. |
| **Blur the Result** | Smooths the colours after the last layer. |

### Colours: Layer

| Control | What it does |
|---|---|
| **Layer** | The settings of the layer chosen in the stack. |
| **Name** | Its name in the stack. |
| **Blend** | How it mixes with the colour under it. Multiply darkens and keeps what is there; Normal covers it. |
| **Opacity** | How much of the layer is laid on. |
| **Writes** | The channels it may change. |
| **R**, **G**, **B**, **A** | One channel each. Leave only one pressed to make a mask in it and keep the rest. |
| **Fill** | What the layer lays on: Solid, Ramp, Palette, Existing or Lighting. |
| **Colour** | The colour of a solid layer, or one of the palette. |
| **Ramp** | The gradient: its left end is for 0, its right end for 1. Its Mode Fixed gives bands with hard edges. |
| **By** | What gets a palette colour of its own: each piece of a mesh (Piece), each submesh or each mesh. |
| **Seed** | Another number deals the random values anew. |
| **Add Colour** | One more colour in the palette. |
| **Light** | What the Lighting fill adds up. |
| **Direct** | Realtime and mixed lamps with their shadows. |
| **Ambient** | The scene's ambient light. |
| **Probes** | The light probes at the object. Use it instead of Ambient where the scene has probes. |
| **Lightmap** | The baked lightmap, for objects that have one. |
| **Exposure** | Multiplies the light. 1 keeps it as it is. |
| **Read Lights Again** | Press it after you changed the lamps or baked the scene. |
| **Submeshes** | Only these material slots, such as 0, 2. Empty: all of them. |
| **Blur the Fill** | Smooths the layer's colour. |
| **Blur the Mask** | Smooths the edge of the mask. |

### Colours: masks and gradients

A mask, and a Ramp fill, read a field: a value from 0 to 1 in every point.

| Control | What it does |
|---|---|
| **Add Mask** | Keeps the layer to a part of the model. A new one takes the upper half. |
| **Mask 1** | One mask. Several join, one under the other. |
| **On** | The mask counts. |
| **Join** | How it joins the masks above it: Multiply keeps where both are, Max where either is, Min the lesser, Subtract cuts it out. |
| **Remove Mask 1** | Takes the mask away. |
| **Field** | What the value is read from: see the list under the table. |
| **Direction** | Linear and Facing: the direction, in the model's own axes. 0, 1, 0 is up. |
| **Axis** | Radial: the axis the distance is measured from. |
| **Centre** | Radial and Spherical: the middle, as a part of the model's box. 0.5 is its middle. |
| **Frequency** | Noise: larger gives finer spots. |
| **Octaves** | Noise: how many times finer noise is added. |
| **Roughness** | Noise: how strong the finer noise is. |
| **Channel** | Channel: the colour or UV component that is read. |
| **Shape** | What is made of the field: a hard edge, a band, stripes. |
| **In Range** | The part of the field that is stretched to 0–1. |
| **Pattern** | Once, or stripes over the model. In Mirrored Stripes every other one runs backwards. |
| **Times** | How many stripes. |
| **Cut** | Smooth keeps the gradient. Step: all or nothing at an edge. Window: only a band. |
| **Edge** | Where the step is: 0.5 at first, 0.8 for the field Facing. |
| **From**, **To** | Where the band starts and ends. |
| **Softness** | How wide the cut blends. 0 is a hard edge. |

The fields:

- Linear: across the model along a direction, 0 on one side, 1 on the other.
- Radial, Spherical: the distance from an axis or from a point.
- Noise: random spots.
- Piece: one random value for each piece of a mesh that touches nothing else, the same on every LOD.
- Submesh: by the number of the material slot.
- Channel: a colour or a UV the mesh already has.
- Facing: 1 where the surface faces the direction, 0.5 where it stands along it (a wall, for the direction up), 0 where it faces away.

### Colours: Variants

| Control | What it does |
|---|---|
| **Variants** | The same model in other colours. In a row: the name, the colour, the buttons. A name takes letters, digits and underscore. |
| **Edit**, **Close** | Opens the variant in the stack above, and closes it. While it is open, the preview, **Apply (Not Saved)** and **Overwrite FBX** use its colours, and a warning in the box Stack says so. |
| **Add Stack as Variant** | Keeps a copy of the stack as a variant. |
| **Add Colour Variant** | A variant of one plain colour. |
| **Export Variants** | Writes each variant as an FBX beside the model's. Asks before it replaces an FBX or a prefab. |
| **Prefab Variants** | The prefabs just saved. The box appears after an export of a prefab's variants. |
| **Use Variant** | One button for each prefab, with its name on it: "Use Crate_Red on 1 Instance". Puts that prefab in place of the instances you had selected. Their place, name and changes stay. Undo puts the old ones back. |
| **Keep the Scene as It Is** | Closes the offer. The variants stay in the project. |

### Textures

| Control | What it does |
|---|---|
| **Bake Into** | The LOD that gets a texture, or All LODs. The LOD buttons over the canvas are the same choice. |
| **Target UV** | The UVs the texture is laid out in: the ones the material reads it with. |
| **Texture Size** | Width and height in pixels. 512 at first. |
| **Bake From** | The model whose shading or lit look is taken. It must be visible in the scene and stand in the same place. Empty: the selected model, all of its LODGroup or prefab. For a mesh in neither of them, and in Hierarchy Mode: everything under its top object. |
| **Bake Texture AO**, **Bake Texture Lighting** | Bakes the texture. Nothing is saved yet. A texture baked before for the same object is replaced: save it first if you want to keep it. The textures of other objects and LODs stay in the list. |
| **Texture** | Which of the baked textures is shown. (not saved) stands after its name until you save it. |
| **Save AO TGA** | Saves the texture shown, set up as a mask. |
| **Save Lit TGA** | Saves the texture shown, set up as a colour texture. |
| **Show in Project** | Finds the saved file. |

### Textures: Fine-tuning

| Control | What it does |
|---|---|
| **Source LOD0 Only** | Only LOD0 of the source is read. |
| **Source Normal Map** | The bumps of the material's normal map darken too. |
| **Ray Offset (of size)** | Raise it when flat surfaces get dark spots. |
| **Multiply by Its AO Map** | The occlusion map the material already has darkens the result too. |
| **Projection (of size)** | How far from the surface the source is looked for. Raise it when texels find no source, lower it when a wrong part shows up. |
| **Samples per Texel** | How many times each pixel is measured. More: smoother edges, slower. |
| **Padding (px)** | Pixels added around each UV island, so that no dark line shows at its border from afar. |
| **Dilation (px)** | Spreads the colour this many pixels more into the empty space. |

(of size) means a part of the model's size: 0.2 is a fifth of it.

## What is saved and where

- A baked result is only in the window. You may open another tab meanwhile. It is lost when you close the window or Unity, press Play, or when a script is compiled.
- "Not saved yet" in the box Result stands until every mesh of the result is in a file. If you save only some files or only the selected object, the line counts the rest: "Not saved yet (1 of 3 meshes)".
- **Apply (Not Saved)** changes the meshes in memory: every object with these meshes shows it. Ctrl+Z takes it back. For a mesh that comes from no FBX, save the scene to keep it.
- **Overwrite FBX** writes the chosen channel into the model's FBX, as the preview shows it. Ctrl+Z does not bring the old file back.
- **Export New FBX** writes a new file. The model's own stays.
- **Save AO TGA** and **Save Lit TGA** write a TGA file where you choose.
- **Export Variants** writes an FBX for each variant beside the model's, and a Prefab Variant beside the prefab.
- The layers and the variants are kept for each model in the project's Library folder. They come back after a restart, but only on this computer: version control does not take them. Ctrl+Z does not take back a change of the layers: **Duplicate** a layer before you try something on it. For an object that comes from no file, save the scene first: until then they are only in the window.

## If something is off

- The model looks the same after the save. The material does not read this channel. In the 3D view choose **Shading**, Vertex colors: it shows what the meshes hold.
- "The Scene view shows the preview, not the materials." Your materials are safe. Press **Hide**.
- "Nothing to bake under the selected object". Hierarchy Mode is on. Select a parent of visible meshes, or turn it off.
- "Every mesh of this model is left out: tick one in UV2 Transfer." The ticks of a model's meshes stand on that tab.
- "Not applied yet: Apply writes it into the meshes of the scene." The meshes come from no FBX file, so **Overwrite FBX** is off. Press **Apply (Not Saved)**, then save the scene.
- "Selected Object Only is on, and the selected object has no result." Turn it off under **Only a Part of the Model**, or select an object you baked.
- "Crate.fbx already held this result: nothing had to be written." All is well: the file has these values from an earlier save.
- A large flat face has a wide smear or no shadow at all. It has too few points. Add edges to it, or bake a texture.
- A wall beside a model with LODs does not darken it. By itself the tab looks only at the model, whatever **Shadow From** says. Turn **Hierarchy Mode** on and select a parent of both.
- "The meshes changed since the bake, so its result was dropped. Bake again." The model was imported or edited after the bake. The result does not fit its new points.
- "Nothing is stored in Vertex Color R of these meshes." **Load from Mesh** read an empty channel. Choose the **Target** the values are in.
- "Change the stack first: a save writes what the preview shows." The layers are not in use yet. Change one, or turn **Show on Model** on.
- "The vertex colours were changed after this stack was last written into them. It starts from the colours there now." Another tool or a new file changed them. Look at the preview before you save: what the stack left in the meshes would be laid on twice.
- "This is the variant's own stack. While it is open, Apply and Overwrite FBX put its colours into the model itself." A variant is open. To save the model in its own colours, press **Back to the Model's Stack** first.
- "130 texels found no source: raise Projection under Fine-tuning." The detailed model stands too far from the surface at these places.
- "'Crate' has no UV1. Choose another Target UV, or make lightmap UVs for it." Make them in [UV2 Transfer](uv2-transfer.md).
- Dark patches in a texture where nothing is near. Two UV islands may lie on the same spot and share it. Choose a UV set without overlaps.
- Other objects show in a texture. **Bake From** is empty, and the mesh belongs to no prefab and no LODGroup: then everything under its top object is read. Set **Bake From** to the model.
- "Save the texture with 'Save AO TGA' above." A texture is not a part of the FBX, so the FBX buttons are off here.

## Good to know

- To change where a new bake goes for the whole project, set Occlusion Channel in Project Settings > Mesh Lab. See [Project Settings](settings.md).
- Objects that share a mesh share its colours: the first object's are taken.
- **Export Variants** works on the meshes of one FBX at a time.
- One bake takes up to 10 million points. A larger scene is baked in parts, by ticks in **Meshes**.
