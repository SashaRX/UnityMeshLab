# Mesh Lab guide

How to use Mesh Lab, written for the person who works with it. The same pages open inside Unity: press **Guide** at the top of the Mesh Lab window, and the page about the open tab stands beside it.

[Русская версия](../ru/README.md)

## Start here

- [First steps in Mesh Lab](lessons/first-steps.md): a five-minute lesson. Inside Unity it points at each control and waits for you.
- [The window](window.md): the tabs, the canvas, saving, work in flight.
- [Whole jobs](jobs.md): which tabs a model goes through, in what order, and where you save.
- [When something does not work](trouble.md)
- [Words](words.md): what the terms on the tabs mean.

## Work on one model

The tabs of the group **Model**, in the order the work is usually done.

| Page | What it is for | Lesson |
|---|---|---|
| [Cleanup](cleanup.md) | Check a model and fix it | [8 min](lessons/cleanup.md) |
| [reStruct](restruct.md) | Change what is inside an FBX: pivots, names, parts | [5 min](lessons/restruct.md) |
| [LOD Gen](lod-gen.md) | Make lighter copies for the distance | [7 min](lessons/lod-gen.md) |
| [UV2 Transfer](uv2-transfer.md) | Make lightmap UVs, the same for all LODs | [7 min](lessons/uv2-transfer.md) |
| [Collision](collision.md) | Make a simple shape for physics | [6 min](lessons/collision.md) |
| [LOD Setup](lod-setup.md) | Set when each LOD level is shown, and what is in it | [7 min](lessons/lod-setup.md) |
| [Prepare](prepare.md) | Bring many models to one standard | [6 min](lessons/prepare.md) |

## What lies on the surface

The tabs of the group **Surface**.

| Page | What it is for | Lesson |
|---|---|---|
| [Baking](baking.md) | Bake shading or colour into vertices or a texture | [5 min](lessons/baking.md) |
| [Remesh & Bake](remesh-bake.md) | Make one light mesh out of a heavy model | [8 min](lessons/remesh-bake.md) |
| [Foliage Normals](foliage-normals.md) | Light the leaves of a plant softly | [6 min](lessons/foliage-normals.md) |
| [Texture Packer](texture-packer.md) | Pack grey maps into the channels of one texture | [5 min](lessons/texture-packer.md) |

## A whole level

The tabs of the group **Level**.

| Page | What it is for | Lesson |
|---|---|---|
| [Light Probes](light-probes.md) | Place the probes that light what moves | [10 min](lessons/light-probes.md) |
| [Visibility](visibility.md) | Find what the player never sees | [10 min](lessons/visibility.md) |

## For the whole project

- [Project Settings and menus](settings.md): which tabs are shown, how files are saved, the recipes of Prepare, the scene rules.
- [AI agents](agents.md): let Codex, Claude Code or a script check and prepare models for you.

## For the work on Mesh Lab itself

- [Diagnostics](diagnostics.md): write a UV2 run to files for a report of a fault, compare settings and methods, filter the log. The tab shows while **Show Debug UI** is on, and has no lesson.
