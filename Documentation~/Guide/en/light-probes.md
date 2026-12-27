<!-- page tab=light_probes order=140 -->
# Light Probes: give moving objects the light of your level

Reads the open scene, works out where light probes are needed in rooms and outside, and writes them into a Light Probe Group. After a bake it shows which probes came out bad and mends them.

New here? Take the lesson [Put light probes into a level](lessons/light-probes.md).

## What light probes are for

Baked light lies in lightmaps, textures on the floors and walls. A character, a door or a thrown bottle has none. It takes its light from **light probes**: points in the air that store the light arriving there during the bake.

- A moving object is lit by the four probes around it, mixed together.
- So probes belong on both sides of every change of light: at a doorway, at the edge of the sun's shadow, at the corner of a house.
- Where the light is even, a few are enough. More of them only make the bake longer and take memory.
- If a room has no probes, an object in it takes the light of the street or of the next room.
- A probe inside a model or under the floor bakes black and darkens whatever comes near.

Unity keeps probes in a **Light Probe Group**, a component on an object of the scene. This tab fills it for you.

## When to use it

- The level has baked light, and characters, vehicles or props move through it.
- It has probes already, set by hand or on an even grid, and you want to replace or clean them.
- After a bake a character turns black in one place, or is far too bright in a dark room.

The tab is of no use when:

- The project uses **Adaptive Probe Volumes** (Unity 6, a choice in the render pipeline asset). Unity then places probes by itself and ignores Light Probe Groups. A message at the top of the tab says so.
- All lights are Realtime and nothing is baked: probes would have no light to store.

A Unity Terrain is not read yet: its ground gets no probes. The rooms and the ground made of meshes in the same level do.

Another tab is the right one when:

- the walls and floors need UVs for their lightmap: [UV2 Transfer](uv2-transfer.md)
- you look for objects the player never sees: [Visibility](visibility.md)

## What you need first

- The level open, and saved as a scene. Nothing has to be selected: the tab takes the whole active scene.
- **Colliders on floors, walls and ground.** The tab looks for the places the player can be at, and it reads them from colliders, not from what you see. A floor without a collider gets no probes.
- The right **Player Layer** in [Scene Rules](settings.md). With a wrong one walls may not stop the player, and the probes come out in the wrong places.
- For the bake: lights set to Baked or Mixed, and the things that never move marked Static. The sun should be on, since its shadow decides where the probes outside go.

You need no names for rooms and no areas. The tab finds the rooms by itself.

## The short way

1. Press **Level**, then **Light Probes**. If **2 Calculate** is not open, click it. Leave **1 Areas** alone.
2. In **Lowest player pose** choose the lowest pose your game has. Take Standing if the player never crouches or crawls.
3. Press the large button **Calculate Rooms Found + Open Ground**. A level takes minutes. You can go on using Unity or open another tab, but do not edit the scene, press Play or close the window. **Cancel** in the strip at the bottom stops it.
4. Small coloured balls stand in the Scene view: the probes. Press **Take Result** on the line "Next:" at the top of the tab.
5. The step **3 Draft** opens. Press **Create a Light Probe Group and Write**. Now the scene has an object with the probes.
6. Save the scene (Ctrl+S).
7. Open **Window > Rendering > Lighting** and press Generate Lighting. The probes hold no light until this bake.
8. Come back to **4 After a Bake** and press **Refine the Draft from the Bake**. If it changed something, write the draft, save and bake once more.

> The line "Next:" under the header always says what comes now. Its button does it or opens the step.

## Result, draft, group

The probes go through three places. Most lost work is lost between them.

- The **result** is what Calculate found. It is only in memory: it is gone when you close the window or press Play, when scripts compile, and when you open another scene.
- The **draft** is your working copy. It is saved by itself on this computer, and you edit it. The scene knows nothing of it.
- The **group** stands in the scene. Only the group is baked, goes into the game and reaches your team, once you have saved the scene.

## Look at the result

The Scene view shows the probes in the colours of what they are for: corners, props, fill, light. Click one, and beside it you read why it stands there. The panel in the corner of the Scene view has the key.

Under **Result** stands a line about the whole set of probes. It names only what is not right: places of the player and objects "outside the probes" or "with light from behind a wall", probes inside a collider, probes too close to each other. A few of them are fine. "Nothing to mend" is best.

1. Find **Places to look at** under the result. Each line is a room. If "No problems: …" stands there instead, there is nothing to check.
2. Press **Show ›**: the Scene view goes to the first place, then to the next. Small orange squares are outside the probes: Unity can only guess the light there. Red squares take light from behind a wall. (An orange ball is a corner probe, nothing is wrong with it.)
3. Decide if the player will ever stand there. A place behind a fence does no harm.
4. For a place that matters, take the result and add a probe by hand, see below. If there are many, choose a denser setting and calculate again.

If a room has no probes, look into **Notes of the calculation**. The usual reason is a floor without a collider.

## Edit probes by hand

1. Take the result into the draft, or open a group in it: see the section on groups.
2. Press **Edit in Scene** in the step 3 Draft. The button now reads **Editing in Scene**.
3. Work in the Scene view, see the list below.
4. Press the write button. Until then the scene has the old probes.

In the Scene view:

- click a probe: selects it. Shift+click adds to the selection
- drag the arrows: moves it
- Ctrl+click on a surface: a new probe, 15 cm off it
- Delete: removes the selected ones
- P: pins them or lets them go. A pinned probe has a white cube around it
- Esc: clears the selection. Ctrl+Z works as usual

A red ring marks a probe with a problem. The lines on the right say what it is and what to do.

A later **Take Result** keeps the probes you added, moved or pinned. Where you deleted one, the place stays empty.

## Calculate again after a change

If you moved a wall or furniture, press **Calculate** again, take the result and write. Your edits stay.

For one room of the list only: right-click it in the room list and choose **Calculate Only This Room**. Take the result and write. The probes of the other rooms stay in the draft.

If the draft holds probes opened from a group, a new result replaces them where it was calculated. Press **Pin All** before you take it if they should stay.

## Calculate only a part of the level

Select the objects in the **Hierarchy**, open **1 Areas** and press the kind you need:

- **Exclude**: leaves these objects out. For a place without an object press it with nothing selected, then press **Add Box** and pull the new box to its place and size by the handles in the Scene view.
- **Volume**: only what is inside is calculated. It takes the box around the meshes and colliders of the objects you select. When all of them are switched off, or there are none, it takes the box of a switched-off mesh or Box Collider, or of a Reflection Probe. For a place without such an object press it with nothing selected, then press **Add Box**.
- **Street**: this is open ground. **Calculate This Street** then takes it alone.
- **Rooms**: these objects are rooms, whatever their names are.

To put probes on a few selected pieces of ground, no area is needed: in step 2, under Open ground, choose **Selection**. It takes what is selected when you press Calculate. The rooms are calculated with it: for the ground alone untick them in the list and turn off both switches under **Rooms**.

An area named "Rooms from the hierarchy" may appear by itself after the first calculation. It holds the rooms the tab read from your Hierarchy. Switch it off or delete it if you do not want them as rooms: a calculation does not add it again.

## Use or clean the groups of the scene

Unity mixes the probes of all groups that are on. If an old group stays beside the new one, both are baked and both give light.

1. Open **Groups**. Each group has its own colour in the Scene view.
2. Take the tick off a group you no longer need. It stays in the scene, but the bake leaves it out.
3. If "Duplicates" are listed, press **Remove Duplicates**. The first probe of each place stays.
4. To change a group by hand press **Edit** in its row. Its probes go into the draft, in place of what was there: if the draft holds anything, the tab asks first. The write puts them back into the same group.

## Mend the probes after a bake

The draft must hold the probes that were baked. If you wrote it before the bake, it does. If it holds something else, the button is grey and says so. Then open the baked group first: press **Edit** in its row in **Groups**, or select it in the **Hierarchy** and press **Load Group** in step 3.

1. Open **4 After a Bake** and press **Refine the Draft from the Bake**. Dark probes move toward the light or go, unneeded ones go, missing ones are added. Pinned probes stay. It goes on while you are on another tab, but do not close the scene until it is done, or the draft is not changed.
2. Read what it did, then write the draft in step 3, save and bake.
3. If it changed much, refine once more after that bake. "The bake asks for no change of the draft." means you are done.

To look before anything changes, press **Find Dark Probes** or **Find Missing and Unneeded Probes**. The lists on the right take you to each place.

## Find out why an object is lit wrong

1. Press **Inspect a point** in the panel of the Scene view.
2. Click the floor where the object stands. Lines go to the four probes that light it, with the share of each.
3. A red line is a probe behind a wall. Add probes on this side of the wall, close to it.
4. Press Esc to end.

## Controls

### Over the steps

| Control | What it does |
|---|---|
| **Show in Scene** | On at first. Draws the result or the draft in the Scene view. Off: the tab draws nothing there. |
| **Scene Panel** | On at first. The panel in the lower left corner of the Scene view: what the colours mean, what is drawn. Off: the probes stay. It is there only while Show in Scene is on. |
| **Scene Rules** | Opens the part of the project settings that says how your scenes name rooms, what is glass and which layer the player is on. |
| **Open** | On the line "Next:". Opens the step that line is about. |
| **1 Areas** | Step 1, optional: which part of the scene is a street, is rooms, is left out. The tick in its list switches an area on and off. |
| **2 Calculate** | Step 2: finds the probes. Its button **Calculate** starts from any step. In a narrow window the steps are a row of tabs without this button. |
| **3 Draft** | Step 3: your copy of the probes, and the write into the scene. |
| **4 After a Bake** | Step 4: checks the baked probes. |
| **Groups** | Every Light Probe Group of the scene. |

### In several parts

| Control | What it does |
|---|---|
| **Take Result** | On the line "Next:", under the result and in step 3. The calculated probes go into the draft, and step 3 opens. What you added, moved, pinned or deleted stays as you left it. |
| **Show** | Beside a list title: draws these areas or rooms in the Scene view. In a row: moves the Scene view to this probe, place or group. |
| **Select** | Selects the objects of this area, problem or group in the Hierarchy. |
| **Clear** | In step 3: empties the draft and forgets its group. Ctrl+Z brings it back. In step 4: forgets what the check found. |
| **Delete** | Of an area: deletes it at once; the objects stay. Of probes: removes the selected ones from the draft, and their places stay empty. Ctrl+Z brings back both. |
| **Edit** | Of a box: shows or hides its handles in the Scene view, which move and size it. A new box has them at once. Of a group: opens it in the draft, in place of what is there. If the draft holds anything, the tab asks first. |
| **−** | Takes the object or the box out of the area. |
| **Search** | Keeps the rows whose name holds these letters. |
| **Fine-tuning** | Settings you rarely need. "(changed)" in the title: one is not at its default. |
| **Defaults** | Puts the settings of this Fine-tuning back. What stands above it stays as it is: in step 2 the player, the glass, the two Rooms switches and the density of the open ground. |

### 1 Areas

| Control | What it does |
|---|---|
| **Street** | Yellow. The selected objects are open ground. Once there is a street, step 2 calculates only the streets outside, unless you chose another ground there. |
| **Rooms** | Blue. The selected objects are rooms; one that holds named rooms is their group. In step 2 the box of this name says which rooms are calculated. |
| **Exclude** | Red. Left out: the objects are not read, and no probe outside stands in its boxes. It wins over Street. |
| **Volume** | Violet. Only what is inside is calculated. |
| **Restore Areas** | Only after the file with this scene's areas went missing from the project, until you press one of the two buttons: puts them back from the copy on this computer, into the list and into the project. Areas you drew since stay. |
| **Don't Restore** | Goes on without them. The same areas are not offered again. |
| **Name**, **Kind** | Of the area you clicked. In step 4 Kind narrows the dark probes: no light data, black, or darker than their neighbours. |
| **Calculate This Street** | Calculates this street and nothing else. |
| **Add Selected** | Adds the objects selected in the Hierarchy, with everything under them. |
| **Name starts with**, **Tag**, **Layer** | A rule: the area takes every object that fits all the fields you filled in. |
| **Add Box** | A box of 10 × 6 × 10 m where the Scene view looks. |
| **Look for Rooms**, **Look Again** | Shows which rooms Calculate would find. Changes nothing and is never needed. |
| **Take These Rooms** | Turns on Rooms from the hierarchy, so that these rooms are calculated. |
| **Calculate These Rooms** | Calculates only the found rooms that are not in the room list, without the open ground. |
| **Save as Rooms Area** | Keeps the found rooms the list does not have as an area "Found rooms": a box for each, several for an L-shaped one. It replaces an earlier area of that name. If you changed that one by hand, the tab asks first: **Keep Both** leaves it in the list as "Found rooms (edited)". |
| **Frame** | Moves the Scene view to this room. |

### 2 Calculate

| Control | What it does |
|---|---|
| **Lowest player pose** | How low the player can get, Lying (0.5 m) at first. A lower pose also puts probes under tables and into narrow gaps: more probes, a longer calculation. |
| **Radius, m**, **Height, m** | The player's body, for the pose Custom. |
| **Glass blocks light** | On at first: glass counts as a wall for light. Turn it off for clear glass. |
| **Rooms from the hierarchy** | On at first. An object that holds walls and a floor of its own is a room, whatever its name is. In an area the same tick lets the area take these rooms. In step 1 the fold of this name shows them. |
| **Rooms from the geometry** | On at first. Also finds rooms that no object stands for, by their walls and ceilings. Off: a little faster, and such places count as open ground. |
| **Streets (N)** | Of the ground outside only the streets of step 1. |
| **Outside rooms** | Every place outside the rooms where the player can stand. |
| **Selection (N)** | Only the objects selected in the Hierarchy when you press Calculate. It is grey until you select something. If the selection is gone when you press Calculate, the streets are taken, or all the ground, and a warning says so. |
| **Sparse**, **Balanced**, **Dense**, **Maximum** | How close the probes stand outside: no place farther than 18, 12, 8.4 or 6 m from one. Balanced at first. Denser follows small shadows better, but the bake takes longer. |
| **Calculate Rooms Found + Open Ground** | Starts. With rooms ticked in the list it reads "Calculate 12 Rooms + Open Ground", with no rooms to find "Calculate Open Ground". Nothing in the scene changes. |

### 2 Calculate: Fine-tuning

The pictures beside the settings show what each one measures. You can drag their blue handles.

| Control | What it does |
|---|---|
| **Cell size, m** | How finely the air of a room is measured, 0.05 at first. Smaller finds narrower gaps, but half the size takes about eight times as long. |
| **Look around rooms, m** | How far past the walls the scene is read, 1.5 at first, to notice light that leaks through. |
| **Small objects as boxes, m** | Objects up to this size count as a full box, 0.5 at first. 0: every object by its real shape. |
| **Fill every, m** | The largest gap without a probe in the middle of a room, 3 at first. Smaller: more probes in large rooms. 0: none. |
| **Unity lamps** | On at first. A probe in the light of each baked lamp. |
| **Bakery lights** | On at first. The same for the lamps and the sun of Bakery, a lightmapper from the Asset Store. Without Bakery it does nothing. |
| **Min probe distance, m** | Of two probes closer than this that see each other, one goes. 0.35 at first. |
| **Openness off by less** | A probe goes when the others tell how open its place is, to within this. 0.2 at first. Higher: more go. 0: none goes. |

### 2 Calculate: the room list

A ticked room is calculated. The number on the right is its probes; ⚠ counts the places to look at. The eye hides its probes in the Scene view.

| Control | What it does |
|---|---|
| **All shown**, **None** | Ticks every room in the list, or no room. |
| **No probes** | Shows only the rooms that got none. |
| **Problems** | Shows only the rooms with places to look at. |
| **Not calculated** | Shows only the rooms the last calculation left out. |
| **By hand** | Shows only the rooms where you set probes by hand to compare with (**Reference Root** in Scene Rules). Beside the result: the probes that were set by hand; a click hides them. |
| **Ticks the room**, **Selects its probes** | What a click on a room's name does. |
| **Calculate Only This Room** | Right-click menu. Calculates this room alone. When it is grey, the reason stands in brackets behind it. |
| **Select in Hierarchy**, **Select Its Probes** | Right-click menu. Selects the room's object, or its probes. |
| **Hide Its Probes**, **Show Its Probes** | Right-click menu. The same as the eye. |
| **Remove Its N Probes from the Draft** | Right-click menu. The next result of this room brings probes back. |
| **Turn On Rooms from the Geometry** | Stands here when there is no room to calculate at all. |

### 2 Calculate: the result

| Control | What it does |
|---|---|
| **corners**, **props**, **fill**, **light**, **moving** | Hides or shows one kind in the Scene view: where walls turn; around furniture; the space between; where light changes; in the middle of doors and other things that move. Nothing is removed. |
| **All** | Shows every kind again. |
| **Show All** | Stands under a line that says some probes are not drawn. Shows them all. |
| **Save Report** | Writes the whole calculation into a text file, to send with a question. |
| **Links** | Yellow lines between the probes that Unity mixes. |
| **Hand-placed** | Compares the result with probes you set by hand. Off when the scene has none. |
| **Rooms in this open ground (optional)** | Only while Rooms from the geometry is off: looks for rooms in the ground just calculated. |
| **Places to look at** | Places outside the probes, and places with light from behind a wall, by room. |
| **Show ›** | Goes to the next place of this line. |
| **Notes of the calculation** | What was left out, and why. |
| **Selected probe** | The probe you clicked in the Scene view: why it stands there. In the draft also what is wrong with it. |

### 3 Draft

| Control | What it does |
|---|---|
| **Load Group** | Opens the group selected in the Hierarchy; the button then has its name. It replaces the draft, and asks first if the draft holds anything. |
| **Pin All** | Pins every probe: the next result keeps them all and adds only where none stands. |
| **Group** | The group the draft is written to; its probes are replaced. Empty: a new one. |
| **New group's name** | The name of the new object at the root of the scene. |
| **Create a Light Probe Group and Write**, **Write to** | Puts the draft into the scene, as one Undo step. Then save the scene and bake. |
| **Draft in Scene** | The Scene view shows the draft in place of the result. |
| **Edit in Scene**, **Editing in Scene** | On: probes are selected, moved, added and deleted in the Scene view. |
| **Pin / Unpin** | A pinned probe stays at the next result and at a refinement. |
| **Deselect** | Clears the selection. |
| **Measure the Draft's Coverage** | Checks the edited draft like a result. Shown while a calculation of this scene is in memory. |
| **Coverage** | What that found, by room. |

### 4 After a Bake

| Control | What it does |
|---|---|
| **Refine the Draft from the Bake** | Checks the bake and mends the draft in one step, the whole of it or only the room chosen under **Room**. The scene changes when you write the draft. |
| **Find Dark Probes** | Lists probes that are black or far darker than their neighbours. |
| **Find Missing and Unneeded Probes** | Lists the places where the light changes faster than the probes follow, and the probes whose light the others already give. |
| **Dark: times darker** | From how many times darker a probe is called dark, 5 at first. Lower: more are found. |
| **Missing: light off by**, **Missing: farther than, m** | When a probe is reported missing: the light is wrong by this much, 1 at first, which is 100 %, and the two probes stand farther apart than this, 3 m at first. Lower: more are reported. |
| **Unneeded: off by less** | A probe is called unneeded when the light without it is off by less than this. 0.05 at first, which is 5 %. Higher: more are called unneeded. |
| **Room** | Narrows the list and the marks to one room. The one under Missing and unneeded probes also keeps the two buttons below it and the refinement to that room; a line under **Refine the Draft from the Bake** says so. |
| **Mark** | Draws the findings in the Scene view. Dark ones have a ring: magenta no light data, red black, orange darker. |
| **To Draft** | Selects this probe in the draft, to move or delete it. If the draft does not hold it, the tab asks before it loads the group. |
| **Take N Unneeded Out of the Draft** | Removes those that can go at once. Bake before you take out more. |
| **Add N Missing to the Draft** | Adds a pinned probe at each place listed. Grey while the draft is empty or is not the group that was baked. |
| **By value** | Colours each probe by how much light it holds that the others do not. |
| **Most first** | The list Probes by value begins with the most useful probes instead of the least useful. |

### Groups

The tick switches a group on or off. A click on a column title, Group, Probes or State, orders the list by it. In a wide window there is also the column Rooms.

| Control | What it does |
|---|---|
| **Remove Duplicates** | Removes probes that stand closer than 0.15 m to an earlier one, in all groups that are on. It asks first. |
| **Refresh** | Reads the groups again. |
| **Read** | The same, after you cancelled the reading. |

### The panel in the Scene view

It stands at the lower left while **Show in Scene** and **Scene Panel** are on and nothing is being calculated. Links and Problems switch the yellow lines and the small orange and red squares.

| Control | What it does |
|---|---|
| **Dark** | The marks of the dark probes. |
| **Through walls** | On at first. Off: only the probes with nothing in front of them. |
| **Any**, **Within** | How far from you probes are drawn, in metres. 0: at any distance. |
| **Next problem ›** | Goes to the next place to look at. |
| **Inspect a point** | Click the floor: shows the four probes that light this place. |

While **Show Debug UI** is on in the project settings there is also the setting Placement and a Debug fold. They are for the work on Mesh Lab itself.

## What is saved and where

- **Into the scene** go only the written group, the ticks in Groups and Remove Duplicates. Ctrl+Z takes each back. Save the scene, or they are lost.
- **The areas** are saved by themselves in `ProjectSettings/MeshLab/ProbeAreas`, a file for each scene. They belong to the project: commit the file with the scene, and your team works with the same areas. When someone else's areas arrive while the window is open, it reads them again.
- **A copy of the areas** stays on this computer, in `Library/MeshLab/ProbeAreas`. If the project loses their file before you commit it (Discard All Changes, for example), the tab offers to put them back.
- **The draft** is saved by itself in the `Library` folder of the project, for each scene. Your team does not get it, and deleting `Library` deletes it.
- In a scene that was never saved the areas and the draft are only in memory: both are gone when you open another scene or press Play, and when scripts compile. The areas also go when you close the window. Save the scene first.
- **Ctrl+Z** takes back what you did to the draft and the areas, also after you were on another tab. It does not bring back a cleared draft or a deleted area once you closed the scene or the window, pressed Play or scripts compiled.
- **The result** is nowhere until you take it.
- **Save Report** writes into `Library/MeshLab/ProbeReports` and opens the folder.
- **Scene Rules** belong to the project: commit them.
- Models and prefabs are never changed.

## If something is off

- **"The scene has no collider that stops the player: there is no ground to stand on."** Add colliders to the floors, or set the right **Player Layer** in Scene Rules.
- **"The Volume … has no bounds, so the whole scene is outside: …"** Nothing is calculated until this is right. The object in the area has no mesh and no Box Collider, or it is flat, so there is no box to calculate in. In **1 Areas** choose the area and press **Add Box**, or untick it in the list to calculate the whole scene.
- **"Areas of this scene are gone from the project: …"** Their file in `ProjectSettings/MeshLab/ProbeAreas` went missing: it was not committed and you discarded your changes, or this branch does not have it. **Restore Areas** puts them back from the copy on this computer. Then commit the file. If you do not need them, press **Don't Restore**.
- **A room has "no probes".** Its floor has no collider, or the player does not fit into it in the pose you chose. The notes under the result say which.
- **"The ground here is a Unity Terrain, or another kind of collider that is not read yet."** Lay a simple mesh or a box with a collider over the ground, or place these probes by hand.
- **"The rooms are too large to read at once: …"** Tick fewer rooms, or raise **Cell size, m** in Fine-tuning.
- **"Finding rooms: waits for the other job to end"** Another tab is still at work. The calculation, or the look for rooms, goes on by itself after it. **Cancel** in the strip ends the wait.
- **Take Result is grey.** Point at it. Most often: "The scene changed after this calculation: calculate again first."
- **"Cancelled: the result from before stands."** What you see is the result of the run before.
- **The Scene view shows no probes.** Look for the line with **Show All** under the result. Then check that **Show in Scene** and Unity's own Gizmos button are on. If only the panel is missing, turn on **Scene Panel**.
- **"There is another probe group here. It stays and is blended with the new one."** Untick it in **Groups** if you no longer need it.
- **The probes are written, but objects look as before.** Bake: a new probe holds no light. If you did, look in Groups whether an old group is still on, and in the object's Mesh Renderer whether Light Probes is Blend Probes.
- **The buttons of step 4 are grey.** "The open scenes have no baked light probes: bake the lighting first." or "Probes were written to a group after the last bake: bake again first." Both mean: bake.
- **"The draft is empty: open the baked group in it first …"** or **"The draft is not the group that was baked: …"** Step 4 mends only the probes that were baked. Press **Edit** in the row of that group in **Groups**.
- **"The draft was put away before it was refined, so nothing was changed: …"** You closed the scene, or saved it over another one, while the work was going on. Refine again.
- **"Only this room is refined: …"** A room is chosen under **Room**, over the list of missing probes. Choose Every room there to refine the whole draft.
- **"The groups that are on hold … probes, the bake …"** You switched or changed a group since the bake. Bake again before you judge.
- **"Writing replaces the … probes of …"** The group has probes the draft does not. Load the group first, or empty **Group** to write a new one.
- **There are too many probes.** Choose Sparse, raise **Fill every, m** and **Openness off by less** in Fine-tuning, and calculate again.
- **"Draft not saved: … is in use"** Another program holds the file. Leave the window open: the tab tries again by itself.

## Good to know

- If several scenes are open, the tab takes the active one. The bake and step 4 are of all open ones.
- With a NavMesh, the map of where characters can walk, the ground outside is read more exactly. Without one the tab makes its own from the colliders and drops it again.
- A mesh collider set to Convex counts as its box. Triggers stop nobody.
- Moving a wall, a collider or a light makes the result out of date, and so does adding or deleting an object. Then it cannot be taken any more. Take it into the draft before you go on with the level.
- **Probe at Centre** in Scene Rules gives doors and breakable panes a probe of their own.
