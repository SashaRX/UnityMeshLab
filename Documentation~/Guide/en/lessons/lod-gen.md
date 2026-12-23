<!-- lesson tab=lod_generation order=30 minutes=7 -->
# Make two lighter levels of a model

You make LOD1 and LOD2 of a model of yours, look at them and see why each came out as it did. Take a model of a few thousand triangles, without bones. Everything stays in the open scene, and Undo takes it back. No file is written unless you press a save button yourself.

## Show a model
<!-- step tab=lod_generation done=model -->

1. If the scene has no model, drag an FBX from the **Project** window into it.
2. Click its root in the **Hierarchy**: the topmost object of the model, not a part of it.

The model appears in the 3D view. If it does not, it is made of several meshes and has no LODGroup yet. Press Next: the following step makes one.

## Give it a LODGroup
<!-- step tab=lod_generation target="Create LODGroup" done=press -->

A LODGroup is the Unity component that shows a simpler copy of the model when the model is small on the screen. The levels need it.

Press **Create LODGroup**. If the button is not there, the model has the component already: press Next.

## See what the model has
<!-- step tab=lod_generation target="Levels" done=next -->

The box **Levels** lists what the LODGroup holds. ✓ marks LOD0, the full model: every new level is made from it. Over the 3D view its button reads LOD0(S), S for source.

If more levels are listed, the model came with its own. The lesson works all the same: the new ones go after them, with the next numbers.

## Choose how many
<!-- step tab=lod_generation target="New levels > Count" done=next -->

Leave **Count** at 2. That is enough for most props.

The levels are already being made in the background. Under each level's sliders a line will say what came out, for example "→ 1,234 tris, error 0.85 px".

## Look at a level
<!-- step tab=lod_generation target="New levels > Show" done=next -->

**Show** chooses the level the 3D view draws. Press LOD1, then LOD2, then LOD0 again.

Seen close, LOD2 looks rough. Now zoom out until the model is about a quarter of the canvas high. That is the size at which LOD2 takes over in the game, and there it should look like LOD0.

## Make it lighter
<!-- step tab=lod_generation target="New levels > Lighter per level" done=next -->

Move **Lighter per level** from 3 to 4. Each level may now keep a quarter of the triangles of the one before it, and the levels are made again.

If a number hardly goes down, the level has met its other limit, the pixel error: with fewer triangles the surface would move too far. Raise the pixel error of that level to 2 and compare again.

## Put the levels into the scene
<!-- step tab=lod_generation target="Generate" done=finish -->

What you saw so far was a preview. Press the big button **Generate** under the settings: its label names the levels it makes.

When it is done, the levels stand in the **Hierarchy** as objects of their own, and the box **Result** appears under the button.

## Read the result
<!-- step tab=lod_generation target="Result" done=next -->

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

Was it only practice? **Delete Generated LODs** takes the levels out of the scene again. Ctrl+Z works too.

Next for a real model: **UV2 Transfer**, if it gets baked light, so that all levels share one lightmap layout. **LOD Setup** changes the distance at which a level appears. **Collision** gives the model a simple shape for physics.
