<!-- page order=4 -->
# When something does not work

The faults that can meet you in any tab, and what to do. What belongs to one tab stands on its page, in the part "If something is off".

Look at these three places first. Most answers are there:

1. **The line under the button.** A button that is off says why, there or in its tooltip (hold the pointer over it).
2. **The strip at the bottom of the window.** While work runs there, the buttons that would start another wait.
3. **The Console.** The lines of Mesh Lab begin with `[MeshLab]`.

## The window shows no model, or not mine

- **Nothing is shown.** Click the model in the **Hierarchy**. A file in the **Project** window is not enough for most tabs: drag it into a scene first.
- **The old model stays.** A tab holds work on it that is not saved. The line under the tabs says what: press **Go Back** and save it, or **Work on** to drop it. While work on the old model is still running, the window waits for its end.
- **Only a part of the model is shown.** You clicked the part. Click the root: the object all parts stand under.
- **"… has no LODGroup", "No LODGroup".** The model has no LOD levels. That is no fault, but some tabs need the component. The button under the message adds it, or lets the tab take the meshes as they are.
- **"… has only skinned meshes", or a model with bones is not taken.** Most tabs work on meshes that do not bend. [Cleanup](cleanup.md) leaves such meshes out of its checks of materials, mesh data and import settings. If the levels hold no other meshes, these checks say "nothing read: skinned meshes". The FBX of a character can still be checked: select the file and choose **Tools > Mesh Lab > Validate Models**.

## A tab is not there

- Look in the other groups of the first row: **Model**, **Surface**, **Level**. **Start** lists every job with its tab.
- The project has it turned off: press **Settings** and look at **Tabs Shown**. "Not shown:" with a reason under a ticked tab means that a library it needs is off.
- The tab Diagnostics is for the work on Mesh Lab itself. It shows with **Show Debug UI** on.

## The save buttons are off, or a save writes nothing

- "This model has no FBX file": its meshes were made in Unity or come from another kind of file. Mesh Lab saves into FBX files only.
- "To save into FBX files, install the package FBX Exporter": open the Package Manager, add the package `com.unity.formats.fbx`.
- "There is no result to save yet.": the tab has a button that makes the result. Press it first.
- The Console says "Nothing to save": what the file would get is in it already. Or the result is in another tab: save it from there.
- The file is locked: version control or another program holds it. Check it out, close the program, save again.
- There are no save buttons at the bottom: Remesh & Bake, Prepare, Texture Packer and the tabs of **Level** save with buttons of their own, beside the result.

## It was saved, and I do not see it

- **Colliders, the distances of the levels, and which object is in which level** stand on the object in the scene or in the prefab, not in the FBX. Save the scene (Ctrl+S).
- **Other copies did not change.** You changed the copy in the scene. Look for the setting that says where a change goes (Instance or the prefab) and choose the prefab. See "Where a change goes" on the page [The window](window.md).
- **Every copy changed, and you wanted one.** The same setting stood on the prefab. Undo does not bring a prefab back: change it by hand, or take the file from version control.
- **The baked light looks wrong.** The lightmap was made for the old UVs. Bake the light again.
- **The colours or the shading are not seen.** The material does not read them. Choose Vertex colors in **Shading** over the 3D view: it shows what the mesh holds.

## The Scene view looks strange

- **Grey, coloured or in squares.** A preview is on. Set **Scene preview** under the canvas to No preview. In [Baking](baking.md) press **Hide**.
- **One LOD level at any distance.** The window holds the level you looked at. Press **Auto** over the canvas.
- **Grey shapes over the model.** Collision meshes are drawn. **Make Colliders** in [Collision](collision.md) stops that.
- **Dots, boxes or lines over the level.** [Light Probes](light-probes.md) or [Visibility](visibility.md) draws its result: turn it off in that tab.

Close the Mesh Lab window, and all its previews go from the scene.

## My work is gone

What a tab makes is in memory until it is saved. It is lost:

- when Unity closes, enters Play mode or compiles a script
- after Ctrl+Z, when the step taken back changed the model. The window then says "Undo read the model again: work that was not saved is gone"

Some work is kept longer: the edits of [reStruct](restruct.md) until Unity closes, the layers of [Baking](baking.md), and in a scene that was saved once the areas and the draft of [Light Probes](light-probes.md) and the last result of [Visibility](visibility.md).

Save after each tab. Selecting another object loses nothing: the window keeps the model until you decide. When you close the window with work that is not saved, Unity asks: Save keeps it open at the tab with that work, Discard drops the work.

A file that was written is not brought back by Ctrl+Z:

- take the old one from version control
- **Get Version from main** at the bottom of the window (only in a git project) puts the FBX from the branch main beside the present one, to compare
- [reStruct](restruct.md) keeps copies of the files it changed: **Show Backup**

## It takes long, or Unity does not answer

- Long work runs beside Unity: you can go on. **Cancel** in the strip at the bottom stops it. No file is left half written.
- One job runs at a time. "Wait for … to finish" on a button names the one that runs.
- Unity itself does not answer: on Windows, with the Unity window in front, hold Escape for a few seconds. That does the same as **Cancel**. If Unity has not come back after some minutes, close it, and tell us what you did (see below).

## "Mesh Lab's library for this system is missing …"

Some work is done by libraries that come with the package, in its folder `Plugins`. The message comes when one of them is not there or belongs to another version of the package. [Collision](collision.md) says it as "Collision native plugin unavailable".

- Update Mesh Lab in the Package Manager, then restart Unity: a library that is loaded cannot be replaced.
- Still the same: remove the package in the Package Manager and add it again.
- On macOS the fast ray library is not there. Visibility, Light Probes and shading are then calculated the slower way, with the same result.

## A mesh cannot be read

"could not be read", "Turn on Read/Write": select the FBX in the **Project** window, tick Read/Write on the tab Model of the Inspector, press Apply. Turn it off again when the work is saved: it costs memory in the game.

## Tell us about a fault

1. Set **Log** at the top right of the window to Verbose.
2. Do it again.
3. Open [the list of issues](https://github.com/SashaRX/UnityMeshLab/issues) and write what you did, what you expected and what came.
4. Add the lines of the Console that begin with `[MeshLab]`, the version of Mesh Lab (Package Manager) and the version of Unity.
5. Set **Log** back to Info.

The list is public: do not attach a model or a name that must not be seen.
