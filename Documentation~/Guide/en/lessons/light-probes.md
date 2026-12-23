<!-- lesson tab=light_probes order=140 minutes=10 -->
# Put light probes into a level

You will let the tab find the places for light probes, put them into the scene, bake, and check the bake. Take a small level, or one room, with colliders on its floor and walls and a few lights set to Baked or Mixed. The calculation and the bake add their own time. The tab changes nothing in the scene until step 7 of this lesson.

## Open the tab
<!-- step tab=light_probes done=next -->

1. Open the level in Unity. For the lesson work in a copy: **File > Save As**, with a new name.
2. Press **Level** in the first row of tabs, then **Light Probes** in the second.

Nothing has to be selected. This tab takes the whole open scene.

## Say how low the player gets
<!-- step tab=light_probes target="2 Calculate > Player > Lowest player pose" done=next -->

If **2 Calculate** is not open, click it. Leave **1 Areas** alone, a first run does not need it.

The tab puts probes where the player can be. In **Lowest player pose** choose the lowest pose of your game. Lying finds the space under tables too, but makes more probes and takes longer. Take Standing if the player never crouches.

## Calculate
<!-- step tab=light_probes target="2 Calculate > Calculate Rooms Found + Open Ground" done=press -->

Press the large button. What it says depends on the rooms the tab knows already.

## Wait for the probes
<!-- step tab=light_probes target="Take Result" done=visible -->

The strip at the bottom of the window says what is being done, and has **Cancel**. One room is soon ready, a whole level takes minutes.

You may open another tab meanwhile, but do not edit the scene, press Play or close the window. When the calculation is over, the line "Next:" at the top of the tab gets the button **Take Result**.

The tab says there is no ground to stand on? Then the floor has no collider. Add one and calculate again.

## Look at them
<!-- step tab=light_probes target="corners" done=next -->

Turn to Unity's Scene view. Each small ball is a probe, a point in the air that will store light. Its colour says what it is for, and these buttons hide and show one kind each.

- Click a ball: beside it you read why it stands there.
- Is there a list **Places to look at** under the result? Its places are the small orange and red squares: there the light will be wrong. (The orange balls are corner probes, nothing is wrong with them.) One where the player never gets does no harm.
- A line with the sign **!** counts such places for the whole set. A few outside the probes are fine: go on. A line that starts with the name of a room says what is wrong in that room. No place for the player to stand? Fine for a closed-off space, else its floor needs a collider.

No balls at all? Check **Show in Scene** at the top of the tab and the Gizmos button of the Scene view.

## Take the result
<!-- step tab=light_probes target="Take Result" done=press stay=yes -->

Press **Take Result** on the line "Next:" at the top of the tab. The step **3 Draft** opens by itself. If you pressed the button under the result, it did the same: press **Next** here.

So far the probes were only in memory. The draft is your own copy: it is saved on this computer, and you can edit it. The scene still knows nothing of it.

## Write them into the scene
<!-- step tab=light_probes target="3 Draft > Create a Light Probe Group and Write" done=press stay=yes -->

Press **Create a Light Probe Group and Write**. A new object appears in the Hierarchy, named as in **New group's name**. It holds all the probes, and Ctrl+Z takes it back.

- Does the button read "Write to …"? The draft already belongs to a group. Press it if the probes of that group may be replaced.
- The tab may say that some probes are duplicates or stand where the player cannot be. Leave them for the lesson: step 9 looks at the probes again after the bake.

To move, add or delete probes by hand there is **Edit in Scene**. The lesson does without it.

## Save and bake
<!-- step tab=light_probes done=next -->

A new probe is empty. It gets its light from a bake.

1. Did the level have probes before? Open **Groups** in the tab and take the tick off the old group, or both will be baked.
2. Save the scene: Ctrl+S.
3. Open **Window > Rendering > Lighting** and press Generate Lighting.
4. Wait until Unity is done. A large level can take long.

Then drag a character or a ball that is not Static through the level. Its light now changes from place to place.

## Check the bake
<!-- step tab=light_probes target="4 After a Bake > Refine the Draft from the Bake" done=finish stay=yes -->

1. Open the step **4 After a Bake**.
2. Press **Refine the Draft from the Bake**. It finds probes that came out dark, that are missing or that are not needed, and mends the draft.
3. Read what it says. If it changed something, go to **3 Draft**, write once more, save and bake.

You may open another tab meanwhile, but do not close the scene.

Is the button grey? The reason stands under it. Most often the scene has not been baked since the write.

## Where next
<!-- step tab=light_probes done=next -->

- To edit probes by hand, calculate one room again or leave a part of the level out, read the page [Light Probes](../light-probes.md).
- If an object is lit wrong, press **Inspect a point** in the panel of the Scene view and click the floor under it. You see the four probes that light it.
- If your rooms have names of one kind, or the player is on another layer, set it in **Scene Rules** at the top of the tab.
- To find what the player never sees in this level, go on with [Visibility](../visibility.md).
