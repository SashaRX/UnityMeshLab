# Mesh Lab

A Unity editor window that takes a model from a raw FBX to a game-ready asset: lightmap UVs, LOD levels, colliders, baked shading and textures, checks and fixes, the prefab. It also works on whole levels: light probes and what the player never sees.

[Русская версия](README.ru.md) · [Guide](Documentation~/Guide/en/README.md) · [Changelog](CHANGELOG.md)

![The Mesh Lab window: a barrel with its LOD levels in the LOD Gen tab, and beside it a lesson that frames the setting it is about](https://raw.githubusercontent.com/SashaRX/UnityMeshLab/main/Documentation~/Images/window-en.png)

## Who it is for

Artists and technical artists who prepare models and levels in Unity 6. No scripting is needed: everything is done in one window, and the result is written back into the model's own FBX, a new FBX, a prefab or a texture.

## Install

You need Unity 6 (6000.0) or newer, and [Git](https://git-scm.com/downloads) on the computer: Unity downloads the package with it. If you install Git only now, start Unity again.

1. In Unity open the Package Manager: **Window > Package Manager**, in newer versions **Window > Package Management > Package Manager**.
2. Press **+**, then **Install package from git URL…**
3. Paste:

```text
https://github.com/SashaRX/UnityMeshLab.git#upm
```

The [FBX Exporter](https://docs.unity3d.com/Packages/com.unity.formats.fbx@latest) package is installed along with it. Windows x64, Linux x64 and macOS are supported. On macOS Mesh Lab runs without the Embree library, so Baking, Remesh & Bake, Light Probes and Visibility take longer there.

To update, press **Update** on the package in the Package Manager.

## First steps

1. Open **Tools > Mesh Lab > Open Mesh Lab**. The first time, the window opens on the tab **Start**.
2. Press **Take the tour of the window**. The lesson takes five minutes, points at each control, waits for you and changes nothing in your project.
3. Go back to **Start**. It lists every job as a card; **Open** on the card opens the tab that does it.

Most tabs of **Model** and **Surface** work on the object you select in the **Hierarchy**: drag an FBX into a scene and click it there. **Guide** at the top of the window explains the tab you are in, in English or Russian.

## What it does

**Model: one model and its FBX**

| Tab | What you get |
|---|---|
| [Cleanup](Documentation~/Guide/en/cleanup.md) | What is wrong with a model (LOD levels, colliders, meshes, materials, import settings), fixed a row at a time. |
| [reStruct](Documentation~/Guide/en/restruct.md) | The inside of an FBX changed without a 3D editor: pivots, names, hierarchy, splitting, merging and extracting objects. Prefabs and open scenes that use the model follow the change. |
| [LOD Gen](Documentation~/Guide/en/lod-gen.md) | Simpler copies of a mesh for the distance, with silhouettes, sharp edges and UV seams kept. |
| [UV2 Transfer](Documentation~/Guide/en/uv2-transfer.md) | One lightmap layout for every LOD level, made from the texture UVs of LOD0, so that the baked light does not jump when the levels switch. |
| [Collision](Documentation~/Guide/en/collision.md) | Simple shapes for physics, made for each part of a model in the way that suits it, and the colliders that use them. |
| [LOD Setup](Documentation~/Guide/en/lod-setup.md) | The LODGroup in order: distances, which object is in which level, names, a check before the save. |
| [Prepare](Documentation~/Guide/en/prepare.md) | Many models brought to your project's standard in one run: checks, repairs, import settings, materials, colliders, a prefab. By hand, on the first import or in batch mode. |

**Surface: what lies on a model**

| Tab | What you get |
|---|---|
| [Baking](Documentation~/Guide/en/baking.md) | Ambient occlusion and colour layers in vertex colours; occlusion or lighting in a texture; colour variants of a model. |
| [Remesh & Bake](Documentation~/Guide/en/remesh-bake.md) | One clean mesh made of a complex model, unwrapped, with the old textures baked onto it. It is saved as a new model. |
| [Foliage Normals](Documentation~/Guide/en/foliage-normals.md) | Leaves lit as one soft volume. |
| [Texture Packer](Documentation~/Guide/en/texture-packer.md) | Grey maps packed into the channels of one texture. |

**Level: a whole scene**

| Tab | What you get |
|---|---|
| [Light Probes](Documentation~/Guide/en/light-probes.md) | Probes placed where the light changes, in rooms and in the open, and checked after a bake. |
| [Visibility](Documentation~/Guide/en/visibility.md) | The objects nobody can see from anywhere the player walks, to turn off or to leave out of prefabs. |

**With an AI agent**

Codex, Claude Code or a script can check models, show what would change and, with your consent, prepare them: [AI agents](Documentation~/Guide/en/agents.md). Mesh Lab opens no port of its own; the page says how an agent reaches the open editor.

## What happens to your files

- Most of what a tab makes is only in memory at first. Closing Unity, Play mode, a compiled script or Ctrl+Z can take it away, and saving the scene does not keep changed meshes: save them into the FBX after each tab. Colliders and LOD distances are kept by saving the scene (Ctrl+S).
- **Overwrite FBX** changes the model's own file. It asks first and lists the files. The new file is written in full before the old one is replaced, and Undo cannot bring the old one back: keep the project in version control.
- **Export New FBX** leaves the old file as it is.
- **Replace Source FBX…** in Remesh & Bake writes the new mesh over the original's file: the LODs, collision and animation in that file are gone. It asks first.
- Some buttons write files at once, and their tooltips say so. Examples are those of reStruct, which keeps a copy of every file it changed, **Fix in FBX…** and **Fix and Reimport…** in Cleanup, **Remove from FBX…** in Collision and **Apply** in Prepare.
- If the object is a copy of a prefab, **Fix** in the Scene row of Cleanup (and **Fix All** over it) and the names and levels in LOD Setup change the prefab at once, for every copy and without Undo. Choose **Instance** above the button to change only this object.
- UV2 Transfer turns off the import settings of the model that would change its mesh. It names them before the run and can put them back until the new UVs are saved into the FBX; after that they have to stay off.
- A model is prepared without a press only where a recipe of Prepare has **Run on First Import** on, which is off to begin with, or where an AI agent you gave access to the editor does it. Mesh Lab then copies the files first.
- Long work runs in the background with progress and **Cancel**; Unity stays usable meanwhile.

## Documentation

- [Guide](Documentation~/Guide/en/README.md): a page for each tab and a lesson for each tab of Model, Surface and Level, [whole jobs from start to end](Documentation~/Guide/en/jobs.md), the settings, the words. The same pages open inside the window.
- [The tools at a glance](https://github.com/SashaRX/UnityMeshLab/blob/main/Documentation~/Mesh-Lab-tools-RU-EN.pdf) (PDF, 31 pages, Russian and English side by side): every tab in short, what it is for, the short way through it and where the result is saved. Made from the guide of version 1.2.621.
- [Engineering notes](https://github.com/SashaRX/UnityMeshLab/tree/main/Documentation~/Dev): how it works inside and what was measured. To change the code, begin with [DEVELOPMENT](https://github.com/SashaRX/UnityMeshLab/blob/main/Documentation~/Dev/DEVELOPMENT.md).
- [Changelog](CHANGELOG.md)

Found a fault or miss something? Open an [issue](https://github.com/SashaRX/UnityMeshLab/issues) with the version (Package Manager shows it) and the lines from the Console that begin with `[MeshLab]`.

## Licence

[MIT](LICENSE). The native libraries it ships are built from other people's open-source code; their names and licences are in [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md).
