# Visibility: complete verification after a GPU miss

Prepared against main
[`9a52e81ed4379c4ba0988e8517bb3bbdf766f3d0`](https://github.com/SashaRX/UnityMeshLab/commit/9a52e81ed4379c4ba0988e8517bb3bbdf766f3d0),
package 1.2.233, after
[PR #528](https://github.com/SashaRX/UnityMeshLab/pull/528).
This work does not redo the paint and filter changes in
[#531](https://github.com/SashaRX/UnityMeshLab/pull/531), or the native
NavMesh/PhysX room-walk tests in
[#532](https://github.com/SashaRX/UnityMeshLab/pull/532).

## Reproduction

`VisibilityAnalysisTests` originally calls `VisibilityAnalysis.Run` without
its rendering callback. It therefore does not enter the branch that consumes
`VisibilitySeen` and limits a GPU-unseen target to its 256 nearest eyes.

The new `VisibilityGpuVerificationTests` supplies that result through the
ordinary `Run` callback and uses the production surface sampler and
`TriangleBvh`. Its fixture contains:

- A 2 by 2 metre target at `z = 10`, sampled at 32 deterministic surface points.
- A wall at `z = 0` with a 4 millimetre vertical slit near `x = 0.0233`.
- 256 distinct near eyes, all blocked by the wall.
- A farther eye at `(0, 1.7, -20)`, which sees one of the 32 points through
  the slit.

The fixture explicitly checks its geometry and the sampled-ray visibility.
The target is wider than the `Narrow` threshold from the nearest eye; only the
opening is subpixel. The whole-object bounds test cannot make that opening a
reliable raster hit. The first-256-only negative control must miss every
sample, while the full set must see the far sample.

The GPU-miss regression injects a `VisibilitySeen` with a null eye list for
the target. This makes the missing raster pixel deterministic on every
graphics API. It exercises the production CPU handling of GPU results; it is
not itself a hardware GPU rendering result.

## Fix and cost

The 256-eye selection remains the first pass. When it reaches no surface
sample, the analysis continues through the remaining eligible eyes before
returning `Hidden`. The first set is excluded from the continuation, so its
failed point-to-eye rays are not repeated. The same continuation serves the
existing fallback for a raster-shown object whose retained eyes reach no
sample.

The following are fixture expectations, not claims of a Unity run in the
authoring environment:

| Scenario | Sample-to-eye rays | Result |
|---|---:|---|
| Original bounded GPU-miss branch, 256 near eyes | `32 * 256 = 8,192` | Incorrect `Hidden` |
| Full ray mode, 257 eyes | `32 * 257 = 8,224` | `MostlyHidden`, 1/32 samples seen |
| Corrected GPU-miss branch, 257 eyes | `8,192 + 32 = 8,224` | Same sampled visibility as full ray mode |
| Slit sealed, complete verification | `32 * 257 = 8,224` | `Hidden` |

These counts refer to `VisibilityProgress.rays`: sample-to-eye occlusion
queries. Eye placement also performs upward ceiling queries, which this
counter does not include. Rendering the cube views is additional GPU work.

For a truly hidden target with `S` samples and `E` eligible eyes, complete
negative verification can require `S * E` rays. It cannot retain the old
`S * 256` upper bound and also rule out an otherwise arbitrary far-eye
opening. In a large level this can undo much of the GPU speed-up for hidden
objects. No elapsed-time or GPU performance claim is made without measuring
the actual level and hardware.

For scale, the default 40,000-place limit with standing, crouching and jump
eyes permits up to 120,000 eyes. With 32 samples, a target blocked from all
of them can require `32 * 120,000 = 3,840,000` sample-to-eye rays, versus
the old 8,192-ray cap: a theoretical 468.75 times more rays for that target.
The distance and back-face rules can reduce this count. This is a bound on
queries, not a measured time ratio or a claim about a particular level.

GPU-positive objects keep their existing acceleration: once the initial
subset reaches a sample, this change does not recalculate the complete
visible share. Consequently the guarantee is about a final **Hidden**
classification. The exact share and nearest distance of an already visible
object can still differ between GPU and full ray modes.

## Turning renderers off

Completing negative verification during analysis gives both **Turn Off Never
Seen** and the row **Off** action the same basis: a GPU miss alone, or 256
blocked near eyes, cannot establish `Hidden`. A second full pass at the button
would repeat work for an unchanged captured scene.

The mutation boundary also rejects a stale result (until the user takes it with
**Use It Anyway**) or a calculation still in flight, including a completed task
whose result has not yet been published. Cancellation or a worker failure must
not make partial output eligible for disabling. `VisibilityTurnOffTests` cover
stale/busy rejection, that unpublished completion, turning renderers back on and
Undo across a target's renderers. Existing Undo and prefab-override recording
are preserved.

This remains a sampled model: it checks the generated eyes and sampled
surface points, the captured occluders, the configured maximum distance and
back-face rules. It does not prove that an unsampled piece of an object is
invisible from every possible player position. `MostlyHidden` is explicitly
a potentially visible result: **Turn Off Never Seen** takes such objects only
with **Mostly hidden too** on, and the question before it says how many of them
there are. The row **Off** action turns off any object, whatever its state; one
the player sees puts the result out of date, since what stood behind it can come
into view.

A deferred alternative would keep GPU misses provisional and fully verify
only selected targets before disabling. That needs explicit incomplete
result metadata, preserved target indices/sample seeds, a cancellable job,
stale-scene checks and coverage of both disable entry points. Merely adding
a warning or protecting the bulk button leaves the row action unsafe. This
patch instead completes verification at the single analysis decision point.

## Run on Windows with Unity 6000.2.6f2

From a checkout containing the complete patch, run the deterministic cases
and existing analysis tests without a graphics device:

```powershell
& '.\Tools~\run-visibility-gpu-tests.ps1' `
  -Mode Headless `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\Temp\MeshLab-Visibility-Verification'
```

Then run the actual raster/readback comparison on the GPU workstation:

```powershell
& '.\Tools~\run-visibility-gpu-tests.ps1' `
  -Mode Gpu -ForceD3D11 `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\Temp\MeshLab-Visibility-Verification'
```

Omit `-ForceD3D11` to use the editor's default graphics API. GPU mode does
not pass `-nographics`. The actual GPU fixture uses `VisibilityRaster`, its
production shaders/compute kernel, and readback; capability or shader
failure on a non-Null device fails the test. A Null device is skipped in ordinary
headless test runs, but this explicit GPU runner rejects every skip. Whether this particular slit produces a GPU hit
can vary with rasterization, so the test reports the actual result and
compares the final classification with the full-ray reference. The injected
miss remains the reproducible check for the original defect. A separate
unobstructed-eye control requires the GPU to mark that target, so a broken
all-zero readback cannot pass by relying on the CPU fallback. The sealed-wall
control also requires an empty target entry in the actual GPU result.

The deterministic fixture also covers eye-array ordering, a sealed opening,
maximum distance, back-face rules, early visibility, a null GPU fallback,
the existing GPU-positive sliver rule (including a raster eye outside the
view distance), see-through/narrow targets and
cancellation before publishing a classification.

| Fixture | Headless | Gpu |
|---|---:|---:|
| `VisibilityAnalysisTests` | 28 | 28 |
| `VisibilityGpuVerificationTests` | 18 | 18 |
| `VisibilityTurnOffTests` | 6 | 6 |
| `VisibilityRasterVerificationTests` | — | 3 |
| **Required total, at least** | **52** | **55** |

The script creates a new temporary project, copies the package into it,
pins Test Framework 1.6.0 and FBX Exporter 5.1.5, and enables package tests.
It does not open or modify the game project. Registry access or cached
packages and an activated Unity installation are required.

`-quit` is omitted so Test Runner can write its XML before exiting. Each run
requires at least the listed number of cases in each fixture, a `Passed` result for every case,
a zero Unity exit code and a log identifying Unity 6000.2.6f2. Missing XML,
fewer cases than listed, skips and inconclusive results are errors.

The GUID-named results directory retains:

- `tests.xml` and `unity.log`: individual assertions and import/test details.
- `measurements.txt`: per-case output, including ray counts and GPU details.
- `case-results.json`: case names, outcomes, durations and output.
- `run-info.json`: mode, Unity path, command arguments and expected counts.
- `source-sha256.json`: hashes of the complete package snapshot, including
  C# code, shaders, compute kernels, plugins and metadata.

The temporary project and package snapshot are retained for reproduction.

## Execution status

Unity, .NET and PowerShell executables are unavailable in the authoring
environment. No EditMode or hardware GPU pass count is claimed here.
The commands above are the required Unity validation. Static source checks
and the analytical ray counts do not substitute for that run.

Available local validation completed:

- The runner's expected counts match the current C# test attributes:
  48 headless cases and 51 with the three hardware raster cases.
- An independent NumPy float32 reconstruction of the deterministic samples,
  with analytical segment/wall intersections, checked 10 geometry controls.
  They matched the expected visibility and query counts, including the
  256-eye baseline with 0 seen samples / 8,192 rays and complete verification
  with 1 seen sample / 8,224 rays. This executed neither the C# `TriangleBvh`
  nor Unity or a hardware rasterizer.
- `Tools~/compile_check.py --prepare-only` completed and applied 45
  compatibility substitutions to copied sources for older reference APIs.
  This prepared build projects; it did not compile C# or execute tests.
