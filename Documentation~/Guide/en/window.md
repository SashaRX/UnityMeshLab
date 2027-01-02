<!-- page order=2 -->
# The window: tabs, canvas, saving

What every tab shares: the two rows of tabs, the canvas (the picture of your model in the middle), the save buttons and the strip where work in flight is shown.

Open it with **Tools > Mesh Lab > Open Mesh Lab**. If you have never used it, take the lesson [First steps](lessons/first-steps.md).

## What the window works on

Most tabs work on the object selected in the **Hierarchy**: a mesh, or a LODGroup with its meshes. The window shows that model until you select another one. A click on something without a mesh (a light, a camera) changes nothing. A character whose meshes all move with bones takes the place of the old model too, but most tabs do not work on it, and some say so: "… has only skinned meshes".

An object with several meshes under it and no LODGroup is not shown at once. The tab says what it needs, often as a button that takes all the meshes, like **Check These N Meshes** in Cleanup.

While a tab holds work on the model that is not saved, a click on another object does not drop it. The model stays, and a line under the tabs says what is not saved, ending in "stays until you decide":

| Control | What it does |
|---|---|
| **Work on** | Drops the unsaved work and shows the object you selected. |
| **Go Back** | Selects the model again. Nothing is lost. |

When you close the window with such work, Unity asks. Save keeps the window open and shows the tab that holds the work: save it there. Discard closes the window, and the work is lost.

Undo and Redo can read the model again, and unsaved work goes then. The window says so: "Undo read the model again: work that was not saved is gone: …"

The tabs of the group **Level** work on the open scenes, not on the selected object. Texture Packer works on image files.

### Where a change goes

Over the tab stands the fold **Target**: the selected object, the prefab it is a copy of, and the FBX under them. A change on the object stays with this copy, a change of the prefab reaches every copy, a change of the FBX reaches everything that uses the file. A click on a row shows the file or the object in Unity. In [reStruct](restruct.md) a click on a Model row also chooses the FBX to work on.

Where a tab can write to more than one of them, a setting beside its button asks which. On a prefab it warns: "Changes Crate.prefab at once. No Undo. The file as it was is kept."

## The rows at the top

| Control | What it does |
|---|---|
| **Start** | The list of every job Mesh Lab does, with the tab that does it. |
| **Model** | The tabs that work on one model and its FBX. |
| **Surface** | The tabs that bake or change what lies on a model's surface. |
| **Level** | The tabs that work on a whole scene. |
| **Settings** | Opens Project Settings > Mesh Lab: which tabs are shown, how files are saved, the values new work starts with, how a level is read, the recipes of Prepare. |
| **Log** | How much Mesh Lab writes to the Console. Leave it as it is unless you report a problem. |
| **Guide** | Opens or closes this guide beside the tab. **Start the lesson** at the top of a tab's page takes you through its job step by step and points at each control. The name of the lesson stands under the button. |

A tab whose work goes on in the background shows its progress on its own button. You can open other tabs meanwhile.

## Over the canvas

| Control | What it does |
|---|---|
| **LOD0** | Shows that LOD level. There is a button for each level. (S) marks the source: the level the others are made from. The Scene view is held on the same level. |
| **Auto** | Lets the Scene view switch the levels by distance again, as the game does. The canvas stays on the level you chose. There for a LODGroup with two levels or more. |
| **UV0** | Shows the texture UVs: where the model's textures lie. |
| **UV1 (lightmap)** | Shows the lightmap UVs: where the baked light lies. Scripts, the import setting Generate Lightmap UVs and the tab UV2 Transfer call the same set UV2; the Inspector of a mesh lists it as UV1. |
| **Spot** | Lights the UV island under the pointer. A click picks it: it stays lit when you turn between UV and 3D. In UV2 Transfer the Scene view shows the place too. |
| **Lock** | Keeps the picked island while the pointer moves on. |
| **Clear** | Lets go of what is picked. |
| **Zoom** | Zoom of the UV layout. Drag the bar. The mouse wheel does the same. |
| **Fit** | Brings the whole UV layout into view. |
| **Lit** | Lights the model, or shows its colours flat. |
| **Floor**, **Grid** | Shows or hides the reference grid. |
| **Up axis** | Which axis of the model points up in 3D. It turns only the picture: the mesh and what is saved stay as they are. |
| **Frame** | Brings the whole model into view. |
| **Flat view** | In UV: the UV layout, or the model seen straight from the front, the top or the side. |
| **Shading** | What the surface shows: the model shaded, or its vertex colours, normals, tangents or UVs as colours. Only what the meshes have is listed. |
| **Inspect** | Lists what a mesh holds: its size, channels, submeshes and bounds. |
| **UV quality** | A mark from 0 to 100 for the UV layout shown, as a lightmap layout. Green starts at 80, yellow at 60. Press it for the parts of the mark: packing, stretch, density, defects, match with LOD0. Off while no model is shown, or what is shown has no such UVs. |
| **Recheck** | In the parts of the mark: measures again. Needed only after another program changed the mesh; any other change is measured by itself. |
| **Pick** | Choose polygons, edges or vertices: the one under the pointer is lit and its numbers are told. |
| **Holes** | Outlines the open borders of the surface and lists them. |
| **Previous hole**, **Next hole** | The buttons `<` and `>` beside the list of holes: choose the hole before or after the chosen one. |
| **Frame hole** | Beside the list of holes: brings the chosen one into view. Choose one first, in the list or with the arrows beside it. |
| **X-ray** | Shows what is marked through the model. |
| **Opacity** | Makes the surface see-through. **Solid** makes it opaque again. |
| **Remove Saved UV2** | There only while a file beside the FBX holds lightmap UVs made in UV2 Transfer. Takes them off the model and out of that file, puts back the import settings turned off for them, and imports the FBX again. Asks first and names what goes, with the work on these meshes that is not saved yet. Collision and settings in the file stay. No Undo. |

## In and under the canvas

| Control | What it does |
|---|---|
| **UV** | Shows the UV layout. |
| **3D** | Shows the model. At first UV2 Transfer opens in UV and the other tabs in 3D, where their result is seen. After that each tab remembers which of the two you left it on. |
| **Fill** | What the UV islands are coloured by. |
| **Show fill** | Shows or hides that colour. |
| **Fill strength** | How strongly the colour covers what is under it. Drag the bar. |
| **Wire** | Draws the edges of the triangles. |
| **Borders** | Outlines the UV islands and marks the seams. Past 500 meshes in UV, or 64 in 3D, neither the fill nor the borders are drawn, and a line under the picture says so: select fewer meshes to see them. |
| **Scene preview** | Shows the UVs on the model in the Scene view: a checker for their stretch, a colour per UV island, or its baked lightmap. With No UV preview the model stays as it is. It is only a preview: nothing is saved. |
| **Exposure** | With the preview Lightmap: how bright the lightmap is shown. Drag the bar. |
| **Squares**, **Color** | With the preview Checker: squares, or the place in the UV square as a colour. |
| **R**, **G** | With **Color**: shows U (across) in red and V (up) in green, or only one of them. |

Mouse and keys:

- In UV: the wheel zooms, a drag with the middle button (or with Alt and the left one) moves the layout.
- In 3D: a drag with the left button turns the model, a drag with the middle button (or with Alt and the left one) moves it, the wheel zooms.
- F over the canvas, or a double click of the middle button, shows everything, in UV and in 3D.
- Tab over the canvas switches between UV and 3D.

## Saving

| Control | What it does |
|---|---|
| **Overwrite FBX** | Writes the changes into the model's own FBX. It asks first and lists the files; **Save All** writes every one. When there are several, **Save Selected** writes only the ticked ones. Foliage Normals has no such button: it saves its files together, all of them or none. Undo does not bring the old file back. |
| **Export New FBX** | Writes the model with the changes into a new FBX. The old file stays as it is. |
| **Get Version from main** | Only in a git project, and not in every tab: saves the FBX as it is on the branch main beside this one, with _main at the end of its name. If such a copy is there already, it asks before it replaces it. Undo does not bring the old copy back. |

What a tab makes stands in the open scene first. The line over the buttons says what a save from this tab writes. With nothing to save, a press writes no file and says so in the Console. While the buttons are off, the line under them says why.

In most tabs the buttons stand there only while a model is shown. If you selected an object that only holds meshes, a line in their place asks you to click one of them. A line stands there too when the model has no FBX, or when the package FBX Exporter is not installed: without both nothing can be saved into an FBX.

Remesh & Bake, Prepare, Texture Packer and the tabs of the group **Level** save in a way of their own. There the button stands beside the result, not at the bottom.

> Keep the project in version control before you overwrite files: Undo does not bring back an FBX that was written. Only [reStruct](restruct.md) keeps copies of the files it changes.

## Work in flight

Long work runs while you go on using Unity. The strip at the bottom of the window shows what runs, how far it is and how long it took so far. When it is over, the strip keeps its name and how long it took: ✓ it went well, ✗ it failed or was cancelled.

| Control | What it does |
|---|---|
| **Cancel** | Stops the work. It can take a moment to end. On Windows, when Unity does not answer and the button cannot be pressed, hold Escape down: it does the same. |

One job runs at a time. The buttons that would start another are off meanwhile and say what to wait for, in a line under them or in their tooltip. A click on another object waits too: the window takes it when the work on the model shown is over.
