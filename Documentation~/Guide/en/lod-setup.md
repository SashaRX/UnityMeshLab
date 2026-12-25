<!-- page tab=prefab_builder order=60 -->
# LOD Setup: arrange a model's LOD levels

Takes a model in the scene that has a LODGroup, the Unity component that shows a lighter copy (a LOD level) when the model is small on the screen. Here you decide when each level is shown and which objects stand in it, put names and hierarchy in order, and check the model before a save.

New here? Take the lesson [Set when each LOD level is shown](lessons/lod-setup.md).

## When to use it

- A level appears too early and the change is seen, or too late and the heavy model is drawn far away.
- The model disappears while it is still well in sight.
- An object stands in the wrong level, or a level is not needed.
- The names or the scales in the hierarchy are in disorder.
- You want to know what is missing before you save the FBX.

Another tab is the right one when:

- there are no lighter meshes yet: [LOD Gen](lod-gen.md);
- the meshes have faults to repair: [Cleanup](cleanup.md);
- the model needs a light collider: [Collision](collision.md);
- objects must be renamed inside the FBX file: [reStruct](restruct.md);
- a prefab has to be made from the model, or many models brought to one standard: [Prepare](prepare.md). LOD Setup makes no prefab.

## What you need first

1. The model stands in the scene. An FBX or a prefab in the **Project** window is not enough: drag it into the scene.
2. The model, or any object of its levels, is selected in the **Hierarchy**.
3. It has a LODGroup. If it has none, the tab offers to add one.

What the tab says until then:

- "Nothing selected": select a model in the **Hierarchy**.
- "'Crate' is a file of the project": you selected the file. Drag it into the scene and select it there.
- "No meshes under 'Crate'": the object holds nothing that can be shown. Select another one.
- "'Crate' has only skinned meshes": its meshes move with bones, as a character's do. **Add LODGroup** in this tab takes only meshes without bones. **Create LODGroup** in [LOD Gen](lod-gen.md) takes these too.
- "'Crate' has no LODGroup": press **Add LODGroup to 'Crate'**, or go to [LOD Gen](lod-gen.md), which makes the lighter meshes too.

> **Add LODGroup** reads the names: a mesh named `_LOD1` goes to LOD1, a mesh of the same name without an ending to LOD0. LODs of theirs that are switched off go in too and are switched on. If no name has a level in it, all meshes become one level, LOD0. A part with fewer levels than the others goes where the switch below the button says.

## The short way

1. Select the model in the **Hierarchy** and open **Model > LOD Setup**.
2. Look at **LOD Levels**: is every object in its level, is no level empty?
3. Look at **Names & LOD levels to**. On a prefab, the yellow line "Changes Crate.prefab at once. No Undo. The file as it was is kept." says that moving an object or a level changes every copy. Choose Instance to change only the object in the scene.
4. If an object is in the wrong level, press **▲** or **▼** beside its name.
5. Drag **Switches below (%)** of each level, then **Hidden below (%)** of the last one.
6. Move away from the model in the Scene view and watch where it changes. Correct the numbers until you do not notice the change.
7. Open **Check before Saving** and press **Check All**.
8. Save the scene (Ctrl+S). The levels and distances live in the scene or the prefab, not in the FBX.

You need **Overwrite FBX** only when the meshes themselves changed: after **Remake…**, or after work in another tab.

## Choose when a level is shown

The number is the height of the model on the screen. 100 % is a model as tall as the screen, 50 % is half of it, 10 % a tenth.

- **Switches below (%)**: under this height the next level is shown. A larger number: the lighter level comes sooner, the scene is faster, the change is easier to see.
- **Hidden below (%)**: under this height the model is not drawn at all. A smaller number: it stays visible from farther away.

The numbers must fall from level to level. One that is not smaller than the number above it is set to half of that number by itself.

It is right when you move away in the Scene view and do not see the moment of the change. LOD Gen starts with 50 % and 25 % and hides the model below 1 %: that is a fair start for most objects.

> If the model does not change its level in the Scene view, one of the buttons **LOD0**, **LOD1** over Mesh Lab's view holds it on that level. Press **Auto** beside them.

## Move objects, add and remove levels

- **▲** and **▼** beside an object move it to the level before or after. The object itself does not change, only its place in the LODGroup.
- **+ Add LOD Level** adds an empty level after the last one. Move an object into it, or nothing is seen at that distance. The level before it may switch earlier to make room, and the model is never hidden sooner than before. Then set the numbers of the last two levels.
- **Remove** takes a level out, but not its objects: they go to the level before (LOD0's go to the next) and are drawn together with what stands there. If you do not need them, delete them in the **Hierarchy**. The model is hidden at the same distance as before.

## Make one level lighter

1. Press **Remake…** in the row of the level. A box opens; nothing has changed yet.
2. Set **Pixel error**: how far the new surface may stand off the old one. 1 is not seen, a larger number gives a lighter mesh and a change you may notice.
3. Press the button **Remake This Level** in the box. The strip at the bottom shows the progress.
4. Look at the level in the 3D view. Ctrl+Z brings the old mesh back.
5. Press **Overwrite FBX** to keep it: the new mesh is in no file until then.

The new meshes are made from LOD0 and have at most half of its triangles in LOD1, a quarter in LOD2, an eighth in LOD3. The parts find each other by name: `Wall_LOD2` is made from `Wall_LOD0`. If the names do not match, nothing changes and the Console says why.

For all levels at once, with limits of your own, use [LOD Gen](lod-gen.md).

## Put names and hierarchy in order

To rename a few objects, type the new names into the fields of **Hierarchy** and press **Apply Names**. Until then nothing is renamed: a field with a new name has an orange icon.

To bring the whole model to one form, press **Normalize**. It does this in one Undo step:

- the root loses an ending like `_LOD0`; spaces and other signs in the names become `_`;
- a mesh on the root moves into a child of its own, named `_LOD0`;
- children without an ending like `_LOD0` get one. If a mesh of the levels has it, the others get the level they stand in. One that stands in no level keeps its name and is drawn at every distance, except a `Wall` beside a `Wall_LOD1`: it becomes `Wall_LOD0`. If none has it, all are named after the root by the number of triangles: the heaviest becomes `_LOD0`, the next `_LOD1`;
- position, rotation and scale go into the meshes and their mesh colliders, and every scale becomes 1;
- the levels of one part come under one object. In an instance of a prefab or a model they stay side by side: Unity gives its objects no other parent in the scene. [reStruct](restruct.md) changes the hierarchy inside the FBX;
- the LODGroup is filled by the names.

Look at the model and at the distances after it. If the number of levels changed, the distances are new: 50, 25, 12.5 % and so on, and the model is hidden below 1 %.

> A model of several parts whose names have no `_LOD0`: name the parts first. **Normalize** would take a door, a wall and a roof for three levels of one thing.

> **Normalize** changes only the object in the scene, and the changed meshes are in no file. If it moved positions or scales into them, save with **Export New FBX** first and look at the new file in the scene before you overwrite the old one.

## Change the prefab, not only this copy

If the object is a copy (an instance) of a prefab, its changes go to two places:

- Names and levels go where **Names & LOD levels to** says. At first that is the prefab: it is saved at once, every copy changes, and Ctrl+Z does not help.
- Distances go only to the object in the scene. The prefab keeps its own.

To change the prefab with Undo, press **Open Prefab**. Now everything, the distances too, goes into the prefab. **Back to Scene** closes it. To bring distances set in the scene into the prefab, use **Overrides > Apply All** in Unity's Inspector: it takes every other change of this copy along.

## Give the model its collider

The fold **Collision** puts a mesh that is already there on the model's root.

1. Look at the line at the top: "Root: no MeshCollider", or the mesh the root uses now.
2. Press **Add MeshCollider to Root**, or **Assign** beside the mesh you want in the list.
3. Tick **Convex** if the object moves by physics (it has a Rigidbody).
4. If the collision meshes are seen in the scene, press **Hide Collision Meshes**.

If the model has no collision mesh, make one in [Collision](collision.md). **Use LOD0 as Collider** is for a quick try: physics then counts with the full mesh. It is off when LOD0 has several meshes, since one collider takes one of them.

## See edges and faults on the model

**Show on Model** colours the model in the Scene view. It changes nothing: Off, another tab, another model or a save puts the materials back.

- Vertex Colors, Normals, Tangents, UV0 to UV3: what the mesh holds, as colours. A mesh without vertex colours is grey, one without another channel keeps its look.
- Edges: open edges white, UV seams yellow, hard edges blue, edges shared by three or more faces red, edges split although their UVs agree magenta. **Edges Found** counts them for each mesh.
- Problems: faces without area red, tiny faces orange, short edges magenta, false seams cyan, unused vertices as yellow dots, the rest green. **Problems Found** counts them.

The lines of Edges and the yellow dots are drawn for one level at a time, the one chosen over the canvas (LOD0, LOD1). The numbers are there for every mesh. On a heavy model Edges and Problems take a moment: they work in the background, with their progress and Cancel in the strip at the bottom of the window.

**Open Cleanup** leads to the repairs. Tiny faces and short edges have none: only you know if they are meant.

## Check before a save

**Check All** in **Check before Saving** looks for four things. It works in the background, with its progress and Cancel in the strip at the bottom of the window.

- **Meshes** and **Materials**: something is missing. These stop a save from this tab.
- **Lightmap UVs** and **Mesh faults**: worth knowing. They stop nothing.

A save looks for what is missing by itself. For **Mesh faults** you have to press **Check All**: until then the row says "not checked".

A model that gets no baked light needs no lightmap UVs. If yours does, make them in [UV2 Transfer](uv2-transfer.md).

## Controls

### Before there is a LODGroup

| Control | What it does |
|---|---|
| **Add LODGroup to 'X'** | Adds a LODGroup to the object and sorts the meshes below it into levels by their names. Their LODs that are switched off go in too and are switched on. With no `_LOD1` in any name there is one level. Several levels switch at 50, 25, 12.5 % and so on. The model is hidden only below 1 % of the screen. Collision meshes and the meshes of another LODGroup below stay as they are. One Undo step. |
| **Repeat the last LOD of parts that have fewer** | There when the object holds more than one mesh. On: a part with fewer levels than the others shows its last one where it has no other. Off (at first): it stays out of the LODGroup and is always drawn. The same switch as in LOD Gen, Cleanup and UV2 Transfer. |

### Show on Model

| Control | What it does |
|---|---|
| **Show on Model** | What the Scene view shows on the model: a channel of its meshes as colours, their edges or their problems. Off puts the materials back. Only a view: nothing is saved. |
| **Edges Found** | With Edges on: for each mesh, how many edges of each kind it has. A yellow line: edges shared by three or more faces. Edges split although their UVs agree are only counted: a hard edge, a lightmap seam or a colour edge needs the split. |
| **Problems Found** | With Problems on: for each mesh, what was found. |
| **Tiny face ≤ (m²)** | A face with less area counts as tiny. At first 0.00000001. Raise it to mark more faces. Applied when you press Enter or leave the field. Kept for you in every project. |
| **Short edge ≤ (m)** | An edge shorter than this counts as short. At first 0.0001, a tenth of a millimetre. Raise it to mark more edges. Applied when you press Enter or leave the field. Kept for you in every project. |
| **Colours** | What each colour on the model means. |
| **Open Cleanup** | Opens the tab Cleanup with this model, where these faults can be repaired. The same button stands under **Check before Saving**. |

### LOD Levels

| Control | What it does |
|---|---|
| **LOD Levels** | The levels of the LODGroup: what each holds and when it is shown. |
| **Names & LOD levels** to | Where a new name, a moved object, an added or a removed level is written: the object in the scene (Instance) or one of its prefabs. A prefab is saved at once, without Undo, and the file as it was is kept. Your choice is kept. For an FBX placed in the scene there is nothing to choose, and it is a line: "Names & LOD levels → Instance". |
| **Open Prefab** | Opens the prefab on its own in Unity's Prefab Mode, with this tab on it. Every change there has Undo. Only for a copy of a prefab. |
| **Back to Scene** | Leaves the prefab and returns to the scene. Unity asks to save the prefab if it has to. |
| **Remake…** | Opens the box in which this level's meshes are made anew from LOD0. LOD0 itself has no such button. |
| **Remove** | Takes the level out of the LODGroup. Its objects stay and go to the level before (LOD0's to the next). The model is hidden at the same distance as before. Not there while the model has one level. |
| **Switches below (%)** | The height of the model on the screen, in percent, under which the next level is shown. Larger: the lighter level comes sooner. |
| **Hidden below (%)** | The same for the last level: under this height the model is not drawn. Smaller: it is seen from farther away. |
| **▲** | Moves this object to the level before. Off in LOD0. |
| **▼** | Moves this object to the level after. Off in the last level: add one first. |
| **+ Add LOD Level** | Adds an empty level after the last one. Until you move objects into it, the model is not drawn where that level is shown. The level before it may switch earlier to make room, and the model is never hidden sooner than before. A LODGroup holds eight at most. |

### The box of Remake

| Control | What it does |
|---|---|
| **Pixel error** | How far the new meshes may move the surface, in pixels of a screen 1080 pixels high, at the height the level starts to show. 1 at first, 0.25 to 8. Larger: a lighter mesh, a change easier to see. |
| **Remake This Level** | Makes the meshes of this level anew, in the background. The objects stay, their meshes are replaced: a level made by hand is lost. One Undo step. |
| **Cancel** | Closes the box. Nothing changes. |

### Hierarchy

| Control | What it does |
|---|---|
| **Hierarchy** | A name field for the root, each object in it and each collision mesh, with its level and triangles. |
| **Name** | The field beside each object holds its name. Type a new one: an orange icon says that it is not applied yet. The ending `_LOD1` makes a mesh a level, `_COL` a collision mesh. |
| **Apply Names** | Renames the objects whose names you typed. The number on the button says how many. **Names & LOD levels to** above it says where. |
| **Discard Names** | Forgets the typed names. No object changes. |
| **Normalize** | Brings names, scales, hierarchy and LODGroup to one form. Only the object in the scene, one Undo step. Off, with the reason in its tooltip, when an object would move or change its size. |

### Collision

| Control | What it does |
|---|---|
| **Collision** | The collision meshes of the model and the collider on its root. Changes here are made on the object in the scene. Only the buttons that move the collision to the origin of the model reach further: they change the FBX, or how it is imported. |
| **Convex** | Physics uses the mesh wrapped in film, without its hollows. Needed on an object that moves; on a building it closes doors and windows. A mesh named `_COL_Hull0` gets it by itself when you assign it. |
| **Collision Meshes** | The meshes found by their names (`_COL`, `_COL_Hull0`, `_Collider`, `_Collision`). |
| **Show collision mesh** | The tick beside a mesh of this list. It shows the mesh in the scene. The mesh is for physics only, so the tick is normally off. One Undo step. |
| **Assign** | Puts this mesh on the collider of the root. If the root has none, it gets one. |
| **Add MeshCollider to Root** | Adds a collider with the first mesh of the list. Only while the root has none. |
| **Use LOD0 as Collider** | Adds a collider with the full mesh. Only while the model has no collision mesh. Off when LOD0 has several meshes: one collider takes one. Slow for physics on a heavy model. |
| **Hide Collision Meshes** | Stops drawing the collision meshes. The colliders work as before. |
| **Move Collision to Model Origin in FBX** | For a collision mesh that stands away from the origin of the model: moves its origin there in the FBX, the shape stays in place. Asks first, tries the new file, then replaces the old one. No Undo. |
| **Move Collision to Model Origin on Import** | The same without touching the FBX: a list beside the file, used at every import. In place of the button above while Sidecar UV2 Mode is on in Project Settings. |
| **Put Back** | Empties that list and imports the model again: the meshes are where the FBX has them. |

### Mesh Sizes

| Control | What it does |
|---|---|
| **Mesh Sizes** | Meshes, vertices and triangles of each level. Only to read. |

### Check before Saving

| Control | What it does |
|---|---|
| **Check before Saving** | Four checks of the model. A save from this tab runs the first two itself. |
| **Check All** | Runs the four checks in the background. Reads and changes nothing. |
| **Meshes** | Objects of the LODGroup without a mesh, or whose mesh is gone. Stops the save. |
| **Materials** | Empty material slots and materials without a shader. Stops the save. |
| **Lightmap UVs** | Meshes without a map for baked light. Does not stop the save. |
| **Mesh faults** | Faces without area, unused vertices, false seams. Does not stop the save. |
| **Ping** | Points at the object in the **Hierarchy**. |
| **UV2 Transfer** | Stands under **Lightmap UVs** when a mesh has none. Opens the tab that makes them, with this model. |

Keys in the list **Collision Meshes**: Up and Down choose a mesh, Space shows or hides it, Enter assigns it.

## What is saved and where

- Names, levels and distances stand on the object in the scene, or in the prefab. Save the scene (Ctrl+S). **Overwrite FBX** does not write them into the FBX. The changes of a prefab are saved at once.
- The meshes made by **Remake…** and **Normalize** are only in the open scene, and saving the scene does not keep them. **Overwrite FBX** or **Export New FBX** writes them into a file. Close Unity before that, and they are lost.
- A save from this tab first looks for missing meshes and materials. If it finds one, a window says "The model cannot be saved yet", and no file is written.
- Ctrl+Z takes back every change of the object in the scene. It does not take back a change written into a prefab from the scene, **Move Collision to Model Origin** or **Overwrite FBX**. For those, keep the project in version control.

> The save writes what stands on the model's meshes, also from other tabs. A result that another tab still holds, such as new lightmap UVs, is saved in that tab.

## If something is off

- The model disappears when you move away a little: **Hidden below (%)** is too large. Set it to 1 or 2.
- The model is not seen at one distance and seen at others: a level is empty. Move an object into it or remove the level.
- Two versions of the model are drawn at once: the objects of a removed level went to its neighbour. Delete them, or move them to a level of their own.
- An object is drawn at every distance: it stands in no level. **Add LODGroup** leaves out a part with fewer levels than the others. Press Ctrl+Z, tick **Repeat the last LOD of parts that have fewer** and add the LODGroup again. Any other such object: check it in [Cleanup](cleanup.md), row **Scene**.
- Other copies of the prefab did not change: you set distances, and those go only to this copy. See "Change the prefab, not only this copy".
- All copies of the prefab changed, and you wanted one: **Names & LOD levels to** stood on the prefab. Undo does not help. Press **Show Backup** under that setting: the folder holds the prefab as it was before the last change, and its README.txt says how to put it back. The copies of the changes before stand beside that folder. After Unity was closed the button is gone and the copies stay: look in `Library/MeshLab/PrefabBackups` of the project, each folder is named by its time and the prefab.
- **Remake This Level** changed nothing: read the Console. "no renderer shares a name with a LOD0 mesh" means that the names do not match, for example `Wall_LOD2` without a `Wall_LOD0`.
- **Normalize** is off, "'Lamp' stands under 'Wall' and would move when that object's placement goes into its mesh": drag Lamp directly under the root in the **Hierarchy**.
- **Normalize** is off, "The root's scale cannot go into 'Lights'": set the scale of the root to 1 in the Inspector first.
- **Normalize** is off, "'Crate' has a Box Collider, which would move or change its size": take the collider off, press **Normalize**, add the collider again.
- **Normalize** is off, "'Crate' has a Light, which would move: a placement goes only into meshes.": make an empty object right under the root and put the Light on it. The same is said of a Reflection Probe, an Audio Source, a Particle System or a second LODGroup.
- **Normalize** is off, "'Crate' has a mesh change that is not in the FBX yet": press **Overwrite FBX** first.
- **Add LODGroup**, **Apply Names**, **Normalize**, **Open Prefab** or the buttons of the levels are off, and the tooltip begins with "Not saved yet": another tab holds a result that would be lost. The tooltip names it. Save it, or drop it in its tab.
- "Crate_COL sits away from the model's origin": on the root's collider the mesh would land in another place. Let Cleanup give that object a collider of its own, or press the button under the message.
- "2 meshes not checked: … Turn on Read/Write in the FBX's import settings.": select the FBX in the **Project** window, tick Read/Write in the Inspector, press Apply.
- "The model cannot be saved yet": the window lists what is missing. Open **Check before Saving**: **Ping** shows each object.
- The save buttons are off: read the line under them. "This model has no FBX file" means that the meshes come from another place, and Mesh Lab saves only into FBX files.

## Good to know

- A LODGroup holds eight levels: LOD0 to LOD7.
- Typed names wait while you look at another object. They are lost when the window closes or scripts compile.
- **Show on Model** does not work on skinned meshes (characters with bones).
- The save needs Unity's package FBX Exporter (`com.unity.formats.fbx`).
