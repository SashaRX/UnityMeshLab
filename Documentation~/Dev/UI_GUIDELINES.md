# Mesh Lab interface rules

One look and one way of working for every tab of the Mesh Lab window. The rules are
carried by the shared layer in `Editor/Ui/` (with `UiTheme`, `UiJob`, `UiLater`,
`UiDialogs` and their like in `Editor/Core/Ui/`, for the Probes and Visibility
assemblies); a tab follows them by drawing through that layer, not by repeating its
numbers. Every tab of the window is drawn through it, and so is the Project Settings
page.

## The layer

| Type | What it gives a tab |
|------|---------------------|
| `UiTheme` | Every colour and size: button roles (`UiRole`), states (`UiState`), heights, widths, spacing, the tab colours of the hub's tab bar |
| `UiStyle` | A `GUIStyle` kept between events, a copy of one of the editor's own: made anew when the editor's theme is switched, so its text keeps to the theme. Never a `GUIStyle` kept in a plain static |
| `UiActions` | Buttons: `Primary` (30 px, bold, one per screen; the reason it is off also stands under it, and `landmark` is the name the guide knows it by where the words on it change), `Button` (24 px), `Row` (18 px mini, in a list row); each takes the reason it is off. `Chip` (a small toggle over a list: a state it shows, a layer of the Scene view; its state's colour is lighter while it is on, or the words would be lost on the picked ground; as wide as its words, or at a width where chips fill a row of a Scene view panel), `Segments` (one of several, as joined buttons), `Pick` (a row of a list picked by a click) |
| `UiFields` | Settings at fixed widths: `Float`, `Int`, `Check`, `Slider`, `IntSlider`, `Range` (from–to), `Choice`, `Popup`, `DelayedInt` / `DelayedFloat` (applied on Enter or when the field is left, for a number that starts work), `Text`, `Object`, `Vector`, `Colour`, `Ramp` (a colour gradient), `Layers`, `OptionalTag` / `OptionalLayer` (a tag or a layer behind a box: unticked is any), `Words`, `NumberRow` + `Number`; `Search` (a list's search box). A `Check` label longer than the label column keeps all its words, the box after them; `Tick` is a box with its name to the right, for a row that is something to leave in or out. A `Slider` can carry a small button at its end |
| `UiColumns` | A full-window tab's layout: the settings column and the result pane with a divider the user drags, stacked in a narrow window; a tab with a long column hands its main action as the `footer`, which stays in view under the scrolling part |
| `UiSteps` | A tab that works in steps: the steps in a list on the left (each with its state, what it holds now and its action), a divider the user drags, the chosen step beside it; a row of tabs over the step in a narrow window |
| `UiStageRow` | A stage of a pipeline in a sidebar tab (Foliage Normals, Remesh & Bake, UV2 Transfer): `Header` (number, state icon, title, what the stage holds, "(settings changed)" while out of date, or the stage's own reason, `StaleWords`; a fold kept per project; a switch for a stage that can be off), `Switch` (the same header with a switch and no fold, for short stages: UV2 Transfer), `Action` (the stage's button, its work in flight drawn on it in the state's colour) |
| `UiCheckRow` | A check of a tab that checks and fixes (Cleanup, LOD Setup): the state's icon, the name, what the last run found ("not checked", "OK", "3 meshes", "(out of date)" after a change), Show once the run found problems that have a place on the model, one button: Check, turning into Fix once the run found something a fix mends (`FixLabel`, in the overwrite colour, where the fix writes a file at once: "Fix in FBX…"; none where one button over the rows runs them all); `Summary` / `Counted` for a group's closed header |
| `UiFlow` | What stands in a pane wider than a column: `Fields` (rows of fields in as many columns as fit), `Toolbars` (two rows of buttons on one line where both fit) |
| `UiSplit` | A divider between two panes: `Vertical` (left / right), `Horizontal` (above / below); `UiSizes` keeps a pane's size per project |
| `UiList` | A long list: `Header` (column titles; with the tab's `UiSort`, a title that orders the list is a button marked ↕, ▲ or ▼, and a column may carry a tooltip saying what it holds), `Rows` (only the rows in view are drawn), `Row` (one row's scope) |
| `UiTree` | A tree of objects as Unity's Hierarchy draws it: `Layout` (eye gutter, indent, foldout, icon, name), `Band` (the selection's blue band, grey without the focus; the hovered row lit), `Eye` + `VisibilityOf` / `ToggleHidden` (Unity's scene visibility: click hides with all below, Alt + click the object alone), `Label` (icon, name, a quieter note after it), `Icon` (the editor's own icons) |
| `UiKeys` | The keyboard of every list, tree and steps list, as the Hierarchy answers it ([Keys and mouse](#keys-and-mouse)) |
| `UiSection` | Groups: `Draw` (a titled box that folds by its title, kept per project), `FoldBox` (the same with what is inside on the closed title; with its values' defaults, a Defaults button beside the title and "(changed)" while closed), `Fold` (the header says what is inside while closed), `Tuning` ("(changed)" and Defaults), `Debug` (only with Show Debug UI on) |
| `UiSetting` | A setting that explains itself: `Slider`, `Check`, `Segments`, `Float`, `Int`, each with a line under the field that says what more or less of it does; its row lights up under the pointer. For a tab's settings that are numbers nobody can read without a picture |
| `UiDiagram` | A live picture beside such settings: `Group` (the words, the picture, its settings; side by side in a wide column, else the picture above), `Box` / `Disc` / `Ring` / `Text` / `Measure` in the picture's own units, `Knob` (a setting's measure dragged in the picture), `Switch` (a thing a click turns on and off). Drawn from the settings' values, never a fixed image |
| `UiStatus` | A state as an icon (`Icon`), an icon and a line (`Line`), words in the state's colour (`Text`, a list's State column; `picked` for the row on the selection band, where that colour is too dark), a message that asks for action (`Message`), a few words that explain (`Note`), the key to a Scene view colour that is no state (`Swatch`, the colour from the tab's palette; `small` in a Scene view panel), small text in a state's colour at a place of the caller's (`Badge`) |
| `UiEmptyState` | What a tab shows with nothing to work on: what is missing, how to get it, a button when one click can |
| `UiJob` | A long operation that never holds the editor: stages `InSlices` (main thread, a few steps a frame), `OnWorker` (a worker thread), `AtOnce` (one main-thread call), progress and Cancel in the strip |
| `UiNumber` (`Editor/Core/Ui/`) | A number as every user reads it, whatever the computer's language: `Count(2480)` is "2,480", `Of(.849f, "0.##")` is "0.85". Never `:N0` or `:0.##` in an interpolated string: it writes the number in the system's way. A long text of many lines (a report, a run's notes) is made under `using (UiNumber.Invariant())`, each worker its own |
| `UiEditTarget` | The levels of the selected object (the scene object, each prefab variant, the base prefab, the model) as the fold **Target** over a sidebar tab, drawn by the hub; `Operation` is the row by a button that says which of them it writes to. A tab that works on one of an object's models (`IUvToolModelPick`, reStruct) has its choice there: a click on a Model row picks it, the picked one stands on the selection's band |
| `UiDialogs` | Every dialog and file panel (`Ask`, `Choose`, `SaveFile`, `SaveFileInProject`, `OpenFile`, `OpenFolder`) and a window of ours shown modal (`ShowModal`). The time a user takes to answer is theirs and is left out of what the log counts as a hold. Never `EditorUtility.DisplayDialog` or a file panel elsewhere |
| `UiToolbar` | The controls of a toolbar over or under a view (the hub's canvas bars): `Button`, `Toggle`, `Pick` (one of several), `Popup`, `Bar` (a value dragged along a bar); each takes its tooltip and is found by the guide. A toolbar of several parts is laid out by `UiToolbarRows` (`Begin` with the width, `Next` before each further part, `End`), which starts a further row where a part has no room: a part is as small as it can be, one button where they are wide, or it is cut in a narrow canvas. A tab's own controls in the window's toolbar are parted by `NextPart`; a toolbar in an area of its own height asks `RowsIn` first |
| `UiLandmarks` | Where each control stands in the window now, by the words on it: what the guide points at and explains. The helpers of the layer mark what they draw; a tab calls `Mark` / `MarkLast` only for a control it draws by hand, and `Ends` after what stands inside a title it draws by hand. Words to read are told by `TextLast` (`UiStatus` and `UiEmptyState` do): the guide never points at them, its callout keeps off them |
| `UiLater` | Work put off until the current event is over, run at the editor's next update (`Run`, `RunOnce`, `Cancel`). Never `EditorApplication.delayCall` for work a user waits for: Unity holds it back while its window is not in focus |
| `MeshLabTab` (`Editor/Framework/`) | The base of a tab: `IUvTool` with nothing to implement but the identity, the context, `Repaint`, `Later`, the window preferences, `Run(job)` and the busy gate the hub reads |

Never in a tab: a `new Color(...)`, `GUI.color`, `GUI.backgroundColor` or
`GUI.contentColor` set by hand, a numeric `GUILayout.Height` / `GUILayout.Width`, the
smallest and largest ones included (a list's columns are named constants of the tab),
`EditorGUILayout.HelpBox`, a modal progress bar, a file written in place
(`File.WriteAll…`: `WholeFile`), a list's key read by hand (`UiKeys`), a private copy
of a helper the layer has.

The files of the tabs are listed in `Tests/Editor/UiMigratedTabsTests.cs`, which reads
them and fails on any of these: a new tab, and a new file of a tab, is added there. What
a listed file still does against a rule goes into that test's `Pending` list with what
ends it, never left unsaid; the list is empty now. The drawing of the canvas and the 3D
view (`UvCanvasView.cs`, `MeshViewport3D.cs`, `UvTransferWorkflow.cs`) and the palettes
are no part of it. Visibility (`Editor/Tools/VisibilityTool.cs`) is the reference: read
it before writing another tab.

## Layout

- A full-window tab is two columns: the settings in a column `UiTheme.SettingsWidth`
  wide on the left (370 px: a label, a field, the section's box around them and the
  column's scrollbar), the result in the rest. Under `StackBelowWidth` (760 px) of
  window the settings stand above the result. `UiColumns.Draw` does both; the column
  scrolls up and down only.
- A pane uses its width. A block of fields in the result pane (a list's filter) is
  drawn with `UiFlow.Fields`: as many columns as the pane holds (a column per 370 px),
  sharing the width evenly, the wide fields growing with their column; its box is as
  wide as the pane. Two short toolbars share a line where both fit (`UiFlow.Toolbars`,
  from 700 px), the first at the left, the second at the right. Never a narrow box
  with an empty half of the pane beside it. `UiColumns.ResultWidth` is the pane's
  width while it is drawn.
- Panes are divided by a bar the user drags (`UiSplit`), never by a fixed gap or a
  thin line: the bar is darker than the panes and has a grip of dots in its middle, so
  it is seen before the pointer finds it; it lights up under the pointer (which turns
  into the resize arrows), takes the primary colour while dragged, and its tooltip says
  what it does. A double click gives the pane its default size back, and the size is
  kept per project (`UiSizes`). `UiColumns` draws
  the one between the settings and the result: the settings keep at least a label and
  a field (366 px: fields keep their widths, so the column is widened, not squeezed),
  the result at least 420 px. A tab with panes of its own (a tree
  beside a list, a list over a detail view) divides them with `UiSplit` too.
- A tab that works in steps (Light Probes) has them in a list on the left, `UiSteps`:
  each step a button with its state's icon, its name and what it holds now ("12
  ticked, result 340"), the chosen one pressed, a step's action as a small button
  under it. The list is 230 px, divided from the step by a bar the user drags (never
  under 170 px, never so wide that the step loses its two columns). The step beside
  it is a tab in small: `UiColumns.Draw` with the width `UiSteps` hands it, the
  settings and the primary action in the column, what the step works on and gives in
  the pane. Under 1032 px of window, where the list would leave the step less than its
  two columns (370 + 420 px), the steps are a row of tabs over the step, their
  summaries in the tooltips.
- A sidebar tab that runs a pipeline (Foliage Normals, Remesh & Bake, UV2 Transfer)
  puts the whole run first: what it works on, the few settings most models need, the
  primary action that runs every stage (**Make Leaf Normals**, **Run All Stages**,
  **Make Lightmap UVs**), the result with its save. The stages stand below, one under
  another, for whoever tunes one or runs it alone. Each is a `UiStageRow`: a header with
  the number, the state's icon, the title and what the stage holds now ("2,340 tris"),
  marked "(settings changed)" while the result was made with other settings; the stage's
  settings under it, then its action. The stages start closed. A stage that can be turned
  off has its switch in the header, and its settings go while it is off. Stages of two or
  three settings need no folds (UV2 Transfer has them under Fine-tuning, as
  `UiStageRow.Switch`): one switched on shows its settings at once.
- A tab that checks and fixes (Cleanup, LOD Setup) has its checks as `UiCheckRow`s
  in folds by subject, each closed fold counting what its checks found ("1 error, 2
  observations"). A row's button is Check (reads, changes nothing) until its run found
  something a fix can mend, then Fix; what the row found in detail stands under it as
  lines in their state's colour. A line says what Fix does about it ("… Fix deletes
  it.") and has a tick to leave it out, or says what to do by hand where no fix exists;
  a line about a mesh has Show, which turns the previews to its LOD. After a fix the row
  is checked again by itself, and what stayed is said with the reason. A fix that writes
  a file says so on its button ("Fix in FBX…", in the overwrite colour), and one that
  replaces the FBX asks first. Over Cleanup's folds stands its Primary, Check Model, one
  button that runs every check: it opens the folds with something found and says in one
  line what the model came to. The line counts the meshes that could not be read (the
  Mesh Data fold names them), and it goes as soon as one row is out of date. LOD Setup
  runs its checks with Check All, an ordinary button. A fold's Check All / Fix All stand
  side by side over its rows; candidates a fix takes one by one (Split, Merge) are
  listed under their row with a switch each and one button for the chosen ones.
- A field never stretches to the window: a 150 px label, then a 64 px number or a
  180 px slider, popup, text or object field, then free space. A row of several short
  numbers has a 92 px label and 34 px numbers with their own small labels.
- The window is resized at will, and a tab follows it without code of its own: the
  result takes what the settings leave, a list's stretching column and its search box
  give way first, the settings column's kept width is limited to what the window
  leaves (and comes back when the window grows again), and in a settings column wider
  than the default the wide fields (slider, popup, text, object) grow with it, up to
  360 px (`UiFields.FieldWidth`). In a column narrower than a label and a field with
  their surround (the hub's left sidebar, as narrow as the user dragged it), they give
  way to what the label leaves, down to 96 px, so a sidebar tab has no horizontal
  scrollbar. A tab never sets a width from the window's size.
- Order, top to bottom, the same in every tab:
  1. what the tab works on, or the empty state;
  2. the main settings, three to seven of them;
  3. the primary action;
  4. the result;
  5. Fine-tuning, folded;
  6. Debug, folded, only with Show Debug UI on.
- No label repeating the tab's name at the top of the tab: the tab bar says it.

## Groups and folds

- Settings that belong together stand in one titled box (`UiSection.Draw`).
- Every titled box folds: a click on its title closes it to the title alone, and it
  stays so per project. A box whose title names a changing thing (an object's name)
  passes its own `foldKey`; one with a count after a colon needs none.
- What is needed rarely is folded, and a closed fold's header says what is inside
  ("What blocks the view: doors open, glass").
- Fine-tuning holds what rarely changes. Its header says "(changed)" while a value
  differs from the defaults; Defaults puts them back.
- A fold stays as the user left it, per project (`UiSection.Fold(key, ...)` or the
  tab's own window preferences).

## Colour

Colour says what a button does, never which tab it is in.

| Role | Colour | Used for |
|------|--------|----------|
| `Primary` | blue (0.35, 0.75, 1.0) | the tab's main action: Calculate, Generate, Run. One per screen; one that replaces the user's files takes `UiRole.Overwrite` (`Primary(…, role)`) |
| `Apply` | green (0.4, 0.8, 0.4) | writes the result or fixes what a check found: Apply, Fix, Save |
| `Check` | pale blue (0.6, 0.75, 0.9) | looks and changes nothing: Check, Scan, Preview |
| `Overwrite` | orange (0.95, 0.6, 0.2) | replaces a file on disk |
| `Danger` | red (0.9, 0.3, 0.3) | removes or resets: Delete, Clear, Reset |
| `Neutral` | none | everything else |

States: ✓ green (fine), ! amber (look at it), ✗ red (blocks the next step), · grey
(not run), ↻ grey (calculated before its inputs changed), … grey (running), ⏭ grey
(skipped).

What a tab finds has one of these states too, and takes its colour everywhere it is
shown: in Visibility a never seen object is ✗ red in the list, its box and its fill
in the Scene view. Colours that only the Scene view draws and that are no state
(a kind of place, a mark on the selection) sit in one palette class next to the
tab's calculation (`VisibilityPalette`), never across the tab's code.

Each tab has its own colour in the tab bar (`UiTheme.TabAccent`, by tool id). A new
tab adds its id there; a test fails until it does.

## Sizes

| What | Size |
|------|------|
| Primary action | 30 px, bold 13 |
| A section's action | 24 px |
| A button in a list row | 18 px, mini |
| A list row | 20 px |
| Between sections | 6 px |
| Between rows | 2 px |

## Words

- Every field has a tooltip: what the setting does and what a larger or smaller value
  costs. The explanation of a setting is never a box under it. So does every button of a
  toolbar: one word there is never enough.
- Words are the reader's, not the code's: a UV island, never a shell or a chart; a stage
  is named by what it makes, never by its algorithm.
- A message box is for what the user has to act on: an error, a warning, a result
  out of date.
- A button that cannot be pressed says why (`blockedBy`): "Tick a room first", not a
  grey button with no reason. Its tooltip gives the reason first, then what it does.
- Interface text is English, sentence case for sentences, Title Case for buttons.

## Guiding the user

- The empty state says what to select and how; a result pane with no result yet
  says what will fill it (`UiEmptyState`).
- A button that is off says why in its tooltip (`blockedBy`): "A calculation is
  running", "The scene changed since this result was calculated: press Calculate".
- Over a list: chips for the states it shows, with their counts, and the search box
  on the right; a Filter fold whose closed header says what is set.
- A list with columns is ordered by them (`UiList.Header` with the tab's `UiSort`):
  every column that holds a value has a button for its title, marked ↕ at rest and
  ▲ or ▼ while the list is ordered by it. A click orders ascending, a second
  descending, a third gives the list's own order back; rows equal in the column keep
  that order. What a list is ordered by is kept with the tab's preferences, under
  the column's title. A column of buttons has no title and does not order.
- One primary action per screen, in the same place in every tab.
- A tab stands in a group of the hub's first row (`HubTabGroups`: Start, Model, Surface,
  Level, and Developer with Show Debug UI on), in the order of the work, with its job in
  the reader's words ("Make LOD levels"), the title of its card on the Start tab, and a
  sentence of what it takes and gives, its tooltip. A new tab is added there; a tab that
  the table does not know (one a project adds) stands in the group Other under its name.
- The save buttons under the sidebar are the same on every tab and what they save is not:
  a tab with a result of its own says what a save writes and what has to be done before
  there is something to save (`IUvToolSave`). A tab whose save is another one (Remesh & Bake
  saves a new model, or replaces the whole file) draws it beside its result under its own
  names, and the window's two buttons are not shown there (`IUvToolOwnSave`).
- Work that is only in memory is never dropped by a click on another object: a tab that
  holds such work names it (`IUvToolUnsaved`: "the new lightmap UVs"), and the window keeps
  the model until it is saved or the user lets it go (`UvToolHub.Model.cs`). Work on an
  object of the tab's own choice names that object too (`IUvToolWorkRoot`). Closing the
  window with such work asks first, and an Undo that drops it says so. A button that reads
  the model again is off while a tab holds such work, with that work named
  (`blockedBy: ctx.ModelKeptBy`). A tab whose own settings take part in Undo says which
  steps were its own (`IUvToolUndo`), so that they do not read the model again.
- A tab whose next click is on the model while the canvas shows the UV layout says so and
  offers the turn (`UvToolContext.ShowModelIn3D`), instead of words that send the user to
  the switch.
- A tab's page in the guide (`Documentation~/Guide/en` and `/ru`, one file name in both)
  is shown beside it: what it is for, the whole job in steps, a table of its controls
  whose first column is the label in bold. Beside a tab with no page yet the guide says in
  a line what the tab is for and shows the page about the window. A label renamed, added
  or removed in code is changed on the page in both languages in the same pull request;
  `Tools~/check_guide.py` (CI) holds the labels, the links and the two languages together,
  and refuses a tab with no page (but Start, whose page is the window's) and a mark it
  does not know. A page marked `job=yes` takes a whole job over several tabs: the Start
  tab shows it as a card under Whole jobs.
- A lesson (`lessons/`) walks through a job and points at the controls. Each `##` heading
  is a step, and the comment under it says what the step points at and what makes it done
  (`Editor/Guide/GuideLesson.cs` lists every mark). What stands before the first heading
  is shown over step 1: what model to take, and what is safe to press.
  - A step that asks for a press says so: `done=press`, or `done=finish` where the press
    starts work. The pointer then reads "Press this", and is gone once it was pressed.
  - A done step goes on by itself after its tick. Where something is still to be read or
    looked at then (a result, a comparison, the way back) it takes `stay=yes` and waits
    for Next.
  - The target is the control the text is about, not the title over it:
    `target="Mesh Data > False seams"`. A closed title on the way is pointed at with
    "Open this first". A title as the target is scrolled in with its box.
  - A user can press Next without doing the step. A step whose control a step before makes
    therefore names it as its target: the pane then says that it is not in the window.
- What a lesson can point at, the interface layer marks (`UiLandmarks`). A control a tab
  draws by hand is marked by its words right after it is drawn, inside its
  `DisabledScope`, so that the pointer knows when it is off. A tab that works on a model
  of its own choice says so (`IUvToolOwnModel`): a step that waits for a model asks it.
- Steps that follow each other show their state (`UiState`) and what the next one is
  (`UiSteps`: ✓ done, ! with places to look at, ↻ made before the scene changed,
  … going on, · not made, ⏭ optional and left out).
- A result calculated before its inputs changed is marked stale, never silently kept
  or silently dropped.
- Nothing destructive without the `Danger` or `Overwrite` colour, and scene changes
  go through Undo.

## The main thread

The window never freezes the editor.

- Drawing only draws. No scan of the scene, the selection or the asset database in
  `OnGUI`: read on an event (selection changed, hierarchy changed, a button) and keep
  the answer.
- Work longer than about 100 ms is a `UiJob`: Unity objects are read on the main
  thread in short steps, as many as fit 8 ms of a frame (`InSlices`: the budget is
  checked between steps, so a step is one mesh or one object, never a loop over all
  of them; a step over `UiJob.StepBudgetSeconds`, 50 ms, is named in the log when its
  stage ends, and is a bug to fix), the calculation runs on a
  worker over plain arrays (`OnWorker`), the result is applied on the main thread,
  in slices again when it is many objects. A step that meets pure work in its middle
  hands it to a worker and waits for it a frame at a time (`UiJob.Wait`).
- A long step says which part it is in (`UiJob.Doing`), and the log names the part that
  took longest. One call of Unity's that can be neither split nor moved to a worker (a
  `Lightmapping.Tetrahedralize`) is said as `UiJob.UnityCall`: its time is taken out
  before the step is held against the budget, and the log names it on its own.
- What holds the editor outside a job's steps is named in the log too: a tab's drawing,
  its Scene view drawing or a button's action over 0.25 s, with the last button pressed
  before it (`UiHoldMeter`). One call of Unity's that takes long there (opening the
  Project Settings window) goes through `UiHoldMeter.UnityCall`: it is logged as Unity's
  and left out of the span around it.
- Progress and Cancel stand in one place for every tab: the strip at the bottom of
  the window. A job's row is there (`UvProgress`), and so is a row for a tab's own run
  that is no job (`MeshLabTab.OwnWork`, `OwnWorkProgress`, `OwnWorkWords`,
  `CancelOwnWork`; the hub reads them through `IUvToolOwnWork`): the same bar, the
  tab's name and where the run is, Cancel in the same spot at the right edge, the rows
  one over another when several run. A tab never draws a progress bar or a Cancel of
  its own: where its run was started it says in a line that it runs. No modal progress
  dialog.
- Such a run that ends cancelled or in an error says so with `OwnWorkCutShort`, so that a
  lesson's step that waits for it is not taken as done; a job says it of itself, but not
  one that could not start: the button's handler says it then.
- A tab with steps also shows the work on the step it belongs to (`UiStep.Progress`):
  the done part of the step's button washed in the colour of the step's state, over a
  bar along its lower edge, pulsing as a working tab's button does.
- While a job runs only the controls that touch its data are off; the rest of the
  window, the Scene view and the other tabs keep working. One job runs at a time: a
  button that would start another is off and says which job it waits for
  (`UiJob.BusyReason`).
- A script reload waits for the job; a cancelled or failed job writes nothing after
  the stage it stopped in.
- Cancel stops any job, and soon. A sliced stage stops between two steps, so a step
  stays short. A worker stage looks at its cancel token between pieces of work
  (`UiJobWorker.ThrowIfCancelled`, or the token handed on to what it calls), at least
  about once a second; a native call takes the cancel as a callback or runs in
  pieces. A worker still running `UiJob.CancelSeconds` (5 s) after the cancel is left
  behind: the job ends as Cancelled, the window is free for the next job, the stage
  runs to its end on its own and nothing of it is used; a script reload waits for
  it, and the log names the stage, which is a bug to fix in that stage. A thread is
  never stopped by force: that leaves locks taken and a file half written. A stage
  over a library that cannot run twice at once guards it itself. A run of a tab's own
  that is no job (`OwnWork`: the Light Probes calculation, which goes on for minutes
  beside other tabs' jobs) keeps the same rule: its worker part still running
  `UiJob.CancelSeconds` after the cancel is handed to `UiJob.LeaveBehind` and the run
  is over without it.
- A job that hangs is stopped; one that is slow runs on. The watchdog judges signs of
  life, never the time a stage takes. A worker stage gives one with every
  `UiJobWorker.Report`, `Alive`, `ThrowIfCancelled` or look at `Cancelled`; one that
  gives none for `UiJob.StallSeconds` (5 min, or the `stallSeconds` the stage passes to
  `OnWorker`) is cancelled by the watchdog and the job ends as Failed with a
  `UiJobStalledException` naming the stage. A stage that sits in one native call with
  no callback sets a longer limit; 0 (none) only with a comment saying why. A step on
  the main thread cannot be stopped from outside: a watch thread names the job and
  stage holding the editor in the log after `UiJob.HoldWarnSeconds` (10 s) and again
  later, so a frozen editor leaves its cause in Editor.log. A long loop in a
  main-thread step calls `UiJob.Checkpoint(progress)`: it runs on while the progress
  moves, and is stopped at the checkpoint when it has stood still for
  `UiJob.MainStallSeconds` (1 min). A loop whose end hangs on the data (`while (true)`,
  a front, a queue) takes a `UiLoopGuard` with a limit well above any real run: past
  it the loop throws an error naming it, and the guard is a checkpoint too.
  While the editor is held, the strip's Cancel cannot be pressed: holding Escape in
  the editor's window (Windows) asks the cancelable operation in flight to stop, from
  a watch thread (`UiEscapeStop`), as Cancel does. A loop on the main thread therefore
  looks at its cancel (`UvProgress.CancelRequested`, or `UiJob.Checkpoint`) every so
  often, and its operation is begun with `cancelable: true`.
- A file is written whole or not at all: `WholeFile` writes a temporary file beside
  the target and swaps it in when it is complete (an FBX through `FbxExport`, which
  does the same). Never `File.WriteAll…` on the file itself. Files, assets and the
  scene are written in the job's last stages, on the main thread, after every
  calculation: a cancel before them leaves everything as it was, and a worker never
  writes a file the user keeps.
- Work belongs to its tab, not to the tab being shown: switching to another tab
  never stops it. It goes on behind the tab shown, and the tab's button in the row
  shows its progress, the done part tinted over a bar along its lower edge, the tint pulsing and a glint
  running along the bar so the work is seen to be alive while its percentage stands still (`IUvToolBackground`, which
  `MeshLabTab` implements: a job, or a run the tab advances itself and names as
  `OwnWork`); the strip at the bottom keeps a job's phase and Cancel in view from
  any tab. `OnDeactivating` gives back only what showing the tab needs (paint in the
  Scene view, previews, handles, the watch over the selection) and keeps what the
  work needs to end well: its data and its watch over what makes the result stale.
  A result that arrives while the tab is away is there when the user comes back, as
  fresh as one seen through. Only the window's end stops work (`OnClosing`), and
  Cancel, and a change of what the work was started on: the hub hands a change of
  the model (`OnRefresh`) to the tabs at work behind the shown one as well, and a
  tab drops there what was for the old meshes. It hands it on as the context's
  refresh begins, whoever asked for the refresh (the hub, or the shown tab through
  a LODGroup field of its own), so such a tab is told while the old meshes are
  still there and reads the new entries when it is shown again.
- A call Unity only allows on the main thread and that cannot be sliced (an asset
  import, a `Lightmapping.Tetrahedralize`) is a step of its own in an `InSlices` stage.
  The strip shows the stage's title, so the title says what is waited for. A long call
  that is no import is also named with `UiJob.UnityCall`: its time is taken out of the
  step's budget, and the log names it. A stage that is nothing but one such call may be
  `AtOnce`; `Tools~/main_thread_holds.txt` lists it with its reason. Pure work is never
  an `AtOnce` stage, and neither is an FBX SDK edit: the file is read, its channels
  written and the document saved to a temporary file on a worker; the main thread swaps
  that file in and imports it. (The structure edit of
  a save, `FbxStructureWrite.ApplySteps`, reads Unity's meshes, so it goes a mesh a step on
  the main thread; a level and a mesh written whole are built on a worker from what was
  read.) CI holds the line: `Tools~/check_main_thread.py` fails on any `AtOnce`, sync `UvProgress.Begin`,
  blocking wait (`.GetAwaiter().GetResult()`, `.Wait()`, `Task.WaitAll`, `WaitForExit`),
  `Thread.Sleep`, modal progress bar, `AssetDatabase.Refresh`, synchronous import
  (`ImportAsset`, `SaveAndReimport`, `LoadPrefabContents`, `SaveAsPrefabAsset`,
  `ModelExporter`), read of a whole FBX (`FbxSourceDocument.Load`, fine on a worker),
  scan that grows with the project (`FindAssets`, `GetDependencies`,
  `CollectDependencies`, `FindObjectsOfTypeAll`), `SaveAssets` or `OpenScene` that
  `Tools~/main_thread_holds.txt` does not list with its reason, and on a count there
  that is higher than the code's: the list only shrinks.

## Keys and mouse

| Input | Does |
|-------|------|
| Ctrl+Enter | the tab's primary action (not in the code yet) |
| Esc | clears the selection a tab made in the Scene view (the draft's probes and Inspect in Light Probes), gives up a name being edited; held while the editor is held, stops the running job |
| Tab | UV ↔ 3D in the canvas |
| F | frames the selection |
| Delete | removes the selected rows where the tab allows it |
| Double click on a row | frames its object |
| Right click on a row | the row's menu |
| Up / Down, Page Up / Page Down, Home / End | in a list, a tree or a tab's steps: the row above or below, a page, the first or the last |
| Left / Right | in a tree: closes the picked row or goes to its parent / opens it or goes to its first child (Alt: the whole branch) |
| F2 | renames the picked row where it has a name to change |
| Space | in a list with ticks: ticks or unticks the focused row |

Lists and trees take their keys through `UiKeys` (`Editor/Ui/UiKeys.cs`), as the
Hierarchy does: the list last clicked hears every key; while none shown was clicked,
the first list drawn hears only the moves (Up, Down, a page, Home, End), so F,
Delete and Left / Right stay with the canvas and the 3D view. A press of the mouse
elsewhere in the window lets go of the list, and no key reaches a list while a text
field has the keyboard. A list reads its keys after its rows were drawn: a flat list
through `UiList.Keys` (its picked row on `UiList.Row(picked, focused)`'s band), a
tree through `UiKeys.Tree` over its shown rows, the steps by `UiSteps` itself. A list
with ticks has a focused row on the band (`UiList.Focus`, a press on a row makes it the
focused one through `UiList.Pressed`): the arrows move it and Space ticks it, a short
list drawn in the column through `UiList.TickKeys`. Never
read `KeyCode.UpArrow` / `DownArrow` / `F2` / `Delete` for a list in a tab.

Ctrl+Enter comes with the shortcuts change: it will work where the tab's primary action
is visible and be named in that action's tooltip. It is listed here so that no tab takes
the key for something else. A row's double click and menu are where a list has them, not
in every list: both in reStruct's tree, the menu in the rooms of Light Probes.
