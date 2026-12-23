<!-- lesson tab=prefab_builder order=60 minutes=7 -->
# Set when each LOD level is shown

You will look at what stands in each level of a model, set the distances at which the levels change, watch the change in the Scene view and run the check before a save. Take a model that has at least two LOD levels. Everything happens in the open scene, and Ctrl+Z takes it back. No file changes unless you save.

## Open the tab
<!-- step tab=prefab_builder done=tab -->

Press **Model** in the first row of tabs, then **LOD Setup** in the second.

## Show a model with levels
<!-- step tab=prefab_builder target="LOD Levels" done=visible -->

1. If the scene has no such model, drag its FBX or prefab from the **Project** window into the scene.
2. Click the model in the **Hierarchy**.

The tab says "has no LODGroup"? This model has no levels yet. Take another one, or make levels first: the lesson of **LOD Gen** shows how.

## See what stands in each level
<!-- step tab=prefab_builder target="LOD Levels" done=next -->

Open the fold **LOD Levels** if it is closed. Each level says how many meshes and triangles it has, and its objects stand under it.

- LOD0 is the full model. The numbers of triangles should fall from level to level. If LOD0 is the only level, press Back and take another model.
- A level that says "empty" shows nothing: the model would vanish at that distance.

The buttons **▲** and **▼** beside an object move it to another level. Leave them for now.

## Set the first distance
<!-- step tab=prefab_builder target="LOD Levels > Switches below (%)" done=next -->

The number is the height of the model on the screen. At 50 LOD0 is shown while the model is taller than half the screen, and LOD1 takes over below that.

Drag the slider of LOD0 to about 50. If there are more levels, give each a smaller number than the one above, for example 25 for LOD1.

A line over the sliders says "LOD distances → Instance": you change this one object in the scene, not the prefab and not the file.

## Say when the model disappears
<!-- step tab=prefab_builder target="LOD Levels > Hidden below (%)" done=next -->

The last level has another slider. Below its number the model is not drawn at all.

Type 1 or 2 into the field beside the slider for a prop that should be seen from far away, 5 or more for small things such as a cup. If a model of yours vanishes too early, this is the number to lower.

## Watch it in the Scene view
<!-- step tab=prefab_builder done=next -->

Go to Unity's **Scene** view, point at the model and turn the wheel to move away. The model changes its level on the way, and at the end it disappears.

Do you see the moment of the change? Then lower the number of that level, and the lighter mesh comes later. You do not see it? You can try a larger number: the scene gets faster.

The model does not change at all? A button **LOD0** or **LOD1** over Mesh Lab's canvas may hold it on one level. Press **Auto** beside them.

## See the edges of the model
<!-- step tab=prefab_builder target="Show on Model" done=next -->

Choose Edges in **Show on Model**. The Scene view draws hard edges blue, UV seams yellow and open edges white. Under the field the tab counts them.

This is a good way to compare two levels: press **LOD0**, then **LOD1** over the canvas, and the Scene view goes along. A lighter level should keep the edges that make the shape.

Set the field back to Off: the lines go away. Press **Auto** over the canvas, and the Scene view changes the levels by distance again.

## Check the model
<!-- step tab=prefab_builder target="Check before Saving > Check All" done=finish -->

Open the fold **Check before Saving** and press **Check All**. It only reads. The strip at the bottom of the window shows how far it is.

## Read what it found
<!-- step tab=prefab_builder target="Check before Saving" done=next -->

There are four rows, with what was found under each: scroll the column down to see them all.

- **Meshes** and **Materials** must be OK: a fault there stops a save from this tab.
- **Lightmap UVs** and **Mesh faults** only tell you. A model without baked light needs no lightmap UVs.

**Ping** beside a finding shows the object in the Hierarchy. Under faults of materials and meshes **Open Cleanup** leads to the repair. Under meshes without lightmap UVs **UV2 Transfer** opens the tab that makes them. You do not have to press anything now.

## Keep what you did
<!-- step tab=prefab_builder done=next -->

The distances and levels stand on the object in the scene. Save the scene with Ctrl+S to keep them, or press Ctrl+Z until the model is as it was.

You do not need **Overwrite FBX** for this: it writes meshes into the model's file, and you changed none. If the object is a copy of a prefab and every copy is to get the distances, use **Overrides > Apply All** in Unity's Inspector: it takes every other change of this copy along.

## Where to go next
<!-- step tab=prefab_builder done=next -->

- The page [LOD Setup](../lod-setup.md) tells about the rest of the tab: moving objects, **Remake…**, **Normalize**, the collider.
- [LOD Gen](../lod-gen.md) makes lighter meshes when a level is missing or too heavy.
- [Prepare](../prepare.md) makes a prefab and brings many models to one standard.
