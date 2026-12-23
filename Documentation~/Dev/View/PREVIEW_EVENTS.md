# What updates the preview, and what it keeps

What the hub does to its UV canvas, its 3D view and its scene previews (Checker, UV islands, Lightmap: the list
**Scene preview** under the canvas) when the model, a mesh, a LOD or a file changes. How the views draw is in [VIEWPORT.md](VIEWPORT.md).

One rule decides everything here. The preview mode, the UV channel and the camera are the user's choices and survive
every event below. Meshes swapped in, materials, GPU textures and caches are derived from them and may be thrown away
at any time.

## How the hub notices

`UvToolHub.CollectCanvasEntries` runs before a frame is drawn and compares two values with the last frame's.

| Value | Moves when |
|---|---|
| `UvToolContext.PreviewCacheVersion` | The contents of a mesh the context holds changed |
| `PreviewContentKey` | Other entries or meshes are shown, or another source LOD or UV channel. In Lightmap mode also a renderer's lightmap index, its scale and offset, the texture, or its `updateCount` |

- **The version moved, or something that is not the model is shown:** the canvas's and the view's caches are dropped.
- **Only another LOD, or one mesh, of the same model is shown:** the caches stay, because they are keyed by mesh and
  the meshes did not change. The hub also keeps readable copies of every LOD ahead of time (`KeepModelMeshes`). A model
  past the limits of `MeshInspection.Keep` does not get this and drops its caches on a switch.
- After either, the chosen mode is applied again and the items are collected a second time, so the frame is drawn with
  the new materials and not the ones just released.
- **Nothing moved:** nothing is rebuilt.

Code that edits a mesh in place has to say so. The identity of the mesh does not change, so nothing else can tell. Use
`VertexChannels.RaiseChanged`: with one mesh it raises `Changed`, with a long list `ManyChanged` once. Both drop the
caches of the canvas, the view, the inspection and the topology preview, and the transfer's references to that mesh as
a source.

## Events

| Event | What happens | What to watch for |
|---|---|---|
| Transfer finished or repeated | The preview is taken off the renderers before the old result is released, then put back on the new one | The preferred channel comes back once the generated UV2 exists |
| Repack, weld, symmetry split, reset of working copies | `UvTransferWorkflow.PreservePreviewDuringMeshChange` puts each entry's own mesh on its filter first | No renderer may point at a mesh that is about to be destroyed |
| Make Lightmap UVs (the full pipeline and its auto-tune) | The preview stays off across all asynchronous stages; the winner's source atlas, its size and its transfers are restored together | Meshes of the attempts that lost are released |
| UV channel switched, or the channel is missing on what is shown | `OnPreviewChannelChanged`, `RestorePreferredChannel`, `EnsurePreviewChannel` | A temporary fallback never replaces the channel the user chose |
| Another LOD shown | As above; the previous LOD gets its own meshes and materials back | Camera, pan and zoom stay |
| Another model, a refresh of the context | `BeforeRefresh` (`PrepareModelSelection`) takes the previews off, resets the forced LOD and restores the working meshes; `OnMeshEntriesChanged` applies the mode again | A preview mesh must never be read as the model's own mesh |
| Renderers of a LODGroup replaced, the count the same | `RefreshLodStructure` compares the renderers slot by slot, not only their number | Runs in the Layout event only, and not while a tab is busy |
| Undo, Redo | A save in progress stops, previews and working meshes go back, the context is read again, the mode is applied | |
| Any write: save, Try UV2 on the Model, FBX export, vertex colours | `MeshAssetOperations.PreservePreviewDuringWrite`, a scope that nests. `BeforeWrite` takes the previews off, the outermost `WriteFinished` puts them back | No preview mesh or material reaches a file. A cancel, an early return and an exception also end the scope. A repaint during the write cannot put a preview back |
| A lightmap baked again | Seen through the content key | The scene preview is built from the context's mesh, not from `MeshFilter.sharedMesh`, which may be a preview |
| Bounds of the content change | `FrameIfRequested` updates the content's radius on every draw, and with it the zoom limits and the far plane | It does not move the camera. Only Frame, F, Fit and the mouse do |
| Window closed, scripts reloaded | The previews are taken off, the callbacks removed, everything derived is destroyed | |

## Traps

- **The preview scene has no lightmaps.** `PreviewRenderUtility` draws in a scene of its own whose lightmap list is
  empty. `MeshViewport3D` takes the real scene's list before `BeginPreview` and hands it to the UV layer.
- **One mesh, many renderers.** Textures of the UV layer are keyed by mesh and entry. Two instances of one mesh have
  different places in the atlas. The scale and offset are applied for the lightmap overlay only, not for the checker or
  an island highlight.
- **Previews on top of each other.** `PreviewMaterials.Original` finds the authored material below any stack of
  previews, also one of another Mesh Lab window. Material inspection, the FBX write and the tools that change slots go
  through it.
- **Order of taking off.** Swapped meshes first (`PreviewMeshSwaps.RestoreAll`), then checker, island colours and
  lightmap.
- **Prefab instances are slow.** One read or write of a prefab instance's modifications took about 100 ms on a level.
  `CheckerTexturePreview.BatchReleases` gathers them into one per outermost instance.
- **UV islands arrive together.** The mode is applied to all meshes at once when the islands of all of them are ready.
  Meshes without the chosen channel are skipped, otherwise the rest would wait for ever.

## Material channels in the view

`Editor/Framework/MaterialChannelPreview.cs` binds the channel's texture and values per submesh on every draw through a
property block. It never clones or edits a material. It knows Standard and URP Lit by their keywords and the shared
transform of the base map; for any other shader it looks for common property names and uses each texture's own
transform. It does not evaluate a Shader Graph, a custom packing or layered materials. In the UV view the maps are
sampled with UV0 while the triangles stand where the chosen channel puts them.

## Tests

`PreviewLodSwitchTests`, `MaterialChannelPreviewTests`, `PreviewMaterialRestoreTests`, `PreviewPrefabOverrideTests`,
`PrReviewRegressionTests`.

On 2026-10-09 (Unity 6000.2.6f2, D3D11), before these rules were put in, 39 of 68 cases of this matrix failed. Real
transfers left the old UV2 on the scene's renderers, which a check of cache keys alone would not have shown. A change
here needs tests that run a transfer and compare pixels.
