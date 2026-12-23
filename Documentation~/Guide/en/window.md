<!-- page order=2 -->
# The window: tabs, view, saving

What every tab shares: the two rows of tabs, the view in the middle, the save buttons and the strip where work in flight is shown.

Open it with **Tools > Mesh Lab > Open Mesh Lab**. If you have never used it, take the lesson [First steps](lessons/first-steps.md).

## What the window works on

Most tabs work on the object selected in the **Hierarchy**: a mesh, or a LODGroup with its meshes. The window shows that model until you select another one. A click on something without a mesh (a light, a camera) changes nothing.

While a tab holds work on the model that is not saved, a click on another object does not drop it. The model stays, and a line under the tabs says what is not saved:

| Control | What it does |
|---|---|
| **Work on** | Drops the unsaved work and shows the object you selected. |
| **Go Back** | Selects the model again. Nothing is lost. |

When you close the window with such work, Unity asks. Save keeps the window open and shows the tab that holds the work: save it there. Discard closes the window, and the work is lost.

The tabs of the group **Level** work on the open scenes, not on the selected object. Texture Packer works on image files.

### Where a change goes

Over the tab stands the fold **Target**: the selected object, the prefab it is a copy of, and the FBX under them. A change on the object stays with this copy, a change of the prefab reaches every copy, a change of the FBX reaches everything that uses the file. A click on a row shows the file or the object in Unity.

Where a tab can write to more than one of them, a setting beside its button asks which. On a prefab it warns: "Changes Crate.prefab at once. No Undo."

## The rows at the top

| Control | What it does |
|---|---|
| **Start** | The list of every job Mesh Lab does, with the tab that does it. |
| **Model** | The tabs that work on one model and its FBX. |
| **Surface** | The tabs that bake or change what lies on a model's surface. |
| **Level** | The tabs that work on a whole scene. |
| **Settings** | Opens Project Settings > Mesh Lab: which tabs are shown, defaults, the recipes of Prepare, scene rules. |
| **Log** | How much Mesh Lab writes to the Console. Leave it as it is unless you report a problem. |
| **Guide** | Opens or closes this guide beside the tab. |

A tab whose work goes on in the background shows its progress on its own button. You can open other tabs meanwhile.

## Over the view

| Control | What it does |
|---|---|
| **LOD0** | Shows that LOD level. There is a button for each level. (S) marks the source: the level the others are made from. The Scene view is held on the same level. |
| **Auto** | Lets the Scene view switch the levels by distance again, as the game does. |
| **UV0** | Shows the texture UVs: where the model's textures lie. |
| **UV1 (lightmap)** | Shows the lightmap UVs: where the baked light lies. Scripts, the import setting Generate Lightmap UVs and the tab UV2 Transfer call the same set UV2; the Inspector of a mesh lists it as UV1. |
| **Spot** | Lights the UV island under the pointer. A click picks it: it stays lit when you turn between UV and 3D. In UV2 Transfer the Scene view shows the place too. |
| **Lock** | Keeps the picked island while the pointer moves on. |
| **Clear** | Lets go of what is picked. |
| **Zoom** | Zoom of the UV view. The mouse wheel does the same. |
| **Fit** | Brings the whole UV layout into view. |
| **Lit** | Lights the model, or shows its colours flat. |
| **Floor**, **Grid** | Shows or hides the reference grid. |
| **Up axis** | Which axis of the model points up in the 3D view. It turns only the view: the mesh and what is saved stay as they are. |
| **Frame** | Brings the whole model into view. |
| **Flat view** | In the view UV: the UV layout, or the model seen straight from the front, the top or the side. |
| **Shading** | What the surface shows: the model shaded, or its vertex colours, normals, tangents or UVs as colours. Only what the meshes have is listed. |
| **Inspect** | Lists what a mesh holds: its size, channels, submeshes and bounds. |
| **UV quality** | A mark from 0 to 100 for the UV layout shown, as a lightmap layout. Press it for the parts of the mark: packing, stretch, density, defects, match with LOD0. |
| **Pick** | Choose polygons, edges or vertices: the one under the pointer is lit and its numbers are told. |
| **Holes** | Outlines the open borders of the surface. |
| **X-ray** | Shows what is marked through the model. |
| **Opacity** | Makes the surface see-through. **Solid** makes it opaque again. |

## In and under the view

| Control | What it does |
|---|---|
| **UV** | Shows the UV layout. |
| **3D** | Shows the model. Most tabs show their result here. Each tab remembers which of the two you left it on. |
| **Fill** | What the UV islands are coloured by. |
| **Show fill** | Shows or hides that colour. |
| **Fill strength** | How strongly the colour covers what is under it. Drag the bar. |
| **Wire** | Draws the edges of the triangles. |
| **Borders** | Outlines the UV islands and marks the seams. |
| **Scene preview** | What the model wears in the Scene view: its own materials, a checker that shows the stretch of the UVs, a colour per UV island, or its baked lightmap. It is only a preview: nothing is saved. |
| **Exposure** | With the preview Lightmap: how bright the lightmap is shown. Drag the bar. |
| **Squares**, **Color** | With the preview Checker: squares, or the place in the UV square as a colour. |
| **R**, **G** | With **Color**: shows U (across) in red and V (up) in green, or only one of them. |

Mouse and keys:

- UV view: the wheel zooms, a drag with the middle button (or with Alt and the left one) moves the layout.
- 3D view: a drag with the left button turns the model, a drag with the middle button (or with Alt and the left one) moves it, the wheel zooms.
- F shows everything in either view.
- Tab over the view switches between UV and 3D.

## Saving

| Control | What it does |
|---|---|
| **Overwrite FBX** | Writes the changes into the model's own FBX. It asks first and lists the files. Undo does not bring the old file back. |
| **Export New FBX** | Writes the model with the changes into a new FBX. The old file stays as it is. |
| **Get Version from main** | Only in a git project: saves the FBX as it is on the branch main beside this one, with _main at the end of its name. |

What a tab makes stands in the open scene first. The line over the buttons says what a save from this tab writes. With nothing to save, a press writes no file and says so in the Console. While the buttons are off, the line under them says why.

In a tab whose result is a new file (Remesh & Bake, Prepare, Texture Packer) the save stands beside the result, not at the bottom.

> Keep the project in version control before you overwrite files. No tab can bring back an FBX that was written.

## Work in flight

Long work runs while you go on using Unity. The strip at the bottom of the window shows what runs, how far it is and how long it took so far. **Cancel** stops it. One job runs at a time: the buttons that would start another say so while they are off.
