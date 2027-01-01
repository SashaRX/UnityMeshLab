# The UV canvas and the 3D view

How the Mesh Lab window draws a model, what it keeps between repaints, where the limits are, who destroys what, and how
to measure it. What a change of the model does to these views is in [PREVIEW_EVENTS.md](PREVIEW_EVENTS.md).

The first half is true of the code today. The measurements at the end keep their dates.

## The parts

| File | What it does |
|---|---|
| `Editor/Framework/UvCanvasView.cs` | The UV canvas: fills, wire, borders, picking, pan and zoom |
| `Editor/Framework/UvPreviewGeometry.cs` | The canvas's GPU batches, built in UV space |
| `Editor/Framework/ShellPreviewColors.cs` | Which colour an island gets, the same one on every LOD |
| `Editor/Framework/PreviewCopies.cs` | The changed meshes a scene preview puts on the renderers, a few an update, all shown together |
| `Editor/Framework/MeshViewport3D.cs` | The 3D view: camera, surface, wire, floor, axes, points |
| `Editor/Framework/PreviewLines.cs`, `Shaders/PreviewLines.shader` | Antialiased lines of the 3D view |
| `Editor/Framework/PreviewPoints.cs`, `Shaders/PreviewPoints.shader` | Points of a constant pixel size |
| `Editor/Framework/UvLayer3D.cs`, `ShellFillSeams.cs`, `Shaders/ViewportOverlay.shader` | The UV layer, island fill and borders on the 3D model |
| `Editor/Framework/MeshInspection.cs`, `MeshTopologyPreview.cs` | Attribute shading; Pick, Holes, X-ray |
| `Editor/Framework/PreviewWork.cs`, `Editor/Core/Ui/UiPreviewScheduler.cs`, `UiDestroyLater.cs` | Workers, the shared budget of the main thread, late destruction |

## UV canvas

A layer of the canvas is a mesh in UV space, kept between repaints and drawn with `Graphics.DrawMeshNow`. Pan and zoom
change only the matrix. A batch has a key (the UV array, its source, the kind of layer) and a state (selection, filter,
counts); a new state builds that batch again and no other. Opacity is a shader value (`_Opacity` of
`UvPreviewFill.shader`), so dragging it builds nothing. The checker is one tile's mesh, drawn once per UDIM tile.

- UV arrays over 2,048 points are prepared on a worker, smaller ones at once.
- One repaint prepares for 8 ms at most (`UiPreviewScheduler.StepSeconds`), so a model of a few meshes is whole in its
  first picture and a level's root of thousands does not hold the window: past that, meshes not read yet are left out and
  read in the editor's updates, and batches not kept yet are built there (`UvPreviewGeometry.Turn`). `RenderUvLayer` and a
  `Gl*` call outside the canvas's own repaint are never put off.
- What is finished asks for a repaint at once when nothing more is coming, otherwise five times a second at most: every
  repaint draws every mesh again. A kept mesh still costs up to three draw calls a repaint.
- **Past 500 meshes (`UvCanvasView.MaxLayeredMeshes`) the fill and the borders are not drawn**, only the wire and the
  island under the pointer, and the canvas says so.
- The canvas draws into a target of its own with 4x MSAA, or what the device supports.
- A fill or the wire of one mesh draws at most 500,000 triangles (`UvCanvasView.MAX_TRI`).
- The fill of a material channel is a mesh too: the layout with the mesh's UV0 and vertex colours, a submesh per slot
  (`UvPreviewGeometry.MaterialFill`). Only the material's values are set on every repaint.
- UV arrays are snapshots. Code that edits a mesh in place must say so through `VertexChannels.Changed` /
  `ManyChanged`, or raise the context's cache version. Otherwise the canvas shows the old layout.
- In Lightmap mode the UVs are moved by `lightmapScaleOffset` once and kept until the source or the offset changes.
- The canvas prepares islands, borders, tiles and the picking tree itself: one worker, one mesh per editor update.

Picking asks a triangle tree of the UV layout (`uvBvh`) for the nearest face and takes it only when the point is on it.
There is no face budget, and an empty part of an island's bounds picks nothing.

Pick in the 3D view (`MeshTopologyPreview.Pick`) measures on the screen, 10 pixels from the pointer. `MeshViewport3D.Projector`
holds the camera as plain numbers, one for each object's own space, and the places of its vertices are kept until the
camera, the rectangle or the object changes. An object whose bounds stand away from the pointer is not asked.

Spot in the 3D view (`UvLayer3D.Pick`) prepares the islands and the tree only of the meshes whose bounds the pointer's ray
enters before the nearest hit so far. One still in preparation keeps the pick waiting only while it may hide that hit
(`PickWaits`).

## Island colours across LODs

The UV0 islands of the source LOD own the colours, so an island keeps its colour on every LOD. A target mesh finds its
islands' owners in this order:

1. `vertexToSourceShell`, the record a transfer leaves.
2. Without it, up to 32 faces of an island look for the nearest source face, and the island takes the source island
   with the most votes. This is a guess where surfaces overlap.

The UV fill and the scene preview **UV islands** (`PreviewMode.Shells3D`) read the same result. It is made again when
the context, the source LOD, the mesh, its islands or the transfer record change, never when the camera moves.

The scene preview takes its colours on for all meshes together. One call prepares `ShellPreviewColors.VerticesAtOnce` vertices
at most, enough for a small mesh with its source, so a small model is coloured by the click. Of a larger one the islands go to
the workers, then the coloured copies are made in the editor's updates and put on with the last one. The **Lightmap** preview
makes its copies, the lightmap's UVs of each renderer, the same way (`PreviewCopies`), and one material for each lightmap.

## 3D view: lines

A line is a ribbon of four vertices and six indices. The vertex shader spreads it to its width in target pixels, so a
camera move builds nothing. The fragment shader computes the coverage from the distance to the segment, with round
ends. A line under one pixel wide loses opacity, not pixels. Ends behind the camera are cut at the near plane before
the perspective division. Lines are depth tested, with a small polygon offset against the surface. No geometry shader
is used.

- Equal segments, also reversed ones, are drawn once when their colours match. This joins the two sides of an edge
  split by UVs or normals.
- Wire is built on a worker. A mesh drawn in one colour and a mesh drawn with its own line colours have separate cache
  entries, so vertex colours never tint plain wire.
- The floor and the axes are cached and moved with the content.
- A submesh over 1,000,000 triangles gets no wire (`UvTopology.UniqueEdges`).
- Line smoothing does not remove the darkening where many lines cross, and dense wire stays dense. There is no temporal
  antialiasing and no separate coverage buffer.

## 3D view: MSAA

| Pipeline | Target | Silhouettes |
|---|---|---|
| Built-in | 4x MSAA (`MeshViewport3D.MsaaSamples`) | Smoothed |
| URP, HDRP | One sample, 24-bit depth | Not smoothed; lines still are |

Two traps are behind this table:

- **URP.** With a multisampled preview target Unity 6000.2.6f2 / URP 17.2 fails with `Missing resolve surface` and
  `Not inside a Renderpass`. Setting the pipeline asset and the target to the same 2x or 4x before rendering did not
  help. The one-sample path works with the project's MSAA at Off, 2x and 4x. The project's pipeline asset is never
  changed.
- **OpenGL.** `ResolveAntiAliasedSurface(target)` after `Camera.Render` asserts on OpenGL Core and gives empty frames.
  `ResolveFrame` samples the target through `Graphics.Blit` instead, which resolves it.

## 3D view: the island fill

The scene preview **UV islands** and a fill by island draw a mesh with a colour per face. They do not sample a UV texture, so there are no
fringes when zoomed in and faces that overlap in UV keep their own colours. Where the target has no MSAA, the seam
between two colours is smoothed in the shader. Creases, open and non-manifold edges, duplicate faces and grazing faces
are left alone, so colours never mix there.

Other fills are a UV texture of 1,024 pixels per mesh, 512 when more than 24 meshes are shown.
**Past 64 meshes (`UvLayer3D.MaxLayeredItems`) the layer, the fill and the borders are not drawn at all**, and the view
says so.

## Up axis

X Up, Y Up and Z Up set the base of the perspective camera's orbit and the plane of the floor. They do not turn the
model, its matrices, a bake or an export, and the XY, XZ and YZ views keep their planes.

## Work and the main thread

- `PreviewWork<T>` is a view's cancellable job: read on the main thread, build arrays on a worker, upload on the main
  thread. A newer request wins. At most four run at once in all views (`PreviewWorkTicks.MaxWorkers`); a finished
  result that is not uploaded yet still holds its place.
- `UiPreviewScheduler` gives all previews one budget: 8 ms per editor update, in turns of 1 ms. Never start a second
  budget beside it.
- `UiDestroyLater` destroys old objects a few at a time in the same budget, and all at once before a reload or on quit.
- Look for `MeshLab.Preview.Update`, `.Snapshot`, `.Worker`, `.Apply`, `.Encoding` and `.Destroy` in the Profiler.
- `MeshInspection.Keep` makes readable copies for the other LODs ahead of time, up to 1,024 meshes and 4,000,000
  vertices.
- Inspect's Ctrl+click (`MeshInspection.Pick`) reads only the meshes whose box the ray enters, the nearest first. Past
  4,096 triangles a click, a mesh's tree is a `PreviewWork`, and the click is answered when it stands.

## Who destroys what

- An object with `HideAndDontSave` lives until its owner destroys it. The garbage collector does not free it and
  `Resources.UnloadUnusedAssets` does not either. A cache of one object still needs a teardown before a domain reload.
- An owner keeps a list of its own clones and destroys that list. It never decides by the `sharedMesh` a filter has
  now: the object may be deleted (the clone would stay) or may hold somebody else's mesh (it would be destroyed).
- A readable copy is freed in `finally`, so a cancel, an early return and an exception free it too. A destination mesh
  is destroyed when filling it throws (`MeshAccess.ReadableCopy`, the `Upload` of the views).
- `PreviewSafetyGuard` (in `Editor/CheckerTexturePreview.cs`) puts the scene's own meshes and materials back before
  play mode, a scene save, a scene close and a prefab save. On a reload and on quit it also frees the session caches
  (`ReleaseResources`).
- A teardown may run twice. The second run does nothing.

`MeshLabLeakTests` opens the window, shows every tab with every preview, closes it and counts meshes, materials,
textures and game objects before and after.

## Tests

`ViewportPerformanceTests`, `PreviewLinesTests`, `ViewportElementsTests`, `ViewportOverlayTests`,
`ViewportTopologyTests`, `MeshViewport3DTests`, `PreviewLodSwitchTests`, `PreviewSchedulingTests`, `MeshLabLeakTests`.
Many compare rendered pixels, so they need a real graphics device: no `-nographics`.

A trap when writing one: queued `Graphics.DrawMesh` calls can survive several `Camera.Render` calls in one editor frame
and appear in the next test's picture. Use temporary renderers.

## How to measure

`Tools~/ViewportPerformanceReplay.cs` draws a grid of 199,712 triangles in a window of 1024 x 768. It has four phases:
UV pan and zoom, 3D orbit, island fill with a moving opacity, and 3D with 10,000 points and 10,000 lines. It warms up
for five seconds, waits until all buffers are ready and takes 96 repaints per phase. Copy it to `Assets/Editor` of a
scratch project that has the package in its manifest and start Unity with:

```text
-batchmode -force-d3d11 -projectPath <scratch project>
-executeMethod ViewportPerformanceReplay.Run -viewportCsv <absolute output.csv>
-logFile <absolute editor.log>
```

It measures the CPU time of a repaint, not the GPU and not frames per second.

## Measured

### Kept batches against immediate drawing, 2026-10-15

Windows, Unity 6000.2.6f2, D3D11, Built-in, NVIDIA GTX 980 Ti. Before is commit `4fdccda6`, which already had the
antialiased lines.

| CPU time of a repaint, median / p95 | Before (ms) | After (ms) |
|---|---:|---:|
| UV pan and zoom | 64.3084 / 65.4345 | 0.0185 / 0.0273 |
| 3D orbit and translation | 0.3494 / 0.4858 | 0.1742 / 0.2415 |
| Island fill and opacity | 36.5346 / 37.4649 | 0.0180 / 0.0246 |
| 3D with points and lines | 9.3596 / 13.8858 | 0.2011 / 0.3043 |

The price is memory: 24.45 MiB of UV batches for this grid. The wire and grid of the 3D view take 96.22 MiB (99.64
before). The counter of managed allocations returned zero for everything on this Mono runtime, which proves nothing.

### Lines as ribbons

| Triangles | Buffers |
|---:|---:|
| 1,598 | 0.77 MiB |
| 30,288 | 14.56 MiB |
| 210,626 | 101.24 MiB |

Ribbons cost more GPU time than hardware lines on a dense mesh. No edge is left out to save it.

### Island fill as a mesh against a UV texture, 2026-10-15

Unity 6000.2.6f2, D3D11, URP, i9-14900K, GTX 980 Ti. A model of 16,041 triangles in five parts, a target of 897 x 802,
2,048 samples of an orbit. **Provisional:** the display and the load of the machine were not controlled during the runs.

| Measure | UV texture | Mesh with smoothed seams |
|---|---:|---:|
| CPU of a repaint, median / p95 | 1.978 / 2.509 ms | 2.308 / 3.565 ms |
| CPU to the end of the GPU work, median / p95 | 2.475 / 3.050 ms | 2.935 / 4.352 ms |
| Memory of the fill | 20.98 MB | 3.42 MB |

### Graphics APIs, October 2026

Line, resolve and URP target tests on Unity 6000.2.6f2, URP 17.2, GTX 980 Ti: D3D11, D3D12 and OpenGL Core passed.
On Vulkan 5 of 10 passed. There, clearing, resolving and reading back a target of one constant colour already gives
wrong values at 2x and 4x, with no mesh and no line shader in it, while one sample is right. The windows captured on
Vulkan looked right. The cause is not known. See [GRAPHICS_API.md](../Tests/GRAPHICS_API.md). HDRP and Android were not
run.
