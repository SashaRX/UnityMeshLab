# Foliage normals

How the Foliage Normals tab gives leaf cards the normals of a smooth volume: the spaces it works in, the maths of each stage,
its limits and why it refuses some models. How to use the tab is in the user's guide.

Code: `Editor/Foliage/` (`FoliageNormalsPipeline`, the settings, the choice of LODs, the preview), `Editor/Geometry/Foliage*.cs`
(the maths), `Editor/Assets/FoliageFbxExport.cs` (the save), `Editor/Tools/FoliageNormalsTool.cs` (the tab).

## Stages

Capture → Scatter → Envelope → Smooth → Remesh → Transfer. Each stage has a key made of its settings
(`FoliageNormalsPipeline.Key`); a changed key clears that stage and the ones after it. One run at a time. Arrays are worked on
in tasks; Unity objects, GPU dispatches and asset writes stay on the main thread, and script reload is locked while a run is
in flight. A run that fails or is cancelled clears the results it did not finish.

With **Proxy shape** Sphere or Hemisphere the proxy is built directly: Scatter, Smooth and Remesh do nothing and no native code
is needed.

## Spaces

Everything is worked out in the local space of the selected root. For a renderer:

```
M = root.worldToLocalMatrix * renderer.localToWorldMatrix
capturePosition      = M.MultiplyPoint3x4(localPosition)
normalLocalToCapture = M.inverse.transpose
captureNormal        = normalize(normalLocalToCapture.MultiplyVector(localNormal))
normalCaptureToLocal = M.transpose
localResultNormal    = normalize(normalCaptureToLocal.MultiplyVector(proxyNormal))
```

This holds for nested nodes, for uneven or negative scale and for the axis conversion of an FBX. Spheres and distances are
measured in the root's units, so under an unevenly scaled root the volume looks stretched in the world. That is meant.

Preview meshes are put back before Capture reads anything. Lightmap preview shows transformed UV1 as UV0; read in that
state, it would be saved as the model's UV0.

## What Capture takes and refuses

- Static `MeshRenderer`s that are enabled and active, with triangles, and no collision names (`MeshNaming`).
- Choosing a renderer also takes its counterpart in every LOD of the LODGroup, or its siblings by LOD name under the same
  parent. A chosen submesh number refers to the first LOD of a family; its material finds the submesh in the other LODs,
  where slots may stand in another order. Names or materials that fit more than one mesh are refused: taking both would
  change geometry nobody chose.
- Imports with Read/Write off go through `MeshAccess` with every vertex stream and its format kept.
- Refused: normals that are not Float32 with three components (the result could not keep the layout), packed tangents while
  **Recalculate tangents** is on, extra vertex streams on the renderer (they override the mesh), skinned or
  blend-shape meshes with Read/Write off, missing or not finite normals, a transform that cannot be inverted.

## Scatter

`FoliageSurfaceSampler`. Faces are grouped into islands by exact position (`MeshGeometry.WeldPositions` and a union-find),
so a UV seam does not split a card. Faces without area are counted and left out.

Points on a face are uniform: a stratified point `(i + 0.5) / count` of the island's area picks the face, two scrambled
radical inverses (bases 2 and 3) give `u` and `v`:

```
r = sqrt(u)
p = a * (1 - r) + b * (r * (1 - v)) + c * (r * v)
```

There are two modes:

- **By primitive count** (the tab's default, 2,000). Each island gets one point, the largest first when there are more islands
  than points; the rest are shared out by area. The spacing is worked out after it as `sqrt(area / count)`.
- **By spacing.** An island of area `A` gets `max(minimum, ceil(A / h²))` points, with `h` the spacing (5% of the diagonal of
  the chosen faces by default), then source vertices and triangle centres when asked. Points nearer than
  `h * Dedup / spacing` become one, but the minimum of each island stays: dense cards beside each other keep their points.

The same seed gives the same points. The radius is the spacing times **Radius / spacing**, spread by **Radius variation**
(±25% by default). The spread has a noise of its own, so changing it does not move the points.

## Envelope

`FoliagePrimitiveBuilder` puts an icosphere (20 or 80 triangles) on every point. `MeshoptVoxelProxyBuilder` voxelizes their
union through `RemeshNative.Voxelize` and takes the surface of the solid. There is no signed distance field: the result is
an approximation of the union, and its bounds may differ from the spheres' by at most 1.5 voxels.

The proxy must be closed and manifold (`RemeshTopology.Inspect`). Each separate component is turned outwards by its own
signed volume, so an inverted small one cannot hide behind a large one.

`FoliageShapeProxyBuilder` makes the sphere and the hemisphere, from faces of one ring and pole layout with smooth normals:

- **Selected Foliage**: the centre of the chosen vertices' bounds, the radius to the farthest of them. The hemisphere's centre is
  moved down along its axis to the lowest chosen vertex.
- **Object Bounding Box**: an ellipsoid with half the box on each axis; the hemisphere takes the full height and stands on the
  bottom of the box. The box is of all vertices of the meshes the proxy is built from, excluded submeshes too. Normals are
  divided by the radii, which is what an ellipsoid's are. A flat box gets a thickness of 0.01% of its largest side.
- The hemisphere is open. A flat base would give downward normals to whatever is nearest to it.

## Smooth

Taubin smoothing: a pass with a positive factor and one with a negative factor, five times by default (lambda 0.5, mu -0.53,
strength 1). It reduces shrinking and does not promise a volume. The stage fails when a component keeps less than half of
its volume or grows over 1.5 times; a change of the total over 15% is a warning in the log.

## Remesh

`FoliageProxyRemesher`, on the proxy alone, on by default. It is the usual isotropic remeshing, written for this package. For the
target edge `h` (0: the mean edge of the smoothed proxy), each of five iterations:

1. splits edges longer than `4h/3`, the middle put on the smoothed surface;
2. collapses edges shorter than `4h/5` where topology, face directions and edge lengths allow;
3. flips edges towards six neighbours a vertex and better triangles;
4. moves vertices towards the middle of their neighbours in the tangent plane, then back onto the smoothed surface.

The stage fails when a component's volume changes by more than 25%, when the surface moves more than `h/2` either way (measured
at vertices and face centres), or when components or their topology change. A change of the total volume over 10% is a warning.
These are samples. They prove neither a distance nor the absence of a self-intersection.

## Triangle budget

With **Automatic triangle budget** the proxy may have up to 2,000,000 triangles, the hard cap. Without it the limit is the
tab's own number (100,000 until changed); a voxel surface over it stops the run before Smooth, and the tab offers to raise the
budget to what the proxy needs. The remesh needs about 1 KiB of memory a triangle.

The spheres have caps of their own (`FoliagePrimitiveBuilder.Build`): 50,000 spheres, 2,000,000 triangles of sphere
geometry and 128 MiB of it. At the default **Sphere subdivision** a sphere has 80 triangles, so the triangles are what
counts and a run is refused above 25,000 spheres; at subdivision 0 it is the 50,000. The points the spheres are chosen
from are capped at a million.

## Transfer

Each chosen vertex takes the normal of the nearest point of the proxy (`FoliageNormalTransfer`), interpolated over the
triangle. No ray is cast along the old normal: a leaf card's own normal says nothing about the crown.

```
n = normalize(sum(proxyNormal[i] * barycentric[i]))
if (align to original hemisphere and dot(n, original) < 0) n = -n
n = normalize(lerp(original, n, blend))
```

**Max distance** 0 means twice the diagonal of the chosen faces; with **Object Bounding Box** the proxy's bounds count too.
A vertex with no hit keeps its normal bit for bit. A transfer that reaches no vertex fails.

On the GPU a hit on a shared edge may name either face. Those, misses, and hits at the distance limit are asked again of the C#
tree, so both ways give the same normals. The result says how many were.

**Relax normals** (off by default; 3 passes at 0.5) averages directions along the edges of the chosen triangles. It starts from
the transferred normals each time, so pressing Transfer twice does not smooth twice. Cards that do not touch stay apart.

**Excluded faces.** A vertex used by chosen and excluded faces is doubled, and only the chosen faces take the copy. Tangents are
recalculated only with a valid UV0 on the chosen faces; excluded vertices keep theirs.

## Writing

**Apply to Scene** puts scene-owned meshes on the renderers in one Undo step. It is refused in Prefab Mode, where a mesh that is
no asset would be lost with the save. Before it, and before each save, the source meshes are compared with a fingerprint of
their streams; after an edit in place Capture has to run again.

The save edits the source FBX document (`FbxChannelWrite`, intent Normals and Tangents), only at the corners of chosen faces.
Control points, polygons, UV sets, colours, materials and nodes are not touched. **Overwrite FBX** checks every file before it
writes the first. **Export New FBX** writes `<model>_FoliageNormals.fbx` into a folder you choose.

It refuses, each with the reason in the log:

- a mesh that does not come from an FBX;
- a model whose **Normals** are not set to Import: the calculated normals of excluded faces are in no file;
- **Tangents** set to None while the result has tangents: the importer would drop them;
- instances of one FBX mesh with different choices of faces, or a mesh shared by nodes that were not all captured.

Mesh Compression of the importer can change normals again on import, also those of excluded faces. The tool says so in the log.

## Limits

- Static renderers only. Alpha textures are not looked at: a card counts with its whole quad.
- A low voxel resolution joins clusters that are near each other; a wide spacing leaves separate volumes.
- Fine profiles can give a voxel surface that touches itself in a point or an edge. It is refused; more overlap between the
  spheres or another voxel resolution helps.

## Tests

`FoliageSurfaceSamplerTests`, `FoliageProxyBuilderTests`, `FoliageProxyRemesherTests`, `FoliageShapeProxyTests`,
`FoliageNormalTransferTests`, `FoliageNormalRelaxationTests`, `FoliageLodSelectionTests`, `FoliageNormalsPreviewTests`,
`FoliageNormalsToolTests`, `FoliageFbxExportTests`. With `MESHLAB_FOLIAGE_OUTPUT` set to a folder outside Assets, two of them also
write pictures and timings.

`FoliageReferenceAssetTests` checks a real pine that the package does not contain. It runs only with
`MESHLAB_FOLIAGE_REFERENCE_PACKAGE` (a Unity package that holds
`Assets/FoliageReferenceInput/Forest_pine_03_Optimized.fbx`) and `MESHLAB_FOLIAGE_OUTPUT` set, in a project you can
throw away: it deletes its input and output folders. Its profile is spacing 4%, radius 1.6, dedup 0.01, voxel resolution
64, three smoothing iterations at 0.5. Finer profiles gave invalid topology on this model.
