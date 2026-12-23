<!-- lesson tab=lod_generation order=30 minutes=7 -->
# Make two lighter levels of a model

You make LOD1 and LOD2 of a model of yours, look at them and see why each came out as it did. Take a model of a few thousand triangles, without bones. Everything stays in the open scene, and Undo takes it back. No file is written unless you press a save button yourself.

## Open the tab
<!-- step tab=lod_generation done=tab -->

Press **Model** in the first row of tabs, then **LOD Gen** in the second.

## Show a model
<!-- step tab=lod_generation done=model -->

1. If the scene has no model, drag an FBX from the **Project** window into it.
2. Click its root in the **Hierarchy**: the topmost object of the model, not a part of it.

The model appears in the 3D view. If it does not, it is made of several meshes and has no LODGroup yet. Press Next: the following step makes one.

## Give it a LODGroup
<!-- step tab=lod_generation target="Create LODGroup" done=press -->

A LODGroup is the Unity component that shows a simpler copy of the model when the model is small on the screen. The levels need it.

Press **Create LODGroup**. If the box **Levels** stands there instead, the model has the component already: press Next. If the tab says "No model selected", click the model in the **Hierarchy** first.

## See what the model has
<!-- step tab=lod_generation target="Levels" done=next -->

The box **Levels** lists what the LODGroup holds. The line LOD0 with ✓ is the full model: every new level is made from it. Over the 3D view its button reads LOD0(S), S for source.

If more levels are listed, the model came with its own. The lesson works all the same: the new ones go after them, with the next numbers.

## Choose how many
<!-- step tab=lod_generation target="New levels > Count" done=next -->

Set **Count** to 2. That is enough for most props.

The levels are already being made in the background. Under each level's sliders a line will say what came out, for example "→ 1,234 tris, error 0.85 px".

## Look at a level
<!-- step tab=lod_generation target="New levels > Show" done=next -->

**Show** chooses the level the 3D view draws. Press LOD1, then LOD2. Seen close, LOD2 looks rough. If **Show** is not there, tick **Live preview**.

Turn off **Wire** and **Borders** under the canvas: they draw lines over the model. Then zoom out until the model is about a quarter of the canvas high: that is the size at which LOD2 takes over in the game. Press LOD0 and LOD2 in turn: they should look the same.

Did the model come with levels of its own? Then the new ones have later numbers: press the last one, and take the size from the line under its sliders, for example "from 12.5 % of the screen".

## Make it lighter
<!-- step tab=lod_generation target="New levels > Lighter per level" done=next -->

Set **Lighter per level** to 4. Each level may now keep a quarter of the triangles of the one before it, and the levels are made again.

If a number hardly goes down, the line under it says what holds the level. "Held by the surface": with fewer triangles the surface would move too far. Raise the pixel error of that level to 2 and compare again. Another reason: leave it, the page **LOD Gen** tells about it.

## Put the levels into the scene
<!-- step tab=lod_generation target="Generate" done=finish -->

What you saw so far was a preview. Press the big button **Generate** under the settings: its label names the levels it makes.

## Read the result
<!-- step tab=lod_generation target="Result" done=next -->

The levels now stand in the **Hierarchy** as objects of their own. The box **Result** under the button says how each came out. Scroll the left column down to see the whole box.

- ✓ the level is within its limit and its error
- **!** it can be used, but read the line under it
- ✗ nothing lighter fitted: the level is as heavy as LOD0

"Held by" names what kept a level heavy. In the Scene view, move the camera away from the model and watch the levels change. If the level does not change, press **Auto** over the 3D view: a press on a level there holds the Scene view on it.

## Know how to save
<!-- step tab=lod_generation target="Overwrite FBX" done=next -->

The levels stand in the open scene and in no file yet.

- **Overwrite FBX** writes them into the model's own FBX. It asks first. Undo does not bring the old file back.
- **Export New FBX** writes a new file and leaves the old one.

You do not have to press anything now.

## Tidy up, and what comes next
<!-- step tab=lod_generation target="Result > Delete Generated LODs" done=next -->

Was it only practice? **Delete Generated LODs** takes the levels out of the scene again. The LODGroup you made stays on the model, and a mesh that got `_LOD0` at the end of its name keeps it: to take these back too, press Ctrl+Z until the LODGroup is gone.

The tab keeps its settings for the project: set **Lighter per level** back to 3 and the pixel errors to 1.

Next for a real model: [UV2 Transfer](../uv2-transfer.md), if it gets baked light, so that all levels share one lightmap layout. [LOD Setup](../lod-setup.md) changes the distance at which a level appears. [Collision](../collision.md) gives the model a simple shape for physics.
