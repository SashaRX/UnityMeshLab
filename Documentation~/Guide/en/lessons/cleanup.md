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
3. If the tab says "has no LODGroup", press the button that begins with **Check These**. It takes the meshes in and changes nothing.

The model stands in the middle of the window. On the left there are four folds: **Hierarchy**, **Materials**, **Mesh Data**, **Import Settings**.

## Check the whole model
<!-- step tab=cleanup target="Check Model" done=finish -->

Press **Check Model**. It runs the checks of all four folds. A large model takes a while: the strip at the bottom of the window shows how far it is, and Unity can be used meanwhile.

## Read a line before you fix it
<!-- step tab=cleanup target="Hierarchy > Scene" done=next -->

The folds with something found are open now. The line under the button says how many errors and observations there are in all. Each row has a mark: ✓ nothing is wrong, **!** worth a look, ✗ an error.

Open **Hierarchy** if it is closed. Under the row **Scene** stands a line for each finding, and it says two things: what is wrong, and what **Fix** will do. For example, of a second object named `Crate_LOD1`: "Crate_LOD1: in no level of the LODGroup, so it is drawn at every distance. Fix deletes it."

The tick before a line means that **Fix** will take it. If you want to keep that object, take the tick off. A line that starts without its tick is about a LOD the LODGroup has no mesh for yet: leave it so. A line with no place for a tick has no repair here.

No lines? Then this part of the model is in order.

## See where a fix would be written
<!-- step tab=cleanup target="Hierarchy > Fix All" done=next -->

Look at the line that begins with **Fix Scene**, over the buttons. It says what a fix changes.

- Instance: only this object in the scene, and Ctrl+Z brings it back. It is always so for an FBX placed in the scene.
- The name of a prefab, with a yellow line under it: the file of the prefab at once, and with it every copy. Ctrl+Z does not help. Choose Instance if you want only this object.

**Fix All** repairs all ticked lines. You do not have to press it now.

## Look at the materials
<!-- step tab=cleanup target="Materials > Material slots" done=next -->

In **Materials** look at the row **Material slots**.

Two findings are common. An empty slot is an error: the part is drawn pink. A level with another material than LOD0 is only an observation: it may be meant, a cheaper material for the distance.

The button of the row says **Fix** if there is something to repair. If it says **Check**, there is nothing it can do.

## See a fault on the model
<!-- step tab=cleanup target="Mesh Data" done=next -->

Open **Mesh Data** if it is closed. Under a row with a finding stand the names of its meshes. Press **Show** beside one. The 3D view turns to its level and draws the faults, lines in red and points in yellow. If it had to turn to another level, the Scene view is held on it until you press **Auto** over the 3D view.

Not every finding is a fault. **Open, non-manifold** counts open edges on every plane and leaf, and that is as it should be. Look first at the rows with ✗.

Point at a row to read here, under **Under the pointer**, what it means and what its fix does.

## How a repair is kept
<!-- step tab=cleanup target="Overwrite FBX" done=next -->

**Fix** in a row of **Mesh Data** changes a copy of the mesh in the open scene. A yellow line at the top then says "not saved yet". Saving the scene does not keep such a mesh. **Overwrite FBX** does: it asks, then writes it into the model's file.

Before you overwrite a file, make sure that the project is in version control. **Export New FBX** writes a new file and leaves the old one alone.

## Where to go next
<!-- step tab=cleanup done=next -->

- Now fix what you decided to fix. The page **Cleanup** explains every row and every message.
- **UV2 Transfer** makes the lightmap UVs if the model is to get baked light.
- **Prepare** runs such checks over many models by the rules of a project.
