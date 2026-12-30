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
class of its own because Unity's `Gradient` is a native object that a worker must not touch. It takes the gradient's Blend and
Fixed modes; Perceptual Blend is taken as Blend, and the field shows it so.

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
the same settings give the same colours on every machine. With seed 0 it is one flat value at every whole unit, so a field
that becomes noise in the tab starts with seed 1; a stack saved with seed 0 keeps its pattern.

Blurs are in `VertexSmoothing`: along edges, and in space by radius. The edge blur joins vertices at the same position
again, by default across hard edges and UV seams. With **Cross Hard Edges** off it joins them only where the normals are
within 0.9 by dot product, with **Cross UV Seams** off only where UV0 is the same, with both off not at all. Both blurs cap the candidates per vertex (256 neighbours, 4,096 seam comparisons), since
a dense cluster of vertices at one place otherwise makes them quadratic. In space the 256 are spread evenly over all the
cells around the vertex: taken from the first cells on, they would all stand on one side of it where the vertices are
nearer to each other than about a fifth of the radius, and the blur would push an edge aside instead of softening it.
Which vertices are blurred together does not depend on the colours and is nearly all of a blur's time: `VertexPaintMesh`
keeps it (`EdgeLinks` by the two switches, `SpaceGrid` for the last few radii), and `VertexPaintModel` the map of Match
LODs (`LodMap`), so an edit of a colour works out neither.

**Lighting** (`VertexSceneLighting`) is read from the scene on the main thread, a renderer a step (`CaptureSteps`): lights,
ambient, the shadow casters around and the model's own, and per renderer its probe. A renderer's lightmap region is read back
from the graphics card only once a layer fills with the lightmap; it is added to the light as it was read. The casters' geometry
is put together by the first shadow ray, on the worker (`RemeshShadowCaster`). A layer whose lighting was not read is black.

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

**Apply (Not Saved)**, of a stack or a baked result, and **Load from Mesh** go over the meshes in a job, a few milliseconds
a frame (`RunOverMeshes`), since a level's root has thousands. An Apply is one step of the Undo, unless something else was
done while it ran (`SlicedUndo`, joined). Cancelled, it leaves the meshes it reached as they are and says how many; a read
cancelled leaves the result there was. The settings and the checks of the model wait until it is over.

A stack that reads the existing colours (**Start from Existing**, an Existing fill, a channel as a ramp or a mask;
`VertexColorStack.ReadsColours`) must never read its own result, or each save would lay it over itself once more.
`VertexColorsBefore` therefore keeps, in `<key>.colours`, the colours each mesh had before the stack was written and those
written, for the last four writes. They are compared component by component, so it holds after Undo, a reimport and a
restart. A component something else wrote since is taken as it stands, and the tab says so. The file is written and read on a
worker (`SaveColoursLater`, `LoadColoursAhead`): the meshes are read for the stack once it is in, a read waits for a write of
the same file, and the writes left are ended before the window closes, the scripts load again or Unity quits.

## Colour variants

Each variant is written as its own FBX, `<base>_<suffix>.fbx` beside the source, then as a Prefab Variant whose only
overrides are the swapped meshes, `<prefab>_<suffix>.prefab`. **Export Variants** asks before it replaces a file. The
variants are written one after another in a job: the meshes are copied and read one a step, the stack is worked out and the
FBX read on a worker, the file's import and the prefab's save are a step each. Cancel is held from the file's replacement to
the prefab's save, so a variant is there whole or not at all. An object renamed, moved in the model or deleted before the
file is written fails the variant instead of painting it differently from the others. A mesh of the new file is found by its
local file ID, or else by a name that occurs once.

## Vertex AO

`VertexAOBaker` has two ways that trace the same rays through a BVH: a compute shader (`Shaders/VertexAORayTrace.compute` over
`GpuBvh`) and C# (`VertexAOBaker.Cpu.cs`, over `TriangleRays`). When the GPU way fails the job goes on with the CPU,
whose answers go with those already there (`VertexAOGpuBakeTests` holds one way against the other).

For each vertex:

- the ray starts at `position + normal * 0.001 * extent`, and goes on past a hit nearer than `0.003 * extent`, a face beside the vertex, where
  `extent` is half the diagonal of the mesh's own bounds in the world (`BakeGeometry.RayExtent`), so a mug baked with its room
  keeps the shadow where it stands; far from the origin at least 0.002 of its largest coordinate, for the step of a float, and
  never more than that of all the meshes baked together;
- the directions are one set turned about Y by an angle from the vertex's index, so neighbours do not share a pattern;
- with **Ignore Back Faces** (`backfaceCulling`) a ray goes on past a face that points with it, so such a face neither darkens the
  vertex nor hides the wall behind it;
- a hit at distance `t` takes `1 - t / radius` of its direction's weight, or all of it with **Ignore Distance**
  (`binaryHit`); the weight is the cosine to the normal with **Favour Straight Rays** (`cosineWeighted`), or 1;
- the result is raised to the power **Darkness** (`intensity`) and stored linear, with no gamma;
- Thickness turns the directions inwards and inverts the result; it ignores the ground plane.

**Radius** follows the model's size until the user sets it: a fifth of the diagonal of its bounds, for Thickness their
shortest side, within 0.01 to 10 m (`RadiusFor`).

**Parts.** The rays of a target meet only what stands near it, so the tab splits many targets in space, each part with the
occluders around its own: at the median of the longest side, 128 targets a part, and per part 2,048 meshes, 5,000,000 vertices
and 30,000,000 indices of occluders; 10,000,000 target vertices a bake. All parts of one LOD share one ground height. A mesh that several objects show has one set of values, so it is baked for the last of them
only; the others darken their part as before, and its ground stays that of all of them (`BakeEachMeshOnce`).
`Tools~/VertexAOPartsBenchmark.md` *(ru)* says how to measure a change of this. The offsets by each mesh's own size have not
been measured with it yet.

**Occluders** (`VertexAOOccluders.cs`, **Shadow From** in the tab): only the meshes baked, which darken each other, or
those near them under the same root too. What a root offers is read once for all the parts of a bake, a few objects a step
(`VertexAOOccluderPool`), in a job before the rays that also builds the parts (`PrepareBake`). **Nearby Within** sets the reach as a multiple of the target's size, never past
Radius. With **Colliders Cast Too**, off by default, a `_COL` mesh stands in for the renderer whose mesh has its base
name; collision hulls from the sidecar are used when there is no such mesh.

**GPU limits.** Directions are sent in batches, so a dispatch does not reach the driver's time limit. One tick of the editor
sends a batch for up to 65,536 vertices (`VerticesPerTick`), small meshes together and a larger one alone: a tick a mesh would
leave the GPU waiting for the editor. A mesh over 4,194,240 vertices, 65,535 thread groups, goes in several dispatches. The
readbacks are asynchronous, each copied in its callback since Unity keeps it for one frame, with a limit of 120 s, and script
reload is locked while they are in flight.

**Face-area correction** (**Fix Black Faces**, 0 is off) measures AO again inside triangles over four times the median
area, at four points. It only brightens, and only vertices below 0.2: it is for a corner vertex that is dark while the
face beside it is open. A Thickness bake has none: black is a thick place there.

After the bake the tab applies, in this order: the face-area blend, the blur along edges, the blur in space, brightness
and contrast, Match LODs (`VertexAOAdjustment`). They work on the raw result, so changing them does not bake again. The
blurs and the map to LOD0 are worked out on a worker, over arrays read once for a result; the values before the levels and
the map are kept, so a change of brightness or contrast is there at once. Until the last change is worked out the values
are those of the settings before it, and Apply and Overwrite FBX are off.

A result is kept while its meshes stand (`BakedMeshPrint`: vertex and index counts and bounds), through other tabs, Undo
and clicks inside the model. Its preview on the model (`VertexColorPreview`, the colour layers' too) is taken off before a
scene is saved or Play starts.

## AO and lighting for textures

`SourceAoBaker` answers AO at points of the source surface. It serves the Baking tab's Textures mode and the AO map of
Remesh & Bake, on the CPU or through `Shaders/SourceAORayTrace.compute`. There a band of up to 262,144 points (65,536 on a
card with a gigabyte or less) is traced in dispatches of 4,096 points and 64 directions, 4 to 16 of them an editor update by
the size of the tree, and read back once: a round trip a dispatch would leave the GPU waiting for the editor. The ray's start
is moved along the geometric normal and not along the normal map's: a tilted normal would put the start inside the surface.
A bake into several meshes projects one source onto each, so the source's trees, on the CPU, in the meshlab-rays plugin and on the GPU, are
built once for all of them (`RemeshSourceTrees`).

## Tests

`VertexPaintTests`, `VertexLodMatchTests`, `VertexLightingFillTests`, `VertexChannelsTests`,
`VertexAOBakerBlurTests`, `VertexAOCpuBakeTests`, `VertexAOGpuBakeTests`, `VertexAONativeRaysTests`,
`VertexAOOccludersTests`, `VertexAOPartsTests`, `VertexBakeBackgroundTests`, `VertexColorBakingStepsTests`, `VariantExportPipelineTests`,
`BakingTabTests` (the kept stacks and the colours before them too).
