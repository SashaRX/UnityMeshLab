<!-- lesson tab=uv2_transfer order=40 minutes=7 -->
# Make lightmap UVs for a model with LODs

You will make the second UV layout, the one baked light needs, for LOD0 of a model and give it to its other LODs. Then you check if it is good for a bake. Take a model from an FBX with two or three LODs and texture UVs: a crate, a door, a rock.

The new UVs stay in memory until you save them, and the lesson does not ask you to. One thing is written on the way: the import settings of the model, see step 4.

## Open the tab
<!-- step tab=uv2_transfer done=tab -->

Press **Model** in the first row of tabs, then **UV2 Transfer** in the second.

The canvas, the picture in the middle, now shows UVs and not the model: a flat map of its surface.

## Show it a model
<!-- step tab=uv2_transfer target="LODGroup" done=model -->

Click the model in the **Hierarchy**. If the scene has none, drag an FBX into it from the **Project** window first.

The field **LODGroup** fills, and the line over it says if the model has lightmap UVs already.

The tab says there is no LODGroup? Press **New UV2 Without LODGroup** for a model without LODs, or **Create LODGroup** if its objects end in `_LOD0`, `_LOD1`.

## Look at the fineness
<!-- step tab=uv2_transfer target="Texels per meter" done=next -->

This is how many pixels of the lightmap the layout is made for on one meter of the surface. 10 is good for a first try.

For real work set it to Lightmap Resolution of your Lighting window. Then the gaps between the pieces are as wide in the bake as they are here.

## Make the UVs
<!-- step tab=uv2_transfer target="Make Lightmap UVs" done=finish -->

Press **Make Lightmap UVs**. The strip at the bottom of the window shows the progress and **Cancel**.

Does a line under the button say that the model will be reimported? Then three import settings that would move the UVs are turned off first and saved in the model's `.meta` file. The last but one step says how to put them back.

## Look at the new layout
<!-- step tab=uv2_transfer target="UV1" done=press -->

Press **UV1 (lightmap)** over the canvas. The tab calls this set UV2, the button calls it UV1. It is the same one.

Every coloured piece is an island: a part of the surface laid flat. No two of them may lie on each other, so every place of the model gets light of its own.

## Compare with the next LOD
<!-- step tab=uv2_transfer target="LOD1" done=press -->

Press **LOD1**. The islands have fewer triangles, but each keeps its place and its colour. That is why the light does not jump when the LODs switch.

Press **LOD0** to go back. A model with one level has no such button: press Next.

## Open the check
<!-- step tab=uv2_transfer target="Check & Save" done=press -->

The tab has two pages. The first makes the UVs, the second says how good they are and keeps them. Press **Check & Save**.

## Read the verdict
<!-- step tab=uv2_transfer target="Quality" done=next -->

"Good for baking" means that every island of the other LODs found its place. "Look before you bake" lists what was found. Open the row of a level to see how much of it is touched.

A few small faces on the last LOD are rarely seen in the game. A large one on LOD1 is worth a look.

For a model with one level the page says "No other LODs to check". That is fine.

## Keep it or go back
<!-- step tab=uv2_transfer target="Keep it or go back" done=next -->

Now you choose. Nothing has to be pressed for the lesson.

- **Save UV2 into FBX** writes the UVs into the model's file. It asks first. Undo does not bring the old file back. In some projects **Save UV2 (Sidecar)** stands here: it keeps them in a file beside the FBX.
- **Discard New UV2** drops them. If import settings were turned off, it asks about them: **Put Them Back** restores them. After **Leave Them Off** the button **Put Import Settings Back** stands in this box.

After a save, mark the object as static in Unity and bake the light again: the old lightmap does not fit the new UVs. Leave the import settings off then. The tab says both.

## Where to go next
<!-- step target="Guide" done=next -->

The page **UV2 Transfer** in this pane explains every setting, and what to do when light bleeds or a level is not placed.

The next tab in the row is **Collision**: it makes the shape the physics sees. For many models at once there is **Prepare**.
