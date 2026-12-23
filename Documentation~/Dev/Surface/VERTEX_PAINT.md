# Vertex paint and vertex AO

What the Baking tab computes per vertex: ambient occlusion and thickness (`Editor/Baking/`), and colours from a stack of
layers (`Editor/VertexPaint/`). The tab is `Editor/Tools/VertexColorBakingTool.cs` with its `.Layers.cs`.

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
- The stack and the variants live in the tab's memory. There is no asset, sidecar or preference for them: closing the window or
  a script reload brings the default stack back.

## Colour variants

Each variant is written as its own FBX, `<base>_<suffix>.fbx` beside the source, then as a Prefab Variant whose only overrides
are the swapped meshes. One variant is written per step of the job. A mesh of the new file is found by its local file ID, or
else by a name that occurs once.

## Vertex AO

`VertexAOBaker` has two ways that trace the same rays through a BVH: a compute shader (`Shaders/VertexAORayTrace.compute` over
`GpuBvh`) and C# (`VertexAOBaker.Cpu.cs`, over `TriangleRays`). When the GPU way fails the job goes on with the CPU.

For each vertex:

- the ray starts at `position + normal * 0.001 * extent`, and a hit nearer than `0.003 * extent` is not counted, where
  `extent` is half the diagonal of the bounds of the meshes baked together;
- the directions are one set turned about Y by an angle from the vertex's index, so neighbours do not share a pattern;
- a hit at distance `t` takes `1 - t / radius` of its direction's weight, or all of it with Binary Hit; the weight is the
  cosine to the normal, or 1;
- the result is raised to the power Intensity and stored linear, with no gamma;
- Thickness turns the directions inwards and inverts the result; it ignores the ground plane.

**Extent and parts.** Offset and nearest hit grow with the extent, so targets far from each other in one batch lose their
contact shadows. The tab therefore splits the targets in space, at the median of the longest side: 128 targets a part, and
per part 2,048 meshes, 5,000,000 vertices and 30,000,000 indices of occluders; 10,000,000 target vertices a bake. All parts of
one LOD share one ground height. `Tools~/VertexAOPartsBenchmark.md` *(ru)* says how to measure a change of this.

**Occluders** (`VertexAOOccluders.cs`): the target alone, or everything within reach under the same root and near it. A `_COL`
mesh can stand in for the renderer whose mesh has its base name; collision hulls from the sidecar are used when there is
no such mesh.

**GPU limits.** Directions are sent in batches, so a dispatch does not reach the driver's time limit. The readback is
asynchronous with a limit of 120 s, and script reload is locked while it is in flight.

**Face-area correction** measures AO again inside triangles over four times the median area, at four points. It only
brightens, and only vertices below 0.2: it is for a corner vertex that is dark while the face beside it is open.

After the bake the tab applies, in this order: the face-area blend, the blur along edges, the blur in space, brightness and
contrast, Match LODs.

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
`VertexAOBakerBlurTests`, `VertexAOCpuBakeTests`, `VertexAOEmbreeOwnershipTests`, `VertexAOOccludersTests`,
`VertexAOPartsTests`, `VertexBakeBackgroundTests`, `VertexColorBakingStepsTests`.
