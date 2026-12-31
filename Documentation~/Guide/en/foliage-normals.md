<!-- page tab=foliage_normals order=120 -->
# Foliage Normals: light the leaves of a plant softly

Takes a tree, a bush or a clump of grass and gives its leaves new normals, so that the crown is lit as one soft volume. The new normals are written into the model's FBX.

A normal is the direction a point of the surface faces. Light is worked out from it. Leaves are flat cards that face every way, so one is bright and the next one dark, and the crown looks spotty. This tab builds a simple shape around the leaves and gives each leaf the direction of that shape. The shape is a helper: it is never saved.

New here? Take the lesson [Light a tree's leaves softly](lessons/foliage-normals.md).

## When to use it

- The crown of a tree looks spotty: every leaf card has a brightness of its own.
- The leaves flicker when the camera or the sun moves.
- A clump of grass looks like loose sheets, because each card is lit by the side it faces.

Not for this tab:

- Dark places baked into the model, such as the inside of a crown: [Baking](baking.md).
- Lighter copies of the plant for the distance: [LOD Gen](lod-gen.md). Make and save those first, then come here: all levels get their light from one shape.
- Spots that are in the leaf texture, and shadows that leaves throw on each other. New normals do not change them.

## What you need first

1. The plant stands in the scene and is selected in the **Hierarchy**: the root of its LODGroup, or any object with meshes. Until then the tab says "No plant selected".
2. Its meshes have no bones. Its objects are active, and their Mesh Renderers are on.
3. The leaves have a material of their own, apart from the trunk. Without it the tab cannot tell the two apart.
4. To save: the plant comes from an FBX whose import setting Normals is Import. If not, a yellow message in the box **Plant** says it before you start. The package FBX Exporter (`com.unity.formats.fbx`) has to be installed too; without it the foot of the column asks for it.

## The short way

1. Select the plant and open **Surface > Foliage Normals**.
2. Look at the 3D view: the parts taken as leaves are green. The tab ticks what looks like leaves by itself. If the trunk is green too, untick its material in the list.
3. Press **Make Leaf Normals** and wait. The strip at the bottom of the window shows the progress.
4. Press **Before**, **After** and **Side by Side** and compare the crown.
5. Light still spotty: raise **Softness**. Too flat: raise **Detail**. Press **Make Leaf Normals** again.
6. Press **Overwrite FBX** at the bottom and confirm with **Save All**. Every scene and prefab that uses the model shows the new light.

> The result is held in memory only until step 6. **Apply to Scene** is a try on one object, not the save, and the save does not need it.

## Say which parts are leaves

This is the step most often missed. When you select a plant, the tab ticks by itself the materials that look like leaves by their names or by their cut-out cards. If it cannot tell them apart, all materials are ticked, the trunk too. A trunk that is taken along gets the light of the crown and loses its own, so look over the ticks.

1. Untick what is not a leaf. Below the list the tab says "Leaves: X. The other materials keep their normals."
2. Check the colours in the 3D view: green are the leaves, amber the leaves of the other LODs, grey is left as it is. **Show Leaves** brings the colours back after you looked at something else.
3. The trunk and the leaves share one material? If they are separate objects, turn on **Choose objects** in the stage Read the Leaves and tick the leaves only. If they are one mesh, give the leaves a material of their own in the 3D editor.

## Choose the shape

- **Around the Leaves** (at first): a closed surface that follows the crown. For trees and for anything with separate branches.
- **Sphere**: for a round bush. Made at once, always even.
- **Hemisphere**: a dome that stands on the ground. For grass, flowers and low bushes. No leaf faces down, so the lower ones do not go dark as they do with a sphere.

For the wrapped shape two sliders matter:

- **Detail** low (about 30): the crown is one soft lump. High (100 and more): every branch is a lump of its own, with light and shade between them.
- **Softness** high: the light turns gently. At 0 the shape stays rough, and so does the light.

How to know it is right: in **Side by Side** the side of the crown that faces the light is bright, the other is dark, and the light changes gradually between them. The leaves are still seen, because their textures are as they were.

To see the shape itself, open **3D View** and set **Show stage** to Final Shape, or to Model with the Shape.

## Try it on one object only

**Apply to Scene** puts the new normals on this object in the open scene, in one Undo step. Use it to look at the plant in the light of your scene. Other copies of the plant, the prefab and the FBX do not change.

Ctrl+Z takes it back. When you like what you see, press **Overwrite FBX**: only that brings the light to every copy.

You do not have to take it back before you go on: you can tick other leaves, make the normals again and save them into the FBX. The tab starts from the model's own normals each time. It remembers which mesh of the model the object had until you open another scene or restart Unity.

## Tune one stage

**Make Leaf Normals** runs the stages in the box **Stages** one after another, and only those whose settings changed. All are closed, and most plants never need them.

A finished stage says in its title what it made, for example "2,000 spheres" or "12,000 triangles". A yellow sign there: some pieces of the leaves got no sphere, or some leaves are too far from the shape.

1. Open a stage and change a setting. It is then marked "(settings changed)".
2. Press the stage's own button. It runs up to this stage and shows what it made in the 3D view. What later stages made is dropped.
3. Press **Make Leaf Normals** to finish.

Useful ones: **Sphere size** larger, when the crown falls apart into lumps; **Blend** lower, when some of the old look should stay; **Fit around** The Whole Object, when a sphere should stand around the trunk too.

## Controls

### Plant

| Control | What it does |
|---|---|
| **Plant** | Which plant, which parts of it are leaves, and what shape they take their direction from. |
| **Follow selection** | On at first: the tab works on the plant selected in the Hierarchy. Off: on the one in the field **Object**. |
| **Object** | The plant. Another one put here drops a result that is not saved. |
| **Leaves are** | How you name the leaves. The Whole Model takes all, These Materials goes by the list of materials, These Submeshes by the material slots of the mesh. A new plant starts at These Materials with its likely leaves ticked, or at The Whole Model if they cannot be told apart. These Submeshes, once chosen, stays for the next plant. Unticking a material turns The Whole Model to These Materials by itself. |
| **Likely Leaves Only** | Ticks the materials that look like leaves by their names (leaf, foliage, needle, grass…) and by their cut-out cards. Look over what it chose. The button is there while something else is ticked and only some of the materials look like leaves. |
| **Show Leaves** | Paints the leaves in the 3D view. While they are painted, the key of the colours stands in its place. |
| **Crown shape** | What the leaves take their direction from: Around the Leaves (at first), Sphere or Hemisphere. The finer settings are in the stage Shape below. |
| **Detail** | How closely the wrapped shape follows the crown, 4 to 256. At first 64. Raise it to see separate branches; the run takes longer. Lower it for one soft lump. |
| **Softness** | How far the wrapped shape is smoothed, 0 to 100. At first 5. Raise it when the light is spotty. |

### The run

| Control | What it does |
|---|---|
| **Make Leaf Normals** | Builds the shape and gives the leaves of every LOD its direction. The scene and the files stay as they are. You can go on using Unity while it runs. |
| **Before** | The 3D view shows the normals the model has. |
| **After** | The 3D view shows the new ones. |
| **Side by Side** | Before on the left, after on the right. |
| **Raise the Limit and Go On** | Appears when the shape needs more triangles than **Triangle limit** allows. Raises the limit to what is needed and goes on. |

### Keep the Result

| Control | What it does |
|---|---|
| **Keep the Result** | What to do with new normals that are ready. |
| **Apply to Scene** | Puts them on this object in the open scene, to try them. One Undo step. |
| **Drop Result** | Forgets the new normals and the shape. What was applied or saved stays. |

### Stages

| Control | What it does |
|---|---|
| **Stages** | The steps of the run, each with its settings. |
| **Defaults** | Puts every setting of the stages back. What you chose in the box **Plant** stays. The button is there once a setting was changed. The one beside Fine-tuning puts back only the two steps in it. |

### Read the Leaves

| Control | What it does |
|---|---|
| **Read the Leaves** | Finds the leaves in every LOD. |
| **Shape from LOD0 only** | On at first: the shape is built from the most detailed level of each part of the plant. Off: from all levels together. All levels get new normals either way. |
| **Choose objects** | Off at first. On: only the objects you tick below it are worked on, each with its other LODs. |
| **Read Leaves** | Runs this stage alone. |

### Spheres

| Control | What it does |
|---|---|
| **Spheres** | Small balls put on the leaves; the shape is wrapped around them. Only for the wrapped shape. |
| **Set by count** | On at first: a set number, spread evenly. Off: one every so far, with the settings from **Most spheres** down. |
| **Sphere count** | How many, up to 50,000. At first 2,000. More follow thin leaves better and need more memory. |
| **Most spheres** | The run stops when more than this are needed. |
| **Spacing by size** | On: **Spacing** is a share of the plant's size. Off: a distance in the plant's units. |
| **Spacing** | How far apart the spheres stand. At first 0.05, a twentieth of the plant. |
| **Least per piece** | Every separate piece of the leaves gets at least so many. At first 1. |
| **On vertices** | One on every vertex of the leaves too. On at first. |
| **In triangle centres** | One in the middle of every triangle too. Off at first. |
| **Merge closer than** | Spheres nearer to each other than this share of the spacing become one. At first 0.15. |
| **Sphere size** | At first 1. Larger: they melt into one volume. Smaller: gaps between the leaves stay open. |
| **Size variation** | How much they differ in size. At first 0.25; at 0 all are alike. |
| **Seed** | Another number places them differently. The same number gives the same result. |
| **Make Spheres** | Runs up to this stage and shows the spheres. |

### Shape, wrapped around the leaves

| Control | What it does |
|---|---|
| **Shape** | The stage that builds the shape. What is in it depends on **Crown shape** in the box **Plant**: for the wrapped shape these settings, for a sphere or a hemisphere those of the next table. |
| **Sphere roundness** | How round each sphere is while the shape is built. 1 at first; 0 needs a quarter of the memory. |
| **Automatic limit** | On at first: the shape may have as many triangles as it needs, up to 2,000,000. Off: the run stops at **Triangle limit**. The plant gets none of these triangles. |
| **Triangle limit** | The most triangles the shape may have. |
| **Make Shape** | Runs up to this stage and shows the shape. It is also the button of the sphere and the hemisphere. |

### Shape, sphere or hemisphere

| Control | What it does |
|---|---|
| **Fit to the plant** | On at first: size and place come from the plant. Off: from the fields below. |
| **Fit around** | The Leaves, or The Whole Object with the trunk. |
| **Centre** | Moves the shape from the middle it was fitted to. With the fit off: where its middle is. |
| **Size, times** | The fitted size times this. At first 1. |
| **Radius** | The size when nothing is fitted, in the plant's units. |
| **Rotation** | Turns the hemisphere, in degrees. At 0 the dome points up. |
| **Roundness** | How many sides the shape has. At first 64. |

### Smooth the Shape

| Control | What it does |
|---|---|
| **Smooth the Shape** | Makes the wrapped shape softer. How far is **Softness** in the box **Plant**. |
| **Strength** | How much each pass smooths. 1 at first; 0 leaves the shape as it is. |
| **Fine-tuning** | The two halves of a smoothing pass. Leave them, unless a message names one of them. |
| **Shrink step** | How far the first half smooths and shrinks the shape. At first 0.5. |
| **Grow step** | How far the second half grows it back. At first -0.53. Always negative, and at least as large as the shrink step. |
| **Smooth Shape** | Runs up to this stage and shows the shape. |

### Even Out the Shape

| Control | What it does |
|---|---|
| **Even Out the Shape** | Makes the triangles of the shape alike in size, so that no leaf takes its direction from a sliver. The tick on the row turns the stage off. |
| **Triangle size** | The length of an edge. 0, as at first: as long as the edges are on average. |
| **Passes** | How many times it is done. At first 5. |
| **Slide** | How far points may slide along the surface in a pass. At first 0.5. |
| **Even Out Shape** | Runs up to this stage and shows the shape. |

### Leaf Normals

| Control | What it does |
|---|---|
| **Leaf Normals** | Gives every leaf the direction of the nearest place on the shape. |
| **Blend** | 1, as at first: the direction of the shape. 0: the old normals. Between: a mix of both. |
| **Farthest distance** | Leaves farther from the shape than this keep their old normals. 0, as at first: far enough for all. |
| **Keep leaf side** | Off at first. On: a normal that would point behind its leaf is turned to the side the leaf faces. |
| **Recalculate tangents** | On at first. A normal map on the leaves needs it. |
| **Soften further** | Off at first. Mixes each normal with its neighbours on the leaves. |
| **Soften passes** | How many times they are mixed. At first 3. |
| **Soften strength** | How far each time. At first 0.5. |
| **Use the GPU** | On at first: faster, with the same result. |
| **Make Normals** | Makes the normals again from the shape as it is. |

### 3D View and Numbers

| Control | What it does |
|---|---|
| **3D View** | What the canvas in the middle shows. Nothing here changes the result. |
| **Show stage** | The model, its painted leaves, or what a stage made. |
| **LOD** | The level shown. The new normals go to every level. |
| **Normal directions** | A line along some of the normals: cyan the old ones, yellow the new ones. |
| **Line length** | How long these lines are. |
| **Sphere centres** | A green dot in the middle of each sphere. |
| **Sphere edges** | The edges of the spheres' triangles. |
| **Shape edges** | The edges of the shape's triangles. |
| **See-through surface** | Draws the spheres or the shape over the model. Only where **Show stage** is Spheres or Model with the Shape. |
| **Opacity** | How solid that surface is. |
| **Numbers** | Counts and sizes of the last run, for a report or a comparison. |

## What is saved and where

- **Make Leaf Normals** keeps its result in memory. It is lost when Unity or the window closes, when scripts compile, when Play mode starts, when another scene is opened, and when the plant is moved or edited. Unity asks before the window closes with it.
- **Apply to Scene** changes this object in the open scene. Undo takes it back. Save the scene to keep it.
- **Overwrite FBX** writes the normals of the leaves, and their tangents, into the plant's own FBX. A plant made of several files is saved whole, not one file of it: if one of them cannot be written, or you press Cancel in the strip at the bottom, the others are put back as they were. Undo does not bring the old files back. The box Keep the Result then goes: the model has the new normals itself.
- **Export New FBX** asks for a folder inside Assets and writes a copy that ends in `_FoliageNormals`; the next one gets a number. The scene still shows the old model: put the new file into it.
- The settings of the sliders are kept for you, in all projects. The ticks of materials and objects are not.

Select another plant while a result is not saved, and the tab stays on the first one. A line under the tabs says "Not saved: the new leaf normals (Foliage Normals). 'Oak' stays until you decide." **Go Back** selects that plant again, and nothing is lost. **Work on** drops the result.

## If something is off

- The trunk is lit strangely: it is ticked as leaves. Untick its material and make the normals again.
- This plant looks right, and its copies look as before: **Apply to Scene** changes one object only. Press **Overwrite FBX**.
- "Oak.fbx takes no normals from the file (Normals = Calculate), so new ones saved there would not be seen.": select the FBX in the Project window, set Normals to Import in the Inspector, and apply.
- "Oak.fbx is imported without tangents (Tangents = None).": turn **Recalculate tangents** off, or choose another Tangents setting for the file.
- "'Oak' is a copy in this scene, not the mesh of a model, so its normals cannot be saved into an FBX.": work on the plant as it comes from its file. **Apply to Scene** works without it. If it goes on "An earlier Apply to Scene made it", the scene was saved with the new normals on it: put the model's own mesh back into the Mesh Filter in the Inspector.
- "Oak.fbx could not be written or imported (the Console says why), so nothing is saved: every file is as it was before.": fix what the Console names and save again. If the message goes on "The result was dropped", press **Make Leaf Normals** again before that. If the message says that the save could not be taken back from a file, that file holds the new normals: reimport it once the cause is fixed.
- "Settings changed since these normals were made: press Make Leaf Normals again.": or set the value back, and the result counts again.
- "The plant changed, so its new normals no longer fit it and were dropped.": it was moved or edited. Make them again, and save before you move it.
- "… more are too far from the shape and keep their normals": raise **Farthest distance**, or set it to 0.
- "The shape needs 150,000 triangles, over the limit of 100,000.": press **Raise the Limit and Go On**, or lower **Detail**.
- "The spheres need too much memory.": lower **Sphere count**, or set **Sphere roundness** to 0.
- "No closed shape came out.": raise **Sphere size**, or change **Detail**.
- "Smoothing changed the shape too much.": lower **Softness** or **Strength**.
- **Even Out the Shape** says "left as smoothed": the evened shape came out too far from the smoothed one, so it was not taken. The normals are made from the smoothed shape and can be used as they are. Open the stage to read why. To have it evened out, lower **Triangle size** or **Slide** there and press **Make Leaf Normals** again.
- A red message that begins with the name of the plant you had before, such as "'Oak': No leaves found.": its run stopped after you had selected this one. Select the first plant again and follow the message.
- "No leaves found.": tick the material of the leaves. If **Choose objects** is on, tick an object too.
- "The leaves ticked in 'Oak_LOD0' cannot be found in 'Oak_LOD1'": the leaves need a material of their own, the same one in every LOD.
- "The LODs of 'Oak' cannot be told apart: several objects of one LOD share a name.": give each object its own name.
- "The mesh has no normals.": set Normals to Import or Calculate in the model's import settings.
- "This mesh has bones or blend shapes and cannot be read.": turn Read/Write on in the model's import settings, or use a mesh without them.
- "An object keeps vertex data of its own beside its mesh": colours painted on this object in the scene would be lost. Remove Additional Vertex Streams from its Mesh Renderer first.
- "Apply to Scene does not work in Prefab Mode": open the object in a scene, or save into the FBX.

## Good to know

- The form of the plant does not change: positions, UVs, colours and the trunk stay. Where leaves and other parts share points, those points are doubled, so the number of vertices may grow a little.
- Holes in the leaf texture do not count: the shape is built around whole cards.
- Collision meshes (`_COL` in the name) are left out.
- Mesh Compression in the import settings rounds the saved normals a little. The Console says so.
- The 3D view draws 4,096 spheres at most. The shape is built from all of them.
- You can open another tab while a run goes on. Scripts wait with compiling until it is over.
