<!-- page order=210 -->
# AI agents

An AI agent that works in your project, such as Codex or Claude Code, can use Mesh Lab for you: check models, say what is wrong with them, show what would change and, once you agree, prepare them.

## What you can ask for

- "Which models in Assets/Props have errors, and what do they mean?"
- "What is SM_Chair made of? How many triangles has each LOD?"
- "Show me what Prepare would change in the models of this folder."
- "Make two LODs and collision for these five models."
- "How do I bake soft shadows into this prop?" The agent reads this guide and opens the right tab for you.

An agent does the work of the tab [Prepare](prepare.md): checks, repairs in the FBX, import settings, materials, LODs, a lightmap UV, collision, colliders and the prefab. What needs an eye on the model, such as painting, moving pivots or placing light probes, stays with you in the window. The agent knows which is which.

## Set it up

1. **Give the agent its instructions.** Open **Edit > Project Settings > Mesh Lab > AI Agents** and press **Add Agent Instructions**. It writes one file into two folders of the project, `.claude/skills/mesh-lab` for Claude Code and `.agents/skills/mesh-lab` for Codex. Commit both, and the whole team's agents have them.
2. **Give the agent a way into the editor.** It needs something that runs a line of C# in the open Unity editor. One of these is enough:
   - Unity's own command line, the [Unity CLI](https://docs.unity.com/en-us/unity-cli) with its package [Pipeline](https://docs.unity3d.com/Packages/com.unity.pipeline@1.2/manual/index.html), for Unity 6 and later. Start with this one: it is Unity's own, and Mesh Lab's commands are in its list.
   - An MCP server for Unity that can run C#, if your project has one already.
3. **Ask the agent** "What can Mesh Lab do?". It answers with the list of commands.

Mesh Lab itself opens no network port and sends nothing anywhere. What the agent sends to its maker is a matter of the agent.

## What it does alone, and what it asks

An agent looks and checks freely: nothing changes. Before it changes models it makes a preview, the same as **Preview** in the tab, and is told to show you the files and wait for your word. Mesh Lab carries out only that preview: when a model, a file or the recipe has changed since, or when Prepare would now do anything else than it showed, it refuses, and the agent has to preview again.

Files have no Undo, so Mesh Lab copies each file before it changes it, also the scenes, prefabs and other assets it rewrites when a node of the model takes a new name. The copies are in `Library/MeshLab/Commands`, a folder for each run, with a `README.txt` that says how to put them back. They are kept for a week, those of the last ten runs longer. Version control is still the better way back: commit before you let an agent change many models.

While a command works, its progress and **Cancel** are at the bottom of the Mesh Lab window, as with your own work. One long operation runs at a time: the agent waits for yours, and you for its. A question Mesh Lab would ask you is never shown during such a run. It counts as answered with Cancel, and the agent is told what the question was.

## The commands

For whoever writes a script, or wonders what the agent does. `help` gives each command's arguments.

| Command | What it does |
|---|---|
| **help** | Lists the commands and the jobs that are done only in the window, or tells all about one command. |
| **editor.status** | Says whether the editor is free, what is open, unsaved and selected. |
| **guide.read** | Gives a page of this guide. |
| **window.open** | Opens a tab for you, with a model selected. |
| **models.find** | Lists the models of a folder and the recipe that takes each. |
| **model.inspect** | Says what a model is made of. |
| **model.validate** | Checks models against the requirements of their recipe. |
| **prepare.recipes** | Lists the project's recipes. |
| **prepare.preview** | Says what Prepare would change, and which files it would write. |
| **prepare.apply** | Carries out a preview. The only command that writes files of the project. |

In C# a command is one line, on the editor's main thread. The answer is JSON:

```csharp
string answer = SashaRX.UnityMeshLab.MeshLabAgent.Run("model.validate", "{\"models\": [\"Assets/Props\"]}");
```

One that takes longer answers with `"state": "running"` and a `run`: ask with `MeshLabAgent.Status(run)`, stop it with `MeshLabAgent.Cancel(run)`.

Without an open editor, for a build server:

```
Unity -batchmode -projectPath <project> -executeMethod SashaRX.UnityMeshLab.MeshLabAgent.RunBatch -meshLabCommand model.validate -meshLabArguments arguments.json -meshLabAnswer answer.json
```

Both files are looked for in the Unity project's folder: give full paths when you start Unity from elsewhere. Leave `-quit` out, the command is refused with it: the editor closes by itself. It ends with the code 0 when everything was done, 1 when not all of it was, 2 when the command was refused.

### In the Unity CLI

With the package Pipeline 1.0.0 or later in the project, the same commands are in the CLI's list, in the group `meshlab`, with `_` for the dot. **help** is `describe` there. Run them in the project's folder, with Unity open:

```
unity command meshlab model_validate --models "Assets/Props;Assets/Rocks"
unity command meshlab prepare_preview --models Assets/Props --with "LOD;Collision"
unity command meshlab prepare_apply --preview 20261224-101500-1 --confirm
```

A list is one value, its items separated by `;`. A call waits until the command is done, 600 seconds at most: `--timeout` sets another time. When the time is over the work goes on in Unity. `wait` waits for it again, `status` says how it stands, `cancel` stops it. The CLI makes one call at a time: while one waits, `status` and `cancel` are not answered. **Ctrl+C** in the call that started the work stops it; in `wait` it only ends the waiting. `prepare_apply` does nothing without `--confirm`, since it overwrites files.

## If something is off

- **The agent does not know Mesh Lab.** Look in **Edit > Project Settings > Mesh Lab > AI Agents** whether its instructions are in the project. Start a new chat after you add them. When the Unity project is in a subfolder of its repository, start the agent in the Unity project's folder, or copy the two folders to the root of the repository.
- **"The instructions in the project are not this version's."** Mesh Lab was updated. Press **Add Agent Instructions** once more.
- **The agent says it cannot reach the editor.** Unity must be open with this project, and the Unity CLI or the MCP server connected. The agent's own help says how to connect one.
- **The agent is refused because something runs.** Look at the bottom of the Mesh Lab window. When your work there is done, ask again.
- **"No recipe" for a model.** No recipe of the project takes it, see [Project Settings](settings.md). The agent can name a recipe for one run.
