# Checking every graphics API

The editor side of the package has to work on Direct3D 11, Direct3D 12, OpenGL Core and Vulkan, also in a project whose
build target is Android. CI runs its tests on Direct3D 11 only ([EDITMODE_CI.md](EDITMODE_CI.md)), so the other APIs are
checked by hand after a change to `Shaders/` or to code that dispatches a kernel.

Whether the GPU can be used is asked of the device and the kernel (`SystemInfo.supportsComputeShaders`,
`ComputeShader.IsSupported`), never of the API's name. Where a kernel is missing, projection, AO and Visibility take
their CPU paths.

## How to check the editor

1. Use a scratch project with the package in its manifest and in `testables`.
2. Start a fresh editor per API with `-force-d3d11`, `-force-d3d12`, `-force-glcore` or `-force-vulkan`, never with
   `-nographics`.
3. Run each API twice when normal maps are involved: *Player Settings > Normal Map Encoding* XYZ and DXT5nm, with
   Android as the build target. One fixture runs only under DXT5nm and says so when it is skipped.
4. Look up in the log which API the editor really took.

| Area | Fixtures |
|---|---|
| Kernels, GPU against CPU projection, AO, padding | `ComputeShaderImportTests`, `RemeshProjectionSurfaceTests`, `RemeshBakeTests`, `RemeshSurfacePaddingTests`, `VertexAOBakerBlurTests`, `VertexAOGpuBakeTests`, `GpuWatchdogReportsErrorsButKeepsCancellationTerminal` in `PrReviewRegressionTests` |
| Lighting and normal maps | `RemeshPreviewNormalPackingTests`, `RemeshNormalFrameTests`, `RemeshSourceNormalScaleTests`, `RemeshPreviewLightingTests` |
| The window's views | `PreviewLinesTests`, `ViewportOverlayTests`, `ViewportElementsTests`, `ViewportPerformanceTests`, `MaterialChannelPreviewTests` |
| Visibility's rendered views | `Tools~/run-visibility-gpu-tests.ps1 -Mode Gpu`, which makes the project itself and fails when the GPU cannot be used. It starts a Unity of its own, on the API a new project takes there, or on Direct3D 11 with `-ForceD3D11`; it has no switch for the other three |

## How to check that shaders compile for Android

`Tools~/graphics-api-validation/AndroidShaderBuild.cs` builds every `.shader` and `.compute` of `Shaders/` into asset
bundles for OpenGL ES 3 and Vulkan, each with XYZ and DXT5nm, and writes a report with the compiled variants. It fails
when a kernel of `BvhQueries`, `SourceAORayTrace`, `VertexAORayTrace` or `VisibilityMark` was not compiled for the target.

- Copy it into `Assets/Editor` of a scratch project named `preview-lighting-urp` with Android as the build target. It
  refuses any other project, because it changes the project's graphics APIs and normal encoding.
- Run `-executeMethod AndroidShaderBuild.Run` without `-quit`.
- A shader that imports in the editor may still fail for the target. This build is the check, not the import.

This says nothing about a phone. OpenGL ES 3.1 promises only four compute buffers per kernel, and these kernels use
more; see [Unity's page on compute portability](https://docs.unity3d.com/6000.0/Documentation/Manual/class-ComputeShader-crossplatform.html).
The package is an editor package and no part of it was run on a device.

## Measured on 2026-10-05

Unity 6000.2.6f2, Windows 11, GTX 980 Ti, URP 17.2, linear colour, Android as the build target. The suite had 228 tests
then. Passed / failed / skipped:

| Editor API | DXT5nm | XYZ |
|---|---|---|
| Direct3D 11 | 228 / 0 / 0 | 227 / 0 / 1 |
| Direct3D 12 | 228 / 0 / 0 | 227 / 0 / 1 |
| OpenGL Core 4.5 | 228 / 0 / 0 | 225 / 2 / 1 |
| Vulkan | 213 / 15 / 0 | 214 / 13 / 1 |

The 182 tests of the kernels, the bake, the padding and AO passed everywhere. All failures are in tests that render a
preview.

- **OpenGL is unstable, not wrong every time.** The same two lighting comparisons failed in one DXT5nm run and passed
  in the next.
- **Vulkan previews fail and the cause is not known.** Seen: blank or half covered pictures, broken HDR values,
  different normal map lighting. A blit and readback of one constant texture passed 100 times in three HDR formats, and
  the normal textures held the right channels.

These did not help on Vulkan, do not try them again first: another readback format, synchronous readback, a Repaint
event with its viewport, MeshRenderers in place of queued draws, the SRP batcher off, RenderGraph off, a frame between
two tests, HDR off, asynchronous shader compilation off, direct rendering.
