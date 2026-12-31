# Remesh & Bake (experimental)

Build a new static low-poly mesh, new UV0 atlas, and reproject source materials in
the **Remesh & Bake** tab of **Tools → Mesh Lab → Open Mesh Lab**. The original
meshes, materials, importers, scene objects and LODGroups are not replaced, unless
you ask for it with **Replace Source FBX…** (see *Save* below).

Source-preview mesh reads and skinned posing are scheduled after IMGUI drawing.
The right column says `Reading the original for its preview…` while queued. Empty meshes are
omitted from the preview. If a nonempty mesh has no Position channel or its data
cannot be read, the partial preview is discarded and the right column shows the error
with **Read Again**. Selecting another source or refreshing also retries.
Queued work is cancelled when the preview/tool is cleared. MeshData availability
is checked against the source layout/count; imported buffers use the Editor
MeshUtility read-only snapshot without changing Read/Write. Unavailable snapshots
retain the temporary importer fallback outside IMGUI, while truly empty copies do
not acquire vertex data or reimport anything. These checks affect preview handling,
not the strict geometry validation of Remesh/Reverse UV stages.

## Workflow

The left column holds, from the top: **Original model** (the source and its size), **Main settings**
(the few most models need: shape, voxel resolution, where Simplify stops, texture size, bake
mode), **Run All Stages**, the **Result** with its save once there is one, and under them
the four stages, each a closed fold whose header says what it holds, whether it is out of
date and why. A stage's rarer settings stand in its *Fine-tuning*.

The tab reads the source and then runs four native/bake stages. **Read Model**
in the Remesh stage captures and filters the source, welds the geometry-only
support and prepares the selected closures without invoking native Remesh. **Close
holes** is off by default: without it nothing is closed, and the Holes view says that
the holes were not checked. Its methods and limits are in [CAP.md](CAP.md) and
[BRIDGE.md](BRIDGE.md). The **Holes** preview shows all retained hierarchy nodes: grey original faces,
orange/purple lids, cyan original hole rims and red holes that could not be closed.
Each refused contour has a selectable reason; its refusal does not cancel closures
on other contours. A failed compound Cap or Bridge is rolled back in full. Its summary
reports how many meshes were read, what was left out, and how many holes are closed. A partial
selection of holes can be inspected even with other holes still open. Remesh then needs
every hole closed; it consumes
the same snapshot, and a subsequent solid-input or native-output refusal retains it.
Changing capture/filter/closure settings requires reading the model again. Changing
only Fit to original, Trim to original, Simplify, UV or bake settings reuses the captured support.

A mesh the source cannot give (no UV0, an empty material slot, over 512 MiB of
textures) is left out and named in the Remesh stage with the reason; **Show Left-Out
Meshes** selects them.

Closure contacts are checked against its connected geometric element after weld.
Faces and earlier Caps from other elements do not block closure, including inside
one Mesh asset. Bridges protect both elements they join; subsequent closures use
the updated connectivity. Unsupported contours still retain their refusal reasons.

Automatic closure supports more than 16 selected contours, with work budgets for
partner analysis instead of a global loop-count refusal. It recognizes mutually
continuing collars and close, oppositely wound thin skins as Bridge candidates (Join
two holes). Independent rims try flat lids and then an audited curved one.
The full proposal is discarded on refusal; accepted closures on other rims remain.

Each stage has its own settings and button; running a
stage first brings every earlier stage up to date (missing output or changed
settings, marked "settings changed" in its header) and clears everything after it.
**Run All Stages** re-runs the whole chain. A result no save wrote is asked about
before a run drops it, and the tab stays with its model while it is there. The right
panel previews the result:

- **Stages** — the stage (source, holes, remesh, simplified mesh or result) shown in
  the canvas's 3D view, then the switches of the stage shown — **Baked colour** and
  **Baked normal map** on the result, **Show trimmed faces** on the remesh, **Show
  lids** on the simplified mesh, **Show search distance** on the result. Wireframe, the shading modes (vertex colours, normals, tangents, UV
  channels), the UV fill mode, the island borders (**Borders**) and spot picking are
  the canvas's own controls (status bar and the 3D view's shading row) and
  apply to the stage mesh like to any other mesh: with the result stage shown,
  the UV layer draws the atlas's islands and their borders on the model in 3D.
  The normal-map toggle applies the baked tangent-space normal map to the
  result stage only (earlier stages have no tangents); with *Hard edges* at *At UV
  islands* the vertex normals are smooth by design, so this toggle is what
  shows the transferred detail: the vivid pink/cyan atlas of the texture *Normal*
  in the **Textures** view is that same detail in tangent space, not corruption.
  **Show trimmed faces**, at the *Remesh* stage, shows the untrimmed remesh coloured
  by what *Trim to original* did with each face: green kept, red the back
  of a sheet (a source face within reach faces the other way), orange a rim or a
  face with no source within reach — so what the cut removes, and why, is
  visible before the simplifier touches it.
  **Show left-out parts** (left column, stage Remesh) paints the original here at
  the *Source* stage and in the Scene view alike, as described under *Source*
  below. In the canvas the paint uses
  temporary preview meshes and does not replace scene meshes or materials.
  With *Keep hierarchy* the 3D view shows every part; **Part** picks the one whose
  textures, UVs and numbers are shown.
  The panel also reports the atlas: island count and texel usage.
  With holes closed, **Show lids** on the simplified mesh also offers to take lids nobody
  sees out of the result again and to put them back: [the mask and its
  buttons](CAP.md#revision-3-bridge-three-planes-and-projected-masks).
- **Textures**: each baked map, picked in **Texture** (base color, normal,
  metallic and smoothness, occlusion, emission).

The canvas's **UV** mode (the UV | 3D switch at its bottom) shows the result's
atlas once Normals & UV ran — the same shells, wire, border, spot picking and
status line as any mesh — over the baked base color (or the checker when the
canvas asks for it), with an **Islands** fill mode that tints every UV shell.
Before the UV stage it shows the UVs of the stage picked at the right: the source's
own, or the temporary ones of the remesh.

1. **Source.** Select a model root. **Source root** follows the
   selection: a LOD child resolves to its LODGroup, and selections without a
   MeshRenderer (lights, cameras) are ignored. An object dragged into the field
   holds until the selection changes. Active/enabled MeshRenderers under it are
   combined in root-local coordinates; LODGroups contribute LOD0 only, collision
   nodes are excluded, and **Ignore LOD1 and lower** (default on) skips meshes named
   `Name_LOD1` and higher wherever they sit. **Shape** picks what the remesh
   stage builds from the capture: *Model surface* voxelizes the geometry (the default);
   *Box per part* replaces every captured renderer with its own oriented box —
   measured over the renderer's geometry along the renderer's authored axes and
   placed back in the capture space, so a yawed building keeps a yawed box
   instead of the inflated axis-aligned one (weld: one box per renderer, all in
   one mesh; keep-hierarchy: one box per node; a flat renderer gets a minimal
   slab thickness); *Rough hull* runs the same geometry
   through a coarse voxel pass (*Hull resolution*, solid fill, no shell fit) and
   a strongly regularized simplification down to *Hull triangles*, giving a
   closed, rounded blob that follows L- and T-shapes without the box
   decomposition's guesswork. Both proxy shapes bake the original's materials
   and lighting through the proxy projection described under **Bake**.
   **Skip parts under** (a fraction of the capture diagonal) and
   **Skip rods under (voxels)** run before any shape over the
   connected pieces of the capture — the connected components of the
   position-welded triangle graph, so a pipe goes even when it shares a mesh
   with the wall. A piece goes when its extent is under the size fraction, or
   when its cross-section — the two smaller of its three extents along its own
   principal axes — is under the rod threshold, a cell being the model's
   longest side divided by the voxel (or hull) resolution: that is the section
   the grid cannot carry anyway. Thin is not the criterion: a gate leaf, a
   glass pane or a decal has one thin extent and stays; pipes, cables, railings
   and bolts have two and go. The stage status reports how many pieces went,
   and a filter that would remove everything is skipped with a warning instead
   of producing an empty remesh. **Show left-out parts** paints the
   source in the Scene view as the remesh stage will see it, before any stage
   runs and live with the filter sliders: green = captured, orange = dropped
   as a small part, red = dropped as a rod, grey = renderer the capture skips
   (LOD1+, collision, disabled). It is a geometry-only capture (no material or
   texture reads) drawn over the originals with a depth offset; the sidebar
   shows the triangle counts per class. The model is read a few meshes an editor
   tick and its parts are measured on a worker, once: a moved slider holds the
   same measures against the new limits and colours the same mesh again, and a
   change in the Hierarchy reads the model again only where the model changed.
   SkinnedMeshRenderers are baked at their
   current pose (skinning re-evaluated first — in edit mode it can be stale
   and bake every part at its authored origin) and then captured like static
   meshes; pose the model the way you want it baked. Every contributing submesh
   needs UV0. Read/Write-disabled imports are read through MeshData; the source
   importers are never touched (no reimports).
2. **Remesh** — voxel resolution (4–1024), *Fit to original*, *Two-sided
   shell*. Higher resolution preserves smaller gaps but produces a denser,
   uniform intermediate mesh. **Trim to original** (default on) masks the
   result against the source: the voxelizer closes every surface, so an open
   sheet (a wall, a roof plane, a curtain) comes back as a slab with a front, a
   back and rims — and because the remesher fits its vertices onto the input
   surface, the front and the back lie ON the sheet, a zero-thickness
   double-sided surface rather than a cell-thick slab. A remesh face stays only
   when a source face lies within two voxel cells of it whose normal points the
   same way; the back of a one-sided sheet (opposite normal) and the slab's
   rims (perpendicular) have none and go, a closed source is left whole, and a
   source that is double-sided where it matters keeps both sides. A source
   wound inside out is judged by its flipped normals; when neither reading keeps
   a tenth of the remesh, nothing is trimmed and a warning says so. The kept
   sheet is then re-wound to one consistent orientation per connected piece
   (neighbours must traverse their shared edge in opposite directions; the
   majority of each piece keeps the side that agreed with the source), so a
   source modeled with arbitrary winding — common under a two-sided material —
   comes out orientable. The status reports how many faces went and how many
   were re-wound, and **Show trimmed faces** colours the untrimmed
   remesh by class. Turn it off to keep the slab, for instance with *Two-sided
   shell*. **Back sides** decides which source faces count from behind as
   well: *As the materials show* (default) marks a material two-sided when its cull
   mode property (`_Cull`, `_CullMode`) is Off or a double-sided switch
   (`_DoubleSidedEnable`, `_TwoSided`, `_DoubleSided`) is on; *Always* treats
   every face as two-sided (for a `Cull Off` written into the shader itself,
   which no property reveals); *Never* keeps only the front of every face. A
   two-sided source still yields ONE sheet — the result material renders both
   sides of it instead (URP Lit: Render Face Both; Standard has no two-sided
   mode, and the save says so) — the bake's front-face filter accepts such a
   face from either side, and the winding probe ignores it. The setting marks
   both the remesh and the bake stage stale.
3. **Simplify** — quadric simplification of the voxel mesh. It collapses the
   cheapest edges first, so with *Even triangles* off flat areas reduce to a few
   large triangles while curved or detailed areas keep their density. *Maximum
   error* is relative to the mesh size. *Stop at triangles* ends simplification
   at that count or at the error limit, whichever comes first: a count is no
   upper limit, and it never gives fewer triangles than 0, which lets the error
   alone decide. On one shelf (11,396 voxel faces, error 0.01) a stop of 1600 / 96 / 0
   gave 1600 / 96 / 48 faces with RMS 2.47 / 2.19 / 4.57 mm, and a stop of 24 gave 52
   (2026-10-06): error limits, topology retries and the fit to the source can end it earlier.
   *Maximum error* is a collapse metric, not a bound on each vertex's distance to the source. *Light* and *Strong* even out triangle sizes instead.
   *Keep folds* keeps sharp creases; *Remove small parts* drops tiny
   disconnected pieces. Turn *Simplify* off to unwrap the voxel mesh as is.
   Generated intermediate geometry (voxel, trim, boxes and simplify) always
   carries averaged, area-weighted normals. Missing UV0 is filled with local
   X/Y normalized independently to 0–1 (a flat axis maps to 0.5). These planar
   UVs are temporary channel data; the unwrap stage replaces them with the
   real atlas before UV-dependent normal modes or baking run.
   They carry a `draftUv` flag in stage geometry, exposed by the preview's
   `MeshEntry.draftUv` and shown as **Temporary UVs**. Generated planar UV0 on a Unity
   mesh uses a reserved third component (`Z = -1048576`) for this provenance;
   XY stays unchanged, and the marker survives asset saving and domain reload.
   Authored UV channels are preserved. A completed xatlas unwrap replaces the
   draft UV0 with the real two-component atlas and clears this flag. Final normals and bake reject
   draft target UVs; `UvTopology.HasFinalUv` distinguishes them from usable
   channel data without hiding them from the UV preview.
4. **Normals & UV** — *Hard edges* (defaults to *At UV islands*):
   - *None (all smooth)* — no hard edges.
   - *By angle* — faces that meet at more than *Hard over angle*. On coarse organic
     decimations a low crease angle can make the final shading faceted.
   - *At UV islands* — hard exactly along UV island borders, smooth inside each
     island (the usual choice for baked normal maps).
   - *At UV islands and by angle* — both.

   Whichever mode is active, xatlas receives averaged normals. The final
   *Hard edges*, *Normal weighting* and *Normal smoothing* settings run
   **after** the atlas is selected. Angle modes then split vertices into
   normal fans without moving any triangle corner or changing its UV or chart.
   Normals accumulate weighted face normals inside the selected groups;
   tangents come from meshoptimizer's MikkT-compatible generator over the atlas
   and are re-orthogonalized against the final normals — one basis for the bake,
   the preview and the saved mesh. *Normal weighting* selects the accumulation weight
   (Blender Weighted Normal analog): face area, corner angle, or both.

   *Normal smoothing* (0–10) is applied **after** UV generation, so it behaves
   the same whichever hard-edge mode is active: smoothing flows along the
   surface through mesh edges and stops at every hard edge — crease splits and
   island borders alike (edges never cross a vertex split). With it applied
   before the unwrap, the island hard-edge rebuild discarded it, leaving the
   slider dead in the default mode.

   Stage settings persist across domain reloads and tab switches (EditorPrefs);
   *Run All Stages* still re-runs everything with the restored values.

   **Unwrap method** chooses who cuts the islands and packs them. *Standard* (xatlas) is
   the default and everything below describes it. *Dense* (foil,
   [codepawl/foil](https://github.com/codepawl/foil), through the `meshlab_foil`
   plugin) chooses its own seams and packing from Texture size and Space between islands
   alone: Fewer islands and the island options of Fine-tuning do
   not apply; Largest island area and Longest island border still limit Merge islands, and
   the packing options apply to Merge islands and to Pack islands below. On the
   meshes compared so far it packed denser and ran
   faster than xatlas with these defaults, with more stretch, and on meshes with
   thousands of tiny islands the gap between islands fell below a texel; that
   comparison ran outside Unity. Its packer leaves at most 16/1024 of the atlas
   between islands (8 px at 512, 32 px at 2048). **Pack islands** (shown with
   Dense) says who places foil's islands in the atlas as the last step of the
   Unwrap stage; the islands stay as foil cut them. *Automatic* (the default) keeps
   foil's placement, then measures the smallest gap between two islands in
   texels: where it falls short of Space between islands by more than half a texel, or
   the padding is past what foil's packer can leave, xatlas packs the islands
   again, each at its texel density. *As cut* keeps foil's placement always.
   *Pack again* always has xatlas pack them again, with the packing options of
   Fine-tuning. If xatlas cannot pack them, foil's layout is kept and the
   log says so. *Stretch limit* (2.5–20, foil's own 4.2 by
   default) is how much stretch an island may hold before foil cuts it again:
   its symmetric Dirichlet limit, where 2 is none; lower gives less stretch and
   more islands. foil cannot be interrupted: after Cancel the run waits
   `UiJob.CancelSeconds` (5 s) for it, then ends as cancelled and leaves it to
   finish on its own, unused, with script reloads held until it has. Overlap
   repair, Merge islands (which still packs
   through xatlas), final normals and the bake run on foil's result unchanged.

   *Fine-tuning* exposes the xatlas chart options: *Island growth* (max cost: lower =
   more, smaller islands), *Avoid bends* (normal deviation), *Cut at hard edges* (normal
   seam weight), *Straight borders* (straightness), *Compact islands* (roundness),
   *Passes* (iterations), *Largest island area* and *Longest island border* (source
   units, 0 = unlimited), *Rotate islands*, *Align to 4×4 blocks* and
   *Best packing (slow)* (brute force). Texture size and padding set the atlas.
   The measured balanced chart default uses max cost 2, normal deviation 2,
   **roundness 0.5**, straightness 6, hard-edge seam 4 and one iteration.
   Rotation is on; block alignment and brute force are off. Previously saved
   values stay intact. **Defaults** of the Fine-tuning applies these
   chart/packing defaults and the default Normal weighting and Normal smoothing,
   while preserving texture size/padding, optimizer
   toggles, hard edges, mesh and bake settings. See the
   [settings comparison](../Uv/XATLAS_DEFAULTS.md) for the corpus and tradeoffs.
   **Fewer islands** is enabled by default, including restored settings.
   It compares the requested unwrap with up to two chart-growth alternatives
   (max cost 5, normal deviation 2, roundness 0.01, normal seam 4, one iteration,
   straightness 6 or 10). It accepts a result only if neither the total island
   count nor the number of small islands (up to eight triangles) increases and
   at least one decreases. Area-weighted mean conformal stretch must stay below
   the greater of 1.15 or 110% of the original value; worst stretch must stay
   below the greater of 4 or 110% of the original value. Collapsed or flipped
   triangles within a chart reject the alternative. A normal seam weight of
   1000 (an explicit seam constraint) remains unchanged. Explicit island
   area/border limits, packing and mesh geometry are preserved. Final normal
   creases do not add chart seams. The work
   runs on the unwrap worker, with cancellation between native passes; the
   status reports before/after island counts. Turn it off to use only the
   manually configured chart settings. Automatic charting still chooses its
   own seams; this control does not specify anatomical seams on a head or suit.
   **Merge islands** (off by default) runs after the fragmentation search and
   deterministically merges adjacent island pairs: a Procrustes similarity
   (rotation + uniform scale + translation, no mirror) fits one chart's UVs onto
   its neighbour through the seam vertices, and the seam is snapped bit-exact onto
   the acceptor's UVs. The two candidates it makes, their limits, what the atlas has
   to pass and how often it is packed are in
   [what the code does now](../Uv/CHART_MERGE.md#what-the-code-does-now).
   Before repacking merged charts through xatlas, a bounded distortion relax
   runs on the resulting UV islands. Relax moves
   free UV vertices while keeping joined seam copies exactly colocal, preserving
   each island's UV area, and accepting only non-increasing mean/worst stretch
   with a complete zero-overlap scan. Existing cuts and unsupported topology are
   skipped. It runs only after an accepted merge; the xatlas charting settings
   and unmerged unwrap stay as configured. The
   [relax comparison](../Uv/CHART_MERGE.md#relax-after-the-merge) measures what it gains.
   Tangent frames are rebuilt
   from the final atlas layout — covering the fit rotation, the seam snap's
   per-vertex displacement and the packer's per-axis stretch alike — and any
   anomaly reverts to the unmerged unwrap. Adds one xatlas pack pass on the
   worker.
   Baking first fills that padding, then applies **Extra bleed (px)**
   (default 64, 0 disables the extra pass). Dilation extends all maps into the
   remaining background from the nearest filled pixel within the additional
   radius, without changing island pixels or averaging normal-map directions.
   It also applies to Texture AO and is included in previews and saved maps.
5. **Bake** — **Bake left-out parts** (default off) projects from the full
   captured source before the small-part/rod filter. Small bolts, pipes and
   cables can contribute materials, normals, vertex colours and lighting to
   the retained shape even though they were removed from Remesh. In *Keep
   hierarchy*, this includes fully filtered renderers under the source root;
   donors are rebased into each target node's space, without the faces no ray of
   that node can reach, so that a part costs its surroundings and not the model
   (`RemeshBaker.SourceReach`; a bake that asks about the whole model keeps it all:
   lit, with vertex colours, or with the ground of the occlusion). Which way the
   faces look is probed once on the whole model. The captured texture
   readbacks are reused. Changing this option requires only another Bake,
   and the cage preview uses the selected donor. Projection reach and backface
   rules still apply; the option does not restore removed geometry to the shape.
   **Use the GPU** (default on where compute shaders exist) runs
   the geometry queries — the projection rays and the nearest-point fallbacks —
   on the GPU through `Shaders/BvhQueries.compute`, the same BVH as the CPU with
   the same filters and the same hit records, so the result is the one the CPU
   path produces, usually several times faster on large atlases; the atlas is
   processed in bands of rows (sample requests built on workers, answered in one
   dispatch per batch, evaluated on workers), and the status says which path
   ran. *Search distance* (fraction of the source bounds diagonal),
   *Samples per pixel* (1, 4, 9 or 16; stratified supersampling that also covers
   texels only partly inside an island, for clean chart edges and less aliasing)
   and vertex color transfer: *Vertex colour* and *Vertex alpha* copy the
   source vertex colors, interpolated at the nearest source surface point, onto
   the result mesh independently. Missed covered texels are magenta, not silently
   patched with unrelated material data. Projection rays are cast along a smooth
   welded "cage" direction, not the vertex normal: UV-island hard edges leave
   chart-border normals one-sided, and rays along them would sample a displaced
   source point, baking artifact bands around every island. The tangent-space
   normal map is still encoded against the vertex normal the result mesh shades
   with, so hard island borders keep their crisp silhouette while the interior
   stays clean. The cage is built **per face corner and per side**: the corners
   meeting at one position are clustered by the hemisphere their face normals
   share (within 120°), and only one cluster's corners are averaged (face area ×
   corner angle) and Laplacian-smoothed together over the cluster connectivity
   (**Smooth directions**, 0–10 passes, 2 by default). UV-chart and crease splits
   weld back into one smooth direction as a plain cage does, but a double-sided
   sheet — the wall of a non-closed source, thinner than a voxel cell and
   collapsed to zero thickness by the simplifier, both windings on the same
   vertices — keeps a front side and a back side, where a position weld would
   sum two opposite normals to nothing and normalize the noise (rays leaving at
   180° from their face, preview shells spiking across the whole model). Every
   corner direction is checked against its own face and falls back to the
   unsmoothed side, then to the face normal, so no ray starts behind the surface
   it belongs to. **Adapt search distance** (default on) replaces the one global
   ray travel with a per-side reach: each side casts along its direction both
   ways (then asks for the nearest point) to measure where the source actually
   is, doubles that for oblique surfaces, clamps it between 1× and 8× the
   projection distance and smooths it over the side connectivity, never below a
   side's own need — a cage that hugs the source where the decimation stayed
   close and opens where it drifted, so fewer texels miss without deep rays
   everywhere. Rays only accept source triangles facing them (front-face
   filter): a plain closest-hit ray travels twice the reach through the target
   and pierces thin walls, sampling the far side's texture as periodic mirrored
   patches; the filter's orientation comes from a probe that looks at the
   source from OUTSIDE — rays cast from a sphere around it toward its centre
   meet an outer surface first, and that triangle's winding against the ray
   gives the answer whatever the target's density — and it stays off when
   fewer than 70% of the rays agree (open sheets, mixed winding). Two-sided
   source faces (see *Back sides*) pass the filter from either side and
   cast no vote in the probe. **Show search
   distance** (the right column drives the canvas's shared 3D
   view — switch the canvas to **3D** at its bottom centre) draws the projection
   limits — every corner pushed ±its reach along its cage direction, one line
   per welded side pair, orange for the outer (ray origin) shell, blue for the
   inner (ray end) shell — live from the current distance, smoothing and fit
   (the fit builds a BVH of the source once per capture), so the settings can be
   tuned before re-baking; a double-sided sheet shows both of its shells. Each
   shell's offset stops short of self-intersection (cast against the surface
   itself), so a tight concavity shows a pinch instead of folding through to the
   far side.
   For the *Box per part* and *Rough hull* shapes the cage is replaced by **proxy
   projection**: every texel casts straight along its face normal from just
   outside the proxy, as deep as **Search depth** allows (a fraction of
   the capture diagonal, 0.1 by default), and takes the first source surface it
   meets, so each proxy face shows what sits behind it; a ray that meets
   nothing falls back to the nearest surface within the same reach, so a hull's
   rounded corner still picks the wall beside it. Keep the depth short: a deep
   look sees across courtyards through the block and costs a whole BVH
   traversal per empty texel. Texels that find no geometry within reach (the
   empty corners of a box around an L-shaped building) are written
   with **alpha 0** in the color map and filled from the nearest hit texel, and
   the Bake stage and the box Result say what share of the texture they are, with
   *Search depth* as the setting for a smeared side — a shader that clips on alpha
   turns the proxy into a silhouette-correct impostor. **Show search distance** is
   not offered for these shapes: there is no cage to draw. **Tint by vertex colour** multiplies
   the baked albedo by the source's interpolated vertex color (RGB, read as
   linear, the way vertex-tinting shaders do), independently of the vertex color
   transfer toggles. It is on by default and does nothing on meshes without
   vertex colors; turn it off for shaders that ignore the vertex color.
   **Bake mode** selects what lands in the maps: *Materials* transfers the source
   maps; *Lit look* (Beauty in the code) bakes the object as the player sees it — realtime/mixed light
   with hard ray shadows, the renderer's lightmaps (sampled at its UV2, decoded
   as below), ambient (flat, trilight or the ambient probe) and reflection probes
   (equirectangular readbacks, roughness-lerped) all folded into one lit
   **BaseColor** texture. Baked-only lights are skipped for lightmapped faces, so
   nothing is counted twice; unlightmapped faces get albedo × (direct + ambient) +
   emission, lightmapped faces get albedo × (lightmap + realtime direct) +
   emission — Unity lightmaps store irradiance, which the Lit shader multiplies
   by the material's albedo at runtime, so the bake does the same. Specular is
   view-dependent and is baked for the scene view camera's position at bake time.
   Scene lighting is captured once in world space and every capture space (the
   weld, or each keep-hierarchy node) converts into it, so light ranges, shadow
   distances and probe bounds stay in world units whatever the source's scale.
   Shadow rays test the source's own geometry and the rest of the scene's shadow
   casters (enabled, LOD0, casting shadows — captured geometry-only, nearest
   renderers first up to a 4M-triangle budget), so a neighbouring building, a
   canopy or a sibling keep-hierarchy node shadows the source as in the game;
   the Console lists what the snapshot held. Lights honour their culling mask
   per captured renderer layer: a light that does not reach the object's layer
   neither lights nor shadows it. A light's colour temperature and the space its
   intensity is counted in follow the project's settings, as in the lightmapper
   (`RemeshBeauty.LightColor`). Reflection probes are blended the way the
   runtime does — weight 1 inside a probe's box, falling to 0 across its blend
   distance, the two highest-importance probes sharing the sample and the
   environment reflection (the custom cubemap, or the reflection Unity
   generated from the skybox) taking the rest; a probe whose box and blend band
   end short of the model is not read. Each is decoded by its own HDR decode
   values, which carry its intensity and, on platforms that encode reflections
   (RGBM, dLDR), undo the encoding.
   Lightmaps are read only for a Beauty bake, right before it runs, and only
   the region each renderer occupies (its lightmap scale/offset rect, one texel
   of padding); a region above 2048² texels is downsampled to fit. The regions
   are asked of the GPU together, up to 2048² texels at a time, and awaited
   without holding the editor. The
   float readbacks are released when the bake ends — the capture itself keeps
   just the texture references, so Materials bakes never touch the lightmaps.
   In *Keep hierarchy* each part reads its own regions and drops them after its
   bake, which bounds the memory; with *Bake left-out parts* every part projects
   from the whole model, so its regions are read once and shared by all parts.
   The saved material becomes the pipeline's unlit shader (**Unlit/Texture** in
   Built-in, **Universal Render Pipeline/Unlit** in URP) with that one map (the other maps
   still export alongside); the 3D preview renders beauty results unlit, exactly
   like the saved material.
   A lightmap is decoded by the active target's Lightmap Encoding, as the game's
   shaders decode it (`Shaders/RemeshLightmapReadback`): a texture imported as a
   Lightmap holds it (RGBM, dLDR, or none at High Quality), any other is light as
   it stands. In a Gamma project the light is turned linear, as the bake counts.
   Bakery setups work through the same path: a map of it that is imported as a
   Lightmap is decoded like Unity's, any other (its plain 8-bit output) is taken
   as it is; the separate direction texture is not needed (the colour already is
   that surface's irradiance), and shadowmask lights contribute through their
   realtime component with the bake's own ray shadows standing in for the mask.
   In directional mode the bake reproduces the game's exact lightmap response —
   URP's `SampleDirectionalLightmap`: the encoded dominant direction is dotted
   with the surface's world normal as a half-Lambert and divided by the texel's
   rebalancing coefficient — not a flat colour, so oblique surfaces shade the way
   they do in play. Reflections follow the game's specular path too — URP's
   box-projected probe direction, the prefiltered probe mips selected by the
   r(1.7−0.7r)·maxMip remap, and `EnvironmentBRDFSpecular` (surface reduction,
   grazing term, Schlick Fresnel) — and all lighting, lightmap response and
   specular alike, reacts to the source's normal map, as it does in play.
   With the **RemeshDiag** log filter enabled, every bake also prints its health
   counters to the Console: welded cage positions and split copies, cage sides
   and double-sided positions, vertices whose normal sits >30° off their cage
   (max deviation: it compares the cage with the shading normal, so a large one
   is no fault by itself), the longest fitted reach as a multiple of the projection
   distance, nearest-fallback projection samples,
   front-face filter state, two-sided source face count and the normal map's tilt statistics (mean/max angle
   from flat, texels >45°); a map dominated by extreme tilts additionally raises
   a warning.
6. **Save**. **Save as New Model** in the Result box (**Export New FBX** under the
   column does the same) writes into a `remesh` subfolder next to the source model's
   asset (its FBX/prefab, or any mesh asset under it), created if missing;
   scene-only sources fall back to a folder picker. A unique output folder
   inside it contains the model, material, prefab and
   BaseColor/Normal/MetallicSmoothness/Occlusion PNGs plus a linear
   half-float Emission EXR, left out where nothing of the part emits. After it the tab offers to show the prefab, to place it
   where the original stands in the scene (a replaced source's result takes the
   original's rotation and scale, which its FBX does not hold) and to open LOD Gen, UV2 Transfer or Collision on it.
   **Replace Source FBX…** (**Overwrite FBX** under the column) writes the result over the
   source's own file instead: its LODs, collision meshes, other objects, animations and
   saved UV2 are gone from it, and the question before it counts them. There is no Undo.
   A failure after the file was replaced (its import, the prefab) says that it is
   replaced; the result stays in the tab and can still be saved as a new model.
   *Normalize transform* (default on) bakes the source root's
   world scale into the saved geometry — real size, identity transform — with
   normals and tangents taking the inverse scale and the winding flipping on a
   mirroring determinant; off keeps root-local geometry and carries the scale
   on the saved transform instead. The RemeshDiag bake summary also reports
   the source/target bounds-diagonal ratio and warns when it drifts from 1.
   - With **com.unity.formats.fbx** installed the model is exported as a binary
     **FBX** (mesh `Name_LOD0` with the generated normals — including UV-island
     hard edges — UV0, tangents and transferred vertex colors), a prefab that
     instantiates the FBX with the curated material assigned, and the `.mat` next
     to it. The FBX importer is set to not generate its own material, so the
     folder stays curated. The FBX links the exported maps as files; Mesh Lab
     never embeds textures in an FBX.
     Material identifiers inside the FBX are unique ASCII `MeshLab_Remesh_N` keys;
     the `.mat` filenames still use the parts' unique readable names. The imported
     mesh/material links and importer remaps determine assignment, not renderer
     order or transformed node names. Every imported part must have one submesh and
     one distinct expected material; an ambiguous link stops prefab creation.
   - Without the FBX package the mesh is saved as a Unity `.asset` plus the same
     material, prefab and maps.

Native work (remesh, simplify, unwrap) and CPU projection run off the main thread.
Texture snapshots and Unity mesh/asset APIs stay on the main thread, a few ms a
frame (`RemeshFrameSlice`): the model is read a mesh and a submesh at a time, the
lightmaps a region at a time, the light around the model a probe's level and a shadow
caster at a time (`RemeshBeauty.CaptureAsync`). What is worked out of the arrays, the capture itself
and the arrays of every preview mesh (`RemeshMeshData`), is made on a worker, and the
main thread only sets them on a `Mesh`.

## Code layout

- `Editor/Tools/RemeshBakeTool.cs` — the tab: source selection, per-stage
  settings and buttons (`.Stages.cs`), the result and its save (`.Result.cs`), the
  right-column previews.
- `Editor/Remesh/RemeshPipeline.cs` — the stage machine. The work unit is a node
  (capture → voxel → simplified → unwrapped → baked); the weld is one node in
  root space, keep-hierarchy one node per renderer, and every stage runs the same
  loop. Owns every mesh and preview texture it creates; `ClearFrom(stage)` drops
  a stage and everything after it, and a stage that was cancelled or failed is
  dropped the same way; `Key`/`IsStale` drive the "(settings changed)" markers. A run
  with an emptied Source field works on the model that was read, and one that has no
  model to read is refused before anything is dropped.
- `Editor/Remesh/RemeshSourceWatch.cs` — whether the model still is as it was read, for the
  tab, which asks at every repaint: the state is read in short steps after a change of the
  scene and every two seconds while the tab is drawn (`IsStaleBy`). A run does not go by it:
  `RunUpTo` reads the state itself before it says which stage comes first.
- `Editor/Remesh/RemeshSource.cs` — `CollectRenderers` (the one filter for both lanes),
  `Capture` (`RemeshSource.Capture.cs`: geometry, materials, textures and lightmap
  references in a given space; `CaptureAsync` is the same read in short steps; what
  the parts of one read share, a mesh or a texture, is read once through
  `SharedReads`; `ReadLightmaps`/`ReleaseLightmaps` around a Beauty bake).
- `Editor/Remesh/RemeshNative.cs` — the P/Invoke bridge and the post-unwrap normal /
  tangent regeneration.
- `Editor/Remesh/FoilUnwrap.cs` — the foil alternative of the Unwrap stage: turns foil's
  per-corner UVs into the same split-vertex geometry the xatlas path returns;
  `Editor/FoilNative.cs` — the P/Invoke bridge to `meshlab_foil` (`Native~/foil`).
- `Editor/Remesh/RemeshBaker.cs` — the CPU projection; `Editor/Remesh/RemeshBeauty.cs` — the
  scene lighting snapshot for Beauty bakes; `Editor/Remesh/RemeshShadowCaster.cs` — a
  renderer around the model as its shadow rays need it.
- `Editor/Remesh/RemeshExporter.cs` — the save: maps, materials, meshes, prefab or FBX,
  one path for the weld and for hierarchy nodes.
- `Editor/Remesh/RemeshPreview.cs` — the 3D / UV / Maps previews.
- `Editor/Core/Geometry/MeshGeometry.cs` — the shared geometry routines every
  projecting or baking tool uses (face normals, bit-exact position welding,
  Fibonacci sample directions, 2D barycentrics, some triangles of a mesh on vertices
  of their own, signed volume, the distance between boxes);
  `Editor/Core/Geometry/GpuReadback.cs` — the one GPU → CPU texture readback (blit
  through an optional material or sub-rectangle into a linear temporary, then
  ReadPixels). Spatial queries are `Editor/Core/TriangleBvh.cs` (3D: binned-SAH build,
  watertight two-sided ray test, nearest point, normal- and facing-filtered,
  either-side masks) and `Editor/TriangleBvh2D.cs`
  (UV space); `Editor/Geometry/GpuBvh.cs` is the same tree on the GPU with the
  same queries in batches (`Shaders/BvhQueries.compute`), and
  `Shaders/BvhTraversal.hlsl` is the one traversal every compute kernel includes
  (the vertex-AO kernel binds the tree through `GpuBvh.Bind`). No tool carries
  its own copy of any of these.

## Geometry implementation

`Native~/src/remesh.cpp` uses meshoptimizer v1.3
(`9e1f07b159d3cb777f1c67ed31fc11fd117986f4`, 2026-09-25), pinned by full commit SHA.
The reviewed copy of its remesher in `Native~/third_party/meshoptimizer/` keeps
byte grid offsets for resolutions up to 256 and uses 16-bit offsets from 257 to
1024. The default remains 128. The grid alone uses 256 MiB at 512 and 2 GiB at
1024; surface data and intermediate mesh buffers add to that. Resolution means
cells along the longest axis, and the five-million-triangle output budget still
applies. Native libraries must come from the completed `build-native.yml` run.
Staged exports (ABI 3) run voxel remesh + position weld (`meshLabVoxelRemesh`),
simplifyWithUpdate with the selected regularize/fold/prune options plus degenerate
cleanup (`meshLabSimplify`), and averaged normal generation + xatlas unwrap
with explicit chart/pack options (`meshLabUnwrap`, which also returns each
vertex's island). The original one-shot `meshLabRemeshBuild` remains for the
native tests. The unwrap vertex layout is sixteen float32 values — position,
normal, UV0, tangent (xyz direction plus ±1 handedness) — with the tangent
regenerated by `meshopt_generateTangents` (MikkT-compatible) from the final
atlas layout, so the bake, the preview and the saved mesh all encode against
one basis; corners that disagree duplicate their vertex.
Every generated intermediate mesh receives averaged normals and missing UV0
gets normalized local XY. The native unwrap runs with crease PI and smoothing
zero, independent of the final normal settings. `Editor/Geometry/RemeshNormals.cs`
applies those settings in C# **after** UV generation and candidate selection.
*Smooth* groups chart-border copies by position and native averaged normal;
*UV islands* accumulates within the native vertex splits. Angle modes build
connected corner fans across manifold edges below the crease threshold, with
the combined mode also stopping at chart borders. Render vertices shared by
different fans are duplicated with their position, UV, chart and tangent
handedness preserved. Normal smoothing runs over the same normal groups.
The *Normal weighting* option selects the accumulation weight — face area
(meshopt's own), corner angle, or both multiplied (the Blender Weighted
Normal modifier analog). Tangents are re-orthogonalized against the final
normals so the saved frame matches the one the bake encodes against.

After a chart merge the tangents are rebuilt from edges scaled to the model's
size, and a direction is refused for being invalid, never for being short: an
absolute squared-length threshold kept the pre-merge tangents on a model 5 mm
across and left pale lines along the removed seams (2026-10-05). Encoding each
sample independently and optimising the filtered edge agreement did not remove
those lines.

UV overlap repair must finish before the atlas is accepted. Its ordinary and
high-precision packs wait for the shared xatlas repack session on the Remesh
worker, with cancellation available while waiting. This leaves the Editor free
to finish an interactive owner. A waiting cancellation never releases or destroys
that owner's atlas. Optional merge and public repack calls retain their immediate
busy rejection. The existing overlap, stretch, padding and cost gates still apply.
Cancel also ends a pack that is running: its atlas is an `XatlasAtlas`, which asks the
library to stop and clears the request before the session goes to the next pack.

v1.3 removed the non-functional Thicken flag and renumbered `meshopt_RemeshShell`
and `meshopt_RemeshSolve`. The bridge keeps its own flag bits (1 = fit source
surface, 2 = two-sided shell) and maps them by name, so the C# ABI is unchanged;
the native test pins that mapping.

Each job owns its own xatlas instance and result handle, independently of the
legacy global repack bridge. C# always destroys the handle, including cancellation
and failure. Native exports use a version probe and capacity-checked copies.
The intermediate mesh is limited to five million triangles.

Native binaries must be rebuilt by **Build Native Libraries**. Its push job
publishes Windows x64, Linux x64 and universal macOS binaries into the branch;
its PR jobs compile/test without publishing. An old binary fails the capability
probe with an actionable message instead of invoking a missing entry point.
Existing bridge signatures and existing UV2 transfer behavior are unchanged.

## Material transfer

For every covered destination texel, the CPU traces from the destination surface
plus its normal offset back toward the source. A miss falls back to a bounded
nearest-point query. Barycentric source UV0 selects the original submesh material.
Normal maps are decoded on the GPU before readback and transformed from source
TBN to destination TBN. Metallic/smoothness, occlusion and emission stay separate
from base color. The output normal map is imported as a Unity normal map.

The bake and the Textures view store canonical RGB normals. The lit 3D view of the result uses
a separate linear GPU texture packed for the active shader decoder. Android's
DXT5nm setting enables AG decoding in URP, so its preview places normal X in alpha;
feeding a raw RGB texture with alpha 1 would make lighting depend on chart tangents.
Built-in and URP use their respective decoder precedence. The preview cache follows
the active target, normal encoding and pipeline, and releases its owned textures
when invalidated. This conversion does not alter baked bytes or PNG export.

GPU surface queries use bounded 65,536-query chunks; CPU bands remain at 16,384.
`RemeshDiag` reports band/query/dispatch counts and stage timings, including Editor
scheduling and asynchronous readback waits. GPU performance depends on query count
and Editor scheduling; it must be measured against CPU with identical bake inputs.

Material textures are read at their imported dimensions, without the web demo's
1K rescaling. The textures of one capture, the weld or one part of a hierarchy, have
a 512 MiB limit (HDR emission costs 16 bytes per pixel); parts that show the same
texture share its pixels. Source color maps retain sRGB byte precision and are interpolated in
linear space; normal/data maps use linear bytes. Emission readback/export uses
floating point. This does not recover detail already lost to source import
compression or max-size settings.

## Boundaries and current limitations

- Experimental triangle remeshing, not animation-ready quad retopology. Thin
  sheets, tiny gaps and adjacent disconnected parts can collapse or merge.
- **Keep hierarchy** (`RemeshSettings.keepHierarchy`) splits the capture at the
  renderer level: every node the weld would have folded in runs the whole
  voxel → simplify → unwrap → bake chain in its own local space, and the save
  rebuilds them as children of one root prefab at their captured root-relative
  transforms, each with its own baked material. The source root's scale stays on
  the prefab root (so *Normalize transform* is weld-only and says so). The 3D view shows
  every part, and *Part* picks the one shown closely. Node granularity = the renderers
  of the capture scope (the same list the weld captures); each renderer is its
  own node, so nothing is captured twice. A node's capture space is the TRS the
  save restores, so a sheared renderer matrix (rotated child under a
  non-uniform parent) folds its residual into the captured geometry.
- No skinning, blend-shape, alpha cutout/transparency, parallax or detail-layer
  transfer. Shaders other than Standard and URP/Lit bake base color, normal,
  occlusion, emission and scalar metallic/smoothness from common property names;
  every such downgrade is logged as a warning. Result materials target Built-in
  and URP; HDRP export is not implemented.
- Unity's meshes and textures are read on the main thread, in steps of a few ms; one
  very large mesh or lightmap region is a step of its own.
- Cancellation is observed after the current native remesh/unwrap completes,
  and throughout CPU projection. Assembly reload is deferred while the job owns
  native resources. A run goes on behind another tab; its Cancel stands in the strip at
  the bottom of the window. Closing the window or a script reload stops it.
- UV0 is newly generated; this feature does not generate/transfer lightmap UV2.
- Output color/normal/material maps use 8-bit PNG; emission is half-float EXR.
- A save as a new model creates assets, not a scene replacement. Asset export is not scene Undo;
  use the generated folder as the unit of deletion. A failed export rolls it back.
- Unity visual QA remains required before release: native and static checks alone
  do not establish shader, material or imported-normal-map correctness.

## Validation

Native tests require no Unity license:

```sh
cmake -S Native~ -B build -DCMAKE_BUILD_TYPE=Release -DMESHLAB_BUILD_TESTS=ON
cmake --build build --config Release
ctest --test-dir build -C Release --output-on-failure
```

The native test runs the complete cube → remesh → simplify → normal → UV pipeline,
checks finite data, normalized normals/UVs and valid indices, verifies the target
budget under relaxed error, repeated owned-handle cleanup and invalid input/copy
capacity rejection. It also runs every solve/shell flag combination and requires
the two-sided shell of the closed cube to be larger than the solid remesh, so a
flag that stops reaching meshoptimizer fails the build. The staged exports are
tested separately: voxel output copy and capacity guard, error-limited
simplification collapsing the flat cube faces far below the voxel density,
rejection of unknown flags and malformed unwrap options, and an unwrap whose
indices, island ids and UVs are all in range. CI runs it on all three native
platforms.

Unity Test Runner: `RemeshBakeTests` covers UV raster barycentrics, separate material
channels/HDR emission, source-normal to destination-tangent projection, image
sampling/wrapping, coincident-surface projection and cancellation, multisampled
coverage of a chart thinner than a texel, independent vertex color/alpha transfer,
UV-island hard edges and source-root selection following. Run these in
Unity 6000.0+ after the native binaries are updated. The repository's Unity CI is
license-gated; a skipped job is not a passed compilation/test run.

`RemeshPreviewNormalPackingTests` renders the actual Result material against an
independent mesh-normal control, including neutral/tilted normals and rotated or
mirrored chart tangents. Run the graphics fixtures with Android DXT5nm and XYZ
normal encoding, and Built-in and URP. They also check canonical Maps bytes,
texture ownership and render-target restoration. `RemeshProjectionSurfaceTests`
checks mixed ray traversal and hit/miss slots across the GPU chunk boundary, plus
the actual Unity compute compiler's uninitialized-variable diagnostics.

Manual gate: textured multi-submesh prop, nested transforms including negative
scale, normal-mapped high-poly with bevels, thin sheet, LODGroup, 4K source texture,
missed projection, cancel/tab switch, each hard-edge mode, every preview view, a
Read/Write-disabled FBX, a non-Standard shader, and export/reimport in Built-in and URP.
Compare actual rendered output against the source and confirm the source assets
remain byte-for-byte unchanged.

Source-texture waits in Prepare use `GpuReadback.AwaitReadbacks`, as the Baking
readback path introduced in #1077 does. Cancel abandons only the wait; pending
GPU callbacks still release their render textures and observe late failures.
Unpublished captures are never reused by the next run. This does not force-release
an unanswered GPU request or establish GPU/device-loss behavior without Unity.
