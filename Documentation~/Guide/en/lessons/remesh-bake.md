<!-- lesson tab=remesh_bake order=110 minutes=8 -->
# Make one light mesh out of a heavy model

You will turn a model of several parts into one mesh with one material and compare it with the original. Take a small prop with textures, made of a few parts and without glass: a crate, a bench, a market stall. Nothing is written to disk until you press **Save as New Model**, and the lesson does not need that.

## Open the tab
<!-- step tab=remesh_bake done=tab stay=yes -->

Press **Surface** in the first row of tabs, then **Remesh & Bake** in the second.

On the left are the settings, in the middle the model, on the right the stages of the result.

## Choose a model
<!-- step tab=remesh_bake target="Source root" done=model stay=yes -->

Click the root of the model in the **Hierarchy**: the object all its parts stand under. If the scene has no model, first drag an FBX into it from the **Project** window.

The field **Source root** now shows the model, and the line under it counts what was found: "14 meshes, 120,000 triangles, 8.2 m across." If it counts fewer meshes than the model has, you clicked one of its parts.

## Read how fine it will be
<!-- step tab=remesh_bake target="Voxel resolution" done=next -->

The new surface is built from small cubes called voxels. The line under the slider says how large one is on your model: "1 voxel = 6.4 cm: smaller details and gaps are lost."

The tab keeps the settings of the last model. Look at the button **Reset All Settings** at the end of the box **Main settings**: if it can be pressed, something was changed, so press it first. It also brings back the slider if it is not there. Then leave the slider at 128.

## Run it
<!-- step tab=remesh_bake target="Run All Stages" done=finish -->

Press **Run All Stages**. One after another the tab reads the model, builds the new surface, takes away triangles, makes the UVs and paints the textures.

A small prop takes seconds to a few minutes. The strip at the bottom of the window shows how far it is, with **Cancel** beside it. The original is only read.

## Compare it with the original
<!-- step tab=remesh_bake target="Stages > Source" done=press stay=yes -->

In the right column click the tile **Source**, then **Result**. The canvas in the middle shows one, then the other. Turn the model with the left mouse button.

If you see a flat map and no model, press **Show 3D** under the tiles.

Do lines and coloured patches cover the model? Turn off **Wire**, **Borders** and the round button beside **Islands** in the bar under the canvas.

Under the tiles stand the numbers of the one you are looking at: how many triangles it has. Look at the edges and the small details. This is what you check before you save. A small prop can come out with more triangles than it had: the tab is meant for heavy models. For fewer, raise **Maximum error** in the stage **2 Simplify**.

The mark **UV quality** over the canvas rates the UVs as a layout for baked light. These are made for the textures: judge the result by how it looks, not by this mark.

## Look at the textures
<!-- step tab=remesh_bake target="Textures" done=press stay=yes -->

Press **Textures**. In the list **Texture** you choose the colour, the normals and the others. All materials of the original are now in this one set.

Magenta spots are places where the original was not found. The setting for them is **Search distance** in the stage **4 Bake**. Without such spots all is well.

## Open the first stage
<!-- step tab=remesh_bake target="Remesh > Skip parts under" done=visible -->

What the big button did in one go lies in four closed folds on the left. Click the title **1 Remesh** to open it.

## See what was left out
<!-- step tab=remesh_bake target="Remesh > Show left-out parts" done=press stay=yes -->

Very small parts and thin rods do not go into the new surface. Tick **Show left-out parts** and look at the model: green was kept, orange was too small, red was too thin.

Something you need is orange? Lower **Skip parts under** a little; for red it is **Skip rods under (voxels)**. Then open the stage **4 Bake** and press **Bake** at its end. It runs again whatever the change touched. The tab asks about the old result, which is in no file: **Discard** lets it go.

## Know where it is saved
<!-- step tab=remesh_bake target="Save as New Model" done=next -->

You do not have to press it now. **Save as New Model** makes a folder of its own in `remesh` beside the original, with the FBX, the textures, the material and a prefab. The line under the button names the folder. The original and the scene stay as they are.

Until then the result is only in memory. Play mode or a script change drops it without asking.

## Where to go next
<!-- step tab=remesh_bake done=next -->

After a save the box with the result, titled "Result of" and the name of your model, gets the buttons for what is still missing: **LOD Gen** makes lighter levels, **UV2 Transfer** the UVs for baked light, **Collision** the collider.

To leave without saving, click another model and press **Work on** in the line under the tabs.

The page [Remesh & Bake](../remesh-bake.md) of this guide tells how to make a rough block for the distance, close holes and keep doors and wheels as separate parts.
