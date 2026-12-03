# Structure Proxy Prototype

Reusable **offline Python stages** for UnityMeshLab. This is not Unity integration, a whole-building generator, automatic entrance discovery, or a bake-certified asset pipeline. All code and test inputs needed at runtime live here. Runtime imports never load `_results~`.

## What is implemented

- Conservative indexed, edge-connected coplanar cleanup and optional duplicate-boundary weld.
- Positive-length boundary contact conformance and shared collinear network contraction.
- Explicit bounded numerical alignment, capped at **0.5 mm**, with finite interval evidence, attribute/material checks and simultaneous plane constraints. No distance-bucket weld.
- An optional **caller-reviewed region** stage for paired nested stepped support sections, portal receivers and fascia. The CLI always adds the source-supported upward header closure or fails. Its 74-face open-top intermediate is not a finished result.
- An independent same-oriented raw finite-surface audit. A reverse-facing raw sheet does not count as support. Network finite-domain proof also checks output winding against its indexed input provenance.
- A staged `generate` API over an externally supplied producer-declared validated base. No rejected body recipe is selected by default.

## Setup and tests

Python 3.10+; NumPy, SciPy and Shapely 2.1+ (including constrained Delaunay triangulation). The current validation uses the installed Python 3.12 environment. No native plugin or Unity install is needed for these Python tests.

From this directory, either install the package into your own environment with `python -m pip install .`, or use:

```powershell
$env:PYTHONPATH = (Resolve-Path ./src).Path
python -m unittest discover -s ./tests -p 'test_*.py' -v
python -m structure_proxy --help
```

Final validation: **90 tests passed**, plus bounded/section/audit CLI runs from outside the repository. See `validation/run-01/summary.json` and `package-freeze.json`. Reproduce with `python validate_package.py NEW_VALIDATION_DIRECTORY`.

Tests use only copied local fixtures. A portability test copies just `src/structure_proxy` and one input fixture to a temporary directory and successfully runs the CLI outside this repository. No test is silently skipped for a missing old diagnostic path.

## Indexed data and channel contract

`MeshData` owns bytes-backed, read-only copies of `vertices (V,3)`, integer `faces (F,3)`, `origin (3,)`, optional per-face materials, numeric vertex/corner/face attributes, face provenance labels, face lineage and nested provenance. `vertices + origin` are world coordinates. Input triangle soup does not establish topology; loaders require explicit indexed faces and never deduplicate coordinates.

- `vertex_attributes`: numeric `(V,...)` fields; lifted to seam-aware corner values during processing, then reconstructed consistently.
- `corner_attributes`: numeric `(F,3,...)` fields, including UV/UV2/normals/colors when provided. Nonaffine fields conservatively prevent simplification.
- `face_attributes`: numeric `(F,...)` semantic values; differences constrain patch merging.
- `materials`: one value per face; material seams are constraints.
- `face_labels`: integer producer provenance labels, **not semantic seams**. A merged face gets a common label or `-1` if mixed; full lineage is retained. Legacy `plane_ids` maps here.
- Missing UV/material/normal channels are reported as **not validated**.

NPZ accepts `vertices`, `faces`, optional `origin`/world `triangles`, `materials`, legacy `uv`, `uv2`, `corner_normals`, `corner_colors`, and `plane_ids`. Namespaced `vertex:NAME`, `corner:NAME`, `face:NAME`, `label:NAME` channels are supported. Unknown channels fail instead of being dropped. `sourceFaceIds` in the original University negative fixture is mapped explicitly by its test adapter.

Generated reviewed-section triangles are intentionally disconnected construction triangles. Their coordinates reproduce the source-derived shape, but indexed adjacency is **not invented by unique coordinates**. Sewing generated pieces requires a separate evidence-backed boundary network stage. This is an explicit topology limitation, not a watertightness claim.

## CLI

Every input requires its exact SHA256. Every run writes a new `.npz`, `.obj`, and `.json` report. Existing companions are refused. Inputs are checked again before and after output preparation. JSON is the final completion marker; a disk failure may leave a visibly incomplete reserved snapshot, never an overwritten prior one.

```powershell
python -m structure_proxy cleanup input.npz NEW.npz --expected-sha256 INPUT_HASH
python -m structure_proxy network input.npz NEW.npz --expected-sha256 INPUT_HASH
```

By default there is **no cross-component support contract**. Missing support is a conservative refusal, not inferred semantic permission.

Strict same-oriented raw support:

```powershell
python -m structure_proxy network input.npz NEW.npz --expected-sha256 INPUT_HASH --mode raw --support-contract raw-source --raw-source source.bin --raw-source-sha256 RAW_HASH
```

Raw binary layout is little-endian `int32 vertexCount`, `int32 indexCount`, `float32[vertexCount,3]`, `int32[indexCount]`. Whole-surface auditing is separate from the boundary contact oracle:

```powershell
python -m structure_proxy audit-source input.npz NEW_AUDIT.npz --expected-sha256 INPUT_HASH --raw-source source.bin --raw-source-sha256 RAW_HASH
```

The audit returns explicit `passed: false` and per-face same/reverse coverage when unsupported. Add `--require-coverage` to fail without writing a candidate. A coarse source-derived envelope may legitimately fail literal raw-plane coverage; never relabel that failure as exact source support.

Reviewed section with **mandatory upward closure**:

```powershell
python -m structure_proxy reviewed-section source.bin NEW.npz --expected-sha256 RAW_HASH --region reviewed-region.json --region-sha256 REGION_HASH --up 0 1 0
```

The reviewed manifest supplies `sourceFaceIds`. The region must expose exactly two unambiguous nested support-section lobes and the required portal/header evidence. It is caller-reviewed, not automatic semantic recognition. No owner-ID whitelist or model coordinates are embedded in the algorithm. Tolerances and area thresholds are metric settings; rescale `minimum_top_area` by scale squared. The inherited seven-decimal generated plane grouping creates sub-micrometer transform differences, covered by explicit metamorphic tests. Attribute/material transfer for this reconstruction is unsupported and fails if supplied rather than dropping channels.

## Producer-declared proxy-sheet support

A producer report hash identifies an artifact, **not proof that its geometry is correct**. The CLI therefore requires all of:

1. Hash-checked producer report.
2. Hash-checked protected-face manifest, even if its `face_ids` is empty.
3. Hash-checked finite contact contract matching exact NPZ hash, canonical mesh content hash, producer hash, protection hash/set, mode and displacement cap.
4. An explicit producer/source declaration and per-contact evidence reference.
5. An allowlist of original face pairs with positive-length `start`/`end` intervals in input-relative coordinates. Every declared interval must independently match an eligible actual input boundary interval. Later requests must remain inside its finite extent and source-face scope.

```powershell
python -m structure_proxy network input.npz NEW.npz --expected-sha256 INPUT_HASH --mode bounded --support-contract proxy-sheet --provenance producer.json --provenance-sha256 PRODUCER_HASH --protected-faces protected.json --protected-faces-sha256 PROTECTED_HASH --contract-manifest contract.json --contract-sha256 CONTRACT_HASH
```

Contract schema `structure-proxy.proxy-sheet-contract.v1` fields: `schema`, `input_sha256`, `input_content_sha256`, `producer_report_sha256`, `protected_faces_sha256`, `protected_face_ids`, `mode`, `max_displacement_m`, `declaration`, `allowed_contacts`. Each contact has `source_face_pair`, `start`, `end`, `evidence`. For exact mode the movement cap is zero; bounded caps cannot exceed 0.0005 m. No arbitrary `{}` producer or unbound blanket `supported: true` contract is accepted by the CLI.

Programmatic `contact_support` callbacks remain the caller's evidence oracle. They must tell the truth for each finite interval; a callback asserting arbitrary source support cannot make it true. `ProxySheetContract` is provided for the same constrained contract outside the CLI. It is a declaration with scope/identity checks, **not automatic raw-source validation**.

## API composition

```python
from structure_proxy import MeshData, CleanupSettings, NetworkSettings
from structure_proxy import cleanup_mesh, network_mesh, ValidatedBase, generate

base = ValidatedBase(mesh, producer="producer report", producer_report_sha256=report_hash)
result = generate(base, [
    lambda m: cleanup_mesh(m, CleanupSettings()),
    lambda m: network_mesh(m, NetworkSettings(), contact_support=source_oracle),
])
```

`ValidatedBase` is producer-declared. This adapter does not independently accept contours or source winding; callers must run appropriate source, orientation, section and view QA. `generate(None)` fails explicitly. Every stage has full settings, input/output content hashes, immediate and original face lineage, topology/area/coverage or bounded-motion proof and limitations in its report.

`cleanup_mesh(..., protected_vertices=...)` retains simplification constraints, but **weld + protected vertices is explicitly unsupported** until weld itself can guarantee them. Network protected faces are verified as oriented geometry/attribute multisets, so equal counts or duplicate triangles cannot hide a lost protected face.

## Fixture status and migration evidence

`migration-manifest.json` records immutable source hashes and each copy/extraction. Fixtures are regression evidence, never automatic final acceptance:

- Office r16 202-face input and 190-face bounded output are **diagnostic whole-model regressions only**. Known facade contour/winding issues remain upstream. The bounded shape changes only within its explicit 0.5 mm cap; it is not exact geometry preservation.
- The source-derived **76-face closed-top reviewed section** is the positive shape fixture. It includes the user-preferred upward closure. This is not approval of the whole model or universal generation. The 74-face reference remains an intermediate negative for missing top.
- University seamed fixture remains 64 faces with ten incidence-4 seams and eight open boundary edges. This checks preservation, not manifold repair or simplification.
- University unsplit 24-face negative remains without its interior intersection seams. Boundary conformance does not construct arbitrary interior intersections. No whole-model generation or 5,000-face target is claimed.

The package intentionally tightens two legacy checks: raw contact support requires same-oriented normals (legacy absolute normal dot could accept flipped winding), and independent finite-domain proof now checks output orientation as well as projected union and area multiplicity. The strict source audit of the old Office fixture correctly fails; this does not invalidate its bounded topology regression scope.

## Still unsupported

Automatic portal/region discovery; universal body/host contour generation; adopting active body code before frozen nomination; automatic reviewed-region replacement in a whole model; arbitrary interior seam reconstruction; a universal triangle budget; Unity/C# integration; editor scene changes; UV/bake certification or final visual acceptance. The profile-plane helper is shared, but the actively corrected structural host generator has not been copied or silently selected.


## Separate finite-contact and new-receiver extension

The frozen topology/section CLI is unchanged. New opt-in modules add channel-aware planar/physical-contact analysis, restricted finite band cores, separate new geometry-for-bake receivers, and a hash-bound geometry-only finite union. See [NEW_RECEIVER_STATUS.md](NEW_RECEIVER_STATUS.md) for the API modes, exact source/channel contracts, 158-test corrected verification, real Office replay and explicit unresolved bake/host boundaries. These modules do not provide a whole-building generator or silently change strict cleanup. The r1 extension freeze failed independent API-boundary review; use the separately nominated `receiver-extension-freeze-r2.json` only after its independent review. Original bytes/evidence are archived and retained.

The approved visual Office r31/201 fixture is preserved separately; it is never replaced by receiver prototypes. Its approval is visual geometry only, not UV/bake certification.
