<!-- lesson order=1 minutes=5 -->
# First steps in Mesh Lab

Five minutes: how to show a model, find the tab for a job, run a check, look at the result and save it. Nothing is changed in your project unless you save at the end.

## The two rows of tabs
<!-- step target="Model" done=next -->

The first row is what you work on. **Model** is one model and its FBX file, **Surface** is what lies on its surface (baked shading, textures, normals), **Level** is a whole scene.

The second row holds the tabs of the group you chose, in the order the work is usually done. Point at a tab to read what it is for.

## Show a model
<!-- step done=model -->

Mesh Lab works on the object you select in Unity's **Hierarchy**. It needs a mesh, or a LODGroup with meshes under it.

1. If the scene has no model, drag an FBX from the **Project** window into it.
2. Click the model in the **Hierarchy**.

The model appears in the middle of the window.

## Open a tab
<!-- step tab=cleanup done=tab -->

We will check the model for common faults. That is the **Cleanup** tab in the group **Model**. The frame shows the way: first the group, then the tab.

## Run a check
<!-- step tab=cleanup target="Mesh Data > Check All" done=finish -->

Each part of a tab can be folded. Open **Mesh Data** and press **Check All**.

A check only reads: it changes nothing. Long work shows its progress in the strip at the bottom of the window, with **Cancel** beside it, and you can go on using Unity meanwhile.

If you see a button that offers to clean up several meshes, the object has no LODGroup: press that button first, then come back here.

## Read the result
<!-- step tab=cleanup target="Mesh Data" done=next -->

Every row is one check:

- ✓ nothing is wrong
- **!** works, but look at it
- ✗ should be fixed
- · not checked yet

Where something was found, the button of the row turns from **Check** into **Fix**, and **Show** marks the places on the model. A fix can be undone with Ctrl+Z, unless its tooltip says otherwise.

## Look at the model
<!-- step tab=cleanup target="3D" done=next -->

The switch **UV | 3D** at the bottom of the view turns between the UV layout and the model. The Tab key does the same while the pointer is over the view.

In 3D: drag to turn the model, use the wheel to zoom, press **Frame** to see all of it. With several LOD levels, the buttons **LOD0**, **LOD1**… over the view choose the one shown.

## Save the work
<!-- step tab=cleanup target="Overwrite FBX" done=next -->

What a tab makes or fixes stands in the open scene first. It is lost if you close Unity without saving it into a file:

- **Overwrite FBX** writes the changes into the model's own FBX. It asks first. Undo does not bring the old file back, so keep the project in version control.
- **Export New FBX** writes a new file and leaves the old one as it is.

While there is nothing to save, or something has to be done first, the buttons are off and the line under them says why. You do not have to press anything now.

## Where to go next
<!-- step target="Guide" done=next -->

This pane is the guide. It follows you: open any tab and it shows the page about that tab, with a lesson where there is one. **Under the pointer** at its foot explains the control you point at.

The **Start** tab lists every job Mesh Lab does. When you do not know which tab you need, begin there.
