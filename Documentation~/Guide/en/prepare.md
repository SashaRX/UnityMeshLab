<!-- page tab=prepare order=70 -->
# Prepare: bring many models to one standard

Takes FBX models, checks each one by the rules of your project, repairs it and makes a prefab with colliders beside it, ready for your levels. One model or a hundred, the same way every time.

## When to use it

- New models came into the project, and each needs the same things: import settings, the project's materials, colliders, a prefab.
- You want a list of what is wrong with many models. **Preview** gives it and changes nothing.
- Models should be prepared by themselves when they come into the project.

Prepare shows no model and has nothing to adjust by eye. To work on one model by hand, take another tab:

- look for faults and mend them in the scene: [Cleanup](cleanup.md);
- choose how light each LOD is: [LOD Gen](lod-gen.md);
- make or change the lightmap UV: [UV2 Transfer](uv2-transfer.md);
- choose the shape of the colliders: [Collision](collision.md);
- move the pivot, rename or rearrange the parts: [reStruct](restruct.md).

LODs, a lightmap UV and collision made in these tabs are safe: Prepare adds its own only to a model that has none.

## What you need first

1. The models are selected in the **Project** window. Select the files: a selected folder counts as nothing. Click a file in the folder and press Ctrl+A to take them all; files that are no model or prefab are ignored.
2. A **recipe** takes them. A recipe is a set of rules in Project Settings: which steps run and with what settings. It is chosen by the model's name and folder. A project starts with one recipe, "Static meshes", for names that begin with `SM_`.
3. The project is in version control. Apply writes into the FBX files, and there is no Undo for a file.

The package FBX Exporter comes with Mesh Lab. If it was removed, the steps that write into the FBX (Fix, LOD, Collision) are skipped.

## The short way

1. Click an FBX in the **Project** window, or several with Ctrl.
2. Open **Model > Prepare**. The box **Selected** lists the models. On the right of each row stands its recipe.
3. If a row says "no recipe", press **Add a Recipe for This Folder…**. Look through the recipe in Project Settings and come back.
4. Press **Preview**. Nothing is changed. The right side shows what each step would do.
5. Read the lines marked **!** and ✗. Under them stands why it matters and how to mend it. ✗ stops Apply, **!** does not.
6. Press **Apply**. If FBX files are to be replaced, it asks once and lists them: press **Save All**.
7. Look beside the FBX in the **Project** window: there is a prefab now. Place this prefab in your levels, not the FBX.

## What you get

An example: `SM_Old Chair.fbx`, prepared with the recipe a project starts with.

- `Old_Chair.prefab` beside the FBX, marked Static, with a collider for each collision mesh of the file. Collision meshes have names that end in `_COL`. The prefab is a variant of the FBX: when the model changes, the prefab follows.
- If the file has no collision mesh, its lightest LOD collides, or the model itself when it has no LODs.
- The model wears the project's materials, where there are any with the same names.
- The FBX has lost its cameras, its lights and its empty objects. With nothing to take out or repair, the file is not touched.

What you do not get until you ask for it: LODs, a lightmap UV, made collision (steps 5, 6 and 7 are off) and new import settings (step 3 needs a preset chosen in the recipe).

## Read the result

The first line sums up the run: "Preview at 14:03:22: 3 models, 2 would change, 1 would be stopped by errors. Nothing has been changed."

For one model a row stands for each step. A row with something to tell opens at a click; one with a warning or an error is open already.

- ✓ done, or there was nothing to do
- · planned, not done yet
- **!** a warning: look at it, but the model is prepared
- ✗ an error: it stops Apply
- ⏭ skipped, with the reason beside it
- ↻ out of date: something changed since

For several models there is a table: a row per model, a column per step. Click a row, or move with Up and Down, and the report of that model stands under the table. After a run the first model with an error, or else with a warning, is picked for you.

The result goes when Unity compiles scripts or the window closes. The report of every model is also in the Console.

## Take a model no recipe takes

A recipe looks at the name and the folder of a model. `Bench.fbx` does not begin with `SM_`, so the first recipe leaves it alone, and Preview is off when nothing else is selected.

- Quick: **Add a Recipe for This Folder…**. The new recipe takes every model in that folder and below it, with the usual steps on. No model changes yet.
- By hand: **Edit Recipes…**, then **Add Recipe**, fill in **Name** or **Folder**, press **Count Models** to see how many it takes. When two recipes fit a model, the upper one is taken.

A recipe belongs to the project: everyone who works on it gets it. All its settings are on the page [Project Settings and menus](settings.md).

## Add LODs, a lightmap UV or collision

These steps are off because they add new geometry or UVs to every model of the recipe.

1. Press **Turn On** in the row of the step. This changes the recipe, for every model it takes from now on.
2. **Edit Recipes…** holds the settings: how many LODs, what kind of object the collision is for.
3. For the lightmap UV also turn on **Sidecar UV2 Mode** (Project Settings > Mesh Lab > Saving). Without it the UV is gone after the next import of the model.
4. Press **Preview**: the row says what would be made. The making itself takes place in **Apply**.

A model that has LODs keeps them, and the same holds for a lightmap UV made in UV2 Transfer and for collision. To make them anew, go to the tab that makes them.

## Prepare things that move

The recipe a project starts with is for things that stand still: it marks the prefab Static, and a plain `_COL` mesh becomes a Mesh Collider that is not convex. A crate that is thrown or a door that opens needs something else, or it does not move, or falls through the floor.

1. Keep moving models in a folder of their own, and select them. Press **A Recipe of Their Own for This Folder…**. It copies the recipe that takes them now, for this folder and those below it, puts the copy above the old recipe and opens it in Project Settings. The old recipe and the models do not change.
2. Under **9 Prefab** turn off **Static**. A prefab that is Static already stays so: clear the mark in its Inspector.
3. For models without collision turn on **7 Collision** and set **Kind of Object** to Dynamic Prop (several lumps: a chair, a cart) or Dynamic Simple (one lump: a crate, a can). Both make convex shapes.

The button is there when every selected model has a recipe and at least one of these recipes goes by the name alone. It is off when the models lie in several folders or take different recipes, and its tooltip says which: select the models of one folder that take one recipe. A folder that holds one of the models counts together with the folders inside it. Models that lie straight in `Assets` need a folder first. If their recipe names a folder itself, do it by hand: **Edit Recipes…**, **Add Recipe**, write the folder of the moving models into **Folder**, and put the recipe above the general one with **↑**, or the general one takes the models first.

A model that brings its own `_COL` mesh keeps it. Make a convex one in [Collision](collision.md).

## Leave a step out once

Untick the step. It is left out of Preview and of the next Apply, then the tick comes back. The line "Without: Fix" over the buttons reminds you. To turn a step off for good, turn it off in the recipe.

If your model carries lights or empty objects you need, untick **2 Fix** or change **Scene Cleanup** in the recipe before Apply.

## See a fault on the model

Preview names an object and a number ("12 faces without area"), and you want to see where they are.

1. Drag the FBX into a scene and select it in the **Hierarchy**. If you prepare a prefab, place the prefab.
2. Press **Preview** and open the finding.
3. Press **Show in Scene**. The faces, edges or vertices are drawn on the object, and the Scene view goes to them. **Hide** takes the drawing away.

It works for faults of the mesh: Flipped normals, Degenerate faces, Tiny faces, Short edges, Unused vertices, Non-manifold edges, Lightmap UV outside [0,1].

## Prepare an object in a scene

Select it in the **Hierarchy** and use the same buttons. No prefab is made. The object gets its colliders, is marked Static if the recipe says so, and loses the prefix `SM_` in its name.

The steps that work on the file still work on it: the FBX of the object and its import settings change, and with them every other place the model is used. Ctrl+Z takes back what changed on the object, not in the file. Save the scene afterwards.

## Prepare again after a new export

A new export from the 3D program replaces the FBX, and everything Prepare wrote into it is gone: repairs, LODs, collision. The prefab stays but has lost the same parts.

- When LODs or collision are lost, the tab shows the box **Exported Again**. Press **Prepare Again**.
- When only repairs are lost, nothing says so. Select the model and press **Apply**.

The note of what was written is kept on this computer. On another one the box does not appear.

## Prepare new models by themselves

In the recipe turn on **Run on First Import**. A model whose file is new to the project is then prepared in the background right after its import.

It asks nothing before it writes the FBX, and the result is only in the Console. A file exported again over an old one is not new, and neither is a model that comes from version control with its `.meta` file: nothing runs for them.

## Tell the game what a collider is made of

For a game that plays a sound or an effect by what is hit. The step Colliders puts a component of your game on each collider and sets one field of it to an asset, for example `Wood`.

1. In Project Settings > Mesh Lab > **Prepare: Collider Surfaces** fill in the component, its field and the type of the asset. Ask your programmer for these three names.
2. Name the parts so that the material can be read: `Seat_Wood_COL`, `Frame_Metal_COL`.
3. Preview: the row Colliders says which surface each collider gets.

The surface is read from the name of the collision mesh, then from the names of the part's materials, then from the name of the model. The first word that is known decides. One collider has one surface: a chair of wood and metal needs two collision meshes. A surface that is set already stays.

## Controls

### Exported Again

The box stands here only after a new export took LODs or collision away.

| Control | What it does |
|---|---|
| **Prepare Again** | Selects these models and applies the recipe: what is missing is made again. It asks before an FBX is replaced. |
| **Leave as Exported** | The new file is right as it is: the box goes, and nothing is changed. |

### Selected

| Control | What it does |
|---|---|
| **Selected** | The models, prefabs and scene objects the buttons work on, each with its recipe on the right. Six are listed, the rest counted. Click a name to find it. The pointer on the recipe tells why it was chosen. |
| **Add a Recipe for This Folder…** | Adds a recipe for every model in the folder and below it, and opens it in Project Settings. Changes no model. Shown when a model takes no recipe. |
| **A Recipe of Their Own for This Folder…** | For models that need other steps than the rest, such as things that move. Copies their recipe for the folder and below it, puts the copy above the old one and opens it in Project Settings. Changes no model. Shown when every selected model has a recipe and at least one of these recipes names no folder. Off when the models take different recipes, or lie in several folders none of which holds all the others. |

### Steps

They run from top to bottom. A tick means the step is on. Unticked and grey: the recipe has it off.

| Control | What it does |
|---|---|
| **1 Validate** | Checks the model against the list of requirements in the recipe. Changes nothing. An error stops Apply, unless a step below can mend it; then the model is checked again after that step. |
| **2 Fix** | Repairs the FBX file: converts it to metres if it is in centimetres, takes out cameras, lights, empty objects and textures packed inside that also lie beside it, removes faces without area from collision meshes, moves a lightmap UV that sticks out a little back onto the edge. What a scene or a prefab uses stays. |
| **3 Preset** | Gives the model the import settings of a preset asset chosen in the recipe. Without one it is skipped. The links to materials and the avatar stay. |
| **4 Materials** | Connects each material of the FBX to the material of the project with exactly the same name, the nearest by folder when there are several. With none of that name the model keeps its own, with a warning. |
| **5 LOD** | Off at first. Makes lighter copies for a model that has none and writes them into its FBX. Two at first, with about a third and a ninth of the triangles. |
| **6 UV2** | Off at first. Makes a lightmap UV, as **Make Lightmap UVs** in UV2 Transfer does, for a model that has none from there. It is kept in a file beside the FBX (the sidecar). |
| **7 Collision** | Off at first. Makes collision meshes for a model that has none and writes them into its FBX: as you set the model up in the tab Collision, else for the kind of object named in the recipe. |
| **8 Colliders** | Puts a collider on the prefab for each collision mesh, the largest on the root, and stops these meshes from being drawn. A mesh named `_COL` becomes a Mesh Collider that is not convex. A hull (`_COL_Hull0`, `_COL_Hull1`…) becomes a convex one, or a box, a sphere or a capsule when it has that shape. A Mesh Collider on the root that has lost its mesh is removed. For an FBX the step needs step 9, because an FBX cannot hold colliders. |
| **9 Prefab** | Makes the prefab beside the FBX, or brings it up to date if it is there. Marks it Static while **Static** is on in the recipe: the line beside the step then says "makes a Static prefab beside the FBX". A prefab you selected is changed in place. A scene object gets no prefab. |
| **Turn On** | Turns the step on in the recipe, for every model the recipe takes from now on. Saved at once. |
| **What the Steps Do** | The same list in the tab, unfolded. |
| **Edit Recipes…** | Opens Project Settings at the recipe of the selected model: which models it takes, its steps with their settings, the requirements. |

### Under the steps

The line over the buttons says what Apply would write: "Writes 3 FBX files, 3 prefabs and the import settings of 2 models. No Undo."

| Control | What it does |
|---|---|
| **Tick Again** | Puts the steps you unticked back into the runs. Off while a run goes on. |
| **Preview** | Shows what Apply would do, model by model. Changes nothing. |
| **Apply** | Makes the changes. It goes by the Preview on screen. If there is none, or it is out of date, it looks at the models first; when a recipe or a file changes meanwhile, it writes nothing and says so. It asks before it replaces an FBX; import settings, prefabs and scene objects are changed without a question. |

### The result

| Control | What it does |
|---|---|
| **Model** | The column of the names. A click on the title of any column orders the table by it, a third click brings back the order of the run. |
| **Result** | How the model came out: ok, changed, would change, warning, error, not applied (stopped before anything was written), in part (the file changed, the prefab was not made), no recipe, not reached (the run was cancelled before it). |
| **Save CSV…** | Saves the table as a file for a spreadsheet, with what each step found. |
| **Show in Scene** | Draws the fault on the object in the Scene view and goes to it. Only for an object that stands in a scene. |
| **Hide** | Takes that drawing away. |
| **Move UVs In** | Moves all lightmap UVs that stick out of the square onto its edge, in the FBX of this model, and previews again. Good for UVs a little outside. Far outside, their faces are squashed flat: make a new layout in UV2 Transfer. It asks first; no Undo. |
| **Open Recipe** | Opens the requirements of the recipe, where the check that failed can be set to Warning or Off. |

### The question before an FBX is replaced

| Control | What it does |
|---|---|
| **Save All** | Replaces every file of the list and prepares all models. |
| **Save Selected** | There when several files are listed. Replaces only the ticked files. The models of the others are left out of this run altogether. |
| **Cancel** | Nothing is written, no prefab is made. |
| **All ticked** | There when several files are listed. Ticks or clears every file at once. |
| **Ping** | Shows the file in the Project window. |

## What is saved and where

- **The FBX**: repairs, LODs, collision meshes (steps 2, 5, 7). It is replaced whole or not at all. No Undo, and Prepare keeps no copy of the old file.
- **Its import settings** (the `.meta` file): steps 3 and 4. No Undo.
- **The sidecar**, a file beside the FBX with `_uv2data` at the end of its name: the lightmap UV of step 6. No Undo.
- **The prefab** beside the FBX: steps 8 and 9. No Undo.
- **A scene object**: one step of Undo, "Prepare" with the name of the object. Save the scene.
- **The recipe**: `ProjectSettings/MeshLabSettings.asset`, saved at once. Commit it, so that others prepare models the same way.

There is no **Overwrite FBX** button in this tab: **Apply** writes the files itself.

## If something is off

- **Preview and Apply are off.** The line under them says why: nothing is selected, no recipe takes the selection, or another job runs. For a job, wait or press **Cancel** in the strip at the bottom of the window.
- **"Nothing selected", though a folder is selected.** Select the files in it.
- **"Not applied, nothing was changed: Validate found errors (Node scale); fix them and apply again."** No file was touched. Mend the model in the 3D program, or decide that this is no rule of your project: **Open Recipe** and set the check to Warning.
- **"Partly applied: the model's FBX and import settings were changed, the prefab was not made."** An error was left after the repairs. The names of the checks stand in the same line. Mend them and press **Apply** again.
- **"no preset chosen in the recipe"** in the list of steps and in the result. Step 3 has nothing to do. That is not a fault. To use it, see **Importer Preset** in [Project Settings and menus](settings.md).
- **"the project has no material of that name: the model keeps its own".** Make a material with the name of the model's material, or rename one, and apply again.
- **"Needs 9 Prefab: an FBX keeps its colliders in its prefab."** Tick step 9, or turn it on.
- **"something else is in the variant's place: it is not a prefab variant of this model; move or rename it".** A prefab of that name was made another way. Move it, or select it and prepare it instead of the FBX.
- **"left in the file:" and a reason.** Fix wanted to take an object out, but a scene, a prefab or a bone needs it. If an open scene is not saved, save it and apply again.
- **An object in the scene lost its lights after Apply.** They were in the FBX and Fix took them out. Bring the FBX back from version control and see "Leave a step out once".
- **"Out of date: SM_Chair changed since. Press Preview to look again."** A file, an object or a recipe changed after the run began. For a recipe it says "the recipe 'Static meshes' changed", also when the import preset it uses was edited.
- **"Nothing was applied: SM_Chair changed while Prepare looked at the models. Press Apply again."** You exported the model, or edited a recipe, after you pressed **Apply** and before the question. No file was written. Press **Apply** again.
- **"Result of an earlier selection"** and names. You selected something else since. Press **Preview** for what is selected now.
- **The prefab does not move, or falls through the floor.** See "Prepare things that move".
- **A cancelled Apply.** Models that were done stay done. Press **Apply** again for the rest.

What the usual checks ask of the model:

- **Node scale**: apply (freeze) the scale of the objects in the 3D program.
- **Units**: the step Fix converts the file to metres, if **Convert to Metres** is on in the recipe. The model in Unity and the prefabs made of it stay as they are. If the result warns of a lightmap UV laid out anew, bake the light again. When a file cannot be converted, the line of Fix says why: export it in metres.
- **Missing lightmap UV**: make it in UV2 Transfer, turn on step 6, or tick Generate Lightmap UVs in the model's import settings. Not needed when nothing is baked.
- **Lightmap UV outside [0,1]**: up to 0.02 the step Fix moves it in. Farther out, make a new layout with **Make Lightmap UVs** in UV2 Transfer.
- **LOD not reduced**: a level has as many triangles as the one before it, or more. Make it lighter in LOD Gen, or remove it.
- **LOD reduced too little**: a level keeps more than 80% of the triangles of the one before it. It costs memory and saves little. A warning.
- **Smoothing groups**: turn them on in the FBX export of the 3D program.
- **Names**: two objects under one parent have the same name. Rename one.

## Good to know

- You can go on using Unity, and other tabs, while a run goes on. Its progress and **Cancel** are in the strip at the bottom.
- Selecting a prefab or a scene object does not protect its FBX: steps 2 to 7 change the file the object is made from, or its import settings.
- A binary FBX is needed to take out cameras and the rest. One saved as ASCII text is left as it is, with a note.
- Other model files (`.obj`, `.blend`) go through Validate, Preset, Materials, Colliders and Prefab, but nothing is written into them.
- The menu **Tools > Mesh Lab > Prepare > Apply** does the same for the selection. It looks at the models first, then asks with the same window before it replaces FBX files. It runs every step of the recipe: a tick you took off in the tab does not count there, and the result is in the Console.
- **Tools > Mesh Lab > Validate Models** runs step 1 alone and shows the result here, also for models no recipe takes.
