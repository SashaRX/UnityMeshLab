<!-- page tab=visibility order=150 -->
# Visibility: find what the player never sees

Looks at the open level from every place the player can stand at, and lists the objects hidden from all of them. You can turn those objects off, or take their meshes out of their prefabs.

New here? Take the lesson [Find the objects nobody sees](lessons/visibility.md).

> The tab knows only the eyes of a player on foot. If your game also shows the level from behind the player, from above, from a vehicle or in cutscenes, an object on the list can still come into the picture. Check those views yourself.

## When to use it

- The level is mostly built: houses, walls and props stand where they will stay.
- The baked light is not final yet. Turn objects off before the last bake, not after it.
- You look for things that sank under the ground or ended up inside a wall.

Something else is better when:

- You still move walls around. Each such change makes the result out of date.
- Objects should disappear only while the player looks elsewhere. That is Unity's own Occlusion Culling, which works while the game runs. This tab finds what is hidden from everywhere.
- You have one model and no level. The tab reads whole scenes and does not care what is selected.

## What you need first

- **All scenes that stand together in the game, open at once.** What is in a closed scene hides nothing and is not judged.
- **The scenes saved at least once.** Without that the tab cannot remember what it turned off.
- **A floor to stand on:** a baked NavMesh, or colliders on the floors. Without a NavMesh the tab works out the walkable floor from the colliders. Nothing you baked changes.
- **Colliders on the walls.** They stop the player when the tab looks for the way into rooms and onto ledges.
- **The numbers of your player:** how high the camera is, how high a jump goes. Ask a programmer.

## The short way

1. Press **Level**, then **Visibility**.
2. In **The player** choose what your player can do. Under it, type the height of the camera.
3. Turn on **Show places**. Yellow and blue lines appear in the Scene view where the player can stand. Look into every room: is one without lines? Read "Check where the player can stand" below.
4. Press **Calculate**. The progress and Cancel are in the strip at the bottom. Until it is over, do not move or delete objects.
5. The list on the right shows what nobody sees. In the Scene view these objects are red, also through walls. **Frame** in a row takes you to one.
6. If a roof, a ceiling or an outer wall is among them, turn on **Keep their shadows**.
7. Press **Turn Off Never Seen (N)…**, then **Turn Off** in the question.
8. Save the scene (Ctrl+S), and bake the light again.

## What "never seen" means

The tab picks points on the surface of each object. Then it looks at them from the player's eyes over every place: standing, crouching, at the top of a jump. An object gets one of four states:

- **Never seen**, red: no eye reached any of its points. If it is sunk under the floor, the list says "Under the ground".
- **Mostly hidden**, orange: the player does see it, but only a small part of its surface.
- **Too far**, grey: it is further away than the view distance, so the tab did not look. It may stand in full view.
- **Visible**, green: all the others.

What it does not mean:

- **That the object does nothing.** A roof nobody sees still casts a shadow and keeps the sun out of the room.
- **That it is certain.** The tab tries many points, not all. A thing that shows only through a crack can be missed.
- **That it stays hidden.** A door or a lift is judged where it stands now. Its name ends with "(moves?)" when it is not marked Static but other objects are. In a level where nothing is Static, look for such things yourself.
- **That no camera sees it.** Only the player's eyes were tried.

## Check where the player can stand

The result is as good as the places it looks from. Turn on **Show places**: each line goes from the floor up to the eyes, yellow near walls and corners, blue in the open.

- **A room has no lines.** For the tab the player never enters it, so everything inside counts as never seen. Give its floor a collider. See that **Walk into rooms** is on. If a door is in the way, its name must hold one of the **Door words**, like Door_01.
- **Lines on a roof the player cannot reach.** Then too little counts as hidden. Turn off **Parkour**, or lower **Parkour reach, m**.
- **Lines where a wall should stop the player.** The wall has no collider.
- **No lines at all.** The red text under the tick says why.

If you repaired a floor or a wall and the lines did not follow, press **Read Again**.

After a run, open the box **What the run took into account**. It names the doors taken as open and the materials taken as glass.

## Look before you turn off

1. Leave **X-ray** on and go through the level in the Scene view. Red shows through walls.
2. Click a row to select its object, press **Frame** or F to go to it.
3. Think of the other cameras of your game, and of the names with "(moves?)".
4. Leave out what should stay: the buttons take only what the list shows. Narrow it with **Search** or **Filter**.

Why does an object count as visible? Turn on **Visible (N)** and click its row. With **Who sees it** on, the places that see it are yellow, with lines to it. If the player cannot get to such a place, the places are wrong: see the section above. If the line goes through something that should hide the object, look at the box **What blocks the view**.

## Turn the objects off

Press **Turn Off Never Seen (N)…** and confirm. Then save the scene.

Only the drawing goes off: the Mesh Renderer component, at every LOD. The object stays in the scene. Its collider still stops the player, its scripts still run.

**Mostly hidden too** adds the orange ones. The player sees a part of them, so look at each before you use it.

**Off** in a row turns off that one object, whatever its state, without a question.

### Shadows and light

An object nobody sees can still cast a shadow, or keep the sun out of a room.

- **Keep their shadows** on: the object is not drawn, but goes on casting its shadow. Its Cast Shadows becomes Shadows Only.
- Off: the shadow goes too. Without its roof, a house gets sun inside.

Bake the light again in both cases. The lightmaps and light probes were made with these objects in place.

## Turn them back on

At once: Ctrl+Z.

Tomorrow, or in a month:

1. Open the same scene.
2. Press **Turned off (N)** above the list.
3. Press **Turn All Back On (N)**, or **On** in the row of one object. The shadow setting comes back as it was.
4. Save the scene.

This list is kept on your computer only. On another one it is empty: take the scene from version control, or tick the Mesh Renderer in the Inspector by hand. For a colleague, press **Export (N)…** over the same list: the file names every object.

## Take the meshes out for good

Turning off changes the scene. **Make Prefabs Without Them (N)…** makes new prefabs.

**Turn Off**:

- takes a moment and can be undone any day
- works for every object
- can keep the shadow
- leaves the mesh in the level: it is not drawn, but still loaded

**Make Prefabs**:

- takes the mesh out of the level
- works only for objects placed from a prefab or a model file
- always loses the shadow
- has no button for the way back once Unity was closed

So turn off first, play the level for a while, and make prefabs when it is final. Objects that are off already are not in a new result: turn them back on and press **Calculate** before you make the prefabs.

1. Press **Make Prefabs Without Them (N)…**. The tab looks through the prefabs, then says how many files it will save. Confirm with **Save Prefabs**.
2. Beside each prefab stands a new one, for example `House_removeInvisible.prefab`: a variant without the hidden meshes. Colliders, scripts and children stay.
3. The objects in the open scenes now use the new prefabs. The old prefab does not change, and other scenes go on using it.
4. Save the scene and press **Calculate** again: the old result no longer fits.

Ctrl+Z puts the old prefabs back into the scene. The new files stay in the project; delete them yourself.

## After the level changes

A yellow message over the list says what changed, for example "The scene changed since this result: 'Crate_03' moved." Something hidden may show now, so turning off waits.

- Press **Calculate** again. This is always right.
- Press **Use It Anyway** only if the change opened no new view: a crate was moved, a street lamp added. Never after a wall or a door changed.

Light sources, object names and material colours do not matter.

What you turned off earlier is not looked at again, and it hides nothing. After a large change, turn everything back on first, then calculate.

## Controls

### Player

| Control | What it does |
|---|---|
| **The player** | What the player can do: only walk, also crouch and jump, or also climb and drop (at first). Fills in the numbers below; the camera height stays. More freedom means more places and fewer hidden objects. It reads Own values when you typed other numbers. |
| **Eye height, m** | Stand: the camera over the floor, 1.7 at first. Crouch: the camera of a crouching player, 1; finds what is seen under tables. Jump: how far a jump lifts it, 0.8; finds what is seen over fences. 0 in Crouch or Jump: the player cannot. Each height adds time. |
| **Parkour** | On at first. The player also gets onto boxes, ledges and roofs. Off: only where one can walk. |
| **Parkour reach, m** | Climb: the highest ledge, 2.1 at first. Jump: the widest gap, 4. Drop: the greatest height it drops from, 4. 0 takes that move away. Set the numbers of your own game. |
| **Player radius, m** | Half the player's width, 0.45 at first. A passage narrower than twice this is closed. Counts only where the level's own NavMesh does not reach. |
| **Max view distance, m** | How far the player sees, 300 at first. What is further from every place becomes Too far. Raise it if there are many of those. 0: no limit, slower on a large level. |

### Places

| Control | What it does |
|---|---|
| **Denser at edges** | On at first. Places stand closer together near walls, corners and doorways, where the view changes most. Off: the same distance everywhere. |
| **Spacing, m** | How far apart the places stand. Edges: near walls, 1 at first. Open: the most in the open, 3. With Denser at edges off there is one number. Smaller finds more narrow views and takes longer. The least is 0.25. |
| **Walk into rooms** | On at first. Adds the rooms behind doors when the NavMesh ends at the door. |
| **Show places** | Off at first. Draws the places in the Scene view and counts them. The same button stands over the result. |
| **Read Again** | Beside the count. Reads anew where the player walks. Needed only when the lines missed a change. |

### Objects

| Control | What it does |
|---|---|
| **Layers** | Everything at first. Objects on other layers are ignored: they are not judged and hide nothing. |
| **Static only** | Off at first. On: only objects marked Static are judged. The others still hide what is behind them. |
| **Parts of a LOD Group** | On at first. If LOD0 holds meshes with different names, each name is judged alone and shown like "Fence / Front". Off: a LODGroup is one object. |
| **Mostly hidden under, %** | 10 at first. If the player sees less of the surface than this, the object is Mostly hidden, not Visible. |

### What blocks the view

| Control | What it does |
|---|---|
| **Cutout blocks the view** | On at first. Leaves, fences and grates hide what is behind them, but not through the holes of their texture. Off: they hide nothing. |
| **Terrain blocks the view** | On at first. A hill hides what is behind it. |
| **Glass does not block** | On at first. The player sees through materials that Scene Rules name as glass. Off: only through transparent ones. |
| **Doors are open** | On at first. A door hides nothing and stops nobody, since it can open in the game. The door itself is still judged. |
| **Door words** | How names of doors begin, with commas between: "door, gate" at first. "door" finds Door_01 and DoorLeft, not Indoor. Add the words of your project. |
| **Scene Rules…** | Opens the [project settings](settings.md) that say what is glass, what is a door and which layer the player is on. Light Probes uses the same ones. |

### Fine-tuning

| Control | What it does |
|---|---|
| **Fine-tuning** | Settings you rarely need. "(changed)" in the title: one is not at its default. |
| **Defaults** | Puts these settings back. The four boxes above have a button like this at the right of their titles, each for its own settings. Grey while nothing is changed. |
| **Place limit** | 40000 at first. If the level gives more places, they are moved apart until they fit, and a yellow message says so. Raise it for a closer look at a large level. |
| **Points per object** | 32 at first, up to 512. How many points of each object are looked at. Raise it when large objects are called hidden though a corner shows. Slower. |
| **Every object from both sides** | Off at first. Two-sided materials are recognised without it. Turn it on if a shader of your project draws both sides and has no setting for that. |
| **Render on the GPU** | On at first. Faster. Off: the same result, slower. |
| **View size, px** | 256 at first. The size of the small pictures the graphics card draws to find visible objects quickly. |
| **Trust the views** | Off at first. Much faster on a large level, but it can call a visible object Never seen. Do not use it for the last run. |

### Calculate

| Control | What it does |
|---|---|
| **Calculate** | Starts. Uses all open scenes and changes nothing in them. |
| **What the run took into account (N)** | What was read as walkable, glass, doors and leaves. Look here if the result is strange. |

### The result

| Control | What it does |
|---|---|
| **Result**, **Turned off (N)** | Switches between the last result and what you turned off. Appears once something was turned off. |
| **Use It Anyway** | Lets you use a result though the scene changed. |
| **Never seen (N)** | On at first. Shows or hides the red ones in the list. |
| **Mostly hidden (N)** | On at first. The orange ones. |
| **Too far (N)** | On at first. The grey ones. There only if there are some. |
| **Visible (N)** | Off at first. The green ones. |
| **Search** | Keeps the objects whose place in the Hierarchy holds these letters, for example "House/Roof". |
| **Filter** | More ways to shorten the list. The title says what is set. |
| **Seen, %** | How much of the surface the player sees, from and to. |
| **Triangles at least** | Leaves out light objects. |
| **Size, m** | The largest side of the object, from and to. 0: no limit. |
| **Seen from within, m** | Only objects the player sees from this distance or closer. Never seen ones stay in the list. |
| **Under the ground only** | Only what is sunk under the floor. |
| **Clear** | Empties the filter. |
| **No fill**, **Fill**, **X-ray** | How the Scene view paints the listed objects: not at all, where you see them, or through walls (at first). |
| **Boxes** | On at first. A wire box around each listed object. |
| **Who sees it** | On at first. For the object you clicked, shows the places that see it. |
| **Select Listed (N)** | Selects everything listed in the Hierarchy. |
| **Export (N)…** | Writes the list to a file, CSV for a spreadsheet or JSON for a script. |

The list has four columns: State, Object, Seen, Tris. Click a title to sort by it. Seen is the share of the surface seen from anywhere: a wall seen from one side only has about 50%. Tris is the triangles of LOD0.

### What to do with never seen objects

| Control | What it does |
|---|---|
| **Mostly hidden too** | Off at first, and again after each run. The button below then takes the listed orange objects too, and its label says so. |
| **Keep their shadows** | Off at first. An object turned off goes on casting its shadow. Not for prefabs. |
| **Turn Off Never Seen (N)…** | Turns off the listed red objects, after a question. Never takes Visible or Too far. |
| **Make Prefabs Without Them (N)…** | Saves prefabs without the listed red objects and uses them in the open scenes, after a question. |
| **Frame** | In a row: selects the object and shows it in the Scene view. |
| **Off**, **On** | In a row: this object alone, off or on again. |

### Turned off

| Control | What it does |
|---|---|
| **Turn All Back On (N)** | Turns on everything in this list, with its shadow as it was. |
| **Forget On or Gone (N)** | Takes out the rows of objects that are on again or deleted. |
| **Forget** | The same for one row. The scene does not change. |

## What is saved and where

- **What you turned off** is in the scene. Without Ctrl+S it is lost.
- **New prefabs** lie beside the old ones, or beside the FBX if the object was placed straight from a model.
- **The list Turned off** and **the last result** are in the folder `Library/MeshLab` of the project, on this computer only. They are there again after a restart. The places in the result are not: for **Who sees it** press **Calculate** once more.
- **Settings** are yours alone, and the same for every scene of the project.

## If something is off

- **"The tab does not know where the player can stand"**: there is no NavMesh and no floor with a collider. Bake a NavMesh, add colliders, or check the Player Layer in **Scene Rules…**.
- **"Nothing to judge: the open scenes have no object with a mesh, turned on, on the chosen Layers."** Set **Layers** to Everything.
- **"Nothing to judge: Static only is on"**: nothing is marked Static. Turn **Static only** off.
- **"The level is too large for the Place limit"**: the places stand further apart than you asked. Raise **Place limit** if you need more care.
- **"The NavMesh is too large for the place limit even at a wide spacing."** Raise **Place limit** or **Spacing, m**.
- **"object(s) left out, their meshes cannot be read"**: turn on Read/Write in the import settings of their models.
- **"their holes cannot be read"**: these fences or leaves were taken as open. No harm: a few more objects count as visible.
- **"Whether the scene changed since this result is not known"**: Unity was restarted, or the scene was opened anew. Calculate again, or press **Use It Anyway** if you are sure.
- **"This list goes when scripts compile, Play Mode starts or the window closes"**: save the scene, then the result is kept.
- **"No prefab to save"**: the hidden objects come from no prefab, or from a package. Turn them off instead.
- **Far too much is never seen.** Some rooms have no places. Turn on **Show places**.
- **Nothing at all is hidden.** The player gets onto roofs, or walls have no colliders. Look at the places, then at **Parkour**.
- **The list is empty, but the button Never seen has a number.** **Search** or **Filter** still holds what you set last time.

## Good to know

- Not read at all: trees and grass of a Terrain, particles, sprites, objects that are off already or have the tag EditorOnly.
- Characters are judged in the pose they have now.
- The work goes on behind other tabs and stops when you close the window.
- [Light Probes](light-probes.md) finds the walkable floor in the same way and shares the scene rules.
- What the strip at the bottom shows is on the page [The window](window.md).
