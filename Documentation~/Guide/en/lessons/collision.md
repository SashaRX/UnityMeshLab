<!-- lesson tab=collision_mesh order=30 minutes=6 -->
# Make collision for a prop

You take one model that stands still in the scene, such as a chair, a cabinet or a barrier, and make the simple meshes physics uses in its place. Everything stays in memory: no file changes until you save, and the lesson leaves that to you.

## Open the tab
<!-- step tab=collision_mesh done=tab -->

Physics does not need every screw of a model. It needs a simple shape that costs little. The tab **Collision** makes one.

Press **Model** in the first row of tabs, then **Collision** in the second.

## Show a model
<!-- step tab=collision_mesh target="What Is It?" done=visible -->

1. If the scene has no model, drag an FBX from the **Project** window into it.
2. Click the model in the **Hierarchy**.

The part **What Is It?** appears at the top of the tab. If something else stands there:

- "has no LODGroup": press **Add LODGroup to**. It is the component that holds the levels of detail, and the tab needs one. Undo takes it off again.
- "is more than one model": you selected the object over several models. Click one of them.

## Say what the object is
<!-- step tab=collision_mesh target="What Is It? > Static Prop" done=press -->

Press **Static Prop**: an object that stands still. This one press sets everything below it.

The question that matters is whether the object moves. One that falls or is pushed has a Rigidbody, and Unity lets it collide only by convex shapes, those without dents. For such an object you would press **Dynamic Prop** or **Dynamic Simple**.

## Look at the preview
<!-- step tab=collision_mesh target="Live Preview" done=next -->

In a moment coloured lines appear over the model, in the 3D view and in the Scene view. They are the edges of its collision. If there are none, tick **Live Preview**.

Turn the model and look:

- Do the lines keep close to the surface?
- Is every opening free that a player should reach through?

The line under **Live Preview** counts them: "Preview: 5 colliders, 1,240 triangles". Small parts such as bolts have no lines. They are skipped on purpose.

## Change one part
<!-- step tab=collision_mesh target="Method" done=next -->

The tree **Parts** lists the model's objects. Each of them can be made in its own way.

1. Click a row under the first one. If there is only one row, use that.
2. In the box under the tree set **Method** to None.

The lines of that part go, and its row says "None: no collider". This is how you leave out a part nobody touches.

Press Ctrl+Z to put it back.

## Keep what you see
<!-- step tab=collision_mesh target="Generate" done=finish -->

The preview is only a picture. Press **Generate** to make the meshes that can be saved.

This changes neither the scene nor the FBX. The strip at the bottom of the window shows the progress, with **Cancel** beside it.

## Read the result
<!-- step tab=collision_mesh target="Result" done=next -->

**Result** has a line for each part: how it was made, and its triangles before and after. Under it stands how far the shape is from the model, for example "Fit: at most 2.1 cm".

A few centimetres are fine for a cabinet. If a part is too rough, pick its row in **Parts**, lower **Tolerance (%)** and press **Generate** again.

## See both together
<!-- step tab=collision_mesh target="Model + Collision" done=press -->

After **Generate** the 3D view shows the collision meshes alone. The model is not gone.

Press **Model + Collision** over the view to see the model with the lines on it. **Collision Only** goes back. If the two buttons are not there, the view shows the UV layout: press **3D** at its bottom.

## Save it if you want to keep it
<!-- step tab=collision_mesh target="Overwrite FBX" done=next -->

You do not have to press anything now. This is how the work is finished:

1. **Overwrite FBX** writes the meshes into the model's own file. It asks first. Undo does not bring the old file back. **Export New FBX** writes a new file instead.
2. Nothing collides yet: the file has meshes, but no colliders. **Make Colliders…** appears under **Result** after the save and opens the tab that adds them.

To leave no trace of the lesson, press **Clear Result**, then **Automatic** under **What Is It?**. If you added a LODGroup on the way, remove that component in the Inspector.

## Where to go next
<!-- step tab=collision_mesh done=next -->

- The page **Collision** of this guide: objects that move, single pieces of a mesh, ground, and what the messages mean.
- **Prepare** makes colliders of the saved meshes, and collision for many models at once.
- **LOD Setup** adds a collider by hand, for a model no recipe of the project is for.
