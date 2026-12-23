<!-- lesson tab=prepare order=70 minutes=6 -->
# Check a model and see what it needs

You take one FBX of your project, find the rules it goes by, and read a list of what is wrong with it and what Prepare would do. No model is changed: nothing is written into a file until you press **Apply**, and this lesson does not press it.

## Open the tab
<!-- step tab=prepare done=tab stay=yes -->

Open **Model > Prepare**, the last tab of the group.

This tab has no view of the model. The left side says what will be done, the right side shows what was found.

## Select a model in Project
<!-- step tab=prepare target="Selected > FBX" done=visible stay=yes -->

Click an FBX file in the **Project** window. An ordinary prop will do: a chair, a crate.

Prepare works on files, so the Hierarchy is not needed now. A selected folder does not count: open it and click the file.

The box **Selected** appears and says "1 FBX", with the name of the model under it. Does it say "scene object"? Then click the file itself in the **Project** window.

## Find its recipe
<!-- step tab=prepare target="Selected > Selected" done=next -->

A **recipe** is a set of rules in Project Settings that says what is done to a model. It is chosen by the model's name and folder. Look at the right end of the row:

- ✓ and a name: this recipe takes the model. Go on. The button **A Recipe of Their Own for This Folder…** under it is for models that need other steps than the rest: leave it now.
- "no recipe": none takes it. A project starts with one recipe, for names that begin with `SM_`.

With no recipe, click another FBX, or press **Add a Recipe for This Folder…**. The button adds a recipe to the settings of the project and opens it. The model stays as it is. If you made it only for this lesson, remove it there later with **−**.

## See the steps
<!-- step tab=prepare target="Steps" done=next -->

These are the nine steps a model goes through, from top to bottom. A tick means the step is on, and the words beside it say what it does. **Preset** does nothing until a preset is chosen in the recipe.

- 1 looks for faults and changes nothing.
- 2 to 7 work on the FBX and its import settings.
- 8 and 9 make the prefab with its colliders.

LOD, UV2 and Collision are off at first: they add things to the model, so you turn them on yourself. Leave everything as it is now.

## Look, change nothing
<!-- step tab=prepare target="Preview" done=finish -->

Press **Preview**.

It goes through the ticked steps and writes down what each would do. No file is touched. While it runs, its progress stands in the strip at the bottom of the window.

**Preview** is grey? The model has no recipe: go back to the step **Find its recipe**.

## Read the result
<!-- step tab=prepare target="What was found > Prefab" done=next -->

On the right each step has a row with a sign:

- ✓ nothing to do here
- · would change something
- **!** a warning: worth a look, the model is prepared all the same
- ✗ an error: it stops Apply
- ⏭ skipped, with the reason beside it

Open the row **Prefab**: it says that a prefab would be made beside the FBX. At **Preset** it often says "skipped: no preset chosen in the recipe". That is no fault, there is nothing for that step to do.

## Look into a warning
<!-- step tab=prepare target="What was found > Validate" done=next -->

Look at the row **Validate**. If it says "passed", nothing was found, and you can go on. A model fresh from a 3D program often has a warning or two, and then the row is open already. The first words name the object and the check, the text under them says why it matters and how to mend it. When several LODs have the same fault, that text stands once, under the last of them.

Two you may meet:

- **Units**: the file is in centimetres. The size in Unity is right, so you can leave it.
- **Missing lightmap UV**: needed only if you bake light.

If there is an error and your project does not mind it, **Open Recipe** leads to the place where that check can be set to Warning.

## Know what Apply writes
<!-- step tab=prepare target="What Apply writes" done=next -->

Read the line over the buttons. It says what **Apply** would write: FBX files, prefabs, import settings.

**Apply** asks only before it replaces an FBX. When the line names no FBX file, it writes at once. There is no Undo for files, so have the project in version control first. After it a prefab lies beside the FBX: `Chair.prefab` for `SM_Chair.fbx`. Place that prefab in your levels.

You do not have to press it now. The lesson ends without it.

## Where to go next
<!-- step tab=prepare done=next -->

You can now do the same with a whole folder: select all its files, press **Preview**, and read the table.

- What each step does and what the messages mean: the page [Prepare](../prepare.md).
- The settings of a recipe, behind **Edit Recipes…**: the page [Project Settings and menus](../settings.md).
- LODs, a lightmap UV or colliders shaped by hand: the pages [LOD Gen](../lod-gen.md), [UV2 Transfer](../uv2-transfer.md) and [Collision](../collision.md).
