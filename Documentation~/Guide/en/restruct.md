<!-- page tab=pivot order=20 -->
# reStruct: change what is inside an FBX

Moves pivots, renames, regroups, splits and merges the objects inside an FBX, and writes the result into that file. You do not go back to Blender, Maya or 3ds Max. Scenes and prefabs that use the model are changed to fit.

New here? Take the lesson [Look inside a model and place a new pivot](lessons/restruct.md). It writes nothing.

## When to use it

- The pivot is in the wrong place: a chair turns around its corner, a door leaf turns around its middle and not its hinge.
- The names are bad, the parts hang under the wrong parent, or there are nodes you do not need.
- One mesh holds pieces that should be separate objects, or several meshes should be one.
- A part leans inside its own node, or the model stands at a scale of 0.01 or 2 and should be at 1.

When another tab is the right one:

- To change one copy in one scene, do it in Unity's Inspector. reStruct changes the file, so **every** copy of the model changes.
- To split a mesh by its materials, use [Cleanup](cleanup.md). reStruct splits it by loose pieces.
- To set up the LOD levels of an object, use [LOD Setup](lod-setup.md).

Words like *node*, *pivot*, *piece* and *instance* are explained in [Words](words.md).

## What you need first

- **A copy of the model in a scene.** Click it in the Scene view or in the Hierarchy. Any object inside the model will do. An FBX picked in the Project window is not enough: press **Find in Open Scenes**, or drag it into a scene.
- **The copy still linked to its FBX.** An unpacked object has lost the link.
- **The package FBX Exporter.** Unity's Package Manager installs it. Without it you can look, but every button that writes is off.
- **No prefab open in Prefab Mode.** Save and close it.
- **Version control, or a copy of the project.** These buttons write files, and Ctrl+Z does not bring a file back. The tab keeps a backup of its own too: see "What is saved and where".

Do this work before you make LODs, a lightmap UV or collision for the model. They are made from the meshes this tab changes.

## The short way

The most common job: put the pivot of a prop at the middle of its bottom.

1. Click the model in the scene and open **reStruct**.
2. Press **Pivot**.
3. In the tree, click the top row. It stands for the whole model.
4. Press **Bottom Centre**. A blue cross shows where the pivot will be. You can also click any yellow point on the model.
5. Press **Move Pivot of the Model in FBX**. The file is written now.
6. Read the message under the button, then save the scene with Ctrl+S.

The model looks the same as before and stands in the same place. What moved is the point it turns around and is placed by.

> Do not skip Ctrl+S. The file already holds the new pivot. If you close the scene without saving, its copies of the model are shifted when you open it again.

## An object made of several models

A car can be a prefab of many FBX files: the body, each door, a wheel. The tab changes one file at a time, so it asks which:

1. Select the object. The tab says "Choose a model", and the fold **Target** over the tab opens.
2. In Target click a row that says Model. Its object is selected in the scene, and the tools for that FBX come up.
3. For another part of the car click its row. The list stays while you work on the car.

The row of the model you work on is highlighted. A click on a part in the Scene view or in the Hierarchy does the same.

If the object holds only one model, the tab takes it by itself. If the object shows meshes of a file and holds no copy of the model, a click on that row looks for a copy in the open scenes and selects it.

An object with more than 100 models or 4,000 objects in it, a whole level for example, gets no such list. Select one of the objects in it.

## The three parts of the tab

The three joined buttons at the top choose what you do. They differ in when the file is written:

- **Pivot** writes when you press **Move Pivot…**.
- **Names & Tree** collects your edits. You can take them back, and nothing is written until **Apply Names & Hierarchy**.
- **Meshes** writes at once, with every orange button.

Under them stands the model's tree: every node of the FBX. All buttons work on the row you clicked last. Its object is also selected in the scene.

## Move the pivot

**Of the whole model.** Pick the top row. The meshes stay in place. The pivots of the parts and the empty nodes move along with the main one. So place the pivot of the model first, and the pivots of its parts after it.

Do the parts have their pivots already, a door on its hinge for example? Tick **Parts keep their pivots**. Then only the model's own pivot moves. A collision node (`_COL`) right under the model still goes with it.

**Of one part**, for example a door leaf that should turn on its hinge:

1. Click the part in the tree, or its purple dot on the model.
2. Click the yellow point on the hinge's side. Or open **Along the box's sides** and choose a side.
3. Look at the blue cross. The numbers in **Move by (m)** say how far the pivot goes.
4. Press the blue button. It now names the part: "Move Pivot of 'Leaf' in FBX".

What stands under the part keeps its place. If the part is one LOD level (`Leaf_LOD0`), only that level's pivot moves, and a line says so. When all the levels stand under one node, move the pivot of that node: it is the one you will turn.

A click on another row drops a pivot that is placed and not written.

**If scenes that are not open use the model**, nothing is written yet. The tab lists them, because it cannot set them right. A scene is also in the list when it adds something to the model inside another prefab, a collider for example. You have two ways:

- Press **Show** beside a scene, drag that scene from the Project window into the Hierarchy, then press Move Pivot again. The scene is set right with the others. Save it.
- Press **Move Pivot Anyway**. Then you move the copies in those scenes, or what was added to them, by hand.

A scene that holds a prefab with the model, and adds nothing to the model there, needs nothing: it follows the prefab.

## Rename, regroup, delete

Press **Names & Tree** and work in the tree as in Unity's Hierarchy:

1. Rename with F2, drag a row onto another to put it under it, remove with Delete. **Create Empty** adds a node to group others under.
2. Edited rows have a note: "new", "moved", "was 'old name'".
3. Something went wrong? **Undo Edit** takes back one edit, **Revert** takes back all. Do not use Ctrl+Z here: it takes back your last change in the scene.
4. Press **Apply Names & Hierarchy**. All edits are written together.

The message says how many scenes and prefabs were changed to fit. Moved nodes stay where they were in the scene.

- Keep the endings `_LOD0`, `_LOD1` and `_COL` in the names. Unity finds LOD levels by `_LOD0`, Mesh Lab finds collision by `_COL`.
- The top row takes its name from the file. To change it, rename the file in the Project window. If a file with the same name and `_uv2data` at the end lies beside it, rename that one the same way.
- With a deleted node goes what your scenes and prefabs added to it: components, children, changed values.
- You deleted a LOD level of a part, and a LODGroup in a scene or a prefab showed it? The part's nearest level that is left is shown in its place. A level of the group with nothing of its own left is removed.

You can select another model while edits wait. They are kept until Unity is closed, and a line at the top says which model they are for.

## Split a mesh, or take pieces out of it

A piece is what touches the rest of the mesh nowhere: a bolt, a plank, a leaf.

**Every piece becomes a part of its own:** press **Meshes**, click the mesh in the tree, press **Split into Pieces**. The new nodes stand under the old one and are named `Name_Part1`, `Name_Part2` and so on. It works on one LOD level. A mesh with more than 64 pieces is refused and nothing is written: take out only the pieces you need, as below.

**Only some pieces**, on all LOD levels at once:

1. Press **Meshes** and click the mesh in the tree.
2. Press **Show Pieces**. Each piece gets its own colour in the 3D view.
3. Click the pieces you want: a picked piece turns yellow. Another click lets go of it.
4. Press **Take Out Picked**. They become a new part beside the old one, with the same LOD levels.

## Merge several meshes

1. Press **Meshes** and click a mesh in the tree.
2. Hold Ctrl (Cmd on a Mac) and click the others. The one you click **last** stays, and the rest go into it. The rows say which is which: "stays", "goes into".
3. Press **Merge Meshes**.

The polygons keep their materials, so the merged mesh has as many material slots as there were different materials. A mesh with nodes under it can only be the one that stays. Meshes of different LOD levels cannot be merged. The merge is also refused, and nothing is written, when a scene or a prefab has changed a mesh that would go, or uses it on its own. The message names the files.

## Straighten a part

For a part that leans, or whose move arrows point across its shape:

1. Press **Meshes** and click the part in the tree.
2. Press **Find Its Smallest Box**. It writes nothing. A line says how far the part leans.
3. Press one of the two buttons that come up.

They differ in what turns:

- **Turn Only the Axes** leaves the part as you see it. Its arrows (with Unity's handle set to Local) now follow its shape.
- **Turn the Part** sets the part itself straight. You see it turned in every scene.

## Bring the scale to 1

Press **Meshes**, click the part and press **Bake Scale**. The mesh takes the size, the node gets the scale 1, and the part looks as before.

On the top row it takes the scale that the prefab or the scene gives the model. This works for a model used in one place only: elsewhere it would grow. The scale 100 that Blender writes into some files comes from the FBX itself and is not taken.

## Controls

### The parts

| Control | What it does |
|---|---|
| **Pivot** | Shows what places a new pivot. "(placed)" after the name: a new pivot is placed and not written yet. |
| **Names & Tree** | Shows what renames, regroups, adds and deletes nodes. A number after the name: so many edits are not written yet. |
| **Meshes** | Shows what splits, merges, scales and straightens meshes. Each orange button there writes the FBX at once. |

### Choose the model

| Control | What it does |
|---|---|
| **Target** | The fold over the tab. A click on a Model row picks the FBX to work on. A click on the highlighted row shows the file in the Project window. |
| **Find in Open Scenes** | There while an FBX or a prefab is picked in the Project window. Looks for its copy in the open scenes and selects it. |

### Edits that wait in another model

| Control | What it does |
|---|---|
| **Select It** | Selects the object whose tree you were editing. The edits are as you left them. |
| **Drop** | Forgets those edits. The file was not changed by them. |

### Model

| Control | What it does |
|---|---|
| **Use the Model's Meshes** | There only when an object shows a copy of its mesh that lives in the scene. Puts the FBX's own mesh back. Moving the pivot and the buttons of Meshes need it. One step of Ctrl+Z. |

The mouse in the tree:

- Click: picks the node and selects its object in the scene. Its mesh, or all the meshes under it, is lit in the 3D view, also when other meshes cover it. Nothing is lit when that is the whole model.
- Ctrl or Cmd + click: adds a row, or takes it out. Shift + click picks all rows between.
- Drag onto another row: puts the node under it, as the last one.
- Double click, or F: shows the object close up in the Scene view.
- The eye: hides the node with all below it, in the Scene view and in the 3D view. With Alt: the node alone. It hides, it does not delete.
- Right click: a menu with all of this, and also **Show All**, **Create Empty Under It** and **Delete, Keep Children**. **Split into Pieces** and **Bake Scale** in that menu write the FBX at once.

The keys, after a click in the tree: Up and Down move, Left and Right close and open a branch, F2 renames, Delete removes. While you type a name, Enter or a click elsewhere keeps it, Escape brings the old one back. You can also press **Apply Names & Hierarchy** at once: it takes the name you are typing. If the name cannot be used, nothing is written, and the reason stands under that button.

### New pivot

| Control | What it does |
|---|---|
| **Show 3D** | There only while the canvas shows the UV layout. Turns it to the model, where the points to click are. |
| **Place by** | What a click or a drag on the model takes, in the 3D view and in the Scene view. A line under it says what to click. |
| **Free** | You drag the blue point anywhere. For an exact place, type numbers into Move by (m). |
| **BBox** | You click one of 27 points of the box around the node: corners, middles of edges and faces, the centre. This is the default. |
| **Vertex** | You click a vertex of the mesh. For an exact place: the end of a hinge, the tip of a handle. |
| **Box** | Which box gives the points. Bottom Centre, Box Centre and Along the box's sides go by the same box. |
| **Own Axes** | The box along the node's own axes. This is the default. |
| **Smallest** | The tightest box at any angle, for a part that leans. It takes a moment to find. Nothing is written. |
| **Move by (m)** | How far the pivot moves from where it is now, in metres along the node's axes. It is a distance, not a place in the scene. 0, 0, 0: it stays. |
| **Bottom Centre** | Puts the new pivot at the middle of the side that faces the floor. For an object that leans in the scene, that is the bottom as the file has it. |
| **Box Centre** | Puts the new pivot at the middle of the box. |
| **Reset** | Puts the new pivot back to where the pivot is now. |
| **Along the box's sides** | A fold, closed at first. Moves the new pivot along one axis at a time. |
| **X**, **Y**, **Z** | The axis to move along. The other two stay as they are. |
| **Side 1** | The same for the smallest box. It leans, so its three sides have numbers and not the names of axes. |
| **Min**, **Centre**, **Max** | Along that axis: the end of the box with the lowest value, its middle, the end with the highest value. |
| **Move Pivot of the Model in FBX**, **Move Pivot of '…' in FBX** | Writes the new pivot into the file. For a part the button names the part. Off until a new pivot is placed. |
| **Show** | Beside a scene that is not open: finds it in the Project window. Drag it from there into the Hierarchy. |
| **Move Pivot Anyway** | Writes the pivot though the listed scenes are not open. The model's copies in them, or what was added to those copies, are shifted by the move, and you set them right by hand. It does not ask about those scenes again while the window stays open. |
| **Show Backup** | Opens the folder with every file the last write changed, as it was before. README.txt there says how to put them back. |

The colours on the model, named under the settings too:

- White cross, a ball in the Scene view: where the pivot is now.
- Blue cross, a ball in the Scene view: where it will be.
- Yellow points: points of the box. In the mode Vertex: teal dots, the vertices.
- Purple dots: the pivots of the other nodes. A click picks that node.
- Red: what a click takes now.

### Edit the tree

| Control | What it does |
|---|---|
| **Create Empty** | Adds an empty node under the picked row and waits for its name. Drag other rows onto it. |
| **Rename** | Renames the picked node. A mesh that has the name of its node is renamed with it. Off for the top row. |
| **Delete** | Takes the picked nodes out of the tree with all that is below them. A new empty node gives back the nodes you dragged into it. Off for the top row. |
| **Restore** | Beside a deleted node: puts it back where it stood. |
| **Undo Edit** | Takes back the last edit of the tree, up to 100 of them. It still can after you showed another model, closed the window or scripts compiled, until Unity is closed. In a model of more than 200 nodes fewer steps are left after that: 40 with 500 nodes, 10 with 2,000, none with more than 20,000. Older edits are taken back only by **Revert**, all at once. |
| **Revert** | Drops all edits that are not written. Undo Edit brings them back. |
| **Apply Names & Hierarchy** | Writes all edits into the FBX and changes the scenes and prefabs that use the model to fit. It does not ask first, and it saves the open scenes that hold the model. |

### Change the meshes

The line under each button says what it does to the picked row, or why it cannot. While edits of the tree are not written, all these buttons are off.

| Control | What it does |
|---|---|
| **Go to Names & Tree** | There only while edits of the tree wait. Leads to them: write them or drop them, and the buttons here are on again. |
| **Split into Pieces** | Makes a node of each loose piece of the mesh. The old node stays and holds them. Refused for a mesh with more than 64 pieces. |
| **Open Import Settings** | There only when the mesh stands on the top node. Opens the settings where you turn on Preserve Hierarchy, which gives the mesh a node of its own. |
| **Merge Meshes** | Puts the picked meshes into the one clicked last. Their own nodes leave the file. |
| **Bake Scale** | Gives the node the scale 1. Its mesh takes the size, so nothing looks different. |

### Straighten a part

| Control | What it does |
|---|---|
| **Find Its Smallest Box** | Finds the tightest box around the part and draws it. Writes nothing. |
| **Turn Only the Axes** | Turns the node's axes to that box. The part stays as you see it. |
| **Turn the Part** | Turns the part, with its children, until it is straight with the model. Off for a LOD level: it would part from the others. |
| **Hide Box** | Puts the box away. |

### Take pieces out

| Control | What it does |
|---|---|
| **Show Pieces** | Gives each loose piece its own colour in the 3D view and lets you pick pieces by a click. |
| **LOD0** | Which LOD level the 3D view shows. A piece you pick is picked on every level. |
| **Clear** | Lets go of all picked pieces. |
| **Take Out Picked** | Makes a new part of the picked pieces, beside the old one, on every LOD level. |

## What is saved and where

Every write goes into the model's own FBX, at once, and is not undone by Ctrl+Z. What happens to the files that use the model:

- **Move Pivot**: prefabs are saved. Open scenes are set right but **not saved**: press Ctrl+S. Scenes that are not open stay as they are, and you are asked first.
- **Apply Names & Hierarchy**: prefabs and scenes are changed to fit, open or not. Open scenes that hold the model are saved first, with whatever else you changed in them.
- **The orange buttons in Meshes**: the same, but an open scene that holds the model must be saved by you first. Otherwise nothing is written.

What is only in memory:

- A placed pivot is gone when you pick another row, select another model, press an orange button in Meshes, close the window or when scripts compile. **Apply Names & Hierarchy** keeps it where it can. Where it cannot, its message ends with "place it again".
- Edits of the tree are kept until you close Unity, and so are the steps of **Undo Edit**.

**The way back.** Before each write the tab copies every file it is going to change into `Library/MeshLab/Backups`. The newest 30 are kept. To take a write back:

1. Press **Show Backup**. After a restart of Unity the button is gone: open the newest folder in `Library/MeshLab/Backups` yourself. The folder names begin with the date and time.
2. Close in Unity the scenes that README.txt lists, or close Unity.
3. Copy everything from the folder `files` over the project, the .meta files too. Delete the files that README.txt marks as new, if there are any.
4. Go back to Unity.

The folder Library is usually not in version control, so the backups are on your computer only.

**Overwrite FBX** and **Export New FBX** at the bottom of the window save what other tabs changed. You do not need them for reStruct.

## If something is off

When a button is off, hold the pointer over it: the reason comes first.

- "No model selected": click a copy of the model in a scene. The line under it says what is wrong with the present choice.
- "Choose a model": the object is made of several FBX files. Click a Model row in **Target** over the tab.
- "No copy of 'X' stands in the open scenes": drag the file from the Project window into a scene, then select it there.
- "Writing into an FBX needs the package FBX Exporter": install it in Unity's Package Manager.
- "'X' is skinned: its points follow its bones, not its node": a model with bones cannot be changed here. Change it in the 3D editor.
- "'X' has changes from another tab that are not in the FBX yet": press **Overwrite FBX** at the bottom of the window, then try again. If there is no such button, click a row that has a mesh.
- "Mesh Lab keeps UV2 of … beside the FBX": that UV2 was made for the mesh as it is now. Press **Overwrite FBX** first, then **Remove Saved UV2** in the bar over the canvas. Keep this order: a UV2 that is not in the file yet would be lost. When the message says that the model does not use that UV2, Sidecar UV2 Mode is off: remove the UV2, or do as the message says to keep it.
- "Mesh Lab keeps collision of … beside the FBX": take it out with **Remove from FBX…** in the tab [Collision](collision.md). It also drops collision that is only kept beside the file. Make the collision again after your change.
- "'X' shows a copy of its mesh kept in the scene, not the FBX's mesh": press **Use the Model's Meshes** over the tree.
- "the scene 'X' holds the model and has unsaved changes; save it first": press Ctrl+S.
- "the project does not save its assets as text": set Project Settings > Editor > Asset Serialization to Force Text. Without it the tab cannot change the scenes and prefabs.
- "Scenes that are not open are not looked for: this project does not save them as text": a yellow line over the button that moves the pivot. The tab cannot tell you which closed scenes hold the model. Open them beside this one before you press it, or choose Force Text as above.
- "The model is a single object, so its mesh stands on the root and nothing can stand beside it": press **Open Import Settings**, turn on Preserve Hierarchy on the tab Model and press Apply. Then look over the copies in your scenes: materials and components changed on them may have to be set again.
- "'X' is one piece: there is nothing to split": everything in this mesh is joined. Separate it in the 3D editor.
- "… scene/prefab file(s) override …": a scene or a prefab sets something of this part itself, such as its place, material, mesh or a collider, or refers to it, and the change would lose that. Nothing is written. Open the files the message names, take those changes back (right click on the bold value, Revert) and try again.
- "Nothing written: …" or "…; the FBX is left as it was": the model's file is not changed. The other words say what is in the way.
- "… holds the moved pivot, but what followed failed": the file **is** changed. Do not press Move Pivot again. Look into the Console, then go back with **Show Backup** if you need to.

What has no message:

- A click on the model picks no point. The canvas may show the UV layout: press **3D** under it. The points are there only while **Pivot** is pressed at the top.
- The pivot moved, but the arrows in the Scene view stand in the old place. Unity has its own switch there: set it from Center to Pivot.
- In one scene the model is shifted. That scene was not open when the pivot moved, or was closed without saving. Move its copies by hand.
- Baked light looks wrong after a change of the meshes. Bake it again.

## Good to know

- If you export the model from the 3D editor over this file again, the changes made here are gone. Make the changes in the 3D editor too, or make them here after your last export.
- The order of nodes under one parent cannot be chosen. A dragged node goes to the end.
- An animation clip finds a node by the names on the way to it. After you rename, move or remove a node, the tab names the clips that may have lost it. It does not change them: set the new path in Unity's Animation window.
- Models with bones or animated meshes are refused, and so are meshes that several nodes share, where the change would not fit all of them.
- Everything but the pivot needs an FBX in the folder Assets, not in a package.
- Long work runs in the strip at the bottom of the window. **Cancel** before the file is written leaves everything as it was.
