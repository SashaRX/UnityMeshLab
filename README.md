# Mesh Lab

A Unity editor window that takes a model from a raw FBX to a game-ready asset: lightmap UVs, LOD levels, colliders, baked shading and textures, checks and fixes, the prefab. It also works on whole levels: light probes and what the player never sees.

[Русская версия](README.ru.md) · [Guide](Documentation~/Guide/en/README.md) · [Changelog](CHANGELOG.md)

## Who it is for

Artists and technical artists who prepare models and levels in Unity 6. No scripting is needed: everything is done in one window, and the result is written back into the model's own FBX, a new FBX, a prefab or a texture.

## Install

1. In Unity open **Window > Package Manager**.
2. Press **+**, then **Install package from git URL…**
3. Paste:

```text
https://github.com/SashaRX/UnityMeshLab.git#upm
```

You need Unity 6 (6000.0) or newer. The [FBX Exporter](https://docs.unity3d.com/Packages/com.unity.formats.fbx@latest) package is installed along with it. Windows x64, Linux x64 and macOS are supported; on macOS ray queries run without the Embree library, so baking and visibility take longer.

To update, press **Update** on the package in the Package Manager.

## First steps

1. Open **Tools > Mesh Lab > Open Mesh Lab**.
2. Select a model in the **Hierarchy**.
3. Press **Guide** at the top of the window and take the five-minute lesson. It points at each control and waits for you.

The **Start** tab lists every job with the tab that does it.

## What it does

**Model: one model and its FBX**

| Tab | What you get |
|---|---|
| [Cleanup](Documentation~/Guide/en/cleanup.md) | What is wrong with a model (LOD levels, colliders, meshes, materials, import settings), fixed a row at a time. |
| [reStruct](Documentation~/Guide/en/restruct.md) | The inside of an FBX changed without a 3D editor: pivots, names, hierarchy, splitting, merging and extracting objects. Prefabs and open scenes that use the model follow the change. |
| [LOD Gen](Documentation~/Guide/en/lod-gen.md) | Simpler copies of a mesh for the distance, with silhouettes, sharp edges and UV seams kept. |
| [UV2 Transfer](Documentation~/Guide/en/uv2-transfer.md) | One lightmap layout for every LOD level, made from the texture UVs of LOD0, so a single bake fits them all. |
| [Collision](Documentation~/Guide/en/collision.md) | Colliders made for each part of a model in the way that suits it. |
| [LOD Setup](Documentation~/Guide/en/lod-setup.md) | The LODGroup in order: distances, which object is in which level, names, a check before the save. |
| [Prepare](Documentation~/Guide/en/prepare.md) | The project's whole chain of steps run over many models at once, by hand, at import or in batch mode. |

**Surface: what lies on a model**

| Tab | What you get |
|---|---|
| [Baking](Documentation~/Guide/en/baking.md) | Ambient occlusion and colour layers in vertex colours; occlusion or lighting in a texture. |
| [Remesh & Bake](Documentation~/Guide/en/remesh-bake.md) | One clean mesh made of a complex model, unwrapped, with the old textures baked onto it. |
| [Foliage Normals](Documentation~/Guide/en/foliage-normals.md) | Leaves lit as one soft volume. |
| [Texture Packer](Documentation~/Guide/en/texture-packer.md) | Grey maps packed into the channels of one texture. |

**Level: a whole scene**

| Tab | What you get |
|---|---|
| [Light Probes](Documentation~/Guide/en/light-probes.md) | Probes placed where the light changes, in rooms and in the open, and checked after a bake. |
| [Visibility](Documentation~/Guide/en/visibility.md) | The objects nobody can see from anywhere the player walks. |

## What happens to your files

- What a tab makes stands in the open scene first. Files change only when you press a button that says so.
- **Overwrite FBX** changes the model's own file. The new file is written in full before the old one is replaced, and Undo cannot bring the old one back: keep the project in version control.
- **Export New FBX** leaves the old file as it is.
- Long work runs in the background with progress and **Cancel**; Unity stays usable meanwhile.

## Documentation

- [Guide](Documentation~/Guide/en/README.md): a page and a lesson for each tab, whole jobs from start to end, the settings, the words. The same pages open inside the window.
- [Engineering notes](https://github.com/SashaRX/UnityMeshLab/tree/main/Documentation~/Dev): how it works inside, measurements, how to build and test it.
- [Changelog](CHANGELOG.md)

Found a fault or miss something? Open an [issue](https://github.com/SashaRX/UnityMeshLab/issues) with the version (Package Manager shows it) and the lines from the Console that begin with `[MeshLab]`.

## Licence

[MIT](LICENSE). The native libraries it ships are built from other people's open-source code; their names and licences are in [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md).
