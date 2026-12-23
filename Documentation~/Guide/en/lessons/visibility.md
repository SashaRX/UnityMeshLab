<!-- lesson tab=visibility order=150 minutes=10 -->
# Find the objects nobody sees

You let the tab look through a level with the player's eyes, read the list of hidden objects, and learn how to turn them off and on again. The lesson itself turns nothing off, and no file of your project changes.

## Open a level
<!-- step tab=visibility done=next -->

Open a scene with a floor and a few rooms or houses. If the game shows other scenes beside it, open those too: they also hide things.

Save the scene once if it is new. Nothing has to be selected.

Then press **Level** and **Visibility** in the window. Settings are on the left, the result comes on the right.

## See where the player stands
<!-- step tab=visibility target="Places > Show places" done=press stay=yes -->

Turn on **Show places**, if it is not on yet, and wait until the number under it appears.

Now look at the Scene view. Each line is a place where the player can stand, as high as the eyes: yellow near walls, blue in the open.

Look into a few rooms. A room without lines is one the player never enters, as far as the tab knows. All that stands in it would count as never seen.

If you see a message with a red sign and no lines, read it: the floors may need colliders.

## Say what your player can do
<!-- step tab=visibility target="Player > The player" done=next -->

At first the player climbs onto boxes and roofs. If yours only walks, choose **Walks only** and watch the lines on the roofs go.

In **Eye height, m** below, Stand and Crouch are the height of the camera over the floor, + Jump is how much a jump adds. For the lesson leave the numbers as they are.

## Calculate
<!-- step tab=visibility target="Calculate" done=finish -->

Press **Calculate**.

The progress is in the strip at the bottom of the window, with **Cancel**. A large level takes a while. You can look around in the Scene view meanwhile, but do not move anything and open no other scene: the result would be out of date at once.

The lesson goes on when the calculation is over. If a message with a red sign appears under the button, do what it says, then press **Calculate** again.

## Read the four states
<!-- step tab=visibility target="Never seen" done=next -->

The buttons over the list count the objects of each state and show or hide them:

- **Never seen**, red: no eye saw any part of it. One sunk under the floor reads "Under the ground" in the list.
- **Mostly hidden**, orange: the player sees a small part
- **Too far**, grey: further than the view distance, so nobody looked. The button is there only if there are such objects.
- **Visible**, green: all the rest, not listed at first

"(moves?)" after a name: the object is not marked Static. A door or a lift may come into view later.

## Go to a hidden object
<!-- step tab=visibility target="Frame" done=press stay=yes -->

Press **Frame** in the first row that says **Never seen**. The Scene view goes to the object. It is red, and you see it through walls.

Ask yourself two things. Does another camera of the game look here, for example in a cutscene? Is it a roof or an outer wall that keeps the sun out?

If there is no such row, nothing is hidden in this level. Turn on **Visible** to have some rows for the next step.

## Ask why something is visible
<!-- step tab=visibility target="Who sees it" done=next -->

Turn **Show places** off first: its lines are yellow too.

Leave **Who sees it** on. Turn on **Visible**, if it is not on yet, and click any name in the list.

Yellow marks in the Scene view are the places that see the object, with lines to it. If the player could never stand there, the places are wrong, not the object.

Turn **Visible** off again to hide those rows.

## Think of the shadow
<!-- step tab=visibility target="What to do with never seen objects > Keep their shadows" done=next -->

A roof nobody sees still keeps the sun out of the rooms. If you turn it off, its shadow goes too, and the next bake lights the rooms from above.

With **Keep their shadows** on, the object is not drawn, but its shadow stays. Turn it on when roofs, ceilings or outer walls are in the list.

## Know how to turn off, and back on
<!-- step tab=visibility target="What to do with never seen objects > Turn Off Never Seen" done=next -->

You do not have to press it now. **Turn Off Never Seen (N)…** asks first. Then it stops drawing the listed red objects. They stay in the scene, and their colliders still stop the player. If the button is grey, point at it to read why: often the scene changed after the calculation, and it wants a new one.

- Keep it: save the scene, then bake the light again.
- Take it back at once: Ctrl+Z.
- Take it back tomorrow: **Turned off (N)** appears above the list. Press it, then **Turn All Back On (N)**, and save the scene.

## Tidy up, and what comes next
<!-- step tab=visibility target="Places > Show places" done=next -->

If **Show places** is still on, turn it off. The result stays: with a saved scene it is here again after a restart.

The page [Visibility](../visibility.md) says how to take hidden meshes out of their prefabs for good, and what to do when a result looks wrong.

For the light of the level go on with [UV2 Transfer](../uv2-transfer.md) for lightmap UVs and [Light Probes](../light-probes.md) for characters and other moving things.
