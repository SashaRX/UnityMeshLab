# Transfer Pipeline — Experiments & Lessons

## Splitting a target's faces at donor seams is removed — 2027-01-01

Since the donor-seam trial keeps every target's triangles, the older way (cut the target's
triangles where a face crosses two donor charts, in up to three passes, then undo the cuts
whose pieces were all refused) stood behind `splitFacesAtDonorSeams`, a field only tests set.
It is gone with its passes (`PrepareForwardSeams`, `ForwardUvRejectedCuts`, the continuity
step) and the half of `RecoverForwardSurfaceAsync` that only it used. The trial is that
recovery alone: defective faces go onto the donor, none is cut.

No layout changes: the removed code could not be reached from the window, from Prepare or from
a command. Reverse UV keeps its own cuts at donor seams (`RefineAtDonorSeams`). To compare with
the subdivision again, take the code from 1.2.664.

## Texture proportions: the base texture of a shader that declares no main one — 2026-12-24

**Correct for texture shape** (on by default) took the texture from
`Material.mainTexture`. A shader with neither a `[MainTexture]` property nor `_MainTex`
(custom Shader Graphs with `_BaseColorMap`, `_AlbedoMap`, `_Albedo`, or a `_BaseMap` that
is not marked) counted as having none, and the whole mesh went without the correction.
The metric now looks by those names, as the FBX save does for its materials.

What changes: a mesh with such a material and a texture that is not square after tiling
gets another UV2 layout at its next repack, its islands in the texture's proportions. A
mesh one of whose materials was unresolved for this reason may now be corrected as a
whole, or be left alone because its materials' proportions differ. Every material whose
`mainTexture` gave a texture gives the same one as before, and a square texture gives the
scale 1.

One test (a 1024x2048 texture under `_BaseColorMap`), which fails without the change. The
furniture corpus has not been run, and nothing was run in Unity.

## The weld by position takes -0 and +0 as one coordinate — 2026-12-24

`MeshGeometry.WeldPositions` told -0 from +0 on a small mesh and on any mesh that held a -0, while the weld of the island
fill in 3D, the pieces of LOD Gen, the elements of Vertex Paint and the reference charts of UV2 Transfer
(`ExactVector3Comparer`) and the plugin's remap for large meshes took them as one. A mesh mirrored on an axis holds -0 on
one side of its seam and +0 on the other: the shared weld left the seam open there, the others did not.

Now every weld by position has the one rule. What can change is what is made from a mesh that holds both zeros at one
place: its open edges, chart topology and merged charts (`UvTopology`, `UvChartMerge`, `UvChartRelax`), closed parts and
their collision, and the remesh of it. A mesh without a -0 gives the same slots as before, and one with a -0 may now take
the plugin's remap. Not measured: the furniture corpus has not been run with this change.

## Hierarchical UV2: islands the deepest LOD lacks, islands past their chart, tubes away from the origin — 2026-12-25

A review of the two entries below, with the same kind of harness (stages C to E3 run outside Unity
with the native packer). Three cases they did not cover:

- **The tolerance at the angle limit held only near the origin of the scene.** Shells are made in
  world space, and the rounding of a face normal grows with the distance of its corners from the
  origin over their size. The share of twelve-sided tubes (200 per cell, random places) that stayed
  one shell with the 0.0001° of that entry, and with 0.01°:

  | Radius | at the origin | 2 m away | 10 m away | 50 m away |
  |---|---:|---:|---:|---:|
  | 2 cm | 100 → 100% | 14 → 100% | 3 → 100% | 0 → 56% |
  | 10 cm | 100 → 100% | 70 → 100% | 10 → 100% | 2 → 100% |
  | 50 cm | 100 → 100% | 100 → 100% | 65 → 100% | 11 → 100% |

  Without a tolerance it was 0 to 8% everywhere. The tolerance is 0.01° now, and normals and areas
  come from positions turned and scaled but not moved, so only the distance from the model's own
  pivot counts: the column "at the origin" holds wherever the model stands.
- **A finer face without a corner of the canonical mesh took the nearest chart by itself.** An island
  whose border bulges past its simplified chart, closer to a neighbour's, lost its outer faces to that
  neighbour (6 corners of 1728 torn off in a two-island board). A face now follows its own UV0 island;
  only an island that lies in several charts is divided. This also keeps both halves of a quad together.
- **An island that only finer LODs have had no chart.** It was placed by another island's transform:
  outside the atlas for all its 216 corners in a one-island board, before this work as well. Such an
  island is packed as a chart of its own now, taken from the deepest level that has it; one within
  Stage D's limits for tiny shells is not. The atlas holds more for it: density went from 129 to 105
  texels per unit in the two-island board. Its texels count as not contained in the cross-LOD metric,
  since the canonical level has nothing there.

The lookup of a packed corner goes by the UV0 value the meshes hold. The scaled value was worked out
by two expressions, which the editor's Mono may round differently.

One limit stays, and it is an old one: mirrored halves of one shell that share the same UV0 are one
chart to xatlas, so they lie on each other in UV2. Stage E3 takes them for neighbours and reports no
overlap.

## Hierarchical UV2 and rounding at the shell angle limit — 2026-12-24

A two-strip control used a regular twelve-sided tube on the canonical level and sixteen
sides on LOD0. At the inclusive 30° limit, rounding in the normal dot products split
the twelve sides into three shells. Stage D assigned the whole fine shell to just one of
them. The chart placement was accurate within each domain but could not align the part
of the fine mesh outside its parent.

Stage C allowed 0.0001° at the inclusive threshold, with the original endpoints (0.01° since the
entry above). `ARegularTubeAtTheShellAngleLimitKeepsOneDomainAcrossLods` also checks that a 29.9°
limit still yields twelve separate shells on the coarse level.

The same standalone harness as the per-island experiment below, side 128, padding 4.
The original build had 96 out-of-bounds fine corners. Per-chart placement alone left 60
with 61.45% containment. With the angle tolerance the tube has one domain, no corners
outside the square and 100% containment. In the 512 px comparison, Chair went from 54
domains to 50 with zero overlap in both runs. Cabinet and the truck retained identical
UV2. This changes layouts at the threshold. No Unity or private furniture corpus run.

## Hierarchical UV2 keeps each island of a lighting domain in its packed place — 2026-12-24

A material boundary keeps two domains apart. Within a domain xatlas can still pack several
UV0 islands separately. Fitting one affine across those islands moved even the canonical LOD
away from the native layout. Both levels could then agree perfectly on the wrong UV2.

Stage E1 now fits the two axes per native chart, using `xref` for the input corner and
ignoring the no-chart sentinel. The canonical shell still sets one area scale. In a split
domain E2 reuses the packed corners exactly. A fine face with no shared UV0 corner found its
chart by the nearest canonical UV0 triangle to its centre (by its UV0 island since the entry
above). All three corners use one chart.
As before, the LODs must share the UV0 layout. Changing seams or stacking unrelated islands
at the same UV0 coordinates is outside that assumption.

Local before/after, outside Unity. A .NET harness ran the C–E code with stand-ins for Unity
types and scheduling, the repository BVHs and the xatlas part of the Linux bridge built from
the PR. Error is the maximum Euclidean distance in requested pixels from a final canonical
corner to its native output after square normalisation. Overlap is Stage E3's texel count.

| Input | Requested side / padding (px) | Split domains | Error before → after (px) | Overlap before → after |
|---|---:|---:|---:|---:|
| Four-strip tube | 64 / 4 | 1 of 1 | 35.59 → 0 | 0 → 0 |
| Four-strip tube, packed side 72 | 64 / 12 | 1 of 1 | 43.36 → 0 | 0 → 0 |
| Synthetic LodFurnitureShapes.Chair | 512 / 4 | 3 of 54 | 4.04 → <0.00005 | 0 → 0 |
| Synthetic LodFurnitureShapes.Cabinet | 512 / 4 | 4 of 54 | 221.99 → <0.00005 | 273 → 0 |
| Single truck mesh, 148 triangles, FBX read in Blender | 512 / 4 | 14 of 66 | 278.77 → <0.00005 | 19,445 → 0 |

Only the tube compares LODs. `FourUvStripsInOneShellKeepTheirNativePlacesOnBothLods` uses
32 and 256 triangles, reversing strip order. At 64 / 4 the minimum gap went from 1.23 to
9 px. Density was 14.74 and 14.71 texels per world unit after the fix, with 100% containment.
When the square grows, effective density and padding still scale together by requested / packed
side. The other meshes used a single canonical level. Unity EditMode and the private furniture
FBX corpus were not run.

## Reverse UV, Fill the square: a denser try that fails its audit is only not taken — 2026-12-24

With Fill the square on, the atlas packed at the density asked for is packed again at 1.5
to 8 times that density, and a tighter one is kept. The audit of such a try throws when it
stays incomplete, and nothing in the loop caught it: the run ended with no lightmap UVs
for any LOD, although an audited atlas was in hand. The try is now refused with a line in
the log, as the alternative pack of Details may overlap is, and the next density goes on.

Three charts of 16–39 × 8–18 px, each under a detail of its own shape, with a budget of
1 to 48 comparisons for each audit: with 17 to 32 comparisons Fill lost the atlas that the
same run without Fill gives; now it never does. 246 packs of random families within the
budget, half of them with Fill on, are the same to the last bit. Run outside Unity only;
the furniture corpus has not been run.

## Reverse UV, Details may overlap: the rectangle pack gives back what it checked — 2026-12-24

The same loss as in the entry below, in the pack by rectangles, which this mode weighs
against the native one: it looked for each family's place with the check that mends a
face too thin for Float32, then worked the coordinates out again without the mending. The
audit after it found the collapsed face and dropped the whole candidate, so the native
layout stayed although the other was tighter. The check runs once more on the coordinates
that are given back.

The bench of the entry below in this mode, 36 packs: 19 atlases come out smaller, by 11 %
on average and 20 % at most (bounds in px²), and 17 are the same to the last bit.

The strip of the default mode is packed by the same code and keeps its coordinates as
they were: it is placed once more, and mended there. Run outside Unity only; the
furniture corpus has not been run.

## Reverse UV: the strip of the thinnest families is packed as it was checked — 2026-12-24

A face a few millionths of a pixel thick loses its thickness at most places of an atlas,
where Float32 has no step that small. The check of a family's place gives it one again by
moving a corner less than 0.01 texels (`ReverseUvShellPrecision.Stabilize`), in the
coordinates it is handed. Families that find no place this way are packed as one strip
near the origin and placed with the others once more; there the check was handed a copy
of each family, so what it mended was lost. The atlas went on with the collapsed face,
its last audit refused it, and the run ended with no lightmap UVs for any LOD. The strip
now takes what the check mended.

20 to 79 families of 4–44 × 4–24 px, one in four with one to four needles of its whole
width, twelve seeds a row, final pack of the default mode through the native packer:

| Needle | refused before | refused after |
|---|---|---|
| 2e-6 px | 4 of 12 | 0 |
| 4e-6 px | 4 of 12 | 0 |
| 8e-6 px | 0 of 12 | 0 |

The 28 layouts that packed before are the same to the last bit. Run outside Unity only;
the furniture corpus has not been run.

## Reverse UV: a repaired shell keeps the hand its healthy faces have — 2026-12-24

With "Details may overlap" a shell with faces over the stretch limit is unfolded anew
and laid back where its healthy faces were: a turn, a scale and, when needed, a turning
over, fitted to those faces by least squares. The fit without turning over was tried
first and taken as soon as every healthy corner stood within the boundary tolerance
(0.25 texels). Where the healthy faces are a sliver, both fits pass, and the first one
may lay the rest of the shell mirrored, on the wrong side of the sliver. The one that
stands closer is taken now, by the fit every other shell uses
(`ReverseUvTransfer.FitShell`).

Only shells whose healthy corners fit both ways within the tolerance can change. Test:
a healthy face 10 × 0.1 texels under a repaired one 4 texels tall, in both hands. Run
outside Unity only; the furniture corpus has not been run.

## Cut narrow junctions: rounding is no corner — 2026-12-24

A cut starts at a border vertex where the chart turns inwards. The test allowed a
relative 1e-6, while Float32 alone bends a straight border of short edges by several
times that when the chart is turned against the UV axes, so about every other border
vertex counted as a corner. The test (`UvJunctionCuts.Border.Reflex`, one for the
cuts along edges and for Reverse UV's cuts through triangles) now takes off what the
rounding of the vertex's own UV can do: 4.8e-7 of its distance from the UV origin,
times the two edges. 4.8e-7 is four times Float32's step: the UVs are rounded by the
import, by the metric scale and by a sewing.

The cuts through triangles had the same trouble twice more. A cut line that ends at the
corner across from it passed that corner by with the rounding and ran on along the
border; it now ends there. And two corners across from each other give the same line
twice: the second was dropped only when both agreed to an angle of 1e-5, which short
edges miss. The ends of the two lines decide now.

A T of 600 triangles (bar 60 × 3, stem 2 × 60, UVs in [0,1]), before → after. Charts /
cut edges along edges, and charts / cut lines through triangles:

| Turned by | along edges | through triangles |
|---|---|---|
| 0° | 2 / 2 → 2 / 2 | 2 / 1 → 2 / 1 |
| 17° | 19 / 38 → 2 / 2 | 2 / 19 → 2 / 1 |
| 30° | 29 / 58 → 2 / 2 | 2 / 32 → 2 / 1 |
| 45° | 32 / 65 → 2 / 2 | 2 / 42 → 2 / 1 |
| 211° | 52 / 116 → 2 / 2 | 3 / 57 → 2 / 1 |

Past 64 lines the cuts through triangles were given up whole, so a larger chart lost
them when turned. U, T, F, E, H, O, X and C at three subdivisions now have the charts
and cuts along edges of the unturned shape at the angles of the test.

300 random shapes of bars on a grid, each also turned by a random angle: unturned, not
one changes. Turned, those with another number of charts than unturned go from 90 to 34
(along edges) and from 56 to 42 (through triangles), the cut lines from 1,551 to 784
(unturned 866). What is left are ties: two cuts of one length at a corner, where the
rounding decides.

Not cured: far from the UV origin `BorderRun`'s own 1e-5 straightness test ends a
border's run early and a turned chart may get no cut. The option is experimental and
off by default. Run outside Unity only; the furniture corpus has not been run.

## Transfer: the bad faces of a LOD with quads are rescued too — 2026-12-24

The rescue that follows the forward transfer (overlapped, collapsed or over 4:1 faces
projected onto the source) cleans both meshes first, and the cleaning refused every
submesh that is not triangles: with quads in LOD0 or in the LOD (Keep Quads, which the
tool's own rebuild of an FBX turns on) the trial ended at once with the warning
"Reverse UV supports triangle submeshes only" and the faces stayed bad. A quad is
now read as its two triangles, in the order of `Mesh.triangles`, which the rest of
the rescue and Reverse UV work on; only lines and points are refused. The rescued
LOD has triangles, as a rescued LOD always had.

Models imported as triangles do not change. A LOD with quads now takes the rescue on
the same terms as its triangles do. The option-free path changes, so the first thing
to look at in Unity is a re-saved furniture FBX with quads: not done here. Run
outside Unity only; the furniture corpus has not been run.

## Repack: a piece that did not fit is tried again once its neighbour changed density — 2026-12-24

**Sew cut pieces** and **Unfold mirrored halves** lay one shell against another
(made up to twice larger or smaller) and never tried a refused pair again. The pair
was remembered by the smallest vertex of each group, which a join keeps: of three
strips side by side at UV densities .1, .3 and .2 the first refuses the second (three
times as dense), the second is laid against the third and has its density from then
on, and the first, which now fits, was still refused. In another vertex order the
same wall was sewn whole.

Of two joined groups the one that stays now keeps what was refused to it, since its
edges stay where they are, and what was refused to the other one is forgotten. The
log's pairs left apart are those of the groups that are left at the end. All six
vertex orders of the strips give one island (before, the orders with the second
strip ahead of the third did not); the walls and the counts of the other tests are
as they were. Only a surface with pieces of several densities changes. Run outside
Unity only; the furniture corpus has not been run.

## Transfer: a small source whose chart was evened out is still a candidate — 2026-12-24

A target laid out as a merged shell is tried on every source on its texture region and takes the
best candidate. A source of 16 faces or fewer has no 3D tree, so the similarity of its UV0 → UV2
was its only candidate. Where ARAP has evened out a stretched chart that chart is no similarity of
its UV0 any more: the fitted one reaches over the neighbouring charts and is refused, the source
is left without a candidate, and the shell takes the lightmap of another part on the same
texture, however far off, with the status Accepted. Models over half a metre had this before; the
collapse test of 2026-12-23 brought it to the smaller ones.

Such a source, its residual over `similarityResidualTolerance`, gets a tree when it is first asked
for and is projected onto as a large one is.

692 made-up models laid out outside Unity, 1,192 runs at 512 with one vertex per corner: 1,163 give
the same UV2 as before, 29 differ.

| | before | now |
|---|---|---|
| faces laid out on another chart than their own | 13,273 | 13,256, fewer in 5 runs, more in none |
| stretched faces | 20,242 | 20,163, fewer in 14 runs, more in none |
| overlapping area, in atlases | 32.5 | 12.7, less in 8 runs, more in 3 |
| vertices without UV2 | 280 | 298, more in 4 runs of two wheels whose parts share one texture |

Two real models: nothing changes with one vertex per corner (144 runs). With the vertices joined 33 of
72 runs differ: 26 shells more get a UV2 and 1.3 % more pairs of faces overlap.

The furniture corpus has not been run on this. Run it before a release.

## Symmetry split: a copy cut by the other diagonal is one copy, not two — 2026-12-24

`DetectFoldCount` counts the faces that lie on a face in UV0 and stand apart in 3D, one for each
turned copy of the shell. A mirrored half whose quads are cut by the other diagonal, as a
triangulation of the whole mesh leaves it, lies on the face with two triangles: every face of an
ordinary fold said "turned 3 times", and the shell was cut into 3 sectors round its middle unless
one of them came out empty. Before "a turned copy has to lie on the face" the neighbours it counted
spread the votes, and some of these shells fell under the 30 % the cut asks for and were halved.
Faces that go on into each other over an edge without lying on each other are one copy now.

A strip of 3,200 faces lying flat, 20 m long, folded in the middle, UV0 0.2 wide, fixed distances:

| the far half's quads | before "a turned copy has to lie on the face" | after it | now |
|---|---|---|---|
| mirrored | 15 sectors | 2 halves | 2 halves |
| cut like the near half's | 15 sectors | 3 sectors | 2 halves |

692 made-up models with their vertices joined, laid out outside Unity, with one to three LODs:

| | fixed distances, before | now | Island size, before | now |
|---|---|---|---|---|
| models cut otherwise | | 35 | | 102 |
| islands of the source | 11,537 | 11,494 | 12,054 | 11,851 |
| overlapping pairs in the source's UV2 | 173,464 | 172,325 | 79,002 | 50,509 |
| LOD faces with no area in UV2 | 38,168 | 24,895 | 42,552 | 27,469 |
| LOD faces laid out on another chart than their own | 114,871 | 110,451 | 127,404 | 120,498 |

To count by the area covered instead was tried first. With Island size the search finds one of the
two triangles of some copies, which is half a copy by area: rings of 10 and 12 copies became 7 and 9.
Not taken.

A mirrored shell with one vertex per corner is not cut at all, as before: its halves are apart.

The furniture corpus has not been run on this. Run it before a release.

## Strip transfer: an upright strip is laid into its own plane — 2026-12-24

`IsRibbon` finds a shell's two long axes by iterating the covariance matrix, the second on what
is left of it without the first. That iteration started at right angles to the first axis and
to up. For a strip in an upright plane, a belt on a wall, that is the strip's own normal: in
the XY and the YZ plane of the mesh what is left of the matrix gives zero for it, the iteration
stopped there, and the "plane" of the strip was seen edge on. Every face in it was without area
and the candidate was skipped, with a warning in the Console. In a plane turned about Y the
rounding let it go on. The start is the longest column of what is left of the matrix now, a mix
of the directions the shell still spreads along.

The spread along that normal is also what the shell's width was taken for, so any flat shell in
those planes was a ribbon, however wide:

| flat sheet, length : width | along : across | before | now |
|---|---|---|---|
| 10 : 1 | X : Y, Y : X, Z : Y | ribbon, second axis along the normal | ribbon, axes in the sheet |
| 10 : 1 | X : Z, Y : Z, Z : X | ribbon, axes in the sheet | the same |
| 1.4 : 1 | X : Y, Y : X, Z : Y | ribbon | no ribbon |
| 1.4 : 1 | X : Z, Y : Z, Z : X | no ribbon | the same |

What changes: source shells that lie on themselves in UV0 and stand upright along an axis of
their mesh have one candidate more where they are long, and none tried in vain where they are
not.

The furniture corpus has not been run on this. Run it before a release.

## Strip transfer: small faces give their UV2, not that of a corner — 2026-12-24

For a long, narrow source shell that lies on itself in UV0 one of the candidates ("strip-param")
lays both shells into the plane of their two long axes and takes each vertex's UV2 from the
source face there, one on the vertex's side of the strip first. Two limits of area in it were
in square metres:

- the nearest point on a face was looked for by a copy of `PointToTri2D` that gave corner A for
  every face under half a square millimetre, the limit `TriangleBvh2D` was once rid of;
- a face under some 5 mm² had no normal (`Vector3.normalized` stops at a length of 1e-5), so on
  a thin belt the side was not looked at and the back could win.

The search is `TriangleBvh2D.FindNearestNormalFiltered` now, the normals come from
`MeshGeometry.UnitDirection`. A strip of 40 x 3 cells whose UV2 counts the cells, 200 vertices
at random places on it, alone and with a second side a tenth of a cell behind it:

| cell | error before, in cells (mean / worst) | different UV2 before | from the wrong side before | now |
|---|---|---|---|---|
| 10 mm | 0 / 0 | 200 of 200 | 0 | 0, 200 of 200, 0 |
| 1.1 mm | 0 / 0 | 200 of 200 | 40 | 0, 200 of 200, 0 |
| 0.9 mm | 0.47 / 1.12 | 94 of 200 | 0 | 0, 200 of 200, 0 |
| 0.5 mm | 0.47 / 1.12 | 94 of 200 | 4 | 0, 200 of 200, 0 |
| 0.2 mm | 0.47 / 1.12 | 94 of 200 | 6 | 0, 200 of 200, 0 |

1,000 vertices against 5,000 faces took 2.2-2.5 s outside Unity and take 3-50 ms, some 250 ms
where no face looks the vertices' way. On 200 vertices over 300 loose faces of every direction
the distance found is that of a search through all of them.

What changes: shells of that kind with small faces, where this candidate now can win over the
others and was wrong when it won. Where several faces cover a place, rounding chose between
them before and the order of the search does now.

The furniture corpus has not been run on this. Run it before a release.

## Symmetry split: the faces round UV0's origin are counted once — 2026-12-24

The two searches for shells that lie on themselves look for a face's copies in the nine UV0
cells round its own, and found a cell by a hash of its two numbers, the XOR of each times an
odd factor. For the cell at UV0's origin that hash is the same for opposite corners, (-1, -1)
and (1, 1), (-1, 1) and (1, -1): a copy in one of them was counted twice, for the number of
turned copies and in the vote on the axis and the place of the fold. No other cell has two
neighbours with one hash. The grid is keyed by the cell now (`GridKeyComparer.Cell2`).

600 random models of up to 7 islands each, folded strips, rings of 2 to 6 copies and plain
sheets, laid round UV0's origin so that most have faces in that cell:

| | shells after | over themselves after | vertices | models cut otherwise |
|---|---|---|---|---|
| fixed distances, before and now | 5,044 | 890 | 229,677 | 0 |
| Island size, before and now | 5,236 | 322 | 229,955 | 0 |

What changes: nothing that was found. In theory a small shell most of whose faces lie in the
first hundredth of UV0 can be cut at another place.

The furniture corpus has not been run on this. Run it before a release.

## Symmetry split on every LOD: a shell no parameter fits is looked at on its own — 2026-12-24

With "Separate on every LOD" a LOD's shells are cut by the source's parameters, found by the
shell's bounds in UV0 rounded to a hundredth. A shell whose UV0 drifted past that fits none.
The search for folded shells ran only when no shell of the mesh had fitted, so one that did
left the others folded. It runs now on every shell the parameters did not cut. The match by
rounded bounds (`groupId`) is as it was: a wider one needs a limit nobody has measured.

| LOD | before | now |
|---|---|---|
| two folded strips, one shifted by 0.02 in UV0 | 1 cut, 3 shells | 2 cut, 4 shells |

What changes: LODs with "Separate on every LOD", which shows only with Show Debug UI and is
off by default.

The furniture corpus has not been run on this. Run it before a release.

## Symmetry split: a turned copy has to lie on the face, not beside it — 2026-12-24

Before a folded shell is cut in halves, `DetectFoldCount` asks whether it is a part turned N
times on one place of UV0: for 50 faces it counts those within 0.01 in UV0 that stand apart
in 3D, and N is the count most of them have. Round a face's copy stand the copies of its
neighbours, and where the faces are smaller than 0.01 in UV0 those were counted too: an
ordinary mirrored shell of a dense model was "turned" 7 or 40 times and cut into so many
sectors round its middle. A copy has to share area with the face now, as it has to in the
search for halves.

A strip folded in the middle, in the default distances:

| shell | before | now |
|---|---|---|
| 1,600 faces, 2 m, UV0 0.1 wide | 2 halves | 2 halves |
| 3,200 faces, 20 m, UV0 0.2 wide | 14 sectors | 2 halves |
| 6,400 faces, 2 m, UV0 0.3 wide | 7 sectors | 2 halves |
| 40,000 faces, 2 m, UV0 0.3 wide | 40 sectors | 2 halves |

600 random models of up to 30 islands, two fifths of them folded strips and a fifth rings of
3 to 7 copies, 5,581 of 9,300 shells over themselves in UV0:

| | shells after | over themselves after | vertices added |
|---|---|---|---|
| fixed distances, before | 22,462 | 7,067 | 79,397 |
| fixed distances, now | 20,339 | 7,093 | 68,042 |
| Island size, before | 20,382 | 7,199 | 68,714 |
| Island size, now | 19,949 | 7,191 | 65,037 |
| Island size, now, with the distance below | 18,641 | 7,410 | 58,998 |

The last row is what was tried first for "Island size": that search asks for 0.125 m whatever
the model, the search for halves for 3 % of its diagonal, and the difference had been noted
as a fault. With the model's size in both, small turned parts of a large model stay folded,
and the neighbours it was to keep out are out by the area. Not taken.

What changes: the next run on models with mirrored shells whose faces are smaller than 0.01
in UV0, in both kinds of distance: fewer islands and fewer seams. A saved UV2 stays as it is.

The furniture corpus has not been run on this. Run it before a release.

## Symmetry split: a shell on one colour of a palette is judged by a sample — 2026-12-24

`DetectBinarySplits` asks for each face which faces within 0.01 of it in UV0 lie on it. A
shell whose whole UV0 sits in one swatch has every pair of its faces there: 30,000 faces
are 450 million exact intersections, on the main thread, with no way to stop it, and once
per distance in "Best of three". Two changes:

- A face with no area in UV0 is left out. It lies on nothing, but the intersection of a face
  with a point came out as the whole face, so a clean shell with one collapsed face on it was
  called folded and that face was cut off.
- Up to 4 million pairs a shell every face is asked, as before; past that every k-th, each
  against all the others, so that the votes for the axis and the mean of the fold are those
  of a sample.

A strip folded in the middle, cut in halves at the fold in every case (outside Unity, .NET 8,
a busy machine):

| shell | before | now |
|---|---|---|
| 10,000 faces, 2 m, in 0.0025 of UV0 | 2.3 s | 0.4 s |
| 20,000 faces, 40 m, in 0.002 | 14 s | 0.4 s |
| 30,000 faces, 2 m, in 0.0025 | 18–25 s | 0.4 s |
| 200,000 faces, 2 m, in 0.0025 | not run | 1.0 s |

600 random models of up to 30 islands (5,254 cuts), none past the 4 million: every vertex,
triangle and shell the same.

What changes: a shell past 4 million pairs where only a hundredth of the faces are folded
over may stay whole, and one with collapsed faces on a clean part is no longer cut there.

The furniture corpus has not been run on this. Run it before a release.

## Validation: the overlap check takes its pairs from the atlas scan — 2026-12-24

`TransferValidator.DetectUv2Overlaps` held every face of a UV2 shell against every face of
every shell whose box met its own, in floats, and left a pair of shells with over 500,000
pairs of faces out without a word: two charts of 710 faces lying on each other were "Good
for baking". It now takes the faces of different shells that share area from
`UvAtlasDiagnostics.Measure`, as the transfer's own checks do. Shells that only touch share
none; before, a rounding error could make the two sides of a hard edge overlap.

Outside Unity (.NET 8, a busy machine, so the times are rough), pairs of shells / faces
marked:

| layout | before | now |
|---|---|---|
| two charts of 800 faces on one place | 0 / 0 | 1 / 1,600 |
| two charts of 1,152 faces on one place | 0 / 0 | 1 / 2,304 |
| a chart of 16 × 16 quads cut by hard edges, turned by 17° | overlaps itself | 0 / 0 |
| 365 turned charts of 200 faces, none on another | 0 / 0, 22 s | 0 / 0, 0.5 s |
| 50,000 cards of 2 faces, none on another | 0 / 0, 17 s | 0 / 0, 0.6 s |
| 600 random layouts of up to 40 charts under the old limit | | 590 the same; in 10 a sliver at an edge is one or two faces fewer |

The scan may compare `GroupedShellTransfer.OverlapScanBudget` pairs of faces of different
shells; pairs inside a shell are not counted (`chargeSameChart: false`, here and in
`CompareShellUvOverlap`), or a fan of 3,000 faces round one corner used the budget up with
itself, and the transfer took a clear neighbour for an overlap. A heap of faces past that
is reported as `overlapScanUnfinished`: the counts are the least there is, and the
verdict on Check & Save says so instead of "Good".

What changes: reports only, no UV. The benchmark's `overlapShellPairs` (a penalty in the
score) and the rows of the synthetic reference rise on models with large charts on one
another and fall where hard edges cut a chart; scores from before and after this date do
not compare on such models. The furniture corpus has not been run on this. Run it before a
release.

## Repack: ARAP's collapse test measures the chart against its own surface — 2026-12-23

ARAP's layout of a stretched chart is refused as collapsed when it covers under 0.3 of what
it should. It was held against the bounds of the UV0, but the layout is in the model's
metres: a plate under half a metre with an ordinary UV0 was always "collapsed", so the
stretched charts of small models were never repaired. The summed area of the layout's
triangles is now held against the summed area of the same triangles on the surface.

The longest edge against the shortest, each by its length on the surface:

| chart | UV0 | before | now |
|---|---|---|---|
| plate 0.05, 0.1, 0.3 m wide, UV0 of 1 × 0.5 | 2.00 | refused, 2.00 | 1.00 |
| the same plate 0.5, 1, 3, 30 m wide | 2.00 | 1.00 | 1.00 |
| sphere patch of 0.1 m radius, UV0 of 1 × 0.5 | 3.70 | refused, 3.70 | 1.32 |

What changes: the next repack of a small model with stretched charts. A saved UV2 stays as
it is. `UvShellTopologyRepair.NormalizeSeed` scales its input to get past the old test; it
no longer has to, and is left as it is.

The furniture corpus has not been run on this. Run it before a release.

## Repack: the circle a collapsed chart starts from is turned the chart's way — 2026-12-23

A chart with a collapsed UV0 starts ARAP from its boundary laid on a circle. The walk round
the boundary takes its direction from the order of the triangles, so the circle holds the
chart or its mirror image. ARAP only turns triangles; from the mirror image it has to
unfold the chart through itself. The seed is now turned over when its signed area is
negative, and a mirrored chart whose other faces are all collapsed is turned over at the
start as a wholly mirrored one is, instead of going to the circle.

The longest edge against the shortest, each by its length on the surface (1 is the surface
itself), with the triangles starting at their first and at their second corner:

| chart | rounds | before | now |
|---|---|---|---|
| plate 10 × 10, collapsed | 10 | 1.00, refused | 1.00, 1.00 |
| plate 10 × 10, collapsed | 50 (a repack's) | 1.00, refused | 1.00, 1.00 |
| sphere patch 16 × 16, collapsed | 10 | 1.36, refused | 1.36, 1.36 |
| sphere patch 16 × 16, collapsed | 50 | 1.32, 1.32 | 1.32, 1.32 |
| bent sheet 40 × 40, mirrored, a corner collapsed | 50 | 1.00, 3.53 | 1.00, 1.00 |

The furniture corpus has not been run on this. Run it before a release.

## Transfer: the repair of a shell runs for a source of any size — 2026-12-23

A shell that comes out stretched, folded or over itself is laid out again only over a
source whose own UV2 is clean (`TransferMatchTrace.sourceAtlasRecoveryAllowed`). The scan
that shows it had 200,000 comparisons; a clean layout takes about ten a face, so past some
20,000 triangles it ended unfinished, which counts as not clean. The repair was off for
every shell of the model, and only the trace said so.

A chart bent along its middle, its LOD with normals along the wall (six vertices), and a
clean panel of N by N quads beside it in the source that has nothing to do with it:

| source triangles | off before | status | off now | status |
|---|---|---|---|---|
| 204, 7,204, 16,204 | none | Accepted | none | Accepted |
| 24,204, 45,004, 125,004 | 2 of 6 vertices, by 0.25 UV | Poor | none | Accepted |

The scan now has two million comparisons or 64 a face, whichever is more. The scans of
one target shell (`TransferCandidateQuality`, which a repack asks too) and of a shell
against its neighbours in the atlas had the same limit and take the same rule. A source
that still cannot be checked is named in the log.

Hypothesis H2 of 2026-10-21 (below) speaks of this gate: a repair that runs where it did
not can trade one metric for another. The furniture corpus has not been run on this. Run
it before a release, and look first at the models whose LOD0 is over 20,000 triangles.

## Transfer: pieces of one chart keep its source whatever their face count — 2026-12-23

Whether two target shells overlap in UV0 decides if they may share a source. It was
asked of every pair of their faces, up to 200,000 pairs; past that the answer was
"incomplete", which every caller takes as an overlap. Two pieces of a chart that do not
meet but whose bounds do (an L and the square it goes round) pass that count at some
450 faces each. Dedup then sent one of them to another source, on the same UV0 but
another place of the model, with the status Accepted.

Two panels 3 m apart on one texture region, the first cut into an L and a square by the
LOD, a grid of N by N quads each:

| N | sources before | vertices on the other panel's lightmap | sources now | vertices |
|---|---|---|---|---|
| 20 | 0, 0, 1 | 0 of 903 | 0, 0, 1 | 0 |
| 24 | 0, 1, 1 | 169 of 1,275, by 0.5 UV | 0, 0, 1 | 0 |
| 30 | 0, 1, 1 | 256 of 1,953 | 0, 0, 1 | 0 |

The faces that reach into both bounds now go through the grid scan of
`UvAtlasDiagnostics.Measure`, which compares some ten pairs a face, with a budget of two
million pairs or 64 a face. "Incomplete" stays for a layout whose faces nearly all lie
over each other, and still counts as an overlap (Shelf_C, 2026-10-09).

One answer changes below the old limit too: a face collapsed to a single point in UV0 no
longer counts as an overlap. It did when it belonged to the second of the two shells and
not when it belonged to the first.

The furniture corpus has not been run on this. Run it before a release.

## Transfer: a hinted shell's distance is measured as every other one's — 2026-12-23

A target shell that took its source from the previous LOD's hint kept the distance
between two centroids in metres, where every other shell keeps a mean squared distance
to the source's surface. Dedup weighs the two against each other: it keeps a shell on a
source another one claimed when the alternative is over 100 times farther (and over
0.05 m²). For a hint 2 cm away that limit was 2.0, a source up to 1.4 m off, where the
squared value gives 0.05, about 22 cm.

The hinted shell now keeps the measure of the surface search: the search's own when the
hint names the source it found, else the hinted source sampled the same way.

What changes: only a target with hints (a second LOD on) whose hinted source is claimed
by fragments merged before it, or shared by several claimants. The test holds a panel cut
in two and a patch on the same panel, hinted to it, the only other source half a metre
off: the patch was sent there, and stays now.

On 1,300 random models of 2 to 80 parts with two LODs each (made in code, run outside
Unity), whose true lightmap UV is known, the second LOD came out differently in 76: nearer
to the truth in 45, farther in 31. Storing the square of the centroids' distance instead of
the sampled one, the smaller change, came to the same (8 nearer and 6 farther against 10 and
7 on the first 300 models).

The furniture corpus has not been run on this. Run it before a release.

## Overlap split: a face's direction in UV0 is judged at the scale of its island — 2026-12-24

`SpatialPartitioner` cuts a UV0 island that overlaps itself by the normals of its faces, then
by the direction they run in UV0, then by the middle of their positions. The second cut took a
face under 1e-10 of UV0 area for one without a direction. A quad of a chart 0.0001 wide is
smaller than that, so a mirrored part on such a chart fell through to the third cut, which
finds the mirror only where it stands in the middle. The limit is now 1e-10 of the island's
own box, which `DetectOverlap` already measures by; an island as large as the UV square or
larger keeps the plain limit.

240 synthetic sheets with noise in their positions, folded, wound twice or shuffled in UV0:
the 200 with an island near the UV square's size are cut as before to the bit, and of 40
folded ones on a chart of a thousandth of it, 8 are cut otherwise. Run outside Unity; the
furniture corpus has not been run.

## Hierarchical UV2: the domain pack stays in one atlas, its islands are counted — 2026-12-24

Stage E1 of `HierarchicalRepack` had the fault of Pixels per UV Unit below: a density
and a resolution together, so xatlas laid the islands that did not fit into a second
atlas, on top of the first. It has the density alone now, and the layout stands in a
square, the side asked for where it fits, else the one the islands and their padding take,
with a warning. Synthetic LODGroups of boxes, LOD0, padding 4:

| Domains | side asked for | overlapping texels before | now | side now |
|---|---|---|---|---|
| 72 | 256 | 330 | 0 | 259 |
| 72 | 512 | 0 | 0 | 512 |
| 120 | 256 | 2832 | 0 | 284 |
| 120 | 512 | 0 | 0 | 512 |
| 360 | 256 | 6693 | 0 | 356 |
| 360 | 512 | 4136 | 0 | 539 |

Where the islands fit, the density is the one before; the places differ a little.

The work of the pack was measured with the number of faces for the number of islands: a
model of over 19 000 faces at 1024 px was refused, whatever it holds. The islands are
counted now, and brute force is on within its own budget only, as in the repack of UV2
Transfer: over about 480 islands at 1024 px the domains are packed by the heuristic.

At this step a domain whose shell has several islands in UV0 (a tube of four strips) is
packed as that many charts, but takes one placement, fitted over all of them. Its corners
stand up to 16 px from the packed ones. The per-island follow-up above addresses this.
This run used the native packer outside Unity and did not include the furniture corpus.

## Hierarchical UV2: one renderer per LOD for all stages, no gap in the cascade — 2026-12-23

Each stage of `HierarchicalRepack` looked for a LOD's renderer on its own, most of them
in the first slot only, while the check before them took the first renderer that has a
mesh. A LOD whose first slot was empty passed the check and got no UV2. Stage D went
from level N to N−1 and stopped at a level without a mesh: the shells of all finer LODs
stayed in no group, and their faces were written at (0,0).

The build now reads the renderer, the mesh and its arrays of every LOD once
(`ReadSourceAsync`), and the cascade walks the levels that have shells, so LOD0 is
matched to LOD2 over an empty LOD1. A mesh with Read/Write off is read through
`MeshAccess`. Four synthetic LODGroups whose levels all have a mesh in the first slot
give the same layout to the bit, outside Unity with the native packer; the furniture
corpus has not been run.

## Pixels per UV Unit: a density in lightmap pixels, in one atlas — 2026-12-23

With `RepackOptions.texelsPerUnit` set, the pack gave xatlas a density and a
resolution together, which had two faults:

- xatlas then holds its atlas to the resolution and lays the charts that do not fit
  into a second one, and the bridge does not say which atlas a chart is in: those
  charts came back on top of the first ones, in a result that was `ok`.
- The density was passed as typed while the resolution and the padding were multiplied
  by the internal oversample, so at the default 4× an island got a quarter of the
  pixels asked for, and another number after a change of the packing precision.

Now the density is multiplied by the oversample and the pack has no resolution, so one
atlas grows to what the charts and their padding need (`XatlasRepack.PackAtDensity`).
The library normalises the UVs by that tight atlas, which would blow a small layout up
over the whole lightmap and lose the density; so the layout is put back into a square:
the resolution asked for where it fits, else the power of two that holds it
(`RepackResult.resolution`), with a warning. The work budget is measured before the pack
on the side the charts are expected to fill to 75%, each as a square with its padding.

Synthetic atlases at 1024 px, in pixels of the lightmap. Three squares of 0.3, 0.2 and
0.1 UV units at 512 pixels per unit (154 px for the first), padding 4:

| Oversample | first island before | now | lightmap now |
|---|---|---|---|
| 1 | 155.00 | 155.00 | 1024 |
| 2 | 77.50 | 155.50 | 1024 |
| 4 | 38.75 | 153.75 | 1024 |

64 squares of 0.108 at 1024 pixels per unit (111 px each), padding 16:

| Oversample | overlapping pairs before | now | island before | now | lightmap now |
|---|---|---|---|---|---|
| 1 | 15 | 0 | 111.00 | 111.00 | 2048 |
| 4 | 0 | 0 | 27.75 | 111.75 | 2048 |

The heuristic packer needs more room than a bounded one that happens to fit, so a
layout close to the limit may take the next lightmap up where a row by row placement
would not. Only a model with the density set is packed otherwise than before; 0 is the
default, and 384 packs without it are the same to the bit. Run outside Unity with the
native packer; the furniture corpus has not been run.

## Largest Island is a limit in pixels of the lightmap — 2026-12-23

`RepackOptions.maxChartSize` went to xatlas as typed, while xatlas measures the
charts in the oversampled pixels it packs in (4 to one by default). A limit as long
as the lightmap, which has nothing to hold, cut the island to a quarter of it. The
limit is now multiplied by the oversample, in the pack and in its retry at the texel
density. A synthetic atlas, one island of 0.8 and 30 of 0.05 UV units at 1024 px and
4×, in pixels of the lightmap before the layout is scaled to it:

| Limit | long island before | now | long : short before | now |
|---|---|---|---|---|
| 0 (off) | 845.75 | 845.75 | 15.7 | 15.7 |
| 1024 | 255.75 | 845.75 | 4.8 | 15.7 |
| 512 | 127.75 | 511.75 | 2.4 | 9.5 |

Only a model with the limit set is packed otherwise than before; 0 is the default. A
saved limit holds at four times the length it did, which is what its label says. Run
outside Unity with the native packer; the furniture corpus has not been run.

## UV2 Transfer: Align to 4×4 blocks is gone, it aligned to no block — 2026-12-24

xatlas snaps islands to 4 pixels of the atlas it packs, which is *Packing precision* times
finer than the lightmap (4× by default), so the step was one lightmap pixel, not four. The
layout is then scaled by the packed side instead of the resolution and moved by the border
inset. Measured with the native library at 1024, 4×, packed 4236×3816: islands start at
lightmap pixels such as (930.33, 86.18), (910.99, 605.43) and (914.86, 323.08). The setting
took room (3 to 8 % by its own words) and a block of a compressed lightmap still mixed islands
wherever the space between them is smaller than a block.

It is off by default, and with it off nothing changes. A model whose saved settings had it on
is packed without it from now on, so its next run gives another layout; the UV2 it has stays
until then. A real alignment would move each island at the lightmap's own
resolution, after the scale and the inset, inside its padding (`UvChartClearance` measures the
gaps). The furniture corpus has not been run. Remesh & Bake has a setting of the same name
for its own pack, which this does not touch.

## Import: an extra vertex takes the UV2 of its own side of a seam — 2026-12-23

On each import `Uv2AssetPostprocessor.RemapByPosition` gives a vertex the saved UV2 at its position, told apart by UV0
where several share it. A mesh with more vertices at a place than the sidecar (an Optimize Mesh or a changed FBX after
the Apply, a seam split the import does not replay) has some left over, and these take a saved one another way.

- **What was wrong.** A left-over vertex first took the nearest saved vertex that no other had, "within 1 mm". The
  squared distance was compared with 1e-4, which is 1 cm: on a bolt or a moulding a free vertex of another chart is that
  near, and the triangle was stretched across the lightmap. With none free it took the first saved vertex at its place,
  whichever side of the seam that was on.
- **Now.** The limit is 1 mm (`MaxRoundingDistanceSquared`), enough for a position rounded to another 0.1 mm bucket. Past
  it the vertex shares the saved UV2 at its own place, or at the place nearest to it, of the vertex there with the nearest
  UV0. Where the FBX was moved by 1 mm to 1 cm after the Apply its vertices take their own side of a seam too, and the
  Console counts them as reused; before they took the free saved ones in the order they stood.
  The two sides of a seam rounded to another bucket keep their sides too, by UV0.
- **The comparisons an import may make.** They are limited (1,000,000 a mesh), and past the limit the mesh gets no UV2 at
  all. Vertices moved by 1 mm to 1 cm no longer use up the free saved ones, so a scan of every saved vertex for each would
  have reached the limit at some 100 moved vertices of a mesh of 10,000. The nearest is found through a `TriangleBvh` over
  the saved vertices, each a triangle of one point: a few dozen comparisons a vertex.
- **Not touched.** A vertex that finds a free saved one at its own position, as before.

Checked on made-up cases in `Uv2AssetPostprocessorTests`, outside Unity. The furniture corpus has not been run.

## Manual references: a face turned over inside its chart is no reference — 2026-12-16

Measurement only; two review remarks on PR 906, no production code.

`SyntheticLodReference.Measure` skipped the chart-direction check for a reviewed
manual (artist-made) level, so a face folded over its neighbour inside the artist's
own UV2 chart counted as usable truth and could land in the binary matrix as a clean
or a wrong face. It is now `FoldedReference` like on a generated level, judged
against the manual atlas's own charts (a chart the artist mirrored whole is still
measured: every face of it agrees with the chart).

`InventoryPrivateFurnitureCorpus` failed, instead of being ignored, when only
`MESHLAB_FURNITURE_CORPUS` was set: that variable also turns on the older furniture
tests, and the inventory then stopped on its missing runtime settings. It now needs
`MESHLAB_METRIC_INVENTORY_OUTPUT`, which `run-pr906-furniture-metrics.ps1
-InventoryOnly` already sets.

No recorded number changes: the 83 artist-made levels of the run below were skipped
and are still unmeasured. Three tests added (folded manual face, mirrored manual
chart, the inventory's opt-in); the folded one fails without the change. Run outside
Unity only (the harness tests built against stand-ins for Unity's API); not run in Unity.

## Real furniture run of PR 906: the remainder with a slide limit — 2026-12-15

Measurement only. `Tools~/run-pr906-furniture-metrics.ps1` at b106d08, Unity
6000.2.6f2, 37 furniture FBX of the game (35 measured: chairs, stools, tables,
cabinets, shelves, sofas, beds, benches), generated kept/moved levels only (the
83 artist-made levels were skipped: no reviewed truth, no thin-panel marks). 12 935
cases, 52 minutes. The source preparation asked for 512 and packed at 2024 to 4460,
so a "texel" below is a texel of that atlas. Rates are recall / false-positive rate
over faces; positive = reference error over 1 texel, negative = at most 0.25.

| Population | O (nearest) | F (facing) | R (remainder) |
|---|---|---|---|
| actual transfer, no UV0 stress | 47.2 / 7.8 | 42.8 / 6.5 | 41.2 / 2.8 |
| actual transfer, every scenario | | 92.3 / 4.9 | 83.6 / 3.1 |
| transfer, UV0 mirrored shells (kept) | | 99.7 / 4.9 | 44.5 / 3.6 |
| injected lightmap that followed the UV0 slide | 100 | 100 | 58.9 |
| unchanged right UV2, moved levels | 16.2 % raised | 14.6 % | 4.3 % |

`R ⊆ F` held on every face, so `F|R = F`, `F&R = R`; O added a few points of recall
on moved levels for 13 to 16 % false positives. R kept F's recall on plain transfers
at a third of its false positives, and missed the two faults that are all slide.
Their slides are large: on right faces of reduced levels the slide (in texels of a
512 atlas) is 0 at the median and 0.66 at p90; on the misses it is 61 to 274 at the
median. A fixed grid of limits on what the slide may explain (`max(R, F − limit)`,
0.25 to 8 texels at 512, computed from the per-face capture):

| Limit at 512 | transfer, every scenario | mirrored shells kept / moved | followed slide | right UV2, moved |
|---|---|---|---|---|
| none (R) | 83.6 / 3.1 | 44.5 / 37.3 | 58.9 | 4.3 % |
| 1 | 92.1 / 3.8 | 98.7 / 88.1 | 100 | 8.7 % |
| 2 | 91.8 / 3.4 | 96.4 / 86.3 | 100 | 6.7 % |
| 4 | 91.4 / 3.2 | 93.3 / 84.0 | 100 | 5.2 % |
| 8 | 90.6 / 3.1 | 87.2 / 79.4 | 100 | 4.5 % |
| F | 92.3 / 4.9 | 99.7 / 89.1 | 100 | 14.6 % |

`SlideExplainsAtMost` = 1/128 of the lightmap's side (4 texels at 512) is now part
of the remainder: nearly all of F's recall at about R's false positives. The limit
was picked on this same corpus from a fixed grid, so it is not a held-out result.
On the synthetic chair of the entry below (atlas 512) the limit gives some faces
back: the remainder raises 157 of 2002 faces of kept levels (plain match 429) and
215 of 2000 of moved ones (plain 887), against under a quarter of the plain match
before; its texture slides further than the furniture's.

What none of the rules fixes: on moved levels without UV0 stress every rule catches
only 33 to 40 % of the wrong faces (the misses are not slides: the limit does not
move them), and a 1-texel injected offset is caught on about half the faces. The
artist-made LODs and thin panels are still unmeasured (they need a reviewed
`review-manifest.json`).

## Synthetic reference: facing LOD0 match, texture slide and remainder — 2026-12-14

Measurement only, PR #906: two more candidates and four per-face values in
`Tests/Editor/SyntheticLodReference.cs`, furniture-like test shapes in
`Tests/Editor/LodFurnitureShapes.cs`, no production transfer/validator/reducer code
changes.

Why. `candidate:lod0-match-1-texel-gap` (below) was said not to cover thin close
surfaces. On furniture-like shapes it raises faces that are right, for two reasons:

- Parts that touch. A board's end lies on another board's side, so the nearest LOD0
  point of a face may be on the neighbour, in another chart. The UV2 is right and
  the match reads far off.
- A level whose texture has slid. On a curved part a reduced level's UV0 at a point
  is not LOD0's UV0 at the nearest LOD0 point: the texture slides along the surface.
  A UV2 that follows the level's vertices (the harness's reference) slides with it,
  and the match reads the slide. The same explains most of what was raised on
  `moved` levels in the entry below.

What is measured. `LodMatchSplit` takes, for each of the three interior points of a
face, the nearest LOD0 point whose face normal has a dot of at least 0.25
(`FacingNormalDot`) with the level face's normal; the plain nearest point when no
such face is in reach. Normals are taken in doubles: `Vector3.normalized` returns
zero under 1e-5, which leaves small faces without one. At that point:

- facing match: the distance from LOD0's UV2 there, in texels, and the gap as before;
- slide: the level's UV0 minus LOD0's UV0 there, taken through the hit LOD0
  triangle's own UV0 to UV2 map, in texels of the lightmap; 0 without UV0 or on a
  LOD0 triangle without area in UV0;
- remainder: the match with the slide taken off, never more than the match.

`candidate:lod0-match-facing-gap` and `candidate:lod0-remainder-gap` raise a face
when the facing match or the remainder is over `1 + 2 * gap`. Rows with per-face
output carry `faceFacingTexels`, `faceFacingGapTexels`, `faceSlideTexels` and
`faceRemainderTexels`.

Numbers from this code outside Unity (the tests built against patched Unity
reference assemblies, Linux), atlas 1024, the wardrobe and the chair of
`LodFurnitureShapes` at their default size and the five shapes of `LodTestShapes`,
LOD0 plus levels at 0.2 / 0.5 / 1 / 2 % error. Each level with the UV2 the harness
holds to be right; share of those faces raised, pooled by faces:

| Shapes | Profile | Gap candidate | Facing | Remainder |
|---|---|---|---|---|
| wardrobe | LOD0 | 3.3 % | 0 | 0 |
| wardrobe | kept / moved | 14.2 % / 14.2 % | 0 / 0 | 0 / 0 |
| chair | LOD0 | 1.6 % | 0.8 % | 0 |
| chair | kept / moved | 26.9 % / 44.2 % | 24.6 % / 41.8 % | 1.4 % / 1.0 % |
| barrier, box, cylinder, sphere, sphere with pieces | LOD0 | 0 | 0 | 0 |
| the same five | kept / moved | 2.6 % / 14.7 % | 2.4 % / 14.4 % | 0.7 % / 0.1 % |

The transfer's own results on these levels give the same shares within 0.2; they
have 15 wrong-region faces in all, and each of the three candidates catches 10.

- Facing alone settles touching boards (the wardrobe) and does nothing for a slide.
- What is left on the chair's LOD0 for the facing match is 44 sliver faces at a pole
  of the cushion, where one chart's UV2 fans out from a point.
- Among what the remainder still raises: faces with no LOD0 in reach (a level at
  2 % error can lie farther off than the 1 % reach) and faces whose facing point
  lies on another part, where the slide is read across two charts. Not counted apart.

The cost. The remainder is blind to a transfer that followed a displaced UV0 on the
level: the fault is then all slide. The transfers of `MeasureStressMatrix` (atlas
512; the wrong-region faces are all on targets whose UV0 was offset, scaled,
mirrored or re-seamed): of 4144 wrong-region faces the match candidates catch
94.4 %, the remainder 58.2 %; on aligned faces they raise 14.8 % against 3.3 %.
Injected faults (468 wrong-region faces): 100 % against 98.7 %. So the remainder does not replace the
match. The match is the alarm; slide and remainder say what it is made of: a level
whose own texture moved (the level's error, a layer for a LOD error map) or a
lightmap that moved apart from the texture (the transfer's).

Limits.

- On the test shapes UV0 maps to UV2 by one straight map per chart, the best case
  for reading a slide through one triangle. An earlier offline check (outside the
  repo, three furniture-like shapes, UV0 bent inside charts by a sine of 0.01 and
  ±25 % local scale) left 8.6 % (kept) and 11.7 % (moved) of right faces raised by
  the remainder.
- Whether a lightmap that slid together with the texture is right is taken from the
  harness (its reference is LOD0's UV2 at the vertex). Not decided here.
- Not run in Unity, not run on the furniture corpus, no artist-made LODs. The dot
  of 0.25 and the factor 2 are not tuned on real models.

## Synthetic reference: LOD0-match candidate with a gap allowance — 2026-12-12

Measurement only, PR #868: one more candidate in `Tests/Editor/SyntheticLodReference.cs`,
no production transfer/validator/reducer code changes.

`candidate:lod0-match-1-texel-gap` raises a face when its LOD0 match in texels is over
`1 + 2 * gap`, where `gap` is how far the face lies off LOD0 in texels of LOD0's lightmap
there: the farthest of the three interior points from its nearest LOD0 point, times the
mean texel density (root of lightmap area in texels over surface area) of the LOD0
triangles they land on. A face with no LOD0 surface in reach is raised. A flat face of
a coarse curved level floats off LOD0, so the nearest LOD0 point's UV2 is not exact
there; the plain 1-texel candidate raises such aligned faces. Rows with per-face
output also carry `faceGapTexels`, so another factor can be read from a capture
without a new run.

Why a rule and not a classifier. Offline, outside Unity and outside the repo: 10
shapes (the four stress sheets, box, sphere, barrier, cylinder, sphere with small
pieces, ridged plate), LOD0 plus levels at 0.2 / 0.5 / 1 / 2 % error, kept and moved,
the UV0 variants for transfers, the named controls plus 20 seeded random faults per
baseline case (chart offsets 1.5 to 32 texels, patches of 1 to 40 faces moved 2 or 6
texels, a chart scaled 0.9 to 1.1). 232 cases, 1390 samples, 1.1 M faces, atlas 1024.
25 per-face features that need no reference (interior samples against LOD0, chart
and neighbour agreement, the existing check flags). Label: wrong region against
aligned. Trained on `lod0` and `kept` only, the shape family held out (sphere and
sphere with pieces together, the sheets as one group), one seed per model.

`kept`, mean over the 7 held-out groups, caught of wrong / raised on aligned:

| Method | Transfers | Injected faults |
|---|---|---|
| LOD0 match over 1 texel | 100.0 % / 1.0 % | 99.1 % / 1.4 % |
| the same with the gap allowance | 99.9 % / 0.3 % | 98.5 % / 0.3 % |
| threshold tuned on the training shapes | 100.0 % / 2.2 % | 99.8 % / 2.3 % |
| decision tree, depth 2 | 100.0 % / 1.8 % | 99.8 % / 1.8 % |
| logistic regression | 100.0 % / 2.9 % | 99.7 % / 1.3 % |
| MLP 16-8 | 99.2 % / 2.1 % | 99.4 % / 0.3 % |
| boosted trees (upper bound) | 100.0 % / 1.8 % | 100.0 % / 1.8 % |

- No classifier beats the 1-texel rule on a kind of shape it has not seen. With a
  similar shape in training (each shape held out alone) they do cut false alarms
  (boosted trees 100 % / 1.0 % on injected faults), which is not the case a new
  model presents.
- The allowance takes the worst false-alarm share of the 1-texel rule, sphere with
  small pieces, from 6.1 % to 1.3 % on transfers and from 8.0 % to 1.2 % on injected
  faults. Its cost is small faults on floating faces: a chart scaled by 2 % is caught
  on 77 % of its wrong faces against 87 to 89 %, a single corner moved 2 texels on
  84 % against 95 %.
- `moved` is a different population: the reference (UV2 of the source vertex) is
  itself 1 to 3 texels off the LOD0 projection, so every method raises aligned
  faces there: 8.5 % / 11.2 % for the 1-texel rule, 4.0 % / 4.5 % with the
  allowance, 10.7 to 19.4 % for the classifiers. On the clean reference of the
  sphere the 1-texel rule raises 19 % of faces. Not changed here.
- The existing per-face LOD0 match (1 % of the UV2 box) catches 14 to 17 % of the
  2 % chart scale and 33 to 62 % of 2-texel patches.

Not covered: the furniture corpus, artist-made LODs, thin close surfaces where the
nearest LOD0 point is on another surface. The factor 2 is not tuned on real models.
The scripts and the capture of this comparison are not part of the change.

Validation: the 67 `SyntheticLod*` tests passed outside Unity in the throwaway
NUnitLite runner described below (4 new on arrays). Over 978 422 faces of sphere,
barrier and sphere with pieces the C# candidate and the offline rule differ on 13,
all within 0.001 texel of the threshold. Not run in Unity yet.

## Synthetic reference: independent UV0 and controlled UV2 faults — 2026-12-12

Extension of PR #868 at `8b5b6b57781f94d8c7756d7fa4591f743dc4fc73`.
Measurement only: no production transfer/validator/reducer code or game assets change.
The original baseline still inherits UV0 and reference UV2 through `vertexSource`.
`SyntheticLodStressCases` then independently changes the target UV0 and indexed seams,
while freezing its lightmap answer and retaining each corner's source provenance.

Variants: non-integer offset, anisotropic scale, mirrored shells, added seams,
removed seams, moved seams and their combination. Removal is a real index weld
only where position, normal and reference UV2 agree; movement joins the old seam
and makes a new geometric partition. Inapplicable removals/movements are not
reported as no-op variants. The public sources are two-chart sheets, a mirrored
reference chart, a texture seam inside a continuous lightmap chart and a 4096:1
thin strip with an isotropic, nonzero reference. Box/sphere levels at 1/2 % error
exercise both kept and moved positions after actual native reduction.

`SyntheticLodReferenceControls` starts from a copy of the independent reference,
not a transfer result. It offsets one chart by 0.125 / 0.25 / 0.5 / 1 / 2 texels,
moves one shared corner by 2 texels, mirrors/collapses a chart, moves it out of
bounds, or overlaps another chart. Affected faces are recorded explicitly. Control
UV2 is not clamped. `sampleKind=transfer/reference/injected`, `scenario`, `geometry`
and `injection` keep these populations separate in `synthetic_reference.py`.

The harness now also calls the existing `DetectUv2Overlaps`: `Validate` alone
never ran that check. Controls have no transfer diagnostics, so `shell-status`,
`validator:Stretched` and auto-tune are unavailable, not clean. Other checks are
recomputed on the submitted UV2. Overlap without diagnostics treats all shell pairs
as different-source; its existing 500,000 pair budget and inter-shell-only scope
are unchanged. This extension does not duplicate the pending local capture fixes
described on 2026-12-10 at 23:55 UTC (`fileCount`/unique models, require `measured`).

### Observed results

Actual execution outside Unity, using .NET 8, NUnitLite, managed engine host shims
like `Tools~/CollisionBench` and the repository's unchanged Linux native library.
Atlas 1024. **Not Unity EditMode results and not a private-corpus run.** The raw
capture has 370 measured rows, 6 public sources, no errors and two expected
no-lighter level skips (box at 2 %). These are repeated face observations across
variants, not independent samples or counts of unique asset faces.

| Population | Cases | Faces | Aligned | Shifted | Wrong region | Wrong caught | Wrong missed | Aligned raised |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Actual transfer | 62 | 6172 | 2018 | 1 | 4153 | 4153 | 0 | 1827 |
| Unchanged reference | 62 | 6172 | 6172 | 0 | 0 | 0 | 0 | 5932 |
| Injected controls | 246 | 1164 | 496 | 200 | 468 | 350 | 118 | 50 |

Every face had a usable reference. In transfer rows, ten baseline cases have no
wrong-region faces; the changed UV0 cases produce 988 wrong observations after
offset, 977 after scale, 1006 after shell mirroring, 501 with added seams, 671 in
the combined variant, 4 after seam removal and 6 after seam movement. Removal and
movement each have one eight-face analytic case, not a large test population.

| Check, actual transfer | TP | FN | FP | TN | Sensitivity | False-positive rate |
|---|---:|---:|---:|---:|---:|---:|
| Any existing check | 4153 | 0 | 1827 | 191 | 100 % | 90.54 % |
| Validator | 3042 | 1111 | 1818 | 200 | 73.25 % | 90.09 % |
| Shell status | 3842 | 311 | 1545 | 473 | 92.51 % | 76.56 % |
| Geometric stretch | 1640 | 2513 | 62 | 1956 | 39.49 % | 3.07 % |
| LOD0 match | 3916 | 237 | 405 | 1613 | 94.29 % | 20.07 % |
| Candidate 1-texel match | 3920 | 233 | 562 | 1456 | 94.39 % | 27.85 % |

Sensitivity is TP/(TP+FN) on wrong-region faces; FPR is FP/(FP+TN) on aligned
faces. Shifted and unusable-reference faces are outside both denominators. These
are location-agreement labels: a quality warning such as negative winding may
still be meaningful on a UV2 that exactly matches its reference.

The 100 % union sensitivity is not evidence of useful selectivity. Sphere supplies
5904/6172 transfer observations and 4091/4153 wrong ones; all its 1812 aligned
observations are flagged too. Without sphere the union has TP=62, FN=0, FP=15,
TN=191 (7.28 % FPR), on a much smaller synthetic population. On the correct
mirrored-reference control, Inverted alone flags 12/24 aligned observations;
correct sheet/seam-sheet/thin-strip controls have no flags. Candidate 1 texel adds
only four net TP but 157 net FP to LOD0 match in transfer rows.

The controlled faults expose real misses. Chart offset by 2 texels: 100 wrong,
12 flagged, **88 missed**; all 12 were already flagged by Inverted on their paired
correct reference, so **no new existing-check warning** responds to that offset.
The current LOD0-match threshold catches 0/100. Single-corner offset: 44 wrong,
14 flagged, **30 missed**, only four newly flagged compared with the reference.
Mirror, collapse, out-of-bounds and overlap controls are detected (100/100,
100/100, 100/100 and 24/24 wrong respectively). Candidate 1 texel catches all
injected wrong faces without FP in this analytic set; its curved-level FP above
prevents interpreting that as a generally better threshold.

The proposed stop rule still uses only baseline reduced transfer rows: six cases,
zero wrong faces, hence **n/a**. Injected faults and UV0 variants never change that
baseline decision population. No decision about training a detector is made.

Validation: 63/63 standalone C# tests pass (27 original, 18 fixture, 18 stress),
zero NUnit skips. Both final FBX-define compile variants pass with zero errors;
their test-source copies match the checkout. Python: 43 tests, 42 pass, one
optional SLIM skip. Identifier, main-thread and tool-dependency checks have no
findings. Unity **6000.2.6f2** execution remains pending; the isolated-project
command and the optional private-corpus stress switch are in
`Tools~/FurnitureCorpus/README.md`, "Independent UV0 and known UV2 defects".

## Transfer checks against a synthetic reference (measurement only) — 2026-12-10

Step 1.0 of the plan for a detector of faces that read the wrong part of LOD0:
before any network, measure what the existing checks already catch. Nothing in the
transfer changes; the harness lives in `Tests/Editor/SyntheticLodReference.cs`.

A level is reduced from LOD0 by the LOD core with lightmap seams kept
(`reachRatio` off). Every vertex of the level is then a LOD0 vertex, and LOD0's
UV2 at that vertex is the reference: it does not come from the transfer. LOD0's
UV2 is transferred onto the level by `GroupedShellTransfer.TransferWithDiagnostics`
(no hints, clamped) and each face is classed by its farthest corner: aligned
≤ 0.25 texel, shifted ≤ 1, wrong region beyond. Faces across two LOD0 charts or
folded in the reference are counted apart. Three profiles: `lod0` (LOD0 onto
itself), `kept` (vertices in place, `update` off), `moved` (LOD Gen's default,
vertices moved, channels from the source vertex). Checks counted per face: the
validator and each of its issues, shell status not `Accepted`, face anisotropy
past `AutoTuneScore.PerfectAnisotropy`, the `LightmapUvQuality.CompareLods`
match per face (three samples, 1 % of the diagonal, 0.01 of LOD0's UV2 box), and
as a candidate the same projection past 1 texel.

Found while building it:

- `LodChain` takes a level as light as its error allows; `ratios` are ceilings.
  At 2 % of the diagonal the first level of a box goes 1200 → 12 triangles and of
  the barrier 1546 → 52, and later levels are no lighter. The levels here are
  therefore set apart by error (0.2 / 0.5 / 1 / 2 % of the diagonal, one chain
  run each, ratio 1); flat shapes still give one level.
- Six test shapes (barrier, box, cylinder, sphere, sphere with small pieces, two
  boxes sharing one UV0), atlas 1024. `lod0`: 16648 faces measured, all aligned
  (worst 9.2e-5 texel); 2 barrier faces have no reference (folded in LOD0's own
  UV2). `kept`, 14 levels: 8289 faces, all aligned to the bit. `moved`, 14
  levels: 6682 faces, 5 in the wrong region (worst 1.9 texels), all on one level
  (sphere with small pieces at 2 %). Two boxes on one UV0 do not confuse the
  transfer. A level that keeps LOD0's vertices and UV0 is the easy case for a
  transfer that matches by UV0: these shapes give almost no wrong faces to catch.
- False alarms are what the shapes do show. On `lod0` 11516 of 16648 aligned
  faces are raised by some check. `Inverted` tests UV2 winding alone and the
  cylinder's and spheres' own UV2 is wound that way (544 of 576, 3968 of 3968,
  6960 of 6960 on LOD0 onto itself). On the plain sphere every face sits in a shell
  that is not `Accepted` although its UV2 is exact. The per-face LOD0 match raises aligned
  faces of coarse curved levels (sphere at 2 %: 49 of 194 kept, 109 of 182 moved),
  where a flat face's interior is far from the LOD0 surface it is projected to.
- The 5 wrong faces were raised by `Inverted` and shell status, which raise every
  face of that level, by the LOD0 match on 3 and by the 1-texel candidate on 2.
  None was missed by all, on a sample too small to read.

Not answered: the share of wrong-region faces the checks miss on real models.
That needs `SyntheticLodReferenceCorpusTests` on the private furniture corpus
(`Tools~/FurnitureCorpus/README.md`, "Synthetic reference") and
`synthetic_reference.py` over its capture. If the corpus also gives next to no
wrong faces on these profiles, the synthetic levels are too easy and the
measurement needs targets whose UV0 differs from LOD0's, as hand-made LODs' does.
That initial snapshot did not include them; the 2026-12-12 extension above does.
The thresholds (0.25 and 1 texel) and the 10 %
stop rule are proposals.

Validation: `compile_check.py` passes for both FBX-define variants. The 27 tests
of `SyntheticLodReferenceTests` (9 on arrays, 18 over the shapes) passed outside
Unity in a throwaway NUnitLite runner built like `Tools~/CollisionBench`, with
stand-ins for `Mesh` and the native xatlas library loaded; the runner is not part
of this change and the numbers above come from it. `Tools~/FurnitureCorpus`
unittest passes (7 new tests). Native Unity EditMode execution is pending; the
corpus test has not been run anywhere.

## Repack: charts partly collapsed in UV0 reach the density — 2026-12-06

Univer_Interior_Core LOD0 (log v1.2.243, SM_Univer_A_Interior_Blocking): the
final pass left `min=2.45E-06(shell#40)` against a mean of 0.000497, maxRatio
214x. A read-only copy run through the same Full Pipeline on DESKTOP-SASHA
with per-shell diagnostics found three charts at 0.49 % of the target:

- #44 (20 faces, 12.5 m²): 17 faces of a 66-face UV0 shell on a speck of
  0.00023 × 0.000057 at (0.993, 0.787), 78 % of its 3D area on faces with no
  UV area (`Classify` collapsed), the rest stretched 20 to 800 times.
  `IsCollapsed` measures by shape and took the speck for a chart with UV area,
  so only its strips were cut; the faces left between its collapsed bevels
  (seven normal directions, 178° apart) stayed one piece, SewCuts added 3
  faces. ARAP solved it (worst stretch 1e12 → 6.4) but overlaps 5 → 25 were
  refused; nothing else applied; the density pass needed ×12133 and the edge
  cap gave ×847.
- #146, #148 (13 faces, 21.7 m² each): authored strips 58 times longer in UV0
  than wide, flat in 3D with one sliver face (2.5e-6 m², three points almost
  on a line). ARAP failed or was refused (the sliver holds the worst stretch
  past 1e4); not collapsed by shape; capped at ×3.8 of the ×55 needed.

Change, two parts:

1. `XatlasRepack.ProjectFlatShell`, a third fallback after the bevel recovery
   and `ProjectCollapsedShell`: a chart whose worst stretch is past
   `CollapsedAnisotropy` takes its principal-plane projection when the overlap
   scan is complete, no more pairs or invalid faces than before, its overlap
   area as a share of the chart's own UV area does not grow (UV0 is a speck,
   the projection is in metres: compared raw, almost every projection was
   refused), and no face but a sliver (≤ 1e-6 of the chart's 3D area) stretches
   past 4. A bent or folded chart keeps its UV0.
2. `UvCollapsedShellCuts.Find`: a shell whose collapsed faces hold more than
   half its 3D area is grown into ≤ 45° pieces like a collapsed shell, when
   that gives more than one piece; one facing one way has its strips cut as
   before.

Core, same harness and settings, before → after: final maxRatio 214.5x →
1.88x, within ±10 % 278/285 → 269/271; the former #44 is 20 charts at 0.95 to
1.04 of the median, #146/#148 at 100 %; atlas-wide UV2 overlap 40 pairs
(2 between charts) / 156 px² → 10 pairs (0 between) / 13.9 px²; atlas
4096 px both. The 18 shells the second part sends to Grow all end at 0.95 to
1.05 of the median with no overlap. Two 20-face charts stay at 56 % (ARAP adds
overlaps, worst stretch 552 is under the gate), as before. doors.002: maxRatio
1.01x, 0 overlaps, atlas 1024 px, unchanged.

## Repack: a collapsed shell facing more than one way is cut first — 2026-12-03

Ventilation_Cabinet_Hole_A LOD0 (v1.2.181 pipeline): the walls of the hole, a
0.67 m square tube 0.12 m deep, have every vertex on one UV0 texel. Apart in
the FBX, the pipeline's UV0 edge weld joins them at their corners into one
shell (24 faces, two boundary loops). ARAP has no UV0 shape to start from and
fails; `ProjectCollapsedShell` projects the tube onto its principal plane, the
square's, where two of its walls fall to lines. The chart came out as a thin
square outline with other charts packed inside it, at 0.064 of the median
texel density (the [Density] pass cannot raise it: its long perimeter edges
cap the uniform scale at ×2), with 2 overlap pairs.

Change: before the repack the pipeline cuts such a shell
(`UvCollapsedShellCuts`, next to the junction cuts): a shell whose UV0 is
collapsed (`XatlasRepack.IsCollapsed`) is grown into pieces across shared
edges from its largest face, each piece keeping the faces within 45° of that
face's normal, every piece on vertices of its own. Each piece is then
projected onto its own plane by the existing fallback. A collapsed shell that
faces one way (a plate on one texel) and any shell with a UV0 are left alone.

Hole_A LOD0 after the same weld, repack without → with the cut: charts 37 →
43 (the walls in 7 pieces), charts under half the median density 1 (0.067) →
0, overlap pairs 2 → 0. A plain repack of the unwelded LOD0 had no such chart
either way: the defect needs the weld that joins the walls.

## Transfer of a decimated panel's narrow side — 2026-12-02

Base `36024015` includes #461, #464, #465 and #466. A one-metre panel has a
separate lip with its own lightmap chart. The target loses its middle edge,
moves the seam 21 mm inboard and retains a 20 mm side. LOD1 has two side
triangles. LOD2 retains one and receives LOD1's hints. With the 4 mm source
lip, the LOD1 face normals have dot products of 0.050 against the panel and
0.999 against the lip. The mean squared vertex-to-surface distances are
0.000200 and 0.000549 m² respectively. The panel wins the original distance
score. The strip UV0 is outside its triangles. Bounded interpolation spans
the panel corner for a diagonal trim and collapses onto one edge for a
straight trim.

A nearly perpendicular winner gives way to the closest normal-compatible
candidate only when its area normal faces the strip, its sampled surface is
within twice the winner's distance, and its UV triangles cover the target's
vertices and sampled interiors where the winner misses the interiors. A hint
for the discarded source cannot reinstate it. On a one-face island the
Laplacian pass lacks an adjacent face to corroborate a displaced corner.
On the 4 mm fixture it moved the inherited UV by 0.236 after correct matching.
The pass now leaves that isolated triangle in place.

Managed transfer on identical inputs, before → after. Pixels are distinct
1024² texel centres covered by both charts. The aspect ratio is the maximum
UV Jacobian anisotropy of the side triangles.

| Source lip / trim | LOD | Cross-shell pairs | Pixels | UV-degenerate faces | Max side anisotropy |
|---|---:|---:|---:|---:|---:|
| 20 mm / diagonal | 1 | 4 → 0 | 16 → 0 | 0 → 0 | 13.12 → 1.001 |
| 20 mm / diagonal | 2 | 0 → 0 | 0 → 0 | 0 → 0 | 1.001 → 1.001 |
| 4 mm / diagonal | 1 | 4 → 0 | 16 → 0 | 0 → 0 | 13.12 → 5.007 |
| 4 mm / diagonal | 2 | 2 → 0 | 4 → 0 | 0 → 0 | 13.12 → 5.007 |
| 4 mm / straight | 1 | 0 → 0 | 0 → 0 | 2 → 0 | singular → 5.006 |
| 4 mm / straight | 2 | 0 → 0 | 0 → 0 | 1 → 0 | singular → 5.006 |

The panel UV2 are bit-identical before and after. Every used corner of the
fixed strip is within 0.00000060 UV of its donor coordinate. Sampling a 4 mm
chart across 20 mm compresses the transverse axis fivefold. It still rates
`Poor` under the existing quality check. A distant lip and a lip with
overlapping UV0 bounds but disjoint UV triangles keep the geometric match.

Separate real-mesh control on the public BoomBox glTF, with locally simplified
LODs (6036 → 3017 / 1509 faces). Both builds had byte-identical output UV2 at
each LOD, for both a repack of the authored UV islands and a fresh xatlas
unwrap. The packed-island run already had 9 / 11 degenerate triangles.
GarageDoor_B and Ventilation_Cabinet_A inputs were unavailable for replay.

Six new NUnit cases passed on .NET 8 using in-memory Unity Mesh accessors.
Across 43 targeted cases, 38 passed on the base and 42 with the fix. The same
existing rescore test expected initial donor 0 and got 1 in both builds
(`OverlappingGeometricDonorCanRescoreWithoutReplacingSurfaceDistanceWithCentroidDistance`).
Native Unity EditMode execution is pending.

Follow-up (2026-12-03, a review of #477): the alternative's interior test took
the mean squared distance over the sampled face centres. A lip covering every
vertex and 31 of 32 centres, the last 0.0004 out in a hole of its UV0, averages
5e-9, under the 1e-8 tolerance, and took the side. The alternative now has to
cover every sampled centre (the worst sample, `AlternativeAloneCoversUv0`); the
winner is still judged on the mean, and the cross-LOD hints keep the mean. The
transfer regression suite (122 cases, the inset-side ones included) is unchanged.

## Transfer: a claimed cross-LOD hint is not shared — 2026-12-02

GarageDoor_B Frame LOD2 (v1.2.166 defaults) stacked pairs of one-face shells
in one UV2 region: the two faces of the frame's top and side bars, parallel
and 6 cm apart, with one UV0 (3205 and 3026 px of 1024² each). LOD1 left one
match hint for that feature. The first LOD2 face took it; the second found its
source already claimed and `FindCrossLodHintSource` fell back to the claimed
hint, and dedup then allowed the share because every claimant was hint-matched
(`Dedup: src37 shared by 2 cross-LOD hint-matched targets — allowed`, the
`POST-DEDUP DUPLICATE` lines of the user's log).

Change: a hint whose source a target overlapping this one in UV0 already
claimed on this LOD is not taken; the target is matched by its surface like any
other, and dedup decides from there. Fragments of one chart that are disjoint in
UV0 (polygon deletion splitting it) still take the same hint, as dedup lets them
share a source; refusing them too would send a fragment that decimation moved
toward another surface to that surface's chart (review of #466). The dedup
exception for hint-only shares can no longer be reached and is removed. A
claimant detected as merged holds no source against later targets (dedup does
not count it, and rescoring may move it). When some claimants of one source
overlap in UV0, dedup evicts only those overlapping a claimant it keeps (in
priority order), no longer every claimant after the first.

Same run on DESKTOP-SASHA, forward only, on top of the post-pack clearance fix:
Frame LOD2 cross-shell overlap 7181 → 940 px; four of six `POST-DEDUP DUPLICATE`
sources gone (the remaining two are merged shells sharing a source that folds
over its own UV0, unchanged). LOD0 and LOD1 unchanged. The same numbers
with the UV0-overlap condition. The rest of LOD2 is two
big LOD2 triangles of the frame face crossing in UV2 (471 and 438 px), not a
matching problem. Furniture corpus not run.

## Repack: a chart folded over itself is unfolded — 2026-12-02

Ventilation_Cabinet_A and Support_A (GateMeshes, one FBX per LOD, 100
texels/m, per-mesh repack): Support's top plate is four faces fanned about its
middle, mirrored in UV0 there. Each half is an undistorted map of its face
(L² ≈ 1, anisotropy ≈ 1.03), so `ReparameterizeStretchedShells` skipped it and
xatlas packed the fold as it was: both halves on one set of texels. The same
held for 30-odd charts of the two meshes; the harness counted 82349 px of
Support's 1024² atlas covered by two faces of one chart.

Change: a chart whose UV0 has a positive-area overlap within itself
(`TransferCandidateQuality` overlap scan) is an ARAP candidate like a
stretched one. ARAP from the folded start unfolded every such chart here. Its
result was refused for 12 of them by `Improves`, which wants no rise of the
area-weighted stretch (e.g. 2.06 → 2.02 worst, a little more area-weighted):
an unfolded chart is now taken when no overlap is left, no face is invalid or
collapsed that was not, and the worst stretch stays under max(before, 4).

Harness, with the LOD-transfer fix of the next entry, before → after (px of 1024²: faces
over other faces of their chart / over other charts):

| Mesh | self overlap | cross-shell overlap |
|---|---|---|
| Support_A LOD0/1/2 | 82349 → 0 | 0 → 0 |
| Cabinet_A LOD0 | 10355 → 1504 | 178 → 251 |
| Cabinet_A LOD1 | 12033 → 3289 | 1287 → 1071 |
| Cabinet_A LOD2 | 9445 → 2967 | 3254 → 547 |

The pipeline's overlap area goes 0.185 → 0.0096, its pairs 240 → 153.
Unfolded charts need more texels at the same density: LOD0 coverage of [0,1]
51.2 → 48.3 % (Cabinet) and 27.4 → 23.6 % (Support). Reverse UV stays at no
overlap on every mesh; its Cabinet atlas packs the same texel area
(0.3646 × 1187² vs 0.4827 × 1029²) less tightly. GarageDoor_B: unchanged.

## Transfer: a LOD vertex on a source mirrored in UV0 takes its own half — 2026-12-02

Ventilation_Cabinet_A (GateMeshes, one FBX per LOD, 100 texels/m, per-mesh
repack): the back wall is mirrored in UV0 about x = 0, and the repack unfolds
its halves side by side in UV2. The LOD1 wall is one shell matched to it as an
ordinary (not merged) shell; its corners moved by 4 mm, so none is a retained
source vertex, and the normal-filtered UV0 lookup cannot tell the halves apart
(both face the same way). Two of its six corners took the other half's UV2 and
the square chart became a triangle folded over itself.

The source is split into layers by `SpatialPartitioner` (here by UV0
winding); the merged path already picked a layer per vertex by the nearest
source face facing it (`MatchVertexPartition`). The ordinary interpolation now
does the same through `FoldLayerBvh`, except for a fragment restricted to part
of a shared source. Same harness, before → after (px of 1024², the shell's own
faces over each other / its faces over other shells'):

| Mesh | accepted / degraded | self overlap | cross-shell overlap |
|---|---|---|---|
| Cabinet_A LOD1 | 186/47 → 213/21 | 31603 → 12033 | 998 → 1287 |
| Cabinet_A LOD2 | 202/36 → 225/17 | 27238 → 9445 | 2965 → 3254 |
| Support_A LOD1 | 136/10 → 137/9 | 82349 (LOD0's own) | 0 |
| Support_A LOD2 | 56/8 → 56/8 | 82349 (LOD0's own) | 0 |

The pipeline's overlap area goes 0.271 → 0.185, its overlapping pairs
378 → 240. The cross-shell rise is the wall now covering its whole chart under
two edge strips of the LOD1/LOD2 wall (2 cm deep, where LOD0 has a 4 mm lip)
whose UV0 lies outside the wall's: they are matched to the wall and land
inside its chart, as before. Not addressed here.

## Repack: the post-pack shrink keeps a concave chart off its neighbours — 2026-12-02

GarageDoor_B (Door + Frame, LOD0-2, v1.2.166 defaults with post-pack density
correction) had 2294 px of 1024² where Frame LOD0's repacked UV2 charts
overlapped. The raw xatlas output for the same pack has none, and AssignUv2
reports zero conflict vertices: the overlap comes from the density correction.
Each chart is shrunk around its own centroid, which keeps it inside its
bounding box but not inside its own footprint. The frame face is a U-shaped
chart whose hole xatlas filled with strips; its centroid lies in the hole, so
the shrink pulled the inner edges of both bars across those strips.

Change: a shrink is kept only when every moved triangle stays at least the pack
padding (the internal padding over the shorter internal atlas side) from every triangle of other charts, or no
closer than it already was (`UvChartClearance`). Otherwise half, then a quarter
of the shrink is tried, then the chart stays as packed. A joint pack checks the
charts of every mesh in the atlas and corrects all meshes before any is inset.

Same run on DESKTOP-SASHA, forward only: Frame LOD0 cross-shell overlap
2294 → 0 px, coverage 56.4 → 61.8 % (one chart shrunk less, one left as packed,
40 of 43 shells still corrected). Door LOD0 unchanged (0 px). Transferred
Frame LOD1 2926 → 664 px; Frame LOD2 7409 → 7181 px. The remaining LOD1/LOD2
overlaps and slivers (1-face side strips projected onto the frame face's UV,
anisotropy up to 754) come from the transfer, not from the pack.

## Repack: principal plane of a collapsed shell — 2026-12-01

The 1×2×4 closed box projects onto its 2×4 face. The absolute UV triangle
areas sum to 16 because both sides cover the same rectangle. The fallback
restores area but can leave faces overlapping within the chart.

At a mesh-local offset of 8192 m, a box with sides (1, 3, 5)/1024 m has
exact float corners and a centroid between floats on every axis. On
`48e9e36` its short edge retained 0.00011985 m in the projection. Centering
in double and normalizing the covariance to unit trace gives 0 for that edge
and preserves the other two lengths (3/1024 and 5/1024). The regression
checks pairwise UV distances by source vertex index, allowing either axis sign.

## Lightmap UV2 always inside [0,1] — 2026-11-02

Requirement: a lightmap UV outside [0,1] samples another chart's texels, so
nothing MeshLab writes may leave the unit square. Audit of every UV2 writer:

- Repack: xatlas places charts inside its atlas and the output is divided by
  the atlas side; the border inset maps [0,1] into [inset, 1 - inset]; the
  post-pack density correction only shrinks a chart around its own centroid
  (and only as far as it stays clear of other charts, 2026-12-02).
  Inside by construction; the clamp catches rounding. The UV1 hierarchy pack
  (`UvPackHierarchyTool`) built its options without `clampLightmapToUnit`,
  so it never clamped.
- Forward transfer: a vertex fitted past its source chart can leave the
  square; the publication clamp caught it only while "Clamp UV2 to [0,1]"
  was on, and logged it as a verbose line.
- Shared-LOD transfer and the shared-lightmap fallback: barycentric
  combinations of LOD0 UV2, inside whenever LOD0 is.
- Reverse UV: the final audit refuses to publish any vertex outside.
- Full Pipeline with Repack off: the source LOD's own UV2 is read as it is.
  One outside [0,1] stays outside, and its LODs follow it and are clamped flat.

Change: no clamp option (`RepackOptions.clampLightmapToUnit` and
`UvToolContext.ClampLightmapToUnit` removed); Repack and the Transfer
publication always clamp. `XatlasRepack.ClampUvsToUnit` reports the farthest
overshoot; past half a texel of the atlas side (`ClampSquashes`) the clamp
moved geometry and squashed faces, which is now a warning. Transfer refuses
an own UV2 that leaves the square past half a texel of the side Repack would
pack it at (`UvTransferWorkflow.RequireOwnUv2InsideUnit`). No layout changes
for a result that was inside [0,1].

## Repack: a negligible edge no longer holds a shell's scale — 2026-12-03

`SM_Modern_DressingTable_A`, `Frame_LOD0`: the table top's bevel (a ring 1.44 ×
0.37 m, 5.5 mm wide, 0.021 m²) came out of Repack at au2/a3 = 0.00015 against
a median of 0.085 (`[Density:postUV2] … maxRatio=582x`, the same shell in every
run). Measured in the FBX: the shell's UV0 is to scale (6.3 to 12.5 m per UV
unit on every edge) except four edges 0.05 mm long, of the degenerate 6-gons at
the corners, drawn 0.000288 long in UV0: 0.174 m per unit. `ShellScaleRange`
takes the least edge ratio, so the cap was 2 · 0.174 · sqrt(0.134) = 0.127: the
log's `scale: min=0,127`, where the area asked for 3.2. The "under a thousandth
of the median edge" filter did not drop them, since half the shell's edges are
the bevel's 5.5 mm width. The LOD1 bevel on it is the 12 faces "squashed to no
area" of the shared-lightmap fallback, which then lays them on the same
squashed LOD0 strip (overlaps 6 → 17).

Change: an edge shorter than a hundredth of the shell's longest edge may end as
long as that hundredth at the density, not only twice its own length. The spike
and sliver bounds are as they were for every edge of the shell's own size.
Unity-free tests `ShellScaleRangeTests`. Not run in Unity when written: the
shell's density after Repack and the LOD1 counts are to be read from the next
log.

## Repack: an overflowing pack runs again at the requested density — 2026-10-30

Model N, Full Pipeline 1.2.95 with per-mesh repack and the resolution from
texel density (32 tex/m, coverage 0.75). The main mesh's 209 charts (88 of
them under a pixel) got an auto 128 px; with 2 px padding xatlas grew its
atlas to 789×784 for an internal 512 (oversample 4), and the Net mesh's 8
charts to 718×690. Normalized to [0,1], each layout was scaled down whole,
padding included: 1.3 px of padding instead of 2, about 26 tex/m instead of
32, 34% and 42% of the atlas filled.

Cause: with `texelsPerUnit` 0 xatlas estimates it so the charts fill 75% of
the given resolution and sets no `maxResolution` (xatlas.cpp:8250-8266), so
charts and padding that do not fit grow the atlas. Many small charts lose
far more than 25% to padding. Bounding the atlas is not an option: given
`texelsPerUnit` and `resolution` together, xatlas clamps chart sizes and
spills charts into further atlases (see the 2026-05 entries below).

Change (`XatlasRepack.PackFitted`, `RepackOptions.densityResolution`, set
only with the resolution from texel density): the pack runs as before; one
whose atlas ends within 1% of the requested side is unchanged. Past that,
the charts are packed again at the requested density, `texelsPerUnit =
densityResolution × oversample × sqrt(coverage / UV area)` with no
resolution, so the padding stays its pixels and the atlas takes the side the
charts and padding need; Repack reports the power of two holding it
(`RepackResult.resolution`), which the border inset and the benchmark
recorder use. With a manual resolution the overflow is only logged, with the
scale and the padding left.

Limits found in review (PR #371):
- The retry never packs denser than the fitted pack (texels per unit capped
  at xatlas's own estimate), so its atlas stays within the one already
  allocated, and it is budgeted on that overflowed side; past the safety
  budget, or when the density's own side is past the resolution (the
  resolution stops at 4096), the fitted pack is kept and the log says so.
- The retry calls only `PackCharts`: `ComputeCharts` again on UV meshes
  appends a second copy of every chart in the bundled xatlas
  (`ComputeUvMeshChartsTask` does not clear `charts`). `PackCharts` clears
  the first pack's output and rebuilds its charts from the computed ones.

Not measured yet: the next N run should log `packing them at the requested
texel density instead` for the main mesh, then `… the charts take W×H px;
atlas N px` (256 px expected) with at least 2 px of padding. The bake is
the check.

## Shared LOD0 lightmap: collapsed shells take the LOD0 surface's UV2 — 2026-10-29

Model K, Full Pipeline 1.2.86 with per-mesh repack, in a Bakery scene whose
LODs read the LOD0 lightmap (one atlas and scale/offset per LODGroup). Its LOD2 armour keeps 62 of 324 vertices at (0,0)
in 9 rejected merged shells, and 4 force3D shells accepted as Poor collapse
to a point (12 faces). The donor-seam trial was not accepted for this mesh,
and before PR #363 the log did not say why. A kept-face rescue is undone
when it touches another face, and the LOD0 surface under a merged LOD2
shell can lie under shells already written there, so the rule that keeps a
separately baked LOD clean may be what leaves them. Each of these faces
reads one texel (the rejected ones the corner of the LOD0 rectangle), and
the bake has dark patches on the side skirts, where these meshes are.

The record stood at 44 vertices and 7 rejected shells since PR #339 (items
37–47 in PR #294). `GroupedShellTransfer.cs` has not changed since (#347
was bit-identical), but those runs used one shared atlas; this one packs
each LOD0 mesh on its own, and the two 7-face shells t34/t35 (18 vertices)
are rejected here and never were there.

Under a shared lightmap an overlap is not a defect when both faces lie on
the LOD0 surface they take their light from: they read the same light.
The entries below that refuse placements for new overlaps (#305, and
"placing UV0-shifted LOD fragments by 3D") measure LODs that would bake
apart; they still hold there.

Faces across charts (same option, later): `Grandma_Cabinet_B_Panel_C` has
LOD0 cut by junction cuts from 8 shells into 29 charts and LOD1 left at 8;
one LOD1 shell of 22 faces was matched to several charts ("merged, all-source")
and its faces between them were drawn across the atlas (overlaps 105, average
stretch 33; the kept-face rescue refuses them for touching other faces). No
shell is collapsed there, so the fallback did nothing. It now also takes every
face with an edge whose ends lie on LOD0 charts, whose middle leaves them, and
which is over twice as long in UV2 as its 3D length takes at the LOD0 density.
Both conditions are needed: a simplified outline leaves its chart without being
stretched, and a stretched edge on one chart is the chart's own distortion.
Not run in Unity when written.

Faces on the other side (same option, later): `ModularShelf_Long` LOD2 lays the
underside of each board on the same UV0 as its top, mirrored; LOD0 has the two
side by side in one shell. The transfer goes by UV0 inside the matched shell,
so the underside gets the top's UV2: it reads the top's light and overlaps it
(1.2.198: overlaps 96 after the kept-face rescue; 16 of 152 faces, 38% of the
LOD's area, measured from the FBX outside Unity). No such face is collapsed or
stretched. The fallback now also takes every face whose UV2 centre lies on a
LOD0 face over 90° from its own orientation. A sheet whose LOD is wound
opposite to LOD0 is found too but has no LOD0 face facing its way, so it is
counted "without a LOD0 face" and left as it was. Not run in Unity when written.

Squashed faces (same option, later): `SM_Modern_DressingTable_A` Frame LOD1
(1.2.200) ends with 13 faces without UV2 area, 12 of them single faces of two
12-face shells that kept their size (0.44 × 0.19 of the atlas; "triangle
anisotropy infinity"); the fallback placed 1, the face of the one collapsed
shell, as it looked at whole shells only. Its UV0 is a colour swatch: every
shell of the model lies on the same 0.23 × 0.10 of the texture, so the match
by UV0 has little to go by. The fallback now also takes every face whose UV2
area is under 1e-4 of what its 3D area takes at the LOD0 density. Not run in
Unity when written.

Faces far from their surface (same option, later): on 1.2.200 the other-side
check placed 20 faces of `ModularShelf_Long` LOD2 (overlaps 96 → 69, 4 of them
at one point). The 69 left go with "POST-DEDUP DUPLICATE": two LOD2 shells of
two boards with the same UV0 take one LOD0 shell, so one lies on the other
board's lightmap. The fallback now also takes every face whose UV2 centre lies
on LOD0 surface farther from the face's centre than half its shortest edge
(and a twentieth of its longest). Such a face has a layout, so it is replaced
only when the surface under it gives it a triangle; one that would get a single
point is left and counted. Whether the 69 pairs are these faces is not
measured: the transfer does not run outside Unity. Not run in Unity when
written.

Faces smaller than their place (same option, later): `SM_Modern_DressingTable_A`
`Frame_LOD1` kept overlaps after the fallback (6 → 17, then 25 → 21 on 1.2.202).
Measured in the FBX saved by the 1.2.201 run (8 pairs, area 0.00134, the log's
own numbers): 0.00128 of it is one pair, a triangle of the top's back edge
(0.95 m long, 0.015 m², z = -0.2) lying in the middle of the back panel's chart
(z = -0.189). UV0 is a colour swatch: the triangle's UV0 lies inside the
panel's, and the transfer gave it the panel's source shell. The far-from-surface
check finds such a face, but `Place` gave it one point (it does not fit one
LOD0 chart whole) and the face was then left as it was ("1 more … left as they
were"). `Place` now makes such a face smaller about the point under its centre
(1/2 … 1/32) until `Covers` holds; one point is the last resort. The smaller
face is inside the place the whole face would take on its own surface, which no
other LOD face takes. Not measured: the 21 pairs of the 1.2.202 run (no file
of that run here). Not run in Unity when written.

Change, only with "LODs share the LOD0 lightmap" (Transfer stage, saved in
the sidecar, off by default): after the donor-seam trial, every face with
3D area of a target shell whose UV2 is under 1e-5 wide or high, or covers
under 1e-10 of UV2 area (a point, or a line at any angle; rejected shells
stay at (0,0)), takes the UV2 of the LOD0 surface
under it. The LOD0 face nearest its centroid among those within 60° of its
orientation, else among those facing its way, picks one chart; each corner
takes the UV2 of the nearest point of that chart facing alike, so every
corner reads light of that chart's surface. A face whose corners all meet
at one point of the chart's border, or whose triangle leaves the chart (on
a concave chart it can span the gap where another chart is packed, or a
hole; its centre must lie on the chart and no border edge of the chart may
enter it, as a lattice of sample points missed a narrow notch), takes the
one point under its centre: an affine extension past the chart could land
in another chart and read unrelated light (Codex and CodeRabbit reviews of
PR #364). Faces keep their triangles;
vertices split where their UV2 differs. A face with no LOD0 face facing its
way keeps its layout. Overlap with other faces is allowed.

Not measured yet: the next K run logs `[Transfer] '…': shared LOD0
lightmap: …` with the faces placed and the collapsed-face and overlap
counts before and after; the bake is the check. The furniture corpus does
not enable the setting.

## A shell reaching past its source keeps the unclamped similarity — 2026-10-22

After PR #339 model K's LOD2 has 24 faces with a UV2 area under 1e-10 in
written shells (item 39 in PR #294); none is degenerate in 3D or in UV0.

12 are in 8 interpolated shells. Their vertices sit on the source chart's
UV0 corners or past them (14 of 36 inside, median 6.8% of the chart's UV0
diagonal away), so interpolation presses a face's vertices onto one edge.
The similarity of the source maps every one of the 8 shells with no issues,
worst anisotropy 1.27 and no overlap with itself or the written shells, but
8 of its 40 vertices leave the source's UV2 box: when its bounds meet no
other source the code clamps those vertices to the box, which collapses the
same faces (4 issues), and adds one issue per outside vertex, so
interpolation wins. Recovery can run for 1 of the 8 (3 share their source,
4 have partitioned sources) and does not help it.

The other 12 are in 4 merged force3D shells accepted as Poor: each face's
three vertices lie 76 chart diagonals from a 1-2 face source and map to one
of its corners. No candidate measured (constrained, all-source, 3D-primary)
has fewer issues; they stay as they are.

Change: when the clamped similarity was penalised, the unclamped one is
kept and taken when it has fewer issues than interpolation (after its
aligned and geometric alternatives) and than the clamped one, stays in
[0,1] within the bounds tolerance, does not fold over itself, and its
bounds meet neither another source's UV2 box (the check that already
refuses the similarity) nor a shell placed outside the sources (rescues,
earlier unclamped similarities), nor merged all-source or force3D regions.
A taken one reserves its bounds, and every later all-source candidate and
rescue avoids them.

This is not the rejected "transform by local quality" trial (Source UV
packing, 2026-10-09: 44 strict regressions, "local improvement does not
certify cross-chart footprints"): the similarity is taken only where it
lands in no other source's UV2 box and no placed region, and only where
interpolation already has collapsed faces.

Measured (item 40 in PR #294): head 569bb1a against main 69e1ccf, Full
Pipeline 32 tex/m; the corpus against the 6d3c325 capture of item 38.

| | main | 569bb1a |
|---|---|---|
| K LOD2 UV quality / collapsed / uvDegenerate / overlap pairs / stretched | 38 / 48 / 50 / 1 / 57 | 39 / 44 / 44 / 14 / 51 |
| K LOD2 Poor shells / worst anisotropy | 17 / 1.2e21 | 9 / 34.5 |
| A LOD1 collapsed / uvDegenerate / overlap pairs | 18 / 20 / 930 | 9 / 10 / 932 |
| A LOD2 UV quality / collapsed / uvDegenerate / overlap pairs | 37 / 59 / 65 / 2783 | 39 / 44 / 47 / 2787 |

7 of model K's 8 interpolated shells took the similarity, and their
collapsed faces fell from 12 to 2. All 13 new overlap pairs of model K are
between two of those 7 and shells of other meshes: the LOD's meshes share
one lightmap atlas, and each transfer saw only its own source mesh's
charts. Model A's 4 new pairs lie within one mesh. Corpus: exit code 1,
0 worse, 14 tradeoff rows (stretched faces up in 8, overlap pairs up in 4,
in two pairs: +3 and +4), 56 better; uvDegenerateFaces fell in 46 rows and
rose in none; 234 `unclamped similarity` lines. The corpus transfers each
pair alone, so it cannot see pairs between meshes.

Follow-up: when the source LOD's meshes share one atlas (Repack Per Mesh
off), each transfer receives the UV2 faces of the other source meshes and
of the targets already transferred (from any source), and the unclamped
similarity is refused when one of its faces overlaps one of those. Transfer capture
records those meshes, so a replay sees the same faces. Within the mesh,
shells interpolated into the same source chart are seen by neither the
choice nor the placed regions: once every shell is placed, a shell on the
unclamped similarity that overlaps the others in more face pairs than its
fallback (the clamped similarity or interpolation it had without it), or
whose overlap scan does not finish, takes the fallback.

Measured at 186dfa7 (item 41): both kinds of new overlap are gone. Model
K's LOD2 equals main in UV quality, collapsed faces and overlap pairs; 6
shells took the similarity (Poor 17 → 11, stretched faces 57 → 51), 4 of
the 8 interpolated shells among them, and the other mesh check sent 3 back.
Model A's LOD2: UV quality 37 → 38, collapsed 59 → 45, overlap pairs equal
to main. Corpus: exit code 1, 0 worse, 9 tradeoff, 59 better; overlap
pairs rose in no row, but stretched faces rose in 6 and worst anisotropy
in 4. The stretch comes with the reparameterizing profiles: stretched
faces of the changed rows went 5238 → 5467 (default) and 5002 → 5208
(oversample-8), but 7309 → 7290 without reparameterization. The repack
relaxes a stretched chart's UV2 (ARAP), so it is no similarity of its UV0,
and the similarity of the target's UV0 brings back the stretch the
relaxation removed.

Follow-up: the unclamped similarity is taken only where the source's
UV0 → UV2 similarity fits its UV2 within half a texel (RMS residual), so
only on charts the repack did not reparameterize. Of the 3 model K shells
the other mesh check sent back, 2 met faces of other meshes' LOD2 and 1
only a source face of a mesh already transferred, whose LOD2 has no face
there: once every target of a source is transferred, their faces now
stand for the source's.

Measured at 0ef3403 (item 42; ARAP on in both models' pipeline). Model K's
LOD2: collapsed 48 → 46, Poor 17 → 10, stretched faces 57 → 51, UV quality
and overlap pairs equal to main; 5 of the 8 interpolated shells took the
similarity (their sources' residuals are 21–88% of the threshold) and their
collapsed faces went 12 → 6. Model A's LOD2: UV quality 37 → 38, collapsed
59 → 50, overlap pairs equal to main; the threshold sent back 3 of the 9
shells of item 41 (residuals 1.3–2.6 times it). Corpus: exit code 1, 0
worse, 2 tradeoff, 23 better; 61 `unclamped similarity` lines (234 at
186dfa7), overlap pairs and uvDegenerateFaces rose in no row, and stretched
faces no longer rise in the reparameterizing profiles. One tradeoff is a
face more past 4:1 (48 → 49, area-weighted anisotropy 2.101 → 2.102); in the
other the similarity cut collapsed faces 9 → 4 but stretched one face
32791:1 (area-weighted anisotropy 1.25 → 7.88): the issue count takes only
past 10000:1 as collapsed.

Follow-up: the unclamped similarity is also refused when one of its faces
that keeps an area stretches past the source chart's worst stretch, or past
4:1 if that is lower.

Measured at be2a60a (item 43; e9d4d98 with main merged). Models K and A
equal the 0ef3403 run shell for shell: the stretch bound refused none of
model K's similarities (stretch 1.0–1.27) and on model A one candidate
that did not win anyway. Corpus: exit code 1, 0 worse, 1 tradeoff, 21
better; uvDegenerateFaces and overlap pairs rose in no row, stretched
faces in none of the reparameterizing profiles; 54 `unclamped
similarity` lines, 25 candidates refused by the stretch bound. The second
tradeoff is gone (its face was 32791:1 on a 1.73:1 chart). The one left,
without reparameterization, turns a collapsed face into one of 2.83:1 on
a 1.92:1 chart (stretched faces 48 → 49, area-weighted anisotropy
2.101 → 2.102); it was accepted and the change merged.

## Small merged shells try all sources before rejection — 2026-10-22

Model K's last LOD (LOD2, items 35 and 36 in PR #294) has 62 vertices left
at (0,0): all in 11 rejected merged shells (4 of 2 faces, 6 of 3-4, one of
10), 5.8% of the LOD's 3D area and 18.8% of one mesh's. None of their faces
is degenerate in 3D or in the target's UV0; every one of their 33 issues is
a UV2 area under 1e-10. The source picked for them by 3D distance holds none
of their UV0 (0 of 11), and their vertices' UV0 lies on two or more source
shells in 9 of 11. The constrained pass projects each vertex onto the
nearest point of that source in UV0, which presses the corners onto one of
its edges, and switches to 3D only beyond about 0.22 in UV0. Shells of up
to four faces stop there ("stay constrained"); the unified overlap
candidates run only for force3D shells.

Offline, at the point of rejection and before any acceptance check: the
all-source pass has no issues for all 11, and for the 6 that pass its
claimed-source AABB check it has no overlap pairs with the written shells
(10 pairs among their own faces, which the self-overlap check below
refuses).
The unified overlap set has no candidate (full-xform fails its own range
checks); full-xform alone is clean for 9 but places 97% of the vertices
outside the picked source's box; the nearest facing source face in 3D
collapses. Model A's 28 rejected LOD2 shells are a different case: 25 are
single faces of 7.5e-7 of the LOD's area together, degenerate in UV0 in 28
of 33 faces, and no candidate clears the 1e-10 UV2 area for 27 of them.

Change: a merged shell of up to four faces whose constrained candidate
would be rejected tries the all-source pass, with the claimed-source AABB
check it already has. The candidate counts only when it does not fold over
itself (exact triangle overlap inside the shell), its UV2 bounds stay clear
of the UV2 bounds of every source another written or pending target shell
is matched to (merged shells included, which the claimed set leaves out), of earlier
merged shells written from the all-source pass or as force3D (rescues
included; their UV2 may lie away from the source they record), and it still
passes the reject gate. Every later all-source candidate, of an ordinary
merged or a force3D shell, also avoids the accepted rescues, which no
claimed source covers. The coherence fix does not
pull a rescued shell back onto the picked source, and the shell records the
source most of its vertices came from (the safety net, recovery,
classification and the next LOD's hints read it). Everything else keeps the
constrained result. The 6 shells of item 36 were checked against the
claimed set only, so the stricter check may keep fewer.

Measured (item 37 in PR #294). The new fixture fails on main (the quad is
rejected) and passes with the change. Model K, Full Pipeline against main:
of the 10 shells of up to four faces, 4 are rescued (all Accepted, each now
recording another source), 2 are refused for folding over themselves and 4
by the claimed-source AABB check; the 10-face shell stays rejected. LOD2
unwritten vertices 62 → 44, rejected shells 11 → 7, collapsed faces 58 → 48,
degenerate faces 60 → 50, UV quality 35 → 38 (stretch 3 → 12); overlap
pairs (1), stretched faces and worst anisotropy unchanged, and the rescued
shells overlap nothing. LOD0 and LOD1 unchanged. Model A unchanged (no
rescue). Furniture corpus against main's capture: the gate passes, exit 0,
all 256 pairs the same in every profile; no corpus shell is rescued.

## Rejected: placing UV0-shifted LOD fragments by 3D — 2026-10-22

Diagnostic only, nothing changed in the code. After the composite issue check
model A's LOD2 has 2783 overlap pairs after the first pass; 2128 of them
overlap in the target's UV0 already, and the source does not explain them
(its UV2 has 29 pairs, none under them).

The LOD moved some fragments' UV0 (item 32 in PR #294). For each vertex of
the 830 fragments placed by the partition transform, its UV0 was compared
with the source's UV0 at the nearest source face facing it: 723 fragments
(87%) agree to under 1% of the partition's UV0 diagonal (median 0.06%), 107
(13%) are shifted by 1–83%, and these 107 sit at an end of 77% of the pairs
that overlap in UV0. Most of them are tiny: 62 single faces, 28 of 2–4.

Two ways of placing those fragments by 3D instead of by their UV0, measured
offline on the same first pass:

| placement of the shifted fragments | pairs | UV0 pairs left | new pairs | their issues |
|---|---|---|---|---|
| partition transform of their UV0 (main) | 2783 | 2128 | — | 14 |
| each vertex at the source's UV2 under it | 5894 | 532 | 4745 | 107 |
| one similarity fitted to those 3D correspondences | 4613 | 523 | 3473 | 29 |
| the same, refitted on the best 80% | 4472 | 524 | 3331 | 30 |

The similarity fits closely (median RMS 0.16% of the partition's UV2
diagonal), and both placements clear three quarters of the pairs inherited
from UV0, but the fragments then land on the UV2 of the fragments that
already cover the same part of the source, and two to three times as many
new pairs appear as are cleared (4745 against 1596 vertex by vertex, 3473
against 1605 for the similarity, 3331 against 1604 refitted). Projecting all 830 fragments vertex by vertex is worse still (7900
pairs, 182 → 371 issues). The pairs a LOD inherits from a shifted UV0 are not
worth trading for these; placing such fragments would need room in the atlas
that the source's UV2 does not have.

## A composite that tears the shell keeps the best source — 2026-10-22

Model A's LOD2 has 3077 overlap pairs after the own-UV0 scale rule (item 29
in PR #294). 2116 of them (69%) overlap in the target's UV0 already, nearly
all on one partition of one source; the source's own UV2 has only 29 pairs,
and no pair of LOD2 faces overlapping in UV0 lies over source faces that
overlap in UV2 (item 30.2): the LOD's UV0 overlaps where the source's does
not, and a similarity keeps it. Of the other 961 pairs, one shell (34 faces)
takes part in 308.

That shell is matched to a group of 19 sources. Its best candidate (src1,
partition UV0 interpolation) has no issues. The per-face composite then gave
the 10 faces that voted for src6 that source's ray + partition UV2 (17
stretched faces, 65 overlap pairs on its own), and 11 of the shell's 35
vertices took it: the composite has 11 issues and 63 overlap pairs inside
the shell, and no later step undoes it (item 30.3). The jump guard, the
outlier-face check and the spatial coherence check did not reject it.

A composite of several sources for a shell that is not fragment-merged now
has its issues counted, and when they are more than the best source's alone
the shell keeps that source. Fragment-merged shells, whose single sources
each cover only a part, keep the composite as before.

Measured (item 31 in PR #294). Model A, Full Pipeline against main: one
shell takes the single source, the 34-face one; its issues fall 11 → 0
(status Poor → Degraded) and its overlap pairs 348 → 54, none inside it.
LOD2 overlap pairs 3077 → 2783, the same after the first pass; the other
2729 pairs do not change. LOD2 UV quality 35 → 37; collapsed faces,
degenerate faces and unwritten vertices unchanged; LOD0 and LOD1 unchanged.
Furniture corpus against main's capture: the gate passes, exit 0, all 256
pairs the same in every profile; no corpus shell takes the single source.

## Own UV0 defects are counted at the transform's scale — 2026-10-22

Follow-up to the own-UV0 rule below, found while measuring the nearest-face
partition match (item 27 in PR #294). With that match, model A's largest LOD2
fragment (253 faces, kept on a folded source) lies wholly on one partition.
Its candidates' issues: ray + partition 4, partition transform 8, full
transform 8, partition UV0 interpolation 8, strip parameterisation 12. The
transform should have won under the own-UV0 rule, so its eight issues were
more than the fragment's own UV0 has. Ray + partition won, and the fragment's
overlap pairs went from 238 to 1101, 309 of them inside the fragment itself.

A similarity cannot add a defect of its own kind: it keeps the stretch ratio
(which `TriangleStretch` measures) and maps every vertex it is given. Only the
zero-area test differs, and it is absolute (|UV area| < 1e-10): a transform
that shrinks the UV0 into a smaller UV2 region turns the fragment's smallest
faces into zero-area defects. When one similarity maps every vertex of the
fragment (the full transform, or the partition transform with every vertex
on one partition whose fit is valid), the own-UV0 count now scales the
fragment's UV0 by that similarity before counting; a vertex left unmapped
keeps the count unscaled, so a missing face is never excused (Codex review). A fragment split between partitions' transforms
is counted as before: the faces between them are bent by the transform
itself, so their defects are not the UV0's (raised by the Codex review).

Measured with the nearest-face partition match (item 28 in PR #294). The
fragment's own UV0 has 5 issues unscaled and 8 at its partition transform's
scale (area × 0.536), the transform's own count: it takes the transform
again, with 8 issues and 121 overlap pairs (238 on main, 1101 with the match
alone), none inside itself. Model A, Full Pipeline against main: LOD2 overlap
pairs 4544 → 3077, the same after the first pass (4803 → 3077); LOD1
1257 → 930, from the match. Collapsed faces 61 → 59, unwritten LOD2 vertices
99 → 92, UV quality unchanged (39 and 35).

Furniture corpus: against main's capture the gate fails as for the match
alone (default 9 better, 2 tradeoff, 3 worse; same pairs and values).
Against the match alone, this change moves one record of 768: a LOD2 in the
no-reparameterisation profile, overlap pairs 73 → 75 at the same overlap
area (a tradeoff, so the gate fails). In the corpus audit model A's LOD2
stays at 3578 either way (item 30.4): the audit packs the source's UV2
itself (a 2452-texel atlas against the Full Pipeline's 1163), where the
large fragment's partition transform grows the UV0 (area × 1.532) instead
of shrinking it, and the fragment's own UV0 has 4 issues at that scale; the
transform with 4 issues passes the rule with or without this change.

## A vertex takes the layer of the nearest facing source face — 2026-10-22

Follow-up to the own-UV0 rule below. Model A's LOD2 keeps 4803 overlap pairs
after the first pass (4544 after Full Pipeline). The trace (item 26 in
PR #294):

- 42% of the pairs overlap in the target's UV0 already;
- each folded source has two partitions, a large one and a tiny one: 2010 +
  10 faces and 1704 + 12, split by normal, the small ones facing 86° and 147°
  away. Their UV0 → UV2 similarity fits are exact (RMS below 1e-4 of the
  partition's UV2 diagonal);
- yet the tiny partitions take 44–46% of the vertices of the fragments
  placed by the partition transform. `MatchPartition` compares a vertex
  normal with each partition's average normal, and a draped cloth faces every
  way: wherever its normal is nearer the tiny layer's, the vertex goes there;
- 107 of the 832 fragments placed by the transform have vertices on both
  partitions (48% of the faces) and take part in 54% of the pairs not in UV0;
  of the pairs between two fragments on one partition each, 64% join
  fragments on different partitions of one source.

The partition-aware candidates of the overlap group and the merged path now
give each vertex the partition of the nearest source face facing it
(dot ≥ 0.3, the threshold of the 3D searches there). The average normal and
centroid still decide when no face qualifies. Unlike the centroid matching
rejected in PR #47, the choice rests on the partitions' faces, not on one
point per partition.

Measured (item 27 in PR #294). The fix does what it aims at: the tiny
partitions now take 1.0% of the transform's vertices (45.3% before), 18
fragments are split across two partitions (107), and the pairs that overlap
in UV0 stay 43%. Model A, Full Pipeline against main: LOD1 overlap pairs
1257 → 930 (below the 1095 of before the dedup change), 1330 → 995 after the
first pass. LOD2 goes 4544 → 4781 (first pass 4803 → 4781, and the seam trial
no longer improves on it): its largest fragment (253 faces), now wholly on
one partition, takes ray + partition with 4 issues over the transform's 8 and
has 1101 overlap pairs instead of 238; without it LOD2 falls 4565 → 3680.
The transform's extra issues most likely come from the absolute zero-area
test at the transform's smaller scale; PR #336 counts the fragment's own UV0
at that scale. Collapsed faces 19 → 18 and 61 → 59, unwritten LOD2
vertices 99 → 92.

Furniture corpus against main's capture: the gate fails, exit 1. 14 pairs
change; default has 9 better, 2 tradeoff and 3 worse. Better: model A's
LOD2 and LOD1 in the corpus (overlap pairs 5168 → 3578, 1345 → 1024), one
LOD2 202 → 18, and a LOD1 pair 61 → 0 (the count of pair J, which the
dedup change had raised from 3). Worse: two pairs by
under 0.5% of overlap area, one by 3 pairs (12 → 15).

## Fold-share transform keeps the fragment's own UV0 defects — 2026-10-22

Follow-up to the tie rule below. Model A's LOD2 still has 6991 overlap pairs
after the first pass (main before the dedup change: 522). The trace (item 24 in
PR #294): 88% of the pairs join different shells; 94.7% of the pair ends are
kept fragments, 65% placed by the partition transform; 29% overlap in the
target's UV0 already. The 36 kept LOD2 shells that did not choose the partition
transform (ray + partition 25, full transform 6, strip parameterisation 5) take part in
53.8% of the pairs (median 50 pairs each): there the partition transform loses on
strictly more issues, by one in 27 of the 36, by two in 7.

An issue is a missing, zero-area or more than 10,000:1 stretched UV2 face. A
transform keeps the fragment's UV0 shape, so its issues are the UV0's own
zero-area and sliver faces; the other candidates mend those faces by
re-projecting them and lay the fragment over its neighbours. The kept
fragments now take the transform when its issues are no more than those of
their own UV0, unless they reach half of the fragment's faces.

Of the two worse corpus pairs of the tie rule, J's growth predates it (it is
already on main before the tie rule), and A's four pairs come from quality
recovery replacing the newly chosen transform with partition UV0
interpolation. J's growth comes from the dedup change (item 25.3): 3 overlap
pairs before it, with or without the position rule for same-facing
partitions, 36 with its second revision and 61 with the final one; two of
its kept fragments go from one issue to three.

Measured (item 25 in PR #294). Model A, Full Pipeline against main: LOD2
overlap pairs fall 6528 → 4544, 6991 → 4803 right after the first pass; UV
quality 31 → 35; collapsed faces 58 → 61, unwritten vertices 94 → 99,
degenerate UV2 faces 68 → 67. LOD0 and LOD1 do not change. The winner
changes for 15 kept LOD2 shells (14 to the partition transform, one to the
full transform), and 11 shells move from Poor to Degraded. LOD2 still has
nine times the overlaps it had before the dedup change (496).

Furniture corpus against the tie rule's capture (same transfer code as
main): the gate fails, exit 1. Two of 256 pairs change. Model A's LOD2 is
better in all three grouped profiles (overlap pairs 5859 → 5168 in default);
one small LOD2 is worse in two (overlap pairs 97 → 108, degenerate faces
30 → 32).

## Fold-share fragments take the transform on a tie — 2026-10-22

Follow-up to the folded-source dedup below. With it, model A's LOD1 has 7077
UV2 overlap pairs after the first pass (main before it: 1277). The trace of
all 7077 (item 22 in PR #294):

- every pair joins shells of one source (src6 4696, src1 2378, src0 3);
  45% lie inside one target shell, 55% join two shells;
- 99.9% of the pair ends are merged shells placed through the overlap-group
  candidates, 98.3% of them fragments kept by the fold rule. The winning
  candidate is strip parameterisation in 60% of the ends, the partition
  transform in 20%, ray + partition in 20%;
- only 8% of the pairs overlap in the target's UV0 already: the transfer
  makes the rest. 67% join faces 1–10% or more than 10% of the mesh diagonal
  apart in 3D;
- of the 241 kept shells placed through the group, the partition transform
  reaches the fewest issues in all 241, but loses every tie to interpolation
  and strip parameterisation by design ("interp stays within the source UV2
  hull"). The issue count does not include overlaps.

The kept fragments now take the transform on a tie: it maps the fragment's
own UV0 through the source's UV0 → UV2 fit, so they overlap only where their
UV0 does. Other shells keep the interpolation preference.

Measured (item 23 in PR #294). Model A, Full Pipeline against main: overlap
pairs fall 5450 → 1257 (LOD1) and 11992 → 6528 (LOD2), 7077 → 1330 and
12753 → 6991 right after the first pass; collapsed faces stay 18 → 19 and
63 → 58, unwritten vertices 0 and 93 → 94; UV quality 37 → 39 and 27 → 31.
The transform now wins for all 241 kept LOD1 shells and 807 of 843 in LOD2.
LOD2 still has 13 times the overlaps it had before the dedup change (496).

Furniture corpus against the main capture (pure effect): the gate fails,
exit 1. 36 pairs change; default has 4 better, 6 tradeoff and 2 worse. The
better pairs are model A's (overlap pairs 7094 → 1345 and 13379 → 5859)
and two small ones; the two worse pairs gain a few overlaps (15 → 19 and
36 → 61), as do most tradeoff pairs, against lower anisotropy or stretch.
Against the capture before the dedup change: 12 tradeoff, none worse;
model A's collapsed faces 1303 → 29 and 3335 → 58, overlap pairs 597 → 1345
and 668 → 5859.

## Partitions facing the same way are told apart by position — 2026-10-22

Raised by the Codex review of PR #329. `SpatialPartitioner.MatchPartition`
picks a source partition for each target vertex by normal alone whenever the
partitions have normals, which every successful split has (flood-fill
components and the normal, UV0-winding and position splits). Partitions facing
the same way tie on the normal and the first one wins wherever the vertex lies:
a position split, parallel panels, the halves of a mirrored layout, or a fold
that flips the UV0 winding but leaves the surface facing up. The merged path
then restricts its UV0 and 3D projections to that partition, so the vertex can
take the other layer's UV2. That path also skipped the exact source-vertex
lookup the interpolation path uses.

Among partitions whose average normals lie within 15° of the best match, the
nearest 3D centroid now decides, the position split's own assignment rule.
Partitions facing apart (the front and back of a strap) are still chosen by
normal. A constrained merged pass keeps the UV2 of a retained source vertex
(same position and UV0, with one UV2) as interpolation does; an all-source pass
does not, since it looks for UV2 space outside the chosen source on purpose.

Measured: the furniture corpus against `main-5e9f9c0` with
`report.py --baseline … --require-no-regressions` passes, 256 of 256 pairs
the same in all nine variants. Model A with PR #329 is unchanged to the last
digit: both of its large folded shells are split by normal (2010 + 10 and
1704 + 12 faces, the small partitions facing 86° and 147° away), so no two of
their partitions face the same way. The corpus has no source this rule
reaches; it stays as the correct choice for those that come.

## Dedup: fragments of a source that folds over its UV0 share it — 2026-10-22

Corpus model A (a blanket; the owner's "torn to pieces" report, LOD1 UV quality
19/100 on every commit back to 14.10). Its LOD0 blanket mesh has two large UV0
shells whose UV0 folds over itself (6675 overlapping UV0 face pairs; the repack
separates all but 29) and 17 tiny shells of 1–4 faces. The LODs keep the UV0:
96.8% of LOD1 vertices lie inside a LOD0 UV0 triangle. Yet only 65% of LOD1
and 19% of LOD2 vertices were written: the first pass rejected 47 LOD1 and 707
LOD2 target shells, all merged, and left them collapsed.

The trace shows why. All 47 rejected LOD1 shells (705 of 707 in LOD2) end on
the tiny shells, whose UV0 does not hold theirs, as merged shells; none ends on
its nearest source in 3D, always a large shell. 31 of the 47 (585 of 707) first
matched a large shell, and 43 of 47 (675 of 707) end on a source other than
their first match: those fragments overlap one another in UV0 as the source's
layers do, and Phase 2b dedup reads any UV0 overlap among a source's claimants
as tiling, keeps one claimant and re-matches the rest to unclaimed sources. The
other 16 of 47 (122 of 707) were matched to a tiny shell from the start; this
change does not reach them.

Dedup now lets claimants that overlap in UV0 share a source that itself folds
over its UV0 and has more than one spatial partition. They take the merged
path, constrained to that source (a shared source whose claimants overlap is a
duplicate source in Phase 3). Tiling targets of a source without folds are
evicted as before.

First revision: the kept fragments are merged shells of their source. Model A,
Full Pipeline against main: the tearing is gone (collapsed faces LOD1 856 → 18,
LOD2 2770 → 63; unwritten vertices 828 → 0 and 4047 → 93; first-pass rejected
shells 47 → 0 and 707 → 30; UV quality 19 → 37 and 10 → 27), but overlap pairs
grow 1095 → 5450 and 496 → 11992. Furniture corpus against `main-5e9f9c0`:
the gate fails (exit 1). 36 pairs change, none worse or invalid; default has
1 better and 11 tradeoff pairs: collapsed faces fall (1303 → 30 and 3335 → 168
in the two pairs hit hardest) while overlaps grow (597 → 7061, 668 → 12067).
`REJECTED(` log lines fall 2966 → 191.

Second revision: kept fragments that take the plain merged path are projected
by 3D onto the nearest same-facing face of the whole source. Model A is
unchanged to the last digit; in the corpus six pairs of one model change
(collapsed faces 168 → 60, overlap pairs 12067 → 13379 in its LOD2), and
`REJECTED(` falls to 168. Model A's fragments do not take that path: both of
its large shells overlap other source shells in UV0, so their merged targets
go through the overlap-group candidates (ray, partition UV0 interpolation,
partition and full transforms), picked by issue count. Both are also split by
normal into 2010 + 10 and 1704 + 12 faces, so a partition does not separate
the layers. Where the added overlaps come from is being traced.

## Rejected merged shells: write a safe candidate instead of (0,0) — rejected — 2026-10-21

`GroupedShellTransfer` rejects a merged target shell when more than half of its
faces have issues (missing UV2, collapsed UV faces, or stretch above 10,000:1)
and it is not a force3D shell. The shell's UV2 is not written: its vertices stay
at (0,0) and every face collapses onto the atlas corner. Rejected shells keep
the "merged" method, so the merged-shell AABB safety net still visits them; when
the origin lies outside the source's allowance and the source has a UV0 BVH
(more than 16 faces), the net re-projects the whole shell vertex by vertex
without a quality check, while the shell stays `Rejected`. In the corpus control
log 24 of the 4587 `REJECTED(` lines (counted over every repeat of a mesh) are
followed by such a `Post-fix:` re-projection.

Tried (PR #305): write the shell's best merged candidate instead, when it maps
every vertex to a finite point, has fewer issues than the shell has faces, has
no positive-area self-overlap and lies within the safety net's allowance around
its source. The same gate was applied again at classification, withdrawing a
fallback that no longer passed; the PR's last revision also applies it before
final recovery, which the measured revision did not.

Measured on the furniture corpus (89 files, 256 LOD pairs) together with PR #308
against main, `report.py --baseline … --require-no-regressions`: failed. Grouped
transfer has 4 / 3 / 4 tradeoff pairs (default / no-reparameterization /
oversample-8), no worse or invalid rows; source packing and the comparison
methods are unchanged. The log shows 47 fallback writes and no withdrawal after
the final checks. In the changed pairs collapsed UV faces and missing UV2 fall
(3083 → 3073; 12 → 10 with misses 12 → 0), but overlap pairs grow in every one
(780 → 807, 72 → 80, 3 → 7), and worst anisotropy jumps where the corner layout
had none (3.27 → 4.6e18). PR #308 was in the same run; its own run is pending,
and these shifts follow the fallback's mechanism. The earlier withdrawal checks
the same gate, which lets slivers and overlaps with other shells through, so it
would not remove them.

Why it fails: the candidate unfolds part of the shell, and the faces it cannot
map become near-zero slivers instead of points at the corner, which the quality
metric scores as extreme anisotropy rather than as collapsed. The gate checked
self-overlap only, so the unfolded shell lands on neighbouring charts. Requiring
no slivers and no new overlap with other shells leaves practically no candidate.

Do not repeat: writing a rejected merged shell's candidate gated by issue count
and self-overlap. A future attempt needs an overlap check against the other
written shells and a bound on sliver anisotropy, and must beat the corner
layout in the corpus.

## Merged-shell safety net: small sources — rejected — 2026-10-21

After Phase 3 writes the merged shells, a safety net re-projects every merged
vertex outside its source's UV2 bounds widened by 20% of their size: it finds
the nearest source face in UV0 and takes that face's UV2. The search goes only
through the source shell's UV0 BVH, built for shells of more than 16 faces
(`kMinFacesForShellBvh`), so outliers of a smaller source stay where they are.

Tried (PR #310): without a BVH, scan the source's faces with the BVH's rule
(faces whose normal agrees first, then any face), skipping `Rejected` shells.

Measured on the furniture corpus (89 files, 256 LOD pairs) against main,
`report.py --baseline … --require-no-regressions`: failed. Grouped transfer:
default 247 same / 1 better / 5 tradeoff / 3 worse, no-reparameterization
247 / 0 / 9 / 0, oversample-8 248 / 0 / 7 / 1; other methods unchanged. Of the
26 changed pairs, overlap pairs fall in 6 default pairs (350 → 267, 30 → 19),
but collapsed UV faces rise in 4 / 5 / 4 pairs per profile and fall in none, and
worst anisotropy rises in 5 / 4 / 4 and falls in none (291 → 5.9e17). The log
has 162 `Post-fix:` lines against 51 on main (53 shell totals against 22).

Why it fails: the net moves each outlier vertex on its own, while the other
vertices of its faces stay, so a face with a moved vertex becomes a sliver or
folds. A small source's allowance is small in absolute terms, so far more of
its vertices count as outliers than for a large source. The same per-vertex
move runs on main through the BVH; it is not measured separately.

Do not repeat: extending the per-vertex re-projection to more shells. The
follow-up treats a shell as one unit: re-project its outliers and keep the
result only when the shell's collapsed faces and worst anisotropy do not grow.

## Merged shells record the source their UV2 came from — 2026-10-21

In Phase 3 of `GroupedShellTransfer`, a merged target shell in a source overlap
group first tries a composite of the group's members. When the composite has
too many issues, the shell falls through to the ordinary merged path with
`chosenSrc = bestOverlapSrc`. The written UV2 and `vertexToSourceShell` then
come from that source, but `targetShellToSourceShell[tsi]` kept the source
matched before the overlap analysis. Four later readers used the stale value:
the merged-shell AABB safety net (bounds and UV0 BVH for outlier
re-projection), `PlanarTransferRecovery` (projection source), classification,
and the next LOD's overlap and match hints.

The UV2 write now records `chosenSrc` as the shell's source. `chosenSrc` changes
only at that fall-through, so for every other shell the assignment is a no-op;
a rejected shell writes no UV2 and keeps its earlier source. PR #305's fallback
for rejected merged shells already records its candidate's source and restores
the earlier one when the fallback is withdrawn, which stays consistent with
this change.

This changes outputs for merged shells that took the fall-through to a
different source, so it is gated by the corpus rather than by bitwise
comparison: a standard capture against main, compared with
`report.py --baseline ... --require-no-regressions` (no worse, tradeoff or
invalid rows). No synthetic fixture reproduces the fall-through yet.

Result: measured together with the safety-net change below (main `408e16e`); see
that entry. The combined gate passed.

## Merged-shell safety net: judge a shell's re-projection as one change — 2026-10-21

After Phase 3, the safety net re-projects every merged vertex outside its
source's UV2 bounds widened by 20% of their size, through the source's UV0 BVH,
vertex by vertex: the rest of a moved vertex's faces stay, so a face can become a
sliver or fold. Extending this to sources too small for a BVH (PR #310) failed the
furniture corpus: overlaps fell in 6 pairs, but collapsed UV faces and anisotropy
only rose (4 worse pairs, the rest tradeoffs; recorded in PR #316).

Now a shell's re-projection is one change, scored by the corpus metrics on that
shell (`ShellLayoutScore`): invalid, degenerate and exactly zero-area UV faces,
out-of-bounds vertices, worst anisotropy, the whole mesh's area-weighted
anisotropy, and the overlap pairs and area of the shell with itself and with
every other face whose UV2 bounds meet it before or after. One layout dominates
another when it is no worse in any of these and better in one, by the report's
own rule (integers exactly, real values within a relative 1e-6). Main's behavior
is the default, and only domination changes it:

- through a BVH (main re-projects), the transferred layout is kept when it
  dominates the re-projection;
- for a source of 16 faces or fewer (main leaves the outliers), the source's
  faces are scanned as in PR #310, and the re-projection is applied when it
  dominates the transferred layout.

So each shell's result is no worse than main's by the corpus metrics measured at
this stage; later stages (overlap report, recovery, classification) may still
react to a different layout. A rejected shell at (0,0) keeps main's result: its
corner layout cannot dominate a re-projection and a re-projection with any finite
stretch cannot dominate it. `ShellLayoutScoreTests` covers the domination rule;
`SafetyNetScanOfASmallSourceFindsTheFaceItsBvhWould` the scan.

Result (main `408e16e`, which carries this change and the merged-shell source
record above, against a control on `7aaecf9`): accepted. Both captures ran on a
frozen copy of the corpus, because 13 of its 89 files had changed since the
previous control; 256 LOD pairs, 2304 measured rows each, no input hash differs.
`report.py --baseline … --require-no-regressions` exits 0: 2302 rows same and 2
better (one LOD1 target, default and oversample-8: collapsed UV faces 13 → 12,
overlap pairs 151 → 149 and 157 → 155, area-weighted anisotropy lower), no
worse, tradeoff or invalid rows. `Post-fix:` lines 56 → 54; `Post-fix declined:`
0 → 3, all one shell in three repeats keeping its transferred layout over
re-projecting 4 outlier vertices. Rejected shells 2966 in both, 29 of them with
a `Post-fix` line in both.

## Auto-tune: stretch and out-of-bounds vertices are defects — 2026-10-21

Item 1 of `Transfer/METRICS_AUDIT.md`. `AutoTuneScore` (PR #297) ranks attempts
by failed targets, incomplete scans, collapsed faces, rejected shells, overlap
area, force3D detections and coverage, and stops the search at an attempt with
none of these defects. It had no stretch or bounds term. An attempt whose final
`TransferUvQuality` still had a face at 50:1, or a vertex outside [0,1] when
the publication clamp is off, could be called perfect and end the search,
although the workflow itself treats worst anisotropy above 4 as a reason for
the donor-seam trial.

The score now also keeps the worst anisotropy over all targets (rendered frame,
as measured) and the summed out-of-bounds vertices. `Perfect` additionally
requires zero out-of-bounds vertices and a worst anisotropy of at most 4
(`AutoTuneScore.PerfectAnisotropy`, the trial threshold). When all earlier
criteria tie, coverage included, fewer out-of-bounds vertices win, then a worst
anisotropy lower by more than 1%. The earlier criteria keep their order, so an
attempt can only win on stretch where it was tied before.

Cost: a model whose every attempt keeps a face above 4:1 no longer stops after
the first attempt and runs all separations; PR #295 still reuses attempts whose
symmetry split repeats. Auto-tune can now pick a different separation only
among attempts that tied on every earlier criterion.

`AutoTuneScoreTests` cover the perfect condition, the worst-target aggregate
and the tie order. The furniture corpus does not run auto-tune, so validation
is the paired benchmark: `run-transfer-performance.ps1 -Repetitions 1
-Density 32` against main, reporting per model the attempts run, the chosen
configuration and the Forward pipeline time.

Result (paired benchmark, main `408e16e` with this change and the donor-seam
trigger below against `0228f46`, 3 repetitions at 32 tex/m on Cafe_Table_A_01,
Modern_Kitchen_A and kamaz_Off): accepted. All 120 exports are byte-identical.
Every model still selects configuration #0. Cafe now runs 3 attempts instead of
1: its #0 has no collapsed face, rejected shell or overlap but a worst
anisotropy of 2047, so it is no longer perfect; attempts #1 and #2 repeat its
symmetry split and are reused (3 ms). Kitchen and Kamaz ran 3 attempts before
and after. Forward pipeline medians 0.420 → 0.428, 3.424 → 3.437 and
16.435 → 16.425 s: noise.

## Donor-seam trial: zero-area geometry alone does not start it — 2026-10-21

Item 7 of `Transfer/METRICS_AUDIT.md`, the zero-area part of F5. After shell
transfer the workflow starts the donor-seam trial when the target's
`TransferUvQuality` has worst anisotropy above 4, an overlap pair, or any
degenerate face. `TransferUvQuality` counts a face as degenerate when its 3D
frame has zero length or area, before it looks at the UVs. A target with one
zero-area 3D face therefore ran the whole trial (the most expensive Forward
stage; 12 of 21 s on Kamaz) even with a perfect layout. Seam preparation
removes exactly zero-area faces, so such a trial could even be accepted for
the deletion alone.

The trigger (`UvTransferWorkflow.NeedsDonorSeamTrial`) now subtracts the
zero-area 3D faces counted by `AutoTuneScore.GeometryDegenerateFaces`, the same
predicate in the same rendered frame that auto-tune already uses. Stretch,
overlap and collapsed UV faces start the trial as before; a degenerate count
above the zero-area geometry still does.

This changes outputs for targets whose only defect was zero-area geometry: they
keep the shell-transfer layout and their faces instead of a seam-prepared mesh.
`DonorSeamTrialTriggerTests` cover the predicate. The furniture corpus does
not run the donor-seam trial, so validation is the paired benchmark
(`run-transfer-performance.ps1 -Repetitions 3 -Density 32` against main):
which exports differ, and the "Forward donor seam trial" samples and median
per model.

Result (the same paired benchmark as the auto-tune entry above): no change on
these models. Exports are byte-identical and the trial ran as often as before
(1, 4 and 6 samples; medians 0.130 → 0.136, 1.447 → 1.495 and 10.931 → 11.093
s, noise): none of their targets had zero-area geometry as its only defect.
The change stays as a correctness fix of the trigger.

## Oversample 8: why a better source does not survive transfer — analysis — 2026-10-21

The furniture corpus baseline on main (`491340a`, 80 files, 255 LOD pairs)
compares each profile with `default`. `oversample-8` improves the packed source
(137 better, 17 worse, 101 tradeoff), but its grouped transfer is mixed
(65 better, 61 worse, 129 tradeoff). In the corpus, `default` and `oversample-8`
pack the same welded, pre-optimized source at 512 px with density normalization
and reparameterization; for the square texture metric the aspect preparation is
the identity. The requested internal oversample (4 against 8) is the only pack
setting that differs.

Findings from the code:

- `XatlasRepack.RepackSingle` returns xatlas's own atlas size, which is the
  internal oversampled raster (about requested × oversample), not the requested
  resolution. `NormalizePackedLightmap` keeps it as the square side.
- The corpus passes that side to `GroupedShellTransfer.Transfer`, and so does the
  workflow: `repackedAtlasWidth` is the same side, used by Forward transfer, the
  donor-seam trial resolution and Reverse's seed resolution.
- Grouped transfer derives its UV2 tolerances from that side:
  `ComputeUv2PixelMargin(side, 1.25 px)` for out-of-bounds margins and `2.5 px`
  for bounds (transform and candidate rejection), and the planar-recovery band in
  `RecoverFinalProjection`. When the packs reach oversample 8 and 4, each is half as
  wide in UV space at 8 as at 4, and both are 4–8× narrower than a texel of the
  512 px lightmap.
- The pack budget may lower the requested oversample (`TryResolveInternalPackDimensions`);
  the corpus row does not record the reached factor, but `atlasSide / resolution`
  shows it.

Hypotheses, each with the measurement that settles it:

1. **Transfer side (H1).** The mixed transfer comes mostly from the narrower
   tolerances, not from the packed layout. Settled by
   `grouped-at-resolution` (transfer at the requested 512 px): if oversample 8
   against 4 becomes mostly better at the same side, H1 holds. The side change
   alone (requested vs internal, at oversample 4 and at 8) also shows whether the
   production default (internal side at oversample 4) costs quality.
2. **Source-atlas gate (H2).** A cleaner source opens the source-atlas recovery gate
   (`GroupedShellTransfer` recovery is disabled for a source with overlaps,
   collapsed faces or out-of-bounds UV2). Recovery then runs where it did not, which
   can trade one metric for another. A `better` source verdict does not open the
   gate by itself: the source may still keep a blocking defect. Settled by the traced
   gate table: pairs whose gate goes from closed to open with a `tradeoff` or `worse`
   transfer point here, and more clean-chart recoveries confirm it. The count misses
   merged and overlap-group candidate selection, which the gate also enables, so an
   unchanged count does not rule H2 out. The retention table only shows whether the
   source gain survives.
3. **Reached oversample (H3).** Some packs do not reach 8. Settled by the reached
   oversample distribution.
4. **Metric noise (H4).** Many tradeoffs differ only in the area-weighted or worst
   anisotropy within a few percent while defect counts are equal. Settled by the
   per-metric table: if defects (`degenerateFaces`, `overlapPairs`,
   `uvDegenerateFaces`) are mostly `same`, the mixed verdicts are stretch-only.

Tooling: `FurnitureCorpusTests` adds the `grouped-at-resolution` rows under
`MESHLAB_CORPUS_OVERSAMPLE_ANALYSIS=1` and traces grouped transfer there
(`sourceAtlasRecoveryAllowed`, `cleanChartRecoveries`); standard captures run untraced;
`Tools~/FurnitureCorpus/oversample.py` writes the breakdown; `report.py` now
compares each profile with the default row of the same method and shares its
per-metric verdicts with the analysis.

Measurement pending: one corpus capture with the control on main, then
`oversample.py`. No production change follows until the numbers settle H1–H4;
if H1 holds, the candidate change is to pass the requested resolution (or the
internal side divided by the reached oversample) to transfer and recovery.

## Atlas overlap scan: triangles by reference — 2026-10-21

`UvAtlasDiagnostics.Measure` is the overlap scan behind every transfer quality
measure, contact audit, envelope audit and packing validation. Its `Triangle`
is a 96-byte struct (face, chart, three double points, bounds, area) held in a
`List<Triangle>`. In the pair loop each charged pair copied `triangles[j]`, and
the predicates took both triangles by value: `Separated` copied them once, each
of its six `SeparatedBy` calls again, and each `Project` once more, so a
candidate pair copied about 2.5 KB before any arithmetic; `IntersectionArea`,
`Clip` and `Cross` also copied their points.

The triangles now live in an array read through `ref readonly` locals, and the
predicates take `in` parameters. The arithmetic and its order are unchanged, so
reports are identical bit for bit.

A standalone .NET 8 harness (Unity types shimmed) compared the previous and
the new `Measure` on 72 configurations: 60² and 150² cell grids at jitter 0,
0.6 and 2.5 cells (from a clean packed grid to heavy overlap), two seeds,
budgets unbounded / 2,000,000 / 5,000, with and without `crossChartOnly`. Every
report field matched, including the bits of `pairAreaSum`, the samples and the
sorted conflicts. Scan time (two timed repetitions each, grid construction
included): 3,698 → 2,827 ms (−24 %). Unity's Mono JIT handles large struct
copies no better than RyuJIT, so the editor gain is expected to be at least
as large.

Measurement pending: `Tools~/run-transfer-performance.ps1 -Repetitions 3
-Density 32`, control = main before this change, with
`compare-transfer-performance.py` confirming all exports are byte-identical.
The stages that run the scan include "Forward quality measure", "Forward seam
quality measures", "Forward seam contact audits" and "Native envelope audit".

## Forward donor-seam trial: measure each layout once — 2026-10-21

The seam passes this entry describes were removed on 2027-01-01 with the splitting of faces.

A Forward target whose shell transfer leaves overlaps, collapsed faces or
stretch above 4 runs the donor-seam trial (`PrepareForwardSeamsAsync`), and
the same `TransferUvQuality.Measure` (per-face metric plus a whole-mesh
2,000,000-comparison overlap scan) ran on identical input several times:

- the legacy layout (target with the shell-transfer UVs): in the workflow, again
  as the `before` of every incremental pass and of the final check when no
  pass produced a mesh, and again at the start of surface recovery;
- each prepared mesh: after its pass, again as the next pass's `before`, again
  in the final check, and again in the workflow after it is returned.

None of these inputs changes once measured (the target and legacy UVs are
read-only here, and a prepared mesh is never edited after its pass), and the
measure is deterministic, so each layout is now measured once per call. The
workflow passes its legacy measure in and receives the returned mesh's.

Surface recovery also built its own copy of everything the seam passes had
already prepared: clean inputs, donor capture and charts, donor shells and the
legacy contact audit (the same 2,000,000-comparison scan with conflicts). With
shared passes (the default) it now reuses that preparation and projects with
its own options on a copy of the target, leaving the shared projection as it
is. Passes already share the donor and its charts because seam refinement only
reads them. `shareSeamPasses: false` keeps the independent control.

`SharedRecoveryAndReusedMeasuresMatchIndependentPreparation` compares the
published mesh, sources and reference with the independent control, checks
that the returned measure equals a fresh measure, and that recovery builds no
second set of donor charts.

Measurement pending: `Tools~/run-transfer-performance.ps1 -Repetitions 3
-Density 32`, control = main before this change, with
`compare-transfer-performance.py` confirming all exports are byte-identical.
The stages are "Forward donor seam trial", "Forward seam quality measures" and
"Forward seam contact audits".

## Reverse face projection on worker threads — 2026-10-21

The native batch and the query backend option this entry names were removed on
2026-12-23; the number of target faces is the one condition left.

`ProjectFaces` projected every target face in order on one thread: the chart
search, three corner snaps, four interior probes and the parent-footprint
coverage per face, for every LOD pass of Forward seam preparation and Reverse
(initial and refined faces, frozen shells, prepared chains). A face reads only
its own corners, the donor charts and their indexes, and writes only its own
three pixels and its record, so faces are independent. The only shared state
was the comparison budget counter, the chart-bounds candidate list and the
optional native (Embree) batch, which keeps per-surface state between faces.

Passes now run on worker threads when the native batch cannot be active
(query backend Legacy/Managed, or no query library) and the pass has at least
`ParallelProjectionMinimumFaces` (256) target faces. Each worker owns its
candidate buffer; each face writes a copy of its record, published in face
order afterwards. The budget stays exact: every face is charged from the
pass's starting count plus the charges other faces have already published.
That sum, plus the face's own running count, never exceeds the ordered pass's
total, so a face that exceeds the budget here means the ordered pass exceeds
it too, and a pass whose total is within the budget passes every check of the
ordered pass (each check compares a running count that is at most the total).
Once the published charges exceed the budget no further face starts, so an
over-budget input still stops after about one budget of work (plus the faces
already in flight) instead of projecting every face first. When any face
fails or the total exceeds the budget, the pixels are restored and the pass is
repeated in order, which reproduces the same result, exception and message. Cancellation still surfaces as
`OperationCanceledException`.

`ParallelFaceProjectionMatchesTheOrderedPassIncludingBudgetFailures` compares
pixels and every record field of both paths on a curved four-chart donor with
a hole, at budgets that pass exactly, fail by one query, fail halfway and fail
on the first face, and checks that an over-budget parallel pass leaves the
targets untouched.

Measured with `Tools~/run-transfer-performance.ps1 -Repetitions 3 -Density 32`
(`d393c61` → `371d90d`, Cafe_Table_A_01 / Modern_Kitchen_A / kamaz_Off, i9-14900K,
Unity 6000.2.6f2): every export is byte-identical, but the worker threads are
slower on all three models. "Face projection" in Forward 0.021 → 0.084, 0.79 →
2.36 and 4.84 → 8.68 s; "Forward pipeline" 0.45 → 0.68, 3.81 → 6.55 and 18.20 →
27.33 s; Reverse total 1.3–1.5×. "Parent footprint coverage", summed over workers,
rose 100–137× (Kamaz Forward 1.4 → 186 s over 50,429 calls), far beyond what
32 threads sharing the work would explain: the workers wait on each other.
The likely cause is allocation: the footprint check builds new lists for every
clipped edge and a LINQ region list for the tolerance fallback, and Unity's Mono
runtime uses the Boehm collector (`mono-2.0-bdwgc`), whose allocation lock and
stop-the-world collections serialize allocating threads. Not verified.

Result: rejected as the default. `ParallelProjectionMinimumFaces` defaults to
`int.MaxValue`, so every pass runs in order as before; the parallel path and its
equivalence test stay for a later attempt, which should first make the footprint
check and corner probes allocation-free and measure again.

## Reverse envelope audit: clip only cross-family pairs — 2026-10-21

After native placement, `ReverseUvNativeFamilyPacking.TryPackCore` scans the
packed family envelopes with `UvAtlasDiagnostics.Measure` and collects every
overlapping pair. Ancestors and their descendants share pixels in the packing
proxy by design, so most overlapping pairs are within one family, and the
decision then discarded them: only a cross-family conflict, an incomplete scan
or an invalid face refuses the trial. On Kamaz this audit took 4.9 s of the
exclusive Reverse solve (`Transfer/PERFORMANCE.md`).

`Measure` gained `crossChartOnly`. The envelope's chart of each corner is now
its face's family (material). A same-family pair is still charged to the
comparison budget at the same place in the scan, but it is neither clipped nor
counted. With the default budget (2,000,000) below `MaxConflicts` (4,194,304),
an incomplete scan can only come from the budget, so completeness, the
comparison count and every cross-family conflict match the whole scan: the
refusal decision is identical. Only the refusal log changes, from all
overlapping pairs to cross-family ones. `UvAtlasDiagnosticsTests` checks
equal comparisons and completeness at every budget.

The prepared cross-LOD footprint audit has the same shape, but its same-LOD
pairs rarely pass the bounding-box test, so it is left unchanged.

Measurement pending: `Tools~/run-transfer-performance.ps1 -Repetitions 3
-Density 32` control (main) against this branch, with
`compare-transfer-performance.py` confirming byte-identical exports; the gain
is the "Native envelope audit" sample.

## Reverse preparation: reuse an unchanged Full Pipeline result — 2026-10-21

Reverse with "Prepare with ordinary Transfer" ran the complete Full Pipeline
again on detached copies of the imported meshes, even right after the user ran
the same Full Pipeline on the scene entries. On Kamaz this detached preparation
is 16.2 s of the 37.3 s Reverse workflow (`Transfer/PERFORMANCE.md`), and the
paired benchmark already asserts that it reproduces the ordinary result byte
for byte.

A completed Full Pipeline now records, per included entry, the imported mesh
it consumed and the result it published, each by reference and by a raw
content fingerprint (`MeshAccess.Fingerprint`: vertex layout and streams,
indices, bounds, and skinning/blend shapes when present), plus its renderer
frame, source texture metric, forward UV reference and atlas size, and one
settings key over every context and workflow setting the pipeline reads.
The settings and inputs are taken before the run and must be unchanged after
it, because the asynchronous stages read materials and transforms while the
editor stays responsive.
Reverse preparation reuses that result only when the key equals the key of
the detached preparation it would build (shared atlas, finest included LOD as
source, every stage on, same copied settings) and every recorded fact still
holds. Otherwise it repeats the preparation exactly as before and logs why.
Scene edits are never reused, because the detached copy would take the
import's name. Reverse output is unchanged by construction: it receives copies
of the same meshes the detached run would produce.

`ForwardRunReuseTests` fail when a new context setting is neither keyed and
copied into the detached preparation nor listed as view state. The workflow
test checks reuse, a settings change and an in-place result edit.

Measurement pending: `Tools~/run-transfer-performance.ps1 -Repetitions 3
-Density 32` with `-DisableForwardReuse` (control) against the default run,
with `compare-transfer-performance.py` confirming all exports are
byte-identical. The cost of fingerprinting is the "Forward run fingerprint"
sample of the Forward pipeline.

## Auto-tune: choose attempts by measured UV defects — 2026-10-21

Full Pipeline auto-tune tries up to three binary-split separations and keeps
the best attempt. It scored an attempt as `shellsRejected + shellsOverlapFixed`,
with vertex coverage as the tie-break. `shellsOverlapFixed` only counts force3D
shells whose UV2 bounding boxes overlap. Collapsed UV faces, overlap pairs and
overlap area did not count at all, and seam-prepared targets always report zero
for both counters. An attempt with collapsed faces could therefore beat a clean
one that had a single force3D box overlap. The search also stopped as
"perfect" while targets still carried collapsed faces or overlaps.

Every target's final `TransferUvQuality` is already measured in the rendered
frame to decide the donor-seam trial. When the trial is accepted, the prepared
mesh is measured as well. Auto-tune now records that final quality per target,
re-measured after the publication clamp to [0,1] whenever the clamp moved a
coordinate, because clamping can collapse a face. Only aggregates are kept,
and only during an auto-tune attempt's transfer stage. Attempts are compared
lexicographically (`AutoTuneScore`), in this order:

1. targets whose transfer produced no UVs;
2. incomplete overlap scans;
3. invalid plus collapsed UV faces;
4. rejected shells;
5. summed overlap area (relative tolerance 1e-6), not pair count, which seam
   subdivision inflates;
6. the previous force3D counter;
7. vertex coverage.

Selection still needs a strict improvement. A perfect result now also requires
zero collapsed or invalid faces and zero overlap pairs. Zero-area 3D faces are
counted with `TransferUvQuality.Measure`'s own predicate and excluded. They
exist in every attempt and cannot be repaired by a separation.

This can select a different separation than before, so outputs may change
where attempts differ. The stricter perfect condition can also run more
attempts. PR #295 removes attempts whose symmetry split repeats.

Validation pending: Full Pipeline on the private corpus (PR #294 matrix,
`autoTuneChosen`), comparing collapsed faces, overlap area and time per model
against main. Unit tests cover the ordering, tolerance, perfect condition and
the geometry-degenerate count.

## Auto-tune: reuse attempts whose symmetry split repeats — 2026-10-21

Full Pipeline auto-tune runs symmetry split, repack and transfer for up to
three binary-split separations (10%, 5%, 20%). It stops early only after a
result with zero issues and at least 99% vertex coverage, which Kamaz never
reaches. The separation is read only by `ApplyBinarySplit`. A model without a
shell whose 3D separation ratio falls between the thresholds, a model whose
splits are all N-fold, and every run with the symmetry step skipped give all
attempts identical working meshes. Each such attempt still repeated the whole
repack and transfer.

After the symmetry stage, the pipeline streams the content of every included
working mesh (positions, normals, tangents, colours, all UV channels and
indices, but not its name) into one SHA-256 hash together with its split flag.
Names are excluded because retries restore "(Clone)"-suffixed copies; names
only label derived meshes and logs. If hashing fails, the attempt runs in
full. If an earlier attempt had the same hash, the attempt skips repack,
transfer and evaluation.
It restores that attempt's `HasRepack`/`HasTransfer` and stage outcomes, then
continues. Repack and transfer are deterministic for identical meshes and
settings, and a new best attempt requires a strict improvement, so a repeat
can neither be selected nor stop the search. The chosen meshes are restored
exactly as before. `UvTransferWorkflow.reuseIdenticalAutoTuneAttempts = false`
keeps the old path. A differential test compares both paths on a quad LOD
pair with transfer disabled: three repacks against one, with the same
published atlas bytes and stage outcomes.

Logs gain one Info line per reused attempt. Diagnostic captures omit that
attempt's repack/transfer stages because they were not executed.

Measured with the paired benchmark (`FrozenForwardReverseComparison`, density
32, Cafe_Table_A_01 / Modern_Kitchen_A / kamaz_Off), Unity 6000.2.6f2 batchmode
on an i9-14900K, three runs per arm, control `285147e` against `f2bcc88`.
`compare-transfer-performance.py`: all 120 exports per run have identical binary
numeric values; inputs, atlas dimensions and audit counts match. Medians (s):

| Model | Forward pipeline | Detached forward preparation | Forward repack (samples / s) | Forward transfer (samples / s) |
|---|---:|---:|---:|---:|
| Cafe_Table_A_01 | 0.38 → 0.39 | 0.17 → 0.17 | 1 / 0.14 → 1 / 0.14 | 1 / 0.20 → 1 / 0.20 |
| Modern_Kitchen_A | 3.11 → 3.15 | 3.14 → 3.07 | 1 / 0.42 → 1 / 0.43 | 1 / 2.60 → 1 / 2.62 |
| kamaz_Off | 47.80 → 16.34 | 47.79 → 16.52 | 3 / 2.34 → 1 / 0.77 | 3 / 44.63 → 1 / 14.70 |

On Kamaz all three separations produce the same symmetry split, so two of the
three attempts are reused: shell transfer falls from 30 to 10 samples and the
donor-seam trial from 18 to 6. Cafe and Kitchen stop after their first attempt
and are unchanged. Reverse is unchanged (Kamaz exclusive 12.82 → 12.70 s,
overlap 29.85 → 29.80 s). How often attempts repeat across the furniture corpus
is left to the variant matrix's `autoTuneDistinctInputs` field (PR #294).

## Point-branch recovery: skip the contact scan without a single-point branch — 2026-10-21

`UvPointJunctionRecovery` runs on every unpacked chart in
`ReparameterizeStretchedShells`, both before packing and in the Reverse seed.
Charts are partitioned by full indexed edges, so a hard normal edge splits one
UV island into several edge-aliased patches. Those patches share two or more
position/UV aliases with their neighbours and can never rotate, yet each such
chart still paid one complete whole-chart contact scan with conflict
collection before the branch loop skipped them.

The anchors are now found first, from the same original coordinates, and the
chart returns before the scan when no non-main patch has exactly one anchor.
In that case the previous code also returned null, so UVs, refusals and the
anchor chosen for a rotatable branch are unchanged. A rotatable chart pays the
same scans and the same shared comparison budget as before. The early return
checks cancellation first, so a cancelled token still throws where the skipped
scan would have thrown.

Measured with the paired benchmark (density 32, Cafe_Table_A_01 /
Modern_Kitchen_A / kamaz_Off), Unity 6000.2.6f2 batchmode on an i9-14900K,
three runs per arm, control `76d1c36` against `285147e`.
`compare-transfer-performance.py`: all 120 exports per run have identical
binary numeric values; sample counts match. Medians (s):

| Model | Forward pipeline | Forward transfer | Reverse exclusive | Reverse overlap |
|---|---:|---:|---:|---:|
| Cafe_Table_A_01 | 0.39 → 0.38 | 0.21 → 0.20 | 1.66 → 1.62 | 2.90 → 2.84 |
| Modern_Kitchen_A | 3.18 → 3.11 | 2.66 → 2.60 | 4.32 → 4.27 | 5.78 → 5.66 |
| kamaz_Off | 49.61 → 47.80 | 46.21 → 44.63 | 12.79 → 12.82 | 31.24 → 29.85 |

The 1–5% differences stay within the run-to-run spread: exact, no regression,
no resolved gain.

Correction: "refusals are unchanged" did not hold for a chart with a
non-finite UV. The old code reached the shared-point lookup only after the scan
had refused such a chart (`invalidFaces > 0`). Looking the anchors up first
asked the counts dictionary for a key with NaN, which never equals itself, and
threw `KeyNotFoundException` instead of refusing.
`UvPointJunctionRecoveryTests.RefusalIsAtomic("invalid")` failed from this
commit on (local run on main, 2026-10-21). The lookup now uses `TryGetValue`:
such a vertex is no anchor, and the scan refuses the chart as before.

## Separate overlapped source branches at a single UV point — 2026-10-20

Some furniture charts join several edge-connected patches through only one
vertex. Their individual triangles can be isometric while the patches overlap,
so a stretch-only early exit misses the defect. Ordinary ARAP also lacks a
unique relative orientation at such a junction. A square with an overlapping
isometric triangle reproduces this in both mirrored and ordinary UVs.

After the existing ARAP/bevel passes, partition each chart by full indexed
edges. Keep the largest patch fixed. A branch may rotate only when it has one
shared anchor; exact position/UV aliases across duplicated vertex streams also
count as anchors. Apply one orientation-preserving rigid transform to the whole
branch. Never change positions, triangle indices, material UV0 or the shared
anchor. Charts with nonmanifold edges, invalid UVs or collapsed UV faces are
refused by this additional pass.

Try quarter turns before finer angles, at most 31 orientations per branch.
Check every moved face against its original intrinsic anisotropy (the existing
1% relative tolerance) and winding after Float32 rounding. The whole-chart
contact scan must complete, remove every contact between the moved branch and
the rest of the chart, and retain only pairs already present in the original
chart. Reducing pair count while leaving the branch covered is not accepted.
All attempts share 200,000 pair comparisons;
budget exhaustion or cancellation publishes no partial chart. Existing quality
thresholds and the native plugins are unchanged. Contacts whose area fits within
a Float32 coordinate-rounding band along the two triangle perimeters do not
trigger a rigid branch rotation. They remain in diagnostics and need precision
repair; the pair probes use the same shared comparison budget.

The supplied shelving LOD0 now has 25 overlap pairs instead of 33 and maximum
anisotropy about 152 instead of 171. Its frame retains zero contacts and zero
collapsed UV faces. The ordinary grouped-transfer LOD1 result has zero overlap
pairs instead of one; its pre-existing four degenerate faces and extreme
stretch remain. The kitchen countertop's near-contact is below the rounding
band, so its existing eight source/four target overlap pairs and extreme
stretch are retained. These source results agree
in off, legacy and adaptive symmetry modes. This is a bounded improvement,
not acceptance of either furniture model's complete lightmap layout.

Two portable overlap controls and all three private shelving modes fail before
the integration and pass after it. Kitchen controls additionally protect the
downstream target from regression. Copy-only source/export checks preserve exact oriented geometry and
authored FBX UV0; original fixture files remain untouched. Additional controls
cover clean charts, mirrored winding, cancellation, exhausted initial/search
budgets, nonmanifold edges, invalid input, duplicated anchor aliases and contact
slivers that must stay reported without a large rigid displacement. A covered
branch control reproduced a misleading pair-count improvement before the
complete-separation guard and now refuses the unchanged overlap atomically.

Exploration: replacing ARAP's Float32 rest frames with double/cross-product
frames recovered seven previously ignored narrow countertop triangles, but the
final packed result gained contacts and a collapsed face, so that change was
discarded. Forced boundary initialization and whole-chart planar projection did
not provide a clean general repair and are also excluded. Remaining continuous
chart folds and packed thin-triangle distortion need a separate experiment.
Rotating the kitchen's numerical contact initially reduced source overlap from
eight pairs to seven but increased ordinary target overlap from four to eleven;
even small-angle trials produced five. That regression is excluded by the
coordinate-uncertainty eligibility check, not by relaxing any diagnostic.

## Recover an invalid forward atlas from oriented surfaces — 2026-10-20

An overlapped UV result can have an apparently ideal stretch of 1. The ordinary
seam recovery then vetoes the correct donor with stretch 2 because it compares
against this invalid layout. Its early return also treated low stretch as
completion even when contacts remained. A two-quad control fails on the previous
seam preparation and passes with this recovery.

After the existing seam trials, try their established source projection with a
stricter normal agreement of 0.9. Retain the existing ambiguity, interior, parent
footprint, winding, source-quality and query-budget checks. Unsupported faces
keep their legacy coordinates. Healthy legacy faces retain their individual
metric bound; overlapped faces may use the existing absolute anisotropy limit 4.
Accept only a complete output with no overlap, invalid/degenerate triangles or
out-of-bounds UVs and maximum anisotropy at most 4. A partly repaired atlas is
refused. The caller can accept this clean result even when the invalid baseline's
scalar stretch looked better. This is an explicit change to comparison against
invalid faces, not a change to the absolute quality limits.

The detached copy preserves ordered Float32 triangles and every original corner
attribute except UV2. It carries the selected donor reference into subsequent
work. Projection runs off the editor thread in async mode and owns its inputs
through cancellation. Eight portable cases cover the failing overlap control,
unsupported and opposed surfaces, healthy-face protection, unchanged healthy
atlases, synchronous/asynchronous equivalence, and cancellation without leaks.
A bounded recovery refusal keeps the previously prepared mesh and its donor
reference instead of discarding it. The budget-one control reproduces the thrown
donor-tie comparison refusal before this guard; cancellation and unexpected errors
still propagate and clean up owned meshes.

Private Shelf_C validation separates asset repair from solver changes. Its LOD1
has four internal duplicate cap triangles and two bridge triangles without an
LOD0 counterpart. In a separate copy these six faces are removed and material
UV0 is projected from LOD0; the remaining positions and winding are retained.
Ordinary Full Pipeline on the complete body plus both doors produces 472 source
and 310 target triangles, with zero collapsed triangles and zero UV overlaps.
The target viewer score is 84/100 (body alone 85/100), maximum anisotropy 3.980
inherited from the door source and aligned area 0.999973. Model assets and private
diagnostic probes are not included in the package change.

Local Unity 6000.2.6f2 validation: 577 passed, zero failed, 19 optional skips,
including transfer, recovery, capture, performance and FBX round-trip suites.
The budget-refusal follow-up passes 146 related Transfer cases with zero failures.
The coverage job now requires TransferRescoreTests and ForwardSurfaceRecoveryTests.
A measured local run passes all 15 cases and covers 103/108 changed executable
lines across both Transfer fixes (95.4%), including all 26 rescoring lines that
the previous CI filter left unmeasured. The 80% Sonar threshold is unchanged.
The Playground control retains the preceding experiment's triangle counts,
0/12/911 overlap pairs, stretch and aligned-area measurements at LOD0/1/2.
It is deliberately not accepted as a partly repaired atlas. The separate Shelf_C
FBX copy passes per-triangle geometry, UV0, UV1 and submesh checks after import;
the existing small-UV-seam document pass is needed for the new FBX's close seams.

## Bound merged-shell rescoring by geometric correspondence — 2026-10-20

UV0 coverage could replace an exact geometric donor with a distant chart during
merged-shell rescoring. Two identical quads ten units apart reproduce the error
when only the target material UVs move to the other chart. The accepted rescore
also stored centroid distance in the surface-distance field, misleading later
deduplication and diagnostics.

Bound each alternative by sampled vertex and face-interior surface distance,
using the existing hint allowance (four times the original squared distance,
with a mesh-relative numerical floor). UV0 still ranks physically compatible
alternatives. Record the accepted surface metric rather than its centroid gap.
No projection, atlas, normal or quality thresholds are changed in this experiment.

All seven portable regressions fail on the previous implementation and pass
with the bound. They cover matching at scales 0.001/1/1000, complete UV output at
0.01/1/1000, an admissible coincident alternative with a different centroid, and
unchanged input mesh snapshots. The millimetre case tests matching only; this
experiment does not claim to repair every downstream projection limitation.

Local Unity 6000.2.6f2 validation: 416 passed, zero failed, 14 optional skips.
The Playground full-pipeline comparison retains 15,532/8,246/5,673 triangles,
0/12/911 overlap pairs and maximum anisotropy 2.557/2.493/380.866 at LOD0/1/2.
LOD1 aligned area increases from 0.9901909 to 0.9902186; other listed quality
metrics are unchanged. Existing coarse Playground defects remain explicit.

Shelf_C also contains incompatible/duplicate LOD1 surfaces, and its remaining
projection failures are a separate experiment. This bound alone is not a claim
that the original Shelf_C atlas is clean.

## Combined ready Transfer corrections (2026-10-17)

This PR combines the qualified selected-reference, complete donor attachment,
family alignment/packing, exact selected-shell vertex recovery and prepared
coarsest-rim corrections. It supersedes the earlier isolated local snapshots
below; their numbers describe their respective historical sources.

Current combined verification: 550 passed, zero failed, 16 optional skips across
three real models in both directions with Burst required; 85 clean public
regressions; both FBX compile variants. All 37,080 Reverse triangles preserve
ordered Float32 geometry, and every original quality, winding, provenance,
contact, precision and work gate remains in force. The affected wall retains
7/7/5 islands, aligned finest shells and a 428 px atlas at 80 texels/metre.
Its coarse Reverse maximum anisotropy improves from 2.19 to 1.17.

Remaining limitations are explicit: 313 middle-LOD per-face anisotropy increases
relative to the older independent native unwrap are real; the ordinary coarse
projection still has a face with anisotropy about 113. Full common-contour
correspondence for partial contributors is not established. Another model's
atlas placement and worst correspondence error change within existing gates.
This is a bounded correctness improvement, not completion of every Transfer
defect or the separate startup responsiveness work. Rejected private trials
and diagnostic capture hooks are excluded.

## Prepared Reverse foundation: recover a complete damaged rim — 2026-10-17

An existing shared-corner recovery can repair an extremely stretched face while
worsening its healthy neighbour. Prepare a complete damaged rim before freezing
the coarsest LOD. Keep the largest healthy connected main unchanged; develop the
complete smaller triangle-tree donor from its intrinsic geometry and weld only
its side of the existing common boundary. Refuse authored seams, nonmanifold
input, contacts, winding changes and incomplete development. This repairs the
shape of the entire damaged donor; it is not arbitrary per-vertex stitching.

Evaluate the established repair first. The alternative must fit every original
and established per-face metric and preserve the established exact corner-alias
partition in both directions. New contact trials use only the original budget
remaining after the established outer audits. Finer newborn-island repair keeps
the previous implementation. Existing density, precision and final packing
checks remain authoritative; no threshold or work limit is increased.

A local full run passed 546 tests, failed zero and skipped 16 optional cases,
including three real models in both Transfer directions with Burst required.
The clean portable package passed 81 cases; both FBX compile variants passed.
The new helper has zero analyzer findings with S3776/S3267 enabled, and the
complete analyzer diagnostic multiset matches the previous implementation.
A meaningful seam-continuity control fails on the preceding private candidate.

On the affected coarse model, worst Reverse anisotropy falls from 2.19 to 1.17;
its repaired rim faces are approximately 1.0. The atlas remains 428 pixels at
80 texels/metre, with the original triangle count, shells and continuous edges.
This is a partial local correction: the separate ordinary coarse projection
failure and finer comparative distortion remain unresolved. Other-model atlas
placement changes; unchanged-source subpixel exceptions require complete family
precision proofs. Passing these tests does not establish a complete contour
solution for every contributing shell across the LOD chain.

## Shared UV points and adjacent whole-island correspondence — 2026-10-16

Ordinary Transfer can leave a one-ULP split at a shared lightmap point when an
incident face retains an old overlap flag even though its projected UVs are now
healthy. Two established healthy neighbours may authorize a proposal for the
complete exact position/legacy-UV/donor group. Every incident face still passes
the current degeneracy, absolute/relative metric and winding checks; the existing
independent full-mesh contact audit decides whether the proposal is published.
The correction retains real legacy UV seams and different donor branches.

Frozen Reverse can then encounter adjacent fine islands whose independent fits
overlap. After all existing rigid and affine matches have failed, offer one rigid
translation of the complete later island using an exact shared surface point.
Only inherited, unambiguous same-parent boundary points provide constraints.
Disagreeing constraints are refused; accepted neighbours remain unchanged. All
original anchor-reach, relative/absolute metric, contact and work checks remain.
The rescue runs last so it cannot displace a successful affine correspondence.
No coordinate rounding, tolerance increase, face deletion or native change is used.

The unchanged copied inputs/settings run ordinary and exclusive Reverse on
Kamaz_Typhoon, CementWall and Old_Sofa. The CPU suite passes 471 tests, fails zero
and skips 16 optional cases, with Burst required. All 76510 output triangles match
exact geometry. Kamaz changes two ordinary UV triangles: both complete shared
edges at the LOD2 cabin now have equal endpoints. Its remaining 116/372 and 59/134
ordinary collapsed-face/overlap counts are unchanged. Reverse inherits 15346
faces versus 15312, with a 4509 versus 4519 px atlas at the same 256 tex/m; all
Reverse final atlases retain zero collapsed faces and unexpected overlaps.
CementWall and Old_Sofa retain all 26 stable outputs decoded-identical in both
directions, including the preceding Sofa topology repair.

Seven raw relative metric flags qualify under the existing precision policies:
complete cross-LOD family membership is identical, and one common similarity per
whole family has at most 0.000632 texel residual. One microscopic face uses the
existing 0.01 texel resolution rule; the other faces meet the existing rigid-family
altitude rule. A visible regression from premature rescue is rejected: an isolated
three-source/three-target bevel fixture fails before the ordering fix and passes
after it. Portable controls cover stale flags, genuine degeneracy/seams/donors,
boundary ambiguity, reach, cancellation and preservation of the affine result.
Both FBX compile configurations pass. Private capture hooks and imported models
are excluded from publication. These correctness runs are not a new performance
benchmark. Evidence: `_results~/forward-winding-review/boundaryprioritytrial-*`.

## Repair malformed frozen-foundation UV topology — 2026-10-16

Old_Sofa LOD2 contains a connected chart with a branched UV boundary and Euler
characteristic zero, although its geometric quotient is an orientable manifold
disk. A stretch/contact-only input audit leaves this internal UV slit in place.
Before cutting the frozen Reverse foundation, weld detached UV unknowns only
when their geometric quotient is a manifold disk and their existing UV topology
is not. Edge orientation, vertex fans and boundary topology reject geometric
holes, non-manifold contacts and required cuts on closed surfaces. Valid UV disks
are retained. Positions, texture UV0, triangle order and original meshes survive.

Use the existing ARAP iterations, with seed UV area expressed in the rest
geometry's units during the solve, then restore coordinate units. This prevents
texel density from tripping ARAP's existing area-collapse test. Every face retains
the caller's metric limit, existing relative tolerance and winding; complete
local contact and existing final atlas/padding/work audits remain mandatory.

Interactive preparation captures Unity UV arrays on the editor thread and runs
the numeric frozen initialization on its worker. ARAP and its conjugate-gradient
and Tutte solves observe cancellation before committing coordinates. The chart
acceptance check uses the caller's configured relative-stretch tolerance. A
strict-zero fixture and cancellation controls reject private mutants that ignore
these contracts; async preparation retains the synchronous output.

A portable connected twelve-face disk reproduces the internal hole: its
integration test fails on the old foundation and passes after preparation. All
17 portable controls pass, including reflected/scaled UVs, real holes, closed
surface cuts, cancellation and the comparison budget. Both FBX variants compile.
The full CPU suite requires actual Burst: 457 passed, zero failed, 16 optional
fixture/backend skips. Ordinary and Reverse runs include Kamaz, CementWall and
Old_Sofa. All 76,510 published triangles match unchanged geometry. Ordinary
outputs and both Kamaz/CementWall Reverse layouts retain their decoded values.

Old_Sofa Reverse LOD2 loses the malformed internal three-edge slit; maximum
stretch falls 3.553 to 2.959, P95 1.629 to 1.314, aligned area 50.77% to 56.58%,
with zero collapsed faces and unexpected overlaps. The only relative derivative
exception is a sub-0.001-texel face in an otherwise unchanged 847-face family:
all its corners fit one common similarity within 0.000167 texel, inside the
existing 0.01-texel precision policy. No tolerance is changed.

With the same Fill atlas setting, final packing selects 8x instead of 6x density
and a 1422 instead of 999 pixel atlas. This is a real output-size tradeoff, not
a fixed-resolution performance result. This slice prepares only the coarsest
frozen Reverse foundation. Ordinary Kamaz defects and four collapsed ordinary
Old_Sofa LOD2 faces remain. Local evidence: `_results~/forward-winding-review/`.

## Exclusive Reverse: reuse resident native charts and buffers — 2026-10-15

The existing xatlas API permits another PackCharts call after ComputeCharts.
Keep one resident atlas for one final exclusive frozen-family packing operation,
under its existing global native lease. Exact UV Float32 bits, indices and face
materials determine chart reuse. Operation-owned immutable footprint identities
also reuse the prepared flat/index/material arrays. Changed masks invalidate the
resident entry; failed preparation is never cached. Disposal, errors and
cancellation release the atlas/lease. No native ABI or plugin changes are needed.

Three alternating pairs use the same frozen quality/shared-prefix/Burst/PR253
control, copied FBX/import metadata, 32 tex/m, 2 px padding, narrow cuts, reach
0.05 and exclusive Reverse with Fill atlas. Kamaz still executes 22 placements,
but prepares charts 16 times with 6 cache hits; CementWall executes 12 placements
with 1 preparation and 11 hits. All 150 stable outputs, inputs and quality reports
match byte for byte. The input+chart preparation timer includes array construction
in both arms; its boundary is explicitly instrumented in the frozen control.

| Model | Reverse control / reuse (s) | Including preparation (s) | Input+chart preparation (s) |
|---|---:|---:|---:|
| Kamaz_Typhoon | 21.688 / 21.172 | 37.917 / 37.296 | 1.423 / 1.078 |
| CementWall | 2.067 / 2.030 | 2.717 / 2.689 | 0.0177 / 0.0015 |

The observed whole-Reverse reduction is only 2.38% / 1.78%; Kamaz timing ranges
overlap. Charts-only reuse had no resolved whole-solve gain. Buffer reuse removes
additional setup work, but placement and exact audits remain dominant. This is
not a large acceleration of the transfer or a live FPS measurement. Keep the
bounded resident implementation; a multi-context cache needs a different native
ownership API, not more live instances of the current singleton bridge.

The publication-only native/transfer regression suite passes 433 cases, fails
zero and skips 16 optional cases with actual Burst execution required. Six
additional timed runs each execute both required models without skips. The
published CPU candidate excludes the separate GPU prototype and its CPU scan
refactor; the later Sonar S3973 fix adds only an outer foreach block. CI compiles
both FBX variants and checks identifiers/dependencies. Evidence:
`_results~/native-chart-publication-check/`. Plugins and the owned project's
manifest/lock remain identical. Earlier combined cache/GPU measurements and
their separate NaN assertion rerun remain in `native-chart-reuse-final` and
`gpu-envelope-audit`; they are not the publication-only test count.

## Reverse final packing: port exact work trims — 2026-10-15

Port the managed PR253 trims onto local integration `846d08f5`, retaining its
whole-island matching, continuity and published-position quality fixes. Reuse
per-LOD face/index lists and surface group keys, avoid unused discrete orientation
ranking on aligned trials, skip the just-failed (0,0) rescue phase, and defer the
Float32 snapshot/shared-corner alias map until repair is needed. Repair order,
padding, Float32 and metric gates, density candidates and logical budgets stay
unchanged. A reordered precision test ensures already-validated faces still join
the aliases when a later face first needs correction.

Three alternating copied Kamaz/CementWall pairs retain all 150 stable output files
byte for byte and the input hashes/frames. Kamaz transform/validation median is
5.316 -> 2.933 s; nested Float32 stabilization is 0.459 -> 0.057 s. Native calls
remain 22, whole-atlas audits 13, and 63 duplicate failed family validations are
removed. Whole Reverse median is 28.275 -> 26.137 s, but workstation CPU/disk load
causes wide ranges, so the 7.6% difference is preliminary. CementWall shows no
whole-solve gain (2.131 -> 2.229 s). See `Transfer/PERFORMANCE.md` for all ranges.

Do not import PR254 concurrency as a proven accelerator: its older five-pair
study found no corpus gain and Kamaz exclusive was 6.5% slower. Keep its path out
of this continuation. Default native plugins are unchanged; Intel experiments
remain OFF. Burst direct-call/job/scalar integration from the preceding commit
is retained, but exclusive native family packing does not execute Burst raster.
Next inspect native placement/envelope work; do not reduce quality audits or
skip density candidates merely to lower runtime.
An independent capture records 22 requests (density 1/2/3/4/6/8: 2/2/6/4/4/4
calls). Its first proxy has 98122 triangles for 2762 families versus 31842
published chain triangles, and 66736 proxy faces have altitude <=0.01001 base
texel. These guards/connectors are not exported faces or a safe removal list.
The capture keeps all 37 stable Kamaz outputs identical and is excluded from
performance medians.

426 regression tests pass, 0 fail, 16 optional private skips, Burst required.
Both FBX compile variants and identifier/dependency guards pass. Test project
manifest/lock restored exactly. Artifacts: `_results~/transfer-packing-audit/`.

## Whole-island correspondence with inconsistent bevel anchors — 2026-10-15

Baseline: main `1945a383` (1.2.10). The reported CementWall case reproduces
with ordinary preparation, Legacy Fixed symmetry, 32 tex/m, 2 px padding,
narrow junction cuts enabled, and exclusive frozen Reverse UV at reach 0.05.
Baseline: 388 inherited / 1750 new faces, 2142 px atlas. A failed whole-island
similarity mixes anchors from large surfaces and inconsistent small bevels;
rejecting that proposal makes otherwise corresponding whole charts new families.

Keep the existing complete-anchor fit first. On failure, test at most 32
triangle-seeded similarities, ordered by anchor surface area. A proposal needs
complete three-corner agreement on at least 80% of that candidate's geometric
anchor area; refit that support together. The complete island retains one
similarity/reflection, with unchanged metric and sibling-contact audits. Faces
whose anchors do not fit are extensions, never fabricated inherited faces.
Successful similarity matches retain priority across all candidate donors.
If none passes, one full-rank affine fit may deform the complete island using
all of a candidate's face anchors. Every anchor must fit within the existing
projection budget. Every face must also retain the existing absolute metric
limit and at most the existing 1% relative stretch increase; complete-island and
sibling-contact audits still apply. Singular/non-finite proposals are refused.
No finer triangle subdivision, tolerance relaxation or native plugin changes
are introduced.

The same reproduction exposed an independent bounded-footprint subtraction bug:
an infinite supporting edge fragmented remainders even when the bounded donor
had no positive-area intersection. Keep such a remainder intact. Dense 32x32
donor controls, with and without a real interior hole, exhaust the old 2048-piece
limit at 72927 comparisons; the corrected subtraction completes both without
changing that limit, the work budget or the texel band.

The CementWall trial completes with 1079 inherited / 1059 new faces and a
1522 px atlas. The large LOD0 islands have whole-island correspondences; new face
counts include extensions and do not mean every such face is a separate island.
The existing publication quality audits pass. Private FBX files are not committed;
the opt-in paired harness retains model hashes and verifies input immutability.
Artifacts and rejected controls: `_results~/transfer-shell-diagnostics/`.

Kamaz's current importer settings reproduce ordinary donor-seam recovery changing
the total LOD2 triangle count from 3158 to 3264. Reverse repeats that preparation.
Two retained front points acquire differences of 1.19e-7 and 1.79e-7 UV, with the
same donor labels. Vertex splitting at these numeric discrepancies can fragment
an intact UV2 island; UV0/normal boundaries do not necessarily bound that island.

The recovery trial now preserves shared original position/UV2 points for the same
donor. Only healthy, originally non-overlapping faces qualify. Samples must agree
within the existing texel band; incompatible samples and distinct donor seams
stay separate. Every snapped point retains the absolute and relative metric
checks. A bounded audit checks all changed faces against every other face using
the existing overlap predicates; an uncertifiable trial retains the original
successful recovery. Interactive execution runs this additional CPU work on a
worker and awaits cancellation before releasing owned data.

Review follow-up: stretch and absolute area do not detect a reflected face.
Preserve the sign of each healthy face's UV area both before accepting a shared
point and in the final continuity audit. Existing mirrored winding remains valid;
no metric, contact, padding or work limits change. Six orientation cases expose
four failures before the fix and pass afterward, including both winding signs
and unchanged-winding controls. The CPU-only publication suite passes 439 tests,
fails zero and skips 16 optional cases with Burst required. All 50 stable model
files retain identical decoded values, including double bits; four JSON files
differ only in equivalent final-digit numeric formatting. Both FBX compile
variants and identifier/dependency guards pass. Evidence:
`_results~/forward-winding-review/`. This guard does not remove the existing
ordinary Kamaz collapsed-UV and overlap defects.

On the copied Kamaz, body LOD2 has 726 UV2 connected components instead of 788,
and the checked front points have no new discontinuities. Body triangles remain
3148 (3264 across all five meshes). Native donor-seam subdivision is not disabled.
The unified Forward LOD2 audit retains the previous 59 collapsed faces and 134
unexpected overlap pairs: those remaining defects are not claimed solved here.
Reverse publication audits pass, with no new fine triangle splits.

The seam validator also used repeated Float32 vector operations for barycentric
positions, while the actual mesh writer accumulates decoded attributes in double
and rounds once. A copied Kamaz triangle supplies a regression where the former
validator collapses two corners but the published mesh retains positive area.
The validator, refreshed metric frames and shared projection positions now use
the writer's interpolation. New projection positions are reconstructed from the
original face/barycentric map and the captured projection origin. No precision
or quality limit is relaxed, and original corners/streams remain unchanged.
Kamaz LOD1 has 12537 triangles rather than 12546; LOD2 remains at 3264. Its 59
collapsed UV faces / 134 unexpected overlap pairs remain unresolved. Reverse
after this correction has 15312 inherited faces / 2762 packing families, a
4519 px atlas, and no overlaps or finer cuts.

With the affine fallback, Kamaz inherits 15311 faces rather than 15295, with
2763 rather than 2766 packing families. The atlas is 4519 rather than 4507 px;
this is a correspondence improvement, not a packing-size or speed claim.
CementWall remains at 1079 inherited faces / 1522 px. These comparisons use the
same copied inputs and settings; all Reverse overlap and split counts are zero.

The discarded synchronous source guard built complete shell descriptors and
streams only to check channel presence. Metadata now supplies that check; worker
transfer analysis and cache invalidation of LOD hints remain intact. One copied
Kamaz sample measured the old guard at 22.1 ms versus 0.17 ms including reflection
for metadata. Diagnostic full-pipeline samples were 36.10 / 37.81 s, and detached
preparation 31.42 / 32.46 s. These include capture/validation and are not a claim
of live responsiveness or a statistically resolved total speed improvement.

Validation: 194 passed / 4 optional private-fixture skips in the full model and
focused regression run; a subsequent 131-test worker/capture/CementWall run also
passes. Both compile-check FBX configurations pass. Original input snapshots
remain unchanged. A trial protecting healthy faces increased subdivisions
elsewhere; unconditional seam retention caused an extra overlap; limiting each
cut to its local segment risks internal T-junctions. Those trials are not retained.
The expanded affine/position regression and copied-model run passes 204 tests
with 4 optional private-fixture skips. A partition-backtracking trial and a
planar boundary projection trial did not reduce the remaining forward defects;
neither is retained.
A subtexel cut-line snapping trial also failed the existing unsafe-corner
regression (it introduced a cut where complete inherited triangles must stay
intact). It is discarded, with that regression and the cut precision limits
unchanged.
Final exact-source regression run (including the broader Reverse UV suite):
300 passed / 6 optional fixture skips / 0 failed. Both FBX compile variants,
identifier guard and tool dependency checks pass. The copied-model results
above are from `published-position`; `final-transfer` contains the final
regression XML/log. New front discontinuities remain zero, with 726 connected
body UV2 components on Kamaz LOD2.

## Forward transfer: per-shell work without whole-mesh copies — 2026-10-14

The paired performance runs exclude ordinary (forward) Transfer, and a code
read of that path found per-shell work that scales with the whole mesh:

- `SymmetrySplitShells` built every shell snapshot from fresh `mesh.vertices`
  and `mesh.normals`, two full array copies per shell (per prescribed parameter
  × shell in `SplitWithParams`). The streams are now read once and re-read only
  where the existing code already re-reads them, after an applied split (the
  split helpers write the mesh exactly when they return a nonzero count).
  `SplitWithParams` also memoizes a shell's UV0 overlap until the next split
  instead of rescanning every shell for every parameter and both match passes.
- Per-shell overlap scans (`HasUv0Overlap`, `TransferCandidateQuality`
  overlap, `CandidateHasOverlap`) allocated whole-mesh UV and chart arrays per
  shell and candidate. `UvAtlasDiagnostics.ShellGeometry` renumbers the shell's
  vertices into compact arrays. Face order and corner coordinates are unchanged,
  so the scan's triangles, grid, pairs, area sum and completeness are the same;
  only `outOfBoundsVertices`, which none of these callers reads, now counts the
  shell's vertices instead of the whole mesh.
- The diagnostic-only Phase 2a-cov 3D coverage pass (a whole-source BVH plus one
  query per target face, used only for a Verbose log) runs only when that log
  is enabled.

No transfer decision, UV, ordering or tolerance changes. The paired benchmark
times the complete ordinary pipeline as `Forward pipeline` (export excluded) and
the detached re-run as `Detached forward preparation`. Measured on the private
three-model corpus (Intel Core i9-14900K, Unity 6000.2.6f2, 32 tex/m, 2 px
padding, Fill atlas): a = `a5c5deb`; b/c = `3552a3c5`, which carries this change
plus reverse-only packing and Burst changes that the forward pipeline does not
call (b and c differ only in reverse validation concurrency). Medians of three
runs of a and five of b and c:

| Model | Forward a (s) | Forward b (s) | Forward c (s) | Detached a (s) | Detached c (s) |
|---|---:|---:|---:|---:|---:|
| Cafe_Table_A_01 | 0.53 | 0.46 | 0.47 | 0.30 | 0.24 |
| Modern_Kitchen_A | 4.40 | 3.86 | 3.84 | 4.23 | 3.91 |
| Kamaz (`kamaz_Off`) | 30.39 | 28.09 | 27.78 | 29.82 | 28.93 |

Ordinary Transfer is about 13% faster on Kitchen and 9% on Kamaz (a → c); Cafe
is too small to resolve. The detached preparation gains less (8% / 3%). Forward
outputs and all 120 exported geometry/UV/ancestry/quality files are
byte-identical across all arms. Artifacts:
`_results~/transfer-performance-20261014-eighth/`.

## Transfer performance: immutable footprints and equivalent placement search — 2026-10-13

Baseline `97d8828f` (1.1.52), branch `codex/transfer-performance`.
This experiment adds opt-in stage timing and counters for the paired forward /
reverse benchmark, then reuses immutable whole-family proxy footprints within
one final pack. It does not change density candidates, rotations, overlap rules,
shell correspondence, Float32 repair or publication audits. Cache retention is
bounded and no cache survives a final-pack call. Ordinary Transfer,
`GroupedShellTransfer`, `XatlasRepack` and `SymmetrySplitShells` are unchanged.

The continuation profiles fallback candidate search separately from placement
audits. Its indexed occupancy lookup must keep the complete candidate trace,
refusals and work budgets equal to the original traversal. Both overlap policies
are checked on the same three private models and all exported geometry, UV and
ancestry reports are compared by their exact binary numeric values (without
tolerance); JSON decimal formatting may differ at the final printed digit.

The native continuation replaces only bit-image intersection and padding
dilation traversal. It must reproduce the original clipped storage-word
predicate and every eight-neighbour dilation pixel exactly. Local
native builds use `MESHLAB_COPY_PLUGINS=OFF`; plugin publication still requires
`build-native.yml`. Differential mask tests and replay of every real native
request cover both overlap policies; managed final UV audits remain unchanged.

The next managed continuation indexes the first colliding mask span for integer
x positions on a repeatedly searched occupancy row. The index is local to one
Find call and one immutable row window. Preparation is bounded; a partial final
span resumes at the original prefix. Logical work accounting must stop at the
same over-budget span, and every candidate/audit trace must stay identical.

The native search continuation owns one immutable integer occupancy snapshot
per Find call. It advances through occupied candidates in bounded chunks and
returns the next free candidate to the existing managed placement/UV audit.
Logical work, row/span priority, jumps, phase retries and all stop conditions
must match. Chunks resume inside a long span query so cancellation remains
responsive. Older plugins fall back to managed search. Private native builds
are loaded only by explicit test configuration; package binaries remain
published through `build-native.yml`.

The combined continuation binds all xatlas calls in the private benchmark to
the same rebuilt library as footprint search. Version 2 additionally shares
immutable occupancy rows between rotations of one family; mask cursors remain
private to each Find. Snapshot owners are recreated after occupancy changes,
and native searches retain their row data until disposal. Legacy exports and
managed fallback remain compatible.

An optional Editor assembly uses Burst/Collections to compute triangle raster
spans in parallel with Strict floating-point mode. Spans are merged in the
original triangle/row order. Small masks and bounded oversized buffers retain
the scalar path. A BurstDiscard execution witness prevents reporting managed
jobs as accelerated. The benchmark scopes compiler runtime flags without
writing EditorPrefs. Every native/Burst result must retain the exact baseline
UV, geometry, ancestry, work budgets and packing decisions.

The Intel oneTBB continuation is an opt-in native build experiment. Large
brute-force chart windows evaluate independent read-only rows in an eight-thread
arena. Reduction preserves first-inside early return, rotation priority and
stable metric/distance ties; chart commits and random placement remain serial.
Small windows and the first eight rows retain scalar traversal. The normal
build stays dependency-free until native replay and the paired corpus establish
a measurable benefit. oneTBB sources are pinned to 2021.12.0 commit
`9afd759b72c0c233cd5ea3c3c06b0894c9da9c54`. Burst and shared snapshots stay enabled
in both benchmark arms.

The first full oneTBB trial preserves every UV bit but slows Kamaz overlap by
about 6%; native-only timing is insufficient to qualify it. The revised row
search stops already-running late rows after an earlier inside fit, shares only
a strictly lower feasible metric for pruning (equal metrics remain eligible),
and allocates the parallel row table only after the scalar prefix fails. Both
native replay and complete Unity solve measurements must be repeated.

Revised final result: Cafe whole reverse solve 1.165s -> 0.746s without overlap,
2.875s -> 1.698s with overlap (36% / 41% reduction). Kitchen gains about 3% / 1%;
Kamaz is effectively unchanged (16.370s -> 16.351s / 34.173s -> 33.736s), so the
initial slowdown is removed. Six fresh final runs retain all 120 baseline
exports' exact numeric bits, counts and packing decisions; both full suites
pass 288/305 with 17 optional skips and zero failures. Six native suites and all
74 recorded requests also pass on the revised source. Real Burst work remains
unchanged in both arms. The oneTBB option stays experimental/OFF; publishing an
ON build is blocked without native runtime integration. See the seventh
continuation in Transfer/PERFORMANCE.md for artifacts, limits and the earlier
unreproduced ordinary Kamaz NullReferenceException.

The baseline runs at 32 tex/m show final packing dominating reverse solve on
Cafe Table, Modern Kitchen and Kamaz. Therefore the first optimization targets
repeated footprint preparation rather than GPU projection. A faster query
backend remains a separate experiment after packing costs are reduced.
Reproduction, timing semantics and verification:
[PERFORMANCE.md](Transfer/PERFORMANCE.md).
Artifacts: `_results~/transfer-performance-20261013/`.

Intel-library continuation, 2026-10-14: optional ISPC integer masks preserve
all 74 native requests and all 120 complete UV exports, but do not improve
packing and regress Cafe overlap by roughly 9%; the backend stays OFF.
Embree CPU query batches on the three real model geometries are faster on
Kitchen/Kamaz, but direct primitive traversal changes boundary hits and tied
donor UVs. It is a private query experiment, not an enabled transfer/bake path.
The IPP byte-mask adapter is exact but loses to existing word dilation after
conversion; the separate 1u adapter fails exact comparison. oneMKL was assessed
against the packing and managed ARAP code, not numerically benchmarked.
See [INTEL_LIBRARY_BENCHMARKS.md](Native/INTEL_LIBRARY_BENCHMARKS.md) for full timing
scope, compatibility failures, pinned dependencies and reproduction.

Compatible Embree continuation: discovery/proposals now feed the original
managed primitive tests and tie order. Three final processes pass 956,040 strict
result-bit comparisons on nine fixtures; actual 64²/128² bake bands retain all
map bytes and counters on Cafe/Kitchen/Kamaz. Large Kamaz nearest batches gain
1.54x/1.62x, but small batches and Kitchen rays regress. This is a private
prototype, not a production/default backend or complete reverse speed claim.
See [EMBREE_COMPATIBILITY.md](Native/EMBREE_COMPATIBILITY.md).

Production-path continuation: Reverse centre queries now use an optional typed
backend and bounded buffers local to one projection call. Per-chart native
batches were usually too small on the real corpus, so one global donor tree
discovers full-reach candidates, followed by exact managed resolution within
each original chart. A global nearest proposal must never narrow another
chart's search. Small batches, missing plugins, oversized donor inputs and
candidate overflow keep the managed path. Final UVs, ancestry, ambiguity,
comparison budgets and packing decisions remain the strict qualification gate.
The optional `meshlab-queries` target built from `Native~/src/embree_queries.cpp`
with pinned Embree 4.3.3 and was never published; it was removed on 2026-12-23 with
the C# backend and the ISPC / IPP sources (commit `97e92e3` has them).
Paired full-workflow measurements and limits:
[REVERSE_QUERY_BACKEND.md](Transfer/REVERSE_QUERY_BACKEND.md).

## Remesh chart merge continuation: fitted thin parts — 2026-10-10

- Continuation after native voxel-2 position correction: three CafeChair
  roundoff faces produce zero-area UVs under all three charting variants.
  Surface-fit revision 2 uses the healthy adjoining normal only for final
  regularization of float-roundoff faces, under existing feature/topology/
  surface audits. Six scale/protected-edge controls pass. Exact Simplify inputs
  and rejection counters are retained; clean UV certification still does not
  imply acceptable stretch (12,219.9 on the intermediate CafeChair repair).
  Its completed saved-setting case selects a certified broad result: 30,128
  faces / 663 islands, mean/worst stretch 1.07793/7.36968, zero UV defects,
  1,557.9 seconds. The narrow 896-island packed candidate is refused for one
  tiny same-chart intersection; certification is not relaxed. The long case
  passes, while final corrected public controls run separately from its three
  outdated prototype fixture failures.
  Packing controls use byte-identical Simplify inputs: no merge finishes in
  62.9 seconds but retains 3,641 islands / worst stretch 12,216.9. Fast packing
  plus merge reaches a certified 898-island / 3.89556 narrow checkpoint, then
  is stopped after the 30-minute research budget without a full-case pass.
  The remaining broad bracket cannot beat 898 islands after its rejected
  upper budget falls to 2,233 joins; early exit and rejected-pair reuse remain
  proposed performance work. See the replay's packing-control table.

- Same Remesh UV0 chart-merge experiment; baseline `fc62cc8`. Legacy transfer,
  `GroupedShellTransfer`, `XatlasRepack` and `SymmetrySplitShells` are unchanged.
- Coarse fitting includes long patches next to short cross-section edges and
  retries reduced motion under the existing topology/distance gates. Broad UV
  merging must preserve the quality already achieved by narrow merging, rather
  than spend the original atlas's larger stretch allowance.
- Historical voxel-1 Park at 64 / Solve On: same 2,946 triangles, target RMS 0.0415130 → 0.0405652;
  112 → 113 islands, worst stretch 2.85105 → 3.12150, zero overlaps/degenerates/OOB.
  Reverse maximum rises within the unchanged surface gate. The 83-island variant
  with worst stretch 5.38553 is rejected. This does not solve fragmentation or
  coarse-voxel thickness. Garbage_Chute and Park Solve Off retain their metrics.
- At 128, Solve Off fails native unwrap; Solve On improves distances but retains
  worst stretch 14.2755. These research rows are not quality acceptance evidence.
- Protocol and measurements: [surface fitting replay](Remesh/SURFACE_FIT.md).

## Progressive reverse atlas — 2026-10-09

### Mandatory final packing independent of seed preparation — 2026-10-11

Same PR225 experiment, continuation from `6f3f66d0`. The editor workflow always
requests final shared-family packing, including when it consumes an existing
coarsest-LOD UV2 layout from Repack or Transfer. Optional uniform filling controls only the common scale;
it no longer depends on seed preparation. Intermediate vacancy placement remains
part of projection, but cannot become a successful final atlas by itself.

The final pack no longer adopts the entire intermediate coordinate array when
rectangle packing fails or a fresh placement has a higher bbox cost. A rectangle
refusal tries complete triangle-footprint packing on an empty canvas instead,
with no old family placements pinned. Further optional improvement starts from
that completed fresh pack. An unsuccessful required final pack is reported as
failure before publishing any mesh, preserving the previous editor result.
All ancestry/overlay families retain one rigid move and all LOD audits still
gate publication. Controls cover preparation/filling independently, actual donor
movement, projected detail ancestry, empty-canvas ring nesting and final-packing
failure without intermediate publication.

Verification: 358 EditMode cases pass, zero fail, and 28 optional fixture cases
are skipped; the last donor-selection/status edits pass five additional focused
controls. Twelve actual FBX Reverse chains complete across three models, both
overlap policies and both seed paths, with zero collapsed/invalid faces and zero
unexpected overlap pairs. All 30 Forward exports match the preceding baseline.
Both FBX reference-compile variants pass. Kamaz fragmentation and visible empty
regions remain; these checks certify completed packing, not optimal density.

Artifacts: `_results~/reverse-full-repack-20261011/`.

### Stable donor charts, local cut retention and native family envelopes — 2026-10-11

Continuation of the same PR225 experiment, baseline `160d976a`, with main
`9ab555c9` merged in `8459785`. New finer-LOD parameterization is prepared on
the complete detached input, using authored charts, local ARAP and planar
lightmap-only joins across texture seams. Retries interpolate that immutable
parameterization instead of re-unwrapping whichever faces projection leaves
unsupported. UV0, mesh streams, source geometry and source FBXs are preserved.

Strip subdivision recreates face records, so ordered overlap references are
rebuilt against the current records before chart allocation. Intrinsic rescue
flags reflect actual packing repairs, including valid local triangles whose
altitude disappears after Float32 translation. Previously explicit strip
regions are not subdivided a second time by the legacy junction finder.

Refinement protects the complete donor/recipient patch and donor ancestors,
keeps baseline overlay ordering, and prioritizes protected inheritance during
the first contact arbitration. If a patch retry cannot advance, optional cuts
are retained for that input and its immediate donor; unrelated inputs can
still keep their cuts. Publication retains coverage, stretch and contact gates.

Repeated overlap audits now start from the original projection layer, rather
than the rank assigned by the previous arbitration. Removing or recutting a
neighbour cannot accumulate stale overlay ranks. Seam copies retain this
scratch state; existing serialized ancestry fields are unchanged.
Compact seed preparation propagates the actual packed density to finer charts.
Current-LOD underlay rollback rebuilds support flags from surviving projections,
so refused details cannot leave orphaned support in the contact audit. These
address the two Reverse findings in review `5484582384`.

Final packing additionally tests xatlas's existing PreserveShape UV packing on
the actual triangle union of each ancestry family. Disconnected pieces receive
short connecting proxy triangles for native chart discovery; a bounded search
can fall back to a conservative envelope. Precision-sensitive families can be
packed in a low-coordinate header without an intermediate Float32 rescale. No
proxy triangle is exported. All descendants and ordered overlays receive the
same quarter turn, common scale and translation. Native normalized output is
converted back using its actual width/height, and a larger common canvas is
accepted only under the atlas limit and a lower bbox cost per unit density.
Sub-ULP phase retries occur before Float32 rounding; complete family contacts
and actual exported triangle metrics still gate every result. Additional proxy
connectors can reserve part of a concavity. The native candidate is optional
and wins only when its bbox cost improves; valid existing shells are retained
otherwise. Triangle-footprint compaction and ring controls remain in place.
Packing also tests twice the common pixel density in a larger canvas, with the
same two-pixel gutter. It accepts this only at a lower bbox cost per unit
density. This reduces the gutter overhead of thousands of small charts without
stretching, shrinking, or independently moving inherited family members.

Artifacts: `_results~/reverse-cuts-pack-20261011/`. The complete fresh model
comparison and test counts are recorded in
[REVERSE_UV.md](Transfer/REVERSE_UV.md#forward-against-reverse-on-three-models).

### Authored-chart seed preparation by default — 2026-10-11

Continuation of the same progressive Reverse experiment on PR225, baseline
`81e9fb59`. Coarsest-LOD preparation now retains authored UV0 chart domains,
uses the ordinary Repack ARAP repair in world metric, and applies the existing
per-chart normalization, intrinsic-face rescue and audited seed packing.
Matching 3D/UV edges weld only chart scratch topology. Source mesh attributes,
material slots and original face identity stay detached and preserved.
Independent renderers and point contacts keep separate domains. UV0 overlaps
between different domains are resolved by packing; self contacts still trigger
local repair, and packed UV2 receives the full cross-chart contact audit.

Unity seed charting is an explicit disabled-by-default option, never an implicit
fallback. Existing seed cut, barycentric ancestry, projection and final family
packing checks remain active. The shared Repack ARAP implementation is exposed
internally with cancellation; its ordinary Transfer callers retain their
previous settings and behaviour. Local unsupported finer-LOD charting is a
separate path. Benchmark and regression evidence is recorded in
`_results~/source-seed-default-20261011/`.

Fresh full-pipeline runs complete all six Cafe/Kitchen/Kamaz policies at
32 tex/m with no collapsed UV faces or unexpected contacts in any LOD.
Thirty Forward mesh exports are byte-identical to the previous baseline.
The final graphics-enabled run passes 331 tests, skips 34 optional cases and
has no failures; both FBX reference compilation variants pass. Some donor and
seed junction trials still refuse and retain an audited uncut layout. Packing
is not uniformly better than the Unity seed. See the authored-chart section
of [REVERSE_UV.md](Transfer/REVERSE_UV.md#forward-against-reverse-on-three-models) for measurements.

### Actual UV components before shared-family packing — 2026-10-11

Same progressive Reverse experiment on PR225; baseline `a51de228`. A completed
Kamaz exclusive atlas retained region labels across independent placement of
disconnected UV pieces. Grouping by those labels reserved 18.35 million pixels
of rectangles in a 1.05-million-pixel canvas. Actual component families need
approximately 0.45 million padded rectangle pixels at the same density. Final
packing now finds geometric/UV corner-connected components within each surface,
then joins explicit donor ancestry and ordered overlays. Corner-connected
region pieces, including the ring control's T-junction boundaries, retain one
motion. A reused label cannot pin separated islands to their original gaps.

Preliminary tightening also exhausted the budget shared with every fresh
footprint order. The orders now have independent bounded budgets, and their
work/refusal diagnostics are retained. This does not remove precision, stretch,
positive-area, overlap or gutter requirements. Frozen completed-chain replays
check every donor/descendant and underlay/detail relation against a common
quarter-turn, scale and translation, separately from the full pipeline runs.
Source geometry and UV0 are unchanged. Artifacts: `_results~/finalpack-20261011/`.
The completed model and regression results are recorded in
[REVERSE_UV.md](Transfer/REVERSE_UV.md#forward-against-reverse-on-three-models).

### Current-LOD underlays and triangulation-independent strips — 2026-10-11

Same progressive Reverse experiment on PR225, baseline `eccca7d1`. The attached
raised-rim and new same-LOD underlay controls both reproduce failures in the old
overlap path. New detail can now inherit UVs from newly introduced lower geometry
in its own LOD. Lower dependencies are resolved geometrically before mapping;
normal, ambiguity, metric and complete footprint checks remain active. Coplanar
independent renderers remain separate. Optional projection refusal restores its
allocated UVs and dependent detail instead of leaving an unclassified overlap.
The additive `projectionSupport` provenance is understood by the independent
audit and Viewer as well as the transfer's ordered contact graph.

UV-plane subdivisions replace tessellation-dependent cuts on unpublished seed
charts and newly unsupported finer geometry. Barycentric source maps compose
through donor and junction cuts; original material order is retained. Neighbouring
pieces may rejoin as a compact rectangle and new strips align to their compact
axis when rotation is enabled. Inherited family members are not recut or moved
independently. Ordinary source repacking retains its existing-edge cutting path;
the interim attempt to share interior cuts with the legacy matcher regressed
Kamaz's forward distortion and was removed before publication.

The final packing improvement rasterizes the union of all triangles in each
family across the LOD chain. A padded ring can admit an unrelated smaller family
inside its hole; a duplicated overlay remains at the same transformed coordinates
as its underlying faces. This is a same-size improvement of the valid rectangle
placement, not a claim of optimal packing. Metric/contact validation still checks
actual exported coordinates; placements unable to improve extent skip expensive
geometry validation.

Research, invariants and executable control details:
[REVERSE_UV.md](Transfer/REVERSE_UV.md#underlays-seams-and-family-packing). The 45-case control run passes,
including compactness and source-area tests, sparse T triangulation, three scales,
reflection, stacked underlays, renderer order and actual post-packing UV equality.
The first long corpus attempt was cancelled after exposing repeated validation
work; its partial passes are not reported as full regression validation.
Final corpus results follow after the complete fresh run.

### Scalable shared-family final packing — 2026-10-11

Continuation after the paired Forward/Reverse visual comparison rejected the
Kamaz and Kitchen results. The seed, new-chart rescue, projection metric,
refinement comparison and final export audit now use source-local triangle
corners transformed in double precision. BVH positions still share the same
relative world frame. Rounding those positions before measuring a nearly
collinear face could change its intrinsic metric and make a valid working
layout fail the exported-mesh audit. Neither positive-area faces nor vertex
attributes are removed to hide this failure; the stretch limit remains 4.

Independent rescue triangles test their actual placement before reserving a
seed cell. Fragile charts have priority near the atlas origin. The footprint
packer also starts from validated family coordinates and moves families
individually, so one immovable family does not discard every other improvement.
A refused optional density increase retains the tighter valid layout. Rectangle
packing cannot replace an existing layout with worse bbox cost at equal density;
a rectangle refusal still permits compaction of the validated triangle union.

Private paired captures at 10/32 tex/m remain distinct from acceptance tests:
they record a refused mode instead of calling it a successful Reverse result.
The intermediate source-metric run completes both Kitchen policies at 32 tex/m
with no collapsed faces or unexpected overlaps, but its 11.5/11.6% LOD0 bbox
fills are still unacceptable. Kitchen at 10 tex/m still refuses a thin seed
face. Final family fallback/compaction results and the frozen corpus gate must
be checked before publishing this continuation.

Refined source frames are reconstructed from editor-thread snapshots rather
than reading Mesh accessors on the projection worker. Viewer assessment also
retains the original local corners and transform: converting the whole mesh to
Float32 world positions first manufactured stretch on the thin captured faces.
Zero-length geometric edges keep the existing degenerate classification.

Final family candidates are rigid transforms or one common scale. Their 1%
relative derivative preservation gate now applies to texel-resolved triangles;
when both old and new minimum altitudes fit the configured subpixel boundary
tolerance, Float32 metric drift may pass the absolute stretch limit instead.
Every positive-area, winding and ordered-overlap check still runs. This does
not permit independently moving a detail away from its underlay or dropping
tiny source faces. The private model and frozen corpus results must still
validate this resolution-dependent placement policy.

Completed continuation artifacts: `_results~/reverse-model-repair-20261011/texel-policy/`.
Kitchen at 32 tex/m now fills 40.9/45.6% in exclusive/overlap modes, with zero
collapsed faces or unexpected overlaps; Cafe retains its accepted result.
Kamaz overlap fills 50.1%, but exclusive packing remains unacceptable at
34.1% (10.0% at 10 tex/m), and a junction trial still loses inheritance. Kitchen
at 10 tex/m retains a positive-area seed refusal. These are explicit remaining
defects; this continuation does not complete arbitrary-model Transfer quality.

Donor seam precision now reserves one Float32 spacing in the actual seed atlas
rather than eight spacings in the maximum configured capacity. Local emitted
geometry and composed barycentric mappings are audited before accepting cuts.
The nine-asset inherited-area gate passed without relaxing its threshold;
DressingTable recovered above its frozen acceptance threshold. The complete
affected run had 632 passes, 4 skips and one pair-count failure. Subdivision
changed that count while preserving the same overlap area. The frozen Forward
gate now compares overlap area, with a subdivision-invariance control. A focused
repeat passed 206 tests with 8 optional skips and no failures. Both FBX compile
variants passed. See [REVERSE_UV.md](Transfer/REVERSE_UV.md#forward-against-reverse-on-three-models)
for actual UV images, metrics, overlap-coordinate witnesses and limitations.
Main `cd8d848d` / package 1.1.42 is integrated after these captures. The shared
FBX export policy coexists with Binary polygon-split scratch documents and
source-format import probes. Post-merge validation passes 217 FBX tests with
one optional skip, including the four Binary/ASCII input/output combinations;
both reference compile variants pass. These export checks are separate from
the UV-model results above.

Continuation on PR225, baseline `30f2fd94`. The completed Kamaz chain exceeded
the previous rectangle packer's 16-million-work limit and retained the sparse
projection layout in both overlap policies. Final packing now joins explicit
donor ancestry and intentional overlap edges, then reserves each family's
complete footprint across all LODs. Every family receives one rigid quarter
turn, translation and the same global scale; neither LOD0 nor another member is
packed independently.

Disjoint guillotine cells and shelf rows replace overlapping MaxRects cells and
repeated containment pruning. Geometric capacity is searched separately from
Float32 placement validity, which is not monotone in scale. Thin families can
use all four quarter turns and padded fractional origins. A positive origin
phase belongs to its allocated cell; requested two-pixel gutters are preserved
rather than doubled. At the selected scale, shorter canvases in both axes can
reduce large internal empty rectangles without requiring a full square bbox.
Uniform final filling remains optional and records the actual resulting density.

Donor seam selection now finishes before final filling. Comparing two already
filled trials gave the uncut topology an unrelated density bonus and discarded
useful cuts on Wooden_Box_Long. The existing requested-density, inherited-region
and distortion gates still select the topology; one final family pack runs on
the chosen chain. It checks the actual Float32 output vertices and transformed
edges, including barycentrically created corners, with the exported-mesh audit's
arithmetic. Temporary output replacement remains atomic and detached from FBX.

Output rounding is checked against the existing world-space anisotropy limit,
the shared 1% relative metric allowance, normalized triangle area and all
same-LOD contacts. Only explicit ordered detail contacts are allowed. Invalid
placements are retried; failure retains the audited input coordinates. Scratch
intersection predicates for small families match the atlas scan; larger families
retain its grid and completeness/budget checks. The managed final pack runs in
the existing asynchronous path so the Editor can respond to cancellation.

The Viewer formerly rounded a second bbox-normalized Float32 atlas before
intersection checks. This could report contacts absent from the saved UVs.
Normalization now stays in double inside the same predicates. A partial shared
edge control reproduces the former false overlap and still detects a deliberate
intersection. Small nonzero transform scales no longer fail an absolute
determinant cutoff; finite-matrix, genuine singularity and transformed-face
collapse checks remain active.

The final 10 tex/m run passes 583 EditMode cases with four fixture/URP skips.
All 30 ordinary Transfer snapshots for Cafe, Kitchen and Kamaz remain byte
identical to the preceding reviewed baseline. The nine-model Reverse corpus
retains 16 accepted cases and the same two Kitchen seed refusals; inherited
surface coverage improves in every accepted case. Wooden keeps 72 source-face
splits in each policy (previously 73), with higher inherited coverage and no
refinement refusal. Kamaz packs 4,621/4,089 families into 512 square and raises
LOD0 bbox fill from 10.3/10.8% to 39.2/37.3%, with zero unexpected contacts in
both the raw audit and Viewer. Its overlap seam trial still refuses one inherited
region; final packing does not resolve that separate topology limitation.
At 32 tex/m, both completed chains also pass the raw/Viewer audits and the
explicit final-packing assertion: 1024 square, final densities 47.8381/39.7344,
LOD0 bbox fill 52.8/48.3%, and grades 90/89. The two separate LOD0 seam refusals
remain reported; successful packing does not waive them.

Latest main (`f9aad54c`, package 1.1.41) is merged. Its Foliage component lookup
uses the common topology disjoint set, and its preview follows this branch's
manual camera lifecycle. FBX helper refactoring retains PR225's corner-count and
polygon seam-split protection. Measurements and validation for this continuation
are recorded in [COMPARISON.md](Transfer/COMPARISON.md#kamaz-typhoon-benchmark).

### Texel-sized correspondence tolerance — 2026-10-11

Requested continuation on PR225, baseline `719cce0`. Local inherited metric
comparison permits 1% relative change. Refinement may spend up to 1% of the
density gained by uniform final-atlas filling; the requested minimum remains
audited. Projection and inheritance comparison
try 0.25/0.5 actual texels, rather than a percentage of a potentially very large
face. A failed existing coverage check subtracts the union of donor triangles
dilated by an inscribed octagon: the allowance stays within the Euclidean band
even at acute corners, and duplicate donors never count coverage twice.
Comparison uses the original face's final atlas pixels; barycentric area is
not interpreted as texels. Missing entire inherited faces still fail.

Planar forward recovery converts the same band into distance using the donor
chart's density and the known atlas resolution. With no resolution it retains
the prior exact footprint check. Forward and reverse retain zero-area geometry,
final UV degeneracy, real contact and intentional-overlap ancestry audits.
Clip predicates and Float32 representability preflights are unchanged.
Private fixtures can select the tested band via `MESHLAB_TRANSFER_BOUNDARY_TEXELS`;
runtime code does not read test environment variables.

Final packing fits the completed layout uniformly after integer rectangle
placement. This fills the residual outer strip without decreasing gaps or
changing an individual chart's proportions. Cafe's overlap/10-texel extent
regression is repaired without weakening its existing 0.93 extent assertion.
The restored Tire trial cuts 13 source faces in both policies (previously 6),
at 184.222 tex/unit versus the uncut filled layout's 185.597 (0.74% difference).

The 0.5-texel trial improves Kamaz's forward degeneracy count further, but loses
Park overlap's previously accepted donor cuts. It is rejected; the shipping
default remains 0.25 texel. Neither the cut-retention test nor the UV audits
are relaxed. Independent controls exercise the band in pixel and normalized
units, internal holes, duplicate donors, acute corners, work/cancellation limits,
one-percent metric/density bounds and uniform-fit padding.
Final isolated Unity 6000.2.6f2 replay: 373 cases, 370 passed, 0 failed, 3 optional
skips, including 23 new controls. Both FBX define reference builds, identifier
and dependency gates pass. Nine-model reverse corpus: 16 accepted / 18 trials,
with both Kitchen seed failures retained; Cafe and frozen Kamaz frame 3 pass
both overlap policies. Final Park cuts 251 faces in each policy; Shelf cuts 18.
Forward Kitchen Main LOD1 degenerates: 6 -> 0; Kamaz LOD1/2: 156/104 -> 131/94.
Their contact counts fall from 238/574/99 to 226/510/96. Strong legacy stretch
and Kitchen's Float32 seed face 53 remain unresolved. Captures and complete
metrics: `_results~/transfer-tolerance-20261011/REPORT.md` (local, ignored).
Native plugins, original FBXs and live Unity projects are unchanged.
PR review follow-up: planar recovery uses a scale-independent unit direction
and refuses a zero normal. Millimetre-scale donors retain the same texel-sized
plane test; an off-plane target cannot pass because Unity zeroed the area normal.

### Forward stretch and local donor-seam protection — 2026-10-11

Review continuation on PR225, baseline `2642445`: forward seam trials now use
the target renderer's local-to-world linear transform for every stretch gate,
including donor eligibility, projection, snapped corners, proposed cuts,
per-face rollback, incremental selection and workflow publication. Projection
positions and donor atlas coordinates remain in the existing shared local
frame. Double-precision transformed edges exclude translation. Reverse inputs
already contain world positions, so their additional stretch transform remains
identity; projection reach, overlap policy and tolerances are unchanged.

Two analytic controls use an 8:1 renderer scale: locally isotropic projection
must not replace a visibly isotropic legacy layout with 8x stretch; a locally
8x-stretched donor must remain eligible when it becomes visibly isotropic.
Both fail on the baseline and pass with the rendered metric. Source snapshots
must remain byte-identical. Broader fresh model results are recorded in the
private review replay report.

Review replay: 441/445 EditMode cases pass, zero failures, four optional skips.
Fresh Cafe_Table_A_01 / Modern_Kitchen_A / Kamaz forward outputs match all 30
pre-fix snapshots. Reverse completes 16/18 corpus trials with both policies;
Kitchen retains its two known seed-metric refusals, and difficult Kamaz frame
3 completes with overlap off/on. Final Viewer priority/lifecycle verification
adds 190 passing cases with zero failures. This fixes rendered-space trial
ranking; it does not certify the existing distorted layouts as clean.

Continuation of the transfer work explicitly requested on PR225; baseline
`2820d0a`. A mean Sander L² below 1.5 can hide severely distorted individual
faces. ARAP now also tests local anisotropy above 1.25, on a detached buffer,
and retains only candidates that improve the shell metric without introducing
collapsed faces or UV contacts. Grouped and single-mesh repack share this pass.

A coarse target UV0 shell can span several independently packed donor charts.
Forward recovery uses the existing donor correspondence/seam subdivision on a
working copy. The donor atlas stays fixed. Unsupported regions retain their
previous UVs; projection is rolled back per conflicting piece. Original faces
whose subdivision introduces Float32 contacts or worsens their metric are
protected locally, including incident edges. Final publication still requires
an improved whole-mesh metric and no increase in overlap area. Splitting an
existing contact can increase its triangle-pair count, so contact identity is
audited against original face pairs, rather than judged by that count alone.
Output classifications are rebuilt for the changed topology.

Reverse refinement now protects all affected original faces and donor ancestors
when cuts lose inherited/intentional-overlap coverage or worsen local distortion.
Other seams remain eligible. The inheritance, density and distortion gates are
unchanged; a protected face records `preserved-inheritance-or-metric`.

Final continuation verification: `release5/tests.xml` has 345 passed, zero
failures and five optional skips. `release4` separately verifies all 18 corpus
trials (16 accepted, both Kitchen modes still refused), preserved successful
Shelf/Park cuts, and both policies in the difficult Kamaz frame 3. Only forward
variant selection and additive trace fields changed after those reverse tests.
The full earlier `release2` replay accepts frames 1/2/3 in both modes and refuses
frame 0's real shared-frame geometry collapse. Reference compilation passes
with/without the FBX exporter define; CS0103 and diff checks are clean.

Private replay fixtures: Cafe_Table_A_01, Modern_Kitchen_A and uncompressed
`kamaz_Off.fbx`, plus the frozen Kamaz transform frames. Current forward controls
at 10 tex/m, 2 px padding and junction cuts:

- Cafe source / LOD1 worst anisotropy: 1.45490 / 1.53571, no overlaps or collapsed
  UV faces. Initial LOD2 subdivision retained a severely distorted unsupported
  region (worst 3,465,807.85; weighted 7,914.83). The existing-atlas-only trial
  reduces these to 2,027.82 / 6.02527, with zero collapsed faces or overlaps.
  One unsupported region remains; this is not a complete distortion repair.
- Kamaz main LOD1: 156 collapsed faces / 574 contact pairs, weighted anisotropy
  1,129.43. LOD2: 104 / 99, weighted 527.43. These are partial improvements,
  **not** a clean-transfer certificate.
- Kitchen remains defective: main LOD1 retains 238 contact pairs and six
  collapsed faces. Reverse seed preparation still refuses a positive-area
  Float32 sliver. Origin anchoring and oblique rescue trials did not solve the
  complete model and were removed; the metric gate was not weakened and the
  face was not silently deleted.

Nearly coincident donor rims (a 0.00000012-unit gap in the control) can make one
optional line invalidate earlier valid cuts. Incremental validation retains the
earlier partition and skips the unusable line. Forward recovery compares both
incremental variants with the original method and keeps only an improvement without increased
collapsed-face counts or overlap area. It reuses a fixed donor atlas and retains
legacy UVs for unsupported pieces, so the preflight altitude estimate for future
new charts is inapplicable there. Actual Float32 geometry, mapped UV metrics,
coverage, contacts and final publication guards still apply.
The conservative variant is still needed for coincident rims: dropping its
new-chart preflight globally regressed that control. An unsafe cut at an already
inherited corner retains complete triangles and the prior metric; the control
does not claim that this unsupported region has been repaired.

Replacing reverse refinement with that trial regressed previously successful
Shelf/Park cuts. The replacement was rejected. Reverse now tries the original
method first and retains successful cuts; the incremental variant retries an
accepted layout with no cuts and recorded precision refusals, under the same
chain comparison. Full-chain inheritance/density/metric failures retain the
original result rather than repeat an unsuccessful expensive search.
The corpus benchmark checks that previously successful seam cuts do not all
disappear. Per-piece forward diagnostics record the original face, candidate
metric, projection rejection and the adjacent face responsible for a precision
refusal. Snapping cut intersections to nearby vertices did not repair the real
Cafe case and was removed.

Regression controls include hidden local stretch, planar donor coverage/holes,
cross-chart target subdivision, collision rollback, immutable input snapshots,
both reverse overlap policies and forward-after-reverse reproducibility. Private
model tests assert numeric bounds, in addition to writing snapshots and quality
reports. These fixtures omit external material textures; this run does not certify
texture-aspect resolution through those materials. Artifacts are under
`_results~/transfer-quality-20261011/`; native binaries and live projects were not
modified.

Initial local verification: 342 EditMode passes, zero failures, four optional
fixture skips; reference compilation passes with and without FBX Exporter.
The seven-asset reverse control set retains 12/14 accepted runs; both refusals
remain Kitchen. Frozen Kamaz frames 1/2/3 accept both overlap policies, with
frame 0 still refusing an actual shared-frame geometric collapse. Kamaz overlap
can still retain the unsplit baseline when donor seams lose inheritance.
An additional whole-node ancestry retry did not remove that real-model refusal
and was discarded. No clean-UV claim is made for these accepted but unsplit runs.

### Metric-aware rescue vacancies — 2026-10-11

Continuation on PR225, baseline `5ffec80`. The supplied Kamaz log refuses a
new LOD1 face after both original and compact seed preparation. Frozen 512 /
10 texels-per-unit controls reproduce the same failure class: a positive-area
triangle with a 0.24-micrometre edge gets identical Float32 UV corners when
translated to high atlas coordinates. Reconstructing inside its collapsed
zero-width footprint cannot recover the metric; changing only the stretch gate
would publish invalid UVs.

Independent intrinsic rescues now participate in vacancy selection with their
source metric, rather than their already rounded UV bounds. Their longest-edge
frame defines the reserved rectangle, with at least one texel per dimension.
The existing placement and stabilization are tried first: every already valid
rescue layout is retained exactly, including its original Float32 phase spacing.
The alternative is used only if that layout cannot fit or a rescue loses its
metric. In that alternative the thinnest rescues are placed first. Cyclic bases, quarter-turns and bounded
Float32 translation phases are tested before reserving a vacancy; a failed
position is skipped, the transposed rectangle is tried, and the existing canvas
growth/size limits still apply. Rounded coincident UV edges cannot weld separate
rescues back together. Ordinary charts keep their rigid layout; inherited texel
coordinates, source geometry and the nominal density remain fixed. Publication
and independent overlap/stretch audits stay mandatory. An unrepresentable
triangle remains a refusal, including when no valid vacancy exists.

The frozen Kamaz harness supports explicit resolution/density, a single frame,
the actual junction/packing workflow, and required accepted frames. Source mesh
snapshots are compared after both policies. Its timeout covers successful full
chains rather than only fast refusals. Public controls include the two captured
thin triangles, occupied donor space, padding zero/two, both overlap policies,
final square normalization, exact configured metric-limit acceptance, unchanged
ordinary chart scale and refusal of an unrepresentable triangle.

Isolated Unity 6000.2.6f2: **118 passed, zero failed, nine optional corpus skips**
(365.4 seconds). The 512 / 10 texels-per-unit frozen Kamaz matrix changes from
eight refusals to six accepted chains: frames 1, 2 and the imported identity
frame 3 pass both policies, including independent final metric/overlap audits.
Exclusive results use 1024-square atlases; allowed-overlap results use 512.
Worst anisotropy ranges from 3.94729 to 3.99703; finest inherited area ranges from
90.824% to 92.475%; all six have zero unexpected overlaps/invalid/degenerate UVs.
Frame 0 retains its two earlier refusals because face 9057 collapses in the
shared *3D* frame, before new chart creation. The UV fix does not repair that
different defect. Low triangle-area atlas utilization and declined donor seam
refinement remain limitations. Both FBX-define reference builds and the
identifier/dependency checks pass.

The retained-layout follow-up completes **121 Unity tests, zero failures, seven
optional corpus skips** (521.3 seconds). The actual original/compact seed workflow
accepts the imported Kamaz frame in both policies at 10 texels/unit. All 18 policy
trials on nine FBX chains retain acceptance and atlas size against the current
`8740d15` seed/junction baseline: 16 accepted, the same two Kitchen seed refusals,
zero unexpected overlaps and no decrease in finest inherited area. Wooden's
per-mesh quality measurements are identical to that baseline; its independent
32-texels/unit standalone control passes both policies. The older `30fcd06`
Wooden report predates the finer-inheritance protection and is not the baseline
for this change. Original mesh snapshots remain identical. Both FBX-define
reference builds and identifiers/dependencies pass. Large reports are retained
in the E project's `BenchmarkReports/ReverseUV/codex-4c41a53-precision-20261011`
after the C drive filled during an earlier, discarded corpus attempt.

### Coarsest normalization, compact packing and junction paths — 2026-10-10

Continuation on PR225, baseline `30fcd06`, requested by the user. The forward
solvers/native ABI are unchanged. Narrow cuts previously required one direct
interior edge between two border vertices; extra tessellation prevented the
same geometric cut. A bounded shortest interior-edge path now crosses the join,
stopping at the opposite border. Width remains at most half a straight border
run, path detour at most 1.25 times its chord, and total oriented-box area must
improve by at least 15%. U/T/F/E/H/O/X/C controls cover rotated shapes with three
segments per original grid edge, complete overlap scans and unchanged metric.
Convex, nonmanifold and ambiguous charts retain the existing topology. No new
edge through a face interior is synthesized by this preparation pass.

Reverse preparation now normalizes world density per connected coarsest chart,
repairs invalid UV faces, tests compact rectangle packing with optional quarter
turns/axis alignment, and stabilizes intrinsic rescues at their final location.
Manual mode searches the highest uniform scale that fits; auto mode retains the
requested density. It never scales U and V independently. Incremental pruning
checks only new free-rectangle fragments, avoiding repeated scans of unchanged
pairs on fragmented Train inputs without increasing the packing work budget.

Initial trials were **not safe to publish**: blindly moving the seed reduced
DressingTable inheritance from 96.34% to 88.29%, and some placements failed the
independent final metric gate. Recentring already normalized tiny charts added
Float32 errors. Charts already within 0.1% of the requested world density, or
within the area uncertainty derived from Float32 coordinate spacing and triangle
perimeter, now retain their coordinates exactly. An analytic thin-chart control
checks exact preservation, including already repaired triangles. The normalized
original trial also retains its original canvas when a correction shrinks a
chart, avoiding a fresh global refit of unaffected coordinates. This is a density
normalization tolerance;
zero-area, stretch and overlap publication gates are unchanged.

Train exposed a separate one-ULP median-density change after valid per-chart
corrections: the inferred new-chart density changed from 1.923953533 to
1.923953652 and overlap inheritance decreased by 0.052343 percentage points.
The original-placement trial now carries the original seed's reference median
through projection/refinement, rather than re-estimating it after corrections.
The compact trial still measures its own seed. Frozen prior-commit trial reports
are accepted as the private benchmark baseline so this small correspondence
regression is detected independently of the current legacy solver.

The workflow compares complete chains from the normalized original placement,
compact packing and optional junction cuts. A candidate must preserve every
inherited barycentric region/overlap, density, distortion and atlas side; final
output meshes also pass the independent quality measurement used by the audit.
Failed candidates release their meshes and retain the accepted normalized
control. This may run two or three complete chains. Reports record `seedPacking`,
`seedChartRotation` and `seedPackingRefusal`; the viewport summary identifies a
retained safer layout. Frozen FBX and captured-case benchmarks use this same
workflow rather than bypassing seed selection.

Forward Transfer-only continues to inherit an existing atlas; enable the narrow
cut option before Repack/Full Pipeline. Reverse prepares the last included LOD
before projection and does not require a preceding forward transfer. Once the
seed has been accepted, vacancy placement still only translates new islands;
inherited texel coordinates remain fixed. Remaining Kitchen/Kamaz precision
refusals are recorded separately from passing unit or corpus tests.

Final isolated Unity 6000.2.6f2 validation: **179 passed, zero failed, one unrelated
optional legacy-input skip**, 533.6 seconds. With cuts enabled, all 18 current
solver FBX/policy trials match `30fcd06` in acceptance, atlas size, finest inherited
area, per-mesh quality and density: 16 accepted and two Kitchen refusals. Train's
only remaining measurement differences are triangle UV-area fractions below
2.7e-10 after normalization; inheritance and overlap counts are unchanged. The
eight Kamaz controls still refuse invalid Float32 seed placements. Both FBX
define reference builds, identifier/dependency checks and diff whitespace pass.
The earlier 36-row legacy/current run also retained acceptance and atlas sizes;
superseded packing prototypes are not counted as final validation. Wooden's
compact auto-density candidate is still rejected for lost inheritance, retaining
the 512-square layout and its low 7.34–8.37% triangle UV coverage.

### Final-placement intrinsic precision — 2026-10-10

Continuation of the reverse-atlas experiment on PR225, baseline `0596960`.
Both supplied Wooden_Box_Long logs are identical and load the older `0a544f5`.
Standalone reproduction on the PRE-PROD FBX at 32 texels/unit still refuses
LOD0 face 2 with anisotropy 6.4708. Its nonzero geometry is almost collinear;
normal Float32 shelf and atlas translations introduce shear even after an exact
intrinsic unwrap. Choosing only a different local base edge is insufficient.

Only a failed *independent intrinsic fallback* is reconstructed after its final
vacancy placement. Three cyclic bases, their quarter-turns and sixteen bounded
translation phases are evaluated in double before final Float32 storage. The
candidate must fit the already reserved integer texel rectangle and satisfy the
unchanged anisotropy gate. Ordinary valid charts, inherited UVs, source positions,
face count, nominal density, atlas reservations and publication audits remain.
Cancellation is supported. If no representable candidate passes, retain the
failed UV for the existing publication refusal; never delete a thin source face.

Wooden_Box_Long now passes both current overlap policies at 32 texels/unit:
512-square seed/final atlas, 95.320% finest inherited area, worst anisotropy 1.741,
no invalid/degenerate UVs or unexpected overlaps. Overlap mode classifies three
intentional LOD1 pairs. Manual 256 mode also passes with vacancy packing, finest
inherited area 95.369% / 95.366%; the legacy append-only control remains refused.
A nanometre Backsplash local fixture also becomes valid and now tests independent
quality, preserved source bytes and exact output geometry instead of demanding
its former numerical refusal. This is not acceptance of the complete Kitchen
model: its seed still fails. The eight Kamaz frame/policy trials remain refused.

Packing remains unresolved on this asset: only 7.34–8.37% of the density-driven
512 square is occupied by UV triangle area on each LOD. The repair addresses
metric representability, not seed-chart compactness. Forward's 100% coverage in
the supplied log only counted matched vertices despite degenerate target UVs;
its diagnostics now explicitly say vertex coverage.

The private standalone test is enabled by `MESHLAB_REVERSE_WOODEN_BOX`; outputs
use `MESHLAB_REVERSE_OUTPUT`. Public controls cover cyclic orders, the reserved
footprint, idempotence, ordinary/inherited coordinate preservation, cancellation,
and an unrepresentable placement that stays refused.

Final isolated Unity 6000.2.6f2 selection: **166 passed, zero failed, one optional
legacy-capture skip**. All 32 previous FBX policy/algorithm trials retain identical
acceptance, atlas size, inherited area, complete quality arrays and density extrema;
all eight Kamaz refusals retain their causes. The final ten focused precision cases
also pass. Both FBX define reference builds, identifiers and dependencies pass.
Inputs were copied to the isolated project; FBX SHA-256 remains
`6FA71BC2A815BED6A23AB42AB4B2CC84BA55F73CC18A3F0D9F978E31CC9AE09F`.

### Correspondence graph, donor seam refinement and vacancy packing — 2026-10-10

Continuation of PR225 from `0a544f5`, requested by the user. Reverse remains a
standalone coarse-to-fine alternative; the Full Pipeline still runs forward.
No native solver or imported FBX is changed.

- Geometry edge adjacency records continuous UV, chart/UV seams, layer boundaries,
  open rims and nonmanifold incidence. Connected groups are distinct from root
  donor chart IDs. Source-face maps and barycentric partitions survive subdivision.
- Failed target faces are cut by locally overlapping donor seams/rims in the
  target plane. Subdivision points propagate to incident target faces. Original
  corners keep their bytes; new samples interpolate vertex streams, skin weights
  and blend-shape deltas, preserving submesh slots and packed UV dimensions/formats.
  Position samples use Float32. Optional cuts below representable precision are
  refused locally; thin nonzero source triangles are never removed to pass a gate.
- An initial Cafe/Park trial increased the inherited face count but lost inherited
  *area* on the following LOD. That is a real regression. The final trial compares
  complete regions in original-face barycentric space across the whole chain,
  protects responsible intermediate donor faces, retries local exclusions, and
  retains the continuous baseline if inheritance, overlaps, distortion, density
  or atlas size regresses. Existing accepted claims precede new refinement claims.
- New connected islands use a row-interval occupancy raster across every earlier
  LOD and accepted current faces. Search holes and other vacant texels before
  increasing the square; all chart moves are translations with pixel padding.
  Inherited pixels remain fixed. Grouping or an atlas-size reduction does not
  by itself prove improved inheritance; independent audits report area fractions.

Frozen asset-frame chains, legacy algorithm versus guarded refinement plus
vacancy packing; **both overlap policies**:

| Model | Atlas before → after | Finest inherited area (exclusive / overlap) |
|---|---|---|
| Modern_DressingTable_A | 512 → 512 | 96.338% / 96.338%, preserved by guard |
| speaker-retro | 512 → 256 | 98.514% / 99.126%, preserved by guard |
| Park_Bench_A | 1024 → 512 | 83.337 → 83.364% / 83.265 → 83.324% |
| Shelf_C | 512 → 512 | 99.132% / 99.138%, preserved by guard |
| Tire_C | 1024 → 512 | 72.890% / 72.890%, preserved by guard |
| Bench_Metal_A | 1024 → 512 | 98.062 → 98.107%, both policies |
| TrainCarriage | 1024 → 512 | 94.256 → 94.291% / 94.110 → 94.235% |
| Modern_Kitchen_A | refused in both versions | prepared Backsplash seed loses its UV metric at float precision |

Cafe_Table uses the previously captured exact scene frame. Atlas 256 → 128;
finest UV area fraction 5.76 → 23.02% in both policies at unchanged pixel density.
LOD1 exclusive inherited area 92.900 → 92.930%; LOD0 stays 100%. The overlap
refinement trial retains its uncut baseline after a distortion regression;
vacancy packing still halves that atlas. Geometry/snapshot and final overlap,
degenerate, bounds and stretch audits pass. Fixed density, padding and fine-only
detail reservations do not imply 100% occupied UV area on every coarse LOD.

Kamaz: all eight frame/policy captures remain refused, with exact causes recorded:
one shared-frame collapse and microscopic new-face UV placement collapse in the
remaining frames. These are remaining precision limits, not successful transfers.
Older merged captures with no unique source transform are unsuitable as a live
acceptance baseline; the full imported chains above provide explicit frames.

Isolated Unity 6000.2.6f2 run: 157 tests passed, zero failed, one unrelated optional
legacy-capture test skipped. After Sonar fixes, the focused reverse/junction run
passes 98 tests with zero failures and the same optional skip; all 32 asset
trials retain identical acceptance, atlas size and inherited-area measurements.
Both reference-assembly compile variants and the
identifier/dependency gates pass. Private chains are enabled with
`MESHLAB_REVERSE_ASSET_PATHS` (semicolon-separated imported FBX paths);
`MESHLAB_REVERSE_OUTPUT` retains the old/new per-policy audits and refusal matrix.
`MESHLAB_JUNCTION_FIXTURES`/`MESHLAB_JUNCTION_OUTPUT` retain the Cafe UV/index layouts.

### Narrow UV junction cuts — 2026-10-10

#### Transfer regression and complete-chain packing — 2026-10-11

Continuation on PR225 after the supplied Cafe_Table_A_01 failure at `455a803d`.
Reverse publication assigned the coarsest LOD to the ordinary workflow's source
selector. A subsequent Full Pipeline therefore ran the forward shell matcher
coarse-to-fine. Frozen LOD2-to-fine controls reproduce 24 collapsed faces and
208/213 overlap pairs. Reverse now keeps the forward source selection; display
and export resolve reverse meshes through their provenance. Transfer-only cannot
silently use the original UV2 when that forward source owns only a reverse
transferred result. Full Pipeline rebuilds its original forward inputs. The
complete forward → reverse → forward fixture checks successful completion and
byte-identical fresh forward results with junction cuts on and off.

The previous seed trial rejected any atlas growth and required the new seed
topology to retain every correspondence from the uncut seed. Consequently, tests
could pass by publishing the uncut layout even with cuts enabled. Seed topology
is now selected before projection, and newly unmatched pieces enter the existing
new-chart path. The requested compact/cut seed must pass metric and independent
atlas audits; failures retain an audited fallback with a reason. Within a built
chain, donor refinement still checks each previously inherited region, intentional
overlap and per-face metric. Canvas growth alone is allowed; missing coverage is
still refused. Forward `GroupedShellTransfer`, symmetry splitting and native
`XatlasRepack` are unchanged.

The completed chain has one final rectangle pack by shared chart identity.
Intentional overlay families move together. Every ancestor and descendant gets
the same rigid transform; geometry and UV0 stay unchanged. Quarter turns, three
deterministic rectangle orders and a common-scale search operate on the entire
chain, with fixed pixel padding. `Fill final atlas uniformly` optionally raises
the common density above the requested minimum; the summary/provenance records
the actual density. Disabling it keeps density fixed. A Float32 metric failure
retains the validated coordinates and reports why final packing was skipped.

PR review also exposed a global positional weld in seed preparation. Its key is
now scoped to the input node, matching the already scoped new-chart path. A
coincident two-renderer/shared-Mesh fixture requires separate padded seed islands
and byte-identical source data. Benchmark text now labels schema-2 source quality
with its captured world transform, with the legacy local-space fallback stated.

Overlap validation also used a boolean flag and overwrote a single parent when
one detail intersected several lower faces. The same-level graph now retains
every audited contact to the same donor chart, rebuilding links after seam
refinement. The legacy representative pointer names the highest parent layer;
the serialized overlap list contains all direct edges. Final packing consumes
that graph, and the independent final audit requires the exact recorded pair,
matching donor chart and strictly ordered layers. Stacked details and missing
edge/wrong-chart controls cover this distinction.

Cafe_Table_A_01 at the supplied scene frame, density 10, padding 2: the seed
actually splits 32 → 48 charts. With filling enabled the final 128² chain covers
about 29% of the fine atlas in exclusive mode and 31% with projected overlap,
instead of the retained layout's approximately 9%. Density becomes approximately
36/37 texels per world unit. All three LODs have zero unexpected overlaps,
collapsed UV faces and out-of-bounds vertices. Density 32 and both overlap policies
also pass. Assertions require actual extra seed charts, successful final packing,
atlas extent usage and independent final audits, rather than accepting an uncut
fallback as a cutting success. Synthetic controls preserve exact inherited and
intentional-overlay correspondence with filling on/off. A separate frozen
vacancy control uses one unchanged seed for both projection policies.

The nine-model corpus completes all 18 overlap-policy trials: 16 independently
audited successes and the same two Modern_Kitchen_A seed Float32 refusals. Inputs
remain byte-identical. This is acceptance/UV-safety evidence, not a claim that
every inheritance fraction or atlas dimension is unchanged: changing unpublished
seed cuts can turn previously projected pieces into independently packed charts.
The ordinary solver's older distortion/degenerate-geometry issues are not solved
by fixing its source selection. Private reports and layout PNGs remain outside
the package under `_results~/transfer-regression-20261011/`.

#### Initial trial — 2026-10-10

Continuation of PR225 at the user's request, baseline `16462a0`. The legacy
solvers are unchanged. An opt-in preparation pass cuts existing interior edges
from reflex UV border corners across short junctions. Equal-length proposals
prefer two reflex corners, preventing a T/H junction from acquiring an extra
diagonal cut. Accept only partitions whose summed oriented bounding boxes use
less than 85% of the original box. Convex charts, ambiguous winding and
nonmanifold borders retain their existing topology; bounded optional searches
never refuse the input mesh. Work copies duplicate seam vertices and preserve
the source positions, material triangles and raw non-UV2 corner streams.

- T/H/U/L and rectangular-frame fixtures yield 2/3/3/2/4 strips; straight strips,
  squares and rectangles remain intact. Rotation, scale, reflection, cancellation,
  corner attributes and actual xatlas packing are checked independently.
- Frozen WindowsNA_R_1.5: 20 cut edges, 52 → 66 packed charts, native oversampled
  square side 881 → 815; zero overlap/degenerate faces before and after.
  Glass remains unchanged. The original imported mesh is byte-identical.
- Cafe_Table authored UV0 is already fragmented and remains unchanged by Repack.
  The geometry-derived reverse seed contains the junction pattern. An initial
  asset-frame trial lost seven inherited faces after cutting this seed. This is
  an actual regression from incompatible donor seams, not a packing success.
- Reverse now builds both variants on detached inputs when the option is enabled.
  Compare inheritance per face, intentional-overlap retention, per-face
  anisotropy, density and atlas side. Reject a worsening candidate and publish
  only the baseline, with a visible reason. It can cost two complete builds.
- Replayed Cafe_Table scene transform `(33.65, .002, 51.18)`, Y=89.99995 degrees,
  scale=.84974 reproduces the submitted exclusive-policy report exactly:
  256², 438 inherited, 72 new, 44 ambiguous. Seed junction cuts are refused at
  LOD1 face 83; the published result retains these baseline measurements.
  Projected-overlap policy also retains its baseline: 462 inherited, 48 new,
  20 ambiguous. Independent final audits certify both policies.
- Unity 6000.2.6f2 isolated EditMode selection: 144 passed, zero failed,
  two unrelated private Reverse fixture checks skipped. Includes both junction
  policies, input precision, real xatlas packing, Reverse and FBX export guards.
  Reference compilation passes both FBX define variants; identifier/dependency
  checks pass.
- Repack/private captures exclude collision meshes. No seam is synthesized
  through a face interior. New-block packing still does not search vacant
  inherited atlas space. Detailed-triangle clipping at donor seams remains the
  prerequisite for applying the complete pattern to the reverse Cafe_Table.

Private fixtures: set `MESHLAB_JUNCTION_FIXTURES=Assets/JunctionFixtures`, containing
the original Cafe_Table_A_01 and WindowsNA_R_1.5 FBX/meta pairs, and set
`MESHLAB_JUNCTION_OUTPUT` to an ignored report directory. Run `UvJunctionCutsTests`
in an isolated Editor; Repack reports include both UV/index arrays for visual
comparison and Reverse audits cover exclusive and projected-overlap policies.

### Initial prototype — 2026-10-09

Continuation of PR225 at user request, baseline `67ff4b1`. Isolated new mode;
`GroupedShellTransfer`, `XatlasRepack` and `SymmetrySplitShells` solvers are unchanged.
See [REVERSE_UV.md](Transfer/REVERSE_UV.md).

- Coarsest geometric seed, projection onto the preceding LOD, frozen pixel
  placements, append-only new regions and common final normalization.
- Optional inherited overlaps retain ordered face relationships for future baking;
  no bake-order integration in this experiment. Complete footprint/overlap and
  distortion checks reject ambiguous or unrepresentable results.
- Local intrinsic rescue preserves triangle proportions when connected unwrap
  fails, at the cost of more islands. Sidecars preserve result UV2 and ancestry.
- Unity 6000.2.6f2 DX11: **215/215 EditMode checks passed**, including preview,
  export and capture regressions. Compile check passes both FBX define variants.
- Frozen saved variants from the Modern and Park_Bench captures: **86/112 trials
  accepted**, **26 refused** (10 degenerate input/seed geometry, 8 seed distortion,
  8 collapsed local rescue faces after placement). These are repeated saved
  variants, not 112 distinct models; failures are not certified as successful.
  Audits report no unexpected positive-area overlap in accepted outputs.
- Current limits: incompatible donor seam crossings create new UV instead of
  clipped inherited pieces; intrinsic rescue fragments islands; no global compact
  packing, guaranteed uniform per-face density or production overlap bake queue.

### Reverse rebuild: repair whole shells before correspondence — 2026-10-12

Continuation of the PR225 experiment above, replacing the rejected per-face input
repair and packing trials. The previous implementation is preserved losslessly in
`_results~/reverse-rebuild-20261012/rejected-implementation.zip` together with the
working diff, HEAD and file hashes. Unrelated main, remesh and viewer changes are
retained.

The old input repair parameterized rejected faces independently. A folded quad
became two independently packed triangles, and physically subtexel source faces
could not survive Float32 placement under the same numerical distortion check as
visible faces. Repair now operates on the entire original connected UV component:
shared-corner intrinsic repair, a checked whole flat-patch projection, connected
ARAP relaxation, then native xatlas parameterization of only that failed component.
There is no isolated-triangle fallback. Native repair may introduce required seams
on an already invalid non-planar component; healthy prepared components retain
one similarity transform and their UV adjacency.

Repairs with a unique healthy anchor stay in the ordinary common UV frame. Other
repairs get independent local coordinate domains and immediately become valid
projection donors. Descendants adopt the donor domain only when the complete shell
fits and passes coverage, metric and same-LOD overlap arbitration. Numerically equal
coordinates in unrelated local domains are not a correspondence. Each domain is
audited before packing; every published LOD is additionally audited together in the
final common Float32 atlas. This prevents a repaired coarsest LOD from remaining an
invalid donor until the final packing step.

Whole-shell inheritance runs in BOTH overlap modes. Previously the overlap switch
also disabled ordinary whole-shell movement onto a donor. The switch now governs
only same-LOD projected detail overlap, requiring the actual ordered underlay
relationship. Failed movement restores the complete original shell. The default
prepared path neither refines geometric triangles nor unwraps an unmatched face
subset; exact zero-area cleanup remains restricted to detached working copies.

Final packing starts from an empty canvas and compares complete classic native and
managed placements of all linked shell families. Families share one rigid motion
and common density across LODs, including intentional overlays. Packing-mask union,
triangulation and short connectors are private proxy geometry only. A proxy whose
Float32 connectors collapse uses a conservative envelope for that family rather
than an unbounded connector width; the latter caused a reproducible native crash
on Kamaz in a rejected trial. No native plugin binary or source is changed here.

Genuinely resolution-limited faces may spend at most 0.01 bake texel on a shared UV
vertex to avoid Float32 collapse. Incident faces and linked LOD corners move
together. Visible distorted faces cannot use this exception, and the bound cannot
be exceeded even at an unrepresentable large atlas offset. Counts are exposed in
`resolutionLimitedFaces`; raw worst-stretch diagnostics remain visible.

Validation of the rebuild uses Unity 6000.2.6f2 in the isolated frozen-fixture
project. 447 EditMode tests passed, zero failures; 34 optional fixture cases
skipped. Both compile-check FBX define variants passed. The new cases exercise
folded shared quads, a wholly zero-UV repaired seed used as the actual next-LOD
donor, whole-shell inheritance in both overlap policies, shared-corner precision,
and ignored microscopic native proxy connectors. Paired model results and actual
UV comparisons are retained under `_results~/reverse-rebuild-20261012/models-4/`.

Review follow-up: snapshot payloads now preflight aggregate channels and all
submesh indices before allocating one bounded buffer; Unicode names retain the
version-1 binary format. Tests cover both oversized aggregates and round trips.
CI findings in the rebuild were fixed without changing packing tolerances or
ordering. The repeated 447-case suite and both FBX compile variants passed.

Three further confirmed review findings are covered by regressions: authored
shell overlap is measured after uniform normalization (including 1e-9 and 1e9
scales), interpolated new-corner normals and tangents form an orthonormal frame
while original bytes/handedness survive, and hole inspection reads an owned
Editor snapshot for Read/Write-disabled meshes and disposes it before background
work. No importer or original mesh is modified by these inspections.

All six full model runs completed, and all sixteen reverse LOD audits contain zero
invalid/collapsed faces and unexpected overlaps. All thirty ordinary Forward layout
JSON files are byte-identical to the previous published control. Source snapshots,
face partitions and geometric triangle coordinates are unchanged (apart from the
previously authorized exact-zero-area cleanup on working copies). `splitSourceFaces`
is zero in every reverse chain. A separate NumPy audit checked adjacency and one
similarity for every healthy original shell: 319 Cafe, 1244 Kitchen and 4989 Kamaz
shells per mode, with maximum normalized-coordinate residual 1.59e-7.

LOD0 occupied-bbox fill (ordinary / reverse exclusive / reverse overlap):

| Fixture | Ordinary | Exclusive | Overlap |
| --- | ---: | ---: | ---: |
| Cafe_Table_A_01 | 40.2% | 80.4% | 80.4% |
| Modern_Kitchen_A | 39.4% | 62.5% | 62.4% |
| Kamaz Typhoon | 57.5% | 74.8% | 74.9% |

P95 stretch remains 1.210 / 1.101 / 1.064 on those LOD0 results. Whole-component
repair touches 16 / 760 / 1276 faces respectively; these counts include healthy
incident faces kept connected to a repaired vertex, not only the initial defect
faces. Genuinely resolution-limited faces: 0 / 53 / 10 per chain. Overlap mode keeps
731 audited Kitchen LOD0 underlay contacts and 417 Kamaz LOD0 + 174 LOD1 contacts;
exclusive mode keeps none.

Limits are not hidden by passing defect tests. Cross-LOD UV alignment is still
73.3-73.5% on Kitchen LOD1, 87.7-88.4% on Kamaz LOD1 and approximately 83.3% on
Kamaz LOD2. Cafe LOD1 improves from 65.5% in the old exclusive path to 99.2%; its
coarsest LOD stays at 45.8%. Packing is not optimal: the rejected per-face repair
trial reached 78.4% Kamaz overlap fill by fragmenting defective shells; this intact
rebuild reaches 74.9%. Invalid non-planar input components may acquire native
parameterization seams, while healthy components remain unchanged. The raw worst
stretch of the 0.01-texel precision faces can still depress the unified quality
score, despite negligible world area; the raw diagnostics were not suppressed.

### Reverse regrouping of ordinary Transfer charts — 2026-10-12

Continuation of PR225, requested after the fragmented reverse results. The default
Reverse action now prepares the same ordinary Analyze/Weld/Symmetry/Repack/Transfer
chain on detached working entries. Repack performs the configured T/H/L/O and other
junction cuts once. Imported precision preparation precedes the detached copies;
the source FBX geometry is not overwritten. The original forward source selection
is retained. Disabling preparation consumes an already completed shared forward
atlas, and refuses independent per-mesh atlases or previous reverse provenance.

The source of the fragmentation was per-face acceptance followed by unwrapping and
cutting the rejected subset. The new path retains the prepared island even when
only some of its faces obtain correspondence. Existing matching UV coordinates are
kept; projected detail may move only as a complete fitted island, and every face
must pass coverage, metric and ordered-contact checks. A failed proposal restores
the complete island. Final packing unions each prepared island with its validated
LOD ancestry and overlays, then repacks all families on an empty canvas. No donor
seam refinement or unmatched-face junction cutting runs in this path.

Actual input defects are a separate exception: collapsed/stretched faces and
measured UV contacts in the ordinary result are repaired before grouping. These
repairs are explicitly logged and retain source-face identity; they are not
triggered by ambiguous projection. This does not claim that every authored island
can be kept intact when its input UVs already overlap or collapse. Strict overlap
and absolute distortion audits remain in place. Unity Unwrapping is not used.

The paired benchmark additionally checks that detached preparation is byte-identical
to the ordinary pipeline, including vertex streams and topology, and retains the
actual forward atlas dimensions instead of assuming 256 pixels. It now fails if
any requested reverse mode fails, while still saving the comparison JSON.

Validation for this continuation (Unity 6000.2.6f2, private frozen fixtures):

- 363 individual EditMode tests passed across the regression suite and the focused
  preview rerun; 34 optional fixture cases skipped. Both compile-check FBX define
  variants pass; metadata and whitespace checks pass.
- Cafe_Table_A_01, Modern_Kitchen_A and kamaz_Off completed both overlap policies
  from ordinary prepared inputs, at a requested minimum of 32 tex/m and 2 px padding.
  All 16 reverse LOD quality reports have zero collapsed faces, invalid faces and
  unexpected overlaps. `splitSourceFaces` is zero in all six chains.
- Similarity fitting against ordinary output checked 319 Cafe, 1238 Kitchen and
  4989 Kamaz healthy islands in each policy. Maximum UV residual was 1.51e-7;
  islands containing input repairs were explicitly excluded from this assertion.
- Input repairs across the chain: Cafe 14 faces, Kitchen 515, Kamaz 873. This remains
  a separate limitation of the ordinary input rather than a projection-fragment
  repair policy. Original FBX snapshots remained unchanged.
- LOD0 bbox fill, ordinary / exclusive / overlap: Cafe 40.2 / 53.8 / 64.9 percent;
  Kitchen 39.4 / 41.0 / 42.4; Kamaz 57.5 / 56.0 / 54.7. Packing quality on Kamaz
  remains below ordinary Forward and is not claimed solved by this change.
- Intermediate coordinates are scaled together by an exact binary factor before
  correspondence so forward oversampling does not tighten the bake-space tolerance.
  The oversampling regression checks identical final layout at 128 and 1024 input
  dimensions with uniform final filling disabled.

Artifacts: `_results~/reverse-chart-groups-20261012/density-models/` contains all-LOD
and LOD0 UV comparisons, paired JSON audits and `island-preservation.json`.

#### Preserve the shared Forward footprint during final packing — 2026-10-12

The previous graph retained only explicit per-face reverse acceptance. Ordinary
Transfer had already aligned additional islands across LODs, but ambiguous reverse
proposals dropped those links. Final packing then allocated separate space to the
same prepared UV footprint. This was a correspondence loss, not a missing call to
repack. A rectangle-only experiment confirmed that replacing the rectangle search
could not recover that duplicated reservation and was discarded.

For `regroupPreparedAtlas`, final packing now joins positive-area UV intersections
across different LODs of the same `ExtractGroupKey` before building rigid families.
The precondition is the existing shared ordinary Transfer atlas; this rule does
not apply to arbitrary independently unwrapped LODs. Same-LOD overlaps are never
whitelisted by this relation, and projection/overlay provenance is not fabricated.
The prepared island and every explicit ancestry/overlay link remain indivisible.

Large family sets additionally search a 1024-cell occupancy grid at several common
scales. The grid reserves conservative padded footprints; emitted corners are
rebuilt from the original coordinates in double precision and pass the existing
metric/contact audit. The search is not a quantization of UVs. Native precision
rescue now isolates only families that actually fail a placement, instead of all
families below a blanket minimum-altitude threshold. All complete candidate layouts
compete on occupied bbox area divided by their common scale squared.

Regression coverage includes ambiguous reverse proposals with valid shared Forward
footprints in both overlap policies, mesh-group isolation, intact prepared islands,
precision exceptions and existing padding/contact/cancellation checks. Private
fixtures are run through the real ordinary preparation plus reverse workflow; a
post-packing replay alone cannot restore relationships already lost by an old run.

Validation (Unity 6000.2.6f2, frozen private models, 32 tex/m, 2 px padding):

- 368 EditMode tests passed, zero failures; 34 optional fixture cases skipped.
- All six complete reverse runs and all 16 LOD quality audits completed with zero
  invalid/collapsed faces or unexpected overlap. Input FBX snapshots are unchanged;
  every ordinary Forward layout is identical to the previous benchmark output.
- LOD0 bbox fill, previous exclusive / new exclusive / previous overlap / new
  overlap: Cafe 53.8 / 81.3 / 64.9 / 81.0 percent; Kitchen 41.0 / 61.9 / 42.4 / 62.9;
  Kamaz 56.0 / 72.0 / 54.7 / 78.4.
- 6546 healthy prepared islands were checked independently in each overlap policy.
  Maximum similarity residual is 1.60e-7 normalized UV; no new triangle splits.
  Input repairs (Cafe 14, Kitchen 515, Kamaz 873 faces) remain unchanged and are
  excluded from the healthy-island assertion. They are not disguised as packing.
- Final families exclusive / overlap: Cafe 122 / 122, Kitchen 1243 / 989, Kamaz
  3025 / 2884. P95 stretch remains 1.210 / 1.100 / 1.064 respectively.
- Artifacts: `_results~/reverse-shared-footprints-20261012/models/` contains paired
  audits, all-LOD plots and before/after UV comparisons. Kitchen still has packing
  headroom; the result does not claim an optimal layout.

### Reverse precision and frozen regression gate — 2026-10-09

Continuation of the same experiment at baseline `a72e06f`; legacy solvers remain
unchanged. Double intermediates now begin before geometry/UV edge subtraction,
dot/cross products and intrinsic rescue coordinates. Kitchen Countertop face 38
previously reported different distortion for cyclic vertex order, despite the same
geometry and UV. Six corner-order fixtures and four scale fixtures verify the
metric; the quality threshold remains unchanged.

The final independent audit now refuses excessive stretch after normalization,
even if its positive-area overlap scan is clean. A negative control changes only
final UV2 to verify this gate. The frozen test checks every accepted audit and,
when `MESHLAB_REVERSE_BASELINES` is supplied, requires every previously accepted
pair/policy to stay accepted. Benchmark failures record their processing stage;
degenerate input errors name the face and, for projection inputs, the LOD/key.

- **228/228** local Unity 6000.2.6f2 DX11 EditMode checks pass.
- Same frozen corpus: **86/112 accepted, 26 refused**, no lost accepted variants,
  and no unexpected overlap or incomplete scans in accepted outputs.
- The remaining repeated Kitchen failures are not cured by metric precision:
  Backsplash fine face 22 has altitude **1.2317e-8 m** over a **0.68664 m** edge;
  its local UV collapses after atlas placement. Countertop coarse face 38 has an
  **8.8298e-6 m** altitude, and prepared seed placement still yields distortion
  **32.973**. Exact captured coordinates are regression fixtures. These are 16
  trial refusals across repeated captures/policies; ten further trials contain
  genuinely degenerate geometry (seed faces 8618/96 or detailed face 10925).
- Geometry is not silently removed and the stretch threshold is not relaxed.
  Connected unwrap/placement of very thin faces remains an open limitation.
- A shortest-edge intrinsic basis was tested and rejected: it changed Backsplash
  face 22 from a collapsed line to distortion **13.441**, still above the limit;
  the isolated placement negative control reached **95.587**. It did not recover
  any corpus trial, so that packing change is not included.

### Reverse shared projection frame — 2026-10-09

Continuation of the same PR225 prototype at baseline `33150eb`. Seed preparation
and every projected LOD share a translated world frame. Double matrix products
and translation subtraction happen before float BVH coordinates are stored;
source-local geometry is checked first. The frozen Kamaz triangle fixtures cover
world-position collapse and a genuinely collinear source face. The latter remains
a refusal; no triangles are dropped, thresholds relaxed or legacy solvers changed.
Translation controls compare complete UV output and inherited face counts in both
overlap policies. The previously accepted frozen variants remain **86/112** with
no lost success; all remaining 26 refusals are retained and stage-classified.
The combined local Unity 6000.2.6f2 battery passes **309 checks**, with **7 private
fixture checks skipped** and no failures. It includes the frozen reverse corpus,
Kamaz exact-triangle controls, preview/export/capture and planar/local/bridge
closure regressions. Reference compilation passes both FBX define variants.

> **Обновлять этот документ при каждом эксперименте с transfer pipeline.**
> Последнее обновление: v1.1.34 (2026-10-09)

## Source UV packing: relative face degeneracy — 2026-10-09

- Продолжение PR #225, baseline `24266da`. Изолированный Unity 6000.2.6f2 / DX11 проект, оригинальные FBX и meta; изменения геометрии и UV0 запрещены. Проверяется подготовка source до transfer, включая reverse LOD1→0.
- Stage probe TrainСarriage_Base_LOD0 и Modern_DressingTable_A_Frame_LOD0: после ARAP и density normalization у Frame 0 вырожденных UV-граней, но xatlas оставляет 50/51 orphan vertices (weld off/on). После orphan repair появляются 11/10 вырожденных граней. Train имеет 8 исходных вырожденных 3D-граней; дополнительно xatlas игнорирует 248/280 корректных маленьких UV-граней.
- Причина: `AddUvMesh` сравнивает float UV area с абсолютным `FLT_EPSILON`. Порог зависит от единиц UV, поэтому normalization уменьшает корректные triangles ниже cutoff. Это source packing defect, а не ошибка BVH traversal или source assignment.
- Отклонён общий ×16/×32 scale входа: он убирает orphan collapse, но меняет автоматический расчёт texels-per-unit (`max(1, meshArea / .75)`) и round-up размеров chart. На 174 prepared rows (87 inputs × grouped/grouped-no-hints) 32 строки ухудшили хотя бы одну quality metric, в том числе Kitchen. В production масштабирование не переносится.
- Native bridge компилирует pinned xatlas implementation в своей translation unit, затем после успешного `AddUvMesh` пересчитывает `faceIgnore` до chart construction: finite float coordinates, double determinant, relative cutoff `4 * DBL_EPSILON * max(edgeLengthSquared)`. Unmodified vendor snapshot и C ABI сохранены. Координаты, packing options и texels-per-unit не масштабируются. Коллинеарные и non-finite faces остаются ignored.
- Добавлены native CTest fixtures для маленьких, mirrored, translated, collinear и non-finite UV, плюс EditMode проверки automatic/explicit density и mixed-scale shared atlas. Native binaries обновляет только build-native CI.
- CI rebuild `37910357333`: Windows/Linux/macOS (universal), native uv-input и remesh CTests проходят на всех трёх платформах. В изолированном Unity: **154 passed, 0 failed, 3 ignored** (отсутствующий Cabinet corpus); все три новые native-backed EditMode проверки проходят. Обе FBX reference-сборки, dependency/identifier и meta gates проходят.
- Native stage probe: Train source weld off **43 degenerates / 17822 overlaps → 8 / 0**, weld on **42 / 13346 → 8 / 4**. Остаточные 8 faces вырождены в импортированной 3D-геометрии. Frame weld off **11 / 295 → 0 / 10**, weld on **11 / 194 → 0 / 7**; остаточные folds уже есть после ARAP. Площадь/форма source chart больше не портятся из-за orphan recovery.
- Final prepared corpus **174 rows, 2 repeats**, complete, errors=0, deterministic, inputs unchanged. Geometry, indices, normals, tangents и UV0 не изменены. **32 rows изменены**, остальные 142 byte-identical. Frame target weld off pairs **111→0**, worst stretch **4156.58→8.85**; weld on degenerates **3→1**, pairs **12→0**, worst **3790326.83→54.04**. Shelf/Tire/Park/Bench результаты сохранены.
- Это **не regression-free end-to-end transfer**: строгая проверка семи source/target quality metrics отмечает **26 rows** с хотя бы одним ухудшением. В Kitchen есть float line→sliver / sliver→line tradeoffs, а Train LOD2 weld off degenerates **179→188**, хотя pairs **5321→435**. Train reverse weld on LOD1→0: pairs **3851→140**, degenerates **175→171**, но mean stretch **16.54→31.59**. Native pack исправлен; target projection/legacy candidate selection ещё требуют отдельного исправления.
- Отклонён дополнительный trial выбора transform по локальной quality: 174 rows, 44 strict metric regressions; Train weld off LOD2 pairs **435→438** относительно native-only и ряд Tire numeric metrics хуже. Локальное улучшение chart не сертифицирует cross-chart footprints. `GroupedShellTransfer` оставлен без изменений; этот trial не входит в production.
- Подробный отчёт и точные labels/stage metrics: [SOURCE_UV_PACKING.md](Transfer/SOURCE_UV_PACKING.md). Native-only binaries опубликованы штатным CI; остаточные ARAP folds, thin/degenerate authored geometry и недостатки обратного трансфера не считаются исправленными.

## Projection candidate quality and source-atlas gate — 2026-10-09

- Продолжение PR #225, baseline `269bba6`. Сначала разделены два механизма
  Bench LOD2: inherited hint выбирает opposed distant surface вне UV0 interior;
  normal-filtered UV0 queries чистого chart выбрасывают близкие triangles и
  складывают целый target chart на удалённую границу. Brute-force double queries
  независимо воспроизводят исходный результат, поэтому BVH traversal не причина.
- Shared `TransferCandidateQuality` измеряет geometry anisotropy (worst и
  area-weighted), collapse/missing UV, internal overlap, bounds, density/CV.
  Recovery UV0 без normal filter и 3D projection допускаются только для clean
  source atlas, unshared/unrestricted chart без UV0 stacking. Они не меняют source
  assignment и не экстраполируют за source triangles. Candidate comparison
  не допускает больше issues/overlap и требует улучшения stretch. Line → floating
  sliver при прежнем числе collapse issues не считается исправлением.
- Hint guard дополнительно отвергает opposed hint только при >2× distance
  до 3D interiors и отсутствии UV0 interior coverage hint. Correct displaced
  UV0 feature и thin-sheet tests сохранены. Classification происходит после
  topology correction и учитывает stretch >4 и internal folds; trace содержит
  before/final quality, source-atlas gate, rescore/dedup stages и ограниченный
  объём raw recovery candidates (4096 vertices/candidate, 65536/case).
- Отклонён вариант с проверкой лишь отдельного source chart: на bad source
  Train LOD2 pairs 4953→4966, DressingTable Frame overlap area +0.51%, несмотря
  на улучшение локальной candidate quality. В окончательном варианте bounded
  scan всего source UV2 обязан завершиться с 0 overlap/degenerate/invalid/OOB.
  Train и DressingTable Frame сохраняют исходные UV2 bytes. Это консервативный
  guard, а не исправление дефектов source.
- Final frozen corpus: 74 captured pairs + 7 analytic controls × 6 methods =
  **486 rows**, two repeats, row errors=0, deterministic, inputs unchanged.
  **58 UV2 results изменены**, все grouped/grouped-no-hints. При сравнении
  degenerate/invalid/OOB, pairs/area и worst/area-weighted anisotropy ни одной
  регрессии (epsilon 1e-12 для area и 1e-6 для numeric stretch). Пять Train
  nearest-method scans остаются incomplete как и в baseline; grouped scans полные.
- **140/140 affected EditMode tests**, zero failures/skips; обе FBX define
  reference-сборки, identifier/dependency guards и meta/GUID checks проходят.
- Full Bench LOD2: **0/13 → 0/0**, mean anisotropy **477.6345→1.9044**,
  worst **6,418,951.6→148.45**. Controlled Bench LOD2: **0/6→0/0**;
  Packed Tire LOD2: **0/14→0/7**. Shelf reverse square worst **14.19→7.36**,
  1:2 **9.11→4.22**, both still 0/0. Bench LOD1 remains 1/8, and target
  distortion is not fully repaired. DressingTable Handle clamp remains.
- [Подробные измерения](Transfer/MODERN_REPRO.md#projection-candidate-quality-and-source-atlas-gate).
  [Присланный joint-layout алгоритм](Transfer/LOD_UV_REVIEW.md) рассмотрен
  отдельно: uniform packing сохраняет aspect distortion, greedy assignment
  проигрывает альтернативе на воспроизводимом fixture, UV0 overlap не доказывает
  cross-LOD correspondence. В production совместная перестройка атласа не перенесена.

## Bench_Metal_A: shared boundaries and inherited chart hints — 2026-10-09

- Продолжение PR #225, baseline `927eff1`. Actual prefab использует FBX GUID
  `7896c81e71a3ef74f804c0e590cb339e`, 1668/1268/272 faces на LOD0/1/2.
  Original FBX/meta скопированы в изолированный Unity 6000.2.6f2 / DX11 проект.
  Controlled preparation: manual 512, square metric, weld on, pre-optimize off,
  symmetry off/legacy/adaptive × ARAP off/on — 12 target cases; source UV2 0/0.
- LOD1: target boundary vertices точно лежат на неправильном coplanar frame,
  но face interiors находятся в его отверстии. Vertex-only average distance
  ≈1e-12 не отличает рамку от заполненной поверхности. Для t47/t150/t161
  UV2 interior coverage неправильного source равен 0%; source bbox скрывает
  проблему. Bounded sampling до 32 face centroids добавлен к каждой candidate
  оценке и dedup retry: score использует max(vertex distance, interior distance).
  Candidate set, normal penalty и merged rescore сохранены.
- Cross-LOD hint path раньше обходил surface matching. Full-pipeline frozen
  LOD2 с hints имел 30 degenerate faces / 111 overlaps; без hints — 0 / 6.
  Geometric-only rejection hints отклонён: Train LOD2 ухудшался 19 → 47
  degenerates. Relative UV0 rejection тоже отклонён (19 → 25). Итоговый guard
  отклоняет hint только при >2× distance до 3D interiors, когда alternative
  покрывает sampled UV0 interiors в пределах squared tolerance 1e-8, а hint
  не покрывает. Это сохраняет UV0 feature для деталей, смещённых decimation.
  Trace сохраняет отдельные optional 3D/UV0 interior distances и причину rejection.
- Controlled Bench LOD1: **8/418 → 2/7**, LOD2: **0/119 → 0/6**, одинаково
  во всех шести settings. Остаточные LOD2 pairs — folds внутри двух charts;
  sampling не является сертификатом полного triangle coverage.
- Frozen Full Pipeline inputs после interior scoring: LOD1 1/8; LOD2 после
  окончательного hint guard **30/111 → 0/13**. Полное отключение hints даёт
  меньше pairs, но отбрасывает полезные feature matches; оно не принято.
- Семь analytic cases: три масштаба общей границы, те же три с неверным hint,
  и сохранение правильного UV0 hint после displacement. Первые три падали
  до correction. **136/136 affected EditMode tests**, zero skips; обе reference
  C# сборки и identifier/dependency guards проходят.
- Corpus tradeoff: Train LOD1 66/11797 → 62/11800; summed pair area растёт
  на ≈0.0115%, source уже имеет 32 degenerates / 13964 pairs. Train grouped
  LOD2 19/4955 → 19/4953. Shelf reverse cases становятся 0/0; Countertop
  degenerates уменьшаются 14→3 без weld и 15→4 с weld. POST-DEDUP warnings
  сохранены; ни Bench, ни Train ещё не имеют полностью чистого target atlas.
  [Измерения и local evidence](Transfer/MODERN_REPRO.md#bench_metal_a-shared-boundaries-and-cross-lod-hints).
- Final frozen corpus: 74 captured pairs + 7 analytic controls × 6 methods =
  **486 rows**, two repeats, row errors=0, deterministic, inputs unchanged.
  Пять Train nearest overlap scans остаются lower bounds; Bench scans полные.
  Final async Full Pipeline с Checker: 9839 updates, missing meshes=0,
  repeat TransferAll capture подтверждает LOD1 1/8 и LOD2 0/13.

## Tire_C: tessellation-dependent normal override — 2026-10-09

- Продолжение PR #225, baseline `ebe5fcd`. Actual Tire_C prefab использует
  Packed FBX GUID `f23fd07c97f149d4bac9b04b087dfd44`; Separate — отдельный
  input. Обе версии имеют LOD0/1/2: 816/560/144 faces. Копии original FBX/meta
  импортированы в изолированный Unity 6000.2.6f2 / DX11 проект.
- В controlled preparation source UV2 чистый у обеих версий. Packed LOD1
  исходно имеет 87 degenerate faces / 8727 positive-area overlap pairs;
  Separate LOD1 — 0 / 0. У обеих версий LOD2 остаются 14 overlap pairs.
  Matrix: manual 512, weld on, pre-optimize off, square metric,
  symmetry off/adaptive, ARAP off/on — 16 target cases.
- Match trace Packed LOD1 выбирает внутреннюю поверхность вместо внешней:
  правильный source находится на squared surface distance ≈5.5e-13,
  но unweighted average normals имеют dot=-1. После decimation средняя normal
  меняет знак из-за количества мелких граней. Weighted cross sums сохраняют
  направление: source Z≈-0.3767, target Z≈-0.3586; unweighted sums дают
  Z≈-13.86 и +16.62. Это не opposite side тонкого листа.
- Полная замена всех средних нормалей отклонена: ухудшает Kitchen/Train
  в 402-row comparison. Итоговый guard сохраняет прежнее scoring/rescore,
  но запрещает opposed-normal override для почти точного sampled surface
  match (squared tolerance = mesh diagonal² × 1e-10), если area-weighted
  направления согласованы (dot≥0.3). Nearly closed chart не получает
  выдуманную area-normal. Проверка обратной стороны thin sheets сохраняется.
- После исправления matching остаются folds от normal-filtered interpolation
  внутри правильного source. Только для защищённого match на равном числе
  face issues выбирается существующий transform, если его bounded overlap
  scan полный и чистый, а interpolation не проходит эту проверку.
  POST-DEDUP warning и проверки настоящего shared-source ambiguity сохраняются.
- Четыре analytic retessellation fixtures (subdivision source/target, 8/40
  segments) сначала выбрали remote wall вместо правильного chart. Итоговый
  subset: **129/129 EditMode tests**, без skips. Обе reference C# сборки,
  identifier/dependency checks проходят. [Корпус и результаты](Transfer/MODERN_REPRO.md#tire_c-tessellation-dependent-normal-override).
- Final frozen corpus: 60 captured pairs + 7 analytic controls × 6 methods =
  **402 rows**, два повторения, deterministic, inputs unchanged, row errors=0.
  Пять Train nearest scans неполные (lower bounds). Все Park/Modern/Shelf outputs
  совпадают с baseline. Train grouped LOD1: 124/11830 → 66/11797; grouped LOD2
  не меняется. No-hints LOD2: 129/4319 → 120/4327 (не чистый output и не
  production hint path). Пять positive analytic grouped controls проходят.
- После финальной проверки dedup propagation повторены **134 grouped/no-hints
  rows** на всех 67 парах: UV2/mapping hashes и все quality counters совпадают
  с 402-row comparison; ошибки=0, deterministic, inputs unchanged.
- Tire Packed LOD1: **87/8727 → 0/0**, weighted anisotropy 23.139 → 1.283,
  во всех четырёх prepared settings; Separate LOD1 не меняется. LOD2 обеих
  версий сохраняет 14 pairs. По два async Full Pipeline с Checker на LOD1/2
  завершились, missing render meshes=0. Specific src3/t3/t4 POST-DEDUP строка
  в controlled/full probes не воспроизвелась; source-claim warnings не удалены.

## Park_Bench_A: internal Mesh LOD indices и отклонённые matching variants — 2026-10-09

- Продолжение PR #225, baseline `2c40343`. Проверены две разные FBX версии:
  actual prefab использует Packed (LOD0/1/2: 3832/1498/230 faces), Separate
  содержит 9110/2306/1498 faces и внутренние Mesh LOD ranges. Их albedo textures
  квадратные: 4096×4096 и 2048×2048. Original FBX/importer meta не менялись.
- Separate падал при native UV packing после создания working copy. Для LOD0
  MeshData descriptor сообщает 36561 indices, но Mesh.GetIndexCount — 27330.
  MeshData.GetIndices заполняет только 27330: sentinel probe подтвердил 9231
  нетронутый элемент в хвосте. У LOD1/2 хвост содержит 2553/1533 элемента.
  Uninitialized tail попадал в SetIndices. ReadIndices теперь выделяет массив
  по active Mesh.GetIndexCount; обычный и raw-UV copy используют один helper.
  Native binaries, импорт и исходные UV не меняются.
- Два UInt16/UInt32 regression fixtures воспроизвели пустую/невалидную topology
  до исправления. Итоговый subset: **125/125 EditMode tests**, без skips,
  Unity 6000.2.6f2 / DX11. Обе reference C# сборки, identifier/dependency checks
  проходят. По два async Full Pipeline для Packed/Separate с Checker на
  LOD1/2 завершились; missing render meshes = 0 во время updates и после
  смены preview mode.
- Controlled preparation: weld on, pre-optimize off, manual 512, square metric,
  symmetry off/adaptive, ARAP off/on. Separate targets чистые в восьми случаях
  (zero degenerate faces / positive-area overlaps). Это не утверждение о
  неизвестных UI auto-tune settings. Packed остаётся дефектным: с ARAP source
  имеет 0 degenerates / overlaps, но grouped LOD1 — 0 / 4, LOD2 — 5 / 52.
- Проверены и отклонены matching variants: nearest-face normal вместо average
  normal для curved fragment, ограничение merged rescore по 3D distance и
  дополнительный UV0 coverage gate. Analytic curved fixture подтверждает
  ошибочный source override, но на реальном Packed эти изменения увеличивают
  summed overlap area с ≈0.00535 до ≈0.0255; rescore variant также увеличивает
  degenerate faces с 5 до 9. Они **не включены** в итоговый patch. Ни один из
  шести benchmark methods не даёт чистый Packed LOD2. Требуется согласованное
  исправление matching и проекции, а не смена метода по одному счётчику.
- Старые CollapseDiag строки `uv2 aspect vs 3D bbox` не доказывают sliver:
  bbox-проверка уже заменена triangle anisotropy в текущей ветке. Реальные
  overlaps/degenerates подтверждены полным независимым scan. [Данные и
  ограничения](Transfer/MODERN_REPRO.md#park_bench_a-internal-mesh-lods-and-packed-quality-limits).
- Итоговый frozen regression corpus: Park 4, Modern 16, Shelf 12, Train 8
  пар × 6 методов = **240 rows**, по два повторения. Все outputs deterministic,
  inputs unchanged; 40 grouped references совпадают. Park hashes/mappings
  совпадают с baseline во всех 24 rows. У пяти Train nearest rows overlap scan
  неполный (lower bounds); ни один Park scan не исчерпал budget.

## TrainCarriage: pack budget и выбор source для instance — 2026-10-09

- Продолжение PR #225, baseline `ca2daf0`. Присланные stack traces относятся
  к `59d634d`, но pack refusal воспроизведён на текущей копии модели: 1428
  source shells, 4096 × oversample 4 → 383B cost, 2048 × 4 → 95B, оба отклонены
  бюджетом 20B. На 2048 × 1 pack проходит примерно за 0.4 s. Native binaries
  и бюджет не менялись. Сварка всех импортированных мешей сохраняет corner
  tangent.w; для корпуса LOD0/1/2 изменённых signs — 0.
- RepackSingle/Multi выбирают максимальный внутренний oversample, помещающийся
  в бюджет; requested resolution и пропорциональный padding сохраняются.
  Если даже factor 1 не помещается (корпус на 4096), возвращается причина
  budget refusal вместо `cancelled`. Full Pipeline проверяет все included
  source outputs: partial/all failed Repack останавливает transfer/auto-tune,
  не пишет успешный capture/benchmark и не сообщает Complete. Успешные source
  outputs остаются доступными. User cancellation сохраняет свой отдельный путь.
- `ElectricWagon_Seat_LOD1.001/.002` не имели одинакового group key со своим
  LOD0, поэтому transfer выбирал первый source renderer (дверь). Group key
  удаляет LOD/collision suffix, сохраняя numeric instance. Настоящие .001 и
  .002 остаются разными группами; имена сцены и FBX не переименовываются.
- 5 pack/pipeline regressions и ещё 5 naming/source-selection cases сначала
  воспроизвели ошибки. Итоговый subset: **273/273 EditMode tests**, без skips,
  Unity 6000.2.6f2 / DX11. Проверены native single/shared packs, input UV0/UV2,
  positive-area overlaps и session release, максимальный int oversample,
  partial/all failed pipeline и фактический source atlas. Обе reference C#
  сборки и identifier check проходят.
- Два полных async запуска с Checker на LOD1/2, manual 2048, per-mesh packing:
  missing meshes = 0. Pipeline rejected shells 85 → 2 после исправления names.
  Узкая pipeline сводка overlaps=5 **не является полным UV scan**.
  Capture подтверждает чистые три Seat LOD1; у LOD2 Seat остаются по 2 degenerate
  faces и 20–22 overlap pairs. Сам source UV2 корпуса уже содержит 32 degenerate
  faces / 13964 overlap pairs. Grouped targets LOD1: 124 / 11830, LOD2: 19 / 4955.
  Это не исправлено сменой transfer method или уменьшением oversample.
- Frozen Capture: 8 пар корпуса/сидений × 6 методов = **48 rows**, по 2
  повторения; deterministic, inputs unchanged, grouped reference matches.
  Ни один метод не даёт чистый корпус. У 5 nearest-method rows overlap scan
  неполный, их counts — lower bounds. [Корпус и данные](Transfer/MODERN_REPRO.md#traincarriage-pack-budget-and-instance-source-selection).

## Shelf_C: shared-source overlap и collapse diagnostics — 2026-10-09

- Продолжение PR #225, baseline `f3cbb88`. Исходный `Shelf_C.fbx` и importer meta
  проверены в проекте на E: и скопированы в изолированный Unity 6000.2.6f2 / DX11
  проект. Сварка сохраняет `tangent.w` каждого угла: LOD0 587 → 551 vertices,
  LOD1 449 → 425, изменённых handedness — 0. Присланные TBN warnings на текущем
  импорте не воспроизвелись; новое изменение weld не требуется.
- Два shared-source gate считали пересечение UV0 AABB доказательством overlap.
  Теперь нужны пересечения треугольников положительной площади. Общая граница
  и пустые области bbox не вызывают eviction. Лимит 200000 сравнений на пару
  сохраняет консервативный conflict, но лог сообщает incomplete вместо
  подтверждённого duplicate. На Shelf ложный shared-source conflict исчезает;
  подтверждённый UV0 ambiguity остаётся видимым.
- CollapseDiag сравнивал UV AABB с world AABB: повёрнутая тонкая деталь могла
  выглядеть квадратной в 3D bbox. У target shell #50 реальная anisotropy ≈1.37,
  хотя прежний лог сообщал 12.7:1 vs 1.4:1. Проверка теперь использует метрику
  каждого треугольника и порог anisotropy 5; bbox только описывает дефект.
  UV2 эта диагностика не меняет. Реальные collapsed/stretched charts остаются
  предупреждениями, включая 5.2:1 в отдельном full-pipeline probe.
- 12 подготовленных случаев (forward/reverse, square/1:2 metric,
  off/legacy/adaptive symmetry), 6 методов, 2 повторения: **72 frozen rows**.
  Все UV2 hashes и quality counters совпадают с baseline; outputs deterministic,
  inputs unchanged. Это исправление классификации, не улучшение UV2 Shelf в
  этом corpus. В reverse остаются 22 overlap pairs для square metric и 8 для 1:2.
- **101/101** связанных EditMode tests; обе reference C# сборки и identifier
  check проходят. Два async Full Pipeline с Checker завершились без missing
  render meshes и TBN warnings. Материалы исходной сцены не скопированы;
  реальные failing settings требуют Capture. [Данные и ограничения](Transfer/MODERN_REPRO.md#shelf_c-shared-source-and-rotation-invariant-diagnostics).

## Modern furniture: weld и владение мешами — 2026-10-09

- Продолжение PR #225. Копии `Modern_DressingTable_A`, `Modern_Kitchen_A` и
  `speaker-retro` импортированы с исходными importer meta в изолированный Unity
  6000.2.6f2 / DX11 проект. Исходные FBX не менялись; SHA256 сохранены.
- Сварка UV0 теряла противоположный `tangent.w`, предупреждая уже после слияния.
  Теперь такой шов сохраняется. На Kitchen Handle LOD1 в контролируемой adaptive
  подготовке: 24 → 0 degenerate faces, 12 → 0 overlap pairs, area-weighted
  anisotropy 512.56 → 1.05. На других деталях остаются дефекты; это не сертификация
  всей модели. Matching/repack/symmetry core в итоговой правке не изменены.
- Повторный Full Pipeline с Checker воспроизвёл уничтожение привязанных к
  MeshFilter outputs до repaint: Speaker 2, DressingTable 2 и Kitchen 4 missing
  meshes. Операции снимают overrides и ссылки на старые working outputs до
  изменения мешей, затем сохраняют выбранный режим и framing. Проверены также
  Off и Checker с working output в исходном scene binding/preview backup.
- Auto-tune сохранял лучший target transfer, но source atlas оставался от
  последней попытки. Выбранные source/target meshes, atlas dimensions, validation
  и symmetry flags теперь восстанавливаются вместе. Заменённые попытки и snapshots
  освобождаются, включая cancel/exception paths.
- Cross-LOD hints были привязаны только к entry/group, поэтому смена порядка
  островов атласа выбирала соседнюю поверхность. Подсказки теперь принадлежат
  конкретному source mesh; winner restore, refresh и in-place mesh events
  сбрасывают устаревшие source indices/transforms. Все три перехода сначала
  воспроизвели неверный остров в двух-chart fixture и проходят после исправления.
- Новый набор сначала воспроизвёл 3 failures из 9 tests (TBN seam и Renderer
  lifetime), отдельный auto-tune fixture и 2/2 scene-binding fixtures также упали.
  Итоговый affected subset: **353/353 tests**, без skipped/failed. Обе reference
  compile variants с/без FBX exporter проходят. Async full pipeline с обновлением
  canvas на editor updates: два запуска каждой модели, missing meshes = 0.
  Зависание Speaker не воспроизведено; время 0.45–0.68 s на контролируемых настройках.
- Frozen comparison шести методов: 96 rows × 2 repetitions, deterministic,
  inputs unchanged. Повтор после Sonar helper extraction и source-hint fix
  сохранил все quality/reference counters на 96 rows. Эксперимент с mesh-relative
  dedup guard убрал 11 схлопнувшихся
  граней Countertop, но увеличил overlap area до ≈0.001. Geometry fallback не
  решил конфликт. Эксперимент отвергнут, в production его нет; качество не
  объявляется исправленным заменой одного дефекта другим.
- [Корпус, команды, метрики и ограничения](Transfer/MODERN_REPRO.md).
  Локальные logs/XML находятся в `_results~/modern-transfer-20261009/`, полные
  frozen reports — в `BenchmarkReports/` изолированного consuming project.

## Синхронизация UV/3D preview после Transfer — 2026-10-09

- Продолжение PR #225, без изменений core matching/repack/symmetry алгоритмов.
  Смена transferredMesh сбрасывала кеши, но не переустанавливала активный Checker.
  Изменение UV на том же Mesh также не наблюдалось hub. Теперь учитываются
  displayed mesh/entry identities и context cache version; переустанавливаются
  Checker, Shells3D и Lightmap, затем собираются актуальные material references
  для того же кадра. Старый transfer output освобождается.
- Lightmap preview клонировало MeshFilter.sharedMesh вместо текущего working mesh;
  GPU layer игнорировал renderer atlas scale/offset и делил одну texture между
  экземплярами одного mesh. Пиксельный тест выявил ещё один дефект: BeginPreview
  переключает сцену, и LightmapSettings внутри preview становится пустым. Атласы
  теперь берутся из snapshot исходной сцены перед BeginPreview, слои принадлежат
  отдельным entries и sampled UV получает renderer scale/offset.
- Preview сохраняется через UV/LOD/context/Undo/reset и save/apply/export,
  включая nested write, early return, cancel и exception paths. Во время записи
  временные overrides сняты. Camera и UV framing не сбрасываются. Surface-area
  display также обновляется при geometry edits на том же Mesh.
- Исходная новая матрица воспроизвела 39 failures из 68 tests на `59d634d`.
  Дополнительно подтверждено замечание PR про radius/clipping после смены модели:
  3/3 новых fixtures упали на `08e13d4`, включая GPU pixels distant content.
  Radius/clip/zoom bounds теперь следуют текущему content независимо от framing;
  pivot/orbit/distance сохраняются. Changelog entries распределены по категориям.
  После исправлений: 104/104 preview tests и 350 passed / 0 failed / 1 skipped
  из 351 affected tests, Unity 6000.2.6f2 / DX11 / Built-in. Пропущенный line-render
  fixture требует URP. Оба FBX compile variants проходят.
  Отдельный изолированный URP 17.2.0 / DX11 проект: 114/114 preview/line tests,
  без skipped, включая тот же integration fixture и GPU pixel assertions.
  Это проверка отображения, не новая оценка correspondence/overlap quality реальной модели.
  [Матрица событий и ограничения](View/PREVIEW_EVENTS.md).

## Эксперимент 2026-10-08 — Пропорции исходной текстуры и квадратного lightmap

- Исходный случай: текстура 1024×2048 и соответствующие ей UV0. До упаковки UV2
  временная копия получает pixel metric текстуры с учётом tiling материала:
  U × sqrt(width/height), V × sqrt(height/width). ARAP и density работают уже
  в этой метрике; исходный UV0 с исходной размерностью, форматом, stream и raw bytes
  восстанавливается в finally.
  Разные или неизвестные аспекты используемых материалов одного меша не исправляются
  одной общей матрицей. Пустые submeshes не участвуют в выборе метрики.
- Дополнительно воспроизведено влияние активного Checker/Shells3D/Lightmap preview:
  resolution метрики читало подменённые renderer materials, поэтому исходный
  прямоугольный texture aspect становился квадратным. Read-only lookup теперь
  берёт сохранённые исходные material slots и tiling. Он не снимает preview,
  не меняет выбранный режим, renderer references или UV0. Три regression fixtures
  сначала воспроизвели неверную метрику во всех режимах, затем прошли с исправлением.
- Дополнительный дефект подтверждён native-тестом: bridge нормализует координаты
  отдельно по ширине/высоте прямоугольного packed atlas. В UV transfer workflow
  результат переводится в квадратную метрику max(width,height) на стороне C#,
  включая размеры, переданные transfer. Border inset применяется после перевода
  в квадрат, чтобы сохранить указанный отступ в пикселях на обеих осях.
  Native source и binaries не менялись.
- Opt-in Capture сохраняет точные меши/параметры/меж-LOD hints и этапы симметрии,
  repack и transfer. Trace записывает реально оценённые кандидаты без дополнительных
  matching queries; Replay сравнивает baseline и два запуска. Schema 2 выносит большие
  stage/pair данные в checksum-protected details JSON; manifest имеет общий лимит
  writer/reader 64 MiB, payloads — 512 MiB. Replay также выносит массивы каждой пары
  в свой details JSON и держит только summaries в replay.json. Schema 1 по-прежнему читается.
  Добавлены axis stretch
  против 3D и positive-area overlap, включая same-shell пары. Алгоритмы symmetry,
  overlap repair и критерий выбора auto-tune не менялись.
- Проверка после исправления замечаний PR #225: 340 passed / 0 failed / 1 skipped,
  Unity 6000.2.6f2 / DX11. Пропущен fixture совместных Standard/URP normal conventions:
  в изолированном test project отсутствует URP source shader.
  При выключенных ARAP/density source aspect ON даёт anisotropy ≈1, OFF ≈2 после
  repack и transfer; UV0 (включая третий компонент) сохранён. Capture/Replay двух
  LOD с hints совпадает по UV2 hash и mapping; trace on/off не меняет результат.
  Подтверждены прежние shell IDs, scalar UV0 и auxiliary UVs в readable/unreadable
  working copies и snapshots, отказ общей коррекции при textureless used material,
  pixel border после repack, capture payloads суммарно >64 MiB с компактным manifest,
  legacy replay, проверка checksum и обработка ошибок capture/IMGUI.
  После проверки и интеграции Sonar autofix отдельно повторён затронутый набор:
  42/42 tests (transfer capture, shell extraction, geometry helpers, mesh access),
  без skipped. Это subset полного прогона 341 tests, а не другой полный прогон.
  Обе FBX compile variants прошли после autofix.
  Последующие preview/UV0-format/replay-report правки проверены 138/138 tests без
  skipped (transfer capture, mesh access, FBX export, preview LOD switches, viewport),
  Unity 6000.2.6f2 / DX11. Float16 UV0 сохраняет формат, stream и raw bits после
  working copy и native repack/transfer; replay payloads суммарно >64 MiB не растят
  общий summary report.
  Реальная модель пользователя пока не захвачена новым кодом, её overlap/symmetry
  проблема не объявляется исправленной. [Использование и ограничения](Transfer/CAPTURE.md).

### Качество прямого и обратного переноса — 2026-10-08/09

- Продолжение того же texture-metric эксперимента в PR #225. Бенч получил
  `includeHigherDetailTargets`: source LOD1 можно переносить на LOD0. Подготовлены
  81 пары: аналитические контроли, шкаф в обоих направлениях, symmetry
  off/legacy/adaptive, ARAP ON/OFF и стул. Шесть методов запускаются на одном
  portable corpus, с warmup и тремя измеряемыми повторами; source UV2 между
  методами не перепаковывается. Подготовка использует копии импортированных FBX,
  отдельный атлас пары и заданный аспект 4096×8192, а не UI Full Pipeline.
- Найдены независимые дефекты transfer: маленький UV-треугольник при фиксированном
  пороге Gram determinant превращался в первую вершину; поиск source прекращался
  на первом «достаточно близком» chart; мягкий штраф нормали выбирал обратную сторону
  тонкой поверхности, когда LOD-вершина переходила ближе к ней. Теперь UV barycentric
  использует double cross product и ближайший сегмент для настоящей вырожденности;
  3D queries используют общий TriangleBvh helper. Проверяется весь ограниченный
  набор source-кандидатов. Совместимая нормаль переопределяет только победителя,
  обращённого в противоположную сторону. Review regression на U-образном chart
  подтвердил, что без этого ограничения средняя нормаль целого chart отвергала
  точный фрагмент боковой стенки в пользу удалённой плоскости. Ортогональная средняя
  нормаль теперь сохраняет преимущество точного surface match. Сохранённая
  source-вершина с теми же 3D/UV0 получает
  точный UV2; неоднозначные совпадения с разными UV2 исключаются из этого пути.
- Laplacian post-pass больше не перемещает корректную тонкую грань на противоположное
  ребро. Проверяется уже ограниченное перемещение: сохранение winding, не менее 10%
  прежней площади и отсутствие нового axis stretch. Почти нулевая ширина от float
  roundoff теперь также считается дефектом кандидата (anisotropy >10,000), с учётом
  3D-геометрии, чтобы не отвергать изометрические slivers.
- Symmetry и SpatialPartitioner требуют positive-area UV intersection. Общая ячейка
  сетки, ребро или вершина не являются доказательством overlap; реально сложенные
  соседние грани выявляются. Ограниченные сканы не объявляют отсутствие witness
  доказательством чистой развёртки. Для чистого, единолично используемого source chart
  доступны проверенные fallback для смещённой UV0-строки и геометрической проекции.
  Они должны уменьшать число дефектов и пройти внутренний overlap scan; shared
  fragments и stacked source не переводятся в этот путь.
- В source preparation обнаружено обратное схлопывание ARAP: all-zero UV0 разворачивался
  через Tutte/ARAP, затем uniform scale возвращал нулевую площадь. Теперь сохраняется
  оставшаяся длина или масштаб геометрического решения. Полностью коллинеарный input
  также запускает Tutte, даже если диагональная линия имеет ненулевой bbox. Отдельная
  растянутая грань получает точную развёртку в собственной tangent plane без ARAP solve.
  На `Grandma_Cabinet_B_Dpanel_B` исчезли все 14 вырожденных source/target UV2-граней
  при ARAP ON. Исходный UV0 остаётся нетронутым; ARAP OFF сохраняет прежний контракт.
- Проверено в Unity 6000.2.6f2 / DX11: 189/189 EditMode tests, без skipped, включая
  native xatlas, shared density, capture/replay, forward/reverse analytic atlas,
  thin-sheet normal disambiguation, curved-source fragments, tiny UV charts,
  source collapse, preview material metrics и IMGUI regressions.
  Обе FBX compile variants проходят. Отдельно сохранён replay старых 41 frozen inputs
  для проверки transfer без новой подготовки source. Artifact reports имеют dirty-state
  provenance; записанный результат capture не является независимой correspondence truth.
- Ограничения остаются измеримыми: shared-source fragments могут давать cross-shell
  наложения; reverse transfer на более подробную геометрию не восстанавливает отсутствующую
  поверхность и UV2 seams. Shape/overlap metrics не доказывают правильную correspondence.
  Прямой и обратный перенос не объявлены полностью исправленными. Альтернативные
  global UV0/3D nearest методы дают значительно больше наложений на этом cabinet corpus;
  их меньший vertex miss count не означает лучшую lightmap-развёртку.

### Pre-optimize и иглы на целевом LOD — 2026-10-09

- Продолжение эксперимента PR #225. Пользователь подтвердил ухудшение после Transfer
  на целевом LOD при включённом `Pre-optimize (meshopt dedup)`. Старый этап сравнивал
  только position/normal/UV0 и склеивал вершины независимых chart, касающихся одной
  точкой. Extractor объединяет грани по общему индексу вершины; такой merge меняет
  connectivity и убирает возможность хранить разные UV2 на совпадающих углах.
  Полная byte equivalence также не доказывает, что два chart следует соединить.
- Два аналитических regression tests сначала упали на реальном native пути:
  8 вершин превращались в 7, два UV0 chart — в один; последующий Transfer давал
  2 вырожденные грани. Теперь UV pre-optimization выполняет cache/overdraw triangle
  ordering через прежний native ABI с уникальной identity каждой вершины и обратным
  декодированием fetch remap. Вершины, raw streams, formats, skinning, blend shapes
  и material boundaries сохраняются. Никакого geometric weld flag этот этап не
  устанавливает; решение о слиянии остаётся за UV-aware edge weld.
- Imported-FBX preparation получил независимые opt-in `weldUv0`/`preOptimize`.
  На 21 части шкафа LOD0 → LOD1 сравниваются два одинаковых набора с edge weld,
  adaptive symmetry, ARAP/density и aspect 4096×8192; меняется только pre-optimize.
  По 2 измеряемых повтора, 42 строки на прогон, без warmup. Старый pre-optimize дал
  405 positive-area source overlap pairs и 263 target pairs против 0/0 в контроле;
  target vertices уменьшились с 3419 до 3183. На Dpanel_A area-weighted anisotropy
  выросла с 1.130 до 8.423. После исправления оба варианта дают 3419 target vertices,
  0 source/target overlaps и одинаковые целочисленные quality counters; anisotropy
  отличается только малым численным округлением после изменения порядка граней.
- Unity 6000.2.6f2 / DX11: 193/193 affected EditMode tests, без failed/skipped,
  включая actual workflow point-contact fixtures и сохранение Float16 UV0 2D/4D,
  color raw bits, skinning, blend shapes и пустого material slot. Оба C# compile
  variants проходят. Все 42 строки до/после детерминированы, сохраняют frozen inputs
  и имеют complete overlap scans. Local artifacts: `_results~/pre-optimize-20261009/`;
  provenance — `075fa92` плюс recorded dirty working tree с этим patch.
- Замечание Sonar S6640 устранено managed-упаковкой position/identity через
  переиспользуемые массивы и `Buffer.BlockCopy`, без unsafe блока. Проверен diff
  автоматического commit `2cb376e`: 64/64 tests capture/quality и повтор всех 42
  imported-FBX строк на clean checkout сохраняют те же quality counters. Повтор
  имеет `gitDirty=false` и SHA `2cb376e`; это отдельная проверка после 193-test subset.
- Контроль и исправленный pre-optimize сохраняют 1 вырожденную target-грань и 1299
  stretched faces на шкафе: устранено именно добавочное ухудшение от dedup. Это
  отдельные атласы пар, не UI auto-tune/shared-atlas run; reverse correspondence,
  исходное локальное растяжение и качество произвольных моделей не объявляются
  исправленными. Native source и binaries не менялись.

### Общий бюджет плотности в совместном атласе — 2026-10-08

- Лог пользователя v1.1.34 и CSV `20261008_202301_950` подтверждают проблему при
  `repackPerMesh=0`: `RepackMulti` давал каждому из 21 меша отдельный бюджет
  `targetUvCoverage`, затем собирал все charts в один атлас. Мелкие детали получали
  такую же суммарную UV-площадь, как корпус. Поле старого CSV `texelDensityMedian`
  имеет единицы 3D-area / UV-area, а не tex/m; его разброс 2.514–337.634 означает
  приблизительно 11.59× по линейной плотности.
- Pre-pack normalization теперь выполняется после ARAP всех мешей с общей целью:
  `coverage / sum(surfaceArea)`. При отключённом coverage budget используется
  общая подготовленная UV-площадь; сохраняется единственный общий масштаб плотности.
  `RepackSingle` и отключённая нормализация сохраняют прежний контракт.
- Post-pack correction совместного атласа тоже получает общую цель. Медиана
  взвешена 3D-площадью: большое число маленьких charts, раздутых округлением xatlas,
  не должно определять плотность корпуса. Коррекция остаётся shrink-only вокруг
  центроида каждого packed chart; острова не перемещаются между слотами.
- `JointAtlasDensityTests` проверяет бюджет и одинаковую плотность поверхностей
  площадью 1 и 16, сохранение UV0, native output при normalization ON/OFF.
  Изолированный FBX-бенч работает с копиями `Grandma_Cabinet_B_Destructed.fbx`
  в проекте из `Tools~/prepare-transfer-benchmark.ps1`, пишет per-triangle medians
  UV-area / 3D-area и отдельные CSV для authored/ARAP и post-correction вариантов.
  Контроль воспроизводит прежний per-mesh бюджет с ARAP OFF; ARAP-вариант является
  дополнительной проверкой подготовки, а не сравнением одной изменённой операции.
- Тесты плотности не объявляют исправленными intra-chart stretch, симметрию,
  overlaps или LOD matching. Ни исходный FBX, ни проект пользователя на E: не меняются.
- Unity 6000.2.6f2 / DX11: 69/69 tests passed, 0 skipped; обе FBX compile variants
  прошли. На 21 исходном меше контроль с прежним бюджетом имеет разброс линейной
  плотности 12.145×. Общий бюджет даёт 1.367× без post-correction, 1.151× с общей
  post-correction (ARAP OFF); дополнительный ARAP ON прогон даёт 1.153×.
  Это медианы треугольников каждого меша, а не гарантия одинакового texel footprint
  каждого треугольника. Подтверждены сохранение UV0 и прежний одиночный режим.

### Автономное сравнение transfer — 2026-10-08

- Добавлен [бенч зафиксированных входов](Transfer/COMPARISON.md): шесть методов,
  семь аналитических случаев, native source preparation на копиях импортированных
  FBX с aspect ON/OFF и symmetry off/legacy/adaptive. Production transfer и выбор
  auto-tune не менялись. Подготовленные входы сохраняются как переносимый capture.
- Изолированный Unity 6000.2.6f2 / DX11 прогон исходных FBX с E: стул и 21 группа
  `Grandma_Cabinet_B_Destructed`, плюс матрица подготовки трёх групп шкафа.
  Всего 41 случай × 6 методов = 246 строк, warmup 1, measured repeats 3 и отдельный
  trace run; UV2/mapping повторяемы, input mesh hashes сохранены.
- В базовой adaptive-подготовке 21 группы текущий grouped transfer дал 75
  positive-area triangle overlap pairs, 74 degenerate faces и 1441 stretched faces.
  Это реальные дефекты качества, а не ошибки выполнения бенча. Source atlas
  `Dpanel_A` уже имеет большую анизотропию (area-weighted ≈542.6) до transfer;
  у `Handles` transfer даёт большую анизотропию (≈58770.2) при source ≈1.9.
  Эти случаи пригодны для раздельной проверки source repack и matching/topology.
- При ARAP/density OFF на трёх выбранных группах source anisotropy с aspect
  OFF в среднем по группам ≈2.08, с aspect ON ≈1.09. Подготовка использует явный
  аспект 4096×8192 из исходного Wood Trim albedo (также 1:2); размеры импортированной
  текстуры могут быть уменьшены без смены аспекта.
- Прогон импортированных sub-assets не воспроизводит UI auto-tune/weld, material
  tiling/conflicts или индивидуальные renderer transforms. Для точного выбранного
  запуска всё ещё нужен next-run capture. Внутри бенча reference для реальных FBX
  является recorded production baseline, не independent ground truth; дефекты
  overlap/symmetry не объявляются исправленными.

## Эксперимент 2026-10-03 — Chart-merge постпроцессинг Unwrap (UV0)

- **UV repair contention 2026-10-05 (продолжение Exp #1):** занятая legacy
  xatlas session ошибочно превращалась в отказ обязательного overlap repair.
  Repair теперь ждёт session на worker с отменой, обычный optional repack
  сохраняет fail-fast. 95 Unity tests passed, включая ожидание, отмену без
  освобождения чужого atlas и сохранение corners; обе FBX compile variants passed.
  Свежий capture 1598 faces / 1024 px воспроизвёл 72 charts / 5 overlap pairs;
  с heuristic packing шесть off/on повторов дали 74 / 47 charts, zero overlaps,
  mean/worst 1.02925/3.07848 и 1.03342/1.68071, одинаковые buffers и corners.
  Original Best packing не завершил первый pack за 6 min 35 s и был остановлен
  только в изолированном harness; его full replay не подтверждён. Production
  packing settings, native source/binaries и quality gates не менялись.

- **Первый trainer 2026-10-04 (подготовка следующего этапа Exp #1):**
  `train.py` перепроверяет independent train/val/test и hashes/geometry, использует
  train-only normalization и val-only best/threshold; модель/optimizer/RNG
  сохраняются для epoch resume. Алиасы одной geometry балансируются как один
  model_group. На synthetic tetrahedra CUDA whole 4 epochs и pause2/resume4
  дают одинаковые model/optimizer/metrics; recovery final JSON не повторяет test.
  Текущий один бюст отклонён до output creation. LearnedSeamBenchmark:
  29 passed / 1 Windows symlink fixture skipped; SeamPlacementBenchmark: 18 passed.
  Это проверка trainer, не обученное художественное UV-решение. Пользовательский
  набор и RTX 3070 Ti ещё не участвовали в quality run. [Проверка](Uv/LearnedSeamResearch/TRAINER_VALIDATION.json),
  [запуск на ноутбуке](../../Tools~/LearnedSeamBenchmark/README.md#first-local-training-cycle).

- **Геометрическая фаза завершена 2026-10-04 (продолжение Exp #1):**
  PartUV/OptCuts/AutoUV и merge не воспроизвели требуемое расположение швов.
  Проверены SHA/correspondence/winding 19 captures из 22 опубликованных rows;
  18 полных overlap scans и 26 seam V1 rows заново совпали с сохранёнными числами.
  SeamPlacementBenchmark: 18 passed; LearnedSeamBenchmark до trainer:
  21 passed / 1 Windows symlink fixture skipped. Чужие solvers и Unity tests
  заново не запускались. Следующий этап — обучаемые швы с независимыми families;
  два текущих UV-варианта бюста остаются одним asset. [Итог](Uv/SEAM_RESEARCH.md).

- **Протокол набора 2026-10-04 (продолжение Exp #1):** основа — существующие
  high-poly → построенные с нуля авторские low-poly, история ручных исправлений
  не обязательна. Оригиналы/native scenes/карты/зависимости сохраняются отдельно
  от производных features; новый `archive.py` копирует явный manifest в свежий
  каталог с input/output SHA256, без parsing или подтверждения полноты сцены.
  Для будущего topology обучения реальные remesh/simplify outputs — основной
  поток, несколько способов порчи — дополнительный. Canonical geometry перед
  порчей, family split до генерации и test на реальных ошибках предотвращают
  часть утечек; обученный результат пока не получен. Уточнено, что seam preparer
  принимает manifold open meshes и сам не распознаёт случайные дырки.
  Текущий LearnedSeamBenchmark: 21 passed / 1 symlink fixture skipped;
  реальная Windows junction-проверка прошла, пользовательские модели не копировались.
  [Полный протокол и ограничения](Uv/SEAM_RESEARCH.md#learned-seams).

- **Обучаемые швы 2026-10-04 (продолжение Exp #1):** новый AutoUV baseline
  при cone 35/50/65 сохраняет геометрию, но даёт 51/59/42 intra-chart overlap
  pairs и seam F1 0.213/0.172/0.240. Контроль с точными авторскими cuts, без
  авторских UV coordinates: uniform disk seed → SLIM → square-normalized xatlas,
  zero overlaps, mean/worst 1.105/4.523, fill 50.45% против ручных 69.14%.
  Standalone packing дополнен uniform square normalization, production unchanged.
  Подготовщик labels предотвращает leakage по asset/geometry/family: два UV
  варианта бюста — одна модель. Untrained graph probe 79169 parameters прошёл
  FP32 forward/backward на GTX 980 Ti, peak PyTorch allocated 53.7 MiB;
  обучение/качество модели не проверены, набор пользователю ещё нужно собрать.
  18 seam/control + 10 prepare/graph checks passed, все UV renders сохранены.
  [Методы, доступность релизов, фактические замеры и ограничения](Uv/SEAM_RESEARCH.md#learned-seams).

- **Лог из E project 2026-10-04 (продолжение Exp #1):** native source fitting
  и area cleanup воспроизводят одиночное отверстие на том же участке бюста;
  компактный fixture из 8 vertices воспроизводит его при voxel 48. Raw solid
  теперь проверяется до Trim с проверенным retry без solve. Полностью отклонённая
  source-коррекция пробует три меньших шага при прежних gates, лог сохраняет
  attempted movement и RMS/max причины отказа. Cage fit и preview используют
  ту же source-facing/two-sided политику, что bake. Точный UV input из E повторён
  off/on трижды: 84 → 32 charts, zero overlaps, неизменные triangle corners.
  Новый closed 1598-face replay проходит четыре Unwrap после исправления
  budget-aware progressive repair precision; 241 Unity tests passed/skipped0.
  [Ступени точности repair pack](Remesh/SURFACE_REFINE.md#проверка-unwrap); replay — `Tools~/VoxelBoundaryReplay.cs`.

- **Voxel stair triangles 2026-10-04 (продолжение Exp #1):** source-guided
  fitting, tangent redistribution и локальные edge flips подключены к Simplify
  через Fit to source surface. Source-distance, boundary/Euler и collapse-budget
  gates отклоняют ухудшающие кандидаты; финальная коррекция сохраняет 1886 / 98
  faces и уменьшает slivers 42 → 34 на бюсте, 30 → 21 на диагональном боксе.
  Четыре конечных Unwrap имеют zero overlaps и сохранённые source corners;
  маленькие charts при repair могут повторно паковаться с большей точностью,
  без ослабления stretch gate. Native source/binaries unchanged.
  [Методика и ограничения](Remesh/SURFACE_REFINE.md).

- **Крупный piecewise OptCuts shell (продолжение Exp #1):** semantic hierarchy
  делится по surface-area cap и пересекается с mandatory planar regions. При
  cap 20% / symmetric Dirichlet 4.15 крупнейший chart сокращён 63.54% → 16.55%,
  mean/worst 1.260/7.401 → 1.076/3.716, UV-induced sliver faces 20 → 5,
  zero overlaps. Сетка/грани не изменены; 37 intrinsically elongated faces
  остаются. Более строгий Ed 4.05 при тех же partitions даёт 2 UV-induced faces,
  но ухудшает mean stretch до 1.158 и fill до 49.05% (Ed 4.15: 51.13%).
  Числа cap 15/20/30%, Ed 4.05 и первого piecewise — [в таблице](Uv/SEAM_RESEARCH.md#where-the-seams-fall-partuv-optcuts-and-geometric-methods);
  seam parity всё ещё неполная, в Unity defaults метод не включён.

- **Расположение швов 2026-10-04 (продолжение Exp #1):** сравнение по длине
  швов на одинаковой 1856-face геометрии подтверждает ухудшение recall после
  merge: V1 50.12% → 30.17%, V2 52.45% → 29.80%. Проверены полный PartUV
  native pipeline (ABF, PAMO off, thresholds 1.1/1.25/1.5), OptCuts со свободными
  и обязательными региональными границами, а также geometry-only segmentation.
  Для каждого полного unwrap сохранён PNG и positive-area overlap scan;
  11 новых Python checks проходят, standalone xatlas probe собран. Новые Unity
  defaults не приняты: лучшие по числу charts варианты не восстанавливают
  пользовательские границы. [Методика и числа](Uv/SEAM_RESEARCH.md#where-the-seams-fall-partuv-optcuts-and-geometric-methods).

- **Свежий 5125-face input 2026-10-04 (продолжение Exp #1):** точный capture
  воспроизводит 147 baseline charts → 44 full merge → packing rejection → 96
  после прежнего halving. Поиск до шести budgets сохраняет прошедшие checkpoints:
  итог 51 charts / 16 small / 52.366% fill / zero overlaps, против 96 / 37 /
  52.726%. Существующие UV cuts вне предлагаемого edge seam теперь допускаются.
  Все final gates сохранены; 194 Unity tests passed, три off/on repeat runs
  побайтово идентичны с сохранением source corners. Обе FBX references остаются
  на 22 charts / 54.633%; до ручного качества всё ещё есть разрыв. Цена на новом
  input: ~13.8 s вместо ~5.9 s; дорогое brute-force / >512 px packing сохраняет
  прежний halving / first-success путь. Relax during growth, compactness, rotations и
  explicit-density packing проверены отдельно; не приняты как defaults.
  [Причина, отвергнутые варианты и replay](Uv/CHART_MERGE.md#the-search-for-the-merge-budget).

- **Входная topology 2026-10-04 (продолжение Exp #1):** на бюсте source/raw
  voxel замкнуты; Trim удалял 4 faces и создавал 12 открытых edges, Simplify
  создавал 3 opposite-winding duplicate pairs. Trim теперь сохраняет closed
  source volume components; Simplify удаляет только безопасные collapsed fins,
  фиксирует реальные borders и проверяет edges, vertex fans и component Euler
  characteristics с retry/fallback. Результат None: 1886 faces, boundary /
  non-manifold / duplicates / degenerate = 0; 9 repeat runs в трёх режимах
  бит-идентичны. 192 Unity tests passed, skipped 0; native ABI/binaries unchanged.
  [Причина, результаты и воспроизведение](Remesh/SIMPLIFY_TOPOLOGY.md).

- **Source signals 2026-10-04 (продолжение Exp #1):** curvature/cavity на high-poly
  и geometric AO перенесены через production fitted cage на оба ручных эталона
  и actual simplify. 16704 + 17940 samples, zero misses; повторные buffers
  бит-идентичны. На пяти spatial folds source повышает hard-boundary AUC
  0.844→0.903, но общий UV AUC только 0.808→0.827 / 0.801→0.830.
  После исключения hard edges преимущество для UV-разрезов исчезает:
  V1 0.530→0.505, V2 0.703→0.690. Blind source-driven default weights
  не вводились; нужны отдельно confidence и chart topology/cut planning.
  Метод, AO/curvature radii, контроль leakage и sampling limits:
  [отчёт](Uv/SEAM_RESEARCH.md#curvature-cavity-and-ao-of-the-source), переносимый harness в `Tools~/SourceSignalsBenchmark/`.

- **Сравнение с двумя ручными эталонами 2026-10-04 (продолжение Exp #1):**
  `uvbest.fbx` содержит исправленную сетку: 1856 triangles, без duplicate faces и
  non-manifold edges. На этой же сетке прежний merge оставлял 52 islands против
  ручных 18/23. Ограничение не сводится к топологии или настройкам xatlas:
  12 проверенных charting-профилей без merge дают 72–80 islands.
  Теперь проверяются два независимых кандидата: прежняя подгонка шва (residual 2%,
  local worst 4) и более свободная (10%, local worst 6), затем прежние relax,
  полный overlap scan, repack и неизменные global gates. Свободный кандидат
  выбирается только при меньшей фрагментации и сохранении упаковки относительно
  уже проверенного строгого кандидата. На эталоне: 52 → 22 islands, fill 54.6%,
  zero overlaps. На старом 1997-face входе потеря fill 64.6% → 58.6% отвергается.
  Отмена на любом этапе сохраняет исходный объект. Во втором ручном эталоне
  обнаружено 16 positive-area intra-chart overlaps в двух charts; первый чистый.
  Числа, smoothing groups и ограничения: [отчёт](Uv/CHART_MERGE.md#against-two-hand-made-layouts).

- **Packing gate 2026-10-04 после плохих пользовательских скриншотов (продолжение Exp #1):**
  zero overlap / низкий conformal stretch не гарантируют плотный атлас или равную
  texel density. UvMesh repack теперь получает charts с UV-площадью, нормализованной
  к 3D-площади; также для overlap repair без Merge. Seams приоритетны по доле
  удаляемой границы, а не chart id. Финальный gate ограничивает потерю заполнения
  5% относительно repaired baseline и chart density CV; при отказе — restart из
  snapshot с половиной merge budget. Все старые overlap/stretch/source-corner
  гарантии сохранены. На 1901 faces: старый merge 42.1% → новый 56.8%, 55 charts;
  на 1997 faces: 47.2% → 64.6%, 56 charts. Это не точный 1883-face snapshot скриншота:
  UV-only captures не содержат исходной геометрии. Теперь Info/RemeshDiag сохраняет
  полный input + настройки в `unwrap_*.bin`, последние пять файлов.
  Пределы, сравнение baseline и ограничения: [отчёт](Uv/CHART_MERGE.md#packing-quality-gates).

- **Distortion relax 2026-10-04 (продолжение Exp #1):** после успешного merge
  все итоговые charts проходят guarded conformal relax перед repack.
  Свободная граница, MIPS-based energy + quadratic tail, L-BFGS (до 50 итераций),
  аналитический первый корень det-barrier и сохранение безопасных checkpoints.
  Per-chart mean/worst не увеличиваются; UV-площадь сохраняется uniform scale,
  seam/tangent дубликаты получают бит-идентичные UV; полный overlap scan обязателен.
  Source corners не меняются; ambiguous UV cuts / unsupported topology пропускаются.
  ARAP и разные места relax сравнены: all-after даёт устойчивый выигрыш без
  изменения числа shells; before меняет seam candidates и не всегда полезен.
  На bust recommended 512: 28 charts / 14 small / 0 overlap,
  mean 1.10772 → 1.05221, worst 3.75916 → 1.66454; user settings:
  36 / 19 / 0, mean 1.18992 → 1.06325, worst 3.19396 → 1.65894.
  По 10/10 production repeats побайтово идентичны; каждый source corner сохранён.
  На default 2048: 29 / 13 / 0, worst 3.90045 → 1.67871 (3 repeats).
  Relax занимает около 40 ms; pack на 2048 всё ещё дорогой (~11 s).
  Отмена после принятого merge теперь восстанавливает полный snapshot;
  диагностический лог `[UV] merge-relax` отделяет этот этап от финального pack gate.
  165/165 связанных Unity EditMode tests проходят (DirectX, без skips);
  compile-check проходит в обеих FBX define-конфигурациях.
  Метод и alternatives: [отчёт](Uv/CHART_MERGE.md#relax-after-the-merge).
- **Подбор xatlas defaults 2026-10-04 (продолжение Exp #1):** на фиксированном
  bust (1997 faces) и четырёх геометрических fixtures сравнены chart weights,
  iterations и packing: 810 phase/case/profile измерений, 1568 вызовов.
  Сбалансированный default меняет только roundness 0.01 → 0.5; cost 2,
  normal deviation 2, straightness 6, seam 4, iterations 1, rotation on,
  block alignment / brute force off остаются прежними. На bust 512/padding 2
  с Merge: 28 charts / 14 small / 0 overlap, mean 1.10772, worst 3.75916,
  451 ms; текущие сохранённые настройки пользователя: 36 / 19 / 0,
  mean 1.18992, worst 3.19396, 2615 ms (один медленный sample).
  Worst ухудшается, но остаётся ниже 4; это компромисс, не универсальный optimum.
  На 2048 без Merge новый профиль избегает дорогого overlap repair:
  890 ms против 10577 ms у прежнего default. Merge на 2048 всё ещё дорогой
  и остаётся opt-in. Сохранённые настройки не мигрируют автоматически;
  кнопка **Recommended xatlas settings** применяет только chart/packing preset.
  154/154 связанных Unity-теста проходят. Полный корпус, ограничения,
  sample counts и воспроизводимый harness: [отчёт](Uv/XATLAS_DEFAULTS.md).
- **Изменение алгоритма 2026-10-04 после реальных логов:** baseline пользователя
  уже содержал 26 внутри-chart overlap-пар на 1883 faces / 80 charts; rollback
  возвращал их без изменений. Кандидат 54 charts содержал 33 пары и 6 charts
  с разной намоткой граней. Отказ вызывала mixed winding, хотя mean/worst
  укладывались в пределы. Соседи по welded edge ошибочно исключались из overlap-теста.
  Теперь перед merge (и при выключенном merge) конфликтующие UV-грани разрезаются
  в отдельные charts: детерминированное greedy vertex cover графа конфликтов,
  дублирование вершин на границах, сохранение каждой 3D-грани и формы её UV-треугольника,
  затем repack. Результат принимается только после полной проверки нулевого overlap,
  winding и прежних stretch-пределов; незавершённая проверка не считается успехом.
  Merge сначала выравнивает намотку двух charts отражением UV при необходимости,
  затем делает прежний similarity fit. Проверка площади пересечений общая с
  диагностикой, без исключений для соседних граней. Снап охватывает все tangent/normal
  дубликаты швовой вершины; неоднозначные существующие UV-разрезы внутри chart не сливаются.
  Readback читает полные native vertex/index buffers и проверяет xref каждого
  source corner; chart splits допустимы, геометрия сохраняется. Тангенты пересчитываются
  у всех упакованных charts. Прямоугольный native atlas встраивается в квадратный UV
  с единым масштабом: независимая width/height-нормализация bridge создавала stretch
  1.43 даже на двух исходно недеформированных треугольниках.
- **Проверка на модели пользователя в Unity 6000.2.6f2:** исходный FBX
  `Meshy_AI_Distinguished_Bust_0925154648_texture`, текущие сохранённые настройки,
  отдельный локальный проект. Remesh совпадает с логом: 30288 → 51612 triangles,
  trim 4. Текущая simplification даёт 1997 faces (в прежнем логе — 1883, это другой
  snapshot настроек). Raw unwrap: 78 charts / 8 overlap-пар; repair: 82 charts /
  0 overlap; merge: 36 charts / 0 overlap (46 accepted merges). Small charts: 47 → 19;
  mean stretch: 1.17660 → 1.18992; worst: 2.90240 → 3.19396, пределы 1.29426 / 4.
  Все overlap-проверки полные, invalid/degenerate/OOB = 0; source corners сохраняются.
  10/10 unwrap-прогонов дают побайтово идентичные position/UV/index/chart buffers.
  153/153 связанных Unity EditMode-теста проходят с DirectX (UV диагностика,
  merge/repair, Remesh bake/hierarchy/normals); обе FBX define-конфигурации compile-check
  проходят. Для GPU-тестов нужен графический backend, `-nographics` даёт Null GPU.
  Это проверка Unwrap, не визуальный bake seam-review и не Playground GO-протокол.
- **Диагностика 2026-10-04:** логи `[RemeshDiag] [UV]` при уровне Info разделяют
  `merge-baseline`, `merge-candidate`, `merge-before-pack` (только внутри chart),
  `merge-after-pack (candidate)`, `merge-quality-gate`, `merge-rollback` и
  `unwrap-final mergeCharts=True/False`. Число acceptedMerges относится к кандидату,
  не к финальному результату. Gate печатает baseline/candidate, реальные mean/worst
  limits, valid и все причины отказа. Финальный атлас проверяется и с выключенным merge.
  Overlap-диагностика пересекает UV-треугольники по площади в double precision,
  не пропуская соседей с общим ребром: контакт нулевой площади разрешён, складка — нет.
  Печатаются pair counts внутри/между chart, первые 8 пар с face/chart ID (с нуля),
  сумма площадей пересечений пар (не union; тройное покрытие считается несколько раз),
  degenerate/invalid/OOB и время. Лимит 2M broad-phase сравнений ограничивает стоимость;
  `complete=False` означает только нижнюю оценку, а не доказательство отсутствия overlap.
  Отсекается площадь ≤ max(1e-16 UV², 1e-8 площади меньшего треугольника).
  Само логирование read-only; актуальные изменения алгоритма и приёмки описаны выше.
- **Replay `repack_20261004_031155.bin`:** 1883 faces, 48 charts в merge-кандидате;
  до pack 40 внутри-chart overlap-пар (pairAreaSum=0.000512322007 в UV² дампа),
  после pack 40 внутри-chart пар, 0 между-chart пар
  (pairAreaSum=0.000752826608 в UV² финального атласа). Обе проверки полные.
  Исходный атлас до merge и атлас после rollback этот дамп не содержит, поэтому
  наличие overlap в финальных 80 shell нужно проверять `merge-baseline`/`unwrap-final`.
  10 чистых диагностических тестов прошли в headless harness с math shims;
  Editor/Tests компилируются в обеих FBX define-конфигурациях. Это не Unity EditMode-прогон.

- **Вопрос:** можно ли существенно сократить xatlas-фрагментацию (число островов и мелких
  обломков) вообще без source-features и без нового parameterizer — только пост-обработкой
  выходных чартов?
- **Изменение:** переключатель **Merge charts** (off по умолчанию) в Remesh & Bake → Unwrap.
  После выбора лучшей развёртки (включая «Reduce UV fragmentation») `UvChartMerge.Apply`
  детерминированно, раундами, пробует слить соседние пары чартов: Procrustes-подобие
  (поворот + uniform scale + перенос после выравнивания winding) UV движущегося чарта по швовым вершинам,
  затем бит-точный снап шва к UV принимающего — xatlas соединяет чарты по UV-colocal,
  `faceMaterial` только разделяет, поэтому почти равный шов после repack снова распадётся на
  два острова. Гейты приёмки: residual шва ≤ 0.02 относительно диагонали UV bbox принимающего;
  scale фита в [0.5, 2] (texel density); `maxChartArea`/`maxChartBoundary` пользователя
  (boundary объединения = boundaryA + boundaryB − 2·seamLength3D); полный tri-tri overlap-тест
  (double-precision polygon clipping, разрешён только контакт нулевой площади); локальное
  растяжение после снапа на гранях движущегося чарта и швовых гранях принимающего:
  mean ≤ max(1.15, pre·1.1), worst ≤ max(4, pre·1.1), единая winding. Тангенты всех чартов
  перестраиваются по финальной раскладке атласа (Lengyel-аккумуляция по граням) — это
  покрывает и поворот merge-фита, и по-вершинное смещение снапа шва, и per-axis
  ceil-растяжение паковщика xatlas (не являющееся подобием). После снапа дополнительно
  проверяется само-перекрытие движущегося чарта (снап — не подобие и может сложить плотно
  свёрнутый чарт сам на себя). Слитые чарты перепаковываются через xatlas UvMesh bridge (`faceMaterial` = id
  чарта, ComputeCharts + PackCharts; retry с обоими rotation-флагами off при неоднозначном
  маппинге). Финальный гейт — `UvChartQuality.Measure(...).Improves(preMerge, preMerge)`;
  любая неоднозначность — откат к снапшоту. ID чартов после раундов компактируются в 0..N−1.
- **Не трогается:** native ABI и вендоренный xatlas; `originalChartCount` /
  `originalSmallChartCount` (это бейслайн до оптимизаторов); настройки чарта пользователя.
- **Протокол A/B:** сначала простая модель (куб/симметричная), затем регрессия на Playground
  LODGroup; ≥10 повторов; метрики: islands, small islands (≤8 tris), mean/max stretch, время
  стадии Unwrap; baseline — тот же unwrap с выключенным переключателем.
- **GO-критерий:** islands ↓ ≥10% на Playground-наборе при `meanStretch ≤ max(1.15, orig·1.1)`,
  `maxStretch ≤ max(4, orig·1.1)`, 10/10 байт-в-байт детерминизм UV и TransferValidator без overlaps.
- **STOP-критерий:** рост stretch за гейтами, недетерминизм, деградация бейка по швам →
  revert без компенсаций.
- **Статус:** реализация (PR Exp #1); измерения по протоколу — до мержа.
- **Найдено при ручной проверке (краш редактора):** merge-фит мог выставить UV вне [0,1]
  (повёрнутый чарт торчит за атлас), а UvMesh-пакер xatlas требует входные UV в [0,1] —
  `ASSERT texcoord.x >= 0` (xatlas.cpp:8598) и нативный краш в `xatlasPackCharts`. Фикс:
  нормализация всего лейаута одним uniform-масштабом до подачи в пакер + проверка [0,1]
  на выходе. Вторая мина рядом: `xatlasDestroy()` выполнялся до чтения выходов
  (use-after-free); сессия перестроена как create → add → pack → read → destroy.
  **Отдельный краш на фиксе:** нормализация на весь [0,1] делала суммарные extent'ы чартов
  равными атласу, per-chart ceil-округление xatlas добавляло сверху — чарты переставали
  помещаться, пакер выставлял отрицательные координаты и ассертил (тот же xatlas.cpp:8598).
  Фикс — внутренний 4× oversample (resolution × 4, padding × 4) с нормализацией выхода
  бриджем, ровно как в продакшн-repack (`XatlasRepack` internalOversample).
  **Настоящая причина тиражных крашей после нормализации (3 дампа, доказано логом+реплеем):**
  `RunNativePackAsync` рассчитан на вызов с главного потока — внутри `Task.Run(нативный пак)`
  плюс `EditorApplication.timeSinceStartup`/`UvProgress`; с worker-потока стадии Unwrap
  `timeSinceStartup` кидал исключение немедленно, `finally { xatlasDestroy(); }` освобождал
  глобальный атлас под всё ещё работающим паком на пул-потоке → use-after-free, AV-чтения
  с блуждающими адресами внутри `PackCharts`. Реплей точных входов (захват в
  `%TEMP%/meshlab-uvmerge`) нативно НЕ падал — краш был средой, не данными. Фикс: пак
  выполняется инлайн на том же worker-потоке (create → add → pack → read → destroy одним
  потоком, без editor-API и пул-тасков), с бюджетной проверкой стоимости пака.

## Эксперимент 2026-08-06 — Самодостаточная нормализация winding в repack

- **Проблема:** standalone `Repack All` и отключаемый Weld в full pipeline
  позволяли вызвать `RepackSingle`/`RepackMulti` с mirrored UV0 shell.
- **Изменение:** оба repack entry point нормализуют собственные копии UV0
  непосредственно перед передачей данных в xatlas; исходный UV0 mesh не
  изменяется.
- **Ожидание/проверка:** mirrored shell учитывается в `flippedShells`, UV2
  упаковывается в положительном winding, а тест неизменности UV0 продолжает
  проходить.

## Эксперимент 2026-08-06 — безопасные размеры oversampled atlas

- **Проблема:** умножение `resolution × internalOversample` в `uint` и расчёт
  стоимости pack в `long` могли переполниться до вызова native xatlas.
- **Изменение:** размеры вычисляются через `ulong` и отклоняются при выходе за
  диапазон `uint`; стоимость pack насыщается до `long.MaxValue`, чтобы лимит
  всегда отклонял чрезмерный atlas.
- **Ожидание/проверка:** штатные разрешения не меняются; переполняющиеся значения
  завершают repack с ошибкой до native pack.

## Эксперимент 2026-08-06 — Изоляция cross-LOD hints по mesh group

- **Проблема:** индексы source shell локальны для mesh, но overlap/match hints
  накапливались в общих списках и могли влиять на несвязанный mesh с совпавшим
  числовым индексом shell.
- **Изменение:** состояние hints разделено по паре source `MeshEntry` +
  `meshGroupKey`; между LOD передаются только hints той же пары.
- **Сохранение поведения:** внутри одной LOD-цепочки приоритет issues → hint →
  3D distance не меняется; очищение состояния перед новым transfer/auto-tune
  запуском сохранено.
- **Проверка:** требуется ручной Unity-прогон на нескольких mesh groups с
  совпадающими локальными индексами shell и сравнение UV2 на всех LOD.

## Эксперимент 2026-08-06 — Безопасная post-pack коррекция split charts

- **Проблема:** shrink исходного UV shell вокруг общего центроида сдвигал его
  разнесённые xatlas charts через занятые области атласа.
- **Изменение:** плотность и коэффициент по-прежнему считаются на исходный shell,
  но каждый фактический xatlas chart сжимается вокруг собственного центроида.
  Shell с вершинами без надёжного chart ID остаётся без изменений.
- **Ожидание:** chart после коррекции остаётся внутри собственного packed AABB;
  существующее выравнивание плотности и shrink-only поведение сохраняются.

## Правила экспериментов

1. Один PR = одно изменение. Не наслаивать фиксы.
2. Тестировать сначала на простой модели (куб, симметричный объект).
3. Проверять регрессии на сложной модели (Playground LODGroup).
4. Документировать результат здесь ДО мержа.
5. Если ломает — реверт. Не компенсировать другим фиксом.

## Исправление 2026-08-06 — исключительный доступ к native xatlas session

- **Проблема:** async repack оставляет Editor отзывчивым, поэтому параллельный
  вызов мог заменить или уничтожить единственный глобальный `s_atlas`, пока
  background task ещё выполнял native pack.
- **Изменение:** все managed-входы в xatlas session используют общий atomic
  fail-fast guard; повторный вызов отклоняется до `xatlasCreate`, а guard
  освобождается в `finally` после `xatlasDestroy`.
- **Ожидание/проверка:** обычные sync/async repack сохраняют прежний результат;
  перекрывающиеся вызовы больше не входят в native bridge одновременно.

## Эксперимент 2026-08-06 — Линейная фильтрация overlap-ячеек

- **Проблема:** попарная проверка всех face в каждой ячейке сетки имела худший случай
  `O(gridCells * faces²)` и позволяла патологическому UV-мешу надолго блокировать Editor.
- **Изменение:** число face, имеющих общую вершину с текущим face, вычисляется линейно через
  счётчики вершин, пар и троек (формула включений-исключений). Наличие остальных face означает overlap.
- **Сохранённый контракт:** соседние face с общей вершиной игнорируются, а не смежные face в общей
  ячейке по-прежнему помечаются как overlap.
- **Проверка:** добавлены EditMode-тесты для обоих случаев; сложные модели необходимо проверить
  локально в Unity Editor по стандартному протоколу.

## Что НЕ работает (уроки из 5 отклонённых PR и ~10 ревертов)

- **Affine UV0→UV2 mapping** → экстраполяция за пределы шелов → overlap (PR #48, reverted)
- **Включение merged в dedup** → merged вытесняет non-merged → UV2 jumps между LOD (PR #47, reverted)
- **Coverage upgrade to merged** → меняет transfer mode → другие UV2 позиции (PR #47, disabled)
- **Fragment merge sub-grouping по нормалям** → POST-DEDUP DUPLICATE (PR #47, reverted)
- **Centroid matching вместо normal** → 254→380 overlaps (PR #47, reverted)
- **Additive normal penalty** → перевешивает distance для мелких шелов (replaced в PR #51)
- **Per-shell UV0 пороги для merge-detect** → ложные срабатывания (PR #29, #30 — closed)
- **Shape penalty (scale, shear, анизотропия)** для xform vs interp → усложнение без улучшения (PR #34 — closed)
- **Normal-filter fallback с distance порогом** → ломает partition path (PR #28 — closed)
- **Pre-repack UV0 offset** → xatlas игнорирует позицию, только форма (PR #58)
- **Bbox-only overlap detection** → пропускает идентичные позиции SymSplit (PR #58)

## Что работает

- **Clamped barycentrics** > affine mapping — стабильно по конструкции
- **Multiplicative normal penalty** > additive — масштабируется с distance (PR #51)
- **Metadata (symSplitSide)** > алгоритмическое угадывание — 1 int per shell дешевле 5 ревертов
- **Post-hoc iterative fixing** > pre-processing — SymSplit overlap shifting
- **Non-merged приоритет в dedup** — merged shells используют 3D voting, им не нужен specific source
- **Dual overlap detection** (centroid proximity + bbox ratio) — ловит оба типа overlap

## Известные ограничения

1. **Phase 2b dedup** — хрупкая N² логика, iterative rematch может зацикливаться
2. **StripParameterization PCA** — lambda2 может → 0/NaN на вырожденных данных
3. **Пороги не масштабируются** — UV_NEAR, POS_FAR фиксированы, ломаются на нестандартных mesh
4. **Coverage check отключён** — нужен, но при включении меняет transfer mode → UV2 jumps
5. **FindBestSourceShell** — O(N³) worst case без кэширования

## Эксперимент 2026-04-14 — SymSplit shell-to-shell matching в SplitWithParams

- **Проблема:** эвристика `bestShell` (largest overlap shell) в `SplitWithParams` выбирала самый большой overlap shell, из-за чего на LOD2 с несколькими похожими shell split мог применяться не к ожидаемому shell.
- **Изменение:** добавлен явный descriptor-based идентификатор shell в `SplitParams` (signature + UV centroid/size + faceCount + sourceShellId), запись id на source в `Split(mesh, shells, out outParams)` и поиск target shell по exact signature.
- **Fallback:** если exact signature не найден, применяется nearest descriptor distance с `UvtLog.Warn`.
- **Ожидание/проверка:** сценарий «1 source shell → несколько похожих target shells на LOD2» теперь стабильно берёт shell по descriptor id, а не по количеству face.

### Дополнение (2026-04-14, round 2)
- **Расширение состояния source shell:** в `SplitParams` дополнительно сохраняются `descriptor.stableHash`, `uv0Area`, `boundaryLength`, `worldCentroid`, `worldNormal`, `sourceMirrored`, `sourceGroupId`.
- **Связь между LOD:** matching теперь учитывает `descriptorHash` и `groupId` как первичную связь shell→shell/группа→группа, а затем distance fallback.
- **Фикс бинарного кейса:** параметры теперь пишутся по исходным shell (`symSplitSide == 1`), а не по добавленным shell, чтобы не терять связь с source.

## Эксперимент 2026-04-15 — Полные и воспроизводимые параметры SymSplit в `Split(..., out outParams)`

- **Проблема:** бинарный этап запускался только если `totalSplit == 0`, из-за чего shell без N-fold могли остаться без binary split, а логи/параметры были неполными.
- **Изменение 1 (pipeline):** этапы разнесены явно: `Detect+Apply N-fold` → `Detect+Apply Binary` только по shell, не обработанным N-fold.
- **Изменение 2 (threshold):** для binary split записывается фактический `splitThreshold` из midpoint-votes (без принудительного `0f` при малом числе голосов).
- **Изменение 3 (params):** `SplitParams` добавляется для каждого реально применённого split (N-fold и binary) с сохранением source descriptor state.
- **Изменение 4 (диагностика):** итоговый лог теперь печатает breakdown по параметрам: `total`, `N-fold`, `binary`.
- **Ожидание/проверка:** воспроизведение split-паттерна на target LOD детерминированно при смешанном наборе shell (часть N-fold, часть binary).

### Дополнение (2026-04-15, round 2)
- **Логи этапов:** добавлены явные служебные логи старта этапов `Stage 1/2: Detect+Apply N-fold` и `Stage 2/2: Detect+Apply binary on remaining`.
- **Итоговая диагностика:** итоговый лог `Split params` дополнен `applied splits total`, чтобы сверять число реально применённых split с числом сериализованных `SplitParams`.

## Эксперимент 2026-04-15 — Adaptive `UV_NEAR/POS_FAR` для shell matching (Round 3, decision protocol)

- **Статус:** proposal / A-B validation against legacy (до включения по умолчанию).

### 1) Гипотеза

Фиксированные пороги `UV_NEAR/POS_FAR` хуже переносятся между shell разного масштаба.
Ожидаемые улучшения от adaptive-порогов:
- **Symmetry shell:** меньше ошибочных пар left/right при небольшом drift UV/позиции после split/repack.
- **LOD2+ с похожими shell:** выше точность выбора source shell среди близких кандидатов (одинаковый class/group, но разный размер).

### 2) Формула / эвристика adaptive-порогов

Для каждого source shell считаются признаки масштаба:
- `uvArea` — площадь в UV0;
- `boundaryLength` — длина границы в UV0;
- `uvDiag` — диагональ UV0 AABB;
- `posDiag` — диагональ world/object AABB.

Нормировка в пределах текущей группы (устойчиво к outlier через медиану):
- `sUv = clamp(uvDiag / medianUvDiag, 0.5, 2.0)`
- `sPos = clamp(posDiag / medianPosDiag, 0.5, 2.0)`

Расчёт порогов:
- `UV_NEAR_adaptive = UV_NEAR_legacy * lerp(0.85, 1.35, (sUv - 0.5) / 1.5)`
- `POS_FAR_adaptive = POS_FAR_legacy * lerp(0.80, 1.40, (sPos - 0.5) / 1.5)`

Стабилизаторы:
- глобальный clamp: `UV_NEAR ∈ [0.75x, 1.50x]`, `POS_FAR ∈ [0.70x, 1.60x]` от legacy;
- micro-shell guard: если `uvArea < P10`, применить `UV_NEAR *= 0.9`;
- thin-shell guard: если `boundaryLength / sqrt(uvArea) > P90`, не расширять `UV_NEAR` выше `1.15x` legacy.

### 3) Тестовый набор и метрики vs legacy

**Сцены/модели (обязательный минимум):**
1. Симметричный prop (эталон left/right shell).
2. Playground LODGroup (сложный mixed-кейс пакета).
3. LOD-цепочка с 3+ уровнями, где LOD2/LOD3 содержит похожие shell-кандидаты.
4. Stress-кейс с мелкими fragment shell после dedup/merge.

**Протокол:**
- A/B: `legacy` vs `adaptive` на одинаковом входе;
- 10 повторов на кейс (проверка детерминизма);
- фиксировать seed/порядок загрузки для воспроизводимости.

**Метрики:**
- `correct_match_%` — доля shell с ожидаемым source shell id/group id;
- `fallback_count` — число переходов на descriptor-distance fallback;
- `overlap_count` — финальные UV2 overlaps после post-hoc fixing;
- `rerun_stability_%` — совпадение mapping hash между 10 прогонами;
- `matching_time_ms` — среднее время этапа shell matching.

### 4) Stop/Go критерии

**GO (adaptive становится default), если одновременно:**
- `correct_match_%` на symmetry-кейсе не хуже legacy, и минимум `+3%` на LOD2+ похожих shell;
- `fallback_count` не растёт более чем на `+10%` относительно legacy;
- `overlap_count` не выше legacy на всех эталонных сценах;
- `rerun_stability_% >= 99.5%`;
- `matching_time_ms` рост не более `20%`.

**STOP (оставляем/возвращаем legacy), если выполняется любой пункт:**
- деградация `correct_match_%` на symmetry-кейсе более чем на `1%`;
- рост `overlap_count` хотя бы на одной эталонной сцене;
- `rerun_stability_% < 99%` или зафиксирован недетерминизм выбора target shell;
- рост `matching_time_ms > 20%` без подтверждённого quality-win.

**Решение по умолчанию:**
- до выполнения GO-критериев adaptive держать за feature-flag / экспериментальный режим;
- после 2 последовательных прогонов полного набора без регрессий — переводить в default.

---

## Batch 8-tasks (v0.15.47, 2026-04-14)

### Выполнено

1. **Diagnostic logging** — overlap relocator, FBX export, repack pipeline
   - Per-pair shift axis/magnitude/ratio в `FixOverlappingUv2Shells`
   - Rescale UV2 logging
   - FBX export: pruned children, collision count, material trim logging

2. **CountAabbOverlaps metric** (`UvShellExtractor.CountAabbOverlaps`)
   - O(N²) подсчёт пар с bbox overlap > threshold
   - Логируется pre-repack для каждого mesh

3. **SymSplit adaptive thresholds** (`SymmetrySplitShells.cs`)
   - `POS_FAR` = meshDiagonal * 10% (floor 0.1)
   - `UV_NEAR` = shellUvDiagonal * 5% (floor 0.005)
   - Grid search radius масштабируется с uvNear
   - **Требует тестирования на WateringCan и Playground**

4. **ShellTopology iteration cap** (`GroupedShellTransfer.EnforceShellTopologyOnUv2`)
   - Увеличен с 3 до 5 итераций
   - Per-iteration convergence logging
   - Warning если cap достигнут с fixable vertices

5. **Free-space relocator** (`XatlasRepack.RelocateToFreeSpace`)
   - 128x128 occupancy grid из non-overlapping shell AABBs
   - Поиск свободного прямоугольника для каждого overlapping shell
   - Заменяет Phase 2 brute-force all-pairs shift
   - **Требует тестирования: может ли atlas utilization улучшиться?**

6. **N-fold rotational symmetry detection** (diagnostic only)
   - PCA rotation axis detection
   - UV0 layer counting via grid sampling
   - Логирует обнаруженную N-fold symmetry
   - **Не сплитит — только диагностика. Сплит в отдельном PR**

### Не протестировано (требует Unity)

- Все изменения требуют тестирования в Unity Editor
- Порядок тестирования: простая модель → WateringCan → Carousel → Playground
- Если SymSplit adaptive thresholds ломают существующие модели → revert к fixed values
- Если free-space relocator хуже axis-shift → revert к Phase 2 all-pairs

---

## FBX Export & Collision — Known Issues & Constraints

> Обновлено: 2026-04-09

### AssetPostprocessor вызывает массовый реимпорт
- Наличие `OnPreprocessModel` / `OnPostprocessModel` в пакете заставляет Unity реимпортировать ВСЕ модели при установке.
- На больших проектах (тысячи FBX) это ломает collision meshes (0 вершин).
- **Решение**: `OnPostprocessModel` always compiled; controlled at runtime by `PostprocessorDefineManager.IsEnabled()` (EditorPrefs toggle). `OnPreprocessModel` replaced with static `PrepareImportSettings()`. The package is passive on install — postprocessor early-returns when sidecar mode is off and no transient replay is armed.

### Collision mesh (_COL) — нормали обязательны для FBX Exporter
- Unity FBX Exporter (`ModelExporter.ExportObjects`) не может корректно записать mesh без нормалей → 0 вершин после реимпорта.
- **Решение**: `RecalculateNormals()` перед экспортом. Collision mesh в FBX хранит Position + Normal + Tangent.
- Tangent-ы добавляет FBX Importer при реимпорте — безвредно, MeshCollider их игнорирует.
- Убрать нормали/tangent-ы без поломки экспорта нельзя (ограничение Unity FBX Exporter).

### Collision mesh — isReadable = false
- FBX sub-asset meshes по умолчанию не readable.
- `Object.Instantiate(mesh)` НЕ гарантирует readable копию во всех версиях Unity.
- **Решение**: перед экспортом временно включается `isReadable = true` на ModelImporter, с bypass для постпроцессора. Для overwrite пути `.meta` восстанавливается из backup.

### Sidecar collision entries — не удалять при FBX overwrite
- Старый код удалял весь sidecar (включая collision entries) после overwrite.
- При повторном экспорте collision meshes были недоступны (non-readable FBX sub-assets).
- **Решение**: `SidecarStore.ClearUv2Entries()` — удаляет только UV2 entries, сохраняет collision entries.

### Convex hull triangle indices — глобальный offset
- `SaveToSidecar()` хранит triangle indices как flattened array. Для multi-hull convex decomposition индексы должны быть rebased к глобальному vertex offset.
- Без rebasing: hull 1+ получает отрицательные индексы → сломанный mesh.

### Import settings (weldVertices и т.д.) безопасно оставлять
- `PrepareImportSettings()` отключает `weldVertices`, `meshCompression`, `meshOptimizationFlags` для корректной работы UV2 remap.
- Эти настройки сохраняются в `.meta` и **не ломают mesh-и** — просто отключают minor оптимизации.
- НЕ нужно восстанавливать после экспорта. Нюк-кнопка НЕ трогает `.meta`.

### AO данные в UV каналах — PreserveUvChannels
- AO записывается в `originalMesh` (рабочая копия), но экспорт берёт `resultMesh` (repacked/transferred).
- `PreserveUvChannels()` копирует UV каналы из source mesh если export mesh их не имеет.
- **Важно**: копировать из ОБОИХ `fbxMesh` (базовые UV) И `originalMesh` (AO и другие модификации).

### Cleanup — опасные операции
- `FixColliders()` → `mesh.Clear()` стирает ВСЕ атрибуты. Не стрипать если mesh shared с Renderer.
- `FixMeshStripUvs()` — vertex colors `(0,0,0,0)` может быть валидное AO (полная окклюзия). Авто-стрип colors убран.
- `SaveAndReimport()` в cleanup — добавлять `bypassPaths` чтобы постпроцессор не вмешался.

---

## Эксперимент 2026-05-13 — Pre-pack snap к integer atlas pixels (отклонено)

**Гипотеза:** xatlas `PackCharts` применяет unconditional per-chart `ceil(extents)` rescale (xatlas.cpp:8345-8362) — sub-pixel-thin шеллы амплифицируются и ломают uniform density. Если pre-snap'ить UV extents per-shell к integer pixel grid до xatlas, ceil() становится no-op'ом и density сохраняется без форка xatlas.

**Что попробовали (5 коммитов, все ревёрнуты):**
1. `SnapShellsToIntegerPixels(uvFlat, shells, tpu)` — per-shell scale вокруг центроида к ceil(extent×tpu)/tpu.
2. tpu = `effectiveTpu = internalRes × sqrt(coverage)`.
3. Добавление `sqrt(s/p)` фактора (ошибочно — для UvMesh xatlas.cpp:8255 хардкодит `surfaceArea = parametricArea`, т.е. `s/p = 1`).
4. Force `rotateCharts = 0` чтобы snap-grid не сбивалась PCA-вращением.
5. Force `resolution = 0` чтобы избежать xatlas's `maxChartSize` clamp (xatlas.cpp:8363-8385).
6. Перестановка `snap` после `PerturbOverlapShellsUv0` (perturb рескейлил шеллы вокруг чужих центроидов и сбивал snap).

**Результаты на Carousel (149 шеллов, 5 overlap групп, max 92 в одной):**

| Этап | `postAssign maxRatio` (density) | `postCorrection maxRatio` |
|---|---|---|
| Без snap (только Normalize + PostPackCorrection) | ~14× | ~2.95× |
| Snap к tpu (исходник) | 23.11× | 3.76× |
| + sqrt(s/p) factor (wrong для UvMesh) | 23.11× | 4.19× |
| + resolution=0, rotateCharts=0 | 23.11× | 4.06× |
| + snap после perturb (вместо до) | 20.22× | 4.06× |

**Вывод:** snap не работает и делает чуть хуже. Причины математически:
- Для anisotropic shell после snap (sx ≠ sy) xatlas's per-chart scale = `1/sqrt(sx × sy)` (потому что parametricArea меняется на `sx × sy`) — частично откатывает наш snap.
- post-xatlas pixel extent для оси x = `original_x × sqrt(sx/sy)` ≠ integer.
- Isotropic snap (sx = sy = s) полностью undone xatlas (scale = 1/s).
- Единственный способ полностью устранить Stage B amplification — форк xatlas или собственный rect-packer.

**Что оставлено:** `TexelDensityNormalizer.Normalize` (uniform au/a3 = const в UV0) + `PostPackDensityCorrection` (shrink-only post-xatlas). Дает стабильный ~3× density spread на Carousel — лучший достижимый без форка/собственного pack'а.

**Файлы удалены/откачены:** `SnapShellsToIntegerPixels`, `ComputeEffectiveTpu` в `XatlasRepack.cs`, `RepackOptions.snapShellsToIntegerPixels`, `UvToolContext.SnapShellsToIntegerPixels`, UI toggle, force `rotateCharts=0`/`resolution=0` ветки в pack call.

**Что НЕ пробовать снова:**
- Per-shell snap к integer pixel grid в любом виде — xatlas's per-chart scale rebuild параметрической площади после snap всё равно ломает grid.
- "Pre-multiply UV by F в pixel space" — эквивалентно snap по математике (xatlas в обоих случаях пересчитает `sqrt(s/p) × tpu` от новой UV-area и обнулит наш масштаб).
- Передача `texelsPerUnit > 0` с `resolution > 0` — триггерит maxChartSize clamp.

**Что МОЖЕТ помочь (не пробовали):**
- Передавать xatlas **готовый layout** через `xatlasAddMesh` с явными chart definitions, обходя его pack-stage rescale целиком.
- Свой 2D rect-packer на C# поверх Normalize-выровненных шеллов.

## Эксперимент 2026-05-13 — Density spread 14× → 1.17× без форка (commit a218a2b)

**Контекст:** после отката pre-pack snap'а (~5 коммитов) вернулись к чистому `Normalize + xatlas + PostPackCorrection`. Density spread держался на ~3× postCorrection, ~14× pre-correction. Цель — закрыть его не форком.

**Что сработало (в комбинации):**
1. **`UvToolContext.InternalOversample = 1 → 4`** (плюс `RepackOptions.Default.internalOversample = 4`). xatlas pack runs at 1024×1024 internal для пользовательских 256. Sub-pixel шеллы исчезают: shell с UV-extent 0.001 при tpu=909 даёт ≈0.91 px = amp 1.1×, не 4×.
2. **`rotateChartsToAxis = false`** в `RepackOptions.Default`. PCA-rotation перед extents сжимала тонкие шеллы и усиливала `ceil()` amp. Для repack existing UVs (UvMesh путь) она бесполезна. `rotateCharts = true` (90° placement) остаётся.
3. **Удаление `PerturbOverlapShellsUv0`** из обоих pack путей. Это был **главный** убийца: для AddUvMesh xatlas НЕ дедупит charts по UV-сходству — он сегментирует faces по `faceMaterial` (= `shellID`) плюс colocal-UV walk через `vertexToChartMap` (xatlas.cpp:6228-6275). Distinct shellID всегда → distinct charts. Perturb scale `1 + g × strength` cumulative по индексу в группе раздувал sumUV в **~97×** на overlap-группе из 92 шеллов (Carousel), что обрушивало xatlas auto-tpu со 256 до ~104 и кидало все шеллы в sub-pixel regime.
4. **Диагностика `[DensityRisk:prePack]`** в `XatlasRepack.LogStageBRisk` — предсказывает per-shell Stage B amplification (`ceil(extent_px)/extent_px` per axis × per axis) до xatlas. Использует тот же `tpu = sqrt(internalRes² × 0.75 / sumUv)` что xatlas считает внутри. Логирует `subPixel count`, `boost>1.5× count`, `boost>3× count`, top-5 worst шеллов. Точная корреляция: predicted `areaBoost=1.34×` ↔ фактический `postAssign maxRatio=1.27×`.

**Результат на Carousel (149 шеллов, 5 overlap групп, max group 92):**

| Метрика | До | После |
|---|---|---|
| Sub-pixel шеллы | 38/149 | 0/149 |
| `[postAssign] maxRatio` | 20-23× | **1.27×** |
| `[postCorrection] maxRatio` | 3-4× | **1.17×** |
| Шеллов внутри ±10% mean | 10/149 | **149/149** |
| Atlas utilization | 28-34% | **55%** |

**Не пробовать снова:**
- `PerturbOverlapShellsUv0` для UvMesh пути — xatlas не дедупит, perturb только ломает sumUV.
- Per-shell pre-pack snap — xatlas пересчитает per-chart scale от изменённой parametricArea и отменит snap (см. предыдущий эксперимент).
- `rotateChartsToAxis = true` для repack existing UVs — мутирует extents.

## Эксперимент 2026-05-13 — Oversample heuristic pack + atlas-scaled UV2 tolerances

**Контекст:** после `a218a2b` default `internalOversample = 4` сохранил density spread, но поднял внутренний xatlas pack с 256² до 1024². Старый preflight отключал brute force только по `shellCount × internalRes² > 500M`; Carousel-кейс 149 × 1024² ≈ 156M оставался ниже budget, хотя wall-time стал ощутимо хуже. В transfer path часть UV2 tolerances оставалась в normalized-space константах (`0.005`, `0.01`), что при resolved atlas 1389×1360 превращало ~1.3px старого допуска в ~6.8px.

**Изменение 1 (repack):**
- `XatlasRepack.ResolvePackBruteForce()` теперь отключает native `bruteForce` при `internalOversample > 1`, даже если stored UI preference включён.
- Старый safety budget остаётся для `internalOversample = 1`; heuristic safety budget по-прежнему запрещает огромные packs.
- UI делает `Brute force pack` недоступным при oversample выше 1× и явно показывает effective packer = heuristic.

**Изменение 2 (transfer):**
- `RepackResult.atlasWidth/atlasHeight` сохраняются в `MeshEntry.repackedAtlasWidth/repackedAtlasHeight`.
- `GroupedShellTransfer.Transfer()` принимает resolved source atlas size и переводит UV2 pixel margins через `pixels / min(atlasW, atlasH)`.
- Legacy fallback остаётся прежним (`0.005`, `0.01`) для source meshes с existing UV2 или неизвестным atlas size.
- Full pipeline теперь явно пропускает transfer/auto-tune, если нет включённых target LOD meshes, вместо трёх source-only repack попыток с `coverage=0%`.

**Проверка:**
- EditMode red/green: `PackPreflight_DisablesBruteForce_WhenInternalOversampleIsAboveOne`.
- EditMode red/green: `BruteForceOption_IsUnavailable_WhenInternalOversampleIsAboveOne`.
- EditMode red/green: `TransferTargetDetection_IgnoresSourceOnlySelection`.
- EditMode red/green: `Uv2PixelMargin_ScalesFromResolvedAtlasSize`.
- Full model benchmark (Carousel/Playground/WateringCan) в этом checkout не прогнан: тестовые FBX/`BenchmarkReports/` отсутствуют в репозитории. Нужен ручной Unity прогон на suite для финального сравнения `repackMs`, `density spread`, `overlapShellPairs`, `invertedCount`, `texelDensityBadCount`.

## Эксперимент 2026-06-03 — Stage D cascade-threshold sweep (4 кейса × 9 ячеек)

**Контекст:** Plan v2 Stage D (cascade group matching deep→fine) родил пороги `cascadeMatchFrac` × `cascadeMinHits`. Чтобы найти knee, прогнали sweep `{0.35,0.50,0.65} × {2,4,8}` на 4 моделях (Gazebo/Carousel/Playground/WoodenBox01). Артефакты — `bench_2026-06-03_00-01-29-061/{case}/hier/stage_d_sweep.csv` + `lod{N}_groups_mf*_mh*.png`.

**Что подтвердилось:**
- Каскадная идея валидна: крупные lighting-домены держат цвет (= один groupId) через все LOD'ы. WoodenBox: пол/задняя стена/правая стена/рама стабильны LOD3→LOD0. Carousel: 6 пирогов канопе и скамьи идентичны LOD2→LOD0 даже при final groupCount=922.
- `missed=0` на каждом переходе во всех кейсах. Проекция здорова, `overlayDistNorm=0.03` не зажат.
- Каскад идёт deepest-first, `reused=0` — родитель всегда резолвится до того, как finer спросит про него.

**Что НЕ работает — главные находки:**
1. **Пороги почти не влияют на качество доменов.** Визуальная сетка 3×3 на Carousel LOD0 идентична на крупных поверхностях во всех 9 ячейках. Разница 808↔1198 групп — целиком в мелких шеллах (тонкая рама, проволока, кромка). Тюнить mf/mh ради качества доменов смысла мало.
2. **Взрыв групп идёт НЕ от плохого матчинга, а от пролиферации микро-шеллов в Stage C.** Carousel LOD0 = 773 raw shells ≈ 6 крупных кусков канопе + ~767 тонких деталей. Поэтому 269→922, Playground 318→1664. И `skipAreaFrac`/`skipMaxFaceCount` тогда были объявлены в `Options.Default`, но **нигде не применялись**.
3. **`minHits` работал контр-продуктивно.** Это был доминирующий рычаг (Carousel LOD1→0 fresh при mh=2/4/8: 421/467/618). Логика «мало хитов → не доверяем голосу → fresh» наказывала именно те крошечные шеллы, которым отдельный домен нужен в последнюю очередь.
4. **`groupCount` — обманчивая метрика.** Она зависит от шума микро-шеллов, не от качества доменов. Минимизировать её = минимизировать фрагментацию проволоки.

**Изменение:** Stage D получил **tiny-shell merge ветку** (commit на бранче `claude/fix-transfer-bugs-KYVQD`):
- finer shell с `totalArea ≤ opts.skipAreaFrac × totalFineArea` И `faceCount ≤ opts.skipMaxFaceCount` force-join'ится на доминантного родителя независимо от matchedFrac/minHits, если bestProxy резолвится.
- Tiny shell без матча (`bestProxy<0` — деталь которой действительно нет на deeper LOD) всё ещё открывает fresh, но засчитывается в отдельный счётчик `tinyOrphan` для видимости. Topological-neighbour fallback для этого кейса не делаем — отложен до данных, показывающих что он нужен.
- `CascadeStat` расширен: `tinyJoined`, `tinyOrphan`. CSV свипа добавляет 2 колонки. Лог Stage D печатает их.

**НЕ сделано / открытые вопросы:**
- Scored auto-winner свипа не строим: до Stage E (final pack + per-LOD UV2 + lightmap-defect счётчики трансфера) нет объективного скаляра для оптимизации `(matchFrac, minHits, skipAreaFrac, skipMaxFaceCount)`. Свип остаётся сравнительным (PNG + CSV под глаза).
- Не нормализовали пороги по `meshDiag`: knee может смещаться между кейсами. Подтверждено в свипе для Playground (LOD3→2 join только 25% против 75% на LOD1→0) — но это геометрическая реальность (LOD3 беднее деталью), не порог.
- Default `skipAreaFrac=0.001`/`skipMaxFaceCount=4` оставлен как есть — ожидаем повторного свипа после tiny-merge, теперь уже по `tinyJoined`/`tinyOrphan`, чтобы калибровать.

**Проверка:**
- Свип-прогон 4 кейса × 9 ячеек завершился без ошибок, артефакты на месте.
- Повторный свип после tiny-merge ещё не делался — TODO следующим шагом, на тех же 4 кейсах, чтобы померить просадку `fresh` и убедиться что `tinyOrphan` мал.

## Эксперимент 2026-06-03 (продолжение) — повторный свип ПОСЛЕ tiny-merge

**Артефакты:** `bench_2026-06-03_01-02-41-045/{case}/hier/stage_d_sweep.csv` (+ per-cell PNG; это прогон до suppress-фикса). Все 4 CSV содержат заполненные `tinyJoined`/`tinyOrphan` → tiny-merge активен.

**Результат на default-ячейке (mf0.50 / mh4), fresh суммирован по переходам:**

| Кейс | seed | groupCount | fresh | tinyJoined | tinyOrphan | orph % от fresh |
|---|---|---|---|---|---|---|
| Gazebo | 138 | 222 | 84 | 59 | 61 | 73% |
| Carousel | 269 | 818 | 549 | 104 | 468 | **85%** |
| Playground | 318 | 1255 | 937 | 409 | 684 | 73% |
| WoodenBox01 | 6 | 105 | 99 | 66 | 97 | **98%** |

**Что подтвердилось:**
1. **tiny-merge делает свою работу.** `tinyJoined` поглощает штраф minHits: 59/104/409/66 шеллов, которые иначе ушли бы в fresh, теперь подсасываются к родителю. groupCount просел против pre-merge свипа (Carousel 922→818, Playground 1664→1255, Gazebo 281→222, WoodenBox 171→105).
2. **Каскад по-прежнему держит крупные домены.** Визуал `lod0_groups.png`: Carousel — 6 чистых секторов канопе + когерентные скамьи; WoodenBox — пол/стены схлопнулись в 3 цвета. `missed=0` везде.

**Что НЕ работает — решающая находка:**
3. **73–98% всех fresh-групп = `tinyOrphan`** — крошечные шеллы (area ≤ 0.001×total И faceCount ≤ 4) у которых `bestProxy < 0`, т.е. на deeper LOD геометрии под них вообще нет. tiny-merge их не трогает (force-join требует резолвящегося родителя), поэтому каждый открывает свой lighting-домен. Это и есть оставшийся источник взрыва групп — тонкий обод, трубки ножек, кромки рамы (визуально: разноцветное крошево по ободу Carousel и по рамам WoodenBox).
4. **Порог тут бессилен — это доказано данными, не на глаз.** `tinyOrphan` на финишном переходе LOD→0 имеет РОВНО ОДНО значение через все 9 ячеек: Gazebo=19, Carousel=378, Playground=83, WoodenBox=86. Он threshold-invariant by construction (`bestProxy<0`), поэтому никакой mf/mh не уберёт доминирующую часть взрыва.
5. **WoodenBox — чистейшая демонстрация:** seed всего 6 групп, финал 105, и 97 из 99 fresh — tinyOrphan. Весь его group-count это orphan-крошево на LOD0.

**Вывод / следующий шаг (ранее отложенный — теперь данные требуют его):** нужен **topological-neighbour fallback** для tinyOrphan. Раньше в коде стоял комментарий «defer until the data shows it's needed» — данные показали: на финишных LOD'ах orphan'ы дают 85–98% fresh. План: построить shell-shell adjacency на finer LOD (по общим рёбрам `canonicalTris`), и tinyOrphan вливать в соседний шелл с наибольшей общей границей, наследуя его groupId, вместо открытия fresh-группы. Открытый вопрос — что делать с orphan'ом, у которого ВСЕ соседи тоже tinyOrphan (цепочка крошечных шеллов): либо chain-resolve до первого не-tiny, либо слить такой кластер в один общий домен.

**НЕ сделано:**
- Topological fallback ещё не реализован — отложен (см. ниже: сначала Stage E даёт объективную метрику).
- Defaults `skipAreaFrac=0.001`/`skipMaxFaceCount=4` не трогали; калибровать уже по метрикам Stage E, а не по `tinyOrphan`.

## Эксперимент 2026-06-03 (Stage E) — старт пакинга домен-атласа, слайс E1

**Решение:** вместо tinyOrphan-fallback идём в Stage E. Обоснование: `groupCount`/`tinyOrphan` — это 3D-сегментация без единой UV-координаты, объективной метрики нет. Только Stage E даёт 2D-атлас → overlap/density/inverted. И вероятно orphan-крошево в атласе займёт пренебрежимо мало — решим это уже по метрикам.

**Нарезка (один концерн = один коммит):**
- **E1 (этот коммит):** `PackDomainCharts` — для каждой lighting-группы её canonical-шелл проецируется планарно (`basisU/V`, `extentU/V` из Stage C) в локальный [0,1], скармливается в `xatlasAddUvMesh` с `faceMaterial = groupId` (границы чартов по группам), `ComputeCharts`+`PackCharts` раскладывают. Выход: `r.domainAtlasRects[groupId]` (общий layout домена) + `domains_atlas.png`. Без записи мешей.
- **E2:** для каждого LOD member-шеллы проецируются в rect своей группы → `finalUv2/finalTris/finalSourceVertexIdx` → `BuildFinalMeshes` (Stage F готов) → `lodN_final_uv2.png`.
- **E3:** метрики на атласе (overlap-пары / inverted / texel density) → CSV + скаляр для пере-свипа порогов.

**Технические находки при реализации E1:**
- `xatlasAddUvMesh → ComputeCharts → PackCharts` — рабочая последовательность в этой кодовой базе (так делает `XatlasRepack.RepackSingle`); `ComputeCharts` на UV-меше НЕ пере-развёртывает, держит наши UV, а `faceMaterial` задаёт границы чартов.
- Выход `xatlasGetOutputVertexData` уже нормирован в [0,1] в этой нативной сборке — проверено по `proxy_uv2_auto.png` (читает выход напрямую, заполняет 0-1 box). Комментарий «atlas-pixel space» в `XatlasRepack.cs` устарел.

**Проверка:** Unity-компиляция в этом окружении недоступна (нет toolchain'а; тесты/FBX/бенч — ручной прогон). Сделана статическая сверка сигнатур (`xatlasAddUvMesh`/`PackCharts`/`GetOutputVertexData`), полей `Shell3D`/`Options`, баланс скобок. Прогон бенча на 4 кейсах + визуальная проверка `domains_atlas.png` — следующий шаг (ручной, в Unity).

### Результаты E1 (bench_2026-06-03_01-48-52-098, 4 кейса)

`domains_atlas.png` сгенерился во всех кейсах, Stage E отработал.

**Что ✅ работает:**
- Пакинг корректен на всех 4 кейсах: UV в [0,1], атлас плотно заполнен, без грубых меж-чартовых наложений. Data-model (groups → canonical charts → packed rects) валидирован end-to-end.
- Крупные lighting-домены = аккуратные прямоугольные чарты (Gazebo — почти идеальная сетка квадов; WoodenBox панели; Carousel секторы канопе; Playground платформы).
- Orphan-крошево, хоть его сотни (Carousel ~468), индивидуально занимает крошечную площадь — крупные домены доминируют по площади атласа. Это подтверждает, что отложить tinyOrphan-fallback было правильно: в атласе оно дешёвое.

**Что ⚠️ вскрылось — главная находка E1: фолдинг кривых шеллов.**
- Шеллы, которые **заворачиваются** (цилиндры, кольца, трубы, дуги: обод Carousel, балясины/арки Gazebo, трубы горок Playground), при планарной проекции на ОДНУ плоскость складываются сами в себя. Визуально: синусоиды (∿∿∿), плотная радужная вертикальная штриховка, «бабочки»-песочные часы, круглые розетки, C-образные завитки.
- **Корень:** `dominantNormal` = нормируемая area-weighted сумма нормалей граней (`ExtractShells`, ~813). У заворачивающегося шелла противоположные нормали взаимогасятся → `dominantNormal ≈ 0` → `ComputePlaneBasis` даёт мусорный базис → проекция вырождается/складывается. Такой чарт = внутренние наложения UV → запёкся бы мусорный лайтмап.
- **Доля невелика** и это тонкий кривой trim (по площади ≪ плоских доменов): Gazebo ~5-6 дефектных из ~280, Carousel — весь обод (заметно больше), Playground — трубы/перекладины по краю. Многие из них — те же tinyOrphan.
- **Метрика детекции (дешёвая, на этапе extraction):** `coherence = |accumNormal| / totalArea` — ≈1 для плоского шелла, →0 для заворачивающегося. Порог отделяет developable-патчи от закрученных.

## Эксперимент 2026-06-03 (Stage E2) — собственно КАСКАД: проекция LOD'ов в rect домена

**Разбор ошибки.** E1 и попытка «стичить UV0» строили Stage E как «развернуть+упаковать каждый canonical-шелл по отдельности» и спорили про параметризацию (planar vs UV0 vs фолдинг). Это **игнорировало весь смысл каскада**. Каскад — про КРОСС-LOD согласованность:
- canonical-шелл группы = самый глубокий член = тот, что **не нашёл мэтч** → **перепаковывается** (получает rect в атласе);
- **все остальные члены на всех LOD проецируются в ТОТ ЖЕ rect** (basis/centroid/extent canonical'а) → один лайтмап валиден через все LOD;
- шелл, не нашедший мэтч на своём LOD → canonical своей fresh-группы → перепакован в свой слот.

UV0/фолдинг — побочный вопрос; параметризация canonical'а вторична, главное — проекция членов в общий rect.

**Изменение (slice E2):**
- Откатил UV0 в `PackDomainCharts` — canonical снова планарный. `rotateCharts:0` ⇒ placed rect = входной [0,1] box, масштабированный/сдвинутый, значит проекцию можно воспроизвести линейным `[0,1]→rect`, и члены лягут в совпадение с canonical'ом.
- Новый `BuildCascadedUv2`: для КАЖДОГО шелла КАЖДОГО LOD проекция верт на плоскость canonical'а его группы → local [0,1] → в `domainAtlasRects[gid]`. Пишет `finalUv2/finalTris/finalSourceVertexIdx` per LOD (без дедупа, по 3 верта на грань — Stage F копирует атрибуты по `srcIdx`).
- `lod{N}_final_uv2.png` — диагностика: один домен должен занимать одну область атласа на всех LOD.

**Проверка:** Unity-компиляция недоступна (нет toolchain'а), статическая сверка типов/сигнатур/скобок. Прогон бенча + `lod{N}_final_uv2.png` (проверить совпадение области домена через LOD) — следующий ручной шаг.

**Открыто:** фолдинг кривых canonical'ов даёт искажённую (но кросс-LOD согласованную) проекцию; barycentric-pull на меше canonical'а вместо планарной плоскости — потенциальное улучшение качества, не блокер каскада.

### Результаты E2 (bench_2026-06-03_02-59-26-442) — каскад ПОДТВЕРЖДЁН ✅

`lod{N}_final_uv2.png` сгенерились на всех LOD всех кейсов. Главная проверка — кросс-LOD согласованность — пройдена.

- **WoodenBox LOD3→LOD2→LOD0:** крупные домены (пол, стены) стоят в ОДНОЙ И ТОЙ ЖЕ области атласа на всех LOD. LOD3 = ~6 чартов в конкретных rect'ах; LOD2 = те же rect'ы, дробятся на больше суб-чартов; LOD0 = те же rect'ы заняты + сотни мелких чартов трима по остатку атласа. Домен заякорен на месте, детализация растёт внутри/вокруг — by construction (шелл группы `g` на любом LOD → `domainAtlasRects[g]`), и визуал подтверждает что багов нет.
- Один лайтмап, запечённый для домена, теперь валиден через все LOD — основная цель каскада достигнута.

**Остаточный дефект (известный, не блокер):** кривые/вырожденные canonical-шеллы дают «Union Jack» чарты с белой штриховкой (внутренние наложения от планарного фолдинга). Согласованы через LOD (одинаковое искажение), но внутри чарта UV перекрываются → этот домен запечётся с артефактом. Кандидаты на фикс: barycentric-pull на меше canonical'а, либо splitting кривых шеллов на developable-патчи.

**Следующее:** либо (E3) метрики на атласе (overlap/density/inverted) для объективной оценки, либо фикс фолдинга кривых canonical'ов. Каскадный костяк готов.

## Эксперимент 2026-06-03 (Stage E fix) — убрана дисторшн-нормировка, единый тексель

**Разбор ошибки (критичной).** Я нормировал каждый шелл в свой `[0,1]` по его `extentU/extentV`. Это (а) **искажало** непрямоугольные шеллы (длинный тонкий → растянут в квадрат) и (б) **убивало тексель-density**: огромная стена и крошечный винт оба → `[0,1]`, т.е. у мелкого текселей на единицу площади в сотни раз больше. Для лайтмапа недопустимо.

**Рецепт (от пользователя): классика → выровнять UV → идентичный тексель.** Реализовано:
- **Реальные пропорции:** canonical-шелл проецируется на свою плоскость в МИРОВЫХ единицах (`inU=dot(d,basisU)`, `inV=dot(d,basisV)`), БЕЗ нормировки-в-квадрат.
- **Идентичный тексель:** xatlas пакует с ФИКСИРОВАННЫМ `texelsPerUnit` (= `atlasRes·√(packEff/totalCanonArea)`), а не auto-fit — все чарты одной плотности.
- **Выравнивание (affine):** из placed-UV canonical'а LSQ-фитом снимается аффинное `inU→atlasU, inV→atlasV` → `r.domainPlacements[gid]`. Canonical воспроизводит своё размещение, а ВСЕ члены группы на всех LOD используют ТОТ ЖЕ affine → лежат в той же области атласа с той же плотностью. Заменило `[0,1]→rect` нормировку.

**Остаётся:** «классика» пока = планарная проекция, что для ПЛОСКИХ шеллов точно (плоскость разворачивается тривиально), но кривые canonical'ы (обод/трубы) всё ещё складываются. Полный фикс — xatlas classical unwrap кривых шеллов (Stage B `fineClassicalUv2` уже считает классику per-LOD) вместо планара. Дисторшн+тексель для плоских доменов теперь корректны.

**Проверка:** Unity-компиляция недоступна, статическая сверка типов/LSQ/единиц/скобок. Прогон бенча — следующий шаг.

## Эксперимент 2026-06-03 (Stage E fix 2) — СОХРАНЯТЬ shell, не перепроецировать

**Разбор (ещё одна моя ошибка).** Даже с реальными пропорциями я всё равно ВЫВОДИЛ UV заново через `dot(d,basis)` (планарная проекция) — т.е. уничтожал исходную развёртку шелла и складывал кривые. Правильно: **сохранять shell** — взять родную UV0 шелла и **проецировать/размещать** её, ничего не перепридумывая.

**Реализация:**
- В `PackDomainCharts` вход xatlas = **сохранённая UV0** canonical-шелла, только recenter (вычесть центроид острова) + единый масштаб `S = √(area3D/areaUV0)` (форма не трогается, лишь нормируется тексель-density: UV-площадь → 3D-площадь). Фикс `texelsPerUnit` → идентичный тексель по всем доменам.
- Affine `scaled-UV0 → atlas` снимается LSQ; в `domainPlacements[gid]` теперь `{uvc, scale, su,ou,sv,ov}`.
- В `BuildCascadedUv2` каждый шелл берёт **свою UV0**, применяет placement своей группы: `in=(uv0−uvc)·scale; uv=affine(in)`. LOD'ы домена делят UV0-раскладку → одинаковый UV0 → одинаковый тексель атласа на всех LOD. Развёртка шелла сохранена, без планарной перепроекции.

Планарный `dot(d,basis)` полностью убран из Stage E. Допущение: LOD'ы делят UV0-layout одного домена (стандартная практика). Если нет — выравнивание матчей сломается, увидим на `lod{N}_final_uv2.png`.

**Проверка:** Unity-компиляция недоступна, статическая сверка типов/границ/скобок (защита от рассинхрона faceMat↔индексы и обрезанных треугольников). Прогон — следующий шаг.

### Результаты preserve-UV0 (bench_2026-06-03_08-41-51-481) — ✅ всё сошлось

Скомпилировалось (после фикса CS0136 `fc`). Картинки по 4 кейсам:
- **Фолдинг ушёл.** `domains_atlas.png`: чарты — реальные UV0-острова с настоящими пропорциями (длинные тонкие = рейки/балясины беседки, веера = секторы канопе Carousel, квадраты = панели). Синусоид/бабочек/Union-Jack больше нет.
- **Кросс-LOD согласованность держится.** WoodenBox LOD3 = 6 крупных доменов блоком 2×3 внизу-слева; LOD0 = ТЕ ЖЕ квадраты в тех же местах + тонкий трим вокруг. Один домен → одна область атласа на всех LOD.
- **Развёртка сохранена** (UV0, не перепроецирована), **тексель единый** (S-нормировка + фикс texelsPerUnit).

Итог: рецепт «сохранять shell → проецировать → выровнять → идентичный тексель» реализован и подтверждён визуально.

**Остаточные мелочи (не блокеры):** packing ~50% (packEff=0.5, можно поднять); тонкий трим — очень тонкие полоски (реальная геометрия); Carousel плотный/шумный (сотни тонких деталей). Допущение про общий UV0-layout LOD'ов подтвердилось на тест-сьюте (домены сошлись).

## Эксперимент 2026-06-11 — Stage E3 метрики + устойчивость placement'ов (E2)

**Цель:** «рабочий надёжный вариант» — у пайплайна не было объективного скаляра качества (всё по PNG на глаз) и было два тихих способа потерять геометрию/раскладку на реальных ассетах.

**Фикс 1 (E1, LSQ degenerate axis).** Канонический чарт — идеально прямая axis-aligned полоска в UV0 → нулевая дисперсия по одной оси → знаменатель per-axis LSQ ≈ 0 → placement всей группы invalid. Теперь вырожденная ось заимствует масштаб разрешённой оси (xatlas применяет uniform scale, rotateCharts:0, флипа нет); обе оси вырождены (чарт-точка) → фолбэк на расчётный `texelsPerUnit/resolution` с якорем в среднем placed-UV.

**Фикс 2 (E2, никогда не дропать грани).** Шеллы групп без валидного placement раньше молча пропускались в `BuildCascadedUv2` → дыры в финальных мешах после Apply. Теперь они эмитятся с uv2=(0,0) (плохой бейк на этих гранях, но не потерянный треугольник), считаются (`finalUnplacedFaces`) и логируются Warn'ом.

**E3 (`ComputeStageEMetrics`)** — растр финального UV2 каждого LOD на разрешении атласа (texel-centre ownership):
- `overlapTexels`/`overlapShellPairs` — тексели, на которые претендуют 2+ треугольника, не являющиеся одной гранью и не seam-adjacent внутри одного шелла (общий source-вертекс или совпадающая UV-вершина в пределах 0.75 текселя). Кросс-шелл конфликты считаются ВСЕГДА: mirror-reuse UV0 между шеллами — ровно тот дефект, который надо ловить (у зеркальных островов все вершины совпадают — нельзя вайтлистить по совпадению вершин). Прислонившиеся острова дают ~1px линии — на порядки меньше площадных настоящих overlap'ов.
- `invertedFaces`/`degenUvFaces`/`oobVerts` — перевёрнутая намотка, нулевая UV-площадь, вершины вне [0,1].
- `tpuMean/P1/P99/Spread` — area-weighted разброс texels-per-world-unit; рецепт preserve-UV0 + фикс texelsPerUnit должен держать ~1×.
- `xLodContainedPct`/`misalignedGroups` — КОНТРАКТ КАСКАДА ИЗМЕРЯЕТСЯ, А НЕ ПРЕДПОЛАГАЕТСЯ: тексели групп, чей canonical на другом LOD, должны попадать в 3×3-дилатированный футпринт canonical-LOD той же группы. Низкий containment = ассет нарушает допущение «LOD'ы делят UV0-layout» → один бейк НЕ валиден через LOD'ы. Это главный флаг надёжности на произвольных пользовательских моделях.

**Выходы:** `stage_e_metrics.csv` (строка на LOD) + `lod{N}_overlap.png` (серый — покрыто, красный — overlap) в bench-папке `hier/`; per-LOD строки в логе; диалог Apply показывает хедлайн (overlap px / unplaced faces / misaligned domains). `stage_d_sweep.csv` получил cell-level колонки `e3OverlapTexels/e3OverlapPct/e3TpuSpreadMax/e3XLodMinPct/e3MisalignedGroups/e3UnplacedFaces` — свип порогов Stage D теперь скорируемый (минимизировать e3OverlapTexels при e3XLodMinPct близком к 100).

**Известные слепые пятна метрики (задокументированы в коде):** одиночный треугольник, сложенный ровно на своего edge-соседа, проходит как adjacent (фолды глубже одного треугольника ловятся через не-смежные пары); же-шелловые острова, разорванные в UV0 на несколько кусков, не конфликтуют (они в разных местах атласа — и это корректно).

**Проверка:** Unity-компиляция в окружении недоступна; статическая сверка типов/скобок/сигнатур. Следующий ручной шаг — бенч на 4 кейсах: ожидаем `overlapPct` ≈ 0 на WoodenBox/Gazebo, заметный на Carousel если остался mirror-reuse; `tpuSpread` ~1–1.5×; `xLodContainedPct` > 85% на всём сьюте; `unplacedFaces` = 0.

## Эксперимент 2026-08-06 — Apply UV2 после source-only repack

**Проблема:** оптимизация source-only pipeline корректно пропускала transfer, но оставляла `HasTransfer = false`. Из-за общего UI-gate результат repack нельзя было применить к FBX.

**Изменение:** Quality Report и Validation Overlay по-прежнему требуют завершённого transfer, а Apply/Reset actions теперь доступны после repack или transfer. Transfer и auto-tune для source-only workflow остаются пропущенными.

**Проверка:** EditMode-тест `ApplyUv2_IsAvailable_AfterSourceOnlyRepack` фиксирует доступность Apply при `HasRepack = true` и `HasTransfer = false`.

## 2026-10-13 — PR225 continuation: isolated model space and Kamaz FBX round trip

The placed Kamaz failed its final Reverse UV metric on LOD1 face 9374 before
reaching FBX save. Reverse preparation and final validation used renderer world
matrices while the canvas used model coordinates. A scene rotation and translation
rounded an extremely thin, valid face differently in the two paths.

- Reverse input, detached forward preparation, forward quality checks and diagnostic
  captures now share `ctx.PreviewMatrix`: compose child-local transforms directly
  up to the selected root, excluding the root and scene ancestors. Do not multiply
  a world matrix and its inverse to recover local geometry.
- Remesh, Foliage and Texture AO capture the same isolated model frame. Remesh
  closure previews, projected region areas and filtered-donor rebasing use local
  node transforms. Scene overlays still apply scene placement when drawing into
  the actual Scene view. Source transforms and FBX assets are not reset in place.
- An untouched collision mesh carrying UVs/colours no longer blocks a whole-file
  UV save. Explicit collision replacement/rebuild still strips surface channels.
- Reimport also erased nearby distinct UV1 values, with compression and importer
  welding disabled. UV0 could similarly collapse when UV1 was equal. The raw FBX
  retained the values, so a temporary-document topology edit now duplicates the
  affected control-point identities without moving any corner or UV. Per-point
  channels, edge layers, skin weights and BlendShape deltas follow these identities.
  Unsupported deformation caches refuse the temporary write before publication.
- Whole-geometry FBX replacement previously discarded nonzero-area triangles below
  a relative thickness threshold. It now removes only zero-area polygons, using a
  rebased double-precision area sum. This restores thin authored Kamaz faces.

Focused checks in `_results~/kamaz-reverse-save-20261013/`: local frames retain
thin-face coordinates under a 100 km scene offset, rotation, negative scale and
zero root scale; nested part placement remains intact. Small UV seam round trips
pass at scales 1, 0.001 and 0.00001. Captured exclusive Reverse outputs for all 15
Kamaz meshes survive whole-document write/reimport with bit-identical distinct
position/UV0/UV1 corner tuples. A skinned fixture preserves every bone influence
and BlendShape displacement after the control-point split. These are save/space
regressions, not a claim that Reverse correspondence or packing is optimal.

Final validation on the merged `0ce923b4` base:
- `final-verified/results.xml`: 891 passed, 0 failed, 25 optional fixture tests
  skipped. Includes forward/reverse UV, viewport LOD switching, Remesh hierarchy,
  closure regions, Foliage, LOD small-part selection and FBX document/channel tests.
- Both complete Kamaz workflows passed: Reverse UV with and without projected
  overlap, shared whole-document overwrite, synchronous reimport of all 15 meshes.
  Distinct position/UV0/UV1 corner tuples match exactly, triangle counts and the
  original collider are retained, and original FBX/meta bytes are unchanged.
- A selected Foliage LOD child retains sibling placement even under a zero-scale,
  rotated scene ancestor. Small-seam protection requires proximity in both UV
  channels, so ordinary widely separated UV1 seams do not duplicate control points.
- The C# compile check passes with and without `LIGHTMAP_UV_TOOL_FBX_EXPORTER`;
  metadata coverage and the undeclared-identifier check have no findings.

## 2026-10-12 — PR225 continuation: frozen forward islands, reverse cascade, fresh final padding

The exclusive reverse path now follows the requested order: run ordinary Transfer
on detached copies, freeze its whole island membership, prepare and cut only the
coarsest foundation, match complete finer islands, and repack completed ancestry
families together. The existing overlap path is a control and is unchanged.

- Correspondence uses face hits as proposals for a whole-island similarity fit.
  A partial fit can anchor the complete island; unsupported faces are extensions
  of that group. Several finer islands may share one coarser group.
- A genuinely unmatched island creates a new group and becomes a donor on the
  following step. Invalid input islands are repaired as complete components;
  correspondence is retried after repair before declaring them new.
- Coarsest O/U/C/H/T foundation cuts use existing edges. Finer islands are never
  seam-cut or subdivided. All captured model outputs have zero split source faces.
- Each group keeps precise local UV coordinates until final placement. Large
  temporary canvas offsets previously rounded tiny UV edges before packing.
- After correspondence, normalize each complete family to the requested minimum
  density, using its coarsest member as the reference. Start classic xatlas
  Repack from these families, with fresh padding in final pixel units.
- Without Fill atlas, keep the requested density. With Fill atlas, compare fresh
  native placements at common density multipliers 1/2/3/4/6/8. Every trial applies
  the configured padding anew; no packed atlas or old gutter is scaled afterward.
- Packing proxy union shards below native's face-area threshold now receive a
  local 0.01-pixel guard. They no longer force the whole family into a convex
  hull or rectangle, which previously erased rings and concavities.
- Final packing compares axis-aligned and orthogonal whole-family placements;
  failure of arbitrary-angle placement does not cancel the orthogonal trial.
- Shared vertices of physically subpixel faces can use the existing 0.01-pixel
  Float32 repair budget, without cuts or new triangles. Visible faces retain the
  absolute stretch limit. Every complete family stays connected and its final
  motion residual is independently checked against that budget.
- Native's actual canvas extent is retained, as in ordinary Repack. Rounding it
  to the next power of two previously added a blank quadrant after dense packing.
- Disconnected families are not stitched on the basis of incidental old UV
  coincidence. Geometry, overlap and precision are audited before publication.

Private Unity comparison: `_results~/reverse-frozen-cascade-20261012/models-11`.
All three models completed ordinary / new exclusive / old overlap pipelines.
Settings: minimum 32 tex/m, Fill atlas on, final padding 2 px.

| Model | Final families | Chosen tex/m | Atlas | LOD0 bbox fill | LOD0 stretch P95 |
|---|---:|---:|---:|---:|---:|
| Cafe_Table_A_01 | 160 | 256 | 832 | 49.8% | 1.210 |
| Modern_Kitchen_A | 910 | 128 | 729 | 48.6% | 1.100 |
| Kamaz_Typhoon | 2606 | 256 | 4514 | 67.9% | 1.064 |

The rejected previous screenshots had bbox fill 43.6% / 36.1% / 47.5%,
respectively. Ordinary Transfer gives 39.4% for Kitchen and 57.5% for Kamaz.

Independent exported-layout audit: zero changed geometric triangles, zero
invalid/collapsed faces, zero unexpected overlaps, zero finer healthy-island
splits. All 5,122 healthy finer islands retain a common similarity transform per
island. Maximum completed-family motion residual is 0.004903 bake pixel. Ordinary
Transfer and old overlap values match the preceding published controls after
excluding the newly added, empty whole-match refusal diagnostic field.
The audit separately records whole-component repairs (82 Kitchen and 109 Kamaz
finer islands), rather than calling repaired input shapes preserved originals.

Final focused Unity regression run with a graphics device: 521 passed, 0 failed,
35 optional checks skipped (UV plus incoming main texture-packer coverage). A preceding `-nographics` run failed two lightmap
shader-readback checks; both pass with graphics enabled. After merging concurrent PR225 foliage commits through b90c26c5, the expanded
UV / Texture Packer / Hub / Foliage / FBX run passes 758 tests with 0 failures
and 36 optional skips; both FBX compilation variants pass again. The earlier full-suite
run also found a separate existing skinned Remesh preview scale failure, outside
this UV change; it is not claimed as a passing full-suite gate.

The new analytic checks cover partial anchors, multiple finer islands in one
coarse group, new intermediate donors, complete-island repair/rematch, O/U/C/H/T
foundation cuts, strict density with padding 1/4/8, fresh fixed pixel padding
when Fill atlas increases density, microscopic shared-face stability, concave
mask preservation, whole-family axis rotation, actual canvas normalization,
approximate panel correspondence, incompatible island refusal, sibling overlap
protection and best-orientation fitting of a thin mirrored island.
Both FBX compilation variants pass. `Tools~/ReverseFootprintAudit.cs` is a private
Unity driver that exports the exact native packing proxies from captured groups;
it makes convex-mask inflation inspectable separately from correspondence.

Ghost reservation investigation (same experiment, after merging main 6ca6976d):

- The two large side-panel reservations were foundation charts 5513 and 5531.
  Their six-face LOD1 children were rejected at 0.3126 seed pixels; the roof
  child (21 faces, 12.33 m²) was rejected at 0.5232 pixels from chart 5438.
  Matching used the 0.25-pixel seam tolerance for approximate LOD correspondence.
  The finer panels were born as independent groups while coarse panels still
  reserved their full masks, leaving the visible LOD0 vacancies.
- Whole-island fitting now uses max(seam tolerance, projection reach × seed
  density). Nearest-donor world distance/normal tests, whole-island distortion,
  topology and same-LOD sibling contact audits retain their independent gates.
  Both orientation signs are evaluated and the lowest-residual fit is chosen;
  accepting the first sign under the wider budget misplaces thin mirrored charts.
- Large panel and roof descendants now share their foundation families. Kamaz
  LOD2 aligned area rises from 53.3% to 93.8%; LOD1 from 86.4% to 96.7%.
  A separate 1024² raster union measures canvas occupied only by other LODs:
  24.45% before versus 5.57% after. These raster values include pixel-boundary
  dilation and are distinct from the quality evaluator's bbox fill.
- Cafe fill improves from 44.7% to 49.8%. Kitchen fill changes from 49.2% to
  48.6%; additional whole-panel matches displace intersecting sibling details
  into independent groups in exclusive mode. It is not claimed as a packing
  improvement on Kitchen. All eight exclusive LODs have zero invalid/collapsed
  faces and zero unexpected/intentional overlaps, with unchanged geometric
  triangles and healthy finer-island connectivity.
- Refusal reasons are retained per island (fit residual, whole-island quality,
  sibling contact or absent complete-face anchors); new-island refusals are no
  longer overwritten with the generic extension reason.

Remaining limitations: some families still have no finer correspondence,
including door/internal patches without complete-face anchors, and exclusive
mode keeps details that contact their parent surface in separate groups. Whole
finer rings and branches remain intact when no whole-island match exists;
coarsest cuts do not imply every finer chart is an I strip. Kitchen's larger
Fill candidates can still fail the precision/contact audit. Ordered overlap
baking is unchanged and unfinished. Zero defects do not establish complete
matching or optimal packing.

## Rejected forward seam subdivisions (2026-10-16)

The seam passes this entry describes were removed on 2027-01-01 with the splitting of faces.

Forward projection could keep generated vertices and triangles after rejecting
all projected pieces of an original face. Restore an original triangle only
when every piece retains its exact legacy UV and donor labels. Keep a whole
connected cut frontier whenever an accepted or changed neighbor still needs it;
nonmanifold edges refuse restoration. Original geometry, material slots and
vertex streams are copied through the existing refined-mesh path.

The restoration rechecks each changed face against the original winding,
absolute stretch and relative metric limits, then audits the complete output
against the original allowed contacts with the unchanged comparison budget.
Unchanged, already validated projected pieces retain their exact coordinates and
provenance. Cancellation cannot publish a partial result.

Private CPU NullDevice verification: 474 passed, zero failed, 16 optional skips,
including the new restoration regressions and both Transfer directions on a
vehicle at Adaptive / 10 tex/m. Its LOD1 count decreases from 12,733 to 11,566:
228 original triangles replace 1,395 rejected pieces, removing 1,167 generated
triangles without dropping any original geometric face. Exact captured output
confirms unchanged UV/donor labels on restored faces and exact barycentrics,
UVs and donors on every retained piece. Final Reverse has zero collapsed faces
and unexpected contacts. All final packing metric flags fit the existing
precision policies with one shared similarity per complete cross-LOD family;
maximum residual is below 0.0001 texel. No precision or quality limits change.

A wall control retains all 13 stable numeric outputs exactly. A material-correct
2:1 sofa control completes both directions without new quality defects; its
LOD counts change from 2,156/1,418/607 to 2,156/1,388/597. The separate sofa seat
seam, wall layout fragmentation/alignment and synchronous startup imports remain
open. This experiment does not claim to fix those problems or optimal packing.
Both FBX compilation variants pass; the new helper has no SonarAnalyzer 10.35
findings with the existing complexity and loop rules enabled. The measured
coverage selection includes the new regression suite and retains all existing
required suites, including viewport checks.

## Preserve selected Forward reference when preparing the Reverse foundation

Ordinary Transfer can rescue a formerly collapsed UV face with a projected donor while its healthy neighbors retain their prior coordinates. Treating the resulting UV islands independently can preserve a newly generated split on the coarsest Reverse foundation.

The selected Forward result now carries managed, nonserialized per-corner legacy UV and donor provenance alongside its exact ordered output geometry and UVs. Cleanup remaps retained faces. Missing or stale references retain the existing behavior; no static mesh cache or asset data is introduced.

Before foundation chart assignment and independent density normalization, only reference-connected components containing such a rescued face are considered. Original UV and donor discontinuities, mixed reference winding, nonmanifold or point-branch topology, ambiguous shared vertices and changes to outside incident corners are refused. Whole-component parameterization must retain reference winding and pass every current per-face absolute and relative metric, contact and work guard. Final cross-LOD packing validation remains unchanged.

Manual atlas resolution derives the existing prepared foundation density before reference repair. Outside incident aliases are checked by exact geometric position and current UV as well as mesh vertex identity: duplicating a UV-continuous point cannot hide an outside constraint. A pre-existing authored UV seam remains an independent side and is left untouched.

Portable regression cases cover generated splits, authored seams and winding, stale or missing provenance, cleanup remapping, nonmanifold input, outside incident corners, cancellation, and the actual Forward handoff after rejected subdivisions are restored. Private full-pipeline controls checked three actual models in both directions without publishing their assets. The targeted coarsest seam closed with exact endpoint UV agreement and unchanged output triangle geometry; the other two models retained all stable numeric outputs. This experiment does not resolve other layout or startup issues.

The selected reference also follows the existing final clamp-to-unit publication
policy. Its legacy coordinates, donor identities and rescued-face flags remain
unchanged; only the captured current coordinates receive the same clamp. Exact
prepared-mesh validation refuses stale provenance before this update. An actual
workflow publication and detached Reverse-input regression covers clamped,
unclamped and stale inputs without mutating the prepared mesh or selected record.

## Attach complete generated Reverse shells at compatible full edges (2026-10-17)

Native preparation of an invalid ordinary-Transfer island can split a large
surface into many disconnected charts. After that existing native fallback,
attach only complete generated charts. Prefer the longest compatible geometric
edge, keep the larger main chart immutable, move the whole donor by one
orientation-preserving similarity, then weld only donor-side endpoint aliases.
Equal face counts use metric area and stable face identity. No vertex averaging,
reflection, face removal or independent finer-LOD deformation is introduced.

A per-operation snapshot checks the complete original surface, not just the
current patch: exact source UV and available selected donor identities preserve
authored boundaries; outside position/UV aliases remain anchored, including
duplicated vertex indices. The full geometric edge must have exactly two uses.
Missing/stale patch context retains the existing native result. This managed
snapshot owns no Unity objects, static cache or serialized state.

An unanchored independent native chart blocking the donor may move only by one
translation. Contacts with the immutable main always refuse the attachment.
Each proposal and the complete patch retain winding, the original density-scale
bounds, absolute metrics and relative metrics measured against the original
native result, so successive joins cannot accumulate extra stretch. Complete
contact scans share the unchanged comparison budget; exhaustion publishes no
partial attachment. Final packing still validates complete cross-LOD families.

Verification includes actual ordinary and Reverse runs on three real inputs,
525 passed, zero failed, 16 optional skips; ordinary numeric outputs remain
exact and all 37,080 Reverse triangles retain exact Float32 geometry. A wall
LOD1 has 17 islands instead of 24, with 7 small islands instead of 12. All seven
LOD0 primary shells are axis-aligned and its atlas is 446 pixels at the same
80 texels/metre, below the fragmented baseline's 459 pixels (and the attachment
implementation's previous 473). All final atlases have zero collapsed/invalid
faces or unexpected contacts; the targeted seat seam stays closed. Rounding
flags fit existing precision policies using one transform for every corner of
each complete cross-LOD family. No quality or work limit is relaxed.

The frozen exclusive final pack now also considers conservative triangle
footprints at the already selected density. Choose the largest prepared island
on the finest LOD to orient each complete family, then move all descendants
together. Try permitted first-family quarter-turns because locally equal square
extents can leave different usable regions. Every order shares the existing
search/validation budgets; the candidate canvas can only shrink. Keep the
existing audited native result on refusal. Two procedural L-plus-rectangles
controls fail in the old search and pass with the bounded alternatives, for
both managed and native occupancy search. Private model references and passive
diagnostics are not part of this implementation.

Necessary seams remain when compatible full-edge poses intersect the immutable
main or fail the existing normal gate. Startup responsiveness remains separate.

### Remaining middle-LOD continuity defect (2026-10-17 follow-up)

The alignment and atlas measurements above qualify only those parts of the
change. They do not establish complete chain continuity. In the actual middle
LOD, a 292-face geometric/reference-edge region remains split into 253, 37 and
2-face UV pieces; a 196-face region remains split into 186, 8 and 2-face pieces.
Common packing-family labels retain their placement relationship but do not
make their UV edge topology continuous. These remaining cuts have not been
proved necessary under a jointly rebuilt chain layout. Full visual/correctness
acceptance is therefore still open.

Private whole-piece pre-matching and selected-legacy seam-provenance trials
passed their model checks but did not close this defect and are excluded from
this implementation. Direct finest-LOD UV replacement was rejected for large
comparative stretch regressions. No quality, winding, provenance or work check
was relaxed. A separate saved-data continuity acceptance check reproduces both
broken regions and must pass before the complete task is called finished.

## Recover exact selected-shell vertices before Reverse freezing

Contact-invalid ordinary interpolation can force Reverse to re-unwrap a whole
otherwise usable island. Before classification, try exact geometry vertices in
the actually selected source shell. Refuse ambiguous source UVs and incomplete
alias groups. Restore complete original alias groups on any original per-face
metric or winding refusal. Publish only after a complete zero-contact scan;
before and after scans share the existing bounded comparison budget. Healthy
inputs stay unchanged. UV0 remains correspondence evidence, not replacement UV2.
No new geometry, indices, cuts, metric allowances or native ownership are added.

The private three-model run passed 537 tests with 16 optional skips, in both
directions. The target middle LOD retains seven ordinary islands through Reverse
instead of the previous seventeen; the final atlas shrinks at the same density.
Whole-shell preservation is measured against prepared ordinary input. It does
not assert metric equality with the previously substituted native unwrap. An
existing coarse ordinary stretching defect remains outside this correction.
This section records the earlier local qualification; the ready correction is included in the combined PR.

Review follow-up: compare cumulative density against every original native face, not only the latest join; preserve an unchanged stretched face while recovering unrelated valid contacts. Changed faces retain all metric/winding checks and the final full-mesh audit. Extract the native stage without changing its lease or audit ordering. Two old cumulative-scale controls and one independent-recovery control fail as expected; the current full three-model and clean public runs pass with identical stable numeric outputs.

## LOD0 boundary bevel recovery (2026-10-20)

An optional furniture fixture reproduced collapsed bevel UVs in source preparation.
The frame's authored UV0 has 39 collapsed faces. The existing ARAP stage repairs
most, but its candidates for three remaining charts introduce contacts and are
correctly refused. Changing the ARAP initialization did not repair those charts
and was discarded.

After an ARAP refusal, develop only effectively collapsed boundary triangles
(nonfinite anisotropy or anisotropy above 10000) from an unchanged full edge.
Each placement uses the triangle's intrinsic 3D metric and the opposite side of
its already placed neighbour. Moderate existing stretch remains fixed; attempting
to unfold every face above 4 blocked this repair at vertices shared with the
healthy chart. Newly placed faces must themselves meet the existing limit of 4,
retain any nonzero original winding, and have exactly one neighbour across the
anchor edge. A queue propagates placements through the strip.

Publish only a complete candidate after the existing chart quality/contact audit.
An incomplete strip, ambiguous/nonmanifold anchor, new contact, or cancellation
publishes nothing. No geometry, UV0, topology, native code, or quality policy is
changed. On the supplied shelving frame, all three symmetry modes now produce
zero collapsed UV faces and zero overlap pairs, with exact oriented geometry
triangles retained. The shelf's existing 33 overlap pairs remain; this experiment
does not establish that every authored furniture chart is contact-free.

Related FBX diagnosis: a polygon's aggregate normal can disagree with an actual
imported triangle in a folded polygon. Use exact tagged-import triangle winding
when available, retaining the normal fallback for other topology. This removes
unresolved corners that previously prevented the existing local seam split.
Conflicting values still require a split; ambiguity is not silently accepted.
Optional copy-only round trips cover shelving and kitchen furniture, including
prepared LOD0 data. Geometry-degenerate triangles are reported separately from
UV-degenerate surfaces. Procedural controls cover mirrored/partially stretched
boundaries, refusal without partial publication, winding and seam conflicts,
and preservation of distinct thin wire edges.

Local Unity 6000.2.6f2 / Direct3D 11 verification on the main-based PR: 284 passed, zero failed,
7 optional fixture skips across FBX, transfer quality, source/group/hierarchical
repack, and viewport/rendering suites. Both FBX compile variants, identifier and
tool-dependency guards, and metadata coverage pass. Set
`MESHLAB_FBX_SEAM_FIXTURE` to a private FBX to run the copy-only source preparation
and export cases; proprietary assets are not committed. Round trips compare
exact cyclic triangle position/UV1 records and stored FBX position/UV0 values.
Artificial per-triangle seam stress applies to meshes without zero-area geometry;
degenerate meshes still exercise ordinary and prepared channel writes.
The kitchen's Main retains four original geometry-degenerate faces; its
Countertop still has contact/stretch defects. Successful channel export
does not certify an otherwise perfect lightmap layout.

Review follow-up: reject nonfinite original UV areas before the winding-sign
comparison, so invalid input cannot throw or publish a partial recovery. Both
NaN and infinity refusal controls pass, alongside the kitchen round trips and
source preparation (12/12 focused tests).

CodeRabbit follow-up: a welded multi-quad strip can reach a closing face whose
three vertices were already placed by neighbours. Validate that existing pose
through the same manifold-anchor, metric, finite-area and winding checks instead
of leaving it pending. Two traversal-order controls reproduce the refusal before
the fix; both now pass. A distorted closure still refuses the complete candidate.
All 15 focused shelving/export/recovery tests pass after this correction.

## Stored-UV checks and thin-triangle candidate scoring (2026-10-21)

PR #292 first checks stored UV degeneracy before frame conversion in diagnostic
and Reverse metrics. On the furniture corpus this exposes 174 missed collapsed
faces across 30 ordinary transfer results; it does not repair those UVs.

A continuation tested removing the grouped candidate's absolute `1e-10` UV-area
floor, with and without promoted geometry/area arithmetic. A tiny isometric
triangle reproduces a false issue and an oblique isometric bevel reproduces false
stretch (~1.526). Correcting both passes the portable controls, but candidate
quality also controls source ARAP and downstream selection.

Both trials complete 80 private FBX files / 255 LOD pairs / 2295 rows. Default
targets classify as 249 unchanged, 2 better and 4 tradeoffs in each trial. Blanket
LOD2 loses 42 degenerate faces but gains 152 overlaps; an ottoman frame gains a
degenerate face while losing four overlaps. Better source metrics do not establish
a better LOD chain. The full trial passes 538 Unity tests with 35 optional skips;
the area-only trial passes 100. Neither trial is accepted, no quality policy is
relaxed, and the candidate-scoring changes are not included in production.

The accepted continuation adds capture-to-capture comparisons and an optional
regression exit gate to `Tools~/FurnitureCorpus/report.py`. It rejects incomplete
captures/scans and mismatched inputs, inventories, resolution or schema, reports
every changed model/LOD/variant, and keeps tradeoffs visible. Twelve portable
report tests cover this behavior, including CLI exit codes and saved evidence.
See `Transfer/FURNITURE_RESEARCH.md` for measurements and remaining limitations.

### Target boundary continuation: immutable anchors and actual donor coverage

Continue PR #292 with a narrowly qualified target repair. Reuse intrinsic bevel
development after ordinary topology correction, freezing healthy vertices and
requiring every changed face to recover below anisotropy four. Check whole-face
coverage against the union of the selected donor's triangles at the actual
packed atlas size, retaining the existing quarter-texel band. Shared vertices,
mixed donors and rejected shells cannot enter this recovery.

Before/after full-atlas scans permit unrelated existing defects but refuse any
new contact. Faces participating in old contacts cannot move, so an unchanged
pair count cannot conceal increased overlap area. The UV buffer is published
only after complete checks and cancellation; source preparation and native
packing are unchanged.

The full 80-FBX / 255-pair / 2295-row corpus gives four better rows and 2291
unchanged rows with no worse/tradeoff rows or incomplete scans. The dressing-table
shelf loses one of seven collapsed faces in all three profiles; the blanket
loses one of 3074 in the no-reparameterization control. All source and alternate
projection rows retain their measured quality. The comparison CLI exits zero.

The kitchen probe also exposed a false experimental assumption: its requested
512 resolution produces a packed atlas side of 2344. A free-corner development
extends about 0.7 actual texel beyond the source, so the production check correctly
refuses it. Its collapsed face and the shelving target's four collapsed faces
remain. Portable controls cover actual atlas size, overlapping donor coverage,
unchanged anchors, unrelated/new contacts, ambiguous ownership, cancellation and
incomplete audits. See `Transfer/FURNITURE_RESEARCH.md` for the measured scope.

Local verification: 601 Unity regression tests pass with 45 optional fixture
skips, followed by 18 focused checks (14 target-recovery controls plus shelving
geometry/three symmetry modes), all passing. The corpus and kitchen symmetry
checks pass as well. Both FBX compile variants and dependency/identifier guards
pass. No proprietary assets or probe captures are committed.

### Incident-patch continuation: bounded corner motion

The countertop's immutable free-corner proposal remains refused. A second stage
instead develops each corner of an effectively collapsed triangle against its
opposite edge, then audits every face incident to that moved corner. It requires
a healthy incident anchor, manifold edges, preserved nonzero winding, anisotropy
at most four and the existing relative-stretch allowance on healthy faces.
Whole-face donor coverage still uses the actual packed atlas size and the same
quarter-texel band. Existing-contact faces cannot move; complete global scans,
ownership checks, cancellation and bounded work retain atomic publication.

The first corpus trial reduced collapse but introduced three weighted-stretch
tradeoffs: DressingTable_A_Frame_LOD1 in default/no-reparameterization and
Kitchen_Island_A_Countertop_LOD1 in oversample-8. That trial was rejected by the
capture comparison gate. The accepted policy additionally compares whole-model
finite stretch to the original buffer: maximum, area-weighted and stretched-face
counts cannot increase at the report's relative 1e-6 precision. The reference
stays fixed across repairs so rounding allowances do not accumulate.

The guarded 80-file / 255-pair / 2295-row repeat passes the regression gate:
eight better rows, 2287 equal, no worse/tradeoff rows, errors or incomplete scans.
The cumulative result against the corrected diagnostic baseline is ten better
rows. Countertop_LOD1 loses its one collapsed face in all three corpus profiles
and all three symmetry controls; its existing contacts remain. Dressing-table
frame/oversample-8 loses two collapsed faces and Shelf_C/default loses one.
Three further rows improve weighted stretch only. All source and alternate
projection measurements remain unchanged; shelving-unit collapse remains four.

Local Unity regression verification: 610 passed, zero failed, 45 optional fixture
skips across target recovery, transfer quality/captures, Forward, Reverse,
point-junction and source-precision suites. The full-corpus run passes all 26
checks, including the 22 target recovery controls and three kitchen symmetry
cases. A separate shelving run passes all 26 checks, including source geometry
preservation and three symmetry cases. C# compilation passes both FBX define
variants; dependency and identifier guards pass.

### Bounded incident-patch steps — 2026-10-23

Continue the target recovery experiment against current main merged at
`22a0d650`. After both existing recovery passes, retry intrinsic corner poses
at 7/8, 3/4, 1/2 and 1/4 of their full displacement. Interpolate in double and
audit the stored Float32 coordinates. A shorter step can fit the donor or keep
a healthy neighbour within its existing metric allowance when the full step
cannot. Eligibility, winding, ownership, coverage and all local/global quality
limits are unchanged. The new pass has its own bounded, atomic proposal, so an
exhausted search cannot undo the preceding accepted repair passes.

The input corpus changed since October 21: 19 retained files have new hashes,
14 old files are absent and 21 new files are present. Capture a new baseline and
an owned fixed snapshot: 87 FBX, 73 with matched LODs, 261 pairs, 2349 measurements.
All snapshot hashes match the baseline. Compare only that identical inventory;
the older 80-file result is historical evidence, not this experiment's baseline.

The complete repeat has three better rows, 2346 equal, zero worse/tradeoff rows,
zero processing errors and no incomplete scans. The strict comparison exits zero.
Kitchen_Cabinet_A_Main_LOD1 weighted anisotropy falls 955.6607 → 282.8957 in default
and 367.1750 → 281.8426 in oversample-8; degenerate faces remain two and overlap
pairs remain 15/13. RoomDivider_LOD1 without reparameterization loses one of six
collapsed faces and one stretched face while retaining 37 overlap pairs. All
source and alternate projection metrics remain unchanged.

The edited shelving input (`5da5c107…`) already has zero collapsed target faces
and 28 overlap pairs before this change; its old fixture (`d56abd1a…`) had four
collapsed faces and zero pairs. The current 28 pairs are between two target
charts assigned to the same source. Sampled alternatives either retain contacts,
collapse faces or leave the donor; none is accepted as a shelving fix. Its severe
stretch also remains. The optional fixture test recognizes the new input by its
full hash and retains the old input's bounds separately; it does not weaken the
old regression to fit an edited model. Original FBX files and source preparation
remain untouched. Refining moderately stretched faces is not part of this change.

Local Unity 6000.2.6f2 verification: 643 regression tests pass, zero fail, 45
optional fixture cases skip. The full-corpus run passes all 29 selected checks;
a final shelving run passes 32 controls including source geometry preservation
and all three symmetry modes.
Portable controls include mirrored shorter-step recovery and refusal on global
stretch tradeoffs, unanchored orientation, existing contacts, cancellation and
exhausted work. Two capture tests initially failed because their reflection call
still passed four arguments to the workflow method changed to six in main
(`#342`); they now pass the two null shared-atlas arguments used by production
for one source/target pair. Both FBX compile configurations and dependency and
identifier guards pass. No private captures or proprietary models are committed.

Review follow-up: cross-capture inventory now includes excluded LOD groups and
their input hashes. An incompatible comparison saves an explicit invalid entry
and reason before the optional gate exits with code 1, retaining the CSV as well.
Twenty-five portable corpus-tool tests pass with one optional SLIM skip; the same
2349-row comparison still passes with three improvements. The nested trace-label
conditional was simplified without changing the selected label or recovery;
all 28 focused Unity recovery controls pass after the review changes.

The review's budget-refusal concern also reproduces: two separate recoverable
shells publish only the first repair when coverage exhausts a 16-operation
budget on the second shell. Check the shared work counter immediately after
coverage and refuse the entire current proposal before continuing candidates.
A regression sweeps budgets 1 through 200 and requires either both repairs or
the original buffer and untouched trace; it fails before this fix and passes
after it. All 29 focused Unity recovery controls pass. Previously completed
recovery stages retain their separate publication boundary.

The complete furniture rerun after the budget fix again retains all 2349 rows:
three better, 2346 equal, no errors or incomplete scans. A further review found
that the quarter-texel donor band could touch a different mesh in a shared atlas.
Pass the workflow's existing neighbour corners through all three bevel stages;
changed faces must have zero cross-mesh contacts, with complete scans charged
against the same per-pass budget. Invalid or partial neighbour data refuses the
candidate. An exhausted audit refuses the entire proposal. The null-neighbour
path used by the corpus retains its original work accounting and decisions.
All 37 focused controls pass, including a neighbouring triangle entirely beyond
the donor edge but inside the tolerance band, distant neighbours, each recovery
stage, invalid inputs and budget refusal. Shared-atlas padding is not certified
by this contact audit.
The final expanded Transfer/Reverse/shared-atlas run passes 655 tests with zero
failures and 45 optional fixture skips.
