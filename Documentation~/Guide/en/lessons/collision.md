<!-- lesson tab=collision_mesh order=50 minutes=6 -->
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

- "has no LODGroup": press the button under it. It says **Make Collision for** and the model's name, and takes the model as it is. If the meshes are named as LODs it says **Add LODGroup to**: that adds the component that holds the levels of detail, and Undo takes it off again.
- "is more than one model": you selected the object over several models. Click one of them.

## Say what the object is
<!-- step tab=collision_mesh target="What Is It? > Static Prop" done=press stay=yes -->

Press **Static Prop**: an object that stands still. This one press sets everything below it. The last line of this box says where your choice is kept. You can leave it so.

The question that matters is whether the object moves. One that falls or is pushed has a Rigidbody, and Unity lets it collide only by convex shapes, those without dents. For such an object you would press **Dynamic Prop** or **Dynamic Simple**.

## Look at the preview
<!-- step tab=collision_mesh target="Live Preview" done=next -->

In a moment light blue lines appear over the model, in the 3D view and in the Scene view. They are the edges of its collision. If there are none, tick **Live Preview**.

The tab calls this kind of collision Proxy: a simple mesh made of the part's own pieces. The orange and black lines are the model's own. Turn off **Borders** and **Wire** under the canvas to see the blue ones better.

Turn the model and look:

- Do the lines keep close to the surface?
- Is every opening free that a player should reach through?

The line under **Live Preview** says what they cost: "Preview: collision for 5 parts, 1,240 triangles". Small pieces of a part, such as bolts, have no lines. They are skipped on purpose.

## Pick one part
<!-- step tab=collision_mesh target="Parts" done=next -->

The tree **Parts** lists the model's objects. Each of them can be made in its own way.

Click a row under the first one. The box under the tree now has the part's name as its title, not "Model". On the model, the lines of the other parts fade.

Is there only one row? Then use that.

## Change it
<!-- step tab=collision_mesh target="Method" done=next -->

Set **Method** to None. The lines of that part go, and its row says "None: no collider". This is how you leave out a part nobody touches.

Press Ctrl+Z to put it back. Before you go on, the row must not say None any more, and the lines are back.

## Keep what you see
<!-- step tab=collision_mesh target="Generate" done=finish -->

The preview is only a picture. Press **Generate** to make the meshes that can be saved.

This changes neither the scene nor the FBX. Often it is over at once, because the preview has made the parts already. If it takes longer, the strip at the bottom of the window shows the progress, with **Cancel** beside it.

## Read the result
<!-- step tab=collision_mesh target="Result" done=next -->

The box can be longer than the column: scroll down to read all of it.

**Result** has a line for each part: how it was made, and its triangles before and after. Under it stands how far the shape is from the model, for example "Fit: at most 2.1 cm (1.4% of the size), 4 mm on average".

Go by the average and by the lines on the model. The largest distance may lie inside the model, where nothing touches the shape. A few centimetres are fine for a cabinet. If a part is too rough, pick its row in **Parts**, lower **Tolerance (%)** and press **Generate** again.

## See the collision alone
<!-- step tab=collision_mesh target="Collision Only" done=press stay=yes -->

The 3D view shows the model with the lines of its collision on it. You can also look at the new meshes by themselves.

Press **Collision Only** over the canvas: these surfaces are what the game will collide with. **Model + Collision** brings the model back.

If the buttons are grey, a setting changed since: press **Generate** again. If they stay grey, every part is set to None: pick the row in **Parts**, set **Method** to Proxy and press **Generate** again. If the two buttons are not there, the view shows the UV layout: press **3D** at its bottom.

## Save it if you want to keep it
<!-- step tab=collision_mesh target="Overwrite FBX" done=next -->

You do not have to press anything now. This is how the work is finished:

1. **Overwrite FBX** writes the meshes into the model's own file. It asks first. Undo does not bring the old file back. **Export New FBX** writes a new file instead.
2. Nothing collides yet: the file has meshes, but no colliders. After the save scroll the left column down: **Make Colliders** stands under **Result**. It gives the object in the scene its colliders.
3. The colliders are in the scene, so save the scene with Ctrl+S.

## Leave no trace
<!-- step tab=collision_mesh target="Result > Clear Result" done=press stay=yes -->

Did you save the collision and want to keep it? Then press Next.

If not, take back what the lesson set:

1. Press **Clear Result**.
2. If you changed a part and left it so, pick its row in **Parts** and press **Reset to As Above**.
3. Scroll up and press **Automatic** under **What Is It?**.
4. If you added a LODGroup on the way, remove that component in the Inspector.

## Where to go next
<!-- step tab=collision_mesh done=next -->

- The page [Collision](../collision.md) of this guide: objects that move, single pieces of a mesh, ground, and what the messages mean.
- [Prepare](../prepare.md) can make collision and colliders for many models at once. Its step Collision is off at first: turn it on there.
