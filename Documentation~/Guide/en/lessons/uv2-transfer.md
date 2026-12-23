<!-- lesson tab=uv2_transfer order=40 minutes=7 -->
# Make lightmap UVs for a model with LODs

You will make the second UV layout, the one baked light needs, for LOD0 of a model and give it to its other LODs. Then you check if it is good for a bake. Take a model from an FBX with two or three LODs and texture UVs: a crate, a door, a rock.

The new UVs stay in memory until you save them, and the lesson does not ask you to. One thing is written on the way: the import settings of the model, see step 4.

## Open the tab
<!-- step tab=uv2_transfer done=tab stay=yes -->

Press **Model** in the first row of tabs, then **UV2 Transfer** in the second.

The canvas, the picture in the middle, is empty until a model is shown. On this tab it then shows UVs and not the model: a flat map of its surface.

## Show it a model
<!-- step tab=uv2_transfer target="LODGroup" done=model stay=yes -->

Click the model in the **Hierarchy**. If the scene has none, drag an FBX into it from the **Project** window first.

The field **LODGroup** fills, and the line over it says if the model has lightmap UVs already.

The tab says there is no LODGroup? Do this before you go on: press **Create LODGroup** if the objects end in `_LOD0`, `_LOD1`, or **New UV2 Without LODGroup** for a model without LODs. One mesh alone is taken at once.

## Look at the fineness
<!-- step tab=uv2_transfer target="Texels per meter" done=next -->

This is how many pixels of the lightmap the layout is made for on one meter of the surface. 10 is good for a first try.

For real work set it to Lightmap Resolution of your Lighting window. Then the gaps in the layout are as wide in the bake as they are here.

## Make the UVs
<!-- step tab=uv2_transfer target="Make Lightmap UVs" done=finish -->

Press **Make Lightmap UVs**. The strip at the bottom of the window shows the progress and **Cancel**.

Does a line under the button say that the model will be reimported? Then three import settings that would move the UVs are turned off first and saved in the model's `.meta` file. Unity stands still for a moment while it reads the model again. The last but one step says how to put the settings back.

## Look at the new layout
<!-- step tab=uv2_transfer target="UV1" done=next -->

The canvas now shows **UV1 (lightmap)**: its button over the canvas is highlighted. Press **UV0** to see the texture UVs, then **UV1 (lightmap)** to come back. The tab calls this set UV2, the button calls it UV1. It is the same one.

Every coloured patch is an island: a part of the surface laid flat. No two of them may lie on each other, so every place of the model gets light of its own.

## Compare with the next LOD
<!-- step tab=uv2_transfer target="LOD1" done=press stay=yes -->

Press **LOD1**. The islands have fewer triangles, but each keeps its place and its colour. That is why the light does not jump when the LODs switch.

Press **LOD0** to go back. A model with one level has no **LOD1**: press Next.

## Open the check
<!-- step tab=uv2_transfer target="Check & Save" done=press -->

The tab has two pages. The first makes the UVs. The second says how good they are: look there before you save. Press **Check & Save**.

## Read the verdict
<!-- step tab=uv2_transfer target="Quality" done=next -->

"Good for baking" means that every island of the other LODs found its place. "Look before you bake" lists what was found. Open the row of a level to see how much of it is touched.

The mark **UV quality** over the canvas is something else: it rates how the islands are packed. Yellow only costs some room in the lightmap.

A few small faces on the last LOD are rarely seen in the game. A large one on LOD1 is worth a look.

For a model with one level the box says "No other LODs to check". That is fine.

The page says "LOD0 has no lightmap UV yet"? Then go back to the step **Make the UVs**.

## Keep it or go back
<!-- step tab=uv2_transfer target="Keep it or go back" done=next -->

Now you choose. Nothing has to be pressed for the lesson. Only trying? Press **Discard New UV2**, then **Put Them Back** if it asks: the model is as it was.

- **Save UV2 into FBX** writes the UVs into the model's file. It asks first. Undo does not bring the old file back. **Overwrite FBX** at the bottom of the window is the same save. In some projects **Save UV2 (Sidecar)** stands here: it keeps them in a file beside the FBX.
- **Try UV2 on the Model** puts them on the model for a test bake. The FBX is not changed.
- **Discard New UV2** drops them. If import settings were turned off, it asks about them: **Put Them Back** restores them. After **Leave Them Off** the button **Put Import Settings Back** stands in this box.
- **Remove Saved UV2** takes away UVs you tried on the model or saved beside the FBX. It is off while there are none.

After a save, mark the object as static in Unity and bake the light again: the old lightmap does not fit the new UVs. Leave the import settings off then. The tab reminds you of the bake and of the import settings, not of static.

## Where to go next
<!-- step done=next -->

The page [UV2 Transfer](../uv2-transfer.md) explains every setting, and what to do when light bleeds or a level is not placed.

The next tab in the row is [Collision](../collision.md): it makes the shape the physics sees. For many models at once there is [Prepare](../prepare.md).
