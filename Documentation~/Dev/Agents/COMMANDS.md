# Commands for AI agents and scripts

How a program works with Mesh Lab, why it is built this way, and how to add a command. What a user is told is the guide's page [AI agents](../../Guide/en/agents.md).

## Contents

- [The way in](#the-way-in)
- [Why no server of our own](#why-no-server-of-our-own)
- [In the Unity CLI's list](#in-the-unity-clis-list)
- [A run](#a-run)
- [Preview, consent, apply](#preview-consent-apply)
- [Add a command](#add-a-command)
- [What is not a command yet, and why](#what-is-not-a-command-yet-and-why)

## The way in

`MeshLabAgent` (`Editor/Commands/MeshLabAgent.cs`) has four public methods: `Run`, `Status`, `Cancel` and, for batch mode, `RunBatch`. Text in, JSON out. An agent learns the rest by asking: `Run("help")` lists the commands with what each does and changes, `help` with a command's name gives its arguments as a JSON Schema.

An agent has to know that the package is there. `AgentSkill` puts `Documentation~/Guide/agents/mesh-lab/SKILL.md` into the project's `.claude/skills/` and `.agents/skills/` when the user presses **Add Agent Instructions** in the settings: agents do not search a package's folder for instructions. The file holds only the way in and the rules; the commands it leaves to `help`, which is always of the installed version.

## Why no server of our own

Looked up in December 2026:

- Unity's own MCP server in the package AI Assistant is deprecated in favour of the [Unity CLI](https://docs.unity3d.com/Packages/com.unity.ai.assistant@2.20/manual/integration/unity-mcp-overview.html). The CLI reaches the open editor through the package [`com.unity.pipeline`](https://docs.unity3d.com/Packages/com.unity.pipeline@1.2/manual/index.html) (Unity 6 and later), runs C# in it with [`script eval`](https://docs.unity3d.com/Packages/com.unity.pipeline@1.2/manual/commands/scripts.html), and gives an MCP server over the same commands.
- The MCP servers of others ([CoplayDev](https://github.com/CoplayDev/unity-mcp), [IvanMurzak](https://github.com/IvanMurzak/Unity-MCP)) also run C# in the editor.

All of them can call a static method. So one class with text in and out serves every one, with no dependency, no port and no process of ours.

## In the Unity CLI's list

`Editor/UnityCli` lists each command of the catalogue as a command of the Unity CLI, in the group `meshlab`. The CLI is Unity's own way in and the one to use first: there an agent finds the commands with their arguments by itself, also as tools of `unity mcp`, and writes no C#.

- **An assembly of its own**, `SashaRX.UnityMeshLab.UnityCli.Editor`, compiled only with `com.unity.pipeline` 1.0.0 or later in the project (`MESHLAB_UNITY_CLI`). It references the package's `Unity.Pipeline.Attributes` and nothing else of it.
- **Declared by hand, held to the catalogue by a test.** The CLI can also take commands registered at run time, but describes their arguments by the attributes of one C# method: a command built from the catalogue would have a single argument of JSON. So each command is a method with its arguments, and `UnityCliCommandsTests` fails when a command, an argument, a default or an effect differs from the catalogue.
- **Flat values.** The CLI documents no list as an argument. A list is one value parted by `;` (`FlatArguments`), and an empty text is an argument left out, as is a `lod_count` of 0. Any other 0 is the number, refused where it is out of range.
- **A call waits for its run**, a frame at a time (`await Task.Yield()`), so the editor works on. It ends a little before its own timeout with the run's id and `TimedOut`. The CLI's cancel (Ctrl+C) cancels the run, but not from `wait`, which only looks on. Pipeline runs commands strictly one after another, so `status` and `cancel` are for a run whose own call has come back.
- **The caller's own words.** An answer that says what to do next says it as the caller calls (`CommandWay`): as C# through `MeshLabAgent`, as a command line here.
- **`--confirm`.** `prepare_apply` is marked `Destructive` and does nothing without `--confirm`, as Unity's guide for such commands asks. Its preview is the dry run.
- `compile_check.py` builds the assembly against a stub of the attributes. The EditMode runs have the package itself in their project, so there Unity compiles it and the test runs.

## A run

`CommandRuns.Start` finds the command in `CommandCatalogue`, holds the arguments against its parameters (`CommandArguments`: everything wrong is said at once, with what would be right), refuses when the editor plays, compiles or is busy, and calls the command with a `CommandRun`.

- **At once or as a job.** A command answers in its call (`run.Answer`) or starts a `UiJob` (`run.StartJob`). The first 50 ms of a job are given in the call itself, so a short read needs no second one. The rest goes on from the editor's update, with progress and **Cancel** in the window's strip: the main thread is never held for an agent's sake.
- **No dialogs.** A run's job has `UiJob.Unattended` set: `UiDialogs` then shows nothing, takes the answer of Cancel and hands the question to the run, which lists it under `questions`. A new dialog has to go through `UiDialogs`, as before.
- **The record.** A run that went on as a job has a file, `Library/MeshLab/Commands/<run>.json`, written when it starts and when it ends. It outlives a script reload, holds the whole result when that is too long for an answer (over 24,000 characters: the answer then has the first rows of each list and the number of the others), and what a later command needs of it (`kept`).
- **The log.** Warnings and errors logged during a run stand in its answer.

## Preview, consent, apply

`prepare.apply` takes the run of a `prepare.preview` and nothing else, so what is carried out is what a person was shown. The preview's record keeps, for each model it would change, what its plan hangs on (`PrepareRunStamp.Kept`: the model's dependency hash or the object's edit counts, the recipe with the shared settings) and the length and time of each file it would write. It also keeps every change the plan named (`PreparePromise`). Apply makes the chains again from the preview's arguments, compares, then plans once more and compares the changes named: what a step does can hang on something no stamp covers, as a material of the project or an open scene. It refuses on any difference, naming it.

Then it copies the files (`FileBackup`, a folder of the run's own): all that the preview named, and of the others the run may write (`PrepareCommands.FilesOf`) those that are there, since a step may find something to do on the changed model that no plan could tell. Those that may follow are in the preview as "may change" (`PrepareWrites.following`). While the models are prepared the same backup collects what any other write keeps (`FileBackup.Collect`): the scenes, prefabs and other assets that a renamed node rewrites. A backup whose files the run's own has all is not kept a second time.

Before each model's turn its FBX and sidecar are looked at once more: one that another program wrote during a long run is left alone and named under `failed`.

It runs `PrepareJob.Targets`, the same code as the tab. The answer says what was written by the editor's own imports and the files' times rather than by the plan. `not_done` names every change of the preview that no step made: such a step leaves only a warning in its report, and the runner goes on and calls the model applied. The steps after the model's own (Colliders, Prefab) work on the changed model, where less may be left to do than their plan said: of them only what they give a reason for is not done.

The consent itself is asked for by the agent. The package cannot see it; it can only make sure that there is one definite thing to consent to.

## Add a command

1. Write it in a file of `Editor/Commands/` over library code. A command never names a tab (`Tools~/check_tool_dependencies.py`) and calculates nothing itself; where the work sits in a tab, take it out into a library first.
2. Declare it as a `MeshLabCommand` and add it to `CommandCatalogue.All`. Say what it does and when to use it, what comes back, what it changes and how that is taken back. Names of commands and arguments, and the fields of a result, are public API: add, never rename.
3. What takes over a few milliseconds is a job. What writes files follows preview and apply: a preview's run in, a comparison, copies, what was written out.
4. Declare it in `Editor/UnityCli/UnityCliCommands.cs` too, its description a sentence.
5. Put it into the table of the guide's page in both languages, and into `CommandCatalogue.byCommand` when it does a tab's job.

`Tests/Editor/MeshLabCommandTests.cs` and `UnityCliCommandsTests.cs` hold the catalogue to this.

## What is not a command yet, and why

- **A model's own LODs, UV2 or collision outside Prepare**: the steps of Prepare make them for a model that has none. Making them again over what is there needs a preview of its own.
- **reStruct** (pivots, names, parts) and the scene fixes of Cleanup rewrite scenes and prefabs across the project. They want a preview that lists those files.
- **Light Probes and Visibility** keep their run in the tab. Reading the last Visibility result and the check for dark probes are the first candidates.
- **Baking, Remesh & Bake, Foliage Normals, Texture Packer**: a person judges the result by eye. `window.open` hands the work over.
