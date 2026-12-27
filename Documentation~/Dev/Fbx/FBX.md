# FBX

How Mesh Lab writes FBX files, and what a change to that code must not break. Sections 1 to 8 are the rules of an FBX of
a game model, whoever writes it. Code comments and log messages name them by section and row ("see §5.5"), so **sections
1 to 8 and the order of their rows stay as they are**, and a new rule goes at the end of its table.

Everything here is under `Editor/Assets/` unless said otherwise, and is compiled only with the FBX Exporter package in
the project (`LIGHTMAP_UV_TOOL_FBX_EXPORTER`).

## How a file is written

A save edits the file's own document through Autodesk's FBX SDK. It does not export the model again. An export through
Unity rebuilds everything from Unity's meshes: quads and n-gons become triangles, points are split at every seam,
colours fall to 8 bits, smoothing and properties are lost. An edit leaves all of that as it was and changes only what
the user changed.

| What is written | Code |
|---|---|
| The document: load a copy, save it with the source's FBX version in the project's format | `FbxSourceDocument` in `FbxDocumentEdit.cs`, `FbxWriteSettings` |
| UV sets, vertex colours, normals, tangents, corner by corner | `FbxChannelWrite` |
| Which Unity vertex a corner became | `FbxCornerMatch`, from a throwaway import (`FbxTempImport`, `FbxTempFolder`, `FbxImportCache`) |
| Generated LODs, collision, edited faces, welds, merges, splits, materials, pivots, LOD0 names | `FbxStructureWrite` (the plan), `FbxStructureEdit` (the SDK half) |
| Geometry made in Unity, back in the file's space | `FbxSpaceFit`, `FbxMeshData`; polygons copied from the file value for value: `FbxPolygonCopy` |
| Edits the SDK's C# wrapper cannot express: local polygon splits, smoothing, cleanup | `FbxPolygonSplit`, `FbxPolygonSplitFile` (the binary file's records) |
| Whether a UV of a working mesh is an edit | `FbxUvCompare`, from the same import |
| Names of UV sets, whether a mesh has smoothing | `FbxUvSetNames`, read from the file: the wrapper exposes neither |
| Geometry faults and what a game model does not take | `FbxGeometryCleanup`, `FbxSceneCleanup`, on the records, nothing exported again |
| Names, hierarchy, scale, pivots of nodes (reStruct) | `FbxNodeRename`, `FbxNodeAlign`, `FbxNodeScale`, `FbxModelScale`, with `FileIdRebind` for the scenes and prefabs |
| Collision placed at the root | `FbxCollisionPlacement` (in the file), `Editor/Mesh/CollisionRootPlacement.cs` (on import, from the sidecar) |
| The replacement of the file, the import, the relink | `FbxExport.ReplaceAtomicallySteps`, `ModelImportBatch` |
| What the next import of a model must do | `ImportMarks`, read by `Editor/Uv2AssetPostprocessor.cs` |
| `_uv2data.asset` | `SidecarStore` |
| Which files, which question, which fallback | `MeshAssetOperations.ExportFbx` |

Two ways still build a file from Unity's meshes, through the one call of `ModelExporter.ExportObjects` in
`FbxExport.ExportFile`: new geometry (Remesh & Bake, `WriteModelResultSteps`), which has no source polygons to keep, and
the **rebuild**, offered in a dialog when the document edit refuses a file. The rebuild normalises the hierarchy,
triangulates, splits points at seams, writes 8-bit colours, warns of the quads and n-gons lost and keeps a backup under
`Library/MeshLab/`. After it the importer's remaps of materials named `Lit` or `No Name` go, leftovers of collision
nodes, except one whose material the model shows (`FbxExport.IsStrayRemap`). A save that asks nothing (batch, Prepare)
never rebuilds. The dialog has a third answer, **Save channels only** (`FbxChannelWrite.ChannelsOnly`): the UV sets and
the vertex colours go into the file as an edit, the refused structure and the normals do not, and the rest of the file
stays as it was.

### The save of the footer

**Overwrite FBX** and **Export New FBX** stand at the foot of the sidebar on every tab with the canvas
(`UvToolHub.Footer.cs`). A tab with results of its own implements `IUvToolFbxExport` and picks what they save: Baking
(the chosen UV channel or the vertex colours), Collision (staged sidecars and the collision), Foliage Normals (normals
and tangents of the chosen submeshes), LOD Setup (its quick checks, then the full save). Any other tab takes the full
save, `FbxExportIntent.All`: one load, the channels and the structure together, one write. A tab never falls back to
another tab's meshes and never writes a file by a way of its own. The line over the buttons says what a save writes, and
why it is off: the tab's words come through `IUvToolSave`. A tab whose save is another one draws it beside its result
and has no foot (`IUvToolOwnSave`): Remesh & Bake, which writes a new model or replaces the source file.

The full save takes every mesh that holds a new UV2, ticked for the run or not: a save releases the working meshes, and
one left out would be lost. It renames, moves and normalises nothing in the file, but for the names that item 21 of
section 12 speaks of. LOD Setup's **Normalize** works on the object in the scene; a file's hierarchy is normalised only
by the rebuild.

It first finds the files with nothing to write and leaves them out, asks one question for all the rest
(`FbxOverwritePrompt`, with what changes in each file in the words of `FbxSaveChanges`), writes every file and then
imports them together. When the save stops before that import (Cancel, an error), the files already written are put
back.

Saving a scene or a prefab is no export. `FbxSceneSaveGuard` puts the imported FBX meshes into what Unity saves and gives
the open editor its edits back afterwards. An edit that was not saved into the FBX lives in the open session only.

## 1. Materials

| Rule | Why |
|---|---|
| The class is `FbxSurfacePhong`, not Lambert or a generic material | 3ds Max maps Phong to its physical material's base colour; from Lambert it loses the texture link |
| The diffuse colour carries an `FbxFileTexture`, not a colour alone, where the material has a texture | Without it Unity shows the material untextured |
| The texture has both its absolute and its relative file name | An absolute path is broken on every other machine |
| A material is named after the project's `.mat` | Prepare's Materials step finds the `.mat` by the slot's name |
| **No placeholder materials** (`Lit`, `Default`, an empty slot) | Unity lists them as `None (Material)` among the remapped materials |
| No material element with mapping `eNone` on layer 0 | Max reads layer 0 first and takes `eNone` for "no material" |
| The texture object is named after its file | Max renames others to a generic channel label |
| `SetShadingMode(eTextureShading)` on every node with materials | Without it the mesh renders untextured |

## 2. Triangulation

| Rule | Why |
|---|---|
| Never triangulate a skinned or blend-shaped mesh | It reorders the points a deformer refers to by index |
| A material element that is per polygon stays per polygon | Collapsed to "all the same" Unity sees no material |
| No degenerate polygons: collinear points, a point twice in a polygon, fewer than three corners | Black flicker and lightmap artefacts |
| A mesh with smoothing keeps its edges in step with its polygons | Max reads the smoothing from the edges |

## 3. Layers: UV, colours, normals, tangents

| Rule | Why |
|---|---|
| **Never clamp UV0** | It destroys tiled textures |
| The lightmap UV lies in `[0, 1]` | Outside it the lightmap is wrong; Validate checks it |
| No gap in the UV sets | Unity renumbers the sets on import: UV3 without UV2 becomes UV2. A channel that would leave a gap is not written: the editor asks whether to save the rest without it, batch mode refuses the save |
| No empty layer element | Unity and Max warn of an invalid index table |
| An element's array fits its mapping: one value per point, per corner, per polygon, or one | Readers fill the gap with anything |
| A texture's `UVSet` is the name of the mesh's UV set 0 | Max finds the set by its name |
| **`_COL` meshes carry no UVs and no colours** | They are never rendered |
| One colour layer, on layer 0 | Unity reads only layer 0; Max shows the others as unnamed map channels |
| Normals are per corner where the mesh has smoothing; without it, per point when each point has one normal | Max reads the two cases differently. A hard edge cannot be held per point and stays per corner (`FbxLayerChannels.WriteNormals`) |

## 4. Vertex colours

| Rule | Why |
|---|---|
| A shader that reads the colour needs a colour layer in the file | The mesh has no value to give it, and what it reads instead can turn the surface black |
| Written values lie in `[0, 1]` | Nothing validates them later. Stored ones the save does not change stay as they are |
| One colour layer, on layer 0 | See section 3 |

## 5. Nodes and hierarchy

| Rule | Why |
|---|---|
| A null node (a dummy, a pivot, a hinge's anchor) is legitimate: do not rename or strip one that is used | A prefab finds the anchor by its name |
| A skeleton only with a skin | Bones with no skin are weight |
| No cameras, lights, patches or IK effectors | A game model has no use for them; Prepare's Scene Cleanup takes cameras and lights out |
| Collision meshes carry the `_COL` suffix | `MeshNaming` finds them by it |
| **No generic mesh names** (`Scene`, `Geometry`, `Default`, empty): a mesh is named as its node | Max resets mesh names to `Scene`; Unity needs a stable name to keep the mesh's ID |
| No empty leaf dummies | Left behind by edits; Scene Cleanup takes them out unless something uses them or an animation moves them |
| Hidden nodes are collision or nothing | A hidden render mesh is a forgotten one |

## 6. Skin

| Rule | Why |
|---|---|
| **Never reorder or remove control points** of a mesh with a deformer | The clusters hold point indices |
| Every bone a cluster names is in the scene | A missing one breaks the mesh |
| Scaling on bones and their parents stays as authored | The bind pose was computed against it |
| No geometric transform on a skinned mesh | It is not passed to children and breaks the rig |
| A blend shape has as many points as its base | Else the shape is broken |

## 7. Scene

| Rule | Why |
|---|---|
| The document info stays filled | An empty one is the mark of a tool that dropped metadata |
| Metres, with scale 1 on import | A Scale Factor of 0.01 gets in the way of physics, prefab overrides, lightmap scale and batching |
| A unit conversion is baked into the points | The SDK puts it on the first node instead |
| **Media are never embedded** | Unity extracts embedded textures again on every import |
| No animation stack on a static mesh | Max adds an empty "Take 001" |
| No points no polygon uses | They push the bounds outwards |
| No degenerate polygons | See section 2 |
| No node with a mirroring scale | Its normals point inwards: the mesh looks transparent from the front |

## 8. Naming

| Rule | Why |
|---|---|
| ASCII only in node, mesh, material and texture names | Other alphabets break asset bundles and Addressables |
| None of `< > : " / \ \| ? *` | They cannot be in a path |
| No control characters, no space or dot at either end | Path and serialisation errors |
| No texture path that exists on one machine only | A dangling reference on every other machine |

## 9. What not to send an FBX through

- **MeshLab, the desktop program** (meshlab.net, no relation to this package). Its FBX writer drops the document info,
  leaves unused points and polygons without area, strips materials, breaks skins and animation and resets mesh names.
- **Unity's FBX Exporter in a circle** (export, import, export). Each round quantises animation curves, adds custom
  properties, may drop vertex colours and triangulates.

## 10. Unity's warnings and the rule behind them

| In Unity | Rule |
|---|---|
| "Skinned mesh VBO size does not match skin data" | Section 6: points reordered, a bone missing, or a bone's scale changed |
| "Invalid UV index table", "[LayerElement] Bad number of elements in array" | Section 3: an array that does not fit its mapping |
| A pink material | Section 1 |
| A Scale Factor of 0.01 | Section 7: units |
| A black mesh under a shader that reads the colour | Section 4: the file may have no colour layer |
| A mesh transparent from the front | Section 7: a mirroring scale |

## 11. Units, axes and the root

Settled on 5 October 2026 (Unity 6000.2.6f2, FBX Exporter 5.1.5, SDK 5.1.1) for a **normalised** file, one whose nodes
carry no transform:

- The physical size and orientation are what Unity showed. The original root's pivot is the origin.
- Rotation, scale and the shear a parent adds are baked into the points. Every node has translation 0, rotation 0, scale
  1 (3ds Max shows the last as 100%).
- Metres and the SDK's Max axes (Z up). Points are converted, not the unit's label alone. In Max, set the System Units
  to metres; the Display Units change nothing.
- Unity's exporter mirrors X and its importer mirrors Z: the copy is turned to meet that, else the file comes back
  turned by 180 degrees.
- The import has file units on, scale 1 and Bake Axis Conversion on.
- A skinned mesh is refused: its bind poses would need a normalisation of their own.

Who writes such a file today: Remesh & Bake, when it overwrites its source or saves a welded result with Normalize
transform on (`RemeshExporter`, `FbxExport.ConvertNormalizedFile`, which throws when a node still has a transform). The
rebuild bakes the transforms too, but its file keeps the exporter's centimetres and axes. A document edit changes no
unit and no axis.

Prepare's Fix changes the unit alone (`FbxUnits`, the recipe's Convert to Metres): every length in the file's own records is
divided (`FbxPolygonSplitFile.ConvertToMetres`: points, shapes, places and pivots, the skin's and the bind pose's matrices, the
curves that move a node, cameras and lights), and nothing is baked, turned or exported again. So the import, which multiplied
by the unit before, comes out the same with the same IDs. Before the file is replaced both versions are imported and compared; a
difference leaves the file as it was. The clips are compared key by key, uncompressed, and with the animation imported for the
trial where the model leaves it out. When the converted file does not import, or not with the same clips, the original is put
back. A camera's near and far planes are divided twice: Unity's import counts the file's unit into
them twice (value × unit² / 100, the unit in centimetres; measured on five units), so in another program they stand nearer than
they did. The comparison is made without Mesh Compression, which rounds the normals anew at the
import. Points are multiplied as floats, the way Unity's import does it; where Unity still numbers the vertices anew, the
model passes if every face is found again and nothing keeps data by vertex number. A text or pre-2011 file, a constraint, a point cache and a model with Convert Units off
are refused, and so is a model whose `.meta` holds another tool's hash of the file. An import into a live 3ds Max was never checked: its batch start hung on the day.

## 12. What a write must not break

Read this before changing any code that writes an FBX.

**One path.**

1. No second writer. A new kind of change is a field of `FbxStructurePlan`, a channel of `FbxExportIntent` or an edit of
   `FbxNodeRename`. Nothing outside `FbxExport` calls `ModelExporter`.
2. A save touches only what its intent names. Never pass `All` for a change of one channel: it carries unrelated edits
   into the file. A save of single channels (`FbxExport.WriteChannels`) takes the UV, colour, normal and tangent flags;
   an intent that also names `Materials`, `Collision`, `Hierarchy` or `LodGroup` is refused in the log.
3. The file is replaced whole or not at all: written to `<file>.tmp`, its header checked, swapped in. The `.meta`
   survives byte for byte, and with it the GUID; import settings the user applies while the file is written stay. A
   failure after the swap is a `PostCommitException` that says what is left to do by hand; it is never reported as "not
   written". A save stopped before the swap leaves the old file, no `.tmp` and none of the maps it made.
4. The answer is an `FbxWriteOutcome`. A caller that keeps records of the file (the sidecar) follows
   `WrittenUnconfigured` as it follows `Written`.

**The document.**

5. The SDK loads on a worker, a copy and never the original, and edits and writes the document there
   (`FbxSourceDocument.Work`, `SaveAtomicSteps`); the swap is on the main thread. The editor is free until then: what
   must still hold, above all that the file is the one read, is checked again right before the swap (`BeforeReplace`).
   Unity's import and the exporter's call are the steps that cannot be split (`Tools~/main_thread_holds.txt`).
6. The FBX version of the source is kept; older than 7.1 becomes 7.1, the oldest the SDK writes. The format is the
   project's (Project Settings ▸ Mesh Lab ▸ Saving ▸ **FBX Format**; Binary by default).
7. Only a corner whose value changed is written. Others keep their stored doubles bit for bit, and a set stays per
   control point where the change allows it.
8. A new value is shared only between corners of one control point, so overlapping or mirrored shells are never welded
   by the next program.
9. UV values of one point nearer than 0.002 get points of their own (`PreserveSmallUvSeams`): Unity joins them even with
   welding and compression off, and a tight lightmap seam is gone.
10. Quads and n-gons stay, except one that a new seam or a hard edge crosses: it is cut along the triangles Unity's
    import cut it into, never along a guessed diagonal. A mesh written whole keeps the polygons Unity still shows as the
    file has them. N-gons always come into Unity as triangles. A quad of a Keep Quads import with two neighbouring
    corners at one place shows a triangle and is written as a quad, on four points: a triangle in its place would be a
    submesh of its own on the next import.
11. The exporter gets quads only from a mesh imported with Keep Quads, so a rebuild turns it on and leaves it on.
12. Colours are read and written on layer 0 only. Normals and tangents are written only where the importer reads them
    from the file: under Calculate, Unity would overwrite them.
13. A mesh written whole gets a smoothing layer from its normals (`SmoothFromNormals`), so a modelling program keeps its
    hard edges.
14. Geometry goes back to the file's space through the map fitted to the import (`FbxSpaceFit`), never through assumed
    units and axes.
15. Embedded media are extracted to `<file>.fbm`, in folders named by their content, and imported before the FBX is
    replaced. An existing map is never overwritten, only image and video files are extracted, and what a write that
    failed, or was stopped or put back before its import, created is removed again. A path of another platform keeps its
    spelling.

**The import.**

16. UV1 written means Generate Lightmap UVs off, or Unity replaces it on the next import. That holds for the whole
    model: every other mesh's generated UV1 is written too, or the save is refused. What a new UV2 turned off in the
    import settings is remembered until a write puts the UV2 into the file (`UvTransferInputPreparation.Remember`).
17. The marks for the next import (skip the sidecar, a raw read) are files under `Library/MeshLab/ImportMarks`: with
    Parallel Import the postprocessor runs in another process, where a static set is empty. Without sidecars nobody
    takes a mark: whoever gives one takes it back.
18. `Uv2AssetPostprocessor` is a postprocessor only with the define `MESHLAB_SIDECAR_IMPORT`, which comes with Sidecar
    UV2 Mode (`PostprocessorDefineManager`): Unity reimports every model of a project as a class with a method for models
    comes or goes, so installing Mesh Lab must bring none (`ModelImportStepTests`). Raising its `GetVersion` does the
    same in every project with sidecars. At most once a release. Its name and assembly are part of what Unity compares:
    leave them. Its order (10000) is after Bakery's, so the sidecar's UV2 wins.
19. Sidecar UV2 Mode on: the sidecar is replayed on every import. Off: the UV2 is put on the imported meshes once, right
    after the import, on the main thread (`Uv2ForOneImport`); it is in the editor's memory and not in Unity's import
    cache. UV2 stays in the sidecar after an overwrite, since Bakery may unwrap the model again. A new FBX
    written over an earlier one shows its own UV1, not that of the sidecar left there, unless a mesh gets from the
    sidecar a UV1 that the file does not have, or another channel alone (its AO): an import takes a sidecar whole or not.

**The hierarchy.**

20. Unity numbers a model's objects by their place in the hierarchy. A node renamed, moved or removed changes the IDs of
    itself and of what is under it, and every scene, prefab and asset that uses them loses them. Such a change goes
    through `FbxNodeRename`, which keeps the mesh IDs and rebinds the project's files, copies each file to
    `Library/MeshLab/Backups/` first (`FileBackup`, the newest 30) and refuses a project that does not save as text.
21. An LOD's source with no suffix takes `_LOD0` in the same write as its levels, and its uses are rebound with it.
22. Collision goes in as `{key}_COL`, or a `{key}_COL` node with `{key}_COL_Hull{N}` under it, beside its source:
    positions, triangles, normals, nothing else.
23. A collision node's offset is baked into the mesh only after a trial import has shown the surface where it was
    (`FbxCollisionPlacement`), and the objects that use the mesh are kept in place (`CollisionConsumers`).
24. A save may give a mesh other submeshes than it had: with Keep Quads the first triangle of a material is a submesh
    of its own. The objects with materials of their own keep each on the faces it was on (`MaterialSlotConsumers`):
    the prefabs after the import, the scenes' objects at the end of the save, when each shows the mesh it keeps. An
    object that still shows a working copy keeps the copy's materials (`FbxSceneSaveGuard` puts them on the file's
    submeshes for a scene's save). Only a mesh whose submeshes changed in number or kind is followed, and only with
    Keep Quads. A submesh is known by its material, where two slots have one by its faces, and where those moved too
    the lists stay as they are unless the mesh has a submesh more. The relink of such a save gives these objects the
    mesh alone; everywhere else `FbxExport.ShowImported` gives them the model's materials with it. Not covered: a
    write whose import failed. The next save finds the new submeshes already in the file and moves nothing.

**The passes of the asset database.**

25. Every call that changes a file of the project (an import, a deletion, a new folder) ends in a refresh of its own, and
    in a large project a refresh with nothing to import holds the editor for over half a second. A save has two: the
    tagged copy's import, and the written file's, in which the copy goes too (`ModelImportPass`, `FbxTempFolder`). The
    copy's folder is made on disk and comes in with the copy.
26. Whether a UV of a working mesh is an edit is read from the tagged copy (`FbxUvCompare`). An untagged copy is imported
    for that only where the tags cannot tell: a value within 0.004 of the file's that is not equal to it, which may be
    two that Unity joined (rule 9); lightmap UVs that Unity generates, which are in no file; a UV of the import that the
    file has no set for, or whose values are not the file's, which a postprocessor of the project may make on every
    import; and faces on one another that differ in that UV and not in UV0. A model with Mesh Compression is never asked
    of the tags: Unity rounds all UV sets of a mesh by one range, and the tags, one of them, widen it. Which corners of
    an edited UV are written is asked of the tagged copy too, not of the file, whose values the postprocessor changed;
    of the file only where the untagged copy shows others than the tagged one.
27. One model is imported in the editor's own process, also with Parallel Import on: the editor waits for the import
    worker either way. Several models go to the workers together.

**Refusing.** A write that cannot prove its result refuses the file before anything is written and names the node. What
it refuses, so that nobody "fixes" one of these into a silent guess:

- Channels: a corner with no vertex or with two; a new UV set with a corner unmatched; a gap in the UV sets, unless the
  user agrees to save the rest without that channel; one mesh instanced and edited in two ways; meshes that import under
  one name; normals changed or removed while the tangents are not handled with them.
- Structure: a source with a skin, blend shapes or an animated transform; a source that is the file's only top node
  (Unity takes it for the model's root) unless Preserve Hierarchy is on; geometry that leaves the plane of a flat mesh,
  where the plane does not tell the map; a generated LOD whose source cannot be told; a new node that would not stand
  where its source does; a node that would go with foreign children under it; an import that is no affine image of the
  file's control points; a mesh written whole that lacks a UV set before one it has, which would renumber them; an LOD
  whose name would not group with its source's.
- Materials: one that is no asset or has no slot in the file; two renderers of one node with different materials; a file
  written outside the project, which has no importer to remap them; a renderer with fewer materials than the import gives
  it; the file's own material put back in one slot while the importer remaps its name.

The structure and material cases, meshes that import under one name, and the normals and tangents are an
`FbxStructureRefusalException`; the other channel cases a `CornerPairingException` or a plain `InvalidOperationException`
of `FbxChannelWrite`. The code is the full list.

**Tests** (all in `Tests/Editor/`): `FbxChannelWriteTests`, `FbxStructureWriteTests`, `FbxKeepTopologyTests`,
`FbxPolygonSplitFileTests`, `FbxWriteSettingsTests` (format, media), `FbxExportTests` (atomic write, normalised files),
`ImportMarksTests`, `FbxNodeRenameTests`, `FbxNodeReparentTests`, `FileIdRebindTextTests`, `FbxCollisionPlacementTests`,
`CollisionRootPlacementTests`, `MeshMergeFbxTests`, `MeshSplitFbxTests`, `LodSaveSourceRenameTests`,
`FbxGeometryCleanupTests`, `FbxSceneCleanupTests`, `FoliageFbxExportTests`, `ToolAssetSaveTests`. A change to the
channel write is also run on a real model: `MESHLAB_FBX_KAMAZ` names the FBX of the tests that take one.

## 13. Why the corner tags have two digits

To find which vertex a corner became, a copy of the file is imported with each corner's number in a spare UV set. A mesh
with all eight sets lends its last one.

On 9 October 2026 a vehicle's LOD0 of 33,744 corners could not be saved with Mesh Compression on: the number went into
one component, and the import returned it with an error of up to 0.0039, over the guard of 0.002 of the time. The tag
was `(corner, -(mesh + 1))`. A beam of 132 corners in the tests had never shown it.

Now the number is two digits of base 4096, `(corner % 4096, -(mesh * 4096 + corner / 4096 + 1))`. Each component spans
4095 at most whatever the corner count, and is read within 0.125 of an integer. The format holds 4096 meshes and fewer
than 2^24 corners a mesh; a larger document is refused before the save. A tag that is not finite, not near an integer or
outside the mesh's corner count refuses the write too.

Checked that day in Unity 6000.2.6f2 on a grid of 36,864 corners and on the vehicle's 15 LOD meshes (63,658 corners) at
compression Off, Low and Medium. At High the vehicle was still refused: one corner of its LOD0 had no matching face,
which is a fault of the match and not of the tag. Do not loosen the match to get past it.

Today a compressed model's tags are read from a second, uncompressed import of the same copy, and its positions and
channels from the compressed one, which the working meshes share. Where the two imports differ in their vertices the
tags come from the compressed one, so the two digits are still what holds them.
