<!-- lesson tab=foliage_normals order=120 minutes=10 -->
# Light a tree's leaves softly

You give the leaves of a tree or a bush new normals and compare the light before and after. Take a plant whose leaves have a material of their own. The result stays in memory: the scene changes only if you apply it, and no file is written unless you press a save button yourself.

## Show a plant
<!-- step tab=foliage_normals target="Make Leaf Normals" done=visible stay=yes -->

Select a tree or a bush in the **Hierarchy**: the root of its LODGroup, or any object with meshes. If the scene has none, drag an FBX from the **Project** window into it.

When the tab has taken the plant, the box **Plant** fills up and the button **Make Leaf Normals** appears under it.

Is another model still selected? The field **Object** has to name your plant.

## Say what the leaves are
<!-- step tab=foliage_normals target="Plant > Leaves are" done=next -->

The 3D view paints what is taken as leaves green. The rest is grey. The tab ticks by itself the materials that look like leaves.

If the trunk is green too, untick its material in the list. A trunk that is taken along gets the light of the crown and loses its own.

## Make the normals
<!-- step tab=foliage_normals target="Make Leaf Normals" done=finish -->

Press **Make Leaf Normals**. The tab builds a simple shape around the leaves, and each leaf takes its direction from it.

The strip at the bottom of the window shows the progress, with **Cancel** beside it. A dense crown can take a minute. Nothing in the scene changes.

## Compare
<!-- step tab=foliage_normals target="Side by Side" done=press stay=yes -->

Press **Side by Side**: the old light is on the left, the new one on the right. Drag to turn the plant.

Do lines cover the leaves? Turn off **Wire** and **Borders** in the bar under the canvas: the lines hide the light.

On the left every card has a brightness of its own. On the right the crown is bright on one side, dark on the other, and changes gradually between them. The leaves themselves are as they were.

## Make it softer or livelier
<!-- step tab=foliage_normals target="Plant > Softness" done=next -->

Set **Softness** to 0 and press **Make Leaf Normals**, then to 20 and press it again: the light turns more gently.

Then try **Detail** and press the button again: at 30 the crown is one lump, at 120 each branch has a light and a dark side. The run at 120 is the longest: it can take a few minutes. If you do not see these sliders, set **Crown shape** to Around the Leaves.

At the end set **Detail** back to 64 and **Softness** to 5, as they are at first, and press the button once more. The tab keeps these numbers for your next plant.

## Try it in your scene
<!-- step tab=foliage_normals target="Keep the Result > Apply to Scene" done=next -->

**Apply to Scene** puts the new normals on this one object, so that you can look at it in the light of your scene. Ctrl+Z takes it back.

It is a try, not the save: other copies of the plant stay as they are.

## Know how to save
<!-- step tab=foliage_normals target="Overwrite FBX" done=next -->

- **Overwrite FBX** writes the normals into the plant's own file, for every scene and prefab that uses it. It asks first. Undo does not bring the old file back.
- **Export New FBX** writes a copy and leaves the old file.

If the buttons are off, the line under them says why. The usual reason is the import setting Normals of the FBX: it has to be Import. You do not have to press anything now.

## Tidy up, and what comes next
<!-- step tab=foliage_normals target="Keep the Result > Drop Result" done=next -->

Was it only practice? **Drop Result** forgets the new normals. What you applied to the scene goes with Ctrl+Z.

For grass and low bushes set **Crown shape** to Hemisphere: no leaf faces down then, and the lower ones do not go dark. A plant that needs lighter levels gets them in [LOD Gen](../lod-gen.md), best before this tab. [Baking](../baking.md) adds the dark inside of the crown.
