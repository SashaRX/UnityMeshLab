<!-- lesson order=1 minutes=5 -->
# First steps in Mesh Lab

Five minutes: how to find the tab for a job, show a model, run a check, look at the result and save it. The lesson itself changes nothing in your project.

## The two rows of tabs
<!-- step target="Model" done=press -->

The first row is what you work on. **Model** is one model and its FBX file, **Surface** is what lies on its surface (baked shading, textures, normals), **Level** is a whole scene.

Press **Model**. The second row now holds its tabs, in the order the work is usually done. Point at a tab to read what it is for.

## Open a tab
<!-- step tab=cleanup done=tab -->

We will check a model for common faults. That is the tab **Cleanup**, the first one in the group **Model**. Mesh Lab opens a group on the tab you used last in it, so you may be there already.

## Show a model
<!-- step tab=cleanup done=model -->

Mesh Lab works on the object you select in Unity's **Hierarchy**.

1. If the scene has no model, drag an FBX from the **Project** window into it.
2. Click the model in the **Hierarchy**.

It appears in the canvas, the picture in the middle of the window. If it does not, look at the left side: a model of several meshes without LOD levels waits for you to press **Check These N Meshes** (N is how many there are).

## Run a check
<!-- step tab=cleanup target="Check Model" done=finish -->

Press **Check Model**, the first button of the tab. It runs all its checks.

A check only reads: it changes nothing. Long work shows its progress in the strip at the bottom of the window, with **Cancel** beside it, and you can go on using Unity meanwhile.

## Read the result
<!-- step tab=cleanup target="Mesh Data" done=next -->

Each part of a tab can be folded. The parts with something found are open now; open **Mesh Data** if it is closed. Every row is one check:

- ✓ nothing is wrong
- **!** works, but look at it
- ✗ should be fixed
- · not checked yet
- ↻ something changed since: check again
- ⏭ nothing was read, with the reason beside it: for example, the checks leave out meshes that move with bones

Where Mesh Lab can repair what it found, the button of the row turns from **Check** into **Fix**. The other rows only tell you. **Show**, where a row has it, marks the places in the canvas.

Ctrl+Z undoes a fix made in the scene. A fix of the model's file cannot be undone: that is **FBX geometry** here, and **FBX importers** in Import Settings. Both ask before they change anything.

## Look at the model
<!-- step tab=cleanup target="3D" done=next -->

The switch **UV | 3D** at the bottom of the canvas turns between the UV layout and the model. The Tab key does the same while the pointer is over the canvas.

In 3D: drag to turn the model, use the wheel to zoom, press **Frame** to see all of it. With several LOD levels, the buttons **LOD0**, **LOD1**… over the canvas choose the one shown.

## Save the work
<!-- step tab=cleanup target="Overwrite FBX" done=next -->

Most of what a tab makes or fixes stands in the open scene first. It is lost if you close Unity without saving it into a file. For a changed mesh, saving the scene is not enough:

- **Overwrite FBX** writes the changes into the model's own FBX. It asks first. Undo does not bring the old file back, so keep the project in version control.
- **Export New FBX** writes a new file and leaves the old one as it is.

With nothing to save, a press writes no file and says so in the Console. In a tab that makes a result of its own the buttons stay off until there is one, and the line under them says why. If a line stands in place of the buttons, the model has no FBX or the package FBX Exporter is not installed. You do not have to press anything now.

## Where to go next
<!-- step target="Guide" done=next -->

This pane is the guide. Open any tab and it says what that tab is for. **Start the lesson** at the top of the page begins the lesson of that tab. **Under the pointer** at its foot explains the control you point at.

The **Start** tab lists every job Mesh Lab does. When you do not know which tab you need, begin there.
