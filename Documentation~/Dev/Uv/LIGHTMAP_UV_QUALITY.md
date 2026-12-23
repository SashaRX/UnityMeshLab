# Lightmap UV quality

How the **UV quality** badge of the canvas counts its score. A press on the badge opens a panel with a bar for each part
(**Packing**, **Stretch**, **Density**, **Defects**, **LOD0 match**) and the map **Used space**: the rectangle around all the
islands, with what they fill of it coloured. The calculation is `Editor/Diagnostics/LightmapUvQuality.cs`
(`Measure`), pure data on a worker. The window's side, `Editor/Framework/UvToolHub.UvQuality.cs`, copies the displayed
meshes a mesh a step, starts the worker and draws the badge and its panel. A new run starts when the preview's cache, the
channel, the LOD, the meshes or their matrices change. A mesh edited in place with no change notice keeps its old score:
**Recheck** in the panel measures again.

The score is an approximate diagnostic. It is no gate for a transfer and no proof that a model bakes well, and it changes
nothing: not the mesh, the FBX, the transfer or the packer.

## Components

| Component | What is measured | Score | Weight |
|---|---|---|---|
| Packing | The share of the UV bounding box that triangles cover, `fill`; the largest empty rectangle in it, `void` | `min(100, fill / 0.75 * 100) * exp(-3 * max(0, void - 0.05))` | 20% |
| Stretch | The ratio `r` of the singular values of each triangle's world to UV map, weighted by its world area | `100 * exp(-2 * mean(ln r))` | 30% |
| Density | The coefficient of variation `CV` of `sqrt(UV area / world area)`, weighted by world area | `100 * exp(-2 * CV)` | 15% |
| Defects | Missing or non-finite UVs, faces without UV or world area, unexpected overlaps | 100 with none, else 0 | 25% |
| LOD0 match | Three points inside each triangle, looked up on the same mesh group at LOD0; the share of the world area whose UVs agree | 100 × the share | 10% |

- **Packing** takes four samples a cell on a grid of 256 × 256. Overlapping triangles cover a sample once. A full rectangle of
  any shape can score 100, and the empty space outside the bounding box costs nothing. The 75% target leaves room for padding
  and irregular charts. It is a rule of thumb. A very thin triangle can fall between the samples.
- **Stretch and density** do not change when the whole layout is moved or scaled evenly. A collapsed face counts as a ratio
  of 10¹² in the mean.
- **LOD0 match** looks within 1% of the diagonal of LOD0's bounds, and takes the UVs as the same within 1% of the diagonal of
  LOD0's UV bounds. Another triangulation does not cost anything. A group LOD0 does not have lowers the coverage. When nothing
  can be compared the bar says "LOD0 match: none" and why, and the total is divided by the other four weights.

## Caps

A good mean over the area can hide a few very bad triangles, so some findings cap the total:

| Finding | Total at most |
|---|---|
| A channel missing or with invalid values, or no triangles | 0 |
| Collapsed faces, faces without world area, any stretch over 100 | 39 |
| An unexpected overlap, any stretch over 16 | 49 |
| Packing below 20 (a packing scan that ran out of its budget counts as 0), LOD0 match below 60 | 59 |
| Any stretch over 4, density below 40, an overlap scan that ran out of its budget | 69 |
| Packing below 40, LOD0 match below 80 | 79 |

Green starts at 80, yellow at 60; below is red. The packing scan stops after 16 million visits of a grid cell (four samples
each), the overlap scan after 2 million triangle comparisons.

## Which overlaps are allowed

Only one that a Reverse UV transfer recorded, on the lightmap channel. The relation (`ReverseUvAudit.ProvenanceEntry`) must
belong to this mesh, with the same number of faces and one identity only. Both faces must be inherited (the lower one may
have been placed by projection), in the same chart, the lower one in a lower layer, the upper one marked as an
intended overlap, and the saved relation must name exactly this pair. The option that allows overlaps is not enough. The panel
counts allowed and unexpected pairs. A mirrored island is fine; a fold whose sides overlap is found.

Two traps, each with its test:

- Positions are taken before they are rounded into world space. With an object far from the origin (300 and 1,000,000 units in
  the test), rounding would change the stretch of small triangles.
- The overlap test normalises the atlas in double precision. Rounded to 32 bits, chart borders that nearly lie on one line
  can cross.

Quad surfaces are cut into triangles on the copied arrays, by the same diagonal as the topology view. Lines and points are left
out.

## What it does not see

- Padding in the baked texels, Bakery's or Unity's scale and offset, materials, the lighting itself.
- The order of an ordered bake: an allowed overlap only says that the overlap was intended.
- The shape of the texture: UVs are read as a square lightmap. A layout made for a rectangular texture shows stretch it does not
  have.
- Every point: three samples a triangle cannot vouch for all of it, and two surfaces in one place with different UVs can be
  taken for each other in the LOD0 match.

A LOD with a layout of its own scores low on LOD0 match on purpose, even when its own unwrap is good.

## How to measure

`LightmapUvQualityTests` covers the formulas, the caps, the overlap rules, the LOD0 match, cancel, the budgets and the panel's
cache.

Two variables replay saved transfer results:

- `MESHLAB_QUALITY_SCORE_FIXTURES`: the output folder of an earlier forward and reverse benchmark run, with the binary snapshots
  `Cafe_Table_A_01`, `Modern_Kitchen_A` and `kamaz_Off`, and `junction/table-improved-{exclusive,overlap}` with their audits.
- `MESHLAB_QUALITY_SCORE_OUTPUT`: the folder for a JSON file per model.

The replay measures eight forward results and six reverse results of the table under both overlap rules, and compares the
allowed pairs with the saved audit. The [Kamaz benchmark](../Transfer/COMPARISON.md#kamaz-typhoon-benchmark) writes the same score
for each LOD of its forward and reverse chains.
