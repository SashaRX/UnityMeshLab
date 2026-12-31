# Autonomous UV transfer benchmark

This benchmark compares transfer methods on identical, frozen source UV0/UV2 and
target geometry/UV0. It does not change the operator's scene, meshes, camera,
preview materials or tool settings. Imported-asset preparation uses owned mesh
copies. Output is outside `Assets/` and `Packages/`.

## Run from Mesh Lab / Unity MCP

The Diagnostics tab has **Compare Transfer Methods on Test Meshes** and
**Compare Transfer Methods on Last Capture**. The tab and the equivalent menu paths
show and work only with **Show Debug UI** on (Project Settings > Mesh Lab, part Debug):

- `Tools/Mesh Lab/Diagnostics/Benchmark Transfer - Synthetic Corpus`
- `Tools/Mesh Lab/Diagnostics/Benchmark Transfer - Last Capture`
- `Tools/Mesh Lab/Diagnostics/Benchmark Transfer - Config File`

MCP can invoke the first two with `execute_menu_item`; poll editor state and the
`[TransferBenchmark]` console message to find the completed report. The config-file
menu opens a file picker; use the batch entry point for unattended config runs.

For the exact problematic scene run, enable **Capture the next UV2 run** and press
**Make Lightmap UVs** in UV2 Transfer once. Preserve the complete capture directory. A current
state snapshot has no historical transfer pairs and cannot be used as a corpus.
See [capture and replay](CAPTURE.md).

## Unattended execution

Use a separate Unity project with a `file:` UPM reference to this checkout. Close
that project before starting; the script refuses a project with a Unity lock file.
Prepare a new project automatically (existing directories are refused):

```powershell
& ./Tools~/prepare-transfer-benchmark.ps1 `
  -PackagePath (Get-Location).Path `
  -ProjectPath 'C:/Temp/MeshLabBench' `
  -UnityVersion '6000.2.6f2' `
  -FbxPaths 'E:/Models/Example.fbx'
```

`FbxPaths` is optional. FBX files and their importer `.meta` settings are copied;
original files remain untouched. `source-inputs.json` records their original paths
and SHA-256 hashes. Refer to the copied assets under `Assets/TransferBenchmarkInputs`
in `assetCases`. Textures/material dependencies are not copied; declare their
effective aspect explicitly. First launch resolves the package's UPM dependencies.

Copy `Tools~/transfer-benchmark.example.json` and add capture manifests to `captures`.
Relative paths resolve from the config file. The script launches a hidden editor,
limits execution time and terminates only the process it started on timeout.

```powershell
& ./Tools~/run-transfer-benchmark.ps1 `
  -UnityEditor 'C:/Program Files/Unity/Hub/Editor/6000.2.6f2/Editor/Unity.exe' `
  -ProjectPath 'C:/Temp/MeshLabBench' `
  -ConfigPath 'C:/Temp/transfer-benchmark.json' `
  -TimeoutSeconds 1800
```

The underlying entry point is
`-batchmode -executeMethod SashaRX.MeshLab.TransferBenchmarkCommands.RunBatch
-meshLabTransferBench <config.json>`. **Do not pass `-quit`**: the async entry point
exits after saving. Without a config it runs the synthetic corpus. Exit 0 means
all requested comparisons completed with deterministic UV2/mapping and unchanged
inputs. Exit 2 means invalid inputs, cancellation, a failed method or a
nondeterministic result. Poor UV quality remains visible in the report; intentionally
bad baselines are comparisons, so quality alone does not fail execution.

## Imported FBX preparation matrix

`assetCases` can prepare inputs without an open scene or tool window. FBX meshes
must follow the package's `Name_LOD{N}` naming convention. The imported asset is
read only. Each source/target pair is copied, optionally pre-optimized and edge
welded, split with coordinated source symmetry parameters, packed once, then
frozen before timed methods run.

```json
{
  "asset": "Assets/Bench/Grandma_Cabinet_B_Destructed.fbx",
  "label": "cabinet-adaptive-aspect-on",
  "sourceLod": 0,
  "groups": ["Grandma_Cabinet_B_Doors_B", "Grandma_Cabinet_B_Table"],
  "symmetry": "adaptive",
  "textureWidth": 1024,
  "textureHeight": 2048,
  "correctSourceAspect": true,
  "weldUv0": true,
  "preOptimize": true,
  "resolution": 512,
  "normalizeDensity": true,
  "arap": true
}
```

Empty `groups` selects all matched pairs. Unknown groups or ambiguous sources fail
explicitly. `symmetry` is `off`, `legacy` or `adaptive`. Texture size is an explicit
input, not inferred from a missing imported material; include material tiling in
the declared effective aspect. Use separate cases for source aspect ON/OFF and
symmetry modes. To isolate aspect correction, set `normalizeDensity=false` and
`arap=false` for both cases. `weldUv0` and `preOptimize` default to false for existing
configs. Pre-optimization preserves vertex identity and every vertex stream;
only triangle order changes. The UV-aware edge weld then decides which seams may
merge. To investigate the pipeline's **Sort triangles first** (stage 2), compare otherwise
identical cases with `weldUv0=true` and `preOptimize` on/off. These preparation cases
do not reproduce UI auto-tune, material/submesh resolution or a shared multi-mesh
atlas; an exact captured pipeline run covers those.

To measure reverse transfer, choose the lower-detail source and set
`includeHigherDetailTargets=true`. For example, `sourceLod=1` includes LOD0 as a
target as well as any LOD2+ targets. The default is false and retains the original
LOD0-to-LOD1+ preparation contract. The production tool already accepts any source
LOD; this flag extends the benchmark, not the tool's source-selection API.

Run each direction as a separate preparation case, then replay its portable
manifest to compare methods on identical source UV2. Reverse preparation generates
a new source atlas; comparing its UV2 hashes directly against a forward run does
not measure correspondence. A removed source surface or a different UV2 seam
cannot be reconstructed by nearest-point projection alone. Check source quality,
target quality and retained surface coverage independently.

## Methods and controls

| Method | What it compares |
|---|---|
| `grouped` | Current production transfer with the captured cross-LOD hints, boundary tolerance and the other meshes of the source atlas |
| `grouped-no-hints` | Same algorithm, both hint lists removed |
| `uv0-nearest` | Global UV0 triangle BVH, barycentric source UV2 interpolation |
| `surface-nearest` | Global 3D triangle BVH, barycentric source UV2 interpolation |
| `surface-normal` | 3D nearest with normal dot >= 0.25; counts unfiltered fallbacks |
| `shell-similarity` | Nearest source shell centroid; least-residual direct/mirrored similarity |

The last four are benchmark baselines, not new production options. They deliberately
expose UV0 ambiguity, thin-surface errors and limits of a similarity transform.
All methods receive the same worker coordinate system; no hidden world alignment
or vertex welding is performed. A captured pair whose UV2 came from the source's
surface (`preparedProjection`) is compared with that projection's result, which its
description says: a difference there is no error of `grouped`. Corpora frozen before
the other meshes of the atlas were stored keep the numbers they gave. Timings include BVH construction and transfer,
exclude source preparation, warmup, quality scans, tracing and file IO.

Seven analytic cases cover corrected and deliberately uncorrected 1024x2048 UVs,
mirrored stacked UV0, close opposite surfaces, changed LOD triangulation, nonlinear
UV2 and a connected folded source chart. The analytic source atlas is fixed: these
cases isolate transfer, while imported cases exercise the native source packer.
The two negative controls are labelled; correspondence truth and quality are
separate checks. A transfer cannot repair a distorted source atlas by preserving
its coordinates exactly.

## Reports and decision criteria

Each run creates `BenchmarkReports/transfer_compare_<UTC>_<id>/`:

- `index.html`: comparison table and linked UV triangle SVGs (up to 20,000 faces
  per view; the shown/total count is printed). Full metrics still cover all faces.
- `comparison.json` and `comparison.csv`: scalar metrics, timing samples, source
  and target hashes, errors, deterministic/input-preservation flags and provenance.
- `details/<SHA256>.json`: full UV2/reference, per-face quality, production matching
  trace and shell assignments. Metadata stays compact independently of mesh size.
- `manifest.json`, `meshes/` and `details/`: portable frozen input corpus. Add this
  manifest to another config's `captures` to repeat without the original FBX/project.
  When reused, its reference is treated as a recorded baseline; original analytic
  truth/control labels remain available in the originating `comparison.json`.

Every measured repeat must have the same post-clamp UV2 bit hash and shell mapping hash.
An additional untimed tracing run must agree. The final quality/reference metrics
use the common captured clamp policy, with the number of clamped vertices reported;
the repeat UV hash follows that same clamp policy. Full mesh snapshots are compared after each
method, and public production/symmetry counters are restored. Reports are updated
after each method so a partial run keeps completed rows.

Read anisotropy against 3D geometry (1 is isotropic), stretched faces (>1.25),
degenerate/invalid faces, positive-area triangle overlap including same-shell
overlap, out-of-bounds vertices, misses and reference error in atlas texels.
Source and target quality use their captured world transforms. Legacy captures
without a source transform use local source geometry. Unknown atlas dimensions
make reference error unavailable. Overlap
scans have a two-million comparison budget; incomplete results are lower bounds,
never proof of zero overlaps. Pair counts and summed pair areas are not unique
overlap area. Do not rank methods using anisotropy alone: a collapsed result can
have no valid triangles contributing to its mean.

Recorded outputs are **not independent ground truth**. For real LODs, use source
quality to locate pre-transfer defects, inspect matching traces/UV views, and keep
the exact pipeline capture for material, symmetry and auto-tune analysis. The
benchmark reports individual metrics and does not choose an overall winner.

Limits: 128 cases, 6 unique methods, 2..7 measured repeats, 0..2 warmups, config
1 MiB, report/capture metadata 64 MiB and each verified mesh/detail payload 512 MiB.

## Kamaz Typhoon benchmark

Status: measured on 2026-10-11; its numbers are superseded by [the paired comparison of 2026-10-12](REVERSE_UV.md#forward-against-reverse-on-three-models). The variables and the run commands are current: the tests named here still read them.

The optional private fixture compares the complete three-LOD model, including
its doors, pistons and turret stand, in three modes: the ordinary full forward
pipeline, standalone Reverse UV, and standalone Reverse UV with projected
detail overlap. Reverse starts from a normalized geometric LOD2 seed; it does
not consume the forward result. The fixture FBX has mesh compression disabled.
Original inputs are retained; Reverse removes one zero-area LOD1 face on its
working copy and verifies the captured originals after both runs.

### Kamaz: run and inspect

Use an isolated Unity 6000.2.6f2 consumer with this package in `testables` and the
private fixtures imported. Select these EditMode tests:

```text
PreviewLodSwitchTests.FrozenForwardModelQualityCapture.*kamaz_Off
ReverseUvTransferTests.FrozenKamazFullLodChainAfterCleanup
```

The relevant environment variables are:

| Variable | Value |
|---|---|
| `MESHLAB_FORWARD_QUALITY_OUTPUT` | `<run>/forward` |
| `MESHLAB_FORWARD_DENSITY` | `10` or `32`; default `10` |
| `MESHLAB_REVERSE_OUTPUT` | `<run>/reverse` |
| `MESHLAB_REVERSE_KAMAZ` | directory containing the 61 readonly JSON captures |
| `MESHLAB_REVERSE_KAMAZ_FRAME` | `3` (imported complete LOD chain) |
| `MESHLAB_REVERSE_KAMAZ_REQUIRED_FRAMES` | `3` |
| `MESHLAB_REVERSE_KAMAZ_RESOLUTION` | `512` |
| `MESHLAB_REVERSE_KAMAZ_DENSITY` | same density as forward |
| `MESHLAB_REVERSE_KAMAZ_WORKFLOW` | `1` |
| `MESHLAB_REVERSE_JUNCTION_CUTS` | `1` |
| `MESHLAB_REVERSE_REPACK_FINAL` | `1` |
| `MESHLAB_REVERSE_FILL_FINAL` | `1` for the uniform final fill (**Fill the square** in the tab, off by default); `0` for a density-only control |
| `MESHLAB_TRANSFER_BOUNDARY_TEXELS` | `0.25` |

Both modes use two-pixel shell padding. Forward uses adaptive symmetry splitting,
narrow-junction cuts, and automatic atlas resolution. Save the NUnit XML and
Unity log outside the asset tree. The tests export every final mesh as world
positions, UV2 and triangle indices (`*.layout.json`) and save the Viewer's
bbox-relative quality for each LOD (`quality_LOD*.json`). Forward artifacts are
written before quality assertions, so a failed result remains inspectable.
Reverse exports retain the independent audit and its explicit per-face ancestry.

Generate the UV, surface-stretch and overlap-ancestry contact sheets with:

```powershell
python Tools~/render_transfer_comparison.py <run>
```

The script requires NumPy and Matplotlib. It reads saved arrays without changing
them. Surface images are orthographic diagnostics rather than a material or
Bakery bake. Bbox fill counts covered raster samples once even with overlap.
The heatmap uses the saved world geometry; raw quality values come from the same
read-only metric as the Viewer. The ancestry map distinguishes inherited UV,
new UV, and intentional projected detail faces.

### Observations on d5f19ed3, 2026-10-11

- At 10 tex/m, the forward LOD1/LOD2 have 104/91 collapsed UV faces and
  535/96 unexpected intersection pairs. Its existing permissive regression
  gates still pass. The 15 forward mesh snapshots are byte-identical to the
  preceding PR225 review benchmark; artifact export changes no solver output.
- At 32 tex/m, forward LOD1 fails the unchanged mean-stretch gate:
  1494.3384 exceeds 1200. Do not treat this exploratory density run as a pass.
- Reverse's independent audit accepts both overlap modes at both densities:
  zero collapsed UVs and zero unexpected intersections; maximum anisotropy
  remains below 4.001. This is separate from packing and density quality.
- At 10 tex/m, exclusive Reverse splits 178 LOD1 and 468 LOD0 source faces.
  Overlap Reverse rolls the entire refinement trial back on LOD1 face 7920
  (`loses inheritance across a new seam`). At 32 tex/m both modes retain their
  baseline after different inheritance/overlap failures. Zero published split
  faces must not be described as successful seam refinement.
- Final family packing exceeds the 16,000,000-work budget at both densities
  and in both overlap modes. The retained coordinates are valid but sparse.
  Raising density alone does not repair this fallback. The additional 32 tex/m
  run with the uniform final fill enabled also passes both
  independent audits and hits the same packing refusal: all 30 exported layouts
  are byte-identical to the density-only control.
- At 10 tex/m, overlap Reverse retains 1378/3530 independently audited allowed
  intersection pairs at LOD1/LOD0, with inherited world area 85.8%/96.9%.
  These are explicit ancestry relations, not globally waived overlaps.
- The Viewer metric reports one extra LOD0 overlap at 10 tex/m. An independent
  double clipping replay identifies faces 13224/14874: raw intersection area
  is zero; conversion of bbox-normalized coordinates back to Float32 creates
  area 1.785e-16. Its allowed count changes from 3530 to 3528 as well. This is
  a diagnostic precision defect, separate from the saved atlas and raw audit.

### Shared-family packing continuation, 2026-10-11

The scalable packer replaces the final packing work-budget refusal. It joins
donor ancestry and ordered overlap relations across the entire chain, preserves
each complete family's footprint, and applies one rigid quarter turn and move
per family plus a common uniform scale. Disjoint guillotine cells, shelf rows,
four deterministic orders and rectangular compaction retain shell gutters.
Float32 validity is checked separately from geometric packing capacity; all four
quarter turns and padded fractional origins remain available for thin triangles.

Donor cuts are selected at the requested density before the final fill. Candidate
placements use the already constructed output geometry and the exported-mesh
audit's edge arithmetic. Output publication remains detached and atomic. The
Viewer's bbox normalization now stays in double, avoiding a second Float32
rounding step that created false triangle contacts.

With automatic final fill enabled, the setting is a minimum density; the final
common density is recorded in the report. These measurements use LOD0's actual
bbox, not an assumption that the full atlas square must be occupied:

| Setting | Overlap | Atlas | Final tex/m | Bbox fill before -> after | Largest empty rectangle after |
|---|---|---|---|---|---|
| 10 | Off | 512 | 22.1025 | 10.3% -> 39.2% | 6.3% |
| 10 | On | 512 | 22.0553 | 10.8% -> 37.3% | 8.1% |
| 32 | Off | 1024 | 47.8381 | 35.0% -> 52.8% | 2.5% |
| 32 | On | 1024 | 39.7344 | 35.4% -> 48.3% | 4.5% |

Both complete three-LOD chains pass the independent raw atlas audit and the
Viewer check: no invalid/collapsed UV faces, outside vertices or unexpected
positive-area intersections. Intentional detail contacts remain explicit.
Exclusive mode retains 178 LOD1 and 468 LOD0 source-face splits. Overlap mode
still rolls refinement back for LOD1 face 7920 losing inheritance; its successful
final packing must not be described as successful seam refinement.
At 32 tex/m, both modes retain continuous baseline faces after separate LOD0
inheritance/overlap refusals, then complete final packing. Their Viewer grades
are 90/89 with zero unexpected intersections; the same checks pass at 10 tex/m
with grades 86/84. The stricter Kamaz test requires shared-family packing and
preservation of the requested minimum density, rather than only a clean sparse
fallback. Its additional 32 tex/m run passes both overlap policies.

The full local run passes **583 EditMode tests**, with four fixture/URP
skips. The nine imported-model corpus retains 16 accepted cases and the same two
Modern_Kitchen_A seed refusals. Wooden_Box_Long retains useful donor cuts and
increases inherited coverage after correcting the trial/packing order. All
30 ordinary forward snapshots for Cafe, Kitchen and Kamaz are byte-identical
to the preceding reviewed baseline. Both reference compile variants pass.
An additional complete Cafe_Table_A_01 chain passes both overlap policies:
32 source faces split in each improved trial, successful shared-family packing,
unchanged source snapshots and complete independent audits. The comparison
controls with donor splitting disabled also pass.

Remaining work: isolate seam failures to individual regions while retaining
successful cuts and ancestry, and consider polygon footprints to reduce the
empty space reserved by rigid family rectangles. The two Kitchen seed defects
and ordinary forward collapse recovery need their own regression gates; an
area-weighted average or P95 alone hides tiny broken details.
