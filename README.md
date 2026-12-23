# Mesh Lab

Unity Editor tool suite for lightmap UVs, LODs, collision meshes, remeshing with material and lighting bakes, vertex colour baking, prefab assembly and mesh hygiene — in one window with a shared UV | 3D canvas.

Current release: **1.1.0** (see [CHANGELOG](CHANGELOG.md)).

## Overview

Open the window with **Tools → Mesh Lab → Open Mesh Lab**. The toolbar selects a tab; the sidebar shows that tab's controls; the canvas in the middle shows the current LODGroup's meshes as a UV layout or as a lit 3D view.

| Tab | Purpose |
|-----|---------|
| **UV2 Transfer** | Build a UV2 lightmap layout by repacking the UV0 shells of LOD0, then transfer it to the other LODs (or only build it, for meshes without a LODGroup); export to FBX or the sidecar |
| **LOD Gen** | Generate LOD meshes from a screen error with meshoptimizer, shape edges and UV2 seams kept; create the LODGroup |
| **Remesh & Bake** | Experimental: voxel remesh → simplify → new UV0 → bake materials or the lit scene onto a fresh low-poly model, saved as FBX / mesh + material + prefab + maps |
| **Foliage Normals** | Build a smooth voxel envelope with uniform proxy triangles, or use a sphere/open hemisphere, then transfer normals to selected leaf cards; preview, Undo apply and separate mesh assets |
| **Collision** | Collision meshes from any LOD: a method per part of the model (a proxy of its own elements, a wrap, a compound of a few convex shapes, one convex shape, a LOD, joined or none), one simplified non-convex mesh, or a convex decomposition (CoACD, V-HACD for parts that are not closed) |
| **reStruct** | Edit a model's FBX in place: move the pivot of the model or of a part (drag it in the Scene view, type it, or snap it to the bounds or to a vertex), drag nodes under others, rename them and add empty nodes, written in one go; the instances in scenes and prefabs stay where they were |
| **Prefab Builder** | Hierarchy, LOD levels, split / merge by material and collision of a prefab in one place, with edge and problem previews in the 3D view |
| **Cleanup** | Scan and fix mesh, material, collider and scene hygiene after UV, LOD, collision and FBX operations |
| **Prepare** | Prepare FBX models, prefabs and scene objects for the game through their recipe: validate, importer preset, materials, colliders with surfaces, prefab variant; Preview, then Apply |
| **Light Probes** | Light probe placement for interiors: calculate the rooms, edit the draft in the Scene view, write it to a LightProbeGroup; dark probes after a bake, a text report of a calculation |
| **Baking** | Vertices: AO (GPU hemisphere depth sampling) and Colours (a layer stack; a solid colour is one solid layer) with FBX + Prefab Variant export; Textures: AO into the target's UVs |
| **Texture Packer** | Albedo, MRCA and Normal textures assembled from whole RGB images or selected source channels, with shared dimensions and TGA RLE export |
| **Diagnostics** | Parameter sweep, multi-model benchmark, log filters, hierarchical probe, FBX metrics (debug UI only) |

## The canvas: UV | 3D

Mesh tools share one canvas with a **UV | 3D** switch at its bottom centre (also `Tab` over the canvas), remembered across sessions. Texture Packer uses the full area below the tabs for its image inputs and outputs.

* **UV** shows the preview LOD's UV layout: shells, wire, island borders, UDIM tiles, spot picking, a checker or texture background.
* **3D** is an orbitable lit view of the same meshes (drag orbits, middle button / alt-drag pans, scroll zooms, `F` or a middle double-click frames) with *Shaded* (scene materials), *Vert Colors*, *Normals*, *Tangents* and *UV0–UV3* shading, offered only where a mesh carries the data, a wire overlay and a Lit toggle.
* Tools feed the canvas: Remesh & Bake shows its stage result and cage there, Prefab Builder paints its edge classes and problem dots, and the result's UV layout is drawn on the model.
* **UV quality** gives an approximate 0–100 lightmap assessment of the displayed UVs. Click for bbox packing, stretch, density spread, defects, LOD0 correspondence and an occupancy map. Ordered Reverse detail overlaps are listed separately. [Measurements and limits](Documentation~/LIGHTMAP_UV_QUALITY.md).

## Texture Channel Packer

Open **Tools → Mesh Lab → Open Mesh Lab**, then select the **Texture Packer** tab to
build Albedo, MRCA and Normal textures from PNG/JPG/TGA/PSD/TIFF files anywhere on disk.
Sources are read without copying or importing them into the project. Choose whole
RGB or individual source channels (including alpha), resize to shared X/Y dimensions
with a default 1:1 lock, and save 32-bit TGA RLE. Naming supports an optional `T_`
prefix, suffix dropdowns, and the selected FBX's name/folder with leading `SM_`
removed. See [inputs, channel selection and export](Documentation~/TEXTURE_CHANNEL_PACKER.md).

## UV2 Transfer

The UV2 pipeline preserves the existing UV0 shell structure and uses it as the basis for a new UV2 layout suitable for lightmapping.

* UV0 shells are extracted, packed with padding, and written to LOD0 as UV2
* UV2 is transferred to the other LODs by UV0 shell correspondence
* Seam-aware optimisation reduces artefacts from vertex splits

Best results come from LODs that keep a closely matching UV0 layout.

### Setup-tab pipeline

The **Setup** tab presents the pipeline as a numbered list of toggleable stages, each with its own settings underneath:

1. **Analyze UV0** — diagnose seams and shell count.
2. **Weld UV0** — merge false-seam vertices via source-guided weld.
3. **Symmetry Split** — split mirrored / overlapping UV0 shells in the source.
4. **Repack (xatlas)** — pack the source UVs into a clean UV2 atlas; auto-resolution from texel density by default.
5. **Transfer to LODs** — propagate UV2 onto every included target LOD.

**▶ Run Full Pipeline** executes every enabled stage in order, asynchronously: progress streams to the status bar and Unity's Background Tasks panel, and Cancel works mid-flight, including inside the xatlas pack and the shell transfer. Each stage row then shows `…` running, `✓` success, `✗` failed or `⏭` skipped.

### Without a LODGroup

A model without LODs (an interior part, a prop) needs no LODGroup. Select a mesh, or a GameObject whose children hold the meshes and press **New UV2 without LODGroup**: every active mesh under it outside a LODGroup, collision meshes left out, counts as LOD0. Stages 1–4 run as for a LODGroup's source LOD and build one new UV2 atlas for them (one atlas per mesh with **Atlas per mesh**); Transfer is left out, and **Apply UV2** follows in Setup. Selecting one of its meshes keeps the model, as selecting a LOD keeps its LODGroup. When LOD objects are found next to the mesh, Setup offers **Add LOD Group** to transfer to them instead.

### Saving

* **Apply UV2** writes the result to the working meshes.
* **Save to Sidecar** persists UV2 (and collision hulls) in a `_uv2data.asset` next to the FBX; the asset postprocessor replays it on reimport, so the FBX stays untouched.
* **Export FBX** writes the FBX with the new channels, the LOD hierarchy and the collision meshes, atomically, and relinks the scene afterwards.

## LOD Generation

* Generate LOD meshes from LOD0 with the LOD core (meshoptimizer): each level as light as an error of about a pixel at the height it starts to show allows, shape edges and texture / lightmap seams kept, the triangle ratio a ceiling
* Each level reports its triangles, its measured error and what held it; see [how the generator works](Documentation~/LOD_GENERATOR.md)
* Detects LOD siblings (as siblings or children) and creates the LODGroup; a root that already carries a mesh is moved into a `_LOD0` child
* Generated LODs are saved as `.asset` files and optionally added to the LODGroup

## Remesh & Bake (experimental)

Build a new low-poly static model with fresh UV0 and reprojected maps from a high-poly source: static or posed skinned renderers, Read/Write-disabled meshes included (source importers are never touched).

* **Four re-runnable stages** — *Voxel remesh* (shape: LOD0 voxelisation, an oriented **Bounding box** per renderer, or a coarse voxel **Hull**), *Simplify* (error-driven, optional regularisation and small-part pruning), *Normals & UV* (Smooth / Angle / UV islands hard edges, xatlas chart and pack options), *Bake* (1–16 samples per texel, vertex colour / alpha transfer, vertex colour tinting the albedo). Each stage has 3D, UV and map previews.
* **Part filter** drops connected pieces under a size threshold or thinner than a cross-section threshold (pipes, cables, bolts) before any shape; **Highlight capture in Scene** paints what the remesh will see, live with the sliders.
* **Materials bake** reprojects base colour, normal, metallic/smoothness, occlusion and emission from Standard and URP Lit materials (other shaders bake from common property names with a warning).
* **Beauty bake** bakes the lit view: the renderer's lightmaps (RGBM / HDR / Bakery decoded, directional response), realtime and mixed lights with hard ray shadows that also test the rest of the scene's shadow casters, light culling masks, Subtractive mixed lighting, ambient and reflection probes blended as the runtime blends them. Beauty results save with the pipeline's unlit shader.
* **Keep hierarchy** remeshes and bakes every renderer as its own node and saves a rebuilt root prefab; the weld saves one `_LOD0` mesh.
* **Save** writes an FBX (or mesh asset) + material + prefab + BaseColor / Normal / MetallicSmoothness / Occlusion PNGs and an HDR Emission EXR into a new folder; Built-in and URP.

Native remeshing comes from meshoptimizer v1.3 (pinned by commit) through the bridge in `Native~/`; the **Build Native Libraries** workflow builds and tests it on all three platforms and commits the binaries. See [workflow, limitations and validation](Documentation~/Dev/Remesh/REMESH_AND_BAKE.md).

## Foliage Normals

Selected meshes and submesh/material regions are processed across all matching LODs in the same LODGroup or named sibling chain. **LOD0 proxy source** builds the proxy from the lowest available level while Apply and both Save actions include all matching levels. **Preview LOD** displays one level at a time; material references preserve the selection when submesh slots differ between LODs.

Select a foliage root in the **Foliage Normals** tab, filter triangle submeshes or materials, choose **Voxel Envelope**, **Sphere** or **Hemisphere**, then **One Click: Build + Transfer**. The root-local pipeline captures renderer correspondence and transfers explicit normals from the proxy's nearest triangles. The voxel mode scatters spheres, extracts a closed envelope, smooths it with Taubin passes, then remeshes the surface into approximately uniform triangles before transfer. **Remesh Proxy** controls target edge length, iterations, tangential relaxation and triangle budget; diagnostics compare edge/area variation and surface deviation. Sphere and open hemisphere proxies support automatic selected-geometry fitting, per-axis Object Bounding Box fitting, or manual center/radius; the hemisphere also supports rotation and an open base at the bottom of the fitted box. Bounding-box fitting stretches the surface and uses its correct smooth normals while transfer remains limited to selected faces and matching LODs. The shared 3D canvas shows cards, samples, smoothed/remeshed proxy with wire edges and before/after normals. Apply supports Undo; **Save Mesh Asset** creates separate `_FoliageNormals.asset` meshes, and **Save Separate FBX** creates `_FoliageNormals.fbx` variants through the existing document writer (requires Unity FBX Exporter and source Normals = Import). FBX saving writes only foliage normals and their tangent frames, preserving UVs, vertex colours, control points, original polygons, materials, hierarchy and excluded normals. Source geometry and transforms remain unchanged except for vertex duplication required to isolate selected faces in the working Unity mesh; the FBX keeps its original control points. See [workflow, spaces, diagnostics and limitations](Documentation~/FOLIAGE_NORMALS.md).

## Collision Mesh Generation

Three modes for generating physics collision meshes from any LOD:

### Parts (a method per part of the model)
* The default. The model is shown as a tree of its parts: a row per node that holds a mesh of the source LOD, the model itself first. Each row has a **Method**, and a row sets only what it wants different: the rest it takes from the row above, down from the model's row. What a row sets itself is in bold and listed under its settings, and **Reset to As Above** gives it back.
* **Auto** decides by what the part is: a collision mesh made by hand that is in the model is kept, a part under **Ignore Parts Under** (4% of the model) gets no collider, a part a convex shape follows within the tolerance is that shape, and the rest is a proxy on a **Static** model and a compound on a **Dynamic** one (**Body**, set once for the model). The result says why.
* **Proxy**: one collision mesh of the part's own elements, none of them cut: an element a convex shape follows becomes a box or a hull of a few corners, neighbours one shape follows are joined, and one no convex shape follows (an L-shaped block, a bent leg, a shell) stays one surface, simplified on positions alone. **Tolerance** decides the result (2% of the part's size by default); the triangles are what the part needs at it and are reported. **Max Triangles** (Fine-tuning, off by default) raises the tolerance where a part needs more, and the result says how far.
* **Wrap**: a shell wrapped around the part on a grid (**Wrap Cells** along its longest side), then simplified: for geometry with no clean parts, rubble, a ruin, parts that pass through each other. One closed skin, nothing inside; a gap narrower than a cell is closed.
* **Hull** (one convex shape on at most 16 corners, a box where a box stands within the tolerance) and **Primitive** (the closest of a box, a capsule and a sphere, or one of them by name): what a part of a model that moves collides as.
* **Compound**: a few convex shapes of the part's own elements, for a part that moves and is more than one lump (a pallet truck: its body, two forks, the pole and the handle). No element is cut: each starts as its hull, one inside another's is left to it, neighbours one shape follows are joined, small ones are left out, and while there are more than **Max Shapes** (8) the two that one shape follows closest are joined; the result says how far that went. A shape is a box where a box follows it, else a hull. An element that is itself bent or hollow (a table top in one piece with its legs) is closed by its hull.
* **LOD**: one of the part's LOD meshes as it is. **Keep Hand-made**: the collision mesh in the model stays. **None**: no collider is made, and a collision mesh made by hand for the part leaves the FBX with the save (as when a collider is made in its place). **Join**: the part's geometry goes into the collider of the row above (a bolt into its wheel, wheels into their group, a group into the model), so several meshes make one collider.
* A mesh's **elements** (the pieces of its surface that touch nowhere: a bench's planks, a truck's forks) are parts too. **Find Elements** on a mesh's row lists them under it; the picked one's box is drawn on the model. An element goes with its mesh unless its row names a method (None leaves it out), and **Elements ▸ Each on Its Own** on a row takes every element of the meshes below apart, each made by the row's method: a hull per element is the compound collider of a prop that moves. The colliders of one mesh are kept together, as hulls when all are convex, else as one mesh.
* On a Dynamic model a mesh method (Proxy, Wrap, LOD) is not swapped behind your back: the row says that physics collides only convex shapes on a body that moves, and the part is not built.
* **Live Preview** (over Generate, on by default) makes the parts again in the background a moment after each change of the plan and draws them on the model, with what each row came to after its name; a change of one row builds one part, the rest are taken as built before. Nothing is kept for the save before **Generate**, which builds nothing the preview already built. Progress and Cancel are in the strip at the bottom.
* The Scene view and the 3D view draw each collider's edges in the colour of the method that made it, with the key to the colours (proxy, wrap, LOD, compound, hull, primitive): of the preview while the plan is ahead of the result, else of the result.
* **Model Max Triangles** (beside Body, off by default) is a limit on the model's collider over all its parts. Over it the parts made as a proxy are loosened, a small step of tolerance at a time and up to 1.75×, the part that gives the most triangles for the distance it adds first; the result says which parts and how far, and says so when the model still needs more: a limit that cannot be met is never forced. A hull, a compound, a wrap and a LOD count as they are.
* Presets are kinds of object: each sets Body and the model's row, and leaves the other rows as they are. **Static Prop** (a proxy at 2%), **Architecture** (a proxy at 1% that leaves out nothing over 1% of the size: steps, sills, railings stay), **Rubble** (a wrap, for a heap, a ruin, parts that cross), **Dynamic Prop** (a compound of at most 8 convex shapes a part), **Dynamic Simple** (one hull a part). **Surface** is the Simplified mode.
* A proxy, a wrap and a LOD are kept as one mesh (`MeshCollider(convex=false)`), one shape as a hull and a compound as a hull per shape (`_COL_Hull0`, `_COL_Hull1` …, `MeshCollider(convex=true)`; in Prepare a box becomes a BoxCollider, a sphere a SphereCollider, a capsule along an axis a CapsuleCollider). The plan is saved in the sidecar with the collision it made.
* A collision mesh made by hand leaves the FBX with the save once a method is named for its part and a collider is made in its place (one of the whole model: once every part has one). The result says which mesh leaves and which stays and why. A result with no mesh (every part None) is saved too: it takes the collision saved for the model away.
* Measured against hand-made colliders, with the survey of how engines and tools make colliders: [design and numbers](Documentation~/COLLISION_PROXY.md).

### Simplified (non-convex)
* Aggressively simplifies the source mesh via meshoptimizer
* Uses only positions and triangles: ignores normals, tangents, vertex colours and all UV channels, merges material submeshes, and welds exactly coincident vertices before simplification. The source mesh stays unchanged.
* Creates a single `MeshCollider(convex=false)` — for static objects, terrain, walls
* Configurable target ratio and error tolerance

### Convex Decomposition (CoACD, V-HACD)
* Decomposes the mesh into multiple convex hulls with CoACD by default: plane cuts where the model is concave, no voxels, so openings stay open. CoACD takes closed meshes only; a part that is not closed is decomposed with V-HACD 4.1, and the result says how many parts each engine took. **Engine** chooses V-HACD for every part.
* Creates compound `MeshCollider(convex=true)` — for dynamic / kinematic objects
* Full V-HACD parameter control: max hulls, resolution, verts per hull, fill mode, recursion depth, shrink wrap, best plane search
* Generated surfaces and per-hull wireframe in the shared **3D** preview; **Source + collision wire** compares against the original. Scene View also shows the generated edges.
* Hulls are capped at 128 vertices and checked against Unity's 255-triangle convex limit.

### Collision persistence
* **Apply to Scene** — creates `_COL` GameObjects with MeshCollider components, preserves nested source transforms and the root's layer, and supports Undo/Redo. Remove existing collision objects before applying a replacement.
* **Save to Sidecar** — persists source-local hulls in `_uv2data.asset` for FBX reimport. Direct document saves preserve the source node's placement; rebuilt exports convert hulls using the source frame captured before hierarchy normalization.
* **FBX Export** — collision meshes are included automatically when exporting FBX

## Prefab Builder

One tab for assembling a prefab: **Hierarchy** (rebuild the LODGroup from `_LOD{n}` names, move a root mesh into a LOD0 child), **LOD Levels**, **Split / Merge** by material (every vertex attribute carried, static flags and renderer settings kept), **Collision** (collider from the collision child) and a **Build Pipeline** that runs them in order. Its checks (Validate's References, Materials, UV2 and Topology, and Split / Merge's Multi-material and Same material) are rows as in Cleanup: what the last check found, one button, the findings as lines under the row. Its *Edges* and *Problems* previews colour edge classes and unused vertices in the Scene view and in the 3D canvas, with a legend in the sidebar.

## Prepare

Runs the prepare chain on what is selected in the Project window or a scene: **Validate** (the recipe's requirements; an error blocks Apply), **Preset** (the recipe's importer preset, except remaps, mesh IDs, the avatar description and LOD percentages), **Materials** (each unremapped slot to the project's material of that name), **Collision** (off in a recipe until turned on: a model with no collision gets it made and written into its FBX, by the plan saved with it in the Collision tab, else as the recipe's kind of object; a model that has collision is left as it is; made in the background by Apply from the tab, from the menu and on import, and in the call of a batch run), **Colliders** (a collider per `_COL`: a non-convex MeshCollider, and for a hull `_COL_Hull{N}` a convex one, or a primitive when the hull is one: a BoxCollider for a box along its node's axes, a SphereCollider or a CapsuleCollider for a mesh around a sphere or a capsule; the largest on the root, renderers removed, each collider's surface) and **Prefab** (an FBX's Prefab Variant next to it). Each target takes the first recipe its name and folder match (Project Settings ▸ Mesh Lab ▸ Prepare: Recipes); a step's card can leave it out of one run. **Preview** changes nothing; **Apply** makes the changes, and the **Result** page shows each target's steps and their findings.

**Tools ▸ Mesh Lab ▸ Prepare ▸ Preview / Apply** run the same on the selection without the tab: as a background job, the progress and Cancel in the editor's Background Tasks (and the Mesh Lab window's strip when it is open), each target's result in the Console.

A recipe can also run by itself: with **Run on First Import** on (off by default) a model it matches is prepared the first time it is imported, the new models one after another in a background job of the same kind (a run you cancel is not started again by itself). For a whole project or folder from the command line:

```
Unity -batchmode -quit -projectPath <project> -executeMethod SashaRX.UnityMeshLab.PrepareBatch.Run -prepareFolders "Assets/Art;Assets/Props" [-preparePreview] [-prepareReport prepare.txt]
```

The exit code is 1 when a model was not applied (with `-preparePreview`: would be refused), else 0.

For a game's surface component on the colliders, see [surface binding: configuration and limits](Documentation~/PREPARE_SURFACE_BINDING.md): mixed materials, surfaces already set, a root that already has its collider.

## Cleanup

Scan and fix the hygiene issues the other operations leave behind: **Mesh** (empty channels, attribute set, duplicate material slots, Read/Write handling without importer flips), **Colliders** (stray attributes on collider meshes), **Split / Merge** (same-material merge, per-material split), import settings. Every fix records Undo.

Each check is a row in a fold by subject (Hierarchy, Materials, Mesh Data, Import Settings): its state, what it found, **Show** to see the problems on the model, and one button that is **Check** until the row found something it can fix, then **Fix**. **Check All** / **Fix All** run a whole fold; a closed fold counts its errors and observations.

## Baking

One tab, split by where the bake goes: **Vertices** or **Textures**.

### Vertices ▸ AO

GPU-accelerated per-vertex ambient occlusion via hemisphere depth sampling:

* Renders depth maps from multiple hemisphere directions around each vertex
* A compute shader accumulates occlusion from depth comparisons
* Configurable sample count, radius, bias, normal offset and intensity
* CPU fallback for platforms without compute shader support
* Results written to a vertex colour component or a UV component, with blur and levels

### Vertices ▸ Colours

Vertex colours from a stack of layers (`Editor/VertexPaint`): solid colours, gradients, noise, palettes per piece, masks and blends, shown live on the model. A solid colour is a stack of one solid layer, the stack it starts with.

* **Apply to Mesh** writes the stack with Undo; Overwrite FBX saves it
* **Variants**: **Add Stack as Variant** keeps a copy of the stack, **Add Colour Variant** adds one solid colour (picked in the list); **Export Variants** writes `{base}_{suffix}.fbx` per variant and, for a prefab's instance, a Prefab Variant of that prefab, then offers to put it on the selected instances
* Collision meshes (`_COL`, `_COL_Hull{N}`, `_Collider`, `_Collision`) are skipped by the shared naming rules
* Existing files are overwritten — use git to roll back unwanted variants

### Textures ▸ AO

Ambient occlusion from a source model into a texture in the target's UVs.

## Diagnostics and debug surfaces

The **Diagnostics** tab (parameter sweep, multi-model benchmark, report rebuild, log filters, hierarchical probe, FBX metrics export) and the other debug surfaces (UV0 Analysis & Fix in UV2 Transfer, the FBX Metrics menus, the Sweep Test Suite asset) are hidden by default. Enable them with **Edit → Project Settings → Mesh Lab → Debug → Show Debug UI**. The same settings page holds the project-wide defaults (sidecar mode, repack per mesh, the default AO target channel).

## Key characteristics

* **Repack, not full unwrap** — preserves the existing UV0 shell structure
* **LOD-aware UV transfer** — transfers UV2 through UV0 shell correspondence
* **Collision from any LOD** — collision meshes from the source LOD geometry
* **Non-destructive by default** — results live in Unity assets and the `_uv2data.asset` sidecar; FBX writes are explicit and atomic
* **One canvas for everything** — the UV layout and the lit 3D view of the same meshes, fed by every tab
* **Remesh & Bake** — a new low-poly model with materials or the lit scene baked onto it
* **Diagnostics included** — transfer quality, shell visualisation, bake health, benchmarks

## Architecture

The editor assembly `SashaRX.UnityMeshLab.Editor` (namespace `SashaRX.UnityMeshLab`) is one hub, ten tabs and a set of libraries the tabs share:

| Folder | Holds |
|--------|-------|
| `Editor/Framework/` | `UvToolHub` (the window), `UvToolContext` (shared state), `UvCanvasView` (UV canvas), `MeshViewport3D` (3D view), `IUvTool` / `IUvTool3D` |
| `Editor/Tools/` | The tabs, one `IUvTool` each |
| `Editor/Mesh/` | `MeshNaming` (the one reader of LOD / collision naming rules), `MeshSplitMerge`, `MeshAccess` (reading Read/Write-disabled meshes), `MeshTransform`, `LodHierarchy`, `VertexChannels`, `RendererSettings` |
| `Editor/Uv/` | `UvTopology` (boundary edges, shells, point-in-triangle, UDIM tiles) |
| `Editor/Geometry/` | `MeshGeometry`, `DisjointSet`, `GpuReadback`; the BVHs in `Editor/TriangleBvh*.cs` |
| `Editor/Assets/` | `FbxExport` (every FBX write), `SidecarStore` (the `_uv2data.asset` sidecar), `TextureAssets` |
| `Editor/Bench/` | `SweepRunner`, `BenchmarkRunner`, recorder, sweep reports, test suite asset |
| `Editor/Diagnostics/` | `DebugUi`, `BakeHealth`, `HierarchicalDiag`, `FbxMetricsExporter` |
| `Editor/Remesh*.cs` | The Remesh & Bake pipeline, source capture, baker, Beauty lighting, exporter, previews, native bridge |
| `Native~/`, `Plugins/` | C++ bridge (xatlas, meshoptimizer, V-HACD) and the prebuilt binaries |

`AGENTS.md` and `CLAUDE.md` describe the conventions for contributors and AI agents.

## Dependencies

| Library | Role | License |
|---------|------|---------|
| [xatlas](https://github.com/jpcy/xatlas) | UV chart packing | MIT |
| [meshoptimizer v1.3](https://github.com/zeux/meshoptimizer) | Simplification, seam-aware optimisation, vertex weld, voxel remesh | MIT |
| [V-HACD 4.1](https://github.com/kmammou/v-hacd) | Convex decomposition for collision meshes | BSD-3-Clause |
| [CoACD](https://github.com/SarahWeiii/CoACD) | Convex decomposition of closed meshes (the default engine), built without its OpenVDB preprocessing | MIT |
| [CDT](https://github.com/artem-ogre/CDT) | Constrained Delaunay triangulation inside CoACD (header-only, unmodified) | MPL-2.0 |
| [Embree 4.3.3](https://github.com/RenderKit/embree) | Ray and nearest-point queries (`meshlab-rays`, Windows and Linux; licence text in `Native~/third_party/LICENSE-EMBREE.txt`) | Apache-2.0 |
| [foil](https://github.com/codepawl/foil) | Second UV unwrapper for Remesh & Bake's Unwrap stage (`meshlab_foil`, a Rust library; licence text in `Native~/third_party/LICENSE-FOIL.txt`; links rayon and serde, MIT / Apache-2.0) | MIT |
| [FBX Exporter](https://docs.unity3d.com/Packages/com.unity.formats.fbx@latest) (`com.unity.formats.fbx`) | FBX writes; the FBX code compiles behind `LIGHTMAP_UV_TOOL_FBX_EXPORTER`, set when the package is present | Unity Companion |

This repository is licensed under **MIT**. All vendored dependencies are MIT / BSD / Apache-2.0 compatible; CDT, compiled into the plugin through CoACD, is MPL-2.0 (file-level copyleft: its own files stay MPL-2.0, its source is at the link above).

## Installation

### Unity Package Manager

1. Open **Window → Package Manager**
2. Click **+** → **Add package from git URL...**
3. Enter:

```text
https://github.com/SashaRX/UnityMeshLab.git#upm
```

The `upm` branch is the package alone (`Editor/`, `Plugins/`, `Shaders/`, `package.json`, this README and the changelog): about 3 MB to download where main is about 40 MB. CI publishes it from every change on main (`.github/workflows/upm-branch.yml`, contents in `Tools~/upm_package.sh`). A release is pinned as `#upm/v<version>` (e.g. `#upm/v1.3.0`), from the first release tagged after this branch was added.

The URL without `#upm` still installs main as before, with the documentation, research data, native sources, tools and tests.

### Running the tests

The tests (`Tests/`) are not in the `upm` branch. Install main instead (the URL without `#upm`, or a clone under `Packages/`) and list the package in the project's `Packages/manifest.json`:

```json
"testables": ["com.sasharx.unitymeshlab"]
```

### Manual installation

Clone the package into your project's `Packages/` folder:

```bash
cd YourProject/Packages
git clone --depth 1 --branch upm https://github.com/SashaRX/UnityMeshLab.git com.sasharx.unitymeshlab
```

Leave out `--depth 1 --branch upm` to work on Mesh Lab itself.

## Usage

1. Open **Tools → Mesh Lab → Open Mesh Lab**
2. Select a `LODGroup` in the scene, or a GameObject with LOD children (LOD Gen and Prefab Builder can create the group)
3. Use the tabs for your workflow:
   - **UV2 Transfer**: Setup page — the stages (Analyze / Weld / SymSplit / Repack / Transfer) as rows with their state, each with its switch and settings (every Repack setting under Repack, with Repack only) → **Run Full Pipeline**; Transfer page — per-LOD results, the quality report and **Apply UV2 to FBX** (a model without a LODGroup applies its UV2 on the Setup page, after Repack)
   - **LOD Gen**: configure ratios → Generate LODs (or create the LODGroup from the renderers)
   - **Remesh & Bake**: select the source root → run the stages in order (each re-runnable) → Save
   - **Collision**: choose the mode → Generate → Apply to Scene / Save to Sidecar
   - **Prefab Builder** / **Cleanup**: Scan → review → Fix
   - **Baking**: Vertices ▸ AO — configure samples → Bake → Apply; Vertices ▸ Colours — edit the stack (one solid colour to start) → Apply to Mesh, or add variants → Export Variants

## Requirements

* Unity 6 (6000.0) or newer
* `com.unity.formats.fbx` (installed as a package dependency) for FBX writes
* Prebuilt native libraries included for Windows x64, Linux x64 and macOS (universal)

## Development

### Checks that run without a Unity licence

```bash
python3 Tools~/compile_check.py                            # Editor + Tests against Unity reference assemblies, with and without the FBX define
python3 Tools~/check_undeclared_identifiers.py Editor Tests  # CS0103 heuristic
node --test Tools~/sonar-pr-check.test.mjs                 # the Sonar PR-check tooling
```

The NUnit suites in `Tests/Editor/` run in the Unity Test Runner (EditMode); the pure-logic ones also run outside Unity.

### Continuous integration

| Workflow | Does |
|----------|------|
| **Unity Package Checks** | `.meta` coverage, `package.json`, the CS0103 guard and the licence-free C# compile on every push and PR |
| **Unity Tests** | EditMode tests when a Unity licence is configured |
| **SonarQube** | Scans `main` into the self-hosted server with the quality gate; scans every PR into a throwaway project and reports the findings on the lines it changed (rule policy with reasons in the workflow and `Tools~/sonar-pr-check.mjs`) |
| **Build Native Libraries** | Builds and tests the C++ bridge on Windows, Linux and macOS and commits the binaries on changes to `Native~/` |
| **Auto Version Bump** / **Release** | Patch bump on `main` pushes that did not set a version themselves; a `v*` tag publishes the GitHub release from the matching CHANGELOG section |

### Building the native library

The repository includes prebuilt native libraries. To rebuild locally:

```bash
cmake -S Native~ -B build -DCMAKE_BUILD_TYPE=Release
cmake --build build --config Release
ctest --test-dir build
```

Requirements: CMake 3.20+, C++17 compiler. xatlas and V-HACD are vendored in `Native~/third_party/`; meshoptimizer, CoACD (with its CDT submodule) and Embree (for `meshlab-rays`, `-DMESHLAB_RAYS=OFF` to leave it out) are fetched by CMake FetchContent at the pinned commits.

The foil bridge (`meshlab_foil`) is a separate Rust library and needs a Rust toolchain (1.80+: the locked rayon 1.12 needs it):

```bash
cd Native~/foil
cargo test --release --locked
cargo build --release --locked   # target/release/meshlab_foil.dll, libmeshlab_foil.so or .dylib
```

foil is fetched by cargo at the commit pinned in `Native~/foil/Cargo.toml`; `Cargo.lock` pins everything it depends on.

## Documentation

* [Remesh & Bake](Documentation~/Dev/Remesh/REMESH_AND_BAKE.md) — workflow, architecture, limits, validation checklist
* [Solid voxel recovery](Documentation~/Dev/Remesh/SOLID_RECOVERY.md) — singular thin-feature output, occupancy fallback, native and capture tests
* [Transfer pipeline experiments](Documentation~/EXPERIMENTS.md) and [benchmark protocol](Documentation~/Dev/Transfer/BENCHMARK.md)
* [Light Probes](Documentation~/LIGHT_PROBES.md) — scene rules, calculation, draft, report, limits
* [FBX pipeline checklist](Documentation~/FBX_PIPELINE_CHECKLIST.md)
* [Baking (vertex colours) architecture](Documentation~/VERTEX_COLOR_BAKING_ARCHITECTURE.md)
* [Engineering notes](Documentation~/Dev/README.md) — how the transfer, Remesh & Bake and their UV work inside, what was measured, what was tried
* [CHANGELOG](CHANGELOG.md)

## License

MIT
