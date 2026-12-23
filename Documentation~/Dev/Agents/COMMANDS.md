# Commands for AI agents and scripts

How a program works with Mesh Lab, why it is built this way, and how to add a command. What a user is told is the guide's page [AI agents](../../Guide/en/agents.md).

## Contents

- [The way in](#the-way-in)
- [Why no server of our own](#why-no-server-of-our-own)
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

All of them can call a static method. So one class with text in and out serves every one, with no dependency, no port and no process of ours. An adapter that lists each command as a tool of its own is a thin layer over the catalogue; one for the Unity CLI is the first to consider.

## A run

`CommandRuns.Start` finds the command in `CommandCatalogue`, holds the arguments against its parameters (`CommandArguments`: everything wrong is said at once, with what would be right), refuses when the editor plays, compiles or is busy, and calls the command with a `CommandRun`.

- **At once or as a job.** A command answers in its call (`run.Answer`) or starts a `UiJob` (`run.StartJob`). The first 50 ms of a job are given in the call itself, so a short read needs no second one. The rest goes on from the editor's update, with progress and **Cancel** in the window's strip: the main thread is never held for an agent's sake.
- **No dialogs.** A run's job has `UiJob.Unattended` set: `UiDialogs` then shows nothing, takes the answer of Cancel and hands the question to the run, which lists it under `questions`. A new dialog has to go through `UiDialogs`, as before.
- **The record.** A run that went on as a job has a file, `Library/MeshLab/Commands/<run>.json`, written when it starts and when it ends. It outlives a script reload, holds the whole result when that is too long for an answer (over 24,000 characters), and what a later command needs of it (`kept`).
- **The log.** Warnings and errors logged during a run stand in its answer.

## Preview, consent, apply

`prepare.apply` takes the run of a `prepare.preview` and nothing else, so what is carried out is what a person was shown. The preview's record keeps, for each model it would change, what its plan hangs on (`PrepareRunStamp.Kept`: the model's dependency hash or the object's edit counts, the recipe with the shared settings) and the length and time of each file it would write. Apply makes the chains again from the preview's arguments, compares, and refuses on any difference, naming it.

Then it copies the files that will be written (`FileBackup`, a folder of the run's own) and runs `PrepareJob.Targets`, the same code as the tab. The answer says what was written by the editor's own imports and the files' times rather than by the plan, and `not_done` names every step that promised a change and made none: such a step leaves only a warning in the report.

The consent itself is asked for by the agent. The package cannot see it; it can only make sure that there is one definite thing to consent to.

## Add a command

1. Write it in a file of `Editor/Commands/` over library code. A command never names a tab (`Tools~/check_tool_dependencies.py`) and calculates nothing itself; where the work sits in a tab, take it out into a library first.
2. Declare it as a `MeshLabCommand` and add it to `CommandCatalogue.All`. Say what it does and when to use it, what comes back, what it changes and how that is taken back. Names of commands and arguments, and the fields of a result, are public API: add, never rename.
3. What takes over a few milliseconds is a job. What writes files follows preview and apply: a preview's run in, a comparison, copies, what was written out.
4. Put it into the table of the guide's page in both languages, and into `CommandCatalogue.byCommand` when it does a tab's job.

`Tests/Editor/MeshLabCommandTests.cs` holds the catalogue to this.

## What is not a command yet, and why

- **A model's own LODs, UV2 or collision outside Prepare**: the steps of Prepare make them for a model that has none. Making them again over what is there needs a preview of its own.
- **reStruct** (pivots, names, parts) and the scene fixes of Cleanup rewrite scenes and prefabs across the project. They want a preview that lists those files.
- **Light Probes and Visibility** keep their run in the tab. Reading the last Visibility result and the check for dark probes are the first candidates.
- **Baking, Remesh & Bake, Foliage Normals, Texture Packer**: a person judges the result by eye. `window.open` hands the work over.
