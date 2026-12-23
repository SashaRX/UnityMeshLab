# Naming conventions

Names of packages, assemblies, files and menus. What is fixed for this repository (package ID, namespace, assemblies) is in `repo-conventions/SKILL.md`, which wins where the two differ.

## Package ID

`com.sasharx.<package>`: all lowercase, no underscores, the last segment is the repository's name in lowercase (`com.sasharx.unitymeshlab`). Package IDs, paths and `raw.githubusercontent.com` URLs are case-sensitive on Linux.

## Namespace

`SashaRX.<Package>`, PascalCase, two segments. A bare one-word namespace collides with type names. Sub-namespaces are used only where a second assembly needs its own (`SashaRX.UnityMeshLab.Tests`); here every editor assembly shares the root namespace.

## Asmdef

The file name without `.asmdef` equals the `name` field. `rootNamespace` equals the namespace of the files under it. The role is a suffix: `.Editor`, `.Tests.Editor`, or the library's own name (`.Core`, `.Probes`).

## Files

- PascalCase for folders and files with C# code. The file is named after its main type (`UvToolHub.cs`).
- A partial class is split by subject: `CollisionMeshTool.Parts.cs`, `CollisionMeshTool.Preview.cs`.
- A tab ends in `Tool`, a window in `Window`, a test fixture in `Tests`. Interfaces begin with `I` (`IUvTool`).
- Types of a domain carry its prefix where the domain is an assembly: `Probe…`, `Visibility…`; the interface layer: `Ui…`.
- A folder that Unity must not import ends in `~` (`Documentation~`, `Tools~`, `Native~`) and has no `.meta` files inside.

## Models and assets

`Name_LOD{N}`, `Name_COL`, `Name_COL_Hull{N}`, `ModelName_uv2data.asset`. Code reads such names only through `Editor/Core/Mesh/MeshNaming.cs`.

## Menus and paths

- `Tools/Mesh Lab/<Action>` or `Tools/Mesh Lab/<Subject>/<Action>`; developer commands: `Tools/Mesh Lab/Diagnostics/<Action>`; actions on selected assets: `Assets/Mesh Lab/<Action>`.
- Asset paths in code use forward slashes on every system.
