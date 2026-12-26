<!-- lesson tab=cleanup order=10 minutes=8 -->
# Check a model and decide what to fix

You will check a model of yours in every way the tab knows, read what was found, see a fault on the model and learn which button repairs what. Take any model from the scene. The checks only read. The lesson does not ask you to fix anything, and no file changes.

## Open the tab
<!-- step tab=cleanup done=tab -->

Press **Model** in the first row of tabs, then **Cleanup**, the first tab of the second row.

## Show a model
<!-- step tab=cleanup done=model -->

1. If the scene has no model, drag an FBX from the **Project** window into it.
2. Click the model in the **Hierarchy**.
3. If the tab says "has no LODGroup", press the button that begins with **Check These** (for a single mesh, **Check This Mesh**). It takes the meshes in and changes nothing.

The model then stands in the canvas, in the middle of the window.

## Check the whole model
<!-- step tab=cleanup target="Check Model" done=finish -->

On the left, under the button **Check Model**, stand four folds: **Hierarchy**, **Materials**, **Mesh Data**, **Import Settings**. If you see fewer, scroll the column down.

Press **Check Model**. It runs the checks of all four. A large model takes a while: the strip at the bottom of the window shows how far it is, and Unity can be used meanwhile.

## Read a line before you fix it
<!-- step tab=cleanup target="Hierarchy > Scene" done=next -->

The folds with something found are open now. The line under the button says how many errors and observations there are in all. Each row has a mark: ✓ nothing is wrong, **!** worth a look, ✗ an error, ⏭ nothing was read (the reason stands beside it, for example meshes that move with bones).

Open **Hierarchy** if it is closed. Under the row **Scene** stands a line for each finding, and it says two things: what is wrong, and what **Fix** will do. For example, of a second object named `Crate_LOD1`: "Crate_LOD1: in no level of the LODGroup, so it is drawn at every distance. Fix deletes it only with a tick here."

The tick before a line means that **Fix** will take it. Take it off what should stay as it is. A line that would delete an object under **Scene** starts without its tick, so no mesh goes unless you say so. An extra collider under **Colliders** has its tick: it is a copy, and Undo brings it back. A line with no place for a tick has no repair here.

No lines and a ✓ on the row? Then this part of the model is in order. Does the row say "not checked"? Go back and press **Check Model**.

## See where a fix would be written
<!-- step tab=cleanup target="Hierarchy > Fix Scene" done=next -->

Look at the line that begins with **Fix Scene**, over the buttons. It says what a fix changes.

- Instance or Scene object: only this object in the scene, and Ctrl+Z takes the fix back. It is always so for an FBX placed in the scene.
- The name of a prefab, with a yellow line under it: the file of the prefab at once, and with it every copy. Ctrl+Z does not help, but the file as it was is kept: **Show Backup** appears there after a fix. Choose Instance if you want only this object.

**Fix All** repairs all ticked lines, and is off while there is none. You do not have to press it now.

## Look at the materials
<!-- step tab=cleanup target="Materials > Material slots" done=next -->

In **Materials** look at the row **Material slots**.

Two findings are common. An empty slot is an error: the part is drawn pink. A level with another material than LOD0 is only an observation: it may be meant, a cheaper material for the distance. Such a line has its tick, and **Fix** gives the level the material of LOD0: take the tick off if the other one is meant.

The button of the row says **Fix** if there is something to repair. If it still says **Check**, nothing was found, or there is nothing it can do.

## See a fault on the model
<!-- step tab=cleanup target="Mesh Data > Show" done=press stay=yes -->

Open **Mesh Data** if it is closed. Press **Show** in the first row that has it. The canvas marks the faults on the model, lines in red and points in yellow. The same **Show**, pressed again, takes the marks off. No row with **Show**? Then there is nothing to draw: go on.

Orange lines that were there before are the edges of the UV islands, not faults: **Borders** under the canvas turns them off.

Under the row stand its meshes, each with a **Show** of its own. The canvas turns to a level that has the faults. If that is another level than before, Unity's Scene view is held on it until you press **Auto** over the canvas.

Not every finding is a fault. **Open, non-manifold** counts open edges on every plane and leaf, and that is as it should be. On a body that should be closed they show a hole. Look first at the rows with ✗.

Point at a row to read here, under **Under the pointer**, what it means and what its fix does.

## How a repair is kept
<!-- step tab=cleanup target="Overwrite FBX" done=next -->

**Fix** in a row of **Mesh Data** changes a copy of the mesh in the open scene. A yellow line at the top then says "not saved yet". Saving the scene does not keep such a mesh. **Overwrite FBX** does: it asks, then writes it into the model's file.

Two fixes are different: **Fix in FBX…** in the row **FBX geometry**, and **Fix and Reimport…** in **Import Settings**. They write the files at once. Both ask first, and Ctrl+Z does not help.

Before you overwrite a file, make sure that the project is in version control. **Export New FBX** writes a new file and leaves the old one alone.

## Where to go next
<!-- step tab=cleanup done=next -->

- Now fix what you decided to fix. The page [Cleanup](../cleanup.md) explains every row and every message.
- [UV2 Transfer](../uv2-transfer.md) makes the lightmap UVs if the model is to get baked light.
- [Prepare](../prepare.md) runs such checks over many models by the rules of a project.
