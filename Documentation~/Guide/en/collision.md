<!-- page tab=collision_mesh order=50 -->
# Collision: give a model a simple shape for physics

Takes a model and makes simple meshes of it, which physics uses in place of the drawn ones. They are written into the model's FBX, and one more button turns them into colliders.

> Nothing collides after **Generate** alone. It takes three buttons: **Generate** makes the collision meshes in memory, **Overwrite FBX** puts them into the file, **Make Colliders** gives the object in the scene the colliders that use them.

If you have never used the tab, take the lesson [Make collision for a prop](lessons/collision.md).

## When to use it

- The player walks through a model, or the model collides by its drawn mesh of many thousands of triangles.
- An object will fall, roll or be pushed. It has a Rigidbody then, and needs convex colliders: shapes without dents.
- A collision mesh somebody made by hand is wrong, or some parts of a model should have none.

Another way is better when:

- One box or one ball is enough: add a Box Collider or a Sphere Collider in the Inspector.
- You have many models at once: [Prepare](prepare.md) makes collision for each of them, with its step Collision.
- The FBX already has collision meshes and only the colliders are missing: press **Make Colliders** in the box Already in the Model, at the bottom of this tab.

## What you need first

- A model in the scene that comes from an FBX file. For any other mesh you can make collision and look at it, but not save it: a line over **Generate** says so before you begin.
- It needs no LODGroup, the Unity component that holds the levels of detail. Without one the tab says "'Crate' has no LODGroup": press **Make Collision for** (the button ends in the model's name), and all visible meshes of the model are taken as one level. If they are named _LOD0, _LOD1 and so on, the tab offers to add a LODGroup instead, so that the collision is made of one level and not of all at once.
- The package FBX Exporter, for the save. While it is missing, the foot of the column asks you to install it.

Select the model itself, not the folder object over several models. For a folder object the tab says "'Street' is more than one model" and waits until you click one of them.

## The short way

1. Click the model in the **Hierarchy** or in the Scene view.
2. Press **Model** in the first row of tabs, then **Collision** in the second.
3. Under **What Is It?** press what the object is. The next part helps you choose.
4. Look at the coloured lines over the model, in the window's 3D view or in the Scene view. They are the edges of the collision. They are made again a moment after each change.
5. Press **Generate**. Now the meshes are made. Their lines stay on the model; **Collision Only** over the 3D view shows them alone.
6. Press **Overwrite FBX** at the foot of the column, then **Save All** in the window that opens.
7. Press **Make Colliders**, which now stands under Result. The object in the scene gets its colliders.
8. Save the scene with Ctrl+S: the colliders are in the scene, not in the file.

## Choose the kind of object

Ask first whether it moves. Unity lets an object with a Rigidbody collide only by convex shapes, and the two kinds that begin with Dynamic make nothing else.

- It moves and is one lump (a crate, a barrel, debris): **Dynamic Simple**.
- It moves and is several lumps (a chair, a cart, a ladder): **Dynamic Prop**.
- It stands still and the player walks on it or along it (a floor, stairs, a wall, a door frame): **Architecture**.
- It stands still and is anything else (furniture, a barrier, a machine): **Static Prop**.
- It stands still and has no clean pieces (rubble, a rock, a ruin): **Rubble**.
- It is ground or a building's shell, one surface for the whole mesh: **Ground / Shell**.
- You are not sure, or the model has a collision mesh you want to keep: leave **Automatic**. When the object moves, set **The Object** to Moves.

How to see that the choice is right:

- The lines keep close to the surface. No line crosses an opening the player should pass or reach through.
- The line under **Live Preview** tells the cost, for example "Preview: collision for 5 parts, 1,240 triangles". For a prop a few hundred triangles are usual.
- Everything the player should touch has lines on it. Small parts and pieces are skipped on purpose. If one is missing, lower **Skip Parts (% of model)** or **Skip Pieces (% of part)** under the tree.

A line's colour tells how the collider was made: light blue is Proxy, pink Wrap, light grey LOD, orange Compound, green Hull, yellow Primitive. These methods are explained below.

## Make colliders of the meshes

After the save the FBX holds the collision meshes, but no component uses them yet. You may also see them drawn over the model. **Make Colliders** puts both right:

- Every collision mesh gets a Mesh Collider, a convex one for a convex shape. A convex shape close to a box, a ball or a capsule gets that simple collider in its place.
- The largest one goes on the model's root. If the root has a working collider already, that one stays and nothing goes on the root. A Mesh Collider there that has lost its mesh is removed.
- The collision meshes are no longer drawn.

You know it worked by the line "All 3 collision meshes have their colliders, 14:32". If some are missing, the Console says why.

Only the object you selected changes, not its file and not a prefab. Save the scene with Ctrl+S. Other copies of the model in the scenes get no colliders from it: select each one and press the button there.

**Open Prepare…** beside it is another way, for a model whose materials, import settings or name need setting up too. In [Prepare](prepare.md) press **Preview**, then **Apply**. Apply does every ticked step, so untick those you do not want. A model that no recipe of your project is for needs a recipe there first.

What an object that moves needs besides, a Rigidbody, you add yourself in the Inspector.

## Change one part

The tree **Parts** lists the objects of the model that have a mesh. A row does as the row above it until you change it, so a change on a group reaches everything below. A changed row is bold.

1. Click the part in the Scene view, or its row. Its collider keeps its colour, the others fade.
2. Choose a **Method** in the box under the tree.
3. Watch the lines, and the words after the name in the row: "Proxy: 312 tris".
4. Press **Generate** and save again.

Ctrl+Z takes a change back. **Reset to As Above** drops everything the row sets.

The methods:

- **Auto**: decides by what the part is. A collision mesh made by hand is kept, a small part gets none, a part that one convex shape follows gets that shape. Any other becomes a Proxy, or a Compound on a model that moves.
- **Proxy**: one mesh of the part's own pieces, each a box, a convex shape or a simplified surface. Only for what stands still.
- **Wrap**: a closed skin round the part, for a mesh with no clean pieces. Only for what stands still.
- **Compound**: a few convex shapes, each round whole pieces of the part. For what moves.
- **Hull**: one convex shape, as if the part were wrapped in stretched film; a box where a box fits. The hollow under a table is closed.
- **Primitive**: one box, capsule or sphere round the part.
- **LOD**: one of the part's own LOD meshes, unchanged. Only for what stands still.
- **Keep Existing**: nothing is made, the collision mesh already in the model stays.
- **None**: no collider. One the FBX already has for this part leaves it with the save.
- **Join**: the part goes into the collider of the row above. Good for a handle or a hinge that needs none of its own.

## Change one piece of a mesh

A piece is what touches the rest of the mesh nowhere: a chair's seat, each leg, each bolt.

1. Pick the mesh's row and press **Find Pieces**. "The mesh is one piece." means that there is nothing to take apart.
2. The pieces now stand under the row as Piece 1, Piece 2 and so on. The picked one has a box round it in the canvas and in the Scene view.
3. Give a piece its own **Method**: None leaves it out of the collision, Hull makes it one shape.
4. Press **Generate** and save.

To treat all pieces that way, set **Pieces** on the mesh's row to Each on Its Own.

## Make one surface with a set number of triangles

For ground, a terrain piece or a building's shell, where parts do not matter. Only for what stands still.

1. Press **Ground / Shell** and set **Triangles per Mesh**.
2. Read the line under it. It counts before you generate: "256 triangles in 1 mesh (from 8,400), at most 2 cm off".
3. Press **Generate** to see the surface. This way has no live preview.
4. Raise the number if steps or edges are gone, then generate again.

## Cut a hollow or bent mesh that moves

For one connected mesh that no single shape follows, such as an arch or a hook. **Dynamic Prop** never cuts a piece, so it would close the hollow. Where the object is made of separate pieces, **Dynamic Prop** follows it better.

1. Open **How to Make It** and press **Cut into Convex Pieces**.
2. Leave **Structural** pressed. For a prop that moves 4 to 8 **Max Hulls** are usual.
3. Press **Generate**. It can take minutes; you can go on working meanwhile.
4. Look for the words "An opening of 45 cm is closed" in the result. If the opening matters, raise **Max Hulls**.

## Keep, replace or remove collision the model has

A line over **Generate** says what the save will do with a collision mesh made by hand.

- "The model has 'Wall_COL'. Saving replaces it." Press **Keep It** if it should stay. When it is replaced, a collider that used it loses its mesh: press **Make Colliders** after the save.
- "The model has 'Wall_COL'. Saving takes it out of the FBX; nothing is made in its place (method None)." Its parts have the method None. **Keep It** keeps it here too.
- "The model has 'Wall_COL'. It stays in the file." **Automatic** keeps it. To make a new one in its place, press another kind of object or give the part a method.
- To take away the collision of one part, set its **Method** to None, press **Generate** and save.
- To take away all of it, press **Remove from FBX…**. Undo does not bring it back.
- "The collision of 3 meshes is still kept beside the FBX (_uv2data.asset), though the FBX has none." This note stands in the box Already in the Model. **Remove from FBX…** drops that collision and does not change the FBX.

What Mesh Lab made itself needs no care: the next save puts the new collision in place of the old.

## Controls

### With no model shown

| Control | What it does |
|---|---|
| **Make Collision for** | For a model without a LODGroup: takes every visible mesh under the object as one level. Changes nothing in the scene. |
| **Add LODGroup to** | In its place when the meshes are named as LODs. Adds a LODGroup to the selected object in the scene. Meshes named _LOD0, _LOD1 become its levels, else everything is one level. Undo takes it off again. |

### What Is It?

| Control | What it does |
|---|---|
| **What Is It?** | The kind of object. The pressed button is what the settings are now; none is pressed when you set your own below. A kind sets the whole model. Rows of the tree that you changed keep their settings. |
| **Automatic** | What the tab starts with: each part by what it is. A small one gets no collider, a convex one a single shape, any other a mesh of its own pieces. The only kind that keeps a collision mesh the model already has. |
| **Static Prop** | For furniture, a barrier, a machine. Each part becomes one mesh of its own pieces, at most about 2% of its size off (4 cm on 2 m). Pieces under 4% of the part's size are skipped. |
| **Architecture** | For floors, stairs, walls, door frames. As Static Prop, but within 1% (2 cm on 2 m), and only pieces under 1% are skipped: a step, a sill and a handrail stay. About 1.6 times the triangles of Static Prop. |
| **Rubble** | For rubble, rocks, ruins, pieces that pass through each other. A closed skin is wrapped round each part, and narrow gaps are closed. Slower than the others. |
| **Ground / Shell** | For ground, a terrain piece or a building's shell. Each mesh becomes one simplified surface of about 256 triangles. Sets How to Make It to One Surface, which has no settings per part. Kept with the model, as the other kinds are. |
| **Dynamic Prop** | For a chair, a cart, a ladder that moves. At most 8 convex shapes for each part, made of whole pieces. |
| **Dynamic Simple** | For a crate, a barrel, debris, or many objects that move at once. One convex shape for each part, a box where a box fits. The cheapest, and it closes what is hollow or bent. |
| **The Object** | Stands Still (default): it has no Rigidbody, and a part may collide by a mesh of any form. Moves: it has a Rigidbody, so only convex shapes can be used. The kinds above set it for you. |
| **Made From** | The LOD level the collision is made of, with its triangles. LOD0 follows the model closest; a lighter level is quicker and often enough. Shown when the model has several levels, off while something runs or is saved. It is the same choice as Source LOD in UV2 Transfer. What you set on single parts belongs to the level it was set on. |

### How to Make It

| Control | What it does |
|---|---|
| **How to Make It** | The way the collision is made. The closed title names the one in use. The kinds of object set it for you. |
| **Per Part** | Every part gets its own collision by its own method. The one to start with. |
| **One Surface** | Each mesh becomes one simplified surface with about as many triangles as you ask for. Only for what stands still. |
| **Cut into Convex Pieces** | Each mesh is cut into convex shapes. For an object that moves and is one connected, bent or hollow mesh. Slow. |

### Parts

| Control | What it does |
|---|---|
| **Parts** | The objects of the model that have a mesh, the model itself first. After a name: its method and what that came to. A bold name has settings of its own. The eye hides an object in the Scene view. A long tree has a search field over it. |
| **Fine-tuning** | Settings that rarely change. "(changed)" after the title means that a value is not the default, or not the one your kind of object sets. Several parts of the tab have such a fold. |
| **Defaults** | Puts the settings of this Fine-tuning back to their defaults. For the whole model these are the values of the kind of object you chose. |
| **Model Max Triangles** | The most triangles of all colliders together; 0 (default) is no limit. Over it the parts made as a Proxy are made looser, up to 1.75 times their tolerance. Other methods count as they are. If the model cannot meet the limit, the result says so. |

Once you have clicked a row, the arrow keys, Page Up, Page Down, Home and End work as in the Hierarchy, and F shows the object in the Scene view. A click on the eye hides the object with all below it. With Alt it hides the object alone.

### The picked row

The box under the tree is titled by the row you picked. It shows only the settings its method uses.

| Control | What it does |
|---|---|
| **Model** | The settings of the whole model. Every part takes them unless it has its own. |
| **Method** | How the collider of this row is made; the methods are listed above. As Above takes the method of the row above and names it in brackets. A piece says With Its Mesh instead, or As Its Mesh where the mesh's row makes each piece on its own. A piece has no Compound, LOD or Keep Existing. |
| **Tolerance (%)** | How far the collider may stand from the part, in percent of the part's size (default 2: 4 cm on 2 m). It decides the triangles: lower follows the part closer and costs more. |
| **Skip Parts (% of model)** | With Auto: a part smaller than this share of the model gets no collider (default 4). Small pieces inside each part are skipped by the same number. Raise it to lose bolts and wires, 0 keeps everything. |
| **Skip Pieces (% of part)** | With Proxy, Wrap and Compound: pieces smaller than this share of the part are left out (default 4). Raise it for fewer triangles, 0 keeps everything. |
| **Max Shapes** | With Compound: the most convex shapes of the part (default 8). More follow it closer and cost physics more. For a prop that moves 4 to 8 are usual. 1 is one shape round everything. |
| **Wrap Cells** | With Wrap: how fine the skin is, in cells along the part's longest side (default 64). A gap narrower than a cell is closed, a piece thinner than one grows thicker or is lost. 128 takes several times longer. |
| **Shape** | With Primitive: Box, Capsule or Sphere. Closest (default) takes the one that stands nearest to the part. |
| **LOD** | With the method LOD: which of the part's levels is its collider, with all its triangles. A higher number is a lighter mesh. |
| **Corners per Hull** | The most corners of a convex shape (default 16). More follow a round part closer, with more triangles. In Convex Pieces the same setting goes up to 128. |
| **Max Triangles** | With Proxy: the most triangles of this part's collider; 0 (default) is no limit. Over it the collider may stand up to 2.25 times the tolerance off, and the result says how far. |
| **Pieces** | Together (default): the mesh is one part. Each on Its Own: every piece is a part, made by this row's method. |
| **Find Pieces** | Finds the pieces of this mesh and lists them under its row. Changes nothing. |
| **Show Pieces** | Lists the pieces under the row again. The number is how many there are. |
| **Hide Pieces** | Folds the pieces away. What you set on them stays. |
| **Reset to Automatic** | On the model's row: the whole model is made by Auto again. Changed rows below stay changed. |
| **Reset to As Above** | Drops everything this row sets: it does as the row above again. |
| **Reset to Its Mesh's** | On a piece: drops everything it sets, and it goes with its mesh again. |

### The settings of One Surface

| Control | What it does |
|---|---|
| **Triangles per Mesh** | About how many triangles each mesh gets, 16 to 4096 (default 256). Fewer is cheaper for physics, more follows the model closer. |
| **Max Error (%)** | How far the surface may stand from the model, in percent of its size (default 1: 2 cm on 2 m). When the shape needs it, a mesh gets more triangles than you asked for to stay within this. |
| **Shape Edge Angle** | Edges that turn by more than this many degrees are kept: a corner, a step (default 20). Lower keeps softer bends too, with more triangles. |
| **Open Meshes** | What to do with a mesh that has holes, such as a wall without a back. Close Holes (default) puts a flat cap on each. Rebuild Solid also rebuilds what caps cannot close; slower, small detail is lost. Leave Open uses the mesh as it is. Convex Pieces has the same setting. |

### Convex Pieces

The settings of Cut into Convex Pieces. The first three buttons set all the others but Keep Openings Wider Than; Fine-tuning rarely needs a change. The defaults are those of Structural.

| Control | What it does |
|---|---|
| **Convex Pieces** | Each mesh as a few convex shapes (hulls), cut where one is not enough. |
| **Detailed** | The whole mesh in one go, up to 16 hulls of up to 64 corners. Follows the shape closest and costs physics the most. |
| **Coarse Pieces** | Pieces near each other are taken together and small gaps are closed: up to 8 hulls of up to 16 corners. For a bench, a rack, a cart. |
| **Structural** | As Coarse Pieces, but a group that a box or a flat outline follows becomes that simple shape. The cheapest, and the one to start with. |
| **Max Hulls** | The most convex shapes for each mesh, 1 to 64 (default 8). More follow the shape closer and cost physics more. |
| **Cutting Method** | By Planes (default) keeps openings and follows the mesh closer. By Voxels takes any mesh, but may close small openings. |
| **Keep Openings Wider Than** | In metres (default 0.2). A doorway or a window wider than this stays open. With too few Max Hulls it may still be closed, and the result says so. 0 lets any opening be closed. |
| **Prefer Simple Shapes** | Takes a box or a flat outline where one follows a group of pieces, instead of cutting the group. Cheaper. On by default. |
| **Group Nearby Pieces** | Takes pieces that lie near each other and point the same way together. Off: the whole mesh is cut in one go. On by default. |
| **Prepare Pieces** | Simplifies each piece before it is cut. Quicker and cleaner on dense meshes; an open surface may be closed. On by default. |
| **Shape Fit (%)** | How far a box or an outline may stand from its group (default 7.5). Higher: more groups become a simple shape and follow the model less. |
| **Outline Thickness (%)** | How thick a group may be, against its shorter side, to be taken as a flat outline such as a board or a bracket (default 25). |
| **Group Gap (%)** | Pieces nearer to each other than this go into one group (default 2). 0 keeps every piece apart. |
| **Group Angle** | How differently two pieces may lie, in degrees, and still go into one group (default 50). Higher: groups reach round corners. |
| **Box Fill (%)** | A piece that fills at least this much of its box is replaced by the box (default 90). Lower: more boxes, less exact. |
| **Piece Fit (%)** | How far a prepared piece may stand from the model (default 2). Higher: simpler pieces. |
| **Piece Voxels** | The detail a piece is rebuilt with, in small cubes across it (default 32). More is closer to the model and slower. |
| **Piece Triangles** | Triangles a piece is simplified to before it is cut (default 64). It is not the triangle count of the collider. |
| **Concavity** | With By Planes: how deep a hollow one hull may close (default 0.05). Lower: more hulls that follow the shape closer. |
| **Volume Error (%)** | With By Voxels: how much a hull's volume may differ from what it covers (default 85, for Detailed 1). Higher: fewer hulls, more detail closed. |
| **Voxels** | How many small cubes the mesh is filled with (default 100,000). More is more exact and slower. |
| **Inside Is** | How the inside is told from the outside. Flood Fill (default) for closed meshes, Surface Only for a hollow shell, Raycast Fill for meshes with holes. |
| **Cuts in a Row** | How many times a piece may be cut again, 1 to 10 (default 10, the most there is). Fewer is quicker and takes less memory, but the shapes are coarser. |
| **Smallest Cut (voxels)** | A piece narrower than this is not cut again (default 2). Lower: more detail. |
| **Shrink to the Surface** | Moves the hulls' corners back onto the model's surface. On by default; turn it off only if hulls come out spiky. |
| **Search for the Best Cut** | Tries more places for each cut. Slower, sometimes a better fit. Off by default. |

### Generate

| Control | What it does |
|---|---|
| **Live Preview** | Makes the parts in the background after each change and draws them on the model. It is only shown, not kept. Turn it off for a model that takes long. Only with Per Part. |
| **Keep It** | A collision mesh made by hand stays in the file, and nothing new is made for its parts. |
| **Keep Them** | The same for several of them. |
| **Replace It** | With One Surface and Cut into Convex Pieces: takes Keep It back, and the save puts the new collision in place of the old. |
| **Generate** | Makes the collision meshes and keeps them for the save. Changes neither the scene nor the FBX. Progress and Cancel stand at the bottom of the window; a cancel keeps the last result. |

### Result

| Control | What it does |
|---|---|
| **Result** | What Generate made, a line for each part: its kind, its triangles before and after, and under it how far it stands from the model ("Fit: at most 2.1 cm (1.4% of the size), 4 mm on average"). Go by the average and by the lines on the model: the largest distance can lie inside the model, where nothing touches the collider. |
| **Shape analysis** | After Cut into Convex Pieces: which groups became boxes or outlines and how closely they fit. |
| **Copy Report** | Copies the lines of the result as text, for a message or a task. |
| **Clear Result** | Drops the meshes Generate made. The scene and the FBX are not touched. |
| **Make Colliders** | Gives every collision mesh under this object in the scene its collider and stops these meshes from being drawn. Changes neither the FBX nor a prefab; Undo takes it back. Stands here after the save. When the model already has collision meshes without colliders, it stands in Already in the Model. Off while a result is not saved: save it or clear it first. |
| **Open Prepare…** | Selects the model and opens the tab Prepare, where colliders are one step of several. Its Apply does every ticked step. Not there when Prepare is turned off in Project Settings. |

### Already in the Model

Shown when the model has collision meshes, and when collision is still kept beside its FBX.

| Control | What it does |
|---|---|
| **Already in the Model** | The collision meshes the model has now, made here or by hand, and whether each has a collider. |
| **Objects** | The list of them, each with its triangles and its collider. |
| **Remove from Scene** | Deletes the collision objects under this model in the scene, also those made by hand. The FBX keeps them. Undo brings them back. |
| **Remove from FBX…** | Takes every collision mesh out of the model's file, also those made by hand, and drops the collision kept beside it in `_uv2data`. It asks first. Undo does not bring them back. The settings they were made by stay. A Mesh Collider that uses one of them is left without a mesh. |

### Over the 3D view

| Control | What it does |
|---|---|
| **Model + Collision** | Shows the model with the edges of its collision: whether the collision follows it. The canvas starts with this. |
| **Collision Only** | Shows the collision meshes alone, as surfaces: what the game will collide with. Off until there is a result, and while the live preview is on the model. |

## What is saved and where

- **Generate** keeps the meshes in memory only. They are lost when Unity closes, when scripts are compiled, or when you go to another model. The window asks before it goes to another model, and Unity asks before the window closes.
- **Overwrite FBX** writes them into the model's file, as objects with _COL in their names. The rest of the file stays as it is. Undo does not bring the old file back.
- **Export New FBX** asks where to save and writes a new file; for Crate.fbx it suggests the name Crate_collision.fbx. The old one stays as it is. The new collision is then in the new model only: put it into the scene to go on.
- **Make Colliders** changes only the object in the scene. Save the scene to keep the colliders.
- The kind, **Ground / Shell** and its settings too, the methods and the settings of the parts are kept for each model by themselves, on this computer. With Sidecar UV2 Mode on in Project Settings, or when the model already has a `_uv2data` file, a save puts them there too, and your team gets them with the model. Once you have chosen something, a line under **What Is It?** says which of the two it is.
- Cut into Convex Pieces is the exception. Its settings stay on this computer and are the same for every model of the project, and so is the choice of it in **How to Make It**: the next model starts that way too, until you press its own kind. The line under **What Is It?** says so.
- Ctrl+Z goes back through kinds, methods and settings while the window is open, and through Make Colliders and Remove from Scene. It does not undo a written file.

When the model is exported again from Blender, Maya or 3ds Max, the new file has no collision made here. Your settings are still there: select the model, press **Generate** and save.

## If something is off

- **The object still has no collision in the game.** The meshes are in the file, the components are missing. Press **Make Colliders**. Each copy of the model in the scene needs its own.
- **A Rigidbody falls through the floor or Unity complains about its Mesh Collider.** The collision was made for an object that stands still. Press **Dynamic Prop** or **Dynamic Simple**, generate and save. Then press **Make Colliders**: it removes a Mesh Collider on the model's root that lost its mesh in the save. A Mesh Collider there that still has a mesh, for example the drawn one, stays, so delete it in the Inspector before you press the button.
- **"A mesh collider that is not convex does not collide on a body that moves…"** The Object is set to Moves, and the row's method is Proxy, Wrap or LOD. Choose Compound, Hull or Primitive, for a piece Hull or Primitive.
- **You bump into the air under a table or in a doorway.** One convex shape closes what is hollow. For an object that stands still take **Static Prop**, for one that moves see "Cut a hollow or bent mesh that moves" above.
- **"Auto gives it no collider: it is 3% of the model's size, and parts under 4% are skipped."** Lower **Skip Parts (% of model)**, or name a method for the part.
- **Grey shapes cover the model in the scene after the save.** They are the collision meshes. **Make Colliders** stops them from being drawn.
- **"1 mesh under Rock_COL is not named as collision, so it gets no collider…"** Make Colliders goes by the names of the objects. In Blender, Maya or 3ds Max give the object with this mesh a name that ends in _COL, and export the model again.
- **"No colliders were made. The Console says why".** The Console names the collision mesh and the reason. Most often the model's root already has a Mesh Collider with another mesh of the same name, for example from an older file. It counts as the collider of this mesh, so none is made. Delete that Mesh Collider in the Inspector and press **Make Colliders** again.
- **The save buttons are off.** The line under them says why: "Nothing to save yet: press Generate", or "The settings changed: press Generate first".
- **"Changed since Generate. Press Generate to keep this version for the save."** What you see is newer than what would be saved.
- **"'X' comes from no FBX file: its collision can be made and looked at here, but not saved."** The mesh was made in Unity or came from a file of another kind. The save buttons are off for it. Export it as FBX first.
- **"Not saved: the mesh 'X' was not found at its place in Crate.fbx. Was the object renamed or moved under another one?"** Give the object in the scene its old name and place, or put the model into the scene anew.
- **"The file has the collision meshes now, but this object in the scene has none of them under it."** The object is not linked to its FBX any more, so it did not get them. Drag the FBX into the scene, select that object and make the colliders there.
- **"1 mesh needs more than 256 triangles to stay within Max Error…"** Raise **Max Error (%)** to come down to the number, or accept more triangles.
- **"Wrap needs the Remesh library, which is turned off in Project Settings ▸ Mesh Lab".** Turn it on there. **Settings** at the top of the window opens the page.
- **The collider stands beside the model.** A collision mesh with an offset of its own was put on the root by hand. Delete that Mesh Collider in the Inspector and press **Make Colliders**: it leaves the collider of such a mesh on the mesh's own object, where it fits.

## Good to know

- Leave the long names such as Wall_Instance3FA95C0D11E2B746_COL as they are. By them Mesh Lab knows its own collision and replaces it at the next save.
- Compound and Hull take whole pieces. A table whose top and legs are one connected mesh becomes a solid block; only Cut into Convex Pieces cuts it.
- Meshes unticked in [UV2 Transfer](uv2-transfer.md) are left out here too.
- After the mesh of a part was edited, look at its pieces again: their numbers can change.
