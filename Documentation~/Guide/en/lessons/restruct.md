<!-- lesson tab=pivot order=20 minutes=5 -->
# Look inside a model and place a new pivot

You open the tree of a model's parts, place a new pivot at its bottom, add a node and take it back. Any FBX without bones will do: a chair, a door, a crate. The lesson writes nothing: the two buttons that change the file are shown and left to you.

## Open the tab
<!-- step tab=pivot done=tab -->

Open **reStruct** in the group **Model**.

It changes what is inside an FBX: where the pivots are, what the parts are called, which part hangs under which, and the meshes themselves.

## Show a model
<!-- step tab=pivot target="Pivot" done=visible -->

The tab needs a copy of the model that stands in a scene. If it says "No model selected", the line under that says what is wrong with the present choice.

1. If there is no copy, drag an FBX from the **Project** window into the scene.
2. Click it in the **Hierarchy**.

The step is done when three joined buttons stand at the top of the tab.

## Open the part Pivot
<!-- step tab=pivot target="Pivot" done=press -->

Press **Pivot**, the first of the three buttons at the top.

## Pick what you work on
<!-- step tab=pivot target="Pivot > Model" done=next -->

The tree lists every node of the FBX. The top row is the whole model, the rows under it are its parts.

Click the top row. All buttons work on the row you clicked.

On the model, the white cross is the pivot of that row: the point it turns around. Purple dots are the pivots of the other nodes. You see none while all pivots stand in one place.

You see a flat layout and not the model? Press **3D** under the canvas.

## Place a new pivot
<!-- step tab=pivot target="New pivot > Bottom Centre" done=press stay=yes -->

The usual pivot of something that stands on the ground is the middle of its bottom.

Press **Bottom Centre** and watch the model: a blue cross goes to that place.

Nothing moves? Then the pivot is at the bottom already: the next step shows the mark with **Box Centre**.

## Look at it on the model
<!-- step tab=pivot target="New pivot > Box Centre" done=press stay=yes -->

Press **Box Centre**: the blue cross goes to the middle of the model. The white cross is the pivot as it is now.

Now click a yellow point on the model: the blue cross goes there. The yellow points show while **Place by** is set to **BBox**.

The numbers in **Move by (m)** say how far the pivot moves, in metres.

So far this is only a mark. The file is as it was.

## What the blue button does
<!-- step tab=pivot target="Move Pivot of the Model in FBX" done=next -->

**Do not press it now**, unless you want this pivot. It writes the FBX at once, and Ctrl+Z does not bring the old file back. Every copy of the model gets the change, in all scenes and prefabs.

Is it grey? Then no new pivot is placed.

When you do use it:

- The model stays where it stands. Only the pivot moves.
- Save the scene afterwards with Ctrl+S, or its copies of the model will be shifted when you open it again.
- If scenes that are not open use the model, the tab lists them and waits for your word.
- **Show Backup** opens the files as they were before.

## Drop the mark
<!-- step tab=pivot target="New pivot > Reset" done=press -->

Press **Reset**. The blue cross is gone, and the pivot stays where it was.

Is **Reset** grey? Then no new pivot is placed: press Next.

## Turn to the names and the tree
<!-- step tab=pivot target="Names & Tree" done=press -->

The second part renames nodes, puts them under one another, adds and deletes them. It collects your edits first and writes them later, all with one button.

Press **Names & Tree**.

## Add a node
<!-- step tab=pivot target="Edit the tree > Create Empty" done=press -->

Press **Create Empty**. A new row comes up in the tree above, open for its name.

## Name it
<!-- step tab=pivot done=next -->

Type a name and press Enter.

The row says "new", and **Names & Tree** at the top has a number: so many edits wait. You could drag other rows onto the new one to group them.

**Apply Names & Hierarchy** would write it all into the FBX and change your scenes and prefabs to fit. Leave it alone for now.

## Take it back
<!-- step tab=pivot target="Edit the tree > Revert" done=press stay=yes -->

**Undo Edit** takes back one edit. **Revert** takes back all that are not written, and the tree is as the file has it. Do not use Ctrl+Z for this: it takes back your last change in the scene, not these edits.

Press **Revert**. The new row is gone, and **Names & Tree** has no number any more.

Is **Revert** grey? Then there is no edit to take back: press Next.

## Where to go next
<!-- step tab=pivot target="Meshes" done=next -->

The third part, **Meshes**, splits, merges and straightens meshes. Read the line under a button before you press it: the orange ones write the file at once.

The page [reStruct](../restruct.md) of this guide goes through each job: a door on its hinge, loose pieces, the scale. It also says how to put a file back.

When the parts, names and pivots are right, go on with [LOD Gen](../lod-gen.md), [UV2 Transfer](../uv2-transfer.md) and [Collision](../collision.md). They build on the meshes as they are now.
