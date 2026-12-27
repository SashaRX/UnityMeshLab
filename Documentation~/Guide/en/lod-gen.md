<!-- page tab=lod_generation order=30 -->
# LOD Gen: make lighter copies of a model for the distance

Takes a model with its full mesh (LOD0) and makes one to four simpler copies of it: LOD1, LOD2 and so on. It puts them into a LODGroup, the Unity component that shows a simpler copy when the model is small on the screen.

New here? Take the lesson [Make two lighter levels of a model](lessons/lod-gen.md).

## When to use it

- A model has only its full mesh, or one level too few.
- A level is too heavy or looks too rough, and has to be made again.
- The objects are named `_LOD0`, `_LOD1` and so on, and nothing switches between them.
- LOD0 itself has more triangles than it needs.

Another tab is the right one when:

- only the distance at which a level appears has to change: [LOD Setup](lod-setup.md);
- a model put together from many overlapping parts should become one clean mesh with new textures: [Remesh & Bake](remesh-bake.md);
- many models need levels made the same way: the step LOD in [Prepare](prepare.md).

The tab works on meshes that do not bend. A character with bones cannot be reduced here.

## What you need first

1. The model stands in the scene, and its root is selected in the **Hierarchy**.
2. It has a LODGroup. Without one the tab says what it found and offers to make it.
3. To save the levels into a file: the model comes from an FBX, and the package FBX Exporter (`com.unity.formats.fbx`) is installed.

What the tab says while there is no LODGroup:

- "No LODGroup": the object has meshes. **Create LODGroup** puts the component on the object you selected. If no name has a level in it, all meshes become LOD0. If some have one, meshes named `_LOD1`, `_LOD2` go to their level, and a mesh of the same name without an ending to LOD0. Meshes that are switched off go in too and are switched on. A part with fewer levels than the others goes where the switch below the button says.
- "LODs without a LODGroup": the objects right under the selected one, or the object and those of its name beside it, are already named as levels. **Create LODGroup** puts the component on their parent, each object at its level. Meshes that are switched off go in too and are switched on.
- "Several models with LODs": levels of more than one model stand below the object. Select an object of one of them, or make one LODGroup for all.
- "No model selected": nothing with a mesh is selected.

## The short way

1. Select the model in the **Hierarchy**, open **Model > LOD Gen**.
2. Press **Create LODGroup** if the tab offers it.
3. Set **Count** to the number of levels you want. Two is a good start.
4. Wait a moment: the levels are made in the background. Choose one in **Show** and look at it in the 3D view.
5. Press the big button **Generate LOD1–LOD2**. The levels now stand in the scene, and the box **Result** says how each one came out.
6. Press **Overwrite FBX** at the bottom and confirm with **Save All**. Now the levels are in the file.

> There are three places. The 3D view shows a preview, **Generate** puts the levels into the scene, **Overwrite FBX** writes them into the file. A level that "disappeared" was usually left at one of the first two.

## Choose how light a level is

Two settings hold every level, and it stops at the one it meets first:

- **Triangle limit**: the most triangles the level may keep. It is a limit, not a promise.
- **Pixel error**: how far the surface may move, in pixels of the screen, at the size the model has when the level appears. One pixel is not seen.

Every level is made from LOD0, never from the level before it.

1. The level is too heavy: lower its limit. Watch the line under it ("→ 1,234 tris, error 0.85 px").
2. The number does not go down any more: the line says what holds the level. Raise its pixel error, to 2 for a start, or see "Read the result" below.
3. The level looks too rough: lower its pixel error.

Judge a level at its own distance. The note under it says "from 50 % of the screen": zoom out until the model is about half as tall as the canvas. Seen close, every level looks rough, and nobody will see it close.

## Make a level again

Before you save, change the settings and press **Generate** again: the levels made here are replaced, except those before **Start at**.

After you save, the levels belong to the model, and the tab would add new ones after them. Set **Start at** to the first level you want to replace. A line under it says which levels will go. The levels before it stay.

In the same window **Start at** still stands where the last run began, so you can generate, save, look and correct with the same button.

## Make LOD0 lighter

1. Tick **Reduce LOD0**. If the tick is not there, set **Start at** to LOD1 first.
2. Set its triangle limit and its pixel error. Choose LOD0 in **Show** to look at it.
3. Press **Generate**. The other levels are still made from the full mesh.

> **Overwrite FBX** then replaces the full mesh in the file for good. To keep it, save with **Export New FBX**, which leaves the old file as it is, or have the file in version control.

Until you save, turn the tick off and press **Generate** again: the full mesh comes back.

## A model with quads

With **Keep Quads** on in the model's import settings, LOD Gen uses the quads: on turned and regular shapes whole edge loops go, and a level comes out lighter within the error you set. **Overwrite FBX** writes the new levels as quads too, so they are easy to edit in your 3D editor. Triangles stay where a quad would be bent or too narrow.

## Read the result

- ✓ The level is within its limit and its error.
- **!** The level can be used, but something is not as asked: it is over its limit, past its error, no lighter than the level before it, or it needs new lightmap UVs.
- ✗ Nothing lighter fits the error: the level is as heavy as LOD0.

A level over its limit is not a fault. The text under it says "Held by" and names the reason:

- "the surface: fewer triangles would move it past the error": raise the pixel error, or let the level appear later, when the model is smaller ([LOD Setup](lod-setup.md)).
- "hard edges": raise **Hard edge angle** in **Fine-tuning**.
- "texture (UV0) seams": the texture is cut into many small islands. Only a layout with fewer islands helps.
- "lightmap (UV2) seams": set **Lightmap seams** to Free, then run [UV2 Transfer](uv2-transfer.md) for the level.
- "vertex colour seams": the painted colours have many sharp borders.
- "material borders": the model wears many materials. The border between two materials never goes.
- Two reasons "together, where they meet": letting one of them go frees nothing. Change both.

"To come near its limit it let go" lists what the level gave up: thin or loose parts vanish, the texture may stretch across a seam, corners get softer. If that is seen in the 3D view, set **If still too heavy** to Keep All Seams.

## Controls

### Before there is a LODGroup

| Control | What it does |
|---|---|
| **Create LODGroup** | Adds the component and sorts the objects into levels by their names. LODGroups below the selected object are replaced by the new one. Their meshes count as parts with the levels they have there, and the switch below decides about a part that has fewer than the others. **Add LODGroup** in LOD Setup leaves such LODGroups as they are. The model is hidden only below 1 % of the screen. Undo takes it back. |
| **Repeat the last LOD of parts that have fewer** | For a model of several parts, some with fewer levels: the switch is there only when the object has more than one mesh. On: such a part shows its last level in the levels it misses. Off (at first): it stays out of the LODGroup, its first level is drawn at any distance and its other levels are switched off. |

### Levels

| Control | What it does |
|---|---|
| **Levels** | What the LODGroup holds now: triangles, vertices, and how tall the model is on the screen when the level takes over. ✓ marks the level the others are made from. The percent beside another level is its share of that level's triangles. |

### New levels

| Control | What it does |
|---|---|
| **New levels** | The settings of the levels to make. |
| **Start at** | The first level to make. It is there only when the model already has levels. A level the model holds is made again and replaced; the levels before it stay. |
| **Count** | How many levels to make, 1 to 4. At first 2. |
| **Lighter per level** | How many times fewer triangles each level may keep than the one before, 2 to 8. At first 3. Moving it sets the limits of all levels, also those you set by hand. |
| **LOD0 triangle limit, %** | Every level has this line with its own number. The most triangles the level may keep, in percent of LOD0. At first 33.3, 11.1, 3.7 and 1.2. Lower it for a lighter level. It has no effect once the pixel error or a seam holds the level. A run that starts after a light level lowers the limits for itself, and an earlier **Start at** brings them back. LOD0's own line (at first 75) comes with **Reduce LOD0**. |
| **LOD0 pixel error** | Every level has this line too. How far it may stand off the full surface, in pixels, 0.25 to 8. At first 1, which is not seen. Raise it for a lighter level, lower it for a truer one. A level never takes less than the one before it. LOD0's own line (at first 0.5) counts with the model as tall as the screen. |
| **If still too heavy** | What a level does when it stays over one and a half times its limit. Give Up Seams (at first): it lets go small parts, then vertex colour, lightmap and texture seams, then hard edges, as far as its error allows. Keep All Seams: textures and lightmap UVs stay whole, and the level may stay heavy. |
| **Reduce LOD0** | Makes LOD0 lighter in the same run. Off at first. It is there only while the run starts right after LOD0. |
| **Live preview** | On at first. Makes the levels in the background a moment after each change and shows them in the 3D view; **Generate** then only writes them. Off: nothing is made until you press **Generate**. |
| **Show** | Which level the 3D view shows. Moving a level's slider turns to that level by itself. It changes nothing in the scene. |
| **Make Again** | Starts the preview again after you stopped it with Cancel at the bottom of the window. |

### Fine-tuning

| Control | What it does |
|---|---|
| **Fine-tuning** | What rarely has to change. "(changed)" stands in the title when a value is not the usual one. |
| **Defaults** | Puts the values of this part back. |
| **Hard edge angle** | Faces that meet at more than this angle, in degrees, make a hard edge, and levels keep those. 35 at first, 5 to 90. Raise it when soft bends hold a level heavy; lower it when a visible corner is lost. |
| **Hard edges may go** | From which level on hard edges are let go when they alone hold it over its limit. LOD1 at first. Never keeps every corner and costs triangles. |
| **Lightmap seams** | Keep (at first): the level can use LOD0's lightmap layout as it is, unless it gave its seams up (**If still too heavy**). Free: lighter levels, but each needs UV2 Transfer before a bake. |
| **Screen height, px** | The screen the pixel errors are counted on. 1080 at first, 240 to 4320. Set 2160 for a game shown in 4K: levels come out truer and heavier. |
| **Extra error, times** | How many times its pixel error a level may make to reach its limit. 2 at first, 1 to 4. Set 1 when the error must never be passed. |

### Making the levels

| Control | What it does |
|---|---|
| **Generate** LOD1–LOD2 | Puts the levels into the LODGroup in the open scene, in one Undo step. Levels made here before are replaced, except those before **Start at**. The button names the levels it will make. |
| **Result** | How each level came out, once there are levels made here. |
| **Delete Generated LODs** | Takes the levels made here out of the scene again. The model's own levels stay. Undo brings them back. |

## What is saved and where

- The preview lives only in the window.
- **Generate** puts new objects into the open scene, named like the mesh with `_LOD1`, `_LOD2` at the end, and adds them to the LODGroup. Undo takes the whole run back. Close Unity without saving the scene, and they are gone.
- **Overwrite FBX** writes the levels into the model's own FBX, together with what other tabs have changed on the model's meshes. A result that another tab still holds is saved in that tab. The question before it says what goes into the file: "LOD1–2 added", or "LOD1–2 replaced" where the file has such levels. Undo does not bring the old file back. After it the levels are the model's own, and the box **Result** goes away.
- **Export New FBX** writes a new file and leaves the old one. When the levels are all that changed, it suggests the model's name with `_lods` at the end.
- The settings are kept for the project. **Start at** is remembered for a model while the window is open.

> In a prefab, press **Overwrite FBX** before you save or apply the prefab. A prefab cannot hold a mesh that is in no file: its levels would be left without meshes.

## If something is off

- **Create LODGroup** is off, and its tooltip begins with "Not saved yet": another tab holds a result that would be lost. The tooltip names it. Save it, or drop it in its tab.
- "LOD0 has no mesh to make levels from": the level the others are made from is empty in the LODGroup. If the message names another level, set **Source LOD** in UV2 Transfer back to 0: the two tabs share it.
- "LOD0 can be reduced only together with LOD1: start at LOD1": set **Start at** to LOD1.
- "Cancelled: the LODGroup is as it was.": you pressed Cancel. Nothing was changed.
- "The LODGroup changed while its levels were made: generate again.": the scene was edited during the run. Press the button again.
- "'Crate' holds UV work not saved yet: save or reset it before its level is reduced": save the lightmap UVs first, or turn **Reduce LOD0** off.
- "LOD2 holds 'Body' (SkinnedMeshRenderer), which has no MeshFilter": this level cannot be made again here, and the run would destroy it. Make fewer levels, or take it out of the LODGroup.
- "LOD1's object 'Crate_LOD1' cannot be replaced": something on this object or below it would be lost, for example a collider, a light or a script. The line names it. Remove it or move it out first, or start at a later level. "'Crate_LOD1', made here before, cannot be replaced" says the same of a level made here.
- "Lightmap UVs changed: run UV2 Transfer for LOD2 before baking.": the level gave up its lightmap seams. Without that step the baked light on it is wrong.
- "Mesh Lab's library for this system is missing or does not fit this version of the package.": update the Mesh Lab package, then restart Unity.
- "Levels here were made with other settings.": you changed a setting after **Generate**. The scene still holds the levels made before, and a save would write those, even when the preview in the 3D view shows new ones. Press **Generate** again.
- The levels in the 3D view are fine, but the scene shows none: the preview is not in the scene. Press **Generate**.
- **Generate** offers LOD3 and LOD4, and you want LOD1 and LOD2 made again: the model already has those two. Set **Start at** to LOD1.
- A part of the model is drawn at any distance: it had fewer levels than the rest and was left out of the LODGroup. Undo, tick **Repeat the last LOD of parts that have fewer** and create the LODGroup again.
- The box **Result** no longer lists the levels: another model was shown in between. The levels are as they were, and their triangles stand in **Levels**.

## Good to know

- One run makes four levels at most. A Unity LODGroup holds eight.
- A new level appears at half the screen height of the one before it. A model that had only LOD0 gets LOD1 from 50 % and LOD2 from 25 %, and disappears below 1 %. Change it in [LOD Setup](lod-setup.md).
- On a model that has its levels already, **Create LODGroup** makes them switch at 50, 25, 12.5 % and so on, and the model disappears below 1 %. Change it in [LOD Setup](lod-setup.md).
- LOD0's object gets `_LOD0` at the end of its name when it has no level in it, unless the LODGroup is on that very object. What looks it up by the old name no longer finds it. The box **Result** says so ("Renamed").
- A new level takes the materials, static marks, layer and tag of its source. It gets no collider.
- In a prefab instance the levels are changes of that instance. A replaced level that comes from the prefab is switched off, not deleted.
- When scripts compile or the window closes, the tab forgets which levels it made. They stay in the scene. To replace them, use **Start at**.
