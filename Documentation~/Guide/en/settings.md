<!-- page order=200 -->
# Project Settings and menus

What holds for the whole project: which tabs are shown, how files are saved, the recipes of Prepare, how a level is read. And what each item of the Mesh Lab menus does.

## Where the settings are

Press **Settings** at the top right of the Mesh Lab window, or open **Edit > Project Settings > Mesh Lab**.

The page has ten parts. The header of a closed part says what is set in it. When a tab opens the page (for example with **Edit Recipes…** in Prepare), the part it is about is open and the others are closed. Click a header to open a part.

A change is saved at once, into `ProjectSettings/MeshLabSettings.asset`. There is no Save button and no Undo. The file belongs to the project: commit it, and the whole team works by the same settings. Two of them, **Log Level** and **Fast Ray Queries**, are yours alone.

## What to look at in a new project

Mesh Lab works without a visit here. Three things pay off early:

1. **Texels per Meter** (Defaults): set it to the Lightmap Resolution of your scenes, so that new lightmap UVs fit them.
2. **Sidecar UV2 Mode** (Saving): turn it on when models are exported from the 3D program again and again and their lightmap UVs come from UV2 Transfer. They then outlive a new export.
3. **Prepare: Recipes**: name the models your project has. The recipe a project starts with takes only names that begin with `SM_`.

## Write a recipe

A recipe says what [Prepare](prepare.md) does with a model, and which models it is for.

1. Press **Add Recipe**, or in the tab Prepare **Add a Recipe for This Folder…**. For models that a recipe takes already but that need other steps, such as things that move, press **A Recipe of Their Own for This Folder…** there: you get a copy of their recipe for that folder, above the old one.
2. Fill in **Name**, **Folder** or both. With both empty it takes no model.
3. Press **Count Models** to see how many it takes, and which is the first.
4. Move it above a wider recipe with **↑**. A model takes the first recipe of the list that fits.
5. Go through the nine steps and tick what you need. The settings of a step show while it is on.
6. Open **Requirements** under **1 Validate** and decide which faults stop a model and which only warn.
7. Go to the tab Prepare, select a few of the models and press **Preview**. It changes nothing.

Patterns in **Name** and **Folder**:

- `*` stands for any characters, `?` for one: `SM_*`, `Prop_??`.
- `*` alone as the name takes every name.
- In a folder `*` is part of one folder's name, `**` any folders: `Assets/Levels/*/Props`.
- Several patterns stand with `;` between them. Upper and lower case are the same.
- A folder takes the folders below it too.

## Make an importer preset

The step **3 Preset** gives every model the same import settings. It needs a preset, an asset of Unity.

1. Select one model in the **Project** window and set it up in the Inspector.
2. Press the slider icon at the top right of the Inspector and save the settings as a preset.
3. Put the preset into **Importer Preset** of the recipe.

## The settings, part by part

### Tabs Shown

A tick for each tab: Start, Cleanup, reStruct, LOD Gen, UV2 Transfer, Collision and the others, in the order of the window. Untick what this project does not need. What a hidden tab has saved stays as it is, and a tick brings the tab back.

Under a ticked tab may stand "Not shown:" with a reason: a library it needs is off, see **Shared Libraries** in the part Debug. The tab Diagnostics shows only while **Show Debug UI** is on.

### Saving

| Control | What it does |
|---|---|
| **FBX Format** | How Mesh Lab writes every FBX. Binary (at first) is smaller and loads faster. ASCII is text: larger, but version control can compare two versions. |
| **Sidecar UV2 Mode** | Off at first. On: the lightmap UV of UV2 Transfer is also kept in a file beside the model, its name with `_uv2data` at the end, and is put back at every import. It outlives a new export from the 3D program. Off: a lightmap UV that is not saved into the FBX is gone after the next import. Adding or removing the import step reimports all models. When the step stays for collision, Mesh Lab asks to reimport only FBX files with saved UVs. This ends temporary previews on those files. Commit the sidecars together with the models, and the ProjectSettings folder with them. |
| **Take Mesh Lab out of the Import** | Shown only with **Sidecar UV2 Mode** off, while Mesh Lab still takes part in the import of the models. Sidecars that keep collision at the model's origin need that. When none does any more, press it. Unity then imports every model again, once. It asks first. |

### Defaults

What a tab starts with. A change counts from the next time the Mesh Lab window is opened. A model that has settings of its own keeps them.

| Control | What it does |
|---|---|
| **Texels per Meter** | UV2 Transfer: how fine a new lightmap layout is, 10 at first. Set it to your scenes' Lightmap Resolution. |
| **Atlas Resolution** | UV2 Transfer: the side of the layout in pixels, 256 at first. Counts only where a layout has a fixed resolution in place of texels per meter. |
| **Island Spacing** | The gap between two UV islands in pixels, 2 at first. Too small, and the light of one island bleeds into the next. Too large wastes the lightmap. |
| **Border Spacing** | The gap between the islands and the edge of the layout in pixels, 0 at first. |
| **Atlas per Mesh** | On: each mesh of a model gets a lightmap layout of its own. Off (at first): they share one. |
| **Occlusion Channel** | Where the tab Baking writes its shading: Vertex Color (at first) or a UV set. |
| **Occlusion Component** | Which number of that channel takes it: R (at first), G, B, A or all three colours. For a UV set X or Y. |

### Scene Rules

How the tabs [Light Probes](light-probes.md) and [Visibility](visibility.md) read your level: which objects are rooms, which hold the walls, what is one piece of furniture.

Both tabs work without any names. A new project has example names from another one here: put in yours, or empty the fields that do not fit your levels. Names must match exactly, capital letters too. Several stand with commas between them.

"No active object of this name in the open scene" under a field means that nothing in the scene you have open is called this. It is a leftover example, a typing error, or a name of another level.

| Control | What it does |
|---|---|
| **Room Name Prefix** | An object whose name begins with this is a room, and Light Probes lists it by its name. At first `Area_`. Empty: no room is known by its name, and the tab finds the rooms by itself. |
| **Open Ground Container** | What is named as a room but stands under an object of this name is the street, not a room. At first `OutdoorArea`. |
| **Shell Container** | What stands under it is walls, floors and ceilings. The rest is furniture. At first `StaticModules`. |
| **Object Container** | Each object directly under it counts as one thing, for example a chair with all its parts. What stands under none of them counts with the topmost object it is in. At first `StaticModules`, `StaticProps`, `DynamicProps`. |
| **Glass Word** | A material with this word in its name is glass: a window and not a wall. Capital letters do not matter here. At first `glass`. |
| **Transparent Is Glass** | On (at first): every transparent material is glass, whatever its name. Turn it off when walls or leaves have transparent materials. |
| **Ignored Namespace** | Objects with a component of this C# namespace are left out, for example the helpers of another probe tool. Ask a programmer. At first `MagicLightProbes`. |
| **Probe at Centre** | Components of things that move or break, such as a door: the name of the script. An object that has one gets a light probe in its middle, and a door leaf that is part of the bake gets two, one on each side. For Visibility the object is a door too: it hides nothing while **Doors are open** is on. Empty at first. |
| **Reference Root** | The top object of probes placed by hand, marked by sphere colliders, to compare a result with. Not needed for ordinary work. At first `Probs`. |
| **Player Layer** | The layer of the player's body. What does not collide with it does not stop the player. Layer 3 at first, so check it before the first run: with a wrong layer walls may not stop the player. |

### Player

The player of your game, whose eyes [Visibility](visibility.md) looks through: how high the camera is, how high a jump goes, how far the player sees. The numbers are those of the box Player in that tab and are explained there. Whoever opens the project starts from them, so a level gives the whole team the same result. Numbers typed in the tab itself stay on that computer until **Set for the Project** is pressed there.

### Prepare: Recipes

First what stands around the recipes and at the head of each:

| Control | What it does |
|---|---|
| **Add Recipe** | Adds a recipe at the end of the list. It takes no model until **Name** or **Folder** is filled in. |
| **↑** | Moves the recipe up. Of two that fit a model the upper one is taken. |
| **−** | Removes the recipe, after a question. The models it prepared stay as they are. |
| **Recipe** | What it is called, here and in the results. |
| **Name** | The names of the models it takes, `SM_*` in the first recipe. |
| **Folder** | The folder its models are in or under, such as `Assets/Art/Props`. Empty: any folder. |
| **Count Models** | Looks through the project and says how many models it takes. |
| **Run on First Import** | Off at first. Prepares a model by itself when its file is new to the project. It writes the FBX without asking. |

The nine steps:

| Control | What it does |
|---|---|
| **1 Validate** | Checks the model against the **Requirements** below. |
| **2 Fix** | Repairs the FBX file, with the next three settings. |
| **Convert to Metres** | On. A file exported in centimetres or another unit is converted to metres. In Unity nothing changes: size, objects, colliders, LODs, lightmap UVs of the file, animation and the prefabs made of the model. Mesh Lab imports the file both ways first and compares; if anything differs, the file is left alone and the result says why. On a model with Mesh Compression the shading may change a little, within what the compression changed already. A lightmap UV that Unity generates may be laid out anew: the result warns of it, and the light has to be baked again. No Undo. |
| **Move UVs Within** | How far a lightmap UV may stick out of its square and still be moved onto the edge. 0.02 at first, two hundredths of the lightmap. Farther out it stays an error, since its faces would be squashed. |
| **Scene Cleanup** | What is taken out of the FBX: Cameras And Lights, Hidden Objects, Empty Dummies, Animation, Embedded Media (textures packed inside that also lie beside the file). At first all but hidden objects and animation. Add Animation to them only for models that never move. What a scene or a prefab uses stays, and so does what an animation moves, as long as the animation stays. |
| **3 Preset** | Gives the model the import settings of a preset. |
| **Importer Preset** | The preset. Empty: the step does nothing. |
| **Apply LOD Percentages** | Also takes from the preset how large the model is on the screen when a LOD switches. Off (at first): each model keeps its own. |
| **4 Materials** | Connects the FBX to the project's materials by name. No settings. |
| **5 LOD** | Makes LODs for a model without. Off at first. |
| **Levels** | How many LODs to make after LOD0, 2 at first: about 1/3 and 1/9 of the triangles, then 1/27 and 1/81. |
| **6 UV2** | Makes a lightmap UV for a model that has none from UV2 Transfer. Off at first. Turn on **Sidecar UV2 Mode** with it, or the UV lasts until the next import. |
| **7 Collision** | Makes collision for a model without. Off at first. |
| **Kind of Object** | What the collision is for, see the list below. Counts for models that were not set up in the tab Collision. |
| **8 Colliders** | Turns collision meshes into colliders on the prefab. |
| **Surfaces** | On at first. Tells each collider what it is made of, once **Prepare: Collider Surfaces** is filled in. |
| **Fallback LOD** | Which LOD collides when the model has no collision mesh. Coarsest (at first) is the lightest one. |
| **9 Prefab** | Makes the prefab beside the FBX. Off: the FBX gets no colliders either. |
| **Static** | On at first. Marks the object and everything under it Static. Turn it off in a recipe for things that move. |
| **LOD Components** | On at first. Adds the components listed under **Prepare: LOD Group Components**. |

**Kind of Object**:

- Static Prop: stands still, such as furniture or a machine. Follows the shape within 2% of a part's size and leaves small pieces out.
- Architecture: the player walks on it, such as stairs or a floor. Follows the shape within 1%, for about 1.6 times the triangles.
- Rubble: rocks, ruins and heaps, where no separate pieces can be told apart. A closed skin is wrapped around the mesh. Slower than the others.
- Dynamic Prop: moves and has several lumps, such as a chair or a cart. Up to 8 convex shapes a part.
- Dynamic Simple: moves and is one lump, such as a crate or a can. One convex shape a part, the cheapest.

### Requirements

The fold under **1 Validate**. Each check is Off, Warning or Error. A model with an error is not prepared, one with a warning is, and the result says so. Point at the name of a check to read why it matters.

| Control | What it does |
|---|---|
| **Finite values** | Error. A vertex with a broken number breaks light and collision. Export the mesh again. |
| **Degenerate faces** | Error. Faces without area. |
| **Tiny faces** | Warning. Faces up to 0.01 mm². The number can be changed. |
| **Short edges** | Warning. Edges up to 0.1 mm: usually two vertices that should be one. |
| **Unused vertices** | Warning. Vertices that belong to no face. |
| **Non-manifold edges** | Warning. An edge shared by more than two faces: a face inside, or a doubled surface. |
| **Flipped normals** | Warning. Faces that are lit from the wrong side. |
| **Concave faces** | Warning. Polygons with a dent: each program cuts them into triangles its own way. |
| **Vertex limit** | Error. More than 65535 vertices in one mesh. |
| **Channels** | Error. The mesh lacks one of the three marked beside it: UV0 (the texture UV), Normals, Tangents. A click on one of them asks for it or not. |
| **Missing lightmap UV** | Warning. Turn it Off when the project bakes no light. |
| **Lightmap UV outside [0,1]** | Error. The lightmap UV sticks out of its square and takes the light of other objects. |
| **Import scale** | Error. Scale Factor is not 1, or Convert Units is off, in the model's import settings. |
| **Units** | Warning. The file is not in metres. The size in Unity is right all the same. The step Fix converts it. |
| **Node scale** | Error. An object of the model is scaled or mirrored. Apply the scale in the 3D program. |
| **Size** | Warning. The model is smaller than 0.01 m or larger than 200 m: usually wrong units. |
| **Smoothing groups** | Warning. The FBX was exported without them. |
| **Names** | Warning. Two objects under one parent have the same name. |
| **LOD chain** | Warning. A part lacks a LOD that the other parts have. |
| **LOD not reduced** | Error. A LOD has as many triangles as the one before it, or more. |
| **LOD reduced too little** | Warning. A LOD keeps more than 80% of the triangles of the one before it. The number can be changed. |

The levels above are those of a new recipe. A recipe saved by an older version keeps what it had.

### Prepare: Collider Surfaces

For a game that plays a sound or an effect by what is hit. How it works: "Tell the game what a collider is made of" in [Prepare](prepare.md).

| Control | What it does |
|---|---|
| **Component** | The component of your game that holds the surface, by its class name. Empty (at first): colliders get no surface. |
| **Field** | The field of that component that takes the asset, named as in the code, for example `_surface`. |
| **Asset Type** | The class of the surface assets. |
| **Surface Words** | Which word in a name stands for which asset. At first wood, concrete, metal, glass, plastic, tile and cardboard, each for an asset of the same name. A word is found at the beginning of one word of the name: `wood` finds `Crate_Wooden`, but `reinforced_concrete` is two words and finds nothing. |
| **Add Surface Word** | Adds a row: the word on the left, the name of the asset on the right. |

A line under the three names says whether they were found in the project. **−** beside a word removes it.

### Prepare: LOD Group Components

| Control | What it does |
|---|---|
| **Add Component** | Adds a line for a component that step **9 Prefab** puts on the object with the LODGroup, for example a lightmapper's setting that lets LODs share one bake. Type its class name. The line below says when the project has no such component. |

The list is empty at first. **−** takes a line off it. Prefabs that have the component keep it.

### AI Agents

For an AI agent that works in the project, such as Codex or Claude Code. The page [AI agents](agents.md) says what one can do and how to connect it.

| Control | What it does |
|---|---|
| **Add Agent Instructions** | Writes the file that tells an agent how to work with Mesh Lab into two folders of the project, `.claude/skills/mesh-lab` and `.agents/skills/mesh-lab`. Off while the files are there as this version of Mesh Lab has them. When they are another version's or were edited, it asks and replaces them. |

### Debug

| Control | What it does |
|---|---|
| **Show Debug UI** | Off at first. Shows the tab Diagnostics and more folds in other tabs, and makes the menu **Tools > Mesh Lab > Diagnostics** work. Made for the work on Mesh Lab itself. |
| **Log Level** | How much Mesh Lab writes to the Console, Info at first. Choose Verbose before you repeat a problem you want to report. The same as **Log** in the window. Yours alone. |
| **Fast Ray Queries** | On at first. Visibility, Light Probes, Baking and the shadows of the 3D view ask what is hidden, near or in shadow. With this on, that search goes many times faster. Turn it off only to compare; what is loaded already keeps its way until it is loaded again. The line below says whether it works on this computer. Yours alone. |
| **Shared Libraries** | The inner parts of Mesh Lab. Leave them on: one that is off takes away every tab that needs it. |
| **Delete All Sidecars** | Deletes every `_uv2data` file of the project. It counts them and asks first. Lost with them: lightmap UVs and collision that were not saved into the FBX, and the settings kept for each model. The FBX files stay, and so does **Sidecar UV2 Mode**: a new sidecar is made when a lightmap UV is saved again. No Undo. |
| **Reset to Defaults** | Puts this page back to what a new project has, all but **Log Level** and **Fast Ray Queries**. Your recipes, scene names, surfaces and hidden tabs are lost. Models, sidecars and scenes stay. It asks. No Undo. |

## The menu Tools > Mesh Lab

An item is grey while nothing it can work on is selected. With a scene object selected, **Validate Models** checks the prefab or the model it is a copy of, and the items under Collision work on its FBX.

| Item | What it does |
|---|---|
| **Open Mesh Lab** | Opens the window. |
| **Validate Models** | Checks the selected models and prefabs by the requirements of their recipes. Changes nothing. The result opens in the tab Prepare. When that tab is hidden in the project, it is only in the Console. |
| **Check Meshes Edited Outside Unity** | Looks at the selected meshes, models or scene objects for the damage another program often does when it saves a mesh. A message says how many may be damaged, the Console names each with its problem. Changes nothing. |
| **Project Settings…** | Opens this page of the project settings. |

What **Check Meshes Edited Outside Unity** finds. The settings named here are those of MeshLab (meshlab.net), a separate program that only shares the name with this tool:

- "UV seams likely merged": the texture slides along the seams. Leave out Merge Close Vertices and Remove Duplicate Vertices, or merge at a very small distance.
- "normals likely recalculated": the model looks faceted. Export with UseExistingNormals on.
- "UV1 is all zero" or "degenerate triangles": the second UV set is lost or flat. Do not make it with Flat Plane.
- "outside [0..1]": the second UV set sticks out of its square. Normalize it.
- "mesh is not readable": turn on Read/Write in the model's import settings and check again.

### Prepare

The same runs as in the tab [Prepare](prepare.md), over the selection, with all steps of the recipes. The result is written to the Console.

| Item | What it does |
|---|---|
| **Preview** | Says what would change. Changes nothing. |
| **Apply** | Makes the changes. It looks at the models first. If FBX files are to be replaced, it lists them and asks once. With several files, **Save Selected** leaves out the models of the unticked ones. **Cancel** writes nothing. If a model or a recipe changed meanwhile, nothing is applied and the Console says so. |

### Collision

| Item | What it does |
|---|---|
| **Open Collision Tab** | Opens the window at the tab [Collision](collision.md). |
| **Move Collision to Model Origin (Changes FBX)** | For a model whose collision stands beside it when the Mesh Collider is on the root: the `_COL` object has a position of its own in the file. This moves its shape to the origin of the model, in the FBX. Objects in scenes and prefabs that use the collision stay where they were. It asks first; no Undo. |
| **Move Collision to Model Origin on Import (Sidecar)** | The same without a change to the FBX: it is done anew at every import. Needs **Sidecar UV2 Mode**, and models that lie under Assets. |
| **Stop Moving Collision on Import (Sidecar)** | Ends that. Grey when the selected models are not moved on import. |

### Diagnostics

Last in the menu, for the work on Mesh Lab itself, like the tab Diagnostics. All its items are grey until **Show Debug UI** is on, and some also wait for a selection or for another job to end. You do not need them to prepare models.

## The menu Assets > Mesh Lab

The same menu opens with the right mouse button in the **Project** window. It holds **Validate Models** and the three items that move collision, as above.

**Assets > Create > Mesh Lab** has one item, **Sweep Test Suite**: a file for the tab Diagnostics. It is grey until **Show Debug UI** is on.

Mesh Lab adds nothing to the menu **GameObject** and to the menus of components.

## From the command line

For a build server: prepares every model under the given folders that a recipe takes.

```
Unity -batchmode -quit -projectPath <project> -executeMethod SashaRX.MeshLab.PrepareBatch.Run -prepareFolders "Assets/Art;Assets/Props" -preparePreview -prepareReport report.txt -prepareTable table.csv
```

- `-prepareFolders`: the folders, with `;` between them. Without it: all of Assets.
- `-preparePreview`: only look, change nothing. Without it the models are prepared, and nothing is asked.
- `-prepareReport`: a text file with every result.
- `-prepareTable`: the table of the tab as a CSV file.

Unity ends with the code 1 when a model was not applied (in a preview: would be stopped by an error) or a folder does not exist, else with 0. Models no recipe takes are counted and do not fail the run. A model whose preparation breaks off with an error does not stop the others: the report names it and shows what was already changed in it.

To run a part of this, or to read the result as JSON, use the commands of the page [AI agents](agents.md).

## If something is off

- **A tab is gone.** Look in **Tabs Shown**, then in **Shared Libraries**.
- **A recipe takes no model.** Compare the name with the pattern: `SM_*` does not take `sm-chair`. Check that the folder begins with `Assets/`, and that no recipe above it takes the model first.
- **"Fill Name or Folder: this recipe takes no model yet."** Both fields are empty. Put `*` into **Name** to take every model.
- **A new default does not show in a tab.** Close the Mesh Lab window and open it again. A model that was worked on before keeps the settings saved with it.
- **"This project has no component" and a name.** Check the spelling. When two classes share the name, write it with its namespace.
- **"Move Collision to Model Origin on Import" is grey.** Turn on **Sidecar UV2 Mode**, and select a model that lies under Assets.
- **Sidecars were deleted by mistake.** Bring the `_uv2data` files back from version control.
