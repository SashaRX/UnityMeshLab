# Vertex paint and vertex AO

What the Baking tab computes per vertex: ambient occlusion and thickness (`Editor/Baking/`), and colours from a stack of
layers (`Editor/VertexPaint/`). The tab is `Editor/Tools/VertexColorBakingTool.cs` with its `.Layers.cs`, `.Keep.cs` (what
is kept and what a leave would lose) and `.Save.cs` (the saves); its Textures mode is `TextureAoBakePanel.cs`.

One rule holds for both: a tool never writes its own blend, gradient, random value per element or vertex blur, and never
reads or writes a scalar channel by hand. The first go through `Editor/VertexPaint/`, the second through
`Editor/Mesh/VertexChannels.cs`.

## Reading a model

- `VertexPaintMesh.Read` (main thread) reads one mesh through `MeshAccess` into arrays in its model's frame: positions,
  normals, triangles by submesh, colours, UV0 to UV4. The rest works on those arrays and runs on a worker.
- `VertexPaintModel` puts a model's meshes together. Fields run across the bounds of the whole model, so a gradient
  goes over all parts and not over each of them.
- An element is a piece of the surface welded by position. Elements get their keys once for the model: an element of a
  lower LOD takes the key of the first LOD's element with the nearest centre. A random colour per element is therefore the
  same on every LOD.

## The layer stack

`VertexColorStack` is plain data: a base colour (or the mesh's existing colours), layers from the bottom up, a final blur,
and Match LODs. It is cloned before a run, so the tab can change it while a worker reads the copy. `VertexColorRamp` is a
class of its own because Unity's `Gradient` is a native object that a worker must not touch.

`VertexColorStackEval` goes through the layers. For each one:

1. **Source.** A solid colour, a ramp over a field, a palette (by element, submesh or mesh), the existing colours, or the
   scene's lighting.
2. **Blur the Fill**, on the source alone.
3. **Mask.** The first mask term is the mask; the next ones join it (multiply, max, min, subtract). Then the submesh
   choice, then **Blur the Mask**.
4. **Composite** (`VertexBlend.Composite`), for each component the layer writes:
   `x + (clamp01(blend(x, source)) - x) * opacity * mask`. A component that is not written stays exactly as it was.

After the last layer come the final blur and Match LODs. Cancel is looked at between layers.

A field (`VertexFields`) gives a value per vertex: linear, radial, spherical, noise, element, submesh, channel or facing.
`VertexFields.Shape` then changes it in a fixed order: remap from the input range, repeat, wrap, cut into steps or a window
with a soft edge, invert. Linear, radial and spherical fields run in the 0..1 coordinates of the model's bounds; noise runs in
the model's units, so its grain does not change with the size of the model. `VertexNoise` has its own permutation table:
the same settings give the same colours on every machine.

Blurs are in `VertexSmoothing`: along edges, and in space by radius. The edge blur joins vertices at the same position
again, by default across hard edges and UV seams. With **Cross Hard Edges** off it joins them only where the normals are
within 0.9 by dot product, with **Cross UV Seams** off only where UV0 is the same, with both off not at all. Both blurs cap the candidates per vertex (256 neighbours, 4,096 seam comparisons), since
a dense cluster of vertices at one place otherwise makes them quadratic.

**Lighting** (`VertexSceneLighting`) is read from the scene on the main thread: lights, ambient, the shadow casters
around, and per renderer its lightmap region and probe. A layer whose lighting was not read is black.

**Match LODs** (`VertexLodMatch`) gives a vertex of a lower LOD the value of LOD0's nearest surface point that faces the same
way (dot product of the normals over 0.2). Without the facing test a vertex on one side of a thin wall reads the other side.
Only where no surface faces that way is the nearest one taken.

### Why it is built this way

- Three separate blurs (fill, mask, result) instead of a blur layer: a layer that blurs "what is below" also blurs what
  other layers put there on purpose.
- A colour variant (`Editor/Assets/VariantExportPipeline.cs`) holds a complete stack of its own. Variants do not
  inherit from a shared template: with overrides, a change of the base would change a variant nobody looked at.
- The stack and the variants are kept per model in a file of the editor's own, not in the sidecar (below). In the sidecar
  they would count as UV2 Transfer's settings, be imported at every edit of a colour and stand in version control beside
  an unchanged file.

### What is kept of a stack

`VertexColorStackStore` writes the stack and the variants to `Library/MeshLab/VertexColourStacks/<key>.json`, whole,
once no control is held. The key is the GUID of the FBX, else of the prefab or model the object is an instance of, else
a hash of the object's `GlobalObjectId`. An object of a scene never saved has no key: its stack lives in the window and
counts as not saved. A file that cannot be read is set aside as `.unread` and not overwritten.

A stack does nothing to a model until it is first changed or shown. On a model that has vertex colours the first layer
is laid over them, white and multiplied, so that opening the mode does not change the picture. The preview is what
**Overwrite FBX** writes; **Apply (Not Saved)** is not needed for it.

A stack that reads the existing colours (**Start from Existing**, an Existing fill, a channel as a ramp or a mask;
`VertexColorStack.ReadsColours`) must never read its own result, or each save would lay it over itself once more.
`VertexColorsBefore` therefore keeps, in `<key>.colours`, the colours each mesh had before the stack was written and those
written, for the last four writes. They are compared component by component, so it holds after Undo, a reimport and a
restart. A component something else wrote since is taken as it stands, and the tab says so.

## Colour variants

Each variant is written as its own FBX, `<base>_<suffix>.fbx` beside the source, then as a Prefab Variant whose only
overrides are the swapped meshes, `<prefab>_<suffix>.prefab`. **Export Variants** asks before it replaces a file. One
variant is written per step of the job. A mesh of the new file is found by its local file ID, or else by a name that
occurs once.

## Vertex AO

`VertexAOBaker` has two ways that trace the same rays through a BVH: a compute shader (`Shaders/VertexAORayTrace.compute` over
`GpuBvh`) and C# (`VertexAOBaker.Cpu.cs`, over `TriangleRays`). When the GPU way fails the job goes on with the CPU.

For each vertex:

- the ray starts at `position + normal * 0.001 * extent`, and goes on past a hit nearer than `0.003 * extent`, a face beside the vertex, where
  `extent` is half the diagonal of the bounds of the meshes baked together;
- the directions are one set turned about Y by an angle from the vertex's index, so neighbours do not share a pattern;
- a hit at distance `t` takes `1 - t / radius` of its direction's weight, or all of it with **Ignore Distance**
  (`binaryHit`); the weight is the cosine to the normal with **Favour Straight Rays** (`cosineWeighted`), or 1;
- the result is raised to the power **Darkness** (`intensity`) and stored linear, with no gamma;
- Thickness turns the directions inwards and inverts the result; it ignores the ground plane.

**Radius** follows the model's size until the user sets it: a fifth of the diagonal of its bounds, for Thickness their
shortest side, within 0.01 to 10 m (`RadiusFor`).

**Extent and parts.** Offset and nearest hit grow with the extent, so targets far from each other in one batch lose their
contact shadows. The tab therefore splits the targets in space, at the median of the longest side: 128 targets a part, and
per part 2,048 meshes, 5,000,000 vertices and 30,000,000 indices of occluders; 10,000,000 target vertices a bake. All parts of
one LOD share one ground height. `Tools~/VertexAOPartsBenchmark.md` *(ru)* says how to measure a change of this.

**Occluders** (`VertexAOOccluders.cs`, **Shadow From** in the tab): only the meshes baked, which darken each other, or
those near them under the same root too. **Nearby Within** sets the reach as a multiple of the target's size, never past
Radius. With **Colliders Cast Too**, off by default, a `_COL` mesh stands in for the renderer whose mesh has its base
name; collision hulls from the sidecar are used when there is no such mesh.

**GPU limits.** Directions are sent in batches, so a dispatch does not reach the driver's time limit. The readback is
asynchronous with a limit of 120 s, and script reload is locked while it is in flight.

**Face-area correction** (**Fix Black Faces**, 0 is off) measures AO again inside triangles over four times the median
area, at four points. It only brightens, and only vertices below 0.2: it is for a corner vertex that is dark while the
face beside it is open.

After the bake the tab applies, in this order: the face-area blend, the blur along edges, the blur in space, brightness
and contrast, Match LODs. They work on the raw result, so changing them does not bake again.

A result is kept while its meshes stand (`BakedMeshPrint`: vertex and index counts and bounds), through other tabs, Undo
and clicks inside the model. Its preview on the model is taken off before a scene is saved or Play starts.

### Known difference between the two ways

The CPU passes the nearest allowed distance into the ray, so the ray goes on past the face beside the vertex. The compute
shader takes the closest hit and drops it when it is too near, so what stands behind that face does not darken the vertex.
Results differ at sharp edges.

## AO and lighting for textures

`SourceAoBaker` answers AO at points of the source surface. It serves the Baking tab's Textures mode and the AO map of
Remesh & Bake, on the CPU or through `Shaders/SourceAORayTrace.compute` (4,096 points a dispatch). The ray's start is moved
along the geometric normal and not along the normal map's: a tilted normal would put the start inside the surface.

## Tests

`VertexPaintTests`, `VertexLodMatchTests`, `VertexLightingFillTests`, `VertexChannelsTests`,
`VertexAOBakerBlurTests`, `VertexAOCpuBakeTests`, `VertexAOGpuBakeTests`, `VertexAOEmbreeOwnershipTests`,
`VertexAOOccludersTests`, `VertexAOPartsTests`, `VertexBakeBackgroundTests`, `VertexColorBakingStepsTests`, `VariantExportPipelineTests`,
`BakingTabTests` (the kept stacks and the colours before them too).
